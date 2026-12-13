using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Klyro.Installer.Models;
using Klyro.Installer.Services;

namespace Klyro.Installer;

public partial class App : Application
{
    private static Mutex? _singleInstanceMutex;

    public static void ReleaseSingleInstanceForElevation()
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch { }
        try
        {
            _singleInstanceMutex?.Dispose();
        }
        catch { }
        _singleInstanceMutex = null;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = e.Args;
        bool isSilent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
                                      a.Equals("-s", StringComparison.OrdinalIgnoreCase) ||
                                      a.Equals("/s", StringComparison.OrdinalIgnoreCase) ||
                                      a.Equals("/silent", StringComparison.OrdinalIgnoreCase));

        bool isUninstall = args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) ||
                                         a.Equals("--uninstall-silent", StringComparison.OrdinalIgnoreCase));
        bool isUninstallSilent = args.Any(a => a.Equals("--uninstall-silent", StringComparison.OrdinalIgnoreCase));
        bool isElevationHandoff = args.Any(a => a.Equals("--elevated-handoff", StringComparison.OrdinalIgnoreCase));

        // 1. OS compatibility pre-check (Windows 10+ 64-bit)
        var (supported, compatReason) = InstallerEngine.CheckSystemCompatibility();
        if (!supported)
        {
            if (!isSilent && !isUninstallSilent)
            {
                MessageBox.Show(compatReason ?? "Unsupported operating system.",
                    InstallerEngine.SetupWindowTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            Shutdown(1);
            return;
        }

        // 2. Single-instance lock (matching Antigravity's CreateMutex / ERROR_ALREADY_EXISTS pattern)
        if (!InstallerEngine.TryAcquireSingleInstance(out _singleInstanceMutex, isElevationHandoff ? 2000 : 0))
        {
            InstallerEngine.BringExistingSetupToFront();
            if (!isSilent && !isUninstallSilent)
            {
                MessageBox.Show(
                    "Another Klyro Setup instance is already open.\n\nOnly one installer can run at a time. Please use the existing Setup window.",
                    InstallerEngine.SetupWindowTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown(0);
            return;
        }

        // 3. Uninstall mode
        if (isUninstall)
        {
            bool allUsers = args.Any(a => a.Equals("--allusers", StringComparison.OrdinalIgnoreCase) ||
                                          a.Equals("/allusers", StringComparison.OrdinalIgnoreCase));
            string dir = InstallOptions.GetDefaultDirectory(allUsers ? InstallationScope.AllUsers : InstallationScope.CurrentUser);
            foreach (var arg in args)
            {
                if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                {
                    dir = arg.Substring(6).Trim('"', '\'');
                }
            }

            if (!isUninstallSilent)
            {
                var confirm = MessageBox.Show(
                    $"Are you sure you want to uninstall Klyro Secure Assessment Browser from:\n\n{dir}",
                    "Uninstall Klyro",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (confirm != MessageBoxResult.Yes)
                {
                    Shutdown(0);
                    return;
                }
            }

            var engine = new InstallerEngine();
            bool ok = await engine.UninstallAsync(dir, allUsers);
            if (!isUninstallSilent && ok)
            {
                MessageBox.Show("Klyro Secure Assessment Browser has been successfully uninstalled.",
                    "Uninstall Complete",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown(ok ? 0 : 1);
            return;
        }

        // 4. Silent installation mode
        if (isSilent)
        {
            bool allUsers = args.Any(a => a.Equals("--allusers", StringComparison.OrdinalIgnoreCase) ||
                                          a.Equals("/allusers", StringComparison.OrdinalIgnoreCase));
            bool currentUser = args.Any(a => a.Equals("--currentuser", StringComparison.OrdinalIgnoreCase) ||
                                             a.Equals("/currentuser", StringComparison.OrdinalIgnoreCase));

            var scope = allUsers ? InstallationScope.AllUsers
                : currentUser ? InstallationScope.CurrentUser
                : (InstallerEngine.CheckIsAdministrator() ? InstallationScope.AllUsers : InstallationScope.CurrentUser);

            var options = new InstallOptions
            {
                TermsAccepted = true,
                IsSilent = true,
                Scope = scope,
                InstallDirectory = InstallOptions.GetDefaultDirectory(scope),
                ShortcutChoice = ShortcutPlacement.DesktopAndStartMenu,
                LaunchAfterInstall = args.Any(a => a.Equals("--force-run", StringComparison.OrdinalIgnoreCase))
            };

            foreach (var arg in args)
            {
                if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                {
                    options.InstallDirectory = arg.Substring(6).Trim('"', '\'');
                }
                else if (arg.Equals("--no-shortcuts", StringComparison.OrdinalIgnoreCase))
                {
                    options.ShortcutChoice = ShortcutPlacement.None;
                }
                else if (arg.Equals("--no-desktop-shortcut", StringComparison.OrdinalIgnoreCase))
                {
                    options.ShortcutChoice = ShortcutPlacement.StartMenuOnly;
                }
            }

            var engine = new InstallerEngine();
            bool ok = await engine.InstallAsync(options);

            if (ok && options.LaunchAfterInstall)
            {
                string exe = Path.Combine(options.InstallDirectory, "Klyro.App.exe");
                if (File.Exists(exe))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(exe)
                        {
                            WorkingDirectory = options.InstallDirectory,
                            UseShellExecute = true
                        });
                    }
                    catch { }
                }
            }

            Shutdown(ok ? 0 : 1);
            return;
        }

        // 5. GUI mode: resume at Step 2 if returning from UAC elevation
        int initialStep = args.Any(a => a.Equals("--step=2", StringComparison.OrdinalIgnoreCase)) ? 2 : 1;
        bool termsAccepted = args.Any(a => a.Equals("--terms-accepted", StringComparison.OrdinalIgnoreCase));
        bool preferAllUsers = args.Any(a => a.Equals("--allusers", StringComparison.OrdinalIgnoreCase) ||
                                            a.Equals("/allusers", StringComparison.OrdinalIgnoreCase));

        var mainWindow = new MainWindow(initialStep, termsAccepted, preferAllUsers);
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSingleInstanceForElevation();
        base.OnExit(e);
    }
}
