/**
 * [INPUT]: 依赖 Shell/MessageWindow 的 Hotkey 事件、Infrastructure/Native.RegisterHotKey、Rockshot.Core.Input.HotkeyGesture、Rockshot.Core.Config.ShortcutAction
 * [OUTPUT]: HotkeyManager（Apply 按配置注册全部快捷键并返回冲突项、Suspend / Resume、Triggered 事件）、VirtualKeys
 * [POS]: 全局快捷键的唯一注册点。设置页录入快捷键时先 Suspend，避免按下的组合直接触发截图。
 *        注册失败（被别的程序占用）的动作回报给设置页显示冲突。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows.Input;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Config;
using Rockshot.Core.Input;

namespace Rockshot.App.Shell;

internal sealed class HotkeyManager
{
    private readonly MessageWindow window;
    private readonly Dictionary<int, ShortcutAction> registered = [];
    private Dictionary<ShortcutAction, string> current = [];

    public event Action<ShortcutAction>? Triggered;

    /// <summary>上次 Apply 时注册失败的动作。</summary>
    public IReadOnlyCollection<ShortcutAction> Conflicts { get; private set; } = [];

    public HotkeyManager(MessageWindow window)
    {
        this.window = window;
        window.Hotkey += id =>
        {
            if (registered.TryGetValue(id, out var action)) Triggered?.Invoke(action);
        };
    }

    public IReadOnlyCollection<ShortcutAction> Apply(IReadOnlyDictionary<ShortcutAction, string> shortcuts)
    {
        current = new Dictionary<ShortcutAction, string>(shortcuts);
        UnregisterAll();
        var conflicts = new List<ShortcutAction>();
        var id = 1;
        foreach (var (action, text) in shortcuts)
        {
            var gesture = HotkeyGesture.Parse(text);
            if (gesture is null) continue;
            var vk = VirtualKeys.FromName(gesture.Key);
            if (vk == 0) { conflicts.Add(action); continue; }
            var mods = Native.MOD_NOREPEAT;
            if (gesture.Modifiers.HasFlag(HotkeyModifiers.Alt)) mods |= Native.MOD_ALT;
            if (gesture.Modifiers.HasFlag(HotkeyModifiers.Ctrl)) mods |= Native.MOD_CONTROL;
            if (gesture.Modifiers.HasFlag(HotkeyModifiers.Shift)) mods |= Native.MOD_SHIFT;
            if (gesture.Modifiers.HasFlag(HotkeyModifiers.Win)) mods |= Native.MOD_WIN;
            if (Native.RegisterHotKey(window.Handle, id, mods, vk))
            {
                registered[id] = action;
                id++;
            }
            else
            {
                conflicts.Add(action);
                Log.Warn($"Hotkey conflict: {action.Key()} = {text}");
            }
        }
        Conflicts = conflicts;
        return conflicts;
    }

    public void Suspend() => UnregisterAll();

    public void Resume() => Apply(current);

    private void UnregisterAll()
    {
        foreach (var id in registered.Keys) Native.UnregisterHotKey(window.Handle, id);
        registered.Clear();
    }
}

internal static class VirtualKeys
{
    public static int FromName(string name)
    {
        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
        }
        if (name.Length >= 2 && name[0] == 'F' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 24) return 0x6F + f;
        return name switch
        {
            "PrintScreen" => 0x2C,
            "Space" => 0x20,
            "Enter" => 0x0D,
            "Escape" => 0x1B,
            "Tab" => 0x09,
            "Backspace" => 0x08,
            "Delete" => 0x2E,
            "Insert" => 0x2D,
            "Home" => 0x24,
            "End" => 0x23,
            "PageUp" => 0x21,
            "PageDown" => 0x22,
            "Up" => 0x26,
            "Down" => 0x28,
            "Left" => 0x25,
            "Right" => 0x27,
            _ => 0,
        };
    }

    /// <summary>WPF 按键转配置文件里的键名；修饰键本身与不支持的键返回 null。</summary>
    public static string? NameOf(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return key.ToString();
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return ((char)('0' + (key - Key.NumPad0))).ToString();
        if (key is >= Key.F1 and <= Key.F24) return key.ToString();
        return key switch
        {
            Key.Snapshot => "PrintScreen",
            Key.Space => "Space",
            Key.Enter => "Enter",
            Key.Tab => "Tab",
            Key.Back => "Backspace",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            _ => null,
        };
    }
}
