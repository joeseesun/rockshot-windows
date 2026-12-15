/**
 * [INPUT]: 无外部依赖（纯数值与路由规则，供 WPF/App 与单测复用）
 * [OUTPUT]: WheelToolKind、WheelParameter、WheelDecision、WheelInput、AnnotateWheelRules、AnnotateWheelStepper
 * [POS]: 标注编辑器鼠标滚轮调参的纯逻辑模块（对齐 macOS AnnotateWheelController）：
 *        负责工具主/副参数映射、Ctrl 缩放优先、高分辨率滚轮累计步进、数值夹取与缩放计算。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Annotate;

public enum WheelToolKind
{
    Select,
    Rectangle,
    FilledRectangle,
    Ellipse,
    Arrow,
    Line,
    Pen,
    Highlighter,
    Text,
    Counter,
    Blur,
    Spotlight,
    Crop,
    Magnifier,
    Measure,
    Stamp,
    Watermark,
    EditImageText,
}

public enum WheelParameter
{
    StrokeWidth,
    BlurIntensity,
    SpotlightOpacity,
    CounterSize,
    FontSize,
    MagnifierZoom,
    CornerRadius,
    UniformScale,
    Opacity,
}

public enum WheelActionKind
{
    Zoom,
    Pan,
    Adjust,
    PassThrough,
}

public readonly record struct WheelDecision(
    WheelActionKind Kind,
    WheelParameter? Parameter = null,
    int Steps = 0,
    bool IsPreDraw = false,
    double ZoomDelta = 0);

public readonly record struct WheelInput(
    double DeltaX,
    double DeltaY,
    bool IsControlDown,
    bool IsAltDown,
    bool IsShiftDown,
    bool IsScrollWheelAdjustEnabled,
    bool IsEditingText,
    bool HasSelected,
    WheelToolKind SelectedToolKind,
    WheelToolKind ActiveToolKind,
    bool IsPointerOverSelectedAnnotation,
    bool CanPan,
    bool HasExistingWatermark = false);

public static class AnnotateWheelRules
{
    public const double WheelDeltaPerStep = 120.0;
    public const double MinStroke = 1.0;
    public const double MaxStroke = 20.0;
    public const int MinBlurIntensity = 1;
    public const int MaxBlurIntensity = 20;
    public const double MinSpotlightOpacity = 0.10;
    public const double MaxSpotlightOpacity = 0.90;
    public const double OpacityStep = 0.05;
    public const double CornerRadiusStep = 2.0;
    public const double MaxPreDrawCornerRadius = 40.0;
    public const double FontSizeStep = 2.0;
    public const double MagnifierZoomStep = 0.5;
    public const double UniformScaleFactorPerStep = 1.08;
    public const double MinStampSide = 16.0;
    public const double MinWatermarkOpacity = 0.05;
    public const double MaxWatermarkOpacity = 0.65;

    public static WheelParameter? ResolveParameter(WheelToolKind kind, bool secondary)
    {
        if (secondary)
        {
            return kind switch
            {
                WheelToolKind.Rectangle or WheelToolKind.Spotlight => WheelParameter.CornerRadius,
                WheelToolKind.Magnifier => WheelParameter.StrokeWidth,
                _ => null,
            };
        }

        return kind switch
        {
            WheelToolKind.Rectangle or WheelToolKind.Ellipse or WheelToolKind.Arrow or WheelToolKind.Line
                or WheelToolKind.Pen or WheelToolKind.Highlighter => WheelParameter.StrokeWidth,
            WheelToolKind.FilledRectangle => WheelParameter.CornerRadius,
            WheelToolKind.Blur => WheelParameter.BlurIntensity,
            WheelToolKind.Spotlight => WheelParameter.SpotlightOpacity,
            WheelToolKind.Counter => WheelParameter.CounterSize,
            WheelToolKind.Text => WheelParameter.FontSize,
            WheelToolKind.Magnifier => WheelParameter.MagnifierZoom,
            WheelToolKind.Stamp => WheelParameter.UniformScale,
            WheelToolKind.Watermark => WheelParameter.Opacity,
            _ => null,
        };
    }

    public static (WheelParameter Parameter, bool IsPreDraw)? ResolveTarget(
        bool hasSelected,
        WheelToolKind selectedToolKind,
        WheelToolKind activeToolKind,
        bool secondary,
        bool hasExistingWatermark = false)
    {
        if (hasSelected)
        {
            var selectedParam = ResolveParameter(selectedToolKind, secondary);
            return selectedParam is { } sp ? (sp, false) : null;
        }

        if (activeToolKind is WheelToolKind.Select or WheelToolKind.Crop or WheelToolKind.Measure
            or WheelToolKind.EditImageText or WheelToolKind.Stamp)
        {
            return null;
        }

        var preParam = ResolveParameter(activeToolKind, secondary);
        if (preParam is not { } pp) return null;
        var isPreDraw = !(activeToolKind == WheelToolKind.Watermark && hasExistingWatermark);
        return (pp, isPreDraw);
    }

    public static double StepStroke(double current, int steps) =>
        Math.Clamp(Math.Round(current) + steps, MinStroke, MaxStroke);

    public static int StepBlurIntensity(int current, int steps) =>
        Math.Clamp(current + steps, MinBlurIntensity, MaxBlurIntensity);

    public static double StepSpotlightOpacity(double current, int steps) =>
        Math.Clamp(Math.Round((current + steps * OpacityStep) * 100) / 100.0, MinSpotlightOpacity, MaxSpotlightOpacity);

    public static double StepWatermarkOpacity(double current, int steps) =>
        Math.Clamp(Math.Round((current + steps * OpacityStep) * 100) / 100.0, MinWatermarkOpacity, MaxWatermarkOpacity);

    public static double StepCornerRadius(double current, int steps, double maxRadius)
    {
        var cap = Math.Max(0, maxRadius);
        var snapped = Math.Round(current / CornerRadiusStep) * CornerRadiusStep;
        return Math.Clamp(snapped + steps * CornerRadiusStep, 0, cap);
    }

    public static double StepFontSize(double current, int steps) =>
        TextAnnotationRules.ClampFontSize(Math.Round(current) + steps * FontSizeStep);

    public static double StepMagnifierZoom(double current, int steps)
    {
        var snapped = Math.Round(current / MagnifierZoomStep) * MagnifierZoomStep;
        return MagnifierMath.ClampZoom(snapped + steps * MagnifierZoomStep);
    }

    public static (double Width, double Height) StepScaleSize(
        double width,
        double height,
        int steps,
        double minSide = MinStampSide,
        double maxSide = 4096)
    {
        if (steps == 0 || width <= 0 || height <= 0) return (width, height);
        var rawFactor = Math.Pow(UniformScaleFactorPerStep, steps);
        var currentMin = Math.Min(width, height);
        var currentMax = Math.Max(width, height);
        var factor = Math.Clamp(rawFactor, minSide / currentMin, maxSide / currentMax);
        return (width * factor, height * factor);
    }
}

public sealed class AnnotateWheelStepper
{
    private double accumulator;

    public void Reset() => accumulator = 0;

    public WheelDecision Route(WheelInput input)
    {
        if (input.IsControlDown)
        {
            return Math.Abs(input.DeltaY) > 1e-6
                ? new WheelDecision(WheelActionKind.Zoom, ZoomDelta: input.DeltaY)
                : new WheelDecision(WheelActionKind.PassThrough);
        }

        if (input.IsEditingText)
            return new WheelDecision(WheelActionKind.PassThrough);

        var secondary = input.IsAltDown
            || input.IsShiftDown
            || (Math.Abs(input.DeltaX) > Math.Abs(input.DeltaY) && Math.Abs(input.DeltaX) > 1e-6);

        if (!input.IsScrollWheelAdjustEnabled)
        {
            if (input.HasSelected && input.SelectedToolKind == WheelToolKind.Magnifier
                && input.IsPointerOverSelectedAnnotation && !secondary)
            {
                return Step(input, WheelParameter.MagnifierZoom, isPreDraw: false);
            }
            return input.CanPan ? new WheelDecision(WheelActionKind.Pan) : new WheelDecision(WheelActionKind.PassThrough);
        }

        var target = AnnotateWheelRules.ResolveTarget(
            input.HasSelected,
            input.SelectedToolKind,
            input.ActiveToolKind,
            secondary,
            input.HasExistingWatermark);

        if (target is null)
            return input.CanPan ? new WheelDecision(WheelActionKind.Pan) : new WheelDecision(WheelActionKind.PassThrough);

        return Step(input, target.Value.Parameter, target.Value.IsPreDraw);
    }

    private WheelDecision Step(WheelInput input, WheelParameter parameter, bool isPreDraw)
    {
        var raw = Math.Abs(input.DeltaY) >= Math.Abs(input.DeltaX) ? input.DeltaY : input.DeltaX;
        if (Math.Abs(raw) < 1e-6) return new WheelDecision(WheelActionKind.PassThrough);

        accumulator += raw;
        var steps = 0;
        while (Math.Abs(accumulator) >= AnnotateWheelRules.WheelDeltaPerStep)
        {
            if (accumulator > 0)
            {
                steps++;
                accumulator -= AnnotateWheelRules.WheelDeltaPerStep;
            }
            else
            {
                steps--;
                accumulator += AnnotateWheelRules.WheelDeltaPerStep;
            }
        }

        return steps == 0
            ? new WheelDecision(WheelActionKind.Adjust, parameter, Steps: 0, IsPreDraw: isPreDraw)
            : new WheelDecision(WheelActionKind.Adjust, parameter, Steps: steps, IsPreDraw: isPreDraw);
    }
}
