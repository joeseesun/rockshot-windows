/**
 * [INPUT]: 依赖 System.Security.Cryptography（RandomNumberGenerator、SHA256）与 System.Text.Json
 * [OUTPUT]: TranslationOAuthFlow、OAuthAccountKind、OAuthAccountCredentials、OAuthPendingSession、
 *           OAuthHttpExchangeSpec、OAuthCallbackParseResult、OAuthCompletionResult、OAuthHttpRequestSpec、
 *           ResponsesStreamResult、DiscoveredAccountModel、TranslationOAuthProtocol（RFC-7636 PKCE、
 *           TokenDance / OpenRouter / Codex / ChatGPT 授权 URL 与回调解析、JWT 声明提取与校验、
 *           oauth:<base64> 凭据编解码、刷新请求构造、Responses SSE 流解析、账号模型目录过滤）
 * [POS]: SubCast / Capwise 同源浏览器一键授权与账号登录协议纯逻辑层，零 UI 与零网络 I/O 依赖，供 App 层与 xUnit 单测共用。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Rockshot.Core.Translate;

public enum TranslationOAuthFlow { None, TokenDance, OpenRouter, CodexAccount, ChatGptAccount }

[JsonConverter(typeof(OAuthAccountKindJsonConverter))]
public enum OAuthAccountKind { Codex, ChatGpt }

internal sealed class OAuthAccountKindJsonConverter : JsonConverter<OAuthAccountKind>
{
    public override OAuthAccountKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        (reader.GetString() ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "chatgpt" => OAuthAccountKind.ChatGpt,
            "codex" => OAuthAccountKind.Codex,
            var other => throw new JsonException($"Unknown OAuth account kind '{other}'."),
        };

    public override void Write(Utf8JsonWriter writer, OAuthAccountKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value == OAuthAccountKind.ChatGpt ? "chatgpt" : "codex");
}

public sealed record OAuthAccountCredentials(
    [property: JsonPropertyName("kind")] OAuthAccountKind Kind,
    [property: JsonPropertyName("client_id")] string ClientId,
    [property: JsonPropertyName("access")] string Access,
    [property: JsonPropertyName("refresh")] string Refresh,
    [property: JsonPropertyName("expires")] long Expires,
    [property: JsonPropertyName("account_id")] string? AccountId = null,
    [property: JsonPropertyName("email")] string? Email = null,
    [property: JsonPropertyName("plan")] string? Plan = null)
{
    [JsonIgnore]
    public string Label => (Email, Plan) switch
    {
        ({ Length: > 0 } e, { Length: > 0 } p) => $"{e} · {p}",
        ({ Length: > 0 } e, _) => e,
        (_, { Length: > 0 } p) => p,
        _ => string.Empty,
    };
}

public sealed record OAuthPendingSession(
    TranslationOAuthFlow Flow, string AuthorizeUrl, string RedirectUri,
    string Verifier, string Challenge, string State, string Nonce);

public enum OAuthExchangePayloadKind { Json, FormUrlEncoded }

public enum OAuthErrorKind { None, StateMismatch, ProviderError, IncompleteCallback, MissingDirectPlanScope, InvalidTokenResponse }

public sealed record OAuthHttpExchangeSpec(
    TranslationOAuthFlow Flow, string TokenUrl, OAuthExchangePayloadKind PayloadKind,
    string? JsonBody, IReadOnlyList<(string Key, string Value)> FormFields,
    string ClientId = "", string ExpectedNonce = "");

public sealed record OAuthCallbackParseResult(
    bool IsSuccess, OAuthHttpExchangeSpec? Exchange,
    OAuthErrorKind ErrorKind = OAuthErrorKind.None, string? ErrorDetail = null)
{
    public static OAuthCallbackParseResult Fail(OAuthErrorKind kind, string? detail = null) => new(false, null, kind, detail);
}

public sealed record OAuthCompletionResult(
    bool IsSuccess, string StoredValue, OAuthAccountCredentials? AccountCredentials = null,
    OAuthErrorKind ErrorKind = OAuthErrorKind.None, string? ErrorDetail = null)
{
    public static OAuthCompletionResult Success(string storedValue, OAuthAccountCredentials? account = null) => new(true, storedValue, account);
    public static OAuthCompletionResult Fail(OAuthErrorKind kind, string? detail = null) => new(false, string.Empty, null, kind, detail);
}

public sealed record OAuthHttpRequestSpec(string Url, string? BodyJson, IReadOnlyList<(string Name, string Value)> Headers);

public sealed record ResponsesStreamResult(bool IsSuccess, string Text, string? ErrorMessage = null);

public sealed record DiscoveredAccountModel(string Id, string? DisplayName = null);

public static class TranslationOAuthProtocol
{
    public const string CodexClientId = "app_EMoamEEZ73f0CkXaXp7hrann";
    public const string CodexAuthorizeUrl = "https://auth.openai.com/oauth/authorize";
    public const string CodexTokenUrl = "https://auth.openai.com/oauth/token";
    public const string CodexScopes = "openid profile email offline_access api.connectors.read api.connectors.invoke";
    public const string CodexBaseUrl = "https://chatgpt.com/backend-api/codex";
    public const string CodexResponsesUrl = "https://chatgpt.com/backend-api/codex/responses";
    public const string CodexVersion = "0.159.0";

    public const string ChatGptAuthorizeUrl = "https://auth.openai.com/api/accounts/authorize";
    public const string ChatGptTokenUrl = "https://auth.openai.com/api/accounts/oauth/token";
    public const string ChatGptIssuer = "https://auth.openai.com";
    public const string ChatGptResource = "https://api.openai.com/v1";
    public const string ChatGptDirectScope = "chatgpt.tokens.use.direct";
    public const string ChatGptBaseUrl = "https://api.openai.com/v1";
    public const string ChatGptResponsesUrl = "https://api.openai.com/v1/responses";

    public const string TokenDanceAuthorizeUrl = "https://tokendance.space/auth";
    public const string TokenDanceExchangeUrl = "https://tokendance.space/portal/api/v1/auth/keys";
    public const string OpenRouterAuthorizeUrl = "https://openrouter.ai/auth";
    public const string OpenRouterExchangeUrl = "https://openrouter.ai/api/v1/auth/keys";

    public const string RockshotAppUrl = "https://rockshot.qiaomu.ai";
    public const string RockshotKeyLabel = "Rockshot";
    public const string RockshotAgentHint = "rockshot";

    public const int OpenAiLoopbackPort = 1455;
    public const string CallbackPath = "/auth/callback";
    public const string StoredPrefix = "oauth:";
    public const long RefreshMarginMs = 3 * 60 * 1000L;

    private const string PkceAlphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._~";
    private const string OpenAiAuthClaimNamespace = "https://api.openai.com/auth";

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
    };

    public static bool IsAccountFlow(TranslationOAuthFlow flow) =>
        flow is TranslationOAuthFlow.CodexAccount or TranslationOAuthFlow.ChatGptAccount;

    public static OAuthAccountKind? ExpectedAccountKind(TranslationOAuthFlow flow) => flow switch
    {
        TranslationOAuthFlow.CodexAccount => OAuthAccountKind.Codex,
        TranslationOAuthFlow.ChatGptAccount => OAuthAccountKind.ChatGpt,
        _ => null,
    };

    public static int GetRequiredLoopbackPort(TranslationOAuthFlow flow) =>
        IsAccountFlow(flow) ? OpenAiLoopbackPort : 0;

    public static bool HasOAuthPrefix(string? stored) =>
        !string.IsNullOrWhiteSpace(stored) && stored.Trim().StartsWith(StoredPrefix, StringComparison.Ordinal);

    public static string EncodeCredentials(OAuthAccountCredentials credentials)
    {
        var utf8 = JsonSerializer.SerializeToUtf8Bytes(credentials, CompactJsonOptions);
        return StoredPrefix + Convert.ToBase64String(utf8);
    }

    public static OAuthAccountCredentials? TryDecodeCredentials(string? stored)
    {
        if (!HasOAuthPrefix(stored)) return null;
        var payload = stored!.Trim()[StoredPrefix.Length..];
        if (payload.Length == 0) return null;
        try
        {
            var bytes = Convert.FromBase64String(payload);
            var decoded = JsonSerializer.Deserialize<OAuthAccountCredentials>(bytes, CompactJsonOptions);
            return decoded is not null && !string.IsNullOrWhiteSpace(decoded.Access) ? decoded : null;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }

    public static string GenerateRandomString(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        return RandomNumberGenerator.GetString(PkceAlphabet, length);
    }

    public static string ComputePkceChallenge(string verifier)
    {
        var digest = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Base64UrlEncodeNoPad(digest);
    }

    public static OAuthPendingSession CreateSession(
        TranslationOAuthFlow flow,
        int boundPort,
        string? agentHostId = null,
        string? verifierOverride = null,
        string? stateOverride = null,
        string? nonceOverride = null)
    {
        if (flow == TranslationOAuthFlow.None)
            throw new ArgumentOutOfRangeException(nameof(flow), "OAuth flow cannot be None.");

        var verifier = string.IsNullOrEmpty(verifierOverride) ? GenerateRandomString(64) : verifierOverride;
        var challenge = ComputePkceChallenge(verifier);
        var state = string.IsNullOrEmpty(stateOverride) ? GenerateRandomString(32) : stateOverride;
        var nonce = string.IsNullOrEmpty(nonceOverride) ? GenerateRandomString(24) : nonceOverride;

        var (redirect, authorizeUrl) = flow switch
        {
            TranslationOAuthFlow.CodexAccount => BuildCodexAuthorize(challenge, state),
            TranslationOAuthFlow.ChatGptAccount => BuildChatGptAuthorize(challenge, state, nonce, agentHostId),
            TranslationOAuthFlow.OpenRouter => BuildOpenRouterAuthorize(boundPort, challenge, state),
            TranslationOAuthFlow.TokenDance => BuildTokenDanceAuthorize(boundPort, challenge),
            _ => throw new ArgumentOutOfRangeException(nameof(flow)),
        };

        return new OAuthPendingSession(flow, authorizeUrl, redirect, verifier, challenge, state, nonce);
    }

    public static bool IsCallbackRequestTarget(string? rawTarget)
    {
        if (string.IsNullOrWhiteSpace(rawTarget)) return false;
        var trimmed = rawTarget.Trim();
        if (!trimmed.StartsWith(CallbackPath, StringComparison.Ordinal)) return false;
        return trimmed.Length == CallbackPath.Length || trimmed[CallbackPath.Length] is '?' or '/';
    }

    public static Dictionary<string, string> ParseQueryParameters(string callbackUrlOrTarget)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(callbackUrlOrTarget)) return result;

        var raw = callbackUrlOrTarget.Trim();
        var qIndex = raw.IndexOf('?');
        if (qIndex < 0 || qIndex + 1 >= raw.Length) return result;

        var query = raw[(qIndex + 1)..];
        var hashIndex = query.IndexOf('#');
        if (hashIndex >= 0) query = query[..hashIndex];

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var rawKey = eq >= 0 ? pair[..eq] : pair;
            var rawVal = eq >= 0 ? pair[(eq + 1)..] : string.Empty;
            var key = DecodeFormComponent(rawKey);
            var val = DecodeFormComponent(rawVal).Trim();
            if (key.Length > 0 && val.Length > 0 && !result.ContainsKey(key))
                result[key] = val;
        }
        return result;
    }

    public static OAuthCallbackParseResult ParseCallbackAndBuildExchange(OAuthPendingSession session, string callbackUrlOrTarget)
    {
        var query = ParseQueryParameters(callbackUrlOrTarget);

        if (session.Flow != TranslationOAuthFlow.TokenDance)
        {
            if (!query.TryGetValue("state", out var returnedState) || !string.Equals(returnedState, session.State, StringComparison.Ordinal))
                return OAuthCallbackParseResult.Fail(OAuthErrorKind.StateMismatch);
        }

        if (!query.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
        {
            if (query.TryGetValue("error_description", out var desc))
                return OAuthCallbackParseResult.Fail(OAuthErrorKind.ProviderError, desc);
            if (query.TryGetValue("error", out var err))
                return OAuthCallbackParseResult.Fail(OAuthErrorKind.ProviderError, err);
            return OAuthCallbackParseResult.Fail(OAuthErrorKind.IncompleteCallback);
        }

        switch (session.Flow)
        {
            case TranslationOAuthFlow.CodexAccount:
                return new OAuthCallbackParseResult(
                    true,
                    new OAuthHttpExchangeSpec(
                        session.Flow,
                        CodexTokenUrl,
                        OAuthExchangePayloadKind.FormUrlEncoded,
                        null,
                        [
                            ("grant_type", "authorization_code"),
                            ("code", code),
                            ("redirect_uri", session.RedirectUri),
                            ("client_id", CodexClientId),
                            ("code_verifier", session.Verifier),
                        ],
                        ClientId: CodexClientId));

            case TranslationOAuthFlow.ChatGptAccount:
                if (!query.TryGetValue("client_id", out var clientId) || string.IsNullOrWhiteSpace(clientId))
                    return OAuthCallbackParseResult.Fail(OAuthErrorKind.IncompleteCallback);

                return new OAuthCallbackParseResult(
                    true,
                    new OAuthHttpExchangeSpec(
                        session.Flow,
                        ChatGptTokenUrl,
                        OAuthExchangePayloadKind.FormUrlEncoded,
                        null,
                        [
                            ("grant_type", "authorization_code"),
                            ("client_id", clientId),
                            ("code", code),
                            ("code_verifier", session.Verifier),
                            ("redirect_uri", session.RedirectUri),
                            ("resource", ChatGptResource),
                        ],
                        ClientId: clientId,
                        ExpectedNonce: session.Nonce));

            case TranslationOAuthFlow.TokenDance:
            case TranslationOAuthFlow.OpenRouter:
                var url = session.Flow == TranslationOAuthFlow.OpenRouter ? OpenRouterExchangeUrl : TokenDanceExchangeUrl;
                var json = new JsonObject
                {
                    ["code"] = code,
                    ["code_verifier"] = session.Verifier,
                    ["code_challenge_method"] = "S256",
                }.ToJsonString(CompactJsonOptions);
                return new OAuthCallbackParseResult(
                    true,
                    new OAuthHttpExchangeSpec(session.Flow, url, OAuthExchangePayloadKind.Json, json, []));

            default:
                return OAuthCallbackParseResult.Fail(OAuthErrorKind.IncompleteCallback);
        }
    }

    public static OAuthCompletionResult CompleteExchange(OAuthHttpExchangeSpec exchange, string responseJson, long? nowUnixMs = null)
    {
        JsonObject? token;
        try
        {
            token = JsonNode.Parse(responseJson) as JsonObject;
        }
        catch (JsonException)
        {
            token = null;
        }
        if (token is null)
            return OAuthCompletionResult.Fail(OAuthErrorKind.InvalidTokenResponse, ExtractErrorDetail(responseJson));

        var now = nowUnixMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        switch (exchange.Flow)
        {
            case TranslationOAuthFlow.TokenDance:
            case TranslationOAuthFlow.OpenRouter:
            {
                var key = ReadClaim(token, "key");
                return string.IsNullOrEmpty(key)
                    ? OAuthCompletionResult.Fail(OAuthErrorKind.IncompleteCallback)
                    : OAuthCompletionResult.Success(key);
            }

            case TranslationOAuthFlow.CodexAccount:
            {
                if (ReadClaim(token, "access_token") is null || ReadClaim(token, "refresh_token") is null)
                    return OAuthCompletionResult.Fail(OAuthErrorKind.IncompleteCallback);

                var creds = ExtractCredentials(OAuthAccountKind.Codex, token, null, CodexClientId, now);
                return OAuthCompletionResult.Success(EncodeCredentials(creds), creds);
            }

            case TranslationOAuthFlow.ChatGptAccount:
            {
                var idToken = ReadClaim(token, "id_token");
                if (ReadClaim(token, "access_token") is null
                    || ReadClaim(token, "refresh_token") is null
                    || string.IsNullOrEmpty(idToken))
                {
                    return OAuthCompletionResult.Fail(OAuthErrorKind.IncompleteCallback);
                }

                var idClaims = ParseJwtClaims(idToken);
                var issuer = ReadClaim(idClaims, "iss")?.TrimEnd('/');
                if (!string.Equals(issuer, ChatGptIssuer, StringComparison.Ordinal)
                    || !AudienceMatches(idClaims, exchange.ClientId)
                    || !string.Equals(ReadClaim(idClaims, "nonce"), exchange.ExpectedNonce, StringComparison.Ordinal))
                {
                    return OAuthCompletionResult.Fail(OAuthErrorKind.StateMismatch);
                }

                var scopes = (ReadClaim(token, "scope") ?? string.Empty)
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (!scopes.Contains(ChatGptDirectScope, StringComparer.Ordinal))
                    return OAuthCompletionResult.Fail(OAuthErrorKind.MissingDirectPlanScope);

                var creds = ExtractCredentials(OAuthAccountKind.ChatGpt, token, null, exchange.ClientId, now);
                return OAuthCompletionResult.Success(EncodeCredentials(creds), creds);
            }

            default:
                return OAuthCompletionResult.Fail(OAuthErrorKind.InvalidTokenResponse);
        }
    }

    public static bool NeedsRefresh(OAuthAccountCredentials credentials, long? nowUnixMs = null)
    {
        var now = nowUnixMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return credentials.Expires - now <= RefreshMarginMs;
    }

    public static OAuthHttpExchangeSpec BuildRefreshRequest(OAuthAccountCredentials old)
    {
        if (old.Kind == OAuthAccountKind.Codex)
        {
            var clientId = string.IsNullOrWhiteSpace(old.ClientId) ? CodexClientId : old.ClientId;
            var json = new JsonObject
            {
                ["client_id"] = clientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = old.Refresh,
                ["scope"] = "openid profile email",
            }.ToJsonString(CompactJsonOptions);
            return new OAuthHttpExchangeSpec(TranslationOAuthFlow.CodexAccount, CodexTokenUrl, OAuthExchangePayloadKind.Json, json, [], clientId);
        }

        return new OAuthHttpExchangeSpec(
            TranslationOAuthFlow.ChatGptAccount,
            ChatGptTokenUrl,
            OAuthExchangePayloadKind.FormUrlEncoded,
            null,
            [
                ("grant_type", "refresh_token"),
                ("client_id", old.ClientId),
                ("refresh_token", old.Refresh),
                ("resource", ChatGptResource),
            ],
            old.ClientId);
    }

    public static OAuthAccountCredentials? ParseRefreshResponse(OAuthAccountCredentials previous, string responseJson, long? nowUnixMs = null)
    {
        try
        {
            if (JsonNode.Parse(responseJson) is not JsonObject token || ReadClaim(token, "access_token") is null)
                return null;
            var now = nowUnixMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var clientId = string.IsNullOrWhiteSpace(previous.ClientId) && previous.Kind == OAuthAccountKind.Codex
                ? CodexClientId
                : previous.ClientId;
            return ExtractCredentials(previous.Kind, token, previous, clientId, now);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonObject? ParseJwtClaims(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return null;
        var parts = jwt.Split('.');
        if (parts.Length < 2 || string.IsNullOrEmpty(parts[1])) return null;
        try
        {
            var bytes = Base64UrlDecode(parts[1]);
            return JsonNode.Parse(bytes) as JsonObject;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }

    public static OAuthAccountCredentials ExtractCredentials(
        OAuthAccountKind kind,
        JsonObject token,
        OAuthAccountCredentials? previous,
        string clientId,
        long? nowUnixMs = null)
    {
        var now = nowUnixMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var access = ReadClaim(token, "access_token") ?? string.Empty;
        var idClaims = ParseJwtClaims(ReadClaim(token, "id_token"));
        var accessClaims = ParseJwtClaims(access);

        var lifetimeSec = ReadNumber(token, "expires_in")
            ?? (ReadNumber(accessClaims, "exp") is { } exp ? exp - (now / 1000.0) : 3600.0);

        var refresh = ReadClaim(token, "refresh_token") ?? previous?.Refresh ?? string.Empty;
        var accountId = ReadOpenAiAuthClaim(idClaims, "chatgpt_account_id")
            ?? ReadOpenAiAuthClaim(accessClaims, "chatgpt_account_id")
            ?? previous?.AccountId;
        var email = ReadClaim(idClaims, "email")
            ?? ReadClaim(accessClaims, "email")
            ?? previous?.Email;
        var plan = ReadOpenAiAuthClaim(idClaims, "chatgpt_plan_type")
            ?? ReadOpenAiAuthClaim(accessClaims, "chatgpt_plan_type")
            ?? previous?.Plan;

        return new OAuthAccountCredentials(
            kind,
            clientId,
            access,
            refresh,
            now + (long)(lifetimeSec * 1000.0),
            accountId,
            email,
            plan);
    }

    public static IReadOnlyList<(string Name, string Value)> BuildAccountHeaders(OAuthAccountCredentials credentials)
    {
        var headers = new List<(string Name, string Value)>
        {
            ("Authorization", $"Bearer {credentials.Access}"),
        };
        if (credentials.Kind == OAuthAccountKind.Codex)
        {
            headers.Add(("originator", "codex_cli_rs"));
            headers.Add(("version", CodexVersion));
            headers.Add(("OpenAI-Beta", "responses=experimental"));
            if (!string.IsNullOrWhiteSpace(credentials.AccountId))
                headers.Add(("chatgpt-account-id", credentials.AccountId));
        }
        return headers;
    }

    public static OAuthHttpRequestSpec BuildResponsesRequest(
        OAuthAccountCredentials credentials,
        string model,
        string instructions,
        string userText)
    {
        var url = credentials.Kind == OAuthAccountKind.Codex ? CodexResponsesUrl : ChatGptResponsesUrl;
        var headers = new List<(string Name, string Value)> { ("Accept", "text/event-stream") };
        headers.AddRange(BuildAccountHeaders(credentials));

        var body = new JsonObject
        {
            ["model"] = model.Trim(),
            ["instructions"] = instructions,
            ["input"] = new JsonArray(
                new JsonObject
                {
                    ["type"] = "message",
                    ["role"] = "user",
                    ["content"] = new JsonArray(
                        new JsonObject
                        {
                            ["type"] = "input_text",
                            ["text"] = userText,
                        }),
                }),
            ["store"] = false,
            ["stream"] = true,
        }.ToJsonString(CompactJsonOptions);

        return new OAuthHttpRequestSpec(url, body, headers);
    }

    public static ResponsesStreamResult ParseResponsesStream(string sseBody)
    {
        if (string.IsNullOrWhiteSpace(sseBody))
            return new ResponsesStreamResult(true, string.Empty);

        var text = new StringBuilder();
        foreach (var rawLine in sseBody.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var payload = line["data:".Length..].Trim();
            if (payload.Length == 0 || payload == "[DONE]") continue;

            JsonObject? evt;
            try
            {
                evt = JsonNode.Parse(payload) as JsonObject;
            }
            catch (JsonException)
            {
                continue;
            }
            if (evt is null) continue;

            var type = ReadClaim(evt, "type");
            if (type == "response.output_text.delta")
            {
                if (evt["delta"] is JsonValue dv && dv.TryGetValue<string>(out var delta))
                    text.Append(delta);
            }
            else if (type is "response.failed" or "error")
            {
                var errMsg = ReadNestedString(evt, "response", "error", "message")
                    ?? ReadNestedString(evt, "error", "message")
                    ?? ReadClaim(evt, "message");
                return new ResponsesStreamResult(false, string.Empty, errMsg);
            }
        }

        return new ResponsesStreamResult(true, text.ToString());
    }

    public static OAuthHttpRequestSpec BuildAccountModelsRequest(OAuthAccountCredentials credentials)
    {
        var url = credentials.Kind == OAuthAccountKind.Codex
            ? $"{CodexBaseUrl}/models?client_version={CodexVersion}"
            : $"{ChatGptBaseUrl}/models";
        var headers = new List<(string Name, string Value)> { ("Accept", "application/json") };
        headers.AddRange(BuildAccountHeaders(credentials));
        return new OAuthHttpRequestSpec(url, null, headers);
    }

    public static IReadOnlyList<DiscoveredAccountModel> ParseAccountModelsWithNames(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root) return [];
            var rows = root["models"] as JsonArray ?? root["data"] as JsonArray;
            if (rows is null) return [];

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<DiscoveredAccountModel>();

            foreach (var row in rows.OfType<JsonObject>())
            {
                var visibility = ReadClaim(row, "visibility");
                if (visibility is not null && !string.Equals(visibility, "list", StringComparison.Ordinal))
                    continue;

                var id = ReadClaim(row, "slug") ?? ReadClaim(row, "id");
                if (string.IsNullOrEmpty(id) || !seen.Add(id))
                    continue;

                var displayName = ReadClaim(row, "display_name") ?? ReadClaim(row, "name");
                if (string.Equals(displayName, id, StringComparison.Ordinal))
                    displayName = null;

                list.Add(new DiscoveredAccountModel(id, displayName));
            }
            return list;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    public static IReadOnlyList<string> ParseAccountModels(string json) =>
        ParseAccountModelsWithNames(json).Select(m => m.Id).ToList();

    public static string ExtractErrorDetail(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody)) return string.Empty;
        try
        {
            if (JsonNode.Parse(responseBody) is JsonObject obj)
            {
                var reason = ReadClaim(obj, "error_description")
                    ?? ReadNestedString(obj, "error", "message")
                    ?? ReadClaim(obj, "error");
                if (!string.IsNullOrWhiteSpace(reason))
                    return reason;
            }
        }
        catch (JsonException)
        {
        }

        var trimmed = responseBody.Trim();
        return trimmed.Length <= 160 ? trimmed : trimmed[..160];
    }

    private static (string Redirect, string AuthorizeUrl) BuildCodexAuthorize(string challenge, string state)
    {
        var redirect = $"http://localhost:{OpenAiLoopbackPort}{CallbackPath}";
        var url = BuildAuthorizeUrl(CodexAuthorizeUrl,
        [
            ("response_type", "code"), ("client_id", CodexClientId), ("redirect_uri", redirect),
            ("scope", CodexScopes), ("code_challenge", challenge), ("code_challenge_method", "S256"),
            ("id_token_add_organizations", "true"), ("codex_cli_simplified_flow", "true"),
            ("state", state), ("originator", "codex_cli_rs"),
        ]);
        return (redirect, url);
    }

    private static (string Redirect, string AuthorizeUrl) BuildChatGptAuthorize(string challenge, string state, string nonce, string? agentHostId)
    {
        var redirect = $"http://127.0.0.1:{OpenAiLoopbackPort}{CallbackPath}";
        var host = !string.IsNullOrWhiteSpace(agentHostId) && agentHostId.StartsWith("urn:uuid:", StringComparison.Ordinal)
            ? agentHostId
            : $"urn:uuid:{Guid.NewGuid():D}";
        var scopes = $"openid profile email offline_access resource.invoke {ChatGptDirectScope}";
        var url = BuildAuthorizeUrl(ChatGptAuthorizeUrl,
        [
            ("client_id", "dynamic_agent_client"), ("agent_name_hint", RockshotAgentHint),
            ("ext_agent_host_id", host), ("response_type", "code"), ("redirect_uri", redirect),
            ("resource", ChatGptResource), ("scope", scopes), ("state", state),
            ("nonce", nonce), ("code_challenge", challenge), ("code_challenge_method", "S256"),
        ]);
        return (redirect, url);
    }

    private static (string Redirect, string AuthorizeUrl) BuildOpenRouterAuthorize(int port, string challenge, string state)
    {
        var redirect = $"http://127.0.0.1:{port}{CallbackPath}";
        var url = BuildAuthorizeUrl(OpenRouterAuthorizeUrl,
        [
            ("callback_url", redirect), ("code_challenge", challenge),
            ("code_challenge_method", "S256"), ("key_label", RockshotKeyLabel), ("state", state),
        ]);
        return (redirect, url);
    }

    private static (string Redirect, string AuthorizeUrl) BuildTokenDanceAuthorize(int port, string challenge)
    {
        var redirect = $"http://127.0.0.1:{port}{CallbackPath}";
        var url = BuildAuthorizeUrl(TokenDanceAuthorizeUrl,
        [
            ("callback_url", redirect), ("code_challenge", challenge),
            ("code_challenge_method", "S256"), ("app_url", RockshotAppUrl), ("key_name", RockshotKeyLabel),
        ]);
        return (redirect, url);
    }

    private static string BuildAuthorizeUrl(string baseUrl, IReadOnlyList<(string Key, string Value)> parameters)
    {
        var sb = new StringBuilder(baseUrl);
        sb.Append('?');
        for (var i = 0; i < parameters.Count; i++)
        {
            if (i > 0) sb.Append('&');
            sb.Append(Uri.EscapeDataString(parameters[i].Key));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(parameters[i].Value));
        }
        return sb.ToString();
    }

    private static string DecodeFormComponent(string raw) =>
        Uri.UnescapeDataString(raw.Replace('+', ' '));

    private static string Base64UrlEncodeNoPad(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        var normalized = input.Trim().TrimEnd('=').Replace('-', '+').Replace('_', '/');
        var pad = (4 - (normalized.Length % 4)) % 4;
        if (pad > 0) normalized += new string('=', pad);
        return Convert.FromBase64String(normalized);
    }

    private static bool AudienceMatches(JsonObject? claims, string expectedClientId)
    {
        if (claims is null || string.IsNullOrEmpty(expectedClientId)) return false;
        var audNode = claims["aud"];
        if (audNode is JsonValue val && val.TryGetValue<string>(out var audStr))
            return string.Equals(audStr, expectedClientId, StringComparison.Ordinal);
        if (audNode is JsonArray arr)
            return arr.OfType<JsonValue>().Any(v => v.TryGetValue<string>(out var s) && string.Equals(s, expectedClientId, StringComparison.Ordinal));
        return false;
    }

    private static string? ReadOpenAiAuthClaim(JsonObject? claims, string key) =>
        claims?[OpenAiAuthClaimNamespace] is JsonObject auth ? ReadClaim(auth, key) : null;

    private static string? ReadClaim(JsonObject? obj, string key) =>
        obj?[key] is JsonValue val && val.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s) ? s : null;

    private static string? ReadNestedString(JsonObject? obj, string k1, string k2, string? k3 = null)
    {
        if (obj?[k1] is not JsonObject first) return null;
        if (k3 is null) return ReadClaim(first, k2);
        return first[k2] is JsonObject second ? ReadClaim(second, k3) : null;
    }

    private static double? ReadNumber(JsonObject? obj, string key)
    {
        if (obj?[key] is not JsonValue val) return null;
        if (val.TryGetValue<double>(out var d)) return d;
        if (val.TryGetValue<long>(out var l)) return l;
        if (val.TryGetValue<int>(out var i)) return i;
        return null;
    }
}
