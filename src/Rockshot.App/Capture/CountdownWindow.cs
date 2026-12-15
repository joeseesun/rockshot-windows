/**
 * [INPUT]: 依赖 WPF Window、Infrastructure/Native、Infrastructure/L10n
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

    public static async Task<bool> RunAsync(int seconds, CancellationToken ct = default)
    {
        var window = new CountdownWindow();
        var cancelled = false;
        var closingNormally = false;
        Native.WasPressed(Native.VK_ESCAPE);
        var escapeReleased = (Native.GetAsyncKeyState(Native.VK_ESCAPE) & 0x8000) == 0;
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) cancelled = true;
        };
        window.Closed += (_, _) =>
        {
            if (!closingNormally) cancelled = true;
        };
        try
        {
            window.Show();
            window.Activate();
            for (var s = seconds; s > 0 && !cancelled && !ct.IsCancellationRequested; s--)
            {
                window.number.Text = s.ToString();
                for (var slice = 0; slice < 10 && !cancelled && !ct.IsCancellationRequested; slice++)
                {
                    var down = (Native.GetAsyncKeyState(Native.VK_ESCAPE) & 0x8000) != 0;
                    if (!escapeReleased)
                    {
                        if (!down) escapeReleased = true;
                    }
                    else if (down)
                    {
                        cancelled = true;
                        break;
                    }
                    await Task.Delay(100, ct).ConfigureAwait(true);
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            closingNormally = true;
            try { window.Close(); } catch { }
        }
        if (cancelled || ct.IsCancellationRequested) return false;
        // 让窗口真正离开屏幕再截
        await Task.Delay(120);
        return true;
    }
}
