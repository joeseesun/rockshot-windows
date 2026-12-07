/**
 * [INPUT]: 依赖 Annotate/AnnotateDocument、Annotate/BackgroundStyle、Annotate/AnnotateExtras（第二批标注的绘制）
 * [OUTPUT]: AnnotateRenderer（Draw 画整份文档、DrawAnnotation 画单个标注、Export 栅格化为位图）、BackgroundStyle 与渐变预设
 * [POS]: 标注的唯一渲染器。画布预览与导出共用 Draw，保证所见即所得（对应 macOS「同一个渲染器」原则）。
 *        马赛克按块取平均色，结果与缩放方式无关；聚光灯把所有聚光区从一层暗幕里挖掉。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rockshot.App.Annotate;

/// <summary>截图背景：渐变补边、圆角、阴影。参数名与 macOS 版一致。</summary>
internal sealed record BackgroundStyle(bool Enabled, int Preset, int Padding, double CornerRadius, bool Shadow)
{
    public static readonly BackgroundStyle None = new(false, 0, 64, 12, true);

    /// <summary>渐变预设：左上 → 右下。</summary>
    public static readonly (Color From, Color To)[] Presets =
    [
        (Color.FromRgb(0x63, 0x66, 0xF1), Color.FromRgb(0xEC, 0x48, 0x99)),
        (Color.FromRgb(0x0E, 0xA5, 0xE9), Color.FromRgb(0x22, 0xC5, 0x5E)),
        (Color.FromRgb(0xF9, 0x73, 0x16), Color.FromRgb(0xEF, 0x44, 0x44)),
        (Color.FromRgb(0x1E, 0x29, 0x3B), Color.FromRgb(0x47, 0x55, 0x69)),
        (Color.FromRgb(0xF5, 0xF5, 0xF4), Color.FromRgb(0xD6, 0xD3, 0xD1)),
        (Color.FromRgb(0x83, 0x3A, 0xB4), Color.FromRgb(0xFC, 0xB0, 0x45)),
    ];
}

internal static class AnnotateRenderer
{
    private static readonly ConditionalWeakTable<BitmapSource, Dictionary<Rect, BitmapSource>> PixelateCache = new();

    /// <summary>
    /// 画整份文档。原点是导出图左上角；底图像素 (x, y) 落在 (x - crop.X + pad, y - crop.Y + pad)。
    /// showFullImage 为 true 时（裁剪工具中）忽略裁剪与背景，画整张底图。
    /// </summary>
    public static void Draw(DrawingContext dc, AnnotateDocument doc, bool showFullImage = false, Annotation? live = null)
    {
        var area = showFullImage ? new Int32Rect(0, 0, doc.Base.PixelWidth, doc.Base.PixelHeight) : doc.ImageArea;
        var bg = showFullImage ? BackgroundStyle.None : doc.Background;
        var pad = bg.Enabled ? bg.Padding : 0;
        var imageRect = new Rect(pad, pad, area.Width, area.Height);

        if (bg.Enabled)
        {
            var (from, to) = BackgroundStyle.Presets[Math.Clamp(bg.Preset, 0, BackgroundStyle.Presets.Length - 1)];
            var gradient = new LinearGradientBrush(from, to, new Point(0, 0), new Point(1, 1));
            gradient.Freeze();
            dc.DrawRectangle(gradient, null, new Rect(0, 0, area.Width + pad * 2, area.Height + pad * 2));
            if (bg.Shadow) DrawSoftShadow(dc, imageRect, bg.CornerRadius);
        }

        var radius = bg.Enabled ? bg.CornerRadius : 0;
        dc.PushClip(new RectangleGeometry(imageRect, radius, radius));
        dc.PushTransform(new TranslateTransform(pad - area.X, pad - area.Y));
        var items = live is null ? doc.Items : [.. doc.Items, live];
        var blurs = items.OfType<BoxAnnotation>().Where(b => b.Kind == BoxKind.Blur).ToList();
        // 底图连同马赛克一起画；放大镜也用这一步，打码区域在镜片里同样是马赛克
        void DrawBase(DrawingContext d)
        {
            var display = doc.DisplayBase;
            d.DrawImage(display, new Rect(0, 0, display.PixelWidth, display.PixelHeight));
            foreach (var b in blurs) DrawBlur(d, display, b);
        }

        // 先画底图与马赛克，再画聚光灯暗幕，最后画其余标注，暗幕不会盖住箭头与文字
        DrawBase(dc);
        DrawSpotlights(dc, items.OfType<BoxAnnotation>().Where(b => b.Kind == BoxKind.Spotlight).ToList(), area);
        foreach (var a in items)
        {
            if (a is BoxAnnotation { Kind: BoxKind.Blur or BoxKind.Spotlight }) continue;
            if (!ExtrasRenderer.Draw(dc, a, DrawBase)) DrawAnnotation(dc, a);
        }

        dc.Pop();
        dc.Pop();
    }

    public static void DrawAnnotation(DrawingContext dc, Annotation a)
    {
        var brush = new SolidColorBrush(a.Color);
        brush.Freeze();
        var pen = new Pen(brush, a.Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        switch (a)
        {
            case BoxAnnotation { Kind: BoxKind.Rectangle } b:
                dc.DrawRoundedRectangle(null, pen, b.Rect, 3, 3);
                break;
            case BoxAnnotation { Kind: BoxKind.Filled } b:
                dc.DrawRoundedRectangle(brush, null, b.Rect, 3, 3);
                break;
            case BoxAnnotation { Kind: BoxKind.Ellipse } b:
                dc.DrawEllipse(null, pen, new Point(b.Rect.X + b.Rect.Width / 2, b.Rect.Y + b.Rect.Height / 2), b.Rect.Width / 2, b.Rect.Height / 2);
                break;
            case LineAnnotation l:
                DrawLine(dc, l, brush, pen);
                break;
            case PenAnnotation p when p.Points.Count > 0:
                DrawPen(dc, p);
                break;
            case TextAnnotation t when t.Text.Length > 0:
                DrawText(dc, t);
                break;
            case CounterAnnotation c:
                dc.DrawEllipse(brush, new Pen(Brushes.White, Math.Max(1.5, c.Stroke / 2)), c.Center, c.Radius, c.Radius);
                var label = new FormattedText(c.Number.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    c.Radius * 1.1, ContrastText(c.Color), 1);
                dc.DrawText(label, new Point(c.Center.X - label.Width / 2, c.Center.Y - label.Height / 2));
                break;
        }
    }

    private static void DrawLine(DrawingContext dc, LineAnnotation l, Brush brush, Pen pen)
    {
        var dir = l.B - l.A;
        if (dir.Length < 0.5) return;
        if (!l.Arrow)
        {
            dc.DrawLine(pen, l.A, l.B);
            return;
        }
        dir.Normalize();
        var normal = new Vector(-dir.Y, dir.X);
        var headLength = Math.Max(12, l.Stroke * 4);
        var headWidth = headLength * 0.62;
        var baseCenter = l.B - dir * headLength;
        dc.DrawLine(pen, l.A, baseCenter + dir * 1);
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(l.B, true, true);
            g.LineTo(baseCenter + normal * headWidth, true, true);
            g.LineTo(baseCenter - normal * headWidth, true, true);
        }
        head.Freeze();
        dc.DrawGeometry(brush, new Pen(brush, 1) { LineJoin = PenLineJoin.Round }, head);
    }

    private static void DrawPen(DrawingContext dc, PenAnnotation p)
    {
        var color = p.Highlighter ? Color.FromArgb(0x66, p.Color.R, p.Color.G, p.Color.B) : p.Color;
        var width = p.Highlighter ? p.Stroke * 4 : p.Stroke;
        var pen = new Pen(new SolidColorBrush(color), width)
        {
            StartLineCap = p.Highlighter ? PenLineCap.Square : PenLineCap.Round,
            EndLineCap = p.Highlighter ? PenLineCap.Square : PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        if (p.Points.Count == 1)
        {
            dc.DrawEllipse(pen.Brush, null, p.Points[0], width / 2, width / 2);
            return;
        }
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(p.Points[0], false, false);
            g.PolyLineTo(p.Points.Skip(1).ToList(), true, true);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static void DrawText(DrawingContext dc, TextAnnotation t)
    {
        var text = t.Format();
        // 白色描边保证在任何底色上可读
        var outline = text.BuildGeometry(t.Origin);
        var halo = new Pen(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), Math.Max(2, t.FontSize / 8)) { LineJoin = PenLineJoin.Round };
        halo.Freeze();
        if (t.Color != Colors.White) dc.DrawGeometry(null, halo, outline);
        dc.DrawText(text, t.Origin);
    }

    private static Brush ContrastText(Color c) =>
        0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 170 ? Brushes.Black : Brushes.White;

    private static void DrawSoftShadow(DrawingContext dc, Rect rect, double radius)
    {
        for (var i = 8; i >= 1; i--)
        {
            var r = rect;
            r.Inflate(i * 1.5, i * 1.5);
            r.Offset(0, i * 1.2);
            var b = new SolidColorBrush(Color.FromArgb((byte)(10 - i), 0, 0, 0));
            b.Freeze();
            dc.DrawRoundedRectangle(b, null, r, radius + i, radius + i);
        }
    }

    private static void DrawSpotlights(DrawingContext dc, List<BoxAnnotation> spots, Int32Rect area)
    {
        if (spots.Count == 0) return;
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry(new Rect(area.X, area.Y, area.Width, area.Height)));
        foreach (var s in spots) group.Children.Add(new RectangleGeometry(s.Rect, 6, 6));
        group.Freeze();
        var dim = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));
        dim.Freeze();
        dc.DrawGeometry(dim, null, group);
    }

    private static void DrawBlur(DrawingContext dc, BitmapSource source, BoxAnnotation b)
    {
        var r = Rect.Intersect(b.Rect, new Rect(0, 0, source.PixelWidth, source.PixelHeight));
        if (r.IsEmpty || r.Width < 2 || r.Height < 2) return;
        var key = new Rect(Math.Floor(r.X), Math.Floor(r.Y), Math.Floor(r.Width), Math.Floor(r.Height));
        var cache = PixelateCache.GetOrCreateValue(source);
        if (!cache.TryGetValue(key, out var pixelated))
        {
            pixelated = Pixelate(source, new Int32Rect((int)key.X, (int)key.Y, (int)key.Width, (int)key.Height),
                BlockSize(r));
            if (cache.Count > 64) cache.Clear();
            cache[key] = pixelated;
        }
        dc.DrawImage(pixelated, key);
    }

    /// <summary>
    /// 马赛克块边长：短边的三分之一，夹在 8 到 48 像素之间。
    /// 一行文字高约 30 像素时块约 10 像素，字形不可辨认；块更小会留下可读的轮廓。
    /// </summary>
    private static int BlockSize(Rect r) => Math.Clamp((int)(Math.Min(r.Width, r.Height) / 3), 8, 48);

    /// <summary>按 block×block 取平均色的马赛克。</summary>
    public static BitmapSource Pixelate(BitmapSource source, Int32Rect rect, int block)
    {
        var stride = rect.Width * 4;
        var px = new byte[stride * rect.Height];
        source.CopyPixels(rect, px, stride, 0);
        for (var by = 0; by < rect.Height; by += block)
        for (var bx = 0; bx < rect.Width; bx += block)
        {
            long r = 0, g = 0, bl = 0, a = 0, n = 0;
            var maxY = Math.Min(by + block, rect.Height);
            var maxX = Math.Min(bx + block, rect.Width);
            for (var y = by; y < maxY; y++)
            for (var x = bx; x < maxX; x++)
            {
                var i = y * stride + x * 4;
                bl += px[i]; g += px[i + 1]; r += px[i + 2]; a += px[i + 3]; n++;
            }
            for (var y = by; y < maxY; y++)
            for (var x = bx; x < maxX; x++)
            {
                var i = y * stride + x * 4;
                px[i] = (byte)(bl / n); px[i + 1] = (byte)(g / n); px[i + 2] = (byte)(r / n); px[i + 3] = (byte)(a / n);
            }
        }
        var result = BitmapSource.Create(rect.Width, rect.Height, 96, 96, PixelFormats.Bgra32, null, px, stride);
        result.Freeze();
        return result;
    }

    /// <summary>栅格化为 96 DPI 位图，1 像素对 1 像素。</summary>
    public static BitmapSource Export(AnnotateDocument doc)
    {
        var size = doc.OutputSize;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) Draw(dc, doc);
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return Capture.ImageCodec.Normalize(rtb);
    }
}
