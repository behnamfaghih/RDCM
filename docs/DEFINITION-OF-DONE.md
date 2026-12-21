# RDPlex Definition of Done

> Quality gates for every stage and release · reviewed 12 December 2026 · how stages are planned and approved is in the [Roadmap](ROADMAP.md#how-the-roadmap-is-run); build and contribution steps are in [CONTRIBUTING.md](../CONTRIBUTING.md); release mechanics are in [Install, upgrade and build](INSTALL.md#releasing)

A stage or release is done only when every applicable item below is met **with evidence**: command output, a check result, or a recorded manual test with its date, Windows build and monitor setup. An item that couldn't be verified is reported as *not verified*, with the reason. It is never reported as passed.

## Stage

### Always

- [ ] **Scope.** Only the backlog IDs approved for the stage were implemented. The in-scope and out-of-scope lists were written before work started.
- [ ] **Acceptance criteria.** Each criterion in the [roadmap](ROADMAP.md) is met, and the evidence is listed next to it.
- [ ] **Build.** `dotnet build .\RDPlex.sln --nologo` reports 0 warnings and 0 errors. Zero warnings is the lint gate.
- [ ] **New checks.** New behaviour has checks in `RDPlex.Tests`, written to fail first where it can be tested without an RDP host.
- [ ] **Full suite.** `dotnet run --project .\tests\RDPlex.Tests\RDPlex.Tests.csproj` has no failures. The reported count is the actual one, with the monitor setup, because mixed-scale monitors add checks.
- [ ] **No regressions.** Existing checks change only where behaviour changed on purpose, and each such change is explained.
- [ ] **Existing behaviour.** Unchanged unless the stage changes it explicitly; intentional changes are listed for the release notes.
- [ ] **Privacy.** No password or credential appears in saved data, logs, messages, exports or **Copy details**. Any new file is covered by the no-credentials check. Any new diagnostic output uses the existing redaction.
- [ ] **Dependencies.** No new package, tool, service or external executable. `project.assets.json` still lists no libraries, and the shipped-file list is unchanged unless the stage intends it ([TD-08](TECHNICAL-DECISIONS.md#td-08-dependency-compliance)).
- [ ] **Independent review.** The change was reviewed against the stage's requirements. Valid findings were fixed; rejected findings are recorded with the reason. At most two corrective iterations; after that the stage stops and the blocker is escalated.
- [ ] **Documentation.** README, the [user guide](USER-GUIDE.md) (`docs/USER-GUIDE.md`), ACCESSIBILITY.md and the backlog status reflect the change, and a release-note entry is drafted.
- [ ] **Discoveries.** Anything found but not fixed is in the [backlog](FEATURE-BACKLOG.md) with an ID.
- [ ] **Stopped.** No work beyond the acceptance criteria.

### When the stage changes saved data

- [ ] The [TD-01 rules](TECHNICAL-DECISIONS.md#rules-for-every-future-data-change) hold: additive members, omitted at default, no credentials.
- [ ] A fixture in the previous release's format loads, and the result of saving it is checked.
- [ ] Data written by this stage is checked against the previous release's reader: protected by newer-data detection, or dropped as the release notes say.
- [ ] A checkpoint is created before the first save of a new member.
- [ ] Exports, recovery points and workspace backups stay allowlisted and strict, unless the stage changes their schema on purpose and adds checks for it.

### When the stage changes the UI

- [ ] Every new action has a keyboard path, an automation name, a logical focus order and a palette entry where it is a command.
- [ ] Checked in Light, Dark and at least one High Contrast theme, at 100% and 175%, and after moving between monitors with different scaling.
- [ ] New text reaches 4.5:1 contrast and new non-text indicators 3:1. No meaning is carried by colour alone.
- [ ] Nothing overlays or animates over a session (airspace), and animations stop when Windows animation effects are off.
- [ ] Messages and labels follow the [copy rules](UI-UX-DESIGN.md#interaction-and-copy-rules).

### When the stage changes sessions or the Remote Desktop control

- [ ] The lifecycle is covered with the scripted control: events from released controls are ignored, the sign-in window is respected, and cancel, disconnect and close are tested.
- [ ] Settings that must be set before connecting are set before connecting.
- [ ] Real-session checks are recorded as passed, failed or *not verified*, with the Windows build and monitors used.

### When the stage changes the installer or distribution

- [ ] The installer matrix passes: clean install; upgrade with existing data; upgrade while RDPlex is running; older version refused; same-version rebuild; uninstall keeps data; reinstall.
- [ ] Shipped files match the reviewed list, and published hashes are correct.

## Release

- [ ] Every mandatory stage of the milestone is done. Optional items are either done or returned to the backlog.
- [ ] Debug and Release builds: 0 warnings, 0 errors.
- [ ] The full suite passes on a single-scale setup and on mixed-scale monitors.
- [ ] The installer matrix passes on the release build; from 2.3, the main CI workflow also checks the no-install ZIP's files against the MSI's and its SHA-256 line against the archive.
- [ ] Data compatibility: fixtures from the previous release load, the upgrade checkpoint is created where required, and downgrade behaviour matches the release notes.
- [ ] Real-session checks for every session feature in the milestone, on both monitors.
- [ ] Keyboard-only and Narrator passes of the milestone's new workflows, and a High Contrast pass.
- [ ] Release notes in `docs/releases/` list the features, behaviour changes, data and downgrade notes, test evidence, and anything not verified.
- [ ] Screenshots are updated where the UI changed. The README and backlog are current.
- [ ] The version is set only in `Directory.Build.props`, as a higher three-part version.
- [ ] The owner approves the tag and the publication.
