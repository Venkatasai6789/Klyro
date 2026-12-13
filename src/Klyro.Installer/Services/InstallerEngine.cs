using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Installer.Models;
using Microsoft.Win32;

namespace Klyro.Installer.Services;

public class InstallerEngine
{
    public const string SingleInstanceMutexName = @"Local\Klyro_Setup_SingleInstance_Mutex";
    public const string SetupWindowTitle = "Klyro Secure Assessment Browser Setup";
    public const string UninstallRegistryKeyName = "KlyroSecureAssessmentBrowser";
    private const string UninstallRegistrySubPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + UninstallRegistryKeyName;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteFile(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    private const int SW_RESTORE = 9;
    private const int SW_SHOW = 5;

    public event Action<int, string>? ProgressChanged;

    /// <summary>
    /// Checks whether the current process is running with elevated Administrator privileges.
    /// </summary>
    public static bool CheckIsAdministrator()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Checks minimum supported OS requirements (Windows 10+ 64-bit).
    /// </summary>
    public static (bool Supported, string? Reason) CheckSystemCompatibility()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return (false, "Klyro Setup requires Windows 10 or Windows 11.");
        }

        if (!Environment.Is64BitOperatingSystem)
        {
            return (false, "64-bit Windows (x64 or ARM64) is required to run Klyro Secure Assessment Browser.");
        }

        if (Environment.OSVersion.Version.Major < 10)
        {
            return (false, "Windows 10 or Windows 11 is required.");
        }

