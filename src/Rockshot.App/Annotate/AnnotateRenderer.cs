/**
 * [INPUT]: 依赖 Annotate/AnnotateDocument、Annotate/BackgroundStyle、Annotate/AnnotateExtras、Rockshot.Core.Annotate（TextAnnotationRules、ContrastHalo、LineDashRules、ArrowGeometryMath、RedactionPixelOps）
 * [OUTPUT]: AnnotateRenderer（Draw、DrawAnnotation、Pixelate、Export）、BackgroundStyle 与渐变预设
 * [POS]: 标注的唯一渲染器。画布预览与导出共用 Draw，保证所见即所得（对应 macOS「同一个渲染器」原则）。
 *        支持虚线框/线、直/弯与经典/锥形反差描边箭头、带指针箭头的序号标、四种打码（马赛克/高斯/骨架屏/纯色）、多行文字胶囊与原位改字补丁。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.Core.Annotate;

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
    private static readonly ConditionalWeakTable<BitmapSource, Dictionary<(Rect Rect, BlurStyle Style), BitmapSource>> BlurCache = new();
    private static readonly SolidColorBrush SolidRedactionBrush = FreezeBrush(Color.FromRgb(0x1E, 0x29, 0x3B));

    /// <summary>
    /// 画整份文档。原点是导出图左上角；底图像素 (x, y) 落在 (x - crop.X + pad, y - crop.Y + pad)。
    /// showFullImage 为 true 时（裁剪工具中）忽略裁剪与背景，画整张底图；hidden 跳过正在内联编辑的标注避免重影。
    /// </summary>
    public static void Draw(DrawingContext dc, AnnotateDocument doc, bool showFullImage = false, Annotation? live = null, Annotation? hidden = null)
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
        // 底图连同打码一起画；放大镜也用这一步，打码区域在镜片里同样不可逆隐藏
        void DrawBase(DrawingContext d)
        {
            var display = doc.DisplayBase;
            d.DrawImage(display, new Rect(0, 0, display.PixelWidth, display.PixelHeight));
            foreach (var b in blurs) DrawBlur(d, display, b);
        }

        // 先画底图与打码，再画聚光灯暗幕，最后画其余标注，暗幕不会盖住箭头与文字
        DrawBase(dc);
        DrawSpotlights(dc, items.OfType<BoxAnnotation>().Where(b => b.Kind == BoxKind.Spotlight).ToList(), area);
        foreach (var a in items)
        {
            if (ReferenceEquals(a, hidden)) continue;
            if (a is BoxAnnotation { Kind: BoxKind.Blur or BoxKind.Spotlight }) continue;
            if (!ExtrasRenderer.Draw(dc, a, DrawBase)) DrawAnnotation(dc, a);
        }

        dc.Pop();
        dc.Pop();
    }

    public static void DrawAnnotation(DrawingContext dc, Annotation a)
    {
        var brush = FreezeBrush(a.Color);
        switch (a)
        {
            case BoxAnnotation { Kind: BoxKind.Rectangle } b:
                dc.DrawRoundedRectangle(null, MakePen(brush, b.Stroke, b.DashStyle), b.Rect, 3, 3);
                break;
            case BoxAnnotation { Kind: BoxKind.Filled } b:
                dc.DrawRoundedRectangle(brush, null, b.Rect, 3, 3);
                break;
            case BoxAnnotation { Kind: BoxKind.Ellipse } b:
                dc.DrawEllipse(null, MakePen(brush, b.Stroke, b.DashStyle),
                    new Point(b.Rect.X + b.Rect.Width / 2, b.Rect.Y + b.Rect.Height / 2), b.Rect.Width / 2, b.Rect.Height / 2);
                break;
            case LineAnnotation l:
                DrawLine(dc, l, brush);
                break;
            case PenAnnotation p when p.Points.Count > 0:
                DrawPen(dc, p);
                break;
            case PatchAnnotation { Patch: { } bmp } p:
                dc.DrawImage(bmp, p.Rect);
                break;
            case TextAnnotation t when t.Text.Length > 0:
                DrawText(dc, t);
                break;
            case CounterAnnotation c:
                DrawCounter(dc, c, brush);
                break;
        }
    }

    private static void DrawCounter(DrawingContext dc, CounterAnnotation c, Brush brush)
    {
        if (c.HasPointerArrow && c.ArrowTarget is { } target)
        {
            var edgeStart = c.ArrowEdgeStart(target);
            DrawTaperedArrow(dc, edgeStart, target, null, Math.Max(2.5, c.Stroke * 0.9), c.Color, outline: true);
        }

        var ring = new Pen(Brushes.White, Math.Max(1.5, c.Stroke / 2));
        ring.Freeze();
        dc.DrawEllipse(brush, ring, c.Center, c.Radius, c.Radius);
        var label = new FormattedText(c.Number.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            c.Radius * 1.1, ContrastText(c.Color), 1);
        dc.DrawText(label, new Point(c.Center.X - label.Width / 2, c.Center.Y - label.Height / 2));
    }

    private static void DrawLine(DrawingContext dc, LineAnnotation l, Brush brush)
    {
        var dir = l.B - l.A;
        if (dir.Length < 0.5) return;
        if (!l.Arrow)
        {
            dc.DrawLine(MakePen(brush, l.Stroke, l.DashStyle), l.A, l.B);
            return;
        }

        var ctrl = l.ResolvedControlPoint;
        (double X, double Y)? ctrlTuple = ctrl is { } cp ? (cp.X, cp.Y) : null;

        if (l.BodyStyle == ArrowBodyStyle.Tapered)
        {
            DrawTaperedArrow(dc, l.A, l.B, ctrlTuple, l.Stroke, l.Color, l.Outline);
            return;
        }

        // Classic 经典箭头：直线或二次贝塞尔箭杆 + 开放 V 形箭头，可选反差描边与虚线
        var shaft = new StreamGeometry();
        using (var g = shaft.Open())
        {
            g.BeginFigure(l.A, false, false);
            if (ctrl is { } c) g.QuadraticBezierTo(c, l.B, true, true);
            else g.LineTo(l.B, true, true);
        }
        shaft.Freeze();

        var (tx, ty) = ArrowGeometryMath.TangentAtEnd(l.A.X, l.A.Y, l.B.X, l.B.Y, ctrlTuple);
        var endDir = new Vector(tx, ty);
        var normal = new Vector(-ty, tx);
        var headLength = Math.Max(12, l.Stroke * 3.8);
        var headHalfW = headLength * 0.58;
        var wing1 = l.B - endDir * headLength + normal * headHalfW;
        var wing2 = l.B - endDir * headLength - normal * headHalfW;

        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(wing1, false, false);
            g.LineTo(l.B, true, true);
            g.LineTo(wing2, true, true);
        }
        head.Freeze();

        if (l.Outline)
        {
            var (ha, hr, hg, hb) = ContrastHalo.OutlineColor(l.Color.R, l.Color.G, l.Color.B);
            var outlineW = ContrastHalo.ArrowOutlineWidth(l.Stroke);
            var haloBrush = FreezeBrush(Color.FromArgb(ha, hr, hg, hb));
            dc.DrawGeometry(null, MakePen(haloBrush, l.Stroke + outlineW * 2, l.DashStyle), shaft);
            dc.DrawGeometry(null, MakePen(haloBrush, l.Stroke + outlineW * 2, LineDashStyle.Solid), head);
        }

        dc.DrawGeometry(null, MakePen(brush, l.Stroke, l.DashStyle), shaft);
        dc.DrawGeometry(null, MakePen(brush, l.Stroke, LineDashStyle.Solid), head);
    }

    private static void DrawTaperedArrow(
        DrawingContext dc, Point a, Point b, (double X, double Y)? ctrl, double stroke, Color color, bool outline)
    {
        var poly = ArrowGeometryMath.TaperedPolygon(a.X, a.Y, b.X, b.Y, ctrl, stroke);
        if (poly.Count < 3) return;

        var geom = new StreamGeometry();
        using (var g = geom.Open())
        {
            g.BeginFigure(new Point(poly[0].X, poly[0].Y), true, true);
            var rest = new List<Point>(poly.Count - 1);
            for (var i = 1; i < poly.Count; i++) rest.Add(new Point(poly[i].X, poly[i].Y));
            g.PolyLineTo(rest, true, true);
        }
        geom.Freeze();

        if (outline)
        {
            var (ha, hr, hg, hb) = ContrastHalo.OutlineColor(color.R, color.G, color.B);
            var outlineW = ContrastHalo.ArrowOutlineWidth(stroke);
            var haloBrush = FreezeBrush(Color.FromArgb(ha, hr, hg, hb));
            var haloPen = new Pen(haloBrush, outlineW * 2) { LineJoin = PenLineJoin.Round };
            haloPen.Freeze();
            dc.DrawGeometry(null, haloPen, geom);
        }

        dc.DrawGeometry(FreezeBrush(color), null, geom);
    }

    private static void DrawPen(DrawingContext dc, PenAnnotation p)
    {
        var color = p.Highlighter ? Color.FromArgb(0x66, p.Color.R, p.Color.G, p.Color.B) : p.Color;
        var width = p.Highlighter ? p.Stroke * 4 : p.Stroke;
        var pen = new Pen(FreezeBrush(color), width)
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
        var size = TextAnnotationRules.ClampFontSize(t.FontSize);
        var (padX, padY) = TextAnnotationRules.LabelPadding(size, t.HasBackground);
        var textOrigin = new Point(t.Origin.X + padX, t.Origin.Y + padY);

        if (t.HasBackground)
        {
            var rect = t.Bounds;
            var radius = TextAnnotationRules.LabelCornerRadius(rect.Width, rect.Height, size);
            var shadowRect = rect;
            shadowRect.Offset(0, 2);
            dc.DrawRoundedRectangle(FreezeBrush(Color.FromArgb(0x28, 0, 0, 0)), null, shadowRect, radius, radius);
            dc.DrawRoundedRectangle(FreezeBrush(t.Background), null, rect, radius, radius);
            dc.DrawText(text, textOrigin);
            return;
        }

        var (ha, hr, hg, hb) = ContrastHalo.OutlineColor(t.Color.R, t.Color.G, t.Color.B);
        var halo = new Pen(FreezeBrush(Color.FromArgb(ha, hr, hg, hb)), Math.Max(2, size / 9)) { LineJoin = PenLineJoin.Round };
        halo.Freeze();
        dc.DrawGeometry(null, halo, text.BuildGeometry(textOrigin));
        dc.DrawText(text, textOrigin);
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
            dc.DrawRoundedRectangle(FreezeBrush(Color.FromArgb((byte)(10 - i), 0, 0, 0)), null, r, radius + i, radius + i);
        }
    }

    private static void DrawSpotlights(DrawingContext dc, List<BoxAnnotation> spots, Int32Rect area)
    {
        if (spots.Count == 0) return;
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry(new Rect(area.X, area.Y, area.Width, area.Height)));
        foreach (var s in spots) group.Children.Add(new RectangleGeometry(s.Rect, 6, 6));
        group.Freeze();
        dc.DrawGeometry(FreezeBrush(Color.FromArgb(0x99, 0, 0, 0)), null, group);
    }

    private static void DrawBlur(DrawingContext dc, BitmapSource source, BoxAnnotation b)
    {
        var r = Rect.Intersect(b.Rect, new Rect(0, 0, source.PixelWidth, source.PixelHeight));
        if (r.IsEmpty || r.Width < 2 || r.Height < 2) return;
        var key = new Rect(Math.Floor(r.X), Math.Floor(r.Y), Math.Floor(r.Width), Math.Floor(r.Height));
        var intRect = new Int32Rect((int)key.X, (int)key.Y, (int)key.Width, (int)key.Height);

        switch (b.BlurStyle)
        {
            case BlurStyle.Solid:
            {
                var rad = Math.Min(4, Math.Min(key.Width, key.Height) * 0.2);
                dc.DrawRoundedRectangle(SolidRedactionBrush, null, key, rad, rad);
                return;
            }
            case BlurStyle.Skeleton:
                DrawSkeletonRedaction(dc, source, key, intRect);
                return;
            case BlurStyle.Gaussian:
            {
                var cache = BlurCache.GetOrCreateValue(source);
                if (!cache.TryGetValue((key, BlurStyle.Gaussian), out var blurred))
                {
                    blurred = GaussianBlur(source, intRect, Math.Clamp((int)(Math.Min(r.Width, r.Height) / 4), 4, 18));
                    if (cache.Count > 64) cache.Clear();
                    cache[(key, BlurStyle.Gaussian)] = blurred;
                }
                var rad = Math.Min(4, Math.Min(key.Width, key.Height) * 0.18);
                dc.PushClip(new RectangleGeometry(key, rad, rad));
                dc.DrawImage(blurred, key);
                dc.Pop();
                return;
            }
            default:
            {
                var cache = BlurCache.GetOrCreateValue(source);
                if (!cache.TryGetValue((key, BlurStyle.Pixelated), out var pixelated))
                {
                    pixelated = Pixelate(source, intRect, BlockSize(r));
                    if (cache.Count > 64) cache.Clear();
                    cache[(key, BlurStyle.Pixelated)] = pixelated;
                }
                dc.DrawImage(pixelated, key);
                return;
            }
        }
    }

    private static void DrawSkeletonRedaction(DrawingContext dc, BitmapSource source, Rect key, Int32Rect rect)
    {
        var pad = 4;
        var roiX = Math.Max(0, rect.X - pad);
        var roiY = Math.Max(0, rect.Y - pad);
        var roiR = Math.Min(source.PixelWidth, rect.X + rect.Width + pad);
        var roiB = Math.Min(source.PixelHeight, rect.Y + rect.Height + pad);
        var roiW = roiR - roiX;
        var roiH = roiB - roiY;

        var stride = roiW * 4;
        var px = new byte[stride * roiH];
        source.CopyPixels(new Int32Rect(roiX, roiY, roiW, roiH), px, stride, 0);
        var (sr, sg, sb) = RedactionPixelOps.SampleBorderColor(px, roiW, roiH, rect.X - roiX, rect.Y - roiY, rect.Width, rect.Height);

        var luma = 0.299 * sr + 0.587 * sg + 0.114 * sb;
        var isDark = luma < 128;
        var fill = isDark
            ? Color.FromRgb((byte)Math.Clamp(sr * 0.72 + 34, 30, 74), (byte)Math.Clamp(sg * 0.72 + 36, 32, 78), (byte)Math.Clamp(sb * 0.72 + 42, 36, 86))
            : Color.FromRgb((byte)Math.Clamp(sr * 0.85 + 22, 214, 240), (byte)Math.Clamp(sg * 0.85 + 24, 218, 243), (byte)Math.Clamp(sb * 0.85 + 26, 224, 248));
        var shimmer = isDark
            ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x22, 0x0F, 0x17, 0x2A);

        var rad = Math.Min(6, Math.Min(key.Width, key.Height) * 0.28);
        dc.DrawRoundedRectangle(FreezeBrush(fill), null, key, rad, rad);

        // 内部细条营造现代 UI 骨架屏质感，同时完全不透出底层像素
        var innerPadX = Math.Clamp(key.Width * 0.12, 4, 14);
        var barH = Math.Clamp(key.Height * 0.34, 4, 10);
        var barW = Math.Max(8, (key.Width - innerPadX * 2) * 0.68);
        if (key.Width >= 20 && key.Height >= 10)
        {
            var barRect = new Rect(key.X + innerPadX, key.Y + (key.Height - barH) * 0.5, barW, barH);
            dc.DrawRoundedRectangle(FreezeBrush(shimmer), null, barRect, barH * 0.5, barH * 0.5);
        }
    }

    private static BitmapSource GaussianBlur(BitmapSource source, Int32Rect rect, int radius)
    {
        var stride = rect.Width * 4;
        var px = new byte[stride * rect.Height];
        source.CopyPixels(rect, px, stride, 0);
        var blurred = RedactionPixelOps.ApplyGaussianBlur(px, rect.Width, rect.Height, radius);
        var result = BitmapSource.Create(rect.Width, rect.Height, 96, 96, PixelFormats.Bgra32, null, blurred, stride);
        result.Freeze();
        return result;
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

    private static Pen MakePen(Brush brush, double stroke, LineDashStyle dashStyle = LineDashStyle.Solid)
    {
        var pen = new Pen(brush, stroke)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        var dashes = LineDashRules.DashArray(dashStyle);
        if (dashes.Length > 0)
        {
            var ds = new DashStyle(dashes, 0);
            ds.Freeze();
            pen.DashStyle = ds;
        }
        pen.Freeze();
        return pen;
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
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
