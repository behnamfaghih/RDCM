#Requires -Version 7.2
<#
.SYNOPSIS
    Reads or sets a display's Windows scale (100 %, 125 %, 150 %, 175 %, ...) and reads it back with GetDpiForMonitor.

.DESCRIPTION
    Uses the display-configuration API (QueryDisplayConfig, DisplayConfigGetDeviceInfo and DisplayConfigSetDeviceInfo with
    the source DPI scale request types that Settings uses; Windows stores the scale relative to the display's recommended
    one). Optionally sets the resolution first (ChangeDisplaySettingsEx, not saved), because Windows only offers larger
    scales on larger resolutions.

    -Monitor picks the display by its position in QueryDisplayConfig's active paths (0 = first). With no -Percent it prints
    every active display with its resolution, recommended, current, minimum and maximum scale, and the effective DPI. With
    -Percent it sets that scale, waits until GetDpiForMonitor reports it (bounded) and prints the result. Exit 0 on
    success, 1 when Windows refuses or never reports the scale, 2 for bad arguments.

    Changing the scale of the owner's PC is allowed only under decision D3 (idle owner, restored in finally and verified);
    that caller is responsible for the restore. On a hosted runner the VM is discarded.
#>
[CmdletBinding(DefaultParameterSetName = 'List')]
param(
    [Parameter(ParameterSetName = 'Set', Mandatory)][ValidateSet(100, 125, 150, 175, 200, 225, 250)][int]$Percent,
    [Parameter(ParameterSetName = 'Set')][int]$Monitor = 0,
    [Parameter(ParameterSetName = 'Set')][ValidateRange(0, 7680)][int]$Width = 0,
    [Parameter(ParameterSetName = 'Set')][ValidateRange(0, 4320)][int]$Height = 0,
    [ValidateRange(1, 60)][int]$TimeoutSeconds = 20
)
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public sealed class RdcmDisplay
{
    public int Index;
    public string Device;
    public int Width;
    public int Height;
    public int Recommended;
    public int Current;
    public int Minimum;
    public int Maximum;
    public int EffectiveDpi;
}

