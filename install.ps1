# Installs the screensaver for the current user (no admin needed):
#  - publishes (unless -SkipBuild) to dist\StashScreensaver.scr
#  - copies it to %LOCALAPPDATA%\StashScreensaver
#  - registers it as the active Windows screensaver via HKCU
param(
    [switch]$SkipBuild,
    [int]$TimeoutMinutes = 0   # 0 = leave the current idle timeout unchanged
)
$ErrorActionPreference = 'Stop'

$scr = Join-Path $PSScriptRoot 'dist\StashScreensaver.scr'
if (-not $SkipBuild -or -not (Test-Path $scr)) {
    & (Join-Path $PSScriptRoot 'publish.ps1')
    if (-not (Test-Path $scr)) { throw "publish did not produce $scr" }
}

$destDir = Join-Path $env:LOCALAPPDATA 'StashScreensaver'
New-Item -ItemType Directory -Force $destDir | Out-Null
$dest = Join-Path $destDir 'StashScreensaver.scr'
Copy-Item $scr $dest -Force

# Register as the active screensaver (HKCU works from any path — System32 not required).
Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'SCRNSAVE.EXE' -Value $dest
Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'ScreenSaveActive' -Value '1'
if ($TimeoutMinutes -gt 0) {
    Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'ScreenSaveTimeOut' -Value ([string]($TimeoutMinutes * 60))
}

Write-Host ""
Write-Host "Installed: $dest" -ForegroundColor Green
Write-Host "Set as the active screensaver for the current user." -ForegroundColor Green
if ($TimeoutMinutes -gt 0) { Write-Host "Idle timeout: $TimeoutMinutes minute(s)." -ForegroundColor Green }
Write-Host "Configure via Windows Screen Saver Settings, or run: `"$dest`" /c" -ForegroundColor Gray
