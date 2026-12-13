using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Klyro.Installer.Models;
using Klyro.Installer.Services;

namespace Klyro.Installer;

public partial class MainWindow : Window
{
    private int _currentStep = 1;
    private bool _isInstalling;
    private readonly InstallOptions _options = new();
    private readonly InstallerEngine _engine = new();

    private readonly SolidColorBrush _brushAccent = new(Color.FromRgb(0x00, 0x66, 0xFF));
    private readonly SolidColorBrush _brushMuted = new(Color.FromRgb(0x1E, 0x29, 0x3B));
    private readonly SolidColorBrush _brushSuccess = new(Color.FromRgb(0x10, 0xB9, 0x81));
    private readonly SolidColorBrush _brushTextWhite = new(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _brushTextSecondary = new(Color.FromRgb(0x94, 0xA3, 0xB8));

    public MainWindow(int initialStep = 1, bool termsAlreadyAccepted = false, bool preferAllUsers = false)
    {
        InitializeComponent();

        Title = InstallerEngine.SetupWindowTitle;
        lblVersionBadge.Text = $"v{InstallOptions.GetAppVersionString()} ({InstallOptions.GetArchitectureLabel()})";
        txtTermsContent.Text = TermsAndConditionsText.FullText;

        bool isAdmin = InstallerEngine.CheckIsAdministrator();
        _options.IsAdministrator = isAdmin;

        if (isAdmin)
        {
            bannerAdminActive.Visibility = Visibility.Visible;
            bannerAdminRequired.Visibility = Visibility.Collapsed;
            var initialScope = preferAllUsers || isAdmin ? InstallationScope.AllUsers : InstallationScope.CurrentUser;
            _options.Scope = initialScope;
            if (initialScope == InstallationScope.AllUsers)
                rbScopeAllUsers.IsChecked = true;
            else
                rbScopeCurrentUser.IsChecked = true;
        }
        else
        {
            bannerAdminActive.Visibility = Visibility.Collapsed;
            bannerAdminRequired.Visibility = Visibility.Visible;
            // Default to Current User (AppData\Programs\Klyro) when standard user, matching Antigravity IDE
            _options.Scope = InstallationScope.CurrentUser;
            rbScopeCurrentUser.IsChecked = true;
        }

        string? existingDir = InstallerEngine.DetectExistingInstallDirectory(_options.Scope);
        txtInstallDir.Text = existingDir ?? InstallOptions.GetDefaultDirectory(_options.Scope);

        if (termsAlreadyAccepted)
        {
            rbAcceptTerms.IsChecked = true;
            _options.TermsAccepted = true;
        }

        _currentStep = (initialStep == 2 && _options.TermsAccepted) ? 2 : 1;

        UpdateDriveSpace();

        _engine.ProgressChanged += (percent, msg) =>
        {
            Dispatcher.Invoke(() =>
            {
                if (percent >= 0)
                {
                    installProgressBar.Value = percent;
                    txtPercent.Text = $"{percent}%";
                    txtCurrentStatus.Text = msg;
                    txtLiveLog.Text += $"[{DateTime.Now:HH:mm:ss}] {msg}\n";
                    scrollLog.ScrollToEnd();
                }
                else
                {
                    txtCurrentStatus.Text = msg;
                    txtLiveLog.Text += $"[{DateTime.Now:HH:mm:ss}] [ERROR] {msg}\n";
                    scrollLog.ScrollToEnd();
                }
            });
        };

        UpdateStepUI();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling)
        {
            var res = MessageBox.Show(this,
                "Installation is currently in progress. Aborting now may leave incomplete files.\n\nAre you sure you want to cancel?",
                "Cancel Installation",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (res != MessageBoxResult.Yes) return;
        }
        else
        {
            var res = MessageBox.Show(this,
                "Setup is not complete. If you exit now, Klyro will not be installed.\n\nDo you want to exit Setup?",
                "Exit Setup",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (res != MessageBoxResult.Yes) return;
        }

        Application.Current.Shutdown(0);
    }

    private void RbTerms_CheckedChanged(object sender, RoutedEventArgs e)
    {
        if (btnNext == null) return;
        btnNext.IsEnabled = (rbAcceptTerms.IsChecked == true);
    }

    private void BtnElevate_Click(object sender, RoutedEventArgs e)
    {
        // Release single-instance mutex before spawning elevated UAC instance so the elevated window opens cleanly
        App.ReleaseSingleInstanceForElevation();
        if (InstallerEngine.TryElevate("--elevated-handoff --step=2 --terms-accepted --allusers"))
        {
            Application.Current.Shutdown(0);
            return;
        }

        // User cancelled UAC prompt; re-acquire single-instance lock for this window
        InstallerEngine.TryAcquireSingleInstance(out _, 0);
    }

    private void RbScope_CheckedChanged(object sender, RoutedEventArgs e)
    {
        if (txtInstallDir == null) return;

        if (rbScopeAllUsers?.IsChecked == true)
        {
            _options.Scope = InstallationScope.AllUsers;
            txtInstallDir.Text = InstallerEngine.DetectExistingInstallDirectory(InstallationScope.AllUsers)
                ?? InstallOptions.GetDefaultDirectory(InstallationScope.AllUsers);
        }
        else if (rbScopeCurrentUser?.IsChecked == true)
        {
            _options.Scope = InstallationScope.CurrentUser;
            txtInstallDir.Text = InstallerEngine.DetectExistingInstallDirectory(InstallationScope.CurrentUser)
                ?? InstallOptions.GetDefaultDirectory(InstallationScope.CurrentUser);
        }

        UpdateDriveSpace();
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select Klyro Installation Folder",
                InitialDirectory = Directory.Exists(txtInstallDir.Text) ? txtInstallDir.Text : @"C:\"
            };

            if (dialog.ShowDialog(this) == true)
            {
                txtInstallDir.Text = dialog.FolderName;
                UpdateDriveSpace();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open folder picker: {ex.Message}", "Browse Folder", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void UpdateDriveSpace()
    {
        try
        {
            string root = Path.GetPathRoot(txtInstallDir.Text) ?? @"C:\";
            var drive = new DriveInfo(root);
            if (drive.IsReady)
            {
                double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                txtDriveSpace.Text = $"Required: ~350 MB  •  Available: {freeGb:F1} GB ({root.TrimEnd('\\')})";
            }
        }
        catch
        {
            txtDriveSpace.Text = "Required: ~350 MB";
        }
    }

    private void BtnNext_Click(object sender, RoutedEventArgs e)
    {
        if (_currentStep == 1)
        {
            _options.TermsAccepted = (rbAcceptTerms.IsChecked == true);
            if (!_options.TermsAccepted) return;

            _currentStep = 2;
            UpdateStepUI();
        }
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        if (_currentStep == 2)
        {
            _currentStep = 1;
            UpdateStepUI();
        }
        else if (_currentStep == 3 && !_isInstalling)
        {
            _currentStep = 2;
            UpdateStepUI();
        }
    }

    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        _options.Scope = (rbScopeAllUsers.IsChecked == true) ? InstallationScope.AllUsers : InstallationScope.CurrentUser;
        _options.InstallDirectory = string.IsNullOrWhiteSpace(txtInstallDir.Text)
            ? InstallOptions.GetDefaultDirectory(_options.Scope)
            : txtInstallDir.Text.Trim();

        if (rbShortcutBoth.IsChecked == true)
            _options.ShortcutChoice = ShortcutPlacement.DesktopAndStartMenu;
        else if (rbShortcutDesktop.IsChecked == true)
            _options.ShortcutChoice = ShortcutPlacement.DesktopOnly;
        else if (rbShortcutStartMenu.IsChecked == true)
            _options.ShortcutChoice = ShortcutPlacement.StartMenuOnly;
        else
            _options.ShortcutChoice = ShortcutPlacement.None;

        _options.LaunchAfterInstall = (chkLaunchAfterInstall.IsChecked == true);
        _options.UnblockFiles = (chkUnblockFiles.IsChecked == true);
        _options.GrantUserPermissions = (chkGrantPermissions.IsChecked == true);

        // Prompt to elevate if All Users selected without Admin rights
        if (_options.Scope == InstallationScope.AllUsers && !_options.IsAdministrator)
        {
            var res = MessageBox.Show(this,
                "Installing for all users to C:\\Klyro requires Administrator privileges.\n\n" +
                "Click 'Yes' to elevate Setup as Administrator now, or 'No' to install for Current User in AppData.",
                "Administrator Privileges Required",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (res == MessageBoxResult.Yes)
            {
                App.ReleaseSingleInstanceForElevation();
                if (InstallerEngine.TryElevate("--elevated-handoff --step=2 --terms-accepted --allusers"))
                {
                    Application.Current.Shutdown(0);
                    return;
                }
                InstallerEngine.TryAcquireSingleInstance(out _, 0);
                return;
            }
            else if (res == MessageBoxResult.No)
            {
                rbScopeCurrentUser.IsChecked = true;
                _options.Scope = InstallationScope.CurrentUser;
                _options.InstallDirectory = InstallOptions.GetDefaultDirectory(InstallationScope.CurrentUser);
                txtInstallDir.Text = _options.InstallDirectory;
            }
            else
            {
                return;
            }
        }

        // Antigravity-style running-app check before extracting binaries
        if (InstallerEngine.IsKlyroAppRunning())
        {
            var closePrompt = MessageBox.Show(this,
                "Klyro Secure Assessment Browser is currently running.\n\nClick OK to close Klyro and continue installation.",
                InstallerEngine.SetupWindowTitle,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Information);

            if (closePrompt != MessageBoxResult.OK)
            {
                return;
            }

            InstallerEngine.StopKlyroProcesses();
        }

        _currentStep = 3;
        _isInstalling = true;
        txtLiveLog.Text = string.Empty;
        installProgressBar.Value = 0;
        txtPercent.Text = "0%";
        txtScreen3Title.Text = "Installing Klyro...";
        txtScreen3Subtitle.Text = "Please wait while Klyro Secure Assessment Browser is installed. Setup will close automatically when finished.";
        txtInstallSummaryLine.Text = $"Target: {_options.InstallDirectory}";
        UpdateStepUI();

        btnBack.IsEnabled = false;
        btnInstall.IsEnabled = false;
        btnCancel.IsEnabled = false;
        btnClose.IsEnabled = false;

        bool success = await _engine.InstallAsync(_options);
        _isInstalling = false;

        if (success)
        {
            txtScreen3Title.Text = "Installation Complete";
            txtScreen3Subtitle.Text = _options.LaunchAfterInstall
                ? "Launching Klyro Secure Assessment Browser and closing Setup..."
                : "Closing Setup automatically...";

            await Task.Delay(750);

            if (_options.LaunchAfterInstall)
            {
                string exe = Path.Combine(_options.InstallDirectory, "Klyro.App.exe");
                if (File.Exists(exe))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(exe)
                        {
                            WorkingDirectory = _options.InstallDirectory,
                            UseShellExecute = true
                        });
                    }
                    catch { }
                }
            }

            // Automatically close Setup once installation is complete
            Application.Current.Shutdown(0);
        }
        else
        {
            txtScreen3Title.Text = "Installation Encountered an Error";
            txtScreen3Subtitle.Text = "Review the log details below and click Back to adjust settings.";
            btnBack.Visibility = Visibility.Visible;
            btnBack.IsEnabled = true;
            btnCancel.IsEnabled = true;
            btnClose.IsEnabled = true;
        }
    }

