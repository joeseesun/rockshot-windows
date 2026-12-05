/**
 * [INPUT]: 依赖 System.Windows.Interop.HwndSource、Infrastructure/Native
 * [OUTPUT]: MessageWindow（隐藏的消息窗口，转发 WM_HOTKEY 与 WM_CLIPBOARDUPDATE）
 * [POS]: 全局快捷键与剪贴板监听共用的唯一消息窗口。HotkeyManager 与 ClipboardMonitor 只订阅它的事件，
 *        不各自建窗口。窗口是 message-only（父窗口 HWND_MESSAGE），不可见、不进 Alt+Tab。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows.Interop;
using Rockshot.App.Infrastructure;

namespace Rockshot.App.Shell;

internal sealed class MessageWindow : IDisposable
{
    private readonly HwndSource source;

    public IntPtr Handle => source.Handle;
    public event Action<int>? Hotkey;
    public event Action? ClipboardUpdated;

    public MessageWindow()
    {
        var parameters = new HwndSourceParameters("RockshotMessageWindow")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        source = new HwndSource(parameters);
        source.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_HOTKEY:
                Hotkey?.Invoke(wParam.ToInt32());
                handled = true;
                break;
            case Native.WM_CLIPBOARDUPDATE:
                ClipboardUpdated?.Invoke();
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    public void Dispose() => source.Dispose();
}
