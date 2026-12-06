/**
 * [INPUT]: 依赖 Shell/MessageWindow 的 ClipboardUpdated、Clipboard/ClipboardIO、Clipboard/ClipLibrary、Infrastructure/Native、Rockshot.Core.Clips.ClipboardCapturePolicy
 * [OUTPUT]: ClipboardMonitor（Start / Stop、Paused / PauseFor / Resume、RemainingPauseMinutes、IgnoreNext）
 * [POS]: 剪贴板到资料库的入口。事件驱动（AddClipboardFormatListener），不轮询。
 *        连续变化合并为一次读取（120ms 防抖），因为很多程序一次复制会多次写剪贴板。
 *        跳过：暂停中（支持定时自动恢复）、忽略下一次、自写抑制序号、隐私声明、来源与内容体积守卫。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;

namespace Rockshot.App.Clipboard;

internal sealed class ClipboardMonitor
{
    public static readonly TimeSpan TimedPauseDuration = TimeSpan.FromMinutes(30);

    private readonly MessageWindow window;
    private readonly ClipLibrary library;
    private readonly Func<RockshotConfig> config;
    private readonly DispatcherTimer debounce;
    private readonly DispatcherTimer pauseTimer;
    private bool listening;
    private bool ignoreNext;
    private bool paused;

    public bool Paused
    {
        get => paused;
        set
        {
            if (!value) ClearPauseTimer();
            if (paused == value) return;
            paused = value;
            PauseStateChanged?.Invoke();
        }
    }

    public DateTimeOffset? PausedUntil { get; private set; }

    public int? RemainingPauseMinutes =>
        paused && PausedUntil is { } until && until > DateTimeOffset.Now
            ? Math.Max(1, (int)Math.Ceiling((until - DateTimeOffset.Now).TotalMinutes))
            : null;

    /// <summary>每次成功入库后触发；自检用它等待结果。</summary>
    public event Action? Ingested;

    /// <summary>暂停或定时恢复状态变更时触发，托盘菜单据此刷新勾选态。</summary>
    public event Action? PauseStateChanged;

    public ClipboardMonitor(MessageWindow window, ClipLibrary library, Func<RockshotConfig> config)
    {
        this.window = window;
        this.library = library;
        this.config = config;
        debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        debounce.Tick += (_, _) =>
        {
            debounce.Stop();
            Capture();
        };
        pauseTimer = new DispatcherTimer(DispatcherPriority.Background);
        pauseTimer.Tick += (_, _) => Resume();
        window.ClipboardUpdated += () =>
        {
            debounce.Stop();
            debounce.Start();
        };
    }

    public void Start()
    {
        if (listening) return;
        listening = Native.AddClipboardFormatListener(window.Handle);
        Log.Info($"Clipboard listener started={listening}");
    }

    public void Stop()
    {
        if (!listening) return;
        Native.RemoveClipboardFormatListener(window.Handle);
        listening = false;
    }

    public void PauseFor(TimeSpan duration)
    {
        pauseTimer.Stop();
        PausedUntil = DateTimeOffset.Now.Add(duration);
        pauseTimer.Interval = duration;
        pauseTimer.Start();
        paused = true;
        PauseStateChanged?.Invoke();
    }

    public void Resume()
    {
        ClearPauseTimer();
        if (!paused) return;
        paused = false;
        PauseStateChanged?.Invoke();
    }

    private void ClearPauseTimer()
    {
        pauseTimer.Stop();
        PausedUntil = null;
    }

    public void IgnoreNext() => ignoreNext = true;

    private void Capture()
    {
        if (paused && PausedUntil is { } until && until <= DateTimeOffset.Now) Resume();
        var cfg = config().Clipboard;
        if (!cfg.Enabled || Paused) return;
        if (ignoreNext)
        {
            ignoreNext = false;
            return;
        }
        var seq = Native.GetClipboardSequenceNumber();
        if (seq == ClipboardWriter.SuppressedSequence) return;
        var isOwnWrite = seq != 0 && seq == ClipboardWriter.OwnedIngestSequence;

        var started = Environment.TickCount64;
        var raw = ClipboardReader.Read(cfg, isOwnWrite);
        if (raw is null) return;
        var snapshot = ClipboardCapturePolicy.Apply(raw, cfg, isOwnWrite);
        if (snapshot is null) return;
        try
        {
            library.Ingest(snapshot);
            Log.Info($"Clipboard captured duration_ms={Environment.TickCount64 - started}");
            Ingested?.Invoke();
        }
        catch (Exception e)
        {
            Log.Error("Clipboard ingest failed", e);
        }
    }
}
