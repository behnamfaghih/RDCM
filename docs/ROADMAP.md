# RDPlex roadmap

> Release plan from 1.6 to 2.0 · reviewed 12 December 2026 · items are defined in the [Feature backlog](FEATURE-BACKLOG.md); quality gates are in the [Definition of Done](DEFINITION-OF-DONE.md)

This is a plan, not a promise. Each stage starts only when it is approved, and scope changes go through the backlog.

## Milestones at a glance

| Milestone | Theme | Mandatory | Optional | Effort (developer-days) | Starts when |
|---|---|---|---|---|---|
| **1.6** | Migration and usability | D1, A1a, A2, C1 | F12, F8 | 13–19 | S1 is in progress |
| **1.7** | Session experience | E1, B1, B4, B2, B5, B6 | D2 spike, B3, B7, B8, A5, B18 | 14–21 | 1.6 released; a real RDP host is available on both monitors |
| **1.8** | Professional UI and UX | C6, C10, C7, C2, B19, C3, A14, C9, C5, C4 | A16, A19, B12, C8 | 19–30 | 1.7 released, so the session toolbar's content is settled |
| **1.9** | Productivity | A3, A17 (Move to group), A9, A8, A15, A6, A20 | A4, A11, A17 (drag), B17, D3, A21, A22 | 19–28 | 1.8 released, with design tokens in place |
| **2.0** | Portfolio-quality release | E3, E4, E2, F4, A18, F11, F1, F2, F5 | E5, F6, F3 | 15–23 | 1.9 released |

**Total:** 80–121 developer-days for the mandatory scope, about 16–24 weeks of full-time work. Estimates include checks, documentation and review, and exclude waiting for manual test resources.

