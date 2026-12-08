/**
 * [INPUT]: 依赖 System.Net.Sockets.TcpListener、System.Net.Http、Windows.Security.Credentials.PasswordVault、
 *          Rockshot.Core.Translate.TranslationOAuthProtocol、Infrastructure（ShellOpen、L10n、Log）与 Translate/TranslationService
 * [OUTPUT]: TranslationOAuthService（SignInWithBrowserAsync 环回监听与 PKCE 令牌交换、GetFreshAccountCredentialsAsync 互斥刷新与回写凭据库）
 * [POS]: 浏览器一键授权与账号登录的 I/O 壳层，严守 App → Core 边界：纯协议在 TranslationOAuthProtocol，本类只管端口监听、唤起浏览器、HTTP 交换与旋转刷新落库。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Translate;
using Windows.Security.Credentials;

namespace Rockshot.App.Translate;

internal static class TranslationOAuthService
{
    private const string HostVaultResource = "Rockshot.Translate.Endpoint";
    private const string HostVaultUser = "chatgpt_agent_host_id";
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(10);
    private static readonly HttpClient OAuthHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);
    private static string? fallbackHostId;

    static TranslationOAuthService() => OAuthHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Rockshot-Windows");

    public static async Task<OAuthCompletionResult> SignInWithBrowserAsync(
        TranslationOAuthFlow flow,
        CancellationToken cancellationToken = default)
    {
        var requiredPort = TranslationOAuthProtocol.GetRequiredLoopbackPort(flow);
        var listener = new TcpListener(IPAddress.Loopback, requiredPort);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            throw new InvalidOperationException(string.Format(L10n.T("translate.oauthPortBusy"), requiredPort));
        }

        try
        {
            var boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            var hostId = flow == TranslationOAuthFlow.ChatGptAccount ? GetOrCreateAgentHostId() : null;
            var session = TranslationOAuthProtocol.CreateSession(flow, boundPort, hostId);

            Log.Info($"Starting OAuth browser sign-in flow={flow} port={boundPort}");
            ShellOpen.OpenUrl(session.AuthorizeUrl);

            var callbackUrl = await WaitForCallbackAsync(listener, boundPort, cancellationToken);
            var parsed = TranslationOAuthProtocol.ParseCallbackAndBuildExchange(session, callbackUrl);
            if (!parsed.IsSuccess || parsed.Exchange is null)
                throw MapProtocolError(parsed.ErrorKind, parsed.ErrorDetail);

            var (statusCode, body) = await SendExchangeAsync(parsed.Exchange, cancellationToken);
            if (statusCode is < 200 or >= 300)
            {
                var reason = TranslationOAuthProtocol.ExtractErrorDetail(body);
                throw new InvalidOperationException(string.Format(L10n.T("translate.oauthExchangeFailed"), statusCode, reason));
            }

            var completed = TranslationOAuthProtocol.CompleteExchange(parsed.Exchange, body);
            if (!completed.IsSuccess)
                throw MapProtocolError(completed.ErrorKind, completed.ErrorDetail);

            return completed;
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
    }

    public static async Task<OAuthAccountCredentials> GetFreshAccountCredentialsAsync(
        string? storedKey,
        CancellationToken cancellationToken = default)
    {
        var credentials = TranslationOAuthProtocol.TryDecodeCredentials(storedKey)
            ?? throw new InvalidOperationException(L10n.T("translate.oauthExpired"));

        if (!TranslationOAuthProtocol.NeedsRefresh(credentials))
            return credentials;

        await RefreshLock.WaitAsync(cancellationToken);
        try
        {
            if (TranslationOAuthProtocol.TryDecodeCredentials(TranslationService.ApiKey) is { } latest
                && latest.Kind == credentials.Kind
                && !TranslationOAuthProtocol.NeedsRefresh(latest))
            {
                return latest;
            }

            var refreshSpec = TranslationOAuthProtocol.BuildRefreshRequest(credentials);
            var (statusCode, body) = await SendExchangeAsync(refreshSpec, cancellationToken);
            if (statusCode is 400 or 401)
                throw new InvalidOperationException(L10n.T("translate.oauthExpired"));
            if (statusCode is < 200 or >= 300)
            {
                var reason = TranslationOAuthProtocol.ExtractErrorDetail(body);
                throw new InvalidOperationException(string.Format(L10n.T("translate.oauthExchangeFailed"), statusCode, reason));
            }

            var refreshed = TranslationOAuthProtocol.ParseRefreshResponse(credentials, body)
                ?? throw new InvalidOperationException(L10n.T("translate.oauthExpired"));

            TranslationService.ApiKey = TranslationOAuthProtocol.EncodeCredentials(refreshed);
            return refreshed;
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    private static async Task<string> WaitForCallbackAsync(
        TcpListener listener,
        int boundPort,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(SignInTimeout);
        await using var stopRegistration = timeoutCts.Token.Register(() =>
        {
            try { listener.Stop(); } catch { }
        });

        while (true)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(timeoutCts.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException(cancellationToken);
                if (timeoutCts.IsCancellationRequested)
                    throw new InvalidOperationException(L10n.T("translate.oauthTimeout"));
                throw;
            }

            using (client)
            {
                await using var stream = client.GetStream();
                var target = await ReadRequestTargetAsync(stream, timeoutCts.Token);
                if (!TranslationOAuthProtocol.IsCallbackRequestTarget(target))
                {
                    var notFound = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    try
                    {
                        await stream.WriteAsync(notFound, CancellationToken.None);
                        await stream.FlushAsync(CancellationToken.None);
                    }
                    catch { }
                    continue;
                }

                var doneText = WebUtility.HtmlEncode(L10n.T("translate.oauthBrowserDone"));
                var html = $"<!doctype html><meta charset=\"utf-8\"><title>Rockshot</title><body style=\"font:15px 'Segoe UI',system-ui,sans-serif;display:grid;place-items:center;height:90vh;color:#222\"><p>{doneText}</p></body>";
                var htmlBytes = Encoding.UTF8.GetBytes(html);
                var headerBytes = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {htmlBytes.Length}\r\nConnection: close\r\n\r\n");

                try
                {
                    await stream.WriteAsync(headerBytes, CancellationToken.None);
                    await stream.WriteAsync(htmlBytes, CancellationToken.None);
                    await stream.FlushAsync(CancellationToken.None);
                }
                catch { }

                return $"http://127.0.0.1:{boundPort}{target}";
            }
        }
    }

    private static async Task<string> ReadRequestTargetAsync(NetworkStream stream, CancellationToken token)
    {
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        readCts.CancelAfter(TimeSpan.FromSeconds(5));

        var buffer = new byte[8192];
        var total = 0;
        try
        {
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), readCts.Token);
                if (read <= 0) break;
                total += read;
                if (ContainsLineBreak(buffer.AsSpan(0, total)))
                    break;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException && !token.IsCancellationRequested)
        {
        }

        if (total <= 0) return "/";
        var text = Encoding.UTF8.GetString(buffer, 0, total);
        var lineEnd = text.IndexOfAny(['\r', '\n']);
        var firstLine = lineEnd >= 0 ? text[..lineEnd] : text;
        var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[1] : "/";
    }

    private static bool ContainsLineBreak(ReadOnlySpan<byte> span) =>
        span.IndexOf((byte)'\n') >= 0;

    private static async Task<(int StatusCode, string Body)> SendExchangeAsync(
        OAuthHttpExchangeSpec spec,
        CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, spec.TokenUrl);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Content = spec.PayloadKind == OAuthExchangePayloadKind.Json
            ? new StringContent(spec.JsonBody ?? "{}", Encoding.UTF8, "application/json")
            : new FormUrlEncodedContent(spec.FormFields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

        using var response = await OAuthHttp.SendAsync(request, token);
        var body = await response.Content.ReadAsStringAsync(token);
        return ((int)response.StatusCode, body);
    }

    private static InvalidOperationException MapProtocolError(OAuthErrorKind kind, string? detail) => kind switch
    {
        OAuthErrorKind.StateMismatch => new InvalidOperationException(L10n.T("translate.oauthStateMismatch")),
        OAuthErrorKind.MissingDirectPlanScope => new InvalidOperationException(L10n.T("translate.oauthNoDirectPlan")),
        OAuthErrorKind.ProviderError when !string.IsNullOrWhiteSpace(detail) => new InvalidOperationException(detail),
        _ => new InvalidOperationException(!string.IsNullOrWhiteSpace(detail) ? detail : L10n.T("translate.oauthIncomplete")),
    };

    private static string GetOrCreateAgentHostId()
    {
        try
        {
            var vault = new PasswordVault();
            try
            {
                var existing = vault.Retrieve(HostVaultResource, HostVaultUser);
                existing.RetrievePassword();
                if (!string.IsNullOrWhiteSpace(existing.Password) && existing.Password.StartsWith("urn:uuid:", StringComparison.Ordinal))
                    return existing.Password;
            }
            catch { }

            var generated = $"urn:uuid:{Guid.NewGuid():D}";
            vault.Add(new PasswordCredential(HostVaultResource, HostVaultUser, generated));
            return generated;
        }
        catch
        {
            return fallbackHostId ??= $"urn:uuid:{Guid.NewGuid():D}";
        }
    }
}
