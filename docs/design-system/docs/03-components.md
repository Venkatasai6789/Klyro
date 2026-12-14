# 03 · Klyro Browser UI Component Catalog (With Visual Docs)

**Surface:** Klyro Assessment Browser (`src/Klyro.App` — `LaunchPage.xaml`, `MainPage.xaml`, `MainPage.xaml.cs`).  
Every component suite below has an interactive specimen image (`screenshots/components/comp-*-browser.png`), full XAML style reference, state table, and usage rules.

---

### Image 1: `comp-buttons-browser.png` — Browser Buttons & Window Chrome Suite

![Klyro Browser Button Styles & Window Chrome Suite](../screenshots/components/comp-buttons-browser.png)

#### What This Image Documents
Captures every interactive button family and borderless window titlebar control in Klyro Browser across their exact XAML VisualStates:

1. **Row 1 — `LaunchPillPrimaryButtonStyle` (`46px` height, `CornerRadius="23"`):**
   - Displays all 5 states side by side: `Normal` (`#0066FF` + `#2563EB` 1px rim), `PointerOver` (`#1A75FF` + `#3B82F6` rim), `Pressed` (`#0052CC` + `#1D4ED8` rim + `0.985×` scale), `Disabled` (`0.45` opacity), and `Keyboard Focus` (`2px` `#38BDF8` ring).
2. **Row 2 & 3 — Specialized Browser Pill Family:**
   - **Google Sign-In Pill (`LaunchPillGoogleButtonStyle`):** Pure `#FFFFFF` pill (`#0F172A` text, `17.85:1` contrast) with `4`-color vector Google G -> Hover (`#F1F5F9`) -> **Programmatic Verified State (`LaunchPage.xaml.cs`)** shifting to `#ECFDF5` fill, `#10B981` border, and `#065F46` label (`7.29:1` contrast).
   - **Secondary Pill (`LaunchPillSecondaryButtonStyle`):** `#111827` surface, `#1E293B` border, `#E2E8F0` label -> Hover `#162033` / `#2B3F66` -> Pressed `#1C2A44` / `#334155`. Used for `Back`, `Check Again`, `Cancel`, and `Campus Wi-Fi`.
   - **Danger Pill (`PillDangerButtonStyle`):** `40px` (`R=20`), `#DC2626` fill, `#EF4444` rim -> Hover `#EF4444` / `#F87171` -> Pressed `#B91C1C`. Reserved for destructive `Exit` actions.
   - **Accent Chip (`LaunchPillAccentChipButtonStyle`):** `34px` (`R=17`), `#111827` fill, `#253554` rim -> Hover `#38BDF8` border (`⇄ Switch`).
   - **Ghost Pill (`LaunchPillGhostButtonStyle`) & Compact Pill (`CompactPillButtonStyle`):** `40px` transparent text action (`Use a different account`) and `30px` inline popover button (`Scan` / `Connect`).
3. **Row 4 — Toolbar Icon Buttons & Borderless Window Chrome:**
   - `ToolbarIconButtonStyle` (`36×36`, `R=10`): Disabled `0.32` opacity -> Normal transparent -> Hover `#162033` with `#2B3F66` border.
   - Borderless Titlebar Chrome (`44×34`): Minimize (`—`), Maximize Hover (`□` `#162033`), and Close Hover (`✕` `#DC2626`).

---

### Image 2: `comp-inputs-browser.png` — Browser Search Capsules, URL Bar, PIN Inputs & Popover Rows

![Browser Input Capsules & Popover Menu Controls](../screenshots/components/comp-inputs-browser.png)

#### What This Image Documents
1. **Top Stack — Assessment Navigation Capsules:**
   - **Exam Home Hero Search Capsule (`HeroSearchButtonStyle`):** `620×50px`, `R=25`, `#111827` surface with `#1E293B` border (`#3B82F6` on hover/focus) housing the `38px` right-aligned Cobalt `Search` capsule (`R=19`).
   - **Toolbar URL Address Pill (`MainPage.xaml`):** `40px` height (`R=20`) showing the `#10B981` HTTPS security lock glyph (`url-lock.svg`), current allowlisted domain, submit arrow, and active `#3B82F6` focus outline.
