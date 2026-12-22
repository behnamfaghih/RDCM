#Requires -Version 7.2
<#
  Installer residuals (PLAN L6) on a disposable GitHub-hosted windows-2022 runner that is its own Remote Desktop host.
  Initialize-RdcmLiveLab.ps1 runs first and exports RDCM_LAB_HOST and RDCM_LAB_USER; Windows Credential Manager supplies
  the throwaway account's sign-in, so this script never sees a password.

  Both scenarios seed synthetic data, install the published 1.5.3 MSI (SHA-256 pinned), start the installed 1.5.3 and
  connect its lab profile through RDCM's own Connect button (UI Automation; 1.5.3 has no --connect), then upgrade to the
  candidate MSI with basic UI (/qb). Every installer or RDCM window that opens while msiexec runs is read through UI
  Automation, captured (that window only, PrintWindow) and answered the way a user would:
    Upgrade  Ignore on the installer's close prompt, then "Disconnect all & exit" in RDCM. Then the upgrade checkpoint
             (the first candidate save that adds an environment label), data retention, uninstall keeps data,
             reinstall reads it, and the published 1.5.3 refused over the candidate.
    Restart  Ignore, then Cancel in RDCM (keep the session), and "Do not close applications" if Windows Installer asks.
             RDCM is never terminated. Before 2.5 the installer finished with 3010 and staged the update for the restart;
             since 2.5 the program files are RDPlex.*, so RDPlex installs at once (exit 0) and the removal of 1.5.3 moves
             the RDCM.* copies it holds aside and deletes them when the computer restarts (Package.wxs). A hosted runner
             can't restart inside a job, so the restart itself isn't performed.
#>
param(
    [Parameter(Mandatory = $true)] [ValidateSet('Upgrade', 'Restart')] [string] $Scenario,
    [Parameter(Mandatory = $true)] [string] $CandidateDir,  # RDPlex-<version>-win-x64.msi + publish-sha256.txt
    [Parameter(Mandatory = $true)] [string] $LogRoot,
    [switch] $ConfirmDisposableRunner
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# Same pin as Test-RdcmInstallerMatrix.ps1.
$BaselineUrl  = 'https://github.com/behnamfaghih/RDPlex/releases/download/v1.5.3/RDCM-1.5.3-win-x64.msi'
$BaselineSha  = '53815a0f409c0ce35618fc977570141a6e8255b91ebeb8cb29cc4d3aa8852d27'
$BaselineCode = '{3A40C512-2A3B-4937-8605-F7435A07BC5F}'
# The published 1.5.3 runs as Programs\RDCM\RDCM.exe (process RDCM); the candidate, built from this source, as
# Programs\RDCM\RDPlex.exe (process RDPlex). The install folder keeps its name (TD-14).
$OldFiles     = 'RDCM.exe', 'RDCM.dll', 'RDCM.runtimeconfig.json', 'RDCM.deps.json'
$NewFiles     = 'RDPlex.exe', 'RDPlex.dll', 'RDPlex.runtimeconfig.json', 'RDPlex.deps.json'
$AppProcesses = 'RDPlex', 'RDCM'
# Package.wxs CloseRdcm: the running 1.5.3 is RDCM.exe, so the candidate asks with this text.
$CloseText    = "RDCM (now RDPlex) is running. Close it, then select Retry. (Ignore asks it to close itself; you'll be asked to confirm if remote sessions are open.)"
# The published package's own removal, nested in the upgrade, still asks in its own words (seen in run 50722883652).
$BaselineCloseText = "RDCM is running. Close RDCM, then select Retry. (Ignore asks RDCM to close itself; you'll be asked to confirm if remote sessions are open.)"
$installDir   = Join-Path $env:LOCALAPPDATA 'Programs\RDCM'
$userdata     = Join-Path $env:LOCALAPPDATA 'RDCM'
$LabName      = 'Residual lab (synthetic)'
$EditName     = 'Residual Beta (synthetic)'
$ProfileNames = 'Residual Alpha (synthetic)', $EditName, $LabName
$EditEnvironment = 'Test'

if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or
    $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:ImageOS -ne 'win22') {
    throw 'Refusing to run: this needs a disposable GitHub-hosted windows-2022 runner and -ConfirmDisposableRunner.'
}
if (-not $env:RDCM_LAB_HOST -or -not $env:RDCM_LAB_USER) {
    throw 'RDCM_LAB_HOST and RDCM_LAB_USER are missing: run Initialize-RdcmLiveLab.ps1 first.'
}
if (Test-Path -LiteralPath $LogRoot) { throw "Log folder already exists: $LogRoot" }
$shots = Join-Path $LogRoot 'screenshots'
New-Item -ItemType Directory -Path $shots | Out-Null

