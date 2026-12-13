/**
 * [INPUT]: 依赖 Clips/ClipRecord、Clips/ClipFileFamily、Text/TextFold
 * [OUTPUT]: CaptureRecord（截图历史行）、FeedItem（统一条目）、FeedCategory 与 FeedCategories（分组、归属）、WinPath（跨平台取 Windows 文件名）
 * [POS]: “截图只是一种 Clip”的落点。两张表各自存储、各自保留，在这里合成一条按时间排序的流。
 *        截图同时归入「截图」与「图片」或「视频」。分类规则与 macOS ClipFeedItem.swift 一致。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Text;

namespace Rockshot.Core.Clips;

public enum CaptureType { Screenshot, Video }

public sealed record CaptureRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string FilePath { get; init; } = "";
    public string FileName => WinPath.FileName(FilePath);
    public CaptureType CaptureType { get; init; } = CaptureType.Screenshot;
    public DateTimeOffset CapturedAt { get; init; } = DateTimeOffset.Now;
    public int Width { get; init; }
    public int Height { get; init; }
    public long ByteSize { get; init; }
    /// <summary>true 表示文件在临时目录，尚未保存到导出目录。</summary>
    public bool IsTemporary { get; init; }
}

// ============================================================
// MARK: - Item
// ============================================================

public abstract record FeedItem
{
    public abstract Guid Id { get; }
    public abstract DateTimeOffset Date { get; }
    public abstract bool IsFavorite { get; }
    public abstract string Title { get; }
    public virtual IReadOnlyList<string> Tags => [];
    public abstract string? SourceAppName { get; }
    public abstract string? SourceAppId { get; }
    private IReadOnlySet<string>? cachedTypeNames;
    /// <summary>`type:` 搜索使用的名字集合（按需计算一次并缓存）。</summary>
    public IReadOnlySet<string> TypeNames => cachedTypeNames ??= ComputeTypeNames();
    protected abstract IReadOnlySet<string> ComputeTypeNames();
    public abstract string SearchableText { get; }
    /// <summary>图片、截图、视频的像素尺寸；文本与文件为 null。智能搜索的尺寸与横竖图令牌用它。</summary>
    public virtual (int Width, int Height)? PixelSize => null;

    private string? folded;
    /// <summary>预折叠全文，搜索时只做子串查找。</summary>
    public string FoldedText => folded ??= TextFold.Fold(SearchableText);
}

public sealed record ClipFeedItem(ClipRecord Record) : FeedItem
{
    public override Guid Id => Record.Id;
    public override DateTimeOffset Date => Record.CreatedAt;
    public override bool IsFavorite => Record.IsFavorite;
    public override string Title => Record.Title;
    public override IReadOnlyList<string> Tags => Record.Tags;
    public override string? SourceAppName => Record.SourceAppName;
    public override string? SourceAppId => Record.SourceAppId;

    public ClipFileFamily? FileFamily =>
        Record.Kind == ClipKind.File ? ClipFileFamilies.Of(Record.FileList) : null;

    protected override IReadOnlySet<string> ComputeTypeNames()
    {
        var names = new HashSet<string>(Record.Kind.SearchAliases());
        foreach (var p in Record.FileList) names.Add(ClipClassifier.Extension(p));
        if (FileFamily is { } f) names.UnionWith(f.SearchAliases());
        return names;
    }

    public override string SearchableText =>
        string.Join("\n", Record.Title, Record.SearchableText, Record.SourceAppName ?? "");

    public override (int Width, int Height)? PixelSize =>
        Record.ImageWidth is { } w && Record.ImageHeight is { } h ? (w, h) : null;
}

public sealed record CaptureFeedItem(
    CaptureRecord Record,
    string? RecognizedText,
    bool Favorite,
    IReadOnlyList<string>? CaptureTags = null) : FeedItem
{
    public override Guid Id => Record.Id;
    public override DateTimeOffset Date => Record.CapturedAt;
    public override bool IsFavorite => Favorite;
    public override string Title => Record.FileName;
    public override IReadOnlyList<string> Tags => CaptureTags ?? [];
    public override string? SourceAppName => "Rockshot";
    public override string? SourceAppId => "rockshot.exe";

    protected override IReadOnlySet<string> ComputeTypeNames() => new HashSet<string>
    {
        "capture", "screenshot", Record.CaptureType == CaptureType.Video ? "video" : "screenshot",
        ClipClassifier.Extension(Record.FilePath),
    };

    public override string SearchableText => string.Join("\n", Record.FileName, RecognizedText ?? "");

    public override (int Width, int Height)? PixelSize => Record.Width > 0 && Record.Height > 0 ? (Record.Width, Record.Height) : null;
}

// ============================================================
// MARK: - Category
// ============================================================

public enum FeedCategory
{
    All, Favorites, Captures,
    Text, Link, Code, Color,
    Image, Video, Audio,
    File, Pdf, Document, Spreadsheet, Presentation, Webpage, Archive,
}

public enum FeedGroup { Library, Content, Media, Files }

public static class FeedCategories
{
    public static FeedGroup Group(this FeedCategory c) => c switch
    {
        FeedCategory.All or FeedCategory.Favorites or FeedCategory.Captures => FeedGroup.Library,
        FeedCategory.Text or FeedCategory.Link or FeedCategory.Code or FeedCategory.Color => FeedGroup.Content,
        FeedCategory.Image or FeedCategory.Video or FeedCategory.Audio => FeedGroup.Media,
        _ => FeedGroup.Files,
    };

    /// <summary>文件的子分类：侧栏缩进显示，数量为 0 时隐藏。</summary>
    public static bool IsFileSubcategory(this FeedCategory c) => c.Group() == FeedGroup.Files && c != FeedCategory.File;

    public static ClipFileFamily? FileFamily(this FeedCategory c) => c switch
    {
        FeedCategory.Video => ClipFileFamily.Video,
        FeedCategory.Audio => ClipFileFamily.Audio,
        FeedCategory.Pdf => ClipFileFamily.Pdf,
        FeedCategory.Document => ClipFileFamily.Document,
        FeedCategory.Spreadsheet => ClipFileFamily.Spreadsheet,
        FeedCategory.Presentation => ClipFileFamily.Presentation,
        FeedCategory.Webpage => ClipFileFamily.Webpage,
        FeedCategory.Archive => ClipFileFamily.Archive,
        _ => null,
    };

    /// <summary>条目所属的全部分类（含 All）。界面按条目缓存，计数与过滤只做集合查找。</summary>
    public static HashSet<FeedCategory> Memberships(FeedItem item)
    {
        var result = new HashSet<FeedCategory> { FeedCategory.All };
        if (item.IsFavorite) result.Add(FeedCategory.Favorites);
        switch (item)
        {
            case CaptureFeedItem c:
                result.Add(FeedCategory.Captures);
                result.Add(c.Record.CaptureType == CaptureType.Video ? FeedCategory.Video : FeedCategory.Image);
                break;
            case ClipFeedItem clip:
                switch (clip.Record.Kind)
                {
                    case ClipKind.Text or ClipKind.RichText: result.Add(FeedCategory.Text); break;
                    case ClipKind.Link: result.Add(FeedCategory.Link); break;
                    case ClipKind.Code: result.Add(FeedCategory.Code); break;
                    case ClipKind.Color: result.Add(FeedCategory.Color); break;
                    case ClipKind.Image: result.Add(FeedCategory.Image); break;
                    case ClipKind.File:
                        var family = clip.FileFamily ?? ClipFileFamily.Other;
                        if (family == ClipFileFamily.Video) result.Add(FeedCategory.Video);
                        else if (family == ClipFileFamily.Audio) result.Add(FeedCategory.Audio);
                        else
                        {
                            result.Add(FeedCategory.File);
                            foreach (var sub in Enum.GetValues<FeedCategory>())
                                if (sub.IsFileSubcategory() && sub.FileFamily() == family) result.Add(sub);
                        }
                        break;
                }
                break;
        }
        return result;
    }
}

/// <summary>Windows 路径的文件名，同时认 \\ 与 /：Core 在 macOS 上跑单测时也要按 Windows 规则拆。</summary>
public static class WinPath
{
    public static string FileName(string? path) =>
        string.IsNullOrEmpty(path) ? "" : path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
}
