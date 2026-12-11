/**
 * [INPUT]: 依赖 Capture/ScreenGrabber（ScreenImage、Monitors）、Rockshot.Core.Capture.SelectionOverlayMath、Infrastructure/L10n
 * [OUTPUT]: SelectionMagnifier（17×17 像素放大镜：像素网格、亮度自适应双层准星、色块、HEX/RGB 切换读数与快捷提示）
 * [POS]: 区域截图与取色覆盖层的放大镜控件，从 SelectionOverlay.cs 拆分以控制单文件体积并清晰隔离绘制逻辑。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Capture;

namespace Rockshot.App.Capture;

/// <summary>放大镜：17×17 物理像素放大 8 倍，含淡像素网格、双层准星、中心像素框与 HEX/RGB 读数。</summary>
internal sealed class SelectionMagnifier : Border
{
    private const int Span = 17;
    private const int Zoom = 8;
    private const int PreviewSize = Span * Zoom;

    private ScreenImage screen;
    private readonly Image image = new() { Width = PreviewSize, Height = PreviewSize, Stretch = Stretch.Fill };
    private readonly SolidColorBrush swatchBrush = new(Colors.Black);
    private readonly SolidColorBrush centerOuterStroke = new(Color.FromArgb(0xBF, 0x00, 0x00, 0x00));
    private readonly SolidColorBrush centerInnerStroke = new(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
    private readonly TextBlock coordText = new()
    {
        Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
        FontSize = 11,
        FontFamily = new FontFamily("Consolas"),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock colorText = new()
    {
        Foreground = Brushes.White,
        FontSize = 11,
        FontFamily = new FontFamily("Consolas"),
        VerticalAlignment = VerticalAlignment.Center,
    };

    public void UpdateScreen(ScreenImage next) => screen = next;

    public SelectionMagnifier(ScreenImage screen)
    {
        this.screen = screen;
        IsHitTestVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x11, 0x18, 0x27));
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(6);
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);

        var grid = new Grid { Width = PreviewSize, Height = PreviewSize };
        grid.Children.Add(image);
        grid.Children.Add(MakePixelGrid());
        grid.Children.Add(MakeReticle(shadow: true));
        grid.Children.Add(MakeReticle(shadow: false));
        grid.Children.Add(new Rectangle
        {
            Width = Zoom + 4,
            Height = Zoom + 4,
            Stroke = centerOuterStroke,
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        grid.Children.Add(new Rectangle
        {
            Width = Zoom + 2,
            Height = Zoom + 2,
            Stroke = centerInnerStroke,
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var previewFrame = new Border
        {
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37)),
            Child = grid,
        };

        var colorGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        colorGroup.Children.Add(new Border
        {
            Width = 11,
            Height = 11,
            CornerRadius = new CornerRadius(2.5),
            Background = swatchBrush,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        colorGroup.Children.Add(colorText);

        var infoRow = new Grid { MinWidth = PreviewSize, Margin = new Thickness(0, 5, 0, 0) };
        infoRow.Children.Add(coordText);
        infoRow.Children.Add(colorGroup);

        var footerHint = new TextBlock
        {
            Text = L10n.T("overlay.magnifier.hint"),
            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
            FontSize = 10,
            FontFamily = new FontFamily("Segoe UI"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0),
        };

        var stack = new StackPanel();
        stack.Children.Add(previewFrame);
        stack.Children.Add(infoRow);
        stack.Children.Add(footerHint);
        Child = stack;
    }

    public void Update(int x, int y, Point dip, Size area, bool useRgb = false)
    {
        if (Visibility != Visibility.Visible) return;
        var half = Span / 2;
        image.Source = SamplePatch(x - half, y - half);
        var c = screen.PixelAt(x, y);
        swatchBrush.Color = c;
        var isLight = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B >= 160;
        centerInnerStroke.Color = isLight
            ? Color.FromArgb(0xD1, 0x00, 0x00, 0x00)
            : Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF);
        centerOuterStroke.Color = isLight
            ? Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xBF, 0x00, 0x00, 0x00);
        coordText.Text = $"{x}, {y}";
        colorText.Text = SelectionOverlayMath.FormatColor(c.R, c.G, c.B, useRgb);

        // 默认放在光标右下；靠边时翻到另一侧，并钳在显示器内
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = DesiredSize.Width;
        var h = DesiredSize.Height;
        var left = dip.X + 24 + w > area.Width ? dip.X - 24 - w : dip.X + 24;
        var top = dip.Y + 24 + h > area.Height ? dip.Y - 24 - h : dip.Y + 24;
        Canvas.SetLeft(this, Math.Clamp(left, 0, Math.Max(0, area.Width - w)));
        Canvas.SetTop(this, Math.Clamp(top, 0, Math.Max(0, area.Height - h)));
    }

    /// <summary>采样 Span×Span 像素块；光标贴近屏幕边缘时补齐暗色底，避免预览整个变空。</summary>
    private BitmapSource? SamplePatch(int srcX, int srcY)
    {
        var req = new Int32Rect(srcX, srcY, Span, Span);
        if (screen.Crop(req) is not { } crop) return null;
        if (crop.PixelWidth == Span && crop.PixelHeight == Span) return crop;

        var clipped = Monitors.Intersect(req, screen.Bounds);
        var stride = Span * 4;
        var canvas = new byte[stride * Span];
        for (var i = 0; i < canvas.Length; i += 4)
        {
            canvas[i] = 0x37;
            canvas[i + 1] = 0x29;
            canvas[i + 2] = 0x1F;
            canvas[i + 3] = 0xFF;
        }

        var cropStride = crop.PixelWidth * 4;
        var cropPixels = new byte[cropStride * crop.PixelHeight];
        crop.CopyPixels(cropPixels, cropStride, 0);

        var offsetX = clipped.X - req.X;
        var offsetY = clipped.Y - req.Y;
        for (var row = 0; row < crop.PixelHeight; row++)
        {
            Buffer.BlockCopy(
                cropPixels, row * cropStride,
                canvas, (offsetY + row) * stride + offsetX * 4,
                cropStride);
        }

        var padded = BitmapSource.Create(Span, Span, 96, 96, PixelFormats.Bgra32, null, canvas, stride);
        padded.Freeze();
        return padded;
    }

    private static Path MakePixelGrid()
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            for (var i = 1; i < Span; i++)
            {
                var pos = i * Zoom + 0.5;
                ctx.BeginFigure(new Point(pos, 0), false, false);
                ctx.LineTo(new Point(pos, PreviewSize), true, false);
                ctx.BeginFigure(new Point(0, pos), false, false);
                ctx.LineTo(new Point(PreviewSize, pos), true, false);
            }
        }
        geom.Freeze();
        return new Path
        {
            Data = geom,
            Stroke = new SolidColorBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80)),
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };
    }

    private static Path MakeReticle(bool shadow)
    {
        const double halfStart = (Span / 2) * Zoom - 5;
        const double halfEnd = (Span / 2 + 1) * Zoom + 5;
        var axis = (Span / 2) * Zoom + 4.0;

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(0, axis), false, false);
            ctx.LineTo(new Point(halfStart, axis), true, false);
            ctx.BeginFigure(new Point(halfEnd, axis), false, false);
            ctx.LineTo(new Point(PreviewSize, axis), true, false);
            ctx.BeginFigure(new Point(axis, 0), false, false);
            ctx.LineTo(new Point(axis, halfStart), true, false);
            ctx.BeginFigure(new Point(axis, halfEnd), false, false);
            ctx.LineTo(new Point(axis, PreviewSize), true, false);
        }
        geom.Freeze();
        return new Path
        {
            Data = geom,
            Stroke = shadow
                ? new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00))
                : new SolidColorBrush(Color.FromArgb(0x6B, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = shadow ? 1.25 : 0.6,
            IsHitTestVisible = false,
        };
    }
}
