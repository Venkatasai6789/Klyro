using System;
using System.Collections.Generic;
using System.Linq;

namespace Klyro.Core.Browser;

/// <summary>
/// Represents a single student-facing exam website entry shown on the Klyro Home Browser
/// and enforced by AllowlistManager.
/// </summary>
public sealed class AllowedOriginEntry
{
    public string Origin { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Hostname { get; init; } = string.Empty;
    public string PlatformKey { get; init; } = "custom";
    public string LaunchUrl { get; init; } = string.Empty;
    public bool IsDefault { get; init; }
}

/// <summary>
/// Central catalog for Klyro's built-in default exam platforms (LeetCode, CodeChef, HackerRank),
/// HTTPS origin normalization, and companion host expansion (apex/www/official auth/CDN hosts)
/// without permitting cheating forums or unrelated domains.
/// </summary>
public static class AllowedOriginCatalog
{
    public const int MaxGlobalDefaultOrigins = 6;
    public const int MaxFacultyCustomOrigins = 10;

    /// <summary>
    /// Built-in fallback default exam origins (used when Super Admin has not customized global defaults
    /// yet or when Firebase is unreachable on slow/offline networks). Google Forms is intentionally excluded.
    /// </summary>
    public static IReadOnlyList<string> DefaultGlobalOriginUrls { get; } = new[]
    {
        "https://leetcode.com",
        "https://www.codechef.com",
        "https://www.hackerrank.com"
    };

    private static readonly Dictionary<string, (string DisplayName, string PlatformKey, string LaunchUrl, string[] CompanionOrigins)> KnownPlatforms =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["leetcode.com"] = (
                "LeetCode",
                "leetcode",
                "https://leetcode.com/",
                new[]
                {
                    "https://leetcode.com",
                    "https://www.leetcode.com",
                    "https://assets.leetcode.com",
                    "https://challenges.cloudflare.com"
                }),
            ["codechef.com"] = (
                "CodeChef",
                "codechef",
                "https://www.codechef.com/",
                new[]
                {
                    "https://www.codechef.com",
                    "https://codechef.com",
                    "https://cdn.codechef.com",
                    "https://campus.codechef.com"
                }),
            ["hackerrank.com"] = (
                "HackerRank",
                "hackerrank",
                "https://www.hackerrank.com/",
                new[]
                {
                    "https://www.hackerrank.com",
                    "https://hackerrank.com",
                    "https://challenges.cloudflare.com"
                }),
            ["unstop.com"] = (
                "Unstop",
                "unstop",
                "https://unstop.com/",
                new[]
                {
                    "https://unstop.com",
                    "https://www.unstop.com",
                    "https://challenges.cloudflare.com"
                }),
            ["codeshare.io"] = (
                "CodeShare",
                "codeshare",
                "https://codeshare.io/",
                new[]
                {
                    "https://codeshare.io",
                    "https://www.codeshare.io"
                }),
            ["codeforces.com"] = (
                "Codeforces",
                "codeforces",
                "https://codeforces.com/",
                new[]
                {
                    "https://codeforces.com",
                    "https://www.codeforces.com",
                    "https://challenges.cloudflare.com"
                }),
            ["geeksforgeeks.org"] = (
                "GeeksforGeeks",
                "geeksforgeeks",
                "https://www.geeksforgeeks.org/",
                new[]
                {
                    "https://www.geeksforgeeks.org",
                    "https://geeksforgeeks.org",
                    "https://practice.geeksforgeeks.org"
                }),
            ["docs.python.org"] = (
                "Python Docs",
                "python",
                "https://docs.python.org/",
                new[]
                {
                    "https://docs.python.org"
                }),
            ["github.com"] = (
                "GitHub",
                "github",
                "https://github.com/",
                new[]
                {
                    "https://github.com",
                    "https://www.github.com"
                })
        };

