/**
 * [INPUT]: 依赖 NAudio.Wasapi（WasapiLoopbackCapture 系统声音、WasapiCapture 麦克风）、Infrastructure/Log
 * [OUTPUT]: AudioMixer（Start、Read 按录制时间取 48 kHz 立体声 16 位 PCM、Pause、Dispose、HasSources、MicLevel 每块麦克风数据的 dBFS）、
 *           AudioSamples（各种 WASAPI 格式的单个样本解码与整块 RMS，录前电平探针也用）
 * [POS]: 录屏的音频来源。每个源各自转成 48 kHz 立体声浮点放进队列；Read 按请求的帧数从各队列取出相加。
 *        系统声音安静时 WASAPI 不送数据，所以缺的部分补静音，由调用方按录制时钟节拍拉取。
 *        设备打不开（没有声卡、被占用）时记日志并跳过该源，录屏照常进行。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Rockshot.App.Infrastructure;
using MicLevelMath = Rockshot.Core.Media.MicLevel;

namespace Rockshot.App.Recording;

internal sealed class AudioMixer : IDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    /// <summary>每个源最多缓存 1 秒，防止麦克风时钟漂移让队列无限增长。</summary>
    private const int MaxQueuedFrames = SampleRate;

    private sealed class Source(IWaveIn capture, string name)
    {
        public IWaveIn Capture { get; } = capture;
        public string Name { get; } = name;
        public Queue<float> Samples { get; } = new();
        public double ResamplePos;
    }

    private readonly List<Source> sources = [];
    private volatile Source[] activeSources = [];
    private volatile bool paused;

    public bool HasSources => activeSources.Length > 0;

    /// <summary>每块麦克风数据的电平（dBFS），在音频线程上回调。暂停时不回调。</summary>
    public Action<float>? MicLevel { get; set; }

    public AudioMixer(bool systemAudio, bool microphone)
    {
        if (systemAudio) TryAdd(() => new WasapiLoopbackCapture(), "system");
        if (microphone) TryAdd(() => new WasapiCapture(), "microphone");
    }

    private void TryAdd(Func<IWaveIn> create, string name)
    {
        try
        {
            var capture = create();
            var source = new Source(capture, name);
            capture.DataAvailable += (_, e) => OnData(source, e.Buffer, e.BytesRecorded);
            sources.Add(source);
            activeSources = [.. sources];
            Log.Info($"Audio source {name}: {capture.WaveFormat}");
        }
        catch (Exception e)
        {
            Log.Warn($"Audio source {name} unavailable: {e.Message}");
        }
    }

    public void Start()
    {
        foreach (var s in sources.ToList())
        {
            try { s.Capture.StartRecording(); }
            catch (Exception e)
            {
                Log.Warn($"Audio source {s.Name} failed to start: {e.Message}");
                sources.Remove(s);
                try { s.Capture.Dispose(); } catch { }
            }
        }
        activeSources = [.. sources];
    }

    public bool Paused
    {
        set => paused = value;
    }

    /// <summary>取 frames 个立体声帧，按 16 位 PCM 小端写出。缺数据的源贡献静音。</summary>
    public byte[] Read(int frames)
    {
        var mix = new float[frames * Channels];
        foreach (var s in activeSources)
            lock (s.Samples)
            {
                var available = Math.Min(mix.Length, s.Samples.Count);
                for (var i = 0; i < available; i++) mix[i] += s.Samples.Dequeue();
            }
        var bytes = new byte[mix.Length * 2];
        for (var i = 0; i < mix.Length; i++)
        {
            var v = (short)(Math.Clamp(mix[i], -1f, 1f) * short.MaxValue);
            bytes[i * 2] = (byte)v;
            bytes[i * 2 + 1] = (byte)(v >> 8);
        }
        return bytes;
    }

    /// <summary>设备数据 → 立体声浮点 → 线性插值到 48 kHz → 入队。暂停时丢弃。</summary>
    private void OnData(Source s, byte[] buffer, int count)
    {
        if (paused || count == 0) return;
        var format = s.Capture.WaveFormat;
        var channels = format.Channels;
        var bytesPerSample = format.BitsPerSample / 8;
        if (channels <= 0 || bytesPerSample <= 0) return;
        var frameCount = count / (bytesPerSample * channels);
        if (frameCount <= 0) return;
        var isFloat = AudioSamples.IsFloat(format);
        float Sample(int frame, int ch) =>
            AudioSamples.Read(buffer, (frame * channels + Math.Min(ch, channels - 1)) * bytesPerSample, bytesPerSample, isFloat);
        if (s.Name == "microphone" && MicLevel is { } level) level(MicLevelMath.Dbfs(AudioSamples.Rms(format, buffer, count)));
        var step = (double)format.SampleRate / SampleRate;
        lock (s.Samples)
        {
            // 跨块边界的那一点插值省掉：误差不到一个采样
            if (s.ResamplePos < 0) s.ResamplePos = 0;
            while (s.ResamplePos < frameCount - 1)
            {
                var i = (int)s.ResamplePos;
                var t = (float)(s.ResamplePos - i);
                for (var ch = 0; ch < Channels; ch++)
                    s.Samples.Enqueue(Sample(i, ch) * (1 - t) + Sample(i + 1, ch) * t);
                s.ResamplePos += step;
            }
            s.ResamplePos -= frameCount;
            while (s.Samples.Count > MaxQueuedFrames * Channels) s.Samples.Dequeue();
        }
    }

    public void Dispose()
    {
        activeSources = [];
        foreach (var s in sources)
        {
            try { s.Capture.StopRecording(); } catch (Exception e) { Log.Warn($"Audio stop {s.Name}: {e.Message}"); }
            s.Capture.Dispose();
        }
        sources.Clear();
    }
}

internal static class AudioSamples
{
    public static bool IsFloat(WaveFormat f) =>
        f.Encoding == WaveFormatEncoding.IeeeFloat || (f.Encoding == WaveFormatEncoding.Extensible && f.BitsPerSample == 32);

    public static float Read(byte[] buffer, int offset, int bytesPerSample, bool isFloat) => bytesPerSample switch
    {
        4 when isFloat => BitConverter.ToSingle(buffer, offset),
        4 => BitConverter.ToInt32(buffer, offset) / 2147483648f,
        3 => ((buffer[offset] << 8 | buffer[offset + 1] << 16 | buffer[offset + 2] << 24) >> 8) / 8388608f,
        _ => BitConverter.ToInt16(buffer, offset) / 32768f,
    };

    /// <summary>整块数据所有声道样本的 RMS。</summary>
    public static float Rms(WaveFormat format, byte[] buffer, int count)
    {
        var bytes = format.BitsPerSample / 8;
        var n = count / bytes;
        if (n == 0) return 0;
        var isFloat = IsFloat(format);
        double sum = 0;
        for (var i = 0; i < n; i++)
        {
            var v = Read(buffer, i * bytes, bytes, isFloat);
            sum += v * v;
        }
        return (float)Math.Sqrt(sum / n);
    }
}
