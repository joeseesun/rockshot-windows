/**
 * [INPUT]: 依赖 Rockshot.Core.Annotate（ArrowPathStyle、ArrowBodyStyle、LineDashStyle、BlurStyle）、Theme/Palette、Infrastructure/L10n
 * [OUTPUT]: AnnotateOptionsMode、AnnotateToolOptionsBar（箭头路径/锥形/描边/虚线、框线虚线、四种打码样式的上下文选项条）
 * [POS]: 标注窗口顶部的第二条上下文工具栏，与 AnnotateTextStyleBar 共享同一行并互斥显示，按当前工具或选中标注按需呈现。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Annotate;

namespace Rockshot.App.Annotate;

internal enum AnnotateOptionsMode { None, Arrow, Dash, Blur }

internal sealed class AnnotateToolOptionsBar
{
    private readonly Border root;
    private readonly StackPanel arrowGroup = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel dashGroup = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel blurGroup = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border arrowDashDivider;

    private readonly Dictionary<ArrowPathStyle, ToggleButton> pathButtons = [];
    private readonly Dictionary<ArrowBodyStyle, ToggleButton> bodyButtons = [];
    private readonly ToggleButton outlineButton;
    private readonly Dictionary<LineDashStyle, ToggleButton> dashButtons = [];
    private readonly Dictionary<BlurStyle, ToggleButton> blurButtons = [];
    private bool syncing;

    public FrameworkElement Element => root;

    public event Action<ArrowPathStyle>? ArrowPathChanged;
    public event Action<ArrowBodyStyle>? ArrowBodyChanged;
    public event Action<bool>? ArrowOutlineChanged;
    public event Action<LineDashStyle>? DashStyleChanged;
    public event Action<BlurStyle>? BlurStyleChanged;

    public AnnotateToolOptionsBar()
    {
        var panel = new WrapPanel
        {
            Margin = new Thickness(12, 5, 12, 5),
            VerticalAlignment = VerticalAlignment.Center,
        };

        // 箭头组：路径 + 外形 + 反差描边
        arrowGroup.Children.Add(MutedLabel(L10n.T("annotate.arrow.path")));
        foreach (var (style, key) in new[]
                 {
                     (ArrowPathStyle.Straight, "annotate.arrow.straight"),
                     (ArrowPathStyle.CurvedLeft, "annotate.arrow.curvedLeft"),
                     (ArrowPathStyle.CurvedRight, "annotate.arrow.curvedRight"),
                 })
        {
            var b = OptionToggle(L10n.T(key), () => ArrowPathChanged?.Invoke(style));
            pathButtons[style] = b;
            arrowGroup.Children.Add(b);
        }

        arrowGroup.Children.Add(ThinDivider());
        arrowGroup.Children.Add(MutedLabel(L10n.T("annotate.arrow.body")));
        foreach (var (body, key) in new[]
                 {
                     (ArrowBodyStyle.Classic, "annotate.arrow.classic"),
                     (ArrowBodyStyle.Tapered, "annotate.arrow.tapered"),
                 })
        {
            var b = OptionToggle(L10n.T(key), () => ArrowBodyChanged?.Invoke(body));
            bodyButtons[body] = b;
            arrowGroup.Children.Add(b);
        }

        arrowGroup.Children.Add(ThinDivider());
        outlineButton = OptionToggle(L10n.T("annotate.arrow.outline"), () => { });
        outlineButton.Click += (_, _) =>
        {
            if (syncing) return;
            ArrowOutlineChanged?.Invoke(outlineButton.IsChecked == true);
        };
        arrowGroup.Children.Add(outlineButton);

        arrowDashDivider = ThinDivider();
        arrowGroup.Children.Add(arrowDashDivider);

        // 虚线组：复用于经典箭头、直线、空心矩形与椭圆
        dashGroup.Children.Add(MutedLabel(L10n.T("annotate.dash.label")));
        foreach (var (dash, key) in new[]
                 {
                     (LineDashStyle.Solid, "annotate.dash.solid"),
                     (LineDashStyle.Dashed, "annotate.dash.dashed"),
                     (LineDashStyle.Dotted, "annotate.dash.dotted"),
                 })
        {
            var b = OptionToggle(L10n.T(key), () => DashStyleChanged?.Invoke(dash));
            dashButtons[dash] = b;
            dashGroup.Children.Add(b);
        }

        // 打码组：马赛克 / 高斯模糊 / 骨架屏 / 纯色遮挡
        blurGroup.Children.Add(MutedLabel(L10n.T("annotate.blur.label")));
        foreach (var (blur, key) in new[]
                 {
                     (BlurStyle.Pixelated, "annotate.blur.pixelated"),
                     (BlurStyle.Gaussian, "annotate.blur.gaussian"),
                     (BlurStyle.Skeleton, "annotate.blur.skeleton"),
                     (BlurStyle.Solid, "annotate.blur.solid"),
                 })
        {
            var b = OptionToggle(L10n.T(key), () => BlurStyleChanged?.Invoke(blur));
            blurButtons[blur] = b;
            blurGroup.Children.Add(b);
        }

        panel.Children.Add(arrowGroup);
        panel.Children.Add(dashGroup);
        panel.Children.Add(blurGroup);

        root = new Border
        {
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Palette.Brush("Rs.WindowBg"),
            Visibility = Visibility.Collapsed,
            Child = panel,
        };
    }

    public void Sync(
        AnnotateOptionsMode mode,
        ArrowPathStyle arrowPath,
        ArrowBodyStyle arrowBody,
        bool arrowOutline,
        LineDashStyle dashStyle,
        BlurStyle blurStyle)
    {
        syncing = true;
        try
        {
            root.Visibility = mode == AnnotateOptionsMode.None ? Visibility.Collapsed : Visibility.Visible;
            var showArrow = mode == AnnotateOptionsMode.Arrow;
            var showDash = mode == AnnotateOptionsMode.Dash || (showArrow && arrowBody == ArrowBodyStyle.Classic);
            var showBlur = mode == AnnotateOptionsMode.Blur;

            arrowGroup.Visibility = showArrow ? Visibility.Visible : Visibility.Collapsed;
            arrowDashDivider.Visibility = showArrow && showDash ? Visibility.Visible : Visibility.Collapsed;
            dashGroup.Visibility = showDash ? Visibility.Visible : Visibility.Collapsed;
            blurGroup.Visibility = showBlur ? Visibility.Visible : Visibility.Collapsed;

            foreach (var (k, b) in pathButtons) b.IsChecked = k == arrowPath;
            foreach (var (k, b) in bodyButtons) b.IsChecked = k == arrowBody;
            outlineButton.IsChecked = arrowOutline;
            foreach (var (k, b) in dashButtons) b.IsChecked = k == dashStyle;
            foreach (var (k, b) in blurButtons) b.IsChecked = k == blurStyle;
        }
        finally
        {
            syncing = false;
        }
    }

    private ToggleButton OptionToggle(string label, Action onSelected)
    {
        var b = new ToggleButton
        {
            Content = label,
            Height = 26,
            Width = double.NaN,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(4, 0, 0, 0),
            Focusable = false,
            FontSize = 12,
            Style = (Style)Application.Current.Resources["Rs.ToolButton"],
        };
        if (onSelected != null)
        {
            b.Click += (_, _) =>
            {
                if (syncing) return;
                onSelected();
            };
        }
        return b;
    }

    private static TextBlock MutedLabel(string text) => new()
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Palette.Brush("Rs.TextMuted"),
        FontSize = 12,
        Margin = new Thickness(0, 0, 2, 0),
    };

    private static Border ThinDivider() => new()
    {
        Width = 1,
        Height = 18,
        Margin = new Thickness(10, 0, 10, 0),
        Background = Palette.Brush("Rs.Stroke"),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
