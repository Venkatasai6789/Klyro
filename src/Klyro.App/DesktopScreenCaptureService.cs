using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Klyro.Core.Authentication;
using Klyro.Core.Security.RemoteAccess;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Klyro_App;

/// <summary>
/// High-speed, zero-UI-blocking Windows multi-monitor screen capture service.
/// Uses Win32 BitBlt with SRCCOPY | CAPTUREBLT so genuine desktop proof (floating "Stop sharing"
/// bars, OBS toolbars, AnyDesk panels, yellow capture borders, and Monitor 2 contents) is captured
/// cleanly BEFORE Klyro displays any restriction overlay, then adaptively encodes to compact JPEG
/// Base64 strictly within Firebase Firestore limits for instant mobile viewing with zero buffering.
/// </summary>
public static class DesktopScreenCaptureService
{
    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const uint DIB_RGB_COLORS = 0;
    private const int BI_RGB = 0;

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
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
        IntPtr hdcSrc, int nXSrc, int nYSrc, uint dwRop);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines,
        [Out] byte[] lpvBits, ref BITMAPINFO lpbi, uint uUsage);

    private readonly struct RawMonitorCapture
    {
        public byte[] BgraPixels { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
    }

    private readonly struct EncodedDisplayResult
    {
        public string Base64 { get; init; }
        public int ByteSize { get; init; }
        public int ScaledWidth { get; init; }
        public int ScaledHeight { get; init; }
    }

    /// <summary>
    /// Captures Display 1 (and Display 2 when multiple monitors are active) entirely off the UI thread.
    /// If Klyro's Layer 2 WDA_EXCLUDEFROMCAPTURE content shield is active on captureShieldWindowHandle,
    /// temporarily lifts it for a single DWM frame (~16ms) during BitBlt and restores it immediately so
    /// external viewers see black while Super Admin / Faculty Admin receive crisp complete forensic proof.
    /// </summary>
    public static Task<CapturedEvidenceFrame?> CaptureAllDisplaysAsync(IntPtr captureShieldWindowHandle = default)
    {
        return Task.Run(async () =>
        {
            uint previousAffinity = 0;
            bool affinityTemporarilyLifted = false;

            try
            {
                long capturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var monitors = new SystemDisplayMonitorProvider().GetActiveMonitors();

                if (monitors.Count == 0)
                {
                    return null;
                }

                bool hasDual = monitors.Count > 1;
                var displaySpecs = monitors
                    .Select((m, idx) => $"{(m.IsPrimary ? "Primary" : $"Display {idx + 1}")} {m.Width}x{m.Height}")
                    .ToList();

                // Briefly suspend WDA_EXCLUDEFROMCAPTURE for ~16ms so BitBlt captures full forensic proof
                if (captureShieldWindowHandle != IntPtr.Zero &&
                    GetWindowDisplayAffinity(captureShieldWindowHandle, out previousAffinity) &&
                    previousAffinity != 0)
                {
                    if (SetWindowDisplayAffinity(captureShieldWindowHandle, 0))
                    {
                        affinityTemporarilyLifted = true;
                        try { DwmFlush(); DwmFlush(); } catch { }
                    }
                }

                // Capture Display 1 + optional Display 2 immediately back-to-back (~15-35ms total)
                // so both monitors reflect the exact same instant before any restriction overlay shows.
                RawMonitorCapture? primaryRaw;
                RawMonitorCapture? secondaryRaw;
                try
                {
                    primaryRaw = CaptureMonitorBgra(monitors[0]);
                    secondaryRaw = (primaryRaw != null && hasDual) ? CaptureMonitorBgra(monitors[1]) : null;
                }
                finally
                {
                    if (affinityTemporarilyLifted && captureShieldWindowHandle != IntPtr.Zero)
                    {
                        try { SetWindowDisplayAffinity(captureShieldWindowHandle, previousAffinity); } catch { }
                        affinityTemporarilyLifted = false;
                    }
                }

                if (primaryRaw == null)
                {
                    return null;
                }

                // Adaptive JPEG compression targets keeping total document fast & strictly under Firestore rules
                int maxWidth = secondaryRaw != null ? 1024 : 1280;
                int perDisplayTargetBytes = secondaryRaw != null ? 175_000 : 280_000;
                int perDisplayHardMaxBytes = secondaryRaw != null ? 195_000 : 330_000;

                var primaryEncoded = await EncodeAdaptiveJpegAsync(
                    primaryRaw.Value,
                    maxWidth,
                    perDisplayTargetBytes,
                    perDisplayHardMaxBytes).ConfigureAwait(false);

                if (primaryEncoded == null || string.IsNullOrEmpty(primaryEncoded.Value.Base64))
                {
                    return null;
                }

                EncodedDisplayResult? secondaryEncoded = null;
                if (secondaryRaw != null)
                {
                    secondaryEncoded = await EncodeAdaptiveJpegAsync(
                        secondaryRaw.Value,
                        maxWidth,
                        perDisplayTargetBytes,
                        perDisplayHardMaxBytes).ConfigureAwait(false);
                }

                int totalByteSize = primaryEncoded.Value.ByteSize + (secondaryEncoded?.ByteSize ?? 0);
                totalByteSize = Math.Clamp(totalByteSize, 1, FirebaseIncidentEvidenceService.MaxFirestoreByteSize);

                return new CapturedEvidenceFrame
                {
                    DataBase64 = primaryEncoded.Value.Base64,
                    SecondaryDataBase64 = secondaryEncoded?.Base64,
                    Width = primaryEncoded.Value.ScaledWidth,
                    Height = primaryEncoded.Value.ScaledHeight,
                    ByteSize = totalByteSize,
                    DisplayCount = monitors.Count,
                    DisplaySpecs = displaySpecs,
                    CapturedAtMs = capturedAtMs
                };
            }
            catch
            {
                if (affinityTemporarilyLifted && captureShieldWindowHandle != IntPtr.Zero)
                {
                    try { SetWindowDisplayAffinity(captureShieldWindowHandle, previousAffinity); } catch { }
                }
                return null;
            }
        });
    }

    private static RawMonitorCapture? CaptureMonitorBgra(DisplayMonitorDescriptor monitor)
    {
        if (monitor.Width <= 0 || monitor.Height <= 0) return null;

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;

            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;

            hBitmap = CreateCompatibleBitmap(screenDc, monitor.Width, monitor.Height);
            if (hBitmap == IntPtr.Zero) return null;

            oldBitmap = SelectObject(memDc, hBitmap);

            // CAPTUREBLT captures layered windows (floating "Stop sharing" bars, AnyDesk/TeamViewer panels,
            // OBS indicators, Snipping Tool overlays) that normal SRCCOPY misses!
            bool bltOk = BitBlt(
                memDc, 0, 0, monitor.Width, monitor.Height,
                screenDc, monitor.Left, monitor.Top,
                SRCCOPY | CAPTUREBLT);

            if (!bltOk)
            {
                bltOk = BitBlt(
                    memDc, 0, 0, monitor.Width, monitor.Height,
                    screenDc, monitor.Left, monitor.Top,
                    SRCCOPY);
                if (!bltOk) return null;
            }

            int stride = monitor.Width * 4;
            byte[] pixels = new byte[stride * monitor.Height];

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = monitor.Width,
                    biHeight = -monitor.Height, // negative => top-down DIB matching BitmapEncoder
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                    biSizeImage = (uint)pixels.Length
                }
            };

            int scanLines = GetDIBits(memDc, hBitmap, 0, (uint)monitor.Height, pixels, ref bmi, DIB_RGB_COLORS);
            if (scanLines == 0) return null;

            return new RawMonitorCapture
            {
                BgraPixels = pixels,
                Width = monitor.Width,
                Height = monitor.Height
            };
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
            {
                SelectObject(memDc, oldBitmap);
            }
            if (hBitmap != IntPtr.Zero)
            {
                DeleteObject(hBitmap);
            }
            if (memDc != IntPtr.Zero)
            {
                DeleteDC(memDc);
            }
            if (screenDc != IntPtr.Zero)
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    private static async Task<EncodedDisplayResult?> EncodeAdaptiveJpegAsync(
        RawMonitorCapture raw,
        int initialMaxWidth,
        int targetBytes,
        int hardMaxBytes)
    {
        (int maxW, double quality)[] ladder =
        {
            (initialMaxWidth, 0.72),
            (initialMaxWidth, 0.56),
            (Math.Min(initialMaxWidth, 960), 0.45),
            (800, 0.38)
        };

        EncodedDisplayResult? bestEffort = null;

        foreach (var (maxW, quality) in ladder)
        {
            var encoded = await EncodeSinglePassJpegAsync(raw, maxW, quality).ConfigureAwait(false);
            if (encoded == null) continue;

            bestEffort = encoded;

            if (encoded.Value.ByteSize <= targetBytes &&
                encoded.Value.Base64.Length <= FirebaseIncidentEvidenceService.MaxFirestoreBase64Length)
            {
                return encoded;
            }

            if (encoded.Value.ByteSize <= hardMaxBytes &&
                encoded.Value.Base64.Length <= FirebaseIncidentEvidenceService.MaxFirestoreBase64Length &&
                quality <= 0.56)
            {
                return encoded;
            }
        }

        if (bestEffort != null &&
            bestEffort.Value.Base64.Length <= FirebaseIncidentEvidenceService.MaxFirestoreBase64Length &&
            bestEffort.Value.ByteSize <= FirebaseIncidentEvidenceService.MaxFirestoreByteSize)
        {
            return bestEffort;
        }

        return null;
    }

    private static async Task<EncodedDisplayResult?> EncodeSinglePassJpegAsync(
        RawMonitorCapture raw,
        int maxWidth,
        double jpegQuality)
    {
        try
        {
            int scaledW = raw.Width;
            int scaledH = raw.Height;
            if (raw.Width > maxWidth && raw.Width > 0)
            {
                double ratio = (double)maxWidth / raw.Width;
                scaledW = maxWidth;
                scaledH = Math.Max(1, (int)Math.Round(raw.Height * ratio));
            }

            using var memStream = new InMemoryRandomAccessStream();
            var props = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue((float)jpegQuality, Windows.Foundation.PropertyType.Single)
            };

            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, memStream, props);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                (uint)raw.Width,
                (uint)raw.Height,
                96,
                96,
                raw.BgraPixels);

            if (scaledW != raw.Width || scaledH != raw.Height)
            {
                encoder.BitmapTransform.ScaledWidth = (uint)scaledW;
                encoder.BitmapTransform.ScaledHeight = (uint)scaledH;
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            }

            await encoder.FlushAsync();

            ulong size = memStream.Size;
            if (size == 0 || size > int.MaxValue) return null;

            memStream.Seek(0);
            byte[] jpegBytes = new byte[size];
            using (var reader = new DataReader(memStream.GetInputStreamAt(0)))
            {
                await reader.LoadAsync((uint)size);
                reader.ReadBytes(jpegBytes);
            }

            string base64 = Convert.ToBase64String(jpegBytes);
            return new EncodedDisplayResult
            {
                Base64 = base64,
                ByteSize = jpegBytes.Length,
                ScaledWidth = scaledW,
                ScaledHeight = scaledH
            };
        }
        catch
        {
            return null;
        }
    }
}
