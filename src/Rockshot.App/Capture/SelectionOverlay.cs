/**
 * [INPUT]: 依赖 Capture/ScreenGrabber（ScreenImage、Monitors）、Capture/WindowFinder、Capture/SelectionMagnifier、Infrastructure/Native、Infrastructure/L10n、Rockshot.Core.Capture（AreaSelectionStateMachine、SelectionOverlayMath）
 * [OUTPUT]: SelectionMode、SelectionResult（含 PinImmediately）、SelectionSession（Start / RunAsync / ShowForInspection / Completion / Overlays）
 * [POS]: 区域截图、识别文字、取色共用的选区界面。每显示器一个置顶覆盖窗，DWM 可用时暂隐至首帧，超时取消。支持框选、窗口吸附、双层高对比十字线与放大镜，
 *        以及快捷操作：X 切换 HEX/RGB、C 立即复制当前色值、Space 拖拽平移选区、T 立即贴图。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;

namespace Rockshot.App.Capture;

internal enum SelectionMode { Area, Text, PickColor }

/// <summary>Rect 为虚拟屏物理像素；Window 非空表示单击吸附了窗口；Color 只在取色模式有值；PinImmediately 为按 T 立即贴图；FinalScreen 为重冻后的最新画面；AltHeld 为松手瞬间的 Alt 修饰键状态。</summary>
internal sealed record SelectionResult(
    Int32Rect Rect,
    WindowCandidate? Window,
    Color? Color,
    bool PinImmediately = false,
    ScreenImage? FinalScreen = null,
    bool AltHeld = false);

internal sealed class SelectionSession
{
    private ScreenImage screen;
    private IReadOnlyList<WindowCandidate> windows;
    private readonly SelectionMode mode;
    private readonly bool showMagnifier;
    private readonly IReadOnlyList<CaptureShortcutTip> shortcutTips;
    private readonly Func<Task<(ScreenImage Screen, IReadOnlyList<WindowCandidate> Windows)>>? refreezeProvider;
    private readonly TaskCompletionSource<SelectionResult?> done = new();
    private readonly List<SelectionOverlayWindow> overlays = [];
    private readonly DispatcherTimer escapeTimer;
    private const int FirstFrameTimeoutMs = 2000;
    private long? firstFrameDeadline;
    private AreaSelectionInteractionMode interactionMode = AreaSelectionInteractionMode.ManualRegion;
    private bool escapeReleasedSinceShow;
    private bool refreezing;
    private bool finishing;

    /// <summary>正在拖动的显示器；其他显示器的覆盖窗不再响应悬停。</summary>
    internal SelectionOverlayWindow? DragOwner { get; set; }

    internal Task<SelectionResult?> Completion => done.Task;
    internal IReadOnlyList<SelectionOverlayWindow> Overlays => overlays;
    internal ScreenImage CurrentScreen => screen;
    internal AreaSelectionInteractionMode InteractionMode => interactionMode;
    internal bool CanRefreeze => refreezeProvider is not null;

    private SelectionSession(
        ScreenImage screen,
        IReadOnlyList<WindowCandidate> windows,
        SelectionMode mode,
        bool showMagnifier,
        IReadOnlyList<CaptureShortcutTip> shortcutTips,
        Func<Task<(ScreenImage Screen, IReadOnlyList<WindowCandidate> Windows)>>? refreezeProvider)
    {
        this.screen = screen;
        this.windows = windows;
        this.mode = mode;
        this.showMagnifier = showMagnifier;
        this.shortcutTips = shortcutTips;
        this.refreezeProvider = refreezeProvider;
        escapeTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        escapeTimer.Tick += (_, _) => PollCancellation();
    }

    internal static SelectionSession Start(
        ScreenImage screen,
        IReadOnlyList<WindowCandidate> windows,
        SelectionMode mode,
        bool showMagnifier,
        IReadOnlyList<CaptureShortcutTip>? shortcutTips = null,
        Func<Task<(ScreenImage Screen, IReadOnlyList<WindowCandidate> Windows)>>? refreezeProvider = null)
    {
        var session = new SelectionSession(screen, windows, mode, showMagnifier, shortcutTips ?? [], refreezeProvider);
        session.Show();
        return session;
    }

    public static Task<SelectionResult?> RunAsync(
        ScreenImage screen,
        IReadOnlyList<WindowCandidate> windows,
        SelectionMode mode,
        bool showMagnifier,
        IReadOnlyList<CaptureShortcutTip>? shortcutTips = null,
        Func<Task<(ScreenImage Screen, IReadOnlyList<WindowCandidate> Windows)>>? refreezeProvider = null) =>
        Start(screen, windows, mode, showMagnifier, shortcutTips, refreezeProvider).Completion;

    /// <summary>自检用：打开覆盖窗后立即返回句柄，由调用方关闭。</summary>
    internal static SelectionSession ShowForInspection(ScreenImage screen, IReadOnlyList<WindowCandidate> windows)
    {
        var session = new SelectionSession(screen, windows, SelectionMode.Area, true, [], null);
        session.Show();
        return session;
    }

    internal void SetInteractionMode(AreaSelectionInteractionMode next)
    {
        if (DragOwner is not null || mode != SelectionMode.Area) return;
        interactionMode = next;
        foreach (var o in overlays)
            o.ApplyInteractionMode(next);
    }

    internal void ToggleWindowMode() =>
        SetInteractionMode(interactionMode == AreaSelectionInteractionMode.WindowOnly
            ? AreaSelectionInteractionMode.ManualRegion
            : AreaSelectionInteractionMode.WindowOnly);

    internal async Task RefreezeAsync()
    {
        if (firstFrameDeadline is not null || refreezing || DragOwner is not null || refreezeProvider is null || done.Task.IsCompleted) return;
        refreezing = true;
        try
        {
            foreach (var o in overlays) o.Hide();
            await Task.Delay(50);
            if (finishing) return;
            var (freshScreen, freshWindows) = await refreezeProvider();
            if (done.Task.IsCompleted) return;
            screen = freshScreen;
            windows = freshWindows;
            foreach (var o in overlays)
            {
                var slice = freshScreen.Crop(o.Monitor.Bounds);
                if (slice is not null)
                    o.ApplyRefrozenFrame(slice, freshScreen, freshWindows);
                o.Show();
            }
            ActivatePrimary(Monitors.AtCursor());
        }
        catch (Exception ex)
        {
            Log.Warn($"Refreeze failed: {ex.Message}");
            if (overlays.Count == 0)
            {
                Cancel();
                return;
            }
            foreach (var o in overlays.ToArray())
            {
                try { o.Show(); }
                catch { Cancel(); return; }
            }
        }
        finally
        {
            refreezing = false;
        }
    }

    private void Show()
    {
        escapeReleasedSinceShow = (Native.GetAsyncKeyState(Native.VK_ESCAPE) & 0x8000) == 0;
        try
        {
            foreach (var monitor in screen.Monitors)
            {
                var slice = screen.Crop(monitor.Bounds);
                if (slice is null) continue;
                var w = new SelectionOverlayWindow(this, monitor, slice, screen, windows, mode, showMagnifier, shortcutTips);
                w.Closed += (_, _) => Cancel();
                overlays.Add(w);
                w.Show();
                if (finishing) return;
            }
            if (overlays.Count == 0)
            {
                Cancel();
                return;
            }
            firstFrameDeadline = Environment.TickCount64 + FirstFrameTimeoutMs;
            escapeTimer.Start();
            TryStartInput();
        }
        catch (Exception ex)
        {
            Log.Error("SelectionOverlay show failed", ex);
            Cancel();
        }
    }

    internal void TryStartInput()
    {
        if (firstFrameDeadline is null || PollCancellation() || overlays.Any(o => o.AwaitingFirstFrame)) return;
        foreach (var o in overlays) o.IsEnabled = true;
        ActivatePrimary(Monitors.AtCursor());
        firstFrameDeadline = null;
    }

    private void ActivatePrimary(MonitorInfo cursorMonitor)
    {
        var primary = overlays.FirstOrDefault(o => o.Monitor.Device == cursorMonitor.Device) ?? overlays.FirstOrDefault();
        if (primary is null) return;
        if (primary.Hwnd != IntPtr.Zero) Native.SetForegroundWindow(primary.Hwnd);
        primary.Activate();
        primary.Focus();
        primary.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (finishing || refreezing || DragOwner is not null || overlays.Any(o => o.IsActive)) return;
            if (primary.Hwnd != IntPtr.Zero) Native.SetForegroundWindow(primary.Hwnd);
            primary.Activate();
            primary.Focus();
        });
    }

    internal bool PollCancellation()
    {
        if (finishing) return true;
        if (firstFrameDeadline is long deadline && Environment.TickCount64 >= deadline)
        {
            Cancel();
            Log.Warn("SelectionOverlay timed out waiting for the first frame");
            return true;
        }
        var state = Native.GetAsyncKeyState(Native.VK_ESCAPE);
        var down = (state & 0x8000) != 0;
        if (!escapeReleasedSinceShow)
        {
            if (!down) escapeReleasedSinceShow = true;
            return false;
        }
        if (down || (firstFrameDeadline is not null && (state & 1) != 0)) Cancel();
        return finishing;
    }

    internal void Finish(SelectionResult? result)
    {
        if (finishing) return;
        finishing = true;
        escapeTimer.Stop();
        done.TrySetResult(result);
        var snapshot = overlays.ToArray();
        overlays.Clear();
        foreach (var o in snapshot)
        {
            try { o.Close(); }
            catch (Exception ex) { Log.Warn($"SelectionOverlay close failed: {ex.Message}"); }
        }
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
    private ScreenImage screen;
    private IReadOnlyList<WindowCandidate> windows;
    private readonly SelectionMode mode;
    private readonly Image backdropImage;
    private readonly Canvas root = new() { ClipToBounds = true };
    private readonly Path dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle frame = new() { Stroke = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), StrokeThickness = 1.5, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Border sizeLabel = MakeLabel(out _);
    private readonly Path crossGuidesShadow = MakeCrossGuidePath(shadow: true);
    private readonly Path crossGuidesLight = MakeCrossGuidePath(shadow: false);
    private readonly Canvas pointerReticle = MakePointerReticle();
    private readonly SelectionMagnifier magnifier;
    private readonly Border hint;
    private readonly Border? shortcutTipsPill;
    private readonly Border? modeControlPill;
    private Border? modeRegionSegment;
    private Border? modeWindowSegment;
    private Border? modeRefreezeSegment;
    private readonly bool wantsMagnifier;
    private IntPtr hwnd;

    public MonitorInfo Monitor { get; }
    internal IntPtr Hwnd => hwnd;
    internal bool AwaitingFirstFrame { get; private set; }

    private readonly AreaSelectionStateMachine state;
    private bool pickColorPressed;
    private bool pointerActive;
    private bool seededCursor;
    private bool useRgbFormat;
    private bool spaceMoveActive;
    private Point spaceMoveAnchorDip;
    private Int32Rect spaceMoveStartRect;
    private (double X, double Y) spaceMoveStartDragAnchor;
    private int lastScreenX;
    private int lastScreenY;
    private Point lastDip;

    public SelectionOverlayWindow(SelectionSession session, MonitorInfo monitor, BitmapSource slice, ScreenImage screen,
        IReadOnlyList<WindowCandidate> windows, SelectionMode mode, bool showMagnifier, IReadOnlyList<CaptureShortcutTip>? shortcutTips = null)
    {
        this.session = session;
        this.screen = screen;
        this.windows = windows;
        this.mode = mode;
        wantsMagnifier = showMagnifier || mode == SelectionMode.PickColor;
        Monitor = monitor;
        state = new AreaSelectionStateMachine(ToPixelRect(monitor.Bounds), DragThreshold);

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        ShowActivated = false;
        IsEnabled = false;
        Cursor = Cursors.None;
        // 先放到目标显示器附近；SourceInitialized 里按物理像素精确摆放
        Left = monitor.Bounds.X;
        Top = monitor.Bounds.Y;
        Width = 200;
        Height = 200;

        backdropImage = new Image { Source = slice, Stretch = Stretch.Fill, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(backdropImage, BitmapScalingMode.NearestNeighbor);
        root.Children.Add(backdropImage);
        root.Children.Add(dim);
        Panel.SetZIndex(crossGuidesShadow, 5);
        Panel.SetZIndex(crossGuidesLight, 5);
        root.Children.Add(crossGuidesShadow);
        root.Children.Add(crossGuidesLight);
        root.Children.Add(frame);
        Panel.SetZIndex(sizeLabel, 30);
        root.Children.Add(sizeLabel);
        magnifier = new SelectionMagnifier(screen) { Visibility = Visibility.Collapsed };
        Panel.SetZIndex(magnifier, 20);
        root.Children.Add(magnifier);
        hint = MakeHint(mode);
        Panel.SetZIndex(hint, 40);
        root.Children.Add(hint);
        if (shortcutTips is { Count: > 0 })
        {
            shortcutTipsPill = MakeShortcutTipsPill(shortcutTips);
            Panel.SetZIndex(shortcutTipsPill, 40);
            root.Children.Add(shortcutTipsPill);
            shortcutTipsPill.SizeChanged += (_, _) => PositionBottomPills();
        }
        if (mode == SelectionMode.Area)
        {
            modeControlPill = MakeModeControlPill();
            Panel.SetZIndex(modeControlPill, 50);
            root.Children.Add(modeControlPill);
            modeControlPill.SizeChanged += (_, _) => PositionBottomPills();
            UpdateModeControlPillStyles();
        }
        Panel.SetZIndex(pointerReticle, 1000);
        root.Children.Add(pointerReticle);
        Content = root;

        root.SizeChanged += (_, _) =>
        {
            backdropImage.Width = root.ActualWidth;
            backdropImage.Height = root.ActualHeight;
            Canvas.SetLeft(hint, (root.ActualWidth - hint.ActualWidth) / 2);
            Canvas.SetTop(hint, 24);
            PositionBottomPills();
            UpdateDim();
            SeedCursorIfNeeded();
        };
        hint.SizeChanged += (_, _) => Canvas.SetLeft(hint, (root.ActualWidth - hint.ActualWidth) / 2);

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Native.SetToolWindow(hwnd, noActivate: false);
            AwaitingFirstFrame = Native.TrySetCloak(hwnd, true);
            if (AwaitingFirstFrame)
                ContentRendered += RevealFirstFrame;
            Place();
        };
        Closed += (_, _) =>
        {
            ContentRendered -= RevealFirstFrame;
            hwnd = IntPtr.Zero;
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
        LostMouseCapture += OnLostCapture;
        MouseRightButtonUp += (_, _) => session.Cancel();
        PreviewKeyDown += OnKeyDown;
        PreviewKeyUp += OnKeyUp;
        MouseEnter += (_, _) =>
        {
            if (IsEnabled && !IsActive && session.DragOwner is null) Activate();
        };
    }

    private void RevealFirstFrame(object? sender, EventArgs e)
    {
        ContentRendered -= RevealFirstFrame;
        if (hwnd == IntPtr.Zero || session.PollCancellation()) return;
        if (!Native.TrySetCloak(hwnd, false))
        {
            session.Cancel();
            Log.Warn("SelectionOverlay failed to uncloak");
            return;
        }
        AwaitingFirstFrame = false;
        session.TryStartInput();
    }

    private void Place()
    {
        if (hwnd == IntPtr.Zero) return;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, Monitor.Bounds.X, Monitor.Bounds.Y, Monitor.Bounds.Width, Monitor.Bounds.Height,
            Native.SWP_NOACTIVATE);
    }

    // ------------------------------------------------------------
    // 坐标：DIP（本窗口）⇄ 物理像素（虚拟屏）
    // ------------------------------------------------------------

    private double ScaleX => root.ActualWidth > 0 ? Monitor.Bounds.Width / root.ActualWidth : 1;
    private double ScaleY => root.ActualHeight > 0 ? Monitor.Bounds.Height / root.ActualHeight : 1;

    private Point ToScreen(Point dip) =>
        new(Monitor.Bounds.X + dip.X * ScaleX, Monitor.Bounds.Y + dip.Y * ScaleY);

    private Rect ToDip(Int32Rect r) =>
        new((r.X - Monitor.Bounds.X) / ScaleX, (r.Y - Monitor.Bounds.Y) / ScaleY, r.Width / ScaleX, r.Height / ScaleY);

    private static PixelRect ToPixelRect(Int32Rect r) => new(r.X, r.Y, r.Width, r.Height);
    private static Int32Rect ToInt32Rect(PixelRect r) => new(r.X, r.Y, r.Width, r.Height);

    private (PixelRect? Bounds, int? Index) HitTestWindow(int screenX, int screenY)
    {
        for (var i = 0; i < windows.Count; i++)
        {
            if (Monitors.Contains(windows[i].Bounds, screenX, screenY))
                return (ToPixelRect(windows[i].Bounds), i);
        }
        return (null, null);
    }

    // ------------------------------------------------------------
    // 键盘快捷键
    // ------------------------------------------------------------

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                session.Cancel();
                e.Handled = true;
                break;
            case Key.X:
                useRgbFormat = !useRgbFormat;
                if (pointerActive) UpdateMagnifier(lastScreenX, lastScreenY, lastDip);
                e.Handled = true;
                break;
            case Key.C when mode is SelectionMode.Area or SelectionMode.PickColor:
                CopyCurrentColorAndCancel();
                e.Handled = true;
                break;
            case Key.A when !e.IsRepeat && mode == SelectionMode.Area && !state.IsDragging:
                session.ToggleWindowMode();
                e.Handled = true;
                break;
            case Key.F when !e.IsRepeat && mode == SelectionMode.Area && !state.IsDragging && session.CanRefreeze:
                _ = session.RefreezeAsync();
                e.Handled = true;
                break;
            case Key.Space when !e.IsRepeat && mode == SelectionMode.Area && !state.IsDragging:
                session.ToggleWindowMode();
                e.Handled = true;
                break;
            case Key.Space when !e.IsRepeat && mode != SelectionMode.PickColor && state.IsDragging
                                && state.DragRect is { IsEmpty: false } cur
                                && Mouse.LeftButton == MouseButtonState.Pressed:
                spaceMoveActive = true;
                spaceMoveAnchorDip = lastDip;
                spaceMoveStartRect = ToInt32Rect(cur);
                spaceMoveStartDragAnchor = state.DragStart;
                e.Handled = true;
                break;
            case Key.T when mode == SelectionMode.Area:
                if (state.CommitActiveSelection(minDragSize: 4) is { } outcome)
                {
                    spaceMoveActive = false;
                    session.DragOwner = null;
                    if (IsMouseCaptured) ReleaseMouseCapture();
                    FinishOutcome(outcome, pinImmediately: true);
                    e.Handled = true;
                }
                break;
        }
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space) spaceMoveActive = false;
    }

    private void CopyCurrentColorAndCancel()
    {
        var sx = lastScreenX;
        var sy = lastScreenY;
        if (!pointerActive && Native.GetCursorPos(out var pt))
        {
            sx = pt.X;
            sy = pt.Y;
        }
        var c = screen.PixelAt(sx, sy);
        var formatted = SelectionOverlayMath.FormatColor(c.R, c.G, c.B, useRgbFormat);
        try { System.Windows.Clipboard.SetText(formatted); }
        catch (ExternalException ex) { Log.Warn($"Clipboard color copy failed: {ex.Message}"); }
        session.Cancel();
    }

    // ------------------------------------------------------------
    // 鼠标
    // ------------------------------------------------------------

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        var dip = e.GetPosition(root);
        var p = ToScreen(dip);
        lastDip = dip;
        lastScreenX = (int)p.X;
        lastScreenY = (int)p.Y;
        spaceMoveActive = false;
        session.DragOwner = this;
        session.RefreshOthers(this);
        if (mode == SelectionMode.PickColor)
            pickColorPressed = true;
        else
            state.OnPointerDown(p.X, p.Y);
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
        lastScreenX = (int)clampedX;
        lastScreenY = (int)clampedY;
        lastDip = clampedDip;

        if (mode != SelectionMode.PickColor)
        {
            if (spaceMoveActive && state.IsDragging && e.LeftButton == MouseButtonState.Pressed)
            {
                var dx = (int)Math.Round((clampedDip.X - spaceMoveAnchorDip.X) * ScaleX);
                var dy = (int)Math.Round((clampedDip.Y - spaceMoveAnchorDip.Y) * ScaleY);
                var (nx, ny, nw, nh) = SelectionOverlayMath.TranslateClamped(
                    spaceMoveStartRect.X, spaceMoveStartRect.Y, spaceMoveStartRect.Width, spaceMoveStartRect.Height,
                    dx, dy, Monitor.Bounds.X, Monitor.Bounds.Y, Monitor.Bounds.Width, Monitor.Bounds.Height);
                var actualDx = nx - spaceMoveStartRect.X;
                var actualDy = ny - spaceMoveStartRect.Y;
                state.ApplyTranslatedDrag(
                    new PixelRect(nx, ny, nw, nh),
                    spaceMoveStartDragAnchor.X + actualDx,
                    spaceMoveStartDragAnchor.Y + actualDy);
            }
            else
            {
                var (winBounds, winIndex) = state.Phase == AreaSelectionPhase.Hovering
                    ? HitTestWindow((int)clampedX, (int)clampedY)
                    : (null, null);
                state.OnPointerMove(p.X, p.Y, e.LeftButton == MouseButtonState.Pressed, winBounds, winIndex);
            }
            UpdateDim();
        }
        UpdateCrosshair(clampedDip);
        UpdateMagnifier((int)clampedX, (int)clampedY, clampedDip);
    }

    private void SeedCursorIfNeeded()
    {
        if (seededCursor || root.ActualWidth <= 0 || root.ActualHeight <= 0) return;
        Native.GetCursorPos(out var pt);
        if (!Monitors.Contains(Monitor.Bounds, pt.X, pt.Y)) return;
        seededCursor = true;
        InspectAtScreenPoint(pt.X, pt.Y);
    }

    /// <summary>按虚拟屏物理像素位置刷新本窗口的十字引导线、放大镜与悬停窗口（用于初始光标预热与自检）。</summary>
    internal void InspectAtScreenPoint(int screenX, int screenY)
    {
        if (root.ActualWidth <= 0 || root.ActualHeight <= 0) return;
        var clampedX = Math.Clamp(screenX, Monitor.Bounds.X, Monitor.Bounds.X + Monitor.Bounds.Width - 1);
        var clampedY = Math.Clamp(screenY, Monitor.Bounds.Y, Monitor.Bounds.Y + Monitor.Bounds.Height - 1);
        var dip = new Point((clampedX - Monitor.Bounds.X) / ScaleX, (clampedY - Monitor.Bounds.Y) / ScaleY);

        pointerActive = true;
        lastScreenX = clampedX;
        lastScreenY = clampedY;
        lastDip = dip;
        if (mode != SelectionMode.PickColor && state.Phase == AreaSelectionPhase.Hovering)
        {
            var (winBounds, winIndex) = HitTestWindow(clampedX, clampedY);
            state.UpdateHover(winBounds, winIndex);
            UpdateDim();
        }
        UpdateCrosshair(dip);
        UpdateMagnifier(clampedX, clampedY, dip);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        var p = ToScreen(e.GetPosition(root));
        if (mode == SelectionMode.PickColor)
        {
            var wasPressed = pickColorPressed;
            pickColorPressed = false;
            session.DragOwner = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (!wasPressed) return;
            var color = screen.PixelAt((int)p.X, (int)p.Y);
            session.Finish(new SelectionResult(new Int32Rect((int)p.X, (int)p.Y, 1, 1), null, color));
            return;
        }
        var wasSpaceMove = spaceMoveActive;
        spaceMoveActive = false;
        // 先结算状态机再 ReleaseMouseCapture，避免同步触发 OnLostCapture 重置 PendingDrag 导致快拖丢选区
        var outcome = wasSpaceMove
            ? state.CommitActiveSelection(minDragSize: 2) ?? state.OnPointerUp(p.X, p.Y)
            : state.OnPointerUp(p.X, p.Y);
        session.DragOwner = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (outcome is { } resolved)
            FinishOutcome(resolved);
    }

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        spaceMoveActive = false;
        if (mode == SelectionMode.PickColor) return;
        var leftPressed = Mouse.LeftButton == MouseButtonState.Pressed;
        if (state.OnCaptureLost(leftPressed) is { } outcome)
        {
            session.DragOwner = null;
            FinishOutcome(outcome);
        }
    }

    private void FinishOutcome(AreaSelectionOutcome outcome, bool pinImmediately = false)
    {
        var window = outcome.Kind == AreaSelectionOutcomeKind.SnappedWindow &&
                     outcome.WindowIndex is { } idx && idx >= 0 && idx < windows.Count
            ? windows[idx]
            : null;
        var altHeld = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        session.Finish(new SelectionResult(ToInt32Rect(outcome.Rect), window, null, pinImmediately, session.CurrentScreen, altHeld));
    }

    internal void ApplyInteractionMode(AreaSelectionInteractionMode next)
    {
        state.SetInteractionMode(next);
        UpdateModeControlPillStyles();
        if (pointerActive)
        {
            var (winBounds, winIndex) = HitTestWindow(lastScreenX, lastScreenY);
            state.UpdateHover(winBounds, winIndex);
        }
        UpdateDim();
    }

    internal void ApplyRefrozenFrame(BitmapSource slice, ScreenImage freshScreen, IReadOnlyList<WindowCandidate> freshWindows)
    {
        screen = freshScreen;
        windows = freshWindows;
        backdropImage.Source = slice;
        magnifier.UpdateScreen(freshScreen);
        if (pointerActive)
        {
            var (winBounds, winIndex) = HitTestWindow(lastScreenX, lastScreenY);
            state.UpdateHover(winBounds, winIndex);
            UpdateMagnifier(lastScreenX, lastScreenY, lastDip);
        }
        UpdateDim();
    }

    internal void ClearHover()
    {
        if (!pointerActive && state.ActiveVisualRect is null) return;
        pointerActive = false;
        spaceMoveActive = false;
        state.ClearHover();
        SetCrosshairVisible(false);
        magnifier.Visibility = Visibility.Collapsed;
        UpdateDim();
    }

    // ------------------------------------------------------------
    // 绘制
    // ------------------------------------------------------------

    private void UpdateDim()
    {
        if (shortcutTipsPill is not null)
            shortcutTipsPill.Visibility = state.IsDragging ? Visibility.Collapsed : Visibility.Visible;
        if (modeControlPill is not null)
            modeControlPill.Visibility = state.IsDragging ? Visibility.Collapsed : Visibility.Visible;
        if (!state.IsDragging)
            ReconcileBottomPillOverlap();

        var full = new RectangleGeometry(new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        if (state.ActiveVisualRect is not { IsEmpty: false } active)
        {
            dim.Data = full;
            frame.Visibility = Visibility.Collapsed;
            sizeLabel.Visibility = Visibility.Collapsed;
            return;
        }
        var sel = ToInt32Rect(active);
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

        if (state.IsDragging)
        {
            crossGuidesShadow.Visibility = Visibility.Collapsed;
            crossGuidesLight.Visibility = Visibility.Collapsed;
            return;
        }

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
        magnifier.Update(screenX, screenY, dip, new Size(root.ActualWidth, root.ActualHeight), useRgbFormat);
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

    private void PositionBottomPills()
    {
        if (root.ActualHeight <= 0 || root.ActualWidth <= 0) return;
        if (shortcutTipsPill is not null)
        {
            Canvas.SetLeft(shortcutTipsPill, 20);
            Canvas.SetTop(shortcutTipsPill, Math.Max(20, root.ActualHeight - shortcutTipsPill.ActualHeight - 24));
        }
        if (modeControlPill is not null)
        {
            Canvas.SetLeft(modeControlPill, Math.Round((root.ActualWidth - modeControlPill.ActualWidth) / 2));
            Canvas.SetTop(modeControlPill, Math.Max(20, root.ActualHeight - modeControlPill.ActualHeight - 24));
        }
        ReconcileBottomPillOverlap();
    }

    private void ReconcileBottomPillOverlap()
    {
        if (shortcutTipsPill is null || modeControlPill is null || modeControlPill.Visibility != Visibility.Visible) return;
        var tipsRight = Canvas.GetLeft(shortcutTipsPill) + shortcutTipsPill.ActualWidth;
        var modeLeft = Canvas.GetLeft(modeControlPill);
        if (tipsRight + 16 > modeLeft)
            shortcutTipsPill.Visibility = Visibility.Collapsed;
    }

    private Border MakeModeControlPill()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        modeRegionSegment = MakeModeSegment(L10n.T("overlay.mode.region"), null, () => session.SetInteractionMode(AreaSelectionInteractionMode.ManualRegion));
        modeWindowSegment = MakeModeSegment(L10n.T("overlay.mode.window"), "A", () => session.SetInteractionMode(AreaSelectionInteractionMode.WindowOnly));
        row.Children.Add(modeRegionSegment);
        row.Children.Add(modeWindowSegment);

        if (session.CanRefreeze)
        {
            row.Children.Add(new Border
            {
                Width = 1,
                Height = 14,
                Margin = new Thickness(5, 0, 5, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            });
            modeRefreezeSegment = MakeModeSegment(L10n.T("overlay.mode.refreeze"), "F", () => _ = session.RefreezeAsync());
            row.Children.Add(modeRefreezeSegment);
        }

        var pill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x11, 0x18, 0x27)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(5, 4, 5, 4),
            Cursor = Cursors.Hand,
            Child = row,
        };
        pill.MouseEnter += (_, _) =>
        {
            SetCrosshairVisible(false);
            magnifier.Visibility = Visibility.Collapsed;
        };
        pill.MouseLeftButtonDown += (_, e) => e.Handled = true;
        pill.MouseLeftButtonUp += (_, e) => e.Handled = true;
        return pill;
    }

    private Border MakeModeSegment(string label, string? keycap, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = new SolidColorBrush(Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("LXGW WenKai, Noto Sans SC, Microsoft YaHei UI, Segoe UI"),
        });
        if (!string.IsNullOrEmpty(keycap))
        {
            content.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4.5, 0.5, 4.5, 0.5),
                Margin = new Thickness(5, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = keycap,
                    Foreground = Brushes.White,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = new FontFamily("Segoe UI"),
                },
            });
        }
        var seg = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(1.5, 0, 1.5, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0.75),
            BorderBrush = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = content,
        };
        seg.MouseEnter += (_, _) =>
        {
            if (!IsSegmentActive(seg))
                seg.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        };
        seg.MouseLeave += (_, _) => UpdateModeControlPillStyles();
        seg.MouseLeftButtonDown += (_, e) =>
        {
            seg.Background = new SolidColorBrush(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));
            e.Handled = true;
        };
        seg.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
            UpdateModeControlPillStyles();
        };
        return seg;
    }

    private bool IsSegmentActive(Border seg) =>
        (seg == modeRegionSegment && session.InteractionMode == AreaSelectionInteractionMode.ManualRegion)
        || (seg == modeWindowSegment && session.InteractionMode == AreaSelectionInteractionMode.WindowOnly);

    private void UpdateModeControlPillStyles()
    {
        var activeBg = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
        var activeBorder = new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF));
        var freezeBg = new SolidColorBrush(Color.FromArgb(0x3A, 0x5A, 0xB8, 0xFF));
        var freezeBorder = new SolidColorBrush(Color.FromArgb(0x50, 0x7A, 0xCC, 0xFF));

        if (modeRegionSegment is not null)
        {
            var active = session.InteractionMode == AreaSelectionInteractionMode.ManualRegion;
            modeRegionSegment.Background = active ? activeBg : Brushes.Transparent;
            modeRegionSegment.BorderBrush = active ? activeBorder : Brushes.Transparent;
        }
        if (modeWindowSegment is not null)
        {
            var active = session.InteractionMode == AreaSelectionInteractionMode.WindowOnly;
            modeWindowSegment.Background = active ? activeBg : Brushes.Transparent;
            modeWindowSegment.BorderBrush = active ? activeBorder : Brushes.Transparent;
        }
        if (modeRefreezeSegment is not null)
        {
            modeRefreezeSegment.Background = freezeBg;
            modeRefreezeSegment.BorderBrush = freezeBorder;
        }
    }

    private static Border MakeShortcutTipsPill(IReadOnlyList<CaptureShortcutTip> tips)
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        for (var i = 0; i < tips.Count; i++)
        {
            var tip = tips[i];
            var keycap = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock
                {
                    Text = tip.KeyCap,
                    Foreground = Brushes.White,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = new FontFamily("Segoe UI"),
                },
            };
            var desc = new TextBlock
            {
                Text = L10n.T(tip.LabelKey),
                Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xF3, 0xF4, 0xF6)),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("LXGW WenKai, Noto Sans SC, Microsoft YaHei UI, Segoe UI"),
            };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = i == 0 ? new Thickness(0) : new Thickness(0, 5, 0, 0),
                Children = { keycap, desc },
            };
            stack.Children.Add(row);
        }

        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x11, 0x18, 0x27)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 8, 13, 8),
            IsHitTestVisible = false,
            Child = stack,
        };
    }
}
