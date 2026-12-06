/**
 * [INPUT]: 依赖 Annotate/AnnotateDocument、Annotate/AnnotateRenderer
 * [OUTPUT]: AnnotateCanvas（画布元素：按工具创建标注、选择移动、裁剪框、撤销重做、文字输入请求、加水印；双击放大镜换倍率）
 * [POS]: 标注编辑器的交互层。只改 AnnotateDocument 并请求重绘，绘制全部交给 AnnotateRenderer。
 *        画布坐标 = 导出图坐标；底图坐标 = 画布坐标 − 补边 + 裁剪原点。裁剪工具中显示整张底图。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Rockshot.App.Annotate;

internal sealed class AnnotateCanvas : FrameworkElement
{
    private readonly Stack<AnnotateDocument.Snapshot> undo = new();
    private readonly Stack<AnnotateDocument.Snapshot> redo = new();
    private AnnotateTool tool = AnnotateTool.Arrow;
    private Annotation? live;
    private Point? anchor;
    private Point lastMove;
    private Rect? cropDraft;
    private bool movedSelection;

    public AnnotateDocument Document { get; }
    public Annotation? Selected { get; private set; }
    public Color CurrentColor { get; set; } = Color.FromRgb(0xEF, 0x44, 0x44);
    public double CurrentStroke { get; set; } = 4;
    /// <summary>印章工具当前的贴纸键（StampCatalog）。</summary>
    public string CurrentSticker { get; set; } = "approved";

    /// <summary>文档变化（可撤销）后触发。</summary>
    public event Action? Changed;
    /// <summary>需要输入文字：参数为画布坐标与要编辑的文字标注。</summary>
    public event Action<Point, TextAnnotation>? TextEditRequested;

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
            if (tool == AnnotateTool.Crop && value != AnnotateTool.Crop) ApplyCrop();
            tool = value;
            Selected = null;
            if (value == AnnotateTool.Crop)
                cropDraft = Document.Crop is { } c ? new Rect(c.X, c.Y, c.Width, c.Height) : null;
            Cursor = value == AnnotateTool.Select ? Cursors.Arrow : Cursors.Cross;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    private bool ShowFullImage => tool == AnnotateTool.Crop;
    private int Pad => !ShowFullImage && Document.Background.Enabled ? Document.Background.Padding : 0;

    public Point ToImage(Point canvas)
    {
        if (ShowFullImage) return canvas;
        var a = Document.ImageArea;
        return new Point(canvas.X - Pad + a.X, canvas.Y - Pad + a.Y);
    }

    public Point ToCanvas(Point image)
    {
        if (ShowFullImage) return image;
        var a = Document.ImageArea;
        return new Point(image.X + Pad - a.X, image.Y + Pad - a.Y);
    }

    // ============================================================
    // MARK: - Layout & render
    // ============================================================

    protected override Size MeasureOverride(Size availableSize) =>
        ShowFullImage ? new Size(Document.Base.PixelWidth, Document.Base.PixelHeight) : Document.OutputSize;

    protected override void OnRender(DrawingContext dc)
    {
        AnnotateRenderer.Draw(dc, Document, ShowFullImage, live);
        if (Selected is { } s && !ShowFullImage)
        {
            var b = s.Bounds;
            var tl = ToCanvas(b.TopLeft);
            var r = new Rect(tl, b.Size);
            r.Inflate(4, 4);
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), 1) { DashStyle = DashStyles.Dash };
            dc.DrawRectangle(null, pen, r);
        }
        if (ShowFullImage) DrawCropOverlay(dc);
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
        // 三分线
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
        Focus();
        var p = ToImage(e.GetPosition(this));
        anchor = p;
        lastMove = p;
        CaptureMouse();
        switch (tool)
        {
            case AnnotateTool.Select:
                Selected = Document.Items.LastOrDefault(a => a.Hit(p));
                if (Selected is MagnifierAnnotation lens && e.ClickCount == 2)
                {
                    // 双击放大镜：换到下一档倍率
                    Commit(() => lens.Zoom = Rockshot.Core.Annotate.MagnifierMath.NextZoom(lens.Zoom));
                    ReleaseMouseCapture();
                    anchor = null;
                }
                else if (Selected is TextAnnotation text && e.ClickCount == 2)
                {
                    BeginTextEdit(text);
                    ReleaseMouseCapture();
                    anchor = null;
                }
                movedSelection = false;
                break;
            case AnnotateTool.Text:
                var t = new TextAnnotation { Origin = p, Color = CurrentColor, Stroke = CurrentStroke };
                ReleaseMouseCapture();
                anchor = null;
                BeginTextEdit(t);
                break;
            case AnnotateTool.Counter:
                Commit(() => Document.Items.Add(new CounterAnnotation { Center = p, Number = Document.NextCounter, Color = CurrentColor, Stroke = CurrentStroke }));
                anchor = null;
                ReleaseMouseCapture();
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
        if (anchor is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var p = ToImage(e.GetPosition(this));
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
                // 单击放大镜：镜片放到取样点右上方
                var r = m.LensRadius * 1.5;
                m.Lens = m.Source + new Vector(r, -r);
            }
            var b = item is MeasureAnnotation measure ? new Rect(measure.A, measure.B) : item.Bounds;
            var big = item is PenAnnotation or MagnifierAnnotation || b.Width >= 3 || b.Height >= 3;
            if (big) Commit(() => Document.Items.Add(item));
        }
        InvalidateVisual();
    }

    private Annotation? Create(AnnotateTool t, Point p) => t switch
    {
        AnnotateTool.Rectangle => new BoxAnnotation { Kind = BoxKind.Rectangle, Rect = new Rect(p, p), Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.FilledRectangle => new BoxAnnotation { Kind = BoxKind.Filled, Rect = new Rect(p, p), Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Ellipse => new BoxAnnotation { Kind = BoxKind.Ellipse, Rect = new Rect(p, p), Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Blur => new BoxAnnotation { Kind = BoxKind.Blur, Rect = new Rect(p, p) },
        AnnotateTool.Spotlight => new BoxAnnotation { Kind = BoxKind.Spotlight, Rect = new Rect(p, p) },
        AnnotateTool.Arrow => new LineAnnotation { A = p, B = p, Arrow = true, Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Line => new LineAnnotation { A = p, B = p, Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Pen => new PenAnnotation { Points = [p], Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Magnifier => new MagnifierAnnotation { Source = p, Lens = p, Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Measure => new MeasureAnnotation { A = p, B = p, Color = CurrentColor, Stroke = CurrentStroke },
        AnnotateTool.Highlighter => new PenAnnotation { Points = [p], Highlighter = true, Color = Color.FromRgb(0xFA, 0xCC, 0x15) == CurrentColor ? CurrentColor : CurrentColor, Stroke = CurrentStroke },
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
                    // 吸附到 45° 的倍数
                    var v = p - start;
                    var angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
                    p = start + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
                }
                l.B = p;
                break;
            case MagnifierAnnotation m:
                m.Lens = p;
                break;
            case MeasureAnnotation m:
                var (x, y) = Rockshot.Core.Annotate.MeasureMath.Snap(start.X, start.Y, p.X, p.Y, force: shift);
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
        Selected = t;
        TextEditRequested?.Invoke(ToCanvas(t.Origin), t);
    }

    /// <summary>文字输入结束。空文字删除标注。</summary>
    public void FinishTextEdit(TextAnnotation t, string text)
    {
        var exists = Document.Items.Contains(t);
        if (text.Trim().Length == 0)
        {
            if (exists) Commit(() => Document.Items.Remove(t));
            return;
        }
        Commit(() =>
        {
            t.Text = text;
            if (!exists) Document.Items.Add(t);
        });
    }

    public void DeleteSelected()
    {
        if (Selected is not { } s) return;
        Commit(() => Document.Items.Remove(s));
        Selected = null;
        InvalidateVisual();
    }

    /// <summary>改颜色或线宽：同时作用于选中的标注。</summary>
    public void ApplyStyle()
    {
        if (Selected is { } s)
        {
            Commit(() =>
            {
                s.Color = CurrentColor;
                s.Stroke = CurrentStroke;
            });
        }
    }

    /// <summary>加一层覆盖当前图片区域的水印。</summary>
    public void AddWatermark(string text, Rockshot.Core.Annotate.WatermarkStyle style)
    {
        var a = Document.ImageArea;
        Commit(() => Document.Items.Add(new WatermarkAnnotation
        {
            Text = text, Style = style, Area = new Rect(a.X, a.Y, a.Width, a.Height), Color = CurrentColor, Stroke = CurrentStroke,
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
        PushUndo();
        change();
        InvalidateMeasure();
        InvalidateVisual();
        Changed?.Invoke();
    }

    private void PushUndo()
    {
        undo.Push(Document.Save());
        redo.Clear();
    }

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    public void Undo()
    {
        if (undo.Count == 0) return;
        redo.Push(Document.Save());
        Document.Restore(undo.Pop());
        Selected = null;
        InvalidateMeasure();
        InvalidateVisual();
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (redo.Count == 0) return;
        undo.Push(Document.Save());
        Document.Restore(redo.Pop());
        Selected = null;
        InvalidateMeasure();
        InvalidateVisual();
        Changed?.Invoke();
    }
}
