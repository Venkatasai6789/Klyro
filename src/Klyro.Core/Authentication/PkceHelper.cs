using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Klyro.Core.Authentication;

/// <summary>
/// Implements RFC 7636 (PKCE S256), CSRF state generation, OpenID Connect ID Token verification,
/// OAuth 2.0 authorization code exchange, silent refresh, and token revocation.
/// </summary>
public static class PkceHelper
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    /// <summary>
    /// Generates a cryptographically random PKCE code verifier (RFC 7636 Section 4.1).
    /// Defaults to 32 bytes of entropy (yielding 43 URL-safe characters).
    /// </summary>
    public static string GenerateCodeVerifier(int byteCount = 32)
    {
        if (byteCount < 32 || byteCount > 96)
        {
            byteCount = 32;
        }

        byte[] bytes = new byte[byteCount];
        RandomNumberGenerator.Fill(bytes);
        return Base64UrlEncode(bytes);
    }

    /// <summary>
    /// Generates a cryptographically random OAuth 2.0 CSRF state token.
    /// </summary>
    public static string GenerateState(int byteCount = 32)
    {
        if (byteCount < 16 || byteCount > 64)
        {
            byteCount = 32;
        }

        byte[] bytes = new byte[byteCount];
        RandomNumberGenerator.Fill(bytes);
        return Base64UrlEncode(bytes);
    }

    /// <summary>
    /// Generates the SHA-256 PKCE code challenge from a code verifier (RFC 7636 Section 4.2).
    /// code_challenge = Base64Url(SHA256(ASCII(code_verifier)))
    /// </summary>
    public static string GenerateCodeChallenge(string codeVerifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(codeVerifier);
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncode(hash);
    }

    /// <summary>
    /// Encodes arbitrary bytes to a URL-safe Base64 string without '=' padding.
    /// </summary>
    public static string Base64UrlEncode(byte[] input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Convert.ToBase64String(input)
            .Replace("+", "-")
            .Replace("/", "_")
            .TrimEnd('=');
    }

    /// <summary>
    /// Decodes a URL-safe Base64 string (with or without padding) back to raw bytes.
    /// </summary>
    public static byte[] Base64UrlDecode(string input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);

        string incoming = input.Replace('-', '+').Replace('_', '/');
        switch (incoming.Length % 4)
        {
            case 2: incoming += "=="; break;
            case 3: incoming += "="; break;
        }

        return Convert.FromBase64String(incoming);
    }

    /// <summary>
    /// Decodes and validates claims from a Google OpenID Connect ID Token (JWT).
    /// Verifies issuer (`iss`) and audience (`aud`, when expectedClientId is supplied).
    /// </summary>
    public static AuthenticatedUser ParseGoogleIdToken(string idTokenJwt, string? expectedClientId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idTokenJwt);

        var parts = idTokenJwt.Split('.');
        if (parts.Length < 2)
        {
            throw new FormatException("Invalid JWT token: Expected at least header and payload parts.");
        }

        byte[] payloadBytes = Base64UrlDecode(parts[1]);
        string json = Encoding.UTF8.GetString(payloadBytes);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string iss = GetStringProperty(root, "iss");
        if (!string.IsNullOrWhiteSpace(iss) &&
            !string.Equals(iss, "https://accounts.google.com", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(iss, "accounts.google.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unexpected Google ID token issuer '{iss}'.");
        }

        if (!string.IsNullOrWhiteSpace(expectedClientId))
        {
            string aud = GetStringProperty(root, "aud");
            if (!string.Equals(aud, expectedClientId.Trim(), StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"ID token audience '{aud}' does not match configured client_id.");
            }
        }

        string sub = GetStringProperty(root, "sub");
        string email = GetStringProperty(root, "email");
        string name = GetStringProperty(root, "name");
        string givenName = GetStringProperty(root, "given_name");
        string familyName = GetStringProperty(root, "family_name");
        string picture = GetStringProperty(root, "picture");
        string hd = GetStringProperty(root, "hd");
        bool emailVerified = root.TryGetProperty("email_verified", out var ev) &&
                             (ev.ValueKind == JsonValueKind.True ||
                              (ev.ValueKind == JsonValueKind.String && bool.TryParse(ev.GetString(), out var parsedBool) && parsedBool));

        return new AuthenticatedUser
        {
            Id = !string.IsNullOrWhiteSpace(sub) ? sub : Guid.NewGuid().ToString("N"),
            GoogleSub = sub,
            Email = email,
            DisplayName = GoogleIdentityValidator.FormatCleanDisplayName(name, email),
            GivenName = givenName,
            FamilyName = familyName,
            PhotoUrl = !string.IsNullOrWhiteSpace(picture) ? picture : null,
            VerifiedEmail = emailVerified,
            HostedDomain = !string.IsNullOrWhiteSpace(hd) ? hd : null,
            AuthenticatedAt = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Exchanges a Google OAuth 2.0 authorization code + PKCE verifier for tokens and a verified user profile.
    /// </summary>
    public static async Task<GoogleOAuthTokenResult?> ExchangeCodeForSessionAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        GoogleOAuthConfiguration config,
        CancellationToken ct = default,
        HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(codeVerifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);
        ArgumentNullException.ThrowIfNull(config);

        if (!config.HasValidClientId)
        {
            return null;
        }

        var client = httpClient ?? SharedHttpClient;

        try
        {
            var parameters = new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = config.ClientId,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = codeVerifier
            };

            if (!string.IsNullOrWhiteSpace(config.ClientSecret))
            {
                parameters["client_secret"] = config.ClientSecret;
            }

            using var content = new FormUrlEncodedContent(parameters);
            using var response = await client.PostAsync(config.TokenEndpoint, content, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string responseJson = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(responseJson);
            var root = doc.RootElement;

            string accessToken = GetStringProperty(root, "access_token");
            string? refreshToken = GetOptionalStringProperty(root, "refresh_token");
            string? idToken = GetOptionalStringProperty(root, "id_token");
            string scope = GetStringProperty(root, "scope");
            int expiresIn = root.TryGetProperty("expires_in", out var expProp) && expProp.TryGetInt32(out var secs)
                ? secs
                : 3600;
            DateTimeOffset expiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn));

            AuthenticatedUser? user = null;
            if (!string.IsNullOrWhiteSpace(idToken))
            {
                user = ParseGoogleIdToken(idToken, config.ClientId);
            }

            if ((user == null || !GoogleIdentityValidator.IsValidGoogleEmail(user.Email)) &&
                !string.IsNullOrWhiteSpace(accessToken))
            {
                user = await FetchUserInfoAsync(accessToken, client, ct);
            }

            if (user == null || !GoogleIdentityValidator.IsValidGoogleEmail(user.Email))
            {
                return null;
            }

            return new GoogleOAuthTokenResult
            {
                User = user,
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                IdToken = idToken,
                AccessTokenExpiresAtUtc = expiresAtUtc,
                Scope = scope
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Silently refreshes an access token using a persisted refresh token.
    /// Distinguishes Google revocation (`invalid_grant`) from transient offline/network errors.
    /// </summary>
    public static async Task<OAuthTokenRefreshOutcome> RefreshAccessTokenAsync(
        string refreshToken,
        GoogleOAuthConfiguration config,
        CancellationToken ct = default,
        HttpClient? httpClient = null)
    {
        if (string.IsNullOrWhiteSpace(refreshToken) || config == null || !config.HasValidClientId)
        {
            return OAuthTokenRefreshOutcome.NotConfigured("OAuth client or refresh token is unavailable.");
        }

        var client = httpClient ?? SharedHttpClient;

        try
        {
            var parameters = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = config.ClientId
            };

            if (!string.IsNullOrWhiteSpace(config.ClientSecret))
            {
                parameters["client_secret"] = config.ClientSecret;
            }

            using var content = new FormUrlEncodedContent(parameters);
            using var response = await client.PostAsync(config.TokenEndpoint, content, ct);
            string body = await response.Content.ReadAsStringAsync(ct);

            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                string accessToken = GetStringProperty(root, "access_token");
                string? rotatedRefresh = GetOptionalStringProperty(root, "refresh_token");
                string? idToken = GetOptionalStringProperty(root, "id_token");
                int expiresIn = root.TryGetProperty("expires_in", out var expProp) && expProp.TryGetInt32(out var secs)
                    ? secs
                    : 3600;
                DateTimeOffset expiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn));

                AuthenticatedUser? refreshedUser = null;
                if (!string.IsNullOrWhiteSpace(idToken))
                {
                    try
                    {
                        refreshedUser = ParseGoogleIdToken(idToken, config.ClientId);
                    }
                    catch { }
                }

                return OAuthTokenRefreshOutcome.Succeeded(accessToken, rotatedRefresh, idToken, expiresAtUtc, refreshedUser);
            }

            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                try
                {
                    using var errDoc = JsonDocument.Parse(body);
                    string errorCode = GetStringProperty(errDoc.RootElement, "error");
                    if (string.Equals(errorCode, "invalid_grant", StringComparison.OrdinalIgnoreCase))
                    {
                        return OAuthTokenRefreshOutcome.Revoked("Google refresh token was revoked or expired (invalid_grant).");
                    }
                }
                catch { }
            }

            return OAuthTokenRefreshOutcome.TransientError($"Token refresh returned HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return OAuthTokenRefreshOutcome.TransientError(ex.Message);
        }
        catch (Exception ex)
        {
            return OAuthTokenRefreshOutcome.TransientError(ex.Message);
        }
    }

    /// <summary>
    /// Best-effort revocation of a Google OAuth token on Sign Out or Account Switch.
    /// Never throws; completes rapidly even when offline.
    /// </summary>
    public static async Task<bool> RevokeTokenAsync(
        string? token,
        CancellationToken ct = default,
        HttpClient? httpClient = null)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var client = httpClient ?? SharedHttpClient;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = token
            });
            using var response = await client.PostAsync(GoogleOAuthConfiguration.DefaultRevocationEndpoint, content, linkedCts.Token);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<AuthenticatedUser?> FetchUserInfoAsync(string accessToken, HttpClient client, CancellationToken ct)
    {
        using var userinfoReq = new HttpRequestMessage(HttpMethod.Get, GoogleOAuthConfiguration.DefaultUserInfoEndpoint);
        userinfoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var userinfoResp = await client.SendAsync(userinfoReq, ct);

        if (!userinfoResp.IsSuccessStatusCode)
        {
            return null;
        }

        string userinfoJson = await userinfoResp.Content.ReadAsStringAsync(ct);
        using var uiDoc = JsonDocument.Parse(userinfoJson);
        var uiRoot = uiDoc.RootElement;

        string sub = GetStringProperty(uiRoot, "sub");
        string email = GetStringProperty(uiRoot, "email");
        string name = GetStringProperty(uiRoot, "name");

        return new AuthenticatedUser
        {
            Id = !string.IsNullOrWhiteSpace(sub) ? sub : Guid.NewGuid().ToString("N"),
            GoogleSub = sub,
            Email = email,
            DisplayName = GoogleIdentityValidator.FormatCleanDisplayName(name, email),
            GivenName = GetOptionalStringProperty(uiRoot, "given_name"),
            FamilyName = GetOptionalStringProperty(uiRoot, "family_name"),
            PhotoUrl = GetOptionalStringProperty(uiRoot, "picture"),
            HostedDomain = GetOptionalStringProperty(uiRoot, "hd"),
            AuthenticatedAt = DateTime.UtcNow
        };
    }

    private static string GetStringProperty(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString() ?? string.Empty;
        }
        return string.Empty;
    }

    private static string? GetOptionalStringProperty(JsonElement element, string propertyName)
    {
        string value = GetStringProperty(element, propertyName);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
