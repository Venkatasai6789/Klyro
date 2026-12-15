using System;
using System.Collections.Generic;
using System.Linq;
using Klyro.Core.Configuration;

namespace Klyro.Core.Security.RemoteAccess;

public enum PolicyEnforcementAction
{
    Permit,
    BlockEntry,
    RestrictActiveExam,
    RequireAdminReview,
    Recheck
}

public interface ISecurityPolicyEvaluator
{
    RemoteAccessDetectionResult EvaluateCompliance();
    PolicyEnforcementAction DetermineAction(RemoteAccessDetectionResult result, bool isExamActive);
}

/// <summary>
/// Authoritative evaluator for environment security policy.
/// Synthesizes Windows remote session signals, remote-control processes, and accessibility exemptions.
/// </summary>
public sealed class SecurityPolicyEvaluator : ISecurityPolicyEvaluator, IDisposable
{
    private readonly RemoteSessionDetector _sessionDetector;
    private readonly RemoteControlProcessDetector _processDetector;
    private readonly WindowBannerDetector _bannerDetector;
    private readonly VirtualMachineDetector? _vmDetector;
    private readonly DisplayMonitorDetector? _displayDetector;
    private readonly VirtualDisplayDetector? _virtualDisplayDetector;
    private readonly StealthOverlayDetector? _overlayDetector;
    private readonly HeuristicRemoteProcessDetector? _heuristicNetworkDetector;
    private readonly GpuVideoEncodeDetector? _gpuEncodeDetector;
    private readonly bool _strictDaemonBlocking;

    public SecurityPolicyEvaluator(
        RemoteSessionDetector? sessionDetector = null,
        RemoteControlProcessDetector? processDetector = null,
        WindowBannerDetector? bannerDetector = null,
        bool strictDaemonBlocking = false,
        VirtualMachineDetector? vmDetector = null,
        DisplayMonitorDetector? displayDetector = null,
        StealthOverlayDetector? overlayDetector = null,
        VirtualDisplayDetector? virtualDisplayDetector = null,
        HeuristicRemoteProcessDetector? heuristicNetworkDetector = null,
        GpuVideoEncodeDetector? gpuEncodeDetector = null)
    {
        _sessionDetector = sessionDetector ?? new RemoteSessionDetector();
        _processDetector = processDetector ?? new RemoteControlProcessDetector();
        _bannerDetector = bannerDetector ?? new WindowBannerDetector();
        _strictDaemonBlocking = strictDaemonBlocking;
        _vmDetector = vmDetector;
        _displayDetector = displayDetector;
        _virtualDisplayDetector = virtualDisplayDetector;
        _overlayDetector = overlayDetector;
        _heuristicNetworkDetector = heuristicNetworkDetector;
        _gpuEncodeDetector = gpuEncodeDetector;
    }

    /// <summary>
    /// Creates the full production runtime evaluator with all hardware, OS, display, overlay,
    /// zero-day network remote-process heuristic, virtual display, and optional GPU video-encoder layers enabled.
    /// </summary>
    public static SecurityPolicyEvaluator CreateForRuntime(
        SecurityOptions? securityOptions = null,
        bool strictDaemonBlocking = false,
        bool enableGpuEncodeMonitor = false)
    {
        return new SecurityPolicyEvaluator(
            sessionDetector: new RemoteSessionDetector(allowDisconnectedSessions: securityOptions?.AllowDisconnectedSessions ?? false),
            processDetector: new RemoteControlProcessDetector(
                additionalBlocked: securityOptions?.BlockedProcesses,
                accessibilityWhitelist: securityOptions?.PermittedAccessibilityApps),
            bannerDetector: new WindowBannerDetector(),
            strictDaemonBlocking: strictDaemonBlocking,
            vmDetector: new VirtualMachineDetector(),
            displayDetector: new DisplayMonitorDetector(),
            overlayDetector: new StealthOverlayDetector(),
            virtualDisplayDetector: new VirtualDisplayDetector(),
            heuristicNetworkDetector: new HeuristicRemoteProcessDetector(),
            gpuEncodeDetector: enableGpuEncodeMonitor ? new GpuVideoEncodeDetector() : null);
    }

