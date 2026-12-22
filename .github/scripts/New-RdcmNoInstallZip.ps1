#Requires -Version 7.4
<#
.SYNOPSIS
    Builds the F4 no-install ZIP from the MSI's own publish step and checks its contents (G9, S21). Changes nothing outside
    -OutDir and the installer's publish folder.

.DESCRIPTION
    1. Runs the installer project's PublishRdcm target: the same clean, framework-dependent win-x64 publish (no symbols,
       ContinuousIntegrationBuild) that the MSI packages. That target already fails on any file outside RdcmShippedFile.
    2. Requires the publish folder, RdcmShippedFile and the install guide's ZIP section (docs/INSTALL.md) to name exactly the four expected files.
    3. Writes RDPlex-<version>-win-x64.zip with the in-box Compress-Archive (TD-07) and its .sha256 in sha256sum layout.
    4. Reopens the ZIP: exactly those four entries at its root (no folders, no duplicates), each byte-identical to the
       published file, and the checksum line matches the archive.
    Writes manifest.json (version, commit, names, sizes and SHA-256 values) to -OutDir.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RepoRoot,
    [Parameter(Mandatory)][string]$OutDir
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

# The four program files the MSI installs and the install guide (docs/INSTALL.md) promises; NoInstallZipChecks.Shipped holds the same list.
$Expected = @('RDPlex.exe', 'RDPlex.dll', 'RDPlex.deps.json', 'RDPlex.runtimeconfig.json')

function Assert-SameNames([string]$What, [string[]]$Actual) {
    $want = ($Expected | Sort-Object -CaseSensitive) -join ', '
    $got = (@($Actual) | Sort-Object -CaseSensitive) -join ', '
    $duplicates = @($Actual | Group-Object | Where-Object Count -gt 1)
    if ($duplicates -or -not [string]::Equals($got, $want, [StringComparison]::Ordinal)) {
        throw "$What names [$got] but the ZIP contract is [$want]."
    }
}

function Get-Sha256([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path

$version = (dotnet msbuild (Join-Path $RepoRoot 'src\RDPlex\RDPlex.csproj') -getProperty:Version -nologo).Trim()
if ($LASTEXITCODE -ne 0 -or $version -notmatch '^\d+\.\d+\.\d+$') { throw 'Could not resolve the three-part RDPlex version.' }

# 1. The MSI's payload, produced by the MSI's own target (no MSBuild node left running afterwards).
$wixproj = Join-Path $RepoRoot 'installer\RDCM.Installer.wixproj'
dotnet msbuild $wixproj -restore -t:PublishRdcm -p:Configuration=Release -nologo -nodeReuse:false
if ($LASTEXITCODE -ne 0) { throw "PublishRdcm failed ($LASTEXITCODE)." }
$publish = Join-Path $RepoRoot 'installer\obj\publish\Release'

# 2. Publish folder, installer list and install guide agree.
Assert-SameNames 'The publish folder' @(Get-ChildItem -LiteralPath $publish -Recurse -File |
    ForEach-Object { [IO.Path]::GetRelativePath($publish, $_.FullName).Replace('\', '/') })
Assert-SameNames 'RdcmShippedFile' @(([xml](Get-Content -LiteralPath $wixproj -Raw)).SelectNodes('//RdcmShippedFile') |
    ForEach-Object { $_.Include -split ';' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$section = [regex]::Match((Get-Content -LiteralPath (Join-Path $RepoRoot 'docs\INSTALL.md') -Raw), '(?ms)^### No-install ZIP.*?(?=^## |\z)').Value
# Only the list sentence: the next one names RDPlex.exe again (the embedded icon).
$promise = [regex]::Match($section, 'exactly the four program files[^:\r\n]*:(?<list>[^\r\n]*?)\.(?:\s|$)')
if (-not $promise.Success) { throw 'docs/INSTALL.md: the No-install ZIP section no longer lists the four program files.' }
Assert-SameNames 'The install guide ZIP section' @([regex]::Matches($promise.Groups['list'].Value, '`([^`]+)`') | ForEach-Object { $_.Groups[1].Value })

# 3. The archive and its checksum line.
$zipName = "RDPlex-$version-win-x64.zip"
$zip = Join-Path $OutDir $zipName
Remove-Item -LiteralPath $zip, "$zip.sha256" -ErrorAction SilentlyContinue
Compress-Archive -LiteralPath ($Expected | ForEach-Object { Join-Path $publish $_ }) -DestinationPath $zip -CompressionLevel Optimal
$zipHash = Get-Sha256 $zip
"$zipHash  $zipName" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii

# 4. Reopen and compare entry by entry.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$entries = [Collections.Generic.List[object]]::new()
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($entry in $archive.Entries) {
        $stream = $entry.Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() } finally { $stream.Dispose() }
        $entries.Add([ordered]@{ name = $entry.FullName; size = $entry.Length; sha256 = $hash })
    }
}
finally { $archive.Dispose() }
Assert-SameNames 'The ZIP' @($entries | ForEach-Object { $_.name })
foreach ($entry in $entries) {
    $published = Get-Sha256 (Join-Path $publish $entry.name)
    if ($entry.sha256 -ne $published) { throw "ZIP entry $($entry.name) differs from the published file." }
}
$line = (Get-Content -LiteralPath "$zip.sha256" -Raw).Trim()
if ($line -notmatch '^(?<h>[0-9a-f]{64})  (?<n>\S+)$' -or $Matches.n -cne $zipName -or $Matches.h -ne (Get-Sha256 $zip)) {
    throw "Checksum line '$line' doesn't match $zipName."
}

$manifest = [ordered]@{
    version   = $version
    # On pull_request, GITHUB_SHA is the test merge commit; the workflow passes the PR head as RDCM_HEAD_SHA.
    commit    = if ($env:RDCM_HEAD_SHA) { $env:RDCM_HEAD_SHA } else { (git -C $RepoRoot rev-parse HEAD).Trim() }
    checkout  = (git -C $RepoRoot rev-parse HEAD).Trim()
    zip       = $zipName
    zipSize   = (Get-Item -LiteralPath $zip).Length
    zipSha256 = $zipHash
    entries   = @($entries | Sort-Object { $_.name } -CaseSensitive)
    publish   = 'dotnet msbuild installer\RDCM.Installer.wixproj -restore -t:PublishRdcm -p:Configuration=Release'
    agreement = 'publish folder, RdcmShippedFile, install guide ZIP section and ZIP entries name the same four files; entries byte-match the publish output'
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutDir 'manifest.json') -Encoding utf8
Write-Host "ZIP $zipName ($($manifest.zipSize) bytes) SHA-256 $zipHash"
$entries | ForEach-Object { Write-Host ("  {0,-26} {1,9} {2}" -f $_.name, $_.size, $_.sha256) }
