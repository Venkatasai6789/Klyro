using Klyro.Core.Security;
using Xunit;

namespace Klyro.SecurityTests;

public class KeyboardHookSecurityTests
{
    private const int WM_KEYDOWN = KeyboardHookManager.WM_KEYDOWN;
    private const int WM_KEYUP = KeyboardHookManager.WM_KEYUP;
    private const int WM_SYSKEYDOWN = KeyboardHookManager.WM_SYSKEYDOWN;

    private const uint VK_TAB = KeyboardHookManager.VK_TAB;
    private const uint VK_ESCAPE = KeyboardHookManager.VK_ESCAPE;
    private const uint VK_G = KeyboardHookManager.VK_G;
    private const uint VK_R = KeyboardHookManager.VK_R;
    private const uint VK_D = KeyboardHookManager.VK_D;
    private const uint VK_LWIN = KeyboardHookManager.VK_LWIN;
    private const uint VK_RWIN = KeyboardHookManager.VK_RWIN;
    private const uint VK_F4 = KeyboardHookManager.VK_F4;
    private const uint VK_F11 = KeyboardHookManager.VK_F11;
    private const uint VK_F12 = KeyboardHookManager.VK_F12;
    private const uint VK_APPS = KeyboardHookManager.VK_APPS;
    private const uint VK_F21 = KeyboardHookManager.VK_F21;
    private const uint VK_F24 = KeyboardHookManager.VK_F24;
    private const uint VK_BROWSER_BACK = KeyboardHookManager.VK_BROWSER_BACK;
    private const uint VK_BROWSER_FORWARD = KeyboardHookManager.VK_BROWSER_FORWARD;
    private const uint LLKHF_ALTDOWN = KeyboardHookManager.LLKHF_ALTDOWN;

    [Theory]
    [InlineData(WM_KEYDOWN)]
    [InlineData(WM_KEYUP)]
    public void ShouldBlockKeystroke_BlocksWindowsKeysAlone(int msg)
    {
        // Left Windows Key
        bool blockedLWin = KeyboardHookManager.ShouldBlockKeystroke(
            msg, VK_LWIN, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit1);
        Assert.True(blockedLWin, "Left Windows key must be blocked unconditionally.");
        Assert.False(isExit1);

        // Right Windows Key
        bool blockedRWin = KeyboardHookManager.ShouldBlockKeystroke(
            msg, VK_RWIN, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit2);
        Assert.True(blockedRWin, "Right Windows key must be blocked unconditionally.");
        Assert.False(isExit2);
    }

    [Fact]
    public void ShouldBlockKeystroke_BlocksWinG_GameBarShortcut()
    {
        // When Windows key is held down and 'G' is pressed (Win+G)
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, VK_G, 0, isCtrlDown: false, isAltDown: false, isWinDown: true, out var isExit);

