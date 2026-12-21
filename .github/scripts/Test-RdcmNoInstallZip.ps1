#Requires -Version 7.2
<#
.SYNOPSIS
    G9 (F4, S21): starts the no-install ZIP's RDPlex.exe with the .NET 10 Desktop Runtime present, then hidden from the
    apphost, and records what the user sees. For a disposable GitHub-hosted runner only.

.DESCRIPTION
    1. Refuses to run unless GITHUB_ACTIONS=true, RUNNER_ENVIRONMENT=github-hosted and -ConfirmDisposableRunner: it renames
       folders of the machine-wide .NET installation.
    2. Extracts the ZIP into a new folder. Every start runs RDPlex.exe from there with every DOTNET_* and COREHOST_* variable
       removed (setup-dotnet sets DOTNET_ROOT), so the apphost looks for .NET as on a user's PC: the registered or default
       global location. Nothing else on the runner can hold a runtime for it: the folder has no hostfxr.dll.
    3. present: RDPlex.exe --demo (fictional connections in a new temp folder, no profile data). UI Automation must find a
       top-level window of that process titled as the demo; the window alone is captured with PrintWindow, closed through
       its WindowPattern, and the exit code must be 0. The extracted folder must still hold exactly the ZIP's entries.
    4. desktop-runtime-missing: <root>\shared\Microsoft.WindowsDesktop.App renamed; the .NET runtime itself stays.
       no-dotnet: then the whole <root> renamed, as on a PC without .NET.
       For each, RDPlex.exe (no arguments, as a user starts it) must show the apphost's dialog (a task dialog in apphost
       10.0: "Download it now", "See details", "Close"). Its title, text and named elements are read through UI Automation
       and the dialog alone is captured, then again with "See details" open. It is dismissed with its Close command when
       UI Automation exposes that as a button, otherwise like the title bar's X (apphost 10.0.15 exposes Close as a
       pane), so no browser opens. The text must mention .NET, the dialog capture must exist, and the exit code must be the
       host status for the case: 0x80008096 (framework missing) or 0x80008083 (hostfxr not found). A second, quiet start
       with COREHOST_TRACE=1 and DOTNET_DISABLE_GUI_ERRORS=1 keeps the host's own resolution trace.
    5. Restores both names in `finally`, verifies them, then requires the present case to pass again (restored).
    Writes summary.json, the PNG files, the host traces and the .NET Runtime event log entries to -LogRoot.
    Exit 0 only when every case behaved as described and the restore verified.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ZipPath,
    [Parameter(Mandatory)][string]$LogRoot,
    [ValidateRange(10, 300)][int]$TimeoutSeconds = 90,
    [switch]$ConfirmDisposableRunner
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script renames folders of the machine-wide .NET installation. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class RdcmZipNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr window, out RECT rect);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);
}
'@

$Uia = [System.Windows.Automation.AutomationElement]
$DemoTitle = 'RDPlex - Demo (fictional connections)'   # DemoMode.WindowTitle
$HiddenSuffix = '.g9-hidden'
# .NET host status codes (dotnet/runtime, error_codes.h) the apphost returns for the two cases.
$HostStatus = @{ '0x80008083' = 'CoreHostLibMissingFailure (hostfxr not found)'; '0x80008096' = 'FrameworkMissingFailure' }

New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null
$LogRoot = (Resolve-Path -LiteralPath $LogRoot).Path
$started = Get-Date

function Find-ProcessWindows([int]$ProcessId) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($Uia::ProcessIdProperty, $ProcessId)
    @($Uia::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $condition))
}

function Find-Descendants($Element, $Property, $Value) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($Property, $Value)
    @($Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition))
}

function Get-Names($Element, $ControlType) {
    @(Find-Descendants $Element $Uia::ControlTypeProperty $ControlType | ForEach-Object { $_.Current.Name } | Where-Object { $_ })
}

# Title, text and every named element ("ControlType.Button: Close"), as UI Automation reports them.
function Read-Dialog($Dialog) {
    [ordered]@{
        title     = $Dialog.Current.Name
        className = $Dialog.Current.ClassName
        processId = $Dialog.Current.ProcessId
        text      = @(Get-Names $Dialog ([System.Windows.Automation.ControlType]::Text))
        elements  = @($Dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
            Where-Object { $_.Current.Name } | ForEach-Object { "$($_.Current.ControlType.ProgrammaticName): $($_.Current.Name)" })
    }
}

