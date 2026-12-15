using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Klyro.Core.Security.Workspace;

/// <summary>
/// Pure, deterministic 5-Tier Windows OS Safety Armor.
/// Guarantees that kernel processes, Session 0 services, BSOD-critical processes (IsProcessCritical),
/// Klyro's own WebView2 process tree, Windows Shell/DriverStore, GPU/audio/laptop OEM companions,
/// antivirus engines, and assistive accessibility tools are NEVER classified as closeable.
/// </summary>
public static class ProcessSafetyClassifier
{
    // ── Tier 3a: Explicitly Prohibited Capture, Remote-Access, AI, Chat & Cheat Apps ──
    // Checked BEFORE generic Windows path rules so Microsoft capture/AI/phone tools ARE closed safely.
    private static readonly HashSet<string> ProhibitedApps = new(StringComparer.OrdinalIgnoreCase)
    {
        // Remote desktop & OEM phone-to-PC suites
        "v_remote_service", "v_file_drag", "vivopcsuite", "vivoofficekit",
        "anydesk", "teamviewer", "ultraviewer", "rustdesk",
        "winvnc", "vncserver", "tvnserver", "srfeature", "strwinclt",
        "logmein", "parsec",
        "remoting_desktop", "remote_assistance_host", "remote_assistance_host_uiaccess", "remoting_start_host",
        "quickassist", "msra", "mstsc",
        "splashtop", "splashtopstreamer", "ammyy", "supremo", "aeroadmin",
        "tightvnc", "realvnc", "sunshine", "moonlight", "meshagent",
        "todesk", "todeskd", "sunloginclient", "orayremote", "deskin", "hoptodesk",
        "nomachine", "nxnode", "nxplayer", "awesun", "raylink",
        "zohoassist", "screenconnect", "dwagent", "remotepc",
        "scrcpy", "airdroid", "apowermirror", "letsview", "spacedesk", "duet",
        "glidex", "samsungflow", "huaweishare", "oplusconnect", "smartconnect", "readyfor", "intelunison",

        // Screen recorders, capture bars & overlays
        "obs64", "obs", "bdcam", "bandicam", "camtasia", "camrecorder",
        "sharex", "loom", "screenrec", "movaviscreenrecorder", "flashbackrecorder",
        "activepresenter", "streamlabs", "xsplit", "xsplit.core", "fraps", "icecreamscreenrecorder",
        "nvidia overlay", "nvsphelper64", "nvsphelper",
        "snippingtool", "screenclippinghost",
        "gamebar", "gamebarft", "gamebarftserver", "gamebarpresencewriter",
        "xboxgamingoverlay", "xboxgamingoverlayhost",

        // AI assistants, local LLMs, phone link, chat & debugging/cheat tools
        "copilotapp", "copilotapphost", "copilot", "chatgpt", "claude",
        "ollama", "ollama app", "lmstudio", "jan",
        "phoneexperiencehost", "yourphoneappproxyhost", "yourphone",
        "discord", "teams", "ms-teams", "zoom", "slack", "telegram", "whatsapp", "skype",
        "wireshark", "cheatengine", "processhacker", "fiddler", "x64dbg"
    };

    // ── Tier 3b: User-launched Windows built-in utilities explicitly safe to close ──
    private static readonly HashSet<string> CloseableWindowsUserUtilities = new(StringComparer.OrdinalIgnoreCase)
    {
        "notepad", "mspaint", "calc", "calculatorapp", "wordpad",
        "windowsterminal", "wt", "cmd", "powershell", "pwsh",
        "taskmgr", "regedit", "mmc", "mspub", "winword", "excel", "powerpnt", "onenote",
        "widgetboard", "widgetservice", "xboxpcapp", "xboxpcappft", "xboxpctray"
    };

