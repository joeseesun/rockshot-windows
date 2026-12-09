/**
 * [INPUT]: 依赖 Rockshot.Core.Annotate.TextAnnotationRules、Theme/Palette、Infrastructure/L10n
 * [OUTPUT]: AnnotateTextStyleBar（上下文文字样式条：字体下拉、字号步进与滑块、粗体开关、背景胶囊色板、按键提示）
 * [POS]: 标注窗口顶部的第二条上下文工具栏，仅在文字工具、选中文字或内联编辑文字时显示。
 *        按钮全部设为 Focusable=false，避免编辑文字时点样式按钮导致内联 TextBox 失焦关闭；
 *        字体下拉通过 OwnsFocus 识别弹窗焦点，选完自动把焦点还给 TextBox。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Annotate;

namespace Rockshot.App.Annotate;

internal sealed class AnnotateTextStyleBar
{
    private static readonly Color[] BackgroundSwatches =
    [
        Colors.Transparent,
        Color.FromRgb(0xFF, 0xFF, 0xFF),
        Color.FromRgb(0x18, 0x18, 0x1B),
        Color.FromRgb(0xFA, 0xCC, 0x15),
        Color.FromRgb(0x25, 0x63, 0xEB),
        Color.FromRgb(0xEF, 0x44, 0x44),
    ];

    private sealed record FontOption(string Family, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    private readonly Border root;
    private readonly ComboBox fontCombo;
    private readonly Slider sizeSlider;
    private readonly TextBlock sizeReadout;
    private readonly ToggleButton boldButton;
    private readonly List<ToggleButton> bgButtons = [];
    private readonly List<FontOption> fontOptions;
    private bool syncing;

    public FrameworkElement Element => root;

    public event Action<string>? FontFamilyChanged;
    public event Action? FontSizeDragStarted;
    public event Action<double>? FontSizePreview;
    public event Action<double>? FontSizeCommitted;
    public event Action<bool>? BoldChanged;
    public event Action<Color>? BackgroundChanged;
    public event Action? RequestRefocusEditor;

    public AnnotateTextStyleBar()
    {
        fontOptions = BuildFontOptions();

        var panel = new WrapPanel
        {
            Margin = new Thickness(12, 5, 12, 5),
            VerticalAlignment = VerticalAlignment.Center,
        };

        // 字体选择
        panel.Children.Add(MutedLabel(L10n.T("annotate.text.font")));
        fontCombo = new ComboBox
        {
            Width = 144,
            Height = 26,
            Margin = new Thickness(6, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = fontOptions,
            SelectedIndex = 0,
            ToolTip = L10n.T("annotate.text.font"),
        };
        fontCombo.SelectionChanged += (_, _) =>
        {
            if (syncing || fontCombo.SelectedItem is not FontOption opt) return;
            FontFamilyChanged?.Invoke(opt.Family);
        };
        fontCombo.DropDownClosed += (_, _) => RequestRefocusEditor?.Invoke();
        panel.Children.Add(fontCombo);

        // 字号步进 + 滑块 + 读数
        panel.Children.Add(MutedLabel(L10n.T("annotate.text.size")));
        var decBtn = StepButton("−", L10n.T("annotate.text.sizeDown"), () => StepSize(-2));
        decBtn.Margin = new Thickness(6, 0, 4, 0);
        panel.Children.Add(decBtn);

        sizeReadout = new TextBlock
        {
            Text = $"{(int)TextAnnotationRules.DefaultFontSize}pt",
            MinWidth = 36,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Palette.Brush("Rs.TextMuted"),
            FontSize = 12,
            Margin = new Thickness(2, 0, 8, 0),
        };

        sizeSlider = new Slider
        {
            Minimum = TextAnnotationRules.SliderMinFontSize,
            Maximum = TextAnnotationRules.SliderMaxFontSize,
            Value = TextAnnotationRules.DefaultFontSize,
            Width = 92,
            VerticalAlignment = VerticalAlignment.Center,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
            Focusable = false,
            ToolTip = L10n.T("annotate.text.size"),
        };
        sizeSlider.PreviewMouseLeftButtonDown += (_, _) => FontSizeDragStarted?.Invoke();
        sizeSlider.ValueChanged += (_, e) =>
        {
            var rounded = Math.Round(e.NewValue);
            sizeReadout.Text = $"{(int)rounded}pt";
            if (syncing) return;
            FontSizePreview?.Invoke(rounded);
        };
        sizeSlider.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (syncing) return;
            FontSizeCommitted?.Invoke(Math.Round(sizeSlider.Value));
        };
        panel.Children.Add(sizeSlider);

        var incBtn = StepButton("+", L10n.T("annotate.text.sizeUp"), () => StepSize(2));
        incBtn.Margin = new Thickness(4, 0, 4, 0);
        panel.Children.Add(incBtn);
        panel.Children.Add(sizeReadout);

        panel.Children.Add(ThinDivider());

        // 粗体切换
        boldButton = new ToggleButton
        {
            Content = new TextBlock { Text = "B", FontWeight = FontWeights.Bold, FontSize = 13 },
            Width = 26,
            Height = 26,
            Focusable = false,
            ToolTip = L10n.T("annotate.text.bold"),
            Style = (Style)Application.Current.Resources["Rs.ToolButton"],
        };
        boldButton.Click += (_, _) =>
        {
            if (syncing) return;
            BoldChanged?.Invoke(boldButton.IsChecked == true);
        };
        panel.Children.Add(boldButton);

        panel.Children.Add(ThinDivider());

        // 背景胶囊色板
        panel.Children.Add(MutedLabel(L10n.T("annotate.text.bg")));
        var bgRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        foreach (var color in BackgroundSwatches)
        {
            var btn = BuildBgSwatch(color);
            bgButtons.Add(btn);
            bgRow.Children.Add(btn);
        }
        panel.Children.Add(bgRow);

        // 快捷键提示
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T("annotate.text.hint"),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Palette.Brush("Rs.TextMuted"),
            FontSize = 11.5,
            Margin = new Thickness(14, 0, 0, 0),
        });

        root = new Border
        {
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Palette.Brush("Rs.WindowBg"),
            Visibility = Visibility.Collapsed,
            Child = panel,
        };
    }

    public void Sync(double fontSize, string fontFamily, bool bold, Color background, bool visible)
    {
        syncing = true;
        try
        {
            root.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            var clamped = TextAnnotationRules.ClampFontSize(fontSize);
            sizeSlider.Value = Math.Clamp(clamped, sizeSlider.Minimum, sizeSlider.Maximum);
            sizeReadout.Text = $"{Math.Round(clamped):0}pt";
            boldButton.IsChecked = bold;

            var match = fontOptions.FirstOrDefault(f => string.Equals(f.Family, fontFamily, StringComparison.OrdinalIgnoreCase));
            if (match is not null) fontCombo.SelectedItem = match;

            foreach (var b in bgButtons)
                b.IsChecked = (Color)b.Tag == background;
        }
        finally
        {
            syncing = false;
        }
    }

    /// <summary>判断焦点是否落在样式条或其字体下拉弹窗内，防止切字体时误关内联输入框。</summary>
    public bool OwnsFocus(IInputElement? element)
    {
        if (fontCombo.IsDropDownOpen || root.IsKeyboardFocusWithin) return true;
        if (element is not DependencyObject current) return false;
        while (current is not null)
        {
            if (ReferenceEquals(current, root) || ReferenceEquals(current, fontCombo)) return true;
            if (current is Popup { PlacementTarget: DependencyObject target })
            {
                current = target;
                continue;
            }
            var parent = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            current = parent!;
        }
        return false;
    }

    private void StepSize(double delta)
    {
        var current = double.TryParse(sizeReadout.Text.Replace("pt", ""), out var parsed)
            ? parsed
            : sizeSlider.Value;
        var next = TextAnnotationRules.ClampFontSize(current + delta);
        FontSizeCommitted?.Invoke(next);
    }

    private ToggleButton BuildBgSwatch(Color color)
    {
        var isNone = color.A == 0;
        var btn = new ToggleButton
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(2, 0, 2, 0),
            Focusable = false,
            Tag = color,
            ToolTip = isNone ? L10n.T("annotate.text.bgNone") : L10n.T("annotate.text.bg"),
            Cursor = Cursors.Hand,
        };

        if (isNone)
        {
            btn.Style = (Style)Application.Current.Resources["Rs.ToolButton"];
            var icon = new Grid { Width = 14, Height = 14 };
            icon.Children.Add(new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = Brushes.Transparent,
                Stroke = Palette.Brush("Rs.TextMuted"),
                StrokeThickness = 1.2,
            });
            icon.Children.Add(new Line
            {
                X1 = 2, Y1 = 12, X2 = 12, Y2 = 2,
                Stroke = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            });
            btn.Content = icon;
        }
        else
        {
            btn.Style = (Style)Application.Current.Resources["Rs.SwatchButton"];
            btn.Background = new SolidColorBrush(color);
        }

        btn.Click += (_, _) =>
        {
            if (syncing) return;
            BackgroundChanged?.Invoke(color);
        };
        return btn;
    }

    private static List<FontOption> BuildFontOptions()
    {
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var family in Fonts.SystemFontFamilies)
            {
                if (!string.IsNullOrWhiteSpace(family.Source)) installed.Add(family.Source);
                foreach (var name in family.FamilyNames.Values)
                    if (!string.IsNullOrWhiteSpace(name)) installed.Add(name);
            }
        }
        catch
        {
            // 系统字体枚举失败时直接退回内置精选字体表
        }

        var result = new List<FontOption>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (family, en, zh) in TextAnnotationRules.OptionalOpenFonts)
        {
            if (!installed.Contains(family) || !seen.Add(family)) continue;
            result.Add(new FontOption(family, L10n.IsChinese ? zh : en));
        }
        foreach (var (family, en, zh) in TextAnnotationRules.CuratedFonts)
        {
            if (!seen.Add(family)) continue;
            result.Add(new FontOption(family, L10n.IsChinese ? zh : en));
        }
        return result;
    }

    private static TextBlock MutedLabel(string text) => new()
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Palette.Brush("Rs.TextMuted"),
        FontSize = 12,
    };

    private static Button StepButton(string glyph, string tip, Action onClick)
    {
        var b = new Button
        {
            Content = glyph,
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Focusable = false,
            ToolTip = tip,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Border ThinDivider() => new()
    {
        Width = 1,
        Height = 18,
        Margin = new Thickness(8, 0, 8, 0),
        Background = Palette.Brush("Rs.Stroke"),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
