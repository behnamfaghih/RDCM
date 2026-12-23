# Microsoft Store listing (English, Australia)

Paste each field into Partner Center: **Store listings > English (Australia)**. In Partner Center, add **English (Australia)** as the listing language, the same language as the package's `en-AU` resources. The text is plain text: the description takes no links or HTML (Store policy), so links go in the support and website fields. Character counts were checked against the limits in [Store listing information](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/add-and-edit-store-listing-info). How to submit: [docs/STORE-SUBMISSION.md](../docs/STORE-SUBMISSION.md).

## Product name

`RDPlex`, the name in the package and on the Start menu from 2.5.0, reserved for this app in Partner Center. Choose it in the listing's **Product name** ([submitting 2.5.0](../docs/STORE-SUBMISSION.md#submitting-250-under-the-name-rdplex)). Submission 1 (2.2.0) was listed as `RDCM - Remote Connection Manager`; since submission 2 (2.5.0, published 22 December 2026) the Store lists `RDPlex`.

The display name in `installer/msix/AppxManifest.xml` must be one of the app's reserved names.

## Short description

Up to 1,000 characters; keep it under 270, because some Store layouts show only the start.

```text
Keep your Windows Remote Desktop connections in one window and open every session in a tab. Bring them over from RDCMan, mRemoteNG or .rdp files, connect through RD Gateways, and never store a password: Windows signs you in.
```

## Description

Up to 10,000 characters. No links.

```text
RDPlex (formerly RDCM) is a free, open-source manager for Windows Remote Desktop connections. It keeps your saved connections in one window and opens each session in a tab, so a day spent across dozens of servers and desktops stays in one place.

Every session in a tab
RDPlex hosts the Windows Remote Desktop control itself, so there are no separate Remote Desktop Connection windows to juggle. Drag tabs into the order you want, reopen a closed tab with Ctrl+Shift+T, go full screen on the monitor RDPlex is on or across all of them, and, if you like, get yesterday's sessions back when RDPlex starts.

Through an RD Gateway when you need one
Give a connection an RD Gateway, with bypass for local addresses and one shared sign-in when you want it. Windows does the gateway sign-in too, and RDPlex's own connection checks never contact a computer behind a gateway directly.

No passwords in RDPlex
Windows Security signs you in and can remember the sign-in in Credential Manager, as Remote Desktop Connection does. RDPlex never stores, shows or logs a password, and its saved files hold none.

Find any computer from the keyboard
Search highlights what matched in each name, address and user name. Filters such as tag: and group: narrow the list, saved views can be pinned beside the list, and Go to… (Ctrl+Shift+P) reaches every connection, open session and command.

Know where you're connecting
Label connections Production, Staging, Test or Development. The label shows on the row and the tab, and RDPlex asks before it connects to Production.

Recover in the same tab
When a connection fails, the tab says what went wrong. Check connection tests the name and port, and Reconnect when it's available reconnects as soon as the computer answers again.

Changes you can review and undo
Imports, bulk edits and workspace fixes show exactly what will change and save a recovery point first. Ctrl+Z undoes the last connection change. A file written by a newer version of RDPlex is kept aside, never lost.

Bring your connections with you
Import Remote Desktop Connection Manager (.rdg) and mRemoteNG files with their groups and folders, and .rdp files, up to 1,000 connections at once. You review every import before anything is saved, and RDPlex never keeps or decrypts the passwords those files may hold. Add a list or a range such as web[01-12].example.com in one go, and export everything or just a group as RDPlex JSON, a spreadsheet inventory or .rdp files.

Built for everyday use
RDPlex is keyboard-first, follows Windows High Contrast, and stays sharp on monitors with different scaling. Press F1 to see every shortcut.

Private by design
No account, no cloud service, no telemetry and no ads. Your connections are kept in the .rdcm folder in your user profile, and RDPlex never sends them anywhere. It connects only to the computers you open, and to their RD Gateway when you set one, and sends a Wake-on-LAN packet only when you ask.

Moving from the GitHub version
The first time the Store version starts, it copies the connections, settings, recovery points and backups of the GitHub (MSI) version, checks every file, and leaves the original folder as it was. After that the two versions keep separate folders, so uninstall the GitHub version once you've moved.

Good to know
RDPlex is for Windows Remote Desktop (RDP) only: it doesn't do SSH, VNC or other protocols, and imports only the Remote Desktop connections from mRemoteNG. It runs on 64-bit Windows 10 (version 2004 or later) and Windows 11, and the interface is in English.

RDPlex is MIT licensed. The source code, release notes and issue tracker are on GitHub; the support link below goes there.
```

