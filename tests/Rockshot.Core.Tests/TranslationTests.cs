/**
 * [INPUT]: 依赖 Rockshot.Core.Translate.TranslationText
 * [OUTPUT]: 截图翻译纯逻辑单测：自动目标语言、Google 语言码、gtx 与 Chat 响应解析、提示词、分块、地址补全、引擎映射
 * [POS]: 网络请求不在这里测；CI 自检里真机请求一次免费引擎。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Translate;
using Xunit;

namespace Rockshot.Core.Tests;

public class TranslationTests
{
    [Theory]
    [InlineData("", "你好世界，这是一个测试", true, "en")]
    [InlineData("", "Hello world", true, "zh-CN")]
    [InlineData("", "Hello world", false, "en")]
    [InlineData("ja", "Hello", true, "ja")]
    public void ResolvesTarget(string configured, string text, bool chineseUi, string expected) =>
        Assert.Equal(expected, TranslationText.ResolveTarget(configured, text, chineseUi));

    [Theory]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("zh-Hant-TW", "zh-TW")]
    [InlineData("ja", "ja")]
    public void NormalizesGoogleCodes(string input, string expected) => Assert.Equal(expected, TranslationText.GoogleCode(input));

    [Fact]
    public void ParsesResponses()
    {
        Assert.Equal("你好。世界", TranslationText.ParseGtx("""[[["你好。","Hello.",null,null,10],["世界","World",null]],null,"en"]"""));
        Assert.Null(TranslationText.ParseGtx("not json"));
        Assert.Equal("Bonjour", TranslationText.ParseChat("""{"choices":[{"message":{"role":"assistant","content":" Bonjour \n"}}]}"""));
        Assert.Null(TranslationText.ParseChat("""{"error":{"message":"bad key"}}"""));
    }

    [Fact]
    public void BuildsPromptAndRequest()
    {
        var prompt = TranslationText.Prompt("Hi", "zh-CN");
        Assert.StartsWith("Translate the text between <text> tags into Simplified Chinese (zh-CN).", prompt);
        Assert.Contains("\"model\":\"m\"", TranslationText.ChatRequest("m", prompt));
        Assert.Equal("https://a.b/v1/chat/completions", TranslationText.ChatUrl("https://a.b/v1/"));
        Assert.Equal("https://a.b/v1/chat/completions", TranslationText.ChatUrl("https://a.b/v1/chat/completions"));
    }

    [Fact]
    public void ChunksByLinesWithinLimit()
    {
        var chunks = TranslationText.Chunk("aaaa\nbbbb\ncc\n" + new string('x', 25), 10);
        Assert.Equal(["aaaa\nbbbb", "cc", "xxxxxxxxxx", "xxxxxxxxxx", "xxxxx"], chunks);
        Assert.All(chunks, c => Assert.True(c.Length <= 10));
    }

    [Theory]
    [InlineData("builtin", TranslationEngine.FreeGoogle)]
    [InlineData("custom:1234", TranslationEngine.FreeGoogle)]
    [InlineData("free:bilibili", TranslationEngine.FreeBilibili)]
    [InlineData("endpoint", TranslationEngine.Endpoint)]
    public void MapsEngines(string persisted, TranslationEngine expected) => Assert.Equal(expected, TranslationText.ParseEngine(persisted));
}
