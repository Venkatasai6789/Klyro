using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Klyro.Core.Security.RemoteAccess;

public sealed record VirtualMachineProbeSnapshot(
    string BiosVendor,
    string SystemManufacturer,
    string SystemProductName,
    string BaseBoardProduct,
    IReadOnlyList<string> DetectedDriverFiles,
    IReadOnlyList<string> RunningProcessNames);

public interface IVirtualMachineProbeProvider
{
    VirtualMachineProbeSnapshot Collect();
}

/// <summary>
/// Live Windows hardware/registry/driver/process VM detector.
/// Carefully avoids false positives on physical Windows laptops with WSL2 or Docker Desktop enabled.
/// </summary>
public sealed class SystemVirtualMachineProbeProvider : IVirtualMachineProbeProvider
{
    private static readonly string[] GuestDriverFileNames = new[]
    {
        "VBoxGuest.sys",
        "VBoxMouse.sys",
        "VBoxSF.sys",
        "VBoxVideo.sys",
        "vmmouse.sys",
        "vmhgfs.sys",
        "vm3dmp.sys",
        "prl_boot.sys",
        "prl_fs.sys"
    };

    private readonly IProcessProvider _processProvider;

    public SystemVirtualMachineProbeProvider(IProcessProvider? processProvider = null)
    {
        _processProvider = processProvider ?? new SystemProcessProvider();
    }

    public VirtualMachineProbeSnapshot Collect()
    {
        string biosVendor = string.Empty;
        string sysMfg = string.Empty;
        string sysProduct = string.Empty;
        string boardProduct = string.Empty;

        if (OperatingSystem.IsWindows())
        {
            ReadBiosRegistry(out biosVendor, out sysMfg, out sysProduct, out boardProduct);
        }

        var foundDrivers = new List<string>();
        try
        {
            string driversDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers");
            if (Directory.Exists(driversDir))
            {
                foreach (var drv in GuestDriverFileNames)
                {
                    if (File.Exists(Path.Combine(driversDir, drv)))
                    {
                        foundDrivers.Add(drv);
                    }
                }
            }
        }
        catch { }

        var procNames = new List<string>();
        try
        {
            foreach (var p in _processProvider.GetRunningProcesses())
            {
                if (!string.IsNullOrWhiteSpace(p.ProcessName))
                {
                    procNames.Add(p.ProcessName);
                }
            }
        }
        catch { }

        return new VirtualMachineProbeSnapshot(
            biosVendor,
            sysMfg,
            sysProduct,
            boardProduct,
            foundDrivers,
            procNames);
    }

    [SupportedOSPlatform("windows")]
    private static void ReadBiosRegistry(
        out string biosVendor,
        out string sysMfg,
        out string sysProduct,
        out string boardProduct)
    {
        biosVendor = string.Empty;
        sysMfg = string.Empty;
        sysProduct = string.Empty;
        boardProduct = string.Empty;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS", writable: false);
            if (key == null) return;
            biosVendor = Convert.ToString(key.GetValue("BIOSVendor"))?.Trim() ?? string.Empty;
            sysMfg = Convert.ToString(key.GetValue("SystemManufacturer"))?.Trim() ?? string.Empty;
            sysProduct = Convert.ToString(key.GetValue("SystemProductName"))?.Trim() ?? string.Empty;
            boardProduct = Convert.ToString(key.GetValue("BaseBoardProduct"))?.Trim() ?? string.Empty;
        }
        catch { }
    }
}

/// <summary>
/// Detects VirtualBox, VMware, QEMU/KVM, Bochs, Parallels, and Xen guest environments
/// right at preflight startup and during live examinations with zero WSL2/Hyper-V host false positives.
/// </summary>
public sealed class VirtualMachineDetector
{
    private static readonly (string Keyword, string Label)[] HardwareMarkers = new[]
    {
        ("virtualbox", "Oracle VirtualBox"),
        ("innotek", "Oracle VirtualBox"),
        ("vbox", "Oracle VirtualBox"),
        ("vmware", "VMware Virtual Machine"),
        ("qemu", "QEMU / KVM Virtual Machine"),
        ("bochs", "Bochs / QEMU Virtual Machine"),
        ("parallels", "Parallels Virtual Machine"),
        ("xen", "Xen Virtual Machine")
    };

