/**
 * [INPUT]: 依赖 WPF DrawingContext、Annotate/BackgroundStyle、Rockshot.Core.Media.ImageAdjust（底图调整）
 * [OUTPUT]: AnnotateTool、Annotation 及子类（Box、Line、Pen、Text、Counter；水印、印章、放大镜、测量在 AnnotateExtras）、AnnotateDocument（底图、调整后的底图、标注、裁剪、背景、快照）
 * [POS]: 标注编辑器的数据模型。坐标一律是底图像素；渲染交给 AnnotateRenderer。
 *        撤销靠整份快照（标注数量小，深拷贝足够快），不做命令对象。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.Core.Media;

namespace Rockshot.App.Annotate;

internal enum AnnotateTool
{
    Select, Rectangle, FilledRectangle, Ellipse, Arrow, Line, Pen, Highlighter, Text, Counter, Blur, Spotlight, Crop,
    Magnifier, Measure, Stamp,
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
    public override Rect Bounds => new(A, B);
    public override void Offset(Vector v) { A += v; B += v; }
    public override Annotation Clone() => (LineAnnotation)MemberwiseClone();

    public override bool Hit(Point p)
    {
        var ab = B - A;
        var t = ab.LengthSquared < 1 ? 0 : Math.Clamp(Vector.Multiply(p - A, ab) / ab.LengthSquared, 0, 1);
        return (A + ab * t - p).Length <= Math.Max(6, Stroke + 3);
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
    public Point Origin { get; set; }
    public string Text { get; set; } = "";
    public double FontSize => 12 + Stroke * 4;

    public FormattedText Format(double pixelsPerDip = 1) =>
        new(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            FontSize, Fill, pixelsPerDip);

    public override Rect Bounds
    {
        get
        {
            var f = Format();
            return new Rect(Origin, new Size(Math.Max(f.WidthIncludingTrailingWhitespace, 8), f.Height));
        }
    }

    public override void Offset(Vector v) => Origin += v;
    public override Annotation Clone() => (TextAnnotation)MemberwiseClone();
}

internal sealed class CounterAnnotation : Annotation
{
    public Point Center { get; set; }
    public int Number { get; set; }
    public double Radius => 10 + Stroke * 2;
    public override Rect Bounds => new(Center.X - Radius, Center.Y - Radius, Radius * 2, Radius * 2);
    public override void Offset(Vector v) => Center += v;
    public override Annotation Clone() => (CounterAnnotation)MemberwiseClone();
}

/// <summary>一次编辑会话的全部状态。</summary>
internal sealed class AnnotateDocument
{
    public BitmapSource Base { get; }
    public List<Annotation> Items { get; private set; } = [];
    /// <summary>底图上的裁剪区域；null 表示整张。</summary>
    public Int32Rect? Crop { get; set; }
    public BackgroundStyle Background { get; set; } = BackgroundStyle.None;
    /// <summary>底图的亮度、对比度、滤镜等调整；只影响显示与导出，不改 Base。</summary>
    public ImageAdjustments Adjustments { get; set; } = ImageAdjustments.Identity;
    private (ImageAdjustments Key, BitmapSource Image)? adjusted;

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

    /// <summary>导出尺寸：裁剪区加背景补边。</summary>
    public Size OutputSize
    {
        get
        {
            var a = ImageArea;
            var pad = Background.Enabled ? Background.Padding * 2 : 0;
            return new Size(a.Width + pad, a.Height + pad);
        }
    }

    public int NextCounter => Items.OfType<CounterAnnotation>().Select(c => c.Number).DefaultIfEmpty(0).Max() + 1;

    public Snapshot Save() => new(Items.Select(i => i.Clone()).ToList(), Crop, Background, Adjustments);

    public void Restore(Snapshot s)
    {
        Items = s.Items.Select(i => i.Clone()).ToList();
        Crop = s.Crop;
        Background = s.Background;
        Adjustments = s.Adjustments;
    }

    public sealed record Snapshot(List<Annotation> Items, Int32Rect? Crop, BackgroundStyle Background, ImageAdjustments Adjustments);
}
