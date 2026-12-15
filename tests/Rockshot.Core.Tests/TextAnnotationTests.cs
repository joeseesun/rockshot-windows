/**
 * [INPUT]: 依赖 Rockshot.Core.Annotate（TextAnnotationRules、ContrastHalo、InPlaceTextPatch）与 Rockshot.Core.Ocr（OcrBox、OcrWord、OcrLine）
 * [OUTPUT]: 文字标注按键/字号/边距/圆角/字体规则、高对比反差描边、Coons 背景补丁合成、前景色与粗细估算、OCR 区域选中的 xunit 单测
 * [POS]: 验证 Windows 版文字标注与「原位改字」纯核心算法在 macOS 上可独立回归。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Annotate;
using Rockshot.Core.Ocr;

namespace Rockshot.Core.Tests;

public class TextAnnotationTests
{
    [Theory]
    [InlineData(true, false, false, false, TextEditKeyAction.InsertNewline)]
    [InlineData(true, false, false, true, TextEditKeyAction.None)]
    [InlineData(true, false, true, false, TextEditKeyAction.Commit)]
    [InlineData(false, true, false, false, TextEditKeyAction.Cancel)]
    [InlineData(false, true, true, false, TextEditKeyAction.Cancel)]
    [InlineData(false, false, false, false, TextEditKeyAction.None)]
    public void ResolveEditKeyFollowsMultilineContract(bool isEnter, bool isEscape, bool ctrl, bool alt, TextEditKeyAction expected) =>
        Assert.Equal(expected, TextAnnotationRules.ResolveEditKey(isEnter, isEscape, ctrl, alt));

    [Fact]
    public void ShiftEnterInsertsNewlineBecauseModifierIsNotCtrlOrAlt()
    {
        // Shift 不传给 ResolveEditKey（既非 Ctrl 也非 Alt），因此与普通 Enter 一致均换行
        Assert.Equal(TextEditKeyAction.InsertNewline, TextAnnotationRules.ResolveEditKey(isEnter: true, isEscape: false, ctrl: false, alt: false));
    }

    [Fact]
    public void ClampAndScaleFontSizeStayWithinBounds()
    {
        Assert.Equal(TextAnnotationRules.DefaultFontSize, TextAnnotationRules.ClampFontSize(double.NaN));
        Assert.Equal(TextAnnotationRules.DefaultFontSize, TextAnnotationRules.ClampFontSize(double.PositiveInfinity));
        Assert.Equal(TextAnnotationRules.MinFontSize, TextAnnotationRules.ClampFontSize(2));
        Assert.Equal(TextAnnotationRules.MaxFontSize, TextAnnotationRules.ClampFontSize(300));
        Assert.Equal(28, TextAnnotationRules.ClampFontSize(28));

        Assert.Equal(48, TextAnnotationRules.ScaleFontSize(24, 100, 200));
        Assert.Equal(24, TextAnnotationRules.ScaleFontSize(24, 0.5, 200));
        Assert.Equal(TextAnnotationRules.MaxFontSize, TextAnnotationRules.ScaleFontSize(60, 50, 500));
        Assert.Equal(11.52, TextAnnotationRules.ScaleFontSize(24, 100, 10), precision: 2);
    }

    [Fact]
    public void LabelPaddingCornerRadiusAndCuratedFontsMatchSpec()
    {
        Assert.Equal((4, 4), TextAnnotationRules.LabelPadding(24, hasBackground: false));
        var (px, py) = TextAnnotationRules.LabelPadding(24, hasBackground: true);
        Assert.InRange(px, 9, 18);
        Assert.InRange(py, 5, 10);

        Assert.Equal(4, TextAnnotationRules.LabelCornerRadius(120, 40, 24), precision: 2);
        Assert.Equal(2.5, TextAnnotationRules.LabelCornerRadius(10, 40, 48), precision: 2);

        Assert.Contains(TextAnnotationRules.CuratedFonts, f => f.Family == TextAnnotationRules.DefaultFontFamily);
        Assert.True(TextAnnotationRules.CuratedFonts.Count >= 6);
        Assert.All(TextAnnotationRules.CuratedFonts, f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Family));
            Assert.False(string.IsNullOrWhiteSpace(f.LabelEn));
            Assert.False(string.IsNullOrWhiteSpace(f.LabelZh));
        });
        Assert.Contains(TextAnnotationRules.OptionalOpenFonts, f => f.Family == "LXGW WenKai");
    }

    [Fact]
    public void ContrastHaloPicksDarkOutlineForLightColorsAndWhiteForDarkSaturated()
    {
        Assert.True(ContrastHalo.IsLightColor(255, 255, 255));
        Assert.True(ContrastHalo.IsLightColor(0xFA, 0xCC, 0x15));
        Assert.False(ContrastHalo.IsLightColor(0xEF, 0x44, 0x44));
        Assert.False(ContrastHalo.IsLightColor(0x3B, 0x82, 0xF6));
        Assert.False(ContrastHalo.IsLightColor(0x22, 0xC5, 0x5E));
        Assert.False(ContrastHalo.IsLightColor(0x11, 0x11, 0x11));

        Assert.Equal(((byte)0xE0, (byte)0x1A, (byte)0x1C, (byte)0x24), ContrastHalo.OutlineColor(255, 255, 255));
        Assert.Equal(((byte)0xE0, (byte)0x1A, (byte)0x1C, (byte)0x24), ContrastHalo.OutlineColor(0xFA, 0xCC, 0x15));
        Assert.Equal(((byte)0xF5, (byte)0xFF, (byte)0xFF, (byte)0xFF), ContrastHalo.OutlineColor(0xEF, 0x44, 0x44));
        Assert.Equal(((byte)0xF5, (byte)0xFF, (byte)0xFF, (byte)0xFF), ContrastHalo.OutlineColor(0x25, 0x63, 0xEB));
        Assert.Equal(((byte)0xF5, (byte)0xFF, (byte)0xFF, (byte)0xFF), ContrastHalo.OutlineColor(0x11, 0x11, 0x11));

        Assert.Equal(1.5, ContrastHalo.ArrowOutlineWidth(1), precision: 2);
        Assert.Equal(2.38, ContrastHalo.ArrowOutlineWidth(4), precision: 2);
        Assert.Equal(3.66, ContrastHalo.ArrowOutlineWidth(8), precision: 2);
    }

    [Fact]
    public void SynthesizeCleanPatchReconstructsSolidAndGradientBackgroundsWithinThreeLevels()
    {
        const int w = 100, h = 60;
        const int rx = 20, ry = 15, rw = 50, rh = 24;

        // 1. 纯色底 + 深色文字笔画
        var solid = MakeBgra(w, h, (_, _) => (240, 232, 224));
        PaintRect(solid, w, rx + 5, ry + 5, rw - 10, rh - 10, (20, 25, 30));
        var solidPatch = InPlaceTextPatch.SynthesizeCleanPatch(solid, w, h, rx, ry, rw, rh);
        Assert.Equal(rw * rh * 4, solidPatch.Length);
        for (var i = 0; i < solidPatch.Length; i += 4)
        {
            Assert.InRange(Math.Abs(solidPatch[i] - 224), 0, 3);
            Assert.InRange(Math.Abs(solidPatch[i + 1] - 232), 0, 3);
            Assert.InRange(Math.Abs(solidPatch[i + 2] - 240), 0, 3);
            Assert.Equal(255, solidPatch[i + 3]);
        }

        // 2. 平滑水平渐变底 + 深色文字笔画
        static (byte R, byte G, byte B) Grad(int x, int y) => (
            (byte)(60 + x * 1.6),
            (byte)(120 + x * 0.8),
            (byte)(220 - x * 1.1));
        var gradient = MakeBgra(w, h, Grad);
        PaintRect(gradient, w, rx + 4, ry + 4, rw - 8, rh - 8, (15, 15, 15));
        var gradPatch = InPlaceTextPatch.SynthesizeCleanPatch(gradient, w, h, rx, ry, rw, rh);
        for (var y = 0; y < rh; y++)
        for (var x = 0; x < rw; x++)
        {
            var expected = Grad(rx + x, ry + y);
            var idx = (y * rw + x) * 4;
            Assert.InRange(Math.Abs(gradPatch[idx] - expected.B), 0, 3);
            Assert.InRange(Math.Abs(gradPatch[idx + 1] - expected.G), 0, 3);
            Assert.InRange(Math.Abs(gradPatch[idx + 2] - expected.R), 0, 3);
            Assert.Equal(255, gradPatch[idx + 3]);
        }
    }

    [Theory]
    [InlineData(245, 245, 245, 220, 38, 38, true)]   // 白底粗红字
    [InlineData(250, 250, 250, 18, 20, 24, false)]   // 白底细黑字
    [InlineData(24, 24, 28, 250, 250, 250, true)]    // 深底粗白字
    public void EstimateStyleRecoversInkColorFontSizeAndBoldWeight(
        byte bgR, byte bgG, byte bgB,
        byte inkR, byte inkG, byte inkB,
        bool heavyInk)
    {
        const int w = 120, h = 60;
        const int rx = 20, ry = 14, rw = 70, rh = 30;
        var img = MakeBgra(w, h, (_, _) => (bgR, bgG, bgB));
        if (heavyInk)
            PaintRect(img, w, rx + 8, ry + 6, rw - 16, rh - 12, (inkR, inkG, inkB)); // ~45% 占比 → Bold
        else
            PaintRect(img, w, rx + 10, ry + 12, rw - 20, 4, (inkR, inkG, inkB));    // ~10% 占比 → Regular

        var clean = InPlaceTextPatch.SynthesizeCleanPatch(img, w, h, rx, ry, rw, rh);
        var style = InPlaceTextPatch.EstimateStyle(img, w, h, clean, rx, ry, rw, rh, lineHeight: 28);

        Assert.InRange(Math.Abs(style.R - inkR), 0, 4);
        Assert.InRange(Math.Abs(style.G - inkG), 0, 4);
        Assert.InRange(Math.Abs(style.B - inkB), 0, 4);
        Assert.Equal(24, style.FontSize);
        Assert.Equal(heavyInk, style.Bold);
    }

    [Fact]
    public void SelectOcrRegionSupportsClickOnLineAndMultilineDragWithCjkCollapse()
    {
        var line1 = new OcrLine(
        [
            new OcrWord("你", new OcrBox(100, 40, 24, 26)),
            new OcrWord("好", new OcrBox(128, 40, 24, 26)),
            new OcrWord("Rockshot", new OcrBox(160, 40, 90, 26)),
        ]);
        var line2 = new OcrLine(
        [
            new OcrWord("第", new OcrBox(100, 76, 24, 26)),
            new OcrWord("二", new OcrBox(128, 76, 24, 26)),
            new OcrWord("行", new OcrBox(156, 76, 24, 26)),
        ]);
        IReadOnlyList<OcrLine> lines = [line1, line2];

        // 单击命中第一行（允许 10px 外扩容差）
        var clickHit = InPlaceTextPatch.SelectOcrRegion(lines, 140, 35, 2, 2);
        Assert.NotNull(clickHit);
        Assert.Equal("你好 Rockshot", clickHit.Text);
        Assert.Equal(100, clickHit.X);
        Assert.Equal(40, clickHit.Y);
        Assert.Equal(150, clickHit.Width);
        Assert.Equal(26, clickHit.AverageLineHeight);

        // 框选覆盖两行，按行合并并去掉中日韩字间空格
        var dragHit = InPlaceTextPatch.SelectOcrRegion(lines, 95, 36, 170, 72);
        Assert.NotNull(dragHit);
        Assert.Equal("你好 Rockshot\n第二行", dragHit.Text);
        Assert.Equal(100, dragHit.X);
        Assert.Equal(40, dragHit.Y);
        Assert.Equal(150, dragHit.Width);
        Assert.Equal(62, dragHit.Height);
        Assert.Equal(26, dragHit.AverageLineHeight);

        // 空白处返回 null
        Assert.Null(InPlaceTextPatch.SelectOcrRegion(lines, 10, 10, 2, 2));
    }

    [Fact]
    public void HitTestTextBoxDoesNotSwallowEdgesOn20PxSingleLineBox()
    {
        const double w = 100, h = 20;
        Assert.Equal(TextBoxHitZone.TopLeft, TextAnnotationRules.HitTestTextBox(0, 0, w, h));
        Assert.Equal(TextBoxHitZone.TopLeft, TextAnnotationRules.HitTestTextBox(-8, -8, w, h));
        Assert.Equal(TextBoxHitZone.TopRight, TextAnnotationRules.HitTestTextBox(100, 0, w, h));
        Assert.Equal(TextBoxHitZone.BottomLeft, TextAnnotationRules.HitTestTextBox(0, 20, w, h));
        Assert.Equal(TextBoxHitZone.BottomRight, TextAnnotationRules.HitTestTextBox(100, 20, w, h));

        Assert.Equal(TextBoxHitZone.Left, TextAnnotationRules.HitTestTextBox(0, 10, w, h));
        Assert.Equal(TextBoxHitZone.Left, TextAnnotationRules.HitTestTextBox(-4, 10, w, h));
        Assert.Equal(TextBoxHitZone.Right, TextAnnotationRules.HitTestTextBox(100, 10, w, h));
        Assert.Equal(TextBoxHitZone.Right, TextAnnotationRules.HitTestTextBox(104, 10, w, h));

        Assert.Equal(TextBoxHitZone.Top, TextAnnotationRules.HitTestTextBox(50, 0, w, h));
        Assert.Equal(TextBoxHitZone.Bottom, TextAnnotationRules.HitTestTextBox(50, 20, w, h));
        Assert.Equal(TextBoxHitZone.None, TextAnnotationRules.HitTestTextBox(50, 10, w, h));

        // 退化极矮框关闭上下边带
        Assert.Equal(TextBoxHitZone.None, TextAnnotationRules.HitTestTextBox(40, 3, 80, 6));
        Assert.Equal(TextBoxHitZone.Left, TextAnnotationRules.HitTestTextBox(0, 3, 80, 6));
    }

    [Fact]
    public void ExplicitMinHeightClearsWhenCompressedAndScalesWithCorners()
    {
        Assert.Null(TextAnnotationRules.ResolveExplicitMinHeight(24.3, 24.0));
        Assert.Equal(110.0, TextAnnotationRules.ResolveExplicitMinHeight(110.0, 24.0));
        Assert.Equal(220.0, TextAnnotationRules.ScaleExplicitMinHeight(110.0, 2.0, 48.0));
        Assert.Equal(60.0, TextAnnotationRules.ScaleExplicitMinHeight(100.0, 0.5, 60.0));
        Assert.Null(TextAnnotationRules.ScaleExplicitMinHeight(null, 2.0, 48.0));
    }

    private static byte[] MakeBgra(int w, int h, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var buf = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var (r, g, b) = pixel(x, y);
            var i = (y * w + x) * 4;
            buf[i] = b;
            buf[i + 1] = g;
            buf[i + 2] = r;
            buf[i + 3] = 255;
        }
        return buf;
    }

    private static void PaintRect(byte[] bgra, int imgW, int rx, int ry, int rw, int rh, (byte R, byte G, byte B) color)
    {
        for (var y = ry; y < ry + rh; y++)
        for (var x = rx; x < rx + rw; x++)
        {
            var i = (y * imgW + x) * 4;
            bgra[i] = color.B;
            bgra[i + 1] = color.G;
            bgra[i + 2] = color.R;
            bgra[i + 3] = 255;
        }
    }
}
