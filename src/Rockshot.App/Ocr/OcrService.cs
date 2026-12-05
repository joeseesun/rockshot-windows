/**
 * [INPUT]: 依赖 Windows.Media.Ocr（系统自带、离线）、ZXing.Net（二维码）、Rockshot.Core.Text.OcrText
 * [OUTPUT]: OcrService（RecognizeAsync 识别文字、DecodeQr 读二维码、IsAvailable）
 * [POS]: 识别文字截图、剪贴图片索引与截图索引共用的唯一 OCR 出口。
 *        识别语言取用户配置的系统语言；Windows OCR 对中日韩按字分词，这里去掉字间空格。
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
        var ocr = Engine;
        if (ocr is null) return "";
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
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);

        using var writer = new DataWriter();
        writer.WriteBytes(pixels);
        var buffer = writer.DetachBuffer();
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, bgra.PixelWidth, bgra.PixelHeight, BitmapAlphaMode.Premultiplied);
        var result = await ocr.RecognizeAsync(bitmap);
        var text = OcrText.JoinLines(result.Lines.Select(l => l.Text));
        Log.Info($"OCR done chars={text.Length} duration_ms={Environment.TickCount64 - started}");
        return text;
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
