/**
 * [INPUT]: 依赖 Ocr/OcrService.RecognizeLinesAsync、Rockshot.Core.Annotate.InPlaceTextPatch、Rockshot.Core.Annotate.TextAnnotationRules、Annotate/AnnotateCanvas
 * [OUTPUT]: InPlaceTextService.RunAsync（在用户点选或框选区域识别文字、合成干净背景补丁并放入可编辑的替换 TextAnnotation，单步撤销）
 * [POS]: 「原位改字」的应用层执行者。先对 ROI 局部识别（未命中时回退整图），再调 Core 算法生成 Coons 背景补丁并估算原文字色/字号/粗细，
 *        一次 Commit 同时加入 PatchAnnotation + TextAnnotation，随后立刻打开内联文字编辑。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Ocr;
using Rockshot.Core.Annotate;
using Rockshot.Core.Ocr;

namespace Rockshot.App.Annotate;

internal static class InPlaceTextService
{
    public static async Task<bool> RunAsync(AnnotateCanvas canvas, Rect region)
    {
        if (!OcrService.IsAvailable) return false;

        var display = canvas.Document.DisplayBase;
        var imgW = display.PixelWidth;
        var imgH = display.PixelHeight;
        if (imgW <= 0 || imgH <= 0) return false;

        var isClick = region.Width < 8 && region.Height < 8;
        var padX = isClick ? 260 : 80;
        var padY = isClick ? 120 : 60;
        var roiX = Math.Clamp((int)Math.Floor(region.X) - padX, 0, imgW - 1);
        var roiY = Math.Clamp((int)Math.Floor(region.Y) - padY, 0, imgH - 1);
        var roiR = Math.Clamp((int)Math.Ceiling(region.Right) + padX, roiX + 1, imgW);
        var roiB = Math.Clamp((int)Math.Ceiling(region.Bottom) + padY, roiY + 1, imgH);
        var roiRect = new Int32Rect(roiX, roiY, roiR - roiX, roiB - roiY);

        var lines = await RecognizeInRoiAsync(display, roiRect);
        var match = InPlaceTextPatch.SelectOcrRegion(lines, region.X, region.Y, region.Width, region.Height);

        if (match is null && (roiRect.Width < imgW || roiRect.Height < imgH))
        {
            var fullLines = await OcrService.RecognizeLinesAsync(display);
            match = InPlaceTextPatch.SelectOcrRegion(fullLines, region.X, region.Y, region.Width, region.Height);
        }

        if (match is null) return false;

        var bgra = CopyBgra32(display);
        var patchX = Math.Clamp((int)Math.Floor(match.X) - 2, 0, imgW - 1);
        var patchY = Math.Clamp((int)Math.Floor(match.Y) - 2, 0, imgH - 1);
        var patchR = Math.Clamp((int)Math.Ceiling(match.X + match.Width) + 2, patchX + 1, imgW);
        var patchB = Math.Clamp((int)Math.Ceiling(match.Y + match.Height) + 2, patchY + 1, imgH);
        var patchW = patchR - patchX;
        var patchH = patchB - patchY;

        var cleanPixels = InPlaceTextPatch.SynthesizeCleanPatch(bgra, imgW, imgH, patchX, patchY, patchW, patchH);
        if (cleanPixels.Length == 0) return false;

        var style = InPlaceTextPatch.EstimateStyle(bgra, imgW, imgH, cleanPixels, patchX, patchY, patchW, patchH, match.AverageLineHeight);
        var patchBitmap = BitmapSource.Create(patchW, patchH, 96, 96, PixelFormats.Bgra32, null, cleanPixels, patchW * 4);
        patchBitmap.Freeze();

        var (labelPadX, labelPadY) = TextAnnotationRules.LabelPadding(style.FontSize, hasBackground: false);
        var patchItem = new PatchAnnotation
        {
            Rect = new Rect(patchX, patchY, patchW, patchH),
            Patch = patchBitmap,
        };
        var replacement = new TextAnnotation
        {
            Origin = new Point(Math.Max(0, match.X - labelPadX), Math.Max(0, match.Y - labelPadY)),
            Text = match.Text,
            FontSize = style.FontSize,
            FontFamilyName = canvas.CurrentFontFamily,
            Bold = style.Bold,
            Color = Color.FromRgb(style.R, style.G, style.B),
            Background = Colors.Transparent,
        };

        canvas.Commit(() =>
        {
            canvas.Document.Items.Add(patchItem);
            canvas.Document.Items.Add(replacement);
        });
        canvas.BeginTextEdit(replacement);
        return true;
    }

    private static async Task<IReadOnlyList<OcrLine>> RecognizeInRoiAsync(BitmapSource display, Int32Rect roiRect)
    {
        BitmapSource target = roiRect.X == 0 && roiRect.Y == 0
                              && roiRect.Width == display.PixelWidth && roiRect.Height == display.PixelHeight
            ? display
            : new CroppedBitmap(display, roiRect);
        var localLines = await OcrService.RecognizeLinesAsync(target);
        if (roiRect.X == 0 && roiRect.Y == 0) return localLines;

        return localLines.Select(l => new OcrLine(
            l.Words.Select(w => new OcrWord(
                w.Text,
                new OcrBox(w.Box.X + roiRect.X, w.Box.Y + roiRect.Y, w.Box.Width, w.Box.Height))).ToList())).ToList();
    }

    private static byte[] CopyBgra32(BitmapSource source)
    {
        var bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return pixels;
    }
}
