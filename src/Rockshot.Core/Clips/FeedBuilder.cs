/**
 * [INPUT]: 依赖 Clips/ClipFeed、Clips/ClipSmartQuery
 * [OUTPUT]: FeedBuilder（Build 合成 feed、Filter 按分类/标签/来源/搜索筛选、DayBucket 按天分组）
 * [POS]: 剪贴板面板的数据管线，纯函数。App/Clipboard/ClipboardPanelViewModel 只调用这里，
 *        不自己拼条目，保证计数与过滤用同一套归属规则。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Clips;

public enum DayBucket { Today, Yesterday, ThisWeek, Earlier }

public sealed record FeedFilter(
    FeedCategory Category = FeedCategory.All,
    string? Tag = null,
    string? SourceAppId = null,
    string Search = "");

public static class FeedBuilder
{
    public static List<FeedItem> Build(
        IEnumerable<ClipRecord> clips,
        IEnumerable<CaptureRecord> captures,
        IReadOnlySet<Guid> favoriteCaptures,
        IReadOnlyDictionary<Guid, string> captureTexts,
        bool includeCaptures,
        IReadOnlyDictionary<Guid, IReadOnlyList<string>>? captureTags = null)
    {
        var items = new List<FeedItem>();
        items.AddRange(clips.Select(c => new ClipFeedItem(c)));
        if (includeCaptures)
        {
            items.AddRange(captures.Select(c => new CaptureFeedItem(
                c,
                captureTexts.TryGetValue(c.Id, out var t) ? t : null,
                favoriteCaptures.Contains(c.Id),
                captureTags is not null && captureTags.TryGetValue(c.Id, out var tags) ? tags : null)));
        }
        items.Sort((a, b) => b.Date.CompareTo(a.Date));
        return items;
    }

    public static List<FeedItem> Filter(IEnumerable<FeedItem> items, FeedFilter filter,
        Func<FeedItem, IReadOnlySet<FeedCategory>> memberships, DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.Now;
        var query = ClipSmartQuery.Parse(filter.Search);
        return items.Where(i =>
                memberships(i).Contains(filter.Category)
                && (filter.Tag is null || i.Tags.Contains(filter.Tag))
                && (filter.SourceAppId is null || string.Equals(i.SourceAppId, filter.SourceAppId, StringComparison.OrdinalIgnoreCase))
                && query.Matches(i, memberships(i), now))
            .ToList();
    }

    public static DayBucket Bucket(DateTimeOffset date, DateTimeOffset now)
    {
        var day = date.LocalDateTime.Date;
        var today = now.LocalDateTime.Date;
        if (day >= today) return DayBucket.Today;
        if (day == today.AddDays(-1)) return DayBucket.Yesterday;
        if (day > today.AddDays(-7)) return DayBucket.ThisWeek;
        return DayBucket.Earlier;
    }
}
