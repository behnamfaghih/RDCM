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
  7. With -SecondUserName (Phase 9 tf2, two sessions at once): a second throwaway account with its own random, masked
     password, reached through an alias name (-SecondHost, 127.0.0.2 in the hosts file) so Windows keeps one saved
     sign-in per name. The listener gets a new self-signed certificate that names both the runner and the alias,
     trusted on this runner only. Exports RDCM_LAB_HOST2 and RDCM_LAB_USER2.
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
    # Phase 9 tf2: a second account and an alias name for it (empty: none).
    [string]$SecondUserName = '',
    [string]$SecondHost = 'rdplex-lab-two',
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
function New-LabPassword {
    $classes = 'ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '-_=+'
    $all = -join $classes
    $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(36)
    $chars = @(0..31 | ForEach-Object { $all[$bytes[$_] % $all.Length] })
    $chars += 0..3 | ForEach-Object { $classes[$_][$bytes[32 + $_] % $classes[$_].Length] }
    $generated = -join $chars
    Write-Output "::add-mask::$generated" | Out-Host
    return $generated
}
$password = New-LabPassword
if ($SecondUserName -and ($SecondUserName -notmatch '^[A-Za-z0-9]{1,20}$' -or $SecondHost -notmatch '^[a-z0-9-]{1,63}$')) {
    throw 'SecondUserName takes letters and digits, SecondHost a single host label.'
}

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

# 4b. tf2: a second account, its alias name and a listener certificate that names both (disposable runner only).
if ($SecondUserName) {
    $password2 = New-LabPassword
    New-LocalUser -Name $SecondUserName -Password (ConvertTo-SecureString $password2 -AsPlainText -Force) -PasswordNeverExpires `
        -AccountNeverExpires -Description 'RDCM live lab, second account, disposable runner' | Out-Null
    Add-LocalGroupMember -SID 'S-1-5-32-555' -Member $SecondUserName
    Add-Content -LiteralPath "$env:SystemRoot\System32\drivers\etc\hosts" -Value "127.0.0.2 $SecondHost" -Encoding ascii
    # Windows refuses an NTLM sign-in to this machine under a name that isn't its own (the loopback check: "The logon
    # attempt failed"), unless the name is listed here.
    $msv = 'HKLM:\SYSTEM\CurrentControlSet\Control\Lsa\MSV1_0'
    $backNames = @((Get-ItemProperty -Path $msv -Name BackConnectionHostNames -ErrorAction SilentlyContinue).BackConnectionHostNames |
        Where-Object { $_ }) + $SecondHost
    New-ItemProperty -Path $msv -Name BackConnectionHostNames -PropertyType MultiString -Value ([string[]]$backNames) -Force | Out-Null
    $listenerCertificate = New-SelfSignedCertificate -DnsName $LabHost, $SecondHost -CertStoreLocation 'Cert:\LocalMachine\My' `
        -KeyExportPolicy NonExportable -KeyAlgorithm RSA -KeyLength 2048 -KeyUsage DigitalSignature, KeyEncipherment `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.1') -NotAfter (Get-Date).AddDays(2)
    # Remote Desktop Services runs as NETWORK SERVICE, which must read the key.
    $key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($listenerCertificate)
    $keyName = if ($key -is [System.Security.Cryptography.RSACng]) { $key.Key.UniqueName } else { $key.CspKeyContainerInfo.UniqueKeyContainerName }
    $keyFile = @("$env:ProgramData\Microsoft\Crypto\Keys\$keyName", "$env:ProgramData\Microsoft\Crypto\RSA\MachineKeys\$keyName") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $keyFile) { throw "The new listener certificate's key file wasn't found." }
    & icacls.exe $keyFile /grant '*S-1-5-20:R' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls couldn't give NETWORK SERVICE read access to the listener key (exit $LASTEXITCODE)." }
    $general = Get-CimInstance -Namespace 'root\cimv2\TerminalServices' -ClassName Win32_TSGeneralSetting -Filter "TerminalName='RDP-Tcp'"
    Set-CimInstance -InputObject $general -Property @{ SSLCertificateSHA1Hash = $listenerCertificate.Thumbprint }
    $qualifiedUser2 = "$env:COMPUTERNAME\$SecondUserName"
    & cmdkey.exe "${kind}:TERMSRV/$SecondHost" "/user:$qualifiedUser2" "/pass:$password2" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "cmdkey couldn't store the second lab sign-in (exit $LASTEXITCODE)." }
}

# 5. Trust this runner's own listener certificate (disposable runner only).
$setting = Get-CimInstance -Namespace 'root\cimv2\TerminalServices' -ClassName Win32_TSGeneralSetting -Filter "TerminalName='RDP-Tcp'"
$thumbprint = [string]$setting.SSLCertificateSHA1Hash
if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { throw "The Remote Desktop listener reports no certificate thumbprint." }
$certificate = @("Cert:\LocalMachine\Remote Desktop\$thumbprint", "Cert:\LocalMachine\My\$thumbprint") |
    Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Get-Item -LiteralPath $_ } | Select-Object -First 1
if (-not $certificate) { throw "The listener's certificate $thumbprint wasn't found." }
$root = [System.Security.Cryptography.X509Certificates.X509Store]::new('Root', 'LocalMachine')
$root.Open('ReadWrite')
try { $root.Add($certificate) } finally { $root.Close() }
$certificateTrusted = Test-Path -LiteralPath "Cert:\LocalMachine\Root\$thumbprint"
if (-not $certificateTrusted) { throw "The listener's certificate couldn't be added to the runner's trusted roots." }

# 6. Hand-off to the harness.
"RDCM_LAB_HOST=$LabHost" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
"RDCM_LAB_USER=$qualifiedUser" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
if ($SecondUserName) {
    "RDCM_LAB_HOST2=$SecondHost" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
    "RDCM_LAB_USER2=$qualifiedUser2" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
}

[ordered]@{
    labHost          = $LabHost
    user             = $UserName
    authentication   = $Authentication
    credentialKind   = $CredentialKind
    listening        = $listening
    certificateTrusted = $certificateTrusted
    secondAccount    = [bool]$SecondUserName
    secondHost       = if ($SecondUserName) { $SecondHost } else { $null }
    osVersion        = [Environment]::OSVersion.VersionString
    image            = $env:ImageOS
    imageVersion     = $env:ImageVersion
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogRoot 'lab-setup.json') -Encoding UTF8
Write-Output "Lab host $LabHost ready (authentication $Authentication, listener certificate trusted: $certificateTrusted)."
