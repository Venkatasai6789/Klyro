using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Authentication;

namespace Klyro.Core.Persistence;

/// <summary>
/// Record representing user onboarding and first-run completion status.
/// </summary>
public sealed class OnboardingState
{
    public bool IsFirstRunCompleted { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? GoogleEmail { get; set; }
    public string? GoogleDisplayName { get; set; }
    public string? GooglePhotoUrl { get; set; }
    public string? GoogleSub { get; set; }
    public string? GoogleGivenName { get; set; }
    public string? GoogleFamilyName { get; set; }
    public string? GoogleHostedDomain { get; set; }
    public string? GoogleWebSessionEmail { get; set; }
    public string? AppVersion { get; set; } = "1.0.0";
}

/// <summary>
/// Thread-safe local persistent store for first-run onboarding state.
/// </summary>
public sealed class OnboardingStateStore
{
    private readonly string _storagePath;
    private readonly SemaphoreSlim _fileLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public OnboardingStateStore(string? customDirectory = null)
    {
        var baseDir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Klyro");

        try
        {
            Directory.CreateDirectory(baseDir);
        }
        catch { }

        _storagePath = Path.Combine(baseDir, "onboarding_state.json");
    }

    public bool IsFirstRunCompleted()
    {
        var state = LoadState();
        return state?.IsFirstRunCompleted ?? false;
    }

    public OnboardingState LoadState()
    {
        _fileLock.Wait();
        try
        {
            if (!File.Exists(_storagePath))
            {
                return new OnboardingState { IsFirstRunCompleted = false };
            }

            var json = File.ReadAllText(_storagePath);
            return JsonSerializer.Deserialize<OnboardingState>(json, JsonOptions) 
                   ?? new OnboardingState { IsFirstRunCompleted = false };
        }
        catch
        {
            return new OnboardingState { IsFirstRunCompleted = false };
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public void SaveState(OnboardingState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        _fileLock.Wait();
        try
        {
            var tempPath = _storagePath + ".tmp";
            var json = JsonSerializer.Serialize(state, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _storagePath, overwrite: true);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public void MarkCompleted(string? googleEmail = null, string? displayName = null, string? photoUrl = null)
    {
        var state = LoadState();
        state.IsFirstRunCompleted = true;
        state.CompletedAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(googleEmail)) state.GoogleEmail = googleEmail;
        if (!string.IsNullOrWhiteSpace(displayName)) state.GoogleDisplayName = displayName;
        if (!string.IsNullOrWhiteSpace(photoUrl)) state.GooglePhotoUrl = photoUrl;
        SaveState(state);
    }

    public void SaveAuthenticatedUser(AuthenticatedUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!GoogleIdentityValidator.IsValidGoogleEmail(user.Email))
        {
            return;
        }

        var state = LoadState();
        string trimmedEmail = user.Email.Trim();
        bool emailChanged = !string.IsNullOrWhiteSpace(state.GoogleEmail) &&
                            !string.Equals(state.GoogleEmail.Trim(), trimmedEmail, StringComparison.OrdinalIgnoreCase);

        state.GoogleEmail = trimmedEmail;
        state.GoogleDisplayName = GoogleIdentityValidator.FormatCleanDisplayName(user.DisplayName, user.Email);
        if (emailChanged)
        {
            state.GooglePhotoUrl = !string.IsNullOrWhiteSpace(user.PhotoUrl) ? user.PhotoUrl : null;
            state.GoogleSub = !string.IsNullOrWhiteSpace(user.GoogleSub) ? user.GoogleSub : null;
            state.GoogleGivenName = !string.IsNullOrWhiteSpace(user.GivenName) ? user.GivenName : null;
            state.GoogleFamilyName = !string.IsNullOrWhiteSpace(user.FamilyName) ? user.FamilyName : null;
            state.GoogleHostedDomain = !string.IsNullOrWhiteSpace(user.HostedDomain) ? user.HostedDomain : null;
            state.GoogleWebSessionEmail = null;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(user.PhotoUrl)) state.GooglePhotoUrl = user.PhotoUrl;
            if (!string.IsNullOrWhiteSpace(user.GoogleSub)) state.GoogleSub = user.GoogleSub;
            if (!string.IsNullOrWhiteSpace(user.GivenName)) state.GoogleGivenName = user.GivenName;
            if (!string.IsNullOrWhiteSpace(user.FamilyName)) state.GoogleFamilyName = user.FamilyName;
            if (!string.IsNullOrWhiteSpace(user.HostedDomain)) state.GoogleHostedDomain = user.HostedDomain;
        }
        SaveState(state);
    }

    public void MarkCompleted(AuthenticatedUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!GoogleIdentityValidator.IsValidGoogleEmail(user.Email))
        {
            return;
        }

        var state = LoadState();
        string trimmedEmail = user.Email.Trim();
        bool emailChanged = !string.IsNullOrWhiteSpace(state.GoogleEmail) &&
                            !string.Equals(state.GoogleEmail.Trim(), trimmedEmail, StringComparison.OrdinalIgnoreCase);

        state.IsFirstRunCompleted = true;
        state.CompletedAt = DateTime.UtcNow;
        state.GoogleEmail = trimmedEmail;
        state.GoogleDisplayName = GoogleIdentityValidator.FormatCleanDisplayName(user.DisplayName, user.Email);
        if (emailChanged)
        {
            state.GooglePhotoUrl = !string.IsNullOrWhiteSpace(user.PhotoUrl) ? user.PhotoUrl : null;
            state.GoogleSub = !string.IsNullOrWhiteSpace(user.GoogleSub) ? user.GoogleSub : null;
            state.GoogleGivenName = !string.IsNullOrWhiteSpace(user.GivenName) ? user.GivenName : null;
            state.GoogleFamilyName = !string.IsNullOrWhiteSpace(user.FamilyName) ? user.FamilyName : null;
            state.GoogleHostedDomain = !string.IsNullOrWhiteSpace(user.HostedDomain) ? user.HostedDomain : null;
            state.GoogleWebSessionEmail = null;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(user.PhotoUrl)) state.GooglePhotoUrl = user.PhotoUrl;
            if (!string.IsNullOrWhiteSpace(user.GoogleSub)) state.GoogleSub = user.GoogleSub;
            if (!string.IsNullOrWhiteSpace(user.GivenName)) state.GoogleGivenName = user.GivenName;
            if (!string.IsNullOrWhiteSpace(user.FamilyName)) state.GoogleFamilyName = user.FamilyName;
            if (!string.IsNullOrWhiteSpace(user.HostedDomain)) state.GoogleHostedDomain = user.HostedDomain;
        }
        SaveState(state);
    }

