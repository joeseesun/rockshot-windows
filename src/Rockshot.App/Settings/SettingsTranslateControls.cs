/**
 * [INPUT]: 依赖 Settings/SettingsControls、Settings/SettingsTranslateOAuth、Settings/SettingsTranslateLocalLive、
 *          Translate/TranslationService、Theme/Palette、Infrastructure/L10n 与 ShellOpen、Rockshot.Core.Config.TranslateSection、
 *          Rockshot.Core.Translate（TranslationLanguage、TranslationText、TranslationProviderCatalog、TranslationOAuthProtocol）
 * [OUTPUT]: SettingsTranslateControls.BuildCard（截图页「截图翻译」渐进式披露设置卡片：首屏互译语言对、单一下拉默认服务、
 *           本机服务绿色在线横幅、按需展开的大模型快捷配置（含浏览器一键授权与账号登录行），以及默认折叠的「高级翻译选项」抽屉）；
 *           BuildRow / MakeDivider / MakeQuietButton 供同目录翻译子控件复用
 * [POS]: 从 SettingsWindow 拆出的翻译配置专责视图工厂，保持首屏清爽零压迫、悬停零几何抖动且无任何原生弹窗或原生提示。
 *        Loaded 时并发探测本机服务，未配置接口时自动选中在线本机预设并填好模型；Unloaded 与切换预设时取消进行中的授权与探测。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.App.Translate;
using Rockshot.Core.Config;
using Rockshot.Core.Translate;

namespace Rockshot.App.Settings;

internal static class SettingsTranslateControls
{
    private const string MaskValue = "********";

    public static FrameworkElement BuildCard(RockshotConfig.TranslateSection translate, Action save)
    {
        var matchedPreset = TranslationProviderCatalog.ResolveInitialPreset(translate.EndpointBaseUrl, TranslationService.ApiKey);
        SettingsTranslateOAuth? oauth = null;
        SettingsTranslateLocalLive? live = null;
        CancellationTokenSource? probeCts = null;
        var presetItems = new Dictionary<string, ComboBoxItem>(StringComparer.OrdinalIgnoreCase);
        var serviceBoxes = new Dictionary<TranslationEngine, CheckBox>();
        var discoveredModels = new List<string>();

        var suppressPresetChange = false;
        var suppressEngineSync = false;
        var manualLlmExpanded = false;
        var isAdvancedExpanded = TranslationProviderCatalog.ShouldExpandAdvancedOptions(
            translate.EnabledEngines, translate.SelectedEngine, translate.TargetLanguage, translate.EndpointBaseUrl);

        var pairRow = BuildLanguagePairRow(translate, save);

        var primaryEngineCombo = new ComboBox { MinWidth = 240 };
        foreach (var (engine, label) in new (TranslationEngine, string)[]
        {
            (TranslationEngine.FreeGoogle, L10n.T("settings.tr.service.google")),
            (TranslationEngine.FreeBilibili, L10n.T("settings.tr.service.bilibili")),
            (TranslationEngine.Endpoint, L10n.T("settings.tr.service.endpoint")),
        })
        {
            primaryEngineCombo.Items.Add(new ComboBoxItem { Content = label, Tag = engine });
        }

        var toggleLlmLabel = new TextBlock { FontSize = 12, Foreground = Palette.Brush("Rs.Accent"), FontWeight = FontWeights.Medium };
        Button? toggleLlmBtn = null;

        var noKeyBadge = new TextBlock
        {
            Text = L10n.T("settings.tr.noKeyBadge"), FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Rs.Success"), Margin = new Thickness(0, 5, 0, 0),
            TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        };
        var statusLabel = new TextBlock
        {
            FontSize = 12, Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(0, 5, 0, 0),
            TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        };
        var apiKeyHintText = new TextBlock
        {
            FontSize = 12, Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap,
        };

        var presetCombo = new ComboBox { Width = 260 };
        PopulatePresetItems(presetCombo, presetItems, matchedPreset.Id);

        var baseUrlBox = new TextBox { Text = translate.EndpointBaseUrl, Width = 260 };
        var modelCombo = new ComboBox { IsEditable = true, Width = 158, Text = translate.EndpointModel };
        var fetchModelsBtn = new Button { Content = L10n.T("settings.tr.fetchModels"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0) };
        var testBtn = new Button { Content = L10n.T("settings.tr.testConnection"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0) };

        var secretBox = new PasswordBox { Width = 184 };
        if (TranslationService.ApiKey is not null) secretBox.Password = MaskValue;
        var lastSavedSecret = secretBox.Password;
        var getKeyBtn = new Button { Content = L10n.T("settings.tr.getApiKey"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0) };

        var presetRow = BuildRow(
            L10n.T("settings.tr.preset"),
            L10n.T("settings.tr.presetHint"),
            presetCombo,
            noKeyBadge);

        var keyRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { secretBox } };
        var apiKeyBlock = new StackPanel { Children = { MakeDivider(), BuildRow(L10n.T("settings.tr.apiKey"), null, keyRight, apiKeyHintText) } };

        var modelRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { modelCombo, fetchModelsBtn, testBtn } };
        var modelRow = BuildRow(L10n.T("settings.tr.model"), null, modelRight, statusLabel);
        var llmSection = new StackPanel { Children = { MakeDivider(), presetRow, apiKeyBlock, MakeDivider(), modelRow } };
        var card = new Border
        {
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 14),
        };

        var advancedChevron = new TextBlock { FontSize = 12, Width = 14, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center };
        var advancedSummary = new TextBlock { FontSize = 11.5, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center };
        var advancedBody = new Border { Background = Palette.Brush("Rs.SidebarBg"), CornerRadius = new CornerRadius(0, 0, 9, 9) };

        IReadOnlyList<TranslationEngine> ActiveEngines() =>
            TranslationText.ResolveEnabledEngines(translate.EnabledEngines, translate.SelectedEngine);

        bool IsEndpointActive() => ActiveEngines().Contains(TranslationEngine.Endpoint);

        void SyncEngineControls()
        {
            suppressEngineSync = true;
            var active = ActiveEngines();
            var primary = active[0];
            primaryEngineCombo.SelectedItem = primaryEngineCombo.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(i => i.Tag is TranslationEngine e && e == primary)
                ?? primaryEngineCombo.Items[0];
            foreach (var (eng, cb) in serviceBoxes)
                cb.IsChecked = active.Contains(eng);
            suppressEngineSync = false;
        }

        void UpdateLlmVisibility()
        {
            var endpointActive = IsEndpointActive();
            llmSection.Visibility = endpointActive || manualLlmExpanded ? Visibility.Visible : Visibility.Collapsed;
            if (toggleLlmBtn is not null)
            {
                toggleLlmBtn.Visibility = endpointActive ? Visibility.Collapsed : Visibility.Visible;
                toggleLlmLabel.Text = L10n.T(manualLlmExpanded ? "settings.tr.collapseLlm" : "settings.tr.expandLlm");
            }
            live?.SetActive(endpointActive && string.Equals(live.LivePresetId, matchedPreset.Id, StringComparison.OrdinalIgnoreCase));
        }

        void UpdateAdvancedVisual()
        {
            advancedChevron.Text = isAdvancedExpanded ? "▾" : "▸";
            advancedBody.Visibility = isAdvancedExpanded ? Visibility.Visible : Visibility.Collapsed;
            var count = ActiveEngines().Count;
            advancedSummary.Text = !isAdvancedExpanded && count > 1
                ? string.Format(L10n.T("settings.tr.advancedSummaryMulti"), count)
                : string.Empty;
        }

        bool EnsurePresetDefaultsIfEmpty()
        {
            if (!string.IsNullOrWhiteSpace(translate.EndpointBaseUrl) || matchedPreset.IsCustom)
                return false;
            translate.EndpointBaseUrl = matchedPreset.BaseUrl;
            baseUrlBox.Text = matchedPreset.BaseUrl;
            if (string.IsNullOrWhiteSpace(translate.EndpointModel) && !string.IsNullOrWhiteSpace(matchedPreset.DefaultModel))
            {
                translate.EndpointModel = matchedPreset.DefaultModel;
                modelCombo.Text = matchedPreset.DefaultModel;
            }
            return true;
        }

        void RefreshModelItems(TranslationProviderPreset preset)
        {
            var currentText = modelCombo.Text;
            modelCombo.Items.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in discoveredModels.Concat(preset.RecommendedModels))
            {
                if (!string.IsNullOrWhiteSpace(m) && seen.Add(m))
                    modelCombo.Items.Add(m);
            }
            modelCombo.Text = currentText;
        }

        void RefreshPresetContext(TranslationProviderPreset preset)
        {
            var isKeyFree = !preset.IsCustom && !preset.RequiresKey;
            noKeyBadge.Visibility = isKeyFree ? Visibility.Visible : Visibility.Collapsed;
            apiKeyBlock.Visibility = isKeyFree || preset.IsAccountOAuth ? Visibility.Collapsed : Visibility.Visible;
            getKeyBtn.Visibility = string.IsNullOrWhiteSpace(preset.ApiKeyUrl) ? Visibility.Collapsed : Visibility.Visible;
            oauth?.Refresh(preset);
            if (isKeyFree || preset.IsAccountOAuth) return;

            var storedKey = TranslationService.ApiKey;
            if (secretBox.Password is "" or MaskValue)
            {
                secretBox.Password = storedKey is not null && !TranslationOAuthProtocol.HasOAuthPrefix(storedKey) ? MaskValue : string.Empty;
                lastSavedSecret = secretBox.Password;
            }
            apiKeyHintText.Text = (storedKey is null || TranslationOAuthProtocol.HasOAuthPrefix(storedKey))
                && !string.IsNullOrWhiteSpace(preset.EnvKeyName)
                && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(preset.EnvKeyName))
                ? string.Format(L10n.T("settings.tr.envKeyDetected"), preset.EnvKeyName)
                : L10n.T("settings.tr.apiKeyHint");
        }

        void SetStatus(string message, string brushKey)
        {
            statusLabel.Text = message;
            statusLabel.Foreground = Palette.Brush(brushKey);
            statusLabel.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        void ActivateEndpointEngine()
        {
            var active = ActiveEngines();
            if (active.Contains(TranslationEngine.Endpoint)) return;
            if (active.Count <= 1)
            {
                translate.SelectedEngine = TranslationText.EngineKey(TranslationEngine.Endpoint);
                translate.EnabledEngines = [translate.SelectedEngine];
            }
            else
            {
                var next = active.Append(TranslationEngine.Endpoint).Select(TranslationText.EngineKey).ToList();
                translate.EnabledEngines = next;
                translate.SelectedEngine = next[0];
            }
            SyncEngineControls();
            UpdateLlmVisibility();
            UpdateAdvancedVisual();
        }

        void CommitBaseUrl()
        {
            var nextUrl = baseUrlBox.Text.Trim();
            if (string.Equals(nextUrl, translate.EndpointBaseUrl, StringComparison.Ordinal)) return;
            translate.EndpointBaseUrl = nextUrl;
            discoveredModels.Clear();
            matchedPreset = TranslationProviderCatalog.ResolveInitialPreset(nextUrl, TranslationService.ApiKey);
            suppressPresetChange = true;
            if (presetItems.TryGetValue(matchedPreset.Id, out var matchedItem))
                presetCombo.SelectedItem = matchedItem;
            suppressPresetChange = false;
            RefreshModelItems(matchedPreset);
            RefreshPresetContext(matchedPreset);
            save();
        }

        void CommitModel()
        {
            var nextModel = (modelCombo.Text ?? string.Empty).Trim();
            var defaultsFilled = !string.IsNullOrEmpty(nextModel) && EnsurePresetDefaultsIfEmpty();
            if (!defaultsFilled && string.Equals(nextModel, translate.EndpointModel, StringComparison.Ordinal)) return;
            translate.EndpointModel = nextModel;
            save();
        }

        void CommitSecret()
        {
            if (string.Equals(secretBox.Password, lastSavedSecret, StringComparison.Ordinal)) return;
            lastSavedSecret = secretBox.Password;
            if (lastSavedSecret != MaskValue)
                TranslationService.ApiKey = lastSavedSecret;
            if (!string.IsNullOrWhiteSpace(lastSavedSecret) && EnsurePresetDefaultsIfEmpty())
                save();
            RefreshPresetContext(matchedPreset);
        }

        toggleLlmBtn = MakeQuietButton(toggleLlmLabel, new Thickness(6, 3, 8, 3), () =>
        {
            manualLlmExpanded = !manualLlmExpanded;
            UpdateLlmVisibility();
        });
        toggleLlmBtn.Margin = new Thickness(-6, 4, 0, 0);
        toggleLlmBtn.HorizontalAlignment = HorizontalAlignment.Left;

        var engineRow = BuildRow(L10n.T("settings.tr.defaultService"), L10n.T("settings.tr.defaultServiceHint"), primaryEngineCombo, toggleLlmBtn);

        var parallelRow = BuildParallelServicesRow(translate, serviceBoxes, () =>
        {
            if (suppressEngineSync) return;
            var checkedEngines = serviceBoxes.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
            var currentPrimary = TranslationText.ParseEngine(translate.SelectedEngine);
            if (checkedEngines.Contains(currentPrimary))
            {
                checkedEngines.Remove(currentPrimary);
                checkedEngines.Insert(0, currentPrimary);
            }
            translate.EnabledEngines = checkedEngines.Select(TranslationText.EngineKey).ToList();
            translate.SelectedEngine = translate.EnabledEngines[0];
            if (IsEndpointActive()) EnsurePresetDefaultsIfEmpty();
            SyncEngineControls();
            UpdateLlmVisibility();
            UpdateAdvancedVisual();
            save();
        });

        (string, string)[] targetOptions = [("", L10n.T("settings.tr.auto")), .. TranslationLanguage.All.Select(l => (l.Code, l.NativeName))];
        var fixedTargetRow = SettingsControls.Choice(
            L10n.T("settings.tr.fixedTarget"), L10n.T("settings.tr.fixedTargetHint"), targetOptions, translate.TargetLanguage,
            v => { translate.TargetLanguage = v; save(); });
        var baseUrlRow = BuildRow(L10n.T("settings.tr.customBaseUrl"), L10n.T("settings.tr.customBaseUrlHint"), baseUrlBox);

        advancedBody.Child = new StackPanel { Children = { MakeDivider(), parallelRow, MakeDivider(), fixedTargetRow, MakeDivider(), baseUrlRow } };
        var advancedToggleRow = BuildDisclosureHeaderRow(advancedChevron, L10n.T("settings.tr.advanced"), advancedSummary, () =>
        {
            isAdvancedExpanded = !isAdvancedExpanded;
            UpdateAdvancedVisual();
        });

        primaryEngineCombo.SelectionChanged += (_, _) =>
        {
            if (suppressEngineSync || primaryEngineCombo.SelectedItem is not ComboBoxItem { Tag: TranslationEngine pickedEngine }) return;
            var active = ActiveEngines();
            if (active.Count <= 1)
            {
                translate.SelectedEngine = TranslationText.EngineKey(pickedEngine);
                translate.EnabledEngines = [translate.SelectedEngine];
            }
            else
            {
                translate.EnabledEngines = new[] { pickedEngine }.Concat(active.Where(e => e != pickedEngine)).Select(TranslationText.EngineKey).ToList();
                translate.SelectedEngine = translate.EnabledEngines[0];
            }
            if (pickedEngine == TranslationEngine.Endpoint) EnsurePresetDefaultsIfEmpty();
            else manualLlmExpanded = false;
            SyncEngineControls();
            UpdateLlmVisibility();
            UpdateAdvancedVisual();
            save();
        };

        presetCombo.SelectionChanged += (_, _) =>
        {
            if (suppressPresetChange || presetCombo.SelectedItem is not ComboBoxItem { Tag: string presetId }) return;
            if (TranslationProviderCatalog.FindById(presetId) is not { } picked) return;

            oauth?.Cancel();
            matchedPreset = picked;
            discoveredModels.Clear();
            if (!picked.IsCustom)
            {
                baseUrlBox.Text = picked.BaseUrl;
                translate.EndpointBaseUrl = picked.BaseUrl;
                if (!string.IsNullOrWhiteSpace(picked.DefaultModel))
                {
                    modelCombo.Text = picked.DefaultModel;
                    translate.EndpointModel = picked.DefaultModel;
                }
                ActivateEndpointEngine();
                save();
            }
            else
            {
                ActivateEndpointEngine();
                if (!isAdvancedExpanded)
                {
                    isAdvancedExpanded = true;
                    UpdateAdvancedVisual();
                }
                save();
                baseUrlBox.Focus();
                baseUrlBox.SelectAll();
            }
            RefreshModelItems(picked);
            RefreshPresetContext(picked);
            SetStatus(string.Empty, "Rs.TextMuted");
        };

        baseUrlBox.LostKeyboardFocus += (_, _) => CommitBaseUrl();
        baseUrlBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitBaseUrl(); };

        modelCombo.LostKeyboardFocus += (_, _) => CommitModel();
        modelCombo.SelectionChanged += (_, _) =>
        {
            if (modelCombo.SelectedItem is not string pickedModel || string.Equals(pickedModel, translate.EndpointModel, StringComparison.Ordinal)) return;
            EnsurePresetDefaultsIfEmpty();
            modelCombo.Text = pickedModel;
            translate.EndpointModel = pickedModel;
            save();
        };
        modelCombo.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitModel(); };

        secretBox.LostKeyboardFocus += (_, _) => CommitSecret();
        secretBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitSecret(); };
        getKeyBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(matchedPreset.ApiKeyUrl))
                ShellOpen.OpenUrl(matchedPreset.ApiKeyUrl);
        };

        async Task FetchModelsAsync(bool pickFirstUnlessListed)
        {
            var url = translate.EndpointBaseUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                SetStatus(L10n.T("translate.endpointMissing"), "Rs.Danger");
                return;
            }
            if (matchedPreset.IsAccountOAuth && !SettingsTranslateOAuth.IsSignedIn(matchedPreset))
            {
                SetStatus(L10n.T("settings.tr.oauthAccountHint"), "Rs.TextMuted");
                return;
            }
            fetchModelsBtn.IsEnabled = false;
            SetStatus(L10n.T("settings.tr.fetchingModels"), "Rs.TextMuted");
            try
            {
                var models = await TranslationService.DiscoverModelsAsync(url);
                discoveredModels.Clear();
                discoveredModels.AddRange(models);
                RefreshModelItems(matchedPreset);
                if (models.Count > 0)
                {
                    var current = (modelCombo.Text ?? string.Empty).Trim();
                    var listed = models.Contains(current, StringComparer.OrdinalIgnoreCase);
                    if (current.Length == 0 || (pickFirstUnlessListed && !listed))
                    {
                        modelCombo.Text = models[0];
                        translate.EndpointModel = models[0];
                        save();
                    }
                    SetStatus(string.Format(L10n.T("settings.tr.modelsFetched"), models.Count), "Rs.Success");
                }
                else SetStatus(L10n.T("settings.tr.modelsEmpty"), "Rs.TextMuted");
            }
            catch (Exception ex)
            {
                SetStatus(string.Format(L10n.T("settings.tr.modelsFailed"), ex.Message), "Rs.Danger");
            }
            finally { fetchModelsBtn.IsEnabled = true; }
        }

        fetchModelsBtn.Click += async (_, _) =>
        {
            CommitBaseUrl();
            CommitSecret();
            if (EnsurePresetDefaultsIfEmpty()) save();
            await FetchModelsAsync(pickFirstUnlessListed: false);
        };

        void OnOAuthSignedIn(TranslationProviderPreset preset, OAuthCompletionResult result)
        {
            TranslationService.ApiKey = result.StoredValue;
            secretBox.Password = MaskValue;
            lastSavedSecret = MaskValue;
            baseUrlBox.Text = preset.BaseUrl;
            translate.EndpointBaseUrl = preset.BaseUrl;
            ActivateEndpointEngine();
            save();
            RefreshPresetContext(preset);
            SetStatus(L10n.T(preset.IsAccountOAuth ? "settings.tr.oauthAccountSuccess" : "settings.tr.oauthKeySuccess"), "Rs.Success");
            _ = FetchModelsAsync(pickFirstUnlessListed: preset.IsAccountOAuth);
        }

        void ApplyLivePreset(TranslationProviderPreset preset, IReadOnlyList<string> models, bool activate)
        {
            oauth?.Cancel();
            matchedPreset = preset;
            suppressPresetChange = true;
            if (presetItems.TryGetValue(preset.Id, out var item)) presetCombo.SelectedItem = item;
            suppressPresetChange = false;
            baseUrlBox.Text = preset.BaseUrl;
            translate.EndpointBaseUrl = preset.BaseUrl;
            discoveredModels.Clear();
            discoveredModels.AddRange(models);
            RefreshModelItems(preset);
            var current = (modelCombo.Text ?? string.Empty).Trim();
            var model = models.Count == 0 ? preset.DefaultModel
                : models.Contains(current, StringComparer.OrdinalIgnoreCase) ? current : models[0];
            modelCombo.Text = model;
            translate.EndpointModel = model;
            RefreshPresetContext(preset);
            if (activate) ActivateEndpointEngine();
            save();
            UpdateLlmVisibility();
        }

        void OnLocalProbed(IReadOnlyList<LocalServerProbeResult> probes)
        {
            SettingsTranslateLocalLive.MarkPresetItems(presetItems, probes);
            var preferred = TranslationProviderCatalog.SelectPreferredLiveLocalPreset(probes);
            live!.Show(preferred);
            if (preferred is { } hit && string.IsNullOrWhiteSpace(translate.EndpointBaseUrl))
            {
                ApplyLivePreset(hit.Preset, hit.Models, activate: false);
                return;
            }
            if (probes.FirstOrDefault(p => p.IsOnline && p.PresetId.Equals(matchedPreset.Id, StringComparison.OrdinalIgnoreCase)) is { Models.Count: > 0 } current)
            {
                discoveredModels.Clear();
                discoveredModels.AddRange(current.Models);
                RefreshModelItems(matchedPreset);
            }
            UpdateLlmVisibility();
        }

        async Task ProbeLocalServersAsync(CancellationToken token)
        {
            var probes = await SettingsTranslateLocalLive.ProbeAllAsync(token);
            if (!token.IsCancellationRequested) OnLocalProbed(probes);
        }

        testBtn.Click += async (_, _) =>
        {
            CommitBaseUrl();
            CommitModel();
            CommitSecret();
            if (EnsurePresetDefaultsIfEmpty()) save();
            if (string.IsNullOrWhiteSpace(translate.EndpointBaseUrl) || string.IsNullOrWhiteSpace(translate.EndpointModel))
            {
                SetStatus(L10n.T("translate.endpointMissing"), "Rs.Danger");
                return;
            }
            testBtn.IsEnabled = false;
            SetStatus(L10n.T("settings.tr.testingConnection"), "Rs.TextMuted");
            try
            {
                var (primary, _) = TranslationText.ResolveLanguagePair(translate.PrimaryLanguage, translate.SecondaryLanguage, L10n.IsChinese);
                var (sample, elapsedMs) = await TranslationService.TestEndpointAsync(translate.EndpointBaseUrl, translate.EndpointModel, null, primary);
                var cleanSample = sample.Replace("\r", " ").Replace("\n", " ").Trim();
                if (cleanSample.Length > 36) cleanSample = cleanSample[..36] + "…";
                SetStatus(string.Format(L10n.T("settings.tr.testSuccess"), elapsedMs, cleanSample), "Rs.Success");
            }
            catch (Exception ex)
            {
                SetStatus(string.Format(L10n.T("settings.tr.testFailed"), ex.Message), "Rs.Danger");
            }
            finally { testBtn.IsEnabled = true; }
        };

        oauth = new SettingsTranslateOAuth(() => matchedPreset, OnOAuthSignedIn, SetStatus);
        live = new SettingsTranslateLocalLive((preset, models) => ApplyLivePreset(preset, models, activate: true));
        keyRight.Children.Add(oauth.KeyActions);
        keyRight.Children.Add(getKeyBtn);
        llmSection.Children.Insert(2, oauth.AccountBlock);

        card.Loaded += (_, _) =>
        {
            probeCts?.Cancel();
            probeCts = new CancellationTokenSource();
            _ = ProbeLocalServersAsync(probeCts.Token);
        };
        card.Unloaded += (_, _) =>
        {
            probeCts?.Cancel();
            oauth?.Cancel();
        };

        RefreshModelItems(matchedPreset);
        RefreshPresetContext(matchedPreset);
        SyncEngineControls();
        UpdateLlmVisibility();
        UpdateAdvancedVisual();

        card.Child = new StackPanel { Children = { pairRow, MakeDivider(), engineRow, live.View, llmSection, MakeDivider(), advancedToggleRow, advancedBody } };
        return card;
    }

    private static Grid BuildLanguagePairRow(RockshotConfig.TranslateSection translate, Action save)
    {
        var followLabel = L10n.T(L10n.IsChinese ? "settings.tr.primaryFollowZh" : "settings.tr.primaryFollowEn");
        (string, string)[] primaryOptions = [("system", followLabel), .. TranslationLanguage.All.Select(l => (l.Code, l.NativeName))];
        (string, string)[] secondaryOptions = [.. TranslationLanguage.All.Select(l => (l.Code, l.NativeName))];

        var currentPrimary = translate.PrimaryLanguage.Equals("system", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(translate.PrimaryLanguage)
            ? "system"
            : TranslationText.GoogleCode(translate.PrimaryLanguage);
        var (_, resolvedSecondary) = TranslationText.ResolveLanguagePair(translate.PrimaryLanguage, translate.SecondaryLanguage, L10n.IsChinese);
        var currentSecondary = string.IsNullOrWhiteSpace(translate.SecondaryLanguage)
            ? resolvedSecondary
            : TranslationText.GoogleCode(translate.SecondaryLanguage);

        var hintBlock = new TextBlock { FontSize = 12, Foreground = Palette.Brush("Rs.TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };

        void RefreshPairHint()
        {
            var (p, s) = TranslationText.ResolveLanguagePair(translate.PrimaryLanguage, translate.SecondaryLanguage, L10n.IsChinese);
            hintBlock.Text = p.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) && s.Equals("en", StringComparison.OrdinalIgnoreCase)
                ? L10n.T("settings.tr.pairHintDefault")
                : string.Format(L10n.T("settings.tr.pairHintCustom"), TranslationLanguage.Find(p).NativeName, TranslationLanguage.Find(s).NativeName);
        }

        var primaryCombo = MakeLanguageCombo(primaryOptions, currentPrimary, 128);
        var secondaryCombo = MakeLanguageCombo(secondaryOptions, currentSecondary, 116);
        var suppressPairSync = false;

        void SyncResolvedSecondaryIfColliding()
        {
            var (p, s) = TranslationText.ResolveLanguagePair(translate.PrimaryLanguage, translate.SecondaryLanguage, L10n.IsChinese);
            if (secondaryCombo.SelectedItem is ComboBoxItem { Tag: string pickedSec } && !pickedSec.Equals(p, StringComparison.OrdinalIgnoreCase))
                return;
            suppressPairSync = true;
            translate.SecondaryLanguage = s;
            if (secondaryCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s) is { } match)
                secondaryCombo.SelectedItem = match;
            suppressPairSync = false;
        }

        primaryCombo.SelectionChanged += (_, _) =>
        {
            if (suppressPairSync || primaryCombo.SelectedItem is not ComboBoxItem { Tag: string v }) return;
            translate.PrimaryLanguage = v;
            SyncResolvedSecondaryIfColliding();
            RefreshPairHint();
            save();
        };
        secondaryCombo.SelectionChanged += (_, _) =>
        {
            if (suppressPairSync || secondaryCombo.SelectedItem is not ComboBoxItem { Tag: string v }) return;
            translate.SecondaryLanguage = v;
            SyncResolvedSecondaryIfColliding();
            RefreshPairHint();
            save();
        };

        RefreshPairHint();
        var swapGlyph = new TextBlock { Text = "⇄", FontSize = 14, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var inlinePair = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { primaryCombo, swapGlyph, secondaryCombo } };
        return BuildRow(L10n.T("settings.tr.pair"), null, inlinePair, hintBlock, centerControl: true);
    }

    private static ComboBox MakeLanguageCombo((string Value, string Label)[] options, string current, double minWidth)
    {
        var combo = new ComboBox { MinWidth = minWidth };
        foreach (var (val, label) in options) combo.Items.Add(new ComboBoxItem { Content = label, Tag = val });
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? combo.Items[0];
        return combo;
    }

    private static void PopulatePresetItems(ComboBox combo, Dictionary<string, ComboBoxItem> map, string selectedId)
    {
        var chinese = L10n.IsChinese;
        ComboBoxItem? targetSelection = null;

        foreach (var (section, presets) in TranslationProviderCatalog.PickerSections())
        {
            var sectionTitle = section switch
            {
                TranslationPickerSection.Recommended => L10n.T("settings.tr.group.recommended"),
                TranslationPickerSection.Account => L10n.T("settings.tr.group.account"),
                TranslationPickerSection.Relay => L10n.T("settings.tr.group.relay"),
                TranslationPickerSection.Local => L10n.T("settings.tr.group.local"),
                TranslationPickerSection.MoreProviders => L10n.T("settings.tr.group.moreProviders"),
                _ => L10n.T("settings.tr.group.custom"),
            };
            combo.Items.Add(new ComboBoxItem { Content = $"── {sectionTitle} ──", IsEnabled = false, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush("Rs.TextMuted") });

            foreach (var preset in presets)
            {
                var item = new ComboBoxItem { Content = preset.DisplayName(chinese), Tag = preset.Id };
                map[preset.Id] = item;
                combo.Items.Add(item);
                if (preset.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase))
                    targetSelection = item;
            }
        }

        if (targetSelection is not null) combo.SelectedItem = targetSelection;
    }

    private static FrameworkElement BuildParallelServicesRow(
        RockshotConfig.TranslateSection translate,
        Dictionary<TranslationEngine, CheckBox> boxes,
        Action onChanged)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = L10n.T("settings.tr.services"), FontSize = 13 });
        stack.Children.Add(new TextBlock
        {
            Text = L10n.T("settings.tr.servicesHint"), FontSize = 12, Foreground = Palette.Brush("Rs.TextMuted"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 8),
        });

        var checksWrap = new WrapPanel();
        var active = TranslationText.ResolveEnabledEngines(translate.EnabledEngines, translate.SelectedEngine).ToHashSet();
        foreach (var (engine, labelKey) in new (TranslationEngine, string)[]
        {
            (TranslationEngine.FreeGoogle, "settings.tr.check.google"),
            (TranslationEngine.FreeBilibili, "settings.tr.check.bilibili"),
            (TranslationEngine.Endpoint, "settings.tr.check.endpoint"),
        })
        {
            var cb = new CheckBox { Content = L10n.T(labelKey), IsChecked = active.Contains(engine), Margin = new Thickness(0, 2, 18, 2), VerticalContentAlignment = VerticalAlignment.Center };
            boxes[engine] = cb;
            cb.Click += (_, _) =>
            {
                if (boxes.Values.All(b => b.IsChecked != true)) { cb.IsChecked = true; return; }
                onChanged();
            };
            checksWrap.Children.Add(cb);
        }

        stack.Children.Add(checksWrap);
        return new Grid { Margin = new Thickness(16, 12, 16, 12), Children = { stack } };
    }

    private static FrameworkElement BuildDisclosureHeaderRow(TextBlock chevron, string title, TextBlock rightSummary, Action onToggle)
    {
        var dock = new DockPanel();
        DockPanel.SetDock(rightSummary, Dock.Right);
        dock.Children.Add(rightSummary);
        dock.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                chevron,
                new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center },
            },
        });

        var btn = MakeQuietButton(dock, new Thickness(10, 8, 10, 8), onToggle);
        btn.Margin = new Thickness(6, 4, 6, 4);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return btn;
    }

    internal static Button MakeQuietButton(UIElement content, Thickness padding, Action onClick)
    {
        var template = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border), "Bd");
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        bd.SetValue(Border.PaddingProperty, padding);
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);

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

        var btn = new Button { Content = content, Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Left, Template = template };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    internal static Border MakeDivider() => new() { Height = 1, Background = Palette.Brush("Rs.Stroke") };

    internal static Grid BuildRow(string title, string? hint, FrameworkElement control, FrameworkElement? below = null, bool centerControl = false)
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
        control.VerticalAlignment = centerControl ? VerticalAlignment.Center : VerticalAlignment.Top;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }
}
