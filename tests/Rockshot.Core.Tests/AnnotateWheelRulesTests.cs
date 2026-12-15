/**
 * [INPUT]: 依赖 Rockshot.Core.Annotate.AnnotateWheelRules / AnnotateWheelStepper
 * [OUTPUT]: AnnotateWheelRules 的工具映射、高分辨率滚轮步进累积、Ctrl 缩放优先级与数值夹取单测
 * [POS]: 标注滚轮交互 Core 回归测试（macOS 可运行）。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Annotate;
using Xunit;

namespace Rockshot.Core.Tests;

public class AnnotateWheelRulesTests
{
    [Fact]
    public void CtrlWheelAlwaysRoutesToZoomEvenOverSelection()
    {
        var stepper = new AnnotateWheelStepper();
        var decision = stepper.Route(new WheelInput(
            DeltaX: 0,
            DeltaY: 120,
            IsControlDown: true,
            IsAltDown: false,
            IsShiftDown: false,
            IsScrollWheelAdjustEnabled: true,
            IsEditingText: false,
            HasSelected: true,
            SelectedToolKind: WheelToolKind.Rectangle,
            ActiveToolKind: WheelToolKind.Select,
            IsPointerOverSelectedAnnotation: true,
            CanPan: true));

        Assert.Equal(WheelActionKind.Zoom, decision.Kind);
        Assert.Equal(120, decision.ZoomDelta);
    }

    [Fact]
    public void TextEditingPassesThroughWheelEvents()
    {
        var stepper = new AnnotateWheelStepper();
        var decision = stepper.Route(new WheelInput(
            DeltaX: 0,
            DeltaY: 120,
            IsControlDown: false,
            IsAltDown: false,
            IsShiftDown: false,
            IsScrollWheelAdjustEnabled: true,
            IsEditingText: true,
            HasSelected: true,
            SelectedToolKind: WheelToolKind.Text,
            ActiveToolKind: WheelToolKind.Text,
            IsPointerOverSelectedAnnotation: true,
            CanPan: false));

        Assert.Equal(WheelActionKind.PassThrough, decision.Kind);
    }

    [Theory]
    [InlineData(WheelToolKind.Rectangle, false, WheelParameter.StrokeWidth)]
    [InlineData(WheelToolKind.FilledRectangle, false, WheelParameter.CornerRadius)]
    [InlineData(WheelToolKind.Ellipse, false, WheelParameter.StrokeWidth)]
    [InlineData(WheelToolKind.Arrow, false, WheelParameter.StrokeWidth)]
    [InlineData(WheelToolKind.Line, false, WheelParameter.StrokeWidth)]
    [InlineData(WheelToolKind.Pen, false, WheelParameter.StrokeWidth)]
    [InlineData(WheelToolKind.Highlighter, false, WheelParameter.StrokeWidth)]
    [InlineData(WheelToolKind.Blur, false, WheelParameter.BlurIntensity)]
    [InlineData(WheelToolKind.Spotlight, false, WheelParameter.SpotlightOpacity)]
    [InlineData(WheelToolKind.Counter, false, WheelParameter.CounterSize)]
    [InlineData(WheelToolKind.Text, false, WheelParameter.FontSize)]
    [InlineData(WheelToolKind.Magnifier, false, WheelParameter.MagnifierZoom)]
    [InlineData(WheelToolKind.Stamp, false, WheelParameter.UniformScale)]
    [InlineData(WheelToolKind.Watermark, false, WheelParameter.Opacity)]
    [InlineData(WheelToolKind.Rectangle, true, WheelParameter.CornerRadius)]
    [InlineData(WheelToolKind.Spotlight, true, WheelParameter.CornerRadius)]
    [InlineData(WheelToolKind.Magnifier, true, WheelParameter.StrokeWidth)]
    public void PrimaryAndSecondaryParameterMappingMatchesSpec(WheelToolKind kind, bool secondary, WheelParameter expected)
    {
        Assert.Equal(expected, AnnotateWheelRules.ResolveParameter(kind, secondary));
    }

    [Fact]
    public void PreDrawRejectsStampSelectCropMeasure()
    {
        foreach (var kind in new[] { WheelToolKind.Select, WheelToolKind.Crop, WheelToolKind.Measure, WheelToolKind.EditImageText, WheelToolKind.Stamp })
        {
            Assert.Null(AnnotateWheelRules.ResolveTarget(false, kind, kind, secondary: false));
        }
    }

    [Fact]
    public void AccumulatesFractionalHighResWheelNotchesCleanly()
    {
        var stepper = new AnnotateWheelStepper();
        var baseInput = new WheelInput(
            DeltaX: 0,
            DeltaY: 40,
            IsControlDown: false,
            IsAltDown: false,
            IsShiftDown: false,
            IsScrollWheelAdjustEnabled: true,
            IsEditingText: false,
            HasSelected: true,
            SelectedToolKind: WheelToolKind.Rectangle,
            ActiveToolKind: WheelToolKind.Select,
            IsPointerOverSelectedAnnotation: false,
            CanPan: false);

        var d1 = stepper.Route(baseInput);
        var d2 = stepper.Route(baseInput);
        var d3 = stepper.Route(baseInput);

        Assert.Equal(0, d1.Steps);
        Assert.Equal(0, d2.Steps);
        Assert.Equal(WheelActionKind.Adjust, d3.Kind);
        Assert.Equal(1, d3.Steps);
        Assert.Equal(WheelParameter.StrokeWidth, d3.Parameter);
    }

    [Fact]
    public void SteppersClampRangesAndSnapCornerRadius()
    {
        Assert.Equal(20, AnnotateWheelRules.StepStroke(19, 5));
        Assert.Equal(1, AnnotateWheelRules.StepStroke(2, -5));
        Assert.Equal(20, AnnotateWheelRules.StepBlurIntensity(19, 5));
        Assert.Equal(1, AnnotateWheelRules.StepBlurIntensity(2, -5));
        Assert.Equal(0.90, AnnotateWheelRules.StepSpotlightOpacity(0.85, 3), precision: 2);
        Assert.Equal(0.10, AnnotateWheelRules.StepSpotlightOpacity(0.15, -3), precision: 2);
        Assert.Equal(10, AnnotateWheelRules.StepCornerRadius(3, 3, 24));
        Assert.Equal(24, AnnotateWheelRules.StepCornerRadius(20, 5, 24));

        var scaled = AnnotateWheelRules.StepScaleSize(18, 18, -5);
        Assert.Equal(16, Math.Min(scaled.Width, scaled.Height), precision: 2);
    }
}
