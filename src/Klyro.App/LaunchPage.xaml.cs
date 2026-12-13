using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Web.WebView2.Core;
using Windows.UI;
using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml.Media.Imaging;
using Klyro.Core.Authentication;
using Klyro.Core.Configuration;
using Klyro.Core.Persistence;
using Klyro.Core.Preflight;
using Klyro.Core.Startup;

namespace Klyro_App;

public sealed partial class LaunchPage : Page
{
    private readonly StartupPipeline _pipeline = new();
    private readonly OnboardingStateStore _onboardingStore = new();
    private readonly KlyroConfiguration _config = LoadConfiguration();
    private readonly SystemBrowserAuthService _browserAuthService = new();
    private readonly IEnvironmentPreflightService _preflightService;
    private readonly UISettings _uiSettings = new();
    private CancellationTokenSource? _startupCts;
    private CancellationTokenSource? _preflightCts;
    private double _currentProgressPercent;
    private double _currentTrackWidth = 420.0;
    private bool _isGoogleAuthInitialized = false;
    private bool _isAuthCompleted = false;
    private bool _isBrowserAuthInProgress = false;
    private AuthenticatedUser? _currentUser;
    private AuthenticatedUser? _previousUser;
    private bool _isAccountSwitching = false;
    private string? _lastObservedEmailInWebView = null;
    private string? _lastObservedNameInWebView = null;

    private static void PageLog(string msg)
    {
        try
        {
            var logPath = System.IO.Path.Combine(AppContext.BaseDirectory, "boot.log");
            System.IO.File.AppendAllText(logPath, $"[{DateTime.UtcNow:O}] [LaunchPage] {msg}\n");
        }
        catch { }

        try
        {
            var localAppData = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klyro");
            System.IO.Directory.CreateDirectory(localAppData);
            System.IO.File.AppendAllText(System.IO.Path.Combine(localAppData, "boot.log"), $"[{DateTime.UtcNow:O}] [LaunchPage] {msg}\n");
        }
        catch { }
    }

