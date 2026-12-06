/**
 * [INPUT]: 依赖 Microsoft.Win32.Registry（HKCU）
 * [OUTPUT]: StartupRegistration（开机启动开关）、UrlProtocol（rockshot:// 注册与注销）、SystemTheme（是否深色）
 * [POS]: 写注册表与读系统外观的唯一位置。开机启动指向 Velopack 的根目录启动器，
 *        它在每次更新后仍然有效；开发版直接指向当前 exe。rockshot:// 同样指向启动器，每次启动校正一次；
 *        卸载时由 Program 的 Velopack 钩子注销两者，不留注册表残留。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Microsoft.Win32;

namespace Rockshot.App.Shell;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Rockshot";

    /// <summary>Velopack 安装布局为 root\current\Rockshot.exe，root\Rockshot.exe 是跨版本稳定的启动器。</summary>
    public static string LauncherPath
    {
        get
        {
            var exe = Environment.ProcessPath ?? "";
            var dir = Path.GetDirectoryName(exe) ?? "";
            if (Path.GetFileName(dir).Equals("current", StringComparison.OrdinalIgnoreCase))
            {
                var stub = Path.Combine(Path.GetDirectoryName(dir)!, Path.GetFileName(exe));
                if (File.Exists(stub)) return stub;
            }
            return exe;
        }
    }

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{LauncherPath}\" --background");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

/// <summary>HKCU\Software\Classes\rockshot：浏览器、脚本、快捷方式打开 rockshot:// 链接时启动或转发给 Rockshot。</summary>
internal static class UrlProtocol
{
    private const string KeyPath = @"Software\Classes\" + Rockshot.Core.Input.DeepLink.Scheme;

    private static string Command => $"\"{StartupRegistration.LauncherPath}\" \"%1\"";

    /// <summary>不存在或指向旧路径时重写；已正确则不动注册表。</summary>
    public static void Ensure()
    {
        try
        {
            using (var existing = Registry.CurrentUser.OpenSubKey(KeyPath + @"\shell\open\command"))
                if (existing?.GetValue(null) as string == Command) return;
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue(null, "URL:Rockshot");
            key.SetValue("URL Protocol", "");
            using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{StartupRegistration.LauncherPath}\",0");
            using var command = key.CreateSubKey(@"shell\open\command");
            command.SetValue(null, Command);
        }
        catch (Exception e)
        {
            Infrastructure.Log.Warn($"URL protocol registration failed: {e.Message}");
        }
    }

    public static void Remove() => Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);
}

internal static class SystemTheme
{
    public static bool IsDark
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
    }
}
