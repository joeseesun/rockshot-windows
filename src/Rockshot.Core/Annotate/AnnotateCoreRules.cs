/**
 * [INPUT]: 无外部依赖（纯几何、像素滤波、图像变换与虚线规则）
 * [OUTPUT]: ArrowPathStyle、ArrowBodyStyle、LineDashStyle、BlurStyle、ImageTransformKind、
 *           AnnotateCopyKeyAction、AnnotateConfirmKeyAction、AnnotateShortcutRules、
 *           LineDashRules、ArrowGeometryMath、RedactionPixelOps、ImageTransformMath
 * [POS]: 标注编辑器第二波核心功能的纯 .NET 规则与算法底座（无 WPF 依赖，macOS/Windows 均可通过 Core 单测）。
 *        App 层 AnnotateDocument、AnnotateRenderer、AnnotateCanvas、AnnotateToolOptionsBar 共用这些契约。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Annotate;

public enum ArrowPathStyle { Straight, CurvedLeft, CurvedRight }

public enum ArrowBodyStyle { Classic, Tapered }

public enum LineDashStyle { Solid, Dashed, Dotted }

public enum BlurStyle { Pixelated, Gaussian, Skeleton, Solid }

public enum ImageTransformKind { Rotate90CW, Rotate90CCW, FlipHorizontal, FlipVertical }

public enum AnnotateCopyKeyAction { None, CopyCompositeImage, CopySelectedAnnotation }

public enum AnnotateConfirmKeyAction { None, FinishCrop, BeginTextEdit, CopyCompositeAndClose }

/// <summary>标注编辑器 Snipaste / 微信风格快捷键守卫规则（纯逻辑，零 UI 依赖）。</summary>
public static class AnnotateShortcutRules
{
    /// <summary>
    /// 解析 Ctrl+C：文本编辑中或存在模态浮层时放行原生复制；选中标注对象时复制标注；
    /// 无选中标注时复制整张合成后的标注图。
    /// </summary>
    public static AnnotateCopyKeyAction ResolveCopyShortcut(bool isEditingText, bool isModalOpen, bool hasSelectedObject)
    {
        if (isEditingText || isModalOpen) return AnnotateCopyKeyAction.None;
        return hasSelectedObject ? AnnotateCopyKeyAction.CopySelectedAnnotation : AnnotateCopyKeyAction.CopyCompositeImage;
    }

    /// <summary>
    /// 解析 Enter / Ctrl+Enter：文本编辑中或存在模态浮层时不拦截；裁剪模式按 Enter 结束裁剪；
    /// 选中文字标注且未按 Ctrl 时进入文字编辑；其余空闲态一键复制合成图并关闭编辑器。
    /// </summary>
    public static AnnotateConfirmKeyAction ResolveConfirmShortcut(
        bool isCtrlHeld,
        bool isEditingText,
        bool isCropMode,
        bool isModalOpen,
        bool isSelectedTextAnnotation)
    {
        if (isEditingText || isModalOpen) return AnnotateConfirmKeyAction.None;
        if (isCropMode) return isCtrlHeld ? AnnotateConfirmKeyAction.None : AnnotateConfirmKeyAction.FinishCrop;
        if (!isCtrlHeld && isSelectedTextAnnotation) return AnnotateConfirmKeyAction.BeginTextEdit;
        return AnnotateConfirmKeyAction.CopyCompositeAndClose;
    }
}

/// <summary>WPF Pen.DashStyle 接受线宽倍数的虚线数组。</summary>
public static class LineDashRules
{
    public static double[] DashArray(LineDashStyle style) => style switch
    {
        LineDashStyle.Dashed => [3.0, 2.0],
        LineDashStyle.Dotted => [0.01, 2.0],
        _ => [],
    };
}

/// <summary>直/弯箭头与锥形箭头几何（与 macOS ArrowGeometry 对齐）。</summary>
public static class ArrowGeometryMath
{
    private const double CurveOffsetRatio = 0.22;

    /// <summary>
    /// 默认二次贝塞尔控制点。在 Y 轴向下的屏幕坐标中：
    /// 向量 d = (dx, dy) 的顺时针法线（右侧）为 (-dy, dx)/len，逆时针法线（左侧）为 (dy, -dx)/len。
    /// </summary>
    public static (double X, double Y)? DefaultControlPoint(double sx, double sy, double ex, double ey, ArrowPathStyle style)
    {
        if (style == ArrowPathStyle.Straight) return null;
        var dx = ex - sx;
        var dy = ey - sy;
        var len = double.Hypot(dx, dy);
        if (len < 1e-4) return null;

        var nx = -dy / len;
        var ny = dx / len;
        var sign = style == ArrowPathStyle.CurvedLeft ? -1.0 : 1.0;
        var offset = len * CurveOffsetRatio * sign;
        return ((sx + ex) * 0.5 + nx * offset, (sy + ey) * 0.5 + ny * offset);
    }

    public static List<(double X, double Y)> SampleCenterline(
        double sx, double sy, double ex, double ey,
        (double X, double Y)? ctrl, int segments = 32)
    {
        var steps = Math.Max(1, segments);
        var pts = new List<(double X, double Y)>(steps + 1);
        if (ctrl is { } c)
        {
            for (var i = 0; i <= steps; i++)
            {
                var t = (double)i / steps;
                var inv = 1.0 - t;
                var x = inv * inv * sx + 2.0 * inv * t * c.X + t * t * ex;
                var y = inv * inv * sy + 2.0 * inv * t * c.Y + t * t * ey;
                pts.Add((x, y));
            }
        }
        else
        {
            for (var i = 0; i <= steps; i++)
            {
                var t = (double)i / steps;
                pts.Add((sx + (ex - sx) * t, sy + (ey - sy) * t));
            }
        }
        return pts;
    }

    /// <summary>终点处的单位切向量（指向 end）。</summary>
    public static (double X, double Y) TangentAtEnd(double sx, double sy, double ex, double ey, (double X, double Y)? ctrl)
    {
        double tx, ty;
        if (ctrl is { } c)
        {
            tx = ex - c.X;
            ty = ey - c.Y;
            if (double.Hypot(tx, ty) < 1e-4)
            {
                tx = ex - sx;
                ty = ey - sy;
            }
        }
        else
        {
            tx = ex - sx;
            ty = ey - sy;
        }
        var len = double.Hypot(tx, ty);
        return len < 1e-6 ? (1.0, 0.0) : (tx / len, ty / len);
    }

    /// <summary>
    /// 锥形箭头封闭多边形（对齐 macOS ArrowGeometry.taperedArrowPath）：
    /// 细圆尾 → smoothstep 渐宽至颈部 → 约 2× 颈宽的浅倒刺三角箭头（头长上限 32% 弦长）。
    /// </summary>
    public static List<(double X, double Y)> TaperedPolygon(
        double sx, double sy, double ex, double ey,
        (double X, double Y)? ctrl, double strokeWidth)
    {
        var dx = ex - sx;
        var dy = ey - sy;
        var chordLength = double.Hypot(dx, dy);
        if (chordLength < 2.0) return [];

        var safeStroke = Math.Max(strokeWidth, 1.0);
        var scale = Math.Clamp(chordLength / 180.0, 0.75, 1.08);
        var shaftNeck = (2.6 + safeStroke * 1.75) * scale;
        var shaftBase = shaftNeck * 0.5;
        var headWidth = Math.Max(shaftNeck * 2.0, shaftNeck + 5.5 * scale);
        var idealHeadLength = (9.0 + safeStroke * 2.2) * scale;
        var headLength = Math.Min(Math.Max(idealHeadLength, shaftNeck * 1.1), chordLength * 0.32);
        var sweepBack = headLength * 0.10;

        const int steps = 48;
        var points = new (double X, double Y)[steps + 1];
        var tangents = new (double X, double Y)[steps + 1];

        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            double px, py, tx, ty;
            if (ctrl is { } c)
            {
                var inv = 1.0 - t;
                px = inv * inv * sx + 2.0 * inv * t * c.X + t * t * ex;
                py = inv * inv * sy + 2.0 * inv * t * c.Y + t * t * ey;
                tx = 2.0 * inv * (c.X - sx) + 2.0 * t * (ex - c.X);
                ty = 2.0 * inv * (c.Y - sy) + 2.0 * t * (ey - c.Y);
            }
            else
            {
                px = sx + t * dx;
                py = sy + t * dy;
                tx = dx;
                ty = dy;
            }

            points[i] = (px, py);
            var tLen = double.Hypot(tx, ty);
            if (tLen > 1e-4) tangents[i] = (tx / tLen, ty / tLen);
            else if (i > 0) tangents[i] = tangents[i - 1];
            else tangents[i] = (dx / chordLength, dy / chordLength);
        }

        var neckIndex = steps;
        double accDist = 0;
        for (var i = steps; i > 0; i--)
        {
            accDist += double.Hypot(points[i].X - points[i - 1].X, points[i].Y - points[i - 1].Y);
            if (accDist >= headLength)
            {
                neckIndex = Math.Max(i - 1, 1);
                break;
            }
        }
        if (neckIndex < 1) neckIndex = 1;

        var neckPt = points[neckIndex];
        var neckTan = tangents[neckIndex];
        var neckNorm = (-neckTan.Y, neckTan.X);

        var baseCx = neckPt.X - neckTan.X * sweepBack;
        var baseCy = neckPt.Y - neckTan.Y * sweepBack;
        var headLeft = (baseCx + neckNorm.Item1 * (headWidth * 0.5), baseCy + neckNorm.Item2 * (headWidth * 0.5));
        var headRight = (baseCx - neckNorm.Item1 * (headWidth * 0.5), baseCy - neckNorm.Item2 * (headWidth * 0.5));

        var leftShaft = new (double X, double Y)[neckIndex + 1];
        var rightShaft = new (double X, double Y)[neckIndex + 1];
        for (var i = 0; i <= neckIndex; i++)
        {
            var progress = (double)i / neckIndex;
            var eased = progress * progress * (3.0 - 2.0 * progress);
            var halfW = (shaftBase + (shaftNeck - shaftBase) * eased) * 0.5;
            var normX = -tangents[i].Y;
            var normY = tangents[i].X;
            leftShaft[i] = (points[i].X + normX * halfW, points[i].Y + normY * halfW);
            rightShaft[i] = (points[i].X - normX * halfW, points[i].Y - normY * halfW);
        }

        var poly = new List<(double X, double Y)>(neckIndex * 2 + 12)
        {
            (ex, ey),
            headLeft,
        };
        for (var i = neckIndex; i >= 0; i--)
            poly.Add(leftShaft[i]);

        // 圆尾半圆弧（从 leftShaft[0] 绕 tail 后方到 rightShaft[0]）
        var tailNormX = -tangents[0].Y;
        var tailNormY = tangents[0].X;
        var startAngle = Math.Atan2(tailNormY, tailNormX);
        var tailRadius = shaftBase * 0.5;
        const int arcSteps = 6;
        for (var step = 1; step < arcSteps; step++)
        {
            var angle = startAngle + Math.PI * step / arcSteps;
            poly.Add((sx + Math.Cos(angle) * tailRadius, sy + Math.Sin(angle) * tailRadius));
        }

        for (var i = 0; i <= neckIndex; i++)
            poly.Add(rightShaft[i]);
        poly.Add(headRight);

        return poly;
    }

    public static bool HitTestArrow(
        double px, double py,
        double sx, double sy, double ex, double ey,
        (double X, double Y)? ctrl, double tolerance)
    {
        var pts = SampleCenterline(sx, sy, ex, ey, ctrl, ctrl is null ? 1 : 24);
        var tolSq = tolerance * tolerance;
        for (var i = 0; i < pts.Count - 1; i++)
        {
            var ax = pts[i].X;
            var ay = pts[i].Y;
            var bx = pts[i + 1].X;
            var by = pts[i + 1].Y;
            var dx = bx - ax;
            var dy = by - ay;
            var lenSq = dx * dx + dy * dy;
            var t = lenSq < 1e-6 ? 0.0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
            var cx = ax + dx * t - px;
            var cy = ay + dy * t - py;
            if (cx * cx + cy * cy <= tolSq) return true;
        }
        return false;
    }
}

/// <summary>打码区域纯像素算子（BGRA32）：三遍可分离盒式高斯模糊 + 2px 外缘采样。</summary>
public static class RedactionPixelOps
{
    public static byte[] ApplyGaussianBlur(byte[] bgra, int width, int height, int radius)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return [];
        var r = Math.Clamp(radius, 2, 24);
        var src = new byte[width * height * 4];
        Buffer.BlockCopy(bgra, 0, src, 0, src.Length);
        var tmp = new byte[src.Length];

        for (var pass = 0; pass < 3; pass++)
        {
            BoxBlurHorizontal(src, tmp, width, height, r);
            BoxBlurVertical(tmp, src, width, height, r);
        }
        return src;
    }

    private static void BoxBlurHorizontal(byte[] src, byte[] dst, int width, int height, int radius)
    {
        var window = radius * 2 + 1;
        var stride = width * 4;
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            int sb = 0, sg = 0, sr = 0, sa = 0;
            for (var k = -radius; k <= radius; k++)
            {
                var x = Math.Clamp(k, 0, width - 1);
                var i = row + x * 4;
                sb += src[i]; sg += src[i + 1]; sr += src[i + 2]; sa += src[i + 3];
            }

            for (var x = 0; x < width; x++)
            {
                var o = row + x * 4;
                dst[o] = (byte)((sb + window / 2) / window);
                dst[o + 1] = (byte)((sg + window / 2) / window);
                dst[o + 2] = (byte)((sr + window / 2) / window);
                dst[o + 3] = (byte)((sa + window / 2) / window);

                var xRemove = Math.Clamp(x - radius, 0, width - 1);
                var xAdd = Math.Clamp(x + radius + 1, 0, width - 1);
                var iRem = row + xRemove * 4;
                var iAdd = row + xAdd * 4;
                sb += src[iAdd] - src[iRem];
                sg += src[iAdd + 1] - src[iRem + 1];
                sr += src[iAdd + 2] - src[iRem + 2];
                sa += src[iAdd + 3] - src[iRem + 3];
            }
        }
    }

    private static void BoxBlurVertical(byte[] src, byte[] dst, int width, int height, int radius)
    {
        var window = radius * 2 + 1;
        var stride = width * 4;
        for (var x = 0; x < width; x++)
        {
            var col = x * 4;
            int sb = 0, sg = 0, sr = 0, sa = 0;
            for (var k = -radius; k <= radius; k++)
            {
                var y = Math.Clamp(k, 0, height - 1);
                var i = y * stride + col;
                sb += src[i]; sg += src[i + 1]; sr += src[i + 2]; sa += src[i + 3];
            }

            for (var y = 0; y < height; y++)
            {
                var o = y * stride + col;
                dst[o] = (byte)((sb + window / 2) / window);
                dst[o + 1] = (byte)((sg + window / 2) / window);
                dst[o + 2] = (byte)((sr + window / 2) / window);
                dst[o + 3] = (byte)((sa + window / 2) / window);

                var yRemove = Math.Clamp(y - radius, 0, height - 1);
                var yAdd = Math.Clamp(y + radius + 1, 0, height - 1);
                var iRem = yRemove * stride + col;
                var iAdd = yAdd * stride + col;
                sb += src[iAdd] - src[iRem];
                sg += src[iAdd + 1] - src[iRem + 1];
                sr += src[iAdd + 2] - src[iRem + 2];
                sa += src[iAdd + 3] - src[iRem + 3];
            }
        }
    }

    /// <summary>采样选区外侧 2px 边界平均色，用于骨架屏打码的自适应中性底色。</summary>
    public static (byte R, byte G, byte B) SampleBorderColor(
        byte[] bgra, int width, int height, int rx, int ry, int rw, int rh)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return (240, 242, 245);
        var stride = width * 4;
        long sumR = 0, sumG = 0, sumB = 0, count = 0;

        void Sample(int x, int y)
        {
            if (x < 0 || x >= width || y < 0 || y >= height) return;
            var i = y * stride + x * 4;
            sumB += bgra[i];
            sumG += bgra[i + 1];
            sumR += bgra[i + 2];
            count++;
        }

        var x0 = Math.Clamp(rx, 0, width - 1);
        var x1 = Math.Clamp(rx + Math.Max(1, rw) - 1, 0, width - 1);
        var y0 = Math.Clamp(ry, 0, height - 1);
        var y1 = Math.Clamp(ry + Math.Max(1, rh) - 1, 0, height - 1);

        var stepX = Math.Max(1, (x1 - x0) / 24);
        var stepY = Math.Max(1, (y1 - y0) / 24);

        for (var x = x0; x <= x1; x += stepX)
        {
            Sample(x, ry - 2);
            Sample(x, ry + rh + 1);
        }
        for (var y = y0; y <= y1; y += stepY)
        {
            Sample(rx - 2, y);
            Sample(rx + rw + 1, y);
        }

        if (count == 0)
        {
            Sample(x0, y0);
            Sample(x1, y1);
        }
        if (count == 0) return (240, 242, 245);
        return ((byte)(sumR / count), (byte)(sumG / count), (byte)(sumB / count));
    }
}

/// <summary>图像 90° 旋转与水平/垂直翻转的坐标、矩形与 BGRA32 像素变换。</summary>
public static class ImageTransformMath
{
    public static (int Width, int Height) OutputSize(int width, int height, ImageTransformKind kind) => kind switch
    {
        ImageTransformKind.Rotate90CW or ImageTransformKind.Rotate90CCW => (height, width),
        _ => (width, height),
    };

    public static (double X, double Y) TransformPoint(double x, double y, int width, int height, ImageTransformKind kind) => kind switch
    {
        ImageTransformKind.Rotate90CW => (height - y, x),
        ImageTransformKind.Rotate90CCW => (y, width - x),
        ImageTransformKind.FlipHorizontal => (width - x, y),
        ImageTransformKind.FlipVertical => (x, height - y),
        _ => (x, y),
    };

    public static (double X, double Y, double W, double H) TransformRect(
        double x, double y, double w, double h, int imgWidth, int imgHeight, ImageTransformKind kind)
    {
        var p1 = TransformPoint(x, y, imgWidth, imgHeight, kind);
        var p2 = TransformPoint(x + w, y, imgWidth, imgHeight, kind);
        var p3 = TransformPoint(x, y + h, imgWidth, imgHeight, kind);
        var p4 = TransformPoint(x + w, y + h, imgWidth, imgHeight, kind);

        var minX = Math.Min(Math.Min(p1.X, p2.X), Math.Min(p3.X, p4.X));
        var maxX = Math.Max(Math.Max(p1.X, p2.X), Math.Max(p3.X, p4.X));
        var minY = Math.Min(Math.Min(p1.Y, p2.Y), Math.Min(p3.Y, p4.Y));
        var maxY = Math.Max(Math.Max(p1.Y, p2.Y), Math.Max(p3.Y, p4.Y));
        return (minX, minY, maxX - minX, maxY - minY);
    }

    public static (byte[] Pixels, int Width, int Height) TransformBgra(
        byte[] bgra, int width, int height, ImageTransformKind kind)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return ([], 0, 0);
        var (outW, outH) = OutputSize(width, height, kind);
        var dst = new byte[outW * outH * 4];
        var srcStride = width * 4;
        var dstStride = outW * 4;

        for (var y = 0; y < height; y++)
        {
            var srcRow = y * srcStride;
            for (var x = 0; x < width; x++)
            {
                int dx, dy;
                switch (kind)
                {
                    case ImageTransformKind.Rotate90CW:
                        dx = height - 1 - y;
                        dy = x;
                        break;
                    case ImageTransformKind.Rotate90CCW:
                        dx = y;
                        dy = width - 1 - x;
                        break;
                    case ImageTransformKind.FlipHorizontal:
                        dx = width - 1 - x;
                        dy = y;
                        break;
                    case ImageTransformKind.FlipVertical:
                        dx = x;
                        dy = height - 1 - y;
                        break;
                    default:
                        dx = x;
                        dy = y;
                        break;
                }

                var si = srcRow + x * 4;
                var di = dy * dstStride + dx * 4;
                dst[di] = bgra[si];
                dst[di + 1] = bgra[si + 1];
                dst[di + 2] = bgra[si + 2];
                dst[di + 3] = bgra[si + 3];
            }
        }
        return (dst, outW, outH);
    }
}
