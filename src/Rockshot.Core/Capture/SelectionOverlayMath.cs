/**
 * [INPUT]: 无外部依赖（纯颜色格式化与选区平移夹紧规则）
 * [OUTPUT]: SelectionOverlayMath（FormatColor、TranslateClamped）
 * [POS]: 区域截图覆盖层的高级快捷键规则：X 切换 HEX/RGB 格式、C 复制当前像素色、Space 拖动平移选区并严守显示器边界。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Capture;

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
}
