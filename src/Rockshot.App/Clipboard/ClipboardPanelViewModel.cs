/**
 * [INPUT]: 依赖 Clipboard/ClipLibrary、Rockshot.Core.Clips（FeedBuilder、FeedCategories、ClipColorParser）、Capture/ImageCodec、Theme/Glyphs、Infrastructure/L10n
 * [OUTPUT]: ClipboardPanelViewModel（侧栏分类与计数、按天分组的条目、智能搜索与斜杠建议、选中项详情）、FeedRow、SidebarRow
 * [POS]: 剪贴板面板的状态层。数据变化时为每条缓存分类集合（FeedCategories.Memberships），
 *        计数与过滤只做集合查找；搜索 120ms 防抖，斜杠建议即时更新（规则在 Core ClipSmartQuery）。缩略图在后台解码，不阻塞界面线程。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Clips;

namespace Rockshot.App.Clipboard;

internal abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

internal sealed class SidebarRow : Observable
{
    private int count;
    public FeedCategory? Category { get; init; }
    public string? Tag { get; init; }
    public string Label { get; init; } = "";
    public string Glyph { get; init; } = "";
    public bool IsHeader { get; init; }
    public bool IsSub { get; init; }
    public int Count { get => count; set { if (Set(ref count, value)) Raise(nameof(IsVisible)); } }
    /// <summary>文件子分类与标签数量为 0 时隐藏。</summary>
    public bool IsVisible => IsHeader || (!IsSub && Tag is null) || Count > 0;
}

internal sealed class FeedRow : Observable
{
    private BitmapSource? thumbnail;

    public FeedItem Item { get; }
    public HashSet<FeedCategory> Memberships { get; }
    public string Title { get; }
    public string Meta { get; }
    public string Glyph { get; }
    public string DayLabel { get; }
    public Brush? Swatch { get; }
    public string? ThumbnailPath { get; }
    public bool IsFavorite => Item.IsFavorite;
    public bool HasThumbnail => ThumbnailPath is not null;
    public int Index { get; set; }
    public string ShortcutHint => Index < 9 ? $"Ctrl+{Index + 1}" : "";

    public BitmapSource? Thumbnail { get => thumbnail; set => Set(ref thumbnail, value); }

    public FeedRow(FeedItem item, string? thumbnailPath, DateTimeOffset now)
    {
        Item = item;
        Memberships = FeedCategories.Memberships(item);
        ThumbnailPath = thumbnailPath;
        Title = item.Title.ReplaceLineEndings(" ").Trim() is { Length: > 0 } t ? t : L10n.T("panel.untitled");
        var source = item.SourceAppName ?? "";
        Meta = source.Length > 0 ? $"{source} · {Ago(item.Date, now)}" : Ago(item.Date, now);
        Glyph = GlyphOf(item);
        DayLabel = FeedBuilder.Bucket(item.Date, now) switch
        {
            DayBucket.Today => L10n.T("panel.today"),
            DayBucket.Yesterday => L10n.T("panel.yesterday"),
            DayBucket.ThisWeek => L10n.T("panel.thisWeek"),
            _ => L10n.T("panel.earlier"),
        };
        if (item is ClipFeedItem { Record.Kind: ClipKind.Color } c && ClipColorParser.Parse(c.Record.PlainText ?? "") is { } color)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(color.A * 255), (byte)(color.R * 255), (byte)(color.G * 255), (byte)(color.B * 255)));
            b.Freeze();
            Swatch = b;
        }
    }

    private static string GlyphOf(FeedItem item) => item switch
    {
        CaptureFeedItem { Record.CaptureType: CaptureType.Video } => Glyphs.Video,
        CaptureFeedItem => Glyphs.Camera,
        ClipFeedItem c => c.Record.Kind switch
        {
            ClipKind.Link => Glyphs.Link,
            ClipKind.Code => Glyphs.Code,
            ClipKind.Color => Glyphs.Color,
            ClipKind.Image => Glyphs.Photo,
            ClipKind.File => c.FileFamily switch
            {
                ClipFileFamily.Video => Glyphs.Video,
                ClipFileFamily.Audio => Glyphs.Audio,
                ClipFileFamily.Archive => Glyphs.Archive,
                ClipFileFamily.Webpage => Glyphs.Globe,
                _ => Glyphs.Document,
            },
            _ => Glyphs.Text,
        },
        _ => Glyphs.Text,
    };

    private static string Ago(DateTimeOffset date, DateTimeOffset now)
    {
        var span = now - date;
        if (span.TotalMinutes < 1) return L10n.T("panel.justNow");
        if (span.TotalHours < 1) return string.Format(L10n.T("panel.minutesAgo"), (int)span.TotalMinutes);
        if (span.TotalDays < 1) return date.LocalDateTime.ToString("HH:mm");
        return date.LocalDateTime.ToString("MM-dd HH:mm");
    }
}

internal sealed class ClipboardPanelViewModel : Observable
{
    private readonly ClipLibrary library;
    private readonly DispatcherTimer searchDebounce;
    private readonly Dictionary<string, BitmapSource> thumbnailCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> thumbnailOrder = new();
    private readonly HashSet<string> loadingThumbnails = new(StringComparer.OrdinalIgnoreCase);
    private List<FeedRow> allRows = [];
    private string search = "";
    private SidebarRow? selectedSidebar;
    private FeedRow? selected;
    private BitmapSource? previewImage;
    private int previewGeneration;

    public ObservableCollection<SidebarRow> Sidebar { get; } = [];
    public ObservableCollection<FeedRow> Rows { get; } = [];
    public ICollectionView RowsView { get; }

    public ClipboardPanelViewModel(ClipLibrary library)
    {
        this.library = library;
        RowsView = CollectionViewSource.GetDefaultView(Rows);
        RowsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FeedRow.DayLabel)));
        searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        searchDebounce.Tick += (_, _) =>
        {
            searchDebounce.Stop();
            ApplyFilter();
        };
        BuildSidebar();
        library.FileChanged += path => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            thumbnailCache.Remove(path);
            loadingThumbnails.Remove(path);
            foreach (var r in allRows.Where(r => string.Equals(r.ThumbnailPath, path, StringComparison.OrdinalIgnoreCase)))
            {
                r.Thumbnail = null;
                LoadThumbnail(r);
            }
            if (selected is not null && string.Equals(library.ImagePathOf(selected.Item), path, StringComparison.OrdinalIgnoreCase))
                LoadPreviewImage(selected);
        });
    }

    public string Search
    {
        get => search;
        set
        {
            if (!Set(ref search, value)) return;
            Suggestions = ClipSmartQuery.SlashSuggestions(value);
            searchDebounce.Stop();
            searchDebounce.Start();
        }
    }

    private IReadOnlyList<string> suggestions = [];

    /// <summary>搜索框最后一个词以 / 开头时的斜杠令牌建议（/shot /code …），点一下或按 Tab 补全。</summary>
    public IReadOnlyList<string> Suggestions
    {
        get => suggestions;
        private set
        {
            if (suggestions.SequenceEqual(value)) return;
            suggestions = value;
            Raise();
            Raise(nameof(HasSuggestions));
        }
    }

    public bool HasSuggestions => suggestions.Count > 0;

    public void ApplySuggestion(string token) => Search = ClipSmartQuery.ApplySuggestion(token, search);

    public void DismissSuggestions() => Suggestions = [];

    public SidebarRow? SelectedSidebar
    {
        get => selectedSidebar;
        set
        {
            if (value is { IsHeader: true }) return;
            if (Set(ref selectedSidebar, value)) ApplyFilter();
        }
    }

    public FeedRow? Selected
    {
        get => selected;
        set
        {
            if (!Set(ref selected, value)) return;
            LoadPreviewImage(value);
            Raise(nameof(PreviewText));
            Raise(nameof(PreviewSwatch));
            Raise(nameof(PreviewMeta));
            Raise(nameof(PreviewTags));
            Raise(nameof(HasSelection));
            Raise(nameof(CanEdit));
            Raise(nameof(CanTag));
        }
    }

    public bool HasSelection => selected is not null;
    public bool CanEdit => selected is not null && library.ImagePathOf(selected.Item) is not null;
    public bool CanTag => selected?.Item is ClipFeedItem;

    public string? PreviewText => selected?.Item switch
    {
        ClipFeedItem { Record.Kind: ClipKind.Image } c => c.Record.OcrText,
        ClipFeedItem c => c.Record.PlainText ?? c.Record.FilePaths,
        CaptureFeedItem c => c.RecognizedText,
        _ => null,
    };

    public BitmapSource? PreviewImage
    {
        get => previewImage;
        private set => Set(ref previewImage, value);
    }

    private void LoadPreviewImage(FeedRow? row)
    {
        var gen = ++previewGeneration;
        if (row is null || library.ImagePathOf(row.Item) is not { } path)
        {
            PreviewImage = null;
            return;
        }
        EnsureThumbnailLoaded(row);
        if (row.Thumbnail is { } thumb)
            PreviewImage = thumb;
        else if (row.ThumbnailPath is { } tp && thumbnailCache.TryGetValue(tp, out var cached))
            PreviewImage = cached;
        else
            PreviewImage = null;

        var ui = TaskScheduler.FromCurrentSynchronizationContext();
        Task.Run(() => ImageCodec.LoadThumbnail(path, 600)).ContinueWith(t =>
        {
            if (gen != previewGeneration || !ReferenceEquals(selected, row)) return;
            if (t.IsCompletedSuccessfully && t.Result is { } bmp)
                PreviewImage = bmp;
        }, ui);
    }

    public Brush? PreviewSwatch => selected?.Swatch;

    public string PreviewMeta
    {
        get
        {
            if (selected is null) return "";
            var parts = new List<string> { selected.Item.Date.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") };
            switch (selected.Item)
            {
                case ClipFeedItem c:
                    if (c.Record.ImageWidth is { } w) parts.Add($"{w} × {c.Record.ImageHeight}");
                    parts.Add(FormatBytes(c.Record.ByteSize));
                    if (c.Record.SourceAppName is { } s) parts.Add(s);
                    break;
                case CaptureFeedItem c:
                    parts.Add($"{c.Record.Width} × {c.Record.Height}");
                    parts.Add(FormatBytes(c.Record.ByteSize));
                    break;
            }
            return string.Join(" · ", parts);
        }
    }

    public string PreviewTags
    {
        get => selected?.Item.Tags is { Count: > 0 } tags ? string.Join(", ", tags) : "";
        set
        {
            if (selected is null) return;
            library.SetTags(selected.Item, value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }
    }

    // ============================================================
    // MARK: - Data
    // ============================================================

    public void Reload()
    {
        var keep = selected?.Item.Id;
        var now = DateTimeOffset.Now;
        allRows = library.Feed().Select(i => new FeedRow(i, library.ThumbnailPathOf(i), now)).ToList();
        UpdateCounts();
        ApplyFilter(keep);
    }

    public void ResetFilters()
    {
        search = "";
        Raise(nameof(Search));
        Suggestions = [];
        selectedSidebar = Sidebar.First(r => r.Category == FeedCategory.All);
        Raise(nameof(SelectedSidebar));
    }

    private void BuildSidebar()
    {
        Sidebar.Clear();
        foreach (var group in Enum.GetValues<FeedGroup>())
        {
            Sidebar.Add(new SidebarRow { IsHeader = true, Label = L10n.T($"panel.group.{group.ToString().ToLowerInvariant()}") });
            foreach (var c in Enum.GetValues<FeedCategory>().Where(c => c.Group() == group))
            {
                Sidebar.Add(new SidebarRow
                {
                    Category = c,
                    Label = L10n.T($"panel.category.{c.ToString().ToLowerInvariant()}"),
                    Glyph = CategoryGlyph(c),
                    IsSub = c.IsFileSubcategory(),
                });
            }
        }
        Sidebar.Add(new SidebarRow { IsHeader = true, Label = L10n.T("panel.group.tags") });
        selectedSidebar = Sidebar.First(r => r.Category == FeedCategory.All);
    }

    private void UpdateCounts()
    {
        foreach (var row in Sidebar.Where(r => r.Category is not null))
            row.Count = allRows.Count(r => r.Memberships.Contains(row.Category!.Value));

        // 标签行按当前数据重建
        var tagCounts = allRows.SelectMany(r => r.Item.Tags).GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
        foreach (var stale in Sidebar.Where(r => r.Tag is not null && !tagCounts.ContainsKey(r.Tag)).ToList()) Sidebar.Remove(stale);
        foreach (var (tag, count) in tagCounts.OrderBy(kv => kv.Key))
        {
            var row = Sidebar.FirstOrDefault(r => r.Tag == tag);
            if (row is null)
            {
                row = new SidebarRow { Tag = tag, Label = "#" + tag, Glyph = Glyphs.Tag };
                Sidebar.Add(row);
            }
            row.Count = count;
        }
    }

    private void ApplyFilter(Guid? keep = null)
    {
        var filter = new FeedFilter(
            selectedSidebar?.Category ?? FeedCategory.All,
            selectedSidebar?.Tag,
            null,
            search);
        var byId = allRows.ToDictionary(r => r.Item.Id);
        var visible = FeedBuilder.Filter(allRows.Select(r => r.Item), filter, i => byId[i.Id].Memberships);
        var visibleIds = visible.Select(i => i.Id).ToHashSet();
        Rows.Clear();
        var index = 0;
        foreach (var row in allRows.Where(r => visibleIds.Contains(r.Item.Id)))
        {
            row.Index = index++;
            Rows.Add(row);
            if (row.Index <= 48) LoadThumbnail(row);
        }
        Selected = Rows.FirstOrDefault(r => r.Item.Id == keep) ?? Rows.FirstOrDefault();
    }

    public void EnsureThumbnailLoaded(FeedRow row) => LoadThumbnail(row);

    public void TrimIdleCache()
    {
        previewGeneration++;
        PreviewImage = null;
        if (thumbnailCache.Count <= 32) return;
        thumbnailCache.Clear();
        thumbnailOrder.Clear();
        loadingThumbnails.Clear();
        foreach (var row in allRows) row.Thumbnail = null;
    }

    private void LoadThumbnail(FeedRow row)
    {
        if (row.ThumbnailPath is not { } path || row.Thumbnail is not null) return;
        if (thumbnailCache.TryGetValue(path, out var cached))
        {
            row.Thumbnail = cached;
            return;
        }
        if (!loadingThumbnails.Add(path)) return;
        var ui = TaskScheduler.FromCurrentSynchronizationContext();
        Task.Run(() => ImageCodec.LoadThumbnail(path, 160)).ContinueWith(t =>
        {
            loadingThumbnails.Remove(path);
            if (!t.IsCompletedSuccessfully || t.Result is not { } bmp) return;
            if (!thumbnailCache.ContainsKey(path))
            {
                while (thumbnailCache.Count >= 128 && thumbnailOrder.TryDequeue(out var oldest))
                    thumbnailCache.Remove(oldest);
                thumbnailOrder.Enqueue(path);
            }
            thumbnailCache[path] = bmp;
            foreach (var r in allRows)
            {
                if (r.Thumbnail is null && string.Equals(r.ThumbnailPath, path, StringComparison.OrdinalIgnoreCase))
                    r.Thumbnail = bmp;
            }
        }, ui);
    }

    private static string CategoryGlyph(FeedCategory c) => c switch
    {
        FeedCategory.All => Glyphs.Library,
        FeedCategory.Favorites => Glyphs.Star,
        FeedCategory.Captures => Glyphs.Camera,
        FeedCategory.Text => Glyphs.Text,
        FeedCategory.Link => Glyphs.Link,
        FeedCategory.Code => Glyphs.Code,
        FeedCategory.Color => Glyphs.Color,
        FeedCategory.Image => Glyphs.Photo,
        FeedCategory.Video => Glyphs.Video,
        FeedCategory.Audio => Glyphs.Audio,
        FeedCategory.Spreadsheet => Glyphs.Grid,
        FeedCategory.Presentation => Glyphs.Slides,
        FeedCategory.Webpage => Glyphs.Globe,
        FeedCategory.Archive => Glyphs.Archive,
        _ => Glyphs.Document,
    };

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} MB",
    };
}
