/**
 * [INPUT]: 依赖 Capture/ScreenGrabber.GrabRegion、Recording/Mp4Writer、Recording/AudioMixer、
 *          Rockshot.Core.Media（GifEncoder、FrameScaler、RecordingMath）、Rockshot.Core.Config.RecordingSection
 * [OUTPUT]: RecordingClock（可暂停计时）、ScreenRecorder（Start、Pause、Resume、StopAsync → 输出文件、MicLevel 麦克风电平回调）
 * [POS]: 录屏引擎，不含界面。先启动 AudioMixer 再建 Mp4Writer，后台按帧率抓区域画面，停录前至少交付 1 帧避免空流失败；
 *        暂停时时钟停走、不抓帧、音频丢弃；失败时清理残缺输出文件并在 finally 释放音频设备。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using System.Windows;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;
using Rockshot.Core.Config;
using Rockshot.Core.Media;

namespace Rockshot.App.Recording;

/// <summary>录制时钟：暂停期间不走。</summary>
internal sealed class RecordingClock
{
    private readonly Stopwatch watch = new();
    public TimeSpan Elapsed => watch.Elapsed;
    public bool Running => watch.IsRunning;
    public void Start() => watch.Start();
    public void Pause() => watch.Stop();
}

internal sealed class ScreenRecorder
{
    private readonly Int32Rect region;
    private readonly RockshotConfig.RecordingSection options;
    private readonly string path;
    private readonly RecordingClock clock = new();
    private readonly CancellationTokenSource stop = new();
    private AudioMixer? audio;
    private Mp4Writer? mp4;
    private Task? encodeTask;
    private Task? captureTask;

    public TimeSpan Elapsed => clock.Elapsed;
    public bool IsPaused { get; private set; }
    /// <summary>麦克风电平（dBFS），音频线程回调；Start 之前设置。</summary>
    public Action<float>? MicLevel { get; set; }
    public string OutputPath => path;

    /// <param name="region">物理像素；MP4 时宽高会向下取偶数。</param>
    public ScreenRecorder(Int32Rect region, RockshotConfig.RecordingSection options, string path)
    {
        var (w, h) = options.Output == RecordingOutput.Video ? RecordingMath.EvenSize(region.Width, region.Height) : (region.Width, region.Height);
        this.region = new Int32Rect(region.X, region.Y, w, h);
        this.options = options;
        this.path = path;
    }

    public void Start()
    {
        if (options.Output == RecordingOutput.Video)
        {
            var mixer = new AudioMixer(options.SystemAudio, options.Microphone) { MicLevel = MicLevel };
            try
            {
                mixer.Start();
                audio = mixer;
                mp4 = new Mp4Writer(path, region.Width, region.Height, options.Fps, options.Quality, audio, clock);
                clock.Start();
                encodeTask = Task.Run(mp4.RunAsync);
                captureTask = Task.Run(() => CaptureLoop(options.Fps, frame => mp4.Push(frame, clock.Elapsed)));
            }
            catch
            {
                mixer.Dispose();
                audio = null;
                throw;
            }
        }
        else
        {
            var (gw, gh) = RecordingMath.GifSize(region.Width, region.Height);
            var file = new FileStream(path, FileMode.Create, FileAccess.Write);
            var gif = new GifEncoder(file, gw, gh);
            var fps = RecordingMath.GifFps(options.Fps);
            var last = TimeSpan.Zero;
            PixelFrame? pending = null;
            clock.Start();
            captureTask = Task.Run(() =>
            {
                try
                {
                    // 每帧的显示时长要等下一帧到来才知道，所以晚一帧写
                    CaptureLoop(fps, frame =>
                    {
                        var now = clock.Elapsed;
                        if (pending is not null) gif.AddFrame(pending, (int)(now - last).TotalMilliseconds);
                        pending = FrameScaler.Downscale(frame, gw, gh);
                        last = now;
                    });
                    if (pending is not null) gif.AddFrame(pending, (int)(clock.Elapsed - last).TotalMilliseconds);
                    gif.Finish();
                    Log.Info($"GIF frames={gif.FramesWritten} bytes={file.Length}");
                }
                finally
                {
                    file.Dispose();
                }
            });
        }
        Log.Info($"Recording started {options.Output} {region.Width}x{region.Height} -> {path}");
    }

    public void Pause()
    {
        IsPaused = true;
        clock.Pause();
        if (audio is not null) audio.Paused = true;
    }

    public void Resume()
    {
        IsPaused = false;
        if (audio is not null) audio.Paused = false;
        clock.Start();
    }

    /// <summary>停止抓帧并等编码器写完文件；失败时清理残缺文件并释放音频资源。</summary>
    public async Task<string> StopAsync()
    {
        try
        {
            stop.Cancel();
            if (captureTask is not null) await captureTask;
            clock.Pause();
            mp4?.Complete();
            if (encodeTask is not null) await encodeTask;
            Log.Info($"Recording finished {path} duration={clock.Elapsed}");
            return path;
        }
        catch
        {
            mp4?.Complete();
            if (encodeTask is not null && !encodeTask.IsCompleted)
            {
                try { await encodeTask; }
                catch (Exception e) { Log.Warn($"Recording encoder unwind: {e.Message}"); }
            }
            TryDeletePartialFile(path);
            throw;
        }
        finally
        {
            clock.Pause();
            audio?.Dispose();
            audio = null;
            stop.Dispose();
        }
    }

    private static void TryDeletePartialFile(string filePath)
    {
        try { if (File.Exists(filePath)) File.Delete(filePath); }
        catch (Exception e) { Log.Warn($"Cleanup partial recording {filePath}: {e.Message}"); }
    }

    /// <summary>按录制时钟节拍抓帧。暂停时只等待；停录前保证至少交付 1 帧避免空流失败。</summary>
    private void CaptureLoop(int fps, Action<PixelFrame> deliver)
    {
        var interval = TimeSpan.FromSeconds(1.0 / Math.Max(1, fps));
        var next = TimeSpan.Zero;
        var captured = 0;
        while (!stop.IsCancellationRequested)
        {
            if (IsPaused)
            {
                stop.Token.WaitHandle.WaitOne(30);
                continue;
            }
            var now = clock.Elapsed;
            if (now < next)
            {
                stop.Token.WaitHandle.WaitOne(Math.Max(1, (int)(next - now).TotalMilliseconds));
                continue;
            }
            deliver(ScreenGrabber.GrabRegion(region, options.ShowCursor));
            captured++;
            next += interval;
            if (next < now) next = now + interval; // 抓帧太慢时不追赶
        }
        if (captured == 0)
            deliver(ScreenGrabber.GrabRegion(region, options.ShowCursor));
    }
}
