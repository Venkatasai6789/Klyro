using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Klyro.Core.Authentication;
using Klyro.Core.Persistence;
using Klyro.Core.Security;

namespace Klyro_App;

public sealed class ExternalFocusLostEventArgs : EventArgs
{
    public string ProcessName { get; init; } = "Unknown";
    public string WindowTitle { get; init; } = string.Empty;
    public int ProcessId { get; init; }
}

/// <summary>
/// The application window hosting Klyro in locked full-screen or startup presentation mode.
/// </summary>
public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool SetWindowText(IntPtr hWnd, string lpString);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_MONITOR = 0x00000001;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    public static MainWindow? CurrentInstance { get; private set; }
    public IntPtr WindowHandle { get; private set; }
    public bool IsCaptureShieldEnabled { get; private set; }
    /// <summary>
    /// Allows temporary deactivation/minimizing ONLY during pre-exam LaunchPage actions
    /// (e.g., "Minimize to Save Work" or Windows UAC elevation prompt). Ignored during active exams.
    /// </summary>
    public bool AllowPreExamBackgrounding { get; set; }

    public event EventHandler<WindowActivatedEventArgs>? WindowActivated;
    public event EventHandler<ExternalFocusLostEventArgs>? ExternalFocusLost;

    private readonly OnboardingStateStore _onboardingStore = new();
    private readonly KeyboardHookManager _keyboardHook = new();
    private readonly TouchpadGestureGuard _touchpadGestureGuard = new();
    private int _locksReleased;
    private int _remoteExitInProgress;
    private bool _isFirstRun;
    private bool _isFullScreenConfigured;

    public KeyboardHookManager KeyboardHook => _keyboardHook;

    public void ReleaseSecurityLocksForExit()
    {
        if (System.Threading.Interlocked.Exchange(ref _locksReleased, 1) == 1)
        {
            return;
        }

        try { SetCaptureShield(false); } catch { }
        try { _keyboardHook.EnforceSyntheticInputGuard = false; } catch { }
        try { _touchpadGestureGuard.Disable(restoreRegistryAndShell: false); } catch { }
        try { _keyboardHook.UninstallHook(restoreSystemSettings: false, refreshShell: false); } catch { }
        try { WindowsSystemStateGuard.Default.RestoreAllRestrictions(refreshShell: true); } catch { }
    }

    public MainWindow()
    {
        CurrentInstance = this;
        InitializeComponent();
        KlyroThemeManager.AttachWindow(this, WindowRootGrid);
        Title = Program.WindowTitle;

        // Install global low-level keyboard hook immediately on application boot
        _keyboardHook.InstallHook();

        // Wire global keyboard hook events for exit requests and emergency invigilator breakout
        _keyboardHook.ExitRequested += (s, e) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (RootFrame.Content is MainPage mainPage)
                {
                    mainPage.PromptForExitPin();
                }
                else
                {
                    ReleaseSecurityLocksForExit();
                    App.ExitCompletely();
                }
            });
        };

        _keyboardHook.EmergencyForceExitRequested += (s, e) =>
        {
            string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
            try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [MainWindow] Low-level emergency override shortcut triggered (Ctrl+Alt+Shift+F12/Q). Terminating immediately...\n"); } catch { }
            ReleaseSecurityLocksForExit();
            App.ExitCompletely();
        };

        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WindowHandle = hWnd;
            if (hWnd != IntPtr.Zero)
            {
                SetWindowText(hWnd, Program.WindowTitle);
                _touchpadGestureGuard.Enable(hWnd);
            }
            else
            {
                _touchpadGestureGuard.Enable();
            }
        }
        catch { }

        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }
        catch { }

        // Check if this is the first-run onboarding experience (supports --first-run, --onboarding, --screen1, --screen2, --welcome, --screen3 CLI flags)
        bool forceFirstRun = Environment.GetCommandLineArgs().Any(a => 
            a.Equals("--first-run", StringComparison.OrdinalIgnoreCase) || 
            a.Equals("--onboarding", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--screen1", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--screen2", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--welcome", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--screen3", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--account-setup", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--screen4", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--account-connected", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--screen5", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--preflight-prepare", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--screen-cleanup", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--screen6", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--preflight-checking", StringComparison.OrdinalIgnoreCase));
        _isFirstRun = forceFirstRun || !_onboardingStore.IsFirstRunCompleted();

        // Enforce mode upon window activation
        Activated += MainWindow_Activated;

        // Intercept closing attempts to require Invigilator PIN authorization during active exams
        AppWindow.Closing += AppWindow_Closing;
        AppWindow.Destroying += (s, e) => { ReleaseSecurityLocksForExit(); App.ExitCompletely(); };
        Closed += (s, e) =>
        {
            FirebaseAuthSessionService.Shared.RemoteExitRequested -= OnRemoteExitRequested;
            ReleaseSecurityLocksForExit();
            App.ExitCompletely();
        };

        // Subscribe to real-time remote exit commands issued by Super Admin / Faculty Admin in Klyro Admin
        FirebaseAuthSessionService.Shared.RemoteExitRequested += OnRemoteExitRequested;

        // Always boot through LaunchPage (Screen 1 Startup & Diagnostic Pipeline) for both new and existing users.
        // Returning candidates execute preflight verification before entering the exam view.
        try
        {
            ConfigureStartupWindowLayout();
            RootFrame.Navigate(typeof(LaunchPage));
        }
        catch (Exception ex)
        {
            string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
            try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [MainWindow Navigation Exception] {ex}\n"); } catch { }
        }
    }

    private void ConfigureStartupWindowLayout()
    {
        string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
        try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [MainWindow] ConfigureStartupWindowLayout starting...\n"); } catch { }

        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op)
            {
                op.IsResizable = true;
                op.IsMinimizable = false;
                op.IsMaximizable = false;
                op.SetBorderAndTitleBar(true, false); // Border enabled, system titlebar disabled — no window chrome controls
                try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [MainWindow] OverlappedPresenter configured.\n"); } catch { }
            }

            // Size window to optional --window-size WxH override, or default 1536 x 1024 / optimal display proportion
            var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            if (displayArea != null)
            {
                int targetWidth = Math.Min(1536, (int)(displayArea.WorkArea.Width * 0.95));
                int targetHeight = Math.Min(1024, (int)(displayArea.WorkArea.Height * 0.95));

                var args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i].Equals("--window-size", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = args[i + 1].Split('x', 'X');
                        if (parts.Length == 2 &&
                            int.TryParse(parts[0], out int customW) &&
                            int.TryParse(parts[1], out int customH) &&
                            customW >= 480 && customH >= 480)
                        {
                            targetWidth = Math.Min(customW, displayArea.WorkArea.Width);
                            targetHeight = Math.Min(customH, displayArea.WorkArea.Height);
                        }
                        break;
                    }
                }

                int posX = Math.Max(0, (displayArea.WorkArea.Width - targetWidth) / 2);
                int posY = Math.Max(0, (displayArea.WorkArea.Height - targetHeight) / 2);

                AppWindow.Resize(new SizeInt32(targetWidth, targetHeight));
                AppWindow.Move(new PointInt32(posX, posY));
                try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [MainWindow] Window resized to {targetWidth}x{targetHeight} at ({posX},{posY}).\n"); } catch { }
            }
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [MainWindow ConfigureStartupWindowLayout Exception] {ex}\n"); } catch { }
        }
    }

    public void MinimizeWindow()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op && op.IsMinimizable)
            {
                op.Minimize();
            }
            else
            {
                var hWnd = WindowHandle != IntPtr.Zero ? WindowHandle : WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (hWnd != IntPtr.Zero)
                {
                    ShowWindow(hWnd, SW_MINIMIZE);
                }
            }
        }
        catch { }
    }

    public bool ToggleMaximizeRestoreWindow()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op)
            {
                if (op.State == OverlappedPresenterState.Maximized)
                {
                    op.Restore();
                    return false;
                }
                else
                {
                    op.Maximize();
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    public void ReassertBrowserInputLockdown()
    {
        try
        {
            _keyboardHook.EnsureHookInstalled();
            _keyboardHook.ResetModifierTracking();

            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _touchpadGestureGuard.EnsureEnforced(hWnd);
        }
        catch { }
    }

    /// <summary>
    /// Layer 2 Universal Content Shield: Instructs the Windows DWM compositor to render Klyro's
    /// exam window as solid black/invisible in all screen capture, screen recording, and remote
    /// desktop streams (vivo Office Kit, OBS, ShadowPlay, Meet, DXGI/WGC, custom scripts).
    /// </summary>
    public void SetCaptureShield(bool enabled)
    {
        try
        {
            var hWnd = WindowHandle != IntPtr.Zero ? WindowHandle : WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd == IntPtr.Zero) return;
            WindowHandle = hWnd;

            if (enabled)
            {
                bool ok = SetWindowDisplayAffinity(hWnd, WDA_EXCLUDEFROMCAPTURE);
                if (!ok)
                {
                    ok = SetWindowDisplayAffinity(hWnd, WDA_MONITOR);
                }
                IsCaptureShieldEnabled = ok;
            }
            else
            {
                SetWindowDisplayAffinity(hWnd, WDA_NONE);
                IsCaptureShieldEnabled = false;
            }
        }
        catch
        {
            IsCaptureShieldEnabled = false;
        }
    }

    public void NavigateToAssessmentView()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            try
            {
                RootFrame.Navigate(typeof(MainPage));
                _isFullScreenConfigured = false;
                ConfigureFullScreenExamMode();
                ReassertBrowserInputLockdown();
                SetCaptureShield(true);
            }
            catch (Exception ex)
            {
                string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
                try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [NavigateToAssessmentView Exception] {ex}\n"); } catch { }
            }
        });
    }

    public void NavigateToLaunchPage()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            try
            {
                _isFullScreenConfigured = false;
                SetCaptureShield(false);
                _keyboardHook.EnforceSyntheticInputGuard = false;
                try
                {
                    if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
                    {
                        AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                    }
                }
                catch { }

                ConfigureStartupWindowLayout();
                RootFrame.Navigate(typeof(LaunchPage));
            }
            catch (Exception ex)
            {
                string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
                try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [NavigateToLaunchPage Exception] {ex}\n"); } catch { }
            }
        });
    }

    private void ConfigureFullScreenExamMode()
    {
        try
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        catch
        {
            try
            {
                var presenter = OverlappedPresenter.CreateForToolWindow();
                presenter.Maximize();
                AppWindow.SetPresenter(presenter);
            }
            catch { }
        }
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        try
        {
            WindowActivated?.Invoke(this, args);
        }
        catch { }

        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            // During an active exam, inspect whether an external non-Klyro app stole foreground
            // and raise ExternalFocusLost BEFORE restoring focus so silent proof captures the offending app.
            bool captureBriefExternalWindow = false;
            if (RootFrame.Content is MainPage activeMainPage && !activeMainPage.IsAuthorizedToExit)
            {
                var externalInfo = TryInspectExternalForegroundWindow();
                if (externalInfo != null)
                {
                    captureBriefExternalWindow = true;
                    try { ExternalFocusLost?.Invoke(this, externalInfo); } catch { }
                }
            }

            // Allow intentional pre-exam minimizing ("Minimize to Save Work") or UAC consent prompt on LaunchPage only
            if (RootFrame.Content is not MainPage && AllowPreExamBackgrounding)
            {
                return;
            }

            // Security lockdown: prevent backgrounding or minimizing caused by gestures or external prompts
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, async () =>
            {
                try
                {
                    if (captureBriefExternalWindow)
                    {
                        // Give off-thread BitBlt (~35ms) a brief 120ms window to capture the offending external window
                        // cleanly before Klyro reclaims locked fullscreen focus.
                        await Task.Delay(120);
                    }

                    var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                    if (hWnd != IntPtr.Zero)
                    {
                        ShowWindow(hWnd, SW_RESTORE);
                        BringWindowToTop(hWnd);
                        SetForegroundWindow(hWnd);
                        if (RootFrame.Content is MainPage)
                        {
                            ConfigureFullScreenExamMode();
                        }
                    }
                }
                catch { }
            });
        }
        else
        {
            AllowPreExamBackgrounding = false;
            _keyboardHook.ResetModifierTracking();
            if (RootFrame.Content is MainPage && !_isFullScreenConfigured)
            {
                _isFullScreenConfigured = true;

                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    ConfigureFullScreenExamMode();
                });
            }
        }
    }

    private static ExternalFocusLostEventArgs? TryInspectExternalForegroundWindow()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return null;

            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return null;

            string procName = "ExternalApp";
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch { }

            var sb = new StringBuilder(256);
            int len = GetWindowText(fg, sb, sb.Capacity);
            string title = len > 0 ? sb.ToString().Trim() : string.Empty;

            // Ignore benign Windows system/WebView2 child helpers
            if (procName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) ||
                procName.Equals("Klyro.App", StringComparison.OrdinalIgnoreCase) ||
                procName.Equals("LockApp", StringComparison.OrdinalIgnoreCase) ||
                (procName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(title)))
            {
                return null;
            }

            return new ExternalFocusLostEventArgs
            {
                ProcessName = procName,
                WindowTitle = title,
                ProcessId = (int)pid
            };
        }
        catch
        {
            return null;
        }
    }

    private void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
        try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] AppWindow_Closing triggered. Content: {RootFrame.Content?.GetType().Name}\n"); } catch { }

        if (RootFrame.Content is MainPage mainPage)
        {
            if (!mainPage.IsAuthorizedToExit)
            {
                args.Cancel = true;
                mainPage.PromptForExitPin();
                return;
            }
        }
        else
        {
            // On startup/onboarding screens, clean exit is permitted without PIN lock
            ReleaseSecurityLocksForExit();
            App.ExitCompletely();
            return;
        }

        // When authorized to exit, ensure settings are restored and entire process terminates cleanly
        ReleaseSecurityLocksForExit();
        App.ExitCompletely();
    }

    private void OnRemoteExitRequested(object? sender, RemoteExitCommandEventArgs e)
    {
        if (Interlocked.Exchange(ref _remoteExitInProgress, 1) == 1)
        {
            return;
        }

        int delaySeconds = Math.Clamp(e.DelaySeconds, 0, 15);
        string reason = string.IsNullOrWhiteSpace(e.Reason)
            ? "Ended remotely by examination administrator."
            : e.Reason.Trim();

        try
        {
            string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
            File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [MainWindow] Remote EXIT command received ({e.CommandId}) by {e.IssuedBy}: {reason}. Exiting in {delaySeconds}s.\n");
        }
        catch { }

        // Hard fail-safe background thread in case UI thread is blocked during countdown
        var failsafe = new Thread(() =>
        {
            try { Thread.Sleep(TimeSpan.FromSeconds(delaySeconds + 3)); } catch { }
            try { ReleaseSecurityLocksForExit(); } catch { }
            try { App.ExitCompletely(); } catch { }
        })
        {
            IsBackground = true,
            Name = "Klyro_RemoteExit_Failsafe"
        };
        failsafe.Start();

        bool enqueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, async () =>
        {
            try
            {
                RemoteExitReasonText.Text = reason;
                RemoteExitCountdownText.Text = delaySeconds > 0
                    ? $"Closing Klyro in {delaySeconds}s\u2026"
                    : "Closing Klyro now\u2026";
                RemoteExitOverlay.Visibility = Visibility.Visible;

                if (RootFrame.Content is MainPage activeMainPage)
                {
                    activeMainPage.PrepareForRemoteExit();
                }

                for (int remaining = delaySeconds; remaining > 0; remaining--)
                {
                    RemoteExitCountdownText.Text = $"Closing Klyro in {remaining}s\u2026";
                    await Task.Delay(1000);
                }

                RemoteExitCountdownText.Text = "Closing Klyro now\u2026";
            }
            catch { }
            finally
            {
                ReleaseSecurityLocksForExit();
                App.ExitCompletely();
            }
        });

        if (!enqueued)
        {
            ReleaseSecurityLocksForExit();
            App.ExitCompletely();
        }
    }
}