        Assert.True(blocked, "Win+G shortcut must be intercepted and blocked.");
        Assert.False(isExit);
    }

    [Fact]
    public void ShouldBlockKeystroke_BlocksWinAltG_GameBarRecordShortcut()
    {
        // When Windows+Alt are held and 'G' is pressed (Win+Alt+G)
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_SYSKEYDOWN, VK_G, LLKHF_ALTDOWN, isCtrlDown: false, isAltDown: true, isWinDown: true, out var isExit);

        Assert.True(blocked, "Win+Alt+G Game Bar record shortcut must be blocked.");
        Assert.False(isExit);
    }

    [Fact]
    public void ShouldBlockKeystroke_BlocksWinAltR_ScreenRecordShortcut()
    {
        // When Windows+Alt are held and 'R' is pressed (Win+Alt+R)
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_SYSKEYDOWN, VK_R, LLKHF_ALTDOWN, isCtrlDown: false, isAltDown: true, isWinDown: true, out var isExit);

        Assert.True(blocked, "Win+Alt+R Game Bar record toggle shortcut must be blocked.");
        Assert.False(isExit);
    }

    [Theory]
    [InlineData(VK_G)] // Win+G (Game Bar)
    [InlineData(VK_D)] // Win+D (Show Desktop)
    [InlineData(VK_R)] // Win+R (Run dialog)
    [InlineData(VK_TAB)] // Win+Tab (Task View)
    [InlineData(0x45)] // Win+E (File Explorer)
    [InlineData(0x4C)] // Win+L (Lock)
    public void ShouldBlockKeystroke_BlocksAllKeystrokes_WhenWindowsKeyIsDown(uint vkCode)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, vkCode, 0, isCtrlDown: false, isAltDown: false, isWinDown: true, out var isExit);

        Assert.True(blocked, $"Key code 0x{vkCode:X2} with Windows key modifier must be blocked.");
        Assert.False(isExit);
    }

    [Theory]
    [InlineData(VK_G)] // 'G' key
    [InlineData(VK_R)] // 'R' key
    [InlineData(VK_D)] // 'D' key
    [InlineData(0x41)] // 'A' key
    [InlineData(0x30)] // '0' key
    public void ShouldBlockKeystroke_AllowsNormalTyping_WhenWindowsKeyIsNotDown(uint vkCode)
    {
        // Normal typing without Win, Alt, or Ctrl modifiers
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, vkCode, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit);

        Assert.False(blocked, $"Normal typing key code 0x{vkCode:X2} must not be blocked.");
        Assert.False(isExit);
    }

    [Fact]
    public void ShouldBlockKeystroke_BlocksAltTabAndAltEsc()
    {
        bool blockedAltTab = KeyboardHookManager.ShouldBlockKeystroke(
            WM_SYSKEYDOWN, VK_TAB, LLKHF_ALTDOWN, isCtrlDown: false, isAltDown: true, isWinDown: false, out var isExit1);
        Assert.True(blockedAltTab, "Alt+Tab must be blocked.");
        Assert.False(isExit1);

        bool blockedAltEsc = KeyboardHookManager.ShouldBlockKeystroke(
            WM_SYSKEYDOWN, VK_ESCAPE, LLKHF_ALTDOWN, isCtrlDown: false, isAltDown: true, isWinDown: false, out var isExit2);
        Assert.True(blockedAltEsc, "Alt+Esc must be blocked.");
        Assert.False(isExit2);
    }

    [Fact]
    public void ShouldBlockKeystroke_BlocksAltF4_Silently()
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_SYSKEYDOWN, VK_F4, LLKHF_ALTDOWN, isCtrlDown: false, isAltDown: true, isWinDown: false, out var isExit);

        Assert.True(blocked, "Alt+F4 must be completely blocked.");
        Assert.False(isExit, "Alt+F4 must be blocked silently so exit is strictly via UI PIN or emergency override.");
    }

    [Theory]
    [InlineData(WM_KEYDOWN)]
    [InlineData(WM_KEYUP)]
    public void ShouldBlockKeystroke_BlocksStandaloneEscape(int msg)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            msg, VK_ESCAPE, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit);

        Assert.True(blocked, "Standalone Escape must be blocked unconditionally.");
        Assert.False(isExit);
    }

    [Theory]
    [InlineData(0x43)] // Ctrl+C
    [InlineData(0x56)] // Ctrl+V
    [InlineData(0x58)] // Ctrl+X
    [InlineData(0x41)] // Ctrl+A
    [InlineData(0x5A)] // Ctrl+Z
    [InlineData(0x59)] // Ctrl+Y
    [InlineData(0x57)] // Ctrl+W
    [InlineData(0x54)] // Ctrl+T
    [InlineData(0x4E)] // Ctrl+N
    [InlineData(0x52)] // Ctrl+R
    [InlineData(0x46)] // Ctrl+F
    [InlineData(0x50)] // Ctrl+P
    [InlineData(0x53)] // Ctrl+S
    [InlineData(0x55)] // Ctrl+U
    [InlineData(VK_TAB)] // Ctrl+Tab
    [InlineData(0x49)] // Ctrl+I / Ctrl+Shift+I
    [InlineData(0x4A)] // Ctrl+J / Ctrl+Shift+J
    [InlineData(0xBB)] // Ctrl++
    [InlineData(0xBD)] // Ctrl+-
    [InlineData(0x30)] // Ctrl+0
    public void ShouldBlockKeystroke_BlocksAllCtrlShortcuts(uint vkCode)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, vkCode, 0, isCtrlDown: true, isAltDown: false, isWinDown: false, out var isExit);

        Assert.True(blocked, $"Ctrl+0x{vkCode:X2} must be blocked.");
        Assert.False(isExit);
    }

    [Theory]
    [InlineData(KeyboardHookManager.VK_LCONTROL)]
    [InlineData(KeyboardHookManager.VK_RCONTROL)]
    [InlineData(KeyboardHookManager.VK_CONTROL)]
    [InlineData(KeyboardHookManager.VK_LMENU)]
    [InlineData(KeyboardHookManager.VK_RMENU)]
    [InlineData(KeyboardHookManager.VK_MENU)]
    public void ShouldBlockKeystroke_BlocksCtrlAndAltModifierKeys(uint vkCode)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, vkCode, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit);

        Assert.True(blocked, $"Modifier key 0x{vkCode:X2} must be blocked to suppress shortcuts and Ctrl+Wheel zoom.");
        Assert.False(isExit);
    }

    [Theory]
    [InlineData(0x20)] // Alt+Space (System Menu)
    [InlineData(0x0D)] // Alt+Enter (Fullscreen toggle)
    [InlineData(0x25)] // Alt+Left (Back)
    [InlineData(0x27)] // Alt+Right (Forward)
    [InlineData(0x24)] // Alt+Home
    [InlineData(0x44)] // Alt+D
    [InlineData(0x46)] // Alt+F
    public void ShouldBlockKeystroke_BlocksAllAltShortcuts(uint vkCode)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_SYSKEYDOWN, vkCode, LLKHF_ALTDOWN, isCtrlDown: false, isAltDown: true, isWinDown: false, out var isExit);

        Assert.True(blocked, $"Alt+0x{vkCode:X2} must be blocked.");
        Assert.False(isExit);
    }

    [Fact]
    public void ShouldBlockKeystroke_BlocksAllFunctionKeysF1ThroughF24()
    {
        for (uint vk = KeyboardHookManager.VK_F1; vk <= KeyboardHookManager.VK_F24; vk++)
        {
            bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
                WM_KEYDOWN, vk, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit);
            Assert.True(blocked, $"Function key 0x{vk:X2} must be blocked.");
            Assert.False(isExit);
        }
    }

    [Theory]
    [InlineData(KeyboardHookManager.VK_SNAPSHOT)] // PrintScreen
    [InlineData(KeyboardHookManager.VK_PAUSE)]
    [InlineData(KeyboardHookManager.VK_SLEEP)]
    [InlineData(KeyboardHookManager.VK_HELP)]
    [InlineData(KeyboardHookManager.VK_SCROLL)]
    [InlineData(KeyboardHookManager.VK_VOLUME_MUTE)]
    [InlineData(KeyboardHookManager.VK_VOLUME_DOWN)]
    [InlineData(KeyboardHookManager.VK_VOLUME_UP)]
    [InlineData(KeyboardHookManager.VK_MEDIA_PLAY_PAUSE)]
    [InlineData(KeyboardHookManager.VK_LAUNCH_MAIL)]
    [InlineData(KeyboardHookManager.VK_LAUNCH_APP1)]
    [InlineData(KeyboardHookManager.VK_LAUNCH_APP2)]
    public void ShouldBlockKeystroke_BlocksSystemScreenshotMediaAndLaunchKeys(uint vkCode)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, vkCode, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit);

        Assert.True(blocked, $"System/Media/Launch key 0x{vkCode:X2} must be blocked.");
        Assert.False(isExit);
    }

    [Theory]
    [InlineData(KeyboardHookManager.VK_INSERT)] // Shift+Insert (legacy paste)
    [InlineData(KeyboardHookManager.VK_DELETE)] // Shift+Delete (legacy cut)
    public void ShouldBlockKeystroke_BlocksShiftLegacyClipboardShortcuts(uint vkCode)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, vkCode, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, isShiftDown: true,
            out var isExit, out var isEmergency);

        Assert.True(blocked, $"Shift+0x{vkCode:X2} must be blocked.");
        Assert.False(isExit);
        Assert.False(isEmergency);
    }

    [Theory]
    [InlineData(0x41, true)]  // Shift+A (uppercase)
    [InlineData(0x32, true)]  // Shift+2 (@ symbol)
    [InlineData(0x20, false)] // Space
    [InlineData(0x0D, false)] // Enter
    [InlineData(0x08, false)] // Backspace
    [InlineData(KeyboardHookManager.VK_DELETE, false)] // Delete (plain)
    [InlineData(KeyboardHookManager.VK_TAB, false)]    // Tab (plain)
    [InlineData(0x25, false)] // Left Arrow
    [InlineData(0x27, false)] // Right Arrow
    [InlineData(KeyboardHookManager.VK_LSHIFT, false)] // Shift key itself
    public void ShouldBlockKeystroke_AllowsNormalExamTypingAndShiftUppercase(uint vkCode, bool isShiftDown)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, vkCode, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, isShiftDown: isShiftDown,
            out var isExit, out var isEmergency);

        Assert.False(blocked, $"Normal exam typing key 0x{vkCode:X2} (shift={isShiftDown}) must be allowed.");
        Assert.False(isExit);
        Assert.False(isEmergency);
    }

    [Fact]
    public void ShouldBlockKeystroke_BlocksCtrlEsc()
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, VK_ESCAPE, 0, isCtrlDown: true, isAltDown: false, isWinDown: false, out var isExit);

        Assert.True(blocked, "Ctrl+Esc must be blocked.");
        Assert.False(isExit);
    }

    [Fact]
    public void ShouldBlockKeystroke_BlocksF11AndF12()
    {
        bool blockedF11 = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, VK_F11, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit1);
        Assert.True(blockedF11, "F11 must be blocked.");
        Assert.False(isExit1);

        bool blockedF12 = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, VK_F12, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit2);
        Assert.True(blockedF12, "F12 must be blocked.");
        Assert.False(isExit2);
    }

    [Theory]
    [InlineData(VK_APPS)]
    [InlineData(VK_F21)]
    [InlineData(VK_F24)]
    [InlineData(VK_BROWSER_BACK)]
    [InlineData(VK_BROWSER_FORWARD)]
    public void ShouldBlockKeystroke_BlocksSyntheticTrackpadAndGestureKeys(uint vkCode)
    {
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN, vkCode, 0, isCtrlDown: false, isAltDown: false, isWinDown: false, out var isExit);
        Assert.True(blocked, $"Synthetic gesture key 0x{vkCode:X2} must be blocked.");
        Assert.False(isExit);
    }

    [Fact]
    public void ApplyAndRestoreTouchpadRestrictions_ConfiguresAndRestoresPolicies()
    {
        if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            return;

        KeyboardHookManager.ApplyTouchpadRestrictions();

        var ptpVal = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", null);
        Assert.Equal(0, ptpVal);

        var edgyVal = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "EnableEdgy", null);
        if (edgyVal != null)
        {
            Assert.Equal(0, edgyVal);
        }

        var edgeUiVal = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\EdgeUI", "AllowEdgeSwipe", null);
        if (edgeUiVal != null)
        {
            Assert.Equal(0, edgeUiVal);
        }

        KeyboardHookManager.RestoreTouchpadRestrictions();
    }

    [Fact]
    public void SecurityWatchdog_IncludesXboxGameBarProcessesInProhibitedList()
    {
        using var watchdog = new SecurityWatchdog();
        var prohibited = watchdog.ProhibitedProcesses;

        Assert.Contains("gamebar", prohibited);
        Assert.Contains("gamebarft", prohibited);
        Assert.Contains("gamebarpresencewriter", prohibited);
        Assert.Contains("xboxgamingoverlay", prohibited);
        Assert.Contains("xboxgamingoverlayhost", prohibited);
    }

    [Fact]
    public void ApplyAndRestoreGameDVRRestrictions_ConfiguresAndCleansUpProtocolRedirections()
    {
        if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            return;

        bool gameBarRootExistedBefore;
        bool gameBarCmdExistedBefore;
        using (var existingRoot = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\ms-gamebar"))
        {
            gameBarRootExistedBefore = existingRoot != null;
        }
        using (var existingCmd = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\ms-gamebar\shell\open\command"))
        {
            gameBarCmdExistedBefore = existingCmd != null;
        }

        // Apply
        KeyboardHookManager.ApplyGameDVRRestrictions();

        try
        {
            using (var cmdKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\ms-gamebar\shell\open\command"))
            {
                Assert.NotNull(cmdKey);
                var val = cmdKey.GetValue("") as string;
                Assert.Equal("rundll32.exe", val);
            }

            using (var overlayCmdKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\ms-gamingoverlay\shell\open\command"))
            {
                Assert.NotNull(overlayCmdKey);
                var val = overlayCmdKey.GetValue("") as string;
                Assert.Equal("rundll32.exe", val);
            }
        }
        finally
        {
            // Clean up
            KeyboardHookManager.RestoreGameDVRRestrictions();
        }

        if (!gameBarCmdExistedBefore)
        {
            using var cleanCmdKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\ms-gamebar\shell\open\command");
            Assert.Null(cleanCmdKey);
        }

        if (!gameBarRootExistedBefore)
        {
            using var cleanKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\ms-gamebar");
            Assert.Null(cleanKey);
        }
    }

    [Theory]
    [InlineData(KeyboardHookManager.VK_F12)]
    [InlineData(KeyboardHookManager.VK_Q)]
    public void ShouldBlockKeystroke_SignalsEmergencyExit_OnCtrlAltShiftF12AndQ(uint vkCode)
    {
        // When Ctrl + Alt + Shift + F12 (or Q) is pressed, emergency exit MUST be signaled and keystroke blocked
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN,
            vkCode,
            KeyboardHookManager.LLKHF_ALTDOWN,
            isCtrlDown: true,
            isAltDown: true,
            isWinDown: false,
            isShiftDown: true,
            out var isExitRequested,
            out var isEmergencyExitRequested);

        Assert.True(blocked, "Emergency hotkey must be swallowed.");
        Assert.True(isEmergencyExitRequested, "Emergency exit flag must be asserted.");
    }

    [Fact]
    public void ShouldBlockKeystroke_F12WithoutShiftOrAlt_BlocksDevTools_WithoutEmergencyExit()
    {
        // Standalone F12 or F12 without all 3 modifiers (Ctrl+Alt+Shift) blocks DevTools but does NOT trigger emergency exit
        bool blocked = KeyboardHookManager.ShouldBlockKeystroke(
            WM_KEYDOWN,
            KeyboardHookManager.VK_F12,
            0,
            isCtrlDown: false,
            isAltDown: false,
            isWinDown: false,
            isShiftDown: false,
            out var isExitRequested,
            out var isEmergencyExitRequested);

        Assert.True(blocked, "F12 must be blocked to prevent developer tools.");
        Assert.False(isEmergencyExitRequested, "F12 without full modifier chord must NOT trigger emergency exit.");
    }

    [Fact]
    public void WindowsSystemStateGuard_RestoresExactOriginalAndAbsentValues_EvenAfterDoubleApplyOrCrashRecovery()
    {
        var reg = new InMemorySystemRegistryAccessor();

        // Seed realistic pre-Klyro Windows 11 state (mix of non-zero settings, custom string, and absent keys)
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", 2, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerSlideEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ZoomEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "EnableEdgy", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Control Panel\Desktop", "TouchGestureSetting", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"System\GameConfigStore", "GameDVR_Enabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", 0, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "DisabledHotkeys", "X", Microsoft.Win32.RegistryValueKind.String);

        string backupFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"klyro_backup_test_{System.Guid.NewGuid():N}.json");
        try
        {
            var guard1 = new WindowsSystemStateGuard(reg, backupFile, enableNativeBroadcasts: false);
            guard1.ApplyGameDvrRestrictions();
            guard1.ApplyTouchpadRestrictions(refreshShell: false);

            // Simulate duplicate apply (e.g. MainWindow + TouchpadGestureGuard or restart after crash)
            var guard2 = new WindowsSystemStateGuard(reg, backupFile, enableNativeBroadcasts: false);
            guard2.ApplyGameDvrRestrictions();
            guard2.ApplyTouchpadRestrictions(refreshShell: false);

            // Verify lockdown values were written
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", out var lockedPtp, out _));
            Assert.Equal(0, lockedPtp);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "DisabledHotkeys", out var lockedHotkeys, out _));
            Assert.Equal("XG", lockedHotkeys);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoWinKeys", out var noWinKeys, out _));
            Assert.Equal(1, noWinKeys);
            Assert.True(reg.SubKeyExists("HKCU", @"Software\Classes\ms-gamebar"));

            // Simulate crash recovery in a brand-new instance reading only the disk backup
            var recoveryGuard = new WindowsSystemStateGuard(reg, backupFile, enableNativeBroadcasts: false);
            recoveryGuard.RestoreAllRestrictions(refreshShell: false);

            Assert.False(System.IO.File.Exists(backupFile));

            // Previously existing values must come back exact
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", out var rest3, out _));
            Assert.Equal(2, rest3);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerSlideEnabled", out var rest4, out _));
            Assert.Equal(1, rest4);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ZoomEnabled", out var restZoom, out _));
            Assert.Equal(1, restZoom);
            Assert.True(reg.TryGetValue("HKCU", @"Control Panel\Desktop", "TouchGestureSetting", out var restTouch, out _));
            Assert.Equal(1, restTouch);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", out var restDvr, out _));
            Assert.Equal(1, restDvr);
            Assert.True(reg.TryGetValue("HKCU", @"System\GameConfigStore", "GameDVR_Enabled", out var restGcs, out _));
            Assert.Equal(1, restGcs);
            Assert.True(reg.TryGetValue("HKCU", @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", out var restFse, out _));
            Assert.Equal(0, restFse);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\GameBar", "AutoGameModeEnabled", out var restGb, out _));
            Assert.Equal(1, restGb);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "DisabledHotkeys", out var restHotkeys, out _));
            Assert.Equal("X", restHotkeys);

            // Previously absent keys/values must be completely removed
            Assert.False(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideUp", out _, out _));
            Assert.False(reg.SubKeyExists("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"));
            Assert.False(reg.SubKeyExists("HKCU", @"Software\Policies\Microsoft\Windows\EdgeUI"));
            Assert.False(reg.SubKeyExists("HKCU", @"Software\Classes\ms-gamebar"));
            Assert.False(reg.SubKeyExists("HKCU", @"Software\Classes\ms-gamingoverlay"));
        }
        finally
        {
            if (System.IO.File.Exists(backupFile))
            {
                try { System.IO.File.Delete(backupFile); } catch { }
            }
        }
    }

    [Fact]
    public void WindowsSystemStateGuard_FlushesAll14TwinUiSettingIdsOnApplyReassertAndRestore()
    {
        var reg = new InMemorySystemRegistryAccessor();
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", 2, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerSlideEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerTapEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
        reg.SetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerTapEnabled", 2, Microsoft.Win32.RegistryValueKind.DWord);

        var notifier = new RecordingShellSettingsNotifier();
        string backupFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"klyro_ptp_notify_{System.Guid.NewGuid():N}.json");
        try
        {
            var guard = new WindowsSystemStateGuard(reg, backupFile, enableNativeBroadcasts: false, shellNotifier: notifier);

            // Simulate KeyboardHookManager applying with refreshShell=false first, then TouchpadGestureGuard with refreshShell=true, then MainPage Reassert
            guard.ApplyTouchpadRestrictions(refreshShell: false);
            guard.ApplyTouchpadRestrictions(refreshShell: true);
            guard.ReassertTouchpadRestrictions();

            Assert.Equal(3, notifier.Calls.Count);
            foreach (var call in notifier.Calls)
            {
                Assert.Equal(WindowsSystemStateGuard.PrecisionTouchPadSettingIds, call);
            }

            // Verify all Windows 11 twinui.dll 3-finger & 4-finger keys were locked to 0
            foreach (var key in new[]
            {
                "ThreeFingerSlideEnabled", "FourFingerSlideEnabled",
                "ThreeFingerTapEnabled", "FourFingerTapEnabled",
                "ThreeFingerLeft", "ThreeFingerUp", "ThreeFingerRight", "ThreeFingerDown",
                "FourFingerLeft", "FourFingerUp", "FourFingerRight", "FourFingerDown",
                "CustomThreeFingerTap", "CustomFourFingerTap"
            })
            {
                Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", key, out var val, out _));
                Assert.Equal(0, val);
            }

            // Restore and verify notifier flushes all 14 IDs again and restores exact original/absent values
            guard.RestoreAllRestrictions(refreshShell: true);
            Assert.Equal(4, notifier.Calls.Count);
            Assert.Equal(WindowsSystemStateGuard.PrecisionTouchPadSettingIds, notifier.Calls[3]);

            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", out var r3, out _));
            Assert.Equal(2, r3);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerSlideEnabled", out var r4, out _));
            Assert.Equal(1, r4);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerTapEnabled", out var rt3, out _));
            Assert.Equal(1, rt3);
            Assert.True(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerTapEnabled", out var rt4, out _));
            Assert.Equal(2, rt4);

            // Originally absent Windows 11 custom keys must be cleanly deleted on restore
            Assert.False(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerLeft", out _, out _));
            Assert.False(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerUp", out _, out _));
            Assert.False(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "CustomThreeFingerTap", out _, out _));
            Assert.False(reg.TryGetValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "CustomFourFingerTap", out _, out _));
        }
        finally
        {
            if (System.IO.File.Exists(backupFile))
            {
                try { System.IO.File.Delete(backupFile); } catch { }
            }
        }
    }

    [Fact]
    public void DedicatedKeyboardHookThread_InstallsEnsuresAndUninstallsCleanly()
    {
        if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            return;

        var orig3 = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", null);
        var orig4 = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerSlideEnabled", null);

        using var hook = new KeyboardHookManager();
        try
        {
            hook.InstallHook();
            Assert.True(hook.IsHookInstalled, "Dedicated WH_KEYBOARD_LL thread must install hook cleanly.");

            hook.EnsureHookInstalled();
            hook.ResetModifierTracking();
            Assert.True(hook.IsHookInstalled);

            // While active, touchpad values must be locked to 0
            Assert.Equal(0, Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", null));
            Assert.Equal(0, Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerSlideEnabled", null));
        }
        finally
        {
            hook.UninstallHook(restoreSystemSettings: true, refreshShell: false);
        }

        Assert.False(hook.IsHookInstalled, "Hook must be cleanly uninstalled and dedicated thread terminated.");

        // Original touchpad registry values must be restored identically
        Assert.Equal(orig3, Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "ThreeFingerSlideEnabled", null));
        Assert.Equal(orig4, Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "FourFingerSlideEnabled", null));
    }

    private sealed class RecordingShellSettingsNotifier : IShellSettingsNotifier
    {
        public System.Collections.Generic.List<uint[]> Calls { get; } = new();

        public bool NotifyTouchpadSettingsChanged(System.Collections.Generic.IReadOnlyList<uint> settingIds)
        {
            Calls.Add(settingIds.ToArray());
            return true;
        }
    }

    private sealed class InMemorySystemRegistryAccessor : ISystemRegistryAccessor
    {
        private readonly System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, (object Value, Microsoft.Win32.RegistryValueKind Kind)>> _store =
            new(System.StringComparer.OrdinalIgnoreCase);

        private static string KeyPath(string hive, string subKey) => $"{hive.ToUpperInvariant()}\\{subKey.TrimEnd('\\')}";

        public bool SubKeyExists(string hive, string subKey)
        {
            string target = KeyPath(hive, subKey);
            return _store.ContainsKey(target) || _store.Keys.Any(k => k.StartsWith(target + "\\", System.StringComparison.OrdinalIgnoreCase));
        }

        public bool TryGetValue(string hive, string subKey, string valueName, out object? value, out Microsoft.Win32.RegistryValueKind kind)
        {
            value = null;
            kind = Microsoft.Win32.RegistryValueKind.Unknown;
            if (_store.TryGetValue(KeyPath(hive, subKey), out var vals) && vals.TryGetValue(valueName, out var entry))
            {
                value = entry.Value;
                kind = entry.Kind;
                return true;
            }
            return false;
        }

        public void SetValue(string hive, string subKey, string valueName, object value, Microsoft.Win32.RegistryValueKind kind)
        {
            string key = KeyPath(hive, subKey);
            if (!_store.TryGetValue(key, out var vals))
            {
                vals = new System.Collections.Generic.Dictionary<string, (object, Microsoft.Win32.RegistryValueKind)>(System.StringComparer.OrdinalIgnoreCase);
                _store[key] = vals;
            }
            vals[valueName] = (value, kind);
        }

        public void DeleteValue(string hive, string subKey, string valueName)
        {
            if (_store.TryGetValue(KeyPath(hive, subKey), out var vals))
            {
                vals.Remove(valueName);
            }
        }

        public void DeleteSubKeyTree(string hive, string subKey)
        {
            string target = KeyPath(hive, subKey);
            var toRemove = _store.Keys
                .Where(k => string.Equals(k, target, System.StringComparison.OrdinalIgnoreCase) ||
                            k.StartsWith(target + "\\", System.StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var k in toRemove) _store.Remove(k);
        }

        public bool IsSubKeyEmpty(string hive, string subKey)
        {
            string target = KeyPath(hive, subKey);
            bool hasValues = _store.TryGetValue(target, out var vals) && vals.Count > 0;
            bool hasChildren = _store.Keys.Any(k => k.StartsWith(target + "\\", System.StringComparison.OrdinalIgnoreCase));
            return !hasValues && !hasChildren;
        }
    }
}

