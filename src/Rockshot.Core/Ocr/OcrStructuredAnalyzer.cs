/**
 * [INPUT]: 依赖 Ocr/OcrTable（OcrTableExtractor）、Ocr/OcrCode（OcrCodeExtractor、OcrCodeClassifier）、Text/OcrText
 * [OUTPUT]: OcrStructuredKind、OcrStructured（种类、表格、代码、纯文本）、OcrStructuredAnalyzer.Analyze
 * [POS]: 识别文字的唯一裁决点。App 层只问它「这是表格、代码还是文字」，不自己判断。
 *        规则与 macOS 版 OCRStructuredAnalyzer 一致：代码优先于表格；但 YAML，以及无块结构且有 ≥3 列的源码，让给表格。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Ocr;

public enum OcrStructuredKind { Text, Table, Code }

public sealed record OcrStructured(OcrStructuredKind Kind, string PlainText, OcrTable? Table, OcrCodeBlock? Code)
{
    /// <summary>默认写入剪贴板的纯文本：表格为 TSV，代码为还原后的代码。</summary>
    public string PreferredText => Kind switch
    {
        OcrStructuredKind.Table when Table is not null => Table.Tsv,
        OcrStructuredKind.Code when Code is not null => Code.Text,
        _ => PlainText,
    };
}

public static class OcrStructuredAnalyzer
{
    public static OcrStructured Analyze(IReadOnlyList<OcrLine> lines)
    {
        var plain = Text.OcrText.JoinLines(lines.Select(l => l.Text));
        if (lines.Count < 2) return new OcrStructured(OcrStructuredKind.Text, plain, null, null);

        var table = OcrTableExtractor.Extract(lines);
        var code = OcrCodeExtractor.Extract(lines);

        if (code is not null && !(table is not null && TableWins(code, table)))
            return new OcrStructured(OcrStructuredKind.Code, plain, null, code);
        if (table is not null)
            return new OcrStructured(OcrStructuredKind.Table, plain, table, null);
        return new OcrStructured(OcrStructuredKind.Text, plain, null, null);
    }

    private static bool TableWins(OcrCodeBlock code, OcrTable table) =>
        code.Kind == OcrCodeKind.Yaml
        || (code.Kind == OcrCodeKind.SourceCode && table.ColumnCount >= 3 && !OcrCodeClassifier.HasBlockStructure(code.Text));
}
