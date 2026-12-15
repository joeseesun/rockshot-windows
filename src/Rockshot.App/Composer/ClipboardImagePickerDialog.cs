/**
 * [INPUT]: 依赖 Clipboard/ClipLibrary、Capture/ImageCodec、Theme/Palette、Infrastructure/L10n 与 Rockshot.Core.Clips
 * [OUTPUT]: ClipboardImagePickerDialog（从剪贴板与截图历史按序多选或单选图片的 WPF 画廊弹窗）
 * [POS]: 打通 Windows 版剪贴板资料库与拼图/切图/标注工作室的选图弹窗，与 macOS ComposerClipboardPickerSheet 对齐。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Clips;

namespace Rockshot.App.Composer;

internal sealed class ClipboardImagePickerDialog : Window
{
    private enum FilterMode { All, Captures, Clips }

    private sealed record Entry(string Key, string Name, BitmapSource Thumbnail, Func<BitmapSource?> LoadFull, bool IsCapture, string Meta);
    private sealed record TileVisual(Border Card, Border Badge, TextBlock BadgeText);

    private readonly ClipLibrary library;
    private readonly bool allowsMultiple;
    private readonly int maxSelection;
    private readonly WrapPanel grid = new();
    private readonly List<string> selectedOrder = [];
    private readonly Dictionary<string, Entry> selectedEntries = [];
    private readonly Dictionary<string, BitmapSource> thumbCache = [];
    private readonly Dictionary<string, TileVisual> visibleTiles = [];
    private readonly Dictionary<FilterMode, Button> filterButtons = [];
    private readonly Button confirmButton;
    private FilterMode filter = FilterMode.All;
    private IReadOnlyList<(string Name, BitmapSource Image)> picked = [];

    private ClipboardImagePickerDialog(ClipLibrary library, bool allowsMultiple, int maxSelection)
    {
        this.library = library;
        this.allowsMultiple = allowsMultiple;
        this.maxSelection = Math.Max(1, maxSelection);

        Title = L10n.T("composer.pickerTitle");
        Width = 640;
        Height = 500;
        MinWidth = 520;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush("Rs.WindowBg");
        Foreground = Palette.Brush("Rs.Text");
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Rockshot-256.png"));

        var root = new DockPanel();

        // 顶部筛选条
        var topBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 12, 14, 8) };
        foreach (var (mode, key) in new[]
        {
            (FilterMode.All, "composer.pickerAll"),
            (FilterMode.Captures, "composer.pickerCaptures"),
            (FilterMode.Clips, "composer.pickerClips"),
        })
        {
            var btn = new Button
            {
                Content = L10n.T(key),
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 8, 0),
            };
            btn.Click += (_, _) =>
            {
                if (filter == mode) return;
                filter = mode;
                Reload();
            };
            filterButtons[mode] = btn;
            topBar.Children.Add(btn);
        }
        DockPanel.SetDock(topBar, Dock.Top);
        root.Children.Add(topBar);

        // 底栏确认与取消
        var footer = new DockPanel { Margin = new Thickness(14, 10, 14, 12), LastChildFill = false };
        var cancel = new Button { Content = L10n.T("composer.pickerCancel"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        confirmButton = new Button
        {
            Content = string.Format(L10n.T("composer.pickerConfirm"), 0),
            Padding = new Thickness(16, 6, 16, 6),
            IsEnabled = false,
            Style = (Style)Application.Current.Resources["Rs.AccentButton"],
        };
        confirmButton.Click += (_, _) => CommitSelection();
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        rightBtns.Children.Add(cancel);
        if (allowsMultiple) rightBtns.Children.Add(confirmButton);
        DockPanel.SetDock(rightBtns, Dock.Right);
        footer.Children.Add(rightBtns);
        var footerWrap = new Border
        {
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footer,
        };
        DockPanel.SetDock(footerWrap, Dock.Bottom);
        root.Children.Add(footerWrap);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(14, 6, 14, 10),
            Content = grid,
        };
        root.Children.Add(scroll);
        Content = root;

        Loaded += (_, _) => Reload();
    }

    public static IReadOnlyList<(string Name, BitmapSource Image)> Pick(
        Window? owner,
        ClipLibrary library,
        bool allowsMultiple,
        int maxSelection = 5)
    {
        var dialog = new ClipboardImagePickerDialog(library, allowsMultiple, maxSelection);
        var resolvedOwner = DialogOwner.Resolve(owner);
        if (resolvedOwner is not null)
        {
            dialog.Owner = resolvedOwner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        return dialog.ShowDialog() == true ? dialog.picked : [];
    }

    private void Reload()
    {
        grid.Children.Clear();
        visibleTiles.Clear();
        UpdateFilterTabs();

        var feed = library.Feed();
        var entries = new List<Entry>();
        foreach (var item in feed)
        {
            if (entries.Count >= 48) break;
            if (item is CaptureFeedItem cap && cap.Record.CaptureType == CaptureType.Screenshot && filter != FilterMode.Clips)
            {
                if (!File.Exists(cap.Record.FilePath)) continue;
                var path = cap.Record.FilePath;
                var key = $"cap:{cap.Id:N}";
                var thumb = GetOrLoadThumb(key, path);
                if (thumb is null) continue;
                var meta = cap.Record.Width is > 0 && cap.Record.Height is > 0 ? $"{cap.Record.Width}×{cap.Record.Height}" : "";
                entries.Add(new Entry(key, Path.GetFileName(path), thumb, () => TryLoadFull(path), true, meta));
            }
            else if (item is ClipFeedItem clip && clip.Record.Kind == ClipKind.Image && filter != FilterMode.Captures)
            {
                var path = library.Payloads.ImagePath(clip.Id);
                if (!File.Exists(path))
                {
                    var first = clip.Record.FilePaths?.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (first is null || !File.Exists(first)) continue;
                    path = first;
                }
                var key = $"clip:{clip.Id:N}";
                var thumb = GetOrLoadThumb(key, path);
                if (thumb is null) continue;
                var meta = clip.Record.ImageWidth is > 0 && clip.Record.ImageHeight is > 0 ? $"{clip.Record.ImageWidth}×{clip.Record.ImageHeight}" : "";
                entries.Add(new Entry(key, clip.Record.Title, thumb, () => TryLoadFull(path), false, meta));
            }
        }

        if (entries.Count == 0)
        {
            grid.Children.Add(new TextBlock
            {
                Text = L10n.T("composer.pickerEmpty"),
                Foreground = Palette.Brush("Rs.TextMuted"),
                Margin = new Thickness(8, 24, 8, 24),
            });
            SyncConfirm();
            return;
        }

        foreach (var entry in entries)
        {
            var tile = BuildTile(entry);
            visibleTiles[entry.Key] = tile;
            ApplyTileSelection(tile, entry.Key);
            grid.Children.Add(tile.Card);
        }
        SyncConfirm();
    }

    private void UpdateFilterTabs()
    {
        var accentStyle = (Style)Application.Current.Resources["Rs.AccentButton"];
        foreach (var (mode, btn) in filterButtons)
            btn.Style = mode == filter ? accentStyle : null;
    }

    private BitmapSource? GetOrLoadThumb(string key, string path)
    {
        if (thumbCache.TryGetValue(key, out var cached)) return cached;
        var loaded = TryLoadThumb(path);
        if (loaded is not null) thumbCache[key] = loaded;
        return loaded;
    }

    private TileVisual BuildTile(Entry entry)
    {
        var imgBox = new Grid { Width = 128, Height = 86, ClipToBounds = true };
        imgBox.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = Palette.Brush("Rs.ChipBg") });
        imgBox.Children.Add(new Image
        {
            Source = entry.Thumbnail,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(4),
        });

        var badgeText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var badge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = Palette.Brush("Rs.Accent"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(5),
            Visibility = Visibility.Collapsed,
            Child = badgeText,
        };
        imgBox.Children.Add(badge);

        var stack = new StackPanel();
        stack.Children.Add(imgBox);
        stack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(entry.Meta) ? entry.Name : entry.Meta,
            FontSize = 10.5,
            Foreground = Palette.Brush("Rs.TextMuted"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Width = 128,
            Margin = new Thickness(2, 4, 2, 0),
        });

        var card = new Border
        {
            Padding = new Thickness(5),
            Margin = new Thickness(0, 0, 10, 10),
            CornerRadius = new CornerRadius(10),
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = stack,
        };
        card.MouseLeftButtonUp += (_, _) => HandleTileClick(entry);
        return new TileVisual(card, badge, badgeText);
    }

    private void ApplyTileSelection(TileVisual tile, string key)
    {
        var idx = selectedOrder.IndexOf(key);
        var selected = idx >= 0;
        tile.Card.BorderBrush = selected ? Palette.Brush("Rs.Accent") : Palette.Brush("Rs.Stroke");
        tile.Card.BorderThickness = new Thickness(selected ? 2 : 1);
        tile.Card.Padding = new Thickness(selected ? 4 : 5);
        tile.Badge.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        tile.BadgeText.Text = selected ? $"{idx + 1}" : "";
    }

    private void UpdateSelectionVisuals()
    {
        foreach (var (key, tile) in visibleTiles)
            ApplyTileSelection(tile, key);
        SyncConfirm();
    }

    private void HandleTileClick(Entry entry)
    {
        if (!allowsMultiple)
        {
            if (entry.LoadFull() is { } full)
            {
                picked = [(entry.Name, full)];
                DialogResult = true;
                Close();
            }
            return;
        }
        if (selectedEntries.Remove(entry.Key))
        {
            selectedOrder.Remove(entry.Key);
        }
        else if (selectedOrder.Count < maxSelection)
        {
            selectedOrder.Add(entry.Key);
            selectedEntries[entry.Key] = entry;
        }
        UpdateSelectionVisuals();
    }

    private void SyncConfirm()
    {
        confirmButton.Content = string.Format(L10n.T("composer.pickerConfirm"), selectedOrder.Count);
        confirmButton.IsEnabled = selectedOrder.Count > 0;
    }

    private void CommitSelection()
    {
        var result = new List<(string Name, BitmapSource Image)>();
        foreach (var key in selectedOrder)
        {
            if (selectedEntries.TryGetValue(key, out var entry) && entry.LoadFull() is { } full)
                result.Add((entry.Name, full));
        }
        picked = result;
        DialogResult = result.Count > 0;
        Close();
    }

    private static BitmapSource? TryLoadThumb(string path)
    {
        try { return ImageCodec.LoadThumbnail(path, 260); }
        catch { return null; }
    }

    private static BitmapSource? TryLoadFull(string path)
    {
        try { return ImageCodec.Load(path); }
        catch { return null; }
    }
}
