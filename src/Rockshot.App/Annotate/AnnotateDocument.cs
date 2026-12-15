/**
 * [INPUT]: 依赖 WPF DrawingContext、Annotate/BackgroundStyle、Rockshot.Core.Annotate（TextAnnotationRules、ArrowGeometryMath、ImageTransformMath）、Rockshot.Core.Media.ImageAdjust
 * [OUTPUT]: AnnotateTool、Annotation 及子类（Box 含虚线/打码样式、Line 含弯箭/锥形/虚线、Pen、Text、Patch、Counter 含指针箭头）、AnnotateDocument（含可撤销的旋转/翻转 Transform）
 * [POS]: 标注编辑器的数据模型。坐标一律是底图像素；TextAnnotation.Origin 恒为外框左上角（Bounds.TopLeft == Origin），与内联 TextBox 像素对齐；渲染交给 AnnotateRenderer。
 *        撤销靠整份快照（含 Base 位图引用，旋转/翻转一步可撤销），不做命令对象。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.Core.Annotate;
using Rockshot.Core.Media;

namespace Rockshot.App.Annotate;

internal enum AnnotateTool
{
    Select, Rectangle, FilledRectangle, Ellipse, Arrow, Line, Pen, Highlighter, Text, Counter, Blur, Spotlight, Crop,
    Magnifier, Measure, Stamp, EditImageText,
}

internal enum BoxKind { Rectangle, Filled, Ellipse, Blur, Spotlight }

internal abstract class Annotation
{
    public Color Color { get; set; } = Color.FromRgb(0xEF, 0x44, 0x44);
    public double Stroke { get; set; } = 4;
    public abstract Rect Bounds { get; }
    public abstract void Offset(Vector v);
    public abstract Annotation Clone();
    public virtual bool Hit(Point p) => Inflate(Bounds, Math.Max(6, Stroke)).Contains(p);

    protected static Rect Inflate(Rect r, double d) { r.Inflate(d, d); return r; }
    protected Brush Fill => Freeze(new SolidColorBrush(Color));
    protected Pen Pen => Freeze(new Pen(Fill, Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    protected static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

internal sealed class BoxAnnotation : Annotation
{
    public BoxKind Kind { get; set; }
    public Rect Rect { get; set; }
    public LineDashStyle DashStyle { get; set; } = LineDashStyle.Solid;
    public BlurStyle BlurStyle { get; set; } = BlurStyle.Pixelated;
    public double CornerRadius { get; set; } = 3;
    public int BlurIntensity { get; set; } = 10;
    public double SpotlightOpacity { get; set; } = 0.60;
    public override Rect Bounds => Rect;
    public override void Offset(Vector v) => Rect = Rect.Offset(Rect, v);
    public override Annotation Clone() => (BoxAnnotation)MemberwiseClone();

    public override bool Hit(Point p) => Kind switch
    {
        // 空心框只在边上可点中，便于点中框里的其他标注
        BoxKind.Rectangle or BoxKind.Ellipse => Inflate(Rect, Stroke + 4).Contains(p) && !Deflate(Rect, Stroke + 6).Contains(p),
        _ => Rect.Contains(p),
    };

    private static Rect Deflate(Rect r, double d) =>
        r.Width > 2 * d && r.Height > 2 * d ? new Rect(r.X + d, r.Y + d, r.Width - 2 * d, r.Height - 2 * d) : Rect.Empty;
}

internal sealed class LineAnnotation : Annotation
{
    public Point A { get; set; }
    public Point B { get; set; }
    public bool Arrow { get; set; }
    public bool Outline { get; set; } = true;
    public ArrowPathStyle PathStyle { get; set; } = ArrowPathStyle.Straight;
    public ArrowBodyStyle BodyStyle { get; set; } = ArrowBodyStyle.Tapered;
    public Point? ControlPoint { get; set; }
    public LineDashStyle DashStyle { get; set; } = LineDashStyle.Solid;

    public Point? ResolvedControlPoint
    {
        get
        {
            if (!Arrow || PathStyle == ArrowPathStyle.Straight) return null;
            if (ControlPoint is { } cp) return cp;
            return ArrowGeometryMath.DefaultControlPoint(A.X, A.Y, B.X, B.Y, PathStyle) is { } d
                ? new Point(d.X, d.Y)
                : null;
        }
    }

    public override Rect Bounds
    {
        get
        {
            var ctrl = ResolvedControlPoint;
            if (ctrl is null) return new Rect(A, B);
            var pts = ArrowGeometryMath.SampleCenterline(A.X, A.Y, B.X, B.Y, (ctrl.Value.X, ctrl.Value.Y), 24);
            var r = new Rect(pts[0].X, pts[0].Y, 0, 0);
            for (var i = 1; i < pts.Count; i++) r.Union(new Point(pts[i].X, pts[i].Y));
            return r;
        }
    }

    public override void Offset(Vector v)
    {
        A += v;
        B += v;
        if (ControlPoint is { } cp) ControlPoint = cp + v;
    }

    public override Annotation Clone() => (LineAnnotation)MemberwiseClone();

    public override bool Hit(Point p)
    {
        var ctrl = ResolvedControlPoint;
        (double X, double Y)? ctrlTuple = ctrl is { } c ? (c.X, c.Y) : null;
        return ArrowGeometryMath.HitTestArrow(p.X, p.Y, A.X, A.Y, B.X, B.Y, ctrlTuple, Math.Max(8, Stroke + 4));
    }
}

internal sealed class PenAnnotation : Annotation
{
    public List<Point> Points { get; set; } = [];
    public bool Highlighter { get; set; }

    public override Rect Bounds
    {
        get
        {
            if (Points.Count == 0) return Rect.Empty;
            var r = new Rect(Points[0], Points[0]);
            foreach (var p in Points) r.Union(p);
            return r;
        }
    }

    public override void Offset(Vector v) => Points = Points.Select(p => p + v).ToList();
    public override Annotation Clone() => new PenAnnotation { Color = Color, Stroke = Stroke, Highlighter = Highlighter, Points = [.. Points] };

    public override bool Hit(Point p)
    {
        var tolerance = Math.Max(6, (Highlighter ? Stroke * 4 : Stroke) / 2 + 3);
        return Points.Any(q => (q - p).Length <= tolerance);
    }
}

internal sealed class TextAnnotation : Annotation
{
    /// <summary>外框左上角（底图像素），含内边距，保证 Bounds.TopLeft == Origin。</summary>
    public Point Origin { get; set; }
    public string Text { get; set; } = "";
    public double FontSize { get; set; } = TextAnnotationRules.DefaultFontSize;
    public string FontFamilyName { get; set; } = TextAnnotationRules.DefaultFontFamily;
    public bool Bold { get; set; } = true;
    public Color Background { get; set; } = Colors.Transparent;
    public double? MaxWidth { get; set; }
    public double? MinHeight { get; set; }
    public bool HasBackground => Background.A > 0;

    public FormattedText Format(double pixelsPerDip = 1)
    {
        var size = TextAnnotationRules.ClampFontSize(FontSize);
        var formatted = new FormattedText(
            Text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily(FontFamilyName), FontStyles.Normal, Bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size,
            Fill,
            pixelsPerDip)
        {
            Trimming = TextTrimming.None,
        };
        if (MaxWidth is > 0) formatted.MaxTextWidth = MaxWidth.Value;
        return formatted;
    }

    public double NaturalOuterHeight
    {
        get
        {
            var f = Format();
            var size = TextAnnotationRules.ClampFontSize(FontSize);
            var (_, padY) = TextAnnotationRules.LabelPadding(size, HasBackground);
            var contentH = Math.Max(f.Height, size * 1.35);
            return contentH + padY * 2;
        }
    }

    public override Rect Bounds
    {
        get
        {
            var f = Format();
            var size = TextAnnotationRules.ClampFontSize(FontSize);
            var (padX, padY) = TextAnnotationRules.LabelPadding(size, HasBackground);
            var contentW = MaxWidth is > 0
                ? Math.Max(MaxWidth.Value, f.WidthIncludingTrailingWhitespace)
                : Math.Max(f.WidthIncludingTrailingWhitespace, 24);
            var contentH = Math.Max(f.Height, size * 1.35);
            var outerH = Math.Max(contentH + padY * 2, MinHeight ?? 0);
            return new Rect(Origin.X, Origin.Y, contentW + padX * 2, outerH);
        }
    }

    public override void Offset(Vector v) => Origin += v;
    public override Annotation Clone() => (TextAnnotation)MemberwiseClone();
}

/// <summary>原位改字用的无损背景补丁，不拦截点击，与替换文字共用一次撤销。</summary>
internal sealed class PatchAnnotation : Annotation
{
    public Rect Rect { get; set; }
    public BitmapSource? Patch { get; set; }
    public override Rect Bounds => Rect;
    public override void Offset(Vector v) => Rect = Rect.Offset(Rect, v);
    public override bool Hit(Point p) => false;
    public override Annotation Clone() => (PatchAnnotation)MemberwiseClone();
}

internal sealed class CounterAnnotation : Annotation
{
    public Point Center { get; set; }
    public int Number { get; set; }
    public Point? ArrowTarget { get; set; }
    public double Radius => 10 + Stroke * 2;
    public bool HasPointerArrow => ArrowTarget is { } t && (t - Center).Length > Radius + 4;

    public Point ArrowEdgeStart(Point target)
    {
        var v = target - Center;
        if (v.Length < 1e-4) return Center;
        v.Normalize();
        return Center + v * Radius;
    }

    public override Rect Bounds
    {
        get
        {
            var r = new Rect(Center.X - Radius, Center.Y - Radius, Radius * 2, Radius * 2);
            if (HasPointerArrow && ArrowTarget is { } t) r.Union(t);
            return r;
        }
    }

    public override void Offset(Vector v)
    {
        Center += v;
        if (ArrowTarget is { } t) ArrowTarget = t + v;
    }

    public override bool Hit(Point p)
    {
        if ((p - Center).Length <= Radius + 6) return true;
        if (!HasPointerArrow || ArrowTarget is not { } target) return false;
        var start = ArrowEdgeStart(target);
        return ArrowGeometryMath.HitTestArrow(p.X, p.Y, start.X, start.Y, target.X, target.Y, null, Math.Max(8, Stroke + 4));
    }

    public override Annotation Clone() => (CounterAnnotation)MemberwiseClone();
}

/// <summary>一次编辑会话的全部状态。</summary>
internal sealed class AnnotateDocument
{
    public BitmapSource Base { get; private set; }
    public List<Annotation> Items { get; private set; } = [];
    /// <summary>底图上的裁剪区域；null 表示整张。</summary>
    public Int32Rect? Crop { get; set; }
    public BackgroundStyle Background { get; set; } = BackgroundStyle.None;
    /// <summary>底图的亮度、对比度、滤镜等调整；只影响显示与导出，不改 Base。</summary>
    public ImageAdjustments Adjustments { get; set; } = ImageAdjustments.Identity;
    private (ImageAdjustments Key, BitmapSource Image)? adjusted;
    private (BitmapSource Base, Int32Rect Area, bool HasSolidEdges, (byte R, byte G, byte B) EdgeColor)? edgeAnalysisCache;

    public AnnotateDocument(BitmapSource image) => Base = image;

    /// <summary>应用了调整的底图，按参数缓存；恒等时直接返回 Base。</summary>
    public BitmapSource DisplayBase
    {
        get
        {
            if (Adjustments.IsIdentity) return Base;
            if (adjusted is { } c && c.Key == Adjustments) return c.Image;
            var stride = Base.PixelWidth * 4;
            var px = new byte[stride * Base.PixelHeight];
            Base.CopyPixels(px, stride, 0);
            ImageAdjust.Apply(px, Base.PixelWidth, Base.PixelHeight, Adjustments);
            var image = BitmapSource.Create(Base.PixelWidth, Base.PixelHeight, Base.DpiX, Base.DpiY, Base.Format, null, px, stride);
            image.Freeze();
            adjusted = (Adjustments, image);
            return image;
        }
    }

    public Int32Rect ImageArea => Crop ?? new Int32Rect(0, 0, Base.PixelWidth, Base.PixelHeight);

    /// <summary>导出尺寸：由 BackdropStudioMath 统一计算，覆盖 Padding / Inset / WindowChrome / AspectRatio。</summary>
    public Size OutputSize
    {
        get
        {
            var layout = ComputeBackdropLayout();
            return new Size(layout.CanvasWidth, layout.CanvasHeight);
        }
    }

    internal (bool HasSolidEdges, (byte R, byte G, byte B) EdgeColor) AnalyzeOuterEdges(Int32Rect area)
    {
        if (edgeAnalysisCache is { } cached && ReferenceEquals(cached.Base, Base) && cached.Area == area)
            return (cached.HasSolidEdges, cached.EdgeColor);

        var w = Math.Clamp(area.Width, 0, Math.Max(0, Base.PixelWidth - area.X));
        var h = Math.Clamp(area.Height, 0, Math.Max(0, Base.PixelHeight - area.Y));
        if (w < 4 || h < 4)
            return (false, (255, 255, 255));

        var src = Base.Format == PixelFormats.Bgra32 ? Base : new FormatConvertedBitmap(Base, PixelFormats.Bgra32, null, 0);
        var stride = w * 4;
        var px = new byte[stride * h];
        src.CopyPixels(new Int32Rect(area.X, area.Y, w, h), px, stride, 0);
        var solid = BackdropStudioMath.HasSolidOuterEdges(px, w, h);
        var edge = BackdropStudioMath.SampleEdgeColor(px, w, h);
        edgeAnalysisCache = (Base, area, solid, edge);
        return (solid, edge);
    }

    internal BackdropLayout ComputeBackdropLayout(bool showFullImage = false)
    {
        var area = showFullImage ? new Int32Rect(0, 0, Base.PixelWidth, Base.PixelHeight) : ImageArea;
        if (showFullImage || !Background.Enabled)
        {
            return BackdropStudioMath.ComputeLayout(
                area.Width, area.Height, enabled: false, 0, 0, 0, false, BackdropAspectRatio.Auto);
        }

        var hasSolid = Background.Inset > 0 && AnalyzeOuterEdges(area).HasSolidEdges;
        return BackdropStudioMath.ComputeLayout(
            area.Width,
            area.Height,
            enabled: true,
            padding: Background.Padding,
            cornerRadius: Background.CornerRadius,
            inset: Background.Inset,
            hasWindowChrome: Background.WindowChrome,
            aspectRatio: Background.AspectRatio,
            hasSolidEdges: hasSolid);
    }

    public int NextCounter => Items.OfType<CounterAnnotation>().Select(c => c.Number).DefaultIfEmpty(0).Max() + 1;

    /// <summary>旋转或翻转整张底图、裁剪框与所有标注（可一步撤销）。</summary>
    public void Transform(ImageTransformKind kind)
    {
        var w = Base.PixelWidth;
        var h = Base.PixelHeight;
        Base = TransformBitmap(Base, kind);
        adjusted = null;
        var outW = Base.PixelWidth;
        var outH = Base.PixelHeight;

        Point Tp(Point p)
        {
            var (nx, ny) = ImageTransformMath.TransformPoint(p.X, p.Y, w, h, kind);
            return new Point(nx, ny);
        }

        Rect Tr(Rect r)
        {
            var (nx, ny, nw, nh) = ImageTransformMath.TransformRect(r.X, r.Y, r.Width, r.Height, w, h, kind);
            return new Rect(nx, ny, nw, nh);
        }

        if (Crop is { } c)
        {
            var (cx, cy, cw, ch) = ImageTransformMath.TransformRect(c.X, c.Y, c.Width, c.Height, w, h, kind);
            var ix = Math.Clamp((int)Math.Round(cx), 0, Math.Max(0, outW - 1));
            var iy = Math.Clamp((int)Math.Round(cy), 0, Math.Max(0, outH - 1));
            var iw = Math.Clamp((int)Math.Round(cw), 1, Math.Max(1, outW - ix));
            var ih = Math.Clamp((int)Math.Round(ch), 1, Math.Max(1, outH - iy));
            Crop = new Int32Rect(ix, iy, iw, ih);
        }

        var isFlip = kind is ImageTransformKind.FlipHorizontal or ImageTransformKind.FlipVertical;
        foreach (var item in Items)
        {
            switch (item)
            {
                case BoxAnnotation b:
                    b.Rect = Tr(b.Rect);
                    break;
                case LineAnnotation l:
                    l.A = Tp(l.A);
                    l.B = Tp(l.B);
                    if (l.ControlPoint is { } cp) l.ControlPoint = Tp(cp);
                    if (isFlip && l.PathStyle != ArrowPathStyle.Straight)
                        l.PathStyle = l.PathStyle == ArrowPathStyle.CurvedLeft ? ArrowPathStyle.CurvedRight : ArrowPathStyle.CurvedLeft;
                    break;
                case PenAnnotation p:
                    p.Points = p.Points.Select(Tp).ToList();
                    break;
                case TextAnnotation t:
                    var tb = t.Bounds;
                    var center = Tp(new Point(tb.X + tb.Width * 0.5, tb.Y + tb.Height * 0.5));
                    t.Origin = new Point(
                        Math.Clamp(center.X - tb.Width * 0.5, 0, Math.Max(0, outW - tb.Width)),
                        Math.Clamp(center.Y - tb.Height * 0.5, 0, Math.Max(0, outH - tb.Height)));
                    break;
                case CounterAnnotation counter:
                    counter.Center = Tp(counter.Center);
                    if (counter.ArrowTarget is { } at) counter.ArrowTarget = Tp(at);
                    break;
                case PatchAnnotation patch:
                    patch.Rect = Tr(patch.Rect);
                    if (patch.Patch is { } bmp) patch.Patch = TransformBitmap(bmp, kind);
                    break;
                case WatermarkAnnotation wm:
                    wm.Area = Tr(wm.Area);
                    break;
                case StampAnnotation st:
                    st.Center = Tp(st.Center);
                    break;
                case MagnifierAnnotation mag:
                    mag.Source = Tp(mag.Source);
                    mag.Lens = Tp(mag.Lens);
                    break;
                case MeasureAnnotation meas:
                    meas.A = Tp(meas.A);
                    meas.B = Tp(meas.B);
                    break;
            }
        }
    }

    private static BitmapSource TransformBitmap(BitmapSource source, ImageTransformKind kind)
    {
        var bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var px = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(px, stride, 0);
        var (outPx, outW, outH) = ImageTransformMath.TransformBgra(px, bgra.PixelWidth, bgra.PixelHeight, kind);
        var result = BitmapSource.Create(outW, outH, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, outPx, outW * 4);
        result.Freeze();
        return result;
    }

    public Snapshot Save() => new(Base, Items.Select(i => i.Clone()).ToList(), Crop, Background, Adjustments);

    public void Restore(Snapshot s)
    {
        if (!ReferenceEquals(Base, s.Base))
        {
            Base = s.Base;
            adjusted = null;
        }
        Items = s.Items.Select(i => i.Clone()).ToList();
        Crop = s.Crop;
        Background = s.Background;
        Adjustments = s.Adjustments;
    }

    public sealed record Snapshot(BitmapSource Base, List<Annotation> Items, Int32Rect? Crop, BackgroundStyle Background, ImageAdjustments Adjustments);
}
