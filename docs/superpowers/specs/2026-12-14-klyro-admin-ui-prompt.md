# Handoff Prompt — Klyro Secure Assessment Admin Portal (React + Tailwind v4)

**Purpose:** Build a responsive, pixel-disciplined React + TypeScript + Tailwind CSS v4 frontend for the **Klyro Secure Assessment Administration Portal** inside `admin/`. It adapts the clean operational density, exact typographic hierarchy, fixed `<colgroup>` table geometry, and 4-band responsive shell of the reference CRM layout into **Klyro’s** proctoring domain—supporting **both** a Klyro Midnight **Dark Theme** (default) and a crisp, warm-neutral off-white **Light Theme** (zero bluish tint).

---

## 1. Authentication & Role Architecture (Unified Google Login)

- **Single Centered Login Screen:** Both **Super Admin** and **Faculty** sign in through the exact same centered Google Sign-In card featuring the official **Klyro Logo** (`klyro-logo.png`), application title (**"Klyro Admin Portal"**), subtitle (**"Secure Assessment Control & Live Proctoring"**), and one primary **"Continue with Google"** button.
- **Role Resolution After Login:**
  1. **Super Admin:** Full visibility across all faculties and students; adds/removes faculty Gmail IDs; toggles faculty access **Enabled / Disabled** live; adds, bulk-imports (CSV), assigns, or reassigns students to specific faculties; inspects unassigned students; views all rotating 6-digit TOTP exit PINs; triggers remote exit and reviews violation screenshots across the entire fleet.
  2. **Faculty (Scoped & Isolated):** Sees and controls **only** students assigned to them (e.g., Faculty 1 sees only their 10 students; Faculty 2 sees only their 10 students; zero cross-faculty access). **Cannot** add, delete, or reassign students. If toggled **Disabled** by Super Admin, immediately sees an **"Access Disabled by Administrator"** gate.

---

## 2. Design System Tokens

### 2.1 Typography (`Plus Jakarta Sans` + `JetBrains Mono`)
- **Primary UI & Headings:** `Plus Jakarta Sans` (`400 / 500 / 600 / 700`) for page titles, navigation, student names, and controls.
- **Technical Telemetry & PINs:** `JetBrains Mono` (`400 / 500 / 600` with `font-variant-numeric: tabular-nums`) for computer names, Windows accounts, Gmail IDs, active durations, incident IDs, and 6-digit rotating Exit PINs.

### 2.2 Dual-Theme Color System & Tactile Shadows

#### Dark Theme (Default — Klyro Obsidian & Cobalt)
- `--bg-canvas`: `#090B10` (main column background)
- `--bg-sidebar`: `#0E1117` (sidebar surface)
- `--bg-row-hover`: `#131822` (table row hover)
- `--bg-raised`: `#131720` (cards, modals, drawers)
- `--bg-nav-active`: `#1A202D` (active sidebar nav pill + inset top edge highlight)
- `--bg-field`: `#161B26` (inputs on sidebar)
- `--bg-field-canvas`: `#131720` (inputs/secondary buttons on canvas)
- `--bg-primary`: `#0066FF` (reserved strictly for primary CTAs & active tab underline)
- `--text-primary`: `#F3F5F8`, `--text-secondary`: `#98A2B3`, `--text-tertiary`: `#667085`
- `--border-default`: `rgba(255,255,255,0.07)`, `--border-strong`: `rgba(255,255,255,0.13)`

#### Light Theme (Warm Alabaster & Ink — Strictly Zero Bluish Tint)
Soft warm-stone off-white hierarchy (never glaring `#FFFFFF` everywhere, zero blue cast):
- `--bg-canvas`: `#F5F5F3`
- `--bg-sidebar`: `#ECECE9`
- `--bg-row-hover`: `#F0F0ED`
- `--bg-raised`: `#FAFAF8`
- `--bg-nav-active`: `#FAFAF8`
- `--bg-field`: `#E2E2DE`, `--bg-field-canvas`: `#EBEBE7`
- `--bg-primary`: `#141413` (near-black ink primary CTA, hover `#272724`)
- `--text-primary`: `#141413`, `--text-secondary`: `#52524E`, `--text-tertiary`: `#82827C`
- `--border-default`: `#E0E0DB`, `--border-strong`: `#CFCFC8`

### 2.3 Logo Treatment
Render `/klyro-logo.png` cleanly **with no wrapper box, no border, and no background fill** on both the centered Google login card and the sidebar brand header.

### 2.3 Radius, Elevation & Motion
- **Radius:** checkbox `5px`, chip `6px`, pill `7px`, control `10px`, brand logo container `14px`.
- **Elevation:** Raised active nav pill + Floating overlays (`--shadow-raised`, `--shadow-floating`).
- **Motion:** `transition: background-color 120ms ease-out, color 120ms ease-out, transform 160ms cubic-bezier(0.23, 1, 0.32, 1)`. Buttons press with `active:scale-[0.97]`. Honor `prefers-reduced-motion`.

