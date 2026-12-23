# How RDPlex opens sessions and saves profiles

The WPF window owns the tabs. Each normal tab uses a Windows Forms host for the Windows Remote Desktop ActiveX control. A tab can outlive its native control. A saved profile can also change while a tab is open, so a connection attempt works with a snapshot of its identity.

## Source layout

The application is one project, [`src/RDPlex/RDPlex.csproj`](../src/RDPlex/RDPlex.csproj), with a folder per area. The folders are for finding things: everything shares the `RDCM` namespace, so moving a file between folders changes no code.

| Folder | What it holds |
|---|---|
| `App/` | Start-up, single instance, the `--connect` handoff, the jump list, demo mode and window placement. `App.xaml` and `app.manifest` stay at the project root. |
| `MainWindow/` | The main window, split into partial files by concern (`MainWindow.Commands.cs`, `MainWindow.Recovery.cs` and so on), and Go to. |
| `Sessions/` | A session tab: the native control's host and its events, the connection controller, reconnect and recovery, display and full screen, keyboard routing, and the security details. |
| `Connections/` | The saved connection and what is derived from it: identity, environment, gateway, tags, validation, search, bulk edit and undo. |
| `ImportExport/` | `.rdp`, `.rdg` and mRemoteNG imports, `.rdp` export and CSV. |
| `Storage/` | The saved files: profiles, settings, templates and saved views, safe writes, recovery points and workspace backups. |
| `Dialogs/` | Every dialog except Go to. |
| `Themes/` | The colour and control dictionaries, the theme manager, glyphs and motion. |
| `Diagnostics/` | The app log, the diagnostic log with its redaction, and the fatal-error handler. |
| `Assets/` | The application icon. |

