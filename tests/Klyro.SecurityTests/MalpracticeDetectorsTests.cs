using System;
using System.Collections.Generic;
using Klyro.Core.Security.RemoteAccess;
using Xunit;

namespace Klyro.SecurityTests;

public sealed class MalpracticeDetectorsTests
{
    private sealed class MockVmProbeProvider : IVirtualMachineProbeProvider
    {
        public VirtualMachineProbeSnapshot Snapshot { get; set; } = new(
            "American Megatrends Inc.",
            "LENOVO",
            "ThinkPad X1 Carbon",
            "20XW003GUS",
            Array.Empty<string>(),
            new[] { "explorer", "wslhost", "docker" });

        public VirtualMachineProbeSnapshot Collect() => Snapshot;
    }

    private sealed class MockDisplayMonitorProvider : IDisplayMonitorProvider
    {
        public List<DisplayMonitorDescriptor> Monitors { get; set; } = new();
        public IReadOnlyList<DisplayMonitorDescriptor> GetActiveMonitors() => Monitors;
    }

    private sealed class MockOverlayWindowProvider : IOverlayWindowProvider
    {
        public List<TopmostOverlayWindowInfo> Windows { get; set; } = new();
        public IReadOnlyList<TopmostOverlayWindowInfo> GetSuspiciousTopmostWindows() => Windows;
    }

    private sealed class MockProcessProvider : IProcessProvider
    {
        public int CurrentSessionId { get; set; } = 1;
        public List<RunningProcessInfo> Processes { get; set; } = new();
        public IReadOnlyList<RunningProcessInfo> GetRunningProcesses() => Processes;
    }

    private sealed class MockSessionQueryProvider : ISessionQueryProvider
    {
        public bool IsRemoteSessionMetricSet() => false;
        public bool IsRemoteControlMetricSet() => false;
        public WtsSessionInfo GetCurrentWtsSessionInfo() => new() { QuerySucceeded = true, WinStationName = "Console" };
    }

    private sealed class MockWindowQueryProvider : IWindowQueryProvider
    {
        public IReadOnlyList<WindowInfo> GetTopLevelWindows() => Array.Empty<WindowInfo>();
    }

    [Fact]
    public void VirtualMachineDetector_PhysicalLaptopWithWslAndDocker_ReturnsClear()
    {
        var provider = new MockVmProbeProvider();
        var detector = new VirtualMachineDetector(provider);

        var result = detector.Evaluate();

        Assert.Equal(SecurityPolicyDecision.Clear, result.Decision);
        Assert.False(result.IsViolation);
    }

