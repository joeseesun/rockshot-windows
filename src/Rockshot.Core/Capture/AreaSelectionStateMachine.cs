/**
 * [INPUT]: 无外部依赖，仅使用标准数学与值类型
 * [OUTPUT]: PixelRect、AreaSelectionPhase、AreaSelectionOutcomeKind、AreaSelectionOutcome、AreaSelectionStateMachine
 * [POS]: 区域截图选区交互的纯业务状态机。彻底隔离「悬停吸附窗口」与「用户手动框选」两种状态，
 *        防止松手前后的 MouseMove(LeftButton=Released)、快速拖放、孤立 MouseUp 或 LostMouseCapture
 *        把用户拖出的选区覆写成下方整窗。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Capture;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public static readonly PixelRect Empty = new(0, 0, 0, 0);

    public bool IsEmpty => Width <= 0 || Height <= 0;
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Contains(int x, int y) => x >= X && y >= Y && x < Right && y < Bottom;

    public PixelRect Intersect(PixelRect other)
    {
        var left = Math.Max(X, other.X);
        var top = Math.Max(Y, other.Y);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);
        return right <= left || bottom <= top
            ? Empty
            : new PixelRect(left, top, right - left, bottom - top);
    }
}

public enum AreaSelectionPhase
{
    Hovering,
    PendingDrag,
    Dragging,
}

public enum AreaSelectionInteractionMode
{
    ManualRegion,
    WindowOnly,
}

public enum AreaSelectionOutcomeKind
{
    DraggedRegion,
    SnappedWindow,
    FullMonitor,
}

public readonly record struct AreaSelectionOutcome(
    AreaSelectionOutcomeKind Kind,
    PixelRect Rect,
    int? WindowIndex);

/// <summary>单个显示器覆盖窗上的区域选区状态机（全部坐标为虚拟屏物理像素）。</summary>
public sealed class AreaSelectionStateMachine
{
    private readonly PixelRect monitorBounds;
    private readonly double dragThreshold;
    private double dragStartX;
    private double dragStartY;

    public AreaSelectionStateMachine(PixelRect monitorBounds, double dragThreshold = 4.0)
    {
        this.monitorBounds = monitorBounds;
        this.dragThreshold = Math.Max(0, dragThreshold);
    }

    public AreaSelectionPhase Phase { get; private set; } = AreaSelectionPhase.Hovering;

    /// <summary>当前交互模式：自由框选（悬停可自动吸附）或纯窗口模式（A / 拖拽前 Space 切换）。</summary>
    public AreaSelectionInteractionMode InteractionMode { get; private set; } = AreaSelectionInteractionMode.ManualRegion;

    /// <summary>切换交互模式；拖拽进行中拒绝切换，防止中断框选。</summary>
    public bool SetInteractionMode(AreaSelectionInteractionMode next)
    {
        if (Phase == AreaSelectionPhase.Dragging) return false;
        if (InteractionMode == next) return true;
        InteractionMode = next;
        Phase = AreaSelectionPhase.Hovering;
        DragRect = null;
        return true;
    }

    public bool ToggleWindowMode() =>
        SetInteractionMode(InteractionMode == AreaSelectionInteractionMode.WindowOnly
            ? AreaSelectionInteractionMode.ManualRegion
            : AreaSelectionInteractionMode.WindowOnly);

    /// <summary>悬停态命中的窗口区域（已裁剪到当前显示器内）；一旦进入拖拽即清空。</summary>
    public PixelRect? HoveredBounds { get; private set; }

    /// <summary>悬停态命中的窗口索引（对应调用方的 windows 列表）。</summary>
    public int? HoveredWindowIndex { get; private set; }

    /// <summary>手动拖拽态产生的精确选区；与 HoveredBounds 物理隔离，绝不互相覆盖。</summary>
    public PixelRect? DragRect { get; private set; }

    /// <summary>当前应在遮罩与蓝框上渲染的选区。</summary>
    public PixelRect? ActiveVisualRect => Phase == AreaSelectionPhase.Dragging ? DragRect : HoveredBounds;

    public bool IsDragging => Phase == AreaSelectionPhase.Dragging;

    public (double X, double Y) DragStart => (dragStartX, dragStartY);

    /// <summary>Space 平移选区时同步更新当前拖拽框与锚点，确保松开 Space 后继续缩放不跳变。</summary>
    public void ApplyTranslatedDrag(PixelRect translated, double newDragStartX, double newDragStartY)
    {
        if (Phase != AreaSelectionPhase.Dragging) return;
        DragRect = translated;
        dragStartX = ClampX(newDragStartX);
        dragStartY = ClampY(newDragStartY);
    }

    /// <summary>立即结算当前有效拖拽框或悬停窗口（供 T 键立即贴图或按住 Space 松手时使用）。</summary>
    public AreaSelectionOutcome? CommitActiveSelection(int minDragSize = 4)
    {
        if (Phase == AreaSelectionPhase.Dragging && DragRect is { } rect && rect.Width >= minDragSize && rect.Height >= minDragSize)
        {
            Reset();
            return new AreaSelectionOutcome(AreaSelectionOutcomeKind.DraggedRegion, rect, null);
        }
        if (HoveredBounds is { IsEmpty: false } snapped && HoveredWindowIndex is { } idx)
        {
            Reset();
            return new AreaSelectionOutcome(AreaSelectionOutcomeKind.SnappedWindow, snapped, idx);
        }
        return null;
    }

    /// <summary>仅在 Hovering 态更新悬停窗口；按下/拖拽期间忽略，避免任何异步刷新污染选区。</summary>
    public void UpdateHover(PixelRect? windowBounds, int? windowIndex)
    {
        if (Phase != AreaSelectionPhase.Hovering) return;
        UpdateHoverInternal(windowBounds, windowIndex);
    }

    private void UpdateHoverInternal(PixelRect? windowBounds, int? windowIndex)
    {
        if (windowBounds is { } wb)
        {
            var clipped = wb.Intersect(monitorBounds);
            if (!clipped.IsEmpty)
            {
                HoveredBounds = clipped;
                HoveredWindowIndex = windowIndex;
                return;
            }
        }

        HoveredBounds = null;
        HoveredWindowIndex = null;
    }

    public void ClearHover()
    {
        if (Phase != AreaSelectionPhase.Hovering) return;
        HoveredBounds = null;
        HoveredWindowIndex = null;
    }

    public void OnPointerDown(double screenX, double screenY)
    {
        dragStartX = ClampX(screenX);
        dragStartY = ClampY(screenY);
        DragRect = null;
        Phase = AreaSelectionPhase.PendingDrag;
    }

    public void OnPointerMove(
        double screenX,
        double screenY,
        bool leftButtonPressed,
        PixelRect? hoveredWindowBounds,
        int? hoveredWindowIndex)
    {
        if (Phase == AreaSelectionPhase.Hovering)
        {
            UpdateHover(hoveredWindowBounds, hoveredWindowIndex);
            return;
        }

        if (InteractionMode == AreaSelectionInteractionMode.WindowOnly)
        {
            UpdateHoverInternal(hoveredWindowBounds, hoveredWindowIndex);
            return;
        }

        // 关键保护：处于 PendingDrag / Dragging 时，即便松手瞬间先收到 LeftButton=Released 的 MouseMove，
        // 也绝不回落到窗口悬停吸附，保留当前拖拽选区等待 OnPointerUp / OnCaptureLost 正常结算。
        if (!leftButtonPressed) return;

        var clampedX = ClampX(screenX);
        var clampedY = ClampY(screenY);

        if (Phase == AreaSelectionPhase.PendingDrag &&
            (Math.Abs(clampedX - dragStartX) > dragThreshold || Math.Abs(clampedY - dragStartY) > dragThreshold))
        {
            Phase = AreaSelectionPhase.Dragging;
            HoveredBounds = null;
            HoveredWindowIndex = null;
        }

        if (Phase == AreaSelectionPhase.Dragging)
        {
            DragRect = ComputeClampedRect(dragStartX, dragStartY, clampedX, clampedY);
        }
    }

    /// <summary>
    /// 结算一次左键松开。若本窗口未经历配对 OnPointerDown（孤立 MouseUp），返回 null 忽略。
    /// </summary>
    public AreaSelectionOutcome? OnPointerUp(double screenX, double screenY)
    {
        if (Phase == AreaSelectionPhase.Hovering) return null;

        if (InteractionMode == AreaSelectionInteractionMode.WindowOnly)
        {
            if (HoveredBounds is { IsEmpty: false } snappedWindow && HoveredWindowIndex is { } wIdx)
            {
                Reset();
                return new AreaSelectionOutcome(AreaSelectionOutcomeKind.SnappedWindow, snappedWindow, wIdx);
            }
            Reset();
            return new AreaSelectionOutcome(AreaSelectionOutcomeKind.FullMonitor, monitorBounds, null);
        }

        var clampedX = ClampX(screenX);
        var clampedY = ClampY(screenY);
        var crossedThreshold = Phase == AreaSelectionPhase.Dragging ||
                               Math.Abs(clampedX - dragStartX) > dragThreshold ||
                               Math.Abs(clampedY - dragStartY) > dragThreshold;

        if (crossedThreshold)
        {
            var finalRect = ComputeClampedRect(dragStartX, dragStartY, clampedX, clampedY);
            if ((finalRect.Width < 2 || finalRect.Height < 2) && DragRect is { Width: >= 2, Height: >= 2 } lastValid)
            {
                finalRect = lastValid;
            }

            if (finalRect.Width >= 2 && finalRect.Height >= 2)
            {
                Reset();
                return new AreaSelectionOutcome(AreaSelectionOutcomeKind.DraggedRegion, finalRect, null);
            }
        }

        if (HoveredBounds is { IsEmpty: false } snapped && HoveredWindowIndex is { } idx)
        {
            Reset();
            return new AreaSelectionOutcome(AreaSelectionOutcomeKind.SnappedWindow, snapped, idx);
        }

        Reset();
        return new AreaSelectionOutcome(AreaSelectionOutcomeKind.FullMonitor, monitorBounds, null);
    }

    /// <summary>鼠标捕获意外丢失时：若左键已松开且已有有效拖拽框，则直接按拖拽框结算。</summary>
    public AreaSelectionOutcome? OnCaptureLost(bool leftButtonStillPressed)
    {
        if (leftButtonStillPressed) return null;
        if (Phase == AreaSelectionPhase.Dragging && DragRect is { Width: >= 2, Height: >= 2 } rect)
        {
            Reset();
            return new AreaSelectionOutcome(AreaSelectionOutcomeKind.DraggedRegion, rect, null);
        }

        if (Phase == AreaSelectionPhase.PendingDrag)
        {
            Phase = AreaSelectionPhase.Hovering;
            DragRect = null;
        }
        return null;
    }

    private void Reset()
    {
        Phase = AreaSelectionPhase.Hovering;
        DragRect = null;
        HoveredBounds = null;
        HoveredWindowIndex = null;
    }

    private double ClampX(double x) => Math.Clamp(x, monitorBounds.X, monitorBounds.Right);
    private double ClampY(double y) => Math.Clamp(y, monitorBounds.Y, monitorBounds.Bottom);

    private static PixelRect ComputeClampedRect(double x1, double y1, double x2, double y2)
    {
        var left = (int)Math.Floor(Math.Min(x1, x2));
        var top = (int)Math.Floor(Math.Min(y1, y2));
        var right = (int)Math.Ceiling(Math.Max(x1, x2));
        var bottom = (int)Math.Ceiling(Math.Max(y1, y2));
        return new PixelRect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }
}
