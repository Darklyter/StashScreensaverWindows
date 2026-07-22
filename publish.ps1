# Builds a self-contained, single-file Windows screensaver (.scr).
# Output: dist\StashScreensaver.scr  (no .NET runtime needed on the target PC)
$ErrorActionPreference = 'Stop'

$proj = Join-Path $PSScriptRoot 'src\StashScreensaver\StashScreensaver.csproj'
$out  = Join-Path $PSScriptRoot 'dist'

Write-Host "Publishing self-contained single-file build..." -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $out

$exe = Join-Path $out 'StashScreensaver.exe'
$scr = Join-Path $out 'StashScreensaver.scr'
if (-not (Test-Path $exe)) { throw "Publish did not produce $exe" }
if (Test-Path $scr) { Remove-Item $scr -Force }
Rename-Item $exe $scr

Write-Host ""
Write-Host "Built screensaver: $scr" -ForegroundColor Green
Write-Host "To install: right-click the .scr -> Install, or copy it to C:\Windows\System32," -ForegroundColor Gray
Write-Host "then pick 'Stash Screensaver' in Windows Screen Saver Settings." -ForegroundColor Gray
