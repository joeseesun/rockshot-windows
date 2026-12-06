/**
 * [INPUT]: 依赖 Rockshot.Core.Composer（StitchLayout、BentoLayout、SmartSlicer、MockupPreset）、Rockshot.Core.Media.ImageAdjust
 * [OUTPUT]: ComposerTests
 * [POS]: 拼图工作室与图片调整的规则：条带等高等宽、Smart 选方向、六种版式不越界不重叠、
 *        合成长图的切线全落在空白行、调整的方向与恒等。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Composer;
using Rockshot.Core.Media;
using Xunit;

namespace Rockshot.Core.Tests;

public class ComposerTests
{
    [Fact]
    public void StitchMatchesFirstImage()
    {
        var (dir, rects, w, h) = StitchLayout.Layout([(800, 400), (400, 400), (300, 600)], StitchDirection.Horizontal, 10);
        Assert.Equal(StitchDirection.Horizontal, dir);
        Assert.All(rects, r => Assert.Equal(400, r.Height));
        Assert.Equal(200, rects[2].Width);
        Assert.Equal(800 + 400 + 200 + 20, w);
        Assert.Equal(400, h);

        var vertical = StitchLayout.Layout([(1000, 300), (500, 500)], StitchDirection.Vertical, 0);
        Assert.Equal(1000, vertical.Rects[1].Width);
        Assert.Equal(1300, vertical.Height);
    }

    [Fact]
    public void SmartPicksAspectNearLandscape()
    {
        Assert.Equal(StitchDirection.Vertical, StitchLayout.Resolve(StitchDirection.Smart, [(1600, 400), (1600, 400)], 0));
        Assert.Equal(StitchDirection.Horizontal, StitchLayout.Resolve(StitchDirection.Smart, [(400, 800), (400, 800)], 0));
    }

    [Fact]
    public void BentoLayoutsStayInsideCanvas()
    {
        foreach (var kind in Enum.GetValues<BentoKind>())
        {
            var (lo, hi) = BentoLayout.SupportedCounts(kind);
            for (var n = lo; n <= hi; n++)
            {
                var plan = BentoLayout.Layout(kind, Enumerable.Repeat((1440.0, 900.0), n).ToList(), new BentoStyle())!;
                Assert.Equal(n, plan.Cells.Count);
                foreach (var c in plan.Cells)
                {
                    Assert.True(c.Clip.X >= 0 && c.Clip.Y >= 0 && c.Clip.Right <= plan.Width + 0.5 && c.Clip.Bottom <= plan.Height + 0.5, $"{kind} {c}");
                    Assert.True(c.Clip.Width > 0 && c.Clip.Height > 0);
                }
                for (var i = 0; i < n; i++)
                for (var j = i + 1; j < n; j++)
                {
                    var (a, b) = (plan.Cells[i].Clip, plan.Cells[j].Clip);
                    Assert.False(a.X < b.Right - 0.5 && b.X < a.Right - 0.5 && a.Y < b.Bottom - 0.5 && b.Y < a.Bottom - 0.5, $"{kind} overlap");
                }
            }
            Assert.Null(BentoLayout.Layout(kind, [(100, 100)], new BentoStyle()));
        }
        Assert.Equal("改版前", BentoLayout.Layout(BentoKind.BeforeAfterSplit, [(800, 600), (800, 600)], new BentoStyle())!.Cells[0].Badge);
        Assert.Equal(BentoKind.StepFlow, BentoLayout.Recommended(5));
        Assert.Equal(4, BentoLayout.Layout(BentoKind.StepFlow, Enumerable.Repeat((100.0, 100.0), 5).ToList(), new BentoStyle())!.Connectors.Count);
    }

    [Fact]
    public void AspectFillCoversCell()
    {
        var r = BentoLayout.AspectFill((1600, 900), new LayoutRect(10, 10, 400, 400));
        Assert.True(r.Width >= 400 && r.Height >= 400);
        Assert.Equal(210, r.X + r.Width / 2, 6);
    }

    [Fact]
    public void SlicerCutsOnlyThroughBlankRows()
    {
        // 1000 宽、8000 高的长图：每 60 行是 34 行「文字」+ 26 行空白
        const int w = 1000, h = 8000;
        var luma = new byte[w * h];
        var rng = new Random(7);
        for (var y = 0; y < h; y++)
        {
            var text = y % 60 < 34;
            for (var x = 0; x < w; x++) luma[y * w + x] = (byte)(text && x % 9 < 5 ? rng.Next(0, 90) : 250);
        }
        var energy = SmartSlicer.RowEnergy(luma, w, h);
        var plan = SmartSlicer.Plan(energy, w, SliceAspect.Portrait3x4);
        Assert.Equal(SmartSlicer.BestPageCount(h, SmartSlicer.TargetPageHeight(w, SliceAspect.Portrait3x4, 0)), plan.PageCount);
        Assert.True(plan.PageCount >= 5);
        Assert.All(plan.Cuts, c => Assert.True(c % 60 >= 34, $"cut {c} goes through text"));
        Assert.Equal(h, plan.Ranges.Sum(r => r.End - r.Start));
        Assert.Single(SmartSlicer.Plan(new float[500], w, SliceAspect.Portrait3x4).Ranges);
    }

    [Fact]
    public void SlicerTargetFollowsPageFrame()
    {
        // 页宽 = 图宽 + 两侧留白；页高 = 页宽 / 比例；图片可用高度再减上下留白
        Assert.Equal(1000 / 0.75, SmartSlicer.TargetPageHeight(1000, SliceAspect.Portrait3x4, 0), 6);
        Assert.Equal(1140 / 0.75 - 140, SmartSlicer.TargetPageHeight(1000, SliceAspect.Portrait3x4, 0.07), 6);
        Assert.Equal(200, SmartSlicer.TargetPageHeight(1000, SliceAspect.Landscape16x9, 0.6), 6); // 低于图宽 20% 时取下限
    }

    [Fact]
    public void AdjustmentsMoveInTheRightDirection()
    {
        byte[] Pixel(byte b, byte g, byte r) => [b, g, r, 255];
        var px = Pixel(80, 120, 160);
        ImageAdjust.Apply(px, 1, 1, ImageAdjustments.Identity);
        Assert.Equal(Pixel(80, 120, 160), px);

        var bright = Pixel(80, 120, 160);
        ImageAdjust.Apply(bright, 1, 1, new ImageAdjustments(Brightness: 50));
        Assert.True(bright[0] > 80 && bright[1] > 120 && bright[2] > 160);

        var mono = Pixel(30, 160, 220);
        ImageAdjust.Apply(mono, 1, 1, new ImageAdjustments(Preset: FilterPreset.Mono));
        Assert.True(mono[0] == mono[1] && mono[1] == mono[2]);

        var warm = Pixel(128, 128, 128);
        ImageAdjust.Apply(warm, 1, 1, new ImageAdjustments(Temperature: 60));
        Assert.True(warm[2] > 128 && warm[0] < 128);
        Assert.Equal(255, warm[3]);
    }

    [Fact]
    public void MockupPresetsMatchMac()
    {
        Assert.Equal(8, MockupPreset.All.Count);
        Assert.Equal(-30, MockupPreset.All.Single(p => p.Key == "dramatic").RotationY);
        Assert.True(MockupPreset.All.Single(p => p.Key == "dramatic").FieldOfView > MockupPreset.All[0].FieldOfView);
    }
}
