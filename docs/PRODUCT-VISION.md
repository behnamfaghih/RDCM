# RDPlex product vision

> Planning document · reviewed 12 December 2026 against RDCM 1.5.3 · companion documents: [Feature backlog](FEATURE-BACKLOG.md), [UI and UX design](UI-UX-DESIGN.md), [Technical decisions](TECHNICAL-DECISIONS.md), [Roadmap](ROADMAP.md), [Definition of Done](DEFINITION-OF-DONE.md)

## Vision

RDPlex is a fast, calm and trustworthy home for the Remote Desktop connections a technical person uses every day. It finds any saved server in a keystroke, opens it in a tab that stays sharp on every monitor, explains clearly what went wrong when a connection fails, and never loses or leaks the user's data.

It stays small on purpose. It is a Windows-native RDP connection manager, not a remote-access platform, and it aims to beat larger commercial tools on the things people do dozens of times a day.

## Who it is for

| Audience | Typical inventory | What matters most |
|---|---|---|
| Software developers | 5–30 dev boxes, build agents and test VMs | Connecting fast, laptop plus external monitor at different scaling, little setup |
| System administrators and infrastructure engineers | 100–1,000 servers | Finding, organising and changing many profiles safely; moving in from other tools |
| IT support engineers | Many short-lived sessions | Quick Connect, clear failure reasons, reconnecting while a machine restarts |
| DevOps engineers | Servers spread across environments | Telling production from test at a glance, avoiding mistakes |
| Technical power users | A home lab | A light, free tool that stays out of the way |

**How needs change with scale** (used to rank the [backlog](FEATURE-BACKLOG.md)):

| Connections | Daily frustration | What RDPlex needs |
|---|---|---|
| 10 | Typing the same details, password prompts | Quick setup, Quick Connect, fewer prompts |
| 100 | Finding the right server, remembering which one is production | Search, favourites, recents, environment labels |
| 500 | Re-organising, duplicates, many open tabs | Bulk edit, duplicate detection, tab overflow, saved views |
| 1,000 | Startup and list speed, moving in from another tool, data safety | Virtualised lists, measured performance, safe import, recovery points |

## Product principles

1. **Daily work first.** The common path (find, connect, switch, recover) gets the most attention, and every command is reachable from the keyboard.
2. **Windows owns security.** Sign-in goes through Windows Security. RDPlex never collects, stores, logs or exports passwords.
3. **Never lose data.** Saves are atomic, changes are previewed, recovery points come before risky operations, and data written by a newer version is never silently overwritten.
4. **Native and light.** WPF, .NET and supported Windows APIs only. No third-party runtime code.
5. **Accessible by design.** Keyboard, Narrator, High Contrast and mixed-DPI monitors are requirements, not polish ([ACCESSIBILITY.md](ACCESSIBILITY.md)).
6. **Calm and professional.** Restrained visuals where colour carries meaning (state, environment, errors) rather than decoration.
7. **Maintainable by one person.** Reuse the existing architecture, add no speculative abstractions, and keep scope honest.

## Non-negotiable constraints

