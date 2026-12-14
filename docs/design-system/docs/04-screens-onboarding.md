# 04 · Onboarding & Launch Screen Documentation (`LaunchPage.xaml`, States 1–7)

Every live browser screenshot below was captured directly from running `Klyro.App.exe` and explains the exact visual layout, token hierarchy, state transitions, and design intent for each screen.

---

## Screen 01 · Startup & Diagnostic Pipeline (`app-screen1-startup.png`)

![Screen 01: Startup and Diagnostic Pipeline](../screenshots/screens/app-screen1-startup.png)

### Visual & UX Explanation
The opening screen immediately establishes Klyro's dual-pane Midnight posture while executing silent background startup checks (`WebView2` runtime, core configuration, security baseline).
- **Layout Split:** Responsive `46%` Left Hero Artwork (`StartUp_Screen_Bg.png`) paired with a `54%` `#0B0F17` (`CanvasBgBrush`) action column (`ApplyResponsiveLayout`).
- **Brand Wordmark:** Renders `"Klyro"` in bold display size (`36–50px`) using `KlyroTextGradientBrush` (`#5DCBFA -> #0066FF`).
- **Diagnostic Progress Capsule:** `6px` height, `#162033` track, filled with `ProgressFillGradientBrush` (`#38BDF8 -> #0066FF`), topped by dynamic status text (`Checking runtime readiness...` / `Klyro is ready.`).
- **Bottom Trust Dock:** 4 muted isometric 3D icons (`Secure_Environment`, `distraction_free`, `Trusted_Instructions`, `Security_Status`) anchoring trust subtly at the footer without stealing focus.

---

## Screen 02 · First-Time Welcome (`app-screen2-welcome.png`)

![Screen 02: First-Time Welcome](../screenshots/screens/app-screen2-welcome.png)

### Visual & UX Explanation
Orients first-time candidates smoothly before asking for credentials.
- **3-Dot Onboarding Stepper (Top):** Step 1 is highlighted as a `20×6px` Royal Cobalt capsule (`#0066FF`); Steps 2 and 3 remain muted `6×6px` `#334155` dots.
- **Feature Value Cards (Center):** Three compact horizontal feature cards (`#111827` fill, `#1E293B` border, `R=12`) pairing isometric `44×44` 3D icon containers (`Secure_Environment`, `distraction_free`, `Trusted_Instructions`) with `#F8FAFC` titles and `#94A3B8` one-line explanations.
- **Primary Action:** Full-width `46px` `LaunchPillPrimaryButtonStyle` (`Get Started`, `#0066FF` fill, `R=23`) with zero secondary distractions.

---

## Screen 03 · Google Account Setup (`app-screen3-account-setup.png`)

![Screen 03: Account Setup](../screenshots/screens/app-screen3-account-setup.png)

### Visual & UX Explanation
Dedicated Step `2/3` authentication stage designed around zero visual ambiguity.
- **Contextual Hero Artwork Swap:** Left panel transitions seamlessly from `StartUp_Screen_Bg.png` to `Google_Signin_Screen.png` showing the glowing 3D laptop & Google Sign-In emblem.
- **Stepper Progression:** Step 1 shrinks cleanly to a completed `6×6px` Emerald dot (`#10B981`); Step 2 elongates to the `20×6px` `#0066FF` capsule.
- **White Google Pill CTA:** `LaunchPillGoogleButtonStyle` (`46px`, `R=23`) renders a crisp `#FFFFFF` surface (`#E2E8F0` rim, `#0F172A` label `17.85:1` contrast) with the official 4-color `G` icon (`#4285F4`, `#34A853`, `#FBBC05`, `#EA4335`), hovering to `#F1F5F9`.
- **Quiet Privacy Footnote:** Centered `#64748B` reassurance (`Used only to verify your identity during assessments.`).

---

## Screen 03b · Connection Unavailable Inline Recovery (`app-screen3-error-card.png`)

