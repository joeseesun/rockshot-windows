/**
 * [INPUT]: 依赖 Windows.Media.Ocr（系统自带、离线）、ZXing.Net（二维码）、Rockshot.Core.Text.OcrText、Rockshot.Core.Ocr.OcrLayout
 * [OUTPUT]: OcrService（RecognizeAsync 纯文字、RecognizeLinesAsync 带单词框的行、DecodeQr 读二维码、IsAvailable）
 * [POS]: 识别文字截图、表格/代码还原、自动打码、剪贴图片索引与截图索引共用的唯一 OCR 出口。
 *        识别语言取用户配置的系统语言；Windows OCR 对中日韩按字分词，这里去掉字间空格。
 *        识别前可能放大或缩小图片；RecognizeLinesAsync 把单词框换算回原图像素再交给 Core。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Text;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using ZXing;
using ZXing.Common;

namespace Rockshot.App.Ocr;

internal static class OcrService
{
    private static OcrEngine? engine;
    private static bool initialized;

    private static OcrEngine? Engine
    {
        get
        {
            if (initialized) return engine;
            initialized = true;
            try
            {
                engine = OcrEngine.TryCreateFromUserProfileLanguages()
                         ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e is not null);
                Log.Info($"OCR engine: {engine?.RecognizerLanguage.LanguageTag ?? "none"}");
            }
            catch (Exception e)
            {
                Log.Error("OCR engine init failed", e);
            }
            return engine;
        }
    }

    public static bool IsAvailable => Engine is not null;

    public static async Task<string> RecognizeAsync(BitmapSource image)
    {
        var lines = await RecognizeLinesAsync(image);
        return OcrText.JoinLines(lines.Select(l => l.Text));
    }

    /// <summary>识别结果按行返回，单词框为原图像素坐标（左上原点）。引擎不可用时返回空列表。</summary>
    public static async Task<IReadOnlyList<Core.Ocr.OcrLine>> RecognizeLinesAsync(BitmapSource image)
    {
        var ocr = Engine;
        if (ocr is null) return [];
        var started = Environment.TickCount64;
        // 太小的字识别率低：短边不足 600 时放大到 2 倍
        BitmapSource source = image;
        if (Math.Min(image.PixelWidth, image.PixelHeight) < 600 && Math.Max(image.PixelWidth, image.PixelHeight) * 2 <= OcrEngine.MaxImageDimension)
            source = new TransformedBitmap(image, new ScaleTransform(2, 2));
        if (Math.Max(source.PixelWidth, source.PixelHeight) > OcrEngine.MaxImageDimension)
        {
            var s = (double)OcrEngine.MaxImageDimension / Math.Max(source.PixelWidth, source.PixelHeight);
            source = new TransformedBitmap(source, new ScaleTransform(s, s));
        }
        var scale = (double)image.PixelWidth / source.PixelWidth;
        using var bitmap = ToSoftwareBitmap(source, BitmapPixelFormat.Bgra8);
        var result = await ocr.RecognizeAsync(bitmap);
        var lines = result.Lines
            .Select(l => new Core.Ocr.OcrLine(l.Words
                .Select(w => new Core.Ocr.OcrWord(w.Text, new Core.Ocr.OcrBox(w.BoundingRect.X * scale, w.BoundingRect.Y * scale, w.BoundingRect.Width * scale, w.BoundingRect.Height * scale)))
                .ToList()))
            .Where(l => l.Words.Count > 0)
            .ToList();
        Log.Info($"OCR done lines={lines.Count} duration_ms={Environment.TickCount64 - started}");
        return lines;
    }

    /// <summary>WPF 位图转 WinRT SoftwareBitmap。人脸检测也用它。</summary>
    public static SoftwareBitmap ToSoftwareBitmap(BitmapSource source, BitmapPixelFormat format)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        using var writer = new DataWriter();
        writer.WriteBytes(pixels);
        var bitmap = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8, bgra.PixelWidth, bgra.PixelHeight, BitmapAlphaMode.Premultiplied);
        if (format == BitmapPixelFormat.Bgra8) return bitmap;
        var converted = SoftwareBitmap.Convert(bitmap, format);
        bitmap.Dispose();
        return converted;
    }

    /// <summary>读图中全部二维码/条码；没有返回空列表。</summary>
    public static IReadOnlyList<string> DecodeQr(BitmapSource image)
    {
        try
        {
            var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var stride = bgra.PixelWidth * 4;
            var pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            var source = new RGBLuminanceSource(pixels, bgra.PixelWidth, bgra.PixelHeight, RGBLuminanceSource.BitmapFormat.BGRA32);
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = true,
                Options = new DecodingOptions { TryHarder = true, TryInverted = true, PossibleFormats = [BarcodeFormat.QR_CODE, BarcodeFormat.DATA_MATRIX, BarcodeFormat.AZTEC] },
            };
            var results = reader.DecodeMultiple(source);
            return results?.Select(r => r.Text).Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList() ?? [];
        }
        catch (Exception e)
        {
            Log.Warn($"QR decode failed: {e.Message}");
            return [];
        }
    }
}
