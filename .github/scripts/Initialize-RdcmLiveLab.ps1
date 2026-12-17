<#
  Prepares a disposable GitHub-hosted Windows runner as its own Remote Desktop host for RDCM's live lab.

  1. Refuses to run unless GITHUB_ACTIONS=true, RUNNER_ENVIRONMENT=github-hosted and -ConfirmDisposableRunner.
  2. Generates a random password inside the job and masks it before any use. It never reaches a log or an artifact.
  3. Creates a throwaway local account, adds it to Remote Desktop Users (S-1-5-32-555), enables Remote Desktop and
     waits for the listener.
  4. Stores the sign-in for TERMSRV/<LabHost> in Windows Credential Manager (cmdkey), so Windows, not RDCM, supplies it.
  5. Records the listener's certificate hash for <LabHost> in the current user's Remote Desktop client settings, the
     same value mstsc writes after "Don't ask me again", so the self-signed certificate doesn't stop the run.
  6. Exports RDCM_LAB_HOST and RDCM_LAB_USER for the harness. With -ExportPassword the masked password is also exported
     as RDCM_LAB_PASSWORD for the test harness only (fallback when the control ignores the saved credential).
  Writes lab-setup.json (no secrets) to -LogRoot.
#>
param(
    [string]$LabHost = '127.0.0.2',
    [string]$UserName = 'rdcmlab',
    [ValidateSet('Nla', 'None')][string]$Authentication = 'Nla',
    [switch]$ExportPassword,
    [Parameter(Mandatory)][string]$LogRoot,
    [switch]$ConfirmDisposableRunner
)

$ErrorActionPreference = 'Stop'
if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script creates a Windows account and enables Remote Desktop. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
}
New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null

# 1. Password: 32 random characters plus one of each class, masked before anything else sees it.
$alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789-_=+'
$bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
$password = 'Rd7-' + (-join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] }))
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
& cmdkey.exe "/generic:TERMSRV/$LabHost" "/user:$qualifiedUser" "/pass:$password" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "cmdkey couldn't store the lab sign-in (exit $LASTEXITCODE)." }

# 5. Trust this listener's certificate for the lab host, as mstsc does after "Don't ask me again".
$setting = Get-CimInstance -Namespace 'root\cimv2\TerminalServices' -ClassName Win32_TSGeneralSetting -Filter "TerminalName='RDP-Tcp'"
$thumbprint = [string]$setting.SSLCertificateSHA1Hash
$certHashRecorded = $false
if ($thumbprint -match '^[0-9A-Fa-f]{40}$') {
    $hashBytes = [byte[]]($thumbprint -split '(..)' -ne '' | ForEach-Object { [Convert]::ToByte($_, 16) })
    $serverKey = "HKCU:\Software\Microsoft\Terminal Server Client\Servers\$LabHost"
    New-Item -Path $serverKey -Force | Out-Null
    New-ItemProperty -Path $serverKey -Name CertHash -PropertyType Binary -Value $hashBytes -Force | Out-Null
    New-ItemProperty -Path $serverKey -Name UsernameHint -PropertyType String -Value $qualifiedUser -Force | Out-Null
    $certHashRecorded = $true
}

# 6. Hand-off to the harness.
"RDCM_LAB_HOST=$LabHost" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
"RDCM_LAB_USER=$qualifiedUser" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
if ($ExportPassword) { "RDCM_LAB_PASSWORD=$password" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8 }

[ordered]@{
    labHost          = $LabHost
    user             = $UserName
    authentication   = $Authentication
    listening        = $listening
    certHashRecorded = $certHashRecorded
    passwordExported = [bool]$ExportPassword
    osVersion        = [Environment]::OSVersion.VersionString
    image            = $env:ImageOS
    imageVersion     = $env:ImageVersion
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogRoot 'lab-setup.json') -Encoding UTF8
Write-Output "Lab host $LabHost ready (authentication $Authentication, certificate hash recorded: $certHashRecorded)."
