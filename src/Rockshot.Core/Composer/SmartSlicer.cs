/**
 * [INPUT]: 无外部依赖（纯算法，输入灰度行）
 * [OUTPUT]: SliceAspect、SlicePlan、SmartSlicer（RowEnergy 逐行边缘能量、TargetPageHeight、Plan 零断行切线、BestPageCount）
 * [POS]: 长图切片的算法核心，照抄 macOS 版 SmartImageSlicerService：先按目标页高等分，
 *        再在每条理想切线 ±searchBand 内找「安静行」连续带，偏好更宽的空白谷、取谷中心；没有干净谷时退回最安静的行。
 *        App 层 ComposerWindow 负责取灰度、按切线裁图与加页面框。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Composer;

public enum SliceAspect { Portrait3x4, Portrait4x5, Square, Landscape16x9 }

public sealed record SlicePlan(int ImageHeight, double TargetPageHeight, IReadOnlyList<int> Cuts)
{
    public int PageCount => Cuts.Count + 1;

    /// <summary>每页的起止行 [Start, End)。</summary>
    public IReadOnlyList<(int Start, int End)> Ranges
    {
        get
        {
            var edges = new List<int> { 0 };
            edges.AddRange(Cuts);
            edges.Add(ImageHeight);
            return Enumerable.Range(0, edges.Count - 1).Select(i => (edges[i], edges[i + 1])).ToList();
        }
    }
}

public static class SmartSlicer
{
    public const int MaxAnalysisWidth = 1024;
    public const float NoiseFloor = 6, QuietThreshold = 0.75f;
    public const double MinPageFraction = 0.4, DefaultSearchBand = 0.18;

    public static double Ratio(this SliceAspect a) => a switch
    {
        SliceAspect.Portrait3x4 => 3.0 / 4.0,
        SliceAspect.Portrait4x5 => 4.0 / 5.0,
        SliceAspect.Square => 1,
        _ => 16.0 / 9.0,
    };

    public static string Label(this SliceAspect a) => a switch
    {
        SliceAspect.Portrait3x4 => "3:4",
        SliceAspect.Portrait4x5 => "4:5",
        SliceAspect.Square => "1:1",
        _ => "16:9",
    };

    /// <summary>页面加了留白框时，图片可用的高度会变小；paddingFraction 为留白占图宽的比例。</summary>
    public static double TargetPageHeight(int imageWidth, SliceAspect aspect, double paddingFraction)
    {
        double width = Math.Max(imageWidth, 1);
        var padding = paddingFraction * width;
        var pageWidth = width + 2 * padding;
        var slot = pageWidth / aspect.Ratio() - 2 * padding;
        return Math.Max(slot, width * 0.2);
    }

    /// <summary>逐行能量：超出噪声的横向梯度均值 + 0.35 × 超出噪声的标准差。空白行接近 0。</summary>
    public static float[] RowEnergy(byte[] luma, int width, int height)
    {
        var energy = new float[Math.Max(height, 0)];
        if (width <= 1 || height <= 0 || luma.Length < width * height) return energy;
        for (var row = 0; row < height; row++)
        {
            var b = row * width;
            float gradient = 0;
            long sum = 0, squares = 0;
            int previous = luma[b];
            sum += previous;
            squares += previous * previous;
            for (var x = 1; x < width; x++)
            {
                int v = luma[b + x];
                var delta = Math.Abs(v - previous);
                if (delta > NoiseFloor) gradient += delta - NoiseFloor;
                sum += v;
                squares += v * v;
                previous = v;
            }
            var numerator = squares * width - sum * sum;
            var deviation = MathF.Sqrt(Math.Max(0, numerator) / (float)((long)width * width));
            energy[row] = gradient / (width - 1) + 0.35f * Math.Max(0, deviation - NoiseFloor);
        }
        return energy;
    }

    public static int BestPageCount(int imageHeight, double target)
    {
        if (target <= 0) return 1;
        var ratio = imageHeight / target;
        var lower = Math.Max(1, (int)Math.Floor(ratio));
        var upper = Math.Max(1, (int)Math.Ceiling(ratio));
        double Distance(int count) => Math.Abs(Math.Log(imageHeight / (double)count / target));
        return Distance(lower) <= Distance(upper) ? lower : upper;
    }

    public static SlicePlan Plan(float[] energy, int imageWidth, SliceAspect aspect, double paddingFraction = 0, double searchBand = DefaultSearchBand)
    {
        var height = energy.Length;
        var target = TargetPageHeight(imageWidth, aspect, paddingFraction);
        if (height == 0) return new SlicePlan(0, target, []);
        var pageCount = BestPageCount(height, target);
        if (pageCount <= 1) return new SlicePlan(height, target, []);

        var pageHeight = height / (double)pageCount;
        var band = (int)Math.Round(Math.Clamp(searchBand, 0, 0.45) * target);
        var minPage = Math.Max(1, (int)Math.Round(pageHeight * MinPageFraction));
        var runs = QuietRuns(energy);
        var smoothRadius = Math.Max(2, Math.Min(12, imageWidth / 250));
        var smoothed = BoxAverage(energy, smoothRadius);
        var minGap = Math.Max(3, smoothRadius);
        var gapCap = Math.Max(24, (int)(imageWidth * 0.07));

        var cuts = new List<int>();
        var previous = 0;
        for (var index = 1; index < pageCount; index++)
        {
            var ideal = (int)Math.Round(index * pageHeight);
            var remaining = pageCount - index;
            var low = Math.Max(previous + minPage, ideal - band);
            var high = Math.Min(height - remaining * minPage, ideal + band);
            var cut = low > high
                ? Math.Min(Math.Max(ideal, previous + 1), height - remaining)
                : ChooseCut(ideal, low, high, Math.Max(band, 1), runs, minGap, gapCap, smoothed);
            cuts.Add(cut);
            previous = cut;
        }
        return new SlicePlan(height, target, cuts);
    }

    /// <summary>能量不超过阈值的连续行，闭区间。</summary>
    public static List<(int Start, int End)> QuietRuns(float[] energy)
    {
        var runs = new List<(int, int)>();
        int? start = null;
        for (var row = 0; row < energy.Length; row++)
        {
            if (energy[row] <= QuietThreshold) start ??= row;
            else if (start is { } s) { runs.Add((s, row - 1)); start = null; }
        }
        if (start is { } last) runs.Add((last, energy.Length - 1));
        return runs;
    }

    private static int ChooseCut(int ideal, int low, int high, int band, List<(int Start, int End)> runs, int minGap, int gapCap, float[] smoothed)
    {
        (int Cut, double Score)? best = null;
        foreach (var (start, end) in runs)
        {
            var count = end - start + 1;
            if (count < minGap || end < low || start > high) continue;
            var inset = Math.Min(count / 4, gapCap / 2);
            var windowLow = Math.Max(start + inset, low);
            var windowHigh = Math.Min(end - inset, high);
            if (windowLow > windowHigh)
            {
                windowLow = Math.Max(start, low);
                windowHigh = Math.Min(end, high);
            }
            var preferred = count <= 6 * gapCap ? (start + end) / 2 : ideal;
            var cut = Math.Min(Math.Max(preferred, windowLow), windowHigh);
            var score = Math.Min(count, gapCap) / (double)gapCap - 0.3 * Math.Abs(cut - ideal) / band;
            if (best is null || score > best.Value.Score) best = (cut, score);
        }
        if (best is { } b) return b.Cut;
        var fallback = (Cut: Math.Min(Math.Max(ideal, low), high), Cost: double.MaxValue);
        for (var row = low; row <= high; row++)
        {
            var cost = smoothed[row] + 0.001 * Math.Abs(row - ideal);
            if (cost < fallback.Cost) fallback = (row, cost);
        }
        return fallback.Cut;
    }

    private static float[] BoxAverage(float[] values, int radius)
    {
        var prefix = new float[values.Length + 1];
        for (var i = 0; i < values.Length; i++) prefix[i + 1] = prefix[i] + values[i];
        var result = new float[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var lo = Math.Max(0, i - radius);
            var hi = Math.Min(values.Length - 1, i + radius);
            result[i] = (prefix[hi + 1] - prefix[lo]) / (hi - lo + 1);
        }
        return result;
    }
}
