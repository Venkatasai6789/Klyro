# Klyro Browser Design System Specification (v1.2.0)

> **Self-Contained Browser Design System (`src/Klyro.App`):** Everything in this design system is derived strictly from the **Klyro Assessment Browser (`LaunchPage.xaml`, `MainPage.xaml`, `LaunchPage.xaml.cs`, `MainPage.xaml.cs`, and `Assets/`)**, bundled cleanly into this single self-contained folder with **zero Admin/Installer items** and **zero edits to any live browser UI screen**.

---

## Bundled Files & Topic Documentation

| File / Guide | Purpose & Image Coverage | Location |
| :--- | :--- | :--- |
| **Bundle Index & Directory Map** | Folder quick-start & chapter links | [README.md](./README.md) |
| **01 · Color Palette & Gradients** | Full 50–990 Midnight, Cobalt, Cyan, Emerald, Amber/Orange, Crimson & Partner shades; explains `palette-neutrals.png`, `palette-brand-semantic.png`, `gradients-surfaces.png` | [docs/01-color-palette.md](./docs/01-color-palette.md) |
| **02 · Typography & Geometry** | `Segoe UI Variable Display` + `Consolas`, 5-tier `ApplyResponsiveLayout`, spacing, radii (`10–25px`), press physics; explains `typography-specimens.png`, `spacing-radius-elevation.png` | [docs/02-typography-geometry.md](./docs/02-typography-geometry.md) |
| **03 · UI Component Catalog** | Full XAML button, input, tab, card, badge & modal styles + explains all 6 `comp-*-browser.png` component images | [docs/03-components.md](./docs/03-components.md) |
| **04 · Onboarding Screens (`LaunchPage`)** | Dedicated per-image UX documentation for all 12 `LaunchPage` captures (`app-screen1..7*.png`) | [docs/04-screens-onboarding.md](./docs/04-screens-onboarding.md) |
| **05 · Browser Shell (`MainPage`)** | Dedicated per-image UX documentation for all 5 `MainPage` captures (`app-main-*.png`) + runtime lockdown overlays | [docs/05-screens-browser.md](./docs/05-screens-browser.md) |
| **06 · Icons, SVGs & Hero Artwork** | Individual docs + previews for all 9 3D PNG icons, 3 hero backdrops & 11 `24×24` SVG glyphs | [docs/06-icons-and-assets.md](./docs/06-icons-and-assets.md) |
| **Interactive HTML Specimen Portal** | Offline visual browser specimen consuming local `./assets/` & `./screenshots/` | [index.html](./index.html) |
| **W3C DTCG JSON / CSS / XAML Tokens** | Machine-readable & native styling tokens | [tokens.json](./tokens.json) · [tokens.css](./tokens.css) · [KlyroTokens.xaml](./KlyroTokens.xaml) |

---

## 1. Design Philosophy & Ergonomic Foundations

1. **Midnight Focus Architecture (`#0B0F17` / `#070A11`):** Low-glare Midnight navy-slate canvases ease pupil fatigue during proctored testing while elevating text (`#F8FAFC`), glass icons, and Cobalt CTAs (`#0066FF`).
2. **Split Onboarding -> Calm Dual-Tab Shell:** `LaunchPage` pairs contextual `LeftHeroPanel` illustrations with focused single-column cards (`280–448px`), transitioning seamlessly into `MainPage`'s `40px` tab strip, `56px` toolbar, and `620×50` Exam Home launchpad.
3. **Rim-Light Depth Stack (`60 / 30 / 10`):** Surfaces step subtly (`#050810` -> `#070A11` -> `#0B0F17` -> `#0D1422` -> `#0E1525` -> `#111827` -> `#162033`) bordered by `1px` crisp hairlines (`#1E293B` -> `#2B3F66` on hover).
4. **Signal-Pure Semantic Color:** Cobalt (`#0066FF`) & Sky (`#38BDF8`) signify interaction; Emerald (`#10B981`), Amber/Orange (`#F59E0B` / `#FB923C` / `#D97706` / `#EA580C`), and Crimson (`#EF4444` / `#DC2626`) denote verification, latency thresholds, or lockouts.

---

## 2. Color Palettes (All Shades 50–990) & Signature Gradients

> Full shade-by-shade explanations and contrast mappings live in [docs/01-color-palette.md](./docs/01-color-palette.md).

![Midnight Navy-Slate Complete Neutral Scale](./screenshots/components/palette-neutrals.png)

*Image explanation (`palette-neutrals.png`):* Documents all **21 direct `Klyro.App` Midnight Navy-Slate neutral shades** (`50` `#F8FAFC` text through `990` `#050810` modal scrims), defining every canvas, chrome bar, hairline border, and hover elevation layer.

