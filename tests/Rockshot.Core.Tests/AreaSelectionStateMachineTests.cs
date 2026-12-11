using Rockshot.Core.Capture;
using Xunit;

namespace Rockshot.Core.Tests;

public class AreaSelectionStateMachineTests
{
    private static readonly PixelRect Monitor = new(0, 0, 1920, 1080);
    private static readonly PixelRect AppWindow = new(100, 80, 1400, 900);

    [Fact]
    public void ReleaseMoveBeforeMouseUp_DoesNotOverwriteDraggedRegionWithHoveredWindow()
    {
        // 精准复现用户反馈：先悬停在某软件窗口上，拖出局部区域，松手瞬间收到一条 LeftButton=Released 的 MouseMove，
        // 随后 OnPointerUp 必须返回用户拖出的局部区域，绝不能被整窗覆写。
        var sm = new AreaSelectionStateMachine(Monitor);
        sm.OnPointerMove(300, 200, leftButtonPressed: false, AppWindow, 0);
        Assert.Equal(AppWindow, sm.ActiveVisualRect);

        sm.OnPointerDown(300, 200);
        sm.OnPointerMove(520, 380, leftButtonPressed: true, AppWindow, 0);
        Assert.True(sm.IsDragging);
        Assert.Equal(new PixelRect(300, 200, 220, 180), sm.ActiveVisualRect);

        // 松手瞬间 WPF 常先派发一条 LeftButton=false 的 MouseMove
        sm.OnPointerMove(521, 381, leftButtonPressed: false, AppWindow, 0);
        Assert.True(sm.IsDragging);
        Assert.Equal(new PixelRect(300, 200, 220, 180), sm.ActiveVisualRect);

        var outcome = sm.OnPointerUp(521, 381);
        Assert.NotNull(outcome);
        Assert.Equal(AreaSelectionOutcomeKind.DraggedRegion, outcome.Value.Kind);
        Assert.Null(outcome.Value.WindowIndex);
        Assert.Equal(new PixelRect(300, 200, 221, 181), outcome.Value.Rect);
    }

    [Fact]
    public void FastDragWithoutIntermediateMove_StillCapturesDraggedRegionOnUp()
    {
        // 快速拖选或输入合并时，OnPointerDown 后直接到达远处的 OnPointerUp，仍应识别为框选区域而非整窗
        var sm = new AreaSelectionStateMachine(Monitor);
        sm.OnPointerMove(250, 250, leftButtonPressed: false, AppWindow, 0);

        sm.OnPointerDown(250, 250);
        var outcome = sm.OnPointerUp(650, 500);

        Assert.NotNull(outcome);
        Assert.Equal(AreaSelectionOutcomeKind.DraggedRegion, outcome.Value.Kind);
        Assert.Equal(new PixelRect(250, 250, 400, 250), outcome.Value.Rect);
    }

    [Fact]
    public void OrphanPointerUpWithoutPointerDown_IsIgnored()
    {
        // 未按下就收到残留左键抬起（如刚点完托盘菜单），绝不能误截下方整个窗口
        var sm = new AreaSelectionStateMachine(Monitor);
        sm.OnPointerMove(400, 400, leftButtonPressed: false, AppWindow, 0);

        var outcome = sm.OnPointerUp(400, 400);

        Assert.Null(outcome);
        Assert.Equal(AreaSelectionPhase.Hovering, sm.Phase);
    }

    [Fact]
    public void StationaryClickOnWindow_StillSnapsWindow()
    {
        var sm = new AreaSelectionStateMachine(Monitor);
        sm.OnPointerMove(400, 400, leftButtonPressed: false, AppWindow, 0);

        sm.OnPointerDown(400, 400);
        sm.OnPointerMove(402, 401, leftButtonPressed: true, AppWindow, 0); // <= 4px 阈值
        var outcome = sm.OnPointerUp(402, 401);

        Assert.NotNull(outcome);
        Assert.Equal(AreaSelectionOutcomeKind.SnappedWindow, outcome.Value.Kind);
        Assert.Equal(0, outcome.Value.WindowIndex);
        Assert.Equal(AppWindow, outcome.Value.Rect);
    }

    [Fact]
    public void CaptureLostAfterDragRelease_FinalizesDraggedRegion()
    {
        var sm = new AreaSelectionStateMachine(Monitor);
        sm.OnPointerMove(200, 200, leftButtonPressed: false, AppWindow, 0);
        sm.OnPointerDown(200, 200);
        sm.OnPointerMove(450, 360, leftButtonPressed: true, AppWindow, 0);

        var outcome = sm.OnCaptureLost(leftButtonStillPressed: false);

        Assert.NotNull(outcome);
        Assert.Equal(AreaSelectionOutcomeKind.DraggedRegion, outcome.Value.Kind);
        Assert.Equal(new PixelRect(200, 200, 250, 160), outcome.Value.Rect);
    }

    [Fact]
    public void UpdateHoverDuringDrag_IsNoOp()
    {
        var sm = new AreaSelectionStateMachine(Monitor);
        sm.OnPointerDown(120, 120);
        sm.OnPointerMove(320, 260, leftButtonPressed: true, AppWindow, 0);

        sm.UpdateHover(AppWindow, 0);

        Assert.Equal(new PixelRect(120, 120, 200, 140), sm.ActiveVisualRect);
        Assert.Null(sm.HoveredBounds);
    }

    [Fact]
    public void StationaryClickOnEmptyDesktop_CapturesFullMonitor()
    {
        var sm = new AreaSelectionStateMachine(Monitor);
        sm.OnPointerMove(10, 10, leftButtonPressed: false, null, null);
        sm.OnPointerDown(10, 10);
        var outcome = sm.OnPointerUp(10, 10);

        Assert.NotNull(outcome);
        Assert.Equal(AreaSelectionOutcomeKind.FullMonitor, outcome.Value.Kind);
        Assert.Equal(Monitor, outcome.Value.Rect);
    }

    [Fact]
    public void WindowOnlyMode_JitteryClickStillSnapsWindowAndNeverDrags()
    {
        var sm = new AreaSelectionStateMachine(Monitor);
        Assert.True(sm.ToggleWindowMode());
        Assert.Equal(AreaSelectionInteractionMode.WindowOnly, sm.InteractionMode);

        sm.OnPointerMove(150, 150, leftButtonPressed: false, AppWindow, 0);
        sm.OnPointerDown(150, 150);
        // Move well past DragThreshold while mouse button is down: WindowOnly must keep window snap.
        sm.OnPointerMove(260, 240, leftButtonPressed: true, AppWindow, 0);
        Assert.False(sm.IsDragging);

        var outcome = sm.OnPointerUp(260, 240);
        Assert.NotNull(outcome);
        Assert.Equal(AreaSelectionOutcomeKind.SnappedWindow, outcome.Value.Kind);
        Assert.Equal(AppWindow, outcome.Value.Rect);
        Assert.Equal(0, outcome.Value.WindowIndex);
    }

    [Fact]
    public void ToggleWindowMode_RefusedWhileDragging()
    {
        var sm = new AreaSelectionStateMachine(Monitor);
        sm.OnPointerDown(100, 100);
        sm.OnPointerMove(240, 220, leftButtonPressed: true, AppWindow, 0);
        Assert.True(sm.IsDragging);

        Assert.False(sm.ToggleWindowMode());
        Assert.Equal(AreaSelectionInteractionMode.ManualRegion, sm.InteractionMode);
    }
}
