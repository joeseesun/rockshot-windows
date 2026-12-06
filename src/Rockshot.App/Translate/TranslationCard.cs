/**
 * [INPUT]: 依赖 Theme/Palette、Infrastructure/L10n、Infrastructure/Native、Clipboard/ClipLibrary（复制并入历史）
 * [OUTPUT]: TranslationCard（Show 在选区旁弹出：译文、可展开的原文、复制译文、复制原文、关闭）
 * [POS]: 截图翻译的结果卡片，对应 macOS 版 TranslationCardView。先以「翻译中」出现，结果到了再填入，
 *        失败时显示原因并保留原文可复制。Esc 或关闭按钮关闭。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;

namespace Rockshot.App.Translate;

internal sealed class TranslationCard : Window
{
    private readonly TextBox translated = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        Padding = new Thickness(0), Margin = new Thickness(-6, 0, 0, 0),
        FontSize = 15, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly TextBlock header = new() { FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button copyTranslation;

    public TranslationCard(string original, string targetName, Action<string> copy)
    {
        Title = "Rockshot";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 460;
        header.Foreground = Palette.Brush("Rs.TextMuted");
        header.Text = string.Format(L10n.T("translate.translating"), targetName);
        translated.Foreground = Palette.Brush("Rs.Text");

        var originalBox = new TextBox
        {
            Text = original, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Foreground = Palette.Brush("Rs.TextMuted"), FontSize = 13, MaxHeight = 200,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var expander = new Expander { Header = L10n.T("translate.original"), Content = originalBox, Margin = new Thickness(0, 10, 0, 0), Foreground = Palette.Brush("Rs.TextMuted") };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        Button Make(string key, Action click, bool accent = false)
        {
            var b = new Button { Content = L10n.T(key), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
            if (accent) b.Style = (Style)Application.Current.Resources["Rs.AccentButton"];
            b.Click += (_, _) => click();
            buttons.Children.Add(b);
            return b;
        }
        Make("translate.copyOriginal", () => copy(original));
        Make("translate.close", Close);
        copyTranslation = Make("translate.copy", () => { copy(translated.Text); Close(); }, accent: true);
        copyTranslation.IsEnabled = false;

        var stack = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        stack.Children.Add(header);
        stack.Children.Add(translated);
        stack.Children.Add(expander);
        stack.Children.Add(buttons);
        Content = new Border
        {
            Background = Palette.Brush("Rs.WindowBg"), BorderBrush = Palette.Brush("Rs.Stroke"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Child = stack, Margin = new Thickness(10),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.25 },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is Border) DragMove(); };
    }

    public void ShowResult(string text, string targetName)
    {
        header.Text = string.Format(L10n.T("translate.done"), targetName);
        translated.Text = text;
        copyTranslation.IsEnabled = true;
    }

    public void ShowError(string message)
    {
        header.Text = L10n.T("translate.failed");
        translated.Text = message;
    }

    /// <summary>贴在选区右侧，放不下就放左侧，再放不下就放在选区内左上。坐标为物理像素。</summary>
    public void ShowNear(Int32Rect region)
    {
        Show();
        UpdateLayout();
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)(ActualWidth * scale), h = (int)(ActualHeight * scale);
        var area = Monitors.All().FirstOrDefault(m => Monitors.Contains(m.Bounds, region.X + region.Width / 2, region.Y + region.Height / 2))?.WorkArea
                   ?? Monitors.AtCursor().WorkArea;
        var x = region.X + region.Width + 8 + w <= area.X + area.Width ? region.X + region.Width + 8
            : region.X - 8 - w >= area.X ? region.X - 8 - w : region.X + 8;
        var y = Math.Clamp(region.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - h));
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER);
        Activate();
    }
}
