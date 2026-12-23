# RDPlex UI and UX design

> Design review and direction · reviewed 12 December 2026 against RDCM 1.5.3 · backlog IDs refer to the [Feature backlog](FEATURE-BACKLOG.md); the technical basis is in [TD-09](TECHNICAL-DECISIONS.md#td-09-visual-foundation-and-airspace)

## Method

Reviewed: every window and dialog in the repository (`MainWindow.xaml`, `SessionView.xaml`, `ProfileDialog.xaml`, `CommandPalette.xaml`, `QuickConnectDialog.xaml`, `ProfileReviewDialog.xaml`, `WorkspaceBackupDialog.xaml`, `ChoiceDialog.cs`, the saved-view, tag, template, filter, security and shortcut dialogs), the shared styles in `Themes/Controls.xaml` and `Themes/Colors.xaml`, the palettes in `ThemeManager.cs`, and the screenshots in `docs/screenshots/` (which show the 1.0-era layout). Contrast ratios were calculated with the WCAG 2.2 relative-luminance formula. Usage and known limitations are in [ACCESSIBILITY.md](ACCESSIBILITY.md) and aren't repeated here.

## Design constraints

1. **Airspace.** The remote desktop is a native HWND. WPF can't draw over it, so nothing may overlay a connected session; the rules are in [TD-09](TECHNICAL-DECISIONS.md#td-09-visual-foundation-and-airspace). This also rules out an overlay drawer for narrow windows: the sidebar must push the session aside, never cover it.
2. **Per-monitor DPI.** Everything must render natively at 100–250% and when moving between monitors. Only vector shapes and font glyphs; no bitmaps in chrome.
3. **High Contrast wins.** In a contrast theme every colour comes from `SystemColors`; environment colours fall back to text labels.
4. **Keys typed in a session belong to the remote computer.** RDPlex shortcuts never fire from the session surface, so every action needs a visible control or a palette entry as well as a shortcut.
5. **In-box assets only.** Segoe UI (Segoe UI Variable on Windows 11) and Segoe Fluent Icons (Segoe MDL2 Assets on Windows 10).
6. **One maintainer.** Changes go through shared styles and tokens, never one-off values.

## Current design system

RDPlex already has a sound base: semantic colour tokens (`WindowBackground`, `PanelBackground`, `SelectedBackground`, `AccentBrush`, `WarningBrush` and so on) for Dark, Light and High Contrast; a type scale (Caption 12, Body 13, Subtitle 16, Title 20); control corners of 4 and overlay corners of 6; a visible 2 px focus ring; and consistent dialog anatomy (Title heading, caption description, footer band with right-aligned buttons, primary first). Its weaknesses are the absence of spacing and size tokens, a few inconsistent values, and some contrast gaps.

**Measured contrast (WCAG 2.2):**

| Pair | Dark | Light | Requirement | Result |
|---|---|---|---|---|
| Primary text on window | 14.42 | 16.88 | 4.5 | Pass |
| Tertiary text on panel | 5.14 | 4.88 | 4.5 | Pass |
| Text on primary (accent) button | 5.07 | 6.31 | 4.5 | Pass |
| Text on selected row | 9.49 | 13.38 | 4.5 | Pass |
| **Resting input border on window** (`BorderBrush` #3D4046 / #C9CDD3) | **1.66** | **1.60** | 3.0 (WCAG 1.4.11) | **Fail** |
| Hover border (`StrongBorderBrush` #5A5E66 / #9DA2AA) on window | 2.65 | 2.57 | 3.0 | **Fail** (hover only) |

Text inputs and combo boxes therefore rely on a background difference of about 1.3:1 to be recognised at rest. The fix is the input stroke token in the [recommended design system](#recommended-design-system) (C6).

## Screen-by-screen evaluation

| Surface | What works | Problems | Proposals |
|---|---|---|---|
| **Main window** | Clear regions: command bar, sidebar, workspace, status bar; resizable and collapsible sidebar | No single primary action; maintenance commands carry as much weight as daily ones | C2, C7 |
| **Command bar** | Labels collapse to icons when narrow; Go to… shows its keycaps | Ten items. Import, Export, Restore profiles and Back up workspace take about 40% of the bar, and 1.5.3 had to relabel two of them. The **Appearance** setting sits among commands | C2, C5 |
| **Navigation sidebar** | Count ("3 of 8") when filtered; fast All / Favourites / Recent segment | Three navigation mechanisms at one level (segment, **Filters…** dialog, **Saved views…** dialog); saved views are two clicks away; the density toggle's icon doesn't explain itself | C7, A16 |
| **Connection list** | Two-line rows (name, then host · user), group headers with counts, favourite star, session state dot, 3 px selection indicator; virtualised; compact single-line mode | One selection only; the same monitor glyph on every row carries no information; no environment cue; no match highlighting; muted group headers | A3, A15, A19, C6 |
| **Empty states** | "No open sessions" lists recents and key shortcuts; the Favourites empty state explains how to add one | First run offers only **New connection**: no import, no Quick Connect, no reassurance about passwords | C1 |
| **Session tabs** | State dot, close button, middle-click close, Ctrl+Tab, Ctrl+1…9 | A single scrolling row with no overflow list; no reordering; no environment cue | B19, B12, A15 |
| **Session toolbar** | Live status with pixel size, **Identity** indicator, "Profile changed · reconnect to apply" chip, collapses to icons | No full screen; **Release keyboard** is icon-only; rarely changed resolution and scale pickers take permanent space and reset in every new tab | B1, B2, B4 |
| **Loading and failure panel** | Classified reason with a next step; **Try again**, **Close tab**, redacted **Copy details**; reconnect attempt counts | No evidence of what failed (name or port); no **Edit…**; no "reconnect when available"; an indeterminate bar with no elapsed time | B5, B6 |
| **Go to… (command palette)** | A separate window, so it works above sessions; `>` for commands; Sessions mode with counts and state filter; live result count; footer hints | Subtitles truncate (the domain and user crowd out the group); no actions for the selected item; no match highlighting | C8, A19 |
| **Quick Connect** | Minimal; says "Windows handles sign-in"; IPv6 example; inline error | No way to keep a useful private session as a profile | A22 |
| **Connection editor** | Labels with access keys; "RDPlex never stores passwords"; **Save** and **Save and connect**; group suggestions; Tags and Local resources expanders; unsaved-changes prompt | Template controls sit above Name; Notes accept one line; no duplicate warning; the form will grow with display, environment and sign-in options | C3, A14, A2 |
| **Settings** | — | There is no settings surface: appearance is in the command bar, density in the sidebar, and other choices are implicit | C5 |
| **Import and export** | File picker, then a review dialog listing Action, Profile and Reason with a live summary; Apply disabled until there is something to apply | JSON only; no filter by action for a 1,000-row import; no comparison for duplicates | A1a, A2 |
| **Backup and recovery** | Backup dialog states what's included and excluded, makes notes opt-in with a warning, warns about plaintext and offers a passphrase; Restore uses the same review dialog with a recovery-point picker | Both live on the main bar; recovery is the only undo | C2, A20 |
| **Confirmations** (`ChoiceDialog`) | Icon by kind, message, optional **Show details**, primary first, default focus | Heading uses Subtitle 16 while other dialogs use Title 20; button widths vary (72–137 px across dialogs) | C9 |
| **Management dialogs** (saved views, tags, templates) | Lists with names and summaries; live status text | Up to five actions plus Done crowd the footer of the Saved views dialog | C9 |
| **Context menus** | Separate HWNDs, so they appear above sessions; the tab menu shows icons and shortcuts | Order differs from the palette's categories | C9 |
| **Status bar** | Session summary; the persistent "RDPlex never stores passwords" promise; background session failures announced | Messages vanish with no action attached; the session summary isn't clickable | C7, A20 |

## Cross-cutting evaluation

| Topic | Finding | Recommendation |
|---|---|---|
| Visual hierarchy | Every command has equal weight; accent is used for selection, focus and primary buttons alike | One accent-filled action per surface (Connect in the bar, the primary button in dialogs); stronger group headers; metadata in secondary text |
| Typography | Segoe UI at 12, 13, 16 and 20; no display size for welcome or empty states | Ramp of six named styles; Segoe UI Variable where available |
| Spacing and alignment | Values chosen per control (dialog margins 24/20, list padding 10/6/8/6, footers 24/14 or 24/12) | A 4 px spacing scale and named sizes |
| Information density | Standard rows show about 12 connections in a 790 px-high window; compact rows about twice as many | Keep both; standard 44 px, compact 28 px; standard as default, compact remembered |
| Colour system | Semantic tokens; fixed brand accent; no environment colours; resting input borders below 3:1 | Add input-stroke and environment tokens; colour never the only signal |
| Light and dark themes | Both complete, with a matching title bar | Keep; fix the input stroke in both |
| Icons | Consistent Segoe Fluent glyphs; one generic glyph on every row | Glyphs only where they carry meaning (state, favourite, environment, action) |
| Hover and selection | Distinct hover and selected fills, with a selection indicator | Keep; hover must never look like selection; focus ring stays separate |
| Keyboard | Command registry, F1 reference, palette, Ctrl+Tab, Ctrl+1…9 | Add focus release from sessions (B4), full screen, Ctrl+, for Settings, Ctrl+Z undo, Ctrl+Shift+T reopen |
| Discoverability | Keycaps on the empty workspace and in the palette | Data menu, Settings and context-aware palette expose what is currently hidden in dialogs |
| Accessibility | Automation names and help text, live regions, heading levels in dialogs | Record a Narrator pass (C4); make every row's name include its state and environment |
| High Contrast | System colours throughout | Environment shown as text in contrast themes; verify every new surface |
| High DPI and multi-monitor | PerMonitorV2, tested on mixed scales | Keep; vectors and glyphs only; recheck every new window on both monitors |
| Responsive layout | Command bar and session toolbar collapse labels; sidebar collapses | Push layout only (airspace); below about 900 px the sidebar collapses to its toggle |
| Focus management | Dialogs focus their default button; Ctrl+F jumps to search | Written rules: focus returns to the invoking control after a dialog, and to the list after the last tab closes |
| Error messages | The failure panel is classified and actionable; other errors are generic dialogs | Every message says what happened, why, and what to do, with **Copy details** where useful |
| Progressive disclosure | Expanders in the editor, **Show details** in confirmations | Sectioned editor (C3) and Data menu (C2) |
| Consistency | Dialog anatomy mostly shared | One dialog template: Title 20, 24 px margins, footer 24/14, button minimum width 96, unique access keys (C9) |
| Animation | One progress animation and popup fades; no reduced-motion check | Honour the Windows animation setting; transitions of 150 ms or less; nothing animates over a session (C10) |

## Design directions

Three distinct directions were evaluated against the same jobs: find and connect, work in sessions, recover from failure, organise hundreds of profiles.

### Direction A — Quiet Native

**Philosophy.** Look and behave like a first-party Windows 11 tool. Neutral surfaces, one accent for actions, and colour reserved for meaning: state, environment, errors. Connections and sessions are the content; chrome recedes.

**Layout and navigation.** The current four regions, refined. The command bar holds daily actions plus a **Data** menu. The sidebar gains sections (All, Favourites, Recent, pinned Views) above the grouped list. The tab strip gains an overflow list. The status bar carries messages with an attached action (Undo, Show).

**Palette** (existing tokens kept unless marked *new*):

| Role | Light | Dark |
|---|---|---|
| Window | #FFFFFF | #1A1B1E |
| Panel, header, footer | #F3F4F6 | #222327 |
| Session backdrop | #E6E7EA | #141517 |
| Control | #FFFFFF | #2B2D31 |
| Border (decorative) | #C9CDD3 | #3D4046 |
| *New:* input stroke | #80868F (3.33:1 on panel) | #7A808A (3.47:1 on control) |
| Text primary / secondary / tertiary | #1B1D21 / #555B65 / #656B75 | #E9EBEE / #AEB3BB / #8E949D |
| Accent / accent text | #005FB8 / #004E99 | #5AA2FF / #8CC0FF |
| Primary button fill (white text) | #005FB8 | #2E6BD1 |
| Selection | #DAE6F7 | #2D3B50 |
| Success / warning / error | #0E7A3E / #985A00 / #C42B1C | #4CC38A / #E5AE4A / #F07A74 |
| *New:* Production / Staging / Test / Development | #C42B1C / #985A00 / #00727F / #0E7A3E | #F07A74 / #E5AE4A / #5CC8D6 / #4CC38A |

Environment colours reach at least 4.9:1 against the panel in both themes. Badge text is white on the light fills (at least 5.4:1) and #1A1B1E on the dark fills (at least 6.3:1).

**Typography.** "Segoe UI Variable Text, Segoe UI" for text and "Segoe UI Variable Display, Segoe UI" at 20 px and above. Caption 12, Body 13, Body Strong 13 SemiBold, Subtitle 16 SemiBold, Title 20 SemiBold, Display 28 SemiBold (first run only).

**Spacing and sizing.** 4 px base: 4, 8, 12, 16, 24, 32. Controls 32 px (compact 28), command bar 44, tabs 36, status bar 28, list rows 44 (standard) or 28 (compact). Corners 4 on controls, 8 on dialogs and popups.

**Components.** Accent-filled primary buttons; neutral standard buttons; subtle buttons in toolbars; inputs with a 1 px stroke that turns into a 2 px accent line on focus; rows with a 3 px left stripe in the environment colour and the existing selection indicator; tabs with a state dot, the name, and an environment badge; dialogs using the existing footer band.

```
┌ RDPlex ───────────────────────────────────────────────────────────── ─ □ × ┐
│ ☰  + New   ▶ Connect   ✎ Edit   ⋯   Data ▾              ⌕ Go to…  Ctrl⇧P  ⚙ │
├──────────────────────────┬─────────────────────────────────────────────────┤
│ ⌕ Search connections     │ ● Web 01 PROD ×  ● DB 01 PROD ×  ○ Build 01 × ▾12│
│ All                1,024 ├─────────────────────────────────────────────────┤
│ ★ Favourites          12 │ ● Connected · 2560 × 1440   PROD   ⛶ Full screen ⋯│
│ ⟲ Recent              10 │┌───────────────────────────────────────────────┐│
│ VIEWS                    ││                                               ││
│   Prod SQL            24 ││         remote desktop (native window)        ││
│   Lab                  9 ││                                               ││
│ ▾ Production         412 ││                                               ││
│ ▌Web Server 01    PROD ★●││                                               ││
│ ▌web-01.example.com      ││                                               ││
│ ▸ Staging            130 │└───────────────────────────────────────────────┘│
├──────────────────────────┴─────────────────────────────────────────────────┤
│ Moved 30 connections to Production · Undo        3 sessions · 1 failed  🔒 │
└────────────────────────────────────────────────────────────────────────────┘
```

**Advantages.** Lowest migration cost, because tokens and styles already exist. Familiar to every Windows user, and safest for High Contrast and Narrator. Calm enough for an eight-hour workday.

**Disadvantages.** Less distinctive in screenshots; quality has to show through precision rather than novelty.

**Feasibility with native WPF:** high. Resource dictionaries and existing templates; no new controls. **Maintenance:** low. Tokens reduce one-off values.

### Direction B — Operator Console

**Philosophy.** An instrument panel for large inventories. Dark-first, dense, tabular, with every fact visible and keyboard-driven.

**Layout and navigation.** A 48 px icon rail switches between two modes. **Inventory** is a sortable table (Name, Host, User, Environment, Last attempt) with an inspector pane. **Sessions** gives the tab strip and sessions the full width. A single top box filters and quick-connects.

**Palette:**

| Role | Light | Dark |
|---|---|---|
| Window / panel / raised | #F7F8FA / #FFFFFF / #FFFFFF | #0F1115 / #161A20 / #1D222A |
| Border / input stroke | #D5DAE1 / #7A8594 | #2A313B / #6B7685 |
| Text primary / secondary | #14181F / #4B5563 | #D8DEE6 / #9AA4B2 |
| Accent (dark text on it in dark mode) | #00727A | #3FC1C9 |
| Selection | #D6F0F1 | #1E3A3F |
| Production / Staging / Test / Development | #C4314B / #8A5A00 / #0B63B6 / #1B7F4A | #FF6B5E / #F2B84B / #6CB4FF / #57D18C |

Text reaches at least 7:1; inputs at least 3.47:1; environment colours at least 5:1.

**Typography.** Segoe UI 12–13 for chrome; Consolas 12.5 (in-box) for hosts, ports and users.

**Spacing and sizing.** 4 px base, 28 px rows and controls, 2 px corners.

**Components.** Resizable column headers with sort; inline badges; an inspector with Connect and Edit; a status column with text such as "failed 14:02".

```
┌ RDPlex ───────────────────────────────────────────────────────────── ─ □ × ┐
│ ▣ │ ⌕ filter or quick connect…                       3 open · 1 failed   ⚙ │
│ ★ ├────────────────────────────────────────────────────────┬───────────────┤
│ ⟲ │ NAME          HOST                 USER       ENV  LAST│ Web Server 01 │
│ ⧉ │ ● Web 01      web-01.example.com   EX\admin   PROD 2 m │ PROD · 3389   │
│   │   Web 02      web-02.example.com   EX\admin   PROD 3 d │ EX\admin      │
│   │ ✕ DB 01       db-01.example.com    EX\dba     PROD fail│ [Connect]     │
│   │   Stg Web     stg-web.example.com  EX\admin   STG  1 w │ [Edit]        │
└───┴────────────────────────────────────────────────────────┴───────────────┘
```

**Advantages.** The highest density, which suits 500–1,000 servers. Distinctive screenshots. Strong fit for power users.

**Disadvantages.** Two modes add a concept. A table plus inspector competes with sessions for width. Density hurts low-vision and touch use. Dark-first risks a neglected light theme. Column widths and sort orders become persisted settings.

**Feasibility with native WPF:** medium. `ListView` with `GridView` virtualises and is accessible, but grouping plus virtualisation and column persistence need care. **Maintenance:** medium to high.

### Direction C — Studio

**Philosophy.** Friendly and spacious, centred on a home page of cards: favourites, recents, environments. Light-first and generous with type.

**Layout and navigation.** Top navigation (Home, Connections, Sessions). Home shows card rows; Connections is a card grid with filter chips; sessions open in tabs under Sessions.

**Palette:**

| Role | Light | Dark |
|---|---|---|
| Window / card | #FAFAFB / #FFFFFF | #18181B / #222226 |
| Card border / input stroke | #D8DCE2 / #8C929C | #33333A / #80808A |
| Text primary / secondary | #1F2328 / #57606A | #ECEDEF / #A1A1AA |
| Accent (dark text on it in dark mode) | #5B4BD1 | #A89CFF |
| Selection | #ECE9FB | #2E2A4A |

**Typography.** Segoe UI Variable Display 28 for page titles, Body 14, Subtitle 18.

**Spacing and sizing.** 8 px base; cards 16 px padding, 12 px corners; 40 px controls.

**Components.** Cards with a large icon, name, environment chip and Connect button; filter chips; a hero empty state.

```
┌ RDPlex ───────────────────────────────────────────────────── ─ □ × ┐
│   Home     Connections     Sessions (3)            ⌕ Search    ⚙   │
├────────────────────────────────────────────────────────────────────┤
│  Favourites                                                        │
│  ┌──────────────┐ ┌──────────────┐ ┌──────────────┐                │
│  │ 🖥 Web 01     │ │ 🖥 DB 01      │ │ 🖥 Build 01   │                │
│  │ PROD         │ │ PROD         │ │ DEV          │                │
│  │ [ Connect ]  │ │ [ Connect ]  │ │ [ Connect ]  │                │
│  └──────────────┘ └──────────────┘ └──────────────┘                │
│  Recent                                                            │
└────────────────────────────────────────────────────────────────────┘
```

**Advantages.** Impressive screenshots; approachable for new users.

**Disadvantages.** About a third of Direction A's density, and cards are slow to scan at 500 or more. The home page is close to the rejected sessions dashboard (X1). More motion and imagery to maintain. WPF's `WrapPanel` doesn't virtualise, so a large card grid needs a custom virtualising panel.

**Feasibility with native WPF:** medium to low. **Maintenance:** high.

### Comparison and recommendation

| Criterion | A Quiet Native | B Operator Console | C Studio |
|---|---|---|---|
| Daily use at 1,000 connections | ●●●● | ●●●●● | ●● |
| Learnability | ●●●●● | ●●● | ●●●●● |
| Screenshot impact | ●●● | ●●●● | ●●●●● |
| Accessibility risk (more dots = lower risk) | ●●●●● | ●●● | ●●● |
| Implementation cost (more dots = cheaper) | ●●●●● | ●● | ●● |
| Maintenance (more dots = cheaper) | ●●●●● | ●●● | ●● |
| Fit with Windows and existing code | ●●●●● | ●●● | ●● |

**Recommended: Direction A, Quiet Native**, with three borrowings:
- From **B**, the density discipline: a compact mode that behaves like a table, environment stripes, and the last-attempt text (A5) on rows.
- From **C**, a welcoming first-run composition (Display type, two clear actions) and nothing else.
- From both, a status bar that carries actions.

Why A: it serves the daily job at every inventory size, keeps the accessibility and High Contrast strengths RDPlex already has, builds on the token system in `Themes/`, and fits a single maintainer. Its polish comes from consistency, contrast and precise spacing, which reviewers notice in a portfolio piece because those are hard to fake.

## Recommended design system

Implemented in `Themes/Colors.xaml`, `Themes/Controls.xaml` and `ThemeManager.cs` (C6). Names follow the existing token style.

| Token group | Values |
|---|---|
| Colour roles | The Direction A palette above, plus `InputStrokeBrush`, `Environment{Production,Staging,Test,Development}Brush` and matching `…TextBrush` for badge text. High Contrast maps every role to `SystemColors`; environment badges use `WindowText` on `Window` with a 1 px border |
| Type ramp | `CaptionText` 12; `BodyText` 13; `BodyStrongText` 13 SemiBold; `SubtitleText` 16 SemiBold; `TitleText` 20 SemiBold; `DisplayText` 28 SemiBold |
| Spacing | `Space1`–`Space6` = 4, 8, 12, 16, 24, 32 |
| Sizes | `ControlHeight` 32, `ControlHeightCompact` 28, `CommandBarHeight` 44, `TabHeight` 36, `StatusBarHeight` 28, `RowHeight` 44, `RowHeightCompact` 28, `DialogMinButtonWidth` 96 |
| Corners | `ControlCornerRadius` 4; `OverlayCornerRadius` 8 (from 6) |
| Elevation | 1 px borders; no drop shadows outside popups |
| Focus | 2 px ring using `FocusStrokeBrush`; inset ring inside lists |
| Motion | Durations 0, 83 and 150 ms; all zero when Windows animation effects are off |
| Icons | Segoe Fluent Icons, 16 px in lists and 14 px in buttons; one glyph per concept |

**Environment display rules (A15).** The badge always shows text (PROD, STAGE, TEST, DEV). Rows add a 3 px stripe; tabs show the badge after the name; the session toolbar shows the badge, and Production adds a 2 px top border in the environment colour. Colour is never the only cue, and contrast themes show the text only.

## Proposed layouts and workflows

### W1 — A returning user finds a server and recovers after a failure

**Today:** Ctrl+Shift+P, type `db prod`, Enter, password. The server is rebooting, so the tab shows a failure. The user clicks **Try again** every minute and types the password each time. If the tab is closed, nothing records the failure.

**Proposed (B5, B6, A5):**

```
┌ DB 01 · PROD ──────────────────────────────────────────────────────┐
│ ⚠ Couldn't reach db-01.example.com                                 │
│   Name resolves to 10.0.4.21 · port 3389 isn't answering           │
│   The computer may be restarting, or a firewall is blocking it.    │
│                                                                    │
│ [ Reconnect when available ]  [ Try again ]  [ Edit… ]  [ Close ]  │
│ Copy details                                                       │
└────────────────────────────────────────────────────────────────────┘
          ↓ Reconnect when available
│ ⟳ Waiting for db-01 · checked 4 times · 0:38          [ Cancel ]   │
```

1. Find and open the server as today (3 actions).
2. The panel shows what was checked and a likely cause.
3. **Reconnect when available** checks the port every few seconds and connects when it answers. The attempt count and elapsed time are announced politely to screen readers.
4. A wrong host name? **Edit…** opens the editor; **Save and connect** retries in the same tab.
5. If the tab is closed, the row shows "Last attempt failed · 14:02".

**Result:** recovering from a reboot takes one action instead of one per attempt.

### W2 — First run and moving in from mstsc (C1, A1a, A2)

```
┌──────────────────────────────────────────────────────────────┐
│                     Welcome to RDPlex                        │
│   Bring your saved connections over, or add the first one.   │
│                                                              │
│      [ Import .rdp or RDPlex files… ]    [ New connection ]  │
│                Quick Connect   Ctrl+Shift+N                  │
│                                                              │
│   🔒 RDPlex never imports, stores or sees passwords.         │
└──────────────────────────────────────────────────────────────┘
```

1. **Import** opens a multi-select file picker (`.rdp`, `.json`); files can also be dropped on the window.
2. The review dialog lists every row with a filter (All · Add · Skip · Needs attention) and a target group:

```
┌ Review import ── 48 files ───────────────────────────────────────────┐
│ Add 41 · Skip 5 · Needs attention 2        Show [All ▾]  Group [Lab▾]│
├──────────────────────────────────────────────────────────────────────┤
│ Add    Web 03        web-03.example.com                              │
│ Skip   DB 01         Already saved as "Database Server"   ▸ Compare  │
│          Port        3389            3389                            │
│          Username    EX\dba          EX\admin        ← differs       │
│          Tags, favourite and local resources stay unchanged          │
│ Skip   App GW        Uses an RD Gateway, which RDPlex can't apply    │
│ ☐ Apply these files' restrictions as Block (clipboard: 3, drives: 1) │
├──────────────────────────────────────────────────────────────────────┤
│ Not imported: passwords (never) · display settings (12 files)        │
│                                        [ Add 41 connections ] [Cancel]│
└──────────────────────────────────────────────────────────────────────┘
```

3. **Add 41 connections** saves a recovery point, then the profiles. The status bar says "Imported 41 connections into Lab · Undo".

### W3 — Full screen and back (B1, B4)

1. **⛶ Full screen** in the session toolbar, the tab menu or Go to… (only while connected; otherwise disabled with the reason in its tooltip).
2. The session fills the monitor RDPlex is on, or every monitor when the connection's **Full screen on** preference is **All monitors**. All monitors moves the session into RDPlex's own borderless window across the monitors, with no Minimize button on the connection bar. If the remote computer gives fewer monitors, the window covers the one it gave, or RDPlex's. The control's connection bar shows the profile name. Windows key combinations go to the remote computer unless the connection's **Windows key combinations** preference is **This PC**.
3. Ctrl+Alt+Break, or **Restore** on the connection bar, returns to the same tab without reconnecting. The session fits the tab after one display update.
4. In windowed mode, Ctrl+Alt+Left moves focus to the connection list and Ctrl+Alt+Right to the tab strip, once that is turned on in Settings (from 2.8; see C12 in the backlog).

### W4 — Re-organise 30 servers and undo (A3, A17, A20)

1. Ctrl-click or Shift-click 30 rows; the sidebar header reads "30 selected".
2. **Move to group…** (or drag onto the "Production" header) shows a picker.
3. The review dialog lists the 30 changes; **Apply** saves a recovery point.
4. The status bar says "Moved 30 connections to Production · Undo". Ctrl+Z reverts while nothing else has changed.

### W5 — Production safeguard (A15)

```
┌ Connect to Production? ──────────────────────────────────────┐
│ ⚠  Web Server 01 (web-01.example.com) is labelled PROD.      │
│    You can turn this confirmation off in Settings.           │
│                                         [ Connect ] [Cancel] │
└──────────────────────────────────────────────────────────────┘
```

The tab and toolbar keep the PROD badge for the whole session, so the label stays visible even though nothing can overlay the session itself.

### W6 — Many open sessions (B19, B12)

The **▾ 12** button at the end of the tab strip opens a popup (its own window, so it appears above sessions) listing every open session with its state and environment, filtered by typing. Ctrl+Shift+Page Up/Page Down moves the current tab.

### Sectioned connection editor (C3)

```
┌ Edit connection ───────────────────────────────────────────────────┐
│ ▌General         │ Name      [Web Server 01                ]       │
│  Sign-in         │ Computer  [web-01.example.com ]  Port [3389]    │
│  Display         │ ⚠ Already saved as "Web 01" · Open it           │
│  Local resources │ Group     [Production ▾]  Environment [PROD ▾]  │
│  Notes           │ Tags      [web] [iis] [+]                       │
├──────────────────┴─────────────────────────────────────────────────┤
│ Template [Production web ▾]        [Cancel] [Save] [Save and connect]│
└────────────────────────────────────────────────────────────────────┘
```

The wireframe shows the General section. The section list on the left is a navigation list (arrow keys, with headings for Narrator). Each section is short, so the form never scrolls at 100% scaling. The template picker moves to the footer, where it acts on the whole profile.

### Settings (C5)

A single dialog (Ctrl+,) with sections:
- **Appearance:** theme, list density.
- **Connections:** confirm before connecting to Production; confirm before closing an active tab.
- **Privacy and data:** diagnostic log on or off, **Open data folder**, **Open diagnostics folder**.
- **About:** version, licence, links.

The **Appearance** selector leaves the command bar.

## Interaction and copy rules

1. **Messages** say what happened, why if known, and what to do. Start with the outcome ("Couldn't reach…", "Imported 41 connections…"), never with "Error:".
2. **Buttons** are verbs naming the outcome ("Add 41 connections", "Reconnect when available"); an ellipsis marks commands that ask for more input.
3. **Prefer undo to confirmation** for reversible actions. Confirm only destructive actions that can't be undone, and Production connections.
4. **One primary action per surface**, placed first in the footer, as today.
5. **Every pointer action has a keyboard path**, and every keyboard shortcut has a visible control or palette entry.
6. **Every interactive element** has an automation name; changing status text is a polite live region; dialog titles and sections are headings; access keys are unique within a dialog.
7. **No colour-only meaning:** state, environment and errors always include text or shape.
8. **Focus is predictable:** after a dialog closes, focus returns to the control that opened it; after the last tab closes, it goes to the connection list.
9. **Nothing overlays a session** (airspace), and nothing animates when Windows animation effects are off.
