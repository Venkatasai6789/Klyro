using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Klyro.Core.Authentication;
using Klyro.Core.Configuration;
using Xunit;

namespace Klyro.UnitTests;

public sealed class FirebaseIncidentEvidenceServiceTests
{
    private sealed class CapturedHttpCall
    {
        public HttpMethod Method { get; init; } = HttpMethod.Get;
        public string Url { get; init; } = string.Empty;
        public string? Authorization { get; init; }
        public string Body { get; init; } = string.Empty;
    }

    private sealed class RecordingHttpHandler : HttpMessageHandler
    {
        public List<CapturedHttpCall> Calls { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage>? CustomResponse { get; set; }
        public bool SimulateOffline { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content != null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : string.Empty;

            Calls.Add(new CapturedHttpCall
            {
                Method = request.Method,
                Url = request.RequestUri?.ToString() ?? string.Empty,
                Authorization = request.Headers.Authorization?.ToString(),
                Body = body
            });

            if (SimulateOffline)
            {
                throw new HttpRequestException("Simulated network offline");
            }

            if (CustomResponse != null)
            {
                return CustomResponse(request);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }
    }

    private static FirebaseAuthSession CreateActiveSession() => new()
    {
        Uid = "uid-student-123",
        Email = "Student.One@gmail.com",
        DisplayName = "Student One",
        AssignedFacultyEmail = "Faculty.Lead@gmail.com",
        AssignedFacultyName = "Prof. Lead",
        ActiveSessionId = "SES-9001",
        IdToken = "fake-firebase-id-token",
        ExpiresAtUtc = DateTime.UtcNow.AddMinutes(45)
    };

    private static CapturedEvidenceFrame CreateSampleFrame(bool dualScreen = false) => new()
    {
        DataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("FAKE-JPEG-PRIMARY-BYTES")),
        SecondaryDataBase64 = dualScreen
            ? Convert.ToBase64String(Encoding.UTF8.GetBytes("FAKE-JPEG-SECONDARY-BYTES"))
            : null,
        Width = 1280,
        Height = 720,
        ByteSize = dualScreen ? 182_000 : 94_000,
        DisplayCount = dualScreen ? 2 : 1,
        DisplaySpecs = dualScreen
            ? new[] { "Primary 1920x1080", "Display 2 1920x1080" }
            : new[] { "Primary 1920x1080" },
        CapturedAtMs = 1_760_000_000_000
    };