# Polls until the process shows a top-level window that passes $Accept, exits, or the timeout ends.
function Wait-Window([Diagnostics.Process]$Process, [scriptblock]$Accept) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $TimeoutSeconds -and -not $Process.HasExited) {
        foreach ($window in Find-ProcessWindows $Process.Id) {
            try { if (& $Accept $window) { return @{ Element = $window; Seconds = [math]::Round($clock.Elapsed.TotalSeconds, 1) } } }
            catch [System.Windows.Automation.ElementNotAvailableException] { }
        }
        Start-Sleep -Milliseconds 250
    }
    return $null
}

# The window alone, rendered by its owner (PW_RENDERFULLCONTENT), so nothing around or over it is captured.
function Save-WindowImage($Element, [string]$Name) {
    $handle = [IntPtr]$Element.Current.NativeWindowHandle
    $rect = New-Object RdcmZipNative+RECT
    if (-not [RdcmZipNative]::GetWindowRect($handle, [ref]$rect)) { return $null }
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { return $null }
    $bitmap = [System.Drawing.Bitmap]::new($width, $height)
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $hdc = $graphics.GetHdc()
            try { $printed = [RdcmZipNative]::PrintWindow($handle, $hdc, 2) } finally { $graphics.ReleaseHdc($hdc) }
        }
        finally { $graphics.Dispose() }
        if (-not $printed) { return $null }
        $bitmap.Save((Join-Path $LogRoot $Name), [System.Drawing.Imaging.ImageFormat]::Png)
        return $Name
    }
    finally { $bitmap.Dispose() }
}

function Start-Rdcm([string[]]$Arguments, [hashtable]$Environment = @{}) {
    $info = [Diagnostics.ProcessStartInfo]::new($script:exe)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $script:appFolder
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    foreach ($name in @($info.Environment.Keys)) {
        if ($name -match '^(DOTNET_|COREHOST_)') { [void]$info.Environment.Remove($name) }
    }
    foreach ($pair in $Environment.GetEnumerator()) { $info.Environment[$pair.Key] = $pair.Value }
    [Diagnostics.Process]::Start($info)
}

function Stop-Leftover([Diagnostics.Process]$Process, $Result) {
    if (-not $Process.WaitForExit(30000)) {
        $Result.killed = $true
        $Process.Kill($true)
        $Process.WaitForExit(10000) | Out-Null
    }
    $Result.exitCode = $Process.ExitCode
    $Result.exitCodeHex = '0x{0:X8}' -f $Process.ExitCode
    $Result.exitCodeName = $HostStatus[$Result.exitCodeHex]
}

function Get-AppFolderFiles { @(Get-ChildItem -LiteralPath $script:appFolder -Recurse -Force -File | ForEach-Object { $_.Name } | Sort-Object -CaseSensitive) }

function Test-Starts([string]$Case) {
    $result = [ordered]@{ case = $Case; command = 'RDPlex.exe --demo'; passed = $false; killed = $false; window = $null; screenshot = $null; windowsSeen = @() }
    $process = Start-Rdcm @('--demo')
    try {
        $result.processId = $process.Id
        $found = Wait-Window $process { param($w) $w.Current.Name -ceq $DemoTitle }
        if ($found) {
            $window = $found.Element.Current
            $result.window = [ordered]@{ title = $window.Name; className = $window.ClassName; processId = $window.ProcessId
                                         controlType = $window.ControlType.ProgrammaticName; seconds = $found.Seconds }
            Start-Sleep -Seconds 2   # let the first frame render before the capture
            $result.screenshot = Save-WindowImage $found.Element "$Case-main-window.png"
            $found.Element.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        }
        else {
            $result.windowsSeen = @(if (-not $process.HasExited) { Find-ProcessWindows $process.Id | ForEach-Object { $_.Current.Name } })
        }
    }
    finally { Stop-Leftover $process $result }
    $result.appFolderAfter = Get-AppFolderFiles
    $result.passed = [bool]($found -and $result.window.processId -eq $process.Id -and $result.screenshot -and -not $result.killed -and $result.exitCode -eq 0 -and
        (($result.appFolderAfter -join '|') -ceq ($script:zipEntries -join '|')))
    Write-Host "CASE ${Case}: passed $($result.passed), window '$(if ($found) { $result.window.title })', exit $($result.exitCodeHex)"
    $result
}

