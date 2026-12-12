/**
 * [INPUT]: 无外部依赖（纯 .NET 时间戳与错误码规则）
 * [OUTPUT]: Mp4VideoSampleTiming、Mp4VideoTimeline（首帧归零、严格单调、1 帧前瞻非重叠时长、收尾冲刷）、
 *           Mp4TimelinePolicy（NormalizeTimestamp、ShouldEndAudio、IsRecoverableHardwareEncoderError）
 * [POS]: MP4 录屏的时间线与硬件编码回退纯策略。App/Recording/Mp4Writer 只做 WinRT MediaStreamSource 壳层，
 *        所有时间戳规范化、音视频 EOF 对齐与 0x80004005 / MF_E_* / DXGI 硬件回退裁决集中于此，便于跨平台单测。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Media;

/// <summary>规范化后的单个视频样本时间（相对于首帧 0 时刻）。</summary>
public readonly record struct Mp4VideoSampleTiming(TimeSpan Timestamp, TimeSpan Duration);

/// <summary>
/// MP4 视频帧时间线：以第一帧为 0 起点，保留 1 帧前瞻以按真实间隔计算非重叠时长，
/// 丢弃重复/倒退/过密帧，收尾时以名义帧时长或停录间隔冲刷最后一帧。
/// </summary>
public sealed class Mp4VideoTimeline
{
    public static readonly TimeSpan DefaultMinFrameStep = TimeSpan.FromMilliseconds(1);
    public static readonly TimeSpan DefaultMaxFrameDuration = TimeSpan.FromSeconds(5);

    private readonly long minFrameStepTicks;
    private readonly long maxFrameDurationTicks;
    private long pendingTimestampTicks;
    private bool flushed;

    public TimeSpan NominalFrameDuration { get; }
    public bool HasOrigin { get; private set; }
    public TimeSpan Origin { get; private set; }
    public TimeSpan LastEmittedEnd { get; private set; }
    /// <summary>最近接受帧的归一化时间戳（ticks）；未收到任何帧时为 -1。</summary>
    public long LastAcceptedTimestampTicks { get; private set; } = -1;

    public Mp4VideoTimeline(int fps, TimeSpan? minFrameStep = null, TimeSpan? maxFrameDuration = null)
    {
        var safeFps = Math.Max(1, fps);
        NominalFrameDuration = TimeSpan.FromTicks(Math.Max(1L, TimeSpan.TicksPerSecond / safeFps));
        minFrameStepTicks = Math.Max(1L, (minFrameStep ?? DefaultMinFrameStep).Ticks);
        maxFrameDurationTicks = Math.Max(NominalFrameDuration.Ticks, (maxFrameDuration ?? DefaultMaxFrameDuration).Ticks);
    }

    /// <summary>
    /// 投递一帧原始时钟时间戳。返回 true 表示帧被接受；若已有上一待发帧，则通过 emitted 输出上一帧的非重叠时间。
    /// 返回 false 表示重复、倒退或间隔小于最小步长，调用方应丢弃此帧。
    /// </summary>
    public bool TryAccept(TimeSpan rawTimestamp, out Mp4VideoSampleTiming? emitted)
    {
        emitted = null;
        if (flushed) return false;

        if (!HasOrigin)
        {
            HasOrigin = true;
            Origin = rawTimestamp;
            pendingTimestampTicks = 0;
            LastAcceptedTimestampTicks = 0;
            return true;
        }

        var normalizedTicks = rawTimestamp.Ticks - Origin.Ticks;
        var deltaTicks = normalizedTicks - pendingTimestampTicks;
        if (deltaTicks < minFrameStepTicks) return false;

        var durationTicks = Math.Clamp(deltaTicks, minFrameStepTicks, maxFrameDurationTicks);
        emitted = new Mp4VideoSampleTiming(TimeSpan.FromTicks(pendingTimestampTicks), TimeSpan.FromTicks(durationTicks));
        LastEmittedEnd = TimeSpan.FromTicks(pendingTimestampTicks + durationTicks);
        pendingTimestampTicks = normalizedTicks;
        LastAcceptedTimestampTicks = normalizedTicks;
        return true;
    }

    /// <summary>停录时冲刷最后一帧；无帧或已冲刷则返回 false。</summary>
    public bool TryFlush(out Mp4VideoSampleTiming emitted, TimeSpan? stopRawTimestamp = null)
    {
        if (!HasOrigin || flushed)
        {
            emitted = default;
            return false;
        }

        flushed = true;
        var durationTicks = NominalFrameDuration.Ticks;
        if (stopRawTimestamp is { } stopRaw)
        {
            var gapTicks = (stopRaw.Ticks - Origin.Ticks) - pendingTimestampTicks;
            if (gapTicks > durationTicks)
                durationTicks = Math.Min(gapTicks, maxFrameDurationTicks);
        }

        emitted = new Mp4VideoSampleTiming(TimeSpan.FromTicks(pendingTimestampTicks), TimeSpan.FromTicks(durationTicks));
        LastEmittedEnd = TimeSpan.FromTicks(pendingTimestampTicks + durationTicks);
        return true;
    }
}

public static class Mp4TimelinePolicy
{
    public static TimeSpan NormalizeTimestamp(TimeSpan rawTimestamp, TimeSpan origin)
    {
        var ticks = rawTimestamp.Ticks - origin.Ticks;
        return ticks > 0 ? TimeSpan.FromTicks(ticks) : TimeSpan.Zero;
    }

    /// <summary>
    /// 音频流 EOF 裁决：未停录绝不结束；停录且无视频帧立即结束；否则覆盖到 lastVideoTicks + maxAudioTailTicks 后结束。
    /// </summary>
    public static bool ShouldEndAudio(bool completed, long audioPositionTicks, long lastVideoTicks, long maxAudioTailTicks)
    {
        if (!completed) return false;
        if (lastVideoTicks < 0) return true;
        var tail = Math.Max(0L, maxAudioTailTicks);
        var limit = lastVideoTicks > long.MaxValue - tail ? long.MaxValue : lastVideoTicks + tail;
        return audioPositionTicks >= limit;
    }

    /// <summary>
    /// 判断 MediaTranscoder 抛出的 HRESULT 是否属于硬件编码器 / Media Foundation / DXGI 可回退到软编的故障。
    /// 磁盘满、权限拒绝、文件占用、主动取消等系统错误不触发回退。
    /// </summary>
    public static bool IsRecoverableHardwareEncoderError(int hresult)
    {
        var code = unchecked((uint)hresult);
        if (code is 0x80004005u // E_FAIL
            or 0x80004001u      // E_NOTIMPL
            or 0x80070057u)     // E_INVALIDARG
            return true;

        var facility = code >> 16;
        return facility is 0xC00Du // Media Foundation (MF_E_*)
            or 0x887Au;            // DXGI (DXGI_ERROR_*)
    }
}
