using System;
using System.Collections.Generic;
using System.Linq;

namespace Klyro.Core.Security.RemoteAccess;

/// <summary>
/// Prohibited remote-control and screen-sharing application detector (Detection Layer B).
/// Distinguishes between interactive remote sessions, background service daemons in Session 0,
/// and legitimate accessibility software.
/// </summary>
public sealed class RemoteControlProcessDetector
{
    private static readonly HashSet<string> InteractiveRemoteControlApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "anydesk",
        "teamviewer",
        "ultraviewer",
        "rustdesk",
        "winvnc",
        "vncserver",
        "tvnserver",
        "srfeature",
        "strwinclt",
        "logmein",
        "parsec",
        "remoting_desktop",                 // Chrome Remote Desktop interactive session agent
        "remote_assistance_host",          // Chrome Remote Desktop assistance host
        "remote_assistance_host_uiaccess", // Chrome Remote Desktop elevated UI host
        "remoting_start_host",             // Chrome Remote Desktop startup host
        "quickassist",                     // Windows Quick Assist
        "msra",                            // Windows Remote Assistance
        "splashtop",                       // Splashtop Personal/Business
        "splashtopstreamer",
        "ammyy",                           // Ammyy Admin
        "supremo",                         // Supremo Remote Desktop
        "aeroadmin",                       // AeroAdmin
        "tightvnc",
        "realvnc",
        "sunshine",
        "moonlight",
        "meshagent",
        // OEM & Regional Phone-to-PC / Cross-Device Remote Control Suites
        "v_remote_service",                // vivo Office Kit / vivo PC Suite remote control
        "v_file_drag",                     // vivo Office Kit active remote bridge
        "vivopcsuite",
        "vivoofficekit",
        "todesk",                          // ToDesk Remote Desktop
        "todeskd",
        "sunloginclient",                  // Oray Sunlogin Remote
        "orayremote",
        "deskin",                          // DeskIn Remote Desktop
        "hoptodesk",                       // HopToDesk
        "nomachine",                       // NoMachine
        "nxnode",
        "nxplayer",
        "awesun",                          // AweSun Remote
        "raylink",                         // RayLink Remote
        "zohoassist",                      // Zoho Assist
        "screenconnect",                   // ConnectWise ScreenConnect
        "dwagent",                         // DWService
        "remotepc",                        // RemotePC
        "scrcpy",                          // Android scrcpy mirror/control
        "airdroid",                        // AirDroid
        "apowermirror",                    // ApowerMirror
        "letsview",                        // LetsView
        "spacedesk",                       // Spacedesk
        "duet",                            // Duet Display
        "glidex",                          // ASUS GlideX interactive client
        "samsungflow",                     // Samsung Flow
        "huaweishare",                     // Huawei Multi-Screen Collaboration
        "oplusconnect",                    // OPPO / OnePlus O+ Connect
        "smartconnect",                    // Lenovo / Motorola Smart Connect
        "readyfor",                        // Motorola Ready For
        "intelunison"                      // Intel Unison
    };

    private static readonly HashSet<string> RemoteServiceDaemons = new(StringComparer.OrdinalIgnoreCase)
    {
        "remoting_host",                    // Chrome Remote Desktop host
        "remoting_native_messaging_host",   // Chrome Remote Desktop helper
        "teamviewer_service",
        "ultraviewer_service",
        "v_remote_watch",                   // vivo Office Kit Session 0 watchdog service
        "todesk_service",
        "sunloginservice",
        "glidexremoteservice",              // ASUS GlideX Session 0 daemon (idle on ASUS laptops)
        "spacedeskservice",
        "anydesk_service"
    };

    private static readonly HashSet<string> KnownScreenSharingApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "obs64",
        "obs"
    };

    /// <summary>
    /// Dedicated third-party screen recorders — ALWAYS flagged unconditionally whenever running in the
    /// user session (even if minimized to the system tray or recording headlessly in the background).
    /// </summary>
    private static readonly HashSet<string> KnownScreenRecordingApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "bdcam",
        "bandicam",
        "camtasia",
        "camrecorder",
        "sharex",
        "loom",
        "screenrec",
        "movaviscreenrecorder",
        "flashbackrecorder",
        "activepresenter",
        "streamlabs",
        "xsplit",
        "xsplit.core",
        "fraps",
        "icecreamscreenrecorder"
    };

    /// <summary>
    /// Built-in Windows 11 UWP/OS capture hosts that Windows keeps preloaded in the background with a
    /// hidden 1x1 XAML window even when closed. Flagged immediately whenever they have a visible,
    /// uncloaked UI window or active recording toolbar (HasVisibleWindow == true), while ignoring
    /// idle headless OS preloaded instances.
    /// </summary>
    private static readonly HashSet<string> WindowsResidentCaptureApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "snippingtool",
        "screenclippinghost",
        "gamebar",
        "gamebarft",
        "gamebarftserver",
        "xboxgamingoverlay",
        "xboxgamingoverlayhost"
    };

    private static readonly HashSet<string> DefaultAccessibilityWhitelist = new(StringComparer.OrdinalIgnoreCase)
    {
        "nvda",
        "jaws",
        "narrator",
        "magnify",
        "osk",
        "displayswitch"
    };

    private readonly IProcessProvider _processProvider;
    private readonly HashSet<string> _prohibitedRemoteApps;
    private readonly HashSet<string> _accessibilityWhitelist;

    public RemoteControlProcessDetector(
        IProcessProvider? processProvider = null,
        IEnumerable<string>? additionalBlocked = null,
        IEnumerable<string>? accessibilityWhitelist = null)
    {
        _processProvider = processProvider ?? new SystemProcessProvider();
        _prohibitedRemoteApps = new HashSet<string>(InteractiveRemoteControlApps, StringComparer.OrdinalIgnoreCase);
        if (additionalBlocked != null)
        {
            foreach (var app in additionalBlocked)
            {
                if (!string.IsNullOrWhiteSpace(app)) _prohibitedRemoteApps.Add(app.Trim());
            }
        }

        _accessibilityWhitelist = new HashSet<string>(DefaultAccessibilityWhitelist, StringComparer.OrdinalIgnoreCase);
        if (accessibilityWhitelist != null)
        {
            foreach (var app in accessibilityWhitelist)
            {
                if (!string.IsNullOrWhiteSpace(app)) _accessibilityWhitelist.Add(app.Trim());
            }
        }
    }

    public RemoteAccessDetectionResult Evaluate(bool hasActiveRemoteSessionMetric = false)
    {
        try
        {
            var running = _processProvider.GetRunningProcesses();
            int userSessionId = _processProvider.CurrentSessionId;

            var detectedInteractive = new List<string>();
            var detectedSessionDaemons = new List<string>();
            var detectedSharing = new List<string>();
            var detectedRecording = new List<string>();

            foreach (var proc in running)
            {
                string name = proc.ProcessName;

                // Never flag assistive technology
                if (_accessibilityWhitelist.Contains(name))
                {
                    continue;
                }

                bool isUserSession = (proc.SessionId == userSessionId || proc.SessionId != 0 || userSessionId == 0);

                if (_prohibitedRemoteApps.Contains(name))
                {
                    if (isUserSession)
                    {
                        detectedInteractive.Add(name);
                    }
                    else
                    {
                        detectedSessionDaemons.Add(name);
                    }
                }
                else if (RemoteServiceDaemons.Contains(name))
                {
                    // A remote daemon running inside user desktop session indicates active remoting
                    if (proc.SessionId == userSessionId && userSessionId > 0)
                    {
                        detectedInteractive.Add(name);
                    }
                    else
                    {
                        detectedSessionDaemons.Add(name);
                    }
                }
                else if (KnownScreenSharingApps.Contains(name))
                {
                    if (isUserSession)
                    {
                        detectedSharing.Add(name);
                    }
                }
                else if (KnownScreenRecordingApps.Contains(name))
                {
                    if (isUserSession)
                    {
                        detectedRecording.Add(name);
                    }
                }
                else if (WindowsResidentCaptureApps.Contains(name))
                {
                    // Built-in Windows 11 capture apps (e.g., SnippingTool, GameBar) remain alive headlessly
                    // after closing; only flag when they actually have a visible/uncloaked window or recording bar.
                    if (isUserSession && proc.HasVisibleWindow)
                    {
                        detectedRecording.Add(name);
                    }
                }
            }

            // 1. Interactive remote tools running in candidate desktop are confirmed violations
            if (detectedInteractive.Count > 0)
            {
                var unique = detectedInteractive.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string names = string.Join(", ", unique);

                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.RemoteControlSoftware,
                    Classification = EvidenceClassification.ActiveProcess,
                    Details = $"Active remote access application running on this workstation: {names}.",
                    DetectedProcesses = unique,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            // 2. Corroborated daemons (if active remote session metric or remote connection is present)
            if (hasActiveRemoteSessionMetric && detectedSessionDaemons.Count > 0)
            {
                var unique = detectedSessionDaemons.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string names = string.Join(", ", unique);

                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.RemoteControlSoftware,
                    Classification = EvidenceClassification.CorroboratedViolation,
                    Details = $"Active remote desktop connection corroborated by remote service: {names}.",
                    DetectedProcesses = unique,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            // 3. Screen sharing tools (OBS stays ScreenSharing for backward-compatible detector contracts)
            if (detectedSharing.Count > 0)
            {
                var unique = detectedSharing.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string names = string.Join(", ", unique);

                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.ScreenSharing,
                    Classification = EvidenceClassification.ActiveProcess,
                    Details = $"Prohibited screen broadcast or sharing application detected: {names}.",
                    DetectedProcesses = unique,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            // 3b. Dedicated screen recording & capture tools
            if (detectedRecording.Count > 0)
            {
                var unique = detectedRecording.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string names = string.Join(", ", unique);

                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.ScreenRecording,
                    Classification = EvidenceClassification.ActiveProcess,
                    Details = $"Prohibited screen recording or capture application detected: {names}.",
                    DetectedProcesses = unique,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            // 4. Background service daemons running in Session 0 without corroborated remote session
            if (detectedSessionDaemons.Count > 0)
            {
                var unique = detectedSessionDaemons.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string names = string.Join(", ", unique);

                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ReviewRequired,
                    Category = DetectionCategory.RemoteControlSoftware,
                    Classification = EvidenceClassification.BackgroundService,
                    Details = $"Background remote service daemon running in Session 0: {names}. Manual review recommended.",
                    DetectedProcesses = unique,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            return RemoteAccessDetectionResult.ClearResult();
        }
        catch (Exception ex)
        {
            return RemoteAccessDetectionResult.Unavailable($"Process scan error: {ex.Message}");
        }
    }
}
