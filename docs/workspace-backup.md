# Workspace backup

In RDPlex, choose **Back up workspace…** in the **…** menu on Home or in **Go to…**. Review the category counts, choose whether to include connection notes, then select a new filename on a local drive. RDPlex verifies the file before publishing it. To keep any previous backup, choose a different filename.

To work by keyboard, press Tab through the review and Space to change the Notes and passphrase checkboxes. With a passphrase, Tab then reaches **Passphrase** (`Alt+A`) and **Confirm passphrase** (`Alt+F`). Activate **Choose location**, then enter a filename and confirm **Save** in the Windows dialog. After publication RDPlex says **Backup created**, with the file's name and folder, and that it checked the file.

Without a passphrase, the file is a plaintext ZIP containing sensitive configuration. It can reveal server addresses, Windows account names, groups, Tags, Saved View queries, template names, and any Notes you include. RDPlex exports no RDP passwords, stored credentials, or credential-store data. Free-text fields can still contain information you entered. Keep the backup private.

## Passphrase

Select **Protect with a passphrase** in the review (off each time), then type the same passphrase in **Passphrase** and **Confirm passphrase**. An empty passphrase or two that differ are refused before the location picker opens. The whole backup is encrypted with AES-256-GCM. The encrypted file is verified with the passphrase before it's published, and the dialog then says **Backup created** and that the file is encrypted.

- The passphrase is never saved: not in the backup, settings, logs, diagnostics or recent lists, and the fields refuse copying. Both fields are cleared after the backup and when the dialog closes.
- **A forgotten passphrase can't be recovered, and neither can the backup.** Keep the passphrase somewhere safe, apart from the backup.
- A wrong passphrase and a file changed or damaged since it was made can't be told apart: both get the same message, and nothing is changed.
- Versions 2.4 and earlier can't read an encrypted backup. They refuse it as a backup that couldn't be verified.
- The encryption protects the contents. Anyone with the file can still see its size and that it's an encrypted workspace backup.

## Clean-directory recovery

Use this technical procedure only on a Windows account with a genuinely absent RDPlex workspace directory (`%LOCALAPPDATA%\RDCM`). This is typically a new account or workstation. Keep RDPlex closed throughout. If RDPlex has already created profiles, settings, recovery files, or any other workspace data, stop. The application has no in-app workspace Restore.

