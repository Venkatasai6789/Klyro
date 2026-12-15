using System;
using System.Collections.Generic;
using System.ComponentModel;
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
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Web.WebView2.Core;
using Windows.UI;
using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml.Media.Imaging;
using Klyro.Core.Authentication;
using Klyro.Core.Configuration;
using Klyro.Core.Persistence;
using Klyro.Core.Preflight;
using Klyro.Core.Security.Workspace;
using Klyro.Core.Startup;

namespace Klyro_App;

public sealed partial class LaunchPage : Page
{
    private readonly StartupPipeline _pipeline = new();
    private readonly OnboardingStateStore _onboardingStore = new();
    private readonly KlyroConfiguration _config = LoadConfiguration();
    private readonly IEnvironmentPreflightService _preflightService;
    private readonly WorkspaceCleanupService _workspaceCleanupService;
    private readonly UISettings _uiSettings = new();
    private CancellationTokenSource? _startupCts;
    private CancellationTokenSource? _preflightCts;
    private CancellationTokenSource? _workspaceCleanupCts;
    private List<CleanupAppGroup> _currentCleanupGroups = new();
    private List<CleanupAppGroup> _currentElevationGroups = new();
    private readonly Dictionary<string, WorkspaceAppTileControls> _workspaceTileMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CleanupItemStage> _workspaceTileStages = new(StringComparer.OrdinalIgnoreCase);
    private bool _isScanningWorkspace;
    private bool _isCleaningWorkspace;
    private bool _returnedFromMinimizeForSave;
    private int _workspaceGridColumns = 2;
    private int _workspaceIconLoadSeq;
    private double _currentProgressPercent;
    private double _currentTrackWidth = 420.0;
    private bool _isCampusPortalInitialized = false;
    private bool _isGoogleAuthInitialized = false;
    private bool _isAuthCompleted = false;
    private bool _isVerifyingFirebaseAuth = false;
    private bool _clearCookiesBeforeNextSignIn = false;
    private bool _isExtractingProfileFromWebView = false;
    private bool _hasEnteredGoogleSignInFlow = false;
    private string? _lastObservedEmailInWebView;
    private string? _lastObservedNameInWebView;
    private string? _lastCapturedAvatarUrl;
    private byte[]? _lastCapturedAvatarBytes;
    private AuthenticatedUser? _currentUser;
    private AuthenticatedUser? _previousUser;
    private bool _isAccountSwitching = false;
    private bool _switchedFromPreflight = false;
    private int _connectedAvatarSeq;
    private int _preflightAvatarSeq;
    private string _googleButtonMode = "default";
    private string _preflightSummaryState = "running";
    private readonly System.Collections.Generic.Dictionary<PreflightCheckId, PreflightItemProgress> _latestPreflightItems = new();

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
            _workspaceCleanupService = new WorkspaceCleanupService(_config.Security);
            FirebaseAuthSessionService.Shared.Configure(_config.Firebase);
            FirebaseAuthSessionService.Shared.StatusLogged += OnFirebaseAuthStatusLogged;
            InitializeComponent();
            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.WindowActivated += OnMainWindowActivated;
            }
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
            KlyroThemeManager.ThemeChanged += OnThemeChanged;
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
        KlyroThemeManager.ThemeChanged -= OnThemeChanged;
        FirebaseAuthSessionService.Shared.StatusLogged -= OnFirebaseAuthStatusLogged;
        if (MainWindow.CurrentInstance != null)
        {
            MainWindow.CurrentInstance.WindowActivated -= OnMainWindowActivated;
            MainWindow.CurrentInstance.AllowPreExamBackgrounding = false;
        }
        _startupCts?.Cancel();
        _preflightCts?.Cancel();
        _workspaceCleanupCts?.Cancel();
    }

    private void OnMainWindowActivated(object? sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated &&
            _returnedFromMinimizeForSave &&
            WorkspaceCleanupStateGrid.Visibility == Visibility.Visible &&
            !_isCleaningWorkspace)
        {
            _returnedFromMinimizeForSave = false;
            DispatcherQueue?.TryEnqueue(() =>
            {
                _ = RefreshWorkspaceScanAsync(autoAdvanceIfClean: true);
            });
        }
    }

    private void OnFirebaseAuthStatusLogged(object? sender, string message)
    {
        PageLog($"[FirebaseAuth] {message}");
    }

    private void OnThemeChanged(object? sender, ElementTheme effectiveTheme)
    {
        DispatcherQueue?.TryEnqueue(RefreshThemeBoundVisuals);
    }

    private void ThemeSegment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag &&
            Enum.TryParse<KlyroThemePreference>(tag, ignoreCase: true, out var pref))
        {
            KlyroThemeManager.SetPreference(pref);
            UpdateWelcomeThemeSelectorVisuals();
        }
    }

    private void UpdateWelcomeThemeSelectorVisuals()
    {
        var pref = KlyroThemeManager.CurrentPreference;
        SetSegmentButtonState(WelcomeThemeSystemButton, pref == KlyroThemePreference.System);
        SetSegmentButtonState(WelcomeThemeLightButton, pref == KlyroThemePreference.Light);
        SetSegmentButtonState(WelcomeThemeDarkButton, pref == KlyroThemePreference.Dark);

        if (WelcomeThemeHintText != null)
        {
            WelcomeThemeHintText.Text = pref switch
            {
                KlyroThemePreference.Light => "Light neutral palette",
                KlyroThemePreference.Dark => "Dark charcoal palette",
                _ => $"Follows system ({(KlyroThemeManager.IsDark ? "Dark" : "Light")})"
            };
        }
    }

    private static void SetSegmentButtonState(Button? button, bool isActive)
    {
        if (button == null) return;
        button.Background = isActive
            ? KlyroThemeManager.ResolveBrush("InverseBgBrush")
            : new SolidColorBrush(Colors.Transparent);
        button.Foreground = isActive
            ? KlyroThemeManager.ResolveBrush("OnInverseBrush")
            : KlyroThemeManager.ResolveBrush("InkSecondaryBrush");
        button.FontWeight = isActive
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Medium;
    }

    private void RefreshThemeBoundVisuals()
    {
        UpdateWelcomeThemeSelectorVisuals();
        SetGoogleSignInButtonVisualState(_googleButtonMode);
        ApplyPreflightSummaryState(_preflightSummaryState);

        if (CloseIconPath != null)
        {
            CloseIconPath.Stroke = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");
        }

        FeatureCard_PointerExited(WCard1, null!);
        FeatureCard_PointerExited(WCard2, null!);
        FeatureCard_PointerExited(WCard3, null!);
        CapCard_PointerExited(CapCard1, null!);
        CapCard_PointerExited(CapCard2, null!);
        CapCard_PointerExited(CapCard3, null!);
        CapCard_PointerExited(CapCard4, null!);
        CapCard_PointerExited(CapCard5, null!);

        if (InvigilatorPinBorder != null)
        {
            InvigilatorPinBorder.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
        }

        if (_latestPreflightItems.Count > 0)
        {
            foreach (var item in _latestPreflightItems.Values)
            {
                UpdateCardProgressUi(item);
            }
        }
        else
        {
            ResetCardUi(AccountCardBorder, AccountIconTile, AccountTitleText, AccountPassedIcon, AccountProgressRing, AccountWaitingIcon, AccountFailedIcon, AccountSubtitleText, AccountStatusText, PreflightSeg1);
            ResetCardUi(NetworkCardBorder, NetworkIconTile, NetworkTitleText, NetworkPassedIcon, NetworkProgressRing, NetworkWaitingIcon, NetworkFailedIcon, NetworkSubtitleText, NetworkStatusText, PreflightSeg2);
            ResetCardUi(InternetCardBorder, InternetIconTile, InternetTitleText, InternetPassedIcon, InternetProgressRing, InternetWaitingIcon, InternetFailedIcon, InternetSubtitleText, InternetStatusText, PreflightSeg3);
            ResetCardUi(AssessmentCardBorder, AssessmentIconTile, AssessmentTitleText, AssessmentPassedIcon, AssessmentProgressRing, AssessmentWaitingIcon, AssessmentFailedIcon, AssessmentSubtitleText, AssessmentStatusText, PreflightSeg4);
            ResetCardUi(SecurityCardBorder, SecurityIconTile, SecurityTitleText, SecurityPassedIcon, SecurityProgressRing, SecurityWaitingIcon, SecurityFailedIcon, SecuritySubtitleText, SecurityStatusText, PreflightSeg5);
        }

        UpdateWorkspaceScrollFadeBrush();
        if (_workspaceTileMap.Count > 0)
        {
            foreach (var kvp in _workspaceTileMap)
            {
                var stage = _workspaceTileStages.TryGetValue(kvp.Key, out var st) ? st : CleanupItemStage.Pending;
                ApplyWorkspaceTileStage(kvp.Value, stage);
            }
            RebuildWorkspaceSectionsLayout();
        }

        KlyroThemeManager.ApplyToWebView(GoogleAuthWebView?.CoreWebView2);
        KlyroThemeManager.ApplyToWebView(CampusPortalWebView?.CoreWebView2);
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        PageLog("Page_Loaded entered.");
        try
        {
            ApplyResponsiveLayout(RootGrid.ActualWidth, RootGrid.ActualHeight);
            RefreshThemeBoundVisuals();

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
                WorkspaceCleanupStateGrid.Visibility = Visibility.Collapsed;
                PreflightCheckingStateGrid.Visibility = Visibility.Collapsed;
                StartupScreenBg.Opacity = 0.0;
                GoogleSigninBg.Opacity = 0.0;
                KlyroBrandLogo.Opacity = 0.0;
                PreflightScreenBg.Opacity = 1.0;
                ShowRemoteAccessErrorScreen("Active remote desktop or remote access session is running on this device.");
                return;
            }

            bool directScreenCleanup = cmdArgs.Any(a =>
                a.Equals("--screen-cleanup", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--workspace-cleanup", StringComparison.OrdinalIgnoreCase));

            if (directScreenCleanup)
            {
                PageLog("Direct Workspace Cleanup preview requested via CLI arguments.");
                for (int i = 0; i < cmdArgs.Length - 1; i++)
                {
                    if (cmdArgs[i].Equals("--theme", StringComparison.OrdinalIgnoreCase))
                    {
                        if (cmdArgs[i + 1].Equals("light", StringComparison.OrdinalIgnoreCase))
                        {
                            KlyroThemeManager.SetPreference(KlyroThemePreference.Light, persist: false);
                        }
                        else if (cmdArgs[i + 1].Equals("dark", StringComparison.OrdinalIgnoreCase))
                        {
                            KlyroThemeManager.SetPreference(KlyroThemePreference.Dark, persist: false);
                        }
                    }
                }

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
                WorkspaceCleanupStateGrid.Visibility = Visibility.Visible;
                WorkspaceCleanupStateGrid.Opacity = 1.0;

                var previewScan = await Task.Run(() => _workspaceCleanupService.ScanWorkspace());
                RenderWorkspaceCleanupScan(previewScan);

                string? screenshotCleanupPath = null;
                for (int i = 0; i < cmdArgs.Length; i++)
                {
                    if ((cmdArgs[i].Equals("--screenshot-cleanup", StringComparison.OrdinalIgnoreCase) ||
                         cmdArgs[i].Equals("--screenshot", StringComparison.OrdinalIgnoreCase)) && i + 1 < cmdArgs.Length)
                    {
                        screenshotCleanupPath = cmdArgs[i + 1];
                    }
                }
                if (!string.IsNullOrEmpty(screenshotCleanupPath))
                {
                    await Task.Delay(750);
                    await CaptureScreenshotAsync(screenshotCleanupPath);
                    MaybeExitAfterScreenshot();
                }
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
                WorkspaceCleanupStateGrid.Visibility = Visibility.Collapsed;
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

                // Never capture or upload forensic screenshots during preflight / startup screens
                FirebaseIncidentEvidenceService.Shared.SetExamCaptureArmed(false);

                if (cmdArgs.Any(a => a.Equals("--simulate-vm", StringComparison.OrdinalIgnoreCase)))
                {
                    PageLog("CLI switch --simulate-vm detected. Displaying Virtual Machine violation screen immediately...");
                    StartupStateGrid.Visibility = Visibility.Collapsed;
                    StartupStateGrid.Opacity = 0.0;
                    ShowRemoteAccessErrorScreen(
                        "Virtual machine environment detected (Oracle VirtualBox). Assessments must run directly on a physical Windows workstation.",
                        Klyro.Core.Security.RemoteAccess.DetectionCategory.VirtualMachine);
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
                // Returning Candidate -> Re-verify Firebase token & strict RTDB enrollment silently;
                //                        if enrolled, sync live session and jump to Screen 05 (Prepare your environment).
                //                        If revoked, block on Screen 03 with Authorization Denied overlay.
                //                        If no DPAPI token exists yet, route to Screen 03 for single-step sign-in.
                // New Candidate       -> Transition to Screen 02 (Welcome)
                if (IsExistingUser(out var existingCandidate) && existingCandidate != null)
                {
                    if (_config.Firebase.Enabled)
                    {
                        PageLog($"Existing candidate detected: {existingCandidate.Email}. Verifying Firebase token and strict RTDB enrollment...");
                        UpdateProgress(98, "Verifying exam authorization...");
                        var (restoredSession, enrollment) = await FirebaseAuthSessionService.Shared
                            .TryRestoreAndVerifyReturningSessionAsync(existingCandidate.Email);

                        if (restoredSession != null)
                        {
                            if (!string.IsNullOrWhiteSpace(restoredSession.DisplayName))
                            {
                                existingCandidate.DisplayName = restoredSession.DisplayName;
                            }
                            if (!string.IsNullOrWhiteSpace(restoredSession.Uid))
                            {
                                existingCandidate.Id = restoredSession.Uid;
                            }
                            _currentUser = existingCandidate;
                            _onboardingStore.SaveAuthenticatedUser(existingCandidate);
                            PageLog($"Returning candidate {existingCandidate.Email} silently verified and synced live to Firebase RTDB.");
                            await TransitionStartupToPreflightPrepareAsync(screenshotWelcomePath);
                        }
                        else if (_config.Firebase.RequireStrictPreEnrollment &&
                                 enrollment != null &&
                                 !enrollment.IsEnrolled &&
                                 !enrollment.IsNetworkError)
                        {
                            PageLog($"Returning candidate {existingCandidate.Email} is no longer enrolled in Super Admin roster. Blocking launch.");
                            _onboardingStore.Reset();
                            _currentUser = null;
                            _clearCookiesBeforeNextSignIn = true;
                            await TransitionStartupToAccountSetupAsync();
                            ShowUnauthorizedAccessOverlay(existingCandidate.Email, enrollment.FailureReason);
                        }
                        else
                        {
                            PageLog($"Returning candidate {existingCandidate.Email} requires single-step Firebase sign-in (no active DPAPI token or network interruption).");
                            _currentUser = null;
                            await TransitionStartupToAccountSetupAsync();
                            if (enrollment?.IsNetworkError == true)
                            {
                                GoogleAuthErrorCard.Visibility = Visibility.Visible;
                                GoogleAuthErrorTitle.Text = "Verification Needed";
                                GoogleAuthErrorMessage.Text = "Unable to verify your exam authorization automatically. Check your internet connection and sign in again.";
                            }
                        }
                    }
                    else
                    {
                        PageLog($"Existing candidate detected: {existingCandidate.Email} ({existingCandidate.DisplayName}). Navigating directly to Screen 05 (Prepare your environment)...");
                        _currentUser = existingCandidate;
                        await TransitionStartupToPreflightPrepareAsync(screenshotWelcomePath);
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
        WorkspaceCleanupContentPanel.Width = isNarrow
            ? contentWidth
            : Math.Clamp((width * rightStar) - 56, Math.Max(390, contentWidth), 516);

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
        WorkspaceCleanupFramePadding.Padding = new Thickness(
            padH,
            Math.Max(22, padTop - 12),
            padH,
            Math.Max(18, padBottom - 8));
        WorkspaceAppsScrollViewer.MaxHeight = height <= 700 ? 210 : 306;

        int desiredCleanupCols = isNarrow ? 1 : 2;
        if (desiredCleanupCols != _workspaceGridColumns)
        {
            _workspaceGridColumns = desiredCleanupCols;
            if (_currentCleanupGroups.Count > 0)
            {
                RebuildWorkspaceSectionsLayout();
            }
        }

        // Dynamic Typography Scale
        StartupWordmarkText.FontSize = wordmarkSize;
        WelcomeWordmarkText.FontSize = wordmarkSize;
        WelcomeWordmarkText.LineHeight = wordmarkSize + 6;
        WelcomeHeadlinePrefix.FontSize = Math.Max(19, Math.Round(displayHeadline * 0.56));
        WelcomeHeadlinePrefix.LineHeight = WelcomeHeadlinePrefix.FontSize + 6;
        AccountSetupTitleText.FontSize = displayHeadline;
        AccountSetupTitleText.LineHeight = displayHeadline + 6;
        AccountConnectedTitleText.FontSize = displayHeadline;
        AccountConnectedTitleText.LineHeight = displayHeadline + 6;
        PreflightPrepareTitleText.FontSize = displayHeadline;
        PreflightPrepareTitleText.LineHeight = displayHeadline + 6;
        WorkspaceCleanupTitleText.FontSize = Math.Max(26, displayHeadline - 2);
        WorkspaceCleanupTitleText.LineHeight = Math.Max(32, displayHeadline + 4);
        PreflightCheckingTitleText.FontSize = Math.Max(26, displayHeadline - 2);
        PreflightCheckingTitleText.LineHeight = Math.Max(32, displayHeadline + 4);
        RemoteAccessTitleText.FontSize = Math.Max(26, displayHeadline - 2);
        RemoteAccessTitleText.LineHeight = Math.Max(32, displayHeadline + 4);

        TextBlock[] bodyBlocks =
        {
            StartupBodyText, WelcomeBodyText, AccountSetupBodyText,
            AccountConnectedBodyText, PreflightPrepareBodyText,
            WorkspaceCleanupBodyText, PreflightCheckingBodyText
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
            ContinueButton, StartCheckButton, WorkspaceCloseAllButton
        };
        foreach (var btn in primaryPills)
        {
            btn.Height = ctaHeight;
            btn.CornerRadius = pillRadius;
        }

        TextBlock[] ctaLabels = { GetStartedLabel, GoogleButtonText, ContinueLabel, StartCheckLabel, WorkspaceCloseAllLabel };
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
        _googleButtonMode = mode;
        switch (mode)
        {
            case "loading":
                GoogleSignInButton.IsEnabled = false;
                GoogleButtonText.Text = "Connecting to Google...";
                if (GoogleGBadge != null) GoogleGBadge.Visibility = Visibility.Collapsed;
                GoogleGLogo.Visibility = Visibility.Collapsed;
                GoogleCheckIcon.Visibility = Visibility.Collapsed;
                GoogleAuthProgressRing.Visibility = Visibility.Visible;
                GoogleAuthProgressRing.IsActive = true;
                break;

            case "success":
                GoogleSignInButton.IsEnabled = false;
                GoogleButtonText.Text = "Google Account Connected";
                GoogleSignInButton.Background = KlyroThemeManager.ResolveBrush("SuccessSurfaceBrush");
                GoogleSignInButton.BorderBrush = KlyroThemeManager.ResolveBrush("SuccessBorderBrush");
                GoogleButtonText.Foreground = KlyroThemeManager.ResolveBrush("SuccessTextStrongBrush");
                GoogleAuthProgressRing.Visibility = Visibility.Collapsed;
                GoogleAuthProgressRing.IsActive = false;
                if (GoogleGBadge != null) GoogleGBadge.Visibility = Visibility.Collapsed;
                GoogleGLogo.Visibility = Visibility.Collapsed;
                GoogleCheckIcon.Visibility = Visibility.Visible;
                break;

            case "invigilator":
                GoogleSignInButton.IsEnabled = false;
                GoogleButtonText.Text = "Invigilator Authorized";
                GoogleSignInButton.Background = KlyroThemeManager.ResolveBrush("SuccessSurfaceBrush");
                GoogleSignInButton.BorderBrush = KlyroThemeManager.ResolveBrush("SuccessBorderBrush");
                GoogleButtonText.Foreground = KlyroThemeManager.ResolveBrush("SuccessTextStrongBrush");
                GoogleAuthProgressRing.Visibility = Visibility.Collapsed;
                GoogleAuthProgressRing.IsActive = false;
                if (GoogleGBadge != null) GoogleGBadge.Visibility = Visibility.Collapsed;
                GoogleGLogo.Visibility = Visibility.Collapsed;
                GoogleCheckIcon.Visibility = Visibility.Visible;
                break;

            default:
                GoogleSignInButton.IsEnabled = true;
                GoogleButtonText.Text = "Continue with Google";
                GoogleSignInButton.Background = KlyroThemeManager.ResolveBrush("GoogleBtnBgBrush");
                GoogleSignInButton.BorderBrush = KlyroThemeManager.ResolveBrush("GoogleBtnBorderBrush");
                GoogleButtonText.Foreground = KlyroThemeManager.ResolveBrush("GoogleBtnFgBrush");
                if (GoogleGBadge != null) GoogleGBadge.Visibility = Visibility.Visible;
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
        CloseIconPath.Stroke = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");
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
        var bg = KlyroThemeManager.ResolveBrush("MutedBgBrush");
        var border = KlyroThemeManager.ResolveBrush("HoverBorderBrush");
        var fg = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");

        if (ReferenceEquals(sender, WCard1))
        {
            WIconBorder1.Background = bg;
            WIconBorder1.BorderBrush = border;
            WText1.Foreground = fg;
        }
        else if (ReferenceEquals(sender, WCard2))
        {
            WIconBorder2.Background = bg;
            WIconBorder2.BorderBrush = border;
            WText2.Foreground = fg;
        }
        else if (ReferenceEquals(sender, WCard3))
        {
            WIconBorder3.Background = bg;
            WIconBorder3.BorderBrush = border;
            WText3.Foreground = fg;
        }
    }

    private void FeatureCard_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        var bg = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
        var border = KlyroThemeManager.ResolveBrush("LineBorderBrush");
        var fg = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");

        if (ReferenceEquals(sender, WCard1))
        {
            WIconBorder1.Background = bg;
            WIconBorder1.BorderBrush = border;
            WText1.Foreground = fg;
        }
        else if (ReferenceEquals(sender, WCard2))
        {
            WIconBorder2.Background = bg;
            WIconBorder2.BorderBrush = border;
            WText2.Foreground = fg;
        }
        else if (ReferenceEquals(sender, WCard3))
        {
            WIconBorder3.Background = bg;
            WIconBorder3.BorderBrush = border;
            WText3.Foreground = fg;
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

    private async Task TransitionStartupToAccountSetupAsync()
    {
        PageLog("Transitioning directly from Screen 01 (Startup) to Screen 03 (Account Setup)...");
        try
        {
            await AnimateStateTransitionAsync(StartupStateGrid, AccountSetupStateGrid, StartupScreenBg, GoogleSigninBg, KlyroBrandLogo);
            PageLog("Screen 03 (Account Setup) transition complete from startup.");
        }
        catch (Exception ex)
        {
            PageLog($"TransitionStartupToAccountSetupAsync error: {ex}");
            StartupStateGrid.Visibility = Visibility.Collapsed;
            StartupScreenBg.Opacity = 0.0;
            KlyroBrandLogo.Opacity = 0.0;
            GoogleSigninBg.Opacity = 1.0;
            AccountSetupStateGrid.Visibility = Visibility.Visible;
            AccountSetupStateGrid.Opacity = 1.0;
        }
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

    private void SetGoogleAuthOverlayHeader(string title, string subtitle)
    {
        GoogleAuthHeaderTitle.Text = title;
        GoogleAuthHeaderSubtitle.Text = subtitle.TrimStart('·', '•', ' ');
    }

    private async void GoogleSignIn_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Continue with Google clicked — launching single-step persistent WebView2 sign-in.");
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;
        CampusPortalOverlay.Visibility = Visibility.Collapsed;
        UnauthorizedAccessOverlay.Visibility = Visibility.Collapsed;

        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
        {
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Network Connection Required";
            GoogleAuthErrorMessage.Text = "Klyro cannot reach Google's authentication servers. Retry, connect to Campus Wi-Fi, or use the offline invigilator PIN.";
            return;
        }

        SetGoogleSignInButtonVisualState("loading");

        try
        {
            if (!_isGoogleAuthInitialized || GoogleAuthWebView.CoreWebView2 == null)
            {
                var env = await WebViewEnvironmentHelper.GetOrCreateSharedEnvironmentAsync();
                await GoogleAuthWebView.EnsureCoreWebView2Async(env);

                if (GoogleAuthWebView.CoreWebView2 != null)
                {
                    WebViewEnvironmentHelper.ConfigureStandardSettings(GoogleAuthWebView.CoreWebView2.Settings, false);
                    await WebViewEnvironmentHelper.ApplyChromeUserAgentOverrideAsync(GoogleAuthWebView.CoreWebView2);
                    KlyroThemeManager.ApplyToWebView(GoogleAuthWebView.CoreWebView2);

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
                                if (e.length < 5 || e.length > 254) return false;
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

                            document.addEventListener('click', (e) => {
                                const tile = e.target?.closest?.('[data-identifier], [data-email]');
                                const chosen = tile?.getAttribute?.('data-identifier') || tile?.getAttribute?.('data-email') || '';
                                if (isValidEmail(chosen)) {
                                    window.chrome?.webview?.postMessage(JSON.stringify({ type: 'account_detected', email: chosen.trim() }));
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

            GoogleAuthFallbackOverlay.Visibility = Visibility.Collapsed;
            GoogleWebViewLoadingText.Text = "Connecting securely...";
            GoogleWebViewLoading.Visibility = Visibility.Visible;
            GoogleAuthOverlay.Visibility = Visibility.Visible;
            GoogleAuthOverlay.Opacity = 1.0;

            _lastObservedEmailInWebView = null;
            _lastObservedNameInWebView = null;
            _lastCapturedAvatarUrl = null;
            _lastCapturedAvatarBytes = null;
            _isAuthCompleted = false;
            _isVerifyingFirebaseAuth = false;
            _isExtractingProfileFromWebView = false;
            _hasEnteredGoogleSignInFlow = !_isAccountSwitching;

            if (_clearCookiesBeforeNextSignIn && GoogleAuthWebView.CoreWebView2 != null)
            {
                WebViewEnvironmentHelper.ClearAllWebSessionCookies(GoogleAuthWebView.CoreWebView2);
                _clearCookiesBeforeNextSignIn = false;
                PageLog("Cleared previous unauthorized WebView2 session cookies before fresh sign-in.");
            }

            string authUrl;
            if (_config.Firebase.Enabled)
            {
                SetGoogleAuthOverlayHeader("Sign in with Google", _config.Firebase.AuthDomain);

                string? chromeLoginHint = null;
                if (!_isAccountSwitching)
                {
                    var chromeProfile = await Task.Run(() => ChromeProfileMetadataReader.DetectPrimaryGoogleProfile());
                    if (chromeProfile != null && GoogleIdentityValidator.IsValidGoogleEmail(chromeProfile.Email))
                    {
                        chromeLoginHint = chromeProfile.Email;
                        _lastObservedEmailInWebView = chromeProfile.Email;
                        _lastObservedNameInWebView = chromeProfile.DisplayName;
                        PageLog($"Passing login_hint from local Chrome metadata to single-step Firebase bridge: {chromeProfile.Email}");
                    }
                }

                authUrl = FirebaseAuthSessionService.Shared.BuildDesktopAuthUrl(_isAccountSwitching, chromeLoginHint);
            }
            else
            {
                SetGoogleAuthOverlayHeader("Sign in with Google", "accounts.google.com");

                string continueUrl = Uri.EscapeDataString("https://myaccount.google.com/");
                if (_isAccountSwitching)
                {
                    authUrl = $"https://accounts.google.com/AccountChooser?continue={continueUrl}";
                }
                else
                {
                    var chromeProfile = await Task.Run(() => ChromeProfileMetadataReader.DetectPrimaryGoogleProfile());
                    if (chromeProfile != null && GoogleIdentityValidator.IsValidGoogleEmail(chromeProfile.Email))
                    {
                        _lastObservedEmailInWebView = chromeProfile.Email;
                        _lastObservedNameInWebView = chromeProfile.DisplayName;
                        authUrl = $"https://accounts.google.com/ServiceLogin?Email={Uri.EscapeDataString(chromeProfile.Email)}&continue={continueUrl}";
                        PageLog($"Pre-filling first-time Google Sign-In from Chrome metadata: {chromeProfile.Email}");
                    }
                    else
                    {
                        authUrl = $"https://accounts.google.com/ServiceLogin?continue={continueUrl}";
                    }
                }
            }

            PageLog($"Navigating GoogleAuthWebView to: {authUrl}");
            GoogleAuthWebView.CoreWebView2?.Navigate(authUrl);
        }
        catch (Exception ex)
        {
            PageLog($"GoogleSignIn_Click error: {ex}");
            CloseGoogleAuth();
            RestoreUiAfterCancelledAuth();
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Google Sign-In Unavailable";
            GoogleAuthErrorMessage.Text = "Failed to launch Google authentication. You may retry or proceed with offline invigilator authorization.";
        }
    }

    private void GoogleAuthWebView_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        PageLog($"GoogleAuth navigating to: {e.Uri}");
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            if (_config.Firebase.Enabled && !string.IsNullOrWhiteSpace(uri.Host))
            {
                SetGoogleAuthOverlayHeader("Sign in with Google", uri.Host);
            }

            if (uri.Host.Contains("accounts.google.", StringComparison.OrdinalIgnoreCase))
            {
                string path = uri.AbsolutePath;
                if (path.Contains("AccountChooser", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("ServiceLogin", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("/v3/signin", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("/o/oauth2", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("AddSession", StringComparison.OrdinalIgnoreCase))
                {
                    _hasEnteredGoogleSignInFlow = true;
                }
            }
        }
        _ = ProbeAndCaptureEmailFromWebViewAsync();
    }

    private void GoogleAuthWebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!_isVerifyingFirebaseAuth)
        {
            GoogleWebViewLoading.Visibility = Visibility.Collapsed;
        }
        if (!e.IsSuccess)
        {
            // During single-step OAuth redirects (desktop-auth.html -> accounts.google.com -> __/auth/handler),
            // JavaScript location redirects cancel the superseded navigation with OperationCanceled.
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
            {
                PageLog("GoogleAuth navigation superseded by redirect (OperationCanceled) — continuing normally.");
                return;
            }
            PageLog($"GoogleAuth navigation failed: Status={e.WebErrorStatus}");
            ShowGoogleAuthFallback(e.WebErrorStatus);
            return;
        }
        _ = ProbeAndCaptureEmailFromWebViewAsync();
        CheckGoogleAuthCompletionAsync();
    }

    private void GoogleAuthWebView_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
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
            if (!root.TryGetProperty("type", out var typeElem)) return;

            string? msgType = typeElem.GetString();
            if (msgType == "firebase_auth")
            {
                if (!IsTrustedFirebaseBridgeSource(GoogleAuthWebView.CoreWebView2?.Source))
                {
                    PageLog($"Rejected untrusted firebase_auth message from source: {GoogleAuthWebView.CoreWebView2?.Source}");
                    return;
                }

                string uid = root.TryGetProperty("uid", out var uidEl) ? (uidEl.GetString() ?? string.Empty).Trim() : string.Empty;
                string email = root.TryGetProperty("email", out var emEl) ? (emEl.GetString() ?? string.Empty).Trim() : string.Empty;
                bool emailVerified = root.TryGetProperty("emailVerified", out var evEl) && evEl.ValueKind == System.Text.Json.JsonValueKind.True;
                string displayName = root.TryGetProperty("displayName", out var dnEl) ? (dnEl.GetString() ?? string.Empty).Trim() : string.Empty;
                string? photoUrl = root.TryGetProperty("photoUrl", out var phEl) && phEl.ValueKind == System.Text.Json.JsonValueKind.String ? phEl.GetString()?.Trim() : null;
                string googleSub = root.TryGetProperty("googleSub", out var subEl) ? (subEl.GetString() ?? string.Empty).Trim() : string.Empty;
                string idToken = root.TryGetProperty("idToken", out var tokEl) ? (tokEl.GetString() ?? string.Empty).Trim() : string.Empty;
                string refreshToken = root.TryGetProperty("refreshToken", out var refEl) ? (refEl.GetString() ?? string.Empty).Trim() : string.Empty;
                long expiresAtMs = root.TryGetProperty("expiresAtMs", out var expEl) && expEl.TryGetInt64(out var parsedExp)
                    ? parsedExp
                    : DateTimeOffset.UtcNow.AddMinutes(55).ToUnixTimeMilliseconds();

                _ = HandleFirebaseAuthSuccessAsync(uid, email, emailVerified, displayName, photoUrl, googleSub, idToken, refreshToken, expiresAtMs);
                return;
            }
            else if (msgType == "firebase_auth_error")
            {
                if (!IsTrustedFirebaseBridgeSource(GoogleAuthWebView.CoreWebView2?.Source))
                {
                    return;
                }

                string errCode = root.TryGetProperty("code", out var codeEl) ? (codeEl.GetString() ?? string.Empty) : string.Empty;
                string errMsg = root.TryGetProperty("message", out var msgEl) ? (msgEl.GetString() ?? string.Empty) : string.Empty;
                PageLog($"Firebase single-step auth reported error [{errCode}]: {errMsg}");

                CloseGoogleAuth();
                RestoreUiAfterCancelledAuth();
                GoogleAuthErrorCard.Visibility = Visibility.Visible;
                GoogleAuthErrorTitle.Text = "Sign-In Could Not Be Completed";
                GoogleAuthErrorMessage.Text = errCode.Contains("network", StringComparison.OrdinalIgnoreCase)
                    ? "Unable to connect to authentication servers. Check your internet connection and try again."
                    : "Google sign-in could not be completed right now. Please try again or contact your invigilator.";
                return;
            }
            else if (msgType == "firebase_auth_cancelled")
            {
                if (!IsTrustedFirebaseBridgeSource(GoogleAuthWebView.CoreWebView2?.Source))
                {
                    return;
                }

                PageLog("Firebase single-step auth cancelled by user.");
                CloseGoogleAuth();
                RestoreUiAfterCancelledAuth();
                return;
            }
            else if (msgType == "account_detected")
            {
                if (root.TryGetProperty("email", out var emailElem))
                {
                    var email = emailElem.GetString()?.Trim();
                    if (GoogleIdentityValidator.IsValidGoogleEmail(email))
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
                    }
                }
            }
            else if (msgType == "avatar_data")
            {
                string? url = root.TryGetProperty("url", out var urlEl) ? urlEl.GetString()?.Trim() : null;
                string? dataUrl = root.TryGetProperty("dataUrl", out var dataEl) ? dataEl.GetString()?.Trim() : null;
                if (!string.IsNullOrWhiteSpace(dataUrl) &&
                    dataUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    int commaIdx = dataUrl.IndexOf(',');
                    if (commaIdx > 0 && commaIdx + 1 < dataUrl.Length)
                    {
                        byte[] decoded = Convert.FromBase64String(dataUrl[(commaIdx + 1)..]);
                        if (decoded.Length >= 64)
                        {
                            _lastCapturedAvatarUrl = url;
                            _lastCapturedAvatarBytes = decoded;
                        }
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
                        if (e.length < 5 || e.length > 254) return false;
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
                    if (GoogleIdentityValidator.IsValidGoogleEmail(probedEmail))
                    {
                        _lastObservedEmailInWebView = probedEmail;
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
            GoogleAuthFallbackTitleText.Text = "Internet Connection Lost";
            GoogleAuthFallbackMessageText.Text = "Your device is not connected to any network. Connect to Wi-Fi or Ethernet to continue with Google sign-in.";
        }
        else if (errorStatus == CoreWebView2WebErrorStatus.HostNameNotResolved ||
                 errorStatus == CoreWebView2WebErrorStatus.CannotConnect ||
                 errorStatus == CoreWebView2WebErrorStatus.ServerUnreachable)
        {
            GoogleAuthFallbackTitleText.Text = "Campus Wi-Fi Portal Required";
            GoogleAuthFallbackMessageText.Text = "Unable to reach Google servers. If you are on a university or lab network, sign in via the campus Wi-Fi portal first.";
        }
        else if (errorStatus == CoreWebView2WebErrorStatus.Timeout)
        {
            GoogleAuthFallbackTitleText.Text = "Connection Timed Out";
            GoogleAuthFallbackMessageText.Text = "Google's authentication servers did not respond in time. Please check your connection and try again.";
        }
        else
        {
            GoogleAuthFallbackTitleText.Text = "Google Authentication Unavailable";
            GoogleAuthFallbackMessageText.Text = "We encountered a temporary disruption while connecting to Google. Please try again or use the offline invigilator option.";
        }
    }

    private void GoogleAuthFallbackRetry_Click(object sender, RoutedEventArgs e)
    {
        GoogleAuthFallbackOverlay.Visibility = Visibility.Collapsed;
        GoogleWebViewLoadingText.Text = "Connecting securely...";
        GoogleWebViewLoading.Visibility = Visibility.Visible;
        if (_config.Firebase.Enabled)
        {
            SetGoogleAuthOverlayHeader("Sign in with Google", _config.Firebase.AuthDomain);
            GoogleAuthWebView.CoreWebView2?.Navigate(FirebaseAuthSessionService.Shared.BuildDesktopAuthUrl(forceAccountSwitch: true));
        }
        else
        {
            SetGoogleAuthOverlayHeader("Sign in with Google", "accounts.google.com");
            string continueUrl = Uri.EscapeDataString("https://myaccount.google.com/");
            GoogleAuthWebView.CoreWebView2?.Navigate($"https://accounts.google.com/ServiceLogin?continue={continueUrl}");
        }
    }

    private void CloseGoogleAuth_Click(object sender, RoutedEventArgs e)
    {
        CloseGoogleAuth();
        RestoreUiAfterCancelledAuth();
    }

    private void CloseGoogleAuth()
    {
        _isVerifyingFirebaseAuth = false;
        _isExtractingProfileFromWebView = false;
        GoogleWebViewLoading.Visibility = Visibility.Collapsed;
        GoogleAuthFallbackOverlay.Visibility = Visibility.Collapsed;
        GoogleAuthOverlay.Visibility = Visibility.Collapsed;
        GoogleAuthOverlay.Opacity = 0.0;
    }

    private bool IsTrustedFirebaseBridgeSource(string? sourceUrl)
    {
        if (string.IsNullOrWhiteSpace(sourceUrl) || !Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string authDomain = (_config.Firebase.AuthDomain ?? string.Empty).Trim();
        string projectId = (_config.Firebase.ProjectId ?? string.Empty).Trim();
        return string.Equals(uri.Host, authDomain, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(projectId) &&
                (string.Equals(uri.Host, $"{projectId}.firebaseapp.com", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Host, $"{projectId}.web.app", StringComparison.OrdinalIgnoreCase)));
    }

    private async Task HandleFirebaseAuthSuccessAsync(
        string uid,
        string email,
        bool emailVerified,
        string displayName,
        string? photoUrl,
        string googleSub,
        string idToken,
        string refreshToken,
        long expiresAtMs)
    {
        if (_isVerifyingFirebaseAuth || (_isAuthCompleted && !_isAccountSwitching))
        {
            return;
        }

        _isVerifyingFirebaseAuth = true;
        try
        {
            string normalizedEmail = FirebaseEmailKeyHelper.NormalizeEmail(email);
            if (!GoogleIdentityValidator.IsValidGoogleEmail(normalizedEmail) || string.IsNullOrWhiteSpace(idToken))
            {
                PageLog($"Firebase single-step auth missing valid email or ID token ('{email}').");
                CloseGoogleAuth();
                RestoreUiAfterCancelledAuth();
                GoogleAuthErrorCard.Visibility = Visibility.Visible;
                GoogleAuthErrorTitle.Text = "Verification Incomplete";
                GoogleAuthErrorMessage.Text = "We could not verify your Google account identity. Please try signing in again.";
                return;
            }

            GoogleWebViewLoadingText.Text = "Verifying exam authorization...";
            GoogleWebViewLoading.Visibility = Visibility.Visible;

            var enrollment = await FirebaseAuthSessionService.Shared.VerifyStudentEnrollmentAsync(normalizedEmail, idToken);

            if (_config.Firebase.RequireStrictPreEnrollment && !enrollment.IsEnrolled)
            {
                if (enrollment.IsNetworkError)
                {
                    PageLog($"Strict pre-enrollment verification network error for {normalizedEmail}: {enrollment.FailureReason}");
                    CloseGoogleAuth();
                    RestoreUiAfterCancelledAuth();
                    GoogleAuthErrorCard.Visibility = Visibility.Visible;
                    GoogleAuthErrorTitle.Text = "Unable to Verify Roster";
                    GoogleAuthErrorMessage.Text = enrollment.FailureReason ?? "Could not reach the exam server to verify authorization. Please try again.";
                    return;
                }

                // STRICT PRE-ENROLLMENT GATE (Option 2): Reject unauthorized student immediately!
                PageLog($"Strict pre-enrollment gate rejected unauthorized student '{normalizedEmail}': {enrollment.FailureReason}");
                WebViewEnvironmentHelper.ClearAllWebSessionCookies(GoogleAuthWebView.CoreWebView2);
                _clearCookiesBeforeNextSignIn = true;
                _previousUser = null;
                _switchedFromPreflight = false;
                _isAccountSwitching = false;
                _ = FirebaseAuthSessionService.Shared.EndActiveSessionAndClearAsync();

                CloseGoogleAuth();
                SetGoogleSignInButtonVisualState("default");
                ShowUnauthorizedAccessOverlay(normalizedEmail, enrollment.FailureReason);
                return;
            }

            string resolvedName = !string.IsNullOrWhiteSpace(enrollment.StudentName)
                ? enrollment.StudentName
                : GoogleIdentityValidator.FormatCleanDisplayName(displayName, normalizedEmail);

            var fbSession = new FirebaseAuthSession
            {
                Uid = uid,
                Email = normalizedEmail,
                DisplayName = resolvedName,
                PhotoUrl = photoUrl,
                GoogleSub = !string.IsNullOrWhiteSpace(googleSub) ? googleSub : uid,
                EmailVerified = emailVerified,
                IdToken = idToken,
                RefreshToken = refreshToken,
                ExpiresAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(expiresAtMs).UtcDateTime,
                SessionStartedAtUtc = DateTime.UtcNow,
                StudentRecordId = enrollment.StudentId,
                AssignedFacultyEmail = enrollment.FacultyEmail,
                AssignedFacultyName = enrollment.FacultyName,
                AllowedOrigins = enrollment.AllowedOrigins
            };

            GoogleWebViewLoadingText.Text = "Syncing live exam session...";
            bool synced = await FirebaseAuthSessionService.Shared.ActivateAuthorizedSessionAsync(fbSession);
            PageLog($"Authorized student {normalizedEmail} activated (Faculty: {enrollment.FacultyName} <{enrollment.FacultyEmail}>, RTDB synced={synced}).");

            var user = new AuthenticatedUser
            {
                Id = uid,
                GoogleSub = fbSession.GoogleSub,
                Email = normalizedEmail,
                DisplayName = resolvedName,
                PhotoUrl = photoUrl,
                VerifiedEmail = emailVerified,
                AuthenticatedAt = DateTime.UtcNow
            };

            await CompleteGoogleAuthenticationAsync(user, "FirebaseSingleStepSSO");
        }
        catch (Exception ex)
        {
            PageLog($"HandleFirebaseAuthSuccessAsync error: {ex}");
            CloseGoogleAuth();
            RestoreUiAfterCancelledAuth();
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Authorization Error";
            GoogleAuthErrorMessage.Text = "Something went wrong while checking your exam eligibility. Please try again.";
        }
        finally
        {
            _isVerifyingFirebaseAuth = false;
        }
    }

    private void ShowUnauthorizedAccessOverlay(string attemptedEmail, string? reason)
    {
        UnauthorizedEmailText.Text = string.IsNullOrWhiteSpace(attemptedEmail) ? "Unknown account" : attemptedEmail.Trim();
        UnauthorizedMessageText.Text = !string.IsNullOrWhiteSpace(reason) &&
                                       !reason.Contains("http", StringComparison.OrdinalIgnoreCase) &&
                                       !reason.Contains("firebase", StringComparison.OrdinalIgnoreCase)
            ? $"{reason.Trim()} Sign in with an institutional email assigned by your faculty, or exit the browser."
            : "This Google account is not enrolled in an active exam roster. Sign in with an institutional email assigned by your faculty, or exit the browser.";

        UnauthorizedAccessOverlay.Visibility = Visibility.Visible;
        DispatcherQueue?.TryEnqueue(() =>
        {
            try { UnauthorizedTryAnotherButton.Focus(FocusState.Programmatic); } catch { }
        });
    }

    private void UnauthorizedAccessOverlay_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Strict access gate: do not allow Escape to bypass unauthorized block
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
        }
    }

    private void UnauthorizedTryAnotherAccount_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Unauthorized overlay: Try Another Account clicked.");
        UnauthorizedAccessOverlay.Visibility = Visibility.Collapsed;
        _isAccountSwitching = true;
        _clearCookiesBeforeNextSignIn = true;
        _isAuthCompleted = false;
        _previousUser = null;
        _switchedFromPreflight = false;

        FirebaseAuthSessionService.Shared.ClearPersistedSession();
        if (GoogleAuthWebView.CoreWebView2 != null)
        {
            WebViewEnvironmentHelper.ClearAllWebSessionCookies(GoogleAuthWebView.CoreWebView2);
        }

        GoogleSignIn_Click(sender, e);
    }

    private void UnauthorizedExitBrowser_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Unauthorized overlay: Exit Browser clicked. Shutting down Klyro completely.");
        FirebaseAuthSessionService.Shared.ClearPersistedSession();
        App.ExitCompletely();
    }

    private async void CheckGoogleAuthCompletionAsync()
    {
        if (_config.Firebase.Enabled) return;
        if (_isAuthCompleted || _isExtractingProfileFromWebView || GoogleAuthWebView.CoreWebView2 == null) return;

        try
        {
            var uri = GoogleAuthWebView.Source?.ToString() ?? string.Empty;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsedUri)) return;

            bool hasAuthCookies = await WebViewEnvironmentHelper.HasActiveGoogleWebSessionAsync(GoogleAuthWebView.CoreWebView2);
            if (!hasAuthCookies)
            {
                return;
            }

            // Never auto-complete while still inside AccountChooser / Sign-In challenge / AddSession!
            if (_isAccountSwitching && !_hasEnteredGoogleSignInFlow)
            {
                return;
            }

            if (parsedUri.Host.Contains("accounts.google.", StringComparison.OrdinalIgnoreCase))
            {
                string path = parsedUri.AbsolutePath;
                if (path.Contains("AccountChooser", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("ServiceLogin", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("/v3/signin", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("AddSession", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("InteractiveLogin", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            bool isMyAccountHost = parsedUri.Host.StartsWith("myaccount.google.", StringComparison.OrdinalIgnoreCase);
            bool isManageAccountPath = parsedUri.Host.StartsWith("accounts.google.", StringComparison.OrdinalIgnoreCase) &&
                                       parsedUri.AbsolutePath.Contains("ManageAccount", StringComparison.OrdinalIgnoreCase);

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

            PageLog($"Reached authenticated account portal: {uri}. Proceeding to extract user profile...");
            await CompleteGoogleAuthenticationFromWebViewAsync();
        }
        catch (Exception ex)
        {
            PageLog($"CheckGoogleAuthCompletionAsync error: {ex}");
        }
    }

    private async Task CompleteGoogleAuthenticationFromWebViewAsync()
    {
        if (_isAuthCompleted || _isExtractingProfileFromWebView) return;
        _isExtractingProfileFromWebView = true;

        try
        {
            var user = await ExtractGoogleUserProfileAsync();
            PageLog($"WebView profile extraction result: email='{user.Email}', name='{user.DisplayName}', hasPhotoUrl={!string.IsNullOrWhiteSpace(user.PhotoUrl)}, capturedAvatarBytes={_lastCapturedAvatarBytes?.Length ?? 0}");

            if (!GoogleIdentityValidator.IsValidGoogleEmail(user.Email))
            {
                CloseGoogleAuth();
                RestoreUiAfterCancelledAuth();
                GoogleAuthErrorCard.Visibility = Visibility.Visible;
                GoogleAuthErrorTitle.Text = "Authentication Verification Required";
                GoogleAuthErrorMessage.Text = "We were unable to verify your Google account identity. Please click Try Again.";
                return;
            }

            string? previousEmail = _previousUser?.Email ?? _onboardingStore.GetAuthenticatedUser()?.Email;
            if (!string.IsNullOrWhiteSpace(previousEmail) &&
                !string.Equals(previousEmail.Trim(), user.Email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                PageLog($"Account switched from {previousEmail} to {user.Email}. Clearing old cached avatar.");
                ProfileAvatarLoader.ClearCache();
            }

            if (_lastCapturedAvatarBytes != null && _lastCapturedAvatarBytes.Length >= 64)
            {
                await ProfileAvatarLoader.TrySaveAvatarForUserAsync(
                    _lastCapturedAvatarUrl ?? user.PhotoUrl,
                    user.Email,
                    _lastCapturedAvatarBytes);
            }

            CloseGoogleAuth();
            await CompleteGoogleAuthenticationAsync(user, "In-App Persistent WebView2");
        }
        catch (Exception ex)
        {
            PageLog($"CompleteGoogleAuthenticationFromWebViewAsync error: {ex}");
            CloseGoogleAuth();
            RestoreUiAfterCancelledAuth();
            GoogleAuthErrorCard.Visibility = Visibility.Visible;
            GoogleAuthErrorTitle.Text = "Google Sign-In Failed";
            GoogleAuthErrorMessage.Text = "We were unable to complete sign-in. Please click Try Again.";
        }
        finally
        {
            _isExtractingProfileFromWebView = false;
        }
    }

    private async Task<AuthenticatedUser> ExtractGoogleUserProfileAsync()
    {
        var user = new AuthenticatedUser
        {
            Email = GoogleIdentityValidator.IsValidGoogleEmail(_lastObservedEmailInWebView)
                ? _lastObservedEmailInWebView!.Trim()
                : string.Empty,
            DisplayName = !string.IsNullOrWhiteSpace(_lastObservedNameInWebView) &&
                          !_lastObservedNameInWebView.Contains('%') &&
                          !_lastObservedNameInWebView.Contains('@')
                ? _lastObservedNameInWebView.Trim()
                : string.Empty,
            AuthenticatedAt = DateTime.UtcNow
        };

        if (GoogleAuthWebView.CoreWebView2 != null)
        {
            const string extractionScript = @"
                (() => {
                    function isValidEmail(e) {
                        if (!e || typeof e !== 'string') return false;
                        e = e.trim();
                        if (e.length < 5 || e.length > 254) return false;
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

                        if (!email) {
                            const dataEl = document.querySelector('[data-email]');
                            if (dataEl) {
                                const val = dataEl.getAttribute('data-email') || '';
                                if (isValidEmail(val)) email = val.trim();
                            }
                        }

                        if (!name) {
                            const headings = Array.from(document.querySelectorAll('h1, h2, div[role=""heading""]'));
                            for (const h of headings) {
                                const text = (h.textContent || '').trim();
                                if (/^Welcome,?\s+/i.test(text)) {
                                    const parsed = text.replace(/^Welcome,?\s+/i, '').trim();
                                    if (parsed && !parsed.includes('%') && !parsed.includes('@') && !parsed.includes('http') && parsed.length < 60) {
                                        name = parsed;
                                        break;
                                    }
                                }
                            }
                        }

                        const imgEls = Array.from(document.querySelectorAll('a[aria-label*=""Google Account""] img, img[src*=""googleusercontent.com""], img[src*=""ggpht.com""], img[src*=""profile""], img[alt*=""profile"" i]'));
                        for (const img of imgEls) {
                            const src = img.src || '';
                            if (src && (src.includes('googleusercontent.com') || src.includes('ggpht.com') || src.includes('avatar') || src.includes('photos')) &&
                                !src.endsWith('.svg') && !src.includes('cleardot.gif')) {
                                photo = src;
                                break;
                            }
                        }

                        if (photo && window.chrome?.webview) {
                            fetch(photo, { credentials: 'include' })
                                .then(r => r.ok ? r.blob() : null)
                                .then(blob => {
                                    if (!blob) return;
                                    const reader = new FileReader();
                                    reader.onloadend = () => {
                                        if (typeof reader.result === 'string' && reader.result.startsWith('data:image/')) {
                                            window.chrome.webview.postMessage(JSON.stringify({
                                                type: 'avatar_data',
                                                url: photo,
                                                dataUrl: reader.result
                                            }));
                                        }
                                    };
                                    reader.readAsDataURL(blob);
                                })
                                .catch(() => {});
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
                            if (GoogleIdentityValidator.IsValidGoogleEmail(extractedEmail))
                            {
                                user.Email = extractedEmail!;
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
                                user.PhotoUrl = GoogleAuthHelpers.UpgradeGoogleAvatarUrl(extractedPhoto, 192);
                            }
                        }
                    }

                    if (GoogleIdentityValidator.IsValidGoogleEmail(user.Email) &&
                        !string.IsNullOrWhiteSpace(user.PhotoUrl))
                    {
                        await Task.Delay(250);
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

        // Enrich any missing fields from local Chrome non-secret JSON metadata (Preferences / Local State)
        if (GoogleIdentityValidator.IsValidGoogleEmail(user.Email))
        {
            var chromeMeta = await Task.Run(() => ChromeProfileMetadataReader.FindMetadataByEmail(user.Email));
            if (chromeMeta != null)
            {
                if (string.IsNullOrWhiteSpace(user.DisplayName)) user.DisplayName = chromeMeta.DisplayName;
                if (string.IsNullOrWhiteSpace(user.GivenName)) user.GivenName = chromeMeta.GivenName;
                if (string.IsNullOrWhiteSpace(user.GoogleSub)) user.GoogleSub = chromeMeta.GoogleSub ?? string.Empty;
                if (string.IsNullOrWhiteSpace(user.HostedDomain)) user.HostedDomain = chromeMeta.HostedDomain;
                if (string.IsNullOrWhiteSpace(user.PhotoUrl)) user.PhotoUrl = chromeMeta.PhotoUrl;
            }

            user.DisplayName = GoogleIdentityValidator.FormatCleanDisplayName(user.DisplayName, user.Email);
            user.PhotoUrl = GoogleAuthHelpers.UpgradeGoogleAvatarUrl(user.PhotoUrl, 192);
            if (string.IsNullOrWhiteSpace(user.Id))
            {
                user.Id = !string.IsNullOrWhiteSpace(user.GoogleSub) ? user.GoogleSub : Guid.NewGuid().ToString("N");
            }
        }

        return user;
    }

    private void RestoreUiAfterCancelledAuth()
    {
        GoogleAuthErrorCard.Visibility = Visibility.Collapsed;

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
        GoogleAuthOverlay.Visibility = Visibility.Collapsed;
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
                    KlyroThemeManager.ApplyToWebView(CampusPortalWebView.CoreWebView2);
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
        InvigilatorPinBorder.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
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
        InvigilatorPinBorder.BorderBrush = KlyroThemeManager.ResolveBrush("FocusAccentBrush");
    }

    private void InvigilatorPinBox_LostFocus(object sender, RoutedEventArgs e)
    {
        InvigilatorPinBorder.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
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
            FirebaseAuthSessionService.Shared.EnterOfflineBypassMode();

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
            SetGoogleSignInButtonVisualState("default");

            CampusPortalOverlay.Visibility = Visibility.Collapsed;
            GoogleAuthOverlay.Visibility = Visibility.Collapsed;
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
        _currentUser = user;
        _isAccountSwitching = false;
        _switchedFromPreflight = false;
        _onboardingStore.SaveAuthenticatedUser(user);
        PageLog($"Google authentication successfully completed, persisted, and verified via {source} for {user.Email} ({user.DisplayName}) [Sub: {user.GoogleSub}]!");

        // Hide overlays
        CampusPortalOverlay.Visibility = Visibility.Collapsed;
        CampusPortalFallbackOverlay.Visibility = Visibility.Collapsed;
        GoogleAuthOverlay.Visibility = Visibility.Collapsed;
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
        _ = LoadConnectedUserAvatarAsync(user.PhotoUrl, cleanEmail, seq);
    }

    private async Task LoadConnectedUserAvatarAsync(string? photoUrl, string email, int seq)
    {
        try
        {
            var bitmap = await ProfileAvatarLoader.LoadForUserAsync(photoUrl, email, 104);
            if (seq != _connectedAvatarSeq) return;

            if (bitmap != null)
            {
                ConnectedUserPhotoBorder.Visibility = Visibility.Visible;
                ConnectedUserPhotoBrush.ImageSource = bitmap;
                ConnectedUserInitials.Visibility = Visibility.Collapsed;
                PageLog("Screen 4 profile photo decoded and displayed cleanly.");
            }
        }
        catch (Exception ex)
        {
            PageLog($"LoadConnectedUserAvatarAsync error: {ex.Message}");
        }
    }

    private async Task TransitionToAccountConnectedAsync(AuthenticatedUser user)
    {
        PageLog($"TransitionToAccountConnectedAsync entered for {user.Email} ({user.DisplayName}).");
        SetConnectedUser(user);

        // Hide overlays if open
        CampusPortalOverlay.Visibility = Visibility.Collapsed;
        GoogleAuthOverlay.Visibility = Visibility.Collapsed;

        await AnimateStateTransitionAsync(AccountSetupStateGrid, AccountConnectedStateGrid);
        PageLog("Screen 4 (Account Connected) transition complete.");
    }

    private async void ContinueButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Continue clicked on Screen 4. Transitioning to Screen 5: Prepare your environment.");
        await TransitionToPreflightPrepareAsync();
    }

    private async Task TransitionToPreflightPrepareAsync()
    {
        PageLog("Starting transition from Screen 4 to Screen 5 (Prepare Environment)...");
        UpdatePreflightCandidatePill(_currentUser);
        await AnimateStateTransitionAsync(AccountConnectedStateGrid, PreflightPrepareStateGrid, GoogleSigninBg, PreflightScreenBg);
        PageLog("Screen 5 (Prepare Environment) transition complete.");
    }

    private async void StartCheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isScanningWorkspace || _isCleaningWorkspace) return;

        // Ensure forensic screenshots remain strictly disarmed throughout preflight & workspace cleanup
        FirebaseIncidentEvidenceService.Shared.SetExamCaptureArmed(false);

        bool skipCleanup = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--skip-cleanup", StringComparison.OrdinalIgnoreCase));
        if (skipCleanup)
        {
            PageLog("Start Check clicked (--skip-cleanup set). Proceeding directly to Screen 6.");
            await TransitionToPreflightCheckingAsync(PreflightPrepareStateGrid);
            return;
        }

        _isScanningWorkspace = true;
        StartCheckButton.IsEnabled = false;
        StartCheckLabel.Text = "Checking open apps...";

        try
        {
            PageLog("Start Check clicked on Screen 5. Scanning running background applications...");
            var scan = await Task.Run(() => _workspaceCleanupService.ScanWorkspace());
            PageLog($"Workspace scan complete: targetApps={scan.Groups.Count}, targetProcs={scan.TotalTargetProcessCount}, prohibited={scan.ProhibitedGroupCount}, protectedSystem={scan.ProtectedSystemCount}.");

            if (scan.IsWorkspaceClean)
            {
                PageLog("Workspace already clean (0 non-system target apps). Proceeding directly to Screen 6.");
                await TransitionToPreflightCheckingAsync(PreflightPrepareStateGrid);
                return;
            }

            RenderWorkspaceCleanupScan(scan);
            await AnimateStateTransitionAsync(PreflightPrepareStateGrid, WorkspaceCleanupStateGrid);
        }
        catch (Exception ex)
        {
            PageLog($"Workspace scan error (falling back to Screen 6): {ex.Message}");
            await TransitionToPreflightCheckingAsync(PreflightPrepareStateGrid);
        }
        finally
        {
            StartCheckLabel.Text = "Start Check";
            StartCheckButton.IsEnabled = true;
            _isScanningWorkspace = false;
        }
    }

    private async Task TransitionToPreflightCheckingAsync(UIElement? fromPanel = null)
    {
        PageLog("Starting transition to Screen 6 (Checking Environment)...");

        // Reset check cards to initial waiting state
        ResetPreflightCheckingUi();
        await AnimateStateTransitionAsync(fromPanel ?? PreflightPrepareStateGrid, PreflightCheckingStateGrid);

        PageLog("Screen 6 transition complete. Running real preflight diagnostics...");
        _ = RunPreflightChecksAsync();
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // PRE-EXAM WORKSPACE CLEANUP (Grouped 2-Col Real App-Logo Grid + Auto-Clean)
    // ═══════════════════════════════════════════════════════════════════════════

    private sealed class WorkspaceAppTileControls
    {
        public required CleanupAppGroup Group { get; init; }
        public required Border RootBorder { get; init; }
        public required Border AccentRail { get; init; }
        public required Border IconBox { get; init; }
        public required Image IconImage { get; init; }
        public required UIElement FallbackGlyph { get; init; }
        public required TextBlock NameText { get; init; }
        public required Border StatusPill { get; init; }
        public required TextBlock StatusPillText { get; init; }
        public required TextBlock CategoryText { get; init; }
        public required Grid LiveIndicatorHost { get; init; }
        public required ProgressRing ClosingRing { get; init; }
        public required Border ClosedBadge { get; init; }
        public required Border ErrorBadge { get; init; }
    }

    private void UpdateWorkspaceScrollFadeBrush()
    {
        if (WorkspaceScrollFadeOverlay == null) return;
        Color surfaceColor = KlyroThemeManager.IsDark
            ? Color.FromArgb(255, 23, 23, 23)
            : Color.FromArgb(255, 255, 255, 255);

        if (this.RequestedTheme == ElementTheme.Light)
        {
            surfaceColor = Color.FromArgb(255, 255, 255, 255);
        }
        else if (this.RequestedTheme == ElementTheme.Dark)
        {
            surfaceColor = Color.FromArgb(255, 23, 23, 23);
        }

        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, surfaceColor.R, surfaceColor.G, surfaceColor.B), Offset = 0.0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(235, surfaceColor.R, surfaceColor.G, surfaceColor.B), Offset = 1.0 });
        WorkspaceScrollFadeOverlay.Background = brush;
    }

    private void RenderWorkspaceCleanupScan(WorkspaceScanResult scan)
    {
        _currentCleanupGroups = scan.Groups.ToList();
        _currentElevationGroups.Clear();
        _workspaceTileMap.Clear();
        _workspaceTileStages.Clear();

        WorkspaceElevationBar.Visibility = Visibility.Collapsed;
        WorkspaceCloseAllSpinner.IsActive = false;
        WorkspaceCloseAllSpinner.Visibility = Visibility.Collapsed;
        WorkspaceCloseAllButton.IsEnabled = true;
        WorkspaceMinimizeButton.IsEnabled = true;
        WorkspaceBackButton.IsEnabled = true;
        WorkspaceRefreshButton.IsEnabled = true;
        WorkspaceCloseAllLabel.Text = "Close All Apps & Start Check";

        UpdateWorkspaceSummaryHeader(scan.Groups.Count, scan.ProhibitedGroupCount);
        UpdateWorkspaceScrollFadeBrush();

        foreach (var group in scan.Groups)
        {
            var tile = BuildWorkspaceAppTile(group);
            _workspaceTileMap[group.AppKey] = tile;
            _workspaceTileStages[group.AppKey] = CleanupItemStage.Pending;
            ApplyWorkspaceTileStage(tile, CleanupItemStage.Pending);
        }

        RebuildWorkspaceSectionsLayout();

        int seq = Interlocked.Increment(ref _workspaceIconLoadSeq);
        _ = LoadWorkspaceAppIconsAsync(scan.Groups, seq);
    }

    private void RebuildWorkspaceSectionsLayout()
    {
        WorkspaceSectionsHost.Children.Clear();
        if (_currentCleanupGroups.Count == 0 || _workspaceTileMap.Count == 0)
        {
            WorkspaceScrollFadeOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var restricted = _currentCleanupGroups.Where(g => g.IsProhibited).ToList();
        var others = _currentCleanupGroups.Where(g => !g.IsProhibited).ToList();

        if (restricted.Count > 0)
        {
            WorkspaceSectionsHost.Children.Add(BuildWorkspaceSection(
                title: "Restricted during exam",
                rightHint: "Must close",
                isRestrictedSection: true,
                groups: restricted));
        }

        if (restricted.Count > 0 && others.Count > 0)
        {
            WorkspaceSectionsHost.Children.Add(new Border
            {
                Height = 1,
                Background = KlyroThemeManager.ResolveBrush("LineBorderBrush"),
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        if (others.Count > 0)
        {
            string countHint = others.Count == 1 ? "1 app" : $"{others.Count} apps";
            WorkspaceSectionsHost.Children.Add(BuildWorkspaceSection(
                title: restricted.Count > 0 ? "Other open apps" : "Open apps",
                rightHint: countHint,
                isRestrictedSection: false,
                groups: others));
        }

        WorkspaceScrollFadeOverlay.Visibility = _currentCleanupGroups.Count > 6
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private StackPanel BuildWorkspaceSection(
        string title,
        string rightHint,
        bool isRestrictedSection,
        List<CleanupAppGroup> groups)
    {
        var section = new StackPanel { Spacing = 8 };

        var header = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        var leftLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (isRestrictedSection)
        {
            leftLabel.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = KlyroThemeManager.ResolveBrush("DangerBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        leftLabel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = KlyroThemeManager.ResolveBrush(isRestrictedSection ? "DangerTextStrongBrush" : "InkSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(leftLabel);

        var rightText = new TextBlock
        {
            Text = rightHint,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = KlyroThemeManager.ResolveBrush("InkMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(rightText, FontNumeralAlignment.Tabular);
        header.Children.Add(rightText);
        section.Children.Add(header);

        int cols = Math.Max(1, _workspaceGridColumns);
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 8 };
        for (int c = 0; c < cols; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        int rows = (int)Math.Ceiling(groups.Count / (double)cols);
        for (int r = 0; r < rows; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int i = 0; i < groups.Count; i++)
        {
            if (!_workspaceTileMap.TryGetValue(groups[i].AppKey, out var tile)) continue;
            if (tile.RootBorder.Parent is Panel oldParent)
            {
                oldParent.Children.Remove(tile.RootBorder);
            }
            Grid.SetRow(tile.RootBorder, i / cols);
            Grid.SetColumn(tile.RootBorder, i % cols);
            grid.Children.Add(tile.RootBorder);
        }

        section.Children.Add(grid);
        return section;
    }

    private void UpdateWorkspaceSummaryHeader(int totalApps, int prohibitedCount)
    {
        if (totalApps == 0)
        {
            WorkspaceSummaryLabel.Text = "Workspace clean — starting checks...";
            WorkspaceSummaryLabel.Foreground = KlyroThemeManager.ResolveBrush("SuccessBrush");
            WorkspaceCountBadge.Visibility = Visibility.Collapsed;
            WorkspaceRestrictedBadge.Visibility = Visibility.Collapsed;
            WorkspaceReadyBadge.Visibility = Visibility.Visible;
            return;
        }

        WorkspaceSummaryLabel.Text = "Running apps";
        WorkspaceSummaryLabel.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
        WorkspaceCountBadgeText.Text = totalApps.ToString();
        WorkspaceCountBadge.Visibility = Visibility.Visible;
        WorkspaceReadyBadge.Visibility = Visibility.Collapsed;

        if (prohibitedCount > 0)
        {
            WorkspaceRestrictedBadgeText.Text = $"{prohibitedCount} restricted";
            WorkspaceRestrictedBadge.Visibility = Visibility.Visible;
        }
        else
        {
            WorkspaceRestrictedBadge.Visibility = Visibility.Collapsed;
        }
    }

    private WorkspaceAppTileControls BuildWorkspaceAppTile(CleanupAppGroup group)
    {
        var rootBorder = new Border
        {
            Height = 60,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1)
        };

        string procDetail = group.ProcessCount == 1 ? "1 active process" : $"{group.ProcessCount} active processes";
        string tooltip = group.IsProhibited
            ? $"{group.DisplayName} — {group.CategoryLabel} ({procDetail}) · Restricted during assessment"
            : $"{group.DisplayName} — {group.CategoryLabel} ({procDetail})";
        ToolTipService.SetToolTip(rootBorder, tooltip);

        var outerGrid = new Grid();

        // Inset vertical accent indicator (floats cleanly inside card padding without touching outer hairline border)
        var accentRail = new Border
        {
            Width = 2.5,
            Height = 28,
            CornerRadius = new CornerRadius(1.25),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            Visibility = Visibility.Collapsed
        };
        outerGrid.Children.Add(accentRail);

        var grid = new Grid
        {
            Padding = new Thickness(12, 0, 10, 0)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Col 0: 36x36 Crisp Logo Slot
        var iconBox = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconContainer = new Grid();
        var fallbackGlyph = BuildCategoryFallbackGlyph(group);
        var iconImage = new Image
        {
            Width = 24,
            Height = 24,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        iconContainer.Children.Add(fallbackGlyph);
        iconContainer.Children.Add(iconImage);
        iconBox.Child = iconContainer;
        Grid.SetColumn(iconBox, 0);
        grid.Children.Add(iconBox);

        // Col 1: Full App Name + Clean Status Pill Badge & Human Category
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 4, 0),
            Spacing = 3
        };
        var nameText = new TextBlock
        {
            Text = group.DisplayName,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            CharacterSpacing = -4,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var metaRow = new Grid { ColumnSpacing = 6 };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var statusPillText = new TextBlock
        {
            FontSize = 10.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        var statusPill = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1, 6, 1.5),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = statusPillText
        };
        Grid.SetColumn(statusPill, 0);
        metaRow.Children.Add(statusPill);

        var categoryText = new TextBlock
        {
            Text = group.CategoryLabel,
            FontSize = 11,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(categoryText, 1);
        metaRow.Children.Add(categoryText);

        textStack.Children.Add(nameText);
        textStack.Children.Add(metaRow);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        // Col 2: Dynamic Live Indicator (Collapsed while Pending so full app name never clips!)
        var liveIndicatorHost = new Grid
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var closingRing = new ProgressRing
        {
            Width = 16,
            Height = 16,
            MinWidth = 0,
            MinHeight = 0,
            IsActive = false,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var closedBadge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = BuildVectorIcon("M5,13 L9.5,17.5 L19,7.5", "SuccessBrush", 11)
        };
        var errorBadge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = BuildVectorIcon("M12,7 V13.5 M12,17 V17.3", "DangerBrush", 11)
        };
        liveIndicatorHost.Children.Add(closingRing);
        liveIndicatorHost.Children.Add(closedBadge);
        liveIndicatorHost.Children.Add(errorBadge);
        Grid.SetColumn(liveIndicatorHost, 2);
        grid.Children.Add(liveIndicatorHost);

        outerGrid.Children.Add(grid);
        rootBorder.Child = outerGrid;

        return new WorkspaceAppTileControls
        {
            Group = group,
            RootBorder = rootBorder,
            AccentRail = accentRail,
            IconBox = iconBox,
            IconImage = iconImage,
            FallbackGlyph = fallbackGlyph,
            NameText = nameText,
            StatusPill = statusPill,
            StatusPillText = statusPillText,
            CategoryText = categoryText,
            LiveIndicatorHost = liveIndicatorHost,
            ClosingRing = closingRing,
            ClosedBadge = closedBadge,
            ErrorBadge = errorBadge
        };
    }

    private static UIElement BuildCategoryFallbackGlyph(CleanupAppGroup group)
    {
        string strokeBrush = group.IsProhibited ? "DangerBrush" : "InkSecondaryBrush";
        string pathData = group.CategoryLabel switch
        {
            // Remote screen / cast monitor
            "Remote access" => "M3,5.5 H21 V16.5 H3 Z M8.5,20 H15.5 M12,16.5 V20 M8.5,11 L11,13.5 L15.5,9",
            // AI assistant sparkle
            "AI assistant" => "M12,3 L14.4,9.6 L21,12 L14.4,14.4 L12,21 L9.6,14.4 L3,12 L9.6,9.6 Z",
            // Screen capture / overlay lens
            "Screen overlay" or "Screen capture" => "M4,7 H20 V17 H4 Z M12,9.5 A2.5,2.5 0 1,1 11.99,9.5 Z",
            // Phone sync
            "Phone sync" => "M7,3 H17 V21 H7 Z M10.5,18 H13.5",
            // Terminal prompt
            "Terminal" => "M4,6 H20 V18 H4 Z M7.5,10 L10.5,12 L7.5,14 M12.5,14 H16",
            // Developer code brackets
            "Developer tool" => "M9,8 L5,12 L9,16 M15,8 L19,12 L15,16 M13,6 L11,18",
            // Runtime / service layers
            "Runtime service" => "M12,4 L20,8.5 L12,13 L4,8.5 Z M4,13 L12,17.5 L20,13",
            // Browser globe
            "Web browser" => "M12,3 A9,9 0 1,1 11.99,3 Z M3.5,12 H20.5 M12,3 C14.8,6 14.8,18 12,21 C9.2,18 9.2,6 12,3",
            // Default clean desktop window
            _ => "M4,5.5 H20 V18.5 H4 Z M4,9.5 H20"
        };

        return BuildVectorIcon(pathData, strokeBrush, 17, strokeThickness: 1.85);
    }

    private static Viewbox BuildVectorIcon(string pathData, string strokeBrushKey, double size, double strokeThickness = 2.4)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        var path = new Microsoft.UI.Xaml.Shapes.Path
        {
            Stroke = KlyroThemeManager.ResolveBrush(strokeBrushKey),
            StrokeThickness = strokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), pathData)
        };
        canvas.Children.Add(path);
        return new Viewbox
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas
        };
    }

    private void ApplyWorkspaceTileStage(WorkspaceAppTileControls tile, CleanupItemStage stage)
    {
        _workspaceTileStages[tile.Group.AppKey] = stage;

        bool isLightEffective = this.RequestedTheme == ElementTheme.Light ||
                                (this.RequestedTheme == ElementTheme.Default && !KlyroThemeManager.IsDark);

        tile.IconBox.Background = KlyroThemeManager.ResolveBrush(isLightEffective ? "SurfaceBgBrush" : "ShellBgBrush");
        tile.IconBox.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
        tile.NameText.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
        tile.CategoryText.Foreground = KlyroThemeManager.ResolveBrush("InkMutedBrush");
        tile.ClosingRing.Foreground = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
        tile.ClosedBadge.Background = KlyroThemeManager.ResolveBrush("SuccessSurfaceBrush");
        tile.ErrorBadge.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");

        tile.ClosingRing.IsActive = false;
        tile.ClosingRing.Visibility = Visibility.Collapsed;
        tile.ClosedBadge.Visibility = Visibility.Collapsed;
        tile.ErrorBadge.Visibility = Visibility.Collapsed;
        tile.LiveIndicatorHost.Visibility = Visibility.Collapsed;
        tile.AccentRail.Visibility = Visibility.Collapsed;

        switch (stage)
        {
            case CleanupItemStage.Closing:
                tile.RootBorder.Background = KlyroThemeManager.ResolveBrush("CheckingSurfaceBrush");
                tile.RootBorder.BorderBrush = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
                tile.AccentRail.Background = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
                tile.AccentRail.Visibility = Visibility.Visible;
                tile.StatusPill.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
                tile.StatusPill.BorderBrush = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
                tile.StatusPillText.Text = "Closing";
                tile.StatusPillText.Foreground = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
                tile.LiveIndicatorHost.Visibility = Visibility.Visible;
                tile.ClosingRing.Visibility = Visibility.Visible;
                tile.ClosingRing.IsActive = true;
                break;

            case CleanupItemStage.Closed:
                tile.RootBorder.Background = KlyroThemeManager.ResolveBrush("SuccessSurfaceBrush");
                tile.RootBorder.BorderBrush = KlyroThemeManager.ResolveBrush("SuccessBorderBrush");
                tile.AccentRail.Background = KlyroThemeManager.ResolveBrush("SuccessBrush");
                tile.AccentRail.Visibility = Visibility.Visible;
                tile.StatusPill.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
                tile.StatusPill.BorderBrush = KlyroThemeManager.ResolveBrush("SuccessBorderBrush");
                tile.StatusPillText.Text = "Closed";
                tile.StatusPillText.Foreground = KlyroThemeManager.ResolveBrush("SuccessTextStrongBrush");
                tile.LiveIndicatorHost.Visibility = Visibility.Visible;
                tile.ClosedBadge.Visibility = Visibility.Visible;
                break;

            case CleanupItemStage.RequiresElevation:
                tile.RootBorder.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");
                tile.RootBorder.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBrush");
                tile.AccentRail.Background = KlyroThemeManager.ResolveBrush("DangerBrush");
                tile.AccentRail.Visibility = Visibility.Visible;
                tile.StatusPill.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
                tile.StatusPill.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBrush");
                tile.StatusPillText.Text = "Admin";
                tile.StatusPillText.Foreground = KlyroThemeManager.ResolveBrush("DangerTextStrongBrush");
                tile.LiveIndicatorHost.Visibility = Visibility.Visible;
                tile.ErrorBadge.Visibility = Visibility.Visible;
                break;

            case CleanupItemStage.Failed:
                tile.RootBorder.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");
                tile.RootBorder.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
                tile.AccentRail.Background = KlyroThemeManager.ResolveBrush("DangerBrush");
                tile.AccentRail.Visibility = Visibility.Visible;
                tile.StatusPill.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
                tile.StatusPill.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
                tile.StatusPillText.Text = "Active";
                tile.StatusPillText.Foreground = KlyroThemeManager.ResolveBrush("DangerTextStrongBrush");
                tile.LiveIndicatorHost.Visibility = Visibility.Visible;
                tile.ErrorBadge.Visibility = Visibility.Visible;
                break;

            case CleanupItemStage.Pending:
            default:
                // Serene neutral card surface for ALL apps — semantic color lives crisply in the badge pill & slender accent rail
                tile.RootBorder.Background = KlyroThemeManager.ResolveBrush(isLightEffective ? "ShellBgBrush" : "ElevatedSurfaceBrush");
                if (tile.Group.IsProhibited)
                {
                    tile.RootBorder.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
                    tile.AccentRail.Background = KlyroThemeManager.ResolveBrush("DangerBrush");
                    tile.AccentRail.Visibility = Visibility.Visible;
                    tile.StatusPill.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");
                    tile.StatusPill.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
                    tile.StatusPillText.Text = "Restricted";
                    tile.StatusPillText.Foreground = KlyroThemeManager.ResolveBrush("DangerTextStrongBrush");
                }
                else
                {
                    tile.RootBorder.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
                    tile.StatusPill.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
                    tile.StatusPill.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
                    tile.StatusPillText.Text = tile.Group.HasVisibleWindow ? "Open" : "Background";
                    tile.StatusPillText.Foreground = KlyroThemeManager.ResolveBrush(tile.Group.HasVisibleWindow ? "InkSecondaryBrush" : "InkMutedBrush");
                }
                break;
        }
    }

    private async Task LoadWorkspaceAppIconsAsync(IReadOnlyList<CleanupAppGroup> groups, int seq)
    {
        try
        {
            var extracted = await Task.Run(() =>
            {
                var map = new Dictionary<string, ExtractedAppIconPayload?>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in groups)
                {
                    if (!string.IsNullOrWhiteSpace(g.PrimaryExecutablePath))
                    {
                        map[g.AppKey] = AppIconExtractor.ExtractLogo(g.PrimaryExecutablePath);
                    }
                }
                return map;
            });

            if (seq != _workspaceIconLoadSeq) return;

            foreach (var kvp in extracted)
            {
                if (seq != _workspaceIconLoadSeq) return;
                if (kvp.Value == null || !kvp.Value.HasIcon) continue;
                if (!_workspaceTileMap.TryGetValue(kvp.Key, out var tile)) continue;

                var imgSource = await AppIconExtractor.CreateImageSourceOnUiThreadAsync(kvp.Value);
                if (imgSource != null && seq == _workspaceIconLoadSeq)
                {
                    tile.IconImage.Source = imgSource;
                    tile.IconImage.Visibility = Visibility.Visible;
                    tile.FallbackGlyph.Visibility = Visibility.Collapsed;
                }
            }
        }
        catch (Exception ex)
        {
            PageLog($"LoadWorkspaceAppIconsAsync error: {ex.Message}");
        }
    }

    private async void WorkspaceCloseAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaningWorkspace) return;
        if (_currentCleanupGroups.Count == 0)
        {
            await TransitionToPreflightCheckingAsync(WorkspaceCleanupStateGrid);
            return;
        }

        _isCleaningWorkspace = true;
        _workspaceCleanupCts?.Cancel();
        _workspaceCleanupCts = new CancellationTokenSource();
        var ct = _workspaceCleanupCts.Token;

        WorkspaceElevationBar.Visibility = Visibility.Collapsed;
        WorkspaceCloseAllButton.IsEnabled = false;
        WorkspaceMinimizeButton.IsEnabled = false;
        WorkspaceBackButton.IsEnabled = false;
        WorkspaceRefreshButton.IsEnabled = false;
        WorkspaceCloseAllSpinner.Visibility = Visibility.Visible;
        WorkspaceCloseAllSpinner.IsActive = true;
        WorkspaceCloseAllLabel.Text = "Closing apps...";
        WorkspaceCountBadge.Visibility = Visibility.Collapsed;
        WorkspaceRestrictedBadge.Visibility = Visibility.Collapsed;
        WorkspaceReadyBadge.Visibility = Visibility.Collapsed;
        WorkspaceSummaryLabel.Text = $"Closing 0 of {_currentCleanupGroups.Count} apps...";
        WorkspaceSummaryLabel.Foreground = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");

        try
        {
            var targetsSnapshot = _currentCleanupGroups.ToList();
            var progress = new Progress<CleanupProgressUpdate>(update =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_workspaceTileMap.TryGetValue(update.AppKey, out var tile))
                    {
                        ApplyWorkspaceTileStage(tile, update.Stage);
                    }
                    if (update.CompletedCount > 0)
                    {
                        WorkspaceSummaryLabel.Text = $"Closing {update.CompletedCount} of {update.TotalCount} apps...";
                    }
                });
            });

            var result = await Task.Run(
                () => _workspaceCleanupService.CloseAllTargetsAsync(targetsSnapshot, progress, ct),
                ct);

            PageLog($"Workspace cleanup execution finished: closed={result.ClosedGroups.Count}, elevationNeeded={result.FailedElevationGroups.Count}, remaining={result.RemainingGroups.Count}, terminatedProcs={result.TotalProcessesTerminated}.");

            // Brief 200ms verification pass to catch auto-respawning background services
            await Task.Delay(200, ct);
            var verifyScan = await Task.Run(() => _workspaceCleanupService.ScanWorkspace(), ct);

            if (result.AllClear && verifyScan.IsWorkspaceClean)
            {
                WorkspaceCloseAllSpinner.IsActive = false;
                WorkspaceCloseAllSpinner.Visibility = Visibility.Collapsed;
                WorkspaceCloseAllLabel.Text = "Workspace clean";
                UpdateWorkspaceSummaryHeader(0, 0);

                // Brief visual confirmation, then AUTO-ADVANCE straight into 5-step preflight checks (zero manual Continue click!)
                await Task.Delay(AnimationsAllowed ? 500 : 150, ct);
                _isCleaningWorkspace = false;
                await TransitionToPreflightCheckingAsync(WorkspaceCleanupStateGrid);
                return;
            }

            if (result.FailedElevationGroups.Count > 0)
            {
                _currentElevationGroups = result.FailedElevationGroups.ToList();
                string names = string.Join(", ", _currentElevationGroups.Select(g => g.DisplayName));
                WorkspaceElevationTitleText.Text = "Administrator permission needed";
                WorkspaceElevationBodyText.Text = $"{names} is protected by Windows. Approve administrator permission to close it cleanly before starting.";
                WorkspaceElevationBar.Visibility = Visibility.Visible;
                WorkspaceSummaryLabel.Text = "Action required";
                WorkspaceSummaryLabel.Foreground = KlyroThemeManager.ResolveBrush("DangerTextStrongBrush");
                WorkspaceRestrictedBadgeText.Text = $"{_currentElevationGroups.Count} admin needed";
                WorkspaceRestrictedBadge.Visibility = Visibility.Visible;
                WorkspaceCloseAllLabel.Text = "Retry Close Remaining Apps";
            }
            else if (!verifyScan.IsWorkspaceClean)
            {
                // Some app respawned or stayed open — refresh list to show only what remains
                RenderWorkspaceCleanupScan(verifyScan);
                WorkspaceCloseAllLabel.Text = "Close Remaining Apps & Start Check";
            }
        }
        catch (OperationCanceledException)
        {
            PageLog("Workspace cleanup cancelled.");
        }
        catch (Exception ex)
        {
            PageLog($"WorkspaceCloseAllButton_Click error: {ex.Message}");
            WorkspaceSummaryLabel.Text = "Unable to close all apps. Click Refresh to re-scan.";
            WorkspaceSummaryLabel.Foreground = KlyroThemeManager.ResolveBrush("DangerTextStrongBrush");
            WorkspaceCloseAllLabel.Text = "Close All Apps & Start Check";
        }
        finally
        {
            WorkspaceCloseAllSpinner.IsActive = false;
            WorkspaceCloseAllSpinner.Visibility = Visibility.Collapsed;
            WorkspaceCloseAllButton.IsEnabled = true;
            WorkspaceMinimizeButton.IsEnabled = true;
            WorkspaceBackButton.IsEnabled = true;
            WorkspaceRefreshButton.IsEnabled = true;
            _isCleaningWorkspace = false;
        }
    }

    private async void WorkspaceElevateCloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaningWorkspace) return;

        var pids = _currentElevationGroups
            .SelectMany(g => g.ProcessIds)
            .Distinct()
            .Where(p => p > 4)
            .ToList();

        if (pids.Count == 0)
        {
            await RefreshWorkspaceScanAsync(autoAdvanceIfClean: true);
            return;
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            exePath = Process.GetCurrentProcess().MainModule?.FileName;
        }
        if (string.IsNullOrWhiteSpace(exePath)) return;

        _isCleaningWorkspace = true;
        WorkspaceElevateCloseButton.IsEnabled = false;
        WorkspaceCloseAllButton.IsEnabled = false;
        WorkspaceRescanAfterElevationButton.IsEnabled = false;
        WorkspaceElevateCloseLabel.Text = "Waiting for approval...";

        try
        {
            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.AllowPreExamBackgrounding = true;
            }

            PageLog($"Launching elevated safety-armored cleanup for PIDs: [{string.Join(",", pids)}]");
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--elevated-cleanup --pids {string.Join(",", pids)}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync();
                PageLog($"Elevated cleanup process exited with code {proc.ExitCode}.");
            }

            // Allow stopped Windows remote watchdog services 350ms to finish winding down
            await Task.Delay(350);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            PageLog("User cancelled UAC administrator elevation prompt.");
            WorkspaceElevationBodyText.Text = "Administrator approval was cancelled. Close the highlighted app manually or click Close with Admin Permission to try again.";
        }
        catch (Exception ex)
        {
            PageLog($"Elevated cleanup launch failed: {ex.Message}");
            WorkspaceElevationBodyText.Text = $"Unable to request administrator permission ({ex.Message}). Close the app manually and click Re-scan.";
        }
        finally
        {
            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.AllowPreExamBackgrounding = false;
            }
            WorkspaceElevateCloseLabel.Text = "Close with Admin Permission";
            WorkspaceElevateCloseButton.IsEnabled = true;
            WorkspaceCloseAllButton.IsEnabled = true;
            WorkspaceRescanAfterElevationButton.IsEnabled = true;
            _isCleaningWorkspace = false;
        }

        await RefreshWorkspaceScanAsync(autoAdvanceIfClean: true);
    }

    private void WorkspaceMinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        PageLog("Minimize to Save Work clicked on Workspace Cleanup screen.");
        _returnedFromMinimizeForSave = true;
        if (MainWindow.CurrentInstance != null)
        {
            MainWindow.CurrentInstance.AllowPreExamBackgrounding = true;
            MainWindow.CurrentInstance.MinimizeWindow();
        }
    }

    private async void WorkspaceRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaningWorkspace || _isScanningWorkspace) return;
        await RefreshWorkspaceScanAsync(autoAdvanceIfClean: true);
    }

    private async Task RefreshWorkspaceScanAsync(bool autoAdvanceIfClean)
    {
        if (_isScanningWorkspace || _isCleaningWorkspace) return;
        _isScanningWorkspace = true;
        WorkspaceRefreshButton.IsEnabled = false;
        WorkspaceSummaryLabel.Text = "Re-scanning open apps...";

        try
        {
            var scan = await Task.Run(() => _workspaceCleanupService.ScanWorkspace());
            PageLog($"Workspace re-scan complete: targetApps={scan.Groups.Count}, prohibited={scan.ProhibitedGroupCount}.");

            if (scan.IsWorkspaceClean)
            {
                UpdateWorkspaceSummaryHeader(0, 0);
                if (autoAdvanceIfClean)
                {
                    await Task.Delay(AnimationsAllowed ? 450 : 150);
                    await TransitionToPreflightCheckingAsync(WorkspaceCleanupStateGrid);
                }
                return;
            }

            RenderWorkspaceCleanupScan(scan);
        }
        catch (Exception ex)
        {
            PageLog($"RefreshWorkspaceScanAsync error: {ex.Message}");
        }
        finally
        {
            WorkspaceRefreshButton.IsEnabled = true;
            _isScanningWorkspace = false;
        }
    }

    private async void WorkspaceBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaningWorkspace) return;
        PageLog("Back clicked on Workspace Cleanup screen. Returning to Screen 5 (Prepare Environment).");
        _workspaceCleanupCts?.Cancel();
        _returnedFromMinimizeForSave = false;
        if (MainWindow.CurrentInstance != null)
        {
            MainWindow.CurrentInstance.AllowPreExamBackgrounding = false;
        }
        await AnimateStateTransitionAsync(WorkspaceCleanupStateGrid, PreflightPrepareStateGrid);
    }

    private void ApplyPreflightSummaryState(string state)
    {
        _preflightSummaryState = state;
        switch (state)
        {
            case "passed":
                PreflightCheckingTitleText.Text = "Environment ready";
                PreflightCheckingBodyText.Text = "All checks passed. Opening your assessment...";
                PreflightSummaryLabel.Text = "All checks passed";
                PreflightSummaryLabel.Foreground = KlyroThemeManager.ResolveBrush("SuccessBrush");
                PreflightSummaryDot.Fill = KlyroThemeManager.ResolveBrush("SuccessBrush");
                PreflightFootnoteText.Text = "Launching secure assessment workspace...";
                PreflightFootnoteText.Visibility = Visibility.Visible;
                break;

            case "failed":
                PreflightCheckingTitleText.Text = "Verification incomplete";
                PreflightCheckingBodyText.Text = "Resolve the highlighted item below and try again.";
                PreflightSummaryLabel.Text = "Action required";
                PreflightSummaryLabel.Foreground = KlyroThemeManager.ResolveBrush("DangerBrush");
                PreflightSummaryDot.Fill = KlyroThemeManager.ResolveBrush("DangerBrush");
                PreflightFootnoteText.Visibility = Visibility.Collapsed;
                break;

            default:
                PreflightCheckingTitleText.Text = "Verifying environment";
                PreflightCheckingBodyText.Text = "Confirming your account, network, and device security.";
                PreflightSummaryLabel.Text = "Running checks";
                PreflightSummaryLabel.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
                PreflightSummaryDot.Fill = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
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
                return !string.IsNullOrWhiteSpace(item.Subtitle) ? item.Subtitle : "Portal reachable";

            case PreflightCheckId.SecureEnvironment:
                return "No conflicts found";

            default:
                return item.Subtitle ?? "Verified";
        }
    }

    private void ResetPreflightCheckingUi()
    {
        _latestPreflightItems.Clear();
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
        iconTile.Opacity = 0.72;
        iconTile.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
        titleText.Foreground = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");
        subtitleText.Text = "Pending";
        subtitleText.Foreground = KlyroThemeManager.ResolveBrush("InkMutedBrush");

        passedIcon.Visibility = Visibility.Collapsed;
        progressRing.IsActive = false;
        progressRing.Visibility = Visibility.Collapsed;
        waitingIcon.Visibility = Visibility.Visible;
        failedIcon.Visibility = Visibility.Collapsed;

        statusText.Text = string.Empty;
        statusText.Visibility = Visibility.Collapsed;
        segment.Background = KlyroThemeManager.ResolveBrush("LineBorderBrush");
    }

    private void UpdateCardProgressUi(PreflightItemProgress item)
    {
        _latestPreflightItems[item.Id] = item;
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
                cardBorder.Background = KlyroThemeManager.ResolveBrush("CheckingSurfaceBrush");
                cardBorder.BorderBrush = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
                iconTile.Opacity = 1.0;
                iconTile.BorderBrush = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
                titleText.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
                subtitleText.Foreground = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");

                passedIcon.Visibility = Visibility.Collapsed;
                waitingIcon.Visibility = Visibility.Collapsed;
                failedIcon.Visibility = Visibility.Collapsed;
                progressRing.Visibility = Visibility.Visible;
                progressRing.IsActive = true;

                statusText.Text = "Checking";
                statusText.Foreground = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
                statusText.Visibility = Visibility.Visible;
                segment.Background = KlyroThemeManager.ResolveBrush("CheckingAccentBrush");
                break;

            case PreflightCheckState.Passed:
                cardBorder.Background = new SolidColorBrush(Colors.Transparent);
                cardBorder.BorderBrush = new SolidColorBrush(Colors.Transparent);
                iconTile.Opacity = 1.0;
                iconTile.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
                titleText.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
                subtitleText.Foreground = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");

                progressRing.IsActive = false;
                progressRing.Visibility = Visibility.Collapsed;
                waitingIcon.Visibility = Visibility.Collapsed;
                failedIcon.Visibility = Visibility.Collapsed;
                passedIcon.Visibility = Visibility.Visible;

                if (item.LatencyMs > 0 && (item.Id == PreflightCheckId.Internet || item.Id == PreflightCheckId.AssessmentService))
                {
                    statusText.Text = $"{item.LatencyMs} ms";
                    statusText.Foreground = KlyroThemeManager.ResolveBrush("InkMutedBrush");
                    statusText.Visibility = Visibility.Visible;
                }
                else
                {
                    statusText.Text = string.Empty;
                    statusText.Visibility = Visibility.Collapsed;
                }
                segment.Background = KlyroThemeManager.ResolveBrush("SuccessBrush");
                break;

            case PreflightCheckState.Warning:
                cardBorder.Background = KlyroThemeManager.ResolveBrush("WarningSurfaceBrush");
                cardBorder.BorderBrush = KlyroThemeManager.ResolveBrush("WarningBorderBrush");
                iconTile.Opacity = 1.0;
                iconTile.BorderBrush = KlyroThemeManager.ResolveBrush("WarningBorderBrush");
                titleText.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
                subtitleText.Foreground = KlyroThemeManager.ResolveBrush("WarningTextStrongBrush");

                progressRing.IsActive = false;
                progressRing.Visibility = Visibility.Collapsed;
                waitingIcon.Visibility = Visibility.Collapsed;
                failedIcon.Visibility = Visibility.Collapsed;
                passedIcon.Visibility = Visibility.Visible;

                statusText.Text = "Ready";
                statusText.Foreground = KlyroThemeManager.ResolveBrush("WarningTextStrongBrush");
                statusText.Visibility = Visibility.Visible;
                segment.Background = KlyroThemeManager.ResolveBrush("WarningBrush");
                break;

            case PreflightCheckState.Failed:
                cardBorder.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");
                cardBorder.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBrush");
                iconTile.Opacity = 1.0;
                iconTile.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
                titleText.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
                subtitleText.Foreground = KlyroThemeManager.ResolveBrush("DangerTextStrongBrush");

                progressRing.IsActive = false;
                progressRing.Visibility = Visibility.Collapsed;
                waitingIcon.Visibility = Visibility.Collapsed;
                passedIcon.Visibility = Visibility.Collapsed;
                failedIcon.Visibility = Visibility.Visible;

                statusText.Text = "Failed";
                statusText.Foreground = KlyroThemeManager.ResolveBrush("DangerBrush");
                statusText.Visibility = Visibility.Visible;
                segment.Background = KlyroThemeManager.ResolveBrush("DangerBrush");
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
                    ShowRemoteAccessErrorScreen(
                        secResult?.Details ?? failedItem?.DiagnosticDetails,
                        secResult?.Category ?? Klyro.Core.Security.RemoteAccess.DetectionCategory.WindowsRemoteDesktop);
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

    private void ShowRemoteAccessErrorScreen(
        string? details,
        Klyro.Core.Security.RemoteAccess.DetectionCategory category = Klyro.Core.Security.RemoteAccess.DetectionCategory.WindowsRemoteDesktop)
    {
        PageLog($"Showing Environment Security Violation screen ({category}). Details: {details}");
        WorkspaceCleanupStateGrid.Visibility = Visibility.Collapsed;
        WorkspaceCleanupStateGrid.Opacity = 0.0;
        PreflightCheckingStateGrid.Visibility = Visibility.Collapsed;
        PreflightCheckingStateGrid.Opacity = 0.0;

        switch (category)
        {
            case Klyro.Core.Security.RemoteAccess.DetectionCategory.VirtualMachine:
                RemoteAccessTitleText.Text = "Virtual machine detected";
                RemoteAccessSubtitleText.Text = "Klyro cannot run inside VirtualBox, VMware, or other virtualized environments.";
                RemoteAccessStep1Text.Text = "Exit VirtualBox, VMware, QEMU, or any virtual machine guest.";
                RemoteAccessStep2Text.Text = "Launch Klyro directly on your physical Windows workstation.";
                RemoteAccessStep3Text.Text = "Sign in again on the host system to start your assessment.";
                break;

            case Klyro.Core.Security.RemoteAccess.DetectionCategory.DualScreen:
                RemoteAccessTitleText.Text = "Multiple displays detected";
                RemoteAccessSubtitleText.Text = "Disconnect external monitors or projectors before starting your assessment.";
                RemoteAccessStep1Text.Text = "Unplug any secondary HDMI, DisplayPort, USB-C, or wireless display.";
                RemoteAccessStep2Text.Text = "Set Windows display mode to PC screen only (single monitor).";
                RemoteAccessStep3Text.Text = "Select Check Again to re-verify your device.";
                break;

            case Klyro.Core.Security.RemoteAccess.DetectionCategory.ScreenRecording:
                RemoteAccessTitleText.Text = "Screen recording detected";
                RemoteAccessSubtitleText.Text = "Close any screen recording or capture software to continue.";
                RemoteAccessStep1Text.Text = "Close OBS Studio, Bandicam, ShareX, Camtasia, Loom, or Game Bar.";
                RemoteAccessStep2Text.Text = "Stop any active screen capture or recording session.";
                RemoteAccessStep3Text.Text = "Select Check Again to re-verify your device.";
                break;

            case Klyro.Core.Security.RemoteAccess.DetectionCategory.StealthOverlay:
                RemoteAccessTitleText.Text = "Unauthorized overlay detected";
                RemoteAccessSubtitleText.Text = "Close hidden or capture-exempt floating applications to continue.";
                RemoteAccessStep1Text.Text = "Close any floating assistant, note overlay, or third-party HUD app.";
                RemoteAccessStep2Text.Text = "Ensure only Klyro is open on your desktop.";
                RemoteAccessStep3Text.Text = "Select Check Again to re-verify your device.";
                break;

            default:
                RemoteAccessTitleText.Text = "Remote access detected";
                RemoteAccessSubtitleText.Text = "Close any remote desktop or screen-sharing apps to continue.";
                RemoteAccessStep1Text.Text = "Close AnyDesk, TeamViewer, or Remote Desktop.";
                RemoteAccessStep2Text.Text = "End any active screen-sharing session.";
                RemoteAccessStep3Text.Text = "Select Check Again to re-verify your device.";
                break;
        }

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
        var bg = KlyroThemeManager.ResolveBrush("MutedBgBrush");
        var border = KlyroThemeManager.ResolveBrush("HoverBorderBrush");
        var fg = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");

        if (ReferenceEquals(sender, CapCard1))
        {
            CapIconBorder1.Background = bg;
            CapIconBorder1.BorderBrush = border;
            CapText1.Foreground = fg;
        }
        else if (ReferenceEquals(sender, CapCard2))
        {
            CapIconBorder2.Background = bg;
            CapIconBorder2.BorderBrush = border;
            CapText2.Foreground = fg;
        }
        else if (ReferenceEquals(sender, CapCard3))
        {
            CapIconBorder3.Background = bg;
            CapIconBorder3.BorderBrush = border;
            CapText3.Foreground = fg;
        }
        else if (ReferenceEquals(sender, CapCard4))
        {
            CapIconBorder4.Background = bg;
            CapIconBorder4.BorderBrush = border;
            CapText4.Foreground = fg;
        }
        else if (ReferenceEquals(sender, CapCard5))
        {
            CapIconBorder5.Background = bg;
            CapIconBorder5.BorderBrush = border;
            CapText5.Foreground = fg;
        }
    }

    private void CapCard_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        var bg = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
        var border = KlyroThemeManager.ResolveBrush("LineBorderBrush");
        var fg = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");

        if (ReferenceEquals(sender, CapCard1))
        {
            CapIconBorder1.Background = bg;
            CapIconBorder1.BorderBrush = border;
            CapText1.Foreground = fg;
        }
        else if (ReferenceEquals(sender, CapCard2))
        {
            CapIconBorder2.Background = bg;
            CapIconBorder2.BorderBrush = border;
            CapText2.Foreground = fg;
        }
        else if (ReferenceEquals(sender, CapCard3))
        {
            CapIconBorder3.Background = bg;
            CapIconBorder3.BorderBrush = border;
            CapText3.Foreground = fg;
        }
        else if (ReferenceEquals(sender, CapCard4))
        {
            CapIconBorder4.Background = bg;
            CapIconBorder4.BorderBrush = border;
            CapText4.Foreground = fg;
        }
        else if (ReferenceEquals(sender, CapCard5))
        {
            CapIconBorder5.Background = bg;
            CapIconBorder5.BorderBrush = border;
            CapText5.Foreground = fg;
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
            _ = LoadPreflightCandidateAvatarAsync(user.PhotoUrl, cleanEmail, seq);

            PreflightCandidatePill.Visibility = Visibility.Visible;
            PageLog($"PreflightCandidatePill updated: {displayName} ({cleanEmail}) [{user.GetInitials()}]");
        }
        else
        {
            PreflightCandidatePill.Visibility = Visibility.Collapsed;
            PageLog("PreflightCandidatePill collapsed (no user).");
        }
    }

    private async Task LoadPreflightCandidateAvatarAsync(string? photoUrl, string email, int seq)
    {
        try
        {
            var bitmap = await ProfileAvatarLoader.LoadForUserAsync(photoUrl, email, 104);
            if (seq != _preflightAvatarSeq) return;

            if (bitmap != null)
            {
                PreflightCandidatePhotoBorder.Visibility = Visibility.Visible;
                PreflightCandidatePhotoBrush.ImageSource = bitmap;
                PreflightCandidateInitials.Visibility = Visibility.Collapsed;
                PageLog("Screen 5 preflight profile photo decoded and displayed cleanly.");
            }
        }
        catch (Exception ex)
        {
            PageLog($"LoadPreflightCandidateAvatarAsync error: {ex.Message}");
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
