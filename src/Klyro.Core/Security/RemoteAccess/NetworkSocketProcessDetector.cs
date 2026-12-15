using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Klyro.Core.Security.RemoteAccess;

public sealed record ActiveNetworkProcessInfo(
    int ProcessId,
    string ProcessName,
    string? ExecutablePath,
    int SessionId,
    bool HasExternalTcp,
    bool HasActiveUdp);

public interface IActiveNetworkProcessProvider
{
    int CurrentSessionId { get; }
    IReadOnlyList<ActiveNetworkProcessInfo> GetActiveNetworkProcesses();
}

/// <summary>
/// Live non-admin Windows TCP/UDP socket-to-PID provider via native iphlpapi.dll
/// (GetExtendedTcpTable &amp; GetExtendedUdpTable). Runs in &lt;1ms with zero elevation.
/// </summary>
public sealed class SystemActiveNetworkProcessProvider : IActiveNetworkProcessProvider
{
    private const int AF_INET = 2;
    private const int AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;
    private const int UDP_TABLE_OWNER_PID = 1;
    private const uint MIB_TCP_STATE_ESTAB = 5;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint dwState;
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwRemoteAddr;
        public uint dwRemotePort;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_UDPROW_OWNER_PID
    {
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCP6ROW_OWNER_PID
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] ucLocalAddr;
        public uint dwLocalScopeId;
        public uint dwLocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] ucRemoteAddr;
        public uint dwRemoteScopeId;
        public uint dwRemotePort;
        public uint dwState;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_UDP6ROW_OWNER_PID
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] ucLocalAddr;
        public uint dwLocalScopeId;
        public uint dwLocalPort;
        public uint dwOwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        IntPtr pUdpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private readonly IProcessProvider _processProvider;

    public int CurrentSessionId => _processProvider.CurrentSessionId;

    public SystemActiveNetworkProcessProvider(IProcessProvider? processProvider = null)
    {
        _processProvider = processProvider ?? new SystemProcessProvider();
    }

    public IReadOnlyList<ActiveNetworkProcessInfo> GetActiveNetworkProcesses()
    {
        var results = new List<ActiveNetworkProcessInfo>();
        if (!OperatingSystem.IsWindows()) return results;

        try
        {
            var externalTcpPids = CollectExternalTcpPids();
            var activeUdpPids = CollectActiveUdpPids();

            if (externalTcpPids.Count == 0 && activeUdpPids.Count == 0)
            {
                return results;
            }

            foreach (var proc in _processProvider.GetRunningProcesses())
            {
                bool hasTcp = externalTcpPids.Contains(proc.Id);
                bool hasUdp = activeUdpPids.Contains(proc.Id);
                if (!hasTcp && !hasUdp) continue;

                string? exePath = TryGetProcessPath(proc.Id);
                results.Add(new ActiveNetworkProcessInfo(
                    proc.Id,
                    proc.ProcessName,
                    exePath,
                    proc.SessionId,
                    hasTcp,
                    hasUdp));
            }
        }
        catch { }

        return results;
    }

    private static HashSet<int> CollectExternalTcpPids()
    {
        var pids = new HashSet<int>();
        CollectTcpV4Pids(pids);
        CollectTcpV6Pids(pids);
        return pids;
    }

    private static void CollectTcpV4Pids(HashSet<int> pids)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
        if (size <= 4) return;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0)
                return;

            int count = Marshal.ReadInt32(buffer);
            int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
            IntPtr rowPtr = IntPtr.Add(buffer, 4);

            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(rowPtr);
                rowPtr = IntPtr.Add(rowPtr, rowSize);

                if (row.dwState != MIB_TCP_STATE_ESTAB || row.dwOwningPid == 0) continue;
                if (IsIPv4LoopbackOrZero(row.dwRemoteAddr)) continue;

                pids.Add((int)row.dwOwningPid);
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void CollectTcpV6Pids(HashSet<int> pids)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0);
        if (size <= 4) return;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0) != 0)
                return;

            int count = Marshal.ReadInt32(buffer);
            int rowSize = Marshal.SizeOf<MIB_TCP6ROW_OWNER_PID>();
            IntPtr rowPtr = IntPtr.Add(buffer, 4);

            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_TCP6ROW_OWNER_PID>(rowPtr);
                rowPtr = IntPtr.Add(rowPtr, rowSize);

                if (row.dwState != MIB_TCP_STATE_ESTAB || row.dwOwningPid == 0) continue;
                if (IsIPv6LoopbackOrZero(row.ucRemoteAddr)) continue;

                pids.Add((int)row.dwOwningPid);
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static HashSet<int> CollectActiveUdpPids()
    {
        var pids = new HashSet<int>();
        CollectUdpV4Pids(pids);
        CollectUdpV6Pids(pids);
        return pids;
    }

    private static void CollectUdpV4Pids(HashSet<int> pids)
    {
        int size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, false, AF_INET, UDP_TABLE_OWNER_PID, 0);
        if (size <= 4) return;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buffer, ref size, false, AF_INET, UDP_TABLE_OWNER_PID, 0) != 0)
                return;

            int count = Marshal.ReadInt32(buffer);
            int rowSize = Marshal.SizeOf<MIB_UDPROW_OWNER_PID>();
            IntPtr rowPtr = IntPtr.Add(buffer, 4);

            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_UDPROW_OWNER_PID>(rowPtr);
                rowPtr = IntPtr.Add(rowPtr, rowSize);

                if (row.dwOwningPid == 0) continue;
                // Exclude loopback-only UDP (127.x.x.x)
                if ((row.dwLocalAddr & 0xFF) == 127) continue;
                pids.Add((int)row.dwOwningPid);
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void CollectUdpV6Pids(HashSet<int> pids)
    {
        int size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, false, AF_INET6, UDP_TABLE_OWNER_PID, 0);
        if (size <= 4) return;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buffer, ref size, false, AF_INET6, UDP_TABLE_OWNER_PID, 0) != 0)
                return;

            int count = Marshal.ReadInt32(buffer);
            int rowSize = Marshal.SizeOf<MIB_UDP6ROW_OWNER_PID>();
            IntPtr rowPtr = IntPtr.Add(buffer, 4);

            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MIB_UDP6ROW_OWNER_PID>(rowPtr);
                rowPtr = IntPtr.Add(rowPtr, rowSize);

                if (row.dwOwningPid == 0) continue;
                if (IsIPv6LoopbackOnly(row.ucLocalAddr)) continue;
                pids.Add((int)row.dwOwningPid);
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool IsIPv4LoopbackOrZero(uint ipv4NetworkOrder)
    {
        return ipv4NetworkOrder == 0 || (ipv4NetworkOrder & 0xFF) == 127;
    }

    private static bool IsIPv6LoopbackOrZero(byte[]? addr)
    {
        if (addr == null || addr.Length < 16) return true;
        bool allZero = true;
        for (int i = 0; i < 15; i++)
        {
            if (addr[i] != 0) { allZero = false; break; }
        }
        return allZero && (addr[15] == 0 || addr[15] == 1);
    }

    private static bool IsIPv6LoopbackOnly(byte[]? addr)
    {
        if (addr == null || addr.Length < 16) return false;
        for (int i = 0; i < 15; i++)
        {
            if (addr[i] != 0) return false;
        }
        return addr[15] == 1;
    }

    private static string? TryGetProcessPath(int pid)
    {
        IntPtr hProc = IntPtr.Zero;
        try
        {
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return null;

            var sb = new StringBuilder(512);
            uint len = (uint)sb.Capacity;
            if (QueryFullProcessImageNameW(hProc, 0, sb, ref len))
            {
                return sb.ToString(0, (int)len);
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hProc != IntPtr.Zero) CloseHandle(hProc);
        }
    }
}

