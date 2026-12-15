/**
 * [INPUT]: 依赖 NAudio.Wasapi（WasapiCapture 默认麦克风）、Recording/AudioSamples、Rockshot.Core.Media.MicLevel、Infrastructure/Log
 * [OUTPUT]: MicProbe（Start 打开默认麦克风；Level 在界面线程回调 0…1 的电平表长度；Dispose / DisposeAsync 后台关闭避免阻塞 UI 线程）
 * [POS]: 录前浮条上的实时麦克风检测，对应 macOS「Live mic check active」。只测电平，不写文件；
 *        打不开设备时 Available 为 false，浮条照常可录。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using NAudio.CoreAudioApi;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Media;

namespace Rockshot.App.Recording;

internal sealed class MicProbe : IDisposable
{
    private WasapiCapture? capture;

    public bool Available => Volatile.Read(ref capture) is not null;

    public void Start(Action<double> level)
    {
        if (Volatile.Read(ref capture) is not null) return;
        try
        {
            var c = new WasapiCapture();
            var dispatcher = Application.Current.Dispatcher;
            c.DataAvailable += (_, e) =>
            {
                if (Volatile.Read(ref capture) != c) return;
                var meter = MicLevel.Meter(MicLevel.Dbfs(AudioSamples.Rms(c.WaveFormat, e.Buffer, e.BytesRecorded)));
                dispatcher.BeginInvoke(() => level(meter));
            };
            c.StartRecording();
            capture = c;
        }
        catch (Exception e)
        {
            Log.Warn($"Mic probe unavailable: {e.Message}");
        }
    }

    public Task DisposeAsync()
    {
        var c = Interlocked.Exchange(ref capture, null);
        return c is null ? Task.CompletedTask : Task.Run(() => StopAndDispose(c));
    }

    public void Dispose()
    {
        var c = Interlocked.Exchange(ref capture, null);
        if (c is null) return;
        _ = Task.Run(() => StopAndDispose(c));
    }

    private static void StopAndDispose(WasapiCapture c)
    {
        try { c.StopRecording(); } catch (Exception e) { Log.Warn($"Mic probe stop: {e.Message}"); }
        try { c.Dispose(); } catch (Exception e) { Log.Warn($"Mic probe dispose: {e.Message}"); }
    }
}
