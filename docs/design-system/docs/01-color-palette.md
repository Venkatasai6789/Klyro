# 01 · Klyro Browser Color Palette & Gradients

**Surface:** Klyro Assessment Browser (`src/Klyro.App` — WinUI 3)  
**Architecture:** Complete `50–990` / `50–950` tonal ladders + Browser Signature Gradients & Animated Perimeter Sweeps.

---

## Image Documentation · Palette & Gradient Sheets

### Image 1: `palette-neutrals.png` — Midnight Navy-Slate Complete Neutral Scale (`50–990`)

![Midnight Navy-Slate Complete Neutral Scale](../screenshots/components/palette-neutrals.png)

#### What This Image Documents
This swatch grid renders all **21 direct browser neutral stops** used across `LaunchPage.xaml` and `MainPage.xaml` (and codified in [KlyroTokens.xaml](../KlyroTokens.xaml)). Every swatch displays:
- Its visual tonal value with automatic WCAG foreground hex label (`#0B0F17` on light tints, `#F8FAFC` on dark slate/navy steps)
- Step number (`50` through `990`) and `XAML` provenance badge
- Canonical hex code and exact UI role in Klyro Browser

#### Color Governance & Contrast Rules Illustrated
- **Canvas Layering Hierarchy (bottom row `890`–`990`):** Rather than relying on blurred drop shadows against near-black surfaces, Klyro steps surfaces intentionally upward: `#050810` (`990` Scrim Base) -> `#070A11` (`975` Chrome Tab Strip) -> `#0B0F17` (`950` Primary Canvas & Toolbar) -> `#0D1422` (`925` Diagnostic Header) -> `#0E1525` (`915` Wi-Fi Scan Row) -> `#111827` (`900` Cards, Popovers, URL/Search Capsules) -> `#162033` (`875` Hover Lift).
- **Hairline Separation (`850` / `860` / `800` / `750`):** Every card and interactive control uses a crisp `1px` border (`#1E293B` at rest, `#192336` inner table rules, `#253554` accent chips, `#2B3F66` pointer hover rim).
- **Text Hierarchy (`50`–`600`):** `#F8FAFC` (`18.33:1` on canvas) holds headings; `#94A3B8` (`7.48:1` on canvas) carries subtitles and descriptions; `#64748B` (`4.03:1` on canvas) is strictly reserved for placeholders and footnotes.

| Shade | Hex | RGB | Resource / CSS Token | Browser Role |
| :---: | :--- | :--- | :--- | :--- |
| **50** | `#F8FAFC` | `248, 250, 252` | `TextPrimaryBrush` / `--klyro-midnight-50` | Headlines, modal titles, active tab labels |
| **100** | `#F1F5F9` | `241, 245, 249` | `--klyro-midnight-100` | Google Sign-In pill `PointerOver` fill, Sign Out icon hover ink |
| **200** | `#E2E8F0` | `226, 232, 240` | `--klyro-midnight-200` | Secondary pill CTA ink, accent chip labels, Wi-Fi list headers |
| **300** | `#CBD5E1` | `203, 213, 225` | `--klyro-midnight-300` | Toolbar SVG icon default stroke, inactive Wi-Fi tab label |
| **400** | `#94A3B8` | `148, 163, 184` | `TextSecondaryBrush` / `--klyro-midnight-400` | Subtitles, card body copy, ghost pill ink, window min/max glyphs |
| **500** | `#64748B` | `100, 116, 139` | `TextMutedBrush` / `--klyro-midnight-500` | Search/PIN placeholders, quiet diagnostic sublabels, footnotes |
| **600** | `#475569` | `71, 85, 105` | `--klyro-midnight-600` | Inline separators, dimmed URL border, disabled secondary ink |
| **700** | `#334155` | `51, 65, 85` | `--klyro-midnight-700` | Pending diagnostic indicator dot, pressed secondary border |
| **750** | `#2B3F66` | `43, 63, 102` | `HoverBorderBrush` / `--klyro-midnight-750` | Hover border accent on secondary pills, icon tiles & portal tiles |
| **800** | `#253554` | `37, 53, 84` | `--klyro-midnight-800` | Accent chip border & modal shield-key icon container border |
| **825** | `#202C42` | `32, 44, 66` | `--klyro-midnight-825` | Numbered step circle fill inside Security Restriction guide |
| **850** | `#1E293B` | `30, 41, 59` | `HairlineBorderBrush` / `--klyro-midnight-850` | Primary `1px` border on cards, inputs, Search bar & popovers |
| **860** | `#192336` | `25, 35, 54` | `SubtleDividerBrush` / `--klyro-midnight-860` | Preflight diagnostic checklist horizontal divider hairline |
| **875** | `#162033` | `22, 32, 51` | `ElevatedSurfaceBrush` / `--klyro-midnight-875` | Interactive hover surface, Min/Max hover & compact progress track |
| **890** | `#131C2E` | `19, 28, 46` | `--klyro-midnight-890` | Security restriction header strip & Wi-Fi row pressed surface |
| **900** | `#111827` | `17, 24, 39` | `CardSurfaceBrush` / `--klyro-midnight-900` | Cards, popovers, URL capsule, Hero Search capsule & portal tiles |
| **915** | `#0E1525` | `14, 21, 37` | `DynamicRowSurfaceBrush` / `--klyro-midnight-915` | `DynamicSurfaceButtonStyle` & Wi-Fi scan row surface (`#0D1526` header) |
| **925** | `#0D1422` | `13, 20, 34` | `HeaderSurfaceBrush` / `--klyro-midnight-925` | Screen 6 integrated 5-segment header & focused PasswordBox (`#0D1320`) |
| **950** | `#0B0F17` | `11, 15, 23` | `CanvasBgBrush` / `--klyro-midnight-950` | Main window background, active Home tab & `56px` navigation toolbar |
| **975** | `#070A11` | `7, 10, 17` | `ChromeStripBrush` / `--klyro-midnight-975` | Attached `40px` tab strip chrome (`#0F172A` inactive tab hover) |
| **990** | `#050810` | `5, 8, 16` | `--klyro-midnight-990` | Backdrop overlay scrim base (`#D9050810` 85% / `#CC050810` 80%) |

