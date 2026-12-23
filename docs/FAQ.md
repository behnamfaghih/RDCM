# RDPlex FAQ

Short answers to the questions people ask most. The [user guide](USER-GUIDE.md) has the details, and [Install, upgrade and build](INSTALL.md) covers installing.

- [Is it really free?](#is-it-really-free)
- [Windows warns me about the installer. Is it safe?](#windows-warns-me-about-the-installer-is-it-safe)
- [Smart App Control blocks RDPlex. What can I do?](#smart-app-control-blocks-rdplex-what-can-i-do)
- [Does RDPlex store my passwords?](#does-rdplex-store-my-passwords)
- [Does RDPlex send anything anywhere?](#does-rdplex-send-anything-anywhere)
- [How do I move from RDCMan, mRemoteNG or mstsc?](#how-do-i-move-from-rdcman-mremoteng-or-mstsc)
- [Does it work with RD Gateway?](#does-it-work-with-rd-gateway)
- [Which versions of Windows does it run on?](#which-versions-of-windows-does-it-run-on)
- [Where is my data, and how do I back it up?](#where-is-my-data-and-how-do-i-back-it-up)
- [How do I uninstall it?](#how-do-i-uninstall-it)
- [What doesn't it do?](#what-doesnt-it-do)
- [How do I report a problem or help?](#how-do-i-report-a-problem-or-help)

## Is it really free?

Yes. RDPlex is open source under the [MIT License](../LICENSE), with no paid edition, ads, account or data collection, and it's meant to stay that way.

## Windows warns me about the installer. Is it safe?

The simplest answer is the [Microsoft Store version](https://apps.microsoft.com/detail/9NQ3HGJ5HB60): it's the same RDPlex, signed by Microsoft, and SmartScreen doesn't warn about apps from the Store. It can be some releases behind GitHub (see below).

The MSI and the no-install ZIP on GitHub aren't code-signed, because a signing certificate costs money and RDPlex doesn't have one. SmartScreen may therefore show **Windows protected your PC**, and Windows may name an unknown publisher. The warning says that Windows doesn't know the file, not that something was found in it. Each new version of an unsigned file starts again without a reputation, so it can come back with every release ([Microsoft: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation), read on 23 December 2026). An organisation can block such files altogether.

What you can check before you choose **Run anyway**:

- Each release publishes a SHA-256 checksum next to every file. Compare it before you run anything:

  ```powershell
  Get-FileHash .\RDPlex-*-win-x64.msi -Algorithm SHA256
  ```

- Releases are built from this repository by GitHub Actions, in public.
- The MSI installs for your Windows account only, without administrator rights, and changes nothing else on the computer: no services, firewall rules, saved credentials or policies.

The Store version is also updated by the Store and includes the .NET runtime. It has RDPlex 2.5.0 since 22 December 2026; a new GitHub release can reach the Store some days later. The first time it starts, it copies your connections and settings from the MSI version ([moving from the MSI](INSTALL.md#microsoft-store)). You can also [build RDPlex yourself](INSTALL.md#build-and-run-from-source).

## Smart App Control blocks RDPlex. What can I do?

Get RDPlex from the [Microsoft Store](https://apps.microsoft.com/detail/9NQ3HGJ5HB60). That version is signed, so Smart App Control should let it run. The Store has RDPlex 2.5.0 since 22 December 2026. If you already use a newer version from GitHub, wait until the Store has it too: an older version can't read everything that a newer one saves.

Smart App Control is a part of Windows 11 that is stricter than SmartScreen. When Microsoft's service can't tell whether an app is safe, it looks for a valid signature, and it blocks an app that has none. The MSI and the ZIP from GitHub have none. There's no **Run anyway**: Microsoft says that a single app can't be let through ([Microsoft: Smart App Control questions](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/smart-app-control-frequently-asked-questions), read on 23 December 2026).

To see whether it's on, open **Settings > Windows Security > App and Browser Control** and look for **Smart App Control**: **On**, **Evaluation** or **Off** ([Microsoft: overview](https://learn.microsoft.com/en-us/windows/apps/develop/smart-app-control/overview)). Please don't turn it off for RDPlex: that takes the protection away from everything else on the computer too.

## Does RDPlex store my passwords?

No. A connection list that holds passwords is worth stealing, so RDPlex leaves sign-in to Windows. RDPlex has no password box and never stores, shows or logs a password. Its saved files, exports, backups and diagnostic log hold none.

When a computer needs a sign-in, Windows asks for it in its own **Windows Security** window, exactly as Remote Desktop Connection (mstsc) does. Its **Remember me** box is ticked by default. If you keep it ticked, Windows saves the sign-in in Credential Manager (as `TERMSRV/<computer>`) and reuses it for a computer whose identity Windows can verify (a trusted certificate or Kerberos); for other computers you sign in on the remote computer's own sign-in screen. RDPlex never sees the saved sign-in. To remove one, open **Control Panel > Credential Manager > Windows Credentials**; Remote Desktop Connection uses the same entries, so remove only the ones you no longer need. If your organisation turns on the policy *Do not allow passwords to be saved*, or RDPlex can't read that policy, the offer to remember is turned off.

Imports never take passwords: a password or saved sign-in in an `.rdp`, RDCMan or mRemoteNG file is left behind, and the review lists it as not imported.

## Does RDPlex send anything anywhere?

RDPlex itself doesn't. There's no telemetry, analytics, crash reporting, update check or account. (Windows itself may send a crash report to Microsoft, depending on your Windows diagnostic settings, as it does for any app; for the Store version, Microsoft can pass such reports to the developer, as the privacy policy explains.) RDPlex connects only to the computers you open, and their RD Gateway. **Check connection** and **Reconnect when it's available** contact a computer's Remote Desktop port only when you ask. **Wake** sends a Wake-on-LAN packet on your network, only when you ask. See the [privacy policy](../store/privacy-policy.md).

## How do I move from RDCMan, mRemoteNG or mstsc?

Use **Import connections…** and pick the files. Every import shows a review of what will be added or skipped, and why, before anything is saved, and RDPlex saves a recovery point first.

- **RDCMan:** `.rdg` files from RDCMan 2.7 or later. RDPlex takes server names, display names, the ports the file stores and the group tree. It doesn't take credentials, smart groups, or display and local resource settings, and a server behind an RDCMan gateway is skipped with the reason. [Coming from RDCMan](USER-GUIDE.md#coming-from-rdcman)
- **mRemoteNG:** `confCons.xml` from mRemoteNG 1.75 or later. RDPlex takes Remote Desktop connections with their folders, ports, user names, descriptions and, when you choose it, the RD Gateway. SSH, VNC and other protocols are listed as skipped. A file with full-file encryption has to be exported from mRemoteNG without it first. [Coming from mRemoteNG](USER-GUIDE.md#coming-from-mremoteng)
- **mstsc:** `.rdp` files, several at once. RDPlex takes the computer, port and user name (and, if you choose, the RD Gateway), and lists the settings it didn't apply. For one-off connections, **Quick Connect** (`Ctrl+Shift+N`) works like mstsc's box. RDPlex uses the same Windows Remote Desktop control as mstsc, so the connection itself behaves as it does there. [Coming from mstsc](USER-GUIDE.md#coming-from-mstsc)

One import takes up to 1,000 connections from these files. **Export connections…** writes RDPlex JSON, a spreadsheet inventory, or one `.rdp` file per connection that mstsc opens, all without passwords.

## Does it work with RD Gateway?

Yes, from RDCM 2.4, per connection: the gateway's name and port, bypass for local addresses, and one shared sign-in when you want it. Windows handles the gateway sign-in. A gateway from an imported `.rdp` or mRemoteNG file is added only when you choose **Add with its RD Gateway** in the review. Templates, bulk edit and Quick Connect don't set a gateway. [RD Gateway](USER-GUIDE.md#rd-gateway)

## Which versions of Windows does it run on?

64-bit Windows 10 and Windows 11, with Windows' built-in Remote Desktop client. The MSI and the ZIP need the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0); the installer checks for it. The [Store version](https://apps.microsoft.com/detail/9NQ3HGJ5HB60) includes the runtime and needs Windows 10 version 2004 or later.

RDPlex is developed and tested on Windows 11, and its automated checks run on Windows Server 2022 in CI. Windows 10 isn't part of regular testing, so please report anything that doesn't work there. There's no Arm64 build, and RDPlex hasn't been tested on Windows on Arm.

## How fast does it start, and how much memory does it use?

Measured on one PC (Intel Core i7-13650HX, 32 GB of memory, Windows 11 Pro) on 23 December 2026 with a build made after 2.7.0, eight connections in the list and no open session:

- **Start:** usually 1.2 seconds until the window answers, between 0.8 and 1.5 seconds in 10 starts. The first start before them took 1.4 seconds.
- **Memory:** 84 MB after 10 seconds, as in Task Manager's **Memory** column. With what it shares with other programs, it's 188 MB.

Your PC will differ, and each open session adds to it. [Measure-RdcmStartup.ps1](../.github/scripts/Measure-RdcmStartup.ps1) does the measuring, if you want to compare.

## Where is my data, and how do I back it up?

Everything RDPlex saves is in one folder for your Windows account:

- MSI, ZIP or a build from source: `%LOCALAPPDATA%\RDCM`
- Microsoft Store version: `%USERPROFILE%\.rdcm`

It holds your connections, preferences, templates, saved views, recovery points and, only if you turn it on, the diagnostic log. RDPlex never writes to its program folder. RDPlex was called RDCM before 2.5, and the folders keep that name.

The simplest full backup is a copy of that folder made while RDPlex is closed. **Back up workspace** writes one checked `.rdcmbackup` file instead, with your connections, templates, saved views, favourites and portable preferences, but not recovery points; notes are left out unless you include them. Without a passphrase the file isn't encrypted, so keep it private; **Protect with a passphrase** (2.5 and later) encrypts it. Restoring a whole backup is a manual procedure for an empty workspace that needs a source checkout and the .NET 10 SDK, and it restores into the MSI and ZIP folder ([workspace backup](workspace-backup.md)). To copy connections to another PC, **Export connections…** (RDPlex JSON) and **Import connections…** there are simpler.

## How do I uninstall it?

- **MSI:** **Settings > Apps > Installed apps** (**Apps & features** on Windows 10) **> RDPlex > Uninstall** (**RDCM - Remote Connection Manager** in 2.4 and older).
- **ZIP:** close RDPlex and delete its folder.
- **Microsoft Store:** uninstall it like any Store app (it was listed as **RDCM - Remote Connection Manager** before the 2.5.0 update).

Uninstalling keeps your data folder, so a reinstall picks up where you left off. To remove everything, also delete the data folder above (both folders if you moved from the MSI to the Store version), and remove the sign-ins Windows remembered that you no longer need from **Credential Manager > Windows Credentials**: `TERMSRV/<computer>` entries, and entries named after an RD Gateway. Remote Desktop Connection shares these entries, so keep the ones it still uses. Windows also keeps RDPlex's taskbar jump list, which shows connection names, in your profile; delete your connections in RDPlex before uninstalling to empty it.

## What doesn't it do?

- **Other protocols:** RDPlex is for Windows Remote Desktop (RDP) only: no SSH, VNC, Telnet or web consoles.
- **Other platforms:** Windows only. It hosts Windows' own Remote Desktop control, which doesn't exist on macOS or Linux.
- **Other languages:** the interface is in English only.
- **Passwords and vaults:** RDPlex doesn't store passwords or connect to password managers; Windows remembers sign-ins.
- **Teams and sync:** there's no shared connection list, account or cloud sync. Export and import move connections between PCs.
- **A few session features** aren't available: choosing particular monitors for full screen (one or all monitors work) and a Send Ctrl+Alt+Del command. A session can have a window of its own from 2.6 ([user guide](USER-GUIDE.md#the-window-and-sessions)).
- **Black bars in full screen:** in full screen across all monitors, a host that lays out a single monitor first shows the desktop the session had in its tab; RDPlex then asks it once to fill the monitor. A host that refuses display updates keeps the tab's size, centred with black bars around it. For such a host, choose a fixed resolution matching the monitor in the connection's **Display** settings ([user guide](USER-GUIDE.md#coming-from-mstsc)).

The [feature backlog](FEATURE-BACKLOG.md) lists what's planned, deferred and ruled out.

## How do I report a problem or help?

Open an [issue](https://github.com/behnamfaghih/RDPlex/issues/new/choose) with the bug or feature form, and remove host names, user names and addresses from anything you paste. Security problems go to [private reporting](../SECURITY.md). To contribute code or docs, start with [CONTRIBUTING.md](../CONTRIBUTING.md).
