# 06 · Browser Iconography, 3D Assets & Hero Artwork Guide

All Klyro Browser icons, 3D isometric glass tiles, custom `24×24` SVG toolbar/modal glyphs, and onboarding hero artwork backdrops are bundled self-contained inside [assets/](../assets/) and documented per-file below.

---

## Complete Asset Overview (`comp-icons-browser.png`)

![Klyro Browser 3D Icons, Vector SVGs & Hero Artwork](../screenshots/components/comp-icons-browser.png)

### What This Overview Image Documents
Captures the complete visual grammar tying Klyro Browser's iconography together:
- **Top Strip (9 Isometric 3D Glass PNGs):** Luminous cyan-cobalt specular 3D icons (`#5DCBFA -> #0066FF`) rendered at `24–30px` inside `#111827` (`R=10–12`) elevated containers (`#1E293B` border).
- **Bottom Left (`11` Custom Vector SVGs):** Clean single-stroke `24×24` vector glyphs (`1.75–1.85px` rounded stroke caps & joins) calibrated for toolbars, popovers, and security overlays.
- **Bottom Right (`3` `LeftHeroPanel` Backdrops):** High-depth Cobalt/Midnight 3D environments anchoring onboarding context cleanly without distracting from right-column forms.

---

## Part 1 · 9 Isometric 3D Glass PNG Icons (`assets/*.png`)

| Preview | Asset Name & Usage | Visual Meaning & Exact Sizing Rules |
| :---: | :--- | :--- |
| ![Klyro_Logo](../assets/Klyro_Logo.png) | [`Klyro_Logo.png`](../assets/Klyro_Logo.png) | **Primary Brand Mark:** Circular beveled cobalt/cyan emblem containing stylized `"K"` monogram. Rendered at `32px` inside tab chrome/titlebar headers and unboxed at **`72×72px`** centered above the Exam Home search bar. |
| ![Secure_Environment](../assets/Secure_Environment.png) | [`Secure_Environment.png`](../assets/Secure_Environment.png) | **Feature Tile (`Screen 2` & `Screen 1` Dock):** Isometric glowing shield + lock badge representing kiosk OS lockdown. Displayed at `24–28px` inside `#111827` rounded tile (`40–50px`). |
| ![distraction_free](../assets/distraction_free.png) | [`distraction_free.png`](../assets/distraction_free.png) | **Feature Tile (`Screen 2` & `Screen 1` Dock):** Clean framed monitor silhouette signifying suppression of OS notifications, shortcuts, and background popups. |
| ![Trusted_Instructions](../assets/Trusted_Instructions.png) | [`Trusted_Instructions.png`](../assets/Trusted_Instructions.png) | **Feature Tile (`Screen 2` & `Screen 1` Dock):** Cohort silhouette emblem representing invigilator-verified exam sessions and transparent instructions. |
| ![Account_Verification](../assets/Account_Verification.png) | [`Account_Verification.png`](../assets/Account_Verification.png) | **Preflight Check 1 (`Screens 5 & 6`):** User silhouette + verified badge representing institutional Google identity check (`22–28px`). |
| ![Network_Check](../assets/Network_Check.png) | [`Network_Check.png`](../assets/Network_Check.png) | **Preflight Check 2 (`Screens 5 & 6`):** Glowing isometric Wi-Fi fan emblem used for adapter signal & captive portal readiness inspection. |
| ![Internet_Connection](../assets/Internet_Connection.png) | [`Internet_Connection.png`](../assets/Internet_Connection.png) | **Preflight Check 3 (`Screens 5 & 6`):** Luminous wireframe globe emblem indicating external HTTPS connectivity and ping latency test. |
| ![Assessment_Service](../assets/Assessment_Service.png) | [`Assessment_Service.png`](../assets/Assessment_Service.png) | **Preflight Check 4 (`Screens 5 & 6`):** Cloud check glyph verifying reachability of allowlisted exam portals (`CodeChef`, `Google Forms`, RTDB/Firestore telemetry). |
| ![Security_Status](../assets/Security_Status.png) | [`Security_Status.png`](../assets/Security_Status.png) | **Preflight Check 5 & Trust Dock:** Solid blue padlock representing background security watchdog verification (zero forbidden remote-desktop tools). |

---

## Part 2 · 3 Onboarding Hero Artwork Backdrops (`assets/*.png`)

