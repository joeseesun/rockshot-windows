/**
 * [INPUT]: 依赖 Ocr/OcrRows（OcrRowClusterer、OcrCell、OcrRow、OcrTextMetrics）
 * [OUTPUT]: OcrTable（行列网格与 Tsv、Csv、Markdown、Html 四种输出）、OcrNumericText、OcrTableExtractor.Extract
 * [POS]: 表格结构还原器，移植自 macOS 版 OCRTableExtractor 与 OCRTableRendering，规则逐条对应。
 *        原理：只看列与列之间的空白竖带（不论左对齐、右对齐、居中都成立），再把单元格分进列。
 *        不碰剪贴板；App 层把 Tsv 与 Html 成对写入，Excel、飞书、WPS 粘贴即为多格表格。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text;

namespace Rockshot.Core.Ocr;

/// <summary>还原出的网格。每行恰好 ColumnCount 格，缺格为 ""。</summary>
public sealed record OcrTable(IReadOnlyList<string[]> Rows, bool HasHeader, IReadOnlySet<int> NumericColumns)
{
    public int ColumnCount => Rows.Count == 0 ? 0 : Rows[0].Length;
    public int RowCount => Rows.Count;

    /// <summary>制表符分隔，一行一条。格内的制表符与换行改为空格。</summary>
    public string Tsv => string.Join("\n", Rows.Select(r => string.Join("\t", r.Select(Flatten))));

    /// <summary>RFC 4180 CSV。含逗号、引号或换行的格加引号。</summary>
    public string Csv => string.Join("\n", Rows.Select(r => string.Join(",", r.Select(CsvField))));

    /// <summary>GFM 表格。GFM 必须有表头，所以首行总是表头；数字列右对齐。</summary>
    public string Markdown
    {
        get
        {
            if (Rows.Count == 0) return "";
            var lines = new List<string> { MarkdownRow(Rows[0]) };
            lines.Add("| " + string.Join(" | ", Enumerable.Range(0, ColumnCount).Select(c => NumericColumns.Contains(c) ? "---:" : "---")) + " |");
            lines.AddRange(Rows.Skip(1).Select(MarkdownRow));
            return string.Join("\n", lines);
        }
    }

    /// <summary>不带 CF_HTML 头的 table 片段。</summary>
    public string Html
    {
        get
        {
            var sb = new StringBuilder("<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\">");
            for (var i = 0; i < Rows.Count; i++)
            {
                var header = HasHeader && i == 0;
                var tag = header ? "th" : "td";
                sb.Append("<tr>");
                for (var c = 0; c < Rows[i].Length; c++)
                {
                    var align = !header && NumericColumns.Contains(c) ? " align=\"right\"" : "";
                    sb.Append($"<{tag}{align}>{HtmlEscape(Flatten(Rows[i][c]))}</{tag}>");
                }
                sb.Append("</tr>");
            }
            return sb.Append("</table>").ToString();
        }
    }

    private static string MarkdownRow(string[] row) => "| " + string.Join(" | ", row.Select(c => Flatten(c).Replace("|", "\\|"))) + " |";

    private static string Flatten(string text) => text.Replace("\t", " ").Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ");

    private static string CsvField(string text) =>
        text.IndexOfAny([',', '"', '\n', '\r']) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";

    private static string HtmlEscape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}

/// <summary>判断一格是不是数字，检测与修复共用。</summary>
public static class OcrNumericText
{
    private const string AllowedSymbols = ",.%+-−–()¥$€£￥‰: ";
    private const string UnitSuffixes = "kKmMbB万亿元";

    public static bool IsNumeric(string text)
    {
        var body = text.Trim();
        for (var stripped = 0; stripped < 2 && body.Length > 1 && UnitSuffixes.Contains(body[^1]); stripped++) body = body[..^1];
        var digits = 0;
        foreach (var ch in body)
        {
            if (IsDigit(ch)) digits++;
            else if (!AllowedSymbols.Contains(ch)) return false;
        }
        return digits > 0;
    }

    /// <summary>「这里没有值」的占位符，不算作非数字。</summary>
    public static bool IsPlaceholder(string text) => text.Trim() is "-" or "—" or "–" or "N/A" or "n/a" or "NA" or "无" or "/";

    /// <summary>把 O、o、l、I、| 误认成的数字改回来；只在至少有一个真数字且改后是数字时生效。</summary>
    public static string? RepairedDigits(string text)
    {
        if (text.Length > 16 || IsNumeric(text)) return null;
        var hasRealDigit = false;
        var changed = false;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            var mapped = ch switch { 'O' or 'o' => '0', 'l' or 'I' or '|' => '1', _ => ch };
            if (mapped != ch) changed = true;
            else if (IsDigit(ch)) hasRealDigit = true;
            sb.Append(mapped);
        }
        var output = sb.ToString();
        return changed && hasRealDigit && IsNumeric(output) ? output : null;
    }

    public static bool IsDigit(char ch) => ch is >= '0' and <= '9' or >= '０' and <= '９';
}

public static class OcrTableExtractor
{
    private readonly record struct Band(double Lo, double Hi);

    /// <summary>列间空白的最小宽度，按中位字高的倍数。</summary>
    private const double MinGutterInHeights = 0.5;

    /// <summary>典型格长超过它，说明是分栏的段落，不是表格。</summary>
    private const int ProseCellLength = 28;

    /// <returns>至少 2 行 × 2 列的网格；不成表时返回 null。</returns>
    public static OcrTable? Extract(IEnumerable<OcrLine> lines)
    {
        var cells = OcrRowClusterer.Cells(lines, splitsWordGaps: true);
        if (cells.Count < 4) return null;
        var rows = OcrRowClusterer.Rows(cells);
        if (rows.Count < 2) return null;
        var multiRows = rows.Where(r => r.Cells.Count >= 2).ToList();
        if (multiRows.Count < 2 || multiRows.Count * 2 < rows.Count) return null;

        var medianHeight = OcrTextMetrics.Median(cells.Select(c => c.Height));
        var bands = ColumnBands(multiRows, medianHeight * MinGutterInHeights, multiRows.Count >= 4 ? Math.Max(1, multiRows.Count / 5) : 0);
        if (bands is null || bands.Count < 2) return null;

        var (grid, spanningRows) = Assign(rows, bands, medianHeight);
        if (spanningRows * 3 > rows.Count) return null;
        return Finalize(grid);
    }

    // ============================================================
    // MARK: - Columns
    // ============================================================

    /// <summary>找竖向空白：被不超过 tolerance 行覆盖的 x 区间。</summary>
    private static List<Band>? ColumnBands(List<OcrRow> rows, double minGutter, int tolerance)
    {
        var intervals = rows.SelectMany((row, index) => row.Cells.Select(c => (Lo: c.MinX, Hi: c.MaxX, Row: index))).ToList();
        var boundaries = intervals.SelectMany(i => new[] { i.Lo, i.Hi }).Distinct().Order().ToList();
        if (boundaries.Count < 2) return null;
        double first = boundaries[0], last = boundaries[^1];

        var gutters = new List<Band>();
        for (var i = 0; i < boundaries.Count - 1; i++)
        {
            double lo = boundaries[i], hi = boundaries[i + 1];
            if (hi <= lo) continue;
            var probe = (lo + hi) / 2;
            var covering = intervals.Where(v => v.Lo < probe && probe < v.Hi).Select(v => v.Row).Distinct().Count();
            if (covering > tolerance) continue;
            if (gutters.Count > 0 && Math.Abs(gutters[^1].Hi - lo) < 1e-9) gutters[^1] = gutters[^1] with { Hi = hi };
            else gutters.Add(new Band(lo, hi));
        }
        gutters = gutters.Where(g => g.Hi - g.Lo >= minGutter && g.Lo > first && g.Hi < last).ToList();

        var bands = new List<Band>();
        var cursor = first;
        foreach (var g in gutters)
        {
            bands.Add(new Band(cursor, g.Lo));
            cursor = g.Hi;
        }
        bands.Add(new Band(cursor, last));
        return bands;
    }

    /// <summary>每格放进一列。跨过整条空白的格是合并格（标题、合并表头），落在起始列。</summary>
    private static (List<string[]> Grid, int SpanningRows) Assign(List<OcrRow> rows, List<Band> bands, double medianHeight)
    {
        var grid = new List<string[]>();
        var spanning = 0;
        foreach (var row in rows)
        {
            var slots = Enumerable.Repeat("", bands.Count).ToArray();
            var rowSpans = false;
            foreach (var cell in row.Cells)
            {
                var (column, spans) = ColumnIndex(cell, bands, medianHeight * 0.2);
                rowSpans |= spans;
                slots[column] = slots[column].Length == 0 ? cell.Text : slots[column] + " " + cell.Text;
            }
            if (rowSpans) spanning++;
            grid.Add(slots);
        }
        return (grid, spanning);
    }

    private static (int Column, bool Spans) ColumnIndex(OcrCell cell, List<Band> bands, double margin)
    {
        var overlaps = bands.Select(b => Math.Max(0, Math.Min(b.Hi, cell.MaxX) - Math.Max(b.Lo, cell.MinX))).ToList();
        var reached = overlaps.Select((o, i) => (o, i)).Where(x => x.o > margin).Select(x => x.i).ToList();
        if (reached.Count >= 2) return (reached[0], true);
        var best = overlaps.Select((o, i) => (o, i)).MaxBy(x => x.o);
        if (best.o > 0) return (best.i, false);
        var nearest = bands.Select((b, i) => (d: Math.Abs((b.Lo + b.Hi) / 2 - cell.MidX), i)).MinBy(x => x.d);
        return (nearest.i, false);
    }

    // ============================================================
    // MARK: - Validation and polish
    // ============================================================

    private static OcrTable? Finalize(List<string[]> rawGrid)
    {
        var width = rawGrid.Count == 0 ? 0 : rawGrid[0].Length;
        // 去掉全空的列，免得一条误判的空白多出一列
        var kept = Enumerable.Range(0, width).Where(c => rawGrid.Any(r => r[c].Length > 0)).ToList();
        if (kept.Count < 2) return null;
        var grid = rawGrid.Select(r => kept.Select(c => r[c]).ToArray()).ToList();
        if (grid.Count(r => r.Count(c => c.Length > 0) >= 2) < 2) return null;
        if (LooksLikeProse(grid) || LooksLikeNumberedList(grid)) return null;

        var numeric = DetectNumericColumns(grid, allowSingleValue: false);
        grid = grid.Select(r => r.Select((t, c) => numeric.Contains(c) ? OcrNumericText.RepairedDigits(t) ?? t : t).ToArray()).ToList();
        var header = HasHeaderRow(grid);
        // 只按表体判断数字列：表头不能决定一列的对齐
        var bodyNumeric = DetectNumericColumns(header ? grid.Skip(1).ToList() : grid, allowSingleValue: true);
        return new OcrTable(grid, header, bodyNumeric);
    }

    private static bool LooksLikeProse(List<string[]> grid)
    {
        var lengths = grid.SelectMany(r => r).Where(c => c.Length > 0).Select(c => c.Length).Order().ToList();
        if (lengths.Count == 0) return false;
        var median = lengths[lengths.Count / 2];
        if (median > ProseCellLength * 2) return true;
        return grid[0].Length == 2 && median > ProseCellLength && grid.Count >= 4;
    }

    /// <summary>「1 | 文字」两列且编号连续，是编号列表或编辑器行号，不是表格。</summary>
    private static bool LooksLikeNumberedList(List<string[]> grid)
    {
        if (grid[0].Length != 2 || grid.Count < 3) return false;
        var numbers = grid.Select(r => int.TryParse(r[0].Trim('.', ')'), out var n) ? n : (int?)null).OfType<int>().ToList();
        if (numbers.Count < grid.Count - 1) return false;
        return numbers.Zip(numbers.Skip(1)).All(p => p.Second == p.First + 1);
    }

    private static HashSet<int> DetectNumericColumns(List<string[]> grid, bool allowSingleValue)
    {
        var result = new HashSet<int>();
        if (grid.Count == 0) return result;
        for (var c = 0; c < grid[0].Length; c++)
        {
            var raw = grid.Select(r => r[c]).Where(t => t.Length > 0).ToList();
            var placeholders = raw.Count(OcrNumericText.IsPlaceholder);
            var values = raw.Where(t => !OcrNumericText.IsPlaceholder(t)).ToList();
            if (values.Count == 0) continue;
            if (values.Count == 1 && !(allowSingleValue && (grid.Count <= 2 || placeholders > 0))) continue;
            var numeric = values.Count(t => OcrNumericText.IsNumeric(t) || OcrNumericText.RepairedDigits(t) is not null);
            if ((double)numeric / values.Count >= 0.7) result.Add(c);
        }
        return result;
    }

    private static bool HasHeaderRow(List<string[]> grid)
    {
        if (grid.Count < 2) return false;
        var filled = grid[0].Where(t => t.Length > 0).ToList();
        return filled.Count * 2 >= grid[0].Length && !filled.Any(OcrNumericText.IsNumeric);
    }
}
