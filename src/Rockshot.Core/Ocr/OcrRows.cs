/**
 * [INPUT]: 依赖 Ocr/OcrLayout（OcrLine、OcrBox）
 * [OUTPUT]: OcrCell、OcrRow、OcrTextMetrics（中位数、终端列宽）、OcrRowClusterer（单元格切分与按行聚类）
 * [POS]: 表格与代码两个还原器共用的几何底座，两者互不依赖。移植自 macOS 版 OCRRowClustering。
 *        差别：Windows OCR 给出单词框，所以单元格按真实单词间距切分，不按文字宽度估算；坐标原点在左上。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Ocr;

public sealed record OcrCell(string Text, double MinX, double MaxX, double MinY, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public double MidX => (MinX + MaxX) / 2;
    public double MidY => (MinY + MaxY) / 2;
}

/// <summary>同一视觉行的单元格，从左到右。</summary>
public sealed record OcrRow(IReadOnlyList<OcrCell> Cells)
{
    public double MidY => Cells.Count == 0 ? 0 : Cells.Average(c => c.MidY);
    public double MinX => Cells.Count == 0 ? 0 : Cells.Min(c => c.MinX);
}

public static class OcrTextMetrics
{
    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0) return 0;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2 : sorted[mid];
    }

    /// <summary>终端列宽：中日韩与 emoji 占 2 列，组合符号占 0 列。</summary>
    public static int DisplayWidth(string text)
    {
        var total = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var v = rune.Value;
            if (v is >= 0x0300 and <= 0x036F or >= 0x200B and <= 0x200F or >= 0xFE00 and <= 0xFE0F) continue;
            total += v is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
                or >= 0xFE30 and <= 0xFE6F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1FAFF
                or >= 0x20000 and <= 0x3FFFD ? 2 : 1;
        }
        return total;
    }
}

public static class OcrRowClusterer
{
    /// <summary>单词间距超过行高的这个倍数就切成两个单元格。正常词间距约 0.3 倍行高。</summary>
    public const double CellGapInHeights = 0.9;

    /// <summary>
    /// splitsWordGaps=true：按单词间的大空隙把一行切成多个单元格（表格用）。
    /// false：整行一个单元格（代码用，缩进与行号由几何还原）。
    /// </summary>
    public static List<OcrCell> Cells(IEnumerable<OcrLine> lines, bool splitsWordGaps)
    {
        var cells = new List<OcrCell>();
        foreach (var line in lines)
        {
            if (line.Words.Count == 0 || line.Box.IsEmpty) continue;
            if (!splitsWordGaps)
            {
                cells.Add(MakeCell(line.Words));
                continue;
            }
            var height = OcrTextMetrics.Median(line.Words.Select(w => w.Box.Height));
            var run = new List<OcrWord> { line.Words[0] };
            for (var i = 1; i < line.Words.Count; i++)
            {
                var gap = line.Words[i].Box.X - line.Words[i - 1].Box.Right;
                if (gap > height * CellGapInHeights)
                {
                    cells.Add(MakeCell(run));
                    run = [];
                }
                run.Add(line.Words[i]);
            }
            cells.Add(MakeCell(run));
        }
        return cells;
    }

    private static OcrCell MakeCell(IReadOnlyList<OcrWord> words)
    {
        var box = OcrBox.Union(words.Select(w => w.Box));
        return new OcrCell(JoinWords(words), box.X, box.Right, box.Y, box.Bottom);
    }

    /// <summary>拉丁词之间补空格；中日韩字之间不补（Windows OCR 把汉字逐字拆成单词）。</summary>
    public static string JoinWords(IEnumerable<OcrWord> words)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var w in words)
        {
            if (sb.Length > 0 && !(Text.OcrText.IsCjk(sb[^1]) && w.Text.Length > 0 && Text.OcrText.IsCjk(w.Text[0]))) sb.Append(' ');
            sb.Append(w.Text);
        }
        return sb.ToString();
    }

    /// <summary>从上到下按行分组。单元格中心离行中心不超过较大高度的一半，就算同一行。</summary>
    public static List<OcrRow> Rows(IEnumerable<OcrCell> cells)
    {
        var groups = new List<List<OcrCell>>();
        foreach (var cell in cells.OrderBy(c => c.MidY))
        {
            if (groups.Count > 0 && Belongs(cell, groups[^1])) groups[^1].Add(cell);
            else groups.Add([cell]);
        }
        return groups.Select(g => new OcrRow(g.OrderBy(c => c.MinX).ToList())).ToList();
    }

    private static bool Belongs(OcrCell cell, List<OcrCell> group)
    {
        var center = group.Average(c => c.MidY);
        var height = OcrTextMetrics.Median(group.Select(c => c.Height));
        return Math.Abs(cell.MidY - center) <= 0.5 * Math.Max(cell.Height, height);
    }
}
