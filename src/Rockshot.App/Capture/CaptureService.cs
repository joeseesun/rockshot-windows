/**
 * [INPUT]: 依赖 Capture/ScreenGrabber、Capture/WindowFinder、Capture/SelectionOverlay、Capture/CountdownWindow、Rockshot.Core.Capture.NamingContext
 * [OUTPUT]: CaptureResult、CaptureService（Area / Fullscreen / ActiveWindow / RepeatArea / Delayed / SelectText / PickColor / CancelActiveSelection）
 * [POS]: 截图模式的编排层，只产出像素与命名上下文，不保存、不弹卡片；
 *        保存与后续动作交给 PostCaptureHandler。截图前先隐藏本应用的浮窗（快速访问卡片、钉图），
 *        避免把它们截进去。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;

namespace Rockshot.App.Capture;

/// <summary>一次截图的结果。ScreenRect 是虚拟屏物理像素，钉图用它放回原位；PinImmediately 为选区按 T 立即贴图；AltHeld 为松手瞬间 Alt 状态。</summary>
internal sealed record CaptureResult(BitmapSource Image, Int32Rect ScreenRect, NamingContext Context, bool PinImmediately = false, bool AltHeld = false);

internal sealed class CaptureService
{
    private readonly Func<bool> showCursor;
    private readonly Func<bool> showMagnifier;
    private readonly Func<bool> showShortcutTips;
    private readonly Func<bool> includeRockshot;
    private int shortcutTipCursor;
    private Int32Rect? lastArea;
    private SelectionSession? activeSelection;
    private bool busy;

    /// <summary>截图前隐藏、截图后恢复本应用的浮窗。</summary>
    public event Action<bool>? ChromeVisibilityRequested;

    public CaptureService(Func<bool> showCursor, Func<bool> showMagnifier, Func<bool>? showShortcutTips = null, Func<bool>? includeRockshot = null)
    {
        this.showCursor = showCursor;
        this.showMagnifier = showMagnifier;
        this.showShortcutTips = showShortcutTips ?? (() => true);
        this.includeRockshot = includeRockshot ?? (() => false);
    }

    public bool HasLastArea => lastArea is not null;

    /// <summary>若有正在展示的选区覆盖窗则立即取消并释放锁。</summary>
    public bool CancelActiveSelection()
    {
        if (activeSelection is not { } session) return false;
        Log.Info("Cancelling active selection session");
        session.Cancel();
        return true;
    }

    public async Task<CaptureResult?> AreaAsync() => await SelectAsync(SelectionMode.Area);

    /// <summary>每个显示器一张图，与 macOS 全屏截图一致。</summary>
    public async Task<IReadOnlyList<CaptureResult>> FullscreenAsync()
    {
        if (CancelActiveSelection()) return [];
        var screen = await FreezeAsync();
        var app = WindowFinder.Foreground(includeRockshot())?.AppName;
        return screen.Monitors
            .Select(m => screen.Crop(m.Bounds) is { } img ? new CaptureResult(img, m.Bounds, new NamingContext(app)) : null)
            .OfType<CaptureResult>()
            .ToList();
    }

    public async Task<CaptureResult?> ActiveWindowAsync()
    {
        if (CancelActiveSelection()) return null;
        var window = WindowFinder.Foreground(includeRockshot());
        if (window is null) return await AreaAsync();
        var screen = await FreezeAsync();
        var img = screen.Crop(window.Bounds);
        return img is null ? null : new CaptureResult(img, window.Bounds, new NamingContext(window.AppName, window.Title));
    }

    public async Task<CaptureResult?> RepeatAreaAsync()
    {
        if (CancelActiveSelection()) return null;
        if (lastArea is not { } rect) return await AreaAsync();
        var screen = await FreezeAsync();
        var img = screen.Crop(rect);
        return img is null ? null : new CaptureResult(img, rect, new NamingContext(WindowFinder.Foreground(includeRockshot())?.AppName));
    }

    public async Task<CaptureResult?> DelayedAsync(int seconds)
    {
        if (CancelActiveSelection()) return null;
        if (!await CountdownWindow.RunAsync(seconds)) return null;
        return await AreaAsync();
    }

    /// <summary>选区后只要像素，不进历史；识别文字用。</summary>
    public Task<CaptureResult?> SelectTextAsync() => SelectAsync(SelectionMode.Text);

    /// <summary>滚动长截图：期间隐藏自家浮层，避免卡片挡住被滚动的内容。</summary>
    public async Task<ScrollingCaptureResult> ScrollingWithOutcomeAsync(Int32Rect region)
    {
        if (busy)
        {
            CancelActiveSelection();
            return new ScrollingCaptureResult(null, ScrollingCaptureOutcome.Cancelled);
        }
        busy = true;
        var hideChrome = !includeRockshot();
        if (hideChrome) ChromeVisibilityRequested?.Invoke(false);
        try
        {
            return await ScrollingCapture.RunWithOutcomeAsync(region);
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
            busy = false;
        }
    }

    /// <summary>滚动长截图（向后兼容调用方，直接返回拼接图）。</summary>
    public async Task<BitmapSource?> ScrollingAsync(Int32Rect region) =>
        (await ScrollingWithOutcomeAsync(region)).Image;

    public async Task<Color?> PickColorAsync()
    {
        if (busy)
        {
            CancelActiveSelection();
            return null;
        }
        busy = true;
        try
        {
            var screen = await FreezeAsync();
            var tips = NextTipsFor(SelectionMode.PickColor);
            activeSelection = SelectionSession.Start(screen, [], SelectionMode.PickColor, true, tips);
            var result = await activeSelection.Completion;
            return result?.Color;
        }
        finally
        {
            activeSelection = null;
            busy = false;
        }
    }

    private async Task<CaptureResult?> SelectAsync(SelectionMode mode)
    {
        if (busy)
        {
            CancelActiveSelection();
            return null;
        }
        busy = true;
        try
        {
            var includeSelf = includeRockshot();
            var windows = WindowFinder.List(includeSelf);
            var screen = await FreezeAsync();
            var tips = NextTipsFor(mode);
            Func<Task<(ScreenImage Screen, IReadOnlyList<WindowCandidate> Windows)>>? refreeze = mode == SelectionMode.Area
                ? async () => (await FreezeAsync(), WindowFinder.List(includeRockshot()))
                : null;
            activeSelection = SelectionSession.Start(screen, windows, mode, showMagnifier(), tips, refreeze);
            var result = await activeSelection.Completion;
            if (result is null)
            {
                Log.Info("Area selection cancelled");
                return null;
            }
            var finalScreen = result.FinalScreen ?? screen;
            Log.Info($"Area selection completed mode={mode} snapped={result.Window is not null} rect={result.Rect.X},{result.Rect.Y} {result.Rect.Width}x{result.Rect.Height}");
            var img = finalScreen.Crop(result.Rect);
            if (img is null) return null;
            if (mode == SelectionMode.Area) lastArea = result.Rect;
            var context = result.Window is { } w
                ? new NamingContext(w.AppName, w.Title)
                : new NamingContext(WindowFinder.Foreground(includeRockshot())?.AppName);
            return new CaptureResult(img, result.Rect, context, result.PinImmediately, result.AltHeld);
        }
        finally
        {
            activeSelection = null;
            busy = false;
        }
    }

    private IReadOnlyList<CaptureShortcutTip> NextTipsFor(SelectionMode mode)
    {
        if (!showShortcutTips()) return [];
        var tipMode = mode switch
        {
            SelectionMode.Text => CaptureTipMode.Text,
            SelectionMode.PickColor => CaptureTipMode.PickColor,
            _ => CaptureTipMode.Area,
        };
        return CaptureShortcutTips.TakeNext(tipMode, ref shortcutTipCursor);
    }

    /// <summary>隐藏本应用浮窗，等合成器刷新一帧，再冻结屏幕（开启「包含 Rockshot 窗口」时不隐藏）。</summary>
    private async Task<ScreenImage> FreezeAsync()
    {
        var hideChrome = !includeRockshot();
        if (hideChrome)
        {
            ChromeVisibilityRequested?.Invoke(false);
            await Task.Delay(60);
        }
        try
        {
            return ScreenGrabber.Grab(showCursor());
        }
        finally
        {
            if (hideChrome) ChromeVisibilityRequested?.Invoke(true);
        }
    }
}
