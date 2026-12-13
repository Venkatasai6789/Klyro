using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Klyro.Core.Security;

namespace Klyro_App;

/// <summary>
/// Intercepts and neutralizes Windows Precision Touchpad multi-finger gestures
/// (3-finger swipe up/down/left/right, 4-finger gestures, edge swipes, multi-finger taps,
/// and browser AppCommands) via Win32 SetGestureConfig across main + WebView2 child HWNDs,
/// RegisterTouchpadCapableWindow, RegisterTouchWindow, Window Subclassing, and transactional
/// Registry + Windows 11 IImmersiveSettingsCache flush/restoration via <see cref="WindowsSystemStateGuard"/>.
/// </summary>
public sealed class TouchpadGestureGuard : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterTouchpadCapableWindow(IntPtr hWnd, bool fEnable);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterTouchpadCapableThread(bool fEnable);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterTouchWindow(IntPtr hWnd, uint ulFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterTouchWindow(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct GESTURECONFIG
    {
        public uint dwID;
        public uint dwWant;
        public uint dwBlock;
    }

    private const uint GC_ALLGESTURES = 0x00000001;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetGestureConfig(
        IntPtr hWnd,
        uint dwReserved,
        uint cIDs,
        [In] GESTURECONFIG[] pGestureConfig,
        uint cbSize);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    // Window Subclassing for WM_GESTURE, WM_GESTURENOTIFY, WM_APPCOMMAND, and WM_SYSCOMMAND suppression
    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    private const uint WM_GESTURE = 0x0119;
    private const uint WM_GESTURENOTIFY = 0x011A;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const uint WM_APPCOMMAND = 0x0319;
    private const int SC_MINIMIZE = 0xF020;
    private const int SC_KEYMENU = 0xF100;
    private const int SC_TASKLIST = 0xF130;
    private const int SC_SCREENSAVE = 0xF140;

    private static readonly UIntPtr SubclassId = new(9876);
    private readonly SubclassProc _subclassProc;
    private IntPtr _hookedHwnd;
    private bool _isSubclassed;
    private bool _isEnabled;
    private bool _isDisposed;

    public bool IsActive => _isSubclassed;

    public TouchpadGestureGuard()
    {
        _subclassProc = WndProcSubclass;
    }

    public void Enable(IntPtr hWnd = default)
    {
        try
        {
            _isDisposed = false;
            _isEnabled = true;

            ApplyWindowLevelSuppression(hWnd);

            // Transactionally capture original settings (if not already captured), apply Registry lockdown,
            // and immediately flush Windows 11 twinui.dll cache via IImmersiveSettingsCache.
            WindowsSystemStateGuard.Default.ApplyTouchpadRestrictions(refreshShell: true);
            Log("TouchpadGestureGuard successfully enabled: 3-finger & 4-finger gestures disabled across Win32, Registry, and Windows 11 Immersive Settings Cache.");
        }
        catch (Exception ex)
        {
            Log($"Failed to fully enable TouchpadGestureGuard: {ex.Message}");
        }
    }

    /// <summary>
    /// Re-verifies and re-applies Win32 gesture suppression (including newly spawned WebView2 child HWNDs)
    /// and flushes Windows 11 twinui.dll's Precision Touchpad cache without overwriting the original backup snapshot.
    /// </summary>
    public void EnsureEnforced(IntPtr hWnd = default)
    {
        try
        {
            _isDisposed = false;
            _isEnabled = true;

            IntPtr targetHwnd = hWnd != IntPtr.Zero ? hWnd : _hookedHwnd;
            ApplyWindowLevelSuppression(targetHwnd);
            WindowsSystemStateGuard.Default.ReassertTouchpadRestrictions();
            Log("TouchpadGestureGuard re-enforced across window hierarchy and Immersive Settings Cache.");
        }
        catch (Exception ex)
        {
            Log($"TouchpadGestureGuard EnsureEnforced warning: {ex.Message}");
        }
    }

    private void ApplyWindowLevelSuppression(IntPtr hWnd)
    {
        try
        {
            RegisterTouchpadCapableThread(true);
            if (hWnd != IntPtr.Zero)
            {
                _hookedHwnd = hWnd;
                RegisterTouchpadCapableWindow(hWnd, true);
                RegisterTouchWindow(hWnd, 0);
                ApplyGestureSuppressionToHierarchy(hWnd, blockAll: true);

                if (!_isSubclassed)
                {
                    _isSubclassed = SetWindowSubclass(hWnd, _subclassProc, SubclassId, IntPtr.Zero);
                }
            }
        }
        catch (Exception ex)
        {
            Log($"Win32 window gesture setup warning: {ex.Message}");
        }
    }

    private IntPtr WndProcSubclass(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
    {
        if (uMsg == WM_GESTURE)
        {
            return IntPtr.Zero;
        }

        if (uMsg == WM_GESTURENOTIFY)
        {
            ConfigureGestureSuppression(hWnd, blockAll: true);
            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }

        // Suppress synthetic browser/navigation/media/app commands injected by touchpad gestures or mice
        if (uMsg == WM_APPCOMMAND)
        {
            return (IntPtr)1;
        }

        if (uMsg == WM_SYSCOMMAND)
        {
            int cmd = (int)((long)wParam & 0xFFF0);
            if (cmd == SC_MINIMIZE || cmd == SC_KEYMENU || cmd == SC_TASKLIST || cmd == SC_SCREENSAVE)
            {
                return IntPtr.Zero;
            }
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private static void ApplyGestureSuppressionToHierarchy(IntPtr rootHwnd, bool blockAll)
    {
        if (rootHwnd == IntPtr.Zero) return;

        ConfigureGestureSuppression(rootHwnd, blockAll);

        try
        {
            var children = new List<IntPtr>();
            EnumChildWindows(rootHwnd, (child, _) =>
            {
                children.Add(child);
                return true;
            }, IntPtr.Zero);

            foreach (var child in children)
            {
                ConfigureGestureSuppression(child, blockAll);
            }
        }
        catch { }
    }

    private static void ConfigureGestureSuppression(IntPtr hWnd, bool blockAll)
    {
        try
        {
            if (hWnd != IntPtr.Zero)
            {
                var configs = new GESTURECONFIG[]
                {
                    new()
                    {
                        dwID = 0,
                        dwWant = blockAll ? 0u : GC_ALLGESTURES,
                        dwBlock = blockAll ? GC_ALLGESTURES : 0u
                    }
                };

                SetGestureConfig(hWnd, 0, (uint)configs.Length, configs, (uint)Marshal.SizeOf<GESTURECONFIG>());
            }
        }
        catch { }
    }

    public static void RefreshExplorer()
    {
        WindowsSystemStateGuard.RefreshExplorerIfInteractive();
    }

    public void RestoreTouchpadRegistryPolicies()
    {
        WindowsSystemStateGuard.Default.RestoreTouchpadRestrictions(refreshShell: true);
    }

    public void Disable(bool restoreRegistryAndShell = true)
    {
        if (!_isEnabled && !_isSubclassed && !WindowsSystemStateGuard.Default.HasPendingBackup())
        {
            return;
        }

        try
        {
            if (_hookedHwnd != IntPtr.Zero)
            {
                if (_isSubclassed)
                {
                    try { RemoveWindowSubclass(_hookedHwnd, _subclassProc, SubclassId); } catch { }
                    _isSubclassed = false;
                }

                try { ApplyGestureSuppressionToHierarchy(_hookedHwnd, blockAll: false); } catch { }
                try { RegisterTouchpadCapableWindow(_hookedHwnd, false); } catch { }
                try { UnregisterTouchWindow(_hookedHwnd); } catch { }
            }

            try { RegisterTouchpadCapableThread(false); } catch { }

            if (restoreRegistryAndShell)
            {
                WindowsSystemStateGuard.Default.RestoreTouchpadRestrictions(refreshShell: true);
            }

            _isEnabled = false;
            Log("TouchpadGestureGuard disabled and settings restored.");
        }
        catch (Exception ex)
        {
            Log($"TouchpadGestureGuard Disable warning: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (!_isDisposed)
        {
            Disable(restoreRegistryAndShell: true);
            _isDisposed = true;
        }
    }

    private static void Log(string message)
    {
        try
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "boot.log");
            File.AppendAllText(logPath, $"[{DateTime.UtcNow:O}] [TouchpadGestureGuard] {message}\n");
        }
        catch { }
    }
}
