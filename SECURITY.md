# Security policy

## Supported versions

Fixes go into the next release of RDPlex, built from `main`. Please check that a problem still happens in the [latest release](https://github.com/behnamfaghih/RDPlex/releases/latest) or on `main` before reporting it. The MSI, the no-install ZIP and the Microsoft Store version are built from the same source (the Store can lag behind GitHub: it has 2.2.0 until its 2.5.0 update is published).

## Report a vulnerability privately

[Open a private report](https://github.com/behnamfaghih/RDPlex/security/advisories/new) (the repository's **Security** tab, **Report a vulnerability**). Only you and the maintainer can see it. Please don't put vulnerability details in a public issue, pull request or discussion.

Include:

- the RDPlex version, the Windows version, and whether you used the MSI, the ZIP, the Store version or a build from source;
- what an attacker could do, and what they need first;
- steps to reproduce it, or a sample file built from fictional data.

Never send real passwords, host names or accounts, yours or anyone else's.

## What counts

RDPlex's main promise is that it never stores your passwords and only connects where you tell it to. Examples of problems we want to hear about:

- a password or other secret reaching a saved file, workspace backup, export, the diagnostic log or **Copy details**;
- the diagnostic log or **Copy details** showing a host name, address or user name that RDPlex says it hides;
- a crafted file that RDPlex imports (`.rdp`, RDCMan `.rdg`, mRemoteNG XML or an RDPlex export) making RDPlex run code, read or write files you didn't choose, change saved connections without the review, or hang or use memory without limit;
- RDPlex connecting to a different computer or RD Gateway than the one it shows, or connecting to a Production connection without asking first while that confirmation is on;
- the installer or an upgrade changing anything outside RDPlex's own folders, or losing or overwriting saved data.

## What doesn't

- Problems in Windows itself: the Remote Desktop client (`mstscax.dll`), the RDP protocol, RD Gateway, Windows Security or Credential Manager. Please [report those to Microsoft](https://msrc.microsoft.com/report/vulnerability/new).
- The SmartScreen or Unknown Publisher warning for the unsigned MSI. It's expected; each release has SHA-256 checksums, and the [Microsoft Store version](https://apps.microsoft.com/detail/9NQ3HGJ5HB60) is signed by Microsoft.
- Attacks that need administrator rights on the PC, or code already running under the same Windows account: that code can read your files whatever RDPlex does.
- The security of the remote computers you connect to, and what happens inside a session.
- Scanner output without a way to exploit it.

## What happens next

RDPlex has one maintainer, who replies in the private report as soon as possible and agrees a fix and its timing with you. The fix ships in a release, and the advisory is published once that release is out. If you'd like, you're credited in the advisory and the release notes. There's no bug bounty.
