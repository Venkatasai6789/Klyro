using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Authentication;

namespace Klyro_App;

public enum GoogleExternalAuthStatus
{
    Success,
    Cancelled,
    TimedOut,
    AccessDenied,
    NotConfigured,
    Failed
}

public sealed class GoogleExternalAuthOutcome
{
    public GoogleExternalAuthStatus Status { get; init; }
    public GoogleOAuthTokenResult? Session { get; init; }
    public string? ErrorMessage { get; init; }

    public static GoogleExternalAuthOutcome Succeeded(GoogleOAuthTokenResult session) => new()
    {
        Status = GoogleExternalAuthStatus.Success,
        Session = session
    };

    public static GoogleExternalAuthOutcome Cancelled() => new()
    {
        Status = GoogleExternalAuthStatus.Cancelled,
        ErrorMessage = "Sign-in was cancelled."
    };

    public static GoogleExternalAuthOutcome TimedOut() => new()
    {
        Status = GoogleExternalAuthStatus.TimedOut,
        ErrorMessage = "Google sign-in timed out before completing in your browser. Please try again."
    };

    public static GoogleExternalAuthOutcome AccessDenied(string? detail = null) => new()
    {
        Status = GoogleExternalAuthStatus.AccessDenied,
        ErrorMessage = string.IsNullOrWhiteSpace(detail)
            ? "Google sign-in was cancelled or denied in your browser."
            : detail
    };

    public static GoogleExternalAuthOutcome NotConfigured(string detail) => new()
    {
        Status = GoogleExternalAuthStatus.NotConfigured,
        ErrorMessage = detail
    };

    public static GoogleExternalAuthOutcome Failed(string detail) => new()
    {
        Status = GoogleExternalAuthStatus.Failed,
        ErrorMessage = detail
    };
}

/// <summary>
/// Antigravity-aligned RFC 8252 + RFC 7636 external-browser Google OAuth 2.0 PKCE service.
/// Binds an OS-assigned ephemeral loopback port on 127.0.0.1, opens the system default browser
/// directly to Google's authorization endpoint, validates a strictly one-shot GET /auth/callback
/// with constant-time CSRF state verification, exchanges the authorization code for tokens,
/// and returns focus to Klyro automatically.
/// </summary>
public sealed class GoogleExternalOAuthService : IDisposable
{
    private readonly object _sync = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _activeCts;
    private bool _userCancelled;
    private bool _isDisposed;

    public string? CurrentAuthorizationUrl { get; private set; }
    public bool IsListening => _listener?.IsListening ?? false;

    public async Task<GoogleExternalAuthOutcome> StartSignInAsync(
        GoogleOAuthConfiguration config,
        TimeSpan timeout,
        CancellationToken externalCt = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!config.HasValidClientId)
        {
            return GoogleExternalAuthOutcome.NotConfigured(
                "Google OAuth Desktop credentials are not configured. Add your Client ID and Client Secret to config/oauth.local.json or set KLYRO_GOOGLE_CLIENT_ID and KLYRO_GOOGLE_CLIENT_SECRET.");
        }

