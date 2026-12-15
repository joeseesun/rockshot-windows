/**
 * [INPUT]: 依赖 Rockshot.Core.Annotate.BackdropStudioMath 与美化 2.0 值模型
 * [OUTPUT]: 美化引擎 2.0 纯数学单测（布局计算、8 种比例展开、同心内圆角、壁纸对齐、纯色边采样与环境染色阴影）
 * [POS]: 验证跨端共享公式与边界钳位，防止渲染与点击映射回归。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Annotate;
using Rockshot.Core.Capture;

namespace Rockshot.Core.Tests;

public class BackdropStudioMathTests
{
    [Fact]
    public void ComputeLayoutDisabledReturnsRawImageBounds()
    {
        var layout = BackdropStudioMath.ComputeLayout(
            imageWidth: 800,
            imageHeight: 500,
            enabled: false,
            padding: 64,
            cornerRadius: 16,
            inset: 20,
            hasWindowChrome: true,
            aspectRatio: BackdropAspectRatio.Square1x1);

        Assert.Equal(800, layout.CanvasWidth);
        Assert.Equal(500, layout.CanvasHeight);
        Assert.Equal(new BackdropRect(0, 0, 800, 500), layout.CardRect);
        Assert.Equal(new BackdropRect(0, 0, 800, 500), layout.ImageRect);
        Assert.Equal(0, layout.OuterCornerRadius);
        Assert.Equal(0, layout.InnerCornerRadius);
    }

    [Theory]
    [InlineData(BackdropAspectRatio.Square1x1, 1.0)]
    [InlineData(BackdropAspectRatio.Classic4x3, 4.0 / 3.0)]
    [InlineData(BackdropAspectRatio.Portrait3x4, 3.0 / 4.0)]
    [InlineData(BackdropAspectRatio.Wide16x9, 16.0 / 9.0)]
    [InlineData(BackdropAspectRatio.Story9x16, 9.0 / 16.0)]
    [InlineData(BackdropAspectRatio.Social191x1, 1.91)]
    [InlineData(BackdropAspectRatio.WeChat235x1, 2.35)]
    public void ComputeLayoutMatchesTargetAspectRatioAndCentersCard(BackdropAspectRatio ratio, double target)
    {
        var layout = BackdropStudioMath.ComputeLayout(
            imageWidth: 640,
            imageHeight: 400,
            enabled: true,
            padding: 48,
            cornerRadius: 18,
            inset: 16,
            hasWindowChrome: true,
            aspectRatio: ratio,
            hasSolidEdges: false);

        var actual = layout.CanvasWidth / layout.CanvasHeight;
        Assert.True(Math.Abs(actual - target) < 0.02, $"Ratio mismatch for {ratio}: expected ~{target}, got {actual}");
        Assert.Equal(32, layout.HeaderHeight);
        Assert.Equal(layout.CardRect.X + 16, layout.ImageRect.X);
        Assert.Equal(layout.CardRect.Y + 32 + 16, layout.ImageRect.Y);
        Assert.True(layout.InnerCornerRadius > 0 && layout.InnerCornerRadius <= layout.OuterCornerRadius);
    }

    [Fact]
    public void InnerCornerRadiusZeroesWhenInsetHasSolidEdges()
    {
        Assert.Equal(0, BackdropStudioMath.InnerCornerRadius(24, 16, hasSolidEdges: true, 400, 300));
        var concentric = BackdropStudioMath.InnerCornerRadius(24, 16, hasSolidEdges: false, 400, 300);
        Assert.Equal(24 - 16 * 0.35, concentric, precision: 3);
    }

    [Fact]
    public void ComputeWallpaperRectCoversOnFillAndContainsOnFit()
    {
        var fill = BackdropStudioMath.ComputeWallpaperRect(1000, 1000, 1600, 800, WallpaperFitMode.Fill);
        Assert.Equal(1000, fill.Height);
        Assert.Equal(2000, fill.Width);
        Assert.Equal(-500, fill.X);

        var fit = BackdropStudioMath.ComputeWallpaperRect(1000, 1000, 1600, 800, WallpaperFitMode.Fit);
        Assert.Equal(1000, fit.Width);
        Assert.Equal(500, fit.Height);
        Assert.Equal(250, fit.Y);
    }

    [Fact]
    public void HexParsingEdgeDetectionAndAmbientShadow()
    {
        Assert.True(BackdropStudioMath.TryParseHexColor("#38bdf8", out var r, out var g, out var b));
        Assert.Equal((0x38, 0xBD, 0xF8), (r, g, b));
        Assert.True(BackdropStudioMath.TryParseHexColor("fff", out r, out g, out b));
        Assert.Equal((255, 255, 255), (r, g, b));
        Assert.False(BackdropStudioMath.TryParseHexColor("nope", out _, out _, out _));

        var shadow = BackdropStudioMath.AmbientShadowRgb(200, 120, 240);
        Assert.InRange(shadow.R, 4, 48);
        Assert.InRange(shadow.G, 4, 48);
        Assert.InRange(shadow.B, 8, 56);

        var solid = new byte[20 * 20 * 4];
        for (var i = 0; i < solid.Length; i += 4)
        {
            solid[i] = 240; solid[i + 1] = 240; solid[i + 2] = 240; solid[i + 3] = 255;
        }
        Assert.True(BackdropStudioMath.HasSolidOuterEdges(solid, 20, 20));
        Assert.Equal((240, 240, 240), BackdropStudioMath.SampleEdgeColor(solid, 20, 20));
    }

    [Fact]
    public void PreferredEditorWindowSizeScalesCompactlyAndRememberedHexSkipsWhiteDefault()
    {
        var compact = BackdropStudioMath.PreferredEditorWindowSize(640, 400, 1920, 1080);
        Assert.Equal(736, compact.Width);
        Assert.Equal(548, compact.Height);

        var huge = BackdropStudioMath.PreferredEditorWindowSize(3840, 2160, 1920, 1080);
        Assert.Equal(1920 * 0.88, huge.Width, precision: 2);
        Assert.Equal(1080 * 0.88, huge.Height, precision: 2);

        Assert.Equal("#1E293B", BackdropStudioMath.NormalizeRememberedBackdropHex("invalid"));
        Assert.Equal("#38BDF8", BackdropStudioMath.NormalizeRememberedBackdropHex("#38bdf8"));
    }

    [Fact]
    public void SelectionResizeZonesCoverCornersEdgesInteriorAndClamping()
    {
        Assert.Equal(SelectionResizeZone.TopLeft, SelectionOverlayMath.HitTestResizeZone(100, 100, 200, 150, 100, 100));
        Assert.Equal(SelectionResizeZone.BottomRight, SelectionOverlayMath.HitTestResizeZone(100, 100, 200, 150, 300, 250));
        Assert.Equal(SelectionResizeZone.Top, SelectionOverlayMath.HitTestResizeZone(100, 100, 200, 150, 200, 102));
        Assert.Equal(SelectionResizeZone.Right, SelectionOverlayMath.HitTestResizeZone(100, 100, 200, 150, 298, 175));
        Assert.Equal(SelectionResizeZone.InteriorMove, SelectionOverlayMath.HitTestResizeZone(100, 100, 200, 150, 200, 175));
        Assert.Equal(SelectionResizeZone.None, SelectionOverlayMath.HitTestResizeZone(100, 100, 200, 150, 20, 20));

        var resized = SelectionOverlayMath.ApplyResizeZone(
            SelectionResizeZone.TopLeft, 100, 100, 200, 150, -150, -150, 0, 0, 800, 600);
        Assert.Equal((0, 0, 300, 250), resized);
    }
}
