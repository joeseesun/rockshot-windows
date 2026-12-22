/**
 * [INPUT]: 无依赖，纯数值与临时文件清理规则
 * [OUTPUT]: PinRect、PinOpacity（范围、步长、取整）、PinGhostSession（穿透临摹的进出账本）、PinGhostMetrics（解锁热区）、
 *           PinLoupe（最近邻与像素网格阈值）、PinScrollZoom（滚轮对数步进）、PinZoomLayout（等比最小尺寸与工作区夹紧）、
 *           PinEdge 与 PinEdgeLayout（贴边折叠几何）、PinShelfLayout（暂存架几何与锚点夹紧）、PinShelfSelection、PinShelfTempCleanup、
 *           PinKey 与 PinKeys（单键命令）、PinHud（浮层提示与时长）
 * [POS]: 超级钉图的纯规则层，照抄 macOS QuickAccessSuperPinModels 的数值。App/Pin 下的窗口、折叠条、浮层都从这里取数值与判定。
 *        坐标换成 Windows 惯例：原点左上、Y 向下，单位是 WPF 的设备无关像素。mac 的「顶边」对应可见区的 Top。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Pin;

public readonly record struct PinRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;
    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
}

// ============================================================
// MARK: - Opacity
// ============================================================

public static class PinOpacity
{
    public const double Minimum = 0.15;
    public const double Maximum = 1;
    /// <summary>[ / ] 与 Ctrl+滚轮每格的步长。</summary>
    public const double Step = 0.05;
    /// <summary>进入穿透模式时，满不透明的钉图降到这个值。</summary>
    public const double GhostDefault = 0.5;

    public static double Clamp(double value) => double.IsFinite(value) ? Math.Clamp(value, Minimum, Maximum) : Maximum;

    /// <summary>按步长调整并吸附到 1% 刻度，避免提示里出现 64.999%。</summary>
    public static double Adjust(double value, double delta) => Clamp(Math.Round((value + delta) * 100) / 100);

    public static int Percent(double value) => (int)Math.Round(Clamp(value) * 100);
}

/// <summary>穿透临摹的进出账本：进入时记住原透明度，退出时原样归还。</summary>
public struct PinGhostSession
{
    private double? restore;

    public readonly bool IsActive => restore is not null;

    /// <summary>进入穿透，返回进入后的透明度：满不透明降到 50%，已调低的保持原值。</summary>
    public double Enter(double current)
    {
        var value = PinOpacity.Clamp(current);
        restore ??= value;
        return value >= 0.999 ? PinOpacity.GhostDefault : value;
    }

    /// <summary>退出穿透，返回进入前的透明度；未处于穿透时原样返回当前值。</summary>
    public double Exit(double current)
    {
        var value = restore ?? PinOpacity.Clamp(current);
        restore = null;
        return value;
    }
}

/// <summary>穿透模式下右上角解锁药丸的热区：指针在热区内窗口不穿透，药丸画在热区里。</summary>
public static class PinGhostMetrics
{
    public const double HotZoneWidth = 72;
    public const double HotZoneHeight = 40;
    public const double PillInset = 8;

    public static PinRect HotZone(PinRect window) =>
        new(window.Right - HotZoneWidth, window.Y, HotZoneWidth, HotZoneHeight);
}

// ============================================================
// MARK: - Loupe & zoom
// ============================================================

public static class PinLoupe
{
    /// <summary>达到该倍率后改用最近邻插值，像素边缘不再被柔化。</summary>
    public const double PixelModeZoom = 3;
    /// <summary>单个图像像素在屏幕上至少占这么多点才画网格，更密的网格只会变成摩尔纹。</summary>
    public const double MinimumGridCell = 5;

    public static bool IsPixelMode(double zoom) => zoom >= PixelModeZoom - 0.0001;

    /// <summary>一个图像像素在屏幕上的边长（设备无关像素）。</summary>
    public static double CellSize(double displayWidth, int pixelWidth) =>
        pixelWidth > 0 && displayWidth > 0 ? displayWidth / pixelWidth : 0;

    public static bool ShowsGrid(double zoom, double cellSize) => IsPixelMode(zoom) && cellSize >= MinimumGridCell;
}

public static class PinScrollZoom
{
    /// <summary>滚轮每格的缩放比。对数对称：放大一格再缩小一格回到原值。</summary>
    public const double WheelStepRatio = 1.12;
    /// <summary>单次滚轮事件最多计入的格数，加速滚轮不会一下跳到边界。</summary>
    public const double MaximumNotches = 3;
    public const double MinZoom = 0.05;
    public const double MaxZoom = 16;

    /// <summary>WPF 的 Delta（一格 120，正为向上）→ 新倍率。</summary>
    public static double Apply(double zoom, int wheelDelta)
    {
        if (wheelDelta == 0) return zoom;
        var notches = Math.Clamp(wheelDelta / 120.0, -MaximumNotches, MaximumNotches);
        return Math.Clamp(zoom * Math.Pow(WheelStepRatio, notches), MinZoom, MaxZoom);
    }
}

/// <summary>钉图缩放尺寸与工作区夹紧规则：缩小时按原图长宽比守住最小可见尺寸，缩放后不推出工作区。</summary>
public static class PinZoomLayout
{
    public const double MinContentWidth = 48;
    public const double MinContentHeight = 32;
    public const double MaxWorkAreaFraction = 0.9;

    /// <summary>按原图长宽比计算有效缩放倍率：不低于 PinScrollZoom.MinZoom，且不把窄/矮图缩成失真条。</summary>
    public static double ClampZoom(double requestedZoom, double baseWidth, double baseHeight, PinRect workArea)
    {
        if (!double.IsFinite(requestedZoom) || baseWidth <= 0 || baseHeight <= 0)
            return PinScrollZoom.MinZoom;

        var maxW = Math.Max(MinContentWidth, workArea.Width * MaxWorkAreaFraction);
        var maxH = Math.Max(MinContentHeight, workArea.Height * MaxWorkAreaFraction);
        var fitMax = Math.Min(maxW / baseWidth, maxH / baseHeight);
        var minForBounds = Math.Min(1.0, Math.Max(MinContentWidth / baseWidth, MinContentHeight / baseHeight));
        var effectiveMin = Math.Max(PinScrollZoom.MinZoom, Math.Min(minForBounds, fitMax));
        return Math.Clamp(requestedZoom, effectiveMin, PinScrollZoom.MaxZoom);
    }

    /// <summary>计算包含阴影边距 inset 的窗口总尺寸：不大于工作区 90%，缩小时保持图像长宽比。</summary>
    public static (double Width, double Height) WindowSize(
        double baseWidth,
        double baseHeight,
        double zoom,
        PinRect workArea,
        double inset)
    {
        var maxW = Math.Max(MinContentWidth, workArea.Width * MaxWorkAreaFraction);
        var maxH = Math.Max(MinContentHeight, workArea.Height * MaxWorkAreaFraction);
        var contentW = Math.Clamp(baseWidth * zoom, Math.Min(MinContentWidth, maxW), maxW);
        var contentH = Math.Clamp(baseHeight * zoom, Math.Min(MinContentHeight, maxH), maxH);
        return (contentW + 2 * inset, contentH + 2 * inset);
    }

    /// <summary>把缩放后的窗口左上角夹回工作区内（允许透明阴影边距 inset 贴边，图像主体完全可见）。</summary>
    public static (double Left, double Top) ClampOrigin(
        double left,
        double top,
        double width,
        double height,
        PinRect workArea,
        double inset)
    {
        var minLeft = workArea.X - inset;
        var maxLeft = Math.Max(minLeft, workArea.Right - width + inset);
        var minTop = workArea.Y - inset;
        var maxTop = Math.Max(minTop, workArea.Bottom - height + inset);
        return (Math.Clamp(left, minLeft, maxLeft), Math.Clamp(top, minTop, maxTop));
    }
}

// ============================================================
// MARK: - Edge collapse
// ============================================================

public enum PinEdge { Left, Right, Top }

public static class PinEdgeLayout
{
    /// <summary>窗口边距屏幕边缘不超过这个值即算贴边。</summary>
    public const double FlushTolerance = 6;
    /// <summary>顶边折叠要求指针推到可见区顶部以内这么近。</summary>
    public const double TopPushTolerance = 6;
    /// <summary>折叠条静止尺寸：贴左右边时 8×72，贴顶边时 72×8。</summary>
    public const double TabThickness = 8;
    public const double TabLength = 72;
    /// <summary>悬停探出的预览最大尺寸。</summary>
    public const double PeekMaxWidth = 132;
    public const double PeekMaxHeight = 96;
    /// <summary>展开后窗口离开屏幕边缘的距离，避免松手就再次折叠。</summary>
    public const double RestoreInset = 16;
    /// <summary>折叠条与可见区边界保持的间距。</summary>
    public const double TabMargin = 8;

    public static bool IsVertical(this PinEdge edge) => edge != PinEdge.Top;

    /// <summary>拖动结束时判断是否折叠到某条边。otherScreens 里与之相邻的边不是屏幕边缘；顶边只有指针推到顶部才折叠。</summary>
    public static PinEdge? CollapseEdge(PinRect frame, PinRect screen, PinRect visible,
        IReadOnlyList<PinRect>? otherScreens = null, (double X, double Y)? pointer = null)
    {
        // 几乎铺满屏幕的钉图贴哪边都是常态，不当作折叠手势
        if (frame.Width >= visible.Width * 0.9) return null;
        var others = otherScreens ?? [];
        var candidates = new List<(PinEdge Edge, double Overshoot)>();
        var left = screen.X + FlushTolerance - frame.X;
        if (left >= 0 && !HasNeighbor(PinEdge.Left, screen, frame, others)) candidates.Add((PinEdge.Left, left));
        var right = frame.Right - (screen.Right - FlushTolerance);
        if (right >= 0 && !HasNeighbor(PinEdge.Right, screen, frame, others)) candidates.Add((PinEdge.Right, right));
        if (frame.Height < visible.Height * 0.85
            && frame.Y <= visible.Y + FlushTolerance
            && pointer is { } p && p.Y <= visible.Y + TopPushTolerance
            && !HasNeighbor(PinEdge.Top, screen, frame, others))
            candidates.Add((PinEdge.Top, Math.Max(0, visible.Y - p.Y) + TopPushTolerance));
        if (candidates.Count == 0) return null;
        // 角落同时贴两边时取压得更深的一边；相差不到 0.5 算并列，左右优先，竖条更不挡内容
        var best = candidates[0];
        foreach (var c in candidates.Skip(1))
        {
            var tie = Math.Abs(c.Overshoot - best.Overshoot) < 0.5;
            if (tie ? best.Edge == PinEdge.Top && c.Edge != PinEdge.Top : c.Overshoot > best.Overshoot) best = c;
        }
        return best.Edge;
    }

    /// <summary>E 键折叠：取离窗口最近的一条边。</summary>
    public static PinEdge NearestEdge(PinRect frame, PinRect visible)
    {
        var distances = new (PinEdge Edge, double Distance)[]
        {
            (PinEdge.Left, frame.X - visible.X),
            (PinEdge.Right, visible.Right - frame.Right),
            (PinEdge.Top, frame.Y - visible.Y + 1),
        };
        return distances.MinBy(d => d.Distance).Edge;
    }

    public static (double Width, double Height) RestingTabSize(PinEdge edge) =>
        edge.IsVertical() ? (TabThickness, TabLength) : (TabLength, TabThickness);

    /// <summary>悬停探出的尺寸：缩略图按比例装进 132×96，并且不短于静止条。</summary>
    public static (double Width, double Height) PeekTabSize(PinEdge edge, double imageWidth, double imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0) return (PeekMaxWidth, PeekMaxHeight);
        var scale = Math.Min(PeekMaxWidth / imageWidth, PeekMaxHeight / imageHeight);
        double w = imageWidth * scale, h = imageHeight * scale;
        if (edge.IsVertical()) { h = Math.Max(h, TabLength); w = Math.Max(w, 40); }
        else { w = Math.Max(w, TabLength); h = Math.Max(h, 40); }
        return (Math.Round(w), Math.Round(h));
    }

    /// <summary>折叠条的位置：贴住屏幕边缘，沿边居中于钉图，并夹在可见区内。</summary>
    public static PinRect TabFrame(PinEdge edge, double width, double height, PinRect pin, PinRect screen, PinRect visible)
    {
        if (edge.IsVertical())
        {
            var lo = visible.Y + TabMargin;
            var hi = Math.Max(lo, visible.Bottom - height - TabMargin);
            var y = Math.Clamp(pin.CenterY - height / 2, lo, hi);
            var x = edge == PinEdge.Left ? screen.X : screen.Right - width;
            return new PinRect(Math.Round(x), Math.Round(y), width, height);
        }
        var loX = visible.X + TabMargin;
        var hiX = Math.Max(loX, visible.Right - width - TabMargin);
        return new PinRect(Math.Round(Math.Clamp(pin.CenterX - width / 2, loX, hiX)), Math.Round(visible.Y), width, height);
    }

    /// <summary>展开后的钉图位置：离开被折叠的边 RestoreInset，整体留在可见区内。</summary>
    public static PinRect RestoredFrame(PinRect pin, PinEdge edge, PinRect visible)
    {
        var x = pin.X;
        var y = pin.Y;
        switch (edge)
        {
            case PinEdge.Left: x = visible.X + RestoreInset; break;
            case PinEdge.Right: x = visible.Right - pin.Width - RestoreInset; break;
            case PinEdge.Top: y = visible.Y + RestoreInset; break;
        }
        x = Math.Clamp(x, visible.X, Math.Max(visible.X, visible.Right - pin.Width));
        y = Math.Clamp(y, visible.Y, Math.Max(visible.Y, visible.Bottom - pin.Height));
        return pin with { X = x, Y = y };
    }

    /// <summary>该边外侧是否紧挨另一块屏幕，并且与窗口在沿边方向上有重叠。</summary>
    private static bool HasNeighbor(PinEdge edge, PinRect screen, PinRect frame, IReadOnlyList<PinRect> others) =>
        others.Any(o => edge switch
        {
            PinEdge.Left => Math.Abs(o.Right - screen.X) <= 1 && o.Bottom > frame.Y && o.Y < frame.Bottom,
            PinEdge.Right => Math.Abs(o.X - screen.Right) <= 1 && o.Bottom > frame.Y && o.Y < frame.Bottom,
            _ => Math.Abs(o.Bottom - screen.Y) <= 1 && o.Right > frame.X && o.X < frame.Right,
        });
}

// ============================================================
// MARK: - Right-edge stacked Pin Shelf (v0.5)
// ============================================================

/// <summary>右侧统一堆叠暂存架（Pin Shelf）的纯几何布局与吸附规则，与 macOS QuickAccessPinShelfLayout 同源。</summary>
public static class PinShelfLayout
{
    public const double CollapsedWidth = 54;
    public const double ExpandedWidth = 272;
    public const double ExpandedRightInset = 12;
    public const double ShadowLeadingMargin = 24;
    public const double ShadowVerticalMargin = 18;
    public const double ScreenVerticalMargin = 14;
    public const double RightSnapTolerance = 12;

    private const double HeaderHeight = 42;
    private const double FooterHeight = 48;
    private const double CardHeight = 104;
    private const double CardSpacing = 8;
    private const double ListPadding = 16;
    private const double MaxExpandedHeight = 560;

    public static (double Width, double Height) CollapsedSize(int itemCount)
    {
        var count = Math.Max(itemCount, 1);
        var extraLayers = Math.Min(count - 1, 2);
        return (CollapsedWidth, 96 + extraLayers * 8);
    }

    public static (double Width, double Height) ExpandedSize(int itemCount, double visibleHeight)
    {
        var count = Math.Max(itemCount, 1);
        var listHeight = count * CardHeight + Math.Max(count - 1, 0) * CardSpacing + ListPadding;
        var desired = HeaderHeight + listHeight + FooterHeight;
        var maxAllowed = Math.Max(240, Math.Min(MaxExpandedHeight, visibleHeight - ScreenVerticalMargin * 2));
        return (ExpandedWidth, Math.Round(Math.Clamp(desired, 224, maxAllowed)));
    }

    public static PinRect PanelFrame(int itemCount, bool isExpanded, double? anchorY, PinRect screen, PinRect visible)
    {
        var (w, h) = isExpanded ? ExpandedSize(itemCount, visible.Height) : CollapsedSize(itemCount);
        var centerY = anchorY ?? visible.CenterY;
        var minY = visible.Y + ScreenVerticalMargin;
        var maxY = Math.Max(minY, visible.Bottom - h - ScreenVerticalMargin);
        var y = Math.Clamp(centerY - h / 2, minY, maxY);
        var x = isExpanded ? screen.Right - w - ExpandedRightInset : screen.Right - w;
        return new PinRect(Math.Round(x), Math.Round(y), w, h);
    }

    public static PinRect EnvelopeFrame(int itemCount, double? anchorY, PinRect screen, PinRect visible)
    {
        var expanded = PanelFrame(itemCount, isExpanded: true, anchorY, screen, visible);
        var width = ExpandedWidth + ExpandedRightInset + ShadowLeadingMargin;
        var minY = Math.Max(visible.Y, expanded.Y - ShadowVerticalMargin);
        var maxY = Math.Min(visible.Bottom, expanded.Bottom + ShadowVerticalMargin);
        var height = Math.Max(expanded.Height, maxY - minY);
        return new PinRect(Math.Round(screen.Right - width), Math.Round(minY), Math.Round(width), Math.Round(height));
    }

    /// <summary>屏幕或工作区变化时，将暂存架垂直锚点夹紧到目标工作区范围内。</summary>
    public static double ClampAnchorY(double? currentAnchorY, double? preferredAnchorY, PinRect previousWorkArea, PinRect nextWorkArea)
    {
        var changed = previousWorkArea != nextWorkArea;
        var candidate = currentAnchorY is null
            ? (preferredAnchorY ?? nextWorkArea.CenterY)
            : changed
                ? (preferredAnchorY ?? currentAnchorY.Value)
                : currentAnchorY.Value;
        var minY = nextWorkArea.Y + ScreenVerticalMargin;
        var maxY = Math.Max(minY, nextWorkArea.Bottom - ScreenVerticalMargin);
        return Math.Clamp(candidate, minY, maxY);
    }

    /// <summary>拖动钉图结束时判断是否磁吸收纳进右侧暂存架；右侧紧挨副屏时不误触发。</summary>
    public static bool ShouldSnapToRightShelf(PinRect frame, PinRect screen, PinRect visible, IReadOnlyList<PinRect>? otherScreens = null)
    {
        if (frame.Width >= visible.Width * 0.9) return false;
        var others = otherScreens ?? [];
        var hasRightNeighbor = others.Any(o => Math.Abs(o.X - screen.Right) <= 1 && o.Bottom > frame.Y && o.Y < frame.Bottom);
        return !hasRightNeighbor && frame.Right >= screen.Right - RightSnapTolerance;
    }
}

/// <summary>清理暂存架拖出时留在临时目录的过期 PNG；正在被外部应用占用的文件静默跳过。</summary>
public static class PinShelfTempCleanup
{
    public static readonly TimeSpan StaleAge = TimeSpan.FromMinutes(10);

    public static int Prune(string directory, DateTime utcNow, TimeSpan maxAge)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return 0;
        var cutoff = maxAge <= TimeSpan.Zero ? DateTime.MaxValue : utcNow - maxAge;
        var deleted = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.png"))
            {
                try
                {
                    if (maxAge <= TimeSpan.Zero || File.GetLastWriteTimeUtc(file) < cutoff)
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // 目标应用仍在读取拖拽文件时跳过
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return deleted;
        }
        return deleted;
    }
}

/// <summary>暂存架多选顺序管理：保留点击先后顺序，提供 1-based 编号与批量拖出目标解析。</summary>
public sealed class PinShelfSelection<TId> where TId : notnull
{
    private readonly List<TId> order = [];
    private readonly HashSet<TId> set = [];

    public IReadOnlyList<TId> SelectedOrder => order;
    public int Count => order.Count;
    public bool Contains(TId id) => set.Contains(id);

    public int? SelectionNumber(TId id)
    {
        var idx = order.IndexOf(id);
        return idx >= 0 ? idx + 1 : null;
    }

    public void Toggle(TId id)
    {
        if (set.Remove(id)) order.Remove(id);
        else { set.Add(id); order.Add(id); }
    }

    public void Remove(TId id)
    {
        if (set.Remove(id)) order.Remove(id);
    }

    public void Clear()
    {
        set.Clear();
        order.Clear();
    }

    public void ToggleSelectAll(IReadOnlyList<TId> allIds)
    {
        if (allIds.Count > 0 && set.Count == allIds.Count) { Clear(); return; }
        Clear();
        foreach (var id in allIds) { if (set.Add(id)) order.Add(id); }
    }

    public IReadOnlyList<TId> ActionTargets(IReadOnlyList<TId> allIds)
    {
        if (order.Count == 0) return allIds;
        var allSet = new HashSet<TId>(allIds);
        var resolved = order.Where(allSet.Contains).ToList();
        return resolved.Count > 0 ? resolved : allIds;
    }

    public IReadOnlyList<TId> DragTargets(TId startedFrom, IReadOnlyList<TId> allIds) =>
        set.Contains(startedFrom) && set.Count > 1 ? ActionTargets(allIds) : [startedFrom];
}

// ============================================================
// MARK: - Responsive Chrome Density
// ============================================================

/// <summary>钉图根据当前显示尺寸自动切换的三档控件密度（与 macOS 保持一致）。</summary>
public enum PinChromeDensity { Full, Compact, Micro }

public static class PinChromeLayout
{
    public static PinChromeDensity Resolve(double viewportWidth, double viewportHeight)
    {
        if (viewportWidth >= 240 && viewportHeight >= 220) return PinChromeDensity.Full;
        if (viewportWidth >= 140 && viewportHeight >= 100) return PinChromeDensity.Compact;
        return PinChromeDensity.Micro;
    }
}

// ============================================================
// MARK: - Keys & HUD
// ============================================================

public enum PinKey { TranslateText, OpacityDown, OpacityUp, Collapse, RecognizeText, ToggleBeautify, ToggleAnnotate }

public static class PinKeys
{
    /// <summary>钉图获得焦点时的单键命令：T 翻译文字、[ ] 透明度、E 收纳至右侧架、O 识别文字、B 边框美化、A 原地标注。带 Ctrl/Alt 的组合不算。</summary>
    public static PinKey? Resolve(string key, bool ctrl, bool alt) => ctrl || alt ? null : key.ToUpperInvariant() switch
    {
        "T" => PinKey.TranslateText,
        "OEMOPENBRACKETS" or "[" => PinKey.OpacityDown,
        "OEM6" or "OEMCLOSEBRACKETS" or "]" => PinKey.OpacityUp,
        "E" => PinKey.Collapse,
        "O" => PinKey.RecognizeText,
        "B" => PinKey.ToggleBeautify,
        "A" => PinKey.ToggleAnnotate,
        _ => null,
    };
}

public enum PinHudKind { Opacity, Zoom, Recognizing, CopiedText, NoText, Beautify, Annotated }

public readonly record struct PinHud(PinHudKind Kind, int Value = 0, bool Flag = false)
{
    /// <summary>显示时长。识别中一直显示，直到结果替换它。</summary>
    public TimeSpan? Duration => Kind switch
    {
        PinHudKind.Recognizing => null,
        PinHudKind.CopiedText or PinHudKind.NoText => TimeSpan.FromSeconds(1.6),
        _ => TimeSpan.FromSeconds(1.1),
    };
}

// ============================================================
// MARK: - In-place annotation toolbar layout
// ============================================================

/// <summary>钉图外挂标注悬浮条定位规则（Y 向下）：优先停在钉图正下方，贴底自动翻到正上方并夹紧到工作区内。</summary>
public static class PinAnnotateToolbarLayout
{
    public readonly record struct ToolbarPlacement(PinRect Frame, bool PlacedAbove);

    public static ToolbarPlacement Place(
        PinRect pinFrame,
        double toolbarWidth,
        double toolbarHeight,
        PinRect workArea,
        double gap = 8,
        double margin = 8)
    {
        var minX = workArea.X + margin;
        var maxX = Math.Max(minX, workArea.Right - margin - toolbarWidth);
        var x = Math.Clamp(pinFrame.CenterX - toolbarWidth / 2, minX, maxX);

        var minY = workArea.Y + margin;
        var maxY = Math.Max(minY, workArea.Bottom - margin - toolbarHeight);

        var belowY = pinFrame.Bottom + gap;
        bool placedAbove;
        double idealY;
        if (belowY + toolbarHeight <= workArea.Bottom - margin)
        {
            placedAbove = false;
            idealY = belowY;
        }
        else
        {
            var aboveY = pinFrame.Y - gap - toolbarHeight;
            if (aboveY >= minY)
            {
                placedAbove = true;
                idealY = aboveY;
            }
            else
            {
                var spaceBelow = workArea.Bottom - pinFrame.Bottom;
                var spaceAbove = pinFrame.Y - workArea.Y;
                placedAbove = spaceAbove > spaceBelow;
                idealY = placedAbove ? aboveY : belowY;
            }
        }

        var y = Math.Clamp(idealY, minY, maxY);
        return new ToolbarPlacement(new PinRect(x, y, toolbarWidth, toolbarHeight), placedAbove);
    }
}
