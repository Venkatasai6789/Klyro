using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Klyro.Core.Authentication;

/// <summary>
/// Pure helper utilities for Google avatar URLs, deterministic local avatar cache keys,
/// safe login_hint URI eligibility, and allowlisted OAuth popup detection.
/// </summary>
public static partial class GoogleAuthHelpers
{
    [GeneratedRegex(@"=s\d+(-c)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex GoogleAvatarSizeSuffixRegex();

    /// <summary>
    /// Upgrades Google usercontent avatar URLs (e.g. `=s96-c`) to a crisp HiDPI size (`=s192-c`).
    /// Leaves non-Google URLs unchanged.
    /// </summary>
    public static string? UpgradeGoogleAvatarUrl(string? photoUrl, int targetSize = 192)
    {
        if (string.IsNullOrWhiteSpace(photoUrl))
        {
            return null;
        }

        string trimmed = photoUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return trimmed;
        }

        if (!uri.Host.EndsWith("googleusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        int clampedSize = Math.Clamp(targetSize, 64, 512);
        if (GoogleAvatarSizeSuffixRegex().IsMatch(trimmed))
        {
            return GoogleAvatarSizeSuffixRegex().Replace(trimmed, $"=s{clampedSize}-c");
        }

        return trimmed;
    }

    /// <summary>
    /// Computes a deterministic local cache filename keyed by SHA-256 of the photo URL.
    /// Changing Google profile photos produces a new filename automatically.
    /// </summary>
    public static string ComputeAvatarCacheFileName(string photoUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(photoUrl);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(photoUrl.Trim()));
        string hex = Convert.ToHexString(hash)[..16].ToLowerInvariant();
        return $"avatar_{hex}.img";
    }

    /// <summary>
    /// Returns true only for initial top-level Google OAuth / Sign-In entry URLs where appending
    /// `login_hint=` is safe and will not disrupt multi-step challenge, consent, or CheckCookie redirects.
    /// </summary>
    public static bool ShouldInjectLoginHint(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return false;
        }

        if (uri.Contains("login_hint=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!parsed.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase) &&
            !parsed.Host.Equals("accounts.google.co.in", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string path = parsed.AbsolutePath.TrimEnd('/').ToLowerInvariant();
        return path == "/o/oauth2/auth" ||
               path == "/o/oauth2/v2/auth" ||
               path == "/servicelogin" ||
               path == "/accountchooser";
    }

    /// <summary>
    /// Returns true if a popup navigation target is an allowlisted Google or assessment OAuth flow
    /// that relies on `window.opener.postMessage` and must be hosted in an in-app popup WebView2.
    /// </summary>
    public static bool IsGoogleOAuthPopupUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return false;
        }

        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string host = parsed.Host.ToLowerInvariant();
        string path = parsed.AbsolutePath.ToLowerInvariant();

        if (host == "accounts.google.com" || host == "accounts.google.co.in" || host == "oauth2.googleapis.com")
        {
            return path.StartsWith("/o/oauth2/") ||
                   path.StartsWith("/signin/") ||
                   path.StartsWith("/v3/signin/") ||
                   path.StartsWith("/servicelogin") ||
                   path.StartsWith("/accountchooser") ||
                   path.StartsWith("/gsi/");
        }

        // Assessment platform OAuth launch endpoints that immediately redirect to Google in a popup
        if (host.EndsWith("codechef.com", StringComparison.OrdinalIgnoreCase))
        {
            return path.Contains("oauth") || path.Contains("google") || path.Contains("login") || path.Contains("auth");
        }

        return false;
    }
}
