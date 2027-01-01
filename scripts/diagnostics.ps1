# diagnostics.ps1 — read-only diagnostics; does NOT change network/firewall/processes
$root = Split-Path $PSScriptRoot -Parent

Write-Host "== CovenPad diagnostics ==" -ForegroundColor Cyan

Write-Host "-- .NET SDK --" -ForegroundColor Yellow
dotnet --version

Write-Host "-- Local IPv4 addresses --" -ForegroundColor Yellow
Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.PrefixOrigin -ne 'WellKnown' } | Select-Object IPAddress, InterfaceAlias | Format-Table -AutoSize

Write-Host "-- CovenPad process --" -ForegroundColor Yellow
Get-Process CovenPad -ErrorAction SilentlyContinue | Select-Object Id, StartTime

Write-Host "-- Health endpoint (if running) --" -ForegroundColor Yellow
try { Invoke-RestMethod -Uri http://127.0.0.1:47892/health -TimeoutSec 3 } catch { Write-Host "Server not responding on 47892" }

Write-Host "-- Frontend bundle --" -ForegroundColor Yellow
$bundle = Join-Path $root "src/CovenPad.Desktop/bin/Debug/net10.0-windows10.0.19041.0/wwwroot/index.html"
if (Test-Path $bundle) { Write-Host "Found: $bundle" } else { Write-Host "Missing frontend bundle" }

Write-Host "-- App data dir --" -ForegroundColor Yellow
$dataDir = "$env:LOCALAPPDATA/CovenPad"
if (Test-Path $dataDir) { Write-Host "Exists: $dataDir" } else { Write-Host "Missing: $dataDir" }
Write-Host "Logs: $dataDir/Logs" -ForegroundColor Green
