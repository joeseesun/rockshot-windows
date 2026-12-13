/**
 * [INPUT]: 依赖 Rockshot.Core.Config.OcrAfterAction、Rockshot.Core.Ocr（OcrResultSession、OcrResultPhase、OcrDeliveryPlan、OcrStructured）
 * [OUTPUT]: OCR 交付策略（含 Alt 临时反转）、阶段状态机、防误丢失焦守卫、选区优先文本、合并断行、还原原文与链接识别的单测
 * [POS]: 覆盖 OcrResultSession 全部可观测行为，不依赖 WPF。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Config;
using Rockshot.Core.Ocr;

namespace Rockshot.Core.Tests;

public class OcrResultSessionTests
{
    [Theory]
    [InlineData(OcrAfterAction.Copy, false, false, false, true)]
    [InlineData(OcrAfterAction.Copy, true, false, false, true)]
    [InlineData(OcrAfterAction.Copy, false, true, true, false)]
    [InlineData(OcrAfterAction.Copy, true, true, true, false)]
    [InlineData(OcrAfterAction.Window, false, false, true, false)]
    [InlineData(OcrAfterAction.Window, true, false, true, true)]
    [InlineData(OcrAfterAction.Window, false, true, false, true)]
    [InlineData(OcrAfterAction.Window, true, true, false, true)]
    public void ResolveDeliveryHandlesAllPreferenceAndAltModifierCombinations(
        OcrAfterAction afterAction,
        bool windowAutoCopy,
        bool altHeld,
        bool expectedOpenWindow,
        bool expectedAutoCopy)
    {
        var plan = OcrResultSession.ResolveDelivery(afterAction, windowAutoCopy, altHeld);
        Assert.Equal(new OcrDeliveryPlan(expectedOpenWindow, expectedAutoCopy), plan);
    }

    [Fact]
    public void PhaseTransitionsAndResnipResetStateCleanly()
    {
        var session = new OcrResultSession();
        Assert.Equal(OcrResultPhase.Recognizing, session.Phase);
        Assert.True(session.ShouldDismissOnDeactivate(isPinned: false));
        Assert.False(session.ShouldDismissOnDeactivate(isPinned: true));

        var structured = new OcrStructured(OcrStructuredKind.Text, "Hello", null, null);
        session.CompleteRecognition("Hello", structured, autoCopied: true);
        Assert.Equal(OcrResultPhase.Ready, session.Phase);
        Assert.Equal("Hello", session.OriginalText);
        Assert.Equal("Hello", session.CurrentText);
        Assert.True(session.AutoCopiedOnArrival);
        Assert.True(session.HasCopiedCurrentEdit);
        Assert.Same(structured, session.StructuredResult);
        Assert.False(session.IsDirty);
        Assert.False(session.HasUnsavedEdits);

        session.BeginRecognizing();
        Assert.Equal(OcrResultPhase.Recognizing, session.Phase);
        Assert.Equal("", session.CurrentText);
        Assert.Null(session.StructuredResult);
        Assert.False(session.AutoCopiedOnArrival);

        session.FailRecognition("No text");
        Assert.Equal(OcrResultPhase.Failed, session.Phase);
        Assert.Equal("No text", session.ErrorMessage);
        Assert.True(session.ShouldDismissOnDeactivate(isPinned: false));
    }

    [Fact]
    public void UnsavedEditsGuardProtectsUnpinnedWindowUntilCopiedOrRestored()
    {
        var session = new OcrResultSession();
        session.CompleteRecognition("raw text", structured: null, autoCopied: false);
        Assert.True(session.ShouldDismissOnDeactivate(isPinned: false));

        session.UpdateText("edited text");
        Assert.True(session.IsDirty);
        Assert.True(session.HasUnsavedEdits);
        Assert.False(session.ShouldDismissOnDeactivate(isPinned: false));
        Assert.False(session.ShouldDismissOnDeactivate(isPinned: true));

        session.MarkCopied();
        Assert.True(session.IsDirty);
        Assert.False(session.HasUnsavedEdits);
        Assert.True(session.ShouldDismissOnDeactivate(isPinned: false));
        Assert.False(session.ShouldDismissOnDeactivate(isPinned: true));

        // 再次修改后重新进入未保存保护态
        session.UpdateText("edited text v2");
        Assert.True(session.HasUnsavedEdits);
        Assert.False(session.ShouldDismissOnDeactivate(isPinned: false));

        // 还原原文后解除未保存保护态
        Assert.True(session.RestoreOriginal());
        Assert.Equal("raw text", session.CurrentText);
        Assert.False(session.IsDirty);
        Assert.False(session.HasUnsavedEdits);
        Assert.True(session.ShouldDismissOnDeactivate(isPinned: false));
        Assert.False(session.RestoreOriginal());
    }

    [Fact]
    public void EffectiveTextPrefersNonWhitespaceSelectionOverFullText()
    {
        var session = new OcrResultSession();
        session.CompleteRecognition("First line\nSecond line");

        Assert.Equal("First line\nSecond line", session.EffectiveText(null));
        Assert.Equal("First line\nSecond line", session.EffectiveText(""));
        Assert.Equal("First line\nSecond line", session.EffectiveText("   \t\n "));
        Assert.Equal("Second", session.EffectiveText("Second"));
    }

    [Fact]
    public void MergeLineBreaksJoinsHardWrapsAndTracksDirtyState()
    {
        var session = new OcrResultSession();
        session.CompleteRecognition("第一行中文\n第二行中文\n\nHello\nworld");

        Assert.True(session.MergeLineBreaks());
        Assert.Equal("第一行中文第二行中文\n\nHello world", session.CurrentText);
        Assert.True(session.IsDirty);
        Assert.True(session.HasUnsavedEdits);

        // 再次合并无变化返回 false
        Assert.False(session.MergeLineBreaks());

        // 可一键还原回 OCR 原文
        Assert.True(session.RestoreOriginal());
        Assert.Equal("第一行中文\n第二行中文\n\nHello\nworld", session.CurrentText);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void DetectsAndNormalizesUrlsAcrossEdits()
    {
        var session = new OcrResultSession();
        session.CompleteRecognition("www.example.com/docs");
        Assert.Equal("https://www.example.com/docs", session.DetectedUrl);

        session.UpdateText("See https://blog.qiaomu.ai/post for details.");
        Assert.Equal("https://blog.qiaomu.ai/post", session.DetectedUrl);

        session.UpdateText("Plain text with no link");
        Assert.Null(session.DetectedUrl);

        session.RestoreOriginal();
        Assert.Equal("https://www.example.com/docs", session.DetectedUrl);
    }

    [Fact]
    public void ComparisonWindowLayoutComputesExpandedWidthAndClampsZoom()
    {
        Assert.True(ComparisonWindowLayout.EffectiveShowsImagePane(hasImage: true, preference: true));
        Assert.False(ComparisonWindowLayout.EffectiveShowsImagePane(hasImage: true, preference: false));
        Assert.False(ComparisonWindowLayout.EffectiveShowsImagePane(hasImage: false, preference: true));
        Assert.False(ComparisonWindowLayout.EffectiveShowsImagePane(hasImage: false, preference: false));

        Assert.Equal(ComparisonWindowLayout.ExpandedWidth, ComparisonWindowLayout.TargetWidth(hasImage: true, preference: true));
        Assert.Equal(ComparisonWindowLayout.CompactWidth, ComparisonWindowLayout.TargetWidth(hasImage: true, preference: false));
        Assert.Equal(ComparisonWindowLayout.CompactWidth, ComparisonWindowLayout.TargetWidth(hasImage: false, preference: true));

        Assert.Equal(ComparisonWindowLayout.MinZoom, ComparisonWindowLayout.ClampZoom(0.1));
        Assert.Equal(ComparisonWindowLayout.MaxZoom, ComparisonWindowLayout.ClampZoom(12.0));
        Assert.Equal(1.0, ComparisonWindowLayout.ClampZoom(double.NaN));
        Assert.Equal(1.25, ComparisonWindowLayout.StepZoom(1.0, zoomIn: true), 3);
        Assert.Equal(0.8, ComparisonWindowLayout.StepZoom(1.0, zoomIn: false), 3);
    }
}
