param([Parameter(Mandatory)][string]$Published)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$web = Join-Path $root 'src/CovenPad.Web'
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
$notices = Join-Path $Published 'notices'
New-Item -ItemType Directory -Path $notices | Out-Null
foreach ($file in 'LICENSE','THIRD_PARTY.md','SECURITY.md') {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $Published
}
$deps = Get-Content -LiteralPath "$Published/CovenPad.deps.json" -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($package in $deps.libraries.PSObject.Properties.Name) {
    if ($package -notmatch '^(runtimepack\.Microsoft\.(NETCore|WindowsDesktop|AspNetCore)\.App\.Runtime\.win-x64|CommunityToolkit.Mvvm|NAudio)/') { continue }
    $name = $package -replace '^runtimepack\.', ''
    $folder = Join-Path $nuget $name.ToLowerInvariant()
    $found = @(Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(license|third-party-notices|thirdpartynotices)(\..*)?$')
    if (!$found) { throw "Missing notices: $package" }
    foreach ($notice in $found) {
        Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $notices (($name -replace '/','-') + '-' + $notice.Name))
    }
}
Copy-Item -LiteralPath "$web/node_modules/playwright/LICENSE" -Destination "$notices/Apache-2.0.txt"
node (Join-Path $PSScriptRoot 'web-notices.mjs') $web "$notices/web.txt"
if ($LASTEXITCODE -ne 0) { throw 'Could not collect web notices' }
