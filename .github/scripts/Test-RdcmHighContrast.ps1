#Requires -Version 7.2
<#
.SYNOPSIS
    Genuine Windows High Contrast check for RDCM, for a disposable GitHub-hosted runner only.

.DESCRIPTION
    1. Refuses to run unless GITHUB_ACTIONS=true, RUNNER_ENVIRONMENT=github-hosted and -ConfirmDisposableRunner.
    2. Captures the initial HIGHCONTRAST flags and scheme (SPI_GETHIGHCONTRAST) and seven system colours.
    3. Builds a small WPF probe (generated in a new unique RUNNER_TEMP folder; ProjectReference to the checkout's src\RDPlex\RDPlex.csproj; no packages).
    4. Points the user's LastHighContrastTheme at the scheme's own theme file (hcwhite.theme for High Contrast White;
       Windows ignores the scheme name passed to SPI_SETHIGHCONTRAST and applies that theme), turns High Contrast on with
       SPI_SETHIGHCONTRAST + SPIF_SENDCHANGE and waits, bounded, until Windows reports it on with changed, stable system
       colours. Otherwise HC_UNAVAILABLE. It then requires SPI_GETHIGHCONTRAST to name the requested scheme before RDCM starts;
       if it doesn't, it opens the theme file once and waits again. Otherwise HC_SCHEME_MISMATCH.
    5. Runs the probe. Before any RDCM window exists it requires SystemParameters.HighContrast = true and WPF's
       SystemColors = GetSysColor = the colours read here. It then opens the real RDCM main window (DemoWorkspace:
       fictional profiles in a new temp folder), checks every ThemeManager role, checks named surfaces (ProfileSidebar,
       StatusText) and a probe-owned resource fill in rendered pixels, and signals this script to turn High Contrast
       off and on again while RDCM runs.
    5a. With High Contrast back on, runs RDCM.Tests --high-contrast-dialogs (built in step 3 into RUNNER_TEMP): the existing
       S13 dialog template and S14 UI Automation audit of every production dialog under the live palette. Not Narrator.
    5b. With RDCM_HC_SCREENSHOTS set, the probe saves the main window and the dialog audit saves every production dialog
       and a failed tab's recovery panel as PNG files under screens/ (rendered from WPF, so no other window is captured).
    5c. Then RDPlex.Tests --surfaces saves a picture of every window, page and dialog at 100% and 175% under surfaces/,
       of RDPlex's own windows with fictional data only.
    6. Restores the captured flags and scheme in `finally`, and the LastHighContrastTheme value, and verifies mode, flags
       (settable bits), scheme and the seven system colours (bounded). One narrow, logged exception for the inactive scheme
       name: see Get-RestoreCheck.
    Exit 0 only when the probe and dialog checks passed, both live toggles were sent and the restore verified.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RepoRoot,
    [Parameter(Mandatory)][string]$LogRoot,
    [string]$Scheme = 'High Contrast Black',
    [ValidateRange(10, 120)][int]$StepTimeoutSeconds = 45,
    [switch]$ConfirmDisposableRunner
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script changes the session High Contrast setting. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
}

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

public sealed class RdcmHcState
{
    public uint Flags;
    public string Scheme;
    public bool On { get { return (Flags & 1u) != 0; } } // HCF_HIGHCONTRASTON
}

public static class RdcmHcNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct HIGHCONTRASTW { public uint cbSize; public uint dwFlags; public IntPtr lpszDefaultScheme; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, ref HIGHCONTRASTW value, uint winIni);

    [DllImport("user32.dll")]
    public static extern uint GetSysColor(int index);

    private const uint SPI_GETHIGHCONTRAST = 0x0042;
    private const uint SPI_SETHIGHCONTRAST = 0x0043;
    private const uint SPIF_SENDCHANGE = 0x0002; // broadcast only; SPIF_UPDATEINIFILE deliberately not used
    private const int SchemeChars = 256;          // MAX_SCHEME_NAME_SIZE is 128

    public static RdcmHcState Get()
    {
        IntPtr buffer = Marshal.AllocHGlobal(SchemeChars * 2);
        try
        {
            Marshal.WriteInt16(buffer, 0, 0);
            var hc = new HIGHCONTRASTW { cbSize = (uint)Marshal.SizeOf(typeof(HIGHCONTRASTW)), lpszDefaultScheme = buffer };
            if (!SystemParametersInfoW(SPI_GETHIGHCONTRAST, hc.cbSize, ref hc, 0)) throw new Win32Exception();
            return new RdcmHcState
            {
                Flags = hc.dwFlags,
                Scheme = hc.lpszDefaultScheme == IntPtr.Zero ? null : Marshal.PtrToStringUni(hc.lpszDefaultScheme)
            };
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static void Set(uint flags, string scheme)
    {
        // An empty string is passed as a real empty name, so a restore can clear a scheme this run selected.
        IntPtr text = scheme == null ? IntPtr.Zero : Marshal.StringToHGlobalUni(scheme);
        try
        {
            var hc = new HIGHCONTRASTW { cbSize = (uint)Marshal.SizeOf(typeof(HIGHCONTRASTW)), dwFlags = flags, lpszDefaultScheme = text };
            if (!SystemParametersInfoW(SPI_SETHIGHCONTRAST, hc.cbSize, ref hc, SPIF_SENDCHANGE)) throw new Win32Exception();
        }
        finally { if (text != IntPtr.Zero) Marshal.FreeHGlobal(text); }
    }
}
'@

# Names must match the probe's Roles table.
$ColourIndex = [ordered]@{ Window = 5; WindowText = 8; BtnFace = 15; Highlight = 13; HighlightText = 14; HotLight = 26; GrayText = 17 }

function Get-SysColours {
    ($ColourIndex.GetEnumerator() | ForEach-Object {
        $c = [RdcmHcNative]::GetSysColor($_.Value)
        '{0}={1:X2}{2:X2}{3:X2}' -f $_.Key, ($c -band 0xFF), (($c -shr 8) -band 0xFF), (($c -shr 16) -band 0xFF)
    }) -join ';'
}

function Wait-Until([scriptblock]$Condition, [int]$Seconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
        if (& $Condition) { return $true }
        Start-Sleep -Milliseconds 250
    }
    return [bool](& $Condition)
}

