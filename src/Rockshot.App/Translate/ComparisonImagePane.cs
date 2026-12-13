/**
 * [INPUT]: 依赖 Theme/Palette 与 Glyphs、Translate/TranslationCardChrome、Rockshot.Core.Ocr.ComparisonWindowLayout、Infrastructure/L10n
 * [OUTPUT]: ComparisonImagePane（OCR 与截图翻译双栏对照窗口共用的左侧可缩放原图预览区与底部对齐缩放栏）
 * [POS]: 供 OcrResultCard 与 TranslationCard 复用。左侧预览区支持滚轮缩放（Ctrl+滚轮）、按钮缩放、适应窗口与双击重置；
 *        底栏使用顶部分割线与固定内边距，与右侧页脚水平对齐。零悬停抖动、无原生浮层提示。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Ocr;

namespace Rockshot.App.Translate;

internal sealed class ComparisonImagePane : Border
{
    private readonly ScrollViewer scroller;
    private readonly Image imageView;
    private readonly ScaleTransform zoomTransform = new(1, 1);
    private readonly TextBlock dimensionsLabel;
    private readonly TextBlock zoomLabel;

    private BitmapSource? sourceImage;
    private double zoom = 1.0;
    private bool fitToPane = true;
    private Point? panAnchor;
    private double panStartH;
    private double panStartV;

    public ComparisonImagePane()
    {
        Background = Palette.Brush("Rs.SidebarBg");
        BorderBrush = Palette.Brush("Rs.Stroke");
        BorderThickness = new Thickness(0, 0, 1, 0);
        CornerRadius = new CornerRadius(11, 0, 0, 11);
        ClipToBounds = true;

        imageView = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            LayoutTransform = zoomTransform,
        };
        RenderOptions.SetBitmapScalingMode(imageView, BitmapScalingMode.HighQuality);

        var stage = new Grid
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12),
            Children = { imageView },
        };

        scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Palette.Brush("Rs.Checker"),
            Content = stage,
            Cursor = Cursors.Hand,
        };
        scroller.SizeChanged += (_, _) =>
        {
            if (fitToPane) ApplyFitLayout();
        };
        scroller.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            SetManualZoom(ComparisonWindowLayout.StepZoom(zoom, e.Delta > 0));
            e.Handled = true;
        };
        scroller.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                if (fitToPane) SetManualZoom(1.0);
                else ResetFit();
                e.Handled = true;
                return;
            }
            if (scroller.ScrollableWidth <= 0 && scroller.ScrollableHeight <= 0) return;
            panAnchor = e.GetPosition(scroller);
            panStartH = scroller.HorizontalOffset;
            panStartV = scroller.VerticalOffset;
            scroller.CaptureMouse();
        };
        scroller.PreviewMouseMove += (_, e) =>
        {
            if (panAnchor is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var cur = e.GetPosition(scroller);
            scroller.ScrollToHorizontalOffset(panStartH - (cur.X - start.X));
            scroller.ScrollToVerticalOffset(panStartV - (cur.Y - start.Y));
        };
        scroller.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (panAnchor is null) return;
            panAnchor = null;
            scroller.ReleaseMouseCapture();
        };

        dimensionsLabel = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        zoomLabel = new TextBlock
        {
            Text = "100%",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Rs.Text"),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MinWidth = 42,
        };

        var zoomOutBtn = TranslationCardChrome.MakeIconButton(Glyphs.ZoomOut, () => SetManualZoom(ComparisonWindowLayout.StepZoom(zoom, zoomIn: false)));
        var zoomResetBtn = TranslationCardChrome.MakeCustomButton(zoomLabel, new Thickness(4, 4, 4, 4), () => SetManualZoom(1.0));
        var zoomInBtn = TranslationCardChrome.MakeIconButton(Glyphs.ZoomIn, () => SetManualZoom(ComparisonWindowLayout.StepZoom(zoom, zoomIn: true)));
        var fitBtn = TranslationCardChrome.MakeActionChip(L10n.T("compare.zoomFit"), ResetFit);
        fitBtn.Margin = new Thickness(4, 0, 0, 0);

        var zoomControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { zoomOutBtn, zoomResetBtn, zoomInBtn, fitBtn },
        };

        var footerDock = new DockPanel();
        DockPanel.SetDock(zoomControls, Dock.Right);
        footerDock.Children.Add(zoomControls);
        footerDock.Children.Add(dimensionsLabel);

        var footerBar = new Border
        {
            Background = Palette.Brush("Rs.WindowBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 8, 10, 8),
            MinHeight = 46,
            Child = footerDock,
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(scroller, 0);
        Grid.SetRow(footerBar, 1);
        layout.Children.Add(scroller);
        layout.Children.Add(footerBar);

        Child = layout;
    }

    public BitmapSource? SourceImage => sourceImage;

    public void SetImage(BitmapSource? image)
    {
        sourceImage = image;
        imageView.Source = image;
        dimensionsLabel.Text = image is null ? string.Empty : $"{image.PixelWidth} × {image.PixelHeight}";
        ResetFit();
    }

    public void ResetFit()
    {
        fitToPane = true;
        zoom = 1.0;
        zoomTransform.ScaleX = 1.0;
        zoomTransform.ScaleY = 1.0;
        ApplyFitLayout();
    }

    private void ApplyFitLayout()
    {
        if (sourceImage is null)
        {
            zoomLabel.Text = "100%";
            return;
        }
        var availW = Math.Max(120, scroller.ActualWidth - 28);
        var availH = Math.Max(120, scroller.ActualHeight - 28);
        var scale = Math.Min(1.0, Math.Min(availW / Math.Max(1.0, sourceImage.PixelWidth), availH / Math.Max(1.0, sourceImage.PixelHeight)));
        imageView.Width = Math.Max(1.0, sourceImage.PixelWidth * scale);
        imageView.Height = Math.Max(1.0, sourceImage.PixelHeight * scale);
        zoom = ComparisonWindowLayout.ClampZoom(scale);
        zoomTransform.ScaleX = 1.0;
        zoomTransform.ScaleY = 1.0;
        zoomLabel.Text = $"{Math.Round(scale * 100)}%";
    }

    private void SetManualZoom(double value)
    {
        if (sourceImage is null) return;
        fitToPane = false;
        zoom = ComparisonWindowLayout.ClampZoom(value);
        imageView.Width = sourceImage.PixelWidth;
        imageView.Height = sourceImage.PixelHeight;
        zoomTransform.ScaleX = zoom;
        zoomTransform.ScaleY = zoom;
        zoomLabel.Text = $"{Math.Round(zoom * 100)}%";
    }
}
