/**
 * [INPUT]: 依赖 Translate/TranslationService.ProbeLocalServerAsync（1.2s 存活 + 模型探测）、
 *          Settings/SettingsTranslateControls.MakeQuietButton、Theme/Palette、Infrastructure/L10n、
 *          Rockshot.Core.Translate（TranslationProviderCatalog、LocalServerProbeResult、TranslationProviderPreset）
 * [OUTPUT]: SettingsTranslateLocalLive（ProbeAllAsync 并发探测全部本机预设；MarkPresetItems 给在线预设下拉项打绿色在线标记；
 *           View 绿色在线横幅「● 检测到本机 X 在线（N 个模型）· 免 API Key」+「一键启用 / ✓ 已启用」；Show 与 SetActive 刷新横幅）
 * [POS]: 截图翻译卡片的本机服务在线感知层。只读探测结果、只渲染，择优规则在 Core 的
 *        TranslationProviderCatalog.SelectPreferredLiveLocalPreset，启用动作回调给宿主卡片执行。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.App.Translate;
using Rockshot.Core.Translate;

namespace Rockshot.App.Settings;

internal sealed class SettingsTranslateLocalLive
{
    private readonly TextBlock bannerText = new()
    {
        FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush("Rs.Success"),
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock enableLabel = new()
    {
        FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Palette.Brush("Rs.Accent"),
        MinWidth = 64, TextAlignment = TextAlignment.Center,
    };
    private readonly Button enableBtn;
    private (TranslationProviderPreset Preset, IReadOnlyList<string> Models)? live;

    public SettingsTranslateLocalLive(Action<TranslationProviderPreset, IReadOnlyList<string>> onEnable)
    {
        enableBtn = SettingsTranslateControls.MakeQuietButton(enableLabel, new Thickness(8, 3, 8, 3), () =>
        {
            if (live is { } hit) onEnable(hit.Preset, hit.Models);
        });

        var dot = new TextBlock { Text = "●", FontSize = 11, Foreground = Palette.Brush("Rs.Success"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(enableBtn, Dock.Right);
        DockPanel.SetDock(dot, Dock.Left);
        dock.Children.Add(enableBtn);
        dock.Children.Add(dot);
        dock.Children.Add(bannerText);

        View = new Border
        {
            Background = Palette.Brush("Rs.ChipBg"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 6, 6),
            Margin = new Thickness(16, 0, 16, 10),
            Child = dock,
            Visibility = Visibility.Collapsed,
        };
    }

    public FrameworkElement View { get; }
    public string? LivePresetId => live?.Preset.Id;

    public static async Task<IReadOnlyList<LocalServerProbeResult>> ProbeAllAsync(CancellationToken token)
    {
        var locals = TranslationProviderCatalog.ByGroup(TranslationProviderGroup.Local);
        return await Task.WhenAll(locals.Select(async preset =>
        {
            var (alive, models) = await TranslationService.ProbeLocalServerAsync(preset.BaseUrl, token);
            return new LocalServerProbeResult(preset.Id, alive, models);
        }));
    }

    public static void MarkPresetItems(IReadOnlyDictionary<string, ComboBoxItem> items, IReadOnlyList<LocalServerProbeResult> probes)
    {
        var chinese = L10n.IsChinese;
        foreach (var probe in probes)
        {
            if (!items.TryGetValue(probe.PresetId, out var item) || TranslationProviderCatalog.FindById(probe.PresetId) is not { } preset)
                continue;
            if (!probe.IsOnline)
            {
                item.Content = preset.DisplayName(chinese);
                item.ClearValue(Control.ForegroundProperty);
                continue;
            }
            var online = probe.Models.Count > 0
                ? string.Format(L10n.T("settings.tr.localOnlineCount"), probe.Models.Count)
                : L10n.T("settings.tr.localOnlineNoCount");
            item.Content = $"● {preset.DisplayName(chinese)} · {online}";
            item.Foreground = Palette.Brush("Rs.Success");
        }
    }

    public void Show((TranslationProviderPreset Preset, IReadOnlyList<string> Models)? preferred)
    {
        live = preferred;
        if (preferred is not { } hit)
        {
            View.Visibility = Visibility.Collapsed;
            return;
        }
        var name = hit.Preset.ShortDisplayName(L10n.IsChinese);
        bannerText.Text = hit.Models.Count > 0
            ? string.Format(L10n.T("settings.tr.localBannerModels"), name, hit.Models.Count)
            : string.Format(L10n.T("settings.tr.localBannerNoModels"), name);
        View.Visibility = Visibility.Visible;
    }

    public void SetActive(bool active)
    {
        enableLabel.Text = L10n.T(active ? "settings.tr.localEnabledActive" : "settings.tr.localEnableNow");
        enableLabel.Foreground = Palette.Brush(active ? "Rs.Success" : "Rs.Accent");
        enableBtn.IsHitTestVisible = !active;
    }
}
