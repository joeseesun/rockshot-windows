/**
 * [INPUT]: 依赖 Capture/ImageCodec、Clipboard/ClipboardWriter、Infrastructure/L10n 与 Native
 * [OUTPUT]: PinWindow（Open 把图片钉在屏幕上）
 * [POS]: 钉图：置顶、无边框，可拖动、滚轮缩放、Ctrl+滚轮调透明度、双击或 Esc 关闭。
 *        截图后钉图时放回原来的屏幕位置，按物理像素 1:1 显示。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;

namespace Rockshot.App.Pin;

internal sealed class PinWindow : Window
{
    private readonly BitmapSource image;
    private readonly Int32Rect? screenRect;
    private double zoom = 1;
    private double baseWidth;
    private double baseHeight;

    /// <summary>需要用标注打开时回调（由 AppController 注入）。</summary>
    public static Action<BitmapSource>? OpenInEditor { get; set; }

    private PinWindow(BitmapSource image, Int32Rect? screenRect)
    {
        this.image = image;
        this.screenRect = screenRect;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "Rockshot Pin";

        var img = new Image { Source = image, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        Content = new Border
        {
            Margin = new Thickness(10),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x80)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.35, Direction = 270 },
            Child = img,
        };

        SourceInitialized += (_, _) => Native.SetToolWindow(new WindowInteropHelper(this).Handle, noActivate: false);
        Loaded += (_, _) => PlaceInitially();
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) Close();
            else DragMove();
        };
        MouseWheel += OnWheel;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) ClipboardWriter.WriteImage(image, null, ingest: true);
        };
        ContextMenu = BuildMenu();
    }

    public static PinWindow Open(BitmapSource image, Int32Rect? screenRect = null)
    {
        var w = new PinWindow(image, screenRect);
        w.Show();
        w.Activate();
        return w;
    }

    private void PlaceInitially()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        baseWidth = image.PixelWidth / dpi.DpiScaleX;
        baseHeight = image.PixelHeight / dpi.DpiScaleY;
        // 太大的图先缩到工作区的 80%
        var area = SystemParameters.WorkArea;
        var fit = Math.Min(1, Math.Min(area.Width * 0.8 / baseWidth, area.Height * 0.8 / baseHeight));
        zoom = fit;
        ApplySize();
        if (screenRect is { } r && fit >= 1)
        {
            Left = r.X / dpi.DpiScaleX - 10;
            Top = r.Y / dpi.DpiScaleY - 10;
        }
        else
        {
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + (area.Height - Height) / 2;
        }
    }

    private void ApplySize()
    {
        Width = baseWidth * zoom + 20;
        Height = baseHeight * zoom + 20;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            Opacity = Math.Clamp(Opacity + (e.Delta > 0 ? 0.1 : -0.1), 0.2, 1);
            return;
        }
        var oldW = Width;
        var oldH = Height;
        zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), 0.1, 5);
        ApplySize();
        // 以窗口中心缩放
        Left -= (Width - oldW) / 2;
        Top -= (Height - oldH) / 2;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        void Add(string key, Action action)
        {
            var item = new MenuItem { Header = L10n.T(key) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("pin.copy", () => ClipboardWriter.WriteImage(image, null, ingest: true));
        Add("pin.edit", () => { OpenInEditor?.Invoke(image); Close(); });
        Add("pin.resetZoom", () => { zoom = 1; ApplySize(); });
        Add("pin.opacity100", () => Opacity = 1);
        Add("pin.opacity50", () => Opacity = 0.5);
        menu.Items.Add(new Separator());
        Add("pin.close", Close);
        return menu;
    }
}
