using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Klyro_App;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private static App? _instance;
    private Window? _window;
    private static int _isExiting;
    
    /// <summary>
    /// Initializes the singleton application object.  This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
        _instance = this;
        InitializeComponent();
        KlyroThemeManager.Initialize();

        // Prevent WinUI from calling RoFailFastWithErrorContext on internal XAML errors
        // This is the primary defense against 0xc000027b (STATUS_STOWED_EXCEPTION) crashes
        try { DebugSettings.FailFastOnErrors = false; } catch { }

        UnhandledException += (sender, e) =>
        {
            // ALWAYS mark handled first to guarantee WinRT fail-fast stowed exception (0xc000027b) is prevented
            e.Handled = true;

            try
            {
                var baseDir = System.AppContext.BaseDirectory;
                var crashFile = System.IO.Path.Combine(baseDir, "crash.log");
                var bootLog = System.IO.Path.Combine(baseDir, "boot.log");
                var msg = $"[{DateTime.UtcNow:O}] [WinUI UnhandledException] Message: {e.Message}\nException: {e.Exception}\nStackTrace: {e.Exception?.StackTrace}\n";
                System.IO.File.AppendAllText(crashFile, msg);
                System.IO.File.AppendAllText(bootLog, msg);
            }
            catch { }
        };
    }

    /// <summary>
    /// Brings the active MainWindow to the foreground when a secondary launch is detected.
    /// If the window is null or destroyed (zombie state), terminates this process so the new instance launches fresh.
    /// </summary>
    public static void BringToFront()
    {
        var win = _instance?._window;
        if (win == null)
        {
            // Headless zombie state: exit immediately so new instance can take over
            ExitCompletely();
            return;
        }

        win.DispatcherQueue?.TryEnqueue(() =>
        {
            try
            {
                win.Activate();
                var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(win);
                if (hWnd != IntPtr.Zero && Program.IsWindowHandleVisible(hWnd))
                {
                    Program.RestoreAndActivateWindow(hWnd);
                    Program.SignalActivationAcknowledged();
                }
                else
                {
                    // Window handle is invalid/closed — exit zombie
                    ExitCompletely();
                }
            }
            catch
            {
                ExitCompletely();
            }
        });
    }

    /// <summary>
    /// Cleanly restores all system lockdown settings and terminates the application process.
    /// Prevents premature Process.Kill() before registry, touchpad, and shell restoration completes.
    /// </summary>
    public static void ExitCompletely()
    {
        if (System.Threading.Interlocked.Exchange(ref _isExiting, 1) == 1)
        {
            return;
        }

        try
        {
            var bootLog = System.IO.Path.Combine(System.AppContext.BaseDirectory, "boot.log");
            System.IO.File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [App.ExitCompletely] Restoring system settings and exiting cleanly.\n");
        }
        catch { }

        // Immediately disarm exam evidence capture (wipes any volatile RAM retry queue)
        try
        {
            Klyro.Core.Authentication.FirebaseIncidentEvidenceService.Shared.SetExamCaptureArmed(false);
        }
        catch { }

        // Immediately stop background Firebase token refresh (3-hour guard) and mark active RTDB session Exited
        try
        {
            Klyro.Core.Authentication.FirebaseAuthSessionService.Shared.ShutdownAndEndSessionSync(TimeSpan.FromMilliseconds(2200));
        }
        catch { }

        // Synchronously release keyboard/touchpad hooks and restore ALL Windows settings BEFORE closing or scheduling kill
        try
        {
            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.ReleaseSecurityLocksForExit();
            }
            else
            {
                Klyro.Core.Security.WindowsSystemStateGuard.Default.RestoreAllRestrictions(refreshShell: true);
            }
        }
        catch { }

        try { _instance?._window?.Close(); } catch { }
        try { Application.Current?.Exit(); } catch { }

        // Start safety terminator only AFTER synchronous restoration has completed
        var terminator = new System.Threading.Thread(() =>
        {
            try { System.Threading.Thread.Sleep(1500); } catch { }
            try { Environment.Exit(0); } catch { }
            try { System.Diagnostics.Process.GetCurrentProcess().Kill(); } catch { }
        })
        {
            IsBackground = true,
            Name = "Klyro_Process_Terminator"
        };
        terminator.Start();
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        string bootLog = System.IO.Path.Combine(System.AppContext.BaseDirectory, "boot.log");
        try
        {
            System.IO.File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] OnLaunched: Creating MainWindow...\n");
            _window = new MainWindow();
            System.IO.File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] OnLaunched: Activating MainWindow...\n");
            _window.Activate();
            System.IO.File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] OnLaunched: MainWindow activated successfully.\n");
        }
        catch (Exception ex)
        {
            try
            {
                var crashFile = System.IO.Path.Combine(System.AppContext.BaseDirectory, "crash.log");
                System.IO.File.AppendAllText(crashFile, $"[{DateTime.UtcNow:O}] [OnLaunched Exception] {ex}\n");
                System.IO.File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [OnLaunched Exception] {ex}\n");
            }
            catch { }
            // Do NOT rethrow; rethrowing causes immediate process termination
        }
    }
}
