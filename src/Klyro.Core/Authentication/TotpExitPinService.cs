using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Klyro.Core.Authentication;

/// <summary>
/// RFC 6238 HMAC-SHA1 rotating 6-digit Exit PIN generator and verifier matching Klyro Admin's totp.js bit-for-bit.
/// </summary>
public static class TotpExitPinService
{
    public const int DefaultStepSeconds = 30;
    public const int DefaultDigits = 6;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>
    /// Decodes an RFC 4648 Base32 secret (ignoring spaces and trailing '=' padding) to raw key bytes.
    /// Falls back to UTF-8 bytes for non-Base32 secrets to stay 100% compatible with Klyro Admin's totp.js.
    /// </summary>
    public static byte[] DecodeSecretBytes(string secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return Array.Empty<byte>();
        }

        var sb = new StringBuilder(secret.Length);
        foreach (char c in secret)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(char.ToUpperInvariant(c));
            }
        }

        string normalized = sb.ToString().TrimEnd('=');
        if (normalized.Length > 0 && IsBase32(normalized))
        {
            var output = new List<byte>((normalized.Length * 5) / 8);
            int bits = 0;
            int value = 0;

            foreach (char c in normalized)
            {
                int idx = Base32Alphabet.IndexOf(c);
                if (idx < 0) continue;

                value = (value << 5) | idx;
                bits += 5;

                if (bits >= 8)
                {
                    output.Add((byte)((value >> (bits - 8)) & 0xFF));
                    bits -= 8;
                }
            }

            if (output.Count > 0)
            {
                return output.ToArray();
            }
        }

        return Encoding.UTF8.GetBytes(secret);
    }

    /// <summary>
    /// Generates an RFC 6238 HMAC-SHA1 rotating numeric Exit PIN for the given timestamp.
    /// </summary>
    public static string GeneratePin(
        string secret,
        DateTimeOffset? utcNow = null,
        int stepSeconds = DefaultStepSeconds,
        int digits = DefaultDigits,
        long clockOffsetMs = 0)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return string.Empty;
        }

        int safeStep = Math.Max(10, stepSeconds);
        int safeDigits = Math.Clamp(digits, 4, 8);
        long nowMs = (utcNow ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() + clockOffsetMs;
        long totalSeconds = (long)Math.Floor(nowMs / 1000.0);
        long step = (long)Math.Floor((double)totalSeconds / safeStep);

        return GeneratePinForStep(DecodeSecretBytes(secret), step, safeDigits);
    }

    /// <summary>
    /// Verifies an invigilator-entered rotating Exit PIN against the session's TOTP secret,
    /// stripping spaces/dashes (e.g. "482 910" == "482910") and tolerating ±1 step of clock drift.
    /// </summary>
    public static bool VerifyPin(
        string secret,
        string? enteredPin,
        DateTimeOffset? utcNow = null,
        int stepSeconds = DefaultStepSeconds,
        int digits = DefaultDigits,
        long clockOffsetMs = 0,
        int allowedDriftSteps = 1)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(enteredPin))
        {
            return false;
        }

        int safeStep = Math.Max(10, stepSeconds);
        int safeDigits = Math.Clamp(digits, 4, 8);

        // Strip formatting spaces or hyphens so "482 910" or "482-910" matches "482910"
        var cleanBuilder = new StringBuilder(enteredPin.Length);
        foreach (char c in enteredPin)
        {
            if (c == ' ' || c == '-' || c == '\t') continue;
            if (!char.IsAsciiDigit(c)) return false;
            cleanBuilder.Append(c);
        }

        string cleanPin = cleanBuilder.ToString();
        if (cleanPin.Length != safeDigits)
        {
            return false;
        }

        byte[] keyBytes = DecodeSecretBytes(secret);
        if (keyBytes.Length == 0)
        {
            return false;
        }

        long nowMs = (utcNow ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() + clockOffsetMs;
        long totalSeconds = (long)Math.Floor(nowMs / 1000.0);
        long currentStep = (long)Math.Floor((double)totalSeconds / safeStep);
        byte[] enteredBytes = Encoding.ASCII.GetBytes(cleanPin);

        int maxDrift = Math.Clamp(allowedDriftSteps, 0, 2);
        for (int delta = -maxDrift; delta <= maxDrift; delta++)
        {
            long candidateStep = currentStep + delta;
            if (candidateStep < 0) continue;

            string candidatePin = GeneratePinForStep(keyBytes, candidateStep, safeDigits);
            byte[] candidateBytes = Encoding.ASCII.GetBytes(candidatePin);
            if (CryptographicOperations.FixedTimeEquals(enteredBytes, candidateBytes))
            {
                return true;
            }
        }

        return false;
    }

    private static string GeneratePinForStep(byte[] keyBytes, long step, int digits)
    {
        Span<byte> counterBytes = stackalloc byte[8];
        ulong counter = (ulong)step;
        for (int i = 7; i >= 0; i--)
        {
            counterBytes[i] = (byte)(counter & 0xFF);
            counter >>= 8;
        }

        Span<byte> digest = stackalloc byte[20];
        HMACSHA1.HashData(keyBytes, counterBytes, digest);

        int offset = digest[19] & 0x0F;
        int binary =
            ((digest[offset] & 0x7F) << 24) |
            ((digest[offset + 1] & 0xFF) << 16) |
            ((digest[offset + 2] & 0xFF) << 8) |
            (digest[offset + 3] & 0xFF);

        int mod = 1;
        for (int i = 0; i < digits; i++) mod *= 10;

        return (binary % mod).ToString($"D{digits}");
    }

    private static bool IsBase32(string input)
    {
        foreach (char c in input)
        {
            if (Base32Alphabet.IndexOf(c) < 0) return false;
        }
        return true;
    }
}
