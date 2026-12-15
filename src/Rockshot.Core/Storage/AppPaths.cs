/**
 * [INPUT]: 依赖环境变量 LOCALAPPDATA、USERPROFILE、ROCKSHOT_DATA_DIR、ROCKSHOT_CONFIG
 * [OUTPUT]: AppPaths（数据目录、日志、数据库、剪贴载荷、临时截图、配置文件路径、IsUncPath 网络路径判定与无阻塞初始目录解析）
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

    /// <summary>默认截图导出位置（与 macOS 约定保持一致）。</summary>
    public const string DefaultExportLocation = "~/Pictures/Rockshot";

    /// <summary>清洗配置中的导出目录文本（去首尾空白与引号，空串回退默认值）。</summary>
    public static string NormalizeExportLocation(string? path)
    {
        var trimmed = (path ?? "").Trim().Trim('"').Trim();
        if (trimmed.Length == 0) return DefaultExportLocation;
        if (trimmed == "~" || trimmed.StartsWith("~/") || trimmed.StartsWith("~\\"))
        {
            var suffix = trimmed.Length <= 2 ? "" : trimmed[2..].Replace('\\', '/').Trim('/');
            return suffix.Length == 0 ? "~" : "~/" + suffix;
        }
        var normalized = trimmed
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root) && normalized.Length > root.Length)
            normalized = normalized.TrimEnd(Path.DirectorySeparatorChar);
        return normalized;
    }

    /// <summary>把 ~ 展开为用户主目录并规范为当前系统分隔符，避免混合斜杠导致 Windows 文件夹对话框失败。</summary>
    public static string ExpandHome(string path)
    {
        var trimmed = (path ?? "").Trim().Trim('"').Trim();
        if (trimmed.Length == 0) trimmed = DefaultExportLocation;
        if (trimmed == "~") return HomeDir;
        if (trimmed.StartsWith("~/") || trimmed.StartsWith("~\\"))
        {
            var sub = trimmed[2..]
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar);
            return sub.Length == 0 ? HomeDir : Path.Combine(HomeDir, sub);
        }
        return trimmed
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
    }

    /// <summary>判断路径是否为 UNC / SMB 网络路径（\\server\share、//server/share、\\?\UNC\...），UI 线程不应同步探测磁盘。</summary>
    public static bool IsUncPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.Trim().Trim('"').Trim();
        if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal) || trimmed.StartsWith("//?/", StringComparison.Ordinal))
        {
            var rest = trimmed[4..];
            return rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("UNC/", StringComparison.OrdinalIgnoreCase);
        }
        return (trimmed.Length >= 2 && trimmed[0] == '\\' && trimmed[1] == '\\')
            || (trimmed.Length >= 2 && trimmed[0] == '/' && trimmed[1] == '/');
    }

    /// <summary>
    /// 为 OpenFolderDialog 解析安全可用的 InitialDirectory：
    /// 先展开 ~ 并统一分隔符，若目标目录尚未创建则向上回退到最近的已存在父目录，
    /// 彻底避免 IFileOpenDialog 因目录不存在或含正斜杠抛 COMException；遇到 UNC 网络路径直接回退本机目录避免 UI 线程阻塞。
    /// </summary>
    public static string ResolveInitialDirectory(string? configuredPath)
    {
        if (!IsUncPath(configuredPath))
        {
            var expanded = ExpandHome(NormalizeExportLocation(configuredPath));
            if (!IsUncPath(expanded))
            {
                try
                {
                    var current = Path.GetFullPath(expanded);
                    while (!string.IsNullOrEmpty(current))
                    {
                        if (Directory.Exists(current)) return current;
                        var parent = Path.GetDirectoryName(current);
                        if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                            break;
                        current = parent;
                    }
                }
                catch (Exception)
                {
                    // 非法字符或不可解析路径时回退到系统图片目录或用户主目录。
                }
            }
        }

        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (!string.IsNullOrEmpty(pictures) && Directory.Exists(pictures)) return pictures;
        if (!string.IsNullOrEmpty(HomeDir) && Directory.Exists(HomeDir)) return HomeDir;
        return "";
    }

    public static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
