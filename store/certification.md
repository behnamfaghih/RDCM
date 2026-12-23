# Store submission answers: age rating, properties and certification notes

The answers Partner Center asks for besides the listing text ([listing.md](listing.md)). The steps are in [docs/STORE-SUBMISSION.md](../docs/STORE-SUBMISSION.md).

## Pricing and availability

| Field | Answer |
|---|---|
| Base price | Free |
| Markets | All markets (RDPlex has no market-specific content or service) |
| Visibility | Public audience; discoverable in the Store |
| Release | As soon as it passes certification, or **Manually publish** to choose the day |

## Properties

| Field | Answer |
|---|---|
| Category | **Business**, subcategory **Remote desktop**. If that subcategory isn't offered, **Developer tools**; otherwise **Utilities + tools** |
| Privacy policy | Yes, the URL in [listing.md](listing.md) |
| Website, support contact | As in [listing.md](listing.md) |
| Display mode | Desktop only |
| Product declarations | **This app has been tested to meet accessibility guidelines**: tick it only if you're satisfied with RDPlex's keyboard, focus, screen reader and High Contrast work ([ACCESSIBILITY.md](../docs/ACCESSIBILITY.md)) against Microsoft's guidelines for Store apps. Leave **customers can install this app to alternate drives** ticked. Leave the Xbox, pen and other device options unticked |
| System requirements | Minimum and recommended: **Keyboard** and **Mouse**. Leave memory, graphics and the rest unset |

## Age rating (IARC questionnaire)

Choose **Productivity / utility (not a game)**, or the nearest equivalent the questionnaire offers. Questions about violence, fear, sexual content, nudity, language, drugs, alcohol, tobacco, gambling and discrimination: **No** to all, because RDPlex contains no content of its own. Its window shows connection names that the user types and the desktops of the user's own computers.

Interactive elements:

| Question (by meaning; the wording may differ) | Answer | Why |
|---|---|---|
| Can users communicate or exchange content with other users? | **No** | RDPlex has no chat, sharing or social features. A remote desktop is the user's own computer, not another user |
| Does the app share the user's location? | **No** | |
| Can users buy digital goods? | **No** | Free, no in-app purchases |
| Does the app give unrestricted internet access, such as a web browser? | **No**, a judgement call | RDPlex can't browse the web. It opens only Remote Desktop sessions to computers the user adds, and what those computers show is outside the app. It's your call: answer **Yes** if you think the questionnaire means any remote access |
| Does the app collect personal information? | **No** | See the privacy policy |

With these answers the expected result is the lowest rating in each region (for example 3+, Everyone or PEGI 3); the questionnaire shows the result before you submit.

## Submission options and restricted capability

Partner Center asks why the package declares `runFullTrust`. It keeps at most 500 characters and cuts the rest (a check in the test runner counts them). Paste, as entered for the 2.5.0 update:

```text
RDPlex (formerly RDCM) is a WPF desktop (Win32) app that hosts the Windows Remote Desktop ActiveX control (mstscax.dll) to show Remote Desktop sessions in tabs, so it needs full trust. It runs without administrator rights, writes only to the user's own profile (the .rdcm folder) and to files the user chooses, starts only File Explorer when asked, and connects only to the computers and RD Gateways the user opens, plus Wake-on-LAN packets the user sends.
```

## Notes for certification

Paste into **Submission options > Notes for certification**. The first paragraph was entered for the 2.5.0 update, the one that renamed the app; a later submission can leave it out:

```text
This update renames the app from RDCM to RDPlex, a name reserved for this app. The package identity and the user's data folder are unchanged.

No account or sign-in is needed to use RDPlex.

To try it without a Remote Desktop host: choose New connection (Ctrl+N), type a name such as test.example.com and save. Double-click the connection: a tab opens, tries to connect and then shows what went wrong, with Check connection and Reconnect when it's available. Other features need no host: search, Go to... (Ctrl+Shift+P), environment labels, import of .rdp files, Add several connections (for example web[01-03].example.com), Check workspace and the F1 shortcut list.

To see a live session: add a connection to any Windows computer or VM that accepts Remote Desktop connections. Windows Security asks for the sign-in; RDPlex never sees or stores the password.

The app keeps its data in %USERPROFILE%\.rdcm, outside AppData, so a user's connections survive removal and reinstallation. On its first start it copies the user's data from the GitHub version of RDPlex (%LOCALAPPDATA%\RDCM) if there is one, and never changes that folder.
```
