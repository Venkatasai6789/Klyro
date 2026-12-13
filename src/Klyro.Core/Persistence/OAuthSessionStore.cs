using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using Klyro.Core.Authentication;

namespace Klyro.Core.Persistence;

/// <summary>
/// Persisted OAuth session payload encrypted at rest using Windows DPAPI.
/// </summary>
public sealed class OAuthSessionRecord
{
    public string GoogleSub { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string? RefreshToken { get; set; }
    public string? IdToken { get; set; }
    public DateTimeOffset AccessTokenExpiresAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Scope { get; set; } = string.Empty;
    public DateTimeOffset SavedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Thread-safe, atomic, DPAPI-encrypted persistent store for Google OAuth tokens.
/// Keeps the candidate signed in across browser restarts until explicit Sign Out or revocation.
/// </summary>
public sealed class OAuthSessionStore
{
    public const string DefaultFileName = "auth_session.dat";

    private readonly string _storagePath;
    private readonly ITokenProtector _protector;
    private readonly SemaphoreSlim _fileLock = new(1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public OAuthSessionStore(string? customDirectory = null, ITokenProtector? protector = null)
    {
        var baseDir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Klyro");

        try
        {
            Directory.CreateDirectory(baseDir);
        }
        catch { }

        _storagePath = Path.Combine(baseDir, DefaultFileName);
        _protector = protector ?? new WindowsDpapiTokenProtector();
    }

    public string StoragePath => _storagePath;

    public void SaveSession(GoogleOAuthTokenResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(result.User);

        if (!GoogleIdentityValidator.IsValidGoogleEmail(result.User.Email))
        {
            throw new ArgumentException("Cannot persist OAuth session without a valid Google email.", nameof(result));
        }

        var record = new OAuthSessionRecord
        {
            GoogleSub = result.User.GoogleSub,
            Email = result.User.Email.Trim(),
            AccessToken = result.AccessToken,
            RefreshToken = result.RefreshToken,
            IdToken = result.IdToken,
            AccessTokenExpiresAtUtc = result.AccessTokenExpiresAtUtc,
            Scope = result.Scope,
            SavedAtUtc = DateTimeOffset.UtcNow
        };

        SaveRecord(record);
    }

    public void SaveRecord(OAuthSessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        _fileLock.Wait();
        try
        {
            var dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(record, JsonOptions);
            byte[] plaintext = Encoding.UTF8.GetBytes(json);
            byte[] ciphertext;
            try
            {
                ciphertext = _protector.Protect(plaintext);
            }
            finally
            {
                Array.Clear(plaintext);
            }

            string tempPath = _storagePath + ".tmp";
            File.WriteAllBytes(tempPath, ciphertext);
            File.Move(tempPath, _storagePath, overwrite: true);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public OAuthSessionRecord? LoadSession()
    {
        _fileLock.Wait();
        try
        {
            if (!File.Exists(_storagePath))
            {
                return null;
            }

            byte[] ciphertext = File.ReadAllBytes(_storagePath);
            if (ciphertext.Length == 0)
            {
                return null;
            }

            byte[] plaintext = _protector.Unprotect(ciphertext);
            try
            {
                string json = Encoding.UTF8.GetString(plaintext);
                var record = JsonSerializer.Deserialize<OAuthSessionRecord>(json, JsonOptions);
                if (record == null || !GoogleIdentityValidator.IsValidGoogleEmail(record.Email))
                {
                    return null;
                }
                return record;
            }
            finally
            {
                Array.Clear(plaintext);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public void UpdateTokens(string accessToken, string? refreshToken, string? idToken, DateTimeOffset expiresAtUtc)
    {
        var existing = LoadSession();
        if (existing == null)
        {
            return;
        }

        existing.AccessToken = accessToken;
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            existing.RefreshToken = refreshToken;
        }
        if (!string.IsNullOrWhiteSpace(idToken))
        {
            existing.IdToken = idToken;
        }
        existing.AccessTokenExpiresAtUtc = expiresAtUtc;
        existing.SavedAtUtc = DateTimeOffset.UtcNow;

        SaveRecord(existing);
    }

    public void Clear()
    {
        _fileLock.Wait();
        try
        {
            if (File.Exists(_storagePath))
            {
                File.Delete(_storagePath);
            }
            string tempPath = _storagePath + ".tmp";
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch { }
        finally
        {
            _fileLock.Release();
        }
    }
}
