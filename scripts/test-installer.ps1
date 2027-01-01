# No real registration, no live app and no production directory.
param([string]$TempRoot = [IO.Path]::GetTempPath())
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $TempRoot ("CovenPad-rollback-" + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $work 'payload'
$target = Join-Path $work 'previous version'
$setup = Join-Path $work 'RollbackTest.exe'
$testFiles = @('CovenPad.exe','CovenPad.dll','CovenPad.Core.dll','CovenPad.Infrastructure.dll',
    'CovenPad.Server.dll','wwwroot\index.html')
New-Item -ItemType Directory -Path $work | Out-Null
try {
    foreach ($dir in $payload,$target) {
        New-Item -ItemType Directory -Force -Path "$dir\wwwroot" | Out-Null
        foreach ($name in $testFiles) { [IO.File]::WriteAllText("$dir\$name", "$dir $name") }
    }
    [IO.File]::WriteAllText("$target\personal.txt", 'untouched')
    [IO.File]::WriteAllText("$target\blocked", 'this is a file')
    & (Join-Path $PSScriptRoot 'build-installer.ps1') -PublishDir $payload -OutputExe $setup -TestRollback
    $silent = @('/VERYSILENT','/NO_SHORTCUTS','/NOICONS','/NORESTART','/SUPPRESSMSGBOXES')
    $foreign = Join-Path $work 'other application'
    New-Item -ItemType Directory -Path $foreign | Out-Null
    $scriptText = [IO.File]::ReadAllLines((Join-Path $root 'installer/CovenPad.iss'))
    foreach ($language in 'english','russian') {
        $otherName = if ($language -eq 'english') { 'OtherApp.exe' } else { 'CovenPad.dll' }
        $other = Join-Path $foreign $otherName
        [IO.File]::WriteAllText($other, 'unrelated software')
        $flags = $silent + @("/LANG=$language", "/DIR=`"$foreign`"", "/LOG=`"$work\$language.log`"")
        $process = Start-Process -FilePath $setup -ArgumentList $flags -Wait -PassThru
        $message = ($scriptText | Where-Object { $_.StartsWith("$language.OtherSoftware=") }) -split '=', 2
        $log = [IO.File]::ReadAllText("$work\$language.log")
        if ($process.ExitCode -ne 7 -or !$message[1] -or !$log.Contains($message[1])) {
            Get-Content -LiteralPath "$work\$language.log" -Tail 10
            throw "Installer did not report a localized conflict in $language (exit $($process.ExitCode))"
        }
        if ([IO.File]::ReadAllText($other) -ne 'unrelated software' -or
            @(Get-ChildItem -LiteralPath $foreign -Force).Length -ne 1) { throw 'Existing software changed' }
        Remove-Item -LiteralPath $other
    }
    Write-Host 'Installer preserved unrelated software and explained the conflict in English and Russian.'
    $flags = $silent + @("/DIR=`"$target`"", "/LOG=`"$work\rollback.log`"")
    $process = Start-Process -FilePath $setup -ArgumentList $flags -Wait -PassThru
    if ($process.ExitCode -eq 0 -or !(Select-String -Quiet -SimpleMatch 'Simulated update failure' -LiteralPath "$work\rollback.log")) {
        Get-Content -LiteralPath "$work\rollback.log" -Tail 18
        throw "Installer did not exercise the simulated update failure: $($process.ExitCode)"
    }
    foreach ($name in $testFiles) {
        if ([IO.File]::ReadAllText("$target\$name") -ne "$target $name") { throw "Rollback lost $name" }
    }
    if ([IO.File]::ReadAllText("$target\personal.txt") -ne 'untouched') { throw 'User file changed' }
    if (@(Get-ChildItem -LiteralPath $target -Recurse -File -Force).Length -ne $testFiles.Length + 2) {
        throw 'Rollback left files from the unsuccessful update'
    }
    Write-Host 'Installer rollback preserved the previous version and the unrelated file.'
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