---

### Image 2: `palette-brand-semantic.png` — Brand, Semantic & Partner Identity Ramps (`50–950`)

![Brand, Semantic & Partner Shade Scales](../screenshots/components/palette-brand-semantic.png)

#### What This Image Documents
Every chromatic ramp inside Klyro Browser organized into unbroken `50–950` tonal ladders plus third-party portal brand identities. Swatches tagged `XAML` indicate exact hexes hardcoded in XAML/C#; swatches tagged `Scale` fill missing perceptual steps cleanly for design consistency:

1. **Royal Cobalt (`50–950`):**
   - Core Action Band (`500–800`): `#0066FF` Default (`4.83:1` white text), `#1A75FF` PointerOver, `#0052CC` Pressed (`6.82:1`), `#2563EB` Normal Rim, `#1D4ED8` Pressed Rim.
   - Focus & Recovery Band (`300, 400, 850, 900, 950`): `#93C5FD` (Proctor shield detail), `#3B82F6` (Search/URL/PIN focus border), `#152036` (Screen 6 active diagnostic row), `#1E3A5F` rim + `#0F1F3A` fill (Zero-Loss Code Preservation notice banner).
   - Extended Scale Tints (`50–200`): `#EFF6FF`, `#DBEAFE`, `#BFDBFE`.
2. **Electric Sky / Cyan (`50–950`):**
   - Highlight & Focus (`250–600`): `#7DD3FC` (`WifiHaloBrush` portal peak), `#5DCBFA` (Wordmark gradient start), `#38BDF8` (`FocusAccentBrush`, Screen 6 active `3px` left stripe, progress/avatar start), `#1075FE` (Home ambient halo core), `#0284C7` (Captive-portal `WifiCoreBrush` base).
   - Deep Portal Surfaces (`900, 950`): `#0C1F38` (`Login needed` ping badge), `#0C1A2B` (`Campus Wi-Fi` attached tab background during captive portal).
   - Extended Scale Stops (`50–200, 700, 800`): `#F0F9FF`, `#E0F2FE`, `#BAE6FD`, `#0369A1`, `#075985`.
3. **Ready Emerald (`50–950`):**
   - Verification & Online Wi-Fi: `#ECFDF5` / `#065F46` (Verified Google CTA `7.29:1`), `#86EFAC` / `#34D399` / `#10B981` (`ReadyEmeraldBrush`, online tab sweep, checkmarks), `#14532D` border, `#064E3B`, `#0A2E1A` (toolbar optimal ping fill), `#0A1819` (connected Wi-Fi tab fill), `#062E16` (popover optimal ping & `Campus Verified` chip).
   - Extended Scale Stops (`100–300, 600, 700`): `#D1FAE5`, `#A7F3D0`, `#6EE7B7`, `#059669`, `#047857`.
