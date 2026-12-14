using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Klyro.Core.Security.RemoteAccess;

public record RunningProcessInfo(
    int Id,
    string ProcessName,
    string? MainWindowTitle,
    int SessionId = 1,
    bool HasVisibleWindow = true);

public interface IProcessProvider
{
    int CurrentSessionId { get; }
    IReadOnlyList<RunningProcessInfo> GetRunningProcesses();
}

public sealed class SystemProcessProvider : IProcessProvider
{
    private const int DWMWA_CLOAKED = 14;
    private const int MinVisibleWindowDimensionPx = 20;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    private readonly int _currentSessionId;

    public int CurrentSessionId => _currentSessionId;

    public SystemProcessProvider()
    {
        try
        {
            _currentSessionId = Process.GetCurrentProcess().SessionId;
        }
        catch
        {
            _currentSessionId = 1;
        }
    }

    public IReadOnlyList<RunningProcessInfo> GetRunningProcesses()
    {
        var list = new List<RunningProcessInfo>();
        try
        {
            var visibleWindowPids = OperatingSystem.IsWindows()
                ? CollectVisibleWindowProcessIds()
                : new HashSet<int>();

            var processes = Process.GetProcesses();
            foreach (var proc in processes)
            {
                try
                {
                    string name = proc.ProcessName;
                    string? title = null;
                    int sessionId = 0;
                    try { title = proc.MainWindowTitle; } catch { }
                    try { sessionId = proc.SessionId; } catch { }
                    bool hasVisibleWindow = visibleWindowPids.Contains(proc.Id) || !string.IsNullOrWhiteSpace(title);
                    list.Add(new RunningProcessInfo(proc.Id, name, title, sessionId, hasVisibleWindow));
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch { }
        return list;
    }

    /// <summary>
    /// Collects all PIDs owning at least one visible, uncloaked, non-trivial (&gt;= 20x20px) desktop window,
    /// including hosted UWP CoreWindow children inside visible ApplicationFrameWindow hosts.
    /// Prevents Windows 11's idle suspended/preloaded 1x1 XAML background processes (e.g. SnippingTool.exe)
    /// from causing false-positive preflight blocks while still instantly detecting active UI or recording bars.
    /// </summary>
    private static HashSet<int> CollectVisibleWindowProcessIds()
    {
        var visiblePids = new HashSet<int>();
        try
        {
            var classBuf = new StringBuilder(128);
            EnumWindows((hWnd, _) =>
            {
                try
                {
                    if (!IsWindowVisible(hWnd)) return true;

                    // Ignore DWM-cloaked UWP suspended/background windows (DWMWA_CLOAKED != 0)
                    if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    {
                        return true;
                    }

                    // Ignore 0x0 or 1x1 hidden message/XAML island host windows
                    if (!GetWindowRect(hWnd, out RECT rect)) return true;
                    int width = rect.Right - rect.Left;
                    int height = rect.Bottom - rect.Top;
                    if (width < MinVisibleWindowDimensionPx || height < MinVisibleWindowDimensionPx)
                    {
                        return true;
                    }

                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid > 0)
                    {
                        visiblePids.Add((int)pid);
                    }

                    // Legacy UWP apps hosted inside ApplicationFrameHost own a child CoreWindow under their own PID
                    classBuf.Clear();
                    if (GetClassNameW(hWnd, classBuf, classBuf.Capacity) > 0 &&
                        classBuf.ToString().Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
                    {
                        EnumChildWindows(hWnd, (childHwnd, _) =>
                        {
                            try
                            {
                                GetWindowThreadProcessId(childHwnd, out uint childPid);
                                if (childPid > 0 && childPid != pid)
                                {
                                    visiblePids.Add((int)childPid);
                                }
                            }
                            catch { }
                            return true;
                        }, IntPtr.Zero);
                    }
                }
                catch { }
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        return visiblePids;
    }
}
