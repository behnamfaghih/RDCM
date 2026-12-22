#Requires -Version 7.2
<#
.SYNOPSIS
    Captures the README screenshots and the social preview with RDCM.Tests --screenshots.

.DESCRIPTION
    RDCM.Tests --screenshots seeds a temporary workspace from docs/screenshots/demo-profiles.json through RDCM's JSON
    import, opens RDCM's real window at 1280 x 800 on a 100 % display (it refuses any other scale) and saves PNG captures of
    RDCM's own windows only (PrintWindow; dialogs composed over the main window). Every connection is fictional, so each tab
    shows RDCM's honest state for it (still connecting to a documentation address, or the failure panel); no remote desktop
    is shown. It opens real windows, so run it on a GitHub-hosted runner (rdcm-screenshots.yml) or on an idle PC. Set the
    display first, for example with Set-RdcmDisplayScale.ps1 -Percent 100 -Width 1920 -Height 1080.

    Writes the PNGs and screenshots.log to -OutDir. Exit 0 when the capture succeeded, otherwise 1.
#>
param(
    [Parameter(Mandatory)][string]$OutDir,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    # Microsoft Store size (1600 x 900, RDCM.Tests --store-screenshots) for store/screenshots; no social preview.
    [switch]$Store
)

$ErrorActionPreference = 'Stop'
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$runner = Join-Path $repoRoot "tests\RDPlex.Tests\bin\$Configuration\net10.0-windows\RDPlex.Tests.exe"
if (-not (Test-Path -LiteralPath $runner)) { throw "Build RDPlex.Tests ($Configuration) first: $runner is missing." }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$log = Join-Path $OutDir 'screenshots.log'
$mode = if ($Store) { '--store-screenshots' } else { '--screenshots' }
& $runner $mode $OutDir 2>&1 | Tee-Object -FilePath $log
$exit = $LASTEXITCODE
$pictures = @(Get-ChildItem -LiteralPath $OutDir -Filter '*.png')
Write-Output "$($pictures.Count) pictures in $OutDir (exit $exit)."
if ($exit -ne 0 -or $pictures.Count -eq 0) { exit 1 }
exit 0
