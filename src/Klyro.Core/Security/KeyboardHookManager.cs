using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Klyro.Core.Security;

public sealed class SyntheticInputEventArgs : EventArgs
{
    public string InputKind { get; init; } = "Mouse";
    public string Detail { get; init; } = string.Empty;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Manages a dedicated-thread low-level Windows keyboard hook (WH_KEYBOARD_LL) to suppress
/// all operating system and browser shortcut keys (Windows Key / Win+G, Alt+*, Ctrl+*,
/// standalone Escape, F1-F24, PrintScreen, context menu, media/browser/launch keys)
/// while enforcing GameDVR and Precision Touchpad suppression transactionally via
/// <see cref="WindowsSystemStateGuard"/>.
/// </summary>
public sealed class KeyboardHookManager : IDisposable
{
    public const int WH_KEYBOARD_LL = 13;
    public const int WH_MOUSE_LL = 14;
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;
    public const int WM_MOUSEMOVE = 0x0200;
    public const int WM_LBUTTONDOWN = 0x0201;
    public const int WM_RBUTTONDOWN = 0x0204;
    public const int WM_MBUTTONDOWN = 0x0207;
    private const uint WM_QUIT = 0x0012;
    private const uint PM_NOREMOVE = 0x0000;

    public const uint VK_TAB = 0x09;
    public const uint VK_SHIFT = 0x10;
    public const uint VK_CONTROL = 0x11;
    public const uint VK_MENU = 0x12; // Alt
    public const uint VK_PAUSE = 0x13;
    public const uint VK_ESCAPE = 0x1B;
    public const uint VK_SNAPSHOT = 0x2C; // PrintScreen
    public const uint VK_INSERT = 0x2D;
    public const uint VK_DELETE = 0x2E;
    public const uint VK_HELP = 0x2F;
    public const uint VK_D = 0x44;
    public const uint VK_G = 0x47;
    public const uint VK_Q = 0x51;
    public const uint VK_R = 0x52;
    public const uint VK_S = 0x53;
    public const uint VK_LWIN = 0x5B;
    public const uint VK_RWIN = 0x5C;
    public const uint VK_APPS = 0x5D;
    public const uint VK_SLEEP = 0x5F;
    public const uint VK_F1 = 0x70;
    public const uint VK_F4 = 0x73;
    public const uint VK_F10 = 0x79;
    public const uint VK_F11 = 0x7A;
    public const uint VK_F12 = 0x7B;
    public const uint VK_F21 = 0x84;
    public const uint VK_F22 = 0x85;
    public const uint VK_F23 = 0x86;
    public const uint VK_F24 = 0x87;
    public const uint VK_SCROLL = 0x91;
    public const uint VK_LSHIFT = 0xA0;
    public const uint VK_RSHIFT = 0xA1;
    public const uint VK_LCONTROL = 0xA2;
    public const uint VK_RCONTROL = 0xA3;
    public const uint VK_LMENU = 0xA4;
    public const uint VK_RMENU = 0xA5;
    public const uint VK_BROWSER_BACK = 0xA6;
    public const uint VK_BROWSER_FORWARD = 0xA7;
    public const uint VK_BROWSER_REFRESH = 0xA8;
    public const uint VK_BROWSER_STOP = 0xA9;
    public const uint VK_BROWSER_SEARCH = 0xAA;
    public const uint VK_BROWSER_FAVORITES = 0xAB;
    public const uint VK_BROWSER_HOME = 0xAC;
    public const uint VK_VOLUME_MUTE = 0xAD;
    public const uint VK_VOLUME_DOWN = 0xAE;
    public const uint VK_VOLUME_UP = 0xAF;
    public const uint VK_MEDIA_NEXT_TRACK = 0xB0;
    public const uint VK_MEDIA_PREV_TRACK = 0xB1;
    public const uint VK_MEDIA_STOP = 0xB2;
    public const uint VK_MEDIA_PLAY_PAUSE = 0xB3;
    public const uint VK_LAUNCH_MAIL = 0xB4;
    public const uint VK_LAUNCH_MEDIA_SELECT = 0xB5;
    public const uint VK_LAUNCH_APP1 = 0xB6;
    public const uint VK_LAUNCH_APP2 = 0xB7;

