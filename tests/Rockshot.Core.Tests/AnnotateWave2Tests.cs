/**
 * [INPUT]: 依赖 Rockshot.Core.Annotate（AnnotateCoreRules）与 Rockshot.Core.Capture（SelectionOverlayMath）
 * [OUTPUT]: AnnotateWave2Tests（箭身/曲线/锥形几何、虚线规则、高斯模糊与骨架采样、图像旋转翻转往返、选区色值格式与边界平移）
 * [POS]: 验证第二波 Windows 核心对齐的全部纯规则算法，保证无 WPF 依赖下在 macOS 与 CI 均可回归。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Annotate;
using Rockshot.Core.Capture;
using Xunit;

namespace Rockshot.Core.Tests;

public class AnnotateWave2Tests
{
    [Fact]
    public void ArrowDefaultControlPointAndCurveHitTest()
    {
        Assert.Null(ArrowGeometryMath.DefaultControlPoint(0, 0, 200, 0, ArrowPathStyle.Straight));

        var left = ArrowGeometryMath.DefaultControlPoint(0, 0, 200, 0, ArrowPathStyle.CurvedLeft)!.Value;
        var right = ArrowGeometryMath.DefaultControlPoint(0, 0, 200, 0, ArrowPathStyle.CurvedRight)!.Value;

        Assert.Equal(100, left.X, 4);
        Assert.Equal(100, right.X, 4);
        Assert.True(left.Y < 0, "CurvedLeft offsets toward negative Y on horizontal +X arrow");
        Assert.True(right.Y > 0, "CurvedRight offsets opposite to CurvedLeft");
        Assert.Equal(-left.Y, right.Y, 4);

        // Midpoint of quadratic Bezier is 0.25*A + 0.5*C + 0.25*B = (100, right.Y * 0.5)
        Assert.True(ArrowGeometryMath.HitTestArrow(100, right.Y * 0.5, 0, 0, 200, 0, right, 6));
        Assert.False(ArrowGeometryMath.HitTestArrow(100, -40, 0, 0, 200, 0, right, 6));
    }

    [Theory]
    [InlineData(ArrowPathStyle.Straight)]
    [InlineData(ArrowPathStyle.CurvedLeft)]
    [InlineData(ArrowPathStyle.CurvedRight)]
    public void TaperedPolygonBuildsNonEmptyWideningSilhouette(ArrowPathStyle style)
    {
        var ctrl = ArrowGeometryMath.DefaultControlPoint(20, 100, 240, 100, style);
        var poly = ArrowGeometryMath.TaperedPolygon(20, 100, 240, 100, ctrl, 4);

        Assert.True(poly.Count > 30);
        Assert.Equal(240, poly[0].X, 4);
        Assert.Equal(100, poly[0].Y, 4);

        var minY = poly.Min(p => p.Y);
        var maxY = poly.Max(p => p.Y);
        Assert.True(maxY - minY > 12, "Arrowhead wings must span clearly wider than a hairline");

        // Degenerate tiny arrow returns empty
        Assert.Empty(ArrowGeometryMath.TaperedPolygon(10, 10, 10.5, 10.2, null, 4));
    }

    [Fact]
    public void LineDashRulesReturnExpectedStrokeMultipliers()
    {
        Assert.Empty(LineDashRules.DashArray(LineDashStyle.Solid));
        Assert.Equal([3.0, 2.0], LineDashRules.DashArray(LineDashStyle.Dashed));
        Assert.Equal([0.01, 2.0], LineDashRules.DashArray(LineDashStyle.Dotted));
    }

    [Fact]
    public void GaussianBlurSmoothsImpulseAndPreservesAlpha()
    {
        const int w = 21, h = 21;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < bgra.Length; i += 4)
            bgra[i + 3] = 255;

        // Bright white impulse at center (10, 10)
        var center = (10 * w + 10) * 4;
        bgra[center] = 255;
        bgra[center + 1] = 255;
        bgra[center + 2] = 255;

        var blurred = RedactionPixelOps.ApplyGaussianBlur(bgra, w, h, 3);
        Assert.Equal(bgra.Length, blurred.Length);
        Assert.Equal(255, blurred[center + 3]);
        Assert.True(blurred[center] < 120, "Impulse peak must spread out");
        var neighbor = (10 * w + 12) * 4;
        Assert.True(blurred[neighbor] > 0, "Energy must diffuse to neighboring pixels");
    }

    [Fact]
    public void SampleBorderColorRecoversBackdropAroundSelection()
    {
        const int w = 40, h = 40;
        var bgra = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var inside = x >= 10 && x < 30 && y >= 10 && y < 30;
                bgra[i] = inside ? (byte)0 : (byte)220;     // B
                bgra[i + 1] = inside ? (byte)0 : (byte)230; // G
                bgra[i + 2] = inside ? (byte)0 : (byte)240; // R
                bgra[i + 3] = 255;
            }
        }

        var (r, g, b) = RedactionPixelOps.SampleBorderColor(bgra, w, h, 10, 10, 20, 20);
        Assert.Equal((byte)240, r);
        Assert.Equal((byte)230, g);
        Assert.Equal((byte)220, b);
    }

    [Fact]
    public void ImageTransformRoundTripsPointsRectsAndPixels()
    {
        const int w = 4, h = 3;
        var src = new byte[w * h * 4];
        for (var i = 0; i < src.Length; i++) src[i] = (byte)((i * 37) % 256);

        // Four 90° CW rotations return to exact original pixels and dimensions
        var pixels = src;
        int cw = w, ch = h;
        double px = 1.25, py = 2.5;
        for (var step = 0; step < 4; step++)
        {
            (px, py) = ImageTransformMath.TransformPoint(px, py, cw, ch, ImageTransformKind.Rotate90CW);
            (pixels, cw, ch) = ImageTransformMath.TransformBgra(pixels, cw, ch, ImageTransformKind.Rotate90CW);
        }
        Assert.Equal(w, cw);
        Assert.Equal(h, ch);
        Assert.Equal(1.25, px, 6);
        Assert.Equal(2.5, py, 6);
        Assert.Equal(src, pixels);

        // CW followed by CCW returns to original
        var (rotPixels, rw, rh) = ImageTransformMath.TransformBgra(src, w, h, ImageTransformKind.Rotate90CW);
        Assert.Equal((3, 4), (rw, rh));
        var (backPixels, bw, bh) = ImageTransformMath.TransformBgra(rotPixels, rw, rh, ImageTransformKind.Rotate90CCW);
        Assert.Equal((w, h), (bw, bh));
        Assert.Equal(src, backPixels);

        // Double horizontal and vertical flips return to original
        var (fh1, _, _) = ImageTransformMath.TransformBgra(src, w, h, ImageTransformKind.FlipHorizontal);
        var (fh2, _, _) = ImageTransformMath.TransformBgra(fh1, w, h, ImageTransformKind.FlipHorizontal);
        Assert.Equal(src, fh2);

        var (fv1, _, _) = ImageTransformMath.TransformBgra(src, w, h, ImageTransformKind.FlipVertical);
        var (fv2, _, _) = ImageTransformMath.TransformBgra(fv1, w, h, ImageTransformKind.FlipVertical);
        Assert.Equal(src, fv2);

        var tr = ImageTransformMath.TransformRect(1, 0, 2, 1, w, h, ImageTransformKind.Rotate90CW);
        Assert.Equal((2.0, 1.0, 1.0, 2.0), tr);
    }

    [Fact]
    public void SelectionOverlayMathFormatsColorsAndClampsTranslation()
    {
        Assert.Equal("#1A2B3C", SelectionOverlayMath.FormatColor(0x1A, 0x2B, 0x3C, useRgb: false));
        Assert.Equal("rgb(26, 43, 60)", SelectionOverlayMath.FormatColor(0x1A, 0x2B, 0x3C, useRgb: true));

        var moved = SelectionOverlayMath.TranslateClamped(100, 50, 200, 100, dx: 50, dy: -20, boundX: 0, boundY: 0, boundW: 1920, boundH: 1080);
        Assert.Equal((150, 30, 200, 100), moved);

        var clampedMax = SelectionOverlayMath.TranslateClamped(1800, 1000, 200, 100, dx: 500, dy: 500, boundX: 0, boundY: 0, boundW: 1920, boundH: 1080);
        Assert.Equal((1720, 980, 200, 100), clampedMax);

        var clampedMin = SelectionOverlayMath.TranslateClamped(10, 20, 200, 100, dx: -100, dy: -100, boundX: 0, boundY: 0, boundW: 1920, boundH: 1080);
        Assert.Equal((0, 0, 200, 100), clampedMin);
    }

    [Theory]
    [InlineData(false, false, false, AnnotateCopyKeyAction.CopyCompositeImage)]
    [InlineData(false, false, true, AnnotateCopyKeyAction.CopySelectedAnnotation)]
    [InlineData(true, false, false, AnnotateCopyKeyAction.None)]
    [InlineData(false, true, false, AnnotateCopyKeyAction.None)]
    [InlineData(true, true, true, AnnotateCopyKeyAction.None)]
    public void AnnotateCopyShortcutGuardResolvesCompositeVsAnnotationVsPassthrough(
        bool isEditingText,
        bool isModalOpen,
        bool hasSelectedObject,
        AnnotateCopyKeyAction expected) =>
        Assert.Equal(expected, AnnotateShortcutRules.ResolveCopyShortcut(isEditingText, isModalOpen, hasSelectedObject));

    [Theory]
    [InlineData(false, false, false, false, false, AnnotateConfirmKeyAction.CopyCompositeAndClose)]
    [InlineData(true, false, false, false, false, AnnotateConfirmKeyAction.CopyCompositeAndClose)]
    [InlineData(true, false, false, false, true, AnnotateConfirmKeyAction.CopyCompositeAndClose)]
    [InlineData(false, false, false, false, true, AnnotateConfirmKeyAction.BeginTextEdit)]
    [InlineData(false, false, true, false, false, AnnotateConfirmKeyAction.FinishCrop)]
    [InlineData(true, false, true, false, false, AnnotateConfirmKeyAction.None)]
    [InlineData(false, true, false, false, false, AnnotateConfirmKeyAction.None)]
    [InlineData(true, true, false, false, false, AnnotateConfirmKeyAction.None)]
    [InlineData(false, false, false, true, false, AnnotateConfirmKeyAction.None)]
    [InlineData(true, false, false, true, false, AnnotateConfirmKeyAction.None)]
    public void AnnotateConfirmShortcutGuardHandlesIdleCropTextAndModalStates(
        bool isCtrlHeld,
        bool isEditingText,
        bool isCropMode,
        bool isModalOpen,
        bool isSelectedTextAnnotation,
        AnnotateConfirmKeyAction expected) =>
        Assert.Equal(expected, AnnotateShortcutRules.ResolveConfirmShortcut(
            isCtrlHeld, isEditingText, isCropMode, isModalOpen, isSelectedTextAnnotation));
}
