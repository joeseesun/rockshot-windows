/**
 * [INPUT]: 依赖 Rockshot.Core.Storage、Config、Capture、Input
 * [OUTPUT]: SQLite 去重与修剪、载荷读写、命名模板、TOML 读写与非法值回退、快捷键解析的测试
 * [POS]: 每个测试用临时目录，不碰用户数据。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Capture;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Input;
using Rockshot.Core.Storage;

namespace Rockshot.Core.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rockshot-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, true); } catch (IOException) { }
    }
}

public class StorageTests
{
    [Fact]
    public void UpsertDedupesByHashAndRefreshesDate()
    {
        using var dir = new TempDir();
        using var store = new LibraryStore(System.IO.Path.Combine(dir.Path, "db.sqlite"));
        var t0 = DateTimeOffset.Now.AddMinutes(-10);
        var (first, isNew) = store.UpsertClip(new ClipRecord { Title = "a", ContentHash = "h1", CreatedAt = t0 });
        Assert.True(isNew);
        var (second, isNew2) = store.UpsertClip(new ClipRecord { Title = "a", ContentHash = "h1", CreatedAt = DateTimeOffset.Now });
        Assert.False(isNew2);
        Assert.Equal(first.Id, second.Id);
        Assert.Single(store.AllClips());
        Assert.True(store.AllClips()[0].CreatedAt > t0.AddMinutes(5));
    }

    [Fact]
    public void PruneKeepsFavorites()
    {
        using var dir = new TempDir();
        using var store = new LibraryStore(System.IO.Path.Combine(dir.Path, "db.sqlite"));
        var now = DateTimeOffset.Now;
        for (var i = 0; i < 5; i++)
            store.UpsertClip(new ClipRecord { Title = $"c{i}", ContentHash = $"h{i}", CreatedAt = now.AddMinutes(-i) });
        var oldFav = store.UpsertClip(new ClipRecord { Title = "fav", ContentHash = "fav", CreatedAt = now.AddDays(-90) }).Record;
        store.SetClipFavorite(oldFav.Id, true);
        var removed = store.PruneClips(maxCount: 3, retentionDays: 30, now);
        Assert.Equal(2, removed.Count);
        Assert.Equal(4, store.AllClips().Count);
        Assert.Contains(store.AllClips(), r => r.Id == oldFav.Id);
    }

    [Fact]
    public void CapturesFavoritesAndText()
    {
        using var dir = new TempDir();
        using var store = new LibraryStore(System.IO.Path.Combine(dir.Path, "db.sqlite"));
        var cap = new CaptureRecord { FilePath = "C:\\a.png", Width = 10, Height = 20, IsTemporary = true };
        var changes = 0;
        store.Changed += () => changes++;
        store.AddCapture(cap);
        store.SetCaptureFavorite(cap.Id, true);
        store.SetCaptureText(cap.Id, "hello");
        Assert.Equal(3, changes);
        Assert.Contains(cap.Id, store.FavoriteCaptureIds());
        Assert.Equal("hello", store.CaptureTexts()[cap.Id]);
        store.UpdateCapturePath(cap.Id, "D:\\b.png", isTemporary: false);
        Assert.Equal("D:\\b.png", store.Capture(cap.Id)!.FilePath);
        Assert.Empty(store.PruneCaptures(0, 1, DateTimeOffset.Now.AddDays(10)));
        store.DeleteCaptures([cap.Id]);
        Assert.Empty(store.AllCaptures());
        Assert.Empty(store.FavoriteCaptureIds());
    }

    [Fact]
    public void CaptureTagsPersistNormalizeFilterAndCleanUpOnDelete()
    {
        using var dir = new TempDir();
        var dbPath = System.IO.Path.Combine(dir.Path, "db.sqlite");
        var cap = new CaptureRecord { FilePath = "C:\\shot.png", Width = 1920, Height = 1080 };

        using (var store = new LibraryStore(dbPath))
        {
            store.AddCapture(cap);
            store.SetCaptureTags(cap.Id, ["#UI Review", "Bug", "ui-review", " "]);
            var tags = store.CaptureTags();
            Assert.True(tags.ContainsKey(cap.Id));
            Assert.Equal(["ui-review", "bug"], tags[cap.Id]);
        }

        // Reopen DB to verify persistence across sessions
        using (var reopened = new LibraryStore(dbPath))
        {
            Assert.Equal(["ui-review", "bug"], reopened.CaptureTags()[cap.Id]);

            // Clearing tags removes the row
            reopened.SetCaptureTags(cap.Id, []);
            Assert.False(reopened.CaptureTags().ContainsKey(cap.Id));

            // Re-add and verify deletion cleans up captureTag
            reopened.SetCaptureTags(cap.Id, ["design"]);
            Assert.Equal(["design"], reopened.CaptureTags()[cap.Id]);
            reopened.DeleteCaptures([cap.Id]);
            Assert.Empty(reopened.CaptureTags());
        }
    }

    [Fact]
    public void PayloadRoundTripAndOrphans()
    {
        using var dir = new TempDir();
        var payloads = new PayloadStore(dir.Path);
        var id = Guid.NewGuid();
        payloads.Write(id, [new ClipRepresentation("UnicodeText", [1, 2]), new ClipRepresentation("PNG", [3])], [9], [8]);
        var back = payloads.Read(id);
        Assert.Equal(2, back.Count);
        Assert.Equal("PNG", back[1].Format);
        Assert.True(File.Exists(payloads.ThumbnailPath(id)));
        Assert.Equal(1, payloads.RemoveOrphans(new HashSet<Guid>()));
        Assert.Empty(payloads.Read(id));
    }
}

public class NamingTests
{
    private static readonly DateTime When = new(2026, 3, 7, 9, 5, 4, 321);

    [Fact]
    public void DefaultTemplate() =>
        Assert.Equal("Rockshot_2026-03-07_09-05-04_321",
            CaptureNaming.Render(CaptureNaming.DefaultScreenshotTemplate, CaptureKind.Screenshot, When, new()));

    [Fact]
    public void SubfoldersAndSanitizing() =>
        Assert.Equal("Shots/Code/26/March/07/a-b_09-05-04",
            CaptureNaming.Render("Shots/{appName}/{yy}/{monthName}/{day}/../{windowTitle}_{time}.png",
                CaptureKind.Screenshot, When, new("Code", "a/b")));

    [Fact]
    public void ResolveDedupes()
    {
        using var dir = new TempDir();
        var a = CaptureNaming.Resolve(dir.Path, "x/shot", CaptureKind.Screenshot, When, new(), "png");
        File.WriteAllText(a, "");
        var b = CaptureNaming.Resolve(dir.Path, "x/shot", CaptureKind.Screenshot, When, new(), "png");
        Assert.EndsWith(System.IO.Path.Combine("x", "shot.png"), a);
        Assert.EndsWith("shot_2.png", b);
    }
}

public class ConfigTests
{
    [Fact]
    public void MissingFileGivesDefaults()
    {
        using var dir = new TempDir();
        var c = new ConfigStore(System.IO.Path.Combine(dir.Path, "none.toml")).Load(out var issues);
        Assert.Empty(issues);
        Assert.Equal("Ctrl+Shift+4", c.Shortcuts[ShortcutAction.Area]);
        Assert.Equal("Ctrl+Shift+1", c.Shortcuts[ShortcutAction.Translate]);
        Assert.True(c.Capture.ShowShortcutTips);
        Assert.True(c.Capture.ComparisonWindowShowsImagePane);
        Assert.Equal("free:google", c.Translate.SelectedEngine);
        Assert.Equal(["free:google"], c.Translate.EnabledEngines);
        Assert.Equal("system", c.Translate.PrimaryLanguage);
        Assert.Equal("en", c.Translate.SecondaryLanguage);
        Assert.Equal("", c.Translate.TargetLanguage);
        Assert.Equal(OcrAfterAction.Copy, c.Ocr.AfterAction);
        Assert.False(c.Ocr.WindowAutoCopy);
        Assert.True(c.AfterCapture.CopyFile);
    }

    [Fact]
    public void RoundTripKeepsUnknownKeys()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "config.toml");
        File.WriteAllText(path, """
            schema_version = 1
            [general]
            play_sounds = false
            [recording]
            fps = 60
            [shortcuts]
            area = "⌘⇧4"
            ocr = "Ctrl+Alt+O"
            """);
        var store = new ConfigStore(path);
        var c = store.Load(out var issues);
        Assert.Empty(issues);
        Assert.False(c.General.PlaySounds);
        Assert.Equal("Ctrl+Shift+4", c.Shortcuts[ShortcutAction.Area]);
        Assert.Equal("Ctrl+Alt+O", c.Shortcuts[ShortcutAction.Ocr]);
        c.QuickAccess.Position = QuickAccessPosition.TopLeading;
        store.Save(c);
        var text = File.ReadAllText(path);
        Assert.Contains("fps = 60", text);
        Assert.Contains("position = \"topLeading\"", text);
        var again = new ConfigStore(path).Load(out var issues2);
        Assert.Empty(issues2);
        Assert.Equal(QuickAccessPosition.TopLeading, again.QuickAccess.Position);
    }

    [Fact]
    public void AnnotateToolDefaultsRoundTrip()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "config.toml");
        var store = new ConfigStore(path);
        var c = store.Load(out var issues);
        Assert.Empty(issues);
        c.Annotate.StrokeWidth = 9.0;
        c.Annotate.Color = "#3B82F6";
        c.Annotate.DashStyle = "dashed";
        c.Annotate.CornerRadius = 12.0;
        c.Annotate.BlurIntensity = 18;
        c.Annotate.FontSize = 28.0;
        c.Annotate.FontBold = false;
        c.Annotate.BlurStyle = "gaussian";
        c.Annotate.ArrowPathStyle = "curvedLeft";
        c.Annotate.ArrowBodyStyle = "classic";
        c.Annotate.ArrowOutline = false;
        store.Save(c);

        var reloaded = new ConfigStore(path).Load(out var issues2);
        Assert.Empty(issues2);
        Assert.Equal(9.0, reloaded.Annotate.StrokeWidth);
        Assert.Equal("#3B82F6", reloaded.Annotate.Color);
        Assert.Equal("dashed", reloaded.Annotate.DashStyle);
        Assert.Equal(12.0, reloaded.Annotate.CornerRadius);
        Assert.Equal(18, reloaded.Annotate.BlurIntensity);
        Assert.Equal(28.0, reloaded.Annotate.FontSize);
        Assert.False(reloaded.Annotate.FontBold);
        Assert.Equal("gaussian", reloaded.Annotate.BlurStyle);
        Assert.Equal("curvedLeft", reloaded.Annotate.ArrowPathStyle);
        Assert.Equal("classic", reloaded.Annotate.ArrowBodyStyle);
        Assert.False(reloaded.Annotate.ArrowOutline);
    }

    [Fact]
    public void BadValueRejectsWholeFile()
    {
        var (config, _, issues) = ConfigStore.Parse("""
            [general]
            play_sounds = "yes"
            [history]
            retention_days = 7
            """);
        Assert.Null(config);
        Assert.Single(issues);
        Assert.Equal("general.play_sounds", issues[0].Key);
    }

    [Theory]
    [InlineData("ctrl+shift+4", "Ctrl+Shift+4")]
    [InlineData("Shift + Alt + prtsc", "Alt+Shift+PrintScreen")]
    [InlineData("PrintScreen", "PrintScreen")]
    [InlineData("f5", "F5")]
    public void HotkeyParse(string input, string expected) => Assert.Equal(expected, HotkeyGesture.Parse(input)!.ToString());

    [Theory]
    [InlineData("A")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+A+B")]
    public void HotkeyRejects(string input) => Assert.Null(HotkeyGesture.Parse(input));

    [Fact]
    public void ExportLocationNormalizesExpandsAndResolvesParent()
    {
        using var dir = new TempDir();
        Assert.Equal("~/Pictures/Rockshot", AppPaths.NormalizeExportLocation("   "));
        Assert.Equal("~/Pictures/Rockshot", AppPaths.NormalizeExportLocation(" ~/Pictures\\Rockshot/ "));

        var expandedDefault = AppPaths.ExpandHome("~/Pictures/Rockshot");
        Assert.Equal(System.IO.Path.Combine(AppPaths.HomeDir, "Pictures", "Rockshot"), expandedDefault);
        Assert.DoesNotContain(System.IO.Path.AltDirectorySeparatorChar == '\\' ? '\\' : '/',
            System.IO.Path.DirectorySeparatorChar == '\\' ? expandedDefault : "");

        var missingNested = System.IO.Path.Combine(dir.Path, "nested-a", "nested-b");
        Assert.Equal(dir.Path, AppPaths.ResolveInitialDirectory(missingNested));

        Directory.CreateDirectory(missingNested);
        Assert.Equal(missingNested, AppPaths.ResolveInitialDirectory(missingNested));
    }

    [Theory]
    [InlineData(@"\\nas\share\shots", true)]
    [InlineData("//nas/share/shots", true)]
    [InlineData("  \"\\\\192.168.1.10\\captures\"  ", true)]
    [InlineData(@"\\?\UNC\nas\share\shots", true)]
    [InlineData("//?/UNC/nas/share/shots", true)]
    [InlineData(@"\\?\C:\Users\Joe\Pictures", false)]
    [InlineData(@"C:\Users\Joe\Pictures", false)]
    [InlineData("/Users/joe/Pictures", false)]
    [InlineData("~/Pictures/Rockshot", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsUncPathDetectsSmbAndSkipsLocalPaths(string? path, bool expected)
    {
        Assert.Equal(expected, AppPaths.IsUncPath(path));
    }

    [Fact]
    public void ResolveInitialDirectorySkipsUncPathsWithoutProbingNetwork()
    {
        var resolved = AppPaths.ResolveInitialDirectory(@"\\192.0.2.1\offline-share\rockshot");
        Assert.False(AppPaths.IsUncPath(resolved));
        if (!string.IsNullOrEmpty(resolved))
            Assert.True(Directory.Exists(resolved));
    }

    [Fact]
    public void ExportLocationPersistsAcrossConfigStoreReload()
    {
        using var dir = new TempDir();
        var cfgPath = System.IO.Path.Combine(dir.Path, "config.toml");
        var customDir = System.IO.Path.Combine(dir.Path, "我的截图", "Rockshot Out");
        var store = new ConfigStore(cfgPath);
        var cfg = store.Load(out var issues);
        Assert.Empty(issues);
        cfg.General.ExportLocation = AppPaths.NormalizeExportLocation(customDir);
        store.Save(cfg);

        var reloaded = new ConfigStore(cfgPath).Load(out var reloadIssues);
        Assert.Empty(reloadIssues);
        Assert.Equal(AppPaths.NormalizeExportLocation(customDir), reloaded.General.ExportLocation);
    }

    [Fact]
    public void TranslateSectionRoundTripsMultiEnginesAndLanguagePair()
    {
        using var dir = new TempDir();
        var cfgPath = System.IO.Path.Combine(dir.Path, "config.toml");
        var store = new ConfigStore(cfgPath);
        var cfg = store.Load(out var issues);
        Assert.Empty(issues);

        cfg.Translate.SelectedEngine = "free:google";
        cfg.Translate.EnabledEngines = ["free:google", "free:bilibili", "endpoint"];
        cfg.Translate.PrimaryLanguage = "zh-CN";
        cfg.Translate.SecondaryLanguage = "ja";
        cfg.Translate.TargetLanguage = "";
        cfg.Translate.EndpointBaseUrl = "https://api.example.com/v1";
        cfg.Translate.EndpointModel = "gpt-4.1-mini";
        store.Save(cfg);

        var toml = File.ReadAllText(cfgPath);
        Assert.Contains("enabled_engines", toml);
        Assert.Contains("primary_language = \"zh-CN\"", toml);
        Assert.Contains("secondary_language = \"ja\"", toml);

        var reloaded = new ConfigStore(cfgPath).Load(out var reloadIssues);
        Assert.Empty(reloadIssues);
        Assert.Equal("free:google", reloaded.Translate.SelectedEngine);
        Assert.Equal(["free:google", "free:bilibili", "endpoint"], reloaded.Translate.EnabledEngines);
        Assert.Equal("zh-CN", reloaded.Translate.PrimaryLanguage);
        Assert.Equal("ja", reloaded.Translate.SecondaryLanguage);
        Assert.Equal("", reloaded.Translate.TargetLanguage);
        Assert.Equal("https://api.example.com/v1", reloaded.Translate.EndpointBaseUrl);
        Assert.Equal("gpt-4.1-mini", reloaded.Translate.EndpointModel);

        // 旧配置未写 enabled_engines 或写了空数组时回退到 [selected_engine]
        var (legacy, _, legacyIssues) = ConfigStore.Parse("""
            [capture.translate]
            selected_engine = "free:bilibili"
            enabled_engines = []
            """);
        Assert.Empty(legacyIssues);
        Assert.Equal(["free:bilibili"], legacy!.Translate.EnabledEngines);
    }

    [Fact]
    public void LegacyTranslateShortcutMigratesOnceToCtrlShift1AndShortcutTipsRoundTrips()
    {
        using var dir = new TempDir();
        var cfgPath = System.IO.Path.Combine(dir.Path, "config.toml");
        File.WriteAllText(cfgPath, """
            schema_version = 1
            [capture.screenshot]
            show_shortcut_tips = false
            [shortcuts]
            translate = "Alt+Shift+2"
            """);

        var store = new ConfigStore(cfgPath);
        var loaded = store.Load(out var issues);
        Assert.Empty(issues);
        Assert.False(loaded.Capture.ShowShortcutTips);
        Assert.Equal("Ctrl+Shift+1", loaded.Shortcuts[ShortcutAction.Translate]);

        // 用户若手动改回 Alt+Shift+2，再次加载不再强制迁移
        loaded.Shortcuts[ShortcutAction.Translate] = "Alt+Shift+2";
        store.Save(loaded);
        var reloaded = new ConfigStore(cfgPath).Load(out var reloadIssues);
        Assert.Empty(reloadIssues);
        Assert.Equal("Alt+Shift+2", reloaded.Shortcuts[ShortcutAction.Translate]);
        Assert.False(reloaded.Capture.ShowShortcutTips);
    }

    [Fact]
    public void IncludeRockshotInScreenshotsRoundTrips()
    {
        using var dir = new TempDir();
        var cfgPath = System.IO.Path.Combine(dir.Path, "config.toml");
        var store = new ConfigStore(cfgPath);
        var cfg = store.Load(out var issues);
        Assert.Empty(issues);
        Assert.False(cfg.Capture.IncludeRockshotInScreenshots);

        cfg.Capture.IncludeRockshotInScreenshots = true;
        store.Save(cfg);

        var toml = File.ReadAllText(cfgPath);
        Assert.Contains("include_rockshot = true", toml);

        var reloaded = new ConfigStore(cfgPath).Load(out var reloadIssues);
        Assert.Empty(reloadIssues);
        Assert.True(reloaded.Capture.IncludeRockshotInScreenshots);
    }

    [Fact]
    public void CaptureShortcutTipsRotatesTwoPerSessionWithoutRepeats()
    {
        var cursor = 0;
        var first = CaptureShortcutTips.TakeNext(CaptureTipMode.Area, ref cursor);
        var second = CaptureShortcutTips.TakeNext(CaptureTipMode.Area, ref cursor);
        Assert.Equal(2, first.Count);
        Assert.Equal(2, second.Count);
        Assert.NotEqual(first[0].KeyCap, first[1].KeyCap);
        Assert.NotEqual(first[0].KeyCap, second[0].KeyCap);

        var colorTips = CaptureShortcutTips.TakeNext(CaptureTipMode.PickColor, ref cursor);
        Assert.Equal(2, colorTips.Count);
    }

    [Fact]
    public void OcrSectionRoundTripsPreservesUnknownKeysAndRejectsInvalidAfterAction()
    {
        using var dir = new TempDir();
        var cfgPath = System.IO.Path.Combine(dir.Path, "config.toml");
        File.WriteAllText(cfgPath, """
            schema_version = 1
            [capture.ocr]
            after_action = "window"
            window_auto_copy = true
            mac_recognition_level = "accurate"
            """);

        var store = new ConfigStore(cfgPath);
        var loaded = store.Load(out var issues);
        Assert.Empty(issues);
        Assert.Equal(OcrAfterAction.Window, loaded.Ocr.AfterAction);
        Assert.True(loaded.Ocr.WindowAutoCopy);

        loaded.Ocr.AfterAction = OcrAfterAction.Copy;
        loaded.Ocr.WindowAutoCopy = false;
        store.Save(loaded);

        var written = File.ReadAllText(cfgPath);
        Assert.Contains("after_action = \"copy\"", written);
        Assert.Contains("window_auto_copy = false", written);
        Assert.Contains("mac_recognition_level = \"accurate\"", written);

        var reloaded = new ConfigStore(cfgPath).Load(out var reloadIssues);
        Assert.Empty(reloadIssues);
        Assert.Equal(OcrAfterAction.Copy, reloaded.Ocr.AfterAction);
        Assert.False(reloaded.Ocr.WindowAutoCopy);

        var (invalidCfg, _, invalidIssues) = ConfigStore.Parse("""
            [capture.ocr]
            after_action = "popup"
            """);
        Assert.Null(invalidCfg);
        Assert.Single(invalidIssues);
        Assert.Equal("capture.ocr.after_action", invalidIssues[0].Key);
    }

    [Fact]
    public void ComparisonWindowShowsImagePaneDefaultsTrueAndRoundTrips()
    {
        using var dir = new TempDir();
        var cfgPath = System.IO.Path.Combine(dir.Path, "config.toml");
        var store = new ConfigStore(cfgPath);
        var cfg = store.Load(out var issues);
        Assert.Empty(issues);
        Assert.True(cfg.Capture.ComparisonWindowShowsImagePane);

        cfg.Capture.ComparisonWindowShowsImagePane = false;
        store.Save(cfg);

        var written = File.ReadAllText(cfgPath);
        Assert.Contains("comparison_window_shows_image_pane = false", written);

        var reloaded = new ConfigStore(cfgPath).Load(out var reloadIssues);
        Assert.Empty(reloadIssues);
        Assert.False(reloaded.Capture.ComparisonWindowShowsImagePane);
    }

    [Fact]
    public void AreaSelectionStyleAndAnnotateMemoryKeysRoundTrip()
    {
        using var dir = new TempDir();
        var cfgPath = System.IO.Path.Combine(dir.Path, "config.toml");
        var store = new ConfigStore(cfgPath);
        var cfg = store.Load(out var issues);
        Assert.Empty(issues);
        Assert.Equal(AreaSelectionStyle.Instant, cfg.Capture.AreaSelectionStyle);
        Assert.Equal("#1E293B", cfg.Annotate.LastSolidColor);
        Assert.True(cfg.Annotate.ShowSidebarOnOpen);

        cfg.Capture.AreaSelectionStyle = AreaSelectionStyle.Floating;
        cfg.Annotate.LastSolidColor = "#312E81";
        cfg.Annotate.LastInsetColor = "#0F172A";
        cfg.Annotate.ShowSidebarOnOpen = false;
        store.Save(cfg);

        var written = File.ReadAllText(cfgPath);
        Assert.Contains("area_selection_style = \"floating\"", written);
        Assert.Contains("last_solid_color = \"#312E81\"", written);
        Assert.Contains("show_sidebar_on_open = false", written);

        var reloaded = new ConfigStore(cfgPath).Load(out var reloadIssues);
        Assert.Empty(reloadIssues);
        Assert.Equal(AreaSelectionStyle.Floating, reloaded.Capture.AreaSelectionStyle);
        Assert.Equal("#312E81", reloaded.Annotate.LastSolidColor);
        Assert.Equal("#0F172A", reloaded.Annotate.LastInsetColor);
        Assert.False(reloaded.Annotate.ShowSidebarOnOpen);
    }
}
