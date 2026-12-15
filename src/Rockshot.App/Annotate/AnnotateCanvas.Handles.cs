/**
 * [INPUT]: 依赖 Annotate/AnnotateDocument、Rockshot.Core.Annotate.TextAnnotationRules、Rockshot.Core.Capture.SelectionOverlayMath
 * [OUTPUT]: AnnotateCanvas 分部：通用选区手柄绘制、四角与全边框 8 向命中检测、悬停光标与拖拽缩放（框 8 手柄、线/弯箭端点与控制点、序号指针手柄、文字 4 角等比缩放与右边换宽手柄）
 * [POS]: AnnotateCanvas 的手柄分部类，将通用选中态视觉与拖拽几何从主交互文件中解耦，保持每个文件清晰精简。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Rockshot.Core.Annotate;
using Rockshot.Core.Capture;

namespace Rockshot.App.Annotate;

internal sealed partial class AnnotateCanvas
{
    private enum SelectionHandle
    {
        None,
        TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left,
        LineStart, LineEnd, LineControl,
        CounterArrowTip,
    }

    private const double MinBoxSize = 8;

    private SelectionHandle activeHandle = SelectionHandle.None;
    private Rect resizeStartBounds;
    private double resizeStartFontSize;
    private double? resizeStartMaxWidth;
    private double? resizeStartMinHeight;
    private Point lineDragStartA;
    private Point lineDragStartB;
    private Point? lineDragStartCtrl;

    private bool HasActiveHandle => activeHandle != SelectionHandle.None;
    private void ResetActiveHandle() => activeHandle = SelectionHandle.None;

    // ============================================================
    // MARK: - Selection Chrome
    // ============================================================

    private void DrawSelectionChrome(DrawingContext dc, Annotation s)
    {
        switch (s)
        {
            case TextAnnotation text:
                DrawTextSelectionChrome(dc, text);
                break;
            case BoxAnnotation box:
                DrawBoxSelectionChrome(dc, box);
                break;
            case LineAnnotation line:
                DrawLineSelectionChrome(dc, line);
                break;
            case CounterAnnotation counter:
                DrawCounterSelectionChrome(dc, counter);
                break;
            default:
                DrawGenericSelectionChrome(dc, s);
                break;
        }
    }

    private void DrawGenericSelectionChrome(DrawingContext dc, Annotation s)
    {
        var b = s.Bounds;
        var r = new Rect(ToCanvas(b.TopLeft), b.Size);
        r.Inflate(4, 4);
        var pen = MakeChromePen(Color.FromRgb(0x3B, 0x82, 0xF6), 1, dashed: true);
        dc.DrawRectangle(null, pen, r);
    }

    private void DrawBoxSelectionChrome(DrawingContext dc, BoxAnnotation box)
    {
        var r = new Rect(ToCanvas(box.Rect.TopLeft), box.Rect.Size);
        var accent = FreezeChromeBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        var borderPen = new Pen(accent, 1.25) { DashStyle = DashStyles.Dash };
        borderPen.Freeze();
        dc.DrawRectangle(null, borderPen, r);

        var handlePen = new Pen(accent, 1.5);
        handlePen.Freeze();
        const double hs = 8;
        var midX = r.X + r.Width * 0.5;
        var midY = r.Y + r.Height * 0.5;
        Point[] pts =
        [
            r.TopLeft, new(midX, r.Top), r.TopRight,
            new(r.Right, midY), r.BottomRight, new(midX, r.Bottom),
            r.BottomLeft, new(r.Left, midY),
        ];
        foreach (var pt in pts)
            dc.DrawRoundedRectangle(Brushes.White, handlePen, new Rect(pt.X - hs / 2, pt.Y - hs / 2, hs, hs), 2, 2);
    }

    private void DrawLineSelectionChrome(DrawingContext dc, LineAnnotation line)
    {
        var a = ToCanvas(line.A);
        var b = ToCanvas(line.B);
        var accent = FreezeChromeBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        var handlePen = new Pen(accent, 1.8);
        handlePen.Freeze();

        if (line.ResolvedControlPoint is { } cpImg)
        {
            var cp = ToCanvas(cpImg);
            var guidePen = MakeChromePen(Color.FromArgb(0xB8, 0x3B, 0x82, 0xF6), 1.2, dashed: true);
            dc.DrawLine(guidePen, a, cp);
            dc.DrawLine(guidePen, cp, b);
            var ctrlFill = FreezeChromeBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
            var whitePen = new Pen(Brushes.White, 1.8);
            whitePen.Freeze();
            dc.DrawEllipse(ctrlFill, whitePen, cp, 5.5, 5.5);
        }

        dc.DrawEllipse(Brushes.White, handlePen, a, 5.5, 5.5);
        dc.DrawEllipse(Brushes.White, handlePen, b, 5.5, 5.5);
    }

    private void DrawCounterSelectionChrome(DrawingContext dc, CounterAnnotation counter)
    {
        var c = ToCanvas(counter.Center);
        var accent = FreezeChromeBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        var dashPen = MakeChromePen(Color.FromRgb(0x3B, 0x82, 0xF6), 1.25, dashed: true);
        dc.DrawEllipse(null, dashPen, c, counter.Radius + 4, counter.Radius + 4);

        if (counter.HasPointerArrow && counter.ArrowTarget is { } tipImg)
        {
            var tip = ToCanvas(tipImg);
            var handlePen = new Pen(accent, 1.8);
            handlePen.Freeze();
            dc.DrawEllipse(Brushes.White, handlePen, tip, 5.5, 5.5);
        }
    }

    private void DrawTextSelectionChrome(DrawingContext dc, TextAnnotation text)
    {
        var b = text.Bounds;
        var r = new Rect(ToCanvas(b.TopLeft), b.Size);
        var accent = FreezeChromeBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        var fill = FreezeChromeBrush(Color.FromArgb(0x14, 0x3B, 0x82, 0xF6));
        var borderPen = new Pen(accent, 1.5);
        borderPen.Freeze();
        dc.DrawRoundedRectangle(fill, borderPen, r, 4, 4);

        var handlePen = new Pen(accent, 1.5);
        handlePen.Freeze();
        const double hs = 8;
        foreach (var pt in new[] { r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight })
            dc.DrawRoundedRectangle(Brushes.White, handlePen, new Rect(pt.X - hs / 2, pt.Y - hs / 2, hs, hs), 2, 2);

        // 四边中点胶囊手柄：左右调自动换行宽度，上下调显式最小高度
        const double pw = 6;
        const double phEdge = 6;
        var vPillH = Math.Clamp(r.Height * 0.42, 10, 22);
        var hPillW = Math.Clamp(r.Width * 0.42, 12, 24);
        var leftPill = new Rect(r.Left - pw / 2, r.Top + (r.Height - vPillH) / 2, pw, vPillH);
        var rightPill = new Rect(r.Right - pw / 2, r.Top + (r.Height - vPillH) / 2, pw, vPillH);
        var topPill = new Rect(r.Left + (r.Width - hPillW) / 2, r.Top - phEdge / 2, hPillW, phEdge);
        var bottomPill = new Rect(r.Left + (r.Width - hPillW) / 2, r.Bottom - phEdge / 2, hPillW, phEdge);
        dc.DrawRoundedRectangle(Brushes.White, handlePen, leftPill, pw / 2, pw / 2);
        dc.DrawRoundedRectangle(Brushes.White, handlePen, rightPill, pw / 2, pw / 2);
        dc.DrawRoundedRectangle(Brushes.White, handlePen, topPill, phEdge / 2, phEdge / 2);
        dc.DrawRoundedRectangle(Brushes.White, handlePen, bottomPill, phEdge / 2, phEdge / 2);
    }

    // ============================================================
    // MARK: - Handle Hit-Testing & Hover Cursor
    // ============================================================

    private bool TryBeginHandleDrag(Point p)
    {
        var handle = HitSelectedHandle(p);
        if (handle == SelectionHandle.None) return false;
        activeHandle = handle;

        switch (Selected)
        {
            case TextAnnotation text:
                resizeStartBounds = text.Bounds;
                resizeStartFontSize = text.FontSize;
                resizeStartMaxWidth = text.MaxWidth;
                resizeStartMinHeight = text.MinHeight;
                break;
            case BoxAnnotation box:
                resizeStartBounds = box.Rect;
                break;
            case LineAnnotation line:
                lineDragStartA = line.A;
                lineDragStartB = line.B;
                lineDragStartCtrl = line.ControlPoint;
                break;
        }
        return true;
    }

    private SelectionHandle HitSelectedHandle(Point p)
    {
        if (Selected is null || ReferenceEquals(Selected, editingText)) return SelectionHandle.None;

        if (Selected is TextAnnotation text && tool is AnnotateTool.Select or AnnotateTool.Text)
            return HitTextHandle(text, p);

        if (tool != AnnotateTool.Select) return SelectionHandle.None;

        return Selected switch
        {
            BoxAnnotation box => HitBoxHandle(box.Rect, p),
            LineAnnotation line => HitLineHandle(line, p),
            CounterAnnotation counter => HitCounterHandle(counter, p),
            _ => SelectionHandle.None,
        };
    }

    private static SelectionHandle HitTextHandle(TextAnnotation text, Point p)
    {
        var b = text.Bounds;
        return TextAnnotationRules.HitTestTextBox(p.X - b.X, p.Y - b.Y, b.Width, b.Height) switch
        {
            TextBoxHitZone.TopLeft => SelectionHandle.TopLeft,
            TextBoxHitZone.TopRight => SelectionHandle.TopRight,
            TextBoxHitZone.BottomLeft => SelectionHandle.BottomLeft,
            TextBoxHitZone.BottomRight => SelectionHandle.BottomRight,
            TextBoxHitZone.Top => SelectionHandle.Top,
            TextBoxHitZone.Bottom => SelectionHandle.Bottom,
            TextBoxHitZone.Left => SelectionHandle.Left,
            TextBoxHitZone.Right => SelectionHandle.Right,
            _ => SelectionHandle.None,
        };
    }

    private static SelectionHandle HitBoxHandle(Rect r, Point p) =>
        SelectionOverlayMath.HitTestResizeZone(
            r.X, r.Y, r.Width, r.Height, p.X, p.Y,
            cornerRadius: HandleHitRadius,
            edgeBand: 6.0) switch
        {
            SelectionResizeZone.TopLeft => SelectionHandle.TopLeft,
            SelectionResizeZone.TopRight => SelectionHandle.TopRight,
            SelectionResizeZone.BottomLeft => SelectionHandle.BottomLeft,
            SelectionResizeZone.BottomRight => SelectionHandle.BottomRight,
            SelectionResizeZone.Top => SelectionHandle.Top,
            SelectionResizeZone.Bottom => SelectionHandle.Bottom,
            SelectionResizeZone.Left => SelectionHandle.Left,
            SelectionResizeZone.Right => SelectionHandle.Right,
            _ => SelectionHandle.None,
        };

    private static SelectionHandle HitLineHandle(LineAnnotation line, Point p)
    {
        if (line.ResolvedControlPoint is { } cp && (p - cp).Length <= HandleHitRadius + 2)
            return SelectionHandle.LineControl;
        if ((p - line.A).Length <= HandleHitRadius + 2) return SelectionHandle.LineStart;
        if ((p - line.B).Length <= HandleHitRadius + 2) return SelectionHandle.LineEnd;
        return SelectionHandle.None;
    }

    private static SelectionHandle HitCounterHandle(CounterAnnotation counter, Point p)
    {
        if (counter.HasPointerArrow && counter.ArrowTarget is { } tip && (p - tip).Length <= HandleHitRadius + 2)
            return SelectionHandle.CounterArrowTip;
        return SelectionHandle.None;
    }

    private void UpdateHoverCursor(Point p)
    {
        if (!ShowFullImage && Selected is { } s && !ReferenceEquals(s, editingText))
        {
            var handle = HitSelectedHandle(p);
            if (handle != SelectionHandle.None)
            {
                Cursor = handle switch
                {
                    SelectionHandle.TopLeft or SelectionHandle.BottomRight => Cursors.SizeNWSE,
                    SelectionHandle.TopRight or SelectionHandle.BottomLeft => Cursors.SizeNESW,
                    SelectionHandle.Top or SelectionHandle.Bottom => Cursors.SizeNS,
                    SelectionHandle.Left or SelectionHandle.Right => Cursors.SizeWE,
                    SelectionHandle.LineStart or SelectionHandle.LineEnd or SelectionHandle.LineControl or SelectionHandle.CounterArrowTip => Cursors.Hand,
                    _ => DefaultCursor(tool),
                };
                return;
            }
            if (tool == AnnotateTool.Select && s.Hit(p))
            {
                Cursor = Cursors.SizeAll;
                return;
            }
        }
        Cursor = DefaultCursor(tool);
    }

    // ============================================================
    // MARK: - Handle Drag Execution
    // ============================================================

    private void ApplyHandleDrag(Point p)
    {
        switch (Selected)
        {
            case TextAnnotation text:
                ApplyTextResizeDrag(text, p);
                CurrentFontSize = text.FontSize;
                SelectionChanged?.Invoke();
                break;
            case BoxAnnotation box:
                ApplyBoxResizeDrag(box, p);
                break;
            case LineAnnotation line:
                ApplyLineHandleDrag(line, p);
                break;
            case CounterAnnotation counter when activeHandle == SelectionHandle.CounterArrowTip:
                counter.ArrowTarget = (p - counter.Center).Length <= counter.Radius + 4 ? null : p;
                break;
        }
    }

    private void ApplyBoxResizeDrag(BoxAnnotation box, Point p)
    {
        var left = resizeStartBounds.Left;
        var top = resizeStartBounds.Top;
        var right = resizeStartBounds.Right;
        var bottom = resizeStartBounds.Bottom;

        switch (activeHandle)
        {
            case SelectionHandle.TopLeft:
                left = Math.Min(p.X, right - MinBoxSize);
                top = Math.Min(p.Y, bottom - MinBoxSize);
                break;
            case SelectionHandle.Top:
                top = Math.Min(p.Y, bottom - MinBoxSize);
                break;
            case SelectionHandle.TopRight:
                right = Math.Max(p.X, left + MinBoxSize);
                top = Math.Min(p.Y, bottom - MinBoxSize);
                break;
            case SelectionHandle.Right:
                right = Math.Max(p.X, left + MinBoxSize);
                break;
            case SelectionHandle.BottomRight:
                right = Math.Max(p.X, left + MinBoxSize);
                bottom = Math.Max(p.Y, top + MinBoxSize);
                break;
            case SelectionHandle.Bottom:
                bottom = Math.Max(p.Y, top + MinBoxSize);
                break;
            case SelectionHandle.BottomLeft:
                left = Math.Min(p.X, right - MinBoxSize);
                bottom = Math.Max(p.Y, top + MinBoxSize);
                break;
            case SelectionHandle.Left:
                left = Math.Min(p.X, right - MinBoxSize);
                break;
        }

        box.Rect = new Rect(left, top, Math.Max(MinBoxSize, right - left), Math.Max(MinBoxSize, bottom - top));
    }

    private void ApplyLineHandleDrag(LineAnnotation line, Point p)
    {
        if (activeHandle == SelectionHandle.LineControl)
        {
            line.ControlPoint = p;
            return;
        }

        var nextA = activeHandle == SelectionHandle.LineStart ? p : lineDragStartA;
        var nextB = activeHandle == SelectionHandle.LineEnd ? p : lineDragStartB;
        line.A = nextA;
        line.B = nextB;

        if (lineDragStartCtrl is { } oldCtrl)
        {
            line.ControlPoint = RemapControlPoint(lineDragStartA, lineDragStartB, oldCtrl, nextA, nextB);
        }
    }

    private static Point? RemapControlPoint(Point oldA, Point oldB, Point oldCtrl, Point newA, Point newB)
    {
        var oldChord = oldB - oldA;
        var newChord = newB - newA;
        var oldLen = oldChord.Length;
        var newLen = newChord.Length;
        if (oldLen < 1 || newLen < 1) return null;

        var u0 = oldChord / oldLen;
        var n0 = new Vector(-u0.Y, u0.X);
        var rel = oldCtrl - oldA;
        var s = Vector.Multiply(rel, u0) / oldLen;
        var h = Vector.Multiply(rel, n0) / oldLen;

        var u1 = newChord / newLen;
        var n1 = new Vector(-u1.Y, u1.X);
        return newA + u1 * (s * newLen) + n1 * (h * newLen);
    }

    private void ApplyTextResizeDrag(TextAnnotation text, Point p)
    {
        if (activeHandle == SelectionHandle.Right)
        {
            var (padX, _) = TextAnnotationRules.LabelPadding(text.FontSize, text.HasBackground);
            var newOuterW = Math.Max(TextAnnotationRules.MinBoxWidth, p.X - resizeStartBounds.Left);
            text.MaxWidth = Math.Max(TextAnnotationRules.MinBoxWidth, newOuterW - padX * 2);
            return;
        }

        if (activeHandle == SelectionHandle.Left)
        {
            var (padX, _) = TextAnnotationRules.LabelPadding(text.FontSize, text.HasBackground);
            var rightEdge = resizeStartBounds.Right;
            var newOuterW = Math.Max(TextAnnotationRules.MinBoxWidth, rightEdge - p.X);
            text.MaxWidth = Math.Max(TextAnnotationRules.MinBoxWidth, newOuterW - padX * 2);
            var next = text.Bounds;
            text.Origin = new Point(rightEdge - next.Width, resizeStartBounds.Top);
            return;
        }

        if (activeHandle == SelectionHandle.Bottom)
        {
            var naturalH = text.NaturalOuterHeight;
            var proposedH = p.Y - resizeStartBounds.Top;
            text.MinHeight = TextAnnotationRules.ResolveExplicitMinHeight(proposedH, naturalH);
            text.Origin = new Point(resizeStartBounds.Left, resizeStartBounds.Top);
            return;
        }

        if (activeHandle == SelectionHandle.Top)
        {
            var naturalH = text.NaturalOuterHeight;
            var bottomEdge = resizeStartBounds.Bottom;
            var proposedH = bottomEdge - p.Y;
            text.MinHeight = TextAnnotationRules.ResolveExplicitMinHeight(proposedH, naturalH);
            var next = text.Bounds;
            text.Origin = new Point(resizeStartBounds.Left, bottomEdge - next.Height);
            return;
        }

        var pin = activeHandle switch
        {
            SelectionHandle.TopLeft => resizeStartBounds.BottomRight,
            SelectionHandle.TopRight => resizeStartBounds.BottomLeft,
            SelectionHandle.BottomLeft => resizeStartBounds.TopRight,
            _ => resizeStartBounds.TopLeft,
        };
        var rawWidth = activeHandle is SelectionHandle.TopLeft or SelectionHandle.BottomLeft
            ? pin.X - p.X
            : p.X - pin.X;
        var newWidth = Math.Max(TextAnnotationRules.MinBoxWidth, rawWidth);
        text.FontSize = TextAnnotationRules.ScaleFontSize(resizeStartFontSize, resizeStartBounds.Width, newWidth);

        var ratio = resizeStartBounds.Width > 1 ? newWidth / resizeStartBounds.Width : 1.0;
        if (resizeStartMaxWidth is > 0 && resizeStartBounds.Width > 1)
        {
            text.MaxWidth = Math.Max(TextAnnotationRules.MinBoxWidth, resizeStartMaxWidth.Value * ratio);
        }
        text.MinHeight = TextAnnotationRules.ScaleExplicitMinHeight(resizeStartMinHeight, ratio, text.NaturalOuterHeight);

        var nextBounds = text.Bounds;
        var nextX = activeHandle is SelectionHandle.TopLeft or SelectionHandle.BottomLeft ? pin.X - nextBounds.Width : pin.X;
        var nextY = activeHandle is SelectionHandle.TopLeft or SelectionHandle.TopRight ? pin.Y - nextBounds.Height : pin.Y;
        text.Origin = new Point(nextX, nextY);
    }

    private static SolidColorBrush FreezeChromeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen MakeChromePen(Color c, double thickness, bool dashed)
    {
        var pen = new Pen(FreezeChromeBrush(c), thickness);
        if (dashed) pen.DashStyle = DashStyles.Dash;
        pen.Freeze();
        return pen;
    }
}
