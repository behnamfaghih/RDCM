# RDPlex technical decisions

> Decision records for the roadmap · reviewed 12 December 2026 against RDCM 1.5.3 · backlog IDs refer to the [Feature backlog](FEATURE-BACKLOG.md)

Each record states its **status**: *Decided* (approved and binding), *Proposed* (the planned design, confirmed when its stage is approved), *Experimental* (needs a spike with a real Remote Desktop session before any commitment), *Deferred* or *Rejected*. Facts are marked **Confirmed** (read in RDPlex's code or Microsoft's documentation, linked under [Sources](#sources)) or **Assumption** (to verify during the stage).

| Record | Topic | Status |
|---|---|---|
| [TD-01](#td-01-forward-compatible-saved-data) | Forward-compatible saved data (D1) | Decided; in progress |
| [TD-02](#td-02-rdp-file-import) | `.rdp` file import (A1a, A2) | Proposed |
| [TD-03](#td-03-rdcman-rdg-import-deferred) | RDCMan `.rdg` import (A1b) | Reopened and adopted for 2.3 (conservative scope) |
| [TD-04](#td-04-windows-managed-sign-in-experimental) | Windows-managed sign-in (D2) | Adopted for 2.1 |
| [TD-05](#td-05-full-screen-sessions) | Full-screen sessions (B1, B3) | Proposed |
| [TD-06](#td-06-keyboard-focus-release) | Keyboard focus release (B4) | Proposed |
| [TD-07](#td-07-installer-and-distribution) | Installer and distribution (F4, F6) | Proposed; the no-install ZIP (F4) adopted for 2.3 |
| [TD-08](#td-08-dependency-compliance) | Dependency compliance and control capabilities | Confirmed inventory |
| [TD-09](#td-09-visual-foundation-and-airspace) | Visual foundation and HWND airspace (C6–C10) | Decided |
| [TD-10](#td-10-single-step-undo) | Single-step undo (A20) | Proposed |
| [TD-11](#td-11-isolated-demo-mode) | Isolated demo mode (F11) | Proposed |
| [TD-12](#td-12-microsoft-store-package-and-where-it-keeps-data) | Microsoft Store package and where it keeps data | Adopted |
| [TD-13](#td-13-mremoteng-import) | mRemoteNG import (A12) | Adopted for 2.4 (conservative scope) |
| [TD-14](#td-14-rename-to-rdplex-and-the-source-layout) | Rename to RDPlex, and the source layout | Adopted for 2.5 |

---

## TD-01 Forward-compatible saved data

**Status:** Decided 12 December 2026; S1 local implementation reviewed 13 December 2026, manual accessibility checks pending. **Backlog:** D1.

### Context

How each file behaves in 1.5.3 (Confirmed in the code):

| File | Shape | Unknown members today | Risk |
|---|---|---|---|
| `connections.json` | Bare array of profiles | Read leniently and dropped, including nested ones under `LocalResources`; the next save rewrites the file without them | **Silent loss.** This is how 1.2.0 drops tags written by 1.3.0 |
| `settings.json` | Object | Read leniently; a root `Version` member already marks the file unsupported and blocks saves | Silent loss of unknown preferences |
| `savedviews.json` | Object with `Version: 1` | Read leniently | Silent loss |
| `templates.json` | Object with `Version: 1`, strict | Treated as corrupt; the store recovers from `.bak` and keeps the primary as `.corrupt-*` | No silent loss, but newer data is mislabelled as corrupt |
| Profile exports and workspace backups | Allowlisted records, strict validation | Rejected | Safe |
| Recovery points | Written from known in-memory data | Not applicable | Safe |

The persisted members only grew from 1.0.0 to 1.5.3 (address and local resources in 1.2, tags in 1.3), so a strict read never misclassifies an older file.

### Options compared

| Option | Prevents silent loss | Privacy and validation | Downgrade to 1.5.3 | Maintenance | Verdict |
|---|---|---|---|---|---|
| 1. `[JsonExtensionData]` round-trip of unknown members | Yes | **Weakens both.** Unvetted, possibly sensitive members would ride into every save, export and recovery point unless each path filtered them; a name-based credential blocklist can't prove a member is harmless; the strict backup schema would have to accept unknown members or drop them inconsistently | Works | Every new save path must remember to filter | Rejected (was the original proposal) |
| 2. Explicit schema version in an envelope (`{ "Version": 2, "Profiles": […] }`) | Yes | Neutral | **Breaks:** 1.5.3 and older expect a bare array | Low | Rejected for `connections.json` |
| 3. Controlled migration between versions | Yes, for planned changes | Neutral | Needs a reverse path | A migration per change | Kept for a future breaking change only, using a new file name |
| 4. Allowlisted extension bag | Partly | An older build can't know which future keys are safe | Works | Allowlist per version | Rejected |
| **5. Detect, report, keep the original before any overwrite** | **Yes** | **Unchanged:** unknown values are never read into the model, shown, logged or exported | Works | One detection routine per store | **Chosen** |

### Decision

These guarantees are binding. The exact per-store behaviour is settled in stage S1 and documented in the user guide ([Other versions and kept files](USER-GUIDE.md#other-versions-and-kept-files)).
- **Detection is structural.** A strict read (`UnmappedMemberHandling.Disallow`) is tried first. If it fails but a lenient read succeeds, the file has members this version doesn't know. Only the JSON path of the first unknown member is reported; values are never shown or logged.
- **Nothing is dropped silently.** RDPlex tells the user when a file contains details it doesn't recognise. Before it overwrites such a file it keeps the original byte-for-byte beside it (for example `connections.json.newer-<time>-<id>.json`), verified and durable, and says so.
- **A newer format is never touched.** A `connections.json` whose root is an object rather than an array is neither loaded nor changed, and it is never replaced from `.bak`.
- **Saved views and templates** with unrecognised details are left unchanged or kept as a separate copy, so no data is lost even where they are unavailable in the older version.
- **Imports:** unknown members aren't imported; the preview names the first one.
- **Exports, recovery points and workspace backups:** unchanged. They stay allowlisted and strict, so unknown members never reach them, and an export can never replace RDPlex's own data files.

**S1 implementation.** Profile and preference saves keep the original file byte-for-byte. The startup notice gives the expected preference retention path. If that name becomes unavailable during replacement, the retained original remains under a private name. The primary commits before ordinary backup rotation. RDPlex reads displaced backups under a unique name and preserves unrecognised data. It refuses object-root inventories even without a version and checks export destinations against recovery folders and protected file identities. See [D7 to D10](FEATURE-BACKLOG.md#d-data-and-credentials).

### Rules for every future data change

1. Changes are **additive**: new optional members, omitted when they hold the default. Never rename, remove or change the type or meaning of an existing member.
2. No member may hold a credential. The automated no-credentials check covers every store.
3. The first release that writes a new member keeps a checkpoint (for example "Before 1.7 profile changes").
4. Adding a member to exports, recovery points or workspace backups is an explicit schema change with its own checks.
5. Release notes state what older versions do with the new member: 1.6 and later protect it; 1.5.3 and older drop it on save. The MSI blocks installing an older version over a newer one.
6. A breaking change uses a new file name and a one-way migration with a checkpoint, never an in-place change to the shape of `connections.json`.

### Verification

Fixture-based checks in `RDPlex.Tests`: a 1.5.3-format file loads and saves unchanged; unknown top-level and nested members are detected in every store; where replacement is allowed, the original survives under a new name with the same file identity and bytes; a newer-format `connections.json` is neither loaded nor changed; newer saved views and templates lose no data; an import names the first unknown member and imports none; existing strict export and backup checks still pass; no value of an unknown member appears in any message or log.

---

## TD-02 `.rdp` file import

**Status:** Proposed for stages S2 and S3. **Backlog:** A1a, A2.

### Context

An `.rdp` file is plain text with one `name:type:value` setting per line, where type is `s` (string), `i` (integer) or `b` (binary). `full address` is the only required setting ([RDP properties](https://learn.microsoft.com/en-us/azure/virtual-desktop/rdp-properties)). Files saved by mstsc are UTF-16 with a byte-order mark (Assumption, confirmed with fixtures saved by mstsc). The Remote Desktop control can't load `.rdp` files, so RDPlex parses them itself.

The existing import path is reused unchanged: build a change plan, show the review dialog, save a recovery point, then save atomically. Existing plans check the SHA-256 revision of the local connections file and, when used for recovery, its backup. They do not recheck the selected import file (Confirmed: `ProfileChangePlan.SourceRevision`, `ProfileRecovery.cs`).

### Parsing rules

- Accept up to 1,000 files per import and 1 MiB per file; anything larger is skipped with a reason.
- Decode by byte-order mark (UTF-16 LE, UTF-16 BE, UTF-8). Without one, use strict UTF-8; a file that doesn't decode is skipped ("Not a text file RDPlex can read").
- Split each line at the first two colons. Setting names are matched case-insensitively. Unknown settings are ignored and counted, never applied.
- A line named `password 51` is discarded when its name matches, before its value is touched. RDPlex never decodes, stores or logs it.
- Allowlisted settings that appear twice with different values make the file skipped ("conflicting values for full address").
- No network access, no execution, nothing logged beyond counts and skip reasons.

### Allowlist

| `.rdp` setting | RDPlex field | Rule |
|---|---|---|
| `full address` | Host and port | Required. Validated with the profile editor's host rules, including bracketed IPv6 with a port |
| `server port` | Port | Used only when `full address` has no port; a conflict skips the file |
| `username`, `domain` | Username | `domain\username` when the username has no domain part |
| *(file name)* | Name | File name without extension; a unique name is proposed on collision |
| *(review dialog)* | Group | One optional target group for the whole batch |

### Settings that are never applied automatically

| Category | Examples | Behaviour |
|---|---|---|
| Credentials | `password 51` | Discarded before reading |
| RD Gateway with explicit settings (B13, from 2.4.0) | `gatewayhostname` with `gatewayusagemethod` 1 or 2, `gatewayprofileusagemethod:i:1` and `gatewaycredentialssource` 0 to 4 or absent | **Imported only when chosen** as the connection's RD Gateway: the row starts as **Skip** with the reason (Windows may sign in to that gateway with the user's Windows account, so an unknown file mustn't choose one) and offers **Add with its RD Gateway**; duplicate rows start as Skip too. Then the host and port, **Bypass the gateway for local addresses** for usage method 2, and **Use the gateway sign-in for the remote computer** for `promptcredentialonce:i:1`. The review row names the gateway. RDPlex always lets Windows ask which sign-in to use (credential source 4), so another `gatewaycredentialssource` is listed as the not-applied "RD Gateway sign-in method". A gateway name that isn't a valid computer name or IP address skips the file with its own reason |
| Routing that RDPlex can't honour | Any other gateway combination: `gatewayprofileusagemethod` 0 or absent (the PC's default gateway settings), usage method 3 or unknown, a name with usage method 0 or 4, `gatewayaccesstoken`, `gatewaybrokeringtype` other than 0, credential sources 5 and up, conflicting duplicates; `loadbalanceinfo`, `kdcproxyname`, `rdgiskdcproxy`, an alternate address, `use redirection server name` | **File skipped** with a reason: connecting directly could bypass the intended route or reach a different server, and these values depend on settings or tokens RDPlex doesn't apply. Gateway values confirmed against files saved by mstsc itself (G8, 17 December 2026): **Use these RD Gateway server settings** writes the server to `gatewayhostname` with `gatewayusagemethod` 1, or 2 with **Bypass RD Gateway server for local addresses**; the logon method is `gatewaycredentialssource` (0 ask for password, 1 smart card, 4 select later), and **Use my RD Gateway credentials for the remote computer** is `promptcredentialonce:i:1`. Each of these files was skipped until B13 and is imported from 2.4.0, as above. **Automatically detect** (mstsc's default) and **Do not use** write an empty `gatewayhostname` with usage method 4 (mstsc clears a server name typed before), so those files import |
| Execution | `remoteapplicationmode:i:1`, `alternate shell`, `shell working directory` | **File skipped** with a reason |
| Authentication | `authentication level`, `enablecredsspsupport`, `enablerdsaadauth`, `restrictedadminmode`, `redirectedauthentication` | Not applied; RDPlex keeps its secure defaults. Listed in the review |
| Redirection | `redirectclipboard`, `redirectprinters`, `drivestoredirect`, `audiocapturemode`, devices, smart cards, cameras, WebAuthn | Not applied. Restrictions that RDPlex can represent (clipboard, printers, drives, microphone) are listed, with an opt-in **Apply these restrictions as Block**. Imported values never become Allow |
| Display | `screen mode id`, `desktopwidth`, `use multimon`, `dynamic resolution` | Not applied in 1.6; reported. Mapping to B2 display preferences can be added later as an opt-in |
| Signing | `signature`, `signscope` | Not verified, because RDPlex applies nothing beyond the allowlist. The review says so |

### Duplicates and conflicts (A2)

- **Identity** is host, port and username. Hosts are trimmed, lower-cased and stripped of a trailing dot; IPv6 addresses are compared in canonical form; usernames are compared case-insensitively. `user@domain` and `DOMAIN\user` are treated as different, because the NetBIOS domain can't be inferred.
- **Exact duplicate** of a saved profile or an earlier row in the batch: default **Skip — already saved as "…"**, or **Add as copy** with a unique name. Never overwrite or merge.
- **Same host and port, different username:** marked *Similar*, default **Add**.
- **Comparison:** each flagged row shows the allowlisted fields that differ, and notes the RDPlex-only data (tags, favourites, local resources) that the import will not change.
- **RDPlex JSON import** keeps its ID-based skip. A name-only collision whose configuration differs now offers **Add as copy** instead of skip-only, so a legitimate second profile is never silently dropped.

### Tests

Fixtures saved by mstsc (UTF-16 with BOM), UTF-8 with and without BOM, malformed lines, conflicting duplicates, bracketed IPv6, a port in both `full address` and `server port`, explicit gateway files (imported from 2.4.0), other gateway, RemoteApp and alternate-shell files (skipped), a file containing `password 51:b:` (its bytes never appear in any profile, message or log), restriction opt-in, exact and similar duplicates within the batch and against saved data, Cancel leaving every file byte-identical, and 1,000 files reaching the review dialog in 2 s or less.

RD Gateway lab (B13, 21 December 2026): a gateway can now be tested. On a disposable hosted Windows Server 2022 runner, the workflow on branch `lab/gateway-spike` installs the RD Gateway role (81 s, no restart), binds a self-signed certificate trusted only on that runner, adds a connection and a resource authorization policy, and connects the Remote Desktop control to the runner itself through the gateway (run 50632236232: gateway events 200, 300, 302 and 205, then sign-in complete; a direct connection is the positive control). What it showed: with no Windows credential stored for the gateway, the control asks in a Windows Security dialog ("RD Gateway Server Credentials", run 50631280736); with one, it signs in to the gateway without RDPlex handling any password, which fits D2. B13 was then built on that evidence (released in 2.4.0): the per-profile setting above, set on the control's `TransportSettings` (host, usage method, explicit profile usage, credential source 4) and `TransportSettings2.GatewayCredSharing` before every connection and read back; a connection whose gateway the control refuses, changes or can't confirm stops instead of going around it. A control is never reused across routes: live (runs 50641319438 and 50643455730), a control that had connected through the gateway stayed in Connecting when it connected again directly, whether its gateway was cleared or its own values were restored, while a fresh control connects either way. So an attempt whose gateway differs from the one its control last used gets a fresh control, and a connection without a gateway writes nothing, as before B13. Check connection and Reconnect when available never contact the computer behind a gateway directly. `rdcm-gateway-lab.yml` now runs on each pull request that changes the gateway code: RDPlex's own `b13` live scenario connects a saved connection through the runner's gateway, then reconnects it without one, and the gateway's operational log (event 302) shows the first route went through it and the second didn't. RDCMan servers with a gateway stay skipped (A1b).

G8: seven files saved by mstsc 10.0.20348 itself on a hosted windows-2022 runner (`.github/scripts/New-RdcmGatewayFixtures.ps1`, workflow `rdcm-smaller-gates.yml`, byte-identical in three runs), one per RD Gateway dialog choice plus mstsc's untouched default (identical to automatic detection), are committed under `tests/RDPlex.Tests/Fixtures/mstsc-gateway` and imported offline by `MstscGatewayFixtureChecks`: from 2.4.0 a used gateway is imported with its bypass and shared sign-in choices (it skipped the file before), and otherwise only the address and username are saved; sign-in, local resource and display settings are listed, and no credential setting is kept.

---

## TD-03 RDCMan `.rdg` import (deferred)

**Status:** Deferred by decision on 12 December 2026. **Backlog:** A1b.

**Evidence.** RDCMan 2.9x and 3.x files (`schemaVersion` 3) store only the values that differ from inherited or application defaults. Port, gateway and security settings resolve against RDCMan's own defaults on the machine that saved the file, so the same bytes can mean different connections on different PCs. An assessment of sample files found no rows that could be imported safely under the accepted rules (Confirmed in the 1.5 planning evidence).

**Reopening requires** an owner decision plus new fixture evidence, and a design in which the user confirms the inherited defaults (port, gateway, credentials source) in the review dialog. If reopened, parsing must prohibit DTDs and external resolution (`DtdProcessing.Prohibit`, no `XmlResolver`; the CVE-2020-0765 lesson), cap file size, ignore every credential element, and skip rows with gateways or unresolvable inheritance.

**Reopened on 20 December 2026** (the owner delegated the 2.3 scope; Phase 5 Part 2) with a conservative scope, implemented in `RdgFileImport.cs`:

- **Read:** RDCMan schema 3 files (RDCMan 2.7 and later) only. The XML is streamed with `DtdProcessing.Prohibit`, no `XmlResolver`, comments and processing instructions ignored, at most 16 MiB, 64 nested elements, 16 group levels, 200,000 elements, 256 setting elements under one element, 64 attributes on one element and 1,000 servers; namespaced elements never match. Any violation refuses the whole file with its reason. The per-element cap keeps each server's scan of its groups' settings bounded.
- **Imported:** the server name (parsed and normalized as an `.rdp` file's address is, without an inline port), the display name, a port stored in the nearest explicit `connectionSettings` (`inherit="None"`) of the server, a group or the file, and the group tree as `File/Group/Subgroup`. Settings with `inherit="FromParent"` are passed over; any other `inherit` value, or none, skips the server.
- **Defaults are named, not guessed:** a port or gateway the file doesn't store depended on RDCMan's defaults on the saving PC, so RDPlex uses 3389 or a direct connection and the review row says so. Settings resolve to the nearest explicit element; two explicit elements at one level, or two values for one setting, skip the server.
- **Never imported:** passwords, user names and domains, credential profiles and encryption settings (matched by element name; their text is never read), smart groups, favourites and recent lists, and every other setting. The review lists them per server and per file.
- **Skipped servers:** a stored gateway that isn't explicitly `False`, any load-balancing information, any start program and a virtual machine console connection (`connectionType` other than `Normal`, or a `vmId`), because a direct connection could bypass the intended route, reach the Hyper-V host instead of the machine or run something else. Server properties RDPlex doesn't know are listed as connection options.
- **Evidence:** automated checks with fictional fixtures in `tests/RDPlex.Tests/Fixtures/rdcman` (nested groups and inheritance, saved credentials and synthetic password values, gateway, program and virtual machine console settings) and hostile variants built in memory (internal and external entities, malformed and truncated XML, other roots, namespaces and formats, unclear inheritance, depth, element, attribute, size and server limits with positive controls, 1,000 servers beside the most settings read in under 5 seconds, conflicts, and the 1,000-connection limit across files). A one-off security review outside the repository also probed the parser (a mutation fuzz and hostile files at each limit) and found no exception escaping it and no remaining unbounded scan.

---

## TD-04 Windows-managed sign-in (experimental)

**Status:** Adopted by the owner on 18 December 2026, without a Forget command; implemented for 2.1 (see *Adopted* at the end). The heading keeps its old anchor. **Backlog:** D2.

**Goal.** Let Windows remember the sign-in so a reconnect doesn't prompt every time, while RDPlex never collects, sees, stores, logs or exports a password.

**What the documentation says (Confirmed):**
- `AllowCredentialSaving` on `IMsRdpClientNonScriptable4` "specifies whether the credentials dialog box displays a check box that enables the saving of credentials". The interface is vtable-only (not available to scriptable clients), so RDPlex needs a C# `ComImport` declaration, as it already has for `IMsRdpExtendedSettings`. No default is documented.
- Saved Remote Desktop credentials are domain-password credentials. Their secret "can only be read by the authentication packages", so RDPlex can't read the password even if it wanted to.
- `CredDelete` removes a credential from the user's credential set; a credential is identified only by target name and type. Deleting `TERMSRV/<host>` therefore removes it **for every application** that uses that target, including mstsc. Persisted credentials are visible to the user's other logon sessions.

**Spike protocol (1–2 days):**
1. Declare the interface and set `AllowCredentialSaving` before connecting, only when the `DisablePasswordSaving` policy (already read by `WindowsRdpPolicy`) allows it.
2. Connect, tick "Remember me" in Windows Security, disconnect.
3. Reconnect in the same tab and in a new tab: does the embedded control reuse the saved credential without prompting?
4. Confirm that the policy hides the checkbox, that Quick Connect behaves the same, and that nothing new appears in RDPlex's data, logs or **Copy details**.

**Decision rule.** Proceed only if step 3 works on Windows 11 and the owner approves the product change. Otherwise record the result and close D2.

**Spike result (18 December 2026, owner PC, Windows 11, mstscax 10.0.26100).** No password was typed and no credential was saved for it.
- `AllowCredentialSaving` is vtable slot 45 (put) and 46 (get) of `IMsRdpClientNonScriptable4`, and `PromptForCredsOnClient` is 47 and 48, by the type library's `FUNCDESC.oVft`. On an unconnected control both start off and accept on and off. So the prompt RDPlex's tabs show today very likely has no "Remember me" box; no prompt was looked at.
- Reuse (step 3), not answered for the credential D2 depends on. The live test-server runs sign in through RDPlex's own tabs with no prompt. They use a generic `TERMSRV/<host>` credential that the test harness lends for the run (session persistence only), and the c12 scenario's reconnect in the same tab (test server 2) reuses it. "Remember me" stores a domain-password credential, so these points are still unverified:
  - that the embedded control reuses that kind of credential, on a reconnect and in a new tab;
  - that ticking the box with `AllowCredentialSaving` on writes it.
- No `DisablePasswordSaving` policy is set on the owner PC, so the policy part of step 4 is unverified, and so are its Quick Connect part and that nothing new appears in RDPlex's data, logs or **Copy details**.
- Not done, deliberately: step 2 types a password into Windows Security and leaves a lasting saved sign-in on the owner's PC, and step 4 needs a policy change. Both cross the credential boundary this run may not cross on its own.
- **Owner decision needed.** Adopting D2 means:
  - setting `AllowCredentialSaving` before connecting unless `DisablePasswordSaving` applies;
  - no password UI in RDPlex;
  - documenting removal in Credential Manager.

  The remaining checks are one "Remember me" sign-in against a test server, then a reconnect and a new tab, and step 4 (the policy, Quick Connect, and RDPlex's data, logs and **Copy details**). The alternative is to close D2.

**Adopted (owner, 18 December 2026; implemented for 2.1).**
- Before every connection, profiles and Quick Connect alike, the tab sets `AllowCredentialSaving` through the vtable-only declaration (slots 45 and 46, checked against mstscax's type library). It is on when `DisablePasswordSaving` isn't set or is 0, and off when the policy is 1 or can't be read (conflicting machine and user values, or an unreadable key). A control that refuses to turn it on still connects without the box (logged). A control that keeps it on when it must be off stops the connection with a message. Set on every connection, so a control reused after a policy change doesn't keep an earlier answer.
- RDPlex has no password UI and no Forget command, and stores, logs and exports nothing new. The **Security** details say whether Windows may offer to remember the sign-in.
- Removal is Windows' own: **Credential Manager > Windows Credentials**, the entry `TERMSRV/<computer>`, **Remove** (or `cmdkey /delete:TERMSRV/<computer>`). It removes the sign-in for every Remote Desktop app on the account, including Remote Desktop Connection.

**Verification (18 December 2026).**
- Automated, host-free: the decision for each policy state, the stop when the control reports on against the policy, the slots from the type library, and a real unconnected control taking it on and off.
- Hosted runner lab (disposable Windows Server 2022, the runner's own listener certificate trusted, a domain-password `TERMSRV` entry written with `cmdkey /add`, the kind "Remember me" saves). Run 50217658026 (commit 692e1cc) passed all three scenarios together; earlier runs 50212208720 and 50215231889 gave the same `d2` and `d2-bare` results:
  - `d2`: RDPlex reused the saved sign-in with no prompt on connecting, on a reconnect in the same tab and in a new tab. AllowCredentialSaving read back True. These runs didn't look for the password (the runner's scenario process isn't given it); the test server 2 run below did.
  - `d2-bare`: a bare control did the same.
  - Windows' prompt for a connection with no saved sign-in (in the process, "Credential Dialog Xaml Host") offers **Remember me, ticked by default**. Screenshot review by Claude, run 50211439818.
- `d2-prompt` (also run 50215702894): with no saved sign-in, Windows' prompt showed **Remember me (on)** for a connection and for Quick Connect. With `DisablePasswordSaving` = 1 (user policy, set on the runner only and restored), RDPlex set AllowCredentialSaving off and the prompt had no check box. The prompt's check boxes were read through UI Automation and every prompt was cancelled; nothing was typed.
- Test server 2 (owner PC, harness only, a temporary session-only domain-password entry, deleted afterwards and confirmed gone): Windows did **not** hand the saved sign-in to the session. There was no prompt; the remote sign-in screen showed, and the host ended the session after 120 s (reason 2). This happened on the first connection, the reconnect and the new tab, with RDPlex and with a bare control alike. Cause, consistent with Windows' CredSSP rules: saved credentials are delegated only after mutual authentication, and this host's certificate isn't trusted on the PC (NTLM, workgroup). Remote Desktop Connection applies the same rule. With the harness's generic entry, the same host signs in in about 6 s. The password wasn't in RDPlex's data files, the trace or Copy details.
- Test server 1 (owner PC, harness only, the 2.1.0 MSI's files, a temporary session-only domain-password entry, the only saved sign-in for that host, deleted afterwards and confirmed gone): `d2` and `d2-bare` recorded FAIL because no sign-in completed (no OnLoginComplete). RDPlex connected with no prompt on the first connection, on a reconnect in the same tab and in a new tab, and a bare control's single connection did the same. AllowCredentialSaving read back True. Each connection went through GNOME Remote Login's hand-over (the host's redirect and a second connection), after which GNOME shows its sign-in screen; the harness doesn't sign in there (it would have to type the password). The run doesn't show whether Windows handed the saved sign-in on: the control raised its server-authentication warning on every connection, the condition under which test server 2 got no saved sign-in, and the negotiated security wasn't recorded. The password wasn't in RDPlex's data files, the trace or Copy details.
- Not verified: a completed sign-in with a saved domain-password entry on either test server (test server 2: the CredSSP rule above; test server 1: the run doesn't show the saved sign-in being handed on, and the harness doesn't sign in at GNOME's sign-in screen); Windows writing the entry when a user ticks the box (that needs a password typed into the prompt, which the run doesn't do); a domain-joined client or Kerberos host; a user-level `DisablePasswordSaving` on the owner PC (the policy was set only on the runner).

---

## TD-05 Full-screen sessions

**Status:** Implemented in S6. Live sessions and accessibility still require verification. **Backlog:** B1, B3 (all monitors, container-handled; see below).

**Control interfaces (Confirmed):**

| Setting or event | Interface | Notes |
|---|---|---|
| `FullScreen` | `IMsRdpClient` | Can be set while connected. `IMsRdpClientNonScriptable3::ConnectionBarText` must be set before it |
| `OnEnterFullScreenMode`, `OnLeaveFullScreenMode` | `IMsTscAxEvents` | Raised on entry and exit, including Ctrl+Alt+Break |
| `FullScreenTitle` | `IMsTscAx` | Write-only window title in full screen; not for container-handled mode |
| `HotKeyFullScreen` | `IMsRdpClientAdvancedSettings` | Key added to Ctrl+Alt; default `VK_CANCEL` (Ctrl+Alt+Break) |
| `DisplayConnectionBar` | `IMsRdpClientAdvancedSettings` | Default true |
| `PinConnectionBar` | `IMsRdpClientAdvancedSettings` | Documentation of true and false reads backwards: **test it** |
| `ConnectionBarShowMinimizeButton`, `ConnectionBarShowRestoreButton` | `IMsRdpClientAdvancedSettings3` | Can't be set while connected: set before connecting |
| `ContainerHandledFullScreen` | `IMsTscAdvancedSettings` | When set, the container must implement full screen itself (`OnRequestGoFullScreen`, `OnRequestLeaveFullScreen`) |
| `KeyboardHookMode` | `IMsRdpClientSecuredSettings` | 0 local, 1 remote, 2 remote only in full screen (default). Can't be set while connected |

**Design:**
- Use native full screen when the temporary connection bar and title can be protected. If either property fails, enable ContainerHandledFullScreen before connecting, check that the control reports the restriction and is windowed, and decline requests to enter full screen. If the restriction cannot be confirmed, stop the temporary connection. A late exit callback cannot prevent disclosure. The normal saved-session path is unchanged.
- Before connecting, set the connection-bar buttons and set `KeyboardHookMode` from the profile's Windows key combinations preference (B8); its default, 2, sends Windows key combinations to the remote computer only in full screen. Before entering, set `ConnectionBarText` to the profile name. This needs the vtable-only `IMsRdpClientNonScriptable3`, declared like the existing `IMsRdpExtendedSettings`.
- Full screen is available only while connected. **Full screen** in the toolbar, the tab menu and Go to… sets `FullScreen = true`; Ctrl+Alt+Break and the connection bar's Restore leave it.
- While in full screen RDPlex sends no display updates of its own, with one exception: in full screen across all monitors with **Fit to tab**, when the host has laid out a desktop smaller than the one monitor full screen covers, RDPlex asks once, 6 s after entering, for that monitor's size and scaling, and once more 6 s after an auto-reconnect in full screen, because the host may restore the smaller desktop. A host that takes longer than that to lay out every monitor is then held to one monitor for that full screen. On leaving it performs one re-sync through the existing display coordinator, so the session fits the tab again without reconnecting.
- A control whose session connected less than 10 seconds ago is asked to disconnect and loses its events at once, but is destroyed 3 to 10 seconds later, once it no longer reports a connection (`SettlingControls`, added after 2.7.0). Destroyed at once, `mstscax.dll` could deadlock with RDPlex's window thread while it still handled the first graphics messages: 3 of 3 live runs on Windows Server 2025, 23 December 2026. A control that is reconnecting or raised a native error is still destroyed at once.
- Full-screen state belongs to a control generation. Events from a released generation are discarded by the existing generation check, and a fresh control always starts windowed. Disconnect or Reconnect during auto-reconnect first requests `FullScreen = false`, then follows the existing replacement rules.
- A connection that drops in full screen must end in the normal failure panel with focus back in RDPlex. Assumption: the control leaves full screen on disconnect. If it doesn't, RDPlex leaves it explicitly.

**Verify in the stage:** which monitor the control uses (expected: the one RDPlex is on); whether entering full screen causes a display update or a reconnect (the acceptance criterion requires no reconnect); DPI transitions between the 100% and 175% monitors; the connection bar's behaviour; and Narrator announcements on entry and exit.

**B3, monitor selection** (2.1).

*Interface.* `UseMultimon` and the remote layout answers are on the vtable-only `IMsRdpClientNonScriptable5`. The slots come from the type library's `FUNCDESC.oVft`, which a check reads:

| Slot | Member |
|---|---|
| 53 | put `UseMultimon` |
| 54 | get `UseMultimon` |
| 55 | `RemoteMonitorCount` |
| 56 | `GetRemoteMonitorsBoundingBox` |
| 57 | `RemoteMonitorLayoutMatchesLocal` |

*Why container-handled.* The control's own full screen covers only one monitor, even when the session has several. Seen live on 18 December 2026, owner PC with two monitors:
- With UseMultimon on, test server 1 laid the session out on both monitors, but the control's own full-screen window covered only the larger one, with RDPlex's control and with a bare one.
- Windows' own client (`mstsc /multimon /f`) hosts the control container-handled and spans the virtual screen.

*How it works.* A connection whose **Full screen monitors** preference is **All monitors** connects with container-handled full screen and `UseMultimon` on. Both are set before every connection the tab makes; off included for one monitor, so a reused control doesn't keep them.
- **On connecting:** the control asks to go full screen while connecting (`OnRequestGoFullScreen`, DISPID 8), and RDPlex declines. The session stays in its tab, and one display update fits it to the tab as one monitor.
- **Entering full screen:** RDPlex's **Full screen** moves the live control into a borderless window across the virtual screen, owned by the main window, then sets `FullScreen`. The control lays out each remote monitor at its local monitor's place. Seen live: no disconnect while the control moves, and the control draws one output per monitor at its exact position.
- **Leaving:** **Restore**, Ctrl+Alt+Break or RDPlex make the control raise `OnRequestLeaveFullScreen` (DISPID 9). Live, the control's own leave was exercised by setting its `FullScreen` to false, which raises the same request; clicking **Restore** and a physical Ctrl+Alt+Break aren't verified yet. The control goes back to its tab, and one display update fits it again.
- **Requests RDPlex didn't make** are declined, so a session never goes full screen on connecting or after a host's hand-over.
- **Minimize button:** hidden on the connection bar, because in this mode it only raises a request.
- **Never spanning:** temporary sessions, and control generations kept in their window for privacy.

*Host limits.*
- When the host gives fewer monitors, the poll moves the window, after 3 s, to the one monitor the host gave, else to the monitor RDPlex is on; a desktop the size of RDPlex's monitor stays on RDPlex's monitor, even when another monitor of that size is at its place. That's what `mstsc` does: test server 2 allows one monitor, with `mstsc /multimon /f` too.
- A host that refuses display updates (`0x8000FFFF`, as both test servers did at times, for any session) keeps the layout it has in the tab.

*Live result, 18 December 2026, owner PC, scenario `b3`:* full screen was entered, then left by the control itself (as Restore and Ctrl+Alt+Break do), and after a reconnect entered again and left through RDPlex.
- Test server 1: full screen spanned both monitors with two remote monitors, both times.
- Test server 2: full screen covered RDPlex's monitor with one remote monitor, both times.

*Monitors at different scales, 21 December 2026, owner PC, scenario `b3` with its per-monitor measurement (`MixedScaleProbe`):* 3440 × 1440 at 100% and 1920 × 1080 at 125%, then with the second at 175% (D3, restored to 125% and read back). Judged from window geometry, DPI awareness and the pointer's client coordinates, never from the remote screen:
- Test server 1, at both scales: one output window (`OPWindowClass`) for each monitor, each exactly that monitor's physical rectangle (no black bars); the spanning window and every window under it are per-monitor aware (v2), so Windows doesn't stretch them; a pointer moved onto each monitor reached the control at its physical offset (no cursor offset). Mixed scaling needs no change.
- Test server 2, at both scales: one remote monitor, so full screen shows the desktop the session had in the tab (1180 × 776 at 125%, 1336 × 684 at 175%) centred on RDPlex's monitor with black bars around it. This host also refuses display updates (RDPlex's log: "Display change failed (0x8000FFFF)" for every update it tried, and "the remote computer kept its size (0x8000FFFF)" for the one for the monitor in full screen). A rerun with the final probe, with RDPlex on the 100% monitor, showed the same: its 944 × 620 tab desktop centred on that monitor.
- Not a scaling effect: RDPlex sent no display update in full screen, so whenever the host laid out one monitor the session kept its tab desktop; the hosted runner showed the same with one 1024 × 768 monitor and a 688 × 548 tab desktop (live lab run 50757644106). RDPlex now asks such a host once to fill the monitor full screen covers (**Fit to tab** only). On the hosted runner (run 50766108248) the session went from 688 × 548 to 1024 × 768 in full screen, with an exact, per-monitor aware output and no pointer offset, and back to 688 × 548 in its tab on leaving, in both passes. Test server 2 refuses that update too, so it keeps the tab's desktop with black bars; a fixed resolution matching the monitor avoids that ([user guide](USER-GUIDE.md#coming-from-mstsc)).

*Ctrl+Alt+Break in the tab* doesn't enter full screen in this mode: the control's request is declined like the one it makes while connecting, and RDPlex's **Full screen** enters. By design, from the declined-request rule; not pressed live.

*Deferred as B3b: choosing particular monitors.* The control recognises a `SelectedMonitors` extended property, but its value type and monitor numbering are undocumented.

---

## TD-06 Keyboard focus release

**Status:** Proposed for stage S7. **Backlog:** B4.

**Confirmed:** `IMsTscAxEvents::OnFocusReleased` is "called when the release focus key combination is pressed" (Ctrl+Alt+Left Arrow or Ctrl+Alt+Right Arrow), so the container can take focus back. `HotKeyFocusReleaseLeft` and `HotKeyFocusReleaseRight` (`IMsRdpClientAdvancedSettings6`) can replace the keys; their page says they are "only supported by Remote Desktop Connection 6.1 and 7.0 clients". The page's description of the `iDirection` values contains a typo, so the value for each direction is determined by testing.

**Design:** handle `OnFocusReleased` in the existing event sink (`RdpClientEvents.cs`), dispatched to the UI thread and subject to the generation check. Left moves focus to the connection list, right to the session tab strip. The keys are documented in the shortcut reference and ACCESSIBILITY.md. The existing **Release keyboard** button stays as the pointer path.

**Verify in the stage:** the event fires with RDPlex's late-bound sink on Windows 11, in windowed mode and in full screen; and focus lands where Narrator announces it.

**Result (23 December 2026, for 2.8):** the control's documented property `AllowAxToContainerEvents` decides this. From Windows 11 22H2 it is off, and the control sends Ctrl+Alt+arrow keys to the remote computer; set before connecting, the control keeps all four and raises DISPID 23 with -1, 1, 2 and -2 for Left, Right, Up and Down. Older Windows doesn't know the property (0x8000FFFF) and always raises the event. RDPlex sets it only when **Leave a session with Ctrl+Alt+arrow keys** is on, because the remote computer then loses those keys. The choice is made when a tab opens: a control that had connected with the property went on keeping the keys after it was set to false for its next connection. RDPlex still installs no hook and intercepts nothing itself.

**Earlier result (C12, recorded on 17 December 2026 as a documented limitation):** on a hosted Windows Server 2022 runner (synthetic keys) the control raised DISPID 23 for both keys before and after reconnecting, with -1 for Left and 1 for Right, in RDPlex and in a bare control, and RDPlex moved focus every time. From the owner's physical Windows 11 PC to an owner-provided second remote host it raised none, even in a bare control without RDPlex. RDPlex handles every release the control reports; **Release keyboard** stays the fallback. See [C12](FEATURE-BACKLOG.md#c-ui-ux-and-accessibility). Earlier results: offline, synthetic calls reach the sink with the direction unchanged, and the declared DISPID matches the installed type library. Live, with a windowed session, no event was logged with a Windows XP host (physical keys on 15 December 2026, synthetic keys on 16 December, before and after reconnect) or a RHEL 10 host (synthetic keys on 17 December; not reproduced, since RDCM 2.0.0 couldn't complete a session with that host's GNOME Remote Login, backlog E6). RDPlex doesn't guess other direction values, install keyboard hooks or intercept the keys. **Release keyboard** worked with both hosts.

---

## TD-07 Installer and distribution

**Status:** Proposed for F6 and F12; the no-install ZIP (F4) is adopted and published with each release from 2.3. **Backlog:** F4, F6, F12.

### Current setup (Confirmed in `installer/`)

- WiX Toolset 7.0.1 (`WixToolset.Sdk`) builds a per-user MSI. It has a major upgrade scheduled after `InstallFinalize`, a downgrade error message, and same-version rebuilds allowed. The build fails if the published file list changes (`RdcmShippedFile`).
- `WixToolset.Netfx.wixext` provides `DotNetCompatibilityCheck` for the .NET 10 Desktop Runtime (x64, roll-forward minor), used as a launch condition.
- `WixToolset.Util.wixext` provides `CloseApplication` for a running `RDPlex.exe` or `RDCM.exe`, rescheduled before `InstallValidate`.
- The extension packages are pinned in `packages.lock.json`; the MSBuild SDK package is not covered by the lock file.
- **Result:** the installed app contains no third-party code, but the MSI carries WiX extension custom-action binaries that run during installation.

### Options

| Option | Effect | Risk | Verdict |
|---|---|---|---|
| Keep the current MSI | No change | None | Baseline |
| **Replace `CloseApplication` with Windows Installer's built-in Restart Manager support** | Removes the Util custom action | RDPlex must close cleanly on `WM_QUERYENDSESSION`/`WM_ENDSESSION` with `ENDSESSION_CLOSEAPP`; the behaviour with no authored UI and with `/qn` must be proven | Spike done 18 Dec 2026: kept for 2.1 (F6, below) |
| Replace the .NET check with the apphost's built-in "runtime missing" prompt | Removes the Netfx custom action | Installation succeeds without the runtime and the error appears at first start, which is a worse experience | Only if the owner prefers zero installer custom actions |
| Native `RegistrySearch` for the runtime | No custom action | Version value names can't be matched by range, so it's unreliable | Rejected |
| **No-install ZIP** from `dotnet publish` and in-box `Compress-Archive` | Try without installing; no new tool | Uses the same data folder as the MSI build; safe once D1 protects newer data | **Adopted** (F4). Built in the main CI workflow for every candidate since 20 December 2026 and published with each release from 2.3, after a check that its files match the MSI's |
| MSIX or Store | Modern packaging | Needs signing; switching technology breaks the MSI upgrade path | Superseded 20 Dec 2026: a Store package alongside the MSI, signed by the Store ([TD-12](#td-12-microsoft-store-package-and-where-it-keeps-data)) |
| ClickOnce | Built-in updates | Publishing needs Visual Studio's MSBuild and a hosted update location; breaks the MSI upgrade path | Rejected |
| Hand-built MSI through `msi.dll` | No WiX | Loses WiX authoring and validation; large maintenance | Rejected |
| Self-contained build | No runtime prerequisite | Several times larger; .NET security fixes would wait for RDPlex releases | Rejected for the MSI and ZIP (X19); used for the Store package, which can't depend on the runtime ([TD-12](#td-12-microsoft-store-package-and-where-it-keeps-data)) |

**Hardening (F12):** verify the WiX SDK package's SHA-256 in CI before building, run the build, checks and MSI smoke test on pull requests, and re-check WiX's licence terms (the project accepts the WiX 7 EULA in `RDCM.Installer.wixproj`) whenever WiX is upgraded.

**Validation for any installer change:** clean install; upgrade with existing data; upgrade while RDPlex is running (interactive and `/qn`); older version refused; same-version rebuild; uninstall keeps data; reinstall.

**F6 spike result (18 December 2026).** A desk spike from the installer source, RDPlex's code and the Windows Installer, Restart Manager and WPF documentation. No installer was run, so the behaviour below is as documented, not observed.
- `Package.wxs` doesn't set `MSIRESTARTMANAGERCONTROL`, so Windows Installer's Restart Manager support is already active at `InstallValidate`, after `CloseApplication`. The L6 `/qb` run, where RDPlex kept running and the install returned 3010, presumably took that path; the run didn't log Restart Manager. Removing `CloseApplication` would therefore not add Restart Manager. It would make Restart Manager the only way a running RDPlex is asked to close.
- Whether Windows Installer asks a running app to close depends on the UI level, the user's choice and `MSIRMSHUTDOWN`. When it does, Restart Manager sends `WM_QUERYENDSESSION` and `WM_ENDSESSION` with `ENDSESSION_CLOSEAPP`, and it doesn't end an app that refuses without being forced. WPF raises `Application.SessionEnding` for `WM_QUERYENDSESSION` only, and its `ReasonSessionEnding` can't express `ENDSESSION_CLOSEAPP`, so RDPlex would need an `HwndSource` hook to tell `ENDSESSION_CLOSEAPP` from a real logoff or shutdown.
- RDPlex handles neither message. Its "Remote sessions are still active" confirmation, the workspace backup deferral and the preference save are in `Window_Closing`. WPF documents that `Window.Closing` isn't raised when a session ends, so that confirmation might be skipped; whether it runs, and whether its Cancel is honoured, wasn't observed. Today, `CloseApplication` sends a normal close request, which does ask.
- `Package.wxs` authors no UI, so there's no `MsiRMFilesInUse` dialog, and Windows Installer would fall back to its built-in files-in-use message. Authoring one needs only core WiX `Dialog` and `Control` elements.
- **Verdict:** keep `CloseApplication` (and the Netfx check) in 2.1. Removing it first needs RDPlex to handle `WM_QUERYENDSESSION` with `ENDSESSION_CLOSEAPP`: save preferences, and refuse while sessions are open. As today, the new files then go in at once, the running copy keeps working, and the old files are removed at the next restart (3010). Then the installer matrix must run `/qn`, basic UI and full UI with RDPlex running. F6 stays open at P2.

---

## TD-08 Dependency compliance

**Status:** Confirmed inventory (12 December 2026).

| Kind | Item | Compliant? |
|---|---|---|
| Runtime packages | None: `project.assets.json` lists no libraries; frameworks are `Microsoft.NETCore.App` and `Microsoft.WindowsDesktop.App` | Yes |
| Prerequisite | .NET 10 Desktop Runtime x64 | Yes (Microsoft, in-box framework) |
| Windows components | `mstscax.dll` (late-bound COM), Windows Security sign-in, Segoe Fluent Icons or Segoe MDL2 Assets | Yes |
| Windows APIs | user32, shcore, dwmapi, kernel32, policy registry reads; PerMonitorV2 needs Windows 10 1607 or later | Yes |
| External executables | None at runtime | Yes. The README's DebugView advice is replaced by E2 |
| Build and test | .NET 10 SDK; WiX 7.0.1 with Util and Netfx extensions; the `RDPlex.Tests` console runner | WiX is the only third-party build tool and is not extended ([TD-07](#td-07-installer-and-distribution)) |
| CI | GitHub checkout, setup-dotnet and upload-artifact actions | Not shipped |

**Rule for new work:** a proposal may use only .NET 10, WPF, Windows Forms interop and documented Windows APIs. Anything else is rejected at planning time.

**Platform dependencies of planned features:**

| Feature | Depends on | Fallback |
|---|---|---|
| C6 typography | Segoe UI Variable (Windows 11) | Segoe UI |
| Icons | Segoe Fluent Icons (Windows 11) | Segoe MDL2 Assets (Windows 10) |
| B2 fit-to-tab resolution | Dynamic display updates on the host (Windows 8.1 or Server 2012 R2 and later) | Smart sizing, or a fixed resolution |
| B3 monitor selection | Client multi-monitor support, set before connecting | Single monitor |
| B9 Restricted Admin, Remote Credential Guard | Domain and server configuration | Not offered |
| B13 RD Gateway | An RD Gateway the PC can reach over HTTPS, and its sign-in in Windows | A direct connection when none is set |
| D2 saved sign-in | Windows Credential Manager; `DisablePasswordSaving` policy | Prompt every time |
| A6 jump list | Windows taskbar | — |
| C10 motion | The Windows "Animation effects" setting (`SystemParameters.ClientAreaAnimation`) | — |

### What the Remote Desktop control supports

| Capability | Verdict |
|---|---|
| Full screen | Supported natively; planned (B1, [TD-05](#td-05-full-screen-sessions)) |
| All or selected monitors | Supported; set before connecting (B3) |
| Keyboard focus release | Supported through `OnFocusReleased`; verify with RDPlex's sink (B4) |
| Windows-key routing, admin session, reconnect attempts | Supported; set before connecting (B8, B7, B10) |
| Saved sign-in reuse | Documented setting; reuse by the hosted control **unverified** (D2) |
| Restricted Admin, Remote Credential Guard | Supported; needs a domain to test (B9) |
| RD Gateway | Supported; set before connecting and tested in the gateway lab (B13) |
| Send Ctrl+Alt+Del | [Reported broken on Windows 11](https://learn.microsoft.com/en-za/answers/questions/5609715/is-the-msrdpclient11notsafeforscripting-sendkeys-m) (B14, deferred) |
| `.rdp` files | Not loadable by the control; RDPlex parses an allowlist (A1a) |
| RemoteApp | Supported, but separate windows and server setup make it out of scope (X14) |
| Microsoft Entra sign-in, security-key redirection | Unverified for hosted controls; out of scope until verified |
| Thumbnails | No API (B15, rejected) |

---

## TD-09 Visual foundation and airspace

**Status:** Decided for the 1.8 UI work. **Backlog:** C6–C10, X20.

**Decision.** Keep RDPlex's own resource dictionaries (`Themes/Colors.xaml`, `Themes/Controls.xaml`, palettes in `ThemeManager.cs`) as the design system, and extend them with tokens ([UI and UX design](UI-UX-DESIGN.md#recommended-design-system)).

**Rejected alternatives:**
- **WPF's Fluent theme (`ThemeMode`).** `Application.ThemeMode` and `Window.ThemeMode` are still marked `[Experimental("WPF0001")]` in .NET 10. Using them from code needs the diagnostic suppressed, it restyles every control at once (a large change that is hard to review), and RDPlex already supports System, Light, Dark and High Contrast with a dark title bar.
- **Mica or acrylic backdrops.** Windows 11 only and decorative. Hosted HWND content doesn't support layering ("The HwndHost class does not support layering"), so the session area can't take part in the effect.

**Airspace rules.** The remote desktop is a native HWND hosted through `WindowsFormsHost`, and WPF can't draw over it. Confirmed by the existing design: the command palette is a separate top-level window for this reason.
1. Nothing is overlaid on a connected session: no toasts, banners, adorners or animations over the session area.
2. Anything that must appear above a session is a separate window or a WPF `Popup`, `ContextMenu` or `ToolTip`, each of which is its own HWND.
3. Session status, environment labels and warnings live in WPF chrome around the session (tab, toolbar, status bar) or in the state panel shown while the native surface is hidden.
4. Drag-and-drop never targets the session area; tab reordering stays within the tab strip.
5. No layout or render transforms are applied to the host; size changes go through the existing display coordinator.

---

## TD-10 Single-step undo

**Status:** Proposed for stage S19. **Backlog:** A20.

**Design.** After a profile operation (edit, remove, import, bulk edit, move to group), RDPlex keeps the previous profile list in memory with the revision of the file it just saved. **Undo** (Ctrl+Z, or the status-bar link "Changed 30 connections · Undo") is offered only while the file's revision still matches, so it can never overwrite later changes. Undo applies the previous list through the normal plan path, with a recovery point first. Favourite membership removed with a profile is restored with it. There is one step and no redo. After a restart, or once anything else changes, **Restore profiles** remains the path back.

**Tests:** undo after each operation type; refused after an external change (revision mismatch); refused after a second change; favourites restored; recovery point created.

---

## TD-11 Isolated demo mode

**Status:** Proposed for stage S23. **Backlog:** F11.

**Design.** `RDPlex.exe --demo` uses a new temporary folder (`%TEMP%\RDCM-Demo-<random>`) seeded with eight built-in fictional profiles (the 1.x screenshot data set; since 18 December 2026 the README screenshots use the larger set in `docs/screenshots/demo-profiles.json`). Host names use reserved example domains, so connections fail safely. The single-instance name is derived from the data folder, so a demo window can run beside a normal one. The title bar says "Demo", and the folder is deleted on exit (best effort). The stores already take file paths (for example `SavedViewStore(string filePath)`), so the change is choosing the data folder once at startup.

**Tests:** after a demo run, a real data folder (a temporary stand-in for `%LOCALAPPDATA%\RDCM` in the check) is byte-identical; demo and normal instances don't hand off to each other; the demo folder is removed.

---

## TD-12 Microsoft Store package and where it keeps data

**Status:** Adopted 20 December 2026 for the Store channel. The GitHub MSI and ZIP stay as they are. **Supersedes** X18 and, for the Store package only, X19.

**Why now.** SignPath Foundation declined to sign the MSI for now, and an individual Partner Center account is free. The Store re-signs whatever is uploaded, so no certificate is needed (["Your MSIX and AppX packages don't have to be signed with a certificate rooted in a trusted certificate authority… The Store replaces any existing signature"](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements)).

**Package.** `installer/msix/AppxManifest.xml`, filled in and packed by `.github/scripts/New-RdcmMsix.ps1` with the Windows SDK's MakePri and MakeAppx. There's no Visual Studio project, and no new dependency.
- Full trust (`runFullTrust`) is the only capability. Windows.Desktop, 10.0.19041 or later, x64, `en-AU` resources.
- The payload is a self-contained win-x64 publish, because no .NET Desktop Runtime framework package exists for MSIX. The cost: about 69 MB, and .NET security fixes reach Store users only through an RDPlex update, so each .NET 10 servicing release that fixes a security issue needs a Store build (docs/STORE-SUBMISSION.md).
- Version: `Directory.Build.props` plus `.0`, because the Store reserves the fourth part.
- Logos are drawn from `Assets/RDCM.ico`'s shapes by `New-RdcmStoreImages.ps1`, which fails if they drift from the icon.

**Where packaged RDPlex keeps its data.** In `%USERPROFILE%\.rdcm`, chosen by `DataLocation`. The installer and ZIP builds keep `%LOCALAPPDATA%\RDCM`.

| Option | Survives uninstall | Seen by the MSI build | Verdict |
|---|---|---|---|
| `%LOCALAPPDATA%\RDCM` as is | No: new files go to a private per-package folder that uninstall deletes | No | Rejected |
| `%LOCALAPPDATA%\RDCM` with `unvirtualizedResources` (`desktop6:FileSystemWriteVirtualization` or flexible virtualization) | Yes | Yes (shared) | Rejected: Microsoft reserves the capability for "certain types of desktop PC games… It is not intended to be used for other scenarios", and an unapproved restricted capability fails certification |
| Package `LocalState` | No | No | Rejected |
| `Documents\RDCM` | Yes | No | Rejected: synced by OneDrive folder backup, guarded by Controlled folder access, mixed with the user's own files |
| **`%USERPROFILE%\.rdcm`** | Yes | No, copied once at first start | **Adopted** |

Microsoft documents the behaviour this relies on. New files and folders that a packaged app creates under AppData are redirected to a per-package location, and uninstall removes those redirected writes ([behind the scenes](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)). And "Apart from AppData, the app can write to any location where the user has write access, including other parts of %userprofile%" ([flexible virtualization](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)). The dot-folder form is the one Windows' own OpenSSH uses (`%USERPROFILE%\.ssh`).

**Moving from the MSI.** No mechanism lets an MSIX remove an MSI. Microsoft recommends a first-run import for side-by-side installs ([packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)). The first time the packaged app starts, `DataLocation.CopyInstallerData` copies `%LOCALAPPDATA%\RDCM` into the Store folder, but only when the Store folder doesn't exist yet. The copy happens after the single-instance check and before any store opens:
- It copies every file and subfolder, hidden files included: profiles, preferences, templates, saved views, backups, upgrade checkpoints, `.newer-*`, `.corrupt-*` and `.invalid` files, and logs. The installer folder is only read.
- The copy goes into `.rdcm.copying` first. Each file is compared with its source (SHA-256), a note (`copied-from-installer-version.txt`) is added, and only then is the folder renamed to `.rdcm`. A failure deletes the staging folder and creates nothing; RDPlex says so and exits, and the next start tries again.
- Nothing is copied while the GitHub version runs (its single-instance mutex, which is named after the folder, exists), and the copy fails if the folder contains a link. Each file is flushed to the disk, and the source is listed again before the rename. If the copy fails, the message names the file by its relative path, never a full path, and says to move that file aside if it keeps failing.
- An existing Store folder is never merged or replaced. From then on the two folders are separate: the user guide says to uninstall the GitHub version after moving, and to take connections back with an export and an import (RDPlex has no in-app workspace restore).

**Which build is the Store build.** A process with package identity, or one started from a package layout (an `AppxManifest.xml` beside `RDPlex.exe`, which the MSI and ZIP never ship). The second test covers a start, such as a jump-list relaunch, that might reach the packaged executable without identity: it still uses the Store folder.

**Roaming profiles.** `%LOCALAPPDATA%` never roams, but the rest of `%USERPROFILE%` does when an organisation uses roaming profiles, so the Store version's connections can follow the user to other PCs. They hold no passwords. Where that's unwanted, the GitHub MSI keeps its data local.

**Recovery mechanisms.** All of them live inside the workspace folder and take their paths from the stores, so they work unchanged in the Store folder: forward-compatible reads, recovery points, upgrade checkpoints, `.newer-*` and `.corrupt-*` retention, and the backup fallback. Windows doesn't redirect anything there. The single-instance and `--connect` names derive from the folder, so a Store window and an MSI window never hand requests to each other.

**Other packaged-app rules checked.** RDPlex never writes beside its executable and needs no elevation. It starts no command shells (Windows 10 S mode); it only opens a folder through the shell. The jump list uses the app's own executable path, which Microsoft allows, and is rebuilt at every start, so updates that change the path refresh it.

**Tests.** `DataLocationChecks` (3 checks: paths, a whole byte-identical copy, the edges and failures). `rdcm-msix.yml` builds the upload package and a test-signed copy. On a hosted runner it installs the GitHub MSI with synthetic data, then installs the test-signed MSIX and starts it with `--connect`. It checks the copy, the profile list and a live connection to the runner's own Remote Desktop host, that nothing was written to the MSI folder or redirected AppData, and the folders after the MSI uninstall, the package removal and a reinstall (`Test-RdcmMsix.ps1`).

## TD-13 mRemoteNG import

**Status:** Adopted 21 December 2026 for 2.4 (the owner delegated the Phase 6 scope), implemented in `MremotengFileImport.cs`. **Backlog:** A12. It reuses the RDCMan import's review path and safety rules ([TD-03](#td-03-rdcman-rdg-import-deferred)).

**Evidence.** mRemoteNG's own source (read 21 December 2026 from its GitHub repository: the `v1.76.20` release, the 1.77 and 1.78 pre-releases and the development branch) settles the format. `confCons.xml` has a root `Connections` element in the `http://mremoteng.org` namespace with a `ConfVersion` (2.6 from mRemoteNG 1.75 and 1.76, 2.7 to 2.9 from later builds, with the same node layout; mRemoteNG reads a comma as the decimal point). Folders and connections are nested `Node` elements without a namespace (`Type` `Container` or `Connection`; a node without a type is a connection). Settings are attributes, and each inheritable setting has an `Inherit…` flag beside it (`InheritDescription` for `Descr`, `InheritUseConsoleSession` for `ConnectToConsole`). Format 2.6 writes every flag; later formats write only the true ones. mRemoteNG ignores the flags of a node at the top of the tree, so inheritance ends at the top-level folder's own values. A setting no node stores takes mRemoteNG's own defaults on the PC that saved the file (user settings), except a missing port, which mRemoteNG reads as 0 and replaces with the protocol's port. Enum values are written as names and read as names or numbers. Passwords (`Password`, `RDGatewayPassword`, `VNCProxyPassword`, the development branch's `RDGatewayAccessToken`) are encrypted with a key derived from the root password, which is a published default unless the user sets one, so a file's passwords can often be decrypted by anyone who has it. "Completely encrypt connection file" replaces the root's children with one encrypted text node.

**Scope.**

- **Read:** `.xml` files whose root is mRemoteNG's `Connections` element (in its namespace or none) with `ConfVersion` 2.6 or later below 3. Older formats, RDCMan files and other XML are refused with a reason. The XML is streamed with `DtdProcessing.Prohibit`, no `XmlResolver`, comments and processing instructions ignored, at most 16 MiB, 64 nested elements, 32 folder levels, 200,000 elements, 1,024 attributes on one element and 1,000 connections; a value is kept to 4,096 characters. Any violation refuses the whole file with its reason.
- **Imported:** for Remote Desktop connections only, the name (or the computer when it has none), the computer (`Hostname`, validated as an `.rdp` file's address is, without an inline port), the port (3389 when none is stored or it is 0), the user name with its domain as `DOMAIN\user`, the description as notes (its lines kept), the folder tree as `File/Folder/Subfolder` groups (with the RDCMan import's 256-character path rule and case-only join), and the RD Gateway when it maps cleanly to B13: `Always` is the gateway, `Detect` is the gateway bypassed for local addresses, `Never` is direct, and "use the connection's credentials" `Yes` is the shared sign-in. A gateway row starts as **Skip** with **Add with its RD Gateway**, as for `.rdp` files ([TD-02](#td-02-rdp-file-import)). Inheritance is followed through the folders as mRemoteNG follows it.
- **Defaults are named, not guessed:** a protocol, gateway or gateway sign-in setting no node stores depended on mRemoteNG's defaults on the saving PC, so RDPlex treats the connection as Remote Desktop, direct, or with a separate gateway sign-in, and the row says so. A gateway row also says its route, as an `.rdp` file's does.
- **Never imported:** passwords, gateway user names, passwords, domains and access tokens. Their values are never read into RDPlex; the review says when a saved password was discarded and lists a separate gateway sign-in. RDPlex never decrypts anything in the file, even with mRemoteNG's default key. Connect to console, external programs, the Wake-on-LAN MAC address, the user field and smart-card or other gateway sign-in methods are listed per connection when set; sign-in and authentication (CredSSP, server authentication), local resource, display, idle timeout and Remote Desktop version settings are listed by category when they differ from mRemoteNG's defaults (1.76's or 1.78's); everything else (icons, panels, tab colours and other protocols' settings) is passed over, and the summary says no other mRemoteNG setting is applied.
- **Skipped connections:** other protocols (SSH, VNC, Telnet, HTTP and so on, each named), a gateway whose usage or host can't be read one way only (a hidden or control character refuses a host rather than being removed), load-balancing information, connection-broker redirection (`UseRedirectionServerName`), an SSH tunnel (`SSHTunnelConnectionName`), an external address provider such as AWS (`ExternalAddressProvider`), a start program (`StartProgram`) and a Hyper-V console connection (`UseVmId`), because a direct connection could bypass the route, reach another computer or run something else; and Restricted Admin mode or Remote Credential Guard (`UseRestrictedAdmin`, `UseRCG`), because a normal connection would hand the sign-in to the computer. A fully encrypted file is refused, and the reason says to use mRemoteNG's **File > Export to File…**, which is never encrypted as a whole.
- **Evidence:** automated checks with fictional fixtures in `tests/RDPlex.Tests/Fixtures/mremoteng` (nested folders and inheritance, synthetic password values, other protocols) and variants built in memory (full-file encryption, malformed and truncated XML, internal and external entities, other roots, namespaces and versions, unclear inheritance flags, top-level flags, enum numbers, every skipped route, every limit with positive controls including 16 MiB and 1,000 connections across files, a 4 MiB description shared by 1,000 connections, and the trace, saved file and recovery point searched for every synthetic secret). Mutation tests turned checks red with DTD parsing on and with top-level inheritance followed. An ECC security review and the project reviewer read the change; their findings (description cost, SSH tunnel and other route attributes, the start-program attribute name, gateway host cleaning, setting categories, the gateway route sentence) are fixed.

## TD-14 Rename to RDPlex, and the source layout

**Status:** Adopted 21 December 2026 for 2.5 (owner decisions: the name, and the layout). First release under the new name: 2.5.0.

**Why.** "RDCM" is common shorthand for Microsoft's Remote Desktop Connection Manager (RDCMan), so people searching for this project find the wrong tool or take it for Microsoft's. The owner chose **RDPlex** (RDP + multiplex: many Remote Desktop sessions in one window). Before choosing it, a search of GitHub and the web found no app or project with that name, and the Microsoft Store name "RDPlex" is reserved for this app in Partner Center (checked by the owner on 21 December 2026).

**What changes.**

- **Every name a person sees** reads RDPlex: window titles, dialogs, menus, About, messages, Go to entries, tooltips, accessible names, the jump list, notifications, the F1 reference, the docs, the issue forms, the Store files and the pictures. The first mention in README, the release notes and the Store description reads "RDPlex (formerly RDCM)", for at least two releases.
- **The program files** are `RDPlex.exe`, `RDPlex.dll`, `RDPlex.deps.json` and `RDPlex.runtimeconfig.json`. The product name (`Directory.Build.props`) is "RDPlex", so the Start menu shortcut and the Apps & features entry read "RDPlex". Release files are `RDPlex-<version>-win-x64.msi`, `RDPlex-<version>-win-x64.zip` and `RDPlex-<version>-win-x64-store.msix`, each with a `.sha256` file.
- **MSIX:** the package `DisplayName`, the tile's `DisplayName` and its short name read "RDPlex"; the entry point is `RDPlex.exe`.
- **The repository** becomes `behnamfaghih/RDPlex` (the one repository setting the owner approved). GitHub redirects the old links, and no workflow names the repository.

**What stays, and why.**

- **Compatibility:** the MSI `UpgradeCode`; the data folders (`%LOCALAPPDATA%\RDCM` for the MSI and ZIP builds, `%USERPROFILE%\.rdcm` for the Store build), the file names inside them and every saved format, including the format names written into files (`RDCM.WorkspaceBackup`, `RDCM.Profiles` and the others); the `--connect` argument; the single-instance and pipe names (`Local\RDCM.<hash>`, derived from the data folder), so an old RDCM and RDPlex never run at once on the same data and TD-12's first-start copy still sees an installer build that is running; the test harness's Credential Manager target names and the `RDCM_*` environment variables.
- **The install folder** stays `%LOCALAPPDATA%\Programs\RDCM`, like the data folder: moving it would gain nothing a person sees in the app and would change every installer check's path.
- **Internal names:** the `RDCM` namespace (and so every `x:Class`, `clr-namespace` and type name), the workflow and script file names (`New-RdcmMsix.ps1` and the others), the `RDCM_*` environment variables, the saved-format names, and the names of the required checks. Renaming the namespace would touch every source file, XAML class and pack URI for nothing a person sees, and the check names are part of branch protection.
- **The MSIX package identity** (`Name`, `Publisher`, the `STORE_*` repository variables) and the application `Id` "RDCM": the identity is fixed in Partner Center, and the application ID is part of the app's user model ID, so changing it would lose Start pins on the Store update.
- **History:** old release notes, tags, assets and the autopilot records keep "RDCM".

**Upgrade.** The renamed files are new Windows Installer components with new GUIDs and key paths under `HKCU\Software\RDPlex\Installer`, and the Start menu shortcut is a new component too. The major upgrade installs them, then removes the previous version, whose own components (still under `Software\RDCM\Installer`) take `RDCM.exe`, `RDCM.dll`, the other two files and the "RDCM - Remote Connection Manager" shortcut with them; reusing the old GUIDs for the new names would leave those files behind, and the old version's removal of its registry key would take the new key paths with it. The installer asks a running RDPlex.exe or RDCM.exe to close. The installer matrix upgrades the published 2.4.0 MSI on a hosted runner and checks that the data is kept, `RDCM.exe` and the old shortcut are gone, and Apps & features has exactly one entry. A taskbar pin of `RDCM.exe` points at a removed file after the upgrade, so the 2.5.0 notes say to pin RDPlex again.

**Store.** Submission 1 (2.2.0, "RDCM - Remote Connection Manager") is published under the old name. The 2.5.0 update chooses the reserved name "RDPlex" in its Store listing (`docs/STORE-SUBMISSION.md`); the package identity doesn't change.

**Source layout.** The repository root held about 146 files, 110 of them C# and XAML. The code moves out of it in a pull request of its own (`git mv`, so `git log --follow` keeps each file's history) before the rename:

- **Root:** README, LICENSE, CONTRIBUTING, SECURITY, CODE_OF_CONDUCT, `RDPlex.sln`, `Directory.Build.props` and the git files. `ACCESSIBILITY.md` moves to `docs/`.
- **`src/RDPlex/`:** `RDPlex.csproj`, `App.xaml` (it stays at the project root, where the WPF SDK looks for the application definition), `app.manifest`, `Assets/`, and one folder per area, described in [ARCHITECTURE.md](ARCHITECTURE.md#source-layout).
- **`tests/RDPlex.Tests/`:** `RDPlex.Tests.csproj`, the check runner and its fixtures. The runner is `RDPlex.Tests.exe`.
- `installer/`, `docs/`, `store/` and `.github/` stay where they are.

The move changes no shipped file's name or version: while it is on its own, the project keeps `AssemblyName` and `RootNamespace` `RDCM`, so the built files are `RDCM.exe` and the rest, with the same names and versions as before, which the move PR checks. Only `RDCM.dll`'s bytes differ: compiled pages carry their folder (`dialogs/settingsdialog.baml`) and `InternalsVisibleTo` names `RDPlex.Tests`. `Themes/` keeps its path inside the project, so the pack URIs of the theme dictionaries don't change; `MainWindow.xaml` names its icon as `../Assets/...`, because the same relative path would now resolve inside its folder.

---

## TD-15 A session in its own window

**Status:** Adopted 22 December 2026 for 2.6 (backlog B16, Phase 9 brief Part 3: spike first).

**Spike.** The live scenario `b16` moves a connected session's `SessionView` (toolbar, environment label and the Remote Desktop control's host) out of its tab into a new WPF window and back, five times, to another monitor where there is one, and records after each move whether the session is still connected, whether it is the same control window, whether a click puts the keyboard in the session, the display updates sent, and the process's handles and GDI and USER objects. The spike's version finally closed the window with the session still in it; the feature's version moves the session through Go to's commands and also requires the keyboard in the session right after each move.

- Hosted lab, Windows Server 2022, one 1024 × 768 monitor at 100% (run 50918223679): every move kept the session connected with the same control and no new `OnConnected`; a click put the keyboard in the session each time; one display update per move (the size changed); handles +9, GDI +4, USER +15 over five round trips. Closing the window with the session inside left it connected: WPF parks a hosted window whose parent goes away, as it does for an unselected tab.
- Owner PC, Windows 11, monitors 3440 × 1440 at 100% and 1920 × 1080 at 125%, test servers 1 and 2 (22 December, with the window alternating between the two monitors): every move kept the session connected with the same control and no new `OnConnected`, and nobody signed in again. Test server 1 took one display update per move (handles +85, GDI +6, USER +10 over five round trips); test server 2 takes no display updates (as in TD-05; handles −1, GDI +5, USER +4). Closing the window with the session inside left it connected on both. The workstation had locked itself, so synthetic clicks didn't reach the desktop and keyboard focus wasn't measured there; the hosted lab measured it.
- Feature, hosted lab (Go to's **Move session to new window** and **Move session back to tabs**; run 50924431628, and run 50926843622 after the review, which requires the keyboard right after each move): five round trips, connected with the same control and no new `OnConnected`, the keyboard in the session right after each move and after a click, no display updates (the window kept the tab's size), handles +0, GDI +4, USER +4.

**Design.**

- The tab stays in the strip, in its place, with a placeholder (**Show window**, **Move back to tabs**); the view moves, never the session. Nothing reconnects and nobody signs in again.
- Closing the window closes the tab with the tab's rules (it asks first when the session is active, over the window the close came from). `Ctrl+W` in the window, outside the remote desktop, does the same. Closing RDPlex closes every such window after its usual prompt.
- The window's title is the tab's label, so a Quick Connect session shows "Private Quick Connect *n*", never its address. Settings saved at exit list the sessions as before, and startup reopens them as tabs: where each window was isn't kept.
- Full screen, the return from it and a keyboard focus release work in the window the session is in: full screen covers that window's monitor, leaving it brings that window back, and `Ctrl+Alt+Right` focuses the window's toolbar (`Ctrl+Alt+Left` still opens the connection list in the main window). A session leaves full screen, and the Windows Security window closes, before it moves either way: both belong to the window that shows the session.
- The window has no owner, so it can sit on any monitor and has its own taskbar button.

## Sources

Microsoft documentation, read 11–12 December 2026:
- Remote Desktop ActiveX control: [IMsRdpClient::FullScreen](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclient-fullscreen), [OnEnterFullScreenMode](https://learn.microsoft.com/en-us/windows/win32/termserv/imstscaxevents-onenterfullscreenmode), [OnLeaveFullScreenMode](https://learn.microsoft.com/en-us/windows/win32/termserv/imstscaxevents-onleavefullscreenmode), [FullScreenTitle](https://learn.microsoft.com/en-us/windows/win32/termserv/imstscax-fullscreentitle), [ContainerHandledFullScreen](https://learn.microsoft.com/en-us/windows/win32/termserv/imstscadvancedsettings-containerhandledfullscreen), [DisplayConnectionBar](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings-displayconnectionbar), [PinConnectionBar](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings-pinconnectionbar), [ConnectionBarShowMinimizeButton](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings3-connectionbarshowminimizebutton), [ConnectionBarShowRestoreButton](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings3-connectionbarshowrestorebutton), [KeyboardHookMode](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientsecuredsettings-keyboardhookmode), [HotKeyFullScreen](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings-hotkeyfullscreen), [HotKeyFocusReleaseLeft](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings6-hotkeyfocusreleaseleft), [HotKeyFocusReleaseRight](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings6-hotkeyfocusreleaseright), [OnFocusReleased](https://learn.microsoft.com/en-us/windows/win32/termserv/imstscaxevents-onfocusreleased), [AllowCredentialSaving](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientnonscriptable4-allowcredentialsaving), [IMsRdpClientNonScriptable4](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientnonscriptable4)
- Credentials: [CredDeleteW](https://learn.microsoft.com/en-us/windows/win32/api/wincred/nf-wincred-creddeletew), [CREDENTIALW](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentialw)
- `.rdp` settings: [Supported RDP properties](https://learn.microsoft.com/en-us/azure/virtual-desktop/rdp-properties); redirection warnings: [Understanding security warnings](https://learn.microsoft.com/en-us/windows-server/remote/remote-desktop-services/remotepc/understanding-security-warnings)
- WPF: [Application.ThemeMode](https://learn.microsoft.com/en-us/dotnet/api/system.windows.application.thememode?view=windowsdesktop-10.0), [What's new in WPF for .NET 10](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/whats-new/net100), [Troubleshooting hybrid applications](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/troubleshooting-hybrid-applications), [Technology regions overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/technology-regions-overview)
