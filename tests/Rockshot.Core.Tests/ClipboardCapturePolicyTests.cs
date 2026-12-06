/**
 * [INPUT]: 依赖 Rockshot.Core.Clips.ClipboardCapturePolicy、Rockshot.Core.Config、Rockshot.Core.Storage
 * [OUTPUT]: ClipboardCapturePolicyTests（收录模式、内容三开关、伴生位图剥离、最小像素、单条上限、应用仅屏蔽图片、PNG 单份落盘、总配额淘汰、清理图片、TOML 往返）
 * [POS]: 剪贴板准入守卫与存储瘦身的单测套件，不依赖 WPF，可在 macOS 与 Windows 上运行。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Storage;

namespace Rockshot.Core.Tests;

public class ClipboardCapturePolicyTests
{
    private static ClipboardSnapshot TextSnap(string text, string? app = "notepad.exe") => new()
    {
        PlainText = text,
        SourceAppId = app,
        SourceAppName = "Notepad",
        Representations = [new ClipRepresentation("UnicodeText", System.Text.Encoding.Unicode.GetBytes(text))],
    };

    private static ClipboardSnapshot ImageSnap(int w = 120, int h = 80, int bytes = 2048, string? app = "weixin.exe")
    {
        var data = new byte[bytes];
        Array.Fill(data, (byte)0x5A);
        return new ClipboardSnapshot
        {
            ImagePng = data,
            ImageWidth = w,
            ImageHeight = h,
            SourceAppId = app,
            SourceAppName = "WeChat",
            Representations = [new ClipRepresentation("PNG", data)],
        };
    }

    private static ClipboardSnapshot FileSnap(string path, string? app = "explorer.exe") => new()
    {
        FilePaths = [path],
        SourceAppId = app,
        SourceAppName = "Explorer",
        Representations = [new ClipRepresentation("FileDrop", System.Text.Encoding.UTF8.GetBytes(path))],
    };

    [Fact]
    public void LightModeSkipsExternalImagesAndFilesWhileKeepingTextAndOwnWrites()
    {
        var cfg = new RockshotConfig.ClipboardSection { CaptureMode = ClipboardCaptureMode.Light };
        Assert.NotNull(ClipboardCapturePolicy.Apply(TextSnap("hello"), cfg));
        Assert.Null(ClipboardCapturePolicy.Apply(ImageSnap(), cfg));
        Assert.Null(ClipboardCapturePolicy.Apply(FileSnap(@"C:\a\report.pdf"), cfg));
        Assert.Null(ClipboardCapturePolicy.Apply(FileSnap(@"C:\a\photo.png"), cfg));
        Assert.NotNull(ClipboardCapturePolicy.Apply(ImageSnap(), cfg, isOwnWrite: true));
    }

    [Fact]
    public void CollectOnlyModeSkipsExternalUnlessCollectingOrOwnWrite()
    {
        var cfg = new RockshotConfig.ClipboardSection { CaptureMode = ClipboardCaptureMode.CollectOnly };
        Assert.Null(ClipboardCapturePolicy.Apply(TextSnap("note"), cfg, isOwnWrite: false, isLiveCollecting: false));
        Assert.NotNull(ClipboardCapturePolicy.Apply(TextSnap("note"), cfg, isOwnWrite: false, isLiveCollecting: true));
        Assert.NotNull(ClipboardCapturePolicy.Apply(ImageSnap(), cfg, isOwnWrite: true, isLiveCollecting: false));
    }

    [Fact]
    public void StripsCompanionPngFromExcelAndRichTextCopies()
    {
        var png = new byte[16_384];
        var excelSnap = new ClipboardSnapshot
        {
            PlainText = "Q1\t120",
            HasRichText = true,
            ImagePng = png,
            ImageWidth = 300,
            ImageHeight = 60,
            SourceAppId = "excel.exe",
            Representations =
            [
                new ClipRepresentation("UnicodeText", System.Text.Encoding.Unicode.GetBytes("Q1\t120")),
                new ClipRepresentation("HTML Format", "<table></table>"u8.ToArray()),
                new ClipRepresentation("PNG", png),
            ],
        };

        var cfg = new RockshotConfig.ClipboardSection { StripCompanionImages = true };
        var cleaned = ClipboardCapturePolicy.Apply(excelSnap, cfg);
        Assert.NotNull(cleaned);
        Assert.False(cleaned!.HasImageData);
        Assert.Null(cleaned.ImagePng);
        Assert.Equal(2, cleaned.Representations.Count);
        Assert.DoesNotContain(cleaned.Representations, r => r.Format == "PNG");
    }

    [Fact]
    public void AppAllowlistBlocklistAndImageOnlyExclusion()
    {
        var cfg = new RockshotConfig.ClipboardSection
        {
            ImageExcludedApps = ["figma.exe"],
        };
        Assert.NotNull(ClipboardCapturePolicy.Apply(TextSnap("#2563EB", "figma.exe"), cfg));
        Assert.Null(ClipboardCapturePolicy.Apply(ImageSnap(app: "figma.exe"), cfg));

        cfg.AppFilterMode = ClipboardAppFilterMode.Include;
        cfg.AllowedApps = ["code.exe", "1password.exe"];
        Assert.True(ClipboardCapturePolicy.ShouldReadSourceApp("code.exe", cfg));
        Assert.False(ClipboardCapturePolicy.ShouldReadSourceApp("chrome.exe", cfg));
        Assert.False(ClipboardCapturePolicy.ShouldReadSourceApp("1password.exe", cfg));
    }

    [Fact]
    public void SmallImagesAndMaxItemSizeGuardrails()
    {
        var cfg = new RockshotConfig.ClipboardSection { IgnoreSmallImages = true, MaxItemMb = 1 };
        Assert.Null(ClipboardCapturePolicy.Apply(ImageSnap(w: 16, h: 16), cfg));
        Assert.NotNull(ClipboardCapturePolicy.Apply(ImageSnap(w: 64, h: 64, bytes: 512 * 1024), cfg));
        Assert.Null(ClipboardCapturePolicy.Apply(ImageSnap(w: 64, h: 64, bytes: 2 * 1024 * 1024), cfg));
    }

    [Fact]
    public void PayloadStoreSharesSingleImagePngWithoutDuplicateBin()
    {
        using var dir = new TempDir();
        var payloads = new PayloadStore(dir.Path);
        var id = Guid.NewGuid();
        var png = new byte[] { 137, 80, 78, 71, 1, 2, 3 };
        payloads.Write(id, [new ClipRepresentation("PNG", png)], png, [9, 9]);

        var files = Directory.GetFiles(payloads.DirectoryOf(id)).Select(f => Path.GetFileName(f)!).Order().ToArray();
        Assert.Equal(new[] { "image.png", "manifest.json", "thumb.png" }, files);

        var back = payloads.Read(id);
        Assert.Single(back);
        Assert.Equal("PNG", back[0].Format);
        Assert.Equal(png, back[0].Data);
        Assert.True(payloads.DiskUsageBytes() > 0);
    }

    [Fact]
    public void StorageQuotaAndClearImageClipsPreserveTextAndFavorites()
    {
        using var dir = new TempDir();
        using var store = new LibraryStore(Path.Combine(dir.Path, "db.sqlite"));
        var now = DateTimeOffset.Now;

        var fav = store.UpsertClip(new ClipRecord
        {
            Kind = ClipKind.Image, Title = "fav", ContentHash = "h-fav", ByteSize = 700_000, CreatedAt = now.AddMinutes(-30),
        }).Record;
        store.SetClipFavorite(fav.Id, true);

        var oldImg = store.UpsertClip(new ClipRecord
        {
            Kind = ClipKind.Image, Title = "old", ContentHash = "h-old", ByteSize = 650_000, CreatedAt = now.AddMinutes(-20),
        }).Record;
        var text = store.UpsertClip(new ClipRecord
        {
            Kind = ClipKind.Text, Title = "txt", PlainText = "txt", ContentHash = "h-txt", ByteSize = 64, CreatedAt = now.AddMinutes(-10),
        }).Record;
        var newImg = store.UpsertClip(new ClipRecord
        {
            Kind = ClipKind.Image, Title = "new", ContentHash = "h-new", ByteSize = 600_000, CreatedAt = now,
        }).Record;

        var evicted = store.PruneClips(maxCount: 1000, retentionDays: 30, maxStorageBytes: 1_000_000, now);
        Assert.Equal([oldImg.Id], evicted);

        var clearedImages = store.ClearImageClips(keepFavorites: true);
        Assert.Equal([newImg.Id], clearedImages);

        var remaining = store.AllClips().Select(r => r.Id).ToHashSet();
        Assert.Equal(new HashSet<Guid> { fav.Id, text.Id }, remaining);
    }

    [Fact]
    public void ConfigRoundTripsAllGuardFields()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "config.toml");
        var store = new ConfigStore(path);
        var cfg = new RockshotConfig();
        cfg.Clipboard.CaptureMode = ClipboardCaptureMode.Light;
        cfg.Clipboard.CaptureText = true;
        cfg.Clipboard.CaptureImages = false;
        cfg.Clipboard.CaptureFiles = false;
        cfg.Clipboard.MaxItemMb = 10;
        cfg.Clipboard.MaxStorageMb = 250;
        cfg.Clipboard.IgnoreSmallImages = true;
        cfg.Clipboard.StripCompanionImages = true;
        cfg.Clipboard.AppFilterMode = ClipboardAppFilterMode.Include;
        cfg.Clipboard.AllowedApps = ["code.exe", "notepad.exe"];
        cfg.Clipboard.ImageExcludedApps = ["weixin.exe", "figma.exe"];
        store.Save(cfg);

        var loaded = new ConfigStore(path).Load(out var issues);
        Assert.Empty(issues);
        Assert.Equal(ClipboardCaptureMode.Light, loaded.Clipboard.CaptureMode);
        Assert.False(loaded.Clipboard.CaptureImages);
        Assert.False(loaded.Clipboard.CaptureFiles);
        Assert.Equal(10, loaded.Clipboard.MaxItemMb);
        Assert.Equal(250, loaded.Clipboard.MaxStorageMb);
        Assert.True(loaded.Clipboard.IgnoreSmallImages);
        Assert.Equal(ClipboardAppFilterMode.Include, loaded.Clipboard.AppFilterMode);
        Assert.Equal(["code.exe", "notepad.exe"], loaded.Clipboard.AllowedApps);
        Assert.Equal(["weixin.exe", "figma.exe"], loaded.Clipboard.ImageExcludedApps);
    }
}