    public const uint LLKHF_LOWER_IL_INJECTED = 0x02;
    public const uint LLKHF_INJECTED = 0x10;
    public const uint LLKHF_ALTDOWN = 0x20;
    public const uint LLKHF_UP = 0x80;

    public const uint LLMHF_INJECTED = 0x01;
    public const uint LLMHF_LOWER_IL_INJECTED = 0x02;

    // Windows stamps 0xFF5157xx on dwExtraInfo when converting physical touchscreen/pen input to mouse events
    private const ulong MI_WP_SIGNATURE = 0xFF515700UL;
    private const ulong MI_WP_MASK = 0xFFFFFF00UL;

    private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public int x;
        public int y;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public UIntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll", EntryPoint = "GetMessageW")]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

    private static readonly object HookLifecycleLock = new();
    private static IntPtr _hookId = IntPtr.Zero;
    private static IntPtr _mouseHookId = IntPtr.Zero;
    private static LowLevelHookProc? _proc;
    private static LowLevelHookProc? _mouseProc;
    private static KeyboardHookManager? _instance;
    private static Thread? _hookThread;
    private static volatile uint _hookThreadId;
    private static volatile bool _enforceSyntheticInputGuard;
    private static long _lastSyntheticNotifyTicks;
    private static int _injectedMoveBurstCount;
    private static long _injectedMoveWindowStartTicks;

    private static volatile bool _isLWinDown;
    private static volatile bool _isRWinDown;
    private static volatile bool _isLCtrlDown;
    private static volatile bool _isRCtrlDown;
    private static volatile bool _isLAltDown;
    private static volatile bool _isRAltDown;
    private static volatile bool _isLShiftDown;
    private static volatile bool _isRShiftDown;

    private static CancellationTokenSource? _processKillerCts;
    private static AutoResetEvent? _gameBarWakeEvent;
    private static Thread? _processKillerThread;

    public bool IsHookInstalled => _hookId != IntPtr.Zero && _hookThread != null && _hookThread.IsAlive;

    /// <summary>
    /// When enabled (active exam inside MainPage), blocks and reports software-injected remote mouse/keyboard
    /// input (LLKHF_INJECTED / LLMHF_INJECTED) from ANY unknown remote-control tool while exempting physical
    /// keyboards, USB mice, precision touchpads, and Windows touchscreen/pen synthesis.
    /// </summary>
    public bool EnforceSyntheticInputGuard
    {
        get => _enforceSyntheticInputGuard;
        set
        {
            _enforceSyntheticInputGuard = value;
            Interlocked.Exchange(ref _injectedMoveBurstCount, 0);
        }
    }

    public event EventHandler? ExitRequested;
    public event EventHandler? EmergencyForceExitRequested;
    public event EventHandler<string>? BlockedShortcutAttempted;
    public event EventHandler<SyntheticInputEventArgs>? SyntheticInputDetected;

    public KeyboardHookManager()
    {
        _instance = this;
    }

