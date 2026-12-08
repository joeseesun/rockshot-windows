/**
 * [INPUT]: 依赖 Rockshot.Core.Translate（TranslationOAuthProtocol、TranslationProviderCatalog、LocalServerProbeResult）
 * [OUTPUT]: 浏览器一键授权与账号登录协议单测：RFC 7636 附录 B PKCE 向量、oauth:<base64> 凭据往返、
 *           TokenDance / OpenRouter / Codex / ChatGPT 授权 URL 与回调交换、JWT 声明提取与 iss/aud/nonce/scope 校验、
 *           Responses SSE 增量与失败解析、账号模型目录可见性过滤、预设 OAuth 元数据与本机在线择优
 * [POS]: 纯协议层测试，不起端口不联网；环回监听与 HTTP 交换在 App 层 TranslationOAuthService。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text;
using System.Text.Json.Nodes;
using Rockshot.Core.Translate;
using Xunit;

namespace Rockshot.Core.Tests;

public class TranslationOAuthTests
{
    private const long Now = 1_800_000_000_000L;

    [Fact]
    public void PkceChallengeMatchesRfc7636AppendixB()
    {
        Assert.Equal(
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            TranslationOAuthProtocol.ComputePkceChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void RandomStringsUseUnreservedAlphabetAndRequestedLength()
    {
        var verifier = TranslationOAuthProtocol.GenerateRandomString(64);
        Assert.Equal(64, verifier.Length);
        Assert.Matches("^[A-Za-z0-9._~-]+$", verifier);
        Assert.NotEqual(verifier, TranslationOAuthProtocol.GenerateRandomString(64));
    }

    [Fact]
    public void CredentialsRoundTripThroughCompactOAuthPrefix()
    {
        var creds = new OAuthAccountCredentials(OAuthAccountKind.ChatGpt, "client-1", "access", "refresh", Now, "acct", "a@b.c", "plus");
        var stored = TranslationOAuthProtocol.EncodeCredentials(creds);

        Assert.StartsWith("oauth:", stored);
        Assert.DoesNotContain(stored, char.IsWhiteSpace);
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(stored["oauth:".Length..]));
        Assert.Contains("\"kind\":\"chatgpt\"", json);
        Assert.Equal(creds, TranslationOAuthProtocol.TryDecodeCredentials(stored));
        Assert.Equal("a@b.c · plus", creds.Label);

        Assert.Null(TranslationOAuthProtocol.TryDecodeCredentials("sk-plain-key"));
        Assert.Null(TranslationOAuthProtocol.TryDecodeCredentials("oauth:not-base64!"));
        Assert.Null(TranslationOAuthProtocol.TryDecodeCredentials("oauth:"));
    }

    [Fact]
    public void NeedsRefreshInsideThreeMinuteMargin()
    {
        var creds = new OAuthAccountCredentials(OAuthAccountKind.Codex, "", "a", "r", Now + 3 * 60 * 1000);
        Assert.True(TranslationOAuthProtocol.NeedsRefresh(creds, Now));
        Assert.False(TranslationOAuthProtocol.NeedsRefresh(creds with { Expires = Now + 4 * 60 * 1000 }, Now));
    }

    [Fact]
    public void TokenDanceAuthorizeAndExchangeCarryPkceWithoutState()
    {
        var session = TranslationOAuthProtocol.CreateSession(TranslationOAuthFlow.TokenDance, 51234, verifierOverride: "verifier-1");
        var query = TranslationOAuthProtocol.ParseQueryParameters(session.AuthorizeUrl);

        Assert.StartsWith("https://tokendance.space/auth?", session.AuthorizeUrl);
        Assert.Equal("http://127.0.0.1:51234/auth/callback", query["callback_url"]);
        Assert.Equal(TranslationOAuthProtocol.ComputePkceChallenge("verifier-1"), query["code_challenge"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("https://rockshot.qiaomu.ai", query["app_url"]);
        Assert.Equal("Rockshot", query["key_name"]);

        var parsed = TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, "/auth/callback?code=abc");
        Assert.True(parsed.IsSuccess);
        Assert.Equal("https://tokendance.space/portal/api/v1/auth/keys", parsed.Exchange!.TokenUrl);
        Assert.Equal(OAuthExchangePayloadKind.Json, parsed.Exchange.PayloadKind);
        var body = JsonNode.Parse(parsed.Exchange.JsonBody!)!;
        Assert.Equal("abc", (string?)body["code"]);
        Assert.Equal("verifier-1", (string?)body["code_verifier"]);
        Assert.Equal("S256", (string?)body["code_challenge_method"]);

        var done = TranslationOAuthProtocol.CompleteExchange(parsed.Exchange, "{\"key\":\"sk-td\"}");
        Assert.True(done.IsSuccess);
        Assert.Equal("sk-td", done.StoredValue);
        Assert.Null(done.AccountCredentials);
    }

    [Fact]
    public void OpenRouterRejectsMismatchedStateAndSurfacesProviderErrors()
    {
        var session = TranslationOAuthProtocol.CreateSession(TranslationOAuthFlow.OpenRouter, 4000, stateOverride: "s1");
        Assert.Contains("key_label=Rockshot", session.AuthorizeUrl);
        Assert.Contains("state=s1", session.AuthorizeUrl);

        Assert.Equal(OAuthErrorKind.StateMismatch,
            TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, "/auth/callback?code=c&state=evil").ErrorKind);
        var denied = TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, "/auth/callback?state=s1&error=access_denied");
        Assert.Equal(OAuthErrorKind.ProviderError, denied.ErrorKind);
        Assert.Equal("access_denied", denied.ErrorDetail);

        var ok = TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, "/auth/callback?code=c&state=s1");
        Assert.Equal("https://openrouter.ai/api/v1/auth/keys", ok.Exchange!.TokenUrl);
    }

    [Fact]
    public void CallbackTargetMatchesOnlyTheCallbackPath()
    {
        Assert.True(TranslationOAuthProtocol.IsCallbackRequestTarget("/auth/callback?code=1"));
        Assert.True(TranslationOAuthProtocol.IsCallbackRequestTarget("/auth/callback"));
        Assert.False(TranslationOAuthProtocol.IsCallbackRequestTarget("/favicon.ico"));
        Assert.False(TranslationOAuthProtocol.IsCallbackRequestTarget("/auth/callbackx"));
    }

    [Fact]
    public void CodexSignInExtractsJwtClaimsIntoStoredCredentials()
    {
        var session = TranslationOAuthProtocol.CreateSession(TranslationOAuthFlow.CodexAccount, 1455, verifierOverride: "v", stateOverride: "st");
        var query = TranslationOAuthProtocol.ParseQueryParameters(session.AuthorizeUrl);
        Assert.StartsWith("https://auth.openai.com/oauth/authorize?", session.AuthorizeUrl);
        Assert.Equal("http://localhost:1455/auth/callback", query["redirect_uri"]);
        Assert.Equal(TranslationOAuthProtocol.CodexClientId, query["client_id"]);
        Assert.Equal(TranslationOAuthProtocol.CodexScopes, query["scope"]);
        Assert.Equal("true", query["codex_cli_simplified_flow"]);
        Assert.Equal("codex_cli_rs", query["originator"]);

        var parsed = TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, "/auth/callback?code=c1&state=st");
        Assert.Equal(OAuthExchangePayloadKind.FormUrlEncoded, parsed.Exchange!.PayloadKind);
        Assert.Contains(("code_verifier", "v"), parsed.Exchange.FormFields);
        Assert.Contains(("redirect_uri", "http://localhost:1455/auth/callback"), parsed.Exchange.FormFields);

        var idToken = Jwt(new JsonObject
        {
            ["email"] = "me@example.com",
            ["https://api.openai.com/auth"] = new JsonObject { ["chatgpt_account_id"] = "acct-9", ["chatgpt_plan_type"] = "pro" },
        });
        var token = new JsonObject { ["access_token"] = "at", ["refresh_token"] = "rt", ["id_token"] = idToken, ["expires_in"] = 3600 };
        var done = TranslationOAuthProtocol.CompleteExchange(parsed.Exchange, token.ToJsonString(), Now);

        Assert.True(done.IsSuccess);
        var creds = TranslationOAuthProtocol.TryDecodeCredentials(done.StoredValue)!;
        Assert.Equal(new OAuthAccountCredentials(OAuthAccountKind.Codex, TranslationOAuthProtocol.CodexClientId, "at", "rt", Now + 3_600_000, "acct-9", "me@example.com", "pro"), creds);
        Assert.Equal(creds, done.AccountCredentials);
    }

    [Fact]
    public void ChatGptSignInVerifiesIssuerAudienceNonceAndDirectScope()
    {
        var session = TranslationOAuthProtocol.CreateSession(TranslationOAuthFlow.ChatGptAccount, 1455, "urn:uuid:host-1", stateOverride: "st", nonceOverride: "n1");
        var query = TranslationOAuthProtocol.ParseQueryParameters(session.AuthorizeUrl);
        Assert.Equal("http://127.0.0.1:1455/auth/callback", query["redirect_uri"]);
        Assert.Equal("dynamic_agent_client", query["client_id"]);
        Assert.Equal("urn:uuid:host-1", query["ext_agent_host_id"]);
        Assert.Equal("n1", query["nonce"]);
        Assert.Contains("chatgpt.tokens.use.direct", query["scope"]);

        Assert.Equal(OAuthErrorKind.IncompleteCallback,
            TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, "/auth/callback?code=c&state=st").ErrorKind);
        var exchange = TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, "/auth/callback?code=c&state=st&client_id=cid").Exchange!;
        Assert.Equal(TranslationOAuthProtocol.ChatGptTokenUrl, exchange.TokenUrl);

        string Response(string nonce, string scope) => new JsonObject
        {
            ["access_token"] = "at", ["refresh_token"] = "rt", ["scope"] = scope, ["expires_in"] = 600,
            ["id_token"] = Jwt(new JsonObject { ["iss"] = "https://auth.openai.com/", ["aud"] = new JsonArray("cid"), ["nonce"] = nonce, ["email"] = "x@y.z" }),
        }.ToJsonString();

        Assert.Equal(OAuthErrorKind.StateMismatch, TranslationOAuthProtocol.CompleteExchange(exchange, Response("other", "chatgpt.tokens.use.direct"), Now).ErrorKind);
        Assert.Equal(OAuthErrorKind.MissingDirectPlanScope, TranslationOAuthProtocol.CompleteExchange(exchange, Response("n1", "openid email"), Now).ErrorKind);

        var ok = TranslationOAuthProtocol.CompleteExchange(exchange, Response("n1", "openid chatgpt.tokens.use.direct"), Now);
        Assert.True(ok.IsSuccess);
        Assert.Equal(OAuthAccountKind.ChatGpt, ok.AccountCredentials!.Kind);
        Assert.Equal("cid", ok.AccountCredentials.ClientId);
        Assert.Equal("x@y.z", ok.AccountCredentials.Email);
    }

    [Fact]
    public void RefreshKeepsPreviousRefreshTokenAndIdentityWhenOmitted()
    {
        var previous = new OAuthAccountCredentials(OAuthAccountKind.Codex, "", "old", "rt-old", Now, "acct", "me@example.com", "plus");
        var spec = TranslationOAuthProtocol.BuildRefreshRequest(previous);
        Assert.Equal(TranslationOAuthProtocol.CodexTokenUrl, spec.TokenUrl);
        Assert.Equal("refresh_token", (string?)JsonNode.Parse(spec.JsonBody!)!["grant_type"]);

        var refreshed = TranslationOAuthProtocol.ParseRefreshResponse(previous, "{\"access_token\":\"new\",\"expires_in\":60}", Now)!;
        Assert.Equal(previous with { ClientId = TranslationOAuthProtocol.CodexClientId, Access = "new", Expires = Now + 60_000 }, refreshed);
        Assert.Null(TranslationOAuthProtocol.ParseRefreshResponse(previous, "{\"error\":\"invalid_grant\"}", Now));
    }

    [Fact]
    public void ResponsesStreamConcatenatesDeltasAndReportsFailure()
    {
        const string body = "event: x\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"O\"}\n\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"K\"}\ndata: [DONE]\n";
        var ok = TranslationOAuthProtocol.ParseResponsesStream(body);
        Assert.True(ok.IsSuccess);
        Assert.Equal("OK", ok.Text);

        var failed = TranslationOAuthProtocol.ParseResponsesStream("data: {\"type\":\"response.failed\",\"response\":{\"error\":{\"message\":\"quota\"}}}\n");
        Assert.False(failed.IsSuccess);
        Assert.Equal("quota", failed.ErrorMessage);

        var error = TranslationOAuthProtocol.ParseResponsesStream("data: {\"type\":\"error\",\"message\":\"bad model\"}\n");
        Assert.Equal("bad model", error.ErrorMessage);
    }

    [Fact]
    public void ResponsesRequestTargetsAccountEndpointWithCodexHeaders()
    {
        var codex = new OAuthAccountCredentials(OAuthAccountKind.Codex, "", "tok", "r", Now, AccountId: "acct-1");
        var spec = TranslationOAuthProtocol.BuildResponsesRequest(codex, " gpt-5 ", "translate", "<text>hi</text>");
        Assert.Equal("https://chatgpt.com/backend-api/codex/responses", spec.Url);
        Assert.Contains(("Authorization", "Bearer tok"), spec.Headers);
        Assert.Contains(("chatgpt-account-id", "acct-1"), spec.Headers);
        var body = JsonNode.Parse(spec.BodyJson!)!;
        Assert.Equal("gpt-5", (string?)body["model"]);
        Assert.False((bool)body["store"]!);
        Assert.True((bool)body["stream"]!);
        Assert.Equal("<text>hi</text>", (string?)body["input"]![0]!["content"]![0]!["text"]);

        var chatgpt = codex with { Kind = OAuthAccountKind.ChatGpt };
        Assert.Equal("https://api.openai.com/v1/responses", TranslationOAuthProtocol.BuildResponsesRequest(chatgpt, "m", "i", "t").Url);
        Assert.DoesNotContain(TranslationOAuthProtocol.BuildResponsesRequest(chatgpt, "m", "i", "t").Headers, h => h.Name == "chatgpt-account-id");
        Assert.Equal("https://chatgpt.com/backend-api/codex/models?client_version=0.159.0", TranslationOAuthProtocol.BuildAccountModelsRequest(codex).Url);
    }

    [Fact]
    public void AccountModelCatalogKeepsListedModelsOnly()
    {
        const string json = """
            { "models": [
                { "slug": "gpt-5", "display_name": "GPT-5", "visibility": "list" },
                { "slug": "gpt-hidden", "visibility": "hide" },
                { "slug": "gpt-5", "visibility": "list" },
                { "id": "gpt-4.1-mini" }
            ] }
            """;
        Assert.Equal(["gpt-5", "gpt-4.1-mini"], TranslationOAuthProtocol.ParseAccountModels(json));
        Assert.Equal("GPT-5", TranslationOAuthProtocol.ParseAccountModelsWithNames(json)[0].DisplayName);
        Assert.Equal(["a"], TranslationOAuthProtocol.ParseAccountModels("{\"data\":[{\"id\":\"a\"}]}"));
        Assert.Empty(TranslationOAuthProtocol.ParseAccountModels("not json"));
    }

    [Theory]
    [InlineData("tokendance", TranslationOAuthFlow.TokenDance, 0)]
    [InlineData("openrouter", TranslationOAuthFlow.OpenRouter, 0)]
    [InlineData("codex-oauth", TranslationOAuthFlow.CodexAccount, 1455)]
    [InlineData("chatgpt-oauth", TranslationOAuthFlow.ChatGptAccount, 1455)]
    [InlineData("deepseek", TranslationOAuthFlow.None, 0)]
    [InlineData("ollama", TranslationOAuthFlow.None, 0)]
    public void PresetsDeclareTheirOAuthFlow(string presetId, TranslationOAuthFlow flow, int port)
    {
        var preset = TranslationProviderCatalog.FindById(presetId)!;
        Assert.Equal(flow, preset.OAuthFlow);
        Assert.Equal(flow is TranslationOAuthFlow.TokenDance or TranslationOAuthFlow.OpenRouter, preset.IsApiKeyOAuth);
        Assert.Equal(flow is TranslationOAuthFlow.CodexAccount or TranslationOAuthFlow.ChatGptAccount, preset.IsAccountOAuth);
        Assert.Equal(preset.IsAccountOAuth, preset.Group == TranslationProviderGroup.Account);
        if (flow != TranslationOAuthFlow.None)
            Assert.Equal(port, TranslationOAuthProtocol.GetRequiredLoopbackPort(flow));
    }

    [Fact]
    public void AccountPresetsGetTheirOwnPickerSectionAndBaseUrlsRoundTrip()
    {
        var account = TranslationProviderCatalog.PickerSections().Single(s => s.Section == TranslationPickerSection.Account);
        Assert.Equal(["codex-oauth", "chatgpt-oauth"], account.Presets.Select(p => p.Id));
        foreach (var preset in account.Presets)
            Assert.Equal(preset.Id, TranslationProviderCatalog.MatchByBaseUrl(preset.BaseUrl).Id);
        Assert.Equal("codex-oauth", TranslationProviderCatalog.MatchByBaseUrl("https://chatgpt.com/backend-api/codex/responses").Id);
    }

    [Fact]
    public void OAuthCredentialIsNeverSentAsAPlainApiKey()
    {
        var stored = TranslationOAuthProtocol.EncodeCredentials(new OAuthAccountCredentials(OAuthAccountKind.Codex, "", "a", "r", Now));
        Assert.Null(TranslationProviderCatalog.ResolveEffectiveApiKey("https://api.deepseek.com", stored, _ => null));
        Assert.Equal("sk-x", TranslationProviderCatalog.ResolveEffectiveApiKey("https://api.deepseek.com", " sk-x ", _ => null));
    }

    [Fact]
    public void LiveLocalAutoSelectFollowsMagpieThenOllamaPriority()
    {
        LocalServerProbeResult Probe(string id, bool online, params string[] models) => new(id, online, models);

        Assert.Null(TranslationProviderCatalog.SelectPreferredLiveLocalPreset([Probe("magpie", false), Probe("ollama", false)]));

        var ollama = TranslationProviderCatalog.SelectPreferredLiveLocalPreset([Probe("lmstudio", true, "l"), Probe("ollama", true, "qwen3:8b"), Probe("magpie", false)]);
        Assert.Equal("ollama", ollama!.Value.Preset.Id);
        Assert.Equal(["qwen3:8b"], ollama.Value.Models);

        var magpie = TranslationProviderCatalog.SelectPreferredLiveLocalPreset([Probe("ollama", true), Probe("magpie", true, "gpt-4o-mini")]);
        Assert.Equal("magpie", magpie!.Value.Preset.Id);
        Assert.Equal("Magpie", magpie.Value.Preset.ShortDisplayName(chineseUi: true));
    }

    private static string Jwt(JsonObject payload)
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{B64("{\"alg\":\"none\"}")}.{B64(payload.ToJsonString())}.sig";
    }
}