### 2.4 Iconography
All UI icons are **hand-authored inline SVGs** (`16×16`, `viewBox="0 0 24 24"`, `stroke="currentColor"`, `strokeWidth="1.5"`, `strokeLinecap="round"`, `strokeLinejoin="round"`). Zero icon fonts, zero icon CDNs, zero emojis.

---

## 3. Exact Screen Layout & Klyro Sections

Root horizontal flex: **280px fixed sidebar** + **`flex-1 min-w-0` main column** (`1160px` at `1440px` viewport). Horizontal page padding is `18px` in both regions.

Main is a zero-gap vertical stack with exact section heights and bottom hairlines:
1. **Header (`67px`, bottom hairline):** Page title + filling spacer + utility icon buttons (`Theme Toggle`, `Help/Rules Info`, `Notifications`) + primary CTA button (`Exit All` / `Add Faculty` / `Assign Student` / `Export CSV`).
2. **KPI Strip (`112px`, bottom hairline):** Four `290×111` cards (dividers on cards 2–4), each with label, `.text-kpi-value` metric, trend/status chip, and unique gradient SVG sparkline (`g1`–`g4`):
   - `Signed-In Students` · `Active Sessions` · `Avg Active Time` · `Open Alerts`
3. **Tabs (`55px`, bottom hairline):** Horizontal filter strip with active count chip and `2px` bottom indicator:
   - `All` · `Active` · `Restricted` · `Offline` · `Duplicate` · `Unassigned` *(Super Admin only)*
4. **Toolbar (`93px`, no hairline):**
   - Left: `283×38` search input + filter, sort, and column-density icon buttons.
   - Right: List / Grid view toggle + secondary actions (`Import CSV` for Super Admin, `Export CSV`) + primary action (`Assign Student` for Super Admin / `Broadcast` for Faculty).
5. **10-Column Fixed Table (`<colgroup>` verbatim geometry):**
   - Header `33px`, body rows `61.5px`, `table-layout: fixed`, padding folded into col 1 (`66px`, `pl: 19px`) and col 10 (`34px`, `pr: 18px`), leaving Col 4 (`Gmail`) fluid (`212px` at `1440px`):
     1. `Select` (`66px`) — Checkbox (indeterminate header + row selection)
     2. `Student` (`155px`) — Full Name + duplicate indicator
     3. `System / User` (`149px`) — Computer Name + Windows Account
     4. `Gmail` (fluid) — Student Google Email
     5. `Status` (`130px`) — `ACTIVE` / `RESTRICTED` / `OFFLINE` / `EXITED`
     6. `Faculty` (`120px`) — Assigned Faculty Name
     7. `Active Time` (`95px`) — Live `Xh Ym` duration
     8. `Exit PIN` (`74px`, `pt: 3px`) — Live 6-digit rotating TOTP chip
     9. `Signed In` (`125px`) — Session start time
     10. `Actions` (`34px`) — `dots-horizontal` menu (Inspect, Live PIN, Remote Exit)

### Klyro Sidebar Navigation (Unnecessary CRM Screens Removed)
- **Brand Block (`244×48`):** Official Klyro circular logo + **"Klyro"** + **"Super Admin"** / **"Faculty Portal"** + role/workspace selector chevron.
- **Sidebar Search (`244×38`):** `Search` input with `/` keyboard chip.
- **Nav List (38px height, 4px gap):**
  - `Live Sessions` (active default)
  - `Security Alerts` (live count chip)
  - `Faculty Access` *(Super Admin only — add faculty Gmail IDs + instant Enable/Disable toggle)*
  - `Student Roster` *(Super Admin only — assign/move students + CSV import)*
  - `Audit Logs` (exit & action history + CSV export)
  - `Settings` (theme, TOTP rotation policy, sign out)
- **Bottom User Block:** Initials avatar + green `#07B93B` online dot + User Name + Gmail ID.

---

## 4. Responsive Rules (4 Exact Bands)

- **`≥1280px`:** Exact 280px sidebar + 1160px+ main stack.
- **`1024–1279px`:** Sidebar `280px`; `.table-scroll-container { overflow-x: auto }` with `.table-min-width { min-width: 1160px }`; toolbar icon gaps tightened to `20px`; tabs and KPI strip scroll horizontally with hidden scrollbars.
- **`768–1023px`:** Sidebar collapses to `72px` centered icon rail (`!important` override on `#sidebar.sidebar-collapsed`), preserving active pill styling.
- **`<768px`:** Off-canvas slide-in sidebar (`left: -280px` → `0`, Escape & backdrop close) triggered by header hamburger button; Select & Student columns sticky-left (`left: 0` and `left: 66px`) with solid opaque row background.
