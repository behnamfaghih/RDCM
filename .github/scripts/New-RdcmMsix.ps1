#Requires -Version 7.2
<#
.SYNOPSIS
    Builds RDPlex's Microsoft Store package (MSIX) with the Windows SDK's MakePri and MakeAppx (TD-12). Signs nothing.

.DESCRIPTION
    1. Publishes src\RDPlex\RDPlex.csproj from clean, self-contained for win-x64, into -LayoutDir (no symbols, English resources only).
       With -ReuseLayout an existing layout that has RDPlex.exe is kept, so a second package with another identity doesn't
       publish again.
    2. Draws the package logos from src\RDPlex\Assets\RDCM.ico into <layout>\Images (New-RdcmStoreImages.ps1).
    3. Fills installer\msix\AppxManifest.xml with the identity and the four-part version: Directory.Build.props's
       version plus ".0", because the Store reserves the fourth part.
    4. Indexes the logos with MakePri (resources.pri) and packs the layout with MakeAppx (SHA-256 block map).

    The Store signs what is uploaded, so the upload package stays unsigned. Identity values must match Partner Center's
    Product identity page; the defaults are placeholders for local and test builds. Writes -PackagePath and
    <PackagePath>.json (identity, version, size, SHA-256, file count, SDK folder).
#>
param(
    [Parameter(Mandatory)][string]$PackagePath,
    [Parameter(Mandatory)][string]$LayoutDir,
    [string]$IdentityName = 'RDCM.Preview',
    [string]$Publisher = 'CN=RDCM Preview',
    [string]$PublisherDisplayName = 'Ben Faghih',
    [switch]$ReuseLayout,
    # A Windows SDK bin folder with makeappx.exe and makepri.exe; default: the newest x64 one installed.
    [string]$WindowsSdkBin
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $repoRoot 'src\RDPlex\RDPlex.csproj'

# Identity rules from the package manifest schema (Name: 3 to 50 letters, digits, dots and hyphens).
if ($IdentityName -notmatch '^[A-Za-z0-9][A-Za-z0-9.\-]{1,48}[A-Za-z0-9]$') { throw "IdentityName '$IdentityName' isn't a valid package name." }
if ($Publisher -notmatch '^CN=.+' -or $Publisher.Length -gt 8192) { throw 'Publisher must be a distinguished name that starts with CN=.' }
if ([string]::IsNullOrWhiteSpace($PublisherDisplayName) -or $PublisherDisplayName.Length -gt 256) { throw 'PublisherDisplayName must be 1 to 256 characters.' }

$version = (& dotnet msbuild $project -getProperty:Version -nologo).Trim()
if ($LASTEXITCODE -ne 0 -or $version -notmatch '^([1-9]\d{0,4})\.(\d{1,5})\.(\d{1,5})$' -or
    ($Matches[1..3] | Where-Object { [int]$_ -gt 65535 })) { throw "Can't make a Store version from '$version'." }
$packageVersion = "$version.0"

if (-not $WindowsSdkBin) {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $WindowsSdkBin = Get-ChildItem -LiteralPath $kits -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName 'x64' } |
        Where-Object { (Test-Path (Join-Path $_ 'makeappx.exe')) -and (Test-Path (Join-Path $_ 'makepri.exe')) } |
        Select-Object -First 1
}
if (-not $WindowsSdkBin) { throw 'No Windows SDK with makeappx.exe and makepri.exe was found.' }
$makeAppx = Join-Path $WindowsSdkBin 'makeappx.exe'
$makePri = Join-Path $WindowsSdkBin 'makepri.exe'

