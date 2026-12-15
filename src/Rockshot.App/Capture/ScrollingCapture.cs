/**
 * [INPUT]: 依赖 Capture/ScreenGrabber.GrabRegion、Capture/FloatingBar、Infrastructure/Native（滚轮、光标、按键）、
 *          Rockshot.Core.Capture（ScrollStitcher、ScrollingCaptureOutcome、ScrollingCaptureMath）、Infrastructure/L10n
 * [OUTPUT]: ScrollingCaptureResult、ScrollingCapture（RunWithOutcomeAsync / RunAsync：选区后自动开始滚动并拼成长图，
 *           高对比深色胶囊 HUD 带实时高度读数与 [自动滚动] | [取消] [完成并标注] [完成] 分组动作）
 * [POS]: 滚动长截图的执行者。光标定位到选区内安全中心点（避开吸顶栏/滚动条），按区域高度发 1–4 格滚轮，
 *        等画面稳定后抓帧交给 Core 拼接；支持随时暂停自动滚动改为手动滚动，或直接「完成并标注」。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;

namespace Rockshot.App.Capture;

internal sealed record ScrollingCaptureResult(BitmapSource? Image, ScrollingCaptureOutcome Outcome);

internal static class ScrollingCapture
{
    /// <summary>长图高度上限（像素）。</summary>
    public const int MaxHeight = 30000;
    private const int SettleTimeoutMs = 600;

    /// <param name="autoScroll">false 时不发滚轮，由用户自己滚（自检里由测试窗口自己滚）。</param>
    public static async Task<BitmapSource?> RunAsync(Int32Rect region, bool autoScroll = true, Func<Task>? scrollOverride = null)
    {
        var result = await RunWithOutcomeAsync(region, autoScroll, scrollOverride);
        return result.Image;
    }

    public static async Task<ScrollingCaptureResult> RunWithOutcomeAsync(
        Int32Rect region,
        bool autoScroll = true,
        Func<Task>? scrollOverride = null)
    {
        var stitcher = new ScrollStitcher(MaxHeight);
        var outcome = ScrollingCaptureOutcome.Done;
        var finished = false;
        var isAutoScrolling = autoScroll;
        var movedCursor = false;

        var closingNormally = false;
        var bar = new FloatingBar(recordingDot: true);
        bar.Closed += (_, _) =>
        {
            if (closingNormally || finished) return;
            outcome = ScrollingCaptureOutcome.Cancelled;
            finished = true;
        };
        Button? autoScrollBtn = null;

        void RefreshHud()
        {
            var height = stitcher.Height;
            bar.SetDotColor(isAutoScrolling
                ? Color.FromRgb(0x22, 0xC5, 0x5E)
                : Color.FromRgb(0xF5, 0x9E, 0x0B));
            bar.Status = height <= 0
                ? L10n.T("scroll.starting")
                : string.Format(L10n.T(isAutoScrolling ? "scroll.height" : "scroll.paused"), height);
            if (autoScrollBtn is not null)
            {
                autoScrollBtn.Content = L10n.T(isAutoScrolling ? "scroll.pauseScroll" : "scroll.autoScroll");
                autoScrollBtn.Background = isAutoScrolling
                    ? new SolidColorBrush(Color.FromArgb(0x55, 0x25, 0x63, 0xEB))
                    : new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            }
        }

        autoScrollBtn = bar.AddButton(L10n.T(isAutoScrolling ? "scroll.pauseScroll" : "scroll.autoScroll"), () =>
        {
            isAutoScrolling = !isAutoScrolling;
            RefreshHud();
        });
        bar.AddDivider();
        bar.AddButton(L10n.T("scroll.cancel"), () =>
        {
            outcome = ScrollingCaptureOutcome.Cancelled;
            finished = true;
        });
        bar.AddButton(L10n.T("scroll.finishAnnotate"), () =>
        {
            outcome = ScrollingCaptureOutcome.FinishAndAnnotate;
            finished = true;
        });
        bar.AddButton(L10n.T("scroll.done"), () =>
        {
            outcome = ScrollingCaptureOutcome.Done;
            finished = true;
        }, accent: true);

        RefreshHud();
        bar.PlaceOutside(region);
        Native.GetCursorPos(out var originalCursor);
        Native.WasPressed(Native.VK_ESCAPE);

        try
        {
            await Task.Delay(120);
            stitcher.Add(ScreenGrabber.GrabRegion(region, includeCursor: false));
            RefreshHud();

            var (targetX, targetY) = ScrollingCaptureMath.AutoScrollTargetPoint(region.X, region.Y, region.Width, region.Height);
            var notches = ScrollingCaptureMath.WheelNotchesForHeight(region.Height);
            int still = 0, misses = 0;

            while (!finished)
            {
                if (Native.WasPressed(Native.VK_ESCAPE))
                {
                    outcome = ScrollingCaptureOutcome.Cancelled;
                    break;
                }

                if (scrollOverride is not null)
                {
                    await scrollOverride();
                }
                else if (isAutoScrolling)
                {
                    Native.SetCursorPos(targetX, targetY);
                    movedCursor = true;
                    Native.Wheel(-notches);
                }
                else
                {
                    await Task.Delay(180);
                    if (finished) break;
                }

                var frame = isAutoScrolling || scrollOverride is not null
                    ? await SettledFrameAsync(region)
                    : ScreenGrabber.GrabRegion(region, includeCursor: false);
                var step = stitcher.Add(frame);
                switch (step.Kind)
                {
                    case ScrollStepKind.Appended:
                        still = 0;
                        misses = 0;
                        break;
                    case ScrollStepKind.Unchanged:
                        if (isAutoScrolling || scrollOverride is not null) still++;
                        break;
                    case ScrollStepKind.NoMatch:
                        if (isAutoScrolling || scrollOverride is not null) misses++;
                        break;
                    case ScrollStepKind.LimitReached:
                        finished = true;
                        break;
                }
                RefreshHud();
                if ((isAutoScrolling || scrollOverride is not null) && (still >= 3 || misses >= 2))
                    break;
            }

            if (outcome == ScrollingCaptureOutcome.Cancelled)
            {
                Log.Info($"Scrolling capture cancelled frames={stitcher.FrameCount} height={stitcher.Height}");
                return new ScrollingCaptureResult(null, ScrollingCaptureOutcome.Cancelled);
            }

            Log.Info($"Scrolling capture finished outcome={outcome} frames={stitcher.FrameCount} height={stitcher.Height}");
            return new ScrollingCaptureResult(ScreenGrabber.ToBitmap(stitcher.Compose()), outcome);
        }
        finally
        {
            closingNormally = true;
            bar.Close();
            if (movedCursor && scrollOverride is null) Native.SetCursorPos(originalCursor.X, originalCursor.Y);
        }
    }

    /// <summary>滚动后反复抓帧，直到两次相同（平滑滚动停下）或超时。</summary>
    private static async Task<PixelFrame> SettledFrameAsync(Int32Rect region)
    {
        await Task.Delay(140);
        var last = ScreenGrabber.GrabRegion(region, includeCursor: false);
        var waited = 0;
        while (waited < SettleTimeoutMs)
        {
            await Task.Delay(70);
            waited += 70;
            var next = ScreenGrabber.GrabRegion(region, includeCursor: false);
            if (next.Bgra.AsSpan().SequenceEqual(last.Bgra)) return next;
            last = next;
        }
        return last;
    }
}
