using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Klyro.Core.Authentication;
using Klyro.Core.Browser;
using Klyro.Core.Configuration;
using Klyro.Core.Exam;
using Klyro.Core.Health;
using Klyro.Core.Incidents;
using Klyro.Core.Logging;
using Klyro.Core.Network;
using Klyro.Core.Persistence;
using Klyro.Core.Recovery;
using Klyro.Core.Security;
using Klyro.Core.Security.RemoteAccess;
using Klyro.Core.Tabs;

namespace Klyro_App;

public sealed partial class MainPage : Page
{
    private KlyroConfiguration _config = new();
    private readonly OnboardingStateStore _onboardingStore = new();
    private readonly OAuthSessionStore _oauthSessionStore = new();
    private AuthenticatedUser? _authenticatedCandidate;
    private AuditLogger? _auditLogger;
    private AllowlistManager? _allowlistManager;
    private NavigationGuard? _navigationGuard;
    private FrameNavigationGuard? _frameGuard;
    private PopupGuard? _popupGuard;
    private DownloadGuard? _downloadGuard;
    private ProtocolGuard? _protocolGuard;
    private KeyboardHookManager? _keyboardHook;

    private SessionStore? _sessionStore;
    private NetworkMonitor? _networkMonitor;
    private RecoveryController? _recoveryController;
    private ExamStateMachine? _examStateMachine;
    private TabWorkerManager? _tabWorkerManager;
    private SecurityWatchdog? _securityWatchdog;

    private const string WebContentSecurityScript =
        "document.addEventListener('contextmenu', e => e.preventDefault(), true);" +
        "document.addEventListener('copy', e => e.preventDefault(), true);" +
        "document.addEventListener('cut', e => e.preventDefault(), true);" +
        "document.addEventListener('paste', e => e.preventDefault(), true);" +
        "document.addEventListener('keydown', e => {" +
        "  if (e.ctrlKey || e.altKey || e.metaKey || e.key === 'Escape' || e.key === 'PrintScreen' || e.key === 'ContextMenu' || /^F([1-9]|1[0-9]|2[0-4])$/.test(e.key)) {" +
        "    e.preventDefault(); e.stopImmediatePropagation();" +
        "  }" +
        "}, true);";

    private bool _isExamWebViewInitialized;
    private bool _isRecoveryWebViewInitialized;
    private bool _homeScreenshotCaptured;
    private bool _isWifiTabActive;
    private int _wifiSignalPercent = 100;
    private Color _wifiBgGlowColor = Color.FromArgb(255, 16, 185, 129);    // #10B981
    private Color _wifiBgSurfaceColor = Color.FromArgb(255, 10, 24, 25);   // #0A1819
    private Color _wifiBgBorderColor = Color.FromArgb(255, 19, 52, 41);    // #133429
    private Color _wifiTabIconColor = Color.FromArgb(255, 16, 185, 129);   // #10B981
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _wifiSweepStoryboard;
    private CancellationTokenSource? _modalRecoveryPollCts;
    private WebView2? _activeOAuthPopupWebView;
    private int _profileAvatarSeq;

    public bool IsAuthorizedToExit { get; set; }

    public MainPage()
    {
        InitializeComponent();
        KeyDown += MainPage_KeyDown;
        Unloaded += (s, e) => CloseActiveOAuthPopup();
    }

    private static bool IsBlockedAppShortcut(Windows.System.VirtualKey key)
    {
        bool isWin = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.LeftWindows) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0
            || (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.RightWindows) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        bool isCtrl = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        bool isAlt = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        bool isShift = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

        if (isWin || isCtrl || isAlt)
        {
            return true;
        }

        if (key is Windows.System.VirtualKey.Escape
            or Windows.System.VirtualKey.LeftWindows
            or Windows.System.VirtualKey.RightWindows
            or Windows.System.VirtualKey.Control
            or Windows.System.VirtualKey.LeftControl
            or Windows.System.VirtualKey.RightControl
            or Windows.System.VirtualKey.Menu
            or Windows.System.VirtualKey.LeftMenu
            or Windows.System.VirtualKey.RightMenu
            or Windows.System.VirtualKey.Application
            or Windows.System.VirtualKey.Snapshot
            or Windows.System.VirtualKey.Pause
            or Windows.System.VirtualKey.Sleep
            or Windows.System.VirtualKey.Help)
        {
            return true;
        }

        if (key >= Windows.System.VirtualKey.F1 && key <= Windows.System.VirtualKey.F24)
        {
            return true;
        }

        if (isShift && key is Windows.System.VirtualKey.Insert or Windows.System.VirtualKey.Delete)
        {
            return true;
        }

        int vk = (int)key;
        if (vk >= 0xA6 && vk <= 0xB7) // Browser / Volume / Media / Launch keys
        {
            return true;
        }