    /// <summary>
    /// Normalizes a raw URL or hostname into a canonical lowercase origin (https://host[:port]).
    /// Returns null for malformed, insecure http:// (non-localhost), or dangerous schemes.
    /// </summary>
    public static string? NormalizeOrigin(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string candidate = raw.Trim();
        if (!candidate.Contains("://", StringComparison.Ordinal))
        {
            bool isLocal = candidate.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ||
                           candidate.StartsWith("127.0.0.1", StringComparison.OrdinalIgnoreCase);
            candidate = $"{(isLocal ? "http" : "https")}://{candidate}";
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return null;
        }

        string host = uri.Host.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host)) return null;

        bool isLocalHost = host is "localhost" or "127.0.0.1";
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !(string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && isLocalHost))
        {
            return null;
        }

        if (!isLocalHost && !host.Contains('.', StringComparison.Ordinal))
        {
            return null;
        }

        string portPart = uri.IsDefaultPort ? string.Empty : $":{uri.Port}";
        return $"{uri.Scheme.ToLowerInvariant()}://{host}{portPart}";
    }

    /// <summary>
    /// Builds deduplicated UI catalog entries for the Klyro Home Browser tiles.
    /// </summary>
    public static IReadOnlyList<AllowedOriginEntry> ResolveCatalogEntries(IEnumerable<string>? primaryOrigins)
    {
        var results = new List<AllowedOriginEntry>();
        var seenBareHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (primaryOrigins == null) return results;

        foreach (var raw in primaryOrigins)
        {
            string? normalized = NormalizeOrigin(raw);
            if (normalized == null || !Uri.TryCreate(normalized, UriKind.Absolute, out var uri)) continue;

            string host = uri.Host.ToLowerInvariant();
            string bareHost = StripWww(host);
            string dedupeKey = uri.IsDefaultPort ? bareHost : $"{bareHost}:{uri.Port}";
            if (!seenBareHosts.Add(dedupeKey)) continue;

            if (KnownPlatforms.TryGetValue(bareHost, out var known) && uri.IsDefaultPort)
            {
                results.Add(new AllowedOriginEntry
                {
                    Origin = normalized,
                    DisplayName = known.DisplayName,
                    Hostname = bareHost,
                    PlatformKey = known.PlatformKey,
                    LaunchUrl = known.LaunchUrl,
                    IsDefault = bareHost is "leetcode.com" or "codechef.com" or "hackerrank.com"
                });
            }
            else
            {
                results.Add(new AllowedOriginEntry
                {
                    Origin = normalized,
                    DisplayName = FormatFriendlyName(bareHost),
                    Hostname = bareHost,
                    PlatformKey = "custom",
                    LaunchUrl = normalized + "/",
                    IsDefault = false
                });
            }
        }

        return results;
    }

    /// <summary>
    /// Expands student-facing primary origins into the full set of navigation origins enforced by AllowlistManager
    /// (adding apex/www counterparts, official platform CDN/challenge companions, and internal Google OAuth SSO endpoints).
    /// </summary>
    public static IReadOnlyList<string> ExpandOriginsForNavigation(
        IEnumerable<string>? primaryOrigins,
        bool includeGoogleAuthCompanions = true)
    {
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (primaryOrigins != null)
        {
            foreach (var raw in primaryOrigins)
            {
                string? normalized = NormalizeOrigin(raw);
                if (normalized == null || !Uri.TryCreate(normalized, UriKind.Absolute, out var uri)) continue;

                expanded.Add(normalized);

                string host = uri.Host.ToLowerInvariant();
                string bareHost = StripWww(host);

                if (uri.IsDefaultPort && KnownPlatforms.TryGetValue(bareHost, out var known))
                {
                    foreach (var comp in known.CompanionOrigins)
                    {
                        expanded.Add(comp);
                    }
                }
                else if (uri.IsDefaultPort &&
                         string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                         host != "localhost" &&
                         !System.Net.IPAddress.TryParse(host, out _))
                {
                    // Automatically allow apex <-> www counterpart for standard custom HTTPS domains
                    if (host.StartsWith("www.", StringComparison.Ordinal))
                    {
                        expanded.Add($"https://{bareHost}");
                    }
                    else if (host.Count(c => c == '.') == 1)
                    {
                        expanded.Add($"https://www.{host}");
                    }
                }
            }
        }

        if (includeGoogleAuthCompanions)
        {
            // Required internally so 1-click "Sign in with Google" works inside LeetCode/CodeChef/HackerRank
            // without exposing google.com search or adding Google as a Home Browser tile.
            expanded.Add("https://accounts.google.com");
            expanded.Add("https://accounts.google.co.in");
            expanded.Add("https://oauth2.googleapis.com");
            expanded.Add("https://ssl.gstatic.com");
            expanded.Add("https://www.gstatic.com");
            expanded.Add("https://fonts.googleapis.com");
            expanded.Add("https://fonts.gstatic.com");
            expanded.Add("https://apis.google.com");
            expanded.Add("https://lh3.googleusercontent.com");
        }

        return expanded.ToList();
    }

    private static string StripWww(string host)
    {
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Length > 4
            ? host[4..]
            : host;
    }

    private static string FormatFriendlyName(string bareHost)
    {
        var parts = bareHost.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return bareHost;

        string primary = parts.Length >= 3 && parts[0] is "docs" or "app" or "portal" or "exam" or "learn" or "lms"
            ? $"{Capitalize(parts[1])} {Capitalize(parts[0])}"
            : Capitalize(parts[0]);

        return primary;
    }

    private static string Capitalize(string segment)
    {
        if (string.IsNullOrEmpty(segment)) return segment;
        return char.ToUpperInvariant(segment[0]) + (segment.Length > 1 ? segment[1..] : string.Empty);
    }
}
