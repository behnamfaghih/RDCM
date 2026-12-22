<#
.SYNOPSIS
    PLAN L8 / G11: confirms RDCM really registers its taskbar jump list with Windows.
.DESCRIPTION
    Hosted runners only, on a runner account that has never run RDCM. The script seeds the runner's own
    %LOCALAPPDATA%\RDCM with four fictional profiles (two favourites, one recent, one neither), starts the built
    RDPlex.exe normally (demo mode never publishes a jump list), and waits for Windows to write a
    %APPDATA%\Microsoft\Windows\Recent\CustomDestinations\*.customDestinations-ms file. Exactly one new or changed
    file may hold RDCM's entries; its name is the AppID Windows uses for RDCM, and the window's explicit
    AppUserModelID is recorded (empty: Windows derives it from RDPlex.exe's path). The file isn't parsed: the check looks
    for the UTF-16 text of each expected title, category and "--connect <id>" argument, and for the absence of the
    profile that is neither a favourite nor recent and of every host, username, group and note.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $RdcmPath,
    [Parameter(Mandatory)] [string] $EvidenceDirectory
)

$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Hosted runners only: this script writes RDPlex data for the current account.' }
$dataDirectory = Join-Path $env:LOCALAPPDATA 'RDCM'
if (Test-Path -LiteralPath $dataDirectory) { throw "$dataDirectory already exists; this script only seeds an account that has never run RDPlex." }
$RdcmPath = (Resolve-Path -LiteralPath $RdcmPath).Path
New-Item -ItemType Directory -Force -Path $EvidenceDirectory | Out-Null

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class RdcmShellWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid FormatId; public uint PropertyId; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    // The window's explicit System.AppUserModel.ID, or "" when Windows derives the ID from the executable's path.
    public static string AppUserModelId(long window)
    {
        var iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
        IPropertyStore store;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(new IntPtr(window), ref iid, out store));
        try
        {
            var key = new PropertyKey { FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), PropertyId = 5 };
            PropVariant value;
            store.GetValue(ref key, out value);
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : ""; }
            finally { PropVariantClear(ref value); }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }
}
'@

function Wait-For([scriptblock] $Condition, [int] $Seconds, [string] $What) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $value = & $Condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out after $Seconds s waiting for $What."
}

function Get-Registry([string] $path, [string] $name) {
    $item = Get-ItemProperty -LiteralPath $path -Name $name -ErrorAction SilentlyContinue
    if ($item) { $item.$name } else { $null }
}

# Fictional profiles. Only names may reach the taskbar, so every other field carries a marker the file must not contain.
$profiles = @(
    [ordered]@{ Id = '6f1b6a52-6a8e-4d55-9a51-0d6c3e7b1a01'; Name = 'Zulu jump server'; Host = 'zulu-host.example.test'; Port = 3389
                Username = 'EXAMPLE\zulu-user'; Group = 'Jump group marker'; Notes = 'zulu note marker' }
    [ordered]@{ Id = '6f1b6a52-6a8e-4d55-9a51-0d6c3e7b1a02'; Name = 'Alpha jump server'; Host = 'alpha-host.example.test'; Port = 3390
                Username = 'EXAMPLE\alpha-user'; Group = 'Jump group marker'; Notes = 'alpha note marker' }
    [ordered]@{ Id = '6f1b6a52-6a8e-4d55-9a51-0d6c3e7b1a03'; Name = 'Lima jump server'; Host = 'lima-host.example.test'; Port = 3389
                Username = 'EXAMPLE\lima-user'; Group = 'General'; Notes = '' }
    [ordered]@{ Id = '6f1b6a52-6a8e-4d55-9a51-0d6c3e7b1a04'; Name = 'Hidden jump server'; Host = 'hidden-host.example.test'; Port = 3389
                Username = 'EXAMPLE\hidden-user'; Group = 'General'; Notes = 'hidden note marker' }
)
$settings = [ordered]@{
    FavoriteProfileIds = @($profiles[0].Id, $profiles[1].Id)
    # The favourite in Recent isn't repeated there.
    RecentConnections = @(
        [ordered]@{ ProfileId = $profiles[2].Id; LastConnected = '2026-12-16T09:00:00+00:00' }
        [ordered]@{ ProfileId = $profiles[1].Id; LastConnected = '2026-12-15T09:00:00+00:00' }
    )
}
New-Item -ItemType Directory -Path $dataDirectory | Out-Null
ConvertTo-Json -InputObject @($profiles) -Depth 4 | Set-Content -LiteralPath (Join-Path $dataDirectory 'connections.json') -Encoding utf8NoBOM
$settings | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $dataDirectory 'settings.json') -Encoding utf8NoBOM

$expected = @(
    @{ What = 'category Favourites'; Text = 'Favourites' }
    @{ What = 'category Recent'; Text = 'Recent' }
    @{ What = 'favourite title'; Text = $profiles[1].Name }
    @{ What = 'favourite title'; Text = $profiles[0].Name }
    @{ What = 'recent title'; Text = $profiles[2].Name }
    @{ What = 'favourite argument'; Text = "--connect $($profiles[1].Id)" }
    @{ What = 'favourite argument'; Text = "--connect $($profiles[0].Id)" }
    @{ What = 'recent argument'; Text = "--connect $($profiles[2].Id)" }
)
$forbidden = @($profiles[3].Name, "--connect $($profiles[3].Id)") +
    @($profiles | ForEach-Object { $_.Host; $_.Username; $_.Notes }) + 'Jump group marker' | Where-Object { $_ }

