/**
 * [INPUT]: 依赖 Annotate/AnnotateDocument（Annotation 基类）、Rockshot.Core.Annotate（StampCatalog、WatermarkLayout、MagnifierMath、MeasureMath）
 * [OUTPUT]: WatermarkAnnotation、StampAnnotation、MagnifierAnnotation、MeasureAnnotation，以及 ExtrasRenderer（画这四种）
 * [POS]: 标注第二批工具（水印、印章、放大镜、测量）的模型与绘制。与 AnnotateRenderer 同一条绘制路径，
 *        预览与导出一致。几何与常量来自 Core，这里只把它们落到 DrawingContext 上。
 *        放大镜取底图像素（不放大其他标注），与 mac 一致；马赛克区域也被放大，所以打码不会从放大镜里漏出来。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Rockshot.Core.Annotate;

namespace Rockshot.App.Annotate;

// ============================================================
// MARK: - Models
// ============================================================

/// <summary>水印覆盖整个图片区域。Single 落在右下角，Diagonal 居中斜放，Tiled 斜向平铺。</summary>
internal sealed class WatermarkAnnotation : Annotation
{
    public string Text { get; set; } = "Rockshot";
    public WatermarkStyle Style { get; set; } = WatermarkStyle.Tiled;
    public double Opacity { get; set; } = WatermarkLayout.DefaultOpacity;
    /// <summary>图片区域（底图像素），创建时取当前裁剪区。</summary>
    public Rect Area { get; set; }
    public double FontSize => WatermarkLayout.DefaultFontSize * (0.6 + Stroke / 10);

    public FormattedText Format(Brush brush) =>
        new(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), FontSize, brush, 1);

    /// <summary>Single 的文字框；其余样式只在中心一块可点中，避免挡住其他标注。</summary>
    public Rect TextRect
    {
        get
        {
            var f = Format(Brushes.Black);
            var margin = Math.Max(16, FontSize * 0.6);
            return Style == WatermarkStyle.Single
                ? new Rect(Area.Right - f.Width - margin, Area.Bottom - f.Height - margin, f.Width, f.Height)
                : new Rect(Area.X + (Area.Width - f.Width) / 2, Area.Y + (Area.Height - f.Height) / 2, f.Width, f.Height);
        }
    }

    public override Rect Bounds => TextRect;
    public override void Offset(Vector v) { }
    public override Annotation Clone() => (WatermarkAnnotation)MemberwiseClone();
}

internal sealed class StampAnnotation : Annotation
{
    public string Sticker { get; set; } = "approved";
    public Point Center { get; set; }
    public double Scale { get; set; } = 1.0;
    /// <summary>贴纸高度（像素），由线宽与滚轮缩放共同决定。</summary>
    public double Height => (32 + Stroke * 6) * Scale;

    public override Rect Bounds
    {
        get
        {
            var s = StampCatalog.Find(Sticker);
            var w = s?.Shape == StampShape.Badge ? ExtrasRenderer.BadgeWidth(s, Height) : Height;
            return new Rect(Center.X - w / 2, Center.Y - Height / 2, w, Height);
        }
    }

    public override void Offset(Vector v) => Center += v;
    public override Annotation Clone() => (StampAnnotation)MemberwiseClone();
}

/// <summary>圆形放大镜：Source 是取样中心，Lens 是镜片中心；拖动时两者一起移动。</summary>
internal sealed class MagnifierAnnotation : Annotation
{
    public Point Source { get; set; }
    public Point Lens { get; set; }
    public double Zoom { get; set; } = MagnifierMath.DefaultZoom;
    public double LensRadius => 48 + Stroke * 8;
    public double SourceRadius => MagnifierMath.SourceRadius(LensRadius, Zoom);

    public override Rect Bounds => new(Lens.X - LensRadius, Lens.Y - LensRadius, LensRadius * 2, LensRadius * 2);
    public override bool Hit(Point p) => (p - Lens).Length <= LensRadius + 4;
    public override void Offset(Vector v) { Source += v; Lens += v; }
    public override Annotation Clone() => (MagnifierAnnotation)MemberwiseClone();
}

internal sealed class MeasureAnnotation : Annotation
{
    public Point A { get; set; }
    public Point B { get; set; }
    public override Rect Bounds => new(A, B);
    public override void Offset(Vector v) { A += v; B += v; }
    public override Annotation Clone() => (MeasureAnnotation)MemberwiseClone();

    public override bool Hit(Point p)
    {
        var ab = B - A;
        var t = ab.LengthSquared < 1 ? 0 : Math.Clamp(Vector.Multiply(p - A, ab) / ab.LengthSquared, 0, 1);
        return (A + ab * t - p).Length <= 10;
    }
}

// ============================================================
// MARK: - Renderer
// ============================================================

internal static class ExtrasRenderer
{
    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily SymbolFont = new("Segoe UI Symbol, Segoe UI Emoji, Segoe UI");

    /// <summary>画第二批标注；不是这四种返回 false。drawBase 画底图与马赛克（放大镜用）。</summary>
    public static bool Draw(DrawingContext dc, Annotation a, Action<DrawingContext> drawBase)
    {
        switch (a)
        {
            case WatermarkAnnotation w: DrawWatermark(dc, w); return true;
            case StampAnnotation s: DrawStamp(dc, s); return true;
            case MagnifierAnnotation m: DrawMagnifier(dc, m, drawBase); return true;
            case MeasureAnnotation m: DrawMeasure(dc, m); return true;
            default: return false;
        }
    }

    private static Brush Solid(Color c, double alpha = 1)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static Color Rgb(uint hex) => Color.FromRgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);

    // ------------------------------------------------------------ watermark

    private static void DrawWatermark(DrawingContext dc, WatermarkAnnotation w)
    {
        if (w.Text.Trim().Length == 0 || w.Area.IsEmpty) return;
        var baseOpacity = Math.Clamp(w.Opacity, AnnotateWheelRules.MinWatermarkOpacity, AnnotateWheelRules.MaxWatermarkOpacity);
        var text = w.Format(Solid(w.Color, baseOpacity * (w.Style == WatermarkStyle.Single ? 2.6 : 1)));
        dc.PushClip(new RectangleGeometry(w.Area));
        var center = new Point(w.Area.X + w.Area.Width / 2, w.Area.Y + w.Area.Height / 2);
        switch (w.Style)
        {
            case WatermarkStyle.Single:
                dc.DrawText(text, w.TextRect.TopLeft);
                break;
            case WatermarkStyle.Diagonal:
                dc.PushTransform(new RotateTransform(WatermarkLayout.DiagonalDegrees, center.X, center.Y));
                var big = w.Format(Solid(w.Color, baseOpacity * 1.4));
                big.SetFontSize(Math.Clamp(w.Area.Width / Math.Max(1, w.Text.Length) * 1.1, w.FontSize, w.FontSize * 4));
                dc.DrawText(big, new Point(center.X - big.Width / 2, center.Y - big.Height / 2));
                dc.Pop();
                break;
            case WatermarkStyle.Tiled:
                dc.PushTransform(new TranslateTransform(center.X, center.Y));
                dc.PushTransform(new RotateTransform(WatermarkLayout.DiagonalDegrees));
                foreach (var (x, y) in WatermarkLayout.Tiles(w.Area.Width, w.Area.Height, text.Width, text.Height))
                    dc.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));
                dc.Pop();
                dc.Pop();
                break;
        }
        dc.Pop();
    }

    // ------------------------------------------------------------ stamp

    private static FormattedText BadgeText(StampSticker s, double height, Brush brush) =>
        new(s.Label ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(UiFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), height * 0.42, brush, 1);

    private static FormattedText GlyphText(string glyph, double size, Brush brush) =>
        new(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(SymbolFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), size, brush, 1);

    /// <summary>胶囊宽度：左右各留半个高度，图标占 0.5 高度加间距。</summary>
    public static double BadgeWidth(StampSticker s, double height) =>
        BadgeText(s, height, Brushes.White).WidthIncludingTrailingWhitespace + height * 1.3;

    private static void DrawStamp(DrawingContext dc, StampAnnotation a)
    {
        if (StampCatalog.Find(a.Sticker) is not { } s) return;
        var fill = Solid(Rgb(s.Fill));
        var fg = Solid(Rgb(s.Foreground));
        var r = a.Bounds;
        // 白边 + 柔和投影，贴在任何底色上都清楚
        var shadow = r;
        shadow.Offset(0, a.Height * 0.06);
        dc.DrawRoundedRectangle(Solid(Colors.Black, 0.18), null, shadow, r.Height / 2, r.Height / 2);
        var ring = new Pen(Brushes.White, Math.Max(2, a.Height * 0.07));
        ring.Freeze();
        dc.DrawRoundedRectangle(fill, ring, r, r.Height / 2, r.Height / 2);
        if (s.Shape == StampShape.Round)
        {
            var g = GlyphText(s.Glyph, a.Height * 0.52, fg);
            dc.DrawText(g, new Point(a.Center.X - g.Width / 2, a.Center.Y - g.Height / 2));
            return;
        }
        var icon = GlyphText(s.Glyph, a.Height * 0.4, fg);
        var label = BadgeText(s, a.Height, fg);
        var x = r.X + a.Height * 0.4;
        dc.DrawText(icon, new Point(x, a.Center.Y - icon.Height / 2));
        dc.DrawText(label, new Point(x + a.Height * 0.55, a.Center.Y - label.Height / 2));
    }

    // ------------------------------------------------------------ magnifier

    private static void DrawMagnifier(DrawingContext dc, MagnifierAnnotation m, Action<DrawingContext> drawBase)
    {
        var lensR = m.LensRadius;
        var srcR = m.SourceRadius;
        var stroke = Solid(m.Color);
        var line = new Pen(stroke, Math.Max(1.5, m.Stroke * 0.5)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        line.Freeze();

        // 光锥：两条外公切线之间铺一层淡色，再描取样圈
        if ((m.Lens - m.Source).Length > lensR + srcR &&
            MagnifierMath.OuterTangents(m.Source.X, m.Source.Y, srcR, m.Lens.X, m.Lens.Y, lensR) is { } t)
        {
            var cone = new StreamGeometry();
            using (var g = cone.Open())
            {
                g.BeginFigure(new Point(t.A1.X, t.A1.Y), true, true);
                g.LineTo(new Point(t.B1.X, t.B1.Y), false, false);
                g.LineTo(new Point(t.B2.X, t.B2.Y), false, false);
                g.LineTo(new Point(t.A2.X, t.A2.Y), false, false);
            }
            cone.Freeze();
            dc.DrawGeometry(Solid(m.Color, 0.14), null, cone);
            dc.DrawLine(line, new Point(t.A1.X, t.A1.Y), new Point(t.B1.X, t.B1.Y));
            dc.DrawLine(line, new Point(t.A2.X, t.A2.Y), new Point(t.B2.X, t.B2.Y));
        }
        dc.DrawEllipse(null, line, m.Source, srcR, srcR);

        // 投影 → 放大的底图 → 边框
        for (var i = 6; i >= 1; i--)
            dc.DrawEllipse(Solid(Colors.Black, 0.035), null, new Point(m.Lens.X, m.Lens.Y + i * 1.2), lensR + i * 1.5, lensR + i * 1.5);
        dc.DrawEllipse(Brushes.White, null, m.Lens, lensR, lensR);
        dc.PushClip(new EllipseGeometry(m.Lens, lensR, lensR));
        dc.PushTransform(new TranslateTransform(m.Lens.X - m.Source.X * m.Zoom, m.Lens.Y - m.Source.Y * m.Zoom));
        dc.PushTransform(new ScaleTransform(m.Zoom, m.Zoom));
        drawBase(dc);
        dc.Pop();
        dc.Pop();
        dc.Pop();
        var border = new Pen(stroke, Math.Max(2, m.Stroke * 0.9));
        border.Freeze();
        dc.DrawEllipse(null, border, m.Lens, lensR, lensR);

        // 倍率角标
        var label = new FormattedText($"{m.Zoom:0.#}×", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(UiFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 11, Brushes.White, 1);
        var pill = new Rect(m.Lens.X - label.Width / 2 - 6, m.Lens.Y + lensR - label.Height - 8, label.Width + 12, label.Height + 2);
        dc.DrawRoundedRectangle(Solid(Colors.Black, 0.55), null, pill, pill.Height / 2, pill.Height / 2);
        dc.DrawText(label, new Point(pill.X + 6, pill.Y + 1));
    }

    // ------------------------------------------------------------ measure

    private static void DrawMeasure(DrawingContext dc, MeasureAnnotation m)
    {
        var v = m.B - m.A;
        if (v.Length < 1) return;
        var color = Solid(m.Color);
        var pen = new Pen(color, Math.Max(1.5, m.Stroke * 0.5)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        var dir = v / v.Length;
        var normal = new Vector(-dir.Y, dir.X) * Math.Max(7, m.Stroke * 2);
        dc.DrawLine(pen, m.A, m.B);
        // 两端的工字横杠
        dc.DrawLine(pen, m.A - normal, m.A + normal);
        dc.DrawLine(pen, m.B - normal, m.B + normal);

        var text = new FormattedText(MeasureMath.Label(v.X, v.Y), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(UiFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 12 + m.Stroke, ContrastOn(m.Color), 1);
        var mid = m.A + v / 2;
        var pill = new Rect(mid.X - text.Width / 2 - 8, mid.Y - text.Height / 2 - 3, text.Width + 16, text.Height + 6);
        // 水平线的标签放在线上方；竖线与斜线的标签压在线中点，不会被画布边缘切掉
        if (Math.Abs(dir.Y) < 0.2) pill.Offset(0, -(pill.Height / 2 + 6));
        dc.DrawRoundedRectangle(color, null, pill, pill.Height / 2, pill.Height / 2);
        dc.DrawText(text, new Point(pill.X + 8, pill.Y + 3));
    }

    private static Brush ContrastOn(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 170 ? Brushes.Black : Brushes.White;
}
