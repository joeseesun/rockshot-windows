/**
 * [INPUT]: 依赖 Composer/ComposerRenderer、Rockshot.Core.Composer、Annotate/AnnotateWindow（在编辑器中打开）、Annotate/BackgroundStyle、
 *          Capture/ImageCodec、Clipboard/ClipboardWriter、Theme/Palette、Infrastructure/L10n
 * [OUTPUT]: ComposerMode、ComposerWindow（Open：拼接、前后对比与 Bento、长图切片三种模式；复制、保存、在编辑器中打开、导出全部页）
 * [POS]: 拼图工作室窗口，对应 macOS 的 Composer。左栏选模式、管理图片、调选项，右侧实时预览。
 *        只编排：几何在 Core，像素在 ComposerRenderer。入口：托盘、rockshot://open/combine|bento|slicer、命令行 open combine --file。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Rockshot.App.Annotate;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Composer;
using Rockshot.Core.Storage;

namespace Rockshot.App.Composer;

internal enum ComposerMode { Stitch, Bento, Slicer }

internal sealed class ComposerWindow : Window
{
    private sealed record Item(string Name, BitmapSource Image);

    private readonly List<Item> items = [];
    private readonly ListBox list = new() { Height = 200, Margin = new Thickness(0, 6, 0, 6) };
    private readonly StackPanel options = new();
    private readonly ContentControl preview = new();
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Dictionary<ComposerMode, ToggleButton> modeButtons = [];
    private readonly Button openInEditor;
    private readonly Button saveAll;
    private ComposerMode mode;

    // 各模式的选项，切换模式时保留
    private StitchDirection stitchDirection = StitchDirection.Smart;
    private double stitchGap = 16;
    private BentoKind? bentoKind;
    private double? bentoAspect;
    private bool badges = true;
    private int gradient = 1;
    private SliceAspect sliceAspect = SliceAspect.Portrait3x4;
    private bool sliceFrame = true;

    /// <summary>剪贴板资料库引用（由 AppController 注入，供剪贴板选图弹窗使用）。</summary>
    public static ClipLibrary? Library { get; set; }

    /// <summary>当前预览对应的出图（拼接、Bento）；切片模式为 null。</summary>
    internal BitmapSource? Output { get; private set; }
    /// <summary>切片模式下的全部页。</summary>
    internal IReadOnlyList<BitmapSource> Pages { get; private set; } = [];

    private ComposerWindow(ComposerMode initial)
    {
        mode = initial;
        Title = L10n.T("composer.title");
        Width = 1180;
        Height = 760;
        MinWidth = 860;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Brush("Rs.WindowBg");
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Rockshot-256.png"));
        AllowDrop = true;
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
            else if (e.Data.GetData(DataFormats.Bitmap) is BitmapSource bmp)
            {
                items.Add(new Item(L10n.T("composer.pasted"), ImageCodec.Normalize(bmp)));
                RefreshList();
                Rebuild();
            }
        };

        openInEditor = Action("composer.openInEditor", () => { if (Output is { } o) AnnotateWindow.Open(o, null); });
        saveAll = Action("composer.saveAll", SavePages);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var side = new ScrollViewer { Content = BuildSidebar(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Palette.Brush("Rs.SidebarBg") };
        Grid.SetRowSpan(side, 2);
        root.Children.Add(side);

        var stage = new Border { Background = Palette.Brush("Rs.Checker"), Child = new ScrollViewer { Content = preview, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        Grid.SetColumn(stage, 1);
        root.Children.Add(stage);

        var bar = new DockPanel { Margin = new Thickness(12, 8, 12, 8), LastChildFill = false };
        status.Foreground = Palette.Brush("Rs.TextMuted");
        bar.Children.Add(status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(openInEditor);
        actions.Children.Add(saveAll);
        actions.Children.Add(Action("composer.copy", Copy));
        var save = Action("composer.save", SaveOutput);
        save.Style = (Style)Application.Current.Resources["Rs.AccentButton"];
        actions.Children.Add(save);
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);
        var bottom = new Border { BorderBrush = Palette.Brush("Rs.Stroke"), BorderThickness = new Thickness(0, 1, 0, 0), Child = bar };
        Grid.SetColumn(bottom, 1);
        Grid.SetRow(bottom, 1);
        root.Children.Add(bottom);
        Content = root;
        PreviewKeyDown += OnKey;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None && e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (mods == ModifierKeys.None && e.Key == Key.Delete)
        {
            if (list.SelectedIndex is var i and >= 0 && i < items.Count)
            {
                items.RemoveAt(i);
                RefreshList();
                Rebuild();
                e.Handled = true;
            }
            return;
        }
        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.C:
                    Copy();
                    e.Handled = true;
                    break;
                case Key.S:
                    SaveOutput();
                    e.Handled = true;
                    break;
                case Key.V:
                    AddFromClipboard();
                    e.Handled = true;
                    break;
            }
        }
    }

    public static ComposerWindow Open(ComposerMode mode, IEnumerable<string> files)
    {
        var w = new ComposerWindow(mode);
        w.AddFiles(files);
        w.SetMode(mode);
        w.Show();
        w.Activate();
        return w;
    }

    /// <summary>自检用：直接放入位图。</summary>
    internal void AddImages(IEnumerable<(string Name, BitmapSource Image)> images)
    {
        foreach (var (name, image) in images) items.Add(new Item(name, image));
        RefreshList();
        Rebuild();
    }

    internal void SetMode(ComposerMode value)
    {
        mode = value;
        foreach (var (m, b) in modeButtons) b.IsChecked = m == mode;
        BuildOptions();
        Rebuild();
    }

    // ============================================================
    // MARK: - Sidebar
    // ============================================================

    private FrameworkElement BuildSidebar()
    {
        var p = new StackPanel { Margin = new Thickness(16) };
        var modes = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 14) };
        foreach (var (m, key) in new[] { (ComposerMode.Stitch, "composer.mode.stitch"), (ComposerMode.Bento, "composer.mode.bento"), (ComposerMode.Slicer, "composer.mode.slicer") })
        {
            var b = new ToggleButton { Content = L10n.T(key), Padding = new Thickness(6, 6, 6, 6), Margin = new Thickness(0, 0, 4, 0) };
            b.Click += (_, _) => SetMode(m);
            modeButtons[m] = b;
            modes.Children.Add(b);
        }
        p.Children.Add(modes);

        p.Children.Add(Label("composer.images"));
        list.SelectionMode = System.Windows.Controls.SelectionMode.Single;
        p.Children.Add(list);
        var row = new WrapPanel();
        row.Children.Add(Small("composer.fromClipboard", AddFromClipboardHistory));
        row.Children.Add(Small("composer.add", AddFromDialog));
        row.Children.Add(Small("composer.paste", AddFromClipboard));
        row.Children.Add(Small("composer.remove", () => { if (list.SelectedIndex is var i and >= 0) { items.RemoveAt(i); RefreshList(); Rebuild(); } }));
        row.Children.Add(Small("↑", () => Move(-1), raw: true));
        row.Children.Add(Small("↓", () => Move(1), raw: true));
        p.Children.Add(row);
        p.Children.Add(new TextBlock { Text = L10n.T("composer.dropHint"), Foreground = Palette.Brush("Rs.TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14) });

        p.Children.Add(options);
        return p;
    }

    private void BuildOptions()
    {
        options.Children.Clear();
        switch (mode)
        {
            case ComposerMode.Stitch:
                options.Children.Add(Choice("composer.direction",
                    [(StitchDirection.Smart, "composer.dir.smart"), (StitchDirection.Horizontal, "composer.dir.horizontal"), (StitchDirection.Vertical, "composer.dir.vertical")],
                    stitchDirection, v => stitchDirection = v));
                options.Children.Add(Choice("composer.gap", [(0.0, "0"), (16.0, "16"), (32.0, "32"), (64.0, "64")], stitchGap, v => stitchGap = v, raw: true));
                break;
            case ComposerMode.Bento:
                var kinds = BentoLayout.KindsFor(items.Count).ToList();
                if (kinds.Count == 0)
                {
                    options.Children.Add(Hint("composer.bento.count"));
                    break;
                }
                if (bentoKind is not { } k || !kinds.Contains(k)) bentoKind = BentoLayout.Recommended(items.Count);
                options.Children.Add(Choice("composer.layout", kinds.Select(x => (x, $"composer.bento.{x}")).ToArray(), bentoKind!.Value, v => bentoKind = v));
                options.Children.Add(Choice<double?>("composer.aspect",
                    [(null, "composer.aspect.auto"), (16.0 / 10, "16:10"), (16.0 / 9, "16:9"), (1.0, "1:1"), (3.0 / 4, "3:4")], bentoAspect, v => bentoAspect = v, rawFrom: 1));
                options.Children.Add(Check("composer.badges", badges, v => badges = v));
                options.Children.Add(Gradients());
                break;
            case ComposerMode.Slicer:
                options.Children.Add(Choice("composer.aspect",
                    Enum.GetValues<SliceAspect>().Select(a => (a, a.Label())).ToArray(), sliceAspect, v => sliceAspect = v, raw: true));
                options.Children.Add(Check("composer.frame", sliceFrame, v => sliceFrame = v));
                options.Children.Add(Gradients());
                options.Children.Add(Hint("composer.slicer.hint"));
                break;
        }
        openInEditor.Visibility = mode == ComposerMode.Slicer ? Visibility.Collapsed : Visibility.Visible;
        saveAll.Visibility = mode == ComposerMode.Slicer ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement Gradients()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
        for (var i = 0; i < BackgroundStyle.Presets.Length; i++)
        {
            var (from, to) = BackgroundStyle.Presets[i];
            var index = i;
            var b = new Button
            {
                Width = 26, Height = 26, Margin = new Thickness(0, 0, 6, 0),
                Style = (Style)Application.Current.Resources["Rs.GradientButton"],
                Background = new LinearGradientBrush(from, to, 45),
                BorderThickness = new Thickness(index == gradient ? 2 : 0),
            };
            b.Click += (_, _) => { gradient = index; BuildOptions(); Rebuild(); };
            row.Children.Add(b);
        }
        return row;
    }

    // ============================================================
    // MARK: - Images
    // ============================================================

    private void AddFiles(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            try { items.Add(new Item(System.IO.Path.GetFileName(f), ImageCodec.Load(f))); }
            catch (Exception e) when (e is IOException or NotSupportedException or InvalidDataException or System.Runtime.InteropServices.COMException)
            {
                Log.Warn($"Composer skipped {f}: {e.Message}");
            }
        }
        RefreshList();
        Rebuild();
    }

    private void AddFromDialog()
    {
        var initialDir = AppPaths.ResolveInitialDirectory(AnnotateWindow.DefaultDirectory?.Invoke());
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif" };
        if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
        try
        {
            if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames);
        }
        catch (Exception ex)
        {
            Log.Warn($"Composer OpenFileDialog failed: {ex.Message}");
        }
    }

    private void AddFromClipboard()
    {
        var image = ClipboardReader.Retry(() => System.Windows.Clipboard.ContainsImage() ? System.Windows.Clipboard.GetImage() : null);
        if (image is not null)
        {
            AddImages([(L10n.T("composer.pasted"), ImageCodec.Normalize(image))]);
            return;
        }
        var files = ClipboardReader.Retry(() => System.Windows.Clipboard.ContainsFileDropList() ? System.Windows.Clipboard.GetFileDropList() : null);
        if (files is not null) AddFiles(files.Cast<string>());
    }

    private void Move(int delta)
    {
        var i = list.SelectedIndex;
        var j = i + delta;
        if (i < 0 || j < 0 || j >= items.Count) return;
        (items[i], items[j]) = (items[j], items[i]);
        RefreshList();
        list.SelectedIndex = j;
        Rebuild();
    }

    private void RefreshList()
    {
        list.Items.Clear();
        foreach (var item in items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Image { Source = item.Image, Width = 44, Height = 30, Stretch = Stretch.Uniform, Margin = new Thickness(0, 2, 8, 2) });
            row.Children.Add(new TextBlock
            {
                Text = $"{item.Name}  ·  {item.Image.PixelWidth}×{item.Image.PixelHeight}",
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 210,
            });
            list.Items.Add(row);
        }
        if (mode == ComposerMode.Bento) BuildOptions();
    }

    // ============================================================
    // MARK: - Render
    // ============================================================

    private void Rebuild()
    {
        Output = null;
        Pages = [];
        preview.Content = null;
        var images = items.Select(i => i.Image).ToList();
        try
        {
            switch (mode)
            {
                case ComposerMode.Stitch when images.Count >= 1:
                    Output = ComposerRenderer.Stitch(images, stitchDirection, stitchGap, null);
                    break;
                case ComposerMode.Bento when bentoKind is { } kind && BentoLayout.Supports(kind, images.Count):
                    var style = new BentoStyle(Aspect: bentoAspect, ShowsBadges: badges,
                        BeforeLabel: L10n.T("composer.before"), AfterLabel: L10n.T("composer.after"));
                    Output = ComposerRenderer.Bento(images, kind, style, gradient);
                    break;
                case ComposerMode.Slicer when images.Count >= 1:
                    var source = images[0];
                    var (luma, width) = ComposerRenderer.LumaRows(source);
                    var frame = sliceFrame ? new ComposerRenderer.SliceFrame(gradient) : null;
                    var plan = SmartSlicer.Plan(SmartSlicer.RowEnergy(luma, width, source.PixelHeight), source.PixelWidth, sliceAspect, frame?.PaddingFraction ?? 0);
                    Pages = ComposerRenderer.Slice(source, plan, sliceAspect, frame);
                    break;
            }
        }
        catch (Exception e)
        {
            Log.Error("Composer render failed", e);
        }
        ShowPreview();
    }

    private void ShowPreview()
    {
        if (Output is { } o)
        {
            preview.Content = new Image { Source = o, Stretch = Stretch.Uniform, MaxWidth = 820, MaxHeight = 620, Margin = new Thickness(24) };
            status.Text = $"{o.PixelWidth} × {o.PixelHeight}";
            return;
        }
        if (Pages.Count > 0)
        {
            var wrap = new WrapPanel { Margin = new Thickness(16) };
            foreach (var page in Pages)
                wrap.Children.Add(new Border
                {
                    Margin = new Thickness(8), Background = Brushes.White, BorderBrush = Palette.Brush("Rs.Stroke"), BorderThickness = new Thickness(1),
                    Child = new Image { Source = page, Height = 300, Stretch = Stretch.Uniform },
                });
            preview.Content = wrap;
            status.Text = string.Format(L10n.T("composer.pages"), Pages.Count);
            return;
        }
        preview.Content = new TextBlock
        {
            Text = L10n.T(mode == ComposerMode.Bento && items.Count > 0 ? "composer.bento.count" : "composer.empty"),
            Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(40), FontSize = 15, TextWrapping = TextWrapping.Wrap,
        };
        status.Text = "";
    }

    // ============================================================
    // MARK: - Output
    // ============================================================

    private void Copy()
    {
        var image = Output ?? Pages.FirstOrDefault();
        if (image is null) return;
        ClipboardWriter.WriteImage(image, null, ingest: true);
        status.Text = L10n.T("composer.copied");
    }

    private void SaveOutput()
    {
        if (mode == ComposerMode.Slicer) { SavePages(); return; }
        if (Output is not { } image) return;
        var initialDir = AppPaths.ResolveInitialDirectory(AnnotateWindow.DefaultDirectory?.Invoke());
        var dialog = new SaveFileDialog
        {
            Filter = "PNG|*.png|JPEG|*.jpg;*.jpeg|WebP|*.webp",
            FileName = $"Rockshot_{mode}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
        };
        if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
        try
        {
            if (dialog.ShowDialog(this) != true) return;
            File.WriteAllBytes(dialog.FileName, ImageCodec.Encode(image, ImageCodec.FormatFor(dialog.FileName)));
            status.Text = string.Format(L10n.T("composer.saved"), System.IO.Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            Log.Warn($"Composer save failed: {ex.Message}");
        }
    }

    private void SavePages()
    {
        if (Pages.Count == 0) return;
        var folder = Settings.SettingsControls.ShowFolderPicker(this, L10n.T("composer.saveAll"), AnnotateWindow.DefaultDirectory?.Invoke());
        if (folder is null) return;
        var stem = System.IO.Path.GetFileNameWithoutExtension(items.FirstOrDefault()?.Name ?? "Rockshot");
        try
        {
            for (var i = 0; i < Pages.Count; i++)
                File.WriteAllBytes(System.IO.Path.Combine(folder, $"{stem}_{i + 1:00}.png"), ImageCodec.Encode(Pages[i], ImageCodec.FormatFor(".png")));
            status.Text = string.Format(L10n.T("composer.pagesSaved"), Pages.Count);
        }
        catch (Exception ex)
        {
            Log.Warn($"Composer save pages failed: {ex.Message}");
        }
    }

    // ============================================================
    // MARK: - Controls
    // ============================================================

    private static TextBlock Label(string key) => new() { Text = L10n.T(key), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
    private static TextBlock Hint(string key) => new() { Text = L10n.T(key), Foreground = Palette.Brush("Rs.TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) };

    private static Button Action(string key, System.Action onClick)
    {
        var b = new Button { Content = L10n.T(key), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(14, 5, 14, 5) };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Button Small(string key, System.Action onClick, bool raw = false)
    {
        var b = new Button { Content = raw ? key : L10n.T(key), Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 3, 10, 3) };
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>标题 + 下拉框。rawFrom 之后的选项文字原样显示（比例数字），之前的按文案 key 翻译。</summary>
    private FrameworkElement Choice<T>(string titleKey, (T Value, string Text)[] choices, T current, Action<T> set, bool raw = false, int rawFrom = int.MaxValue)
    {
        var box = new ComboBox { Margin = new Thickness(0, 4, 0, 10) };
        for (var i = 0; i < choices.Length; i++)
            box.Items.Add(raw || i >= rawFrom ? choices[i].Text : L10n.T(choices[i].Text));
        box.SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => EqualityComparer<T>.Default.Equals(c.Value, current)));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            set(choices[box.SelectedIndex].Value);
            Rebuild();
        };
        var p = new StackPanel();
        p.Children.Add(Label(titleKey));
        p.Children.Add(box);
        return p;
    }

    private CheckBox Check(string key, bool value, Action<bool> set)
    {
        var c = new CheckBox { Content = L10n.T(key), IsChecked = value, Margin = new Thickness(0, 4, 0, 8) };
        c.Click += (_, _) => { set(c.IsChecked == true); Rebuild(); };
        return c;
    }

    private void AddFromClipboardHistory()
    {
        if (Library is null) { AddFromClipboard(); return; }
        var allowsMultiple = mode != ComposerMode.Slicer;
        var remaining = mode == ComposerMode.Bento ? Math.Max(1, 5 - items.Count) : 12;
        var picked = ClipboardImagePickerDialog.Pick(this, Library, allowsMultiple, remaining);
        if (picked.Count == 0) return;
        if (mode == ComposerMode.Slicer)
        {
            items.Clear();
            items.Add(new Item(picked[0].Name, ImageCodec.Normalize(picked[0].Image)));
        }
        else
        {
            foreach (var (name, img) in picked) items.Add(new Item(name, ImageCodec.Normalize(img)));
        }
        RefreshList();
        BuildOptions();
        Rebuild();
    }
}