The checks are one console project, [`tests/RDPlex.Tests`](../tests/RDPlex.Tests), described in [CONTRIBUTING.md](../CONTRIBUTING.md#run-the-checks). The installer is in [`installer/`](../installer) and the Store package files in [`store/`](../store).

## Session lifecycle

[MainWindow](../src/RDPlex/MainWindow/MainWindow.xaml.cs) routes saved and temporary connections through `OpenTab`. In demo mode, [the preview](../src/RDPlex/MainWindow/MainWindow.Demo.cs) handles this request before a native session is created. The preview shows a simulated failure and retry. It cannot test a real sign-in, reconnect or display change.

For a normal connection, [EmbeddedRdpControl](../src/RDPlex/Sessions/EmbeddedRdpControl.cs) adapts the native control to [RdpConnectionController](../src/RDPlex/Sessions/RdpConnectionController.cs). The controller combines user actions, native events and checks of the control's current state. [RdpSessionModel](../src/RDPlex/Sessions/RdpSessionModel.cs) enforces the allowed transitions. This diagram shows the main paths.

```mermaid
stateDiagram-v2
    [*] --> Created
    Created --> Connecting
    Connecting --> Connected
    Connecting --> Failed
    Connected --> AutoReconnecting : Network interrupted
    AutoReconnecting --> Connected : Session restored
    AutoReconnecting --> Failed : Recovery failed
    Connected --> Disconnecting : Disconnect
    Disconnecting --> Disconnected
    Connected --> Reconnecting : Reconnect
    Reconnecting --> Connecting
    Failed --> Connecting : Retry
    Disconnected --> Connecting : Connect
    Disconnected --> Disposed : Close tab
    Disposed --> [*]
```

Closing can begin in other states too. If Windows Security is asking for credentials, RDPlex requests cancellation and waits for the dialog to close before releasing the control. The sign-in window belongs to Windows. The profile contains no password.

## Replacing a reconnecting control

A control in native auto-reconnect can ignore a disconnect request. A user who selects **Disconnect** or **Reconnect** during that interval needs a reliable way to stop the old attempt. The controller defers replacement while the native dialog is open. When it can proceed, [RdpControlSlot](../src/RDPlex/Sessions/RdpControlSlot.cs) replaces the control inside the same tab.

```mermaid
sequenceDiagram
    participant C as Controller
    participant S as Control slot
    participant A as Old control
    participant B as New control
    C->>S: Replace when safe
    S->>S: Retire current generation
    S->>A: Request disconnect if active
    S->>A: Detach events and dispose
    A-->>S: Late callback from retired generation
    S->>S: Drop stale callback
    S->>B: Create and initialise a fresh generation
    S-->>C: Report success or failure
```

[The event sink](../src/RDPlex/Sessions/RdpClientEvents.cs) forwards callbacks through the host. The generation check prevents a delayed callback from changing the replacement session. On success, Disconnect leaves the new control idle. Reconnect starts a new attempt and Windows may ask for credentials again. If creation fails, the tab offers retry or close.

## Saving profiles

[ProfileStore](../src/RDPlex/Storage/ProfileStore.cs) tracks the revision it read. An ordinary save uses [WorkspaceFileWrite](../src/RDPlex/Storage/WorkspaceFileWrite.cs) to coordinate writers for the same path. The revision is a SHA-256 digest of the file bytes. If the profiles came from the backup, the writer also verifies the backup revision.

```mermaid
flowchart TD
    A[Lock the profile path] --> B{Expected revisions match?}
    B -->|No| X[Report a conflict]
    B -->|Yes| C[Preserve required checkpoints]
    C --> D[Serialise and flush a unique temporary file]
    D --> E{Same file still at path?}
    E -->|No| X
    E -->|Yes| F{Existing primary?}
    F -->|No| G[Move into place]
    F -->|Yes| H[Replace and retain previous bytes]
    H --> I[Preserve an original or rotate the backup]
    I --> J[Record the new revision]
    G --> J
```

Sharing retries repeat the revision checks. Another program can still replace a name between the final identity check and the Windows operation. On a conflict, review the other changes before trying again. This is a per-file operation. A workspace restore has separate checks for its set of files.

An ordinary backup, a retained original and a recovery point serve different purposes. The backup normally holds the previous primary. RDPlex keeps unrecognised data separately when replacing it would lose details. Recovery points preserve a profile inventory before selected operations such as an import. From 2.3, a workspace backup keeps profile display settings, environment labels, the administrative-session choice and multi-line notes (profiles schema 2), and, from 2.4.0, a connection's RD Gateway and reconnect attempts (profiles schema 3). From 2.8, it keeps every field of a template (templates schema 2), and the pinned views and the settings for asking about Production and reopening sessions (preferences schema 2). See [workspace backup](USER-GUIDE.md#workspace-backup) before relying on a round trip.

## Local release checks, 14 December 2026

This records the evidence for the 2.0.0 candidate; it is not a release. The heading keeps its original date so existing links still work. The evidence below was updated on 17 December 2026. The [Definition of Done](DEFINITION-OF-DONE.md) is the release checklist. Where a row names a source, its result applies only to that source; later corrections need their own run. Automated checks never count as a manual pass. Run numbers are GitHub Actions runs on disposable GitHub-hosted runners. "Synthetic" means keys and clicks were injected through `SendInput` or UI Automation, not pressed by a person.

| Area | Evidence and remaining work |
| --- | --- |
| Automated checks | **Pass** (automated check on the owner's PC; hosted runner). 17 December 2026, the 2.0.0 candidate with every lab fix (PR #37 head `9aaf890`, combined with `main`): Debug and Release each built with 0 warnings and passed all 360 checks on physical monitors at 100% and 125%, cross-scale checks included. The hosted validation run on identical source (PR #38, run 50000850328) passed 358, because a single-scale machine doesn't register the two cross-scale checks. Earlier counts, from 339 on 14 December to 356 on the morning of 17 December, apply only to their own sources. |
| Single instance | **Pass** (hosted runner, synthetic input). 17 December 2026, live lab run 49993872559: with RDCM running, a second `RDCM.exe --connect <id>` opened a connected tab in the running instance, and an unknown id opened nothing. Jump list (G11, runs 49986469169, 49986903537, 49987596840 and 49988601755): started with fictional profiles, RDPlex published its jump list and Windows wrote one new `CustomDestinations` file holding the favourites and the recent connection by name with their `--connect` arguments, and no host, username, group or note. Earlier, the S19 two-process scratch test passed 46 checks at `bd3cbb9e7eef` with fake tabs. |
| Displays | **Pass** (automated check on the owner's PC; hosted runner). 17 December 2026, owner's PC: a 1920 × 1080 monitor was set to 175% beside a 3440 × 1440 monitor at 100%, and Debug and Release each passed all 357 checks at `45c50de`, with the cross-scale window and session-tab checks run at 96 and 168 DPI. The monitor's original 125% was restored and read back. The pointer-based button hover check couldn't reach its buttons at 175%, so it checked nothing in that run. Hosted runner run 49960922171: the suite passed at 100%, 150% and 175% on one 1920 × 1080 display, after a fix for the connection editor's height at 150% that the first run found. No live session was moved between monitors at 175%. 16 December 2026: 100% and 125% passed, and a Windows XP session stayed connected when moved from 96 to 120 DPI. |
| Saved data | **Pass** (hosted runner). 17 December 2026, installer matrix run 49993324975: after an upgrade from the published 1.5.3 MSI, the first 2.0.0 save that added an environment label kept **Before 1.9.0 profile changes** byte-identical to the `connections.json` 1.5.3 had written. Uninstall kept the data and the checkpoint, and a reinstall showed the kept profiles and label. Synthetic fixtures cover revision conflicts, retained originals and recovery. Before 15 December 2026, S21: store probes with the 1.5.3 code at `c837aef42584` (414 assertions) confirmed that a save by the current version keeps the backup byte for byte without merging, and that 1.5.3 drops the five newer values from the primary it rewrites, as expected. |
| Real sessions | **Pass, with documented limitations** (hosted runner and owner's PC, synthetic input). 17 December 2026, hosted lab (a Windows Server 2022 runner connecting to itself with a throwaway account): RDPlex connected and disconnected cleanly three times in a row (run 49955719499), and every live scenario passed in run 49993872559. No resource-sharing warning appeared with defaults or with all four resources blocked, as expected for connections not opened from an `.rdp` file. Full screen came to the front and left through the connection bar's **Restore** to the same tab without reconnecting, with RDPlex active again (fixed in PR #37: RDPlex's main window used to keep the foreground). A profile's 1024 × 768 reached the host. With Remote Desktop Services stopped, the tab offered Reconnect, and **Reconnect when available** reconnected the same tab once the service started. Shortcuts typed in the session left RDPlex alone. The Production prompt, answered through a test seam instead of the dialog, asked once, and No opened no tab. In the C12 trace runs of PR #27, `Ctrl+Alt+Left` and `Ctrl+Alt+Right` released focus before and after reconnecting. An owner-provided second remote host (not using NLA), from a physical Windows 11 PC: the warning, display, keyboard-routing and Production scenarios passed, and full screen came to the front and returned through **Restore** with RDPlex active and focus in the session. **Documented limitations:** with that host the control raised no focus-release event for either key, not even in a bare control without RDPlex, as before with Windows XP and in an earlier RHEL 10 session that wasn't reproduced (C12, an environment matter, not an RDPlex defect; **Release keyboard** is the fallback). Injected `Ctrl+Alt+Break` didn't leave full screen on either host, nor, on the hosted runner, in a bare control with the same keyboard setting, so the physical key press is untested. An owner-provided RHEL 10 host with GNOME Remote Login was reachable later on 17 December, but 2.0.0 couldn't complete a session with it (backlog E6, fixed in 2.0.1, where the session stayed connected through the hand-over). Quick Connect's full-screen restriction hasn't been tested live. 16 December 2026: an isolated Windows XP host connected, reconnected in the same tab, entered and left full screen on both monitors and disconnected cleanly. |
| Accessibility | **Pass for automated evidence; Narrator not manually verified** (hosted runner; owner's PC). 17 December 2026, genuine Windows High Contrast Black and White on a hosted runner (run 49959257267): the main-window checks and the UI Automation audit of all 18 dialogs passed in both schemes. Screenshots of six main surfaces were reviewed in both: text visible, borders and selection distinguishable, disabled commands in GrayText, no fixed colours (focus visuals can't be judged from static captures). That run's template phase stalled on Saved views because a hovered button's binding failed in the test host; PR #31 fixed it, and run 49983601711 on `main` then passed both schemes in full. Microsoft's Axe.Windows CLI reported 0 errors on the main window and the 18 dialogs after one fix (run 49987319465); its needs-review results were triaged on 20 December 2026 (C13, run 50624341312: 198 needs-review results, each group accepted or a false positive in [ACCESSIBILITY.md](ACCESSIBILITY.md#axewindows-scan-l7)). The suite also passed on a physical 175% monitor (see Displays). Not verified: Narrator speech (2.0.0 relies on automated evidence and says so) and interactive High Contrast use with a physical keyboard. See [Accessibility](ACCESSIBILITY.md#verification-record). |
| Demo and documentation | **Pass** (hosted runner; screenshot review). 18 December 2026: the [screenshot gallery](screenshots/README.md) and `docs/social-preview.png` were replaced by 20 scripted pictures (every main surface in dark and light) from `RDCM.Tests --screenshots` on the hosted runner (run 50214539219), with a fictional 26-connection data set; tabs show their real connecting or failed state and no remote desktop. Each picture was reviewed. 17 December 2026: four stills of a connected session in dark and light, **Check connection** and **Reconnect when available**, and a 50-second video of find, connect, failure and recovery, all from the hosted lab (run 49992091433), were in `docs/screenshots` until 18 December. They show RDCM's window only, with the fictional demo profiles plus one lab connection whose address is the disposable runner's generated computer name. Every still and a contact sheet of the video were reviewed. 14 December 2026: a Release launch with `--demo` loaded eight fictional profiles and removed its temporary workspace on exit. |
| Distribution | **Pass, with one documented limitation** (hosted runner). 17 December 2026, installer matrix run 49993324975 (upgrade leg 94 and restart leg 48 steps, none failed): the published 1.5.3 MSI matched its SHA-256, installed and connected to the lab host. Upgrading to the candidate with basic UI showed the installer's close prompt; **Ignore** led to RDPlex's own question about the active session, and the upgrade finished with exit 0 and kept the data. On the restart path, with 1.5.3 left running, the installer returned 3010: the 2.0.0 files were in place at once and only the old copies' deletion waited for the restart. **Documented limitation:** the restart itself can't happen on a hosted runner, so it wasn't observed. Uninstall kept the data, a reinstall read it, and 1.5.3 over 2.0.0 was refused with 1603. G8: seven `.rdp` files saved by mstsc's own RD Gateway dialog import as TD-02 says (`MstscGatewayFixtureChecks`, fixtures from run 49986903537). G9 (run 49988204005): the no-install ZIP held the MSI's four program files byte for byte; with the .NET 10 Desktop Runtime it opened the demo, and without it Windows showed its runtime prompt (exit 0x80008096, or 0x80008083 with no .NET at all). A PC with only .NET 10 wasn't tested, and 2.0.0 ships the MSI only. G11: see Single instance. Earlier: the 15 December hosted matrix (105 checks) and the S21 scratch MSI inspection. |
| Release decision | **Candidate, not published.** `Directory.Build.props` sets version 2.0.0, and the [release notes](releases/v2.0.0.md) describe the candidate. A draft GitHub release holds an MSI that CI built from `1990458` (run 49970428206) with its SHA-256; it predates the fixes merged later on 17 December. No `v2.0.0` tag has been pushed and nothing has been published. |

Run the following locally from the repository root. Check the runner's output for skipped display checks as well as failures.

```powershell
foreach ($configuration in 'Debug', 'Release') {
    dotnet build .\tests\RDPlex.Tests\RDPlex.Tests.csproj -c $configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed in $configuration" }
    dotnet run --project .\tests\RDPlex.Tests\RDPlex.Tests.csproj -c $configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw "Checks failed in $configuration" }
}
```
