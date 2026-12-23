# RDPlex

[![Windows build and validation](https://github.com/behnamfaghih/RDPlex/actions/workflows/first-source-release.yml/badge.svg?branch=main)](https://github.com/behnamfaghih/RDPlex/actions/workflows/first-source-release.yml)

**RDPlex (formerly RDCM) keeps your Windows Remote Desktop connections in one window, opens every session in a tab, and leaves signing in to Windows.**

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/overview-dark.png">
  <img src="docs/screenshots/overview-light.png" alt="RDPlex's Home with favourites as cards, groups and pinned saved views at the left, every connection with its address, group and environment, and four branch office computers open in tabs">
</picture>

## What sets it apart

- **Home and sessions in one row of tabs.** Favourites, groups and every connection are on Home, and each session has its own tab, as in a browser. RDPlex hosts the Windows Remote Desktop control itself: no separate mstsc windows, a window of its own for any session when you want one, full screen on one monitor or across all of them, and your last set of sessions back at startup if you ask.
- **Bring your connections over.** Import RDCMan `.rdg` and mRemoteNG files with their groups, and `.rdp` files. You review every import before it's saved, and RDPlex never keeps or decrypts the passwords those files may hold.
- **RD Gateway per connection.** Reach computers behind a Remote Desktop Gateway, with bypass for local addresses and one shared sign-in when you want it.
- **No passwords in RDPlex.** Windows Security signs you in and can remember the sign-in. RDPlex never stores, shows or logs a password, and its saved files hold none.
- **Recover in the same tab.** A failed tab says what went wrong, **Check connection** tests the name and port (for many connections at once too), **Reconnect when it's available** waits until the computer answers, and **Wake and reconnect** wakes it first with Wake-on-LAN.
- **Changes you can review, undo and back up.** Imports and bulk edits show what will change and save a recovery point first, `Ctrl+Z` undoes the last connection change, and one backup file, encrypted if you like, holds your connections, templates, saved views and preferences.

RDPlex is keyboard-first (**Go to…**, `Ctrl+Shift+P`, reaches every connection, session and command), labels Production connections and asks before connecting to them, follows Windows High Contrast and Windows' text size, and draws sharply on every monitor's scale ([accessibility](docs/ACCESSIBILITY.md)). It's free, open source and has no cloud service, telemetry or third-party runtime dependency.

## Install

<a href="https://apps.microsoft.com/detail/9NQ3HGJ5HB60"><picture><source media="(prefers-color-scheme: dark)" srcset="https://get.microsoft.com/images/en-us%20light.svg"><img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get it from Microsoft"></picture></a>

The **Microsoft Store** version is signed by Microsoft, updated by the Store and includes the .NET runtime. It has RDPlex 2.5.0 since 22 December 2026; a GitHub release can reach the Store a few days later. Or install the MSI from GitHub:

1. Install the **.NET 10 Desktop Runtime (x64)** from <https://dotnet.microsoft.com/download/dotnet/10.0>. RDPlex runs on 64-bit Windows 10 and 11 with the built-in Remote Desktop client.
2. Download `RDPlex-<version>-win-x64.msi` and its SHA-256 checksum from the [latest release](https://github.com/behnamfaghih/RDPlex/releases/latest), and compare the checksum.
3. Open the MSI. It installs for your Windows account only, without administrator rights, and adds RDPlex to the Start menu.

RDCM was renamed RDPlex in 2.5, and your connections, settings and data carry over ([upgrading from RDCM](docs/INSTALL.md#upgrading-from-rdcm)).

The installer is **unsigned**, so Windows may show an Unknown Publisher or SmartScreen warning, and Smart App Control in Windows 11 can block unsigned apps ([what to do](docs/FAQ.md#smart-app-control-blocks-rdplex-what-can-i-do)). The Store version is signed. Each release also has a no-install ZIP for trying RDPlex without installing. Upgrading, uninstalling, the ZIP and building from source are in [Install, upgrade and build](docs/INSTALL.md).

## Quick start

1. Start **RDPlex** from the Start menu.
2. Add your computers: **Import** reads RDCMan, mRemoteNG and `.rdp` files (up to 1,000 connections at once) or an RDPlex export; **New connection** (`Ctrl+N`) adds one; **Add several connections…** takes a list or a range such as `web[01-12].example.com`.
3. Double-click a connection, or select it and press `Enter`. Windows asks you to sign in, and the desktop opens in a tab.
4. Press `Ctrl+Shift+P` for **Go to…** and `F1` for every keyboard shortcut.

To look around with fictional connections first, start `RDPlex.exe --demo` (from source: `dotnet run --project .\src\RDPlex\RDPlex.csproj -- --demo`). The demo uses a temporary folder, never your own data, and simulates a failure and its recovery.

## Learn more

- [FAQ](docs/FAQ.md): passwords, SmartScreen and Smart App Control, moving from other tools, RD Gateway, Windows versions, backups and uninstalling
- [User guide](docs/USER-GUIDE.md): every feature, from importing, RD Gateway and tags to display settings, full screen and the diagnostic log
- [Coming from mstsc](docs/USER-GUIDE.md#coming-from-mstsc) · [Coming from RDCMan](docs/USER-GUIDE.md#coming-from-rdcman) · [Coming from mRemoteNG](docs/USER-GUIDE.md#coming-from-mremoteng)
- [Screenshots](docs/screenshots/README.md): every main surface in the dark and light themes
- [Install, upgrade and build](docs/INSTALL.md): the MSI, the no-install ZIP and the Microsoft Store, upgrades and removal, building, checking and releasing
- Release notes: [2.8.0](docs/releases/v2.8.0.md) is the current release ([all notes](docs/releases/)).
- Design: [architecture](docs/ARCHITECTURE.md) · [product vision](docs/PRODUCT-VISION.md) · [roadmap](docs/ROADMAP.md) · [feature backlog](docs/FEATURE-BACKLOG.md) · [UI and UX](docs/UI-UX-DESIGN.md) · [technical decisions](docs/TECHNICAL-DECISIONS.md) · [Definition of Done](docs/DEFINITION-OF-DONE.md)
- [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Code of conduct](CODE_OF_CONDUCT.md)

## License

RDPlex's source code is available under the [MIT License](LICENSE). The Windows Remote Desktop components and the WiX installer toolset keep their own terms ([licences](docs/INSTALL.md#licences)).
