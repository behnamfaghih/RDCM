<#
  A10: opens each .rdp file RDCM exported (RDCM.Tests --mstsc-files, RDCM's own RdpFileExport) in Remote Desktop
  Connection (mstsc.exe) on the hosted lab and records what mstsc does with it.
    1. Edit: a copy of the file is opened with "mstsc /edit". The script reads the dialog through UI Automation (the
       General tab, the Experience tab, and for gateway files the RD Gateway Server Settings dialog), then chooses Save,
       so mstsc writes back every setting it kept. Each line of RDCM's file is compared with what mstsc saved. A control
       copy with an invented line shows whether mstsc keeps lines it doesn't know.
    2. Connect: "mstsc <file>". The publisher warning's text is recorded and Connect is chosen. Success is the lab
       user's session signing in (LocalSessionManager event 21 or 25 after the start); gateway files also record the
       gateway's event IDs. The session is then closed and signed out.
  Writes mstsc-files.json and pictures of mstsc's own dialogs to -LogRoot. No password is read or written: Windows
  supplies the lab sign-in from Credential Manager. Run it with Windows PowerShell, on a GitHub-hosted runner only.
#>
param(
    [Parameter(Mandatory)][string]$LogRoot,
    [Parameter(Mandatory)][string]$Folder,
    [string]$LabUser = $env:RDCM_LAB_USER,
    [ValidateRange(20, 300)][int]$ConnectSeconds = 90,
    [switch]$ConfirmDisposableRunner
)

$ErrorActionPreference = 'Stop'
if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script connects to the lab host. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
}
if (-not $LabUser) { throw 'RDCM_LAB_USER is missing: run Initialize-RdcmLiveLab.ps1 first.' }
$bareUser = ($LabUser -split '\\')[-1]
New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null
$pictures = Join-Path $LogRoot 'mstsc-pictures'
New-Item -ItemType Directory -Force -Path $pictures | Out-Null

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class RdcmMstscNative
{
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
'@
$A = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]

function Get-Windows([int]$ProcessId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $ProcessId)
    @($A::RootElement.FindAll($Scope::Children, $condition))
}

function Find-Window([int]$ProcessId, [string]$Pattern, [int]$Seconds = 20) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    do {
        foreach ($window in Get-Windows $ProcessId) { if ($window.Current.Name -match $Pattern) { return $window } }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    $null
}

