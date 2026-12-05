/**
 * [INPUT]: 依赖 Infrastructure/Strings（文案表）、System.Globalization（系统界面语言）、System.Windows.Markup
 * [OUTPUT]: L10n（T 取文案、SetLanguage 切换 en / zh-Hans / system、IsChinese）、Loc 标记扩展（XAML 写 {l:Loc key}）
 * [POS]: 全应用唯一的界面文案来源。代码与 XAML 都按 key 取字，缺 key 时返回 key 本身（自检会报出）。
 *        语言切换在下次打开窗口时生效；托盘菜单在重启后生效。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Windows.Markup;

namespace Rockshot.App.Infrastructure;

internal static class L10n
{
    private static Dictionary<string, string> current = Strings.Zh;

    public static bool IsChinese { get; private set; } = true;

    /// <summary>language 取值 "system" / "en" / "zh-Hans"。</summary>
    public static void SetLanguage(string language)
    {
        IsChinese = language switch
        {
            "en" => false,
            "zh-Hans" or "zh" => true,
            _ => CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase),
        };
        current = IsChinese ? Strings.Zh : Strings.En;
    }

    public static string T(string key) =>
        current.TryGetValue(key, out var v) ? v : key;
}

/// <summary>XAML 用法：xmlns:l="clr-namespace:Rockshot.App.Infrastructure"，Text="{l:Loc panel.copy}"。</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }
    public LocExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => L10n.T(Key);
}
