# 05 · Assessment Browser Shell Screen Documentation (`MainPage.xaml`)

Once preflight diagnostics clear (`State 6`), Klyro enters fullscreen kiosk browser mode (`MainPage.xaml`, tokens in [KlyroTokens.xaml](../KlyroTokens.xaml)). Every live screenshot below captures production Dual-WebView chrome, Home portal navigation, anchored utility popovers, and lockdown modals.

---

## Screen 01 · Exam Home Launchpad & Dual-Tab Chrome (`app-main-home.png`)

![Assessment Home Launchpad & Dual-Tab Chrome](../screenshots/screens/app-main-home.png)

### Visual & UX Explanation
Replaces noisy browser bookmarks bars with a serene, zero-distraction starting hub:
- **Chrome Layer 1 — `40px` Attached Tab Strip (`#070A11` `ChromeStripBrush`):**
  - Left Tab: **`Assessment Home`** (`CornerRadius="12,12,0,0"`), `#0B0F17` surface merging continuously into the toolbar below.
  - Persistent Companion Tab: **`Campus Wi-Fi`** (`#0A1819` surface) framed by an animated `360°` **Emerald (`#10B981 -> #34D399 -> #86EFAC`) perimeter sweep** communicating live connectivity at a peripheral glance without stealing center attention.
- **Chrome Layer 2 — `56px` Main Navigation Toolbar (`#0B0F17`):**
  - Left `36×36` Navigation Icon Group (`nav-back`, `nav-forward`, `nav-refresh`, `nav-home` — disabled items fade cleanly to `0.32` opacity).
  - Center Flex `40px` URL Address Pill (`#111827`, `R=20`) housing `url-lock.svg` and submit arrow.
  - Right Utility Controls: Live **Network Latency Pill** (`● 92% · 24 ms` / `#0A2E1A` fill / `#14532D` border) + Circular Profile Avatar button (`40×40` avatar or `AvatarGradientBrush`).
- **Home Canvas Content:**
  - Centered `640×640` subtle radial ambient halo (`#141075FE -> #0638BDF8`) illuminating the central axis.
  - `72px` `Klyro_Logo.png`, display wordmark + `17px` calming subtitle, 3 micro protection indicator chips (`Fullscreen Lockdown`, `Allowlisted Portals`, `Audit Guard`), the `620×50` **Hero Search Capsule** (`R=25`), and 2 `168×104` **Allowed Portal Tiles** (`CodeChef` amber `#1F1912`, `Google Forms` violet `#1C152B`).

---

## Screen 02 · Wi-Fi Signal & Network Switcher Popover (`app-main-wifi.png`)

![Wi-Fi Signal & Network Switcher Popover](../screenshots/screens/app-main-wifi.png)

### Visual & UX Explanation
Allows candidates to inspect connection health, re-authenticate captive campus portals, or switch lab SSIDs cleanly inside kiosk lockdown without opening Windows System Settings:
- **Anchored Geometry:** `372px` wide Midnight `#111827` container (`#1E293B` border, `CornerRadius="16"`), anchored cleanly below the toolbar Wi-Fi signal pill.
- **Active Network Telemetry Header (`#0D1526`):** Displays current SSID, dynamic 4-arc SVG signal bars, semantic latency pill (`Optimal · 24 ms` `#062E16`/`#14532D`/`#10B981`), and quick-jump `Portal` pill switching cleanly to the isolated `Campus Wi-Fi` WebView2 tab.
- **Dynamic Network List:** Deduplicated scan cards (`#0E1525`, `R=10`, `#1E293B` border) with right-aligned `CompactPillButtonStyle` (`Scan` / `Connect`) and inline `36px` WPA2 passphrase capsule expansion.

---

## Screen 03 · Candidate Profile Popover (`app-main-profile.png`)

![Candidate Profile Popover](../screenshots/screens/app-main-profile.png)

### Visual & UX Explanation
Compact identity menu (`276px` wide, `#111827` surface, `R=16`, `#1E293B` rim) anchored beneath the top-right candidate avatar:
- **Header Block:** `40×40` circular photo or `AvatarGradientBrush` initials + full candidate name (`#F8FAFC`) + Gmail (`#94A3B8`).
- **Action Rows (`MenuRowButtonStyle`, `38px` height, `#162033` hover):**
  - `Sign out` (`sign-out.svg`, `#CBD5E1 -> #F1F5F9` hover)
  - `Exit assessment` (`exit-power.svg`, crimson `#EF4444` glyph) paired with a high-visibility right-aligned **`PIN` badge** (`#251318` fill, `#5C1D24` border, `#FCA5A5` text) signaling invigilator authorization is required to close kiosk mode.

---

## Screen 04 · Website Blocked Overlay (`app-main-blocked.png`)

![Website Blocked Overlay](../screenshots/screens/app-main-blocked.png)

### Visual & UX Explanation
Displayed immediately whenever a candidate clicks or enters a domain outside the exam allowlist:
- **Framing & Backdrop:** Centered `400px` Midnight `#111827` modal (`#1E293B` rim, `R=16`) floating over `#CC050810` (80% darkened scrim) concealing underlying page chrome.
- **Calm Security Emblem:** `48×48` circular Crimson ring (`#251318` fill, `#7F1D1D` border) housing `shield-lock-blocked.svg` (`#EF4444`).
- **Single Unambiguous Recovery:** Bold heading (`Website blocked`), neutral factual subtitle (`This website is not permitted during your assessment.`), and single full-clarity `Go back` Primary Cobalt pill restoring safe assessment state.

---

## Screen 05 · Invigilator Exit PIN Authorization Modal (`app-main-pin.png`)

![Invigilator Exit PIN Modal](../screenshots/screens/app-main-pin.png)

### Visual & UX Explanation
Safely gates exiting the kiosk browser via a rotating offline Invigilator Exit PIN or remote invigilator clearance:
- **Modal Structure (`400px`, `#111827`, `R=16`, `#D9050810` scrim):**
  - Top icon tile (`#162033`, `#253554` rim) featuring `proctor-shield-key.svg` (`#38BDF8` / `#93C5FD`).
  - `CleanPillPasswordBoxStyle` (`44px`, `R=22`, `#38BDF8` focus glow) masking PIN digits with reveal toggle and crimson inline error feedback (`#EF4444` border + `#FCA5A5` error text).
  - Footer dual buttons (`Cancel` Secondary pill + `Verify & Exit` Cobalt/Danger action).

---

## Additional Runtime Overlays Defined in `MainPage.xaml` (Component Docs Reference)

While only triggered dynamically under live policy enforcement during an active exam session, `MainPage.xaml` also styles two critical zero-data-loss overlays rendered visually in [comp-modals-browser.png](../screenshots/components/comp-modals-browser.png):
- **`SecurityRestrictionOverlay` (`#111827` modal over `#D9050810`):** Immediately conceals `ExamWebView` on policy violation (e.g., remote desktop launch), surfaces `#1F1014`/`#5C1D24` incident card with monospace `INC-xxxx` ID, displays `#0F1F3A`/`#1E3A5F` **Zero-Loss Code Preservation** reassurance banner, and polls for `Check Compliance & Continue`.
- **`RecoveryModalOverlay`:** Guides safe restoration of active tab/editor URL and session timers after network drops or crash recovery without losing candidate work.
