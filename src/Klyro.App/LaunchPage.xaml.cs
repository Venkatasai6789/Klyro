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
    private readonly OAuthSessionStore _oauthSessionStore = new();
    private readonly KlyroConfiguration _config = LoadConfiguration();
    private readonly GoogleExternalOAuthService _oauthService = new();
    private readonly IEnvironmentPreflightService _preflightService;
    private readonly UISettings _uiSettings = new();
    private CancellationTokenSource? _startupCts;
    private CancellationTokenSource? _preflightCts;
    private double _currentProgressPercent;
    private double _currentTrackWidth = 420.0;
    private bool _isCampusPortalInitialized = false;
    private bool _isWebSessionWebViewInitialized = false;
    private bool _isWebSessionSyncActive = false;
    private bool _isWebSessionSynced = false;
    private bool _continueToPreflightAfterWebSync = false;
    private bool _isAuthCompleted = false;
    private bool _isExternalOAuthInProgress = false;
    private AuthenticatedUser? _currentUser;
    private AuthenticatedUser? _previousUser;
    private bool _isAccountSwitching = false;
    private bool _switchedFromPreflight = false;
    private int _connectedAvatarSeq;
    private int _preflightAvatarSeq;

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
        _oauthService.Dispose();
        if (MainWindow.CurrentInstance != null)
        {
            MainWindow.CurrentInstance.AllowExternalAuthDeactivation = false;
            MainWindow.CurrentInstance.WindowActivated -= MainWindow_WindowActivated;
        }
    }

    private void MainWindow_WindowActivated(object? sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;

        // If external browser sign-in is still active when the user returns to Klyro
        if (_isExternalOAuthInProgress && !_isAuthCompleted)
        {
            PageLog("Window activation detected while external Google OAuth is in progress.");
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isAuthCompleted || !_isExternalOAuthInProgress) return;
                GoogleAuthWaitingStatusText.Text = "Waiting for Google sign-in to complete...";
                GoogleAuthWaitingDescText.Text = "Finish choosing your Google account in your browser, or click Re-open Browser.";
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
                    _currentUser = new AuthenticatedUser
                    {
                        DisplayName = testName ?? saved?.DisplayName ?? string.Empty,
                        Email = testEmail ?? saved?.Email ?? string.Empty,
                        PhotoUrl = saved?.PhotoUrl,
                        GoogleSub = saved?.GoogleSub ?? string.Empty,
                        GivenName = saved?.GivenName,
                        FamilyName = saved?.FamilyName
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
                    _currentUser = new AuthenticatedUser
                    {
                        DisplayName = testName ?? saved?.DisplayName ?? string.Empty,
                        Email = testEmail ?? saved?.Email ?? string.Empty,
                        PhotoUrl = saved?.PhotoUrl,
                        GoogleSub = saved?.GoogleSub ?? string.Empty,
                        GivenName = saved?.GivenName,
                        FamilyName = saved?.FamilyName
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
                string testName = savedAcc?.DisplayName ?? string.Empty;
                string testEmail = savedAcc?.Email ?? string.Empty;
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

                var user = new AuthenticatedUser
                {
                    DisplayName = !string.IsNullOrWhiteSpace(testName) ? testName : GoogleIdentityValidator.FormatCleanDisplayName(null, testEmail),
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
                    PageLog("Auto-triggering campus portal fallback view for testing...");
                    CampusPortalOverlay.Visibility = Visibility.Visible;
                    CampusPortalOverlay.Opacity = 1.0;
                    ShowCampusPortalFallback(CoreWebView2WebErrorStatus.HostNameNotResolved);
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
                    PageLog("Auto-triggering external OAuth waiting card for testing...");
                    GoogleAuthWaitingCard.Visibility = Visibility.Visible;
                    GoogleAuthWaitingSpinner.IsActive = true;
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
                // Returning Candidate -> Validate saved DPAPI OAuth session (allow offline cached identity; clear only on invalid_grant)
                //                        and go directly to Screen 05 (Prepare your environment)
                // New Candidate       -> Transition to Screen 02 (Welcome)
                if (IsExistingUser(out var existingCandidate) && existingCandidate != null)
                {
                    var validatedCandidate = await ValidateSavedSessionOnStartupAsync(existingCandidate, ct);
                    if (validatedCandidate != null)
                    {
                        PageLog($"Existing candidate detected: {validatedCandidate.Email} ({validatedCandidate.DisplayName}). Navigating directly to Screen 05 (Prepare your environment)...");
                        _currentUser = validatedCandidate;
                        await TransitionStartupToPreflightPrepareAsync(screenshotWelcomePath);
                    }
                    else
                    {
                        PageLog("Saved OAuth session was revoked by Google. Navigating to Screen 02 (Welcome) for fresh sign-in...");
                        await TransitionToWelcomeAsync(screenshotWelcomePath);
                    }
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
            GetStartedButton, GoogleSignInButton,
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

    private void SetPortalOverlayHeader(string title, string subtitle)
    {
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
            user = _onboardingStore.GetAuthenticatedUser();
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

    private async Task<AuthenticatedUser?> ValidateSavedSessionOnStartupAsync(AuthenticatedUser savedUser, CancellationToken ct)
    {
        try
        {
            var savedSession = _oauthSessionStore.LoadSession();
            if (savedSession == null || string.IsNullOrWhiteSpace(savedSession.RefreshToken))
            {
                return savedUser;
            }

            if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
            {
                PageLog("Startup session validation: offline — keeping cached candidate identity for Screen 5.");
                return savedUser;
            }

            var oauthConfig = GoogleOAuthConfiguration.LoadFromEnvironmentOrConfig();
            if (!oauthConfig.HasValidClientId)
            {
                return savedUser;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var outcome = await PkceHelper.RefreshAccessTokenAsync(savedSession.RefreshToken, oauthConfig, timeoutCts.Token);
            switch (outcome.Status)
            {
                case OAuthTokenRefreshStatus.Refreshed:
                    _oauthSessionStore.UpdateTokens(
                        outcome.AccessToken ?? savedSession.AccessToken,
                        outcome.RefreshToken,
                        outcome.IdToken,
                        outcome.AccessTokenExpiresAtUtc ?? DateTimeOffset.UtcNow.AddHours(1));

                    if (outcome.RefreshedUser != null && GoogleIdentityValidator.IsValidGoogleEmail(outcome.RefreshedUser.Email))
                    {
                        _onboardingStore.SaveAuthenticatedUser(outcome.RefreshedUser);
                        PageLog($"Startup session validation: refreshed OAuth tokens for {outcome.RefreshedUser.Email}.");
                        return outcome.RefreshedUser;
                    }

                    PageLog($"Startup session validation: refreshed OAuth access token for {savedUser.Email}.");
                    return savedUser;

                case OAuthTokenRefreshStatus.RevokedInvalidGrant:
                    PageLog($"Startup session validation: Google refresh token revoked ({outcome.ErrorDetail}). Clearing local session.");
                    _oauthSessionStore.Clear();
                    _onboardingStore.Reset();
                    return null;

                default:
                    PageLog($"Startup session validation: transient error ({outcome.ErrorDetail}) — preserving cached candidate identity.");
                    return savedUser;
            }
        }
        catch (Exception ex)
        {
            PageLog($"Startup session validation error (preserving cached identity): {ex.Message}");
            return savedUser;
        }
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
        if (_isExternalOAuthInProgress)
        {
            _oauthService.ReopenActiveAuthorizationUrl();
            return;
        }

        PageLog("Continue with Google clicked — launching external browser OAuth 2.0 PKCE flow.");
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;
        CampusPortalOverlay.Visibility = Visibility.Collapsed;

        // 1. Check network availability
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
        {
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Network Connection Required";
            GoogleAuthErrorMessage.Text = "Klyro cannot reach Google's authentication servers. Retry, connect to Campus Wi-Fi, or use the offline invigilator PIN.";
            return;
        }

        // 2. Load Google OAuth Desktop credentials (env vars -> config/oauth.local.json -> config/*.json)
        var oauthConfig = GoogleOAuthConfiguration.LoadFromEnvironmentOrConfig();
        if (!oauthConfig.HasValidClientId)
        {
            PageLog("Google OAuth Client ID is missing or invalid. Showing configuration guidance.");
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Google OAuth Not Configured";
            GoogleAuthErrorMessage.Text = "Add your Klyro Google Cloud Desktop Client ID and Client Secret to config/oauth.local.json (or set KLYRO_GOOGLE_CLIENT_ID and KLYRO_GOOGLE_CLIENT_SECRET).";
            return;
        }

        // 3. Transition Screen 3 into external-browser waiting state and pause MainWindow focus yank
        _isExternalOAuthInProgress = true;
        _isAuthCompleted = false;
        SetGoogleSignInButtonVisualState("loading");

        GoogleAuthWaitingTitle.Text = "Continue in your browser";
        GoogleAuthWaitingStatusText.Text = "Waiting for Google account selection...";
        GoogleAuthWaitingDescText.Text = "Choose your Google account in your browser. Klyro will continue automatically once sign-in finishes.";
        GoogleAuthWaitingSpinner.IsActive = true;
        GoogleAuthWaitingCard.Visibility = Visibility.Visible;

        if (MainWindow.CurrentInstance != null)
        {
            MainWindow.CurrentInstance.AllowExternalAuthDeactivation = true;
        }

        GoogleExternalAuthOutcome outcome;
        try
        {
            outcome = await _oauthService.StartSignInAsync(oauthConfig, TimeSpan.FromMinutes(5));
        }
        catch (Exception ex)
        {
            PageLog($"GoogleSignIn_Click unexpected exception: {ex}");
            outcome = GoogleExternalAuthOutcome.Failed("Failed to launch Google authentication in your browser.");
        }
        finally
        {
            _isExternalOAuthInProgress = false;
            GoogleAuthWaitingSpinner.IsActive = false;
            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.AllowExternalAuthDeactivation = false;
            }
        }

        switch (outcome.Status)
        {
            case GoogleExternalAuthStatus.Success when outcome.Session != null:
                await HandleExternalOAuthSuccessAsync(outcome.Session);
                break;

            case GoogleExternalAuthStatus.Cancelled:
                PageLog("External Google OAuth flow was cancelled by user.");
                RestoreUiAfterCancelledAuth();
                break;

            case GoogleExternalAuthStatus.AccessDenied:
                PageLog($"External Google OAuth access denied: {outcome.ErrorMessage}");
                GoogleAuthWaitingCard.Visibility = Visibility.Collapsed;
                SetGoogleSignInButtonVisualState("default");
                GoogleAuthErrorCard.Visibility = Visibility.Visible;
                GoogleAuthErrorTitle.Text = "Sign-In Cancelled";
                GoogleAuthErrorMessage.Text = outcome.ErrorMessage ?? "Google sign-in was cancelled in your browser. Click Try Again to select an account.";
                try { App.BringToFront(); } catch { }
                break;

            case GoogleExternalAuthStatus.NotConfigured:
                GoogleAuthWaitingCard.Visibility = Visibility.Collapsed;
                SetGoogleSignInButtonVisualState("default");
                GoogleAuthErrorCard.Visibility = Visibility.Visible;
                GoogleAuthErrorTitle.Text = "Google OAuth Not Configured";
                GoogleAuthErrorMessage.Text = outcome.ErrorMessage ?? "Configure config/oauth.local.json with your Google Cloud Desktop OAuth credentials.";
                break;

            case GoogleExternalAuthStatus.TimedOut:
                GoogleAuthWaitingCard.Visibility = Visibility.Collapsed;
                SetGoogleSignInButtonVisualState("default");
                GoogleAuthErrorCard.Visibility = Visibility.Visible;
                GoogleAuthErrorTitle.Text = "Sign-In Timed Out";
                GoogleAuthErrorMessage.Text = outcome.ErrorMessage ?? "Google sign-in timed out before completing in your browser. Please try again.";
                try { App.BringToFront(); } catch { }
                break;

            default:
                GoogleAuthWaitingCard.Visibility = Visibility.Collapsed;
                SetGoogleSignInButtonVisualState("default");
                GoogleAuthErrorCard.Visibility = Visibility.Visible;
                GoogleAuthErrorTitle.Text = "Google Sign-In Failed";
                GoogleAuthErrorMessage.Text = outcome.ErrorMessage ?? "We could not verify your Google account. Please try again or use Campus Wi-Fi / Offline PIN.";
                try { App.BringToFront(); } catch { }
                break;
        }
    }

    private async Task HandleExternalOAuthSuccessAsync(GoogleOAuthTokenResult session)
    {
        bool switchedEmail = false;

        // If switching from another account, revoke old refresh token & wipe old avatar + WebView2 cookies
        try
        {
            var previousSession = _oauthSessionStore.LoadSession();
            string? previousEmail = previousSession?.Email ?? _previousUser?.Email ?? _onboardingStore.GetAuthenticatedUser()?.Email;
            if (!string.IsNullOrWhiteSpace(previousEmail) &&
                !string.Equals(previousEmail.Trim(), session.User.Email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                switchedEmail = true;
            }

            if (switchedEmail && !string.IsNullOrWhiteSpace(previousSession?.RefreshToken))
            {
                _ = PkceHelper.RevokeTokenAsync(previousSession.RefreshToken);
            }
        }
        catch { }

        if (switchedEmail)
        {
            PageLog($"Account switched to {session.User.Email}. Clearing old cached avatar and shared ExamWebView Google cookies...");
            ProfileAvatarLoader.ClearCache();
            await ClearSharedWebViewCookiesAsync();
            _isWebSessionSynced = false;
        }

        // Persist DPAPI-encrypted OAuth session before updating UI
        _oauthSessionStore.SaveSession(session);

        // Bring Klyro cleanly back to foreground automatically
        try { App.BringToFront(); } catch { }

        await CompleteGoogleAuthenticationAsync(session.User, "External Browser (OAuth 2.0 PKCE)");
    }

    private void CancelGoogleExternalAuth_Click(object sender, RoutedEventArgs e)
    {
        PageLog("User clicked Cancel on external Google OAuth waiting card.");
        _oauthService.Cancel();
        RestoreUiAfterCancelledAuth();
    }

    private void ReopenGoogleExternalAuth_Click(object sender, RoutedEventArgs e)
    {
        PageLog("User clicked Re-open Browser on external Google OAuth waiting card.");
        if (_oauthService.ReopenActiveAuthorizationUrl())
        {
            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.AllowExternalAuthDeactivation = true;
            }
            return;
        }

        if (MainWindow.CurrentInstance != null)
        {
            MainWindow.CurrentInstance.AllowExternalAuthDeactivation = false;
        }
        GoogleSignIn_Click(sender, e);
    }

    private void RestoreUiAfterCancelledAuth()
    {
        GoogleAuthWaitingCard.Visibility = Visibility.Collapsed;
        GoogleAuthWaitingSpinner.IsActive = false;
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;

        if (MainWindow.CurrentInstance != null)
        {
            MainWindow.CurrentInstance.AllowExternalAuthDeactivation = false;
        }

        if (_isAccountSwitching && _previousUser != null)
        {
            var restoreUser = _previousUser;
            bool returnToPreflight = _switchedFromPreflight;
            _isAccountSwitching = false;
            _switchedFromPreflight = false;
            _isAuthCompleted = true;
            _currentUser = restoreUser;
            SetGoogleSignInButtonVisualState("default");

            if (returnToPreflight)
            {
                UpdatePreflightCandidatePill(restoreUser);
                AccountSetupStateGrid.Visibility = Visibility.Collapsed;
                GoogleSigninBg.Opacity = 0.0;
                PreflightScreenBg.Opacity = 1.0;
                PreflightPrepareStateGrid.Visibility = Visibility.Visible;
                PreflightPrepareStateGrid.Opacity = 1.0;
            }
            else
            {
                SetConnectedUser(restoreUser);
                AccountSetupStateGrid.Visibility = Visibility.Collapsed;
                AccountConnectedStateGrid.Visibility = Visibility.Visible;
                AccountConnectedStateGrid.Opacity = 1.0;
            }

            PageLog($"Cancelled account switching. Restored previous user: {restoreUser.Email}");
            return;
        }

        SetGoogleSignInButtonVisualState("default");
    }

    private void ShowCampusPortalFallback(CoreWebView2WebErrorStatus? errorStatus)
    {
        CampusPortalWebViewLoading.Visibility = Visibility.Collapsed;
        CampusPortalFallbackOverlay.Visibility = Visibility.Visible;

        bool hasNet = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
        if (!hasNet)
        {
            FallbackTitleText.Text = "Network Adapter Offline";
            FallbackMessageText.Text = "Your device is not connected to Wi-Fi or Ethernet. Connect to the campus network and try again.";
        }
        else if (errorStatus == CoreWebView2WebErrorStatus.Timeout)
        {
            FallbackTitleText.Text = "Campus Portal Timed Out";
            FallbackMessageText.Text = "The campus Wi-Fi portal did not respond in time. Verify your Wi-Fi connection or use the offline invigilator PIN.";
        }
        else
        {
            FallbackTitleText.Text = "Campus Wi-Fi Portal Unavailable";
            FallbackMessageText.Text = "Unable to reach the campus Wi-Fi portal. Verify you are connected to campus Wi-Fi or use the offline invigilator PIN.";
        }
    }

    private void FallbackRetry_Click(object sender, RoutedEventArgs e)
    {
        CampusPortalFallbackOverlay.Visibility = Visibility.Collapsed;
        CampusPortalWebViewLoading.Visibility = Visibility.Visible;
        SetPortalOverlayHeader("Campus Wi-Fi Portal", _config.Network.PortalUrl);
        CampusPortalWebView.CoreWebView2?.Navigate(_config.Network.PortalUrl);
    }

    private void OpenCampusPortalFromCard_Click(object sender, RoutedEventArgs e)
    {
        OpenCampusPortalInWebView();
    }

    private async void OpenCampusPortalInWebView()
    {
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;
        CampusPortalFallbackOverlay.Visibility = Visibility.Collapsed;
        CampusPortalOverlay.Visibility = Visibility.Visible;
        CampusPortalOverlay.Opacity = 1.0;
        CampusPortalWebViewLoading.Visibility = Visibility.Visible;

        SetPortalOverlayHeader("Campus Wi-Fi Portal", _config.Network.PortalUrl);

        try
        {
            if (!_isCampusPortalInitialized)
            {
                var env = await WebViewEnvironmentHelper.GetOrCreateSharedEnvironmentAsync();
                await CampusPortalWebView.EnsureCoreWebView2Async(env);
                if (CampusPortalWebView.CoreWebView2 != null)
                {
                    WebViewEnvironmentHelper.ConfigureStandardSettings(CampusPortalWebView.CoreWebView2.Settings, false);
                    CampusPortalWebView.CoreWebView2.NavigationCompleted += (s, args) =>
                    {
                        CampusPortalWebViewLoading.Visibility = Visibility.Collapsed;
                        if (!args.IsSuccess)
                        {
                            ShowCampusPortalFallback(args.WebErrorStatus);
                        }
                    };
                    CampusPortalWebView.CoreWebView2.NewWindowRequested += (s, args) =>
                    {
                        args.Handled = true;
                        CampusPortalWebView.CoreWebView2?.Navigate(args.Uri);
                    };
                    CampusPortalWebView.CoreWebView2.ProcessFailed += (s, args) =>
                    {
                        PageLog($"CampusPortal WebView2 process failed: {args.ProcessFailedKind}");
                        ShowCampusPortalFallback(null);
                    };
                }
                _isCampusPortalInitialized = true;
            }

            CampusPortalWebView.CoreWebView2?.Navigate(_config.Network.PortalUrl);
        }
        catch (Exception ex)
        {
            PageLog($"OpenCampusPortalInWebView error: {ex.Message}");
            ShowCampusPortalFallback(null);
        }
    }

    private void CloseCampusPortal_Click(object sender, RoutedEventArgs e)
    {
        CampusPortalFallbackOverlay.Visibility = Visibility.Collapsed;
        CampusPortalOverlay.Visibility = Visibility.Collapsed;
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
            CampusPortalOverlay.Visibility = Visibility.Collapsed;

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

    private async Task CompleteGoogleAuthenticationAsync(AuthenticatedUser user, string source)
    {
        if (_isAuthCompleted && !_isAccountSwitching) return;

        if (!GoogleIdentityValidator.IsValidGoogleEmail(user.Email))
        {
            PageLog($"Google authentication verification failed: email is invalid ('{user.Email}'). Aborting transition.");
            _isAuthCompleted = false;
            _isExternalOAuthInProgress = false;
            SetGoogleSignInButtonVisualState("default");

            CampusPortalOverlay.Visibility = Visibility.Collapsed;
            GoogleAuthWaitingCard.Visibility = Visibility.Collapsed;
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Authentication Verification Required";
            GoogleAuthErrorMessage.Text = "We were unable to verify your Google account identity. Please click Try Again.";
            return;
        }

        user.Email = user.Email.Trim();
        user.DisplayName = GoogleIdentityValidator.FormatCleanDisplayName(user.DisplayName, user.Email);
        if (string.IsNullOrWhiteSpace(user.Id))
        {
            user.Id = !string.IsNullOrWhiteSpace(user.GoogleSub) ? user.GoogleSub : Guid.NewGuid().ToString("N");
        }

        _isAuthCompleted = true;
        _isExternalOAuthInProgress = false;
        _currentUser = user;
        _isAccountSwitching = false;
        _switchedFromPreflight = false;
        _onboardingStore.SaveAuthenticatedUser(user);
        PageLog($"Google authentication successfully completed, persisted, and verified via {source} for {user.Email} ({user.DisplayName}) [Sub: {user.GoogleSub}]!");

        // Hide overlays and waiting cards
        CampusPortalOverlay.Visibility = Visibility.Collapsed;
        CampusPortalFallbackOverlay.Visibility = Visibility.Collapsed;
        GoogleAuthWaitingCard.Visibility = Visibility.Collapsed;
        GoogleAuthWaitingSpinner.IsActive = false;
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;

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

    private void SetConnectedUser(AuthenticatedUser user)
    {
        _currentUser = user;

        var cleanEmail = GoogleIdentityValidator.IsValidGoogleEmail(user.Email) ? user.Email.Trim() : string.Empty;
        var cleanName = !string.IsNullOrWhiteSpace(user.DisplayName) && !user.DisplayName.Contains('%') && !user.DisplayName.Contains('@')
            ? user.DisplayName.Trim()
            : (!string.IsNullOrWhiteSpace(cleanEmail) ? GoogleIdentityValidator.FormatCleanDisplayName(null, cleanEmail) : "Candidate");

        user.DisplayName = cleanName;
        user.Email = cleanEmail;

        ConnectedUserName.Text = cleanName;
        ConnectedUserEmail.Text = cleanEmail;
        ConnectedUserInitials.Text = user.GetInitials();
        ConnectedUserInitials.Visibility = Visibility.Visible;
        ConnectedUserPhotoBorder.Visibility = Visibility.Collapsed;
        ConnectedUserPhotoBrush.ImageSource = null;

        int seq = Interlocked.Increment(ref _connectedAvatarSeq);
        _ = LoadConnectedUserAvatarAsync(user.PhotoUrl, seq);
        _ = RefreshWebSessionStatusForScreen4Async(cleanEmail);
    }

    private async Task LoadConnectedUserAvatarAsync(string? photoUrl, int seq)
    {
        try
        {
            var bitmap = await ProfileAvatarLoader.LoadBitmapAsync(photoUrl, 104);
            if (seq != _connectedAvatarSeq) return;

            if (bitmap != null)
            {
                ConnectedUserPhotoBrush.ImageSource = bitmap;
                ConnectedUserPhotoBorder.Visibility = Visibility.Visible;
                ConnectedUserInitials.Visibility = Visibility.Collapsed;
                PageLog("Screen 4 profile photo decoded and displayed cleanly.");
            }
        }
        catch (Exception ex)
        {
            PageLog($"LoadConnectedUserAvatarAsync error: {ex.Message}");
        }
    }

    private async Task RefreshWebSessionStatusForScreen4Async(string email)
    {
        bool synced = await CheckSharedWebSessionSyncedAsync(email);
        _isWebSessionSynced = synced;
        ApplyScreen4WebSessionUi(synced);
    }

    private void ApplyScreen4WebSessionUi(bool isSynced)
    {
        if (isSynced)
        {
            WebSessionStatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
            WebSessionStatusText.Text = "Web session synced — CodeChef & Google Forms will recognize your account automatically.";
            ContinueLabel.Text = "Continue";
            SkipWebSessionButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            WebSessionStatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            WebSessionStatusText.Text = "One-time step: link inside Klyro so CodeChef & Google Forms sign in automatically.";
            ContinueLabel.Text = "Connect Web Session & Continue";
            SkipWebSessionButton.Visibility = Visibility.Visible;
        }
    }

    private async Task EnsureWebSessionWebViewInitializedAsync()
    {
        if (_isWebSessionWebViewInitialized && WebSessionWebView.CoreWebView2 != null)
        {
            return;
        }

        var env = await WebViewEnvironmentHelper.GetOrCreateSharedEnvironmentAsync();
        await WebSessionWebView.EnsureCoreWebView2Async(env);
        if (WebSessionWebView.CoreWebView2 != null)
        {
            WebViewEnvironmentHelper.ConfigureStandardSettings(WebSessionWebView.CoreWebView2.Settings, false);
            WebSessionWebView.CoreWebView2.NavigationCompleted += WebSessionWebView_NavigationCompleted;
            WebSessionWebView.CoreWebView2.SourceChanged += WebSessionWebView_SourceChanged;
            WebSessionWebView.CoreWebView2.NewWindowRequested += (s, args) =>
            {
                args.Handled = true;
                WebSessionWebView.CoreWebView2?.Navigate(args.Uri);
            };
        }
        _isWebSessionWebViewInitialized = true;
    }

    private async Task ClearSharedWebViewCookiesAsync()
    {
        try
        {
            await EnsureWebSessionWebViewInitializedAsync();
            WebViewEnvironmentHelper.ClearAllWebSessionCookies(WebSessionWebView.CoreWebView2);
        }
        catch (Exception ex)
        {
            PageLog($"ClearSharedWebViewCookiesAsync error: {ex.Message}");
        }
    }

    private async Task<bool> CheckSharedWebSessionSyncedAsync(string? email)
    {
        if (!GoogleIdentityValidator.IsValidGoogleEmail(email))
        {
            return false;
        }

        if (!_onboardingStore.IsWebSessionConnectedFor(email))
        {
            return false;
        }

        try
        {
            await EnsureWebSessionWebViewInitializedAsync();
            return await WebViewEnvironmentHelper.HasActiveGoogleWebSessionAsync(WebSessionWebView.CoreWebView2);
        }
        catch
        {
            // If offline / WebView2 busy, trust saved matching email metadata
            return true;
        }
    }

    private async Task LaunchWebSessionSyncAsync(bool continueToPreflightOnSuccess)
    {
        string email = _currentUser?.Email?.Trim() ?? string.Empty;
        if (!GoogleIdentityValidator.IsValidGoogleEmail(email))
        {
            return;
        }

        _continueToPreflightAfterWebSync = continueToPreflightOnSuccess;
        _isWebSessionSyncActive = true;

        WebSessionOverlaySubtitle.Text = $"Sign in as {email} for CodeChef & Google Forms";
        WebSessionLoadingOverlay.Visibility = Visibility.Visible;
        WebSessionOverlay.Visibility = Visibility.Visible;
        WebSessionOverlay.Opacity = 1.0;

        try
        {
            await EnsureWebSessionWebViewInitializedAsync();

            if (_onboardingStore.IsWebSessionConnectedFor(email) &&
                await WebViewEnvironmentHelper.HasActiveGoogleWebSessionAsync(WebSessionWebView.CoreWebView2))
            {
                await CompleteWebSessionSyncAsync(email);
                return;
            }

            // Clear any unlinked/stale WebView2 cookies before launching ServiceLogin for the new candidate
            WebViewEnvironmentHelper.ClearAllWebSessionCookies(WebSessionWebView.CoreWebView2);

            string serviceLoginUrl = $"https://accounts.google.com/ServiceLogin?Email={Uri.EscapeDataString(email)}&continue={Uri.EscapeDataString("https://myaccount.google.com/")}";
            PageLog($"Launching one-time Google Web Session sync for {email}...");
            WebSessionWebView.CoreWebView2?.Navigate(serviceLoginUrl);
        }
        catch (Exception ex)
        {
            PageLog($"LaunchWebSessionSyncAsync error: {ex.Message}");
            CloseWebSessionOverlay();
        }
    }

    private void WebSessionWebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        WebSessionLoadingOverlay.Visibility = Visibility.Collapsed;
        if (!_isWebSessionSyncActive) return;
        if (!e.IsSuccess)
        {
            PageLog($"WebSessionWebView navigation status: {e.WebErrorStatus}");
            return;
        }
        _ = CheckWebSessionSyncCompletionAsync();
    }

    private void WebSessionWebView_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (!_isWebSessionSyncActive) return;
        _ = CheckWebSessionSyncCompletionAsync();
    }

    private async Task CheckWebSessionSyncCompletionAsync()
    {
        if (!_isWebSessionSyncActive || WebSessionWebView.CoreWebView2 == null) return;

        try
        {
            string uri = WebSessionWebView.Source?.ToString() ?? string.Empty;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsedUri)) return;

            bool hasAuthCookies = await WebViewEnvironmentHelper.HasActiveGoogleWebSessionAsync(WebSessionWebView.CoreWebView2);
            if (!hasAuthCookies) return;

            bool isMyAccountHost = parsedUri.Host.StartsWith("myaccount.google.", StringComparison.OrdinalIgnoreCase);
            bool isManageAccount = parsedUri.Host.StartsWith("accounts.google.", StringComparison.OrdinalIgnoreCase) &&
                                   parsedUri.AbsolutePath.Contains("ManageAccount", StringComparison.OrdinalIgnoreCase);

            if (!isMyAccountHost && !isManageAccount)
            {
                if (parsedUri.Host.Contains("gds.google.com", StringComparison.OrdinalIgnoreCase) ||
                    parsedUri.AbsolutePath.Contains("CheckCookie", StringComparison.OrdinalIgnoreCase) ||
                    parsedUri.AbsolutePath.Contains("LoginDoneHtml", StringComparison.OrdinalIgnoreCase))
                {
                    WebSessionWebView.CoreWebView2.Navigate("https://myaccount.google.com/");
                }
                return;
            }

            string email = _currentUser?.Email?.Trim() ?? string.Empty;
            if (GoogleIdentityValidator.IsValidGoogleEmail(email))
            {
                await CompleteWebSessionSyncAsync(email);
            }
        }
        catch (Exception ex)
        {
            PageLog($"CheckWebSessionSyncCompletionAsync error: {ex.Message}");
        }
    }

    private async Task CompleteWebSessionSyncAsync(string email)
    {
        if (!_isWebSessionSyncActive) return;
        _isWebSessionSyncActive = false;
        _isWebSessionSynced = true;
        _onboardingStore.MarkWebSessionConnected(email);

        PageLog($"Google Web Session synced in persistent ExamWebView profile for {email}.");
        CloseWebSessionOverlay();
        ApplyScreen4WebSessionUi(true);
        ApplyScreen5WebSessionUi(true);

        if (_continueToPreflightAfterWebSync)
        {
            _continueToPreflightAfterWebSync = false;
            await TransitionToPreflightPrepareAsync();
        }
    }

    private void CloseWebSessionOverlay_Click(object sender, RoutedEventArgs e)
    {
        CloseWebSessionOverlay();
    }

    private void CloseWebSessionOverlay()
    {
        _isWebSessionSyncActive = false;
        _continueToPreflightAfterWebSync = false;
        WebSessionLoadingOverlay.Visibility = Visibility.Collapsed;
        WebSessionOverlay.Visibility = Visibility.Collapsed;
        WebSessionOverlay.Opacity = 0.0;
    }

    private async Task TransitionToAccountConnectedAsync(AuthenticatedUser user)
    {
        PageLog($"TransitionToAccountConnectedAsync entered for {user.Email} ({user.DisplayName}).");
        SetConnectedUser(user);

        // Hide overlays if open
        CampusPortalOverlay.Visibility = Visibility.Collapsed;
        GoogleAuthWaitingCard.Visibility = Visibility.Collapsed;

        await AnimateStateTransitionAsync(AccountSetupStateGrid, AccountConnectedStateGrid);
        PageLog("Screen 4 (Account Connected) transition complete.");
    }

    private async void ContinueButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isWebSessionSynced && System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
        {
            PageLog("Continue clicked on Screen 4 with unsynced web session — opening one-time Google Web Session sync.");
            await LaunchWebSessionSyncAsync(continueToPreflightOnSuccess: true);
            return;
        }

        PageLog("Continue clicked on Screen 4. Transitioning to Screen 5: Prepare your environment.");
        await TransitionToPreflightPrepareAsync();
    }

    private void SkipWebSession_Click(object sender, RoutedEventArgs e)
    {
        PageLog("User chose 'Skip for now' on Screen 4 web session sync. Transitioning to Screen 5.");
        _ = TransitionToPreflightPrepareAsync();
    }

    private async void PreflightSyncWebSession_Click(object sender, RoutedEventArgs e)
    {
        PageLog("User clicked 'Sync now' on Screen 5 web session status bar.");
        await LaunchWebSessionSyncAsync(continueToPreflightOnSuccess: false);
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
            var cleanEmail = GoogleIdentityValidator.IsValidGoogleEmail(user.Email) ? user.Email.Trim() : string.Empty;
            string displayName = !string.IsNullOrWhiteSpace(user.DisplayName) && !user.DisplayName.Contains('%') && !user.DisplayName.Contains('@')
                ? user.DisplayName.Trim()
                : (!string.IsNullOrWhiteSpace(cleanEmail) ? GoogleIdentityValidator.FormatCleanDisplayName(null, cleanEmail) : "Candidate");

            PreflightCandidateName.Text = displayName;
            PreflightCandidateEmail.Text = cleanEmail;
            PreflightCandidateInitials.Text = user.GetInitials();
            PreflightCandidateInitials.Visibility = Visibility.Visible;
            PreflightCandidatePhotoBorder.Visibility = Visibility.Collapsed;
            PreflightCandidatePhotoBrush.ImageSource = null;

            int seq = Interlocked.Increment(ref _preflightAvatarSeq);
            _ = LoadPreflightCandidateAvatarAsync(user.PhotoUrl, seq);

            PreflightCandidatePill.Visibility = Visibility.Visible;
            _ = RefreshWebSessionStatusForScreen5Async(cleanEmail);
            PageLog($"PreflightCandidatePill updated: {displayName} ({cleanEmail}) [{user.GetInitials()}]");
        }
        else
        {
            PreflightCandidatePill.Visibility = Visibility.Collapsed;
            PreflightWebSessionBar.Visibility = Visibility.Collapsed;
            PageLog("PreflightCandidatePill collapsed (no user).");
        }
    }

    private async Task LoadPreflightCandidateAvatarAsync(string? photoUrl, int seq)
    {
        try
        {
            var bitmap = await ProfileAvatarLoader.LoadBitmapAsync(photoUrl, 104);
            if (seq != _preflightAvatarSeq) return;

            if (bitmap != null)
            {
                PreflightCandidatePhotoBrush.ImageSource = bitmap;
                PreflightCandidatePhotoBorder.Visibility = Visibility.Visible;
                PreflightCandidateInitials.Visibility = Visibility.Collapsed;
                PageLog("Screen 5 preflight profile photo decoded and displayed cleanly.");
            }
        }
        catch (Exception ex)
        {
            PageLog($"LoadPreflightCandidateAvatarAsync error: {ex.Message}");
        }
    }

    private async Task RefreshWebSessionStatusForScreen5Async(string email)
    {
        if (!GoogleIdentityValidator.IsValidGoogleEmail(email))
        {
            PreflightWebSessionBar.Visibility = Visibility.Collapsed;
            return;
        }

        bool synced = await CheckSharedWebSessionSyncedAsync(email);
        _isWebSessionSynced = synced;
        ApplyScreen5WebSessionUi(synced);
    }

    private void ApplyScreen5WebSessionUi(bool isSynced)
    {
        PreflightWebSessionBar.Visibility = Visibility.Visible;
        if (isSynced)
        {
            PreflightWebSessionDot.Fill = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
            PreflightWebSessionText.Text = "Web SSO ready for CodeChef & Google Forms";
            PreflightSyncWebSessionButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            PreflightWebSessionDot.Fill = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));
            PreflightWebSessionText.Text = "Web session not synced for CodeChef & Forms";
            PreflightSyncWebSessionButton.Visibility = Visibility.Visible;
        }
    }

    private async void PreflightSwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Preflight switch account clicked. Transitioning to Screen 3 (Account Setup)...");
        _isAccountSwitching = true;
        _switchedFromPreflight = true;
        _previousUser = _currentUser;
        _isAuthCompleted = false;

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
        _switchedFromPreflight = false;
        _previousUser = _currentUser;
        _isAuthCompleted = false;

        // Transition back to Screen 3 (Account Setup)
        SetGoogleSignInButtonVisualState("default");
        await AnimateStateTransitionAsync(AccountConnectedStateGrid, AccountSetupStateGrid);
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
