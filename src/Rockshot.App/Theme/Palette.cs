/**
 * [INPUT]: 依赖 Shell/SystemTheme、Microsoft.Win32.SystemEvents
 * [OUTPUT]: Palette（Apply 写入 Rs.* 画刷并跟随系统深浅色切换）、Glyphs（Segoe Fluent Icons 码位）
 * [POS]: 自绘界面（面板、快速访问、标注、设置卡片）的唯一配色来源。XAML 一律用 DynamicResource Rs.*，
 *        不写死颜色。标准控件交给 WPF Fluent 主题，两者都跟随系统深浅色。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Rockshot.App.Shell;

namespace Rockshot.App.Theme;

internal static class Palette
{
    private static readonly Dictionary<string, (string Light, string Dark)> Colors = new()
    {
        ["Rs.WindowBg"] = ("#FFFFFF", "#0A0A0A"),
        ["Rs.SidebarBg"] = ("#FAFAFA", "#111111"),
        ["Rs.CardBg"] = ("#FFFFFF", "#171717"),
        ["Rs.CardHover"] = ("#F5F5F5", "#1F1F1F"),
        ["Rs.Selected"] = ("#EAF1FF", "#172554"),
        ["Rs.Text"] = ("#171717", "#EDEDED"),
        ["Rs.TextMuted"] = ("#737373", "#A1A1A1"),
        ["Rs.Stroke"] = ("#EAEAEA", "#262626"),
        ["Rs.Accent"] = ("#2563EB", "#3B82F6"),
        ["Rs.OnAccent"] = ("#FFFFFF", "#FFFFFF"),
        ["Rs.Success"] = ("#16A34A", "#4ADE80"),
        ["Rs.Danger"] = ("#DC2626", "#F87171"),
        ["Rs.ChipBg"] = ("#F1F1F1", "#262626"),
        ["Rs.Overlay"] = ("#E6FFFFFF", "#E60A0A0A"),
        ["Rs.Checker"] = ("#F3F3F3", "#1A1A1A"),
    };

    public static bool IsDark { get; private set; }

    public static void Apply()
    {
        IsDark = SystemTheme.IsDark;
        var resources = Application.Current.Resources;
        foreach (var (key, (light, dark)) in Colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(IsDark ? dark : light));
            brush.Freeze();
            resources[key] = brush;
        }
    }

    public static void FollowSystem()
    {
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
                Application.Current.Dispatcher.BeginInvoke(Apply);
        };
    }

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}

/// <summary>Segoe Fluent Icons（Win11）/ Segoe MDL2 Assets（Win10）共有的码位。</summary>
internal static class Glyphs
{
    public const string FontFamily = "Segoe Fluent Icons, Segoe MDL2 Assets";
    public const string Copy = "";
    public const string Delete = "";
    public const string Star = "";
    public const string StarFilled = "";
    public const string Search = "";
    public const string Settings = "";
    public const string Link = "";
    public const string Camera = "";
    public const string Document = "";
    public const string Folder = "";
    public const string Edit = "";
    public const string Pin = "";
    public const string Save = "";
    public const string Close = "";
    public const string Tag = "";
    public const string Photo = "";
    public const string Video = "";
    public const string Audio = "";
    public const string Library = "";
    public const string Text = "";
    public const string Code = "";
    public const string Color = "";
    public const string Globe = "";
    public const string Archive = "";
    public const string Grid = "";
    public const string Slides = "";
    public const string Paste = "";
    public const string Undo = "";
    public const string Redo = "";
    public const string ZoomIn = "";
    public const string ZoomOut = "";
    public const string Checkmark = "";
    public const string OpenFolder = "";
}
