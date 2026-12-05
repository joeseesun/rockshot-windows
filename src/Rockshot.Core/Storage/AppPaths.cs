/**
 * [INPUT]: 依赖环境变量 LOCALAPPDATA、USERPROFILE、ROCKSHOT_DATA_DIR、ROCKSHOT_CONFIG
 * [OUTPUT]: AppPaths（数据目录、日志、数据库、剪贴载荷、临时截图、配置文件路径）
 * [POS]: 全部磁盘路径的唯一出处。路径约定见 macOS 仓库 docs/spec/CROSS_PLATFORM.md 第 1 节。
 *        ROCKSHOT_DATA_DIR / ROCKSHOT_CONFIG 只给测试与 CI 自检隔离数据用。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Storage;

public sealed class AppPaths
{
    public string DataDir { get; }
    public string ConfigFile { get; }

    public AppPaths(string dataDir, string configFile)
    {
        DataDir = dataDir;
        ConfigFile = configFile;
    }

    public static AppPaths Default()
    {
        var data = Environment.GetEnvironmentVariable("ROCKSHOT_DATA_DIR");
        if (string.IsNullOrWhiteSpace(data))
            data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rockshot");
        var config = Environment.GetEnvironmentVariable("ROCKSHOT_CONFIG");
        if (string.IsNullOrWhiteSpace(config))
            config = Path.Combine(HomeDir, ".config", "rockshot", "config.toml");
        return new AppPaths(data, config);
    }

    public static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string LogsDir => Ensure(Path.Combine(DataDir, "Logs"));
    public string DatabaseFile => Path.Combine(Ensure(DataDir), "library.sqlite");
    public string ClipPayloadDir => Ensure(Path.Combine(DataDir, "ClipboardLibrary"));
    /// <summary>未保存到导出目录的截图。保留策略清理这里的文件。</summary>
    public string TempCapturesDir => Ensure(Path.Combine(DataDir, "Captures"));

    /// <summary>把 ~ 展开为用户主目录。两端配置文件都这样写导出目录。</summary>
    public static string ExpandHome(string path) =>
        path == "~" ? HomeDir
        : path.StartsWith("~/") || path.StartsWith("~\\") ? Path.Combine(HomeDir, path[2..])
        : path;

    public static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
