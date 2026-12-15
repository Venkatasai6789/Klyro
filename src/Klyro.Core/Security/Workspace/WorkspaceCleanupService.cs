using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Configuration;
using Klyro.Core.Security.RemoteAccess;

namespace Klyro.Core.Security.Workspace;

public enum SingleProcessTerminationOutcome
{
    Exited,
    AlreadyExited,
    AccessDenied,
    Failed
}

public interface ISystemProcessInspector
{
    int CurrentProcessId { get; }
    int CurrentSessionId { get; }
    IReadOnlyList<InspectableProcessRecord> SnapshotProcesses();
}

public interface IProcessTerminator
{
    bool TryRequestGracefulClose(int pid);
    bool HasProcessExited(int pid);
    SingleProcessTerminationOutcome ForceKillProcessTree(int pid);
    bool TryStopProhibitedRemoteService(string serviceName);
}

/// <summary>
/// Live Win32 process inspector combining CreateToolhelp32Snapshot (ParentPid),
/// QueryFullProcessImageNameW (ExecutablePath), IsProcessCritical (anti-BSOD shield),
/// FileVersionInfo (friendly app names), and uncloaked visible-window detection.
/// </summary>
public sealed class Win32SystemProcessInspector : ISystemProcessInspector
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(IntPtr hProcess, [MarshalAs(UnmanagedType.Bool)] out bool critical);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private readonly SystemProcessProvider _processProvider = new();

    public int CurrentProcessId => Environment.ProcessId;
    public int CurrentSessionId => _processProvider.CurrentSessionId;

    public IReadOnlyList<InspectableProcessRecord> SnapshotProcesses()
    {
        var results = new List<InspectableProcessRecord>();
        if (!OperatingSystem.IsWindows()) return results;

        var parentPidMap = ReadParentPidMap();
        var running = _processProvider.GetRunningProcesses();
        var fileDescCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var proc in running)
        {
            parentPidMap.TryGetValue(proc.Id, out int parentPid);
            QueryPathAndCriticalFlag(proc.Id, out string? exePath, out bool isCritical);

            string? fileDesc = null;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                if (!fileDescCache.TryGetValue(exePath, out fileDesc))
                {
                    try
                    {
                        var vi = FileVersionInfo.GetVersionInfo(exePath);
                        fileDesc = string.IsNullOrWhiteSpace(vi.FileDescription)
                            ? vi.ProductName
                            : vi.FileDescription;
                    }
                    catch
                    {
                        fileDesc = null;
                    }
                    fileDescCache[exePath] = fileDesc;
                }
            }

            results.Add(new InspectableProcessRecord(
                Pid: proc.Id,
                ParentPid: parentPid,
                ProcessName: proc.ProcessName,
                SessionId: proc.SessionId,
                ExecutablePath: exePath,
                FileDescription: fileDesc,
                HasVisibleWindow: proc.HasVisibleWindow,
                IsCriticalProcess: isCritical));
        }

        return results;
    }

    private static Dictionary<int, int> ReadParentPidMap()
    {
        var map = new Dictionary<int, int>();
        IntPtr snap = IntPtr.Zero;
        try
        {
            snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;

            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref entry))
            {
                do
                {
                    map[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
                }
                while (Process32NextW(snap, ref entry));
            }
        }
        catch { }
        finally
        {
            if (snap != IntPtr.Zero && snap != new IntPtr(-1))
            {
                CloseHandle(snap);
            }
        }
        return map;
    }

    private static void QueryPathAndCriticalFlag(int pid, out string? exePath, out bool isCritical)
    {
        exePath = null;
        isCritical = false;
        if (pid <= 4) return;

        IntPtr hProc = IntPtr.Zero;
        try
        {
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return;

            var sb = new StringBuilder(512);
            uint len = (uint)sb.Capacity;
            if (QueryFullProcessImageNameW(hProc, 0, sb, ref len))
            {
                exePath = sb.ToString(0, (int)len);
            }

            if (IsProcessCritical(hProc, out bool crit))
            {
                isCritical = crit;
            }
        }
        catch { }
        finally
        {
            if (hProc != IntPtr.Zero) CloseHandle(hProc);
        }
    }
}

