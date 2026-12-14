using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Configuration;

namespace Klyro.Core.Authentication;

/// <summary>
/// Compressed JPEG screenshot payload captured off the UI thread and sized strictly
/// within deployed Firestore security rules (mimeType == 'image/jpeg', byteSize &lt;= 400000,
/// dataBase64 &lt;= 450000, optional secondaryDataBase64 &lt;= 450000).
/// </summary>
public sealed class CapturedEvidenceFrame
{
    public string DataBase64 { get; init; } = string.Empty;
    public string? SecondaryDataBase64 { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int ByteSize { get; init; }
    public int DisplayCount { get; init; } = 1;
    public IReadOnlyList<string> DisplaySpecs { get; init; } = Array.Empty<string>();
    public long CapturedAtMs { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

/// <summary>
/// Structured malpractice incident payload submitted by active exam monitors.
/// </summary>
public sealed class IncidentEvidenceRequest
{
    public string MalpracticeCategory { get; init; } = "ScreenSharing";
    public string IssueType { get; init; } = "Screen Sharing";
    public string SignalLabel { get; init; } = string.Empty;
    public string DetectedProcess { get; init; } = string.Empty;
    public string CaptureLabel { get; init; } = string.Empty;
    public string CaptureDetail { get; init; } = string.Empty;
    public string ActionTaken { get; init; } = "Silent evidence capture";
    public bool RestrictExamSession { get; init; }
    public int Priority { get; init; } = 1;
    public CapturedEvidenceFrame? Frame { get; init; }
}

public enum IncidentUploadStatus
{
    Uploaded,
    QueuedOffline,
    SkippedDisarmed,
    SkippedCooldown,
    SkippedSessionCap,
    SkippedUnauthenticated,
    Failed
}

public sealed class IncidentUploadResult
{
    public IncidentUploadStatus Status { get; init; }
    public string? IncidentId { get; init; }
    public bool FirestoreUploaded { get; init; }
    public bool RtdbUploaded { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Manages Firestore-first Base64 JPEG forensic screenshot uploads and RTDB incident metadata sync.
/// Strictly disarmed during startup/preflight (LaunchPage), enforces Spark Free Tier anti-spam
/// limits (45s per-category cooldown, 12 snapshots max per exam session), and uses a bounded
/// RAM-only offline retry queue (max 5 items, wiped immediately on exit).
/// </summary>
public sealed class FirebaseIncidentEvidenceService : IDisposable
{
    public const int MaxFirestoreByteSize = 400_000;
    public const int MaxFirestoreBase64Length = 450_000;
    public const int DefaultCooldownSeconds = 45;
    public const int DefaultMaxSnapshotsPerSession = 12;
    public const int MaxOfflineQueueItems = 5;

    private static readonly Regex ValidEmailRegex = new(
        @"^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$",
        RegexOptions.Compiled);

    public static FirebaseIncidentEvidenceService Shared { get; } = new(
        sessionProvider: () => FirebaseAuthSessionService.Shared.CurrentSession,
        optionsProvider: () => FirebaseAuthSessionService.Shared.Options,
        tokenProvider: ct => FirebaseAuthSessionService.Shared.GetValidIdTokenAsync(ct));

    private readonly Func<FirebaseAuthSession?> _sessionProvider;
    private readonly Func<FirebaseOptions> _optionsProvider;
    private readonly Func<CancellationToken, Task<string?>> _tokenProvider;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly TimeSpan _categoryCooldown;
    private readonly int _maxSnapshotsPerSession;

    private readonly object _gateLock = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly Dictionary<string, DateTimeOffset> _lastCategoryCaptureUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<PendingEvidenceItem> _offlineQueue = new();

    private volatile bool _isExamCaptureArmed;
    private string? _trackedSessionId;
    private int _sessionSnapshotCount;

    public event EventHandler<string>? StatusLogged;

    public bool IsExamCaptureArmed => _isExamCaptureArmed;

    public int PendingOfflineCount
    {
        get
        {
            lock (_gateLock) return _offlineQueue.Count;
        }
    }

    public int CurrentSessionSnapshotCount
    {
        get
        {
            lock (_gateLock) return _sessionSnapshotCount;
        }
    }

    public FirebaseIncidentEvidenceService(
        Func<FirebaseAuthSession?> sessionProvider,
        Func<FirebaseOptions> optionsProvider,
        Func<CancellationToken, Task<string?>> tokenProvider,
        HttpClient? httpClient = null,
        TimeSpan? categoryCooldown = null,
        int maxSnapshotsPerSession = DefaultMaxSnapshotsPerSession,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _sessionProvider = sessionProvider ?? throw new ArgumentNullException(nameof(sessionProvider));
        _optionsProvider = optionsProvider ?? throw new ArgumentNullException(nameof(optionsProvider));
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _utcNow = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _categoryCooldown = categoryCooldown ?? TimeSpan.FromSeconds(DefaultCooldownSeconds);
        _maxSnapshotsPerSession = Math.Max(1, maxSnapshotsPerSession);

        if (httpClient != null)
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _http = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            _ownsHttpClient = true;
        }
    }

    /// <summary>
    /// Arms or disarms incident screenshot capture. MUST only be armed inside MainPage during
    /// an active assessment and immediately disarmed on page unload or exit so LaunchPage/Preflight
    /// NEVER captures or uploads screenshots.
    /// </summary>
    public void SetExamCaptureArmed(bool armed)
    {
        _isExamCaptureArmed = armed;
        if (!armed)
        {
            ClearOfflineQueue();
        }
        else
        {
            var sessId = _sessionProvider()?.ActiveSessionId;
            EnsureSessionCountersAligned(sessId);
        }
    }

    /// <summary>
    /// Checks whether a capture for the given malpractice category is currently permitted
    /// (armed, authenticated, within cooldown, and under the per-session Spark Free Tier cap)
    /// BEFORE invoking expensive GDI screen capture.
    /// </summary>
    public bool CanCaptureNow(string malpracticeCategory)
    {
        if (!_isExamCaptureArmed) return false;

        var session = _sessionProvider();
        if (session == null || session.IsOfflineBypass || string.IsNullOrWhiteSpace(session.ActiveSessionId))
            return false;

        EnsureSessionCountersAligned(session.ActiveSessionId);

        lock (_gateLock)
        {
            if (_sessionSnapshotCount >= _maxSnapshotsPerSession)
                return false;

            string catKey = string.IsNullOrWhiteSpace(malpracticeCategory) ? "General" : malpracticeCategory.Trim();
            if (_lastCategoryCaptureUtc.TryGetValue(catKey, out var lastUtc) &&
                (_utcNow() - lastUtc) < _categoryCooldown)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Clears all in-memory pending screenshots and resets session counters (zero disk persistence).
    /// </summary>
    public void ClearOfflineQueue()
    {
        lock (_gateLock)
        {
            _offlineQueue.Clear();
        }
    }

    public void ResetSessionCounters()
    {
        lock (_gateLock)
        {
            _lastCategoryCaptureUtc.Clear();
            _sessionSnapshotCount = 0;
            _trackedSessionId = null;
            _offlineQueue.Clear();
        }
    }

    /// <summary>
    /// Uploads screenshot proof to Cloud Firestore FIRST (incidentSnapshots/{incidentId}), then
    /// writes lightweight incident metadata to Firebase RTDB (incidents/{incidentId}) and flags
    /// the student's live status so Klyro Admin opens evidence instantaneously without buffering.
    /// </summary>
    public async Task<IncidentUploadResult> SubmitEvidenceAsync(
        IncidentEvidenceRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));

        if (!_isExamCaptureArmed)
        {
            return new IncidentUploadResult
            {
                Status = IncidentUploadStatus.SkippedDisarmed,
                ErrorMessage = "Capture is disarmed outside active exam."
            };
        }

        var session = _sessionProvider();
        if (session == null || session.IsOfflineBypass || string.IsNullOrWhiteSpace(session.ActiveSessionId))
        {
            return new IncidentUploadResult
            {
                Status = IncidentUploadStatus.SkippedUnauthenticated,
                ErrorMessage = "No live Firebase exam session active."
            };
        }

        EnsureSessionCountersAligned(session.ActiveSessionId);

        string categoryKey = string.IsNullOrWhiteSpace(request.MalpracticeCategory)
            ? "ScreenSharing"
            : request.MalpracticeCategory.Trim();

        DateTimeOffset nowUtc = _utcNow();
        lock (_gateLock)
        {
            if (_sessionSnapshotCount >= _maxSnapshotsPerSession)
            {
                Log($"Skipped '{categoryKey}' snapshot: session cap ({_maxSnapshotsPerSession}) reached.");
                return new IncidentUploadResult
                {
                    Status = IncidentUploadStatus.SkippedSessionCap,
                    ErrorMessage = $"Session snapshot limit ({_maxSnapshotsPerSession}) reached."
                };
            }

            if (_lastCategoryCaptureUtc.TryGetValue(categoryKey, out var lastUtc) &&
                (nowUtc - lastUtc) < _categoryCooldown)
            {
                return new IncidentUploadResult
                {
                    Status = IncidentUploadStatus.SkippedCooldown,
                    ErrorMessage = $"Category '{categoryKey}' is within {_categoryCooldown.TotalSeconds:0}s cooldown."
                };
            }

            // Reserve slot immediately so concurrent triggers do not race past cooldown/cap
            _lastCategoryCaptureUtc[categoryKey] = nowUtc;
            _sessionSnapshotCount++;
        }

        long nowMs = request.Frame?.CapturedAtMs > 0
            ? request.Frame.CapturedAtMs
            : nowUtc.ToUnixTimeMilliseconds();

        string incidentId = GenerateIncidentId(nowMs);
        var pending = BuildPendingItem(incidentId, session, request, nowMs);

        var result = await TryDeliverPendingItemAsync(pending, cancellationToken).ConfigureAwait(false);
        if (result.Status == IncidentUploadStatus.QueuedOffline)
        {
            EnqueueOffline(pending);
        }

        return result;
    }

    /// <summary>
    /// Flushes any RAM-queued offline incident captures once connectivity recovers.
    /// </summary>
    public async Task<int> FlushPendingQueueAsync(CancellationToken cancellationToken = default)
    {
        if (!_isExamCaptureArmed) return 0;

        await _flushLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        int delivered = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested && _isExamCaptureArmed)
            {
                PendingEvidenceItem? next;
                lock (_gateLock)
                {
                    if (_offlineQueue.Count == 0) break;
                    next = _offlineQueue.Peek();
                }

                var result = await TryDeliverPendingItemAsync(next, cancellationToken).ConfigureAwait(false);
                if (result.Status == IncidentUploadStatus.Uploaded)
                {
                    lock (_gateLock)
                    {
                        if (_offlineQueue.Count > 0 && ReferenceEquals(_offlineQueue.Peek(), next))
                        {
                            _offlineQueue.Dequeue();
                        }
                    }
                    delivered++;
                }
                else if (result.Status == IncidentUploadStatus.QueuedOffline)
                {
                    // Still offline or transient failure — keep head in queue for next network recovery
                    break;
                }
                else
                {
                    // Non-retriable validation/auth failure — drop poisoned entry
                    lock (_gateLock)
                    {
                        if (_offlineQueue.Count > 0 && ReferenceEquals(_offlineQueue.Peek(), next))
                        {
                            _offlineQueue.Dequeue();
                        }
                    }
                }
            }
        }
        finally
        {
            _flushLock.Release();
        }

        if (delivered > 0)
        {
            Log($"Flushed {delivered} queued malpractice evidence capture(s) after network recovery.");
        }

        return delivered;
    }

    private PendingEvidenceItem BuildPendingItem(
        string incidentId,
        FirebaseAuthSession session,
        IncidentEvidenceRequest request,
        long capturedAtMs)
    {
        string normalizedStudentEmail = FirebaseEmailKeyHelper.NormalizeEmail(session.Email);
        string studentKey = FirebaseEmailKeyHelper.ToEmailKey(normalizedStudentEmail);
        string? normalizedFacultyEmail = NormalizeValidFacultyEmail(session.AssignedFacultyEmail);

        return new PendingEvidenceItem
        {
            IncidentId = incidentId,
            SessionId = session.ActiveSessionId,
            StudentId = studentKey,
            StudentUid = session.Uid,
            StudentName = string.IsNullOrWhiteSpace(session.DisplayName) ? normalizedStudentEmail : session.DisplayName.Trim(),
            StudentEmail = normalizedStudentEmail,
            FacultyEmail = normalizedFacultyEmail,
            MachineName = Environment.MachineName,
            WindowsUser = Environment.UserName,
            Request = request,
            CapturedAtMs = capturedAtMs
        };
    }

    private async Task<IncidentUploadResult> TryDeliverPendingItemAsync(
        PendingEvidenceItem item,
        CancellationToken ct)
    {
        var opts = _optionsProvider();
        string? idToken;
        try
        {
            idToken = await _tokenProvider(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Evidence upload token fetch deferred ({item.IncidentId}): {ex.Message}");
            return new IncidentUploadResult
            {
                Status = IncidentUploadStatus.QueuedOffline,
                IncidentId = item.IncidentId,
                ErrorMessage = ex.Message
            };
        }

        if (string.IsNullOrWhiteSpace(idToken))
        {
            return new IncidentUploadResult
            {
                Status = IncidentUploadStatus.QueuedOffline,
                IncidentId = item.IncidentId,
                ErrorMessage = "No active ID token available."
            };
        }

        // STEP 1: Firestore-First upload of Base64 JPEG snapshot (so Klyro Admin renders instantaneously)
        bool hasValidFrame = item.Request.Frame != null &&
                             !string.IsNullOrWhiteSpace(item.Request.Frame.DataBase64) &&
                             item.Request.Frame.DataBase64.Length <= MaxFirestoreBase64Length;

        bool firestoreOk = item.FirestoreAlreadyUploaded;
        if (hasValidFrame && !firestoreOk)
        {
            var fsOutcome = await UploadFirestoreSnapshotAsync(opts, idToken, item, ct).ConfigureAwait(false);
            if (fsOutcome == TransportOutcome.TransientFailure)
            {
                return new IncidentUploadResult
                {
                    Status = IncidentUploadStatus.QueuedOffline,
                    IncidentId = item.IncidentId,
                    ErrorMessage = "Firestore snapshot upload deferred (offline/transient)."
                };
            }

            if (fsOutcome == TransportOutcome.PermanentFailure)
            {
                Log($"Firestore snapshot rejected permanently for {item.IncidentId}; continuing RTDB alert metadata.");
            }
            else
            {
                firestoreOk = true;
                item.FirestoreAlreadyUploaded = true;
            }
        }

        // STEP 2: RTDB incident metadata + student ALERT state (+ session Restricted status when holding exam)
        var rtdbOutcome = await UploadRtdbIncidentAndFlagsAsync(opts, idToken, item, ct).ConfigureAwait(false);
        if (rtdbOutcome == TransportOutcome.TransientFailure)
        {
            return new IncidentUploadResult
            {
                Status = IncidentUploadStatus.QueuedOffline,
                IncidentId = item.IncidentId,
                FirestoreUploaded = firestoreOk,
                ErrorMessage = "RTDB incident upload deferred (offline/transient)."
            };
        }

        if (rtdbOutcome == TransportOutcome.PermanentFailure)
        {
            return new IncidentUploadResult
            {
                Status = IncidentUploadStatus.Failed,
                IncidentId = item.IncidentId,
                FirestoreUploaded = firestoreOk,
                RtdbUploaded = false,
                ErrorMessage = "RTDB incident rejected by rules."
            };
        }

        int kb = Math.Max(1, (int)Math.Round((item.Request.Frame?.ByteSize ?? 0) / 1024.0));
        Log($"Uploaded malpractice proof {item.IncidentId} [{item.Request.MalpracticeCategory}, {item.Request.Frame?.DisplayCount ?? 1} display(s), {kb} KB] to Firestore + RTDB.");

        return new IncidentUploadResult
        {
            Status = IncidentUploadStatus.Uploaded,
            IncidentId = item.IncidentId,
            FirestoreUploaded = firestoreOk,
            RtdbUploaded = true
        };
    }

    private async Task<TransportOutcome> UploadFirestoreSnapshotAsync(
        FirebaseOptions opts,
        string idToken,
        PendingEvidenceItem item,
        CancellationToken ct)
    {
        var frame = item.Request.Frame!;
        string projectId = string.IsNullOrWhiteSpace(opts.ProjectId) ? "klyro-exam-admin" : opts.ProjectId.Trim();
        string url = $"https://firestore.googleapis.com/v1/projects/{Uri.EscapeDataString(projectId)}/databases/(default)/documents/incidentSnapshots?documentId={Uri.EscapeDataString(item.IncidentId)}";

        string payloadJson = BuildFirestoreDocumentJson(item, frame);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.Conflict)
            {
                return TransportOutcome.Success;
            }

            string errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Log($"Firestore snapshot POST failed (HTTP {(int)resp.StatusCode}) for {item.IncidentId}: {Truncate(errBody, 220)}");

            if ((int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.RequestTimeout || resp.StatusCode == (HttpStatusCode)429)
            {
                return TransportOutcome.TransientFailure;
            }
            return TransportOutcome.PermanentFailure;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Firestore snapshot network exception for {item.IncidentId}: {ex.Message}");
            return TransportOutcome.TransientFailure;
        }
    }

    /// <summary>
    /// Serializes the exact allowed Firestore REST v1 document payload matching deployed firestore.rules
    /// (zero extra unlisted fields; integerValue encoded as string per Firestore REST API spec).
    /// </summary>
    internal static string BuildFirestoreDocumentJson(PendingEvidenceItem item, CapturedEvidenceFrame frame)
    {
        int clampedWidth = Math.Clamp(frame.Width, 1, 4096);
        int clampedHeight = Math.Clamp(frame.Height, 1, 4096);
        int clampedByteSize = Math.Clamp(frame.ByteSize > 0 ? frame.ByteSize : Math.Max(1, (frame.DataBase64.Length * 3) / 4), 1, MaxFirestoreByteSize);
        long safeCapturedMs = item.CapturedAtMs > 0 ? item.CapturedAtMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var fields = new Dictionary<string, object>(12)
        {
            ["incidentId"] = new { stringValue = Truncate(item.IncidentId, 128) },
            ["sessionId"] = new { stringValue = Truncate(item.SessionId, 128) },
            ["studentId"] = new { stringValue = Truncate(item.StudentId, 128) },
            ["studentUid"] = new { stringValue = Truncate(item.StudentUid, 128) },
            ["facultyEmail"] = item.FacultyEmail != null
                ? (object)new { stringValue = item.FacultyEmail }
                : new { nullValue = (object?)null },
            ["mimeType"] = new { stringValue = "image/jpeg" },
            ["width"] = new { integerValue = clampedWidth.ToString(CultureInfo.InvariantCulture) },
            ["height"] = new { integerValue = clampedHeight.ToString(CultureInfo.InvariantCulture) },
            ["byteSize"] = new { integerValue = clampedByteSize.ToString(CultureInfo.InvariantCulture) },
            ["dataBase64"] = new { stringValue = frame.DataBase64 },
            ["capturedAtMs"] = new { integerValue = safeCapturedMs.ToString(CultureInfo.InvariantCulture) }
        };

        if (!string.IsNullOrEmpty(frame.SecondaryDataBase64) &&
            frame.SecondaryDataBase64.Length <= MaxFirestoreBase64Length)
        {
            fields["secondaryDataBase64"] = new { stringValue = frame.SecondaryDataBase64 };
        }

        return JsonSerializer.Serialize(new { fields });
    }

    private async Task<TransportOutcome> UploadRtdbIncidentAndFlagsAsync(
        FirebaseOptions opts,
        string idToken,
        PendingEvidenceItem item,
        CancellationToken ct)
    {
        var dbBase = opts.DatabaseUrl.TrimEnd('/');
        var authParam = Uri.EscapeDataString(idToken);
        var reqInfo = item.Request;
        var frame = reqInfo.Frame;

        int snapshotSizeKb = frame != null && frame.ByteSize > 0
            ? Math.Max(1, (int)Math.Round(frame.ByteSize / 1024.0))
            : 0;
        int displayCount = Math.Max(1, frame?.DisplayCount ?? 1);
        string capturedAtLabel = DateTimeOffset.FromUnixTimeMilliseconds(item.CapturedAtMs)
            .ToLocalTime()
            .ToString("h:mm tt", CultureInfo.InvariantCulture);

        var incidentPayload = new Dictionary<string, object?>
        {
            ["id"] = item.IncidentId,
            ["incidentId"] = item.IncidentId,
            ["sessionId"] = item.SessionId,
            ["studentId"] = item.StudentId,
            ["studentUid"] = item.StudentUid,
            ["studentName"] = item.StudentName,
            ["studentEmail"] = item.StudentEmail,
            ["facultyEmail"] = item.FacultyEmail,
            ["machineName"] = item.MachineName,
            ["windowsUser"] = item.WindowsUser,
            ["malpracticeCategory"] = reqInfo.MalpracticeCategory,
            ["issueType"] = reqInfo.IssueType,
            ["category"] = "security",
            ["priority"] = Math.Clamp(reqInfo.Priority, 1, 3),
            ["status"] = "PENDING_REVIEW",
            ["evidenceDeleted"] = false,
            ["snapshotSizeKb"] = snapshotSizeKb,
            ["displayCount"] = displayCount,
            ["displaySpecs"] = frame?.DisplaySpecs != null && frame.DisplaySpecs.Count > 0
                ? frame.DisplaySpecs
                : null,
            ["signalLabel"] = string.IsNullOrWhiteSpace(reqInfo.SignalLabel) ? reqInfo.IssueType : reqInfo.SignalLabel,
            ["captureLabel"] = string.IsNullOrWhiteSpace(reqInfo.CaptureLabel)
                ? $"{reqInfo.IssueType} · Desktop Capture"
                : reqInfo.CaptureLabel,
            ["captureDetail"] = reqInfo.CaptureDetail,
            ["detectedProcess"] = string.IsNullOrWhiteSpace(reqInfo.DetectedProcess) ? reqInfo.SignalLabel : reqInfo.DetectedProcess,
            ["actionTaken"] = reqInfo.ActionTaken,
            ["capturedAt"] = capturedAtLabel,
            ["capturedAtMs"] = item.CapturedAtMs,
            ["createdAtMs"] = item.CapturedAtMs
        };

        var putIncident = await SendJsonAsync(
            HttpMethod.Put,
            $"{dbBase}/incidents/{Uri.EscapeDataString(item.IncidentId)}.json?auth={authParam}",
            incidentPayload,
            ct).ConfigureAwait(false);

        if (putIncident != TransportOutcome.Success)
        {
            return putIncident;
        }

        // Best-effort live presence flags on student + session (do not fail incident if these race with exit)
        var followUpTasks = new List<Task>();
        if (!string.IsNullOrWhiteSpace(item.StudentId))
        {
            var studentPatch = new
            {
                examState = "ALERT",
                updatedAt = item.CapturedAtMs
            };
            followUpTasks.Add(SendJsonAsync(
                HttpMethod.Patch,
                $"{dbBase}/students/{Uri.EscapeDataString(item.StudentId)}.json?auth={authParam}",
                studentPatch,
                ct));
        }

        if (reqInfo.RestrictExamSession && !string.IsNullOrWhiteSpace(item.SessionId))
        {
            var sessionPatch = new
            {
                studentUid = item.StudentUid,
                assignedFacultyEmail = item.FacultyEmail ?? string.Empty,
                status = "Restricted",
                lastHeartbeatMs = item.CapturedAtMs
            };
            followUpTasks.Add(SendJsonAsync(
                HttpMethod.Patch,
                $"{dbBase}/sessions/{Uri.EscapeDataString(item.SessionId)}.json?auth={authParam}",
                sessionPatch,
                ct));
        }

        if (followUpTasks.Count > 0)
        {
            try { await Task.WhenAll(followUpTasks).ConfigureAwait(false); } catch { }
        }

        return TransportOutcome.Success;
    }

    private async Task<TransportOutcome> SendJsonAsync(HttpMethod method, string url, object payload, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(method, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                return TransportOutcome.Success;
            }

            string err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Log($"RTDB {method} failed (HTTP {(int)resp.StatusCode}): {Truncate(err, 200)}");

            if ((int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.RequestTimeout || resp.StatusCode == (HttpStatusCode)429)
            {
                return TransportOutcome.TransientFailure;
            }
            return TransportOutcome.PermanentFailure;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"RTDB {method} network exception: {ex.Message}");
            return TransportOutcome.TransientFailure;
        }
    }

    private void EnqueueOffline(PendingEvidenceItem item)
    {
        lock (_gateLock)
        {
            while (_offlineQueue.Count >= MaxOfflineQueueItems)
            {
                _offlineQueue.Dequeue();
            }
            _offlineQueue.Enqueue(item);
        }
        Log($"Queued evidence {item.IncidentId} in volatile RAM retry buffer ({PendingOfflineCount}/{MaxOfflineQueueItems}).");
    }

    private void EnsureSessionCountersAligned(string? activeSessionId)
    {
        if (string.IsNullOrWhiteSpace(activeSessionId)) return;
        lock (_gateLock)
        {
            if (!string.Equals(_trackedSessionId, activeSessionId, StringComparison.Ordinal))
            {
                _trackedSessionId = activeSessionId;
                _sessionSnapshotCount = 0;
                _lastCategoryCaptureUtc.Clear();
                _offlineQueue.Clear();
            }
        }
    }

    private static string GenerateIncidentId(long nowMs)
    {
        long suffix = (nowMs / 1000L) % 1_000_000L;
        string rand = Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
        return $"INC-{suffix:D6}-{rand}";
    }

    private static string? NormalizeValidFacultyEmail(string? rawEmail)
    {
        string clean = FirebaseEmailKeyHelper.NormalizeEmail(rawEmail);
        if (string.IsNullOrWhiteSpace(clean) || clean.Length < 5 || clean.Length > 254)
            return null;
        return ValidEmailRegex.IsMatch(clean) ? clean : null;
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private void Log(string message)
    {
        try { StatusLogged?.Invoke(this, message); } catch { }
    }

    public void Dispose()
    {
        SetExamCaptureArmed(false);
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
        _flushLock.Dispose();
    }

    private enum TransportOutcome
    {
        Success,
        TransientFailure,
        PermanentFailure
    }

    internal sealed class PendingEvidenceItem
    {
        public string IncidentId { get; init; } = string.Empty;
        public string SessionId { get; init; } = string.Empty;
        public string StudentId { get; init; } = string.Empty;
        public string StudentUid { get; init; } = string.Empty;
        public string StudentName { get; init; } = string.Empty;
        public string StudentEmail { get; init; } = string.Empty;
        public string? FacultyEmail { get; init; }
        public string MachineName { get; init; } = string.Empty;
        public string WindowsUser { get; init; } = string.Empty;
        public IncidentEvidenceRequest Request { get; init; } = new();
        public long CapturedAtMs { get; init; }
        public bool FirestoreAlreadyUploaded { get; set; }
    }
}
