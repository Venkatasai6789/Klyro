# Klyro Browser Design System Bundle (v1.2.0)

> **Self-Contained Package · Browser Only (`src/Klyro.App`):** Everything needed to inspect, reference, or implement the **Klyro Assessment Browser** design system—full color shade ramps (`50–990`), typography & responsive scaling, WinUI 3 styles, tokens (`JSON` / `CSS` / `XAML`), interactive HTML portal, bundled image/SVG assets, and image-by-image documentation—lives inside this single folder. Zero production UI files were altered.

---

## Bundle Directory Map

```text
docs/design-system/
├── README.md                     <- You are here (Bundle index & quick start)
├── DESIGN_SYSTEM.md              <- Complete single-file reference specification
├── index.html                    <- Self-contained interactive specimen portal
├── tokens.json                   <- W3C DTCG 3-layer design tokens (JSON)
├── tokens.css                    <- Canonical CSS custom properties
├── KlyroTokens.xaml              <- WinUI 3 XAML colors, brushes, gradients & geometry
├── docs/                         <- Detailed image-by-image & section guides
│   ├── 01-color-palette.md       <- All 50–990 shades + palette & gradient image docs
│   ├── 02-typography-geometry.md <- Fonts, 5-tier scaling, radii & depth image docs
│   ├── 03-components.md          <- WinUI 3 buttons, inputs, tabs, cards, badges & modals docs
│   ├── 04-screens-onboarding.md  <- Detailed walkthrough of all 12 LaunchPage screen captures
│   ├── 05-screens-browser.md     <- Detailed walkthrough of all 5 MainPage shell captures
│   └── 06-icons-and-assets.md    <- Detailed docs for every 3D PNG icon (9), backdrop (3) & SVG (11)
├── assets/                       <- Self-contained UI assets bundled from Klyro.App
│   ├── *.png                     <- 9 Isometric 3D icons + 3 LeftHeroPanel backdrops
│   └── icons/*.svg               <- 11 Custom 24×24 vector glyphs
└── screenshots/
    ├── components/               <- 12 @2x Palette, Gradient, Typography, Geometry & Component PNGs
    └── screens/                  <- 17 Live runtime Klyro.App.exe screen PNGs
```

---

## Documentation Chapters (With Full Image Explanations)

| Guide | What It Covers & Which Images It Explains | Link |
| :--- | :--- | :--- |
| **Master Specification** | Unified all-in-one handbook + WCAG 2.1 contrast audit + governance notes | [DESIGN_SYSTEM.md](./DESIGN_SYSTEM.md) |
| **01 · Color Palette & Gradients** | Complete Midnight `50–990`, Cobalt, Cyan, Emerald, Amber/Orange, Crimson & Partner `50–950` ramps; documents `palette-neutrals.png`, `palette-brand-semantic.png`, `gradients-surfaces.png` | [01-color-palette.md](./docs/01-color-palette.md) |
| **02 · Typography & Geometry** | `Segoe UI Variable Display` + `Consolas` scales, 5-tier `ApplyResponsiveLayout` breakpoints, radii (`10–25px`), press physics; documents `typography-specimens.png`, `spacing-radius-elevation.png` | [02-typography-geometry.md](./docs/02-typography-geometry.md) |
| **03 · UI Component Catalog** | Full XAML styles, sizes, VisualStates & layout specs; documents all 6 `comp-*-browser.png` component suites | [03-components.md](./docs/03-components.md) |
| **04 · Onboarding Screens (1–7)** | Image-by-image UX breakdown of all 12 `LaunchPage` screenshots (`app-screen1..7*.png`) | [04-screens-onboarding.md](./docs/04-screens-onboarding.md) |
| **05 · Browser Shell (`MainPage`)** | Image-by-image UX breakdown of Exam Home, Wi-Fi/Profile popovers, Blocked URL & Exit PIN (`app-main-*.png`) | [05-screens-browser.md](./docs/05-screens-browser.md) |
| **06 · Icons, SVGs & Backdrops** | Individual docs & previews for all 9 3D glass PNG icons, 3 hero illustrations, and 11 `24×24` SVG glyphs | [06-icons-and-assets.md](./docs/06-icons-and-assets.md) |

---

## Visual Specimen Portal & Tokens

- Open [index.html](./index.html) in any browser to browse interactive palette cards, typography scales, buttons, search bars, tab strip glow variants, and screen galleries offline (all assets load cleanly from `./assets/` and `./screenshots/`).
- Consume machine-readable tokens from [tokens.json](./tokens.json), CSS custom properties from [tokens.css](./tokens.css), or XAML keys from [KlyroTokens.xaml](./KlyroTokens.xaml).
