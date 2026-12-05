/**
 * [INPUT]: 依赖 Capture/ScreenGrabber 的 ScreenImage 与 Monitors、Capture/WindowFinder、Infrastructure/Native、Infrastructure/L10n
 * [OUTPUT]: SelectionMode、SelectionResult、SelectionSession.RunAsync（每个显示器一个覆盖窗）
 * [POS]: 区域截图、识别文字、取色共用的选区界面。显示冻结画面，拖动框选，单击吸附窗口，
 *        单击桌面取整个显示器。每个显示器一个窗口，避开混合 DPI 下单窗口跨屏的坐标错位；
 *        选区限制在按下鼠标的那个显示器内。全部坐标换算成虚拟屏物理像素再返回。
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
    private readonly Line crossH = MakeCrossLine();
    private readonly Line crossV = MakeCrossLine();
    private readonly Magnifier magnifier;
    private readonly Border hint;
    private IntPtr hwnd;

    public MonitorInfo Monitor { get; }

    private Point? dragStart;      // 物理像素，虚拟屏坐标
    private Int32Rect? selection;  // 物理像素，虚拟屏坐标
    private WindowCandidate? hovered;
    private bool dragging;

    public SelectionOverlayWindow(SelectionSession session, MonitorInfo monitor, BitmapSource slice, ScreenImage screen,
        IReadOnlyList<WindowCandidate> windows, SelectionMode mode, bool showMagnifier)
    {
        this.session = session;
        this.screen = screen;
        this.windows = windows;
        this.mode = mode;
        Monitor = monitor;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        ShowActivated = false;
        Cursor = Cursors.Cross;
        // 先放到目标显示器附近；SourceInitialized 里按物理像素精确摆放
        Left = monitor.Bounds.X;
        Top = monitor.Bounds.Y;
        Width = 200;
        Height = 200;

        var image = new Image { Source = slice, Stretch = Stretch.Fill, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        root.Children.Add(image);
        root.Children.Add(dim);
        root.Children.Add(crossH);
        root.Children.Add(crossV);
        root.Children.Add(frame);
        root.Children.Add(sizeLabel);
        magnifier = new Magnifier(screen) { Visibility = showMagnifier || mode == SelectionMode.PickColor ? Visibility.Visible : Visibility.Collapsed };
        root.Children.Add(magnifier);
        hint = MakeHint(mode);
        root.Children.Add(hint);
        Content = root;

        root.SizeChanged += (_, _) =>
        {
            image.Width = root.ActualWidth;
            image.Height = root.ActualHeight;
            Canvas.SetLeft(hint, (root.ActualWidth - hint.ActualWidth) / 2);
            Canvas.SetTop(hint, 24);
            UpdateDim();
        };
        hint.SizeChanged += (_, _) => Canvas.SetLeft(hint, (root.ActualWidth - hint.ActualWidth) / 2);

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Native.SetToolWindow(hwnd, noActivate: false);
            Place();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        Loaded += (_, _) => Place();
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
        var dip = e.GetPosition(root);
        var p = ToScreen(dip);
        UpdateCrosshair(dip);
        magnifier.Update((int)p.X, (int)p.Y, dip, root.RenderSize);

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

        if (session.DragOwner is not null && session.DragOwner != this) return;
        if (mode == SelectionMode.PickColor) return;
        // 悬停：吸附鼠标下最上层的窗口；没有窗口时为整个显示器
        hovered = windows.FirstOrDefault(w => Monitors.Contains(w.Bounds, (int)p.X, (int)p.Y));
        selection = hovered is not null ? Monitors.Intersect(hovered.Bounds, Monitor.Bounds) : null;
        UpdateDim();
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
        hovered = null;
        selection = null;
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
        var show = !dragging;
        crossH.Visibility = crossV.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        crossH.X1 = 0; crossH.X2 = root.ActualWidth; crossH.Y1 = crossH.Y2 = Math.Round(dip.Y) + 0.5;
        crossV.Y1 = 0; crossV.Y2 = root.ActualHeight; crossV.X1 = crossV.X2 = Math.Round(dip.X) + 0.5;
    }

    private static Line MakeCrossLine() => new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)),
        StrokeThickness = 1,
        StrokeDashArray = [4, 4],
        IsHitTestVisible = false,
    };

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

/// <summary>放大镜：15×15 物理像素放大 8 倍，中心像素描边，下方显示坐标与 HEX。</summary>
internal sealed class Magnifier : Border
{
    private const int Span = 15;
    private const int Zoom = 8;
    private readonly ScreenImage screen;
    private readonly Image image = new() { Width = Span * Zoom, Height = Span * Zoom, Stretch = Stretch.Fill };
    private readonly TextBlock info = new() { Foreground = Brushes.White, FontSize = 11, FontFamily = new FontFamily("Consolas"), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };

    public Magnifier(ScreenImage screen)
    {
        this.screen = screen;
        IsHitTestVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x11, 0x18, 0x27));
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(6);
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        var grid = new Grid();
        grid.Children.Add(image);
        grid.Children.Add(new Rectangle
        {
            Width = Zoom, Height = Zoom, Stroke = Brushes.White, StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        var stack = new StackPanel();
        stack.Children.Add(new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = grid });
        stack.Children.Add(info);
        Child = stack;
    }

    public void Update(int x, int y, Point dip, Size area)
    {
        if (Visibility != Visibility.Visible) return;
        var half = Span / 2;
        var src = new Int32Rect(x - half, y - half, Span, Span);
        image.Source = screen.Crop(src) is { } crop && crop.PixelWidth == Span && crop.PixelHeight == Span ? crop : null;
        var c = screen.PixelAt(x, y);
        info.Text = $"{x}, {y}  #{c.R:X2}{c.G:X2}{c.B:X2}";

        // 默认放在光标右下；靠边时翻到另一侧
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = DesiredSize.Width;
        var h = DesiredSize.Height;
        var left = dip.X + 24 + w > area.Width ? dip.X - 24 - w : dip.X + 24;
        var top = dip.Y + 24 + h > area.Height ? dip.Y - 24 - h : dip.Y + 24;
        Canvas.SetLeft(this, left);
        Canvas.SetTop(this, top);
    }
}
