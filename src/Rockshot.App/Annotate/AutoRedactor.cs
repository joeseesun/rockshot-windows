/**
 * [INPUT]: 依赖 Ocr/OcrService.RecognizeLinesAsync、Ocr/FaceService、Rockshot.Core.Privacy.SensitiveRegions、Annotate/AnnotateCanvas
 * [OUTPUT]: AutoRedactor.ApplyAsync（识别并加模糊框，返回新增数量）
 * [POS]: 标注窗口「自动打码」按钮的执行者。识别在原图上进行；结果一次 Commit，撤销一步全部还原。
 *        已被模糊框完全盖住的区域跳过，重复点击不会叠加。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using Rockshot.App.Ocr;
using Rockshot.Core.Privacy;

namespace Rockshot.App.Annotate;

internal static class AutoRedactor
{
    public static async Task<int> ApplyAsync(AnnotateCanvas canvas, RedactionTarget target)
    {
        var image = canvas.Document.Base;
        double width = image.PixelWidth, height = image.PixelHeight;
        var regions = new List<RedactionRegion>();
        if (target.HasFlag(RedactionTarget.Text))
            regions.AddRange(SensitiveRegions.FromText(await OcrService.RecognizeLinesAsync(image), width, height));
        if (target.HasFlag(RedactionTarget.Faces))
            regions.AddRange(SensitiveRegions.FromFaces(await FaceService.DetectAsync(image), width, height));

        var existing = canvas.Document.Items.OfType<BoxAnnotation>().Where(b => b.Kind == BoxKind.Blur).Select(b => b.Rect).ToList();
        var added = SensitiveRegions.Merge(regions)
            .Select(r => new Rect(r.Box.X, r.Box.Y, r.Box.Width, r.Box.Height))
            .Where(r => !existing.Any(e => e.Contains(r)))
            .ToList();
        if (added.Count == 0) return 0;
        canvas.Commit(() =>
        {
            foreach (var rect in added) canvas.Document.Items.Add(new BoxAnnotation { Kind = BoxKind.Blur, Rect = rect });
        });
        return added.Count;
    }
}
