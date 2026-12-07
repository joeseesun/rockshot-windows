/**
 * [INPUT]: 依赖 Rockshot.Core（AppPaths、ConfigStore、LibraryStore、PayloadStore）、Clipboard/*、Shell/*、Infrastructure/Log
 * [OUTPUT]: AppServices（组合根：配置、资料库、监听、快捷键、托盘的唯一实例与 SaveConfig）
 * [POS]: 应用层的依赖装配点。窗口与控制器从这里取服务，不自己 new 存储或监听器。
 *        配置对象只有一份；任何修改后调用 SaveConfig，它写盘并重新应用快捷键与开机启动。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Config;
using Rockshot.Core.Storage;

namespace Rockshot.App.Shell;

internal sealed class AppServices : IDisposable
{
    public static AppServices Current { get; private set; } = null!;

    public AppPaths Paths { get; }
    public ConfigStore ConfigStore { get; }
    public RockshotConfig Config { get; private set; }
    public IReadOnlyList<ConfigIssue> ConfigIssues { get; }
    public LibraryStore Store { get; }
    public ClipLibrary Library { get; }
    public MessageWindow Messages { get; }
    public ClipboardMonitor ClipboardMonitor { get; }
    public HotkeyManager Hotkeys { get; }

    /// <summary>配置保存后触发；设置页以外的窗口据此刷新。</summary>
    public event Action? ConfigChanged;

    public AppServices(AppPaths paths)
    {
        Current = this;
        Paths = paths;
        Log.Initialize(paths.LogsDir);
        Log.Info($"Rockshot {AppInfo.Version} starting data={paths.DataDir}");

        ConfigStore = new ConfigStore(paths.ConfigFile);
        Config = ConfigStore.Load(out var issues);
        ConfigIssues = issues;
        foreach (var issue in issues) Log.Warn($"Config issue {issue.Key}: {issue.Message}");
        L10n.SetLanguage(Config.General.Language);

        Store = new LibraryStore(paths.DatabaseFile);
        Library = new ClipLibrary(Store, new PayloadStore(paths.ClipPayloadDir), () => Config);
        Messages = new MessageWindow();
        ClipboardMonitor = new ClipboardMonitor(Messages, Library, () => Config);
        Hotkeys = new HotkeyManager(Messages);
    }

    public void SaveConfig()
    {
        L10n.SetLanguage(Config.General.Language);
        try
        {
            ConfigStore.Save(Config);
        }
        catch (IOException e)
        {
            Log.Error("Config save failed", e);
        }
        Hotkeys.Apply(Config.Shortcuts);
        if (StartupRegistration.IsEnabled != Config.General.StartAtLogin) StartupRegistration.Set(Config.General.StartAtLogin);
        ConfigChanged?.Invoke();
    }

    /// <summary>导入成功后替换整份配置。</summary>
    public void ReplaceConfig(RockshotConfig config)
    {
        Config = config;
        SaveConfig();
    }

    public void Dispose()
    {
        ClipboardMonitor.Stop();
        Hotkeys.Suspend();
        Messages.Dispose();
        Store.Dispose();
    }
}

internal static class AppInfo
{
    public static string Version =>
        typeof(AppInfo).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    public const string RepositoryUrl = "https://github.com/joeseesun/rockshot-windows";
    public const string MacRepositoryUrl = "https://github.com/joeseesun/rockshot";
}
