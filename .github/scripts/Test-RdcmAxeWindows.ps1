#Requires -Version 7.2
<#
.SYNOPSIS
    PLAN L7 (decision D2): scans RDCM's main window and every production dialog with Microsoft's Axe.Windows CLI, on a
    GitHub-hosted runner only.

.DESCRIPTION
    1. Refuses to run unless GITHUB_ACTIONS=true and RUNNER_ENVIRONMENT=github-hosted, in an interactive desktop session.
    2. Downloads AxeWindowsCLI-2.4.2.zip from the microsoft/axe-windows release, requires the pinned SHA-256 below and
       extracts it into a new RUNNER_TEMP folder. The CLI is a scanner run from outside; RDCM never references it.
    3. Builds RDCM.Tests (Release) into RUNNER_TEMP; tracked files must stay unchanged.
    4. Starts RDCM.Tests --axe-surfaces <signals> (tests/RDPlex.Tests/AxeScanHost.cs). The host shows one window at a time: the main
       window with the demo workspace's fictional profiles, then each dialog from DialogTemplateChecks.Dialogs with synthetic
       data. For each it writes NN.ready; this script runs AxeWindowsCLI --processid <host> --verbosity verbose
       --alwayssavetestfile and writes NN.done. Only that window is visible in the host, so the process scan covers that
       surface alone, and the script requires exactly one .a11ytest file per scan to prove it.
    5. Writes summary.json and summary.md under -LogRoot: errors per surface and per rule, with each error's element.
    Exit 0 when every surface was scanned to completion with no errors. Exit 1 when the download, build, host or any scan
    fails, or when the scanner reports an error: every error found so far was triaged and fixed (ACCESSIBILITY.md, L7),
    so a new one fails the job until it is triaged.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RepoRoot,
    [Parameter(Mandatory)][string]$LogRoot,
    # Below the 3 minutes tests/RDPlex.Tests/AxeScanHost.cs holds each window, so a scan never outlives its window.
    [ValidateRange(30, 170)][int]$ScanTimeoutSeconds = 150
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script opens RDPlex windows on the desktop and runs a downloaded scanner. It runs only on a GitHub-hosted runner.'
}

# Pinned on 17 Dec 2026 (L7): release v2.4.2 of github.com/microsoft/axe-windows, asset AxeWindowsCLI-2.4.2.zip
# (34,751,526 bytes, a self-contained .NET 6 build). The release publishes no digest; this is the SHA-256 of that asset.
$AxeVersion = '2.4.2'
$AxeUrl = "https://github.com/microsoft/axe-windows/releases/download/v$AxeVersion/AxeWindowsCLI-$AxeVersion.zip"
$AxeSha256 = 'aeca43f41c89b3ffb1db84011539e609ecd7cb3badd6e78fada2ada327d10a64'

New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$steps = [Collections.Generic.List[string]]::new()
function Step([string]$Text) { $steps.Add($Text); Write-Host $Text }