$advanced = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
$summary = [ordered]@{
    os = [Environment]::OSVersion.VersionString
    image = "$env:ImageOS $env:ImageVersion"
    rdcmPath = $RdcmPath
    rdcmVersion = (Get-Item -LiteralPath $RdcmPath).VersionInfo.ProductVersion
    dataRoute = 'Runner account %LOCALAPPDATA%\RDCM seeded with fictional profiles (demo mode publishes no jump list)'
    startTrackDocsBefore = Get-Registry $advanced 'Start_TrackDocs'
    noRecentDocsHistoryUser = Get-Registry 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer' 'NoRecentDocsHistory'
    noRecentDocsHistoryMachine = Get-Registry 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer' 'NoRecentDocsHistory'
}
# Windows refuses custom jump list categories while recent items are switched off for the account. The runner is
# discarded afterwards; the value found is recorded above.
if ($summary.startTrackDocsBefore -eq 0) { Set-ItemProperty -LiteralPath $advanced -Name Start_TrackDocs -Value 1 -Type DWord }

$destinations = Join-Path $env:APPDATA 'Microsoft\Windows\Recent\CustomDestinations'
function Get-Destinations { if (Test-Path -LiteralPath $destinations) { @(Get-ChildItem -LiteralPath $destinations -File -Filter '*.customDestinations-ms') } else { @() } }
$summary.before = @(Get-Destinations | ForEach-Object { [ordered]@{ name = $_.Name; length = $_.Length; written = $_.LastWriteTimeUtc.ToString('o') } })

function Read-Bytes([string] $path) {
    # Windows may still be writing the file; try again on the next poll.
    try { ,[System.IO.File]::ReadAllBytes($path) } catch [System.IO.IOException] { [byte[]]@() }
}
function Get-Texts([byte[]] $bytes) {
    if ($bytes.Length -lt 2) { return @() }
    # UTF-16 strings at even or odd offsets, plus single-byte text for the link's ANSI path.
    @([System.Text.Encoding]::Unicode.GetString($bytes),
      [System.Text.Encoding]::Unicode.GetString($bytes, 1, [Math]::Max($bytes.Length - 1, 0)),
      [System.Text.Encoding]::Latin1.GetString($bytes))
}
function Test-Contains([string[]] $texts, [string] $value) {
    [bool]($texts | Where-Object { $_.IndexOf($value, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
}

$started = [DateTime]::UtcNow.AddSeconds(-2)
$process = Start-Process -FilePath $RdcmPath -PassThru
$failures = @()
try {
    $window = Wait-For { $process.Refresh(); if ($process.HasExited) { throw "RDPlex exited with $($process.ExitCode)." }; [long]$process.MainWindowHandle } 60 'the RDPlex window'
    $summary.windowTitle = $process.MainWindowTitle
    try { $summary.explicitAppUserModelId = [RdcmShellWindow]::AppUserModelId($window) }
    catch { $summary.explicitAppUserModelId = "unreadable: $($_.Exception.Message)" }

    $file = Wait-For {
        Get-Destinations | Where-Object { $_.LastWriteTimeUtc -ge $started -and
            (Test-Contains (Get-Texts (Read-Bytes $_.FullName)) $profiles[1].Name) } | Select-Object -First 1
    } 60 'a CustomDestinations file with RDPlex entries'
    Start-Sleep -Seconds 2
    $changed = @(Get-Destinations | Where-Object { $_.LastWriteTimeUtc -ge $started })
    $holding = @($changed | Where-Object { Test-Contains (Get-Texts (Read-Bytes $_.FullName)) $profiles[1].Name })
    if ($holding.Count -ne 1) { $failures += "Expected one file with RDPlex entries, found $($holding.Count)." }

    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $EvidenceDirectory $file.Name)
    $texts = Get-Texts $bytes
    $summary.file = [ordered]@{
        name = $file.Name
        appId = [IO.Path]::GetFileNameWithoutExtension($file.Name)
        length = $bytes.Length
        written = $file.LastWriteTimeUtc.ToString('o')
        sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        newOrChangedFiles = @($changed | ForEach-Object Name)
        rdcmPathInside = Test-Contains $texts $RdcmPath
        rdcmExeInside = Test-Contains $texts (Split-Path -Leaf $RdcmPath)
    }
    $summary.found = @($expected | ForEach-Object {
        $present = Test-Contains $texts $_.Text
        if (-not $present) { $failures += "Missing $($_.What): $($_.Text)" }
        [ordered]@{ what = $_.What; text = $_.Text; present = $present }
    })
    $summary.absent = @($forbidden | ForEach-Object {
        $present = Test-Contains $texts $_
        if ($present) { $failures += "Must not be on the taskbar: $_" }
        [ordered]@{ text = $_; present = $present }
    })
    if (-not ($summary.file.rdcmPathInside -or $summary.file.rdcmExeInside)) { $failures += "The items don't name $RdcmPath." }
} catch {
    $failures += $_.Exception.Message
} finally {
    if (-not $process.HasExited) {
        [void]$process.CloseMainWindow()
        if (-not $process.WaitForExit(20000)) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    $summary.exitCode = if ($process.HasExited) { $process.ExitCode } else { $null }
}

$summary.afterExit = @(Get-Destinations | ForEach-Object { [ordered]@{ name = $_.Name; length = $_.Length; written = $_.LastWriteTimeUtc.ToString('o') } })
$summary.dataFiles = @(Get-ChildItem -LiteralPath $dataDirectory -Recurse -File | ForEach-Object { $_.FullName.Substring($dataDirectory.Length + 1) })
$summary.failures = $failures
$summary.passed = $failures.Count -eq 0
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'summary.json') -Encoding utf8
Write-Host ($summary | ConvertTo-Json -Depth 6)
if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host "FAIL $_" }
    exit 1
}
Write-Host "PASS RDPlex's jump list is registered in $($summary.file.name) with its favourites and recent connection, names only."
