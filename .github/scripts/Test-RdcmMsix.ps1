#Requires -Version 7.2
<#
.SYNOPSIS
    TD-12 on a disposable GitHub-hosted runner: the test-signed Store package (MSIX) after the GitHub MSI.

.DESCRIPTION
    Needs the live lab (Initialize-RdcmLiveLab.ps1: RDCM_LAB_HOST, RDCM_LAB_USER, the sign-in in Credential Manager) and
    a test-signed package whose certificate this runner trusts. Steps, each with checks:
      1. Install the MSI, seed synthetic data in %LOCALAPPDATA%\RDCM (three profiles, one of them the lab host, the
         diagnostic log on, recovery and kept-aside files, a log and a checkpoint folder), start and close the MSI build.
      2. Install the MSIX. Start it through Windows' activation API with --connect for the lab profile: it runs from the
         package, copies the MSI build's folder byte-identically into %USERPROFILE%\.rdcm, lists the profiles, connects
         to the lab host, writes only there (nothing in the MSI folder or the package's redirected AppData), and closes.
      3. Uninstall the MSI: the MSI folder and the Store folder are unchanged.
      4. Remove the MSIX: the Store folder is unchanged. Reinstall it: it reads the same folder without copying again,
         connects, closes. Remove it again: the data stays.
    Screenshots show RDCM's own window only (fictional profiles and the runner's own throwaway session).
    Writes msix-results.json and screenshots to -LogRoot. Exit 0 only when every check passed.
#>
param(
    [Parameter(Mandatory)][string]$MsiPath,
    [Parameter(Mandatory)][string]$PackagePath,
    [Parameter(Mandatory)][string]$IdentityName,
    [Parameter(Mandatory)][string]$LogRoot,
    [switch]$ConfirmDisposableRunner
)

$ErrorActionPreference = 'Stop'
if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script installs and removes RDPlex and writes its data. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
}
foreach ($name in 'RDCM_LAB_HOST', 'RDCM_LAB_USER') { if (-not [Environment]::GetEnvironmentVariable($name)) { throw "$name isn't set; run Initialize-RdcmLiveLab.ps1 first." } }
New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null
# PowerShell 7 can't load the Appx module in-process on Windows Server ("Operation is not supported on this platform").
Import-Module Appx -UseWindowsPowerShell -WarningAction SilentlyContinue
$shots = New-Item -ItemType Directory -Force -Path (Join-Path $LogRoot 'screenshots')

$installerData = Join-Path $env:LOCALAPPDATA 'RDCM'
$storeData = Join-Path $env:USERPROFILE '.rdcm'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\RDCM'
$labAccount = ($env:RDCM_LAB_USER -split '\\')[-1]
$labId = '7c1e2d3f-4a5b-4c6d-8e9f-0a1b2c3d4e01'
$profileNames = @('Lab runner', 'Alpha (synthetic)', 'Beta (synthetic)')
$results = [Collections.Generic.List[object]]::new()

function Check([string]$Name, [bool]$Ok, [string]$Detail = '') {
    $results.Add([ordered]@{ check = $Name; outcome = $(if ($Ok) { 'PASS' } else { 'FAIL' }); detail = $Detail })
    # Write-Host, not Write-Output: helpers that call Check return only their own value.
    Write-Host ("{0} {1}{2}" -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $Name, $(if ($Detail) { " ($Detail)" } else { '' }))
}
function Wait-Until([scriptblock]$Probe, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    do {
        $value = try { & $Probe } catch { $null }
        if ($value) { return $value }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    $null
}
function Get-Snapshot([string]$Folder) {
    $map = [ordered]@{}
    if (Test-Path -LiteralPath $Folder) {
        foreach ($file in Get-ChildItem -LiteralPath $Folder -Recurse -File -Force | Sort-Object FullName) {
            $map[[IO.Path]::GetRelativePath($Folder, $file.FullName)] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        }
    }
    $map
}
# Relative paths whose hash differs or that exist on one side only, leaving out the -Ignore wildcard patterns.
function Compare-Snapshot($Expected, $Actual, [string[]]$Ignore = @()) {
    $keys = @(@($Expected.Keys) + @($Actual.Keys) | Sort-Object -Unique | Where-Object { $key = $_; -not ($Ignore | Where-Object { $key -like $_ }) })
    @($keys | Where-Object { $Expected[$_] -ne $Actual[$_] })
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace RdcmMsixTest {
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
    }
    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] class ApplicationActivationManager { }
    public static class Native {
        // Windows' documented way to start a packaged app with arguments; returns its process id.
        public static uint Activate(string appUserModelId, string arguments) {
            var manager = (IApplicationActivationManager)new ApplicationActivationManager();
            uint processId;
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(appUserModelId, arguments, 0, out processId));
            return processId;
        }
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);
    }
}
'@
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
$uia = [System.Windows.Automation.AutomationElement]

