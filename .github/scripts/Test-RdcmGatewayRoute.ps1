<#
  B13 spike: connects the Remote Desktop ActiveX control RDCM uses (mstscax.dll, the same class id) to the lab host,
  directly (-Route Direct, the positive control) or through the lab's RD Gateway (-Route Gateway), waits for
  OnLoginComplete, then disconnects. The control is set as RDCM would set it for a gateway: transport settings only,
  no credential given to the control. Windows supplies the sign-in from Credential Manager (TERMSRV/<lab host>);
  the gateway on this runner has the same name, so the same entry can serve both. Writes route-<Route>.json to
  -LogRoot: the event sequence, disconnect codes, the gateway's operational event IDs and, if the run timed out, the
  classes of the windows left open (for example a sign-in prompt). No secret reaches the log.
  Run it with Windows PowerShell (STA), on a GitHub-hosted runner only.
#>
param(
    [Parameter(Mandatory)][string]$LogRoot,
    [ValidateSet('Direct', 'Gateway')][string]$Route = 'Gateway',
    [string]$LabHost = $env:RDCM_LAB_HOST,
    [string]$LabUser = $env:RDCM_LAB_USER,
    [string]$GatewayHost = $env:RDCM_GATEWAY_HOST,
    [ValidateRange(10, 300)][int]$TimeoutSeconds = 120,
    [switch]$ConfirmDisposableRunner
)

$ErrorActionPreference = 'Stop'
if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script connects to the lab host. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
}
if (-not $LabHost -or -not $LabUser) { throw 'RDCM_LAB_HOST and RDCM_LAB_USER are missing: run Initialize-RdcmLiveLab.ps1 first.' }
if ($Route -eq 'Gateway' -and -not $GatewayHost) { throw 'RDCM_GATEWAY_HOST is missing: run Initialize-RdcmGatewayLab.ps1 first.' }
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') { throw 'Run this with Windows PowerShell in a single-threaded apartment.' }
New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null

Add-Type -AssemblyName System.Windows.Forms
Add-Type -ReferencedAssemblies System.Windows.Forms -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

