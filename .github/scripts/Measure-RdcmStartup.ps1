<#
.SYNOPSIS
Measures how long RDPlex takes to start and how much memory it uses, for the numbers in docs/FAQ.md (O15).

.DESCRIPTION
Starts RDPlex.exe --demo several times: eight fictional connections in a temporary folder, no remote session and none of the
user's own data. The time runs from the moment Windows created the process until its main window is on screen and answers a
message. Memory is read after the window has been left alone for a while. The first start is reported apart from the others,
because Windows then has less of the program and of .NET in its cache. Closes only the processes it started.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Executable,
    [ValidateRange(3, 50)] [int] $Starts = 11,
    [ValidateRange(1, 120)] [int] $SettleSeconds = 10
)
$ErrorActionPreference = 'Stop'
$Executable = (Resolve-Path -LiteralPath $Executable).Path
Add-Type -Namespace RDPlex -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
[DllImport("user32.dll")] public static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint milliseconds, out IntPtr result);
'@

function Get-Median([double[]] $Values) {
    $sorted = @($Values | Sort-Object)
    $middle = [Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { $sorted[$middle] } else { ($sorted[$middle - 1] + $sorted[$middle]) / 2 }
}

$runs = foreach ($number in 1..$Starts) {
    $process = Start-Process -FilePath $Executable -ArgumentList '--demo' -PassThru
    try {
        $deadline = [DateTime]::Now.AddSeconds(60)
        $ready = $null
        while (-not $ready) {
            if ($process.HasExited -or [DateTime]::Now -gt $deadline) { throw "Start $number showed no window." }
            $process.Refresh()
            $window = $process.MainWindowHandle
            $answer = [IntPtr]::Zero
            if ($window -ne [IntPtr]::Zero -and [RDPlex.Native]::IsWindowVisible($window) -and
                [RDPlex.Native]::SendMessageTimeoutW($window, 0, [IntPtr]::Zero, [IntPtr]::Zero, 2, 30000, [ref] $answer) -ne [IntPtr]::Zero) {
                $ready = [DateTime]::Now
            }
            else { Start-Sleep -Milliseconds 5 }
        }
        $seconds = ($ready - $process.StartTime).TotalSeconds
        Start-Sleep -Seconds $SettleSeconds
        $counters = Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "IDProcess = $($process.Id)"
        [pscustomobject]@{
            Start = $number; Seconds = [Math]::Round($seconds, 2)
            PrivateWorkingSetMB = [Math]::Round($counters.WorkingSetPrivate / 1MB, 1); WorkingSetMB = [Math]::Round($counters.WorkingSet / 1MB, 1)
        }
    }
    finally {
        if (-not $process.HasExited) {
            $null = $process.CloseMainWindow()
            if (-not $process.WaitForExit(15000)) { $process.Kill(); $process.WaitForExit() }
        }
    }
    Start-Sleep -Seconds 1
}

$later = @($runs | Select-Object -Skip 1)
$processor = Get-CimInstance Win32_Processor | Select-Object -First 1
$system = Get-CimInstance Win32_OperatingSystem
[pscustomobject]@{
    Version = (Get-Item -LiteralPath $Executable).VersionInfo.ProductVersion
    Processor = $processor.Name.Trim()
    MemoryGB = [Math]::Round($system.TotalVisibleMemorySize / 1MB)
    Windows = "$($system.Caption) $($system.Version)"
    FirstStartSeconds = $runs[0].Seconds
    LaterStarts = $later.Count
    LaterMedianSeconds = [Math]::Round((Get-Median $later.Seconds), 2)
    LaterRangeSeconds = "$(($later.Seconds | Measure-Object -Minimum).Minimum) to $(($later.Seconds | Measure-Object -Maximum).Maximum)"
    PrivateWorkingSetMedianMB = [Math]::Round((Get-Median $runs.PrivateWorkingSetMB))
    WorkingSetMedianMB = [Math]::Round((Get-Median $runs.WorkingSetMB))
    SettleSeconds = $SettleSeconds
    Runs = $runs
} | ConvertTo-Json -Depth 4
