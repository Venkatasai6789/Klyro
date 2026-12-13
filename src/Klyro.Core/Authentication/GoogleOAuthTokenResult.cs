using System;

namespace Klyro.Core.Authentication;

/// <summary>
/// Verified result of a Google OAuth 2.0 authorization code exchange (RFC 8252 + RFC 7636).
/// </summary>
public sealed class GoogleOAuthTokenResult
{
    public required AuthenticatedUser User { get; init; }
    public string AccessToken { get; init; } = string.Empty;
    public string? RefreshToken { get; init; }
    public string? IdToken { get; init; }
    public DateTimeOffset AccessTokenExpiresAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public string Scope { get; init; } = string.Empty;
}

/// <summary>
/// Outcome status when silently refreshing a persisted Google OAuth session on startup.
/// </summary>
public enum OAuthTokenRefreshStatus
{
    Refreshed,
    RevokedInvalidGrant,
    TransientNetworkError,
    NotConfigured
}

/// <summary>
/// Result of attempting to refresh an existing Google OAuth refresh token.
/// </summary>
public sealed class OAuthTokenRefreshOutcome
{
    public OAuthTokenRefreshStatus Status { get; init; }
    public string? AccessToken { get; init; }
    public string? RefreshToken { get; init; }
    public string? IdToken { get; init; }
    public DateTimeOffset? AccessTokenExpiresAtUtc { get; init; }
    public AuthenticatedUser? RefreshedUser { get; init; }
    public string? ErrorDetail { get; init; }

    public static OAuthTokenRefreshOutcome Succeeded(
        string accessToken,
        string? refreshToken,
        string? idToken,
        DateTimeOffset expiresAtUtc,
        AuthenticatedUser? refreshedUser) => new()
        {
            Status = OAuthTokenRefreshStatus.Refreshed,
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            IdToken = idToken,
            AccessTokenExpiresAtUtc = expiresAtUtc,
            RefreshedUser = refreshedUser
        };

    public static OAuthTokenRefreshOutcome Revoked(string? detail = null) => new()
    {
        Status = OAuthTokenRefreshStatus.RevokedInvalidGrant,
        ErrorDetail = detail
    };

    public static OAuthTokenRefreshOutcome TransientError(string? detail = null) => new()
    {
        Status = OAuthTokenRefreshStatus.TransientNetworkError,
        ErrorDetail = detail
    };

    public static OAuthTokenRefreshOutcome NotConfigured(string? detail = null) => new()
    {
        Status = OAuthTokenRefreshStatus.NotConfigured,
        ErrorDetail = detail
    };
}
