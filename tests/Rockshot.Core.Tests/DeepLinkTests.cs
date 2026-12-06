/**
 * [INPUT]: 依赖 Rockshot.Core.Input.DeepLink、Rockshot.Core.Config.ShortcutAction
 * [OUTPUT]: DeepLinkTests
 * [POS]: 路由表与 macOS 版 RockshotDeepLinkHandlerTests 对齐：规范路由、别名、设置页、?file= 参数、命令行动词。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;
using Rockshot.Core.Input;
using Xunit;

namespace Rockshot.Core.Tests;

public class DeepLinkTests
{
    [Theory]
    [InlineData("rockshot://capture/fullscreen", ShortcutAction.Fullscreen)]
    [InlineData("rockshot://capture/area", ShortcutAction.Area)]
    [InlineData("rockshot://capture/repeat-area", ShortcutAction.RepeatArea)]
    [InlineData("rockshot://repeat-area", ShortcutAction.RepeatArea)]
    [InlineData("rockshot://capture/delayed?mode=area", ShortcutAction.DelayedCapture)]
    [InlineData("rockshot://capture/application", ShortcutAction.ActiveWindow)]
    [InlineData("rockshot://capture/scrolling", ShortcutAction.ScrollingCapture)]
    [InlineData("rockshot://capture/ocr", ShortcutAction.Ocr)]
    [InlineData("rockshot://capture/translate", ShortcutAction.Translate)]
    [InlineData("rockshot://record/screen", ShortcutAction.Record)]
    [InlineData("rockshot://open/annotate", ShortcutAction.Annotate)]
    [InlineData("rockshot://open/history", ShortcutAction.Clipboard)]
    [InlineData("rockshot://tools/pick-color", ShortcutAction.PickColor)]
    [InlineData("rockshot://color-picker", ShortcutAction.PickColor)]
    [InlineData("ROCKSHOT://Capture/Area", ShortcutAction.Area)]
    public void ParsesRunRoutes(string url, ShortcutAction expected)
    {
        var link = DeepLink.Parse(url);
        Assert.NotNull(link);
        Assert.Equal(DeepLinkKind.Run, link.Kind);
        Assert.Equal(expected, link.Action);
    }

    [Theory]
    [InlineData("rockshot://capture/smart-element")]
    [InlineData("rockshot://open/cloud-uploads")]
    [InlineData("https://capture/area")]
    [InlineData("rockshot://")]
    [InlineData("not a url")]
    public void RejectsUnsupported(string url) => Assert.Null(DeepLink.Parse(url));

    [Theory]
    [InlineData("rockshot://settings", null)]
    [InlineData("rockshot://settings/capture", "capture")]
    [InlineData("rockshot://preferences?tab=shortcuts", "shortcuts")]
    [InlineData("rockshot://settings/translate", "capture")]
    [InlineData("rockshot://settings/cli", "advanced")]
    public void ParsesSettingsPages(string url, string? page)
    {
        var link = DeepLink.Parse(url);
        Assert.Equal(DeepLinkKind.Settings, link!.Kind);
        Assert.Equal(page, link.Page);
    }

    [Fact]
    public void CollectsFileParameters()
    {
        var link = DeepLink.Parse("rockshot://open/combine?file=%2Ftmp%2Ffirst%20image.png&file=file%3A%2F%2F%2Ftmp%2Fsecond.jpg&ignored=x");
        Assert.Equal(DeepLinkKind.Tool, link!.Kind);
        Assert.Equal("combine", link.Tool);
        Assert.Equal(["/tmp/first image.png", "/tmp/second.jpg"], link.Files);
        Assert.Equal("slicer", DeepLink.Parse("rockshot://slice")!.Tool);
        Assert.Equal("measure", DeepLink.Parse("rockshot://tools/ruler")!.Tool);
    }

    [Fact]
    public void MapsCommandLineVerbs()
    {
        Assert.Equal(ShortcutAction.Area, DeepLink.FromArgs(["capture", "area"])!.Action);
        Assert.Equal(ShortcutAction.Record, DeepLink.FromArgs(["record"])!.Action);
        Assert.Equal("capture", DeepLink.FromArgs(["settings", "capture"])!.Page);
        Assert.Equal(ShortcutAction.Ocr, DeepLink.FromArgs(["rockshot://capture/ocr"])!.Action);
        var combine = DeepLink.FromArgs(["open", "combine", "--file", @"C:\a b.png", "-f", "b.png"])!;
        Assert.Equal(["C:\\a b.png", "b.png"], combine.Files);
        Assert.Null(DeepLink.FromArgs(["--background"]));
        Assert.Null(DeepLink.FromArgs(["capture", "nonsense"]));
        Assert.Null(DeepLink.FromArgs([]));
    }
}
