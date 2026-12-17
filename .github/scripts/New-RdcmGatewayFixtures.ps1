<#
.SYNOPSIS
    PLAN L8 / G8: has mstsc itself write .rdp files with RD Gateway settings, as fixtures for RDCM's offline import
    check (TD-02).
.DESCRIPTION
    Hosted runners only. For each scenario the script writes a seed file holding only a fictional address and username,
    opens it with "mstsc /edit", sets the options in mstsc's own "RD Gateway Server Settings" dialog, and presses
    mstsc's Save, so every byte of the result is written by mstsc. Controls are driven with the window messages a
    click sends (BN_CLICKED, CBN_SELCHANGE, WM_SETTEXT, TCM_SETCURFOCUS), which don't depend on foreground focus.
    No connection is made, nothing is typed into a sign-in prompt, and only .example.test names are used.

    With -CommittedDirectory, each new file is also compared byte for byte with the committed fixture of the same
    name (informational: a newer runner image may ship a newer mstsc).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $CommittedDirectory
)

$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Hosted runners only: this script drives mstsc on the desktop.' }

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public sealed class RdcmWindowControl
{
    public long Handle { get; set; }
    public long Parent { get; set; }
    public string ClassName { get; set; }
    public string Text { get; set; }
    public int Id { get; set; }
    public bool Visible { get; set; }
    public bool Enabled { get; set; }
    public int Style { get; set; }
}