![Brand, Semantic & Partner Shade Scales](./screenshots/components/palette-brand-semantic.png)

*Image explanation (`palette-brand-semantic.png`):* Documents unbroken **`50–950` tonal ladders** for Royal Cobalt (`#0066FF` core CTA), Electric Sky/Cyan (`#38BDF8`/`#5DCBFA` focus & portal tab), Ready Emerald (`#10B981`/`#ECFDF5` verification & `<80ms` ping), Amber/Orange (`#F59E0B`/`#FB923C`/`#D97706`/`#EA580C` moderate & high latency tiers), Crimson Coral (`#EF4444`/`#DC2626`/`#1F1014` lockouts & danger actions), and Partner Identity tokens (Google 4-color G, CodeChef `#1F1912`, Google Forms `#1C152B`). Swatches marked `XAML` indicate direct hardcoded stops; `Scale` stops complete the perceptual tonal ladder.

![Klyro Browser Gradients & Wi-Fi Tab Sweeps](./screenshots/components/gradients-surfaces.png)

*Image explanation (`gradients-surfaces.png`):* Captures all 6 browser gradients: `KlyroTextGradientBrush` (`#5DCBFA -> #0066FF`), `ProgressFillGradientBrush` (`#38BDF8 -> #0066FF`), `AvatarGradientBrush` (`#38BDF8 -> #0066FF`), Home Ambient Center Glow (`#141075FE -> #0638BDF8 -> #0000`), and the 3 `Campus Wi-Fi` `360°` animated perimeter sweeps (Online Emerald `9s`, Portal Sky `6s`, Offline Crimson `6s`).

---

## 3. Typography, 5-Tier Responsive Scaling & Geometry

> Detailed breakpoint & radius specs live in [docs/02-typography-geometry.md](./docs/02-typography-geometry.md).

![Klyro Browser Type Scale & 5-Tier Responsive Font Scaling](./screenshots/components/typography-specimens.png)

*Image explanation (`typography-specimens.png`):* Renders all 7 browser typographic hierarchy tiers in `"Segoe UI Variable Display", "Segoe UI"` + `"Consolas"` mono, spanning `50px` bold wordmarks down to `10.5–11.5px` monospaced incident IDs (`INC-8941`) and quiet `#64748B` footnotes. Scaling adapts across 5 breakpoints inside `LaunchPage.ApplyResponsiveLayout`: `Narrow (<820px)`, `Compact (<=1120||<=680)`, `Standard (<=1380||<=820)`, `Comfortable (<=1680||<=980)`, and `Expanded (>1680px)`.

![Browser Corner Radii & Surface Depth](./screenshots/components/spacing-radius-elevation.png)

*Image explanation (`spacing-radius-elevation.png`):* Documents the `10px–25px` capsule radius system (`10px` icon tiles -> `12px` cards/tabs -> `16px` popovers -> `18px` modals -> `20px` URL bar -> `22px` PIN inputs -> `23px` pill CTAs -> `25px` Hero Search capsule), `0.985×` tactile pill press physics, and the 6-layer Midnight surface elevation stack (`L0 #D9050810` through `L5 #162033`).

---

## 4. UI Component Suites (With Visual Specs)

> Full XAML VisualStates, sizing tables, and per-component usage guidelines live in [docs/03-components.md](./docs/03-components.md).

