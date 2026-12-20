/**
 * [INPUT]: 依赖 AnnotateCanvas（Selected/Document/Current* 属性与 PushUndo）、Rockshot.Core.Annotate.AnnotateWheelRules、Infrastructure/L10n
 * [OUTPUT]: WheelHudInfo 与 AnnotateCanvas.WheelAdjust 分部（滚轮调参、450ms 合并撤销事务与净变化判空）
 * [POS]: AnnotateCanvas 滚轮参数调节执行器与撤销合并层。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Annotate;

namespace Rockshot.App.Annotate;

internal readonly record struct WheelHudInfo(string Label, string ValueText, double? DotDiameter = null);

internal sealed partial class AnnotateCanvas
{
    private AnnotateDocument.Snapshot? wheelUndoSnapshot;
    private WheelParameter? wheelUndoParam;
    private Annotation? wheelUndoTarget;
    private double wheelUndoInitialValue;
    private DispatcherTimer? wheelUndoTimer;

    public bool IsPointOverSelectedAnnotation(Point imagePoint) =>
        Selected is { } s && s.Hit(imagePoint);

    public bool HasExistingWatermark =>
        Document.Items.OfType<WatermarkAnnotation>().Any();

    public WheelToolKind SelectedWheelToolKind => ToWheelToolKind(Selected);

    public WheelToolKind ActiveWheelToolKind => tool switch
    {
        AnnotateTool.Rectangle => WheelToolKind.Rectangle,
        AnnotateTool.FilledRectangle => WheelToolKind.FilledRectangle,
        AnnotateTool.Ellipse => WheelToolKind.Ellipse,
        AnnotateTool.Arrow => WheelToolKind.Arrow,
        AnnotateTool.Line => WheelToolKind.Line,
        AnnotateTool.Pen => WheelToolKind.Pen,
        AnnotateTool.Highlighter => WheelToolKind.Highlighter,
        AnnotateTool.Text => WheelToolKind.Text,
        AnnotateTool.Counter => WheelToolKind.Counter,
        AnnotateTool.Blur => WheelToolKind.Blur,
        AnnotateTool.Spotlight => WheelToolKind.Spotlight,
        AnnotateTool.Crop => WheelToolKind.Crop,
        AnnotateTool.Magnifier => WheelToolKind.Magnifier,
        AnnotateTool.Measure => WheelToolKind.Measure,
        AnnotateTool.Stamp => WheelToolKind.Stamp,
        AnnotateTool.EditImageText => WheelToolKind.EditImageText,
        _ => WheelToolKind.Select,
    };

    private static WheelToolKind ToWheelToolKind(Annotation? item) => item switch
    {
        BoxAnnotation { Kind: BoxKind.Rectangle } => WheelToolKind.Rectangle,
        BoxAnnotation { Kind: BoxKind.Filled } => WheelToolKind.FilledRectangle,
        BoxAnnotation { Kind: BoxKind.Ellipse } => WheelToolKind.Ellipse,
        BoxAnnotation { Kind: BoxKind.Blur } => WheelToolKind.Blur,
        BoxAnnotation { Kind: BoxKind.Spotlight } => WheelToolKind.Spotlight,
        LineAnnotation { Arrow: true } => WheelToolKind.Arrow,
        LineAnnotation => WheelToolKind.Line,
        PenAnnotation { Highlighter: true } => WheelToolKind.Highlighter,
        PenAnnotation => WheelToolKind.Pen,
        TextAnnotation => WheelToolKind.Text,
        CounterAnnotation => WheelToolKind.Counter,
        MagnifierAnnotation => WheelToolKind.Magnifier,
        MeasureAnnotation => WheelToolKind.Measure,
        StampAnnotation => WheelToolKind.Stamp,
        WatermarkAnnotation => WheelToolKind.Watermark,
        _ => WheelToolKind.Select,
    };

    public void FlushWheelTransaction()
    {
        wheelUndoTimer?.Stop();
        if (wheelUndoSnapshot is not { } snapshot || wheelUndoTarget is not { } target || wheelUndoParam is not { } param)
        {
            wheelUndoSnapshot = null;
            wheelUndoTarget = null;
            wheelUndoParam = null;
            return;
        }

        wheelUndoSnapshot = null;
        wheelUndoTarget = null;
        wheelUndoParam = null;

        var currentValue = ReadParameterValue(target, param);
        if (Math.Abs(currentValue - wheelUndoInitialValue) < 1e-4) return;

        undo.Push(snapshot);
        redo.Clear();
        Changed?.Invoke();
    }

    private void BeginOrContinueWheelTransaction(Annotation target, WheelParameter parameter)
    {
        if (wheelUndoSnapshot is not null
            && (!ReferenceEquals(wheelUndoTarget, target) || wheelUndoParam != parameter))
        {
            FlushWheelTransaction();
        }

        if (wheelUndoSnapshot is null)
        {
            wheelUndoSnapshot = Document.Save();
            wheelUndoTarget = target;
            wheelUndoParam = parameter;
            wheelUndoInitialValue = ReadParameterValue(target, parameter);
        }

        wheelUndoTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        wheelUndoTimer.Tick -= OnWheelUndoTimerTick;
        wheelUndoTimer.Tick += OnWheelUndoTimerTick;
        wheelUndoTimer.Stop();
        wheelUndoTimer.Start();
    }

    private void OnWheelUndoTimerTick(object? sender, EventArgs e) => FlushWheelTransaction();

    private static double ReadParameterValue(Annotation target, WheelParameter parameter) => (target, parameter) switch
    {
        (BoxAnnotation b, WheelParameter.CornerRadius) => b.CornerRadius,
        (BoxAnnotation b, WheelParameter.BlurIntensity) => b.BlurIntensity,
        (BoxAnnotation b, WheelParameter.SpotlightOpacity) => b.SpotlightOpacity,
        (TextAnnotation t, WheelParameter.FontSize) => t.FontSize,
        (MagnifierAnnotation m, WheelParameter.MagnifierZoom) => m.Zoom,
        (StampAnnotation s, WheelParameter.UniformScale) => s.Scale,
        (WatermarkAnnotation w, WheelParameter.Opacity) => w.Opacity,
        (_, WheelParameter.StrokeWidth) or (_, WheelParameter.CounterSize) => target.Stroke,
        _ => 0,
    };

    public void ApplyWheelAdjustment(WheelParameter parameter, int steps, bool isPreDraw)
    {
        if (steps == 0) return;

        if (isPreDraw)
        {
            ApplyPreDrawWheel(parameter, steps);
            return;
        }

        var target = Selected;
        if (target is null && parameter == WheelParameter.Opacity)
            target = Document.Items.OfType<WatermarkAnnotation>().LastOrDefault();
        if (target is null) return;

        BeginOrContinueWheelTransaction(target, parameter);

        switch (parameter)
        {
            case WheelParameter.StrokeWidth:
            {
                var next = AnnotateWheelRules.StepStroke(target.Stroke, steps);
                target.Stroke = next;
                CurrentStroke = next;
                RaiseHud("annotate.wheel.stroke", $"{(int)Math.Round(next)} px", Math.Clamp(next, 3, 18));
                break;
            }
            case WheelParameter.CounterSize when target is CounterAnnotation counter:
            {
                var next = AnnotateWheelRules.StepStroke(counter.Stroke, steps);
                counter.Stroke = next;
                CurrentStroke = next;
                RaiseHud("annotate.wheel.counter", $"{(int)Math.Round(counter.Radius * 2)} px", Math.Clamp(counter.Radius * 0.45, 5, 18));
                break;
            }
            case WheelParameter.BlurIntensity when target is BoxAnnotation { Kind: BoxKind.Blur } blur:
            {
                var next = AnnotateWheelRules.StepBlurIntensity(blur.BlurIntensity, steps);
                blur.BlurIntensity = next;
                CurrentBlurIntensity = next;
                RaiseHud("annotate.wheel.blur", $"{(int)Math.Round(next * 100.0 / AnnotateWheelRules.MaxBlurIntensity)}%");
                break;
            }
            case WheelParameter.SpotlightOpacity when target is BoxAnnotation { Kind: BoxKind.Spotlight } spot:
            {
                var next = AnnotateWheelRules.StepSpotlightOpacity(spot.SpotlightOpacity, steps);
                spot.SpotlightOpacity = next;
                CurrentSpotlightOpacity = next;
                RaiseHud("annotate.wheel.spotlight", $"{(int)Math.Round(next * 100)}%");
                break;
            }
            case WheelParameter.CornerRadius when target is BoxAnnotation box:
            {
                var cap = Math.Max(0, Math.Min(box.Rect.Width, box.Rect.Height) / 2.0);
                var next = AnnotateWheelRules.StepCornerRadius(box.CornerRadius, steps, cap);
                box.CornerRadius = next;
                switch (box.Kind)
                {
                    case BoxKind.Filled: CurrentFilledCornerRadius = next; break;
                    case BoxKind.Spotlight: CurrentSpotlightCornerRadius = next; break;
                    default: CurrentRectCornerRadius = next; break;
                }
                RaiseHud("annotate.wheel.cornerRadius", $"{(int)Math.Round(next)} px");
                break;
            }
            case WheelParameter.FontSize when target is TextAnnotation text:
            {
                var next = AnnotateWheelRules.StepFontSize(text.FontSize, steps);
                text.FontSize = next;
                CurrentFontSize = next;
                RaiseHud("annotate.wheel.fontSize", $"{(int)Math.Round(next)} px");
                break;
            }
            case WheelParameter.MagnifierZoom when target is MagnifierAnnotation mag:
            {
                var next = AnnotateWheelRules.StepMagnifierZoom(mag.Zoom, steps);
                mag.Zoom = next;
                CurrentMagnifierZoom = next;
                RaiseHud("annotate.wheel.magnifier", $"{next:0.0}×");
                break;
            }
            case WheelParameter.UniformScale when target is StampAnnotation stamp:
            {
                var baseBounds = stamp.Bounds;
                var (_, nextH) = AnnotateWheelRules.StepScaleSize(baseBounds.Width, baseBounds.Height, steps);
                var denom = 32.0 + stamp.Stroke * 6.0;
                stamp.Scale = denom > 0 ? Math.Clamp(nextH / denom, 0.25, 16.0) : stamp.Scale;
                var updated = stamp.Bounds;
                RaiseHud("annotate.wheel.scale", $"{(int)Math.Round(updated.Width)}×{(int)Math.Round(updated.Height)}");
                break;
            }
            case WheelParameter.Opacity when target is WatermarkAnnotation wm:
            {
                var next = AnnotateWheelRules.StepWatermarkOpacity(wm.Opacity, steps);
                wm.Opacity = next;
                CurrentWatermarkOpacity = next;
                RaiseHud("annotate.wheel.opacity", $"{(int)Math.Round(next * 100)}%");
                break;
            }
            default:
                return;
        }

        InvalidateMeasure();
        InvalidateVisual();
        SelectionChanged?.Invoke();
        DefaultsChanged?.Invoke();
    }

    private void ApplyPreDrawWheel(WheelParameter parameter, int steps)
    {
        switch (parameter)
        {
            case WheelParameter.StrokeWidth:
            {
                var next = AnnotateWheelRules.StepStroke(CurrentStroke, steps);
                CurrentStroke = next;
                RaiseHud("annotate.wheel.stroke", $"{(int)Math.Round(next)} px", Math.Clamp(next, 3, 18));
                break;
            }
            case WheelParameter.CounterSize:
            {
                var next = AnnotateWheelRules.StepStroke(CurrentStroke, steps);
                CurrentStroke = next;
                var diameter = (int)Math.Round((10 + next * 2) * 2);
                RaiseHud("annotate.wheel.counter", $"{diameter} px", Math.Clamp(diameter * 0.22, 5, 18));
                break;
            }
            case WheelParameter.BlurIntensity:
            {
                var next = AnnotateWheelRules.StepBlurIntensity(CurrentBlurIntensity, steps);
                CurrentBlurIntensity = next;
                RaiseHud("annotate.wheel.blur", $"{(int)Math.Round(next * 100.0 / AnnotateWheelRules.MaxBlurIntensity)}%");
                break;
            }
            case WheelParameter.SpotlightOpacity:
            {
                var next = AnnotateWheelRules.StepSpotlightOpacity(CurrentSpotlightOpacity, steps);
                CurrentSpotlightOpacity = next;
                RaiseHud("annotate.wheel.spotlight", $"{(int)Math.Round(next * 100)}%");
                break;
            }
            case WheelParameter.CornerRadius:
            {
                var current = tool switch
                {
                    AnnotateTool.FilledRectangle => CurrentFilledCornerRadius,
                    AnnotateTool.Spotlight => CurrentSpotlightCornerRadius,
                    _ => CurrentRectCornerRadius,
                };
                var next = AnnotateWheelRules.StepCornerRadius(current, steps, AnnotateWheelRules.MaxPreDrawCornerRadius);
                switch (tool)
                {
                    case AnnotateTool.FilledRectangle: CurrentFilledCornerRadius = next; break;
                    case AnnotateTool.Spotlight: CurrentSpotlightCornerRadius = next; break;
                    default: CurrentRectCornerRadius = next; break;
                }
                RaiseHud("annotate.wheel.cornerRadius", $"{(int)Math.Round(next)} px");
                break;
            }
            case WheelParameter.FontSize:
            {
                var next = AnnotateWheelRules.StepFontSize(CurrentFontSize, steps);
                CurrentFontSize = next;
                RaiseHud("annotate.wheel.fontSize", $"{(int)Math.Round(next)} px");
                break;
            }
            case WheelParameter.MagnifierZoom:
            {
                var next = AnnotateWheelRules.StepMagnifierZoom(CurrentMagnifierZoom, steps);
                CurrentMagnifierZoom = next;
                RaiseHud("annotate.wheel.magnifier", $"{next:0.0}×");
                break;
            }
            case WheelParameter.Opacity:
            {
                var next = AnnotateWheelRules.StepWatermarkOpacity(CurrentWatermarkOpacity, steps);
                CurrentWatermarkOpacity = next;
                RaiseHud("annotate.wheel.opacity", $"{(int)Math.Round(next * 100)}%");
                break;
            }
            default:
                return;
        }

        SelectionChanged?.Invoke();
        DefaultsChanged?.Invoke();
    }

    private void RaiseHud(string key, string valueText, double? dotDiameter = null) =>
        WheelHudRequested?.Invoke(new WheelHudInfo(L10n.T(key), valueText, dotDiameter));
}