$LayoutDir = [IO.Path]::GetFullPath($LayoutDir)
$PackagePath = [IO.Path]::GetFullPath($PackagePath)
if ($PackagePath.StartsWith($LayoutDir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'The package must not be inside the layout.' }

# 1. Self-contained publish, always from clean (as the MSI's publish: an incremental WPF build can differ).
if (-not ($ReuseLayout -and (Test-Path -LiteralPath (Join-Path $LayoutDir 'RDPlex.exe')))) {
    if (Test-Path -LiteralPath $LayoutDir) { Remove-Item -LiteralPath $LayoutDir -Recurse -Force }
    & dotnet msbuild $project -restore -nologo -v:minimal '-t:Clean;Publish' -p:Configuration=Release -p:RuntimeIdentifier=win-x64 `
        -p:SelfContained=true -p:ContinuousIntegrationBuild=true -p:DebugType=None -p:DebugSymbols=false `
        -p:SatelliteResourceLanguages=en "-p:PublishDir=$($LayoutDir.TrimEnd('\'))\"
    if ($LASTEXITCODE -ne 0) { throw "The self-contained publish failed (exit $LASTEXITCODE)." }
}
foreach ($required in 'RDPlex.exe', 'RDPlex.dll', 'hostfxr.dll', 'coreclr.dll', 'PresentationFramework.dll', 'System.Windows.Forms.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $LayoutDir $required))) { throw "The layout has no $required, so it isn't a self-contained publish." }
}
if (Get-ChildItem -LiteralPath $LayoutDir -Recurse -File -Filter '*.pdb') { throw 'The layout contains symbol files.' }
foreach ($stale in 'AppxManifest.xml', 'resources.pri') { Remove-Item -LiteralPath (Join-Path $LayoutDir $stale) -Force -ErrorAction SilentlyContinue }

# 2. Logos.
& (Join-Path $PSScriptRoot 'New-RdcmStoreImages.ps1') -PackageDir (Join-Path $LayoutDir 'Images')

# 3. Manifest.
$escape = { param($value) [Security.SecurityElement]::Escape($value) }
$manifest = (Get-Content -LiteralPath (Join-Path $repoRoot 'installer\msix\AppxManifest.xml') -Raw).
    Replace('$IdentityName$', (& $escape $IdentityName)).
    Replace('$Publisher$', (& $escape $Publisher)).
    Replace('$PublisherDisplayName$', (& $escape $PublisherDisplayName)).
    Replace('$Version$', $packageVersion)
if ($manifest -match '\$[A-Za-z]+\$') { throw "A manifest value wasn't filled in: $($Matches[0])." }
[xml]$manifest | Out-Null
$manifestPath = Join-Path $LayoutDir 'AppxManifest.xml'
Set-Content -LiteralPath $manifestPath -Value $manifest -Encoding utf8NoBOM

# 4. Resource index, then the package. The MakePri configuration stays outside the layout.
$work = New-Item -ItemType Directory -Force -Path "$PackagePath.work"
try {
    $priConfig = Join-Path $work.FullName 'priconfig.xml'
    $output = & $makePri createconfig /cf $priConfig /dq en-AU /pv 10.0.0 /o 2>&1
    if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed (exit $LASTEXITCODE):`n$($output -join "`n")" }
    $output = & $makePri new /pr $LayoutDir /cf $priConfig /mn $manifestPath /of (Join-Path $LayoutDir 'resources.pri') /o 2>&1
    if ($LASTEXITCODE -ne 0) { throw "makepri new failed (exit $LASTEXITCODE):`n$($output -join "`n")" }
}
finally { Remove-Item -LiteralPath $work.FullName -Recurse -Force -ErrorAction SilentlyContinue }

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $PackagePath) | Out-Null
$output = & $makeAppx pack /d $LayoutDir /p $PackagePath /o /h SHA256 2>&1
if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed (exit $LASTEXITCODE):`n$($output -join "`n")" }

$summary = [ordered]@{
    package              = Split-Path -Leaf $PackagePath
    identityName         = $IdentityName
    publisher            = $Publisher
    publisherDisplayName = $PublisherDisplayName
    version              = $packageVersion
    bytes                = (Get-Item -LiteralPath $PackagePath).Length
    sha256               = (Get-FileHash -LiteralPath $PackagePath -Algorithm SHA256).Hash.ToLowerInvariant()
    files                = @(Get-ChildItem -LiteralPath $LayoutDir -Recurse -File).Count
    windowsSdk           = Split-Path -Leaf (Split-Path -Parent $WindowsSdkBin)
}
$summary | ConvertTo-Json | Set-Content -LiteralPath "$PackagePath.json" -Encoding utf8NoBOM
Write-Output ("Packed {0}: {1} {2}, {3:N0} bytes, {4} files, SHA-256 {5}." -f $summary.package, $IdentityName, $packageVersion, $summary.bytes, $summary.files, $summary.sha256)