    [Fact]
    public async Task SubmitEvidenceAsync_WhenDisarmedOnPreflight_NeverUploadsOrCallsNetwork()
    {
        var handler = new RecordingHttpHandler();
        using var http = new HttpClient(handler);
        var session = CreateActiveSession();

        using var service = new FirebaseIncidentEvidenceService(
            () => session,
            () => new FirebaseOptions(),
            _ => Task.FromResult<string?>("fake-token"),
            httpClient: http);

        Assert.False(service.IsExamCaptureArmed);
        Assert.False(service.CanCaptureNow("ScreenRecording"));

        var result = await service.SubmitEvidenceAsync(new IncidentEvidenceRequest
        {
            MalpracticeCategory = "ScreenRecording",
            IssueType = "Screen Recording",
            Frame = CreateSampleFrame()
        });

        Assert.Equal(IncidentUploadStatus.SkippedDisarmed, result.Status);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task SubmitEvidenceAsync_UploadsFirestoreFirstWithStrictRulesSchemaThenRtdb()
    {
        var handler = new RecordingHttpHandler();
        using var http = new HttpClient(handler);
        var session = CreateActiveSession();

        using var service = new FirebaseIncidentEvidenceService(
            () => session,
            () => new FirebaseOptions { ProjectId = "klyro-exam-admin" },
            _ => Task.FromResult<string?>("id-token-xyz"),
            httpClient: http);

        service.SetExamCaptureArmed(true);

        var result = await service.SubmitEvidenceAsync(new IncidentEvidenceRequest
        {
            MalpracticeCategory = "DualScreen",
            IssueType = "Dual Screen",
            SignalLabel = "Display Guard · 2 screens",
            DetectedProcess = "Display 2",
            CaptureLabel = "Dual Display Proof · Monitor 1 & Monitor 2",
            CaptureDetail = "Two monitors detected.",
            ActionTaken = "Exam view restricted until resolved",
            RestrictExamSession = true,
            Priority = 1,
            Frame = CreateSampleFrame(dualScreen: true)
        });

        Assert.Equal(IncidentUploadStatus.Uploaded, result.Status);
        Assert.True(result.FirestoreUploaded);
        Assert.True(result.RtdbUploaded);
        Assert.False(string.IsNullOrWhiteSpace(result.IncidentId));

        // Firestore MUST be Call #0, RTDB /incidents/{id} MUST be Call #1
        Assert.True(handler.Calls.Count >= 3);
        Assert.Contains("firestore.googleapis.com/v1/projects/klyro-exam-admin/databases/(default)/documents/incidentSnapshots?documentId=", handler.Calls[0].Url);
        Assert.Equal("Bearer id-token-xyz", handler.Calls[0].Authorization);
        Assert.Contains($"/incidents/{result.IncidentId}.json", handler.Calls[1].Url);
        Assert.Equal(HttpMethod.Put, handler.Calls[1].Method);

        // Verify strict firestore.rules field allowlist (zero unlisted fields!)
        var allowedFields = new HashSet<string>
        {
            "incidentId", "sessionId", "studentId", "studentUid", "facultyEmail",
            "mimeType", "width", "height", "byteSize", "dataBase64",
            "secondaryDataBase64", "capturedAtMs"
        };

        using var fsDoc = JsonDocument.Parse(handler.Calls[0].Body);
        var fieldsEl = fsDoc.RootElement.GetProperty("fields");
        foreach (var prop in fieldsEl.EnumerateObject())
        {
            Assert.Contains(prop.Name, allowedFields);
        }

        Assert.Equal(result.IncidentId, fieldsEl.GetProperty("incidentId").GetProperty("stringValue").GetString());
        Assert.Equal("image/jpeg", fieldsEl.GetProperty("mimeType").GetProperty("stringValue").GetString());
        Assert.Equal("faculty.lead@gmail.com", fieldsEl.GetProperty("facultyEmail").GetProperty("stringValue").GetString());
        Assert.Equal("uid-student-123", fieldsEl.GetProperty("studentUid").GetProperty("stringValue").GetString());
        Assert.True(fieldsEl.TryGetProperty("secondaryDataBase64", out var secProp));
        Assert.False(string.IsNullOrWhiteSpace(secProp.GetProperty("stringValue").GetString()));

        // Verify RTDB incident record matches database.rules.json studentEmail lowercase check
        using var rtdbDoc = JsonDocument.Parse(handler.Calls[1].Body);
        Assert.Equal("student.one@gmail.com", rtdbDoc.RootElement.GetProperty("studentEmail").GetString());
        Assert.Equal("faculty.lead@gmail.com", rtdbDoc.RootElement.GetProperty("facultyEmail").GetString());
        Assert.Equal("DualScreen", rtdbDoc.RootElement.GetProperty("malpracticeCategory").GetString());
        Assert.Equal(2, rtdbDoc.RootElement.GetProperty("displayCount").GetInt32());

        // Verify session was patched to Restricted when RestrictExamSession == true
        Assert.Contains(handler.Calls, c => c.Method == HttpMethod.Patch && c.Url.Contains("/sessions/SES-9001.json") && c.Body.Contains("\"Restricted\""));
    }

    [Fact]
    public async Task SubmitEvidenceAsync_SilentBehavioralEvent_DoesNotRestrictExamSession()
    {
        var handler = new RecordingHttpHandler();
        using var http = new HttpClient(handler);
        var session = CreateActiveSession();

        using var service = new FirebaseIncidentEvidenceService(
            () => session,
            () => new FirebaseOptions(),
            _ => Task.FromResult<string?>("id-token-xyz"),
            httpClient: http);

        service.SetExamCaptureArmed(true);

        var result = await service.SubmitEvidenceAsync(new IncidentEvidenceRequest
        {
            MalpracticeCategory = "ShortcutAbuse",
            IssueType = "Blocked Shortcut",
            SignalLabel = "Shortcut Guard · PrintScreen",
            RestrictExamSession = false,
            Frame = CreateSampleFrame(dualScreen: false)
        });

        Assert.Equal(IncidentUploadStatus.Uploaded, result.Status);
        Assert.DoesNotContain(handler.Calls, c => c.Url.Contains("/sessions/SES-9001.json"));
    }

    [Fact]
    public async Task SubmitEvidenceAsync_EnforcesPerCategoryCooldownAndMaxSessionCap()
    {
        var handler = new RecordingHttpHandler();
        using var http = new HttpClient(handler);
        var session = CreateActiveSession();
        DateTimeOffset clock = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

        using var service = new FirebaseIncidentEvidenceService(
            () => session,
            () => new FirebaseOptions(),
            _ => Task.FromResult<string?>("id-token-xyz"),
            httpClient: http,
            categoryCooldown: TimeSpan.FromSeconds(45),
            maxSnapshotsPerSession: 2,
            utcNowProvider: () => clock);

        service.SetExamCaptureArmed(true);

        // 1st capture succeeds
        var r1 = await service.SubmitEvidenceAsync(new IncidentEvidenceRequest { MalpracticeCategory = "ShortcutAbuse", Frame = CreateSampleFrame() });
        Assert.Equal(IncidentUploadStatus.Uploaded, r1.Status);

        // Immediate repeat of same category blocked by 45s cooldown
        clock = clock.AddSeconds(10);
        var r2 = await service.SubmitEvidenceAsync(new IncidentEvidenceRequest { MalpracticeCategory = "ShortcutAbuse", Frame = CreateSampleFrame() });
        Assert.Equal(IncidentUploadStatus.SkippedCooldown, r2.Status);

        // Different category succeeds immediately (counts toward cap of 2)
        var r3 = await service.SubmitEvidenceAsync(new IncidentEvidenceRequest { MalpracticeCategory = "FocusLoss", Frame = CreateSampleFrame() });
        Assert.Equal(IncidentUploadStatus.Uploaded, r3.Status);

        // After cooldown expires, 3rd snapshot is blocked by maxSnapshotsPerSession == 2
        clock = clock.AddSeconds(60);
        var r4 = await service.SubmitEvidenceAsync(new IncidentEvidenceRequest { MalpracticeCategory = "ScreenRecording", Frame = CreateSampleFrame() });
        Assert.Equal(IncidentUploadStatus.SkippedSessionCap, r4.Status);
    }

    [Fact]
    public async Task SubmitEvidenceAsync_WhenOffline_QueuesInRamFlushesOnRecoveryAndWipesOnDisarm()
    {
        var handler = new RecordingHttpHandler { SimulateOffline = true };
        using var http = new HttpClient(handler);
        var session = CreateActiveSession();

        using var service = new FirebaseIncidentEvidenceService(
            () => session,
            () => new FirebaseOptions(),
            _ => Task.FromResult<string?>("id-token-xyz"),
            httpClient: http,
            categoryCooldown: TimeSpan.Zero);

        service.SetExamCaptureArmed(true);

        var offlineResult = await service.SubmitEvidenceAsync(new IncidentEvidenceRequest
        {
            MalpracticeCategory = "ScreenSharing",
            Frame = CreateSampleFrame()
        });

        Assert.Equal(IncidentUploadStatus.QueuedOffline, offlineResult.Status);
        Assert.Equal(1, service.PendingOfflineCount);

        // Recover connectivity and flush
        handler.SimulateOffline = false;
        int flushed = await service.FlushPendingQueueAsync();

        Assert.Equal(1, flushed);
        Assert.Equal(0, service.PendingOfflineCount);

        // Enqueue again while offline, then disarm on exit -> queue must wipe immediately
        handler.SimulateOffline = true;
        await service.SubmitEvidenceAsync(new IncidentEvidenceRequest
        {
            MalpracticeCategory = "FocusLoss",
            Frame = CreateSampleFrame()
        });
        Assert.Equal(1, service.PendingOfflineCount);

        service.SetExamCaptureArmed(false);
        Assert.Equal(0, service.PendingOfflineCount);
    }
}