![Screen 03b: Connection Unavailable Error Card](../screenshots/screens/app-screen3-error-card.png)

### Visual & UX Explanation
Exam halls frequently block external internet behind captive Wi-Fi portals before OAuth succeeds. Instead of showing a generic dialog box, Screen 3 injects an inline recovery surface directly beneath the Google button:
- **Inline Error Card Geometry:** `#1F1014` (`crimson-950`) card fill bordered by `1px` `#5C1D24` (`crimson-850`, `R=12`).
- **Clear Hierarchy:** Crimson status dot + `#FCA5A5` heading (`Connection unavailable`), concise `#E2E8F0` explanation, and 3 escape actions cleanly weighted from highest to lowest emphasis: `Try Again` (Cobalt Primary), `Campus Wi-Fi` (Midnight Secondary), and `Offline PIN` (Ghost text link).

---

## Screen 03c · Invigilator Offline Bypass Modal (`app-screen3-invigilator-modal.png`)

![Screen 03c: Invigilator Offline Bypass Modal](../screenshots/screens/app-screen3-invigilator-modal.png)

### Visual & UX Explanation
Emergency offline authentication modal triggered by clicking `Offline PIN` when exam connectivity prevents Google OAuth.
- **Scrim & Dialog Framing:** Centered `400px` Midnight `#111827` dialog (`#1E293B` rim, `R=18`) over `#D9050810` (85% opacity) fullscreen scrim so the background steps gracefully backward.
- **Security Header Badge:** `48×48` rounded icon tile (`#162033` fill, `#253554` rim) holding `proctor-shield-key.svg`.
- **PIN Input & Dual CTAs:** `44px` `CleanPillPasswordBoxStyle` (`R=22`, `#3B82F6` focus border) above `Cancel` (Secondary pill) and `Verify & Bypass` (Primary Cobalt pill).

---

## Screen 03d · Campus Wi-Fi Portal Fallback (`app-screen3-network-fallback.png`)

![Screen 03d: Campus Wi-Fi Portal Fallback](../screenshots/screens/app-screen3-network-fallback.png)

### Visual & UX Explanation
Displayed inside `CampusPortalOverlay` when offline hardware checks or WebView2 captive-portal detection require in-app network diagnostics without leaving onboarding.
- **6-Card Network Surface:** `#111827` / `#0E1525` cards inside `#0B0F17` surface detailing SSID detection, IP readiness, DNS reachability, and captive-portal login links so candidates or invigilators can diagnose campus Wi-Fi cleanly before exam start.

---

## Screen 04 · Signed-In Confirmation (Photo Avatar, Step 3/3) (`app-screen4-account-connected.png`)

![Screen 04: Signed-In Photo Confirmation](../screenshots/screens/app-screen4-account-connected.png)

### Visual & UX Explanation
Completes onboarding Step `3/3` by echoing back the authenticated candidate identity cleanly before running system diagnostics.
- **Stepper Completion:** Dots 1 and 2 glow Emerald (`#10B981`); Dot 3 sits active Cobalt (`#0066FF`).
- **Candidate Identity Card:** `#111827` surface (`R=12`, `#1E293B` rim) containing:
  - `52×52` circular Google profile photo anchored by a `20×20` white-rimmed Google `G` mini-badge (`bottom-right`).
  - Candidate name (`#F8FAFC`, SemiBold) over Institutional Gmail (`#94A3B8`).
  - Right-aligned Emerald checkmark indicator (`#10B981`).
- **Actions:** `Continue` (`LaunchPillPrimaryButtonStyle`) paired with low-friction ghost text button `Use a different account`.

---

## Screen 04b · Initials Avatar Offline Fallback (`app-screen4-initials-fallback.png`)

![Screen 04b: Deterministic Initials Avatar](../screenshots/screens/app-screen4-initials-fallback.png)

