/**
 * [INPUT]: 无外部依赖（纯规则与常量表）
 * [OUTPUT]: TextEditKeyAction、TextAnnotationRules（字号边界、等比缩放、标签内边距与圆角、按键动作、精选字体表）、ContrastHalo（亮度判定、反差描边色与箭头描边宽）
 * [POS]: 标注编辑器文字与高对比描边的纯规则底座，无 WPF 依赖，macOS/Windows 均可通过 Core 单测验证。
 *        App 层 AnnotateDocument、AnnotateRenderer、AnnotateCanvas、AnnotateTextStyleBar 与 AnnotateWindow 共用这些规则。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Annotate;

public enum TextEditKeyAction { None, InsertNewline, Commit, Cancel }

public static class TextAnnotationRules
{
    public const double MinFontSize = 8;
    public const double MaxFontSize = 144;
    public const double SliderMinFontSize = 12;
    public const double SliderMaxFontSize = 72;
    public const double DefaultFontSize = 24;
    public const double MinBoxWidth = 48;
    public const string DefaultFontFamily = "Microsoft YaHei UI";

    /// <summary>
    /// 文字编辑态按键裁决：Esc 取消，Ctrl+Enter 提交，纯 Enter/Shift+Enter 换行。
    /// </summary>
    public static TextEditKeyAction ResolveEditKey(bool isEnter, bool isEscape, bool ctrl, bool alt)
    {
        if (isEscape) return TextEditKeyAction.Cancel;
        if (isEnter && ctrl) return TextEditKeyAction.Commit;
        if (isEnter && !ctrl && !alt) return TextEditKeyAction.InsertNewline;
        return TextEditKeyAction.None;
    }

    public static double ClampFontSize(double size) =>
        double.IsNaN(size) || double.IsInfinity(size)
            ? DefaultFontSize
            : Math.Clamp(size, MinFontSize, MaxFontSize);

    public static (double PadX, double PadY) LabelPadding(double fontSize, bool hasBackground)
    {
        if (!hasBackground) return (4, 4);
        var clamped = ClampFontSize(fontSize);
        return (Math.Clamp(clamped * 0.55, 9, 18), Math.Clamp(clamped * 0.32, 5, 10));
    }

    public static double LabelCornerRadius(double width, double height, double fontSize)
    {
        var clamped = ClampFontSize(fontSize);
        var shortSide = Math.Min(Math.Max(0, width), Math.Max(0, height));
        return Math.Min(Math.Clamp(clamped * 0.16, 4, 16), shortSide * 0.25);
    }

    public static double ScaleFontSize(double oldFontSize, double oldWidth, double newWidth)
    {
        if (oldWidth <= 1) return ClampFontSize(oldFontSize);
        return ClampFontSize(oldFontSize * (Math.Max(MinBoxWidth, newWidth) / oldWidth));
    }

    /// <summary>Windows 精选内置字体。</summary>
    public static readonly IReadOnlyList<(string Family, string LabelEn, string LabelZh)> CuratedFonts =
    [
        ("Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑"),
        ("Segoe UI", "Segoe UI (System)", "系统默认"),
        ("DengXian", "DengXian", "等线"),
        ("KaiTi", "KaiTi", "楷体"),
        ("SimHei", "SimHei", "黑体"),
        ("Consolas", "Consolas (Mono)", "等宽代码"),
    ];

    /// <summary>可选开源中文字体：本机已安装时优先置顶展示。</summary>
    public static readonly IReadOnlyList<(string Family, string LabelEn, string LabelZh)> OptionalOpenFonts =
    [
        ("LXGW WenKai", "LXGW WenKai", "霞鹜文楷"),
        ("Noto Sans SC", "Noto Sans SC", "思源黑体"),
        ("Noto Serif SC", "Noto Serif SC", "思源宋体"),
    ];
}

public static class ContrastHalo
{
    public static bool IsLightColor(byte r, byte g, byte b) =>
        0.299 * r + 0.587 * g + 0.114 * b > 184.0;

    /// <summary>浅色主体配深炭描边，深色/高饱和主体配纯白描边。</summary>
    public static (byte A, byte R, byte G, byte B) OutlineColor(byte r, byte g, byte b) =>
        IsLightColor(r, g, b)
            ? ((byte)0xE0, (byte)0x1A, (byte)0x1C, (byte)0x24)
            : ((byte)0xF5, (byte)0xFF, (byte)0xFF, (byte)0xFF);

    public static double ArrowOutlineWidth(double stroke) =>
        Math.Max(1.5, 1.1 + Math.Max(stroke, 1) * 0.32);
}
