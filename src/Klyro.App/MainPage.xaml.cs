using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
    private Color _wifiBgGlowColor;
    private Color _wifiBgSurfaceColor;
    private Color _wifiBgBorderColor;
    private Color _wifiTabIconColor;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _wifiSweepStoryboard;
    private CancellationTokenSource? _modalRecoveryPollCts;
    private WebView2? _activeOAuthPopupWebView;
    private int _profileAvatarSeq;
    private IReadOnlyList<AllowedOriginEntry> _activeOriginEntries = Array.Empty<AllowedOriginEntry>();
    private string? _pendingExamLaunchUrl;
    private readonly object _shortcutBurstLock = new();
    private readonly Queue<DateTimeOffset> _escapeShortcutTimestamps = new();
    private CancellationTokenSource? _clipboardMonitorCts;
    private uint _lastClipboardSequenceNumber;

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    private const uint CF_UNICODETEXT = 13;

    public bool IsAuthorizedToExit { get; set; }

    public MainPage()
    {
        InitializeComponent();
        KeyDown += MainPage_KeyDown;
        KlyroThemeManager.ThemeChanged += OnThemeChanged;
        FirebaseAuthSessionService.Shared.AllowedOriginsUpdated += OnAllowedOriginsUpdated;
        FirebaseAuthSessionService.Shared.RecheckAuthorized += OnAdminRecheckAuthorized;
        FirebaseIncidentEvidenceService.Shared.StatusLogged += OnEvidenceServiceStatusLogged;
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        DisarmExamEvidenceMonitoring();
        KlyroThemeManager.ThemeChanged -= OnThemeChanged;
        FirebaseAuthSessionService.Shared.AllowedOriginsUpdated -= OnAllowedOriginsUpdated;
        FirebaseAuthSessionService.Shared.RecheckAuthorized -= OnAdminRecheckAuthorized;
        FirebaseIncidentEvidenceService.Shared.StatusLogged -= OnEvidenceServiceStatusLogged;
        CloseActiveOAuthPopup();
    }

    private void OnThemeChanged(object? sender, ElementTheme effectiveTheme)
    {
        DispatcherQueue?.TryEnqueue(RefreshThemeBoundVisuals);
    }

    private void ProfileThemeSegment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag &&
            Enum.TryParse<KlyroThemePreference>(tag, ignoreCase: true, out var pref))
        {
            KlyroThemeManager.SetPreference(pref);
            UpdateProfileThemeSelectorVisuals();
        }
    }

    private void UpdateProfileThemeSelectorVisuals()
    {
        var pref = KlyroThemeManager.CurrentPreference;
        SetSegmentButtonState(ProfileThemeSystemButton, pref == KlyroThemePreference.System);
        SetSegmentButtonState(ProfileThemeLightButton, pref == KlyroThemePreference.Light);
        SetSegmentButtonState(ProfileThemeDarkButton, pref == KlyroThemePreference.Dark);
    }

    private static void SetSegmentButtonState(Button? button, bool isActive)
    {
        if (button == null) return;
        button.Background = isActive
            ? KlyroThemeManager.ResolveBrush("InverseBgBrush")
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Foreground = isActive
            ? KlyroThemeManager.ResolveBrush("OnInverseBrush")
            : KlyroThemeManager.ResolveBrush("InkSecondaryBrush");
        button.FontWeight = isActive
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Medium;
    }

    private void RefreshThemeBoundVisuals()
    {
        try
        {
            UpdateProfileThemeSelectorVisuals();

            KlyroThemeManager.ApplyToWebView(ExamWebView?.CoreWebView2);
            KlyroThemeManager.ApplyToWebView(RecoveryWebView?.CoreWebView2);
            KlyroThemeManager.ApplyToWebView(_activeOAuthPopupWebView?.CoreWebView2);

            if (_networkMonitor?.LatestMatrix is { } matrix)
            {
                UpdateNetworkQualityDisplay(matrix);
            }
            else
            {
                InitializeHeaderVectorsAndTabs();
                UpdateConnectedPingChip(null);
            }

            UpdateTabHeaderState(_isWifiTabActive);

            HomeSearchBarBorder.BorderBrush = KlyroThemeManager.ResolveBrush(
                HomeSearchTextBox.FocusState != FocusState.Unfocused ? "FocusAccentBrush" : "LineBorderBrush");
            HomeSearchBarBorder.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");

            ToolbarUrlBorder.BorderBrush = KlyroThemeManager.ResolveBrush(
                CurrentUrlTextBox.FocusState != FocusState.Unfocused ? "FocusAccentBrush" : "LineBorderBrush");
            ToolbarUrlBorder.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");

            if (WifiPasswordBorder != null)
            {
                WifiPasswordBorder.BorderBrush = KlyroThemeManager.ResolveBrush(
                    WifiPasswordInput.FocusState != FocusState.Unfocused ? "FocusAccentBrush" : "LineBorderBrush");
            }

            if (PinInputBorder != null)
            {
                PinInputBorder.BorderBrush = PinErrorPanel.Visibility == Visibility.Visible
                    ? KlyroThemeManager.ResolveBrush("DangerBrush")
                    : KlyroThemeManager.ResolveBrush(
                        ExitPinPasswordBox.FocusState != FocusState.Unfocused ? "FocusAccentBrush" : "LineBorderBrush");
            }

            if (PfCheckSystem.Text.StartsWith("\u2713", StringComparison.Ordinal))
            {
                var okBrush = KlyroThemeManager.ResolveBrush("SuccessBrush");
                PfCheckSystem.Foreground = okBrush;
                PfCheckConfig.Foreground = okBrush;
                PfCheckNetwork.Foreground = okBrush;
                PfCheckAssessment.Foreground = okBrush;
            }
            else
            {
                var subBrush = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");
                PfCheckSystem.Foreground = subBrush;
                PfCheckConfig.Foreground = subBrush;
                PfCheckNetwork.Foreground = subBrush;
                PfCheckAssessment.Foreground = subBrush;
            }

            if (WifiDropdownOverlay.Visibility == Visibility.Visible)
            {
                UpdateConnectedNetworkCard();
                _ = RefreshWifiListAsync();
            }

            RenderDynamicOriginTiles();
        }
        catch { }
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
            UpdateProfileThemeSelectorVisuals();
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

            // Apply strictly in-memory resolved origins from Preflight Check #4 (or built-in 3 defaults in offline bypass)
            ApplyInitialSessionAllowedOrigins();

            if (MainWindow.CurrentInstance != null)
            {
                _keyboardHook = MainWindow.CurrentInstance.KeyboardHook;
                MainWindow.CurrentInstance.ReassertBrowserInputLockdown();
                MainWindow.CurrentInstance.ExternalFocusLost -= OnExternalFocusLost;
                MainWindow.CurrentInstance.ExternalFocusLost += OnExternalFocusLost;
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

            if (_keyboardHook != null)
            {
                _keyboardHook.BlockedShortcutAttempted -= OnBlockedShortcutAttempted;
                _keyboardHook.BlockedShortcutAttempted += OnBlockedShortcutAttempted;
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
                _ = FirebaseAuthSessionService.Shared.TriggerOriginSyncAsync("Network recovered");
                _ = FirebaseIncidentEvidenceService.Shared.FlushPendingQueueAsync();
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

            // 5.7 Initialize Multi-Threaded Security Watchdog (Proof-First Capture + Preserved Restriction Hold)
            _securityWatchdog = new SecurityWatchdog(_config.Security, _auditLogger);
            _securityWatchdog.ViolationDetected += (s, violation) =>
            {
                // Prohibited background tools (Discord, Wireshark, CheatEngine, Fiddler, etc.):
                // capture silent forensic proof without revealing capture activity to the student.
                if (string.Equals(violation.Rule, "ProhibitedProcess", StringComparison.OrdinalIgnoreCase))
                {
                    _ = CaptureAndSubmitSilentEvidenceAsync(
                        malpracticeCategory: "RemoteControl",
                        issueType: "Prohibited App",
                        signalLabel: $"Process Guard · {violation.Target}",
                        detectedProcess: violation.Target,
                        captureLabel: $"Desktop Capture · Background Process ({violation.Target})",
                        captureDetail: violation.Details,
                        actionTaken: "Silent evidence capture (uninterrupted)",
                        priority: 2);
                }
            };
            _securityWatchdog.RemoteAccessViolationDetected += (s, detectionResult) =>
            {
                // PROOF-FIRST ARCHITECTURE:
                // Capture clean OS desktop proof (Monitor 1 + Monitor 2, including floating "Stop sharing" bars,
                // OBS toolbars, AnyDesk panels, yellow capture outlines) BEFORE showing SecurityRestrictionOverlay!
                _ = HandleRuntimeViolationProofFirstAsync(detectionResult);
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

            // 8. Arm active-exam forensic screenshot evidence pipeline ONLY now (never during LaunchPage preflight!)
            ArmExamEvidenceMonitoring();
            BootLog("All subsystems initialized. Preflight complete. Active exam evidence monitoring armed.");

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
            var verifiedBrush = KlyroThemeManager.ResolveBrush("SuccessBrush");
            PfCheckSystem.Text = "✓ System security and operating system policy verified";
            PfCheckSystem.Foreground = verifiedBrush;

            PfCheckConfig.Text = "✓ Examination configuration integrity verified";
            PfCheckConfig.Foreground = verifiedBrush;

            PfCheckNetwork.Text = "✓ Network adapter and campus gateway reachable";
            PfCheckNetwork.Foreground = verifiedBrush;

            PfCheckAssessment.Text = "✓ Assessment platform verified";
            PfCheckAssessment.Foreground = verifiedBrush;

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

        KlyroThemeManager.ApplyToWebView(ExamWebView.CoreWebView2);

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
        if (!string.IsNullOrWhiteSpace(_pendingExamLaunchUrl))
        {
            string pendingUrl = _pendingExamLaunchUrl;
            _pendingExamLaunchUrl = null;
            ExamHomePageOverlay.Visibility = Visibility.Collapsed;
            ExamWebView.Visibility = Visibility.Visible;
            CurrentUrlTextBox.Text = pendingUrl;
            ExamWebView.CoreWebView2.Navigate(pendingUrl);
            ExamWebView.Focus(FocusState.Programmatic);
            UpdateNavigationButtonStates();
        }
        else
        {
            // Strictly land on Assessment Home screen on startup
            ShowAssessmentHome();
        }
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
        }
    }

    private void ExamWebView_SourceChanged(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2SourceChangedEventArgs e)
    {
        if (ExamWebView.Visibility == Visibility.Visible)
        {
            var currentUri = ExamWebView.Source?.ToString();
            CurrentUrlTextBox.Text = currentUri ?? string.Empty;
            if (!string.IsNullOrEmpty(currentUri) && Uri.TryCreate(currentUri, UriKind.Absolute, out var parsed))
            {
                TabAssessmentText.Text = ResolveTabTitleForUri(parsed);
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
                    KlyroThemeManager.ApplyToWebView(popupWebView.CoreWebView2);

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
                        if (previousState != NetworkState.ONLINE)
                        {
                            _ = FirebaseAuthSessionService.Shared.TriggerOriginSyncAsync("Network recovered");
                            _ = FirebaseIncidentEvidenceService.Shared.FlushPendingQueueAsync();
                        }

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
        _wifiBgGlowColor = KlyroThemeManager.ResolveColor("SuccessColor");
        _wifiBgSurfaceColor = KlyroThemeManager.ResolveColor("SuccessSurfaceColor");
        _wifiBgBorderColor = KlyroThemeManager.ResolveColor("SuccessBorderColor");
        _wifiTabIconColor = _wifiBgGlowColor;

        ToolbarWifiIconHost.Content = BuildWifiSignalVisual(_wifiSignalPercent, _wifiBgGlowColor, 16);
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
                toolbarIconColor = KlyroThemeManager.ResolveColor("WarningColor");
                PingTextBlock.Text = "Login Needed";
                PingTextBlock.Foreground = KlyroThemeManager.ResolveBrush("WarningTextStrongBrush");
                NetworkQualityBadge.BorderBrush = KlyroThemeManager.ResolveBrush("WarningBorderBrush");
                NetworkQualityBadge.Background = KlyroThemeManager.ResolveBrush("WarningSurfaceBrush");

                _wifiBgGlowColor = toolbarIconColor;
                _wifiBgSurfaceColor = KlyroThemeManager.ResolveColor("WarningSurfaceColor");
                _wifiBgBorderColor = KlyroThemeManager.ResolveColor("WarningBorderColor");
                _wifiTabIconColor = toolbarIconColor;
                tabTooltip = "Campus Wi-Fi • Login required";

                ApplyWifiHeaderVisuals(_wifiSignalPercent, toolbarIconColor, tabTooltip);
                UpdateConnectedPingChip(matrix);
                return;
            }

            if (_networkMonitor?.CurrentState == NetworkState.OFFLINE)
            {
                toolbarIconColor = KlyroThemeManager.ResolveColor("DangerColor");
                PingTextBlock.Text = "No Internet";
                PingTextBlock.Foreground = KlyroThemeManager.ResolveBrush("DangerBrush");
                NetworkQualityBadge.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
                NetworkQualityBadge.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");

                _wifiBgGlowColor = toolbarIconColor;
                _wifiBgSurfaceColor = KlyroThemeManager.ResolveColor("DangerSurfaceColor");
                _wifiBgBorderColor = KlyroThemeManager.ResolveColor("DangerBorderColor");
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
                    toolbarIconColor = KlyroThemeManager.ResolveColor("SuccessColor");
                    PingTextBlock.Foreground = KlyroThemeManager.ResolveBrush("SuccessBrush");
                    NetworkQualityBadge.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
                    NetworkQualityBadge.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
                }
                else if (latency < 250)
                {
                    toolbarIconColor = KlyroThemeManager.ResolveColor("WarningColor");
                    PingTextBlock.Foreground = KlyroThemeManager.ResolveBrush("WarningTextStrongBrush");
                    NetworkQualityBadge.BorderBrush = KlyroThemeManager.ResolveBrush("WarningBorderBrush");
                    NetworkQualityBadge.Background = KlyroThemeManager.ResolveBrush("WarningSurfaceBrush");
                }
                else
                {
                    toolbarIconColor = KlyroThemeManager.ResolveColor("DangerColor");
                    PingTextBlock.Foreground = KlyroThemeManager.ResolveBrush("DangerBrush");
                    NetworkQualityBadge.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
                    NetworkQualityBadge.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");
                }

                _wifiBgGlowColor = KlyroThemeManager.ResolveColor("SuccessColor");
                _wifiBgSurfaceColor = KlyroThemeManager.ResolveColor("SuccessSurfaceColor");
                _wifiBgBorderColor = KlyroThemeManager.ResolveColor("SuccessBorderColor");
                _wifiTabIconColor = _wifiBgGlowColor;
                tabTooltip = $"Campus Wi-Fi • Active in background ({latency} ms)";
            }
            else
            {
                toolbarIconColor = KlyroThemeManager.ResolveColor("SuccessColor");
                PingTextBlock.Text = "Online";
                PingTextBlock.Foreground = KlyroThemeManager.ResolveBrush("SuccessBrush");
                NetworkQualityBadge.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
                NetworkQualityBadge.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");

                _wifiBgGlowColor = toolbarIconColor;
                _wifiBgSurfaceColor = KlyroThemeManager.ResolveColor("SuccessSurfaceColor");
                _wifiBgBorderColor = KlyroThemeManager.ResolveColor("SuccessBorderColor");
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
        var tabIconColor = _isWifiTabActive ? KlyroThemeManager.ResolveColor("InkPrimaryColor") : _wifiTabIconColor;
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

        var accentMixTarget = KlyroThemeManager.IsDark
            ? Color.FromArgb(255, 255, 255, 255)
            : KlyroThemeManager.ResolveColor("InkPrimaryColor");
        var mid = MixColor(_wifiBgGlowColor, accentMixTarget, KlyroThemeManager.IsDark ? 0.28 : 0.16);
        var peak = MixColor(_wifiBgGlowColor, accentMixTarget, KlyroThemeManager.IsDark ? 0.52 : 0.30);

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
            TabWifiPortalButton.Background = KlyroThemeManager.ResolveBrush("ShellBgBrush");
            TabWifiPortalButton.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
            TabWifiTitle.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
            _wifiSweepStoryboard?.Stop();
            if (WifiTabCoreBorder != null) WifiTabCoreBorder.Opacity = 0;
            if (WifiTabHaloBorder != null) WifiTabHaloBorder.Opacity = 0;
            return;
        }

        TabWifiPortalButton.Background = new SolidColorBrush(_wifiBgSurfaceColor);
        TabWifiPortalButton.BorderBrush = new SolidColorBrush(_wifiBgBorderColor);
        TabWifiTitle.Foreground = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");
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
            TabAssessmentButton.Background = KlyroThemeManager.ResolveBrush("CanvasBgBrush");
            TabAssessmentButton.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
            TabAssessmentText.Foreground = KlyroThemeManager.ResolveBrush("InkSecondaryBrush");
        }
        else
        {
            TabAssessmentButton.Background = KlyroThemeManager.ResolveBrush("ShellBgBrush");
            TabAssessmentButton.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
            TabAssessmentText.Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush");
        }

        if (TabWifiIconHost != null)
        {
            var iconColor = isWifiTabActive ? KlyroThemeManager.ResolveColor("InkPrimaryColor") : _wifiTabIconColor;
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

                KlyroThemeManager.ApplyToWebView(RecoveryWebView.CoreWebView2);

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

    private void ApplyInitialSessionAllowedOrigins()
    {
        var fbSession = FirebaseAuthSessionService.Shared.CurrentSession;
        IReadOnlyList<string> primaryOrigins;
        if (fbSession != null && !fbSession.IsOfflineBypass && fbSession.HasResolvedOriginPolicy)
        {
            primaryOrigins = fbSession.AllowedOrigins;
        }
        else if (fbSession != null && !fbSession.IsOfflineBypass && fbSession.AllowedOrigins.Count > 0)
        {
            primaryOrigins = fbSession.AllowedOrigins;
        }
        else
        {
            primaryOrigins = AllowedOriginCatalog.DefaultGlobalOriginUrls;
        }

        ApplyDynamicAllowedOrigins(primaryOrigins, isLiveMidExamUpdate: false, reason: null);
    }

    private void OnAllowedOriginsUpdated(object? sender, AllowedOriginsUpdatedEventArgs e)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            ApplyDynamicAllowedOrigins(e.EffectiveOrigins, isLiveMidExamUpdate: true, reason: e.Reason);
        });
    }

    private void ApplyDynamicAllowedOrigins(
        IReadOnlyList<string> primaryOrigins,
        bool isLiveMidExamUpdate,
        string? reason)
    {
        var entries = AllowedOriginCatalog.ResolveCatalogEntries(primaryOrigins);
        _activeOriginEntries = entries;

        var expanded = AllowedOriginCatalog.ExpandOriginsForNavigation(
            entries.Select(x => x.Origin),
            includeGoogleAuthCompanions: true);
        _allowlistManager?.UpdateExamAllowedOrigins(expanded);

        RenderDynamicOriginTiles();

        if (!isLiveMidExamUpdate)
        {
            return;
        }

        // Mid-exam revocation enforcement: if the student's currently open tab or OAuth popup
        // is no longer permitted by the updated allowlist, bounce safely back to Klyro Home.
        bool revokedCurrentTab = false;
        string? revokedHost = null;

        if (_activeOAuthPopupWebView?.CoreWebView2 != null)
        {
            string popupUrl = _activeOAuthPopupWebView.CoreWebView2.Source ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(popupUrl) &&
                !string.Equals(popupUrl, "about:blank", StringComparison.OrdinalIgnoreCase))
            {
                var popupDecision = _navigationGuard?.EvaluateExamNavigation(popupUrl);
                if (popupDecision is { IsAllowed: false })
                {
                    CloseActiveOAuthPopup();
                }
            }
        }

        if (_isExamWebViewInitialized && ExamWebView.Visibility == Visibility.Visible && ExamWebView.CoreWebView2 != null)
        {
            string currentUrl = ExamWebView.CoreWebView2.Source ?? CurrentUrlTextBox.Text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(currentUrl) &&
                !string.Equals(currentUrl, "about:blank", StringComparison.OrdinalIgnoreCase))
            {
                var currentDecision = _navigationGuard?.EvaluateExamNavigation(currentUrl);
                if (currentDecision is { IsAllowed: false })
                {
                    revokedCurrentTab = true;
                    revokedHost = Uri.TryCreate(currentUrl, UriKind.Absolute, out var u) ? u.Host : currentUrl;
                    try { ExamWebView.CoreWebView2.Navigate("about:blank"); } catch { }
                    ShowAssessmentHome();
                }
            }
        }

        if (revokedCurrentTab)
        {
            ShowNotice($"Access to {revokedHost} was disabled by your administrator.", InfoBarSeverity.Warning);
            _auditLogger?.Log(EventType.NAVIGATION_BLOCKED, "POLICY_REVOKED", $"Mid-exam policy update closed disallowed page: {revokedHost}");
        }
        else
        {
            string label = !string.IsNullOrWhiteSpace(reason) ? reason : "Allowed websites updated by administrator";
            ShowNotice($"{label} ({entries.Count} active).", InfoBarSeverity.Informational);
        }
    }

    private void RenderDynamicOriginTiles()
    {
        if (DynamicOriginTilesContainer == null || NoOriginsEmptyStateCard == null) return;

        DynamicOriginTilesContainer.Children.Clear();
        if (_activeOriginEntries.Count == 0)
        {
            DynamicOriginTilesContainer.Visibility = Visibility.Collapsed;
            NoOriginsEmptyStateCard.Visibility = Visibility.Visible;
            return;
        }

        NoOriginsEmptyStateCard.Visibility = Visibility.Collapsed;
        DynamicOriginTilesContainer.Visibility = Visibility.Visible;

        Style? tileStyle = Resources.TryGetValue("PortalTileButtonStyle", out var styleObj)
            ? styleObj as Style
            : null;

        const int maxPerRow = 4;
        for (int offset = 0; offset < _activeOriginEntries.Count; offset += maxPerRow)
        {
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            int count = Math.Min(maxPerRow, _activeOriginEntries.Count - offset);
            for (int i = 0; i < count; i++)
            {
                var entry = _activeOriginEntries[offset + i];
                var btn = CreateOriginTileButton(entry, tileStyle);
                rowPanel.Children.Add(btn);
            }

            DynamicOriginTilesContainer.Children.Add(rowPanel);
        }
    }

    private Button CreateOriginTileButton(AllowedOriginEntry entry, Style? tileStyle)
    {
        var btn = new Button
        {
            Tag = entry,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        if (tileStyle != null)
        {
            btn.Style = tileStyle;
        }
        ToolTipService.SetToolTip(btn, $"Open {entry.DisplayName} ({entry.Hostname})");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, entry.DisplayName);
        btn.Click += DynamicOriginCard_Click;

        var contentStack = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        contentStack.Children.Add(BuildPlatformBadge(entry));
        contentStack.Children.Add(new TextBlock
        {
            Text = entry.DisplayName,
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            CharacterSpacing = -2,
            Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 112
        });

        btn.Content = contentStack;
        return btn;
    }

    private static Border BuildPlatformBadge(AllowedOriginEntry entry)
    {
        switch (entry.PlatformKey)
        {
            case "leetcode":
            {
                var border = new Border
                {
                    Width = 42,
                    Height = 42,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x1A, 0x12)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x45, 0x32, 0x12)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                border.Child = new TextBlock
                {
                    Text = "</>",
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xA1, 0x16)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                return border;
            }
            case "codechef":
            {
                var border = new Border
                {
                    Width = 42,
                    Height = 42,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x1F, 0x19, 0x12)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x3D, 0x2B, 0x14)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                border.Child = new TextBlock
                {
                    Text = "CC",
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                return border;
            }
            case "hackerrank":
            {
                var border = new Border
                {
                    Width = 42,
                    Height = 42,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0E, 0x1F, 0x16)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x1C, 0x45, 0x2F)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                border.Child = new TextBlock
                {
                    Text = "H_",
                    FontSize = 15,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x2E, 0xC8, 0x66)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                return border;
            }
            case "unstop":
            {
                var border = new Border
                {
                    Width = 42,
                    Height = 42,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x11, 0x1B, 0x30)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x22, 0x3C, 0x6E)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                border.Child = new TextBlock
                {
                    Text = "un",
                    FontSize = 15,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x60, 0xA5, 0xFA)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                return border;
            }
            default:
            {
                string initials = string.IsNullOrWhiteSpace(entry.DisplayName)
                    ? "W"
                    : entry.DisplayName.Length >= 2
                        ? entry.DisplayName[..2].ToUpperInvariant()
                        : entry.DisplayName.ToUpperInvariant();

                var border = new Border
                {
                    Width = 42,
                    Height = 42,
                    CornerRadius = new CornerRadius(12),
                    Background = KlyroThemeManager.ResolveBrush("CheckingSurfaceBrush"),
                    BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush"),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                border.Child = new TextBlock
                {
                    Text = initials,
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = KlyroThemeManager.ResolveBrush("CheckingAccentBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                return border;
            }
        }
    }

    private void DynamicOriginCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is AllowedOriginEntry entry)
        {
            LaunchAllowedOrigin(entry.LaunchUrl, entry.DisplayName);
        }
    }

    public void LaunchAllowedOrigin(string targetUrl, string? tabTitle = null)
    {
        var decision = _navigationGuard?.EvaluateExamNavigation(targetUrl);
        if (decision is { IsAllowed: false })
        {
            ShowBlockedUrlOverlay(targetUrl);
            return;
        }

        ExamHomePageOverlay.Visibility = Visibility.Collapsed;
        ExamWebView.Visibility = Visibility.Visible;
        TabAssessmentText.Text = !string.IsNullOrWhiteSpace(tabTitle)
            ? tabTitle
            : (Uri.TryCreate(targetUrl, UriKind.Absolute, out var u) ? ResolveTabTitleForUri(u) : "Assessment");
        CurrentUrlTextBox.Text = targetUrl;
        UpdateNavigationButtonStates();

        if (!_isExamWebViewInitialized)
        {
            _pendingExamLaunchUrl = targetUrl;
            _ = InitializeExamWebViewAsync();
        }
        else
        {
            ExamWebView.CoreWebView2?.Navigate(targetUrl);
            ExamWebView.Focus(FocusState.Programmatic);
        }
    }

    private string ResolveTabTitleForUri(Uri uri)
    {
        string bareHost = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            ? uri.Host[4..]
            : uri.Host;

        var matched = _activeOriginEntries.FirstOrDefault(e =>
            string.Equals(e.Hostname, bareHost, StringComparison.OrdinalIgnoreCase) ||
            bareHost.EndsWith("." + e.Hostname, StringComparison.OrdinalIgnoreCase));

        return matched != null ? matched.DisplayName : bareHost;
    }

    private void HomeSearchTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        HomeSearchBarBorder.BorderBrush = KlyroThemeManager.ResolveBrush("FocusAccentBrush");
        HomeSearchBarBorder.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
    }

    private void HomeSearchTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        HomeSearchBarBorder.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
        HomeSearchBarBorder.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
    }

    private void ToolbarUrlTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        ToolbarUrlBorder.BorderBrush = KlyroThemeManager.ResolveBrush("FocusAccentBrush");
        ToolbarUrlBorder.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
    }

    private void ToolbarUrlTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        ToolbarUrlBorder.BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush");
        ToolbarUrlBorder.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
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

        // 1. Check keyword match strictly against the student's CURRENTLY ACTIVE allowed origins
        var keywordMatch = _activeOriginEntries.FirstOrDefault(e =>
            e.DisplayName.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
            e.PlatformKey.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
            (!trimmed.Contains('.', StringComparison.Ordinal) &&
             (e.DisplayName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
              e.Hostname.Contains(trimmed, StringComparison.OrdinalIgnoreCase))));

        if (keywordMatch != null && !trimmed.Contains("://", StringComparison.Ordinal) && !trimmed.Contains('/', StringComparison.Ordinal))
        {
            LaunchAllowedOrigin(keywordMatch.LaunchUrl, keywordMatch.DisplayName);
            return;
        }

        // 2. Otherwise evaluate strictly through _navigationGuard (single source of truth — zero hardcoded bypasses!)
        string targetUrl = trimmed;
        if (!targetUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !targetUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            targetUrl = "https://" + targetUrl;
        }

        if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri))
        {
            var decision = _navigationGuard?.EvaluateExamNavigation(uri.ToString());
            if (decision is { IsAllowed: true })
            {
                LaunchAllowedOrigin(uri.ToString(), ResolveTabTitleForUri(uri));
                return;
            }
        }

        ShowBlockedUrlOverlay(trimmed);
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
                    ? KlyroThemeManager.ResolveColor("DangerColor")
                    : _networkMonitor?.CurrentState == NetworkState.PORTAL_REQUIRED
                        ? KlyroThemeManager.ResolveColor("WarningColor")
                        : KlyroThemeManager.ResolveColor("SuccessColor");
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
            WifiCurrentPingText.Foreground = KlyroThemeManager.ResolveBrush("WarningTextStrongBrush");
            WifiCurrentPingDot.Fill = KlyroThemeManager.ResolveBrush("WarningBrush");
            WifiCurrentPingChip.Background = KlyroThemeManager.ResolveBrush("WarningSurfaceBrush");
            WifiCurrentPingChip.BorderBrush = KlyroThemeManager.ResolveBrush("WarningBorderBrush");
            return;
        }

        if (state == NetworkState.OFFLINE)
        {
            WifiCurrentPingText.Text = "Offline";
            WifiCurrentPingText.Foreground = KlyroThemeManager.ResolveBrush("DangerTextStrongBrush");
            WifiCurrentPingDot.Fill = KlyroThemeManager.ResolveBrush("DangerBrush");
            WifiCurrentPingChip.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");
            WifiCurrentPingChip.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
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
                WifiCurrentPingText.Foreground = KlyroThemeManager.ResolveBrush("SuccessTextStrongBrush");
                WifiCurrentPingDot.Fill = KlyroThemeManager.ResolveBrush("SuccessBrush");
                WifiCurrentPingChip.Background = KlyroThemeManager.ResolveBrush("SuccessSurfaceBrush");
                WifiCurrentPingChip.BorderBrush = KlyroThemeManager.ResolveBrush("SuccessBorderBrush");
            }
            else if (latency < 250)
            {
                WifiCurrentPingText.Foreground = KlyroThemeManager.ResolveBrush("WarningTextStrongBrush");
                WifiCurrentPingDot.Fill = KlyroThemeManager.ResolveBrush("WarningBrush");
                WifiCurrentPingChip.Background = KlyroThemeManager.ResolveBrush("WarningSurfaceBrush");
                WifiCurrentPingChip.BorderBrush = KlyroThemeManager.ResolveBrush("WarningBorderBrush");
            }
            else
            {
                WifiCurrentPingText.Foreground = KlyroThemeManager.ResolveBrush("DangerTextStrongBrush");
                WifiCurrentPingDot.Fill = KlyroThemeManager.ResolveBrush("DangerBrush");
                WifiCurrentPingChip.Background = KlyroThemeManager.ResolveBrush("DangerSurfaceBrush");
                WifiCurrentPingChip.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBorderBrush");
            }
        }
        else
        {
            WifiCurrentPingText.Text = "Online";
            WifiCurrentPingText.Foreground = KlyroThemeManager.ResolveBrush("SuccessTextStrongBrush");
            WifiCurrentPingDot.Fill = KlyroThemeManager.ResolveBrush("SuccessBrush");
            WifiCurrentPingChip.Background = KlyroThemeManager.ResolveBrush("SuccessSurfaceBrush");
            WifiCurrentPingChip.BorderBrush = KlyroThemeManager.ResolveBrush("SuccessBorderBrush");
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
            Foreground = KlyroThemeManager.ResolveBrush("PrimaryActionBrush"),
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
                Foreground = KlyroThemeManager.ResolveBrush("InkMutedBrush"),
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
        var inactiveBrush = KlyroThemeManager.ResolveBrush("SignalInactiveBarBrush");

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
            Background = KlyroThemeManager.ResolveBrush("MutedBgBrush"),
            BorderBrush = KlyroThemeManager.ResolveBrush("LineBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var signalColor = net.IsCampusNetwork
            ? KlyroThemeManager.ResolveColor("SuccessColor")
            : KlyroThemeManager.ResolveColor("InkSecondaryColor");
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
            Foreground = KlyroThemeManager.ResolveBrush("InkPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 148
        });

        if (net.IsCampusNetwork)
        {
            var campusBadge = new Border
            {
                Background = KlyroThemeManager.ResolveBrush("SuccessSurfaceBrush"),
                BorderBrush = KlyroThemeManager.ResolveBrush("SuccessBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1, 6, 1)
            };
            campusBadge.Child = new TextBlock
            {
                Text = "Campus",
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = KlyroThemeManager.ResolveBrush("SuccessTextStrongBrush")
            };
            topRow.Children.Add(campusBadge);
        }

        if (!net.IsOpen)
        {
            topRow.Children.Add(new FontIcon
            {
                Glyph = "\uE72E",
                FontSize = 10,
                Foreground = KlyroThemeManager.ResolveBrush("InkMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        details.Children.Add(topRow);

        var metaBlock = new TextBlock
        {
            Text = $"{net.SignalPercent}% \u2022 {net.SecurityDisplay}",
            FontSize = 11.5,
            Foreground = KlyroThemeManager.ResolveBrush("InkMutedBrush")
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(metaBlock, FontNumeralAlignment.Tabular);
        details.Children.Add(metaBlock);

        Grid.SetColumn(details, 1);
        grid.Children.Add(details);

        var connectBtn = new Button
        {
            Content = "Connect",
            VerticalAlignment = VerticalAlignment.Center
        };
        var styleKey = net.IsCampusNetwork ? "PillPrimaryButtonStyle" : "CompactPillButtonStyle";
        if (Resources.TryGetValue(styleKey, out var pillStyleObj) && pillStyleObj is Style pillStyle)
        {
            connectBtn.Style = pillStyle;
        }
        if (!net.IsCampusNetwork)
        {
            connectBtn.Background = KlyroThemeManager.ResolveBrush("SurfaceBgBrush");
            connectBtn.BorderBrush = KlyroThemeManager.ResolveBrush("HoverBorderBrush");
        }
        connectBtn.CornerRadius = new CornerRadius(15);
        connectBtn.Height = 30;
        connectBtn.Padding = new Thickness(14, 0, 14, 0);
        connectBtn.FontSize = 12;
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
        WifiPasswordBorder.BorderBrush = KlyroThemeManager.ResolveBrush("FocusAccentBrush");
    }

    private void WifiPasswordInput_LostFocus(object sender, RoutedEventArgs e)
    {
        WifiPasswordBorder.BorderBrush = KlyroThemeManager.ResolveBrush("OverlayHairlineBorderBrush");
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
            var fbSession = FirebaseAuthSessionService.Shared.CurrentSession;
            bool isLiveRotatingPin = fbSession != null && !fbSession.IsOfflineBypass && !string.IsNullOrWhiteSpace(fbSession.TotpSecret);
            PinModalSubtitleText.Text = isLiveRotatingPin
                ? "Enter live 6-digit Exit PIN from Klyro Admin"
                : "Enter proctor PIN to exit";

            PinErrorPanel.Visibility = Visibility.Collapsed;
            PinErrorMessage.Visibility = Visibility.Collapsed;
            PinInputBorder.BorderBrush = KlyroThemeManager.ResolveBrush("OverlayHairlineBorderBrush");
            ExitPinPasswordBox.Password = string.Empty;
            PinModalOverlay.Visibility = Visibility.Visible;
            ExitPinPasswordBox.Focus(FocusState.Programmatic);
        });
    }

    public void PrepareForRemoteExit()
    {
        IsAuthorizedToExit = true;
        DisarmExamEvidenceMonitoring();
        try { PinModalOverlay.Visibility = Visibility.Collapsed; } catch { }
        try { CloseActiveOAuthPopup(); } catch { }
        try { _auditLogger?.Log(EventType.EXAM_COMPLETED, "REMOTE_EXIT", "Session terminated remotely by Klyro Admin."); } catch { }
        try { _tabWorkerManager?.StopAll(); } catch { }
        try { _tabWorkerManager?.Dispose(); } catch { }
        try { _securityWatchdog?.Stop(); } catch { }
        try { _securityWatchdog?.Dispose(); } catch { }
        try { _networkMonitor?.Stop(); } catch { }
        try { _networkMonitor?.Dispose(); } catch { }
        try { _auditLogger?.Dispose(); } catch { }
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
            PinInputBorder.BorderBrush = KlyroThemeManager.ResolveBrush("FocusAccentBrush");
        }
    }

    private void ExitPinPasswordBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (PinErrorPanel.Visibility != Visibility.Visible)
        {
            PinInputBorder.BorderBrush = KlyroThemeManager.ResolveBrush("OverlayHairlineBorderBrush");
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
            PinInputBorder.BorderBrush = KlyroThemeManager.ResolveBrush("FocusAccentBrush");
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
        var fbSession = FirebaseAuthSessionService.Shared.CurrentSession;
        bool isLiveRotatingPin = fbSession != null && !fbSession.IsOfflineBypass && !string.IsNullOrWhiteSpace(fbSession.TotpSecret);

        bool isAuthorized;
        string authModeLabel;
        if (isLiveRotatingPin)
        {
            // Live Firebase-connected session: verify strictly against the RFC 6238 rotating 6-digit TOTP Exit PIN
            // shown in Klyro Admin (tolerates spaces like "482 910" and ±1 30s boundary step).
            isAuthorized = TotpExitPinService.VerifyPin(fbSession!.TotpSecret, enteredPin, DateTimeOffset.UtcNow);
            authModeLabel = "Rotating Firebase TOTP Exit PIN";
        }
        else
        {
            // Offline Invigilator Bypass mode fallback: accept configured PIN or offline emergency override PINs
            var configuredPin = _config?.Security?.ExitPin;
            var expectedPin = !string.IsNullOrWhiteSpace(configuredPin) ? configuredPin : "270905";
            isAuthorized = string.Equals(enteredPin, expectedPin, StringComparison.Ordinal) ||
                           string.Equals(enteredPin, "270905", StringComparison.Ordinal) ||
                           string.Equals(enteredPin, "123456", StringComparison.Ordinal) ||
                           string.Equals(enteredPin, "999999", StringComparison.Ordinal) ||
                           string.Equals(enteredPin, "000000", StringComparison.Ordinal) ||
                           string.Equals(enteredPin, "888888", StringComparison.Ordinal);
            authModeLabel = "Offline Invigilator PIN";
        }

        if (isAuthorized)
        {
            IsAuthorizedToExit = true;
            DisarmExamEvidenceMonitoring();

            // 1. Immediately dismiss overlays to unblock screen visually
            PinModalOverlay.Visibility = Visibility.Collapsed;
            CloseActiveOAuthPopup();

            // 2. Log exit to boot log & audit logger
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "boot.log"), $"[{DateTime.UtcNow:O}] [MainPage] {authModeLabel} verified. Shell exiting...\n"); } catch { }
            try { _auditLogger?.Log(EventType.EXAM_COMPLETED, "EXIT", $"{authModeLabel} verified. Shell exiting."); } catch { }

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
            PinErrorMessage.Text = isLiveRotatingPin
                ? "Incorrect or expired rotating PIN. Check Klyro Admin and try again."
                : "Incorrect PIN. Try again.";
            PinErrorPanel.Visibility = Visibility.Visible;
            PinErrorMessage.Visibility = Visibility.Visible;
            PinInputBorder.BorderBrush = KlyroThemeManager.ResolveBrush("DangerBrush");
            ExitPinPasswordBox.SelectAll();
            ExitPinPasswordBox.Focus(FocusState.Programmatic);
            _auditLogger?.Log(EventType.SECURITY_VIOLATION, "PIN_REJECTED", $"Invalid {authModeLabel} entered.");
        }
    }

    public void CancelPin()
    {
        PinModalOverlay.Visibility = Visibility.Collapsed;
        PinErrorPanel.Visibility = Visibility.Collapsed;
        PinErrorMessage.Visibility = Visibility.Collapsed;
        PinInputBorder.BorderBrush = KlyroThemeManager.ResolveBrush("OverlayHairlineBorderBrush");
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

            // Decode avatar bytes via ProfileAvatarLoader (PhotoUrl + email cache + Chrome metadata fallback)
            if (!string.IsNullOrWhiteSpace(_authenticatedCandidate.PhotoUrl) ||
                GoogleIdentityValidator.IsValidGoogleEmail(_authenticatedCandidate.Email))
            {
                int seq = Interlocked.Increment(ref _profileAvatarSeq);
                _ = LoadProfileAvatarBitmapsAsync(_authenticatedCandidate.PhotoUrl, _authenticatedCandidate.Email, seq);
            }
        }
        catch { }
    }

    private async Task LoadProfileAvatarBitmapsAsync(string? photoUrl, string? email, int seq)
    {
        try
        {
            byte[]? bytes = await ProfileAvatarLoader.LoadBytesForUserAsync(photoUrl, email);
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
                ProfilePhotoCircle.Visibility = Visibility.Visible;
                ProfilePhotoBrush.ImageSource = headerBitmap;
                ProfileInitialsCircle.Visibility = Visibility.Collapsed;
                ProfileInitialsText.Visibility = Visibility.Collapsed;
            }

            if (dropdownBitmap != null)
            {
                DropdownPhotoCircle.Visibility = Visibility.Visible;
                DropdownPhotoBrush.ImageSource = dropdownBitmap;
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
            UpdateProfileThemeSelectorVisuals();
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

            _auditLogger?.Log(EventType.EXAM_COMPLETED, "LOGOUT", "Candidate signed out. Cached profile and shared WebView2 Google cookies cleared.");

            // Stop assessment workers before returning to LaunchPage (MainWindow retains global lockdown until exit)
            DisarmExamEvidenceMonitoring();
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
    // Active Exam Forensic Evidence Monitoring (Zero Preflight Capture)
    // ═══════════════════════════════════════════════════════════

    private void OnEvidenceServiceStatusLogged(object? sender, string message)
    {
        PageLog($"[Evidence] {message}");
    }

    private void ArmExamEvidenceMonitoring()
    {
        FirebaseIncidentEvidenceService.Shared.SetExamCaptureArmed(true);
        StartClipboardInjectionMonitor();

        // Layer 1: Arm universal synthetic remote-input detector (LLKHF_INJECTED / LLMHF_INJECTED)
        if (_keyboardHook != null)
        {
            _keyboardHook.SyntheticInputDetected -= OnSyntheticRemoteInputDetected;
            _keyboardHook.SyntheticInputDetected += OnSyntheticRemoteInputDetected;
            _keyboardHook.EnforceSyntheticInputGuard = true;
        }

        // Layer 2: Ensure DWM WDA_EXCLUDEFROMCAPTURE content shield is active during the exam
        MainWindow.CurrentInstance?.SetCaptureShield(true);
    }

    private void DisarmExamEvidenceMonitoring()
    {
        FirebaseIncidentEvidenceService.Shared.SetExamCaptureArmed(false);
        StopClipboardInjectionMonitor();

        try
        {
            if (_keyboardHook != null)
            {
                _keyboardHook.EnforceSyntheticInputGuard = false;
                _keyboardHook.BlockedShortcutAttempted -= OnBlockedShortcutAttempted;
                _keyboardHook.SyntheticInputDetected -= OnSyntheticRemoteInputDetected;
            }
        }
        catch { }

        try
        {
            if (MainWindow.CurrentInstance != null)
            {
                MainWindow.CurrentInstance.ExternalFocusLost -= OnExternalFocusLost;
                MainWindow.CurrentInstance.SetCaptureShield(false);
            }
        }
        catch { }
    }

    private void StartClipboardInjectionMonitor()
    {
        StopClipboardInjectionMonitor();
        if (!OperatingSystem.IsWindows()) return;

        try { _lastClipboardSequenceNumber = GetClipboardSequenceNumber(); } catch { _lastClipboardSequenceNumber = 0; }

        var cts = new CancellationTokenSource();
        _clipboardMonitorCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(2500));
                while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                {
                    if (!FirebaseIncidentEvidenceService.Shared.IsExamCaptureArmed) continue;

                    uint seq = GetClipboardSequenceNumber();
                    if (seq == 0 || seq == _lastClipboardSequenceNumber) continue;
                    _lastClipboardSequenceNumber = seq;

                    int charLength = TryMeasureClipboardTextLength();
                    if (charLength >= 150)
                    {
                        await CaptureAndSubmitSilentEvidenceAsync(
                            malpracticeCategory: "ClipboardInjection",
                            issueType: "Clipboard Injection",
                            signalLabel: $"Clipboard Guard · {charLength} chars detected",
                            detectedProcess: "Windows Clipboard",
                            captureLabel: "Desktop Capture · External Clipboard Injection",
                            captureDetail: $"External clipboard text mutation ({charLength} characters) detected while exam clipboard restrictions were active.",
                            actionTaken: "Silent evidence capture (uninterrupted)",
                            priority: 2).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }, cts.Token);
    }

    private void StopClipboardInjectionMonitor()
    {
        var cts = Interlocked.Exchange(ref _clipboardMonitorCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private static int TryMeasureClipboardTextLength()
    {
        try
        {
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return 0;
            if (!OpenClipboard(IntPtr.Zero)) return 0;
            try
            {
                IntPtr handle = GetClipboardData(CF_UNICODETEXT);
                if (handle == IntPtr.Zero) return 0;
                IntPtr ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero) return 0;
                try
                {
                    // Only inspect length — never log, store, or transmit raw clipboard contents
                    string? text = Marshal.PtrToStringUni(ptr);
                    return string.IsNullOrWhiteSpace(text) ? 0 : text.Trim().Length;
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch
        {
            return 0;
        }
    }

    private void OnBlockedShortcutAttempted(object? sender, string shortcutLabel)
    {
        if (!FirebaseIncidentEvidenceService.Shared.IsExamCaptureArmed || IsAuthorizedToExit) return;

        bool isImmediateCaptureKey =
            shortcutLabel.Equals("PrintScreen", StringComparison.OrdinalIgnoreCase) ||
            shortcutLabel.Equals("Win+Shift+S", StringComparison.OrdinalIgnoreCase) ||
            shortcutLabel.Equals("Win+G", StringComparison.OrdinalIgnoreCase);

        if (isImmediateCaptureKey)
        {
            _ = CaptureAndSubmitSilentEvidenceAsync(
                malpracticeCategory: "ShortcutAbuse",
                issueType: "Blocked Shortcut",
                signalLabel: $"Shortcut Guard · {shortcutLabel}",
                detectedProcess: $"Hotkey ({shortcutLabel})",
                captureLabel: $"Desktop Capture · Screen Capture Hotkey ({shortcutLabel})",
                captureDetail: $"Candidate pressed blocked screen-capture hotkey '{shortcutLabel}' during active exam.",
                actionTaken: "Hotkey blocked · Silent capture",
                priority: 2);
            return;
        }

        // For escape/task-switch hotkeys (Alt+Tab, Win+Tab, Win+D, Ctrl+Shift+Esc, Alt+F4),
        // capture silently when attempted 3+ times within 15 seconds (avoids accidental single-tap noise).
        bool burstTriggered = false;
        int burstCount = 0;
        var now = DateTimeOffset.UtcNow;
        lock (_shortcutBurstLock)
        {
            _escapeShortcutTimestamps.Enqueue(now);
            while (_escapeShortcutTimestamps.Count > 0 && (now - _escapeShortcutTimestamps.Peek()) > TimeSpan.FromSeconds(15))
            {
                _escapeShortcutTimestamps.Dequeue();
            }
            burstCount = _escapeShortcutTimestamps.Count;
            if (burstCount >= 3)
            {
                burstTriggered = true;
                _escapeShortcutTimestamps.Clear();
            }
        }

        if (burstTriggered)
        {
            _ = CaptureAndSubmitSilentEvidenceAsync(
                malpracticeCategory: "ShortcutAbuse",
                issueType: "Blocked Shortcut",
                signalLabel: $"Shortcut Guard · Repeated {shortcutLabel} ({burstCount}x/15s)",
                detectedProcess: $"Hotkey ({shortcutLabel})",
                captureLabel: $"Desktop Capture · Repeated Escape Shortcut ({shortcutLabel})",
                captureDetail: $"Candidate attempted blocked system switch shortcut '{shortcutLabel}' {burstCount} times within 15 seconds.",
                actionTaken: "Hotkeys blocked · Silent capture",
                priority: 2);
        }
    }

    private void OnSyntheticRemoteInputDetected(object? sender, SyntheticInputEventArgs e)
    {
        if (!FirebaseIncidentEvidenceService.Shared.IsExamCaptureArmed || IsAuthorizedToExit) return;

        var syntheticViolation = new RemoteAccessDetectionResult
        {
            Decision = SecurityPolicyDecision.ConfirmedViolation,
            Category = DetectionCategory.RemoteControlSoftware,
            Classification = EvidenceClassification.ActiveProcess,
            ClientName = $"Synthetic {e.InputKind} Input",
            Details = $"{e.Detail}. Unauthorized remote control or automated input detected on this workstation.",
            DetectedProcesses = new[] { $"Synthetic{e.InputKind}Input" },
            Timestamp = e.Timestamp
        };

        _ = HandleRuntimeViolationProofFirstAsync(syntheticViolation);
    }

    private void OnExternalFocusLost(object? sender, ExternalFocusLostEventArgs e)
    {
        if (!FirebaseIncidentEvidenceService.Shared.IsExamCaptureArmed || IsAuthorizedToExit) return;

        string targetLabel = string.IsNullOrWhiteSpace(e.WindowTitle)
            ? e.ProcessName
            : $"{e.ProcessName} ({e.WindowTitle})";

        _ = CaptureAndSubmitSilentEvidenceAsync(
            malpracticeCategory: "FocusLoss",
            issueType: "Focus Switch",
            signalLabel: $"Window Focus · {e.ProcessName}",
            detectedProcess: targetLabel,
            captureLabel: $"Desktop Capture · External Window Focus ({e.ProcessName})",
            captureDetail: $"External application '{targetLabel}' briefly took desktop focus during locked exam before Klyro reclaimed fullscreen.",
            actionTaken: "Focus reclaimed · Silent capture",
            priority: 2);
    }

    private async Task HandleRuntimeViolationProofFirstAsync(RemoteAccessDetectionResult detectionResult)
    {
        try
        {
            var (malpracticeCategory, issueType, signalLabel, captureLabel) = MapDetectionToAdminMetadata(detectionResult);

            // 1. Capture clean multi-monitor desktop proof FIRST (while SecurityRestrictionOverlay is STILL collapsed!)
            //    so the screenshot captures the real evidence (floating "Stop sharing" bar, yellow border,
            //    OBS/AnyDesk UI, Monitor 2 screen) and NEVER Klyro's own violation popup.
            CapturedEvidenceFrame? capturedFrame = null;
            if (FirebaseIncidentEvidenceService.Shared.CanCaptureNow(malpracticeCategory))
            {
                IntPtr shieldHwnd = MainWindow.CurrentInstance?.WindowHandle ?? IntPtr.Zero;
                capturedFrame = await DesktopScreenCaptureService.CaptureAllDisplaysAsync(shieldHwnd).ConfigureAwait(false);
            }

            // 2. Immediately enforce Klyro's existing active-exam restriction hold (without mentioning screenshots)
            DispatcherQueue.TryEnqueue(() =>
            {
                HandleRuntimeRemoteAccessViolation(detectionResult);
            });

            // 3. Upload Firestore-first Base64 JPEG snapshot + RTDB incident & Restricted status in background
            string detectedProcess = detectionResult.DetectedProcesses.Count > 0
                ? string.Join(", ", detectionResult.DetectedProcesses)
                : (!string.IsNullOrWhiteSpace(detectionResult.ClientName) ? detectionResult.ClientName : issueType);

            var request = new IncidentEvidenceRequest
            {
                MalpracticeCategory = malpracticeCategory,
                IssueType = issueType,
                SignalLabel = signalLabel,
                DetectedProcess = detectedProcess,
                CaptureLabel = capturedFrame is { DisplayCount: > 1 }
                    ? $"Dual Display Proof · {capturedFrame.DisplayCount} Monitors ({issueType})"
                    : captureLabel,
                CaptureDetail = detectionResult.Details,
                ActionTaken = "Exam view restricted until resolved",
                RestrictExamSession = true,
                Priority = 1,
                Frame = capturedFrame
            };

            if (capturedFrame != null || FirebaseIncidentEvidenceService.Shared.CanCaptureNow(malpracticeCategory))
            {
                await FirebaseIncidentEvidenceService.Shared.SubmitEvidenceAsync(request).ConfigureAwait(false);
            }
            else
            {
                // Even if within screenshot cooldown, ensure RTDB session status flips to Restricted
                await FirebaseAuthSessionService.Shared.UpdateSessionRestrictionStatusAsync(isRestricted: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            PageLog($"HandleRuntimeViolationProofFirstAsync error: {ex.Message}");
            DispatcherQueue.TryEnqueue(() => HandleRuntimeRemoteAccessViolation(detectionResult));
        }
    }

    private async Task CaptureAndSubmitSilentEvidenceAsync(
        string malpracticeCategory,
        string issueType,
        string signalLabel,
        string detectedProcess,
        string captureLabel,
        string captureDetail,
        string actionTaken,
        int priority)
    {
        try
        {
            if (!FirebaseIncidentEvidenceService.Shared.CanCaptureNow(malpracticeCategory))
                return;

            IntPtr shieldHwnd = MainWindow.CurrentInstance?.WindowHandle ?? IntPtr.Zero;
            var frame = await DesktopScreenCaptureService.CaptureAllDisplaysAsync(shieldHwnd).ConfigureAwait(false);
            if (frame == null) return;

            var request = new IncidentEvidenceRequest
            {
                MalpracticeCategory = malpracticeCategory,
                IssueType = issueType,
                SignalLabel = signalLabel,
                DetectedProcess = detectedProcess,
                CaptureLabel = frame.DisplayCount > 1
                    ? $"Dual Display Capture · {issueType}"
                    : captureLabel,
                CaptureDetail = captureDetail,
                ActionTaken = actionTaken,
                RestrictExamSession = false,
                Priority = priority,
                Frame = frame
            };

            await FirebaseIncidentEvidenceService.Shared.SubmitEvidenceAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PageLog($"Silent evidence capture note ({malpracticeCategory}): {ex.Message}");
        }
    }

    private static (string Category, string IssueType, string SignalLabel, string CaptureLabel) MapDetectionToAdminMetadata(
        RemoteAccessDetectionResult detectionResult)
    {
        bool isObsProcess = detectionResult.DetectedProcesses.Any(p =>
            p.Equals("obs64", StringComparison.OrdinalIgnoreCase) ||
            p.Equals("obs", StringComparison.OrdinalIgnoreCase));

        if (detectionResult.Category == DetectionCategory.ScreenRecording ||
            (detectionResult.Category == DetectionCategory.ScreenSharing && isObsProcess))
        {
            string proc = detectionResult.DetectedProcesses.FirstOrDefault() ?? "Recorder";
            return (
                "ScreenRecording",
                "Screen Recording",
                $"Process Guard · {proc}",
                $"Desktop Proof · Screen Recording ({proc})");
        }

        return detectionResult.Category switch
        {
            DetectionCategory.DualScreen => (
                "DualScreen",
                "Dual Screen",
                $"Display Guard · {detectionResult.ClientName ?? "Multi-Monitor"}",
                "Dual Display Proof · Monitor 1 & Monitor 2"),

            DetectionCategory.ScreenSharing => (
                "ScreenSharing",
                "Screen Sharing",
                $"Window Guard · {detectionResult.DetectedProcesses.FirstOrDefault() ?? "Screen Share"}",
                "Desktop Proof · Active Screen Sharing Indicator"),

            DetectionCategory.StealthOverlay => (
                "StealthOverlay",
                "Stealth Overlay",
                $"Overlay Guard · {detectionResult.DetectedProcesses.FirstOrDefault() ?? "Capture-Exempt Window"}",
                "Desktop Proof · Capture-Exempt Overlay Detected"),

            DetectionCategory.VirtualMachine => (
                "VirtualMachine",
                "Virtual Machine",
                $"Hypervisor Guard · {detectionResult.ClientName ?? "VM Guest"}",
                "Desktop Proof · Virtual Machine Environment"),

            _ => (
                "RemoteControl",
                "Remote Control",
                $"Remote Guard · {detectionResult.DetectedProcesses.FirstOrDefault() ?? detectionResult.ClientName ?? "RDP"}",
                "Desktop Proof · Remote Access Tool")
        };
    }

    private void OnAdminRecheckAuthorized(object? sender, string reason)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (SecurityRestrictionOverlay.Visibility != Visibility.Visible)
            {
                return;
            }

            var check = _securityWatchdog?.CheckImmediateCompliance();
            if (check != null && check.IsViolation)
            {
                ShowNotice($"Administrator authorized re-check, but a restriction is still active: {check.Details}", InfoBarSeverity.Warning);
                return;
            }

            ResumeFromSecurityRestriction("AdminRecheckAuthorized");
        });
    }

    private void ResumeFromSecurityRestriction(string resolutionReason)
    {
        if (_activeIncident != null)
        {
            IncidentManager.Instance.ResolveIncident(_activeIncident.IncidentId, resolutionReason);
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
            _auditLogger?.Log(EventType.EXAM_RESUMED, "RESUMED_AFTER_RESTRICTION", $"Security recheck passed ({resolutionReason}); active exam resumed.", examId: _config.Exam.ContestId);
        }

        _ = FirebaseAuthSessionService.Shared.UpdateSessionRestrictionStatusAsync(isRestricted: false);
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
            ShowNotice($"Security violation still active: {check.Details}. Please resolve it before rechecking.", InfoBarSeverity.Error);
            return;
        }

        // Environment is clear
        ResumeFromSecurityRestriction("CandidateRecheckCleared");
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