function Format-State([RdcmHcState]$State) { @{ flags = ('0x{0:X}' -f $State.Flags); on = $State.On; scheme = $State.Scheme } }

# Restore comparison. Every caller-settable bit must match exactly: ON 0x1, HOTKEYACTIVE 0x4, CONFIRMHOTKEY 0x8,
# HOTKEYSOUND 0x10, INDICATOR 0x20. Only these are excluded, each reported raw in summary.json:
#   HCF_AVAILABLE 0x2 and HCF_HOTKEYAVAILABLE 0x40: read-only status bits that Windows reports, not caller state;
#   HCF_OPTION_NOTHEMECHANGE 0x1000: a set-time option, not stored state, so Get need not echo it.
$IgnoredRestoreFlags = [uint32]0x1042
# Scheme: exact (case-insensitive) compare, with one narrow exception. Hosted run 49462131320 (win22 20348) started
# with High Contrast off and an empty scheme. After SPI_SETHIGHCONTRAST with an empty name, Windows still reported this
# run's requested scheme as the inactive last-scheme field, while mode, flags and all seven colours were restored.
# That one case is logged as an informational residual and never reported as a restored scheme. It applies only when
# all of these hold: initially off, initial scheme empty, mode now off, and the reported name equals -Scheme.
# Any other scheme difference, including a different name, fails. Flags and colours are always compared exactly.
function Get-RestoreCheck {
    $now = [RdcmHcNative]::Get()
    $differences = [Collections.Generic.List[string]]::new()
    $residual = $null
    $want = [uint32]($initial.Flags - ($initial.Flags -band $IgnoredRestoreFlags))
    $have = [uint32]($now.Flags - ($now.Flags -band $IgnoredRestoreFlags))
    if ($want -ne $have) { $differences.Add(('flags 0x{0:X} (compared 0x{1:X}) expected 0x{2:X} (compared 0x{3:X})' -f $now.Flags, $have, $initial.Flags, $want)) }
    if ($now.On -ne $initial.On) { $differences.Add("mode on=$($now.On) expected on=$($initial.On)") }
    $initialScheme = [string]$initial.Scheme
    $nowScheme = [string]$now.Scheme
    if (-not [string]::Equals($nowScheme, $initialScheme, [StringComparison]::OrdinalIgnoreCase)) {
        if (-not $initial.On -and $initialScheme -eq '' -and -not $now.On -and
            [string]::Equals($nowScheme, $Scheme, [StringComparison]::OrdinalIgnoreCase)) {
            $residual = "inactive last-scheme field reports '$nowScheme' (this run's requested scheme); initial value was empty " +
                'and was NOT restored. High Contrast mode is off. Informational only; no registry or setting was changed to clear it.'
        }
        else { $differences.Add("scheme '$nowScheme' expected '$initialScheme'") }
    }
    $colours = Get-SysColours
    if ($colours -ne $baseline) { $differences.Add("colours $colours expected $baseline") }
    [pscustomobject]@{ Differences = $differences; Residual = $residual }
}

New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$steps = [Collections.Generic.List[string]]::new()
function Step([string]$Text) { $steps.Add($Text); Write-Host $Text }

$summary = [ordered]@{
    started         = (Get-Date).ToUniversalTime().ToString('o')
    commit          = $env:GITHUB_SHA
    imageOS         = $env:ImageOS
    imageVersion    = $env:ImageVersion
    osVersion       = [Environment]::OSVersion.VersionString
    sessionId       = (Get-Process -Id $PID).SessionId
    userInteractive = [Environment]::UserInteractive
    requestedScheme = $Scheme
    stepTimeoutSec  = $StepTimeoutSeconds
}