1. Copy the backup to a regular folder on a local drive. Use the RDPlex source checkout of the version that made the backup, or of a later one (an earlier one can refuse a good backup), and build with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). In PowerShell, open the source checkout: its check runner is `tests\RDPlex.Tests` from 2.5 and `RDCM.Tests` at the root in 2.4 and earlier, so use the command paths that match your checkout.
   If the backup has a passphrase, first write a verified plaintext copy of it to a new file, typing the passphrase when asked (it isn't shown): `dotnet run --project .\tests\RDPlex.Tests\RDPlex.Tests.csproj -c Release -- --decrypt-workspace-backup 'C:\Backups\encrypted.rdcmbackup' 'C:\Backups\plaintext-copy.rdcmbackup'`. Use the copy in the next steps and delete it when recovery is finished: it holds the workspace in plaintext. A wrong passphrase or a changed file writes nothing. The block in step 2 stops at verification if it's given the encrypted backup itself.
2. Set `$backup` below to the absolute path of your backup. Run the block as one operation. It holds the backup open as read-only while the production validator checks it and while the approved entries are copied. It stages four exact files next to the absent workspace and moves the complete staged directory into place.
3. Start RDPlex after PowerShell reports success. Check profile counts, Favourites, a template, and a Saved View. Open-session history starts empty. Notes excluded from a backup appear blank in the clean workspace. In a backup made by RDPlex 2.7 or earlier, a template has its name, port and group only.

```powershell
$backup = 'C:\Backups\RDPlex-workspace-2026-12-07.rdcmbackup'
$workspace = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'RDCM'
if (Get-Item -LiteralPath $workspace -Force -ErrorAction SilentlyContinue) {
    throw 'Stop. The RDPlex workspace directory already exists.'
}

Add-Type -AssemblyName System.IO.Compression
$readOnly = [IO.File]::Open($backup, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $verification = dotnet run --project .\tests\RDPlex.Tests\RDPlex.Tests.csproj -c Release -- --verify-workspace-backup $backup
    if ($LASTEXITCODE -ne 0) { throw 'Stop. The workspace backup did not verify.' }
    $heldDigest = (Get-FileHash -InputStream $readOnly -Algorithm SHA256).Hash
    if ($verification -notcontains "Archive SHA-256: $heldDigest") {
        throw 'Stop. The file open for copying differs from the verified backup.'
    }
    $readOnly.Position = 0

    $stage = Join-Path ([IO.Path]::GetDirectoryName($workspace)) ('RDCM-recovery-' + [Guid]::NewGuid().ToString('N'))
    $entries = [ordered]@{
        'profiles.json' = 'connections.json'
        'templates.json' = 'templates.json'
        'savedviews.json' = 'savedviews.json'
        'preferences.json' = 'settings.json'
    }
    $zip = [IO.Compression.ZipArchive]::new($readOnly, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        [IO.Directory]::CreateDirectory($stage) | Out-Null
        foreach ($name in $entries.Keys) {
            $inputEntry = $zip.GetEntry($name).Open()
            try {
                $outputFile = [IO.File]::Open((Join-Path $stage $entries[$name]), [IO.FileMode]::CreateNew)
                try { $inputEntry.CopyTo($outputFile); $outputFile.Flush($true) }
                finally { $outputFile.Dispose() }
            }
            finally { $inputEntry.Dispose() }
        }
    }
    finally { $zip.Dispose() }

    # Directory.Move fails if a workspace appeared during staging.
    [IO.Directory]::Move($stage, $workspace)
    'Recovery files are ready. Start RDPlex.'
}
finally { $readOnly.Dispose() }
```

If validation fails, obtain a known-good backup before continuing. If the final move fails, leave the existing RDPlex directory alone. The sibling `RDCM-recovery-…` directory may contain sensitive configuration from the attempted recovery.

## Format v1

The archive is a single-disk ZIP with exactly five case-sensitive ASCII root entries. The v1 writer uses Stored entries. The validator requires matching central and local headers, rejects extra metadata and encryption, and enforces the limits below before accepting any payload.

| Entry | Schema ID | Content and limit |
| --- | --- | --- |
| `manifest.json` | `RDCM.WorkspaceBackup` | 64 KiB. UTF-8 JSON with `format`, `formatVersion`, `createdUtc`, `createdByVersion`, `notesIncluded`, and `payloads`. |
| `profiles.json` | `RDCM.Profiles` | 32 MiB and 50,000 profiles. A native-compatible array of `Id`, `Name`, `Host`, `Port`, `Username`, `Group`, `Tags`, `LocalResources`, and optional `Notes`. Schema 2 adds the optional `MultilineNotes`, `Display`, `Environment` and `AdminSession`. |
| `templates.json` | `RDCM.Templates` | 1 MiB and 500 templates. Native v1 `Version` and `Templates` with `Id`, `Name`, `Port`, and `Group`. Schema 2 adds the optional `Username`, `Tags`, `LocalResources`, `Display` and `Environment`. |
| `savedviews.json` | `RDCM.SavedViews` | 8 MiB and 500 views. Native v1 `Version` and `Views` with `Id`, `Name`, `Search`, and `Mode`. Views with zero matches are valid. |
| `preferences.json` | `RDCM.PortablePreferences` | 2 MiB. A native-compatible object with `Appearance`, `CompactConnectionList`, `SidebarCollapsed`, `CollapsedGroups`, and `FavoriteProfileIds`. Every Favourite must refer to a profile in this bundle. Schema 2 adds the optional `PinnedViews`, `ConfirmProductionConnections`, `ReopenSessionsAtStartup` and `ArrowKeysLeaveSession`. |

The bundle version is 1. Each descriptor's `schemaVersion` versions its native-compatible payload. It's 1 for saved views, 1 to 4 for profiles, and 1 or 2 for templates and preferences. RDCM 2.3 writes profiles as schema 2 only when at least one profile sets a schema 2 member, so a workspace without them gives a file that RDCM 2.2 and older verify; they refuse a schema 2 file rather than misread it. A schema 1 payload may not set a schema 2 member, and a schema 2 descriptor must have at least one profile that sets one. From RDCM 2.4.0 (B13, B10), profiles are schema 3 when at least one profile has an RD Gateway or (B10) a maximum number of reconnect attempts: schema 3 may hold every schema 2 member plus `Gateway` and `ReconnectAttempts`, must have at least one profile with one of them, and RDCM 2.3.0 refuses it rather than misread it. A schema 1 or 2 payload may not set either. From RDPlex 2.5.0 (A13), profiles are schema 4 when at least one profile has Wake-on-LAN: schema 4 may hold every schema 3 member plus `WakeOnLan`, must have at least one profile with it, and RDCM 2.4.0 refuses it rather than misread it. A schema 1, 2 or 3 payload may not set it. From RDPlex 2.8.0 (I8), templates and preferences follow the same rule: each is schema 2 only when at least one of its schema 2 members is set, so a workspace without them gives a file that RDPlex 2.7.0 and older verify, and those versions refuse a file with them. Each descriptor has `name`, `schema`, `schemaVersion`, `bytes`, `count`, and `sha256`. SHA-256 is uppercase hexadecimal over the exact UTF-8 payload bytes. The count for preferences is 1. Digests establish integrity within the bundle. Anyone who changes the bundle can rebuild its digests.

`createdUtc` is an ISO 8601 date and time with UTC offset `+00:00` and optional fractional seconds. `createdByVersion` is the RDPlex product version. The archive and combined expanded content each have a 48 MiB cap. Profile names, account names, groups, and collapsed group names have a portable limit of 64 KiB of UTF-8 apiece. Each Note can be up to 256 KiB of UTF-8. Profile Tags, collapsed group count, templates, and Saved Views use RDPlex's product limits.

When Notes are excluded, the `Notes` property is absent from every profile. When included, it is present for every profile, including an empty string for an intentionally blank Note. `LocalResources` preserves the current Clipboard, Drives, Printers, and Microphone preferences or their absence.

Schema 2 members appear only when set, exactly as `connections.json` writes them. `MultilineNotes` holds a note of several lines exactly, with `\n` line breaks, while `Notes` holds its one-line form (non-blank lines, trimmed, joined by " / "); it appears only when Notes are included and must match `Notes`. `Display` holds the profile's display preferences (resolution, remote scale, start in full screen, Windows key combinations, monitors), each value only when it differs from its default. `Environment` holds the environment label, and `AdminSession` is written only when it's `true`. The schema 3 member `Gateway` holds the RD Gateway's `Host`, `Port` (443 unless set), `BypassForLocalAddresses` and `UseGatewaySignInForComputer`, as `connections.json` writes it; it never holds a sign-in. The schema 3 member `ReconnectAttempts` is a whole number from 0 (never reconnect) to 200, absent to leave Remote Desktop's own setting. The schema 4 member `WakeOnLan` holds the network card's `MacAddress` (as `AA-BB-CC-DD-EE-FF`), the IPv4 `BroadcastAddress` and the UDP `Port`, as `connections.json` writes them. A template's schema 2 members appear only when set, exactly as `templates.json` writes them. Of the preferences, `PinnedViews` lists the pinned views in their order, up to 10, each the `Id` of a view in this bundle; `ConfirmProductionConnections` is written only as `false`, when RDPlex doesn't ask before connecting to Production; and `ReopenSessionsAtStartup` and `ArrowKeysLeaveSession` are written only as `true`. Recents, session state, current search and active Saved View, layout and DPI, the connection list's width, the diagnostic log's setting, and recovery files are excluded.

RDPlex uses the workspace captured at review time. If a source changed outside the current window or has unresolved recovery, resolve the source issue and create a new backup. Cancellation before publication and a destination conflict leave earlier backups intact and return to the review, with your choices still there. After an abrupt process or power interruption, a sibling `.rdcm-backup-….tmp` may remain in the selected folder. Treat it as sensitive.

### Passphrase envelope (D4, 2.5)

A backup with a passphrase is one envelope around the complete v1 archive above, with the same `.rdcmbackup` extension. Integers are little-endian.

| Offset | Bytes | Field |
| --- | --- | --- |
| 0 | 8 | Magic `89 52 44 43 4D 45 4E 43` (`0x89` then `RDCMENC`). A v1 archive starts with `PK`. |
| 8 | 1 | Envelope version, 1. |
| 9 | 1 | Key derivation, 1: PBKDF2-HMAC-SHA256 of the passphrase's UTF-8 bytes. |
| 10 | 1 | Cipher, 1: AES-256-GCM. |
| 11 | 1 | Reserved, 0. |
| 12 | 4 | PBKDF2 iterations. Version 2.5 writes 600,000. |
| 16 | 16 | Salt, random for each backup. |
| 32 | 12 | Nonce, random for each backup. |
| 44 | 16 | GCM tag. |
| 60 | rest | The encrypted v1 archive, the same length as the archive. |

The 44 bytes before the tag are the associated data, so the whole header is authenticated with the archive. Salt and nonce come from the operating system's random number generator, and the 32-byte key is derived again for each backup. Readers refuse any other magic, version, key derivation, cipher or reserved value, fewer than 600,000 or more than 6,000,000 iterations, and an envelope without ciphertext or with more than 48 MiB of it, before deriving a key. After decryption, the archive passes exactly the validation and limits of a backup without a passphrase.
