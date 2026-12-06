/**
 * [INPUT]: 依赖 Clips/ClipFeed 的 FeedItem；系统写操作经 IPasteQueueOutput，用户手按 Ctrl+V 经 IPasteKeyObserver，时间与延时由构造参数注入
 * [OUTPUT]: PasteQueueOrder、PasteOutcome、IPasteQueueOutput、IPasteKeyObserver、PasteQueue（连续粘贴栈状态机）
 * [POS]: 「连续粘贴栈」的唯一状态源，照抄 macOS PasteQueueManager。面板多选、右键与连续收集都经 Enqueue / SetCollecting 进来；
 *        胶囊浮窗只读它的状态并回调 PasteNext / Skip / Clear / Stop。
 *        队首先「上膛」写进剪贴板：用户在别的程序手按 Ctrl+V，或点「粘贴下一项」，都会消费它，0.3 秒后给下一项上膛。
 *        上膛用剪贴板序号判断「剪贴板上还是不是它」：别人改过剪贴板，手按 Ctrl+V 不算消费。
 *        自己发出的 Ctrl+V 会被键盘观察看到，0.5 秒内忽略。连续收集时不上膛，否则用户每次新复制都会被队首覆盖。
 *        Windows 总能用 SendInput 发 Ctrl+V，所以没有 mac 的「无辅助功能权限」分支。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Clips;

public enum PasteQueueOrder { Fifo, Lifo }

public abstract record PasteOutcome
{
    public sealed record Pasted(Guid Id) : PasteOutcome;
    public sealed record Empty : PasteOutcome;
}

/// <summary>粘贴栈对系统的写操作。测试用假实现替换。</summary>
public interface IPasteQueueOutput
{
    /// <summary>把条目写进剪贴板（不入库）。失败返回 false。</summary>
    bool Write(FeedItem item);
    /// <summary>向前台窗口发送 Ctrl+V。</summary>
    void SendPaste();
    /// <summary>剪贴板序号（GetClipboardSequenceNumber），每次写入都变。</summary>
    uint ChangeCount { get; }
}

/// <summary>观察用户在其他程序里按下的 Ctrl+V。</summary>
public interface IPasteKeyObserver
{
    void Start(Action onPasteKey);
    void Stop();
}

public sealed class PasteQueue(
    IPasteQueueOutput output,
    IPasteKeyObserver keys,
    PasteQueueOrder order = PasteQueueOrder.Fifo,
    Func<DateTimeOffset>? clock = null,
    Action<TimeSpan, Action>? schedule = null)
{
    /// <summary>目标程序读取剪贴板需要时间，给下一项上膛前先等一等。</summary>
    public static readonly TimeSpan RearmDelay = TimeSpan.FromMilliseconds(300);
    /// <summary>自己发出的 Ctrl+V 会被全局观察看到，这段时间内忽略。</summary>
    public static readonly TimeSpan SyntheticKeyWindow = TimeSpan.FromMilliseconds(500);

    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    private readonly Action<TimeSpan, Action> later = schedule ?? ((delay, work) => Task.Delay(delay).ContinueWith(_ => work()));
    private readonly List<FeedItem> pending = [];
    private readonly Dictionary<Guid, DateTimeOffset> collectedDates = [];
    private uint? armedChangeCount;
    private DateTimeOffset ignoreKeysUntil = DateTimeOffset.MinValue;
    private DateTimeOffset collectStartedAt = DateTimeOffset.MinValue;
    private bool observing;

    /// <summary>任何可见状态变化后触发，界面据此刷新。</summary>
    public event Action? Changed;

    public PasteQueueOrder Order { get; private set; } = order;
    public bool IsCollecting { get; private set; }
    public int CompletedCount { get; private set; }
    public Guid? ArmedId { get; private set; }
    public PasteOutcome? LastOutcome { get; private set; }

    public IReadOnlyList<FeedItem> Pending => pending;
    public bool IsActive => pending.Count > 0 || IsCollecting;
    public FeedItem? Next => pending.Count == 0 ? null : Order == PasteQueueOrder.Fifo ? pending[0] : pending[^1];
    /// <summary>按粘贴顺序排列的待粘贴条目，首项即 Next。</summary>
    public IEnumerable<FeedItem> Upcoming => Order == PasteQueueOrder.Fifo ? pending : Enumerable.Reverse(pending);
    public int TotalCount => CompletedCount + pending.Count;
    /// <summary>下一项在整个队列中的序号（从 1 开始），用于 [n/N]。</summary>
    public int Position => Math.Min(CompletedCount + 1, Math.Max(TotalCount, 1));

    // ============================================================
    // MARK: - Editing
    // ============================================================

    /// <summary>追加条目，已在队列里的忽略。返回实际加入的数量。</summary>
    public int Enqueue(IEnumerable<FeedItem> items)
    {
        var known = pending.Select(i => i.Id).ToHashSet();
        var added = items.Where(i => known.Add(i.Id)).ToList();
        if (added.Count == 0) return 0;
        pending.AddRange(added);
        LastOutcome = null;
        RefreshArming();
        Notify();
        return added.Count;
    }

    public void SetOrder(PasteQueueOrder value)
    {
        if (value == Order) return;
        Order = value;
        RefreshArming();
        Notify();
    }

    public void ToggleOrder() => SetOrder(Order == PasteQueueOrder.Fifo ? PasteQueueOrder.Lifo : PasteQueueOrder.Fifo);

    /// <summary>跳过下一项，不粘贴。</summary>
    public void Skip()
    {
        if (Next is not { } next) return;
        Remove(next);
        LastOutcome = null;
        FinishIfDrained();
        RefreshArming();
        Notify();
    }

    /// <summary>清空队列。连续收集的开关不变。</summary>
    public void Clear()
    {
        pending.Clear();
        CompletedCount = 0;
        LastOutcome = null;
        Disarm();
        FinishIfDrained();
        Notify();
    }

    /// <summary>清空并关闭连续收集，浮窗随之收起。</summary>
    public void Stop()
    {
        IsCollecting = false;
        Clear();
        StopObserving();
        Notify();
    }

    // ============================================================
    // MARK: - Live collect
    // ============================================================

    public void SetCollecting(bool enabled)
    {
        if (enabled == IsCollecting) return;
        IsCollecting = enabled;
        if (enabled)
        {
            collectStartedAt = now();
            collectedDates.Clear();
            Disarm();
        }
        else
        {
            FinishIfDrained();
            RefreshArming();
        }
        Notify();
    }

    public void ToggleCollecting() => SetCollecting(!IsCollecting);

    /// <summary>把开始收集之后新出现（或重新复制而顶到最前）的条目按时间顺序追加到队尾。传入当前完整的 feed 即可。</summary>
    public void Collect(IEnumerable<FeedItem> feed)
    {
        if (!IsCollecting) return;
        var fresh = feed.Where(IsNew).OrderBy(i => i.Date).ToList();
        if (fresh.Count > 0) Enqueue(fresh);
    }

    private bool IsNew(FeedItem item)
    {
        if (item.Date <= collectStartedAt) return false;
        if (collectedDates.TryGetValue(item.Id, out var seen) && item.Date <= seen) return false;
        collectedDates[item.Id] = item.Date;
        return true;
    }

    // ============================================================
    // MARK: - Paste
    // ============================================================

    /// <summary>粘贴下一项：已上膛且剪贴板没被改过就直接发 Ctrl+V，否则先写入。写不进的条目丢掉，继续下一项。</summary>
    public PasteOutcome PasteNext()
    {
        PasteOutcome outcome = new PasteOutcome.Empty();
        while (Next is { } next)
        {
            var armedAndFresh = ArmedId == next.Id && armedChangeCount == output.ChangeCount;
            if (!armedAndFresh && !output.Write(next))
            {
                Remove(next);
                continue;
            }
            ignoreKeysUntil = now() + SyntheticKeyWindow;
            output.SendPaste();
            Remove(next);
            Disarm();
            FinishIfDrained();
            ScheduleRearm();
            outcome = new PasteOutcome.Pasted(next.Id);
            break;
        }
        if (outcome is PasteOutcome.Empty) Disarm();
        LastOutcome = outcome;
        Notify();
        return outcome;
    }

    /// <summary>用户在其他程序手按了 Ctrl+V。只有上膛条目仍在剪贴板上时才算消费它。</summary>
    public void HandleUserPasteKey()
    {
        if (ArmedId is not { } armed || now() < ignoreKeysUntil || armedChangeCount != output.ChangeCount) return;
        if (pending.FirstOrDefault(i => i.Id == armed) is not { } item) return;
        Remove(item);
        Disarm();
        LastOutcome = new PasteOutcome.Pasted(item.Id);
        FinishIfDrained();
        ScheduleRearm();
        Notify();
    }

    // ============================================================
    // MARK: - Arming
    // ============================================================

    /// <summary>保证「剪贴板上放着的就是队首」。队首没变且剪贴板没被别人改过时不重写。</summary>
    private void RefreshArming()
    {
        if (IsCollecting || pending.Count == 0)
        {
            Disarm();
            return;
        }
        StartObserving();
        while (Next is { } next)
        {
            if (ArmedId == next.Id && armedChangeCount == output.ChangeCount) return;
            if (output.Write(next))
            {
                ArmedId = next.Id;
                armedChangeCount = output.ChangeCount;
                return;
            }
            Remove(next);
        }
        Disarm();
        FinishIfDrained();
    }

    private void Disarm()
    {
        ArmedId = null;
        armedChangeCount = null;
    }

    private void ScheduleRearm() => later(RearmDelay, () =>
    {
        RefreshArming();
        Notify();
    });

    private void StartObserving()
    {
        if (observing) return;
        observing = true;
        keys.Start(HandleUserPasteKey);
    }

    private void StopObserving()
    {
        if (!observing) return;
        observing = false;
        keys.Stop();
    }

    // ============================================================
    // MARK: - Bookkeeping
    // ============================================================

    private void Remove(FeedItem item)
    {
        var index = pending.FindIndex(i => i.Id == item.Id);
        if (index < 0) return;
        pending.RemoveAt(index);
        CompletedCount++;
        if (ArmedId == item.Id) Disarm();
    }

    /// <summary>队列走完且不在收集：进度归零，停止按键观察，浮窗收起。</summary>
    private void FinishIfDrained()
    {
        if (pending.Count > 0 || IsCollecting) return;
        CompletedCount = 0;
        Disarm();
        StopObserving();
    }

    private void Notify() => Changed?.Invoke();
}
