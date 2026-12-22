/**
 * [INPUT]: 依赖 Rockshot.Core.Pin（PinLoupe 网格阈值、PinHud 时长）、Infrastructure/L10n
 * [OUTPUT]: PixelGridLayer（高倍时按图像像素画网格）、PinHudPill（顶部玻璃胶囊提示）、PinUnlockPill（穿透模式右上角的解锁药丸）
 * [POS]: 超级钉图的视觉配件，只画不管状态。PinWindow 决定何时显示、显示什么。
 *        网格只在可见区域内画线，最多几百条；线用黑白双色叠画，深浅底图上都看得见。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Pin;

namespace Rockshot.App.Pin;

/// <summary>按图像像素画网格。ImageRect 是图像在本层坐标里的显示框，PixelWidth/Height 是图像真实像素。</summary>
internal sealed class PixelGridLayer : FrameworkElement
{
    private static readonly Pen Dark = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 1));
    private static readonly Pen Light = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 1));

    public Rect ImageRect { get; private set; }
    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }
    public bool IsGridVisible { get; private set; }

    public PixelGridLayer() => IsHitTestVisible = false;

    public void Update(Rect imageRect, int pixelWidth, int pixelHeight, bool visible)
    {
        ImageRect = imageRect;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        IsGridVisible = visible;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!IsGridVisible || PixelWidth <= 0 || PixelHeight <= 0) return;
        var cellX = ImageRect.Width / PixelWidth;
        var cellY = ImageRect.Height / PixelHeight;
        var view = new Rect(RenderSize);
        var visible = Rect.Intersect(view, ImageRect);
        if (visible.IsEmpty) return;
        var first = (int)Math.Floor((visible.Left - ImageRect.Left) / cellX);
        var last = (int)Math.Ceiling((visible.Right - ImageRect.Left) / cellX);
        for (var i = Math.Max(1, first); i <= Math.Min(PixelWidth - 1, last); i++)
            Line(dc, new Point(ImageRect.Left + i * cellX, visible.Top), new Point(ImageRect.Left + i * cellX, visible.Bottom));
        first = (int)Math.Floor((visible.Top - ImageRect.Top) / cellY);
        last = (int)Math.Ceiling((visible.Bottom - ImageRect.Top) / cellY);
        for (var j = Math.Max(1, first); j <= Math.Min(PixelHeight - 1, last); j++)
            Line(dc, new Point(visible.Left, ImageRect.Top + j * cellY), new Point(visible.Right, ImageRect.Top + j * cellY));
    }

    private static void Line(DrawingContext dc, Point a, Point b)
    {
        // 对齐到半像素，1 像素线不发虚
        a = new Point(Math.Round(a.X) + 0.5, Math.Round(a.Y) + 0.5);
        b = new Point(Math.Round(b.X) + 0.5, Math.Round(b.Y) + 0.5);
        dc.DrawLine(Dark, a, b);
        dc.DrawLine(Light, new Point(a.X + 1, a.Y + 1), new Point(b.X + 1, b.Y + 1));
    }

    private static Pen Frozen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }
}

/// <summary>钉图顶部居中的玻璃胶囊：透明度、缩放倍率、识别中、已复制几行。</summary>
internal sealed class PinHudPill : Border
{
    private readonly TextBlock text = new() { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly DispatcherTimer timer = new();

    public PinHudPill()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x18, 0x18, 0x1B));
        CornerRadius = new CornerRadius(12);
        Padding = new Thickness(12, 4, 12, 4);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(0, 0, 0, 10);
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        Child = text;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Visibility = Visibility.Collapsed;
        };
    }

    public string Text => text.Text;

    public void Show(PinHud hud)
    {
        text.Text = hud.Kind switch
        {
            PinHudKind.Opacity => string.Format(L10n.T(hud.Flag ? "pin.hud.ghostOpacity" : "pin.hud.opacity"), hud.Value),
            PinHudKind.Zoom => string.Format(L10n.T(hud.Flag ? "pin.hud.pixelZoom" : "pin.hud.zoom"), hud.Value),
            PinHudKind.Recognizing => L10n.T("pin.hud.recognizing"),
            PinHudKind.CopiedText => string.Format(L10n.T("pin.hud.copiedText"), hud.Value),
            PinHudKind.Beautify => L10n.T(hud.Flag ? "pin.hud.beautifyOn" : "pin.hud.beautifyOff"),
            PinHudKind.Annotated => L10n.T("pin.hud.annotated"),
            _ => L10n.T("pin.hud.noText"),
        };
        Visibility = Visibility.Visible;
        timer.Stop();
        if (hud.Duration is { } d)
        {
            timer.Interval = d;
            timer.Start();
        }
    }

    public void Hide()
    {
        timer.Stop();
        Visibility = Visibility.Collapsed;
    }
}

/// <summary>穿透模式右上角的解锁药丸。指针进入热区时窗口不再穿透，药丸可点。</summary>
internal sealed class PinUnlockPill : Border
{
    public PinUnlockPill(Action onUnlock)
    {
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x25, 0x63, 0xEB));
        CornerRadius = new CornerRadius(11);
        Padding = new Thickness(9, 3, 10, 3);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, PinGhostMetrics.PillInset, PinGhostMetrics.PillInset, 0);
        Cursor = System.Windows.Input.Cursors.Hand;
        ToolTip = L10n.T("pin.unlockTip");
        Visibility = Visibility.Collapsed;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11,
            Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0),
        });
        row.Children.Add(new TextBlock { Text = L10n.T("pin.unlock"), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold });
        Child = row;
        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            onUnlock();
        };
    }
}

/// <summary>悬停浮现的顶部移动控制条：按钉图尺寸自动切换 Full / Compact / Micro 三档密度。</summary>
internal sealed class PinMoveControlBar : Grid
{
    private readonly Border bar;
    private readonly StackPanel row;
    private readonly Button closeBtn;
    private readonly FrameworkElement grip;
    private readonly Button zoomBtn;
    private readonly Button annotateBtn;
    private readonly Button translateBtn;
    private readonly Button beautifyBtn;
    private readonly Button shelfBtn;
    private readonly Button microCloseBtn;
    private PinChromeDensity density = PinChromeDensity.Full;

    public PinMoveControlBar(Action onDragStart, Action onClose, Action onResetZoom, Action onAnnotate, Action onTranslate, Action onToggleBeautify, Action onCollapse)
    {
        VerticalAlignment = VerticalAlignment.Top;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Visibility = Visibility.Collapsed;

        closeBtn = MakeMiniButton("✕", onClose);
        grip = MakeGrip(onDragStart);
        zoomBtn = MakePillButton("100%", onResetZoom);
        annotateBtn = MakeMiniButton("✎", onAnnotate);
        annotateBtn.ToolTip = L10n.T("pin.annotate");
        translateBtn = MakeMiniButton("译", onTranslate);
        beautifyBtn = MakeMiniButton("▣", onToggleBeautify);
        shelfBtn = MakeMiniButton("⇥", onCollapse);

        row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(closeBtn);
        row.Children.Add(grip);
        row.Children.Add(zoomBtn);
        row.Children.Add(annotateBtn);
        row.Children.Add(translateBtn);
        row.Children.Add(beautifyBtn);
        row.Children.Add(shelfBtn);

        bar = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x18, 0x18, 0x1B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(4, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 0, 0),
            Cursor = Cursors.Hand,
            Child = row,
        };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInsideButton(d)) return;
            e.Handled = true;
            onDragStart();
        };

        microCloseBtn = MakeMiniButton("✕", onClose);
        microCloseBtn.Width = 18;
        microCloseBtn.Height = 18;
        microCloseBtn.FontSize = 9;
        microCloseBtn.HorizontalAlignment = HorizontalAlignment.Left;
        microCloseBtn.VerticalAlignment = VerticalAlignment.Top;
        microCloseBtn.Margin = new Thickness(4, 4, 0, 0);
        microCloseBtn.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x18, 0x18, 0x1B));

        Children.Add(bar);
        Children.Add(microCloseBtn);
    }

    public void SetHovered(bool isHovered, bool isGhost, bool isAnnotating = false)
    {
        Visibility = isHovered && !isGhost && !isAnnotating ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateLayout(double viewportWidth, double viewportHeight, int zoomPercent, bool isBeautified)
    {
        density = PinChromeLayout.Resolve(viewportWidth, viewportHeight);
        zoomBtn.Content = $"{zoomPercent}%";
        beautifyBtn.Foreground = isBeautified ? new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)) : Brushes.White;

        if (density == PinChromeDensity.Micro)
        {
            bar.Visibility = Visibility.Collapsed;
            microCloseBtn.Visibility = Visibility.Visible;
            return;
        }

        microCloseBtn.Visibility = Visibility.Collapsed;
        bar.Visibility = Visibility.Visible;
        var compact = density == PinChromeDensity.Compact;
        bar.Margin = new Thickness(0, compact ? 5 : 8, 0, 0);
        closeBtn.Width = closeBtn.Height = compact ? 20 : 22;
        zoomBtn.FontSize = compact ? 10.5 : 11.5;
        annotateBtn.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        translateBtn.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        beautifyBtn.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        shelfBtn.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool IsInsideButton(DependencyObject source)
    {
        DependencyObject? cur = source;
        while (cur is not null)
        {
            if (cur is Button) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private static FrameworkElement MakeGrip(Action onDragStart)
    {
        var panel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
        };
        for (var i = 0; i < 2; i++)
        {
            panel.Children.Add(new Rectangle
            {
                Width = 14,
                Height = 1.5,
                RadiusX = 0.75,
                RadiusY = 0.75,
                Fill = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 1.2, 0, 1.2),
            });
        }
        panel.MouseLeftButtonDown += (_, e) => { e.Handled = true; onDragStart(); };
        return panel;
    }

    private static Button MakeMiniButton(string glyph, Action onClick)
    {
        var btn = new Button
        {
            Content = glyph,
            Width = 22,
            Height = 22,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button MakePillButton(string text, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 1, 6, 1),
            Cursor = Cursors.Hand,
            Focusable = false,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