## What's new in this version (release notes)

Leave this blank for the first submission. For later updates, paste the matching section of the release notes, shortened to 1,500 characters at most and without links. The text for 2.8.0, the next update (not submitted; the Store has 2.5.0):

```text
RDPlex 2.8 keeps more and asks for less. A workspace backup now holds all of your templates, your pinned views and more of your settings, and RDPlex shows when you last made one. A new connection takes the computer's name until you type your own, Enter in the search box connects when one connection is left, and you can filter by environment, for example env:production. A new setting lets Ctrl+Alt+Left and Right leave a session, so you can go back to your list without the mouse. RDPlex no longer stops responding when you close a tab just after it connected. New since the last Store version, too: a new look. Home is now the first tab, with favourites as cards, your groups at the left, and every connection with its full name, address and environment. On Windows 11 the session tabs sit in the title bar, so the remote desktop gets more room. Every dialog is rebuilt as short pages that fit at display scales from 100% to 200%, and the text follows Windows' text size setting. When a connection fails, the tab says what went wrong and what to try in plain words. Any session can have a window of its own, for example on another monitor: choose Move to new window in the session tab's menu, and Move back to tabs to bring it back, without reconnecting or signing in again. Your connections and settings stay as they were.
```

The text for 2.7.0, should it be needed:

```text
RDPlex 2.7 has a new look. Home is now the first tab: favourites as cards, your groups at the left, and every connection with its full name, address and environment. On Windows 11 the session tabs sit in the title bar, so the remote desktop gets more room. Every dialog is rebuilt as short, compact pages. The connection editor has pages for the connection, RD Gateway, display, devices and advanced settings, and marks each page that has settings of its own. When a connection fails, the tab says what went wrong and what to try in plain words. Windows fit the screen at every display scale from 100% to 200%, always open inside one monitor, and now follow Windows' text size setting. Your connections and settings stay as they were. New since the last Store version, too: any session can have a window of its own, for example on another monitor. Choose Move to new window in the session tab's menu, and Move back to tabs to bring it back, without reconnecting or signing in again.
```

The text for 2.6.0, should it be needed:

```text
RDPlex 2.6 can give any session a window of its own. Choose Move to new window in the session tab's menu, or Move session to new window in Go to, and the session moves with its toolbar and environment label, without reconnecting or signing in again. Put it on another monitor or beside another session, then choose Back to tabs to bring it back. Closing that window closes the session, and RDPlex asks first when it's active. Switching tabs is kinder to the keyboard: a click on a connected session's tab sends the keyboard to it, and Ctrl+Tab and Go to leave it on the tab. In full screen across all monitors, RDPlex asks a computer that lays out only one monitor to fill it rather than show black bars, also after Windows restores a dropped connection.
```

