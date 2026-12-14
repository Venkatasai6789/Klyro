# Klyro Remote Administration & Proctoring Portal — Option 2 Design Specification

**Date:** 2026-12-14  
**Status:** Draft (Pending Approval)  
**Selected Architecture:** Option 2 — React on Vercel + Cloud Firestore + Firebase Realtime Database (RTDB) SSE Stream (Zero Separate Backend Server)  
**Target Repository:** `Klyro` (`.NET 8` / WinUI 3 desktop client + new `web/admin-portal` React SPA)

---

## 1. Intent & Why

Klyro currently locks down Windows exam machines effectively, but operational control during live exams has four major gaps:

1. **No live fleet visibility:** [WebServer.cs](../../src/Klyro.Admin/WebServer.cs) only listens on `http://localhost:5050` with in-memory state, and [MainPage.xaml.cs](../../src/Klyro.App/MainPage.xaml.cs) never transmits session heartbeats to it. Faculty cannot see how many students are signed in, which workstation/Windows account each student is using, or how long they have been active.
2. **Static, leakable exit password:** Exit authorization in [MainPage.xaml.cs](../../src/Klyro.App/MainPage.xaml.cs#L2143-L2161) and [LaunchPage.xaml.cs](../../src/Klyro.App/LaunchPage.xaml.cs#L1792-L1803) checks a single static `exitPin` from [default.json](../../config/default.json#L26) plus **five hardcoded override PINs** (`270905`, `123456`, `999999`, `000000`, `888888`). If one student observes the PIN, every laptop in the exam hall is compromised.
3. **No remote exit or live violation evidence:** Faculty must physically walk to every laptop to close Klyro or verify a remote-access / screen-sharing violation, and violation evidence is only saved locally.
4. **Hidden CPU overhead on outdated lab hardware:** Klyro currently runs a `1 ms` `HighResolutionTimer(1)` polling loop in [NetworkMonitor.cs](../../src/Klyro.Core/Network/NetworkMonitor.cs#L99-L190), spawns `netsh.exe` every `2 s` in [WifiSignalService.cs](../../src/Klyro.Core/Network/WifiSignalService.cs#L25-L38), and enumerates OS processes twice every `1.5 s` (including expensive `MainWindowTitle` queries) across [SecurityWatchdog.cs](../../src/Klyro.Core/Security/SecurityWatchdog.cs#L131-L135) and [IProcessProvider.cs](../../src/Klyro.Core/Security/RemoteAccess/IProcessProvider.cs#L33-L59). Adding cloud telemetry without fixing these hotspots would lag older college PCs.

This design solves all four problems without requiring a dedicated backend server to host or maintain: a **React dashboard deployed on Vercel** talks directly to **Firebase (Auth + Cloud Firestore + RTDB)**, while **Klyro** communicates via lightweight native `.NET 8` `HttpClient` calls and a single idle HTTPS Server-Sent Events (SSE) stream.

---

## 2. Goals, Non-Goals & Anti-Goals

### Goals (v1 Scope)
- **Live Student & Workstation Visibility:** Real-time dashboard showing total active count, student Google display name & Gmail, computer/machine name (`Environment.MachineName`), Windows account name (`Environment.UserName`), live active duration (`Xh Ym`, ticking client-side from server start time), exam state (`ACTIVE`, `RESTRICTED`, `EXITED`), and network/Wi-Fi health.
- **Strict Hierarchical Role Access (Enforced in Database Rules):**
  - **Super Admin:** Full visibility and control across all faculties and students; adds/removes faculty Gmail IDs; **instantly enables/disables any faculty member’s access via a live toggle**; adds, imports (CSV), assigns, or moves students under specific faculties; manages unassigned students.
  - **Faculty:** Signs in with Google; **cannot** add, remove, or reassign students; can view and control **only** students assigned to them; strictly isolated from all other faculties (Faculty 1 cannot access Faculty 2 and vice versa); immediately blocked if toggled disabled by Super Admin.
- **Per-Student Offline Rotating 6-Digit Exit PIN (RFC 6238 TOTP):** Unique per-session secret rotating every `30 s` (Google Authenticator algorithm) with automatic Windows clock-drift compensation. Visible only to Super Admin and that student’s enabled faculty. Works **100% offline** after the initial post-login sync.
- **Instant Remote Exit (< 1 s when online):** Faculty or Super Admin clicks **Exit** (single student or confirmed bulk "Exit All My Students") in React -> Klyro receives the command over RTDB SSE -> displays a **non-cancellable 5-second countdown overlay** -> disposes workers, restores Windows keyboard/touchpad hooks, and terminates cleanly via [App.ExitCompletely()](../../src/Klyro.App/App.xaml.cs#L101-L144).
- **Automatic Violation Screenshot Evidence in Firestore:** When [SecurityWatchdog.cs](../../src/Klyro.Core/Security/SecurityWatchdog.cs) detects screen sharing or remote access, Klyro captures the desktop on a low-priority background thread, downscales & JPEG-compresses it (`960×540`, ~60–150 KB, hard-capped `< 300 KB` Base64), and uploads it to a dedicated Firestore `incidentSnapshots/{incidentId}` document so faculty and Super Admin can inspect visual proof and remotely authorize recheck/resume.
- **Low-End & Outdated Hardware Readiness:** Zero UI-thread stalls, `< 2%` average background CPU overhead for telemetry + security monitoring on 2-core / 4 GB RAM Windows 10 systems, and remediation of the four existing Klyro CPU hotspots.
- **Auditability & Exam Operations:** Immutable action log (`auditLogs`), duplicate-login detection (same Gmail active on two machines), and post-exam CSV export.

### Non-Goals (Deferred Beyond v1)
- Continuous live video/webcam/screen streaming (too heavy for outdated CPUs, campus Wi-Fi, and Firebase free tier).
- Full LMS/exam authoring inside the React portal (Klyro still hosts external platforms such as CodeChef / HackerRank / Google Forms).
- macOS or Linux desktop Klyro clients (Windows 10/11 x64 remains the only desktop target).
- Built-in chat/audio calling between faculty and students.

### Anti-Goals (Must Never Happen)
- **Never ship Firebase Admin credentials, service-account JSON keys, or static master secrets inside `Klyro.App` or `config/*.json`.**
- **Never rely on React UI hiding alone for Faculty 1 ↔ Faculty 2 isolation or the Faculty disable toggle** — all boundaries must fail closed inside Firestore and RTDB Security Rules.
- **Never leave hardcoded override PINs (`270905`, `123456`, `999999`, `000000`, `888888`) active in production builds.**
- **Never embed screenshots inside live `sessions/{sessionId}` documents** (would bloat every listener update and risk Firestore’s `1 MiB` document limit).
- **Never block the WinUI UI thread on network calls, GDI screen capture, or JPEG encoding.**

---

## 3. Constraints & Resource Budgets

| Constraint Area | Hard Limit / Reality | Design Response |
| :--- | :--- | :--- |
| **Desktop Platform** | Windows 10 (19041+) / Windows 11 x64, `.NET 8`, WinUI 3, WebView2 | Native `HttpClient` + `System.Security.Cryptography.HMACSHA1` + Win32 GDI/WIC; zero heavy gRPC or third-party Firebase C++ SDKs |
| **Outdated Lab Hardware** | Dual-core CPU (Celeron / older i3), 4 GB RAM, spinning HDD, Windows Defender active | Event-driven networking, single-pass process scan without `MainWindowTitle`, `15 s` Wi-Fi polling, idle SSE stream, `ThreadPriority.Lowest` JPEG encoding |
| **Firestore Free Tier (Spark)** | 50,000 reads/day, 20,000 writes/day, 1 GiB storage, **1 MiB max doc size** | Routine heartbeats & commands run on RTDB (0 Firestore reads/writes); Firestore written only on session start, state transition, violation, and exit; screenshots stored in separate docs capped `< 300 KB` |
| **RTDB Free Tier (Spark)** | 10 GB/month downloads, 1 GB storage, 100 simultaneous connections | SSE payload is tiny (~150 B/command); heartbeats are ~120 B every `30 s`; note that scaling past 100 simultaneous laptops requires Firebase Blaze pay-as-you-go (still pennies/exam) |
| **Campus Network Reality** | Volatile Wi-Fi + captive portal (`http://172.16.103.254:8090/`) | TOTP works 100% offline post-login; remote exit queues in RTDB and fires immediately on reconnect; violation screenshots queue locally in memory and retry on reconnect |
| **Frontend Hosting** | Vercel static/SPA deployment (Hobby or Pro) | Pure Vite + React + TypeScript SPA with public Firebase client config (`VITE_FIREBASE_*`); zero separate backend servers |

---

## 4. Approaches Considered & Trade-Offs

| Approach | Summary | Trade-Offs | Verdict |
| :--- | :--- | :--- | :--- |
| **Option 1: Pure Cloud Firestore (REST Polling)** | Single database (Firestore). Klyro polls command docs every `4–5 s` via REST; React uses `onSnapshot`. | Simplest single-DB rules, **but** `4–5 s` remote-exit delay and severe Spark read-quota burn (`100 students × 15 polls/min × 120 min = 180,000 reads/exam` > `50,000/day` free limit). | Rejected (quota cliff & polling lag) |
| **Option 2: Cloud Firestore + Firebase RTDB SSE Stream** | Both inside one free Firebase project, zero backend server. Firestore stores roles, roster, sessions, TOTP secrets, incidents & compressed screenshots. RTDB handles only idle SSE commands (`< 1 s` Remote Exit) and `30 s` presence pings. | Instant `< 1 s` remote exit, near-zero idle CPU on old PCs, ~95% fewer Firestore reads/writes (Spark-friendly), zero backend to host. Trade-off: maintain two small rule files (Firestore + RTDB) and dual-commit faculty/roster ACL changes from Super Admin UI; signed-in faculty browser reads its assigned students’ TOTP secrets to render live 6-digit codes. | **Selected by User** |
| **Option 3: Option 2 + Thin Vercel `/api/*` Serverless Routes** | Adds Vercel serverless functions (Firebase Admin SDK) so raw TOTP secrets never reach browser JS and Super Admin actions run server-side. | Strongest defense against a curious/compromised faculty browser inspecting DevTools, still one Vercel deployment. Trade-off: adds service-account secret management in Vercel + serverless API surface to maintain. | Deferred (clean future upgrade path if threat model requires hiding raw TOTP secrets from faculty browsers) |

---

## 5. System Architecture & Core Flows

### 5.1 High-Level Component Architecture

```mermaid
flowchart LR
    subgraph StudentPC ["Student Windows PC (Klyro.App / .NET 8)"]
        OAUTH["GoogleExternalOAuthService<br/>(PKCE -> Google IdToken)"]
        FBASE["FirebaseAuthBridge<br/>(signInWithIdp -> Student JWT)"]
        TOTP["TotpService<br/>(RFC 6238 + Clock Offset)"]
        TELEM["CloudSessionCoordinator<br/>(Firestore REST + RTDB Presence)"]
        SSE["RtdbCommandStreamClient<br/>(Idle HTTPS SSE Listener)"]
        WD["SecurityWatchdog<br/>(Optimized Single-Pass Scan)"]
        SNAP["ViolationScreenshotService<br/>(Low-Prio GDI -> 960x540 JPEG)"]
        UI["MainPage / Exit Countdown UI"]
    end

    subgraph Firebase ["Firebase Project (Zero Custom Backend)"]
        FAUTH["Firebase Authentication<br/>(Google Provider)"]
        FS["Cloud Firestore<br/>(superAdmins, faculty, roster,<br/>sessions, sessionSecrets,<br/>incidents, incidentSnapshots, auditLogs)"]
        RTDB["Firebase Realtime Database<br/>(/acl, /sessionMeta, /presence, /commands)"]
    end

    subgraph Vercel ["React Admin Portal (Vercel SPA)"]
        SA["Super Admin Workspace<br/>(Faculty Toggle, Roster/CSV,<br/>Global Monitor, Unassigned)"]
        FAC["Faculty Workspace<br/>(Scoped Students, Live TOTP,<br/>Remote Exit, Evidence Viewer)"]
    end

    OAUTH --> FBASE
    FBASE -->|HTTPS REST| FAUTH
    TELEM -->|Start / State / Exit| FS
    TELEM -->|30s Presence PATCH| RTDB
    SNAP -->|Compressed JPEG Base64| FS
    WD -->|Violation Event| SNAP
    WD -->|Violation Event| TELEM
    RTDB -->|Push < 1s SSE| SSE
    SSE -->|EXIT / LOCK / RECHECK| UI
    TOTP -->|Offline PIN Verify| UI

    Vercel -->|Google Sign-In| FAUTH
    SA -->|onSnapshot + Writes| FS
    SA -->|ACL Mirror Writes| RTDB
    FAC -->|Scoped onSnapshot| FS
    FAC -->|Scoped Command Write + Presence Read| RTDB
```

### 5.2 Key End-to-End Flows

#### Flow A: Student Sign-In, Firebase Handshake & TOTP Provisioning
1. Student completes existing RFC 8252 PKCE Google sign-in in [GoogleExternalOAuthService.cs](../../src/Klyro.App/GoogleExternalOAuthService.cs), producing `GoogleOAuthTokenResult` containing `IdToken`, `AccessToken`, and `AuthenticatedUser`.
2. `FirebaseAuthBridge` exchanges `IdToken` via Firebase Auth REST `POST https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp?key={WebApiKey}` to obtain a student-scoped Firebase `idToken` (1-hour lifetime) + `refreshToken` (stored in memory / existing DPAPI `OAuthSessionStore`), and refreshes it automatically before expiry.
3. Klyro reads the HTTP `Date` response header from Firebase to compute `clockOffsetMs = serverUtcMs - localUtcMs` (protecting TOTP against inaccurate student Windows clocks).
4. Klyro reads its single roster document `GET /roster/{normalizedEmail}` (allowed only for the student’s own email) to resolve `assignedFacultyEmail` (or `"UNASSIGNED"` if not on the roster).
5. Klyro generates a cryptographically random 20-byte (160-bit) `totpSecret` in memory (`RandomNumberGenerator.GetBytes(20)` -> Base32), creates:
   - Firestore `sessions/{sessionId}` (metadata: machine name, Windows user, Gmail, display name, `startedAt = serverTimestamp()`, `assignedFacultyEmail`, `examState = "ACTIVE"`, `appVersion`).
   - Firestore `sessionSecrets/{sessionId}` (write-once secret + `clockOffsetMs`).
   - RTDB `/sessionMeta/{sessionId}` (`{ studentUid, assignedFacultyKey }`) and initial `/presence/{sessionId}`.
6. Klyro opens the idle SSE stream on RTDB `/commands/{sessionId}.json?auth={idToken}`.
7. If the student signs in on a second machine while another session for the same `studentEmail` has a fresh heartbeat (`< 90 s`), React flags **Duplicate Login** on both rows for faculty and Super Admin.

#### Flow B: Offline Rotating 6-Digit Exit PIN (RFC 6238 TOTP)
1. **Faculty/Admin view (React):** Reads `sessionSecrets/{sessionId}` (permitted by Firestore Rules only for Super Admin or that student’s `enabled == true` faculty), computes RFC 6238 `HMAC-SHA1`, 6 digits, `30 s` period in browser Web Crypto API, and displays `XXX XXX` with a smooth 30-second countdown ring.
2. **Student exit (Klyro):** Faculty clicks Exit (or presses exit shortcut) on the student’s laptop and enters the 6-digit code in `ExitPinPasswordBox`.
3. `TotpService.Validate(enteredPin, sessionSecret, clockOffsetMs)` checks the current 30-second window plus `±1` step (`±30 s` grace for typing delay / slight drift) using constant-time comparison (`CryptographicOperations.FixedTimeEquals`), with a local rate limit (5 failed attempts -> 15-second cooldown) and replay protection (cannot reuse an already-accepted step).
4. Works **100% offline** even if campus Wi-Fi drops after step 5 of Flow A.
5. On valid PIN: Klyro attempts a best-effort final `EXITED` (`exitReason: "TOTP_PIN"`) write to Firestore/RTDB (with a `1.5 s` timeout so offline exit never hangs), logs locally, and calls `App.ExitCompletely()`.

#### Flow C: Instant Remote Exit (and Other Remote Commands)
1. Enabled faculty (for their assigned student) or Super Admin clicks **Remote Exit** in React (confirmation modal; also supports **Exit All My Students** with typed/explicit confirmation).
2. React writes a command object to RTDB `/commands/{sessionId}/{cmdId}` (`{ type: "EXIT", reason: "Ended by invigilator", issuedBy: callerEmail, issuedAt: ServerValue.TIMESTAMP }`) and logs an entry to Firestore `auditLogs`.
3. Klyro’s `RtdbCommandStreamClient` receives the SSE `put` event within `< 1 s`, acknowledges receipt by writing `ackAt` to `/commands/{sessionId}/{cmdId}/ackAt`, and invokes the UI dispatcher.
4. `MainPage` displays a **non-cancellable full-screen countdown overlay** (*"Your examination session is being closed by your invigilator — exiting in 5 seconds..."*, ticking `5 → 0`, keyboard/escape blocked).
5. At `0`, Klyro marks Firestore `sessions/{sessionId}` as `examState: "EXITED"`, `exitReason: "REMOTE_EXIT"`, `exitBy: cmd.issuedBy`, `endedAt: serverTimestamp()`, clears `/presence/{sessionId}`, disposes all workers/watchdogs, and calls `App.ExitCompletely()`.
6. **Offline/Captive-Portal Resilience:** If the student’s Wi-Fi was down when faculty clicked Exit, the command remains in RTDB; the instant `NetworkMonitor` restores connectivity and SSE reconnects, Klyro immediately receives the queued `EXIT` command and executes Steps 4–5.

#### Flow D: Automatic Violation Screenshot Capture → Firestore
1. `SecurityWatchdog` detects a confirmed remote-access or screen-sharing violation (RDP, AnyDesk, TeamViewer, Chrome Remote Desktop banner, OBS, etc.) and fires `RemoteAccessViolationDetected`.
2. **Capture-before-conceal ordering (sub-100 ms target):**
   - Immediately trigger `ViolationScreenshotService.CaptureDesktopFrameAsync()` (Win32 `GetDC(0)` + `BitBlt` into an in-memory bitmap — captures the actual desktop including Chrome Remote Desktop / AnyDesk windows & sharing banners, unlike `RenderTargetBitmap`).
   - Immediately **conceal** `ExamWebView` (`Visibility.Collapsed`) and show `SecurityRestrictionOverlay` on the UI thread without waiting for compression or upload.
3. On a dedicated `ThreadPriority.Lowest` background task (so old CPUs never stutter):
   - Downscale raw frame to max `960×540` (preserving aspect ratio) using high-speed bilinear scaling.
   - Encode to **JPEG at 60% quality** via Windows Imaging Component (WIC / `Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId`, already available in WinUI 3 with zero extra NuGet packages!).
   - If Base64 size exceeds `280 KB`, re-encode once at `45%` quality / `768×432` to guarantee the Firestore document stays safely under `350 KB` (far below Firestore’s `1 MiB` hard limit).
4. **Deduplication & Upload:** Max 1 screenshot per unique `incidentId` (with a `30 s` per-session capture cooldown). Upload:
   - Light metadata doc to Firestore `incidents/{incidentId}` (`hasSnapshot: true`, `snapshotMeta`, `category`, `details`, `assignedFacultyEmail`, `reviewStatus: "PENDING_REVIEW"`).
   - Image payload doc to Firestore `incidentSnapshots/{incidentId}` (`dataBase64`, `mimeType: "image/jpeg"`, `width`, `height`, `byteSize`, `capturedAt`).
   - If offline, keep at most the last 2 compressed byte arrays in an in-memory retry queue (`< 300 KB` total RAM) and flush on reconnect.
5. **Faculty / Super Admin Review:** React receives the new `incidents` doc live via `onSnapshot` (red alert badge + toast — **without** downloading the image yet). When faculty clicks **Inspect Evidence**, React performs a single `getDoc(incidentSnapshots/{incidentId})` to render the JPEG, and can click **Authorize Recheck** (writes `AUTHORIZE_RECHECK` to RTDB `/commands/{sessionId}`) or **Remote Exit**.

#### Flow E: Instant Super Admin Faculty Enable/Disable Toggle
1. Super Admin toggles a faculty member’s switch (`Enabled ↔ Disabled`) in the **Faculty Management** panel.
2. React performs a dual-write:
   - Firestore `faculty/{facultyEmail}` -> `{ enabled: false, updatedAt: serverTimestamp(), updatedBy: superAdminEmail }`.
   - RTDB `/acl/faculty/{emailKey}` -> `{ enabled: false, updatedAt: ServerValue.TIMESTAMP }`.
   - Firestore `auditLogs` -> records `FACULTY_DISABLED` / `FACULTY_ENABLED`.
3. **Immediate Enforcement:**
   - The disabled faculty member’s live Firestore `onSnapshot` listeners immediately fail with `permission-denied`, and React’s auth listener detects `faculty.enabled === false` and redirects them to an **"Access Disabled by Administrator"** screen, wiping cached student state/TOTP secrets from memory.
   - Any direct API/DevTools attempt to read Firestore sessions/secrets or write RTDB remote-exit commands is immediately rejected by Security Rules.

---

## 6. Firebase Data Model & Security Rules Architecture

### 6.1 Key Normalization Convention
- **Firestore email keys:** `email.Trim().ToLowerInvariant()` (e.g., `faculty1@college.edu`).
- **RTDB email keys (`emailKey`):** RTDB prohibits `.` in keys. Valid Gmail/Google Workspace addresses only contain `[a-z0-9._+-@]` (no `# $ [ ] /`). We deterministically transform `email.toLowerCase().replaceAll(".", ",")` (e.g., `faculty1@college,edu`). Both Klyro and React share this exact helper, and RTDB Security Rules compute `auth.token.email.toLowerCase().replace('.', ',')` (Note: Firebase RTDB rule `replace()` replaces all occurrences of the substring; verify in Firebase Emulator tests during implementation).

### 6.2 Cloud Firestore Collections

| Collection / Document Path | Purpose | Key Fields | Write Owner | Read Access |
| :--- | :--- | :--- | :--- | :--- |
| `superAdmins/{email}` | Super Admin allowlist (bootstrapped via Console/seed script) | `active: bool`, `displayName`, `createdAt` | Console / Existing Super Admin | Super Admin + self (`get` only) |
| `faculty/{email}` | Faculty allowlist & live permission toggle | `email`, `displayName`, `department?`, `enabled: bool`, `addedBy`, `createdAt`, `updatedAt` | Super Admin only | Super Admin + self (`get` only) |
| `roster/{studentEmail}` | Authoritative student → faculty assignment | `studentEmail`, `studentName?`, `rollNo?`, `assignedFacultyEmail`, `batch?`, `updatedBy`, `updatedAt` | Super Admin only | Super Admin; assigned **enabled** Faculty (scoped query); student self (`get` only) |
| `sessions/{sessionId}` | Live & completed Klyro browser sessions | `sessionId`, `uid`, `studentEmail`, `displayName`, `machineName`, `windowsUser`, `osVersion`, `assignedFacultyEmail`, `examId`, `examState`, `networkState`, `wifiSignalPercent`, `startedAt`, `lastStateChangeAt`, `endedAt?`, `exitReason?`, `exitBy?`, `appVersion` | Student (`create` + limited `update` on own `uid`); Super Admin (reassign/close); assigned enabled Faculty (status note only) | Super Admin; assigned **enabled** Faculty (scoped query); student self (`get`) |
| `sessionSecrets/{sessionId}` | Per-session TOTP secret (write-once, never readable by student) | `sessionId`, `uid`, `studentEmail`, `assignedFacultyEmail`, `totpSecretBase32`, `clockOffsetMs`, `periodSeconds: 30`, `digits: 6`, `createdAt` | Student (`create` once only, immutable after creation); Super Admin (`update` `assignedFacultyEmail` on reassignment, `delete` on cleanup) | **Super Admin + assigned enabled Faculty ONLY** (student `read: false`) |
| `incidents/{incidentId}` | Security violation alerts (lightweight metadata) | `incidentId`, `sessionId`, `uid`, `studentEmail`, `assignedFacultyEmail`, `machineName`, `category`, `classification`, `details`, `decision`, `detectedProcesses[]`, `hasSnapshot`, `snapshotMeta`, `reviewStatus`, `createdAt`, `reviewedBy?`, `reviewedAt?` | Student (`create` for own session); Super Admin & assigned enabled Faculty (`update` review/resolve fields) | Super Admin; assigned **enabled** Faculty (scoped query) |
| `incidentSnapshots/{incidentId}` | Separate compressed JPEG evidence docs (lazy-loaded) | `incidentId`, `sessionId`, `uid`, `assignedFacultyEmail`, `mimeType: "image/jpeg"`, `width`, `height`, `byteSize`, `dataBase64` (`< 350 KB`), `capturedAt` | Student (`create` once, size-validated in rules) | Super Admin; assigned **enabled** Faculty (never listed in bulk; fetched on click) |
| `auditLogs/{logId}` | Append-only governance & exit audit trail | `actorEmail`, `actorRole`, `action`, `targetType`, `targetId`, `details`, `createdAt` | Authenticated Super Admin / enabled Faculty (`create` only; immutable — no update/delete) | Super Admin (all); enabled Faculty (own entries) |

### 6.3 Firebase Realtime Database (RTDB) Tree

```json
{
  "acl": {
    "superAdmins": {
      "superadmin@college,edu": true
    },
    "faculty": {
      "faculty1@college,edu": { "enabled": true, "updatedAt": 1734120000000 }
    }
  },
  "sessionMeta": {
    "<sessionId>": {
      "studentUid": "<firebaseUid>",
      "studentEmailKey": "student1@college,edu",
      "assignedFacultyKey": "faculty1@college,edu"
    }
  },
  "presence": {
    "<sessionId>": {
      "lastSeen": 1734120300000,
      "examState": "ACTIVE",
      "networkState": "ONLINE",
      "wifiSignal": 88,
      "activeSeconds": 1420
    }
  },
  "commands": {
    "<sessionId>": {
      "<cmdId>": {
        "type": "EXIT",
        "reason": "Exam ended by faculty",
        "payload": null,
        "issuedBy": "faculty1@college.edu",
        "issuedAt": 1734120350000,
        "ackAt": null
      }
    }
  }
}
```

### 6.4 Security Rules Invariants (Fail-Closed)
- **Email Verification Required:** Every rule checks `request.auth != null && request.auth.token.email_verified == true`.
- **Anti-Spoofing Roster Binding:** On `sessions/{sessionId}` and `sessionSecrets/{sessionId}` `create`, Firestore Rules look up `roster/{callerEmail()}` via `get()`/`exists()` and enforce that `request.resource.data.assignedFacultyEmail` matches the Super Admin’s roster record (or `"UNASSIGNED"` if absent). A student cannot assign themselves to another faculty or hide from their invigilator.
- **Faculty Isolation:** Every read/query by a faculty account requires `isEnabledFaculty() && resource.data.assignedFacultyEmail == callerEmail()`. Faculty 1 attempting to read or query Faculty 2’s sessions, secrets, incidents, or screenshots receives `PERMISSION_DENIED`.
- **Faculty Cannot Modify Roster or Faculty List:** `roster/*` and `faculty/*` allow writes **only** when `isSuperAdmin()`.
- **RTDB Command Authorization:** Writing `/commands/{sessionId}/{cmdId}` requires either `/acl/superAdmins/{callerKey} == true` OR (`/acl/faculty/{callerKey}/enabled == true && /sessionMeta/{sessionId}/assignedFacultyKey == callerKey`). The student (`studentUid == auth.uid`) can read `/commands/{sessionId}` and write **only** `ackAt`.
- **Screenshot Size Guard:** Firestore rule on `incidentSnapshots/{incidentId}` enforces `request.resource.data.dataBase64.size() <= 400000` (hard ceiling ~400 KB) and `request.resource.data.mimeType == "image/jpeg"`.
- **Mid-Exam Reassignment Consistency (My Call):** When Super Admin reassigns a student from Faculty 1 to Faculty 2 while a session is live, the React Super Admin service updates `roster/{email}`, active `sessions/{id}`, `sessionSecrets/{id}`, open `incidents` for that session, and RTDB `/sessionMeta/{id}/assignedFacultyKey` in a coordinated batch so Faculty 1 immediately loses access and Faculty 2 immediately gains access.

---

## 7. Klyro Desktop Client (`.NET 8` / WinUI 3) Integration & Performance Plan

### 7.1 New Modules & Existing Files Touched

| Location | New / Modified | Responsibility |
| :--- | :--- | :--- |
| `src/Klyro.Core/Configuration/KlyroConfiguration.cs` | Modified | Add `CloudOptions` section (`Enabled`, `FirebaseProjectId`, `FirebaseWebApiKey`, `RtdbBaseUrl`, `HeartbeatIntervalSeconds = 30`, `AllowDevOverridePins = false`, `ScreenshotMaxWidth = 960`, `ScreenshotJpegQuality = 60`, `StrictRosterMode = false`). |
| `src/Klyro.Core/Security/TotpService.cs` | **New** | Pure `.NET 8` RFC 6238 TOTP generator/validator (`HMAC-SHA1`, 6 digits, 30s period, `±1` step tolerance, clock-offset support, constant-time compare, replay guard, 5-strike rate limiter). Zero external packages. |
| `src/Klyro.Core/Cloud/FirebaseAuthClient.cs` | **New** | Exchanges Google `IdToken` via `signInWithIdp` REST endpoint, handles silent token refresh (`securetoken.googleapis.com/v1/token`), captures server `Date` header for clock-drift offset. |
| `src/Klyro.Core/Cloud/FirestoreRestClient.cs` | **New** | Ultra-lightweight JSON-to-Firestore-Value REST client using one shared `HttpClient` (`SocketsHttpHandler` pooled). Handles `GetRoster`, `UpsertSession`, `CreateSessionSecret`, `CreateIncident`, `UploadIncidentSnapshot`. |
| `src/Klyro.Core/Cloud/RtdbCommandStreamClient.cs` | **New** | Single idle HTTPS SSE stream (`Accept: text/event-stream`) listening on `/commands/{sessionId}.json`, plus lightweight `30 s` `/presence/{sessionId}` PATCH. Auto-pauses when `NetworkMonitor` reports `OFFLINE`/`CAPTIVE_PORTAL`, reconnects with capped jittered backoff (`2 s → 30 s`) on recovery. |
| `src/Klyro.Core/Cloud/CloudSessionCoordinator.cs` | **New** | Orchestrates student session lifecycle, TOTP secret lifecycle, offline incident/screenshot retry queue (max 2 snapshots in RAM), and command dispatch events (`RemoteExitRequested`, `ScreenLockChanged`, `TimerAdjustmentRequested`, `BroadcastReceived`, `RecheckAuthorized`). |
| `src/Klyro.App/ViolationScreenshotService.cs` | **New** | Fast Win32 GDI desktop capture (`GetDC`/`BitBlt`), low-priority background downscale to `960×540`, WIC JPEG encode (`60%` -> fallback `45%` if > 280 KB Base64), cooldown & deduplication. |
| `src/Klyro.App/MainPage.xaml` & `MainPage.xaml.cs` | Modified | Wire `CloudSessionCoordinator`; replace static/hardcoded exit PIN validation with `TotpService` (removing the 5 hardcoded PINs from production); add non-cancellable 5-second **Remote Exit Countdown Overlay**, **Remote Lock Overlay**, and **Broadcast Banner**; hook `HandleRuntimeRemoteAccessViolation` to capture-before-conceal + cloud incident upload; handle remote `AUTHORIZE_RECHECK` and timer extension. |
| `src/Klyro.App/LaunchPage.xaml.cs` | Modified | Remove the 5 hardcoded fallback PINs in production (`VerifyInvigilatorPin` lines 1792–1803); pass Google `IdToken` / `OAuthSessionRecord` cleanly to `MainPage` for Firebase Auth exchange; handle offline-bypass fallback behavior cleanly. |
| `src/Klyro.Core/Network/NetworkMonitor.cs` | Modified (**Perf**) | Remove `HighResolutionTimer(1)` and 1,000 Hz spin loop; switch to `NetworkChange.NetworkAvailabilityChanged` + calm `2,000–3,000 ms` `ManualResetEventSlim.Wait`. |
| `src/Klyro.Core/Tabs/WifiPortalTabWorker.cs` & `WifiSignalService.cs` | Modified (**Perf**) | Throttle `netsh.exe` polling from `2 s` to `15 s` (and prefer native Win32 `wlanapi.dll` P/Invoke with `netsh` fallback so zero child processes spawn on supported systems). |
| `src/Klyro.Core/Security/SecurityWatchdog.cs` & `IProcessProvider.cs` | Modified (**Perf**) | Remove unused `proc.MainWindowTitle` call inside `SystemProcessProvider.GetRunningProcesses()` (eliminates O(N×W) Win32 calls every 1.5s); share a single `Process.GetProcesses()` snapshot across both `EvaluateRunningProcesses()` and `RemoteControlProcessDetector`; make scan interval adaptive (`2.0 s` normal, `3.0 s` on `Environment.ProcessorCount <= 2`). |

### 7.2 Hardcoded PIN Removal & Offline-From-Boot Fallback (My Call)
- **Production default (`AllowDevOverridePins = false`):** The 5 hardcoded PINs (`270905`, `123456`, `999999`, `000000`, `888888`) are **completely disabled** in production builds.
- **Offline after initial login (99% of cases):** Works automatically via per-session TOTP synced during login.
- **Offline from second zero (no internet ever reached at launch):** If a machine boots with zero connectivity and uses the offline invigilator bypass before reaching Firebase, Klyro can optionally fall back to an **exam-wide TOTP seed** (configured per exam in DPAPI-encrypted/signed exam config, never a static 6-digit PIN) — or if unconfigured, only the configured `examConfig.Security.OfflineEmergencyTotpSeed` rotating code (shown only to Super Admin in React). Static `270905` is restricted strictly to `Development` environment configs (`config/development.json`).

### 7.3 Outdated Hardware Verification Targets
- **Idle background CPU (telemetry + watchdog + network monitor combined):** `< 2%` on a 2-core Intel Celeron / Core i3 CPU (down from current high wake-rate `1 ms` timer + `2 s` `netsh.exe` spawns).
- **Additional RAM footprint for cloud module:** `< 15 MB` total working set.
- **UI thread stall during violation screenshot capture:** `< 50 ms` (only the GDI frame copy runs quickly before concealment; downscale, JPEG compression, and HTTPS upload run asynchronously at `ThreadPriority.Lowest`).

---

## 8. React Admin & Faculty Portal (Vercel) Design

### 8.1 Tech Stack & Project Placement
- **Location:** `web/admin-portal/` inside the `Klyro` repository (independent `package.json`, deployed to Vercel with Root Directory = `web/admin-portal`).
- **Stack:** Vite + React 19 + TypeScript + Tailwind CSS v4 + Firebase JS SDK v11 (`firebase/auth`, `firebase/firestore`, `firebase/database`) + native Web Crypto API (`crypto.subtle` HMAC-SHA1 for client-side TOTP rendering — zero heavy crypto bundles).
- **Authentication:** Google Sign-In via Firebase Auth (`signInWithPopup`). On sign-in, React checks `superAdmins/{email}` then `faculty/{email}`:
  - Super Admin active → enters **Super Admin Workspace**.
  - Faculty `enabled == true` → enters **Scoped Faculty Workspace**.
  - Faculty `enabled == false` → displays **"Access Disabled by Super Admin"** screen (live listener immediately re-enables or kicks out if toggled).
  - Unlisted email → displays **"Unauthorized Account"** screen and signs out.

### 8.2 Workspace Screens & Key Interactions

#### Super Admin Workspace
1. **Overview & Global Live Monitor:**
   - KPI strip: Total Signed-In Students, Active Exams, Offline/Captive-Portal, Open Security Incidents, Duplicate Logins, Unassigned Students.
   - Filterable table across all faculties (filter by Faculty, Status, Search by Gmail / Computer Name / Windows User).
   - Live active duration (`01h 24m`) computed client-side via a single shared `1 s` React interval from each session’s `startedAt` server timestamp (**zero extra Firestore reads/writes**).
   - Per-student **Rotating 6-Digit Exit PIN** cell (click-to-reveal or toggleable live view with 30-second countdown ring + copy button).
   - Per-student actions: **Remote Exit**, **Freeze/Unfreeze Screen**, **+5m / +10m Timer**, **Send Notice**, **Inspect Violations**.
   - **Unassigned Students** tab/filter for laptops signed in with Google accounts not yet mapped in `roster`.
2. **Faculty Management Panel:**
   - Add Faculty by Gmail ID + Display Name + Department.
   - Live **Enable / Disable Toggle Switch** on every faculty card/row (dual-commits to Firestore `faculty/{email}` + RTDB `/acl/faculty/{emailKey}` + writes `auditLogs`), showing instant confirmation and count of assigned students.
   - Remove Faculty (blocks deletion if students are still assigned unless reassigned first).
3. **Student Roster & Bulk Assignment Panel:**
   - Assign individual student Gmail IDs to a selected faculty, move/reassign students between faculties (updates active sessions atomically), or upload a **CSV (`studentEmail,studentName,facultyEmail,batch`)** with preview & validation before commit.
4. **Security Violations & Evidence Drawer:**
   - Real-time incident feed across all sessions (red alert badge + optional sound).
   - Clicking an incident lazily fetches `incidentSnapshots/{incidentId}` once, displays the captured JPEG screenshot with full metadata (machine name, offending process/banner, timestamp), and provides **Authorize Recheck** (resumes student exam after clean check) or **Remote Exit**.
5. **Audit Log & CSV Export:**
   - Searchable log of all exits (who clicked Remote Exit vs. who used Rotating PIN), faculty toggles, roster edits, and incident resolutions, with one-click **Export Exam Session CSV**.

#### Faculty Workspace (Strictly Scoped)
- Identical live monitoring, rotating 6-digit PIN viewer, Remote Exit (single + confirmed **Exit All My Students**), Screen Lock / Broadcast / Timer grace, Violation Evidence Drawer, and CSV export — **strictly filtered to `assignedFacultyEmail == myEmail`**.
- **No Faculty Management tab and no Add/Remove Student controls** (read-only roster badge showing their assigned students, e.g., `10 Assigned Students`).
- Live listener on `faculty/{myEmail}` immediately locks the UI and clears memory if Super Admin toggles them disabled.

### 8.3 Fate of Local `Klyro.Admin` (`localhost:5050`) (My Call)
- `Klyro.Admin` CLI commands (`diagnostics`, `remote-check`, `validate-config`, `export`) remain intact for IT lab troubleshooting.
- Its local `WebServer.cs` (`localhost:5050`) becomes **legacy/optional local-dev fallback**; when `Cloud.Enabled == true` (production default), Klyro syncs incidents and sessions to Firebase instead of pointing candidates at `http://localhost:5050/security-incident`.

---

## 9. Skill, Subagent & Tool Execution Map

This table maps every workstream of Option 2 to the exact skills, specialist subagents, and verification tools to invoke during implementation (after design approval):

| Phase / Workstream | Primary Skills / Subagents to Use | Artifacts / Code Produced | Verification Method |
| :--- | :--- | :--- | :--- |
| **0. Implementation Planning** | `writing-plans` *(invoked immediately after this design doc is approved)* | Step-by-step task plan with exact file edits, commands, and test cases | Plan review against this design spec |
| **1. Firebase Auth, Firestore & RTDB Setup** | `firebase-auth-basics`, `firebase-firestore` | `firebase.json`, `.firebaserc`, `firestore.indexes.json`, seed script for initial Super Admin | Firebase Local Emulator Suite startup & seed verification |
| **2. Security Rules Authoring & Audit** | **`firestore-rules-author` subagent** *(mandatory for `firestore.rules`)*, `firebase-security-rules-auditor`, `tdd` | `firebase/firestore.rules`, `firebase/database.rules.json`, automated Rules unit tests | `@firebase/rules-unit-testing` proving: Faculty 1 cannot read Faculty 2, disabled Faculty immediately blocked, student cannot read `sessionSecrets` or spoof `assignedFacultyEmail`, snapshot > 400 KB rejected |
| **3. Klyro Low-End Hardware Optimization** | `tdd`, `codebase-design` | Optimized `NetworkMonitor.cs`, `WifiPortalTabWorker.cs`, `WifiSignalService.cs`, `SecurityWatchdog.cs`, `IProcessProvider.cs` | Existing 285+ `dotnet test` suite + new unit tests + Windows CPU/wake-rate profiling |
| **4. Klyro TOTP, Cloud Sync, Remote Exit & Screenshots** | `tdd`, `codebase-design` | `TotpService.cs`, `FirebaseAuthClient.cs`, `FirestoreRestClient.cs`, `RtdbCommandStreamClient.cs`, `CloudSessionCoordinator.cs`, `ViolationScreenshotService.cs`, `MainPage` & `LaunchPage` updates | `dotnet test` (RFC 6238 official test vectors, clock-drift tests, SSE reconnect/backoff tests, JPEG `< 300 KB` compression tests, hardcoded-PIN rejection tests) |
| **5. React Admin & Faculty Portal UI** | `frontend-design`, `tailwind-design-system`, `emil-design-eng`, `react-best-practices`, `vercel-composition-patterns`, `web-design-guidelines` | `web/admin-portal/` (Auth Gate, Super Admin Workspace, Faculty Workspace, Live TOTP Ring, CSV Roster Importer, Violation Screenshot Drawer, Audit Export) | TypeScript build (`tsc --noEmit`), Vitest unit tests (TOTP browser vs. C# parity tests), Playwright E2E / browser verification |
| **6. Vercel Deployment & Env Configuration** | `deploy-to-vercel`, `env-vars`, `vercel-cli`, `deployments-cicd` | `web/admin-portal/vercel.json`, `.env.example`, live preview & production Vercel deployment | Live HTTPS deployment check + Firebase Authorized Domains verification |
| **7. Full End-to-End Verification & Review** | `verification`, `webapp-testing`, `code-review`, `review-security` | E2E verification report covering: Klyro login → live React row → TOTP offline exit → Remote Exit `< 1 s` → violation screenshot → Faculty disable toggle | Browser + live Klyro desktop test + security & standards code review |

---

## 10. Phased Implementation Roadmap

1. **Phase 1 — Firebase Project & Fail-Closed Security Rules:** Define `firestore.rules` (via `firestore-rules-author`), `database.rules.json`, composite indexes, Super Admin bootstrap script, and automated emulator security tests covering every role boundary and toggle case.
2. **Phase 2 — Klyro Outdated-Hardware Performance Pass:** Eliminate the `1 ms` `NetworkMonitor` spin loop, throttle/native-ize `WifiSignalService`, and deduplicate `SecurityWatchdog` process scanning without `MainWindowTitle`. Confirm all existing `dotnet test` suites stay green.
3. **Phase 3 — Klyro Core Cloud & TOTP Engine (`Klyro.Core`):** Build and unit-test `TotpService` (RFC 6238 vectors + clock drift + rate limit), `FirebaseAuthClient`, `FirestoreRestClient`, `RtdbCommandStreamClient` (SSE + backoff), and `CloudSessionCoordinator`.
4. **Phase 4 — Klyro Desktop UI & Screenshot Capture (`Klyro.App`):** Integrate `CloudSessionCoordinator` into `LaunchPage`/`MainPage`, remove hardcoded production fallback PINs, build the 5-second non-cancellable Remote Exit overlay, Remote Lock overlay, Broadcast banner, and low-priority `ViolationScreenshotService` (`960×540` JPEG → `incidentSnapshots`).
5. **Phase 5 — React Admin & Faculty Portal (`web/admin-portal`):** Build Google Auth gate, Super Admin workspace (Faculty Enable/Disable toggle, Roster + CSV import, Global Live Monitor, Unassigned bucket), Scoped Faculty workspace (Live TOTP cards, Remote Exit + Exit All, Violation Screenshot Evidence Drawer, Audit Log & CSV Export), and verify C# ↔ JS TOTP parity.
6. **Phase 6 — Deploy to Vercel & End-to-End Verification:** Deploy to Vercel, configure Firebase Authorized Domains & env vars, run end-to-end live tests (online remote exit, Wi-Fi disconnect + offline TOTP exit, screen-share violation screenshot, instant Faculty disable toggle, and CPU/RAM check on low-spec hardware).

---

## 11. What's Left to the Builder

The builder is free to settle these tactical details without coming back for design approval:
- Exact visual theme palette, iconography, component library choice (e.g., Radix/shadcn primitives vs. clean Tailwind components) inside `web/admin-portal`, provided the dashboard stays clean, dense enough for 50+ students, and clearly separates Super Admin vs. Faculty controls.
- Exact Firestore composite index definitions required by the scoped `where("assignedFacultyEmail", "==", ...)` + `orderBy(...)` queries.
- Exact SSE parser state machine implementation details in `RtdbCommandStreamClient` (standard `event:` / `data:` framing + keep-alive handling).
- Whether `WifiSignalService` uses `wlanapi.dll` P/Invoke immediately or keeps `netsh.exe` throttled to `15 s` with `wlanapi.dll` as a follow-up (either satisfies the CPU target, though `wlanapi.dll` is preferred).
- Test framework specifics for `web/admin-portal` (Vitest + Testing Library + Firebase Emulator).
- Retention/cleanup utility script or manual "Archive / Clear Exam Sessions" Super Admin button to purge old `incidentSnapshots` so Firestore stays comfortably within the 1 GiB free storage tier across semesters.
