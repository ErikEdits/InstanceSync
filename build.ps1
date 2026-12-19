# Builds InstanceSync: runs the self test, publishes one self-contained exe and makes the installer.
# Usage:  powershell -ExecutionPolicy Bypass -File build.ps1 [-SkipTests]
param([switch]$SkipTests)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

[xml]$props = Get-Content "Directory.Build.props"
$version = $props.Project.PropertyGroup.Version
Write-Host "InstanceSync $version" -ForegroundColor Green

if (-not $SkipTests) {
    Write-Host "Self test ..." -ForegroundColor Cyan
    dotnet run --project tests/InstanceSync.SelfTest -c Release -- "$env:TEMP\instancesync-selftest"
    if ($LASTEXITCODE -ne 0) { throw "Self test failed" }
}

Write-Host "Publishing exe ..." -ForegroundColor Cyan
if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish src/InstanceSync.App/InstanceSync.App.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o publish
if ($LASTEXITCODE -ne 0) { throw "Publish failed" }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found (https://jrsoftware.org/isdl.php)" }

Write-Host "Installer ..." -ForegroundColor Cyan
& $iscc "/DAppVersion=$version" "installer\InstanceSync.iss"
if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }

Get-ChildItem dist, publish | Select-Object FullName, @{n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
