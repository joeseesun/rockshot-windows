/**
 * [INPUT]: 依赖 Translate/TranslationOAuthService（环回监听 + PKCE 交换）、Translate/TranslationService.ApiKey、
 *          Settings/SettingsTranslateControls（BuildRow、MakeDivider）、Theme/Palette、Infrastructure/L10n、
 *          Rockshot.Core.Translate（TranslationProviderPreset、TranslationOAuthProtocol、OAuthCompletionResult）
 * [OUTPUT]: SettingsTranslateOAuth（KeyActions：密钥框旁「一键网页授权 / 取消」；AccountBlock：账号登录行
 *           「已登录：email · plan / 浏览器一键登录 / 重新登录 / 取消」；Refresh 按预设切换显隐；Cancel 终止进行中的授权）
 * [POS]: 截图翻译卡片的浏览器授权控件。持有唯一一个进行中的授权 CancellationTokenSource，
 *        宿主在切换预设与 Unloaded 时调用 Cancel，保证 1455 / 临时端口随之释放。成功结果交回宿主落库与激活。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.App.Translate;
using Rockshot.Core.Translate;

namespace Rockshot.App.Settings;

internal sealed class SettingsTranslateOAuth
{
    private readonly Func<TranslationProviderPreset> currentPreset;
    private readonly Action<TranslationProviderPreset, OAuthCompletionResult> onSignedIn;
    private readonly Action<string, string> setStatus;
    private readonly Button webAuthBtn = MakeButton(L10n.T("settings.tr.oauthWebAuth"));
    private readonly Button keyCancelBtn = MakeButton(L10n.T("settings.tr.oauthCancel"));
    private readonly Button accountLoginBtn = MakeButton(L10n.T("settings.tr.oauthAccountLogin"));
    private readonly Button accountCancelBtn = MakeButton(L10n.T("settings.tr.oauthCancel"));
    private readonly TextBlock accountBadge = new()
    {
        FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush("Rs.Success"),
        Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap,
    };
    private CancellationTokenSource? inFlight;

    public SettingsTranslateOAuth(
        Func<TranslationProviderPreset> currentPreset,
        Action<TranslationProviderPreset, OAuthCompletionResult> onSignedIn,
        Action<string, string> setStatus)
    {
        this.currentPreset = currentPreset;
        this.onSignedIn = onSignedIn;
        this.setStatus = setStatus;

        KeyActions = new StackPanel { Orientation = Orientation.Horizontal, Children = { webAuthBtn, keyCancelBtn } };
        var accountRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { accountLoginBtn, accountCancelBtn } };
        AccountBlock = new StackPanel
        {
            Children =
            {
                SettingsTranslateControls.MakeDivider(),
                SettingsTranslateControls.BuildRow(L10n.T("settings.tr.oauthAccountRow"), L10n.T("settings.tr.oauthAccountHint"), accountRight, accountBadge),
            },
        };

        webAuthBtn.Click += async (_, _) => await SignInAsync();
        accountLoginBtn.Click += async (_, _) => await SignInAsync();
        keyCancelBtn.Click += (_, _) => Cancel();
        accountCancelBtn.Click += (_, _) => Cancel();
    }

    public FrameworkElement KeyActions { get; }
    public FrameworkElement AccountBlock { get; }

    public static bool IsSignedIn(TranslationProviderPreset preset) =>
        AccountFor(preset) is not null;

    public void Refresh(TranslationProviderPreset preset)
    {
        var waiting = inFlight is not null;
        KeyActions.Visibility = preset.IsApiKeyOAuth ? Visibility.Visible : Visibility.Collapsed;
        AccountBlock.Visibility = preset.IsAccountOAuth ? Visibility.Visible : Visibility.Collapsed;
        webAuthBtn.Visibility = accountLoginBtn.Visibility = waiting ? Visibility.Collapsed : Visibility.Visible;
        keyCancelBtn.Visibility = accountCancelBtn.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;

        var account = AccountFor(preset);
        accountLoginBtn.Content = L10n.T(account is null ? "settings.tr.oauthAccountLogin" : "settings.tr.oauthReLogin");
        accountBadge.Text = account is null
            ? string.Empty
            : string.IsNullOrWhiteSpace(account.Label)
                ? L10n.T("settings.tr.oauthSignedInReady")
                : string.Format(L10n.T("settings.tr.oauthSignedInAs"), account.Label);
        accountBadge.Visibility = account is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void Cancel() => inFlight?.Cancel();

    private async Task SignInAsync()
    {
        var preset = currentPreset();
        if (!preset.SupportsOAuth || inFlight is not null) return;

        var cts = new CancellationTokenSource();
        inFlight = cts;
        Refresh(preset);
        setStatus(L10n.T("settings.tr.oauthWaiting"), "Rs.TextMuted");
        try
        {
            var result = await TranslationOAuthService.SignInWithBrowserAsync(preset.OAuthFlow, cts.Token);
            if (!cts.IsCancellationRequested) onSignedIn(preset, result);
        }
        catch (OperationCanceledException)
        {
            setStatus(string.Empty, "Rs.TextMuted");
        }
        catch (Exception ex)
        {
            Log.Warn($"OAuth sign-in failed flow={preset.OAuthFlow}: {ex.Message}");
            setStatus(ex.Message, "Rs.Danger");
        }
        finally
        {
            if (ReferenceEquals(inFlight, cts)) inFlight = null;
            cts.Dispose();
            Refresh(currentPreset());
        }
    }

    private static OAuthAccountCredentials? AccountFor(TranslationProviderPreset preset) =>
        TranslationOAuthProtocol.ExpectedAccountKind(preset.OAuthFlow) is { } kind
        && TranslationOAuthProtocol.TryDecodeCredentials(TranslationService.ApiKey) is { } creds
        && creds.Kind == kind
            ? creds
            : null;

    private static Button MakeButton(string text) =>
        new() { Content = text, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0) };
}
