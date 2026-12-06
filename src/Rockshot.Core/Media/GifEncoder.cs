/**
 * [INPUT]: 依赖 Capture/ScrollStitcher.PixelFrame（BGRA 帧）
 * [OUTPUT]: GifEncoder（流式写动图：AddFrame 逐帧、Finish 收尾）、GifPalette（中位切分量化）
 * [POS]: GIF 录屏的编码器，纯托管、无第三方库。录制时边录边写，内存只存上一帧。
 *        体积控制三招：1. 只写与上一帧不同的外接矩形；2. 矩形内没变的像素写透明色；
 *        3. 完全没变的帧不写，把时长加到上一帧。每帧独立调色板（≤255 色，索引 255 为透明）。
 *        屏幕内容是大块纯色与文字，不做抖动，边缘更干净。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Capture;

namespace Rockshot.Core.Media;

public sealed class GifEncoder : IDisposable
{
    private const int Transparent = 255;

    private readonly Stream output;
    private readonly int width, height;
    private ushort[]? previous;
    private Pending? pending;
    private bool finished;

    public int FramesWritten { get; private set; }

    private sealed record Pending(int X, int Y, int W, int H, byte[] Indices, byte[] Palette, bool HasTransparency)
    {
        public int DelayCs { get; set; }
    }

    public GifEncoder(Stream output, int width, int height)
    {
        this.output = output;
        this.width = width;
        this.height = height;
        WriteAscii("GIF89a");
        WriteShort(width);
        WriteShort(height);
        output.WriteByte(0x70); // 无全局色表，颜色分辨率 8 位
        output.WriteByte(0);
        output.WriteByte(0);
        // NETSCAPE2.0：无限循环
        output.Write([0x21, 0xFF, 0x0B]);
        WriteAscii("NETSCAPE2.0");
        output.Write([0x03, 0x01, 0x00, 0x00, 0x00]);
    }

    /// <param name="delayMs">这一帧显示的时长（到下一帧为止）。</param>
    public void AddFrame(PixelFrame frame, int delayMs)
    {
        if (frame.Width != width || frame.Height != height) throw new ArgumentException("frame size changed");
        var delayCs = Math.Max(2, (int)Math.Round(delayMs / 10.0));
        var colors = To15Bit(frame);

        var (x0, y0, x1, y1) = previous is null ? (0, 0, width - 1, height - 1) : ChangedBounds(previous, colors);
        if (x1 < x0)
        {
            // 完全没变：加长上一帧
            if (pending is not null) pending.DelayCs += delayCs;
            return;
        }
        Flush();

        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        var region = new ushort[w * h];
        var mask = new bool[w * h];
        var anyTransparent = false;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y0 + y) * width + x0 + x;
                region[y * w + x] = colors[i];
                var same = previous is not null && previous[i] == colors[i];
                mask[y * w + x] = same;
                anyTransparent |= same;
            }

        var palette = GifPalette.Build(region, mask, anyTransparent ? 255 : 256);
        var indices = new byte[w * h];
        for (var i = 0; i < indices.Length; i++) indices[i] = mask[i] ? (byte)Transparent : palette.IndexOf(region[i]);
        pending = new Pending(x0, y0, w, h, indices, palette.Rgb, anyTransparent) { DelayCs = delayCs };
        previous = colors;
    }

    public void Finish()
    {
        if (finished) return;
        Flush();
        output.WriteByte(0x3B);
        output.Flush();
        finished = true;
    }

    public void Dispose() => Finish();

    // ============================================================
    // MARK: - Frame writing
    // ============================================================

    private void Flush()
    {
        if (pending is not { } p) return;
        // Graphic Control Extension：处置方式 1（保留），按需带透明色
        output.Write([0x21, 0xF9, 0x04, (byte)((1 << 2) | (p.HasTransparency ? 1 : 0))]);
        WriteShort(p.DelayCs);
        output.WriteByte(Transparent);
        output.WriteByte(0);
        // Image Descriptor + 256 色局部色表
        output.WriteByte(0x2C);
        WriteShort(p.X);
        WriteShort(p.Y);
        WriteShort(p.W);
        WriteShort(p.H);
        output.WriteByte(0x87);
        output.Write(p.Palette);
        GifLzw.Write(output, p.Indices, 8);
        FramesWritten++;
        pending = null;
    }

    private (int X0, int Y0, int X1, int Y1) ChangedBounds(ushort[] a, ushort[] b)
    {
        int x0 = width, y0 = height, x1 = -1, y1 = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                if (a[row + x] == b[row + x]) continue;
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                y1 = y;
            }
        }
        return (x0, y0, x1, y1);
    }

    /// <summary>每通道 5 位的 15 位颜色。量化与比较都用它，屏幕噪点不会让整帧变脏。</summary>
    private static ushort[] To15Bit(PixelFrame f)
    {
        var result = new ushort[f.Width * f.Height];
        var px = f.Bgra;
        for (int i = 0, p = 0; i < result.Length; i++, p += 4)
            result[i] = (ushort)(((px[p + 2] >> 3) << 10) | ((px[p + 1] >> 3) << 5) | (px[p] >> 3));
        return result;
    }

    private void WriteShort(int v)
    {
        output.WriteByte((byte)(v & 0xFF));
        output.WriteByte((byte)((v >> 8) & 0xFF));
    }

    private void WriteAscii(string s)
    {
        foreach (var c in s) output.WriteByte((byte)c);
    }
}

/// <summary>一帧的调色板。不超过上限的颜色原样收录；超出时用中位切分。</summary>
public sealed class GifPalette
{
    private readonly byte[] lookup = new byte[32768];

    /// <summary>256 × RGB，未用的槽位为 0。</summary>
    public byte[] Rgb { get; } = new byte[768];
    public int Count { get; private set; }

    public byte IndexOf(ushort color15) => lookup[color15];

    public static GifPalette Build(ushort[] colors, bool[] skip, int maxColors)
    {
        var histogram = new int[32768];
        for (var i = 0; i < colors.Length; i++)
            if (!skip[i]) histogram[colors[i]]++;
        var used = Enumerable.Range(0, 32768).Where(c => histogram[c] > 0).ToList();
        var palette = new GifPalette();
        if (used.Count == 0) return palette;

        var boxes = new List<List<int>> { used };
        while (boxes.Count < maxColors)
        {
            // 切像素最多、且还能切的盒子
            var target = boxes.Where(b => b.Count > 1).OrderByDescending(b => b.Sum(c => (long)histogram[c])).FirstOrDefault();
            if (target is null) break;
            boxes.Remove(target);
            var channel = WidestChannel(target);
            target.Sort((p, q) => Channel(p, channel).CompareTo(Channel(q, channel)));
            var total = target.Sum(c => (long)histogram[c]);
            long acc = 0;
            var cut = 1;
            for (; cut < target.Count - 1; cut++)
            {
                acc += histogram[target[cut - 1]];
                if (acc * 2 >= total) break;
            }
            boxes.Add(target.GetRange(0, cut));
            boxes.Add(target.GetRange(cut, target.Count - cut));
        }

        for (var i = 0; i < boxes.Count; i++)
        {
            long r = 0, g = 0, b = 0, n = 0;
            foreach (var c in boxes[i])
            {
                long weight = histogram[c];
                r += Channel(c, 0) * weight;
                g += Channel(c, 1) * weight;
                b += Channel(c, 2) * weight;
                n += weight;
                palette.lookup[c] = (byte)i;
            }
            palette.Rgb[i * 3] = Expand(r / n);
            palette.Rgb[i * 3 + 1] = Expand(g / n);
            palette.Rgb[i * 3 + 2] = Expand(b / n);
        }
        palette.Count = boxes.Count;
        return palette;
    }

    private static int Channel(int c, int channel) => channel switch { 0 => (c >> 10) & 31, 1 => (c >> 5) & 31, _ => c & 31 };

    private static int WidestChannel(List<int> box)
    {
        var best = 0;
        var bestRange = -1;
        for (var ch = 0; ch < 3; ch++)
        {
            int min = 31, max = 0;
            foreach (var c in box)
            {
                var v = Channel(c, ch);
                if (v < min) min = v;
                if (v > max) max = v;
            }
            if (max - min > bestRange) { bestRange = max - min; best = ch; }
        }
        return best;
    }

    private static byte Expand(long v5) => (byte)((v5 << 3) | (v5 >> 2));
}

/// <summary>GIF 的变长 LZW。码表满 4096 时发清除码重来。</summary>
public static class GifLzw
{
    public static void Write(Stream output, byte[] indices, int minCodeSize)
    {
        output.WriteByte((byte)minCodeSize);
        var clear = 1 << minCodeSize;
        var end = clear + 1;
        var writer = new BitPacker(output);
        var table = new Dictionary<int, int>();
        var codeSize = minCodeSize + 1;
        var next = end + 1;
        writer.Write(clear, codeSize);
        if (indices.Length == 0)
        {
            writer.Write(end, codeSize);
            writer.Finish();
            return;
        }
        var prefix = (int)indices[0];
        for (var i = 1; i < indices.Length; i++)
        {
            var k = indices[i];
            var key = (prefix << 8) | k;
            if (table.TryGetValue(key, out var code))
            {
                prefix = code;
                continue;
            }
            writer.Write(prefix, codeSize);
            if (next < 4096)
            {
                table[key] = next++;
                if (next > (1 << codeSize) && codeSize < 12) codeSize++;
            }
            else
            {
                writer.Write(clear, codeSize);
                table.Clear();
                codeSize = minCodeSize + 1;
                next = end + 1;
            }
            prefix = k;
        }
        writer.Write(prefix, codeSize);
        writer.Write(end, codeSize);
        writer.Finish();
    }

    /// <summary>低位在前打包，再按 255 字节一块写出。</summary>
    private sealed class BitPacker(Stream output)
    {
        private readonly List<byte> block = new(255);
        private int buffer, bits;

        public void Write(int code, int size)
        {
            buffer |= code << bits;
            bits += size;
            while (bits >= 8)
            {
                Push((byte)(buffer & 0xFF));
                buffer >>= 8;
                bits -= 8;
            }
        }

        public void Finish()
        {
            if (bits > 0) Push((byte)(buffer & 0xFF));
            buffer = bits = 0;
            if (block.Count > 0) FlushBlock();
            output.WriteByte(0);
        }

        private void Push(byte b)
        {
            block.Add(b);
            if (block.Count == 255) FlushBlock();
        }

        private void FlushBlock()
        {
            output.WriteByte((byte)block.Count);
            output.Write(block.ToArray());
            block.Clear();
        }
    }
}