/// <summary>
/// Live Win32 two-phase process terminator with native SCM service-stop support (zero external NuGet deps)
/// for stopping matched elevated prohibited remote-control watchdogs (e.g., v_remote_watch, TeamViewer).
/// </summary>
public sealed class Win32ProcessTerminator : IProcessTerminator
{
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const int ERROR_ACCESS_DENIED = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    public bool TryRequestGracefulClose(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited) return true;
            if (proc.MainWindowHandle == IntPtr.Zero) return false;
            return proc.CloseMainWindow();
        }
        catch
        {
            return false;
        }
    }

    public bool HasProcessExited(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    public SingleProcessTerminationOutcome ForceKillProcessTree(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited) return SingleProcessTerminationOutcome.AlreadyExited;

            try
            {
                proc.Kill(entireProcessTree: true);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_ACCESS_DENIED)
            {
                return SingleProcessTerminationOutcome.AccessDenied;
            }
            catch (UnauthorizedAccessException)
            {
                return SingleProcessTerminationOutcome.AccessDenied;
            }
            catch
            {
                // Fallback to direct kill if tree walk hits a child access error
                try
                {
                    proc.Kill(entireProcessTree: false);
                }
                catch (Win32Exception ex2) when (ex2.NativeErrorCode == ERROR_ACCESS_DENIED)
                {
                    return SingleProcessTerminationOutcome.AccessDenied;
                }
                catch (UnauthorizedAccessException)
                {
                    return SingleProcessTerminationOutcome.AccessDenied;
                }
            }

            try { proc.WaitForExit(1000); } catch { }
            return proc.HasExited ? SingleProcessTerminationOutcome.Exited : SingleProcessTerminationOutcome.Failed;
        }
        catch (ArgumentException)
        {
            return SingleProcessTerminationOutcome.AlreadyExited;
        }
        catch (InvalidOperationException)
        {
            return SingleProcessTerminationOutcome.AlreadyExited;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_ACCESS_DENIED)
        {
            return SingleProcessTerminationOutcome.AccessDenied;
        }
        catch (UnauthorizedAccessException)
        {
            return SingleProcessTerminationOutcome.AccessDenied;
        }
        catch
        {
            return SingleProcessTerminationOutcome.Failed;
        }
    }

    public bool TryStopProhibitedRemoteService(string serviceName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(serviceName)) return false;

        IntPtr scm = IntPtr.Zero;
        IntPtr svc = IntPtr.Zero;
        try
        {
            scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return false;

            svc = OpenServiceW(scm, serviceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return false;

            return ControlService(svc, SERVICE_CONTROL_STOP, out _);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (svc != IntPtr.Zero) CloseServiceHandle(svc);
            if (scm != IntPtr.Zero) CloseServiceHandle(scm);
        }
    }
}

