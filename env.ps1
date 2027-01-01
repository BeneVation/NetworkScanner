# Dot-source this before using dotnet or adb:  . .\env.ps1
# Points the shell at the per-user toolchain under %USERPROFILE%\tools (no admin rights needed).
$tools = Join-Path $env:USERPROFILE 'tools'
$env:DOTNET_ROOT = Join-Path $tools 'dotnet'
$jdk = Get-ChildItem (Join-Path $tools 'jdk') -Directory -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1
if ($jdk) { $env:JAVA_HOME = $jdk.FullName }
$env:ANDROID_HOME = Join-Path $tools 'android-sdk'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:PATH = "$env:DOTNET_ROOT;$env:JAVA_HOME\bin;$env:ANDROID_HOME\platform-tools;$env:PATH"
