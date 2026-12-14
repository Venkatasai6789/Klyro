using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Browser;
using Klyro.Core.Configuration;

namespace Klyro.Core.Authentication;

public sealed class RemoteExitCommandEventArgs : EventArgs
{
    public string CommandId { get; init; } = string.Empty;
    public string Reason { get; init; } = "Ended remotely by examination administrator";
    public string IssuedBy { get; init; } = string.Empty;
    public long IssuedAtMs { get; init; }
    public int DelaySeconds { get; init; } = 5;
}

/// <summary>
/// Manages Firebase Auth session tokens (encrypted with Windows DPAPI), strict RTDB student
/// pre-enrollment verification, silent background token refresh (capped at 180 minutes / 3 hours),
/// live RTDB session/student presence sync, real-time SSE remote exit listener, and immediate teardown on browser exit.
/// </summary>
public sealed class FirebaseAuthSessionService : IDisposable
{
    public static FirebaseAuthSessionService Shared { get; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly HttpClient _sseHttp;
    private readonly string _tokenStoragePath;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly SemaphoreSlim _originSyncLock = new(1, 1);
    private readonly HashSet<string> _handledCommandIds = new(StringComparer.Ordinal);

    private FirebaseOptions _options = new();
    private FirebaseAuthSession? _currentSession;
    private CancellationTokenSource? _refreshLoopCts;
    private CancellationTokenSource? _commandLoopCts;
    private int _isShuttingDown;
    private int _remoteExitTriggered;

    public event EventHandler<string>? StatusLogged;
    public event EventHandler? SessionMaxDurationReached;
    public event EventHandler<RemoteExitCommandEventArgs>? RemoteExitRequested;
    public event EventHandler<AllowedOriginsUpdatedEventArgs>? AllowedOriginsUpdated;
    public event EventHandler<string>? RecheckAuthorized;

    public FirebaseAuthSession? CurrentSession
    {
        get
        {
            lock (_stateLock) return _currentSession;
        }
    }

    public FirebaseOptions Options
    {
        get
        {
            lock (_stateLock) return _options;
        }
    }

    public FirebaseAuthSessionService(string? customDirectory = null)
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        _sseHttp = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        var baseDir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Klyro");
        try { Directory.CreateDirectory(baseDir); } catch { }

        _tokenStoragePath = Path.Combine(baseDir, "auth_session.dat");
    }

    public void Configure(FirebaseOptions? options)
    {
        if (options == null) return;
        lock (_stateLock)
        {
            _options = options;
        }
    }

    /// <summary>
    /// Builds the same-origin Firebase Hosting desktop-auth URL for single-step Google + Firebase sign-in.
    /// </summary>
    public string BuildDesktopAuthUrl(bool forceAccountSwitch, string? loginHint = null)
    {
        var opts = Options;
        var baseUrl = string.IsNullOrWhiteSpace(opts.DesktopAuthUrl)
            ? $"https://{opts.AuthDomain}/desktop-auth.html"
            : opts.DesktopAuthUrl.Trim();

        var queryParts = new List<string>
        {
            $"run={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"
        };
        if (forceAccountSwitch)
        {
            queryParts.Add("switch=1");
        }
        else if (!string.IsNullOrWhiteSpace(loginHint))
        {
            queryParts.Add($"login_hint={Uri.EscapeDataString(loginHint.Trim())}");
        }

        string sep = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{baseUrl}{sep}{string.Join("&", queryParts)}";
    }

    /// <summary>
    /// Verifies strictly against Firebase RTDB (/students/{emailKey}) that Super Admin has
    /// pre-enrolled this student under an assigned faculty coordinator.
    /// </summary>
    public async Task<StudentEnrollmentResult> VerifyStudentEnrollmentAsync(
        string email,
        string idToken,
        CancellationToken cancellationToken = default)
    {
        var opts = Options;
        var cleanEmail = FirebaseEmailKeyHelper.NormalizeEmail(email);
        if (string.IsNullOrWhiteSpace(cleanEmail) || string.IsNullOrWhiteSpace(idToken))
        {
            return StudentEnrollmentResult.NotEnrolled("Missing verified identity token.");
        }

        var emailKey = FirebaseEmailKeyHelper.ToEmailKey(cleanEmail);
        var dbBase = opts.DatabaseUrl.TrimEnd('/');
        var url = $"{dbBase}/students/{Uri.EscapeDataString(emailKey)}.json?auth={Uri.EscapeDataString(idToken)}";

        try
        {
            using var resp = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
            {
                Log($"Enrollment check denied by RTDB rules for {cleanEmail} (HTTP {(int)resp.StatusCode}).");
                return StudentEnrollmentResult.NotEnrolled("This account does not have permission to access Klyro.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                Log($"Enrollment check HTTP {(int)resp.StatusCode} for {cleanEmail}.");
                return StudentEnrollmentResult.NetworkFailure("Unable to verify exam roster with Firebase right now.");
            }

            if (string.IsNullOrWhiteSpace(body) || body.Trim() == "null")
            {
                Log($"Strict pre-enrollment gate blocked {cleanEmail}: no record at /students/{emailKey}.");
                return StudentEnrollmentResult.NotEnrolled(
                    "This Google account is not enrolled in an active exam roster.");
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return StudentEnrollmentResult.NotEnrolled(
                    "This Google account is not enrolled in an active exam roster.");
            }

            string recordEmail = root.TryGetProperty("email", out var emEl) && emEl.ValueKind == JsonValueKind.String
                ? FirebaseEmailKeyHelper.NormalizeEmail(emEl.GetString())
                : string.Empty;

            if (!string.IsNullOrWhiteSpace(recordEmail) &&
                !string.Equals(recordEmail, cleanEmail, StringComparison.OrdinalIgnoreCase))
            {
                Log($"Strict pre-enrollment gate blocked {cleanEmail}: roster record email mismatch ('{recordEmail}').");
                return StudentEnrollmentResult.NotEnrolled(
                    "This Google account is not enrolled in an active exam roster.");
            }

            string facultyEmail = root.TryGetProperty("facultyEmail", out var facEl) && facEl.ValueKind == JsonValueKind.String
                ? FirebaseEmailKeyHelper.NormalizeEmail(facEl.GetString())
                : string.Empty;

            if (string.IsNullOrWhiteSpace(facultyEmail))
            {
                Log($"Strict pre-enrollment gate blocked {cleanEmail}: student is not assigned to a faculty coordinator.");
                return StudentEnrollmentResult.NotEnrolled(
                    "Your account has not been assigned to a faculty coordinator yet.");
            }

            string studentName = root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? (nameEl.GetString() ?? string.Empty).Trim()
                : string.Empty;

            string studentId = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? (idEl.GetString() ?? emailKey).Trim()
                : emailKey;

            // Best-effort fetch of assigned faculty name + effective allowed origin websites (global defaults + faculty custom)
            string facultyName = facultyEmail;
            var allowedOrigins = new List<string>();
            try
            {
                var facKey = FirebaseEmailKeyHelper.ToEmailKey(facultyEmail);
                var facNameUrl = $"{dbBase}/faculty/{Uri.EscapeDataString(facKey)}/name.json?auth={Uri.EscapeDataString(idToken)}";
                using var nameResp = await _http.GetAsync(facNameUrl, cancellationToken).ConfigureAwait(false);
                if (nameResp.IsSuccessStatusCode)
                {
                    var nameJson = (await nameResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)).Trim();
                    if (!string.IsNullOrWhiteSpace(nameJson) && nameJson != "null")
                    {
                        facultyName = JsonSerializer.Deserialize<string>(nameJson) ?? facultyEmail;
                    }
                }

                var policySnap = await FetchEffectiveOriginsFromRtdbCoreAsync(facultyEmail, idToken, cancellationToken).ConfigureAwait(false);
                if (policySnap != null)
                {
                    allowedOrigins.AddRange(policySnap.EffectiveOrigins);
                }
            }
            catch (Exception ex)
            {
                Log($"Non-fatal faculty metadata lookup note: {ex.Message}");
            }

            Log($"Enrollment verified for {cleanEmail} under faculty {facultyName} ({facultyEmail}), {allowedOrigins.Count} allowed origins.");
            return new StudentEnrollmentResult
            {
                IsEnrolled = true,
                StudentId = studentId,
                StudentName = studentName,
                FacultyEmail = facultyEmail,
                FacultyName = facultyName,
                AllowedOrigins = allowedOrigins
            };
        }
        catch (TaskCanceledException)
        {
            return StudentEnrollmentResult.NetworkFailure("Connection timed out while checking exam roster authorization.");
        }
        catch (HttpRequestException ex)
        {
            Log($"Enrollment network error for {cleanEmail}: {ex.Message}");
            return StudentEnrollmentResult.NetworkFailure("Unable to reach Firebase to verify exam authorization.");
        }
        catch (Exception ex)
        {
            Log($"Enrollment parse/unexpected error for {cleanEmail}: {ex.Message}");
            return StudentEnrollmentResult.NetworkFailure("Unable to verify exam authorization right now.");
        }
    }