public static class RdcmMstsc
{
    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendNumber(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendText(IntPtr hwnd, uint message, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendBuffer(IntPtr hwnd, uint message, IntPtr wParam, StringBuilder lParam, uint flags, uint timeout, out IntPtr result);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private const uint AbortIfHung = 0x0002;
    private const uint TimeoutMs = 5000;
    private const uint WM_SETTEXT = 0x000C, WM_GETTEXT = 0x000D, WM_GETTEXTLENGTH = 0x000E, WM_COMMAND = 0x0111;
    private const uint CB_GETCOUNT = 0x0146, CB_GETLBTEXT = 0x0148, CB_GETLBTEXTLEN = 0x0149;

    public static long[] TopWindows(int processId)
    {
        var found = new List<long>();
        EnumWindows((hwnd, unused) =>
        {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner == (uint)processId && IsWindowVisible(hwnd)) found.Add(hwnd.ToInt64());
            return true;
        }, IntPtr.Zero);
        return found.ToArray();
    }

    public static bool Exists(long handle) { return IsWindow(new IntPtr(handle)) && IsWindowVisible(new IntPtr(handle)); }

    public static string ClassOf(long handle)
    {
        var name = new StringBuilder(256);
        GetClassName(new IntPtr(handle), name, name.Capacity);
        return name.ToString();
    }

    // WM_GETTEXT is marshalled across processes for standard controls; GetWindowText isn't for another process's controls.
    public static string Text(long handle)
    {
        var hwnd = new IntPtr(handle);
        IntPtr length;
        if (SendNumber(hwnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, AbortIfHung, TimeoutMs, out length) == IntPtr.Zero) return "";
        var buffer = new StringBuilder(Math.Max(length.ToInt32(), 0) + 1);
        IntPtr copied;
        SendBuffer(hwnd, WM_GETTEXT, new IntPtr(buffer.Capacity), buffer, AbortIfHung, TimeoutMs, out copied);
        return buffer.ToString();
    }

    public static RdcmWindowControl[] Controls(long window)
    {
        var found = new List<RdcmWindowControl>();
        EnumChildWindows(new IntPtr(window), (hwnd, unused) =>
        {
            found.Add(new RdcmWindowControl
            {
                Handle = hwnd.ToInt64(),
                Parent = GetParent(hwnd).ToInt64(),
                ClassName = ClassOf(hwnd.ToInt64()),
                Text = Text(hwnd.ToInt64()),
                Id = GetDlgCtrlID(hwnd),
                Visible = IsWindowVisible(hwnd),
                Enabled = IsWindowEnabled(hwnd),
                Style = GetWindowLong(hwnd, -16)
            });
            return true;
        }, IntPtr.Zero);
        return found.ToArray();
    }

    public static int Number(long handle, uint message, long wParam)
    {
        IntPtr result;
        SendNumber(new IntPtr(handle), message, new IntPtr(wParam), IntPtr.Zero, AbortIfHung, TimeoutMs, out result);
        return result.ToInt32();
    }

    public static bool SetText(long handle, string text)
    {
        IntPtr result;
        return SendText(new IntPtr(handle), WM_SETTEXT, IntPtr.Zero, text, AbortIfHung, TimeoutMs, out result) != IntPtr.Zero;
    }

    // Posts the notification a control sends its dialog when the user clicks or picks it. Posted, so a button that opens
    // a modal dialog doesn't block this script.
    public static bool Notify(long control, int notification)
    {
        var hwnd = new IntPtr(control);
        var wParam = new IntPtr((GetDlgCtrlID(hwnd) & 0xFFFF) | ((notification & 0xFFFF) << 16));
        return PostMessage(GetParent(hwnd), WM_COMMAND, wParam, hwnd);
    }

    public static string[] ComboItems(long combo)
    {
        var count = Number(combo, CB_GETCOUNT, 0);
        var items = new List<string>();
        for (var index = 0; index < count; index++)
        {
            var buffer = new StringBuilder(Math.Max(Number(combo, CB_GETLBTEXTLEN, index), 0) + 1);
            IntPtr result;
            SendBuffer(new IntPtr(combo), CB_GETLBTEXT, new IntPtr(index), buffer, AbortIfHung, TimeoutMs, out result);
            items.Add(buffer.ToString());
        }
        return items.ToArray();
    }

    public static int[] Bounds(long window)
    {
        Rect rect;
        GetWindowRect(new IntPtr(window), out rect);
        return new[] { rect.Left, rect.Top, rect.Right, rect.Bottom };
    }
}
'@

$BM_GETCHECK = 0x00F0; $BM_SETCHECK = 0x00F1; $BN_CLICKED = 0
$CB_GETCURSEL = 0x0147; $CB_SETCURSEL = 0x014E; $CBN_SELCHANGE = 1
$TCM_GETITEMCOUNT = 0x1304; $TCM_GETCURSEL = 0x130B; $TCM_SETCURFOCUS = 0x1330

$fictionalAddress = 'app.example.test'
$fictionalUser = 'EXAMPLE\ops'
$fictionalGateway = 'gw.example.test'

# Each scenario is one choice a user can make in mstsc's RD Gateway Server Settings dialog.
$scenarios = @(
    [ordered]@{ Name = 'gateway-default'; Gateway = $null }
    [ordered]@{ Name = 'gateway-ntlm-bypass-same-credentials'
                Gateway = [ordered]@{ Mode = 'Use'; Server = $fictionalGateway; Logon = 'NTLM'; Bypass = $true; SameCredentials = $true } }
    [ordered]@{ Name = 'gateway-ntlm-always'
                Gateway = [ordered]@{ Mode = 'Use'; Server = $fictionalGateway; Logon = 'NTLM'; Bypass = $false; SameCredentials = $false } }
    [ordered]@{ Name = 'gateway-smart-card-bypass'
                Gateway = [ordered]@{ Mode = 'Use'; Server = $fictionalGateway; Logon = 'SmartCard'; Bypass = $true; SameCredentials = $false } }
    [ordered]@{ Name = 'gateway-select-later-same-credentials'
                Gateway = [ordered]@{ Mode = 'Use'; Server = $fictionalGateway; Logon = 'Later'; Bypass = $false; SameCredentials = $true } }
    [ordered]@{ Name = 'gateway-auto-detect'; Gateway = [ordered]@{ Mode = 'Auto' } }
    [ordered]@{ Name = 'gateway-not-used-after-server'
                Gateway = [ordered]@{ Mode = 'Use'; Server = $fictionalGateway; Logon = 'NTLM'; Bypass = $true; SameCredentials = $false; ThenMode = 'None' } }
)

function Get-Label([string] $text) { ($text -replace '&', '').Trim() }

function Wait-For([scriptblock] $Condition, [int] $Seconds, [string] $What) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $value = & $Condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out after $Seconds s waiting for $What."
}

function Find-Button($controls, [string] $pattern) {
    $found = @($controls | Where-Object { $_.ClassName -eq 'Button' -and (Get-Label $_.Text) -match $pattern })
    if ($found.Count -ne 1) { throw "Expected one button matching '$pattern', found $($found.Count)." }
    $found[0]
}

