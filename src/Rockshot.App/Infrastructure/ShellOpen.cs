/**
 * [INPUT]: 依赖 System.Diagnostics.Process、WPF Window / CommonDialog 与 Infrastructure/Log
 * [OUTPUT]: ShellOpen（安全带引号调用 explorer.exe / 默认程序打开文件含记事本兜底 / 打开链接）、DialogOwner（为系统与自定义模态框解析可见宿主窗口）
 * [POS]: 全应用外部进程、资源管理器与系统模态对话框宿主的统一出口，避免路径未加引号崩溃或无主模态框躲在标注窗/置顶贴图后面。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Rockshot.App.Infrastructure;

internal static class ShellOpen
{
    public static void OpenFolder(string dir)
    {
        try
        {
            Process.Start("explorer.exe", $"\"{dir}\"");
        }
        catch (Exception ex)
        {
            Log.Warn($"Open folder failed '{dir}': {ex.Message}");
        }
    }

    public static void RevealFile(string path)
    {
        try
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex)
        {
            Log.Warn($"Reveal file failed '{path}': {ex.Message}");
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Open URL failed '{url}': {ex.Message}");
        }
    }

    public static void OpenFileWithNotepadFallback(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Open file failed '{path}', falling back to notepad: {ex.Message}");
            try
            {
                Process.Start("notepad.exe", $"\"{path}\"");
            }
            catch (Exception fallbackEx)
            {
                Log.Warn($"Open file in notepad failed '{path}': {fallbackEx.Message}");
            }
        }
    }
}

internal static class DialogOwner
{
    public static Window? Resolve(Window? preferred = null)
    {
        if (IsUsable(preferred)) return preferred;
        var windows = Application.Current?.Windows.OfType<Window>().Where(IsUsable).ToList();
        if (windows is not { Count: > 0 }) return null;
        return windows.FirstOrDefault(w => w.IsActive)
            ?? windows.FirstOrDefault(w => w is Annotate.AnnotateWindow or Composer.ComposerWindow or Settings.SettingsWindow)
            ?? windows.FirstOrDefault(w => w is Ocr.OcrResultCard or Translate.TranslationCard)
            ?? windows.FirstOrDefault(w => w.Topmost)
            ?? windows[0];
    }

    public static bool? ShowDialog(CommonDialog dialog, Window? preferred = null)
    {
        if (Resolve(preferred) is { } owner)
        {
            if (!owner.IsActive) owner.Activate();
            return dialog.ShowDialog(owner);
        }

        var cursor = System.Windows.Forms.Cursor.Position;
        var temp = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Opacity = 0,
            Topmost = true,
            Width = 1,
            Height = 1,
            Left = cursor.X,
            Top = cursor.Y,
        };
        try
        {
            temp.Show();
            temp.Activate();
            return dialog.ShowDialog(temp);
        }
        finally
        {
            try { temp.Close(); } catch { }
        }
    }

    private static bool IsUsable(Window? w) =>
        w is { IsVisible: true, WindowState: not WindowState.Minimized }
        && w is not Recording.RegionFrame
        && w is not Pin.PinEdgeTab
        && new WindowInteropHelper(w).Handle != IntPtr.Zero;
}