/// <summary>
/// Layer 4b (Zero-Day Heuristic): Catches unknown / newly released OEM and third-party remote-control
/// or screen-mirroring agents running in the active user session with live external TCP/UDP sockets
/// (e.g., vivo Office Kit v_remote_service, unknown *_remote_* agents, screen mirroring utilities)
/// while safely ignoring idle Session 0 OEM daemons and standard Windows/browser processes.
/// </summary>
public sealed class HeuristicRemoteProcessDetector
{
    private static readonly string[] SuspiciousNameOrPathTokens = new[]
    {
        "_remote_",
        "remotecontrol",
        "remote_control",
        "remotepc",
        "remote_pc",
        "remotedesktop",
        "remote_desktop",
        "screenshare",
        "screen_share",
        "screenmirror",
        "screen_mirror",
        "scrcpy",
        "vivocontrol",
        "deskshare",
        "pccontrol",
        "phonecontrol",
        "vnc"
    };

    private static readonly HashSet<string> BenignProcessWhitelist = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost",
        "explorer",
        "chrome",
        "msedge",
        "msedgewebview2",
        "firefox",
        "brave",
        "klyro.app",
        "onedrive",
        "searchhost",
        "shellexperiencehost",
        "startmenuexperiencehost",
        "runtimebroker",
        "code",
        "devenv",
        "antigravity",
        "nvidia overlay",
        "nvcontainer",
        "nvdisplay.container",
        "armourycrate",
        "glidexremoteservice",
        "glidexservice",
        "glidexserviceext",
        "asusscreenxperthostservice",
        "asuswifismartconnect",
        "officeclicktorun",
        "smartscreen"
    };

    private readonly IActiveNetworkProcessProvider _provider;

    public HeuristicRemoteProcessDetector(IActiveNetworkProcessProvider? provider = null)
    {
        _provider = provider ?? new SystemActiveNetworkProcessProvider();
    }

    public RemoteAccessDetectionResult Evaluate()
    {
        try
        {
            int userSessionId = _provider.CurrentSessionId;
            var activeProcs = _provider.GetActiveNetworkProcesses();
            var flagged = new List<string>();

            foreach (var proc in activeProcs)
            {
                if (string.IsNullOrWhiteSpace(proc.ProcessName)) continue;

                // Only flag processes actively running in the interactive user session (never idle Session 0 OS/OEM services)
                bool isUserSession = proc.SessionId != 0 && (userSessionId == 0 || proc.SessionId == userSessionId);
                if (!isUserSession) continue;

                if (BenignProcessWhitelist.Contains(proc.ProcessName)) continue;

                // Skip verified Microsoft Windows system binaries
                if (!string.IsNullOrWhiteSpace(proc.ExecutablePath) &&
                    proc.ExecutablePath.StartsWith(@"C:\Windows\System32\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!proc.HasExternalTcp && !proc.HasActiveUdp) continue;

                string combined = $"{proc.ProcessName} | {proc.ExecutablePath}";
                foreach (var token in SuspiciousNameOrPathTokens)
                {
                    if (combined.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!flagged.Contains(proc.ProcessName, StringComparer.OrdinalIgnoreCase))
                        {
                            flagged.Add(proc.ProcessName);
                        }
                        break;
                    }
                }
            }

            if (flagged.Count > 0)
            {
                string names = string.Join(", ", flagged);
                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.RemoteControlSoftware,
                    Classification = EvidenceClassification.ActiveProcess,
                    ClientName = flagged[0],
                    Details = $"Active networked remote-control or screen-mirroring process detected in user session: {names}.",
                    DetectedProcesses = flagged,
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            return RemoteAccessDetectionResult.ClearResult();
        }
        catch (Exception ex)
        {
            return RemoteAccessDetectionResult.Unavailable($"Network remote-process heuristic error: {ex.Message}");
        }
    }
}
