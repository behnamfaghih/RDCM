#Requires -Version 7.2
<#
  Upgrade from a published release on a disposable GitHub-hosted windows-2022 runner. -From 2.4.0 is the rename upgrade
  (TD-14): the published 2.4.0 MSI installs RDCM.exe and the "RDCM - Remote Connection Manager" shortcut; the candidate
  built from this source installs RDPlex.exe and the "RDPlex" shortcut as new components, and its major upgrade must take
  the old ones away. -From 2.5.0, 2.6.0 and 2.7.0 are upgrades from RDPlex releases, which have the candidate's file and shortcut
  names, so the candidate must be a later version. Synthetic data only, silent installs, no remote connection:
    1. Download the published MSI (SHA-256 pinned; stops on a mismatch before the MSI is opened).
    2. Seed synthetic data in %LOCALAPPDATA%\RDCM and record each file's SHA-256.
    3. Install the published release: its files and version, its shortcut, its installer key, one Apps & features entry.
    4. Install the candidate: the RDPlex files with its version and no RDCM file, any old shortcut gone, RDPlex.lnk
       pointing at RDPlex.exe, one Apps & features entry "RDPlex", Software\RDPlex\Installer (instead of
       Software\RDCM\Installer from 2.4.0), and every data file byte-identical.
    5. Start RDPlex.exe: a top-level window titled "RDPlex" within 60 s, closed normally within 30 s.
    6. Uninstall the candidate: install folder, Apps & features entry, installer key and shortcut gone; the data kept.
  Writes rename-upgrade-results.json, end-state.json and the msiexec logs to -LogRoot, and a summary to the job summary.
#>
param(
    [Parameter(Mandatory = $true)] [string] $CandidateDir,  # RDPlex-<version>-win-x64.msi + publish-sha256.txt
    [Parameter(Mandatory = $true)] [string] $LogRoot,
    [ValidateSet('2.4.0', '2.5.0', '2.6.0', '2.7.0')] [string] $From = '2.4.0',
    [switch] $ConfirmDisposableRunner
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$UpgradeCode  = '{D947A4CF-AA53-4997-B8AC-96D8B44CD780}'   # installer/Package.wxs, the same in every version
$OldFiles     = 'RDCM.exe', 'RDCM.dll', 'RDCM.runtimeconfig.json', 'RDCM.deps.json'
$NewFiles     = 'RDPlex.exe', 'RDPlex.dll', 'RDPlex.runtimeconfig.json', 'RDPlex.deps.json'
$AppProcesses = 'RDPlex', 'RDCM'
$NewName      = 'RDPlex'                             # the candidate's, and its main window's title
# The published releases, pinned. Name is the product name, shortcut and Apps & features entry.
$source = @{
    '2.4.0' = @{ Url = 'https://github.com/behnamfaghih/RDPlex/releases/download/v2.4.0/RDCM-2.4.0-win-x64.msi'
                 Sha = '03722d91b805911e305d23d53fcd9fcfa118b4182334adaa4ec3ef9f79fc5214'; Files = $OldFiles
                 Name = 'RDCM - Remote Connection Manager'; Key = 'HKCU:\Software\RDCM\Installer' }
    '2.5.0' = @{ Url = 'https://github.com/behnamfaghih/RDPlex/releases/download/v2.5.0/RDPlex-2.5.0-win-x64.msi'
                 Sha = '3ab8d7e81be56cd67b88f4cdc9a069cec4efbf9fec6a330edd2adda9671a0682'; Files = $NewFiles
                 Name = 'RDPlex'; Key = 'HKCU:\Software\RDPlex\Installer' }
    '2.6.0' = @{ Url = 'https://github.com/behnamfaghih/RDPlex/releases/download/v2.6.0/RDPlex-2.6.0-win-x64.msi'
                 Sha = 'fd3e06cb2343f9d726c1de8ff1254b6c4d8fccb2fc07eca8931558a12bc53620'; Files = $NewFiles
                 Name = 'RDPlex'; Key = 'HKCU:\Software\RDPlex\Installer' }
    '2.7.0' = @{ Url = 'https://github.com/behnamfaghih/RDPlex/releases/download/v2.7.0/RDPlex-2.7.0-win-x64.msi'
                 Sha = 'd3aba59ca6b04c8367078eb6d1dab17643f57992c6d03ec761065a25478e9f45'; Files = $NewFiles
                 Name = 'RDPlex'; Key = 'HKCU:\Software\RDPlex\Installer' }
}[$From]
$PublishedUrl = $source.Url
$PublishedSha = $source.Sha
$OldName      = $source.Name
$Renamed      = $OldName -cne $NewName               # 2.4.0: the upgrade also renames
$installDir   = Join-Path $env:LOCALAPPDATA 'Programs\RDCM'   # the folder keeps its name (TD-14)
$userdata     = Join-Path $env:LOCALAPPDATA 'RDCM'
$startMenu    = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)   # per-user ProgramMenuFolder
$OldShortcut  = Join-Path $startMenu "$OldName.lnk"
$NewShortcut  = Join-Path $startMenu "$NewName.lnk"
$OldKey       = $source.Key
$NewKey       = 'HKCU:\Software\RDPlex\Installer'

