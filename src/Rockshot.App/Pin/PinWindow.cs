/**
 * [INPUT]: 依赖 Rockshot.Core.Pin（PinOpacity、PinGhostSession、PinGhostMetrics、PinLoupe、PinScrollZoom、PinEdgeLayout、PinKeys、PinHud）、
 *          Pin/PinChrome（网格、HUD、解锁药丸）、Pin/PinEdgeTab、Capture/ScreenGrabber 的 Monitors、Ocr/OcrService、Clipboard/ClipboardWriter、Infrastructure/L10n 与 Native
 * [OUTPUT]: PinWindow（Open 把图片钉在屏幕上；超级钉图命令 Perform）
 * [POS]: 钉图：置顶、无边框，左键拖动窗口、双击或 Esc 关闭。截图后钉图时放回原位，按物理像素 1:1 显示。
 *        滚轮缩放：窗口先随之变大，顶到工作区 90% 后改为窗口内放大（锚在光标处），中键拖动平移；≥300% 最近邻并叠像素网格。
 *        T 识别文字并在钉图旁打开 Bob 式悬浮翻译窗（不改动原钉图）、[ ] 与 Ctrl+滚轮调透明度、
 *        E 或拖到屏幕边缘收纳至暂存架、O 识别文字并复制。数值全部来自 Core PinRules，与 macOS 超级钉图一致。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rockshot.App.Annotate;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Ocr;
using Rockshot.Core.Annotate;
using Rockshot.Core.Config;
using Rockshot.Core.Pin;
using Rockshot.Core.Storage;

namespace Rockshot.App.Pin;

internal sealed class PinWindow : Window
{
    private const double Inset = 10;
    /// <summary>拖动位移不到这个距离不算移动，贴边单击不会误触发折叠。</summary>
    private const double DragThreshold = 4;

    private readonly Guid id = Guid.NewGuid();
    private readonly BitmapSource cleanImage;
    private BitmapSource annotatedBaseImage;
    private BitmapSource image;
    private readonly Int32Rect? screenRect;
    private readonly Canvas viewport = new() { ClipToBounds = true };
    private readonly Image img;
    private readonly Grid annotateHost = new() { Visibility = Visibility.Collapsed };
    private readonly Canvas annotateTextOverlay = new();
    private readonly PixelGridLayer grid = new();
    private readonly PinHudPill hud = new();
    private readonly PinUnlockPill unlock;
    private readonly PinMoveControlBar moveBar;
    private readonly DispatcherTimer ghostTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private PinGhostSession ghost;
    private bool isBeautified;
    private bool isTuckedInShelf;
    private bool isAnnotating;
    private AnnotateDocument? annotateDoc;
    private AnnotateCanvas? annotateCanvas;
    private AnnotateDocument.Snapshot? preAnnotateSnapshot;
    private PinAnnotateToolbarWindow? annotateToolbar;
    private TextBox? textEditor;
    private string textEditorOriginal = "";
    private bool textEditorIsNew;
    private double zoom = 1;
    private double baseWidth;
    private double baseHeight;
    private Point offset;
    private Point? panFrom;
    private IntPtr hwnd;

    /// <summary>需要用标注打开时回调（由 AppController 注入）。</summary>
    public static Action<BitmapSource>? OpenInEditor { get; set; }
    /// <summary>钉图识别出文字后在钉图旁打开悬浮翻译窗（由 AppController 注入）。</summary>
    public static Action<string, Int32Rect, BitmapSource?>? TranslateRecognizedText { get; set; }
    /// <summary>读取与保存配置（供边框美化记忆上次选择）。</summary>
    public static Func<RockshotConfig>? ConfigAccessor { get; set; }
    public static Action? SaveConfigAction { get; set; }

    public double Zoom => zoom;
    public bool IsGhost => ghost.IsActive;
    public bool IsBeautified => isBeautified;
    public bool IsAnnotating => isAnnotating;
    public bool IsTuckedInShelf => isTuckedInShelf;
    public bool IsGridVisible => grid.IsGridVisible;
    public PinEdgeTab? EdgeTab { get; private set; }
    public string HudText => hud.Text;

    private PinWindow(BitmapSource image, Int32Rect? screenRect)
    {
        cleanImage = image;
        annotatedBaseImage = image;
        isBeautified = ConfigAccessor?.Invoke().QuickAccess.PinBeautifyEnabled ?? false;
        this.image = isBeautified ? RenderBeautified(annotatedBaseImage) : annotatedBaseImage;
        this.screenRect = screenRect;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "Rockshot Pin";

        img = new Image { Source = this.image, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        viewport.Children.Add(img);
        unlock = new PinUnlockPill(() => SetGhost(false));
        moveBar = new PinMoveControlBar(
            onDragStart: BeginWindowDrag,
            onClose: Close,
            onResetZoom: () => ZoomAt(1),
            onAnnotate: () => Perform(PinKey.ToggleAnnotate),
            onTranslate: () => Perform(PinKey.TranslateText),
            onToggleBeautify: () => Perform(PinKey.ToggleBeautify),
            onCollapse: () => Perform(PinKey.Collapse));
        var stage = new Grid();
        stage.Children.Add(viewport);
        stage.Children.Add(annotateHost);
        stage.Children.Add(grid);
        stage.Children.Add(moveBar);
        stage.Children.Add(hud);
        stage.Children.Add(unlock);
        Content = new Border
        {
            Margin = new Thickness(Inset),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x80)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.35, Direction = 270 },
            Child = stage,
        };

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Native.SetToolWindow(hwnd, noActivate: false);
        };
        Loaded += (_, _) => PlaceInitially();
        MouseLeftButtonDown += OnLeftDown;
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle) return;
            panFrom = e.GetPosition(viewport);
            CaptureMouse();
        };
        MouseMove += (_, e) =>
        {
            if (panFrom is not { } from) return;
            var p = e.GetPosition(viewport);
            offset = new Point(offset.X + p.X - from.X, offset.Y + p.Y - from.Y);
            panFrom = p;
            Layout();
        };
        MouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle) return;
            panFrom = null;
            ReleaseMouseCapture();
        };
        MouseWheel += OnWheel;
        MouseEnter += (_, _) => moveBar.SetHovered(true, ghost.IsActive, isAnnotating);
        MouseLeave += (_, _) => moveBar.SetHovered(false, ghost.IsActive, isAnnotating);
        LocationChanged += (_, _) => RepositionAnnotateToolbar();
        SizeChanged += (_, _) => RepositionAnnotateToolbar();
        KeyDown += OnKey;
        ghostTimer.Tick += (_, _) => UpdateGhostHitTest();
        Closed += (_, _) =>
        {
            DetachAnnotateToolbar();
            ghostTimer.Stop();
            EdgeTab?.Close();
            if (isTuckedInShelf) PinShelfManager.Shared.CloseEntry(id);
        };
        ContextMenu = BuildMenu();
    }

    public static PinWindow Open(BitmapSource image, Int32Rect? screenRect = null)
    {
        var w = new PinWindow(image, screenRect);
        w.Show();
        w.Activate();
        return w;
    }

    // ============================================================
    // MARK: - Geometry
    // ============================================================

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private void PlaceInitially()
    {
        var monitor = screenRect is { } sr ? Monitors.ForRect(sr) : Monitors.AtCursor();
        var (scaleX, scaleY) = Native.MonitorDpiScale(monitor.Handle, Scale);
        baseWidth = image.PixelWidth / scaleX;
        baseHeight = image.PixelHeight / scaleY;
        var area = Dips(monitor.WorkArea, monitor);
        // 太大的图先缩到工作区的 80%
        zoom = Math.Min(1, Math.Min(area.Width * 0.8 / baseWidth, area.Height * 0.8 / baseHeight));
        var (w, h) = PinZoomLayout.WindowSize(baseWidth, baseHeight, zoom, area, Inset);
        double targetLeft, targetTop;
        if (screenRect is { } r && zoom >= 1)
        {
            targetLeft = r.X / scaleX - Inset;
            targetTop = r.Y / scaleY - Inset;
        }
        else
        {
            targetLeft = area.X + (area.Width - w) / 2;
            targetTop = area.Y + (area.Height - h) / 2;
        }
        if (hwnd != IntPtr.Zero)
        {
            Native.SetWindowPos(hwnd, IntPtr.Zero,
                (int)Math.Round(targetLeft * scaleX),
                (int)Math.Round(targetTop * scaleY),
                Math.Max(1, (int)Math.Round(w * scaleX)),
                Math.Max(1, (int)Math.Round(h * scaleY)),
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        Width = w;
        Height = h;
        Left = targetLeft;
        Top = targetTop;
        Layout();
    }

    /// <summary>窗口所在显示器（没有句柄时取光标所在）的可见区，设备无关像素。</summary>
    private PinRect WorkArea()
    {
        var monitor = MonitorHere();
        return Dips(monitor.WorkArea, monitor);
    }

    private MonitorInfo MonitorHere()
    {
        if (hwnd == IntPtr.Zero || !IsVisible) return Monitors.AtCursor();
        if (Native.GetWindowRect(hwnd, out var rect))
            return Monitors.AtPoint(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        var s = Scale;
        int cx = (int)((Left + Width / 2) * s), cy = (int)((Top + Height / 2) * s);
        return Monitors.AtPoint(cx, cy);
    }

    private PinRect Dips(Int32Rect r, MonitorInfo? monitor = null)
    {
        var s = monitor is not null ? Monitors.DpiScale(monitor, Scale) : Scale;
        return new PinRect(r.X / s, r.Y / s, r.Width / s, r.Height / s);
    }

    /// <summary>窗口随缩放变大，最多占工作区 90%；更大的倍率在窗口内放大。</summary>
    private void ApplySize()
    {
        var area = WorkArea();
        zoom = PinZoomLayout.ClampZoom(zoom, baseWidth, baseHeight, area);
        var (w, h) = PinZoomLayout.WindowSize(baseWidth, baseHeight, zoom, area, Inset);
        var (clampedLeft, clampedTop) = PinZoomLayout.ClampOrigin(Left, Top, w, h, area, Inset);
        Width = w;
        Height = h;
        Left = clampedLeft;
        Top = clampedTop;
        Layout();
    }

    private Size ViewportSize => new(Width - 2 * Inset - 2, Height - 2 * Inset - 2);

    /// <summary>放图像、夹住平移量、切换插值与网格。</summary>
    private void Layout()
    {
        var view = ViewportSize;
        double cw = baseWidth * zoom, ch = baseHeight * zoom;
        offset = new Point(
            cw <= view.Width ? (view.Width - cw) / 2 : Math.Clamp(offset.X, view.Width - cw, 0),
            ch <= view.Height ? (view.Height - ch) / 2 : Math.Clamp(offset.Y, view.Height - ch, 0));
        img.Width = cw;
        img.Height = ch;
        Canvas.SetLeft(img, offset.X);
        Canvas.SetTop(img, offset.Y);
        RenderOptions.SetBitmapScalingMode(img, PinLoupe.IsPixelMode(zoom) ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        // 网格按屏幕点数判断：一个图像像素至少占 5 个设备无关像素才画
        var cell = PinLoupe.CellSize(cw, image.PixelWidth);
        grid.Update(new Rect(offset.X, offset.Y, cw, ch), image.PixelWidth, image.PixelHeight, PinLoupe.ShowsGrid(zoom, cell));
        moveBar.UpdateLayout(view.Width, view.Height, (int)Math.Round(zoom * 100), isBeautified);
    }

    private void BeginWindowDrag()
    {
        if (ghost.IsActive) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (isAnnotating) return;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetOpacity(PinOpacity.Adjust(Opacity, e.Delta > 0 ? PinOpacity.Step : -PinOpacity.Step));
            return;
        }
        ZoomAt(PinScrollZoom.Apply(zoom, e.Delta), e.GetPosition(viewport));
    }

    /// <summary>以视口内 anchor 点为锚缩放：锚点下的图像像素缩放后仍在光标下。</summary>
    public void ZoomAt(double next, Point? anchor = null)
    {
        if (baseWidth <= 0 || baseHeight <= 0) return;
        var area = WorkArea();
        var clamped = PinZoomLayout.ClampZoom(next, baseWidth, baseHeight, area);
        if (Math.Abs(clamped - zoom) < 1e-9) return;
        var view = ViewportSize;
        var a = anchor ?? new Point(view.Width / 2, view.Height / 2);
        var u = new Point((a.X - offset.X) / zoom, (a.Y - offset.Y) / zoom);
        var screenAnchor = new Point(Left + Inset + 1 + a.X, Top + Inset + 1 + a.Y);
        double oldW = Width, oldH = Height;
        zoom = clamped;
        var (newW, newH) = PinZoomLayout.WindowSize(baseWidth, baseHeight, zoom, area, Inset);
        var (newLeft, newTop) = PinZoomLayout.ClampOrigin(Left - (newW - oldW) / 2, Top - (newH - oldH) / 2, newW, newH, area, Inset);
        Width = newW;
        Height = newH;
        Left = newLeft;
        Top = newTop;
        var local = new Point(screenAnchor.X - Left - Inset - 1, screenAnchor.Y - Top - Inset - 1);
        offset = new Point(local.X - u.X * zoom, local.Y - u.Y * zoom);
        Layout();
        hud.Show(new PinHud(PinHudKind.Zoom, (int)Math.Round(zoom * 100), PinLoupe.IsPixelMode(zoom)));
    }

    // ============================================================
    // MARK: - Commands
    // ============================================================

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (isAnnotating)
        {
            if (textEditor is not null) return;
            var aMods = Keyboard.Modifiers;
            if (e.Key == Key.Escape)
            {
                if (annotateCanvas is { Selected: not null })
                {
                    annotateCanvas.ClearSelection();
                    annotateToolbar?.Sync();
                }
                else
                {
                    CancelAnnotate();
                }
                e.Handled = true;
                return;
            }
            if (e.Key is Key.Enter or Key.Return && aMods == ModifierKeys.None)
            {
                CommitAnnotate();
                e.Handled = true;
                return;
            }
            if (aMods == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.Z: annotateCanvas?.Undo(); annotateToolbar?.Sync(); e.Handled = true; return;
                    case Key.Y: annotateCanvas?.Redo(); annotateToolbar?.Sync(); e.Handled = true; return;
                    case Key.C: CommitAnnotate(copyAfter: true); e.Handled = true; return;
                    case Key.E: OpenFullEditor(); e.Handled = true; return;
                }
            }
            if (aMods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z)
            {
                annotateCanvas?.Redo();
                annotateToolbar?.Sync();
                e.Handled = true;
                return;
            }
            if (aMods == ModifierKeys.None)
            {
                if (e.Key is Key.Delete or Key.Back)
                {
                    annotateCanvas?.DeleteSelected();
                    annotateToolbar?.Sync();
                    e.Handled = true;
                    return;
                }
                var mappedTool = e.Key switch
                {
                    Key.V => AnnotateTool.Select,
                    Key.R => AnnotateTool.Rectangle,
                    Key.F => AnnotateTool.FilledRectangle,
                    Key.O => AnnotateTool.Ellipse,
                    Key.A => AnnotateTool.Arrow,
                    Key.L => AnnotateTool.Line,
                    Key.T => AnnotateTool.Text,
                    Key.P => AnnotateTool.Pen,
                    Key.H => AnnotateTool.Highlighter,
                    Key.B => AnnotateTool.Blur,
                    Key.S => AnnotateTool.Spotlight,
                    Key.N => AnnotateTool.Counter,
                    _ => (AnnotateTool?)null,
                };
                if (mappedTool is { } tool && annotateCanvas is not null)
                {
                    SelectAnnotateTool(tool);
                    e.Handled = true;
                    return;
                }
            }
            return;
        }

        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.C:
                    ClipboardWriter.WriteImage(image, null, ingest: true);
                    e.Handled = true;
                    return;
                case Key.S:
                    SaveImage();
                    e.Handled = true;
                    return;
                case Key.OemPlus or Key.Add:
                    ZoomAt(PinScrollZoom.Apply(zoom, 120));
                    e.Handled = true;
                    return;
                case Key.OemMinus or Key.Subtract:
                    ZoomAt(PinScrollZoom.Apply(zoom, -120));
                    e.Handled = true;
                    return;
                case Key.D0 or Key.NumPad0:
                    ZoomAt(1);
                    e.Handled = true;
                    return;
            }
        }
        if (mods is ModifierKeys.None or ModifierKeys.Shift && e.Key is Key.OemPlus or Key.Add)
        {
            ZoomAt(PinScrollZoom.Apply(zoom, 120));
            e.Handled = true;
            return;
        }
        if (mods == ModifierKeys.None)
        {
            switch (e.Key)
            {
                case Key.OemMinus or Key.Subtract:
                    ZoomAt(PinScrollZoom.Apply(zoom, -120));
                    e.Handled = true;
                    return;
                case Key.D0 or Key.NumPad0:
                    ZoomAt(1);
                    e.Handled = true;
                    return;
            }
        }
        if (PinKeys.Resolve(e.Key.ToString(), mods.HasFlag(ModifierKeys.Control), mods.HasFlag(ModifierKeys.Alt)) is { } key)
        {
            Perform(key);
            e.Handled = true;
        }
    }

    private void SaveImage()
    {
        var initialDir = AppPaths.ResolveInitialDirectory(AnnotateWindow.DefaultDirectory?.Invoke());
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG|*.png|JPEG|*.jpg;*.jpeg|WebP|*.webp",
            FileName = $"Rockshot_Pin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
        };
        if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
        try
        {
            if (dialog.ShowDialog(this) != true) return;
            File.WriteAllBytes(dialog.FileName, ImageCodec.Encode(image, ImageCodec.FormatFor(dialog.FileName)));
        }
        catch (Exception ex)
        {
            Log.Warn($"Pin save failed: {ex.Message}");
        }
    }

    public void Perform(PinKey key)
    {
        switch (key)
        {
            case PinKey.TranslateText: _ = TranslateTextAsync(); break;
            case PinKey.OpacityDown: SetOpacity(PinOpacity.Adjust(Opacity, -PinOpacity.Step)); break;
            case PinKey.OpacityUp: SetOpacity(PinOpacity.Adjust(Opacity, PinOpacity.Step)); break;
            case PinKey.Collapse: TuckToRightShelf(); break;
            case PinKey.RecognizeText: _ = RecognizeTextAsync(); break;
            case PinKey.ToggleBeautify: ToggleBeautify(); break;
            case PinKey.ToggleAnnotate: ToggleAnnotate(); break;
        }
    }

    public void ToggleAnnotate()
    {
        if (isAnnotating) CommitAnnotate();
        else BeginAnnotate();
    }

    public void BeginAnnotate()
    {
        if (isAnnotating) return;
        SetGhost(false);

        if (annotateDoc is null || annotateCanvas is null)
        {
            annotateDoc = new AnnotateDocument(cleanImage) { Background = BackgroundStyle.None };
            annotateCanvas = new AnnotateCanvas(annotateDoc) { Tool = AnnotateTool.Arrow };
            annotateCanvas.Changed += () => annotateToolbar?.Sync();
            annotateCanvas.SelectionChanged += () => annotateToolbar?.Sync();
            annotateCanvas.TextEditRequested += ShowPinTextEditor;
            annotateCanvas.CommitActiveTextEditRequested += CommitPinTextEditor;

            var innerSurface = new Grid { Width = cleanImage.PixelWidth, Height = cleanImage.PixelHeight };
            innerSurface.Children.Add(annotateCanvas);
            innerSurface.Children.Add(annotateTextOverlay);
            var viewbox = new Viewbox { Stretch = Stretch.Uniform, Child = innerSurface };
            annotateHost.Children.Clear();
            annotateHost.Children.Add(viewbox);
        }

        preAnnotateSnapshot = annotateDoc.Save();
        isAnnotating = true;
        moveBar.SetHovered(false, ghost.IsActive, isAnnotating: true);

        // 编辑期隐藏美化边距，保证标注画布与干净原图像素 1:1 对齐。
        if (isBeautified)
        {
            ApplyDisplayedImage(annotatedBaseImage);
        }

        viewport.Visibility = Visibility.Collapsed;
        annotateHost.Visibility = Visibility.Visible;
        grid.Visibility = Visibility.Collapsed;

        annotateToolbar = new PinAnnotateToolbarWindow(
            owner: this,
            canvas: annotateCanvas,
            onSelectTool: SelectAnnotateTool,
            onOpenFullEditor: OpenFullEditor,
            onCopy: () => CommitAnnotate(copyAfter: true),
            onCancel: CancelAnnotate,
            onCommit: () => CommitAnnotate(),
            onStyleChanged: SyncActivePinTextEditorAppearance,
            onRefocusEditor: () => { if (textEditor is not null) Dispatcher.BeginInvoke(() => textEditor?.Focus()); },
            isEditingText: () => textEditor is not null);
        annotateToolbar.Show();
        RepositionAnnotateToolbar();
        annotateCanvas.Focus();
    }

    public void CommitAnnotate(bool copyAfter = false)
    {
        if (!isAnnotating || annotateDoc is null) return;
        CommitPinTextEditor();
        annotatedBaseImage = AnnotateRenderer.Export(annotateDoc);
        DetachAnnotateToolbar();
        isAnnotating = false;
        annotateHost.Visibility = Visibility.Collapsed;
        viewport.Visibility = Visibility.Visible;
        grid.Visibility = Visibility.Visible;
        ApplyDisplayedImage(isBeautified ? RenderBeautified(annotatedBaseImage) : annotatedBaseImage);
        if (copyAfter) ClipboardWriter.WriteImage(image, null, ingest: true);
        else hud.Show(new PinHud(PinHudKind.Annotated));
    }

    public void CancelAnnotate()
    {
        if (!isAnnotating || annotateDoc is null) return;
        CancelPinTextEditor();
        if (preAnnotateSnapshot is { } snap)
        {
            annotateDoc.Restore(snap);
            preAnnotateSnapshot = null;
        }
        DetachAnnotateToolbar();
        isAnnotating = false;
        annotateHost.Visibility = Visibility.Collapsed;
        viewport.Visibility = Visibility.Visible;
        grid.Visibility = Visibility.Visible;
        ApplyDisplayedImage(isBeautified ? RenderBeautified(annotatedBaseImage) : annotatedBaseImage);
    }

    private void OpenFullEditor()
    {
        if (isAnnotating) CommitAnnotate();
        OpenInEditor?.Invoke(annotatedBaseImage);
        Close();
    }

    private void SelectAnnotateTool(AnnotateTool tool)
    {
        if (annotateCanvas is null) return;
        CommitPinTextEditor();
        annotateCanvas.Tool = tool;
        annotateToolbar?.Sync();
        annotateCanvas.Focus();
    }

    private void DetachAnnotateToolbar()
    {
        annotateToolbar?.Close();
        annotateToolbar = null;
    }

    private void RepositionAnnotateToolbar()
    {
        if (!isAnnotating || annotateToolbar is null) return;
        var monitor = MonitorHere();
        annotateToolbar.Reposition(ImageFrame(), Dips(monitor.WorkArea, monitor));
    }

    private void ApplyDisplayedImage(BitmapSource next)
    {
        image = next;
        img.Source = image;
        var (scaleX, scaleY) = Native.MonitorDpiScale(MonitorHere().Handle, Scale);
        baseWidth = image.PixelWidth / scaleX;
        baseHeight = image.PixelHeight / scaleY;
        ApplySize();
    }

    private void ShowPinTextEditor(Point at, TextAnnotation t)
    {
        CommitPinTextEditor();
        if (annotateCanvas is null) return;
        textEditorOriginal = t.Text;
        textEditorIsNew = !annotateCanvas.Document.Items.Contains(t);
        annotateCanvas.EditingText = t;

        var box = new TextBox
        {
            Text = t.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)),
            BorderThickness = new Thickness(1),
            Tag = t,
        };
        textEditor = box;
        SyncActivePinTextEditorAppearance();
        annotateTextOverlay.Children.Add(box);

        box.LostKeyboardFocus += (_, e) =>
        {
            if (annotateToolbar?.OwnsFocus(e.NewFocus) == true) return;
            CommitPinTextEditor();
        };
        box.PreviewKeyDown += (_, e) =>
        {
            var isEnter = e.Key is Key.Enter or Key.Return;
            var action = TextAnnotationRules.ResolveEditKey(
                isEnter,
                e.Key == Key.Escape,
                Keyboard.Modifiers.HasFlag(ModifierKeys.Control),
                Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
            switch (action)
            {
                case TextEditKeyAction.Commit:
                    CommitPinTextEditor();
                    annotateCanvas?.Focus();
                    e.Handled = true;
                    break;
                case TextEditKeyAction.Cancel:
                    CancelPinTextEditor();
                    annotateCanvas?.Focus();
                    e.Handled = true;
                    break;
            }
        };

        annotateToolbar?.Sync();
        Dispatcher.BeginInvoke(() =>
        {
            if (textEditor is null) return;
            textEditor.Focus();
            if (!string.IsNullOrEmpty(textEditor.Text)) textEditor.SelectAll();
        });
    }

    private void SyncActivePinTextEditorAppearance()
    {
        if (textEditor is not { Tag: TextAnnotation t } box || annotateCanvas is null) return;
        var origin = annotateCanvas.ToCanvas(t.Origin);
        var size = TextAnnotationRules.ClampFontSize(t.FontSize);
        var (padX, padY) = TextAnnotationRules.LabelPadding(size, t.HasBackground);
        box.FontSize = size;
        box.FontFamily = new FontFamily(t.FontFamilyName);
        box.FontWeight = t.Bold ? FontWeights.SemiBold : FontWeights.Normal;
        box.Foreground = new SolidColorBrush(t.Color);
        box.CaretBrush = new SolidColorBrush(t.Color);
        box.Padding = new Thickness(padX, padY, padX, padY);
        var bgColor = t.HasBackground
            ? t.Background
            : ContrastHalo.IsLightColor(t.Color.R, t.Color.G, t.Color.B)
                ? Color.FromArgb(0xCC, 0x18, 0x18, 0x1B)
                : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF);
        box.Background = new SolidColorBrush(bgColor);
        box.MinWidth = t.MaxWidth is > 0 ? Math.Max(60, t.MaxWidth.Value + padX * 2) : 60;
        box.MaxWidth = t.MaxWidth is > 0
            ? Math.Max(60, t.MaxWidth.Value + padX * 2 + 4)
            : Math.Max(120, cleanImage.PixelWidth - origin.X - 8);
        Canvas.SetLeft(box, origin.X - 1);
        Canvas.SetTop(box, origin.Y - 1);
    }

    private void CommitPinTextEditor()
    {
        if (textEditor is not { } box) return;
        textEditor = null;
        annotateTextOverlay.Children.Remove(box);
        annotateCanvas?.FinishTextEdit((TextAnnotation)box.Tag, box.Text);
        annotateToolbar?.Sync();
    }

    private void CancelPinTextEditor()
    {
        if (textEditor is not { } box) return;
        textEditor = null;
        annotateTextOverlay.Children.Remove(box);
        annotateCanvas?.CancelTextEdit((TextAnnotation)box.Tag, textEditorOriginal, textEditorIsNew);
        annotateToolbar?.Sync();
    }

    public void ToggleBeautify()
    {
        if (isAnnotating) return;
        isBeautified = !isBeautified;
        if (ConfigAccessor?.Invoke() is { } cfg)
        {
            cfg.QuickAccess.PinBeautifyEnabled = isBeautified;
            SaveConfigAction?.Invoke();
        }
        ApplyDisplayedImage(isBeautified ? RenderBeautified(annotatedBaseImage) : annotatedBaseImage);
        hud.Show(new PinHud(PinHudKind.Beautify, Flag: isBeautified));
    }

    private static BitmapSource RenderBeautified(BitmapSource source)
    {
        var idx = ConfigAccessor?.Invoke().QuickAccess.PinBeautifyGradientIndex ?? 1;
        var clamped = Math.Clamp(idx, 0, BackgroundStyle.Presets.Length - 1);
        var (from, to) = BackgroundStyle.Presets[clamped];
        var pad = Math.Clamp(Math.Round(Math.Min(source.PixelWidth, source.PixelHeight) * 0.06), 18, 48);
        var radius = Math.Clamp(Math.Round(pad * 0.42), 8, 18);
        var w = source.PixelWidth + (int)pad * 2;
        var h = source.PixelHeight + (int)pad * 2;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bg = new LinearGradientBrush(from, to, 45);
            dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, w, h), radius + 4, radius + 4);
            var rect = new Rect(pad, pad, source.PixelWidth, source.PixelHeight);
            dc.PushClip(new RectangleGeometry(rect, radius, radius));
            dc.DrawImage(source, rect);
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    private void SetOpacity(double value)
    {
        Opacity = PinOpacity.Clamp(value);
        hud.Show(new PinHud(PinHudKind.Opacity, PinOpacity.Percent(Opacity), ghost.IsActive));
    }

    private void SetGhost(bool on)
    {
        if (on == ghost.IsActive) return;
        if (on)
        {
            Opacity = ghost.Enter(Opacity);
            unlock.Visibility = Visibility.Visible;
            ghostTimer.Start();
            UpdateGhostHitTest();
        }
        else
        {
            Opacity = ghost.Exit(Opacity);
            unlock.Visibility = Visibility.Collapsed;
            ghostTimer.Stop();
            if (hwnd != IntPtr.Zero) Native.SetInputTransparent(hwnd, false);
        }
        hud.Show(new PinHud(PinHudKind.Opacity, PinOpacity.Percent(Opacity), ghost.IsActive));
    }

    /// <summary>穿透时窗口收不到鼠标，所以轮询指针：在右上角热区里或按住 Alt 时临时不穿透，药丸才点得到。</summary>
    private void UpdateGhostHitTest()
    {
        if (!IsVisible || PresentationSource.FromVisual(this) is null) return;
        if (!ghost.IsActive || hwnd == IntPtr.Zero || !Native.GetCursorPos(out var pt)) return;
        var local = PointFromScreen(new Point(pt.X, pt.Y));
        var zone = PinGhostMetrics.HotZone(new PinRect(Inset, Inset, Width - 2 * Inset, Height - 2 * Inset));
        var interactive = zone.Contains(local.X, local.Y) || (Native.GetAsyncKeyState(Native.VK_MENU) & 0x8000) != 0;
        Native.SetInputTransparent(hwnd, !interactive);
    }

    private async Task RecognizeTextAsync()
    {
        hud.Show(new PinHud(PinHudKind.Recognizing));
        var text = "";
        try
        {
            if (OcrService.IsAvailable) text = (await OcrService.RecognizeAsync(image)).Trim();
        }
        catch (Exception e)
        {
            Log.Warn($"Pin OCR failed: {e.Message}");
        }
        if (text.Length == 0)
        {
            hud.Show(new PinHud(PinHudKind.NoText));
            return;
        }
        ClipboardWriter.WriteText(text, ingest: true);
        hud.Show(new PinHud(PinHudKind.CopiedText, text.Split('\n').Length));
    }

    private async Task TranslateTextAsync()
    {
        hud.Show(new PinHud(PinHudKind.Recognizing));
        var text = "";
        try
        {
            if (OcrService.IsAvailable) text = (await OcrService.RecognizeAsync(cleanImage)).Trim();
        }
        catch (Exception e)
        {
            Log.Warn($"Pin translate OCR failed: {e.Message}");
        }
        if (text.Length == 0)
        {
            hud.Show(new PinHud(PinHudKind.NoText));
            return;
        }
        hud.Hide();
        TranslateRecognizedText?.Invoke(text, PhysicalImageRect(), cleanImage);
    }

    private Int32Rect PhysicalImageRect()
    {
        var s = Scale;
        var pad = (int)Math.Round(Inset * s);
        if (hwnd != IntPtr.Zero && Native.GetWindowRect(hwnd, out var wr))
            return new Int32Rect(wr.Left + pad, wr.Top + pad, Math.Max(1, wr.Width - pad * 2), Math.Max(1, wr.Height - pad * 2));
        var frame = ImageFrame();
        return new Int32Rect((int)Math.Round(frame.X * s), (int)Math.Round(frame.Y * s), Math.Max(1, (int)Math.Round(frame.Width * s)), Math.Max(1, (int)Math.Round(frame.Height * s)));
    }

    // ============================================================
    // MARK: - Edge collapse
    // ============================================================

    /// <summary>图像（不含阴影边距）在屏幕上的框，设备无关像素。</summary>
    private PinRect ImageFrame() => new(Left + Inset, Top + Inset, Width - 2 * Inset, Height - 2 * Inset);

    private void OnLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (isAnnotating) return;
        if (e.ClickCount == 2) { Close(); return; }
        double x = Left, y = Top;
        DragMove();
        if (Math.Abs(Left - x) + Math.Abs(Top - y) < DragThreshold) return;
        var monitor = MonitorHere();
        var others = Monitors.All().Where(m => m.Handle != monitor.Handle).Select(m => Dips(m.Bounds, monitor)).ToList();
        if (PinShelfLayout.ShouldSnapToRightShelf(ImageFrame(), Dips(monitor.Bounds, monitor), Dips(monitor.WorkArea, monitor), others))
            TuckToRightShelf();
    }

    public void TuckToRightShelf()
    {
        if (isTuckedInShelf) return;
        if (isAnnotating) CommitAnnotate();
        SetGhost(false);
        var monitor = MonitorHere();
        var dpiScale = Monitors.DpiScale(monitor, Scale);
        var pin = ImageFrame();
        var screen = Dips(monitor.Bounds, monitor);
        var visible = Dips(monitor.WorkArea, monitor);
        isTuckedInShelf = true;
        Hide();
        PinShelfManager.Shared.Tuck(
            new PinShelfEntry(
                id,
                image,
                annotatedBaseImage,
                isBeautified,
                Restore: () => RestoreFromShelf(pin, visible),
                ClosePin: () => { isTuckedInShelf = false; Close(); }),
            screen,
            visible,
            pin.CenterY,
            dpiScale);
    }

    private void RestoreFromShelf(PinRect pin, PinRect visible)
    {
        isTuckedInShelf = false;
        var frame = PinEdgeLayout.RestoredFrame(pin, PinEdge.Right, visible);
        Left = frame.X - Inset;
        Top = frame.Y - Inset;
        Show();
        Activate();
    }

    public void Collapse(PinEdge edge)
    {
        TuckToRightShelf();
    }

    /// <summary>自检用：模拟从暂存架/边缘恢复。</summary>
    public void RestoreForTest()
    {
        if (isTuckedInShelf)
        {
            PinShelfManager.Shared.Restore(id);
            return;
        }
        if (EdgeTab is { } tab) tab.RaiseRestore();
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        void Add(string key, Action action)
        {
            var item = new MenuItem { Header = L10n.T(key) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("pin.copy", () => ClipboardWriter.WriteImage(image, null, ingest: true));
        Add("pin.annotate", () => Perform(PinKey.ToggleAnnotate));
        Add("pin.ocr", () => Perform(PinKey.RecognizeText));
        Add("pin.translate", () => Perform(PinKey.TranslateText));
        Add("pin.edit", OpenFullEditor);
        menu.Items.Add(new Separator());
        var beautifyItem = new MenuItem { Header = L10n.T("pin.beautify"), IsCheckable = true, IsChecked = isBeautified };
        beautifyItem.Click += (_, _) => { ToggleBeautify(); beautifyItem.IsChecked = isBeautified; };
        menu.Items.Add(beautifyItem);
        menu.Opened += (_, _) => beautifyItem.IsChecked = isBeautified;
        Add("pin.collapse", () => Perform(PinKey.Collapse));
        Add("pin.resetZoom", () => ZoomAt(1));
        Add("pin.opacity100", () => SetOpacity(1));
        Add("pin.opacity50", () => SetOpacity(0.5));
        menu.Items.Add(new Separator());
        Add("pin.close", Close);
        return menu;
    }
}
