using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Klyro.Core.Authentication;

/// <summary>
/// Active Firebase authentication & RTDB exam session state for the Klyro desktop browser.
/// </summary>
public sealed class FirebaseAuthSession
{
    public string Uid { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? PhotoUrl { get; set; }
    public string GoogleSub { get; set; } = string.Empty;
    public bool EmailVerified { get; set; } = true;

    public string IdToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public DateTime ExpiresAtUtc { get; set; } = DateTime.UtcNow.AddHours(1);
    public DateTime SessionStartedAtUtc { get; set; } = DateTime.UtcNow;

    public string StudentRecordId { get; set; } = string.Empty;
    public string AssignedFacultyEmail { get; set; } = string.Empty;
    public string AssignedFacultyName { get; set; } = string.Empty;
    public bool InheritDefaultOrigins { get; set; } = true;
    public List<string> AllowedOrigins { get; set; } = new();
    public long GlobalRulesUpdatedAtMs { get; set; }
    public long FacultyUpdatedAtMs { get; set; }
    public bool HasResolvedOriginPolicy { get; set; }

    public string ActiveSessionId { get; set; } = string.Empty;
    public string TotpSecret { get; set; } = string.Empty;
    public bool IsOfflineBypass { get; set; }

    public bool HasValidIdToken =>
        !string.IsNullOrWhiteSpace(IdToken) && ExpiresAtUtc > DateTime.UtcNow.AddSeconds(30);
}

/// <summary>
/// Result of resolving the active student's allowed exam websites (strictly in-memory per browser run).
/// </summary>
public sealed class SessionOriginPolicyResult
{
    public IReadOnlyList<string> EffectiveOrigins { get; init; } = Array.Empty<string>();
    public string Source { get; init; } = "BuiltInDefaults";
    public bool UsedFallback { get; init; }
    public string FacultyEmail { get; init; } = string.Empty;
    public bool InheritDefaultOrigins { get; init; } = true;
    public long GlobalUpdatedAtMs { get; init; }
    public long FacultyUpdatedAtMs { get; init; }
}

public sealed class AllowedOriginsUpdatedEventArgs : EventArgs
{
    public IReadOnlyList<string> EffectiveOrigins { get; init; } = Array.Empty<string>();
    public string Reason { get; init; } = "Allowed websites updated by administrator";
    public string Source { get; init; } = "FirebaseLive";
    public bool UsedFallback { get; init; }
}

/// <summary>
/// Result of verifying whether an authenticated Google student is pre-enrolled in Firebase RTDB.
/// </summary>
public sealed class StudentEnrollmentResult
{
    public bool IsEnrolled { get; init; }
    public bool IsNetworkError { get; init; }
    public string? FailureReason { get; init; }
    public string StudentId { get; init; } = string.Empty;
    public string StudentName { get; init; } = string.Empty;
    public string FacultyEmail { get; init; } = string.Empty;
    public string FacultyName { get; init; } = string.Empty;
    public List<string> AllowedOrigins { get; init; } = new();

    public static StudentEnrollmentResult NotEnrolled(string reason) => new()
    {
        IsEnrolled = false,
        IsNetworkError = false,
        FailureReason = reason
    };

    public static StudentEnrollmentResult NetworkFailure(string reason) => new()
    {
        IsEnrolled = false,
        IsNetworkError = true,
        FailureReason = reason
    };
}

/// <summary>
/// Shared key encoding & RFC 6238 Base32 secret utilities matching Klyro_Admin.
/// </summary>
public static class FirebaseEmailKeyHelper
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string NormalizeEmail(string? email) =>
        (email ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>
    /// Encodes an email into an RTDB-safe key matching Klyro_Admin's toEmailKey().
    /// </summary>
    public static string ToEmailKey(string? email) =>
        NormalizeEmail(email).Replace(".", ",", StringComparison.Ordinal);

    /// <summary>
    /// Generates a cryptographically secure 20-byte (160-bit) RFC 4648 Base32 secret for RFC 6238 TOTP.
    /// </summary>
    public static string GenerateBase32TotpSecret(int byteLength = 20)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(Math.Max(16, byteLength));
        var sb = new StringBuilder((bytes.Length * 8 + 4) / 5);
        int buffer = 0;
        int bitsLeft = 0;

        foreach (byte b in bytes)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                int index = (buffer >> (bitsLeft - 5)) & 0x1F;
                sb.Append(Base32Alphabet[index]);
                bitsLeft -= 5;
            }
        }

        if (bitsLeft > 0)
        {
            int index = (buffer << (5 - bitsLeft)) & 0x1F;
            sb.Append(Base32Alphabet[index]);
        }

        return sb.ToString();
    }

    public static string SanitizePathSegment(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "PC";
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
                sb.Append(c);
            else
                sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString() : "PC";
    }
}
