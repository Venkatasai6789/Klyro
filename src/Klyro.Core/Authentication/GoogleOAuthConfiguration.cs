using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Klyro.Core.Authentication;

/// <summary>
/// Configuration and strict RFC 8252 + RFC 7636 URL builder for external-browser Google OAuth 2.0 PKCE authentication.
/// Modeled after Antigravity IDE's loopback OAuth URL validation and parameter discipline.
/// </summary>
public sealed partial class GoogleOAuthConfiguration
{
    public const string DefaultAuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string DefaultTokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string DefaultUserInfoEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";
    public const string DefaultRevocationEndpoint = "https://oauth2.googleapis.com/revoke";
    public const string DefaultScopes = "openid email profile";
    public const string DefaultCallbackPath = "/auth/callback";
    public const string DefaultPrompt = "select_account consent";

    [GeneratedRegex(@"^http://(?:127\.0\.0\.1|localhost):([1-9]\d{3,4})/auth/callback$", RegexOptions.Compiled)]
    private static partial Regex LoopbackRedirectRegex();

    public string ClientId { get; set; } = string.Empty;
    public string? ClientSecret { get; set; }
    public string AuthorizationEndpoint { get; set; } = DefaultAuthorizationEndpoint;
    public string TokenEndpoint { get; set; } = DefaultTokenEndpoint;
    public string RevocationEndpoint { get; set; } = DefaultRevocationEndpoint;
    public string Scopes { get; set; } = DefaultScopes;
    public string Prompt { get; set; } = DefaultPrompt;

    /// <summary>
    /// Checks whether a valid, non-placeholder Google Cloud OAuth Desktop Client ID is configured.
    /// </summary>
    public bool HasValidClientId =>
        !string.IsNullOrWhiteSpace(ClientId) &&
        ClientId.EndsWith(".apps.googleusercontent.com", StringComparison.OrdinalIgnoreCase) &&
        !ClientId.Contains("406964657835", StringComparison.OrdinalIgnoreCase) &&
        !ClientId.StartsWith("dummy", StringComparison.OrdinalIgnoreCase) &&
        !ClientId.StartsWith("placeholder", StringComparison.OrdinalIgnoreCase) &&
        !ClientId.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Validates that a redirect URI is a strict RFC 8252 non-privileged loopback callback URL
    /// (`http://127.0.0.1:<1024..65535>/auth/callback` or `http://localhost:<1024..65535>/auth/callback`).
    /// </summary>
    public static bool IsValidLoopbackRedirectUri(string? redirectUri)
    {
        if (string.IsNullOrWhiteSpace(redirectUri))
        {
            return false;
        }

        var match = LoopbackRedirectRegex().Match(redirectUri);
        if (!match.Success)
        {
            return false;
        }

        return int.TryParse(match.Groups[1].Value, out int port) && port >= 1024 && port <= 65535;
    }