# --- Results ---------------------------------------------------------------------------------------------------------
$StepTitles = [ordered]@{
    '1'  = 'Install the published 1.5.3 MSI (pinned SHA-256)'
    '2'  = 'Seed synthetic profiles'
    '3'  = 'Live session in the installed 1.5.3'
    '4'  = 'Upgrade with basic UI, prompts captured through UI Automation'
    '5'  = 'Upgrade checkpoint and data retention'
    '6r' = 'Restart path: RDCM kept open, update staged for the restart'
    '6u' = 'Uninstall keeps data'
    '6i' = 'Reinstall reads the kept data'
    '6d' = 'Downgrade to 1.5.3 refused'
}
$results = [Collections.Generic.List[object]]::new()
$prompts = [Collections.Generic.List[object]]::new()
$script:step = '2'
function Add-Row([string] $Name, [string] $Outcome, [string] $Detail = '') {
    $results.Add([pscustomobject]@{ Step = $script:step; Check = $Name; Outcome = $Outcome; Detail = $Detail })
    $prefix = @{ PASS = ''; FAIL = '::error::'; NOTE = '::notice::' }[$Outcome]
    Write-Host "$prefix$Outcome [$script:step] $Name $Detail"
}
# Every step depends on the state the previous one left, so a failure stops the scenario.
function Check([string] $Name, [bool] $Ok, [string] $Detail = '') {
    Add-Row $Name $(if ($Ok) { 'PASS' } else { 'FAIL' }) $Detail
    if (-not $Ok) { throw "Stopped: $Name" }
}
function Get-Sha([string] $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
# Probes run in this function's child scope and see the caller's variables (PowerShell's dynamic scoping), so its own
# names are unusual on purpose: a probe's $condition must not resolve to a parameter here.
function Wait-Until([scriptblock] $UntilProbe, [int] $UntilSeconds) {
    $untilDeadline = (Get-Date).AddSeconds($UntilSeconds)
    do {
        $untilValue = try { & $UntilProbe } catch { $script:lastProbeError = $_.Exception.Message; $null }
        if ($untilValue) { return $untilValue }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $untilDeadline)
    $null
}

# --- Windows: enumeration and capture of one window's own content ---------------------------------------------------
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
namespace RdcmResiduals {
    public static class Native {
        private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);
        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int capacity);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr window);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, StringBuilder lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        private const uint AbortIfHung = 0x0002;

        // Win32 dialogs (the installer's): their real controls, read and pressed without UI Automation.
        public static IntPtr[] Children(IntPtr parent) {
            var windows = new List<IntPtr>();
            EnumChildWindows(parent, (window, parameter) => { windows.Add(window); return true; }, IntPtr.Zero);
            return windows.ToArray();
        }
        // WM_GETTEXT: GetWindowText doesn't read a control's text in another process.
        public static string ControlText(IntPtr window) {
            var text = new StringBuilder(4096);
            IntPtr result;
            SendMessageTimeout(window, 0x000D, (IntPtr)text.Capacity, text, AbortIfHung, 2000, out result);
            return text.ToString();
        }
        private static bool IsRadio(IntPtr button) { int kind = GetWindowLong(button, -16) & 0x0F; return kind == 4 || kind == 9; }
        // Reported the way the dialog manager reports a click: WM_COMMAND with BN_CLICKED and the button's ID. A radio
        // button is checked first, alone in its dialog.
        public static bool Press(IntPtr dialog, IntPtr button) {
            IntPtr result;
            if (IsRadio(button)) {
                foreach (var other in Children(dialog)) {
                    if (IsRadio(other)) SendMessageTimeout(other, 0x00F1, IntPtr.Zero, IntPtr.Zero, AbortIfHung, 2000, out result);
                }
                SendMessageTimeout(button, 0x00F1, (IntPtr)1, IntPtr.Zero, AbortIfHung, 2000, out result);
            }
            return PostMessage(dialog, 0x0111, (IntPtr)(GetDlgCtrlID(button) & 0xFFFF), button);
        }

        public static IntPtr[] VisibleTopLevelWindows() {
            var windows = new List<IntPtr>();
            EnumWindows((window, parameter) => { if (IsWindowVisible(window)) windows.Add(window); return true; }, IntPtr.Zero);
            return windows.ToArray();
        }
        public static int ProcessId(IntPtr window) { uint id; GetWindowThreadProcessId(window, out id); return (int)id; }
        public static string Title(IntPtr window) { var text = new StringBuilder(512); GetWindowText(window, text, text.Capacity); return text.ToString(); }
        public static string ClassName(IntPtr window) { var text = new StringBuilder(256); GetClassName(window, text, text.Capacity); return text.ToString(); }
        public static int[] Bounds(IntPtr window) {
            Rect r;
            return GetWindowRect(window, out r) ? new[] { r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top } : new int[0];
        }
        // PW_RENDERFULLCONTENT: the window's own content, even where another window overlaps it.
        public static bool Render(IntPtr window, IntPtr hdc) { return PrintWindow(window, hdc, 2); }
    }
}
'@
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
$UiaElement = [System.Windows.Automation.AutomationElement]
$Descendants = [System.Windows.Automation.TreeScope]::Descendants
$CT = [System.Windows.Automation.ControlType]

function Save-WindowImage([IntPtr] $Window, [string] $Label) {
    $bounds = [RdcmResiduals.Native]::Bounds($Window)
    if ($bounds.Count -ne 4 -or $bounds[2] -le 0 -or $bounds[3] -le 0) { return '' }
    $script:shot++
    $path = Join-Path $shots ('{0:D2}-{1}.png' -f $script:shot, $Label)
    $bitmap = [System.Drawing.Bitmap]::new($bounds[2], $bounds[3])
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $hdc = $graphics.GetHdc()
            try { $rendered = [RdcmResiduals.Native]::Render($Window, $hdc) } finally { $graphics.ReleaseHdc($hdc) }
            if (-not $rendered) { return '' }
        }
        finally { $graphics.Dispose() }
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bitmap.Dispose() }
    Split-Path $path -Leaf
}
function Add-Shot([string] $Name, [IntPtr] $Window, [string] $Label) {
    $file = Save-WindowImage $Window $Label
    Add-Row $Name $(if ($file) { 'PASS' } else { 'NOTE' }) $(if ($file) { $file } else { 'PrintWindow wrote no image' })
}
# Callers wrap the result in @(): PowerShell unrolls an empty or one-item array returned from a function.
function Get-OtherWindows([int] $ProcessId, [IntPtr] $Except) {
    @([RdcmResiduals.Native]::VisibleTopLevelWindows() | Where-Object {
        $_ -ne $Except -and [RdcmResiduals.Native]::ProcessId($_) -eq $ProcessId })
}

