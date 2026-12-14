# Klyro Adaptive Theme & Brand Design System

**Scope:** `src/Klyro.App` (`Themes/KlyroThemeResources.xaml`, `App.xaml`, `KlyroThemeManager.cs`, `ThemePreferenceService.cs`, `LaunchPage.xaml`, `MainPage.xaml`)  
**Modes:** System Default (OS-synced `AppsUseLightTheme`), Light Theme, Dark Theme  
**Typography:** `Inter` (Body / UI) + `Inter Display` (Display Headings), Tabular Numerals (`.tnum`)

---

## 1. Design Philosophy

1. **Flat Matte Layering (Zero Gradients):** Surfaces and interactive controls use solid matte tonal elevation rather than multi-stop gradients or heavy drop shadows, reducing visual fatigue during timed proctored exams.
2. **Balanced 4-Step Neutral Foundations:**
   - **Light Mode:** Soft architectural grays (`#E5E5E5` canvas -> `#F4F4F4` shell -> `#FFFFFF` card/pill -> `#E8E8E8` muted inset -> `#D6D6D6` 1px borders) paired with soft off-black ink (`#141414` / `#4A4A4A` / `#636363`).
   - **Dark Mode:** Four progressive charcoal tiers (`#060606` canvas -> `#0D0D0D` shell -> `#171717` card/pill -> `#202020` muted inset -> `#282828` hairlines) paired with calibrated off-white ink (`#F5F5F5` / `#A0A0A0` / `#707070`).
3. **Calm Sapphire-Cobalt Brand CTAs:** Derived directly from the `Klyro_Logo.png` cobalt identity at moderated saturation (`66–67%`) so primary actions clearly lead visual hierarchy in both Light and Dark themes without harsh neon glare, meeting WCAG 2.1 AA (`>= 4.5:1` white-text contrast) across all interactive states.
4. **Preserved Onboarding Illustration Identity:** Split `LeftHeroPanel` illustrations (`StartUp_Screen_Bg.png`, `Google_Signin_Screen.png`, `Test_Screen_Bg.png`) remain unaltered in both themes for consistent brand recognition.

---

## 2. Color Tokens (`Themes/KlyroThemeResources.xaml`)

### 2.1 Neutral Surfaces, Borders & Ink

| Token | Light Theme | Dark Theme | Usage |
| :--- | :--- | :--- | :--- |
| `CanvasBgBrush` | `#FFE5E5E5` | `#FF060606` | Outer window frame & backdrops |
| `ShellBgBrush` | `#FFF4F4F4` | `#FF0D0D0D` | Onboarding right pane & workspace backdrop |
| `HeaderSurfaceBrush` | `#FFEEEEEE` | `#FF121212` | Tab chrome strip, card diagnostic header strip |
| `SurfaceBgBrush` | `#FFFFFFFF` | `#FF171717` | Primary cards, inputs, popovers, modals, URL bar |
| `MutedBgBrush` | `#FFE8E8E8` | `#FF202020` | Inset containers, Wi-Fi rows, segmented tracks |
| `LineBorderBrush` | `#FFD6D6D6` | `#FF282828` | `1px` hairline separators & resting borders |
| `InkPrimaryBrush` | `#FF141414` | `#FFF5F5F5` | Headings, primary labels, active tabs |
| `InkSecondaryBrush` | `#FF4A4A4A` | `#FFA0A0A0` | Descriptions, subtitles, inactive nav text |
| `InkMutedBrush` | `#FF636363` | `#FF707070` | Footnotes, timestamps, placeholders |
| `InverseBgBrush` / `OnInverseBrush` | `#FF181818` / `#FFFFFFFF` | `#FFF6F6F6` / `#FF121212` | Utility segmented pills (`System \| Light \| Dark`) |

### 2.2 Klyro Brand CTA, Focus & Secondary Buttons (Solid Matte)