        return (true, null);
    }

    /// <summary>
    /// Acquires the installer single-instance mutex. If handoffWaitMs > 0 (during UAC elevation handoff),
    /// briefly waits for the non-elevated instance to release the mutex.
    /// </summary>
    public static bool TryAcquireSingleInstance(out Mutex? mutex, int handoffWaitMs = 0, string? mutexName = null)
    {
        mutex = null;
        try
        {
            var m = new Mutex(false, mutexName ?? SingleInstanceMutexName);
            bool acquired = false;
            try
            {
                acquired = m.WaitOne(handoffWaitMs, false);
            }
            catch (AbandonedMutexException)
            {
                // Previous instance crashed while holding mutex; safe to take ownership
                acquired = true;
            }

            if (acquired)
            {
                mutex = m;
                return true;
            }

            m.Dispose();
            return false;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Restores and brings an already-open Klyro Setup window to the foreground.
    /// </summary>
    public static void BringExistingSetupToFront()
    {
        try
        {
            IntPtr hWnd = FindWindow(null, SetupWindowTitle);
            if (hWnd == IntPtr.Zero)
            {
                var current = Process.GetCurrentProcess();
                foreach (var proc in Process.GetProcessesByName(current.ProcessName))
                {
                    try
                    {
                        if (proc.Id != current.Id && proc.MainWindowHandle != IntPtr.Zero)
                        {
                            hWnd = proc.MainWindowHandle;
                            break;
                        }
                    }
                    catch { }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }

            if (hWnd != IntPtr.Zero)
            {
                ShowWindow(hWnd, IsIconic(hWnd) ? SW_RESTORE : SW_SHOW);
                SetForegroundWindow(hWnd);
            }
        }
        catch { }
    }

    /// <summary>
    /// Checks if any Klyro.App instance is currently running.
    /// </summary>
    public static bool IsKlyroAppRunning()
    {
        try
        {
            var procs = Process.GetProcessesByName("Klyro.App");
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return any;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Reads any previous Klyro installation location from the Windows Uninstall registry.
    /// </summary>
    public static string? DetectExistingInstallDirectory(InstallationScope scope)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
        try
        {
            using var root = scope == InstallationScope.AllUsers ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(UninstallRegistrySubPath, writable: false);
            var loc = key?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(loc))
            {
                return loc.Trim();
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Attempts to restart the installer with elevated Administrator privileges using the Windows UAC prompt.
    /// </summary>
    public static bool TryElevate(string? arguments = null)
    {
        try
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe))
            {
                currentExe = Process.GetCurrentProcess().MainModule?.FileName;
            }

            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe))
            {
                return false;
            }

            var psi = new ProcessStartInfo(currentExe)
            {
                Verb = "runas",
                UseShellExecute = true,
                Arguments = arguments ?? string.Empty
            };

            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> InstallAsync(InstallOptions options, CancellationToken ct = default)
    {
        try
        {
            bool isAdmin = CheckIsAdministrator();
            options.IsAdministrator = isAdmin;

            // 1. Verify destination write permissions
            Report(5, "Verifying installation permissions...");
            string targetDir = options.InstallDirectory;

            bool canWrite = await Task.Run(() => TestDirectoryWriteAccess(targetDir), ct);
            if (!canWrite)
            {
                if (!isAdmin)
                {
                    Report(-1, $"Administrative privileges required to install to '{targetDir}'. Please click Elevate (UAC) or choose 'Current User'.");
                    return false;
                }

                Report(-1, $"Access to directory '{targetDir}' is restricted. Please select a valid target folder.");
                return false;
            }

            // 2. Stop any running Klyro instances cleanly
            Report(15, "Closing any running Klyro processes...");
            await Task.Run(() => StopKlyroProcesses(), ct);
            await Task.Delay(250, ct);

            // 3. Prepare destination directory
            Report(28, $"Preparing destination folder {targetDir}...");
            if (!Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            // 4. Deploy application payload
            Report(40, "Deploying application binaries and components...");
            bool payloadExtracted = await Task.Run(() => TryExtractPayload(targetDir), ct);

            if (!payloadExtracted)
            {
                Report(48, "Locating compiled application binaries...");
                string sourceDir = await Task.Run(() => ResolveSourceBinariesDirectory(), ct);
                Report(58, "Copying application binaries and assets...");
                await Task.Run(() => CopyDirectory(sourceDir, targetDir), ct);
            }

            // Copy config directory if available in repo and not already present
            string configSource = FindConfigSource();
            if (!string.IsNullOrEmpty(configSource) && Directory.Exists(configSource))
            {
                string targetConfig = Path.Combine(targetDir, "config");
                Directory.CreateDirectory(targetConfig);
                CopyDirectory(configSource, targetConfig);
            }

            // 5. Create standalone uninstaller binary & register in Windows Installed Apps
            Report(76, "Registering application and uninstaller...");
            await Task.Run(() =>
            {
                TryCopyUninstaller(targetDir);
                RegisterUninstallEntry(options);
            }, ct);

            // 6. Unblock files and configure ACL permissions
            Report(84, "Applying security policies and unblocking files...");
            await Task.Run(() =>
            {
                if (options.UnblockFiles)
                {
                    UnblockDirectoryFiles(targetDir);
                }

                if (options.GrantUserPermissions && isAdmin)
                {
                    GrantUsersAccess(targetDir);
                }
            }, ct);

            // 7. Create shortcuts based on user choice
            Report(92, "Creating shortcuts...");
            await Task.Run(() => ConfigureShortcuts(options), ct);

            // 8. Refresh Windows Explorer shell
            try
            {
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }

            Report(100, "Installation completed successfully!");
            return true;
        }
        catch (Exception ex)
        {
            Report(-1, $"Installation failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> UninstallAsync(string targetDir, bool isAllUsers, CancellationToken ct = default)
    {
        try
        {
            Report(10, "Stopping running Klyro instances...");
            await Task.Run(() => StopKlyroProcesses(), ct);

            Report(35, "Removing shortcuts...");
            await Task.Run(() => RemoveAllShortcuts(), ct);

            Report(55, "Removing Windows installation registration...");
            await Task.Run(() => UnregisterUninstallEntry(isAllUsers), ct);

            Report(80, $"Removing files from {targetDir}...");
            await Task.Run(() =>
            {
                if (!Directory.Exists(targetDir)) return;

                string? selfPath = Environment.ProcessPath;
                foreach (var file in Directory.GetFiles(targetDir, "*", SearchOption.AllDirectories))
                {
                    if (!string.IsNullOrEmpty(selfPath) &&
                        string.Equals(Path.GetFullPath(file), Path.GetFullPath(selfPath), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try { File.Delete(file); } catch { }
                }

                foreach (var dir in Directory.GetDirectories(targetDir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                {
                    try { Directory.Delete(dir, recursive: false); } catch { }
                }

                // Schedule self-cleanup if uninstaller was invoked from inside targetDir
                if (!string.IsNullOrEmpty(selfPath) &&
                    Path.GetFullPath(selfPath).StartsWith(Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = $"/C ping 127.0.0.1 -n 2 > nul & rmdir /S /Q \"{targetDir}\"",
                            CreateNoWindow = true,
                            UseShellExecute = false
                        });
                    }
                    catch { }
                }
                else
                {
                    try { Directory.Delete(targetDir, recursive: true); } catch { }
                }
            }, ct);

            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
            Report(100, "Klyro has been uninstalled.");
            return true;
        }
        catch (Exception ex)
        {
            Report(-1, $"Uninstall failed: {ex.Message}");
            return false;
        }
    }

    private void Report(int percent, string message)
    {
        ProgressChanged?.Invoke(percent, message);
    }

    private static bool TestDirectoryWriteAccess(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string testFile = Path.Combine(directory, $".klyro_write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(testFile, "test");
            File.Delete(testFile);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void StopKlyroProcesses()
    {
        var targetNames = new[] { "Klyro.App", "msedgewebview2" };
        foreach (var name in targetNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                foreach (var p in procs)
                {
                    try
                    {
                        p.Kill();
                        p.WaitForExit(1500);
                    }
                    catch { }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch { }
        }
    }

    private static void TryCopyUninstaller(string targetDir)
    {
        try
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe)) return;

            string uninstallerPath = Path.Combine(targetDir, "Uninstall Klyro.exe");
            if (!string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(uninstallerPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(currentExe, uninstallerPath, overwrite: true);
            }
        }
        catch { }
    }

    private static void RegisterUninstallEntry(InstallOptions options)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        try
        {
            string targetDir = Path.GetFullPath(options.InstallDirectory).TrimEnd('\\');
            string exePath = Path.Combine(targetDir, "Klyro.App.exe");
            string uninstallerPath = Path.Combine(targetDir, "Uninstall Klyro.exe");
            if (!File.Exists(uninstallerPath))
            {
                uninstallerPath = Environment.ProcessPath ?? exePath;
            }

            long totalBytes = 0;
            try
            {
                totalBytes = Directory.GetFiles(targetDir, "*", SearchOption.AllDirectories)
                    .Sum(f => new FileInfo(f).Length);
            }
            catch { }
            int estimatedKb = (int)Math.Max(1024, totalBytes / 1024);

            string scopeFlag = options.Scope == InstallationScope.AllUsers ? "--allusers" : "--currentuser";
            using var root = options.Scope == InstallationScope.AllUsers ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.CreateSubKey(UninstallRegistrySubPath);
            if (key == null) return;

            string version = InstallOptions.GetAppVersionString();
            key.SetValue("DisplayName", "Klyro Secure Assessment Browser", RegistryValueKind.String);
            key.SetValue("DisplayVersion", version, RegistryValueKind.String);
            key.SetValue("Publisher", "Klyro Project", RegistryValueKind.String);
            key.SetValue("DisplayIcon", $"{exePath},0", RegistryValueKind.String);
            key.SetValue("InstallLocation", targetDir, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall {scopeFlag} --dir=\"{targetDir}\"", RegistryValueKind.String);
            key.SetValue("QuietUninstallString", $"\"{uninstallerPath}\" --uninstall-silent {scopeFlag} --dir=\"{targetDir}\"", RegistryValueKind.String);
            key.SetValue("HelpLink", "https://github.com/Venkatasai6789/Klyro", RegistryValueKind.String);
            key.SetValue("URLInfoAbout", "https://github.com/Venkatasai6789/Klyro", RegistryValueKind.String);
            key.SetValue("EstimatedSize", estimatedKb, RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static void UnregisterUninstallEntry(bool isAllUsers)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        try
        {
            using var root = isAllUsers ? Registry.LocalMachine : Registry.CurrentUser;
            root.DeleteSubKeyTree(UninstallRegistrySubPath, throwOnMissingSubKey: false);
        }
        catch { }
    }

    private bool TryExtractPayload(string targetDir)
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            string[] resourceNames = assembly.GetManifestResourceNames();
            string? payloadResource = resourceNames.FirstOrDefault(r => r.EndsWith("app.payload.zip", StringComparison.OrdinalIgnoreCase));

            Stream? stream = null;
            if (!string.IsNullOrEmpty(payloadResource))
            {
                stream = assembly.GetManifestResourceStream(payloadResource);
            }

            if (stream == null)
            {
                string localZip = Path.Combine(AppContext.BaseDirectory, "app.payload.zip");
                if (File.Exists(localZip))
                {
                    stream = File.OpenRead(localZip);
                }
            }

            if (stream == null) return false;

            using (stream)
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                int total = archive.Entries.Count;
                int count = 0;

                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(Path.Combine(targetDir, entry.FullName));
                        continue;
                    }

                    string destPath = Path.Combine(targetDir, entry.FullName);
                    string? parentDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    entry.ExtractToFile(destPath, overwrite: true);
                    count++;

                    if (count % 20 == 0 || count == total)
                    {
                        int pct = 40 + (int)((count / (double)total) * 34);
                        Report(pct, $"Extracting {entry.Name} ({count}/{total})...");
                    }
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveSourceBinariesDirectory()
    {
        string baseDir = AppContext.BaseDirectory;

        var candidates = new[]
        {
            Path.Combine(baseDir, "publish"),
            Path.Combine(baseDir, @"..\..\..\..\artifacts\publish"),
            Path.Combine(baseDir, @"..\..\..\..\..\artifacts\publish"),
            Path.Combine(baseDir, @"..\..\artifacts\publish"),
            Path.Combine(baseDir, @"artifacts\publish"),
            Path.Combine(baseDir, @"..\..\..\src\Klyro.App\bin\x64\Release\net8.0-windows10.0.26100.0\win-x64"),
            Path.Combine(baseDir, @"..\..\..\src\Klyro.App\bin\x64\Debug\net8.0-windows10.0.26100.0\win-x64"),
            Path.Combine(baseDir, @"..\..\..\src\Klyro.App\bin\Debug\net8.0-windows10.0.26100.0\win-x64"),
            Path.Combine(baseDir, @"..\..\..\src\Klyro.App\bin\x86\Debug\net8.0-windows10.0.26100.0\win-x86"),
            @"C:\Klyro"
        };

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(candidate);
                if (Directory.Exists(full) && File.Exists(Path.Combine(full, "Klyro.App.exe")))
                {
                    return full;
                }
            }
            catch { }
        }

        string? repoRoot = FindRepoRoot(baseDir);
        if (repoRoot != null)
        {
            string projPath = Path.Combine(repoRoot, "src", "Klyro.App", "Klyro.App.csproj");
            string outputPublish = Path.Combine(repoRoot, "artifacts", "publish");

            if (File.Exists(projPath))
            {
                try
                {
                    Directory.CreateDirectory(outputPublish);
                    var psi = new ProcessStartInfo("dotnet", $"publish \"{projPath}\" -c Release -r win-x64 --self-contained true -o \"{outputPublish}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    var proc = Process.Start(psi);
                    proc?.WaitForExit(90000);

                    if (File.Exists(Path.Combine(outputPublish, "Klyro.App.exe")))
                    {
                        return outputPublish;
                    }
                }
                catch { }
            }
        }

        if (Directory.Exists(@"C:\Klyro") && File.Exists(@"C:\Klyro\Klyro.App.exe"))
        {
            return @"C:\Klyro";
        }

        throw new FileNotFoundException("Could not find compiled Klyro application binaries (Klyro.App.exe). Please build the solution first or ensure artifacts/publish exists.");
    }

    private static string? FindRepoRoot(string startDir)
    {
        var cur = new DirectoryInfo(startDir);
        while (cur != null)
        {
            if (File.Exists(Path.Combine(cur.FullName, "Klyro.sln")))
            {
                return cur.FullName;
            }
            cur = cur.Parent;
        }
        return null;
    }

    private static string FindConfigSource()
    {
        string baseDir = AppContext.BaseDirectory;
        string? repo = FindRepoRoot(baseDir);
        if (repo != null)
        {
            string cfg = Path.Combine(repo, "config");
            if (Directory.Exists(cfg)) return cfg;
        }
        return string.Empty;
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        if (string.Equals(Path.GetFullPath(sourceDir).TrimEnd('\\'), Path.GetFullPath(targetDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDir, dir);
            Directory.CreateDirectory(Path.Combine(targetDir, relative));
        }

        foreach (var file in Directory.GetFiles(sourceDir, "*.*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
            string relative = Path.GetRelativePath(sourceDir, file);
            string dest = Path.Combine(targetDir, relative);
            try
            {
                File.Copy(file, dest, true);
            }
            catch { }
        }
    }

    private static void UnblockDirectoryFiles(string directory)
    {
        try
        {
            var files = Directory.GetFiles(directory, "*.*", SearchOption.AllDirectories);
            foreach (var file in files)
            {
                try
                {
                    string ads = $"{file}:Zone.Identifier";
                    DeleteFile(ads);
                }
                catch { }
            }
        }
        catch { }
    }

    private static void GrantUsersAccess(string directory)
    {
        try
        {
            var dirInfo = new DirectoryInfo(directory);
            var sec = dirInfo.GetAccessControl();
            var usersGroup = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            sec.AddAccessRule(new FileSystemAccessRule(usersGroup, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            dirInfo.SetAccessControl(sec);
        }
        catch { }
    }

    private static void ConfigureShortcuts(InstallOptions options)
    {
        string exePath = Path.Combine(options.InstallDirectory, "Klyro.App.exe");
        string iconPath = Path.Combine(options.InstallDirectory, "Assets", "AppIcon.ico");

        string desktopFolder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string desktopLnk = Path.Combine(desktopFolder, "Klyro Secure Assessment Browser.lnk");

        string startMenuFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");
        string startLnk = Path.Combine(startMenuFolder, "Klyro Secure Assessment Browser.lnk");

        bool wantDesktop = options.ShortcutChoice == ShortcutPlacement.DesktopAndStartMenu || options.ShortcutChoice == ShortcutPlacement.DesktopOnly;
        bool wantStartMenu = options.ShortcutChoice == ShortcutPlacement.DesktopAndStartMenu || options.ShortcutChoice == ShortcutPlacement.StartMenuOnly;

        if (wantDesktop)
        {
            CreateShortcut(desktopLnk, exePath, options.InstallDirectory, iconPath, "Klyro - Secure Assessment Browser");
        }
        else
        {
            try { if (File.Exists(desktopLnk)) File.Delete(desktopLnk); } catch { }
        }

        if (wantStartMenu)
        {
            CreateShortcut(startLnk, exePath, options.InstallDirectory, iconPath, "Klyro - Secure Assessment Browser");
        }
        else
        {
            try { if (File.Exists(startLnk)) File.Delete(startLnk); } catch { }
        }
    }

    private static void RemoveAllShortcuts()
    {
        try
        {
            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Klyro Secure Assessment Browser.lnk");
            if (File.Exists(desktopLnk)) File.Delete(desktopLnk);
        }
        catch { }

        try
        {
            string startLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "Klyro Secure Assessment Browser.lnk");
            if (File.Exists(startLnk)) File.Delete(startLnk);
        }
        catch { }
    }

    private static void CreateShortcut(string lnkPath, string targetPath, string workingDir, string iconPath, string description)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;

            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return;

            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workingDir;
            shortcut.Description = description;
            if (File.Exists(iconPath))
            {
                shortcut.IconLocation = $"{iconPath},0";
            }
            shortcut.Save();
        }
        catch { }
    }
}
