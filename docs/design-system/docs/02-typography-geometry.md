# 02 · Typography, 5-Tier Responsive Scaling & Browser Geometry

**Surface:** Klyro Assessment Browser (`src/Klyro.App`)  
**Engine:** Native DirectWrite (`Segoe UI Variable Display`, `Segoe UI`, `Consolas`) + dynamic 5-tier viewport scaling (`LaunchPage.xaml.cs`).

---

## Image Documentation · Type & Geometry Specimens

### Image 1: `typography-specimens.png` — Klyro Browser Type Scale & Font Pairings

![Klyro Browser Type Scale & 5-Tier Responsive Font Scaling](../screenshots/components/typography-specimens.png)

#### What This Image Documents
Demonstrates all **7 typographic hierarchy levels** used across Onboarding (`LaunchPage`) and Assessment Shell (`MainPage`):

1. **Display / Wordmark (`36–50px`, Bold, `-20` tracking):** Uses `Segoe UI Variable Display` with `KlyroTextGradientBrush` exclusively for the `Klyro` brand lockup on Screen 1.
2. **Onboarding Headline (`28–42px`, Bold, `1.16×` line height):** High-contrast `#F8FAFC` titles (`Welcome to Klyro`, `Connect your account`, `Prepare your environment`) sized cleanly so titles never wrap onto 3 lines across window sizes.
3. **Home Subtitle (`17px` Regular / `15.5px` Bold):** Calm `#94A3B8` contextual lead lines (`Focused assessment workspace with verified portals`) paired with crisp `72px` brand presence.
4. **Modal / Card Heading (`16.5px`–`17px` SemiBold/Bold):** Anchors `400px` centered dialogs (`Invigilator Authorization Required`, `Website blocked`, `Invigilator Exit PIN`).
5. **Pill CTA / Body Copy (`14–15.5px` SemiBold CTA / `13–15px` Regular Body):** Guarantees a `>= 4.83:1` accessible button label on Cobalt `#0066FF` pills and `7.48:1` body legibility on `#0B0F17`.
6. **Chrome Tab / URL / Popover (`12–13.5px` Medium–SemiBold):** Crisp condensed labels inside `40px` tabs, `40px` URL capsules, and network telemetry rows.
7. **Incident ID / Footnote (`10.5–11.5px`, `Consolas` Mono / `Segoe UI` Regular):** Monospaced system identifiers (`INC-8941`) and quiet `#64748B` onboarding footnotes.

---

### Image 2: `spacing-radius-elevation.png` — Browser Radii (`10px–25px`) & Depth Hierarchy

![Browser Corner Radii & Surface Depth](../screenshots/components/spacing-radius-elevation.png)

#### What This Image Documents
Visualizes the exact geometric contract between **corner radius tiers (`10px` to `25px`)** on top and **6 progressive Midnight tonal elevation layers (`L0`–`L5`)** underneath:

| Radius Token | Size | Components Using This Radius |
| :--- | :--- | :--- |
| `--radius-tile-badge` | `10px` | `36×36` Toolbar icon buttons, `44×44` Portal emblem badges, Wi-Fi scan rows |
| `--radius-card` | `12px` | Feature cards, Candidate Identity Card, Diagnostic Card, `168×104` Portal Tiles, Attached Tab top corners (`12,12,0,0`) |
| `--radius-capsule-sm` | `15px` | `CompactPillButtonStyle` (`30px` height `Scan` / `Connect` buttons) |
| `--radius-popover` | `16px` | `WifiDropdownOverlay` (`372px`), `ProfileDropdownOverlay` (`276px`), `PinModalOverlay` |
| `--radius-chip` | `17px` | `LaunchPillAccentChipButtonStyle` (`34px` height `⇄ Switch` chip) |
| `--radius-modal` | `18px` | `InvigilatorBypassModal` (`400px`), `RecoveryModalOverlay` |
| `--radius-toolbar-pill` | `20px` | `40px` Browser URL capsule, `PillDangerButtonStyle`, `LaunchPillGhostButtonStyle` |
| `--radius-pin-input` | `22px` | `CleanPillPasswordBoxStyle` (`44px` PIN & Wi-Fi inputs) |
| `--radius-launch-pill` | `23px` | Primary, Google Sign-In & Secondary `46px` Pill CTAs |
| `--radius-hero-search` | `25px` | Exam Home `620×50` Hero Search Capsule |

#### Motion & Press Physics
- **Button Press Scale:** Primary, Secondary, Google, Danger & Accent pills apply a subtle `ScaleTransform(0.985)` on press (`0.95×` for `36×36` toolbar buttons) with `120ms` color transitions.
- **Keyboard Focus Visual:** Focus rings exclusively use `2px` Solid `#38BDF8` (`FocusAccentBrush`) outer stroke (`FocusVisualSecondaryThickness="0"`).

---

## Desktop 5-Tier Responsive Layout Engine (`LaunchPage.ApplyResponsiveLayout`)

`LaunchPage.xaml.cs` recalculates layout parameters live on window resize across five named breakpoints so Klyro scales smoothly from 11-inch netbooks (`< 820px`) to ultrawide external monitors (`> 1680px`):

| Tier | Trigger Condition | Hero Split (`L / R`) | Wordmark | Headline | Body | CTA Height / Text | Content Width | Icon Tile / Img | Stage Padding (`L,T,R,B`) |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :--- |
| **Narrow** | `width < 820` | `0 / 1*` (Hero hidden) | `36px` | `28px` | `13px` | `42px` / `14px` | `clamp(w-48, 280, 380)` | `40px` / `24px` | `24, 44, 24, 24` |
| **Compact** | `w <= 1120 \|\| h <= 680` | `0.42 / 0.58` | `38px` | `30px` | `13px` | `44px` / `14px` | `clamp(w*0.58-56, 320, 376)` | `42px` / `25px` | `28, 44, 28, 24` |
| **Standard** | `w <= 1380 \|\| h <= 820` | `0.46 / 0.54` | `42px` | `32px` | `14px` | `46px` / `14.5px` | `clamp(w*0.54-64, 360, 412)` | `44px` / `26px` | `36, 48, 36, 30` |
| **Comfortable** | `w <= 1680 \|\| h <= 980` | `0.48 / 0.52` | `46px` | `38px` | `14.5px` | `48px` / `15px` | `420px` | `46px` / `28px` | `40, 54, 40, 36` |
| **Expanded** | `w > 1680` | `0.50 / 0.50` | `50px` | `42px` | `15px` | `50px` / `15.5px` | `448px` | `50px` / `30px` | `48, 60, 48, 40` |
