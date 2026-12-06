/**
 * [INPUT]: 依赖 Rockshot.Core.Composer（StitchLayout、BentoLayout、SmartSlicer）、Annotate/BackgroundStyle（渐变预设）、Capture/ImageCodec
 * [OUTPUT]: ComposerRenderer（Stitch 拼接、Bento 版式、Slice 切页、LumaRows 取灰度供切片分析）
 * [POS]: 拼图工作室的像素层：Core 算矩形，这里按矩形画卡片、阴影、角标、箭头、分割线，出 96 DPI 位图。
 *        与 mac 的 BentoComposerEngine.render、SlicePageRenderer 对应；背景渐变复用标注编辑器的预设，两边观感一致。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Annotate;
using Rockshot.App.Capture;
using Rockshot.Core.Composer;

namespace Rockshot.App.Composer;

internal static class ComposerRenderer
{
    // ============================================================
    // MARK: - Stitch
    // ============================================================

    /// <summary>多图拼成一条；gap 为图间距，background 为 null 时间隙透明。</summary>
    public static BitmapSource Stitch(IReadOnlyList<BitmapSource> images, StitchDirection direction, double gap, Color? background)
    {
        var (_, rects, width, height) = StitchLayout.Layout(images.Select(Size).ToList(), direction, gap);
        return Render(width, height, dc =>
        {
            if (background is { } bg) dc.DrawRectangle(Solid(bg), null, new Rect(0, 0, width, height));
            for (var i = 0; i < images.Count; i++)
                if (rects[i].Width > 0) dc.DrawImage(images[i], ToRect(rects[i]));
        });
    }

    // ============================================================
    // MARK: - Bento
    // ============================================================

    public static BitmapSource? Bento(IReadOnlyList<BitmapSource> images, BentoKind kind, BentoStyle style, int gradient)
    {
        if (BentoLayout.Layout(kind, images.Select(Size).ToList(), style) is not { } plan) return null;
        var padding = Math.Round(plan.Width * style.PaddingFraction);
        var shadow = padding * 0.8;
        return Render(plan.Width, plan.Height, dc =>
        {
            DrawGradient(dc, new Rect(0, 0, plan.Width, plan.Height), gradient);
            if (plan.SplitFrame is { } frame)
            {
                var full = ToRect(frame);
                DrawShadow(dc, full, plan.CornerRadius, shadow, style.ShadowOpacity);
                dc.PushClip(new RectangleGeometry(full, plan.CornerRadius, plan.CornerRadius));
                foreach (var cell in plan.Cells)
                {
                    dc.PushClip(new RectangleGeometry(ToRect(cell.Clip)));
                    dc.DrawImage(images[cell.ImageIndex], ToRect(BentoLayout.AspectFill(Size(images[cell.ImageIndex]), frame)));
                    dc.Pop();
                }
                dc.Pop();
                DrawSplitHandle(dc, full, plan.Width);
            }
            else
            {
                foreach (var cell in plan.Cells)
                {
                    var clip = ToRect(cell.Clip);
                    DrawShadow(dc, clip, plan.CornerRadius, shadow, style.ShadowOpacity);
                    dc.PushClip(new RectangleGeometry(clip, plan.CornerRadius, plan.CornerRadius));
                    dc.DrawImage(images[cell.ImageIndex], ToRect(BentoLayout.AspectFill(Size(images[cell.ImageIndex]), cell.Clip)));
                    dc.Pop();
                }
            }
            foreach (var c in plan.Connectors) DrawArrow(dc, ToRect(c));
            foreach (var cell in plan.Cells)
                if (cell.Badge is { } badge) DrawBadge(dc, ToRect(cell.Clip), badge, plan.Width);
        });
    }

    private static void DrawSplitHandle(DrawingContext dc, Rect frame, double canvasWidth)
    {
        var x = frame.X + Math.Floor(frame.Width / 2);
        var line = new Pen(Brushes.White, Math.Max(3, canvasWidth * 0.0016));
        line.Freeze();
        dc.DrawLine(line, new Point(x, frame.Y), new Point(x, frame.Bottom));
        var r = Math.Max(14, canvasWidth * 0.011);
        var center = new Point(x, frame.Y + frame.Height / 2);
        dc.DrawEllipse(Brushes.White, null, center, r, r);
        var chevron = new Pen(Solid(Color.FromRgb(0x33, 0x41, 0x55)), Math.Max(2, r * 0.16)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        chevron.Freeze();
        var s = r * 0.35;
        foreach (var dir in new[] { -1, 1 })
        {
            var tip = new Point(center.X + dir * r * 0.62, center.Y);
            dc.DrawLine(chevron, tip, new Point(tip.X - dir * s, tip.Y - s));
            dc.DrawLine(chevron, tip, new Point(tip.X - dir * s, tip.Y + s));
        }
    }

    private static void DrawArrow(DrawingContext dc, Rect gap)
    {
        var size = Math.Min(gap.Width * 0.5, 48);
        var c = new Point(gap.X + gap.Width / 2, gap.Y + gap.Height / 2);
        var pen = new Pen(Solid(Colors.White, 0.92), Math.Max(3, size * 0.14)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawLine(pen, new Point(c.X - size / 2, c.Y), new Point(c.X + size / 2, c.Y));
        dc.DrawLine(pen, new Point(c.X + size / 2, c.Y), new Point(c.X + size * 0.12, c.Y - size * 0.36));
        dc.DrawLine(pen, new Point(c.X + size / 2, c.Y), new Point(c.X + size * 0.12, c.Y + size * 0.36));
    }

    /// <summary>格子左上角的半透明深色胶囊角标。</summary>
    private static void DrawBadge(DrawingContext dc, Rect cell, string text, double canvasWidth)
    {
        var size = Math.Max(14, canvasWidth * 0.0125);
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), size, Brushes.White, 1);
        var margin = size * 0.9;
        var pill = new Rect(cell.X + margin, cell.Y + margin, ft.Width + size * 1.4, ft.Height + size * 0.5);
        dc.DrawRoundedRectangle(Solid(Color.FromRgb(0x0F, 0x17, 0x2A), 0.62), null, pill, pill.Height / 2, pill.Height / 2);
        dc.DrawText(ft, new Point(pill.X + size * 0.7, pill.Y + size * 0.25));
    }

    // ============================================================
    // MARK: - Slicer
    // ============================================================

    /// <summary>页面框：渐变背景、留白、圆角、页码角标。null 表示直接输出切片原图。</summary>
    public sealed record SliceFrame(int Gradient, double PaddingFraction = 0.07, double CornerFraction = 0.028, double ShadowOpacity = 0.34, bool PageBadge = true);

    public static IReadOnlyList<BitmapSource> Slice(BitmapSource image, SlicePlan plan, SliceAspect aspect, SliceFrame? frame)
    {
        var pages = new List<BitmapSource>();
        var ranges = plan.Ranges;
        for (var i = 0; i < ranges.Count; i++)
        {
            var (start, end) = ranges[i];
            var part = new CroppedBitmap(image, new Int32Rect(0, start, image.PixelWidth, end - start));
            part.Freeze();
            pages.Add(frame is null ? part : FramePage(part, image.PixelWidth, aspect, frame, $"{i + 1}/{ranges.Count}"));
        }
        return pages;
    }

    private static BitmapSource FramePage(BitmapSource part, int imageWidth, SliceAspect aspect, SliceFrame f, string badge)
    {
        var pad = Math.Round(imageWidth * f.PaddingFraction);
        var pageWidth = imageWidth + 2 * pad;
        var pageHeight = Math.Round(pageWidth / aspect.Ratio());
        var corner = imageWidth * f.CornerFraction;
        var card = new Rect(pad, pad, imageWidth, Math.Min(part.PixelHeight, pageHeight - 2 * pad));
        return Render(pageWidth, pageHeight, dc =>
        {
            DrawGradient(dc, new Rect(0, 0, pageWidth, pageHeight), f.Gradient);
            DrawShadow(dc, card, corner, pad * 0.8, f.ShadowOpacity);
            dc.PushClip(new RectangleGeometry(card, corner, corner));
            dc.DrawRectangle(Brushes.White, null, card);
            dc.DrawImage(part, new Rect(card.X, card.Y, part.PixelWidth, part.PixelHeight));
            dc.Pop();
            if (f.PageBadge)
            {
                var size = Math.Max(14, pageWidth * 0.022);
                var ft = new FormattedText(badge, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, Brushes.White, 1);
                var pill = new Rect(pageWidth - pad - ft.Width - size * 1.2, pageHeight - pad / 2 - (ft.Height + size * 0.4) / 2, ft.Width + size * 1.2, ft.Height + size * 0.4);
                dc.DrawRoundedRectangle(Solid(Colors.Black, 0.32), null, pill, pill.Height / 2, pill.Height / 2);
                dc.DrawText(ft, new Point(pill.X + size * 0.6, pill.Y + size * 0.2));
            }
        });
    }

    /// <summary>缩到不超过 1024 宽的灰度行，交给 SmartSlicer.RowEnergy。高度不变，切线可直接用于原图。</summary>
    public static (byte[] Luma, int Width) LumaRows(BitmapSource image)
    {
        var width = Math.Min(image.PixelWidth, SmartSlicer.MaxAnalysisWidth);
        BitmapSource source = image;
        if (width != image.PixelWidth)
        {
            source = new TransformedBitmap(image, new ScaleTransform(width / (double)image.PixelWidth, 1));
            source.Freeze();
        }
        var bgra = ImageCodec.Normalize(source);
        var stride = bgra.PixelWidth * 4;
        var px = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(px, stride, 0);
        var luma = new byte[bgra.PixelWidth * bgra.PixelHeight];
        for (int i = 0, j = 0; j < luma.Length; i += 4, j++)
        {
            // 透明像素按白底算，与 mac 先铺白再画一致
            var a = px[i + 3];
            var y = (px[i + 2] * 77 + px[i + 1] * 150 + px[i] * 29) >> 8;
            luma[j] = (byte)(y + (255 - a) * (255 - y) / 255);
        }
        return (luma, bgra.PixelWidth);
    }

    // ============================================================
    // MARK: - Helpers
    // ============================================================

    private static (double W, double H) Size(BitmapSource b) => (b.PixelWidth, b.PixelHeight);
    private static Rect ToRect(LayoutRect r) => new(r.X, r.Y, r.Width, r.Height);

    private static Brush Solid(Color c, double alpha = 1)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static void DrawGradient(DrawingContext dc, Rect rect, int preset)
    {
        var (from, to) = BackgroundStyle.Presets[Math.Clamp(preset, 0, BackgroundStyle.Presets.Length - 1)];
        var brush = new LinearGradientBrush(from, to, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        dc.DrawRectangle(brush, null, rect);
    }

    /// <summary>多层半透明圆角矩形叠出的柔和投影，向下偏移。</summary>
    private static void DrawShadow(DrawingContext dc, Rect rect, double radius, double blur, double opacity)
    {
        if (opacity <= 0 || blur <= 0) return;
        const int layers = 10;
        for (var i = layers; i >= 1; i--)
        {
            var spread = blur * i / layers;
            var r = rect;
            r.Inflate(spread * 0.6, spread * 0.6);
            r.Offset(0, blur * 0.32);
            dc.DrawRoundedRectangle(Solid(Colors.Black, opacity / layers * 0.9), null, r, radius + spread * 0.6, radius + spread * 0.6);
        }
    }

    private static BitmapSource Render(double width, double height, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var rtb = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(width)), Math.Max(1, (int)Math.Ceiling(height)), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return ImageCodec.Normalize(rtb);
    }
}