    public void InstallHook()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        lock (HookLifecycleLock)
        {
            _instance = this;
            if (IsHookInstalled)
            {
                ResetModifierTracking();
                return;
            }

            try
            {
                // 1. Enforce GameDVR & Touchpad suppression transactionally BEFORE starting the hook
                //    so registry/COM work never runs on or blocks the hook thread.
                ApplyGameDVRRestrictions();
                ApplyTouchpadRestrictions();
                TerminateGameBarProcesses();
                StartGameBarProcessKiller();

                ResetModifierTracking();

                // 2. Install WH_KEYBOARD_LL on a dedicated, highest-priority message-pump thread
                //    so UI stalls (WebView2 init, XAML layout, preflight I/O) can NEVER exceed
                //    Windows' 300ms LowLevelHooksTimeout and cause silent hook eviction.
                using var readyEvent = new ManualResetEventSlim(false);
                int installError = 0;

                _proc = HookCallback;
                _mouseProc = MouseHookCallback;
                _hookThread = new Thread(() =>
                {
                    try
                    {
                        // Force creation of the Win32 message queue on this thread before hooking
                        PeekMessageW(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);
                        _hookThreadId = GetCurrentThreadId();

                        IntPtr hModule = ResolveHookModuleHandle();
                        IntPtr installed = SetWindowsHookEx(WH_KEYBOARD_LL, _proc!, hModule, 0);
                        if (installed == IntPtr.Zero)
                        {
                            installed = SetWindowsHookEx(WH_KEYBOARD_LL, _proc!, IntPtr.Zero, 0);
                        }

                        IntPtr installedMouse = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc!, hModule, 0);
                        if (installedMouse == IntPtr.Zero)
                        {
                            installedMouse = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc!, IntPtr.Zero, 0);
                        }

                        _hookId = installed;
                        _mouseHookId = installedMouse;
                        installError = installed == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
                    }
                    catch
                    {
                        _hookId = IntPtr.Zero;
                        _mouseHookId = IntPtr.Zero;
                        installError = Marshal.GetLastWin32Error();
                    }
                    finally
                    {
                        readyEvent.Set();
                    }

                    if (_hookId == IntPtr.Zero)
                    {
                        IntPtr orphanMouse = Interlocked.Exchange(ref _mouseHookId, IntPtr.Zero);
                        if (orphanMouse != IntPtr.Zero)
                        {
                            try { UnhookWindowsHookEx(orphanMouse); } catch { }
                        }
                        _hookThreadId = 0;
                        return;
                    }

                    // Dedicated pure Win32 message loop for instant (< 0.05ms) WH_KEYBOARD_LL + WH_MOUSE_LL dispatch
                    try
                    {
                        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
                        {
                            TranslateMessage(ref msg);
                            DispatchMessageW(ref msg);
                        }
                    }
                    catch { }
                    finally
                    {
                        IntPtr toUnhook = Interlocked.Exchange(ref _hookId, IntPtr.Zero);
                        if (toUnhook != IntPtr.Zero)
                        {
                            try { UnhookWindowsHookEx(toUnhook); } catch { }
                        }
                        IntPtr toUnhookMouse = Interlocked.Exchange(ref _mouseHookId, IntPtr.Zero);
                        if (toUnhookMouse != IntPtr.Zero)
                        {
                            try { UnhookWindowsHookEx(toUnhookMouse); } catch { }
                        }
                        _hookThreadId = 0;
                    }
                })
                {
                    IsBackground = true,
                    Name = "Klyro_Keyboard_Hook",
                    Priority = ThreadPriority.Highest
                };

                _hookThread.Start();
                readyEvent.Wait(2000);

