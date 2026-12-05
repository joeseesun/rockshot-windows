/**
 * [INPUT]: 依赖 Rockshot.Core.Config（快捷键）、Theme/Palette、Infrastructure/L10n
 * [OUTPUT]: WelcomeWindow.ShowOnce（首次启动说明：常驻托盘、核心快捷键、剪贴板面板）
 * [POS]: 新手引导。只在数据目录没有 welcome.done 标记时出现一次。
 *        Windows 没有屏幕录制与剪贴板授权，所以引导只讲用法，不讲权限。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Config;

namespace Rockshot.App.Onboarding;

internal sealed class WelcomeWindow : Window
{
    public static void ShowOnce(string dataDir, RockshotConfig config, Action openSettings)
    {
        var marker = Path.Combine(dataDir, "welcome.done");
        if (File.Exists(marker)) return;
        File.WriteAllText(marker, DateTime.Now.ToString("O"));
        new WelcomeWindow(config, openSettings).Show();
    }

    private WelcomeWindow(RockshotConfig config, Action openSettings)
    {
        Title = "Rockshot";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Brush("Rs.WindowBg");
        Foreground = Palette.Brush("Rs.Text");
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Rockshot-256.png"));

        var stack = new StackPanel { Margin = new Thickness(32, 28, 32, 24) };
        stack.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Rockshot-256.png")), Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Left });
        stack.Children.Add(new TextBlock { Text = L10n.T("welcome.title"), FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) });
        stack.Children.Add(new TextBlock { Text = L10n.T("welcome.body"), TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(0, 0, 0, 18) });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rows = new[] { ShortcutAction.Area, ShortcutAction.Fullscreen, ShortcutAction.ActiveWindow, ShortcutAction.Ocr, ShortcutAction.Clipboard };
        for (var i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = L10n.T($"shortcut.{rows[i].Key()}"), Margin = new Thickness(0, 6, 0, 6), VerticalAlignment = VerticalAlignment.Center };
            var key = new Border
            {
                Background = Palette.Brush("Rs.ChipBg"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(0, 4, 0, 4),
                Child = new TextBlock { Text = config.Shortcuts.GetValueOrDefault(rows[i], ""), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 },
            };
            Grid.SetRow(label, i);
            Grid.SetRow(key, i);
            Grid.SetColumn(key, 1);
            grid.Children.Add(label);
            grid.Children.Add(key);
        }
        stack.Children.Add(grid);
        stack.Children.Add(new TextBlock { Text = L10n.T("welcome.tray"), TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(0, 18, 0, 18) });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var settings = new Button { Content = L10n.T("welcome.settings"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        settings.Click += (_, _) => { Close(); openSettings(); };
        var ok = new Button { Content = L10n.T("welcome.start"), Padding = new Thickness(18, 6, 18, 6), Style = (Style)Application.Current.Resources["Rs.AccentButton"], IsDefault = true };
        ok.Click += (_, _) => Close();
        buttons.Children.Add(settings);
        buttons.Children.Add(ok);
        stack.Children.Add(buttons);
        Content = stack;
    }
}