$results = [Collections.Generic.List[object]]::new()
function Add-Row([string] $Name, [string] $Outcome, [string] $Detail = '') {
    $results.Add([pscustomobject]@{ Check = $Name; Outcome = $Outcome; Detail = $Detail })
    $prefix = @{ PASS = ''; FAIL = '::error::' }[$Outcome]
    Write-Host "$prefix$Outcome $Name $Detail"
}
# Every step depends on the state left by the previous one, so any failure stops the check.
function Check([string] $Name, [bool] $Ok, [string] $Detail = '') {
    Add-Row $Name $(if ($Ok) { 'PASS' } else { 'FAIL' }) $Detail
    if (-not $Ok) { throw "Stopped: $Name" }
}
function Get-Sha([string] $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# --- Safeguards: disposable hosted runner only -----------------------------------------------------------------------
if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or
    $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:ImageOS -ne 'win22') {
    throw "Refusing to run: this check installs and removes the published $From and RDPlex and writes their data. It needs a disposable GitHub-hosted windows-2022 runner and -ConfirmDisposableRunner."
}
if (Test-Path -LiteralPath $LogRoot) { throw "Log folder already exists: $LogRoot" }
New-Item -ItemType Directory -Path $LogRoot | Out-Null

# --- Packages (same COM queries as Test-RdcmInstallerMatrix.ps1) ----------------------------------------------------
$wi = New-Object -ComObject WindowsInstaller.Installer
function Get-MsiValue([string] $Msi, [string] $Query) {
    $db = $wi.OpenDatabase($Msi, 0)
    $view = $db.OpenView($Query)
    try {
        [void]$view.Execute()
        $row = $view.Fetch()
        [string]$value = if ($null -ne $row) { [string]$row.StringData(1) } else { '' }
    }
    finally { [void]$view.Close() }
    return $value
}
function Get-Property([string] $Msi, [string] $Name) {
    Get-MsiValue $Msi ('SELECT `Value` FROM `Property` WHERE `Property` = ''{0}''' -f $Name)
}
# $Files is the package's program files, its executable first. A pinned digest is checked before the MSI is opened.
function Get-Package([string] $Msi, [string] $Label, [string] $PinnedSha, [string] $HashFile, [string[]] $Files) {
    $path = (Resolve-Path -LiteralPath $Msi).Path
    $sha = Get-Sha $path
    if ($PinnedSha) { Check "$Label SHA-256 matches the pinned value" ($sha -eq $PinnedSha) $sha }
    $pkg = [pscustomobject]@{
        Path = $path; Sha = $sha; Version = Get-Property $path 'ProductVersion'; Code = Get-Property $path 'ProductCode'
        Name = Get-Property $path 'ProductName'; UpgradeCode = Get-Property $path 'UpgradeCode'
        Hashes = @{}; Files = $Files; Exe = Join-Path $installDir $Files[0]
    }
    Check "$Label UpgradeCode is $UpgradeCode" ($pkg.UpgradeCode -eq $UpgradeCode) $pkg.UpgradeCode
    if ($HashFile) {
        $lines = @(Get-Content -LiteralPath $HashFile)
        foreach ($line in $lines) {
            if ($line -match '^([0-9a-f]{64})  ([^\\/:]+)$' -and $Files -ccontains $Matches[2]) { $pkg.Hashes[$Matches[2]] = $Matches[1] }
        }
        # Only the four shipped file names, once each: no other line, duplicate or path.
        Check "$Label publish manifest lists exactly the four shipped files once each" ($lines.Count -eq $Files.Count -and $pkg.Hashes.Count -eq $Files.Count) ($pkg.Hashes.Keys -join ', ')
    }
    $pkg
}

