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
        try
        {
            if (File.Exists(cacheFile))
            {
                byte[] cached = await File.ReadAllBytesAsync(cacheFile, ct);
                if (cached.Length >= 64)
                {
                    return cached;
                }
            }
        }
        catch { }

        // 2. Network fetch: try upgraded HiDPI resolution first, then fall back to original URL
        string? upgradedUrl = GoogleAuthHelpers.UpgradeGoogleAvatarUrl(trimmed, 192);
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

                // Atomically persist to local cache
                try
                {
                    Directory.CreateDirectory(cacheDir);
                    string tmpPath = cacheFile + ".tmp";
                    await File.WriteAllBytesAsync(tmpPath, bytes, ct);
                    File.Move(tmpPath, cacheFile, overwrite: true);
                }
                catch { }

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
