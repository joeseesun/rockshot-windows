/**
 * [INPUT]: 依赖 Rockshot.Core.Pin（PinShelfLayout、PinShelfSelection）、Capture/ImageCodec、Theme/Palette、Infrastructure/L10n 与 Native
 * [OUTPUT]: PinShelfManager（单例，管理右侧统一堆叠暂存架：Tuck、Restore、Remove、批量拖出、一键打开拼图与标注）与 PinShelfWindow
 * [POS]: 对应 macOS QuickAccessPinShelfController + QuickAccessPinShelfView。多张钉图收进屏幕右侧同一叠卡暂存架，
 *        点击或悬停展开画廊抽屉，支持 1/2/3 顺序勾选、原生多文件拖出到外部应用、一键送入拼图对比或标注。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Pin;

namespace Rockshot.App.Pin;

internal sealed record PinShelfEntry(
    Guid Id,
    BitmapSource DisplayImage,
    BitmapSource CleanImage,
    bool IsBeautified,
    Action Restore,
    Action ClosePin);

internal sealed class PinShelfManager
{
    public static PinShelfManager Shared { get; } = new();

    private readonly List<PinShelfEntry> entries = [];
    private readonly PinShelfSelection<Guid> selection = new();
    private PinShelfWindow? window;
    private PinRect screenBounds;
    private PinRect workArea;
    private double? anchorY;
    private double dpiScale = 1.0;

    private static string TempDir => Path.Combine(Path.GetTempPath(), "RockshotPinShelf");

    public int Count => entries.Count;
    public bool IsExpanded => window?.IsExpanded ?? false;

    public Action<IReadOnlyList<(string Name, BitmapSource Image)>>? OpenInBento { get; set; }
    public Action<BitmapSource>? OpenInEditor { get; set; }

    public void Tuck(PinShelfEntry entry, PinRect screen, PinRect visible, double? preferredAnchorY, double monitorDpiScale = 1.0)
    {
        anchorY = PinShelfLayout.ClampAnchorY(anchorY, preferredAnchorY, workArea, visible);
        screenBounds = screen;
        workArea = visible;
        dpiScale = monitorDpiScale > 0 && double.IsFinite(monitorDpiScale) ? monitorDpiScale : 1.0;

        var idx = entries.FindIndex(e => e.Id == entry.Id);
        if (idx >= 0) entries[idx] = entry;
        else entries.Insert(0, entry);

        EnsureWindow();
        window!.Refresh(entries, selection, screenBounds, workArea, anchorY, dpiScale);
    }

    public void Restore(Guid id)
    {
        var idx = entries.FindIndex(e => e.Id == id);
        if (idx < 0) return;
        var entry = entries[idx];
        entries.RemoveAt(idx);
        selection.Remove(id);
        SyncOrClose();
        entry.Restore();
    }

    public void RestoreAll()
    {
        var list = entries.ToList();
        entries.Clear();
        selection.Clear();
        CloseWindow();
        foreach (var e in list) e.Restore();
    }

    public void CloseEntry(Guid id)
    {
        var idx = entries.FindIndex(e => e.Id == id);
        if (idx < 0) return;
        var entry = entries[idx];
        entries.RemoveAt(idx);
        selection.Remove(id);
        SyncOrClose();
        entry.ClosePin();
    }

    public void ToggleSelect(Guid id)
    {
        selection.Toggle(id);
        window?.Refresh(entries, selection, screenBounds, workArea, anchorY, dpiScale);
    }

    public void ToggleSelectAll()
    {
        selection.ToggleSelectAll(entries.Select(e => e.Id).ToList());
        window?.Refresh(entries, selection, screenBounds, workArea, anchorY, dpiScale);
    }

    public IReadOnlyList<PinShelfEntry> ResolveActionTargets()
    {
        var ids = selection.ActionTargets(entries.Select(e => e.Id).ToList());
        var map = entries.ToDictionary(e => e.Id);
        return ids.Where(map.ContainsKey).Select(id => map[id]).ToList();
    }

    public IReadOnlyList<PinShelfEntry> ResolveDragTargets(Guid startedFrom)
    {
        var ids = selection.DragTargets(startedFrom, entries.Select(e => e.Id).ToList());
        var map = entries.ToDictionary(e => e.Id);
        return ids.Where(map.ContainsKey).Select(id => map[id]).ToList();
    }

    public string[] WriteTempFiles(IReadOnlyList<PinShelfEntry> targets, bool useClean)
    {
        var dir = TempDir;
        Directory.CreateDirectory(dir);
        PinShelfTempCleanup.Prune(dir, DateTime.UtcNow, PinShelfTempCleanup.StaleAge);
        var files = new List<string>();
        for (var i = 0; i < targets.Count; i++)
        {
            var img = useClean ? targets[i].CleanImage : targets[i].DisplayImage;
            var path = Path.Combine(dir, $"pin-{DateTime.Now:HHmmss}-{i + 1}-{Guid.NewGuid():N}.png");
            try
            {
                File.WriteAllBytes(path, ImageCodec.Encode(img, Rockshot.Core.Config.ImageFormat.Png));
                files.Add(path);
            }
            catch (Exception ex)
            {
                Log.Warn($"PinShelf temp export failed: {ex.Message}");
            }
        }
        return [.. files];
    }

    public void Shutdown()
    {
        entries.Clear();
        selection.Clear();
        CloseWindow();
    }

    public void OpenTargetsInBento()
    {
        var targets = ResolveActionTargets();
        if (targets.Count < 2) return;
        var list = targets.Take(5).Select((e, i) => ($"pin-{i + 1}.png", e.CleanImage)).ToList();
        OpenInBento?.Invoke(list);
    }

    public void OpenTargetsInEditor()
    {
        var targets = ResolveActionTargets();
        if (targets.Count == 0) return;
        if (targets.Count == 1) OpenInEditor?.Invoke(targets[0].DisplayImage);
        else OpenTargetsInBento();
    }

    private void EnsureWindow()
    {
        if (window is not null) return;
        var w = new PinShelfWindow(this);
        w.Closed += (_, _) =>
        {
            if (ReferenceEquals(window, w)) window = null;
        };
        window = w;
        w.Show();
    }

    private void SyncOrClose()
    {
        if (entries.Count == 0) CloseWindow();
        else window?.Refresh(entries, selection, screenBounds, workArea, anchorY, dpiScale);
    }

    private void CloseWindow()
    {
        var w = window;
        window = null;
        anchorY = null;
        w?.Close();
        PinShelfTempCleanup.Prune(TempDir, DateTime.UtcNow, TimeSpan.Zero);
    }
}

internal sealed class PinShelfWindow : Window
{
    private readonly PinShelfManager manager;
    private readonly Border collapsedTab;
    private readonly Border expandedDrawer;
    private readonly StackPanel collapsedStack = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock collapsedCount = new() { FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock headerTitle = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel cardList = new();
    private readonly Button dragOutBtn;
    private readonly Button bentoBtn;
    private readonly Button editBtn;
    private PinRect screen;
    private PinRect visible;
    private double? anchorY;
    private double targetDpiScale = 1.0;
    private bool isDragging;
    private Point? dragOutOrigin;

    public bool IsExpanded { get; private set; }

    public PinShelfWindow(PinShelfManager manager)
    {
        this.manager = manager;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "Rockshot Pin Shelf";

        collapsedTab = new Border
        {
            CornerRadius = new CornerRadius(14, 0, 0, 14),
            Background = Palette.Brush("Rs.WindowBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1, 1, 0, 1),
            Padding = new Thickness(7, 8, 5, 8),
            Cursor = Cursors.Hand,
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.28, Direction = 225 },
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { collapsedStack, collapsedCount },
            },
        };
        collapsedTab.MouseLeftButtonUp += (_, _) => SetExpanded(true);
        collapsedTab.MouseEnter += (_, _) => SetExpanded(true);

        var header = new DockPanel { Height = 40, Margin = new Thickness(10, 0, 8, 0) };
        var selectAllBtn = IconBtn("☑", L10n.T("pin.shelf.selectAll"), () => manager.ToggleSelectAll());
        var restoreAllBtn = IconBtn("⤢", L10n.T("pin.shelf.restoreAll"), () => manager.RestoreAll());
        var headerActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headerActions.Children.Add(selectAllBtn);
        headerActions.Children.Add(restoreAllBtn);
        DockPanel.SetDock(headerActions, Dock.Right);
        header.Children.Add(headerActions);
        header.Children.Add(headerTitle);

        dragOutBtn = new Button { Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
        dragOutBtn.PreviewMouseLeftButtonDown += (_, e) => dragOutOrigin = e.GetPosition(dragOutBtn);
        dragOutBtn.PreviewMouseLeftButtonUp += (_, _) => dragOutOrigin = null;
        dragOutBtn.MouseLeave += (_, _) =>
        {
            if (!isDragging && Mouse.LeftButton != MouseButtonState.Pressed) dragOutOrigin = null;
        };
        dragOutBtn.PreviewMouseMove += (_, e) =>
        {
            if (dragOutOrigin is not { } origin || e.LeftButton != MouseButtonState.Pressed) return;
            var cur = e.GetPosition(dragOutBtn);
            if (Math.Abs(cur.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(cur.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragOutOrigin = null;
            StartDrag(manager.ResolveActionTargets());
        };
        bentoBtn = new Button { Content = L10n.T("pin.shelf.bento"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
        bentoBtn.Click += (_, _) => manager.OpenTargetsInBento();
        editBtn = new Button
        {
            Content = L10n.T("pin.shelf.edit"),
            Padding = new Thickness(12, 4, 12, 4),
            Style = (Style)Application.Current.Resources["Rs.AccentButton"],
        };
        editBtn.Click += (_, _) => manager.OpenTargetsInEditor();

        var footer = new DockPanel { Height = 44, Margin = new Thickness(10, 0, 10, 0), LastChildFill = false };
        DockPanel.SetDock(dragOutBtn, Dock.Left);
        footer.Children.Add(dragOutBtn);
        var rightFooter = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        rightFooter.Children.Add(bentoBtn);
        rightFooter.Children.Add(editBtn);
        DockPanel.SetDock(rightFooter, Dock.Right);
        footer.Children.Add(rightFooter);

        var drawerGrid = new Grid();
        drawerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerGrid.RowDefinitions.Add(new RowDefinition());
        drawerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerGrid.Children.Add(header);
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(8, 6, 8, 6),
            Content = cardList,
        };
        Grid.SetRow(scroller, 1);
        drawerGrid.Children.Add(scroller);
        var footerBorder = new Border { BorderBrush = Palette.Brush("Rs.Stroke"), BorderThickness = new Thickness(0, 1, 0, 0), Child = footer };
        Grid.SetRow(footerBorder, 2);
        drawerGrid.Children.Add(footerBorder);

        expandedDrawer = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = Palette.Brush("Rs.WindowBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.30, Direction = 225 },
            Child = drawerGrid,
            Visibility = Visibility.Collapsed,
        };
        expandedDrawer.MouseLeave += (_, _) =>
        {
            if (!isDragging) SetExpanded(false);
        };

        var root = new Grid();
        root.Children.Add(collapsedTab);
        root.Children.Add(expandedDrawer);
        Content = root;

        SourceInitialized += (_, _) => Native.SetToolWindow(new WindowInteropHelper(this).Handle, noActivate: true);
    }

    public void Refresh(
        IReadOnlyList<PinShelfEntry> entries,
        PinShelfSelection<Guid> selection,
        PinRect screenBounds,
        PinRect workArea,
        double? preferredAnchorY,
        double monitorDpiScale = 1.0)
    {
        screen = screenBounds;
        visible = workArea;
        anchorY = preferredAnchorY;
        targetDpiScale = monitorDpiScale > 0 && double.IsFinite(monitorDpiScale) ? monitorDpiScale : 1.0;

        collapsedStack.Children.Clear();
        foreach (var item in entries.Take(3))
        {
            collapsedStack.Children.Add(new Border
            {
                Width = 34,
                Height = 22,
                Margin = new Thickness(0, 0, 0, 3),
                CornerRadius = new CornerRadius(4),
                ClipToBounds = true,
                BorderBrush = Palette.Brush("Rs.Stroke"),
                BorderThickness = new Thickness(1),
                Child = new Image { Source = item.DisplayImage, Stretch = Stretch.UniformToFill },
            });
        }
        collapsedCount.Text = entries.Count.ToString();
        collapsedCount.Foreground = Palette.Brush("Rs.Text");

        headerTitle.Text = selection.Count == 0
            ? string.Format(L10n.T("pin.shelf.title"), entries.Count)
            : string.Format(L10n.T("pin.shelf.selected"), selection.Count, entries.Count);
        headerTitle.Foreground = Palette.Brush("Rs.Text");

        var targets = manager.ResolveActionTargets();
        dragOutBtn.Content = string.Format(L10n.T("pin.shelf.dragOut"), targets.Count);
        bentoBtn.Visibility = targets.Count is >= 2 and <= 5 ? Visibility.Visible : Visibility.Collapsed;

        cardList.Children.Clear();
        foreach (var entry in entries)
            cardList.Children.Add(BuildCard(entry, selection.SelectionNumber(entry.Id)));

        ApplyFrame(entries.Count);
    }

    private void SetExpanded(bool expand)
    {
        if (IsExpanded == expand) return;
        IsExpanded = expand;
        collapsedTab.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
        expandedDrawer.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        ApplyFrame(manager.Count);
    }

    private void ApplyFrame(int count)
    {
        var rect = PinShelfLayout.PanelFrame(Math.Max(count, 1), IsExpanded, anchorY, screen, visible);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && targetDpiScale > 0)
        {
            Native.SetWindowPos(handle, IntPtr.Zero,
                (int)Math.Round(rect.X * targetDpiScale),
                (int)Math.Round(rect.Y * targetDpiScale),
                Math.Max(1, (int)Math.Round(rect.Width * targetDpiScale)),
                Math.Max(1, (int)Math.Round(rect.Height * targetDpiScale)),
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        Left = rect.X;
        Top = rect.Y;
        Width = rect.Width;
        Height = rect.Height;
    }

    private UIElement BuildCard(PinShelfEntry entry, int? orderNum)
    {
        var selected = orderNum is not null;
        var grid = new Grid { Height = 96, ClipToBounds = true };
        grid.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = Palette.Brush("Rs.ChipBg") });
        grid.Children.Add(new Image { Source = entry.DisplayImage, Stretch = Stretch.Uniform, Margin = new Thickness(6) });

        if (orderNum is { } num)
        {
            grid.Children.Add(new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = Palette.Brush("Rs.Accent"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(5),
                Child = new TextBlock
                {
                    Text = num.ToString(),
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4),
        };
        actions.Children.Add(IconBtn("↖", L10n.T("pin.edgeTip"), () => manager.Restore(entry.Id)));
        actions.Children.Add(IconBtn("×", L10n.T("pin.close"), () => manager.CloseEntry(entry.Id)));
        grid.Children.Add(actions);

        var card = new Border
        {
            Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(10),
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = selected ? Palette.Brush("Rs.Accent") : Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(selected ? 2 : 1),
            Cursor = Cursors.Hand,
            Child = grid,
        };
        Point? downPos = null;
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2) { manager.Restore(entry.Id); return; }
            downPos = e.GetPosition(card);
        };
        card.MouseMove += (_, e) =>
        {
            if (downPos is not { } p || e.LeftButton != MouseButtonState.Pressed) return;
            var cur = e.GetPosition(card);
            if (Math.Abs(cur.X - p.X) + Math.Abs(cur.Y - p.Y) >= 6)
            {
                downPos = null;
                StartDrag(manager.ResolveDragTargets(entry.Id));
            }
        };
        card.MouseLeftButtonUp += (_, _) =>
        {
            if (downPos is not null) { downPos = null; manager.ToggleSelect(entry.Id); }
        };
        return card;
    }

    private void StartDrag(IReadOnlyList<PinShelfEntry> targets)
    {
        if (isDragging) return;
        var files = manager.WriteTempFiles(targets, useClean: false);
        if (files.Length == 0) return;
        var list = new StringCollection();
        list.AddRange(files);
        var data = new DataObject();
        data.SetFileDropList(list);
        isDragging = true;
        try
        {
            DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
        }
        finally
        {
            isDragging = false;
            if (!expandedDrawer.IsMouseOver) SetExpanded(false);
        }
    }

    private static Button IconBtn(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Content = glyph,
            ToolTip = tip,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            Margin = new Thickness(2, 0, 0, 0),
            FontSize = 11,
        };
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }
}
