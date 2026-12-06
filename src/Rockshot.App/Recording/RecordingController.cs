/**
 * [INPUT]: 依赖 Shell/AppServices（配置读写）、Capture/CaptureService（选区）、Capture/FloatingBar、Capture/CountdownWindow、
 *          Recording/ScreenRecorder、Recording/RegionFrame、Clipboard/ClipboardWriter、Rockshot.Core（CaptureNaming、RecordingMath）
 * [OUTPUT]: RecordingController（ToggleAsync：没在录就开始流程，正在录就停止；IsRecording）
 * [POS]: 录屏的界面流程，与 macOS 版一致：框选 → 录前浮条（MP4/GIF、系统声音、麦克风）→ 3 秒倒数 →
 *        录制浮条（计时、暂停、停止）→ 保存到导出目录 → 文件写入剪贴板 → 通知（点开在资源管理器中定位）。
 *        录前的选择写回 [recording] 配置，下次沿用。同一快捷键再按一次即停止。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.Core.Capture;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Rockshot.Core.Storage;

namespace Rockshot.App.Recording;

internal sealed class RecordingController(AppServices services, CaptureService capture, Action<string, string, Action?> notify)
{
    private ScreenRecorder? recorder;
    private TaskCompletionSource? stopRequested;
    private bool starting;

    public bool IsRecording => recorder is not null;

    public async Task ToggleAsync()
    {
        if (recorder is not null)
        {
            stopRequested?.TrySetResult();
            return;
        }
        if (starting) return;
        starting = true;
        try
        {
            var selection = await capture.AreaAsync();
            if (selection is null) return;
            var region = selection.ScreenRect;
            if (!await ConfirmOptionsAsync(region)) return;
            if (!await CountdownWindow.RunAsync(3)) return;
            await RecordAsync(region, selection.Context);
        }
        finally
        {
            starting = false;
        }
    }

    /// <summary>直接录一块区域（自检用）：不弹录前浮条与倒数，录 duration 后自动停止。</summary>
    public async Task<string> RecordForTestAsync(Int32Rect region, TimeSpan duration)
    {
        var task = RecordAsync(region, new NamingContext("Rockshot", "selftest"));
        await Task.Delay(duration);
        stopRequested?.TrySetResult();
        return await task ?? throw new InvalidOperationException("recording failed");
    }

    // ============================================================
    // MARK: - Steps
    // ============================================================

    /// <summary>录前浮条。返回 false 表示取消。</summary>
    private Task<bool> ConfirmOptionsAsync(Int32Rect region)
    {
        var options = services.Config.Recording;
        var result = new TaskCompletionSource<bool>();
        var bar = new FloatingBar();
        bar.Status = $"{region.Width} × {region.Height}";
        System.Windows.Controls.Button? format = null, system = null, mic = null;
        void Refresh()
        {
            format!.Content = options.Output == RecordingOutput.Gif ? "GIF" : "MP4";
            system!.Content = L10n.T(options.SystemAudio ? "record.systemAudioOn" : "record.systemAudioOff");
            mic!.Content = L10n.T(options.Microphone ? "record.micOn" : "record.micOff");
            system.IsEnabled = mic.IsEnabled = options.Output == RecordingOutput.Video;
        }
        format = bar.AddButton("", () => { options.Output = options.Output == RecordingOutput.Gif ? RecordingOutput.Video : RecordingOutput.Gif; Refresh(); });
        system = bar.AddButton("", () => { options.SystemAudio = !options.SystemAudio; Refresh(); });
        mic = bar.AddButton("", () => { options.Microphone = !options.Microphone; Refresh(); });
        bar.AddButton(L10n.T("record.cancel"), () => result.TrySetResult(false));
        bar.AddButton(L10n.T("record.start"), () => result.TrySetResult(true), accent: true);
        Refresh();
        bar.PlaceOutside(region);
        var frame = new RegionFrame(region);
        frame.ShowAround();
        return result.Task.ContinueWith(t =>
        {
            bar.Close();
            frame.Close();
            services.SaveConfig();
            return t.Result;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private async Task<string?> RecordAsync(Int32Rect region, NamingContext context)
    {
        var options = services.Config.Recording;
        var extension = options.Output == RecordingOutput.Gif ? "gif" : "mp4";
        var directory = AppPaths.Ensure(AppPaths.ExpandHome(services.Config.General.ExportLocation));
        var path = CaptureNaming.Resolve(directory, options.Template, CaptureKind.Recording, DateTime.Now, context, extension);

        var rec = new ScreenRecorder(region, options, path);
        recorder = rec;
        stopRequested = new TaskCompletionSource();
        var frame = new RegionFrame(region);
        frame.ShowAround();
        var bar = new FloatingBar(recordingDot: true);
        bar.Status = "00:00";
        System.Windows.Controls.Button? pause = null;
        pause = bar.AddButton(L10n.T("record.pause"), () =>
        {
            if (rec.IsPaused) rec.Resume(); else rec.Pause();
            pause!.Content = L10n.T(rec.IsPaused ? "record.resume" : "record.pause");
        });
        bar.AddButton(L10n.T("record.stop"), () => stopRequested.TrySetResult(), accent: true);
        bar.PlaceOutside(region);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        var blink = false;
        timer.Tick += (_, _) =>
        {
            bar.Status = RecordingMath.FormatElapsed(rec.Elapsed);
            blink = !blink;
            bar.SetDotOpacity(rec.IsPaused ? 0.3 : blink ? 1 : 0.55);
        };
        try
        {
            rec.Start();
            timer.Start();
            await stopRequested.Task;
            timer.Stop();
            bar.Status = L10n.T("record.saving");
            var output = await rec.StopAsync();
            if (!File.Exists(output) || new FileInfo(output).Length == 0) throw new InvalidOperationException("empty recording");
            ClipboardWriter.WriteFiles([output], ingest: true);
            notify(L10n.T("record.saved"), Path.GetFileName(output),
                () => Process.Start("explorer.exe", $"/select,\"{output}\""));
            return output;
        }
        catch (Exception e)
        {
            Log.Error("Recording failed", e);
            notify(L10n.T("record.failed"), e.Message, null);
            return null;
        }
        finally
        {
            timer.Stop();
            bar.Close();
            frame.Close();
            recorder = null;
        }
    }
}