        StopActiveAttempt(markUserCancelled: false);

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt, timeoutCts.Token);

        lock (_sync)
        {
            if (_isDisposed)
            {
                return GoogleExternalAuthOutcome.Cancelled();
            }
            _userCancelled = false;
            _activeCts = linkedCts;
        }

        string codeVerifier = PkceHelper.GenerateCodeVerifier();
        string codeChallenge = PkceHelper.GenerateCodeChallenge(codeVerifier);
        string expectedState = PkceHelper.GenerateState();

        HttpListener? listener = null;
        int boundPort = 0;

        for (int attempt = 0; attempt < 5; attempt++)
        {
            int candidatePort = AllocateEphemeralLoopbackPort();
            var candidateListener = new HttpListener();
            candidateListener.Prefixes.Add($"http://127.0.0.1:{candidatePort}/");

            try
            {
                candidateListener.Start();
                listener = candidateListener;
                boundPort = candidatePort;
                break;
            }
            catch (Exception ex)
            {
                try { candidateListener.Close(); } catch { }
                Log($"Ephemeral loopback bind retry #{attempt + 1} on port {candidatePort}: {ex.Message}");
            }
        }

        if (listener == null || boundPort < 1024)
        {
            return GoogleExternalAuthOutcome.Failed("Unable to bind a local loopback callback listener for Google sign-in.");
        }

        string redirectUri = $"http://127.0.0.1:{boundPort}{GoogleOAuthConfiguration.DefaultCallbackPath}";
        string authorizationUrl;
        try
        {
            authorizationUrl = config.BuildAuthorizationUrl(redirectUri, codeChallenge, expectedState);
        }
        catch (Exception ex)
        {
            try { listener.Close(); } catch { }
            return GoogleExternalAuthOutcome.NotConfigured(ex.Message);
        }

        lock (_sync)
        {
            _listener = listener;
            CurrentAuthorizationUrl = authorizationUrl;
        }

        Log($"Started one-shot loopback OAuth listener on {redirectUri}");

        using var reg = linkedCts.Token.Register(() =>
        {
            try { listener.Stop(); } catch { }
        });

        // Launch the system default browser with Google's official OAuth URL
        if (!TryLaunchExternalBrowser(authorizationUrl))
        {
            StopActiveAttempt(markUserCancelled: false);
            return GoogleExternalAuthOutcome.Failed("Could not open your default web browser for Google sign-in.");
        }

        try
        {
            return await WaitForSingleCallbackAsync(
                listener,
                expectedState,
                codeVerifier,
                redirectUri,
                config,
                linkedCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (timeoutCts.IsCancellationRequested && !_userCancelled && !externalCt.IsCancellationRequested)
            {
                Log("OAuth callback timed out.");
                return GoogleExternalAuthOutcome.TimedOut();
            }

            Log("OAuth callback cancelled.");
            return GoogleExternalAuthOutcome.Cancelled();
        }
        catch (HttpListenerException) when (linkedCts.IsCancellationRequested || _userCancelled)
        {
            if (timeoutCts.IsCancellationRequested && !_userCancelled && !externalCt.IsCancellationRequested)
            {
                return GoogleExternalAuthOutcome.TimedOut();
            }
            return GoogleExternalAuthOutcome.Cancelled();
        }
        catch (ObjectDisposedException) when (linkedCts.IsCancellationRequested || _userCancelled)
        {
            return GoogleExternalAuthOutcome.Cancelled();
        }
        catch (Exception ex)
        {
            Log($"OAuth callback listener error: {ex.Message}");
            return GoogleExternalAuthOutcome.Failed("An unexpected error occurred while waiting for Google sign-in.");
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_listener, listener))
                {
                    _listener = null;
                }
                if (ReferenceEquals(_activeCts, linkedCts))
                {
                    _activeCts = null;
                }
                CurrentAuthorizationUrl = null;
            }
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }
        }
    }

    public bool ReopenActiveAuthorizationUrl()
    {
        string? url = CurrentAuthorizationUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        return TryLaunchExternalBrowser(url);
    }

    public void Cancel()
    {
        StopActiveAttempt(markUserCancelled: true);
    }

    private void StopActiveAttempt(bool markUserCancelled)
    {
        HttpListener? listenerToClose;
        CancellationTokenSource? ctsToCancel;

        lock (_sync)
        {
            if (markUserCancelled)
            {
                _userCancelled = true;
            }
            listenerToClose = _listener;
            _listener = null;
            ctsToCancel = _activeCts;
            _activeCts = null;
            CurrentAuthorizationUrl = null;
        }

        try { ctsToCancel?.Cancel(); } catch { }
        try { listenerToClose?.Stop(); } catch { }
        try { listenerToClose?.Close(); } catch { }
    }

    private async Task<GoogleExternalAuthOutcome> WaitForSingleCallbackAsync(
        HttpListener listener,
        string expectedState,
        string codeVerifier,
        string redirectUri,
        GoogleOAuthConfiguration config,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context = await listener.GetContextAsync().WaitAsync(ct);
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;

            string path = request.Url?.AbsolutePath ?? string.Empty;
            string[]? states = request.QueryString.GetValues("state");

            bool isValidRoute =
                string.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(path, GoogleOAuthConfiguration.DefaultCallbackPath, StringComparison.Ordinal) &&
                states is { Length: 1 } &&
                FixedTimeEqualsUtf8(states[0], expectedState);

            if (!isValidRoute)
            {
                WriteTextResponse(response, HttpStatusCode.NotFound, "Not found\n");
                continue;
            }

            // RFC 9207 issuer check when `iss` is present
            string[]? issuers = request.QueryString.GetValues("iss");
            if (issuers != null && issuers.Length > 0 && !IsAllowedGoogleIssuer(issuers))
            {
                Log("Rejected OAuth callback with unexpected issuer parameter.");
                WriteHtmlResponse(
                    response,
                    HttpStatusCode.BadRequest,
                    BuildResultPage(
                        isSuccess: false,
                        title: "Sign-in could not be verified",
                        subtitle: "This callback did not originate from Google Accounts. Return to Klyro and try again.",
                        accountName: null,
                        accountEmail: null));
                return GoogleExternalAuthOutcome.Failed("Sign-in response came from an unexpected issuer.");
            }

            // Handle explicit Google error (e.g., user clicked Cancel -> access_denied)
            string? oauthError = request.QueryString["error"];
            if (!string.IsNullOrWhiteSpace(oauthError))
            {
                string? errorDesc = request.QueryString["error_description"];
                Log($"OAuth callback returned error '{oauthError}'.");
                WriteHtmlResponse(
                    response,
                    HttpStatusCode.OK,
                    BuildResultPage(
                        isSuccess: false,
                        title: "Sign-in cancelled",
                        subtitle: "You can close this tab and return to Klyro to try again.",
                        accountName: null,
                        accountEmail: null));

                try { App.BringToFront(); } catch { }

                return string.Equals(oauthError, "access_denied", StringComparison.OrdinalIgnoreCase)
                    ? GoogleExternalAuthOutcome.AccessDenied()
                    : GoogleExternalAuthOutcome.Failed(string.IsNullOrWhiteSpace(errorDesc)
                        ? $"Google sign-in returned an error ({oauthError})."
                        : errorDesc);
            }

            string[]? codes = request.QueryString.GetValues("code");
            if (codes is not { Length: 1 } || string.IsNullOrWhiteSpace(codes[0]))
            {
                WriteHtmlResponse(
                    response,
                    HttpStatusCode.BadRequest,
                    BuildResultPage(
                        isSuccess: false,
                        title: "Sign-in incomplete",
                        subtitle: "Google did not return an authorization code. Please return to Klyro and try again.",
                        accountName: null,
                        accountEmail: null));
                return GoogleExternalAuthOutcome.Failed("Google did not return an authorization code.");
            }

            GoogleOAuthTokenResult? session = await PkceHelper.ExchangeCodeForSessionAsync(
                codes[0],
                codeVerifier,
                redirectUri,
                config,
                ct);

            if (session == null || !GoogleIdentityValidator.IsValidGoogleEmail(session.User.Email))
            {
                Log("OAuth authorization code exchange failed.");
                WriteHtmlResponse(
                    response,
                    HttpStatusCode.BadGateway,
                    BuildResultPage(
                        isSuccess: false,
                        title: "Verification failed",
                        subtitle: "Klyro could not complete token exchange with Google. Check your OAuth Client ID/Secret and try again.",
                        accountName: null,
                        accountEmail: null));

                try { App.BringToFront(); } catch { }

                return GoogleExternalAuthOutcome.Failed("Failed to verify your Google account token with Google.");
            }

            WriteHtmlResponse(
                response,
                HttpStatusCode.OK,
                BuildResultPage(
                    isSuccess: true,
                    title: "Authentication Successful",
                    subtitle: "Your Google account has been verified. You can close this tab and return to Klyro.",
                    accountName: session.User.DisplayName,
                    accountEmail: session.User.Email));

            Log($"OAuth completed cleanly for {session.User.Email} (hasRefreshToken={!string.IsNullOrWhiteSpace(session.RefreshToken)}).");
            return GoogleExternalAuthOutcome.Succeeded(session);
        }

        return GoogleExternalAuthOutcome.Cancelled();
    }

    private static bool IsAllowedGoogleIssuer(string[] issuers)
    {
        if (issuers.Length != 1)
        {
            return false;
        }

        if (!Uri.TryCreate(issuers[0], UriKind.Absolute, out var uri))
        {
            return false;
        }

        return string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(uri.Host, "accounts.google.com", StringComparison.OrdinalIgnoreCase) &&
               uri.IsDefaultPort;
    }

    private static bool FixedTimeEqualsUtf8(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
        {
            return false;
        }

        byte[] aBytes = Encoding.UTF8.GetBytes(a);
        byte[] bBytes = Encoding.UTF8.GetBytes(b);
        return aBytes.Length == bBytes.Length && CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
    }

    private static int AllocateEphemeralLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private static bool TryLaunchExternalBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            !string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            Log("Opening external browser for Google OAuth authorization.");
            Process.Start(new ProcessStartInfo
            {
                FileName = parsed.AbsoluteUri,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Log($"ShellExecute browser launch failed ({ex.GetType().Name}). Attempting explorer fallback...");
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = parsed.AbsoluteUri,
                    UseShellExecute = false
                });
                return true;
            }
            catch (Exception exFallback)
            {
                Log($"External browser fallback failed ({exFallback.GetType().Name}).");
                return false;
            }
        }
    }

    private static void ApplySecurityHeaders(HttpListenerResponse response, bool allowInlineScript)
    {
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Pragma"] = "no-cache";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Content-Security-Policy"] = allowInlineScript
            ? "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'"
            : "default-src 'none'; style-src 'unsafe-inline'";
        response.KeepAlive = false;
    }

    private static void WriteTextResponse(HttpListenerResponse response, HttpStatusCode status, string body)
    {
        try
        {
            byte[] buffer = Encoding.UTF8.GetBytes(body);
            ApplySecurityHeaders(response, allowInlineScript: false);
            response.StatusCode = (int)status;
            response.ContentType = "text/plain; charset=utf-8";
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
            response.OutputStream.Close();
        }
        catch { }
    }

    private static void WriteHtmlResponse(HttpListenerResponse response, HttpStatusCode status, string html)
    {
        try
        {
            byte[] buffer = Encoding.UTF8.GetBytes(html);
            ApplySecurityHeaders(response, allowInlineScript: true);
            response.StatusCode = (int)status;
            response.ContentType = "text/html; charset=utf-8";
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
            response.OutputStream.Close();
        }
        catch { }
    }

    private static string BuildResultPage(
        bool isSuccess,
        string title,
        string subtitle,
        string? accountName,
        string? accountEmail)
    {
        string safeTitle = WebUtility.HtmlEncode(title);
        string safeSubtitle = WebUtility.HtmlEncode(subtitle);
        string badgeBg = isSuccess ? "rgba(16, 185, 129, 0.16)" : "rgba(239, 68, 68, 0.16)";
        string badgeColor = isSuccess ? "#10B981" : "#EF4444";
        string badgeGlyph = isSuccess ? "&#10003;" : "&#10005;";

        string accountBlock = !string.IsNullOrWhiteSpace(accountEmail)
            ? $"<div class=\"acct\"><div class=\"acct-name\">{WebUtility.HtmlEncode(accountName ?? string.Empty)}</div><div class=\"acct-email\">{WebUtility.HtmlEncode(accountEmail)}</div></div>"
            : string.Empty;

        string autoCloseScript = isSuccess
            ? "<script>setTimeout(() => { try { window.close(); } catch (e) {} }, 2200);</script>"
            : string.Empty;

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="utf-8" />
                <meta name="viewport" content="width=device-width, initial-scale=1" />
                <title>Klyro — {{safeTitle}}</title>
                <style>
                    * { box-sizing: border-box; }
                    body {
                        margin: 0;
                        min-height: 100vh;
                        display: flex;
                        align-items: center;
                        justify-content: center;
                        padding: 24px;
                        background: #0A0F1A;
                        color: #F8FAFC;
                        font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
                    }
                    .card {
                        width: 100%;
                        max-width: 440px;
                        background: #111827;
                        border: 1px solid #1E293B;
                        border-radius: 18px;
                        padding: 36px 32px;
                        text-align: center;
                        box-shadow: 0 20px 50px rgba(0, 0, 0, 0.55);
                    }
                    .badge {
                        width: 56px;
                        height: 56px;
                        margin: 0 auto 20px auto;
                        border-radius: 28px;
                        display: flex;
                        align-items: center;
                        justify-content: center;
                        font-size: 26px;
                        font-weight: 700;
                        background: {{badgeBg}};
                        color: {{badgeColor}};
                    }
                    h1 { margin: 0 0 10px 0; font-size: 22px; font-weight: 700; color: #F8FAFC; }
                    p { margin: 0 0 20px 0; font-size: 14px; line-height: 1.6; color: #94A3B8; }
                    .acct {
                        background: #0B1220;
                        border: 1px solid #1E293B;
                        border-radius: 12px;
                        padding: 12px 16px;
                        margin: 0 0 20px 0;
                    }
                    .acct-name { font-size: 14px; font-weight: 600; color: #F8FAFC; }
                    .acct-email { font-size: 12.5px; color: #38BDF8; margin-top: 2px; }
                    .btn {
                        display: inline-block;
                        padding: 10px 24px;
                        background: #0066FF;
                        color: #FFFFFF;
                        border: none;
                        border-radius: 999px;
                        font-size: 14px;
                        font-weight: 600;
                        text-decoration: none;
                        cursor: pointer;
                    }
                    .btn:hover { background: #1D4ED8; }
                    .footer {
                        margin-top: 22px;
                        padding-top: 16px;
                        border-top: 1px solid #1E293B;
                        font-size: 12px;
                        color: #64748B;
                    }
                </style>
            </head>
            <body>
                <div class="card">
                    <div class="badge">{{badgeGlyph}}</div>
                    <h1>{{safeTitle}}</h1>
                    {{accountBlock}}
                    <p>{{safeSubtitle}}</p>
                    <button class="btn" onclick="window.close()">Close Tab</button>
                    <div class="footer">Klyro Secure Assessment Browser</div>
                </div>
                {{autoCloseScript}}
            </body>
            </html>
            """;
    }

    private static void Log(string message)
    {
        try
        {
            var localAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klyro");
            Directory.CreateDirectory(localAppData);
            File.AppendAllText(Path.Combine(localAppData, "boot.log"), $"[{DateTime.UtcNow:O}] [GoogleExternalOAuth] {message}\n");
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_isDisposed) return;
            _isDisposed = true;
        }
        StopActiveAttempt(markUserCancelled: true);
    }
}