    // ── Tier 4a: Core Windows OS Shell, Compositor, Input, Security & Host Infrastructure ──
    private static readonly HashSet<string> ProtectedWindowsCoreProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "idle", "system", "registry", "memory compression", "secure system",
        "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
        "dwm", "explorer", "sihost", "ctfmon", "svchost", "taskhostw", "taskhost",
        "fontdrvhost", "conhost", "openconsole", "dllhost", "runtimebroker",
        "startmenuexperiencehost", "shellexperiencehost", "searchhost", "searchapp", "searchindexer",
        "textinputhost", "shellhost", "lockapp", "logonui",
        "securityhealthsystray", "securityhealthservice", "msmpeng", "nissrv", "mpdefendercoreservice",
        "defendersessionhelper", "microsoftsecurityapp", "monotificationux",
        "microsoftstartfeedprovider", "crossdeviceservice", "onedrive", "filecoauth",
        "mspcmanager", "mspcmanagercore",
        "smartscreen", "audiodg", "spoolsv", "wmiprvse", "aggregatorhost",
        "applicationframehost", "useroobebroker", "backgroundtaskhost", "comppkgsrv",
        "systemsettings", "wudfhost", "dashost", "credentialuibroker", "consent",
        "rundll32", "softlandingtask", "storedesktopextension", "uihost",
        "tiworker", "trustedinstaller", "mousocoreworker", "waasmedicagent", "upfc",
        "chsime", "tabtip", "ctfmon", "werfault", "wermgr", "sppsvc", "sihclient",
        "klyro.app", "klyro"
    };

    // ── Tier 4b: GPU, Audio, Laptop Thermal/Hotkey/Trackpad Drivers & Antivirus/EDR ──
    private static readonly HashSet<string> ProtectedDriverAndVendorProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // AMD GPU
        "amdrsserv", "radeonsoftware", "amdow", "amdrssrcext", "atieclxx", "atiesrxx", "cncmd", "amdnoiseSuppression",
        // NVIDIA GPU (note: "NVIDIA Overlay" is explicitly in ProhibitedApps above and NOT here)
        "nvcontainer", "nvdisplay.container", "nvtelemetrycontainer", "nvnodejslauncher",
        // Intel GPU & chipset
        "igfxem", "igfxhk", "igfxtray", "igfxcuiservice", "igfxcuiservicen", "oneapp.igcc.winservice", "intelgraphicsexperience",
        // Audio & trackpad
        "rtkauduservice64", "rtkauduservice32", "rtkngui64", "ravbg64",
        "wavessvc64", "wavesmaxxaudio", "dolbydax2api", "dax3api", "dolbyaudio",
        "syntpenh", "syntpenhservice", "syntphelper", "etdctrl", "etdctrlhelper",
        // OEM laptop power, thermal, display & hotkey services
        "asusoptimizationstartuptask", "asushotkey", "asusosd", "ashotplugctrl",
        "asmonitorcontrol", "asussmartdisplaycontrol", "acpowernotification",
        "asus_framework", "armourycrate", "armourycrate.usersessionhelper", "armouryhtmldebugserver",
        "armourysocketserver", "aacambientlighting", "asusscreenxpertui", "asusscreenxperthostservice",
        "asuswifismartconnect", "glidexremoteservice", "glidexservice", "glidexserviceext",
        "dellpowermanager", "hpsystemeventutilityhost", "lenovoutility", "fnkey",
        // Antivirus / Endpoint Security
        "avp", "avpui", "ekrn", "egui", "bdagent", "vsserv", "mbamservice", "mbamtray",
        "avastsvc", "avastui", "avgsvc", "csfalconservice", "sentinelagent", "sentinelone",
        // WSL host transport daemons (keep Windows subsystem clean without hanging)
        "wslhost", "wslrelay", "wslservice", "wsl"
    };

    private static readonly string WindowsDir =
        string.IsNullOrWhiteSpace(Environment.GetFolderPath(Environment.SpecialFolder.Windows))
            ? @"C:\Windows"
            : Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');

    private static readonly string[] ProtectedPathPrefixes = new[]
    {
        @"C:\Windows\System32\DriverStore\",
        @"C:\Windows\SystemApps\",
        @"C:\Windows\ImmersiveControlPanel\",
        @"C:\Windows\Servicing\",
        @"C:\Windows\WinSxS\",
        @"C:\Windows\UUS\",
        @"C:\ProgramData\Microsoft\Windows Defender\",
        @"C:\Program Files\WSL\",
        WindowsDir + @"\System32\DriverStore\",
        WindowsDir + @"\SystemApps\",
        WindowsDir + @"\ImmersiveControlPanel\",
        WindowsDir + @"\Servicing\",
        WindowsDir + @"\WinSxS\",
        WindowsDir + @"\UUS\"
    };

    // Friendly application names for crisp UI presentation
    private static readonly Dictionary<string, string> FriendlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome",
        ["msedge"] = "Microsoft Edge",
        ["firefox"] = "Mozilla Firefox",
        ["brave"] = "Brave Browser",
        ["opera"] = "Opera Browser",
        ["vivaldi"] = "Vivaldi Browser",
        ["arc"] = "Arc Browser",
        ["code"] = "Visual Studio Code",
        ["devenv"] = "Visual Studio",
        ["antigravity"] = "Antigravity",
        ["cursor"] = "Cursor",
        ["idea64"] = "IntelliJ IDEA",
        ["pycharm64"] = "PyCharm",
        ["notepad"] = "Notepad",
        ["notepad++"] = "Notepad++",
        ["windowsterminal"] = "Windows Terminal",
        ["wt"] = "Windows Terminal",
        ["cmd"] = "Command Prompt",
        ["powershell"] = "Windows PowerShell",
        ["pwsh"] = "PowerShell",
        ["winword"] = "Microsoft Word",
        ["excel"] = "Microsoft Excel",
        ["powerpnt"] = "PowerPoint",
        ["onenote"] = "OneNote",
        ["mspaint"] = "Paint",
        ["calc"] = "Calculator",
        ["calculatorapp"] = "Calculator",
        ["obs64"] = "OBS Studio",
        ["obs"] = "OBS Studio",
        ["snippingtool"] = "Snipping Tool",
        ["screenclippinghost"] = "Snipping Overlay",
        ["nvidia overlay"] = "NVIDIA Overlay",
        ["nvsphelper64"] = "NVIDIA Overlay",
        ["nvsphelper"] = "NVIDIA Overlay",
        ["gamebar"] = "Xbox Game Bar",
        ["xboxgamingoverlay"] = "Xbox Game Bar",
        ["xboxpcapp"] = "Xbox App",
        ["xboxpcappft"] = "Xbox App",
        ["xboxpctray"] = "Xbox App",
        ["v_remote_service"] = "vivo Remote Service",
        ["v_file_drag"] = "vivo Office Kit",
        ["vivopcsuite"] = "vivo Office Kit",
        ["vivoofficekit"] = "vivo Office Kit",
        ["anydesk"] = "AnyDesk",
        ["teamviewer"] = "TeamViewer",
        ["rustdesk"] = "RustDesk",
        ["quickassist"] = "Quick Assist",
        ["mstsc"] = "Remote Desktop",
        ["todesk"] = "ToDesk",
        ["sunloginclient"] = "Sunlogin Remote",
        ["deskin"] = "DeskIn Remote",
        ["scrcpy"] = "Scrcpy Mirror",
        ["copilotapp"] = "Microsoft Copilot",
        ["copilotapphost"] = "Microsoft Copilot",
        ["copilot"] = "Microsoft Copilot",
        ["ollama"] = "Ollama AI",
        ["ollama app"] = "Ollama AI",
        ["lmstudio"] = "LM Studio AI",
        ["discord"] = "Discord",
        ["teams"] = "Microsoft Teams",
        ["ms-teams"] = "Microsoft Teams",
        ["zoom"] = "Zoom",
        ["slack"] = "Slack",
        ["telegram"] = "Telegram",
        ["whatsapp"] = "WhatsApp",
        ["spotify"] = "Spotify",
        ["vlc"] = "VLC Media Player",
        ["steam"] = "Steam",
        ["phoneexperiencehost"] = "Phone Link",
        ["yourphoneappproxyhost"] = "Phone Link",
        ["widgetboard"] = "Windows Widgets",
        ["widgetservice"] = "Windows Widgets",
        ["armourycrate"] = "Armoury Crate",
        ["sharex"] = "ShareX",
        ["loom"] = "Loom",
        ["bdcam"] = "Bandicam",
        ["camtasia"] = "Camtasia",
        ["wireshark"] = "Wireshark",
        ["fiddler"] = "Fiddler",
        ["cheatengine"] = "Cheat Engine",
        ["postgres"] = "PostgreSQL"
    };

    private static readonly Dictionary<string, string> DefaultAccessibilityWhitelist = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nvda"] = "NVDA",
        ["jaws"] = "JAWS",
        ["narrator"] = "Narrator",
        ["magnify"] = "Magnifier",
        ["osk"] = "On-Screen Keyboard",
        ["displayswitch"] = "Display Switch"
    };

    /// <summary>
    /// Computes the set of PIDs belonging to Klyro itself, its immediate parent launcher,
    /// and every descendant child process (including Klyro's own msedgewebview2.exe browser processes).
    /// </summary>
    public static HashSet<int> ComputeProtectedSelfTree(int selfPid, IReadOnlyList<InspectableProcessRecord> allProcesses)
    {
        var protectedPids = new HashSet<int> { selfPid };
        var childrenByParent = new Dictionary<int, List<int>>();

        foreach (var p in allProcesses)
        {
            if (p.ProcessName.StartsWith("Klyro", StringComparison.OrdinalIgnoreCase))
            {
                protectedPids.Add(p.Pid);
            }

            if (p.ParentPid > 0)
            {
                if (!childrenByParent.TryGetValue(p.ParentPid, out var list))
                {
                    list = new List<int>();
                    childrenByParent[p.ParentPid] = list;
                }
                list.Add(p.Pid);
            }
        }

        // BFS downward from selfPid and any Klyro* instance to protect every WebView2 / child helper owned by Klyro
        var queue = new Queue<int>(protectedPids);
        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            if (!childrenByParent.TryGetValue(cur, out var kids)) continue;
            foreach (int child in kids)
            {
                if (protectedPids.Add(child))
                {
                    queue.Enqueue(child);
                }
            }
        }

        return protectedPids;
    }

    public static ProcessSafetyVerdict Classify(
        InspectableProcessRecord proc,
        int currentSessionId,
        IReadOnlySet<int> protectedSelfTree,
        IEnumerable<string>? customAccessibilityWhitelist = null,
        IEnumerable<string>? additionalBlockedProcesses = null)
    {
        if (proc == null || string.IsNullOrWhiteSpace(proc.ProcessName))
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }

        string name = proc.ProcessName.Trim();

        // ── TIER 1: Kernel PIDs, Session 0 Services, and Klyro's own process + WebView2 tree ──
        if (proc.Pid <= 4 || proc.SessionId == 0 || protectedSelfTree.Contains(proc.Pid))
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }

        if (currentSessionId > 0 && proc.SessionId != currentSessionId)
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }

        // ── TIER 2: Kernel BSOD-Critical Process Guard (Win32 IsProcessCritical) ──
        if (proc.IsCriticalProcess)
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }

        // Never kill Accessibility tools
        if (DefaultAccessibilityWhitelist.ContainsKey(name))
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }
        if (customAccessibilityWhitelist != null &&
            customAccessibilityWhitelist.Any(a => string.Equals(a?.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }

        // Never kill Klyro binaries under any path
        if (name.StartsWith("Klyro", StringComparison.OrdinalIgnoreCase))
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }

        // ── TIER 3: Explicit Prohibited Apps & Capture/AI/Remote Overrides ──
        if (ProhibitedApps.Contains(name) ||
            (additionalBlockedProcesses != null &&
             additionalBlockedProcesses.Any(b => string.Equals(b?.Trim(), name, StringComparison.OrdinalIgnoreCase))))
        {
            return ProcessSafetyVerdict.TargetProhibitedApp;
        }

        // Explicitly closeable user utilities (Notepad, Paint, Terminal, Widgets, Xbox App, ArmouryCrate UI)
        if (CloseableWindowsUserUtilities.Contains(name))
        {
            return ProcessSafetyVerdict.TargetUserApp;
        }

        // ── TIER 4: Core Windows OS, Shell, DriverStore, GPU/Audio/OEM Drivers & Antivirus ──
        if (ProtectedWindowsCoreProcesses.Contains(name) || ProtectedDriverAndVendorProcesses.Contains(name))
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }

        if (!string.IsNullOrWhiteSpace(proc.ExecutablePath))
        {
            string path = proc.ExecutablePath.Trim();

            foreach (var prefix in ProtectedPathPrefixes)
            {
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return ProcessSafetyVerdict.ProtectedSystem;
                }
            }

            // Protect remaining System32/SysWOW64 OS internals not explicitly listed as closeable utilities
            if (path.StartsWith(@"C:\Windows\System32\", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(@"C:\Windows\SysWOW64\", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(WindowsDir + @"\System32\", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(WindowsDir + @"\SysWOW64\", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessSafetyVerdict.ProtectedSystem;
            }

            // Protect AMD/NVIDIA/Intel driver packages under WindowsApps or Program Files
            if (path.Contains("AdvancedMicroDevicesInc", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("RealtekSemiconductor", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("IntelCorporation", StringComparison.OrdinalIgnoreCase) && !name.Contains("unison", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessSafetyVerdict.ProtectedSystem;
            }
        }

        // Also protect third-party WebView2 helpers owned by protected OEM/System apps
        if (name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase))
        {
            // External msedgewebview2 (not in Klyro's tree) is closed automatically when its parent app closes;
            // skip showing standalone "msedgewebview2" noise unless it has its own visible window.
            return proc.HasVisibleWindow ? ProcessSafetyVerdict.TargetUserApp : ProcessSafetyVerdict.ProtectedSystem;
        }

        // Protect unknown non-prohibited elevated/SYSTEM background daemons whose image path cannot be queried
        // from standard user context and that have no visible window (e.g., OEM audio/hardware/tray services).
        // Prohibited remote/capture/AI daemons (e.g., v_remote_service, TeamViewer, AnyDesk) were ALREADY caught in Tier 3!
        if (string.IsNullOrWhiteSpace(proc.ExecutablePath) && !proc.HasVisibleWindow)
        {
            return ProcessSafetyVerdict.ProtectedSystem;
        }

        // ── TIER 5: Remaining User-Session Applications ──
        return ProcessSafetyVerdict.TargetUserApp;
    }

    public static string ResolveFriendlyName(string processName, string? fileDescription)
    {
        if (FriendlyNames.TryGetValue(processName, out string? mapped))
        {
            return mapped;
        }

        if (!string.IsNullOrWhiteSpace(fileDescription))
        {
            string cleaned = fileDescription.Trim();
            if (cleaned.Length is >= 2 and <= 40 &&
                !cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !cleaned.Contains("host process", StringComparison.OrdinalIgnoreCase))
            {
                return cleaned;
            }
        }

        string pretty = processName.Replace('_', ' ').Replace('-', ' ').Trim();
        if (string.IsNullOrEmpty(pretty)) return processName;
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(pretty.ToLowerInvariant());
    }

    public static string ResolveGroupKey(string processName, string friendlyName)
    {
        // Collapse related helper processes under one logical app card (e.g., XboxPcApp + XboxPcTray -> "Xbox App")
        return friendlyName.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Returns a concise, end-user-friendly category label (never geeky process counts)
    /// for crisp secondary metadata inside Workspace Cleanup tiles.
    /// </summary>
    public static string ResolveCategoryLabel(string processName, CleanupTargetCategory category)
    {
        string n = (processName ?? string.Empty).Trim().ToLowerInvariant();

        if (n is "copilotapp" or "copilotapphost" or "copilot" or "chatgpt" or "claude"
            or "ollama" or "ollama app" or "lmstudio" or "jan")
            return "AI assistant";

        if (n is "v_remote_service" or "v_file_drag" or "vivopcsuite" or "vivoofficekit"
            or "anydesk" or "teamviewer" or "ultraviewer" or "rustdesk" or "mstsc"
            or "quickassist" or "msra" or "todesk" or "todeskd" or "sunloginclient"
            or "deskin" or "hoptodesk" or "parsec" or "logmein" or "winvnc" or "vncserver"
            or "tvnserver" or "splashtop" or "splashtopstreamer" or "remoting_desktop"
            or "scrcpy" or "airdroid" or "apowermirror" or "letsview" or "spacedesk" or "duet")
            return "Remote access";

        if (n is "nvidia overlay" or "nvsphelper64" or "nvsphelper" or "gamebar"
            or "xboxgamingoverlay" or "xboxgamingoverlayhost")
            return "Screen overlay";

        if (n is "obs64" or "obs" or "bdcam" or "bandicam" or "camtasia" or "camrecorder"
            or "sharex" or "loom" or "screenrec" or "movaviscreenrecorder" or "flashbackrecorder"
            or "activepresenter" or "streamlabs" or "xsplit" or "fraps" or "snippingtool" or "screenclippinghost")
            return "Screen capture";

        if (n is "phoneexperiencehost" or "yourphoneappproxyhost" or "yourphone")
            return "Phone sync";

        if (n is "discord" or "teams" or "ms-teams" or "zoom" or "slack" or "telegram" or "whatsapp" or "skype")
            return "Messaging";

        if (n is "wireshark" or "cheatengine" or "processhacker" or "fiddler" or "x64dbg")
            return "System tool";

        if (n is "chrome" or "msedge" or "firefox" or "brave" or "opera" or "vivaldi" or "arc")
            return "Web browser";

        if (n is "code" or "devenv" or "antigravity" or "cursor" or "idea64" or "pycharm64" or "notepad++" or "language_server")
            return "Developer tool";

        if (n is "windowsterminal" or "wt" or "cmd" or "powershell" or "pwsh")
            return "Terminal";

        if (n is "winword" or "excel" or "powerpnt" or "onenote" or "notepad" or "wordpad" or "mspaint")
            return "Document editor";

        if (n is "spotify" or "vlc" or "steam" or "xboxpcapp" or "xboxpcappft" or "xboxpctray")
            return "Media & gaming";

        if (n is "postgres" or "node" or "dotnet" or "python" or "java" or "javaw")
            return "Runtime service";

        if (n is "widgetboard" or "widgetservice")
            return "Desktop widget";

        return category switch
        {
            CleanupTargetCategory.ProhibitedSecurityRisk => "Restricted tool",
            CleanupTargetCategory.OpenApplication => "Open app",
            _ => "Background app"
        };
    }
}