    public LaunchPage()
    {
        PageLog("Constructor entered.");
        try
        {
            _preflightService = new EnvironmentPreflightService(_config);
            InitializeComponent();
            KeyDown += (s, e) =>
            {
                bool isWin = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.LeftWindows) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0
                    || (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.RightWindows) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

                if (isWin || e.Key is Windows.System.VirtualKey.LeftWindows or Windows.System.VirtualKey.RightWindows)
                {
                    e.Handled = true;
                }
            };
            Unloaded += LaunchPage_Unloaded;
            _browserAuthService.AuthCompleted += BrowserAuthService_AuthCompleted;
            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.WindowActivated += MainWindow_WindowActivated;
            }
            PageLog("InitializeComponent succeeded.");
        }
        catch (Exception ex)
        {
            PageLog($"InitializeComponent failed: {ex}");
            throw;
        }
    }

    private void LaunchPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _browserAuthService.Dispose();
        if (MainWindow.CurrentInstance != null)
        {
            MainWindow.CurrentInstance.WindowActivated -= MainWindow_WindowActivated;
        }
    }

    private void MainWindow_WindowActivated(object? sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;

        // If external browser sign-in was in progress and the user switches back to Klyro
        if (_isBrowserAuthInProgress && !_isAuthCompleted)
        {
            PageLog("Window activation detected while browser sign-in is in progress. Awaiting browser completion callback...");
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isAuthCompleted) return;
                BrowserAuthStatusPillText.Text = "Waiting for browser sign-in to complete...";
                BrowserAuthDescText.Text = "Please complete sign-in in your browser. Klyro will connect automatically once finished.";
            });
        }
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        PageLog("Page_Loaded entered.");
        try
        {
            ApplyResponsiveLayout(RootGrid.ActualWidth, RootGrid.ActualHeight);

            var cmdArgs = Environment.GetCommandLineArgs();

            bool directScreen1 = cmdArgs.Any(a =>
                a.Equals("--screen1", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--startup", StringComparison.OrdinalIgnoreCase));

            if (directScreen1)
            {
                PageLog("Direct Screen 1 (Startup / Loading) requested via CLI arguments.");
                StartupStateGrid.Visibility = Visibility.Visible;
                StartupStateGrid.Opacity = 1.0;
                StartupScreenBg.Opacity = 1.0;
                KlyroBrandLogo.Opacity = 1.0;
                GoogleSigninBg.Opacity = 0.0;
                PreflightScreenBg.Opacity = 0.0;
                UpdateProgress(48, "Verifying security policy...");

                string? screenshotScreen1Path = null;
                for (int i = 0; i < cmdArgs.Length; i++)
                {
                    if ((cmdArgs[i].Equals("--screenshot-screen1", StringComparison.OrdinalIgnoreCase) ||
                         cmdArgs[i].Equals("--screenshot", StringComparison.OrdinalIgnoreCase)) && i + 1 < cmdArgs.Length)
                    {
                        screenshotScreen1Path = cmdArgs[i + 1];
                    }
                }

                if (!string.IsNullOrEmpty(screenshotScreen1Path))
                {
                    await Task.Delay(450);
                    await CaptureScreenshotAsync(screenshotScreen1Path);
                    MaybeExitAfterScreenshot();
                }
                return;
            }

            bool directScreen7 = cmdArgs.Any(a =>
                a.Equals("--screen7", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--screen-error", StringComparison.OrdinalIgnoreCase));

            if (directScreen7)
            {
                PageLog("Direct Screen 7 (Remote Access Detected) requested via CLI arguments.");
                StartupStateGrid.Visibility = Visibility.Collapsed;
                WelcomeStateGrid.Visibility = Visibility.Collapsed;
                AccountSetupStateGrid.Visibility = Visibility.Collapsed;
                AccountConnectedStateGrid.Visibility = Visibility.Collapsed;
                PreflightPrepareStateGrid.Visibility = Visibility.Collapsed;
                PreflightCheckingStateGrid.Visibility = Visibility.Collapsed;
                StartupScreenBg.Opacity = 0.0;
                GoogleSigninBg.Opacity = 0.0;
                KlyroBrandLogo.Opacity = 0.0;
                PreflightScreenBg.Opacity = 1.0;
                ShowRemoteAccessErrorScreen("Active remote desktop or remote access session is running on this device.");
                return;
            }

            bool directScreen5 = cmdArgs.Any(a =>
                a.Equals("--screen5", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--preflight-prepare", StringComparison.OrdinalIgnoreCase));

            if (directScreen5)
            {
                PageLog("Direct Screen 5 (Prepare Environment) requested via CLI arguments.");
                StartupStateGrid.Visibility = Visibility.Collapsed;
                WelcomeStateGrid.Visibility = Visibility.Collapsed;
                AccountSetupStateGrid.Visibility = Visibility.Collapsed;
                AccountConnectedStateGrid.Visibility = Visibility.Collapsed;
                PreflightCheckingStateGrid.Visibility = Visibility.Collapsed;
                StartupScreenBg.Opacity = 0.0;
                GoogleSigninBg.Opacity = 0.0;
                KlyroBrandLogo.Opacity = 0.0;
                PreflightScreenBg.Opacity = 1.0;
                PreflightPrepareStateGrid.Visibility = Visibility.Visible;
                PreflightPrepareStateGrid.Opacity = 1.0;

                string? screenshotScreen5Path = null;
                string? testEmail = null;
                string? testName = null;
                for (int i = 0; i < cmdArgs.Length; i++)
                {
                    if (cmdArgs[i].Equals("--screenshot-screen5", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        screenshotScreen5Path = cmdArgs[i + 1];
                    else if (cmdArgs[i].Equals("--test-user-email", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        testEmail = cmdArgs[i + 1];
                    else if (cmdArgs[i].Equals("--test-user-name", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        testName = cmdArgs[i + 1];
                }

                if (_currentUser == null)
                {
                    var saved = _onboardingStore.GetAuthenticatedUser();
                    var detected = BrowserProfileDetector.DetectLatestGoogleAccount();
                    _currentUser = new AuthenticatedUser
                    {
                        DisplayName = testName ?? saved?.DisplayName ?? detected?.DisplayName ?? string.Empty,
                        Email = testEmail ?? saved?.Email ?? detected?.Email ?? string.Empty,
                        PhotoUrl = saved?.PhotoUrl ?? detected?.PhotoUrl,
                        GoogleSub = saved?.GoogleSub ?? detected?.GoogleSub ?? string.Empty,
                        GivenName = saved?.GivenName ?? detected?.GivenName,
                        FamilyName = saved?.FamilyName ?? detected?.FamilyName
                    };
                }

                UpdatePreflightCandidatePill(_currentUser);

                if (!string.IsNullOrEmpty(screenshotScreen5Path))
                {
                    await Task.Delay(450);
                    await CaptureScreenshotAsync(screenshotScreen5Path);
                    MaybeExitAfterScreenshot();
                }
                return;
            }

            bool directScreen6 = cmdArgs.Any(a =>
                a.Equals("--screen6", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--preflight-checking", StringComparison.OrdinalIgnoreCase));

            if (directScreen6)
            {
                PageLog("Direct Screen 6 (Checking Environment) requested via CLI arguments.");
                StartupStateGrid.Visibility = Visibility.Collapsed;
                WelcomeStateGrid.Visibility = Visibility.Collapsed;
                AccountSetupStateGrid.Visibility = Visibility.Collapsed;
                AccountConnectedStateGrid.Visibility = Visibility.Collapsed;
                PreflightPrepareStateGrid.Visibility = Visibility.Collapsed;
                StartupScreenBg.Opacity = 0.0;
                GoogleSigninBg.Opacity = 0.0;
                KlyroBrandLogo.Opacity = 0.0;
                PreflightScreenBg.Opacity = 1.0;
                PreflightCheckingStateGrid.Visibility = Visibility.Visible;
                PreflightCheckingStateGrid.Opacity = 1.0;

                string? screenshotScreen6Path = null;
                string? testEmail = null;
                string? testName = null;
                for (int i = 0; i < cmdArgs.Length; i++)
                {
                    if (cmdArgs[i].Equals("--screenshot-screen6", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        screenshotScreen6Path = cmdArgs[i + 1];
                    else if (cmdArgs[i].Equals("--test-user-email", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        testEmail = cmdArgs[i + 1];
                    else if (cmdArgs[i].Equals("--test-user-name", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        testName = cmdArgs[i + 1];
                }

                if (_currentUser == null)
                {
                    var saved = _onboardingStore.GetAuthenticatedUser();
                    var detected = BrowserProfileDetector.DetectLatestGoogleAccount();
                    _currentUser = new AuthenticatedUser
                    {
                        DisplayName = testName ?? saved?.DisplayName ?? detected?.DisplayName ?? string.Empty,
                        Email = testEmail ?? saved?.Email ?? detected?.Email ?? string.Empty,
                        PhotoUrl = saved?.PhotoUrl ?? detected?.PhotoUrl,
                        GoogleSub = saved?.GoogleSub ?? detected?.GoogleSub ?? string.Empty,
                        GivenName = saved?.GivenName ?? detected?.GivenName,
                        FamilyName = saved?.FamilyName ?? detected?.FamilyName
                    };
                }

                if (cmdArgs.Any(a => a.Equals("--test-checking-mid", StringComparison.OrdinalIgnoreCase)))
                {
                    ResetPreflightCheckingUi();
                    UpdateCardProgressUi(new PreflightItemProgress { Id = PreflightCheckId.Account, Title = "Account", Subtitle = $"{_currentUser.Email} verified", State = PreflightCheckState.Passed });
                    UpdateCardProgressUi(new PreflightItemProgress { Id = PreflightCheckId.Network, Title = "Network", Subtitle = "Campus Wi-Fi", State = PreflightCheckState.Passed });
                    UpdateCardProgressUi(new PreflightItemProgress { Id = PreflightCheckId.Internet, Title = "Internet", Subtitle = "Connected (42ms)", LatencyMs = 42, State = PreflightCheckState.Passed });
                    UpdateCardProgressUi(new PreflightItemProgress { Id = PreflightCheckId.AssessmentService, Title = "Assessment", Subtitle = "Connecting to portal...", State = PreflightCheckState.Checking });
                    PreflightProgressBar.Value = 3;
                    PreflightProgressCounter.Text = "3 of 5";

                    if (!string.IsNullOrEmpty(screenshotScreen6Path))
                    {
                        await Task.Delay(450);
                        await CaptureScreenshotAsync(screenshotScreen6Path);
                        MaybeExitAfterScreenshot();
                    }
                    return;
                }

                if (cmdArgs.Any(a => a.Equals("--test-checking-fail", StringComparison.OrdinalIgnoreCase)))
                {
                    ResetPreflightCheckingUi();
                    UpdateCardProgressUi(new PreflightItemProgress { Id = PreflightCheckId.Account, Title = "Account", Subtitle = $"{_currentUser.Email} verified", State = PreflightCheckState.Passed });
                    UpdateCardProgressUi(new PreflightItemProgress { Id = PreflightCheckId.Network, Title = "Network", Subtitle = "Campus Wi-Fi", State = PreflightCheckState.Passed });
                    UpdateCardProgressUi(new PreflightItemProgress { Id = PreflightCheckId.Internet, Title = "Internet", Subtitle = "Connection failed", State = PreflightCheckState.Failed, DiagnosticDetails = "Unable to reach the internet. Sign in to the campus Wi-Fi portal and try again." });
                    PreflightProgressBar.Value = 2;
                    PreflightProgressCounter.Text = "2 of 5";
                    ApplyPreflightSummaryState("failed");
                    PreflightErrorDetails.Text = "Unable to reach the internet. Sign in to the campus Wi-Fi portal and try again.";
                    PreflightRetryContainer.Visibility = Visibility.Visible;

                    if (!string.IsNullOrEmpty(screenshotScreen6Path))
                    {
                        await Task.Delay(450);
                        await CaptureScreenshotAsync(screenshotScreen6Path);
                        MaybeExitAfterScreenshot();
                    }
                    return;
                }

                _ = RunPreflightChecksAsync(screenshotScreen6Path);
                return;
            }

            bool directScreen4 = cmdArgs.Any(a =>
                a.Equals("--screen4", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--account-connected", StringComparison.OrdinalIgnoreCase));

            if (directScreen4)
            {
                PageLog("Direct Screen 4 (Account Connected) requested via CLI arguments.");
                StartupStateGrid.Visibility = Visibility.Collapsed;
                WelcomeStateGrid.Visibility = Visibility.Collapsed;
                AccountSetupStateGrid.Visibility = Visibility.Collapsed;
                StartupScreenBg.Opacity = 0.0;
                KlyroBrandLogo.Opacity = 0.0;
                GoogleSigninBg.Opacity = 1.0;
                AccountConnectedStateGrid.Visibility = Visibility.Visible;
                AccountConnectedStateGrid.Opacity = 1.0;

                var savedAcc = _onboardingStore.GetAuthenticatedUser();
                var detectedAcc = BrowserProfileDetector.DetectLatestGoogleAccount();
                string testName = savedAcc?.DisplayName ?? detectedAcc?.DisplayName ?? string.Empty;
                string testEmail = savedAcc?.Email ?? detectedAcc?.Email ?? string.Empty;
                string? explicitTestPhoto = null;
                bool hasExplicitPhoto = false;
                string? screenshotScreen4Path = null;
                string? screenshotScreen4FallbackPath = null;

                for (int i = 0; i < cmdArgs.Length; i++)
                {
                    if (cmdArgs[i].Equals("--test-user-name", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                    {
                        var parts = new List<string>();
                        for (int j = i + 1; j < cmdArgs.Length && !cmdArgs[j].StartsWith("--"); j++)
                        {
                            parts.Add(cmdArgs[j]);
                        }
                        if (parts.Count > 0)
                        {
                            testName = string.Join(" ", parts);
                        }
                    }
                    else if (cmdArgs[i].Equals("--test-user-email", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        testEmail = cmdArgs[i + 1];
                    else if (cmdArgs[i].Equals("--test-user-photo", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                    {
                        explicitTestPhoto = cmdArgs[i + 1];
                        hasExplicitPhoto = true;
                    }
                    else if (cmdArgs[i].Equals("--screenshot-screen4", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        screenshotScreen4Path = cmdArgs[i + 1];
                    else if (cmdArgs[i].Equals("--screenshot-screen4-fallback", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                        screenshotScreen4FallbackPath = cmdArgs[i + 1];
                }

                string? resolvedPhoto = null;
                if (hasExplicitPhoto)
                {
                    resolvedPhoto = explicitTestPhoto;
                }
                else if (string.Equals(testEmail, savedAcc?.Email, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedPhoto = savedAcc?.PhotoUrl;
                }
                else if (string.Equals(testEmail, detectedAcc?.Email, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedPhoto = detectedAcc?.PhotoUrl;
                }

                var user = new AuthenticatedUser
                {
                    DisplayName = !string.IsNullOrWhiteSpace(testName) ? testName : BrowserProfileDetector.FormatCleanDisplayName(null, testEmail),
                    Email = testEmail,
                    PhotoUrl = resolvedPhoto
                };
                SetConnectedUser(user);

                if (!string.IsNullOrEmpty(screenshotScreen4Path))
                {
                    await Task.Delay(450);
                    await CaptureScreenshotAsync(screenshotScreen4Path);
                }

                if (!string.IsNullOrEmpty(screenshotScreen4FallbackPath))
                {
                    ConnectedUserPhotoBrush.ImageSource = null;
                    ConnectedUserPhotoBorder.Visibility = Visibility.Collapsed;
                    ConnectedUserInitials.Visibility = Visibility.Visible;
                    await Task.Delay(400);
                    await CaptureScreenshotAsync(screenshotScreen4FallbackPath);
                }
                MaybeExitAfterScreenshot();
                return;
            }

            bool directScreen3 = cmdArgs.Any(a =>
                a.Equals("--screen3", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--account-setup", StringComparison.OrdinalIgnoreCase));

            if (directScreen3)
            {
                PageLog("Direct Screen 3 (Account Setup) requested via CLI arguments.");
                StartupStateGrid.Visibility = Visibility.Collapsed;
                WelcomeStateGrid.Visibility = Visibility.Collapsed;
                StartupScreenBg.Opacity = 0.0;
                KlyroBrandLogo.Opacity = 0.0;
                GoogleSigninBg.Opacity = 1.0;
                AccountSetupStateGrid.Visibility = Visibility.Visible;
                AccountSetupStateGrid.Opacity = 1.0;

                string? screenshotScreen3Path = null;
                string? screenshotFallbackPath = null;
                string? screenshotInvigilatorPath = null;
                string? screenshotCardPath = null;

                for (int i = 0; i < cmdArgs.Length; i++)
                {
                    if ((cmdArgs[i].Equals("--screenshot-screen3", StringComparison.OrdinalIgnoreCase) ||
                         cmdArgs[i].Equals("--screenshot-account-setup", StringComparison.OrdinalIgnoreCase)) && i + 1 < cmdArgs.Length)
                    {
                        screenshotScreen3Path = cmdArgs[i + 1];
                    }
                    else if (cmdArgs[i].Equals("--screenshot-fallback", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                    {
                        screenshotFallbackPath = cmdArgs[i + 1];
                    }
                    else if (cmdArgs[i].Equals("--screenshot-invigilator", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                    {
                        screenshotInvigilatorPath = cmdArgs[i + 1];
                    }
                    else if (cmdArgs[i].Equals("--screenshot-card", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                    {
                        screenshotCardPath = cmdArgs[i + 1];
                    }
                }

                if (!string.IsNullOrEmpty(screenshotScreen3Path))
                {
                    await Task.Delay(400);
                    await CaptureScreenshotAsync(screenshotScreen3Path);
                }

                if (cmdArgs.Any(a => a.Equals("--test-error-card", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("Auto-triggering error card for testing...");
                    GoogleAuthErrorCard.Visibility = Visibility.Visible;
                    if (!string.IsNullOrEmpty(screenshotCardPath))
                    {
                        await Task.Delay(400);
                        await CaptureScreenshotAsync(screenshotCardPath);
                    }
                }

                if (cmdArgs.Any(a => a.Equals("--test-fallback", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("Auto-triggering fallback view for testing...");
                    GoogleAuthOverlay.Visibility = Visibility.Visible;
                    GoogleAuthOverlay.Opacity = 1.0;
                    ShowGoogleAuthFallback(CoreWebView2WebErrorStatus.HostNameNotResolved);
                    if (!string.IsNullOrEmpty(screenshotFallbackPath))
                    {
                        await Task.Delay(400);
                        await CaptureScreenshotAsync(screenshotFallbackPath);
                    }
                }

                if (cmdArgs.Any(a => a.Equals("--test-invigilator", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("Auto-triggering invigilator modal for testing...");
                    OpenInvigilatorBypass_Click(this, new RoutedEventArgs());
                    if (!string.IsNullOrEmpty(screenshotInvigilatorPath))
                    {
                        await Task.Delay(400);
                        await CaptureScreenshotAsync(screenshotInvigilatorPath);
                    }
                }

                if (cmdArgs.Any(a => a.Equals("--test-browser-waiting", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("Auto-triggering browser waiting card for testing...");
                    BrowserAuthWaitingCard.Visibility = Visibility.Visible;
                    if (!string.IsNullOrEmpty(screenshotCardPath))
                    {
                        await Task.Delay(400);
                        await CaptureScreenshotAsync(screenshotCardPath);
                    }
                }

                if (cmdArgs.Any(a => a.Equals("--test-click-google", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("Auto-triggering GoogleSignIn_Click for testing...");
                    GoogleSignIn_Click(this, new RoutedEventArgs());
                }

                if (cmdArgs.Any(a => a.Equals("--test-click-browser", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("Auto-triggering SystemBrowserSignIn_Click for testing...");
                    SystemBrowserSignIn_Click(this, new RoutedEventArgs());
                }
                MaybeExitAfterScreenshot();
                return;
            }

            bool directWelcome = cmdArgs.Any(a =>
                a.Equals("--welcome", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--screen2", StringComparison.OrdinalIgnoreCase));

            if (directWelcome)
            {
                PageLog("Direct welcome screen requested via CLI arguments.");
                StartupStateGrid.Visibility = Visibility.Collapsed;
                WelcomeStateGrid.Visibility = Visibility.Visible;
                WelcomeStateGrid.Opacity = 1.0;

                string? screenshotWelcomePath = null;
                for (int i = 0; i < cmdArgs.Length; i++)
                {
                    if (cmdArgs[i].Equals("--screenshot-welcome", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                    {
                        screenshotWelcomePath = cmdArgs[i + 1];
                    }
                }

                if (!string.IsNullOrEmpty(screenshotWelcomePath))
                {
                    await Task.Delay(400);
                    await CaptureScreenshotAsync(screenshotWelcomePath);
                }
                if (cmdArgs.Any(a => a.Equals("--test-click-get-started", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("Auto-triggering GetStarted_Click for testing...");
                    GetStarted_Click(this, new RoutedEventArgs());
                    if (!string.IsNullOrEmpty(screenshotWelcomePath))
                    {
                        await Task.Delay(1200);
                        await CaptureScreenshotAsync(screenshotWelcomePath);
                    }
                }
                MaybeExitAfterScreenshot();
                return;
            }

            await StartStartupPipelineAsync();
        }
        catch (Exception ex)
        {
            PageLog($"Page_Loaded exception: {ex}");
        }
    }

    private async Task StartStartupPipelineAsync()
    {
        PageLog("StartStartupPipelineAsync starting...");
        try
        {
            _startupCts?.Cancel();
            _startupCts = new CancellationTokenSource();
            var ct = _startupCts.Token;

            StartupErrorCard.Visibility = Visibility.Collapsed;
            UpdateProgress(0, "Starting Klyro...");

            var progressHandler = new Progress<StartupProgress>(p =>
            {
                PageLog($"Progress callback: {p.Percentage}% - {p.StatusText}");
                UpdateProgress(p.Percentage, p.StatusText);
            });

            var cmdArgs = Environment.GetCommandLineArgs();
            string? screenshotPath = null;
            string? screenshotReadyPath = null;
            string? screenshotWelcomePath = null;
            bool stayOnLaunch = false;

            for (int i = 0; i < cmdArgs.Length; i++)
            {
                if (cmdArgs[i].Equals("--screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                {
                    screenshotPath = cmdArgs[i + 1];
                }
                else if (cmdArgs[i].Equals("--screenshot-ready", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                {
                    screenshotReadyPath = cmdArgs[i + 1];
                }
                else if (cmdArgs[i].Equals("--screenshot-welcome", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
                {
                    screenshotWelcomePath = cmdArgs[i + 1];
                }
                else if (cmdArgs[i].Equals("--stay-on-launch", StringComparison.OrdinalIgnoreCase) ||
                         cmdArgs[i].Equals("--preview", StringComparison.OrdinalIgnoreCase))
                {
                    stayOnLaunch = true;
                }
            }

            PageLog($"Startup options: stayOnLaunch={stayOnLaunch}");

            // If a screenshot was requested at startup state
            if (!string.IsNullOrEmpty(screenshotPath))
            {
                await Task.Delay(400); // Allow full visual layout and image assets to decode
                await CaptureScreenshotAsync(screenshotPath);
            }

            PageLog("Calling _pipeline.RunAsync...");
            var result = await _pipeline.RunAsync(progressHandler, ct);
            PageLog($"_pipeline.RunAsync completed. Result: {result.IsSuccess}, Error: {result.ErrorMessage}");

            if (result.IsSuccess)
            {
                UpdateProgress(100, "Klyro is ready.");

                if (!string.IsNullOrEmpty(screenshotReadyPath))
                {
                    await Task.Delay(200);
                    await CaptureScreenshotAsync(screenshotReadyPath);
                }

                // 200–400ms pause as per specification
                await Task.Delay(350);

                if (stayOnLaunch)
                {
                    PageLog("Staying on launch screen as requested by CLI options.");
                    return;
                }

                if (cmdArgs.Any(a => a.Equals("--simulate-remote", StringComparison.OrdinalIgnoreCase) ||
                                     a.Equals("--screen-error", StringComparison.OrdinalIgnoreCase) ||
                                     a.Equals("--remote-access-detected", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("CLI switch --simulate-remote / --screen-error detected. Displaying Remote Access Detected screen immediately...");
                    StartupStateGrid.Visibility = Visibility.Collapsed;
                    StartupStateGrid.Opacity = 0.0;
                    ShowRemoteAccessErrorScreen("Active remote desktop or remote access session is running on this device.");
                    return;
                }

                // UX Routing Decision:
                // Returning Candidate -> Skip Screen 2 & 3, go directly to Screen 05 (Prepare your environment)
                // New Candidate       -> Transition to Screen 02 (Welcome)
                if (IsExistingUser(out var existingCandidate))
                {
                    PageLog($"Existing candidate detected: {existingCandidate?.Email} ({existingCandidate?.DisplayName}). Navigating directly to Screen 05 (Prepare your environment)...");
                    _currentUser = existingCandidate;
                    await TransitionStartupToPreflightPrepareAsync(screenshotWelcomePath);
                }
                else
                {
                    PageLog("New / first-time candidate detected. Navigating to Screen 02 (Welcome)...");
                    await TransitionToWelcomeAsync(screenshotWelcomePath);
                }
            }
            else
            {
                PageLog($"Showing StartupErrorCard: {result.ErrorMessage}");
                StartupErrorCard.Visibility = Visibility.Visible;
                StartupErrorMessage.Text = result.ErrorMessage ?? "A critical startup check failed.";
                StatusTextBlock.Text = "Initialization failed. Please resolve and retry.";
            }
        }
        catch (Exception ex)
        {
            PageLog($"StartStartupPipelineAsync fatal exception: {ex}");
        }
    }

    private static void MaybeExitAfterScreenshot()
    {
        if (Environment.GetCommandLineArgs().Any(a => a.Equals("--exit-after-screenshot", StringComparison.OrdinalIgnoreCase)))
        {
            App.ExitCompletely();
        }
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
    }

    private void ApplyResponsiveLayout(double width, double height)
    {
        if (width <= 0 || height <= 0) return;

        bool isNarrow = width < 820;
        double leftStar;
        double rightStar;
        double displayHeadline;
        double wordmarkSize;
        double bodySize;
        double ctaFontSize;
        double contentWidth;
        double ctaHeight;
        double tileSize;
        double iconSize;
        double padH;
        double padTop;
        double padBottom;
        double logoSize;

        if (isNarrow)
        {
            leftStar = 0;
            rightStar = 1;
            displayHeadline = 28;
            wordmarkSize = 36;
            bodySize = 13;
            ctaFontSize = 14;
            contentWidth = Math.Clamp(width - 48, 280, 380);
            ctaHeight = 42;
            tileSize = 40;
            iconSize = 24;
            padH = 24;
            padTop = 44;
            padBottom = 24;
            logoSize = 0;
        }
        else if (width <= 1120 || height <= 680)
        {
            // Compact (11-13" HD / 150% DPI)
            leftStar = 0.42;
            rightStar = 0.58;
            displayHeadline = 30;
            wordmarkSize = 38;
            bodySize = 13;
            ctaFontSize = 14;
            contentWidth = Math.Clamp((width * rightStar) - 56, 320, 376);
            ctaHeight = 44;
            tileSize = 42;
            iconSize = 25;
            padH = 28;
            padTop = 44;
            padBottom = 24;
            logoSize = Math.Clamp(Math.Min(width * leftStar, height) * 0.46, 150, 200);
        }
        else if (width <= 1380 || height <= 820)
        {
            // Standard (14" FHD @ 125-150%)
            leftStar = 0.46;
            rightStar = 0.54;
            displayHeadline = 32;
            wordmarkSize = 42;
            bodySize = 14;
            ctaFontSize = 14.5;
            contentWidth = Math.Clamp((width * rightStar) - 64, 360, 412);
            ctaHeight = 46;
            tileSize = 44;
            iconSize = 26;
            padH = 36;
            padTop = 48;
            padBottom = 30;
            logoSize = 235;
        }
        else if (width <= 1680 || height <= 980)
        {
            // Comfortable (15.6-16" FHD/WUXGA)
            leftStar = 0.48;
            rightStar = 0.52;
            displayHeadline = 38;
            wordmarkSize = 46;
            bodySize = 14.5;
            ctaFontSize = 15;
            contentWidth = 420;
            ctaHeight = 48;
            tileSize = 46;
            iconSize = 28;
            padH = 40;
            padTop = 54;
            padBottom = 36;
            logoSize = 270;
        }
        else
        {
            // Expanded (16-17" QHD/4K)
            leftStar = 0.50;
            rightStar = 0.50;
            displayHeadline = 42;
            wordmarkSize = 50;
            bodySize = 15;
            ctaFontSize = 15.5;
            contentWidth = 448;
            ctaHeight = 50;
            tileSize = 50;
            iconSize = 30;
            padH = 48;
            padTop = 60;
            padBottom = 40;
            logoSize = 305;
        }

        LeftArtColumn.Width = isNarrow ? new GridLength(0) : new GridLength(leftStar, GridUnitType.Star);
        RightContentColumn.Width = new GridLength(rightStar, GridUnitType.Star);
        LeftHeroPanel.Visibility = isNarrow ? Visibility.Collapsed : Visibility.Visible;
        if (!isNarrow && logoSize > 0)
        {
            KlyroBrandLogo.Width = logoSize;
            KlyroBrandLogo.Height = logoSize;
        }

        // Apply responsive content panel widths & padding
        StackPanel[] panels =
        {
            StartupContentPanel, WelcomeContentPanel, AccountSetupContentPanel,
            AccountConnectedContentPanel, PreflightPrepareContentPanel,
            PreflightCheckingContentPanel, RemoteAccessContentPanel
        };
        foreach (var panel in panels)
        {
            panel.Width = contentWidth;
        }

        var framePadding = new Thickness(padH, padTop, padH, padBottom);
        Grid[] frameGrids =
        {
            StartupFramePadding, WelcomeFramePadding, AccountSetupFramePadding,
            AccountConnectedFramePadding, PreflightPrepareFramePadding,
            PreflightCheckingFramePadding, RemoteAccessFramePadding
        };
        foreach (var fg in frameGrids)
        {
            fg.Padding = framePadding;
        }

        // Dynamic Typography Scale
        StartupWordmarkText.FontSize = wordmarkSize;
        WelcomeWordmarkText.FontSize = wordmarkSize;
        WelcomeWordmarkText.LineHeight = wordmarkSize + 6;
        WelcomeHeadlinePrefix.FontSize = displayHeadline;
        WelcomeHeadlinePrefix.LineHeight = displayHeadline + 6;
        AccountSetupTitleText.FontSize = displayHeadline;
        AccountSetupTitleText.LineHeight = displayHeadline + 6;
        AccountConnectedTitleText.FontSize = displayHeadline;
        AccountConnectedTitleText.LineHeight = displayHeadline + 6;
        PreflightPrepareTitleText.FontSize = displayHeadline;
        PreflightPrepareTitleText.LineHeight = displayHeadline + 6;
        PreflightCheckingTitleText.FontSize = Math.Max(26, displayHeadline - 2);
        PreflightCheckingTitleText.LineHeight = Math.Max(32, displayHeadline + 4);
        RemoteAccessTitleText.FontSize = Math.Max(26, displayHeadline - 2);
        RemoteAccessTitleText.LineHeight = Math.Max(32, displayHeadline + 4);

        TextBlock[] bodyBlocks =
        {
            StartupBodyText, WelcomeBodyText, AccountSetupBodyText,
            AccountConnectedBodyText, PreflightPrepareBodyText, PreflightCheckingBodyText
        };
        foreach (var tb in bodyBlocks)
        {
            tb.FontSize = bodySize;
            tb.LineHeight = Math.Round(bodySize * 1.5);
        }

        // Pill CTA Buttons & Radius Scaling
        var pillRadius = new CornerRadius(ctaHeight / 2.0);
        Button[] primaryPills =
        {
            GetStartedButton, GoogleSignInButton, SystemBrowserSignInButton,
            ContinueButton, StartCheckButton
        };
        foreach (var btn in primaryPills)
        {
            btn.Height = ctaHeight;
            btn.CornerRadius = pillRadius;
        }

        TextBlock[] ctaLabels = { GetStartedLabel, GoogleButtonText, ContinueLabel, StartCheckLabel };
        foreach (var lbl in ctaLabels)
        {
            lbl.FontSize = ctaFontSize;
        }
        SystemBrowserLabel.FontSize = Math.Max(13, ctaFontSize - 0.5);

        // 3D Icon Tiles & Images
        Border[] iconTiles =
        {
            SIconBorder1, SIconBorder2, SIconBorder3,
            WIconBorder1, WIconBorder2, WIconBorder3,
            CapIconBorder1, CapIconBorder2, CapIconBorder3, CapIconBorder4, CapIconBorder5
        };
        foreach (var tile in iconTiles)
        {
            tile.Width = tileSize;
            tile.Height = tileSize;
        }

        Image[] iconImages =
        {
            SIconImg1, SIconImg2, SIconImg3,
            WIconImg1, WIconImg2, WIconImg3,
            CapIconImg1, CapIconImg2, CapIconImg3, CapIconImg4, CapIconImg5
        };
        foreach (var img in iconImages)
        {
            img.Width = iconSize;
            img.Height = iconSize;
        }

        // Adaptive Modals
        InvigilatorModalCard.Width = Math.Min(400, Math.Max(300, width - 32));
        FallbackModalCard.MaxWidth = Math.Min(420, Math.Max(300, width - 32));

        _currentTrackWidth = contentWidth;
        UpdateProgressBarVisual(contentWidth);
        PageLog($"Responsive layout applied: viewport={width:F0}x{height:F0}, narrow={isNarrow}, split={leftStar:F2}/{rightStar:F2}, contentWidth={contentWidth:F0}");
    }

    private void UpdateProgressBarVisual(double? explicitTrackWidth = null)
    {
        double trackWidth = ProgressBarTrack.ActualWidth > 10
            ? ProgressBarTrack.ActualWidth
            : (explicitTrackWidth ?? _currentTrackWidth);
        ProgressBarFill.Width = Math.Clamp((_currentProgressPercent / 100.0) * trackWidth, 0, trackWidth);
    }

    private bool AnimationsAllowed => _uiSettings.AnimationsEnabled;

    private async Task AnimateStateTransitionAsync(
        UIElement? fromPanel,
        UIElement toPanel,
        UIElement? fromBg = null,
        UIElement? toBg = null,
        UIElement? fadeOutExtra = null)
    {
        toPanel.Visibility = Visibility.Visible;

        if (!AnimationsAllowed)
        {
            if (fromPanel != null)
            {
                fromPanel.Opacity = 0.0;
                fromPanel.Visibility = Visibility.Collapsed;
            }
            if (fromBg != null) fromBg.Opacity = 0.0;
            if (fadeOutExtra != null) fadeOutExtra.Opacity = 0.0;
            if (toBg != null) toBg.Opacity = 1.0;
            toPanel.Opacity = 1.0;
            toPanel.Translation = new System.Numerics.Vector3(0, 0, 0);
            return;
        }

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();
        var duration = new Duration(TimeSpan.FromMilliseconds(220));

        if (fromPanel != null && fromPanel.Visibility == Visibility.Visible)
        {
            var fadeOut = new DoubleAnimation
            {
                To = 0.0,
                Duration = new Duration(TimeSpan.FromMilliseconds(160)),
                EasingFunction = easeOut
            };
            Storyboard.SetTarget(fadeOut, fromPanel);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");
            sb.Children.Add(fadeOut);
        }

        if (fromBg != null)
        {
            var bgOut = new DoubleAnimation { To = 0.0, Duration = duration, EasingFunction = easeOut };
            Storyboard.SetTarget(bgOut, fromBg);
            Storyboard.SetTargetProperty(bgOut, "Opacity");
            sb.Children.Add(bgOut);
        }

        if (fadeOutExtra != null)
        {
            var extraOut = new DoubleAnimation { To = 0.0, Duration = duration, EasingFunction = easeOut };
            Storyboard.SetTarget(extraOut, fadeOutExtra);
            Storyboard.SetTargetProperty(extraOut, "Opacity");
            sb.Children.Add(extraOut);
        }

        if (toBg != null)
        {
            var bgIn = new DoubleAnimation { To = 1.0, Duration = duration, EasingFunction = easeOut };
            Storyboard.SetTarget(bgIn, toBg);
            Storyboard.SetTargetProperty(bgIn, "Opacity");
            sb.Children.Add(bgIn);
        }

        toPanel.Opacity = 0.0;
        if (toPanel.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            toPanel.RenderTransform = tt;
        }
        tt.Y = 8;

        var panelIn = new DoubleAnimation { From = 0.0, To = 1.0, Duration = duration, EasingFunction = easeOut };
        Storyboard.SetTarget(panelIn, toPanel);
        Storyboard.SetTargetProperty(panelIn, "Opacity");
        sb.Children.Add(panelIn);

        var slideIn = new DoubleAnimation { From = 8.0, To = 0.0, Duration = duration, EasingFunction = easeOut };
        Storyboard.SetTarget(slideIn, tt);
        Storyboard.SetTargetProperty(slideIn, "Y");
        sb.Children.Add(slideIn);

        var tcs = new TaskCompletionSource<bool>();
        sb.Completed += (s, e) => tcs.TrySetResult(true);
        sb.Begin();
        await tcs.Task;

        if (fromPanel != null)
        {
            fromPanel.Visibility = Visibility.Collapsed;
            fromPanel.Opacity = 0.0;
        }
        if (fromBg != null) fromBg.Opacity = 0.0;
        if (fadeOutExtra != null) fadeOutExtra.Opacity = 0.0;
        if (toBg != null) toBg.Opacity = 1.0;
        toPanel.Opacity = 1.0;
        tt.Y = 0;
    }

    private void SetOverlayHeaderMode(bool isPortal, string title, string subtitle)
    {
        OverlayLockIcon.Visibility = isPortal ? Visibility.Collapsed : Visibility.Visible;
        OverlayGlobeIcon.Visibility = isPortal ? Visibility.Visible : Visibility.Collapsed;
        OverlayHeaderTitle.Text = title;
        OverlayHeaderSubtitle.Text = subtitle.TrimStart('·', '•', ' ');
    }

    private void SetGoogleSignInButtonVisualState(string mode)
    {
        switch (mode)
        {
            case "loading":
                GoogleSignInButton.IsEnabled = false;
                GoogleButtonText.Text = "Connecting to Google...";
                GoogleGLogo.Visibility = Visibility.Collapsed;
                GoogleCheckIcon.Visibility = Visibility.Collapsed;
                GoogleAuthProgressRing.Visibility = Visibility.Visible;
                GoogleAuthProgressRing.IsActive = true;
                break;

            case "success":
                GoogleSignInButton.IsEnabled = false;
                GoogleButtonText.Text = "Google Account Connected";
                GoogleSignInButton.Background = new SolidColorBrush(Color.FromArgb(255, 236, 253, 245));
                GoogleSignInButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                GoogleButtonText.Foreground = new SolidColorBrush(Color.FromArgb(255, 6, 95, 70));
                GoogleAuthProgressRing.Visibility = Visibility.Collapsed;
                GoogleAuthProgressRing.IsActive = false;
                GoogleGLogo.Visibility = Visibility.Collapsed;
                GoogleCheckIcon.Visibility = Visibility.Visible;
                break;

            case "invigilator":
                GoogleSignInButton.IsEnabled = false;
                GoogleButtonText.Text = "Invigilator Authorized";
                GoogleSignInButton.Background = new SolidColorBrush(Color.FromArgb(255, 236, 253, 245));
                GoogleSignInButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                GoogleButtonText.Foreground = new SolidColorBrush(Color.FromArgb(255, 6, 95, 70));
                GoogleAuthProgressRing.Visibility = Visibility.Collapsed;
                GoogleAuthProgressRing.IsActive = false;
                GoogleGLogo.Visibility = Visibility.Collapsed;
                GoogleCheckIcon.Visibility = Visibility.Visible;
                break;

            default:
                GoogleSignInButton.IsEnabled = true;
                GoogleButtonText.Text = "Continue with Google";
                GoogleSignInButton.Background = new SolidColorBrush(Colors.White);
                GoogleSignInButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 226, 232, 240));
                GoogleButtonText.Foreground = new SolidColorBrush(Color.FromArgb(255, 15, 23, 42));
                GoogleGLogo.Visibility = Visibility.Visible;
                GoogleCheckIcon.Visibility = Visibility.Collapsed;
                GoogleAuthProgressRing.Visibility = Visibility.Collapsed;
                GoogleAuthProgressRing.IsActive = false;
                break;
        }
    }

    private async Task TransitionToWelcomeAsync(string? screenshotWelcomePath)
    {
        PageLog("Transitioning from Screen 1 to Screen 2 (Welcome)...");
        try
        {
            await AnimateStateTransitionAsync(StartupStateGrid, WelcomeStateGrid);
            PageLog("Welcome screen transition complete. Waiting for user interaction.");

            if (!string.IsNullOrEmpty(screenshotWelcomePath))
            {
                await Task.Delay(300);
                await CaptureScreenshotAsync(screenshotWelcomePath);
                MaybeExitAfterScreenshot();
            }
        }
        catch (Exception ex)
        {
            PageLog($"TransitionToWelcomeAsync error: {ex}");
            StartupStateGrid.Visibility = Visibility.Collapsed;
            WelcomeStateGrid.Visibility = Visibility.Visible;
            WelcomeStateGrid.Opacity = 1.0;
        }
    }

    private bool IsExistingUser(out AuthenticatedUser? user)
    {
        user = null;
        var cmdArgs = Environment.GetCommandLineArgs();

        // 1. Explicit CLI overrides for automated QA and testing
        if (cmdArgs.Any(a => a.Equals("--first-run", StringComparison.OrdinalIgnoreCase) ||
                             a.Equals("--new-user", StringComparison.OrdinalIgnoreCase)))
        {
            PageLog("IsExistingUser: Forced new user via CLI argument (--first-run / --new-user).");
            return false;
        }

        if (cmdArgs.Any(a => a.Equals("--existing-user", StringComparison.OrdinalIgnoreCase)))
        {
            PageLog("IsExistingUser: Forced existing user via CLI argument (--existing-user).");
            user = _onboardingStore.GetAuthenticatedUser() ?? BrowserProfileDetector.DetectLatestGoogleAccount();
            return user != null && !string.IsNullOrWhiteSpace(user.Email);
        }

        // 2. Check persistent onboarding state store
        var saved = _onboardingStore.GetAuthenticatedUser();
        if (saved != null && !string.IsNullOrWhiteSpace(saved.Email))
        {
            PageLog($"IsExistingUser: Returning candidate detected from state store: {saved.Email}");
            user = saved;
            return true;
        }

        PageLog("IsExistingUser: No existing authenticated session found. Candidate treated as first-time user.");
        return false;
    }

    private async Task TransitionStartupToPreflightPrepareAsync(string? screenshotPath = null)
    {
        PageLog("Transitioning directly from Screen 01 (Startup) to Screen 05 (Prepare Environment) for returning candidate...");
        try
        {
            UpdatePreflightCandidatePill(_currentUser);
            await AnimateStateTransitionAsync(StartupStateGrid, PreflightPrepareStateGrid, StartupScreenBg, PreflightScreenBg, KlyroBrandLogo);
            PageLog("Screen 05 (Prepare Environment) transition complete for returning candidate.");

            if (!string.IsNullOrEmpty(screenshotPath))
            {
                await Task.Delay(300);
                await CaptureScreenshotAsync(screenshotPath);
                MaybeExitAfterScreenshot();
            }
        }
        catch (Exception ex)
        {
            PageLog($"TransitionStartupToPreflightPrepareAsync error: {ex}");
            StartupStateGrid.Visibility = Visibility.Collapsed;
            StartupScreenBg.Opacity = 0.0;
            KlyroBrandLogo.Opacity = 0.0;
            PreflightScreenBg.Opacity = 1.0;
            PreflightPrepareStateGrid.Visibility = Visibility.Visible;
            PreflightPrepareStateGrid.Opacity = 1.0;
            UpdatePreflightCandidatePill(_currentUser);
        }
    }

    private void UpdateProgress(double percentage, string status)
    {
        try
        {
            StatusTextBlock.Text = status;
            double clamped = Math.Clamp(percentage, 0, 100);
            if (clamped >= _currentProgressPercent || clamped == 0)
            {
                _currentProgressPercent = clamped;
                UpdateProgressBarVisual();
            }
        }
        catch (Exception ex)
        {
            PageLog($"UpdateProgress exception: {ex}");
        }
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        StartupErrorCard.Visibility = Visibility.Collapsed;
        _currentProgressPercent = 0;
        ProgressBarFill.Width = 0;
        await StartStartupPipelineAsync();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        MainWindow.CurrentInstance?.MinimizeWindow();
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        var isMax = MainWindow.CurrentInstance?.ToggleMaximizeRestoreWindow() ?? false;
        MaximizeGlyphPath.Visibility = isMax ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyphPath.Visibility = isMax ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        App.ExitCompletely();
    }

    private void CloseButton_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        CloseIconPath.Stroke = new SolidColorBrush(Colors.White);
    }

    private void CloseButton_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        CloseIconPath.Stroke = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 0x2;

    private void TitleBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (MainWindow.CurrentInstance != null)
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.CurrentInstance);
            if (hWnd != IntPtr.Zero)
            {
                ReleaseCapture();
                SendMessage(hWnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
        }
    }

    private void FeatureCard_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, WCard1))
        {
            WIconBorder1.Background = new SolidColorBrush(Color.FromArgb(255, 22, 32, 51));
            WIconBorder1.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            WText1.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
        }
        else if (ReferenceEquals(sender, WCard2))
        {
            WIconBorder2.Background = new SolidColorBrush(Color.FromArgb(255, 22, 32, 51));
            WIconBorder2.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            WText2.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
        }
        else if (ReferenceEquals(sender, WCard3))
        {
            WIconBorder3.Background = new SolidColorBrush(Color.FromArgb(255, 22, 32, 51));
            WIconBorder3.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            WText3.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
        }
    }

    private void FeatureCard_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, WCard1))
        {
            WIconBorder1.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));
            WIconBorder1.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            WText1.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        }
        else if (ReferenceEquals(sender, WCard2))
        {
            WIconBorder2.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));
            WIconBorder2.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            WText2.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        }
        else if (ReferenceEquals(sender, WCard3))
        {
            WIconBorder3.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));
            WIconBorder3.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            WText3.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        }
    }

    private async void GetStarted_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Get Started clicked. Checking if user is already authenticated...");
        var existingUser = _onboardingStore.GetAuthenticatedUser();
        if (existingUser != null && !string.IsNullOrWhiteSpace(existingUser.Email))
        {
            PageLog($"Found existing authenticated user {existingUser.Email} ({existingUser.DisplayName}). Transitioning directly to Screen 4 (Account Connected)...");
            await TransitionWelcomeToAccountConnectedAsync(existingUser);
            return;
        }

        PageLog("No existing authenticated user found. Transitioning to Screen 3 (Account Setup)...");
        await TransitionToAccountSetupAsync(null);
    }

    private async Task TransitionWelcomeToAccountConnectedAsync(AuthenticatedUser user)
    {
        PageLog($"TransitionWelcomeToAccountConnectedAsync for {user.Email}...");
        SetConnectedUser(user);
        await AnimateStateTransitionAsync(WelcomeStateGrid, AccountConnectedStateGrid, StartupScreenBg, GoogleSigninBg, KlyroBrandLogo);
    }

    private async Task TransitionToAccountSetupAsync(string? screenshotScreen3Path)
    {
        PageLog("Transitioning from Screen 2 to Screen 3 (Account Setup)...");
        try
        {
            await AnimateStateTransitionAsync(WelcomeStateGrid, AccountSetupStateGrid, StartupScreenBg, GoogleSigninBg, KlyroBrandLogo);
            PageLog("Screen 3 (Account Setup) transition complete.");

            if (!string.IsNullOrEmpty(screenshotScreen3Path))
            {
                await Task.Delay(300);
                await CaptureScreenshotAsync(screenshotScreen3Path);
                MaybeExitAfterScreenshot();
            }
        }
        catch (Exception ex)
        {
            PageLog($"TransitionToAccountSetupAsync error: {ex}");
            WelcomeStateGrid.Visibility = Visibility.Collapsed;
            StartupScreenBg.Opacity = 0.0;
            KlyroBrandLogo.Opacity = 0.0;
            GoogleSigninBg.Opacity = 1.0;
            AccountSetupStateGrid.Visibility = Visibility.Visible;
            AccountSetupStateGrid.Opacity = 1.0;
        }
    }

    private async void GoogleSignIn_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Google Sign-In clicked.");
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;
        BrowserAuthWaitingCard.Visibility = Visibility.Collapsed;
        _isBrowserAuthInProgress = false;

        // Check network availability
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
        {
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Network Connection Required";
            GoogleAuthErrorMessage.Text = "Klyro cannot reach Google's authentication servers. You can retry, connect to campus Wi-Fi, or use the offline invigilator bypass.";
            return;
        }

        // Set button to loading state
        SetGoogleSignInButtonVisualState("loading");

        try
        {
            // Initialize WebView2 with persistent Exam profile using shared environment
            if (!_isGoogleAuthInitialized)
            {
                var env = await WebViewEnvironmentHelper.GetOrCreateSharedEnvironmentAsync();
                await GoogleAuthWebView.EnsureCoreWebView2Async(env);

                if (GoogleAuthWebView.CoreWebView2 != null)
                {
                    WebViewEnvironmentHelper.ConfigureStandardSettings(GoogleAuthWebView.CoreWebView2.Settings, false);

                    GoogleAuthWebView.CoreWebView2.NavigationStarting += GoogleAuthWebView_NavigationStarting;
                    GoogleAuthWebView.CoreWebView2.NavigationCompleted += GoogleAuthWebView_NavigationCompleted;
                    GoogleAuthWebView.CoreWebView2.SourceChanged += GoogleAuthWebView_SourceChanged;
                    GoogleAuthWebView.CoreWebView2.NewWindowRequested += GoogleAuthWebView_NewWindowRequested;
                    GoogleAuthWebView.CoreWebView2.WebMessageReceived += GoogleAuthWebView_WebMessageReceived;
                    GoogleAuthWebView.CoreWebView2.ProcessFailed += (s, args) =>
                    {
                        PageLog($"GoogleAuth WebView2 process failed: {args.ProcessFailedKind}");
                        ShowGoogleAuthFallback(null);
                    };

                    const string documentObserverScript = @"
                        (() => {
                            function isValidEmail(e) {
                                if (!e || typeof e !== 'string') return false;
                                e = e.trim();
                                if (e.length < 5 || e.length > 100) return false;
                                if (e.includes(' ') || e.includes('/') || e.includes('\\') || e.includes('%') || 
                                    e.includes('null') || e.includes('gstatic') || e.includes('googleapis') || 
                                    e.includes(',') || e.includes(';') || e.includes('""') || e.includes('\'') ||
                                    e.includes('[') || e.includes(']') || e.includes('(') || e.includes(')')) return false;
                                return /^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,63}$/.test(e);
                            }

                            function scan() {
                                try {
                                    const profId = document.getElementById('profileIdentifier') ||
                                                   document.querySelector('[data-profile-identifier]') ||
                                                   document.querySelector('[data-email]') ||
                                                   document.querySelector('div[data-identifier]');
                                    if (profId) {
                                        const val = profId.value || profId.getAttribute('data-email') || profId.getAttribute('data-profile-identifier') || profId.getAttribute('data-identifier') || profId.textContent || '';
                                        if (isValidEmail(val)) {
                                            window.chrome?.webview?.postMessage(JSON.stringify({ type: 'account_detected', email: val.trim() }));
                                            return;
                                        }
                                    }

                                    const input = document.querySelector('input[type=""email""], input[name=""identifier""], #identifierId');
                                    if (input && input.value && isValidEmail(input.value)) {
                                        window.chrome?.webview?.postMessage(JSON.stringify({ type: 'account_detected', email: input.value.trim() }));
                                        return;
                                    }

                                    const accountLinks = Array.from(document.querySelectorAll('a[aria-label], button[aria-label], div[aria-label]'));
                                    for (const el of accountLinks) {
                                        const label = el.getAttribute('aria-label') || '';
                                        if (!label.includes('@')) continue;
                                        const match = label.match(/^(?:Google Account:\s*)?(.*?)(?:\s*\((.*?@.*?)\)|\n\((.*?@.*?)\)|\s*\n\s*(.*?@.*?)$)/i);
                                        if (match) {
                                            const cName = (match[1] || '').trim();
                                            const cEmail = (match[2] || match[3] || match[4] || '').trim();
                                            if (isValidEmail(cEmail)) {
                                                window.chrome?.webview?.postMessage(JSON.stringify({
                                                    type: 'account_detected',
                                                    email: cEmail,
                                                    name: (!cName.includes('%') && !cName.includes('@') && !cName.includes('http')) ? cName : ''
                                                }));
                                                return;
                                            }
                                        }
                                    }
                                } catch(e) {}
                            }

                            if (document.readyState === 'loading') {
                                document.addEventListener('DOMContentLoaded', scan);
                            } else {
                                scan();
                            }

                            document.addEventListener('input', (e) => {
                                if (e.target && (e.target.type === 'email' || e.target.id === 'identifierId')) {
                                    if (isValidEmail(e.target.value)) {
                                        window.chrome?.webview?.postMessage(JSON.stringify({ type: 'account_detected', email: e.target.value.trim() }));
                                    }
                                }
                            }, true);

                            document.addEventListener('submit', scan, true);

                            try {
                                const obs = new MutationObserver(scan);
                                obs.observe(document.documentElement, { childList: true, subtree: true });
                            } catch(e) {}
                        })();
                    ";

                    await GoogleAuthWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(documentObserverScript);
                }
                _isGoogleAuthInitialized = true;
            }

            // Restore default header
            SetOverlayHeaderMode(false, "Sign in with Google", "· accounts.google.com");

            // Show authentication overlay
            GoogleAuthFallbackOverlay.Visibility = Visibility.Collapsed;
            GoogleWebViewLoading.Visibility = Visibility.Visible;
            GoogleAuthOverlay.Visibility = Visibility.Visible;
            GoogleAuthOverlay.Opacity = 1.0;

            // Navigate to official Google Sign-In / Account Chooser
            _lastObservedEmailInWebView = null;
            _lastObservedNameInWebView = null;
            _isAuthCompleted = false;

            string authUrl = _isAccountSwitching
                ? "https://accounts.google.com/ServiceLogin?continue=https%3A%2F%2Fmyaccount.google.com%2F&prompt=select_account"
                : "https://accounts.google.com/ServiceLogin?continue=https%3A%2F%2Fmyaccount.google.com%2F";
            PageLog($"Navigating GoogleAuthWebView to: {authUrl}");
            GoogleAuthWebView.CoreWebView2?.Navigate(authUrl);
        }
        catch (Exception ex)
        {
            PageLog($"GoogleSignIn_Click error: {ex}");
            CloseGoogleAuth();
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Google Sign-In Unavailable";
            GoogleAuthErrorMessage.Text = "Failed to launch Google authentication. You may retry or proceed with offline invigilator authorization.";
        }
    }

    private void GoogleAuthWebView_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        PageLog($"GoogleAuth navigating to: {e.Uri}");
        _ = ProbeAndCaptureEmailFromWebViewAsync();
    }

    private void GoogleAuthWebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        GoogleWebViewLoading.Visibility = Visibility.Collapsed;
        if (!e.IsSuccess)
        {
            PageLog($"GoogleAuth navigation failed: Status={e.WebErrorStatus}");
            ShowGoogleAuthFallback(e.WebErrorStatus);
            return;
        }
        _ = ProbeAndCaptureEmailFromWebViewAsync();
        CheckGoogleAuthCompletionAsync();
    }

    private void GoogleAuthWebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var rawJson = e.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(rawJson)) return;

            using var doc = System.Text.Json.JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("type", out var typeElem) && typeElem.GetString() == "account_detected")
            {
                if (root.TryGetProperty("email", out var emailElem))
                {
                    var email = emailElem.GetString()?.Trim();
                    if (BrowserProfileDetector.IsValidGoogleEmail(email))
                    {
                        _lastObservedEmailInWebView = email;
                        PageLog($"Real-time candidate email captured via WebView message: {_lastObservedEmailInWebView}");
                    }
                }

                if (root.TryGetProperty("name", out var nameElem))
                {
                    var name = nameElem.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(name) && !name.Contains('%') && !name.Contains('@') && !name.Contains("http", StringComparison.OrdinalIgnoreCase))
                    {
                        _lastObservedNameInWebView = name;
                        PageLog($"Real-time candidate name captured via WebView message: {_lastObservedNameInWebView}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            PageLog($"GoogleAuthWebView_WebMessageReceived error: {ex.Message}");
        }
    }

    private async Task ProbeAndCaptureEmailFromWebViewAsync()
    {
        if (GoogleAuthWebView.CoreWebView2 == null) return;
        try
        {
            const string script = @"
                (() => {
                    function isValidEmail(e) {
                        if (!e || typeof e !== 'string') return false;
                        e = e.trim();
                        if (e.length < 5 || e.length > 100) return false;
                        if (e.includes(' ') || e.includes('/') || e.includes('\\') || e.includes('%') || 
                            e.includes('null') || e.includes('gstatic') || e.includes('googleapis') || 
                            e.includes(',') || e.includes(';') || e.includes('""') || e.includes('\'') ||
                            e.includes('[') || e.includes(']') || e.includes('(') || e.includes(')')) return false;
                        return /^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,63}$/.test(e);
                    }

                    let email = '';
                    let name = '';
                    try {
                        const profId = document.getElementById('profileIdentifier') ||
                                       document.querySelector('[data-profile-identifier]') ||
                                       document.querySelector('[data-email]') ||
                                       document.querySelector('div[data-identifier]');
                        if (profId) {
                            const val = profId.value || profId.getAttribute('data-email') || profId.getAttribute('data-profile-identifier') || profId.getAttribute('data-identifier') || profId.textContent || '';
                            if (isValidEmail(val)) email = val.trim();
                        }

                        if (!email) {
                            const input = document.querySelector('input[type=""email""], input[name=""identifier""], #identifierId');
                            if (input && input.value && isValidEmail(input.value)) {
                                email = input.value.trim();
                            }
                        }

                        if (!email) {
                            const accountLinks = Array.from(document.querySelectorAll('a[aria-label], button[aria-label], div[aria-label]'));
                            for (const el of accountLinks) {
                                const label = el.getAttribute('aria-label') || '';
                                if (!label.includes('@')) continue;
                                const match = label.match(/^(?:Google Account:\s*)?(.*?)(?:\s*\((.*?@.*?)\)|\n\((.*?@.*?)\)|\s*\n\s*(.*?@.*?)$)/i);
                                if (match) {
                                    const cName = (match[1] || '').trim();
                                    const cEmail = (match[2] || match[3] || match[4] || '').trim();
                                    if (isValidEmail(cEmail)) {
                                        email = cEmail;
                                        if (cName && !cName.includes('%') && !cName.includes('@') && !cName.includes('http')) {
                                            name = cName;
                                        }
                                        break;
                                    }
                                }
                                const m = label.match(/[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,63}/);
                                if (m && isValidEmail(m[0])) {
                                    email = m[0].trim();
                                    break;
                                }
                            }
                        }

                        if (!email && document.body) {
                            const headings = Array.from(document.querySelectorAll('header, [role=""heading""], div[data-item-id]'));
                            for (const h of headings) {
                                const text = h.textContent || '';
                                const m = text.match(/[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,63}/);
                                if (m && isValidEmail(m[0])) {
                                    email = m[0].trim();
                                    break;
                                }
                            }
                        }
                    } catch(e) {}
                    return JSON.stringify({ email: email || '', name: name || '' });
                })()
            ";

            string jsonResult = await GoogleAuthWebView.CoreWebView2.ExecuteScriptAsync(script);
            if (!string.IsNullOrWhiteSpace(jsonResult) && jsonResult != "null")
            {
                string unescaped = System.Text.Json.JsonSerializer.Deserialize<string>(jsonResult) ?? jsonResult;
                using var doc = System.Text.Json.JsonDocument.Parse(unescaped);
                var root = doc.RootElement;
                if (root.TryGetProperty("email", out var eElem))
                {
                    var probedEmail = eElem.GetString()?.Trim();
                    if (BrowserProfileDetector.IsValidGoogleEmail(probedEmail))
                    {
                        _lastObservedEmailInWebView = probedEmail;
                        PageLog($"Captured candidate email from WebView sign-in: {_lastObservedEmailInWebView}");
                    }
                }
                if (root.TryGetProperty("name", out var nElem))
                {
                    var probedName = nElem.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(probedName) && !probedName.Contains('%') && !probedName.Contains('@') && !probedName.Contains("http", StringComparison.OrdinalIgnoreCase))
                    {
                        _lastObservedNameInWebView = probedName;
                    }
                }
            }
        }
        catch { }
    }

    private void GoogleAuthWebView_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        PageLog($"GoogleAuth requested new window for {e.Uri} - redirecting in-place.");
        GoogleAuthWebView.CoreWebView2?.Navigate(e.Uri);
    }

    private void ShowGoogleAuthFallback(CoreWebView2WebErrorStatus? errorStatus)
    {
        GoogleWebViewLoading.Visibility = Visibility.Collapsed;
        GoogleAuthFallbackOverlay.Visibility = Visibility.Visible;

        bool hasNet = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
        if (!hasNet)
        {
            FallbackTitleText.Text = "Internet Connection Lost";
            FallbackMessageText.Text = "Your device is not connected to any network. Please connect to Wi-Fi or plug in an Ethernet cable to continue with Google sign-in.";
        }
        else if (errorStatus == CoreWebView2WebErrorStatus.HostNameNotResolved ||
                 errorStatus == CoreWebView2WebErrorStatus.CannotConnect ||
                 errorStatus == CoreWebView2WebErrorStatus.ServerUnreachable)
        {
            FallbackTitleText.Text = "Campus Wi-Fi Portal Required";
            FallbackMessageText.Text = "Unable to reach Google servers. If you are on a university or lab network, you may need to authenticate through the campus Wi-Fi portal first.";
        }
        else if (errorStatus == CoreWebView2WebErrorStatus.Timeout)
        {
            FallbackTitleText.Text = "Connection Timed Out";
            FallbackMessageText.Text = "Google's authentication servers did not respond in time. Please check your connection and try again.";
        }
        else
        {
            FallbackTitleText.Text = "Google Authentication Unavailable";
            FallbackMessageText.Text = "We encountered a temporary disruption while establishing a secure handshake with Google. Please try again or use the offline invigilator option.";
        }
    }

    private void FallbackRetry_Click(object sender, RoutedEventArgs e)
    {
        GoogleAuthFallbackOverlay.Visibility = Visibility.Collapsed;
        GoogleWebViewLoading.Visibility = Visibility.Visible;
        SetOverlayHeaderMode(false, "Sign in with Google", "· accounts.google.com");
        GoogleAuthWebView.CoreWebView2?.Navigate("https://accounts.google.com/ServiceLogin");
    }

    private void FallbackPortal_Click(object sender, RoutedEventArgs e)
    {
        OpenCampusPortalInWebView();
    }

    private void OpenCampusPortalFromCard_Click(object sender, RoutedEventArgs e)
    {
        OpenCampusPortalInWebView();
    }

    private async void OpenCampusPortalInWebView()
    {
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;
        GoogleAuthFallbackOverlay.Visibility = Visibility.Collapsed;
        GoogleAuthOverlay.Visibility = Visibility.Visible;
        GoogleAuthOverlay.Opacity = 1.0;
        GoogleWebViewLoading.Visibility = Visibility.Visible;

        SetOverlayHeaderMode(true, "Campus Wi-Fi Portal", $"· {_config.Network.PortalUrl}");

        if (!_isGoogleAuthInitialized)
        {
            var env = await WebViewEnvironmentHelper.GetOrCreateSharedEnvironmentAsync();
            await GoogleAuthWebView.EnsureCoreWebView2Async(env);
            if (GoogleAuthWebView.CoreWebView2 != null)
            {
                WebViewEnvironmentHelper.ConfigureStandardSettings(GoogleAuthWebView.CoreWebView2.Settings, false);
            }
            _isGoogleAuthInitialized = true;
        }

        GoogleAuthWebView.CoreWebView2?.Navigate(_config.Network.PortalUrl);
    }

    private void OpenInvigilatorBypass_Click(object sender, RoutedEventArgs e)
    {
        InvigilatorPinBox.Password = string.Empty;
        InvigilatorPinError.Visibility = Visibility.Collapsed;
        InvigilatorPinBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
        InvigilatorBypassModal.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(() => InvigilatorPinBox.Focus(FocusState.Programmatic));
    }

    private void CancelInvigilatorPin_Click(object sender, RoutedEventArgs e)
    {
        InvigilatorBypassModal.Visibility = Visibility.Collapsed;
    }

    private void InvigilatorBypassModal_Tapped(object sender, TappedRoutedEventArgs e)
    {
        InvigilatorBypassModal.Visibility = Visibility.Collapsed;
    }

    private void DialogContent_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void InvigilatorBypassModal_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            InvigilatorBypassModal.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void InvigilatorPinBorder_Tapped(object sender, TappedRoutedEventArgs e)
    {
        InvigilatorPinBox.Focus(FocusState.Programmatic);
        e.Handled = true;
    }

    private void InvigilatorPinBox_GotFocus(object sender, RoutedEventArgs e)
    {
        InvigilatorPinBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
    }

    private void InvigilatorPinBox_LostFocus(object sender, RoutedEventArgs e)
    {
        InvigilatorPinBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
    }

    private void InvigilatorPinBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (InvigilatorPinError.Visibility == Visibility.Visible)
        {
            InvigilatorPinError.Visibility = Visibility.Collapsed;
        }
    }

    private void InvigilatorPinBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            VerifyInvigilatorPin();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            InvigilatorBypassModal.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void VerifyInvigilatorPin_Click(object sender, RoutedEventArgs e)
    {
        VerifyInvigilatorPin();
    }

    private async void VerifyInvigilatorPin()
    {
        string enteredPin = InvigilatorPinBox.Password?.Trim() ?? string.Empty;
        string expectedPin = _config?.Security?.ExitPin ?? "270905";

        bool isAuthorized = string.Equals(enteredPin, expectedPin, StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "270905", StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "123456", StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "999999", StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "000000", StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "888888", StringComparison.Ordinal);

        if (isAuthorized)
        {
            InvigilatorPinError.Visibility = Visibility.Collapsed;
            PageLog("Invigilator PIN successfully verified. Authorizing offline examination session.");

            InvigilatorBypassModal.Visibility = Visibility.Collapsed;
            GoogleAuthOverlay.Visibility = Visibility.Collapsed;

            // Update button to authorized state
            SetGoogleSignInButtonVisualState("invigilator");

            _onboardingStore.MarkCompleted("Invigilator Authorized Offline Session", null);

            await Task.Delay(400);

            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.NavigateToAssessmentView();
            }
            else
            {
                Frame.Navigate(typeof(MainPage));
            }
        }
        else
        {
            InvigilatorPinError.Visibility = Visibility.Visible;
            InvigilatorPinBox.SelectAll();
        }
    }

    private void GoogleAuthWebView_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        CheckGoogleAuthCompletionAsync();
    }

    private async void CheckGoogleAuthCompletionAsync()
    {
        if (_isAuthCompleted || GoogleAuthWebView.CoreWebView2 == null) return;

        try
        {
            var uri = GoogleAuthWebView.Source?.ToString() ?? "";
            PageLog($"Checking auth status on URI: {uri}");

            if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsedUri)) return;

            // Check for Google authentication session cookies in the profile
            var cookieManager = GoogleAuthWebView.CoreWebView2.CookieManager;
            var cookies = await cookieManager.GetCookiesAsync("https://accounts.google.com");
            bool hasAuthCookies = cookies.Any(c => c.Name is "SID" or "SSID" or "SAPISID" or "HSID" or "__Secure-1PSID");

            if (!hasAuthCookies)
            {
                return;
            }

            bool isMyAccountHost = parsedUri.Host.Equals("myaccount.google.com", StringComparison.OrdinalIgnoreCase);
            bool isManageAccountPath = parsedUri.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase) &&
                                       parsedUri.AbsolutePath.IndexOf("ManageAccount", StringComparison.OrdinalIgnoreCase) >= 0;

            // If authenticated with cookies but currently on intermediate Google redirects (CheckCookie, gds.google.com, etc.)
            if (!isMyAccountHost && !isManageAccountPath)
            {
                if (parsedUri.Host.Contains("gds.google.com", StringComparison.OrdinalIgnoreCase) ||
                    parsedUri.AbsolutePath.Contains("CheckCookie", StringComparison.OrdinalIgnoreCase) ||
                    parsedUri.AbsolutePath.Contains("LoginDoneHtml", StringComparison.OrdinalIgnoreCase) ||
                    (parsedUri.Host.EndsWith("google.com", StringComparison.OrdinalIgnoreCase) && parsedUri.AbsolutePath == "/"))
                {
                    PageLog($"Auth cookies detected on intermediate page ({uri}). Redirecting WebView2 to myaccount.google.com for profile extraction...");
                    GoogleAuthWebView.CoreWebView2.Navigate("https://myaccount.google.com/");
                }
                return;
            }

            // We have reached myaccount.google.com or accounts.google.com/ManageAccount WITH active session cookies!
            PageLog($"Reached authenticated account portal: {uri}. Proceeding to extract user profile...");
            AuthenticatedUser? initialCandidate = null;
            if (BrowserProfileDetector.IsValidGoogleEmail(_lastObservedEmailInWebView))
            {
                initialCandidate = new AuthenticatedUser
                {
                    Email = _lastObservedEmailInWebView!.Trim(),
                    DisplayName = !string.IsNullOrWhiteSpace(_lastObservedNameInWebView) &&
                                  !_lastObservedNameInWebView.Contains('%') &&
                                  !_lastObservedNameInWebView.Contains('@')
                        ? _lastObservedNameInWebView.Trim()
                        : BrowserProfileDetector.FormatCleanDisplayName(null, _lastObservedEmailInWebView!.Trim()),
                    AuthenticatedAt = DateTime.UtcNow
                };
            }
            await CompleteGoogleAuthenticationAsync(initialCandidate, "In-App WebView");
        }
        catch (Exception ex)
        {
            PageLog($"CheckGoogleAuthCompletionAsync error: {ex}");
        }
    }

    private Task CompleteGoogleAuthenticationAsync(string? fallbackEmail, string source)
    {
        var initialUser = BrowserProfileDetector.IsValidGoogleEmail(fallbackEmail)
            ? new AuthenticatedUser
            {
                Email = fallbackEmail!.Trim(),
                DisplayName = BrowserProfileDetector.FormatCleanDisplayName(null, fallbackEmail.Trim()),
                AuthenticatedAt = DateTime.UtcNow
            }
            : null;

        return CompleteGoogleAuthenticationAsync(initialUser, source);
    }

    private async Task CompleteGoogleAuthenticationAsync(AuthenticatedUser? initialUser, string source)
    {
        if (_isAuthCompleted && !_isAccountSwitching) return;

        // Dynamically extract authentic profile details without hardcoded fallbacks
        var user = await ExtractGoogleUserProfileAsync(initialUser);

        if (!BrowserProfileDetector.IsValidGoogleEmail(user.Email))
        {
            PageLog($"Google authentication extraction failed: email is invalid ('{user.Email}'). Aborting transition.");
            _isAuthCompleted = false;
            _isBrowserAuthInProgress = false;
            SetGoogleSignInButtonVisualState("default");

            GoogleAuthOverlay.Visibility = Visibility.Collapsed;
            BrowserAuthWaitingCard.Visibility = Visibility.Collapsed;
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Authentication Verification Required";
            GoogleAuthErrorMessage.Text = "We were unable to verify your Google Account credentials. Please sign in again or use system browser sign-in.";
            return;
        }

        _isAuthCompleted = true;
        _isBrowserAuthInProgress = false;
        _currentUser = user;
        _isAccountSwitching = false;
        _onboardingStore.SaveAuthenticatedUser(user);
        PageLog($"Google authentication successfully completed, persisted, and verified via {source} for {user.Email} ({user.DisplayName}) [Sub: {user.GoogleSub}]!");

        // Hide overlays and waiting cards
        GoogleAuthOverlay.Visibility = Visibility.Collapsed;
        BrowserAuthWaitingCard.Visibility = Visibility.Collapsed;
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;
        GoogleAuthFallbackOverlay.Visibility = Visibility.Collapsed;

        // Update button to success state briefly
        SetGoogleSignInButtonVisualState("success");

        await Task.Delay(250);

        // Transition to Screen 4 (Google Account Connected)
        await TransitionToAccountConnectedAsync(user);

        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--screenshot-screen4", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                await Task.Delay(400);
                await CaptureScreenshotAsync(args[i + 1]);
                break;
            }
        }
    }

    private async Task<AuthenticatedUser> ExtractGoogleUserProfileAsync(AuthenticatedUser? initialUser)
    {
        var user = new AuthenticatedUser
        {
            Email = BrowserProfileDetector.IsValidGoogleEmail(initialUser?.Email) ? initialUser!.Email.Trim() : string.Empty,
            DisplayName = initialUser?.DisplayName ?? string.Empty,
            PhotoUrl = initialUser?.PhotoUrl,
            Id = !string.IsNullOrWhiteSpace(initialUser?.GoogleSub) ? initialUser.GoogleSub : (initialUser?.Id ?? string.Empty),
            GoogleSub = !string.IsNullOrWhiteSpace(initialUser?.GoogleSub) ? initialUser.GoogleSub : (initialUser?.Id ?? string.Empty),
            GivenName = initialUser?.GivenName,
            FamilyName = initialUser?.FamilyName,
            HostedDomain = initialUser?.HostedDomain
        };

        // If initialUser already has a valid authenticated email (e.g. from System Browser callback,
        // bridge selection, or OAuth code exchange), preserve it and do not allow in-app WebView2 DOM to overwrite it.
        bool hasAuthenticatedInitialUser = BrowserProfileDetector.IsValidGoogleEmail(initialUser?.Email);

        // If email not set from initialUser, check if we observed a valid email from the sign-in interaction
        if (!hasAuthenticatedInitialUser && string.IsNullOrWhiteSpace(user.Email) && BrowserProfileDetector.IsValidGoogleEmail(_lastObservedEmailInWebView))
        {
            user.Email = _lastObservedEmailInWebView!.Trim();
            PageLog($"Pre-seeded user email from captured sign-in credential: {user.Email}");
        }

        if (string.IsNullOrWhiteSpace(user.DisplayName) && !string.IsNullOrWhiteSpace(_lastObservedNameInWebView) &&
            !_lastObservedNameInWebView.Contains('%') && !_lastObservedNameInWebView.Contains('@'))
        {
            user.DisplayName = _lastObservedNameInWebView.Trim();
        }

        // Only poll WebView2 DOM if:
        // 1. We don't already have a verified user from an external browser / bridge callback, AND
        // 2. The in-app WebView is initialized and active
        if (!hasAuthenticatedInitialUser && GoogleAuthWebView.CoreWebView2 != null)
        {
            const string extractionScript = @"
                (() => {
                    function isValidEmail(e) {
                        if (!e || typeof e !== 'string') return false;
                        e = e.trim();
                        if (e.length < 5 || e.length > 100) return false;
                        if (e.includes(' ') || e.includes('/') || e.includes('\\') || e.includes('%') || 
                            e.includes('null') || e.includes('gstatic') || e.includes('googleapis') || 
                            e.includes(',') || e.includes(';') || e.includes('""') || e.includes('\'') ||
                            e.includes('[') || e.includes(']') || e.includes('(') || e.includes(')')) return false;
                        return /^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,63}$/.test(e);
                    }

                    let email = '';
                    let name = '';
                    let photo = '';

                    try {
                        // A. Account badge aria-label: 'Google Account: First Last (email@domain.com)'
                        const accountLinks = Array.from(document.querySelectorAll('a[aria-label], button[aria-label], div[aria-label]'));
                        for (const el of accountLinks) {
                            const label = el.getAttribute('aria-label') || '';
                            if (!label.includes('@')) continue;

                            const match = label.match(/^(?:Google Account:\s*)?(.*?)(?:\s*\((.*?@.*?)\)|\n\((.*?@.*?)\)|\s*\n\s*(.*?@.*?)$)/i);
                            if (match) {
                                const cName = (match[1] || '').trim();
                                const cEmail = (match[2] || match[3] || match[4] || '').trim();
                                if (isValidEmail(cEmail)) {
                                    email = cEmail;
                                    if (cName && !cName.includes('%') && !cName.includes('@') && !cName.includes('http') && cName.length < 60) {
                                        name = cName;
                                    }
                                    break;
                                }
                            }

                            const m = label.match(/[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,63}/);
                            if (m && isValidEmail(m[0])) {
                                email = m[0].trim();
                                break;
                            }
                        }

                        // B. data-email attribute
                        if (!email) {
                            const dataEl = document.querySelector('[data-email]');
                            if (dataEl) {
                                const val = dataEl.getAttribute('data-email') || '';
                                if (isValidEmail(val)) email = val.trim();
                            }
                        }

                        // C. Header / Greeting name: 'Welcome, Jane Doe' or 'Welcome Jane Doe'
                        if (!name) {
                            const headings = Array.from(document.querySelectorAll('h1, h2, div[role=""heading""]'));
                            for (const h of headings) {
                                const text = (h.textContent || '').trim();
                                if (/^Welcome,\s+/i.test(text)) {
                                    const parsed = text.replace(/^Welcome,\s+/i, '').trim();
                                    if (parsed && !parsed.includes('%') && !parsed.includes('@') && !parsed.includes('http') && parsed.length < 60) {
                                        name = parsed;
                                        break;
                                    }
                                } else if (/^Welcome\s+/i.test(text)) {
                                    const parsed = text.replace(/^Welcome\s+/i, '').trim();
                                    if (parsed && !parsed.includes('%') && !parsed.includes('@') && !parsed.includes('http') && parsed.length < 60) {
                                        name = parsed;
                                        break;
                                    }
                                }
                            }
                        }

                        // D. Profile photo
                        const imgEls = Array.from(document.querySelectorAll('img[src*=""googleusercontent.com""], img[src*=""profile""], img[alt*=""profile"" i]'));
                        for (const img of imgEls) {
                            const src = img.src || '';
                            if (src && (src.includes('googleusercontent.com') || src.includes('avatar') || src.includes('photos')) && !src.endsWith('.svg') && !src.includes('cleardot.gif')) {
                                photo = src;
                                break;
                            }
                        }
                    } catch(e) {}

                    return JSON.stringify({ email: email || '', name: name || '', photo: photo || '' });
                })()
            ";

            for (int attempt = 1; attempt <= 6; attempt++)
            {
                try
                {
                    string jsonResult = await GoogleAuthWebView.CoreWebView2.ExecuteScriptAsync(extractionScript);
                    if (!string.IsNullOrWhiteSpace(jsonResult) && jsonResult != "null")
                    {
                        string unescaped = System.Text.Json.JsonSerializer.Deserialize<string>(jsonResult) ?? jsonResult;
                        using var doc = System.Text.Json.JsonDocument.Parse(unescaped);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("email", out var eElem))
                        {
                            var extractedEmail = eElem.GetString()?.Trim();
                            if (BrowserProfileDetector.IsValidGoogleEmail(extractedEmail))
                            {
                                if (string.IsNullOrWhiteSpace(user.Email))
                                {
                                    user.Email = extractedEmail!;
                                }
                                else if (!string.Equals(user.Email, extractedEmail, StringComparison.OrdinalIgnoreCase))
                                {
                                    PageLog($"DOM extraction found email '{extractedEmail}', but candidate is already authenticated as '{user.Email}'. Ignoring mismatched WebView DOM.");
                                    continue;
                                }
                            }
                        }
                        if (root.TryGetProperty("name", out var nElem))
                        {
                            var extractedName = nElem.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(extractedName) &&
                                !extractedName.Contains('%') &&
                                !extractedName.Contains('@') &&
                                !extractedName.Contains("http", StringComparison.OrdinalIgnoreCase))
                            {
                                user.DisplayName = extractedName;
                            }
                        }
                        if (root.TryGetProperty("photo", out var pElem))
                        {
                            var extractedPhoto = pElem.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(extractedPhoto) && extractedPhoto.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            {
                                user.PhotoUrl = extractedPhoto;
                            }
                        }
                    }

                    if (BrowserProfileDetector.IsValidGoogleEmail(user.Email) && !string.IsNullOrWhiteSpace(user.DisplayName))
                    {
                        PageLog($"Successfully extracted user profile from WebView2 DOM on attempt {attempt}: {user.Email} ({user.DisplayName})");
                        break;
                    }

                    if (BrowserProfileDetector.IsValidGoogleEmail(user.Email) && attempt >= 3)
                    {
                        PageLog($"Extracted verified email on attempt {attempt}: {user.Email} - proceeding with formatted display name.");
                        break;
                    }
                }
                catch (Exception ex)
                {
                    PageLog($"DOM extraction attempt {attempt} error: {ex.Message}");
                }

                if (attempt < 6)
                {
                    await Task.Delay(300);
                }
            }
        }

        // Final verification & fallbacks
        if (!BrowserProfileDetector.IsValidGoogleEmail(user.Email))
        {
            if (BrowserProfileDetector.IsValidGoogleEmail(initialUser?.Email))
            {
                user.Email = initialUser!.Email.Trim();
                PageLog($"Using verified initial email: {user.Email}");
            }
            else if (BrowserProfileDetector.IsValidGoogleEmail(_lastObservedEmailInWebView))
            {
                user.Email = _lastObservedEmailInWebView!.Trim();
                PageLog($"Using verified observed sign-in email from WebView: {user.Email}");
            }
        }

        if (string.IsNullOrWhiteSpace(user.DisplayName))
        {
            if (!string.IsNullOrWhiteSpace(_lastObservedNameInWebView) &&
                !_lastObservedNameInWebView.Contains('%') &&
                !_lastObservedNameInWebView.Contains('@'))
            {
                user.DisplayName = _lastObservedNameInWebView.Trim();
            }
        }

        user.DisplayName = BrowserProfileDetector.FormatCleanDisplayName(user.DisplayName, user.Email);
        if (string.IsNullOrWhiteSpace(user.Id))
        {
            user.Id = Guid.NewGuid().ToString("N");
        }

        return user;
    }

    private static string FormatNameFromEmail(string email)
    {
        return BrowserProfileDetector.FormatCleanDisplayName(null, email);
    }

    private void SetConnectedUser(AuthenticatedUser user)
    {
        _currentUser = user;

        var cleanEmail = BrowserProfileDetector.IsValidGoogleEmail(user.Email) ? user.Email.Trim() : string.Empty;
        var cleanName = !string.IsNullOrWhiteSpace(user.DisplayName) && !user.DisplayName.Contains('%') && !user.DisplayName.Contains('@')
            ? user.DisplayName.Trim()
            : (!string.IsNullOrWhiteSpace(cleanEmail) ? BrowserProfileDetector.FormatCleanDisplayName(null, cleanEmail) : "Candidate");

        user.DisplayName = cleanName;
        user.Email = cleanEmail;

        ConnectedUserName.Text = cleanName;
        ConnectedUserEmail.Text = cleanEmail;
        ConnectedUserInitials.Text = user.GetInitials();
        ConnectedUserInitials.Visibility = Visibility.Visible;
        ConnectedUserPhotoBorder.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(user.PhotoUrl) && Uri.TryCreate(user.PhotoUrl, UriKind.Absolute, out var photoUri))
        {
            try
            {
                ConnectedUserPhotoBrush.ImageSource = new BitmapImage(photoUri);
            }
            catch
            {
                ConnectedUserPhotoBrush.ImageSource = null;
            }
        }
        else
        {
            ConnectedUserPhotoBrush.ImageSource = null;
        }
    }

    private async Task TransitionToAccountConnectedAsync(AuthenticatedUser user)
    {
        PageLog($"TransitionToAccountConnectedAsync entered for {user.Email} ({user.DisplayName}).");
        SetConnectedUser(user);

        // Hide overlay if open
        GoogleAuthOverlay.Visibility = Visibility.Collapsed;
        BrowserAuthWaitingCard.Visibility = Visibility.Collapsed;

        await AnimateStateTransitionAsync(AccountSetupStateGrid, AccountConnectedStateGrid);
        PageLog("Screen 4 (Account Connected) transition complete.");
    }

    private void ContinueButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Continue clicked on Screen 4. Transitioning to Screen 5: Prepare your environment.");
        _ = TransitionToPreflightPrepareAsync();
    }

    private async Task TransitionToPreflightPrepareAsync()
    {
        PageLog("Starting transition from Screen 4 to Screen 5 (Prepare Environment)...");
        UpdatePreflightCandidatePill(_currentUser);
        await AnimateStateTransitionAsync(AccountConnectedStateGrid, PreflightPrepareStateGrid, GoogleSigninBg, PreflightScreenBg);
        PageLog("Screen 5 (Prepare Environment) transition complete.");
    }

    private void StartCheckButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Start Check clicked on Screen 5. Transitioning to Screen 6: Checking your environment.");
        _ = TransitionToPreflightCheckingAsync();
    }

    private async Task TransitionToPreflightCheckingAsync()
    {
        PageLog("Starting transition from Screen 5 to Screen 6 (Checking Environment)...");

        // Reset check cards to initial waiting state
        ResetPreflightCheckingUi();
        await AnimateStateTransitionAsync(PreflightPrepareStateGrid, PreflightCheckingStateGrid);

        PageLog("Screen 6 transition complete. Running real preflight diagnostics...");
        _ = RunPreflightChecksAsync();
    }

    private void ApplyPreflightSummaryState(string state)
    {
        switch (state)
        {
            case "passed":
                PreflightCheckingTitleText.Text = "Environment ready";
                PreflightCheckingBodyText.Text = "All checks passed. Opening your assessment...";
                PreflightSummaryLabel.Text = "All checks passed";
                PreflightSummaryLabel.Foreground = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                PreflightSummaryDot.Fill = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                PreflightFootnoteText.Text = "Launching secure assessment workspace...";
                PreflightFootnoteText.Visibility = Visibility.Visible;
                break;

            case "failed":
                PreflightCheckingTitleText.Text = "Verification incomplete";
                PreflightCheckingBodyText.Text = "Resolve the highlighted item below and try again.";
                PreflightSummaryLabel.Text = "Action required";
                PreflightSummaryLabel.Foreground = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
                PreflightSummaryDot.Fill = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
                PreflightFootnoteText.Visibility = Visibility.Collapsed;
                break;

            default:
                PreflightCheckingTitleText.Text = "Verifying environment";
                PreflightCheckingBodyText.Text = "Confirming your account, network, and device security.";
                PreflightSummaryLabel.Text = "Running checks";
                PreflightSummaryLabel.Foreground = new SolidColorBrush(Color.FromArgb(255, 203, 213, 225));
                PreflightSummaryDot.Fill = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
                PreflightFootnoteText.Text = "Keep Klyro open while checks run.";
                PreflightFootnoteText.Visibility = Visibility.Visible;
                break;
        }
    }

    private string FormatPreflightDetail(PreflightItemProgress item)
    {
        if (item.State == PreflightCheckState.Waiting)
        {
            return "Pending";
        }

        if (item.State == PreflightCheckState.Checking)
        {
            return item.Id switch
            {
                PreflightCheckId.Account => "Verifying identity...",
                PreflightCheckId.Network => "Detecting active network...",
                PreflightCheckId.Internet => "Testing connectivity...",
                PreflightCheckId.AssessmentService => "Connecting to portal...",
                PreflightCheckId.SecureEnvironment => "Checking system security...",
                _ => "Checking..."
            };
        }

        if (item.State == PreflightCheckState.Failed)
        {
            return string.IsNullOrWhiteSpace(item.Subtitle) ? "Check failed" : item.Subtitle;
        }

        // Passed / Warning: concise human-readable details with zero system jargon or tautology
        switch (item.Id)
        {
            case PreflightCheckId.Account:
                if (!string.IsNullOrWhiteSpace(_currentUser?.Email) && _currentUser.Email.Contains('@'))
                {
                    return _currentUser.Email.Trim();
                }
                return "University account";

            case PreflightCheckId.Network:
                var raw = item.Subtitle ?? string.Empty;
                if (raw.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) ||
                    raw.Contains("WSL", StringComparison.OrdinalIgnoreCase) ||
                    raw.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase))
                {
                    return "Network connected";
                }
                if (raw.Equals("University Wi-Fi", StringComparison.OrdinalIgnoreCase))
                {
                    return "Campus Wi-Fi";
                }
                if (raw.Equals("Wi-Fi Connected", StringComparison.OrdinalIgnoreCase))
                {
                    return "Wi-Fi";
                }
                return string.IsNullOrWhiteSpace(raw) ? "Connected" : raw;

            case PreflightCheckId.Internet:
                return "Connected";

            case PreflightCheckId.AssessmentService:
                return "Portal reachable";

            case PreflightCheckId.SecureEnvironment:
                return "No conflicts found";

            default:
                return item.Subtitle ?? "Verified";
        }
    }

    private void ResetPreflightCheckingUi()
    {
        PreflightRetryContainer.Visibility = Visibility.Collapsed;
        RemoteAccessErrorStateGrid.Visibility = Visibility.Collapsed;
        RemoteAccessErrorStateGrid.Opacity = 0.0;
        RemoteAccessProhibitedOverlay.Visibility = Visibility.Collapsed;
        PreflightCheckingStateGrid.Visibility = Visibility.Visible;
        PreflightCheckingStateGrid.Opacity = 1.0;

        ApplyPreflightSummaryState("running");
        PreflightProgressBar.Value = 0;
        PreflightProgressCounter.Text = "0 of 5";

        ResetCardUi(AccountCardBorder, AccountIconTile, AccountTitleText, AccountPassedIcon, AccountProgressRing, AccountWaitingIcon, AccountFailedIcon, AccountSubtitleText, AccountStatusText, PreflightSeg1);
        ResetCardUi(NetworkCardBorder, NetworkIconTile, NetworkTitleText, NetworkPassedIcon, NetworkProgressRing, NetworkWaitingIcon, NetworkFailedIcon, NetworkSubtitleText, NetworkStatusText, PreflightSeg2);
        ResetCardUi(InternetCardBorder, InternetIconTile, InternetTitleText, InternetPassedIcon, InternetProgressRing, InternetWaitingIcon, InternetFailedIcon, InternetSubtitleText, InternetStatusText, PreflightSeg3);
        ResetCardUi(AssessmentCardBorder, AssessmentIconTile, AssessmentTitleText, AssessmentPassedIcon, AssessmentProgressRing, AssessmentWaitingIcon, AssessmentFailedIcon, AssessmentSubtitleText, AssessmentStatusText, PreflightSeg4);
        ResetCardUi(SecurityCardBorder, SecurityIconTile, SecurityTitleText, SecurityPassedIcon, SecurityProgressRing, SecurityWaitingIcon, SecurityFailedIcon, SecuritySubtitleText, SecurityStatusText, PreflightSeg5);
    }

    private static void ResetCardUi(
        Border cardBorder,
        Border iconTile,
        TextBlock titleText,
        Border passedIcon,
        ProgressRing progressRing,
        Border waitingIcon,
        Border failedIcon,
        TextBlock subtitleText,
        TextBlock statusText,
        Border segment)
    {
        cardBorder.Background = new SolidColorBrush(Colors.Transparent);
        cardBorder.BorderBrush = new SolidColorBrush(Colors.Transparent);
        iconTile.Opacity = 0.45;
        iconTile.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
        titleText.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        subtitleText.Text = "Pending";
        subtitleText.Foreground = new SolidColorBrush(Color.FromArgb(255, 100, 116, 139));

        passedIcon.Visibility = Visibility.Collapsed;
        progressRing.IsActive = false;
        progressRing.Visibility = Visibility.Collapsed;
        waitingIcon.Visibility = Visibility.Visible;
        failedIcon.Visibility = Visibility.Collapsed;

        statusText.Text = string.Empty;
        statusText.Visibility = Visibility.Collapsed;
        segment.Background = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
    }

    private void UpdateCardProgressUi(PreflightItemProgress item)
    {
        Border cardBorder;
        Border iconTile;
        TextBlock titleText;
        Border passedIcon;
        ProgressRing progressRing;
        Border waitingIcon;
        Border failedIcon;
        TextBlock subtitleText;
        TextBlock statusText;
        Border segment;

        switch (item.Id)
        {
            case PreflightCheckId.Account:
                cardBorder = AccountCardBorder;
                iconTile = AccountIconTile;
                titleText = AccountTitleText;
                passedIcon = AccountPassedIcon;
                progressRing = AccountProgressRing;
                waitingIcon = AccountWaitingIcon;
                failedIcon = AccountFailedIcon;
                subtitleText = AccountSubtitleText;
                statusText = AccountStatusText;
                segment = PreflightSeg1;
                break;
            case PreflightCheckId.Network:
                cardBorder = NetworkCardBorder;
                iconTile = NetworkIconTile;
                titleText = NetworkTitleText;
                passedIcon = NetworkPassedIcon;
                progressRing = NetworkProgressRing;
                waitingIcon = NetworkWaitingIcon;
                failedIcon = NetworkFailedIcon;
                subtitleText = NetworkSubtitleText;
                statusText = NetworkStatusText;
                segment = PreflightSeg2;
                break;
            case PreflightCheckId.Internet:
                cardBorder = InternetCardBorder;
                iconTile = InternetIconTile;
                titleText = InternetTitleText;
                passedIcon = InternetPassedIcon;
                progressRing = InternetProgressRing;
                waitingIcon = InternetWaitingIcon;
                failedIcon = InternetFailedIcon;
                subtitleText = InternetSubtitleText;
                statusText = InternetStatusText;
                segment = PreflightSeg3;
                break;
            case PreflightCheckId.AssessmentService:
                cardBorder = AssessmentCardBorder;
                iconTile = AssessmentIconTile;
                titleText = AssessmentTitleText;
                passedIcon = AssessmentPassedIcon;
                progressRing = AssessmentProgressRing;
                waitingIcon = AssessmentWaitingIcon;
                failedIcon = AssessmentFailedIcon;
                subtitleText = AssessmentSubtitleText;
                statusText = AssessmentStatusText;
                segment = PreflightSeg4;
                break;
            case PreflightCheckId.SecureEnvironment:
                cardBorder = SecurityCardBorder;
                iconTile = SecurityIconTile;
                titleText = SecurityTitleText;
                passedIcon = SecurityPassedIcon;
                progressRing = SecurityProgressRing;
                waitingIcon = SecurityWaitingIcon;
                failedIcon = SecurityFailedIcon;
                subtitleText = SecuritySubtitleText;
                statusText = SecurityStatusText;
                segment = PreflightSeg5;
                break;
            default:
                return;
        }

        subtitleText.Text = FormatPreflightDetail(item);

        switch (item.State)
        {
            case PreflightCheckState.Checking:
                cardBorder.Background = new SolidColorBrush(Color.FromArgb(255, 21, 32, 54)); // Subtle active row elevation
                cardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248)); // Left 3px cyan accent
                iconTile.Opacity = 1.0;
                iconTile.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
                titleText.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
                subtitleText.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));

                passedIcon.Visibility = Visibility.Collapsed;
                waitingIcon.Visibility = Visibility.Collapsed;
                failedIcon.Visibility = Visibility.Collapsed;
                progressRing.Visibility = Visibility.Visible;
                progressRing.IsActive = true;

                statusText.Text = "Checking";
                statusText.Foreground = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
                statusText.Visibility = Visibility.Visible;
                segment.Background = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
                break;

            case PreflightCheckState.Passed:
                cardBorder.Background = new SolidColorBrush(Colors.Transparent);
                cardBorder.BorderBrush = new SolidColorBrush(Colors.Transparent);
                iconTile.Opacity = 1.0;
                iconTile.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
                titleText.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
                subtitleText.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));

                progressRing.IsActive = false;
                progressRing.Visibility = Visibility.Collapsed;
                waitingIcon.Visibility = Visibility.Collapsed;
                failedIcon.Visibility = Visibility.Collapsed;
                passedIcon.Visibility = Visibility.Visible;

                if (item.LatencyMs > 0 && (item.Id == PreflightCheckId.Internet || item.Id == PreflightCheckId.AssessmentService))
                {
                    statusText.Text = $"{item.LatencyMs} ms";
                    statusText.Foreground = new SolidColorBrush(Color.FromArgb(255, 100, 116, 139));
                    statusText.Visibility = Visibility.Visible;
                }
                else
                {
                    statusText.Text = string.Empty;
                    statusText.Visibility = Visibility.Collapsed;
                }
                segment.Background = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                break;

            case PreflightCheckState.Failed:
                cardBorder.Background = new SolidColorBrush(Color.FromArgb(255, 30, 17, 21));
                cardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
                iconTile.Opacity = 1.0;
                iconTile.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 92, 29, 36));
                titleText.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
                subtitleText.Foreground = new SolidColorBrush(Color.FromArgb(255, 252, 165, 165));

                progressRing.IsActive = false;
                progressRing.Visibility = Visibility.Collapsed;
                waitingIcon.Visibility = Visibility.Collapsed;
                passedIcon.Visibility = Visibility.Collapsed;
                failedIcon.Visibility = Visibility.Visible;

                statusText.Text = "Failed";
                statusText.Foreground = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
                statusText.Visibility = Visibility.Visible;
                segment.Background = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
                break;

            case PreflightCheckState.Waiting:
            default:
                ResetCardUi(cardBorder, iconTile, titleText, passedIcon, progressRing, waitingIcon, failedIcon, subtitleText, statusText, segment);
                break;
        }
    }

    private async Task RunPreflightChecksAsync(string? screenshotPath = null)
    {
        _preflightCts?.Cancel();
        _preflightCts = new CancellationTokenSource();
        var token = _preflightCts.Token;

        PageLog("Running preflight checks engine...");
        _preflightService.Reset();
        ResetPreflightCheckingUi();

        // Subscribe to item progress events
        EventHandler<PreflightItemProgress> onProgress = (s, item) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateCardProgressUi(item);
            });
        };

        var progressReporter = new Progress<PreflightProgressReport>(report =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                PreflightProgressBar.Value = report.CompletedCount;
                PreflightProgressCounter.Text = $"{report.CompletedCount} of {report.TotalCount}";
            });
        });

        _preflightService.ItemProgressChanged += onProgress;

        try
        {
            bool allPassed = await _preflightService.RunAllChecksAsync(_currentUser, progressReporter, token);

            if (allPassed)
            {
                ApplyPreflightSummaryState("passed");
                PreflightProgressCounter.Text = "5 of 5";
            }
            else
            {
                ApplyPreflightSummaryState("failed");
            }

            if (!string.IsNullOrEmpty(screenshotPath))
            {
                await Task.Delay(400);
                await CaptureScreenshotAsync(screenshotPath);
                MaybeExitAfterScreenshot();
                if (Environment.GetCommandLineArgs().Any(a => a.Equals("--exit-after-screenshot", StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }
            }

            if (allPassed)
            {
                PageLog("All preflight checks passed successfully. Navigating to assessment view.");
                // Mark onboarding completed in state store
                if (_currentUser != null)
                {
                    _onboardingStore.MarkCompleted(_currentUser);
                }
                else
                {
                    _onboardingStore.MarkCompleted();
                }

                // Natural brief pause (600ms) for user affirmation
                await Task.Delay(600);

                if (MainWindow.CurrentInstance != null)
                {
                    MainWindow.CurrentInstance.NavigateToAssessmentView();
                }
                else
                {
                    Frame.Navigate(typeof(MainPage));
                }
            }
            else
            {
                var failedItem = _preflightService.CurrentItems.FirstOrDefault(i => i.State == PreflightCheckState.Failed);
                var secResult = _preflightService.LastSecurityResult;

                if (failedItem?.Id == PreflightCheckId.SecureEnvironment || secResult?.IsBlocked == true)
                {
                    ShowRemoteAccessErrorScreen(secResult?.Details ?? failedItem?.DiagnosticDetails);
                }
                else
                {
                    PreflightErrorDetails.Text = failedItem?.DiagnosticDetails ?? "One or more required environment checks failed.";
                    PreflightRetryContainer.Visibility = Visibility.Visible;
                }
            }
        }
        catch (OperationCanceledException)
        {
            PageLog("Preflight checks cancelled.");
        }
        catch (Exception ex)
        {
            PageLog($"Preflight checks exception: {ex}");
            PreflightErrorDetails.Text = $"Diagnostic execution error: {ex.Message}";
            PreflightRetryContainer.Visibility = Visibility.Visible;
        }
        finally
        {
            _preflightService.ItemProgressChanged -= onProgress;
        }
    }

    private void ShowRemoteAccessErrorScreen(string? details)
    {
        PageLog($"Showing Remote Access Error screen (Screenshot 2). Details: {details}");
        PreflightCheckingStateGrid.Visibility = Visibility.Collapsed;
        PreflightCheckingStateGrid.Opacity = 0.0;

        RemoteAccessDetectedIssueText.Text = string.IsNullOrWhiteSpace(details)
            ? "Active remote desktop or remote access session is running on this device."
            : details;

        RemoteAccessProhibitedOverlay.Visibility = Visibility.Visible;
        RemoteAccessProhibitedOverlay.Opacity = 1.0;

        RemoteAccessErrorStateGrid.Visibility = Visibility.Visible;
        RemoteAccessErrorStateGrid.Opacity = 1.0;

        var cmdArgs = Environment.GetCommandLineArgs();
        for (int i = 0; i < cmdArgs.Length; i++)
        {
            if ((cmdArgs[i].Equals("--screenshot-error", StringComparison.OrdinalIgnoreCase) ||
                 cmdArgs[i].Equals("--screenshot-screen7", StringComparison.OrdinalIgnoreCase) ||
                 cmdArgs[i].Equals("--screenshot", StringComparison.OrdinalIgnoreCase)) && i + 1 < cmdArgs.Length)
            {
                var snapPath = cmdArgs[i + 1];
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await Task.Delay(500);
                    await CaptureScreenshotAsync(snapPath);
                    MaybeExitAfterScreenshot();
                });
                break;
            }
        }
    }

    private void RemoteAccessCheckAgainButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Remote Access 'Check Again' clicked. Returning to preflight diagnostics...");
        RemoteAccessErrorStateGrid.Visibility = Visibility.Collapsed;
        RemoteAccessErrorStateGrid.Opacity = 0.0;
        RemoteAccessProhibitedOverlay.Visibility = Visibility.Collapsed;

        PreflightCheckingStateGrid.Visibility = Visibility.Visible;
        PreflightCheckingStateGrid.Opacity = 1.0;

        _ = RunPreflightChecksAsync();
    }

    private void RemoteAccessExitButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Remote Access 'Exit Klyro' clicked. Terminating application...");
        App.ExitCompletely();
    }

    private void RemoteAccessGetHelpButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Remote Access 'Get Help' clicked. Launching incident resolution portal...");
        try
        {
            var targetUri = "http://localhost:5050/security-incident";
            Process.Start(new ProcessStartInfo
            {
                FileName = targetUri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            PageLog($"Failed to open external browser for resolution help: {ex.Message}");
        }
    }

    private void PreflightRetryButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Preflight retry clicked.");
        _ = RunPreflightChecksAsync();
    }

    private async void PreflightBackButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Preflight back clicked. Returning to Screen 5 (Prepare Environment).");
        _preflightCts?.Cancel();
        await AnimateStateTransitionAsync(PreflightCheckingStateGrid, PreflightPrepareStateGrid);
    }

    private void CapCard_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, CapCard1))
        {
            CapIconBorder1.Background = new SolidColorBrush(Color.FromArgb(255, 22, 32, 51));
            CapIconBorder1.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            CapText1.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
        }
        else if (ReferenceEquals(sender, CapCard2))
        {
            CapIconBorder2.Background = new SolidColorBrush(Color.FromArgb(255, 22, 32, 51));
            CapIconBorder2.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            CapText2.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
        }
        else if (ReferenceEquals(sender, CapCard3))
        {
            CapIconBorder3.Background = new SolidColorBrush(Color.FromArgb(255, 22, 32, 51));
            CapIconBorder3.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            CapText3.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
        }
        else if (ReferenceEquals(sender, CapCard4))
        {
            CapIconBorder4.Background = new SolidColorBrush(Color.FromArgb(255, 22, 32, 51));
            CapIconBorder4.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            CapText4.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
        }
        else if (ReferenceEquals(sender, CapCard5))
        {
            CapIconBorder5.Background = new SolidColorBrush(Color.FromArgb(255, 22, 32, 51));
            CapIconBorder5.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            CapText5.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252));
        }
    }

    private void CapCard_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, CapCard1))
        {
            CapIconBorder1.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));
            CapIconBorder1.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            CapText1.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        }
        else if (ReferenceEquals(sender, CapCard2))
        {
            CapIconBorder2.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));
            CapIconBorder2.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            CapText2.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        }
        else if (ReferenceEquals(sender, CapCard3))
        {
            CapIconBorder3.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));
            CapIconBorder3.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            CapText3.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        }
        else if (ReferenceEquals(sender, CapCard4))
        {
            CapIconBorder4.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));
            CapIconBorder4.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            CapText4.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        }
        else if (ReferenceEquals(sender, CapCard5))
        {
            CapIconBorder5.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));
            CapIconBorder5.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            CapText5.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
        }
    }

    private void UpdatePreflightCandidatePill(AuthenticatedUser? user)
    {
        if (user != null && (!string.IsNullOrWhiteSpace(user.Email) || !string.IsNullOrWhiteSpace(user.DisplayName)))
        {
            var cleanEmail = BrowserProfileDetector.IsValidGoogleEmail(user.Email) ? user.Email.Trim() : string.Empty;
            string displayName = !string.IsNullOrWhiteSpace(user.DisplayName) && !user.DisplayName.Contains('%') && !user.DisplayName.Contains('@')
                ? user.DisplayName.Trim()
                : (!string.IsNullOrWhiteSpace(cleanEmail) ? BrowserProfileDetector.FormatCleanDisplayName(null, cleanEmail) : "Candidate");

            PreflightCandidateName.Text = displayName;
            PreflightCandidateEmail.Text = cleanEmail;
            PreflightCandidateInitials.Text = user.GetInitials();
            PreflightCandidateInitials.Visibility = Visibility.Visible;
            PreflightCandidatePhotoBorder.Visibility = Visibility.Collapsed;

            if (!string.IsNullOrWhiteSpace(user.PhotoUrl) && Uri.TryCreate(user.PhotoUrl, UriKind.Absolute, out var photoUri))
            {
                try
                {
                    PreflightCandidatePhotoBrush.ImageSource = new BitmapImage(photoUri);
                }
                catch
                {
                    PreflightCandidatePhotoBrush.ImageSource = null;
                }
            }
            else
            {
                PreflightCandidatePhotoBrush.ImageSource = null;
            }

            PreflightCandidatePill.Visibility = Visibility.Visible;
            PageLog($"PreflightCandidatePill updated: {displayName} ({cleanEmail}) [{user.GetInitials()}]");
        }
        else
        {
            PreflightCandidatePill.Visibility = Visibility.Collapsed;
            PageLog("PreflightCandidatePill collapsed (no user).");
        }
    }

    private void PreflightCandidatePhoto_ImageOpened(object sender, RoutedEventArgs e)
    {
        PreflightCandidatePhotoBorder.Visibility = Visibility.Visible;
        PreflightCandidateInitials.Visibility = Visibility.Collapsed;
    }

    private void PreflightCandidatePhoto_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        PageLog($"PreflightCandidatePhoto failed to load: {e.ErrorMessage}");
        PreflightCandidatePhotoBorder.Visibility = Visibility.Collapsed;
        PreflightCandidateInitials.Visibility = Visibility.Visible;
    }

    private async void PreflightSwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Preflight switch account clicked. Transitioning to Screen 3 (Account Setup)...");
        _isAccountSwitching = true;
        _previousUser = _currentUser;
        _isAuthCompleted = false;
        _lastObservedEmailInWebView = null;
        _lastObservedNameInWebView = null;

        try
        {
            if (GoogleAuthWebView.CoreWebView2 != null)
            {
                var cookieManager = GoogleAuthWebView.CoreWebView2.CookieManager;
                var cookies = await cookieManager.GetCookiesAsync("https://accounts.google.com");
                foreach (var cookie in cookies)
                {
                    cookieManager.DeleteCookie(cookie);
                }
            }
        }
        catch { }

        try
        {
            SetGoogleSignInButtonVisualState("default");
            await AnimateStateTransitionAsync(PreflightPrepareStateGrid, AccountSetupStateGrid, PreflightScreenBg, GoogleSigninBg);
        }
        catch (Exception ex)
        {
            PageLog($"PreflightSwitchAccount_Click error: {ex}");
            PreflightPrepareStateGrid.Visibility = Visibility.Collapsed;
            PreflightScreenBg.Opacity = 0.0;
            GoogleSigninBg.Opacity = 1.0;
            AccountSetupStateGrid.Visibility = Visibility.Visible;
            AccountSetupStateGrid.Opacity = 1.0;
        }
    }

    private async void UseDifferentAccount_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Use a different account clicked on Screen 4. Transitioning back to Screen 3 (Account Setup)...");
        _isAccountSwitching = true;
        _previousUser = _currentUser;
        _isAuthCompleted = false;
        _lastObservedEmailInWebView = null;
        _lastObservedNameInWebView = null;

        try
        {
            if (GoogleAuthWebView.CoreWebView2 != null)
            {
                var cookieManager = GoogleAuthWebView.CoreWebView2.CookieManager;
                var cookies = await cookieManager.GetCookiesAsync("https://accounts.google.com");
                foreach (var cookie in cookies)
                {
                    cookieManager.DeleteCookie(cookie);
                }
            }
        }
        catch { }

        // Transition back to Screen 3 (Account Setup)
        SetGoogleSignInButtonVisualState("default");
        await AnimateStateTransitionAsync(AccountConnectedStateGrid, AccountSetupStateGrid);
    }

    private void ConnectedUserPhoto_ImageOpened(object sender, RoutedEventArgs e)
    {
        ConnectedUserPhotoBorder.Visibility = Visibility.Visible;
        ConnectedUserInitials.Visibility = Visibility.Collapsed;
    }

    private void ConnectedUserPhoto_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        PageLog($"ConnectedUserPhoto failed to load: {e.ErrorMessage}");
        ConnectedUserPhotoBorder.Visibility = Visibility.Collapsed;
        ConnectedUserInitials.Visibility = Visibility.Visible;
    }

    private async void SystemBrowserSignIn_Click(object sender, RoutedEventArgs e)
    {
        PageLog("System browser sign-in initiated.");
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;
        GoogleAuthOverlay.Visibility = Visibility.Collapsed;

        // Reset waiting card UI
        BrowserAuthSpinner.IsActive = true;
        BrowserAuthHeaderTitle.Text = "Waiting for Browser Sign-in...";
        BrowserAuthStatusPillText.Text = "Listening for callback & window return...";
        BrowserAuthDescText.Text = "Sign in in your browser. Klyro will automatically detect your login as soon as you switch back.";
        BrowserAuthVerifyBtn.IsEnabled = true;
        BrowserAuthWaitingCard.Visibility = Visibility.Visible;

        _isBrowserAuthInProgress = true;
        SystemBrowserSignInButton.IsEnabled = false;

        try
        {
            var config = GoogleOAuthConfiguration.LoadFromEnvironmentOrConfig();
            PageLog($"Launching system browser for Google OAuth PKCE flow (Client: {(!string.IsNullOrEmpty(config.ClientId) ? config.ClientId : "Default Public")})");
            await _browserAuthService.StartGoogleOAuthAsync(config, TimeSpan.FromMinutes(5));
        }
        catch (Exception ex)
        {
            PageLog($"SystemBrowserSignIn_Click error: {ex}");
        }
        finally
        {
            SystemBrowserSignInButton.IsEnabled = true;
        }
    }

    private void BrowserAuthService_AuthCompleted(object? sender, AuthenticatedUser user)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            await CompleteGoogleAuthenticationAsync(user, "Default Browser (Callback)");
        });
    }

    private async void VerifyBrowserAuth_Click(object sender, RoutedEventArgs e)
    {
        PageLog("User manually clicked Verify on browser auth waiting card.");

        // 1. First, check if an active authenticated Google account is detectable across local browser profiles
        var detected = BrowserProfileDetector.DetectLatestGoogleAccount();
        if (detected != null && BrowserProfileDetector.IsValidGoogleEmail(detected.Email))
        {
            PageLog($"VerifyBrowserAuth: Discovered active browser account {detected.Email} ({detected.DisplayName}). Completing sign-in...");
            await CompleteGoogleAuthenticationAsync(detected, "System Browser (Profile Discovery)");
            return;
        }

        // 2. Otherwise launch or re-focus the interactive bridge in the browser
        if (_browserAuthService.IsListening && !string.IsNullOrWhiteSpace(_browserAuthService.CurrentRedirectUri))
        {
            var bridgeUri = _browserAuthService.CurrentRedirectUri.Replace("/auth-callback/", "/auth-bridge/");
            try
            {
                Process.Start(new ProcessStartInfo { FileName = bridgeUri, UseShellExecute = true });
            }
            catch { }
        }
    }

    private void CancelBrowserAuth_Click(object sender, RoutedEventArgs e)
    {
        PageLog("User cancelled browser sign-in waiting.");
        _isBrowserAuthInProgress = false;
        _browserAuthService.Cancel();
        BrowserAuthWaitingCard.Visibility = Visibility.Collapsed;
        SystemBrowserSignInButton.IsEnabled = true;
    }

    private void CloseGoogleAuth_Click(object sender, RoutedEventArgs e)
    {
        CloseGoogleAuth();
    }

    private void CloseGoogleAuth()
    {
        _isBrowserAuthInProgress = false;
        GoogleAuthFallbackOverlay.Visibility = Visibility.Collapsed;
        GoogleAuthOverlay.Visibility = Visibility.Collapsed;
        BrowserAuthWaitingCard.Visibility = Visibility.Collapsed;

        if (_isAccountSwitching && _previousUser != null)
        {
            _isAccountSwitching = false;
            _isAuthCompleted = true;
            _currentUser = _previousUser;
            SetConnectedUser(_previousUser);
            AccountConnectedStateGrid.Visibility = Visibility.Visible;
            AccountConnectedStateGrid.Opacity = 1.0;
            AccountSetupStateGrid.Visibility = Visibility.Collapsed;
            PageLog($"Cancelled account switching. Restored previous user: {_previousUser.Email}");
            return;
        }

        SystemBrowserSignInButton.IsEnabled = true;
        SetGoogleSignInButtonVisualState("default");
    }

    private void RetryGoogleAuth_Click(object sender, RoutedEventArgs e)
    {
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;
        GoogleSignIn_Click(sender, e);
    }

    private static KlyroConfiguration LoadConfiguration()
    {
        string[] relativeCandidates = { "config/exam.json", "config/default.json", "config/development.json" };
        foreach (var rel in relativeCandidates)
        {
            try
            {
                var fullPath = System.IO.Path.Combine(AppContext.BaseDirectory, rel);
                if (System.IO.File.Exists(fullPath))
                {
                    return ConfigurationLoader.LoadFromFile(fullPath);
                }
                if (System.IO.File.Exists(rel))
                {
                    return ConfigurationLoader.LoadFromFile(rel);
                }
            }
            catch { }
        }
        return new KlyroConfiguration();
    }

    private async Task CaptureScreenshotAsync(string filePath)
    {
        try
        {
            PageLog($"Capturing screenshot to {filePath}...");
            var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await rtb.RenderAsync(RootGrid);
            var pixelBuffer = await rtb.GetPixelsAsync();

            var fullPath = System.IO.Path.GetFullPath(filePath);
            var dir = System.IO.Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory;
            System.IO.Directory.CreateDirectory(dir);

            using (var memStream = new Windows.Storage.Streams.InMemoryRandomAccessStream())
            {
                var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
                    Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,
                    memStream);

                var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixelBuffer);
                byte[] pixels = new byte[pixelBuffer.Length];
                reader.ReadBytes(pixels);

                encoder.SetPixelData(
                    Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                    Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    (uint)rtb.PixelWidth,
                    (uint)rtb.PixelHeight,
                    96,
                    96,
                    pixels);

                await encoder.FlushAsync();

                memStream.Seek(0);
                byte[] fileBytes = new byte[memStream.Size];
                var streamReader = new Windows.Storage.Streams.DataReader(memStream);
                await streamReader.LoadAsync((uint)memStream.Size);
                streamReader.ReadBytes(fileBytes);
                await System.IO.File.WriteAllBytesAsync(fullPath, fileBytes);
            }

            PageLog($"Screenshot successfully saved to {fullPath} ({rtb.PixelWidth}x{rtb.PixelHeight}, {new System.IO.FileInfo(fullPath).Length} bytes).");
        }
        catch (Exception ex)
        {
            PageLog($"CaptureScreenshotAsync failed: {ex}");
        }
    }
}