[ComImport, Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IRdcmLabEvents
{
    [DispId(1)] void OnConnecting();
    [DispId(2)] void OnConnected();
    [DispId(3)] void OnLoginComplete();
    [DispId(4)] void OnDisconnected(int discReason);
    [DispId(10)] void OnFatalError(int errorCode);
    [DispId(18)] void OnAuthenticationWarningDisplayed();
    [DispId(19)] void OnAuthenticationWarningDismissed();
}

[ClassInterface(ClassInterfaceType.None)]
public sealed class RdcmLabSink : IRdcmLabEvents
{
    public readonly List<string> Events = new List<string>();
    public int? DisconnectReason;
    public bool LoggedIn;
    public void OnConnecting() { Events.Add("connecting"); }
    public void OnConnected() { Events.Add("connected"); }
    public void OnLoginComplete() { Events.Add("login-complete"); LoggedIn = true; }
    public void OnDisconnected(int discReason) { Events.Add("disconnected " + discReason); DisconnectReason = discReason; }
    public void OnFatalError(int errorCode) { Events.Add("fatal " + errorCode); }
    public void OnAuthenticationWarningDisplayed() { Events.Add("authentication-warning"); }
    public void OnAuthenticationWarningDismissed() { Events.Add("authentication-warning-dismissed"); }
}

public sealed class RdcmLabRdp : AxHost
{
    private ConnectionPointCookie cookie;
    public readonly RdcmLabSink Sink = new RdcmLabSink();
    public RdcmLabRdp() : base("8B918B82-7985-4C24-89DF-C33AD2BBFBCD") { }
    public object Ocx { get { return GetOcx(); } }
    protected override void CreateSink() { cookie = new ConnectionPointCookie(GetOcx(), Sink, typeof(IRdcmLabEvents)); }
    protected override void DetachSink() { if (cookie != null) { cookie.Disconnect(); cookie = null; } }
}

public static class RdcmLabWindows
{
    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    // Visible top-level windows as "process|class": no titles, so nothing typed or shown by Windows reaches the log.
    public static List<string> Visible()
    {
        var found = new List<string>();
        EnumWindows((hwnd, data) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var name = new StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            string process;
            try { process = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { process = "?"; }
            found.Add(process + "|" + name);
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@

$result = [ordered]@{ route = $Route; labHost = $LabHost; gatewayHost = $(if ($Route -eq 'Gateway') { $GatewayHost } else { $null }) }
$form = New-Object System.Windows.Forms.Form
$form.Text = "RDCM gateway lab ($Route)"
$form.Width = 1100
$form.Height = 800
$rdp = New-Object RdcmLabRdp
$rdp.Dock = 'Fill'
$form.Controls.Add($rdp)
$form.Show()
[System.Windows.Forms.Application]::DoEvents()
$client = $rdp.Ocx
if (-not $client) { throw 'The Remote Desktop control was not created.' }

$client.Server = $LabHost
$client.UserName = $LabUser
$client.DesktopWidth = 1024
$client.DesktopHeight = 768
$advanced = $client.AdvancedSettings9
$advanced.EnableCredSspSupport = $true
# 1: don't connect if the server can't be authenticated, so a certificate problem ends the run instead of a prompt.
$advanced.AuthenticationLevel = 1
$transport = $client.TransportSettings
if ($Route -eq 'Gateway') {
    $transport.GatewayHostname = $GatewayHost
    $transport.GatewayUsageMethod = 1         # TSC_PROXY_MODE_DIRECT: always use this gateway
    $transport.GatewayProfileUsageMethod = 1  # TSC_PROXY_PROFILE_MODE_EXPLICIT: these settings, not the defaults
    $transport.GatewayCredsSource = 0         # TSC_PROXY_CREDS_MODE_USERPASS
    $transport2 = $client.TransportSettings2
    $transport2.GatewayCredSharing = 1        # use the Remote Desktop sign-in for the gateway too
} else {
    $transport.GatewayUsageMethod = 0         # TSC_PROXY_MODE_NONE_DIRECT
}
$result.readBack = [ordered]@{
    gatewayHostname = [string]$transport.GatewayHostname
    gatewayUsageMethod = [int]$transport.GatewayUsageMethod
    gatewayProfileUsageMethod = [int]$transport.GatewayProfileUsageMethod
    gatewayCredsSource = [int]$transport.GatewayCredsSource
}

$started = Get-Date
$gatewayLog = 'Microsoft-Windows-TerminalServices-Gateway/Operational'
$client.Connect()
$deadline = $started.AddSeconds($TimeoutSeconds)
while (-not $rdp.Sink.LoggedIn -and $null -eq $rdp.Sink.DisconnectReason -and (Get-Date) -lt $deadline) {
    [System.Windows.Forms.Application]::DoEvents()
    Start-Sleep -Milliseconds 100
}
$result.loggedIn = $rdp.Sink.LoggedIn
$result.seconds = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
$result.timedOut = -not $rdp.Sink.LoggedIn -and $null -eq $rdp.Sink.DisconnectReason
if ($result.timedOut) { $result.windowsAtTimeout = @([RdcmLabWindows]::Visible() | Sort-Object -Unique) }
if ($rdp.Sink.LoggedIn) {
    $settle = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $settle) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 100 }
    $client.Disconnect()
    $closing = (Get-Date).AddSeconds(20)
    while ($null -eq $rdp.Sink.DisconnectReason -and (Get-Date) -lt $closing) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 100 }
}
if ($null -ne $rdp.Sink.DisconnectReason) {
    $result.disconnectReason = $rdp.Sink.DisconnectReason
    $result.extendedDisconnectReason = [int]$client.ExtendedDisconnectReason
    $result.description = [string]$client.GetErrorDescription([uint32]$rdp.Sink.DisconnectReason, [uint32]$result.extendedDisconnectReason)
}
$result.events = @($rdp.Sink.Events)
try {
    $result.gatewayEvents = @(Get-WinEvent -LogName $gatewayLog -ErrorAction Stop |
        Where-Object { $_.TimeCreated -ge $started.AddSeconds(-2) } | Sort-Object TimeCreated | ForEach-Object { $_.Id })
} catch { $result.gatewayEvents = @("unavailable: $($_.Exception.GetType().Name)") }
$form.Close()

$result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogRoot "route-$Route.json") -Encoding UTF8
Write-Output ($result | ConvertTo-Json -Depth 4)
if (-not $result.loggedIn) { throw "The $Route connection didn't sign in." }
