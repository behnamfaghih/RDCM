# RDCM privacy policy

Applies to RDCM (Remote Connection Manager) from the Microsoft Store and from GitHub. Last updated 20 December 2026.

**RDCM collects no data.** It has no telemetry, analytics, crash reporting, advertising, accounts or cloud service, and it never sends anything to the developer or to anyone else.

For apps from the Microsoft Store, Microsoft shows developers summary reports in Partner Center, such as how many people installed the app and, depending on your Windows diagnostic data settings, crash reports. Windows and the Store provide those under [Microsoft's privacy statement](https://privacy.microsoft.com/privacystatement); RDCM adds nothing to them.

## What stays on your PC

RDCM saves what you enter (connection names, computer names and addresses, user names, groups, tags, notes and your preferences), with your recent connections and when and how each connection was last opened, in files in your own Windows profile:

- the Microsoft Store version: the `.rdcm` folder in your user profile (`%USERPROFILE%\.rdcm`);
- the GitHub version (MSI): `%LOCALAPPDATA%\RDCM`.

RDCM never sends these files anywhere. They leave your PC only if you copy or export them, or if your organisation uses roaming profiles, which copy the Store version's `.rdcm` folder with the rest of your profile to its servers. RDCM's taskbar jump list shows connection names, and Windows keeps that list in your profile too. Removing RDCM leaves them in place so you don't lose your connections; delete the folder to remove them.

The diagnostic log is off unless you turn it on (**Settings > Troubleshooting**). It's kept in the same folder and records RDCM's errors, warnings and connection events, with connection names, computer names, addresses, user names, your Windows user folder and your computer's name replaced by placeholders. Free text it can't recognise, such as a note you typed, isn't replaced, so read the log before you share it. RDCM never sends it anywhere; you choose whether to share it with a support request.

## Passwords and sign-in

RDCM never asks for, stores, shows or logs a password. Windows Security signs you in to each remote computer and, if you tick **Remember me**, keeps the sign-in in Windows Credential Manager, as Remote Desktop Connection does. RDCM can't read it. Remove a saved sign-in in **Credential Manager > Windows Credentials**.

## Network connections

RDCM connects only to the computers you open, using Windows Remote Desktop. **Check connection** and **Reconnect when available** look up the computer's name and test its port, and only when you ask. RDCM doesn't check for updates or contact any other server. The Microsoft Store updates the Store version.

## Children

RDCM is a tool for managing computers. It isn't directed at children and collects no information from anyone.

## Changes and contact

Changes to this policy are made in the open, in the source repository's history (`store/privacy-policy.md`). Questions: open an issue at https://github.com/behnamfaghih/RDCM/issues.
