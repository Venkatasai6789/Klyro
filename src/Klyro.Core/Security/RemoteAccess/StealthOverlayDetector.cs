using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Klyro.Core.Security.RemoteAccess;

public sealed record TopmostOverlayWindowInfo(
    IntPtr Handle,
    int ProcessId,
    string ProcessName,
    string Title,
    uint DisplayAffinity,
    bool IsTopmost,
    bool IsLayered);

public interface IOverlayWindowProvider
{
    IReadOnlyList<TopmostOverlayWindowInfo> GetSuspiciousTopmostWindows();
}

/// <summary>
/// Enumerates visible non-system WS_EX_TOPMOST windows outside Klyro's own process
/// and inspects their Win32 Display Affinity (catching stealth AI overlays using WDA_EXCLUDEFROMCAPTURE).
/// </summary>
public sealed class SystemOverlayWindowProvider : IOverlayWindowProvider
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const uint WDA_MONITOR = 0x00000001;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    private static readonly HashSet<string> AllowedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "shellhost",
        "shellexperiencehost",
        "startmenuexperiencehost",
        "searchhost",
        "textinputhost",
        "applicationframehost",
        "dwm",
        "csrss",
        "lockapp",
        "taskmgr",
        "nvda",
        "jaws",
        "narrator",
        "magnify",
        "osk"
    };

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    public IReadOnlyList<TopmostOverlayWindowInfo> GetSuspiciousTopmostWindows()
    {
        var results = new List<TopmostOverlayWindowInfo>();
        if (!OperatingSystem.IsWindows()) return results;

        int selfPid = Environment.ProcessId;
        var procNameCache = new Dictionary<uint, string>();

        try
        {
            EnumWindows((hWnd, _) =>
            {
                try
                {
                    if (!IsWindowVisible(hWnd)) return true;

                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid == 0 || pid == selfPid) return true;

                    long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
                    bool isTopmost = (exStyle & WS_EX_TOPMOST) != 0;
                    bool isLayered = (exStyle & WS_EX_LAYERED) != 0;

                    GetWindowDisplayAffinity(hWnd, out uint affinity);
                    bool hidesFromCapture = affinity == WDA_EXCLUDEFROMCAPTURE || affinity == WDA_MONITOR;
                    if (!hidesFromCapture) return true;

                    // Ignore zero-size / 1x1 hidden helper windows
                    if (GetWindowRect(hWnd, out var rect))
                    {
                        int width = rect.Right - rect.Left;
                        int height = rect.Bottom - rect.Top;
                        if (width < 60 || height < 30) return true;
                    }

                    if (!procNameCache.TryGetValue(pid, out string? procName))
                    {
                        try
                        {
                            using var proc = Process.GetProcessById((int)pid);
                            procName = proc.ProcessName;
                        }
                        catch
                        {
                            procName = $"pid-{pid}";
                        }
                        procNameCache[pid] = procName;
                    }

                    if (AllowedSystemProcesses.Contains(procName) ||
                        procName.StartsWith("Klyro", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    var sb = new StringBuilder(256);
                    GetWindowText(hWnd, sb, sb.Capacity);

                    results.Add(new TopmostOverlayWindowInfo(
                        hWnd,
                        (int)pid,
                        procName,
                        sb.ToString().Trim(),
                        affinity,
                        isTopmost,
                        isLayered));
                }
                catch { }
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        return results;
    }
}

/// <summary>
/// Detects stealth capture-evading overlays (e.g., AI cheating HUDs using WDA_EXCLUDEFROMCAPTURE).
/// </summary>
public sealed class StealthOverlayDetector
{
    private readonly IOverlayWindowProvider _provider;

    public StealthOverlayDetector(IOverlayWindowProvider? provider = null)
    {
        _provider = provider ?? new SystemOverlayWindowProvider();
    }

    public RemoteAccessDetectionResult Evaluate()
    {
        try
        {
            var suspicious = _provider.GetSuspiciousTopmostWindows();
            if (suspicious.Count > 0)
            {
                var first = suspicious[0];
                string titlePart = string.IsNullOrWhiteSpace(first.Title) ? "Untitled overlay" : $"\"{first.Title}\"";
                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.StealthOverlay,
                    Classification = EvidenceClassification.ActiveProcess,
                    Details = $"Capture-evading stealth overlay detected ({first.ProcessName}, {titlePart}, WDA_EXCLUDEFROMCAPTURE=0x{first.DisplayAffinity:X}). Close unauthorized overlay software to continue.",
                    DetectedProcesses = suspicious.Select(s => s.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            return RemoteAccessDetectionResult.ClearResult();
        }
        catch (Exception ex)
        {
            return RemoteAccessDetectionResult.Unavailable($"Stealth overlay scan error: {ex.Message}");
        }
    }
}
