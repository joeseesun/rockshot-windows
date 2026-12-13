/**
 * [INPUT]: 依赖 Rockshot.Core.Capture.ScrollStitcher
 * [OUTPUT]: 滚动拼接单测：带吸顶栏与底栏的合成长页面，按不等步长滚动，拼回的长图逐像素等于原页面
 * [POS]: 固定拼接算法的正确性；App 层的滚动与截帧只在 CI 自检里验证。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Capture;
using Xunit;

namespace Rockshot.Core.Tests;

public class ScrollStitcherTests
{
    private const int Width = 320, Viewport = 300, Header = 30, Footer = 20;

    /// <summary>每行内容由行号决定的伪随机色块，模拟有文字的页面。</summary>
    private static byte[] ContentRow(int y)
    {
        var row = new byte[Width * 4];
        var rng = new Random(y * 7919 + 13);
        for (var x = 0; x < Width; x += 8)
        {
            var v = (byte)(y % 23 == 0 ? 255 : rng.Next(40, 230));
            for (var k = x; k < Math.Min(Width, x + 8); k++)
            {
                row[k * 4] = v;
                row[k * 4 + 1] = (byte)(v / 2 + y % 50);
                row[k * 4 + 2] = (byte)(255 - v);
                row[k * 4 + 3] = 255;
            }
        }
        return row;
    }

    private static byte[] SolidRow(byte v)
    {
        var row = new byte[Width * 4];
        for (var i = 0; i < row.Length; i += 4) { row[i] = v; row[i + 1] = v; row[i + 2] = (byte)(v / 2); row[i + 3] = 255; }
        return row;
    }

    /// <summary>视口：固定吸顶栏 + 从 scroll 开始的内容 + 固定底栏。</summary>
    private static PixelFrame Frame(int scroll)
    {
        var rows = new List<byte[]>();
        for (var y = 0; y < Header; y++) rows.Add(y == Header - 1 ? SolidRow(30) : SolidRow(200));
        for (var y = 0; y < Viewport - Header - Footer; y++) rows.Add(ContentRow(scroll + y));
        for (var y = 0; y < Footer; y++) rows.Add(SolidRow(90));
        return new PixelFrame(Width, Viewport, rows.SelectMany(r => r).ToArray());
    }

    [Fact]
    public void StitchesScrolledFramesIntoTheFullPage()
    {
        const int pageContent = 900;
        var visible = Viewport - Header - Footer;
        var stitcher = new ScrollStitcher();
        var scroll = 0;
        var steps = new[] { 0, 90, 60, 120, 75, 110, 95, 130, 80 };
        foreach (var step in steps)
        {
            scroll = Math.Min(scroll + step, pageContent - visible);
            var result = stitcher.Add(Frame(scroll));
            Assert.NotEqual(ScrollStepKind.NoMatch, result.Kind);
        }
        Assert.Equal(ScrollStepKind.Unchanged, stitcher.Add(Frame(scroll)).Kind);

        var output = stitcher.Compose();
        Assert.Equal(Header + scroll + visible + Footer, output.Height);
        Assert.Equal(Frame(0).Bgra.Take(Width * 4 * Header), output.Bgra.Take(Width * 4 * Header));
        var stride = Width * 4;
        for (var y = 0; y < scroll + visible; y += 37)
            Assert.Equal(ContentRow(y), output.Bgra.Skip((Header + y) * stride).Take(stride));
        Assert.Equal(SolidRow(90), output.Bgra.Skip((output.Height - 1) * stride).Take(stride));
    }

    [Fact]
    public void FlatFramesAreRejectedInsteadOfGuessed()
    {
        var blank = new PixelFrame(Width, Viewport, Enumerable.Range(0, Viewport).SelectMany(_ => SolidRow(250)).ToArray());
        var stitcher = new ScrollStitcher();
        stitcher.Add(Frame(0));
        Assert.Equal(ScrollStepKind.NoMatch, stitcher.Add(blank).Kind);
        Assert.Equal(Viewport, stitcher.Compose().Height);
    }

    [Fact]
    public void StopsAtTheHeightLimit()
    {
        var stitcher = new ScrollStitcher(maxHeight: 400);
        stitcher.Add(Frame(0));
        stitcher.Add(Frame(100));
        var result = stitcher.Add(Frame(200));
        Assert.Equal(ScrollStepKind.LimitReached, result.Kind);
        Assert.Equal(400, stitcher.Compose().Height);
    }

    [Fact]
    public void AutoScrollTargetPointTargetsSafeInteriorAndScalesNotches()
    {
        var (x, y) = ScrollingCaptureMath.AutoScrollTargetPoint(100, 200, 800, 600);
        Assert.Equal(500, x);
        Assert.Equal(530, y);

        // Negative secondary monitor coordinates remain strictly inside region
        var (nx, ny) = ScrollingCaptureMath.AutoScrollTargetPoint(-1000, -500, 400, 300);
        Assert.InRange(nx, -1000 + 48, -1000 + 400 - 48);
        Assert.InRange(ny, -500 + 64, -500 + 300 - 64);

        // Tiny region does not invert bounds
        var (tx, ty) = ScrollingCaptureMath.AutoScrollTargetPoint(10, 20, 20, 20);
        Assert.InRange(tx, 10, 30);
        Assert.InRange(ty, 20, 40);

        Assert.Equal(1, ScrollingCaptureMath.WheelNotchesForHeight(100));
        Assert.Equal(2, ScrollingCaptureMath.WheelNotchesForHeight(550));
        Assert.Equal(4, ScrollingCaptureMath.WheelNotchesForHeight(2000));
    }
}
