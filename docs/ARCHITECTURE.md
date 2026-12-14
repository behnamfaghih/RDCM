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

This is a development snapshot. The [Definition of Done](DEFINITION-OF-DONE.md) is the release checklist. The table records the local S24 run before this documentation update. A successful build alone cannot satisfy the remaining checks.

| Area | Evidence and remaining work |
| --- | --- |
| Build and automated checks | The S24 Debug and Release builds each produced zero warnings and zero errors. Both runs passed 339 checks on the same source. The workspace scan and review of 5,000 profiles and 300 views took 284 ms in Debug and 388 ms in Release. |
| Displays | The single 1920 × 1080 monitor at 125% meant both runs skipped the cross-scale window and tab checks. Repeat the suite and live sessions with different monitor scales. Earlier display results apply to earlier builds. |
| Saved data | Synthetic fixtures cover revision conflicts, retained originals and recovery. Verify the previous release upgrade, required checkpoint and downgrade behaviour on a disposable installation. |
| Real sessions | On the XP test host a new fixed-size tab filled the monitor. Fit to tab left margins. The keyboard button worked, but neither windowed release shortcut did. C12 remains open. Repeat affected session workflows on both monitors. |
| Accessibility | The keyboard shortcuts dialog passed the paging retest. Keyboard-only coverage, Narrator and High Contrast checks remain incomplete. |
| Demo and documentation | A Release launch with `--demo` loaded eight fictional profiles and removed its temporary workspace on exit. The local Light and Dark captures and 35-second walkthrough use simulated sessions. Complete the visual checklist and approved connected-session evidence before publication. |
| Distribution | Clean install, upgrades with existing data and while running, downgrade refusal, same-version rebuild, uninstall retaining data, reinstall, ZIP contents and hashes remain unverified. |
| Release decision | Stage sign-off, release notes, version change, tag and owner approval remain outstanding. No release was prepared. |

Run the following locally from the repository root. Check the runner's output for skipped display checks as well as failures.

```powershell
foreach ($configuration in 'Debug', 'Release') {
    dotnet build .\RDCM.Tests\RDCM.Tests.csproj -c $configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed in $configuration" }
    dotnet run --project .\RDCM.Tests\RDCM.Tests.csproj -c $configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw "Checks failed in $configuration" }
}
```
