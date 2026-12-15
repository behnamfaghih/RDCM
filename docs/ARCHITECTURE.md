# How RDCM opens sessions and saves profiles

The WPF window owns the tabs. Each normal tab uses a Windows Forms host for the Windows Remote Desktop ActiveX control. A tab can outlive its native control. A saved profile can also change while a tab is open, so a connection attempt works with a snapshot of its identity.

## Session lifecycle

[MainWindow](../MainWindow.xaml.cs) routes saved and temporary connections through `OpenTab`. In demo mode, [the preview](../MainWindow.Demo.cs) handles this request before a native session is created. The preview shows a simulated failure and retry. It cannot test a real sign-in, reconnect or display change.

For a normal connection, [EmbeddedRdpControl](../EmbeddedRdpControl.cs) adapts the native control to [RdpConnectionController](../RdpConnectionController.cs). The controller combines user actions, native events and checks of the control's current state. [RdpSessionModel](../RdpSessionModel.cs) enforces the allowed transitions. This diagram shows the main paths.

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

Closing can begin in other states too. If Windows Security is asking for credentials, RDCM requests cancellation and waits for the dialog to close before releasing the control. The sign-in window belongs to Windows. The profile contains no password.

## Replacing a reconnecting control

A control in native auto-reconnect can ignore a disconnect request. A user who selects **Disconnect** or **Reconnect** during that interval needs a reliable way to stop the old attempt. The controller defers replacement while the native dialog is open. When it can proceed, [RdpControlSlot](../RdpControlSlot.cs) replaces the control inside the same tab.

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

[The event sink](../RdpClientEvents.cs) forwards callbacks through the host. The generation check prevents a delayed callback from changing the replacement session. On success, Disconnect leaves the new control idle. Reconnect starts a new attempt and Windows may ask for credentials again. If creation fails, the tab offers retry or close.

## Saving profiles

[ProfileStore](../ProfileStore.cs) tracks the revision it read. An ordinary save uses [WorkspaceFileWrite](../WorkspaceFileWrite.cs) to coordinate writers for the same path. The revision is a SHA-256 digest of the file bytes. If the profiles came from the backup, the writer also verifies the backup revision.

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

An ordinary backup, a retained original and a recovery point serve different purposes. The backup normally holds the previous primary. RDCM keeps unrecognised data separately when replacing it would lose details. Recovery points preserve a profile inventory before selected operations such as an import. A workspace backup currently omits profile display settings and flattens multi-line notes. See [workspace backup](../README.md#workspace-backup) before relying on a round trip.

## Local release checks, 14 December 2026

This is a development snapshot, not a release. The heading keeps its original date so existing links still work. The evidence below was updated on 15 December 2026. The [Definition of Done](DEFINITION-OF-DONE.md) is the release checklist. Where a row names a source, its result applies only to that source; later corrections need their own run. Automated checks never count as a manual pass.

| Area | Evidence and remaining work |
| --- | --- |
| Automated checks | 14 December 2026, S24 first draft: Debug and Release passed 339 checks on that source only. Before 15 December 2026, S1: Debug and Release each built clean and passed 351 checks. Independent review accepted S1 on source `1abc35936b7b` with manual checks pending. Before 15 December 2026, S14 final: Release built clean and passed 353 checks at `bd3cbb9e7eef`. 15 December 2026, S24 previous docs-only revision: Debug and Release each passed all 353 checks (verification job `46264867-feca-418f-a523-3b5b1e5c1948`). Full Debug and Release runs on the source containing this correction are still to be done; 353 per configuration is expected on a single-scale workstation. |
| Single instance | The S19 two-process scratch test used source `bd3cbb9e7eef` and passed 46 checks. It ran before 15 December 2026 against the production local named-pipe and mutex code, with fake tabs; no RDP session or live jump list was involved. |
| Displays | Runs on a single-scale monitor skip the cross-scale window and tab checks. Genuine cross-scale checks with live sessions remain pending. Earlier display results apply to earlier builds. |
| Saved data | Synthetic fixtures cover revision conflicts, retained originals and recovery. Before 15 December 2026, S21: store probes with the 1.5.3 code at `c837aef42584` (414 assertions) confirmed that a save by the current version keeps the backup byte for byte without merging, and that 1.5.3 drops the five newer values from the primary it rewrites, as expected. Still pending on a disposable installation: the upgrade from 1.5.3 with its required checkpoint, and downgrade behaviour. |
| Real sessions | S7 live failure, C12 still open: neither focus-release shortcut worked in a windowed Windows XP session, before or after reconnect. **Release keyboard** worked in an earlier session. The connection indicator was checked offline only. Other session features remain unverified on this source. |
| Accessibility | Before 15 December 2026, S14 at `bd3cbb9e7eef`: the automated audit applies a simulated, app-local High Contrast palette to the actual dialogs without changing Windows settings. Narrator, a real Windows contrast theme and physical mixed-DPI passes remain pending. See [Accessibility](../ACCESSIBILITY.md#verification-record). |
| Demo and documentation | 14 December 2026: a Release launch with `--demo` loaded eight fictional profiles and removed its temporary workspace on exit. The local Light and Dark captures and walkthrough use simulated sessions. The visual checklist and approved connected-session evidence remain pending before publication. |
| Distribution | Before 15 December 2026, S21 at `c837aef42584`: a scratch MSI build was clean. A read-only inspection of its File table and unpacked cabinet showed the four installed files byte-match the build output. The local ZIP passed the real validator and its checksum. Nothing was installed. Separately, `main` at `e2e9011` built, passed its checks, and the MSI completed a basic clean install and uninstall; that run is not the full matrix and predates the latest unpublished corrections. Still pending: upgrades with existing data and while running, downgrade refusal, same-version rebuild, uninstall retaining data and reinstall. |
| Release decision | Stage sign-off, release notes, version change, tag, publication and owner approval remain outstanding. The version stays 1.5.3. No release was prepared. |

Run the following locally from the repository root. Check the runner's output for skipped display checks as well as failures.

```powershell
foreach ($configuration in 'Debug', 'Release') {
    dotnet build .\RDCM.Tests\RDCM.Tests.csproj -c $configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed in $configuration" }
    dotnet run --project .\RDCM.Tests\RDCM.Tests.csproj -c $configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw "Checks failed in $configuration" }
}
```
