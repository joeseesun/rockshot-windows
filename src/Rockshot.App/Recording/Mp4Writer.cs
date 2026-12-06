/**
 * [INPUT]: 依赖 Windows.Media.Core.MediaStreamSource、Windows.Media.Transcoding.MediaTranscoder（系统 H.264/AAC 编码器）、
 *          Recording/AudioMixer、Recording/RecordingClock、Rockshot.Core.Media.RecordingMath
 * [OUTPUT]: Mp4Writer（Push 送入一帧、RunAsync 编码到结束、Complete 收尾）
 * [POS]: MP4 录屏的编码端。编码器按需拉样本：视频请求等待下一帧入队；音频请求等录制时钟走过这一块再从混音器取。
 *        Complete 之后两路都返回空样本，编码器写完文件。输入为自上而下的 BGRA8（MF_MT_DEFAULT_STRIDE 为正）。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;

namespace Rockshot.App.Recording;

internal sealed class Mp4Writer
{
    /// <summary>MF_MT_DEFAULT_STRIDE：正值表示自上而下的行序。</summary>
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    /// <summary>每个音频样本 20 ms。</summary>
    private const int AudioChunkFrames = AudioMixer.SampleRate / 50;
    /// <summary>编码跟不上时最多积压的帧数，超出就丢最旧的。</summary>
    private const int MaxQueuedFrames = 12;

    private readonly BlockingCollection<(PixelFrame Frame, TimeSpan At)> frames = new(new ConcurrentQueue<(PixelFrame, TimeSpan)>());
    private readonly AudioMixer? audio;
    private readonly RecordingClock clock;
    private readonly int width, height, fps;
    private readonly RecordingQuality quality;
    private readonly string path;
    private TimeSpan audioPosition;
    private TimeSpan lastVideo = TimeSpan.MinValue;
    private volatile bool completed;

    public int FramesEncoded { get; private set; }

    public Mp4Writer(string path, int width, int height, int fps, RecordingQuality quality, AudioMixer? audio, RecordingClock clock)
    {
        this.path = path;
        this.width = width;
        this.height = height;
        this.fps = fps;
        this.quality = quality;
        this.audio = audio is { HasSources: true } ? audio : null;
        this.clock = clock;
    }

    public void Push(PixelFrame frame, TimeSpan at)
    {
        if (completed) return;
        while (frames.Count >= MaxQueuedFrames && frames.TryTake(out _)) { }
        frames.Add((frame, at));
    }

    public void Complete()
    {
        completed = true;
        frames.CompleteAdding();
    }

    public async Task RunAsync()
    {
        var videoProps = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)width, (uint)height);
        videoProps.Properties[DefaultStride] = (uint)(width * 4);
        var video = new VideoStreamDescriptor(videoProps);
        AudioStreamDescriptor? audioDescriptor = audio is null ? null
            : new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(AudioMixer.SampleRate, AudioMixer.Channels, 16));
        var source = audioDescriptor is null ? new MediaStreamSource(video) : new MediaStreamSource(video, audioDescriptor);
        source.BufferTime = TimeSpan.Zero;
        source.CanSeek = false;
        source.IsLive = true;
        source.SampleRequested += (_, args) =>
        {
            var request = args.Request;
            var deferral = request.GetDeferral();
            var isVideo = request.StreamDescriptor is VideoStreamDescriptor;
            Task.Run(() =>
            {
                try
                {
                    request.Sample = isVideo ? NextVideo() : NextAudio();
                }
                catch (Exception e)
                {
                    Log.Error("Recording sample failed", e);
                    request.Sample = null;
                }
                finally
                {
                    deferral.Complete();
                }
            });
        };

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto);
        profile.Video.Width = (uint)width;
        profile.Video.Height = (uint)height;
        profile.Video.FrameRate.Numerator = (uint)fps;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.Bitrate = RecordingMath.Bitrate(width, height, fps, quality);
        profile.Audio = audio is null ? null : AudioEncodingProperties.CreateAac(AudioMixer.SampleRate, AudioMixer.Channels, 192000);

        await using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var stream = file.AsRandomAccessStream();
        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true, AlwaysReencode = true };
        var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, stream, profile);
        if (!prepared.CanTranscode) throw new InvalidOperationException($"Encoder unavailable: {prepared.FailureReason}");
        Log.Info($"Recording encoder ready {width}x{height}@{fps} audio={audio is not null}");
        await prepared.TranscodeAsync();
        Log.Info($"Recording encoded frames={FramesEncoded}");
    }

    /// <summary>取下一帧。时间戳必须递增；同一时刻的重复帧丢掉。</summary>
    private MediaStreamSample? NextVideo()
    {
        while (frames.TryTake(out var item, Timeout.Infinite))
        {
            if (item.At <= lastVideo) continue;
            lastVideo = item.At;
            var sample = MediaStreamSample.CreateFromBuffer(item.Frame.Bgra.AsBuffer(), item.At);
            sample.Duration = TimeSpan.FromSeconds(1.0 / fps);
            FramesEncoded++;
            return sample;
        }
        return null;
    }

    /// <summary>等录制时钟走过这一块的末尾，再从混音器取；结束后返回空样本。</summary>
    private MediaStreamSample? NextAudio()
    {
        var duration = TimeSpan.FromSeconds((double)AudioChunkFrames / AudioMixer.SampleRate);
        while (!completed && clock.Elapsed < audioPosition + duration) Thread.Sleep(5);
        if (completed && audioPosition >= lastVideo) return null;
        var sample = MediaStreamSample.CreateFromBuffer(audio!.Read(AudioChunkFrames).AsBuffer(), audioPosition);
        sample.Duration = duration;
        audioPosition += duration;
        return sample;
    }
}
