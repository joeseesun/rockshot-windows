/**
 * [INPUT]: 依赖 Config/RockshotConfig（RecordingQuality）
 * [OUTPUT]: RecordingMath（Bitrate 码率、EvenSize 偶数尺寸、H264OutputSize 软硬编安全尺寸夹紧、GifSize 缩放尺寸、GifFps、FormatElapsed）
 * [POS]: 录屏的数值规则，与 macOS 版 VideoQuality 同一套公式：码率 = 宽 × 高 × 帧率 × 每像素比特，再夹到上下限。
 *        H.264 要求宽高为偶数且不小于 64×64，微软软编上限 2048×2048；GIF 长边限制 960、帧率不超过 15，控制体积。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;

namespace Rockshot.Core.Media;

public static class RecordingMath
{
    public const int GifMaxSide = 960;
    public const int GifMaxFps = 15;
    public const int H264MinSide = 64;
    public const int SoftwareH264MaxSide = 2048;

    public static uint Bitrate(int width, int height, int fps, RecordingQuality quality)
    {
        var (bpp, min, max) = quality switch
        {
            RecordingQuality.High => (0.20, 2_500_000, 60_000_000),
            RecordingQuality.Medium => (0.13, 1_600_000, 35_000_000),
            _ => (0.08, 1_000_000, 20_000_000),
        };
        return (uint)Math.Clamp(width * (double)height * fps * bpp, min, max);
    }

    /// <summary>向下取偶数，最小 2。</summary>
    public static (int Width, int Height) EvenSize(int width, int height) => (Math.Max(2, width & ~1), Math.Max(2, height & ~1));

    /// <summary>
    /// 计算 H.264 MFT 安全的偶数输出尺寸：硬/软 MFT 均拒绝小于 64×64；
    /// 微软软编 CMSH264EncoderMFT 上限 2048×2048，软编回退时按长边等比缩放到 ≤ 2048。
    /// </summary>
    public static (int Width, int Height) H264OutputSize(int width, int height, bool softwareEncoder)
    {
        var w = Math.Max(2, width);
        var h = Math.Max(2, height);
        if (softwareEncoder && Math.Max(w, h) > SoftwareH264MaxSide)
        {
            var scale = (double)SoftwareH264MaxSide / Math.Max(w, h);
            var scaledW = 2 * (int)Math.Round(w * scale / 2.0, MidpointRounding.AwayFromZero);
            var scaledH = 2 * (int)Math.Round(h * scale / 2.0, MidpointRounding.AwayFromZero);
            return (
                Math.Clamp(scaledW, H264MinSide, SoftwareH264MaxSide),
                Math.Clamp(scaledH, H264MinSide, SoftwareH264MaxSide));
        }
        return (Math.Max(H264MinSide, w & ~1), Math.Max(H264MinSide, h & ~1));
    }

    public static (int Width, int Height) GifSize(int width, int height)
    {
        var longest = Math.Max(width, height);
        if (longest <= GifMaxSide) return (width, height);
        var scale = (double)GifMaxSide / longest;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    public static int GifFps(int fps) => Math.Clamp(fps, 5, GifMaxFps);

    /// <summary>计时显示：不到一小时 mm:ss，否则 h:mm:ss。</summary>
    public static string FormatElapsed(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
}