The text for 2.5.0, the first update under the name RDPlex (see [submitting 2.5.0](../docs/STORE-SUBMISSION.md#submitting-250-under-the-name-rdplex)), as entered: its last sentence is there because Store users go straight from 2.2.0 to 2.5.0:

```text
RDCM is now RDPlex. The old name was easy to mistake for Microsoft's Remote Desktop Connection Manager, so the app has a new name. It's the same app: your connections, settings and recovery points stay where they were, and there's nothing to reinstall. New in 2.5: Wake-on-LAN per connection. Give a connection its network card's MAC address, then wake it from the list or Go to, or choose Wake and reconnect when a computer doesn't answer. Workspace backups can now be protected with a passphrase: the whole backup is encrypted with AES-256-GCM, and the passphrase is never stored, so keep it somewhere safe. Damaged or unexpected saved files are refused more carefully and never overwritten, and closing session tabs frees more memory. Also new since the last Store version: RD Gateway per connection, import from Remote Desktop Connection Manager (.rdg) and mRemoteNG files, export as .rdp files, reopening your last sessions at start-up, and checking many connections at once.
```

The text for 2.4.0, should it be needed:

```text
RDCM 2.4 connects through RD Gateways: give a connection a gateway, with bypass for local addresses and one shared sign-in if you want it. Import now brings your connections over from Remote Desktop Connection Manager (.rdg) and mRemoteNG files as well as .rdp files, keeping their groups and folders; you review everything before it's saved, and RDCM never reads the passwords those files may hold. RDCM can reopen your last set of sessions when it starts (Settings), set the maximum reconnect attempts per connection, and export connections as .rdp files for Remote Desktop Connection. Check connection now tests many selected connections at once. Imported names and groups are tidier: long group paths fit, and a group that differs only by case joins the existing one.
```

The text for 2.2.0, should it be needed:

```text
RDCM 2.2 is the first version in the Microsoft Store. It keeps its connections in the .rdcm folder in your user profile, which stays when the app is removed, and on its first start copies the GitHub version's connections and settings there. The Store version needs no separate .NET runtime. Point to the storage note in the status bar to see which folder RDCM is using.
```

## Product features

Up to 20, 200 characters each.

1. Every Remote Desktop session in a tab, hosted by the Windows Remote Desktop control
2. No password storage: Windows signs you in and can remember the sign-in in Credential Manager
3. Go to… (Ctrl+Shift+P) reaches every connection, open session and command from the keyboard
4. Search that highlights matches, tag: and group: filters, and saved views you can pin
5. Production, Staging, Test and Development labels, and a question before connecting to Production
6. A failed tab says what went wrong, checks the name and port, and reconnects when the computer answers
7. Import RDCMan and mRemoteNG files with their groups, and .rdp files, lists or ranges, and review before saving
8. Recovery points before bulk changes, Ctrl+Z for the last change, and files from newer versions kept aside
9. Full screen on one monitor or across all of them
10. Reopen closed tabs, drag tabs into order, and connect to a whole group at once
11. Groups, tags, favourites and notes for every connection
12. Export all connections or a group, as RDPlex JSON, a spreadsheet inventory or .rdp files
13. Keyboard-first, with Windows High Contrast and mixed monitor scaling supported
14. Dark and light themes
15. No account, no cloud service, no telemetry, no ads
16. Free and open source (MIT licence)
17. RD Gateway per connection, with bypass for local addresses and one shared sign-in
18. Reopen your last set of sessions when RDPlex starts (optional)
19. Maximum reconnect attempts per connection

## Search terms (keywords)

Up to 7 terms, 40 characters each, 21 words in total (these use 12). These are the terms in Partner Center since the first submission, left unchanged for 2.5.0:

1. RDP manager
2. Remote desktop connections
3. Tabbed remote desktop
4. RDCM
5. Remote Connection Manager

RDCM and Remote Connection Manager are this app's former name, kept so people who know it still find it. Other products' names are left out on purpose: keywords must describe the app.

## Screenshots

Desktop, PNG, from `store/screenshots/` (made by the screenshot script at 1600 × 900, fictional data only, see [store/README.md](README.md)). Upload in this order, with these captions (up to 200 characters each):

| File | Caption |
|---|---|
| `overview-light.png` | Every connection on Home and every session in a tab, with your groups, labels, favourites and saved views |
| `go-to-dark.png` | Go to… reaches every connection, session and command from the keyboard |
| `search-light.png` | Search highlights what matched; tag: and group: filters narrow the list |
| `production-confirmation-light.png` | RDPlex asks before it connects to a Production computer |
| `failure-recovery-dark.png` | A failed tab says what went wrong and reconnects when the computer answers |
| `import-review-light.png` | Every import, from RDCMan, mRemoteNG or .rdp files, is reviewed before anything is saved |
| `add-several-review-dark.png` | Add a list or a range of computers in one go |
| `connection-editor-light.png` | Each connection's sign-in, RD Gateway, display, device and Wake-on-LAN settings on short pages |
| `sessions-dark.png` | Switch between open sessions from Go to… |
| `overview-dark.png` | Dark theme |

## Store logos

`store/logos/store-logo-300x300.png` for **1:1 app tile icon (300 × 300)**, which Microsoft strongly recommends. The other files in `store/logos/` (box art and poster art) are optional for apps; upload them only if Partner Center asks for them.

## Other listing fields

| Field | Value |
|---|---|
| Copyright and trademark info | © 2026 Ben Faghih. RDPlex is open-source software under the MIT licence. |
| Additional licence terms | MIT License: the full text is in the LICENSE file in the source repository. |
| Website | https://github.com/behnamfaghih/RDPlex |
| Support contact info | https://github.com/behnamfaghih/RDPlex/issues |
| Privacy policy URL (Properties page) | https://github.com/behnamfaghih/RDPlex/blob/main/store/privacy-policy.md |
| Additional system requirements | 64-bit Windows 10 version 2004 or later, or Windows 11. The Remote Desktop client included with Windows. A computer to connect to that accepts Remote Desktop connections. |
| Developed by | Ben Faghih |
