/**
 * [INPUT]: 依赖 Rockshot.Core.Pin（PinRules）、Rockshot.Core.Media（MicLevel、MutedMicGuard、InlineDiscardGuard）
 * [OUTPUT]: 超级钉图透明度、穿透账本、像素网格、滚轮缩放、贴边折叠几何、单键命令；录屏电平、静音提醒、重录删除确认的测试
 * [POS]: 超级钉图与录屏防翻车的回归测试，数值与 macOS 版一致。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Rockshot.Core.Pin;

namespace Rockshot.Core.Tests;

public class PinAndRecordingGuardTests
{
    private static readonly PinRect Screen = new(0, 0, 1920, 1080);
    private static readonly PinRect Visible = new(0, 0, 1920, 1040);

    // ============================================================
    // MARK: - Pin
    // ============================================================

    [Fact]
    public void OpacitySnapsAndClamps()
    {
        Assert.Equal(0.65, PinOpacity.Adjust(0.7, -PinOpacity.Step));
        Assert.Equal(PinOpacity.Minimum, PinOpacity.Adjust(0.16, -0.05));
        Assert.Equal(1, PinOpacity.Adjust(1, 0.05));
        Assert.Equal(65, PinOpacity.Percent(0.649999));
        Assert.Equal(1, PinOpacity.Clamp(double.NaN));
    }

    [Fact]
    public void GhostSessionRestoresOpacity()
    {
        var ghost = new PinGhostSession();
        Assert.Equal(0.5, ghost.Enter(1));
        Assert.True(ghost.IsActive);
        Assert.Equal(1, ghost.Exit(0.3));
        Assert.False(ghost.IsActive);
        Assert.Equal(0.4, ghost.Enter(0.4));     // 已调低的保持原值
        Assert.Equal(0.4, ghost.Exit(0.9));
        Assert.Equal(new PinRect(328, 100, 72, 40), PinGhostMetrics.HotZone(new PinRect(100, 100, 300, 200)));
    }

    [Fact]
    public void LoupeAndWheelZoom()
    {
        Assert.False(PinLoupe.ShowsGrid(2.9, 10));
        Assert.True(PinLoupe.ShowsGrid(3, 5));
        Assert.False(PinLoupe.ShowsGrid(4, 4.9));
        Assert.Equal(6, PinLoupe.CellSize(600, 100));
        var up = PinScrollZoom.Apply(1, 120);
        Assert.Equal(1.12, up, 6);
        Assert.Equal(1, PinScrollZoom.Apply(up, -120), 6);           // 对数对称
        Assert.Equal(Math.Pow(1.12, 3), PinScrollZoom.Apply(1, 1200), 6); // 最多 3 格
        Assert.Equal(PinScrollZoom.MaxZoom, PinScrollZoom.Apply(15, 360));
        Assert.Equal(0.05, PinScrollZoom.MinZoom);
        Assert.Equal(PinScrollZoom.MinZoom, PinScrollZoom.Apply(0.06, -360));
    }

    [Fact]
    public void PinChromeLayoutResolvesFullCompactAndMicro()
    {
        Assert.Equal(PinChromeDensity.Full, PinChromeLayout.Resolve(240, 220));
        Assert.Equal(PinChromeDensity.Full, PinChromeLayout.Resolve(600, 400));
        Assert.Equal(PinChromeDensity.Compact, PinChromeLayout.Resolve(239, 220));
        Assert.Equal(PinChromeDensity.Compact, PinChromeLayout.Resolve(140, 100));
        Assert.Equal(PinChromeDensity.Micro, PinChromeLayout.Resolve(139, 100));
        Assert.Equal(PinChromeDensity.Micro, PinChromeLayout.Resolve(160, 99));
        Assert.Equal(PinChromeDensity.Micro, PinChromeLayout.Resolve(80, 48));
    }

    [Fact]
    public void CollapseEdgeRules()
    {
        Assert.Equal(PinEdge.Left, PinEdgeLayout.CollapseEdge(new PinRect(-20, 300, 400, 300), Screen, Visible));
        Assert.Equal(PinEdge.Right, PinEdgeLayout.CollapseEdge(new PinRect(1530, 300, 400, 300), Screen, Visible));
        Assert.Null(PinEdgeLayout.CollapseEdge(new PinRect(200, 300, 400, 300), Screen, Visible));
        // 顶边：窗口贴顶且指针推到顶部
        var top = new PinRect(600, 0, 400, 300);
        Assert.Null(PinEdgeLayout.CollapseEdge(top, Screen, Visible, pointer: (800, 200)));
        Assert.Equal(PinEdge.Top, PinEdgeLayout.CollapseEdge(top, Screen, Visible, pointer: (800, 2)));
        // 左边紧挨另一块屏幕：不是屏幕边缘
        Assert.Null(PinEdgeLayout.CollapseEdge(new PinRect(-20, 300, 400, 300), Screen, Visible, [new PinRect(-1920, 0, 1920, 1080)]));
        // 几乎铺满的钉图不折叠
        Assert.Null(PinEdgeLayout.CollapseEdge(new PinRect(-10, 0, 1800, 300), Screen, Visible));
        // 角落并列时左右优先
        Assert.Equal(PinEdge.Left, PinEdgeLayout.CollapseEdge(new PinRect(0, 0, 400, 300), Screen, Visible, pointer: (5, 0)));
        Assert.Equal(PinEdge.Top, PinEdgeLayout.NearestEdge(new PinRect(800, 10, 300, 200), Visible));
        Assert.Equal(PinEdge.Right, PinEdgeLayout.NearestEdge(new PinRect(1600, 400, 300, 200), Visible));
    }

    [Fact]
    public void TabAndRestoreGeometry()
    {
        Assert.Equal((8.0, 72.0), PinEdgeLayout.RestingTabSize(PinEdge.Left));
        Assert.Equal((72.0, 8.0), PinEdgeLayout.RestingTabSize(PinEdge.Top));
        Assert.Equal((132.0, 72.0), PinEdgeLayout.PeekTabSize(PinEdge.Right, 1320, 330)); // 高度不短于静止条
        var pin = new PinRect(1700, 1000, 400, 300);
        Assert.Equal(new PinRect(1912, 960, 8, 72), PinEdgeLayout.TabFrame(PinEdge.Right, 8, 72, pin, Screen, Visible)); // 夹在可见区内
        Assert.Equal(new PinRect(1504, 740, 400, 300), PinEdgeLayout.RestoredFrame(pin, PinEdge.Right, Visible));
        Assert.Equal(16, PinEdgeLayout.RestoredFrame(new PinRect(-300, 50, 400, 300), PinEdge.Top, Visible).Y);
    }

    [Fact]
    public void SingleKeyCommands()
    {
        Assert.Equal(PinKey.TranslateText, PinKeys.Resolve("T", false, false));
        Assert.Equal(PinKey.TranslateText, PinKeys.Resolve("t", false, false));
        Assert.Equal(PinKey.OpacityDown, PinKeys.Resolve("OemOpenBrackets", false, false));
        Assert.Equal(PinKey.OpacityUp, PinKeys.Resolve("Oem6", false, false));
        Assert.Equal(PinKey.Collapse, PinKeys.Resolve("E", false, false));
        Assert.Equal(PinKey.RecognizeText, PinKeys.Resolve("O", false, false));
        Assert.Equal(PinKey.ToggleBeautify, PinKeys.Resolve("B", false, false));
        Assert.Equal(PinKey.ToggleAnnotate, PinKeys.Resolve("A", false, false));
        Assert.Equal(PinKey.ToggleAnnotate, PinKeys.Resolve("a", false, false));
        Assert.Null(PinKeys.Resolve("A", true, false));
        Assert.Null(PinKeys.Resolve("T", true, false));
        Assert.Null(new PinHud(PinHudKind.Recognizing).Duration);
        Assert.Equal(TimeSpan.FromSeconds(1.6), new PinHud(PinHudKind.NoText).Duration);
        Assert.Equal(TimeSpan.FromSeconds(1.1), new PinHud(PinHudKind.Annotated).Duration);
    }

    [Fact]
    public void AnnotateToolbarLayoutPlacesBelowFlipsAboveAndClampsX()
    {
        var area = new PinRect(0, 0, 1920, 1040);

        var below = PinAnnotateToolbarLayout.Place(new PinRect(700, 300, 400, 260), 480, 56, area);
        Assert.False(below.PlacedAbove);
        Assert.Equal(568, below.Frame.Y);
        Assert.Equal(660, below.Frame.X);

        var above = PinAnnotateToolbarLayout.Place(new PinRect(700, 780, 400, 240), 480, 56, area);
        Assert.True(above.PlacedAbove);
        Assert.Equal(716, above.Frame.Y);

        var leftClamp = PinAnnotateToolbarLayout.Place(new PinRect(10, 300, 120, 100), 480, 56, area);
        Assert.Equal(8, leftClamp.Frame.X);

        var rightClamp = PinAnnotateToolbarLayout.Place(new PinRect(1800, 300, 110, 100), 480, 56, area);
        Assert.Equal(1912, rightClamp.Frame.Right);
    }

    [Fact]
    public void PinShelfLayoutAndOrderedSelection()
    {
        var rightPin = new PinRect(1610, 300, 315, 220);
        Assert.True(PinShelfLayout.ShouldSnapToRightShelf(rightPin, Screen, Visible));
        Assert.False(PinShelfLayout.ShouldSnapToRightShelf(rightPin, Screen, Visible, [new PinRect(1920, 0, 1920, 1080)]));

        var collapsed = PinShelfLayout.PanelFrame(3, isExpanded: false, anchorY: 500, Screen, Visible);
        var expanded = PinShelfLayout.PanelFrame(3, isExpanded: true, anchorY: 500, Screen, Visible);
        var envelope = PinShelfLayout.EnvelopeFrame(3, anchorY: 500, Screen, Visible);
        Assert.Equal(Screen.Right, collapsed.Right);
        Assert.Equal(Screen.Right - PinShelfLayout.ExpandedRightInset, expanded.Right);
        Assert.Equal(Screen.Right, envelope.Right);
        Assert.True(envelope.X <= expanded.X && envelope.Y <= expanded.Y && envelope.Bottom >= expanded.Bottom);

        var sel = new PinShelfSelection<string>();
        var all = new[] { "a", "b", "c" };
        Assert.Equal(["a", "b", "c"], sel.ActionTargets(all));
        sel.Toggle("c");
        sel.Toggle("a");
        Assert.Equal(1, sel.SelectionNumber("c"));
        Assert.Equal(2, sel.SelectionNumber("a"));
        Assert.Null(sel.SelectionNumber("b"));
        Assert.Equal(["c", "a"], sel.ActionTargets(all));
        Assert.Equal(["c", "a"], sel.DragTargets("c", all));
        Assert.Equal(["b"], sel.DragTargets("b", all));
    }

    [Fact]
    public void PinZoomLayoutPreservesAspectAtMinimumAndClampsToWorkArea()
    {
        // 400x200 (2:1) 缩到 0.05 时，按最小高度 32 等比锁定到 0.16 → 64x32，不失真
        var minZoom = PinZoomLayout.ClampZoom(0.05, 400, 200, Visible);
        Assert.Equal(0.16, minZoom, 6);
        var (minW, minH) = PinZoomLayout.WindowSize(400, 200, minZoom, Visible, inset: 10);
        Assert.Equal(64 + 20, minW, 4);
        Assert.Equal(32 + 20, minH, 4);

        // 大图 2000x1200 允许缩到 MinZoom = 0.05 (100x60)
        var bigMin = PinZoomLayout.ClampZoom(0.01, 2000, 1200, Visible);
        Assert.Equal(PinScrollZoom.MinZoom, bigMin, 6);
        var (bigW, bigH) = PinZoomLayout.WindowSize(2000, 1200, bigMin, Visible, inset: 10);
        Assert.Equal(100 + 20, bigW, 4);
        Assert.Equal(60 + 20, bigH, 4);

        // 放得过大时窗口封顶在工作区 90%
        var (maxW, maxH) = PinZoomLayout.WindowSize(800, 600, 10, Visible, inset: 10);
        Assert.Equal(Visible.Width * 0.9 + 20, maxW, 4);
        Assert.Equal(Visible.Height * 0.9 + 20, maxH, 4);

        // 窗口原点夹紧在工作区内（含负坐标副屏）
        var secondary = new PinRect(-1920, -200, 1920, 1040);
        var (clampedLeft, clampedTop) = PinZoomLayout.ClampOrigin(-2200, 900, 420, 320, secondary, inset: 10);
        Assert.Equal(secondary.X - 10, clampedLeft);
        Assert.Equal(secondary.Bottom - 320 + 10, clampedTop);
    }

    [Fact]
    public void PinShelfAnchorClampsWhenMonitorWorkAreaChanges()
    {
        var primary = new PinRect(0, 0, 1920, 1040);
        var secondary = new PinRect(-1280, -720, 1280, 680);

        // 同屏保持已有锚点
        Assert.Equal(800, PinShelfLayout.ClampAnchorY(800, preferredAnchorY: 300, primary, primary));

        // 切到更小或负坐标显示器时，钳制到目标工作区范围
        var moved = PinShelfLayout.ClampAnchorY(950, preferredAnchorY: null, primary, secondary);
        Assert.InRange(moved, secondary.Y + PinShelfLayout.ScreenVerticalMargin, secondary.Bottom - PinShelfLayout.ScreenVerticalMargin);

        var preferred = PinShelfLayout.ClampAnchorY(950, preferredAnchorY: -400, primary, secondary);
        Assert.Equal(-400, preferred);
    }

    [Fact]
    public void PinShelfTempCleanupDeletesOnlyStaleOrAllOnShutdown()
    {
        using var dir = new TempDir();
        var now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var stale = System.IO.Path.Combine(dir.Path, "stale.png");
        var fresh = System.IO.Path.Combine(dir.Path, "fresh.png");
        var keepTxt = System.IO.Path.Combine(dir.Path, "note.txt");
        File.WriteAllBytes(stale, [1]);
        File.WriteAllBytes(fresh, [2]);
        File.WriteAllText(keepTxt, "keep");
        File.SetLastWriteTimeUtc(stale, now.AddMinutes(-15));
        File.SetLastWriteTimeUtc(fresh, now.AddMinutes(-2));

        Assert.Equal(1, PinShelfTempCleanup.Prune(dir.Path, now, PinShelfTempCleanup.StaleAge));
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(keepTxt));

        Assert.Equal(1, PinShelfTempCleanup.Prune(dir.Path, now, TimeSpan.Zero));
        Assert.False(File.Exists(fresh));
        Assert.True(File.Exists(keepTxt));
        Assert.Equal(0, PinShelfTempCleanup.Prune(System.IO.Path.Combine(dir.Path, "missing"), now, TimeSpan.Zero));
    }

    [Fact]
    public void BentoDefaultShortcutMatchesCrossPlatformSpec()
    {
        Assert.Equal("compose_bento", Rockshot.Core.Config.ShortcutAction.ComposeBento.Key());
        Assert.Equal("Ctrl+Alt+Shift+B", Rockshot.Core.Config.ShortcutAction.ComposeBento.Default());
    }

    // ============================================================
    // MARK: - Recording guards
    // ============================================================

    [Fact]
    public void MicLevelMath()
    {
        Assert.Equal(MicLevel.SilenceFloorDbfs, MicLevel.Dbfs(0));
        Assert.Equal(-20, MicLevel.Dbfs(0.1f), 3);
        Assert.Equal(0, MicLevel.Meter(-60));
        Assert.Equal(1, MicLevel.Meter(-3));
        Assert.Equal(0.5, MicLevel.Meter(-30), 3);
        Assert.Equal(0.5, MicLevel.Rms([0.5f, -0.5f]), 5);
    }

    [Fact]
    public void MutedMicWarnsAfterFiveSilentSecondsExcludingPause()
    {
        var guard = new MutedMicGuard();
        guard.Start(0);
        guard.Record(-90, 2);
        guard.Pause(3);
        guard.EvaluateElapsed(10);                 // 暂停期间不计时
        Assert.False(guard.IsWarningVisible);
        guard.Resume(10);
        guard.EvaluateElapsed(11.9);
        Assert.False(guard.IsWarningVisible);
        guard.EvaluateElapsed(12.1);               // 3 + 2.1 秒
        Assert.True(guard.IsWarningVisible);
        guard.Record(-50, 13);                     // 还不够响
        Assert.True(guard.IsWarningVisible);
        guard.Record(-40, 14);                     // 开口说话立刻收起
        Assert.False(guard.IsWarningVisible);
        guard.EvaluateElapsed(30);
        Assert.False(guard.IsWarningVisible);
    }

    [Fact]
    public void MutedMicQuietWhenSignalHeardOrDismissed()
    {
        var heard = new MutedMicGuard();
        heard.Start(0);
        heard.Record(-55, 1);                      // 窗口内高于 -58 即算有声
        heard.Record(-90, 6);
        heard.EvaluateElapsed(8);
        Assert.False(heard.IsWarningVisible);

        var dismissed = new MutedMicGuard();
        dismissed.Start(0);
        dismissed.EvaluateElapsed(6);
        Assert.True(dismissed.IsWarningVisible);
        dismissed.Dismiss();
        dismissed.Record(-90, 7);
        dismissed.EvaluateElapsed(9);
        Assert.False(dismissed.IsWarningVisible);
    }

    [Fact]
    public void DiscardNeedsSecondTapOnLongTakes()
    {
        var guard = new InlineDiscardGuard();
        Assert.Equal(DiscardDecision.ExecuteNow, guard.Tap(DiscardAction.Restart, 10, 0));
        Assert.Equal(DiscardDecision.Armed, guard.Tap(DiscardAction.Restart, 11, 0));
        Assert.Equal(DiscardDecision.ExecuteConfirmed, guard.Tap(DiscardAction.Restart, 12, 1));
        Assert.Equal(DiscardDecision.Armed, guard.Tap(DiscardAction.Delete, 4, 2));
        Assert.Equal(DiscardDecision.Armed, guard.Tap(DiscardAction.Delete, 9, 6));   // 超过 3.5 秒，重新上膛
        Assert.Equal(DiscardDecision.Armed, guard.Tap(DiscardAction.Restart, 20, 7)); // 换了按钮也要重新确认
        Assert.Equal(DiscardDecision.ExecuteNow, guard.Tap(DiscardAction.Delete, 3, 8));
        Assert.Null(guard.Armed);
    }
}
