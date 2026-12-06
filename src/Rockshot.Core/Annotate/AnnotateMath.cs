/**
 * [INPUT]: 无外部依赖（纯数学与常量表）
 * [OUTPUT]: StampSticker 与 StampCatalog（贴纸表：文字、底色、形状、图标字符）、WatermarkStyle 与 WatermarkLayout（平铺网格）、
 *           MagnifierMath（倍率夹取、取样区、两圆外公切线）、MeasureMath（轴向吸附、长度文案）
 * [POS]: 标注四个新工具的纯规则，App 层 AnnotateExtras 只负责画。数值照抄 macOS 版：
 *        贴纸色板 StampPalette、水印默认不透明度 0.22 与 −24°、平铺步长、放大镜倍率 1.5–8 默认 2。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Annotate;

// ============================================================
// MARK: - Stamp
// ============================================================

public enum StampShape { Badge, Round }

/// <summary>一枚贴纸。Badge 是带文字的胶囊，Round 是圆形图标。Fill 为 0xRRGGBB。</summary>
public sealed record StampSticker(string Key, string? Label, uint Fill, StampShape Shape, string Glyph)
{
    /// <summary>黄色底用深色字，其余用白字（与 mac 同）。</summary>
    public uint Foreground => Fill == StampCatalog.Yellow ? 0x422006u : 0xFFFFFFu;
}

public static class StampCatalog
{
    public const uint Green = 0x22C55E, Red = 0xEF4444, Teal = 0x14B8A6, Blue = 0x3B82F6, Violet = 0x8B5CF6,
        Orange = 0xF97316, Yellow = 0xFACC15, Pink = 0xEC4899, Slate = 0x64748B;

    private static StampSticker B(string key, string label, uint fill, string glyph) => new(key, label, fill, StampShape.Badge, glyph);
    private static StampSticker R(string key, uint fill, string glyph) => new(key, null, fill, StampShape.Round, glyph);

    public static readonly IReadOnlyList<StampSticker> ChineseBadges =
    [
        B("zhReceived", "收到", Green, "✓"), B("zhAwesome", "牛逼", Orange, "🔥"), B("zhApproved", "通过", Teal, "👍"),
        B("zhDone", "已解决", Blue, "✓"), B("zhKeyPoint", "看这里", Red, "👀"), B("zhHighlight", "划重点", Yellow, "✎"),
        B("zhNeedsFix", "待修改", Pink, "✎"), B("zhQuestion", "有疑问", Violet, "?"), B("zhUrgent", "紧急", Red, "!"),
        B("zhRecommend", "强烈推荐", Yellow, "★"), B("zhPitfall", "避坑", Orange, "✋"), B("zhPlusOne", "赞同", Teal, "👏"),
    ];

    public static readonly IReadOnlyList<StampSticker> EnglishBadges =
    [
        B("approved", "APPROVED", Green, "✓"), B("rejected", "REJECTED", Red, "✕"), B("lgtm", "LGTM", Teal, "👍"),
        B("done", "DONE", Green, "✓"), B("todo", "TODO", Yellow, "○"), B("wip", "WIP", Slate, "⚒"),
        B("blocked", "BLOCKED", Red, "⊘"), B("bug", "BUG", Pink, "🐞"), B("fixed", "FIXED", Blue, "🔧"),
        B("new", "NEW", Violet, "✦"), B("beta", "BETA", Orange, "⚗"), B("hot", "HOT", Orange, "🔥"),
        B("note", "NOTE", Yellow, "✎"), B("fyi", "FYI", Blue, "ℹ"),
    ];

    public static readonly IReadOnlyList<StampSticker> Icons =
    [
        R("thumbsUp", Blue, "👍"), R("heart", Pink, "❤"), R("star", Yellow, "★"), R("check", Green, "✓"),
        R("cross", Red, "✕"), R("warning", Orange, "!"), R("question", Violet, "?"), R("idea", Yellow, "💡"),
        R("pin", Red, "📌"), R("smile", Yellow, "☺"), R("eyes", Slate, "👀"), R("party", Violet, "🎉"), R("fire", Orange, "🔥"),
    ];

    public static IEnumerable<StampSticker> All => ChineseBadges.Concat(EnglishBadges).Concat(Icons);

    public static StampSticker? Find(string key) => All.FirstOrDefault(s => s.Key == key);
}

// ============================================================
// MARK: - Watermark
// ============================================================

public enum WatermarkStyle { Single, Diagonal, Tiled }

public static class WatermarkLayout
{
    public const double DefaultOpacity = 0.22;
    public const double DiagonalDegrees = -24;
    public const double DefaultFontSize = 36;

    /// <summary>单个水印的旋转角：Single 水平，其余斜放。</summary>
    public static double Rotation(WatermarkStyle style) => style == WatermarkStyle.Single ? 0 : DiagonalDegrees;

    /// <summary>
    /// 平铺水印的文字中心点，坐标原点在区域中心、已旋转的坐标系里。
    /// 步长：横向 文字宽 + 2.4 倍字高（≥120），纵向 3.4 倍字高（≥72）；范围取对角线长，旋转后仍铺满。
    /// </summary>
    public static IEnumerable<(double X, double Y)> Tiles(double width, double height, double textWidth, double textHeight)
    {
        var span = Math.Sqrt(width * width + height * height);
        var xStep = Math.Max(textWidth + textHeight * 2.4, 120);
        var yStep = Math.Max(textHeight * 3.4, 72);
        var row = 0;
        for (var y = -span; y <= span; y += yStep, row++)
        {
            // 隔行错开半步，避免排成竖列
            var shift = row % 2 == 0 ? 0 : xStep / 2;
            for (var x = -span - shift; x <= span; x += xStep) yield return (x, y);
        }
    }
}

// ============================================================
// MARK: - Magnifier
// ============================================================

public static class MagnifierMath
{
    public const double MinZoom = 1.5, MaxZoom = 8, DefaultZoom = 2;
    public static readonly double[] ZoomPresets = [1.5, 2, 3, 4, 6, 8];

    public static double ClampZoom(double zoom) => double.IsFinite(zoom) ? Math.Clamp(zoom, MinZoom, MaxZoom) : DefaultZoom;

    /// <summary>镜片半径为 lensRadius、倍率 zoom 时，取样圆的半径。</summary>
    public static double SourceRadius(double lensRadius, double zoom) => lensRadius / ClampZoom(zoom);

    /// <summary>下一个更大的预设倍率（到顶回到最小），给「点一下换倍率」用。</summary>
    public static double NextZoom(double zoom)
    {
        foreach (var z in ZoomPresets) if (z > zoom + 0.01) return z;
        return ZoomPresets[0];
    }

    /// <summary>
    /// 两圆的外公切线（取样圆 → 镜片），画成放大镜的「光锥」。返回两条线段的端点；一圆包含另一圆时返回 null。
    /// </summary>
    public static ((double X, double Y) A1, (double X, double Y) B1, (double X, double Y) A2, (double X, double Y) B2)? OuterTangents(
        double x1, double y1, double r1, double x2, double y2, double r2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        var d = Math.Sqrt(dx * dx + dy * dy);
        if (d <= Math.Abs(r2 - r1) + 1e-6) return null;
        var baseAngle = Math.Atan2(dy, dx);
        var offset = Math.Acos((r1 - r2) / d);
        (double, double) P(double cx, double cy, double r, double a) => (cx + r * Math.Cos(a), cy + r * Math.Sin(a));
        var a1 = baseAngle + offset;
        var a2 = baseAngle - offset;
        return (P(x1, y1, r1, a1), P(x2, y2, r2, a1), P(x1, y1, r1, a2), P(x2, y2, r2, a2));
    }
}

// ============================================================
// MARK: - Measure
// ============================================================

public static class MeasureMath
{
    /// <summary>与水平或竖直夹角小于这个角度时自动吸附。</summary>
    public const double SnapDegrees = 6;

    /// <summary>终点吸附：force 为真时只留主轴；否则只在接近水平或竖直时吸附。</summary>
    public static (double X, double Y) Snap(double x0, double y0, double x1, double y1, bool force)
    {
        var dx = x1 - x0;
        var dy = y1 - y0;
        var angle = Math.Abs(Math.Atan2(dy, dx) * 180 / Math.PI);
        var fromHorizontal = Math.Min(angle, 180 - angle);
        var fromVertical = Math.Abs(90 - angle);
        if (force) return Math.Abs(dx) >= Math.Abs(dy) ? (x1, y0) : (x0, y1);
        if (fromHorizontal < SnapDegrees) return (x1, y0);
        if (fromVertical < SnapDegrees) return (x0, y1);
        return (x1, y1);
    }

    /// <summary>标签：水平或竖直线只写长度，斜线再补「宽 × 高」。单位是原图像素。</summary>
    public static string Label(double dx, double dy)
    {
        var w = (int)Math.Round(Math.Abs(dx));
        var h = (int)Math.Round(Math.Abs(dy));
        var length = (int)Math.Round(Math.Sqrt(dx * dx + dy * dy));
        return w == 0 || h == 0 ? $"{length} px" : $"{length} px  ({w} × {h})";
    }
}
