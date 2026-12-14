using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Klyro.Core.Authentication;

/// <summary>
/// Non-secret identity metadata read from local Google Chrome JSON profile metadata files
/// (<c>Local State</c> and <c>&lt;profile&gt;\Preferences</c>).
/// </summary>
public sealed class ChromeGoogleProfileMetadata
{
    public string ProfileId { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? GivenName { get; init; }
    public string? GoogleSub { get; init; }
    public string? HostedDomain { get; init; }
    public string? PhotoUrl { get; init; }
    public string? LocalPictureFilePath { get; init; }
}

/// <summary>
/// Reads strictly non-secret Google account metadata from local Chrome JSON configuration files
/// (<c>Local State</c> and <c>&lt;profile&gt;\Preferences</c>) to enrich first-time sign-in hints
/// and fallback avatars. Never accesses Chrome cookie databases, encryption keys, or credential stores.
/// </summary>
public static class ChromeProfileMetadataReader
{
    private const long MaxMetadataFileBytes = 16L * 1024 * 1024;
    private const int MaxCandidateProfiles = 32;

    /// <summary>
    /// Returns the default Windows Google Chrome User Data directory path.
    /// </summary>
    public static string GetDefaultChromeUserDataDir()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Google", "Chrome", "User Data");
    }

    /// <summary>
    /// Validates a single Chrome profile directory name (e.g. <c>Default</c>, <c>Profile 1</c>)
    /// to prevent path traversal and invalid filesystem components.
    /// </summary>
    public static bool IsValidProfileId(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return false;
        }

        string trimmed = profileId.Trim();
        if (trimmed is "." or "..")
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (char.IsControl(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                return false;
            }
        }

