/**
 * [INPUT]: 无外部依赖（纯几何）
 * [OUTPUT]: LayoutRect、StitchDirection 与 StitchLayout（多图拼接条带）、BentoKind / BentoStyle / BentoCell / BentoPlan 与 BentoLayout（前后对比与拼图版式）
 * [POS]: 拼图工作室的纯几何层，App 层 ComposerRenderer 按结果画像素。坐标原点左上、y 向下。
 *        算法照抄 macOS 版 CombineImagesLayout（条带）与 BentoComposerEngine.layout（六种版式），常量相同。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Composer;

public readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

// ============================================================
// MARK: - Stitch
// ============================================================

public enum StitchDirection { Smart, Horizontal, Vertical }

public static class StitchLayout
{
    /// <summary>Smart 选更接近 1.35 宽高比的方向（与 mac 同）。</summary>
    public const double PreferredAspect = 1.35;

    public static StitchDirection Resolve(StitchDirection requested, IReadOnlyList<(double W, double H)> sizes, double gap)
    {
        if (requested != StitchDirection.Smart) return requested;
        if (sizes.Count == 0 || sizes[0].W <= 0 || sizes[0].H <= 0) return StitchDirection.Horizontal;
        var (fw, fh) = sizes[0];
        var totalGap = gap * Math.Max(sizes.Count - 1, 0);
        var horizontalWidth = sizes.Where(s => s.H > 0).Sum(s => s.W * fh / s.H) + totalGap;
        var verticalHeight = sizes.Where(s => s.W > 0).Sum(s => s.H * fw / s.W) + totalGap;
        var h = Math.Abs(Math.Log(Math.Max(horizontalWidth / fh, 1e-4) / PreferredAspect));
        var v = Math.Abs(Math.Log(Math.Max(fw / verticalHeight, 1e-4) / PreferredAspect));
        return h <= v ? StitchDirection.Horizontal : StitchDirection.Vertical;
    }

    /// <summary>横排统一成第一张的高度，竖排统一成第一张的宽度；第一张保持原尺寸。</summary>
    public static (StitchDirection Direction, IReadOnlyList<LayoutRect> Rects, double Width, double Height) Layout(
        IReadOnlyList<(double W, double H)> sizes, StitchDirection requested, double gap)
    {
        var direction = Resolve(requested, sizes, gap);
        var rects = new List<LayoutRect>();
        if (sizes.Count == 0 || sizes[0].W <= 0 || sizes[0].H <= 0) return (direction, rects, 0, 0);
        var (fw, fh) = sizes[0];
        double cursor = 0;
        foreach (var (w, h) in sizes)
        {
            if (w <= 0 || h <= 0) { rects.Add(default); continue; }
            if (direction == StitchDirection.Vertical)
            {
                var height = h * fw / w;
                rects.Add(new LayoutRect(0, cursor, fw, height));
                cursor += height + gap;
            }
            else
            {
                var width = w * fh / h;
                rects.Add(new LayoutRect(cursor, 0, width, fh));
                cursor += width + gap;
            }
        }
        cursor = Math.Max(0, cursor - gap);
        return direction == StitchDirection.Vertical ? (direction, rects, fw, cursor) : (direction, rects, cursor, fh);
    }
}

// ============================================================
// MARK: - Bento
// ============================================================

public enum BentoKind { BeforeAfterSideBySide, BeforeAfterSplit, BentoDuo, BentoHeroStack, BentoGrid, StepFlow }

/// <summary>画布比例为 null 时按内容自动。分数都相对画布宽度。</summary>
public sealed record BentoStyle(
    double CanvasWidth = 2400, double? Aspect = null, double PaddingFraction = 0.045, double GutterFraction = 0.022,
    double CornerFraction = 0.016, double ShadowOpacity = 0.30, bool ShowsBadges = true,
    string BeforeLabel = "改版前", string AfterLabel = "改版后");

/// <summary>一格：第几张图、裁切框、角标文字（可空）。</summary>
public sealed record BentoCell(int ImageIndex, LayoutRect Clip, string? Badge);

public sealed record BentoPlan(BentoKind Kind, double Width, double Height, double CornerRadius,
    IReadOnlyList<BentoCell> Cells, LayoutRect? SplitFrame, IReadOnlyList<LayoutRect> Connectors);

public static class BentoLayout
{
    public const double MinHeightRatio = 0.28, MaxHeightRatio = 1.5, StepGutterScale = 2.4;

    public static (int Min, int Max) SupportedCounts(BentoKind kind) => kind switch
    {
        BentoKind.BeforeAfterSideBySide or BentoKind.BeforeAfterSplit or BentoKind.BentoDuo => (2, 2),
        BentoKind.BentoHeroStack => (3, 3),
        BentoKind.BentoGrid => (4, 4),
        _ => (2, 5),
    };

    public static bool Supports(BentoKind kind, int count) => SupportedCounts(kind) is var (lo, hi) && count >= lo && count <= hi;

    public static IEnumerable<BentoKind> KindsFor(int count) => Enum.GetValues<BentoKind>().Where(k => Supports(k, count));

    public static BentoKind Recommended(int count) => count switch
    {
        <= 2 => BentoKind.BeforeAfterSideBySide,
        3 => BentoKind.BentoHeroStack,
        4 => BentoKind.BentoGrid,
        _ => BentoKind.StepFlow,
    };

    private static double ClampedAspect((double W, double H) s) =>
        s.W <= 0 || s.H <= 0 ? 1 : Math.Clamp(s.W / s.H, 0.45, 2.4);

    public static BentoPlan? Layout(BentoKind kind, IReadOnlyList<(double W, double H)> sizes, BentoStyle style)
    {
        if (!Supports(kind, sizes.Count)) return null;
        var width = Math.Max(Math.Round(style.CanvasWidth), 64);
        var padding = Math.Round(width * style.PaddingFraction);
        var gutter = Math.Round(width * style.GutterFraction);
        var radius = width * style.CornerFraction;
        var contentWidth = width - 2 * padding;
        var firstAspect = ClampedAspect(sizes[0]);
        string? Badge(string label) => style.ShowsBadges ? label : null;

        double CanvasHeight(double autoContentHeight, double? autoRatio = null)
        {
            var raw = style.Aspect is { } ratio ? width / ratio
                : autoRatio is { } auto ? width / auto
                : autoContentHeight + 2 * padding;
            return Math.Round(Math.Clamp(raw, width * MinHeightRatio, width * MaxHeightRatio));
        }

        BentoPlan Plan(double height, List<BentoCell> cells, LayoutRect? split = null, List<LayoutRect>? connectors = null) =>
            new(kind, width, height, radius, cells, split, connectors ?? []);

        switch (kind)
        {
            case BentoKind.BeforeAfterSideBySide:
            {
                var cellWidth = Math.Floor((contentWidth - gutter) / 2);
                var height = CanvasHeight(cellWidth / firstAspect);
                var cellHeight = height - 2 * padding;
                return Plan(height,
                [
                    new(0, new(padding, padding, cellWidth, cellHeight), Badge(style.BeforeLabel)),
                    new(1, new(width - padding - cellWidth, padding, cellWidth, cellHeight), Badge(style.AfterLabel)),
                ]);
            }
            case BentoKind.BeforeAfterSplit:
            {
                var height = CanvasHeight(contentWidth / firstAspect);
                var frame = new LayoutRect(padding, padding, contentWidth, height - 2 * padding);
                var half = Math.Floor(frame.Width / 2);
                return Plan(height,
                [
                    new(0, new(frame.X, frame.Y, half, frame.Height), Badge(style.BeforeLabel)),
                    new(1, new(frame.X + half, frame.Y, frame.Width - half, frame.Height), Badge(style.AfterLabel)),
                ], frame);
            }
            case BentoKind.BentoDuo:
            {
                var height = CanvasHeight(0, 16.0 / 10.0);
                var contentHeight = height - 2 * padding;
                var available = contentWidth - gutter;
                var leftWidth = Math.Round(available * 0.6);
                return Plan(height,
                [
                    new(0, new(padding, padding, leftWidth, contentHeight), null),
                    new(1, new(padding + leftWidth + gutter, padding, available - leftWidth, contentHeight), null),
                ]);
            }
            case BentoKind.BentoHeroStack:
            {
                var height = CanvasHeight(0, 16.0 / 10.0);
                var contentHeight = height - 2 * padding;
                var available = contentWidth - gutter;
                var heroWidth = Math.Round(available * 0.58);
                var stackX = padding + heroWidth + gutter;
                var stackWidth = available - heroWidth;
                var topHeight = Math.Round((contentHeight - gutter) * 0.56);
                return Plan(height,
                [
                    new(0, new(padding, padding, heroWidth, contentHeight), null),
                    new(1, new(stackX, padding, stackWidth, topHeight), null),
                    new(2, new(stackX, padding + topHeight + gutter, stackWidth, contentHeight - topHeight - gutter), null),
                ]);
            }
            case BentoKind.BentoGrid:
            {
                var height = CanvasHeight(0, 4.0 / 3.0);
                var contentHeight = height - 2 * padding;
                var available = contentWidth - gutter;
                var topHeight = Math.Round((contentHeight - gutter) * 0.56);
                var bottomY = padding + topHeight + gutter;
                var bottomHeight = contentHeight - topHeight - gutter;
                var topLeft = Math.Round(available * 0.62);
                var bottomLeft = Math.Round(available * 0.38);
                return Plan(height,
                [
                    new(0, new(padding, padding, topLeft, topHeight), null),
                    new(1, new(padding + topLeft + gutter, padding, available - topLeft, topHeight), null),
                    new(2, new(padding, bottomY, bottomLeft, bottomHeight), null),
                    new(3, new(padding + bottomLeft + gutter, bottomY, available - bottomLeft, bottomHeight), null),
                ]);
            }
            default:
            {
                var count = sizes.Count;
                var stepGutter = Math.Round(gutter * StepGutterScale);
                var cellWidth = Math.Floor((contentWidth - stepGutter * (count - 1)) / count);
                var height = CanvasHeight(cellWidth / firstAspect);
                var cellHeight = height - 2 * padding;
                var cells = new List<BentoCell>();
                var connectors = new List<LayoutRect>();
                for (var i = 0; i < count; i++)
                {
                    var rect = new LayoutRect(padding + i * (cellWidth + stepGutter), padding, cellWidth, cellHeight);
                    cells.Add(new BentoCell(i, rect, style.ShowsBadges ? (i + 1).ToString() : null));
                    if (i < count - 1) connectors.Add(new LayoutRect(rect.Right, padding, stepGutter, cellHeight));
                }
                return Plan(height, cells, null, connectors);
            }
        }
    }

    /// <summary>图片按「铺满」放进格子：等比放大到覆盖格子，居中，多余部分由调用方裁掉。</summary>
    public static LayoutRect AspectFill((double W, double H) image, LayoutRect cell)
    {
        if (image.W <= 0 || image.H <= 0) return cell;
        var scale = Math.Max(cell.Width / image.W, cell.Height / image.H);
        var w = image.W * scale;
        var h = image.H * scale;
        return new LayoutRect(cell.X + (cell.Width - w) / 2, cell.Y + (cell.Height - h) / 2, w, h);
    }
}
