/**
 * [INPUT]: 依赖 Capture/ScreenGrabber.GrabRegion、Capture/FloatingBar、Infrastructure/Native（滚轮、光标、按键）、
 *          Rockshot.Core.Capture.ScrollStitcher、Infrastructure/L10n
 * [OUTPUT]: ScrollingCapture.RunAsync（对一块区域自动滚动并拼成长图）
 * [POS]: 滚动长截图的执行者。光标移到区域中心，按区域高度发 1–4 格滚轮，等画面稳定后抓帧交给 Core 拼接。
 *        结束条件：连续 3 次画面不动（到底）、连续 2 次匹配失败、达到高度上限、Esc 或点「完成」。
 *        结束后光标回到原位。浮条放在区域外，不会被拍进去。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;

namespace Rockshot.App.Capture;

internal static class ScrollingCapture
{
    /// <summary>长图高度上限（像素）。</summary>
    public const int MaxHeight = 30000;
    private const int SettleTimeoutMs = 600;

    /// <param name="autoScroll">false 时不发滚轮，由用户自己滚（自检里由测试窗口自己滚）。</param>
    public static async Task<BitmapSource?> RunAsync(Int32Rect region, bool autoScroll = true, Func<Task>? scrollOverride = null)
    {
        var stitcher = new ScrollStitcher(MaxHeight);
        var finished = false;
        var bar = new FloatingBar();
        bar.Status = L10n.T("scroll.starting");
        bar.AddButton(L10n.T("scroll.done"), () => finished = true, accent: true);
        bar.PlaceOutside(region);
        Native.GetCursorPos(out var originalCursor);
        Native.WasPressed(Native.VK_ESCAPE);
        try
        {
            await Task.Delay(120);
            stitcher.Add(ScreenGrabber.GrabRegion(region, includeCursor: false));
            var notches = Math.Clamp(region.Height / 250, 1, 4);
            int still = 0, misses = 0;
            while (!finished)
            {
                if (Native.WasPressed(Native.VK_ESCAPE)) break;
                if (scrollOverride is not null) await scrollOverride();
                else if (autoScroll)
                {
                    Native.SetCursorPos(region.X + region.Width / 2, region.Y + region.Height / 2);
                    Native.Wheel(-notches);
                }
                var frame = await SettledFrameAsync(region);
                var step = stitcher.Add(frame);
                switch (step.Kind)
                {
                    case ScrollStepKind.Appended:
                        still = 0;
                        misses = 0;
                        break;
                    case ScrollStepKind.Unchanged:
                        still++;
                        break;
                    case ScrollStepKind.NoMatch:
                        misses++;
                        break;
                    case ScrollStepKind.LimitReached:
                        finished = true;
                        break;
                }
                bar.Status = string.Format(L10n.T("scroll.progress"), stitcher.Height);
                if (still >= 3 || misses >= 2) break;
            }
            Log.Info($"Scrolling capture finished frames={stitcher.FrameCount} height={stitcher.Height}");
            return ScreenGrabber.ToBitmap(stitcher.Compose());
        }
        finally
        {
            bar.Close();
            if (autoScroll && scrollOverride is null) Native.SetCursorPos(originalCursor.X, originalCursor.Y);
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