function Save-Window([IntPtr]$Window, [string]$Label) {
    $rect = [RdcmMsixTest.Native+Rect]::new()
    if ($Window -eq [IntPtr]::Zero -or -not [RdcmMsixTest.Native]::GetWindowRect($Window, [ref]$rect)) { return }
    $bitmap = [System.Drawing.Bitmap]::new([Math]::Max(1, $rect.Right - $rect.Left), [Math]::Max(1, $rect.Bottom - $rect.Top))
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try { $hdc = $graphics.GetHdc(); try { [void][RdcmMsixTest.Native]::PrintWindow($Window, $hdc, 2) } finally { $graphics.ReleaseHdc($hdc) } }
        finally { $graphics.Dispose() }
        $bitmap.Save((Join-Path $shots "$Label.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bitmap.Dispose() }
}
function Get-LabSession {
    foreach ($line in @(& quser.exe 2>$null)) {
        if ($line -match "^\s*>?$([regex]::Escape($labAccount))\s+(?:\S+\s+)?(\d+)\s+(\w+)") { return [pscustomobject]@{ Id = [int]$Matches[1]; State = $Matches[2] } }
    }
    $null
}
function Get-ListedProfiles($Process) {
    $root = $uia::FromHandle($Process.MainWindowHandle)
    # By AutomationId, which every version has; its name changed after 2.6.
    $listCondition = [System.Windows.Automation.PropertyCondition]::new($uia::AutomationIdProperty, 'ConnectionsList')
    $list = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $listCondition)
    if (-not $list) { return $null }
    $itemCondition = [System.Windows.Automation.PropertyCondition]::new($uia::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $names = @($list.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition) | ForEach-Object { $_.Current.Name })
    if (@($profileNames | Where-Object { $names -notcontains $_ }).Count -eq 0) { , $names } else { $null }
}
function Wait-Window($Process, [string]$Step) {
    $shown = Wait-Until { $Process.Refresh(); $Process.HasExited -or $Process.MainWindowHandle -ne 0 } 90
    Check "${Step}: RDPlex window shown within 90 s" ($shown -and -not $Process.HasExited -and $Process.MainWindowHandle -ne 0)
}
# Ends the lab session from the host side first, so closing RDCM doesn't ask about active sessions.
function Close-Rdcm($Process, [string]$Step) {
    $session = Get-LabSession
    if ($session) { & logoff.exe $session.Id 2>$null; Start-Sleep -Seconds 5 }
    [void]$Process.CloseMainWindow()
    $closed = $Process.WaitForExit(60000)
    if (-not $closed) { Save-Window $Process.MainWindowHandle "$Step-not-closed"; Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue }
    Check "${Step}: RDPlex closed normally within 60 s" ($closed -and $Process.ExitCode -eq 0) "exit $(if ($closed) { $Process.ExitCode } else { 'none' })"
}
function Start-Packaged($Package, [string]$Step) {
    $appId = "$($Package.PackageFamilyName)!RDCM"
    $processId = [RdcmMsixTest.Native]::Activate($appId, "--connect $labId")
    $process = Get-Process -Id $processId
    # Reading the handle now keeps it open, so ExitCode can still be read after the process ends.
    $null = $process.Handle
    $path = $process.Path
    Check "${Step}: started through the package ($appId)" ($path -and $path.StartsWith($Package.InstallLocation, [StringComparison]::OrdinalIgnoreCase)) $path
    Wait-Window $process $Step
    $process
}
function Assert-Connected($Process, [string]$Step) {
    $session = Wait-Until { $s = Get-LabSession; if ($s -and $s.State -eq 'Active') { $s } } 120
    Check "${Step}: the lab host shows an active session for the lab account" ($null -ne $session) "quser: $(@(& quser.exe 2>$null) -join ' | ')"
    $log = Join-Path $storeData 'Logs\rdcm-diagnostics.log'
    # A new entry for this session, not one left by an earlier step.
    $count = { if (Test-Path -LiteralPath $log) { @(Select-String -LiteralPath $log -SimpleMatch 'the remote desktop reports').Count } else { 0 } }
    $reported = Wait-Until { (& $count) -gt $script:sessionReports } 60
    Check "${Step}: RDPlex's diagnostic log in the Store folder records the connected session" ([bool]$reported)
    $script:sessionReports = & $count
    Start-Sleep -Seconds 3
    Save-Window $Process.MainWindowHandle "$Step-connected"
}

$exitCode = 1
$package = $null
$script:sessionReports = 0
try {
    Check 'Preconditions: no RDPlex installed and no data in %LOCALAPPDATA%\RDCM or %USERPROFILE%\.rdcm' (-not (Test-Path $installDir) -and -not (Test-Path $installerData) -and
        -not (Test-Path $storeData) -and -not (Get-AppxPackage -Name $IdentityName))

    # 1. The GitHub MSI and its data.
    $msi = Start-Process msiexec.exe -ArgumentList @('/i', "`"$MsiPath`"", '/qn', '/norestart', '/l*v', "`"$(Join-Path $LogRoot 'msi-install.log')`"") -Wait -PassThru
    Check '1 MSI installed' ($msi.ExitCode -eq 0 -and (Test-Path (Join-Path $installDir 'RDPlex.exe'))) "exit $($msi.ExitCode)"
    New-Item -ItemType Directory -Force -Path (Join-Path $installerData 'Logs'), (Join-Path $installerData 'checkpoints\synthetic') | Out-Null
    $profiles = @(
        [ordered]@{ Id = $labId; Name = $profileNames[0]; Host = $env:RDCM_LAB_HOST; Port = 3389; Username = $env:RDCM_LAB_USER; Group = 'Lab'; Notes = 'Synthetic: the runner''s own throwaway host.' }
        [ordered]@{ Id = '7c1e2d3f-4a5b-4c6d-8e9f-0a1b2c3d4e02'; Name = $profileNames[1]; Host = 'alpha.store.example'; Port = 3389; Username = 'store.tester'; Group = 'Synthetic'; Notes = '' }
        [ordered]@{ Id = '7c1e2d3f-4a5b-4c6d-8e9f-0a1b2c3d4e03'; Name = $profileNames[2]; Host = '192.0.2.30'; Port = 3390; Username = ''; Group = 'Synthetic'; Notes = '' }
    )
    ConvertTo-Json -InputObject $profiles | Set-Content -LiteralPath (Join-Path $installerData 'connections.json') -Encoding utf8NoBOM
    @{ Appearance = 'Dark'; DiagnosticLogEnabled = $true } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $installerData 'settings.json') -Encoding utf8NoBOM
    '[]' | Set-Content -LiteralPath (Join-Path $installerData 'connections.json.newer-20261201T000000Z') -Encoding utf8NoBOM
    '{broken' | Set-Content -LiteralPath (Join-Path $installerData 'settings.json.invalid') -Encoding utf8NoBOM
    '[]' | Set-Content -LiteralPath (Join-Path $installerData 'checkpoints\synthetic\connections.json') -Encoding utf8NoBOM
    'Synthetic earlier log.' | Set-Content -LiteralPath (Join-Path $installerData 'Logs\rdcm-diagnostics.1.log') -Encoding utf8NoBOM
    $msiApp = Start-Process -FilePath (Join-Path $installDir 'RDPlex.exe') -PassThru
    $null = $msiApp.Handle
    Wait-Window $msiApp '1 MSI build'
    $listed = Wait-Until { Get-ListedProfiles $msiApp } 30
    Check '1 MSI build lists the synthetic profiles' ($null -ne $listed) "$(@($listed) -join ', ')"
    Close-Rdcm $msiApp '1 MSI build'
    $msiData = Get-Snapshot $installerData
    Check '1 MSI data folder seeded' ($msiData.Count -ge 6) "$($msiData.Count) files"

    # 2. The Store package after the MSI.
    Add-AppxPackage -Path $PackagePath
    $package = Get-AppxPackage -Name $IdentityName
    Check '2 MSIX installed (test-signed)' ($null -ne $package -and $package.SignatureKind -eq 'Developer') "$($package.PackageFullName), signature $($package.SignatureKind)"
    Check '2 MSIX is self-contained' ((Test-Path (Join-Path $package.InstallLocation 'coreclr.dll')) -and (Test-Path (Join-Path $package.InstallLocation 'RDPlex.exe')))
    $app = Start-Packaged $package '2 Store build'
    $copied = Wait-Until { Test-Path -LiteralPath (Join-Path $storeData 'copied-from-installer-version.txt') } 60
    Check '2 Store build copied the MSI folder into %USERPROFILE%\.rdcm' ([bool]$copied)
    $listed = Wait-Until { Get-ListedProfiles $app } 30
    Check '2 Store build lists the copied profiles' ($null -ne $listed) "$(@($listed) -join ', ')"
    Assert-Connected $app '2 Store build'
    $storeCopy = Get-Snapshot $storeData
    $different = Compare-Snapshot $msiData $storeCopy -Ignore @('copied-from-installer-version.txt', 'settings.json', 'Logs\rdcm-diagnostics.log')
    Check '2 every MSI file is in the Store folder, byte-identical (settings.json and the current log may have changed since)' ($different.Count -eq 0) "$($different -join ', ')"
    Close-Rdcm $app '2 Store build'
    $afterStore = Get-Snapshot $storeData
    $msiChanged = Compare-Snapshot $msiData (Get-Snapshot $installerData)
    Check '2 the MSI folder is unchanged by the Store build' ($msiChanged.Count -eq 0) "$($msiChanged -join ', ')"
    $redirected = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalCache"
    $virtual = @(Get-ChildItem -LiteralPath $redirected -Recurse -Force -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match '\\RDCM(\\|$)|\\\.rdcm(\\|$)' })
    Check '2 nothing of RDCM in the package''s redirected AppData' ($virtual.Count -eq 0) "$($virtual.Count) entries"
    Check '2 settings.json saved in the Store folder' ($null -ne (Get-Content -LiteralPath (Join-Path $storeData 'settings.json') -Raw | ConvertFrom-Json))

    # 3. Uninstall the MSI: both folders stay as they were.
    $msi = Start-Process msiexec.exe -ArgumentList @('/x', "`"$MsiPath`"", '/qn', '/norestart', '/l*v', "`"$(Join-Path $LogRoot 'msi-uninstall.log')`"") -Wait -PassThru
    Check '3 MSI uninstalled' ($msi.ExitCode -eq 0 -and -not (Test-Path (Join-Path $installDir 'RDPlex.exe'))) "exit $($msi.ExitCode)"
    Check '3 MSI folder unchanged after the MSI uninstall' ((Compare-Snapshot $msiData (Get-Snapshot $installerData)).Count -eq 0)
    Check '3 Store folder unchanged after the MSI uninstall' ((Compare-Snapshot $afterStore (Get-Snapshot $storeData)).Count -eq 0)

    # 4. Remove and reinstall the Store package.
    Remove-AppxPackage -Package $package.PackageFullName
    Check '4 MSIX removed' ($null -eq (Get-AppxPackage -Name $IdentityName))
    $kept = Compare-Snapshot $afterStore (Get-Snapshot $storeData)
    Check '4 Store folder unchanged after the package was removed' ($kept.Count -eq 0 -and (Test-Path $storeData)) "$($kept -join ', ')"
    Add-AppxPackage -Path $PackagePath
    $package = Get-AppxPackage -Name $IdentityName
    Check '4 MSIX reinstalled' ($null -ne $package)
    $note = (Get-FileHash -LiteralPath (Join-Path $storeData 'copied-from-installer-version.txt')).Hash
    $app = Start-Packaged $package '4 Store build after reinstall'
    $listed = Wait-Until { Get-ListedProfiles $app } 30
    Check '4 reinstalled Store build lists the same profiles' ($null -ne $listed) "$(@($listed) -join ', ')"
    Assert-Connected $app '4 Store build after reinstall'
    Close-Rdcm $app '4 Store build after reinstall'
    Check '4 no second copy: the note and connections.json are unchanged' (
        (Get-FileHash -LiteralPath (Join-Path $storeData 'copied-from-installer-version.txt')).Hash -eq $note -and
        (Get-FileHash -LiteralPath (Join-Path $storeData 'connections.json')).Hash -eq $afterStore['connections.json'])
    Check '4 no staging folder left' (-not (Test-Path "$storeData.copying"))
    Remove-AppxPackage -Package $package.PackageFullName
    $package = $null
    Check '4 data stays after the final removal' ((Test-Path (Join-Path $storeData 'connections.json')) -and (Test-Path (Join-Path $installerData 'connections.json')))

    $exitCode = if (@($results | Where-Object { $_.outcome -ne 'PASS' }).Count -eq 0) { 0 } else { 1 }
}
catch {
    Check 'Script finished without an error' $false $_.Exception.Message
    $exitCode = 1
}
finally {
    Get-Process -Name RDPlex, RDCM -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    if ($package) { Remove-AppxPackage -Package $package.PackageFullName -ErrorAction SilentlyContinue }
    $results | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $LogRoot 'msix-results.json') -Encoding utf8NoBOM
    $failed = @($results | Where-Object { $_.outcome -ne 'PASS' }).Count
    Write-Output "MSIX checks: $($results.Count - $failed) passed, $failed failed."
}
exit $exitCode