    public void MarkWebSessionConnected(string email)
    {
        if (!GoogleIdentityValidator.IsValidGoogleEmail(email))
        {
            return;
        }

        var state = LoadState();
        state.GoogleWebSessionEmail = email.Trim();
        SaveState(state);
    }

    public bool IsWebSessionConnectedFor(string? email)
    {
        if (!GoogleIdentityValidator.IsValidGoogleEmail(email))
        {
            return false;
        }

        var state = LoadState();
        return !string.IsNullOrWhiteSpace(state.GoogleWebSessionEmail) &&
               string.Equals(state.GoogleWebSessionEmail.Trim(), email!.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public AuthenticatedUser? GetAuthenticatedUser()
    {
        var state = LoadState();
        if (string.IsNullOrWhiteSpace(state.GoogleEmail) || !GoogleIdentityValidator.IsValidGoogleEmail(state.GoogleEmail))
        {
            return null;
        }

        var cleanEmail = state.GoogleEmail.Trim();
        var cleanDisplayName = GoogleIdentityValidator.FormatCleanDisplayName(state.GoogleDisplayName, cleanEmail);

        return new AuthenticatedUser
        {
            Id = state.GoogleSub ?? string.Empty,
            GoogleSub = state.GoogleSub ?? string.Empty,
            Email = cleanEmail,
            DisplayName = cleanDisplayName,
            PhotoUrl = state.GooglePhotoUrl,
            GivenName = state.GoogleGivenName,
            FamilyName = state.GoogleFamilyName,
            HostedDomain = state.GoogleHostedDomain,
            AuthenticatedAt = state.CompletedAt ?? DateTime.UtcNow
        };
    }

    public void Reset()
    {
        _fileLock.Wait();
        try
        {
            if (File.Exists(_storagePath))
            {
                File.Delete(_storagePath);
            }
        }
        catch { }
        finally
        {
            _fileLock.Release();
        }
    }
}