function Test-RuntimeMessage([string]$Case, [string]$Hidden, [string]$ExpectedExit) {
    $result = [ordered]@{ case = $Case; hidden = $Hidden; command = 'RDPlex.exe'; expectedExit = $ExpectedExit; passed = $false; killed = $false
                          dialog = $null; screenshot = $null; details = $null; pressed = $null }
    $process = Start-Rdcm @()
    try {
        $result.processId = $process.Id
        $found = Wait-Window $process { param($w) $true }
        if ($found) {
            $dialog = $found.Element
            Start-Sleep -Seconds 1   # the task dialog adds its controls after its window appears
            $result.dialog = Read-Dialog $dialog
            $result.dialog.seconds = $found.Seconds
            $result.screenshot = Save-WindowImage $dialog "$Case-dialog.png"

            # What "See details" adds. Not required: the gate is the dialog itself.
            $details = @(Find-Descendants $dialog $Uia::NameProperty 'See details')
            if ($details.Count -ge 1) {
                try {
                    $details[0].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                    Start-Sleep -Seconds 1
                    $result.details = [ordered]@{ text = @(Get-Names $dialog ([System.Windows.Automation.ControlType]::Text))
                                                  screenshot = Save-WindowImage $dialog "$Case-dialog-details.png" }
                }
                catch { $result.details = [ordered]@{ error = "$_" } }
            }

            # Dismiss with the dialog's own Close button (not the title bar's) when it is a button; otherwise close the
            # window as the title bar's X does. Either way no browser opens.
            $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
            $close = @(Find-Descendants $dialog $Uia::NameProperty 'Close' | Where-Object {
                $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -and
                $walker.GetParent($_).Current.ControlType -ne [System.Windows.Automation.ControlType]::TitleBar })
            if ($close.Count -ge 1) {
                $close[-1].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                $result.pressed = 'Close'
            }
            else {
                $dialog.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
                $result.pressed = 'window close'
            }
        }
    }
    finally { Stop-Leftover $process $result }
    $result.passed = [bool]($found -and $result.dialog.processId -eq $process.Id -and (@($result.dialog.text) -match '\.NET').Count -gt 0 -and
        $result.screenshot -and $result.pressed -and -not $result.killed -and $result.exitCodeHex -eq $ExpectedExit)
    Write-Host "CASE ${Case}: passed $($result.passed), title '$(if ($found) { $result.dialog.title })', pressed '$($result.pressed)', exit $($result.exitCodeHex)"
    if ($found) { $result.dialog.text | ForEach-Object { Write-Host "  text: $_" } }

    # The host's own account of where it looked. No dialog: GUI errors are off for this start only.
    $traceName = "$Case-host-trace.txt"
    $trace = [ordered]@{ file = $traceName; killed = $false; keyLines = @() }
    $traced = Start-Rdcm @() @{ COREHOST_TRACE = '1'; COREHOST_TRACEFILE = (Join-Path $LogRoot $traceName); DOTNET_DISABLE_GUI_ERRORS = '1' }
    Stop-Leftover $traced $trace
    $tracePath = Join-Path $LogRoot $traceName
    if (Test-Path -LiteralPath $tracePath) {
        $trace.keyLines = @(Get-Content -LiteralPath $tracePath | Where-Object {
            $_ -match 'Invoked apphost|install location|runtime location|DOTNET_ROOT|Resolved fxr|fxr directory|hostfxr|framework reference|Framework:|was not found|You must install|It was not possible'
        } | Select-Object -First 25)
    }
    $result.trace = $trace
    $result
}

function Rename-WithRetry([string]$Path, [string]$NewName) {
    for ($attempt = 1; ; $attempt++) {
        try { Rename-Item -LiteralPath $Path -NewName $NewName; return }
        catch { if ($attempt -ge 5) { throw }; Start-Sleep -Seconds 2 }
    }
}

