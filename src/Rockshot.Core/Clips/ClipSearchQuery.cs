/**
 * [INPUT]: 依赖 Clips/ClipFeed 的 FeedItem、Clips/ClipRecord 的 ClipTags、Text/TextFold
 * [OUTPUT]: SearchToken 与 ClipSearchQuery（解析 #tag type: from: is:fav 与普通词，Matches）
 * [POS]: 剪贴板面板搜索框的基础语义。所有词须全部命中。语法与 macOS ClipSearchQuery.swift 一致。
 *        斜杠令牌、app:、尺寸与横竖图由 Clips/ClipSmartQuery 套在它外面解析。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Text;

namespace Rockshot.Core.Clips;

public enum SearchTokenKind { Tag, Type, From, Favorite, Word }

public readonly record struct SearchToken(SearchTokenKind Kind, string Value = "");

public sealed class ClipSearchQuery
{
    public IReadOnlyList<SearchToken> Tokens { get; }
    public bool IsEmpty => Tokens.Count == 0;

    public ClipSearchQuery(string raw)
        : this(raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(ParseToken).OfType<SearchToken>())
    {
    }

    public ClipSearchQuery(IEnumerable<SearchToken> tokens) => Tokens = tokens.ToList();

    public static SearchToken? ParseToken(string raw)
    {
        var lower = raw.ToLowerInvariant();
        if (lower.StartsWith('#'))
        {
            var tag = ClipTags.Normalize(raw);
            return tag.Length == 0 ? null : new SearchToken(SearchTokenKind.Tag, tag);
        }
        if (lower.StartsWith("type:"))
            return lower.Length > 5 ? new SearchToken(SearchTokenKind.Type, lower[5..]) : null;
        if (lower.StartsWith("from:"))
            return lower.Length > 5 ? new SearchToken(SearchTokenKind.From, lower[5..]) : null;
        if (lower is "is:fav" or "is:favorite" or "is:starred")
            return new SearchToken(SearchTokenKind.Favorite);
        return new SearchToken(SearchTokenKind.Word, TextFold.Fold(lower));
    }

    public bool Matches(FeedItem item)
    {
        foreach (var token in Tokens)
        {
            var ok = token.Kind switch
            {
                SearchTokenKind.Tag => item.Tags.Contains(token.Value),
                SearchTokenKind.Type => item.TypeNames.Contains(token.Value),
                SearchTokenKind.From =>
                    (item.SourceAppName ?? "").Contains(token.Value, StringComparison.OrdinalIgnoreCase)
                    || (item.SourceAppId ?? "").Contains(token.Value, StringComparison.OrdinalIgnoreCase),
                SearchTokenKind.Favorite => item.IsFavorite,
                _ => item.FoldedText.Contains(token.Value, StringComparison.Ordinal),
            };
            if (!ok) return false;
        }
        return true;
    }
}
