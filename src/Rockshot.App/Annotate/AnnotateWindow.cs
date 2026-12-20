/**
 * [INPUT]: 依赖 Annotate/AnnotateCanvas、Annotate/AnnotateRenderer、Annotate/AnnotateTextStyleBar、Annotate/AnnotateToolOptionsBar、Annotate/AutoRedactor、Annotate/InPlaceTextService、Capture/ImageCodec、Clipboard/ClipboardWriter、Pin/PinWindow、Theme/Palette、Infrastructure/L10n、Rockshot.Core.Annotate
 * [OUTPUT]: AnnotateWindow（Open 打开图片或文件；自适应紧凑窗体尺寸与非白色纯色背景记忆；工具栏、上下文文字样式条与工具选项条、旋转翻转、原位改字、颜色、线宽、背景、缩放、复制、保存、另存为、钉图、自动打码、印章、水印、调整、Mockup）
 * [POS]: 标注编辑器窗口。工具键位与 macOS 相同（V R F O A L P H T N B S C），另有 M 放大镜、U 测量、Ctrl+Shift+E 原位改字。
 *        文字编辑支持多行 Enter 换行、Ctrl+Enter 提交、Esc 取消、无重影重复编辑与实时样式同步。
 *        保存写回原文件（编码按扩展名），没有原文件时走另存为；保存后通知 ClipLibrary 刷新缩略图与文字索引。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Microsoft.Win32;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Composer;
using Rockshot.App.Infrastructure;
using Rockshot.App.Pin;
using Rockshot.App.Theme;
using Rockshot.Core.Annotate;
using Rockshot.Core.Privacy;
using Rockshot.Core.Storage;

namespace Rockshot.App.Annotate;

internal sealed partial class AnnotateWindow : Window
{
    private static readonly (AnnotateTool Tool, Key Key, string Icon, string Label)[] Tools =
    [
        (AnnotateTool.Select, Key.V, "M6,3 L6,19 L10,15 L13,21 L15,20 L12,14 L18,14 Z", "annotate.tool.select"),
        (AnnotateTool.Arrow, Key.A, "M5,19 L18,6 M10,5 L19,5 L19,14", "annotate.tool.arrow"),
        (AnnotateTool.Rectangle, Key.R, "M4,6 L20,6 L20,18 L4,18 Z", "annotate.tool.rectangle"),
        (AnnotateTool.FilledRectangle, Key.F, "F M4,6 L20,6 L20,18 L4,18 Z", "annotate.tool.filled"),
        (AnnotateTool.Ellipse, Key.O, "M20,12 A8,6.5 0 1 1 4,12 A8,6.5 0 1 1 20,12 Z", "annotate.tool.ellipse"),
        (AnnotateTool.Line, Key.L, "M5,19 L19,5", "annotate.tool.line"),
        (AnnotateTool.Pen, Key.P, "M4,20 L8,19 L19,8 L16,5 L5,16 Z", "annotate.tool.pen"),
        (AnnotateTool.Highlighter, Key.H, "M3,21 L21,21 M7,16 L15,4 L19,7 L11,19 Z", "annotate.tool.highlighter"),
        (AnnotateTool.Text, Key.T, "M5,5 L19,5 M12,5 L12,19", "annotate.tool.text"),
        (AnnotateTool.Counter, Key.N, "M20,12 A8,8 0 1 1 4,12 A8,8 0 1 1 20,12 Z M10.5,9 L12.5,8 L12.5,16", "annotate.tool.counter"),
        (AnnotateTool.Blur, Key.B, "M4,4 L10,4 L10,10 L4,10 Z M14,4 L20,4 L20,10 L14,10 Z M4,14 L10,14 L10,20 L4,20 Z M14,14 L20,14 L20,20 L14,20 Z", "annotate.tool.blur"),
        (AnnotateTool.Spotlight, Key.S, "M20,12 A8,8 0 1 1 4,12 A8,8 0 1 1 20,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12 Z", "annotate.tool.spotlight"),
        (AnnotateTool.Magnifier, Key.M, "M15,10 A5,5 0 1 1 5,10 A5,5 0 1 1 15,10 Z M13.5,13.5 L20,20 M8,10 L12,10 M10,8 L10,12", "annotate.tool.magnifier"),
        (AnnotateTool.Measure, Key.U, "M3,12 L21,12 M3,8 L3,16 M21,8 L21,16 M8,12 L8,15 M12,12 L12,16 M16,12 L16,15", "annotate.tool.measure"),
        (AnnotateTool.Crop, Key.C, "M7,3 L7,17 L21,17 M3,7 L17,7 L17,21", "annotate.tool.crop"),
    ];

    private static readonly Color[] Swatches =
    [
        Color.FromRgb(0xEF, 0x44, 0x44), Color.FromRgb(0xF9, 0x73, 0x16), Color.FromRgb(0xEA, 0xB3, 0x08),
        Color.FromRgb(0x22, 0xC5, 0x5E), Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0xA8, 0x55, 0xF7),
        Color.FromRgb(0x11, 0x11, 0x11), Color.FromRgb(0xFF, 0xFF, 0xFF),
    ];

    private readonly AnnotateCanvas canvas;
    private readonly AnnotateTextStyleBar textStyleBar;
    private readonly AnnotateToolOptionsBar toolOptionsBar;
    private readonly Canvas overlay = new();
    private readonly Grid surface = new();
    private readonly ScaleTransform zoomTransform = new(1, 1);
    private readonly ScrollViewer scroller;
    private readonly TextBlock zoomLabel = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
    private readonly Dictionary<AnnotateTool, ToggleButton> toolButtons = [];
    private readonly List<ToggleButton> swatchButtons = [];
    private readonly List<ToggleButton> strokeButtons = [];
    private readonly CheckBox backgroundToggle = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel backgroundOptions = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    private readonly Slider paddingSlider = new() { Minimum = 16, Maximum = 160, Width = 110, VerticalAlignment = VerticalAlignment.Center, Value = 64 };
    private readonly TextBlock statusLabel = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private Button? copyButton;
    private System.Windows.Threading.DispatcherTimer? copyFlashTimer;
    private ToggleButton? editImageTextButton;
    private TextBox? editor;
    private string editorOriginalText = "";
    private bool editorIsNew;
    private double? sliderDragStartFontSize;
    private bool inPlaceBusy;
    private bool dirty;
    private double zoom = 1;
    private readonly AnnotateWheelStepper wheelStepper = new();
    private bool altWheelConsumed;
    private System.Windows.Threading.DispatcherTimer? wheelHudTimer;
    private Border? wheelHudBorder;
    private Ellipse? wheelHudDot;
    private TextBlock? wheelHudLabel;
    private TextBlock? wheelHudValue;

    public string? FilePath { get; private set; }

    /// <summary>剪贴板资料库引用（由 AppController 注入，供「从剪贴板拼接」选图）。</summary>
    public static ClipLibrary? Library { get; set; }
    /// <summary>保存写盘后回调，参数为文件路径。</summary>
    public static Action<string>? Saved { get; set; }
    /// <summary>另存为的默认目录。</summary>
    public static Func<string>? DefaultDirectory { get; set; }
    /// <summary>水印面板预填的文字（上次用的）；用过后回调保存。</summary>
    public static Func<string>? WatermarkText { get; set; }
    public static Action<string>? WatermarkTextUsed { get; set; }
    /// <summary>记住上次非白色纯色背景 HEX。</summary>
    public static Func<string>? LastSolidColor { get; set; }
    public static Action<string>? LastSolidColorUsed { get; set; }
    public static Func<bool>? ScrollWheelAdjustEnabled { get; set; }
    public static Func<Rockshot.Core.Config.RockshotConfig.AnnotateSection>? ToolDefaults { get; set; }
    public static Action<Rockshot.Core.Config.RockshotConfig.AnnotateSection>? ToolDefaultsChanged { get; set; }

    private AnnotateWindow(BitmapSource image, string? path, AnnotateTool initialTool)
    {
        FilePath = path;
        canvas = new AnnotateCanvas(new AnnotateDocument(ImageCodec.Normalize(image)));
        LoadPersistedToolDefaults();
        canvas.DefaultsChanged += SavePersistedToolDefaults;
        Title = path is null ? "Rockshot" : $"{System.IO.Path.GetFileName(path)} — Rockshot";
        var (prefW, prefH) = BackdropStudioMath.PreferredEditorWindowSize(
            canvas.Document.Base.PixelWidth,
            canvas.Document.Base.PixelHeight,
            SystemParameters.WorkArea.Width,
            SystemParameters.WorkArea.Height);
        Width = prefW;
        Height = prefH;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Brush("Rs.WindowBg");
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Rockshot-256.png"));

        surface.Children.Add(canvas);
        surface.Children.Add(overlay);
        surface.LayoutTransform = zoomTransform;
        surface.HorizontalAlignment = HorizontalAlignment.Center;
        surface.VerticalAlignment = VerticalAlignment.Center;
        surface.Margin = new Thickness(24);
        scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Palette.Brush("Rs.Checker"),
            Content = surface,
        };
        scroller.PreviewMouseWheel += OnCanvasPreviewMouseWheel;

        var viewport = new Grid();
        viewport.Children.Add(scroller);
        viewport.Children.Add(BuildWheelHud());

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = BuildToolbar();
        textStyleBar = BuildTextStyleBar();
        toolOptionsBar = BuildToolOptionsBar();
        var contextRow = new Grid();
        contextRow.Children.Add(textStyleBar.Element);
        contextRow.Children.Add(toolOptionsBar.Element);
        var bottom = BuildBottomBar();
        Grid.SetRow(top, 0);
        Grid.SetRow(contextRow, 1);
        Grid.SetRow(viewport, 2);
        Grid.SetRow(bottom, 3);
        root.Children.Add(top);
        root.Children.Add(contextRow);
        root.Children.Add(viewport);
        root.Children.Add(bottom);
        Content = root;

        canvas.Changed += () =>
        {
            dirty = true;
            SyncControls();
        };
        canvas.SelectionChanged += SyncControls;
        canvas.WheelHudRequested += ShowWheelHud;
        canvas.TextEditRequested += ShowTextEditor;
        canvas.CommitActiveTextEditRequested += CommitTextEditor;
        canvas.InPlaceTextRequested += async region => await RunInPlaceTextAsync(region);
        PreviewKeyDown += OnKey;
        PreviewKeyUp += (_, e) =>
        {
            if (altWheelConsumed && e.Key == Key.System)
            {
                e.Handled = true;
                altWheelConsumed = false;
            }
        };
        Loaded += (_, _) =>
        {
            FitToWindow();
            SelectTool(initialTool);
            canvas.Focus();
        };
        Closing += (_, e) =>
        {
            canvas.FlushWheelTransaction();
            if (!dirty) return;
            var answer = MessageBox.Show(this, L10n.T("annotate.unsaved"), "Rockshot", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) e.Cancel = true;
            else if (answer == MessageBoxResult.Yes && !Save()) e.Cancel = true;
        };
    }

    public static AnnotateWindow Open(BitmapSource image, string? path, AnnotateTool initialTool = AnnotateTool.Arrow)
    {
        var w = new AnnotateWindow(image, path, initialTool);
        w.Show();
        w.Activate();
        return w;
    }

    public static AnnotateWindow? OpenFile(string path)
    {
        try
        {
            return Open(ImageCodec.Load(path), path);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or InvalidDataException or System.Runtime.InteropServices.COMException)
        {
            Log.Error($"Annotate open failed {path}", e);
            MessageBox.Show(L10n.T("annotate.openFailed"), "Rockshot", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    internal AnnotateCanvas Canvas => canvas;

    private void LoadPersistedToolDefaults()
    {
        if (ToolDefaults?.Invoke() is not { } d) return;
        canvas.CurrentStroke = Math.Clamp(d.StrokeWidth, 1, 20);
        try { if (ColorConverter.ConvertFromString(d.Color) is Color c) canvas.CurrentColor = c; } catch { }
        if (Enum.TryParse<LineDashStyle>(d.DashStyle, ignoreCase: true, out var dash)) canvas.CurrentDashStyle = dash;
        canvas.CurrentRectCornerRadius = Math.Clamp(d.CornerRadius, 0, 80);
        canvas.CurrentFilledCornerRadius = Math.Clamp(d.CornerRadius, 0, 80);
        canvas.CurrentBlurIntensity = Math.Clamp(d.BlurIntensity, 1, 40);
        canvas.CurrentFontSize = TextAnnotationRules.ClampFontSize(d.FontSize);
        canvas.CurrentTextBold = d.FontBold;
        if (Enum.TryParse<BlurStyle>(d.BlurStyle, ignoreCase: true, out var blur)) canvas.CurrentBlurStyle = blur;
        if (Enum.TryParse<ArrowPathStyle>(d.ArrowPathStyle, ignoreCase: true, out var path)) canvas.CurrentArrowPath = path;
        if (Enum.TryParse<ArrowBodyStyle>(d.ArrowBodyStyle, ignoreCase: true, out var body)) canvas.CurrentArrowBody = body;
        canvas.CurrentArrowOutline = d.ArrowOutline;
    }

    private void SavePersistedToolDefaults()
    {
        if (ToolDefaultsChanged is null) return;
        var section = ToolDefaults?.Invoke() ?? new Rockshot.Core.Config.RockshotConfig.AnnotateSection();
        section.StrokeWidth = Math.Clamp(canvas.CurrentStroke, 1, 20);
        section.Color = $"#{canvas.CurrentColor.R:X2}{canvas.CurrentColor.G:X2}{canvas.CurrentColor.B:X2}";
        section.DashStyle = canvas.CurrentDashStyle.ToString().ToLowerInvariant();
        section.CornerRadius = Math.Clamp(canvas.CurrentRectCornerRadius, 0, 80);
        section.BlurIntensity = Math.Clamp(canvas.CurrentBlurIntensity, 1, 40);
        section.FontSize = TextAnnotationRules.ClampFontSize(canvas.CurrentFontSize);
        section.FontBold = canvas.CurrentTextBold;
        section.BlurStyle = canvas.CurrentBlurStyle.ToString().ToLowerInvariant();
        section.ArrowPathStyle = char.ToLowerInvariant(canvas.CurrentArrowPath.ToString()[0]) + canvas.CurrentArrowPath.ToString()[1..];
        section.ArrowBodyStyle = canvas.CurrentArrowBody.ToString().ToLowerInvariant();
        section.ArrowOutline = canvas.CurrentArrowOutline;
        ToolDefaultsChanged(section);
    }

    // ============================================================
    // MARK: - Toolbar
    // ============================================================

    private FrameworkElement BuildToolbar()
    {
        // 左侧工具、颜色、线宽可换行；右侧动作组固定，窄窗口时不会被挤出屏幕
        var bar = new WrapPanel { Margin = new Thickness(10, 8, 0, 8), VerticalAlignment = VerticalAlignment.Center };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (tool, key, icon, label) in Tools)
        {
            var b = new ToggleButton
            {
                Content = IconPath(icon),
                ToolTip = $"{L10n.T(label)}  ({key})",
                Style = (Style)Application.Current.Resources["Rs.ToolButton"],
            };
            b.Click += (_, _) => SelectTool(tool);
            toolButtons[tool] = b;
            tools.Children.Add(b);
        }
        bar.Children.Add(tools);

        bar.Children.Add(Divider());
        var colors = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in Swatches)
        {
            var b = new ToggleButton
            {
                Width = 22, Height = 22, Margin = new Thickness(3, 0, 3, 0),
                Focusable = false,
                Style = (Style)Application.Current.Resources["Rs.SwatchButton"],
                Background = new SolidColorBrush(c), Tag = c,
            };
            b.Click += (_, _) =>
            {
                canvas.CurrentColor = c;
                canvas.ApplyStyle();
                SavePersistedToolDefaults();
                SyncActiveEditorAppearance();
                SyncControls();
            };
            swatchButtons.Add(b);
            colors.Children.Add(b);
        }
        bar.Children.Add(colors);

        bar.Children.Add(Divider());
        var strokes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (size, dot) in new[] { (2.0, 4.0), (4.0, 7.0), (8.0, 11.0) })
        {
            var b = new ToggleButton
            {
                Content = new Ellipse { Width = dot, Height = dot, Fill = Palette.Brush("Rs.Text") },
                Tag = size,
                ToolTip = L10n.T("annotate.stroke"),
                Style = (Style)Application.Current.Resources["Rs.ToolButton"],
            };
            b.Click += (_, _) =>
            {
                canvas.CurrentStroke = size;
                canvas.ApplyStyle();
                SavePersistedToolDefaults();
                SyncControls();
            };
            strokeButtons.Add(b);
            strokes.Children.Add(b);
        }
        bar.Children.Add(strokes);

        var history = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 10, 8), VerticalAlignment = VerticalAlignment.Top };
        history.Children.Add(AnnotateExtrasMenus.StampButton(key =>
        {
            canvas.CurrentSticker = key;
            SelectTool(AnnotateTool.Stamp);
        }));
        history.Children.Add(AnnotateExtrasMenus.WatermarkButton(() => WatermarkText?.Invoke() ?? "Rockshot", (text, style) =>
        {
            CommitTextEditor();
            canvas.AddWatermark(text, style);
            WatermarkTextUsed?.Invoke(text);
        }));
        history.Children.Add(AnnotateExtrasMenus.AdjustButton(() => canvas.Document.Adjustments, canvas.SetAdjustments));
        history.Children.Add(AnnotateExtrasMenus.TransformButton(kind =>
        {
            CommitTextEditor();
            canvas.TransformImage(kind);
            FitToWindow();
        }));
        var combineBtn = new Button
        {
            Content = L10n.T("annotate.combineClipboard"),
            ToolTip = L10n.T("annotate.combineClipboard.tip"),
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        combineBtn.Click += (_, _) => CombineFromClipboardHistory();
        history.Children.Add(combineBtn);
        var mockup = new Button { Content = L10n.T("annotate.mockup"), ToolTip = L10n.T("annotate.mockup.tip"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        mockup.Click += (_, _) => MockupWindow.Open(Render(), this);
        history.Children.Add(mockup);
        history.Children.Add(BuildEditImageTextButton());
        history.Children.Add(BuildRedactButton());
        history.Children.Add(Divider());
        history.Children.Add(GlyphButton(Glyphs.Undo, "annotate.undo", canvas.Undo));
        history.Children.Add(GlyphButton(Glyphs.Redo, "annotate.redo", canvas.Redo));
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(history, 1);
        layout.Children.Add(bar);
        layout.Children.Add(history);

        return new Border
        {
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = layout,
        };
    }

    private FrameworkElement BuildBottomBar()
    {
        var bar = new DockPanel { Margin = new Thickness(12, 8, 12, 8), LastChildFill = false };

        var bg = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        backgroundToggle.Content = L10n.T("annotate.background");
        backgroundToggle.Click += (_, _) =>
        {
            var s = canvas.Document.Background;
            canvas.SetBackground(s with { Enabled = backgroundToggle.IsChecked == true });
            SyncControls();
        };
        bg.Children.Add(backgroundToggle);
        for (var i = 0; i < BackgroundStyle.Presets.Length; i++)
        {
            var (from, to) = BackgroundStyle.Presets[i];
            var preset = i;
            var b = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(4, 0, 0, 0),
                Style = (Style)Application.Current.Resources["Rs.GradientButton"],
                Background = new LinearGradientBrush(from, to, 45),
            };
            b.Click += (_, _) => canvas.SetBackground(canvas.Document.Background with { Enabled = true, SourceKind = BackdropSourceKind.Gradient, Preset = preset });
            backgroundOptions.Children.Add(b);
        }
        backgroundOptions.Children.Add(new TextBlock { Text = L10n.T("annotate.padding"), Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Brush("Rs.TextMuted") });
        paddingSlider.PreviewMouseLeftButtonUp += (_, _) =>
            canvas.SetBackground(canvas.Document.Background with { Padding = (int)paddingSlider.Value });
        backgroundOptions.Children.Add(paddingSlider);
        backgroundOptions.Children.Add(AnnotateExtrasMenus.BackdropStudioButton(
            () => canvas.Document.Background with
            {
                SolidHex = BackdropStudioMath.NormalizeRememberedBackdropHex(
                    canvas.Document.Background.SolidHex,
                    LastSolidColor?.Invoke() ?? "#1E293B"),
            },
            style =>
            {
                if (style.SourceKind == BackdropSourceKind.Solid)
                {
                    var normalized = BackdropStudioMath.NormalizeRememberedBackdropHex(
                        style.SolidHex,
                        LastSolidColor?.Invoke() ?? "#1E293B");
                    style = style with { SolidHex = normalized };
                    LastSolidColorUsed?.Invoke(normalized);
                }
                canvas.SetBackground(style);
                SyncControls();
            }));
        bg.Children.Add(backgroundOptions);
        DockPanel.SetDock(bg, Dock.Left);
        bar.Children.Add(bg);
        statusLabel.Foreground = Palette.Brush("Rs.TextMuted");
        DockPanel.SetDock(statusLabel, Dock.Left);
        bar.Children.Add(statusLabel);

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(GlyphButton(Glyphs.ZoomOut, "annotate.zoomOut", () => SetZoom(zoom / 1.25)));
        zoomLabel.Foreground = Palette.Brush("Rs.TextMuted");
        actions.Children.Add(zoomLabel);
        actions.Children.Add(GlyphButton(Glyphs.ZoomIn, "annotate.zoomIn", () => SetZoom(zoom * 1.25)));
        actions.Children.Add(Divider());
        actions.Children.Add(TextButton("annotate.pin", () => PinWindow.Open(Render())));
        copyButton = TextButton("annotate.copy", () => Copy(showFeedback: true));
        actions.Children.Add(copyButton);
        actions.Children.Add(TextButton("annotate.saveAs", () => SaveAs()));
        var done = TextButton("annotate.done", () =>
        {
            if (Save()) Close();
        });
        done.Style = (Style)Application.Current.Resources["Rs.AccentButton"];
        actions.Children.Add(done);
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);

        return new Border
        {
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = bar,
        };
    }

    // ============================================================
    // MARK: - Auto redaction
    // ============================================================

    /// <summary>「自动打码」按钮：点击弹出 敏感信息 / 人脸 / 全部 三项。</summary>
    private Button BuildRedactButton()
    {
        var button = new Button
        {
            Content = L10n.T("annotate.redact"), ToolTip = L10n.T("annotate.redact.tip"),
            Padding = new Thickness(12, 4, 12, 4), VerticalAlignment = VerticalAlignment.Center,
        };
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var (key, target) in new[]
                 {
                     ("annotate.redact.text", RedactionTarget.Text),
                     ("annotate.redact.faces", RedactionTarget.Faces),
                     ("annotate.redact.all", RedactionTarget.All),
                 })
        {
            var item = new MenuItem { Header = L10n.T(key) };
            item.Click += async (_, _) => await RedactAsync(button, target);
            menu.Items.Add(item);
        }
        button.Click += (_, _) => menu.IsOpen = true;
        return button;
    }

    private async Task RedactAsync(Button button, RedactionTarget target)
    {
        CommitTextEditor();
        button.IsEnabled = false;
        ShowStatus(L10n.T("annotate.redact.working"));
        try
        {
            var count = await AutoRedactor.ApplyAsync(canvas, target);
            ShowStatus(count > 0 ? string.Format(L10n.T("annotate.redact.done"), count) : L10n.T("annotate.redact.none"));
        }
        catch (Exception e)
        {
            Log.Error("Auto redaction failed", e);
            ShowStatus(L10n.T("annotate.redact.failed"));
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private System.Windows.Threading.DispatcherTimer? statusTimer;

    private void ShowStatus(string text)
    {
        statusLabel.Text = text;
        statusTimer?.Stop();
        statusTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        statusTimer.Tick += (_, _) =>
        {
            statusTimer?.Stop();
            statusLabel.Text = "";
        };
        statusTimer.Start();
    }

    private void OnCanvasPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var pointer = canvas.ToImage(e.GetPosition(canvas));
        var canPan = scroller.ScrollableWidth > 0.5 || scroller.ScrollableHeight > 0.5;
        var input = new WheelInput(
            DeltaX: 0,
            DeltaY: e.Delta,
            IsControlDown: modifiers.HasFlag(ModifierKeys.Control),
            IsAltDown: modifiers.HasFlag(ModifierKeys.Alt),
            IsShiftDown: modifiers.HasFlag(ModifierKeys.Shift),
            IsScrollWheelAdjustEnabled: ScrollWheelAdjustEnabled?.Invoke() ?? true,
            IsEditingText: editor is not null || canvas.EditingText is not null,
            HasSelected: canvas.Selected is not null,
            SelectedToolKind: canvas.SelectedWheelToolKind,
            ActiveToolKind: canvas.ActiveWheelToolKind,
            IsPointerOverSelectedAnnotation: canvas.IsPointOverSelectedAnnotation(pointer),
            CanPan: canPan,
            HasExistingWatermark: canvas.HasExistingWatermark);

        var decision = wheelStepper.Route(input);
        switch (decision.Kind)
        {
            case WheelActionKind.Zoom:
                SetZoom(zoom * (decision.ZoomDelta > 0 ? 1.1 : 1 / 1.1));
                e.Handled = true;
                break;
            case WheelActionKind.Adjust:
                if (input.IsAltDown) altWheelConsumed = true;
                if (decision.Steps != 0 && decision.Parameter is { } param)
                {
                    canvas.ApplyWheelAdjustment(param, decision.Steps, decision.IsPreDraw);
                    SyncControls();
                }
                e.Handled = true;
                break;
        }
    }

    private Border BuildWheelHud()
    {
        wheelHudDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = Palette.Brush("Rs.Text"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
            Visibility = Visibility.Collapsed,
        };
        wheelHudLabel = new TextBlock
        {
            FontSize = 12,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        wheelHudValue = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Rs.Text"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(wheelHudDot);
        row.Children.Add(wheelHudLabel);
        row.Children.Add(wheelHudValue);

        wheelHudBorder = new Border
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 14, 0, 0),
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(999),
            Background = Palette.Brush("Rs.Overlay"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = row,
        };
        return wheelHudBorder;
    }

    private void ShowWheelHud(WheelHudInfo hud)
    {
        if (wheelHudBorder is null || wheelHudDot is null || wheelHudLabel is null || wheelHudValue is null) return;
        wheelHudLabel.Text = hud.Label;
        wheelHudValue.Text = hud.ValueText;
        if (hud.DotDiameter is { } dot && dot > 0)
        {
            wheelHudDot.Width = dot;
            wheelHudDot.Height = dot;
            wheelHudDot.Fill = new SolidColorBrush(canvas.CurrentColor);
            wheelHudDot.Visibility = Visibility.Visible;
        }
        else
        {
            wheelHudDot.Visibility = Visibility.Collapsed;
        }
        wheelHudBorder.Visibility = Visibility.Visible;

        wheelHudTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        wheelHudTimer.Tick -= OnWheelHudTimerTick;
        wheelHudTimer.Tick += OnWheelHudTimerTick;
        wheelHudTimer.Stop();
        wheelHudTimer.Start();
    }

    private void OnWheelHudTimerTick(object? sender, EventArgs e)
    {
        wheelHudTimer?.Stop();
        if (wheelHudBorder is not null) wheelHudBorder.Visibility = Visibility.Collapsed;
    }

    private static Path IconPath(string data) => new()
    {
        Data = Geometry.Parse(data.StartsWith("F ") ? data[2..] : data),
        Width = 18, Height = 18, Stretch = Stretch.Uniform,
        Stroke = Palette.Brush("Rs.Text"),
        StrokeThickness = 1.6,
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        Fill = data.StartsWith("F ") ? Palette.Brush("Rs.Text") : null,
    };

    private static Border Divider() => new()
    {
        Width = 1, Height = 22, Margin = new Thickness(10, 0, 10, 0), Background = Palette.Brush("Rs.Stroke"),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button GlyphButton(string glyph, string tipKey, Action onClick)
    {
        var b = new Button
        {
            Content = glyph, ToolTip = L10n.T(tipKey),
            FontFamily = new FontFamily(Glyphs.FontFamily), FontSize = 14,
            Style = (Style)Application.Current.Resources["Rs.GhostIconButton"],
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Button TextButton(string key, Action onClick)
    {
        var b = new Button { Content = L10n.T(key), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(14, 5, 14, 5) };
        b.Click += (_, _) => onClick();
        return b;
    }

    // ============================================================
    // MARK: - State
    // ============================================================

    private void SelectTool(AnnotateTool tool)
    {
        CommitTextEditor();
        canvas.Tool = tool;
        if (tool == AnnotateTool.EditImageText) ShowStatus(L10n.T("annotate.editImageText.hint"));
        SyncControls();
    }

    private void SyncControls()
    {
        foreach (var (tool, b) in toolButtons) b.IsChecked = tool == canvas.Tool;
        if (editImageTextButton is not null) editImageTextButton.IsChecked = canvas.Tool == AnnotateTool.EditImageText;
        foreach (var b in swatchButtons) b.IsChecked = (Color)b.Tag == canvas.CurrentColor;
        foreach (var b in strokeButtons) b.IsChecked = (double)b.Tag == canvas.CurrentStroke;

        var activeText = canvas.EditingText ?? canvas.Selected as TextAnnotation;
        var showTextStyle = canvas.Tool == AnnotateTool.Text || activeText is not null;
        textStyleBar.Sync(
            activeText?.FontSize ?? canvas.CurrentFontSize,
            activeText?.FontFamilyName ?? canvas.CurrentFontFamily,
            activeText?.Bold ?? canvas.CurrentTextBold,
            activeText?.Background ?? canvas.CurrentTextBackground,
            showTextStyle);
        SyncToolOptionsBar(showTextStyle);

        var bg = canvas.Document.Background;
        backgroundToggle.IsChecked = bg.Enabled;
        backgroundOptions.Visibility = bg.Enabled ? Visibility.Visible : Visibility.Collapsed;
        paddingSlider.Value = bg.Padding;
        zoomLabel.Text = $"{Math.Round(zoom * 100)}%";
    }

    private void SetZoom(double value)
    {
        zoom = Math.Clamp(value, 0.1, 8);
        zoomTransform.ScaleX = zoomTransform.ScaleY = zoom;
        SyncControls();
    }

    private void FitToWindow()
    {
        var size = canvas.Document.OutputSize;
        var availW = Math.Max(100, scroller.ActualWidth - 60);
        var availH = Math.Max(100, scroller.ActualHeight - 60);
        // 画布单位是图片像素；按显示器 DPI 折算，100% 时 1 图片像素 = 1 物理像素
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var actual = 1 / dpi;
        SetZoom(Math.Min(actual, Math.Min(availW / size.Width, availH / size.Height)));
    }

    // ============================================================
    // MARK: - Keys & output
    // ============================================================

    private void OnKey(object sender, KeyEventArgs e)
    {
        var isEditingText = editor is not null;
        if (isEditingText) return;
        var isModalOpen = inPlaceBusy || OwnedWindows.Count > 0;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.Z when shift: canvas.Redo(); break;
                case Key.Z: canvas.Undo(); break;
                case Key.Y: canvas.Redo(); break;
                case Key.E when shift: SelectTool(AnnotateTool.EditImageText); break;
                case Key.D: canvas.DuplicateSelected(); break;
                case Key.C:
                    var copyAction = AnnotateShortcutRules.ResolveCopyShortcut(isEditingText: false, isModalOpen, canvas.Selected is not null);
                    if (copyAction == AnnotateCopyKeyAction.CopyCompositeImage)
                        Copy(showFeedback: true);
                    else if (copyAction == AnnotateCopyKeyAction.CopySelectedAnnotation && canvas.CopySelected())
                        ShowStatus(L10n.T("annotate.copiedObjectStatus"));
                    else return;
                    break;
                case Key.V when !isModalOpen:
                    if (!canvas.PasteCopied()) return;
                    break;
                case Key.Enter or Key.Return:
                    if (AnnotateShortcutRules.ResolveConfirmShortcut(
                            isCtrlHeld: true,
                            isEditingText: false,
                            isCropMode: canvas.Tool == AnnotateTool.Crop,
                            isModalOpen,
                            isSelectedTextAnnotation: canvas.Selected is TextAnnotation) == AnnotateConfirmKeyAction.CopyCompositeAndClose)
                    {
                        CopyCompositeAndClose();
                        break;
                    }
                    return;
                case Key.S when shift: SaveAs(); break;
                case Key.S: Save(); break;
                case Key.D0: FitToWindow(); break;
                case Key.OemPlus or Key.Add: SetZoom(zoom * 1.25); break;
                case Key.OemMinus or Key.Subtract: SetZoom(zoom / 1.25); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        if (canvas.Selected is not null && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            var step = shift ? 10.0 : 1.0;
            switch (e.Key)
            {
                case Key.Left: canvas.NudgeSelected(-step, 0); e.Handled = true; return;
                case Key.Right: canvas.NudgeSelected(step, 0); e.Handled = true; return;
                case Key.Up: canvas.NudgeSelected(0, -step); e.Handled = true; return;
                case Key.Down: canvas.NudgeSelected(0, step); e.Handled = true; return;
            }
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Delete or Key.Back:
                canvas.DeleteSelected();
                e.Handled = true;
                return;
            case Key.Enter or Key.Return:
                switch (AnnotateShortcutRules.ResolveConfirmShortcut(
                            isCtrlHeld: false,
                            isEditingText: false,
                            isCropMode: canvas.Tool == AnnotateTool.Crop,
                            isModalOpen,
                            isSelectedTextAnnotation: canvas.Selected is TextAnnotation))
                {
                    case AnnotateConfirmKeyAction.FinishCrop:
                        SelectTool(AnnotateTool.Select);
                        e.Handled = true;
                        return;
                    case AnnotateConfirmKeyAction.BeginTextEdit when canvas.Selected is TextAnnotation selectedText:
                        canvas.BeginTextEdit(selectedText);
                        e.Handled = true;
                        return;
                    case AnnotateConfirmKeyAction.CopyCompositeAndClose:
                        CopyCompositeAndClose();
                        e.Handled = true;
                        return;
                }
                return;
            case Key.Escape:
                if (canvas.Tool == AnnotateTool.Crop) { canvas.ResetCrop(); SelectTool(AnnotateTool.Select); }
                else if (canvas.Tool == AnnotateTool.EditImageText) SelectTool(AnnotateTool.Select);
                else if (canvas.Selected is not null) { canvas.ClearSelection(); SyncControls(); }
                else Close();
                e.Handled = true;
                return;
        }
        var match = Tools.FirstOrDefault(t => t.Key == e.Key);
        if (match.Label is not null)
        {
            SelectTool(match.Tool);
            e.Handled = true;
        }
    }

    private BitmapSource Render()
    {
        CommitTextEditor();
        if (canvas.Tool == AnnotateTool.Crop) canvas.Tool = AnnotateTool.Select;
        return AnnotateRenderer.Export(canvas.Document);
    }

    private void Copy(bool showFeedback = true)
    {
        ClipboardWriter.WriteImage(Render(), null, ingest: true);
        if (!showFeedback) return;
        ShowStatus(L10n.T("annotate.copiedStatus"));
        if (copyButton is null) return;
        copyButton.Content = L10n.T("annotate.copied");
        copyFlashTimer?.Stop();
        copyFlashTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
        copyFlashTimer.Tick += (_, _) =>
        {
            copyFlashTimer?.Stop();
            if (copyButton is not null) copyButton.Content = L10n.T("annotate.copy");
        };
        copyFlashTimer.Start();
    }

    private void CopyCompositeAndClose()
    {
        Copy(showFeedback: false);
        dirty = false;
        Close();
    }

    public bool Save()
    {
        if (FilePath is null) return SaveAs();
        return WriteTo(FilePath);
    }

    public bool SaveAs()
    {
        var initialDir = AppPaths.ResolveInitialDirectory(FilePath is null ? DefaultDirectory?.Invoke() : System.IO.Path.GetDirectoryName(FilePath));
        var dialog = new SaveFileDialog
        {
            Filter = "PNG|*.png|JPEG|*.jpg;*.jpeg|WebP|*.webp",
            FileName = FilePath is null ? $"Rockshot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png" : System.IO.Path.GetFileName(FilePath),
        };
        if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
        try
        {
            if (dialog.ShowDialog(this) != true) return false;
        }
        catch (Exception ex)
        {
            Log.Warn($"Annotate SaveFileDialog failed: {ex.Message}");
            return false;
        }
        if (!WriteTo(dialog.FileName)) return false;
        FilePath = dialog.FileName;
        Title = $"{System.IO.Path.GetFileName(FilePath)} — Rockshot";
        return true;
    }

    private bool WriteTo(string path)
    {
        try
        {
            File.WriteAllBytes(path, ImageCodec.Encode(Render(), ImageCodec.FormatFor(path)));
            dirty = false;
            Saved?.Invoke(path);
            Log.Info($"Annotate saved {path}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Annotate save failed", e);
            MessageBox.Show(this, e.Message, "Rockshot", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>自检用：直接导出当前文档。</summary>
    internal BitmapSource RenderForTest() => Render();

    internal void MarkClean() => dirty = false;

    private void CombineFromClipboardHistory()
    {
        if (Library is null) return;
        var picked = ClipboardImagePickerDialog.Pick(this, Library, allowsMultiple: true, maxSelection: 4);
        if (picked.Count == 0) return;
        var currentName = FilePath is null ? "current.png" : System.IO.Path.GetFileName(FilePath);
        var images = new List<(string Name, BitmapSource Image)> { (currentName, Render()) };
        images.AddRange(picked);
        var composer = ComposerWindow.Open(ComposerMode.Stitch, []);
        composer.AddImages(images);
    }
}
