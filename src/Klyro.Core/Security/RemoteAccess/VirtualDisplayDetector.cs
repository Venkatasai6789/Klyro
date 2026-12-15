using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Klyro.Core.Security.RemoteAccess;

public sealed record DisplayAdapterDescriptor(
    string DeviceName,
    string DeviceString,
    string DeviceId,
    bool IsActive);

public interface IDisplayAdapterProvider
{
    IReadOnlyList<DisplayAdapterDescriptor> GetActiveDisplayAdapters();
}

/// <summary>
/// Live Win32 EnumDisplayDevices provider inspecting active physical and Indirect Display (IDD) adapters.
/// Runs in &lt;0.5ms without WMI or administrator privileges.
/// </summary>
public sealed class SystemDisplayAdapterProvider : IDisplayAdapterProvider
{
    private const uint DISPLAY_DEVICE_ACTIVE = 0x00000001;
    private const uint DISPLAY_DEVICE_MIRRORING_DRIVER = 0x00000008;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    public IReadOnlyList<DisplayAdapterDescriptor> GetActiveDisplayAdapters()
    {
        var adapters = new List<DisplayAdapterDescriptor>();
        if (!OperatingSystem.IsWindows()) return adapters;

        try
        {
            for (uint devIdx = 0; devIdx < 32; devIdx++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevicesW(null, devIdx, ref dd, 0))
                {
                    break;
                }

                bool isActive = (dd.StateFlags & DISPLAY_DEVICE_ACTIVE) != 0;
                bool isMirror = (dd.StateFlags & DISPLAY_DEVICE_MIRRORING_DRIVER) != 0;
                if (isActive || isMirror)
                {
                    string desc = isMirror && !dd.DeviceString.Contains("Mirror", StringComparison.OrdinalIgnoreCase)
                        ? $"{dd.DeviceString} (Mirroring Driver)"
                        : dd.DeviceString;

                    adapters.Add(new DisplayAdapterDescriptor(
                        dd.DeviceName ?? string.Empty,
                        desc ?? string.Empty,
                        dd.DeviceID ?? string.Empty,
                        IsActive: true));
                }
            }
        }
        catch { }

        return adapters;
    }
}

/// <summary>
/// Layer 5: Detects software-emulated Indirect Display Drivers (IDD / IddCx), virtual ghost monitors,
/// and display mirroring drivers (Parsec VDD, spacedesk, Duet, Deskreen, Mirage, Virtual Display Driver).
/// </summary>
public sealed class VirtualDisplayDetector
{
    private static readonly string[] VirtualDisplayMarkers = new[]
    {
        "indirect display",
        "iddcx",
        "parsec virtual",
        "spacedesk",
        "duet display",
        "virtual display",
        "sudomaker",
        "deskreen",
        "mirage driver",
        "mirroring driver",
        "luminoncore",
        "amyuni",
        "usb mobile monitor",
        "superdisplay",
        "splashtop virtual",
        "teamviewer virtual",
        "anydesk virtual",
        "xvdd",
        "iddsampledriver"
    };

    private readonly IDisplayAdapterProvider _provider;

    public VirtualDisplayDetector(IDisplayAdapterProvider? provider = null)
    {
        _provider = provider ?? new SystemDisplayAdapterProvider();
    }

    public RemoteAccessDetectionResult Evaluate()
    {
        try
        {
            var adapters = _provider.GetActiveDisplayAdapters();
            var flagged = new List<string>();

            foreach (var adapter in adapters)
            {
                if (!adapter.IsActive) continue;
                string combined = $"{adapter.DeviceString} | {adapter.DeviceId}";
                foreach (var marker in VirtualDisplayMarkers)
                {
                    if (combined.Contains(marker, StringComparison.OrdinalIgnoreCase))
                    {
                        string label = string.IsNullOrWhiteSpace(adapter.DeviceString)
                            ? adapter.DeviceId
                            : adapter.DeviceString.Trim();
                        if (!flagged.Contains(label, StringComparer.OrdinalIgnoreCase))
                        {
                            flagged.Add(label);
                        }
                        break;
                    }
                }
            }

            if (flagged.Count > 0)
            {
                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.DualScreen,
                    Classification = EvidenceClassification.ActiveProcess,
                    ClientName = flagged[0],
                    Details = $"Virtual or indirect display driver detected ({string.Join(", ", flagged)}). Disable virtual displays and remote display drivers to continue.",
                    DetectedProcesses = flagged,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            return RemoteAccessDetectionResult.ClearResult();
        }
        catch (Exception ex)
        {
            return RemoteAccessDetectionResult.Unavailable($"Virtual display check error: {ex.Message}");
        }
    }
}
