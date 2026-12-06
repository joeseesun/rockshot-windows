/**
 * [INPUT]: 依赖 Clips/ClipboardSnapshot、Clips/ClipClassifier、Config/RockshotConfig
 * [OUTPUT]: ClipboardCapturePolicy（ShouldReadSourceApp、Apply 伴生位图剥离与准入裁决）
 * [POS]: 剪贴板入库前的纯逻辑守卫层，规则与 macOS ClipboardCapturePolicy.swift 一一对齐，不依赖 WPF。
 *        ClipboardReader 在打开剪贴板前调用 ShouldReadSourceApp；ClipboardMonitor 在入库前调用 Apply。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;

namespace Rockshot.Core.Clips;

public static class ClipboardCapturePolicy
{
    public const int MinImageDimension = 32;
    public const string PngFormat = "PNG";

    /// <summary>常见高频产生大图或临时截图的 Windows 进程，供设置页一键加入「仅不收录图片」。</summary>
    public static readonly string[] SuggestedImageNoisyApps =
    [
        "weixin.exe", "wechat.exe", "figma.exe", "photoshop.exe", "excel.exe", "wps.exe", "powerpnt.exe", "mstsc.exe"
    ];

    /// <summary>读取剪贴板数据前的来源进程快速判定。密码管理器黑名单在白名单模式下同样保持排除。</summary>
    public static bool ShouldReadSourceApp(string? appId, RockshotConfig.ClipboardSection cfg, bool isOwnWrite = false)
    {
        if (isOwnWrite) return true;
        var normalized = appId?.Trim().ToLowerInvariant();
        if (cfg.AppFilterMode == ClipboardAppFilterMode.Exclude)
            return string.IsNullOrEmpty(normalized) || !ContainsIgnoreCase(cfg.ExcludedApps, normalized);

        if (string.IsNullOrEmpty(normalized)) return false;
        return ContainsIgnoreCase(cfg.AllowedApps, normalized) && !ContainsIgnoreCase(cfg.ExcludedApps, normalized);
    }

    /// <summary>对快照执行伴生位图剥离与准入裁决。返回 null 表示不入库。</summary>
    public static ClipboardSnapshot? Apply(
        ClipboardSnapshot snapshot,
        RockshotConfig.ClipboardSection cfg,
        bool isOwnWrite = false,
        bool isLiveCollecting = false)
    {
        if (isOwnWrite) return snapshot;
        if (cfg.CaptureMode == ClipboardCaptureMode.CollectOnly && !isLiveCollecting) return null;

        var current = snapshot;
        var hasText = !string.IsNullOrWhiteSpace(current.PlainText);
        var isAppImageExcluded = !string.IsNullOrEmpty(current.SourceAppId)
            && ContainsIgnoreCase(cfg.ImageExcludedApps, current.SourceAppId);

        // Excel/WPS/PPT 复制单元格或文字时常附带单元格截图位图；剥离位图仅留文本与 HTML/RTF。
        if (hasText && current.FilePaths.Count == 0 && current.HasImageData && (cfg.StripCompanionImages || isAppImageExcluded))
        {
            current = StripImageRepresentations(current);
            if (current.IsEmpty) return null;
        }

        var kind = ClipClassifier.Classify(current);
        var isImage = kind == ClipKind.Image;
        var isFile = kind == ClipKind.File;
        var isTextLike = !isImage && !isFile;

        var allowText = cfg.CaptureText;
        var allowImages = cfg.CaptureMode != ClipboardCaptureMode.Light && cfg.CaptureImages;
        var allowFiles = cfg.CaptureMode != ClipboardCaptureMode.Light && cfg.CaptureFiles;

        if (isTextLike && !allowText) return null;
        if (isImage && !allowImages) return null;
        if (isFile && !allowFiles) return null;

        if (isImage && isAppImageExcluded) return null;

        if (isImage && cfg.IgnoreSmallImages
            && current.ImageWidth is { } w && current.ImageHeight is { } h
            && (w < MinImageDimension || h < MinImageDimension))
            return null;

        if (cfg.MaxItemMb > 0)
        {
            var maxBytes = (long)cfg.MaxItemMb * 1024L * 1024L;
            if (current.ByteSize > maxBytes) return null;
        }

        return current;
    }

    private static ClipboardSnapshot StripImageRepresentations(ClipboardSnapshot s) => new()
    {
        PlainText = s.PlainText,
        HasRichText = s.HasRichText,
        ImagePng = null,
        ImageWidth = null,
        ImageHeight = null,
        FilePaths = s.FilePaths,
        SourceAppId = s.SourceAppId,
        SourceAppName = s.SourceAppName,
        Representations = s.Representations
            .Where(r => !string.Equals(r.Format, PngFormat, StringComparison.OrdinalIgnoreCase))
            .ToList(),
    };

    private static bool ContainsIgnoreCase(IEnumerable<string> list, string target) =>
        list.Any(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase));
}
