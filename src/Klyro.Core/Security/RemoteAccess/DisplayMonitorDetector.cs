using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Klyro.Core.Security.RemoteAccess;

public sealed record DisplayMonitorDescriptor(
    int Index,
    string DeviceName,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsPrimary)
{
    public string DisplaySpec => IsPrimary
        ? $"{Width}x{Height} Primary"
        : $"{Width}x{Height} Display {Index}";
}

public interface IDisplayMonitorProvider
{
    IReadOnlyList<DisplayMonitorDescriptor> GetActiveMonitors();
}

/// <summary>
/// Live Win32 EnumDisplayMonitors provider returning physical, HDMI/USB-C, and wireless/virtual extended displays.
/// </summary>
public sealed class SystemDisplayMonitorProvider : IDisplayMonitorProvider
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    public IReadOnlyList<DisplayMonitorDescriptor> GetActiveMonitors()
    {
        var list = new List<DisplayMonitorDescriptor>();
        if (!OperatingSystem.IsWindows()) return list;

        try
        {
            int idx = 0;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMon, ref info))
                {
                    int w = Math.Max(0, info.rcMonitor.Right - info.rcMonitor.Left);
                    int h = Math.Max(0, info.rcMonitor.Bottom - info.rcMonitor.Top);
                    if (w > 0 && h > 0)
                    {
                        idx++;
                        bool primary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                        list.Add(new DisplayMonitorDescriptor(
                            idx,
                            info.szDevice ?? $"DISPLAY{idx}",
                            info.rcMonitor.Left,
                            info.rcMonitor.Top,
                            w,
                            h,
                            primary));
                    }
                }
                return true;
            }, IntPtr.Zero);

            // Keep Primary monitor first so index 1 is always Primary and index 2 is Secondary
            list.Sort((a, b) => b.IsPrimary.CompareTo(a.IsPrimary));
            for (int i = 0; i < list.Count; i++)
            {
                list[i] = list[i] with { Index = i + 1 };
            }
        }
        catch { }

        return list;
    }
}

/// <summary>
/// Detects dual-monitor, extended HDMI/USB-C, Miracast wireless display, and virtual secondary displays.
/// </summary>
public sealed class DisplayMonitorDetector
{
    private readonly IDisplayMonitorProvider _provider;

    public DisplayMonitorDetector(IDisplayMonitorProvider? provider = null)
    {
        _provider = provider ?? new SystemDisplayMonitorProvider();
    }

    public IReadOnlyList<DisplayMonitorDescriptor> GetActiveMonitors() => _provider.GetActiveMonitors();

    public RemoteAccessDetectionResult Evaluate()
    {
        try
        {
            var monitors = _provider.GetActiveMonitors();
            if (monitors.Count > 1)
            {
                string specs = string.Join(" + ", monitors.Select(m => m.DisplaySpec));
                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.DualScreen,
                    Classification = EvidenceClassification.ActiveProcess,
                    Details = $"Multiple active displays detected ({monitors.Count} screens: {specs}). Disconnect secondary or wireless displays to continue.",
                    DetectedProcesses = monitors.Select(m => m.DisplaySpec).ToList(),
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            return RemoteAccessDetectionResult.ClearResult();
        }
        catch (Exception ex)
        {
            return RemoteAccessDetectionResult.Unavailable($"Display monitor check error: {ex.Message}");
        }
    }
}
