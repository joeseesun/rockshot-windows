/**
 * [INPUT]: 依赖 Theme/Palette 与 Glyphs、Rockshot.Core.Translate（TranslationEngine、TranslationLanguage、TranslationGuidance）、Infrastructure/L10n
 * [OUTPUT]: TranslationServiceSlot（单引擎结果卡片视图，含译文朗读与复制）、
 *           TranslationCardChrome（零悬停抖动按钮、会话级目标语言菜单与全局默认互译对子菜单、同语种目标引导横幅构造器）
 * [POS]: Bob 式悬浮翻译窗的视觉组件层，供 TranslationCard 复用。所有控件固定几何边界，悬停仅做底色过渡，无原生 ToolTip。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Translate;

namespace Rockshot.App.Translate;

internal sealed class TranslationServiceSlot
{
    public TranslationEngine Engine { get; }
    public string TargetCode { get; }
    public string SpeakTokenId { get; }
    public Border View { get; }
    public string? CompletedText { get; private set; }

    private readonly TextBlock statusLabel;
    private readonly Button retryButton;
    private readonly Button speakButton;
    private readonly TextBlock speakIcon;
    private readonly TextBlock speakLabel;
    private readonly Button copyButton;
    private readonly TextBlock copyLabel;
    private readonly TextBox resultBox;

    public TranslationServiceSlot(
        TranslationEngine engine,
        string engineTitle,
        string targetCode,
        string targetName,
        Action<string> copy,
        Action<TranslationServiceSlot> speak,
        Action<TranslationServiceSlot> retry)
    {
        Engine = engine;
        TargetCode = targetCode;
        SpeakTokenId = $"slot:{engine}";

        var title = new TextBlock
        {
            Text = $"{engineTitle}  →  {targetName}",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        statusLabel = new TextBlock
        {
            FontSize = 11,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };

        retryButton = TranslationCardChrome.MakeActionChip(L10n.T("translate.retry"), () => retry(this), accentText: true);
        retryButton.Margin = new Thickness(0, 0, 4, 0);
        retryButton.Visibility = Visibility.Collapsed;

        (speakButton, speakIcon, speakLabel) = TranslationCardChrome.MakeSpeakButton(
            L10n.T("translate.speak"),
            minWidth: 56,
            () =>
            {
                if (!string.IsNullOrWhiteSpace(CompletedText))
                    speak(this);
            });
        speakButton.Margin = new Thickness(0, 0, 2, 0);
        speakButton.IsEnabled = false;

        copyLabel = new TextBlock { Text = L10n.T("translate.copyItem"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        copyButton = TranslationCardChrome.MakeCustomButton(copyLabel, new Thickness(8, 2, 8, 2), () =>
        {
            if (string.IsNullOrEmpty(CompletedText)) return;
            copy(CompletedText);
            TranslationCardChrome.FlashLabel(copyLabel, L10n.T("translate.copiedItem"), L10n.T("translate.copyItem"));
        });
        copyButton.MinWidth = 46;
        copyButton.IsEnabled = false;

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { statusLabel, retryButton, speakButton, copyButton },
        };

        var header = new DockPanel();
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        header.Children.Add(title);

        resultBox = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Palette.Brush("Rs.Text"),
            FontSize = 14.5,
            Padding = new Thickness(0),
            Margin = new Thickness(-2, 6, 0, 0),
            MaxHeight = 200,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        View = new Border
        {
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 10, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new StackPanel { Children = { header, resultBox } },
        };
    }

    public void SetSpeaking(bool active)
    {
        speakLabel.Text = L10n.T(active ? "translate.stopSpeak" : "translate.speak");
        speakIcon.Foreground = Palette.Brush(active ? "Rs.Accent" : "Rs.TextMuted");
        speakLabel.Foreground = Palette.Brush(active ? "Rs.Accent" : "Rs.Text");
    }

    public void SetPending()
    {
        CompletedText = null;
        statusLabel.Text = L10n.T("translate.cardStatus.pending");
        statusLabel.Foreground = Palette.Brush("Rs.TextMuted");
        retryButton.Visibility = Visibility.Collapsed;
        speakButton.IsEnabled = false;
        SetSpeaking(false);
        copyButton.IsEnabled = false;
        resultBox.Foreground = Palette.Brush("Rs.TextMuted");
        resultBox.Text = L10n.T("translate.cardStatus.pending");
    }

    public void SetResult(string translated)
    {
        CompletedText = translated;
        var hasText = !string.IsNullOrWhiteSpace(translated);
        statusLabel.Text = string.Empty;
        retryButton.Visibility = Visibility.Collapsed;
        speakButton.IsEnabled = hasText;
        copyButton.IsEnabled = hasText;
        resultBox.Foreground = Palette.Brush("Rs.Text");
        resultBox.Text = translated;
    }

    public void SetError(string message)
    {
        CompletedText = null;
        statusLabel.Text = L10n.T("translate.cardStatus.failed");
        statusLabel.Foreground = Palette.Brush("Rs.Danger");
        retryButton.Visibility = Visibility.Visible;
        speakButton.IsEnabled = false;
        SetSpeaking(false);
        copyButton.IsEnabled = false;
        resultBox.Foreground = Palette.Brush("Rs.Danger");
        resultBox.Text = message;
    }
}

internal static class TranslationCardChrome
{
    public static readonly FontFamily CjkFontStack = new("LXGW WenKai, Noto Sans SC, Microsoft YaHei UI, Segoe UI");
    public static readonly FontFamily IconFont = new(Glyphs.FontFamily);

    public static Popup CreatePopup(FrameworkElement target, UIElement child, double minWidth = 180)
    {
        var border = new Border
        {
            MinWidth = minWidth,
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
            Margin = new Thickness(8, 2, 8, 10),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.22, Direction = 270 },
            Child = child,
        };
        System.Windows.Documents.TextElement.SetFontFamily(border, CjkFontStack);

        return new Popup
        {
            PlacementTarget = target,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 4,
            AllowsTransparency = true,
            StaysOpen = false,
            Child = border,
        };
    }

    public static UIElement BuildMultiEngineMenu(
        Func<IReadOnlyList<TranslationEngine>> getActive,
        Func<TranslationEngine, string> getTitle,
        Action<TranslationEngine> onToggle)
    {
        var panel = new StackPanel();
        var checks = new Dictionary<TranslationEngine, TextBlock>();
        void Refresh()
        {
            var active = getActive();
            foreach (var (eng, mark) in checks)
                mark.Opacity = active.Contains(eng) ? 1.0 : 0.0;
        }

        foreach (var engine in new[] { TranslationEngine.FreeGoogle, TranslationEngine.FreeBilibili, TranslationEngine.Endpoint })
        {
            var mark = new TextBlock
            {
                Text = Glyphs.Checkmark,
                FontFamily = IconFont,
                FontSize = 11,
                Width = 18,
                Foreground = Palette.Brush("Rs.Accent"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            checks[engine] = mark;
            panel.Children.Add(MakeMenuRowButton(
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        mark,
                        new TextBlock { Text = getTitle(engine), FontSize = 12.5, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                () => { onToggle(engine); Refresh(); }));
        }
        Refresh();
        return panel;
    }

    public static UIElement BuildSingleChoiceMenu(
        IReadOnlyList<(string Code, string Label)> items,
        string current,
        Action<string> onPick,
        Action closePopup)
    {
        var panel = new StackPanel();
        foreach (var (code, label) in items)
        {
            var isSelected = string.Equals(code, current, StringComparison.OrdinalIgnoreCase);
            var mark = new TextBlock
            {
                Text = Glyphs.Checkmark,
                FontFamily = IconFont,
                FontSize = 11,
                Width = 18,
                Opacity = isSelected ? 1.0 : 0.0,
                Foreground = Palette.Brush("Rs.Accent"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            panel.Children.Add(MakeMenuRowButton(
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        mark,
                        new TextBlock { Text = label, FontSize = 12.5, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                () => { closePopup(); onPick(code); }));
        }
        return panel;
    }

    public static UIElement BuildTargetLanguageMenu(
        IReadOnlyList<(string Code, string Label)> items,
        string sessionTarget,
        string persistedTarget,
        string currentPrimary,
        string currentSecondary,
        Action<string> onPickSessionTarget,
        Action onSaveAsGlobalDefault,
        Action<string, string> onPickGlobalPair,
        Action closePopup)
    {
        var panel = new StackPanel();
        panel.Children.Add(MakeMenuSectionTitle(L10n.T("translate.menu.sessionScopeHint")));

        foreach (var (code, label) in items)
        {
            var isSelected = string.Equals(code, sessionTarget, StringComparison.OrdinalIgnoreCase);
            var mark = new TextBlock
            {
                Text = Glyphs.Checkmark,
                FontFamily = IconFont,
                FontSize = 11,
                Width = 18,
                Opacity = isSelected ? 1.0 : 0.0,
                Foreground = Palette.Brush("Rs.Accent"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            panel.Children.Add(MakeMenuRowButton(
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        mark,
                        new TextBlock { Text = label, FontSize = 12.5, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                () => { closePopup(); onPickSessionTarget(code); }));
        }

        panel.Children.Add(new Border { Height = 1, Background = Palette.Brush("Rs.Stroke"), Margin = new Thickness(6, 4, 6, 4) });
        panel.Children.Add(MakeMenuSectionTitle(L10n.T("translate.menu.globalDefaults")));

        var alreadyDefault = string.Equals(sessionTarget, persistedTarget, StringComparison.OrdinalIgnoreCase);
        var defaultMark = new TextBlock
        {
            Text = Glyphs.Checkmark,
            FontFamily = IconFont,
            FontSize = 11,
            Width = 18,
            Opacity = alreadyDefault ? 1.0 : 0.0,
            Foreground = Palette.Brush("Rs.Accent"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(MakeMenuRowButton(
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    defaultMark,
                    new TextBlock
                    {
                        Text = L10n.T(alreadyDefault ? "translate.menu.savedAsDefault" : "translate.menu.saveAsDefault"),
                        FontSize = 12,
                        Foreground = Palette.Brush(alreadyDefault ? "Rs.TextMuted" : "Rs.Accent"),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
            () =>
            {
                closePopup();
                onSaveAsGlobalDefault();
            }));

        var pairSubmenu = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(12, 2, 0, 2) };
        var pairChevron = new TextBlock
        {
            Text = "▸",
            FontSize = 11,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        var pairHeaderRow = new DockPanel();
        DockPanel.SetDock(pairChevron, Dock.Right);
        pairHeaderRow.Children.Add(pairChevron);
        pairHeaderRow.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new Border { Width = 18 },
                new TextBlock
                {
                    Text = $"{L10n.T("translate.menu.defaultPairHeader")} ({TranslationLanguage.Find(currentPrimary).NativeName} ⇄ {TranslationLanguage.Find(currentSecondary).NativeName})",
                    FontSize = 12,
                    Foreground = Palette.Brush("Rs.Text"),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        });

        panel.Children.Add(MakeMenuRowButton(pairHeaderRow, () =>
        {
            var open = pairSubmenu.Visibility != Visibility.Visible;
            pairSubmenu.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            pairChevron.Text = open ? "▾" : "▸";
        }));

        (string P, string S)[] presetPairs =
        [
            ("zh-CN", "en"),
            ("zh-CN", "ja"),
            ("zh-CN", "ko"),
            ("zh-TW", "en"),
        ];

        foreach (var (p, s) in presetPairs)
        {
            var isCurrentPair = p.Equals(currentPrimary, StringComparison.OrdinalIgnoreCase)
                                && s.Equals(currentSecondary, StringComparison.OrdinalIgnoreCase);
            var pairMark = new TextBlock
            {
                Text = Glyphs.Checkmark,
                FontFamily = IconFont,
                FontSize = 10.5,
                Width = 16,
                Opacity = isCurrentPair ? 1.0 : 0.0,
                Foreground = Palette.Brush("Rs.Accent"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = $"{TranslationLanguage.Find(p).NativeName} ⇄ {TranslationLanguage.Find(s).NativeName}";
            pairSubmenu.Children.Add(MakeMenuRowButton(
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        pairMark,
                        new TextBlock { Text = label, FontSize = 12, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                () =>
                {
                    closePopup();
                    onPickGlobalPair(p, s);
                }));
        }

        panel.Children.Add(pairSubmenu);
        return panel;
    }

    public static UIElement? BuildGuidanceBanner(
        TranslationGuidance guidance,
        Action<string> onSwitchSessionTarget,
        Action onEnableAutoPair)
    {
        if (guidance.Kind == TranslationGuidanceKind.None)
            return null;

        if (guidance.Kind == TranslationGuidanceKind.SameLanguageFixedTarget)
        {
            var langName = TranslationLanguage.Find(guidance.LanguageCode).NativeName;
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = string.Format(L10n.T("translate.guidance.sameLanguage"), langName),
                FontSize = 11.5,
                Foreground = Palette.Brush("Rs.Text"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 5),
            });

            var pills = new WrapPanel();
            foreach (var code in guidance.SuggestedTargets)
            {
                var targetCode = code;
                var pill = MakeGuidancePill(TranslationLanguage.Find(targetCode).NativeName, () => onSwitchSessionTarget(targetCode), accent: false);
                pill.Margin = new Thickness(0, 0, 5, 2);
                pills.Children.Add(pill);
            }
            if (guidance.ShowEnableAutoPair)
            {
                var autoBtn = MakeGuidancePill(L10n.T("translate.guidance.enableAutoPair"), onEnableAutoPair, accent: true);
                autoBtn.Margin = new Thickness(0, 0, 0, 2);
                pills.Children.Add(autoBtn);
            }
            stack.Children.Add(pills);

            return new Border
            {
                Background = Palette.Brush("Rs.Selected"),
                BorderBrush = Palette.Brush("Rs.Stroke"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 6, 10, 6),
                Child = stack,
            };
        }

        var strip = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        strip.Children.Add(new TextBlock
        {
            Text = string.Format(L10n.T("translate.guidance.autoPairedTo"), TranslationLanguage.Find(guidance.LanguageCode).NativeName),
            FontSize = 11.5,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        foreach (var code in guidance.SuggestedTargets)
        {
            var targetCode = code;
            var pill = MakeGuidancePill(TranslationLanguage.Find(targetCode).NativeName, () => onSwitchSessionTarget(targetCode), accent: false);
            pill.Margin = new Thickness(0, 0, 4, 0);
            strip.Children.Add(pill);
        }

        return new Border
        {
            Background = Palette.Brush("Rs.SidebarBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 4, 9, 4),
            Child = strip,
        };
    }

    private static TextBlock MakeMenuSectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 10.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = Palette.Brush("Rs.TextMuted"),
        Margin = new Thickness(10, 4, 10, 2),
    };

    private static Button MakeGuidancePill(string label, Action onClick, bool accent) =>
        MakeCustomButton(
            new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Palette.Brush(accent ? "Rs.Accent" : "Rs.Text"),
            },
            new Thickness(8, 2, 8, 2),
            onClick,
            bordered: true);

    public static void FlashLabel(TextBlock label, string flash, string restore)
    {
        label.Text = flash;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            label.Text = restore;
        };
        timer.Start();
    }

    public static (Button Button, TextBlock Icon, TextBlock Label) MakeSpeakButton(string initialText, double minWidth, Action onClick, bool mutedIdleText = false)
    {
        var icon = new TextBlock
        {
            Text = Glyphs.Audio,
            FontFamily = IconFont,
            FontSize = 11,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        var label = new TextBlock
        {
            Text = initialText,
            FontSize = 11.5,
            Foreground = Palette.Brush(mutedIdleText ? "Rs.TextMuted" : "Rs.Text"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var btn = MakeCustomButton(
            new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } },
            new Thickness(7, 2, 8, 2),
            onClick);
        btn.MinWidth = minWidth;
        return (btn, icon, label);
    }

    public static Button MakeChromeButton(string glyph, string text, Action onClick) =>
        MakeCustomButton(
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 11.5, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) },
                    new TextBlock { Text = text, FontSize = 12, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center },
                },
            },
            new Thickness(8, 4, 9, 4),
            onClick);

    public static Button MakeIconButton(string glyph, Action onClick)
    {
        var btn = MakeCustomButton(
            new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 11.5, Foreground = Palette.Brush("Rs.TextMuted") },
            new Thickness(0),
            onClick);
        btn.Width = 28;
        btn.Height = 28;
        return btn;
    }

    public static Button MakeActionChip(string text, Action onClick, bool accentText = false) =>
        MakeCustomButton(
            new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = accentText ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Palette.Brush(accentText ? "Rs.Accent" : "Rs.TextMuted"),
            },
            new Thickness(7, 3, 7, 3),
            onClick);

    public static Button MakeDropdownSelector(TextBlock label, Action onClick)
    {
        var dock = new DockPanel();
        var arrow = new TextBlock
        {
            Text = "▾",
            FontSize = 11,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        DockPanel.SetDock(arrow, Dock.Right);
        dock.Children.Add(arrow);
        dock.Children.Add(label);

        var btn = MakeCustomButton(dock, new Thickness(10, 5, 10, 5), onClick, bordered: true);
        btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return btn;
    }

    public static Button MakeMenuRowButton(UIElement content, Action onClick)
    {
        var btn = MakeCustomButton(content, new Thickness(8, 6, 10, 6), onClick);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        return btn;
    }

    public static Button MakeCustomButton(UIElement content, Thickness padding, Action onClick, bool bordered = false)
    {
        var template = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border), "Bd");
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        bd.SetValue(Border.PaddingProperty, padding);
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(bordered ? 1 : 0));
        bd.SetValue(Border.BorderBrushProperty, bordered ? Palette.Brush("Rs.Stroke") : Brushes.Transparent);
        bd.SetValue(Border.BackgroundProperty, bordered ? Palette.Brush("Rs.CardBg") : Brushes.Transparent);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(FrameworkElement.HorizontalAlignmentProperty, new Binding(nameof(Control.HorizontalContentAlignment)) { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(presenter);
        template.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Palette.Brush("Rs.CardHover"), "Bd"));
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.82, "Bd"));
        template.Triggers.Add(pressed);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.38, "Bd"));
        template.Triggers.Add(disabled);

        var btn = new Button
        {
            Content = content,
            Cursor = Cursors.Hand,
            Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Template = template,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
