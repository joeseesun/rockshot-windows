/**
 * [INPUT]: 依赖 Annotate/AnnotateDocument、Annotate/BackgroundStyle、Annotate/AnnotateExtras、Rockshot.Core.Annotate（BackdropStudioMath、TextAnnotationRules、ContrastHalo、LineDashRules、ArrowGeometryMath、RedactionPixelOps）
 * [OUTPUT]: AnnotateRenderer（Draw、DrawAnnotation、Pixelate、Export）、BackgroundStyle（美化引擎 2.0 参数与渐变/纹理/壁纸/纯色/光影/比例/Inset/环境投影渲染）
 * [POS]: 标注的唯一渲染器。画布预览与导出共用 Draw，保证所见即所得（对应 macOS「同一个渲染器」原则）。
 *        支持虚线框/线、直/弯与经典/锥形反差描边箭头、带指针箭头的序号标、四种打码（马赛克/高斯/骨架屏/纯色）、多行文字胶囊与原位改字补丁。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.Core.Annotate;

namespace Rockshot.App.Annotate;

/// <summary>截图背景：支持渐变/影棚纹理/壁纸/纯色、光影遮罩、画布比例、Inset 同心内圆角、窗口顶栏与环境染色投影。</summary>
internal sealed record BackgroundStyle(
    bool Enabled,
    int Preset,
    int Padding,
    double CornerRadius,
    bool Shadow,
    BackdropSourceKind SourceKind = BackdropSourceKind.Gradient,
    BackdropPatternKind Pattern = BackdropPatternKind.Dots,
    BackdropLightingKind Lighting = BackdropLightingKind.None,
    string SolidHex = "#1E293B",
    string? WallpaperPath = null,
    WallpaperFitMode WallpaperFit = WallpaperFitMode.Fill,
    double WallpaperBlur = 0,
    double WallpaperDim = 0,
    BackdropAspectRatio AspectRatio = BackdropAspectRatio.Auto,
    int Inset = 0,
    bool WindowChrome = false,
    bool AmbientShadow = false)
{
    public static readonly BackgroundStyle None = new(false, 0, 64, 12, true);

    public static readonly string[] SolidPresets =
    [
        "#1E293B", "#0F172A", "#F8FAFC", "#FAF7F2", "#312E81", "#064E3B", "#7C2D12", "#831843",
    ];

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
    private static readonly ConditionalWeakTable<BitmapSource, Dictionary<(Rect Rect, BlurStyle Style, int Intensity), BitmapSource>> BlurCache = new();
    private static readonly Dictionary<(string Path, int BlurRadius), BitmapSource> WallpaperCache = new();
    private static readonly SolidColorBrush SolidRedactionBrush = FreezeBrush(Color.FromRgb(0x1E, 0x29, 0x3B));

    /// <summary>
    /// 画整份文档。原点是导出图左上角；支持 Backdrop Studio 2.0 统一布局计算。
    /// showFullImage 为 true 时（裁剪工具中）忽略裁剪与背景，画整张底图；hidden 跳过正在内联编辑的标注避免重影。
    /// </summary>
    public static void Draw(DrawingContext dc, AnnotateDocument doc, bool showFullImage = false, Annotation? live = null, Annotation? hidden = null)
    {
        var area = showFullImage ? new Int32Rect(0, 0, doc.Base.PixelWidth, doc.Base.PixelHeight) : doc.ImageArea;
        var bg = showFullImage ? BackgroundStyle.None : doc.Background;
        var layout = doc.ComputeBackdropLayout(showFullImage);
        var canvasRect = new Rect(0, 0, layout.CanvasWidth, layout.CanvasHeight);
        var cardRect = new Rect(layout.CardRect.X, layout.CardRect.Y, layout.CardRect.Width, layout.CardRect.Height);
        var imageRect = new Rect(layout.ImageRect.X, layout.ImageRect.Y, layout.ImageRect.Width, layout.ImageRect.Height);

        if (bg.Enabled)
        {
            var shadowRgb = DrawBackdrop(dc, canvasRect, bg);
            if (bg.Shadow)
            {
                var tint = bg.AmbientShadow
                    ? BackdropStudioMath.AmbientShadowRgb(shadowRgb.R, shadowRgb.G, shadowRgb.B)
                    : ((byte)0, (byte)0, (byte)0);
                DrawSoftShadow(dc, cardRect, layout.OuterCornerRadius, tint);
            }

            if (bg.WindowChrome || layout.Inset > 0)
            {
                var cardFill = bg.Inset > 0
                    ? doc.AnalyzeOuterEdges(area).EdgeColor
                    : ((byte)0x1E, (byte)0x24, (byte)0x30);
                var cardColor = Color.FromRgb(cardFill.Item1, cardFill.Item2, cardFill.Item3);
                dc.DrawRoundedRectangle(FreezeBrush(cardColor), null, cardRect, layout.OuterCornerRadius, layout.OuterCornerRadius);

                if (bg.WindowChrome)
                {
                    dc.PushClip(new RectangleGeometry(cardRect, layout.OuterCornerRadius, layout.OuterCornerRadius));
                    var headerColor = BackdropStudioMath.IsLightRgb(cardColor.R, cardColor.G, cardColor.B)
                        ? Color.FromRgb(0xF1, 0xF5, 0xF9)
                        : Color.FromRgb(0x1E, 0x24, 0x30);
                    dc.DrawRectangle(FreezeBrush(headerColor), null, new Rect(cardRect.X, cardRect.Y, cardRect.Width, layout.HeaderHeight));
                    Color[] dots = [Color.FromRgb(0xEF, 0x44, 0x44), Color.FromRgb(0xF5, 0x9E, 0x0B), Color.FromRgb(0x22, 0xC5, 0x5E)];
                    for (var i = 0; i < dots.Length; i++)
                    {
                        dc.DrawEllipse(FreezeBrush(dots[i]), null, new Point(cardRect.X + 18 + i * 20, cardRect.Y + layout.HeaderHeight * 0.5), 5.5, 5.5);
                    }
                    dc.Pop();
                }
            }
        }

        var innerRadius = bg.Enabled ? layout.InnerCornerRadius : 0;
        dc.PushClip(new RectangleGeometry(imageRect, innerRadius, innerRadius));
        dc.PushTransform(new TranslateTransform(imageRect.X - area.X, imageRect.Y - area.Y));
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

        if (bg.Enabled && bg.Lighting != BackdropLightingKind.None)
        {
            DrawLightingOverlay(dc, canvasRect, bg.Lighting);
        }
    }

    public static void DrawAnnotation(DrawingContext dc, Annotation a)
    {
        var brush = FreezeBrush(a.Color);
        switch (a)
        {
            case BoxAnnotation { Kind: BoxKind.Rectangle } b:
                var rectRad = Math.Clamp(b.CornerRadius, 0, Math.Min(b.Rect.Width, b.Rect.Height) / 2);
                dc.DrawRoundedRectangle(null, MakePen(brush, b.Stroke, b.DashStyle), b.Rect, rectRad, rectRad);
                break;
            case BoxAnnotation { Kind: BoxKind.Filled } b:
                var fillRad = Math.Clamp(b.CornerRadius, 0, Math.Min(b.Rect.Width, b.Rect.Height) / 2);
                dc.DrawRoundedRectangle(brush, null, b.Rect, fillRad, fillRad);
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
        var rect = t.Bounds;
        var verticalOffset = Math.Max(padY, (rect.Height - text.Height) / 2.0);
        var textOrigin = new Point(t.Origin.X + padX, t.Origin.Y + verticalOffset);

        if (t.HasBackground)
        {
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

    private static (byte R, byte G, byte B) DrawBackdrop(DrawingContext dc, Rect canvasRect, BackgroundStyle bg)
    {
        var (from, to) = BackgroundStyle.Presets[Math.Clamp(bg.Preset, 0, BackgroundStyle.Presets.Length - 1)];
        var baseRgb = ((byte)((from.R + to.R) / 2), (byte)((from.G + to.G) / 2), (byte)((from.B + to.B) / 2));

        switch (bg.SourceKind)
        {
            case BackdropSourceKind.Solid:
            {
                if (BackdropStudioMath.TryParseHexColor(bg.SolidHex, out var r, out var g, out var b))
                {
                    dc.DrawRectangle(FreezeBrush(Color.FromRgb(r, g, b)), null, canvasRect);
                    baseRgb = (r, g, b);
                }
                else
                {
                    dc.DrawRectangle(FreezeBrush(from), null, canvasRect);
                }
                break;
            }
            case BackdropSourceKind.Pattern:
            {
                var spec = BackdropStudioMath.PresetFor(bg.Pattern);
                var (br, bgc, bb) = BackdropStudioMath.UnpackRgb(spec.BackgroundRgb);
                var (ir, ig, ib) = BackdropStudioMath.UnpackRgb(spec.InkRgb);
                dc.DrawRectangle(FreezeBrush(Color.FromRgb(br, bgc, bb)), null, canvasRect);
                var inkBrush = FreezeBrush(Color.FromArgb((byte)Math.Clamp((int)Math.Round(spec.InkAlpha * 255), 8, 220), ir, ig, ib));
                DrawProceduralPattern(dc, canvasRect, spec, inkBrush);
                baseRgb = (br, bgc, bb);
                break;
            }
            case BackdropSourceKind.Wallpaper when !string.IsNullOrWhiteSpace(bg.WallpaperPath) && File.Exists(bg.WallpaperPath):
            {
                var wp = LoadWallpaper(bg.WallpaperPath!, (int)Math.Round(Math.Clamp(bg.WallpaperBlur, 0, 24)));
                if (wp is not null)
                {
                    dc.DrawRectangle(FreezeBrush(Color.FromRgb(0x0F, 0x17, 0x2A)), null, canvasRect);
                    dc.PushClip(new RectangleGeometry(canvasRect));
                    if (bg.WallpaperFit == WallpaperFitMode.Tile)
                    {
                        var tileBrush = new ImageBrush(wp)
                        {
                            TileMode = TileMode.Tile,
                            Viewport = new Rect(0, 0, wp.PixelWidth, wp.PixelHeight),
                            ViewportUnits = BrushMappingMode.Absolute,
                        };
                        tileBrush.Freeze();
                        dc.DrawRectangle(tileBrush, null, canvasRect);
                    }
                    else
                    {
                        var dest = BackdropStudioMath.ComputeWallpaperRect(canvasRect.Width, canvasRect.Height, wp.PixelWidth, wp.PixelHeight, bg.WallpaperFit);
                        dc.DrawImage(wp, new Rect(dest.X, dest.Y, dest.Width, dest.Height));
                    }
                    if (bg.WallpaperDim > 0.005)
                    {
                        var alpha = (byte)Math.Clamp((int)Math.Round(bg.WallpaperDim * 255), 0, 200);
                        dc.DrawRectangle(FreezeBrush(Color.FromArgb(alpha, 0, 0, 0)), null, canvasRect);
                    }
                    dc.Pop();
                    baseRgb = (20, 24, 38);
                    break;
                }
                goto default;
            }
            default:
            {
                var gradient = new LinearGradientBrush(from, to, new Point(0, 0), new Point(1, 1));
                gradient.Freeze();
                dc.DrawRectangle(gradient, null, canvasRect);
                break;
            }
        }
        return baseRgb;
    }

    private static BitmapSource? LoadWallpaper(string path, int blurRadius)
    {
        var key = (path, blurRadius);
        lock (WallpaperCache)
        {
            if (WallpaperCache.TryGetValue(key, out var cached))
                return cached;
        }
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(path, UriKind.Absolute);
            bi.DecodePixelWidth = 1024;
            bi.EndInit();
            bi.Freeze();
            BitmapSource result = bi;
            if (blurRadius >= 1)
            {
                var bgra = result.Format == PixelFormats.Bgra32 ? result : new FormatConvertedBitmap(result, PixelFormats.Bgra32, null, 0);
                var stride = bgra.PixelWidth * 4;
                var px = new byte[stride * bgra.PixelHeight];
                bgra.CopyPixels(px, stride, 0);
                var blurred = RedactionPixelOps.ApplyGaussianBlur(px, bgra.PixelWidth, bgra.PixelHeight, blurRadius);
                var outBmp = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgra32, null, blurred, stride);
                outBmp.Freeze();
                result = outBmp;
            }
            lock (WallpaperCache)
            {
                if (WallpaperCache.Count >= 6) WallpaperCache.Clear();
                WallpaperCache[key] = result;
            }
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static void DrawProceduralPattern(DrawingContext dc, Rect bounds, BackdropPatternPreset spec, Brush inkBrush)
    {
        var step = Math.Max(8, spec.CellSize);
        var pen = new Pen(inkBrush, Math.Max(0.8, spec.LineWidth));
        pen.Freeze();
        dc.PushClip(new RectangleGeometry(bounds));
        switch (spec.Kind)
        {
            case BackdropPatternKind.Dots:
                for (var y = step * 0.5; y < bounds.Height; y += step)
                for (var x = step * 0.5; x < bounds.Width; x += step)
                    dc.DrawEllipse(inkBrush, null, new Point(x, y), spec.LineWidth, spec.LineWidth);
                break;
            case BackdropPatternKind.Grid:
                for (var x = 0.0; x <= bounds.Width; x += step) dc.DrawLine(pen, new Point(x, 0), new Point(x, bounds.Height));
                for (var y = 0.0; y <= bounds.Height; y += step) dc.DrawLine(pen, new Point(0, y), new Point(bounds.Width, y));
                break;
            case BackdropPatternKind.Diagonal:
                for (var d = -bounds.Height; d < bounds.Width + bounds.Height; d += step)
                    dc.DrawLine(pen, new Point(d, 0), new Point(d + bounds.Height, bounds.Height));
                break;
            case BackdropPatternKind.Crosshatch:
                for (var d = -bounds.Height; d < bounds.Width + bounds.Height; d += step)
                {
                    dc.DrawLine(pen, new Point(d, 0), new Point(d + bounds.Height, bounds.Height));
                    dc.DrawLine(pen, new Point(d + bounds.Height, 0), new Point(d, bounds.Height));
                }
                break;
            case BackdropPatternKind.Ripples:
            {
                var center = new Point(bounds.Width * 0.5, bounds.Height * 0.5);
                var maxR = Math.Sqrt(bounds.Width * bounds.Width + bounds.Height * bounds.Height) * 0.65;
                for (var r = step; r <= maxR; r += step)
                    dc.DrawEllipse(null, pen, center, r, r);
                break;
            }
            case BackdropPatternKind.Topo:
                for (var y = step * 0.5; y < bounds.Height + step; y += step * 0.7)
                {
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(new Point(0, y), false, false);
                        for (var x = 24.0; x <= bounds.Width + 24; x += 24)
                            ctx.LineTo(new Point(x, y + Math.Sin(x * 0.015 + y * 0.03) * 14), true, false);
                    }
                    g.Freeze();
                    dc.DrawGeometry(null, pen, g);
                }
                break;
            case BackdropPatternKind.Paper:
                for (var x = 0.0; x < bounds.Width; x += step)
                    dc.DrawLine(pen, new Point(x, 0), new Point(x, bounds.Height));
                break;
            case BackdropPatternKind.Fluted:
            {
                for (var x = 0.0; x < bounds.Width; x += step)
                {
                    var band = new LinearGradientBrush(
                        Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
                        Color.FromArgb(0x00, 0x00, 0x00, 0x00),
                        new Point(0, 0), new Point(1, 0));
                    band.Freeze();
                    dc.DrawRectangle(band, null, new Rect(x, 0, step * 0.55, bounds.Height));
                }
                break;
            }
        }
        dc.Pop();
    }

    private static void DrawLightingOverlay(DrawingContext dc, Rect bounds, BackdropLightingKind lighting)
    {
        dc.PushClip(new RectangleGeometry(bounds));
        switch (lighting)
        {
            case BackdropLightingKind.WindowFrame:
            case BackdropLightingKind.Blinds:
            {
                var shade = FreezeBrush(Color.FromArgb(0x26, 0x05, 0x08, 0x10));
                var rays = lighting == BackdropLightingKind.Blinds ? 8 : 3;
                var stripW = bounds.Width / (rays * 1.4);
                dc.PushTransform(new RotateTransform(-18, bounds.Width * 0.5, bounds.Height * 0.5));
                for (var i = 0; i < rays; i++)
                    dc.DrawRectangle(shade, null, new Rect(i * stripW * 1.5 - 40, -bounds.Height, stripW * 0.55, bounds.Height * 3));
                dc.Pop();
                break;
            }
            case BackdropLightingKind.Foliage:
            {
                var leaf = FreezeBrush(Color.FromArgb(0x1C, 0x04, 0x09, 0x08));
                var spots = new[] { (0.14, 0.18, 0.18), (0.32, 0.08, 0.14), (0.78, 0.22, 0.20), (0.88, 0.72, 0.17), (0.18, 0.84, 0.16) };
                foreach (var (fx, fy, fr) in spots)
                    dc.DrawEllipse(leaf, null, new Point(bounds.Width * fx, bounds.Height * fy), bounds.Width * fr, bounds.Height * fr * 0.65);
                break;
            }
            case BackdropLightingKind.StudioBeam:
            {
                var beam = new RadialGradientBrush(
                    Color.FromArgb(0x38, 0xFF, 0xFA, 0xE6),
                    Color.FromArgb(0x00, 0xFF, 0xFA, 0xE6))
                {
                    Center = new Point(0.22, 0.15), GradientOrigin = new Point(0.22, 0.15), RadiusX = 0.72, RadiusY = 0.72,
                };
                beam.Freeze();
                dc.DrawRectangle(beam, null, bounds);
                break;
            }
            case BackdropLightingKind.Prism:
            {
                var prism = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0.8),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.20),
                        new GradientStop(Color.FromArgb(0x22, 0xEC, 0x48, 0x99), 0.45),
                        new GradientStop(Color.FromArgb(0x22, 0x38, 0xBD, 0xF8), 0.60),
                        new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.85),
                    },
                };
                prism.Freeze();
                dc.DrawRectangle(prism, null, bounds);
                break;
            }
        }
        dc.Pop();
    }

    private static void DrawSoftShadow(DrawingContext dc, Rect rect, double radius, (byte R, byte G, byte B) rgb)
    {
        for (var i = 8; i >= 1; i--)
        {
            var r = rect;
            r.Inflate(i * 1.5, i * 1.5);
            r.Offset(0, i * 1.2);
            dc.DrawRoundedRectangle(FreezeBrush(Color.FromArgb((byte)(10 - i), rgb.R, rgb.G, rgb.B)), null, r, radius + i, radius + i);
        }
    }

    private static void DrawSpotlights(DrawingContext dc, List<BoxAnnotation> spots, Int32Rect area)
    {
        if (spots.Count == 0) return;
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry(new Rect(area.X, area.Y, area.Width, area.Height)));
        foreach (var s in spots)
        {
            var rad = Math.Clamp(s.CornerRadius, 0, Math.Min(s.Rect.Width, s.Rect.Height) / 2);
            group.Children.Add(new RectangleGeometry(s.Rect, rad, rad));
        }
        group.Freeze();
        var opacity = Math.Clamp(spots[^1].SpotlightOpacity, AnnotateWheelRules.MinSpotlightOpacity, AnnotateWheelRules.MaxSpotlightOpacity);
        var alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255), 25, 230);
        dc.DrawGeometry(FreezeBrush(Color.FromArgb(alpha, 0, 0, 0)), null, group);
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
                var intensity = Math.Clamp(b.BlurIntensity, AnnotateWheelRules.MinBlurIntensity, AnnotateWheelRules.MaxBlurIntensity);
                var cache = BlurCache.GetOrCreateValue(source);
                if (!cache.TryGetValue((key, BlurStyle.Gaussian, intensity), out var blurred))
                {
                    var radius = Math.Clamp((int)Math.Round(intensity * 1.2 + 2), 2, 24);
                    blurred = GaussianBlur(source, intRect, radius);
                    if (cache.Count > 64) cache.Clear();
                    cache[(key, BlurStyle.Gaussian, intensity)] = blurred;
                }
                var rad = Math.Min(4, Math.Min(key.Width, key.Height) * 0.18);
                dc.PushClip(new RectangleGeometry(key, rad, rad));
                dc.DrawImage(blurred, key);
                dc.Pop();
                return;
            }
            default:
            {
                var intensity = Math.Clamp(b.BlurIntensity, AnnotateWheelRules.MinBlurIntensity, AnnotateWheelRules.MaxBlurIntensity);
                var cache = BlurCache.GetOrCreateValue(source);
                if (!cache.TryGetValue((key, BlurStyle.Pixelated, intensity), out var pixelated))
                {
                    var block = Math.Clamp((int)Math.Round(BlockSize(r) * (0.4 + intensity * 0.06)), 4, 64);
                    pixelated = Pixelate(source, intRect, block);
                    if (cache.Count > 64) cache.Clear();
                    cache[(key, BlurStyle.Pixelated, intensity)] = pixelated;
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
