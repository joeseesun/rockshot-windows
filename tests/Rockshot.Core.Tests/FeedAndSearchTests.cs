/**
 * [INPUT]: 依赖 Rockshot.Core.Clips（FeedBuilder、ClipSearchQuery、ClipTextTransform、FeedCategories）
 * [OUTPUT]: 搜索语法、分类过滤、按天分组、文本转换的测试
 * [POS]: 面板数据管线的回归测试，不依赖 UI。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Clips;

namespace Rockshot.Core.Tests;

public class FeedAndSearchTests
{
    private static ClipFeedItem Clip(ClipKind kind, string title, string? text = null, string? files = null,
        string tags = "", bool fav = false, string? app = null) =>
        new(new ClipRecord { Kind = kind, Title = title, PlainText = text, FilePaths = files, TagsStorage = tags, IsFavorite = fav, SourceAppId = app, SourceAppName = app });

    [Fact]
    public void SearchSyntax()
    {
        var item = Clip(ClipKind.Code, "fn main", "fn main() {}", tags: ",rust,", fav: true, app: "code.exe");
        Assert.True(new ClipSearchQuery("#rust type:code from:code is:fav main").Matches(item));
        Assert.False(new ClipSearchQuery("#go").Matches(item));
        Assert.False(new ClipSearchQuery("type:link").Matches(item));
        Assert.False(new ClipSearchQuery("main missing").Matches(item));
    }

    [Fact]
    public void SearchIsDiacriticInsensitive()
    {
        var item = Clip(ClipKind.Text, "Café crème", "Café crème");
        Assert.True(new ClipSearchQuery("cafe CREME").Matches(item));
        Assert.True(new ClipSearchQuery("咖啡").Matches(Clip(ClipKind.Text, "一杯咖啡", "一杯咖啡")));
    }

    [Fact]
    public void FileFamiliesAndMemberships()
    {
        var video = Clip(ClipKind.File, "a.mp4", files: "C:\\a.mp4");
        var pdf = Clip(ClipKind.File, "a.pdf", files: "C:\\a.pdf");
        var mixed = Clip(ClipKind.File, "a.pdf", files: "C:\\a.pdf\nC:\\b.zip");
        Assert.Contains(FeedCategory.Video, FeedCategories.Memberships(video));
        Assert.DoesNotContain(FeedCategory.File, FeedCategories.Memberships(video));
        Assert.Contains(FeedCategory.Pdf, FeedCategories.Memberships(pdf));
        Assert.Contains(FeedCategory.File, FeedCategories.Memberships(pdf));
        Assert.Equal(new[] { FeedCategory.All, FeedCategory.File }.ToHashSet(), FeedCategories.Memberships(mixed));
        Assert.True(new ClipSearchQuery("type:pdf").Matches(pdf));
        Assert.True(new ClipSearchQuery("type:movie").Matches(video));
    }

    [Fact]
    public void CapturesJoinImageAndCaptures()
    {
        var capture = new CaptureFeedItem(new CaptureRecord { FilePath = "C:\\s\\Rockshot_1.png" }, "hello world", true);
        var m = FeedCategories.Memberships(capture);
        Assert.Contains(FeedCategory.Captures, m);
        Assert.Contains(FeedCategory.Image, m);
        Assert.Contains(FeedCategory.Favorites, m);
        Assert.True(new ClipSearchQuery("type:screenshot hello").Matches(capture));
    }

    [Fact]
    public void BuildMergesAndSortsNewestFirst()
    {
        var now = DateTimeOffset.Now;
        var clips = new[] { new ClipRecord { Title = "old", CreatedAt = now.AddHours(-2) } };
        var caps = new[] { new CaptureRecord { FilePath = "x.png", CapturedAt = now } };
        var feed = FeedBuilder.Build(clips, caps, new HashSet<Guid>(), new Dictionary<Guid, string>(), includeCaptures: true);
        Assert.IsType<CaptureFeedItem>(feed[0]);
        Assert.Single(FeedBuilder.Build(clips, caps, new HashSet<Guid>(), new Dictionary<Guid, string>(), includeCaptures: false));
    }

    [Fact]
    public void DayBuckets()
    {
        var now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero).ToLocalTime();
        Assert.Equal(DayBucket.Today, FeedBuilder.Bucket(now.AddHours(-1), now));
        Assert.Equal(DayBucket.Yesterday, FeedBuilder.Bucket(now.AddDays(-1), now));
        Assert.Equal(DayBucket.ThisWeek, FeedBuilder.Bucket(now.AddDays(-3), now));
        Assert.Equal(DayBucket.Earlier, FeedBuilder.Bucket(now.AddDays(-30), now));
    }

    [Theory]
    [InlineData(ClipTextTransform.SnakeCase, "helloWorld foo", "hello_world_foo")]
    [InlineData(ClipTextTransform.CamelCase, "hello_world foo", "helloWorldFoo")]
    [InlineData(ClipTextTransform.Base64Encode, "hi", "aGk=")]
    [InlineData(ClipTextTransform.Base64Decode, "aGk", "hi")]
    [InlineData(ClipTextTransform.UrlEncode, "a b&c", "a%20b%26c")]
    [InlineData(ClipTextTransform.NoWhitespace, " a b\n", "ab")]
    public void TextTransforms(ClipTextTransform t, string input, string expected) =>
        Assert.Equal(expected, t.Apply(input));

    [Fact]
    public void PrettyJsonRejectsNonJson()
    {
        Assert.Null(ClipTextTransform.PrettyJson.Apply("not json"));
        Assert.Contains("\n", ClipTextTransform.PrettyJson.Apply("{\"a\":1}"));
    }

    [Fact]
    public void TagsNormalize()
    {
        Assert.Equal(",design,ui-kit,", ClipTags.Encode(["#Design", "UI kit", "design", " "]));
        Assert.Equal(["design", "ui-kit"], ClipTags.Decode(",design,ui-kit,"));
    }

    [Fact]
    public void CaptureFeedItemsSupportTagFilteringAndHashSearch()
    {
        var cap1 = new CaptureRecord { FilePath = "C:\\s\\Rockshot_a.png", CapturedAt = DateTimeOffset.Now };
        var cap2 = new CaptureRecord { FilePath = "C:\\s\\Rockshot_b.png", CapturedAt = DateTimeOffset.Now.AddMinutes(-1) };
        var tagMap = new Dictionary<Guid, IReadOnlyList<string>>
        {
            [cap1.Id] = ["design", "release"],
        };
        var feed = FeedBuilder.Build([], [cap1, cap2], new HashSet<Guid>(), new Dictionary<Guid, string>(), includeCaptures: true, captureTags: tagMap);
        Assert.Equal(2, feed.Count);
        Assert.Equal(["design", "release"], feed[0].Tags);
        Assert.Empty(feed[1].Tags);

        var bySidebarTag = FeedBuilder.Filter(feed, new FeedFilter(Tag: "design"), FeedCategories.Memberships);
        Assert.Single(bySidebarTag);
        Assert.Equal(cap1.Id, bySidebarTag[0].Id);

        var byHashSearch = FeedBuilder.Filter(feed, new FeedFilter(Search: "#release /shot"), FeedCategories.Memberships);
        Assert.Single(byHashSearch);
        Assert.Equal(cap1.Id, byHashSearch[0].Id);
    }
}
