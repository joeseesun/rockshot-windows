/**
 * [INPUT]: 依赖 Windows.Media.FaceAnalysis.FaceDetector（系统自带、离线）、Ocr/OcrService.ToSoftwareBitmap、Rockshot.Core.Ocr.OcrBox
 * [OUTPUT]: FaceService.DetectAsync（人脸框，原图像素坐标）
 * [POS]: 自动打码的人脸来源。macOS 用 Vision，这里用系统 FaceDetector；它只认 Gray8/Nv12，大图先缩小再换算回原图。
 *        检测框的外扩规则在 Core 的 SensitiveRegions.FromFaces，不在这里。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Ocr;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;

namespace Rockshot.App.Ocr;

internal static class FaceService
{
    /// <summary>检测前把长边限制在这个像素数内，避免大截图耗时过长。</summary>
    private const int MaxSide = 2400;

    public static async Task<IReadOnlyList<OcrBox>> DetectAsync(BitmapSource image)
    {
        try
        {
            if (!FaceDetector.IsSupported) return [];
            var safe = OcrService.EnsureThreadSafe(image);
            return await Task.Run(async () =>
            {
                var detector = await FaceDetector.CreateAsync();
                var longest = Math.Max(safe.PixelWidth, safe.PixelHeight);
                var scale = longest > MaxSide ? (double)MaxSide / longest : 1;
                BitmapSource source = safe;
                if (scale < 1)
                {
                    var down = new TransformedBitmap(safe, new ScaleTransform(scale, scale));
                    down.Freeze();
                    source = down;
                }
                var factor = (double)safe.PixelWidth / source.PixelWidth;
                using var bitmap = OcrService.ToSoftwareBitmap(source, BitmapPixelFormat.Gray8);
                var faces = await detector.DetectFacesAsync(bitmap);
                Log.Info($"Face detection found={faces.Count}");
                return (IReadOnlyList<OcrBox>)faces
                    .Select(f => new OcrBox(f.FaceBox.X * factor, f.FaceBox.Y * factor, f.FaceBox.Width * factor, f.FaceBox.Height * factor))
                    .ToList();
            });
        }
        catch (Exception e)
        {
            Log.Warn($"Face detection failed: {e.Message}");
            return [];
        }
    }
}
