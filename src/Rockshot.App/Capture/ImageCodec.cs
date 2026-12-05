/**
 * [INPUT]: 依赖 WPF 编码器（PNG/JPEG）、SkiaSharp（WebP）、Rockshot.Core.Config.ImageFormat
 * [OUTPUT]: ImageCodec（Encode / Extension / Load / Thumbnail / FormatFor）
 * [POS]: 图片编解码的唯一入口。截图保存、标注导出、剪贴缩略图与剪贴板 PNG 都走这里。
 *        JPEG 先压成不透明再编码；有损格式质量 0.9，与 macOS 一致。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.Core.Config;
using SkiaSharp;

namespace Rockshot.App.Capture;

internal static class ImageCodec
{
    public const int LossyQuality = 90;

    public static string Extension(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => "jpg",
        ImageFormat.Webp => "webp",
        _ => "png",
    };

    public static ImageFormat FormatFor(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => ImageFormat.Jpeg,
        ".webp" => ImageFormat.Webp,
        _ => ImageFormat.Png,
    };

    public static byte[] Encode(BitmapSource image, ImageFormat format)
    {
        if (format == ImageFormat.Webp) return EncodeWebp(image);
        BitmapEncoder encoder = format == ImageFormat.Jpeg
            ? new JpegBitmapEncoder { QualityLevel = LossyQuality }
            : new PngBitmapEncoder();
        var source = format == ImageFormat.Jpeg ? Flatten(image) : image;
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static byte[] EncodePng(BitmapSource image) => Encode(image, ImageFormat.Png);

    private static byte[] EncodeWebp(BitmapSource image)
    {
        var bgra = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        var info = new SKImageInfo(bgra.PixelWidth, bgra.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        using var data = bitmap.Encode(SKEncodedImageFormat.Webp, LossyQuality);
        return data.ToArray();
    }

    /// <summary>白底合成，去掉 alpha。</summary>
    private static BitmapSource Flatten(BitmapSource image)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, image.PixelWidth, image.PixelHeight));
            dc.DrawImage(image, new Rect(0, 0, image.PixelWidth, image.PixelHeight));
        }
        var rtb = new RenderTargetBitmap(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        return new FormatConvertedBitmap(rtb, PixelFormats.Bgr24, null, 0);
    }

    /// <summary>读文件为 96 DPI 的 Bgra32 位图，不锁文件。WebP 走 SkiaSharp。</summary>
    public static BitmapSource Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Decode(bytes);
    }

    public static BitmapSource Decode(byte[] bytes)
    {
        BitmapSource decoded;
        if (IsWebp(bytes))
        {
            using var sk = SKBitmap.Decode(bytes) ?? throw new InvalidDataException("Unreadable WebP");
            using var converted = sk.Copy(SKColorType.Bgra8888);
            var px = new byte[converted.RowBytes * converted.Height];
            System.Runtime.InteropServices.Marshal.Copy(converted.GetPixels(), px, 0, px.Length);
            decoded = BitmapSource.Create(converted.Width, converted.Height, 96, 96, PixelFormats.Bgra32, null, px, converted.RowBytes);
        }
        else
        {
            using var ms = new MemoryStream(bytes);
            var frame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            decoded = frame;
        }
        return Normalize(decoded);
    }

    /// <summary>统一成 96 DPI Bgra32：标注画布按像素坐标工作，DPI 不同会被 WPF 缩放。</summary>
    public static BitmapSource Normalize(BitmapSource source)
    {
        var bgra = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        var result = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    /// <summary>长边不超过 maxSide 的 PNG 缩略图；本来就小则原样编码。</summary>
    public static byte[] Thumbnail(BitmapSource image, int maxSide = 480)
    {
        var scale = Math.Min(1.0, (double)maxSide / Math.Max(image.PixelWidth, image.PixelHeight));
        BitmapSource scaled = scale >= 1 ? image : new TransformedBitmap(image, new ScaleTransform(scale, scale));
        return EncodePng(scaled);
    }

    /// <summary>从文件读缩略图，解码时就缩小，避免整张 5K 图进内存。</summary>
    public static BitmapSource? LoadThumbnail(string path, int decodeWidth)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (IsWebp(bytes))
            {
                var full = Decode(bytes);
                var s = Math.Min(1.0, (double)decodeWidth / full.PixelWidth);
                var t = new TransformedBitmap(full, new ScaleTransform(s, s));
                t.Freeze();
                return t;
            }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or InvalidDataException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static bool IsWebp(byte[] b) =>
        b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P';
}
