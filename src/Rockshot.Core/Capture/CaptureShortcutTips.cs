/**
 * [INPUT]: 无外部依赖（纯领域规则与文案 key 映射）
 * [OUTPUT]: CaptureTipMode、CaptureShortcutTip、CaptureShortcutTips（按模式轮换返回 1–2 条上下文快捷键提示）
 * [POS]: 截屏选区左下角轻提示胶囊的纯逻辑层，供 Windows / Linux 选区覆盖窗复用并支持单元测试。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Capture;

public enum CaptureTipMode { Area, Text, PickColor }

public sealed record CaptureShortcutTip(string KeyCap, string LabelKey);

public static class CaptureShortcutTips
{
    private static readonly CaptureShortcutTip[] AreaPool =
    [
        new("Space", "overlay.tip.dragMove"),
        new("T", "overlay.tip.pinImmediately"),
        new("C", "overlay.tip.copyColor"),
        new("X", "overlay.tip.toggleColorFormat"),
        new("Esc", "overlay.tip.cancel"),
    ];

    private static readonly CaptureShortcutTip[] TextPool =
    [
        new("Space", "overlay.tip.dragMove"),
        new("Esc", "overlay.tip.cancel"),
    ];

    private static readonly CaptureShortcutTip[] PickColorPool =
    [
        new("X", "overlay.tip.toggleColorFormat"),
        new("C", "overlay.tip.copyColor"),
    ];

    public static IReadOnlyList<CaptureShortcutTip> PoolFor(CaptureTipMode mode) => mode switch
    {
        CaptureTipMode.Text => TextPool,
        CaptureTipMode.PickColor => PickColorPool,
        _ => AreaPool,
    };

    /// <summary>按轮换游标取出 1–2 条不重复提示，并推进游标供下一次截图轮换。</summary>
    public static IReadOnlyList<CaptureShortcutTip> TakeNext(CaptureTipMode mode, ref int cursor, int maxCount = 2)
    {
        var pool = PoolFor(mode);
        if (pool.Count == 0 || maxCount <= 0) return [];
        var count = Math.Min(maxCount, pool.Count);
        var start = ((cursor % pool.Count) + pool.Count) % pool.Count;
        var result = new CaptureShortcutTip[count];
        for (var i = 0; i < count; i++)
            result[i] = pool[(start + i) % pool.Count];
        cursor = (start + count) % pool.Count;
        return result;
    }
}
