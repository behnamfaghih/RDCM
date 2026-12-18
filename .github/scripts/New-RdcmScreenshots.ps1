#Requires -Version 7.2
<#
.SYNOPSIS
    Captures the README screenshots and the social preview with RDCM.Tests --screenshots on a disposable GitHub-hosted runner.

.DESCRIPTION
    RDCM.Tests --screenshots seeds a temporary workspace from docs/screenshots/demo-profiles.json through RDCM's JSON
    import, opens RDCM's real window at 1280 x 800 on a 100 % display (it refuses any other scale) and saves PNG captures of
    RDCM's own windows only (PrintWindow; dialogs composed over the main window). Set the display first, for example with
    Set-RdcmDisplayScale.ps1 -Percent 100 -Width 1920 -Height 1080.

    -LiveSession first makes the runner its own Remote Desktop host for the demo data set's two Lab connections, so their
    tabs show a real, connected desktop: the disposable runner's own. Like Initialize-RdcmLiveLab.ps1 it refuses to run
    outside a GitHub-hosted runner and without -ConfirmDisposableRunner. It
      1. maps desktop01.lab.test and desktop02.lab.test to 127.0.0.2 in the hosts file (fictional names, this runner only);
      2. creates the throwaway local accounts lab.jordan and lab.priya with passwords generated and masked inside the job,
         stored for TERMSRV/<name> in Windows Credential Manager (cmdkey), so Windows, not RDCM, signs in;
      3. gives the Remote Desktop listener a self-signed certificate for those two names and trusts it on this runner
         only, so the connection shows no identity warning and no generated computer name appears in RDCM;
      4. turns Remote Desktop on, keeps Server Manager and the network flyout from opening at sign-in, and moves the
         image's desktop shortcuts aside, so the session shows a plain desktop.
    Every other demo connection is fictional and isn't reachable, so its tab shows RDCM's honest connecting or failure state.

    Writes the PNGs and screenshots.log to -OutDir. Exit 0 when the capture succeeded, otherwise 1.
#>
param(
    [Parameter(Mandatory)][string]$OutDir,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$LiveSession,
    [switch]$ConfirmDisposableRunner
)

