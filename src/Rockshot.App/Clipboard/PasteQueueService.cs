/**
 * [INPUT]: 依赖 Rockshot.Core.Clips.PasteQueue（状态机）、Clipboard/ClipLibrary（Copy 写剪贴板、Changed、Feed）、Clipboard/ClipLibrary 的 Paster.SendCtrlV、
 *          Capture/FloatingBar（胶囊）、Shell/AppServices（paste_queue_order 读写）、Infrastructure/Native（序号、低级键盘钩子）与 L10n
 * [OUTPUT]: PasteQueueService（Enqueue、StartCollecting、Queue）、PasteKeyHook（IPasteKeyObserver 的 WH_KEYBOARD_LL 实现）
 * [POS]: 连续粘贴栈的应用层：把 Core 状态机接到真实剪贴板、真实按键与屏幕底部的胶囊上。
 *        胶囊不抢焦点，点「粘贴下一项」时 Ctrl+V 落在用户正在用的程序里。
 *        键盘钩子只在队列非空时装上，只看用户真按的 Ctrl+V（跳过 SendInput 注入的按键），走完即卸。
 *        连续收集时，每次资料库变化都把新条目交给状态机按时间追加。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.Core.Clips;

namespace Rockshot.App.Clipboard;

internal sealed class PasteQueueService
{
    private readonly ClipLibrary library;
    private readonly AppServices services;
    private FloatingBar? bar;
    private Button? orderButton, collectButton;

    public PasteQueue Queue { get; }
    /// <summary>底部胶囊（自检截图用）；队列不活跃时为 null。</summary>
    public FloatingBar? Bar => bar;

    public PasteQueueService(ClipLibrary library, AppServices services)
    {
        this.library = library;
        this.services = services;
        var dispatcher = Application.Current.Dispatcher;
        Queue = new PasteQueue(new SystemOutput(library), new PasteKeyHook(), services.Config.Clipboard.PasteQueueOrder,
            schedule: (delay, work) =>
            {
                var timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = delay };
                timer.Tick += (_, _) => { timer.Stop(); work(); };
                timer.Start();
            });
        Queue.Changed += Render;
        library.Changed += () => dispatcher.BeginInvoke(() =>
        {
            if (Queue.IsCollecting) Queue.Collect(library.Feed());
        });
    }

    public int Enqueue(IEnumerable<FeedItem> items) => Queue.Enqueue(items);

    public void StartCollecting() => Queue.SetCollecting(true);

    // ============================================================
    // MARK: - Capsule
    // ============================================================

    private void Render()
    {
        if (!Queue.IsActive)
        {
            bar?.Close();
            bar = null;
            return;
        }
        if (bar is null)
        {
            bar = new FloatingBar();
            bar.AddButton(L10n.T("queue.pasteNext"), () => Queue.PasteNext(), accent: true);
            bar.AddButton(L10n.T("queue.skip"), Queue.Skip);
            orderButton = bar.AddButton("", () =>
            {
                Queue.ToggleOrder();
                services.Config.Clipboard.PasteQueueOrder = Queue.Order;
                services.SaveConfig();
            });
            collectButton = bar.AddButton("", Queue.ToggleCollecting);
            bar.AddButton("✕", Queue.Stop);
        }
        orderButton!.Content = Queue.Order == PasteQueueOrder.Fifo ? "FIFO" : "LIFO";
        orderButton.ToolTip = L10n.T(Queue.Order == PasteQueueOrder.Fifo ? "queue.fifo" : "queue.lifo");
        collectButton!.Content = L10n.T(Queue.IsCollecting ? "queue.collecting" : "queue.collect");
        bar.Status = Status();
        bar.PlaceBottomCenter();
    }

    private string Status()
    {
        if (Queue.Next is not { } next)
            return L10n.T(Queue.IsCollecting ? "queue.waiting" : "queue.empty");
        var title = next.Title.ReplaceLineEndings(" ").Trim();
        if (title.Length > 28) title = title[..28] + "…";
        return $"[{Queue.Position}/{Queue.TotalCount}]  {title}";
    }

    // ============================================================
    // MARK: - System output
    // ============================================================

    private sealed class SystemOutput(ClipLibrary library) : IPasteQueueOutput
    {
        public bool Write(FeedItem item) => library.Copy(item);
        public void SendPaste() => Paster.SendCtrlV();
        public uint ChangeCount => Native.GetClipboardSequenceNumber();
    }
}

/// <summary>全局低级键盘钩子：用户真按 Ctrl+V 时回调（SendInput 注入的跳过）。回调在界面线程，钩子线程不阻塞。</summary>
internal sealed class PasteKeyHook : IPasteKeyObserver
{
    private IntPtr hook;
    private Native.LowLevelKeyboardProc? proc;
    private Action? onPaste;

    public void Start(Action onPasteKey)
    {
        onPaste = onPasteKey;
        if (hook != IntPtr.Zero) return;
        proc = Callback;   // 保持委托存活，防止被 GC 回收后钩子崩溃
        hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, proc, Native.GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero) Log.Warn($"Paste key hook failed: {Marshal.GetLastWin32Error()}");
    }

    public void Stop()
    {
        if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
        onPaste = null;
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam == Native.WM_KEYDOWN || wParam == Native.WM_SYSKEYDOWN))
        {
            var info = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if (info.vkCode == Native.VK_V && (info.flags & Native.LLKHF_INJECTED) == 0
                && (Native.GetAsyncKeyState(Native.VK_CONTROL) & 0x8000) != 0 && onPaste is { } handler)
                Application.Current.Dispatcher.BeginInvoke(handler);
        }
        return Native.CallNextHookEx(hook, code, wParam, lParam);
    }
}
