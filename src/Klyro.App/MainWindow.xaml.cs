using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Klyro.Core.Persistence;
using Klyro.Core.Security;

namespace Klyro_App;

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

    public static MainWindow? CurrentInstance { get; private set; }

    public event EventHandler<WindowActivatedEventArgs>? WindowActivated;

    private readonly OnboardingStateStore _onboardingStore = new();
    private readonly KeyboardHookManager _keyboardHook = new();
    private readonly TouchpadGestureGuard _touchpadGestureGuard = new();
    private int _locksReleased;
    private bool _isFirstRun;
    private bool _isFullScreenConfigured;

    public KeyboardHookManager KeyboardHook => _keyboardHook;

    /// <summary>
    /// Temporarily permits window deactivation while LaunchPage is awaiting an external-browser
    /// Google OAuth 2.0 callback. Ignored whenever MainPage (exam mode) is active.
    /// </summary>
    public bool AllowExternalAuthDeactivation { get; set; }

    public void ReleaseSecurityLocksForExit()
    {
        if (System.Threading.Interlocked.Exchange(ref _locksReleased, 1) == 1)
        {
            return;
        }

        try { _touchpadGestureGuard.Disable(restoreRegistryAndShell: false); } catch { }
        try { _keyboardHook.UninstallHook(restoreSystemSettings: false, refreshShell: false); } catch { }
        try { WindowsSystemStateGuard.Default.RestoreAllRestrictions(refreshShell: true); } catch { }
    }

    public MainWindow()
    {
        CurrentInstance = this;
        InitializeComponent();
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
            a.Equals("--screen6", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--preflight-checking", StringComparison.OrdinalIgnoreCase));
        _isFirstRun = forceFirstRun || !_onboardingStore.IsFirstRunCompleted();

        // Enforce mode upon window activation
        Activated += MainWindow_Activated;

        // Intercept closing attempts to require Invigilator PIN authorization during active exams
        AppWindow.Closing += AppWindow_Closing;
        AppWindow.Destroying += (s, e) => { ReleaseSecurityLocksForExit(); App.ExitCompletely(); };
        Closed += (s, e) => { ReleaseSecurityLocksForExit(); App.ExitCompletely(); };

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
            if (AppWindow.Presenter is OverlappedPresenter op)
            {
                op.Minimize();
            }
            else
            {
                var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                ShowWindow(hWnd, SW_MINIMIZE);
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

    public void NavigateToAssessmentView()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            try
            {
                AllowExternalAuthDeactivation = false;
                RootFrame.Navigate(typeof(MainPage));
                _isFullScreenConfigured = false;
                ConfigureFullScreenExamMode();
                ReassertBrowserInputLockdown();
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
                AllowExternalAuthDeactivation = false;
                _isFullScreenConfigured = false;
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
            // Permit external browser focus exclusively during LaunchPage OAuth sign-in
            if (AllowExternalAuthDeactivation && RootFrame.Content is LaunchPage)
            {
                return;
            }

            // Security lockdown: prevent backgrounding or minimizing caused by gestures or external prompts
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
            {
                try
                {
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
}