        return !trimmed.Contains("..", StringComparison.Ordinal);
    }

    /// <summary>
    /// Detects the active or most recently used signed-in Google account from Chrome profile metadata.
    /// Returns <see langword="null"/> if Chrome is absent, locked via symlinks, or has no signed-in profile.
    /// </summary>
    public static ChromeGoogleProfileMetadata? DetectPrimaryGoogleProfile(string? userDataDir = null)
    {
        var profiles = ReadSignedInProfiles(userDataDir);
        return profiles.FirstOrDefault();
    }

    /// <summary>
    /// Looks up verified Chrome profile metadata and optional non-secret local picture file matching
    /// a signed-in Google email address.
    /// </summary>
    public static ChromeGoogleProfileMetadata? FindMetadataByEmail(string? email, string? userDataDir = null)
    {
        if (!GoogleIdentityValidator.IsValidGoogleEmail(email))
        {
            return null;
        }

        string normalizedEmail = email!.Trim();
        foreach (var profile in ReadSignedInProfiles(userDataDir))
        {
            if (string.Equals(profile.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase))
            {
                return profile;
            }
        }

        return null;
    }

    /// <summary>
    /// Enumerates signed-in Google accounts discovered in safe, non-symlink Chrome profiles
    /// ordered by <c>last_used</c>, <c>last_active_profiles</c>, <c>Default</c>, and remaining profiles.
    /// </summary>
    public static IReadOnlyList<ChromeGoogleProfileMetadata> ReadSignedInProfiles(string? userDataDir = null)
    {
        var results = new List<ChromeGoogleProfileMetadata>();
        string rootDir = string.IsNullOrWhiteSpace(userDataDir)
            ? GetDefaultChromeUserDataDir()
            : userDataDir;

        if (!IsSafeExistingDirectory(rootDir))
        {
            return results;
        }

        string normalizedRoot = Path.GetFullPath(rootDir);
        var infoCache = new Dictionary<string, InfoCacheEntry>(StringComparer.Ordinal);
        var orderedProfileIds = new List<string>();
        var seenProfileIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidateProfileId(string? id)
        {
            if (!IsValidProfileId(id))
            {
                return;
            }

            string clean = id!.Trim();
            if (orderedProfileIds.Count < MaxCandidateProfiles && seenProfileIds.Add(clean))
            {
                orderedProfileIds.Add(clean);
            }
        }

        ReadLocalState(normalizedRoot, AddCandidateProfileId, infoCache);
        AddCandidateProfileId("Default");

        try
        {
            foreach (string dir in Directory.EnumerateDirectories(normalizedRoot))
            {
                string name = Path.GetFileName(dir);
                if (name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                {
                    AddCandidateProfileId(name);
                }
            }
        }
        catch
        {
            // Ignore unreadable profile root listings.
        }

        var seenEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string profileId in orderedProfileIds)
        {
            string? profileDir = ResolveSafeChildDirectory(normalizedRoot, profileId);
            if (profileDir == null)
            {
                continue;
            }

            infoCache.TryGetValue(profileId, out var cachedInfo);
            string? localPicturePath = ResolveSafeLocalPicturePath(profileDir, cachedInfo?.PictureFileName);

            var accountInfos = ReadPreferencesAccountInfos(profileDir);
            foreach (var acct in accountInfos)
            {
                if (!GoogleIdentityValidator.IsValidGoogleEmail(acct.Email))
                {
                    continue;
                }

                bool matchesCache = cachedInfo != null &&
                                    string.Equals(cachedInfo.Email, acct.Email, StringComparison.OrdinalIgnoreCase);

                var merged = MergeAccountMetadata(profileId, acct, matchesCache ? cachedInfo : null, matchesCache ? localPicturePath : null);
                if (seenEmails.Add(merged.Email))
                {
                    results.Add(merged);
                }
            }

            if (cachedInfo != null && GoogleIdentityValidator.IsValidGoogleEmail(cachedInfo.Email))
            {
                var fromCache = MergeAccountMetadata(profileId, null, cachedInfo, localPicturePath);
                if (seenEmails.Add(fromCache.Email))
                {
                    results.Add(fromCache);
                }
            }
        }

        return results;
    }

    private static ChromeGoogleProfileMetadata MergeAccountMetadata(
        string profileId,
        PreferencesAccountEntry? acct,
        InfoCacheEntry? cache,
        string? localPicturePath)
    {
        string email = (acct?.Email ?? cache?.Email ?? string.Empty).Trim();
        string? rawName = FirstNonEmpty(acct?.FullName, cache?.GaiaName);
        string? givenName = FirstNonEmpty(acct?.GivenName, cache?.GaiaGivenName);
        string? gaiaSub = FirstNonEmpty(acct?.GaiaId, cache?.GaiaId);
        string? hostedDomain = NormalizeHostedDomain(FirstNonEmpty(acct?.HostedDomain, cache?.HostedDomain));

        string? rawPhotoUrl = FirstNonEmpty(
            acct?.PictureUrl,
            acct?.LastDownloadedImageUrl,
            cache?.LastDownloadedPictureUrl);

        string? upgradedPhotoUrl = GoogleAuthHelpers.UpgradeGoogleAvatarUrl(rawPhotoUrl, 192);

        return new ChromeGoogleProfileMetadata
        {
            ProfileId = profileId,
            Email = email,
            DisplayName = GoogleIdentityValidator.FormatCleanDisplayName(rawName, email),
            GivenName = givenName,
            GoogleSub = gaiaSub,
            HostedDomain = hostedDomain,
            PhotoUrl = upgradedPhotoUrl,
            LocalPictureFilePath = localPicturePath
        };
    }

    private static void ReadLocalState(
        string normalizedRoot,
        Action<string?> addProfileId,
        Dictionary<string, InfoCacheEntry> infoCache)
    {
        string? localStatePath = ResolveSafeChildFile(normalizedRoot, "Local State");
        if (localStatePath == null)
        {
            return;
        }

        using var doc = TryParseJsonFile(localStatePath);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!doc.RootElement.TryGetProperty("profile", out var profileObj) ||
            profileObj.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        addProfileId(TryGetString(profileObj, "last_used"));

        if (profileObj.TryGetProperty("last_active_profiles", out var activeArr) &&
            activeArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in activeArr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    addProfileId(item.GetString());
                }
            }
        }

        if (profileObj.TryGetProperty("info_cache", out var cacheObj) &&
            cacheObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in cacheObj.EnumerateObject())
            {
                if (!IsValidProfileId(prop.Name) || prop.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var entry = new InfoCacheEntry(
                    Email: TryGetString(prop.Value, "user_name"),
                    GaiaName: TryGetString(prop.Value, "gaia_name"),
                    GaiaGivenName: TryGetString(prop.Value, "gaia_given_name"),
                    GaiaId: TryGetString(prop.Value, "gaia_id"),
                    HostedDomain: TryGetString(prop.Value, "hosted_domain"),
                    PictureFileName: TryGetString(prop.Value, "gaia_picture_file_name"),
                    LastDownloadedPictureUrl: TryGetString(prop.Value, "last_downloaded_gaia_picture_url_with_size"));

                infoCache[prop.Name.Trim()] = entry;
                addProfileId(prop.Name);
            }
        }
    }

    private static List<PreferencesAccountEntry> ReadPreferencesAccountInfos(string profileDir)
    {
        var entries = new List<PreferencesAccountEntry>();
        string? prefsPath = ResolveSafeChildFile(profileDir, "Preferences");
        if (prefsPath == null)
        {
            return entries;
        }

        using var doc = TryParseJsonFile(prefsPath);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return entries;
        }

        if (!doc.RootElement.TryGetProperty("account_info", out var accountArr) ||
            accountArr.ValueKind != JsonValueKind.Array)
        {
            return entries;
        }

        foreach (var item in accountArr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            entries.Add(new PreferencesAccountEntry(
                Email: TryGetString(item, "email"),
                FullName: TryGetString(item, "full_name"),
                GivenName: TryGetString(item, "given_name"),
                GaiaId: TryGetString(item, "gaia"),
                HostedDomain: TryGetString(item, "hd"),
                PictureUrl: TryGetString(item, "picture_url"),
                LastDownloadedImageUrl: TryGetString(item, "last_downloaded_image_url_with_size")));
        }

        return entries;
    }

    private static JsonDocument? TryParseJsonFile(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxMetadataFileBytes)
            {
                return null;
            }

            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonDocument.Parse(stream);
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveSafeLocalPicturePath(string profileDir, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string trimmed = fileName.Trim();
        if (trimmed is "." or ".." ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.Contains(':') ||
            trimmed.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        string? resolved = ResolveSafeChildFile(profileDir, trimmed);
        if (resolved == null)
        {
            return null;
        }

        try
        {
            var info = new FileInfo(resolved);
            return info.Length > 0 && info.Length <= MaxMetadataFileBytes ? resolved : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSafeExistingDirectory(string path)
    {
        try
        {
            var dirInfo = new DirectoryInfo(path);
            return dirInfo.Exists && (dirInfo.Attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveSafeChildDirectory(string rootFullDir, string childName)
    {
        try
        {
            string combined = Path.GetFullPath(Path.Combine(rootFullDir, childName));
            if (!IsWithinParent(rootFullDir, combined))
            {
                return null;
            }

            return IsSafeExistingDirectory(combined) ? combined : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveSafeChildFile(string parentFullDir, string fileName)
    {
        try
        {
            string combined = Path.GetFullPath(Path.Combine(parentFullDir, fileName));
            if (!IsWithinParent(parentFullDir, combined))
            {
                return null;
            }

            var info = new FileInfo(combined);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            return combined;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsWithinParent(string parentFullDir, string candidateFullPath)
    {
        string prefix = parentFullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;
        return candidateFullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            string? val = prop.GetString()?.Trim();
            return string.IsNullOrEmpty(val) ? null : val;
        }

        return null;
    }

    private static string? NormalizeHostedDomain(string? hd)
    {
        if (string.IsNullOrWhiteSpace(hd))
        {
            return null;
        }

        string trimmed = hd.Trim();
        return trimmed.Equals("NO_HOSTED_DOMAIN", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return null;
    }

    private sealed record InfoCacheEntry(
        string? Email,
        string? GaiaName,
        string? GaiaGivenName,
        string? GaiaId,
        string? HostedDomain,
        string? PictureFileName,
        string? LastDownloadedPictureUrl);

    private sealed record PreferencesAccountEntry(
        string? Email,
        string? FullName,
        string? GivenName,
        string? GaiaId,
        string? HostedDomain,
        string? PictureUrl,
        string? LastDownloadedImageUrl);
}
