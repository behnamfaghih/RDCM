<#
  B13 spike: makes a disposable GitHub-hosted Windows Server runner its own Remote Desktop Gateway, in front of the
  Remote Desktop host that Initialize-RdcmLiveLab.ps1 has already prepared on the same runner.

  1. Refuses to run unless GITHUB_ACTIONS=true, RUNNER_ENVIRONMENT=github-hosted and -ConfirmDisposableRunner.
  2. Installs the RD Gateway role (RDS-Gateway) and stops if Windows asks for a restart.
  3. Creates a self-signed certificate for the runner's own name, trusts it on this runner only (LocalMachine\Root)
     and binds it to the gateway.
  4. Adds one connection authorization policy and one resource authorization policy, limited to the local Remote
     Desktop Users group (S-1-5-32-555), where the lab's throwaway account is, and the local Administrators group
     (S-1-5-32-544), where the job's own account is: with single sign-on, the control signs in to the gateway as the
     Windows user running it (hosted run 50630656103: NTLM as that user, refused while only Remote Desktop Users was allowed).
  5. Restarts the gateway, waits for HTTPS on port 443 and exports RDCM_GATEWAY_HOST.
  Writes gateway-setup.json (no secrets) to -LogRoot. Run it with Windows PowerShell: the RemoteDesktopServices
  module and its RDS: drive are Windows PowerShell modules.
#>
param(
    [string]$GatewayHost = $env:COMPUTERNAME,
    [Parameter(Mandatory)][string]$LogRoot,
    [switch]$ConfirmDisposableRunner
)

$ErrorActionPreference = 'Stop'
if (-not $ConfirmDisposableRunner -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Refused: this script installs the RD Gateway role. It runs only on a GitHub-hosted runner with -ConfirmDisposableRunner.'
}
New-Item -ItemType Directory -Force -Path $LogRoot | Out-Null
$setup = [ordered]@{ gatewayHost = $GatewayHost; osVersion = [Environment]::OSVersion.VersionString; image = $env:ImageOS; imageVersion = $env:ImageVersion }

# 1. The role.
$started = Get-Date
$install = Install-WindowsFeature -Name RDS-Gateway -IncludeManagementTools
$setup.roleInstalled = [bool]$install.Success
$setup.restartNeeded = [string]$install.RestartNeeded
$setup.installSeconds = [int]((Get-Date) - $started).TotalSeconds
$setup.features = @($install.FeatureResult | ForEach-Object { $_.Name })
if (-not $install.Success) { throw "RDS-Gateway didn't install (exit code $($install.ExitCode))." }
if ([string]$install.RestartNeeded -eq 'Yes') { throw 'RDS-Gateway asks for a restart, which a hosted runner can''t do.' }
Import-Module RemoteDesktopServices

# 2. A certificate for the gateway's own name, trusted here only.
$certificate = New-SelfSignedCertificate -DnsName $GatewayHost -CertStoreLocation 'Cert:\LocalMachine\My' `
    -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddDays(2) -FriendlyName 'RDCM gateway lab (disposable runner)'
$root = [System.Security.Cryptography.X509Certificates.X509Store]::new('Root', 'LocalMachine')
$root.Open('ReadWrite')
try { $root.Add($certificate) } finally { $root.Close() }
Set-Item -Path 'RDS:\GatewayServer\SSLCertificate\Thumbprint' -Value $certificate.Thumbprint
$setup.certificateTrusted = Test-Path -LiteralPath "Cert:\LocalMachine\Root\$($certificate.Thumbprint)"

# 3. Policies: local Remote Desktop Users, password sign-in, any computer this gateway can reach on 3389.
$groupsForPolicy = @('S-1-5-32-555', 'S-1-5-32-544') | ForEach-Object {
    $group = (New-Object System.Security.Principal.SecurityIdentifier $_).Translate([System.Security.Principal.NTAccount]).Value
    ($group -split '\\')[1] + '@' + ($group -split '\\')[0]
}
New-Item -Path 'RDS:\GatewayServer\CAP' -Name 'RDCM-Lab-CAP' -UserGroups $groupsForPolicy -AuthMethod 1 | Out-Null
New-Item -Path 'RDS:\GatewayServer\RAP' -Name 'RDCM-Lab-RAP' -UserGroups $groupsForPolicy -ComputerGroupType 2 | Out-Null
$setup.policyGroups = @($groupsForPolicy)
$setup.caps = @(Get-ChildItem 'RDS:\GatewayServer\CAP' | ForEach-Object { $_.Name })
$setup.raps = @(Get-ChildItem 'RDS:\GatewayServer\RAP' | ForEach-Object { $_.Name })

# 4. Start it and wait for HTTPS.
Restart-Service -Name TSGateway -Force
$deadline = (Get-Date).AddSeconds(90)
$listening = $false
while (-not $listening -and (Get-Date) -lt $deadline) {
    $client = [System.Net.Sockets.TcpClient]::new()
    try { $listening = $client.ConnectAsync($GatewayHost, 443).Wait(2000) -and $client.Connected } catch { $listening = $false }
    finally { $client.Dispose() }
    if (-not $listening) { Start-Sleep -Seconds 2 }
}
$setup.listening443 = $listening
$setup.gatewayService = [string](Get-Service -Name TSGateway).Status
$setup | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogRoot 'gateway-setup.json') -Encoding UTF8
if (-not $listening) { throw "The gateway isn't listening on ${GatewayHost}:443 after 90 seconds." }

"RDCM_GATEWAY_HOST=$GatewayHost" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
Write-Output "Gateway $GatewayHost ready in $($setup.installSeconds) s (certificate trusted: $($setup.certificateTrusted))."
