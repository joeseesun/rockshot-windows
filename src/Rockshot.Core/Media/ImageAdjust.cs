/**
 * [INPUT]: 无外部依赖（逐像素运算）
 * [OUTPUT]: FilterPreset、ImageAdjustments（亮度、对比度、饱和度、色温、暗角、滤镜预设）、ImageAdjust.Apply（就地改 BGRA 像素）
 * [POS]: 标注编辑器「调整」面板的像素算法。滤镜名与 macOS 版 ImageFilterPreset 对应的子集一致；
 *        mac 用 Core Image，这里用查表与线性混合近似，方向与强度一致即可。恒等参数不改任何像素。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Media;

public enum FilterPreset { None, Vivid, Warm, Cool, Dramatic, Mono, Noir, Sepia, Fade }

/// <summary>滑块值：亮度、对比度、饱和度、色温在 −100…100，暗角在 0…100。</summary>
public sealed record ImageAdjustments(
    double Brightness = 0, double Contrast = 0, double Saturation = 0, double Temperature = 0, double Vignette = 0,
    FilterPreset Preset = FilterPreset.None)
{
    public static readonly ImageAdjustments Identity = new();
    public bool IsIdentity => this == Identity;
}

public static class ImageAdjust
{
    /// <summary>就地处理 BGRA（预乘或非预乘均可：只动颜色，不动 alpha）。</summary>
    public static void Apply(byte[] bgra, int width, int height, ImageAdjustments a)
    {
        if (a.IsIdentity) return;
        var p = Resolve(a);
        var lut = ToneCurve(p.Brightness, p.Contrast, p.Fade);
        var sat = 1 + p.Saturation / 100;
        var warm = p.Temperature / 100 * 28;
        var cx = (width - 1) / 2.0;
        var cy = (height - 1) / 2.0;
        var maxDist = Math.Sqrt(cx * cx + cy * cy);
        var vignette = p.Vignette / 100 * 0.6;

        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            double b = lut[bgra[i]], g = lut[bgra[i + 1]], r = lut[bgra[i + 2]];
            var luma = 0.299 * r + 0.587 * g + 0.114 * b;
            r = luma + (r - luma) * sat;
            g = luma + (g - luma) * sat;
            b = luma + (b - luma) * sat;
            r += warm;
            b -= warm;
            if (p.Sepia)
            {
                var l = 0.299 * r + 0.587 * g + 0.114 * b;
                (r, g, b) = (l * 1.07 + 18, l * 0.95 + 6, l * 0.78);
            }
            if (vignette > 0)
            {
                var d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / maxDist;
                var k = 1 - vignette * Math.Pow(Math.Max(0, d - 0.35) / 0.65, 2);
                r *= k; g *= k; b *= k;
            }
            bgra[i] = Clamp(b);
            bgra[i + 1] = Clamp(g);
            bgra[i + 2] = Clamp(r);
        }
    }

    private static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);

    /// <summary>预设叠加到滑块上之后的实际参数。</summary>
    private sealed record Params(double Brightness, double Contrast, double Saturation, double Temperature, double Vignette, double Fade, bool Sepia);

    private static Params Resolve(ImageAdjustments a)
    {
        var p = new Params(a.Brightness, a.Contrast, a.Saturation, a.Temperature, a.Vignette, 0, false);
        return a.Preset switch
        {
            FilterPreset.Vivid => p with { Saturation = p.Saturation + 35, Contrast = p.Contrast + 12 },
            FilterPreset.Warm => p with { Temperature = p.Temperature + 40, Saturation = p.Saturation + 8 },
            FilterPreset.Cool => p with { Temperature = p.Temperature - 40 },
            FilterPreset.Dramatic => p with { Contrast = p.Contrast + 35, Saturation = p.Saturation - 15, Vignette = Math.Max(p.Vignette, 45) },
            FilterPreset.Mono => p with { Saturation = -100 },
            FilterPreset.Noir => p with { Saturation = -100, Contrast = p.Contrast + 40, Vignette = Math.Max(p.Vignette, 35) },
            FilterPreset.Sepia => p with { Saturation = -100, Sepia = true },
            FilterPreset.Fade => p with { Contrast = p.Contrast - 20, Saturation = p.Saturation - 20, Fade = 28 },
            _ => p,
        };
    }

    /// <summary>亮度平移、对比度绕 128 拉伸、褪色抬黑位，合成一张 256 项查找表。</summary>
    private static double[] ToneCurve(double brightness, double contrast, double fade)
    {
        var lut = new double[256];
        var c = Math.Clamp(contrast, -100, 100) / 100;
        var factor = c >= 0 ? 1 + c * 1.5 : 1 + c * 0.8;
        var shift = Math.Clamp(brightness, -100, 100) / 100 * 90;
        for (var v = 0; v < 256; v++)
        {
            var t = (v - 128) * factor + 128 + shift;
            if (fade > 0) t = fade + t * (255 - fade) / 255;
            lut[v] = t;
        }
        return lut;
    }
}
