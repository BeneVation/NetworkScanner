# Installs the agent as a Windows service. Run it as administrator from the unpacked folder.
#   .\install-agent.ps1 [-Address 192.168.1.10] [-Port 8443]
#   .\install-agent.ps1 -Uninstall            keeps the data in C:\ProgramData\NetworkScanner
#Requires -RunAsAdministrator
param([System.Net.IPAddress]$Address, [ValidateRange(1, 65535)][int]$Port = 8443, [switch]$Uninstall)

$ErrorActionPreference = 'Stop'
$name = 'NetworkScannerAgent'
$account = "NT SERVICE\$name"
$target = Join-Path $env:ProgramFiles 'NetworkScanner Agent'
$data = Join-Path $env:ProgramData 'NetworkScanner'

function Invoke-Checked([string]$program, [string[]]$arguments) {
    & $program @arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$program failed with code $LASTEXITCODE." }
}

$old = Get-Service $name -ErrorAction SilentlyContinue
if ($old) {
    Stop-Service $name
    $old.WaitForStatus('Stopped', '00:00:30')
}

if ($Uninstall) {
    if ($old) { Invoke-Checked sc.exe @('delete', $name) }
    Remove-NetFirewallRule -Name $name -ErrorAction SilentlyContinue
    if (Test-Path $target) { Remove-Item -Recurse -Force $target }
    "The agent is removed. Its data is still in $data."
    return
}

New-Item -ItemType Directory -Force $target, $data | Out-Null
Copy-Item (Join-Path $PSScriptRoot '*') $target -Recurse -Force

$command = '"{0}" --port {1}' -f (Join-Path $target 'NetworkScanner.Agent.exe'), $Port
if ($Address) { $command += " --address $Address" }
if ($old) {
    Set-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$name" ImagePath $command
}
else {
    New-Service $name -BinaryPathName $command -DisplayName 'NetworkScanner Agent' -StartupType Automatic `
        -Description 'Watches the network and tells the NetworkScanner app about changes.' | Out-Null
}

# An account of its own, without administrator rights.
Invoke-Checked sc.exe @('config', $name, 'obj=', $account)
Invoke-Checked sc.exe @('failure', $name, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/60000')

# The data holds secrets: only the system, administrators and the service may open it.
Invoke-Checked icacls.exe @($data, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', "${account}:(OI)(CI)M")

# Only devices in the same network can reach the agent.
Remove-NetFirewallRule -Name $name -ErrorAction SilentlyContinue
New-NetFirewallRule -Name $name -DisplayName 'NetworkScanner Agent' -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port `
    -RemoteAddress LocalSubnet -Program (Join-Path $target 'NetworkScanner.Agent.exe') | Out-Null

Start-Service $name
'The agent runs. To connect the app, run as administrator:'
$pair = "& `"$(Join-Path $target 'NetworkScanner.Agent.exe')`" pair --port $Port"
if ($Address) { $pair += " --address $Address" }
$pair
