/**
 * [INPUT]: 依赖 Windows.Media.Ocr（系统自带、离线）、ZXing.Net（二维码）、Rockshot.Core.Text.OcrText、Rockshot.Core.Ocr.OcrLayout
 * [OUTPUT]: OcrService（RecognizeAsync 纯文字、RecognizeLinesAsync 带单词框的行、DecodeQr / DecodeQrAsync 读二维码、EnsureThreadSafe、IsAvailable）
 * [POS]: 识别文字截图、表格/代码还原、自动打码、剪贴图片索引与截图索引共用的唯一 OCR 出口。
 *        识别语言取用户配置的系统语言；Windows OCR 对中日韩按字分词，这里去掉字间空格。
 *        位图缩放、像素拷贝与 ZXing 多遍二维码解码均在后台线程池执行，避免阻塞 WPF UI 线程。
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
        var safe = EnsureThreadSafe(image);
        var started = Environment.TickCount64;
        return await Task.Run(async () =>
        {
            // 太小的字识别率低：短边不足 600 时放大到 2 倍
            BitmapSource source = safe;
            if (Math.Min(safe.PixelWidth, safe.PixelHeight) < 600 && Math.Max(safe.PixelWidth, safe.PixelHeight) * 2 <= OcrEngine.MaxImageDimension)
            {
                var up = new TransformedBitmap(safe, new ScaleTransform(2, 2));
                up.Freeze();
                source = up;
            }
            if (Math.Max(source.PixelWidth, source.PixelHeight) > OcrEngine.MaxImageDimension)
            {
                var s = (double)OcrEngine.MaxImageDimension / Math.Max(source.PixelWidth, source.PixelHeight);
                var down = new TransformedBitmap(source, new ScaleTransform(s, s));
                down.Freeze();
                source = down;
            }
            var scale = (double)safe.PixelWidth / source.PixelWidth;
            using var bitmap = ToSoftwareBitmap(source, BitmapPixelFormat.Bgra8);
            var result = await ocr.RecognizeAsync(bitmap);
            var lines = result.Lines
                .Select(l => new Core.Ocr.OcrLine(l.Words
                    .Select(w => new Core.Ocr.OcrWord(w.Text, new Core.Ocr.OcrBox(w.BoundingRect.X * scale, w.BoundingRect.Y * scale, w.BoundingRect.Width * scale, w.BoundingRect.Height * scale)))
                    .ToList()))
                .Where(l => l.Words.Count > 0)
                .ToList();
            Log.Info($"OCR done lines={lines.Count} duration_ms={Environment.TickCount64 - started}");
            return (IReadOnlyList<Core.Ocr.OcrLine>)lines;
        });
    }

    /// <summary>确保位图已冻结，可安全跨线程交给后台线程池缩放与拷贝像素。</summary>
    internal static BitmapSource EnsureThreadSafe(BitmapSource image)
    {
        if (image.IsFrozen) return image;
        if (image.CanFreeze)
        {
            image.Freeze();
            return image;
        }
        var copy = new WriteableBitmap(image);
        copy.Freeze();
        return copy;
    }

    /// <summary>WPF 位图转 WinRT SoftwareBitmap。人脸检测也用它。</summary>
    public static SoftwareBitmap ToSoftwareBitmap(BitmapSource source, BitmapPixelFormat format)
    {
        var bgra = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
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

    /// <summary>在后台线程读图中全部二维码/条码，不阻塞 UI 渲染。</summary>
    public static Task<IReadOnlyList<string>> DecodeQrAsync(BitmapSource image)
    {
        var safe = EnsureThreadSafe(image);
        return Task.Run(() => DecodeQrCore(safe));
    }

    /// <summary>读图中全部二维码/条码；没有返回空列表。</summary>
    public static IReadOnlyList<string> DecodeQr(BitmapSource image) => DecodeQrCore(image);

    private static IReadOnlyList<string> DecodeQrCore(BitmapSource image)
    {
        try
        {
            var bgra = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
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
