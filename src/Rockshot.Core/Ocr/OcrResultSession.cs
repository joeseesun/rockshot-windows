/**
 * [INPUT]: 依赖 Config/OcrAfterAction、Ocr/OcrStructured、Clips/ClipClassifier.IsLink、Translate/TranslationText.MergeLineBreaks
 * [OUTPUT]: OcrResultPhase、OcrDeliveryPlan、ComparisonWindowLayout、OcrResultSession（交付裁决、双栏对照窗口布局与缩放规则、阶段状态机、未保存编辑防误丢、选区优先文本、合并断行、还原原文与链接识别）
 * [POS]: OCR 可编辑结果窗口的纯领域状态机，不依赖 WPF。所有分支规则（Alt 临时反转、失焦关闭守卫、局部选区优先、断行合并）在此收口并由 Core.Tests 单测覆盖。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Translate;

namespace Rockshot.Core.Ocr;

public enum OcrResultPhase { Recognizing, Ready, Failed }

public readonly record struct OcrDeliveryPlan(bool OpenWindow, bool AutoCopy);

/// <summary>OCR 与截图翻译共用的双栏对照窗口布局与原图缩放规则（纯逻辑，跨平台可测）。</summary>
public static class ComparisonWindowLayout
{
    public const double CompactWidth = 476;
    public const double ExpandedWidth = 880;
    public const double ExpandedHeight = 520;
    public const double ImagePaneWidth = 376;
    public const double MinZoom = 0.5;
    public const double MaxZoom = 4.0;
    public const double ZoomStepFactor = 1.25;

    public static bool EffectiveShowsImagePane(bool hasImage, bool preference) => hasImage && preference;

    public static double TargetWidth(bool hasImage, bool preference) =>
        EffectiveShowsImagePane(hasImage, preference) ? ExpandedWidth : CompactWidth;

    public static double ClampZoom(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? 1.0 : Math.Clamp(value, MinZoom, MaxZoom);

    public static double StepZoom(double current, bool zoomIn)
    {
        var safe = ClampZoom(current);
        return ClampZoom(zoomIn ? safe * ZoomStepFactor : safe / ZoomStepFactor);
    }
}

public sealed class OcrResultSession
{
    public OcrResultPhase Phase { get; private set; } = OcrResultPhase.Recognizing;
    public string OriginalText { get; private set; } = string.Empty;
    public string CurrentText { get; private set; } = string.Empty;
    public string? ErrorMessage { get; private set; }
    public bool AutoCopiedOnArrival { get; private set; }
    public bool HasCopiedCurrentEdit { get; private set; }
    public OcrStructured? StructuredResult { get; private set; }
    public bool IsQrCode { get; private set; }
    public string? DetectedUrl { get; private set; }

    public bool IsDirty => !string.Equals(CurrentText, OriginalText, StringComparison.Ordinal);

    public bool HasUnsavedEdits => IsDirty && !HasCopiedCurrentEdit;

    /// <summary>
    /// 解析单次 OCR 识别后的交付方式。
    /// 按住 Alt 时单次临时反转 Copy ⇄ Window；从 Copy 临时翻转为 Window 时永不自动写入剪贴板，避免污染剪贴板。
    /// </summary>
    public static OcrDeliveryPlan ResolveDelivery(OcrAfterAction afterAction, bool windowAutoCopy, bool altModifierHeld)
    {
        if (!altModifierHeld)
        {
            return afterAction == OcrAfterAction.Window
                ? new OcrDeliveryPlan(OpenWindow: true, AutoCopy: windowAutoCopy)
                : new OcrDeliveryPlan(OpenWindow: false, AutoCopy: true);
        }

        return afterAction == OcrAfterAction.Copy
            ? new OcrDeliveryPlan(OpenWindow: true, AutoCopy: false)
            : new OcrDeliveryPlan(OpenWindow: false, AutoCopy: true);
    }

    public bool ShouldDismissOnDeactivate(bool isPinned) => !isPinned && !HasUnsavedEdits;

    public string EffectiveText(string? selectedText) =>
        !string.IsNullOrWhiteSpace(selectedText) ? selectedText : CurrentText;

    public void BeginRecognizing()
    {
        Phase = OcrResultPhase.Recognizing;
        OriginalText = string.Empty;
        CurrentText = string.Empty;
        ErrorMessage = null;
        AutoCopiedOnArrival = false;
        HasCopiedCurrentEdit = false;
        StructuredResult = null;
        IsQrCode = false;
        DetectedUrl = null;
    }

    public void CompleteRecognition(string text, OcrStructured? structured = null, bool autoCopied = false, bool isQrCode = false)
    {
        Phase = OcrResultPhase.Ready;
        OriginalText = text;
        CurrentText = text;
        ErrorMessage = null;
        StructuredResult = structured;
        IsQrCode = isQrCode;
        AutoCopiedOnArrival = autoCopied;
        HasCopiedCurrentEdit = autoCopied;
        DetectedUrl = DetectUrl(text);
    }

    public void FailRecognition(string message)
    {
        Phase = OcrResultPhase.Failed;
        OriginalText = string.Empty;
        CurrentText = string.Empty;
        ErrorMessage = message;
        StructuredResult = null;
        IsQrCode = false;
        AutoCopiedOnArrival = false;
        HasCopiedCurrentEdit = false;
        DetectedUrl = null;
    }

    public void UpdateText(string newText)
    {
        if (string.Equals(CurrentText, newText, StringComparison.Ordinal)) return;
        CurrentText = newText;
        HasCopiedCurrentEdit = false;
        DetectedUrl = DetectUrl(newText);
    }

    public void MarkCopied() => HasCopiedCurrentEdit = true;

    public bool MergeLineBreaks()
    {
        if (Phase != OcrResultPhase.Ready) return false;
        var merged = TranslationText.MergeLineBreaks(CurrentText);
        if (string.Equals(merged, CurrentText, StringComparison.Ordinal)) return false;
        UpdateText(merged);
        return true;
    }

    public bool RestoreOriginal()
    {
        if (!IsDirty) return false;
        CurrentText = OriginalText;
        HasCopiedCurrentEdit = AutoCopiedOnArrival;
        DetectedUrl = DetectUrl(OriginalText);
        return true;
    }

    public static string? DetectUrl(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        if (ClipClassifier.IsLink(trimmed))
            return NormalizeUrl(trimmed);

        foreach (var rawToken in trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = rawToken.Trim('(', ')', '[', ']', '{', '}', '<', '>', '"', '\'', ',', ';', '.', '。', '，', '；');
            if ((candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                 || candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                && ClipClassifier.IsLink(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private static string NormalizeUrl(string url) =>
        url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : url;
}
