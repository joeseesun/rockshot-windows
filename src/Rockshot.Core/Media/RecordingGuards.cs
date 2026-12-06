/**
 * [INPUT]: 无依赖；时间以秒（double）注入，便于单测
 * [OUTPUT]: MicLevel（RMS → dBFS、电平表归一化）、MutedMicGuard（开录 5 秒静音提醒状态机）、
 *           DiscardAction 与 DiscardDecision、InlineDiscardGuard（重录 / 删除的两次点击确认）
 * [POS]: 录屏防翻车的纯规则，阈值照抄 macOS RecordingMicLevelMath、RecordingMutedMicGuard、RecordingInlineDiscardGuard。
 *        App/Recording 的录前电平表、录制浮条的静音提醒与重录、删除按钮都只读这里的判定。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Media;

public static class MicLevel
{
    public const float SilenceFloorDbfs = -120f;
    /// <summary>电平表的量程：-52 dBFS 以下算 0，-8 dBFS 满格。</summary>
    public const float MeterMinDbfs = -52f;
    public const float MeterMaxDbfs = -8f;

    public static float Dbfs(float rms) => rms > 1e-6f ? Math.Max(SilenceFloorDbfs, 20f * MathF.Log10(rms)) : SilenceFloorDbfs;

    public static float Rms(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return 0;
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return (float)Math.Sqrt(sum / samples.Length);
    }

    /// <summary>dBFS → 0…1 的电平表长度。</summary>
    public static float Meter(float dbfs) =>
        dbfs <= MeterMinDbfs ? 0 : Math.Clamp((dbfs - MeterMinDbfs) / (MeterMaxDbfs - MeterMinDbfs), 0, 1);
}

/// <summary>
/// 开录后的前 5 秒（不计暂停）麦克风一直低于 -58 dBFS，就提示「麦克风好像没声音」。
/// 提示出现后，只要电平超过 -48 dBFS 立刻收起；用户手动关掉后本次录制不再提示。
/// 5 秒内一个样本都没到（设备坏了）也会提示，所以界面要定时调用 EvaluateElapsed。
/// </summary>
public sealed class MutedMicGuard
{
    public const double WindowSeconds = 5;
    public const float DeadThresholdDbfs = -58f;
    public const float RecoveryThresholdDbfs = -48f;

    private bool active;
    private bool paused;
    private double? segmentStart;
    private double accumulated;
    private bool heardSignal;
    private bool dismissed;

    public bool IsWarningVisible { get; private set; }

    public void Start(double now)
    {
        active = true;
        paused = false;
        segmentStart = now;
        accumulated = 0;
        heardSignal = false;
        dismissed = false;
        IsWarningVisible = false;
    }

    public void Pause(double now)
    {
        if (!active || paused) return;
        if (segmentStart is { } s) accumulated += Math.Max(0, now - s);
        segmentStart = null;
        paused = true;
    }

    public void Resume(double now)
    {
        if (!active || !paused) return;
        segmentStart = now;
        paused = false;
    }

    public void Reset()
    {
        active = false;
        IsWarningVisible = false;
    }

    public void Dismiss()
    {
        dismissed = true;
        IsWarningVisible = false;
    }

    public double ActiveSeconds(double now) =>
        !active ? 0 : paused || segmentStart is null ? accumulated : accumulated + Math.Max(0, now - segmentStart.Value);

    /// <summary>没有样本到达时也要检查时间。</summary>
    public void EvaluateElapsed(double now)
    {
        if (!active || paused || dismissed) return;
        if (ActiveSeconds(now) >= WindowSeconds && !heardSignal) IsWarningVisible = true;
    }

    public void Record(float dbfs, double now)
    {
        if (!active || paused) return;
        if (dbfs > RecoveryThresholdDbfs)
        {
            heardSignal = true;
            IsWarningVisible = false;
            return;
        }
        var elapsed = ActiveSeconds(now);
        if (elapsed <= WindowSeconds && dbfs >= DeadThresholdDbfs)
        {
            heardSignal = true;
            return;
        }
        if (elapsed >= WindowSeconds && !heardSignal && !dismissed) IsWarningVisible = true;
    }
}

public enum DiscardAction { Restart, Delete }

public enum DiscardDecision { ExecuteNow, Armed, ExecuteConfirmed }

/// <summary>
/// 录制中的「重录」「删除」不弹模态框：录了 10 秒以内重录一点就走，3 秒以内删除一点就走；
/// 更长的录制要在 3.5 秒内再点一次同一个按钮才执行，免得一下误点丢掉长片段。
/// </summary>
public sealed class InlineDiscardGuard
{
    public const int RestartConfirmAfterSeconds = 10;
    public const int DeleteConfirmAfterSeconds = 3;
    public const double ConfirmWindowSeconds = 3.5;

    public DiscardAction? Armed { get; private set; }
    private double armedAt;

    public static bool RequiresConfirmation(DiscardAction action, int elapsedSeconds) =>
        elapsedSeconds > (action == DiscardAction.Restart ? RestartConfirmAfterSeconds : DeleteConfirmAfterSeconds);

    public DiscardDecision Tap(DiscardAction action, int elapsedSeconds, double now)
    {
        Prune(now);
        if (!RequiresConfirmation(action, elapsedSeconds))
        {
            Armed = null;
            return DiscardDecision.ExecuteNow;
        }
        if (Armed == action)
        {
            Armed = null;
            return DiscardDecision.ExecuteConfirmed;
        }
        Armed = action;
        armedAt = now;
        return DiscardDecision.Armed;
    }

    public void Prune(double now)
    {
        if (Armed is not null && now - armedAt > ConfirmWindowSeconds) Armed = null;
    }
}
