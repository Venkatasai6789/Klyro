using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Configuration;
using Klyro.Core.Security.Workspace;

namespace Klyro.SecurityTests;

public class WorkspaceCleanupTests
{
    private const int TestSessionId = 6;
    private const int KlyroSelfPid = 5000;

    private sealed class FakeProcessInspector : ISystemProcessInspector
    {
        public int CurrentProcessId { get; set; } = KlyroSelfPid;
        public int CurrentSessionId { get; set; } = TestSessionId;
        public List<InspectableProcessRecord> Processes { get; set; } = new();

        public IReadOnlyList<InspectableProcessRecord> SnapshotProcesses() => Processes.ToList();
    }

    private sealed class FakeProcessTerminator : IProcessTerminator
    {
        public List<int> GracefulRequestedPids { get; } = new();
        public List<int> ForceKilledPids { get; } = new();
        public List<string> StoppedServices { get; } = new();

        public HashSet<int> GracefulExitPids { get; } = new();
        public HashSet<int> AccessDeniedPids { get; } = new();
        public HashSet<int> ExitedPids { get; } = new();

        public bool TryRequestGracefulClose(int pid)
        {
            GracefulRequestedPids.Add(pid);
            if (GracefulExitPids.Contains(pid))
            {
                ExitedPids.Add(pid);
            }
            return true;
        }

        public bool HasProcessExited(int pid) => ExitedPids.Contains(pid);

        public SingleProcessTerminationOutcome ForceKillProcessTree(int pid)
        {
            ForceKilledPids.Add(pid);
            if (ExitedPids.Contains(pid))
            {
                return SingleProcessTerminationOutcome.AlreadyExited;
            }
            if (AccessDeniedPids.Contains(pid))
            {
                return SingleProcessTerminationOutcome.AccessDenied;
            }
            ExitedPids.Add(pid);
            return SingleProcessTerminationOutcome.Exited;
        }

        public bool TryStopProhibitedRemoteService(string serviceName)
        {
            StoppedServices.Add(serviceName);
            return true;
        }
    }

    private static InspectableProcessRecord MakeProc(
        int pid,
        string name,
        int parentPid = 100,
        int sessionId = TestSessionId,
        string? exePath = null,
        string? desc = null,
        bool hasWindow = false,
        bool isCritical = false) =>
        new(pid, parentPid, name, sessionId, exePath, desc, hasWindow, isCritical);

    [Fact]
    public void Tier1_ProtectsKernelSessionZeroOtherSessionsAndKlyroWebViewTree()
    {
        var all = new List<InspectableProcessRecord>
        {
            MakeProc(0, "Idle", 0, 0),
            MakeProc(4, "System", 0, 0),
            MakeProc(520, "csrss", 4, 0, @"C:\Windows\System32\csrss.exe", isCritical: true),
            MakeProc(700, "svchost", 520, 0, @"C:\Windows\System32\svchost.exe"),
            MakeProc(800, "chrome", 100, sessionId: 2, @"C:\Program Files\Google\Chrome\chrome.exe", hasWindow: true),
            MakeProc(KlyroSelfPid, "Klyro.App", 100, TestSessionId, @"C:\Klyro\Klyro.App.exe", hasWindow: true),
            MakeProc(5001, "msedgewebview2", KlyroSelfPid, TestSessionId, @"C:\Edge\msedgewebview2.exe"),
            MakeProc(5002, "msedgewebview2", 5001, TestSessionId, @"C:\Edge\msedgewebview2.exe", hasWindow: true),
            MakeProc(5003, "msedgewebview2", 5002, TestSessionId, @"C:\Edge\msedgewebview2.exe")
        };

        var tree = ProcessSafetyClassifier.ComputeProtectedSelfTree(KlyroSelfPid, all);
        Assert.Contains(KlyroSelfPid, tree);
        Assert.Contains(5001, tree);
        Assert.Contains(5002, tree);
        Assert.Contains(5003, tree);

        foreach (var proc in all)
        {
            var verdict = ProcessSafetyClassifier.Classify(proc, TestSessionId, tree);
            Assert.Equal(ProcessSafetyVerdict.ProtectedSystem, verdict);
        }
    }

