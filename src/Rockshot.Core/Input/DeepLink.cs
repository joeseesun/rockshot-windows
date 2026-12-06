/**
 * [INPUT]: 依赖 Config/RockshotConfig 的 ShortcutAction
 * [OUTPUT]: DeepLinkKind、DeepLink（Parse 解析 rockshot:// 链接；FromArgs 把命令行动词转成同一条链接）
 * [POS]: rockshot:// 链接与命令行的唯一路由表。路由与别名照抄 macOS 版 RockshotDeepLinkHandler，
 *        同一条链接两端行为一致。App 层只按解析结果分派，不自己拼路由。
 *        Windows 没有的功能（智能元素、抠图、云上传等）解析为 null，由调用方提示「不支持」。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;

namespace Rockshot.Core.Input;

public enum DeepLinkKind
{
    /// <summary>执行一个快捷键动作。</summary>
    Run,
    /// <summary>打开设置，Page 为页面键（可空）。</summary>
    Settings,
    /// <summary>打开工具窗口：combine、slicer、bento、measure；Files 是 ?file= 参数。</summary>
    Tool,
}

public sealed record DeepLink(DeepLinkKind Kind, ShortcutAction Action = default, string? Page = null, string? Tool = null)
{
    public const string Scheme = "rockshot";

    public IReadOnlyList<string> Files { get; init; } = [];

    // ============================================================
    // MARK: - Parse
    // ============================================================

    public static DeepLink? Parse(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (!uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase)) return null;

        var parts = new[] { uri.Host }
            .Concat(uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString))
            .Where(p => p.Length > 0)
            .Select(p => p.ToLowerInvariant())
            .ToArray();
        var command = string.Join('/', parts);
        var query = ParseQuery(uri.Query);

        DeepLink Run(ShortcutAction a) => new(DeepLinkKind.Run, a);
        DeepLink OpenTool(string name) => new(DeepLinkKind.Tool, Tool: name) { Files = Values(query, "file") };

        switch (command)
        {
            case "capture/fullscreen" or "capture-screen" or "capture-fullscreen" or "fullscreen" or "screenshot/fullscreen":
                return Run(ShortcutAction.Fullscreen);
            case "capture/area" or "capture-area" or "area" or "screenshot/area":
                return Run(ShortcutAction.Area);
            case "capture/repeat-area" or "repeat-area" or "capture-repeat-area" or "screenshot/repeat-area":
                return Run(ShortcutAction.RepeatArea);
            case "capture/delayed" or "delayed-capture" or "capture-delayed" or "screenshot/delayed":
                return Run(ShortcutAction.DelayedCapture);
            case "capture/application" or "capture/window" or "application-capture" or "window-capture" or "screenshot/window"
                or "capture/active-window" or "capture/focused-window" or "active-window-capture" or "active-window" or "screenshot/active-window":
                return Run(ShortcutAction.ActiveWindow);
            case "capture/scrolling" or "scrolling-capture" or "capture-scrolling" or "scrolling" or "screenshot/scrolling":
                return Run(ShortcutAction.ScrollingCapture);
            case "capture/ocr" or "capture/text" or "capture-text" or "ocr" or "text":
                return Run(ShortcutAction.Ocr);
            case "capture/translate" or "translate" or "capture-translate" or "translate-text":
                return Run(ShortcutAction.Translate);
            case "record/screen" or "record-screen" or "screen-recording" or "recording" or "record":
                return Run(ShortcutAction.Record);
            case "open/annotate" or "annotate" or "open-annotate":
                return Run(ShortcutAction.Annotate);
            case "open/history" or "history" or "capture-history" or "open/clipboard" or "clipboard" or "clipboard-history":
                return Run(ShortcutAction.Clipboard);
            case "tools/pick-color" or "pick-color" or "color-picker":
                return Run(ShortcutAction.PickColor);
            case "open/combine" or "combine" or "combine-images" or "open-combine":
                return OpenTool("combine");
            case "open/slicer" or "slicer" or "slice" or "open-slicer":
                return OpenTool("slicer");
            case "open/bento" or "bento" or "before-after" or "open-bento":
                return OpenTool("bento");
            case "tools/measure" or "tools/ruler" or "measure" or "ruler" or "screen-ruler" or "measure-screen":
                return OpenTool("measure");
            case "settings" or "preferences":
                return new(DeepLinkKind.Settings, Page: SettingsPage(Values(query, "tab").FirstOrDefault()));
        }
        if (parts.Length > 1 && parts[0] is "settings" or "preferences")
            return new(DeepLinkKind.Settings, Page: SettingsPage(Values(query, "tab").FirstOrDefault() ?? parts[1]));
        return null;
    }

    /// <summary>
    /// 命令行动词 → 链接：`capture area`、`record`、`open combine --file a.png`、`settings capture`。
    /// 第一个参数本身就是 rockshot:// 链接时原样解析。不认识返回 null。
    /// </summary>
    public static DeepLink? FromArgs(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return null;
        if (args[0].StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase)) return Parse(args[0]);
        var words = new List<string>();
        var files = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] is "--file" or "-f" && i + 1 < args.Count) files.Add(args[++i]);
            else if (args[i].StartsWith('-')) return null;
            else words.Add(args[i]);
        }
        var link = Parse($"{Scheme}://{string.Join('/', words.Select(Uri.EscapeDataString))}");
        return link is null || files.Count == 0 ? link : link with { Files = files };
    }

    // ============================================================
    // MARK: - Helpers
    // ============================================================

    /// <summary>mac 的设置页名 → Windows 设置页键。Windows 没有的页面落到最接近的一页。</summary>
    public static string? SettingsPage(string? name) => name?.ToLowerInvariant() switch
    {
        "general" or "menubar" or "menu-bar" or "permissions" or "privacy" => "general",
        "capture" or "screenshots" or "screenshot" or "annotate" or "annotation" or "annotations"
            or "translate" or "translation" or "translations" or "recording" => "capture",
        "quick-access" or "quickaccess" => "quickAccess",
        "history" or "clipboard" or "clips" => "clipboard",
        "shortcuts" or "keyboard-shortcuts" => "shortcuts",
        "advanced" or "configuration" or "config" or "toml" or "command-line" or "commandline" or "cli" => "advanced",
        "about" => "about",
        _ => null,
    };

    private static Dictionary<string, List<string>> ParseQuery(string query)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            var value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            if (!result.TryGetValue(key, out var list)) result[key] = list = [];
            list.Add(value);
        }
        return result;
    }

    /// <summary>取某个参数的全部非空值；file:// 链接转成本地路径。</summary>
    private static List<string> Values(Dictionary<string, List<string>> query, string key) =>
        query.TryGetValue(key, out var list)
            ? list.Where(v => v.Length > 0)
                .Select(v => key == "file" && Uri.TryCreate(v, UriKind.Absolute, out var u) && u.IsFile ? u.LocalPath : v)
                .ToList()
            : [];
}