public static class RdcmDisplayScale
{
    private static readonly int[] Scales = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };
    private const int GetDpiScale = -3, SetDpiScale = -4, GetSourceName = 1;
    private const uint OnlyActivePaths = 2;

    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSource { public Luid Adapter; public uint Id; public uint ModeIndex; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTarget
    {
        public Luid Adapter; public uint Id; public uint ModeIndex; public uint Technology; public uint Rotation; public uint Scaling;
        public uint RefreshNumerator; public uint RefreshDenominator; public uint ScanLineOrdering; public int Available; public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)] private struct PathInfo { public PathSource Source; public PathTarget Target; public uint Flags; }

    [StructLayout(LayoutKind.Explicit, Size = 64)] private struct ModeInfo { [FieldOffset(0)] public uint InfoType; }

    [StructLayout(LayoutKind.Sequential)] private struct Header { public int Type; public int Size; public Luid Adapter; public uint Id; }

    [StructLayout(LayoutKind.Sequential)] private struct ScaleGet { public Header Header; public int Minimum; public int Current; public int Maximum; }

    [StructLayout(LayoutKind.Sequential)] private struct ScaleSet { public Header Header; public int Relative; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName { public Header Header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra; public int Fields;
        public int PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels; public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PathInfo[] paths,
        ref uint modeCount, [Out] ModeInfo[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref ScaleGet request);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceName request);
    [DllImport("user32.dll")] private static extern int DisplayConfigSetDeviceInfo(ref ScaleSet request);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode devMode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsEx(string device, ref DevMode devMode,
        IntPtr window, uint flags, IntPtr parameter);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    private static PathInfo[] Paths()
    {
        uint pathCount, modeCount;
        Check(GetDisplayConfigBufferSizes(OnlyActivePaths, out pathCount, out modeCount), "GetDisplayConfigBufferSizes");
        var paths = new PathInfo[pathCount];
        var modes = new ModeInfo[modeCount];
        Check(QueryDisplayConfig(OnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero), "QueryDisplayConfig");
        Array.Resize(ref paths, (int)pathCount);
        return paths;
    }

    public static List<RdcmDisplay> List()
    {
        var result = new List<RdcmDisplay>();
        var paths = Paths();
        for (var index = 0; index < paths.Length; index++)
        {
            var source = paths[index].Source;
            var scale = new ScaleGet { Header = Of(GetDpiScale, Marshal.SizeOf(typeof(ScaleGet)), source) };
            Check(DisplayConfigGetDeviceInfo(ref scale), "DisplayConfigGetDeviceInfo (scale)");
            var name = new SourceName { Header = Of(GetSourceName, Marshal.SizeOf(typeof(SourceName)), source) };
            Check(DisplayConfigGetDeviceInfo(ref name), "DisplayConfigGetDeviceInfo (name)");
            var recommended = Math.Abs(scale.Minimum);
            var mode = new DevMode { Size = (short)Marshal.SizeOf(typeof(DevMode)) };
            EnumDisplaySettings(name.Device, -1, ref mode);
            result.Add(new RdcmDisplay
            {
                Index = index, Device = name.Device, Width = mode.PelsWidth, Height = mode.PelsHeight,
                Recommended = At(recommended), Current = At(recommended + scale.Current),
                Minimum = At(recommended + scale.Minimum), Maximum = At(recommended + scale.Maximum),
                EffectiveDpi = EffectiveDpi(mode.PositionX + 1, mode.PositionY + 1)
            });
        }
        return result;
    }

    public static void SetResolution(string device, int width, int height)
    {
        var mode = new DevMode { Size = (short)Marshal.SizeOf(typeof(DevMode)) };
        if (!EnumDisplaySettings(device, -1, ref mode)) throw new InvalidOperationException("EnumDisplaySettings failed for " + device);
        mode.PelsWidth = width;
        mode.PelsHeight = height;
        mode.Fields = 0x80000 | 0x100000; // DM_PELSWIDTH | DM_PELSHEIGHT
        var status = ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, 0, IntPtr.Zero);
        if (status != 0) throw new InvalidOperationException("ChangeDisplaySettingsEx " + width + "x" + height + " returned " + status);
    }

    public static void SetScale(int index, int percent)
    {
        var paths = Paths();
        if (index < 0 || index >= paths.Length) throw new ArgumentOutOfRangeException("index", "No active display " + index);
        var source = paths[index].Source;
        var scale = new ScaleGet { Header = Of(GetDpiScale, Marshal.SizeOf(typeof(ScaleGet)), source) };
        Check(DisplayConfigGetDeviceInfo(ref scale), "DisplayConfigGetDeviceInfo (scale)");
        var target = Array.IndexOf(Scales, percent);
        var relative = target - Math.Abs(scale.Minimum);
        if (target < 0 || relative < scale.Minimum || relative > scale.Maximum)
            throw new InvalidOperationException(percent + " % is outside what Windows offers for this display (" +
                At(Math.Abs(scale.Minimum) + scale.Minimum) + " to " + At(Math.Abs(scale.Minimum) + scale.Maximum) + " %)");
        var request = new ScaleSet { Header = Of(SetDpiScale, Marshal.SizeOf(typeof(ScaleSet)), source), Relative = relative };
        Check(DisplayConfigSetDeviceInfo(ref request), "DisplayConfigSetDeviceInfo (scale)");
    }

    public static int EffectiveDpi(int x, int y)
    {
        var previous = SetThreadDpiAwarenessContext(new IntPtr(-4)); // per-monitor v2, so the real value comes back
        try
        {
            uint dpiX, dpiY;
            var monitor = MonitorFromPoint(new Point { X = x, Y = y }, 2);
            return GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) == 0 ? (int)dpiX : -1;
        }
        finally { SetThreadDpiAwarenessContext(previous); }
    }

    private static int At(int index) { return index >= 0 && index < Scales.Length ? Scales[index] : -1; }
    private static Header Of(int type, int size, PathSource source) { return new Header { Type = type, Size = size, Adapter = source.Adapter, Id = source.Id }; }
    private static void Check(int status, string call) { if (status != 0) throw new InvalidOperationException(call + " returned " + status); }
}
'@

function Show-Displays {
    [RdcmDisplayScale]::List() | ForEach-Object {
        '{0}: {1} {2}x{3}, scale {4} % (recommended {5}, range {6} to {7}), effective dpi {8}' -f $_.Index, $_.Device, $_.Width,
            $_.Height, $_.Current, $_.Recommended, $_.Minimum, $_.Maximum, $_.EffectiveDpi
    }
}

if ($PSCmdlet.ParameterSetName -eq 'List') {
    Show-Displays
    exit 0
}

try {
    $display = [RdcmDisplayScale]::List() | Where-Object Index -eq $Monitor
    if (-not $display) { Write-Host "No active display $Monitor."; exit 2 }
    if ($Width -gt 0 -and $Height -gt 0 -and ($display.Width -ne $Width -or $display.Height -ne $Height)) {
        [RdcmDisplayScale]::SetResolution($display.Device, $Width, $Height)
        Start-Sleep -Seconds 2
    }
    [RdcmDisplayScale]::SetScale($Monitor, $Percent)
    $expected = [int][Math]::Round(96 * $Percent / 100)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 500
        $now = [RdcmDisplayScale]::List() | Where-Object Index -eq $Monitor
    } until (($now.Current -eq $Percent -and $now.EffectiveDpi -eq $expected) -or (Get-Date) -gt $deadline)
    Show-Displays
    if ($now.Current -ne $Percent -or $now.EffectiveDpi -ne $expected) {
        Write-Host "SCALE_NOT_APPLIED: asked $Percent % (dpi $expected); Windows reports $($now.Current) % and dpi $($now.EffectiveDpi)."
        exit 1
    }
    Write-Host "SCALE_APPLIED: display $Monitor at $Percent % (dpi $expected), $($now.Width)x$($now.Height)."
    exit 0
}
catch {
    Write-Host "SCALE_ERROR: $($_.Exception.Message)"
    Show-Displays
    exit 1
}