function Get-ControlDump($controls) {
    @($controls | ForEach-Object {
        $state = if ($_.ClassName -eq 'Button') { [RdcmMstsc]::Number($_.Handle, $BM_GETCHECK, 0) } else { $null }
        [ordered]@{ class = $_.ClassName; id = $_.Id; text = $_.Text; visible = $_.Visible; enabled = $_.Enabled
                    style = ('0x{0:X8}' -f $_.Style); check = $state }
    })
}

function Set-Check($control, [bool] $on) {
    $now = [RdcmMstsc]::Number($control.Handle, $BM_GETCHECK, 0) -eq 1
    if ($now -eq $on) { return }
    # What a click does: the state changes, then the dialog is told.
    [void][RdcmMstsc]::Number($control.Handle, $BM_SETCHECK, [int]$on)
    [void][RdcmMstsc]::Notify($control.Handle, $BN_CLICKED)
    Start-Sleep -Milliseconds 400
}

function Set-Mode($radios, [string] $mode) {
    foreach ($key in @($radios.Keys)) { [void][RdcmMstsc]::Number($radios[$key].Handle, $BM_SETCHECK, [int]($key -eq $mode)) }
    [void][RdcmMstsc]::Notify($radios[$mode].Handle, $BN_CLICKED)
    Start-Sleep -Milliseconds 500
}

function Select-Tab($tab, [int] $index) {
    # TCM_SETCURFOCUS selects a tab and sends TCN_SELCHANGE, as a click does, so mstsc shows that page.
    [void][RdcmMstsc]::Number($tab.Handle, $TCM_SETCURFOCUS, $index)
    Start-Sleep -Milliseconds 600
    $selected = [RdcmMstsc]::Number($tab.Handle, $TCM_GETCURSEL, 0)
    if ($selected -ne $index) { throw "mstsc's tab $index wasn't selected (selection $selected)." }
}

function Save-WindowImage([long] $window, [string] $path) {
    try {
        Add-Type -AssemblyName System.Drawing
        $bounds = [RdcmMstsc]::Bounds($window)
        $bitmap = [System.Drawing.Bitmap]::new($bounds[2] - $bounds[0], $bounds[3] - $bounds[1])
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen($bounds[0], $bounds[1], 0, 0, $bitmap.Size)
            $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        } finally {
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    } catch {
        Write-Warning "Screenshot of window $window failed: $($_.Exception.Message)"
    }
}