    [Fact]
    public void Tier1_ElevatedHelperProcessStillProtectsMainKlyroAndItsWebView2Descendants()
    {
        var all = new List<InspectableProcessRecord>
        {
            MakeProc(KlyroSelfPid, "Klyro.App", 100, TestSessionId, @"C:\Klyro\Klyro.App.exe", hasWindow: true),
            MakeProc(5001, "msedgewebview2", KlyroSelfPid, TestSessionId, @"C:\Edge\msedgewebview2.exe", hasWindow: true),
            MakeProc(9999, "Klyro.App", KlyroSelfPid, TestSessionId, @"C:\Klyro\Klyro.App.exe")
        };

        // Elevated helper runs under PID 9999 — must still protect sibling main Klyro (5000) and its child WebView2 (5001)
        var tree = ProcessSafetyClassifier.ComputeProtectedSelfTree(9999, all);
        Assert.Contains(KlyroSelfPid, tree);
        Assert.Contains(5001, tree);
        Assert.Contains(9999, tree);
    }

    [Fact]
    public void Tier2_ProtectsCriticalProcessesAndAccessibilityTools()
    {
        var tree = new HashSet<int> { KlyroSelfPid };

        // Even an oddly named user-session process marked IsProcessCritical MUST NEVER be killed
        var critical = MakeProc(1500, "custom_critical_host", 100, TestSessionId, @"C:\Vendor\host.exe", hasWindow: true, isCritical: true);
        Assert.Equal(ProcessSafetyVerdict.ProtectedSystem, ProcessSafetyClassifier.Classify(critical, TestSessionId, tree));

        // Built-in & custom assistive tools are always protected
        foreach (var tool in new[] { "nvda", "jaws", "narrator", "magnify", "osk" })
        {
            var p = MakeProc(1600, tool, 100, TestSessionId, $@"C:\Apps\{tool}.exe", hasWindow: true);
            Assert.Equal(ProcessSafetyVerdict.ProtectedSystem, ProcessSafetyClassifier.Classify(p, TestSessionId, tree));
        }

        var customAssist = MakeProc(1650, "zoomtext", 100, TestSessionId, @"C:\Apps\zoomtext.exe", hasWindow: true);
        Assert.Equal(
            ProcessSafetyVerdict.ProtectedSystem,
            ProcessSafetyClassifier.Classify(customAssist, TestSessionId, tree, customAccessibilityWhitelist: new[] { "zoomtext" }));
    }

