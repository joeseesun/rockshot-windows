/**
 * [INPUT]: 依赖 Rockshot.Core.Media（GifEncoder、RecordingMath、Mp4VideoTimeline、Mp4TimelinePolicy）、Rockshot.Core.Capture.PixelFrame、Rockshot.Core.Config
 * [OUTPUT]: GIF 编码往返（内置最小解码器合成帧，逐像素比对）、帧差与静止帧合并、码率与尺寸规则（含 H.264 软编 2048 上限与 64 下限夹紧）、MP4 时间线归零/非重叠时长/音视频 EOF/硬件回退错误码裁决、[recording] 配置读写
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

    [Fact]
    public void Mp4TimelineNormalizesOriginAndProducesNonOverlappingMonotonicDurations()
    {
        var timeline = new Mp4VideoTimeline(fps: 30);
        var samples = new List<Mp4VideoSampleTiming>();

        // 首帧带非零采集延迟（42 ms），归一化后应从 0 开始
        Assert.True(timeline.TryAccept(TimeSpan.FromMilliseconds(42), out var e0));
        Assert.Null(e0);
        Assert.True(timeline.HasOrigin);
        Assert.Equal(TimeSpan.FromMilliseconds(42), timeline.Origin);
        Assert.Equal(0L, timeline.LastAcceptedTimestampTicks);

        Assert.True(timeline.TryAccept(TimeSpan.FromMilliseconds(75), out var e1));
        Assert.NotNull(e1);
        samples.Add(e1.Value);

        Assert.True(timeline.TryAccept(TimeSpan.FromMilliseconds(112), out var e2));
        Assert.NotNull(e2);
        samples.Add(e2.Value);

        // 停录于 162 ms（距离最后一帧 112 ms 有 50 ms 尾段）
        Assert.True(timeline.TryFlush(out var finalSample, stopRawTimestamp: TimeSpan.FromMilliseconds(162)));
        samples.Add(finalSample);
        Assert.False(timeline.TryFlush(out _));

        Assert.Equal(3, samples.Count);
        Assert.Equal(TimeSpan.Zero, samples[0].Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(33), samples[0].Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(33), samples[1].Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(37), samples[1].Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(70), samples[2].Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(50), samples[2].Duration);

        // 严格单调且绝不重叠
        for (var i = 1; i < samples.Count; i++)
        {
            Assert.True(samples[i].Timestamp > samples[i - 1].Timestamp);
            Assert.True(samples[i - 1].Timestamp + samples[i - 1].Duration <= samples[i].Timestamp);
        }
        Assert.Equal(TimeSpan.FromMilliseconds(120), timeline.LastEmittedEnd);
    }

    [Fact]
    public void Mp4TimelineDropsDuplicateBackwardsAndSubMillisecondFrames()
    {
        var timeline = new Mp4VideoTimeline(fps: 30);

        Assert.True(timeline.TryAccept(TimeSpan.FromMilliseconds(50), out var first));
        Assert.Null(first);

        // 相同、倒退、小于 1 ms 抖动的帧都应丢弃，不污染待发帧
        Assert.False(timeline.TryAccept(TimeSpan.FromMilliseconds(50), out _));
        Assert.False(timeline.TryAccept(TimeSpan.FromMilliseconds(48), out _));
        Assert.False(timeline.TryAccept(TimeSpan.FromTicks(TimeSpan.FromMilliseconds(50).Ticks + 5_000), out _));

        Assert.True(timeline.TryAccept(TimeSpan.FromMilliseconds(90), out var emitted));
        Assert.NotNull(emitted);
        Assert.Equal(TimeSpan.Zero, emitted.Value.Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(40), emitted.Value.Duration);
    }

    [Fact]
    public void Mp4TimelineHandlesSingleFrameZeroFrameAndLongStallClamping()
    {
        // 零帧直接冲刷
        var empty = new Mp4VideoTimeline(fps: 30);
        Assert.Equal(-1L, empty.LastAcceptedTimestampTicks);
        Assert.False(empty.TryFlush(out _));

        // 单帧立即停录：必须输出从 0 开始的名义帧时长样本
        var single = new Mp4VideoTimeline(fps: 30);
        Assert.True(single.TryAccept(TimeSpan.FromMilliseconds(120), out var pending));
        Assert.Null(pending);
        Assert.True(single.TryFlush(out var only, stopRawTimestamp: TimeSpan.FromMilliseconds(125)));
        Assert.Equal(TimeSpan.Zero, only.Timestamp);
        Assert.Equal(single.NominalFrameDuration, only.Duration);
        Assert.False(single.TryFlush(out _));
        Assert.False(single.TryAccept(TimeSpan.FromMilliseconds(200), out _));

        // 长时间卡顿（12 s）：时长夹紧到上限且不与下一帧重叠
        var stalled = new Mp4VideoTimeline(fps: 30, maxFrameDuration: TimeSpan.FromSeconds(5));
        Assert.True(stalled.TryAccept(TimeSpan.FromMilliseconds(10), out _));
        Assert.True(stalled.TryAccept(TimeSpan.FromSeconds(12.01), out var clamped));
        Assert.NotNull(clamped);
        Assert.Equal(TimeSpan.Zero, clamped.Value.Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(5), clamped.Value.Duration);
        Assert.True(stalled.TryFlush(out var tail, stopRawTimestamp: TimeSpan.FromSeconds(25)));
        Assert.Equal(TimeSpan.FromSeconds(12), tail.Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(5), tail.Duration);
    }

    [Fact]
    public void Mp4AudioEofPolicyAlignsWithVideoAndPreventsEmptyOrInfiniteTail()
    {
        var frameTicks = TimeSpan.TicksPerSecond / 30;
        var chunkTicks = TimeSpan.FromMilliseconds(20).Ticks;

        // 录制中绝不结束，哪怕音频位置暂时超过视频或尚未收到首帧
        Assert.False(Mp4TimelinePolicy.ShouldEndAudio(completed: false, audioPositionTicks: 0, lastVideoTicks: -1, maxAudioTailTicks: frameTicks));
        Assert.False(Mp4TimelinePolicy.ShouldEndAudio(completed: false, audioPositionTicks: TimeSpan.FromSeconds(5).Ticks, lastVideoTicks: TimeSpan.FromSeconds(1).Ticks, maxAudioTailTicks: frameTicks));

        // 停录且零视频帧（修复旧版 lastVideo == TimeSpan.MinValue 竞态）：立即结束
        Assert.True(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: 0, lastVideoTicks: -1, maxAudioTailTicks: frameTicks));

        // 极短单帧录制（lastVideoTicks = 0，tail = 33.3 ms）：允许发出覆盖该帧的 20 ms 块，随后结束
        Assert.False(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: 0, lastVideoTicks: 0, maxAudioTailTicks: frameTicks));
        Assert.False(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: chunkTicks, lastVideoTicks: 0, maxAudioTailTicks: frameTicks));
        Assert.True(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: chunkTicks * 2, lastVideoTicks: 0, maxAudioTailTicks: frameTicks));

        // 音频已超前于视频尾部：立即结束
        var threeSec = TimeSpan.FromSeconds(3).Ticks;
        Assert.True(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: threeSec + frameTicks, lastVideoTicks: threeSec, maxAudioTailTicks: frameTicks));
        Assert.True(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: threeSec + TimeSpan.FromMilliseconds(200).Ticks, lastVideoTicks: threeSec, maxAudioTailTicks: frameTicks));

        // 负尾容差与溢出边界安全
        Assert.True(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: threeSec, lastVideoTicks: threeSec, maxAudioTailTicks: -100));
        Assert.False(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: long.MaxValue - 1, lastVideoTicks: long.MaxValue - 5, maxAudioTailTicks: 100));
        Assert.True(Mp4TimelinePolicy.ShouldEndAudio(completed: true, audioPositionTicks: long.MaxValue, lastVideoTicks: long.MaxValue - 5, maxAudioTailTicks: 100));

        // 归一化时钟辅助函数
        Assert.Equal(TimeSpan.FromMilliseconds(150), Mp4TimelinePolicy.NormalizeTimestamp(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(50)));
        Assert.Equal(TimeSpan.Zero, Mp4TimelinePolicy.NormalizeTimestamp(TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(50)));
    }

    [Theory]
    [InlineData(1920, 1080, true, 1920, 1080)]
    [InlineData(1281, 721, true, 1280, 720)]
    [InlineData(2048, 2048, true, 2048, 2048)]
    [InlineData(2049, 1080, true, 2048, 1080)]
    [InlineData(1080, 2049, true, 1080, 2048)]
    [InlineData(2560, 1440, true, 2048, 1152)]
    [InlineData(2560, 1600, true, 2048, 1280)]
    [InlineData(3840, 2160, true, 2048, 1152)]
    [InlineData(2160, 3840, true, 1152, 2048)]
    [InlineData(3440, 1440, true, 2048, 858)]
    [InlineData(5120, 2880, true, 2048, 1152)]
    [InlineData(8000, 80, true, 2048, 64)]
    [InlineData(80, 8000, true, 64, 2048)]
    [InlineData(64, 64, true, 64, 64)]
    [InlineData(63, 63, true, 64, 64)]
    [InlineData(32, 24, true, 64, 64)]
    [InlineData(0, -12, true, 64, 64)]
    [InlineData(3840, 2160, false, 3840, 2160)]
    [InlineData(2561, 1441, false, 2560, 1440)]
    [InlineData(40, 30, false, 64, 64)]
    [InlineData(40, 201, false, 64, 200)]
    public void H264OutputSizeClampsSoftwareCeilingMinimumAndEvenDimensions(
        int width,
        int height,
        bool softwareEncoder,
        int expectedWidth,
        int expectedHeight)
    {
        var (actualW, actualH) = RecordingMath.H264OutputSize(width, height, softwareEncoder);
        Assert.Equal((expectedWidth, expectedHeight), (actualW, actualH));
        Assert.Equal(0, actualW % 2);
        Assert.Equal(0, actualH % 2);
        Assert.True(actualW >= RecordingMath.H264MinSide);
        Assert.True(actualH >= RecordingMath.H264MinSide);
        if (softwareEncoder)
        {
            Assert.True(actualW <= RecordingMath.SoftwareH264MaxSide);
            Assert.True(actualH <= RecordingMath.SoftwareH264MaxSide);
        }
    }

    [Theory]
    [InlineData(unchecked((int)0x80004005), true)]  // E_FAIL (GitHub Issue #19)
    [InlineData(unchecked((int)0x80004001), true)]  // E_NOTIMPL
    [InlineData(unchecked((int)0x80070057), true)]  // E_INVALIDARG
    [InlineData(unchecked((int)0xC00D36B4), true)]  // MF_E_INVALIDMEDIATYPE
    [InlineData(unchecked((int)0xC00D36D5), true)]  // MF_E_HW_MFT_FAILED_START_STREAMING
    [InlineData(unchecked((int)0xC00D5212), true)]  // MF_E_TOPO_CODEC_NOT_FOUND
    [InlineData(unchecked((int)0x887A0005), true)]  // DXGI_ERROR_DEVICE_REMOVED
    [InlineData(unchecked((int)0x887A0006), true)]  // DXGI_ERROR_DEVICE_HUNG
    [InlineData(0, false)]                          // S_OK
    [InlineData(unchecked((int)0x80070070), false)] // ERROR_DISK_FULL
    [InlineData(unchecked((int)0x80070005), false)] // E_ACCESSDENIED
    [InlineData(unchecked((int)0x80070020), false)] // ERROR_SHARING_VIOLATION
    [InlineData(unchecked((int)0x80004004), false)] // E_ABORT
    [InlineData(unchecked((int)0x800704C7), false)] // ERROR_CANCELLED
    public void Mp4HardwareFallbackMatchesRecoverableEncoderHResults(int hresult, bool expected)
    {
        Assert.Equal(expected, Mp4TimelinePolicy.IsRecoverableHardwareEncoderError(hresult));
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