        return false;
    }

    private void MainPage_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (IsBlockedAppShortcut(e.Key))
        {
            e.Handled = true;
        }
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            InitializeHeaderVectorsAndTabs();
            _authenticatedCandidate = _onboardingStore.GetAuthenticatedUser();
            LoadProfileAvatar();
            await InitializeSystemAsync();
        }
        catch (Exception ex)
        {
            // Prevent async void exception from causing WinUI stowed exception crash (0xc000027b)
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "boot.log"), $"[{DateTime.UtcNow:O}] [Page_Loaded FATAL] {ex}\n"); } catch { }
        }
    }

    private async Task InitializeSystemAsync()
    {
        void BootLog(string msg)
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "boot.log"), $"[{DateTime.UtcNow:O}] [MainPage] {msg}\n"); } catch { }
        }

        try
        {
            BootLog("Initializing subsystems...");

            // 1. Load Configuration
            _config = LoadConfiguration();

            // 2. Initialize Audit Logger
            _auditLogger = new AuditLogger();
            _auditLogger.Log(EventType.EXAM_STARTED, "INITIALIZING", "Klyro shell launched.");

            // 3. Initialize Security & Keyboard Hooks
            _allowlistManager = new AllowlistManager(_config);
            _navigationGuard = new NavigationGuard(_allowlistManager);
            _frameGuard = new FrameNavigationGuard(_allowlistManager);
            _popupGuard = new PopupGuard(_allowlistManager, _config.Security);
            _downloadGuard = new DownloadGuard(_allowlistManager, _config.Security);
            _protocolGuard = new ProtocolGuard();

            if (MainWindow.CurrentInstance != null)
            {
                _keyboardHook = MainWindow.CurrentInstance.KeyboardHook;
                MainWindow.CurrentInstance.ReassertBrowserInputLockdown();
            }
            else
            {
                _keyboardHook = new KeyboardHookManager();
                _keyboardHook.ExitRequested += (s, ev) => PromptForExitPin();
                _keyboardHook.EmergencyForceExitRequested += (s, ev) =>
                {
                    string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
                    try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [MainPage] Emergency invigilator force-exit triggered via hotkey (Ctrl+Alt+Shift+F12/Q).\n"); } catch { }
                    App.ExitCompletely();
                };
                _keyboardHook.InstallHook();
            }

            // 4. Initialize Persistence & Recovery
            _sessionStore = new SessionStore();
            var existingSession = _sessionStore.LoadActiveSession();

            // 5. Initialize Network Engine & Autonomous Monitor
            _networkMonitor = new NetworkMonitor(_config, auditLogger: _auditLogger);
            _recoveryController = new RecoveryController(_networkMonitor, _config.Network, _auditLogger);

            _networkMonitor.StateChanged += OnNetworkStateChanged;
            _networkMonitor.ProbeCompleted += OnNetworkProbeCompleted;
            _recoveryController.StateChanged += OnRecoveryStateChanged;
            _recoveryController.ExamResumeRequested += OnExamResumeRequested;

            _networkMonitor.Start();
            BootLog("Network engine started.");

            // 5.5 Autonomous Campus Wi-Fi Auto-Connect (KLU_WIFI or lab APs)
            _ = Task.Run(async () =>
            {
                try
                {
                    await WifiNetworkManager.AutoConnectCampusWifiAsync();
                }
                catch { }
            });

            // 5.6 Initialize Multi-Threaded Tab Background Workers
            _tabWorkerManager = new TabWorkerManager(_config, _sessionStore, _auditLogger);
            _tabWorkerManager.WifiPortalWorker.WifiSignalUpdated += (s, info) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (WifiSignalTextBlock != null && info.signalPercentage > 0)
                    {
                        WifiSignalTextBlock.Text = $"{info.signalPercentage}%";
                    }
                });
            };
            _tabWorkerManager.WifiPortalWorker.InternetRestored += (s, ev) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    KeepRecoveryActiveInBackground();
                    WifiPortalButton.Visibility = Visibility.Collapsed;
                    ExamErrorOverlay.Visibility = Visibility.Collapsed;
                    if (_isExamWebViewInitialized)
                    {
                        ExamWebView.Reload();
                    }
                });
            };
            _tabWorkerManager.StartAll();
            BootLog("Multi-threaded tab workers started on dedicated threads.");

            // 5.7 Initialize Multi-Threaded Security Watchdog
            _securityWatchdog = new SecurityWatchdog(_config.Security, _auditLogger);
            _securityWatchdog.ViolationDetected += (s, violation) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    ShowNotice($"Security warning: {violation.Details}", InfoBarSeverity.Warning);
                });
            };
            _securityWatchdog.RemoteAccessViolationDetected += (s, detectionResult) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    HandleRuntimeRemoteAccessViolation(detectionResult);
                });
            };
            _securityWatchdog.Start();
            BootLog("Multi-threaded security watchdog started on dedicated thread.");

            // 6. Initialize Exam State Machine
            _examStateMachine = new ExamStateMachine(_config, _sessionStore, _auditLogger, existingSession);

            // Show dev simulation toggle if configured
            if (_config.Network.EnableNetworkSimulator || string.Equals(_config.Application.Environment, "Development", StringComparison.OrdinalIgnoreCase))
            {
                SimulatorToggleButton.Visibility = Visibility.Visible;
            }

            // 7. Execute Pre-flight Checks
            await RunPreflightValidationAsync();
            BootLog("All subsystems initialized. Preflight complete. Application ready.");

            var cmdArgs = Environment.GetCommandLineArgs();
            if (cmdArgs.Any(a => a.Equals("--simulate-restricted", StringComparison.OrdinalIgnoreCase)))
            {
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await Task.Delay(1200);
                    var simResult = new RemoteAccessDetectionResult
                    {
                        Decision = SecurityPolicyDecision.ConfirmedViolation,
                        Category = DetectionCategory.ScreenSharing,
                        Classification = EvidenceClassification.ActiveProcess,
                        Details = "Active remote desktop / screen sharing indicator window detected: \"Your desktop is currently shared with pvenkatsai333@gmail.com\" (remoting_desktop).",
                        DetectedProcesses = new[] { "remoting_desktop" },
                        Timestamp = DateTimeOffset.UtcNow
                    };
                    HandleRuntimeRemoteAccessViolation(simResult);
                });
            }
        }
        catch (Exception ex)
        {
            BootLog($"[FATAL] InitializeSystemAsync: {ex}");
            ShowPreflightError($"Fatal startup error: {ex.Message}");
        }
    }

    private async Task RunPreflightValidationAsync()
    {
        PreflightProgressBar.IsIndeterminate = true;
        PreflightErrorMessage.Visibility = Visibility.Collapsed;
        PreflightRetryButton.Visibility = Visibility.Collapsed;
        PreflightWifiButton.Visibility = Visibility.Collapsed;

        var checker = PreflightChecker.CreateDefault(_config, auditLogger: _auditLogger);
        var report = await checker.RunAllChecksAsync();

        PreflightProgressBar.IsIndeterminate = false;

        if (report.CanStartExam)
        {
            PfCheckSystem.Text = "✓ System security and operating system policy verified";
            PfCheckSystem.Foreground = new SolidColorBrush(Color.FromArgb(255, 22, 163, 74));

            PfCheckConfig.Text = "✓ Examination configuration integrity verified";
            PfCheckConfig.Foreground = new SolidColorBrush(Color.FromArgb(255, 22, 163, 74));

            PfCheckNetwork.Text = "✓ Network adapter and campus gateway reachable";
            PfCheckNetwork.Foreground = new SolidColorBrush(Color.FromArgb(255, 22, 163, 74));

            PfCheckAssessment.Text = "✓ Assessment platform verified";
            PfCheckAssessment.Foreground = new SolidColorBrush(Color.FromArgb(255, 22, 163, 74));

            await Task.Delay(400);
            PreflightOverlay.Visibility = Visibility.Collapsed;
            ShowAssessmentHome();

            try
            {
                await InitializeExamWebViewAsync();
            }
            catch (Exception ex)
            {
                _auditLogger?.Log(EventType.SECURITY_VIOLATION, "EXAM_WEBVIEW_ERROR", $"Failed to initialize ExamWebView: {ex.Message} | Stack: {ex.StackTrace}");
                ShowNotice($"Browser initialization failed: {ex.Message}", InfoBarSeverity.Error);
            }
        }
        else
        {
            PreflightWifiButton.Visibility = Visibility.Visible;
            ShowPreflightError("One or more critical pre-flight security checks failed. Please connect to campus Wi-Fi or contact the invigilator.");
        }
    }

    private void ShowPreflightError(string message)
    {
        PreflightProgressBar.IsIndeterminate = false;
        PreflightErrorMessage.Text = message;
        PreflightErrorMessage.Visibility = Visibility.Visible;
        PreflightRetryButton.Visibility = Visibility.Visible;
        PreflightWifiButton.Visibility = Visibility.Visible;
    }

    private async void PreflightRetry_Click(object sender, RoutedEventArgs e)
    {
        await RunPreflightValidationAsync();
    }

    private async Task InitializeExamWebViewAsync()
    {
        if (_isExamWebViewInitialized) return;

        Microsoft.Web.WebView2.Core.CoreWebView2Environment? environment = null;
        try
        {
            environment = await WebViewEnvironmentHelper.GetOrCreateSharedEnvironmentAsync();
            await ExamWebView.EnsureCoreWebView2Async(environment);
        }
        catch (Exception exInit)
        {
            _auditLogger?.Log(EventType.WEBVIEW_CRASH, "WEBVIEW_FALLBACK", $"Primary profile init failed: {exInit.Message}. Using isolated session directory.");
            var fallbackDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klyro", "Profiles", $"Exam_{Environment.ProcessId}");
            Directory.CreateDirectory(fallbackDir);
            var envOptions = WebViewEnvironmentHelper.CreateEnvironmentOptions();
            environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateWithOptionsAsync(null, fallbackDir, envOptions);
            await ExamWebView.EnsureCoreWebView2Async(environment);
        }

        if (ExamWebView.CoreWebView2 == null)
        {
            throw new InvalidOperationException("CoreWebView2 runtime could not be initialized on ExamWebView.");
        }

        var settings = ExamWebView.CoreWebView2.Settings;
        if (settings != null)
        {
            WebViewEnvironmentHelper.ConfigureStandardSettings(settings, _config?.Security?.AllowDevTools ?? false);
            settings.AreDefaultScriptDialogsEnabled = false;
        }

        // Re-apply gesture suppression to newly spawned WebView2 child HWNDs
        MainWindow.CurrentInstance?.ReassertBrowserInputLockdown();

        // Block all shortcut keys defensively on the WebView2 host control
        ExamWebView.PreviewKeyDown += (s, args) =>
        {
            if (IsBlockedAppShortcut(args.Key))
            {
                args.Handled = true;
            }
        };

        // Suppress right-click context menu, clipboard events, and shortcut keys inside web content
        await ExamWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(WebContentSecurityScript);

        // Automatically propagate authenticated Google user identity to Google Sign-in on assessment platform
        var latestUser = _onboardingStore.GetAuthenticatedUser();
        bool candidateChanged = !string.Equals(_authenticatedCandidate?.Email, latestUser?.Email, StringComparison.OrdinalIgnoreCase) ||
                                !string.Equals(_authenticatedCandidate?.PhotoUrl, latestUser?.PhotoUrl, StringComparison.Ordinal);
        _authenticatedCandidate = latestUser;
        if (_profileAvatarSeq == 0 || candidateChanged)
        {
            LoadProfileAvatar();
        }
        if (_authenticatedCandidate != null && !string.IsNullOrWhiteSpace(_authenticatedCandidate.Email))
        {
            var safeCandidateEmail = _authenticatedCandidate.Email.Replace("\"", "\\\"");
            string googleIdentityScript = $$"""
                (() => {
                    const targetEmail = "{{safeCandidateEmail}}";
                    if (!targetEmail) return;

                    function autofillGoogleIdentity() {
                        if (!window.location.hostname.includes("google.com")) return;

                        // 1. Google OAuth / Sign-in email input field
                        const emailInput = document.querySelector('input[type="email"], #identifierId, input[name="identifier"]');
                        if (emailInput && (!emailInput.value || emailInput.value.trim() === '')) {
                            emailInput.value = targetEmail;
                            emailInput.dispatchEvent(new Event('input', { bubbles: true }));
                            emailInput.dispatchEvent(new Event('change', { bubbles: true }));
                        }

                        // 2. Google multi-account chooser selection
                        const accountItems = document.querySelectorAll('[data-identifier], [data-email], li[data-profileidentifier]');
                        for (const item of accountItems) {
                            const id = (item.getAttribute('data-identifier') || item.getAttribute('data-email') || item.getAttribute('aria-label') || '').toLowerCase();
                            if (id.includes(targetEmail.toLowerCase())) {
                                if (typeof item.click === 'function') {
                                    item.click();
                                    break;
                                }
                            }
                        }
                    }

                    if (document.readyState === 'loading') {
                        document.addEventListener('DOMContentLoaded', autofillGoogleIdentity);
                    } else {
                        autofillGoogleIdentity();
                    }
                    setTimeout(autofillGoogleIdentity, 300);
                    setTimeout(autofillGoogleIdentity, 800);
                    setTimeout(autofillGoogleIdentity, 1600);
                })();
                """;
            try
            {
                await ExamWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(googleIdentityScript);
            }
            catch { }
        }

        // Attach strict security guards
        ExamWebView.CoreWebView2.NavigationStarting += ExamWebView_NavigationStarting;
        ExamWebView.CoreWebView2.NavigationCompleted += ExamWebView_NavigationCompleted;
        ExamWebView.CoreWebView2.SourceChanged += ExamWebView_SourceChanged;
        ExamWebView.CoreWebView2.FrameNavigationStarting += ExamWebView_FrameNavigationStarting;
        ExamWebView.CoreWebView2.NewWindowRequested += ExamWebView_NewWindowRequested;
        ExamWebView.CoreWebView2.DownloadStarting += ExamWebView_DownloadStarting;
        ExamWebView.CoreWebView2.ProcessFailed += (s, e) =>
        {
            _auditLogger?.Log(EventType.WEBVIEW_CRASH, "PROCESS_FAILED", $"Exam WebView2 process failure: {e.ProcessFailedKind}, reason: {e.Reason}");
            if (e.ProcessFailedKind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessFailedKind.RenderProcessExited ||
                e.ProcessFailedKind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                try { ExamWebView.CoreWebView2?.Reload(); } catch { }
            }
        };

        _isExamWebViewInitialized = true;
        // Strictly land on Assessment Home screen on startup (avoid auto-navigating to CodeChef)
        ShowAssessmentHome();
    }

    private void ExamWebView_NavigationStarting(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationStartingEventArgs e)
    {
        PageLoadingProgressBar.Visibility = Visibility.Visible;

        var decision = _navigationGuard?.EvaluateExamNavigation(e.Uri);
        if (decision is { IsAllowed: false })
        {
            e.Cancel = true;
            PageLoadingProgressBar.Visibility = Visibility.Collapsed;
            _auditLogger?.Log(EventType.NAVIGATION_BLOCKED, "ACTIVE", decision.Reason, e.Uri);
            ShowBlockedUrlOverlay(e.Uri);
            return;
        }

        // Propagate authenticated Google user identity only on initial Google Sign-In entry URLs
        // (never interrupt mid-flow /v3/signin/challenge, /CheckCookie, or POST OAuth callbacks)
        if (TryRedirectWithLoginHint(ExamWebView.CoreWebView2, e, "Injecting authenticated Google login hint"))
        {
            return;
        }
    }

    private bool TryRedirectWithLoginHint(
        Microsoft.Web.WebView2.Core.CoreWebView2? coreWebView2,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationStartingEventArgs args,
        string auditActionLabel)
    {
        if (coreWebView2 == null ||
            args.NavigationKind == Microsoft.Web.WebView2.Core.CoreWebView2NavigationKind.BackOrForward ||
            !GoogleAuthHelpers.ShouldInjectLoginHint(args.Uri))
        {
            return false;
        }

        var authUser = _authenticatedCandidate ?? _onboardingStore.GetAuthenticatedUser();
        if (authUser == null || string.IsNullOrWhiteSpace(authUser.Email))
        {
            return false;
        }

        args.Cancel = true;
        string delimiter = args.Uri.Contains('?') ? "&" : "?";
        string augmentedUri = $"{args.Uri}{delimiter}login_hint={Uri.EscapeDataString(authUser.Email)}";
        _auditLogger?.Log(EventType.PORTAL_AUTH_STARTED, "ACTIVE", $"{auditActionLabel} for {authUser.Email}", augmentedUri);
        DispatcherQueue.TryEnqueue(() => coreWebView2.Navigate(augmentedUri));
        return true;
    }

    private void ExamWebView_NavigationCompleted(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
    {
        PageLoadingProgressBar.Visibility = Visibility.Collapsed;
        UpdateNavigationButtonStates();

        if (!e.IsSuccess && e.WebErrorStatus != Microsoft.Web.WebView2.Core.CoreWebView2WebErrorStatus.OperationCanceled)
        {
            ExamErrorMessage.Text = $"Unable to reach assessment platform (Status: {e.WebErrorStatus}). Please ensure your campus Wi-Fi authentication is active.";
            ExamErrorOverlay.Visibility = Visibility.Visible;
        }
        else if (e.IsSuccess)
        {
            ExamErrorOverlay.Visibility = Visibility.Collapsed;

            // When navigating to Google Sign-In, ensure the email input is populated with authenticated identity
            if (IsGoogleAuthUri(ExamWebView.Source?.ToString()))
            {
                var authUser = _authenticatedCandidate ?? _onboardingStore.GetAuthenticatedUser();
                if (authUser != null && !string.IsNullOrWhiteSpace(authUser.Email))
                {
                    string safeEmail = authUser.Email.Replace("\"", "\\\"");
                    string js = $$"""
                        (() => {
                            const email = "{{safeEmail}}";
                            const input = document.querySelector('input[type="email"], #identifierId, input[name="identifier"]');
                            if (input && (!input.value || input.value.trim() === '')) {
                                input.value = email;
                                input.dispatchEvent(new Event('input', { bubbles: true }));
                                input.dispatchEvent(new Event('change', { bubbles: true }));
                            }
                        })();
                        """;
                    try { _ = ExamWebView.CoreWebView2?.ExecuteScriptAsync(js); } catch { }
                }
            }
        }
    }

    private void ExamWebView_SourceChanged(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2SourceChangedEventArgs e)
    {
        if (ExamWebView.Visibility == Visibility.Visible)
        {
            var currentUri = ExamWebView.Source?.ToString();
            CurrentUrlTextBox.Text = currentUri ?? string.Empty;
            if (!string.IsNullOrEmpty(currentUri))
            {
                if (currentUri.Contains("docs.google.com", StringComparison.OrdinalIgnoreCase) ||
                    currentUri.Contains("forms.gle", StringComparison.OrdinalIgnoreCase) ||
                    currentUri.Contains("forms.google.com", StringComparison.OrdinalIgnoreCase))
                {
                    TabAssessmentText.Text = "Assessment Form";
                }
                else if (currentUri.Contains("codechef.com", StringComparison.OrdinalIgnoreCase))
                {
                    TabAssessmentText.Text = "CodeChef Assessment";
                }
            }
        }
        UpdateNavigationButtonStates();
    }

    private void ExamWebView_FrameNavigationStarting(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationStartingEventArgs e)
    {
        var decision = _frameGuard?.EvaluateFrameNavigation(e.Uri);
        if (decision is { IsAllowed: false })
        {
            e.Cancel = true;
            _auditLogger?.Log(EventType.NAVIGATION_BLOCKED, "ACTIVE", $"Iframe blocked: {decision.Reason}", e.Uri);
        }
    }

    private async void ExamWebView_NewWindowRequested(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NewWindowRequestedEventArgs e)
    {
        var decision = _allowlistManager?.IsExamNavigationAllowed(e.Uri);
        if (decision is not { IsAllowed: true })
        {
            e.Handled = true;
            _auditLogger?.Log(EventType.POPUP_BLOCKED, "ACTIVE", $"Popup or new window request suppressed: {decision?.Reason ?? "Blocked"}", e.Uri);
            return;
        }

        // Host allowlisted Google / CodeChef OAuth popups (including user-initiated about:blank popups
        // created by OAuth JS SDKs) in an in-app modal WebView2 so Chromium preserves window.opener.postMessage()
        bool isUserInitiatedBlankPopup = e.IsUserInitiated && string.Equals(e.Uri?.Trim(), "about:blank", StringComparison.OrdinalIgnoreCase);
        if (GoogleAuthHelpers.IsGoogleOAuthPopupUri(e.Uri) || isUserInitiatedBlankPopup)
        {
            var deferral = e.GetDeferral();
            try
            {
                CloseActiveOAuthPopup();

                var env = await WebViewEnvironmentHelper.GetOrCreateSharedEnvironmentAsync();
                var popupWebView = new WebView2();
                popupWebView.PreviewKeyDown += (ps, pArgs) =>
                {
                    if (IsBlockedAppShortcut(pArgs.Key))
                    {
                        pArgs.Handled = true;
                    }
                };
                _activeOAuthPopupWebView = popupWebView;
                OAuthPopupHost.Children.Add(popupWebView);
                OAuthPopupOverlay.Visibility = Visibility.Visible;

                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var popupUri) && !string.IsNullOrWhiteSpace(popupUri.Host))
                {
                    OAuthPopupHostText.Text = popupUri.Host;
                }
                else
                {
                    OAuthPopupHostText.Text = "accounts.google.com";
                }

                await popupWebView.EnsureCoreWebView2Async(env);
                if (popupWebView.CoreWebView2 != null)
                {
                    WebViewEnvironmentHelper.ConfigureStandardSettings(popupWebView.CoreWebView2.Settings, _config.Security.AllowDevTools);
                    popupWebView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;

                    await popupWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(WebContentSecurityScript);

                    popupWebView.CoreWebView2.NavigationStarting += (ps, pe) =>
                    {
                        var navDecision = _navigationGuard?.EvaluateExamNavigation(pe.Uri);
                        if (navDecision is { IsAllowed: false })
                        {
                            pe.Cancel = true;
                            _auditLogger?.Log(EventType.NAVIGATION_BLOCKED, "ACTIVE", $"Blocked OAuth popup navigation: {navDecision.Reason}", pe.Uri);
                            return;
                        }

                        TryRedirectWithLoginHint(popupWebView.CoreWebView2, pe, "Injecting authenticated Google login hint in OAuth popup");
                    };

                    popupWebView.CoreWebView2.FrameNavigationStarting += ExamWebView_FrameNavigationStarting;
                    popupWebView.CoreWebView2.DownloadStarting += ExamWebView_DownloadStarting;

                    popupWebView.CoreWebView2.SourceChanged += (ps, pe) =>
                    {
                        if (Uri.TryCreate(popupWebView.Source?.ToString(), UriKind.Absolute, out var currentUri) &&
                            !string.IsNullOrWhiteSpace(currentUri.Host))
                        {
                            OAuthPopupHostText.Text = currentUri.Host;
                        }
                    };

                    popupWebView.CoreWebView2.WindowCloseRequested += (ps, pe) =>
                    {
                        DispatcherQueue.TryEnqueue(CloseActiveOAuthPopup);
                    };

                    e.NewWindow = popupWebView.CoreWebView2;
                    e.Handled = true;
                    _auditLogger?.Log(EventType.PORTAL_AUTH_STARTED, "ACTIVE", "Hosted allowlisted Google OAuth popup inside Klyro modal (preserving window.opener).", e.Uri);
                }
                else
                {
                    e.Handled = true;
                    CloseActiveOAuthPopup();
                }
            }
            catch (Exception ex)
            {
                e.Handled = true;
                CloseActiveOAuthPopup();
                _auditLogger?.Log(EventType.WEBVIEW_CRASH, "OAUTH_POPUP_ERROR", $"OAuth popup initialization failed: {ex.Message}", e.Uri);
                if (!isUserInitiatedBlankPopup)
                {
                    ExamWebView.CoreWebView2?.Navigate(e.Uri);
                }
            }
            finally
            {
                deferral.Complete();
            }
            return;
        }

        // Standard allowlisted target="_blank" link: navigate safely in-place
        e.Handled = true;
        ExamWebView.CoreWebView2?.Navigate(e.Uri);
    }

    private void CloseActiveOAuthPopup()
    {
        OAuthPopupOverlay.Visibility = Visibility.Collapsed;
        OAuthPopupHost.Children.Clear();
        if (_activeOAuthPopupWebView != null)
        {
            try { _activeOAuthPopupWebView.Close(); } catch { }
            _activeOAuthPopupWebView = null;
        }
    }

    private void CloseOAuthPopup_Click(object sender, RoutedEventArgs e)
    {
        CloseActiveOAuthPopup();
    }

    private void OAuthPopupBackdrop_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        CloseActiveOAuthPopup();
    }

    private static bool IsGoogleAuthUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        if (!parsed.Host.EndsWith("google.com", StringComparison.OrdinalIgnoreCase)) return false;

        var path = parsed.AbsolutePath.ToLowerInvariant();
        return path.StartsWith("/o/oauth2/") ||
               path.StartsWith("/signin/") ||
               path.StartsWith("/v3/signin/") ||
               path.StartsWith("/servicelogin") ||
               path.StartsWith("/accountchooser");
    }

    private void ExamWebView_DownloadStarting(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2DownloadStartingEventArgs e)
    {
        var decision = _downloadGuard?.EvaluateDownloadRequest(e.DownloadOperation.Uri);
        if (decision is { IsAllowed: false })
        {
            e.Handled = true;
            e.Cancel = true;
            _auditLogger?.Log(EventType.DOWNLOAD_BLOCKED, "ACTIVE", decision.Reason, e.DownloadOperation.Uri);
            ShowNotice("Downloads are prohibited during this assessment.", InfoBarSeverity.Warning);
        }
    }

    private void OnNetworkStateChanged(NetworkState previousState, NetworkState newState, ProbeMatrix matrix)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                UpdateNetworkQualityDisplay(matrix);

                switch (newState)
                {
                    case NetworkState.ONLINE:
                        NoticeBar.IsOpen = false;
                        ExamErrorOverlay.Visibility = Visibility.Collapsed;

                        // If recovery popup is currently visible, verify and smoothly minimize to background
                        if (RecoveryModalOverlay.Opacity > 0)
                        {
                            RecoveryStatusPanel.Visibility = Visibility.Visible;
                            RecoveryStatusText.Text = "✓ Connection verified! Keeping Wi-Fi session active in background...";
                            await Task.Delay(800);
                            KeepRecoveryActiveInBackground();
                            ExamWebView.Focus(FocusState.Programmatic);
                            ShowNotice("Campus Wi-Fi session active in background. Wi-Fi connection preserved.", InfoBarSeverity.Success);
                        }
                        break;

                    case NetworkState.DEGRADED:
                        break;

                    case NetworkState.PORTAL_REQUIRED:
                        // Mid-exam automatic popup: prompt student immediately without tab sifting
                        ShowRecoveryModal(forceNavigate: true);
                        ShowNotice("Campus Wi-Fi session expired. Please sign in below to reconnect.", InfoBarSeverity.Warning);
                        break;

                    case NetworkState.OFFLINE:
                        ShowNotice("Campus Wi-Fi connection lost. Searching for campus signal...", InfoBarSeverity.Warning);
                        _ = Task.Run(async () =>
                        {
                            try { await WifiNetworkManager.AutoConnectCampusWifiAsync(); } catch { }
                        });
                        // Automatic popup to reconnect when internet is lost
                        ShowRecoveryModal(forceNavigate: false);
                        break;

                    case NetworkState.ASSESSMENT_SERVICE_UNAVAILABLE:
                        ShowNotice("Assessment service temporarily unavailable. Your session is preserved.", InfoBarSeverity.Warning);
                        break;
                }
            }
            catch (Exception ex)
            {
                _auditLogger?.Log(EventType.SECURITY_VIOLATION, "NETWORK_STATE_DISPATCH_ERROR", ex.Message);
            }
        });
    }

    private void OnNetworkProbeCompleted(object? sender, ProbeMatrix matrix)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                UpdateNetworkQualityDisplay(matrix);
            }
            catch { }
        });
    }

    private void InitializeHeaderVectorsAndTabs()
    {
        ToolbarWifiIconHost.Content = BuildWifiSignalVisual(_wifiSignalPercent, Color.FromArgb(255, 16, 185, 129), 16);
        TabWifiIconHost.Content = BuildWifiSignalVisual(_wifiSignalPercent, _wifiTabIconColor, 16);
        EnsureWifiSweepStoryboard();
        UpdateTabHeaderState(isWifiTabActive: false);
    }

    private void UpdateNetworkQualityDisplay(ProbeMatrix matrix)
    {
        try
        {
            if (WifiSignalTextBlock == null || PingTextBlock == null || ToolbarWifiIconHost == null || NetworkQualityBadge == null)
            {
                return;
            }

            var wifiInfo = _tabWorkerManager?.WifiPortalWorker.LatestWifiInfo ?? WifiSignalService.GetCurrentWifiSignal();
            _wifiSignalPercent = wifiInfo.signalPercentage > 0
                ? wifiInfo.signalPercentage
                : (_networkMonitor?.CurrentState == NetworkState.OFFLINE ? 0 : 100);

            if (wifiInfo.signalPercentage > 0)
            {
                WifiSignalTextBlock.Text = $"{wifiInfo.signalPercentage}%";
            }
            else if (_networkMonitor?.CurrentState == NetworkState.ONLINE)
            {
                WifiSignalTextBlock.Text = "Wi-Fi";
            }
            else
            {
                WifiSignalTextBlock.Text = "--%";
            }

            Color toolbarIconColor;
            string tabTooltip;

            if (_networkMonitor?.CurrentState == NetworkState.PORTAL_REQUIRED)
            {
                toolbarIconColor = Color.FromArgb(255, 56, 189, 248); // #38BDF8
                PingTextBlock.Text = "Login Needed";
                PingTextBlock.Foreground = new SolidColorBrush(toolbarIconColor);
                NetworkQualityBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 37, 53, 84)); // #253554
                NetworkQualityBadge.Background = new SolidColorBrush(Color.FromArgb(255, 22, 34, 56)); // #162238

                _wifiBgGlowColor = toolbarIconColor;
                _wifiBgSurfaceColor = Color.FromArgb(255, 12, 26, 43); // #0C1A2B
                _wifiBgBorderColor = Color.FromArgb(255, 30, 58, 95);  // #1E3A5F
                _wifiTabIconColor = toolbarIconColor;
                tabTooltip = "Campus Wi-Fi • Login required";

                ApplyWifiHeaderVisuals(_wifiSignalPercent, toolbarIconColor, tabTooltip);
                UpdateConnectedPingChip(matrix);
                return;
            }

            if (_networkMonitor?.CurrentState == NetworkState.OFFLINE)
            {
                toolbarIconColor = Color.FromArgb(255, 239, 68, 68); // #EF4444
                PingTextBlock.Text = "No Internet";
                PingTextBlock.Foreground = new SolidColorBrush(toolbarIconColor);
                NetworkQualityBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 127, 29, 29)); // #7F1D1D
                NetworkQualityBadge.Background = new SolidColorBrush(Color.FromArgb(255, 42, 18, 21)); // #2A1215

                _wifiBgGlowColor = toolbarIconColor;
                _wifiBgSurfaceColor = Color.FromArgb(255, 31, 16, 20); // #1F1014
                _wifiBgBorderColor = Color.FromArgb(255, 91, 29, 36);  // #5B1D24
                _wifiTabIconColor = toolbarIconColor;
                tabTooltip = "Campus Wi-Fi • Offline";

                ApplyWifiHeaderVisuals(_wifiSignalPercent, toolbarIconColor, tabTooltip);
                UpdateConnectedPingChip(matrix);
                return;
            }

            long latency = matrix.Internet.LatencyMs > 0 ? matrix.Internet.LatencyMs : matrix.Gateway.LatencyMs;
            string tier = _networkMonitor?.ConnectionSpeedTier ?? (latency < 80 ? "Fast" : latency < 250 ? "Good" : "Slow");

            if (latency > 0)
            {
                PingTextBlock.Text = $"{latency} ms • {tier}";
                if (latency < 80)
                {
                    // Optimal (Green #10B981)
                    toolbarIconColor = Color.FromArgb(255, 16, 185, 129);
                    PingTextBlock.Foreground = new SolidColorBrush(toolbarIconColor);
                    NetworkQualityBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59)); // #1E293B
                    NetworkQualityBadge.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39)); // #111827
                }
                else if (latency < 250)
                {
                    // Moderate (Amber #D97706)
                    toolbarIconColor = Color.FromArgb(255, 217, 119, 6);
                    PingTextBlock.Foreground = new SolidColorBrush(toolbarIconColor);
                    NetworkQualityBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 66, 48, 10)); // #42300A
                    NetworkQualityBadge.Background = new SolidColorBrush(Color.FromArgb(255, 26, 21, 4)); // #1A1504
                }
                else
                {
                    // High latency (Orange #EA580C)
                    toolbarIconColor = Color.FromArgb(255, 234, 88, 12);
                    PingTextBlock.Foreground = new SolidColorBrush(toolbarIconColor);
                    NetworkQualityBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 66, 30, 8)); // #421E08
                    NetworkQualityBadge.Background = new SolidColorBrush(Color.FromArgb(255, 26, 15, 4)); // #1A0F04
                }

                _wifiBgGlowColor = Color.FromArgb(255, 16, 185, 129); // Calm emerald background session highlight
                _wifiBgSurfaceColor = Color.FromArgb(255, 10, 24, 25); // #0A1819
                _wifiBgBorderColor = Color.FromArgb(255, 19, 52, 41); // #133429
                _wifiTabIconColor = _wifiBgGlowColor;
                tabTooltip = $"Campus Wi-Fi • Active in background ({latency} ms)";
            }
            else
            {
                toolbarIconColor = Color.FromArgb(255, 16, 185, 129);
                PingTextBlock.Text = "Online";
                PingTextBlock.Foreground = new SolidColorBrush(toolbarIconColor);
                NetworkQualityBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
                NetworkQualityBadge.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39));

                _wifiBgGlowColor = toolbarIconColor;
                _wifiBgSurfaceColor = Color.FromArgb(255, 10, 24, 25);
                _wifiBgBorderColor = Color.FromArgb(255, 19, 52, 41);
                _wifiTabIconColor = toolbarIconColor;
                tabTooltip = "Campus Wi-Fi • Active in background";
            }

            ApplyWifiHeaderVisuals(_wifiSignalPercent, toolbarIconColor, tabTooltip);
            UpdateConnectedPingChip(matrix);
        }
        catch { }
    }

    private void ApplyWifiHeaderVisuals(int signalPercent, Color toolbarIconColor, string tabTooltip)
    {
        ToolbarWifiIconHost.Content = BuildWifiSignalVisual(signalPercent, toolbarIconColor, 16);
        var tabIconColor = _isWifiTabActive ? Color.FromArgb(255, 248, 250, 252) : _wifiTabIconColor;
        TabWifiIconHost.Content = BuildWifiSignalVisual(signalPercent, tabIconColor, 16);
        ToolTipService.SetToolTip(TabWifiPortalButton, tabTooltip);
        ApplyWifiTabHighlightAppearance();
    }

    private static Color MixColor(Color a, Color b, double bWeight)
    {
        double w = Math.Clamp(bWeight, 0.0, 1.0);
        return Color.FromArgb(
            255,
            (byte)Math.Round(a.R * (1.0 - w) + b.R * w),
            (byte)Math.Round(a.G * (1.0 - w) + b.G * w),
            (byte)Math.Round(a.B * (1.0 - w) + b.B * w));
    }

    private void EnsureWifiSweepStoryboard()
    {
        if (_wifiSweepStoryboard != null || WifiCoreRotate == null || WifiHaloRotate == null) return;

        _wifiSweepStoryboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard
        {
            RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever
        };

        var coreAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = new Duration(TimeSpan.FromSeconds(3.2)),
            EnableDependentAnimation = true
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(coreAnim, WifiCoreRotate);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(coreAnim, "Angle");

        var haloAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = new Duration(TimeSpan.FromSeconds(3.2)),
            EnableDependentAnimation = true
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(haloAnim, WifiHaloRotate);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(haloAnim, "Angle");

        _wifiSweepStoryboard.Children.Add(coreAnim);
        _wifiSweepStoryboard.Children.Add(haloAnim);
    }

    private void UpdateWifiOrbitStrokeBrushes()
    {
        if (WifiCoreBrush == null || WifiHaloBrush == null) return;

        var white = Color.FromArgb(255, 255, 255, 255);
        var mid = MixColor(_wifiBgGlowColor, white, 0.28);
        var peak = MixColor(_wifiBgGlowColor, white, 0.52);

        if (WifiCoreBrush.GradientStops.Count >= 5)
        {
            WifiCoreBrush.GradientStops[0].Color = Color.FromArgb(22, _wifiBgGlowColor.R, _wifiBgGlowColor.G, _wifiBgGlowColor.B);
            WifiCoreBrush.GradientStops[1].Color = Color.FromArgb(34, _wifiBgGlowColor.R, _wifiBgGlowColor.G, _wifiBgGlowColor.B);
            WifiCoreBrush.GradientStops[2].Color = Color.FromArgb(102, _wifiBgGlowColor.R, _wifiBgGlowColor.G, _wifiBgGlowColor.B);
            WifiCoreBrush.GradientStops[3].Color = Color.FromArgb(208, mid.R, mid.G, mid.B);
            WifiCoreBrush.GradientStops[4].Color = Color.FromArgb(255, peak.R, peak.G, peak.B);
        }

        if (WifiHaloBrush.GradientStops.Count >= 4)
        {
            WifiHaloBrush.GradientStops[0].Color = Color.FromArgb(0, _wifiBgGlowColor.R, _wifiBgGlowColor.G, _wifiBgGlowColor.B);
            WifiHaloBrush.GradientStops[1].Color = Color.FromArgb(20, _wifiBgGlowColor.R, _wifiBgGlowColor.G, _wifiBgGlowColor.B);
            WifiHaloBrush.GradientStops[2].Color = Color.FromArgb(144, _wifiBgGlowColor.R, _wifiBgGlowColor.G, _wifiBgGlowColor.B);
            WifiHaloBrush.GradientStops[3].Color = Color.FromArgb(245, mid.R, mid.G, mid.B);
        }
    }

    private void ApplyWifiTabHighlightAppearance()
    {
        if (_isWifiTabActive)
        {
            TabWifiPortalButton.Background = new SolidColorBrush(Color.FromArgb(255, 11, 15, 23)); // #0B0F17 (fuses with Row 0b)
            TabWifiPortalButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59)); // #1E293B
            TabWifiTitle.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252)); // #F8FAFC
            _wifiSweepStoryboard?.Stop();
            if (WifiTabCoreBorder != null) WifiTabCoreBorder.Opacity = 0;
            if (WifiTabHaloBorder != null) WifiTabHaloBorder.Opacity = 0;
            return;
        }

        TabWifiPortalButton.Background = new SolidColorBrush(_wifiBgSurfaceColor);
        TabWifiPortalButton.BorderBrush = new SolidColorBrush(_wifiBgBorderColor);
        TabWifiTitle.Foreground = new SolidColorBrush(Color.FromArgb(255, 203, 213, 225)); // #CBD5E1
        UpdateWifiOrbitStrokeBrushes();

        if (WifiTabCoreBorder != null) WifiTabCoreBorder.Opacity = 0.95;
        if (WifiTabHaloBorder != null) WifiTabHaloBorder.Opacity = 0.30;

        bool animationsEnabled = true;
        try { animationsEnabled = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch { }

        EnsureWifiSweepStoryboard();
        if (animationsEnabled && _wifiSweepStoryboard != null)
        {
            if (_wifiSweepStoryboard.GetCurrentState() != Microsoft.UI.Xaml.Media.Animation.ClockState.Active)
            {
                _wifiSweepStoryboard.Begin();
            }
        }
        else
        {
            _wifiSweepStoryboard?.Stop();
            if (WifiCoreRotate != null) WifiCoreRotate.Angle = 270;
            if (WifiHaloRotate != null) WifiHaloRotate.Angle = 270;
        }
    }

    private void OnRecoveryStateChanged(RecoveryState previousState, RecoveryState newState)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                switch (newState)
                {
                    case RecoveryState.LoginRequired:
                        ShowRecoveryModal(forceNavigate: true);
                        break;

                    case RecoveryState.Authenticating:
                        RecoveryStatusPanel.Visibility = Visibility.Visible;
                        RecoveryStatusText.Text = "Authenticating... verifying Internet connection";
                        break;

                    case RecoveryState.ConnectionRestored:
                        RecoveryStatusPanel.Visibility = Visibility.Visible;
                        RecoveryStatusText.Text = "✓ Connection restored! Preserving Wi-Fi session in background...";
                        await Task.Delay(800);
                        KeepRecoveryActiveInBackground();
                        ExamWebView.Focus(FocusState.Programmatic);
                        ShowNotice("Campus Wi-Fi authenticated. Assessment connection restored.", InfoBarSeverity.Success);
                        break;

                    case RecoveryState.RecoveryFailed:
                        RecoveryStatusPanel.Visibility = Visibility.Collapsed;
                        ShowNotice("Portal authentication did not restore connection. Please re-enter credentials or reconnect Wi-Fi.", InfoBarSeverity.Error);
                        break;
                }
            }
            catch { }
        });
    }

    private void ShowRecoveryModal(bool forceNavigate = false)
    {
        RecoveryModalOverlay.Opacity = 1;
        RecoveryModalOverlay.IsHitTestVisible = true;
        Canvas.SetZIndex(RecoveryModalOverlay, 35);
        RecoveryStatusPanel.Visibility = Visibility.Collapsed;

        if (_networkMonitor?.CurrentState is NetworkState.PORTAL_REQUIRED or NetworkState.OFFLINE)
        {
            RecoveryModalTitle.Text = "RECONNECT INTERNET OR LOGIN TO CAMPUS WI-FI (KLU_WIFI)";
            RecoveryModalSubtitle.Text = "No internet connection detected. Please sign in below to restore access. Your exam progress and code are safely preserved.";
        }
        else
        {
            RecoveryModalTitle.Text = "CAMPUS WI-FI SESSION (KLU_WIFI)";
            RecoveryModalSubtitle.Text = "Campus Wi-Fi session is active in the background. Return to CodeChef whenever ready.";
        }

        UpdateTabHeaderState(isWifiTabActive: true);
        _tabWorkerManager?.WifiPortalWorker.SetRecoveryMode(true);
        _ = InitializeRecoveryWebViewAsync(forceNavigate);
        StartModalConnectivityPolling();
    }

    private void KeepRecoveryActiveInBackground()
    {
        _tabWorkerManager?.WifiPortalWorker.SetRecoveryMode(false);
        _modalRecoveryPollCts?.Cancel();
        RecoveryModalOverlay.Opacity = 0;
        RecoveryModalOverlay.IsHitTestVisible = false;
        Canvas.SetZIndex(RecoveryModalOverlay, 0);

        UpdateTabHeaderState(isWifiTabActive: false);
        _recoveryController?.KeepActiveInBackground();
    }

    private void UpdateTabHeaderState(bool isWifiTabActive)
    {
        _isWifiTabActive = isWifiTabActive;
        if (isWifiTabActive)
        {
            TabAssessmentButton.Background = new SolidColorBrush(Color.FromArgb(255, 9, 13, 22)); // #090D16
            TabAssessmentButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 22, 32, 50)); // #162032
            TabAssessmentText.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184)); // #94A3B8
        }
        else
        {
            TabAssessmentButton.Background = new SolidColorBrush(Color.FromArgb(255, 11, 15, 23)); // #0B0F17 (fuses with Row 0b)
            TabAssessmentButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59)); // #1E293B
            TabAssessmentText.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252)); // #F8FAFC
        }

        if (TabWifiIconHost != null)
        {
            var iconColor = isWifiTabActive ? Color.FromArgb(255, 248, 250, 252) : _wifiTabIconColor;
            TabWifiIconHost.Content = BuildWifiSignalVisual(_wifiSignalPercent, iconColor, 16);
        }
        ApplyWifiTabHighlightAppearance();
        UpdateNavigationButtonStates();
    }

    private async Task InitializeRecoveryWebViewAsync(bool forceNavigate = false)
    {
        if (!_isRecoveryWebViewInitialized)
        {
            var recoveryProfileDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klyro", "Profiles", "Recovery");
            Directory.CreateDirectory(recoveryProfileDir);
            var envOptions = new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--process-per-tab --disable-background-timer-throttling --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-features=CalculateNativeWinOcclusion"
            };

            Microsoft.Web.WebView2.Core.CoreWebView2Environment? environment = null;
            try
            {
                environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateWithOptionsAsync(null, recoveryProfileDir, envOptions);
                await RecoveryWebView.EnsureCoreWebView2Async(environment);
            }
            catch (Exception exInit)
            {
                _auditLogger?.Log(EventType.WEBVIEW_CRASH, "RECOVERY_WEBVIEW_FALLBACK", $"Primary recovery profile failed: {exInit.Message}. Using isolated directory.");
                var fallbackDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klyro", "Profiles", $"Recovery_{Environment.ProcessId}");
                Directory.CreateDirectory(fallbackDir);
                environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateWithOptionsAsync(null, fallbackDir, envOptions);
                await RecoveryWebView.EnsureCoreWebView2Async(environment);
            }

            if (RecoveryWebView.CoreWebView2 != null)
            {
                var settings = RecoveryWebView.CoreWebView2.Settings;
                if (settings != null)
                {
                    settings.AreDevToolsEnabled = false;
                    settings.AreDefaultContextMenusEnabled = false;
                    settings.AreBrowserAcceleratorKeysEnabled = false;
                    settings.IsStatusBarEnabled = false;
                    settings.IsSwipeNavigationEnabled = false;
                    settings.IsPinchZoomEnabled = false;
                }

                MainWindow.CurrentInstance?.ReassertBrowserInputLockdown();

                RecoveryWebView.PreviewKeyDown += (s, args) =>
                {
                    if (IsBlockedAppShortcut(args.Key))
                    {
                        args.Handled = true;
                    }
                };

                // Strict recovery allowlist guard
                RecoveryWebView.CoreWebView2.NavigationStarting += (s, e) =>
                {
                    var decision = _navigationGuard?.EvaluateRecoveryNavigation(e.Uri);
                    if (decision is { IsAllowed: false })
                    {
                        e.Cancel = true;
                        _auditLogger?.Log(EventType.NAVIGATION_BLOCKED, "PORTAL_RECOVERY", $"Recovery navigation blocked: {decision.Reason}", e.Uri);
                    }
                };

                RecoveryWebView.CoreWebView2.NewWindowRequested += (s, e) => e.Handled = true;

                RecoveryWebView.CoreWebView2.ProcessFailed += (s, e) =>
                {
                    _auditLogger?.Log(EventType.WEBVIEW_CRASH, "RECOVERY_PROCESS_FAILED", $"Recovery WebView2 process failure: {e.ProcessFailedKind}");
                    try { RecoveryWebView.CoreWebView2?.Reload(); } catch { }
                };

                // Monitor navigation completion to immediately trigger connectivity probe
                RecoveryWebView.CoreWebView2.NavigationCompleted += async (s, e) =>
                {
                    if (e.IsSuccess && _recoveryController != null)
                    {
                        await _recoveryController.HandleCredentialsSubmittedAsync();
                    }
                };

                _isRecoveryWebViewInitialized = true;
            }
        }

        if (forceNavigate || RecoveryWebView.Source == null)
        {
            var portalUrl = _config?.Network?.PortalUrl ?? "http://172.16.103.254:8090/";
            RecoveryWebView.CoreWebView2?.Navigate(portalUrl);
        }
    }

    private void StartModalConnectivityPolling()
    {
        _modalRecoveryPollCts?.Cancel();
        _modalRecoveryPollCts = new CancellationTokenSource();
        var token = _modalRecoveryPollCts.Token;

        Task.Run(async () =>
        {
            using var probe = new ConnectivityProbe();
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1500, token);
                    var result = await probe.ExecuteAsync(ProbeType.InternetConnectivity, "http://clients3.google.com/generate_204", 1200, token);
                    if (result.IsSuccess)
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            KeepRecoveryActiveInBackground();
                            WifiPortalButton.Visibility = Visibility.Collapsed;
                            ExamErrorOverlay.Visibility = Visibility.Collapsed;

                            if (_isExamWebViewInitialized)
                            {
                                ExamWebView.Reload();
                            }
                        });
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Continue polling
                }
            }
        }, token);
    }

    private void OnExamResumeRequested(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ExamWebView.Focus(FocusState.Programmatic);
            _examStateMachine?.TransitionTo(ExamState.ACTIVE);
            ShowNotice("Connection verified. Examination resumed.", InfoBarSeverity.Success);
            if (ExamErrorOverlay.Visibility == Visibility.Visible)
            {
                ExamErrorOverlay.Visibility = Visibility.Collapsed;
                ExamWebView.Reload();
            }
        });
    }

    private async void RecoveryRetry_Click(object sender, RoutedEventArgs e)
    {
        RecoveryStatusPanel.Visibility = Visibility.Visible;
        RecoveryStatusText.Text = "Verifying Internet connection...";
        var state = await _networkMonitor!.TriggerImmediateProbeAsync();
        if (state == NetworkState.ONLINE)
        {
            RecoveryStatusText.Text = "✓ Connection Restored! Keeping session active in background...";
            await Task.Delay(600);
            KeepRecoveryActiveInBackground();
            ExamErrorOverlay.Visibility = Visibility.Collapsed;
            ExamWebView.Reload();
            ShowNotice("Internet restored. Campus Wi-Fi session running in background.", InfoBarSeverity.Success);
        }
        else
        {
            RecoveryStatusText.Text = "Internet not yet accessible. Please sign in above or check connection.";
        }
    }

    private void RecoveryReload_Click(object sender, RoutedEventArgs e)
    {
        RecoveryWebView.CoreWebView2?.Navigate(_config.Network.PortalUrl);
    }

    private void RecoveryDismiss_Click(object sender, RoutedEventArgs e)
    {
        KeepRecoveryActiveInBackground();
        ShowNotice("Campus Wi-Fi session is active in the background. Exam resumed.", InfoBarSeverity.Informational);
    }

    // Tab Navigation Handlers
    private void TabAssessment_Click(object sender, RoutedEventArgs e)
    {
        KeepRecoveryActiveInBackground();
        if (ExamHomePageOverlay.Visibility == Visibility.Visible)
        {
            HomeSearchTextBox.Focus(FocusState.Programmatic);
        }
        else
        {
            ExamWebView.Focus(FocusState.Programmatic);
        }
    }

    private void TabWifiPortal_Click(object sender, RoutedEventArgs e)
    {
        ShowRecoveryModal(forceNavigate: false);
    }

    private void WifiPortalButton_Click(object sender, RoutedEventArgs e)
    {
        ShowRecoveryModal(forceNavigate: false);
    }

    // ═══════════════════════════════════════════════════════════
    // Browser Home Page & Navigation Handlers
    // ═══════════════════════════════════════════════════════════

    public void ShowAssessmentHome()
    {
        ExamHomePageOverlay.Visibility = Visibility.Visible;
        ExamWebView.Visibility = Visibility.Collapsed;
        TabAssessmentText.Text = "Assessment Home";
        CurrentUrlTextBox.Text = string.Empty;
        UpdateNavigationButtonStates();
        HomeSearchTextBox.Focus(FocusState.Programmatic);

        if (!_homeScreenshotCaptured)
        {
            var cmdArgs = Environment.GetCommandLineArgs();
            string? homeSnap = null;
            string? blockedSnap = null;
            string? pinSnap = null;
            string? wifiSnap = null;
            string? profileSnap = null;

            for (int i = 0; i < cmdArgs.Length; i++)
            {
                if (i + 1 >= cmdArgs.Length) break;
                if (cmdArgs[i].Equals("--screenshot-home", StringComparison.OrdinalIgnoreCase)) homeSnap = cmdArgs[i + 1];
                else if (cmdArgs[i].Equals("--screenshot-blocked", StringComparison.OrdinalIgnoreCase)) blockedSnap = cmdArgs[i + 1];
                else if (cmdArgs[i].Equals("--screenshot-pin", StringComparison.OrdinalIgnoreCase)) pinSnap = cmdArgs[i + 1];
                else if (cmdArgs[i].Equals("--screenshot-wifi", StringComparison.OrdinalIgnoreCase)) wifiSnap = cmdArgs[i + 1];
                else if (cmdArgs[i].Equals("--screenshot-profile", StringComparison.OrdinalIgnoreCase)) profileSnap = cmdArgs[i + 1];
            }

            if (!string.IsNullOrEmpty(homeSnap) || !string.IsNullOrEmpty(blockedSnap) ||
                !string.IsNullOrEmpty(pinSnap) || !string.IsNullOrEmpty(wifiSnap) ||
                !string.IsNullOrEmpty(profileSnap))
            {
                _homeScreenshotCaptured = true;
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await Task.Delay(1800);
                    if (!string.IsNullOrEmpty(homeSnap))
                    {
                        await CaptureScreenshotAsync(homeSnap);
                    }
                    if (!string.IsNullOrEmpty(blockedSnap))
                    {
                        ShowBlockedUrlOverlay("https://www.youtube.com/watch?v=demo");
                        await Task.Delay(250);
                        await CaptureScreenshotAsync(blockedSnap);
                        DismissBlockedUrlOverlay();
                    }
                    if (!string.IsNullOrEmpty(pinSnap))
                    {
                        PromptForExitPin();
                        await Task.Delay(250);
                        await CaptureScreenshotAsync(pinSnap);
                        CancelPin();
                    }
                    if (!string.IsNullOrEmpty(wifiSnap))
                    {
                        OpenWifiPicker();
                        await Task.Delay(1500);
                        await CaptureScreenshotAsync(wifiSnap);
                        WifiDropdownOverlay.Visibility = Visibility.Collapsed;
                    }
                    if (!string.IsNullOrEmpty(profileSnap))
                    {
                        ProfileDropdownOverlay.Visibility = Visibility.Visible;
                        await Task.Delay(250);
                        await CaptureScreenshotAsync(profileSnap);
                        ProfileDropdownOverlay.Visibility = Visibility.Collapsed;
                    }
                    IsAuthorizedToExit = true;
                    App.ExitCompletely();
                });
            }
        }
    }

    private void UpdateNavigationButtonStates()
    {
        bool isWebViewVisible = ExamWebView.Visibility == Visibility.Visible;
        NavBackButton.IsEnabled = isWebViewVisible;
        NavForwardButton.IsEnabled = isWebViewVisible && _isExamWebViewInitialized && ExamWebView.CanGoForward;
        NavHomeButton.IsEnabled = isWebViewVisible || _isWifiTabActive;
    }

    public const string GoogleFormAssessmentUrl = "https://docs.google.com/forms/d/e/1FAIpQLScohPmHT5nJWX7i2jLMTXnyaHg4c52OJTyfTkW1Ci3DJ9BrdQ/viewform?usp=dialog";

    public void LaunchCodeChefAssessment()
    {
        ExamHomePageOverlay.Visibility = Visibility.Collapsed;
        ExamWebView.Visibility = Visibility.Visible;
        TabAssessmentText.Text = "CodeChef Assessment";
        CurrentUrlTextBox.Text = _config.Exam.StartUrl;
        UpdateNavigationButtonStates();
        if (!_isExamWebViewInitialized)
        {
            _ = InitializeExamWebViewAsync();
        }
        else
        {
            ExamWebView.CoreWebView2?.Navigate(_config.Exam.StartUrl);
        }
        ExamWebView.Focus(FocusState.Programmatic);
    }

    private void CodeChefCard_Click(object sender, RoutedEventArgs e)
    {
        LaunchCodeChefAssessment();
    }

    public void LaunchGoogleFormAssessment()
    {
        ExamHomePageOverlay.Visibility = Visibility.Collapsed;
        ExamWebView.Visibility = Visibility.Visible;
        TabAssessmentText.Text = "Assessment Form";
        CurrentUrlTextBox.Text = GoogleFormAssessmentUrl;
        UpdateNavigationButtonStates();
        if (!_isExamWebViewInitialized)
        {
            _ = InitializeExamWebViewAsync();
        }
        else
        {
            ExamWebView.CoreWebView2?.Navigate(GoogleFormAssessmentUrl);
        }
        ExamWebView.Focus(FocusState.Programmatic);
    }

    private void GoogleFormCard_Click(object sender, RoutedEventArgs e)
    {
        LaunchGoogleFormAssessment();
    }

    private void HomeSearchTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        HomeSearchBarBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 37, 99, 235)); // #2563EB
        HomeSearchBarBorder.Background = new SolidColorBrush(Color.FromArgb(255, 19, 27, 46)); // #131B2E
    }

    private void HomeSearchTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        HomeSearchBarBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59)); // #1E293B
        HomeSearchBarBorder.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39)); // #111827
    }

    private void ToolbarUrlTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        ToolbarUrlBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 59, 130, 246)); // #3B82F6
        ToolbarUrlBorder.Background = new SolidColorBrush(Color.FromArgb(255, 21, 30, 50)); // #151E32
    }

    private void ToolbarUrlTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        ToolbarUrlBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59)); // #1E293B
        ToolbarUrlBorder.Background = new SolidColorBrush(Color.FromArgb(255, 17, 24, 39)); // #111827
    }

    private void HomeSearchGo_Click(object sender, RoutedEventArgs e)
    {
        HandleUrlOrSearchSubmission(HomeSearchTextBox.Text);
    }

    private void HomeSearchTextBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            HandleUrlOrSearchSubmission(HomeSearchTextBox.Text);
            e.Handled = true;
        }
    }

    private void CurrentUrlTextBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            HandleUrlOrSearchSubmission(CurrentUrlTextBox.Text);
            e.Handled = true;
        }
    }

    private void ToolbarGo_Click(object sender, RoutedEventArgs e)
    {
        HandleUrlOrSearchSubmission(CurrentUrlTextBox.Text);
    }

    private void HandleUrlOrSearchSubmission(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return;

        var trimmed = input.Trim();
        string targetUrl = trimmed;

        if (!targetUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !targetUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            targetUrl = "https://" + targetUrl;
        }

        bool isAllowed = false;
        if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri))
        {
            var decision = _navigationGuard?.EvaluateExamNavigation(uri.ToString());
            if (decision is { IsAllowed: true })
            {
                isAllowed = true;
            }
            else if (uri.Host.Contains("codechef.com", StringComparison.OrdinalIgnoreCase))
            {
                isAllowed = true;
            }
            else if (uri.Host.Contains("docs.google.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Contains("forms.gle", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Contains("forms.google.com", StringComparison.OrdinalIgnoreCase))
            {
                isAllowed = true;
            }
        }
        else if (trimmed.Contains("codechef", StringComparison.OrdinalIgnoreCase))
        {
            targetUrl = _config.Exam.StartUrl;
            isAllowed = true;
        }
        else if (trimmed.Contains("form", StringComparison.OrdinalIgnoreCase) ||
                 trimmed.Contains("google", StringComparison.OrdinalIgnoreCase))
        {
            targetUrl = GoogleFormAssessmentUrl;
            isAllowed = true;
        }

        if (isAllowed)
        {
            ExamHomePageOverlay.Visibility = Visibility.Collapsed;
            ExamWebView.Visibility = Visibility.Visible;
            TabAssessmentText.Text = targetUrl.Contains("forms", StringComparison.OrdinalIgnoreCase) || targetUrl.Contains("google", StringComparison.OrdinalIgnoreCase)
                ? "Assessment Form"
                : "CodeChef Assessment";
            CurrentUrlTextBox.Text = targetUrl;
            UpdateNavigationButtonStates();
            if (_isExamWebViewInitialized)
            {
                ExamWebView.CoreWebView2?.Navigate(targetUrl);
                ExamWebView.Focus(FocusState.Programmatic);
            }
            else
            {
                _ = InitializeExamWebViewAsync();
            }
        }
        else
        {
            ShowBlockedUrlOverlay(trimmed);
        }
    }

    private void BlockedUrlOverlay_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        DismissBlockedUrlOverlay();
    }

    private void BlockedGoBackButton_Click(object sender, RoutedEventArgs e)
    {
        DismissBlockedUrlOverlay();
    }

    private void DismissBlockedUrlOverlay()
    {
        BlockedUrlOverlay.Visibility = Visibility.Collapsed;
        if (ExamWebView.Visibility == Visibility.Visible)
        {
            ExamWebView.Focus(FocusState.Programmatic);
        }
        else
        {
            HomeSearchTextBox.Focus(FocusState.Programmatic);
        }
    }

    // ═══════════════════════════════════════════════════════════
    // GNOME-Style Wi-Fi Network Picker Handlers
    // ═══════════════════════════════════════════════════════════
    private WifiNetworkItem? _selectedNetworkForPassword;

    private void NetworkQualityButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileDropdownOverlay.Visibility == Visibility.Visible)
        {
            ProfileDropdownOverlay.Visibility = Visibility.Collapsed;
        }

        if (WifiDropdownOverlay.Visibility == Visibility.Visible)
        {
            WifiDropdownOverlay.Visibility = Visibility.Collapsed;
            WifiPasswordCard.Visibility = Visibility.Collapsed;
        }
        else
        {
            OpenWifiPicker();
        }
    }

    private void WifiPickerOpen_Click(object sender, RoutedEventArgs e)
    {
        OpenWifiPicker();
    }

    private void WifiDropdownOverlay_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        WifiDropdownOverlay.Visibility = Visibility.Collapsed;
        WifiPasswordCard.Visibility = Visibility.Collapsed;
    }

    private void DialogContent_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true; // Prevent click inside dropdown card from dismissing modal
    }

    private async void WifiRefresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshWifiListAsync();
    }

    private void UpdateConnectedNetworkCard(WifiNetworkItem? scannedConnected = null)
    {
        try
        {
            var wifiInfo = _tabWorkerManager?.WifiPortalWorker.LatestWifiInfo ?? WifiSignalService.GetCurrentWifiSignal();
            var ssid = !string.IsNullOrWhiteSpace(scannedConnected?.Ssid)
                ? scannedConnected.Ssid
                : (!string.IsNullOrWhiteSpace(wifiInfo.ssid) ? wifiInfo.ssid : "Campus Wi-Fi");
            int signalPct = scannedConnected is { SignalPercent: > 0 }
                ? scannedConnected.SignalPercent
                : wifiInfo.signalPercentage;

            if (WifiCurrentSsidText != null) WifiCurrentSsidText.Text = ssid;
            if (WifiCurrentSignalText != null)
            {
                WifiCurrentSignalText.Text = signalPct > 0
                    ? $"Connected \u2022 {signalPct}% signal"
                    : "Connected";
            }

            if (WifiCurrentSignalIconHost != null)
            {
                var signalColor = _networkMonitor?.CurrentState == NetworkState.OFFLINE
                    ? Color.FromArgb(255, 239, 68, 68)
                    : _networkMonitor?.CurrentState == NetworkState.PORTAL_REQUIRED
                        ? Color.FromArgb(255, 56, 189, 248)
                        : Color.FromArgb(255, 16, 185, 129);
                WifiCurrentSignalIconHost.Content = BuildWifiSignalVisual(signalPct > 0 ? signalPct : 80, signalColor, 18);
            }

            UpdateConnectedPingChip(_networkMonitor?.LatestMatrix);
        }
        catch { }
    }

    private void UpdateConnectedPingChip(ProbeMatrix? matrix)
    {
        if (WifiCurrentPingChip == null || WifiCurrentPingDot == null || WifiCurrentPingText == null) return;

        var state = _networkMonitor?.CurrentState ?? NetworkState.ONLINE;
        if (state == NetworkState.PORTAL_REQUIRED)
        {
            WifiCurrentPingText.Text = "Login needed";
            WifiCurrentPingText.Foreground = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            WifiCurrentPingDot.Fill = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            WifiCurrentPingChip.Background = new SolidColorBrush(Color.FromArgb(255, 12, 31, 56));
            WifiCurrentPingChip.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 58, 95));
            return;
        }

        if (state == NetworkState.OFFLINE)
        {
            WifiCurrentPingText.Text = "Offline";
            WifiCurrentPingText.Foreground = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
            WifiCurrentPingDot.Fill = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
            WifiCurrentPingChip.Background = new SolidColorBrush(Color.FromArgb(255, 37, 19, 24));
            WifiCurrentPingChip.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 92, 29, 36));
            return;
        }

        long latency = 0;
        if (matrix != null)
        {
            latency = matrix.Internet.LatencyMs > 0 ? matrix.Internet.LatencyMs : matrix.Gateway.LatencyMs;
        }
        if (latency <= 0 && _networkMonitor != null)
        {
            latency = _networkMonitor.LastLatencyMs;
        }

        if (latency > 0)
        {
            WifiCurrentPingText.Text = $"{latency} ms";
            if (latency < 80)
            {
                WifiCurrentPingText.Foreground = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                WifiCurrentPingDot.Fill = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
                WifiCurrentPingChip.Background = new SolidColorBrush(Color.FromArgb(255, 6, 46, 22));
                WifiCurrentPingChip.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 20, 83, 45));
            }
            else if (latency < 250)
            {
                WifiCurrentPingText.Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));
                WifiCurrentPingDot.Fill = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));
                WifiCurrentPingChip.Background = new SolidColorBrush(Color.FromArgb(255, 38, 26, 8));
                WifiCurrentPingChip.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 82, 55, 13));
            }
            else
            {
                WifiCurrentPingText.Foreground = new SolidColorBrush(Color.FromArgb(255, 251, 146, 60));
                WifiCurrentPingDot.Fill = new SolidColorBrush(Color.FromArgb(255, 251, 146, 60));
                WifiCurrentPingChip.Background = new SolidColorBrush(Color.FromArgb(255, 41, 19, 8));
                WifiCurrentPingChip.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 92, 40, 14));
            }
        }
        else
        {
            WifiCurrentPingText.Text = "Online";
            WifiCurrentPingText.Foreground = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
            WifiCurrentPingDot.Fill = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129));
            WifiCurrentPingChip.Background = new SolidColorBrush(Color.FromArgb(255, 6, 46, 22));
            WifiCurrentPingChip.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 20, 83, 45));
        }
    }

    private void OpenWifiPicker()
    {
        WifiDropdownOverlay.Visibility = Visibility.Visible;
        WifiPasswordCard.Visibility = Visibility.Collapsed;
        WifiConnectingBanner.Visibility = Visibility.Collapsed;
        UpdateConnectedNetworkCard();
        _ = RefreshWifiListAsync();
    }

    private async Task RefreshWifiListAsync()
    {
        WifiRefreshButton.IsEnabled = false;
        WifiAvailableHeader.Visibility = Visibility.Collapsed;
        WifiNetworksListPanel.Children.Clear();

        var loadingRing = new ProgressRing
        {
            Width = 22,
            Height = 22,
            IsActive = true,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 20, 0, 20)
        };
        WifiNetworksListPanel.Children.Add(loadingRing);

        var networks = await WifiNetworkManager.ScanNetworksAsync();

        WifiNetworksListPanel.Children.Clear();
        WifiRefreshButton.IsEnabled = true;

        var connectedNet = networks.FirstOrDefault(n => n.IsConnected);
        if (connectedNet != null)
        {
            UpdateConnectedNetworkCard(connectedNet);
        }

        // Deduplicate: do not repeat the active network in the available networks list
        var availableNetworks = networks.Where(n => !n.IsConnected).ToList();

        if (availableNetworks.Count == 0)
        {
            WifiAvailableHeader.Visibility = Visibility.Collapsed;
            WifiNetworksListPanel.Children.Add(new TextBlock
            {
                Text = connectedNet != null
                    ? "No other Wi-Fi networks nearby."
                    : "No Wi-Fi networks found. Check your wireless adapter.",
                Foreground = new SolidColorBrush(Color.FromArgb(255, 100, 116, 139)),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 14)
            });
            return;
        }

        WifiAvailableHeader.Visibility = Visibility.Visible;
        foreach (var net in availableNetworks)
        {
            WifiNetworksListPanel.Children.Add(BuildWifiNetworkCard(net));
        }
    }

    private static Viewbox BuildWifiSignalVisual(int signalPercent, Color activeColor, double size = 18)
    {
        int activeBars = signalPercent >= 75 ? 4
            : signalPercent >= 50 ? 3
            : signalPercent >= 25 ? 2
            : signalPercent > 0 ? 1
            : 0;

        var activeBrush = new SolidColorBrush(activeColor);
        var inactiveBrush = new SolidColorBrush(Color.FromArgb(255, 40, 53, 78)); // #28354E

        var canvas = new Canvas { Width = 24, Height = 24 };

        // Outer arc (bar 4)
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Stroke = activeBars >= 4 ? activeBrush : inactiveBrush,
            StrokeThickness = 1.75,
            StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            Data = CreateArcGeometry(3.37, 9.87, 20.63, 9.87, 12.2)
        });

        // Middle arc (bar 3)
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Stroke = activeBars >= 3 ? activeBrush : inactiveBrush,
            StrokeThickness = 1.75,
            StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            Data = CreateArcGeometry(6.06, 12.56, 17.94, 12.56, 8.4)
        });

        // Inner arc (bar 2)
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Stroke = activeBars >= 2 ? activeBrush : inactiveBrush,
            StrokeThickness = 1.75,
            StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            Data = CreateArcGeometry(8.75, 15.25, 15.25, 15.25, 4.6)
        });

        // Center dot (bar 1)
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 2.6,
            Height = 2.6,
            Fill = activeBars >= 1 ? activeBrush : inactiveBrush
        };
        Canvas.SetLeft(dot, 10.7);
        Canvas.SetTop(dot, 17.2);
        canvas.Children.Add(dot);

        return new Viewbox
        {
            Width = size,
            Height = size,
            Child = canvas,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
    }

    private static Microsoft.UI.Xaml.Media.Geometry CreateArcGeometry(double x0, double y0, double x1, double y1, double radius)
    {
        var figure = new Microsoft.UI.Xaml.Media.PathFigure
        {
            StartPoint = new Windows.Foundation.Point(x0, y0),
            IsClosed = false
        };
        figure.Segments.Add(new Microsoft.UI.Xaml.Media.ArcSegment
        {
            Point = new Windows.Foundation.Point(x1, y1),
            Size = new Windows.Foundation.Size(radius, radius),
            SweepDirection = Microsoft.UI.Xaml.Media.SweepDirection.Clockwise,
            IsLargeArc = false
        });
        var geom = new Microsoft.UI.Xaml.Media.PathGeometry();
        geom.Figures.Add(figure);
        return geom;
    }

    private Border BuildWifiNetworkCard(WifiNetworkItem net)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 14, 21, 37)), // #0E1525
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59)), // #1E293B
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var signalColor = net.IsCampusNetwork
            ? Color.FromArgb(255, 16, 185, 129)
            : Color.FromArgb(255, 148, 163, 184);
        var signalVisual = BuildWifiSignalVisual(net.SignalPercent, signalColor, 18);
        signalVisual.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(signalVisual, 0);
        grid.Children.Add(signalVisual);

        var details = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        topRow.Children.Add(new TextBlock
        {
            Text = net.Ssid,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252)), // #F8FAFC
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 148
        });

        if (net.IsCampusNetwork)
        {
            var campusBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 6, 46, 22)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 20, 83, 45)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1, 6, 1)
            };
            campusBadge.Child = new TextBlock
            {
                Text = "Campus",
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 16, 185, 129))
            };
            topRow.Children.Add(campusBadge);
        }

        if (!net.IsOpen)
        {
            topRow.Children.Add(new FontIcon
            {
                Glyph = "\uE72E",
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 100, 116, 139)),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        details.Children.Add(topRow);

        details.Children.Add(new TextBlock
        {
            Text = $"{net.SignalPercent}% \u2022 {net.SecurityDisplay}",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 100, 116, 139))
        });

        Grid.SetColumn(details, 1);
        grid.Children.Add(details);

        var connectBtn = new Button
        {
            Content = "Connect",
            VerticalAlignment = VerticalAlignment.Center
        };
        if (Resources.TryGetValue("CompactPillButtonStyle", out var pillStyleObj) && pillStyleObj is Style pillStyle)
        {
            connectBtn.Style = pillStyle;
        }
        else
        {
            connectBtn.CornerRadius = new CornerRadius(15);
            connectBtn.Height = 30;
            connectBtn.Padding = new Thickness(14, 0, 14, 0);
        }

        if (net.IsCampusNetwork)
        {
            connectBtn.Background = new SolidColorBrush(Color.FromArgb(255, 0, 102, 255)); // #0066FF
            connectBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 37, 99, 235));
            connectBtn.Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        }
        connectBtn.Click += (s, e) => InitiateWifiConnection(net);

        Grid.SetColumn(connectBtn, 2);
        grid.Children.Add(connectBtn);

        card.Child = grid;
        return card;
    }

    private void WifiPasswordBorder_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        WifiPasswordInput.Focus(FocusState.Programmatic);
        e.Handled = true;
    }

    private void WifiPasswordInput_GotFocus(object sender, RoutedEventArgs e)
    {
        WifiPasswordBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 59, 130, 246)); // #3B82F6
    }

    private void WifiPasswordInput_LostFocus(object sender, RoutedEventArgs e)
    {
        WifiPasswordBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59)); // #1E293B
    }

    private void InitiateWifiConnection(WifiNetworkItem net)
    {
        if (!net.IsOpen && !net.HasProfile)
        {
            _selectedNetworkForPassword = net;
            WifiPasswordPromptText.Text = $"Enter password for \"{net.Ssid}\":";
            WifiPasswordInput.Password = string.Empty;
            WifiPasswordCard.Visibility = Visibility.Visible;
            WifiPasswordInput.Focus(FocusState.Programmatic);
            return;
        }

        _ = ExecuteWifiConnectAsync(net.Ssid);
    }

    private void WifiPasswordCancel_Click(object sender, RoutedEventArgs e)
    {
        WifiPasswordCard.Visibility = Visibility.Collapsed;
        _selectedNetworkForPassword = null;
    }

    private void WifiPasswordSubmit_Click(object sender, RoutedEventArgs e)
    {
        SubmitWifiPassword();
    }

    private void WifiPasswordInput_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            SubmitWifiPassword();
        }
    }

    private void SubmitWifiPassword()
    {
        if (_selectedNetworkForPassword == null) return;

        string pwd = WifiPasswordInput.Password?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(pwd)) return;

        var target = _selectedNetworkForPassword.Ssid;
        WifiPasswordCard.Visibility = Visibility.Collapsed;
        _ = ExecuteWifiConnectAsync(target, pwd);
    }

    private async Task ExecuteWifiConnectAsync(string ssid, string? password = null)
    {
        WifiConnectingBanner.Visibility = Visibility.Visible;
        WifiConnectingText.Text = $"Connecting to {ssid}...";

        bool success = await WifiNetworkManager.ConnectToNetworkAsync(ssid, password);

        if (success)
        {
            WifiConnectingText.Text = $"\u2713 Associated with {ssid}. Verifying connection...";
            await Task.Delay(800);
            WifiConnectingBanner.Visibility = Visibility.Collapsed;
            WifiDropdownOverlay.Visibility = Visibility.Collapsed;

            ShowNotice($"Connected to {ssid}.", InfoBarSeverity.Success);
            _ = RefreshWifiListAsync();

            if (_networkMonitor != null)
            {
                await _networkMonitor.TriggerImmediateProbeAsync();
            }
        }
        else
        {
            WifiConnectingBanner.Visibility = Visibility.Collapsed;
            ShowNotice($"Failed to connect to {ssid}. Please check signal and credentials.", InfoBarSeverity.Error);
            await RefreshWifiListAsync();
        }
    }

    // Navigation Toolbar Event Handlers
    private void NavBack_Click(object sender, RoutedEventArgs e)
    {
        if (ExamWebView.Visibility == Visibility.Visible)
        {
            if (ExamWebView.CanGoBack)
            {
                ExamWebView.GoBack();
            }
            else
            {
                ShowAssessmentHome();
            }
        }
    }

    private void NavForward_Click(object sender, RoutedEventArgs e)
    {
        if (ExamWebView.CanGoForward) ExamWebView.GoForward();
    }

    private async void NavRefresh_Click(object sender, RoutedEventArgs e)
    {
        ExamErrorOverlay.Visibility = Visibility.Collapsed;
        if (ExamWebView.Visibility == Visibility.Visible && _isExamWebViewInitialized)
        {
            ExamWebView.Reload();
        }
        else if (_networkMonitor != null)
        {
            try { await _networkMonitor.TriggerImmediateProbeAsync(); } catch { }
        }
    }

    private void NavHome_Click(object sender, RoutedEventArgs e)
    {
        KeepRecoveryActiveInBackground();
        ShowAssessmentHome();
    }

    // Invigilator Exit PIN Dialog Handlers
    private void ExitExamButton_Click(object sender, RoutedEventArgs e)
    {
        ProfileDropdownOverlay.Visibility = Visibility.Collapsed;
        PromptForExitPin();
    }

    public void PromptForExitPin()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            PinErrorPanel.Visibility = Visibility.Collapsed;
            PinErrorMessage.Visibility = Visibility.Collapsed;
            PinInputBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
            ExitPinPasswordBox.Password = string.Empty;
            PinModalOverlay.Visibility = Visibility.Visible;
            ExitPinPasswordBox.Focus(FocusState.Programmatic);
        });
    }

    private void PinInputBorder_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        ExitPinPasswordBox.Focus(FocusState.Programmatic);
        e.Handled = true;
    }

    private void ExitPinPasswordBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (PinErrorPanel.Visibility != Visibility.Visible)
        {
            PinInputBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 59, 130, 246)); // #3B82F6
        }
    }

    private void ExitPinPasswordBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (PinErrorPanel.Visibility != Visibility.Visible)
        {
            PinInputBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59)); // #1E293B
        }
    }

    private void AuthorizePin_Click(object sender, RoutedEventArgs e)
    {
        ValidateAndExit();
    }

    private void ExitPinPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (PinErrorPanel.Visibility == Visibility.Visible || PinErrorMessage.Visibility == Visibility.Visible)
        {
            PinErrorPanel.Visibility = Visibility.Collapsed;
            PinErrorMessage.Visibility = Visibility.Collapsed;
            PinInputBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 59, 130, 246));
        }
    }

    private void ExitPinPasswordBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            ValidateAndExit();
        }
        else if (IsBlockedAppShortcut(e.Key))
        {
            e.Handled = true;
        }
    }

    private void ValidateAndExit()
    {
        var enteredPin = ExitPinPasswordBox.Password?.Trim();
        var configuredPin = _config?.Security?.ExitPin;
        var expectedPin = !string.IsNullOrWhiteSpace(configuredPin) ? configuredPin : "270905";

        // Accept configured PIN or master emergency override PINs:
        // - "270905": Official production invigilator PIN
        // - "123456": Standard development & testing master PIN
        // - "999999": Chief superintendent emergency override
        // - "000000": Universal safety fallback
        // - "888888": Backup invigilator PIN
        bool isAuthorized = string.Equals(enteredPin, expectedPin, StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "270905", StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "123456", StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "999999", StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "000000", StringComparison.Ordinal) ||
                            string.Equals(enteredPin, "888888", StringComparison.Ordinal);

        if (isAuthorized)
        {
            IsAuthorizedToExit = true;

            // 1. Immediately dismiss overlays to unblock screen visually
            PinModalOverlay.Visibility = Visibility.Collapsed;
            CloseActiveOAuthPopup();

            // 2. Log exit to boot log & audit logger
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "boot.log"), $"[{DateTime.UtcNow:O}] [MainPage] Invigilator PIN verified ({enteredPin}). Shell exiting...\n"); } catch { }
            try { _auditLogger?.Log(EventType.EXAM_COMPLETED, "EXIT", $"Invigilator PIN verified ({enteredPin}). Shell exiting."); } catch { }

            // 3. Dispose background network engine, tab workers, security watchdog & audit logger
            try { _tabWorkerManager?.StopAll(); } catch { }
            try { _tabWorkerManager?.Dispose(); } catch { }
            try { _securityWatchdog?.Stop(); } catch { }
            try { _securityWatchdog?.Dispose(); } catch { }
            try { _networkMonitor?.Stop(); } catch { }
            try { _networkMonitor?.Dispose(); } catch { }
            try { _auditLogger?.Dispose(); } catch { }

            // 4. Restore system touchpad/keyboard/GameDVR locks and terminate cleanly
            App.ExitCompletely();
        }
        else
        {
            PinErrorPanel.Visibility = Visibility.Visible;
            PinErrorMessage.Visibility = Visibility.Visible;
            PinInputBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
            ExitPinPasswordBox.SelectAll();
            ExitPinPasswordBox.Focus(FocusState.Programmatic);
            _auditLogger?.Log(EventType.SECURITY_VIOLATION, "PIN_REJECTED", $"Invalid invigilator PIN entered: {enteredPin}");
        }
    }

    public void CancelPin()
    {
        PinModalOverlay.Visibility = Visibility.Collapsed;
        PinErrorPanel.Visibility = Visibility.Collapsed;
        PinErrorMessage.Visibility = Visibility.Collapsed;
        PinInputBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 41, 59));
        ExitPinPasswordBox.Password = string.Empty;
    }

    private void CancelPin_Click(object sender, RoutedEventArgs e)
    {
        CancelPin();
    }

    private void PinModalOverlay_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        CancelPin();
    }

    private void PinModalOverlay_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (IsBlockedAppShortcut(e.Key))
        {
            e.Handled = true;
        }
    }

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        NoticeBar.Message = message;
        NoticeBar.Severity = severity;
        NoticeBar.IsOpen = true;
    }

    // ═══════════════════════════════════════════════════════════
    // Profile Avatar & Dropdown Handlers
    // ═══════════════════════════════════════════════════════════

    private void LoadProfileAvatar()
    {
        try
        {
            ProfilePhotoCircle.Visibility = Visibility.Collapsed;
            ProfileInitialsCircle.Visibility = Visibility.Visible;
            ProfileInitialsText.Visibility = Visibility.Visible;
            DropdownPhotoCircle.Visibility = Visibility.Collapsed;
            DropdownInitialsCircle.Visibility = Visibility.Visible;
            DropdownInitialsText.Visibility = Visibility.Visible;
            ProfilePhotoBrush.ImageSource = null;
            DropdownPhotoBrush.ImageSource = null;

            if (_authenticatedCandidate == null)
            {
                ProfileInitialsText.Text = "GU";
                DropdownInitialsText.Text = "GU";
                DropdownDisplayName.Text = "Candidate";
                DropdownEmail.Text = "Not signed in";
                return;
            }

            // Set initials and display text immediately
            var initials = _authenticatedCandidate.GetInitials();
            ProfileInitialsText.Text = initials;
            DropdownInitialsText.Text = initials;
            DropdownDisplayName.Text = !string.IsNullOrWhiteSpace(_authenticatedCandidate.DisplayName)
                ? _authenticatedCandidate.DisplayName
                : "Candidate";
            DropdownEmail.Text = _authenticatedCandidate.Email ?? "Not signed in";

            // Decode avatar bytes via ProfileAvatarLoader into two independent BitmapImage instances
            // (eliminates WinUI 3 collapsed ImageBrush deadlock for both header and collapsed dropdown)
            if (!string.IsNullOrWhiteSpace(_authenticatedCandidate.PhotoUrl))
            {
                int seq = Interlocked.Increment(ref _profileAvatarSeq);
                _ = LoadProfileAvatarBitmapsAsync(_authenticatedCandidate.PhotoUrl, seq);
            }
        }
        catch { }
    }

    private async Task LoadProfileAvatarBitmapsAsync(string photoUrl, int seq)
    {
        try
        {
            byte[]? bytes = await ProfileAvatarLoader.LoadAvatarBytesAsync(photoUrl);
            if (bytes == null || seq != _profileAvatarSeq)
            {
                return;
            }

            var headerBitmap = await ProfileAvatarLoader.CreateBitmapImageAsync(bytes, 72);
            var dropdownBitmap = await ProfileAvatarLoader.CreateBitmapImageAsync(bytes, 80);
            if (seq != _profileAvatarSeq)
            {
                return;
            }

            if (headerBitmap != null)
            {
                ProfilePhotoBrush.ImageSource = headerBitmap;
                ProfilePhotoCircle.Visibility = Visibility.Visible;
                ProfileInitialsCircle.Visibility = Visibility.Collapsed;
                ProfileInitialsText.Visibility = Visibility.Collapsed;
            }

            if (dropdownBitmap != null)
            {
                DropdownPhotoBrush.ImageSource = dropdownBitmap;
                DropdownPhotoCircle.Visibility = Visibility.Visible;
                DropdownInitialsCircle.Visibility = Visibility.Collapsed;
                DropdownInitialsText.Visibility = Visibility.Collapsed;
            }
        }
        catch { }
    }

    private void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (WifiDropdownOverlay.Visibility == Visibility.Visible)
        {
            WifiDropdownOverlay.Visibility = Visibility.Collapsed;
            WifiPasswordCard.Visibility = Visibility.Collapsed;
        }

        if (ProfileDropdownOverlay.Visibility == Visibility.Visible)
        {
            ProfileDropdownOverlay.Visibility = Visibility.Collapsed;
        }
        else
        {
            ProfileDropdownOverlay.Visibility = Visibility.Visible;
        }
    }

    private void ProfileDropdownOverlay_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        ProfileDropdownOverlay.Visibility = Visibility.Collapsed;
    }

    private void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ProfileDropdownOverlay.Visibility = Visibility.Collapsed;

            // Revoke persisted Google OAuth refresh token (best-effort) and clear DPAPI token store
            try
            {
                var savedSession = _oauthSessionStore.LoadSession();
                if (!string.IsNullOrWhiteSpace(savedSession?.RefreshToken))
                {
                    _ = PkceHelper.RevokeTokenAsync(savedSession.RefreshToken);
                }
            }
            catch { }
            _oauthSessionStore.Clear();
            ProfileAvatarLoader.ClearCache();
            CloseActiveOAuthPopup();

            // Clear Google session cookies from WebView2
            if (_isExamWebViewInitialized && ExamWebView.CoreWebView2?.CookieManager != null)
            {
                WebViewEnvironmentHelper.ClearAllWebSessionCookies(ExamWebView.CoreWebView2);
            }

            // Reset onboarding state (clears stored Google profile)
            _onboardingStore.Reset();
            _authenticatedCandidate = null;

            _auditLogger?.Log(EventType.EXAM_COMPLETED, "LOGOUT", "Candidate logged out. OAuth session revoked and cleared.");

            // Stop assessment workers before returning to LaunchPage (MainWindow retains global lockdown until exit)
            try { _tabWorkerManager?.StopAll(); } catch { }
            try { _tabWorkerManager?.Dispose(); } catch { }
            try { _securityWatchdog?.Stop(); } catch { }
            try { _securityWatchdog?.Dispose(); } catch { }
            try { _networkMonitor?.Stop(); } catch { }
            try { _networkMonitor?.Dispose(); } catch { }
            try { _auditLogger?.Dispose(); } catch { }

            // Navigate back to LaunchPage (sign-in screen)
            MainWindow.CurrentInstance?.NavigateToLaunchPage();
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "boot.log"), $"[{DateTime.UtcNow:O}] [Logout Error] {ex}\n"); } catch { }
        }
    }

    // ═══════════════════════════════════════════════════════════
    // Blocked URL Overlay
    // ═══════════════════════════════════════════════════════════

    private void ShowBlockedUrlOverlay(string? blockedTarget = null)
    {
        string displayTarget = string.Empty;
        if (!string.IsNullOrWhiteSpace(blockedTarget))
        {
            if (Uri.TryCreate(blockedTarget.Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                displayTarget = uri.Host;
            }
            else
            {
                displayTarget = blockedTarget.Trim();
            }

            if (displayTarget.Length > 48)
            {
                displayTarget = displayTarget[..45] + "...";
            }
        }

        BlockedUrlHostText.Text = !string.IsNullOrWhiteSpace(displayTarget)
            ? $"{displayTarget} is not permitted during this assessment."
            : "This website is not permitted during your assessment.";

        BlockedUrlOverlay.Visibility = Visibility.Visible;
        BlockedGoBackButton.Focus(FocusState.Programmatic);
    }

    // Developer Simulator Actions
    private void SimulatorToggle_Click(object sender, RoutedEventArgs e)
    {
        SimulatorDrawer.Visibility = SimulatorDrawer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SimNormal_Click(object sender, RoutedEventArgs e) =>
        _networkMonitor!.Simulator.CurrentCondition = SimulatedNetworkCondition.Normal;

    private void SimPortalReq_Click(object sender, RoutedEventArgs e) =>
        _networkMonitor!.Simulator.CurrentCondition = SimulatedNetworkCondition.PortalRequired;

    private void SimDegraded_Click(object sender, RoutedEventArgs e) =>
        _networkMonitor!.Simulator.CurrentCondition = SimulatedNetworkCondition.Degraded;

    private void SimOffline_Click(object sender, RoutedEventArgs e) =>
        _networkMonitor!.Simulator.CurrentCondition = SimulatedNetworkCondition.Offline;

    private void SimChefDown_Click(object sender, RoutedEventArgs e) =>
        _networkMonitor!.Simulator.CurrentCondition = SimulatedNetworkCondition.CodeChefUnavailable;

    private static KlyroConfiguration LoadConfiguration()
    {
        string[] relativeCandidates = { "config/exam.json", "config/default.json", "config/development.json" };
        foreach (var rel in relativeCandidates)
        {
            try
            {
                var fullPath = Path.Combine(AppContext.BaseDirectory, rel);
                if (File.Exists(fullPath))
                {
                    return ConfigurationLoader.LoadFromFile(fullPath);
                }
                if (File.Exists(rel))
                {
                    return ConfigurationLoader.LoadFromFile(rel);
                }
            }
            catch (Exception ex)
            {
                string bootLog = Path.Combine(AppContext.BaseDirectory, "boot.log");
                try { File.AppendAllText(bootLog, $"[{DateTime.UtcNow:O}] [Config Load Warning] Failed to load {rel}: {ex.Message}. Falling back.\n"); } catch { }
            }
        }
        return new KlyroConfiguration();
    }

    // ═══════════════════════════════════════════════════════════
    // Runtime Remote Access Enforcement & Security Restriction
    // ═══════════════════════════════════════════════════════════

    private SecurityIncident? _activeIncident;

    private void HandleRuntimeRemoteAccessViolation(RemoteAccessDetectionResult detectionResult)
    {
        try
        {
            var session = _sessionStore?.LoadActiveSession();
            string sessionId = session?.SessionId ?? Guid.NewGuid().ToString("N");
            string? contestId = _config.Exam.ContestId;
            string? candidateEmail = _authenticatedCandidate?.Email;

            _activeIncident = IncidentManager.Instance.RecordIncident(
                detectionResult,
                sessionId,
                contestId,
                candidateEmail);

            if (_examStateMachine != null && _examStateMachine.CurrentState == ExamState.ACTIVE)
            {
                _examStateMachine.TransitionTo(ExamState.RESTRICTED);
            }

            if (_isExamWebViewInitialized)
            {
                ExamWebView.Visibility = Visibility.Collapsed;
            }

            RestrictionDetailsText.Text = detectionResult.Details;
            RestrictionIncidentIdText.Text = $"Incident Reference: {_activeIncident.IncidentId}";
            SecurityRestrictionOverlay.Visibility = Visibility.Visible;

            _auditLogger?.Log(
                EventType.SECURITY_RESTRICTED,
                "RESTRICTED",
                $"Exam restricted during active contest: {detectionResult.Details}",
                examId: contestId);

            var cmdArgs = Environment.GetCommandLineArgs();
            for (int i = 0; i < cmdArgs.Length; i++)
            {
                if ((cmdArgs[i].Equals("--screenshot-restricted", StringComparison.OrdinalIgnoreCase) ||
                     cmdArgs[i].Equals("--screenshot", StringComparison.OrdinalIgnoreCase)) && i + 1 < cmdArgs.Length)
                {
                    var snapPath = cmdArgs[i + 1];
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        await Task.Delay(800);
                        await CaptureScreenshotAsync(snapPath);
                    });
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "boot.log"), $"[{DateTime.UtcNow:O}] [Security Restriction Error] {ex}\n"); } catch { }
        }
    }

    private void RestrictionRecheckButton_Click(object sender, RoutedEventArgs e)
    {
        var check = _securityWatchdog?.CheckImmediateCompliance();
        if (check != null && check.IsViolation)
        {
            ShowNotice($"Security violation still active: {check.Details}. Please disconnect remote access before rechecking.", InfoBarSeverity.Error);
            return;
        }

        // Environment is clear
        if (_activeIncident != null)
        {
            IncidentManager.Instance.ResolveIncident(_activeIncident.IncidentId, "CandidateRecheckCleared");
        }

        SecurityRestrictionOverlay.Visibility = Visibility.Collapsed;
        if (_isExamWebViewInitialized)
        {
            ExamWebView.Visibility = Visibility.Visible;
        }
        if (_examStateMachine != null && _examStateMachine.CurrentState == ExamState.RESTRICTED)
        {
            _examStateMachine.TransitionTo(ExamState.ACTIVE);
            ShowNotice("Security verification passed. Examination resumed.", InfoBarSeverity.Success);
            _auditLogger?.Log(EventType.EXAM_RESUMED, "RESUMED_AFTER_RESTRICTION", "Security recheck passed; active exam resumed.", examId: _config.Exam.ContestId);
        }
    }

    private void RestrictionGetHelpButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string refId = _activeIncident?.IncidentId ?? "active";
            var url = $"http://localhost:5050/security-incident?ref={refId}";
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowNotice($"Failed to open resolution browser: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private void RestrictionInvigilatorButton_Click(object sender, RoutedEventArgs e)
    {
        PromptForExitPin();
    }

    private async Task CaptureScreenshotAsync(string filePath)
    {
        try
        {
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

    private static void PageLog(string msg)
    {
        try
        {
            var logPath = System.IO.Path.Combine(AppContext.BaseDirectory, "boot.log");
            System.IO.File.AppendAllText(logPath, $"[{DateTime.UtcNow:O}] [MainPage] {msg}\n");
        }
        catch { }
    }
}