function Set-Gateway($process, $main, $tab, $gateway, [string] $name, [hashtable] $record) {
    $count = [RdcmMstsc]::Number($tab.Handle, $TCM_GETITEMCOUNT, 0)
    Select-Tab $tab ($count - 1)
    $settings = Find-Button (@([RdcmMstsc]::Controls($main)) | Where-Object Visible) '^Settings(\.\.\.|…)$'
    [void][RdcmMstsc]::Notify($settings.Handle, $BN_CLICKED)
    $dialog = Wait-For {
        [RdcmMstsc]::TopWindows($process.Id) | Where-Object { $_ -ne $main -and [RdcmMstsc]::Text($_) -match 'Gateway' } | Select-Object -First 1
    } 15 'the RD Gateway Server Settings dialog'
    $record.dialogTitle = [RdcmMstsc]::Text($dialog)
    $controls = @([RdcmMstsc]::Controls($dialog))
    $record.dialogBefore = Get-ControlDump $controls

    $radios = [ordered]@{
        Auto = Find-Button $controls '^Automatically detect'
        Use  = Find-Button $controls '^Use these'
        None = Find-Button $controls '^Do not use'
    }
    Set-Mode $radios $gateway.Mode
    if ($gateway.Mode -eq 'Use') {
        $controls = @([RdcmMstsc]::Controls($dialog))
        $server = @($controls | Where-Object { $_.ClassName -eq 'Edit' -and $_.Parent -eq $dialog })
        # Some builds use an editable list (CBS_DROPDOWN) with history for the server name.
        if ($server.Count -eq 0) { $server = @($controls | Where-Object { $_.ClassName -eq 'ComboBox' -and ($_.Style -band 3) -eq 2 }) }
        if ($server.Count -ne 1) { throw "Expected one server name box, found $($server.Count)." }
        if (-not [RdcmMstsc]::SetText($server[0].Handle, $gateway.Server)) { throw 'The server name could not be set.' }
        Start-Sleep -Milliseconds 300

        $logon = @($controls | Where-Object { $_.ClassName -eq 'ComboBox' -and ($_.Style -band 3) -eq 3 })
        if ($logon.Count -ne 1) { throw "Expected one logon method list, found $($logon.Count)." }
        $items = [RdcmMstsc]::ComboItems($logon[0].Handle)
        $record.logonMethods = $items
        $pattern = @{ NTLM = 'NTLM|password'; SmartCard = 'smart card'; Later = 'later' }[$gateway.Logon]
        $index = -1
        for ($item = 0; $item -lt $items.Count; $item++) { if ($index -lt 0 -and $items[$item] -match $pattern) { $index = $item } }
        if ($index -lt 0) { throw "No logon method matches '$pattern' in: $($items -join ' | ')" }
        [void][RdcmMstsc]::Number($logon[0].Handle, $CB_SETCURSEL, $index)
        [void][RdcmMstsc]::Notify($logon[0].Handle, $CBN_SELCHANGE)
        Start-Sleep -Milliseconds 500

        $controls = @([RdcmMstsc]::Controls($dialog))
        Set-Check (Find-Button $controls '^Bypass') $gateway.Bypass
        $same = Find-Button $controls 'credentials for the remote computer'
        if ($same.Enabled) { Set-Check $same $gateway.SameCredentials }
        elseif ($gateway.SameCredentials) { $record.notes += 'The same-credentials box was disabled for this logon method.' }
        if ($gateway.ThenMode) { Set-Mode $radios $gateway.ThenMode }
    }

    $controls = @([RdcmMstsc]::Controls($dialog))
    $record.dialogAfter = Get-ControlDump $controls
    $logonAfter = @($controls | Where-Object { $_.ClassName -eq 'ComboBox' -and ($_.Style -band 3) -eq 3 })
    if ($logonAfter.Count -eq 1) {
        $record.logonSelected = [RdcmMstsc]::Number($logonAfter[0].Handle, $CB_GETCURSEL, 0)
        $record.logonSelectedText = $logonAfter[0].Text
    }
    Save-WindowImage $dialog (Join-Path $OutputDirectory "$name-dialog.png")

    [void][RdcmMstsc]::Notify((Find-Button $controls '^OK$').Handle, $BN_CLICKED)
    try {
        [void](Wait-For { -not [RdcmMstsc]::Exists($dialog) } 10 'the RD Gateway dialog to close')
    } catch {
        $others = [RdcmMstsc]::TopWindows($process.Id) | Where-Object { $_ -ne $main -and $_ -ne $dialog }
        $messages = @($others | ForEach-Object { @([RdcmMstsc]::Controls($_)) | Where-Object ClassName -eq 'Static' | ForEach-Object Text })
        throw "The RD Gateway dialog didn't close after OK. Other mstsc windows: $($messages -join ' | ')"
    }
    Select-Tab $tab 0
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$work = Join-Path $env:RUNNER_TEMP 'rdcm-mstsc-seeds'
New-Item -ItemType Directory -Force -Path $work | Out-Null
$mstsc = Join-Path $env:SystemRoot 'System32\mstsc.exe'
$utf16 = [System.Text.UnicodeEncoding]::new($false, $true)
$summary = [ordered]@{
    os = [Environment]::OSVersion.VersionString
    image = "$env:ImageOS $env:ImageVersion"
    mstscVersion = (Get-Item -LiteralPath $mstsc).VersionInfo.FileVersion
    mstscaxVersion = (Get-Item -LiteralPath (Join-Path $env:SystemRoot 'System32\mstscax.dll')).VersionInfo.FileVersion
    scenarios = @()
}
$failed = $false

foreach ($scenario in $scenarios) {
    $name = $scenario.Name
    $record = @{ name = $name; requested = $scenario.Gateway; saved = $false; notes = @() }
    $seed = Join-Path $work "mstsc-$name.rdp"
    [System.IO.File]::WriteAllText($seed, "full address:s:$fictionalAddress`r`nusername:s:$fictionalUser`r`n", $utf16)
    $seedBytes = [System.IO.File]::ReadAllBytes($seed)
    $process = Start-Process -FilePath $mstsc -ArgumentList '/edit', "`"$seed`"" -PassThru
    try {
        $main = Wait-For {
            [RdcmMstsc]::TopWindows($process.Id) | Where-Object { [RdcmMstsc]::ClassOf($_) -eq '#32770' } | Select-Object -First 1
        } 30 'the Remote Desktop Connection window'
        Start-Sleep -Seconds 1
        $record.mainTitle = [RdcmMstsc]::Text($main)
        $tab = @([RdcmMstsc]::Controls($main)) | Where-Object { $_.ClassName -eq 'SysTabControl32' } | Select-Object -First 1
        if (-not $tab -or -not $tab.Visible) {
            # The dialog opened without its options; Show Options expands it.
            [void][RdcmMstsc]::Notify((Find-Button @([RdcmMstsc]::Controls($main)) '^Show Options').Handle, $BN_CLICKED)
            $tab = Wait-For {
                @([RdcmMstsc]::Controls($main)) | Where-Object { $_.ClassName -eq 'SysTabControl32' -and $_.Visible } | Select-Object -First 1
            } 10 "mstsc's options"
        }
        if ($scenario.Gateway) { Set-Gateway $process $main $tab $scenario.Gateway $name $record }

        $save = Find-Button (@([RdcmMstsc]::Controls($main)) | Where-Object Visible) '^Save$'
        [void][RdcmMstsc]::Notify($save.Handle, $BN_CLICKED)
        [void](Wait-For {
            # mstsc keeps the file open while it writes; a sharing violation means "not yet".
            try { $bytes = [System.IO.File]::ReadAllBytes($seed) } catch [System.IO.IOException] { return $false }
            $bytes.Length -ne $seedBytes.Length -or [Convert]::ToBase64String($bytes) -ne [Convert]::ToBase64String($seedBytes)
        } 15 'mstsc to save the file')
        Start-Sleep -Seconds 2
        $target = Join-Path $OutputDirectory "mstsc-$name.rdp"
        Copy-Item -LiteralPath $seed -Destination $target -Force
        $record.saved = $true
        $bytes = [System.IO.File]::ReadAllBytes($target)
        $record.bom = '{0:X2}{1:X2}' -f $bytes[0], $bytes[1]
        $text = [System.IO.File]::ReadAllText($target)
        $record.lineCount = @($text -split "`r`n" | Where-Object { $_ }).Count
        $record.gatewayLines = @($text -split "`r`n" | Where-Object {
            $_ -match '^(full address|username|domain|server port|gateway|promptcredentialonce|prompt for credentials|authentication level|kdcproxy|rdgiskdcproxy|loadbalanceinfo|alternate full address|use redirection server name)'
        })
        if ($CommittedDirectory) {
            $committed = Join-Path $CommittedDirectory "mstsc-$name.rdp"
            $record.committed = if (-not (Test-Path -LiteralPath $committed)) { 'not committed' }
                elseif ([Convert]::ToBase64String([System.IO.File]::ReadAllBytes($committed)) -eq [Convert]::ToBase64String($bytes)) { 'identical' }
                else { 'differs' }
        }
        Write-Host "SAVED mstsc-$name.rdp ($($bytes.Length) bytes, BOM $($record.bom)): $($record.gatewayLines -join '; ')"
        if ($record.committed) { Write-Host "  committed fixture: $($record.committed)" }
        if ($record.committed -eq 'differs') {
            Write-Host "::warning::mstsc-$name.rdp differs from the committed fixture; mstsc's output may have changed with the runner image."
        }
    } catch {
        $failed = $true
        $record.error = $_.Exception.Message
        Write-Host "FAILED $name : $($_.Exception.Message)"
        try { $record.windows = @([RdcmMstsc]::TopWindows($process.Id) | ForEach-Object { [RdcmMstsc]::Text($_) }) } catch { }
    } finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
        $process.WaitForExit(10000) | Out-Null
    }
    $summary.scenarios += $record
}

$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'summary.json') -Encoding utf8
if ($failed) { exit 1 }