    [Fact]
    public void VirtualMachineDetector_VirtualBoxBiosWithoutGuestAdditions_ReturnsConfirmedViolation()
    {
        var provider = new MockVmProbeProvider
        {
            Snapshot = new VirtualMachineProbeSnapshot(
                BiosVendor: "innotek GmbH",
                SystemManufacturer: "innotek GmbH",
                SystemProductName: "VirtualBox",
                BaseBoardProduct: "VirtualBox",
                DetectedDriverFiles: Array.Empty<string>(),
                RunningProcessNames: new[] { "explorer", "svchost" })
        };
        var detector = new VirtualMachineDetector(provider);

        var result = detector.Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.VirtualMachine, result.Category);
        Assert.True(result.IsViolation);
        Assert.Contains("VirtualBox", result.Details, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VirtualMachineDetector_VirtualBoxGuestDriver_ReturnsConfirmedViolation()
    {
        var provider = new MockVmProbeProvider
        {
            Snapshot = new VirtualMachineProbeSnapshot(
                BiosVendor: "Generic",
                SystemManufacturer: "Generic",
                SystemProductName: "PC",
                BaseBoardProduct: "Board",
                DetectedDriverFiles: new[] { "VBoxGuest.sys", "VBoxMouse.sys" },
                RunningProcessNames: Array.Empty<string>())
        };
        var detector = new VirtualMachineDetector(provider);

        var result = detector.Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.VirtualMachine, result.Category);
        Assert.Contains("VBoxGuest.sys", result.Details, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VirtualMachineDetector_VmGuestProcesses_ReturnsConfirmedViolation()
    {
        var provider = new MockVmProbeProvider
        {
            Snapshot = new VirtualMachineProbeSnapshot(
                BiosVendor: "Generic",
                SystemManufacturer: "Generic",
                SystemProductName: "PC",
                BaseBoardProduct: "Board",
                DetectedDriverFiles: Array.Empty<string>(),
                RunningProcessNames: new[] { "explorer", "VBoxService", "VBoxTray" })
        };
        var detector = new VirtualMachineDetector(provider);

        var result = detector.Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.VirtualMachine, result.Category);
        Assert.Contains("VBoxService", result.DetectedProcesses);
    }

    [Fact]
    public void VirtualMachineDetector_VMwareAndQemuBios_ReturnsConfirmedViolation()
    {
        var vmware = new VirtualMachineDetector(new MockVmProbeProvider
        {
            Snapshot = new("Phoenix Technologies", "VMware, Inc.", "VMware Virtual Platform", "440BX", Array.Empty<string>(), Array.Empty<string>())
        }).Evaluate();

        var qemu = new VirtualMachineDetector(new MockVmProbeProvider
        {
            Snapshot = new("SeaBIOS", "QEMU", "Standard PC (Q35)", "QEMU", Array.Empty<string>(), Array.Empty<string>())
        }).Evaluate();

        Assert.Equal(DetectionCategory.VirtualMachine, vmware.Category);
        Assert.Equal(DetectionCategory.VirtualMachine, qemu.Category);
    }

    [Fact]
    public void DisplayMonitorDetector_SingleDisplay_ReturnsClear()
    {
        var provider = new MockDisplayMonitorProvider
        {
            Monitors =
            {
                new DisplayMonitorDescriptor(1, @"\\.\DISPLAY1", 0, 0, 1920, 1080, IsPrimary: true)
            }
        };

        var result = new DisplayMonitorDetector(provider).Evaluate();

        Assert.Equal(SecurityPolicyDecision.Clear, result.Decision);
        Assert.False(result.IsViolation);
    }

    [Fact]
    public void DisplayMonitorDetector_DualDisplay_ReturnsConfirmedViolation()
    {
        var provider = new MockDisplayMonitorProvider
        {
            Monitors =
            {
                new DisplayMonitorDescriptor(1, @"\\.\DISPLAY1", 0, 0, 1920, 1080, IsPrimary: true),
                new DisplayMonitorDescriptor(2, @"\\.\DISPLAY2", 1920, 0, 1920, 1080, IsPrimary: false)
            }
        };

        var result = new DisplayMonitorDetector(provider).Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.DualScreen, result.Category);
        Assert.Contains("2 screens", result.Details);
        Assert.Equal(2, result.DetectedProcesses.Count);
    }

    [Fact]
    public void StealthOverlayDetector_WhenClean_ReturnsClear()
    {
        var detector = new StealthOverlayDetector(new MockOverlayWindowProvider());

        var result = detector.Evaluate();

        Assert.Equal(SecurityPolicyDecision.Clear, result.Decision);
        Assert.False(result.IsViolation);
    }