    /// <summary>
    /// Activates an authorized student session, persists the DPAPI-protected refresh token,
    /// registers the live session & RFC 6238 rotating Exit PIN secret in RTDB, and starts the
    /// background token refresh loop (capped strictly at 3 hours / 180 minutes).
    /// </summary>
    public async Task<bool> ActivateAuthorizedSessionAsync(
        FirebaseAuthSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        Interlocked.Exchange(ref _isShuttingDown, 0);
        Interlocked.Exchange(ref _remoteExitTriggered, 0);
        lock (_stateLock)
        {
            _handledCommandIds.Clear();
        }
        session.SessionStartedAtUtc = DateTime.UtcNow;
        session.Email = FirebaseEmailKeyHelper.NormalizeEmail(session.Email);
        if (string.IsNullOrWhiteSpace(session.StudentRecordId))
        {
            session.StudentRecordId = FirebaseEmailKeyHelper.ToEmailKey(session.Email);
        }
        if (string.IsNullOrWhiteSpace(session.TotpSecret))
        {
            session.TotpSecret = FirebaseEmailKeyHelper.GenerateBase32TotpSecret();
        }
        if (string.IsNullOrWhiteSpace(session.ActiveSessionId))
        {
            string hostTag = FirebaseEmailKeyHelper.SanitizePathSegment(Environment.MachineName);
            session.ActiveSessionId = $"ses-{hostTag}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        }

        FirebaseAuthSession? previousActive;
        lock (_stateLock)
        {
            previousActive = _currentSession;
            _currentSession = session;
        }

        // If switching from a previously active student session, cleanly mark the old session Exited in RTDB
        if (previousActive != null &&
            !previousActive.IsOfflineBypass &&
            !string.IsNullOrWhiteSpace(previousActive.IdToken) &&
            !string.Equals(previousActive.ActiveSessionId, session.ActiveSessionId, StringComparison.Ordinal))
        {
            try
            {
                using var endCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                endCts.CancelAfter(TimeSpan.FromMilliseconds(2000));
                await EndLiveSessionInRtdbAsync(previousActive, endCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"Previous session cleanup note during account switch: {ex.Message}");
            }
        }

        SavePersistedSession(session);
        StartBackgroundTokenRefreshLoop();

        bool synced = await RegisterLiveSessionInRtdbAsync(session, cancellationToken).ConfigureAwait(false);
        if (synced)
        {
            StartRemoteCommandAndHeartbeatLoops(session.ActiveSessionId);
        }
        return synced;
    }

    /// <summary>
    /// Attempts to silently restore a returning enrolled student using DPAPI-encrypted refreshToken,
    /// re-verifying strict pre-enrollment in RTDB so revoked students are never allowed back in.
    /// </summary>
    public async Task<(FirebaseAuthSession? Session, StudentEnrollmentResult? Enrollment)> TryRestoreAndVerifyReturningSessionAsync(
        string expectedEmail,
        CancellationToken cancellationToken = default)
    {
        var persisted = LoadPersistedSession();
        if (persisted == null || string.IsNullOrWhiteSpace(persisted.RefreshToken))
        {
            return (null, null);
        }

        var cleanExpected = FirebaseEmailKeyHelper.NormalizeEmail(expectedEmail);
        if (!string.IsNullOrWhiteSpace(cleanExpected) &&
            !string.Equals(FirebaseEmailKeyHelper.NormalizeEmail(persisted.Email), cleanExpected, StringComparison.OrdinalIgnoreCase))
        {
            return (null, null);
        }

        var refreshed = await ExchangeRefreshTokenAsync(persisted.RefreshToken, cancellationToken).ConfigureAwait(false);
        if (refreshed == null)
        {
            Log("Persisted Firebase refresh token could not be exchanged; interactive sign-in required.");
            ClearPersistedSession();
            return (null, null);
        }

        var enrollment = await VerifyStudentEnrollmentAsync(persisted.Email, refreshed.Value.IdToken, cancellationToken).ConfigureAwait(false);
        if (!enrollment.IsEnrolled)
        {
            if (!enrollment.IsNetworkError)
            {
                ClearPersistedSession();
            }
            return (null, enrollment);
        }

        var active = new FirebaseAuthSession
        {
            Uid = !string.IsNullOrWhiteSpace(refreshed.Value.UserId) ? refreshed.Value.UserId : persisted.Uid,
            Email = FirebaseEmailKeyHelper.NormalizeEmail(persisted.Email),
            DisplayName = !string.IsNullOrWhiteSpace(enrollment.StudentName) ? enrollment.StudentName : persisted.DisplayName,
            PhotoUrl = persisted.PhotoUrl,
            GoogleSub = persisted.GoogleSub,
            EmailVerified = true,
            IdToken = refreshed.Value.IdToken,
            RefreshToken = refreshed.Value.RefreshToken,
            ExpiresAtUtc = refreshed.Value.ExpiresAtUtc,
            SessionStartedAtUtc = DateTime.UtcNow,
            StudentRecordId = enrollment.StudentId,
            AssignedFacultyEmail = enrollment.FacultyEmail,
            AssignedFacultyName = enrollment.FacultyName,
            AllowedOrigins = enrollment.AllowedOrigins
        };

        await ActivateAuthorizedSessionAsync(active, cancellationToken).ConfigureAwait(false);
        return (active, enrollment);
    }

    /// <summary>
    /// Resolves the active student's effective allowed exam origins from Firebase RTDB
    /// (global defaults from settings/global/examRules + assigned faculty custom origins)
    /// with a 6-second timeout, 1 automatic retry, and a 3-tier resilience fallback cascade
    /// so slow or momentarily unavailable internet NEVER terminates the browser.
    /// Kept strictly in memory for the current run and wiped on browser exit.
    /// </summary>
    public async Task<SessionOriginPolicyResult> ResolveSessionAllowedOriginsAsync(
        CancellationToken cancellationToken = default)
    {
        var sess = CurrentSession;
        if (sess == null || sess.IsOfflineBypass)
        {
            return new SessionOriginPolicyResult
            {
                EffectiveOrigins = AllowedOriginCatalog.DefaultGlobalOriginUrls,
                Source = "BuiltInDefaults",
                UsedFallback = false
            };
        }

        await _originSyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            sess = CurrentSession;
            if (sess == null || sess.IsOfflineBypass)
            {
                return new SessionOriginPolicyResult
                {
                    EffectiveOrigins = AllowedOriginCatalog.DefaultGlobalOriginUrls,
                    Source = "BuiltInDefaults",
                    UsedFallback = false
                };
            }

            string? token = await GetValidIdTokenAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(token))
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        attemptCts.CancelAfter(TimeSpan.FromSeconds(6));

                        // Re-read student's assigned facultyEmail in case Super Admin moved them mid-exam
                        string facultyEmail = await FetchCurrentStudentFacultyEmailAsync(sess.Email, token, attemptCts.Token).ConfigureAwait(false)
                                              ?? sess.AssignedFacultyEmail;

                        var live = await FetchEffectiveOriginsFromRtdbCoreAsync(facultyEmail, token, attemptCts.Token).ConfigureAwait(false);
                        if (live != null)
                        {
                            lock (_stateLock)
                            {
                                if (_currentSession != null)
                                {
                                    if (!string.IsNullOrWhiteSpace(facultyEmail))
                                        _currentSession.AssignedFacultyEmail = facultyEmail;
                                    _currentSession.InheritDefaultOrigins = live.InheritDefaultOrigins;
                                    _currentSession.AllowedOrigins = new List<string>(live.EffectiveOrigins);
                                    _currentSession.GlobalRulesUpdatedAtMs = live.GlobalUpdatedAtMs;
                                    _currentSession.FacultyUpdatedAtMs = live.FacultyUpdatedAtMs;
                                    _currentSession.HasResolvedOriginPolicy = true;
                                }
                            }

                            Log($"Resolved {live.EffectiveOrigins.Count} live allowed origins from Firebase RTDB (faculty={facultyEmail}, inheritDefaults={live.InheritDefaultOrigins}).");
                            return live;
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Log($"Allowed origins RTDB fetch attempt {attempt + 1} note: {ex.Message}");
                    }

                    if (attempt == 0)
                    {
                        try { await Task.Delay(750, cancellationToken).ConfigureAwait(false); } catch { break; }
                    }
                }
            }

            // Tier 2 Fallback: reuse in-memory origins already fetched during sign-in or earlier sync
            List<string>? cachedInRam;
            bool hadResolvedBefore;
            string facEmail;
            lock (_stateLock)
            {
                hadResolvedBefore = _currentSession?.HasResolvedOriginPolicy == true ||
                                    (_currentSession?.AllowedOrigins?.Count ?? 0) > 0;
                cachedInRam = _currentSession?.AllowedOrigins != null
                    ? new List<string>(_currentSession.AllowedOrigins)
                    : null;
                facEmail = _currentSession?.AssignedFacultyEmail ?? string.Empty;
            }

            if (hadResolvedBefore && cachedInRam != null)
            {
                Log($"Using {cachedInRam.Count} in-memory cached allowed origins due to slow/unreachable Firebase.");
                return new SessionOriginPolicyResult
                {
                    EffectiveOrigins = cachedInRam,
                    Source = "InMemoryCache",
                    UsedFallback = true,
                    FacultyEmail = facEmail
                };
            }

            // Tier 3 Fallback: safe compiled-in 3 default origins (LeetCode, CodeChef, HackerRank)
            var safeDefaults = new List<string>(AllowedOriginCatalog.DefaultGlobalOriginUrls);
            lock (_stateLock)
            {
                if (_currentSession != null)
                {
                    _currentSession.AllowedOrigins = new List<string>(safeDefaults);
                    _currentSession.HasResolvedOriginPolicy = true;
                }
            }

            Log($"Using {safeDefaults.Count} built-in default exam origins due to slow/unreachable Firebase.");
            return new SessionOriginPolicyResult
            {
                EffectiveOrigins = safeDefaults,
                Source = "BuiltInDefaults",
                UsedFallback = true,
                FacultyEmail = facEmail
            };
        }
        finally
        {
            _originSyncLock.Release();
        }
    }

    /// <summary>
    /// Refreshes allowed origins on demand (e.g., right after Wi-Fi recovery) and notifies listeners
    /// if the active list changed.
    /// </summary>
    public async Task TriggerOriginSyncAsync(string reason = "Allowed websites refreshed", CancellationToken cancellationToken = default)
    {
        var sess = CurrentSession;
        if (sess == null || sess.IsOfflineBypass) return;

        var previous = new List<string>(sess.AllowedOrigins);
        var result = await ResolveSessionAllowedOriginsAsync(cancellationToken).ConfigureAwait(false);
        if (!result.UsedFallback && !OriginsSequenceEquals(previous, result.EffectiveOrigins))
        {
            RaiseAllowedOriginsUpdated(result.EffectiveOrigins, reason, result.Source, false);
        }
    }

    private async Task<string?> FetchCurrentStudentFacultyEmailAsync(string email, string idToken, CancellationToken ct)
    {
        try
        {
            var dbBase = Options.DatabaseUrl.TrimEnd('/');
            var emailKey = FirebaseEmailKeyHelper.ToEmailKey(email);
            var url = $"{dbBase}/students/{Uri.EscapeDataString(emailKey)}/facultyEmail.json?auth={Uri.EscapeDataString(idToken)}";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var body = (await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            if (string.IsNullOrWhiteSpace(body) || body == "null") return null;
            return FirebaseEmailKeyHelper.NormalizeEmail(JsonSerializer.Deserialize<string>(body));
        }
        catch
        {
            return null;
        }
    }

    private async Task<SessionOriginPolicyResult?> FetchEffectiveOriginsFromRtdbCoreAsync(
        string facultyEmail,
        string idToken,
        CancellationToken ct)
    {
        var dbBase = Options.DatabaseUrl.TrimEnd('/');
        var authParam = Uri.EscapeDataString(idToken);
        var facKey = FirebaseEmailKeyHelper.ToEmailKey(facultyEmail);

        Task<HttpResponseMessage> rulesTask = _http.GetAsync($"{dbBase}/settings/global/examRules.json?auth={authParam}", ct);
        Task<HttpResponseMessage?> facOriginsTask = !string.IsNullOrWhiteSpace(facKey)
            ? _http.GetAsync($"{dbBase}/faculty/{Uri.EscapeDataString(facKey)}/allowedOrigins.json?auth={authParam}", ct).ContinueWith(t => (HttpResponseMessage?)t.Result, ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default)
            : Task.FromResult<HttpResponseMessage?>(null);
        Task<HttpResponseMessage?> facInheritTask = !string.IsNullOrWhiteSpace(facKey)
            ? _http.GetAsync($"{dbBase}/faculty/{Uri.EscapeDataString(facKey)}/inheritDefaultOrigins.json?auth={authParam}", ct).ContinueWith(t => (HttpResponseMessage?)t.Result, ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default)
            : Task.FromResult<HttpResponseMessage?>(null);
        Task<HttpResponseMessage?> facUpdatedTask = !string.IsNullOrWhiteSpace(facKey)
            ? _http.GetAsync($"{dbBase}/faculty/{Uri.EscapeDataString(facKey)}/updatedAt.json?auth={authParam}", ct).ContinueWith(t => (HttpResponseMessage?)t.Result, ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default)
            : Task.FromResult<HttpResponseMessage?>(null);

        await Task.WhenAll(rulesTask, facOriginsTask, facInheritTask, facUpdatedTask).ConfigureAwait(false);

        using var rulesResp = rulesTask.Result;
        using var facOriginsResp = facOriginsTask.Result;
        using var facInheritResp = facInheritTask.Result;
        using var facUpdatedResp = facUpdatedTask.Result;

        bool anySucceeded = rulesResp.IsSuccessStatusCode || (facOriginsResp?.IsSuccessStatusCode ?? false);
        if (!anySucceeded)
        {
            return null;
        }

        // 1. Parse global default origins (falls back to built-in 3 defaults only if examRules.defaultAllowedOrigins was never saved yet)
        var enabledDefaults = new List<string>();
        long globalUpdatedAt = 0;
        bool parsedExplicitDefaultsArray = false;

        if (rulesResp.IsSuccessStatusCode)
        {
            var rulesBody = (await rulesResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            if (!string.IsNullOrWhiteSpace(rulesBody) && rulesBody != "null")
            {
                using var doc = JsonDocument.Parse(rulesBody);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("updatedAt", out var updEl) && updEl.TryGetInt64(out var parsedUpd))
                    {
                        globalUpdatedAt = parsedUpd;
                    }

                    if (doc.RootElement.TryGetProperty("defaultAllowedOrigins", out var defsEl) &&
                        defsEl.ValueKind == JsonValueKind.Array)
                    {
                        parsedExplicitDefaultsArray = true;
                        foreach (var item in defsEl.EnumerateArray())
                        {
                            if (enabledDefaults.Count >= AllowedOriginCatalog.MaxGlobalDefaultOrigins) break;

                            if (item.ValueKind == JsonValueKind.String)
                            {
                                var norm = AllowedOriginCatalog.NormalizeOrigin(item.GetString());
                                if (norm != null) enabledDefaults.Add(norm);
                            }
                            else if (item.ValueKind == JsonValueKind.Object)
                            {
                                bool enabled = !item.TryGetProperty("enabled", out var enEl) || enEl.ValueKind != JsonValueKind.False;
                                if (!enabled) continue;

                                string? rawOrigin = item.TryGetProperty("origin", out var orgEl) && orgEl.ValueKind == JsonValueKind.String
                                    ? orgEl.GetString()
                                    : null;
                                var norm = AllowedOriginCatalog.NormalizeOrigin(rawOrigin);
                                if (norm != null) enabledDefaults.Add(norm);
                            }
                        }
                    }
                }
            }
        }

        if (!parsedExplicitDefaultsArray)
        {
            enabledDefaults.AddRange(AllowedOriginCatalog.DefaultGlobalOriginUrls);
        }

        // 2. Parse faculty inheritDefaultOrigins (defaults to true)
        bool inheritDefaults = true;
        if (facInheritResp is { IsSuccessStatusCode: true })
        {
            var inheritBody = (await facInheritResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            if (string.Equals(inheritBody, "false", StringComparison.OrdinalIgnoreCase))
            {
                inheritDefaults = false;
            }
        }

        // 3. Parse faculty updatedAt
        long facultyUpdatedAt = 0;
        if (facUpdatedResp is { IsSuccessStatusCode: true })
        {
            var updBody = (await facUpdatedResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            long.TryParse(updBody, out facultyUpdatedAt);
        }

        // 4. Parse faculty-specific custom allowedOrigins
        var facultyOrigins = new List<string>();
        if (facOriginsResp is { IsSuccessStatusCode: true })
        {
            var facBody = (await facOriginsResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            if (!string.IsNullOrWhiteSpace(facBody) && facBody != "null")
            {
                using var doc = JsonDocument.Parse(facBody);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (facultyOrigins.Count >= AllowedOriginCatalog.MaxFacultyCustomOrigins) break;
                        if (el.ValueKind == JsonValueKind.String)
                        {
                            var norm = AllowedOriginCatalog.NormalizeOrigin(el.GetString());
                            if (norm != null) facultyOrigins.Add(norm);
                        }
                    }
                }
            }
        }

        // 5. Merge deduplicated effective origins
        var merged = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (inheritDefaults)
        {
            foreach (var o in enabledDefaults)
            {
                if (seen.Add(o)) merged.Add(o);
            }
        }

        foreach (var o in facultyOrigins)
        {
            if (seen.Add(o)) merged.Add(o);
        }

        return new SessionOriginPolicyResult
        {
            EffectiveOrigins = merged,
            Source = "FirebaseLive",
            UsedFallback = false,
            FacultyEmail = facultyEmail,
            InheritDefaultOrigins = inheritDefaults,
            GlobalUpdatedAtMs = globalUpdatedAt,
            FacultyUpdatedAtMs = facultyUpdatedAt
        };
    }

    private static bool OriginsSequenceEquals(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private void RaiseAllowedOriginsUpdated(IReadOnlyList<string> origins, string reason, string source, bool usedFallback)
    {
        try
        {
            AllowedOriginsUpdated?.Invoke(this, new AllowedOriginsUpdatedEventArgs
            {
                EffectiveOrigins = origins,
                Reason = reason,
                Source = source,
                UsedFallback = usedFallback
            });
        }
        catch (Exception ex)
        {
            Log($"AllowedOriginsUpdated handler error: {ex.Message}");
        }
    }

    /// <summary>
    /// Marks this browser run as offline invigilator bypass (no cloud token required).
    /// </summary>
    public void EnterOfflineBypassMode()
    {
        StopBackgroundRefreshLoop();
        lock (_stateLock)
        {
            _currentSession = new FirebaseAuthSession
            {
                IsOfflineBypass = true,
                SessionStartedAtUtc = DateTime.UtcNow
            };
        }
    }

    /// <summary>
    /// Returns a fresh Firebase ID token, silently refreshing via refreshToken if nearing expiry
    /// and still within the 180-minute (3-hour) maximum session limit.
    /// </summary>
    public async Task<string?> GetValidIdTokenAsync(CancellationToken cancellationToken = default)
    {
        var session = CurrentSession;
        if (session == null || session.IsOfflineBypass) return null;

        if (IsSessionPastMaxDuration(session))
        {
            Log("Maximum Firebase session duration (3 hours) reached; token refresh halted.");
            StopBackgroundRefreshLoop();
            return null;
        }

        if (session.ExpiresAtUtc > DateTime.UtcNow.AddMinutes(5) && !string.IsNullOrWhiteSpace(session.IdToken))
        {
            return session.IdToken;
        }

        if (string.IsNullOrWhiteSpace(session.RefreshToken))
        {
            return session.HasValidIdToken ? session.IdToken : null;
        }

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            session = CurrentSession;
            if (session == null || session.IsOfflineBypass || IsSessionPastMaxDuration(session))
                return null;

            if (session.ExpiresAtUtc > DateTime.UtcNow.AddMinutes(5) && !string.IsNullOrWhiteSpace(session.IdToken))
                return session.IdToken;

            var refreshed = await ExchangeRefreshTokenAsync(session.RefreshToken, cancellationToken).ConfigureAwait(false);
            if (refreshed == null) return null;

            lock (_stateLock)
            {
                if (_currentSession != null)
                {
                    _currentSession.IdToken = refreshed.Value.IdToken;
                    _currentSession.RefreshToken = refreshed.Value.RefreshToken;
                    _currentSession.ExpiresAtUtc = refreshed.Value.ExpiresAtUtc;
                    if (!string.IsNullOrWhiteSpace(refreshed.Value.UserId))
                        _currentSession.Uid = refreshed.Value.UserId;
                }
            }

            if (CurrentSession != null)
            {
                SavePersistedSession(CurrentSession);
            }
            Log($"Silently refreshed Firebase ID token (valid until {refreshed.Value.ExpiresAtUtc:HH:mm:ss} UTC).");
            return refreshed.Value.IdToken;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Immediately cancels background token refresh and marks the active RTDB session/student
    /// as Exited so closing the browser cleanly stops all Firebase activity and reflects live
    /// in Klyro Admin. Safe to invoke synchronously from App.ExitCompletely().
    /// </summary>
    public void ShutdownAndEndSessionSync(TimeSpan? timeout = null)
    {
        if (Interlocked.Exchange(ref _isShuttingDown, 1) == 1)
        {
            return;
        }

        StopBackgroundRefreshLoop();

        FirebaseAuthSession? active;
        lock (_stateLock)
        {
            active = _currentSession;
            _currentSession = null;
        }

        if (active == null || active.IsOfflineBypass || string.IsNullOrWhiteSpace(active.IdToken))
        {
            return;
        }

        var waitBudget = timeout ?? TimeSpan.FromMilliseconds(2200);
        try
        {
            using var cts = new CancellationTokenSource(waitBudget);
            EndLiveSessionInRtdbAsync(active, cts.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log($"Shutdown RTDB session cleanup note: {ex.Message}");
        }
        finally
        {
            active.IdToken = string.Empty;
        }
    }

    /// <summary>
    /// Asynchronously ends any active RTDB live session, stops background token refresh,
    /// and deletes the DPAPI-persisted session file (used when switching accounts).
    /// </summary>
    public async Task EndActiveSessionAndClearAsync(CancellationToken cancellationToken = default)
    {
        StopBackgroundRefreshLoop();

        FirebaseAuthSession? active;
        lock (_stateLock)
        {
            active = _currentSession;
            _currentSession = null;
        }

        if (active != null && !active.IsOfflineBypass && !string.IsNullOrWhiteSpace(active.IdToken))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromMilliseconds(2200));
                await EndLiveSessionInRtdbAsync(active, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"Switch-account RTDB cleanup note: {ex.Message}");
            }
            finally
            {
                active.IdToken = string.Empty;
            }
        }

        try
        {
            if (File.Exists(_tokenStoragePath))
                File.Delete(_tokenStoragePath);
        }
        catch { }
    }

    /// <summary>
    /// Clears any active and DPAPI-persisted session (used on Account Switch, Sign Out, or Unauthorized rejection).
    /// </summary>
    public void ClearPersistedSession()
    {
        StopBackgroundRefreshLoop();
        lock (_stateLock)
        {
            _currentSession = null;
        }
        try
        {
            if (File.Exists(_tokenStoragePath))
                File.Delete(_tokenStoragePath);
        }
        catch { }
    }

    private bool IsSessionPastMaxDuration(FirebaseAuthSession session)
    {
        int maxMin = Math.Clamp(Options.MaxSessionDurationMinutes, 30, 360);
        return (DateTime.UtcNow - session.SessionStartedAtUtc) >= TimeSpan.FromMinutes(maxMin);
    }

    private void StartBackgroundTokenRefreshLoop()
    {
        StopBackgroundRefreshLoop();

        var cts = new CancellationTokenSource();
        lock (_stateLock)
        {
            _refreshLoopCts = cts;
        }

        _ = Task.Run(async () =>
        {
            int refreshIntervalMin = Math.Clamp(Options.TokenRefreshIntervalMinutes, 15, 55);
            int maxDurationMin = Math.Clamp(Options.MaxSessionDurationMinutes, 30, 360);
            Log($"Started Firebase background refresh guard (refresh every ~{refreshIntervalMin}m, hard stop at {maxDurationMin}m).");

            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
                while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                {
                    var sess = CurrentSession;
                    if (sess == null || sess.IsOfflineBypass) break;

                    if (IsSessionPastMaxDuration(sess))
                    {
                        Log($"Firebase 3-hour ({maxDurationMin}m) refresh window completed; stopping refresh timer.");
                        SessionMaxDurationReached?.Invoke(this, EventArgs.Empty);
                        break;
                    }

                    var remaining = sess.ExpiresAtUtc - DateTime.UtcNow;
                    int bufferMinutes = Math.Max(5, 60 - refreshIntervalMin);
                    if (remaining <= TimeSpan.FromMinutes(bufferMinutes))
                    {
                        await GetValidIdTokenAsync(cts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                Log("Firebase background refresh loop cancelled cleanly.");
            }
            catch (Exception ex)
            {
                Log($"Firebase background refresh loop error: {ex.Message}");
            }
        }, cts.Token);
    }

    private void StopBackgroundRefreshLoop()
    {
        CancellationTokenSource? cts;
        CancellationTokenSource? cmdCts;
        lock (_stateLock)
        {
            cts = _refreshLoopCts;
            _refreshLoopCts = null;
            cmdCts = _commandLoopCts;
            _commandLoopCts = null;
        }
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        if (cmdCts != null)
        {
            try { cmdCts.Cancel(); } catch { }
            try { cmdCts.Dispose(); } catch { }
        }
    }

    private void StartRemoteCommandAndHeartbeatLoops(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;

        CancellationTokenSource? oldCmdCts;
        var cts = new CancellationTokenSource();
        lock (_stateLock)
        {
            oldCmdCts = _commandLoopCts;
            _commandLoopCts = cts;
        }
        if (oldCmdCts != null)
        {
            try { oldCmdCts.Cancel(); } catch { }
            try { oldCmdCts.Dispose(); } catch { }
        }

        // 1. Real-time Firebase RTDB SSE listener on /commands/{sessionId} (near-zero CPU, <250ms latency)
        _ = Task.Run(() => RunCommandSseLoopAsync(sessionId, cts.Token), cts.Token);

        // 2. Lightweight heartbeat (20s) + safety fallback poll for /commands/{sessionId}
        _ = Task.Run(() => RunHeartbeatAndFallbackLoopAsync(sessionId, cts.Token), cts.Token);
    }

    private async Task RunCommandSseLoopAsync(string sessionId, CancellationToken ct)
    {
        Log($"Starting real-time RTDB remote-exit SSE listener for session {sessionId}.");
        while (!ct.IsCancellationRequested && Volatile.Read(ref _remoteExitTriggered) == 0)
        {
            var sess = CurrentSession;
            if (sess == null || sess.IsOfflineBypass || !string.Equals(sess.ActiveSessionId, sessionId, StringComparison.Ordinal))
            {
                break;
            }

            try
            {
                var token = await GetValidIdTokenAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(token))
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    continue;
                }

                var dbBase = Options.DatabaseUrl.TrimEnd('/');
                var url = $"{dbBase}/commands/{Uri.EscapeDataString(sessionId)}.json?auth={Uri.EscapeDataString(token)}";

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.Clear();
                req.Headers.Accept.ParseAdd("text/event-stream");
                req.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };

                using var resp = await _sseHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Log($"Remote-exit SSE stream returned HTTP {(int)resp.StatusCode}; retrying in 3s.");
                    await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                    continue;
                }

                using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);

                string? currentEvent = null;
                while (!ct.IsCancellationRequested && Volatile.Read(ref _remoteExitTriggered) == 0)
                {
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line == null) break;

                    if (line.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
                    {
                        currentEvent = line[6..].Trim();
                    }
                    else if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        string dataPayload = line[5..].Trim();
                        if (string.Equals(currentEvent, "auth_revoked", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(currentEvent, "cancel", StringComparison.OrdinalIgnoreCase))
                        {
                            Log($"Remote-exit SSE stream received '{currentEvent}'; reconnecting with fresh token.");
                            break;
                        }

                        if (string.Equals(currentEvent, "put", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(currentEvent, "patch", StringComparison.OrdinalIgnoreCase))
                        {
                            await ProcessCommandSseEventAsync(sessionId, dataPayload, ct).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"Remote-exit SSE listener reconnect note: {ex.Message}");
                try { await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task RunHeartbeatAndFallbackLoopAsync(string sessionId, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            int tickCount = 0;
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (Volatile.Read(ref _remoteExitTriggered) != 0) break;

                var sess = CurrentSession;
                if (sess == null || sess.IsOfflineBypass || !string.Equals(sess.ActiveSessionId, sessionId, StringComparison.Ordinal))
                {
                    break;
                }

                var token = await GetValidIdTokenAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(token)) continue;

                tickCount++;
                var dbBase = Options.DatabaseUrl.TrimEnd('/');

                // Belt-and-suspenders check on /commands/{sessionId} every 5s in case a proxy buffers SSE chunks
                await PollCommandsOnceAsync(sessionId, token, ct).ConfigureAwait(false);
                if (Volatile.Read(ref _remoteExitTriggered) != 0) break;

                // Every 20s (4 ticks), push lightweight heartbeat (never overwriting status!)
                if (tickCount % 4 == 0)
                {
                    long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    long activeSeconds = Math.Max(0, (long)(DateTime.UtcNow - sess.SessionStartedAtUtc).TotalSeconds);
                    var heartbeatPatch = new
                    {
                        lastHeartbeatMs = nowMs,
                        activeSeconds
                    };
                    await SendJsonAsync(
                        HttpMethod.Patch,
                        $"{dbBase}/sessions/{Uri.EscapeDataString(sessionId)}.json?auth={Uri.EscapeDataString(token)}",
                        heartbeatPatch,
                        ct).ConfigureAwait(false);
                }

                // Every 40s (8 ticks), self-healing scalar timestamp check for allowed-origin updates missed during offline gaps
                if (tickCount % 8 == 0)
                {
                    await CheckPolicyVersionDriftAsync(sess, token, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log($"Heartbeat loop note: {ex.Message}");
        }
    }

    private async Task CheckPolicyVersionDriftAsync(FirebaseAuthSession sess, string idToken, CancellationToken ct)
    {
        try
        {
            var dbBase = Options.DatabaseUrl.TrimEnd('/');
            var authParam = Uri.EscapeDataString(idToken);
            var facKey = FirebaseEmailKeyHelper.ToEmailKey(sess.AssignedFacultyEmail);

            long remoteGlobalUpd = 0;
            using (var r1 = await _http.GetAsync($"{dbBase}/settings/global/examRules/updatedAt.json?auth={authParam}", ct).ConfigureAwait(false))
            {
                if (r1.IsSuccessStatusCode)
                {
                    long.TryParse((await r1.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim(), out remoteGlobalUpd);
                }
            }

            long remoteFacUpd = 0;
            if (!string.IsNullOrWhiteSpace(facKey))
            {
                using var r2 = await _http.GetAsync($"{dbBase}/faculty/{Uri.EscapeDataString(facKey)}/updatedAt.json?auth={authParam}", ct).ConfigureAwait(false);
                if (r2.IsSuccessStatusCode)
                {
                    long.TryParse((await r2.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim(), out remoteFacUpd);
                }
            }

            if ((remoteGlobalUpd > 0 && remoteGlobalUpd > sess.GlobalRulesUpdatedAtMs) ||
                (remoteFacUpd > 0 && remoteFacUpd > sess.FacultyUpdatedAtMs))
            {
                Log($"Detected allowed-origins policy update (global={remoteGlobalUpd}, faculty={remoteFacUpd}); syncing live.");
                await TriggerOriginSyncAsync("Allowed websites updated by administrator", ct).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private async Task PollCommandsOnceAsync(string sessionId, string idToken, CancellationToken ct)
    {
        try
        {
            var dbBase = Options.DatabaseUrl.TrimEnd('/');
            var url = $"{dbBase}/commands/{Uri.EscapeDataString(sessionId)}.json?auth={Uri.EscapeDataString(idToken)}";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;

            var body = (await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            if (string.IsNullOrWhiteSpace(body) || body == "null") return;

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                await InspectCommandMapAsync(sessionId, doc.RootElement, ct).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private async Task ProcessCommandSseEventAsync(string sessionId, string dataPayload, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dataPayload) || dataPayload == "null") return;
        try
        {
            using var doc = JsonDocument.Parse(dataPayload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Object) return;

            string path = root.TryGetProperty("path", out var pathEl) && pathEl.ValueKind == JsonValueKind.String
                ? (pathEl.GetString() ?? "/")
                : "/";

            if (path == "/")
            {
                await InspectCommandMapAsync(sessionId, dataEl, ct).ConfigureAwait(false);
            }
            else
            {
                string cmdId = path.Trim('/');
                int slashIdx = cmdId.IndexOf('/');
                if (slashIdx > 0) cmdId = cmdId[..slashIdx];
                await TryHandleSingleCommandAsync(sessionId, cmdId, dataEl, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log($"Command SSE parse note: {ex.Message}");
        }
    }

    private async Task InspectCommandMapAsync(string sessionId, JsonElement mapEl, CancellationToken ct)
    {
        foreach (var prop in mapEl.EnumerateObject())
        {
            if (Volatile.Read(ref _remoteExitTriggered) != 0) break;
            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                await TryHandleSingleCommandAsync(sessionId, prop.Name, prop.Value, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task TryHandleSingleCommandAsync(string sessionId, string cmdId, JsonElement cmdEl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmdId) || cmdEl.ValueKind != JsonValueKind.Object) return;

        string cmdType = cmdEl.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
            ? (typeEl.GetString() ?? string.Empty).Trim()
            : string.Empty;

        // Ignore commands that were already acknowledged
        if (cmdEl.TryGetProperty("ackAt", out var ackEl) && ackEl.ValueKind == JsonValueKind.Number)
        {
            return;
        }

        if (string.Equals(cmdType, "REFRESH_ORIGINS", StringComparison.OrdinalIgnoreCase))
        {
            lock (_stateLock)
            {
                if (!_handledCommandIds.Add(cmdId))
                {
                    return;
                }
            }

            string updateReason = cmdEl.TryGetProperty("reason", out var updReasonEl) && updReasonEl.ValueKind == JsonValueKind.String
                ? (updReasonEl.GetString() ?? "Allowed websites updated by administrator").Trim()
                : "Allowed websites updated by administrator";

            Log($"Received real-time REFRESH_ORIGINS command '{cmdId}' ({updateReason}). Refreshing exam origins live...");

            try
            {
                var token = await GetValidIdTokenAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var dbBase = Options.DatabaseUrl.TrimEnd('/');
                    long ackNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    await SendJsonAsync(
                        HttpMethod.Put,
                        $"{dbBase}/commands/{Uri.EscapeDataString(sessionId)}/{Uri.EscapeDataString(cmdId)}/ackAt.json?auth={Uri.EscapeDataString(token)}",
                        ackNow,
                        ct).ConfigureAwait(false);
                }
            }
            catch { }

            var resolved = await ResolveSessionAllowedOriginsAsync(ct).ConfigureAwait(false);
            if (!resolved.UsedFallback)
            {
                RaiseAllowedOriginsUpdated(resolved.EffectiveOrigins, updateReason, resolved.Source, false);
            }
            return;
        }

        if (string.Equals(cmdType, "AUTHORIZE_RECHECK", StringComparison.OrdinalIgnoreCase))
        {
            lock (_stateLock)
            {
                if (!_handledCommandIds.Add(cmdId))
                {
                    return;
                }
            }

            string recheckReason = cmdEl.TryGetProperty("reason", out var rcReasonEl) && rcReasonEl.ValueKind == JsonValueKind.String
                ? (rcReasonEl.GetString() ?? "Administrator authorized environment re-check").Trim()
                : "Administrator authorized environment re-check";

            Log($"Received AUTHORIZE_RECHECK command '{cmdId}' ({recheckReason}). Acknowledging and triggering re-check...");

            try
            {
                var token = await GetValidIdTokenAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var dbBase = Options.DatabaseUrl.TrimEnd('/');
                    long ackNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    await SendJsonAsync(
                        HttpMethod.Put,
                        $"{dbBase}/commands/{Uri.EscapeDataString(sessionId)}/{Uri.EscapeDataString(cmdId)}/ackAt.json?auth={Uri.EscapeDataString(token)}",
                        ackNow,
                        ct).ConfigureAwait(false);
                }
            }
            catch { }

            try
            {
                RecheckAuthorized?.Invoke(this, recheckReason);
            }
            catch (Exception ex)
            {
                Log($"RecheckAuthorized handler error: {ex.Message}");
            }
            return;
        }

        if (!string.Equals(cmdType, "EXIT", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(cmdType, "FORCE_EXIT", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (Interlocked.Exchange(ref _remoteExitTriggered, 1) != 0)
        {
            return;
        }

        string reason = cmdEl.TryGetProperty("reason", out var reasonEl) && reasonEl.ValueKind == JsonValueKind.String
            ? (reasonEl.GetString() ?? "Ended remotely by examination administrator").Trim()
            : "Ended remotely by examination administrator";

        string issuedBy = cmdEl.TryGetProperty("issuedBy", out var byEl) && byEl.ValueKind == JsonValueKind.String
            ? (byEl.GetString() ?? string.Empty).Trim()
            : string.Empty;

        long issuedAtMs = cmdEl.TryGetProperty("issuedAt", out var atEl) && atEl.TryGetInt64(out var parsedAt)
            ? parsedAt
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        int delaySeconds = cmdEl.TryGetProperty("delaySeconds", out var delEl) && delEl.TryGetInt32(out var parsedDelay)
            ? Math.Clamp(parsedDelay, 0, 15)
            : 5;

        Log($"Received remote EXIT command '{cmdId}' from '{issuedBy}' ({reason}). Acknowledging and starting {delaySeconds}s exit notice...");

        // Acknowledge command in RTDB immediately (allowed by commands/$sessionId/$cmdId/ackAt rule)
        try
        {
            var token = await GetValidIdTokenAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(token))
            {
                var dbBase = Options.DatabaseUrl.TrimEnd('/');
                long ackNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await SendJsonAsync(
                    HttpMethod.Put,
                    $"{dbBase}/commands/{Uri.EscapeDataString(sessionId)}/{Uri.EscapeDataString(cmdId)}/ackAt.json?auth={Uri.EscapeDataString(token)}",
                    ackNow,
                    ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log($"Command ackAt write note: {ex.Message}");
        }

        try
        {
            RemoteExitRequested?.Invoke(this, new RemoteExitCommandEventArgs
            {
                CommandId = cmdId,
                Reason = reason,
                IssuedBy = issuedBy,
                IssuedAtMs = issuedAtMs,
                DelaySeconds = delaySeconds
            });
        }
        catch (Exception ex)
        {
            Log($"RemoteExitRequested handler error: {ex.Message}");
        }
    }

    private async Task<bool> RegisterLiveSessionInRtdbAsync(FirebaseAuthSession session, CancellationToken ct)
    {
        var dbBase = Options.DatabaseUrl.TrimEnd('/');
        var authParam = Uri.EscapeDataString(session.IdToken);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string studentKey = FirebaseEmailKeyHelper.ToEmailKey(session.Email);

        try
        {
            var sessionPayload = new
            {
                sessionId = session.ActiveSessionId,
                studentUid = session.Uid,
                studentId = studentKey,
                studentName = session.DisplayName,
                studentEmail = session.Email,
                assignedFacultyEmail = session.AssignedFacultyEmail,
                assignedFacultyName = session.AssignedFacultyName,
                machineName = Environment.MachineName,
                windowsUser = Environment.UserName,
                status = "Active",
                startedAtMs = nowMs,
                endedAtMs = (long?)null,
                lastHeartbeatMs = nowMs,
                activeSeconds = 0
            };

            var secretPayload = new
            {
                studentUid = session.Uid,
                assignedFacultyEmail = session.AssignedFacultyEmail,
                totpSecret = session.TotpSecret,
                clockOffsetMs = 0,
                createdAt = nowMs
            };

            var studentPatch = new
            {
                signedIn = true,
                examState = "ACTIVE",
                studentUid = session.Uid,
                updatedAt = nowMs
            };

            var putSession = SendJsonAsync(HttpMethod.Put, $"{dbBase}/sessions/{Uri.EscapeDataString(session.ActiveSessionId)}.json?auth={authParam}", sessionPayload, ct);
            var putSecret = SendJsonAsync(HttpMethod.Put, $"{dbBase}/sessionSecrets/{Uri.EscapeDataString(session.ActiveSessionId)}.json?auth={authParam}", secretPayload, ct);
            var patchStudent = SendJsonAsync(HttpMethod.Patch, $"{dbBase}/students/{Uri.EscapeDataString(studentKey)}.json?auth={authParam}", studentPatch, ct);

            await Task.WhenAll(putSession, putSecret, patchStudent).ConfigureAwait(false);
            bool allOk = putSession.Result && putSecret.Result && patchStudent.Result;
            Log(allOk
                ? $"Synced live session {session.ActiveSessionId} and rotating Exit PIN secret to Firebase RTDB."
                : $"Partial RTDB session sync (session={putSession.Result}, secret={putSecret.Result}, student={patchStudent.Result}).");
            return allOk;
        }
        catch (Exception ex)
        {
            Log($"RegisterLiveSessionInRtdbAsync error: {ex.Message}");
            return false;
        }
    }

    private async Task EndLiveSessionInRtdbAsync(FirebaseAuthSession session, CancellationToken ct)
    {
        var dbBase = Options.DatabaseUrl.TrimEnd('/');
        var authParam = Uri.EscapeDataString(session.IdToken);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string studentKey = FirebaseEmailKeyHelper.ToEmailKey(session.Email);

        var tasks = new List<Task>();
        if (!string.IsNullOrWhiteSpace(session.ActiveSessionId))
        {
            var sessionPatch = new
            {
                studentUid = session.Uid,
                assignedFacultyEmail = session.AssignedFacultyEmail,
                status = "Exited",
                endedAtMs = nowMs,
                lastHeartbeatMs = nowMs
            };
            tasks.Add(SendJsonAsync(HttpMethod.Patch, $"{dbBase}/sessions/{Uri.EscapeDataString(session.ActiveSessionId)}.json?auth={authParam}", sessionPatch, ct));
        }

        if (!string.IsNullOrWhiteSpace(studentKey))
        {
            var studentPatch = new
            {
                signedIn = false,
                examState = "EXITED",
                updatedAt = nowMs
            };
            tasks.Add(SendJsonAsync(HttpMethod.Patch, $"{dbBase}/students/{Uri.EscapeDataString(studentKey)}.json?auth={authParam}", studentPatch, ct));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        Log($"Marked session {session.ActiveSessionId} as Exited in RTDB on browser close.");
    }

    /// <summary>
    /// Synchronizes live exam restriction state ("Restricted" vs "Active") to RTDB
    /// so Super Admin and Faculty Admin dashboards immediately reflect active holds and recovery.
    /// </summary>
    public async Task<bool> UpdateSessionRestrictionStatusAsync(bool isRestricted, CancellationToken ct = default)
    {
        var session = CurrentSession;
        if (session == null || session.IsOfflineBypass || string.IsNullOrWhiteSpace(session.ActiveSessionId))
            return false;

        var token = await GetValidIdTokenAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return false;

        var dbBase = Options.DatabaseUrl.TrimEnd('/');
        var authParam = Uri.EscapeDataString(token);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string studentKey = FirebaseEmailKeyHelper.ToEmailKey(session.Email);

        var sessionPatch = new
        {
            studentUid = session.Uid,
            assignedFacultyEmail = session.AssignedFacultyEmail,
            status = isRestricted ? "Restricted" : "Active",
            lastHeartbeatMs = nowMs
        };

        var studentPatch = new
        {
            examState = isRestricted ? "ALERT" : "ACTIVE",
            updatedAt = nowMs
        };

        var t1 = SendJsonAsync(
            HttpMethod.Patch,
            $"{dbBase}/sessions/{Uri.EscapeDataString(session.ActiveSessionId)}.json?auth={authParam}",
            sessionPatch,
            ct);
        var t2 = !string.IsNullOrWhiteSpace(studentKey)
            ? SendJsonAsync(
                HttpMethod.Patch,
                $"{dbBase}/students/{Uri.EscapeDataString(studentKey)}.json?auth={authParam}",
                studentPatch,
                ct)
            : Task.FromResult(true);

        await Task.WhenAll(t1, t2).ConfigureAwait(false);
        return t1.Result && t2.Result;
    }

    private async Task<bool> SendJsonAsync(HttpMethod method, string url, object payload, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(method, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Log($"RTDB {method} failed ({(int)resp.StatusCode}): {err}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Log($"RTDB {method} exception: {ex.Message}");
            return false;
        }
    }

    private async Task<(string IdToken, string RefreshToken, DateTime ExpiresAtUtc, string UserId)?> ExchangeRefreshTokenAsync(
        string refreshToken,
        CancellationToken ct)
    {
        var apiKey = Options.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(refreshToken))
            return null;

        try
        {
            var url = $"https://securetoken.googleapis.com/v1/token?key={Uri.EscapeDataString(apiKey)}";
            using var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("grant_type", "refresh_token"),
                new KeyValuePair<string, string>("refresh_token", refreshToken)
            });

            using var resp = await _http.PostAsync(url, content, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                Log($"Firebase securetoken refresh failed (HTTP {(int)resp.StatusCode}).");
                return null;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string idToken = root.TryGetProperty("id_token", out var idEl) ? (idEl.GetString() ?? string.Empty) : string.Empty;
            string nextRefresh = root.TryGetProperty("refresh_token", out var refEl) ? (refEl.GetString() ?? refreshToken) : refreshToken;
            string userId = root.TryGetProperty("user_id", out var uidEl) ? (uidEl.GetString() ?? string.Empty) : string.Empty;
            int expiresSec = 3600;
            if (root.TryGetProperty("expires_in", out var expEl))
            {
                if (expEl.ValueKind == JsonValueKind.String && int.TryParse(expEl.GetString(), out int parsed))
                    expiresSec = parsed;
                else if (expEl.ValueKind == JsonValueKind.Number && expEl.TryGetInt32(out int num))
                    expiresSec = num;
            }

            if (string.IsNullOrWhiteSpace(idToken)) return null;
            return (idToken, nextRefresh, DateTime.UtcNow.AddSeconds(Math.Max(60, expiresSec)), userId);
        }
        catch (Exception ex)
        {
            Log($"ExchangeRefreshTokenAsync error: {ex.Message}");
            return null;
        }
    }

    private sealed class PersistedFirebaseBlob
    {
        public string Uid { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string? PhotoUrl { get; set; }
        public string GoogleSub { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public string AssignedFacultyEmail { get; set; } = string.Empty;
        public string AssignedFacultyName { get; set; } = string.Empty;
    }

    private void SavePersistedSession(FirebaseAuthSession session)
    {
        if (string.IsNullOrWhiteSpace(session.RefreshToken)) return;
        try
        {
            var blob = new PersistedFirebaseBlob
            {
                Uid = session.Uid,
                Email = session.Email,
                DisplayName = session.DisplayName,
                PhotoUrl = session.PhotoUrl,
                GoogleSub = session.GoogleSub,
                RefreshToken = session.RefreshToken,
                AssignedFacultyEmail = session.AssignedFacultyEmail,
                AssignedFacultyName = session.AssignedFacultyName
            };
            byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(blob));
            byte[] encrypted = ProtectBytes(plain);
            string tmp = _tokenStoragePath + ".tmp";
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, _tokenStoragePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log($"SavePersistedSession warning: {ex.Message}");
        }
    }

    private PersistedFirebaseBlob? LoadPersistedSession()
    {
        try
        {
            if (!File.Exists(_tokenStoragePath)) return null;
            byte[] encrypted = File.ReadAllBytes(_tokenStoragePath);
            byte[] plain = UnprotectBytes(encrypted);
            return JsonSerializer.Deserialize<PersistedFirebaseBlob>(Encoding.UTF8.GetString(plain), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void Log(string msg)
    {
        try { StatusLogged?.Invoke(this, msg); } catch { }
    }

    public void Dispose()
    {
        ShutdownAndEndSessionSync(TimeSpan.FromMilliseconds(1500));
        _http.Dispose();
        _sseHttp.Dispose();
        _refreshLock.Dispose();
        _originSyncLock.Dispose();
    }

    // ─── Native Windows DPAPI (crypt32.dll) — Zero External NuGet Dependencies ───
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    private static byte[] ProtectBytes(byte[] plainBytes)
    {
        if (!OperatingSystem.IsWindows()) return plainBytes;
        DATA_BLOB inBlob = default;
        DATA_BLOB outBlob = default;
        try
        {
            inBlob.cbData = plainBytes.Length;
            inBlob.pbData = Marshal.AllocHGlobal(plainBytes.Length);
            Marshal.Copy(plainBytes, 0, inBlob.pbData, plainBytes.Length);

            if (!CryptProtectData(ref inBlob, "KlyroFirebaseSession", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
            {
                throw new InvalidOperationException($"DPAPI CryptProtectData failed (0x{Marshal.GetLastWin32Error():X8}).");
            }

            byte[] cipher = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, cipher, 0, outBlob.cbData);
            return cipher;
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    private static byte[] UnprotectBytes(byte[] cipherBytes)
    {
        if (!OperatingSystem.IsWindows()) return cipherBytes;
        DATA_BLOB inBlob = default;
        DATA_BLOB outBlob = default;
        try
        {
            inBlob.cbData = cipherBytes.Length;
            inBlob.pbData = Marshal.AllocHGlobal(cipherBytes.Length);
            Marshal.Copy(cipherBytes, 0, inBlob.pbData, cipherBytes.Length);

            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
            {
                throw new InvalidOperationException($"DPAPI CryptUnprotectData failed (0x{Marshal.GetLastWin32Error():X8}).");
            }

            byte[] plain = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
            return plain;
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }
}