    private void UpdateStepUI()
    {
        gridScreen1.Visibility = (_currentStep == 1) ? Visibility.Visible : Visibility.Collapsed;
        gridScreen2.Visibility = (_currentStep == 2) ? Visibility.Visible : Visibility.Collapsed;
        gridScreen3.Visibility = (_currentStep == 3) ? Visibility.Visible : Visibility.Collapsed;

        btnBack.Visibility = (_currentStep == 2) ? Visibility.Visible : Visibility.Collapsed;
        btnNext.Visibility = (_currentStep == 1) ? Visibility.Visible : Visibility.Collapsed;
        btnInstall.Visibility = (_currentStep == 2) ? Visibility.Visible : Visibility.Collapsed;

        if (_currentStep == 1)
        {
            btnNext.IsEnabled = (rbAcceptTerms.IsChecked == true);
        }
        else if (_currentStep == 2)
        {
            btnInstall.IsEnabled = true;
            btnBack.IsEnabled = true;
        }

        UpdateSidebarRail();
    }

    private void UpdateSidebarRail()
    {
        SetStepIndicator(1, stepBadge1, stepBadgeText1, stepTitle1, _currentStep);
        SetStepIndicator(2, stepBadge2, stepBadgeText2, stepTitle2, _currentStep);
        SetStepIndicator(3, stepBadge3, stepBadgeText3, stepTitle3, _currentStep);
    }

    private void SetStepIndicator(int stepNum, System.Windows.Controls.Border badge, System.Windows.Controls.TextBlock badgeText, System.Windows.Controls.TextBlock title, int currentStep)
    {
        if (currentStep > stepNum)
        {
            badge.Background = _brushSuccess;
            badgeText.Text = "✓";
            badgeText.Foreground = _brushTextWhite;
            title.Foreground = _brushTextWhite;
            title.FontWeight = FontWeights.SemiBold;
        }
        else if (currentStep == stepNum)
        {
            badge.Background = _brushAccent;
            badgeText.Text = stepNum.ToString();
            badgeText.Foreground = _brushTextWhite;
            title.Foreground = _brushTextWhite;
            title.FontWeight = FontWeights.Bold;
        }
        else
        {
            badge.Background = _brushMuted;
            badgeText.Text = stepNum.ToString();
            badgeText.Foreground = _brushTextSecondary;
            title.Foreground = _brushTextSecondary;
            title.FontWeight = FontWeights.Normal;
        }
    }
}
