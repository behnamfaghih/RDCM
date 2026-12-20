<#
  Prepares a disposable GitHub-hosted Windows runner as its own Remote Desktop host for RDCM's live lab.

  1. Refuses to run unless GITHUB_ACTIONS=true, RUNNER_ENVIRONMENT=github-hosted and -ConfirmDisposableRunner.
  2. Generates a random password inside the job and masks it before any use. It never reaches a log or an artifact.
  3. Creates a throwaway local account, adds it to Remote Desktop Users (S-1-5-32-555), enables Remote Desktop and
     waits for the listener.
  4. Stores the sign-in for TERMSRV/<LabHost> in Windows Credential Manager (cmdkey), so Windows, not RDCM, supplies it.
  5. Trusts the listener's self-signed certificate on this runner only (LocalMachine\Root), so the Remote Desktop
     control's "identity of the remote computer cannot be verified" warning doesn't stop the run. Hosted run
     49954180484 showed that warning even with the certificate hash pre-recorded the way mstsc's "Don't ask me again"
     stores it, so the certificate itself is trusted instead.
  6. Exports RDCM_LAB_HOST and RDCM_LAB_USER for the harness. The password goes nowhere else: Windows supplies it.
  Writes lab-setup.json (no secrets) to -LogRoot.
#>
param(
    # Default: this runner's own computer name, which is the name in its listener certificate. Hosted run 49955020563
    # connected to 127.0.0.2 and the control warned that the certificate's name didn't match.
    [string]$LabHost = $env:COMPUTERNAME,
    [string]$UserName = 'rdcmlab',
    [ValidateSet('Nla', 'None')][string]$Authentication = 'Nla',
    # D2: Generic (cmdkey /generic) as before, or Domain (cmdkey /add), the kind Windows' "Remember me" saves.
    [ValidateSet('Generic', 'Domain')][string]$CredentialKind = 'Generic',
    # B13 gateway lab: also store the same sign-in, as a Windows domain credential, for these names (the gateway's own
    # name, for its HTTPS sign-in). Windows owns it, as for the lab host.
    [string[]]$AlsoStoreFor = @(),
    [Parameter(Mandatory)][string]$LogRoot,
    [switch]$ConfirmDisposableRunner
)

$ErrorActionPreference = 'Stop'
if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script creates a Windows account and enables Remote Desktop. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
}
New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null

# 1. Password: every character random (32 from all classes, then one from each class for Windows' complexity rule),
#    masked before anything else sees it.
$classes = 'ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '-_=+'
$all = -join $classes
$bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(36)
$chars = @(0..31 | ForEach-Object { $all[$bytes[$_] % $all.Length] })
$chars += 0..3 | ForEach-Object { $classes[$_][$bytes[32 + $_] % $classes[$_].Length] }
$password = -join $chars
Write-Output "::add-mask::$password"

# 2. Throwaway account allowed to sign in over Remote Desktop.
$secure = ConvertTo-SecureString $password -AsPlainText -Force
New-LocalUser -Name $UserName -Password $secure -PasswordNeverExpires -AccountNeverExpires `
    -Description 'RDCM live lab, disposable runner' | Out-Null
Add-LocalGroupMember -SID 'S-1-5-32-555' -Member $UserName
$qualifiedUser = "$env:COMPUTERNAME\$UserName"

# 3. Remote Desktop on, listener up.
$ts = 'HKLM:\System\CurrentControlSet\Control\Terminal Server'
Set-ItemProperty -Path $ts -Name fDenyTSConnections -Value 0
Set-ItemProperty -Path "$ts\WinStations\RDP-Tcp" -Name UserAuthentication -Value ([int]($Authentication -eq 'Nla'))
Enable-NetFirewallRule -DisplayGroup 'Remote Desktop' -ErrorAction SilentlyContinue
Set-Service -Name TermService -StartupType Manual
Restart-Service -Name TermService -Force
$deadline = (Get-Date).AddSeconds(60)
$listening = $false
while (-not $listening -and (Get-Date) -lt $deadline) {
    $client = [System.Net.Sockets.TcpClient]::new()
    try { $listening = $client.ConnectAsync($LabHost, 3389).Wait(2000) -and $client.Connected } catch { $listening = $false }
    finally { $client.Dispose() }
    if (-not $listening) { Start-Sleep -Seconds 2 }
}
if (-not $listening) { throw "Remote Desktop isn't listening on ${LabHost}:3389 after 60 seconds." }

# 4. Windows-owned sign-in for the lab host.
$kind = if ($CredentialKind -eq 'Domain') { '/add' } else { '/generic' }
& cmdkey.exe "${kind}:TERMSRV/$LabHost" "/user:$qualifiedUser" "/pass:$password" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "cmdkey couldn't store the lab sign-in (exit $LASTEXITCODE)." }
foreach ($target in $AlsoStoreFor) {
    if ($target -notmatch '^[A-Za-z0-9.-]{1,253}$') { throw 'AlsoStoreFor takes host names only.' }
    & cmdkey.exe "/add:$target" "/user:$qualifiedUser" "/pass:$password" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "cmdkey couldn't store the sign-in for an extra name (exit $LASTEXITCODE)." }
}

# 5. Trust this runner's own listener certificate (disposable runner only).
$setting = Get-CimInstance -Namespace 'root\cimv2\TerminalServices' -ClassName Win32_TSGeneralSetting -Filter "TerminalName='RDP-Tcp'"
$thumbprint = [string]$setting.SSLCertificateSHA1Hash
if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { throw "The Remote Desktop listener reports no certificate thumbprint." }
$certificate = Get-Item -LiteralPath "Cert:\LocalMachine\Remote Desktop\$thumbprint"
$root = [System.Security.Cryptography.X509Certificates.X509Store]::new('Root', 'LocalMachine')
$root.Open('ReadWrite')
try { $root.Add($certificate) } finally { $root.Close() }
$certificateTrusted = Test-Path -LiteralPath "Cert:\LocalMachine\Root\$thumbprint"
if (-not $certificateTrusted) { throw "The listener's certificate couldn't be added to the runner's trusted roots." }

# 6. Hand-off to the harness.
"RDCM_LAB_HOST=$LabHost" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
"RDCM_LAB_USER=$qualifiedUser" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8

[ordered]@{
    labHost          = $LabHost
    user             = $UserName
    authentication   = $Authentication
    credentialKind   = $CredentialKind
    listening        = $listening
    certificateTrusted = $certificateTrusted
    osVersion        = [Environment]::OSVersion.VersionString
    image            = $env:ImageOS
    imageVersion     = $env:ImageVersion
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogRoot 'lab-setup.json') -Encoding UTF8
Write-Output "Lab host $LabHost ready (authentication $Authentication, listener certificate trusted: $certificateTrusted)."