                LogBoot($"Dedicated-thread WH_KEYBOARD_LL installed. HookId={_hookId}, ThreadId={_hookThreadId}, LastError={installError}");
            }
            catch (Exception ex)
            {
                LogBoot($"FATAL InstallHook exception: {ex}");
            }
        }
    }

    /// <summary>
    /// Verifies that the dedicated-thread keyboard hook is alive and reinstalls it if needed,
    /// clearing any stale modifier tracking flags. Safe to call on navigation to MainPage.
    /// </summary>
    public void EnsureHookInstalled()
    {
        if (!IsHookInstalled)
        {
            InstallHook();
        }
        else
        {
            ResetModifierTracking();
        }
    }

    /// <summary>
    /// Resets internally tracked modifier key states so a modifier held during focus transitions
    /// (e.g. external OAuth browser or secure desktop) can never get stuck.
    /// </summary>
    public void ResetModifierTracking()
    {
        _isLWinDown = false;
        _isRWinDown = false;
        _isLCtrlDown = false;
        _isRCtrlDown = false;
        _isLAltDown = false;
        _isRAltDown = false;
        _isLShiftDown = false;
        _isRShiftDown = false;
    }

    public void UninstallHook()
    {
        UninstallHook(restoreSystemSettings: true, refreshShell: false);
    }

    public void UninstallHook(bool restoreSystemSettings, bool refreshShell)
    {
        lock (HookLifecycleLock)
        {
            try
            {
                StopGameBarProcessKiller();

                uint tid = _hookThreadId;
                var hookThread = _hookThread;

                if (tid != 0)
                {
                    // Signal the dedicated hook thread to exit GetMessageW and unhook cleanly on its own thread
                    PostThreadMessageW(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                }

                if (hookThread != null && hookThread.IsAlive && Thread.CurrentThread != hookThread)
                {
                    hookThread.Join(1000);
                }

                // Fallback unhook in case thread did not exit within timeout
                IntPtr remaining = Interlocked.Exchange(ref _hookId, IntPtr.Zero);
                if (remaining != IntPtr.Zero)
                {
                    try { UnhookWindowsHookEx(remaining); } catch { }
                }
                IntPtr remainingMouse = Interlocked.Exchange(ref _mouseHookId, IntPtr.Zero);
                if (remainingMouse != IntPtr.Zero)
                {
                    try { UnhookWindowsHookEx(remainingMouse); } catch { }
                }

                _hookThread = null;
                _hookThreadId = 0;
                _proc = null;
                _mouseProc = null;
                _enforceSyntheticInputGuard = false;
                ResetModifierTracking();

                if (restoreSystemSettings)
                {
                    WindowsSystemStateGuard.Default.RestoreAllRestrictions(refreshShell: refreshShell);
                }
            }
            catch { }
        }
    }

    private static IntPtr ResolveHookModuleHandle()
    {
        IntPtr hModule = IntPtr.Zero;
        try
        {
            using var curProcess = Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            if (curModule != null)
            {
                hModule = GetModuleHandle(curModule.ModuleName);
            }
        }
        catch { }

        if (hModule == IntPtr.Zero)
        {
            hModule = GetModuleHandle(null);
        }

        return hModule;
    }

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var kbd = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = wParam.ToInt32();
            bool isKeyUp = (kbd.flags & LLKHF_UP) != 0 || msg == WM_KEYUP || msg == WM_SYSKEYUP;

            // Layer 1: Universal Synthetic Remote-Keyboard Detection (LLKHF_INJECTED / LLKHF_LOWER_IL_INJECTED)
            // Catches ANY unknown remote desktop tool (vivo Office Kit, custom RAT, auto-typer) on first injected key!
            if (_enforceSyntheticInputGuard && IsSyntheticKeyboardInput(kbd.flags))
            {
                if (!isKeyUp && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
                {
                    NotifySyntheticInputAsync("Keyboard", $"Synthetic remote keyboard input blocked (LLKHF_INJECTED, vk=0x{kbd.vkCode:X2})");
                }
                return (IntPtr)1;
            }

            // Update internal physical modifier tracking BEFORE evaluating rules.
            // Required because swallowed modifier keys do not update GetAsyncKeyState.
            switch (kbd.vkCode)
            {
                case VK_LWIN:
                    _isLWinDown = !isKeyUp;
                    break;
                case VK_RWIN:
                    _isRWinDown = !isKeyUp;
                    break;
                case VK_LCONTROL:
                    _isLCtrlDown = !isKeyUp;
                    break;
                case VK_RCONTROL:
                    _isRCtrlDown = !isKeyUp;
                    break;
                case VK_CONTROL:
                    _isLCtrlDown = !isKeyUp;
                    if (isKeyUp) _isRCtrlDown = false;
                    break;
                case VK_LMENU:
                    _isLAltDown = !isKeyUp;
                    break;
                case VK_RMENU:
                    _isRAltDown = !isKeyUp;
                    break;
                case VK_MENU:
                    _isLAltDown = !isKeyUp;
                    if (isKeyUp) _isRAltDown = false;
                    break;
                case VK_LSHIFT:
                    _isLShiftDown = !isKeyUp;
                    break;
                case VK_RSHIFT:
                    _isRShiftDown = !isKeyUp;
                    break;
                case VK_SHIFT:
                    _isLShiftDown = !isKeyUp;
                    if (isKeyUp) _isRShiftDown = false;
                    break;
            }

            bool isWinDown = _isLWinDown || _isRWinDown
                || ((GetAsyncKeyState((int)VK_LWIN) & 0x8000) != 0)
                || ((GetAsyncKeyState((int)VK_RWIN) & 0x8000) != 0);

            bool isCtrlDown = _isLCtrlDown || _isRCtrlDown
                || ((GetAsyncKeyState((int)VK_LCONTROL) & 0x8000) != 0)
                || ((GetAsyncKeyState((int)VK_RCONTROL) & 0x8000) != 0);

            bool isAltDown = _isLAltDown || _isRAltDown
                || (kbd.flags & LLKHF_ALTDOWN) != 0
                || ((GetAsyncKeyState((int)VK_LMENU) & 0x8000) != 0)
                || ((GetAsyncKeyState((int)VK_RMENU) & 0x8000) != 0);

            bool isShiftDown = _isLShiftDown || _isRShiftDown
                || ((GetAsyncKeyState((int)VK_LSHIFT) & 0x8000) != 0)
                || ((GetAsyncKeyState((int)VK_RSHIFT) & 0x8000) != 0);

            // On Win+G, NEVER block the hook callback with Process.GetProcessesByName()!
            // Wake the background GameBar killer asynchronously and return (IntPtr)1 in nanoseconds.
            if (kbd.vkCode == VK_G && isWinDown)
            {
                try { _gameBarWakeEvent?.Set(); } catch { }
                if (!isKeyUp && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
                {
                    NotifyBlockedShortcutAsync("Win+G");
                }
                return (IntPtr)1;
            }

            if (ShouldBlockKeystroke(msg, kbd.vkCode, kbd.flags, isCtrlDown, isAltDown, isWinDown, isShiftDown, out bool isExitRequested, out bool isEmergencyExitRequested))
            {
                if (isEmergencyExitRequested)
                {
                    var inst = _instance;
                    if (inst != null)
                    {
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { inst.EmergencyForceExitRequested?.Invoke(inst, EventArgs.Empty); } catch { }
                        });
                    }
                }
                else if (isExitRequested)
                {
                    var inst = _instance;
                    if (inst != null)
                    {
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { inst.ExitRequested?.Invoke(inst, EventArgs.Empty); } catch { }
                        });
                    }
                }
                else if (!isKeyUp && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN))
                {
                    string? shortcutLabel = ClassifyNotableShortcut(kbd.vkCode, isCtrlDown, isAltDown, isWinDown, isShiftDown);
                    if (shortcutLabel != null)
                    {
                        NotifyBlockedShortcutAsync(shortcutLabel);
                    }
                }
                return (IntPtr)1;
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _enforceSyntheticInputGuard)
        {
            var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (IsSyntheticMouseInput(ms.flags, ms.dwExtraInfo))
            {
                int msg = wParam.ToInt32();
                if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
                {
                    NotifySyntheticInputAsync("Mouse", "Synthetic remote mouse click blocked (LLMHF_INJECTED)");
                    return (IntPtr)1;
                }

                if (msg == WM_MOUSEMOVE)
                {
                    long nowTicks = Environment.TickCount64;
                    long winStart = Volatile.Read(ref _injectedMoveWindowStartTicks);
                    if (nowTicks - winStart > 3000)
                    {
                        Volatile.Write(ref _injectedMoveWindowStartTicks, nowTicks);
                        Interlocked.Exchange(ref _injectedMoveBurstCount, 1);
                    }
                    else if (Interlocked.Increment(ref _injectedMoveBurstCount) >= 3)
                    {
                        Interlocked.Exchange(ref _injectedMoveBurstCount, 0);
                        NotifySyntheticInputAsync("Mouse", "Synthetic remote pointer control blocked (LLMHF_INJECTED)");
                    }
                    return (IntPtr)1;
                }

                return (IntPtr)1;
            }
        }

        return CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
    }

    /// <summary>
    /// Returns true if a low-level keyboard event carries Windows' kernel-stamped synthetic injection flags.
    /// Physical hardware keyboards never set LLKHF_INJECTED.
    /// </summary>
    public static bool IsSyntheticKeyboardInput(uint flags)
    {
        return (flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
    }

    /// <summary>
    /// Returns true if a low-level mouse event was software-injected (SendInput / mouse_event / remote control),
    /// while explicitly exempting Windows' native physical touchscreen/pen-to-mouse synthesis (MI_WP_SIGNATURE).
    /// </summary>
    public static bool IsSyntheticMouseInput(uint flags, UIntPtr dwExtraInfo)
    {
        if ((flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) == 0)
        {
            return false;
        }

        ulong extra = dwExtraInfo.ToUInt64();
        if ((extra & MI_WP_MASK) == MI_WP_SIGNATURE)
        {
            return false;
        }

        return true;
    }

    private static void NotifySyntheticInputAsync(string inputKind, string detail)
    {
        long nowMs = Environment.TickCount64;
        long prevMs = Volatile.Read(ref _lastSyntheticNotifyTicks);
        if (nowMs - prevMs < 2000) return;
        if (Interlocked.CompareExchange(ref _lastSyntheticNotifyTicks, nowMs, prevMs) != prevMs) return;

        var inst = _instance;
        if (inst == null || inst.SyntheticInputDetected == null) return;

        var args = new SyntheticInputEventArgs
        {
            InputKind = inputKind,
            Detail = detail,
            Timestamp = DateTimeOffset.UtcNow
        };

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { inst.SyntheticInputDetected?.Invoke(inst, args); } catch { }
        });
    }

    private static string? ClassifyNotableShortcut(uint vkCode, bool isCtrlDown, bool isAltDown, bool isWinDown, bool isShiftDown)
    {
        if (vkCode == VK_SNAPSHOT) return "PrintScreen";
        if (isWinDown && isShiftDown && vkCode == VK_S) return "Win+Shift+S";
        if (isWinDown && vkCode == VK_G) return "Win+G";
        if (isAltDown && vkCode == VK_TAB) return "Alt+Tab";
        if (isWinDown && vkCode == VK_TAB) return "Win+Tab";
        if (isWinDown && vkCode == VK_D) return "Win+D";
        if (isCtrlDown && isShiftDown && vkCode == VK_ESCAPE) return "Ctrl+Shift+Esc";
        if (isAltDown && vkCode == VK_F4) return "Alt+F4";
        return null;
    }

    private static void NotifyBlockedShortcutAsync(string shortcutLabel)
    {
        var inst = _instance;
        if (inst == null || inst.BlockedShortcutAttempted == null) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { inst.BlockedShortcutAttempted?.Invoke(inst, shortcutLabel); } catch { }
        });
    }

    public static bool ShouldBlockKeystroke(
        int wParam,
        uint vkCode,
        uint flags,
        bool isCtrlDown,
        bool isAltDown,
        bool isWinDown,
        out bool isExitRequested)
    {
        return ShouldBlockKeystroke(wParam, vkCode, flags, isCtrlDown, isAltDown, isWinDown, isShiftDown: false, out isExitRequested, out _);
    }

    public static bool ShouldBlockKeystroke(
        int wParam,
        uint vkCode,
        uint flags,
        bool isCtrlDown,
        bool isAltDown,
        bool isWinDown,
        bool isShiftDown,
        out bool isExitRequested,
        out bool isEmergencyExitRequested)
    {
        isExitRequested = false;
        isEmergencyExitRequested = false;

        // 0. Invigilator Master Emergency Override: Ctrl + Alt + Shift + F12 or Ctrl + Alt + Shift + Q
        if (isCtrlDown && isAltDown && isShiftDown && (vkCode == VK_F12 || vkCode == VK_Q))
        {
            if (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN)
            {
                isEmergencyExitRequested = true;
            }
            return true;
        }

        // 1. Block Windows Keys unconditionally and ANY Win+* combination (Win+G, Win+Tab, Win+D, Win+E, Win+R, Win+Shift+S, etc.)
        if (vkCode == VK_LWIN || vkCode == VK_RWIN || isWinDown)
        {
            return true;
        }

        // 2. Block Control Keys unconditionally and ANY Ctrl+* combination (Ctrl+C/V/X/A/Z/W/T/N/R/F/P/S/U/Esc/Shift+Esc/Tab/Zoom)
        if (vkCode == VK_CONTROL || vkCode == VK_LCONTROL || vkCode == VK_RCONTROL || isCtrlDown)
        {
            return true;
        }

        // 3. Block Alt Keys unconditionally and ANY Alt+* combination (Alt+Tab, Alt+Esc, Alt+Space, Alt+F4, Alt+Enter, Alt+Arrows)
        if (vkCode == VK_MENU || vkCode == VK_LMENU || vkCode == VK_RMENU || isAltDown)
        {
            return true;
        }

        // 4. Block standalone Escape unconditionally
        if (vkCode == VK_ESCAPE)
        {
            return true;
        }

        // 5. Block ALL Function Keys (F1 - F24)
        if (vkCode >= VK_F1 && vkCode <= VK_F24)
        {
            return true;
        }

        // 6. Block legacy Shift clipboard shortcuts (Shift+Insert paste, Shift+Delete cut)
        if (isShiftDown && (vkCode == VK_INSERT || vkCode == VK_DELETE))
        {
            return true;
        }

        // 7. Block System, Screenshot, Context Menu, Browser, Volume, Media, and App-Launch keys
        if (vkCode is VK_SNAPSHOT or VK_APPS or VK_PAUSE or VK_SLEEP or VK_HELP or VK_SCROLL ||
            (vkCode >= VK_BROWSER_BACK && vkCode <= VK_LAUNCH_APP2))
        {
            return true;
        }

        // Normal student typing (A-Z, 0-9, Shift+letter/symbol, punctuation, Space, Enter, Backspace, Delete, Tab, Arrows, Home/End/PgUp/PgDn) is allowed.
        return false;
    }

    public static void ApplyGameDVRRestrictions()
    {
        WindowsSystemStateGuard.Default.ApplyGameDvrRestrictions();
    }

    public static void RestoreGameDVRRestrictions()
    {
        WindowsSystemStateGuard.Default.RestoreGameDvrRestrictions(refreshShell: false);
    }

    public static void TerminateGameBarProcesses()
    {
        try
        {
            string[] gameBarProcs = { "GameBar", "GameBarFT", "GameBarFtServer", "GameBarPresenceWriter", "XboxGamingOverlay", "XboxGamingOverlayHost", "bchat" };
            foreach (var procName in gameBarProcs)
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    try
                    {
                        p.Kill();
                    }
                    catch { }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
        }
        catch { }
    }

    private static void StartGameBarProcessKiller()
    {
        if (_processKillerThread != null && _processKillerThread.IsAlive) return;

        _processKillerCts = new CancellationTokenSource();
        _gameBarWakeEvent = new AutoResetEvent(false);
        var cts = _processKillerCts;
        var wake = _gameBarWakeEvent;

        _processKillerThread = new Thread(() =>
        {
            var waitHandles = new WaitHandle[] { cts.Token.WaitHandle, wake };
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    TerminateGameBarProcesses();
                    int signaled = WaitHandle.WaitAny(waitHandles, 500);
                    if (signaled == 0) // Cancellation requested
                    {
                        break;
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (ThreadAbortException)
                {
                    break;
                }
                catch
                {
                    Thread.Sleep(250);
                }
            }
        })
        {
            IsBackground = true,
            Name = "Klyro_GameBar_Killer",
            Priority = ThreadPriority.Lowest
        };
        _processKillerThread.Start();
    }

    private static void StopGameBarProcessKiller()
    {
        try
        {
            _processKillerCts?.Cancel();
            if (_processKillerThread != null && _processKillerThread.IsAlive)
            {
                _processKillerThread.Join(500);
            }
            _processKillerCts?.Dispose();
            _gameBarWakeEvent?.Dispose();
            _processKillerCts = null;
            _gameBarWakeEvent = null;
            _processKillerThread = null;
        }
        catch { }
    }

    public static void ApplyTouchpadRestrictions()
    {
        WindowsSystemStateGuard.Default.ApplyTouchpadRestrictions(refreshShell: false);
    }

    public static void RestoreTouchpadRestrictions()
    {
        WindowsSystemStateGuard.Default.RestoreTouchpadRestrictions(refreshShell: false);
    }

    private static void LogBoot(string message)
    {
        try
        {
            var logPath = System.IO.Path.Combine(AppContext.BaseDirectory, "boot.log");
            System.IO.File.AppendAllText(logPath, $"[{DateTime.UtcNow:O}] [KeyboardHookManager] {message}\n");
        }
        catch { }
    }

    public void Dispose()
    {
        UninstallHook();
    }
}
