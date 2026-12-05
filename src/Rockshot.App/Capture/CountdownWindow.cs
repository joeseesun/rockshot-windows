/**
 * [INPUT]: 依赖 WPF Window、Infrastructure/L10n
 * [OUTPUT]: CountdownWindow.RunAsync（屏幕中央倒计时；Esc 取消返回 false）
 * [POS]: 延时截图的倒计时浮窗。倒计时结束后关闭自身，再交给区域截图冻结画面。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Rockshot.App.Infrastructure;

namespace Rockshot.App.Capture;

internal sealed class CountdownWindow : Window
{
    private readonly TextBlock number = new()
    {
        FontSize = 64, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Segoe UI"),
    };

    private CountdownWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var stack = new StackPanel { Margin = new Thickness(36, 20, 36, 20) };
        stack.Children.Add(number);
        stack.Children.Add(new TextBlock
        {
            Text = L10n.T("countdown.hint"), Foreground = new SolidColorBrush(Color.FromRgb(0xA1, 0xA1, 0xA1)),
            FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center,
        });
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x11, 0x11, 0x11)),
            CornerRadius = new CornerRadius(16),
            Child = stack,
        };
    }

    public static async Task<bool> RunAsync(int seconds)
    {
        var window = new CountdownWindow();
        var cancelled = false;
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) cancelled = true;
        };
        window.Show();
        window.Activate();
        for (var s = seconds; s > 0 && !cancelled; s--)
        {
            window.number.Text = s.ToString();
            await Task.Delay(1000);
        }
        window.Close();
        // 让窗口真正离开屏幕再截
        await Task.Delay(120);
        return !cancelled;
    }
}