**Changes from the provisional plan, and why:**
1. **RDCMan `.rdg` import leaves 1.6** and is deferred: its files store only overrides of machine-specific defaults, and sample files gave no safely importable rows ([TD-03](TECHNICAL-DECISIONS.md#td-03-rdcman-rdg-import-deferred)).
2. **Forward-compatible data (D1) opens 1.6.** Later milestones add fields (display preferences in 1.7, environment in 1.9), so protection must ship first.
3. **The redirection-warning check (E1) opens 1.7**, because it needs the same real sessions as the full-screen tests.
4. **Environment labels (A15) move to 1.9**, because they need the 1.8 colour tokens and are a data change.
5. **The Windows sign-in spike (D2) is optional and experimental in 1.7**, behind an owner decision.
6. **The workspace check (A18) and demo mode (F11)** are 2.0's distinguishing features.

## How the roadmap is run

1. **One milestone at a time, one stage at a time.** Nothing else is in progress.
2. **The [backlog](FEATURE-BACKLOG.md) is the single source.** A stage implements only the IDs listed for it.
3. **A stage is ready** when the owner has approved it, its in-scope and out-of-scope lists are written, its acceptance criteria are measurable, and its test resources (fixtures, a real RDP host, monitors) are available.
4. **Write the failing check first** where behaviour can be tested without an RDP host. Run the full suite at the end of every stage and report the actual numbers.
5. **Preserve existing behaviour** unless the stage explicitly changes it. Intentional changes are listed in the stage scope and the release notes.
6. **Reuse the architecture.** No refactor-only stages, no speculative abstractions, no new layers before a second caller exists.
7. **Discoveries go to the backlog** as P3. Only a regression caused by the current stage is fixed inside it.
8. **Review every stage** against its acceptance criteria and the original requirement, with an independent review. At most two corrective iterations follow; after that, stop and escalate.
9. **Stop at Done.** When the acceptance criteria and the [Definition of Done](DEFINITION-OF-DONE.md) are met, the stage ends, even if more is technically possible.
10. **Release once per milestone.** Patch releases are only for regressions and security fixes.
11. **Rollback.** Every stage is one branch and one pull request, so reverting the merge reverts the stage. Stages that change data ship with a checkpoint.

## Data compatibility across milestones

The rules are in [TD-01](TECHNICAL-DECISIONS.md#rules-for-every-future-data-change). This table applies them.

| Milestone | New persisted data | What older builds do | Safeguard |
|---|---|---|---|
| 1.6 | None, apart from original files renamed to `*.newer-*` when they contain unrecognised details | 1.5.3 reads every file 1.6 writes | D1 itself; a 1.5.3-format fixture check |
| 1.7 | Optional profile members for display and keyboard preferences; last-attempt records in `settings.json` | 1.6 reports them and keeps the original file before saving; 1.5.3 and older drop them on save | Checkpoint "Before 1.7 profile changes"; release notes; MSI downgrade block |
| 1.8 | Optional settings members (pinned views) | 1.6 and 1.7 report them and keep the original file before saving | Release notes |
| 1.9 | Profile `Environment`; new template members; `Parent/Child` group paths | 1.6–1.8 protect profiles; older builds fall back to the template backup and keep the newer templates file as a separate copy, so nothing is lost but new templates are unavailable there; older builds show group paths as flat names | Checkpoints for profiles and templates; release notes |
| 2.0 | Opt-in diagnostic log files | Not read by older builds | Size cap and redaction |

---

## 1.6 — Migration and usability

| Field | Plan |
|---|---|
| **Objectives** | Protect saved data from silent loss; bring servers in from mstsc in minutes; make the first minute useful |
| **Mandatory** | D1 forward-compatible data (S1) · A1a `.rdp` import (S2) · A2 duplicates and comparison (S3) · C1 first run (S4) |
| **Optional** | F12 pull-request validation in CI · F8 supported-platforms statement |
| **Out of scope** | RDCMan `.rdg` import; mRemoteNG import; applying display, redirection or authentication settings from `.rdp` files; new profile fields; restyling; bulk editing |
| **Prerequisites** | `.rdp` fixtures saved by mstsc with fictional hosts; 1.5.3-format fixtures for every store |
| **Dependency impact** | None (System.Text.Json, System.IO) |
| **Architecture impact** | Detection routines in the existing stores (S1); a new `.rdp` parser feeding `ProfileChangePlan`; one duplicate-identity helper shared by import and editor; the review dialog gains filters and a comparison; the existing empty state becomes the welcome |
| **Data compatibility** | No new persisted members; 1.6 files load in 1.5.3 |
| **Automated tests** | The [TD-01](TECHNICAL-DECISIONS.md#verification) and [TD-02](TECHNICAL-DECISIONS.md#tests) lists; welcome-state checks (commands present, reading order, automation names) |
| **Manual validation** | Import files saved by mstsc on this PC; Narrator reads review rows and comparisons; High Contrast welcome; review dialog on both monitors |
| **Risks and rollback** | Encoding variants (fixtures from real files); false duplicates (only exact identity defaults to Skip); unclear file retention notices (test the name and location shown). Revert the stage's merge; the renamed originals remain on disk |

| Stage | Scope | Acceptance criteria | Stops when |
|---|---|---|---|
| **S1** | D1 | Every check in TD-01's verification list passes; 1.5.3-format fixtures load and save unchanged; every save that replaces a file with unrecognised details retains the original byte-for-byte as part of the replacement, verified by tests; no unknown member value appears in any message, log or export; exports, recovery points and backups unchanged; the README documents the per-store behaviour; full suite passes | The criteria are met; no migration or envelope is added |
| **S2** | A1a | The allowlist maps as in TD-02; each skipped category shows its reason; `password 51` bytes never appear in any profile, message or log; 1,000 files reach the review in 2 s or less; Cancel leaves every file byte-identical; Apply saves a recovery point first; dropping files on the window starts the same flow; review rows are keyboard-navigable and named for Narrator | The criteria are met; display and redirection mapping is not added |
| **S3** | A2 | Exact duplicates default to **Skip — already saved as "…"**; **Add as copy** creates a unique name; *Similar* rows default to Add; the comparison lists every differing allowlisted field; the editor warns with **Open it**; a JSON name-only collision with a different configuration offers **Add as copy**; nothing is ever overwritten | The criteria are met |
| **S4** | C1 | With no profiles, the workspace shows the welcome with Import, New connection and Quick Connect, in reading order and named for Narrator, correct in High Contrast and at 175%; it disappears once a profile exists; no new setting is stored | The criteria are met |

**Effort:** S1 4–6 days (in progress), S2 4–6, S3 3–4, S4 2–3.

---

## 1.7 — Session experience

| Field | Plan |
|---|---|
| **Objectives** | Comfortable full-day sessions: full screen, a keyboard way out, remembered display choices, painless recovery after failures |
| **Mandatory** | E1 readiness check (S5) · B1 full screen (S6) · B4 focus release (S7) · B2 display preferences (S8) · B5 and B6 failure recovery (S9) |
| **Optional** | D2 Windows sign-in spike (*experimental*, owner decision) · B3 monitor selection · B7 admin session and B8 Windows keys (in S8 if small) · A5 last attempt (in S9) · B6 on-request list check · B18 session duration |
| **Out of scope** | RD Gateway; Restricted Admin and Remote Credential Guard; separate windows; thumbnails; Send Ctrl+Alt+Del; container-handled full screen; background polling; any password UI |
| **Prerequisites** | S1 shipped; a reachable RDP host; both the 100% and 175% monitors; owner approval for real-session testing |
| **Dependency impact** | None: `ComImport` declarations for vtable-only interfaces, `Dns` and `TcpClient` |
| **Architecture impact** | Full-screen state per control generation in `EmbeddedRdpControl`; new events in `RdpClientEvents`; display updates suspended in full screen; a reachability helper; optional display fields on the profile ([TD-05](TECHNICAL-DECISIONS.md#td-05-full-screen-sessions), [TD-06](TECHNICAL-DECISIONS.md#td-06-keyboard-focus-release)) |
| **Data compatibility** | First new optional profile members, written only when not default; checkpoint before the first such save |
| **Automated tests** | Scripted-control checks: entering and leaving full screen without reconnecting (attempt count unchanged); events from released generations ignored; display updates suspended in full screen with one re-sync on leave; a disconnect in full screen ends in the failure panel; focus-release routing; preference round-trip and default omission; reconnect-when-available with a fake clock and probe (success, cancel, give up); reachability classification (no name, refused, timeout) |
| **Manual validation** | E1 result; full screen on both monitors; Ctrl+Alt+Break and the connection bar; Windows-key routing; focus release with Narrator; reconnect while a host restarts |
| **Risks and rollback** | The hosted control may differ from the documentation: each stage opens with a short probe, and focus release falls back to the existing toolbar button. Probes may alarm network monitoring: they run only on request, at least 5 s apart, for at most 30 minutes. Revert per stage; 1.6 protects 1.7 data |

| Stage | Scope | Acceptance criteria | Stops when |
|---|---|---|---|
| **S5** | E1 | Recorded whether Windows' redirection warning appears for RDPlex sessions with default and with blocked redirections, on the current Windows build; follow-up backlog item if action is needed | The result is recorded; code only for a P1 regression |
| **S6** | B1 | Available from the toolbar, tab menu and Go to…; disabled with a reason when not connected; leaving restores the tab without reconnecting (attempt count unchanged) and fits within one display update; opens on RDPlex's monitor at 100% and 175%; Windows keys go remote only in full screen; a dropped connection ends in the failure panel with focus in RDPlex | The criteria are met; B3 is not included |
| **S7** | B4 | Ctrl+Alt+Left and Ctrl+Alt+Right move focus to the connection list and the tab strip (or the documented mapping if the event's direction values differ); works after reconnect and control replacement; Narrator announces the target; F1 reference and ACCESSIBILITY.md updated | The criteria are met |
| **S8** | B2 (+B7, B8) | Resolution, remote scale and "start in full screen" are saved per profile and used by new tabs; default values are omitted from the file; a checkpoint precedes the first save with a new member; the 1.6 reader reports the new members; Quick Connect is unchanged | The criteria are met |
| **S9** | B5, B6 (+A5) | The failure panel shows name-resolution and port results within 5 s; **Edit…** opens the editor and **Save & connect** retries in the same tab; **Reconnect when available** probes at least 5 s apart, shows attempts and elapsed time, connects on the first open port, stops at once on Cancel, and gives up after 30 minutes with a message; no probe runs without a user action | The criteria are met |

**Effort:** S5 0.5–1 day, S6 4–6, S7 2–3, S8 3–5, S9 4–6; D2 spike 1–2 more if approved.

---

## 1.8 — Professional UI and UX

| Field | Plan |
|---|---|
| **Objectives** | One consistent, polished, accessible interface built on tokens, following [Direction A](UI-UX-DESIGN.md#direction-a--quiet-native) |
| **Mandatory** | C6 tokens and C10 motion (S10) · C7 main window, C2 command bar and B19 tab overflow (S11) · C3 editor and A14 notes (S12) · C9 dialogs and C5 Settings (S13) · C4 accessibility verification (S14) |
| **Optional** | A16 pinned views · A19 search highlighting · B12 tab reordering · C8 context-aware Go to… |
| **Out of scope** | Elements of Directions B and C; WPF Fluent `ThemeMode`; Mica; new fonts or icon sets; changing existing shortcuts |
| **Prerequisites** | 1.7 toolbar content settled; "before" screenshots captured |
| **Dependency impact** | None |
| **Architecture impact** | Tokens in `Themes/`; layout changes in `MainWindow.xaml`; `ProfileDialog` reorganised around the same validation code; a new Settings dialog; `ChoiceDialog` aligned with the dialog template |
| **Data compatibility** | Settings may gain optional members (pinned views) |
| **Automated tests** | Existing UI checks still pass; every token resolves in Light, Dark and High Contrast; input-stroke contrast calculated from the palettes is at least 3:1; every command remains in the palette with its automation name; Data menu contents; editor section navigation; Settings round-trip; zero animation durations when Windows animations are off |
| **Manual validation** | Narrator pass recorded (C4); two High Contrast themes; 100%, 125% and 175% plus mixed monitors; keyboard-only walkthroughs W1–W6 where available; before and after screenshots |
| **Risks and rollback** | Visual regressions across themes (screenshot comparison per stage); scope creep into a full redesign (fixed stage list). Revert per stage |

| Stage | Scope | Acceptance criteria | Stops when |
|---|---|---|---|
| **S10** | C6, C10 | Tokens exist in all three themes; no colour literals in XAML outside `Colors.xaml` (checked by a search in the test runner); resting input strokes at least 3:1; every dialog uses the type ramp; animations are zero when Windows animations are off; no layout change beyond stroke and size alignment | The criteria are met |
| **S11** | C7, C2, B19 (+A16, A19, B12) | The bar shows New, Connect (primary), Edit, More, Data, Go to… and Settings; Data holds Import, Export, Restore profiles and Back up workspace; every command keeps its palette entry and automation name; sidebar sections show counts; the overflow list shows every tab with its state and filters as you type; status messages can carry one action | The criteria are met |
| **S12** | C3, A14 | Sections are reachable by keyboard and announced as headings; General fits without scrolling at 100%; notes accept several lines (Enter adds a line; Ctrl+Enter still saves and connects); validation and unsaved-changes behaviour unchanged | The criteria are met |
| **S13** | C9, C5 | Every dialog follows the template (Title 20, 24 px margins, footer band, button minimum width 96, unique access keys); Settings opens with Ctrl+, and holds appearance and density; Appearance leaves the command bar; messages follow the [copy rules](UI-UX-DESIGN.md#interaction-and-copy-rules) | The criteria are met |
| **S14** | C4 | Narrator, keyboard-only and High Contrast passes recorded in ACCESSIBILITY.md with the Windows build; each defect fixed or logged with an ID | The passes are recorded |

**Effort:** S10 4–6 days, S11 5–8, S12 4–6, S13 4–6, S14 2–4.

---

## 1.9 — Productivity

| Field | Plan |
|---|---|
| **Objectives** | Make 100–1,000 connections easy to organise and act on, and prevent production mistakes |
| **Mandatory** | A3 multi-select and bulk edit (S15) · A17 Move to group and A9 nested groups (S16) · A8 templates (S17) · A15 environment labels (S18) · A6 jump list and `--connect`, A20 undo (S19) |
| **Optional** | A4 connect selected or group · A11 add several · A17 drag-and-drop · B17 reopen closed tab · D3 subset and CSV export · A21 copy address · A22 save Quick Connect |
| **Out of scope** | Live inheritance; a rule engine; per-connection colours; scripting; team sharing |
| **Prerequisites** | 1.8 tokens (environment colours); TD-01 rules for new fields |
| **Dependency impact** | None (WPF `JumpList`, `System.IO.Pipes`) |
| **Architecture impact** | Extended list selection; bulk operations through `ProfileChangePlan`; group-path parsing; template schema growth; the environment field; the single-instance channel carries `--connect` |
| **Data compatibility** | New optional profile and template members; checkpoints for profiles and templates |
| **Automated tests** | Bulk plans and recovery points; undo rules ([TD-10](TECHNICAL-DECISIONS.md#td-10-single-step-undo)); group paths, tree and `group:` search; applying templates; environment round-trip and confirmation flow; jump-list items built from favourites and recents with names only; `--connect` hand-off and unknown-ID handling |
| **Manual validation** | Multi-select by keyboard; drag-and-drop; taskbar jump list; production confirmation with Narrator; environment badges in High Contrast |
| **Risks and rollback** | Commands written for one selection: each command's multi-selection behaviour is defined (apply to all, or disabled with a reason). Jump lists reveal names on the taskbar: profile names only, with an off switch. Revert per stage; checkpoints protect data |

| Stage | Scope | Acceptance criteria | Stops when |
|---|---|---|---|
| **S15** | A3 (+A4) | Shift and Ctrl selection with mouse and keyboard; "N selected" announced; bulk edit of group, tags, username and local resources, and bulk remove, each through the review dialog with a recovery point; every command defines its multi-selection behaviour | The criteria are met |
| **S16** | A17, A9 | **Move to group…** works for one or many profiles; `Parent/Child` paths show as a tree with counts; `group:` matches a group and its children; older builds read the path as a flat name | The criteria are met; drag-and-drop only if optional time remains |
| **S17** | A8 | Templates hold username, local resources, display preferences, tags and environment; new profiles copy them; "Apply template to selected" goes through the review dialog | The criteria are met |
| **S18** | A15 | Environment saved per profile (omitted when none); shown as text and colour on rows, tabs and the toolbar; Production confirmation on by default and switchable in Settings; text only in High Contrast | The criteria are met |
| **S19** | A6, A20 (+B17, A22) | Jump list shows favourites and recents by name; `RDCM.exe --connect <id>` opens or selects the tab in the running instance and rejects unknown or malformed IDs; Ctrl+Z undoes the last profile change only while the file revision matches | The criteria are met |

**Effort:** S15 5–7 days, S16 4–6, S17 3–4, S18 3–5, S19 4–6.

---

## 2.0 — Portfolio-quality release

| Field | Plan |
|---|---|
| **Objectives** | A release that an evaluator can understand in five minutes and trust: measured performance, sound failure handling, a distinctive workspace check, safe evaluation, professional documentation |
| **Mandatory** | E3 exception handler, E4 performance check, E2 diagnostic log (S20) · F4 no-install ZIP (S21) · A18 workspace check (S22) · F11 demo mode, F1 screenshots and video (S23) · F2 README, F5 architecture document, release verification (S24) |
| **Optional** | E5 performance fixes · F6 installer spike · F3 social preview and CI badge |
| **Out of scope** | New protocols; code signing; winget; a change of installer technology |
| **Prerequisites** | 1.9 released; a reference PC defined for timing |
| **Dependency impact** | None. The ZIP uses `dotnet publish` and in-box `Compress-Archive`; F6 can only remove dependencies |
| **Architecture impact** | Exception handlers in `App.xaml.cs`; a file sink for `AppLog` with the existing redaction; a data-folder choice at startup (demo); a workspace-check module over `ProfileChangePlan` |
| **Data compatibility** | Opt-in log files under the data folder, size-capped; demo data only in a temporary folder |
| **Automated tests** | Startup and first list paint with 5,000 synthetic profiles under 2 s on the reference PC; exception handler writes a redacted log and shows a message; log rotation and redaction; demo isolation ([TD-11](TECHNICAL-DECISIONS.md#td-11-isolated-demo-mode)); workspace-check rules; the ZIP contains exactly the reviewed file list, with a published SHA-256 |
| **Manual validation** | The full release matrix: install, upgrade, downgrade refused, uninstall, ZIP run, real sessions on mixed DPI, Narrator spot check, screenshots and video |
| **Risks and rollback** | A missed performance target leads to E5, or the measured numbers are published honestly; ZIP and MSI builds share one data folder, which D1 protects. Optional items can be dropped without blocking the release |

| Stage | Scope | Acceptance criteria | Stops when |
|---|---|---|---|
| **S20** | E3, E4, E2 (+E5) | Unhandled exceptions produce a message and a redacted log entry and close cleanly; the 5,000-profile timing check runs in the suite with its threshold; the diagnostic log is off by default, capped in size, redacted, and opened from Settings | The criteria are met |
| **S21** | F4 (+F6 spike) | The release produces a ZIP of exactly the shipped files with its SHA-256; the README explains when to choose it | The criteria are met |
| **S22** | A18 | The workspace check reports duplicates, invalid values, unused tags, empty groups, views matching nothing and profiles not connected in 180 days; each finding offers a fix through the review dialog; runs in under 1 s at 5,000 profiles; makes no network calls | The criteria are met |
| **S23** | F11, F1 | `--demo` never touches real data (checked); screenshots of every main surface in Light and Dark, including a connected session; a 30–60 s video of find, connect, failure and recovery | The assets are published in `docs/screenshots/` |
| **S24** | F2, F5 | README leads with the pitch, differentiators and a quick start; `docs/ARCHITECTURE.md` explains the session lifecycle, control replacement and save path with diagrams; the release matrix passes | The release is ready for owner approval |

**Effort:** S20 3–5 days, S21 3–5 (+2–4 for F6), S22 4–6, S23 2–3, S24 3–4.

## Deferred and excluded

Deferred until a decision or evidence changes: B14 Send Ctrl+Alt+Del, B16 separate windows, D5 portable mode, F9 signing, F10 winget for the MSI (the Store version installs with winget). Excluded permanently, with reasons: [rejected list](FEATURE-BACKLOG.md#rejected-and-out-of-scope).
