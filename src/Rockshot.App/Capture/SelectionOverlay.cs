/**
 * [INPUT]: 依赖 Capture/ScreenGrabber 的 ScreenImage 与 Monitors、Capture/WindowFinder、Infrastructure/Native、Infrastructure/L10n
 * [OUTPUT]: SelectionMode、SelectionResult、SelectionSession（RunAsync / ShowForInspection / Overlays）
 * [POS]: 区域截图、识别文字、取色共用的选区界面。显示冻结画面，拖动框选，单击吸附窗口，
 *        单击桌面取整个显示器。每个显示器一个窗口，避开混合 DPI 下单窗口跨屏的坐标错位；
 *        选区限制在按下鼠标的那个显示器内。十字虚线与放大镜均采用深浅双层对比绘制，保证纯白与纯黑背景皆清晰。
 *        全部坐标换算成虚拟屏物理像素再返回。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Rockshot.App.Infrastructure;

namespace Rockshot.App.Capture;

internal enum SelectionMode { Area, Text, PickColor }

/// <summary>Rect 为虚拟屏物理像素；Window 非空表示单击吸附了窗口；Color 只在取色模式有值。</summary>
internal sealed record SelectionResult(Int32Rect Rect, WindowCandidate? Window, Color? Color);

internal sealed class SelectionSession
{
    private readonly ScreenImage screen;
    private readonly IReadOnlyList<WindowCandidate> windows;
    private readonly SelectionMode mode;
    private readonly bool showMagnifier;
    private readonly TaskCompletionSource<SelectionResult?> done = new();
    private readonly List<SelectionOverlayWindow> overlays = [];

    /// <summary>正在拖动的显示器；其他显示器的覆盖窗不再响应悬停。</summary>
    internal SelectionOverlayWindow? DragOwner { get; set; }

    internal IReadOnlyList<SelectionOverlayWindow> Overlays => overlays;

    private SelectionSession(ScreenImage screen, IReadOnlyList<WindowCandidate> windows, SelectionMode mode, bool showMagnifier)
    {
        this.screen = screen;
        this.windows = windows;
        this.mode = mode;
        this.showMagnifier = showMagnifier;
    }

    public static Task<SelectionResult?> RunAsync(ScreenImage screen, IReadOnlyList<WindowCandidate> windows, SelectionMode mode, bool showMagnifier)
    {
        var session = new SelectionSession(screen, windows, mode, showMagnifier);
        session.Show();
        return session.done.Task;
    }

    /// <summary>自检用：打开覆盖窗后立即返回句柄，由调用方关闭。</summary>
    internal static SelectionSession ShowForInspection(ScreenImage screen, IReadOnlyList<WindowCandidate> windows)
    {
        var session = new SelectionSession(screen, windows, SelectionMode.Area, true);
        session.Show();
        return session;
    }

    private void Show()
    {
        var cursorMonitor = Monitors.AtCursor();
        foreach (var monitor in screen.Monitors)
        {
            var slice = screen.Crop(monitor.Bounds);
            if (slice is null) continue;
            var w = new SelectionOverlayWindow(this, monitor, slice, screen, windows, mode, showMagnifier);
            overlays.Add(w);
            w.Show();
        }
        var primary = overlays.FirstOrDefault(o => o.Monitor.Device == cursorMonitor.Device) ?? overlays.FirstOrDefault();
        primary?.Activate();
        primary?.Focus();
    }

    internal void Finish(SelectionResult? result)
    {
        foreach (var o in overlays) o.Close();
        overlays.Clear();
        done.TrySetResult(result);
    }

    internal void Cancel() => Finish(null);
    internal void RefreshOthers(SelectionOverlayWindow except)
    {
        foreach (var o in overlays)
            if (o != except) o.ClearHover();
    }
}

internal sealed class SelectionOverlayWindow : Window
{
    private const double DragThreshold = 4;
    private readonly SelectionSession session;
    private readonly ScreenImage screen;
    private readonly IReadOnlyList<WindowCandidate> windows;
    private readonly SelectionMode mode;
    private readonly Canvas root = new() { ClipToBounds = true };
    private readonly Path dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle frame = new() { Stroke = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), StrokeThickness = 1.5, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Border sizeLabel = MakeLabel(out _);
    private readonly Path crossGuidesShadow = MakeCrossGuidePath(shadow: true);
    private readonly Path crossGuidesLight = MakeCrossGuidePath(shadow: false);
    private readonly Canvas pointerReticle = MakePointerReticle();
    private readonly Magnifier magnifier;
    private readonly Border hint;
    private readonly bool wantsMagnifier;
    private IntPtr hwnd;

    public MonitorInfo Monitor { get; }

    private Point? dragStart;      // 物理像素，虚拟屏坐标
    private Int32Rect? selection;  // 物理像素，虚拟屏坐标
    private WindowCandidate? hovered;
    private bool dragging;
    private bool pointerActive;
    private bool seededCursor;

    public SelectionOverlayWindow(SelectionSession session, MonitorInfo monitor, BitmapSource slice, ScreenImage screen,
        IReadOnlyList<WindowCandidate> windows, SelectionMode mode, bool showMagnifier)
    {
        this.session = session;
        this.screen = screen;
        this.windows = windows;
        this.mode = mode;
        wantsMagnifier = showMagnifier || mode == SelectionMode.PickColor;
        Monitor = monitor;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        ShowActivated = false;
        Cursor = Cursors.None;
        // 先放到目标显示器附近；SourceInitialized 里按物理像素精确摆放
        Left = monitor.Bounds.X;
        Top = monitor.Bounds.Y;
        Width = 200;
        Height = 200;

        var image = new Image { Source = slice, Stretch = Stretch.Fill, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        root.Children.Add(image);
        root.Children.Add(dim);
        Panel.SetZIndex(crossGuidesShadow, 5);
        Panel.SetZIndex(crossGuidesLight, 5);
        root.Children.Add(crossGuidesShadow);
        root.Children.Add(crossGuidesLight);
        root.Children.Add(frame);
        Panel.SetZIndex(sizeLabel, 30);
        root.Children.Add(sizeLabel);
        magnifier = new Magnifier(screen) { Visibility = Visibility.Collapsed };
        Panel.SetZIndex(magnifier, 20);
        root.Children.Add(magnifier);
        hint = MakeHint(mode);
        Panel.SetZIndex(hint, 40);
        root.Children.Add(hint);
        Panel.SetZIndex(pointerReticle, 1000);
        root.Children.Add(pointerReticle);
        Content = root;

        root.SizeChanged += (_, _) =>
        {
            image.Width = root.ActualWidth;
            image.Height = root.ActualHeight;
            Canvas.SetLeft(hint, (root.ActualWidth - hint.ActualWidth) / 2);
            Canvas.SetTop(hint, 24);
            UpdateDim();
            SeedCursorIfNeeded();
        };
        hint.SizeChanged += (_, _) => Canvas.SetLeft(hint, (root.ActualWidth - hint.ActualWidth) / 2);

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Native.SetToolWindow(hwnd, noActivate: false);
            Place();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        Loaded += (_, _) =>
        {
            Place();
            SeedCursorIfNeeded();
        };
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        MouseRightButtonUp += (_, _) => session.Cancel();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) session.Cancel();
        };
        MouseEnter += (_, _) => Activate();
    }

    private void Place() =>
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, Monitor.Bounds.X, Monitor.Bounds.Y, Monitor.Bounds.Width, Monitor.Bounds.Height,
            Native.SWP_SHOWWINDOW);

    // ------------------------------------------------------------
    // 坐标：DIP（本窗口）⇄ 物理像素（虚拟屏）
    // ------------------------------------------------------------

    private double Scale => root.ActualWidth > 0 ? Monitor.Bounds.Width / root.ActualWidth : 1;

    private Point ToScreen(Point dip) =>
        new(Monitor.Bounds.X + dip.X * Scale, Monitor.Bounds.Y + dip.Y * Scale);

    private Rect ToDip(Int32Rect r) =>
        new((r.X - Monitor.Bounds.X) / Scale, (r.Y - Monitor.Bounds.Y) / Scale, r.Width / Scale, r.Height / Scale);

    // ------------------------------------------------------------
    // 鼠标
    // ------------------------------------------------------------

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = ToScreen(e.GetPosition(root));
        dragging = false;
        session.DragOwner = this;
        session.RefreshOthers(this);
        CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (session.DragOwner is not null && session.DragOwner != this) return;
        session.RefreshOthers(this);

        var dip = e.GetPosition(root);
        var p = ToScreen(dip);
        var clampedX = Math.Clamp(p.X, Monitor.Bounds.X, Monitor.Bounds.X + Monitor.Bounds.Width - 1);
        var clampedY = Math.Clamp(p.Y, Monitor.Bounds.Y, Monitor.Bounds.Y + Monitor.Bounds.Height - 1);
        var clampedDip = new Point(
            Math.Clamp(dip.X, 0, Math.Max(0, root.ActualWidth - 1)),
            Math.Clamp(dip.Y, 0, Math.Max(0, root.ActualHeight - 1)));

        pointerActive = true;
        UpdateCrosshair(clampedDip);
        UpdateMagnifier((int)clampedX, (int)clampedY, clampedDip);

        if (dragStart is { } start && e.LeftButton == MouseButtonState.Pressed && mode != SelectionMode.PickColor)
        {
            if (!dragging && (Math.Abs(p.X - start.X) > DragThreshold || Math.Abs(p.Y - start.Y) > DragThreshold)) dragging = true;
            if (dragging)
            {
                hovered = null;
                var x1 = Math.Clamp(Math.Min(start.X, p.X), Monitor.Bounds.X, Monitor.Bounds.X + Monitor.Bounds.Width);
                var y1 = Math.Clamp(Math.Min(start.Y, p.Y), Monitor.Bounds.Y, Monitor.Bounds.Y + Monitor.Bounds.Height);
                var x2 = Math.Clamp(Math.Max(start.X, p.X), Monitor.Bounds.X, Monitor.Bounds.X + Monitor.Bounds.Width);
                var y2 = Math.Clamp(Math.Max(start.Y, p.Y), Monitor.Bounds.Y, Monitor.Bounds.Y + Monitor.Bounds.Height);
                selection = new Int32Rect((int)x1, (int)y1, Math.Max(1, (int)(x2 - x1)), Math.Max(1, (int)(y2 - y1)));
                UpdateDim();
                return;
            }
        }

        if (mode == SelectionMode.PickColor) return;
        // 悬停：吸附鼠标下最上层的窗口；没有窗口时为整个显示器
        hovered = windows.FirstOrDefault(w => Monitors.Contains(w.Bounds, (int)clampedX, (int)clampedY));
        selection = hovered is not null ? Monitors.Intersect(hovered.Bounds, Monitor.Bounds) : null;
        UpdateDim();
    }

    private void SeedCursorIfNeeded()
    {
        if (seededCursor || root.ActualWidth <= 0 || root.ActualHeight <= 0) return;
        Native.GetCursorPos(out var pt);
        if (!Monitors.Contains(Monitor.Bounds, pt.X, pt.Y)) return;
        seededCursor = true;
        InspectAtScreenPoint(pt.X, pt.Y);
    }

    /// <summary>按虚拟屏物理像素位置刷新本窗口的十字虚线、放大镜与悬停窗口（用于初始光标预热与自检）。</summary>
    internal void InspectAtScreenPoint(int screenX, int screenY)
    {
        if (root.ActualWidth <= 0 || root.ActualHeight <= 0) return;
        var clampedX = Math.Clamp(screenX, Monitor.Bounds.X, Monitor.Bounds.X + Monitor.Bounds.Width - 1);
        var clampedY = Math.Clamp(screenY, Monitor.Bounds.Y, Monitor.Bounds.Y + Monitor.Bounds.Height - 1);
        var dip = new Point((clampedX - Monitor.Bounds.X) / Scale, (clampedY - Monitor.Bounds.Y) / Scale);

        pointerActive = true;
        UpdateCrosshair(dip);
        UpdateMagnifier(clampedX, clampedY, dip);

        if (mode != SelectionMode.PickColor && !dragging)
        {
            hovered = windows.FirstOrDefault(w => Monitors.Contains(w.Bounds, clampedX, clampedY));
            selection = hovered is not null ? Monitors.Intersect(hovered.Bounds, Monitor.Bounds) : null;
            UpdateDim();
        }
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        var p = ToScreen(e.GetPosition(root));
        if (mode == SelectionMode.PickColor)
        {
            var color = screen.PixelAt((int)p.X, (int)p.Y);
            session.Finish(new SelectionResult(new Int32Rect((int)p.X, (int)p.Y, 1, 1), null, color));
            return;
        }
        if (dragging && selection is { } rect && rect.Width >= 2 && rect.Height >= 2)
        {
            session.Finish(new SelectionResult(rect, null, null));
            return;
        }
        if (hovered is not null && selection is { } snapped && !snapped.IsEmpty)
        {
            session.Finish(new SelectionResult(snapped, hovered, null));
            return;
        }
        // 单击桌面：整个显示器
        session.Finish(new SelectionResult(Monitor.Bounds, null, null));
    }

    internal void ClearHover()
    {
        if (!pointerActive && hovered is null && selection is null) return;
        pointerActive = false;
        hovered = null;
        selection = null;
        SetCrosshairVisible(false);
        magnifier.Visibility = Visibility.Collapsed;
        UpdateDim();
    }

    // ------------------------------------------------------------
    // 绘制
    // ------------------------------------------------------------

    private void UpdateDim()
    {
        var full = new RectangleGeometry(new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        if (selection is not { } sel || sel.IsEmpty)
        {
            dim.Data = full;
            frame.Visibility = Visibility.Collapsed;
            sizeLabel.Visibility = Visibility.Collapsed;
            return;
        }
        var r = ToDip(sel);
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(full);
        group.Children.Add(new RectangleGeometry(r));
        dim.Data = group;

        frame.Visibility = Visibility.Visible;
        frame.Width = r.Width;
        frame.Height = r.Height;
        Canvas.SetLeft(frame, r.X);
        Canvas.SetTop(frame, r.Y);

        sizeLabel.Visibility = Visibility.Visible;
        ((TextBlock)sizeLabel.Child).Text = $"{sel.Width} × {sel.Height}";
        sizeLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var labelY = r.Y - sizeLabel.DesiredSize.Height - 6;
        if (labelY < 4) labelY = r.Y + 6;
        Canvas.SetLeft(sizeLabel, Math.Max(4, r.X));
        Canvas.SetTop(sizeLabel, labelY);
    }

    private void UpdateCrosshair(Point dip)
    {
        var x = Math.Round(dip.X) + 0.5;
        var y = Math.Round(dip.Y) + 0.5;

        Canvas.SetLeft(pointerReticle, x - 17);
        Canvas.SetTop(pointerReticle, y - 17);
        pointerReticle.Visibility = Visibility.Visible;

        // 拖拽选区时隐藏全屏参考线（选框边线接管对齐），悬停时保持无闪烁连续双对比细线并在光标周围留 ±18 DIP 呼吸空窗
        if (dragging)
        {
            crossGuidesShadow.Visibility = Visibility.Collapsed;
            crossGuidesLight.Visibility = Visibility.Collapsed;
            return;
        }

        // 像素对齐并排双对比连续细线：暗衬底 2 DIP 覆盖 [pos, pos+2]，亮白芯 1 DIP 覆盖 [pos, pos+1]，
        // 在 1×/HiDPI 纯白底上稳稳露出 1px 锐利深灰线（绝不被白芯冲淡），纯黑底上露出 1px 亮白线，且在光标周围留 ±18 DIP 呼吸空窗
        var shadowGeom = BuildGuideGeometry(Math.Round(dip.X) + 1.0, Math.Round(dip.Y) + 1.0, root.ActualWidth, root.ActualHeight, gap: 18.0);
        var lightGeom = BuildGuideGeometry(Math.Round(dip.X) + 0.5, Math.Round(dip.Y) + 0.5, root.ActualWidth, root.ActualHeight, gap: 18.0);
        crossGuidesShadow.Data = shadowGeom;
        crossGuidesLight.Data = lightGeom;
        crossGuidesShadow.Visibility = Visibility.Visible;
        crossGuidesLight.Visibility = Visibility.Visible;
    }

    private static StreamGeometry BuildGuideGeometry(double x, double y, double w, double h, double gap)
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            if (x - gap > 0)
            {
                ctx.BeginFigure(new Point(0, y), false, false);
                ctx.LineTo(new Point(x - gap, y), true, false);
            }
            if (x + gap < w)
            {
                ctx.BeginFigure(new Point(x + gap, y), false, false);
                ctx.LineTo(new Point(w, y), true, false);
            }
            if (y - gap > 0)
            {
                ctx.BeginFigure(new Point(x, 0), false, false);
                ctx.LineTo(new Point(x, y - gap), true, false);
            }
            if (y + gap < h)
            {
                ctx.BeginFigure(new Point(x, y + gap), false, false);
                ctx.LineTo(new Point(x, h), true, false);
            }
        }
        geom.Freeze();
        return geom;
    }

    private void SetCrosshairVisible(bool visible)
    {
        var v = visible ? Visibility.Visible : Visibility.Collapsed;
        crossGuidesShadow.Visibility = v;
        crossGuidesLight.Visibility = v;
        pointerReticle.Visibility = v;
    }

    private void UpdateMagnifier(int screenX, int screenY, Point dip)
    {
        if (!wantsMagnifier) return;
        magnifier.Visibility = Visibility.Visible;
        magnifier.Update(screenX, screenY, dip, new Size(root.ActualWidth, root.ActualHeight));
    }

    private static Path MakeCrossGuidePath(bool shadow) => new()
    {
        Stroke = shadow
            ? new SolidColorBrush(Color.FromArgb(0x78, 0x00, 0x00, 0x00))
            : new SolidColorBrush(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF)),
        StrokeThickness = shadow ? 2.0 : 1.0,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    /// <summary>手术刀级双对比度镂空十字准星（2.4 DIP 黑外框 + 1.0 DIP 白内芯 + 8 DIP 镂空靶环），纯白/纯黑底均 0.05 秒锁定。</summary>
    private static Canvas MakePointerReticle()
    {
        const double center = 17.0;
        const double ringRadius = 4.0;
        const double armInner = 4.0;
        const double armOuter = 14.5;
        const double haloExtra = 0.6;

        static Path MakeArms(double inner, double outer, double thickness, Color color)
        {
            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                ctx.BeginFigure(new Point(center, center - outer), false, false);
                ctx.LineTo(new Point(center, center - inner), true, false);
                ctx.BeginFigure(new Point(center, center + inner), false, false);
                ctx.LineTo(new Point(center, center + outer), true, false);
                ctx.BeginFigure(new Point(center - outer, center), false, false);
                ctx.LineTo(new Point(center - inner, center), true, false);
                ctx.BeginFigure(new Point(center + inner, center), false, false);
                ctx.LineTo(new Point(center + outer, center), true, false);
            }
            geom.Freeze();
            return new Path
            {
                Data = geom,
                Stroke = new SolidColorBrush(color),
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Flat,
                StrokeEndLineCap = PenLineCap.Flat,
                IsHitTestVisible = false,
            };
        }

        static Ellipse MakeRing(double thickness, Color color)
        {
            var diameter = ringRadius * 2;
            var ring = new Ellipse
            {
                Width = diameter,
                Height = diameter,
                Stroke = new SolidColorBrush(color),
                StrokeThickness = thickness,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(ring, center - ringRadius);
            Canvas.SetTop(ring, center - ringRadius);
            return ring;
        }

        var canvas = new Canvas
        {
            Width = 34,
            Height = 34,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        canvas.Children.Add(MakeArms(armInner - haloExtra, armOuter + haloExtra, 2.4, Color.FromArgb(0xE0, 0x00, 0x00, 0x00)));
        canvas.Children.Add(MakeRing(2.0, Color.FromArgb(0xB8, 0x00, 0x00, 0x00)));
        canvas.Children.Add(MakeArms(armInner, armOuter, 1.0, Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF)));
        canvas.Children.Add(MakeRing(0.85, Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF)));
        return canvas;
    }

    private static Border MakeLabel(out TextBlock text)
    {
        text = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontFamily = new FontFamily("Segoe UI") };
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x11, 0x18, 0x27)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Child = text,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
    }

    private static Border MakeHint(SelectionMode mode)
    {
        var key = mode switch
        {
            SelectionMode.Text => "overlay.hint.text",
            SelectionMode.PickColor => "overlay.hint.color",
            _ => "overlay.hint.area",
        };
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x11, 0x18, 0x27)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6, 12, 6),
            IsHitTestVisible = false,
            Child = new TextBlock { Text = L10n.T(key), Foreground = Brushes.White, FontSize = 13, FontFamily = new FontFamily("Segoe UI") },
        };
    }
}

/// <summary>放大镜：17×17 物理像素放大 8 倍，含淡像素网格、双层准星与中心像素框，下方显示坐标、色块与 HEX。</summary>
internal sealed class Magnifier : Border
{
    private const int Span = 17;
    private const int Zoom = 8;
    private const int PreviewSize = Span * Zoom;

    private readonly ScreenImage screen;
    private readonly Image image = new() { Width = PreviewSize, Height = PreviewSize, Stretch = Stretch.Fill };
    private readonly SolidColorBrush swatchBrush = new(Colors.Black);
    private readonly SolidColorBrush centerOuterStroke = new(Color.FromArgb(0xBF, 0x00, 0x00, 0x00));
    private readonly SolidColorBrush centerInnerStroke = new(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
    private readonly TextBlock coordText = new()
    {
        Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
        FontSize = 11,
        FontFamily = new FontFamily("Consolas"),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock hexText = new()
    {
        Foreground = Brushes.White,
        FontSize = 11,
        FontFamily = new FontFamily("Consolas"),
        VerticalAlignment = VerticalAlignment.Center,
    };

    public Magnifier(ScreenImage screen)
    {
        this.screen = screen;
        IsHitTestVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x11, 0x18, 0x27));
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(6);
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);

        var grid = new Grid { Width = PreviewSize, Height = PreviewSize };
        grid.Children.Add(image);
        grid.Children.Add(MakePixelGrid());
        grid.Children.Add(MakeReticle(shadow: true));
        grid.Children.Add(MakeReticle(shadow: false));
        // 像素外侧亮度自适应双层无色相空心框：纯白/纯黑/高饱和纯色均清晰，且 100% 保留中心像素原色不遮挡
        grid.Children.Add(new Rectangle
        {
            Width = Zoom + 4,
            Height = Zoom + 4,
            Stroke = centerOuterStroke,
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        grid.Children.Add(new Rectangle
        {
            Width = Zoom + 2,
            Height = Zoom + 2,
            Stroke = centerInnerStroke,
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var previewFrame = new Border
        {
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37)),
            Child = grid,
        };

        var colorGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        colorGroup.Children.Add(new Border
        {
            Width = 11,
            Height = 11,
            CornerRadius = new CornerRadius(2.5),
            Background = swatchBrush,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        colorGroup.Children.Add(hexText);

        var infoRow = new Grid { Width = PreviewSize, Margin = new Thickness(0, 5, 0, 0) };
        infoRow.Children.Add(coordText);
        infoRow.Children.Add(colorGroup);

        var stack = new StackPanel();
        stack.Children.Add(previewFrame);
        stack.Children.Add(infoRow);
        Child = stack;
    }

    public void Update(int x, int y, Point dip, Size area)
    {
        if (Visibility != Visibility.Visible) return;
        var half = Span / 2;
        image.Source = SamplePatch(x - half, y - half);
        var c = screen.PixelAt(x, y);
        swatchBrush.Color = c;
        var isLight = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B >= 160;
        centerInnerStroke.Color = isLight
            ? Color.FromArgb(0xD1, 0x00, 0x00, 0x00)
            : Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF);
        centerOuterStroke.Color = isLight
            ? Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xBF, 0x00, 0x00, 0x00);
        coordText.Text = $"{x}, {y}";
        hexText.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        // 默认放在光标右下；靠边时翻到另一侧，并钳在显示器内
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = DesiredSize.Width;
        var h = DesiredSize.Height;
        var left = dip.X + 24 + w > area.Width ? dip.X - 24 - w : dip.X + 24;
        var top = dip.Y + 24 + h > area.Height ? dip.Y - 24 - h : dip.Y + 24;
        Canvas.SetLeft(this, Math.Clamp(left, 0, Math.Max(0, area.Width - w)));
        Canvas.SetTop(this, Math.Clamp(top, 0, Math.Max(0, area.Height - h)));
    }

    /// <summary>采样 Span×Span 像素块；光标贴近屏幕边缘时补齐暗色底，避免预览整个变空。</summary>
    private BitmapSource? SamplePatch(int srcX, int srcY)
    {
        var req = new Int32Rect(srcX, srcY, Span, Span);
        if (screen.Crop(req) is not { } crop) return null;
        if (crop.PixelWidth == Span && crop.PixelHeight == Span) return crop;

        var clipped = Monitors.Intersect(req, screen.Bounds);
        var stride = Span * 4;
        var canvas = new byte[stride * Span];
        for (var i = 0; i < canvas.Length; i += 4)
        {
            canvas[i] = 0x37;     // B (#1F2937)
            canvas[i + 1] = 0x29; // G
            canvas[i + 2] = 0x1F; // R
            canvas[i + 3] = 0xFF; // A
        }

        var cropStride = crop.PixelWidth * 4;
        var cropPixels = new byte[cropStride * crop.PixelHeight];
        crop.CopyPixels(cropPixels, cropStride, 0);

        var offsetX = clipped.X - req.X;
        var offsetY = clipped.Y - req.Y;
        for (var row = 0; row < crop.PixelHeight; row++)
        {
            Buffer.BlockCopy(
                cropPixels, row * cropStride,
                canvas, (offsetY + row) * stride + offsetX * 4,
                cropStride);
        }

        var padded = BitmapSource.Create(Span, Span, 96, 96, PixelFormats.Bgra32, null, canvas, stride);
        padded.Freeze();
        return padded;
    }

    /// <summary>中性灰淡像素网格：纯白底呈浅灰、纯黑底呈暗灰，纯色区域不再是一片空白。</summary>
    private static Path MakePixelGrid()
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            for (var i = 1; i < Span; i++)
            {
                var pos = i * Zoom + 0.5;
                ctx.BeginFigure(new Point(pos, 0), false, false);
                ctx.LineTo(new Point(pos, PreviewSize), true, false);
                ctx.BeginFigure(new Point(0, pos), false, false);
                ctx.LineTo(new Point(PreviewSize, pos), true, false);
            }
        }
        geom.Freeze();
        return new Path
        {
            Data = geom,
            Stroke = new SolidColorBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80)),
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };
    }

    /// <summary>围绕外层中心像素框留出 3 DIP 呼吸间隙的极克制双对比细引导线，不抢主光标视觉焦点。</summary>
    private static Path MakeReticle(bool shadow)
    {
        const double halfStart = (Span / 2) * Zoom - 5;
        const double halfEnd = (Span / 2 + 1) * Zoom + 5;
        var axis = (Span / 2) * Zoom + 4.0;

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(0, axis), false, false);
            ctx.LineTo(new Point(halfStart, axis), true, false);
            ctx.BeginFigure(new Point(halfEnd, axis), false, false);
            ctx.LineTo(new Point(PreviewSize, axis), true, false);
            ctx.BeginFigure(new Point(axis, 0), false, false);
            ctx.LineTo(new Point(axis, halfStart), true, false);
            ctx.BeginFigure(new Point(axis, halfEnd), false, false);
            ctx.LineTo(new Point(axis, PreviewSize), true, false);
        }
        geom.Freeze();
        return new Path
        {
            Data = geom,
            Stroke = shadow
                ? new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00))
                : new SolidColorBrush(Color.FromArgb(0x6B, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = shadow ? 1.25 : 0.6,
            IsHitTestVisible = false,
        };
    }
}
