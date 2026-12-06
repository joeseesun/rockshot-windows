/**
 * [INPUT]: 依赖 Clips/ClipSearchQuery（全文、#标签、type:、from:、is:fav）、Clips/ClipFeed（FeedItem、FeedCategory、PixelSize）、Text/TextFold
 * [OUTPUT]: SmartFilter（分类、收藏、今天/昨天、来源应用、长边像素、横竖图）、ClipSmartQuery（Parse、Matches、SlashSuggestions、ApplySuggestion）
 * [POS]: 面板搜索的智能令牌层，套在 ClipSearchQuery 外面，不替换它。纯函数，照抄 macOS ClipSmartQueryParser。
 *        斜杠令牌 /shot /img /code /link /color /file /text /video /fav /today /yesterday /wide /tall，别名精确命中或唯一前缀（≥2 字）。
 *        键值令牌 app:Chrome、app:"Visual Studio Code"；尺寸令牌 >1000、<=500px 比较长边。
 *        没敲完的令牌（/、/c、app:）既不过滤也不当全文；含第二个斜杠的词（C:/Users/x）当全文。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text;
using System.Text.RegularExpressions;
using Rockshot.Core.Text;

namespace Rockshot.Core.Clips;

public enum SmartCompare { Greater, GreaterOrEqual, Less, LessOrEqual }

public enum SmartShape { Wide, Tall }

public abstract record SmartFilter
{
    /// <summary>横竖图阈值：长边至少是短边的 1.25 倍，近似方图两边都不算。</summary>
    public const double ShapeRatio = 1.25;

    public sealed record Category(FeedCategory Value) : SmartFilter;
    public sealed record Favorite : SmartFilter;
    /// <summary>0 = 今天，1 = 昨天。</summary>
    public sealed record Day(int DaysAgo) : SmartFilter;
    public sealed record App(string Needle) : SmartFilter;
    public sealed record LongSide(SmartCompare Compare, int Limit) : SmartFilter;
    public sealed record Shape(SmartShape Value) : SmartFilter;

    public bool Matches(FeedItem item, IReadOnlySet<FeedCategory> memberships, DateTimeOffset now) => this switch
    {
        Category c => memberships.Contains(c.Value),
        Favorite => item.IsFavorite,
        Day d => item.Date.LocalDateTime.Date == now.LocalDateTime.Date.AddDays(-d.DaysAgo),
        App a => TextFold.Fold(item.SourceAppName ?? "").Contains(a.Needle, StringComparison.Ordinal)
                 || (item.SourceAppId ?? "").Contains(a.Needle, StringComparison.OrdinalIgnoreCase),
        LongSide l => item.PixelSize is { } s && Holds(l.Compare, Math.Max(s.Width, s.Height), l.Limit),
        Shape s => item.PixelSize is { Width: > 0, Height: > 0 } p && (s.Value == SmartShape.Wide
            ? (double)p.Width / p.Height >= ShapeRatio
            : (double)p.Height / p.Width >= ShapeRatio),
        _ => false,
    };

    private static bool Holds(SmartCompare c, int value, int limit) => c switch
    {
        SmartCompare.Greater => value > limit,
        SmartCompare.GreaterOrEqual => value >= limit,
        SmartCompare.Less => value < limit,
        _ => value <= limit,
    };
}

public sealed record ClipSmartQuery(ClipSearchQuery Base, IReadOnlyList<SmartFilter> Filters)
{
    public bool IsEmpty => Base.IsEmpty && Filters.Count == 0;

    public bool Matches(FeedItem item, IReadOnlySet<FeedCategory> memberships, DateTimeOffset now) =>
        Filters.All(f => f.Matches(item, memberships, now)) && Base.Matches(item);

    // ============================================================
    // MARK: - Slash table
    // ============================================================

    /// <summary>别名表。第一项是规范名，建议条与前缀匹配都以它为准。顺序即建议条顺序。</summary>
    private static readonly (string[] Names, SmartFilter Filter)[] SlashTable =
    [
        (["shot", "shots", "screenshot", "capture"], new SmartFilter.Category(FeedCategory.Captures)),
        (["img", "image", "pic", "photo"], new SmartFilter.Category(FeedCategory.Image)),
        (["code"], new SmartFilter.Category(FeedCategory.Code)),
        (["link", "url"], new SmartFilter.Category(FeedCategory.Link)),
        (["color", "colour"], new SmartFilter.Category(FeedCategory.Color)),
        (["file", "files"], new SmartFilter.Category(FeedCategory.File)),
        (["text", "txt"], new SmartFilter.Category(FeedCategory.Text)),
        (["video"], new SmartFilter.Category(FeedCategory.Video)),
        (["fav", "favorite", "star"], new SmartFilter.Favorite()),
        (["today"], new SmartFilter.Day(0)),
        (["yesterday"], new SmartFilter.Day(1)),
        (["wide"], new SmartFilter.Shape(SmartShape.Wide)),
        (["tall"], new SmartFilter.Shape(SmartShape.Tall)),
    ];

    public static IReadOnlyList<string> CanonicalSlashTokens { get; } = SlashTable.Select(e => "/" + e.Names[0]).ToList();

    // ============================================================
    // MARK: - Parse
    // ============================================================

    public static ClipSmartQuery Parse(string raw)
    {
        var tokens = new List<SearchToken>();
        var filters = new List<SmartFilter>();
        foreach (var word in Split(raw))
        {
            if (SmartFilterFor(word) is { } f) filters.Add(f);
            else if (IsIncomplete(word)) continue;
            else if (ClipSearchQuery.ParseToken(Unquote(word)) is { } t) tokens.Add(t);
        }
        return new ClipSmartQuery(new ClipSearchQuery(tokens), filters);
    }

    /// <summary>把一个词解析成智能过滤器；不是智能令牌时返回 null。</summary>
    public static SmartFilter? SmartFilterFor(string word)
    {
        var lower = word.ToLowerInvariant();
        if (lower.StartsWith('/')) return SlashFilter(lower[1..]);
        if (lower.StartsWith("app:"))
        {
            var value = TextFold.Fold(Unquote(word[4..]));
            return value.Length == 0 ? null : new SmartFilter.App(value);
        }
        if (lower == "wide") return new SmartFilter.Shape(SmartShape.Wide);
        if (lower == "tall") return new SmartFilter.Shape(SmartShape.Tall);
        return SizeFilter(lower);
    }

    /// <summary>最后一个词以 / 开头且还在输入时，返回规范名以其为前缀的建议令牌。</summary>
    public static IReadOnlyList<string> SlashSuggestions(string raw)
    {
        if (raw.Length == 0 || char.IsWhiteSpace(raw[^1])) return [];
        var last = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (last is null || !last.StartsWith('/') || last[1..].Contains('/')) return [];
        var prefix = last[1..].ToLowerInvariant();
        return CanonicalSlashTokens.Where(t => prefix.Length == 0 || t[1..].StartsWith(prefix, StringComparison.Ordinal)).ToList();
    }

    /// <summary>用建议令牌替换最后一个词，并补一个空格，方便继续输入。</summary>
    public static string ApplySuggestion(string suggestion, string raw)
    {
        var m = Regex.Match(raw, @"\S+$");
        return (m.Success ? raw[..m.Index] : raw) + suggestion + " ";
    }

    // ============================================================
    // MARK: - Internals
    // ============================================================

    /// <summary>按空白切词，双引号内的空白保留（app:"Google Chrome"）。引号留给 Unquote 去除。</summary>
    public static List<string> Split(string raw)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var ch in raw)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                current.Append(ch);
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); }
            }
            else current.Append(ch);
        }
        if (current.Length > 0) words.Add(current.ToString());
        return words;
    }

    private static bool IsIncomplete(string word)
    {
        if (word.StartsWith("app:", StringComparison.OrdinalIgnoreCase)) return Unquote(word[4..]).Length == 0;
        if (!word.StartsWith('/')) return false;
        var body = word[1..].ToLowerInvariant();
        if (body.Contains('/')) return false;
        return body.Length == 0 || SlashTable.Any(e => e.Names.Any(n => n.StartsWith(body, StringComparison.Ordinal)));
    }

    private static string Unquote(string value) => value.Replace("\"", "").Trim();

    /// <summary>精确别名优先；否则要求规范名唯一前缀命中（至少 2 个字符）。含第二个斜杠视为路径。</summary>
    private static SmartFilter? SlashFilter(string body)
    {
        if (body.Length == 0 || body.Contains('/')) return null;
        foreach (var (names, filter) in SlashTable)
            if (names.Contains(body)) return filter;
        if (body.Length < 2) return null;
        var hits = SlashTable.Where(e => e.Names.Any(n => n.StartsWith(body, StringComparison.Ordinal))).ToList();
        return hits.Count == 1 ? hits[0].Filter : null;
    }

    /// <summary>>1000、&lt;=500、>1000px。</summary>
    private static SmartFilter? SizeFilter(string lower)
    {
        SmartCompare compare;
        string rest;
        if (lower.StartsWith(">=")) (compare, rest) = (SmartCompare.GreaterOrEqual, lower[2..]);
        else if (lower.StartsWith("<=")) (compare, rest) = (SmartCompare.LessOrEqual, lower[2..]);
        else if (lower.StartsWith('>')) (compare, rest) = (SmartCompare.Greater, lower[1..]);
        else if (lower.StartsWith('<')) (compare, rest) = (SmartCompare.Less, lower[1..]);
        else return null;
        if (rest.EndsWith("px")) rest = rest[..^2];
        return int.TryParse(rest, out var v) && v >= 0 ? new SmartFilter.LongSide(compare, v) : null;
    }
}
