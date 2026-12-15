using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace Klyro_App;

internal sealed class ExtractedAppIconPayload
{
    public string? ImageFilePath { get; init; }
    public byte[]? BgraPixels { get; init; }
    public bool HasIcon => !string.IsNullOrWhiteSpace(ImageFilePath) || BgraPixels != null;
}

/// <summary>
/// 4-Stage real brand-logo extractor for Windows desktop & packaged MSIX/UWP apps:
/// 1. MSIX/WindowsApps official high-res PNG logo from AppxManifest.xml (Phone Link, Xbox, Snipping Tool, Widgets, Store apps)
/// 2. Real embedded Win32 PE icon via ExtractIconExW (Copilot, NVIDIA, Chrome, Edge, VS Code, Antigravity, OBS, Discord)
/// 3. Sibling .ico brand icon alongside executable (e.g., Ollama's app.ico)
/// 4. Returns null when no real brand icon exists (never falls back to Windows' generic white-window .exe icon!)
///    so the UI renders a crisp, category-tailored vector emblem instead.
/// </summary>
internal static class AppIconExtractor
{
    private const int IconSize = 32;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint DI_MASK = 0x0001;
    private const uint DI_NORMAL = 0x0003;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    private static readonly Regex Square44Regex = new(
        @"Square44x44Logo\s*=\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Square150Regex = new(
        @"Square150x150Logo\s*=\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GenericLogoRegex = new(
        @"<Logo>([^<]+)</Logo>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly ConcurrentDictionary<string, ExtractedAppIconPayload?> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        out IntPtr phiconLarge,
        out IntPtr phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(
        IntPtr hInst,
        string name,
        uint type,
        int cx,
        int cy,
        uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawIconEx(
        IntPtr hdc,
        int xLeft,
        int yTop,
        IntPtr hIcon,
        int cxWidth,
        int cyWidth,
        uint istepIfAniCur,
        IntPtr hbrFlickerFreeDraw,
        uint diFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFO pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlush();

    /// <summary>
    /// Extracts a real brand logo payload off the UI thread.
    /// Returns null if the executable has no genuine brand logo (avoids generic white-window icons).
    /// </summary>
    public static ExtractedAppIconPayload? ExtractLogo(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return null;
        string normalized = executablePath.Trim();

        return Cache.GetOrAdd(normalized, static path =>
        {
            if (!File.Exists(path)) return null;

            // Stage 1: Packaged MSIX / WindowsApps high-resolution PNG logo from AppxManifest.xml
            string? msixLogo = TryResolveMsixManifestLogo(path);
            if (!string.IsNullOrWhiteSpace(msixLogo))
            {
                return new ExtractedAppIconPayload { ImageFilePath = msixLogo };
            }

            // Stage 2: Embedded PE icon (ExtractIconExW only returns > 0 when a REAL icon exists in the binary!)
            IntPtr hIcon = IntPtr.Zero;
            try
            {
                uint count = ExtractIconExW(path, 0, out IntPtr largeIcon, out IntPtr smallIcon, 1);
                if (smallIcon != IntPtr.Zero) DestroyIcon(smallIcon);
                if (count > 0 && largeIcon != IntPtr.Zero)
                {
                    hIcon = largeIcon;
                }
                else if (largeIcon != IntPtr.Zero)
                {
                    DestroyIcon(largeIcon);
                }

                // Stage 3: Sibling .ico file alongside the executable (e.g., Ollama's app.ico)
                if (hIcon == IntPtr.Zero)
                {
                    string? siblingIco = TryFindSiblingIconFile(path);
                    if (!string.IsNullOrWhiteSpace(siblingIco))
                    {
                        hIcon = LoadImageW(IntPtr.Zero, siblingIco, IMAGE_ICON, IconSize, IconSize, LR_LOADFROMFILE);
                    }
                }

                if (hIcon == IntPtr.Zero) return null;

                var pixels = RenderIconToBgraPremultiplied(hIcon);
                return pixels != null ? new ExtractedAppIconPayload { BgraPixels = pixels } : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
            }
        });
    }

    /// <summary>
    /// Must be called on the UI thread to convert an extracted logo payload into a WinUI <see cref="ImageSource"/>.
    /// </summary>
    public static async Task<ImageSource?> CreateImageSourceOnUiThreadAsync(ExtractedAppIconPayload? payload)
    {
        if (payload == null || !payload.HasIcon) return null;

        try
        {
            if (!string.IsNullOrWhiteSpace(payload.ImageFilePath) && File.Exists(payload.ImageFilePath))
            {
                var bmp = new BitmapImage
                {
                    DecodePixelWidth = 48,
                    CreateOptions = BitmapCreateOptions.IgnoreImageCache,
                    UriSource = new Uri(payload.ImageFilePath)
                };
                return bmp;
            }

            if (payload.BgraPixels != null && payload.BgraPixels.Length == IconSize * IconSize * 4)
            {
                using var sb = new SoftwareBitmap(
                    BitmapPixelFormat.Bgra8,
                    IconSize,
                    IconSize,
                    BitmapAlphaMode.Premultiplied);
                sb.CopyFromBuffer(payload.BgraPixels.AsBuffer());

                var source = new SoftwareBitmapSource();
                await source.SetBitmapAsync(sb);
                return source;
            }
        }
        catch { }

        return null;
    }

    private static string? TryResolveMsixManifestLogo(string exePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(exePath);
            for (int depth = 0; depth < 3 && !string.IsNullOrWhiteSpace(dir); depth++)
            {
                string manifestPath = Path.Combine(dir, "AppxManifest.xml");
                if (File.Exists(manifestPath))
                {
                    string xml = File.ReadAllText(manifestPath);
                    string? relLogo = MatchFirst(Square44Regex, xml)
                        ?? MatchFirst(Square150Regex, xml)
                        ?? MatchFirst(GenericLogoRegex, xml);

                    if (!string.IsNullOrWhiteSpace(relLogo))
                    {
                        string? resolved = ResolveQualifiedAssetPath(dir, relLogo.Trim());
                        if (!string.IsNullOrWhiteSpace(resolved))
                        {
                            return resolved;
                        }
                    }
                    break;
                }
                dir = Path.GetDirectoryName(dir);
            }
        }
        catch { }

        return null;
    }

    private static string? MatchFirst(Regex regex, string input)
    {
        var m = regex.Match(input);
        return m.Success && m.Groups.Count > 1 ? m.Groups[1].Value : null;
    }

    private static string? ResolveQualifiedAssetPath(string packageRoot, string relativeLogoPath)
    {
        string combined = Path.Combine(packageRoot, relativeLogoPath.Replace('/', '\\'));
        string? assetDir = Path.GetDirectoryName(combined);
        string stem = Path.GetFileNameWithoutExtension(combined);
        string ext = Path.GetExtension(combined);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";

        if (string.IsNullOrWhiteSpace(assetDir) || !Directory.Exists(assetDir))
        {
            return File.Exists(combined) ? combined : null;
        }

        // Prefer unplated targetsize PNGs (crisp transparent app icons without solid Windows tile boxes!)
        string[] preferredSuffixes =
        {
            ".altform-unplated_targetsize-48",
            ".targetsize-48_altform-unplated",
            ".altform-unplated_targetsize-64",
            ".targetsize-64_altform-unplated",
            ".altform-unplated_targetsize-32",
            ".targetsize-32_altform-unplated",
            ".altform-unplated_targetsize-44",
            ".targetsize-44_altform-unplated",
            ".targetsize-48",
            ".targetsize-64",
            ".targetsize-32",
            ".scale-200",
            ".scale-150",
            ".scale-125",
            ".scale-100"
        };

        foreach (var suffix in preferredSuffixes)
        {
            string candidate = Path.Combine(assetDir, stem + suffix + ext);
            if (File.Exists(candidate)) return candidate;
        }

        if (File.Exists(combined)) return combined;

        // Fallback wildcard match in same directory (excluding high-contrast & light-unplated dark-only variants)
        try
        {
            var matches = Directory.GetFiles(assetDir, $"{stem}*{ext}")
                .Where(f => !f.Contains("contrast-", StringComparison.OrdinalIgnoreCase)
                         && !f.Contains("lightunplated", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.Contains("unplated", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.Contains("48", StringComparison.OrdinalIgnoreCase) || f.Contains("200", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count > 0) return matches[0];
        }
        catch { }

        return null;
    }

    private static string? TryFindSiblingIconFile(string exePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrWhiteSpace(dir)) return null;

            string stem = Path.GetFileNameWithoutExtension(exePath);
            string[] candidates =
            {
                Path.Combine(dir, "app.ico"),
                Path.Combine(dir, "icon.ico"),
                Path.Combine(dir, stem + ".ico")
            };

            foreach (var c in candidates)
            {
                if (File.Exists(c)) return c;
            }
        }
        catch { }
        return null;
    }

    private static byte[]? RenderIconToBgraPremultiplied(IntPtr hIcon)
    {
        int byteCount = IconSize * IconSize * 4;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr prevObj = IntPtr.Zero;

        try
        {
            memDc = CreateCompatibleDC(IntPtr.Zero);
            if (memDc == IntPtr.Zero) return null;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = IconSize,
                    biHeight = -IconSize, // Top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                }
            };

            hBitmap = CreateDIBSection(memDc, ref bmi, DIB_RGB_COLORS, out IntPtr pBits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || pBits == IntPtr.Zero) return null;

            prevObj = SelectObject(memDc, hBitmap);

            var pixels = new byte[byteCount];
            Marshal.Copy(pixels, 0, pBits, byteCount);

            if (!DrawIconEx(memDc, 0, 0, hIcon, IconSize, IconSize, 0, IntPtr.Zero, DI_NORMAL))
            {
                return null;
            }
            GdiFlush();
            Marshal.Copy(pBits, pixels, 0, byteCount);

            bool hasAlpha = false;
            bool hasColor = false;
            for (int i = 0; i < byteCount; i += 4)
            {
                if (pixels[i + 3] > 0) hasAlpha = true;
                if (pixels[i] > 0 || pixels[i + 1] > 0 || pixels[i + 2] > 0) hasColor = true;
            }

            if (!hasAlpha && hasColor)
            {
                var maskBuf = new byte[byteCount];
                Array.Fill(maskBuf, (byte)0xFF);
                Marshal.Copy(maskBuf, 0, pBits, byteCount);

                if (DrawIconEx(memDc, 0, 0, hIcon, IconSize, IconSize, 0, IntPtr.Zero, DI_MASK))
                {
                    GdiFlush();
                    Marshal.Copy(pBits, maskBuf, 0, byteCount);

                    for (int i = 0; i < byteCount; i += 4)
                    {
                        bool isOpaque = maskBuf[i] == 0 && maskBuf[i + 1] == 0 && maskBuf[i + 2] == 0;
                        if (isOpaque)
                        {
                            pixels[i + 3] = 255;
                        }
                        else
                        {
                            pixels[i] = 0;
                            pixels[i + 1] = 0;
                            pixels[i + 2] = 0;
                            pixels[i + 3] = 0;
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < byteCount; i += 4)
                    {
                        if (pixels[i] > 0 || pixels[i + 1] > 0 || pixels[i + 2] > 0)
                        {
                            pixels[i + 3] = 255;
                        }
                    }
                }
            }
            else if (hasAlpha)
            {
                for (int i = 0; i < byteCount; i += 4)
                {
                    byte a = pixels[i + 3];
                    if (a == 0)
                    {
                        pixels[i] = 0;
                        pixels[i + 1] = 0;
                        pixels[i + 2] = 0;
                    }
                    else if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a)
                    {
                        pixels[i] = (byte)((pixels[i] * a) / 255);
                        pixels[i + 1] = (byte)((pixels[i + 1] * a) / 255);
                        pixels[i + 2] = (byte)((pixels[i + 2] * a) / 255);
                    }
                }
            }
            else
            {
                return null;
            }

            return pixels;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (prevObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, prevObj);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
        }
    }
}
