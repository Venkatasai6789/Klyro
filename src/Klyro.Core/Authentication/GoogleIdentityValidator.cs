using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Klyro.Core.Authentication;

/// <summary>
/// Pure identity string validator and display-name formatter for authenticated Google accounts.
/// Performs zero local filesystem or browser profile access.
/// </summary>
public static partial class GoogleIdentityValidator
{
    [GeneratedRegex(@"^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,63}$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex StrictEmailRegex();

    /// <summary>
    /// Strictly validates that an email candidate is a properly formatted Google or academic/corporate email.
    /// Rejects malformed strings, internal script strings, URLs, and forbidden characters.
    /// </summary>
    public static bool IsValidGoogleEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var trimmed = email.Trim();
        if (trimmed.Length < 5 || trimmed.Length > 254) return false;

        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c) || c is '/' or '\\' or '"' or '\'' or ',' or ';' or ':' or '%' or '[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '=' or '?' or '&')
            {
                return false;
            }
        }

        if (trimmed.Contains("null", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("undefined", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("gstatic", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("googleapis", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("javascript", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("http", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int atIndex = trimmed.IndexOf('@');
        if (atIndex <= 0 || atIndex != trimmed.LastIndexOf('@')) return false;

        string domain = trimmed[(atIndex + 1)..];
        if (!domain.Contains('.') || domain.StartsWith('.') || domain.EndsWith('.')) return false;

        if (trimmed.EndsWith("google.com", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.EndsWith("@google.com", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return StrictEmailRegex().IsMatch(trimmed);
    }

    /// <summary>
    /// Formats a display name cleanly: preserves properly cased names, title-cases uniform casing,
    /// or derives a readable name from the email username when rawName is missing or malformed.
    /// </summary>
    public static string FormatCleanDisplayName(string? rawName, string email)
    {
        if (!string.IsNullOrWhiteSpace(rawName))
        {
            var trimmed = rawName.Trim();
            if (!trimmed.Contains('%') && !trimmed.Contains('@') && !trimmed.Contains("http", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.Contains('{') && !trimmed.Contains('}') && !trimmed.Contains('<') && !trimmed.Contains('>') &&
                !trimmed.Contains("null", StringComparison.OrdinalIgnoreCase))
            {
                if (trimmed.Any(char.IsUpper) && trimmed.Any(char.IsLower))
                {
                    return trimmed;
                }

                return ToTitleCase(trimmed);
            }
        }

        if (!string.IsNullOrWhiteSpace(email) && email.Contains('@'))
        {
            var userPart = email.Split('@')[0];
            var clean = Regex.Replace(userPart, @"[\._\-0-9]+", " ").Trim();
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return ToTitleCase(clean);
            }
            return userPart;
        }

        return "Candidate";
    }

    private static string ToTitleCase(string input)
    {
        var words = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i].Length > 0)
            {
                words[i] = char.ToUpperInvariant(words[i][0]) + words[i][1..].ToLowerInvariant();
            }
        }
        return string.Join(" ", words);
    }
}
