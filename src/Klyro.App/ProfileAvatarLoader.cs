using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Authentication;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace Klyro_App;

/// <summary>
/// Reliable, WinUI 3 deadlock-free profile avatar downloader, local disk cacher, and BitmapImage decoder.
/// Downloads image bytes via HttpClient and decodes via BitmapImage.SetSourceAsync so avatars load
/// deterministically regardless of element visibility (solving the ImageBrush Visibility="Collapsed" deadlock).
/// </summary>
public static class ProfileAvatarLoader
{
    public const string CacheFolderName = "AvatarCache";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    public static string GetCacheDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Klyro", CacheFolderName);
    }

    /// <summary>
    /// Loads avatar image bytes from local cache or downloads them over HTTPS and caches them atomically.
    /// Safe to invoke from any thread; returns null on failure so callers fall back cleanly to initials.
    /// </summary>
    public static async Task<byte[]?> LoadAvatarBytesAsync(string? photoUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(photoUrl))
        {
            return null;
        }

        string trimmed = photoUrl.Trim();

        // Support local file path (e.g. CLI screenshot preview testing)
        if (File.Exists(trimmed))
        {
            try
            {
                return await File.ReadAllBytesAsync(trimmed, ct);
            }
            catch
            {
                return null;
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttps && parsedUri.Scheme != Uri.UriSchemeHttp))
        {
            return null;
        }

        string cacheDir = GetCacheDirectory();
        string cacheFile = Path.Combine(cacheDir, GoogleAuthHelpers.ComputeAvatarCacheFileName(trimmed));

        // 1. Fast path: return cached local image bytes (works instantaneously offline)
        string? upgradedUrl = GoogleAuthHelpers.UpgradeGoogleAvatarUrl(trimmed, 192);
        string[] cachePathsToCheck = !string.IsNullOrWhiteSpace(upgradedUrl) &&
                                     !string.Equals(upgradedUrl, trimmed, StringComparison.Ordinal)
            ? new[]
            {
                cacheFile,
                Path.Combine(cacheDir, GoogleAuthHelpers.ComputeAvatarCacheFileName(upgradedUrl))
            }
            : new[] { cacheFile };

        foreach (string existingCacheFile in cachePathsToCheck)
        {
            try
            {
                if (File.Exists(existingCacheFile))
                {
                    byte[] cached = await File.ReadAllBytesAsync(existingCacheFile, ct);
                    if (cached.Length >= 64)
                    {
                        return cached;
                    }
                }
            }
            catch { }
        }

        // 2. Network fetch: try upgraded HiDPI resolution first, then fall back to original URL
        string[] candidates = !string.IsNullOrWhiteSpace(upgradedUrl) &&
                              !string.Equals(upgradedUrl, trimmed, StringComparison.Ordinal)
            ? new[] { upgradedUrl, trimmed }
            : new[] { trimmed };

        foreach (string candidateUrl in candidates)
        {
            try
            {
                using var response = await SharedHttpClient.GetAsync(candidateUrl, ct);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length < 64)
                {
                    continue;
                }

                await TrySaveCachedAvatarBytesAsync(trimmed, bytes, ct);
                return bytes;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Try next candidate URL
            }
        }

        return null;
    }

    /// <summary>
    /// Atomically persists verified avatar bytes in the local AvatarCache keyed by URL or email key.
    /// </summary>
    public static async Task TrySaveCachedAvatarBytesAsync(string? cacheKeyOrUrl, byte[]? imageBytes, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cacheKeyOrUrl) || imageBytes == null || imageBytes.Length < 64 || imageBytes.Length > 16 * 1024 * 1024)
        {
            return;
        }

        try
        {
            string cacheDir = GetCacheDirectory();
            string cacheFile = Path.Combine(cacheDir, GoogleAuthHelpers.ComputeAvatarCacheFileName(cacheKeyOrUrl.Trim()));
            Directory.CreateDirectory(cacheDir);
            string tmpPath = cacheFile + ".tmp";
            await File.WriteAllBytesAsync(tmpPath, imageBytes, ct);
            File.Move(tmpPath, cacheFile, overwrite: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { }
    }

    /// <summary>
    /// Saves authenticated avatar bytes under both the profile photo URL (when present) and an
    /// email-scoped fallback key so subsequent screens render offline without re-fetching.
    /// </summary>
    public static async Task TrySaveAvatarForUserAsync(string? photoUrl, string? email, byte[]? imageBytes, CancellationToken ct = default)
    {
        if (imageBytes == null || imageBytes.Length < 64)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(photoUrl))
        {
            await TrySaveCachedAvatarBytesAsync(photoUrl, imageBytes, ct);
        }

        string? emailKey = BuildEmailCacheKey(email);
        if (!string.IsNullOrWhiteSpace(emailKey))
        {
            await TrySaveCachedAvatarBytesAsync(emailKey, imageBytes, ct);
        }
    }

    /// <summary>
    /// Loads a user's avatar image bytes cleanly using:
    /// 1) photoUrl / cached disk bytes, 2) matched Chrome profile PhotoUrl/local picture, and
    /// 3) email-scoped WebView2-extracted cache.
    /// </summary>
    public static async Task<byte[]?> LoadBytesForUserAsync(
        string? photoUrl,
        string? email,
        CancellationToken ct = default)
    {
        // Try primary photoUrl (memory/disk cache or HTTPS download)
        byte[]? bytes = await LoadAvatarBytesAsync(photoUrl, ct);

        ChromeGoogleProfileMetadata? chromeMeta = null;
        if (bytes == null && !ct.IsCancellationRequested && GoogleIdentityValidator.IsValidGoogleEmail(email))
        {
            chromeMeta = await Task.Run(() => ChromeProfileMetadataReader.FindMetadataByEmail(email), ct);

            if (!string.IsNullOrWhiteSpace(chromeMeta?.PhotoUrl) &&
                !string.Equals(chromeMeta.PhotoUrl, photoUrl, StringComparison.OrdinalIgnoreCase))
            {
                bytes = await LoadAvatarBytesAsync(chromeMeta.PhotoUrl, ct);
            }
        }

        if (bytes == null && !ct.IsCancellationRequested)
        {
            string? emailKey = BuildEmailCacheKey(email);
            if (!string.IsNullOrWhiteSpace(emailKey))
            {
                bytes = await TryReadCachedBytesByKeyAsync(emailKey, ct);
            }
        }

        if (bytes == null && !ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(chromeMeta?.LocalPictureFilePath))
        {
            try
            {
                var info = new FileInfo(chromeMeta.LocalPictureFilePath);
                if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0 && info.Length >= 64 && info.Length <= 16 * 1024 * 1024)
                {
                    bytes = await File.ReadAllBytesAsync(chromeMeta.LocalPictureFilePath, ct);
                }
            }
            catch { }
        }

        if (bytes == null || ct.IsCancellationRequested)
        {
            return null;
        }

        await TrySaveAvatarForUserAsync(photoUrl ?? chromeMeta?.PhotoUrl, email, bytes, ct);
        return bytes;
    }

    /// <summary>
    /// Loads a user's avatar BitmapImage reliably on the UI thread using <see cref="LoadBytesForUserAsync"/>.
    /// Returns null cleanly so callers fall back to initials.
    /// </summary>
    public static async Task<BitmapImage?> LoadForUserAsync(
        string? photoUrl,
        string? email,
        int decodePixelWidth = 128,
        CancellationToken ct = default)
    {
        byte[]? bytes = await LoadBytesForUserAsync(photoUrl, email, ct);
        if (bytes == null || ct.IsCancellationRequested)
        {
            return null;
        }

        return await CreateBitmapImageAsync(bytes, decodePixelWidth);
    }

    private static string? BuildEmailCacheKey(string? email)
    {
        return GoogleIdentityValidator.IsValidGoogleEmail(email)
            ? $"email://{email!.Trim().ToLowerInvariant()}"
            : null;
    }

    private static async Task<byte[]?> TryReadCachedBytesByKeyAsync(string cacheKey, CancellationToken ct)
    {
        try
        {
            string cacheFile = Path.Combine(GetCacheDirectory(), GoogleAuthHelpers.ComputeAvatarCacheFileName(cacheKey));
            if (File.Exists(cacheFile))
            {
                byte[] cached = await File.ReadAllBytesAsync(cacheFile, ct);
                if (cached.Length >= 64)
                {
                    return cached;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { }

        return null;
    }

    /// <summary>
    /// Decodes image bytes into a fresh WinUI 3 BitmapImage on the calling UI thread.
    /// Independent of visual-tree Visibility, avoiding collapsed ImageBrush deadlocks.
    /// </summary>
    public static async Task<BitmapImage?> CreateBitmapImageAsync(byte[]? imageBytes, int decodePixelWidth = 128)
    {
        if (imageBytes == null || imageBytes.Length < 64)
        {
            return null;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(imageBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            stream.Seek(0);

            var bitmap = new BitmapImage
            {
                DecodePixelWidth = decodePixelWidth,
                DecodePixelType = DecodePixelType.Logical
            };
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Convenience helper combining byte loading/caching and UI-thread BitmapImage decoding.
    /// Must be called on the UI thread.
    /// </summary>
    public static async Task<BitmapImage?> LoadBitmapAsync(string? photoUrl, int decodePixelWidth = 128, CancellationToken ct = default)
    {
        byte[]? bytes = await LoadAvatarBytesAsync(photoUrl, ct);
        if (bytes == null || ct.IsCancellationRequested)
        {
            return null;
        }

        return await CreateBitmapImageAsync(bytes, decodePixelWidth);
    }

    /// <summary>
    /// Deletes all locally cached profile avatar files (invoked on Sign Out, Account Switch, and --reset).
    /// </summary>
    public static void ClearCache()
    {
        try
        {
            string cacheDir = GetCacheDirectory();
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
        catch { }
    }
}
