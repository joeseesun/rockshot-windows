/**
 * [INPUT]: 依赖 Rockshot.Core.Text.OcrText、Rockshot.Core.Clips 与 Config 的枚举；读取 src/Rockshot.App 源码与 Infrastructure/Strings.cs
 * [OUTPUT]: OcrText 规范化测试；界面文案 key 覆盖测试
 * [POS]: 文案覆盖测试不引用 WPF 程序集，而是静态扫描源码，所以在 macOS 上也能跑。
 *        代码里出现的每个 "区域.名称" 字面量与动态拼出的 key，都必须在 Strings 表里。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.RegularExpressions;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Text;

namespace Rockshot.Core.Tests;

public class OcrTextTests
{
    [Theory]
    [InlineData("你 好 世 界", "你好世界")]
    [InlineData("Hello world", "Hello world")]
    [InlineData("Rockshot 是 一 个 工具", "Rockshot 是一个工具")]
    [InlineData("  前 后  ", "前后")]
    public void CollapsesSpacesOnlyBetweenCjk(string input, string expected) =>
        Assert.Equal(expected, OcrText.CollapseCjkSpaces(input));

    [Fact]
    public void JoinsLinesAndDropsEmpty() =>
        Assert.Equal("第一\nline two", OcrText.JoinLines(["第 一", "", "line two"]));
}

public partial class LocalizationCoverageTests
{
    private static string AppDir([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Rockshot.App"));

    [GeneratedRegex("""\("([a-z]+\.[A-Za-z0-9_.]+)",\s*"[^"]*",\s*"[^"]*"\)""")]
    private static partial Regex TableRow();

    [GeneratedRegex("""(?:L10n\.T\(|Add\(|Item\(|GlyphButton\([^,]+,\s*)"((?:tray|overlay|countdown|qa|pin|annotate|panel|settings|shortcut|notify|update|welcome)\.[A-Za-z0-9_.]+)"|"((?:overlay|annotate\.tool)\.[A-Za-z0-9_.]+)"|l:Loc ([A-Za-z0-9_.]+)""")]
    private static partial Regex UsedKey();

    private static HashSet<string> DefinedKeys() =>
        TableRow().Matches(File.ReadAllText(Path.Combine(AppDir(), "Infrastructure", "Strings.cs")))
            .Select(m => m.Groups[1].Value).ToHashSet();

    [Fact]
    public void EveryLiteralKeyIsDefined()
    {
        var defined = DefinedKeys();
        var used = Directory.EnumerateFiles(AppDir(), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.Contains("/obj/") && !f.Contains("\\obj\\") && !f.EndsWith("Strings.cs") && !f.EndsWith("L10n.cs"))
            .SelectMany(f => UsedKey().Matches(File.ReadAllText(f)))
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value)
            .ToHashSet();
        Assert.True(used.Count > 100, $"scanner found only {used.Count} keys");
        Assert.Empty(used.Except(defined).Order());
    }

    [Fact]
    public void EveryDynamicKeyIsDefined()
    {
        var defined = DefinedKeys();
        var dynamic = Enum.GetValues<FeedCategory>().Select(c => $"panel.category.{c.ToString().ToLowerInvariant()}")
            .Concat(Enum.GetValues<FeedGroup>().Select(g => $"panel.group.{g.ToString().ToLowerInvariant()}"))
            .Concat(Enum.GetValues<ShortcutAction>().Select(a => $"shortcut.{a.Key()}"))
            .Concat(new[] { "general", "capture", "quickAccess", "clipboard", "shortcuts", "advanced", "about" }.Select(p => $"settings.page.{p}"));
        Assert.Empty(dynamic.Except(defined).Order());
    }
}