function Start-Captured([string]$Path, [string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new($Path)
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true # no console window: it would count as one of the scanned process's windows
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    [pscustomobject]@{ Process = $process; Out = $process.StandardOutput.ReadToEndAsync(); Err = $process.StandardError.ReadToEndAsync() }
}

function Get-CapturedText($Captured) {
    try { [void][Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($Captured.Out, $Captured.Err), 10000) } catch { }
    $out = if ($Captured.Out.IsCompleted -and -not $Captured.Out.IsFaulted) { $Captured.Out.Result } else { "(stdout not drained)`n" }
    $err = if ($Captured.Err.IsCompleted -and -not $Captured.Err.IsFaulted) { $Captured.Err.Result } else { "(stderr not drained)`n" }
    $out + $err
}

# The CLI's verbose report (src/CLI/OutputGenerator.cs at v2.4.2): "N errors were found" or "1 error was found" per window,
# then per error "Error N: <rule description>", optionally "  Potential Framework Issue: <link>", "  Element Properties:" with "    Key = Value" lines, "  Element Patterns:"
# with "    Pattern" lines, and a line of dashes; finally 'Results were written to "<file>"'.
function Read-AxeReport([string]$Text) {
    $errors = [Collections.Generic.List[object]]::new()
    $reported = 0
    $files = [Collections.Generic.List[string]]::new()
    $current = $null
    $section = ''
    foreach ($line in $Text -split "`r?`n") {
        if ($line -match '^(\d+) errors were found$') { $reported += [int]$Matches[1]; continue }
        if ($line -eq '1 error was found') { $reported += 1; continue }
        if ($line -match '^Results were written to "(.+)"$') { $files.Add($Matches[1]); continue }
        if ($line -match '^Error \d+: (.+)$') {
            $current = [ordered]@{ rule = $Matches[1].Trim(); frameworkIssue = $null; properties = [ordered]@{}
                patterns = [Collections.Generic.List[string]]::new() }
            $errors.Add($current)
            $section = ''
            continue
        }
        if ($null -eq $current) { continue }
        if ($line -match '^  Potential Framework Issue: (.+)$') { $current.frameworkIssue = $Matches[1].Trim(); continue }
        if ($line -eq '  Element Properties:') { $section = 'properties'; continue }
        if ($line -eq '  Element Patterns:') { $section = 'patterns'; continue }
        if ($line -match '^-{20,}$') { $current = $null; continue }
        if ($section -eq 'properties' -and $line -match '^    ([^=]+?) = (.*)$') { $current.properties[$Matches[1]] = $Matches[2]; continue }
        if ($section -eq 'patterns' -and $line -match '^    (\S.*)$') { $current.patterns.Add($Matches[1].Trim()) }
    }
    [pscustomobject]@{ Errors = $errors; Reported = $reported; Files = $files }
}

function Get-ElementLabel($Properties) {
    $parts = foreach ($key in 'LocalizedControlType', 'ControlType', 'Name', 'AutomationId', 'ClassName') {
        if ($Properties.Contains($key) -and $Properties[$key]) { "$key=$($Properties[$key])" }
    }
    if ($parts) { $parts -join '; ' } else { '(no element properties reported)' }
}

$summary = [ordered]@{
    started      = (Get-Date).ToUniversalTime().ToString('o')
    commit       = $env:GITHUB_SHA
    runId        = $env:GITHUB_RUN_ID
    runAttempt   = $env:GITHUB_RUN_ATTEMPT
    imageOS      = $env:ImageOS
    imageVersion = $env:ImageVersion
    osVersion    = [Environment]::OSVersion.VersionString
    sessionId    = (Get-Process -Id $PID).SessionId
    axe          = [ordered]@{ version = $AxeVersion; url = $AxeUrl; sha256 = $AxeSha256 }
}
$surfaces = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$scanHost = $null
$exitCode = 1
try {
    if ($summary.sessionId -eq 0 -or -not [Environment]::UserInteractive) {
        throw 'NO_DESKTOP: the step is not running in an interactive desktop session.'
    }

    # A fresh, uniquely named folder per run; nothing is deleted. The hosted runner discards RUNNER_TEMP.
    $work = Join-Path $env:RUNNER_TEMP ('rdcm-axe-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work | Out-Null
    $zip = Join-Path $work "AxeWindowsCLI-$AxeVersion.zip"
    Invoke-WebRequest -Uri $AxeUrl -OutFile $zip -MaximumRetryCount 3 -RetryIntervalSec 5
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $AxeSha256) { throw "AXE_CHECKSUM: $AxeUrl has SHA-256 $actual, expected $AxeSha256." }
    $cliDir = Join-Path $work 'cli'
    Expand-Archive -LiteralPath $zip -DestinationPath $cliDir
    $cli = Join-Path $cliDir 'AxeWindowsCLI.exe'
    if (-not (Test-Path -LiteralPath $cli)) { throw "AXE_MISSING: $cli not found in the archive." }
    $summary.axe.fileVersion = (Get-Item -LiteralPath $cli).VersionInfo.ProductVersion
    Step "Axe.Windows CLI $AxeVersion downloaded, SHA-256 verified, product version $($summary.axe.fileVersion)."

    $testsOut = Join-Path $work 'tests'
    & dotnet build (Join-Path $repo 'tests\RDPlex.Tests\RDPlex.Tests.csproj') -c Release --nologo -o $testsOut *> (Join-Path $LogRoot 'tests-build.log')
    if ($LASTEXITCODE -ne 0) { throw "BUILD: RDPlex.Tests build failed ($LASTEXITCODE); see tests-build.log" }
    $testsExe = Join-Path $testsOut 'RDPlex.Tests.exe'
    if (-not (Test-Path -LiteralPath $testsExe)) { throw "BUILD: $testsExe not found" }
    $dirty = git -C $repo status --porcelain --untracked-files=no
    if ($LASTEXITCODE -ne 0) { throw "BUILD: git status failed ($LASTEXITCODE)" }
    if ($dirty) { throw "BUILD: tracked files changed during the build: $($dirty -join '; ')" }
    Step 'RDPlex.Tests built (Release) outside the checkout; tracked files unchanged.'

    $signals = Join-Path $work 'signals'
    New-Item -ItemType Directory -Path $signals | Out-Null
    $scans = Join-Path $LogRoot 'scans'
    New-Item -ItemType Directory -Force -Path $scans | Out-Null
    $scanHost = Start-Captured $testsExe @('--axe-surfaces', $signals)
    $summary.hostProcessId = $scanHost.Process.Id

    $finished = Join-Path $signals 'finished'
    for ($index = 0; ; $index++) {
        $stem = Join-Path $signals ('{0:D2}' -f $index)
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (-not (Test-Path -LiteralPath "$stem.ready") -and -not (Test-Path -LiteralPath $finished) -and
            -not $scanHost.Process.HasExited -and $clock.Elapsed.TotalSeconds -lt $ScanTimeoutSeconds) {
            Start-Sleep -Milliseconds 200
        }
        if (-not (Test-Path -LiteralPath "$stem.ready")) {
            if (Test-Path -LiteralPath $finished) { break }
            if ($scanHost.Process.HasExited) { throw "HOST_STOPPED: RDPlex.Tests exited ($($scanHost.Process.ExitCode)) before surface $index; see host-output.log" }
            throw "HOST_TIMEOUT: surface $index wasn't shown within $ScanTimeoutSeconds s; see host-output.log"
        }

        $handle, $name, $title = (Get-Content -LiteralPath "$stem.ready" -Raw) -split "`t", 3
        $scanId = '{0:D2}-{1}' -f $index, ($name -replace '[^A-Za-z0-9]+', '-').Trim('-').ToLowerInvariant()
        $scanDir = Join-Path $scans $scanId
        New-Item -ItemType Directory -Path $scanDir | Out-Null
        $scan = Start-Captured $cli @('--processid', "$($scanHost.Process.Id)", '--outputdirectory', $scanDir, '--scanid', $scanId,
            '--verbosity', 'verbose', '--alwayssavetestfile')
        $completed = $scan.Process.WaitForExit($ScanTimeoutSeconds * 1000)
        if (-not $completed) { $scan.Process.Kill($true); [void]$scan.Process.WaitForExit(10000) }
        else { $scan.Process.WaitForExit() }
        $text = Get-CapturedText $scan
        Set-Content -LiteralPath (Join-Path $scanDir 'cli-output.txt') -Encoding utf8 -Value $text
        Set-Content -LiteralPath "$stem.done" -Value 'scanned'

        $report = Read-AxeReport $text
        $a11yTests = @(Get-ChildItem -LiteralPath $scanDir -Filter '*.a11ytest' -File)
        $cliExit = if ($completed) { $scan.Process.ExitCode } else { $null }
        $problem = if (-not $completed) { "the CLI didn't finish within $ScanTimeoutSeconds s" }
            elseif ($cliExit -notin 0, 1) { "the CLI couldn't complete the scan (exit $cliExit)" }
            elseif ($a11yTests.Count -ne 1) { "$($a11yTests.Count) result files, expected exactly one window" }
            elseif ($report.Errors.Count -ne $report.Reported) { "$($report.Errors.Count) errors parsed, $($report.Reported) reported" }
            elseif (($cliExit -eq 1) -ne ($report.Reported -gt 0)) { "exit $cliExit doesn't match $($report.Reported) reported errors" }
        if ($problem) { $failures.Add("SCAN_FAILED ($name): $problem; see scans/$scanId/cli-output.txt") }
        $surfaces.Add([ordered]@{
            index = $index; surface = $name; windowTitle = $title.Trim(); windowHandle = [long]$handle; scanId = $scanId
            cliExitCode = $cliExit; resultFiles = @($a11yTests | ForEach-Object Name); errorCount = $report.Errors.Count; problem = $problem
            errors = @($report.Errors)
        })
        Step ('Scanned {0} "{1}": exit {2}, {3} error(s){4}.' -f $scanId, $name, $cliExit, $report.Errors.Count, $(if ($problem) { ", $problem" }))
    }

    $announced = [int](Get-Content -LiteralPath $finished -Raw)
    if ($announced -ne $surfaces.Count -or $surfaces.Count -eq 0) { $failures.Add("HOST: announced $announced surfaces, scanned $($surfaces.Count)") }
    if (-not $scanHost.Process.WaitForExit(60000)) { $failures.Add('HOST: RDPlex.Tests did not exit within 60 s after the last scan') }
    elseif ($scanHost.Process.ExitCode -ne 0) { $failures.Add("HOST: RDPlex.Tests exited $($scanHost.Process.ExitCode); see host-output.log") }
    $withErrors = @($surfaces | Where-Object { $_.errorCount -gt 0 } | ForEach-Object { "$($_.surface) ($($_.errorCount))" })
    if ($withErrors) { $failures.Add("AXE_ERRORS: $($withErrors -join ', '); triage them (summary.md, ACCESSIBILITY.md)") }
    if ($failures.Count -gt 0) { throw ($failures -join ' | ') }
    $exitCode = 0
}
catch {
    $summary.error = $_.Exception.Message
    Write-Host "::error::$($_.Exception.Message)"
    $exitCode = 1
}
finally {
    if ($scanHost) {
        if (-not $scanHost.Process.HasExited) { try { $scanHost.Process.Kill($true); [void]$scanHost.Process.WaitForExit(10000) } catch { } }
        Set-Content -LiteralPath (Join-Path $LogRoot 'host-output.log') -Encoding utf8 -Value (Get-CapturedText $scanHost)
    }

    $byRule = [ordered]@{}
    foreach ($surface in $surfaces) {
        foreach ($finding in $surface.errors) {
            if (-not $byRule.Contains($finding.rule)) { $byRule[$finding.rule] = [ordered]@{ errors = 0; surfaces = [Collections.Generic.List[string]]::new() } }
            $byRule[$finding.rule].errors++
            if ($surface.surface -notin $byRule[$finding.rule].surfaces) { $byRule[$finding.rule].surfaces.Add($surface.surface) }
        }
    }
    $summary.surfaceCount = $surfaces.Count
    $summary.errorCount = ($surfaces | ForEach-Object { $_.errorCount } | Measure-Object -Sum).Sum
    $summary.errorsByRule = $byRule
    $summary.surfaces = $surfaces
    $summary.steps = $steps
    $summary.result = if ($exitCode -eq 0) { 'PASS' } else { 'FAIL' }
    $summary.finished = (Get-Date).ToUniversalTime().ToString('o')
    $summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $LogRoot 'summary.json') -Encoding utf8

    $markdown = @(
        "## RDPlex Axe.Windows scan: $($summary.result)"
        "Axe.Windows CLI $AxeVersion (SHA-256 ``$AxeSha256``). Image $($summary.imageOS) $($summary.imageVersion), $($summary.osVersion). " +
            "Run $($summary.runId) attempt $($summary.runAttempt), commit $($summary.commit)."
        if ($summary.Contains('error')) { ''; "Error: $($summary.error)" }
        ''
        "$($summary.surfaceCount) surfaces scanned, $($summary.errorCount) error(s) reported."
        ''
        '| # | Surface | CLI exit | Errors | Rules |'
        '|---|---|---|---|---|'
        foreach ($surface in $surfaces) {
            $rules = ($surface.errors | Group-Object { $_.rule } | ForEach-Object { "$($_.Name) ($($_.Count))" }) -join '; '
            "| $($surface.index) | $($surface.surface) | $($surface.cliExitCode) | $($surface.errorCount) | $rules |"
        }
        ''
        '| Rule (description as reported) | Errors | Surfaces |'
        '|---|---|---|'
        foreach ($rule in $byRule.Keys) { "| $rule | $($byRule[$rule].errors) | $($byRule[$rule].surfaces -join ', ') |" }
        ''
        '### Each error'
        foreach ($surface in $surfaces) {
            foreach ($finding in $surface.errors) {
                $link = if ($finding.frameworkIssue) { " | framework issue: $($finding.frameworkIssue)" }
                "- **$($surface.surface)**: $($finding.rule) | $(Get-ElementLabel $finding.properties)$link"
            }
        }
    )
    $markdown | Set-Content -LiteralPath (Join-Path $LogRoot 'summary.md') -Encoding utf8
    if ($env:GITHUB_STEP_SUMMARY) { $markdown | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
    foreach ($surface in $surfaces | Where-Object { $_.errorCount -gt 0 }) {
        Write-Host "::error::Axe.Windows reported $($surface.errorCount) error(s) on $($surface.surface); see summary.md for triage."
    }
}
exit $exitCode
