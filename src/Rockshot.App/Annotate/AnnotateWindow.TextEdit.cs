/**
 * [INPUT]: 依赖 Annotate/AnnotateTextStyleBar、Annotate/AnnotateToolOptionsBar、Annotate/InPlaceTextService、Ocr/OcrService、Rockshot.Core.Annotate（TextAnnotationRules、ContrastHalo）、Infrastructure/L10n
 * [OUTPUT]: AnnotateWindow 的上下文工具条接线、文字编辑与原位改字分部（文字样式条与工具选项条事件、原位改字执行、无重影多行内联 TextBox 生命周期）
 * [POS]: AnnotateWindow 的分部类，独立承接文字样式条交互、内联编辑（Enter 换行 / Ctrl+Enter 提交 / Esc 取消）与原位改字。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Ocr;
using Rockshot.Core.Annotate;

namespace Rockshot.App.Annotate;

internal sealed partial class AnnotateWindow
{
    private AnnotateTextStyleBar BuildTextStyleBar()
    {
        var bar = new AnnotateTextStyleBar();
        bar.FontFamilyChanged += family =>
        {
            canvas.CurrentFontFamily = family;
            canvas.ApplyTextStyle();
            SyncActiveEditorAppearance();
            SyncControls();
        };
        bar.FontSizeDragStarted += () =>
        {
            sliderDragStartFontSize = editor is null && canvas.Selected is TextAnnotation t ? t.FontSize : null;
        };
        bar.FontSizePreview += size =>
        {
            canvas.CurrentFontSize = size;
            canvas.ApplyTextStyle(recordUndo: false);
            SyncActiveEditorAppearance();
        };
        bar.FontSizeCommitted += size =>
        {
            canvas.CurrentFontSize = size;
            if (sliderDragStartFontSize is { } orig && editor is null && canvas.Selected is TextAnnotation t)
            {
                sliderDragStartFontSize = null;
                if (Math.Abs(orig - size) > 0.01)
                {
                    t.FontSize = orig;
                    canvas.ApplyTextStyle(recordUndo: true);
                }
            }
            else
            {
                sliderDragStartFontSize = null;
                canvas.ApplyTextStyle(recordUndo: editor is null);
            }
            SyncActiveEditorAppearance();
            SavePersistedToolDefaults();
            SyncControls();
        };
        bar.BoldChanged += bold =>
        {
            canvas.CurrentTextBold = bold;
            canvas.ApplyTextStyle();
            SavePersistedToolDefaults();
            SyncActiveEditorAppearance();
            SyncControls();
        };
        bar.BackgroundChanged += bg =>
        {
            canvas.CurrentTextBackground = bg;
            canvas.ApplyTextStyle();
            SyncActiveEditorAppearance();
            SyncControls();
        };
        bar.RequestRefocusEditor += () =>
        {
            if (editor is not null) Dispatcher.BeginInvoke(() => editor?.Focus());
        };
        return bar;
    }

    private AnnotateToolOptionsBar BuildToolOptionsBar()
    {
        var bar = new AnnotateToolOptionsBar();
        bar.ArrowPathChanged += style =>
        {
            canvas.CurrentArrowPath = style;
            canvas.ApplyContextStyle();
            SavePersistedToolDefaults();
            SyncControls();
        };
        bar.ArrowBodyChanged += body =>
        {
            canvas.CurrentArrowBody = body;
            canvas.ApplyContextStyle();
            SavePersistedToolDefaults();
            SyncControls();
        };
        bar.ArrowOutlineChanged += outline =>
        {
            canvas.CurrentArrowOutline = outline;
            canvas.ApplyContextStyle();
            SavePersistedToolDefaults();
            SyncControls();
        };
        bar.DashStyleChanged += dash =>
        {
            canvas.CurrentDashStyle = dash;
            canvas.ApplyContextStyle();
            SavePersistedToolDefaults();
            SyncControls();
        };
        bar.BlurStyleChanged += blur =>
        {
            canvas.CurrentBlurStyle = blur;
            canvas.ApplyContextStyle();
            SavePersistedToolDefaults();
            SyncControls();
        };
        return bar;
    }

    private void SyncToolOptionsBar(bool textBarVisible)
    {
        if (textBarVisible)
        {
            toolOptionsBar.Sync(AnnotateOptionsMode.None, canvas.CurrentArrowPath, canvas.CurrentArrowBody,
                canvas.CurrentArrowOutline, canvas.CurrentDashStyle, canvas.CurrentBlurStyle);
            return;
        }

        var mode = canvas.Selected switch
        {
            LineAnnotation { Arrow: true } => AnnotateOptionsMode.Arrow,
            LineAnnotation { Arrow: false } => AnnotateOptionsMode.Dash,
            BoxAnnotation { Kind: BoxKind.Blur } => AnnotateOptionsMode.Blur,
            BoxAnnotation { Kind: BoxKind.Rectangle or BoxKind.Ellipse } => AnnotateOptionsMode.Dash,
            null => canvas.Tool switch
            {
                AnnotateTool.Arrow => AnnotateOptionsMode.Arrow,
                AnnotateTool.Blur => AnnotateOptionsMode.Blur,
                AnnotateTool.Rectangle or AnnotateTool.Ellipse or AnnotateTool.Line => AnnotateOptionsMode.Dash,
                _ => AnnotateOptionsMode.None,
            },
            _ => AnnotateOptionsMode.None,
        };

        var arrowLine = canvas.Selected as LineAnnotation;
        var blurBox = canvas.Selected as BoxAnnotation;
        toolOptionsBar.Sync(
            mode,
            arrowLine?.PathStyle ?? canvas.CurrentArrowPath,
            arrowLine?.BodyStyle ?? canvas.CurrentArrowBody,
            arrowLine?.Outline ?? canvas.CurrentArrowOutline,
            arrowLine?.DashStyle ?? blurBox?.DashStyle ?? canvas.CurrentDashStyle,
            blurBox?.BlurStyle ?? canvas.CurrentBlurStyle);
    }

    private ToggleButton BuildEditImageTextButton()
    {
        editImageTextButton = new ToggleButton
        {
            Content = L10n.T("annotate.editImageText"),
            ToolTip = L10n.T("annotate.editImageText.tip"),
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        editImageTextButton.Click += (_, _) =>
        {
            if (canvas.Tool == AnnotateTool.EditImageText) SelectTool(AnnotateTool.Select);
            else SelectTool(AnnotateTool.EditImageText);
        };
        return editImageTextButton;
    }

    private async Task RunInPlaceTextAsync(Rect region)
    {
        if (inPlaceBusy) return;
        if (!OcrService.IsAvailable)
        {
            ShowStatus(L10n.T("notify.ocrUnavailable"));
            return;
        }
        inPlaceBusy = true;
        if (editImageTextButton is not null) editImageTextButton.IsEnabled = false;
        ShowStatus(L10n.T("annotate.editImageText.working"));
        try
        {
            var ok = await InPlaceTextService.RunAsync(canvas, region);
            if (ok) statusLabel.Text = "";
            else ShowStatus(L10n.T("annotate.editImageText.none"));
        }
        catch (Exception e)
        {
            Log.Error("In-place text edit failed", e);
            ShowStatus(L10n.T("annotate.editImageText.failed"));
        }
        finally
        {
            inPlaceBusy = false;
            if (editImageTextButton is not null) editImageTextButton.IsEnabled = true;
        }
    }

    // ============================================================
    // MARK: - Inline text editor
    // ============================================================

    private void ShowTextEditor(Point at, TextAnnotation t)
    {
        CommitTextEditor();
        editorOriginalText = t.Text;
        editorIsNew = !canvas.Document.Items.Contains(t);
        canvas.EditingText = t;

        editor = new TextBox
        {
            Text = t.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)),
            BorderThickness = new Thickness(1),
            Tag = t,
        };
        SyncEditorAppearance(editor, t, at);
        overlay.Children.Add(editor);

        editor.LostKeyboardFocus += (_, e) =>
        {
            if (textStyleBar.OwnsFocus(e.NewFocus)) return;
            CommitTextEditor();
        };
        editor.PreviewKeyDown += (_, e) =>
        {
            var isEnter = e.Key is Key.Enter or Key.Return;
            var action = TextAnnotationRules.ResolveEditKey(
                isEnter,
                e.Key == Key.Escape,
                Keyboard.Modifiers.HasFlag(ModifierKeys.Control),
                Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
            switch (action)
            {
                case TextEditKeyAction.Commit:
                    CommitTextEditor();
                    canvas.Focus();
                    e.Handled = true;
                    break;
                case TextEditKeyAction.Cancel:
                    CancelTextEditor();
                    canvas.Focus();
                    e.Handled = true;
                    break;
            }
        };

        SyncControls();
        Dispatcher.BeginInvoke(() =>
        {
            if (editor is null) return;
            editor.Focus();
            if (!string.IsNullOrEmpty(editor.Text)) editor.SelectAll();
        });
    }

    private void SyncActiveEditorAppearance()
    {
        if (editor is not { Tag: TextAnnotation t } box) return;
        SyncEditorAppearance(box, t, canvas.ToCanvas(t.Origin));
    }

    private void SyncEditorAppearance(TextBox box, TextAnnotation t, Point canvasOrigin)
    {
        var size = TextAnnotationRules.ClampFontSize(t.FontSize);
        var (padX, padY) = TextAnnotationRules.LabelPadding(size, t.HasBackground);
        box.FontSize = size;
        box.FontFamily = new FontFamily(t.FontFamilyName);
        box.FontWeight = t.Bold ? FontWeights.SemiBold : FontWeights.Normal;
        box.Foreground = new SolidColorBrush(t.Color);
        box.CaretBrush = new SolidColorBrush(t.Color);
        box.Padding = new Thickness(padX, padY, padX, padY);

        var bgColor = t.HasBackground
            ? t.Background
            : ContrastHalo.IsLightColor(t.Color.R, t.Color.G, t.Color.B)
                ? Color.FromArgb(0xCC, 0x18, 0x18, 0x1B)
                : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF);
        box.Background = new SolidColorBrush(bgColor);

        var canvasW = Math.Max(200, canvas.Document.OutputSize.Width);
        box.MinWidth = t.MaxWidth is > 0 ? Math.Max(60, t.MaxWidth.Value + padX * 2) : 60;
        box.MaxWidth = t.MaxWidth is > 0
            ? Math.Max(60, t.MaxWidth.Value + padX * 2 + 4)
            : Math.Max(120, canvasW - canvasOrigin.X - 8);
        box.MinHeight = t.MinHeight is > 0 ? t.MinHeight.Value : 0;
        box.VerticalContentAlignment = t.MinHeight is > 0 ? VerticalAlignment.Center : VerticalAlignment.Top;

        System.Windows.Controls.Canvas.SetLeft(box, canvasOrigin.X - 1);
        System.Windows.Controls.Canvas.SetTop(box, canvasOrigin.Y - 1);
    }

    private void CommitTextEditor()
    {
        if (editor is not { } box) return;
        editor = null;
        overlay.Children.Remove(box);
        canvas.FinishTextEdit((TextAnnotation)box.Tag, box.Text);
        SyncControls();
        canvas.InvalidateVisual();
    }

    private void CancelTextEditor()
    {
        if (editor is not { } box) return;
        editor = null;
        overlay.Children.Remove(box);
        canvas.CancelTextEdit((TextAnnotation)box.Tag, editorOriginalText, editorIsNew);
        SyncControls();
        canvas.InvalidateVisual();
    }
}