$ErrorActionPreference = 'Stop'
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$runner = Join-Path $repoRoot "RDCM.Tests\bin\$Configuration\net10.0-windows\RDCM.Tests.exe"
if (-not (Test-Path -LiteralPath $runner)) { throw "Build RDCM.Tests ($Configuration) first: $runner is missing." }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function Initialize-ScreenshotLab {
    if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
        throw 'Refused: -LiveSession creates Windows accounts and enables Remote Desktop. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
    }
    $lab = [ordered]@{ 'desktop01.lab.test' = 'lab.jordan'; 'desktop02.lab.test' = 'lab.priya' }

    # 1. The fictional names point at this runner (127.0.0.2: a loopback address the listener accepts from the console user).
    $hostsFile = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
    Add-Content -LiteralPath $hostsFile -Value ($lab.Keys | ForEach-Object { "127.0.0.2`t$_" }) -Encoding ascii

    # 4. Remote Desktop on with Network Level Authentication; a plain desktop at sign-in.
    $ts = 'HKLM:\System\CurrentControlSet\Control\Terminal Server'
    Set-ItemProperty -Path $ts -Name fDenyTSConnections -Value 0
    Set-ItemProperty -Path "$ts\WinStations\RDP-Tcp" -Name UserAuthentication -Value 1
    Enable-NetFirewallRule -DisplayGroup 'Remote Desktop' -ErrorAction SilentlyContinue
    # Cosmetic only, so a refusal is reported and the lab carries on. The policy key is the Group Policy setting "Do not
    # display Server Manager automatically at logon"; the image's own key belongs to TrustedInstaller.
    try {
        $policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Server\ServerManager'
        if (-not (Test-Path -LiteralPath $policy)) { New-Item -Path $policy -Force | Out-Null }
        Set-ItemProperty -Path $policy -Name DoNotOpenAtLogon -Value 1 -Type DWord
        Get-ScheduledTask -TaskPath '\Microsoft\Windows\Server Manager\' -ErrorAction SilentlyContinue |
            Disable-ScheduledTask -ErrorAction SilentlyContinue | Out-Null
        $flyout = 'HKLM:\System\CurrentControlSet\Control\Network\NewNetworkWindowOff'
        if (-not (Test-Path -LiteralPath $flyout)) { New-Item -Path $flyout | Out-Null }
    } catch {
        Write-Output "The sign-in desktop keeps its defaults: $($_.Exception.Message)"
    }
    $aside = New-Item -ItemType Directory -Force -Path (Join-Path ([IO.Path]::GetTempPath()) 'rdcm-desktop-shortcuts')
    Get-ChildItem -Path 'C:\Users\Public\Desktop', 'C:\Users\Default\Desktop' -Filter '*.lnk' -Force -ErrorAction SilentlyContinue |
        ForEach-Object { Move-Item -LiteralPath $_.FullName -Destination (Join-Path $aside "$([guid]::NewGuid()).lnk") -ErrorAction SilentlyContinue }
    Set-Service -Name TermService -StartupType Manual
    Restart-Service -Name TermService -Force

    # 3. A listener certificate for the two names, readable by Remote Desktop Services (NETWORK SERVICE) and trusted here.
    $certificate = New-SelfSignedCertificate -DnsName @($lab.Keys) -CertStoreLocation 'Cert:\LocalMachine\My' `
        -KeyAlgorithm RSA -KeyLength 2048 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddDays(2) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.1') -FriendlyName 'RDCM screenshots lab (disposable runner)'
    $key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($certificate)
    $keyFile = if ($key -is [System.Security.Cryptography.RSACng]) {
        Join-Path $env:ProgramData "Microsoft\Crypto\Keys\$($key.Key.UniqueName)"
    } else {
        Join-Path $env:ProgramData "Microsoft\Crypto\RSA\MachineKeys\$($key.CspKeyContainerInfo.UniqueKeyContainerName)"
    }
    & icacls.exe $keyFile /grant '*S-1-5-20:R' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls couldn't let Remote Desktop Services read the certificate's key (exit $LASTEXITCODE)." }
    $setting = Get-CimInstance -Namespace 'root\cimv2\TerminalServices' -ClassName Win32_TSGeneralSetting -Filter "TerminalName='RDP-Tcp'"
    Set-CimInstance -InputObject $setting -Property @{ SSLCertificateSHA1Hash = $certificate.Thumbprint }
    $root = [System.Security.Cryptography.X509Certificates.X509Store]::new('Root', 'LocalMachine')
    $root.Open('ReadWrite')
    try { $root.Add([System.Security.Cryptography.X509Certificates.X509Certificate2]::new($certificate.RawData)) } finally { $root.Close() }
    Restart-Service -Name TermService -Force
    $applied = [string](Get-CimInstance -Namespace 'root\cimv2\TerminalServices' -ClassName Win32_TSGeneralSetting -Filter "TerminalName='RDP-Tcp'").SSLCertificateSHA1Hash
    if ($applied -ne $certificate.Thumbprint) { throw "The Remote Desktop listener didn't take the lab certificate (it reports $applied)." }

    # 2. Throwaway accounts, signed in by Windows from Credential Manager.
    $classes = 'ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '-_=+'
    $all = -join $classes
    foreach ($name in $lab.Keys) {
        $user = $lab[$name]
        $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(36)
        $chars = @(0..31 | ForEach-Object { $all[$bytes[$_] % $all.Length] })
        $chars += 0..3 | ForEach-Object { $classes[$_][$bytes[32 + $_] % $classes[$_].Length] }
        $password = -join $chars
        Write-Output "::add-mask::$password"
        New-LocalUser -Name $user -Password (ConvertTo-SecureString $password -AsPlainText -Force) -PasswordNeverExpires `
            -AccountNeverExpires -Description 'RDCM screenshots, disposable runner' | Out-Null
        Add-LocalGroupMember -SID 'S-1-5-32-555' -Member $user
        & cmdkey.exe "/generic:TERMSRV/$name" "/user:$user" "/pass:$password" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "cmdkey couldn't store the sign-in for $name (exit $LASTEXITCODE)." }
        $password = $null
    }

    foreach ($name in $lab.Keys) {
        $deadline = (Get-Date).AddSeconds(60)
        $listening = $false
        while (-not $listening -and (Get-Date) -lt $deadline) {
            $client = [System.Net.Sockets.TcpClient]::new()
            try { $listening = $client.ConnectAsync($name, 3389).Wait(2000) -and $client.Connected } catch { $listening = $false }
            finally { $client.Dispose() }
            if (-not $listening) { Start-Sleep -Seconds 2 }
        }
        if (-not $listening) { throw "Remote Desktop isn't listening on ${name}:3389 after 60 seconds." }
    }
    $env:RDCM_SCREENSHOT_LAB = '1'
    Write-Output "Lab ready: $(@($lab.Keys) -join ', ') on this runner, listener certificate $($certificate.Thumbprint.Substring(0, 8))…, trusted here only."
}

if ($LiveSession) { Initialize-ScreenshotLab } else { Remove-Item Env:\RDCM_SCREENSHOT_LAB -ErrorAction SilentlyContinue }

$log = Join-Path $OutDir 'screenshots.log'
& $runner --screenshots $OutDir 2>&1 | Tee-Object -FilePath $log
$exit = $LASTEXITCODE
$pictures = @(Get-ChildItem -LiteralPath $OutDir -Filter '*.png')
Write-Output "$($pictures.Count) pictures in $OutDir (exit $exit)."
if ($exit -ne 0 -or $pictures.Count -eq 0) { exit 1 }
exit 0