- **Buttons & Window Chrome:** ![Buttons & Chrome](./screenshots/components/comp-buttons-browser.png) — *Explained:* All `46px` Pill CTA styles (`Primary`, `Google Sign-In` including `#ECFDF5`/`#10B981` Verified state, `Secondary`, `Danger #DC2626`, `34px Accent Chip`, `Ghost`, `30px Compact Pill`), `36×36` Toolbar buttons (`0.32` disabled), and `44×34` Window Min/Max/Close controls strip.
- **Inputs & Search Capsules:** ![Inputs & Capsules](./screenshots/components/comp-inputs-browser.png) — *Explained:* `620×50` Hero Search Capsule, `40px` URL Address Pill with HTTPS `url-lock.svg`, `44px` `CleanPillPasswordBoxStyle` Default/Focused/Revealed/Error states, `MenuRowButtonStyle` popover menu items, and inline Wi-Fi passphrase capsule.
- **Navigation Chrome & Steppers:** ![Navigation & Steppers](./screenshots/components/comp-navigation-browser.png) — *Explained:* `40px` Dual-WebView attached tab strip (`CornerRadius="12,12,0,0"`) displaying all 3 animated Wi-Fi perimeter sweep variants alongside the `3`-dot onboarding stepper and `Screen 6` `5`-segment diagnostic progress bar.
- **Surface Cards & Portal Tiles:** ![Cards & Portal Tiles](./screenshots/components/comp-cards-browser.png) — *Explained:* `Screen 4/5` Candidate Identity Card with Google `G` badge + `Switch` chip, `Screen 6` active (`#152036`/`#38BDF8`) and failed (`#1E1115`/`#EF4444`) diagnostic rows, `168×104` `CodeChef` & `Google Forms` quick-launch tiles, and `#0E1525` Wi-Fi scan rows.
- **Network Latency & Security Badges:** ![Latency & Status Badges](./screenshots/components/comp-badges-browser.png) — *Explained:* Compares Main Toolbar latency pills (`38px`) vs Wi-Fi Popover latency chips across all 5 runtime thresholds (`<80ms`, `80–249ms`, `>=250ms`, `Login needed`, `Offline`), plus `Campus Verified`, `PIN REQUIRED`, and lockdown badges.
- **Lockout Modals & Recovery Banners:** ![Lockout Modals & Overlays](./screenshots/components/comp-modals-browser.png) — *Explained:* `400px` Website Blocked centered dialog, Security Restriction `#1F1014`/`#5C1D24` incident card (`INC-8941`), `#0F1F3A`/`#1E3A5F` Zero-Loss Code Preservation banner, and Screen 3 inline `Connection unavailable` recovery card.
- **3D Icons, Vector SVGs & Artwork:** ![3D Icons, Vector SVGs & Artwork](./screenshots/components/comp-icons-browser.png) — *Explained:* All 9 isometric 3D glass PNGs, all 11 custom `24×24` SVG glyphs (`1.75–1.85px` stroke), and the 3 `LeftHeroPanel` hero illustrations (individual per-asset guide in [docs/06-icons-and-assets.md](./docs/06-icons-and-assets.md)).

---

## 5. Browser Screen Captures (`LaunchPage` & `MainPage`)

### Onboarding & Preflight (`LaunchPage`, 12 Live Captures)

> Individual screen-by-screen documentation for every capture below lives in [docs/04-screens-onboarding.md](./docs/04-screens-onboarding.md).

| Screen Capture | Screen Role & Summary |
| :--- | :--- |
| ![Screen 1](./screenshots/screens/app-screen1-startup.png) | **01 · Startup & Pipeline:** `46/54` hero split, `KlyroTextGradientBrush`, `6px` progress capsule, 4-icon trust dock. |
| ![Screen 2](./screenshots/screens/app-screen2-welcome.png) | **02 · Welcome (Step 1/3):** `20px` Cobalt stepper pill, 3 isometric 3D value tiles, `Get Started` pill CTA. |
| ![Screen 3](./screenshots/screens/app-screen3-account-setup.png) | **03 · Account Setup (Step 2/3):** `Google_Signin_Screen.png` backdrop + `#FFFFFF` Google Sign-In pill. |
| ![Screen 3b](./screenshots/screens/app-screen3-error-card.png) | **03b · Connection Unavailable:** `#1F1014` inline error card exposing `Try Again`, `Campus Wi-Fi`, and `Offline PIN`. |
| ![Screen 3c](./screenshots/screens/app-screen3-invigilator-modal.png) | **03c · Invigilator Bypass Modal:** `400px` PIN dialog over `#D9050810` scrim using `proctor-shield-key.svg`. |
| ![Screen 3d](./screenshots/screens/app-screen3-network-fallback.png) | **03d · Wi-Fi Fallback Sheet:** 6-card offline Wi-Fi & captive-portal fallback view inside `CampusPortalOverlay`. |
| ![Screen 4](./screenshots/screens/app-screen4-account-connected.png) | **04 · Connected (Step 3/3):** Circular Google photo + `20×20` Google `G` mini badge + Emerald check. |
| ![Screen 4b](./screenshots/screens/app-screen4-initials-fallback.png) | **04b · Initials Avatar Fallback:** `AvatarGradientBrush` (`#38BDF8 -> #0066FF`) initials circle when offline. |
| ![Screen 5](./screenshots/screens/app-screen5-prepare.png) | **05 · Prepare Environment:** Returning-user screen adding `⇄ Switch` chip and 5-icon readiness preview dock. |
| ![Screen 6](./screenshots/screens/app-screen6-verifying.png) | **06 · Verifying Environment:** Unified `#111827` surface with 5-segment progress meter & `#152036`/`#38BDF8` active check row. |
| ![Screen 6b](./screenshots/screens/app-screen6-failed.png) | **06b · Verification Incomplete:** Halts with `#EF4444` failed bar/stripe, red remediation box & `Back` / `Try Again`. |
| ![Screen 7](./screenshots/screens/app-screen7-remote-access.png) | **07 · Remote Access Detected:** Crimson shield veil on `Test_Screen_Bg.png`, self-remediation steps & `Check Again` / `Exit`. |

