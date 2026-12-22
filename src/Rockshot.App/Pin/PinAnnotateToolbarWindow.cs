/**
 * [INPUT]: 依赖 WPF、Annotate/AnnotateCanvas、Annotate/AnnotateTextStyleBar、Annotate/AnnotateToolOptionsBar、
 *          Rockshot.Core.Pin.PinAnnotateToolbarLayout、Rockshot.Core.Annotate 与 Infrastructure/L10n
 * [OUTPUT]: PinAnnotateToolbarWindow（钉图外挂悬浮标注工具条：12 个高频矢量工具、撤销/重做、完整编辑器/复制/取消/完成 + 复用文字样式条与工具选项条）
 * [POS]: 钉图原地标注的外部工具栏窗口。随 PinWindow 位置/尺寸自动贴靠（下方优先、贴底自动翻上），不遮挡小钉图内容。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Rockshot.App.Annotate;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Annotate;
using Rockshot.Core.Pin;

namespace Rockshot.App.Pin;

internal sealed class PinAnnotateToolbarWindow : Window
{
    private static readonly (AnnotateTool Tool, string PathData, string LabelKey, string Shortcut)[] Tools =
    [
        (AnnotateTool.Select, "M6,4 L6,18 L10,14 L14,20 L16,19 L12,13 L17,13 Z", "annotate.tool.select", "V"),
        (AnnotateTool.Rectangle, "M4,6 L20,6 L20,18 L4,18 Z", "annotate.tool.rectangle", "R"),
        (AnnotateTool.FilledRectangle, "F M4,6 L20,6 L20,18 L4,18 Z", "annotate.tool.filled", "F"),
        (AnnotateTool.Ellipse, "M20,12 A8,6.5 0 1 1 4,12 A8,6.5 0 1 1 20,12 Z", "annotate.tool.ellipse", "O"),
        (AnnotateTool.Arrow, "M5,19 L18,6 M10,5 L19,5 L19,14", "annotate.tool.arrow", "A"),
        (AnnotateTool.Line, "M5,19 L19,5", "annotate.tool.line", "L"),
        (AnnotateTool.Text, "M5,5 L19,5 M12,5 L12,19", "annotate.tool.text", "T"),
        (AnnotateTool.Pen, "M4,20 L8,19 L19,8 L16,5 L5,16 Z", "annotate.tool.pen", "P"),
        (AnnotateTool.Highlighter, "M3,21 L21,21 M7,16 L15,4 L19,7 L11,19 Z", "annotate.tool.highlighter", "H"),
        (AnnotateTool.Blur, "M4,4 L10,4 L10,10 L4,10 Z M14,4 L20,4 L20,10 L14,10 Z M4,14 L10,14 L10,20 L4,20 Z M14,14 L20,14 L20,20 L14,20 Z", "annotate.tool.blur", "B"),
        (AnnotateTool.Spotlight, "M20,12 A8,8 0 1 1 4,12 A8,8 0 1 1 20,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12 Z", "annotate.tool.spotlight", "S"),
        (AnnotateTool.Counter, "M20,12 A8,8 0 1 1 4,12 A8,8 0 1 1 20,12 Z M10.5,9 L12.5,8 L12.5,16", "annotate.tool.counter", "N"),
    ];

    private static readonly Color[] Swatches =
    [
        Color.FromRgb(0xEF, 0x44, 0x44), Color.FromRgb(0xF9, 0x73, 0x16), Color.FromRgb(0xEA, 0xB3, 0x08),
        Color.FromRgb(0x22, 0xC5, 0x5E), Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0xA8, 0x55, 0xF7),
        Color.FromRgb(0x11, 0x11, 0x11), Color.FromRgb(0xFF, 0xFF, 0xFF),
    ];

    private static readonly double[] StrokeWidths = [2, 4, 6, 8];

    private readonly AnnotateCanvas canvas;
    private readonly StackPanel stack = new() { Orientation = Orientation.Vertical };
    private readonly Border mainBar;
    private readonly Border propsBar;
    private readonly Dictionary<AnnotateTool, ToggleButton> toolButtons = [];
    private readonly List<ToggleButton> swatchButtons = [];
    private readonly List<ToggleButton> strokeButtons = [];
    private readonly Button undoBtn;
    private readonly Button redoBtn;
    private readonly AnnotateTextStyleBar textStyleBar = new();
    private readonly AnnotateToolOptionsBar toolOptionsBar = new();
    private readonly Action<AnnotateTool> onSelectTool;
    private readonly Action onStyleChanged;
    private readonly Func<bool> isEditingText;
    private bool placedAbove;
    private bool syncing;

    public PinAnnotateToolbarWindow(
        Window owner,
        AnnotateCanvas canvas,
        Action<AnnotateTool> onSelectTool,
        Action onOpenFullEditor,
        Action onCopy,
        Action onCancel,
        Action onCommit,
        Action onStyleChanged,
        Action onRefocusEditor,
        Func<bool> isEditingText)
    {
        this.canvas = canvas;
        this.onSelectTool = onSelectTool;
        this.onStyleChanged = onStyleChanged;
        this.isEditingText = isEditingText;

        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;

        var toolRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (tool, path, labelKey, shortcut) in Tools)
        {
            var btn = MakeToolButton(path, $"{L10n.T(labelKey)} ({shortcut})", () =>
            {
                if (syncing) return;
                this.onSelectTool(tool);
            });
            toolButtons[tool] = btn;
            toolRow.Children.Add(btn);
        }

        toolRow.Children.Add(Separator());
        undoBtn = MakeActionButton("↶", $"{L10n.T("annotate.undo")} (Ctrl+Z)", () => canvas.Undo());
        redoBtn = MakeActionButton("↷", $"{L10n.T("annotate.redo")} (Ctrl+Y)", () => canvas.Redo());
        toolRow.Children.Add(undoBtn);
        toolRow.Children.Add(redoBtn);

        toolRow.Children.Add(Separator());
        toolRow.Children.Add(MakeActionButton("⤢", L10n.T("pin.annotate.openEditor"), onOpenFullEditor));
        toolRow.Children.Add(MakeActionButton("⧉", $"{L10n.T("annotate.copy")} (Ctrl+C)", onCopy));
        toolRow.Children.Add(MakeActionButton("✕", L10n.T("pin.annotate.cancel"), onCancel));

        var doneBtn = MakeActionButton("✓", L10n.T("pin.annotate.done"), onCommit, prominent: true);
        toolRow.Children.Add(doneBtn);

        mainBar = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x18, 0x18, 0x1B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = toolRow,
        };

        var propsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var color in Swatches)
        {
            var sw = new ToggleButton
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(2, 0, 2, 0),
                Focusable = false,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1.5),
                BorderBrush = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Content = new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = new SolidColorBrush(color),
                    Stroke = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                    StrokeThickness = 1,
                },
                Tag = color,
            };
            sw.Click += (_, _) =>
            {
                if (syncing) return;
                canvas.CurrentColor = color;
                canvas.ApplyContextStyle();
                canvas.ApplyTextStyle();
                onStyleChanged();
                Sync();
            };
            swatchButtons.Add(sw);
            propsRow.Children.Add(sw);
        }

        propsRow.Children.Add(Separator());
        foreach (var width in StrokeWidths)
        {
            var wBtn = new ToggleButton
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(1, 0, 1, 0),
                Focusable = false,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Brushes.White,
                FontSize = 11,
                Cursor = Cursors.Hand,
                Content = $"{width:0}",
                Tag = width,
            };
            wBtn.Click += (_, _) =>
            {
                if (syncing) return;
                canvas.CurrentStroke = width;
                canvas.ApplyContextStyle();
                onStyleChanged();
                Sync();
            };
            strokeButtons.Add(wBtn);
            propsRow.Children.Add(wBtn);
        }

        var propsStack = new StackPanel { Orientation = Orientation.Vertical };
        propsStack.Children.Add(propsRow);
        propsStack.Children.Add(textStyleBar.Element);
        propsStack.Children.Add(toolOptionsBar.Element);

        propsBar = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x18, 0x18, 0x1B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = propsStack,
        };

        WireStyleBars(onRefocusEditor);
        RebuildStackOrder();
        Content = stack;
        Sync();
    }

    public bool OwnsFocus(IInputElement? element) =>
        element is DependencyObject d && (IsAncestorOf(d) || textStyleBar.OwnsFocus(element));

    public void Reposition(PinRect pinFrame, PinRect workArea)
    {
        UpdateLayout();
        var w = ActualWidth > 1 ? ActualWidth : Math.Max(420, DesiredSize.Width);
        var h = ActualHeight > 1 ? ActualHeight : Math.Max(48, DesiredSize.Height);
        var placed = PinAnnotateToolbarLayout.Place(pinFrame, w, h, workArea);
        if (placedAbove != placed.PlacedAbove)
        {
            placedAbove = placed.PlacedAbove;
            RebuildStackOrder();
        }
        Left = placed.Frame.X;
        Top = placed.Frame.Y;
    }

    public void Sync()
    {
        syncing = true;
        try
        {
            foreach (var (tool, btn) in toolButtons)
                btn.IsChecked = canvas.Tool == tool;
            foreach (var sw in swatchButtons)
            {
                var c = (Color)sw.Tag;
                var active = c == canvas.CurrentColor;
                sw.IsChecked = active;
                sw.BorderBrush = active ? Brushes.White : Brushes.Transparent;
            }
            foreach (var wb in strokeButtons)
            {
                var w = (double)wb.Tag;
                var active = Math.Abs(w - canvas.CurrentStroke) < 0.5;
                wb.IsChecked = active;
                wb.Background = active ? new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)) : Brushes.Transparent;
            }
            undoBtn.IsEnabled = canvas.CanUndo;
            redoBtn.IsEnabled = canvas.CanRedo;

            var showText = canvas.Tool == AnnotateTool.Text || canvas.Selected is TextAnnotation || isEditingText();
            textStyleBar.Sync(canvas.CurrentFontSize, canvas.CurrentFontFamily, canvas.CurrentTextBold, canvas.CurrentTextBackground, showText);

            var mode = showText
                ? AnnotateOptionsMode.None
                : canvas.Selected switch
                {
                    LineAnnotation { Arrow: true } => AnnotateOptionsMode.Arrow,
                    LineAnnotation { Arrow: false } => AnnotateOptionsMode.Dash,
                    BoxAnnotation { Kind: BoxKind.Blur } => AnnotateOptionsMode.Blur,
                    BoxAnnotation { Kind: BoxKind.Rectangle or BoxKind.Ellipse } => AnnotateOptionsMode.Dash,
                    null => canvas.Tool switch
                    {
                        AnnotateTool.Arrow => AnnotateOptionsMode.Arrow,
                        AnnotateTool.Blur => AnnotateOptionsMode.Blur,
                        AnnotateTool.Rectangle or AnnotateTool.Ellipse or AnnotateTool.Line => AnnotateOptionsMode.Dash,
                        _ => AnnotateOptionsMode.None,
                    },
                    _ => AnnotateOptionsMode.None,
                };
            var arrowLine = canvas.Selected as LineAnnotation;
            var blurBox = canvas.Selected as BoxAnnotation;
            toolOptionsBar.Sync(
                mode,
                arrowLine?.PathStyle ?? canvas.CurrentArrowPath,
                arrowLine?.BodyStyle ?? canvas.CurrentArrowBody,
                arrowLine?.Outline ?? canvas.CurrentArrowOutline,
                arrowLine?.DashStyle ?? blurBox?.DashStyle ?? canvas.CurrentDashStyle,
                blurBox?.BlurStyle ?? canvas.CurrentBlurStyle);
        }
        finally
        {
            syncing = false;
        }
    }

    private void RebuildStackOrder()
    {
        stack.Children.Clear();
        if (placedAbove)
        {
            propsBar.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(propsBar);
            stack.Children.Add(mainBar);
        }
        else
        {
            propsBar.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(mainBar);
            stack.Children.Add(propsBar);
        }
    }

    private void WireStyleBars(Action onRefocusEditor)
    {
        textStyleBar.FontFamilyChanged += family => { canvas.CurrentFontFamily = family; canvas.ApplyTextStyle(); onStyleChanged(); Sync(); };
        textStyleBar.FontSizePreview += size => { canvas.CurrentFontSize = size; canvas.ApplyTextStyle(recordUndo: false); onStyleChanged(); };
        textStyleBar.FontSizeCommitted += size => { canvas.CurrentFontSize = size; canvas.ApplyTextStyle(recordUndo: !isEditingText()); onStyleChanged(); Sync(); };
        textStyleBar.BoldChanged += bold => { canvas.CurrentTextBold = bold; canvas.ApplyTextStyle(); onStyleChanged(); Sync(); };
        textStyleBar.BackgroundChanged += bg => { canvas.CurrentTextBackground = bg; canvas.ApplyTextStyle(); onStyleChanged(); Sync(); };
        textStyleBar.RequestRefocusEditor += onRefocusEditor;

        toolOptionsBar.ArrowPathChanged += style => { canvas.CurrentArrowPath = style; canvas.ApplyContextStyle(); onStyleChanged(); Sync(); };
        toolOptionsBar.ArrowBodyChanged += body => { canvas.CurrentArrowBody = body; canvas.ApplyContextStyle(); onStyleChanged(); Sync(); };
        toolOptionsBar.ArrowOutlineChanged += outline => { canvas.CurrentArrowOutline = outline; canvas.ApplyContextStyle(); onStyleChanged(); Sync(); };
        toolOptionsBar.DashStyleChanged += dash => { canvas.CurrentDashStyle = dash; canvas.ApplyContextStyle(); onStyleChanged(); Sync(); };
        toolOptionsBar.BlurStyleChanged += blur => { canvas.CurrentBlurStyle = blur; canvas.ApplyContextStyle(); onStyleChanged(); Sync(); };
    }

    private static ToggleButton MakeToolButton(string pathData, string tooltip, Action onClick)
    {
        var filled = pathData.StartsWith("F ", StringComparison.Ordinal);
        var geom = Geometry.Parse(filled ? pathData[2..] : pathData);
        var path = new System.Windows.Shapes.Path
        {
            Data = geom,
            Width = 15,
            Height = 15,
            Stretch = Stretch.Uniform,
            Stroke = Brushes.White,
            StrokeThickness = 1.6,
            Fill = filled ? Brushes.White : Brushes.Transparent,
        };
        var btn = new ToggleButton
        {
            Width = 28,
            Height = 28,
            Margin = new Thickness(1, 0, 1, 0),
            Focusable = false,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ToolTip = tooltip,
            Content = path,
        };
        btn.Checked += (_, _) => btn.Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
        btn.Unchecked += (_, _) => btn.Background = Brushes.Transparent;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button MakeActionButton(string glyph, string tooltip, Action onClick, bool prominent = false)
    {
        var btn = new Button
        {
            Content = glyph,
            Width = 28,
            Height = 28,
            Margin = new Thickness(1, 0, 1, 0),
            Focusable = false,
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            FontSize = 13,
            FontWeight = prominent ? FontWeights.Bold : FontWeights.Normal,
            Foreground = Brushes.White,
            Background = prominent ? new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)) : Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Border Separator() => new()
    {
        Width = 1,
        Height = 18,
        Margin = new Thickness(5, 0, 5, 0),
        Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