# Remote Desktop Connection's dialogs show most controls to UI Automation as plain panes, so a control is found by its
# name, preferring the given type, then a Win32 control of the given class.
function Find-Element($Parent, [string]$Name, [string]$Type) {
    $named = @(foreach ($element in $Parent.FindAll($Scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        if ($element.Current.Name -eq $Name) { $element }
    })
    foreach ($element in $named) { if ($element.Current.ControlType.ProgrammaticName -eq "ControlType.$Type") { return $element } }
    foreach ($element in $named) { if ($element.Current.ClassName -eq $Type) { return $element } }
    foreach ($element in $named) { if ($element.Current.NativeWindowHandle -ne 0) { return $element } }
    if ($named.Count -gt 0) { return $named[0] }
    $null
}

function Find-Class($Parent, [string]$ClassName) {
    foreach ($element in $Parent.FindAll($Scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        if ($element.Current.ClassName -eq $ClassName) { return $element }
    }
    $null
}

# Every visible control with its name and value, toggle or selection state: the record of what mstsc shows.
function Get-Dump($Element) {
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($item in $Element.FindAll($Scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        $current = $item.Current
        if ($current.IsOffscreen) { continue }
        $pattern = $null; $value = $null; $toggle = $null; $selected = $null
        if ($item.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) { $value = $pattern.Current.Value }
        if ($item.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pattern)) { $toggle = [string]$pattern.Current.ToggleState }
        if ($item.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { $selected = $pattern.Current.IsSelected }
        $rows.Add([ordered]@{
            type = ($current.ControlType.ProgrammaticName -replace '^ControlType\.', '')
            name = $current.Name; value = $value; toggle = $toggle; selected = $selected
        })
    }
    , $rows.ToArray()
}

# A Win32 button is clicked with a posted BM_CLICK, so a button that opens a modal dialog doesn't block the script. A
# control drawn without its own window (the newer Windows notices) is focused and pressed with the space bar.
function Click($Element) {
    $handle = [IntPtr]$Element.Current.NativeWindowHandle
    if ($handle -ne [IntPtr]::Zero -and $Element.Current.ClassName -eq 'Button') {
        [void][RdcmMstscNative]::PostMessage($handle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
        return 'BM_CLICK'
    }
    try {
        $Element.SetFocus()
        Start-Sleep -Milliseconds 300
        [System.Windows.Forms.SendKeys]::SendWait(' ')
        return 'focus and space'
    } catch { return "not clicked: $($_.Exception.Message)" }
}

# The tabs of Remote Desktop Connection's options, in order; a tab is chosen through its Win32 tab control.
$TabIndex = @{ General = 0; Display = 1; 'Local Resources' = 2; Experience = 3; Advanced = 4 }
function Select-Tab($Window, [string]$Name) {
    $tabs = Find-Class $Window 'SysTabControl32'
    if (-not $tabs -or -not $TabIndex.ContainsKey($Name)) { return $false }
    # TCM_SETCURFOCUS selects the tab and tells the dialog, as a click does.
    [void][RdcmMstscNative]::SendMessage([IntPtr]$tabs.Current.NativeWindowHandle, 0x1330, [IntPtr]$TabIndex[$Name], [IntPtr]::Zero)
    Start-Sleep -Milliseconds 700
    $true
}

# A picture of one of mstsc's own windows (its rectangle on the runner's screen, which shows only this job).
function Save-Picture($Window, [string]$Name) {
    try {
        $rect = $Window.Current.BoundingRectangle
        if ($rect.Width -lt 1 -or $rect.Height -lt 1) { return }
        $bitmap = New-Object System.Drawing.Bitmap ([int]$rect.Width), ([int]$rect.Height)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
        $bitmap.Save((Join-Path $pictures "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
        $graphics.Dispose(); $bitmap.Dispose()
    } catch { Write-Host "NOTE no picture for ${Name}: $($_.Exception.Message)" }
}

# "name:type:value" lines, keyed by name (lower case), as Remote Desktop Connection reads them.
function Read-Settings([string]$Path) {
    $settings = [ordered]@{}
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        if ($line -match '^(?<name>[^:]+):(?<type>[isb]):(?<value>.*)$') { $settings[$Matches.name.ToLowerInvariant()] = "$($Matches.type):$($Matches.value)" }
    }
    $settings
}

function Stop-Mstsc { Get-Process mstsc -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1 }

function Test-Edit([string]$Path, [string]$Name, [bool]$Gateway) {
    $copy = Join-Path $LogRoot "edit-$Name.rdp"
    Copy-Item -LiteralPath $Path -Destination $copy -Force
    $before = Read-Settings $copy
    $written = (Get-Item -LiteralPath $copy).LastWriteTimeUtc
    $result = [ordered]@{ file = $Name; opened = $false; general = $null; experience = $null; gatewaySettings = $null; saved = $false; lines = @() }
    $process = Start-Process -FilePath "$env:WINDIR\System32\mstsc.exe" -ArgumentList "/edit `"$copy`"" -PassThru
    try {
        $window = Find-Window $process.Id 'Remote Desktop Connection' 20
        if (-not $window) { $result.error = 'mstsc /edit showed no window.'; return $result }
        $result.opened = $true
        $more = Find-Element $window 'Show Options' 'Button'
        if ($more) { $null = Click $more; Start-Sleep -Seconds 1 }
        [void](Select-Tab $window 'General')
        $result.general = Get-Dump $window
        Save-Picture $window "edit-$Name-general"
        if (Select-Tab $window 'Experience') { $result.experience = Get-Dump $window; Save-Picture $window "edit-$Name-experience" }
        if ($Gateway -and (Select-Tab $window 'Advanced')) {
            $settings = Find-Element $window 'Settings...' 'Button'
            if ($settings) {
                $null = Click $settings
                $dialog = Find-Window $process.Id 'RD Gateway' 10
                if ($dialog) {
                    $result.gatewaySettings = Get-Dump $dialog
                    Save-Picture $dialog "edit-$Name-gateway"
                    $cancel = Find-Element $dialog 'Cancel' 'Button'
                    if ($cancel) { $null = Click $cancel; Start-Sleep -Seconds 1 }
                } else { $result.gatewaySettings = 'The RD Gateway Server Settings dialog did not open.' }
            }
        }
        [void](Select-Tab $window 'General')
        $save = Find-Element $window 'Save' 'Button'
        if ($save) {
            $null = Click $save
            $deadline = (Get-Date).AddSeconds(10)
            while ((Get-Date) -lt $deadline -and (Get-Item -LiteralPath $copy).LastWriteTimeUtc -eq $written) { Start-Sleep -Milliseconds 300 }
            $result.saved = (Get-Item -LiteralPath $copy).LastWriteTimeUtc -ne $written
        }
        foreach ($leftover in Get-Windows $process.Id) {
            if ($leftover.Current.Name -ne $window.Current.Name) { $result.leftOver = Get-Dump $leftover; Save-Picture $leftover "edit-$Name-leftover" }
        }
    } finally { Stop-Mstsc }
    if ($result.saved) {
        $after = Read-Settings $copy
        $result.lines = @(foreach ($key in $before.Keys) {
            $state = if (-not $after.Contains($key)) { 'dropped' } elseif ($after[$key] -ceq $before[$key]) { 'kept' } else { 'changed' }
            [ordered]@{ setting = $key; rdcm = $before[$key]; mstsc = $(if ($after.Contains($key)) { $after[$key] } else { $null }); state = $state }
        })
        $result.mstscWrote = $after.Count
    }
    $result
}

function Get-SessionIds {
    $lines = try { @(quser.exe 2>$null) } catch { @() }
    @($lines | Select-Object -Skip 1 | ForEach-Object {
        if ($_ -match "^\s*>?$([regex]::Escape($bareUser))\s+(\S+\s+)?(?<id>\d+)\s") { [int]$Matches.id }
    })
}

function Test-Connect([string]$Path, [string]$Name, [bool]$Gateway) {
    $start = Get-Date
    $result = [ordered]@{ file = $Name; rdpFileNotice = $null; publisherWarning = $null; windows = @(); clicks = @(); signedIn = $false; gatewayEvents = @(); seconds = $null }
    $process = Start-Process -FilePath "$env:WINDIR\System32\mstsc.exe" -ArgumentList "`"$Path`"" -PassThru
    $seen = @{}
    try {
        $deadline = $start.AddSeconds($ConnectSeconds)
        while ((Get-Date) -lt $deadline) {
            foreach ($window in Get-Windows $process.Id) {
                $title = $window.Current.Name
                $dump = Get-Dump $window
                $text = ($dump | ForEach-Object { $_.name }) -join ' '
                $key = "$title|$($text.Length)"
                if (-not $seen.ContainsKey($key)) {
                    $seen[$key] = $true
                    $result.windows += [ordered]@{ title = $title; controls = $dump; afterSeconds = [math]::Round(((Get-Date) - $start).TotalSeconds, 1) }
                    Save-Picture $window ("connect-$Name-" + $seen.Count)
                }
                # Windows' one-time notice before an account's first .rdp file: tick "I understand and allow RDP files" and
                # choose OK (the lab account is throwaway).
                $allow = $dump | Where-Object { $_.type -eq 'CheckBox' -and $_.name -match 'allow RDP files' } | Select-Object -First 1
                if ($allow -and -not $result.rdpFileNotice) {
                    $result.rdpFileNotice = [ordered]@{ title = $title; controls = $dump }
                    $box = Find-Element $window $allow.name 'CheckBox'
                    $toggle = $null
                    if ($box -and $box.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$toggle) -and
                        [string]$toggle.Current.ToggleState -ne 'On') { $toggle.Toggle() }
                    $ok = Find-Element $window 'OK' 'Button'
                    if ($ok) { $result.clicks += "notice OK: $(Click $ok)" }
                    Start-Sleep -Seconds 1
                    continue
                }
                if ($text -match 'publisher|unknown remote connection' -and -not $result.publisherWarning) {
                    $result.publisherWarning = [ordered]@{ title = $title; controls = $dump }
                    $connect = Find-Element $window 'Connect' 'Button'
                    if ($connect) { $result.clicks += "warning Connect: $(Click $connect)" }
                }
            }
            $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-TerminalServices-LocalSessionManager/Operational'; Id = 21, 25; StartTime = $start } -ErrorAction SilentlyContinue |
                Where-Object { $_.Message -match [regex]::Escape($bareUser) })
            if ($events.Count -gt 0) {
                $result.signedIn = $true
                $result.signInEvent = $events[0].Id
                $result.seconds = [math]::Round(((Get-Date) - $start).TotalSeconds, 1)
                break
            }
            Start-Sleep -Milliseconds 700
        }
        if ($Gateway) {
            Start-Sleep -Seconds 2
            $result.gatewayEvents = @(Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-TerminalServices-Gateway/Operational'; StartTime = $start } -ErrorAction SilentlyContinue |
                ForEach-Object { $_.Id } | Sort-Object)
        }
    } finally {
        Stop-Mstsc
        # Windows PowerShell turns a native command's error output into an error, so a session already gone can't stop the run.
        foreach ($id in Get-SessionIds) { try { $null = logoff.exe $id 2>$null } catch { } }
        Start-Sleep -Seconds 4
    }
    $result
}

$files = @(Get-ChildItem -LiteralPath $Folder -Filter '*.rdp' | Sort-Object Name)
if ($files.Count -eq 0) { throw "No .rdp files in $Folder." }
$control = Join-Path $LogRoot 'control-unknown.rdp'
$controlText = [IO.File]::ReadAllText(($files | Where-Object BaseName -eq 'direct').FullName) + "rdcm lab unknown setting:s:kept-or-dropped`r`n"
[IO.File]::WriteAllText($control, $controlText, [Text.UnicodeEncoding]::new($false, $true))

$report = [ordered]@{ windows = [Environment]::OSVersion.VersionString; mstsc = (Get-Item "$env:WINDIR\System32\mstsc.exe").VersionInfo.FileVersion; edits = @(); connections = @() }
$report.edits += Test-Edit $control 'control-unknown' $false
foreach ($file in $files) {
    $gateway = $file.BaseName -like 'gateway*'
    Write-Host "Edit $($file.Name)"
    $report.edits += Test-Edit $file.FullName $file.BaseName $gateway
    Write-Host "Connect $($file.Name)"
    $report.connections += Test-Connect $file.FullName $file.BaseName $gateway
}
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $LogRoot 'mstsc-files.json') -Encoding utf8

$failed = @()
foreach ($edit in $report.edits) {
    if (-not $edit.opened) { $failed += "$($edit.file): mstsc /edit didn't open it" }
    if (-not $edit.saved) { $failed += "$($edit.file): mstsc /edit didn't save it" }
    foreach ($line in $edit.lines) {
        Write-Host ("{0,-24} {1,-34} {2,-8} mstsc={3}" -f $edit.file, $line.setting, $line.state, $line.mstsc)
        if ($line.state -ne 'kept' -and $edit.file -ne 'control-unknown') { $failed += "$($edit.file): mstsc $($line.state) $($line.setting)" }
    }
}
foreach ($connection in $report.connections) {
    $warning = if ($connection.publisherWarning) { 'publisher warning shown' } else { 'no publisher warning' }
    Write-Host ("{0,-24} signed in={1} {2} gateway events={3} clicks={4}" -f $connection.file, $connection.signedIn, $warning, ($connection.gatewayEvents -join ','), ($connection.clicks -join '; '))
    if (-not $connection.signedIn) { $failed += "$($connection.file): no sign-in within $ConnectSeconds s" }
    # A gateway file must reach the computer through the gateway (event 302: the gateway connected the user to the resource).
    if ($connection.file -like 'gateway*' -and @($connection.gatewayEvents) -notcontains 302) { $failed += "$($connection.file): not through the RD Gateway" }
}
if ($failed.Count -gt 0) { $failed | ForEach-Object { Write-Host "FAIL $_" }; exit 1 }
Write-Host "PASS mstsc opened and connected every file RDPlex exported."