4. **Amber & Orange Latency Thresholds (`50–950`):**
   - Moderate Ping (`80–249 ms`): Popover `#F59E0B` on `#261A08` (`#52370D` rim, `7.93:1`) vs Toolbar `#D97706` on `#1A1504` (`#42300A` rim).
   - High Ping (`>= 250 ms`): Popover `#FB923C` on `#291308` (`#5A2D10` rim, `7.79:1`) vs Toolbar `#EA580C` on `#1A0F04` (`#431A07` rim).
   - CodeChef Highlight (`300`): `#FCD34D` (`500`: `#F59E0B`).
   - Extended Scale Stops (`50–200, 700`): `#FFFBEB`, `#FEF3C7`, `#FDE68A`, `#B45309`.
5. **Crimson Coral (`50–950`):**
   - Lockout & Error UI: `#FCA5A5` (`9.68:1` on `#1F1014`), `#F87171` (Danger rim), `#EF4444` (`DangerCoralBrush` & Offline alert `4.71:1`), `#DC2626` (Exit CTA & Window Close hover `4.83:1`), `#B91C1C` (Pressed / Offline sweep base), `#7F1D1D` (Offline/Shield rim), `#5C1D24` (Error card & PIN chip rim), `#381419` (Security restriction shield badge), `#251318` (Blocked shield & PIN badge), `#1E1115` (Screen 6 failed check row), `#1F1014` (Error card & Offline Wi-Fi tab).
   - Extended Scale Stops (`50–200`): `#FEF2F2`, `#FEE2E2`, `#FECACA`.
6. **Partner & Allowed Portal Identity Tokens:**
   - Google OAuth: `#FFFFFF` pill (`#F1F5F9` hover), `#0F172A` text (`17.85:1`), multi-color G vector (`#4285F4`, `#34A853`, `#FBBC05`, `#EA4335`).
   - Google Forms Tile: `#1C152B` badge (`#352554` rim, `#7E57C2` / `#B39DDB`).
   - CodeChef Tile: `#1F1912` badge (`#3D2B14` rim, `#F59E0B` / `#FCD34D`).

---

### Image 3: `gradients-surfaces.png` — Browser Signature Gradients & Sweeps

![Klyro Browser Gradients & Wi-Fi Tab Sweeps](../screenshots/components/gradients-surfaces.png)

#### What This Image Documents
Visualizes all **6 signature gradient and animated perimeter sweep definitions** defined in `LaunchPage.xaml` and `MainPage.xaml`:

| Gradient / Sweep Name | Exact Color Stops & Vector | Where Applied & Rules |
| :--- | :--- | :--- |
| **`KlyroTextGradientBrush`** | `Linear (0,0 -> 1,0.15)`: `#5DCBFA (0.0)` -> `#0066FF (1.0)` | Strictly reserved for the `Klyro` wordmark display heading (`Screen 1` & Home brand strip). Never apply to body copy. |
| **`ProgressFillGradientBrush`** | `Linear (0,0 -> 1,0)`: `#38BDF8 (0.0)` -> `#0066FF (1.0)` | Fills the `6px` height Startup diagnostic pill track (`#162033` background). |
| **`AvatarGradientBrush`** | `Linear (0,0 -> 1,1)`: `#38BDF8 (0.0)` -> `#0066FF (1.0)` | Renders crisp initial circles (`52×52` Onboarding, `40×40` Profile Popover) when photo download is unavailable offline. |
| **Home Ambient Center Glow** | `Radial (0.5, 0.5)`: `#141075FE (0.0)` -> `#0638BDF8 (0.52)` -> `#00000000 (1.0)` | Subtle `640×640` background atmosphere behind the Home logo and `620×50` search capsule (`Screen: app-main-home.png`). |
| **Wi-Fi Online Sweep (`9s`)** | Core `#10B981 -> #34D399 -> #86EFAC` · Halo `#064E3B -> #34D399 -> #10B981` | `360°` rotating border sweep around the `#0A1819` `Campus Wi-Fi` browser tab when connected (`0.24` halo opacity). |
| **Portal & Offline Sweeps (`6s`)** | Portal: `#0284C7 -> #38BDF8 -> #7DD3FC` (`#0C1A2B`) · Offline: `#B91C1C -> #EF4444 -> #FCA5A5` (`#1F1014`) | Faster `6s` urgency cadence alerting candidates to captive-portal authentication or lost Wi-Fi. |
