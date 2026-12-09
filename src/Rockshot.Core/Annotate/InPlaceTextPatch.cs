/**
 * [INPUT]: 依赖 Rockshot.Core.Ocr（OcrBox、OcrWord、OcrLine）、Rockshot.Core.Text.OcrText、Rockshot.Core.Annotate.TextAnnotationRules
 * [OUTPUT]: InPlaceTextMatch、EstimatedTextStyle、InPlaceTextPatch（OCR 选区匹配、Coons 边缘双线性背景补丁合成、前景色与字号粗细估算）
 * [POS]: 「原位改字」功能的纯算法核心（BGRA32 字节数组输入输出，不碰 WPF/WinRT）。
 *        App 层 InPlaceTextService 负责 OCR 调用与位图封装，所有几何筛选与像素合成都在此单测覆盖。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Ocr;
using Rockshot.Core.Text;

namespace Rockshot.Core.Annotate;

public sealed record InPlaceTextMatch(string Text, double X, double Y, double Width, double Height, double AverageLineHeight);

public sealed record EstimatedTextStyle(byte R, byte G, byte B, double FontSize, bool Bold);

public static class InPlaceTextPatch
{
    private const double ClickSizeThreshold = 8.0;
    private const double ClickLineInflate = 10.0;
    private const double WordOverlapThreshold = 0.35;

    /// <summary>
    /// 从 OCR 行列表中选出命中的文字区域：单击命中整行，框选收集交叠单词并按行拼接。
    /// </summary>
    public static InPlaceTextMatch? SelectOcrRegion(
        IReadOnlyList<OcrLine> lines,
        double selX,
        double selY,
        double selW,
        double selH)
    {
        if (lines.Count == 0) return null;

        if (selW < ClickSizeThreshold && selH < ClickSizeThreshold)
        {
            var cx = selX + selW / 2;
            var cy = selY + selH / 2;
            OcrLine? best = null;
            var bestInside = false;
            var bestDistSq = double.MaxValue;

            foreach (var line in lines)
            {
                if (line.Words.Count == 0 || line.Box.IsEmpty) continue;
                var expanded = line.Box.Inflate(ClickLineInflate, ClickLineInflate);
                if (!ContainsPoint(expanded, cx, cy)) continue;

                var exactInside = ContainsPoint(line.Box, cx, cy);
                var dx = line.Box.MidX - cx;
                var dy = line.Box.MidY - cy;
                var distSq = dx * dx + dy * dy;

                if (best is null
                    || (exactInside && !bestInside)
                    || (exactInside == bestInside && distSq < bestDistSq))
                {
                    best = line;
                    bestInside = exactInside;
                    bestDistSq = distSq;
                }
            }

            if (best is null) return null;
            var text = OcrText.CollapseCjkSpaces(best.Text);
            if (text.Length == 0) return null;
            return new InPlaceTextMatch(text, best.Box.X, best.Box.Y, best.Box.Width, best.Box.Height, best.Box.Height);
        }

        var selection = new OcrBox(selX, selY, selW, selH);
        var matchedLines = new List<string>();
        var matchedBoxes = new List<OcrBox>();
        var lineHeights = new List<double>();

        foreach (var line in lines)
        {
            var words = new List<OcrWord>();
            foreach (var w in line.Words)
            {
                if (w.Box.IsEmpty) continue;
                if (ContainsPoint(selection, w.Box.MidX, w.Box.MidY) || OverlapRatio(w.Box, selection) >= WordOverlapThreshold)
                    words.Add(w);
            }

            if (words.Count == 0) continue;
            var lineText = OcrText.CollapseCjkSpaces(string.Join(" ", words.Select(w => w.Text)));
            if (lineText.Length == 0) continue;

            matchedLines.Add(lineText);
            var lineBox = OcrBox.Union(words.Select(w => w.Box));
            matchedBoxes.Add(lineBox);
            lineHeights.Add(lineBox.Height);
        }

        if (matchedLines.Count == 0) return null;
        var union = OcrBox.Union(matchedBoxes);
        if (union.IsEmpty) return null;
        return new InPlaceTextMatch(string.Join("\n", matchedLines), union.X, union.Y, union.Width, union.Height, lineHeights.Average());
    }

    /// <summary>
    /// 在 BGRA32 图像中采样目标框四边外侧 2px（每点取 3 邻域中位数去噪），
    /// 用 Coons 双线性曲面插值生成干净的背景补丁（输出尺寸 rectW × rectH × 4）。
    /// </summary>
    public static byte[] SynthesizeCleanPatch(byte[] bgra, int imgWidth, int imgHeight, int rectX, int rectY, int rectW, int rectH)
    {
        if (imgWidth <= 0 || imgHeight <= 0 || rectW <= 0 || rectH <= 0) return [];
        if (bgra.Length < imgWidth * imgHeight * 4) return [];

        var topY = rectY >= 2 ? rectY - 2 : (rectY >= 1 ? 0 : Math.Min(imgHeight - 1, rectY + rectH + 1));
        var botY = rectY + rectH + 1 < imgHeight ? rectY + rectH + 1 : (rectY + rectH < imgHeight ? imgHeight - 1 : Math.Max(0, rectY - 2));
        var leftX = rectX >= 2 ? rectX - 2 : (rectX >= 1 ? 0 : Math.Min(imgWidth - 1, rectX + rectW + 1));
        var rightX = rectX + rectW + 1 < imgWidth ? rectX + rectW + 1 : (rectX + rectW < imgWidth ? imgWidth - 1 : Math.Max(0, rectX - 2));

        var top = new (byte B, byte G, byte R)[rectW];
        var bot = new (byte B, byte G, byte R)[rectW];
        for (var x = 0; x < rectW; x++)
        {
            var ix = Math.Clamp(rectX + x, 0, imgWidth - 1);
            top[x] = SampleHorizontalMedian3(bgra, imgWidth, ix, topY);
            bot[x] = SampleHorizontalMedian3(bgra, imgWidth, ix, botY);
        }

        var left = new (byte B, byte G, byte R)[rectH];
        var right = new (byte B, byte G, byte R)[rectH];
        for (var y = 0; y < rectH; y++)
        {
            var iy = Math.Clamp(rectY + y, 0, imgHeight - 1);
            left[y] = SampleVerticalMedian3(bgra, imgWidth, imgHeight, leftX, iy);
            right[y] = SampleVerticalMedian3(bgra, imgWidth, imgHeight, rightX, iy);
        }

        var tl = SampleHorizontalMedian3(bgra, imgWidth, leftX, topY);
        var tr = SampleHorizontalMedian3(bgra, imgWidth, rightX, topY);
        var bl = SampleHorizontalMedian3(bgra, imgWidth, leftX, botY);
        var br = SampleHorizontalMedian3(bgra, imgWidth, rightX, botY);

        var spanX = rightX - leftX;
        var spanY = botY - topY;
        var patch = new byte[rectW * rectH * 4];

        for (var y = 0; y < rectH; y++)
        {
            var v = spanY > 0
                ? Math.Clamp((double)(rectY + y - topY) / spanY, 0, 1)
                : (rectH <= 1 ? 0.5 : (double)y / (rectH - 1));
            var l = left[y];
            var r = right[y];

            for (var x = 0; x < rectW; x++)
            {
                var u = spanX > 0
                    ? Math.Clamp((double)(rectX + x - leftX) / spanX, 0, 1)
                    : (rectW <= 1 ? 0.5 : (double)x / (rectW - 1));
                var t = top[x];
                var b = bot[x];

                var idx = (y * rectW + x) * 4;
                patch[idx] = CoonsChannel(u, v, t.B, b.B, l.B, r.B, tl.B, tr.B, bl.B, br.B);
                patch[idx + 1] = CoonsChannel(u, v, t.G, b.G, l.G, r.G, tl.G, tr.G, bl.G, br.G);
                patch[idx + 2] = CoonsChannel(u, v, t.R, b.R, l.R, r.R, tl.R, tr.R, bl.R, br.R);
                patch[idx + 3] = 255;
            }
        }

        return patch;
    }

    /// <summary>
    /// 对比原图与干净背景补丁的色差，提取中位前景色并估算字号与粗体。
    /// </summary>
    public static EstimatedTextStyle EstimateStyle(
        byte[] bgra,
        int imgWidth,
        int imgHeight,
        byte[] cleanPatch,
        int rectX,
        int rectY,
        int rectW,
        int rectH,
        double lineHeight)
    {
        var baseHeight = lineHeight > 0 ? lineHeight : rectH;
        var fontSize = TextAnnotationRules.ClampFontSize(Math.Round(baseHeight * 0.86));

        if (imgWidth <= 0 || imgHeight <= 0 || rectW <= 0 || rectH <= 0
            || bgra.Length < imgWidth * imgHeight * 4
            || cleanPatch.Length < rectW * rectH * 4)
        {
            return new EstimatedTextStyle(0x11, 0x11, 0x11, fontSize, false);
        }

        var samples = new List<(double Dist, byte R, byte G, byte B)>(rectW * rectH);
        var maxDist = 0.0;

        for (var y = 0; y < rectH; y++)
        {
            var iy = rectY + y;
            if (iy < 0 || iy >= imgHeight) continue;
            for (var x = 0; x < rectW; x++)
            {
                var ix = rectX + x;
                if (ix < 0 || ix >= imgWidth) continue;

                var oi = (iy * imgWidth + ix) * 4;
                var ci = (y * rectW + x) * 4;
                var db = bgra[oi] - cleanPatch[ci];
                var dg = bgra[oi + 1] - cleanPatch[ci + 1];
                var dr = bgra[oi + 2] - cleanPatch[ci + 2];
                var dist = Math.Sqrt(dr * dr + dg * dg + db * db);
                if (dist > maxDist) maxDist = dist;
                samples.Add((dist, bgra[oi + 2], bgra[oi + 1], bgra[oi]));
            }
        }

        if (samples.Count == 0)
            return new EstimatedTextStyle(0x11, 0x11, 0x11, fontSize, false);

        var threshold = Math.Max(24.0, maxDist * 0.45);
        var ink = samples.Where(s => s.Dist >= threshold).ToList();
        var inkRatio = (double)ink.Count / samples.Count;

        if (ink.Count < 6)
        {
            var take = Math.Max(1, (int)Math.Ceiling(samples.Count * 0.12));
            ink = samples.OrderByDescending(s => s.Dist).Take(take).ToList();
        }

        var medR = MedianByte(ink.Select(s => s.R));
        var medG = MedianByte(ink.Select(s => s.G));
        var medB = MedianByte(ink.Select(s => s.B));
        return new EstimatedTextStyle(medR, medG, medB, fontSize, inkRatio > 0.24);
    }

    private static bool ContainsPoint(OcrBox box, double x, double y) =>
        x >= box.X && x <= box.Right && y >= box.Y && y <= box.Bottom;

    private static double OverlapRatio(OcrBox word, OcrBox selection)
    {
        var area = word.Width * word.Height;
        if (area <= 0) return 0;
        var ix = Math.Min(word.Right, selection.Right) - Math.Max(word.X, selection.X);
        var iy = Math.Min(word.Bottom, selection.Bottom) - Math.Max(word.Y, selection.Y);
        if (ix <= 0 || iy <= 0) return 0;
        return (ix * iy) / area;
    }

    private static (byte B, byte G, byte R) SampleHorizontalMedian3(byte[] bgra, int imgWidth, int x, int y)
    {
        var x0 = Math.Max(0, x - 1);
        var x2 = Math.Min(imgWidth - 1, x + 1);
        var i0 = (y * imgWidth + x0) * 4;
        var i1 = (y * imgWidth + x) * 4;
        var i2 = (y * imgWidth + x2) * 4;
        return (
            Median3(bgra[i0], bgra[i1], bgra[i2]),
            Median3(bgra[i0 + 1], bgra[i1 + 1], bgra[i2 + 1]),
            Median3(bgra[i0 + 2], bgra[i1 + 2], bgra[i2 + 2]));
    }

    private static (byte B, byte G, byte R) SampleVerticalMedian3(byte[] bgra, int imgWidth, int imgHeight, int x, int y)
    {
        var y0 = Math.Max(0, y - 1);
        var y2 = Math.Min(imgHeight - 1, y + 1);
        var i0 = (y0 * imgWidth + x) * 4;
        var i1 = (y * imgWidth + x) * 4;
        var i2 = (y2 * imgWidth + x) * 4;
        return (
            Median3(bgra[i0], bgra[i1], bgra[i2]),
            Median3(bgra[i0 + 1], bgra[i1 + 1], bgra[i2 + 1]),
            Median3(bgra[i0 + 2], bgra[i1 + 2], bgra[i2 + 2]));
    }

    private static byte Median3(byte a, byte b, byte c)
    {
        if (a > b) (a, b) = (b, a);
        if (b > c) (b, c) = (c, b);
        if (a > b) (a, b) = (b, a);
        return b;
    }

    private static byte CoonsChannel(double u, double v, byte t, byte b, byte l, byte r, byte tl, byte tr, byte bl, byte br)
    {
        var bilinear = (1 - u) * (1 - v) * tl + u * (1 - v) * tr + (1 - u) * v * bl + u * v * br;
        var value = (1 - v) * t + v * b + (1 - u) * l + u * r - bilinear;
        return (byte)Math.Clamp((int)Math.Round(value), 0, 255);
    }

    private static byte MedianByte(IEnumerable<byte> values)
    {
        var arr = values.ToArray();
        if (arr.Length == 0) return 0;
        Array.Sort(arr);
        return arr[arr.Length / 2];
    }
}
