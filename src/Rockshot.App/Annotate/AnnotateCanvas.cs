/**
 * [INPUT]: 依赖 Annotate/AnnotateDocument、Annotate/AnnotateRenderer、Rockshot.Core.Annotate（TextAnnotationRules、ArrowGeometryMath、MagnifierMath、MeasureMath）
 * [OUTPUT]: AnnotateCanvas（交互画布主分部：工具状态机、序号拖拽箭头、原位改字框选、复制/微移/旋转翻转、上下文样式应用、撤销重做）
 * [POS]: 标注编辑器的交互层主文件（手柄绘制与拖拽在 AnnotateCanvas.Handles.cs）。
 *        只改 AnnotateDocument 并请求重绘，绘制全部交给 AnnotateRenderer（隐藏 EditingText 杜绝重影）。
 *        画布坐标 = 导出图坐标；底图坐标 = 画布坐标 − 补边 + 裁剪原点。裁剪工具中显示整张底图。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Rockshot.Core.Annotate;

namespace Rockshot.App.Annotate;

internal sealed partial class AnnotateCanvas : FrameworkElement
{
    private const double HandleHitRadius = 10;
    private const double TextDragCreateThreshold = 12;

    private readonly Stack<AnnotateDocument.Snapshot> undo = new();
    private readonly Stack<AnnotateDocument.Snapshot> redo = new();
    private AnnotateTool tool = AnnotateTool.Arrow;
    private Annotation? live;
    private Point? anchor;
    private Point lastMove;
    private Rect? cropDraft;
    private Rect? inPlaceDraft;
    private Point? textCreateOrigin;
    private Rect? textCreatePreview;
    private bool movedSelection;

    private TextAnnotation? editingText;
    private TextAnnotation? editBackup;
    private Annotation? copiedAnnotation;

    public AnnotateDocument Document { get; }
    public Annotation? Selected { get; private set; }
    public Color CurrentColor { get; set; } = Color.FromRgb(0xEF, 0x44, 0x44);
    public double CurrentStroke { get; set; } = 4;
    public double CurrentFontSize { get; set; } = TextAnnotationRules.DefaultFontSize;
    public string CurrentFontFamily { get; set; } = TextAnnotationRules.DefaultFontFamily;
    public bool CurrentTextBold { get; set; } = true;
    public Color CurrentTextBackground { get; set; } = Colors.Transparent;
    public ArrowPathStyle CurrentArrowPath { get; set; } = ArrowPathStyle.Straight;
    public ArrowBodyStyle CurrentArrowBody { get; set; } = ArrowBodyStyle.Tapered;
    public bool CurrentArrowOutline { get; set; } = true;
    public LineDashStyle CurrentDashStyle { get; set; } = LineDashStyle.Solid;
    public BlurStyle CurrentBlurStyle { get; set; } = BlurStyle.Pixelated;
    /// <summary>印章工具当前的贴纸键（StampCatalog）。</summary>
    public string CurrentSticker { get; set; } = "approved";
    public double CurrentRectCornerRadius { get; set; } = 3;
    public double CurrentFilledCornerRadius { get; set; } = 3;
    public int CurrentBlurIntensity { get; set; } = 10;
    public double CurrentSpotlightOpacity { get; set; } = 0.60;
    public double CurrentSpotlightCornerRadius { get; set; } = 6;
    public double CurrentMagnifierZoom { get; set; } = MagnifierMath.DefaultZoom;
    public double CurrentWatermarkOpacity { get; set; } = WatermarkLayout.DefaultOpacity;

    public TextAnnotation? EditingText
    {
        get => editingText;
        set
        {
            if (ReferenceEquals(editingText, value)) return;
            editingText = value;
            InvalidateVisual();
        }
    }

    /// <summary>文档变化（可撤销）后触发。</summary>
    public event Action? Changed;
    /// <summary>选中对象或上下文样式状态变化时触发。</summary>
    public event Action? SelectionChanged;
    /// <summary>需要输入文字：参数为画布坐标与要编辑的文字标注。</summary>
    public event Action<Point, TextAnnotation>? TextEditRequested;
    /// <summary>画布点击时若正处于内联文字编辑，请宿主先提交当前编辑。</summary>
    public event Action? CommitActiveTextEditRequested;
    /// <summary>原位改字工具点选或框选完成（底图像素坐标）。</summary>
    public event Action<Rect>? InPlaceTextRequested;
    /// <summary>滚轮调节参数后的紧凑提示胶囊请求。</summary>
    public event Action<WheelHudInfo>? WheelHudRequested;
    /// <summary>用户调整工具默认样式（含选中态与滚轮调节）时触发，供宿主持久化。</summary>
    public event Action? DefaultsChanged;

    public AnnotateCanvas(AnnotateDocument document)
    {
        Document = document;
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Cross;
    }

    public AnnotateTool Tool
    {
        get => tool;
        set
        {
            FlushWheelTransaction();
            if (tool == AnnotateTool.Crop && value != AnnotateTool.Crop) ApplyCrop();
            tool = value;
            inPlaceDraft = null;
            textCreateOrigin = null;
            textCreatePreview = null;
            ResetActiveHandle();
            if (value != AnnotateTool.Text && value != AnnotateTool.Select) SetSelected(null);
            if (value == AnnotateTool.Crop)
                cropDraft = Document.Crop is { } c ? new Rect(c.X, c.Y, c.Width, c.Height) : null;
            Cursor = DefaultCursor(value);
            InvalidateMeasure();
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }
    }

    private bool ShowFullImage => tool == AnnotateTool.Crop;

    public Point ToImage(Point canvas)
    {
        if (ShowFullImage) return canvas;
        var a = Document.ImageArea;
        var imgRect = Document.ComputeBackdropLayout().ImageRect;
        return new Point(canvas.X - imgRect.X + a.X, canvas.Y - imgRect.Y + a.Y);
    }

    public Point ToCanvas(Point image)
    {
        if (ShowFullImage) return image;
        var a = Document.ImageArea;
        var imgRect = Document.ComputeBackdropLayout().ImageRect;
        return new Point(image.X + imgRect.X - a.X, image.Y + imgRect.Y - a.Y);
    }

    private void SetSelected(Annotation? value)
    {
        if (ReferenceEquals(Selected, value)) return;
        FlushWheelTransaction();
        Selected = value;
        switch (value)
        {
            case TextAnnotation text:
                CurrentColor = text.Color;
                CurrentFontSize = TextAnnotationRules.ClampFontSize(text.FontSize);
                CurrentFontFamily = text.FontFamilyName;
                CurrentTextBold = text.Bold;
                CurrentTextBackground = text.Background;
                break;
            case LineAnnotation line:
                CurrentColor = line.Color;
                CurrentStroke = line.Stroke;
                CurrentDashStyle = line.DashStyle;
                if (line.Arrow)
                {
                    CurrentArrowPath = line.PathStyle;
                    CurrentArrowBody = line.BodyStyle;
                    CurrentArrowOutline = line.Outline;
                }
                break;
            case BoxAnnotation box:
                CurrentColor = box.Color;
                CurrentStroke = box.Stroke;
                if (box.Kind == BoxKind.Blur)
                {
                    CurrentBlurStyle = box.BlurStyle;
                    CurrentBlurIntensity = box.BlurIntensity;
                }
                else if (box.Kind == BoxKind.Filled)
                {
                    CurrentFilledCornerRadius = box.CornerRadius;
                }
                else if (box.Kind == BoxKind.Spotlight)
                {
                    CurrentSpotlightOpacity = box.SpotlightOpacity;
                    CurrentSpotlightCornerRadius = box.CornerRadius;
                }
                else if (box.Kind is BoxKind.Rectangle or BoxKind.Ellipse)
                {
                    CurrentDashStyle = box.DashStyle;
                    if (box.Kind == BoxKind.Rectangle) CurrentRectCornerRadius = box.CornerRadius;
                }
                break;
            case CounterAnnotation counter:
                CurrentColor = counter.Color;
                CurrentStroke = counter.Stroke;
                break;
            case MagnifierAnnotation mag:
                CurrentColor = mag.Color;
                CurrentStroke = mag.Stroke;
                CurrentMagnifierZoom = mag.Zoom;
                break;
            case StampAnnotation stamp:
                CurrentColor = stamp.Color;
                CurrentStroke = stamp.Stroke;
                CurrentSticker = stamp.Sticker;
                break;
            case WatermarkAnnotation wm:
                CurrentColor = wm.Color;
                CurrentWatermarkOpacity = wm.Opacity;
                break;
        }
        SelectionChanged?.Invoke();
    }

    public void ClearSelection()
    {
        if (Selected is null) return;
        SetSelected(null);
        InvalidateVisual();
    }

    private static Cursor DefaultCursor(AnnotateTool t) => t switch
    {
        AnnotateTool.Select => Cursors.Arrow,
        AnnotateTool.Text => Cursors.IBeam,
        _ => Cursors.Cross,
    };

    // ============================================================
    // MARK: - Layout & render
    // ============================================================

    protected override Size MeasureOverride(Size availableSize) =>
        ShowFullImage ? new Size(Document.Base.PixelWidth, Document.Base.PixelHeight) : Document.OutputSize;

    protected override void OnRender(DrawingContext dc)
    {
        AnnotateRenderer.Draw(dc, Document, ShowFullImage, live, editingText);

        if (!ShowFullImage && Selected is { } s && !ReferenceEquals(s, editingText))
            DrawSelectionChrome(dc, s);

        if (!ShowFullImage && textCreatePreview is { Width: >= 4, Height: >= 4 } draftText)
            DrawPreviewBox(dc, draftText, Color.FromArgb(0x14, 0x3B, 0x82, 0xF6));

        if (!ShowFullImage && inPlaceDraft is { } ip && (ip.Width >= 2 || ip.Height >= 2))
            DrawPreviewBox(dc, ip, Color.FromArgb(0x1E, 0x3B, 0x82, 0xF6));

        if (ShowFullImage) DrawCropOverlay(dc);
    }

    private void DrawPreviewBox(DrawingContext dc, Rect imageRect, Color fillColor)
    {
        var r = new Rect(ToCanvas(imageRect.TopLeft), imageRect.Size);
        var fill = new SolidColorBrush(fillColor);
        fill.Freeze();
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), 1.5) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        dc.DrawRoundedRectangle(fill, pen, r, 3, 3);
    }

    private void DrawCropOverlay(DrawingContext dc)
    {
        var full = new Rect(0, 0, Document.Base.PixelWidth, Document.Base.PixelHeight);
        var crop = cropDraft ?? full;
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry(full));
        group.Children.Add(new RectangleGeometry(crop));
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), null, group);
        dc.DrawRectangle(null, new Pen(Brushes.White, 1.5), crop);
        var thin = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), 1);
        for (var i = 1; i <= 2; i++)
        {
            dc.DrawLine(thin, new Point(crop.X + crop.Width * i / 3, crop.Y), new Point(crop.X + crop.Width * i / 3, crop.Bottom));
            dc.DrawLine(thin, new Point(crop.X, crop.Y + crop.Height * i / 3), new Point(crop.Right, crop.Y + crop.Height * i / 3));
        }
    }

    // ============================================================
    // MARK: - Mouse
    // ============================================================

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (editingText is not null)
        {
            // 先提交当前内联编辑并保留选中态，避免同一次点击误建新的空文本框
            CommitActiveTextEditRequested?.Invoke();
            Focus();
            e.Handled = true;
            return;
        }

        Focus();
        var p = ToImage(e.GetPosition(this));
        anchor = p;
        lastMove = p;

        if (!ShowFullImage && TryBeginHandleDrag(p))
        {
            movedSelection = false;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        CaptureMouse();
        switch (tool)
        {
            case AnnotateTool.Select:
                SetSelected(Document.Items.LastOrDefault(a => a.Hit(p)));
                if (Selected is MagnifierAnnotation lens && e.ClickCount == 2)
                {
                    Commit(() => lens.Zoom = MagnifierMath.NextZoom(lens.Zoom));
                    ReleaseMouseCapture();
                    anchor = null;
                }
                else if (Selected is TextAnnotation text && e.ClickCount == 2)
                {
                    ReleaseMouseCapture();
                    anchor = null;
                    BeginTextEdit(text);
                }
                movedSelection = false;
                break;
            case AnnotateTool.Text:
                var hitText = Document.Items.OfType<TextAnnotation>().LastOrDefault(a => a.Hit(p));
                if (hitText is not null)
                {
                    ReleaseMouseCapture();
                    anchor = null;
                    BeginTextEdit(hitText);
                }
                else
                {
                    SetSelected(null);
                    textCreateOrigin = p;
                    textCreatePreview = null;
                }
                break;
            case AnnotateTool.EditImageText:
                SetSelected(null);
                inPlaceDraft = new Rect(p, p);
                break;
            case AnnotateTool.Counter:
                live = new CounterAnnotation { Center = p, Number = Document.NextCounter, Color = CurrentColor, Stroke = CurrentStroke };
                break;
            case AnnotateTool.Stamp:
                Commit(() => Document.Items.Add(new StampAnnotation { Center = p, Sticker = CurrentSticker, Color = CurrentColor, Stroke = CurrentStroke }));
                anchor = null;
                ReleaseMouseCapture();
                break;
            case AnnotateTool.Crop:
                cropDraft = null;
                break;
            default:
                live = Create(tool, p);
                break;
        }
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = ToImage(e.GetPosition(this));

        if (anchor is not { } start || e.LeftButton != MouseButtonState.Pressed)
        {
            UpdateHoverCursor(p);
            return;
        }

        if (HasActiveHandle)
        {
            if (!movedSelection)
            {
                PushUndo();
                movedSelection = true;
            }
            ApplyHandleDrag(p);
            lastMove = p;
            InvalidateVisual();
            return;
        }

        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (tool)
        {
            case AnnotateTool.Select when Selected is not null:
                if (!movedSelection)
                {
                    PushUndo();
                    movedSelection = true;
                }
                Selected.Offset(p - lastMove);
                break;
            case AnnotateTool.Text when textCreateOrigin is { } dragStart:
                textCreatePreview = (p - dragStart).Length >= TextDragCreateThreshold
                    ? ClampToImage(new Rect(dragStart, p))
                    : null;
                break;
            case AnnotateTool.EditImageText:
                inPlaceDraft = ClampToImage(new Rect(start, p));
                break;
            case AnnotateTool.Crop:
                var full = new Rect(0, 0, Document.Base.PixelWidth, Document.Base.PixelHeight);
                cropDraft = Rect.Intersect(new Rect(start, p), full);
                break;
            default:
                Update(live, start, p, shift);
                break;
        }
        lastMove = p;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        if (anchor is null) return;
        anchor = null;

        if (HasActiveHandle)
        {
            ResetActiveHandle();
            if (movedSelection)
            {
                Changed?.Invoke();
                SelectionChanged?.Invoke();
            }
            InvalidateVisual();
            return;
        }

        if (tool == AnnotateTool.Text && textCreateOrigin is { } start)
        {
            var preview = textCreatePreview;
            textCreateOrigin = null;
            textCreatePreview = null;
            var (padX, _) = TextAnnotationRules.LabelPadding(CurrentFontSize, CurrentTextBackground.A > 0);
            var hasBox = preview is { Width: >= TextDragCreateThreshold };
            var t = new TextAnnotation
            {
                Origin = ClampTextOrigin(hasBox ? preview!.Value.TopLeft : start),
                Color = CurrentColor,
                Stroke = CurrentStroke,
                FontSize = TextAnnotationRules.ClampFontSize(CurrentFontSize),
                FontFamilyName = CurrentFontFamily,
                Bold = CurrentTextBold,
                Background = CurrentTextBackground,
                MaxWidth = hasBox ? Math.Max(TextAnnotationRules.MinBoxWidth, preview!.Value.Width - padX * 2) : null,
            };
            BeginTextEdit(t);
            InvalidateVisual();
            return;
        }

        if (tool == AnnotateTool.EditImageText && inPlaceDraft is { } region)
        {
            inPlaceDraft = null;
            InvalidateVisual();
            InPlaceTextRequested?.Invoke(region);
            return;
        }

        if (tool == AnnotateTool.Select)
        {
            if (movedSelection) Changed?.Invoke();
        }
        else if (live is not null)
        {
            var item = live;
            live = null;
            if (item is MagnifierAnnotation m && (m.Lens - m.Source).Length < 8)
            {
                var r = m.LensRadius * 1.5;
                m.Lens = m.Source + new Vector(r, -r);
            }
            var b = item is MeasureAnnotation measure ? new Rect(measure.A, measure.B) : item.Bounds;
            var big = item is PenAnnotation or MagnifierAnnotation or CounterAnnotation || b.Width >= 3 || b.Height >= 3;
            if (big) Commit(() => Document.Items.Add(item));
        }
        InvalidateVisual();
    }

    private Rect ClampToImage(Rect r)
    {
        var area = Document.ImageArea;
        var bounds = new Rect(area.X, area.Y, area.Width, area.Height);
        var clamped = Rect.Intersect(r, bounds);
        return clamped.IsEmpty ? new Rect(Math.Clamp(r.X, bounds.Left, bounds.Right), Math.Clamp(r.Y, bounds.Top, bounds.Bottom), 0, 0) : clamped;
    }

    private Point ClampTextOrigin(Point p)
    {
        var area = Document.ImageArea;
        var maxX = Math.Max(area.X, area.X + area.Width - 36);
        var maxY = Math.Max(area.Y, area.Y + area.Height - 28);
        return new Point(Math.Clamp(p.X, area.X, maxX), Math.Clamp(p.Y, area.Y, maxY));
    }

    private Annotation? Create(AnnotateTool t, Point p) => t switch
    {
        AnnotateTool.Rectangle => new BoxAnnotation { Kind = BoxKind.Rectangle, Rect = new Rect(p, p), Color = CurrentColor, Stroke = CurrentStroke, DashStyle = CurrentDashStyle, CornerRadius = CurrentRectCornerRadius },
        AnnotateTool.FilledRectangle => new BoxAnnotation { Kind = BoxKind.Filled, Rect = new Rect(p, p), Color = CurrentColor, Stroke = CurrentStroke, CornerRadius = CurrentFilledCornerRadius },
        AnnotateTool.Ellipse => new BoxAnnotation { Kind = BoxKind.Ellipse, Rect = new Rect(p, p), Color = CurrentColor, Stroke = CurrentStroke, DashStyle = CurrentDashStyle },
        AnnotateTool.Blur => new BoxAnnotation { Kind = BoxKind.Blur, Rect = new Rect(p, p), BlurStyle = CurrentBlurStyle, BlurIntensity = CurrentBlurIntensity },
        AnnotateTool.Spotlight => new BoxAnnotation { Kind = BoxKind.Spotlight, Rect = new Rect(p, p), CornerRadius = CurrentSpotlightCornerRadius, SpotlightOpacity = CurrentSpotlightOpacity },
        AnnotateTool.Arrow => new LineAnnotation
        {
            A = p, B = p, Arrow = true,
            PathStyle = CurrentArrowPath, BodyStyle = CurrentArrowBody, Outline = CurrentArrowOutline,
            DashStyle = CurrentDashStyle, Color = CurrentColor, Stroke = CurrentStroke,
        },
        AnnotateTool.Line => new LineAnnotation { A = p, B = p, DashStyle = CurrentDashStyle, Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Pen => new PenAnnotation { Points = [p], Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Magnifier => new MagnifierAnnotation { Source = p, Lens = p, Color = CurrentColor, Stroke = CurrentStroke, Zoom = CurrentMagnifierZoom },
        AnnotateTool.Measure => new MeasureAnnotation { A = p, B = p, Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Highlighter => new PenAnnotation { Points = [p], Highlighter = true, Color = CurrentColor, Stroke = CurrentStroke },
        _ => null,
    };

    private static void Update(Annotation? a, Point start, Point p, bool shift)
    {
        switch (a)
        {
            case BoxAnnotation b:
                if (shift)
                {
                    var side = Math.Max(Math.Abs(p.X - start.X), Math.Abs(p.Y - start.Y));
                    p = new Point(start.X + Math.Sign(p.X - start.X) * side, start.Y + Math.Sign(p.Y - start.Y) * side);
                }
                b.Rect = new Rect(start, p);
                break;
            case LineAnnotation l:
                if (shift)
                {
                    var v = p - start;
                    var angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
                    p = start + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
                }
                l.B = p;
                break;
            case CounterAnnotation c:
                c.ArrowTarget = (p - start).Length > c.Radius + 4 ? p : null;
                break;
            case MagnifierAnnotation m:
                m.Lens = p;
                break;
            case MeasureAnnotation m:
                var (x, y) = MeasureMath.Snap(start.X, start.Y, p.X, p.Y, force: shift);
                m.B = new Point(x, y);
                break;
            case PenAnnotation pen:
                if (shift && pen.Points.Count > 0) pen.Points = [pen.Points[0], p];
                else if ((pen.Points[^1] - p).Length >= 1) pen.Points.Add(p);
                break;
        }
    }

    // ============================================================
    // MARK: - Commands
    // ============================================================

    public void BeginTextEdit(TextAnnotation t)
    {
        editBackup = Document.Items.Contains(t) ? (TextAnnotation)t.Clone() : null;
        SetSelected(t);
        EditingText = t;
        TextEditRequested?.Invoke(ToCanvas(t.Origin), t);
    }

    /// <summary>文字输入完成：空文字删除，无改动不入撤销栈。</summary>
    public void FinishTextEdit(TextAnnotation t, string text)
    {
        var backup = editBackup;
        editBackup = null;
        EditingText = null;
        var exists = Document.Items.Contains(t);

        if (string.IsNullOrWhiteSpace(text))
        {
            if (exists) Commit(() => Document.Items.Remove(t));
            SetSelected(null);
            InvalidateVisual();
            return;
        }

        if (exists && backup is not null)
        {
            var changed = backup.Text != text
                || backup.Color != t.Color
                || Math.Abs(backup.FontSize - t.FontSize) > 0.01
                || backup.FontFamilyName != t.FontFamilyName
                || backup.Bold != t.Bold
                || backup.Background != t.Background
                || backup.MaxWidth != t.MaxWidth
                || backup.MinHeight != t.MinHeight;
            if (!changed)
            {
                SetSelected(t);
                InvalidateVisual();
                return;
            }
            var nextColor = t.Color; var nextSize = t.FontSize; var nextFont = t.FontFamilyName;
            var nextBold = t.Bold; var nextBg = t.Background; var nextMaxW = t.MaxWidth; var nextMinH = t.MinHeight;
            CopyTextProps(backup, t);
            Commit(() =>
            {
                t.Text = text; t.Color = nextColor; t.FontSize = nextSize;
                t.FontFamilyName = nextFont; t.Bold = nextBold; t.Background = nextBg; t.MaxWidth = nextMaxW; t.MinHeight = nextMinH;
            });
            SetSelected(t);
            return;
        }

        Commit(() =>
        {
            t.Text = text;
            if (!exists) Document.Items.Add(t);
        });
        SetSelected(t);
    }

    /// <summary>取消文字编辑：新建项丢弃，已有项完整恢复文本与样式。</summary>
    public void CancelTextEdit(TextAnnotation t, string originalText, bool isNew)
    {
        var backup = editBackup;
        editBackup = null;
        EditingText = null;

        if (isNew)
        {
            Document.Items.Remove(t);
            SetSelected(null);
        }
        else
        {
            if (backup is not null) CopyTextProps(backup, t);
            else t.Text = originalText;
            SetSelected(t);
        }
        InvalidateVisual();
    }

    private static void CopyTextProps(TextAnnotation from, TextAnnotation to)
    {
        to.Origin = from.Origin; to.Text = from.Text; to.Color = from.Color; to.FontSize = from.FontSize;
        to.FontFamilyName = from.FontFamilyName; to.Bold = from.Bold; to.Background = from.Background;
        to.MaxWidth = from.MaxWidth; to.MinHeight = from.MinHeight;
    }

    private void ApplyCurrentTextStyleTo(TextAnnotation target)
    {
        target.Color = CurrentColor;
        target.FontSize = TextAnnotationRules.ClampFontSize(CurrentFontSize);
        target.FontFamilyName = CurrentFontFamily;
        target.Bold = CurrentTextBold;
        target.Background = CurrentTextBackground;
    }

    public void DeleteSelected()
    {
        if (Selected is not { } s) return;
        Commit(() => Document.Items.Remove(s));
        SetSelected(null);
        InvalidateVisual();
    }

    public void DuplicateSelected()
    {
        if (editingText is not null || Selected is not { } s) return;
        var copy = s.Clone();
        copy.Offset(new Vector(16, 16));
        if (copy is CounterAnnotation c) c.Number = Document.NextCounter;
        Commit(() => Document.Items.Add(copy));
        SetSelected(copy);
        InvalidateVisual();
    }

    public bool CopySelected()
    {
        if (editingText is not null || Selected is not { } s) return false;
        copiedAnnotation = s.Clone();
        return true;
    }

    public bool PasteCopied()
    {
        if (editingText is not null || copiedAnnotation is null) return false;
        var pasted = copiedAnnotation.Clone();
        pasted.Offset(new Vector(16, 16));
        if (pasted is CounterAnnotation c) c.Number = Document.NextCounter;
        Commit(() => Document.Items.Add(pasted));
        copiedAnnotation = pasted.Clone();
        SetSelected(pasted);
        InvalidateVisual();
        return true;
    }

    public void NudgeSelected(double dx, double dy)
    {
        if (editingText is not null || Selected is not { } s) return;
        Commit(() => s.Offset(new Vector(dx, dy)));
    }

    public void TransformImage(ImageTransformKind kind)
    {
        Commit(() => Document.Transform(kind));
        cropDraft = null;
        SetSelected(null);
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>改颜色或线宽：同时作用于选中的标注；正在编辑文字时直接改前景不中断输入。</summary>
    public void ApplyStyle()
    {
        if (editingText is not null) { editingText.Color = CurrentColor; InvalidateVisual(); return; }
        if (Selected is { } s) Commit(() => { s.Color = CurrentColor; s.Stroke = CurrentStroke; });
    }

    /// <summary>应用箭头路径/样式/描边、虚线与打码样式到当前选中标注（一步撤销）。</summary>
    public void ApplyContextStyle()
    {
        switch (Selected)
        {
            case LineAnnotation l:
                if (l.Arrow)
                {
                    if (l.PathStyle == CurrentArrowPath && l.BodyStyle == CurrentArrowBody
                        && l.Outline == CurrentArrowOutline && l.DashStyle == CurrentDashStyle) return;
                    Commit(() =>
                    {
                        if (l.PathStyle != CurrentArrowPath) l.ControlPoint = null;
                        l.PathStyle = CurrentArrowPath;
                        l.BodyStyle = CurrentArrowBody;
                        l.Outline = CurrentArrowOutline;
                        l.DashStyle = CurrentDashStyle;
                    });
                }
                else if (l.DashStyle != CurrentDashStyle)
                {
                    Commit(() => l.DashStyle = CurrentDashStyle);
                }
                break;
            case BoxAnnotation { Kind: BoxKind.Blur } b:
                if (b.BlurStyle != CurrentBlurStyle) Commit(() => b.BlurStyle = CurrentBlurStyle);
                break;
            case BoxAnnotation { Kind: BoxKind.Rectangle or BoxKind.Ellipse } b:
                if (b.DashStyle != CurrentDashStyle) Commit(() => b.DashStyle = CurrentDashStyle);
                break;
        }
    }

    /// <summary>应用文字专属样式（字号、字体、粗体、背景胶囊、颜色）。编辑中或滑块拖动预览时不产生冗余撤销。</summary>
    public void ApplyTextStyle(bool recordUndo = true)
    {
        var target = editingText ?? Selected as TextAnnotation;
        if (target is null) return;
        if (editingText is not null || !recordUndo) { ApplyCurrentTextStyleTo(target); InvalidateVisual(); return; }
        Commit(() => ApplyCurrentTextStyleTo(target));
    }

    /// <summary>加一层覆盖当前图片区域的水印。</summary>
    public void AddWatermark(string text, WatermarkStyle style)
    {
        var a = Document.ImageArea;
        Commit(() => Document.Items.Add(new WatermarkAnnotation
        {
            Text = text, Style = style, Opacity = CurrentWatermarkOpacity, Area = new Rect(a.X, a.Y, a.Width, a.Height), Color = CurrentColor, Stroke = CurrentStroke,
        }));
    }

    public void SetBackground(BackgroundStyle style) => Commit(() => Document.Background = style);

    public void SetAdjustments(Rockshot.Core.Media.ImageAdjustments value)
    {
        if (value != Document.Adjustments) Commit(() => Document.Adjustments = value);
    }

    public void ApplyCrop()
    {
        if (cropDraft is { } r && r.Width >= 4 && r.Height >= 4)
        {
            var rect = new Int32Rect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
            if (Document.Crop != rect) Commit(() => Document.Crop = rect);
        }
        cropDraft = null;
    }

    public void ResetCrop()
    {
        cropDraft = null;
        if (Document.Crop is not null) Commit(() => Document.Crop = null);
    }

    public void Commit(Action change)
    {
        FlushWheelTransaction();
        PushUndo();
        change();
        InvalidateMeasure();
        InvalidateVisual();
        Changed?.Invoke();
    }

    private void PushUndo()
    {
        FlushWheelTransaction();
        undo.Push(Document.Save());
        redo.Clear();
    }

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    public void Undo()
    {
        FlushWheelTransaction();
        if (undo.Count == 0) return;
        redo.Push(Document.Save());
        Document.Restore(undo.Pop());
        SetSelected(null);
        InvalidateMeasure();
        InvalidateVisual();
        Changed?.Invoke();
    }

    public void Redo()
    {
        FlushWheelTransaction();
        if (redo.Count == 0) return;
        undo.Push(Document.Save());
        Document.Restore(redo.Pop());
        SetSelected(null);
        InvalidateMeasure();
        InvalidateVisual();
        Changed?.Invoke();
    }
}
