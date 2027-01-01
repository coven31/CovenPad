# start.ps1 — build if needed and launch CovenPad
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root "src/CovenPad.Desktop/bin/Debug/net10.0-windows10.0.19041.0/CovenPad.exe"
$webDist = Join-Path $root "src/CovenPad.Web/dist/index.html"

if (-not (Test-Path $webDist)) {
    Write-Host "Frontend not built. Running frontend build..." -ForegroundColor Yellow
    Set-Location "$root/src/CovenPad.Web"
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "Frontend build failed" }
    Set-Location $root
}

dotnet build (Join-Path $root "src/CovenPad.Desktop/CovenPad.Desktop.csproj") -c Debug --verbosity quiet -p:RestoreLockedMode=true
if ($LASTEXITCODE -ne 0) { throw "Desktop build failed" }

Write-Host "Starting CovenPad..." -ForegroundColor Green
Start-Process -FilePath $exe
