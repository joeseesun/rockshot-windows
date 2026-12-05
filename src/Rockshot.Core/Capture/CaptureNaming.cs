/**
 * [INPUT]: 依赖 System.Globalization
 * [OUTPUT]: CaptureKind、NamingContext、CaptureNaming（Render 模板、Resolve 出唯一文件路径）
 * [POS]: 截图文件名的唯一出处。令牌、清理与去重规则见 macOS 仓库 docs/spec/CROSS_PLATFORM.md 第 4 节。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Rockshot.Core.Capture;

public enum CaptureKind { Screenshot, Recording }

public sealed record NamingContext(string? AppName = null, string? WindowTitle = null);

public static partial class CaptureNaming
{
    public const string DefaultScreenshotTemplate = "Rockshot_{datetime}_{ms}";
    public const string DefaultRecordingTemplate = "Rockshot_Recording_{datetime}";

    private static readonly string[] MediaExtensions =
        [".png", ".jpg", ".jpeg", ".webp", ".heic", ".avif", ".gif", ".mp4", ".mov", ".bmp"];

    [GeneratedRegex(@"\{[A-Za-z_.]+\}")]
    private static partial Regex TokenPattern();

    /// <summary>把模板渲染成相对路径（可含 / 子目录），不含扩展名。</summary>
    public static string Render(string template, CaptureKind kind, DateTime date, NamingContext context)
    {
        if (string.IsNullOrWhiteSpace(template))
            template = kind == CaptureKind.Screenshot ? DefaultScreenshotTemplate : DefaultRecordingTemplate;

        var title = context.WindowTitle ?? "";
        if (title.Length > 80) title = title[..80];
        title = title.Replace('/', '-');
        var inv = CultureInfo.InvariantCulture;
        var tokens = new Dictionary<string, string>
        {
            ["{type}"] = kind == CaptureKind.Screenshot ? "Screenshot" : "Recording",
            ["{year}"] = date.ToString("yyyy", inv),
            ["{yearShort}"] = date.ToString("yy", inv),
            ["{year_short}"] = date.ToString("yy", inv),
            ["{yy}"] = date.ToString("yy", inv),
            ["{month}"] = date.ToString("MM", inv),
            ["{monthName}"] = date.ToString("MMMM", inv),
            ["{month_name}"] = date.ToString("MMMM", inv),
            ["{monthShort}"] = date.ToString("MMM", inv),
            ["{month_short}"] = date.ToString("MMM", inv),
            ["{day}"] = date.ToString("dd", inv),
            ["{date}"] = date.ToString("yyyy-MM-dd", inv),
            ["{time}"] = date.ToString("HH-mm-ss", inv),
            ["{datetime}"] = date.ToString("yyyy-MM-dd_HH-mm-ss", inv),
            ["{ms}"] = date.ToString("fff", inv),
            ["{timestamp}"] = new DateTimeOffset(date).ToUnixTimeSeconds().ToString(inv),
            ["{appName}"] = context.AppName ?? "",
            ["{app_name}"] = context.AppName ?? "",
            ["{windowTitle}"] = title,
            ["{window.title}"] = title,
        };
        var rendered = TokenPattern().Replace(template, m => tokens.TryGetValue(m.Value, out var v) ? v : m.Value);

        foreach (var ext in MediaExtensions)
            if (rendered.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) rendered = rendered[..^ext.Length];

        var segments = rendered.Replace('\\', '/').Split('/')
            .Select(SanitizeSegment)
            .Where(s => s.Length > 0 && s != "." && s != "..")
            .ToList();
        if (segments.Count == 0)
            segments.Add(kind == CaptureKind.Screenshot ? "Rockshot" : "Rockshot_Recording");
        return string.Join('/', segments);
    }

    /// <summary>渲染后拼到目标目录，建子目录，重名追加 _2、_3。</summary>
    public static string Resolve(string directory, string template, CaptureKind kind, DateTime date,
        NamingContext context, string extension)
    {
        var relative = Render(template, kind, date, context);
        var basePath = Path.Combine([directory, .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(basePath)!);
        var candidate = $"{basePath}.{extension}";
        for (var n = 2; File.Exists(candidate); n++) candidate = $"{basePath}_{n}.{extension}";
        return candidate;
    }

    private static string SanitizeSegment(string segment)
    {
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '|', '?', '*' };
        var sb = new StringBuilder(segment.Length);
        foreach (var ch in segment)
            if (!invalid.Contains(ch) && !char.IsControl(ch)) sb.Append(ch);
        return sb.ToString().Trim().TrimEnd('.');
    }
}