2. **Center Row — `CleanPillPasswordBoxStyle` (`44px` height, `R=22`):**
   - **Default:** `#111827` surface, `#1E293B` border, `#64748B` placeholder (`3.73:1`).
   - **Focused:** Shifts background to `#0D1320`, border to `1.5px` `#3B82F6` (`LaunchPage`) or `#38BDF8` (`MainPage`), revealing the password toggle eye button.
   - **Validation Error:** Border turns `#EF4444` with immediate `#FCA5A5` helper text directly beneath.
3. **Bottom Split — Popover Menu & Inline Wi-Fi Credentials:**
   - **`MenuRowButtonStyle` (Profile Popover):** Full-row `38px` menu items highlighting to `#162033` on hover, pairing `sign-out.svg` / `exit-power.svg` with the crimson `PIN` guard badge (`#251318` / `#5C1D24`).
   - **Inline Wi-Fi Password Capsule:** Dynamic WPA2 credential entry embedded right inside a Wi-Fi scan row (`36px` capsule + Cobalt `Connect` pill).

---

### Image 3: `comp-navigation-browser.png` — Attached Tab Chrome, 3-Dot Stepper & 5-Segment Diagnostic Bar

![Browser Tab Strip Glows, 3-Dot Stepper & 5-Segment Diagnostic Progress](../screenshots/components/comp-navigation-browser.png)

#### What This Image Documents
1. **Dual-WebView Attached Browser Tab Strip (`MainPage.xaml`):**
   - Mounted inside a `40px` `#070A11` (`ChromeStripBrush`) bar using top-only rounded tabs (`CornerRadius="12,12,0,0"`).
   - Active `Assessment Home` blends directly into the `#0B0F17` toolbar below (`border-bottom: none`).
   - Persistent `Campus Wi-Fi` tab encodes real-time connectivity into its perimeter sweep border & tinted surface:
     - **Online:** `#0A1819` surface + Emerald `#10B981 -> #34D399 -> #86EFAC` sweep
     - **Portal Required:** `#0C1A2B` surface + Sky Blue `#0284C7 -> #38BDF8 -> #7DD3FC` sweep
     - **Offline Alert:** `#1F1014` surface + Crimson `#B91C1C -> #EF4444 -> #FCA5A5` sweep
2. **Bottom Left — `LaunchPage` 3-Dot Onboarding Stepper:**
   - Active step pill elongates to `20×6px` (`#0066FF`), finished steps transition to `6×6px` Emerald (`#10B981`), remaining steps stay Slate (`#334155`).
3. **Bottom Right — `Screen 6` 5-Segment Diagnostic Progress Header:**
   - Integrated `#0D1422` header bar dividing onboarding readiness into 5 equal horizontal segments: completed (`#10B981`), active checking (`#38BDF8`), failed (`#EF4444`), and queued (`#1E293B`).

---

### Image 4: `comp-cards-browser.png` — Identity Cards, Diagnostic Rows, Portal Tiles & Wi-Fi Scan Rows

![Candidate Identity Cards, Diagnostic Rows & Allowed Portal Tiles](../screenshots/components/comp-cards-browser.png)

#### What This Image Documents
1. **Top Left — Candidate Identity Card (`LaunchPage` Screens 4 & 5):** `#111827` surface (`R=12`, `#1E293B` rim) with `52×52` `AvatarGradientBrush` fallback (`PV` + `20×20` white-rimmed Google `G` badge) and `⇄ Switch` accent chip.
2. **Top Right — Unified Diagnostic Check Rows (`Screen 6`):**
   - Active row (`#152036` + `3px` `#38BDF8` left stripe + `Checking` label) stacked over Failed row (`#1E1115` + `3px` `#EF4444` left stripe + `Failed ×` + red remediation subtitle `#FCA5A5`).