| Preview | Asset Filename | Where Rendered & Transition Rule |
| :---: | :--- | :--- |
| ![StartUp_Screen_Bg](../assets/StartUp_Screen_Bg.png) | [`StartUp_Screen_Bg.png`](../assets/StartUp_Screen_Bg.png) | **Screens 1, 2, 5, 6 (`Startup`, `Welcome`, `Prepare`, `Verifying`):** Deep concentric Midnight-Cobalt orbital studio waves (`1444 KB`, crisp up to `Expanded >1680px` split). Hidden cleanly in `Narrow (<820px)` mode. |
| ![Google_Signin_Screen](../assets/Google_Signin_Screen.png) | [`Google_Signin_Screen.png`](../assets/Google_Signin_Screen.png) | **Screens 3 & 4 (`Account Setup`, `Connected`):** Floating isometric laptop displaying the 4-color Google emblem surrounded by translucent shield, monitor & group glass tiles. Swaps automatically upon entering Step 2/3. |
| ![Test_Screen_Bg](../assets/Test_Screen_Bg.png) | [`Test_Screen_Bg.png`](../assets/Test_Screen_Bg.png) | **Screen 7 (`Remote Access Detected`) & Security Contexts:** Exam workstation isometric render layered beneath a crimson protective veil during remote-access lockout (`app-screen7-remote-access.png`). |

---

## Part 3 · 11 Custom Vector SVG Glyphs (`assets/icons/*.svg`)

Every vector glyph below adheres strictly to a `24×24` square coordinate box with `1.75–1.85px` rounded stroke weight (`stroke-linecap="round"`, `stroke-linejoin="round"`):

| Icon | File | Semantic Color | Browser Role & Interactive Placement |
| :---: | :--- | :--- | :--- |
| ![nav-back](../assets/icons/nav-back.svg) | [`nav-back.svg`](../assets/icons/nav-back.svg) | `#CBD5E1` (`0.32` disabled) | WebView navigate back inside `36×36` `ToolbarIconButtonStyle` |
| ![nav-forward](../assets/icons/nav-forward.svg) | [`nav-forward.svg`](../assets/icons/nav-forward.svg) | `#CBD5E1` (`0.32` disabled) | WebView navigate forward inside `36×36` `ToolbarIconButtonStyle` |
| ![nav-refresh](../assets/icons/nav-refresh.svg) | [`nav-refresh.svg`](../assets/icons/nav-refresh.svg) | `#CBD5E1` | Reload current allowlisted assessment frame |
| ![nav-home](../assets/icons/nav-home.svg) | [`nav-home.svg`](../assets/icons/nav-home.svg) | `#CBD5E1` | Return immediately to Exam Home Launchpad |
| ![url-lock](../assets/icons/url-lock.svg) | [`url-lock.svg`](../assets/icons/url-lock.svg) | `#10B981` | HTTPS certificate lock inside `40px` URL Address Capsule |
| ![wifi-signal-bars](../assets/icons/wifi-signal-bars.svg) | [`wifi-signal-bars.svg`](../assets/icons/wifi-signal-bars.svg) | Dynamic (`#10B981` / `#38BDF8` / `#EF4444`) | `Campus Wi-Fi` browser tab badge & popover header emblem (supplements dynamic `MainPage.xaml.cs` `0–4` arc builder with `#28354E` inactive tracks) |
| ![chevron-down](../assets/icons/chevron-down.svg) | [`chevron-down.svg`](../assets/icons/chevron-down.svg) | `#94A3B8` | Collapsible chevron in Profile switcher & Wi-Fi `Available Networks` accordion |
| ![proctor-shield-key](../assets/icons/proctor-shield-key.svg) | [`proctor-shield-key.svg`](../assets/icons/proctor-shield-key.svg) | `#38BDF8` / `#93C5FD` | Header badge inside Invigilator PIN Bypass (`Screen 3b`) and Exit PIN (`MainPage`) dialogs, plus Zero-Loss Code Preservation banner |
| ![shield-lock-blocked](../assets/icons/shield-lock-blocked.svg) | [`shield-lock-blocked.svg`](../assets/icons/shield-lock-blocked.svg) | `#EF4444` | `Website blocked` overlay center emblem inside `#251318` / `#7F1D1D` circular badge |
| ![sign-out](../assets/icons/sign-out.svg) | [`sign-out.svg`](../assets/icons/sign-out.svg) | `#CBD5E1` (`#F1F5F9` hover) | `Sign out` row inside `ProfileDropdownOverlay` |
| ![exit-power](../assets/icons/exit-power.svg) | [`exit-power.svg`](../assets/icons/exit-power.svg) | `#EF4444` | `Exit assessment` row inside `ProfileDropdownOverlay` paired with Crimson `PIN` badge |
