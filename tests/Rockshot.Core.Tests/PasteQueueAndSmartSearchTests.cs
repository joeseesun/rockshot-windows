/**
 * [INPUT]: 依赖 Rockshot.Core.Clips（ClipSmartQuery、FeedBuilder、PasteQueue、ClipAiExport）、Rockshot.Core.Config（paste_queue_order）
 * [OUTPUT]: 智能搜索令牌、连续粘贴栈状态机、AI 优化图尺寸与 Markdown 导出的测试
 * [POS]: 剪贴板第二批功能的回归测试。粘贴栈用假剪贴板与假键盘观察驱动，延时同步执行。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Clips;
using Rockshot.Core.Config;

namespace Rockshot.Core.Tests;

public class PasteQueueAndSmartSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);

    private static ClipFeedItem Clip(ClipKind kind, string text, DateTimeOffset? at = null, string? app = null,
        int? w = null, int? h = null, bool fav = false) =>
        new(new ClipRecord
        {
            Kind = kind, Title = text, PlainText = text, CreatedAt = at ?? Now, SourceAppName = app, SourceAppId = app?.ToLowerInvariant() + ".exe",
            ImageWidth = w, ImageHeight = h, IsFavorite = fav,
        });

    private static CaptureFeedItem Shot(int w, int h, DateTimeOffset? at = null) =>
        new(new CaptureRecord { FilePath = @"C:\Shots\shot one.png", Width = w, Height = h, CapturedAt = at ?? Now }, "hello", false);

    private static List<FeedItem> Search(string query, params FeedItem[] items) =>
        FeedBuilder.Filter(items, new FeedFilter(Search: query), FeedCategories.Memberships, Now);

    // ============================================================
    // MARK: - Smart search
    // ============================================================

    [Fact]
    public void SlashTokensFilterByCategory()
    {
        var code = Clip(ClipKind.Code, "fn main() {}");
        var link = Clip(ClipKind.Link, "https://a.dev");
        var shot = Shot(1200, 800);
        Assert.Equal([shot], Search("/shot", code, link, shot));
        Assert.Equal([code], Search("/code", code, link, shot));
        Assert.Equal([link], Search("/url", code, link, shot));       // 别名
        Assert.Equal([link], Search("/li", code, link, shot));        // 唯一前缀
        Assert.Equal([shot], Search("/shot hello", code, link, shot)); // 与全文（OCR 文字）同时生效
    }

    [Fact]
    public void IncompleteTokensDoNotFilter()
    {
        var a = Clip(ClipKind.Text, "alpha");
        var b = Clip(ClipKind.Code, "beta()");
        Assert.Equal(2, Search("/", a, b).Count);
        Assert.Equal(2, Search("/c", a, b).Count);  // /code、/color 都以 c 开头：未完成
        Assert.Equal(2, Search("app:", a, b).Count);
        // 含第二个斜杠的是路径，按全文找
        var path = Clip(ClipKind.Text, "see C:/Users/joe/notes");
        Assert.Equal([path], Search("C:/Users/joe", a, path));
    }

    [Fact]
    public void AppDaySizeAndShapeTokens()
    {
        var chrome = Clip(ClipKind.Text, "x", app: "Google Chrome");
        var code = Clip(ClipKind.Text, "y", app: "Code", at: Now.AddDays(-1));
        var wide = Clip(ClipKind.Image, "w", w: 2000, h: 1000);
        var tall = Clip(ClipKind.Image, "t", w: 400, h: 900);
        var square = Clip(ClipKind.Image, "s", w: 500, h: 480);
        Assert.Equal([chrome], Search("app:\"google chrome\"", chrome, code));
        Assert.Equal([code], Search("/yesterday", chrome, code));
        Assert.Equal([chrome, wide], Search("/today", chrome, code, wide));
        Assert.Equal([wide], Search(">1000", wide, tall, square));
        Assert.Equal([tall, square], Search("<=900px", wide, tall, square));
        Assert.Equal([wide], Search("wide", wide, tall, square));
        Assert.Equal([tall], Search("/tall", wide, tall, square));
    }

    [Fact]
    public void SlashSuggestionsAndApply()
    {
        Assert.Equal(["/code", "/color"], ClipSmartQuery.SlashSuggestions("foo /c"));
        Assert.Equal(ClipSmartQuery.CanonicalSlashTokens, ClipSmartQuery.SlashSuggestions("/"));
        Assert.Empty(ClipSmartQuery.SlashSuggestions("/code "));
        Assert.Empty(ClipSmartQuery.SlashSuggestions("C:/a/b"));
        Assert.Equal("foo /code ", ClipSmartQuery.ApplySuggestion("/code", "foo /c"));
        Assert.Equal("/shot ", ClipSmartQuery.ApplySuggestion("/shot", ""));
    }

    // ============================================================
    // MARK: - Paste queue
    // ============================================================

    private sealed class FakeClipboard : IPasteQueueOutput
    {
        public uint ChangeCount { get; set; }
        public Guid? Content;
        public List<Guid> Pasted { get; } = [];
        public HashSet<Guid> Broken { get; } = [];
        public bool Write(FeedItem item)
        {
            if (Broken.Contains(item.Id)) return false;
            Content = item.Id;
            ChangeCount++;
            return true;
        }
        public void SendPaste() => Pasted.Add(Content!.Value);
        /// <summary>别的程序改了剪贴板。</summary>
        public void Foreign() { Content = null; ChangeCount++; }
    }

    private sealed class FakeKeys : IPasteKeyObserver
    {
        public Action? Handler;
        public void Start(Action onPasteKey) => Handler = onPasteKey;
        public void Stop() => Handler = null;
    }

    private static (PasteQueue Queue, FakeClipboard Clipboard, FakeKeys Keys, Func<DateTimeOffset, DateTimeOffset> Advance) Make(PasteQueueOrder order = PasteQueueOrder.Fifo)
    {
        var clipboard = new FakeClipboard();
        var keys = new FakeKeys();
        var t = Now;
        var queue = new PasteQueue(clipboard, keys, order, () => t, (_, work) => work());
        return (queue, clipboard, keys, to => t = to);
    }

    [Fact]
    public void FifoArmsHeadAndUserPasteConsumesIt()
    {
        var (q, cb, keys, advance) = Make();
        var a = Clip(ClipKind.Text, "a");
        var b = Clip(ClipKind.Text, "b");
        Assert.Equal(2, q.Enqueue([a, b, a]));
        Assert.Equal(a.Id, cb.Content);           // 队首已上膛
        Assert.Equal(1, q.Position);
        Assert.NotNull(keys.Handler);
        keys.Handler!();                          // 用户手按 Ctrl+V
        Assert.Equal(b.Id, cb.Content);           // 立刻给下一项上膛（延时同步执行）
        Assert.Equal(2, q.Position);
        Assert.Equal(2, q.TotalCount);
        var outcome = q.PasteNext();
        Assert.Equal(new PasteOutcome.Pasted(b.Id), outcome);
        Assert.Equal([b.Id], cb.Pasted);
        Assert.False(q.IsActive);
        Assert.Null(keys.Handler);                // 走完后停止观察
        Assert.Equal(0, q.CompletedCount);
        _ = advance;
    }

    [Fact]
    public void LifoPastesNewestFirstAndToggleRearms()
    {
        var (q, cb, _, _) = Make(PasteQueueOrder.Lifo);
        var a = Clip(ClipKind.Text, "a");
        var b = Clip(ClipKind.Text, "b");
        q.Enqueue([a, b]);
        Assert.Equal(b.Id, cb.Content);
        Assert.Equal([b, a], q.Upcoming);
        q.ToggleOrder();
        Assert.Equal(a.Id, cb.Content);
    }

    [Fact]
    public void UserPasteIgnoredWhenClipboardChangedOrSynthetic()
    {
        var (q, cb, keys, advance) = Make();
        var a = Clip(ClipKind.Text, "a");
        var b = Clip(ClipKind.Text, "b");
        var c = Clip(ClipKind.Text, "c");
        q.Enqueue([a, b, c]);
        cb.Foreign();
        keys.Handler!();                          // 剪贴板已被别人改过：不算消费
        Assert.Equal(3, q.Pending.Count);
        q.PasteNext();                            // 重新写入 a 并粘贴
        Assert.Equal([a.Id], cb.Pasted);
        keys.Handler!();                          // 自己发出的 Ctrl+V，0.5 秒内忽略
        Assert.Equal(2, q.Pending.Count);
        advance(Now.AddSeconds(1));
        keys.Handler!();
        Assert.Single(q.Pending);
        Assert.Equal(c.Id, cb.Content);
    }

    [Fact]
    public void SkipBrokenItemsAndClear()
    {
        var (q, cb, _, _) = Make();
        var a = Clip(ClipKind.Text, "a");
        var b = Clip(ClipKind.Text, "b");
        var c = Clip(ClipKind.Text, "c");
        cb.Broken.Add(a.Id);
        q.Enqueue([a, b, c]);
        Assert.Equal(b.Id, cb.Content);           // 写不进的 a 被丢掉
        q.Skip();
        Assert.Equal(c.Id, cb.Content);
        Assert.Equal(3, q.Position);
        q.Clear();
        Assert.False(q.IsActive);
        Assert.Equal(new PasteOutcome.Empty(), q.PasteNext());
    }

    [Fact]
    public void CollectingAppendsNewItemsWithoutArming()
    {
        var (q, cb, _, advance) = Make();
        var old = Clip(ClipKind.Text, "old", at: Now.AddMinutes(-1));
        q.SetCollecting(true);
        var n1 = Clip(ClipKind.Text, "n1", at: Now.AddSeconds(1));
        var n2 = Clip(ClipKind.Text, "n2", at: Now.AddSeconds(2));
        q.Collect([n2, old, n1]);
        Assert.Equal([n1, n2], q.Pending);
        Assert.Null(cb.Content);                  // 收集中不上膛
        q.Collect([n2, n1]);                      // 同一条不重复加
        Assert.Equal(2, q.Pending.Count);
        q.SetCollecting(false);
        Assert.Equal(n1.Id, cb.Content);          // 停止收集后上膛队首
        q.Stop();
        Assert.False(q.IsActive);
        _ = advance;
    }

    [Fact]
    public void NewConfigKeysRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rs-{Guid.NewGuid():N}.toml");
        try
        {
            var config = new RockshotConfig();
            config.Clipboard.PasteQueueOrder = PasteQueueOrder.Lifo;
            config.Recording.CountdownSeconds = 0;
            config.Recording.HideDesktopIcons = true;
            var store = new ConfigStore(path);
            store.Save(config);
            var text = File.ReadAllText(path);
            Assert.Contains("paste_queue_order = \"lifo\"", text);
            Assert.Contains("hide_desktop_icons = true", text);
            var loaded = store.Load(out var issues);
            Assert.Empty(issues);
            Assert.Equal(PasteQueueOrder.Lifo, loaded.Clipboard.PasteQueueOrder);
            Assert.Equal(0, loaded.Recording.CountdownSeconds);
            Assert.True(loaded.Recording.HideDesktopIcons);
        }
        finally { File.Delete(path); }
    }

    // ============================================================
    // MARK: - AI export
    // ============================================================

    [Fact]
    public void AiImageNeverUpscales()
    {
        Assert.Equal((1568, 882), ClipAiExport.TargetSize(5120, 2880));
        Assert.Equal((784, 1568), ClipAiExport.TargetSize(1000, 2000));
        Assert.Equal((800, 600), ClipAiExport.TargetSize(800, 600));
        Assert.True(ClipAiExport.CanCopyAsAiImage(Shot(10, 10)));
        Assert.True(ClipAiExport.CanCopyAsAiImage(Clip(ClipKind.Image, "i")));
        Assert.False(ClipAiExport.CanCopyAsAiImage(Clip(ClipKind.Text, "t")));
    }

    [Fact]
    public void MarkdownPerKind()
    {
        Assert.Equal("hello", ClipAiExport.Markdown(Clip(ClipKind.Text, "  hello \n")));
        Assert.Equal("```\nlet a = 1\n```", ClipAiExport.Markdown(Clip(ClipKind.Code, "let a = 1")));
        Assert.Equal("~~~~\na ```b```\n~~~~", ClipAiExport.Markdown(Clip(ClipKind.Code, "a ```b```")));
        Assert.Equal("`#FF0000`", ClipAiExport.Markdown(Clip(ClipKind.Color, "#FF0000")));
        Assert.Equal("<https://a.dev>", ClipAiExport.Markdown(Clip(ClipKind.Link, "https://a.dev")));
        var titled = new ClipFeedItem(new ClipRecord { Kind = ClipKind.Link, Title = "Docs [v2]", PlainText = "https://a.dev" });
        Assert.Equal("[Docs (v2)](https://a.dev)", ClipAiExport.Markdown(titled));
        Assert.Equal("![shot one.png](file:///C:/Shots/shot%20one.png)\n\n> hello", ClipAiExport.Markdown(Shot(10, 10)));
        var files = new ClipFeedItem(new ClipRecord { Kind = ClipKind.File, FilePaths = "C:\\Docs\\a.pdf\nC:\\Docs\\b c.zip" });
        Assert.Equal("- [a.pdf](file:///C:/Docs/a.pdf)\n- [b c.zip](file:///C:/Docs/b%20c.zip)", ClipAiExport.Markdown(files));
        Assert.Null(ClipAiExport.Markdown(Clip(ClipKind.Text, "   ")));
    }
}
