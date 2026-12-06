/**
 * [INPUT]: 依赖 Composer/ComposerWindow 与 ComposerRenderer、Annotate/MockupWindow、Annotate/AnnotateWindow、Rockshot.Core（Composer、Media）
 * [OUTPUT]: SelfTest 的拼图工作室、Mockup、图片调整三项检查
 * [POS]: SelfTest 的分部文件，按功能拆出，主文件不超过 800 行。截图与出图写到自检目录，人工看 CI artifact。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Annotate;
using Rockshot.App.Composer;
using Rockshot.Core.Composer;
using Rockshot.Core.Media;

namespace Rockshot.App.Diagnostics;

internal sealed partial class SelfTest
{
    /// <summary>拼接 → 一大两小 → 长图切片，各截一次窗口、存一张出图；切片要求切线全落在行间空白。</summary>
    private async Task<string> ComposerAsync()
    {
        var w = ComposerWindow.Open(ComposerMode.Stitch, []);
        w.AddImages([("one.png", SampleImage(800, 500, "One")), ("two.png", SampleImage(500, 500, "Two")), ("three.png", SampleImage(600, 400, "Three"))]);
        await Idle(300);
        SaveWindow(w, "composer-stitch");
        var stitch = w.Output ?? throw new InvalidOperationException("no stitch output");
        Save(stitch, "composer-stitch-output");

        w.SetMode(ComposerMode.Bento);
        await Idle(300);
        SaveWindow(w, "composer-bento");
        var bento = w.Output ?? throw new InvalidOperationException("no bento output");
        Save(bento, "composer-bento-output");
        w.Close();

        var page = LongPage(900, 4200);
        var s = ComposerWindow.Open(ComposerMode.Slicer, []);
        s.AddImages([("long.png", page)]);
        await Idle(300);
        SaveWindow(s, "composer-slicer");
        if (s.Pages.Count < 3) throw new InvalidOperationException($"only {s.Pages.Count} pages");
        Save(s.Pages[0], "composer-slicer-page1");
        s.Close();

        // 不加框时逐页拼回原高，切线都在空白行（每 48 行里前 26 行是字）
        var (luma, width) = ComposerRenderer.LumaRows(page);
        var plan = SmartSlicer.Plan(SmartSlicer.RowEnergy(luma, width, page.PixelHeight), page.PixelWidth, SliceAspect.Portrait3x4);
        var bad = plan.Cuts.Where(c => c % 48 < 26 + 2).ToList();
        if (bad.Count > 0) throw new InvalidOperationException($"cuts through text: {string.Join(",", bad)}");
        return $"stitch {stitch.PixelWidth}x{stitch.PixelHeight}, bento {bento.PixelWidth}x{bento.PixelHeight}, slicer {s.Pages.Count} pages, cuts {string.Join(",", plan.Cuts)}";
    }

    private async Task<string> MockupAsync()
    {
        var image = SampleImage(1200, 760, "Mockup");
        var w = MockupWindow.Open(image);
        w.UsePreset("isometricLeft");
        await Idle(400);
        SaveWindow(w, "mockup");
        var output = w.Output ?? throw new InvalidOperationException("no mockup output");
        Save(output, "mockup-output");
        Save(MockupRenderer.Render(image, MockupPreset.All.Single(p => p.Key == "dramatic"), 3), "mockup-dramatic");
        w.Close();
        return $"{output.PixelWidth}x{output.PixelHeight}";
    }

    /// <summary>暖色滤镜 + 暗角导出，并确认撤销能回到原图。</summary>
    private async Task<string> AdjustAsync()
    {
        var w = AnnotateWindow.Open(SampleImage(900, 560, "Adjust"), null);
        w.Canvas.SetAdjustments(new ImageAdjustments(Contrast: 20, Vignette: 60, Preset: FilterPreset.Warm));
        await Idle(300);
        Save(w.RenderForTest(), "annotate-adjust");
        w.Canvas.Undo();
        if (!w.Canvas.Document.Adjustments.IsIdentity) throw new InvalidOperationException("undo did not restore");
        w.MarkClean();
        w.Close();
        return "warm + vignette";
    }

    /// <summary>长页面：每 48 行一行「文字」（26 行深色块）+ 22 行空白。</summary>
    private static BitmapSource LongPage(int width, int height)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            var ink = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));
            var rng = new Random(3);
            for (var y = 0; y + 26 <= height; y += 48)
            for (var x = 40; x < width - 60;)
            {
                var word = rng.Next(30, 120);
                dc.DrawRectangle(ink, null, new Rect(x, y + 4, word, 18));
                x += word + 14;
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
