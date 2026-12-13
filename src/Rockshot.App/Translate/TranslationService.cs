/**
 * [INPUT]: 依赖 System.Net.Http、Windows.Security.Credentials.PasswordVault（API Key）、
 *          Rockshot.Core.Translate（TranslationText、TranslationProviderCatalog、TranslationOAuthProtocol、TranslationResultCache）、
 *          Rockshot.Core.Config.TranslateSection、Translate/TranslationOAuthService、Infrastructure/Log 与 L10n
 * [OUTPUT]: TranslationService（TranslateWithEngineAsync 多服务并发与 64 条 LRU 缓存；TranslateAsync 主引擎快捷入口；
 *           DiscoverModelsAsync 支持 OpenAI / Anthropic / Gemini / Ollama 与 OAuth 账号模型拉取；
 *           ProbeLocalServerAsync 1.2s 本机服务并发存活探测；TestEndpointAsync 接口连通性实测；ApiKey 读写凭据管理器）
 * [POS]: 截图翻译的网络层，全应用唯一的翻译与模型探测出口。支持 Google gtx（失败自动改走 elon.qiaomu.ai 中转）、
 *        Bilibili Index-Translate 35B（免 Key）、OpenAI 兼容 Chat Completions、Anthropic 原生 Messages 与 Codex / ChatGPT OAuth Responses SSE 协议。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Diagnostics;
using System.Net;
using System.Net.Http;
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
    private static readonly string OpenCodeSessionId = Guid.NewGuid().ToString("D");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static TranslationResultCache Cache { get; } = new(TranslationResultCache.DefaultCapacity);

    static TranslationService() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Rockshot-Windows");

    public static Task<string> TranslateAsync(string text, string target, RockshotConfig.TranslateSection options, CancellationToken token = default) =>
        TranslateWithEngineAsync(TranslationText.ParseEngine(options.SelectedEngine), text, target, options, null, null, token);

    public static async Task<string> TranslateWithEngineAsync(
        TranslationEngine engine,
        string text,
        string target,
        RockshotConfig.TranslateSection options,
        string? sourceCode = null,
        string? sourceAppName = null,
        CancellationToken token = default)
    {
        var sl = string.IsNullOrWhiteSpace(sourceCode) || sourceCode.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? "auto"
            : TranslationText.GoogleCode(sourceCode);
        var tl = TranslationText.GoogleCode(target);
        var cacheKey = engine == TranslationEngine.Endpoint
            ? $"endpoint:{options.EndpointBaseUrl.Trim()}:{options.EndpointModel.Trim()}"
            : TranslationText.EngineKey(engine);

        if (Cache.TryGet(text, cacheKey, sl, tl, out var cached))
            return cached;

        Log.Info($"Translate engine={engine} sl={sl} tl={tl} chars={text.Length}");
        var result = engine switch
        {
            TranslationEngine.FreeBilibili => await ChatAsync(
                TranslationText.BilibiliBaseUrl, TranslationText.BilibiliModel, null, text, target, sl, sourceAppName, token),
            TranslationEngine.Endpoint => await ChatAsync(
                options.EndpointBaseUrl, options.EndpointModel, ResolveStoredKeyForEndpoint(options.EndpointBaseUrl), text, target, sl, sourceAppName, token),
            _ => await GoogleAsync(text, sl, tl, token),
        };

        Cache.Set(text, cacheKey, sl, tl, result);
        return result;
    }

    public static Task<IReadOnlyList<string>> DiscoverModelsAsync(
        string baseUrl,
        string? apiKeyOverride = null,
        CancellationToken token = default) =>
        DiscoverModelsInternalAsync(baseUrl, apiKeyOverride, useVaultKey: true, token);

    private static async Task<IReadOnlyList<string>> DiscoverModelsInternalAsync(
        string baseUrl,
        string? apiKeyOverride,
        bool useVaultKey,
        CancellationToken token)
    {
        var storedKey = !string.IsNullOrWhiteSpace(apiKeyOverride)
            ? apiKeyOverride
            : (useVaultKey ? ResolveStoredKeyForEndpoint(baseUrl) : null);

        if (ShouldUseOAuthAccountTransport(baseUrl, storedKey))
            return await DiscoverOAuthAccountModelsAsync(storedKey!, token);

        var urls = TranslationText.ModelsDiscoveryUrls(baseUrl);
        if (urls.Count == 0)
            throw new InvalidOperationException(L10n.T("translate.endpointMissing"));

        var protocol = TranslationText.DetectProtocol(baseUrl);
        var headers = TranslationProviderCatalog.BuildEndpointHeaders(baseUrl, protocol, storedKey, OpenCodeSessionId);

        Exception? lastError = null;
        foreach (var url in urls)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                ApplyHeaders(req, headers);
                using var resp = await Http.SendAsync(req, cts.Token);
                var json = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    lastError = new InvalidOperationException($"HTTP {(int)resp.StatusCode}");
                    continue;
                }
                var models = TranslationText.ParseDiscoveredModels(json);
                if (models.Count > 0)
                    return models;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException && !token.IsCancellationRequested)
            {
                lastError = e;
            }
        }

        if (lastError is not null)
            throw lastError;
        return [];
    }

    public static async Task<(bool Alive, IReadOnlyList<string> Models)> ProbeLocalServerAsync(
        string baseUrl,
        CancellationToken token = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromMilliseconds(1200));
            var models = await DiscoverModelsInternalAsync(baseUrl, apiKeyOverride: null, useVaultKey: false, cts.Token);
            return (true, models);
        }
        catch (Exception)
        {
            return (false, []);
        }
    }

    public static async Task<(string Sample, long ElapsedMs)> TestEndpointAsync(
        string baseUrl,
        string model,
        string? apiKeyOverride,
        string targetLangCode,
        CancellationToken token = default)
    {
        var effectiveKey = !string.IsNullOrWhiteSpace(apiKeyOverride) ? apiKeyOverride : ResolveStoredKeyForEndpoint(baseUrl);
        var sw = Stopwatch.StartNew();
        var sample = await ChatAsync(baseUrl, model, effectiveKey, "Hello world", targetLangCode, "en", null, token);
        sw.Stop();
        return (sample, sw.ElapsedMilliseconds);
    }

    public static async Task<byte[]> DownloadGoogleTtsMp3Async(string chunk, string langCode, CancellationToken token)
    {
        var url = TranslationText.GoogleTtsUrl(chunk, langCode);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        using var resp = await Http.GetAsync(url, cts.Token);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(cts.Token);
    }

    private static async Task<string> GoogleAsync(string text, string sl, string tl, CancellationToken token)
    {
        var output = new StringBuilder();
        foreach (var chunk in TranslationText.Chunk(text, TranslationText.DirectChunkLimit))
        {
            string? piece = null;
            try
            {
                var url = $"{TranslationText.GoogleEndpoint}?client=gtx&sl={Uri.EscapeDataString(sl)}&dt=t&tl={Uri.EscapeDataString(tl)}";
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
            piece ??= await RelayAsync(chunk, sl, tl, token);
            if (output.Length > 0) output.Append('\n');
            output.Append(piece);
        }
        return output.ToString();
    }

    private static async Task<string> RelayAsync(string chunk, string sl, string tl, CancellationToken token)
    {
        var output = new StringBuilder();
        var slQuery = sl == "auto" ? string.Empty : $"&sl={Uri.EscapeDataString(sl)}";
        foreach (var small in TranslationText.Chunk(chunk, TranslationText.RelayChunkLimit))
        {
            var url = $"{TranslationText.RelayEndpoint}?tl={Uri.EscapeDataString(tl)}{slQuery}&q={Uri.EscapeDataString(small)}";
            var json = await Http.GetStringAsync(url, token);
            var piece = TranslationText.ParseGtx(json) ?? throw new InvalidOperationException("relay returned no translation");
            if (output.Length > 0) output.Append('\n');
            output.Append(piece);
        }
        return output.ToString();
    }

    private static async Task<string> ChatAsync(
        string baseUrl,
        string model,
        string? apiKey,
        string text,
        string target,
        string? sourceCode,
        string? sourceAppName,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException(L10n.T("translate.endpointMissing"));

        if (ShouldUseOAuthAccountTransport(baseUrl, apiKey))
            return await ChatWithOAuthAccountAsync(model, apiKey!, text, target, sourceCode, sourceAppName, token);

        var output = new StringBuilder();
        var instructions = TranslationText.SystemInstructions(target, sourceAppName, sourceCode);
        foreach (var chunk in TranslationText.Chunk(text, TranslationText.LlmChunkLimit))
        {
            var userMessage = TranslationText.UserMessage(chunk);
            var primarySpec = TranslationProviderCatalog.BuildChatEndpointRequest(
                baseUrl, model, instructions, userMessage, apiKey, OpenCodeSessionId);
            var rawPiece = await SendChatSpecAsync(primarySpec, token);
            var piece = TranslationText.StripWrapperTags(rawPiece);

            if (TranslationText.IsPromptLeak(piece, chunk))
            {
                Log.Warn("Custom translation endpoint leaked prompt; retrying with minimal direct prompt");
                var retryPrompt = TranslationText.MinimalDirectPrompt(chunk, target);
                var retrySpec = TranslationProviderCatalog.BuildChatEndpointRequest(
                    baseUrl, model, retryPrompt, apiKey, OpenCodeSessionId);
                var retriedRaw = await SendChatSpecAsync(retrySpec, token);
                piece = TranslationText.StripWrapperTags(retriedRaw);
                if (TranslationText.IsPromptLeak(piece, chunk))
                    throw new InvalidOperationException(L10n.T("translate.promptLeakFailed"));
            }

            if (string.IsNullOrWhiteSpace(piece))
                throw new InvalidOperationException("empty translation");

            if (output.Length > 0) output.Append('\n');
            output.Append(piece);
        }
        return output.ToString();
    }

    private static async Task<string> SendChatSpecAsync(TranslationEndpointRequestSpec spec, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, spec.Url)
        {
            Content = new StringContent(spec.BodyJson, Encoding.UTF8, "application/json"),
        };
        ApplyHeaders(request, spec.Headers);

        using var response = await Http.SendAsync(request, token);
        var json = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");

        var piece = spec.Protocol == TranslationEndpointProtocol.AnthropicMessages
            ? TranslationText.ParseAnthropic(json)
            : TranslationText.ParseChat(json);
        if (string.IsNullOrWhiteSpace(piece))
            throw new InvalidOperationException("empty translation");
        return piece;
    }

    private static async Task<IReadOnlyList<string>> DiscoverOAuthAccountModelsAsync(string storedKey, CancellationToken token)
    {
        var credentials = await TranslationOAuthService.GetFreshAccountCredentialsAsync(storedKey, token);
        var spec = TranslationOAuthProtocol.BuildAccountModelsRequest(credentials);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var req = new HttpRequestMessage(HttpMethod.Get, spec.Url);
        ApplyHeaders(req, spec.Headers);

        using var resp = await Http.SendAsync(req, cts.Token);
        var json = await resp.Content.ReadAsStringAsync(cts.Token);
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException(L10n.T("translate.oauthExpired"));
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}");

        return TranslationOAuthProtocol.ParseAccountModels(json);
    }

    private static async Task<string> ChatWithOAuthAccountAsync(
        string model,
        string storedKey,
        string text,
        string target,
        string? sourceCode,
        string? sourceAppName,
        CancellationToken token)
    {
        var credentials = await TranslationOAuthService.GetFreshAccountCredentialsAsync(storedKey, token);
        var instructions = TranslationText.SystemInstructions(target, sourceAppName, sourceCode);
        var output = new StringBuilder();

        foreach (var chunk in TranslationText.Chunk(text, TranslationText.LlmChunkLimit))
        {
            var userMessage = TranslationText.UserMessage(chunk);
            var rawPiece = await SendOAuthResponsesAsync(credentials, model, instructions, userMessage, token);
            var piece = TranslationText.StripWrapperTags(rawPiece);

            if (TranslationText.IsPromptLeak(piece, chunk))
            {
                Log.Warn("OAuth translation endpoint leaked prompt; retrying with minimal direct prompt");
                var retryPrompt = TranslationText.MinimalDirectPrompt(chunk, target);
                var retriedRaw = await SendOAuthResponsesAsync(credentials, model, "Translate accurately. Output only the translation.", retryPrompt, token);
                piece = TranslationText.StripWrapperTags(retriedRaw);
                if (TranslationText.IsPromptLeak(piece, chunk))
                    throw new InvalidOperationException(L10n.T("translate.promptLeakFailed"));
            }

            if (string.IsNullOrWhiteSpace(piece))
                throw new InvalidOperationException("empty translation");

            if (output.Length > 0) output.Append('\n');
            output.Append(piece);
        }

        return output.ToString();
    }

    private static async Task<string> SendOAuthResponsesAsync(
        OAuthAccountCredentials credentials,
        string model,
        string instructions,
        string input,
        CancellationToken token)
    {
        var spec = TranslationOAuthProtocol.BuildResponsesRequest(credentials, model, instructions, input);
        using var request = new HttpRequestMessage(HttpMethod.Post, spec.Url)
        {
            Content = new StringContent(spec.BodyJson ?? "{}", Encoding.UTF8, "application/json"),
        };
        ApplyHeaders(request, spec.Headers);

        using var response = await Http.SendAsync(request, token);
        var sseBody = await response.Content.ReadAsStringAsync(token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException(L10n.T("translate.oauthExpired"));
        if (!response.IsSuccessStatusCode)
        {
            var detail = TranslationOAuthProtocol.ExtractErrorDetail(sseBody);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                ? $"HTTP {(int)response.StatusCode}"
                : $"HTTP {(int)response.StatusCode}: {detail}");
        }

        var parsed = TranslationOAuthProtocol.ParseResponsesStream(sseBody);
        if (!parsed.IsSuccess)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(parsed.ErrorMessage) ? L10n.T("translate.failed") : parsed.ErrorMessage);

        var piece = parsed.Text.Trim();
        if (string.IsNullOrWhiteSpace(piece))
            throw new InvalidOperationException("empty translation");
        return piece;
    }

    private static string? ResolveStoredKeyForEndpoint(string? baseUrl)
    {
        var matched = TranslationProviderCatalog.MatchByBaseUrl(baseUrl);
        if (!matched.IsCustom && !matched.RequiresKey && !matched.IsAccountOAuth)
            return null;
        return ApiKey;
    }

    private static bool ShouldUseOAuthAccountTransport(string? baseUrl, string? storedKey)
    {
        if (!TranslationOAuthProtocol.HasOAuthPrefix(storedKey)) return false;
        var matched = TranslationProviderCatalog.ResolveInitialPreset(baseUrl, storedKey);
        return matched.IsAccountOAuth;
    }

    private static void ApplyHeaders(HttpRequestMessage request, IReadOnlyList<(string Name, string Value)> headers)
    {
        foreach (var (name, value) in headers)
            request.Headers.TryAddWithoutValidation(name, value);
    }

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
