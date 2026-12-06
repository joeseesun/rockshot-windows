/**
 * [INPUT]: 依赖 Rockshot.Core.Annotate（StampCatalog、WatermarkLayout、MagnifierMath、MeasureMath）、Rockshot.Core.Config
 * [OUTPUT]: AnnotateMathTests
 * [POS]: 标注新工具的规则：贴纸表与 mac 对齐、平铺水印铺满、放大镜切线确实相切、测量吸附与文案、水印文字配置读写。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Annotate;
using Rockshot.Core.Config;
using Xunit;

namespace Rockshot.Core.Tests;

public class AnnotateMathTests
{
    [Fact]
    public void StampCatalogMatchesMac()
    {
        Assert.Equal(12, StampCatalog.ChineseBadges.Count);
        Assert.Equal(14, StampCatalog.EnglishBadges.Count);
        Assert.Equal(13, StampCatalog.Icons.Count);
        Assert.Equal(StampCatalog.All.Count(), StampCatalog.All.Select(s => s.Key).Distinct().Count());
        Assert.All(StampCatalog.ChineseBadges.Concat(StampCatalog.EnglishBadges), s => Assert.False(string.IsNullOrEmpty(s.Label)));
        Assert.Equal("划重点", StampCatalog.Find("zhHighlight")!.Label);
        Assert.Equal(0x422006u, StampCatalog.Find("todo")!.Foreground);
        Assert.Equal(0xFFFFFFu, StampCatalog.Find("approved")!.Foreground);
        Assert.Null(StampCatalog.Find("nope"));
    }

    [Fact]
    public void TiledWatermarkCoversRotatedArea()
    {
        const double w = 800, h = 500, tw = 160, th = 40;
        var tiles = WatermarkLayout.Tiles(w, h, tw, th).ToList();
        Assert.True(tiles.Count > 20);
        // 把图片四角转到水印坐标系，每个角附近都要有文字中心
        var a = WatermarkLayout.DiagonalDegrees * Math.PI / 180;
        foreach (var (cx, cy) in new[] { (-w / 2, -h / 2), (w / 2, -h / 2), (-w / 2, h / 2), (w / 2, h / 2), (0.0, 0.0) })
        {
            var rx = cx * Math.Cos(-a) - cy * Math.Sin(-a);
            var ry = cx * Math.Sin(-a) + cy * Math.Cos(-a);
            Assert.Contains(tiles, t => Math.Abs(t.X - rx) <= 160 && Math.Abs(t.Y - ry) <= 140);
        }
        Assert.Equal(0, WatermarkLayout.Rotation(WatermarkStyle.Single));
    }

    [Theory]
    [InlineData(0, 0, 20, 200, 50, 80)]
    [InlineData(10, 300, 40, -150, -90, 60)]
    public void OuterTangentsTouchBothCircles(double x1, double y1, double r1, double x2, double y2, double r2)
    {
        var t = MagnifierMath.OuterTangents(x1, y1, r1, x2, y2, r2)!.Value;
        foreach (var (a, b) in new[] { (t.A1, t.B1), (t.A2, t.B2) })
        {
            Assert.Equal(r1, Dist(a, (x1, y1)), 6);
            Assert.Equal(r2, Dist(b, (x2, y2)), 6);
            // 切线方向与两个半径都垂直
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            Assert.Equal(0, (a.X - x1) * dx + (a.Y - y1) * dy, 3);
            Assert.Equal(0, (b.X - x2) * dx + (b.Y - y2) * dy, 3);
        }
        Assert.Null(MagnifierMath.OuterTangents(0, 0, 100, 10, 0, 20));
    }

    [Fact]
    public void MagnifierZoomRules()
    {
        Assert.Equal(8, MagnifierMath.ClampZoom(20));
        Assert.Equal(1.5, MagnifierMath.ClampZoom(1));
        Assert.Equal(2, MagnifierMath.ClampZoom(double.NaN));
        Assert.Equal(40, MagnifierMath.SourceRadius(80, 2));
        Assert.Equal(3, MagnifierMath.NextZoom(2));
        Assert.Equal(1.5, MagnifierMath.NextZoom(8));
    }

    [Fact]
    public void MeasureSnapsAndLabels()
    {
        Assert.Equal((100.0, 10.0), MeasureMath.Snap(0, 10, 100, 15, force: false));
        Assert.Equal((5.0, 200.0), MeasureMath.Snap(5, 0, 12, 200, force: false));
        Assert.Equal((100.0, 60.0), MeasureMath.Snap(0, 0, 100, 60, force: false));
        Assert.Equal((100.0, 0.0), MeasureMath.Snap(0, 0, 100, 60, force: true));
        Assert.Equal("240 px", MeasureMath.Label(240, 0));
        Assert.Equal("50 px  (30 × 40)", MeasureMath.Label(-30, 40));
    }

    [Fact]
    public void WatermarkTextRoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rs-annotate-{Guid.NewGuid():N}.toml");
        try
        {
            var store = new ConfigStore(path);
            var config = store.Load(out _);
            config.Annotate.WatermarkText = "© 乔木 2026";
            store.Save(config);
            Assert.Equal("© 乔木 2026", new ConfigStore(path).Load(out var issues).Annotate.WatermarkText);
            Assert.Empty(issues);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
