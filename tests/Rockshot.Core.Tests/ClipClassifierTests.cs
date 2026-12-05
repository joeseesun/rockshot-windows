/**
 * [INPUT]: 依赖 Rockshot.Core.Clips（ClipClassifier、ClipColorParser、ClipTitleBuilder、ClipboardSnapshot）
 * [OUTPUT]: 分类顺序、链接与代码判定、颜色解析、标题生成的测试
 * [POS]: 守住与 macOS 版一致的分类规则（见 docs/spec/CROSS_PLATFORM.md）。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Clips;

namespace Rockshot.Core.Tests;

public class ClipClassifierTests
{
    private static ClipKind Classify(string text, string? app = null, bool rich = false) =>
        ClipClassifier.Classify(new ClipboardSnapshot { PlainText = text, SourceAppId = app, HasRichText = rich });

    [Theory]
    [InlineData("https://example.com/a?b=1")]
    [InlineData("www.example.com")]
    [InlineData("mailto:a@b.com")]
    [InlineData("obsidian://open?vault=x")]
    public void Links(string text) => Assert.Equal(ClipKind.Link, Classify(text));

    [Theory]
    [InlineData("C:\\Users\\joe")]
    [InlineData("https://")]
    [InlineData("see https://example.com now")]
    public void NotLinks(string text) => Assert.NotEqual(ClipKind.Link, Classify(text));

    [Theory]
    [InlineData("#7B5CFF")]
    [InlineData("#fff")]
    [InlineData("7B5CFF")]
    [InlineData("rgb(10, 20, 30)")]
    [InlineData("hsla(200, 50%, 40%, 0.5)")]
    public void Colors(string text) => Assert.Equal(ClipKind.Color, Classify(text));

    [Theory]
    [InlineData("123456")]
    [InlineData("fff")]
    public void NumbersAreNotColors(string text) => Assert.NotEqual(ClipKind.Color, Classify(text));

    [Fact]
    public void CodeByScore()
    {
        var code = "function add(a, b) {\n  return a + b;\n}";
        Assert.Equal(ClipKind.Code, Classify(code));
    }

    [Fact]
    public void TerminalCommandIsCodeOnlyFromTerminal()
    {
        Assert.Equal(ClipKind.Code, Classify("git push origin main", "windowsterminal.exe"));
        Assert.Equal(ClipKind.Text, Classify("git push origin main"));
    }

    [Fact]
    public void ProseIsText()
    {
        var prose = "This is a long paragraph of normal prose that should never be detected as code by the classifier.";
        Assert.Equal(ClipKind.Text, Classify(prose));
        Assert.Equal(ClipKind.RichText, Classify(prose, rich: true));
    }

    [Fact]
    public void FilesAndImages()
    {
        Assert.Equal(ClipKind.Image, ClipClassifier.Classify(new ClipboardSnapshot { FilePaths = ["C:\\a.png", "C:\\b.JPG"] }));
        Assert.Equal(ClipKind.File, ClipClassifier.Classify(new ClipboardSnapshot { FilePaths = ["C:\\a.png", "C:\\b.pdf"] }));
        Assert.Equal(ClipKind.Image, ClipClassifier.Classify(new ClipboardSnapshot { ImagePng = [1, 2, 3] }));
    }

    [Fact]
    public void ColorHexRoundTrip()
    {
        Assert.Equal("#7B5CFF", ClipColorParser.Parse("#7b5cff")!.Value.ToHex());
        Assert.Equal("#FF0000", ClipColorParser.Parse("hsl(0, 100%, 50%)")!.Value.ToHex());
        Assert.Equal("#0A141E", ClipColorParser.Parse("rgb(10,20,30)")!.Value.ToHex());
    }

    [Fact]
    public void Titles()
    {
        var files = new ClipboardSnapshot { FilePaths = ["C:\\x\\a.pdf", "C:\\x\\b.pdf"] };
        Assert.Equal("a.pdf +1", ClipTitleBuilder.Title(files, ClipKind.File));
        var image = new ClipboardSnapshot { ImagePng = [1], ImageWidth = 10, ImageHeight = 20 };
        Assert.Equal("10 × 20", ClipTitleBuilder.Title(image, ClipKind.Image));
        Assert.Equal(280, ClipTitleBuilder.Title(new ClipboardSnapshot { PlainText = new string('a', 400) }, ClipKind.Text).Length);
    }

    [Fact]
    public void HashIgnoresRichWrapper()
    {
        var a = new ClipboardSnapshot { PlainText = "hi", Representations = [new("HTML Format", [1])] };
        var b = new ClipboardSnapshot { PlainText = "hi", Representations = [new("HTML Format", [2])] };
        Assert.Equal(a.ContentHash(), b.ContentHash());
        Assert.NotEqual(a.ContentHash(), new ClipboardSnapshot { PlainText = "ho" }.ContentHash());
    }
}
