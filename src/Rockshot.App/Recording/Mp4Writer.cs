/**
 * [INPUT]: 依赖 Windows.Media.Core.MediaStreamSource、Windows.Media.Transcoding.MediaTranscoder（系统 H.264/AAC 编码器）、
 *          Recording/AudioMixer、Recording/RecordingClock、Rockshot.Core.Media（RecordingMath、Mp4VideoTimeline、Mp4TimelinePolicy）
 * [OUTPUT]: Mp4Writer（Push 送入一帧、RunAsync 编码到结束并自动处理硬件→软件回退、Complete 收尾、FramesEncoded、AudioSamplesEncoded）
 * [POS]: MP4 录屏的编码端。为视频与音频各自维护单消费者请求通道，严格串行交付 MediaStreamSample，避免线程池并发乱序。
 *        不设置 IsLive，显式声明输入帧率与像素宽高比；硬件 MFT 准备或启动期触发可恢复故障（如 0x80004005）时自动截断文件并回退软件编码。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage.Streams;

namespace Rockshot.App.Recording;

internal sealed class Mp4Writer
{
    /// <summary>MF_MT_DEFAULT_STRIDE：正值表示自上而下的行序。</summary>
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    /// <summary>每个音频样本 20 ms。</summary>
    private const int AudioChunkFrames = AudioMixer.SampleRate / 50;
    private static readonly long AudioChunkDurationTicks = AudioChunkFrames * TimeSpan.TicksPerSecond / AudioMixer.SampleRate;
    private static readonly TimeSpan AudioChunkDuration = TimeSpan.FromTicks(AudioChunkDurationTicks);
    /// <summary>编码跟不上时最多积压的帧数，超出就丢最旧的。</summary>
    private const int MaxQueuedFrames = 12;
    /// <summary>硬件编码器启动期允许保留用于无缝软编回放的最大帧数。</summary>
    private const int StartupFallbackFrameLimit = 8;

    private static volatile bool preferSoftwareEncoder;

    private readonly record struct RawVideoFrame(PixelFrame Frame, TimeSpan At);
    private readonly record struct PendingSampleRequest(MediaStreamSourceSampleRequest Request, MediaStreamSourceSampleRequestDeferral Deferral);

    private sealed class EncoderPrepareException(TranscodeFailureReason reason)
        : InvalidOperationException($"Encoder unavailable: {reason}")
    {
        public TranscodeFailureReason Reason { get; } = reason;
    }

    private readonly Channel<RawVideoFrame> incomingFrames = Channel.CreateBounded<RawVideoFrame>(
        new BoundedChannelOptions(MaxQueuedFrames)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
    private readonly TaskCompletionSource originReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource completedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AudioMixer? audio;
    private readonly RecordingClock clock;
    private readonly int width, height, fps;
    private readonly long nominalFrameTicks;
    private readonly RecordingQuality quality;
    private readonly string path;

    private long firstPushedRawTicks = -1;
    private long activeOriginRawTicks = -1;
    private long lastPushedRawTicks = -1;
    private long lastEmittedVideoTimestampTicks = -1;
    private long stopRawTicks = -1;
    private volatile bool completed;
    private int framesEncoded;
    private int audioSamplesEncoded;

    public int FramesEncoded => Volatile.Read(ref framesEncoded);
    public int AudioSamplesEncoded => Volatile.Read(ref audioSamplesEncoded);

    public Mp4Writer(string path, int width, int height, int fps, RecordingQuality quality, AudioMixer? audio, RecordingClock clock)
    {
        this.path = path;
        this.width = width;
        this.height = height;
        this.fps = Math.Max(1, fps);
        nominalFrameTicks = Math.Max(1L, TimeSpan.TicksPerSecond / this.fps);
        this.quality = quality;
        this.audio = audio is { HasSources: true } ? audio : null;
        this.clock = clock;
    }

    public void Push(PixelFrame frame, TimeSpan at)
    {
        if (completed) return;
        var rawTicks = at.Ticks;
        if (Interlocked.CompareExchange(ref firstPushedRawTicks, rawTicks, -1) < 0)
            originReady.TrySetResult();
        UpdateMax(ref lastPushedRawTicks, rawTicks);
        incomingFrames.Writer.TryWrite(new RawVideoFrame(frame, at));
    }

    public void Complete()
    {
        Interlocked.CompareExchange(ref stopRawTicks, clock.Elapsed.Ticks, -1);
        completed = true;
        incomingFrames.Writer.TryComplete();
        originReady.TrySetResult();
        completedSignal.TrySetResult();
    }

    public async Task RunAsync()
    {
        var tryHardware = !preferSoftwareEncoder;
        var replayFrames = new List<RawVideoFrame>(StartupFallbackFrameLimit);

        await using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var stream = file.AsRandomAccessStream();

        if (tryHardware)
        {
            var framesReadFromChannel = 0;
            try
            {
                await RunAttemptAsync(stream, useHardware: true, replaySource: [], replaySink: replayFrames, onFrameReadFromChannel: () => framesReadFromChannel++);
                await stream.FlushAsync();
                await file.FlushAsync();
                return;
            }
            catch (Exception ex) when (IsHardwareFallbackTrigger(ex))
            {
                preferSoftwareEncoder = true;
                var canReplayFromStart = framesReadFromChannel == replayFrames.Count;
                if (!canReplayFromStart)
                {
                    Log.Error($"Hardware MP4 encoder failed mid-recording (hr=0x{ex.HResult:X8}, frames={FramesEncoded}, audioSamples={AudioSamplesEncoded}); future recordings will use software encoder", ex);
                    throw;
                }
                Log.Warn($"Hardware MP4 encoder failed during startup (hr=0x{ex.HResult:X8}, frames={FramesEncoded}, audioSamples={AudioSamplesEncoded}), retrying with software encoder: {ex.Message}");
                ResetOutputStream(file, stream);
            }
        }

        try
        {
            var replaySnapshot = replayFrames.Count > 0 ? replayFrames.ToArray() : [];
            replayFrames.Clear();
            await RunAttemptAsync(stream, useHardware: false, replaySource: replaySnapshot, replaySink: null, onFrameReadFromChannel: null);
            await stream.FlushAsync();
            await file.FlushAsync();
        }
        catch (Exception ex)
        {
            Log.Error($"Software MP4 encoder failed (hr=0x{ex.HResult:X8}, frames={FramesEncoded}, audioSamples={AudioSamplesEncoded})", ex);
            throw;
        }
    }

    private async Task RunAttemptAsync(
        IRandomAccessStream stream,
        bool useHardware,
        IReadOnlyList<RawVideoFrame> replaySource,
        List<RawVideoFrame>? replaySink,
        Action? onFrameReadFromChannel)
    {
        Interlocked.Exchange(ref framesEncoded, 0);
        Interlocked.Exchange(ref audioSamplesEncoded, 0);
        Interlocked.Exchange(ref activeOriginRawTicks, -1);
        Interlocked.Exchange(ref lastEmittedVideoTimestampTicks, -1);

        var videoProps = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)width, (uint)height);
        videoProps.FrameRate.Numerator = (uint)fps;
        videoProps.FrameRate.Denominator = 1;
        videoProps.PixelAspectRatio.Numerator = 1;
        videoProps.PixelAspectRatio.Denominator = 1;
        videoProps.Properties[DefaultStride] = (uint)(width * 4);
        var video = new VideoStreamDescriptor(videoProps);

        AudioStreamDescriptor? audioDescriptor = audio is null ? null
            : new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(AudioMixer.SampleRate, AudioMixer.Channels, 16));
        var source = audioDescriptor is null ? new MediaStreamSource(video) : new MediaStreamSource(video, audioDescriptor);
        source.BufferTime = TimeSpan.Zero;
        source.CanSeek = false;

        using var attemptCts = new CancellationTokenSource();
        var videoRequests = Channel.CreateUnbounded<PendingSampleRequest>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        var audioRequests = Channel.CreateUnbounded<PendingSampleRequest>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        source.Starting += (_, args) => args.Request.SetActualStartPosition(TimeSpan.Zero);
        source.Closed += (_, _) =>
        {
            videoRequests.Writer.TryComplete();
            audioRequests.Writer.TryComplete();
            attemptCts.Cancel();
        };
        source.SampleRequested += (_, args) =>
        {
            var request = args.Request;
            var deferral = request.GetDeferral();
            var target = request.StreamDescriptor is VideoStreamDescriptor ? videoRequests : audioRequests;
            if (!target.Writer.TryWrite(new PendingSampleRequest(request, deferral)))
            {
                request.Sample = null;
                deferral.Complete();
            }
        };

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto);
        profile.Video.Width = (uint)width;
        profile.Video.Height = (uint)height;
        profile.Video.FrameRate.Numerator = (uint)fps;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.PixelAspectRatio.Numerator = 1;
        profile.Video.PixelAspectRatio.Denominator = 1;
        profile.Video.Bitrate = RecordingMath.Bitrate(width, height, fps, quality);
        profile.Audio = audio is null ? null : AudioEncodingProperties.CreateAac(AudioMixer.SampleRate, AudioMixer.Channels, 192000);

        var videoPump = Task.Run(() => PumpVideoAsync(videoRequests.Reader, replaySource, replaySink, onFrameReadFromChannel, attemptCts.Token));
        var audioPump = audio is null ? Task.CompletedTask : Task.Run(() => PumpAudioAsync(audioRequests.Reader, attemptCts.Token));

        try
        {
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = useHardware, AlwaysReencode = true };
            var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, stream, profile);
            if (!prepared.CanTranscode) throw new EncoderPrepareException(prepared.FailureReason);

            Log.Info($"Recording encoder ready {width}x{height}@{fps} audio={audio is not null} hw={useHardware}");
            await prepared.TranscodeAsync();
            Log.Info($"Recording encoded frames={FramesEncoded} audioSamples={AudioSamplesEncoded} hw={useHardware}");
        }
        finally
        {
            videoRequests.Writer.TryComplete();
            audioRequests.Writer.TryComplete();
            attemptCts.Cancel();
            await Task.WhenAll(videoPump, audioPump);
        }
    }

    private async Task PumpVideoAsync(
        ChannelReader<PendingSampleRequest> requests,
        IReadOnlyList<RawVideoFrame> replaySource,
        List<RawVideoFrame>? replaySink,
        Action? onFrameReadFromChannel,
        CancellationToken ct)
    {
        var timeline = new Mp4VideoTimeline(fps);
        var replayIndex = 0;
        PixelFrame? pendingPixel = null;

        try
        {
            await foreach (var req in requests.ReadAllAsync(ct))
            {
                MediaStreamSample? sample = null;
                try
                {
                    sample = await NextVideoSampleAsync();
                }
                catch (OperationCanceledException)
                {
                    sample = null;
                }
                catch (Exception ex)
                {
                    Log.Error("Recording video sample failed", ex);
                    sample = null;
                }
                finally
                {
                    req.Request.Sample = sample;
                    req.Deferral.Complete();
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            DrainPendingRequests(requests);
        }

        async Task<MediaStreamSample?> NextVideoSampleAsync()
        {
            while (true)
            {
                var next = await ReadNextRawFrameAsync();
                if (next is { } raw)
                {
                    if (!timeline.TryAccept(raw.At, out var emitted)) continue;
                    Interlocked.CompareExchange(ref activeOriginRawTicks, timeline.Origin.Ticks, -1);
                    var prevPixel = pendingPixel;
                    pendingPixel = raw.Frame;
                    if (emitted is { } timing && prevPixel is not null)
                        return CreateVideoSample(prevPixel, timing);
                    continue;
                }

                if (pendingPixel is not null && timeline.TryFlush(out var finalTiming, ReadStopRawTimestamp()))
                {
                    var lastPixel = pendingPixel;
                    pendingPixel = null;
                    return CreateVideoSample(lastPixel, finalTiming);
                }
                return null;
            }
        }

        async ValueTask<RawVideoFrame?> ReadNextRawFrameAsync()
        {
            if (replayIndex < replaySource.Count)
                return replaySource[replayIndex++];

            while (await incomingFrames.Reader.WaitToReadAsync(ct))
            {
                if (!incomingFrames.Reader.TryRead(out var frame)) continue;
                onFrameReadFromChannel?.Invoke();
                if (replaySink is not null)
                {
                    if (replaySink.Count < StartupFallbackFrameLimit)
                    {
                        replaySink.Add(frame);
                    }
                    else
                    {
                        replaySink.Clear();
                        replaySink = null;
                    }
                }
                return frame;
            }
            return null;
        }
    }

    private MediaStreamSample CreateVideoSample(PixelFrame pixel, Mp4VideoSampleTiming timing)
    {
        UpdateMax(ref lastEmittedVideoTimestampTicks, timing.Timestamp.Ticks);
        var sample = MediaStreamSample.CreateFromBuffer(pixel.Bgra.AsBuffer(), timing.Timestamp);
        sample.Duration = timing.Duration;
        Interlocked.Increment(ref framesEncoded);
        return sample;
    }

    private async Task PumpAudioAsync(ChannelReader<PendingSampleRequest> requests, CancellationToken ct)
    {
        long audioPositionTicks = 0;

        try
        {
            await foreach (var req in requests.ReadAllAsync(ct))
            {
                MediaStreamSample? sample = null;
                try
                {
                    sample = await NextAudioSampleAsync();
                }
                catch (OperationCanceledException)
                {
                    sample = null;
                }
                catch (Exception ex)
                {
                    Log.Error("Recording audio sample failed", ex);
                    sample = null;
                }
                finally
                {
                    req.Request.Sample = sample;
                    req.Deferral.Complete();
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            DrainPendingRequests(requests);
        }

        async Task<MediaStreamSample?> NextAudioSampleAsync()
        {
            if (!originReady.Task.IsCompleted)
                await originReady.Task.WaitAsync(ct);

            while (!completed)
            {
                var origin = ReadOriginRawTicks();
                var relativeTicks = origin >= 0 ? Mp4TimelinePolicy.NormalizeTimestamp(clock.Elapsed, TimeSpan.FromTicks(origin)).Ticks : 0L;
                if (relativeTicks >= audioPositionTicks + AudioChunkDurationTicks) break;
                await WaitAudioTickAsync(ct);
            }

            var lastVideoTicks = ReadLastVideoNormalizedTicks();
            if (Mp4TimelinePolicy.ShouldEndAudio(completed, audioPositionTicks, lastVideoTicks, nominalFrameTicks))
                return null;

            var pcm = audio!.Read(AudioChunkFrames);
            var sample = MediaStreamSample.CreateFromBuffer(pcm.AsBuffer(), TimeSpan.FromTicks(audioPositionTicks));
            sample.Duration = AudioChunkDuration;
            audioPositionTicks += AudioChunkDurationTicks;
            Interlocked.Increment(ref audioSamplesEncoded);
            return sample;
        }
    }

    private async Task WaitAudioTickAsync(CancellationToken ct)
    {
        if (completedSignal.Task.IsCompleted) return;
        await Task.WhenAny(Task.Delay(5, ct), completedSignal.Task);
        ct.ThrowIfCancellationRequested();
    }

    private long ReadOriginRawTicks()
    {
        var active = Volatile.Read(ref activeOriginRawTicks);
        return active >= 0 ? active : Volatile.Read(ref firstPushedRawTicks);
    }

    private long ReadLastVideoNormalizedTicks()
    {
        var origin = ReadOriginRawTicks();
        if (origin < 0) return -1;
        var pushed = Volatile.Read(ref lastPushedRawTicks);
        var pushedNormalized = pushed >= 0 ? Math.Max(0L, pushed - origin) : -1;
        var emitted = Volatile.Read(ref lastEmittedVideoTimestampTicks);
        return Math.Max(pushedNormalized, emitted);
    }

    private TimeSpan? ReadStopRawTimestamp()
    {
        var ticks = Volatile.Read(ref stopRawTicks);
        return ticks >= 0 ? TimeSpan.FromTicks(ticks) : null;
    }

    private static bool IsHardwareFallbackTrigger(Exception ex) =>
        ex is EncoderPrepareException || Mp4TimelinePolicy.IsRecoverableHardwareEncoderError(ex.HResult);

    private static void ResetOutputStream(FileStream file, IRandomAccessStream stream)
    {
        stream.Seek(0);
        stream.Size = 0;
        file.SetLength(0);
        file.Position = 0;
    }

    private static void DrainPendingRequests(ChannelReader<PendingSampleRequest> requests)
    {
        while (requests.TryRead(out var leftover))
        {
            leftover.Request.Sample = null;
            leftover.Deferral.Complete();
        }
    }

    private static void UpdateMax(ref long target, long value)
    {
        long current;
        while (value > (current = Volatile.Read(ref target)))
        {
            if (Interlocked.CompareExchange(ref target, value, current) == current) return;
        }
    }
}
