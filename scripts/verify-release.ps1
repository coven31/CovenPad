param(
    [string]$TempRoot = [IO.Path]::GetTempPath(),
    [string]$Published = '',
    [string]$ReleaseDir = ''
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sha256.ps1')
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version' }
if (!$Published) { $Published = Join-Path $root "artifacts/publish/$version/win-x64" }
if (!$ReleaseDir) { $ReleaseDir = Join-Path $root 'artifacts/release' }
$setup = Join-Path $ReleaseDir "CovenPad-$version-Setup.exe"
$zip = Join-Path $ReleaseDir "CovenPad-$version-win-x64.zip"
$checksums = Join-Path $ReleaseDir "CovenPad-$version-SHA256SUMS.txt"
$work = Join-Path $TempRoot ("CovenPad-check-" + [guid]::NewGuid().ToString('N'))
$installed = Join-Path $work 'Installed version'
$extracted = Join-Path $work 'Portable'

function Get-Manifest([string]$directory) {
    $directory = (Get-Item -LiteralPath $directory).FullName.TrimEnd('\')
    Get-ChildItem -LiteralPath $directory -File -Recurse -Force | ForEach-Object {
        $relative = $_.FullName.Substring($directory.Length + 1)
        if ($relative -notmatch '^unins\d{3}\.(exe|dat|msg)$') {
            [pscustomobject]@{ Path = $relative; Hash = Get-CovenPadSha256 $_.FullName }
        }
    }
}

$expected = @(Get-Manifest $Published)
$setupInfo = (Get-Item -LiteralPath $setup).VersionInfo
# Inno Setup pads the version resource strings to fixed lengths with spaces.
if ($setupInfo.ProductName.TrimEnd() -cne 'CovenPad' -or $setupInfo.CompanyName.TrimEnd() -cne 'coven31' -or
    $setupInfo.FileDescription.TrimEnd() -cne 'CovenPad Setup' -or $setupInfo.ProductVersion.TrimEnd() -ne "$version.0") {
    throw 'Unexpected installer metadata'
}
foreach ($file in 'CovenPad.exe','CovenPad.dll','CovenPad.Core.dll','CovenPad.Server.dll','CovenPad.Infrastructure.dll') {
    $info = (Get-Item -LiteralPath (Join-Path $Published $file)).VersionInfo
    if ($info.ProductName -cne 'CovenPad' -or $info.CompanyName -cne 'coven31' -or $info.ProductVersion -cne $version) {
        throw "Unexpected product metadata: $file"
    }
}
$pwa = Get-Content -LiteralPath "$Published/wwwroot/manifest.webmanifest" -Raw -Encoding UTF8 | ConvertFrom-Json
if ($pwa.name -cne 'CovenPad' -or $pwa.short_name -cne 'CovenPad') { throw 'Unexpected Home Screen name' }
if ($expected.Length -eq 0 -or $expected.Path -match '\.(pdb|db|part|cer|pfx|key|pem|tmp|log|bak)$|^uninstall\.cmd$') {
    throw 'Invalid publish directory'
}
$web = @(Get-Manifest (Join-Path $root 'src/CovenPad.Web/dist'))
$bundled = @(Get-Manifest (Join-Path $Published 'wwwroot'))
if (!($bundled.Path -contains 'index.html') -or (Compare-Object $web $bundled -Property Path,Hash)) {
    throw 'Published web client differs from dist'
}
$sums = @($setup, $zip | ForEach-Object {
    (Get-CovenPadSha256 $_) + '  ' + (Split-Path $_ -Leaf)
})
if (Compare-Object $sums @(Get-Content -LiteralPath $checksums)) { throw 'SHA-256 mismatch' }

$flags = @('/VERYSILENT','/NO_SHORTCUTS','/NOICONS','/NOCLOSEAPPLICATIONS','/NORESTART','/SUPPRESSMSGBOXES')
New-Item -ItemType Directory -Path $work | Out-Null
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extracted)
    if (Compare-Object $expected @(Get-Manifest $extracted) -Property Path,Hash) {
        throw 'Portable ZIP differs from publish directory'
    }
    $uninstaller = Join-Path $installed 'unins000.exe'
    $keep = Join-Path $installed 'wwwroot\personal.txt'
    foreach ($attempt in 1,2) {
        $process = Start-Process -FilePath $setup -ArgumentList ($flags + "/DIR=`"$installed`"") -PassThru -Wait
        if ($process.ExitCode -ne 0) { throw "Installer failed: $($process.ExitCode)" }
        if (!(Test-Path -LiteralPath $uninstaller)) { throw 'Uninstaller is missing' }
        $actual = @(Get-Manifest $installed | Where-Object Path -ne 'wwwroot\personal.txt')
        if (Compare-Object $expected $actual -Property Path,Hash) { throw 'Installed files differ from publish directory' }
        if ($attempt -eq 1) {
            [IO.File]::WriteAllText($keep, 'keep')
            [IO.File]::WriteAllText((Join-Path $installed 'wwwroot\index.html'), 'replace on upgrade')
        }
    }
    $process = Start-Process -FilePath $uninstaller -ArgumentList $flags -PassThru -Wait
    if ($process.ExitCode -ne 0) { throw "Uninstaller failed: $($process.ExitCode)" }
    if ([IO.File]::ReadAllText($keep) -ne 'keep' -or
        @(Get-ChildItem -LiteralPath $installed -Recurse -Force -File).Length -ne 1) {
        throw 'Uninstall must leave only the unrelated test file'
    }
    Write-Host "CovenPad $version verified: checksums, $($expected.Count) files, fresh install, upgrade, removal and retained data." -ForegroundColor Green
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
