/**
 * [INPUT]: 依赖 System.Net.Http、Windows.Security.Credentials.PasswordVault（API Key）、Rockshot.Core.Translate.TranslationText、
 *          Rockshot.Core.Config.TranslateSection、Infrastructure/Log
 * [OUTPUT]: TranslationService（TranslateAsync 按配置的引擎翻译；ApiKey 读写凭据管理器）
 * [POS]: 截图翻译的网络层，全应用唯一的翻译出口。三种引擎：
 *        免费 Google（直连 gtx，失败自动改走 elon.qiaomu.ai 中转，与 mac 同）、Bilibili Index-Translate（免 Key）、
 *        自定义 OpenAI 兼容接口（Key 存在 Windows 凭据管理器，不落配置文件）。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Config;
using Rockshot.Core.Translate;
using Windows.Security.Credentials;

namespace Rockshot.App.Translate;

internal static class TranslationService
{
    private const string VaultResource = "Rockshot.Translate.Endpoint";
    private const string VaultUser = "api_key";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    static TranslationService() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Rockshot-Windows");

    public static async Task<string> TranslateAsync(string text, string target, RockshotConfig.TranslateSection options, CancellationToken token = default)
    {
        var engine = TranslationText.ParseEngine(options.SelectedEngine);
        Log.Info($"Translate engine={engine} target={target} chars={text.Length}");
        return engine switch
        {
            TranslationEngine.FreeBilibili => await ChatAsync(TranslationText.BilibiliBaseUrl, TranslationText.BilibiliModel, null, text, target, token),
            TranslationEngine.Endpoint => await ChatAsync(options.EndpointBaseUrl, options.EndpointModel, ApiKey, text, target, token),
            _ => await GoogleAsync(text, target, token),
        };
    }

    // ============================================================
    // MARK: - Free Google
    // ============================================================

    /// <summary>先整块直连；直连失败就把全文按 280 字切小块走中转。</summary>
    private static async Task<string> GoogleAsync(string text, string target, CancellationToken token)
    {
        var tl = TranslationText.GoogleCode(target);
        var output = new StringBuilder();
        foreach (var chunk in TranslationText.Chunk(text, TranslationText.DirectChunkLimit))
        {
            string? piece = null;
            try
            {
                var url = $"{TranslationText.GoogleEndpoint}?client=gtx&sl=auto&dt=t&tl={Uri.EscapeDataString(tl)}";
                using var body = new FormUrlEncodedContent([new("q", chunk)]);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                using var response = await Http.PostAsync(url, body, cts.Token);
                if (response.IsSuccessStatusCode) piece = TranslationText.ParseGtx(await response.Content.ReadAsStringAsync(cts.Token));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
            {
                Log.Warn($"Google direct failed: {e.Message}");
            }
            piece ??= await RelayAsync(chunk, tl, token);
            if (output.Length > 0) output.Append('\n');
            output.Append(piece);
        }
        return output.ToString();
    }

    private static async Task<string> RelayAsync(string chunk, string tl, CancellationToken token)
    {
        var output = new StringBuilder();
        foreach (var small in TranslationText.Chunk(chunk, TranslationText.RelayChunkLimit))
        {
            var url = $"{TranslationText.RelayEndpoint}?tl={Uri.EscapeDataString(tl)}&q={Uri.EscapeDataString(small)}";
            var json = await Http.GetStringAsync(url, token);
            var piece = TranslationText.ParseGtx(json) ?? throw new InvalidOperationException("relay returned no translation");
            if (output.Length > 0) output.Append('\n');
            output.Append(piece);
        }
        return output.ToString();
    }

    // ============================================================
    // MARK: - OpenAI compatible
    // ============================================================

    private static async Task<string> ChatAsync(string baseUrl, string model, string? apiKey, string text, string target, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException(L10n.T("translate.endpointMissing"));
        using var request = new HttpRequestMessage(HttpMethod.Post, TranslationText.ChatUrl(baseUrl))
        {
            Content = new StringContent(TranslationText.ChatRequest(model, TranslationText.Prompt(text, target)), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(apiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await Http.SendAsync(request, token);
        var json = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
        return TranslationText.ParseChat(json) ?? throw new InvalidOperationException("empty translation");
    }

    // ============================================================
    // MARK: - API key
    // ============================================================

    /// <summary>自定义接口的 Key。读不到时为 null；设为空串即删除。</summary>
    public static string? ApiKey
    {
        get
        {
            try
            {
                var credential = new PasswordVault().Retrieve(VaultResource, VaultUser);
                credential.RetrievePassword();
                return credential.Password;
            }
            catch (Exception) { return null; }
        }
        set
        {
            var vault = new PasswordVault();
            try { vault.Remove(vault.Retrieve(VaultResource, VaultUser)); } catch (Exception) { }
            if (!string.IsNullOrEmpty(value)) vault.Add(new PasswordCredential(VaultResource, VaultUser, value));
        }
    }
}