| Token | Light Theme | Light Contrast vs `#FFFFFF` | Dark Theme | Dark Contrast vs `#FFFFFF` | Usage |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `PrimaryActionBrush` | `#FF2B61CF` | `5.65 : 1` | `#FF3367D6` | `5.18 : 1` | `Get Started`, `Continue`, `Start Check`, `Search`, `Go back`, Campus `Connect`, active stepper/loading fill |
| `PrimaryHoverBrush` | `#FF2453B5` | `7.05 : 1` | `#FF3B71E3` | `4.51 : 1` | Primary CTA `PointerOver` |
| `PrimaryPressedBrush` | `#FF1D4496` | `9.05 : 1` | `#FF2653B3` | `7.07 : 1` | Primary CTA `Pressed` |
| `PrimaryRimBrush` | `#FF2453B5` | — | `#FF467AE8` | — | Crisp `1px` perimeter definition |
| `OnPrimaryBrush` | `#FFFFFFFF` | — | `#FFFFFFFF` | — | Labels & glyphs inside Primary CTAs & fallback avatars |
| `FocusAccentBrush` | `#FF2B61CF` | — | `#FF5B8DEF` | — | Keyboard focus visual & active input border (`URL`, `Search`, `PIN`) |
| `CheckingSurfaceBrush` | `#FFEFF4FC` | — | `#FF141D2E` | — | Active diagnostic check card elevation (`Screen 6`) |
| `CheckingAccentBrush` | `#FF2B61CF` | — | `#FF5B8DEF` | — | Active diagnostic `3px` left accent & segment bar |
| `SecondaryBtnBgBrush` | `#FFFFFFFF` | — | `#FF1D1D20` | — | `Check Again`, `Cancel`, `Return to Setup`, `Scan` |
| `SecondaryBtnHoverBrush` | `#FFF4F6FA` | — | `#FF26282E` | — | Secondary pill hover surface |
| `SecondaryBtnBorderBrush` | `#FFD4D6DC` | — | `#FF303036` | — | Crisp `1px` secondary button rim (`#A8BCE6` / `#4D6699` hover) |
| `GoogleBtnBgBrush` / `GoogleBtnFgBrush` | `#FF181818` / `#FFFFFFFF` | — | `#FFF6F6F6` / `#FF121212` | — | High-contrast Google OAuth pill (`GoogleGBadge` medallion in Light) |
| `DangerBtnBgBrush` | `#FFC83737` | `5.18 : 1` | `#FFC83737` | `5.18 : 1` | Destructive exit CTAs (`Exit`, `Exit Klyro`) |
| `DangerBtnHoverBrush` | `#FFB32D2D` | `6.31 : 1` | `#FFD13E3E` | `4.70 : 1` | Destructive CTA hover |
| `DangerBtnPressedBrush` | `#FF9E2424` | `7.69 : 1` | `#FFB32D2D` | `6.31 : 1` | Destructive CTA pressed |

### 2.3 Semantic Status Tokens

| Role | Light Theme | Dark Theme |
| :--- | :--- | :--- |
| Operational / Success | `#FF209E54` (`#FFEAF7EF` surface / `#FFAADBC0` rim) | `#FF4ACD7A` (`#FF112419` surface / `#FF204831` rim) |
| Caution / Degraded | `#FFE8A50C` (`#FFFEF7E6` surface / `#FFF3D58C` rim) | `#FFFAC440` (`#FF261E0A` surface / `#FF594414` rim) |
| Error / Lockout Ink | `#FFD9383E` (`#FFFCECEE` surface / `#FFF2B8BB` rim) | `#FFFF6B6B` (`#FF251315` surface / `#FF56252A` rim) |

---

## 3. Typography System (`App.xaml`)

Static variable-weight TTF files bundled in `src/Klyro.App/Assets/Fonts/` (`SIL OFL 1.1`):

- **`KlyroBodyFontFamily`:** `ms-appx:///Assets/Fonts/#Inter`, falling back through `Inter, Segoe UI Variable, Segoe UI`
- **`KlyroDisplayFontFamily`:** `ms-appx:///Assets/Fonts/#Inter Display`, falling back through `Inter, Segoe UI Variable Display`
- **4-Tier Weight & Tracking Scale:**
  - **Tier 1 (Display Headings `18–50px`, Brand Wordmarks):** `Inter Display` `Bold (700)`, tight display tracking (`CharacterSpacing="-20"` to `"-30"`). Lead-in `"Welcome to"` (`56%` display size) uses `SemiBold (600)` in `InkSecondaryBrush` for clear brand contrast above bold `"Klyro"`.
  - **Tier 2 (Primary/Secondary/Google/Danger CTAs, Feature Tiles, Tabs, Check Rows):** `Inter` `SemiBold (600)`, crisp control tracking (`-2` to `-4`).
  - **Tier 3 (Interactive Micro Controls & Badges):** `Inter` `Medium (500)` (`System | Light | Dark` inactive pills, launchpad protection chips).
  - **Tier 4 (Subtitles, Body Copy & Footnotes):** `Inter` `Normal (400)`, open neutral tracking (`0`) with `LineHeight` `21–22` for relaxed reading on 96-DPI displays.
- **Tabular Alignment:** Applied on numeric latency telemetry, countdowns, and preflight progress indices (`Typography.NumeralAlignment="Tabular"`).
- **Clear CTA & Control Hierarchy:** Each screen/modal presents a single Sapphire-Cobalt `Primary` CTA, bordered `Secondary` escape routes (`Cancel`, `Check Again`, `Back`), and semantic Crimson `Danger` exit actions.

---

## 4. Theme Persistence & Runtime Architecture

- **First-Flight Default:** `ThemePreferenceService` initializes `KlyroThemePreference.System` (`%LocalAppData%\Klyro\theme_preference.json`) so newly launched installations follow Windows `AppsUseLightTheme`. `--reset` clears persisted theme preference back to `System`.
- **Instant Live Switching:** `KlyroThemeManager` syncs `MainWindow`, `LaunchPage`, `MainPage`, open `WebView2` `PreferredColorScheme`, DWM titlebar caption/immersive dark attributes, and dynamic C# brushes in real time via `ThemeChanged`.