$summary = [ordered]@{
    runner = [ordered]@{ image = $env:ImageOS; imageVersion = $env:ImageVersion; os = [Environment]::OSVersion.VersionString; pwsh = "$($PSVersionTable.PSVersion)" }
    zip    = Split-Path -Leaf $ZipPath
    cases  = [Collections.Generic.List[object]]::new()
    passed = $false
}
$exitCode = 1
try {
    # 2. Fresh folder, same entries as the ZIP.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    try { $script:zipEntries = @($archive.Entries | ForEach-Object { $_.FullName } | Sort-Object -CaseSensitive) } finally { $archive.Dispose() }
    $script:appFolder = Join-Path $env:RUNNER_TEMP ('rdcm-zip-' + [guid]::NewGuid().ToString('N'))
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $script:appFolder
    $script:exe = Join-Path $script:appFolder 'RDPlex.exe'
    $summary.appFolder = $script:appFolder
    $summary.zipEntries = $script:zipEntries
    if (((Get-AppFolderFiles) -join '|') -cne ($script:zipEntries -join '|')) { throw 'The extracted folder differs from the ZIP entries.' }
    $summary.runtimeconfig = Get-Content -LiteralPath (Join-Path $script:appFolder 'RDPlex.runtimeconfig.json') -Raw | ConvertFrom-Json
    $summary.strippedVariables = @(Get-ChildItem env: | Where-Object Name -match '^(DOTNET_|COREHOST_)' | ForEach-Object Name)

    # Where the apphost will look: the registered x64 location (32-bit registry view), else the default.
    $registered = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64' -Name InstallLocation -ErrorAction SilentlyContinue
    $root = if ($registered -and $registered.InstallLocation) { $registered.InstallLocation.TrimEnd('\') } else { Join-Path $env:ProgramFiles 'dotnet' }
    $desktop = Join-Path $root 'shared\Microsoft.WindowsDesktop.App'
    $summary.dotnet = [ordered]@{
        registeredInstallLocation = if ($registered) { $registered.InstallLocation } else { $null }
        root           = $root
        hostFxr        = @(Get-ChildItem -LiteralPath (Join-Path $root 'host\fxr') -Directory | ForEach-Object Name)
        netCoreApp     = @(Get-ChildItem -LiteralPath (Join-Path $root 'shared\Microsoft.NETCore.App') -Directory | ForEach-Object Name)
        windowsDesktop = @(Get-ChildItem -LiteralPath $desktop -Directory | ForEach-Object Name)
    }
    if (-not ($summary.dotnet.windowsDesktop -like '10.*')) { throw "No .NET 10 Desktop Runtime under $desktop." }

    # 3. Runtime present.
    $summary.cases.Add((Test-Starts 'present'))

    # 4. Runtime hidden. Build servers and MSBuild nodes would keep files under the root open.
    dotnet build-server shutdown | Out-Host
    $summary.stoppedDotnetProcesses = @(Get-Process dotnet -ErrorAction SilentlyContinue | ForEach-Object {
        $_.Id
        try { $_.Kill($true) } catch [InvalidOperationException] { }   # already exited
    })
    $renamed = [Collections.Generic.List[string]]::new()
    try {
        Rename-WithRetry $desktop ("Microsoft.WindowsDesktop.App$HiddenSuffix")
        $renamed.Add($desktop)
        $summary.cases.Add((Test-RuntimeMessage 'desktop-runtime-missing' "$desktop renamed" '0x80008096'))

        Rename-WithRetry $root ((Split-Path -Leaf $root) + $HiddenSuffix)
        $renamed.Add($root)
        $summary.cases.Add((Test-RuntimeMessage 'no-dotnet' "$root renamed" '0x80008083'))
    }
    finally {
        # 5. Restore in reverse order and verify.
        $restore = [ordered]@{ restored = @(); verified = $false }
        $summary.restore = $restore
        for ($i = $renamed.Count - 1; $i -ge 0; $i--) {
            $original = $renamed[$i]
            Rename-WithRetry ($original + $HiddenSuffix) (Split-Path -Leaf $original)
            $restore.restored += $original
        }
        $restore.verified = (Test-Path -LiteralPath $root) -and (Test-Path -LiteralPath $desktop) -and
            -not (Test-Path -LiteralPath ($root + $HiddenSuffix)) -and -not (Test-Path -LiteralPath ($desktop + $HiddenSuffix)) -and
            ((@(Get-ChildItem -LiteralPath $desktop -Directory | ForEach-Object Name) -join '|') -eq ($summary.dotnet.windowsDesktop -join '|'))
        Write-Host "RESTORE: $($restore.restored -join ', '); verified $($restore.verified)"
    }
    $summary.cases.Add((Test-Starts 'restored'))

    $summary.passed = [bool]($summary.restore.verified -and $summary.cases.Count -eq 4 -and -not ($summary.cases | Where-Object { -not $_.passed }))
    if ($summary.passed) { $exitCode = 0 }
}
catch {
    $summary.error = "$_"
    Write-Host "ERROR: $_"
}
finally {
    # Supplementary: the host also reports a failed start to the Application log. None found is not an error.
    $events = @(try { Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime'; StartTime = $started } -ErrorAction Stop } catch { })
    $events | ForEach-Object { "[$($_.TimeCreated.ToString('o'))] id $($_.Id)`n$($_.Message)`n" } |
        Set-Content -LiteralPath (Join-Path $LogRoot 'dotnet-runtime-events.txt') -Encoding utf8
    $summary.dotnetRuntimeEvents = $events.Count
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $LogRoot 'summary.json') -Encoding utf8
    Write-Host "G9 passed: $($summary.passed)"
}
exit $exitCode
