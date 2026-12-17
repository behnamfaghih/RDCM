# RDCM feature backlog

> The single authoritative backlog · reviewed 12 December 2026 against RDCM 1.5.3 · see also [Product vision](PRODUCT-VISION.md), [Roadmap](ROADMAP.md), [Technical decisions](TECHNICAL-DECISIONS.md), [UI and UX design](UI-UX-DESIGN.md)

## How to read this backlog

**IDs are permanent.** A = connection management, B = sessions, C = UI, UX and accessibility, D = data and credentials, E = reliability, performance and diagnostics, F = distribution and portfolio, X = rejected or permanently out of scope. An ID is never reused. A retired item keeps its row with its final status.

| Priority | Meaning |
|---|---|
| **P1** | Mandatory in the milestone shown |
| **P2** | Optional in the milestone shown; done only if the mandatory items are finished and the stage is approved |
| **P3** | Unscheduled candidate |
| **Deferred** | Valuable, but blocked by a decision, missing evidence or test resources |
| **Rejected** | Cost or risk outweighs the value, or it breaks a [constraint](PRODUCT-VISION.md#non-negotiable-constraints) |

**Effort** for one developer, including checks and documentation: **S** = up to 2 days, **M** = 3–7 days, **L** = 2 weeks or more. **Value** and other ratings: **H**igh, **M**edium, **L**ow.

**Evidence:** *Confirmed* = verified in RDCM's code or primary documentation. *Assumption* = believed true, to be verified during the stage. *Experimental* = needs a spike with a real Remote Desktop session before any commitment.

**Intake rule.** New ideas and discoveries made during a stage are added here with the next free ID and priority P3. They never join the stage in progress ([Roadmap governance](ROADMAP.md#how-the-roadmap-is-run)).

## A. Connection management

| ID | Proposal | User problem | Value | Effort | Priority | Notes |
|---|---|---|---|---|---|---|
| A1a | **Import `.rdp` files.** Choose or drop one or more files. An allowlist (address, port, username, domain, name from the file name) goes through the existing review dialog. Files whose routing or execution RDCM can't honour are skipped with a reason. | Moving from mstsc means retyping every server | H | M | P1 · 1.6 | [TD-02](TECHNICAL-DECISIONS.md#td-02-rdp-file-import). S2 implemented on a working branch (not released): `RdpFileImport.cs`, `ProfileChangePlan.ImportRdp`, `RdpImportChecks`. Every imported profile goes to General; the batch target-group picker and the opt-in **Apply these restrictions as Block** are not built. Routing and execution rules are conservative and judge each setting on its own: a gateway host, alternate full address, load-balancing info or KDC proxy name; a gateway usage method other than 0 or 4; a non-zero `gatewaybrokeringtype`, `rdgiskdcproxy` or `use redirection server name`; and any RemoteApp (`remoteapplication*`) or shell setting, with or without `remoteapplicationmode`, each skip the file. A typeless line for one of these settings counts too. A lone CR or another control or line-separator character skips the file as ambiguous. Only a single `.json` selection takes the JSON export route; a lone `.rdg` or other file is shown as skipped in the review. G8: the gateway values were confirmed against files saved by mstsc itself on a hosted runner (`MstscGatewayFixtureChecks`, see TD-02): every choice that uses a gateway skips the file, while automatic detection (mstsc's default) and **Do not use** import. Narrator, High Contrast and DPI checks are manual and pending |
| A1b | Import RDCMan `.rdg` files | Moving from RDCMan | H | L | Deferred | Effective values depend on RDCMan defaults on the source PC ([TD-03](TECHNICAL-DECISIONS.md#td-03-rdcman-rdg-import-deferred)) |
| A2 | **Duplicate detection and comparison.** Profiles with the same host, port and username are flagged in the import review (default **Skip**, or **Add as copy**) and in the editor ("Already saved as …"), with a field-by-field comparison. | The same server saved twice; JSON import skips only by ID or name ([ProfileChangePlan.cs](../ProfileChangePlan.cs)) | H | S–M | P1 · 1.6 | Absorbs "configuration comparison". S3 implemented on a working branch (not released): `ProfileIdentity.cs` is the one identity used by `ProfileChangePlan` and `ProfileDialog`; `ProfileChangePlan.WithChoice` rebuilds a review with one row's choice and keeps the reviewed source revision; `DuplicateChecks`. In `.rdp` reviews, an exact duplicate of a saved profile or an earlier row defaults to **Skip — already saved as "…"** (or "already in this import as"), with **Add as copy with a unique name**; a *Similar* row (same computer and port, different username) defaults to **Add**, with Skip. Per TD-02, JSON import still adds a same-server profile under a new name, as 1.5.3 did, and keeps its identifier skip. A JSON name collision with the same configuration stays skip-only; one with a different configuration defaults to Skip and offers **Add as copy**. Flagged rows list each differing field (name, computer, port, username, group) as "field: saved value, imported value" and say that tags, favourites and local resources aren't changed. Values over 80 characters that match for at least their first 60 show the same excerpt from 20 characters before the first difference, plus "first difference at character N", in the row and its automation name. A Skip the reviewer chose explicitly stays Skip when another row's choice removes that row's conflict ("Skipped as you chose", with Add offered); rows never chosen follow their defaults. One **Action for the selected connection** picker under the list sets the choice. The editor warns "Already saved as "…"" for an exact duplicate, with **Open it**, which asks before discarding edits and then opens the saved profile. Nothing is overwritten or merged. Narrator, High Contrast and physical DPI checks are manual and pending |
| A3 | **Multi-select and bulk edit:** group, tags, username, local resources, remove. Goes through the review dialog and a recovery point. | Moving 30 servers takes 30 edits; the list allows one selection ([MainWindow.xaml](../MainWindow.xaml)) | H | M | P1 · 1.9 | |
| A4 | Connect to the selected profiles or a whole group, confirming above 10 new tabs | Opening the same set every morning | M | S | P2 · 1.9 | More useful once D2 removes prompts |
| A5 | Last attempt on each row: when, and the outcome | A failure leaves no trace once the tab closes | M | S | P2 · 1.7 | Stored locally in `settings.json` |
| A6 | Taskbar jump list (favourites, recents) and `RDCM.exe --connect <id>` handed to the running instance | Connecting needs the window open | H | M | P1 · 1.9 | WPF `JumpList`, named pipe. G11: hosted runners confirmed that Windows registers the jump list (workflow `rdcm-smaller-gates.yml`, runs 49986469169, 49986903537 and 49987596840). Started with fictional profiles, RDCM published it and Windows wrote one new `CustomDestinations` file holding the favourites and the recent connection by name with their `--connect` arguments, and no host, username, group, note or other profile. RDCM's window has no explicit AppUserModelID, so Windows derives the ID from RDCM.exe's path (the same file name in every run) |
| A7 | Global hotkey for **Go to…** | Launch from anywhere | M | S | P3 | Can clash with keys meant for a session |
| A8 | Richer templates: username, local resources, display preferences, tags, environment; "apply template to selected" through A3. Copied on create, never inherited live. | Templates hold only port and group ([TemplateStore.cs](../TemplateStore.cs)) | M | M | P1 · 1.9 | S17 implemented on a working branch (not released): `ConnectionTemplate` gains optional `Username`, `Tags`, `LocalResources`, `Display` and `Environment`, each omitted when blank or default, so a plain template keeps 1.5.3's four members ([TD-01](TECHNICAL-DECISIONS.md)). The first save that writes one keeps the previous file once as `templates.json.before-1.9.0.json`. The template editor has named fields for each; a display value this version doesn't offer is listed as "(saved)" and kept. **Copy defaults** in the profile editor copies the port and group, plus the username, display and environment when the template holds them, adds its tags (those beyond a connection's tag limit aren't added; the preview counts them and the tag status names them), and sets only the resources it doesn't leave at Default; the preview lists what else was copied. **Apply a template to selected connections…** opens Template Manager with **Apply**, which goes through the review dialog and saves a recovery point first; it never changes addresses, ports, names or notes. No password or credential is stored. *Environment* is one of Production, Staging, Test or Development, or none (not saved); unlisted values are refused. The profile editor has an Environment choice under Group, and editing a profile keeps its environment. Applying a template without one keeps each profile's own. Profiles with an environment keep the 1.5.3 connections file once as the `before-1.9.0` recovery point. `TemplateChecks`. Narrator, High Contrast and physical DPI checks are manual and pending |
| A9 | Nested groups as `Parent/Child` paths, shown as a tree | One level gets crowded past a few hundred profiles | M | M | P1 · 1.9 | The group stays a string, so older builds still read it |
| A10 | Export selected profiles as `.rdp` files, without passwords | Hand a connection to mstsc or a colleague | M | S | P3 | Unsigned files show a publisher warning in mstsc |
| A11 | Add several servers at once: paste a list of hosts, or a pattern such as `web[01-12].example.com`, through the review dialog | Creating a dozen similar profiles by hand | M | S–M | P2 · 1.9 | |
| A12 | Import mRemoteNG files | Migration | L | M | P3 | |
| A13 | Wake-on-LAN | Lab machines asleep | L | S | P3 | |
| A14 | Multi-line notes | Notes accept one line ([ProfileDialog.xaml](../ProfileDialog.xaml)) | M | S | P1 · 1.8 | Part of the editor redesign · **Status:** implemented in S12 with synthetic checks (`EditorSectionChecks` A14 storage and keyboard). *Confirmed* in 1.5.3's unchanged `ProfileValidation.cs`: a profile whose `Notes` contain CR or LF is invalid. That 1.5.3 then skips it on load and drops it on its next save is inferred from the skipped-entries handling (`MainWindow.WorkspaceBackup.cs`, unchanged) and not run against a 1.5.3 build. So `Notes` on disk stays one line: several lines are saved as their trimmed, non-blank lines joined by " / ", and exactly (with `\n`) in a new optional `MultilineNotes` member, omitted for single-line notes (TD-01 rule 1). On load the lines are used only while `Notes` still matches them, so an edit by an older version wins. 1.5.3 keeps the profile and the text as one line and drops `MultilineNotes` on save; 1.6 to 1.7 builds without A14 report it as unrecognised. The first save with it keeps the same `before-1.7.0` checkpoint as B2. Exports and recovery points carry it; workspace backups keep the one-line form (D12). In the editor, `Enter` adds a line, `Ctrl+Enter` saves and connects, and `Tab` leaves Notes. No new size limit: workspace backups still cap Notes at 256 KiB. Narrator, High Contrast, 100%/175% monitors and a physical keyboard not yet verified |
| A15 | **Environment label** (Production, Staging, Test, Development or none) shown as text plus colour on rows, tabs and the session toolbar, with an optional confirmation before connecting to Production | Connecting to the wrong environment | H | M | P1 · 1.9 | One optional profile field |
| A16 | Pin saved views to the sidebar as one-click collections | Saved views are two clicks away | M | S | P2 · 1.8 | Saved views already store a query ([SavedViewStore.cs](../SavedViewStore.cs)) |
| A17 | **Move to group…** for one or many profiles (keyboard), plus drag-and-drop onto group headers | Re-organising means editing each profile | M | S, +M for drag | P1 (Move) · P2 (drag) · 1.9 | |
| A18 | **Workspace check:** an on-demand report of duplicates, invalid values, unused tags, empty groups, saved views that match nothing, and profiles not connected for 180 days, each with a fix through the review dialog | Large inventories decay | M | M | P1 · 2.0 | **Status:** implemented in S22 (Check workspace…) with synthetic checks. Definitions: duplicates use the TD-02 identity; invalid values are names already in use and untidy group paths; unused tags and empty groups are every distinct saved-view filter nothing matches, and a view's findings share one removal. For 180 days, every connection is judged from its latest date in Recent or in the settings' `ConnectionDates` and `ConnectionDatesSince`. These are ids and timestamps only, written from the first connection on and absent from a default file; 1.5.3 ignores and drops them. A date 180 or more days old is flagged (the boundary is inclusive and worded so). At most 20,000 dates are kept, newest first; dropping older ones moves `ConnectionDatesSince` to the newest dropped date. An undated connection is flagged only when that complete history began 180 or more days ago; otherwise it is counted as unknown. Names, views, tags and groups that contain a saved computer name, address or username anywhere, even joined to other letters or digits, are shown as numbered labels; this can hide harmless values. The scan runs off the UI thread; Esc or closing RDCM cancels it without writing. If profiles, connection history, favourites or saved views change during the scan, the result is refused and no review opens. Removals default to Keep; view removals aren't undone by Ctrl+Z. Manual Narrator, High Contrast and physical DPI checks pending |
| A19 | Highlight the matched text in search results | It isn't clear why a row matched | M | S | P2 · 1.8 | |
| A20 | **Undo** the last profile change (edit, remove, import, bulk edit, move) while nothing else has changed since | Fixing a mistake needs a full restore | H | M | P1 · 1.9 | [TD-10](TECHNICAL-DECISIONS.md#td-10-single-step-undo) |
| A21 | Copy host and port (Ctrl+C on a row) | Pasting an address elsewhere | L | S | P2 · 1.9 | |
| A22 | **Save as connection…** for a Quick Connect tab, opening the editor pre-filled; the session itself stays private until the user saves | A useful ad-hoc session has to be retyped as a profile | M | S | P2 · 1.9 | Explicit user action only |

## B. Sessions

| ID | Proposal | User problem | Value | Effort | Priority | Notes |
|---|---|---|---|---|---|---|
| B1 | **Full screen** from the toolbar, tab menu and Go to…; leaving returns to the tab without reconnecting | No full screen ([README](../README.md#monitors-with-different-scaling)) | H | M | P1 · 1.7 | [TD-05](TECHNICAL-DECISIONS.md#td-05-full-screen-sessions) · **Status:** implemented in S6 with synthetic checks. On 16 December 2026 a saved Windows XP test session entered and left full screen on a 100% and a 125% monitor and stayed connected; the exit keys, a modern Windows host, Narrator, manual High Contrast and 175% monitor checks not yet verified. Quick Connect requires protected labels or verified windowed operation before connecting. Unconfirmed protection stops the attempt. Live behaviour remains to be checked |
| B2 | Display preferences per profile: resolution, remote scale, start in full screen | Re-picking the resolution in every new tab | H | S–M | P1 · 1.7 | First new optional profile fields · **Status:** implemented in S8 with synthetic checks: the optional `Display` member, omitted at default; a `before-1.7.0` checkpoint before the first save with it; reported by the 1.6 reader and dropped by 1.5.3 on save; carried by exports and recovery points (a restore that changes them is reviewed as a Replace), not by workspace backups (D11). Real sessions, Narrator, High Contrast and 100%/175% monitor checks not yet verified. B7 and B8 not included |
| B3 | Full screen across all or selected monitors | Multi-monitor work | M | M | P2 · 1.7 | Set before connecting; vtable-only interface |
| B4 | **Keyboard focus release:** Ctrl+Alt+Left/Right in a session returns focus to RDCM | Keyboard users get stuck in a session | H | S–M | P1 · 1.7 | [TD-06](TECHNICAL-DECISIONS.md#td-06-keyboard-focus-release) · **Status:** implemented in S7 with synthetic checks. Live tests haven't met the criterion: with Windows XP and RHEL 10 hosts no focus-release event was logged ([C12](#c-ui-ux-and-accessibility)), and **Release keyboard** is the working fallback. The control's real direction values (-1 left and +1 right are provisional), Narrator, manual High Contrast, 175% monitor and full-screen behaviour not yet verified |
| B5 | **Reconnect when available:** check the port every few seconds, connect when it answers, with visible attempts and Cancel | Clicking Try again while a server restarts | H | S–M | P1 · 1.7 | **Status:** implemented in S9 with scripted probes and a controlled clock (checks at least 5 s apart, a 30-minute limit enforced even with a check in flight, Cancel, connects once in the same tab, palette commands), plus an automated check with the production probe and real clock that reconnects a simulated session once when a 127.0.0.1 port answers; real hosts, Narrator, manual High Contrast and 175% monitor checks not yet verified |
| B6 | Reachability details on the failure panel (does the name resolve, is the port open) and an **Edit…** button; the same check on request for selected rows. No background polling. | The panel doesn't say what to fix | M | S | P1 (panel) · P2 (on request) · 1.7 | Absorbs "health indicators" · **Status:** failure panel part implemented in S9 (**Check connection** within 5 s with **Cancel check**, **Edit…** with **Save & connect** in the same tab, palette commands for the current failed tab), with synthetic checks. On 17 December 2026 the production name and port check, run outside the window, reported a reserved `.invalid` name as not found and a closed local port as refused within 5 seconds. An automated loopback check drives the panel with that check (answering and refused ports at 127.0.0.1, focus, and Reconnect when available). In the real app on 17 December 2026, a failed tab's panel reported a closed local port as refused and a reserved `.invalid` name as not found. A reachable remote host, Narrator, manual High Contrast and 175% monitor checks not yet verified. The on-request check for selected rows (P2) isn't started |
| B7 | Connect to the admin session per profile | Server administration | M | S | P2 · 1.7 | |
| B8 | Where Windows key combinations go, per profile | Alt+Tab reaches the wrong computer | M | S | P2 · 1.7 | `KeyboardHookMode`, set before connecting |
| B9 | Restricted Admin and Remote Credential Guard | Credential exposure on compromised hosts | M | S | P3 | Needs a domain to test |
| B10 | Reconnect attempts per profile | Fine-tuning auto-reconnect | L | S | P3 | |
| B11 | Reopen the last set of sessions at startup (opt-in) | Rebuilding the morning set | M | S | P3 | |
| B12 | Reorder tabs by dragging within the tab strip, or with Ctrl+Shift+Page Up/Page Down | Tab order is fixed | M | S | P2 · 1.8 | |
| B13 | RD Gateway | Corporate access | H for some | M | Deferred | Needs a gateway to test |
| B14 | Send Ctrl+Alt+Del | Changing a password remotely | M | M | Deferred | `SendKeys` [reported broken on Windows 11](https://learn.microsoft.com/en-za/answers/questions/5609715/is-the-msrdpclient11notsafeforscripting-sendkeys-m) |
| B15 | Live session thumbnails | Overview of many sessions | L | L | Rejected | No thumbnail API; airspace |
| B16 | Tabs in separate windows | Two sessions side by side | M | L | Deferred | Moving the control between windows may disconnect; spike first |
| B17 | Reopen a recently closed tab (Ctrl+Shift+T; last 10, kept in memory only, Quick Connect excluded) | Closing the wrong tab | M | S | P2 · 1.9 | |
| B18 | Session duration in the tab tooltip and status bar | "How long has this been open?" | L | S | P2 · 1.7 | |
| B19 | **Tab overflow list:** a button at the end of the tab strip listing every open session with its state, filtered by typing | With 15 or more tabs, sessions scroll out of sight | H | S | P1 · 1.8 | |

## C. UI, UX and accessibility

| ID | Proposal | User problem | Value | Effort | Priority |
|---|---|---|---|---|---|
| C1 | **First-run experience:** an empty-state welcome offering Import (`.rdp` and RDCM JSON), New connection and Quick Connect, with the no-passwords promise | New users start with an empty list | H | S | P1 · 1.6 · **Status:** implemented in S4 with synthetic checks (reading and Tab order, registry names and shortcuts, wrapping at minimum width, hidden by the first profile with focus kept in the list, no stored setting); Narrator, real High Contrast themes and 100%/175% monitor checks not yet verified |
| C2 | Command bar regrouped: daily actions stay visible; Import, Export, Restore profiles and Back up workspace move into one **Data** menu | Maintenance commands crowd out daily ones | H | S–M | P1 · 1.8 |
| C3 | Sectioned connection editor: General, Sign-in, Display, Local resources, Environment, Notes | The editor will grow with B2, B7, B8 and A15 | M | M | P1 · 1.8 · **Status:** implemented in S12 with synthetic checks: one form in five sections (General with the template picker and Tags, Sign-in, Display, Local resources, Notes), each starting with a level 2 heading; a section list (Shift+Tab from Name, arrow keys, Enter or a click) that follows focus; General, the title and the buttons fit a 672 DIP work area (720p at 100%). S17 added an Environment choice to General under Group. The template picker stays in General. Narrator, real High Contrast themes and 100%/175% monitor checks not yet verified |
| C4 | Narrator verification, recorded in ACCESSIBILITY.md | No screen-reader results on record | M | S | P1 · 1.8 · **Status:** S14 offline part added: `AccessibilityAuditChecks` (an auditor self-test, then every dialog, the main window and Go to… for unnamed focusable controls, type names used as names, and RDCM's own buttons outside the Tab order; the search clear button is a recorded exception, cleared with Esc) and a verification record in ACCESSIBILITY.md. Physical keyboard checks are partial. See C11 and C12. Automated checks passed under genuine High Contrast Black on a hosted runner (13 main-window checks and both audits across 18 dialogs) and on physical 100% and 125% monitors on 16 December 2026. Narrator (waived for the current stage only), the manual High Contrast pass and 175% monitor checks remain open. |
| C5 | Settings dialog: appearance, list density, confirmations, diagnostics | Preferences are scattered across the command bar and the list header | M | M | P1 · 1.8 |
| C6 | Design tokens: type ramp, spacing scale, control sizes, colour roles including environment colours; fix input-boundary contrast | Sizes and spacing are set per control; resting input borders measure 1.6:1 | H | M | P1 · 1.8 · **Status:** implemented in S10 with synthetic checks (every token resolves in Light, Dark and High Contrast; calculated contrast; colour-literal search; dialog type ramp); Narrator, real High Contrast themes and 100%/175% monitor checks not yet verified |
| C7 | Main window layout: sidebar sections (All, Favourites, Recent, pinned views) and a clearer status bar | Navigation hierarchy is flat | H | M | P1 · 1.8 |
| C8 | Context-aware Go to…: actions for the selected connection or session first, and an "Actions for …" mode | Commands for the current item are mixed with all commands | M | S–M | P2 · 1.8 |
| C9 | Consistent dialogs and messages: one layout, button order, widths and access keys; messages say what happened, why and what to do | Small inconsistencies across about 15 dialogs | M | M | P1 · 1.8 |
| C10 | Motion policy: honour the Windows "Animation effects" setting, keep transitions to 150 ms or less, never animate over a session | One animation today, with no reduced-motion check | L | S | P1 · 1.8 · **Status:** implemented in S10 with synthetic checks (zero durations when animation effects are off; popups never animate because they can open over a session; a session view's activity bar stays in the toolbar, follows the busy state, and starts and stops with the setting while running); a real Windows setting change, Narrator and 100%/175% monitor checks not yet verified |
| C11 | Keyboard scrolling in the F1 reference | Page Down and Page Up did nothing when the window opened | H | S | Fixed initial focus and added a regression check. See [accessibility results](../ACCESSIBILITY.md). |
| C12 | Keyboard focus release in a windowed session (B4) | Neither Ctrl+Alt+Left nor Ctrl+Alt+Right released focus during a live test | H | S–M | Open. Six synthetic COM calls reached the sink with their direction intact. No focus-release notification was logged for physical keys with a Windows XP host on 15 December 2026, for synthetic keys with the same host on 16 December (both before and after reconnect), or for synthetic keys with a RHEL 10 host on 17 December. **Release keyboard** worked on both hosts. Still unknown: whether the control raises the event at all for these hosts, and its direction values. Next: a trace of the control's events below RDCM's handler, or a modern Windows host. See [accessibility results](../ACCESSIBILITY.md#verification-record). |

Details for C-items are in [UI and UX design](UI-UX-DESIGN.md).

## D. Data and credentials

| ID | Proposal | User problem | Value | Effort | Priority | Notes |
|---|---|---|---|---|---|---|
| D1 | **Forward-compatible saved data:** detect details written by a newer version, tell the user, and keep the original file byte-for-byte before any overwrite | Older builds silently drop newer fields (1.2.0 dropped tags) | H | M | P1 · 1.6 | **Local review passed.** Manual accessibility checks remain. See D7–D10 and [TD-01](TECHNICAL-DECISIONS.md#td-01-forward-compatible-saved-data) |
| D2 | **Windows remembers the sign-in:** enable the control's credential-saving option so Windows Security offers "Remember me". RDCM never sees the password. | A password on every connect and reconnect | Very high | S–M if the spike succeeds | P2 · 1.7 (spike) | *Experimental.* [TD-04](TECHNICAL-DECISIONS.md#td-04-windows-managed-sign-in-experimental) |
| D3 | Export a chosen subset; optional CSV inventory without notes, with spreadsheet-formula characters neutralised | Sharing part of an inventory | M | S | P2 · 1.9 | |
| D4 | Optional passphrase for workspace backups (AES-GCM, in-box) | Backups are plaintext | M | M | P3 | |
| D5 | Portable mode (data beside the executable) | Running from removable media | L | M | Deferred | Two data locations complicate recovery and the single-instance guard |
| D6 | Read-only shared profile folder | Small teams | M | M | P3 | |
| D7 | Protect retained originals, recovery points and all native backups from profile export, including aliases when identity is unavailable | Export can overwrite a retained original | H | M | P3 | S1 local review passed |
| D8 | Refuse a well-formed object at the profile root even without `Version`, including before backup rotation | Such an object currently follows damaged-file handling | H | S | P3 | S1 local review passed |
| D9 | Preserve newer template backups and the actual displaced connections backup during rotation | A newer template backup or a concurrent revision can disappear | H | M | P3 | S1 local review passed |
| D10 | Make the retained preferences filename discoverable after an exit-only save and constrain untrusted member names in notices | The startup notice identifies the retained file and limits unsafe field names | M | S | P3 | S1 local review passed |
| D11 | Carry B2 display preferences in workspace backups (an explicit schema change under TD-01 rule 4, with its own checks) | Restoring a workspace backup resets profiles' display preferences to the defaults; the restore's recovery point still holds them | M | S | P2 | Found in S8 |
| D12 | Carry A14 multi-line Notes in workspace backups (an explicit schema change under TD-01 rule 4, with its own checks) | A restored workspace backup has each multi-line note as one line joined by " / "; the text is kept, and recovery points and exports keep the lines | L | S | P3 | Found in S12 |

## E. Reliability, performance and diagnostics

| ID | Proposal | User problem | Value | Effort | Priority | Notes |
|---|---|---|---|---|---|---|
| E1 | Check whether Windows' April 2026 [redirection warning](https://learn.microsoft.com/en-us/windows-server/remote/remote-desktop-services/remotepc/understanding-security-warnings) appears in RDCM sessions, and document the result | Unknown effect of a Windows security update on hosted controls | H (risk) | S | P1 · 1.7 | On Windows build 26300.10253 with the XP test host, the tester saw no sharing warning for either blocked resources or Windows defaults. Only the default profile reported clipboard redirection enabled. Warning actions, clipboard transfer and other host combinations remain unverified. |
| E2 | Opt-in rolling diagnostic log with the existing redaction, and **Open diagnostics folder** | Support relies on DebugView, an external tool | M | S–M | P1 · 2.0 | |
| E3 | Global exception handler: log, explain, exit cleanly | An unexpected error ends the app without explanation | M | S | P1 · 2.0 | |
| E4 | Timing check for startup and first list paint at 5,000 profiles | "Thousands of profiles" is stated, not measured | M | S | P1 · 2.0 | |
| E5 | Performance fixes driven by E4 results | Only if E4 misses its target | M | S–M | P2 · 2.0 | |

## F. Distribution and portfolio

| ID | Proposal | User problem | Value | Effort | Priority | Notes |
|---|---|---|---|---|---|---|
| F1 | Current screenshots including a connected session, and a 30–60 s video | Screenshots show the 1.0-era UI | H | S | P1 · 2.0 | S23 local Light and Dark captures and a 35-second walkthrough show search, simulated failure and recovery. Complete the surface checklist and approved live-session capture before publication. |
| F2 | README restructure: pitch, differentiators, quick start, "Coming from mstsc", details moved into `docs/` | Evaluators can't assess the app quickly | H | S | P1 · 2.0 | S24 source quick start, comparison with mstsc and architecture links drafted. Publication pending. |
| F3 | Social preview image and CI badge | Weak first impression on GitHub | M | S | P2 · 2.0 | Description and topics done |
| F4 | No-install ZIP alongside the MSI | Trying RDCM without installing | M | S | P1 · 2.0 | Safe once D1 ships. A check confirms both builds would share `%LOCALAPPDATA%\RDCM` (folder boundaries, not string prefixes). Synthetic checks define the ZIP contract: exactly the reviewed shipped files with the published bytes, and a matching SHA-256 line. README explains ZIP versus MSI as planned. The release doesn't produce a ZIP yet; packaging needs a build/release change outside S21 ([TD-07](TECHNICAL-DECISIONS.md#td-07-installer-and-distribution) is Proposed). **G9, 17 December 2026, hosted runner (run 49987032514):** the opt-in `rdcm-no-install-zip.yml` builds the ZIP from the installer's own publish step (exactly the four README files, byte-identical to the MSI payload, with a SHA-256 line), extracts it to a new folder and starts `RDCM.exe` with no `DOTNET_*` variables, so it finds .NET as on a user's PC. With the .NET 10 Desktop Runtime present, `--demo` opened the main window (UI Automation) and closed with exit code 0. With `Microsoft.WindowsDesktop.App` hidden, the apphost (10.0.15, with the image's newest hostfxr, 11.0.0, resolving frameworks) showed a dialog titled "RDCM.exe": "You must install or update .NET to run this application." with **Download it now**, **See details** (in its capture: the required framework and a download link) and **Close**; exit code 0x80008096. A PC with only .NET 10 uses a 10.x hostfxr; not tested. With no .NET at all: "You must install .NET Desktop Runtime to run this application.", exit code 0x80008083. After the restore it started again. The ZIP is still not part of a release |
| F5 | `docs/ARCHITECTURE.md` with diagrams of the session lifecycle, control replacement and save path | Reviewers can't see the engineering quickly | H | S | P1 · 2.0 | S24 [architecture guide](ARCHITECTURE.md) and local release checklist drafted. |
| F6 | Reduce installer dependencies: replace WiX extension custom actions with built-in Windows Installer features where reliable | The MSI ships third-party custom-action code | M | M | P2 · 2.0 | Spike first ([TD-07](TECHNICAL-DECISIONS.md#td-07-installer-and-distribution)) |
| F7 | Milestone releases instead of many quick patches | Ten releases in 25 days | M | — | Adopted | Process |
| F8 | Supported-platforms statement (Windows 11 tested; Windows 10 best effort or unsupported) | Test scope is unclear | M | S | P2 · 1.6 | Owner decision |
| F9 | Code signing | Unsigned-installer warnings | M | S | Deferred | Unsigned MSI accepted; a certificate costs money |
| F10 | winget listing | Discoverability | M | S | Deferred | Follows F9 |
| F11 | **Demo mode:** `RDCM.exe --demo` opens fictional data in an isolated temporary folder, marked "Demo" | Screenshots and evaluation put real data at risk | M (H for portfolio) | S–M | P1 · 2.0 | [TD-11](TECHNICAL-DECISIONS.md#td-11-isolated-demo-mode). S23 offline demo. `--demo` must be the only argument, otherwise nothing opens. It creates a new `%TEMP%\RDCM-Demo-<random>` folder with eight fictional connections and three favourites. Recovery checks use synthetic results. Connect and Quick Connect simulate failure and recovery without a native session. File import, export, workspace backup and opening the log folder are disabled. It has its own single-instance name, no `--connect` hand-off and no jump list, and its title says "Demo". The folder is removed on exit (best effort; a crash leaves it in `%TEMP%`). Synthetic checks cover parsing, the data, the folder and its removal, every path the window holds, and a byte-identical stand-in data folder. A Release launch verified the demo title, eight fictional hosts and removal of the temporary folder on exit. Interactive checks remain pending. |
| F12 | Validate pull requests in CI (build, checks, MSI) and verify the WiX SDK package hash | Pull requests run only the attribution guard | M | S | P2 · 1.6 | Changes `.github/workflows` |

## Candidate evaluation

The 24 candidates proposed for this planning round, plus original ideas, assessed against the same criteria. Every accepted candidate uses only .NET, WPF and Windows APIs (dependency compliance ✓); none needs a new package, service or executable.

### Value and cost

| Candidate | ID | Usefulness | Portfolio | Complexity | Maintenance | Performance impact | Decision |
|---|---|---|---|---|---|---|---|
| Session overview dashboard | X1 | L | M | M | M | Live updates per session | Rejected |
| Environment colour coding | A15 | H | H | M | L | None | P1 · 1.9 |
| Production connection confirmation | A15 | H | M | S | L | None | P1 · 1.9 |
| Smart collections | A16 | M | M | S | L | Query over the in-memory list | P2 · 1.8 |
| Rule-based groups (rule engine) | X11 | L | M | L | H | Re-evaluation on every change | Rejected |
| Connection history timeline | X2 | L | M | M | M | Unbounded growth | Rejected |
| Saved workspace layouts | X3 | L | L | M | M | None | Rejected |
| Configuration comparison | A2 | M | H | S | L | None | P1 · 1.6 |
| Drag-and-drop organisation | A17 | M | M | M | M | None | P2 · 1.9 (Move to group… is P1) |
| Reorderable session tabs | B12 | M | M | S | L | None | P2 · 1.8 |
| Distraction-free mode | X8 | L | L | S | L | None | Rejected |
| Connection health indicators | B6 / X10 | M | M | S | L | Probes only on request, limited concurrency | P1 on failure, P2 on request; background polling rejected |
| Context-sensitive palette | C8 | M | M | S–M | L | None | P2 · 1.8 |
| Guided in-app workspace recovery | X9 | M | M | L | H | — | Rejected (recorded decision) |
| Isolated demo mode | F11 | L (H for evaluators) | H | S–M | L | None | P1 · 2.0 |
| Configuration health checks | A18 | M | H | M | M | One pass; target under 1 s at 5,000 profiles | P1 · 2.0 |
| Recently closed sessions | B17 | M | M | S | L | None | P2 · 1.9 |
| Pinning sessions | X4 | L | L | S | M | None | Rejected |
| Connection-specific visual identity | X5 | L | M | M | M | Per-row resources at 5,000 rows | Rejected |
| Configurable keyboard shortcuts | X6 | L | M | M | H | None | Rejected for now |
| Session duration indicators | B18 | L | L | S | L | Computed on demand, no timer | P2 · 1.7 |
| Quick switching between sessions | X7 → B19 | M | M | S | L | None | Covered by B19 and existing shortcuts |
| Search highlighting | A19 | M | M | S | L | Visible rows only (virtualised) | P2 · 1.8 |
| Undo for profile operations | A20 | H | H | M | M | One snapshot in memory | P1 · 1.9 |
| Improved connection diagnostics | B6, E2 | M | H | S–M | L | Size-capped log | P1 (1.7 and 2.0) |
| *Original:* add several servers from a list or pattern | A11 | M | M | S–M | L | None | P2 · 1.9 |
| *Original:* tab overflow list | B19 | H | M | S | L | None | P1 · 1.8 |
| *Original:* drop `.rdp` files onto the window | A1a | M | M | S | L | None | P1 · 1.6 (part of A1a) |
| *Original:* copy host and port | A21 | L | L | S | L | None | P2 · 1.9 |
| *Original:* CSV inventory export | D3 | M | L | S | L | None | P2 · 1.9 |
| *Original:* save a Quick Connect tab as a connection | A22 | M | M | S | L | None | P2 · 1.9 |

### Risk and fit

| Candidate | Security and privacy | Accessibility | Fit with the architecture |
|---|---|---|---|
| Environment label and confirmation (A15) | Label is local metadata and travels with exports; confirmation reduces mistakes | Text label plus colour, never colour alone; High Contrast uses system colours; the dialog is the standard ChoiceDialog | One optional profile field under [TD-01](TECHNICAL-DECISIONS.md#td-01-forward-compatible-saved-data) rules; shown in WPF chrome only because of airspace |
| Smart collections (A16) | None | Pinned views are named list items | Reuses SavedViewStore and the search engine |
| Configuration comparison (A2) | Compares allowlisted fields only | Read as "field: saved value, imported value" rows | Inside the existing review dialog |
| Drag-and-drop (A17) | None | Keyboard "Move to group…" is mandatory and ships first | WPF drag-and-drop within the list; nothing can drop onto a session |
| Reorderable tabs (B12) | None | Keyboard shortcut; the new position is announced | Tab strip only; drags can't cross the session surface (airspace) |
| Health indicators (B6) | Probes look like scanning to network monitoring, so they run only when the user asks | Results are text, not only dots | `Dns` and `TcpClient`, in-box |
| Context-sensitive palette (C8) | None | Keeps existing automation names; announces the mode | Extends CommandPalette |
| Demo mode (F11) | Must never read or write real data: isolated folder and instance name | Same UI | Needs a data-folder parameter at startup |
| Workspace check (A18) | Local only; no network | Findings as a list with headings | Reuses the review dialog and recovery points |
| Recently closed (B17) | In memory only; private Quick Connect sessions excluded | Reachable from Go to… | Tab handling in MainWindow |
| Session duration (B18) | None | Exposed in tooltip and status text | Needs a connected-since time on the session; the controller tracks only phase start times today |
| Search highlighting (A19) | None | Bold plus background, not colour alone; system Highlight colours in High Contrast | ConnectionSearch already identifies matches |
| Undo (A20) | The snapshot stays in memory; on disk only the existing recovery point | Ctrl+Z and an announced **Undo** in the status bar | Uses revision checks and recovery points ([TD-10](TECHNICAL-DECISIONS.md#td-10-single-step-undo)) |
| Diagnostics (B6, E2) | Reuses the redaction in [RdpDiagnostics.cs](../RdpDiagnostics.cs); the log is opt-in | Plain text | Extends AppLog |
| Add several (A11) | Input validated like the editor | Review dialog as today | ProfileChangePlan |
| CSV export (D3) | Neutralise cells starting with `=`, `+`, `-`, `@`; notes excluded | — | Export path |
| Save Quick Connect (A22) | Nothing is saved until the user chooses to; the private label stays until then | Standard editor | Reuses ProfileDialog |
| Rejected candidates (X1–X11) | X2 would keep a sensitive activity log; X10 creates network noise | X5 relies on colour; X6 risks clashing with assistive-technology keys | X1, X3 and X9 need new stores or windows |

## Rejected and out of scope

| ID | Idea | Why it is rejected |
|---|---|---|
| X1 | Session overview dashboard window | **Go to… → Sessions** already shows counts and filters by state; a second window competes with sessions for space. Recorded decision. |
| X2 | Connection history timeline | A log of where and when the user connected is sensitive local data with little daily value; A5 keeps only the last attempt. |
| X3 | Saved workspace layouts | Sessions live in one window; B11 covers the useful part. |
| X4 | Pinning sessions | Favourites and B12 ordering cover it; a second ordering model confuses. |
| X5 | Per-connection colours and icons | Visual noise and colour-only meaning; A15 carries the signal that matters. |
| X6 | Configurable keyboard shortcuts | Conflict handling, documentation and support cost; shortcuts follow Windows conventions and F1 lists them. Revisit only on repeated demand. |
| X7 | A separate quick switcher | Ctrl+Tab, Ctrl+1…9, Go to… Sessions and B19 cover it. |
| X8 | Distraction-free mode | B1 full screen and Ctrl+B (hide sidebar) cover it. |
| X9 | Guided in-app workspace restore | Deferred by decision until a proven multi-store recovery design exists; the documented clean-folder restore remains ([workspace-backup.md](workspace-backup.md)). |
| X10 | Background health polling | Periodic probes look like scanning, cost battery and reveal activity; B6 checks only on request. |
| X11 | Rule-engine smart groups | Saved views already are query-based collections; A16 surfaces them. |
| X12 | RDCM password vault | Constraint: Windows owns credentials. |
| X13 | SSH, VNC, Telnet, web and other protocols | Need new protocol stacks or external programs. |
| X14 | RemoteApp | Separate windows per app plus server setup; substantial work for a niche. |
| X15 | Cloud sync, accounts, team sharing, relays | Services and accounts are excluded. |
| X16 | Telemetry and analytics | Excluded. |
| X17 | Plugins and scripting | Security and maintenance surface. |
| X18 | MSIX or Store packaging | Needs signing, which conflicts with the accepted unsigned MSI, and switching installer technology breaks the upgrade path ([TD-07](TECHNICAL-DECISIONS.md#td-07-installer-and-distribution)). |
| X19 | Self-contained build | Several times larger, and .NET security servicing would depend on RDCM releases. |
| X20 | WPF's experimental Fluent theme (`ThemeMode`) | Experimental in .NET 10 and incompatible with the zero-warning gate without suppression ([TD-09](TECHNICAL-DECISIONS.md#td-09-visual-foundation-and-airspace)). |
