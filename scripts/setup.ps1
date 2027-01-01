# setup.ps1 — restore, frontend build, dotnet build
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

Write-Host "== CovenPad setup ==" -ForegroundColor Cyan

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "dotnet не найден" }
if (-not (Get-Command npm -ErrorAction SilentlyContinue)) { throw "npm не найден" }

Write-Host "[1/4] dotnet restore..." -ForegroundColor Yellow
dotnet restore CovenPad.sln --locked-mode
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed" }

Write-Host "[2/4] npm ci (frontend)..." -ForegroundColor Yellow
Set-Location "$root/src/CovenPad.Web"
npm ci --ignore-scripts --no-audit --no-fund
if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }

Write-Host "[3/4] npm run build (frontend)..." -ForegroundColor Yellow
npm run build
if ($LASTEXITCODE -ne 0) { throw "frontend build failed" }
Set-Location $root

Write-Host "[4/4] dotnet build..." -ForegroundColor Yellow
dotnet build CovenPad.sln -c Debug --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }

Write-Host "Setup completed successfully." -ForegroundColor Green
