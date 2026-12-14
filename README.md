<div align="center">

<img src="docs/assets/klyro_logo.png" alt="Klyro Logo" width="140" style="margin-bottom: 16px;" />

# Klyro — Secure Assessment Browser

**Enterprise-Grade, Resilient Windows Kiosk Browser Engineered for High-Stakes Coding Examinations**

[![GitHub Release](https://img.shields.io/badge/Release-v2.0.0-2B61CF?logo=github)](https://github.com/Venkatasai6789/Klyro/releases)
[![Tests Passing](https://img.shields.io/badge/Tests-368%20Passed-10B981?style=flat&logo=checkmarx)](https://github.com/Venkatasai6789/Klyro)
[![Framework](https://img.shields.io/badge/.NET-8.0%20LTS-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![UI Framework](https://img.shields.io/badge/UI-WinUI%203%20%7C%20Windows%20App%20SDK-0078D4?logo=windows)](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-0078D7?logo=windows11)](https://www.microsoft.com/windows)
[![License](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

<br />

<p align="center">
  <a href="#-quick-download--releases"><b>Download Binary</b></a> •
  <a href="#-user-interface-walkthrough"><b>Visual Tour</b></a> •
  <a href="#-key-architectural-features"><b>Key Features</b></a> •
  <a href="#-building-from-source"><b>Build Guide</b></a> •
  <a href="#-command-line-reference"><b>CLI Flags</b></a> •
  <a href="#-documentation"><b>Docs</b></a>
</p>

---

</div>

## 📌 Overview

**Klyro** is a production-hardened, tamper-resistant examination browser engineered specifically for academic institutions, universities, and competitive testing environments. 

Traditional lockdown browsers often crash, wipe written student source code, or lock out students when volatile campus Wi-Fi networks disconnect or captive portal leases expire. Klyro eliminates this critical vulnerability through a patent-grade **Dual-WebView State Isolation Architecture**, preserving written code in-place while providing seamless captive portal re-authentication, Google Workspace authentication, and proctor bypass mechanisms.

> **GitHub Repository:** [https://github.com/Venkatasai6789/Klyro.git](https://github.com/Venkatasai6789/Klyro.git)

---

## 🚀 Quick Download & Setup (Windows x64)

### 📦 Recommended: Standalone Windows Setup Installer
Download the official single-file installer executable directly via GitHub Releases:

💿 **[Download Klyro Setup Installer (`Klyro-Setup-v2.0.0-win-x64.exe`)](https://github.com/Venkatasai6789/Klyro/releases/latest)**

- **Single Self-Contained Executable**: Zero archive extraction or manual copying required. Simply run the installer executable to start the 4-step guided setup wizard.
- **Embedded Application Payload**: Full secure browser engine, assets, and runtime dependencies bundled inside the single `.exe`.
- **SHA-256 Checksum**: Cryptographically verifiable against supply-chain tampering.
- **Portable ZIP Alternative**: `Klyro-v2.0.0-win-x64.zip` is also provided for portable lab deployments.

---

## 💿 Software Installation Wizard (`Install-Klyro.ps1` & `Klyro.Setup.exe`)

When installing Klyro, candidates and system administrators are guided through a cohesive 4-step modern graphical installation wizard:

1. **Screen 01: License Agreement & Terms of Use**
   - Full scrollable Terms and Conditions (MIT Software License, Academic Assessment Integrity, Keyboard Suppression & Lockdown Policies, Dual-WebView Network Handling, and Zero-Telemetry Privacy Commitment).
   - Mandatory acceptance radial buttons:
     - `( ) I accept the terms in the License Agreement`
     - `(•) I do not accept the terms in the License Agreement` (Next button is strictly disabled until accepted).

2. **Screen 02: Installation Options & Shortcuts**
   - Target destination folder selection (defaults to `C:\Klyro` with real-time disk space calculation and folder browsing).
   - Shortcut creation radial buttons:
     - `(•) Create Desktop and Start Menu shortcuts (Recommended)`
     - `( ) Create Desktop shortcut only`
     - `( ) Create Start Menu shortcut only`
     - `( ) Do not create any shortcuts`
   - Automated file security: MOTW zone removal (`Zone.Identifier` unblocking) and Windows user access control permissions.

3. **Screen 03: Ready to Install & Live Progress**
   - Pre-install summary card displaying chosen target path, shortcut preferences, and security flags.
   - Prominent **Install** action button.
   - Smooth animated progress bar (0% $\rightarrow$ 100%) with real-time status ticker and live activity logging.

4. **Screen 04: Installation Completed**
   - Success badge and executable path confirmation.
   - Interactive checkbox: `[✓] Launch Klyro Secure Assessment Browser now`.
   - **Finish** button completing setup and seamlessly launching Klyro.

---

## 📸 User Interface Walkthrough

Klyro v2.0.0 introduces an adaptive **System / Light / Dark** appearance engine, **Inter & Inter Display** typography, and soft **Sapphire-Cobalt** brand CTAs built with hardware-accelerated WinUI 3 composition.

### Screen 01: Startup & Diagnostic Pipeline
*Sequential pre-flight health checks validating runtime environments, network latency, and security hooks (10% $\rightarrow$ 100% Ready).*

<div align="center">
  <img src="docs/assets/screen1_startup_light.png" alt="Screen 01: Startup & Diagnostics (Light)" width="850" />
</div>

---

### Screen 02: Welcome & Theme Preferences (System / Light / Dark)
*First-flight welcome experience featuring a live System / Light / Dark palette selector (defaulting to System style), security posture badges, and clear candidate instructions.*

<div align="center">
  <img src="docs/assets/screen2_welcome_light.png" alt="Screen 02: Welcome & Theme Selector (Light)" width="420" />
  &nbsp;&nbsp;
  <img src="docs/assets/screen2_welcome_dark.png" alt="Screen 02: Welcome & Theme Selector (Dark)" width="420" />
</div>

---

### Screen 03: Google Account Setup & Authentication
*50/50 split layout preserving full-bleed hero artwork alongside high-contrast Google Workspace sign-in and institutional proctor override access.*

<div align="center">
  <img src="docs/assets/screen3_google_setup_light.png" alt="Screen 03: Google Account Setup (Light)" width="850" />
</div>

---

### Screen 04: Google Account Connected
*Dynamic post-authentication confirmation reflecting the verified student identity, interactive account switcher, and hardware readiness transition.*

<div align="center">
  <img src="docs/assets/screen4_account_connected_light.png" alt="Screen 04: Google Account Connected (Light)" width="850" />
</div>

---

### Screen 05: Workstation Preparation & Pre-Flight Launch
*Dedicated system readiness overview in both Light and Dark themes before initiating live telemetry and kiosk lockdown.*

<div align="center">
  <img src="docs/assets/screen5_prepare_light.png" alt="Screen 05: Prepare Workstation (Light)" width="420" />
  &nbsp;&nbsp;
  <img src="docs/assets/screen5_prepare_dark.png" alt="Screen 05: Prepare Workstation (Dark)" width="420" />
</div>

---

### Screen 06 & Screen 07: Live Telemetry Verification & Security Shield
*Real-time pre-flight probe verification (Screen 06) and zero-tolerance remote access / screen-sharing intervention (Screen 07).*

<div align="center">
  <img src="docs/assets/screen6_verifying_light.png" alt="Screen 06: Live Telemetry Verification" width="420" />
  &nbsp;&nbsp;
  <img src="docs/assets/screen7_remote_access_light.png" alt="Screen 07: Remote Access Shield" width="420" />
</div>

---

### Locked Browser Shell: Exam Workspace (Light & Dark Themes)
*Minimal monochromatic top bar, adaptive surface hierarchy (`--canvas` $\rightarrow$ `--shell` $\rightarrow$ `--surface`), and isolated WebView2 assessment viewport.*

<div align="center">
  <img src="docs/assets/main_home_light.png" alt="Main Browser Workspace (Light)" width="420" />
  &nbsp;&nbsp;
  <img src="docs/assets/main_home_dark.png" alt="Main Browser Workspace (Dark)" width="420" />
</div>

---

### Browser Popovers, Security Guard & Invigilator Exit PIN
*Account identity popover, live Wi-Fi telemetry popover, strict domain allowlist block guard, and proctor-authenticated exit PIN modal across Light and Dark themes.*

<div align="center">
  <img src="docs/assets/main_profile_light.png" alt="Account Profile Popover" width="275" />
  &nbsp;
  <img src="docs/assets/main_wifi_light.png" alt="Wi-Fi Telemetry Popover" width="275" />
  &nbsp;
  <img src="docs/assets/main_blocked_light.png" alt="Security URL Block Guard" width="275" />
</div>
<br />
<div align="center">
  <img src="docs/assets/main_pin_light.png" alt="Invigilator Exit PIN Modal (Light)" width="420" />
  &nbsp;&nbsp;
  <img src="docs/assets/main_pin_dark.png" alt="Invigilator Exit PIN Modal (Dark)" width="420" />
</div>

---

## 🛡️ Key Architectural Features

### 1. Dual-WebView Zero State-Loss Architecture
- **Primary Exam Context (`ExamWebView`)**: Hosts the coding platform (e.g. CodeChef, HackerRank, custom exam portals) under a strictly enforced canonical allowlist.
- **Secondary Recovery Context (`RecoveryWebView`)**: Instantiated on-demand in an isolated modal **only** when captive portal re-authentication is required.
- **Zero Loss Guarantee**: The primary browser context is frozen/blurred in-place; student code in the browser editor is never cleared, refreshed, or lost during network dropouts.

### 2. Deterministic Multi-Probe Network Health Engine
- Continuously probes four deterministic endpoints across dedicated worker threads:
  1. Default Gateway (`ARP / ICMP`)
  2. Campus Captive Portal (`http://172.16.103.254:8090/`)
  3. Internet Connectivity Probe (`https://www.gstatic.com/generate_204`)
  4. Assessment Target Endpoint (e.g., `codechef.com`)
- Damped state machine requires consecutive failures before triggering recovery, preventing UI disruption during transient Wi-Fi jitter.

### 3. Layered Kiosk Security & 3-Layer Remote Access Detection (Defense-in-Depth)
- **Windows Shell Launcher v2**: Replaces `explorer.exe` on designated exam user accounts (`KLYRO-EXAM`), disabling task switching, desktop shells, and notification trays.
- **Windows Defender Application Control (WDAC)**: Hardware-enforced policy whitelisting only signed Klyro binaries and Microsoft WebView2 dependencies.
- **Low-Level Keyboard Hook**: Blocks disruptive and exploratory key combinations:
  - `Alt + Tab`, `Alt + Esc`, `Alt + Space`
  - `Windows Key`, `Ctrl + Esc`, `Ctrl + Shift + Esc`
  - `PrintScreen`, `Win + Shift + S`
- **3-Layer Remote Access & Screen Sharing Detection Engine**:
  - **Layer A (Terminal Services & Session Architecture)**: Directly queries Windows Terminal Services (`WTSQuerySessionInformationW`). Accurately differentiates active RDP connections from disconnected sessions (`WTSDisconnected`) and local console stations (`WinStationName == "Console"` / `%SESSIONNAME% == "Console"`). Eliminates the classic Windows artifact where disconnecting RDP leaves a stale `SM_REMOTESESSION` flag until system reboot.
  - **Layer B (Process-Table & Remoting Daemon Inspection)**: Immediate zero-tolerance detection of remote access binaries, daemons, and background workers (`remoting_desktop`, `remote_assistance_host`, `remote_assistance_host_uiaccess`, `quickassist`, `msra`, `splashtop`, `TeamViewer`, `AnyDesk`).
  - **Layer C (Top-Level Window Banner Scanning)**: Continuous Win32 window enumeration (`EnumWindows` / `GetWindowTextW`) scanning for active screen sharing indicator banners, including Chrome Remote Desktop (`"Your desktop is currently shared with..."`), Quick Assist, and conference overlays.
- **Fail-Closed Protocol & Navigation Guards**: Hard block on unapproved URI protocols (`file:`, `mailto:`, `ms-settings:`, `cmd:`, `powershell:`), popups, downloads, and external hyperlinks.

### 4. Active Exam Question Concealment & Incident Resolution
- **Sub-2-Second Threat Mitigation**: The `SecurityWatchdog` runs an accelerated 1.5-second scan loop during active assessments.
- **Instant Visual Concealment**: If a secondary device connects or remote assistance launches midway through an exam, `ExamWebView.Visibility = Visibility.Collapsed` immediately hides the exam DOM and coding questions from view, preventing remote helpers from seeing test content.
- **Assessment Freeze & Incident Logging**: Engages a high-contrast `SecurityRestrictionOverlay`, transitions the `ExamStateMachine` to `RESTRICTED`, captures screen evidence, and posts an auditable incident to the local administration server.
- **Self-Service Incident Resolution Portal**: Integrated web portal (`http://localhost:5050/security-incident`) allowing candidates to review the violation, submit an explanation, and request automated recheck authorization once the unauthorized tool or session is closed.

### 5. Ephemeral InPrivate Profiles & Privacy
- **Zero Local Data Retention**: Browser cache, cookies, passwords, and form submissions are isolated to ephemeral session profiles purged upon exit.
- **Automated PII Redaction**: Asynchronous audit logging channel (`klyro_audit_*.jsonl`) automatically sanitizes session tokens, credentials, and query parameters before writing to disk.

---

## 🏗️ Solution Architecture

```mermaid
flowchart TD
    subgraph OS_Layer ["Layer 1 & 2: Windows Operating System"]
        A["Shell Launcher v2 (explorer.exe disabled)"] --- B["WDAC Policy & Keyboard Hook"]
        WTS["WTS Session API & WinStation"] --- WIN["Top-Level Window Banners"]
    end

    subgraph Host_Layer ["Layer 3: Klyro Desktop Host (WinUI 3 / .NET 8)"]
        C["LaunchPage (Onboarding 1 -> 4)"] --> D["MainPage (Exam Shell)"]
        D --> E["Exam Timer & State Controller"]
        D --> F["Accelerated Security Watchdog (1.5s Loop)"]
        F --> DET["3-Layer Remote Access Detector"]
        F --> INC["Incident Manager & Resolution Portal"]
        D --> G["Async Audit Logger"]
    end

    subgraph Browser_Layer ["Layer 4: Dual-WebView Isolation"]
        H["ExamWebView (Active Assessment / Conceal on Threat)"]
        I["RecoveryWebView (Captive Portal Re-auth)"]
    end

    subgraph Network_Engine ["Deterministic Multi-Probe Network Engine"]
        J["Gateway Probe"] --> K["Captive Portal Probe"]
        K --> L["Internet 204 Probe"]
        L --> M["Assessment Target Probe"]
    end

    OS_Layer --> Host_Layer
    Host_Layer --> Browser_Layer
    Host_Layer --> Network_Engine
```

---

## 💻 Building from Source

### Prerequisites
- **Operating System**: Windows 10 (Version 2004 / Build 19041+) or Windows 11
- **Developer Tools**:
  - [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
  - Visual Studio 2022 (with *Desktop development with .NET* and *Windows App SDK C# Templates*)
  - Windows 10/11 SDK (`10.0.26100.0` or higher)

### 1. Clone Repository
```powershell
git clone https://github.com/Venkatasai6789/Klyro.git
cd Klyro
```

### 2. Run Test Suite
Execute the 368 automated tests across unit, security, network, recovery, and installer domains:
```powershell
dotnet test
```

### 3. Build & Package Standalone Release
Run the automated release packaging script:
```powershell
.\build-release.ps1 -Version "2.0.0"
```
The script will run the full test suite, compile the self-contained WinUI 3 binaries, and generate:
- `dist/Klyro-Setup-v2.0.0-win-x64.exe` (Single-file standalone installer)
- `dist/Klyro-Setup-v2.0.0-win-x64.exe.sha256`
- `dist/Klyro-v2.0.0-win-x64.zip` (Portable lab archive)
- `dist/Klyro-v2.0.0-win-x64.zip.sha256`

---

## ⚙️ Command-Line Reference

Klyro provides fine-grained CLI arguments for institutional automation, proctor testing, and diagnostics:

| Flag | Description |
| :--- | :--- |
| `(None)` | Normal production startup (Screen 01 $\rightarrow$ Screen 02 $\rightarrow$ Screen 03 $\rightarrow$ Screen 04 $\rightarrow$ Assessment View). |
| `--screen1` / `--startup` | Directly forces Screen 01 (Startup & Diagnostic Pipeline). |
| `--screen2` / `--welcome` | Directly forces Screen 02 (Welcome & Feature Overview). |
| `--screen3` / `--account-setup` | Directly forces Screen 03 (Google Account Setup). |
| `--screen4` / `--account-connected` | Directly forces Screen 04 (Google Account Connected). |
| `--screen5` | Directly forces Screen 05 (Workstation Preparation). |
| `--screen6` | Directly forces Screen 06 (Live Pre-Flight Verification). |
| `--screen7` / `--screen-error` | Directly forces Screen 07 (Remote Access Intervention View). |
| `--theme <system\|light\|dark>` | Applies a theme mode (`--theme-system`, `--theme-light`, `--theme-dark` aliases supported). |
| `--test-user-name "<Name>"` | Overrides display name for testing Screen 04 rendering. |
| `--test-user-email "<Email>"` | Overrides email address for testing Screen 04 rendering. |
| `--reset` / `--reset-browser` | Purges all cached cookies, persistent profiles, and onboarding state, restoring first-time user status. |
| `--config <path>` | Specifies a custom JSON configuration file (e.g. `config/exam.json`). |
| `--dry-run` | Validates configuration integrity and executes pre-flight checks without locking down the desktop shell. |

---

## 📂 Repository Structure

```
Klyro/
├── .github/
│   └── workflows/
│       └── release.yml             # GitHub Actions automated release pipeline
├── config/
│   ├── default.json                # Production exam configuration
│   ├── development.json            # Development profile with verbose telemetry
│   └── exam.example.json           # Institutional template
├── docs/
│   ├── assets/                     # Official brand logo & Light/Dark UI walkthrough screenshots
│   ├── Architecture.md             # System architecture & defense-in-depth specification
│   ├── KLYRO_THEME_DESIGN_SYSTEM.md # Adaptive System/Light/Dark palette, typography & CTA tokens
│   ├── ThreatModel.md              # STRIDE threat model & mitigations (T1-T15)
│   ├── NetworkRecovery.md          # Multi-probe network state machine specification
│   ├── Deployment.md               # IT Admin provisioning: Shell Launcher, Intune, WDAC
│   └── Troubleshooting.md          # Invigilator & proctor quick triage guide
├── src/
│   ├── Klyro.Core/                 # Core domain logic, network probes, guards, logging (.NET 8)
│   ├── Klyro.App/                  # WinUI 3 desktop application & dual-WebView host
│   ├── Klyro.Admin/                # Command-line administrative diagnostics & telemetry tool
│   └── Klyro.Installer/            # Modern WPF Setup Wizard, Shell Launcher v2, WDAC & assigned access scripts
├── tests/
│   ├── Klyro.UnitTests/            # Preflight checks, timer, session recovery, audit logger
│   ├── Klyro.InstallerTests/       # Installer options, radio button states, and EULA compliance tests
│   ├── Klyro.SecurityTests/        # Allowlist filters, protocol blocks, download guards
│   ├── Klyro.NetworkTests/         # Deterministic probes, latency damping, Wi-Fi service
│   └── Klyro.RecoveryTests/        # Captive portal recovery controller & modal lifecycle
├── build-release.ps1               # Production win-x64 release packaging script
├── CHANGELOG.md                    # Release history adhering to Keep a Changelog
└── README.md                       # Product documentation
```

---

## 📑 Documentation

Deep-dive documentation is available in the [`docs/`](docs/) directory:

- 📐 [**Architecture Guide**](docs/Architecture.md) — Comprehensive technical design and security boundary specifications.
- 🎨 [**Theme & CTA Design System**](docs/KLYRO_THEME_DESIGN_SYSTEM.md) — Complete Light/Dark/System token hierarchy, Inter typography, and button specifications.
- 🛡️ [**Threat Model**](docs/ThreatModel.md) — STRIDE security assessment, attack surfaces, and countermeasures.
- 🌐 [**Network Recovery Engine**](docs/NetworkRecovery.md) — Deterministic multi-probe state machine and recovery algorithm.
- 🚀 [**Deployment & Provisioning**](docs/Deployment.md) — Kiosk setup, Shell Launcher v2 configuration, and WDAC policies.
- 🩺 [**Troubleshooting & Proctor Guide**](docs/Troubleshooting.md) — Invigilator triage, offline bypass, and error resolution.
- 📜 [**Changelog**](CHANGELOG.md) — Complete version release history and release notes.

---

## 🔒 Security & Vulnerability Reporting

Security is foundational to Klyro. If you discover a potential vulnerability, security bypass, or kiosk breakout vector, please **do not open a public issue**. Instead, review our security guidelines and contact the security maintainers directly.

---

## 📄 License

This project is licensed under the **MIT License** — see the [LICENSE](LICENSE) file for details.

<div align="center">
  <sub>Built with ❤️ for universities and academic integrity. Maintained at <a href="https://github.com/Venkatasai6789/Klyro">Venkatasai6789/Klyro</a>.</sub>
</div>
