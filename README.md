# RDCM

[![Windows build and validation](https://github.com/behnamfaghih/RDCM/actions/workflows/first-source-release.yml/badge.svg?branch=main)](https://github.com/behnamfaghih/RDCM/actions/workflows/first-source-release.yml)

RDCM keeps saved Windows Remote Desktop connections and open sessions in one window. Search by name, host or tag, check the environment label, then open the desktop in a tab. Windows handles sign-in. RDCM saves no passwords.

## Quick start

On 64-bit Windows 10 or 11 with the .NET 10 SDK and the Windows Remote Desktop component, run this from the repository root.

```powershell
dotnet run --project .\RDCM.csproj -- --demo
```

Search for **Build Agent**, double-click it, then choose **Try again**. The [offline demo](#demo-mode-not-yet-in-a-release) simulates a failure and recovery with eight fictional profiles. You can explore it without signing in or contacting a host.

For your own connections, run `dotnet run --project .\RDCM.csproj` without the demo arguments. Choose **New**, enter the host and save the profile. Double-click the profile to connect. For the published version, see [Install](#install). Some features described here are still in development.

## Why RDCM

- **Find the right computer.** Save filters as views, mark favourites and label environments. By default a Production label adds a confirmation before connecting.
- **Protect profile changes.** Preview imports and check the workspace for problems. RDCM flushes a temporary file before replacing the original. Recovery points keep earlier profile data. [Profiles and credentials](#profiles-and-credentials) explains what each backup includes.
- **Keep a separate display setup for each connection.** Choose a fixed resolution or request a desktop that fits the tab. Host support determines which changes work while connected.

## Coming from mstsc

RDCM embeds the Windows Remote Desktop control. Use `Ctrl+Shift+N` for a one-off **Quick Connect**, or import supported settings from an `.rdp` file. Review skipped settings before connecting. Use `Ctrl+Shift+P` to find a command and `F1` for the shortcuts.

To return from full screen, use the connection bar's **Restore** button or `Ctrl+Alt+Break`. If a host rejects resizing and leaves margins, choose a fixed resolution matching the monitor in **Edit > Display**, save any work in the session, then disconnect and close the tab. Open the profile again. An existing tab keeps its previous display choices. On the Windows XP test desktop, a new tab at 1920 × 1080 filled the monitor.

## Coming from RDCMan

RDCM doesn't read RDCMan `.rdg` files. To move across, export each server's connection from Remote Desktop Connection as an `.rdp` file and import them together (up to 1,000 at once), or create profiles with **New** and **Templates**. RDCMan groups map to RDCM groups; type `Parent/Child` to nest them, and use **Move to group…** for many at once. Each tab is a separate session, as in RDCMan. RDCM stores no passwords: Windows asks for or reuses your saved sign-in.

## Screenshots

![RDCM in dark mode with grouped connection profiles and favourites](docs/screenshots/overview-dark.jpg)

[View the screenshot gallery](docs/screenshots/README.md) for light mode, profile editing, search, compact favourites, the command palette, a live session, and failure and recovery with a 50-second video. The connection lists use fictional demo profiles. The live-session pictures and video come from a disposable GitHub-hosted runner connected to itself, so they also show that runner's generated computer name.

## Roadmap and design

Read the [architecture guide and local release checks](docs/ARCHITECTURE.md) for the session, control replacement and save diagrams. For product decisions, see the [product vision](docs/PRODUCT-VISION.md), [roadmap](docs/ROADMAP.md), [feature backlog](docs/FEATURE-BACKLOG.md), [UI and UX design](docs/UI-UX-DESIGN.md), [technical decisions](docs/TECHNICAL-DECISIONS.md) and the [Definition of Done](docs/DEFINITION-OF-DONE.md).

The interface is built on shared design tokens in `Themes/` (colour roles, type ramp, spacing, sizes and motion) for the Light, Dark and High Contrast themes, and it follows the Windows **Animation effects** setting. [Accessibility](ACCESSIBILITY.md)

## License

RDCM's original source code is available under the [MIT License](LICENSE). The Windows Remote Desktop components supplied by Windows and the WiX installer toolchain retain their own terms. See the [v1.0.0 stable release notes](docs/releases/v1.0.0.md) for automated test evidence, maintainer-reported manual validation, download verification and the unsigned-installer limitation.

## Install

Download `RDCM-<version>-win-x64.msi` and its matching SHA-256 checksum from the [latest GitHub release](https://github.com/behnamfaghih/RDCM/releases/latest). The release page includes validation details for the published MSI. The current installer is **unsigned**.

See the [RDCM 2.0.2 notes](docs/releases/v2.0.2.md) for the current release, the [2.0.1 notes](docs/releases/v2.0.1.md) for the GNOME Remote Login fix and the [2.0.0 notes](docs/releases/v2.0.0.md) for everything new since 1.5.3. The source tree also contains unreleased work.

RDCM installs for your Windows account only, without administrator rights, into `%LOCALAPPDATA%\Programs\RDCM`, and adds **RDCM - Remote Connection Manager** to the Start menu (no desktop shortcut) and to **Settings > Apps > Installed apps**. Nothing else on the computer changes: no services, firewall rules, saved credentials, or policies.

Requirements: 64-bit Windows 10 or 11 with the built-in Remote Desktop client (`mstscax.dll`), and the **.NET 10 Desktop Runtime (x64)** from <https://dotnet.microsoft.com/download/dotnet/10.0>. The installer checks for the runtime first and stops with a message if it's missing.

- **Upgrade**: open the newer MSI. If RDCM is running, the installer asks you to close it; **Ignore** asks RDCM to close itself (it asks before disconnecting open sessions and is never forcibly terminated). Installing an older version over a newer one is refused with an explanation. If an upgrade fails or is cancelled, the previous version stays installed and working. Rarely, a failure at the very end leaves an extra entry for the version that failed in **Installed apps**, because Windows Installer can't remove a per-user registration without administrator rights; uninstall that entry, and the working version stays in place.
- **Repair**: in Control Panel > **Programs and Features**, right-click RDCM and choose **Repair** to restore missing or damaged program files.
- **Uninstall**: **Settings > Apps > Installed apps > RDCM - Remote Connection Manager > Uninstall** removes the program files, the shortcut, and the installer's own registry key (`HKCU\Software\RDCM\Installer`).

The installer leaves all data under `%LOCALAPPDATA%\RDCM` in place, including profiles, preferences, templates, and recovery points. Before upgrading, export your profiles and keep a separate backup of that directory. Older RDCM versions can discard resource restrictions when saving. See the [1.2.0 upgrade and recovery notes](docs/releases/v1.2.0.md#upgrade-and-recovery).

Windows may show an Unknown Publisher or SmartScreen warning for the unsigned MSI. Compare its SHA-256 with the published checksum and keep Windows security protections enabled.

### No-install ZIP (planned, not yet published)

A no-install ZIP is planned for a future release ([F4](docs/FEATURE-BACKLOG.md), [TD-07](docs/TECHNICAL-DECISIONS.md#td-07-installer-and-distribution)). Current releases publish only the MSI, so use the MSI for now. When a release includes a ZIP, it will be listed on the release page with its own SHA-256 checksum, and the archive will contain exactly the four program files the MSI installs: `RDCM.exe`, `RDCM.dll`, `RDCM.deps.json` and `RDCM.runtimeconfig.json`. The app icon is built into `RDCM.exe`, so there is no separate icon file.

- **Choose the MSI** for everyday use: Start menu entry, upgrades, repair, uninstall from **Installed apps**, and a check for the .NET runtime before anything is installed.
- **Choose the ZIP** to try RDCM without installing it, or where you can't run installers. Extract it to a folder you own and run `RDCM.exe`. You update it by replacing the folder and remove it by deleting the folder. There's no Start menu entry or uninstall entry.
- **Runtime:** the ZIP has the same requirements as the MSI, including the .NET 10 Desktop Runtime (x64), but nothing checks for the runtime in advance. If it's missing, Windows shows a prompt to download it when you start `RDCM.exe`.
- **Shared data:** both builds keep profiles, preferences, templates and recovery points in `%LOCALAPPDATA%\RDCM` for your Windows account, never in the program folder. A ZIP copy and an installed copy therefore use the same data, and deleting the ZIP folder leaves that data in place. Don't run a newer and an older RDCM against the same data without the backup described above.

## Build and run from source

Open `RDCM.csproj` in Visual Studio, or run:

```powershell
dotnet run --project .\RDCM.csproj
```

Requires Windows, the .NET 10 SDK, and the registered Windows Remote Desktop ActiveX component (`mstscax.dll`). To build the installer (WiX Toolset v7 is restored from NuGet; see [Releasing](#releasing)):

```powershell
dotnet build .\installer\RDCM.Installer.wixproj -c Release
```

The MSI is written to `installer\bin\x64\Release\RDCM-<version>-win-x64.msi`.

### Demo mode (not yet in a release)

`RDCM.exe --demo` (from source: `dotnet run --project .\RDCM.csproj -- --demo`) opens eight fictional connections in a new temporary folder, `%TEMP%\RDCM-Demo-<random>`. The demo never reads or writes `%LOCALAPPDATA%\RDCM`. It runs alongside your normal RDCM window, doesn't take `--connect` requests and doesn't change the taskbar jump list. Its title bar says "Demo". Host names use the reserved `.example` domain. Connect and Quick Connect open a simulated failure. Choose **Try again** to preview recovery. No desktop is contacted, and the demo does not run DNS or TCP checks. File import, export, workspace backup and opening the log folder are disabled. Demo changes and diagnostics stay in the temporary folder, which RDCM tries to remove on exit. Use only fictional data because a crash may leave the folder behind. Use `--demo` on its own.

## Profiles and credentials

Profiles are stored as JSON in `%LOCALAPPDATA%\RDCM\connections.json`. They include the host, port, username, group, notes, and any explicit local resource and display preferences. Notes with several lines are also saved as one line joined by " / ", which RDCM 1.5.3 and older read, keep and save without the line breaks; workspace backups hold that one-line form. The embedded Remote Desktop control uses Windows Security for sign-in. RDCM never stores passwords.

**First run.** While you have no saved connections, the workspace shows **Welcome to RDCM** with **Import connections…**, **New connection…** and **Quick Connect…**, and repeats that RDCM never stores passwords. It disappears once a connection exists. RDCM stores no setting for it.

**Import** previews additions, skipped rows, tags, and explicit resource preferences before you apply a change.

**Import** also accepts up to 1,000 Remote Desktop (`.rdp`) files at once, chosen in the picker or dropped on the window. RDCM reads each file as data and takes only the computer address, the port (`full address`, or `server port` when the address has none), the username (with `domain` as `DOMAIN\user`) and a name from the file name. If that name is already in use, RDCM proposes "Name (copy)". New profiles go to General with RDCM's own sign-in, local resource and display defaults; the review lists which settings in the file weren't applied. A saved `password 51` line is discarded unread, and RDCM never stores, shows or logs it. These files are skipped with a reason: files that use a gateway, an alternate address, load balancing, connection-broker redirection or a KDC proxy, because a direct connection could bypass that route; files with any RemoteApp or custom-shell setting, even without RemoteApp mode turned on; files with conflicting addresses, ports or usernames; files with a stray line break (a carriage return without a line feed) or other control character, which could be read more than one way; files that aren't valid text or are over 1 MiB; and anything that isn't an `.rdp` file, including a single `.rdg` file. Only a single `.json` file is read as an RDCM JSON export, as in earlier versions. File signatures aren't checked, because nothing beyond the address and username is used. RDCM never changes the selected files. Cancel writes nothing, and Apply saves a recovery point first. RDCMan `.rdg` files aren't supported.

**Duplicates.** RDCM treats two profiles as the same connection when the computer, port and username match. Computer names ignore case and a trailing dot, IPv6 addresses are compared in canonical form, and usernames ignore case. `user@domain` and `DOMAIN\user` count as different usernames. In an `.rdp` import, a file that duplicates a saved profile or an earlier file defaults to **Skip — already saved as "…"**. You can choose **Add as copy** instead, which adds it under a unique name. A *similar* file (same computer and port, different username) defaults to **Add**. Each flagged row lists the fields that differ; for long values that differ late, it shows the part around the first difference and its position. A row you set to Skip stays skipped when your other choices change, until you change it. To change a row's action, select the row and use the picker under the list. In a JSON import, a profile whose name is already used by a different configuration defaults to Skip and can be added as a copy. Saved profiles are never overwritten or merged. The connection editor shows "Already saved as "…"" when you enter a duplicate, and **Open it** opens the saved profile instead (after confirming unsaved changes).

**Restore profiles** previews additions, replacements, and removals from a verified recovery point, including tag changes. RDCM keeps the latest five regular recovery points. The first 1.3.0 write over a readable inventory keeps a separate verified copy in **Restore** as **Before 1.3.0 profile changes**. An existing **Before 1.2.0 profile changes** checkpoint also stays available. The first save that adds display preferences to an inventory without them keeps another verified copy as **Before 1.7.0 profile changes**. Restoring a recovery point brings back each profile's display preferences too, and the review lists them as a change.

Use **Go to… → Quick Connect** or **Ctrl+Shift+N** for a temporary session. It stays out of saved profiles, Favourites, Recents, and exports. To keep its computer, port and user name, choose **Save as connection…** in the tab's menu or in **Go to…**: the connection editor opens pre-filled and nothing is saved until you choose **Save**. The open session stays a Quick Connect tab. **Manage connection templates…** lets you reuse a port and group, and optionally a username, tags, local resources, display preferences and an environment (Production, Staging, Test or Development). New profiles receive copies of those values and can be edited independently. **Apply a template to selected connections…** shows the change in the review dialog first and saves a recovery point before applying it. It never changes addresses, ports, names or notes. Templates never hold passwords.

Use **Local resources** in the profile editor to set clipboard, drive, printer, or microphone preferences. The session's **Security** button shows what RDCM requested, what the control reported, and any observed Windows policy. Client read-back leaves remote availability and negotiated NLA unverified. Manual Reconnect uses the latest saved profile.

Each workspace tab owns a separate embedded RDP control and session. A session keeps the endpoint snapshot used when it was started even if its saved profile is edited or removed. Editing an active profile offers the choice to keep the existing endpoint or explicitly reconnect with the new profile. Removing a profile can preserve active sessions or disconnect them with explicit confirmation. Exiting with active sessions also requires confirmation.

The profile editor has distinct **Save** and **Save & connect** actions; Save never starts a connection. The group field suggests existing groups. Closing the editor with unsaved changes asks before discarding them. **Duplicate** (context menu or command palette) opens the editor prefilled with a copy under a distinct name, such as "Web (copy)". Profiles are grouped in the navigation, and search covers name, address (including a non-default port), username, group, and notes; several words narrow the results, so `web prod` finds web servers noted as production. The list virtualizes its rows, so search stays responsive with thousands of profiles. Profile export uses JSON; import reads an RDCM JSON export or `.rdp` files. The JSON transfer limit is 32 MiB. The last valid profile file is backed up before replacement. Saves write a temporary file and then replace the original; if another program (for example an antivirus scanner or the Windows search indexer) briefly holds the file open, RDCM retries for a fraction of a second, and if the file stays locked the save is reported as failed and the previous file is kept. If the primary JSON is malformed, RDCM attempts recovery from that backup, preserves the corrupt source, and tells you at startup. Load and save problems are reported in themed dialogs with optional technical details; diagnostics are written to the debug trace output.

Only one RDCM window manages your connections at a time: starting RDCM again switches to the open window, so two windows can't overwrite each other's changes. If the open RDCM runs as administrator and is minimized, Windows doesn't let a normally started RDCM bring it forward; RDCM then tells you that it is already running so you can switch to it from the taskbar.

Use the **Resolution** and **DPI scale** dropdowns in the toolbar above the remote desktop in each tab. Resolution can fit the tab or be set from 1024 × 768 through 2560 × 1440; DPI scaling ranges from 100% to 250%. DPI scaling affects the remote session, not the RDCM window. A change in the toolbar applies to that tab only.

To start every new tab for a connection with the same settings, expand **Display** in the profile editor and choose **Resolution**, **DPI scale**, **Start in full screen** and **Windows key combinations**. A new tab for that profile starts with those choices; tabs that are already open keep theirs. **Start in full screen** applies once, when the tab first connects, and only if it is the selected tab both when it connects and when full screen starts a moment later; a tab that connects in the background stays in its tab, even if you select it straight away, and the status bar says so. If that first connection ends or starts reconnecting before full screen starts, the request is dropped and a later connection stays in its tab. **Windows key combinations** says where shortcuts such as `Alt+Tab` and the Windows key go, as in the Remote Desktop app: **Only in full screen** (the default), **On the remote computer**, or **On this computer**; the tab sets it before each connection it makes. With **On the remote computer**, `Alt+Tab` stays in a windowed session too; press `Ctrl+Alt+Left` or `Ctrl+Alt+Right` (where the remote computer reports them), or use **Release keyboard**, to return to RDCM. RDCM 2.0 keeps a copy of a connections file with this setting aside as a newer file and drops the setting when it saves; it can't read a templates file with it, so it opens the previous copy (`templates.json.bak`) if that copy doesn't have the setting too (otherwise templates are unavailable in 2.0) and, when it next saves templates, keeps the newer file as a `.corrupt-…` copy. Nothing is deleted either way. Quick Connect always starts with Fit to tab, 100%, windowed and Windows key combinations only in full screen. Only values that differ from those defaults are saved, as the profile's `Display` field; a profile without display preferences is saved exactly as before. A resolution or scale this version doesn't offer (written by a later version) is kept when you edit the profile and shown as "(saved)" in the editor, but a new tab uses Fit to tab or 100% instead. Display preferences travel with profile exports and recovery points. Workspace backups don't include them yet, so restoring a workspace backup resets them to the defaults; the recovery point made before the restore still holds them.

**Connect to the administrative session**, in the editor's **Sign-in** section, connects like `mstsc /admin`: to a session for administering the remote computer, outside Remote Desktop Services licensing and load balancing. The remote computer decides who may use it. A tab for such a connection says "administrative session" in its tooltip; the tab sets it before each connection it makes, and **Save & reconnect** applies a change to an open tab. It is saved as the connection's `AdminSession` field only when on, and the first save with it keeps the connections file as it was as the **Before 2.1.0 profile changes** recovery point. RDCM 2.0 keeps a copy of a connections file with this field aside as a newer file and drops the field when it saves; 1.5.3 and older drop it when they save. If Remote Desktop doesn't accept the setting, the tab stops the connection and says so instead of connecting to an ordinary session. Templates, bulk edit, `.rdp` import and workspace backups don't carry it, and Quick Connect never uses it.

Display preferences are new after 1.6. A 1.6 build reports `Display` as a detail it doesn't recognise and keeps the original file aside before saving. RDCM 1.5.3 and older read the rest of the profile and drop display preferences when they save. The **Before 1.7.0 profile changes** checkpoint holds the inventory from before they were first saved. Fit-to-tab resolution follows the tab size in physical pixels, so the remote desktop is shown pixel for pixel on whichever monitor RDCM is on (rounded down to a multiple of 4 pixels, which can leave up to 3 pixels of background at the right and bottom edges, and kept between 200 and 8192 pixels on each side, the range the Remote Desktop control accepts; a tab smaller than 200 pixels shows only part of the remote desktop); fixed resolutions and DPI scaling use the RDP dynamic display update protocol. The remote host must support dynamic display updates for live changes. Rejected updates revert the controls to the last confirmed settings and report the failure in the status area.

### Check workspace

Open **Go to… > Check workspace…** to find duplicates, untidy groups, unused filters and saved views that match nothing. This scan works locally. Press `Esc` to cancel it. Review the findings before applying fixes. Profile changes have a recovery point and support one-step undo. Removing a saved view cannot be undone with `Ctrl+Z`.

### Workspace backup

Use **Back up workspace** in the command bar or **Create workspace backup…** in **Go to…** to save one verified `.rdcmbackup` file. It includes profiles, connection templates, Saved Views, Favourites, and portable preferences. Profile Notes are off each time and can be included in the review. The backup holds sensitive configuration in plaintext. Keep it private.

See the [workspace backup format and clean-directory recovery guide](docs/workspace-backup.md).

### Environment labels

In the profile editor, **Environment** can be **None** (the default), **Production**, **Staging**, **Test** or **Development**. The label is local metadata and doesn't change how RDCM connects. It appears as text (PROD, STAGE, TEST or DEV) on its colour on the connection's row, its tabs and the session toolbar. A profile without a label saves no `Environment` member, so its saved form is unchanged. The first save that adds a label to existing connections also keeps an upgrade recovery point. Workspace backups don't include the label yet.

Before RDCM connects to a profile labelled Production from **Connect**, `Enter`, a double-click, **Go to…**, **Recent**, **Favourites** or the editor’s **Save & connect**, it asks for confirmation. **Cancel** is the default. It also asks when you reconnect a tab that was opened before its profile was labelled Production. To turn this off, clear **Settings → Ask before connecting to Production**. Quick Connect sessions have no label.

### Tags, filters, and saved views

A connection belongs to one group and can have up to 20 tags for overlapping classifications. In the profile editor, expand **Tags**. Type a new tag or choose a suggestion, then press **Enter** or **Add**. Select an assigned tag and press **Delete** or **Remove tag** to remove it. Tags support Unicode and collapse extra whitespace. Each tag can be up to 48 characters. RDCM treats case variants as duplicates.

Write a group as `Parent/Child` to nest it; the list shows a tree whose counts include children, and older RDCM versions show the path as one flat group name. **Move to group…** moves one or several selected connections after a review. If the group you type differs from an existing one only by case or spaces around `/`, the move joins the existing group. An exact match always wins, so existing groups that differ only by case, such as `Prod` and `prod`, stay separate.

Search matches tags along with the existing profile fields. Use **Filters** to add group, tag, favourite, or recent filters. You can also type them directly. All terms and filters must match.

| Filter | Match |
| --- | --- |
| `tag:"North Finance"` | Whole tag |
| `group:"North Finance"` | Whole group and, for `Parent/Child` groups, its children |
| `fav:true` or `fav:false` | Favourite status |
| `recent:true` or `recent:false` | Presence in Recents |
| `host:web` | Part of the host |
| `port:3390` | Exact port |

Use quotes around a value with spaces and escape literal quotes or backslashes with `\"` or `\\` inside the quotes. Unknown qualifiers are searched as ordinary text. Search still accepts several words, such as `prod sql`.

While you search, each row shows what matched in its name, address and user name in bold on a highlight colour (in High Contrast, the Windows highlight colours). The words you type are highlighted wherever they appear in the row; filters such as `host:` or `tag:` aren't, and a row that matched only on its group, tags or notes shows no highlight.

Open **Saved views…** to save the current search and connection list, or to open, edit, rename, duplicate, or delete a view. The editor shows the query and sort before saving. All and Favourites group results, and Recent uses most recent first. Compact mode stays a global preference. You can find saved view names in **Go to…**. Opening a view filters the current inventory. Press **Escape** to leave the view.

To open a view in one click, select it in **Saved views…** and choose **Pin to sidebar** (up to 10). Pinned views appear under **Filters…** and **Saved views…** in the order you pinned them; right-click one (or press the Menu key) to **Unpin from sidebar**. Pins are saved in `settings.json` as `PinnedViews` (view ids only, and only when something is pinned). RDCM 2.0 keeps a copy of a settings file with them aside as a newer file, and 1.5.3 ignores them and drops them when it saves. Workspace backups don't include pins.

Use **Manage tags…** in **Go to…** to rename or remove a tag across profiles. RDCM shows usage and saves a verified profile recovery point before the change. Saved views keep the filter values you entered. If you rename or remove a tag or group used by a view, edit the view to use the new value.

Tags travel with profile exports and recovery points. These files can contain sensitive operational labels. Saved views stay in the local `savedviews.json` file with a separate `.bak` backup. Back up these files separately to move your views or recover them later.

Before manually returning to the published RDCM 1.2.0 build, make a separate profile export and keep a copy of the current data folder, including `savedviews.json`. The 1.2.0 build can read tagged profiles and drops their tags when it saves the inventory. The immediate `connections.json.bak` can retain the tags and rotates on further saves. The pre-1.3.0 checkpoint protects the inventory from before the upgrade. Keep your separate export to recover tags added afterward. After returning to the newer build, close RDCM and back up the current folder before restoring the tagged `connections.json` from your separate backup or export. Import adds profiles and skips existing IDs. The MSI blocks installing 1.2.0 over 1.3.0.

When RDCM finds a field it doesn't recognise in `connections.json` or `settings.json`, the startup notice identifies the file. Short field names may appear in the notice. Unusual names are described without quoting them. The fixed label “Password” identifies an ignored field. RDCM never displays its value. On the next save, RDCM keeps the original beside it as `connections.json.newer-…json` or `settings.json.newer-…json`. The preference notice gives the exact destination under **Show details**, even if you only save when closing RDCM. Retained files still contain the original data. Protect them as you would the original.

RDCM refuses to load or replace a connections file whose top level is a JSON object, even without a version number. The same applies to a well-formed connections file nested more than 64 levels deep, which this version can't read. RDCM also refuses an object-topped connections file nested more than 1,024 levels deep, or damaged only beyond 64 levels, because it can't tell whether a later version wrote it. This is deliberately cautious: such a file is never recovered over, even if it's actually damaged. Close RDCM and move it to a safe location to use your backup. A connections file whose top level is a list, and which is damaged only beyond 64 levels or nested beyond 1,024, is treated as damaged. So is any file damaged within 64 levels, including a truncated object. RDCM recovers from the backup and keeps the original as a separate `.corrupt-` file. Empty (`null`) entries in the connections file count as invalid connections, as before. When rotating connections and template backups, RDCM moves the old backup aside before inspecting it and keeps newer data separately. This includes a backup nested more than 64 levels deep, or damaged only beyond that depth. RDCM checks nesting only to 1,024 levels and keeps anything deeper. Saved views with unrecognised details stay unchanged and unavailable. RDCM won't save views while `savedviews.json.bak` holds unrecognised details or data nested more than 64 levels deep; move that backup to a safe location first. If another program writes such a backup while a save is in progress, RDCM keeps it as `savedviews.json.newer-…json` instead of replacing it. That copy is recorded only in the app log. If a newer template file triggers recovery, RDCM uses its backup and keeps the original as a separate `.corrupt-` file.

RDCM 1.5.3 and older drop multi-line notes, display preferences and environment labels when they save, and their save moves the previous file to `connections.json.bak`. That backup is then the only copy of those details. When this version later rotates a backup that has such details for profiles your connections file still has, and the connections file has none of these details at all, the save keeps the backup unchanged as `connections.json.newer-…json` and says so. This applies to unchanged saves, edits and reviewed changes. If your save adds one of these details or removes the profiles concerned, RDCM keeps the backup before it writes your connections. If it can't, for example because another program holds the backup open, the save fails, nothing changes and you can try again. If the save fails after RDCM kept the backup, the backup goes back only if the connections file is provably unchanged; if another program changed the connections file meanwhile, or RDCM can't confirm it didn't, the backup stays as `connections.json.newer-…json`, the save's error message names it, and later saves don't copy it again. If the save completes but the backup can't be rotated, RDCM never puts a backup with dropped details back where a later save would replace it. RDCM doesn't merge the kept file or guess which version is right: your current connections, including edits made in the older version, are saved as they are. Compare the kept file and re-enter the details you need. Limits: if the older version saves twice, its second save replaces the backup and the details are gone; a backup whose profiles were deleted isn't kept; and if you remove the last such detail from a profile in this version and save again in a later session, RDCM can't tell that from an older save, so it keeps that backup once and tells you. Each removal makes at most one extra file, and later saves don't add more. You can delete that file once you've checked it.

Profile imports leave unrecognised details out. Exports, recovery points and workspace backups contain only recognised details. The export dialog protects workspace files, retained originals, backups and recovery points, including aliases. Choose another destination if RDCM cannot verify a file's identity.

**Before trying this development build**, back up the data folder with RDCM closed. Template manager names retained template backups such as `templates.json.newer-…json`. A backup written during rotation may also be kept as a `.newer-` file, even if this version recognises it. If a save is interrupted, keep any `.bak.<id>.displaced` and `.<id>.tmp.previous` files alongside the originals for recovery. If the advertised preference filename is taken during the save, the original stays under another `settings.json.newer-*.json` name.

### Monitors with different scaling

RDCM is per-monitor DPI aware (PerMonitorV2, declared in `app.manifest`): every window, dialog, menu, and drop-down renders natively at the scaling of the monitor it is on, and a window moved to a monitor with a different scaling (for example from a 175% laptop screen to a 100% external monitor) is redrawn at that monitor's scaling and keeps its apparent size, instead of being stretched as a bitmap.

With **Fit to tab**, RDCM waits about a third of a second after a move or resize before requesting a display update. The remote host may reject it. Scaling can leave margins or a blurred image. A fixed resolution stays fixed when the window moves. The device scale factor follows the monitor, while **DPI scale** remains your choice. See [Coming from mstsc](#coming-from-mstsc) for the fixed-resolution workaround.

The window position is saved in physical pixels together with the monitor scaling at the time (`MainWindow` in `settings.json`, `Format` 2) and restored at exactly those pixels, also when that monitor's scaling differs from the primary screen's. A window position saved by an earlier, system DPI aware build (no `Format` value) is converted on first start; if a monitor's scaling has changed, the window keeps its apparent size, never larger than the monitor's work area. Without a usable position (on first start, or when the saved monitor is no longer connected) RDCM opens centred on the monitor with the mouse pointer, sized for that monitor's scaling; messages shown before the window exists open there too.

Earlier builds were tested with a 175% 2560 × 1600 primary screen and two 1920 × 1080 monitors at 100% above it, at negative coordinates: moves in both directions, resizing, maximize, restore and minimize on each monitor, close and reopen on each monitor (normal and maximized), dialogs, the command palette, menus, drop-downs, and connected sessions with disconnect and reconnect on each monitor. Other arrangements, scale factors above 175%, and full-screen sessions were not tested.

If a remote desktop looks blurred after a move, check the session status: "Connected · W × H" shows the size that was sent, and it matches the tab once the update is accepted; if the host doesn't support dynamic display updates, choose a fixed resolution or reconnect. Each connection's display settings, each display update, and the size the remote session reports are recorded in the diagnostic log (see below): lines include `Connecting with a`, `Remote display update`, and `Session …: the remote desktop reports`.

**Diagnostic log.** Turn it on in **Settings > Troubleshooting > Keep a diagnostic log**; it is off by default and nothing is written until you do. While it is on, RDCM appends its technical messages (errors, warnings and connection events) to `%LOCALAPPDATA%\RDCM\Logs\rdcm-diagnostics.log`. When that file would pass 512 KB it replaces `rdcm-diagnostics.1.log`, so the log never uses more than two files of 512 KB. Before an entry is written, the names, host names, addresses and user names of saved connections and open sessions (including Quick Connect), your Windows user folder, account name and computer name are replaced with placeholders such as `<host>`. A new, renamed or edited connection and a new or changed session are protected as the change is made, before any entry can mention them; values you remove may stay hidden in entries written shortly afterwards. Exceptions are recorded by type, error code and RDCM's call stack only. Their messages and source paths are omitted, because they can quote connection details. Passwords never pass through RDCM. **Open diagnostics folder** opens the folder for a support request; read the file before sharing it, because free text you typed elsewhere (for example in notes) isn't recognised. Turning the log off stops writing and keeps the files; delete them yourself if you like. The choice is saved as `DiagnosticLogEnabled` in `settings.json` only while it is on. RDCM 1.5.3 and older drop it when they save, which turns the log off. Workspace backups don't include it. The same messages also still go to the debug output (for example DebugView), unredacted and only on this computer.

**Unexpected errors.** If an error that RDCM didn't anticipate reaches the window, RDCM records it (in the diagnostic log when that's on), shows one **RDCM needs to close** message that names the error type but not its text, and then closes normally: open sessions are ended without asking, preferences are saved, and RDCM exits with code 1. Anything already saved is unaffected. Further errors while it closes are only recorded. If the diagnostic log is on but the details couldn't be written to it, the message says so instead of naming the file. An error on a background thread ends the process whatever RDCM does. RDCM records it first, without needing the window, then tries to show the same message; if the window doesn't respond within 10 seconds, the message is skipped and the timeout is recorded.

The window is organised as a command bar (profile commands, import/export, **Go to…**, keyboard shortcuts, appearance), the connections sidebar, the session workspace, and a status bar. Each connection row and session tab shows a session indicator: green when connected, amber while connecting, red when the connection failed, and hollow when disconnected. A connected tab's tooltip says how long it has been connected, and the status bar says it for the current tab; the count goes on while Remote Desktop reconnects automatically and starts again after a disconnection. The command bar and the session toolbar collapse their labels to icons when there isn't room for them; tooltips and screen-reader names stay the same.

The native Remote Desktop surface is shown only once a session is connected. While connecting, disconnecting, or after a session ends, the tab shows a status panel instead (WPF cannot draw over the native window). **Cancel** or **Disconnect** is always safe: cancelling an attempt, including clicking **Cancel** in the Windows Security sign-in window, is reported as "Connection cancelled", not as an error. Genuine failures are classified from the control's documented disconnect codes (for example "Couldn't find the remote computer", "Sign-in failed", or "Security check failed"), show the reason reported by Remote Desktop with a suggested next step, and offer **Try again**, **Close tab**, and **Copy details**. Three more actions run only when you choose them. **Check connection** says within 5 seconds whether the computer name is found and whether the port answers, refuses or times out; **Cancel check** stops it at once. **Reconnect when available** checks the port at least 5 seconds apart, showing the number of checks and the elapsed time, and connects in the same tab when the port first answers. It stops at once on **Cancel** and gives up after exactly 30 minutes with a message, even while a check is still running; a later answer is ignored. The command palette offers the same actions for the current failed tab. **Edit…** opens the tab's saved profile, and **Save & connect** tries again in the same tab (Quick Connect tabs and removed profiles have nothing to edit). These checks don't run in the background and aren't saved or logged. Copy details puts the error codes, versions, and normalized security settings on the clipboard for a support request. It omits connection identifiers and native free-form text. When a session in a background tab fails or is ended by the remote computer, the status bar says so and offers **Show tab**. A Quick Connect tab appears there by its private label (for example "Private Quick Connect 1"), never by its computer name. The connection lifecycle is implemented in `RdpConnectionController`, driven by the control's native events with a polling watchdog as a fallback.

When Remote Desktop needs credentials it shows its own Windows Security sign-in window; Windows disables RDCM's window until that sign-in window closes, and the tab says it is waiting for you. RDCM never releases a session while that window is open (doing so blocks inside the Remote Desktop control): if a tab or RDCM itself is closed during sign-in — for example by assistive technology or when Windows signs out — RDCM cancels the sign-in and finishes closing once the sign-in window has gone. Remote Desktop asks for credentials again on every new connection, including a reconnect from the same tab; RDCM never stores passwords.

RDCM asks Remote Desktop to warn when it can't verify the remote computer's identity. Windows policy can override that request. The session toolbar shows **Identity off** when verification is disabled and **Identity unknown** when RDCM cannot confirm the effective setting. Open **Security** to inspect the request, policy, and native read-back.

If a network connection drops, Windows can try to restore the session. The tab reports the attempt number. If recovery fails, check the failure details before retrying. Selecting **Disconnect** or **Reconnect** during automatic recovery can replace the control in the same tab. Windows may ask you to sign in again. See [how control replacement works](docs/ARCHITECTURE.md#replacing-a-reconnecting-control).

The connection list can show **All** connections (grouped), **Favourites**, or **Recent** connections (most recent first). Mark a favourite with the star on a row, the context menu, or `Ctrl+D`. A connection is added to Recent only when it actually connects; up to 10 are kept, and the most recent also appear on the empty workspace for quick access. A row's tooltip also says how its last attempt ended and when (for example "Last attempt: Couldn't find the remote computer · 17/12/2026 2:05 pm"), including attempts that failed or were cancelled, and screen readers hear "Last attempt failed" or "Last connection lost" with the row. RDCM keeps only the connection's id, the time, the outcome and the failure category, as `LastAttempts` in `settings.json`, and never for Quick Connect. RDCM 2.0 keeps a copy of a file with this field as a newer file when it reads it, and 1.5.3 drops the field when it saves. The density button beside the filters switches to a compact single-line list.

**Settings** (the command bar button, `Ctrl+,` or **Go to… → Settings…**) holds the **Theme** and **Connection list density** pickers, which apply at once and are saved as before, and opens **Keyboard shortcuts**. The **Appearance: …** commands stay in **Go to…**. The theme supports System, Light, and Dark modes, including a matching title bar; Windows High Contrast system colors take precedence. The UI uses the built-in Segoe Fluent Icons font (Segoe MDL2 Assets on Windows 10), so no extra icon packages are needed. Shared styles and colour tokens live in `Themes/`. The connections sidebar can be resized with its splitter or collapsed. Preferences are stored in `%LOCALAPPDATA%\RDCM\settings.json`: sidebar width and visibility, window size, position and maximized state (restored only onto a currently connected monitor), collapsed groups, list density, and favourite and recent connections. Favourites and recents store only profile ids and timestamps, never credentials. An unreadable settings file is kept as `settings.json.invalid` and defaults are used. The WPF controls remain outside the native RDP surface because of WinFormsHost/ActiveX HWND airspace.

The **command palette** (`Ctrl+Shift+P`, or **Go to…** in the command bar) is the fastest way to reach anything: type part of a connection, open session, or command and press `Enter`. With nothing typed it lists open sessions, recent and favourite connections, and commands; start with `>` to list only commands. It is a separate window, so it also appears above a connected remote desktop.

Choose **Sessions** in **Go to…** to see live counts and filter open tabs by name or state. Press `Enter` on a result to return to that tab. Temporary Quick Connect tabs appear under numbered private labels.

Keyboard shortcuts (press `F1` for the full list, generated from the same command registry that handles the keys):

- `Ctrl+Shift+P`: Command palette
- `Ctrl+Shift+N`: Private Quick Connect
- `Ctrl+N`: New profile
- `Ctrl+F`: Focus profile search (shows the sidebar if hidden); `Down` moves from search into the list
- `Escape`: Clear search
- `Enter` (in the list) or `Ctrl+Enter`: Connect selected profile
- `Ctrl+Enter` (in the profile editor): Save & connect
- `Ctrl+B`: Show or hide the connections sidebar
- `Ctrl+W` or middle-click a tab: Close selected session tab (with confirmation when active)
- `Ctrl+Shift+T`: Reopen the last closed session tab (saved connections only, the last 10 since RDCM started; Quick Connect tabs aren't kept)
- `Ctrl+Tab` / `Ctrl+Shift+Tab`: Next / previous session tab
- `Ctrl+1` … `Ctrl+9`: Go to session tab 1–9
- `Ctrl+Shift+Page Up` / `Ctrl+Shift+Page Down`: Move the current session tab one place left / right. The tab's menu has **Move left** and **Move right**, and you can drag a tab's header onto another tab in the strip. The session isn't touched, and the status bar says the new position. The order isn't saved
- `F2`: Edit selected profile
- `Ctrl+D`: Add or remove the selected profile from favourites
- `Ctrl+C` (outside text fields): Copy the selected profiles' addresses, one per line (the port only when it isn't 3389)
- `Delete`: Remove selected profile (with confirmation)
- `F1`: Keyboard shortcuts

RDCM's shortcuts never act on keys typed into a remote desktop; those keys belong to the remote computer. (Live testing showed that the Remote Desktop control handles a connected session's keyboard input on its own thread, so those keys never reach RDCM; RDCM also ignores any key that WPF reports from the session area.) Windows key combinations stay on this computer unless the session is full screen, which is the control's default, or the connection's **Windows key combinations** display preference says otherwise.

The **Release keyboard** button (keyboard icon) in a session toolbar returns keyboard focus from the remote desktop to RDCM. In a windowed session, `Ctrl+Alt+Left` and `Ctrl+Alt+Right` depend on a focus-release event from the Remote Desktop control. With synthetic keys on a hosted Windows Server 2022 test host, the control raised it for both keys before and after reconnecting, and RDCM moved focus every time. With the Windows XP test host, and from a physical Windows 11 PC to an owner-provided second remote host (not using NLA), the control raised none (with that host, not even without RDCM), so the shortcuts did nothing. This is a documented limitation of the control and environment, not of RDCM. Use the button if focus stays in the session. See [accessibility checks](ACCESSIBILITY.md). Selecting a tab does not automatically move focus into the remote session; use **Focus remote desktop** from its context menu when deliberate keyboard interaction with the remote desktop is needed.

**Full screen** (in the session toolbar, the tab's context menu, or **Go to…** › "Full screen current session") shows a connected session in the Remote Desktop control's own full screen, with the profile name on the control's connection bar. Press `Ctrl+Alt+Break`, or **Restore** on the connection bar, to return to the same tab without reconnecting; RDCM sends no display updates while full screen and can request a new size on return if the host supports it. Unless the connection's **Windows key combinations** says otherwise, they go to the remote computer only while the session is full screen. Full screen is available only while a session is connected; otherwise the button and menu item are disabled and their tooltip says why, and **Go to…** lists the command with the reason. If the connection ends while full screen, RDCM leaves full screen and the tab shows its usual status panel with focus back in RDCM. For Quick Connect, RDCM requests the private label “Quick Connect” on the connection bar and window title before connecting. If either fails, RDCM checks that the control will send a request to the app instead of entering full screen itself. The session then stays in its tab, including when you press `Ctrl+Alt+Break`. If the control cannot confirm this restriction, RDCM stops that connection before it starts. A saved Windows XP test session entered and left full screen on monitors at 100% and 125% and stayed connected. On 17 December 2026, with synthetic clicks and keys, a session on a hosted Windows Server 2022 lab and one from a physical Windows 11 PC to an owner-provided second remote host each came to the front in full screen and returned through **Restore** to the same tab without reconnecting, with RDCM active and keyboard focus in the session. Injected `Ctrl+Alt+Break` didn't leave full screen on either host, nor, on the hosted lab, in a bare Remote Desktop control with the same keyboard setting, so that is a limit of synthetic input; a physical key press hasn't been tested. The Quick Connect restriction hasn't been tested live.

## Verification

Run the built-in, dependency-free model and persistence checks with:

```powershell
dotnet run --project .\RDCM.Tests\RDCM.Tests.csproj
```

The suite runs without contacting an RDP host. It checks that saved profiles and settings contain no password or credential fields. It exercises profile migration and recovery, workspace changes, keyboard routing, WPF windows, the native control and scripted session failures. The runner reports display checks it skips when monitors with different scaling are unavailable. See [local release checks](docs/ARCHITECTURE.md#local-release-checks-14-december-2026) for both build configurations and the remaining manual work.

## Releasing

1. **Version.** Set `<Version>` in `Directory.Build.props`, the only place it is defined; the executable, **Copy details**, the MSI, and Add/Remove Programs all use it. The product name, publisher, and copyright are there too. Every release needs a higher `major.minor.patch` version. Never change only a fourth part: Windows Installer ignores it, so `1.0.0.1` and `1.0.0` count as the same version and either one silently replaces the other (same-version rebuilds are allowed), with no downgrade protection in either direction.
2. **Build** the MSI (see above). The build always republishes RDCM from clean for win-x64 (framework-dependent), fails if the publish output gains or loses a file compared with the reviewed list (`RdcmShippedFile` in `installer\RDCM.Installer.wixproj`), and runs Windows Installer validation. Two builds of the same commit contain identical program files; the MSI files differ only in their generated product and package codes and timestamps.
3. **Sign** (when a code-signing certificate is available). No certificate, key, or password belongs in this repository.

   ```powershell
   dotnet build .\installer\RDCM.Installer.wixproj -c Release -p:SigningCertificateThumbprint=<SHA-1 thumbprint> -p:TimestampUrl=<RFC 3161 timestamp URL>
   ```

   `RDCM.exe` and `RDCM.dll` are signed before packaging, then the MSI is signed. The optional pipeline uses SHA-256, RFC 3161 timestamping, and `signtool verify /pa`. `signtool.exe` comes from the Windows SDK. Pass `-p:SignToolPath=<path>` if it isn't on `PATH`. Signing is optional for RDCM releases.
4. **Test the MSI** before publishing it: a clean install, an upgrade from the previous release with profiles present, uninstall (profiles kept) and reinstall, an older version being refused, an upgrade while RDCM is running, and a connection to a real server from the installed build.
5. **Publish** the MSI with its SHA-256 hash.

Rules for `installer\Package.wxs`:

- Never change the `UpgradeCode`; it identifies RDCM across versions.
- Upgrades install the new version first and remove the previous one afterwards (`afterInstallFinalize`). A per-user install has no administrator rights, and Windows Installer can't roll back product registration in that mode, so removing the previous version first would leave it orphaned (files without an Add/Remove Programs entry) whenever an upgrade failed.
- Because both versions are briefly installed together, every file has its own component. Never change a component's GUID while its file keeps its name and folder; give a new file a new component with a new GUID; when a file is dropped, delete its component, and the file is removed with the previous version.
- During an upgrade, files of an equal version are replaced too (`REINSTALLMODE` `emus`), so a rebuilt package of the same version installs its own binaries.
- Keep user data out of the package: nothing in `%LOCALAPPDATA%\RDCM` may be authored, so installs, upgrades, and uninstalls never touch it.

The installer is built with WiX Toolset v7: `WixToolset.Sdk` (its version is fixed by the `Sdk="WixToolset.Sdk/7.0.1"` attribute in the project file; NuGet lock files don't cover MSBuild SDKs, so its hash isn't verified) and `WixToolset.Util.wixext` and `WixToolset.Netfx.wixext` (versions and hashes pinned in `installer\packages.lock.json`). Their binaries are provided under the Open Source Maintenance Fee EULA, accepted in the project file (`AcceptEula`). That fee applies to revenue-generating use by organisations with an annual gross revenue of US$10,000 or more; check whether it applies before distributing commercially. The MSI includes WiX's own custom-action binaries (closing a running RDCM and checking for the .NET runtime), which the licence allows to be redistributed with its notices. RDCM itself has no NuGet runtime dependencies.
