/**
 * [INPUT]: 无外部依赖（纯 C# 值类型与几何/像素数学）
 * [OUTPUT]: BackdropSourceKind、BackdropPatternKind、BackdropLightingKind、WallpaperFitMode、BackdropAspectRatio、BackdropPatternPreset、BackdropLayout、BackdropStudioMath
 * [POS]: 截图美化 2.0 的跨平台共享核心模型与纯计算（与 macOS / Linux 对齐），负责画布比例展开、Inset 同心内圆角、壁纸填充矩形、自动对比度与环境染色阴影计算。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Annotate;

public enum BackdropSourceKind { Gradient, Pattern, Wallpaper, Solid }

public enum BackdropPatternKind { Dots, Grid, Diagonal, Crosshatch, Ripples, Topo, Paper, Fluted }

public enum BackdropLightingKind { None, WindowFrame, Foliage, Blinds, StudioBeam, Prism }

public enum WallpaperFitMode { Fill, Fit, Tile }

public enum BackdropAspectRatio { Auto, Square1x1, Classic4x3, Portrait3x4, Wide16x9, Story9x16, Social191x1, WeChat235x1 }

public sealed record BackdropPatternPreset(
    BackdropPatternKind Kind,
    uint BackgroundRgb,
    uint InkRgb,
    double InkAlpha,
    double CellSize,
    double LineWidth);

public readonly record struct BackdropRect(double X, double Y, double Width, double Height);

public readonly record struct BackdropLayout(
    double CanvasWidth,
    double CanvasHeight,
    BackdropRect CardRect,
    BackdropRect ImageRect,
    double OuterCornerRadius,
    double InnerCornerRadius,
    double HeaderHeight,
    double Inset);

public static class BackdropStudioMath
{
    public const double WindowChromeHeight = 32.0;

    public static readonly IReadOnlyList<BackdropPatternPreset> PatternPresets =
    [
        new(BackdropPatternKind.Dots, 0xF8FAFC, 0x64748B, 0.24, 24, 2.2),
        new(BackdropPatternKind.Grid, 0x0F172A, 0x94A3B8, 0.20, 32, 1.0),
        new(BackdropPatternKind.Diagonal, 0xFFFBEB, 0xD97706, 0.16, 22, 1.5),
        new(BackdropPatternKind.Crosshatch, 0x18181B, 0xE4E4E7, 0.12, 24, 1.0),
        new(BackdropPatternKind.Ripples, 0xEFF6FF, 0x3B82F6, 0.18, 44, 1.4),
        new(BackdropPatternKind.Topo, 0xF0FDF4, 0x15803D, 0.16, 48, 1.2),
        new(BackdropPatternKind.Paper, 0xFAF7F2, 0x78716C, 0.13, 28, 1.0),
        new(BackdropPatternKind.Fluted, 0x1E1B4B, 0xC7D2FE, 0.16, 18, 1.2),
    ];

    public static BackdropPatternPreset PresetFor(BackdropPatternKind kind) =>
        PatternPresets.First(p => p.Kind == kind);

    public static double? TargetRatio(BackdropAspectRatio ratio) => ratio switch
    {
        BackdropAspectRatio.Square1x1 => 1.0,
        BackdropAspectRatio.Classic4x3 => 4.0 / 3.0,
        BackdropAspectRatio.Portrait3x4 => 3.0 / 4.0,
        BackdropAspectRatio.Wide16x9 => 16.0 / 9.0,
        BackdropAspectRatio.Story9x16 => 9.0 / 16.0,
        BackdropAspectRatio.Social191x1 => 1.91,
        BackdropAspectRatio.WeChat235x1 => 2.35,
        _ => null,
    };

    /// <summary>
    /// 计算同心内圆角：当 Inset &gt; 0 且非纯色外框截图时，收窄内图圆角以消除窗口原生黑角三角。
    /// 与 macOS AnnotateContentBalancer.innerCornerRadius 保持同一公式。
    /// </summary>
    public static double InnerCornerRadius(double outerCornerRadius, double inset, bool hasSolidEdges, double imageWidth, double imageHeight)
    {
        var maxRadius = Math.Max(0, Math.Min(imageWidth, imageHeight) * 0.5);
        var clampedOuter = Math.Clamp(outerCornerRadius, 0, maxRadius);
        if (inset <= 0.001) return clampedOuter;
        if (hasSolidEdges) return 0;
        var concentric = Math.Max(clampedOuter - inset * 0.35, Math.Min(clampedOuter, 10.0));
        return Math.Clamp(concentric, 0, maxRadius);
    }

    /// <summary>统一计算画布、卡片与截图区域的精确布局，供渲染、导出与坐标换算三方共用。</summary>
    public static BackdropLayout ComputeLayout(
        int imageWidth,
        int imageHeight,
        bool enabled,
        int padding,
        double cornerRadius,
        int inset,
        bool hasWindowChrome,
        BackdropAspectRatio aspectRatio,
        bool hasSolidEdges = false)
    {
        var w = Math.Max(1, imageWidth);
        var h = Math.Max(1, imageHeight);
        if (!enabled)
        {
            var full = new BackdropRect(0, 0, w, h);
            return new BackdropLayout(w, h, full, full, 0, 0, 0, 0);
        }

        var pad = Math.Clamp(padding, 0, 320);
        var clampedInset = Math.Clamp(inset, 0, 96);
        var headerH = hasWindowChrome ? WindowChromeHeight : 0.0;
        var cardW = w + clampedInset * 2.0;
        var cardH = h + clampedInset * 2.0 + headerH;

        var canvasW = cardW + pad * 2.0;
        var canvasH = cardH + pad * 2.0;

        if (TargetRatio(aspectRatio) is { } target)
        {
            var current = canvasW / canvasH;
            if (current < target)
                canvasW = Math.Ceiling(canvasH * target);
            else if (current > target)
                canvasH = Math.Ceiling(canvasW / target);
        }

        var cardX = Math.Round((canvasW - cardW) * 0.5);
        var cardY = Math.Round((canvasH - cardH) * 0.5);
        var imageX = cardX + clampedInset;
        var imageY = cardY + headerH + clampedInset;
        var outerR = Math.Clamp(cornerRadius, 0, Math.Min(cardW, cardH) * 0.5);
        var innerR = InnerCornerRadius(outerR, clampedInset, hasSolidEdges, w, h);

        return new BackdropLayout(
            canvasW,
            canvasH,
            new BackdropRect(cardX, cardY, cardW, cardH),
            new BackdropRect(imageX, imageY, w, h),
            outerR,
            innerR,
            headerH,
            clampedInset);
    }

    public static BackdropRect ComputeWallpaperRect(double canvasW, double canvasH, double imageW, double imageH, WallpaperFitMode mode)
    {
        if (imageW <= 0 || imageH <= 0 || canvasW <= 0 || canvasH <= 0)
            return new BackdropRect(0, 0, Math.Max(0, canvasW), Math.Max(0, canvasH));
        var scale = mode == WallpaperFitMode.Fit
            ? Math.Min(canvasW / imageW, canvasH / imageH)
            : Math.Max(canvasW / imageW, canvasH / imageH);
        var drawW = imageW * scale;
        var drawH = imageH * scale;
        return new BackdropRect((canvasW - drawW) * 0.5, (canvasH - drawH) * 0.5, drawW, drawH);
    }

    public static bool TryParseHexColor(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3)
            s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        if (s.Length != 6) return false;
        return byte.TryParse(s[..2], System.Globalization.NumberStyles.HexNumber, null, out r)
               && byte.TryParse(s[2..4], System.Globalization.NumberStyles.HexNumber, null, out g)
               && byte.TryParse(s[4..6], System.Globalization.NumberStyles.HexNumber, null, out b);
    }

    public static (byte R, byte G, byte B) UnpackRgb(uint rgb) =>
        ((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    public static bool IsLightRgb(byte r, byte g, byte b) =>
        0.299 * r + 0.587 * g + 0.114 * b > 152.0;

    /// <summary>基于背景主色计算柔和的环境染色阴影（压暗且保留低饱和色相）。</summary>
    public static (byte R, byte G, byte B) AmbientShadowRgb(byte r, byte g, byte b) =>
        ((byte)Math.Clamp((int)Math.Round(r * 0.24), 4, 48),
         (byte)Math.Clamp((int)Math.Round(g * 0.24), 4, 48),
         (byte)Math.Clamp((int)Math.Round(b * 0.28), 8, 56));

    /// <summary>检测 BGRA32 位图四条外缘是否接近单一纯色，用于判断 Inset 是否应保持直角或启用同心内圆角。</summary>
    public static bool HasSolidOuterEdges(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width < 4 || height < 4 || bgra.Length < width * height * 4) return false;
        var stride = width * 4;
        var refIdx = (width / 2) * 4;
        byte refB = bgra[refIdx], refG = bgra[refIdx + 1], refR = bgra[refIdx + 2], refA = bgra[refIdx + 3];
        if (refA < 240) return false;

        static bool Matches(ReadOnlySpan<byte> buf, int stride, byte refB, byte refG, byte refR, int x, int y)
        {
            var i = y * stride + x * 4;
            return buf[i + 3] >= 240
                   && Math.Abs(buf[i] - refB) <= 14
                   && Math.Abs(buf[i + 1] - refG) <= 14
                   && Math.Abs(buf[i + 2] - refR) <= 14;
        }

        var stepX = Math.Max(1, width / 16);
        var stepY = Math.Max(1, height / 16);
        var total = 0;
        var matched = 0;
        for (var x = 0; x < width; x += stepX)
        {
            total += 2;
            if (Matches(bgra, stride, refB, refG, refR, x, 0)) matched++;
            if (Matches(bgra, stride, refB, refG, refR, x, height - 1)) matched++;
        }
        for (var y = 0; y < height; y += stepY)
        {
            total += 2;
            if (Matches(bgra, stride, refB, refG, refR, 0, y)) matched++;
            if (Matches(bgra, stride, refB, refG, refR, width - 1, y)) matched++;
        }
        return total > 0 && matched >= total * 0.92;
    }

    public static (byte R, byte G, byte B) SampleEdgeColor(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return (255, 255, 255);
        var stride = width * 4;
        long r = 0, g = 0, b = 0, n = 0;
        var stepX = Math.Max(1, width / 12);
        for (var x = 0; x < width; x += stepX)
        {
            var top = x * 4;
            var bot = (height - 1) * stride + x * 4;
            if (bgra[top + 3] >= 200) { b += bgra[top]; g += bgra[top + 1]; r += bgra[top + 2]; n++; }
            if (bgra[bot + 3] >= 200) { b += bgra[bot]; g += bgra[bot + 1]; r += bgra[bot + 2]; n++; }
        }
        return n == 0 ? ((byte)255, (byte)255, (byte)255) : ((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    /// <summary>规范化记忆的背景纯色 HEX，不合法时回落到深灰蓝而非刺眼纯白。</summary>
    public static string NormalizeRememberedBackdropHex(string? hex, string fallback = "#1E293B")
    {
        if (TryParseHexColor(hex, out var r, out var g, out var b))
            return $"#{r:X2}{g:X2}{b:X2}";
        return TryParseHexColor(fallback, out var fr, out var fg, out var fb)
            ? $"#{fr:X2}{fg:X2}{fb:X2}"
            : "#1E293B";
    }

    /// <summary>按截图宽高与工作区 88% 上限计算紧凑自适应标注窗口初始尺寸。</summary>
    public static (double Width, double Height) PreferredEditorWindowSize(
        int imageWidth,
        int imageHeight,
        double workAreaWidth,
        double workAreaHeight,
        double chromeWidth = 96,
        double chromeHeight = 148,
        double minWidth = 720,
        double minHeight = 480)
    {
        var usableW = Math.Max(minWidth, workAreaWidth * 0.88);
        var usableH = Math.Max(minHeight, workAreaHeight * 0.88);
        var targetW = Math.Max(minWidth, Math.Max(1, imageWidth) + chromeWidth);
        var targetH = Math.Max(minHeight, Math.Max(1, imageHeight) + chromeHeight);
        return (Math.Min(usableW, targetW), Math.Min(usableH, targetH));
    }
}
