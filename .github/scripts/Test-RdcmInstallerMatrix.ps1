#Requires -Version 7.2
# Runtime installer matrix for RDCM on a disposable GitHub-hosted windows-2022 runner.
# Complements the static MSI table audit; uses synthetic data only and never opens a connection.
param(
    [Parameter(Mandatory = $true)] [string] $SameVersionDir,  # RDPlex-1.5.3-win-x64.msi + publish-sha256.txt
    [Parameter(Mandatory = $true)] [string] $UpgradeDir,      # RDPlex-2.0.0-win-x64.msi + publish-sha256.txt
    [Parameter(Mandatory = $true)] [string] $LogRoot,
    [switch] $ConfirmDisposableRunner,
    [switch] $FailOnNotProven
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$BaselineUrl  = 'https://github.com/behnamfaghih/RDPlex/releases/download/v1.5.3/RDCM-1.5.3-win-x64.msi'
$BaselineSha  = '53815a0f409c0ce35618fc977570141a6e8255b91ebeb8cb29cc4d3aa8852d27'
$BaselineCode = '{3A40C512-2A3B-4937-8605-F7435A07BC5F}'  # matches Evidence/INSTALLER-CONTRACT.md (official-1.5.3)
# The published 1.5.3 ships the RDCM-named files; the scratch candidates are built from this source and ship the
# RDPlex-named ones (TD-14). Each package carries its own list; the install folder keeps its name.
$OldFiles     = 'RDCM.exe', 'RDCM.dll', 'RDCM.runtimeconfig.json', 'RDCM.deps.json'
$NewFiles     = 'RDPlex.exe', 'RDPlex.dll', 'RDPlex.runtimeconfig.json', 'RDPlex.deps.json'
$AppProcesses = 'RDPlex', 'RDCM'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\RDCM'
$userdata  = Join-Path $env:LOCALAPPDATA 'RDCM'
$sentinel  = 'installer-matrix-sentinel.txt'

$results = [Collections.Generic.List[object]]::new()
function Add-Row([string] $Name, [string] $Outcome, [string] $Detail = '') {
    $results.Add([pscustomobject]@{ Check = $Name; Outcome = $Outcome; Detail = $Detail })
    $prefix = @{ PASS = ''; FAIL = '::error::'; 'NOT PROVEN' = '::warning::' }[$Outcome]
    Write-Host "$prefix$Outcome $Name $Detail"
}
# Every step depends on the state left by the previous one, so any failure stops the matrix.
function Check([string] $Name, [bool] $Ok, [string] $Detail = '') {
    Add-Row $Name $(if ($Ok) { 'PASS' } else { 'FAIL' }) $Detail
    if (-not $Ok) { throw "Stopped: $Name" }
}
function Get-Sha([string] $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# --- Safeguards: disposable hosted runner, no prior install, empty user data -------------------------------------
if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or
    $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:ImageOS -ne 'win22') {
    throw 'Refusing to run: this matrix needs a disposable GitHub-hosted windows-2022 runner and -ConfirmDisposableRunner.'
}
if (Test-Path -LiteralPath $LogRoot) { throw "Log folder already exists: $LogRoot" }
New-Item -ItemType Directory -Path $LogRoot | Out-Null

# --- Package reader (same COM query as SmokeTest-RdcmInstaller.ps1) -----------------------------------------------
$wi = New-Object -ComObject WindowsInstaller.Installer
function Get-MsiValue([string] $Msi, [string] $Query) {
    # COM calls write their results to the pipeline, so Execute and Close are discarded and one string is returned.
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
# $Sha is the digest every later use must match: the pin for the published MSI, the digest read here for candidates.
# $Files is the package's program files, its executable first.
function Get-Package([string] $Msi, [string] $Version, [string] $HashFile, [string] $Sha, [string[]] $Files) {
    $path = (Resolve-Path -LiteralPath $Msi).Path
    if (-not $Sha) { $Sha = Get-Sha $path }
    Check "$Version package digest before reading" ((Get-Sha $path) -eq $Sha) $Sha
    $pkg = [pscustomobject]@{
        Path = $path; Sha = $Sha; Version = Get-Property $path 'ProductVersion'
        Code = Get-Property $path 'ProductCode'; Hashes = @{}
        Files = $Files; Exe = Join-Path $installDir $Files[0]
        Downgrade = (Get-MsiValue $path 'SELECT `Description` FROM `LaunchCondition` WHERE `Condition` = ''NOT WIX_DOWNGRADE_DETECTED''').Replace(
            '[ProductName]', (Get-Property $path 'ProductName'))
    }
    Check "$Version package ProductVersion" ($pkg.Version -eq $Version) $pkg.Version
    Check "$Version package ProductCode is a GUID" ($pkg.Code -match '^\{[0-9A-F]{8}(-[0-9A-F]{4}){3}-[0-9A-F]{12}\}$') $pkg.Code
    # The exact authored text (only [ProductName] is a property), so the log match is unambiguous.
    Check "$Version package has the NOT WIX_DOWNGRADE_DETECTED message" ($pkg.Downgrade.Length -gt 0 -and $pkg.Downgrade -notmatch '\[') $pkg.Downgrade
    if ($HashFile) {
        $rejected = @()
        foreach ($line in Get-Content -LiteralPath $HashFile) {
            # Only a bare shipped file name, once each: no unknown names, duplicates or path components.
            if ($line -notmatch '^([0-9a-f]{64})  ([^\\/:]+)$' -or $Files -cnotcontains $Matches[2] -or $pkg.Hashes.ContainsKey($Matches[2])) {
                $rejected += $line; continue
            }
            $pkg.Hashes[$Matches[2]] = $Matches[1]
        }
        Check "$Version publish manifest lists exactly the four shipped files once each" ($rejected.Count -eq 0 -and $pkg.Hashes.Count -eq $Files.Count) "rejected: $rejected"
    }
    $pkg
}

# --- Installed state, data and process helpers ---------------------------------------------------------------------
function Assert-Installed($Pkg, [string] $Step) {
    $others = @($packages | Where-Object { $_.Code -ne $Pkg.Code -and $wi.ProductState($_.Code) -eq 5 })
    Check "${Step}: only $($Pkg.Version) $($Pkg.Code) installed" ($wi.ProductState($Pkg.Code) -eq 5 -and $others.Count -eq 0)
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Pkg.Exe).FileVersion
    Check "${Step}: $(Split-Path $Pkg.Exe -Leaf) file version" ($version -eq "$($Pkg.Version).0") $version
    foreach ($file in @($Pkg.Hashes.Keys)) {
        Check "${Step}: $file matches the candidate's publish output" ((Get-Sha (Join-Path $installDir $file)) -eq $Pkg.Hashes[$file])
    }
    # The other name's files leave with the product that installed them (TD-14).
    $stale = @(@($OldFiles) + @($NewFiles) | Where-Object { $Pkg.Files -notcontains $_ -and (Test-Path -LiteralPath (Join-Path $installDir $_)) })
    Check "${Step}: no program file under the other name left in the install folder" ($stale.Count -eq 0) "left: $stale"
}
function Assert-NotInstalled([string] $Step) {
    $left = @($packages | Where-Object { $wi.ProductState($_.Code) -eq 5 })
    Check "${Step}: no RDPlex or RDCM product installed" ($left.Count -eq 0)
    Check "${Step}: install folder removed" (-not (Test-Path -LiteralPath $installDir))
}
function Get-DataHashes {
    $map = @{}
    Get-ChildItem -LiteralPath $userdata -File -Force | ForEach-Object { $map[$_.Name] = Get-Sha $_.FullName }
    $map
}
# Installer steps must leave every data file byte-identical. RDCM itself rewrites settings.json when it closes,
# so after an app run that file must still be valid synthetic settings and becomes the new reference.
function Assert-Data([string] $Step, [switch] $AppRan) {
    $now = Get-DataHashes
    $missing = @($script:data.Keys | Where-Object { -not $now.ContainsKey($_) })
    $changed = @($script:data.Keys | Where-Object { $now.ContainsKey($_) -and $now[$_] -ne $script:data[$_] -and
                                                     -not ($AppRan -and $_ -eq 'settings.json') })
    Check "${Step}: user data preserved" ($missing.Count + $changed.Count -eq 0) "missing: $missing; changed: $changed"
    if ($AppRan) {
        $settings = Get-Content -LiteralPath (Join-Path $userdata 'settings.json') -Raw | ConvertFrom-Json
        Check "${Step}: settings.json still valid synthetic settings" ($settings.Appearance -eq 'Dark')
        $script:data = $now
    }
}
function Start-Rdcm([string] $Step, $Pkg) {
    Check "${Step}: no RDPlex or RDCM process before launch" (@(Get-Process -Name $AppProcesses -ErrorAction SilentlyContinue).Count -eq 0)
    $p = Start-Process -FilePath $Pkg.Exe -PassThru; $null = $p.Handle
    $script:probe = $p   # tracked from launch, so cleanup always has this process object
    $deadline = (Get-Date).AddSeconds(90)
    while (-not $p.HasExited -and $p.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500; $p.Refresh()
    }
    Check "${Step}: app window shown within 90 s" (-not $p.HasExited -and $p.MainWindowHandle -ne 0)
    Check "${Step}: app finished starting (input idle within 30 s)" ($p.WaitForInputIdle(30000))
    $p
}
function Stop-Rdcm([string] $Step, $P) {
    [void]$P.CloseMainWindow()
    $closed = $P.WaitForExit(60000)
    if (-not $closed) { $P.Kill(); [void]$P.WaitForExit(10000) }
    Check "${Step}: app closed normally within 60 s" ($closed -and $P.ExitCode -eq 0) "exit $(if ($closed) { $P.ExitCode } else { 'none' })"
}
function Invoke-Msi([string] $Name, [string] $Arguments, [int] $Expected, $Running = $null) {
    $script:seq++
    $log = Join-Path $LogRoot ('{0:D2}-{1}.log' -f $script:seq, $Name)
    $p = Start-Process msiexec.exe -ArgumentList "$Arguments /qn /norestart /L*v `"$log`"" -PassThru; $null = $p.Handle
    if (-not $p.WaitForExit(600000)) { $p.Kill(); Check "$Name finished within 10 min" $false }
    $note = if ($Running) { "; RDPlex still running: $(-not $Running.HasExited)" } else { '' }
    Check "$Name exit code $Expected" ($p.ExitCode -eq $Expected) "exit $($p.ExitCode); $(Split-Path $log -Leaf)$note"
    $log
}
# Every install, including the expected refusals, re-checks the package digest first.
function Install-Msi([string] $Name, $Pkg, [int] $Expected, $Running = $null) {
    Check "${Name}: package digest unchanged before msiexec" ((Get-Sha $Pkg.Path) -eq $Pkg.Sha)
    Invoke-Msi $Name "/i `"$($Pkg.Path)`"" $Expected $Running
}
function Run-App([string] $Step, $Pkg) {
    if ($desktop) { Stop-Rdcm $Step (Start-Rdcm $Step $Pkg); Assert-Data "$Step app run" -AppRan }
    else { Add-Row "${Step}: launch and close" 'NOT PROVEN' 'no interactive desktop on this runner' }
}

# --- Matrix --------------------------------------------------------------------------------------------------------
$script:seq = 0; $script:probe = $null; $failed = $false
$desktop = [Environment]::UserInteractive -and (Get-Process -Id $PID).SessionId -ne 0
try {
    Check 'No RDPlex or RDCM process running' (@(Get-Process -Name $AppProcesses -ErrorAction SilentlyContinue).Count -eq 0)
    Check 'No prior RDPlex or RDCM install' (-not (Test-Path -LiteralPath $installDir) -and -not (Test-Path -LiteralPath 'HKCU:\Software\RDCM') -and
        -not (Test-Path -LiteralPath 'HKCU:\Software\RDPlex'))
    Check 'User data folder absent or empty' (-not (Test-Path -LiteralPath $userdata) -or
        @(Get-ChildItem -LiteralPath $userdata -Force).Count -eq 0)

    $download = Join-Path $env:RUNNER_TEMP ('rdcm-baseline-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $download | Out-Null
    $baselineMsi = Join-Path $download 'RDCM-1.5.3-win-x64.msi'
    Invoke-WebRequest -Uri $BaselineUrl -OutFile $baselineMsi -TimeoutSec 180
    $baseline = Get-Package $baselineMsi '1.5.3' '' $BaselineSha $OldFiles   # stops on a pin mismatch before the MSI is opened
    $same    = Get-Package (Join-Path $SameVersionDir 'RDPlex-1.5.3-win-x64.msi') '1.5.3' (Join-Path $SameVersionDir 'publish-sha256.txt') '' $NewFiles
    $upgrade = Get-Package (Join-Path $UpgradeDir 'RDPlex-2.0.0-win-x64.msi') '2.0.0' (Join-Path $UpgradeDir 'publish-sha256.txt') '' $NewFiles
    $packages = @($baseline, $same, $upgrade)
    Check 'Published ProductCode is the 1.5.3 code in INSTALLER-CONTRACT.md' ($baseline.Code -eq $BaselineCode) $baseline.Code
    Check 'Candidate ProductCodes are distinct' (@($packages.Code | Select-Object -Unique).Count -eq 3) ($packages.Code -join ' ')
    Check 'No known RDPlex or RDCM ProductCode installed' (@($packages | Where-Object { $wi.ProductState($_.Code) -eq 5 }).Count -eq 0)
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()   # release the read-only package handles

    New-Item -ItemType Directory -Path $userdata -Force | Out-Null
    $profiles = @(
        [ordered]@{ Id = '7b0f5c1e-3a52-4d4e-9a11-5e0c2f6a0001'; Name = 'Matrix Alpha (synthetic)'; Host = 'alpha.matrix.example'; Port = 3389; Username = 'matrix.tester'; Group = 'Matrix'; Notes = 'Synthetic.' }
        [ordered]@{ Id = '7b0f5c1e-3a52-4d4e-9a11-5e0c2f6a0002'; Name = 'Matrix Beta (synthetic)'; Host = '192.0.2.10'; Port = 3390; Username = ''; Group = 'Matrix'; Notes = 'Synthetic.' }
    )
    ConvertTo-Json -InputObject $profiles | Set-Content -LiteralPath (Join-Path $userdata 'connections.json') -Encoding utf8NoBOM
    @{ Appearance = 'Dark'; CompactConnectionList = $true; FavoriteProfileIds = @($profiles[0].Id) } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $userdata 'settings.json') -Encoding utf8NoBOM
    "RDCM installer matrix sentinel $([guid]::NewGuid())" | Set-Content -LiteralPath (Join-Path $userdata $sentinel) -Encoding utf8NoBOM
    $script:data = Get-DataHashes

    # 1. Published baseline: clean install.
    Install-Msi 'c1-install-published-1.5.3' $baseline 0 | Out-Null
    Assert-Installed $baseline 'C1'
    Assert-Data 'C1 install'
    Run-App 'C1 published 1.5.3' $baseline

    # 2. Same-version candidate replaces the published build: its RDPlex files in, the published RDCM files out.
    Install-Msi 'c2-same-version-replace' $same 0 | Out-Null
    Assert-Installed $same 'C2'
    Assert-Data 'C2 replace'
    Run-App 'C2 local 1.5.3' $same

    # 3. Upgrade to 2.0.0, with the local 1.5.3 (RDPlex.exe) running when a desktop is available.
    $running = $null
    if ($desktop) { $running = Start-Rdcm 'C3 before upgrade' $same }
    else { Add-Row 'C3: running client closed by the upgrade' 'NOT PROVEN' 'no interactive desktop; upgrade ran with RDPlex closed' }
    Install-Msi 'c3-upgrade-2.0.0' $upgrade 0 $running | Out-Null
    if ($running) {
        Check 'C3: running RDPlex closed itself during the upgrade' ($running.HasExited) 'no close from the test'
        Check 'C3: closed RDPlex exit code 0' ($running.ExitCode -eq 0) "exit $($running.ExitCode)"
    }
    Assert-Installed $upgrade 'C3'
    if ($running) { Assert-Data 'C3 upgrade' -AppRan } else { Assert-Data 'C3 upgrade' }

    # 4. Lower versions are refused by the downgrade launch condition.
    foreach ($lower in @($baseline, $same)) {
        $name = "c4-refuse-$(if ($lower -eq $baseline) { 'published' } else { 'local' })-1.5.3"
        $log = Install-Msi $name $lower 1603
        $text = Get-Content -LiteralPath $log -Raw
        Check "C4: $name log shows the downgrade launch-condition message" ($lower.Downgrade -and $text.Contains($lower.Downgrade)) $lower.Downgrade
        Assert-Installed $upgrade "C4 after $name"
        Assert-Data "C4 $name"
    }

    # 5. Uninstall keeps data; reinstall reads it; final uninstall is clean.
    Invoke-Msi 'c5-uninstall' "/x $($upgrade.Code)" 0 | Out-Null
    Assert-NotInstalled 'C5 uninstall'
    Assert-Data 'C5 uninstall'
    Install-Msi 'c5-reinstall' $upgrade 0 | Out-Null
    Assert-Installed $upgrade 'C5 reinstall'
    Assert-Data 'C5 reinstall'
    Run-App 'C5 reinstalled 2.0.0' $upgrade
    Invoke-Msi 'c5-final-uninstall' "/x $($upgrade.Code)" 0 | Out-Null
    Assert-NotInstalled 'C5 final'
    Assert-Data 'C5 final uninstall'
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
    $notProven = @($results | Where-Object Outcome -eq 'NOT PROVEN').Count
    $summary = @('## RDPlex installer matrix', '',
        "PASS $(@($results | Where-Object Outcome -eq 'PASS').Count) · FAIL $(@($results | Where-Object Outcome -eq 'FAIL').Count) · NOT PROVEN $notProven", '',
        '| Outcome | Check | Detail |', '|---|---|---|') +
        @($results | Where-Object Outcome -ne 'PASS' | ForEach-Object { "| $($_.Outcome) | $($_.Check) | $($_.Detail -replace '\|', '/') |" }) +
        @('', 'Synthetic data only, silent installs, no remote connection. Not covered here: full-UI close prompts, open sessions, standard (non-admin) users, the restart path.')
    if ($env:GITHUB_STEP_SUMMARY) { $summary | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
    $results | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogRoot 'matrix-results.json') -Encoding utf8NoBOM
}
if ($failed -or ($FailOnNotProven -and $notProven)) { exit 1 }
