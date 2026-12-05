/**
 * [INPUT]: 依赖 Clips/ClipboardSnapshot、Clips/ClipKind
 * [OUTPUT]: ClipClassifier.Classify / IsLink / IsCode，ClipColor 与 ClipColorParser，ClipTitleBuilder
 * [POS]: Clips 的判定层。纯函数，可单测。规则逐条移植自 macOS ClipClassifier.swift，
 *        差异只有一处：IDE/终端来源按 Windows exe 名识别。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Text.RegularExpressions;

namespace Rockshot.Core.Clips;

public static class ClipClassifier
{
    // ============================================================
    // 来源：来自这些进程的多行文本更可能是代码
    // ============================================================

    public static readonly IReadOnlySet<string> CodeSourceApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "code.exe", "code - insiders.exe", "cursor.exe", "windsurf.exe", "devenv.exe", "rider64.exe",
        "idea64.exe", "pycharm64.exe", "webstorm64.exe", "goland64.exe", "clion64.exe", "rustrover64.exe",
        "sublime_text.exe", "zed.exe", "windowsterminal.exe", "wt.exe", "powershell.exe", "pwsh.exe",
        "cmd.exe", "conhost.exe", "wezterm-gui.exe", "alacritty.exe", "warp.exe", "notepad++.exe",
    };

    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "gif", "bmp", "webp", "tif", "tiff", "heic", "heif", "avif", "ico", "svg", "jfif",
    };

    public static ClipKind Classify(ClipboardSnapshot snapshot)
    {
        if (snapshot.FilePaths.Count > 0)
        {
            var allImages = snapshot.FilePaths.All(p => ImageExtensions.Contains(Extension(p)));
            return allImages ? ClipKind.Image : ClipKind.File;
        }

        var text = snapshot.PlainText?.Trim() ?? "";
        if (text.Length == 0)
            return snapshot.HasImageData ? ClipKind.Image : ClipKind.Text;

        if (ClipColorParser.Parse(text) is not null) return ClipKind.Color;
        if (IsLink(text)) return ClipKind.Link;
        if (IsCode(text, snapshot.SourceAppId)) return ClipKind.Code;
        if (snapshot.HasRichText) return ClipKind.RichText;
        return ClipKind.Text;
    }

    public static string Extension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Length > 1 ? ext[1..].ToLowerInvariant() : "";
    }

    // ------------------------------------------------------------
    // 链接：单个 token，带可识别的 scheme 或 www. 前缀
    // ------------------------------------------------------------

    public static bool IsLink(string text)
    {
        if (text.Length > 4096 || text.Any(char.IsWhiteSpace)) return false;
        var lower = text.ToLowerInvariant();
        if (lower.StartsWith("www.") && text.IndexOf('.', 4) > 0) return true;

        var colon = text.IndexOf(':');
        if (colon < 1) return false;
        var scheme = lower[..colon];
        if (!scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.') || !char.IsAsciiLetter(scheme[0]))
            return false;

        switch (scheme)
        {
            case "http" or "https" or "ftp" or "sftp":
                return Uri.TryCreate(text, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host);
            case "mailto" or "tel" or "file":
                return true;
            default:
                // 自定义 scheme（如 obsidian://、vscode://）也算链接；排除 C:\ 这类盘符
                return text.Contains("://") && scheme.Length >= 2;
        }
    }

    // ------------------------------------------------------------
    // 代码：打分制。关键字、符号密度、缩进与来源共同决定。
    // ------------------------------------------------------------

    private static readonly string[] CodeKeywords =
    [
        "func ", "def ", "class ", "struct ", "enum ", "import ", "return ", "const ", "let ", "var ",
        "fn ", "pub ", "async ", "await ", "=> ", "->", "#include", "package ", "interface ",
        "public ", "private ", "SELECT ", "FROM ", "WHERE ", "#!/", "elif ", "lambda ", "println",
        "console.", "print(", "if (", "for (", "while (", "brew ", "npm ", "git ", "sudo ", "cd ",
    ];

    public static bool IsCode(string text, string? sourceAppId)
    {
        var lines = text.Split('\n');
        var score = 0;

        var keywordHits = CodeKeywords.Count(k => text.Contains(k, StringComparison.Ordinal));
        score += Math.Min(keywordHits, 3) * 2;

        var symbols = text.Count(c => "{}();=<>[]$|&".Contains(c));
        var density = (double)symbols / Math.Max(text.Length, 1);
        if (density > 0.04) score += 2;
        if (density > 0.08) score += 1;

        var indented = lines.Count(l => l.StartsWith("  ") || l.StartsWith('\t'));
        if (lines.Length > 1 && indented * 3 >= lines.Length) score += 2;
        if (lines.Any(l => { var t = l.TrimEnd('\r'); return t.EndsWith('{') || t.EndsWith(';') || t.EndsWith(':'); }))
            score += 1;

        // 来自 IDE / 终端：一行命令配一个关键字就足以判为代码
        if (sourceAppId is not null && CodeSourceApps.Contains(sourceAppId)) score += 3;

        // 自然语言段落（句号结尾、单词多）扣分
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (words > 12 && (text.EndsWith('.') || text.EndsWith('。'))) score -= 3;

        return score >= 5;
    }
}

// ============================================================
// MARK: - Color
// ============================================================

/// <summary>sRGB 颜色，分量 0…1。</summary>
public readonly record struct ClipColor(double R, double G, double B, double A)
{
    public string ToHex()
    {
        static int C(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return A >= 0.999
            ? $"#{C(R):X2}{C(G):X2}{C(B):X2}"
            : $"#{C(R):X2}{C(G):X2}{C(B):X2}{C(A):X2}";
    }
}

public static partial class ClipColorParser
{
    [GeneratedRegex("^#?([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex HexPattern();

    [GeneratedRegex(@"^(rgba?|hsla?)\(\s*([0-9.]+)%?\s*[, ]\s*([0-9.]+)%?\s*[, ]\s*([0-9.]+)%?\s*(?:[,/]\s*([0-9.]+%?))?\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex FunctionPattern();

    /// <summary>
    /// 解析 #7B5CFF、7B5CFF、#fff、rgb(1,2,3)、hsl(…)。
    /// 不带 # 的 3 位值不认；不带 # 的 6 位纯数字不认（太容易和数字冲突）。
    /// </summary>
    public static ClipColor? Parse(string raw)
    {
        var text = raw.Trim();
        if (text.Length > 40) return null;

        var hex = HexPattern().Match(text);
        if (hex.Success)
        {
            var value = hex.Groups[1].Value;
            var hasHash = text.StartsWith('#');
            if (value.Length == 3 && !hasHash) return null;
            if (value.Length == 6 && !hasHash && value.All(char.IsAsciiDigit)) return null;
            return FromHex(value);
        }

        var fn = FunctionPattern().Match(text);
        if (!fn.Success) return null;
        static double? Comp(Group g) =>
            g.Success && double.TryParse(g.Value.Replace("%", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        if (Comp(fn.Groups[2]) is not { } a || Comp(fn.Groups[3]) is not { } b || Comp(fn.Groups[4]) is not { } c) return null;
        var alpha = Comp(fn.Groups[5]) ?? 1;
        if (alpha > 1) alpha /= 100;

        if (fn.Groups[1].Value.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
            return new ClipColor(a / 255, b / 255, c / 255, alpha);
        return FromHsl(a / 360, b / 100, c / 100, alpha);
    }

    private static ClipColor? FromHex(string hex)
    {
        var expanded = hex.Length == 3 ? string.Concat(hex.Select(ch => $"{ch}{ch}")) : hex;
        if (!ulong.TryParse(expanded, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
        var hasAlpha = expanded.Length == 8;
        double Byte(int shift) => ((v >> shift) & 0xFF) / 255.0;
        return hasAlpha
            ? new ClipColor(Byte(24), Byte(16), Byte(8), Byte(0))
            : new ClipColor(Byte(16), Byte(8), Byte(0), 1);
    }

    private static ClipColor FromHsl(double h, double s, double l, double alpha)
    {
        if (s <= 0) return new ClipColor(l, l, l, alpha);
        double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        return new ClipColor(Hue(p, q, h + 1.0 / 3), Hue(p, q, h), Hue(p, q, h - 1.0 / 3), alpha);
    }
}

// ============================================================
// MARK: - Title
// ============================================================

public static class ClipTitleBuilder
{
    public const int MaxLength = 280;

    public static string Title(ClipboardSnapshot snapshot, ClipKind kind)
    {
        switch (kind)
        {
            case ClipKind.File:
            case ClipKind.Image when snapshot.FilePaths.Count > 0:
                return FileTitle(snapshot.FilePaths);
            case ClipKind.Image:
                return snapshot.ImageWidth is { } w && snapshot.ImageHeight is { } h ? $"{w} × {h}" : "Image";
            default:
                var text = snapshot.PlainText?.Trim() ?? "";
                return text.Length > MaxLength ? text[..MaxLength] : text;
        }
    }

    private static string FileTitle(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return "";
        var trimmed = paths[0].TrimEnd('\\', '/');
        var first = trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];
        return paths.Count == 1 ? first : $"{first} +{paths.Count - 1}";
    }
}