    public RemoteAccessDetectionResult EvaluateCompliance()
    {
        // 0. Layer 0: Virtual Machine / Hypervisor Guest Detection (VirtualBox, VMware, QEMU, Parallels)
        if (_vmDetector != null)
        {
            var vmResult = _vmDetector.Evaluate();
            if (vmResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
            {
                return vmResult;
            }
        }

        // 1. Layer A: Windows Remote Sessions (RDP / Terminal Services)
        var sessionResult = _sessionDetector.Evaluate();
        if (sessionResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
        {
            return sessionResult;
        }

        // 2. Layer B: Prohibited Remote Control, OEM Phone-PC Suites, Screen Sharing & Screen Recording Applications
        bool hasSessionMetric = sessionResult.Category == DetectionCategory.WindowsRemoteDesktop;
        var processResult = _processDetector.Evaluate(hasActiveRemoteSessionMetric: hasSessionMetric);
        if (processResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
        {
            return processResult;
        }

        // 3. Layer C: Active Window Banners & Screen Sharing Indicators
        var bannerResult = _bannerDetector.Evaluate();
        if (bannerResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
        {
            return bannerResult;
        }

        // 4. Layer D: Multiple / Extended Displays (Dual Screen) & Software Virtual/Indirect Displays (IDD)
        if (_displayDetector != null)
        {
            var displayResult = _displayDetector.Evaluate();
            if (displayResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
            {
                return displayResult;
            }
        }

        if (_virtualDisplayDetector != null)
        {
            var virtualDisplayResult = _virtualDisplayDetector.Evaluate();
            if (virtualDisplayResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
            {
                return virtualDisplayResult;
            }
        }

        // 5. Layer E: Capture-Exempt Stealth Overlays (WDA_EXCLUDEFROMCAPTURE / WDA_MONITOR)
        if (_overlayDetector != null)
        {
            var overlayResult = _overlayDetector.Evaluate();
            if (overlayResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
            {
                return overlayResult;
            }
        }

        // 6. Layer F: Zero-Day Active-Socket Heuristic for Unknown Remote-Control / Screen-Mirroring Agents
        if (_heuristicNetworkDetector != null)
        {
            var heuristicResult = _heuristicNetworkDetector.Evaluate();
            if (heuristicResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
            {
                return heuristicResult;
            }
        }

        // 7. Layer G: Universal GPU Hardware Video-Encoder Monitor (sustained encoding across 2 ticks)
        if (_gpuEncodeDetector != null)
        {
            var gpuResult = _gpuEncodeDetector.Evaluate();
            if (gpuResult.Decision == SecurityPolicyDecision.ConfirmedViolation)
            {
                return gpuResult;
            }
        }

        // 8. Monitor availability check
        if (sessionResult.Decision == SecurityPolicyDecision.MonitorUnavailable)
        {
            return sessionResult;
        }

        if (processResult.Decision == SecurityPolicyDecision.MonitorUnavailable)
        {
            return processResult;
        }

        if (bannerResult.Decision == SecurityPolicyDecision.MonitorUnavailable)
        {
            return bannerResult;
        }

        // 5. Background service or ambiguous signals
        if (processResult.Decision == SecurityPolicyDecision.ReviewRequired ||
            sessionResult.Decision == SecurityPolicyDecision.ReviewRequired)
        {
            if (_strictDaemonBlocking)
            {
                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.RemoteControlSoftware,
                    Classification = EvidenceClassification.BackgroundService,
                    Details = processResult.Details,
                    DetectedProcesses = processResult.DetectedProcesses,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            return processResult.Decision == SecurityPolicyDecision.ReviewRequired ? processResult : sessionResult;
        }

        return RemoteAccessDetectionResult.ClearResult();
    }

    public PolicyEnforcementAction DetermineAction(RemoteAccessDetectionResult result, bool isExamActive)
    {
        switch (result.Decision)
        {
            case SecurityPolicyDecision.ConfirmedViolation:
                return isExamActive ? PolicyEnforcementAction.RestrictActiveExam : PolicyEnforcementAction.BlockEntry;

            case SecurityPolicyDecision.MonitorUnavailable:
                return isExamActive ? PolicyEnforcementAction.RestrictActiveExam : PolicyEnforcementAction.BlockEntry;

            case SecurityPolicyDecision.ReviewRequired:
            case SecurityPolicyDecision.Suspicious:
                return PolicyEnforcementAction.RequireAdminReview;

            case SecurityPolicyDecision.Clear:
            default:
                return PolicyEnforcementAction.Permit;
        }
    }

    public void Dispose()
    {
        _gpuEncodeDetector?.Dispose();
    }
}
