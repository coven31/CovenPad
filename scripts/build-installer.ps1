param(
    [string]$PublishDir = '',
    [string]$OutputExe = '',
    [switch]$TestRollback
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version' }
if (!$PublishDir) { $PublishDir = Join-Path $root "artifacts/publish/$version/win-x64" }
if (!$OutputExe) { $OutputExe = Join-Path $root "artifacts/release/CovenPad-$version-Setup.exe" }
$PublishDir = (Get-Item -LiteralPath $PublishDir).FullName.TrimEnd('\')
$OutputExe = [IO.Path]::GetFullPath($OutputExe)
if ($TestRollback -and [IO.Path]::GetFileName($OutputExe) -ne 'RollbackTest.exe') {
    throw 'The simulated failure build can only be called RollbackTest.exe'
}
if (!(Test-Path -LiteralPath "$PublishDir\CovenPad.exe" -PathType Leaf)) { throw 'Publish CovenPad first' }
$iscc = @(
    $env:COVENPAD_ISCC,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
if (!$iscc) { throw 'Install Inno Setup 6 (winget install JRSoftware.InnoSetup) or set COVENPAD_ISCC.' }
$dir = Split-Path $OutputExe -Parent
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$work = Join-Path $dir ('.iscc-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $list = Join-Path $work 'payload.lst'
    $names = @(Get-ChildItem -LiteralPath $PublishDir -Recurse -File -Force | ForEach-Object {
        $_.FullName.Substring($PublishDir.Length + 1)
    })
    if ($names -match '[^\x20-\x7e]' -or $names -match '\.(pdb|db|part|cer|pfx|key|pem|log|bak|tmp)$') {
        throw 'Unexpected files in publish directory'
    }
    Set-Content -LiteralPath $list -Value $names -Encoding Ascii
    $flags = @('/Q', "/DStage=$PublishDir", "/DAppVersion=$version", "/DFileList=$list", "/O$work", '/FSetup')
    if ($TestRollback) { $flags += '/DTestRollback' }
    & $iscc @flags (Join-Path $root 'installer/CovenPad.iss')
    if ($LASTEXITCODE -ne 0) { throw "ISCC exited with $LASTEXITCODE" }
    Move-Item -LiteralPath "$work\Setup.exe" -Destination $OutputExe -Force
    Write-Host "Setup: $OutputExe ($($names.Length) files)"
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