### Assessment Browser Shell (`MainPage`, 5 Live Captures)

> Individual screen-by-screen documentation for every capture below lives in [docs/05-screens-browser.md](./docs/05-screens-browser.md).

| Screen Capture | Screen Role & Summary |
| :--- | :--- |
| ![Main Home](./screenshots/screens/app-main-home.png) | **Home & Dual-Tab Chrome:** `40px` tab strip with animated emerald `Campus Wi-Fi` glow, `56px` toolbar, `640×640` radial glow, `72px` logo, `620×50` Search & `CodeChef`/`Google Forms` tiles. |
| ![Main Wi-Fi](./screenshots/screens/app-main-wifi.png) | **Wi-Fi Popover (`372px`):** Active SSID telemetry, `#062E16` `24 ms` optimal ping badge, `Portal` launcher & `#0E1525` scan list. |
| ![Main Profile](./screenshots/screens/app-main-profile.png) | **Profile Popover (`276px`):** Candidate identity header, `Sign out` row & `Exit assessment` row guarded by `#251318` `PIN` chip. |
| ![Main Blocked](./screenshots/screens/app-main-blocked.png) | **Website Blocked Overlay (`400px`):** `#251318` Shield-Lock emblem over `#CC050810` scrim with single `Go back` CTA. |
| ![Main PIN](./screenshots/screens/app-main-pin.png) | **Exit PIN Modal (`400px`):** Rotating invigilator exit PIN authorization gate (`44px` `CleanPillPasswordBoxStyle`). |

---

## 6. WCAG 2.1 Contrast Verification & Non-Destructive Governance

| Foreground / Background Pair | Browser Role | Ratio | WCAG Level |
| :--- | :--- | :---: | :--- |
| `#F8FAFC` on `#0B0F17` | Primary headings & display titles on Canvas | **`18.33 : 1`** | **AAA Pass** |
| `#0F172A` on `#FFFFFF` | Google Sign-In Pill label | **`17.85 : 1`** | **AAA Pass** |
| `#F8FAFC` on `#111827` | Modal & Card headings | **`16.96 : 1`** | **AAA Pass** |
| `#FCA5A5` on `#1F1014` | Error card & Security restriction titles | **`9.68 : 1`** | **AAA Pass** |
| `#F59E0B` on `#261A08` | Moderate ping chip (Wi-Fi Popover) | **`7.93 : 1`** | **AAA Pass** |
| `#FB923C` on `#291308` | High ping chip (Wi-Fi Popover) | **`7.79 : 1`** | **AAA Pass** |
| `#38BDF8` on `#0C1F38` | `Login needed` portal latency chip | **`7.73 : 1`** | **AAA Pass** |
| `#94A3B8` on `#0B0F17` | Subtitle copy on Canvas | **`7.48 : 1`** | **AAA Pass** |
| `#065F46` on `#ECFDF5` | Verified Google Sign-In Pill | **`7.29 : 1`** | **AAA Pass** |
| `#94A3B8` on `#111827` | Descriptions & card body metadata | **`6.92 : 1`** | **AA+** |
| `#FFFFFF` on `#0052CC` | Primary Pill Pressed state | **`6.82 : 1`** | **AA+** |
| `#10B981` on `#062E16` | Optimal ping chip (Wi-Fi Popover) | **`5.87 : 1`** | **AA Pass** |
| `#FFFFFF` on `#0066FF` | Primary Pill CTA (`46px` SemiBold) | **`4.83 : 1`** | **AA Pass** |
| `#FFFFFF` on `#DC2626` | Danger Exit Pill CTA | **`4.83 : 1`** | **AA Pass** |
| `#EF4444` on `#251318` | Offline ping badge (`0% · Offline`) | **`4.71 : 1`** | **AA Pass** |
| `#FFFFFF` on `#1A75FF` | Primary Pill Hover state | **`4.17 : 1`** | **AA Large** |
| `#64748B` on `#0B0F17` | Non-essential footnotes (keep off essential text) | **`4.03 : 1`** | **Borderline** |
| `#64748B` on `#111827` | Search / PIN placeholders | **`3.73 : 1`** | **Placeholder** |