/// <summary>
/// Orchestrates pre-exam workspace scanning, grouping, two-phase graceful-to-force termination,
/// and safety-armored elevated cleanup for SYSTEM-owned prohibited remote services (e.g., vivo Office Kit).
/// </summary>
public sealed class WorkspaceCleanupService
{
    /// <summary>
    /// Known Session 0 watchdog services that respawn prohibited remote-control workers if killed alone.
    /// ONLY stopped inside elevated cleanup when their corresponding prohibited worker process is targeted.
    /// </summary>
    private static readonly Dictionary<string, string[]> ProhibitedRemoteWatchdogServices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["v_remote_service"] = new[] { "v_remote_watch", "vivoRemoteWatch", "v_remote_service" },
        ["teamviewer"] = new[] { "TeamViewer" },
        ["anydesk"] = new[] { "AnyDesk" },
        ["todesk"] = new[] { "ToDesk_Service" },
        ["todeskd"] = new[] { "ToDesk_Service" },
        ["ultraviewer"] = new[] { "UltraViewerService" },
        ["sunloginclient"] = new[] { "SunloginService" },
        ["remoting_desktop"] = new[] { "chromoting" },
        ["spacedesk"] = new[] { "spacedeskService" },
        ["rustdesk"] = new[] { "RustDesk" }
    };

    private readonly ISystemProcessInspector _inspector;
    private readonly IProcessTerminator _terminator;
    private readonly SecurityOptions? _securityOptions;
    private readonly TimeSpan _gracefulWaitBudget;

    public WorkspaceCleanupService(
        SecurityOptions? securityOptions = null,
        ISystemProcessInspector? inspector = null,
        IProcessTerminator? terminator = null,
        TimeSpan? gracefulWaitBudget = null)
    {
        _securityOptions = securityOptions;
        _inspector = inspector ?? new Win32SystemProcessInspector();
        _terminator = terminator ?? new Win32ProcessTerminator();
        _gracefulWaitBudget = gracefulWaitBudget ?? TimeSpan.FromMilliseconds(2200);
    }

    public WorkspaceScanResult ScanWorkspace()
    {
        var allProcesses = _inspector.SnapshotProcesses();
        int selfPid = _inspector.CurrentProcessId;
        int currentSessionId = _inspector.CurrentSessionId;
        var protectedTree = ProcessSafetyClassifier.ComputeProtectedSelfTree(selfPid, allProcesses);

        var groupedBuilder = new Dictionary<string, GroupAccumulator>(StringComparer.OrdinalIgnoreCase);
        int protectedCount = 0;
        int totalTargets = 0;

        foreach (var proc in allProcesses)
        {
            var verdict = ProcessSafetyClassifier.Classify(
                proc,
                currentSessionId,
                protectedTree,
                _securityOptions?.PermittedAccessibilityApps,
                _securityOptions?.BlockedProcesses);

            if (verdict == ProcessSafetyVerdict.ProtectedSystem)
            {
                protectedCount++;
                continue;
            }

            totalTargets++;
            string friendly = ProcessSafetyClassifier.ResolveFriendlyName(proc.ProcessName, proc.FileDescription);
            string groupKey = ProcessSafetyClassifier.ResolveGroupKey(proc.ProcessName, friendly);

            var category = verdict == ProcessSafetyVerdict.TargetProhibitedApp
                ? CleanupTargetCategory.ProhibitedSecurityRisk
                : (proc.HasVisibleWindow ? CleanupTargetCategory.OpenApplication : CleanupTargetCategory.BackgroundUserApp);

            if (!groupedBuilder.TryGetValue(groupKey, out var acc))
            {
                acc = new GroupAccumulator
                {
                    AppKey = groupKey,
                    DisplayName = friendly,
                    Category = category,
                    PrimaryExecutablePath = proc.ExecutablePath,
                    HasVisibleWindow = proc.HasVisibleWindow
                };
                groupedBuilder[groupKey] = acc;
            }
            else
            {
                // Promote category if any process in the group is prohibited or has a visible window
                if (category < acc.Category)
                {
                    acc.Category = category;
                }
                if (proc.HasVisibleWindow)
                {
                    acc.HasVisibleWindow = true;
                    if (!string.IsNullOrWhiteSpace(proc.ExecutablePath))
                    {
                        acc.PrimaryExecutablePath = proc.ExecutablePath;
                    }
                }
                else if (string.IsNullOrWhiteSpace(acc.PrimaryExecutablePath) && !string.IsNullOrWhiteSpace(proc.ExecutablePath))
                {
                    acc.PrimaryExecutablePath = proc.ExecutablePath;
                }
            }

            acc.ProcessIds.Add(proc.Pid);
            acc.ProcessNames.Add(proc.ProcessName);
        }

        // Sort strictly: Prohibited & High-Risk FIRST, then Open Applications, then Background User Apps (A-Z within each)
        var groups = groupedBuilder.Values
            .OrderBy(g => (int)g.Category)
            .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CleanupAppGroup
            {
                AppKey = g.AppKey,
                DisplayName = g.DisplayName,
                Category = g.Category,
                PrimaryExecutablePath = g.PrimaryExecutablePath,
                ProcessIds = g.ProcessIds.Distinct().ToList(),
                ProcessNames = g.ProcessNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                HasVisibleWindow = g.HasVisibleWindow,
                Reason = g.Category switch
                {
                    CleanupTargetCategory.ProhibitedSecurityRisk => "Prohibited during assessment",
                    CleanupTargetCategory.OpenApplication => "Open application",
                    _ => "Background user app"
                },
                CategoryLabel = ProcessSafetyClassifier.ResolveCategoryLabel(
                    g.ProcessNames.FirstOrDefault() ?? g.AppKey,
                    g.Category)
            })
            .ToList();

        return new WorkspaceScanResult
        {
            Groups = groups,
            ProtectedSystemCount = protectedCount,
            TotalTargetProcessCount = totalTargets,
            ProhibitedGroupCount = groups.Count(g => g.IsProhibited)
        };
    }

    public async Task<CleanupExecutionResult> CloseAllTargetsAsync(
        IReadOnlyList<CleanupAppGroup> targets,
        IProgress<CleanupProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (targets == null || targets.Count == 0)
        {
            return new CleanupExecutionResult();
        }

        // Re-verify protected self tree right before closing anything
        var liveSnapshot = _inspector.SnapshotProcesses();
        var protectedTree = ProcessSafetyClassifier.ComputeProtectedSelfTree(_inspector.CurrentProcessId, liveSnapshot);
        var liveByPid = liveSnapshot.ToDictionary(p => p.Pid);

        int totalGroups = targets.Count;
        int completedGroups = 0;
        int totalTerminated = 0;
        var closedGroups = new List<CleanupAppGroup>();
        var elevationGroups = new List<CleanupAppGroup>();
        var remainingGroups = new List<CleanupAppGroup>();

        // ── PHASE 1: Concurrent Graceful Close (WM_CLOSE) for windowed apps ──
        var windowedPids = new List<int>();
        foreach (var group in targets)
        {
            progress?.Report(new CleanupProgressUpdate
            {
                AppKey = group.AppKey,
                Stage = CleanupItemStage.Closing,
                CompletedCount = completedGroups,
                TotalCount = totalGroups
            });

            foreach (int pid in group.ProcessIds)
            {
                if (protectedTree.Contains(pid)) continue;
                if (liveByPid.TryGetValue(pid, out var rec) && rec.HasVisibleWindow)
                {
                    if (_terminator.TryRequestGracefulClose(pid))
                    {
                        windowedPids.Add(pid);
                    }
                }
            }
        }

        // Wait up to gracefulWaitBudget (exiting early as soon as all windowed apps exit cleanly)
        if (windowedPids.Count > 0 && _gracefulWaitBudget > TimeSpan.Zero)
        {
            var deadline = DateTimeOffset.UtcNow + _gracefulWaitBudget;
            while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
            {
                if (windowedPids.All(pid => _terminator.HasProcessExited(pid)))
                {
                    break;
                }
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
            }
        }

        // ── PHASE 2: Force Process-Tree Termination for any surviving target PIDs ──
        foreach (var group in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool hitAccessDenied = false;
            bool anyStillRunning = false;

            foreach (int pid in group.ProcessIds)
            {
                if (protectedTree.Contains(pid)) continue;

                // Re-check live verdict before force kill (guards against PID reuse!)
                if (liveByPid.TryGetValue(pid, out var rec))
                {
                    var verdict = ProcessSafetyClassifier.Classify(
                        rec,
                        _inspector.CurrentSessionId,
                        protectedTree,
                        _securityOptions?.PermittedAccessibilityApps,
                        _securityOptions?.BlockedProcesses);
                    if (verdict == ProcessSafetyVerdict.ProtectedSystem)
                    {
                        continue;
                    }
                }

                if (_terminator.HasProcessExited(pid))
                {
                    totalTerminated++;
                    continue;
                }

                var outcome = _terminator.ForceKillProcessTree(pid);
                if (outcome == SingleProcessTerminationOutcome.Exited || outcome == SingleProcessTerminationOutcome.AlreadyExited)
                {
                    totalTerminated++;
                }
                else if (outcome == SingleProcessTerminationOutcome.AccessDenied)
                {
                    hitAccessDenied = true;
                    anyStillRunning = true;
                }
                else if (!_terminator.HasProcessExited(pid))
                {
                    anyStillRunning = true;
                }
            }

            completedGroups++;

            if (hitAccessDenied)
            {
                group.RequiresElevation = true;
                elevationGroups.Add(group);
                progress?.Report(new CleanupProgressUpdate
                {
                    AppKey = group.AppKey,
                    Stage = CleanupItemStage.RequiresElevation,
                    CompletedCount = completedGroups,
                    TotalCount = totalGroups,
                    Message = $"{group.DisplayName} requires administrator permission to close."
                });
            }
            else if (anyStillRunning)
            {
                remainingGroups.Add(group);
                progress?.Report(new CleanupProgressUpdate
                {
                    AppKey = group.AppKey,
                    Stage = CleanupItemStage.Failed,
                    CompletedCount = completedGroups,
                    TotalCount = totalGroups,
                    Message = $"{group.DisplayName} is still running."
                });
            }
            else
            {
                closedGroups.Add(group);
                progress?.Report(new CleanupProgressUpdate
                {
                    AppKey = group.AppKey,
                    Stage = CleanupItemStage.Closed,
                    CompletedCount = completedGroups,
                    TotalCount = totalGroups
                });
            }
        }

        return new CleanupExecutionResult
        {
            ClosedGroups = closedGroups,
            FailedElevationGroups = elevationGroups,
            RemainingGroups = remainingGroups,
            TotalProcessesTerminated = totalTerminated
        };
    }

    /// <summary>
    /// Safety-armored elevated cleanup handler invoked via "Klyro.App.exe --elevated-cleanup --pids ...".
    /// Independently re-runs the 5-Tier Safety Armor on every requested PID so arbitrary OS PIDs
    /// can NEVER be killed even if called directly from an elevated command line.
    /// Stops matched Session 0 prohibited remote watchdog services first to prevent auto-respawn.
    /// </summary>
    public bool RunElevatedCleanupByPids(IEnumerable<int> requestedPids)
    {
        var pidSet = new HashSet<int>(requestedPids.Where(p => p > 4));
        if (pidSet.Count == 0) return true;

        var allProcesses = _inspector.SnapshotProcesses();
        var protectedTree = ProcessSafetyClassifier.ComputeProtectedSelfTree(_inspector.CurrentProcessId, allProcesses);

        // Identify verified killable targets (checking across user sessions > 0 because elevated runas may run in the same session)
        var verifiedTargets = new List<InspectableProcessRecord>();
        foreach (var proc in allProcesses)
        {
            if (!pidSet.Contains(proc.Pid)) continue;

            var verdict = ProcessSafetyClassifier.Classify(
                proc,
                currentSessionId: proc.SessionId,
                protectedTree,
                _securityOptions?.PermittedAccessibilityApps,
                _securityOptions?.BlockedProcesses);

            if (verdict == ProcessSafetyVerdict.ProtectedSystem)
            {
                continue;
            }

            verifiedTargets.Add(proc);
        }

        if (verifiedTargets.Count == 0)
        {
            // All requested PIDs either already exited or were strictly protected OS processes
            return pidSet.All(pid => _terminator.HasProcessExited(pid));
        }

        // 1. Stop any matched prohibited Session 0 watchdog services FIRST (prevents instant respawn like v_remote_watch -> v_remote_service!)
        var stoppedServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in verifiedTargets)
        {
            if (ProhibitedRemoteWatchdogServices.TryGetValue(target.ProcessName, out var svcNames))
            {
                foreach (var svc in svcNames)
                {
                    if (stoppedServices.Add(svc))
                    {
                        _terminator.TryStopProhibitedRemoteService(svc);
                    }
                }
            }

            // Also stop any Session 0 watchdog process whose name is literally v_remote_watch when killing v_remote_service
            if (target.ProcessName.Equals("v_remote_service", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var watch in allProcesses.Where(p => p.ProcessName.Equals("v_remote_watch", StringComparison.OrdinalIgnoreCase)))
                {
                    _terminator.ForceKillProcessTree(watch.Pid);
                }
            }
        }

        // 2. Kill every verified non-protected target process tree
        bool allKilled = true;
        foreach (var target in verifiedTargets)
        {
            var outcome = _terminator.ForceKillProcessTree(target.Pid);
            if (outcome != SingleProcessTerminationOutcome.Exited &&
                outcome != SingleProcessTerminationOutcome.AlreadyExited &&
                !_terminator.HasProcessExited(target.Pid))
            {
                allKilled = false;
            }
        }

        return allKilled;
    }

    private sealed class GroupAccumulator
    {
        public string AppKey { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public CleanupTargetCategory Category { get; set; }
        public string? PrimaryExecutablePath { get; set; }
        public bool HasVisibleWindow { get; set; }
        public List<int> ProcessIds { get; } = new();
        public List<string> ProcessNames { get; } = new();
    }
}