    [Fact]
    public void Tier4_ProtectsWindowsShellDriverStoreGpuAudioLaptopOemAndAntivirus()
    {
        var tree = new HashSet<int> { KlyroSelfPid };

        var mustProtect = new[]
        {
            MakeProc(2001, "explorer", 100, TestSessionId, @"C:\Windows\explorer.exe", hasWindow: true),
            MakeProc(2002, "dwm", 100, TestSessionId, @"C:\Windows\System32\dwm.exe"),
            MakeProc(2003, "sihost", 100, TestSessionId, @"C:\Windows\System32\sihost.exe"),
            MakeProc(2004, "ctfmon", 100, TestSessionId, @"C:\Windows\System32\ctfmon.exe"),
            MakeProc(2005, "StartMenuExperienceHost", 100, TestSessionId, @"C:\Windows\SystemApps\StartMenu\StartMenuExperienceHost.exe"),
            MakeProc(2006, "SearchHost", 100, TestSessionId, @"C:\Windows\SystemApps\Search\SearchHost.exe"),
            MakeProc(2007, "TextInputHost", 100, TestSessionId, @"C:\Windows\SystemApps\Input\TextInputHost.exe"),
            MakeProc(2008, "SecurityHealthSystray", 100, TestSessionId, @"C:\Windows\System32\SecurityHealthSystray.exe"),
            MakeProc(2009, "RtkAudUService64", 100, TestSessionId, @"C:\Windows\System32\DriverStore\FileRepository\realtek\RtkAudUService64.exe"),
            MakeProc(2010, "AsusOptimizationStartupTask", 100, TestSessionId, @"C:\Windows\System32\DriverStore\FileRepository\asus\AsusOptimizationStartupTask.exe"),
            MakeProc(2011, "AMDRSServ", 100, TestSessionId, @"C:\Windows\System32\DriverStore\FileRepository\amd\AMDRSServ.exe"),
            MakeProc(2012, "RadeonSoftware", 100, TestSessionId, @"C:\Program Files\AMD\CNext\RadeonSoftware.exe"),
            MakeProc(2013, "nvcontainer", 100, TestSessionId, @"C:\Program Files\NVIDIA Corporation\NvContainer\nvcontainer.exe"),
            MakeProc(2014, "igfxem", 100, TestSessionId, @"C:\Windows\System32\DriverStore\FileRepository\intel\igfxem.exe"),
            MakeProc(2015, "ArmouryCrate.UserSessionHelper", 100, TestSessionId, @"C:\Program Files\ASUS\ArmouryCrate.UserSessionHelper.exe"),
            MakeProc(2016, "MsMpEng", 100, TestSessionId, @"C:\ProgramData\Microsoft\Windows Defender\MsMpEng.exe"),
            MakeProc(2017, "unknown_oem_driver", 100, TestSessionId, @"C:\Windows\System32\DriverStore\FileRepository\oem\unknown_oem_driver.exe"),
            MakeProc(2018, "wslhost", 100, TestSessionId, @"C:\Program Files\WSL\wslhost.exe"),
            MakeProc(2019, "msrdc", 100, TestSessionId, @"C:\Program Files\WSL\msrdc.exe"),
            MakeProc(2020, "DAX3API", 100, TestSessionId, null, hasWindow: false),
            MakeProc(2021, "DefenderSessionHelper", 100, TestSessionId, @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\DefenderSessionHelper.exe"),
            MakeProc(2022, "MoNotificationUx", 100, TestSessionId, @"C:\Windows\UUS\amd64\MoNotificationUx.exe"),
            MakeProc(2023, "UnknownElevatedOemDaemon", 100, TestSessionId, null, hasWindow: false)
        };

        foreach (var proc in mustProtect)
        {
            Assert.Equal(ProcessSafetyVerdict.ProtectedSystem, ProcessSafetyClassifier.Classify(proc, TestSessionId, tree));
        }
    }

    [Fact]
    public void Tier3And5_TargetsProhibitedAppsAndUserAppsCorrectly()
    {
        var tree = new HashSet<int> { KlyroSelfPid };

        var prohibited = new[]
        {
            MakeProc(3001, "v_remote_service", 100, TestSessionId, @"C:\Program Files\vivo\v_remote_service.exe"),
            MakeProc(3002, "v_file_drag", 100, TestSessionId, @"C:\Program Files\vivo\v_file_drag.exe"),
            MakeProc(3003, "obs64", 100, TestSessionId, @"C:\Program Files\obs-studio\obs64.exe", hasWindow: true),
            MakeProc(3004, "SnippingTool", 100, TestSessionId, @"C:\Program Files\WindowsApps\SnippingTool.exe", hasWindow: true),
            MakeProc(3005, "NVIDIA Overlay", 100, TestSessionId, @"C:\Program Files\NVIDIA\NVIDIA Overlay.exe"),
            MakeProc(3006, "nvsphelper64", 100, TestSessionId, @"C:\Program Files\NVIDIA\ShadowPlay\nvsphelper64.exe"),
            MakeProc(3007, "copilotapp", 100, TestSessionId, @"C:\Program Files\WindowsApps\copilotapp.exe"),
            MakeProc(3008, "copilotapphost", 100, TestSessionId, @"C:\Program Files (x86)\Microsoft\Copilot\copilotapphost.exe"),
            MakeProc(3009, "ollama", 100, TestSessionId, @"C:\Users\u\AppData\Local\Programs\Ollama\ollama.exe"),
            MakeProc(3010, "Discord", 100, TestSessionId, @"C:\Users\u\AppData\Local\Discord\Discord.exe", hasWindow: true),
            MakeProc(3011, "AnyDesk", 100, TestSessionId, @"C:\Program Files\AnyDesk\AnyDesk.exe", hasWindow: true),
            MakeProc(3012, "PhoneExperienceHost", 100, TestSessionId, @"C:\Program Files\WindowsApps\PhoneExperienceHost.exe")
        };

        foreach (var proc in prohibited)
        {
            Assert.Equal(ProcessSafetyVerdict.TargetProhibitedApp, ProcessSafetyClassifier.Classify(proc, TestSessionId, tree));
        }

        var userApps = new[]
        {
            MakeProc(4001, "chrome", 100, TestSessionId, @"C:\Program Files\Google\Chrome\chrome.exe", hasWindow: true),
            MakeProc(4002, "Code", 100, TestSessionId, @"C:\Users\u\AppData\Local\Programs\Microsoft VS Code\Code.exe", hasWindow: true),
            MakeProc(4003, "notepad", 100, TestSessionId, @"C:\Windows\System32\notepad.exe", hasWindow: true),
            MakeProc(4004, "WindowsTerminal", 100, TestSessionId, @"C:\Program Files\WindowsApps\WindowsTerminal.exe", hasWindow: true),
            MakeProc(4005, "Spotify", 100, TestSessionId, @"C:\Users\u\AppData\Roaming\Spotify\Spotify.exe", hasWindow: false)
        };

        foreach (var proc in userApps)
        {
            Assert.Equal(ProcessSafetyVerdict.TargetUserApp, ProcessSafetyClassifier.Classify(proc, TestSessionId, tree));
        }
    }

    [Fact]
    public void ScanWorkspace_GroupsMultiProcessAppsAndSortsProhibitedFirst()
    {
        var inspector = new FakeProcessInspector
        {
            Processes = new List<InspectableProcessRecord>
            {
                MakeProc(4, "System", 0, 0),
                MakeProc(2001, "explorer", 100, TestSessionId, @"C:\Windows\explorer.exe", hasWindow: true),
                MakeProc(KlyroSelfPid, "Klyro.App", 2001, TestSessionId, @"C:\Klyro\Klyro.App.exe", hasWindow: true),
                MakeProc(5001, "msedgewebview2", KlyroSelfPid, TestSessionId, @"C:\Edge\msedgewebview2.exe"),
                // 4 Chrome processes -> 1 grouped tile
                MakeProc(6001, "chrome", 2001, TestSessionId, @"C:\Chrome\chrome.exe", hasWindow: true),
                MakeProc(6002, "chrome", 6001, TestSessionId, @"C:\Chrome\chrome.exe"),
                MakeProc(6003, "chrome", 6001, TestSessionId, @"C:\Chrome\chrome.exe"),
                MakeProc(6004, "chrome", 6001, TestSessionId, @"C:\Chrome\chrome.exe"),
                // Background Spotify -> BackgroundUserApp (sorted last)
                MakeProc(6100, "Spotify", 2001, TestSessionId, @"C:\Spotify\Spotify.exe", hasWindow: false),
                // Prohibited vivo Remote Service -> sorted FIRST
                MakeProc(6200, "v_remote_service", 100, TestSessionId, @"C:\vivo\v_remote_service.exe"),
                MakeProc(6201, "v_remote_service", 100, TestSessionId, @"C:\vivo\v_remote_service.exe")
            }
        };

        var svc = new WorkspaceCleanupService(null, inspector, new FakeProcessTerminator());
        var scan = svc.ScanWorkspace();

        Assert.False(scan.IsWorkspaceClean);
        Assert.Equal(4, scan.ProtectedSystemCount);
        Assert.Equal(3, scan.Groups.Count);
        Assert.Equal(1, scan.ProhibitedGroupCount);
        Assert.Equal(7, scan.TotalTargetProcessCount);

        // Order check: Prohibited first, OpenApplication second, BackgroundUserApp third
        Assert.Equal("vivo Remote Service", scan.Groups[0].DisplayName);
        Assert.True(scan.Groups[0].IsProhibited);
        Assert.Equal(2, scan.Groups[0].ProcessCount);

        Assert.Equal("Google Chrome", scan.Groups[1].DisplayName);
        Assert.Equal(4, scan.Groups[1].ProcessCount);
        Assert.Equal(CleanupTargetCategory.OpenApplication, scan.Groups[1].Category);

        Assert.Equal("Spotify", scan.Groups[2].DisplayName);
        Assert.Equal(CleanupTargetCategory.BackgroundUserApp, scan.Groups[2].Category);
    }

    [Fact]
    public async Task CloseAllTargetsAsync_UsesGracefulCloseFirstThenForceKillAndHandlesAccessDenied()
    {
        var inspector = new FakeProcessInspector
        {
            Processes = new List<InspectableProcessRecord>
            {
                MakeProc(KlyroSelfPid, "Klyro.App", 100, TestSessionId, @"C:\Klyro\Klyro.App.exe", hasWindow: true),
                MakeProc(2001, "explorer", 100, TestSessionId, @"C:\Windows\explorer.exe", hasWindow: true),
                MakeProc(7001, "notepad", 2001, TestSessionId, @"C:\Windows\System32\notepad.exe", hasWindow: true),
                MakeProc(7002, "Spotify", 2001, TestSessionId, @"C:\Spotify\Spotify.exe", hasWindow: false),
                MakeProc(7003, "v_remote_service", 100, TestSessionId, @"C:\vivo\v_remote_service.exe", hasWindow: false)
            }
        };

        var terminator = new FakeProcessTerminator();
        terminator.GracefulExitPids.Add(7001); // Notepad closes gracefully on WM_CLOSE
        terminator.AccessDeniedPids.Add(7003); // SYSTEM vivo service denies non-elevated kill

        var svc = new WorkspaceCleanupService(null, inspector, terminator, gracefulWaitBudget: TimeSpan.FromMilliseconds(50));
        var scan = svc.ScanWorkspace();

        var updates = new List<CleanupProgressUpdate>();
        var progress = new Progress<CleanupProgressUpdate>(u => updates.Add(u));

        var result = await svc.CloseAllTargetsAsync(scan.Groups, progress, CancellationToken.None);

        // Notepad closed gracefully -> never needed ForceKillProcessTree
        Assert.Contains(7001, terminator.GracefulRequestedPids);
        Assert.DoesNotContain(7001, terminator.ForceKilledPids);

        // Spotify had no window -> force-killed directly
        Assert.Contains(7002, terminator.ForceKilledPids);

        // vivo Remote Service hit AccessDenied -> surfaced in FailedElevationGroups
        Assert.False(result.AllClear);
        Assert.Equal(2, result.ClosedGroups.Count);
        Assert.Single(result.FailedElevationGroups);
        Assert.Equal("vivo Remote Service", result.FailedElevationGroups[0].DisplayName);
        Assert.True(result.FailedElevationGroups[0].RequiresElevation);

        // Protected explorer.exe was never touched
        Assert.DoesNotContain(2001, terminator.GracefulRequestedPids);
        Assert.DoesNotContain(2001, terminator.ForceKilledPids);
    }

    [Fact]
    public void RunElevatedCleanupByPids_RefusesProtectedSystemPidsAndStopsWatchdogBeforeKillingRemoteService()
    {
        var inspector = new FakeProcessInspector
        {
            CurrentProcessId = 9999, // Elevated helper child PID
            Processes = new List<InspectableProcessRecord>
            {
                MakeProc(4, "System", 0, 0),
                MakeProc(520, "lsass", 4, 0, @"C:\Windows\System32\lsass.exe", isCritical: true),
                MakeProc(2001, "explorer", 100, TestSessionId, @"C:\Windows\explorer.exe", hasWindow: true),
                MakeProc(KlyroSelfPid, "Klyro.App", 2001, TestSessionId, @"C:\Klyro\Klyro.App.exe", hasWindow: true),
                MakeProc(5001, "msedgewebview2", KlyroSelfPid, TestSessionId, @"C:\Edge\msedgewebview2.exe"),
                MakeProc(9999, "Klyro.App", KlyroSelfPid, TestSessionId, @"C:\Klyro\Klyro.App.exe"),
                MakeProc(8000, "v_remote_watch", 4, 0, @"C:\Program Files\vivo\v_remote_watch.exe"),
                MakeProc(8001, "v_remote_service", 8000, TestSessionId, @"C:\Program Files\vivo\v_remote_service.exe")
            }
        };

        var terminator = new FakeProcessTerminator();
        var svc = new WorkspaceCleanupService(null, inspector, terminator);

        // Caller tries to pass protected OS PIDs + Klyro WebView2 + prohibited v_remote_service
        bool ok = svc.RunElevatedCleanupByPids(new[] { 4, 520, 2001, KlyroSelfPid, 5001, 8001 });

        Assert.True(ok);
        // MUST NEVER kill System, lsass, explorer, Klyro.App, or Klyro's WebView2
        Assert.DoesNotContain(4, terminator.ForceKilledPids);
        Assert.DoesNotContain(520, terminator.ForceKilledPids);
        Assert.DoesNotContain(2001, terminator.ForceKilledPids);
        Assert.DoesNotContain(KlyroSelfPid, terminator.ForceKilledPids);
        Assert.DoesNotContain(5001, terminator.ForceKilledPids);

        // MUST stop v_remote_watch Session 0 watchdog service AND kill v_remote_watch + v_remote_service
        Assert.Contains("v_remote_watch", terminator.StoppedServices);
        Assert.Contains(8000, terminator.ForceKilledPids);
        Assert.Contains(8001, terminator.ForceKilledPids);
    }
}
