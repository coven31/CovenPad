# Build in a private staging directory. Promote the complete verified release as one set.
param([switch]$BrowserTests)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sha256.ps1')
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version' }
$web = Join-Path $root 'src/CovenPad.Web'
if ((Get-Content "$web/package.json" -Raw | ConvertFrom-Json).version -ne $version) { throw 'Web version mismatch' }
$artifacts = Join-Path $root 'artifacts'
$stage = Join-Path $artifacts ('.stage-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $stage 'win-x64'
$zip = Join-Path $stage "CovenPad-$version-win-x64.zip"
$installer = Join-Path $stage "CovenPad-$version-Setup.exe"
$manifest = Join-Path $stage "CovenPad-$version-SHA256SUMS.txt"
$publishParent = Join-Path $artifacts "publish/$version"
$releases = Join-Path $artifacts 'release'
$lock = $null

Push-Location $root
try {
    New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
    $lock = [IO.FileStream]::new((Join-Path $artifacts '.build.lock'), [IO.FileMode]::OpenOrCreate,
        [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
    New-Item -ItemType Directory -Path $stage | Out-Null
    dotnet restore CovenPad.sln --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed' }

    Push-Location $web
    try {
        npm ci --no-audit --no-fund --ignore-scripts
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' }
        foreach ($script in 'lint','typecheck','test:run','build') {
            npm run $script
            if ($LASTEXITCODE -ne 0) { throw "npm run $script failed" }
        }
        if ($BrowserTests) {
            dotnet build "$root/tests/CovenPad.BrowserHost" --configuration Release --no-restore
            if ($LASTEXITCODE -ne 0) { throw 'Browser test host build failed' }
            node node_modules/@playwright/test/cli.js install --only-shell chromium webkit
            if ($LASTEXITCODE -ne 0) { throw 'Browser installation failed' }
            $previousHost = $env:COVENPAD_BROWSER_HOST
            try {
                $env:COVENPAD_BROWSER_HOST = '1'
                npm run test:e2e
                if ($LASTEXITCODE -ne 0) { throw 'Browser tests failed' }
            } finally { $env:COVENPAD_BROWSER_HOST = $previousHost }
        }
    } finally { Pop-Location }

    dotnet test CovenPad.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Release tests failed' }
    dotnet publish src/CovenPad.Desktop/CovenPad.Desktop.csproj -c Release -r win-x64 --self-contained true `
        --no-restore -p:PublishSingleFile=false -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -o $app
    if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed' }
    & (Join-Path $PSScriptRoot 'add-notices.ps1') -Published $app
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    & (Join-Path $PSScriptRoot 'build-installer.ps1') -PublishDir $app -OutputExe $installer
    $zip, $installer | ForEach-Object {
        (Get-CovenPadSha256 $_) + '  ' + (Split-Path $_ -Leaf)
    } | Set-Content -LiteralPath $manifest -Encoding Ascii
    & (Join-Path $PSScriptRoot 'test-installer.ps1')
    & (Join-Path $PSScriptRoot 'verify-release.ps1') -Published $app -ReleaseDir $stage

    New-Item -ItemType Directory -Force -Path $publishParent,$releases | Out-Null
    $saved = Join-Path $artifacts ("backups/$version-" + [guid]::NewGuid().ToString('N'))
    $undo = [Collections.Stack]::new()
    try {
        foreach ($file in $app,$zip,$installer,$manifest) {
            $name = Split-Path $file -Leaf
            $target = if ($file -eq $app) { Join-Path $publishParent $name } else { Join-Path $releases $name }
            if (Test-Path -LiteralPath $target) {
                New-Item -ItemType Directory -Force -Path $saved | Out-Null
                $previous = Join-Path $saved $name
                Move-Item -LiteralPath $target -Destination $previous
                $undo.Push(@{ From = $previous; To = $target })
            }
            Move-Item -LiteralPath $file -Destination $target
            $undo.Push(@{ From = $target; To = $file })
        }
    } catch {
        foreach ($item in $undo) { Move-Item -LiteralPath $item.From -Destination $item.To -ErrorAction Continue }
        throw
    }
    Write-Host "CovenPad $version verified: $releases" -ForegroundColor Green
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    if ($lock) { $lock.Dispose() }
    Pop-Location
}
