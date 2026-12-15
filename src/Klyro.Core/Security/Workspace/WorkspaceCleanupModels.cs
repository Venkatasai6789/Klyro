using System;
using System.Collections.Generic;

namespace Klyro.Core.Security.Workspace;

public enum CleanupTargetCategory
{
    ProhibitedSecurityRisk = 0,
    OpenApplication = 1,
    BackgroundUserApp = 2
}

public enum ProcessSafetyVerdict
{
    ProtectedSystem = 0,
    TargetProhibitedApp = 1,
    TargetUserApp = 2
}

public enum CleanupItemStage
{
    Pending,
    Closing,
    Closed,
    RequiresElevation,
    Failed
}

/// <summary>
/// Snapshot of a single Windows process collected for 5-tier safety classification.
/// </summary>
public sealed record InspectableProcessRecord(
    int Pid,
    int ParentPid,
    string ProcessName,
    int SessionId,
    string? ExecutablePath,
    string? FileDescription,
    bool HasVisibleWindow,
    bool IsCriticalProcess);

/// <summary>
/// Grouped application entry presented as a single aligned tile in Klyro's 2-column cleanup grid
/// (e.g., 12 chrome.exe processes collapse into one "Google Chrome · 12 processes" tile).
/// </summary>
public sealed class CleanupAppGroup
{
    public string AppKey { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public CleanupTargetCategory Category { get; init; } = CleanupTargetCategory.OpenApplication;
    public string? PrimaryExecutablePath { get; init; }
    public IReadOnlyList<int> ProcessIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> ProcessNames { get; init; } = Array.Empty<string>();
    public bool HasVisibleWindow { get; init; }
    public bool RequiresElevation { get; set; }
    public string Reason { get; init; } = string.Empty;
    public string CategoryLabel { get; init; } = "Desktop app";

    public int ProcessCount => ProcessIds.Count;
    public bool IsProhibited => Category == CleanupTargetCategory.ProhibitedSecurityRisk;
}

public sealed class WorkspaceScanResult
{
    public IReadOnlyList<CleanupAppGroup> Groups { get; init; } = Array.Empty<CleanupAppGroup>();
    public int ProtectedSystemCount { get; init; }
    public int TotalTargetProcessCount { get; init; }
    public int ProhibitedGroupCount { get; init; }
    public bool IsWorkspaceClean => Groups.Count == 0;
}

public sealed class CleanupProgressUpdate
{
    public string AppKey { get; init; } = string.Empty;
    public CleanupItemStage Stage { get; init; }
    public int CompletedCount { get; init; }
    public int TotalCount { get; init; }
    public string? Message { get; init; }
}

public sealed class CleanupExecutionResult
{
    public IReadOnlyList<CleanupAppGroup> ClosedGroups { get; init; } = Array.Empty<CleanupAppGroup>();
    public IReadOnlyList<CleanupAppGroup> FailedElevationGroups { get; init; } = Array.Empty<CleanupAppGroup>();
    public IReadOnlyList<CleanupAppGroup> RemainingGroups { get; init; } = Array.Empty<CleanupAppGroup>();
    public int TotalProcessesTerminated { get; init; }
    public bool AllClear => FailedElevationGroups.Count == 0 && RemainingGroups.Count == 0;
}