# --- Installed state -------------------------------------------------------------------------------------------------
function Assert-Files($Pkg, [string] $Step) {
    $missing = @($Pkg.Files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $installDir $_)) })
    Check "${Step}: $($Pkg.Files -join ', ') present" ($missing.Count -eq 0) "missing: $missing"
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Pkg.Exe).FileVersion
    Check "${Step}: $(Split-Path $Pkg.Exe -Leaf) file version $($Pkg.Version).0" ($version -eq "$($Pkg.Version).0") $version
    foreach ($file in @($Pkg.Hashes.Keys)) {
        Check "${Step}: $file matches the candidate's publish output" ((Get-Sha (Join-Path $installDir $file)) -eq $Pkg.Hashes[$file])
    }
    $other = @(@($OldFiles) + @($NewFiles) | Where-Object { $Pkg.Files -notcontains $_ })
    $left = @($other | Where-Object { Test-Path -LiteralPath (Join-Path $installDir $_) })
    Check "${Step}: $($other -join ', ') absent" ($left.Count -eq 0) "left: $left"
}
# Apps & features, two ways: Windows Installer's products for the UpgradeCode (MsiEnumRelatedProducts), and the
# Uninstall entries Windows lists (current user and machine, both registry views) named like RDPlex or RDCM.
# Callers wrap the results in @(): PowerShell unrolls an empty or one-item array returned from a function.
function Get-RelatedProducts { @(foreach ($code in $wi.RelatedProducts($UpgradeCode)) { [string]$code }) }
function Get-UninstallEntries {
    $roots = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
             'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'
    @(foreach ($root in $roots) {
        foreach ($key in @(Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
            $display = [string]$key.GetValue('DisplayName')
            if ($display -match '^(RDPlex|RDCM)\b') {
                [pscustomobject]@{ Key = $key.Name; Code = $key.PSChildName; DisplayName = $display; DisplayVersion = [string]$key.GetValue('DisplayVersion') }
            }
        }
    })
}
function Assert-AppsEntry($Pkg, [string] $Step) {
    $related = @(Get-RelatedProducts)
    Check "${Step}: Windows Installer lists only $($Pkg.Version) $($Pkg.Code) for the UpgradeCode" ($related.Count -eq 1 -and $related[0] -eq $Pkg.Code) ($related -join ', ')
    $name = [string]$wi.ProductInfo($Pkg.Code, 'ProductName')
    $version = [string]$wi.ProductInfo($Pkg.Code, 'VersionString')
    Check "${Step}: installed product is '$($Pkg.Name)' $($Pkg.Version)" ($name -ceq $Pkg.Name -and $version -eq $Pkg.Version) "'$name' $version"
    $entries = @(Get-UninstallEntries)
    Check "${Step}: exactly one Apps & features entry, '$($Pkg.Name)' $($Pkg.Version)" ($entries.Count -eq 1 -and $entries[0].Code -eq $Pkg.Code -and
        $entries[0].DisplayName -ceq $Pkg.Name -and $entries[0].DisplayVersion -eq $Pkg.Version) (@($entries | ForEach-Object { "$($_.Key) '$($_.DisplayName)' $($_.DisplayVersion)" }) -join '; ')
}
$shell = New-Object -ComObject WScript.Shell
function Assert-Shortcut([string] $Step, [string] $Path, [string] $Exe) {
    Check "${Step}: shortcut $(Split-Path $Path -Leaf) present" (Test-Path -LiteralPath $Path -PathType Leaf) $Path
    $target = [string]$shell.CreateShortcut($Path).TargetPath
    # Compared by name and content too, in case Windows stored a short (8.3) form of the path.
    $same = [bool]$target -and ($target -eq $Exe -or ((Split-Path $target -Leaf) -eq (Split-Path $Exe -Leaf) -and (Test-Path -LiteralPath $target -PathType Leaf) -and
        (Get-Sha $target) -eq (Get-Sha $Exe)))
    Check "${Step}: $(Split-Path $Path -Leaf) targets $(Split-Path $Exe -Leaf) in the install folder" $same $target
}

# --- Data ------------------------------------------------------------------------------------------------------------
function Get-DataHashes {
    $map = @{}
    Get-ChildItem -LiteralPath $userdata -File -Force -Recurse | ForEach-Object {
        $map[[IO.Path]::GetRelativePath($userdata, $_.FullName)] = Get-Sha $_.FullName
    }
    $map
}
# Installer steps leave every data file byte-identical. The app rewrites settings.json when it closes, so after an app
# run that file must still be valid synthetic settings and becomes the new reference.
function Assert-Data([string] $Step, [switch] $AppRan) {
    Check "${Step}: data folder present" (Test-Path -LiteralPath $userdata -PathType Container)
    $now = Get-DataHashes
    $missing = @($script:data.Keys | Where-Object { -not $now.ContainsKey($_) })
    $changed = @($script:data.Keys | Where-Object { $now.ContainsKey($_) -and $now[$_] -ne $script:data[$_] -and
                                                     -not ($AppRan -and $_ -eq 'settings.json') })
    $added = @($now.Keys | Where-Object { -not $script:data.ContainsKey($_) })
    Check "${Step}: every data file kept byte-identical" ($missing.Count + $changed.Count -eq 0) "missing: $missing; changed: $changed; added: $added"
    if ($AppRan) {
        $settings = Get-Content -LiteralPath (Join-Path $userdata 'settings.json') -Raw | ConvertFrom-Json
        Check "${Step}: settings.json still valid synthetic settings" ($settings.Appearance -eq 'Dark')
        $script:data = $now
    }
}

# --- msiexec ---------------------------------------------------------------------------------------------------------
function Invoke-Msi([string] $Name, [string] $Arguments, [int] $Expected) {
    $script:seq++
    $log = Join-Path $LogRoot ('{0:D2}-{1}.log' -f $script:seq, $Name)
    $p = Start-Process msiexec.exe -ArgumentList "$Arguments /qn /norestart /L*v `"$log`"" -PassThru; $null = $p.Handle
    if (-not $p.WaitForExit(600000)) { $p.Kill(); Check "$Name finished within 10 min" $false }
    Check "$Name exit code $Expected" ($p.ExitCode -eq $Expected) "exit $($p.ExitCode); $(Split-Path $log -Leaf)"
}
function Install-Msi([string] $Name, $Pkg) {
    Check "${Name}: package digest unchanged before msiexec" ((Get-Sha $Pkg.Path) -eq $Pkg.Sha)
    Invoke-Msi $Name "/i `"$($Pkg.Path)`"" 0
}

# --- Rename upgrade --------------------------------------------------------------------------------------------------
$script:seq = 0; $script:probe = $null; $failed = $false
try {
    Check 'Interactive desktop session (step 5 starts the app)' ([Environment]::UserInteractive -and (Get-Process -Id $PID).SessionId -ne 0)
    Check 'No RDPlex or RDCM process running' (@(Get-Process -Name $AppProcesses -ErrorAction SilentlyContinue).Count -eq 0)
    Check 'No prior RDPlex or RDCM install' (-not (Test-Path -LiteralPath $installDir) -and -not (Test-Path -LiteralPath 'HKCU:\Software\RDCM') -and
        -not (Test-Path -LiteralPath 'HKCU:\Software\RDPlex') -and -not (Test-Path -LiteralPath $OldShortcut) -and -not (Test-Path -LiteralPath $NewShortcut))
    Check 'No product for the UpgradeCode and no Apps & features entry' (@(Get-RelatedProducts).Count -eq 0 -and @(Get-UninstallEntries).Count -eq 0)
    Check 'User data folder absent or empty' (-not (Test-Path -LiteralPath $userdata) -or @(Get-ChildItem -LiteralPath $userdata -Force).Count -eq 0)

    # 1. The published MSI, pinned; the candidate built in this job.
    $download = Join-Path $env:RUNNER_TEMP ("rdcm-$From-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $download | Out-Null
    $publishedMsi = Join-Path $download (Split-Path $PublishedUrl -Leaf)
    Invoke-WebRequest -Uri $PublishedUrl -OutFile $publishedMsi -TimeoutSec 180
    $published = Get-Package $publishedMsi "1 Published $From" $PublishedSha '' $source.Files   # stops on a pin mismatch
    Check "1 Published package is '$OldName' $From" ($published.Name -ceq $OldName -and $published.Version -eq $From) "'$($published.Name)' $($published.Version)"
    $candidateMsi = @(Get-ChildItem -LiteralPath $CandidateDir -Filter 'RDPlex-*-win-x64.msi' -File)
    Check '1 One candidate MSI' ($candidateMsi.Count -eq 1) (($candidateMsi | ForEach-Object Name) -join ', ')
    $candidate = Get-Package $candidateMsi[0].FullName '1 Candidate' '' (Join-Path $CandidateDir 'publish-sha256.txt') $NewFiles
    Check "1 Candidate is '$NewName' later than $From with its own ProductCode" ($candidate.Name -ceq $NewName -and
        [version]$candidate.Version -gt [version]$From -and $candidate.Code -ne $published.Code) "'$($candidate.Name)' $($candidate.Version) $($candidate.Code)"
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()   # release the read-only package handles

    # 2. Synthetic data: fictional profiles on example.test and 192.0.2.0/24, settings, and two sentinels.
    New-Item -ItemType Directory -Path (Join-Path $userdata 'synthetic') -Force | Out-Null
    $profiles = @(
        [ordered]@{ Id = '3c8e1f2a-5b6d-4e7f-8a9b-0c1d2e3f0001'; Name = 'Rename Alpha (synthetic)'; Host = 'alpha.rename.example.test'; Port = 3389; Username = 'rename.tester'; Group = 'Rename'; Notes = 'Synthetic.' }
        [ordered]@{ Id = '3c8e1f2a-5b6d-4e7f-8a9b-0c1d2e3f0002'; Name = 'Rename Beta (synthetic)'; Host = '192.0.2.40'; Port = 3390; Username = ''; Group = 'Rename'; Notes = 'Synthetic.' }
    )
    ConvertTo-Json -InputObject $profiles | Set-Content -LiteralPath (Join-Path $userdata 'connections.json') -Encoding utf8NoBOM
    @{ Appearance = 'Dark'; CompactConnectionList = $true; FavoriteProfileIds = @($profiles[0].Id) } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $userdata 'settings.json') -Encoding utf8NoBOM
    "RDPlex rename upgrade sentinel $([guid]::NewGuid())" | Set-Content -LiteralPath (Join-Path $userdata 'rename-upgrade-sentinel.txt') -Encoding utf8NoBOM
    "RDPlex rename upgrade nested sentinel $([guid]::NewGuid())" | Set-Content -LiteralPath (Join-Path $userdata 'synthetic\nested-sentinel.txt') -Encoding utf8NoBOM
    $script:data = Get-DataHashes
    Check '2 Synthetic profiles, settings and two sentinels written' ($script:data.Count -eq 4) (@($script:data.Keys) -join ', ')

    # 3. The published release.
    Install-Msi "3-install-published-$From" $published
    Assert-Files $published "3 After the $From install"
    Assert-Shortcut "3 After the $From install" $OldShortcut $published.Exe
    if ($Renamed) {
        Check "3 After the $From install: no $NewName.lnk" (-not (Test-Path -LiteralPath $NewShortcut))
        Check "3 After the $From install: $OldKey present, $NewKey absent" ((Test-Path -LiteralPath $OldKey) -and -not (Test-Path -LiteralPath $NewKey))
    }
    else {
        Check "3 After the $From install: $NewKey present" (Test-Path -LiteralPath $NewKey)
    }
    Assert-AppsEntry $published "3 After the $From install"
    Assert-Data "3 After the $From install"

    # 4. The candidate: a major upgrade that installs its components, then removes the published release with its own.
    Install-Msi '4-upgrade-to-candidate' $candidate
    Assert-Files $candidate '4 After the upgrade'
    if ($Renamed) { Check "4 After the upgrade: $OldName.lnk removed" (-not (Test-Path -LiteralPath $OldShortcut)) }
    Assert-Shortcut '4 After the upgrade' $NewShortcut $candidate.Exe
    Assert-AppsEntry $candidate '4 After the upgrade'
    Check "4 After the upgrade: $NewKey present" (Test-Path -LiteralPath $NewKey)
    if ($Renamed) { Check "4 After the upgrade: $OldKey removed" (-not (Test-Path -LiteralPath $OldKey)) }
    Assert-Data '4 After the upgrade'

    # 5. The upgraded app starts on the kept data and closes normally.
    Check '5 No RDPlex or RDCM process before the start' (@(Get-Process -Name $AppProcesses -ErrorAction SilentlyContinue).Count -eq 0)
    $p = Start-Process -FilePath $candidate.Exe -PassThru; $null = $p.Handle
    $script:probe = $p   # tracked from launch, so cleanup always has this process object
    $deadline = (Get-Date).AddSeconds(60)
    $title = ''
    while (-not $p.HasExited -and (Get-Date) -lt $deadline) {
        $p.Refresh()
        if ($p.MainWindowHandle -ne 0) { $title = $p.MainWindowTitle; if ($title -ceq $NewName) { break } }
        Start-Sleep -Milliseconds 500
    }
    Check "5 $(Split-Path $candidate.Exe -Leaf) shows a top-level window titled '$NewName' within 60 s" (-not $p.HasExited -and $title -ceq $NewName) `
        "window '$title'$(if ($p.HasExited) { "; exited with $($p.ExitCode)" })"
    Check '5 RDPlex finished starting (input idle within 30 s)' ($p.WaitForInputIdle(30000))
    [void]$p.CloseMainWindow()
    $closed = $p.WaitForExit(30000)
    if (-not $closed) { $p.Kill(); [void]$p.WaitForExit(10000) }
    Check '5 RDPlex closed normally within 30 s' ($closed -and $p.ExitCode -eq 0) "exit $(if ($closed) { $p.ExitCode } else { 'none' })"
    Assert-Data '5 After the app run' -AppRan

    # 6. Uninstall keeps the data.
    Invoke-Msi '6-uninstall-candidate' "/x $($candidate.Code)" 0
    Check '6 After the uninstall: install folder removed' (-not (Test-Path -LiteralPath $installDir))
    $related = @(Get-RelatedProducts)
    $entries = @(Get-UninstallEntries)
    Check '6 After the uninstall: no product for the UpgradeCode and no Apps & features entry' ($related.Count -eq 0 -and $entries.Count -eq 0) `
        "$($related -join ', ') $(@($entries | ForEach-Object { "'$($_.DisplayName)'" }) -join ', ')"
    Check "6 After the uninstall: $NewKey and $OldKey absent" (-not (Test-Path -LiteralPath $NewKey) -and -not (Test-Path -LiteralPath $OldKey))
    Check '6 After the uninstall: no RDPlex or RDCM shortcut' (-not (Test-Path -LiteralPath $NewShortcut) -and -not (Test-Path -LiteralPath $OldShortcut))
    Assert-Data '6 After the uninstall'
}
catch {
    $failed = $true
    if ($_.Exception.Message -notlike 'Stopped:*') {
        $where = "line $($_.InvocationInfo.ScriptLineNumber): $($_.InvocationInfo.Line.Trim())"
        Add-Row 'Unexpected error' 'FAIL' "$($_.Exception.Message) | $where | $($_.ScriptStackTrace -replace '\r?\n', ' <- ')"
    }
}
finally {
    if ($script:probe -and -not $script:probe.HasExited) { $script:probe.Kill() }  # own retained process object only
    # What was left, whatever happened: file names, shortcut names, product codes and registry key paths only.
    $state = [ordered]@{
        installFolder    = @(if (Test-Path -LiteralPath $installDir) { Get-ChildItem -LiteralPath $installDir -Force | ForEach-Object Name })
        shortcuts        = @(Get-ChildItem -LiteralPath $startMenu -Filter '*.lnk' -ErrorAction SilentlyContinue | Where-Object Name -match '^(RDPlex|RDCM)' | ForEach-Object Name)
        relatedProducts  = @(try { Get-RelatedProducts } catch { "unreadable: $($_.Exception.Message)" })
        uninstallEntries = @(try { Get-UninstallEntries } catch { "unreadable: $($_.Exception.Message)" })
        installerKeys    = @(@($OldKey, $NewKey) | Where-Object { Test-Path -LiteralPath $_ })
        dataFiles        = @(if (Test-Path -LiteralPath $userdata) { Get-ChildItem -LiteralPath $userdata -File -Force -Recurse | ForEach-Object { [IO.Path]::GetRelativePath($userdata, $_.FullName) } })
    }
    $state | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogRoot 'end-state.json') -Encoding utf8NoBOM
    $summary = @("## RDPlex upgrade from the published $From", '',
        "PASS $(@($results | Where-Object Outcome -eq 'PASS').Count) · FAIL $(@($results | Where-Object Outcome -eq 'FAIL').Count)", '',
        '| Outcome | Check | Detail |', '|---|---|---|') +
        @($results | ForEach-Object { "| $($_.Outcome) | $($_.Check) | $($_.Detail -replace '\|', '/') |" }) +
        @('', 'Synthetic data only, silent installs, no remote connection. Not covered here: a taskbar pin, the installer''s close prompts, the restart path.')
    if ($env:GITHUB_STEP_SUMMARY) { $summary | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
    $results | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogRoot 'rename-upgrade-results.json') -Encoding utf8NoBOM
}
if ($failed) { exit 1 }
