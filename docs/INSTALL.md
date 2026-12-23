# Install, upgrade and build RDPlex

The installer, upgrades and removal, the no-install ZIP, building and checking RDPlex from source, and how a release is made. For how RDPlex works once it's installed, see the [user guide](USER-GUIDE.md).

## Install

**Recommended for a new install: the [Microsoft Store version](#microsoft-store).** It's signed by Microsoft, so SmartScreen doesn't warn about it, it needs nothing else installed, and the Store keeps it up to date. It can be some releases behind: it has RDPlex 2.5.0 since 22 December 2026. Choose the MSI below when you can't use the Store or want a new release on the day it's out.

Download `RDPlex-<version>-win-x64.msi` and its matching SHA-256 checksum from the [latest GitHub release](https://github.com/behnamfaghih/RDPlex/releases/latest). The release page includes validation details for the published MSI. The current installer is **unsigned**. Releases 2.4.0 and earlier name their files `RDCM-<version>-...`.

See the [RDPlex 2.8.0 notes](releases/v2.8.0.md) for the current release and complete workspace backups, the [2.7.0 notes](releases/v2.7.0.md) for the new interface, the [2.6.0 notes](releases/v2.6.0.md) for sessions in their own windows, the [2.5.0 notes](releases/v2.5.0.md) for the rename, the [RDCM 2.4.0 notes](releases/v2.4.0.md) for RD Gateway and mRemoteNG import, the [2.3.0 notes](releases/v2.3.0.md) for RDCMan import, the [2.2.0 notes](releases/v2.2.0.md) for the Microsoft Store package, the [2.1.0 notes](releases/v2.1.0.md) for working with many sessions, the [2.0.2 notes](releases/v2.0.2.md) and [2.0.1 notes](releases/v2.0.1.md) for their fixes and the [2.0.0 notes](releases/v2.0.0.md) for everything new since 1.5.3.

RDPlex installs for your Windows account only, without administrator rights, into `%LOCALAPPDATA%\Programs\RDCM`, and adds **RDPlex** to the Start menu (no desktop shortcut) and to **Settings > Apps > Installed apps**. Nothing else on the computer changes: no services, firewall rules, saved credentials, or policies.

Requirements: 64-bit Windows 10 or 11 with the built-in Remote Desktop client (`mstscax.dll`), and the **.NET 10 Desktop Runtime (x64)** from <https://dotnet.microsoft.com/download/dotnet/10.0>. The installer checks for the runtime first and stops with a message if it's missing.

- **Upgrade**: open the newer MSI. If RDPlex is running, the installer asks you to close it; **Ignore** asks RDPlex to close itself (it asks before disconnecting open sessions and is never forcibly terminated). Installing an older version over a newer one is refused with an explanation. If an upgrade fails or is cancelled, the previous version stays installed and working. Rarely, a failure at the very end leaves an extra entry for the version that failed in **Installed apps**, because Windows Installer can't remove a per-user registration without administrator rights; uninstall that entry, and the working version stays in place.
- **Repair**: in Control Panel > **Programs and Features**, right-click RDPlex and choose **Repair** to restore missing or damaged program files.
- **Uninstall**: **Settings > Apps > Installed apps > RDPlex > Uninstall** removes the program files, the shortcut, and the installer's own registry key (`HKCU\Software\RDPlex\Installer`; `HKCU\Software\RDCM\Installer` in 2.4 and older).

The installer leaves all data under `%LOCALAPPDATA%\RDCM` in place, including connections, preferences, templates, and recovery points. Before upgrading, export your connections and keep a separate backup of that directory. Older RDCM versions can discard resource restrictions when saving. See the [1.2.0 upgrade and recovery notes](releases/v1.2.0.md#upgrade-and-recovery).

Windows may show an Unknown Publisher or SmartScreen warning for the unsigned MSI. On Windows 11 with **Smart App Control** on, an unsigned app can be blocked, with no way to let that one app through; the Store version is signed and should run there. Compare the file's SHA-256 with the published checksum and keep Windows security protections enabled. The [FAQ](FAQ.md#windows-warns-me-about-the-installer-is-it-safe) explains both, with Microsoft's own pages.

### Upgrading from RDCM

RDCM was renamed RDPlex in 2.5 ([TD-14](TECHNICAL-DECISIONS.md#td-14-rename-to-rdplex-and-the-source-layout)). Your connections and settings stay where they are, because the data folders keep their names.

- **MSI:** open the RDPlex MSI over RDCM 2.4 or older, as for any upgrade. It keeps every connection and setting (the data folder is still `%LOCALAPPDATA%\RDCM`), replaces `RDCM.exe` and the **RDCM - Remote Connection Manager** Start menu shortcut with `RDPlex.exe` and **RDPlex**, and leaves one entry, **RDPlex**, in **Installed apps**. A taskbar pin of `RDCM.exe` stops working: pin RDPlex again from the Start menu.
- **ZIP:** extract the RDPlex ZIP to a new folder and run `RDPlex.exe`, then delete the old folder. The data folder is the same, so your connections are there.
- **Microsoft Store:** the update keeps the same package and its `%USERPROFILE%\.rdcm` folder; its name in Start changes to RDPlex.

The install folder stays `%LOCALAPPDATA%\Programs\RDCM`, and workspace backups (`.rdcmbackup`) and exports made by RDCM work as before.

### Microsoft Store

Get RDPlex from its [Microsoft Store page](https://apps.microsoft.com/detail/9NQ3HGJ5HB60) ([how it's published](STORE-SUBMISSION.md)). It has RDPlex 2.5.0 since 22 December 2026 (2.2.0, under the old name **RDCM - Remote Connection Manager**, before that); a new GitHub release can reach the Store some days later. The Store version is the same RDPlex, signed by Microsoft and updated by the Store. It includes the .NET runtime, so there's nothing else to install, and .NET security fixes arrive with RDPlex's own Store updates.

- **From a terminal:** `winget install 9NQ3HGJ5HB60 -s msstore` installs the Store version with Windows Package Manager (add `--accept-package-agreements --accept-source-agreements` to skip the prompts). It installs whatever the Store has at the time: RDPlex 2.5.0 since 22 December 2026. `winget show --id 9NQ3HGJ5HB60 --source msstore` shows the listing it will use (it reports the version as Unknown). The GitHub MSI isn't in winget's own repository.
- **Data:** the Store version keeps connections, preferences, templates, recovery points and the diagnostic log in `%USERPROFILE%\.rdcm`, because Windows deletes a Store app's own AppData files when it's removed. Removing the Store app leaves that folder in place ([TD-12](TECHNICAL-DECISIONS.md#td-12-microsoft-store-package-and-where-it-keeps-data)).
- **Moving from the MSI:** close the MSI version, then install the Store version and start it. The first time, it copies everything in `%LOCALAPPDATA%\RDCM` to `%USERPROFILE%\.rdcm`, checks each file and leaves the original as it was. If the copy fails, nothing is created, RDPlex says so and closes, and the next start tries again. After that the two versions keep separate folders, so uninstall the MSI once you're happy; its data stays where it was.
- **Going back:** export your connections from the Store version (**Export connections…** in the **…** menu on Home, RDPlex JSON) and import that file into the MSI version with **Import connections…**.

### No-install ZIP

From RDCM 2.3, each release also publishes `RDPlex-<version>-win-x64.zip` (`RDCM-<version>-win-x64.zip` up to 2.4.0) with its own SHA-256 checksum ([F4](FEATURE-BACKLOG.md), [TD-07](TECHNICAL-DECISIONS.md#td-07-installer-and-distribution)); 2.2 and older publish only the MSI. The archive contains exactly the four program files the MSI installs: `RDPlex.exe`, `RDPlex.dll`, `RDPlex.deps.json` and `RDPlex.runtimeconfig.json`. The app icon is built into `RDPlex.exe`, so there is no separate icon file. Each build checks that the ZIP's files are byte-identical to the MSI's. Like the MSI, the ZIP is **unsigned**, so Windows may show an Unknown Publisher or SmartScreen warning when you start `RDPlex.exe`; compare the checksum first.

- **Choose the MSI** for everyday use: Start menu entry, upgrades, repair, uninstall from **Installed apps**, and a check for the .NET runtime before anything is installed.
- **Choose the ZIP** to try RDPlex without installing it, or where you can't run installers. Extract it to a folder you own and run `RDPlex.exe`. You update it by replacing the folder and remove it by deleting the folder. There's no Start menu entry or uninstall entry.
- **Runtime:** the ZIP has the same requirements as the MSI, including the .NET 10 Desktop Runtime (x64), but nothing checks for the runtime in advance. If it's missing, Windows shows a prompt to download it when you start `RDPlex.exe`.
- **Shared data:** both builds keep connections, preferences, templates and recovery points in `%LOCALAPPDATA%\RDCM` for your Windows account, never in the program folder. A ZIP copy and an installed copy therefore use the same data, and deleting the ZIP folder leaves that data in place. Don't run a newer and an older version against the same data without the backup described above.

## Build and run from source

Open `src\RDPlex\RDPlex.csproj` in Visual Studio, or run:

```powershell
dotnet run --project .\src\RDPlex\RDPlex.csproj
```

Requires Windows, the .NET 10 SDK, and the registered Windows Remote Desktop ActiveX component (`mstscax.dll`). To build the installer (WiX Toolset v7 is restored from NuGet; see [Releasing](#releasing)):

```powershell
dotnet build .\installer\RDCM.Installer.wixproj -c Release
```

The MSI is written to `installer\bin\x64\Release\RDPlex-<version>-win-x64.msi`.

### Demo mode

To try RDPlex with fictional connections in a temporary folder, without your own data, start `RDPlex.exe --demo`, or from source `dotnet run --project .\src\RDPlex\RDPlex.csproj -- --demo`. See [Demo mode](USER-GUIDE.md#demo-mode).

## Verification

Run the built-in, dependency-free model and persistence checks with:

```powershell
dotnet run --project .\tests\RDPlex.Tests\RDPlex.Tests.csproj
```

On your own PC, you can also build and then run `.\tests\RDPlex.Tests\bin\<Configuration>\net10.0-windows\RDPlex.Tests.exe` directly, as [CONTRIBUTING.md](../CONTRIBUTING.md#run-the-checks) describes. The suite runs without contacting an RDP host. It checks that saved connections and settings contain no password or credential fields. It exercises connection migration and recovery, workspace changes, keyboard routing, WPF windows, the native control and scripted session failures. The runner reports display checks it skips when monitors with different scaling are unavailable. See [local release checks](ARCHITECTURE.md#local-release-checks-14-december-2026) for both build configurations and the remaining manual work.

## Releasing

1. **Version.** Set `<Version>` in `Directory.Build.props`, the only place it is defined; the executable, **Copy details**, the MSI, and Add/Remove Programs all use it. The product name, publisher, and copyright are there too. Every release needs a higher `major.minor.patch` version. Never change only a fourth part: Windows Installer ignores it, so `1.0.0.1` and `1.0.0` count as the same version and either one silently replaces the other (same-version rebuilds are allowed), with no downgrade protection in either direction.
2. **Build** the MSI (see above). The build always republishes RDPlex from clean for win-x64 (framework-dependent), fails if the publish output gains or loses a file compared with the reviewed list (`RdcmShippedFile` in `installer\RDCM.Installer.wixproj`), and runs Windows Installer validation. Two builds of the same commit contain identical program files; the MSI files differ only in their generated product and package codes and timestamps.
3. **Sign** (when a code-signing certificate is available). No certificate, key, or password belongs in this repository.

   ```powershell
   dotnet build .\installer\RDCM.Installer.wixproj -c Release -p:SigningCertificateThumbprint=<SHA-1 thumbprint> -p:TimestampUrl=<RFC 3161 timestamp URL>
   ```

   `RDPlex.exe` and `RDPlex.dll` are signed before packaging, then the MSI is signed. The optional pipeline uses SHA-256, RFC 3161 timestamping, and `signtool verify /pa`. `signtool.exe` comes from the Windows SDK. Pass `-p:SignToolPath=<path>` if it isn't on `PATH`. Signing is optional for RDPlex releases.
4. **Test the MSI** before publishing it: a clean install, an upgrade from the previous release with connections present, uninstall (connections kept) and reinstall, an older version being refused, an upgrade while RDPlex is running, and a connection to a real server from the installed build.
5. **Publish** the MSI and the no-install ZIP, each with its `.sha256` file. The main CI workflow builds both for every candidate (artifact `RDPlex-<version>-windows-release-candidate`) and checks that the ZIP's four files match the MSI's own, from an administrative extraction.

Rules for `installer\Package.wxs`:

- Never change the `UpgradeCode`; it identifies RDPlex across versions.
- Upgrades install the new version first and remove the previous one afterwards (`afterInstallFinalize`). A per-user install has no administrator rights, and Windows Installer can't roll back product registration in that mode, so removing the previous version first would leave it orphaned (files without an Add/Remove Programs entry) whenever an upgrade failed.
- Because both versions are briefly installed together, every file has its own component. Never change a component's GUID while its file keeps its name and folder; give a new file a new component with a new GUID; when a file is dropped, delete its component, and the file is removed with the previous version.
- During an upgrade, files of an equal version are replaced too (`REINSTALLMODE` `emus`), so a rebuilt package of the same version installs its own binaries.
- Keep user data out of the package: nothing in `%LOCALAPPDATA%\RDCM` may be authored, so installs, upgrades, and uninstalls never touch it.

The installer is built with WiX Toolset v7: `WixToolset.Sdk` (its version is fixed by the `Sdk="WixToolset.Sdk/7.0.1"` attribute in the project file; NuGet lock files don't cover MSBuild SDKs, so its hash isn't verified) and `WixToolset.Util.wixext` and `WixToolset.Netfx.wixext` (versions and hashes pinned in `installer\packages.lock.json`). Their binaries are provided under the Open Source Maintenance Fee EULA, accepted in the project file (`AcceptEula`). That fee applies to revenue-generating use by organisations with an annual gross revenue of US$10,000 or more; check whether it applies before distributing commercially. The MSI includes WiX's own custom-action binaries (closing a running RDPlex and checking for the .NET runtime), which the licence allows to be redistributed with its notices. RDPlex itself has no NuGet runtime dependencies.

## Licences

RDPlex's original source code is available under the [MIT License](../LICENSE). The Windows Remote Desktop components supplied by Windows and the WiX installer toolchain retain their own terms. See the [v1.0.0 stable release notes](releases/v1.0.0.md) for automated test evidence, maintainer-reported manual validation, download verification and the unsigned-installer limitation.