    [Fact]
    public void StealthOverlayDetector_WhenExcludeFromCaptureWindowFound_ReturnsConfirmedViolation()
    {
        var provider = new MockOverlayWindowProvider
        {
            Windows =
            {
                new TopmostOverlayWindowInfo(new IntPtr(12345), 9999, "stealth_ai_hud", "AI Helper", 0x11, IsTopmost: true, IsLayered: true)
            }
        };

        var result = new StealthOverlayDetector(provider).Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.StealthOverlay, result.Category);
        Assert.Contains("stealth_ai_hud", result.Details);
        Assert.Contains("WDA_EXCLUDEFROMCAPTURE", result.Details);
    }

    [Theory]
    [InlineData("bdcam")]
    [InlineData("sharex")]
    [InlineData("loom")]
    [InlineData("camtasia")]
    [InlineData("snippingtool")]
    [InlineData("gamebar")]
    public void RemoteControlProcessDetector_ScreenRecordingTools_ReturnScreenRecordingViolation(string processName)
    {
        var procMock = new MockProcessProvider
        {
            Processes = { new RunningProcessInfo(4242, processName, null, 1, HasVisibleWindow: true) }
        };

        var result = new RemoteControlProcessDetector(procMock).Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.ScreenRecording, result.Category);
        Assert.Contains(processName, result.DetectedProcesses);
    }

    [Theory]
    [InlineData("SnippingTool")]
    [InlineData("ScreenClippingHost")]
    [InlineData("GameBar")]
    [InlineData("XboxGamingOverlay")]
    public void RemoteControlProcessDetector_IdleHeadlessWindowsResidentCaptureApp_ReturnsClear(string processName)
    {
        // Regression test: Windows 11 keeps SnippingTool.exe resident in background with a hidden 1x1 XAML window
        // even after the user closes it. Must NOT falsely block preflight when HasVisibleWindow == false.
        var procMock = new MockProcessProvider
        {
            Processes = { new RunningProcessInfo(31908, processName, "", 6, HasVisibleWindow: false) }
        };

        var result = new RemoteControlProcessDetector(procMock).Evaluate();

        Assert.Equal(SecurityPolicyDecision.Clear, result.Decision);
        Assert.False(result.IsViolation);
    }

    [Theory]
    [InlineData("bdcam")]
    [InlineData("sharex")]
    [InlineData("loom")]
    [InlineData("camtasia")]
    [InlineData("screenrec")]
    public void RemoteControlProcessDetector_ThirdPartyRecorderEvenWhenMinimizedToTray_StillReturnsViolation(string processName)
    {
        // Third-party recorders can record headlessly from the system tray — MUST ALWAYS trigger even with HasVisibleWindow == false.
        var procMock = new MockProcessProvider
        {
            Processes = { new RunningProcessInfo(7777, processName, "", 1, HasVisibleWindow: false) }
        };

        var result = new RemoteControlProcessDetector(procMock).Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.ScreenRecording, result.Category);
        Assert.Contains(processName, result.DetectedProcesses);
    }

    [Fact]
    public void RemoteControlProcessDetector_ObsMinimizedToTray_StillReturnsViolation()
    {
        var procMock = new MockProcessProvider
        {
            Processes = { new RunningProcessInfo(8888, "obs64", "", 1, HasVisibleWindow: false) }
        };

        var result = new RemoteControlProcessDetector(procMock).Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.ScreenSharing, result.Category);
    }

    [Theory]
    [InlineData("meet.google.com is sharing your screen.")]
    [InlineData("meet.google.com is sharing a tab.")]
    [InlineData("Zoom - You are screen sharing")]
    [InlineData("Microsoft Teams - Sharing control bar")]
    public void WindowBannerDetector_BrowserAndMeetingScreenShareBanners_ReturnScreenSharingViolation(string bannerTitle)
    {
        var winMock = new MockWindowQueryProviderWithList
        {
            Windows = { new WindowInfo(new IntPtr(100), 5555, "chrome", bannerTitle, "Chrome_WidgetWin_1") }
        };

        var result = new WindowBannerDetector(winMock).Evaluate();

        Assert.Equal(SecurityPolicyDecision.ConfirmedViolation, result.Decision);
        Assert.Equal(DetectionCategory.ScreenSharing, result.Category);
    }

    private sealed class MockWindowQueryProviderWithList : IWindowQueryProvider
    {
        public List<WindowInfo> Windows { get; } = new();
        public IReadOnlyList<WindowInfo> GetTopLevelWindows() => Windows;
    }

    [Fact]
    public void SecurityPolicyEvaluator_WithVmAndDualScreenEnabled_BlocksPreflightAndRestrictsExam()
    {
        var vmMock = new MockVmProbeProvider
        {
            Snapshot = new("innotek GmbH", "innotek GmbH", "VirtualBox", "VirtualBox", Array.Empty<string>(), Array.Empty<string>())
        };
        var evaluator = new SecurityPolicyEvaluator(
            sessionDetector: new RemoteSessionDetector(new MockSessionQueryProvider()),
            processDetector: new RemoteControlProcessDetector(new MockProcessProvider()),
            bannerDetector: new WindowBannerDetector(new MockWindowQueryProvider()),
            strictDaemonBlocking: false,
            vmDetector: new VirtualMachineDetector(vmMock),
            displayDetector: new DisplayMonitorDetector(new MockDisplayMonitorProvider()),
            overlayDetector: new StealthOverlayDetector(new MockOverlayWindowProvider()));

        var compliance = evaluator.EvaluateCompliance();

        Assert.Equal(DetectionCategory.VirtualMachine, compliance.Category);
        Assert.Equal(PolicyEnforcementAction.BlockEntry, evaluator.DetermineAction(compliance, isExamActive: false));
        Assert.Equal(PolicyEnforcementAction.RestrictActiveExam, evaluator.DetermineAction(compliance, isExamActive: true));
    }
}
