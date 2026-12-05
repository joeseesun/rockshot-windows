/**
 * [INPUT]: 依赖 Velopack（UpdateManager、GithubSource）、Shell/AppInfo、Infrastructure/Log 与 L10n
 * [OUTPUT]: UpdateService（StartBackgroundChecks 启动后与每天检查、CheckInteractiveAsync 手动检查并安装）
 * [POS]: Sparkle 的 Windows 对应物。更新源是 rockshot-windows 的 GitHub Releases（stable 通道）。
 *        开发版（未经 Velopack 安装）跳过检查。发现新版先静默下载，再由用户点击通知重启安装。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Velopack;
using Velopack.Sources;

namespace Rockshot.App.Updates;

internal static class UpdateService
{
    private static UpdateManager? manager;
    private static UpdateInfo? pending;

    private static UpdateManager? Manager
    {
        get
        {
            if (manager is not null) return manager;
            try
            {
                manager = new UpdateManager(new GithubSource(AppInfo.RepositoryUrl, null, false));
            }
            catch (Exception e)
            {
                Log.Warn($"Update manager unavailable: {e.Message}");
            }
            return manager;
        }
    }

    public static bool IsInstalled => Manager?.IsInstalled == true;

    /// <summary>启动 15 秒后检查一次，之后每 24 小时一次。有更新时调用 onReady。</summary>
    public static void StartBackgroundChecks(Action<string> onReady)
    {
        if (!IsInstalled) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(15));
            while (true)
            {
                if (await DownloadIfAvailableAsync() is { } version) onReady(version);
                await Task.Delay(TimeSpan.FromHours(24));
            }
        });
    }

    private static async Task<string?> DownloadIfAvailableAsync()
    {
        try
        {
            var m = Manager!;
            var info = await m.CheckForUpdatesAsync();
            if (info is null) return null;
            await m.DownloadUpdatesAsync(info);
            pending = info;
            Log.Info($"Update downloaded {info.TargetFullRelease.Version}");
            return info.TargetFullRelease.Version.ToString();
        }
        catch (Exception e)
        {
            Log.Warn($"Update check failed: {e.Message}");
            return null;
        }
    }

    /// <summary>重启并安装已下载的更新。</summary>
    public static void ApplyAndRestart()
    {
        if (pending is not null) Manager?.ApplyUpdatesAndRestart(pending);
    }

    /// <summary>设置页「立即检查」：返回给用户看的状态文字；有更新时下载后直接重启安装。</summary>
    public static async Task<string> CheckInteractiveAsync()
    {
        if (!IsInstalled) return L10n.T("update.devBuild");
        var version = await DownloadIfAvailableAsync();
        if (version is null) return L10n.T("update.upToDate");
        ApplyAndRestart();
        return string.Format(L10n.T("update.installing"), version);
    }
}
