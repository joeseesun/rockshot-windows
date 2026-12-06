/**
 * [INPUT]: 依赖 Rockshot.Core.Pin（PinEdge、PinEdgeLayout 的条尺寸与位置）、Infrastructure/Native（工具窗口、不抢焦点）、Infrastructure/L10n
 * [OUTPUT]: PinEdgeTab（钉图折叠到屏幕边缘后的细条：静止 8×72，悬停探出缩略图，点击展开）
 * [POS]: 超级钉图的「贴边收起」形态，对应 macOS QuickAccessPinEdgeTab。钉图窗口隐藏期间由它代表钉图；
 *        展开时回调 PinWindow.RestoreFromEdge，自己关闭。坐标全用设备无关像素，与 PinWindow 一致。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Pin;

namespace Rockshot.App.Pin;

internal sealed class PinEdgeTab : Window
{
    private readonly PinEdge edge;
    private readonly BitmapSource image;
    private readonly PinRect pin;
    private readonly PinRect screen;
    private readonly PinRect visible;
    private readonly Border body;
    private readonly Image thumbnail;

    public PinEdge Edge => edge;
    public bool IsPeeking { get; private set; }

    public PinEdgeTab(PinEdge edge, BitmapSource image, PinRect pin, PinRect screen, PinRect visible, Action onRestore)
    {
        this.edge = edge;
        this.image = image;
        this.pin = pin;
        this.screen = screen;
        this.visible = visible;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "Rockshot Pin Tab";
        ToolTip = L10n.T("pin.edgeTip");
        thumbnail = new Image { Source = image, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed, Margin = new Thickness(4) };
        RenderOptions.SetBitmapScalingMode(thumbnail, BitmapScalingMode.HighQuality);
        body = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x25, 0x63, 0xEB)),
            CornerRadius = new CornerRadius(4),
            Child = thumbnail,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        Content = body;
        SourceInitialized += (_, _) => Native.SetToolWindow(new WindowInteropHelper(this).Handle, noActivate: true);
        MouseEnter += (_, _) => Layout(peek: true);
        MouseLeave += (_, _) => Layout(peek: false);
        this.onRestore = onRestore;
        MouseLeftButtonUp += (_, _) => RaiseRestore();
        Layout(peek: false);
    }

    private readonly Action onRestore;

    public void RaiseRestore()
    {
        Close();
        onRestore();
    }

    private void Layout(bool peek)
    {
        IsPeeking = peek;
        var (w, h) = peek
            ? PinEdgeLayout.PeekTabSize(edge, image.PixelWidth, image.PixelHeight)
            : PinEdgeLayout.RestingTabSize(edge);
        var frame = PinEdgeLayout.TabFrame(edge, w, h, pin, screen, visible);
        Left = frame.X;
        Top = frame.Y;
        Width = frame.Width;
        Height = frame.Height;
        thumbnail.Visibility = peek ? Visibility.Visible : Visibility.Collapsed;
        body.Background = new SolidColorBrush(peek ? Color.FromArgb(0xF0, 0x18, 0x18, 0x1B) : Color.FromArgb(0xF0, 0x25, 0x63, 0xEB));
        body.CornerRadius = new CornerRadius(peek ? 8 : 4);
    }
}
