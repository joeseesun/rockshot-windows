/**
 * [INPUT]: 无
 * [OUTPUT]: HotkeyModifiers 位标志、HotkeyGesture（Parse / ToString，键名用 Windows 写法）
 * [POS]: 配置文件 [shortcuts] 段与设置页快捷键框的文本格式。平台无关；
 *        App/Shell/HotkeyManager 再把键名映射成虚拟键码注册。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Input;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Ctrl = 2,
    Shift = 4,
    Win = 8,
}

public sealed record HotkeyGesture(HotkeyModifiers Modifiers, string Key)
{
    /// <summary>解析 "Ctrl+Shift+4"。修饰键顺序与大小写不限；没有主键或没有修饰键返回 null。</summary>
    public static HotkeyGesture? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var mods = HotkeyModifiers.None;
        string? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= HotkeyModifiers.Ctrl; break;
                case "alt" or "option": mods |= HotkeyModifiers.Alt; break;
                case "shift": mods |= HotkeyModifiers.Shift; break;
                case "win" or "windows" or "meta": mods |= HotkeyModifiers.Win; break;
                default:
                    if (key is not null) return null;
                    key = NormalizeKey(raw);
                    break;
            }
        }
        if (key is null) return null;
        // 功能键可以单独使用（如 PrintScreen、F1），其他键必须带修饰键
        if (mods == HotkeyModifiers.None && !IsStandaloneKey(key)) return null;
        return new HotkeyGesture(mods, key);
    }

    private static bool IsStandaloneKey(string key) =>
        key == "PrintScreen" || (key.Length >= 2 && key[0] == 'F' && int.TryParse(key[1..], out _));

    private static string NormalizeKey(string raw)
    {
        var lower = raw.ToLowerInvariant();
        return lower switch
        {
            "prtsc" or "printscreen" or "print" or "snapshot" => "PrintScreen",
            "space" => "Space",
            "enter" or "return" => "Enter",
            "esc" or "escape" => "Escape",
            "tab" => "Tab",
            "backspace" => "Backspace",
            "delete" or "del" => "Delete",
            "insert" or "ins" => "Insert",
            "home" => "Home",
            "end" => "End",
            "pageup" or "pgup" => "PageUp",
            "pagedown" or "pgdn" => "PageDown",
            "up" => "Up",
            "down" => "Down",
            "left" => "Left",
            "right" => "Right",
            _ when lower.Length == 1 => lower.ToUpperInvariant(),
            _ when lower[0] == 'f' && int.TryParse(lower[1..], out var n) && n is >= 1 and <= 24 => $"F{n}",
            _ => raw,
        };
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(Key);
        return string.Join("+", parts);
    }
}
