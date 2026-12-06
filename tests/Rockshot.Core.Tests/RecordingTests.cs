/**
 * [INPUT]: 依赖 Rockshot.Core.Media（GifEncoder、RecordingMath）、Rockshot.Core.Capture.PixelFrame、Rockshot.Core.Config
 * [OUTPUT]: GIF 编码往返（内置最小解码器合成帧，逐像素比对）、帧差与静止帧合并、码率与尺寸规则、[recording] 配置读写
 * [POS]: 录屏的纯逻辑单测。MP4 编码依赖 Windows Media Foundation，只在 CI 自检里验证。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Capture;
using Rockshot.Core.Config;
using Rockshot.Core.Media;
using Xunit;

namespace Rockshot.Core.Tests;

public class RecordingTests
{
    private static PixelFrame Frame(int w, int h, Func<int, int, (byte R, byte G, byte B)> color)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (r, g, b) = color(x, y);
                var i = (y * w + x) * 4;
                px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255;
            }
        return new PixelFrame(w, h, px);
    }

    /// <summary>5 位精度：编码器按 15 位颜色量化，取高 5 位的值才能精确往返。</summary>
    private static byte Q(int v) => (byte)((v & 0xF8) | ((v & 0xF8) >> 5));

    [Fact]
    public void GifRoundTripsFramesAndDelays()
    {
        const int w = 40, h = 30;
        var a = Frame(w, h, (x, y) => (Q(x / 4 * 24), Q(y / 5 * 40), Q(100)));
        var b = Frame(w, h, (x, y) => x is >= 10 and < 20 && y is >= 5 and < 12 ? ((byte)255, (byte)0, (byte)0) : (Q(x / 4 * 24), Q(y / 5 * 40), Q(100)));
        using var ms = new MemoryStream();
        using (var gif = new GifEncoder(ms, w, h))
        {
            gif.AddFrame(a, 100);
            gif.AddFrame(a, 100); // 静止帧：并入上一帧
            gif.AddFrame(b, 80);
            gif.Finish();
            Assert.Equal(2, gif.FramesWritten);
        }
        var frames = MiniGifDecoder.Decode(ms.ToArray());
        Assert.Equal(2, frames.Count);
        Assert.Equal(20, frames[0].DelayCs);
        Assert.Equal(8, frames[1].DelayCs);
        Assert.Equal(a.Bgra, frames[0].Bgra);
        Assert.Equal(b.Bgra, frames[1].Bgra);
    }

    [Fact]
    public void ManyColorsAreQuantizedToAPalette()
    {
        const int w = 64, h = 64;
        var f = Frame(w, h, (x, y) => ((byte)(x * 4), (byte)(y * 4), (byte)((x + y) * 2)));
        using var ms = new MemoryStream();
        using (var gif = new GifEncoder(ms, w, h)) gif.AddFrame(f, 100);
        var decoded = Assert.Single(MiniGifDecoder.Decode(ms.ToArray()));
        double diff = 0;
        for (var i = 0; i < f.Bgra.Length; i++) diff += Math.Abs(f.Bgra[i] - decoded.Bgra[i]);
        Assert.True(diff / f.Bgra.Length < 12, $"mean error {diff / f.Bgra.Length}");
    }

    [Fact]
    public void RecordingNumbers()
    {
        Assert.Equal(2_500_000u, RecordingMath.Bitrate(100, 100, 30, RecordingQuality.High));
        Assert.Equal((uint)(1920 * 1080 * 30 * 0.2), RecordingMath.Bitrate(1920, 1080, 30, RecordingQuality.High));
        Assert.Equal((1280, 720), RecordingMath.EvenSize(1281, 721));
        Assert.Equal((960, 540), RecordingMath.GifSize(1920, 1080));
        Assert.Equal(15, RecordingMath.GifFps(30));
        Assert.Equal("01:05", RecordingMath.FormatElapsed(TimeSpan.FromSeconds(65)));
    }

    [Fact]
    public void RecordingSectionRoundTripsThroughToml()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rs-{Guid.NewGuid():N}.toml");
        try
        {
            File.WriteAllText(path, "[recording]\noutput_mode = \"gif\"\nfps = 24\ncapture_microphone = false\nformat = \"mov\"\n");
            var store = new ConfigStore(path);
            var config = store.Load(out var issues);
            Assert.Empty(issues);
            Assert.Equal(RecordingOutput.Gif, config.Recording.Output);
            Assert.Equal(24, config.Recording.Fps);
            Assert.False(config.Recording.Microphone);
            store.Save(config);
            var text = File.ReadAllText(path);
            Assert.Contains("format = \"mov\"", text);
            Assert.Contains("capture_microphone = false", text);
        }
        finally { File.Delete(path); }
    }
}

/// <summary>测试用最小 GIF 解码器：只支持本编码器写出的结构（局部色表、处置方式 1、透明色）。</summary>
internal static class MiniGifDecoder
{
    public sealed record DecodedFrame(byte[] Bgra, int DelayCs);

    public static List<DecodedFrame> Decode(byte[] data)
    {
        var p = 6;
        int w = data[p] | data[p + 1] << 8, h = data[p + 2] | data[p + 3] << 8;
        p += 7;
        var canvas = new byte[w * h * 4];
        var frames = new List<DecodedFrame>();
        int delay = 0, transparent = -1;
        while (p < data.Length)
        {
            var b = data[p++];
            if (b == 0x3B) break;
            if (b == 0x21)
            {
                var label = data[p++];
                if (label == 0xF9)
                {
                    var flags = data[p + 1];
                    delay = data[p + 2] | data[p + 3] << 8;
                    transparent = (flags & 1) != 0 ? data[p + 4] : -1;
                }
                while (data[p] != 0) p += data[p] + 1;
                p++;
                continue;
            }
            // 0x2C 图像
            int x0 = data[p] | data[p + 1] << 8, y0 = data[p + 2] | data[p + 3] << 8;
            int fw = data[p + 4] | data[p + 5] << 8, fh = data[p + 6] | data[p + 7] << 8;
            var packed = data[p + 8];
            p += 9;
            var size = 2 << (packed & 7);
            var palette = data.AsSpan(p, size * 3).ToArray();
            p += size * 3;
            var minCode = data[p++];
            var lzw = new List<byte>();
            while (data[p] != 0) { lzw.AddRange(data.AsSpan(p + 1, data[p]).ToArray()); p += data[p] + 1; }
            p++;
            var indices = Lzw(lzw.ToArray(), minCode, fw * fh);
            for (var i = 0; i < indices.Length; i++)
            {
                if (indices[i] == transparent) continue;
                var c = ((y0 + i / fw) * w + x0 + i % fw) * 4;
                canvas[c] = palette[indices[i] * 3 + 2];
                canvas[c + 1] = palette[indices[i] * 3 + 1];
                canvas[c + 2] = palette[indices[i] * 3];
                canvas[c + 3] = 255;
            }
            frames.Add(new DecodedFrame((byte[])canvas.Clone(), delay));
        }
        return frames;
    }

    private static int[] Lzw(byte[] bytes, int minCode, int count)
    {
        int clear = 1 << minCode, end = clear + 1;
        var table = new List<int[]>();
        void Reset()
        {
            table.Clear();
            for (var i = 0; i < clear; i++) table.Add([i]);
            table.Add([]);
            table.Add([]);
        }
        Reset();
        var output = new List<int>(count);
        int codeSize = minCode + 1, bitPos = 0;
        int[]? prev = null;
        while (true)
        {
            var code = 0;
            for (var i = 0; i < codeSize; i++, bitPos++)
                if ((bytes[bitPos >> 3] >> (bitPos & 7) & 1) != 0) code |= 1 << i;
            if (code == clear) { Reset(); codeSize = minCode + 1; prev = null; continue; }
            if (code == end) break;
            int[] entry;
            if (code < table.Count) entry = table[code];
            else entry = [.. prev!, prev![0]];
            output.AddRange(entry);
            if (prev is not null && table.Count < 4096) table.Add([.. prev, entry[0]]);
            if (table.Count == 1 << codeSize && codeSize < 12) codeSize++;
            prev = entry;
        }
        return output.ToArray();
    }
}
