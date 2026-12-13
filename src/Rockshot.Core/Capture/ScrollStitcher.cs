/**
 * [INPUT]: 无（纯像素运算）
 * [OUTPUT]: PixelFrame（BGRA 像素帧）、ScrollStepResult、ScrollingCaptureOutcome、ScrollingCaptureMath、ScrollStitcher（Add 逐帧拼接、Compose 输出长图）
 * [POS]: 滚动长截图的拼接核心，参照 macOS 版 ScrollingCaptureGlobalMatcher 与 StickyEdges 的思路重写：
 *        1. 吸顶栏与底栏：上下两帧逐行相同的连续行，不参与匹配，最后各保留一份。
 *        2. 位移搜索：每行取若干列的亮度与边缘强度做签名，枚举位移求平均差，取最小者；
 *           再在原像素上抽样复核，并要求次优位移明显更差，避免重复纹理误配。
 *        3. 拼接：只追加新滚入的行。帧不动（到底）或匹配失败时返回原因，由 App 决定停止。
 *        App 层负责滚动与截帧，这里不碰屏幕。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Capture;

/// <summary>BGRA8 像素，行优先，stride = Width * 4。</summary>
public sealed record PixelFrame(int Width, int Height, byte[] Bgra)
{
    public int Luma(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (Bgra[i] * 29 + Bgra[i + 1] * 150 + Bgra[i + 2] * 77) >> 8;
    }
}

public enum ScrollStepKind { Appended, Unchanged, NoMatch, LimitReached }

public enum ScrollingCaptureOutcome { Done, FinishAndAnnotate, Cancelled }

public readonly record struct ScrollStepResult(ScrollStepKind Kind, int Delta);

/// <summary>滚动长截图自动滚动安全目标点与滚轮步长计算（避开吸顶栏、底栏与右侧滚动条）。</summary>
public static class ScrollingCaptureMath
{
    public static (int X, int Y) AutoScrollTargetPoint(int x, int y, int width, int height)
    {
        var safeW = Math.Max(1, width);
        var safeH = Math.Max(1, height);
        var padX = Math.Min(48, safeW / 4);
        var padY = Math.Min(64, safeH / 4);
        var usableRight = Math.Max(padX, safeW - Math.Max(padX, 24));
        var rawX = safeW / 2;
        var rawY = (int)Math.Round(safeH * 0.55);
        var clampedX = Math.Clamp(rawX, padX, Math.Max(padX, usableRight));
        var clampedY = Math.Clamp(rawY, padY, Math.Max(padY, safeH - padY));
        return (x + clampedX, y + clampedY);
    }

    public static int WheelNotchesForHeight(int height) => Math.Clamp(height / 250, 1, 4);
}

public sealed class ScrollStitcher
{
    /// <summary>右侧滚动条宽度，匹配时跳过（滚动条本身会移动但不是内容）。</summary>
    private const int ScrollbarGutter = 16;
    /// <summary>两帧之间可接受的最大平均亮度差（0–255）。</summary>
    private const double MatchTolerance = 6;
    /// <summary>判定「一行没变」的平均亮度差。</summary>
    private const double StaticRowTolerance = 1.5;

    private readonly int maxHeight;
    /// <summary>内容区（吸顶栏与底栏之间）逐行像素。</summary>
    private readonly List<byte[]> body = [];
    private PixelFrame? previous;
    private PixelFrame? first;
    private int header, footer;

    public int Width { get; private set; }
    /// <summary>当前长图高度。只有一帧时等于帧高。</summary>
    public int Height => FrameCount <= 1 ? first?.Height ?? 0 : header + body.Count + footer;
    public int FrameCount { get; private set; }

    public ScrollStitcher(int maxHeight = 30000) => this.maxHeight = maxHeight;

    public ScrollStepResult Add(PixelFrame frame)
    {
        if (previous is null)
        {
            first = previous = frame;
            Width = frame.Width;
            FrameCount = 1;
            return new(ScrollStepKind.Appended, frame.Height);
        }
        if (frame.Width != Width || frame.Height != previous.Height) return new(ScrollStepKind.NoMatch, 0);
        if (Height >= maxHeight) return new(ScrollStepKind.LimitReached, 0);
        if (RowsDiff(previous, frame, 0, 0, frame.Height) <= StaticRowTolerance) return new(ScrollStepKind.Unchanged, 0);

        if (FrameCount == 1) BeginBody(previous, frame);
        var delta = FindDelta(previous, frame);
        if (delta is null) return new(ScrollStepKind.NoMatch, 0);
        if (delta == 0) return new(ScrollStepKind.Unchanged, 0);

        var contentBottom = frame.Height - footer;
        var take = Math.Min(delta.Value, maxHeight - Height);
        for (var y = contentBottom - delta.Value; y < contentBottom - delta.Value + take; y++) body.Add(Row(frame, y));
        previous = frame;
        FrameCount++;
        return new(take < delta ? ScrollStepKind.LimitReached : ScrollStepKind.Appended, take);
    }

    /// <summary>输出 第一帧的吸顶栏 + 内容 + 最后一帧的底栏。只有一帧时原样输出。</summary>
    public PixelFrame Compose()
    {
        if (previous is null || first is null) return new PixelFrame(0, 0, []);
        if (FrameCount == 1) return first;
        var rows = new List<byte[]>();
        for (var y = 0; y < header; y++) rows.Add(Row(first, y));
        rows.AddRange(body);
        for (var y = previous.Height - footer; y < previous.Height; y++) rows.Add(Row(previous, y));
        var stride = Width * 4;
        var output = new byte[stride * rows.Count];
        for (var i = 0; i < rows.Count; i++) Buffer.BlockCopy(rows[i], 0, output, i * stride, stride);
        return new PixelFrame(Width, rows.Count, output);
    }

    // ============================================================
    // MARK: - Sticky edges
    // ============================================================

    /// <summary>
    /// 第一次滚动时测量吸顶栏和底栏：从上、从下数两帧逐行相同的行，各最多三分之一帧高。
    /// 之后 body 只装内容区的行，第一帧的内容区先放进去。
    /// </summary>
    private void BeginBody(PixelFrame a, PixelFrame b)
    {
        var limit = a.Height / 3;
        while (header < limit && RowsDiff(a, b, header, header, 1) <= StaticRowTolerance) header++;
        while (footer < limit && RowsDiff(a, b, a.Height - 1 - footer, a.Height - 1 - footer, 1) <= StaticRowTolerance) footer++;
        for (var y = header; y < a.Height - footer; y++) body.Add(Row(a, y));
    }

    // ============================================================
    // MARK: - Offset search
    // ============================================================

    /// <summary>
    /// 在内容区（header 与 footer 之间）找向下滚动的位移。
    /// 返回 null 表示找不到可信的位移（纹理太少或画面跳变）。
    /// </summary>
    private int? FindDelta(PixelFrame prev, PixelFrame curr)
    {
        var top = header;
        var bottom = prev.Height - footer;
        var content = bottom - top;
        if (content < 40) return null;
        var right = prev.Width > 200 ? prev.Width - ScrollbarGutter : prev.Width;
        var sigPrev = Signatures(prev, top, bottom, right);
        var sigCurr = Signatures(curr, top, bottom, right);
        if (Variance(sigCurr) < 1) return null;

        var maxDelta = content - Math.Max(20, content / 8);
        var costs = new double[maxDelta + 1];
        for (var d = 0; d <= maxDelta; d++)
        {
            double sum = 0;
            var n = content - d;
            for (var r = 0; r < n; r++) sum += Math.Abs(sigPrev[r + d] - sigCurr[r]);
            costs[d] = sum / n;
        }
        // 取代价最小的 3 个候选，用原像素复核
        var candidates = Enumerable.Range(0, costs.Length).OrderBy(d => costs[d]).Take(3).ToList();
        var verified = candidates
            .Select(d => (Delta: d, Diff: RowsDiff(prev, curr, top + d, top, content - d, right)))
            .OrderBy(c => c.Diff)
            .ToList();
        var best = verified[0];
        if (best.Diff > MatchTolerance) return null;
        // 重复纹理：次优者同样好且位移不相邻，判为不可信
        if (verified.Count > 1 && Math.Abs(verified[1].Delta - best.Delta) > 2 && verified[1].Diff - best.Diff < 0.5) return null;
        return best.Delta;
    }

    /// <summary>每行一个签名：采样列的平均亮度 + 相邻列亮度差（边缘强度）。</summary>
    private static double[] Signatures(PixelFrame f, int top, int bottom, int right)
    {
        var step = Math.Max(1, right / 64);
        var sig = new double[bottom - top];
        for (var y = top; y < bottom; y++)
        {
            double luma = 0, edge = 0;
            var count = 0;
            for (var x = 0; x + step < right; x += step)
            {
                var v = f.Luma(x, y);
                luma += v;
                edge += Math.Abs(v - f.Luma(x + step, y));
                count++;
            }
            sig[y - top] = count == 0 ? 0 : (luma + edge * 2) / count;
        }
        return sig;
    }

    private static double Variance(double[] v)
    {
        var mean = v.Average();
        return v.Sum(x => (x - mean) * (x - mean)) / v.Length;
    }

    /// <summary>a 的 [ya, ya+rows) 与 b 的 [yb, yb+rows) 在采样像素上的平均亮度差。</summary>
    private static double RowsDiff(PixelFrame a, PixelFrame b, int ya, int yb, int rows, int right = -1)
    {
        if (right < 0) right = a.Width;
        if (rows <= 0) return 0;
        var xStep = Math.Max(1, right / 96);
        var yStep = rows > 200 ? 2 : 1;
        long sum = 0, count = 0;
        for (var r = 0; r < rows; r += yStep)
            for (var x = 0; x < right; x += xStep)
            {
                sum += Math.Abs(a.Luma(x, ya + r) - b.Luma(x, yb + r));
                count++;
            }
        return count == 0 ? 0 : (double)sum / count;
    }

    private static byte[] Row(PixelFrame f, int y)
    {
        var stride = f.Width * 4;
        var row = new byte[stride];
        Buffer.BlockCopy(f.Bgra, y * stride, row, 0, stride);
        return row;
    }
}
