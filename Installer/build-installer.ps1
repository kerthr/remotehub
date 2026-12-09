# Builds RemoteHub-<version>-x64.msi
#   1) publishes RemoteHub Native self-contained (no .NET needed on target machines)
#   2) packs it with WiX Toolset 5 (Russian UI)
# Usage:  powershell -ExecutionPolicy Bypass -File Installer\build-installer.ps1
$ErrorActionPreference = 'Stop'
$root    = Split-Path $PSScriptRoot -Parent
$proj    = Join-Path $root 'RemoteHub-Native\RemoteHubNative.csproj'
$appDir  = Join-Path $PSScriptRoot 'build\app'
$outDir  = Join-Path $PSScriptRoot 'out'
$dotnet  = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
$wix     = Join-Path $root '.tools\wix.exe'
if (-not (Test-Path $wix)) {
    & $dotnet tool install wix --version 5.0.2 --tool-path (Join-Path $root '.tools')
    & $wix extension add -g WixToolset.UI.wixext/5.0.2
    & $wix extension add -g WixToolset.Util.wixext/5.0.2
}

$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
Write-Host "RemoteHub $version"

if (Test-Path $appDir) { Remove-Item $appDir -Recurse -Force }
& $dotnet publish $proj -c Release -r win-x64 --self-contained true -p:DebugType=none -p:SatelliteResourceLanguages=ru%3Ben -o $appDir -v q -clp:NoSummary
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
Get-ChildItem $appDir -Filter portable.txt -Recurse | Remove-Item -Force

New-Item -ItemType Directory -Force $outDir | Out-Null
$msi = Join-Path $outDir "RemoteHub-$version-x64.msi"
Push-Location $PSScriptRoot
try {
    & $wix build RemoteHub.wxs -arch x64 -culture ru-RU `
        -ext WixToolset.UI.wixext -ext WixToolset.Util.wixext `
        -bindpath "app=$appDir" -d "Version=$version" -o $msi
    if ($LASTEXITCODE -ne 0) { throw "wix build failed" }
} finally { Pop-Location }
Remove-Item (Join-Path $outDir '*.wixpdb') -ErrorAction SilentlyContinue
"{0}  ({1:N1} MB)" -f $msi, ((Get-Item $msi).Length / 1MB)