$initial = [RdcmHcNative]::Get()
$baseline = Get-SysColours
$summary.initial = (Format-State $initial) + @{ colours = $baseline }
Step "Initial: flags 0x$('{0:X}' -f $initial.Flags), scheme '$($initial.Scheme)', colours $baseline"

# The theme file Windows applies when High Contrast turns on (it ignores the scheme name SPI_SETHIGHCONTRAST passes).
$themeFiles = @{
    'High Contrast Black' = 'hcblack.theme'; 'High Contrast White' = 'hcwhite.theme'
    'High Contrast #1' = 'hc1.theme'; 'High Contrast #2' = 'hc2.theme'
}
$themesKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes'
$themePath = if ($themeFiles.Contains($Scheme)) { Join-Path $env:WINDIR "Resources\Ease of Access Themes\$($themeFiles[$Scheme])" }
$initialTheme = (Get-ItemProperty -LiteralPath $themesKey -Name LastHighContrastTheme -ErrorAction SilentlyContinue).LastHighContrastTheme
$summary.themeFile = $themePath
$summary.initialLastHighContrastTheme = $initialTheme
$themeChanged = $false
$screens = Join-Path $LogRoot 'screens'

$exitCode = 1
$changed = $false
$probe = $null
$offSent = $false
$onSent = $false
$dialogs = $null
try {
    if ($summary.sessionId -eq 0 -or -not $summary.userInteractive) {
        throw 'HC_UNAVAILABLE: the step is not running in an interactive desktop session.'
    }
    if ($initial.On) {
        throw 'PRECONDITION: High Contrast was already on, so the change could not be attributed to this run.'
    }

    # Build before changing anything, with the runner's normal theme.
    # A fresh, uniquely named directory per run; nothing is deleted. The hosted runner discards RUNNER_TEMP.
    $probeDir = Join-Path $env:RUNNER_TEMP ('rdcm-hc-probe-' + [guid]::NewGuid().ToString('N'))
    if (Test-Path -LiteralPath $probeDir) { throw "BUILD: probe directory already exists: $probeDir" }
    New-Item -ItemType Directory -Path $probeDir | Out-Null
    $summary.probeDirectory = $probeDir
    $rdcmProject = [Security.SecurityElement]::Escape((Join-Path $repo 'src\RDPlex\RDPlex.csproj'))
    Set-Content -LiteralPath (Join-Path $probeDir 'RdcmHcProbe.csproj') -Encoding utf8 -Value @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <UseWindowsForms>true</UseWindowsForms>
    <AssemblyName>RdcmHcProbe</AssemblyName>
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <ValidateExecutableReferencesMatchSelfContained>false</ValidateExecutableReferencesMatchSelfContained>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$rdcmProject" />
  </ItemGroup>
</Project>
"@
    Set-Content -LiteralPath (Join-Path $probeDir 'Program.cs') -Encoding utf8 -Value @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class Program
{
    private static readonly object Gate = new object();
    private static readonly List<string> Passed = new List<string>();
    private static readonly List<string> Failed = new List<string>();
    private static bool _finished;
    private static string _resultPath;
    private static string _signals;
    private static TimeSpan _step;

    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);

    // Same names and indices as the script's $ColourIndex.
    private static readonly (string Name, int Index, Func<Color> Wpf)[] Roles =
    {
        ("Window", 5, () => SystemColors.WindowColor),
        ("WindowText", 8, () => SystemColors.WindowTextColor),
        ("BtnFace", 15, () => SystemColors.ControlColor),
        ("Highlight", 13, () => SystemColors.HighlightColor),
        ("HighlightText", 14, () => SystemColors.HighlightTextColor),
        ("HotLight", 26, () => SystemColors.HotTrackColor),
        ("GrayText", 17, () => SystemColors.GrayTextColor),
    };

    [STAThread]
    private static int Main(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < args.Length; i += 2) options[args[i]] = args[i + 1];
        _resultPath = options["--result"];
        _signals = options["--signals"];
        _step = TimeSpan.FromSeconds(int.Parse(options["--step-timeout"], CultureInfo.InvariantCulture));
        var expected = options["--expect"].Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);

        // Bound independent of the UI thread: a modal dialog or hang cannot outlive the run.
        using var watchdog = new Timer(_ =>
        {
            Fail("WATCHDOG: probe exceeded its time limit");
            Environment.Exit(Finish(4));
        }, null, _step * 4 + TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);

        try { Run(expected); }
        catch (Exception exception) { Fail($"EXCEPTION {exception.GetType().Name}: {exception.Message}"); }
        return Finish(Failed.Count == 0 && Passed.Count > 0 ? 0 : 1);
    }

    private static void Run(Dictionary<string, string> expected)
    {
        var app = new global::RDCM.App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Gate: the scheme Windows reports must be what this WPF process sees before any RDCM window exists.
        if (!WaitUntil(() => SystemParameters.HighContrast && SystemColoursMatch(expected)))
        {
            Fail($"GATE HC_NOT_ACTIVE_IN_WPF_PROCESS: SystemParameters.HighContrast={SystemParameters.HighContrast}; {Describe(expected)}");
            return;
        }
        Pass($"gate: SystemParameters.HighContrast=True; WPF SystemColors = GetSysColor = runner scheme ({Describe(expected)})");

        using var demo = global::RDCM.DemoWorkspace.Create();
        var window = demo.OpenWindow();
        try
        {
            window.Show();
            if (!WaitUntil(() => window.IsLoaded && window.Content is FrameworkElement { ActualWidth: > 0 }))
            {
                Fail("main window did not load");
                return;
            }
            Pump(DispatcherPriority.ContextIdle);

            Expect(HighContrastMismatches(app), "startup: every ThemeManager role is a live Windows system colour");
            foreach (var appearance in new[] { "Light", "Dark", "System" })
            {
                global::RDCM.ThemeManager.Apply(appearance);
                Expect(HighContrastMismatches(app), $"appearance {appearance}: High Contrast overrides the app theme");
            }
            CheckSurfaces(window, "startup");
            if (Environment.GetEnvironmentVariable("RDCM_HC_SCREENSHOTS") is { Length: > 0 } shots)
            {
                Directory.CreateDirectory(shots);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(Snapshot((FrameworkElement)window.Content)));
                using (var file = File.Create(Path.Combine(shots, "main-window.png"))) encoder.Save(file);
                Pass("screenshot: main-window.png (environment badges included)");
            }

            // Live change while RDCM runs: MainWindow's SystemParameters.StaticPropertyChanged path.
            Signal("ready-for-off");
            string fixedPalette = null;
            if (WaitUntil(() => !SystemParameters.HighContrast && MatchesFixedPalette(app, out fixedPalette)))
                Pass($"live off: RDPlex switched to its {fixedPalette} palette without restart");
            else
            {
                Fail($"LIVE_OFF: HighContrast={SystemParameters.HighContrast}; resources match neither the Light nor the Dark palette");
                return;
            }

            Signal("ready-for-on");
            if (WaitUntil(() => SystemParameters.HighContrast && SystemColoursMatch(expected) && HighContrastMismatches(app).Count == 0))
                Pass("live on: RDPlex returned to live Windows system colours without restart");
            else
            {
                var detail = HighContrastMismatches(app);
                detail.Add($"HighContrast={SystemParameters.HighContrast}; {Describe(expected)}");
                Fail("LIVE_ON: " + string.Join(" | ", detail));
                return;
            }
            CheckSurfaces(window, "after live re-entry");
        }
        finally
        {
            window.Close();
            Pump(DispatcherPriority.Background);
        }
    }

    private static List<string> HighContrastMismatches(Application app)
    {
        var live = Roles.ToDictionary(r => r.Name, r => Os(r.Index));
        var liveSet = live.Values.Select(Rgb).ToHashSet();
        var problems = new List<string>();
        foreach (var (key, wanted) in global::RDCM.ThemeManager.GetPalette("HighContrast"))
        {
            var actual = (app.Resources[key] as SolidColorBrush)?.Color;
            if (actual is not Color colour || Rgb(colour) != Rgb(wanted))
                problems.Add($"{key}={(actual is Color a ? Hex(a) : "missing")} expected {Hex(wanted)}");
            else if (!liveSet.Contains(Rgb(colour)))
                problems.Add($"{key}={Hex(colour)} is not a live Windows system colour");
        }
        // Anchor core roles to specific Windows colours, so a stale or substituted palette cannot pass.
        foreach (var (key, role) in new[] { ("WindowBackground", "Window"), ("PrimaryText", "WindowText"),
                     ("ControlBackground", "BtnFace"), ("SelectedBackground", "Highlight"),
                     ("SelectedText", "HighlightText"), ("DisabledText", "GrayText") })
        {
            if ((app.Resources[key] as SolidColorBrush)?.Color is not Color c || Rgb(c) != Rgb(live[role]))
                problems.Add($"{key} is not Windows {role} {Hex(live[role])}");
        }
        return problems;
    }

    private static bool MatchesFixedPalette(Application app, out string name)
    {
        foreach (var candidate in new[] { "Dark", "Light" })
        {
            if (global::RDCM.ThemeManager.GetPalette(candidate)
                .All(kv => app.Resources[kv.Key] is SolidColorBrush b && Rgb(b.Color) == Rgb(kv.Value)))
            {
                name = candidate;
                return true;
            }
        }
        name = null;
        return false;
    }

    // Positive evidence only, anchored to named RDCM controls or a fill the probe owns. No whole-window pixel
    // census: anti-aliased pixels can coincide with Light/Dark RGB values without being a leak.
    private static void CheckSurfaces(Window window, string label)
    {
        Pump(DispatcherPriority.ContextIdle);
        uint osWindow = Rgb(Os(5)), osText = Rgb(Os(8));

        // MainWindow.xaml: <Border x:Name="ProfileSidebar" Background="{DynamicResource WindowBackground}">;
        // its first child row has Margin 16,12, so (4,4) is the border's own fill.
        var sidebar = window.FindName("ProfileSidebar") as System.Windows.Controls.Border;
        if (sidebar is null || sidebar.ActualWidth < 8 || sidebar.ActualHeight < 8)
            Fail($"surface {label}: ProfileSidebar not found or not laid out");
        else
        {
            var brush = (sidebar.Background as SolidColorBrush)?.Color;
            var pixel = Pixel(Snapshot(sidebar), 4, 4);
            if (brush is not Color b || Rgb(b) != osWindow || pixel != osWindow)
                Fail($"surface {label}: ProfileSidebar background {(brush is Color sidebarColour ? Hex(sidebarColour) : "not solid")}, pixel (4,4) {pixel:X6}; expected Windows Window {osWindow:X6}");
            else
                Pass($"surface {label}: ProfileSidebar background and rendered pixel (4,4) = Windows Window {osWindow:X6}");
        }

        // MainWindow.xaml: <TextBlock x:Name="StatusText" Style="{StaticResource CaptionText}"> (SecondaryText).
        var status = window.FindName("StatusText") as System.Windows.Controls.TextBlock;
        var statusColour = (status?.Foreground as SolidColorBrush)?.Color;
        if (statusColour is not Color s || Rgb(s) != osText)
            Fail($"foreground {label}: StatusText {(statusColour is Color statusActual ? Hex(statusActual) : "missing or not solid")}; expected Windows WindowText {osText:X6}");
        else
            Pass($"foreground {label}: StatusText = Windows WindowText {osText:X6}");

        // Probe-owned fill through RDCM's own resource keys: corner is background, solid glyph cores are text.
        var text = new System.Windows.Controls.TextBlock { Text = "HH", FontSize = 40, FontWeight = FontWeights.Bold, Margin = new Thickness(12) };
        text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "PrimaryText");
        var fill = new System.Windows.Controls.Border { Width = 160, Height = 80, Child = text };
        fill.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "WindowBackground");
        fill.Measure(new Size(160, 80));
        fill.Arrange(new Rect(0, 0, 160, 80));
        fill.UpdateLayout();
        var bitmap = new RenderTargetBitmap(160, 80, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(fill);
        var pixels = new byte[160 * 80 * 4];
        bitmap.CopyPixels(pixels, 160 * 4, 0);
        var textPixels = 0;
        for (var i = 0; i < pixels.Length; i += 4)
            if (pixels[i + 3] == 255 && (uint)(pixels[i + 2] << 16 | pixels[i + 1] << 8 | pixels[i]) == osText) textPixels++;
        var corner = Pixel(bitmap, 1, 1);
        if (corner != osWindow || textPixels == 0)
            Fail($"fill {label}: WindowBackground corner {corner:X6} (expected {osWindow:X6}), {textPixels} PrimaryText pixels at WindowText {osText:X6}");
        else
            Pass($"fill {label}: WindowBackground corner = {osWindow:X6}; {textPixels} PrimaryText pixels = WindowText {osText:X6}");
    }

    private static RenderTargetBitmap Snapshot(FrameworkElement element)
    {
        double w = element.ActualWidth, h = element.ActualHeight;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            // Absolute viewbox in the element's own coordinates, so margins and overflow can't shift the pixels.
            context.DrawRectangle(new VisualBrush(element)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, w, h),
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            }, null, new Rect(0, 0, w, h));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static uint Pixel(BitmapSource bitmap, int x, int y)
    {
        var p = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0);
        return (uint)(p[2] << 16 | p[1] << 8 | p[0]);
    }

    private static bool SystemColoursMatch(Dictionary<string, string> expected) =>
        Roles.All(r => expected.TryGetValue(r.Name, out var e) && Hex(r.Wpf()) == e && Hex(Os(r.Index)) == e);

    private static string Describe(Dictionary<string, string> expected) =>
        string.Join(", ", Roles.Select(r =>
            $"{r.Name} expected {(expected.TryGetValue(r.Name, out var e) ? e : "?")} WPF {Hex(r.Wpf())} OS {Hex(Os(r.Index))}"));

    private static void Expect(List<string> problems, string label)
    {
        if (problems.Count == 0) Pass(label);
        else Fail(label + ": " + string.Join(" | ", problems));
    }

    private static bool WaitUntil(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < _step)
        {
            Pump(DispatcherPriority.Background);
            if (condition()) return true;
            Thread.Sleep(25);
        }
        Pump(DispatcherPriority.Background);
        return condition();
    }

    private static void Pump(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void Signal(string name) =>
        File.WriteAllText(Path.Combine(_signals, name), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));

    private static Color Os(int index)
    {
        var v = GetSysColor(index);
        return Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
    }

    private static uint Rgb(Color c) => (uint)(c.R << 16 | c.G << 8 | c.B);
    private static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    private static void Pass(string text) { lock (Gate) Passed.Add(text); Console.WriteLine("PASS " + text); }
    private static void Fail(string text) { lock (Gate) Failed.Add(text); Console.WriteLine("FAIL " + text); }

    private static int Finish(int code)
    {
        lock (Gate)
        {
            if (_finished) return code;
            _finished = true;
            if (Failed.Count > 0 && code == 0) code = 1;
            File.WriteAllText(_resultPath, JsonSerializer.Serialize(
                new { result = code == 0 ? "PASS" : "FAIL", exitCode = code, passed = Passed, failed = Failed },
                new JsonSerializerOptions { WriteIndented = true }));
            return code;
        }
    }
}
'@

    $buildLog = Join-Path $LogRoot 'probe-build.log'
    & dotnet build (Join-Path $probeDir 'RdcmHcProbe.csproj') -c Release --nologo *> $buildLog
    if ($LASTEXITCODE -ne 0) { throw "BUILD: probe build failed ($LASTEXITCODE); see probe-build.log" }
    # RDCM.Tests holds the dialog checks. Build it now, with the runner's normal theme, outside the checkout.
    $testsProject = Join-Path $repo 'tests\RDPlex.Tests\RDPlex.Tests.csproj'
    if (-not (Test-Path -LiteralPath $testsProject)) { throw "BUILD: $testsProject not found" }
    $testsOut = Join-Path $probeDir 'tests'
    & dotnet build $testsProject -c Release --nologo -o $testsOut *> (Join-Path $LogRoot 'tests-build.log')
    if ($LASTEXITCODE -ne 0) { throw "BUILD: RDPlex.Tests build failed ($LASTEXITCODE); see tests-build.log" }
    $testsExe = Join-Path $testsOut 'RDPlex.Tests.exe'
    if (-not (Test-Path -LiteralPath $testsExe)) { throw "BUILD: $testsExe not found" }
    $dirty = git -C $repo status --porcelain --untracked-files=no
    if ($LASTEXITCODE -ne 0) { throw "BUILD: git status failed ($LASTEXITCODE)" }
    if ($dirty) { throw "BUILD: tracked files changed while building the probe: $($dirty -join '; ')" }
    $probeExe = Join-Path $probeDir 'bin\Release\net10.0-windows\RdcmHcProbe.exe'
    Step 'Probe built against the checkout''s src\RDPlex\RDPlex.csproj; tracked files unchanged.'

    # Turn High Contrast on and require Windows to report it with changed, stable colours.
    if ($themePath -and (Test-Path -LiteralPath $themePath)) {
        $themeChanged = $true
        Set-ItemProperty -LiteralPath $themesKey -Name LastHighContrastTheme -Value $themePath
        Step "LastHighContrastTheme set to $themePath (was '$initialTheme')."
    }
    $changed = $true
    [RdcmHcNative]::Set([uint32]($initial.Flags -bor 1), $Scheme)
    $applied = Wait-Until {
        $first = Get-SysColours
        Start-Sleep -Milliseconds 250
        [RdcmHcNative]::Get().On -and $first -eq (Get-SysColours) -and $first -ne $baseline
    } $StepTimeoutSeconds
    $active = [RdcmHcNative]::Get()
    $hcColours = Get-SysColours
    $summary.applied = (Format-State $active) + @{ colours = $hcColours }
    if (-not $applied) {
        throw "HC_UNAVAILABLE: within $StepTimeoutSeconds s Windows did not report High Contrast on with changed, stable colours (flags 0x$('{0:X}' -f $active.Flags), colours $hcColours)."
    }
    if (-not [string]::Equals($active.Scheme, $Scheme, [StringComparison]::OrdinalIgnoreCase) -and $themePath -and
        (Test-Path -LiteralPath $themePath)) {
        # Second and last route: apply the theme file itself, as Settings does, then close the window it opens.
        Step "Windows reports '$($active.Scheme)' after SPI_SETHIGHCONTRAST; applying $themePath."
        Start-Process -FilePath $themePath
        [void](Wait-Until {
            $state = [RdcmHcNative]::Get()
            $state.On -and [string]::Equals($state.Scheme, $Scheme, [StringComparison]::OrdinalIgnoreCase)
        } $StepTimeoutSeconds)
        Start-Sleep -Seconds 3
        Get-Process -Name SystemSettings -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        [void](Wait-Until {
            $first = Get-SysColours
            Start-Sleep -Milliseconds 250
            $first -eq (Get-SysColours) -and $first -ne $baseline
        } $StepTimeoutSeconds)
        $active = [RdcmHcNative]::Get()
        $hcColours = Get-SysColours
        $summary.appliedThroughThemeFile = (Format-State $active) + @{ colours = $hcColours }
    }
    if (-not [string]::Equals($active.Scheme, $Scheme, [StringComparison]::OrdinalIgnoreCase)) {
        throw "HC_SCHEME_MISMATCH: requested '$Scheme'; Windows reports '$($active.Scheme)'."
    }
    Step "OS: High Contrast on, scheme '$($active.Scheme)', colours $hcColours"

    $signals = Join-Path $LogRoot 'signals'
    New-Item -ItemType Directory -Force -Path $signals | Out-Null
    $resultPath = Join-Path $LogRoot 'probe-result.json'
    $start = [Diagnostics.ProcessStartInfo]::new($probeExe)
    foreach ($argument in @('--signals', $signals, '--result', $resultPath, '--step-timeout', "$StepTimeoutSeconds", '--expect', $hcColours)) {
        $start.ArgumentList.Add($argument)
    }
    $start.UseShellExecute = $false
    $start.Environment['RDCM_HC_SCREENSHOTS'] = $screens
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $probe = [Diagnostics.Process]::Start($start)
    $stdout = $probe.StandardOutput.ReadToEndAsync()
    $stderr = $probe.StandardError.ReadToEndAsync()

    $limit = 4 * $StepTimeoutSeconds + 60
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not $probe.HasExited -and $clock.Elapsed.TotalSeconds -lt $limit) {
        if (-not $offSent -and (Test-Path -LiteralPath (Join-Path $signals 'ready-for-off'))) {
            [RdcmHcNative]::Set([uint32]($initial.Flags - ($initial.Flags -band 1)), $Scheme)
            $offSent = $true
            Step "OS: High Contrast turned off while RDPlex ran (flags 0x$('{0:X}' -f [RdcmHcNative]::Get().Flags))"
        }
        elseif ($offSent -and -not $onSent -and (Test-Path -LiteralPath (Join-Path $signals 'ready-for-on'))) {
            [RdcmHcNative]::Set([uint32]($initial.Flags -bor 1), $Scheme)
            $onSent = $true
            Step "OS: High Contrast turned on again while RDPlex ran (flags 0x$('{0:X}' -f [RdcmHcNative]::Get().Flags))"
        }
        Start-Sleep -Milliseconds 200
    }
    if (-not $probe.HasExited) {
        $probe.Kill($true)
        [void]$probe.WaitForExit(10000)
        throw "PROBE_TIMEOUT: no exit within $limit s"
    }
    $probe.WaitForExit()
    Set-Content -LiteralPath (Join-Path $LogRoot 'probe-output.log') -Encoding utf8 -Value ($stdout.Result + $stderr.Result)
    $summary.probeExitCode = $probe.ExitCode
    if (Test-Path -LiteralPath $resultPath) { $summary.probe = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json }
    if ($probe.ExitCode -ne 0 -or -not $offSent -or -not $onSent) {
        throw "PROBE_FAILED: exit $($probe.ExitCode), off sent $offSent, on sent $onSent; see probe-result.json"
    }

    # Production dialogs under the same live scheme, one fresh process per phase: the existing S14 UI Automation audit,
    # then the existing S13 template (not Narrator), then a picture of every window, page and dialog with fictional data.
    # Each phase re-checks the scheme first and keeps its log, even on timeout.
    $dialogFailures = [Collections.Generic.List[string]]::new()
    $summary.dialogs = [ordered]@{}
    foreach ($phase in 'audit', 'template', 'surfaces') {
        if (-not ([RdcmHcNative]::Get().On -and (Get-SysColours) -eq $hcColours)) {
            throw "DIALOGS: High Contrast was not on with the runner scheme before the $phase phase ($(Get-SysColours))."
        }
        $dialogStart = [Diagnostics.ProcessStartInfo]::new($testsExe)
        $arguments = if ($phase -eq 'surfaces') { @('--surfaces', (Join-Path $LogRoot 'surfaces'), '100,175') } else { @('--high-contrast-dialogs', $phase, $hcColours) }
        foreach ($argument in $arguments) { $dialogStart.ArgumentList.Add($argument) }
        $dialogStart.WorkingDirectory = $repo
        if ($phase -eq 'audit') { $dialogStart.Environment['RDCM_HC_SCREENSHOTS'] = $screens }
        $dialogStart.UseShellExecute = $false
        $dialogStart.RedirectStandardOutput = $true
        $dialogStart.RedirectStandardError = $true
        $dialogs = [Diagnostics.Process]::Start($dialogStart)
        $dialogOut = $dialogs.StandardOutput.ReadToEndAsync()
        $dialogErr = $dialogs.StandardError.ReadToEndAsync()
        $dialogLog = Join-Path $LogRoot "dialogs-$phase-output.log"
        $phaseSeconds = if ($phase -eq 'surfaces') { 480 } else { 4 * $StepTimeoutSeconds }
        $finished = $dialogs.WaitForExit($phaseSeconds * 1000)
        if (-not $finished) {
            $dialogs.Kill($true)
            [void]$dialogs.WaitForExit(10000)
        }
        else { $dialogs.WaitForExit() }
        # Keep what the process wrote (PROGRESS, STALL and PASS lines) in every case; its pipes close when it exits.
        try { [void][Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($dialogOut, $dialogErr), 10000) } catch { }
        $out = if ($dialogOut.IsCompleted -and -not $dialogOut.IsFaulted) { $dialogOut.Result } else { "(stdout not drained)`n" }
        $err = if ($dialogErr.IsCompleted -and -not $dialogErr.IsFaulted) { $dialogErr.Result } else { "(stderr not drained)`n" }
        Set-Content -LiteralPath $dialogLog -Encoding utf8 -Value ($out + $err)
        $summary.dialogs[$phase] = [ordered]@{
            exitCode = if ($finished) { $dialogs.ExitCode } else { $null }
            trail    = @(($out -split "`r?`n") | Where-Object { $_ -match '^(PROGRESS|STALL|PASS) ' } | Select-Object -Last 8)
        }
        if (-not $finished) { $dialogFailures.Add("DIALOGS_TIMEOUT ($phase): no exit within $phaseSeconds s; see dialogs-$phase-output.log") }
        elseif ($dialogs.ExitCode -ne 0) { $dialogFailures.Add("DIALOGS_FAILED ($phase): exit $($dialogs.ExitCode); see dialogs-$phase-output.log") }
        else { Step "Dialogs ($phase): passed under the live scheme." }
    }
    if ($dialogFailures.Count -gt 0) { throw ($dialogFailures -join ' | ') }
    $exitCode = 0
}
catch {
    $summary.error = $_.Exception.Message
    Write-Host "::error::$($_.Exception.Message)"
    $exitCode = 1
}
finally {
    if ($probe -and -not $probe.HasExited) { try { $probe.Kill($true) } catch { } }
    if ($dialogs -and -not $dialogs.HasExited) { try { $dialogs.Kill($true) } catch { } }
    if ($changed) {
        try {
            [RdcmHcNative]::Set($initial.Flags, [string]$initial.Scheme)
            $restored = Wait-Until { (Get-RestoreCheck).Differences.Count -eq 0 } $StepTimeoutSeconds
            $check = Get-RestoreCheck
            $summary.restored = (Format-State ([RdcmHcNative]::Get())) + @{
                colours = Get-SysColours; ignoredFlagMask = ('0x{0:X}' -f $IgnoredRestoreFlags); differences = @($check.Differences)
            }
            if ($check.Residual) { $summary.restoreResidualInformational = $check.Residual }
            # Restore reports mode, flags and colours only. It never says the scheme field was restored.
            $summary.restore = if (-not $restored -or $check.Differences.Count -gt 0) { 'MISMATCH: ' + ($check.Differences -join '; ') }
                elseif ($check.Residual) { 'OK_MODE_FLAGS_COLOURS (scheme field NOT restored; informational residual recorded)' }
                else { 'OK' }
        }
        catch { $summary.restore = "ERROR: $($_.Exception.Message)" }
        if ($summary.Contains('restoreResidualInformational')) { Write-Host "::notice::Restore residual: $($summary.restoreResidualInformational)" }
        if ($summary.restore -notlike 'OK*') { $exitCode = 1; Write-Host "::error::Restore $($summary.restore)" }
    }
    else { $summary.restore = 'NOT_NEEDED (no change made)' }
    if ($themeChanged) {
        try {
            if ($null -eq $initialTheme) { Remove-ItemProperty -LiteralPath $themesKey -Name LastHighContrastTheme -ErrorAction Stop }
            else { Set-ItemProperty -LiteralPath $themesKey -Name LastHighContrastTheme -Value $initialTheme -ErrorAction Stop }
            $summary.lastHighContrastThemeRestored = $true
        }
        catch {
            $summary.lastHighContrastThemeRestored = "ERROR: $($_.Exception.Message)"
            Write-Host "::warning::LastHighContrastTheme not restored: $($_.Exception.Message)"
        }
    }

    $summary.liveToggles = @{ offSent = $offSent; onSent = $onSent }
    $summary.steps = $steps
    $summary.result = if ($exitCode -eq 0) { 'PASS' } else { 'FAIL' }
    $summary.finished = (Get-Date).ToUniversalTime().ToString('o')
    $summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $LogRoot 'summary.json') -Encoding utf8
    if ($env:GITHUB_STEP_SUMMARY) {
        @(
            "## RDPlex genuine High Contrast: $($summary.result)"
            "Image $($summary.imageOS) $($summary.imageVersion), $($summary.osVersion), session $($summary.sessionId). Restore: $($summary.restore)."
            if ($summary.Contains('error')) { "Error: $($summary.error)" }
            if ($summary.Contains('restoreResidualInformational')) { "Informational residual: $($summary.restoreResidualInformational)" }
            ''
            $steps | ForEach-Object { "- $_" }
            if ($summary.Contains('probe') -and $summary.probe) {
                $summary.probe.passed | ForEach-Object { "- PASS $_" }
                $summary.probe.failed | ForEach-Object { "- FAIL $_" }
            }
        ) | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
    }
}
exit $exitCode