| Constraint | How it is upheld |
|---|---|
| Completely free and open source (MIT) | [LICENSE](../LICENSE) |
| Zero third-party runtime dependencies | No NuGet runtime packages; only `Microsoft.NETCore.App` and `Microsoft.WindowsDesktop.App` ([TD-08](TECHNICAL-DECISIONS.md#td-08-dependency-compliance)) |
| No new third-party build or test dependencies | Tests use the built-in `RDPlex.Tests` runner; WiX is the only third-party build tool and is not extended |
| No external UI frameworks, component libraries or icon packages | WPF styles in `Themes/`; icons from the in-box Segoe Fluent Icons font (Segoe MDL2 Assets on Windows 10) |
| No required external executables | The app starts no external process |
| No cloud services, subscriptions, paid APIs, accounts or telemetry | RDPlex makes no network connection except the Remote Desktop session and user-requested reachability checks |
| No application-managed password storage | An automated check fails if a credential field appears in saved data |
| No unnecessary background services | Nothing runs when RDPlex is closed; no background polling |
| .NET 10, WPF and Windows-native architecture | Preserved; changes reuse the existing partial-class layout and stores |
| Compatibility with existing saved data and upgrade paths | Additive data changes only, newer-data protection, checkpoints ([TD-01](TECHNICAL-DECISIONS.md#td-01-forward-compatible-saved-data)) |
| Lightweight and maintainable by one person | Stage-sized work with a [Definition of Done](DEFINITION-OF-DONE.md) |

## Scope

**In scope:** saved RDP connection profiles and their organisation; sessions in tabs through the Windows Remote Desktop ActiveX control; import, export, backup and recovery of local data; diagnostics that help users fix failed connections.

**Permanently out of scope:** other protocols (SSH, VNC and so on), a password vault, cloud sync, accounts, team permissions, relays, telemetry, plugins and scripting, RemoteApp window management, and platforms other than Windows. The reasons are recorded in the [backlog's rejected list](FEATURE-BACKLOG.md#rejected-and-out-of-scope).

## Where RDCM stands today (1.5.3)

Confirmed in the code:
- Profiles with host, port, username, one group, notes and up to 20 tags; per-profile clipboard, drive, printer and microphone redirection.
- Ranked multi-word search with `tag:`, `group:`, `fav:`, `recent:`, `host:` and `port:` qualifiers; favourites; 10 recents; saved views; a compact list; the **Go to…** command palette with a Sessions mode; private Quick Connect.
- One tab per profile; fit-to-tab or fixed resolution; per-monitor DPI with a single display update after a move; classified failures with **Try again** and redacted **Copy details**.
- Atomic saves, `.bak` recovery, five recovery points, previews before import and restore, and an export-only workspace backup ([workspace-backup.md](workspace-backup.md)).
- System, Light, Dark and High Contrast themes; a per-user MSI with downgrade protection.

The largest gaps are migration from other tools, full screen, a password prompt on every connection, multi-profile editing, and a GitHub presence that undersells the app. They are prioritised in the [roadmap](ROADMAP.md).

## Market context

Researched 11 December 2026 from vendor documentation and public issue trackers. Paid-only capabilities are marked.

| Product | Focus | Patterns worth learning from | Relevant limits |
|---|---|---|---|
| [RDCMan](https://learn.microsoft.com/en-us/sysinternals/downloads/rdcman) (Sysinternals, free) | Classic RDP manager | Reconnect group that retries until a host is back; credential inheritance; bulk add by pattern | Blurry at 125% scaling ([Q&A](https://learn.microsoft.com/en-gb/answers/questions/1168012/sysinternals-remote-desktop-connection-manager-sca)); `.rdg` parsing once had an XML external-entity flaw (CVE-2020-0765) |
| [Royal TS](https://royalapps.com/ts/win/features-all) (commercial) | Multi-protocol manager | Credentials referenced by name; imports from RDCMan, `.rdp` and mRemote | V7 has [no mixed-DPI support](https://community.royalapps.com/t/run-royal-ts-on-high-dpi-displays/273); free mode capped at 10 connections ([licensing](https://community.royalapps.com/t/licensing-faqs/213)) |
| [Devolutions RDM](https://docs.devolutions.net/rdm/overview-of-devolutions-rdm/compare-editions/) (freemium) | Enterprise manager, 60+ entry types | Named reconnect policies; references to Windows Credential Manager entries | Startup and memory complaints; the DPI workaround is to run DPI-unaware ([KB](https://docs.devolutions.net/rdm/kb/troubleshooting-articles/high-dpi-issue/)); team features are paid |
| [mRemoteNG](https://github.com/mRemoteNG/mRemoteNG/releases) (GPL) | Multi-protocol manager | Imports `.rdp`, `.rdg` and PuTTY; per-property inheritance | No stable release since 2019; many DPI and focus issues |
| [1Remote](https://1remote.github.io/usage/launcher/basic/) (GPL, WPF) | Launcher-style manager | Alt+M launcher sorted by recent use; `#tag` search; TCP check before connecting | Mixed DPI marked won't-fix ([#1143](https://github.com/1Remote/1Remote/issues/1143)); passwords only obfuscated ([security](https://1remote.github.io/usage/database/security/)) |
| [MobaXterm](https://mobaxterm.mobatek.net/download.html) (freemium) | SSH-first toolbox | Open-session indicator in the tree; launch a whole folder | RDP is secondary; Home edition caps sessions |
| [Windows App and mstsc](https://learn.microsoft.com/en-us/windows-app/display-settings) (Microsoft) | Official clients | Add vs Add & Connect; display choice per connection; redirections off by default | The MSRDC client lost support on 27 March 2026 ([notice](https://techcommunity.microsoft.com/blog/windows-itpro-blog/prepare-for-the-remote-desktop-client-for-windows-end-of-support/4397724)); mstsc remains supported |
| [Remmina](https://gitlab.com/Remmina/Remmina/-/releases) (GPL, Linux) | Multi-protocol client | One box that both filters and quick-connects; visible reconnect attempts with Cancel | Linux only |
| [TigerVNC](https://tigervnc.org/doc/vncviewer.html) and [RealVNC](https://help.realvnc.com/hc/en-us/articles/360003502672) | VNC viewers and remote access | Searchable connect history; shared read-only device lists | Different protocol; RealVNC requires sign-in and paid plans for many uses |
| [RustDesk](https://rustdesk.com/pricing) (AGPL) | Remote support with its own relay | Recent, Favourites and tags as tabs; bulk actions | Address book needs the paid Pro server |

**What this means for RDPlex.** Mixed-DPI scaling is the most common complaint about Windows RDP managers, and RDPlex already handles it. Every surveyed manager offers credential storage; RDPlex deliberately leaves that to Windows and, from 2.1, lets Windows remember sign-ins instead ([TD-04](TECHNICAL-DECISIONS.md#td-04-windows-managed-sign-in-experimental)). Import from the tools people are leaving, retry-until-available, bulk editing and full screen are standard and missing from RDPlex.

## Differentiators

1. **Sharp on mixed-DPI monitors**, tested on real mixed-scale hardware, with no reconnection when a window moves.
2. **No stored secrets, provably.** Windows owns sign-in, and an automated check guards saved data.
3. **Data that survives mistakes and upgrades:** atomic saves, previews, recovery points, and protection for data written by newer versions.
4. **Keyboard-first speed at 1,000 connections:** ranked search, the Go to palette, and measured performance.
5. **Accessible by design:** Narrator names, High Contrast and keyboard paths for every feature, verified each milestone.

## Success measures

| Measure | Target | How it is checked |
|---|---|---|
| Find and connect to a saved server from the keyboard | 3 actions or fewer (shortcut, type, Enter) | Manual walkthrough each milestone |
| Startup and first list paint with 5,000 profiles | Under 2 s on the reference PC | Automated timing check (backlog E4) |
| Credentials in saved data, logs or exports | Zero | Automated check, extended to every new file |
| Data loss on upgrade, downgrade or newer data | Zero silent losses | Compatibility checks with fixtures from older and newer formats |
| Build quality | 0 warnings, 0 errors; all checks pass | Every stage ([Definition of Done](DEFINITION-OF-DONE.md)) |
| Accessibility | Every command reachable by keyboard and named for screen readers; High Contrast verified | Milestone accessibility pass |
