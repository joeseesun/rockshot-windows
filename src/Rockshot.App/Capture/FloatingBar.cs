/**
 * [INPUT]: 依赖 Infrastructure/Native（工具窗口样式、SetWindowPos）、Theme/Glyphs
 * [OUTPUT]: FloatingBar（深色胶囊浮条：一段状态文字 + 可选电平表 + 若干按钮 + 可点的提醒行；PlaceOutside 放到选区外侧，PlaceBottomCenter 放到屏幕底部）
 * [POS]: 滚动截图、录屏与粘贴栈共用的控制条。不抢焦点（WS_EX_NOACTIVATE），设了 WDA_EXCLUDEFROMCAPTURE 不会被拍进去；
 *        旧系统没有这个能力，所以仍尽量放在区域之外。按物理像素摆放，与选区坐标同一套。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Rockshot.App.Infrastructure;

namespace Rockshot.App.Capture;

internal sealed class FloatingBar : Window
{
    private readonly TextBlock status = new()
    {
        Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(4, 0, 12, 0), FontFamily = new FontFamily("Segoe UI"),
    };
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal };
    private readonly Ellipse? dot;
    private readonly Border meterTrack = new()
    {
        Width = 44, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), Visibility = Visibility.Collapsed,
    };
    private readonly Border meterFill = new()
    {
        Width = 0, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left,
        Background = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)),
    };
    private readonly TextBlock notice = new()
    {
        Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)), FontSize = 12, Margin = new Thickness(14, 0, 14, 8),
        Visibility = Visibility.Collapsed, Cursor = System.Windows.Input.Cursors.Hand, TextWrapping = TextWrapping.Wrap, MaxWidth = 420,
    };

    /// <summary>点提醒行时回调（例如关掉静音提醒）。</summary>
    public Action? NoticeClicked { get; set; }

    public FloatingBar(bool recordingDot = false)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 8, 8, 8) };
        if (recordingDot)
        {
            dot = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(dot);
        }
        row.Children.Add(status);
        meterTrack.Child = meterFill;
        row.Children.Add(meterTrack);
        row.Children.Add(buttons);
        notice.MouseLeftButtonDown += (_, _) => NoticeClicked?.Invoke();
        var column = new StackPanel();
        column.Children.Add(row);
        column.Children.Add(notice);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x14, 0x14, 0x18)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Child = column,
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetToolWindow(hwnd, noActivate: true);
            Native.ExcludeFromCapture(hwnd);
        };
    }

    public string Status
    {
        set => status.Text = value;
    }

    /// <summary>录制圆点闪烁：暂停时调用 SetDotVisible(false)。</summary>
    public void SetDotOpacity(double opacity)
    {
        if (dot is not null) dot.Opacity = opacity;
    }

    /// <summary>切换状态指示点颜色（如滚动中绿色、暂停琥珀色、录制红色）。</summary>
    public void SetDotColor(Color color)
    {
        if (dot is not null) dot.Fill = new SolidColorBrush(color);
    }

    /// <summary>电平表：null 隐藏，0…1 为长度。</summary>
    public void SetMeter(double? level, string? tooltip = null)
    {
        meterTrack.Visibility = level is null ? Visibility.Collapsed : Visibility.Visible;
        meterFill.Width = meterTrack.Width * Math.Clamp(level ?? 0, 0, 1);
        meterTrack.ToolTip = tooltip;
    }

    /// <summary>第二行的琥珀色提醒；null 收起。</summary>
    public string? Notice
    {
        get => notice.Visibility == Visibility.Visible ? notice.Text : null;
        set
        {
            notice.Text = value ?? "";
            notice.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public void AddDivider()
    {
        buttons.Children.Add(new Border
        {
            Width = 1,
            Height = 16,
            Margin = new Thickness(8, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
        });
    }

    public Button AddButton(string text, Action onClick, bool accent = false)
    {
        var baseBg = accent
            ? new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB))
            : new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
        var hoverBg = accent
            ? new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6))
            : new SolidColorBrush(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));

        var template = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border), "Bd");
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        bd.SetValue(Border.PaddingProperty, new Thickness(11, 4, 11, 4));
        bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Background))
        {
            RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent,
        });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(presenter);
        template.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "Bd"));
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.80, "Bd"));
        template.Triggers.Add(pressed);

        var b = new Button
        {
            Content = text,
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 12,
            FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = accent ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)),
            Background = baseBg,
            BorderThickness = new Thickness(0),
            Focusable = false,
            Cursor = System.Windows.Input.Cursors.Hand,
            Template = template,
        };
        b.Click += (_, _) => onClick();
        buttons.Children.Add(b);
        return b;
    }

    /// <summary>放在区域下方居中；下方放不下就放上方，再放不下就放区域内顶部（录全屏时）。坐标为物理像素。</summary>
    public void PlaceOutside(Int32Rect region)
    {
        Show();
        UpdateLayout();
        var hwnd = new WindowInteropHelper(this).Handle;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var w = (int)Math.Ceiling(ActualWidth * scale);
        var h = (int)Math.Ceiling(ActualHeight * scale);
        var monitor = Monitors.All().FirstOrDefault(m => Monitors.Contains(m.Bounds, region.X + region.Width / 2, region.Y + region.Height / 2))
                      ?? Monitors.AtCursor();
        var area = monitor.WorkArea;
        var x = Math.Clamp(region.X + (region.Width - w) / 2, area.X + 8, area.X + area.Width - w - 8);
        int y;
        if (region.Y + region.Height + 12 + h <= area.Y + area.Height) y = region.Y + region.Height + 12;
        else if (region.Y - 12 - h >= area.Y) y = region.Y - 12 - h;
        else y = region.Y + 12;
        Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>放在光标所在显示器工作区底部居中（粘贴栈胶囊用）。内容变宽后再调一次即可重新居中。</summary>
    public void PlaceBottomCenter()
    {
        if (!IsVisible) Show();
        UpdateLayout();
        var hwnd = new WindowInteropHelper(this).Handle;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var w = (int)Math.Ceiling(ActualWidth * scale);
        var h = (int)Math.Ceiling(ActualHeight * scale);
        var area = Monitors.AtCursor().WorkArea;
        Native.SetWindowPos(hwnd, IntPtr.Zero, area.X + (area.Width - w) / 2, area.Y + area.Height - h - (int)(24 * scale), 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>浮条是否压在区域上（录全屏时只能压在上面）。压着时逐帧截图前要先藏起来。</summary>
    public bool Overlaps(Int32Rect region)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!Native.GetWindowRect(hwnd, out var r)) return false;
        return r.Left < region.X + region.Width && region.X < r.Right && r.Top < region.Y + region.Height && region.Y < r.Bottom;
    }
}