    private static readonly HashSet<string> VmGuestProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "vboxservice",
        "vboxtray",
        "vboxcontrol",
        "vmtoolsd",
        "vmwaretray",
        "vmwareuser",
        "vmacthlp",
        "qemu-ga",
        "prl_tools",
        "prl_cc"
    };

    private readonly IVirtualMachineProbeProvider _probeProvider;

    public VirtualMachineDetector(IVirtualMachineProbeProvider? probeProvider = null)
    {
        _probeProvider = probeProvider ?? new SystemVirtualMachineProbeProvider();
    }

    public RemoteAccessDetectionResult Evaluate()
    {
        try
        {
            var snap = _probeProvider.Collect();
            string combinedHardware = $"{snap.BiosVendor} | {snap.SystemManufacturer} | {snap.SystemProductName} | {snap.BaseBoardProduct}";

            // 1. Check definitive SMBIOS / BIOS hardware strings (VirtualBox, VMware, QEMU, Parallels)
            foreach (var (keyword, label) in HardwareMarkers)
            {
                if (combinedHardware.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    return new RemoteAccessDetectionResult
                    {
                        Decision = SecurityPolicyDecision.ConfirmedViolation,
                        Category = DetectionCategory.VirtualMachine,
                        Classification = EvidenceClassification.ActiveProcess,
                        Details = $"Virtual machine environment detected ({label}). Examinations cannot run inside a virtual machine; please launch Klyro directly on the physical host system.",
                        DetectedProcesses = snap.RunningProcessNames
                            .Where(p => VmGuestProcesses.Contains(p))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList(),
                        Timestamp = DateTimeOffset.UtcNow
                    };
                }
            }

            // 2. Check VirtualBox / VMware Guest Additions kernel drivers
            if (snap.DetectedDriverFiles.Count > 0)
            {
                string driverList = string.Join(", ", snap.DetectedDriverFiles.Take(3));
                string vmName = snap.DetectedDriverFiles.Any(d => d.StartsWith("VBox", StringComparison.OrdinalIgnoreCase))
                    ? "Oracle VirtualBox"
                    : snap.DetectedDriverFiles.Any(d => d.StartsWith("vm", StringComparison.OrdinalIgnoreCase))
                        ? "VMware"
                        : "Virtual Machine";

                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.VirtualMachine,
                    Classification = EvidenceClassification.ActiveProcess,
                    Details = $"Virtual machine guest drivers detected ({vmName}: {driverList}). Please run Klyro directly on a physical Windows device.",
                    DetectedProcesses = snap.DetectedDriverFiles,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            // 3. Check active VM guest agent processes (VBoxService / VBoxTray / vmtoolsd)
            var foundProcs = snap.RunningProcessNames
                .Where(p => VmGuestProcesses.Contains(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (foundProcs.Count > 0)
            {
                string vmName = foundProcs.Any(p => p.StartsWith("vbox", StringComparison.OrdinalIgnoreCase))
                    ? "Oracle VirtualBox"
                    : "Virtual Machine";

                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.VirtualMachine,
                    Classification = EvidenceClassification.ActiveProcess,
                    Details = $"Virtual machine guest tools running ({vmName}: {string.Join(", ", foundProcs)}). Please launch Klyro directly on the physical host system.",
                    DetectedProcesses = foundProcs,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            return RemoteAccessDetectionResult.ClearResult();
        }
        catch (Exception ex)
        {
            return RemoteAccessDetectionResult.Unavailable($"Virtual machine detection error: {ex.Message}");
        }
    }
}
