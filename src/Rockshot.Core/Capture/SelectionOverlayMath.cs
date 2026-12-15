/**
 * [INPUT]: 无外部依赖（纯颜色格式化、选区平移夹紧与四角/全边框 8 向缩放几何规则）
 * [OUTPUT]: SelectionResizeZone、SelectionOverlayMath（FormatColor、TranslateClamped、HitTestResizeZone、ApplyResizeZone）
 * [POS]: 区域截图与标注裁剪框共用的几何规则：X 切换 HEX/RGB 格式、C 复制当前像素色、Space 拖动平移与微信式四角/全边 8 向缩放命中与边界夹紧。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Capture;

public enum SelectionResizeZone
{
    None,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    Top,
    Bottom,
    Left,
    Right,
    InteriorMove,
}

public static class SelectionOverlayMath
{
    public static string FormatColor(byte r, byte g, byte b, bool useRgb) =>
        useRgb ? $"rgb({r}, {g}, {b})" : $"#{r:X2}{g:X2}{b:X2}";

    public static (int X, int Y, int W, int H) TranslateClamped(
        int x, int y, int w, int h,
        int dx, int dy,
        int boundX, int boundY, int boundW, int boundH)
    {
        var clampedW = Math.Clamp(w, 0, Math.Max(0, boundW));
        var clampedH = Math.Clamp(h, 0, Math.Max(0, boundH));
        var maxX = boundX + Math.Max(0, boundW - clampedW);
        var maxY = boundY + Math.Max(0, boundH - clampedH);
        var nx = Math.Clamp(x + dx, boundX, maxX);
        var ny = Math.Clamp(y + dy, boundY, maxY);
        return (nx, ny, clampedW, clampedH);
    }

    /// <summary>命中检测微信式选区四角与四条全长边框；四角优先于边带，内部返回 InteriorMove。</summary>
    public static SelectionResizeZone HitTestResizeZone(
        double rectX, double rectY, double rectW, double rectH,
        double px, double py,
        double cornerRadius = 12.0,
        double edgeBand = 7.0)
    {
        if (rectW <= 0 || rectH <= 0) return SelectionResizeZone.None;
        var right = rectX + rectW;
        var bottom = rectY + rectH;

        var maxReach = Math.Max(2.0, Math.Min(rectW, rectH) * 0.45);
        var corner = Math.Clamp(cornerRadius, 2.0, maxReach);
        var band = Math.Clamp(edgeBand, 2.0, maxReach);

        var nearLeft = Math.Abs(px - rectX) <= corner;
        var nearRight = Math.Abs(px - right) <= corner;
        var nearTop = Math.Abs(py - rectY) <= corner;
        var nearBottom = Math.Abs(py - bottom) <= corner;

        if (nearLeft && nearTop) return SelectionResizeZone.TopLeft;
        if (nearRight && nearTop) return SelectionResizeZone.TopRight;
        if (nearLeft && nearBottom) return SelectionResizeZone.BottomLeft;
        if (nearRight && nearBottom) return SelectionResizeZone.BottomRight;

        if (px >= rectX - band && px <= right + band)
        {
            if (Math.Abs(py - rectY) <= band) return SelectionResizeZone.Top;
            if (Math.Abs(py - bottom) <= band) return SelectionResizeZone.Bottom;
        }
        if (py >= rectY - band && py <= bottom + band)
        {
            if (Math.Abs(px - rectX) <= band) return SelectionResizeZone.Left;
            if (Math.Abs(px - right) <= band) return SelectionResizeZone.Right;
        }

        return px > rectX && px < right && py > rectY && py < bottom
            ? SelectionResizeZone.InteriorMove
            : SelectionResizeZone.None;
    }

    public static (int X, int Y, int W, int H) ApplyResizeZone(
        SelectionResizeZone zone,
        int rectX, int rectY, int rectW, int rectH,
        int dx, int dy,
        int boundX, int boundY, int boundW, int boundH,
        int minSize = 8)
    {
        if (zone == SelectionResizeZone.InteriorMove)
            return TranslateClamped(rectX, rectY, rectW, rectH, dx, dy, boundX, boundY, boundW, boundH);

        var minDim = Math.Max(1, minSize);
        var maxRight = boundX + Math.Max(minDim, boundW);
        var maxBottom = boundY + Math.Max(minDim, boundH);
        var left = rectX;
        var top = rectY;
        var right = rectX + Math.Max(minDim, rectW);
        var bottom = rectY + Math.Max(minDim, rectH);

        switch (zone)
        {
            case SelectionResizeZone.TopLeft:
                left = Math.Clamp(rectX + dx, boundX, right - minDim);
                top = Math.Clamp(rectY + dy, boundY, bottom - minDim);
                break;
            case SelectionResizeZone.TopRight:
                right = Math.Clamp(rectX + rectW + dx, left + minDim, maxRight);
                top = Math.Clamp(rectY + dy, boundY, bottom - minDim);
                break;
            case SelectionResizeZone.BottomLeft:
                left = Math.Clamp(rectX + dx, boundX, right - minDim);
                bottom = Math.Clamp(rectY + rectH + dy, top + minDim, maxBottom);
                break;
            case SelectionResizeZone.BottomRight:
                right = Math.Clamp(rectX + rectW + dx, left + minDim, maxRight);
                bottom = Math.Clamp(rectY + rectH + dy, top + minDim, maxBottom);
                break;
            case SelectionResizeZone.Top:
                top = Math.Clamp(rectY + dy, boundY, bottom - minDim);
                break;
            case SelectionResizeZone.Bottom:
                bottom = Math.Clamp(rectY + rectH + dy, top + minDim, maxBottom);
                break;
            case SelectionResizeZone.Left:
                left = Math.Clamp(rectX + dx, boundX, right - minDim);
                break;
            case SelectionResizeZone.Right:
                right = Math.Clamp(rectX + rectW + dx, left + minDim, maxRight);
                break;
        }
        return (left, top, Math.Max(minDim, right - left), Math.Max(minDim, bottom - top));
    }
}
