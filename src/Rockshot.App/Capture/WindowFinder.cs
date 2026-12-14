/**
 * [INPUT]: 依赖 Infrastructure/Native（EnumWindows、DWM 边界、进程路径）
 * [OUTPUT]: WindowCandidate、WindowFinder（List 按 Z 序列出可截窗口、Foreground、AppNameOf）
 * [POS]: 选区覆盖层「悬停吸附窗口」与「当前窗口截图」的数据源。
 *        必须在覆盖层上屏之前调用 List，否则会把覆盖层自己列进去。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using System.Windows;
using Rockshot.App.Infrastructure;

namespace Rockshot.App.Capture;

internal sealed record WindowCandidate(IntPtr Handle, Int32Rect Bounds, string Title, string? ProcessPath)
{
    public string AppName => WindowFinder.AppNameOf(ProcessPath);
}

internal static class WindowFinder
{
    /// <summary>这些类名是桌面、任务栏与系统浮层，不当作可截窗口。</summary>
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
    };

    /// <summary>可见顶层窗口，前到后。includeSelf 为 true 时允许吸附 Rockshot 自身窗口（跳过防截屏浮层）。</summary>
    public static List<WindowCandidate> List(bool includeSelf = false)
    {
        var self = Environment.ProcessId;
        var result = new List<WindowCandidate>();
        Native.EnumWindows((hWnd, _) =>
        {
            if (!Native.IsWindowVisible(hWnd) || Native.IsIconic(hWnd) || Native.IsCloaked(hWnd)) return true;
            Native.GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == self && (!includeSelf || Native.IsExcludedFromCapture(hWnd))) return true;
            if (IgnoredClasses.Contains(Native.ClassName(hWnd))) return true;
            var ex = Native.GetWindowLong(hWnd, Native.GWL_EXSTYLE);
            var title = Native.WindowTitle(hWnd);
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && title.Length == 0) return true;
            var r = Native.VisibleBounds(hWnd);
            if (r.Width < 20 || r.Height < 20) return true;
            result.Add(new WindowCandidate(hWnd, new Int32Rect(r.Left, r.Top, r.Width, r.Height), title, Native.ProcessPath(hWnd)));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public static WindowCandidate? Foreground(bool includeSelf = false)
    {
        var hWnd = Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT);
        if (hWnd == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(hWnd, out var pid);
        if (pid == Environment.ProcessId && (!includeSelf || Native.IsExcludedFromCapture(hWnd))) return null;
        if (IgnoredClasses.Contains(Native.ClassName(hWnd))) return null;
        var r = Native.VisibleBounds(hWnd);
        return new WindowCandidate(hWnd, new Int32Rect(r.Left, r.Top, r.Width, r.Height), Native.WindowTitle(hWnd), Native.ProcessPath(hWnd));
    }

    /// <summary>进程的显示名：FileDescription，退回 exe 名。</summary>
    public static string AppNameOf(string? processPath)
    {
        if (string.IsNullOrEmpty(processPath)) return "";
        try
        {
            var description = FileVersionInfo.GetVersionInfo(processPath).FileDescription;
            if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
        }
        catch (FileNotFoundException) { }
        return Path.GetFileNameWithoutExtension(processPath);
    }
}
