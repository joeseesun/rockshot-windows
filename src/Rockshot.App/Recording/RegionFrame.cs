/**
 * [INPUT]: 依赖 Infrastructure/Native（穿透、排除截屏、SetWindowPos）
 * [OUTPUT]: RegionFrame（录制区域外圈的虚线框，Show 时按物理像素摆在区域外侧）
 * [POS]: 录屏期间告诉用户「正在录哪里」。鼠标穿透，不挡操作；排除截屏，也画在区域之外，两道保险都不会录进去。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Rockshot.App.Infrastructure;

namespace Rockshot.App.Recording;

internal sealed class RegionFrame : Window
{
    private readonly Int32Rect region;

    public RegionFrame(Int32Rect region)
    {
        this.region = region;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Content = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
            StrokeThickness = 2,
            StrokeDashArray = [4, 3],
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetClickThrough(hwnd);
            Native.ExcludeFromCapture(hwnd);
        };
    }

    public void ShowAround()
    {
        Width = Height = 10;
        Show();
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var pad = (int)Math.Ceiling(4 * scale);
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero,
            region.X - pad, region.Y - pad, region.Width + pad * 2, region.Height + pad * 2, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }
}
