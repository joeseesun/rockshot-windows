/**
 * [INPUT]: 依赖 Capture/ScrollStitcher.PixelFrame
 * [OUTPUT]: FrameScaler.Downscale（按面积平均缩小 BGRA 帧）
 * [POS]: GIF 录屏的缩放步骤：录屏区域大于 960 时先缩小再量化。面积平均比最近邻清晰，文字不会断笔。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Capture;

namespace Rockshot.Core.Media;

public static class FrameScaler
{
    public static PixelFrame Downscale(PixelFrame src, int width, int height)
    {
        if (width >= src.Width && height >= src.Height) return src;
        var dst = new byte[width * height * 4];
        var sx = (double)src.Width / width;
        var sy = (double)src.Height / height;
        for (var y = 0; y < height; y++)
        {
            int y0 = (int)(y * sy), y1 = Math.Max(y0 + 1, (int)((y + 1) * sy));
            for (var x = 0; x < width; x++)
            {
                int x0 = (int)(x * sx), x1 = Math.Max(x0 + 1, (int)((x + 1) * sx));
                int b = 0, g = 0, r = 0, n = 0;
                for (var yy = y0; yy < y1 && yy < src.Height; yy++)
                {
                    var row = yy * src.Width * 4;
                    for (var xx = x0; xx < x1 && xx < src.Width; xx++)
                    {
                        var i = row + xx * 4;
                        b += src.Bgra[i]; g += src.Bgra[i + 1]; r += src.Bgra[i + 2]; n++;
                    }
                }
                var o = (y * width + x) * 4;
                dst[o] = (byte)(b / n); dst[o + 1] = (byte)(g / n); dst[o + 2] = (byte)(r / n); dst[o + 3] = 255;
            }
        }
        return new PixelFrame(width, height, dst);
    }
}
