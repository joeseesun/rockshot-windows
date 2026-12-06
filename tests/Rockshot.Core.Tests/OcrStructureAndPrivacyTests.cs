/**
 * [INPUT]: 依赖 Rockshot.Core.Ocr（表格、代码、结构判定）与 Rockshot.Core.Privacy（敏感信息、打码区域）
 * [OUTPUT]: 表格还原、代码还原、结构判定、敏感信息检测、打码区域映射的单测
 * [POS]: 用合成的单词框模拟 Windows OCR 输出，固定 mac 版的行为；每格字宽 10px、行高 20px。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Ocr;
using Rockshot.Core.Privacy;
using Xunit;

namespace Rockshot.Core.Tests;

public class OcrStructureAndPrivacyTests
{
    private const double CharWidth = 10, LineHeight = 20, Pitch = 30;

    /// <summary>一行里的若干片段，每段从指定列开始；片段内按空格切成单词。</summary>
    private static OcrLine Line(int row, params (int Column, string Text)[] segments)
    {
        var words = new List<OcrWord>();
        foreach (var (column, text) in segments)
        {
            var x = column * CharWidth;
            foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                words.Add(new OcrWord(token, new OcrBox(x, row * Pitch, token.Length * CharWidth, LineHeight)));
                x += (token.Length + 1) * CharWidth;
            }
        }
        return new OcrLine(words);
    }

    // ============================================================
    // MARK: - Tables
    // ============================================================

    private static List<OcrLine> PriceTable() =>
    [
        Line(0, (0, "Product"), (20, "Qty"), (30, "Price")),
        Line(1, (0, "Apple pie"), (20, "3"), (30, "12.50")),
        Line(2, (0, "Banana"), (20, "10"), (30, "4.00")),
        Line(3, (0, "Cherry tart"), (20, "2"), (30, "-")),
    ];

    [Fact]
    public void ExtractsGridWithHeaderAndNumericColumns()
    {
        var table = OcrTableExtractor.Extract(PriceTable());
        Assert.NotNull(table);
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(4, table.RowCount);
        Assert.True(table.HasHeader);
        Assert.Equal(["Apple pie", "3", "12.50"], table.Rows[1]);
        Assert.Contains(1, table.NumericColumns);
        Assert.Contains(2, table.NumericColumns);
        Assert.DoesNotContain(0, table.NumericColumns);
    }

    [Fact]
    public void RendersAllFormats()
    {
        var table = OcrTableExtractor.Extract(PriceTable())!;
        Assert.StartsWith("Product\tQty\tPrice\nApple pie\t3\t12.50", table.Tsv);
        Assert.Contains("| --- | ---: | ---: |", table.Markdown);
        Assert.Contains("<th>Product</th>", table.Html);
        Assert.Contains("<td align=\"right\">12.50</td>", table.Html);
        var csv = new OcrTable([["a,b", "say \"hi\""], ["1", "2"]], false, new HashSet<int>()).Csv;
        Assert.Equal("\"a,b\",\"say \"\"hi\"\"\"\n1,2", csv);
    }

    [Fact]
    public void RepairsMisreadDigitsInNumericColumns()
    {
        var lines = new List<OcrLine>
        {
            Line(0, (0, "Name"), (20, "Score")),
            Line(1, (0, "Ann"), (20, "1O5")),
            Line(2, (0, "Bob"), (20, "98")),
            Line(3, (0, "Cyd"), (20, "77")),
        };
        var table = OcrTableExtractor.Extract(lines)!;
        Assert.Equal("105", table.Rows[1][1]);
    }

    [Fact]
    public void PlainParagraphIsNotATable()
    {
        var lines = new List<OcrLine>
        {
            Line(0, (0, "The quick brown fox jumps over the lazy dog")),
            Line(1, (0, "and keeps running across the open field")),
            Line(2, (0, "until the sun goes down behind the hills")),
        };
        Assert.Null(OcrTableExtractor.Extract(lines));
        Assert.Equal(OcrStructuredKind.Text, OcrStructuredAnalyzer.Analyze(lines).Kind);
    }

    [Fact]
    public void NumberedListIsNotATable()
    {
        var lines = new List<OcrLine>
        {
            Line(0, (0, "1."), (6, "Open settings")),
            Line(1, (0, "2."), (6, "Pick a hotkey")),
            Line(2, (0, "3."), (6, "Press save")),
        };
        Assert.Null(OcrTableExtractor.Extract(lines));
    }

    [Fact]
    public void CjkCellsJoinWithoutSpaces()
    {
        var lines = new List<OcrLine>
        {
            Line(0, (0, "姓 名"), (20, "城 市")),
            Line(1, (0, "张 三"), (20, "北 京")),
            Line(2, (0, "李 四"), (20, "上 海")),
        };
        var table = OcrTableExtractor.Extract(lines)!;
        Assert.Equal(["张三", "北京"], table.Rows[1]);
    }

    // ============================================================
    // MARK: - Code
    // ============================================================

    [Fact]
    public void RecoversIndentationAndStripsLineNumbers()
    {
        var lines = new List<OcrLine>
        {
            Line(0, (0, "1"), (4, "def greet(name):")),
            Line(1, (0, "2"), (8, "if name:")),
            Line(2, (0, "3"), (12, "return f\"hi {name}\"")),
            Line(3, (0, "4"), (8, "return None")),
        };
        var code = OcrCodeExtractor.Extract(lines);
        Assert.NotNull(code);
        Assert.True(code.HadLineNumbers);
        Assert.Equal(OcrCodeKind.SourceCode, code.Kind);
        Assert.Equal("def greet(name):\n    if name:\n        return f\"hi {name}\"\n    return None", code.Text);
        Assert.Equal(OcrStructuredKind.Code, OcrStructuredAnalyzer.Analyze(lines).Kind);
    }

    [Fact]
    public void RecoversBlankLinesFromVerticalGaps()
    {
        var lines = new List<OcrLine>
        {
            Line(0, (0, "import os")),
            Line(1, (0, "import sys")),
            Line(3, (0, "def main():")),
            Line(4, (4, "return 0")),
        };
        var code = OcrCodeExtractor.Extract(lines)!;
        Assert.Equal("import os\nimport sys\n\ndef main():\n    return 0", code.Text);
    }

    [Theory]
    [InlineData("$ npm install\n$ npm test", OcrCodeKind.Terminal)]
    [InlineData("{\n\"a\": 1\n}", OcrCodeKind.Json)]
    [InlineData("name: rockshot\nversion: 2\nlicense: MIT", OcrCodeKind.Yaml)]
    [InlineData("Hello there\nhow are you", OcrCodeKind.None)]
    public void ClassifiesCode(string text, OcrCodeKind expected) => Assert.Equal(expected, OcrCodeClassifier.Classify(text));

    // ============================================================
    // MARK: - Sensitive data
    // ============================================================

    [Theory]
    [InlineData("mail me at joe.doe@example.com now", SensitiveKind.Email, "joe.doe@example.com")]
    [InlineData("card 4111 1111 1111 1111 exp", SensitiveKind.CardNumber, "4111 1111 1111 1111")]
    [InlineData("手机 138 1234 5678 联系", SensitiveKind.Phone, "138 1234 5678")]
    [InlineData("身份证 11010519491231002X", SensitiveKind.NationalId, "11010519491231002X")]
    [InlineData("ssn 123-45-6789", SensitiveKind.Ssn, "123-45-6789")]
    [InlineData("host 192.168.1.20 up", SensitiveKind.IpAddress, "192.168.1.20")]
    [InlineData("password=hunter2025 ok", SensitiveKind.Credential, "hunter2025")]
    [InlineData("key AKIAIOSFODNN7EXAMPLE used", SensitiveKind.AccessToken, "AKIAIOSFODNN7EXAMPLE")]
    [InlineData("Authorization: Bearer abcdefghijklmnop123456", SensitiveKind.AccessToken, "abcdefghijklmnop123456")]
    public void DetectsSensitiveText(string text, SensitiveKind kind, string expected)
    {
        var match = Assert.Single(SensitiveDataDetector.Detect(text), m => m.Kind == kind);
        Assert.Equal(expected, text.Substring(match.Start, match.Length));
    }

    [Fact]
    public void IgnoresInvalidChecksumsAndUrlIps()
    {
        Assert.Empty(SensitiveDataDetector.Detect("order 4111 1111 1111 1112"));
        Assert.Empty(SensitiveDataDetector.Detect("id 110105194912310021"));
        Assert.Empty(SensitiveDataDetector.Detect("see http://10.0.0.1/admin"));
        Assert.Single(SensitiveDataDetector.Detect("see http://10.0.0.1/admin", includeLinks: true));
    }

    [Fact]
    public void MapsMatchesToPaddedPixelBoxes()
    {
        var line = Line(2, (0, "email"), (6, "a@b.co"), (13, "thanks"));
        var region = Assert.Single(SensitiveRegions.FromText([line], 1000, 1000));
        Assert.Equal(60 - 20 * 0.18, region.Box.X, 3);
        Assert.Equal(60 + 60 + 20 * 0.18, region.Box.Right, 3);
        Assert.Equal("Email", region.Reason);
    }

    [Fact]
    public void PartialWordMatchSlicesTheWordBox()
    {
        var line = Line(0, (0, "token=AKIAIOSFODNN7EXAMPLE"));
        var region = Assert.Single(SensitiveRegions.FromText([line], 1000, 1000));
        Assert.Equal(60 - 20 * 0.18, region.Box.X, 3);
    }

    [Fact]
    public void FacePaddingClampsAndMerges()
    {
        var regions = SensitiveRegions.FromFaces([new OcrBox(10, 10, 100, 100), new OcrBox(90, 10, 100, 100)], 500, 500);
        var face = Assert.Single(regions);
        Assert.Equal(0, face.Box.X);
        Assert.Equal(0, face.Box.Y);
        Assert.Equal(10 + 100 * 1.15, face.Box.Bottom, 3);
    }
}

public class CfHtmlTests
{
    [Fact]
    public void OffsetsPointAtFragmentInUtf8Bytes()
    {
        var wrapped = Rockshot.Core.Clips.CfHtml.Wrap("<table><tr><td>价格</td></tr></table>");
        var bytes = System.Text.Encoding.UTF8.GetBytes(wrapped);
        int Field(string name) => int.Parse(System.Text.RegularExpressions.Regex.Match(wrapped, name + @":(\d+)").Groups[1].Value);
        var fragment = System.Text.Encoding.UTF8.GetString(bytes, Field("StartFragment"), Field("EndFragment") - Field("StartFragment"));
        Assert.Equal("<table><tr><td>价格</td></tr></table>", fragment);
        Assert.Equal(bytes.Length, Field("EndHTML"));
        Assert.StartsWith("<html>", System.Text.Encoding.UTF8.GetString(bytes, Field("StartHTML"), 6));
    }
}
