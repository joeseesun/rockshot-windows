/**
 * [INPUT]: 依赖 Theme/Palette、Shell/HotkeyManager（录入时暂停全局快捷键）与 VirtualKeys、Rockshot.Core.Input.HotkeyGesture、Infrastructure/L10n
 * [OUTPUT]: SettingsControls（PageTitle、SectionLabel、Card、Toggle、Choice、Number、Text、Folder、Hotkey、Action 行构造器）
 * [POS]: 设置页的行组件工厂。每行左边是标题与说明，右边是控件；卡片内行间用细线分隔。
 *        所有页面都用这些构造器，保证一致的间距与字号。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.App.Theme;
using Rockshot.Core.Input;
using Rockshot.Core.Storage;

namespace Rockshot.App.Settings;

internal static class SettingsControls
{
    public static TextBlock PageTitle(string text) => new()
    {
        Text = text, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16),
    };

    public static TextBlock SectionLabel(string text) => new()
    {
        Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush("Rs.TextMuted"),
        Margin = new Thickness(2, 12, 0, 8),
    };

    public static Border Card(params FrameworkElement[] rows)
    {
        var stack = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Height = 1, Background = Palette.Brush("Rs.Stroke") });
            stack.Children.Add(rows[i]);
        }
        return new Border
        {
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 14),
            Child = stack,
        };
    }

    private static Grid Row(string title, string? hint, FrameworkElement control, FrameworkElement? below = null)
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(new TextBlock { Text = title, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        if (hint is not null)
            text.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = Palette.Brush("Rs.TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        if (below is not null) text.Children.Add(below);
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    public static Grid Toggle(string title, string? hint, bool value, Action<bool> onChange)
    {
        var box = new CheckBox { IsChecked = value, Style = (Style)Application.Current.Resources["Rs.Switch"] };
        box.Click += (_, _) => onChange(box.IsChecked == true);
        return Row(title, hint, box);
    }

    public static Grid Choice(string title, string? hint, (string Value, string Label)[] options, string current, Action<string> onChange)
    {
        var combo = new ComboBox { MinWidth = 160 };
        foreach (var (value, label) in options) combo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string v }) onChange(v);
        };
        return Row(title, hint, combo);
    }

    public static Grid Number(string title, string? hint, int value, int min, int max, Action<int> onChange)
    {
        var box = new TextBox { Text = value.ToString(), Width = 90, TextAlignment = TextAlignment.Right };
        void Commit()
        {
            if (int.TryParse(box.Text, out var v))
            {
                v = Math.Clamp(v, min, max);
                box.Text = v.ToString();
                onChange(v);
            }
            else box.Text = value.ToString();
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        return Row(title, hint, box);
    }

    public static Grid Text(string title, string? hint, string value, Action<string> onChange, FrameworkElement? below = null)
    {
        var box = new TextBox { Text = value, Width = 280 };
        void Commit() { if (box.Text != value) { value = box.Text; onChange(box.Text); } }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        return Row(title, hint, box, below);
    }

    /// <summary>密钥输入：不回显已存的值，只显示「已保存」；输入后回车或失焦即保存，清空即删除。</summary>
    public static Grid Secret(string title, string? hint, bool hasValue, Action<string> onChange)
    {
        var box = new PasswordBox { Width = 280 };
        if (hasValue) box.Password = "********";
        var original = box.Password;
        void Commit() { if (box.Password != original) { original = box.Password; onChange(box.Password); } }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        return Row(title, hint, box);
    }

    public static Grid Folder(string title, string value, Action<string> onChange)
    {
        var current = AppPaths.NormalizeExportLocation(value);
        var pathBox = new TextBox
        {
            Text = AppPaths.ExpandHome(current),
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0),
        };
        Button? chooseButton = null;
        void CommitTyped()
        {
            var normalized = AppPaths.NormalizeExportLocation(pathBox.Text);
            var expanded = AppPaths.ExpandHome(normalized);
            if (string.Equals(normalized, current, StringComparison.Ordinal))
            {
                pathBox.Text = expanded;
                return;
            }
            if (AppPaths.IsUncPath(normalized) || AppPaths.IsUncPath(expanded))
            {
                current = normalized;
                onChange(current);
                pathBox.Text = expanded;
                _ = Task.Run(() =>
                {
                    try { AppPaths.Ensure(expanded); }
                    catch (Exception e) { Log.Warn($"UNC folder ensure failed '{expanded}': {e.Message}"); }
                });
                return;
            }
            try
            {
                AppPaths.Ensure(expanded);
            }
            catch (Exception e)
            {
                Log.Warn($"Invalid folder path '{pathBox.Text}': {e.Message}");
                pathBox.Text = AppPaths.ExpandHome(current);
                return;
            }
            current = normalized;
            onChange(current);
            pathBox.Text = expanded;
        }
        pathBox.LostKeyboardFocus += (_, e) =>
        {
            if (chooseButton is not null && (ReferenceEquals(e.NewFocus, chooseButton) || chooseButton.IsMouseOver))
                return;
            CommitTyped();
        };
        pathBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitTyped();
            Keyboard.ClearFocus();
        };

        var openButton = new Button
        {
            Content = L10n.T("settings.open"),
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0),
        };
        openButton.Click += (_, _) =>
        {
            var target = AppPaths.ExpandHome(current);
            _ = Task.Run(() =>
            {
                try
                {
                    var dir = AppPaths.Ensure(target);
                    Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
                }
                catch (Exception e)
                {
                    Log.Warn($"Open export folder failed: {e.Message}");
                }
            });
        };

        chooseButton = new Button
        {
            Content = L10n.T("settings.choose"),
            Padding = new Thickness(14, 5, 14, 5),
        };
        chooseButton.Click += (_, _) =>
        {
            var owner = Window.GetWindow(chooseButton);
            var picked = ShowFolderPicker(owner, title, current);
            if (picked is null) return;
            var normalized = AppPaths.NormalizeExportLocation(picked);
            current = normalized;
            pathBox.Text = AppPaths.ExpandHome(current);
            onChange(current);
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(openButton);
        actions.Children.Add(chooseButton);
        return Row(title, null, actions, pathBox);
    }

    internal static string? ShowFolderPicker(Window? owner, string title, string? currentPath)
    {
        var initialDir = AppPaths.ResolveInitialDirectory(currentPath);
        try
        {
            var dialog = new OpenFolderDialog { Title = title };
            if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
            return DialogOwner.ShowDialog(dialog, owner) == true ? dialog.FolderName : null;
        }
        catch (Exception e)
        {
            Log.Warn($"OpenFolderDialog with InitialDirectory='{initialDir}' failed: {e.Message}");
        }

        // 若系统 Shell 对特定 InitialDirectory 报错，去掉初始目录兜底再弹一次，确保始终可选文件夹。
        try
        {
            var fallback = new OpenFolderDialog { Title = title };
            return DialogOwner.ShowDialog(fallback, owner) == true ? fallback.FolderName : null;
        }
        catch (Exception e)
        {
            Log.Error("OpenFolderDialog fallback failed", e);
            return null;
        }
    }

    public static Grid Action(string title, string? hint, string buttonText, Action onClick, FrameworkElement? below = null)
    {
        var button = new Button { Content = buttonText, Padding = new Thickness(14, 5, 14, 5) };
        button.Click += (_, _) => onClick();
        return Row(title, hint, button, below);
    }

    /// <summary>快捷键录入框：获得焦点时暂停全局快捷键；Backspace / Delete 清除。</summary>
    public static Grid Hotkey(string title, string? warning, string value, HotkeyManager hotkeys, Action<string> onChange)
    {
        var box = new TextBox
        {
            Text = value.Length == 0 ? L10n.T("settings.unbound") : value,
            Width = 200,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            TextAlignment = TextAlignment.Center,
            Cursor = Cursors.Hand,
        };
        var capturing = false;
        box.GotKeyboardFocus += (_, _) =>
        {
            capturing = true;
            hotkeys.Suspend();
            box.Text = L10n.T("settings.pressKeys");
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            if (capturing)
            {
                capturing = false;
                hotkeys.Resume();
            }
            box.Text = value.Length == 0 ? L10n.T("settings.unbound") : value;
        };
        box.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            {
                capturing = false;
                value = "";
                onChange(value);
                Keyboard.ClearFocus();
                return;
            }
            if (key == Key.Escape)
            {
                Keyboard.ClearFocus();
                return;
            }
            var name = VirtualKeys.NameOf(key);
            if (name is null) return;
            var mods = HotkeyModifiers.None;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Ctrl;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= HotkeyModifiers.Win;
            var gesture = HotkeyGesture.Parse(new HotkeyGesture(mods, name).ToString());
            if (gesture is null) return;
            capturing = false;
            value = gesture.ToString();
            onChange(value);
            Keyboard.ClearFocus();
        };
        var warn = warning is null ? null : new TextBlock { Text = warning, FontSize = 12, Foreground = Palette.Brush("Rs.Danger"), Margin = new Thickness(0, 3, 0, 0) };
        var clearBtn = new Button
        {
            Content = "×",
            Width = 28,
            Height = 28,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(0),
            FontSize = 14,
            Cursor = Cursors.Hand,
            IsEnabled = value.Length > 0,
            Opacity = value.Length > 0 ? 0.85 : 0.25,
            VerticalAlignment = VerticalAlignment.Center,
        };
        clearBtn.Click += (_, _) =>
        {
            if (value.Length == 0) return;
            capturing = false;
            value = "";
            box.Text = L10n.T("settings.unbound");
            onChange(value);
        };
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { box, clearBtn },
        };
        return Row(title, null, controls, warn);
    }
}
