/**
 * [INPUT]: 依赖 System.Diagnostics.Process 与 Infrastructure/Log
 * [OUTPUT]: ShellOpen（安全带引号调用 explorer.exe / 默认程序打开文件含记事本兜底 / 打开链接，全部捕获异常并记录 Log.Warn）
 * [POS]: 全应用外部进程与资源管理器调用的统一出口，避免路径含空格未加引号或无文件关联时崩溃。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;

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