### Visual & UX Explanation
Demonstrates deterministic fallback fidelity when a candidate's Google profile photo cannot load (e.g., restricted campus firewall or cached offline profile):
- **Fallback Circle (`52×52`):** Fills seamlessly with `AvatarGradientBrush` (`#38BDF8 (0,0) -> #0066FF (1,1)`) rendering bold `#FFFFFF` initials (`PV`) while retaining the `20×20` Google G verification badge so the UI never shows a broken image placeholder.

---

## Screen 05 · Prepare Your Environment (`app-screen5-prepare.png`)

![Screen 05: Prepare Your Environment](../screenshots/screens/app-screen5-prepare.png)

### Visual & UX Explanation
Opening landing screen for **returning candidates** whose account is already stored locally (bypassing Welcome & OAuth steps):
- **Identity Confirmation with `Switch`:** Retains the Identity Card (`#111827`) and replaces the passive check badge with an interactive `34px` `LaunchPillAccentChipButtonStyle` (`⇄ Switch`, `#253554` border, `#38BDF8` hover rim).
- **5-Check Preview Strip:** Displays 5 miniature isometric 3D icons horizontally (`Account_Verification`, `Network_Check`, `Internet_Connection`, `Assessment_Service`, `Security_Status`) to preview the exact checks that will execute on clicking `Start Check`.

---

## Screen 06 · Verifying Environment — Active Checking (`app-screen6-verifying.png`)

![Screen 06: Verifying Environment](../screenshots/screens/app-screen6-verifying.png)

### Visual & UX Explanation
Transforms preflight verification into a single calm, architectural surface (`#111827`, `R=12`, `#1E293B` rim) rather than noisy bouncing spinners:
- **Integrated `#0D1422` Diagnostic Header:** Displays real-time label (`Running diagnostics...` + counter `3 of 5`) over 5 synchronized horizontal progress segments (`#10B981` completed, `#38BDF8` checking, `#1E293B` queued).
- **Focused Active Row Highlight:** The currently evaluating row (`Internet`) elevates softly to `#152036` with a crisp `3px` Electric Sky (`#38BDF8`) left accent bar; completed checks show subtle `#10B981` checkmarks and right-aligned latency (`24 ms`); queued rows wait quietly with `#334155` dots.

---

## Screen 06b · Verification Incomplete — Failed Stop (`app-screen6-failed.png`)

![Screen 06b: Verification Incomplete](../screenshots/screens/app-screen6-failed.png)

### Visual & UX Explanation
Halts cleanly without alarming the candidate when a prerequisite check fails (`Internet` / `Network` / `Assessment` / `Security`):
- **Targeted Crimson Signposting:** Segment 3 of the 5-bar progress meter turns `#EF4444` (`Action required · 2 of 5`); the failing row switches to `#1E1115` with a `3px` `#EF4444` left accent stripe and `Failed ×` tag.
- **Actionable Guidance Card:** Surfaces `#1F1014` (`#5C1D24` rim) plain-language remediation steps right below the checklist alongside `Back` (Secondary pill) and `Try Again` (Primary Cobalt pill).

---

## Screen 07 · Remote Access Detected Lockout (`app-screen7-remote-access.png`)

![Screen 07: Remote Access Detected](../screenshots/screens/app-screen7-remote-access.png)

### Visual & UX Explanation
Full-stop integrity lockout triggered if active remote desktop / screen-sharing software (e.g., Chrome Remote Desktop, TeamViewer, AnyDesk) is detected:
- **Left Artwork Shield Veil:** Swaps left hero image to `Test_Screen_Bg.png` layered beneath a crimson warning overlay framing integrity enforcement without hiding Klyro's identity.
- **Right Self-Remediation Card:** Identifies the exact detected process/tool, presents clean numbered closing instructions, and offers two unambiguous pill choices: `Check Again` (`LaunchPillSecondaryButtonStyle`) or `Exit` (`PillDangerButtonStyle`, `#DC2626` crimson pill).
