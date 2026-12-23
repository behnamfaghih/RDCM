# RDPlex privacy policy

Applies to RDPlex (formerly RDCM) from the Microsoft Store and from GitHub. Last updated 21 December 2026.

**RDPlex collects no data.** It has no telemetry, analytics, crash reporting, advertising, accounts or cloud service, and it never sends anything to the developer or to anyone else.

For apps from the Microsoft Store, Microsoft shows developers summary reports in Partner Center, such as how many people installed the app and, depending on your Windows diagnostic data settings, crash reports. Windows and the Store provide those under [Microsoft's privacy statement](https://privacy.microsoft.com/privacystatement); RDPlex adds nothing to them.

## What stays on your PC

RDPlex saves what you enter (connection names, computer names and addresses, user names, groups, tags, notes, Wake-on-LAN MAC and broadcast addresses, and your preferences), with your recent connections and when and how each connection was last opened, in files in your own Windows profile:

- the Microsoft Store version: the `.rdcm` folder in your user profile (`%USERPROFILE%\.rdcm`);
- the GitHub version (MSI): `%LOCALAPPDATA%\RDCM`.

RDPlex never sends these files anywhere. They leave your PC only if you copy or export them, or if your organisation uses roaming profiles, which copy the Store version's `.rdcm` folder with the rest of your profile to its servers. RDPlex's taskbar jump list shows connection names, and Windows keeps that list in your profile too. Removing RDPlex leaves them in place so you don't lose your connections; delete the folder to remove them.

The diagnostic log is off unless you turn it on (**Settings > Help and diagnostics**). It's kept in the same folder and records RDPlex's errors, warnings and connection events, with connection names, computer names, addresses, user names, your Windows user folder and your computer's name replaced by placeholders. Free text it can't recognise, such as a note you typed, isn't replaced, so read the log before you share it. RDPlex never sends it anywhere; you choose whether to share it with a support request.

## Passwords and sign-in

RDPlex never asks for, stores, shows or logs a password. Windows Security signs you in to each remote computer and, if you tick **Remember me**, keeps the sign-in in Windows Credential Manager, as Remote Desktop Connection does. RDPlex can't read it. Remove a saved sign-in in **Credential Manager > Windows Credentials**.

## Network connections

RDPlex connects only to the computers you open, using Windows Remote Desktop. **Check connection** and **Reconnect when it's available** look up the computer's name and test its port, and only when you ask. **Wake** sends a Wake-on-LAN packet on your network to the address you set for a connection, also only when you ask. RDPlex doesn't check for updates or contact any other server. The Microsoft Store updates the Store version.

## Children

RDPlex is a tool for managing computers. It isn't directed at children and collects no information from anyone.

## Changes and contact

Changes to this policy are made in the open, in the source repository's history (`store/privacy-policy.md`). Questions: open an issue at https://github.com/behnamfaghih/RDPlex/issues.
