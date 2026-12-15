/**
 * [INPUT]: 依赖 Shell/AppServices（配置读写）、Capture/CaptureService（选区）、Capture/FloatingBar、Capture/CountdownWindow、
 *          Recording/ScreenRecorder、Recording/MicProbe、Recording/RegionFrame、Clipboard/ClipboardWriter、Infrastructure/Native（桌面图标）、
 *          Rockshot.Core（CaptureNaming、RecordingMath、MutedMicGuard、InlineDiscardGuard）
 * [OUTPUT]: RecordingController（ToggleAsync：没在录就开始流程，正在录就停止；Dispose 退出清理；IsRecording；自检入口 RecordForTestAsync）、RecordingFinish、DesktopIcons（含 RestoreAll 进程退出兜底）
 * [POS]: 录屏的界面流程，与 macOS 版一致：框选 → 录前浮条（MP4/GIF、系统声音、麦克风与实时电平）→ 倒数（countdown_seconds，0 不倒数）→
 *        录制浮条（计时、暂停、重录、删除、停止；开录 5 秒麦克风没声音时提醒，点提醒关掉）→ 保存到导出目录 → 文件写入剪贴板 → 通知。
 *        重录、删除照 InlineDiscardGuard：短片段一点就走，长片段 3.5 秒内再点一次才执行。
 *        hide_desktop_icons 开着时，从倒数到结束隐藏桌面图标，重录期间不恢复。录前的选择写回 [recording] 配置。同一快捷键再按一次即停止。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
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

internal enum RecordingFinish { Save, Restart, Delete, Cancel }

internal sealed class RecordingController(AppServices services, CaptureService capture, Action<string, string, Action?> notify) : IDisposable
{
    private ScreenRecorder? recorder;
    private TaskCompletionSource<bool>? optionsRequested;
    private CancellationTokenSource? countdownCts;
    private TaskCompletionSource<RecordingFinish>? stopRequested;
    private bool starting;

    public bool IsRecording => recorder is not null;
    /// <summary>上一次录制中是否出现过静音提醒（自检读取）。</summary>
    public bool MicWarningShown { get; private set; }
    /// <summary>录制浮条（自检截图用）。</summary>
    public FloatingBar? Bar { get; private set; }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public async Task ToggleAsync()
    {
        if (recorder is not null)
        {
            stopRequested?.TrySetResult(RecordingFinish.Save);
            return;
        }
        if (starting)
        {
            optionsRequested?.TrySetResult(false);
            countdownCts?.Cancel();
            capture.CancelActiveSelection();
            return;
        }
        starting = true;
        try
        {
            var selection = await capture.AreaAsync();
            if (selection is null) return;
            var region = selection.ScreenRect;
            if (!await ConfirmOptionsAsync(region)) return;
            using var icons = DesktopIcons.HideIf(services.Config.Recording.HideDesktopIcons);
            while (true)
            {
                var countdown = services.Config.Recording.CountdownSeconds;
                if (countdown > 0)
                {
                    using var cts = new CancellationTokenSource();
                    countdownCts = cts;
                    try
                    {
                        if (!await CountdownWindow.RunAsync(countdown, cts.Token)) return;
                    }
                    finally
                    {
                        countdownCts = null;
                    }
                }
                var (_, finish) = await RecordAsync(region, selection.Context);
                if (finish != RecordingFinish.Restart) return;
            }
        }
        finally
        {
            starting = false;
        }
    }

    public void Dispose()
    {
        optionsRequested?.TrySetResult(false);
        countdownCts?.Cancel();
        capture.CancelActiveSelection();
        stopRequested?.TrySetResult(RecordingFinish.Cancel);
        if (Bar is { } bar)
        {
            try { bar.Close(); } catch { }
        }
        DesktopIcons.RestoreAll();
    }

    /// <summary>直接录一块区域（自检用）：不弹录前浮条与倒数，录 duration 后按 finish 结束。保存时返回文件路径，其余返回 null。</summary>
    public async Task<string?> RecordForTestAsync(Int32Rect region, TimeSpan duration, RecordingFinish finish = RecordingFinish.Save, Func<Task>? whileRecording = null)
    {
        var task = RecordAsync(region, new NamingContext("Rockshot", "selftest"));
        var started = DateTime.Now;
        if (whileRecording is not null) await whileRecording();
        var left = duration - (DateTime.Now - started);
        if (left > TimeSpan.Zero) await Task.Delay(left);
        stopRequested?.TrySetResult(finish);
        var (path, _) = await task;
        if (finish == RecordingFinish.Save && path is null) throw new InvalidOperationException("recording failed");
        return path;
    }

    // ============================================================
    // MARK: - Steps
    // ============================================================

    /// <summary>录前浮条。返回 false 表示取消。</summary>
    private async Task<bool> ConfirmOptionsAsync(Int32Rect region)
    {
        var options = services.Config.Recording;
        var result = new TaskCompletionSource<bool>();
        optionsRequested = result;
        var bar = new FloatingBar();
        var frame = new RegionFrame(region);
        var probe = new MicProbe();
        bar.Closed += (_, _) => result.TrySetResult(false);
        frame.Closed += (_, _) => result.TrySetResult(false);
        try
        {
            bar.Status = $"{region.Width} × {region.Height}";
            Button? format = null, system = null, mic = null;
            void Refresh()
            {
                format!.Content = options.Output == RecordingOutput.Gif ? "GIF" : "MP4";
                system!.Content = L10n.T(options.SystemAudio ? "record.systemAudioOn" : "record.systemAudioOff");
                mic!.Content = L10n.T(options.Microphone ? "record.micOn" : "record.micOff");
                system.IsEnabled = mic.IsEnabled = options.Output == RecordingOutput.Video;
                if (options.Microphone && options.Output == RecordingOutput.Video)
                {
                    probe.Start(level => bar.SetMeter(level, L10n.T("record.micCheck")));
                    bar.SetMeter(probe.Available ? 0 : null, L10n.T("record.micCheck"));
                }
                else
                {
                    probe.Dispose();
                    bar.SetMeter(null);
                }
            }
            format = bar.AddButton("", () => { options.Output = options.Output == RecordingOutput.Gif ? RecordingOutput.Video : RecordingOutput.Gif; Refresh(); });
            system = bar.AddButton("", () => { options.SystemAudio = !options.SystemAudio; Refresh(); });
            mic = bar.AddButton("", () => { options.Microphone = !options.Microphone; Refresh(); });
            bar.AddButton(L10n.T("record.cancel"), () => result.TrySetResult(false));
            bar.AddButton(L10n.T("record.start"), () => result.TrySetResult(true), accent: true);
            Refresh();
            bar.PlaceOutside(region);
            frame.ShowAround();
            var confirmed = await result.Task;
            services.SaveConfig();
            return confirmed;
        }
        finally
        {
            optionsRequested = null;
            try { bar.Close(); } catch { }
            try { frame.Close(); } catch { }
            await probe.DisposeAsync();
        }
    }

    private async Task<(string? Path, RecordingFinish Finish)> RecordAsync(Int32Rect region, NamingContext context)
    {
        var options = services.Config.Recording;
        var extension = options.Output == RecordingOutput.Gif ? "gif" : "mp4";
        var directory = AppPaths.Ensure(AppPaths.ExpandHome(services.Config.General.ExportLocation));
        var path = CaptureNaming.Resolve(directory, options.Template, CaptureKind.Recording, DateTime.Now, context, extension);

        var rec = new ScreenRecorder(region, options, path);
        var stop = new TaskCompletionSource<RecordingFinish>();
        recorder = rec;
        stopRequested = stop;
        MicWarningShown = false;
        var listensToMic = options.Output == RecordingOutput.Video && options.Microphone;
        var muted = new MutedMicGuard();
        var discard = new InlineDiscardGuard();
        var dispatcher = Application.Current.Dispatcher;
        if (listensToMic) rec.MicLevel = db => dispatcher.BeginInvoke(() => muted.Record(db, Now));

        var frame = new RegionFrame(region);
        var bar = new FloatingBar(recordingDot: true);
        bar.Closed += (_, _) => stop.TrySetResult(RecordingFinish.Cancel);
        frame.Closed += (_, _) => stop.TrySetResult(RecordingFinish.Cancel);
        frame.ShowAround();
        Bar = bar;
        bar.Status = "00:00";
        Button? pause = null, redo = null, delete = null;
        void RefreshDiscard()
        {
            redo!.Content = L10n.T(discard.Armed == DiscardAction.Restart ? "record.redoConfirm" : "record.redo");
            delete!.Content = L10n.T(discard.Armed == DiscardAction.Delete ? "record.deleteConfirm" : "record.delete");
        }
        void Discard(DiscardAction action)
        {
            var decision = discard.Tap(action, (int)rec.Elapsed.TotalSeconds, Now);
            if (decision == DiscardDecision.Armed) { RefreshDiscard(); bar.PlaceOutside(region); return; }
            stop.TrySetResult(action == DiscardAction.Restart ? RecordingFinish.Restart : RecordingFinish.Delete);
        }
        pause = bar.AddButton(L10n.T("record.pause"), () =>
        {
            if (rec.IsPaused) { rec.Resume(); muted.Resume(Now); }
            else { rec.Pause(); muted.Pause(Now); }
            pause!.Content = L10n.T(rec.IsPaused ? "record.resume" : "record.pause");
        });
        redo = bar.AddButton("", () => Discard(DiscardAction.Restart));
        delete = bar.AddButton("", () => Discard(DiscardAction.Delete));
        bar.AddButton(L10n.T("record.stop"), () => stop.TrySetResult(RecordingFinish.Save), accent: true);
        bar.NoticeClicked = () => { muted.Dismiss(); bar.Notice = null; bar.PlaceOutside(region); };
        RefreshDiscard();
        bar.PlaceOutside(region);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        var blink = false;
        timer.Tick += (_, _) =>
        {
            bar.Status = RecordingMath.FormatElapsed(rec.Elapsed);
            blink = !blink;
            bar.SetDotOpacity(rec.IsPaused ? 0.3 : blink ? 1 : 0.55);
            var armed = discard.Armed;
            discard.Prune(Now);
            var relayout = armed != discard.Armed;
            if (armed != discard.Armed) RefreshDiscard();
            muted.EvaluateElapsed(Now);
            var warning = muted.IsWarningVisible ? L10n.T("record.micSilent") : null;
            if (warning != bar.Notice)
            {
                bar.Notice = warning;
                MicWarningShown |= warning is not null;
                relayout = true;
            }
            if (relayout) bar.PlaceOutside(region);
        };
        try
        {
            rec.Start();
            if (listensToMic) muted.Start(Now);
            timer.Start();
            var finish = await stop.Task;
            timer.Stop();
            bar.Status = L10n.T(finish == RecordingFinish.Save ? "record.saving" : "record.discarding");
            var output = await rec.StopAsync();
            if (finish != RecordingFinish.Save)
            {
                TryDelete(output);
                if (finish == RecordingFinish.Delete) notify(L10n.T("record.discarded"), Path.GetFileName(output), null);
                return (null, finish);
            }
            if (!File.Exists(output) || new FileInfo(output).Length == 0) throw new InvalidOperationException("empty recording");
            ClipboardWriter.WriteFiles([output], ingest: true);
            notify(L10n.T("record.saved"), Path.GetFileName(output),
                () => ShellOpen.RevealFile(output));
            return (output, finish);
        }
        catch (Exception e)
        {
            Log.Error("Recording failed", e);
            notify(L10n.T("record.failed"), e.Message, null);
            return (null, RecordingFinish.Save);
        }
        finally
        {
            timer.Stop();
            muted.Reset();
            stopRequested = null;
            recorder = null;
            Bar = null;
            try { bar.Close(); } catch { }
            try { frame.Close(); } catch { }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) { Log.Warn($"Discard recording {path}: {e.Message}"); }
    }
}

/// <summary>录制期间隐藏桌面图标；Dispose 时只恢复自己藏起来的，用户本来就关着图标时不动。</summary>
internal sealed class DesktopIcons : IDisposable
{
    private static IntPtr activeHidden;
    private IntPtr hidden;

    public static DesktopIcons HideIf(bool enabled)
    {
        var icons = new DesktopIcons();
        if (!enabled) return icons;
        var list = Native.DesktopIconList();
        if (list != IntPtr.Zero && Native.IsWindowVisible(list))
        {
            Native.ShowWindow(list, Native.SW_HIDE);
            icons.hidden = list;
            Interlocked.Exchange(ref activeHidden, list);
        }
        else Log.Warn("Desktop icon list not found or already hidden");
        return icons;
    }

    public bool IsHiding => Volatile.Read(ref hidden) != IntPtr.Zero;

    /// <summary>进程退出或未捕获异常时无条件恢复本进程隐藏过的桌面图标。</summary>
    public static void RestoreAll()
    {
        var h = Interlocked.Exchange(ref activeHidden, IntPtr.Zero);
        if (h != IntPtr.Zero)
            Native.ShowWindow(h, Native.SW_SHOW);
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref hidden, IntPtr.Zero);
        if (h == IntPtr.Zero) return;
        Interlocked.CompareExchange(ref activeHidden, IntPtr.Zero, h);
        Native.ShowWindow(h, Native.SW_SHOW);
    }
}