    /// <summary>
    /// Loads Google OAuth Desktop credentials with strict precedence:
    /// 1. Environment variables (`KLYRO_GOOGLE_CLIENT_ID`, `KLYRO_GOOGLE_CLIENT_SECRET`, `KLYRO_GOOGLE_SCOPES`)
    /// 2. Explicit configFilePath (when passed)
    /// 3. Gitignored local config (`config/oauth.local.json`)
    /// 4. Standard config files (`config/exam.json`, `config/default.json`, `config/development.json`)
    /// </summary>
    public static GoogleOAuthConfiguration LoadFromEnvironmentOrConfig(string? configFilePath = null)
    {
        var config = new GoogleOAuthConfiguration();

        // 1. Environment variables take highest priority
        string? envClientId = Environment.GetEnvironmentVariable("KLYRO_GOOGLE_CLIENT_ID")?.Trim();
        string? envClientSecret = Environment.GetEnvironmentVariable("KLYRO_GOOGLE_CLIENT_SECRET")?.Trim();
        string? envScopes = Environment.GetEnvironmentVariable("KLYRO_GOOGLE_SCOPES")?.Trim();

        if (!string.IsNullOrWhiteSpace(envClientId))
        {
            config.ClientId = envClientId;
            if (!string.IsNullOrWhiteSpace(envClientSecret))
            {
                config.ClientSecret = envClientSecret;
            }
            if (!string.IsNullOrWhiteSpace(envScopes))
            {
                config.Scopes = envScopes;
            }
            return config;
        }

        // 2. Build ordered candidate file list
        var candidatePaths = new List<string>();
        if (!string.IsNullOrWhiteSpace(configFilePath))
        {
            candidatePaths.Add(configFilePath);
        }
        else
        {
            string[] relativeFiles =
            {
                Path.Combine("config", "oauth.local.json"),
                Path.Combine("config", "exam.json"),
                Path.Combine("config", "default.json"),
                Path.Combine("config", "development.json")
            };

            string[] baseDirs =
            {
                AppContext.BaseDirectory,
                AppDomain.CurrentDomain.BaseDirectory,
                Directory.GetCurrentDirectory()
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rel in relativeFiles)
            {
                foreach (var baseDir in baseDirs)
                {
                    if (string.IsNullOrWhiteSpace(baseDir)) continue;
                    string full = Path.GetFullPath(Path.Combine(baseDir, rel));
                    if (seen.Add(full))
                    {
                        candidatePaths.Add(full);
                    }
                }
            }
        }

        // 3. Read first candidate file with a valid authentication.googleClientId
        foreach (var path in candidatePaths)
        {
            if (TryLoadFromJsonFile(path, config) && config.HasValidClientId)
            {
                return config;
            }
        }

        return config;
    }

    private static bool TryLoadFromJsonFile(string path, GoogleOAuthConfiguration target)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            string json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("authentication", out var authSection) ||
                authSection.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (authSection.TryGetProperty("googleClientId", out var cid) && cid.ValueKind == JsonValueKind.String)
            {
                string val = cid.GetString()?.Trim() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    target.ClientId = val;
                }
            }

            if (authSection.TryGetProperty("googleClientSecret", out var cs) && cs.ValueKind == JsonValueKind.String)
            {
                string? val = cs.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    target.ClientSecret = val;
                }
            }

            if (authSection.TryGetProperty("scopes", out var sc) && sc.ValueKind == JsonValueKind.String)
            {
                string? val = sc.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    target.Scopes = val;
                }
            }

            return !string.IsNullOrWhiteSpace(target.ClientId);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Builds the official Google OAuth 2.0 PKCE authorization URL (RFC 8252 / RFC 7636).
    /// Throws <see cref="InvalidOperationException"/> if no valid Google Cloud Desktop Client ID is configured.
    /// </summary>
    public string BuildAuthorizationUrl(string redirectUri, string codeChallenge, string state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(codeChallenge);
        ArgumentException.ThrowIfNullOrWhiteSpace(state);

        if (!HasValidClientId)
        {
            throw new InvalidOperationException(
                "Google OAuth Desktop Client ID is not configured. Add your credentials to config/oauth.local.json or set KLYRO_GOOGLE_CLIENT_ID and KLYRO_GOOGLE_CLIENT_SECRET.");
        }

        if (!IsValidLoopbackRedirectUri(redirectUri))
        {
            throw new ArgumentException(
                $"Redirect URI '{redirectUri}' must be a valid non-privileged loopback callback (http://127.0.0.1:<1024-65535>/auth/callback).",
                nameof(redirectUri));
        }

        var sb = new StringBuilder();
        sb.Append(AuthorizationEndpoint);
        sb.Append("?client_id=").Append(Uri.EscapeDataString(ClientId));
        sb.Append("&redirect_uri=").Append(Uri.EscapeDataString(redirectUri));
        sb.Append("&response_type=code");
        sb.Append("&scope=").Append(Uri.EscapeDataString(Scopes));
        sb.Append("&code_challenge=").Append(Uri.EscapeDataString(codeChallenge));
        sb.Append("&code_challenge_method=S256");
        sb.Append("&state=").Append(Uri.EscapeDataString(state));
        sb.Append("&access_type=offline");
        sb.Append("&prompt=").Append(Uri.EscapeDataString(string.IsNullOrWhiteSpace(Prompt) ? DefaultPrompt : Prompt));

        return sb.ToString();
    }
}
