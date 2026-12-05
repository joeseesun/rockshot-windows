/**
 * [INPUT]: 依赖 Shell/MessageWindow 的 ClipboardUpdated、Clipboard/ClipboardIO、Clipboard/ClipLibrary、Infrastructure/Native
 * [OUTPUT]: ClipboardMonitor（Start / Stop、Paused、IgnoreNext）
 * [POS]: 剪贴板到资料库的入口。事件驱动（AddClipboardFormatListener），不轮询。
 *        连续变化合并为一次读取（120ms 防抖），因为很多程序一次复制会多次写剪贴板。
 *        跳过：暂停中、忽略下一次、ClipboardWriter 标记的自写序号、隐私声明、排除名单应用。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.Core.Config;

namespace Rockshot.App.Clipboard;

internal sealed class ClipboardMonitor
{
    private readonly MessageWindow window;
    private readonly ClipLibrary library;
    private readonly Func<RockshotConfig> config;
    private readonly DispatcherTimer debounce;
    private bool listening;
    private bool ignoreNext;

    public bool Paused { get; set; }

    /// <summary>每次成功入库后触发；自检用它等待结果。</summary>
    public event Action? Ingested;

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

    public void IgnoreNext() => ignoreNext = true;

    private void Capture()
    {
        if (!config().Clipboard.Enabled || Paused) return;
        if (ignoreNext)
        {
            ignoreNext = false;
            return;
        }
        if (Native.GetClipboardSequenceNumber() == ClipboardWriter.SuppressedSequence) return;

        var started = Environment.TickCount64;
        var snapshot = ClipboardReader.Read(config().Clipboard.ExcludedApps);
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
