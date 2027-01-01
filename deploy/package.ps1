# Builds everything that can be installed and puts it into the folder "artifacts".
# Usage, from the repository root:  . .\env.ps1;  .\deploy\package.ps1 [-Only Desktop,AgentWindows,AgentLinux,Android] [-Version 1.2.3]
param(
    [ValidateSet('Desktop', 'AgentWindows', 'AgentLinux', 'Android')][string[]]$Only = @('Desktop', 'AgentWindows', 'AgentLinux', 'Android'),
    [ValidatePattern('^\d+\.\d{1,2}\.\d{1,2}$')][string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force $out | Out-Null

# Without -Version, Directory.Build.props decides.
$common = @('-c', 'Release', '--nologo', '-v', 'quiet')
if ($Version) { $common += "-p:Version=$Version" }

function Publish([string]$project, [string]$name, [string[]]$options) {
    $folder = Join-Path $out $name
    if (Test-Path $folder) { Remove-Item -Recurse -Force $folder }
    dotnet publish (Join-Path $root "src\$project") -o $folder @common @options
    if ($LASTEXITCODE -ne 0) { throw "$name could not be built." }
    $folder
}

if ($Only -contains 'Desktop') {
    $folder = Publish 'NetworkScanner.Desktop' 'NetworkScanner-win-x64' @('-r', 'win-x64', '--self-contained', '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:DebugType=embedded')
    Compress-Archive "$folder\*" "$folder.zip" -Force -ErrorAction Stop
}

if ($Only -contains 'AgentWindows') {
    $folder = Publish 'NetworkScanner.Agent' 'NetworkScanner.Agent-win-x64' @('-r', 'win-x64', '--self-contained')
    Copy-Item (Join-Path $PSScriptRoot 'install-agent.ps1') $folder
    Compress-Archive "$folder\*" "$folder.zip" -Force -ErrorAction Stop
}

if ($Only -contains 'AgentLinux') {
    foreach ($runtime in 'linux-x64', 'linux-arm64') {
        $folder = Publish 'NetworkScanner.Agent' "NetworkScanner.Agent-$runtime" @('-r', $runtime, '--self-contained')
        Copy-Item (Join-Path $PSScriptRoot 'networkscanner-agent.service') $folder
        & "$env:SystemRoot\System32\tar.exe" -czf "$folder.tar.gz" -C $folder .
        if ($LASTEXITCODE -ne 0) { throw "$runtime could not be packed." }
    }
}

if ($Only -contains 'Android') {
    dotnet publish (Join-Path $root 'src\NetworkScanner.Android') -f net10.0-android @common
    if ($LASTEXITCODE -ne 0) { throw 'The Android app could not be built.' }
    Copy-Item (Join-Path $root 'src\NetworkScanner.Android\bin\Release\net10.0-android\publish\com.networkscanner.app-Signed.apk') (Join-Path $out 'NetworkScanner.apk')
}

Get-ChildItem $out -File | ForEach-Object { '{0,-40} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
