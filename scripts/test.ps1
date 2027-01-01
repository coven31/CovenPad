# test.ps1 — run all mandatory checks; non-zero exit on failure
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$failed = $false

Write-Host "== CovenPad tests ==" -ForegroundColor Cyan

Write-Host "[1/4] dotnet test..." -ForegroundColor Yellow
dotnet restore CovenPad.sln --locked-mode
if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed' }
dotnet test CovenPad.sln -c Debug --no-restore
if ($LASTEXITCODE -ne 0) { $failed = $true }

Write-Host "[2/4] frontend typecheck..." -ForegroundColor Yellow
Set-Location "$root/src/CovenPad.Web"
npm run lint
if ($LASTEXITCODE -ne 0) { $failed = $true }
npm run typecheck
if ($LASTEXITCODE -ne 0) { $failed = $true }

Write-Host "[3/4] frontend unit tests (vitest)..." -ForegroundColor Yellow
npm run test:run
if ($LASTEXITCODE -ne 0) { $failed = $true }

Write-Host "[4/4] frontend build..." -ForegroundColor Yellow
npm run build
if ($LASTEXITCODE -ne 0) { $failed = $true }
Set-Location $root

if ($failed) { Write-Host "TESTS FAILED" -ForegroundColor Red; exit 1 }
Write-Host "All tests passed." -ForegroundColor Green
exit 0