3. **Bottom Left — Allowed Portal Launchpad Tiles (`PortalTileButtonStyle`):** `168×104px` (`R=12`) quick-launch cards showing resting (`#1E293B` rim) vs hover (`#2B3F66` rim) states for `CodeChef` and `Google Forms`.
4. **Bottom Right — Dynamic Wi-Fi Scan Rows (`DynamicSurfaceButtonStyle`):** `#0E1525` cards showing SSID, authentication standard (`802.1X` / `WPA2-Personal`), and right `CompactPillButtonStyle` `Connect` action (resting vs hover).

---

### Image 5: `comp-badges-browser.png` — Latency Threshold Pills & Security Status Badges

![Browser Latency & Status Badges](../screenshots/components/comp-badges-browser.png)

#### What This Image Documents
Contrasts both **Main Toolbar Latency Pills (`38px`, `R=19`)** (top row) and **Wi-Fi Popover Ping Chips (`R=7`) + Security Badges** (bottom row) across all 5 runtime network states computed by `MainPage.xaml.cs`:

| State | Toolbar Pill | Wi-Fi Popover Chip | Semantic Intent |
| :--- | :--- | :--- | :--- |
| **Optimal (`< 80 ms`)** | `● 92% · 24 ms` (`#0A2E1A` / `#10B981`) | `Optimal · 24 ms` (`#062E16` / `#10B981`, `5.87:1`) | Exam traffic optimal |
| **Moderate (`80–249 ms`)** | `● 68% · 145 ms` (`#1A1504` / `#D97706`) | `Moderate · 145 ms` (`#261A08` / `#F59E0B`, `7.93:1`) | Usable, watch jitter |
| **High (`>= 250 ms`)** | `● 41% · 320 ms` (`#1A0F04` / `#EA580C`) | `High · 320 ms` (`#291308` / `#FB923C`, `7.79:1`) | Degraded connection warning |
| **Portal Login Needed** | `● Login needed` (`#0C1F38` / `#38BDF8`) | Matches toolbar (`7.73:1`) | Captive portal auth required |
| **Offline (`0%`)** | `● Offline` (`#251318` / `#EF4444`) | Matches toolbar (`4.71:1`) | Connection lost / blocked |

Also displays system badges: `✓ Campus Verified` (`#062E16` / `#14532D`), `PIN REQUIRED` (`#251318` / `#5C1D24` / `#FCA5A5`), and `● Fullscreen Lockdown Active` (`#111827` / `#1E293B` / `#94A3B8`).

---

### Image 6: `comp-modals-browser.png` — Lockout Modals, Incident Cards & Code Preservation Banners

![Lockout Modals, Incident Cards & Recovery Preservation Banners](../screenshots/components/comp-modals-browser.png)

#### What This Image Documents
1. **Left — Centered `400px` Lockdown Dialog (`BlockedUrlOverlay`):** `#111827` surface (`R=16`) displaying the `48×48` circular Crimson Shield-Lock icon (`#251318` fill, `#7F1D1D` rim), bold title, reassuring calm copy, and single `Go back` Primary Pill action returning safely to exam flow.
2. **Right Top — Security Restriction Incident Card (`SecurityRestrictionOverlay`):** `#1F1014` card (`#5C1D24` rim) surfacing exact policy violation details (`remoting_desktop.exe`) and monospaced incident reference (`INC-8941`).
3. **Right Middle — Zero-Loss Recovery Info Banner:** `#0F1F3A` banner (`#1E3A5F` rim) paired with `proctor-shield-key.svg` confirming candidate code editor buffer, unsaved progress, and exam timer are safely preserved.
4. **Right Bottom — Connection Unavailable Inline Card (`LaunchPage` Screen 3):** Inline `#1F1014` error card keeping candidate recovery on-screen (`Try Again`, `Campus Wi-Fi`, `Offline PIN`).
