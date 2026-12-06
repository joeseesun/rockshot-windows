/**
 * [INPUT]: 依赖 Ocr/OcrRows（OcrRowClusterer、OcrTextMetrics）
 * [OUTPUT]: OcrCodeKind、OcrCodeBlock、OcrCodeExtractor.Extract、OcrCodeClassifier.Classify
 * [POS]: 代码截图还原器，移植自 macOS 版 OCRCodeExtractor、OCRLineNumber、IndentQuantizer、OCRCodeClassifier。
 *        三步：去掉编辑器行号栏 → 按左边缘还原缩进 → 按行距还原空行。分类器只看文本，不看几何。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.RegularExpressions;

namespace Rockshot.Core.Ocr;

public enum OcrCodeKind { None, Terminal, Json, Yaml, SourceCode }

public sealed record OcrCodeBlock(string Text, OcrCodeKind Kind, bool HadLineNumbers);

public static partial class OcrCodeExtractor
{
    /// <summary>行距超过中位行距的这个倍数，就补一个空行。</summary>
    private const double BlankLineGap = 1.6;

    public static OcrCodeBlock? Extract(IEnumerable<OcrLine> lines)
    {
        var (source, hadNumbers) = StripLineNumbers(lines.Where(l => l.Words.Count > 0).OrderBy(l => l.Box.MidY).ToList());
        var rows = OcrRowClusterer.Rows(OcrRowClusterer.Cells(source, splitsWordGaps: false))
            .Select(r => r.Cells.Count == 1 ? r.Cells[0] : Merge(r))
            .ToList();
        if (rows.Count < 2) return null;

        var indents = QuantizeIndents(rows.Select(r => r.MinX).ToList(), rows);
        var pitch = OcrTextMetrics.Median(rows.Zip(rows.Skip(1)).Select(p => p.Second.MidY - p.First.MidY));

        var output = new List<string>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0 && pitch > 0 && rows[i].MidY - rows[i - 1].MidY > pitch * BlankLineGap) output.Add("");
            output.Add(new string(' ', indents[i]) + rows[i].Text.Trim());
        }
        var text = string.Join("\n", output);
        var kind = OcrCodeClassifier.Classify(text);
        if (kind == OcrCodeKind.Json) text = JsonReindent(text) ?? text;
        return kind == OcrCodeKind.None ? null : new OcrCodeBlock(text, kind, hadNumbers);
    }

    private static OcrCell Merge(OcrRow row) =>
        new(OcrRowClusterer.JoinWords(row.Cells.Select(c => new OcrWord(c.Text, new OcrBox(c.MinX, c.MinY, c.Width, c.Height)))),
            row.Cells.Min(c => c.MinX), row.Cells.Max(c => c.MaxX), row.Cells.Min(c => c.MinY), row.Cells.Max(c => c.MaxY));

    // ============================================================
    // MARK: - Line numbers
    // ============================================================

    [GeneratedRegex(@"^\d{1,5}$")]
    private static partial Regex LineNumber();

    /// <summary>
    /// 七成以上的行首单词是递增数字，就认定是行号栏，删掉这个单词。
    /// 删掉的是单词框，剩余单词的真实左边缘留给缩进还原。
    /// </summary>
    private static (List<OcrLine> Lines, bool HadNumbers) StripLineNumbers(List<OcrLine> lines)
    {
        var numbered = lines.Where(l => LineNumber().IsMatch(l.Words[0].Text)).Select(l => int.Parse(l.Words[0].Text)).ToList();
        if (numbered.Count < Math.Max(2, lines.Count * 0.7)) return (lines, false);
        var increasing = numbered.Zip(numbered.Skip(1)).Count(p => p.Second > p.First);
        if (increasing < (numbered.Count - 1) * 0.8) return (lines, false);
        var stripped = lines
            .Select(l => LineNumber().IsMatch(l.Words[0].Text) ? new OcrLine(l.Words.Skip(1).ToList()) : l)
            .Where(l => l.Words.Count > 0)
            .ToList();
        return (stripped, true);
    }

    // ============================================================
    // MARK: - Indentation
    // ============================================================

    /// <summary>左边缘减最小左边缘，除以字符宽度，再吸附到最常见的缩进单位（2 或 4 空格）。</summary>
    private static List<int> QuantizeIndents(List<double> lefts, List<OcrCell> rows)
    {
        var charWidth = OcrTextMetrics.Median(rows.Where(r => r.Text.Length > 0).Select(r => r.Width / Math.Max(1, OcrTextMetrics.DisplayWidth(r.Text))));
        if (charWidth <= 0) return lefts.Select(_ => 0).ToList();
        var min = lefts.Min();
        var raw = lefts.Select(l => (int)Math.Round((l - min) / charWidth)).ToList();
        var steps = raw.Where(v => v > 0).ToList();
        var unit = steps.Count == 0 ? 4 : steps.Count(v => v % 4 is 0 or 1 or 3) >= steps.Count(v => v % 2 == 0) * 0.8 && steps.Min() >= 3 ? 4 : 2;
        return raw.Select(v => (int)Math.Round((double)v / unit) * unit).ToList();
    }

    private static string? JsonReindent(string text)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            return System.Text.Json.JsonSerializer.Serialize(doc.RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

public static partial class OcrCodeClassifier
{
    [GeneratedRegex(@"^\s*(\$|>|#|PS [A-Z]:\\.*>|[\w.-]+@[\w.-]+[:~].*[$#])\s")]
    private static partial Regex PromptLine();

    [GeneratedRegex(@"^\s*-?\s*[\w""'.-]+\s*:(\s|$)")]
    private static partial Regex YamlLine();

    [GeneratedRegex(@"[;{}]\s*$|^\s*(def|class|func|function|fn|let|var|const|import|from|return|if|else|for|while|public|private|static|using|namespace|#include|package|struct|enum|interface|async|await)\b|=>|->|::|\(\)")]
    private static partial Regex SourceSignal();

    public static OcrCodeKind Classify(string text)
    {
        var lines = text.Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) return OcrCodeKind.None;
        var trimmed = text.Trim();
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Contains('"')))
            return OcrCodeKind.Json;
        if (lines.Count(l => PromptLine().IsMatch(l)) >= Math.Max(1, lines.Count * 0.3)) return OcrCodeKind.Terminal;
        var source = lines.Count(l => SourceSignal().IsMatch(l));
        var yaml = lines.Count(l => YamlLine().IsMatch(l));
        if (yaml >= lines.Count * 0.6 && source < lines.Count * 0.3 && lines.Count >= 2) return OcrCodeKind.Yaml;
        if (source >= Math.Max(2, lines.Count * 0.3)) return OcrCodeKind.SourceCode;
        return OcrCodeKind.None;
    }

    /// <summary>有花括号、缩进或冒号结尾的块结构。表格里不会出现。</summary>
    public static bool HasBlockStructure(string text) =>
        text.Contains('{') || text.Split('\n').Any(l => l.StartsWith("  ") || l.TrimEnd().EndsWith(':'));
}