# --- UI Automation -------------------------------------------------------------------------------------------------
function New-Condition([string] $Name, $Type) {
    $parts = @()
    if ($Name) { $parts += [System.Windows.Automation.PropertyCondition]::new($UiaElement::NameProperty, $Name) }
    if ($Type) { $parts += [System.Windows.Automation.PropertyCondition]::new($UiaElement::ControlTypeProperty, $Type) }
    if ($parts.Count -eq 1) { return $parts[0] }
    [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]$parts)
}
function Find-Element($Root, [string] $Name, $Type, [int] $Seconds = 30) {
    $condition = New-Condition $Name $Type
    Wait-Until { $Root.FindFirst($Descendants, $condition) } $Seconds
}
function Invoke-Element($Element) { $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Select-Element($Element) { $Element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
# Installer windows are Win32 dialogs: read their own child controls. (UI Automation lists an owned message box under
# its owner, and run 49988593621 showed the message box's buttons without the Button control type.) RDCM's dialogs are
# WPF and have no child controls, so they are read through UI Automation.
function Read-Window([IntPtr] $Window) {
    $texts = [Collections.Generic.List[string]]::new()
    $controls = [Collections.Generic.List[string]]::new()
    foreach ($child in [RdcmResiduals.Native]::Children($Window)) {
        $text = [RdcmResiduals.Native]::ControlText($child).Trim()
        $class = [RdcmResiduals.Native]::ClassName($child)
        if (-not $text) { continue }
        if ($class -eq 'Button') { $controls.Add("Button: $text") } elseif (-not $texts.Contains($text)) { $texts.Add($text) }
    }
    if ($texts.Count + $controls.Count) { return [pscustomobject]@{ Texts = @($texts); Controls = @($controls) } }
    try {
        foreach ($element in $UiaElement::FromHandle($Window).FindAll($Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
            $name = $element.Current.Name
            if (-not $name) { continue }
            $type = $element.Current.ControlType
            if ($type -eq $CT::Button -or $type -eq $CT::RadioButton) { $controls.Add("$($type.ProgrammaticName -replace '^ControlType\.'): $name") }
            elseif (-not $texts.Contains($name)) { $texts.Add($name) }
        }
    }
    catch { $texts.Add("(UI Automation read stopped: $($_.Exception.Message))") }
    [pscustomobject]@{ Texts = @($texts); Controls = @($controls) }
}
# Presses the first button (or selects the first radio button) whose name, without access-key markers, matches: a Win32
# child control when the window has one, otherwise through UI Automation.
function Use-Control([IntPtr] $Window, [string] $Pattern, $Type) {
    foreach ($child in [RdcmResiduals.Native]::Children($Window)) {
        if ([RdcmResiduals.Native]::ClassName($child) -ne 'Button') { continue }
        $name = [RdcmResiduals.Native]::ControlText($child)
        if (($name -replace '&', '') -notmatch $Pattern) { continue }
        if (-not [RdcmResiduals.Native]::Press($Window, $child)) { throw "Posting the click on '$name' failed." }
        return $name
    }
    foreach ($element in $UiaElement::FromHandle($Window).FindAll($Descendants, (New-Condition '' $Type))) {
        $name = $element.Current.Name
        if (($name -replace '&', '') -notmatch $Pattern) { continue }
        if ($Type -eq $CT::RadioButton) { Select-Element $element } else { Invoke-Element $element }
        return $name
    }
    throw "No $($Type.ProgrammaticName) matching '$Pattern'."
}
# Failure evidence: the window's control-view tree (type, name, AutomationId), depth-limited, plus its own image.
function Save-WindowEvidence([IntPtr] $Window, [string] $Label) {
    $lines = [Collections.Generic.List[string]]::new()
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    function Add-Node($Element, [int] $Depth) {
        if ($Depth -gt 12 -or $lines.Count -ge 600) { return }
        $c = $Element.Current
        $lines.Add(('{0}{1} "{2}" [{3}]{4}' -f ('  ' * $Depth), ($c.ControlType.ProgrammaticName -replace '^ControlType\.'), $c.Name,
            $c.AutomationId, $(if ($c.IsOffscreen) { ' offscreen' } else { '' })))
        $child = $walker.GetFirstChild($Element)
        while ($child) { Add-Node $child ($Depth + 1); $child = $walker.GetNextSibling($child) }
    }
    try { Add-Node ($UiaElement::FromHandle($Window)) 0 } catch { $lines.Add("(stopped: $($_.Exception.Message))") }
    $script:shot++
    $lines | Set-Content -LiteralPath (Join-Path $shots ('{0:D2}-{1}-tree.txt' -f $script:shot, $Label)) -Encoding utf8NoBOM
    Save-WindowImage $Window $Label | Out-Null
}

# --- Lab session state (the runner's own Remote Desktop host) ------------------------------------------------------
$LabAccount = ($env:RDCM_LAB_USER -split '\\')[-1]
function Get-LabSession {
    foreach ($line in @(& quser.exe 2>$null)) {
        if ($line -match "^\s*>?$([regex]::Escape($LabAccount))\s+(?:\S+\s+)?\d+\s+(\w+)") { return $Matches[1] }
    }
    'none'
}

# --- Packages ------------------------------------------------------------------------------------------------------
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
    $value
}
function Get-Property([string] $Msi, [string] $Name) {
    Get-MsiValue $Msi ('SELECT `Value` FROM `Property` WHERE `Property` = ''{0}''' -f $Name)
}
# $Files is the package's program files, its executable first.
function Get-Package([string] $Msi, [string] $Label, [string] $PinnedSha, [string] $HashFile, [string[]] $Files) {
    $path = (Resolve-Path -LiteralPath $Msi).Path
    $sha = Get-Sha $path
    if ($PinnedSha) { Check "$Label SHA-256 matches the pinned value" ($sha -eq $PinnedSha) $sha }
    $pkg = [pscustomobject]@{
        Path = $path; Sha = $sha; Version = Get-Property $path 'ProductVersion'; Code = Get-Property $path 'ProductCode'
        Hashes = @{}; Files = $Files; Exe = Join-Path $installDir $Files[0]
        Downgrade = (Get-MsiValue $path 'SELECT `Description` FROM `LaunchCondition` WHERE `Condition` = ''NOT WIX_DOWNGRADE_DETECTED''').Replace(
            '[ProductName]', (Get-Property $path 'ProductName'))
    }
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
# The other name's files leave with the product that installed them (TD-14). On the restart path a 1.5.3 file the
# running 1.5.3 still holds may stay until the restart, but only when its deletion is in -PendingRestart.
function Assert-Installed($Pkg, [string] $Step, [string[]] $PendingRestart = @()) {
    $others = @($packages | Where-Object { $_.Code -ne $Pkg.Code -and $wi.ProductState($_.Code) -eq 5 })
    Check "${Step}: only $($Pkg.Version) $($Pkg.Code) installed" ($wi.ProductState($Pkg.Code) -eq 5 -and $others.Count -eq 0)
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Pkg.Exe).FileVersion
    Check "${Step}: $(Split-Path $Pkg.Exe -Leaf) file version" ($version -eq "$($Pkg.Version).0") $version
    foreach ($file in @($Pkg.Hashes.Keys)) {
        Check "${Step}: $file matches the candidate's publish output" ((Get-Sha (Join-Path $installDir $file)) -eq $Pkg.Hashes[$file])
    }
    $left = @(@($OldFiles) + @($NewFiles) | Where-Object { $Pkg.Files -notcontains $_ -and (Test-Path -LiteralPath (Join-Path $installDir $_)) })
    $stale = @($left | Where-Object { $PendingRestart -notcontains (Join-Path $installDir $_) })
    Check "${Step}: no program file under the other name left in the install folder" ($stale.Count -eq 0) "left: $left; not held for the restart: $stale"
}
function Start-Msi([string] $Name, [string] $Arguments, [string] $Ui) {
    $script:seq++
    $log = Join-Path $LogRoot ('{0:D2}-{1}.log' -f $script:seq, $Name)
    $p = Start-Process msiexec.exe -ArgumentList "$Arguments $Ui /norestart /L*v `"$log`"" -PassThru; $null = $p.Handle
    $script:msi = $p
    [pscustomobject]@{ Name = $Name; Process = $p; Log = $log }
}
function Wait-Msi($Run, [int] $Expected) {
    if (-not $Run.Process.WaitForExit(600000)) { $Run.Process.Kill(); Check "$($Run.Name) finished within 10 min" $false }
    Check "$($Run.Name) exit code $Expected" ($Run.Process.ExitCode -eq $Expected) "exit $($Run.Process.ExitCode); $(Split-Path $Run.Log -Leaf)"
}
function Install-Quiet([string] $Name, $Pkg, [int] $Expected) {
    Check "${Name}: package digest unchanged before msiexec" ((Get-Sha $Pkg.Path) -eq $Pkg.Sha)
    $run = Start-Msi $Name "/i `"$($Pkg.Path)`"" '/qn'
    Wait-Msi $run $Expected
    $run.Log
}

# --- Data ----------------------------------------------------------------------------------------------------------
function Get-DataHashes {
    $map = @{}
    Get-ChildItem -LiteralPath $userdata -File -Force -Recurse | ForEach-Object {
        $map[[IO.Path]::GetRelativePath($userdata, $_.FullName)] = Get-Sha $_.FullName
    }
    $map
}
# Installer steps leave every data file byte-identical. RDCM rewrites settings.json when it closes, and a profile save
# changes the files named in -Saved; those become the new reference after their own checks.
function Assert-Data([string] $Step, [switch] $AppRan, [string[]] $Saved = @()) {
    $now = Get-DataHashes
    $allowed = @($Saved) + $(if ($AppRan) { 'settings.json' } else { @() })
    $missing = @($script:data.Keys | Where-Object { -not $now.ContainsKey($_) })
    $changed = @($script:data.Keys | Where-Object { $now.ContainsKey($_) -and $now[$_] -ne $script:data[$_] -and $allowed -notcontains $_ })
    $added = @($now.Keys | Where-Object { -not $script:data.ContainsKey($_) })
    Check "${Step}: user data preserved" ($missing.Count + $changed.Count -eq 0) "missing: $missing; changed: $changed; added: $added"
    if ($AppRan) {
        $settings = Get-Content -LiteralPath (Join-Path $userdata 'settings.json') -Raw | ConvertFrom-Json
        Check "${Step}: settings.json still valid synthetic settings" ($settings.Appearance -eq 'Dark')
    }
    $script:data = $now
}

# --- RDCM ----------------------------------------------------------------------------------------------------------
function Start-Rdcm([string] $Step, $Pkg) {
    Check "${Step}: no RDPlex or RDCM process before launch" (@(Get-Process -Name $AppProcesses -ErrorAction SilentlyContinue).Count -eq 0)
    $p = Start-Process -FilePath $Pkg.Exe -PassThru; $null = $p.Handle
    $script:apps.Add($p)   # tracked from launch, so cleanup always has this process object
    $shown = Wait-Until { $p.Refresh(); $p.HasExited -or $p.MainWindowHandle -ne 0 } 90
    Check "${Step}: app window shown within 90 s" ($shown -and -not $p.HasExited -and $p.MainWindowHandle -ne 0)
    Check "${Step}: app finished starting (input idle within 30 s)" ($p.WaitForInputIdle(30000))
    $p
}
function Stop-Rdcm([string] $Step, $P) {
    [void]$P.CloseMainWindow()
    $closed = $P.WaitForExit(60000)
    Check "${Step}: app closed normally within 60 s" ($closed -and $P.ExitCode -eq 0) "exit $(if ($closed) { $P.ExitCode } else { 'none' })"
}
# By AutomationId, which every version has; its name is "Connection profiles" up to 2.6 and "Connections" after it.
function Get-ProfileList($P) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($UiaElement::AutomationIdProperty, 'ConnectionsList')
    Wait-Until { $UiaElement::FromHandle($P.MainWindowHandle).FindFirst($Descendants, $condition) } 30
}
# The list shows each profile by name (ListBoxItem AutomationProperties.Name = profile Name in 1.5.3 and the candidate).
function Assert-ProfilesListed([string] $Step, $P) {
    $list = Get-ProfileList $P
    Check "${Step}: connection list found through UI Automation" ($null -ne $list)
    $listed = Wait-Until {
        $names = @($list.FindAll($Descendants, (New-Condition '' $CT::ListItem)) | ForEach-Object { $_.Current.Name })
        if (@($ProfileNames | Where-Object { $names -notcontains $_ }).Count -eq 0) { , $names }
    } 30
    Check "${Step}: the list shows the synthetic profiles" ($null -ne $listed) "listed: $(@($listed) -join ', ')"
    $list
}
# Every dialog has a title; a tooltip under the mouse pointer and a menu are windows without one.
function Get-Dialogs([int] $ProcessId, [IntPtr] $Except) {
    Get-OtherWindows $ProcessId $Except | Where-Object { [RdcmResiduals.Native]::Title($_) }
}
function Assert-NoRdcmDialog([string] $Step, $P) {
    $extra = @(Get-Dialogs $P.Id $P.MainWindowHandle)
    $detail = @($extra | ForEach-Object { "'$([RdcmResiduals.Native]::Title($_))' $(Save-WindowImage $_ 'rdcm-unexpected-window')" }) -join '; '
    Check "${Step}: no app dialog open" ($extra.Count -eq 0) $detail
}

# --- Installer windows: read, capture and answer each one as it opens ----------------------------------------------
function Get-WindowKind([string] $Owner, [string] $Title, $Content) {
    $text = (@($Content.Texts) + $Title) -join "`n"
    if ($Owner -eq 'msiexec' -and ($text.Contains($CloseText) -or $text.Contains($BaselineCloseText))) { return 'installer-close-prompt' }
    if ($Owner -eq 'msiexec' -and $text -match 'should be closed before continuing|close applications|files in use|being used by') { return 'installer-files-in-use' }
    if ($Owner -eq 'RDCM' -and $Title -eq 'Remote sessions are still active') { return 'rdcm-sessions-active' }
    if ($Owner -eq 'msiexec') { return 'installer-other' }
    'rdcm-other'
}
function Watch-Installer($Msi, [hashtable] $Policy, $Rdcm, [IntPtr] $RdcmMain) {
    $session = (Get-Process -Id $PID).SessionId
    $seen = @{}
    $deadline = (Get-Date).AddMinutes(10)
    while (-not $Msi.HasExited -and (Get-Date) -lt $deadline) {
        $owners = @{}
        Get-Process -Name msiexec -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session | ForEach-Object { $owners[$_.Id] = 'msiexec' }
        if (-not $Rdcm.HasExited) { $owners[$Rdcm.Id] = 'RDCM' }
        foreach ($window in [RdcmResiduals.Native]::VisibleTopLevelWindows()) {
            $owner = $owners[[RdcmResiduals.Native]::ProcessId($window)]
            if (-not $owner -or $window -eq $RdcmMain -or $seen.ContainsKey($window.ToInt64())) { continue }
            $seen[$window.ToInt64()] = $true
            Start-Sleep -Milliseconds 700   # let the window finish drawing before it is read and captured
            $title = [RdcmResiduals.Native]::Title($window)
            $content = Read-Window $window
            $kind = Get-WindowKind $owner $title $content
            $shot = Save-WindowImage $window $kind
            $action = ''
            if ($Policy.ContainsKey($kind)) {
                $action = try { & $Policy[$kind] $window } catch { "FAILED: $($_.Exception.Message)" }
            }
            $prompts.Add([pscustomobject]@{
                Time = (Get-Date).ToString('HH:mm:ss.fff'); Kind = $kind; Process = $owner; Title = $title
                Class = [RdcmResiduals.Native]::ClassName($window); Texts = $content.Texts; Controls = $content.Controls
                Screenshot = $shot; Action = $action; LabSession = Get-LabSession })
            Write-Host "Window: $kind ($owner, '$title') -> $(if ($action) { $action } else { 'no action' }) [$shot]"
        }
        Start-Sleep -Milliseconds 250
    }
}
$Answers = @{
    Ignore        = { param($w) 'pressed ' + (Use-Control $w '^Ignore$' $CT::Button) }
    DisconnectAll = { param($w) 'pressed ' + (Use-Control $w '^Disconnect all active remote sessions and exit$' $CT::Button) }
    KeepSessions  = { param($w) 'pressed ' + (Use-Control $w '^Cancel exit and keep sessions open$' $CT::Button) }
    DoNotClose    = { param($w)
        $choice = Use-Control $w '^Do not close' $CT::RadioButton
        Start-Sleep -Milliseconds 300
        "selected $choice; pressed $(Use-Control $w '^OK$' $CT::Button)" }
}

# --- Scenario ------------------------------------------------------------------------------------------------------
$script:seq = 0; $script:shot = 0; $script:msi = $null; $script:apps = [Collections.Generic.List[object]]::new()
$script:lastProbeError = ''
$failed = $false
$session = (Get-Process -Id $PID).SessionId
try {
    Check 'Interactive desktop session' ([Environment]::UserInteractive -and $session -ne 0) "session $session"
    Check 'No RDPlex or RDCM process running' (@(Get-Process -Name $AppProcesses -ErrorAction SilentlyContinue).Count -eq 0)
    Check 'No prior RDPlex or RDCM install' (-not (Test-Path -LiteralPath $installDir) -and -not (Test-Path -LiteralPath 'HKCU:\Software\RDCM') -and
        -not (Test-Path -LiteralPath 'HKCU:\Software\RDPlex'))
    Check 'User data folder absent or empty' (-not (Test-Path -LiteralPath $userdata) -or @(Get-ChildItem -LiteralPath $userdata -Force).Count -eq 0)

    # 2 (first, so the 1.5.3 install is shown to leave the data alone). The lab profile names the runner's own host and
    #   throwaway account; Windows Credential Manager holds its sign-in.
    New-Item -ItemType Directory -Path $userdata -Force | Out-Null
    $profiles = @(
        [ordered]@{ Id = '5d2a9c3e-61f0-4b7a-8c1d-0e6f4a7b0001'; Name = $ProfileNames[0]; Host = 'alpha.residual.example'; Port = 3389; Username = 'residual.tester'; Group = 'Residual'; Notes = 'Synthetic.' }
        [ordered]@{ Id = '5d2a9c3e-61f0-4b7a-8c1d-0e6f4a7b0002'; Name = $EditName; Host = '192.0.2.20'; Port = 3390; Username = ''; Group = 'Residual'; Notes = 'Synthetic.' }
        [ordered]@{ Id = '5d2a9c3e-61f0-4b7a-8c1d-0e6f4a7b0003'; Name = $LabName; Host = $env:RDCM_LAB_HOST; Port = 3389; Username = $env:RDCM_LAB_USER; Group = 'Lab'; Notes = 'Synthetic: the runner''s own throwaway host.' }
    )
    ConvertTo-Json -InputObject $profiles | Set-Content -LiteralPath (Join-Path $userdata 'connections.json') -Encoding utf8NoBOM
    @{ Appearance = 'Dark'; CompactConnectionList = $true; FavoriteProfileIds = @($profiles[0].Id) } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $userdata 'settings.json') -Encoding utf8NoBOM
    "RDCM installer residuals sentinel $([guid]::NewGuid())" | Set-Content -LiteralPath (Join-Path $userdata 'installer-residuals-sentinel.txt') -Encoding utf8NoBOM
    $script:data = Get-DataHashes
    Check 'Synthetic profiles, settings and a sentinel written' ($script:data.Count -eq 3) (@($script:data.Keys) -join ', ')

    # 1. Published 1.5.3, pinned, installed quietly.
    $script:step = '1'
    $download = Join-Path $env:RUNNER_TEMP ('rdcm-baseline-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $download | Out-Null
    $baselineMsi = Join-Path $download 'RDCM-1.5.3-win-x64.msi'
    Invoke-WebRequest -Uri $BaselineUrl -OutFile $baselineMsi -TimeoutSec 180
    $baseline = Get-Package $baselineMsi 'Published 1.5.3' $BaselineSha '' $OldFiles   # stops on a pin mismatch before reading the MSI
    Check 'Published ProductCode and version' ($baseline.Code -eq $BaselineCode -and $baseline.Version -eq '1.5.3') "$($baseline.Code) $($baseline.Version)"
    $candidateMsi = @(Get-ChildItem -LiteralPath $CandidateDir -Filter 'RDPlex-*-win-x64.msi' -File)
    Check 'One candidate MSI' ($candidateMsi.Count -eq 1) (($candidateMsi | ForEach-Object Name) -join ', ')
    $candidate = Get-Package $candidateMsi[0].FullName 'Candidate' '' (Join-Path $CandidateDir 'publish-sha256.txt') $NewFiles
    Check 'Candidate is newer than 1.5.3' ([version]$candidate.Version -gt [version]'1.5.3' -and $candidate.Code -ne $baseline.Code) "$($candidate.Version) $($candidate.Code)"
    $packages = @($baseline, $candidate)
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()   # release the read-only package handles
    Install-Quiet 'install-published-1.5.3' $baseline 0 | Out-Null
    $baseline.Hashes = @{}
    Assert-Installed $baseline '1.5.3 install'
    $script:step = '2'
    Assert-Data 'After the 1.5.3 install'

    # 3. The installed 1.5.3 reads the data and connects the lab profile through its own Connect button.
    $script:step = '3'
    $rdcm = Start-Rdcm '1.5.3' $baseline
    $rdcmMain = $rdcm.MainWindowHandle
    $list = Assert-ProfilesListed '1.5.3' $rdcm
    $labItem = Find-Element $list $LabName $CT::ListItem 10
    Select-Element $labItem
    $connect = Find-Element ($UiaElement::FromHandle($rdcmMain)) 'Connect selected profile in a workspace tab' $CT::Button
    Check 'Connect button enabled for the selected lab profile' ($null -ne (Wait-Until { $connect.Current.IsEnabled } 10))
    Invoke-Element $connect
    $state = Wait-Until { if ((Get-LabSession) -eq 'Active' -or @(Get-Dialogs $rdcm.Id $rdcmMain).Count -gt 0) { $true } } 120
    Assert-NoRdcmDialog '1.5.3 connect' $rdcm
    Check 'Lab account has an active Remote Desktop session opened by RDCM 1.5.3' ((Get-LabSession) -eq 'Active') "quser state: $(Get-LabSession)"
    Start-Sleep -Seconds 5   # let the remote desktop draw
    Add-Shot 'RDCM 1.5.3 window with the live session captured' $rdcmMain 'rdcm-1.5.3-connected'

    # 4. Upgrade with basic UI while the session is live. Every window that opens is captured and answered.
    $script:step = '4'
    $policy = @{ 'installer-close-prompt' = $Answers.Ignore; 'installer-files-in-use' = $Answers.DoNotClose }
    $policy['rdcm-sessions-active'] = if ($Scenario -eq 'Upgrade') { $Answers.DisconnectAll } else { $Answers.KeepSessions }
    Check 'Candidate package digest unchanged before msiexec' ((Get-Sha $candidate.Path) -eq $candidate.Sha)
    $upgrade = Start-Msi "upgrade-basic-ui-$($Scenario.ToLowerInvariant())" "/i `"$($candidate.Path)`"" '/qb'
    Watch-Installer $upgrade.Process $policy $rdcm $rdcmMain
    $prompts | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogRoot 'prompts.json') -Encoding utf8NoBOM
    $closePrompts = @($prompts | Where-Object Kind -eq 'installer-close-prompt')
    $sessionPrompts = @($prompts | Where-Object Kind -eq 'rdcm-sessions-active')
    Check "Installer close prompt shown under /qb and captured" ($closePrompts.Count -ge 1 -and $closePrompts[0].Screenshot) `
        "$($closePrompts.Count) shown; buttons: $(if ($closePrompts) { $closePrompts[0].Controls -join ', ' }); $(if ($closePrompts) { $closePrompts[0].Screenshot })"
    Check 'Installer close prompt answered with Ignore' (@($closePrompts | Where-Object { $_.Action -notmatch '^pressed &?Ignore$' }).Count -eq 0) (($closePrompts | ForEach-Object Action) -join '; ')
    Check "RDCM 1.5.3 asked before disconnecting the live session, captured" ($sessionPrompts.Count -ge 1 -and $sessionPrompts[0].Screenshot) `
        "$($sessionPrompts.Count) shown; $(if ($sessionPrompts) { ($sessionPrompts[0].Controls -join ', ') + '; ' + $sessionPrompts[0].Screenshot })"
    Check 'RDCM prompts answered' (@($sessionPrompts | Where-Object { $_.Action -notlike 'pressed *' }).Count -eq 0) (($sessionPrompts | ForEach-Object Action) -join '; ')
    $others = @($prompts | Where-Object Kind -in 'installer-files-in-use', 'rdcm-other')
    Add-Row 'Other installer or RDCM windows during the upgrade' 'NOTE' (@($prompts | ForEach-Object { "$($_.Kind) '$($_.Title)' $($_.Action)" }) -join ' | ')

    if ($Scenario -eq 'Upgrade') {
        Wait-Msi $upgrade 0
        Check 'No files-in-use or unexpected RDCM window' ($others.Count -eq 0) (($others | ForEach-Object Kind) -join ', ')
        Check 'RDCM 1.5.3 closed itself after its own confirmation' ($rdcm.HasExited -and $rdcm.ExitCode -eq 0) "exit $(if ($rdcm.HasExited) { $rdcm.ExitCode } else { 'still running' })"
        Add-Row 'Lab session after RDCM disconnected it' 'NOTE' "quser state: $(Get-LabSession)"
        Assert-Installed $candidate 'Upgrade'

        # 5. Data kept; the first candidate save that adds an environment label keeps the before-1.9.0 checkpoint.
        $script:step = '5'
        Assert-Data 'After the upgrade' -AppRan
        $app = Start-Rdcm "$($candidate.Version) after the upgrade" $candidate
        $list = Assert-ProfilesListed "$($candidate.Version) after the upgrade" $app
        $connectionsBefore = Get-Sha (Join-Path $userdata 'connections.json')
        # The checkpoint must hold the file 1.5.3 left, not one the candidate rewrote when it started.
        Check 'connections.json still as 1.5.3 left it before the first candidate save' ($connectionsBefore -eq $script:data['connections.json'])
        # The selected row's "..." button opens its menu, a window of its own without a title.
        $row = Find-Element $list $EditName $CT::ListItem 10
        Select-Element $row
        Invoke-Element (Find-Element $row "More actions for $EditName" $CT::Button 10)
        $edit = Wait-Until {
            foreach ($menu in @(Get-OtherWindows $app.Id $app.MainWindowHandle)) {
                $item = $UiaElement::FromHandle($menu).FindFirst($Descendants, (New-Condition 'Edit selected connection' $CT::MenuItem))
                if ($item) { return $item }
            }
        } 15
        Check 'Edit is in the selected connection''s menu, enabled' ($null -ne $edit -and $edit.Current.IsEnabled)
        Invoke-Element $edit
        $editor = Wait-Until { Get-Dialogs $app.Id $app.MainWindowHandle | Select-Object -First 1 } 30
        Check 'Connection editor opened' ($null -ne $editor) $(if ($editor) { [RdcmResiduals.Native]::Title($editor) })
        $editorElement = $UiaElement::FromHandle($editor)
        $environment = Find-Element $editorElement 'Environment' $CT::List 15
        Check 'Environment field found' ($null -ne $environment)
        Select-Element (Find-Element $environment $EditEnvironment $CT::ListItem 10)
        $selected = @($environment.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection() | ForEach-Object { $_.Current.Name })
        Check "Environment set to $EditEnvironment in the editor" ($selected -contains $EditEnvironment) ($selected -join ', ')
        Add-Shot 'Editor captured before Save' $editor 'editor-environment'
        Invoke-Element (Find-Element $editorElement 'Save without connecting' $CT::Button 10)
        Check 'Editor closed after Save' ($null -ne (Wait-Until { -not [RdcmResiduals.Native]::IsWindow($editor) } 30))
        Check 'connections.json saved' ($null -ne (Wait-Until { (Get-Sha (Join-Path $userdata 'connections.json')) -ne $connectionsBefore } 30))
        Assert-NoRdcmDialog 'After Save' $app
        $saved = Get-Content -LiteralPath (Join-Path $userdata 'connections.json') -Raw | ConvertFrom-Json
        $savedProfile = @($saved | Where-Object Name -eq $EditName)
        $savedEnvironment = if ($savedProfile.Count -eq 1) { $savedProfile[0].PSObject.Properties['Environment'] | ForEach-Object Value }
        Check "connections.json records $EditEnvironment for the edited profile" ($savedEnvironment -eq $EditEnvironment) "saved: $savedEnvironment"
        $recovery = Join-Path $userdata 'profile-recovery'
        $found = @(Get-ChildItem -LiteralPath $recovery -Directory -ErrorAction SilentlyContinue | ForEach-Object Name)
        $points = @(Get-ChildItem -LiteralPath (Join-Path $recovery 'before-1.9.0') -Filter '*.json' -File -ErrorAction SilentlyContinue)
        Check 'Upgrade checkpoint before-1.9.0 holds connections.json exactly as it was before the first save' `
            ($points.Count -eq 1 -and (Get-Sha $points[0].FullName) -eq $connectionsBefore) "folders: $($found -join ', '); points: $(($points | ForEach-Object Name) -join ', ')"
        Check 'No before-1.7.0 checkpoint (no display preference or multi-line note saved)' ($found -notcontains 'before-1.7.0')
        Stop-Rdcm 'Checkpoint save' $app
        $savedFiles = @((Get-DataHashes).Keys | Where-Object { $_ -like 'connections.json*' })
        Assert-Data 'After the checkpoint save' -AppRan -Saved $savedFiles

        # 6. Uninstall keeps data, reinstall reads it, the published 1.5.3 is refused over the candidate.
        $script:step = '6u'
        $uninstall = Start-Msi 'uninstall' "/x $($candidate.Code)" '/qn'
        Wait-Msi $uninstall 0
        Check 'No RDPlex or RDCM product installed' (@($packages | Where-Object { $wi.ProductState($_.Code) -eq 5 }).Count -eq 0)
        Check 'Install folder removed' (-not (Test-Path -LiteralPath $installDir))
        Assert-Data 'Uninstall'
        Check 'Upgrade checkpoint kept by the uninstall' (@(Get-ChildItem -LiteralPath (Join-Path $recovery 'before-1.9.0') -Filter '*.json' -File).Count -eq 1)

        $script:step = '6i'
        Install-Quiet 'reinstall' $candidate 0 | Out-Null
        Assert-Installed $candidate 'Reinstall'
        Assert-Data 'Reinstall'
        $app = Start-Rdcm 'Reinstalled' $candidate
        $list = Assert-ProfilesListed 'Reinstalled' $app
        $badge = Find-Element (Find-Element $list $EditName $CT::ListItem 10) "$EditEnvironment environment" $null 10
        Check "Reinstalled app shows the kept $EditEnvironment label on the edited profile" ($null -ne $badge)
        Add-Shot 'Reinstalled app captured' $app.MainWindowHandle 'rdcm-reinstalled'
        Stop-Rdcm 'Reinstalled' $app
        Assert-Data 'Reinstalled app run' -AppRan

        $script:step = '6d'
        $log = Install-Quiet 'refuse-published-1.5.3' $baseline 1603
        Check 'Log shows the downgrade launch-condition message' ($baseline.Downgrade -and (Get-Content -LiteralPath $log -Raw).Contains($baseline.Downgrade)) $baseline.Downgrade
        Assert-Installed $candidate 'After the refusal'
        Assert-Data 'After the refusal'
    }
    else {
        # Since 2.5 nothing the candidate installs is in use (its files are RDPlex.*, TD-14), so msiexec returns 0; the restart
        # need belongs to the removal of 1.5.3 nested in the upgrade (run 50725628079), checked in step 6 below.
        Wait-Msi $upgrade 0
        $unexpected = @($prompts | Where-Object Kind -eq 'rdcm-other')
        Check 'No unexpected RDCM window' ($unexpected.Count -eq 0) (($unexpected | ForEach-Object Title) -join ', ')
        Check 'RDCM 1.5.3 still running: the installer never terminated it' (-not $rdcm.HasExited)
        Check 'Lab session still active' ((Get-LabSession) -eq 'Active') "quser state: $(Get-LabSession)"
        Add-Shot 'RDCM 1.5.3 window after the installer finished' $rdcmMain 'rdcm-1.5.3-still-connected'

        # 6. Restart path. Run 49990689913 (before the rename) showed what Windows Installer does with the files RDCM
        #    holds: it moves the in-use RDCM.exe and RDCM.dll aside (C:\Config.Msi\*.rbf) and schedules only the deletion
        #    of the old copies for the restart. Since 2.5 the candidate's files have new names (RDPlex.*, TD-14), so the
        #    files held in use are the 1.5.3 files that the removal of 1.5.3 takes away.
        $script:step = '6r'
        $logText = Get-Content -LiteralPath $upgrade.Log -Raw
        @($logText -split '\r?\n' | Where-Object { $_ -match 'in use|reboot|restart' -and $_ -notmatch 'Property\(' }) |
            Set-Content -LiteralPath (Join-Path $LogRoot 'restart-log-excerpt.txt') -Encoding utf8NoBOM
        # The removal of 1.5.3 takes away every RDCM.* file and moves the copies the running 1.5.3 holds to C:\Config.Msi
        # (run 50725628079 logs FileRemove for all four, then reboot deletions of two .rbf copies).
        $removed = @([regex]::Matches($logText, 'FileRemove\(,FileName=([^,]+),') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
        Check 'Upgrade log: the removal of 1.5.3 removes its program files (RDCM.*)' (@($OldFiles | Where-Object { $removed -notcontains $_ }).Count -eq 0) ($removed -join ', ')
        $scheduled = @([regex]::Matches($logText, 'Scheduling reboot operation: Deleting file (.+?)\. Must reboot') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
        Check 'Upgrade log schedules the old in-use copies in C:\Config.Msi for deletion at restart' ($scheduled.Count -ge 1 -and @($scheduled | Where-Object { $_ -notlike 'C:\Config.Msi\*' }).Count -eq 0) ($scheduled -join ', ')
        # Read as plain strings: deletions are pairs with an empty target, which a multi-string can drop. Entries carry a
        # prefix before \??\ ("*1\??\C:\Config.Msi\..." in run 49991366061), so everything up to \??\ is dropped.
        $raw = @((Get-Item -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager').GetValue('PendingFileRenameOperations') | Where-Object { $_ })
        $raw | Where-Object { $_ -like '*\Config.Msi\*' -or $_ -like '*\Programs\RDCM\*' } |
            Set-Content -LiteralPath (Join-Path $LogRoot 'pending-file-operations.txt') -Encoding utf8NoBOM
        $pending = @($raw | ForEach-Object { $_ -replace '^.*?\\\?\?\\', '' })
        # The log says each entry is a deletion; the registry check is that Windows holds it for the restart.
        foreach ($path in $scheduled) {
            Check "PendingFileRenameOperations holds $path for the restart" ($pending -contains $path)
        }
        # Nothing may rename or delete the candidate's files at restart: they are already in place. Only a 1.5.3 file
        # the running 1.5.3 still holds may wait in the install folder for its deletion.
        $touching = @($pending | Where-Object { $_ -like '*\Programs\RDCM\*' -and $OldFiles -notcontains (Split-Path $_ -Leaf) })
        Check 'No pending restart operation touches anything in the install folder but a 1.5.3 file' ($touching.Count -eq 0) ($touching -join ', ')
        Assert-Installed $candidate 'Restart path, before the restart' $pending
        Add-Row 'Restart itself' 'NOTE' 'A GitHub-hosted runner cannot restart inside a job, so the deletion of the old copies at restart was not observed.'
        # 1.5.3 ran and connected in step 3, so it may have recorded the recent connection in settings.json.
        Assert-Data 'Restart path (RDCM still open)' -AppRan
    }
}
catch {
    $failed = $true
    if ($_.Exception.Message -notlike 'Stopped:*') {
        $where = "line $($_.InvocationInfo.ScriptLineNumber): $($_.InvocationInfo.Line.Trim())"
        Add-Row 'Unexpected error' 'FAIL' "$($_.Exception.Message) | $where"
    }
    if ($script:lastProbeError) { Add-Row 'Last UI Automation probe error' 'NOTE' $script:lastProbeError }
    foreach ($p in @($script:apps | Where-Object { -not $_.HasExited })) {
        foreach ($window in [RdcmResiduals.Native]::VisibleTopLevelWindows() | Where-Object { [RdcmResiduals.Native]::ProcessId($_) -eq $p.Id }) {
            Save-WindowEvidence $window 'failure-rdcm-window'
        }
    }
}
finally {
    foreach ($p in @($script:apps)) {
        if (-not $p.HasExited) { $p.Kill() }   # own retained process objects only
    }
    if ($script:msi -and -not $script:msi.HasExited) { $script:msi.Kill() }
    $results | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $LogRoot 'residual-results.json') -Encoding utf8NoBOM
    $prompts | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogRoot 'prompts.json') -Encoding utf8NoBOM
    $steps = foreach ($id in $StepTitles.Keys) {
        $rows = @($results | Where-Object Step -eq $id)
        if ($Scenario -eq 'Upgrade' -and $id -eq '6r') { continue }
        if ($Scenario -eq 'Restart' -and $id -in '6u', '6i', '6d') { continue }
        $outcome = if (@($rows | Where-Object Outcome -eq 'FAIL').Count) { 'FAIL' } elseif ($rows.Count) { 'PASS' } else { 'NOT RUN' }
        "| $id | $($StepTitles[$id]) | $outcome |"
    }
    $summary = @("## RDPlex installer residuals: $Scenario", '', '| Step | Work | Outcome |', '|---|---|---|') + @($steps) +
        @('', '| Outcome | Step | Check | Detail |', '|---|---|---|---|') +
        @($results | Where-Object Outcome -ne 'PASS' | ForEach-Object { "| $($_.Outcome) | $($_.Step) | $($_.Check) | $($_.Detail -replace '\|', '/') |" }) +
        @('', 'Windows seen while msiexec ran (prompts.json, screenshots/):', '') +
        @($prompts | ForEach-Object { "- $($_.Time) $($_.Kind), $($_.Process) '$($_.Title)': $(if ($_.Action) { $_.Action } else { 'no action' }) ($($_.Screenshot))" })
    $summary | Write-Host
    if ($env:GITHUB_STEP_SUMMARY) { $summary | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
}
if ($failed) { exit 1 }
