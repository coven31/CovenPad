# Regenerate web icons from the transparent desktop master.
# The desktop PNG/ICO are the source of truth; no black background is added here.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path $PSScriptRoot -Parent
$masterPath = Join-Path $root 'src/CovenPad.Desktop/Resources/CovenPad.png'
$icoPath = Join-Path $root 'src/CovenPad.Desktop/Resources/CovenPad.ico'
$webRoot = Join-Path $root 'src/CovenPad.Web/public'
$iconsDir = Join-Path $webRoot 'icons'

if (-not (Test-Path $masterPath)) { throw "Master icon not found: $masterPath" }
if (-not (Test-Path $icoPath)) { throw "ICO not found: $icoPath" }
New-Item -ItemType Directory -Force -Path $iconsDir | Out-Null

$master = [System.Drawing.Image]::FromFile($masterPath)
try {
    function Save-Icon([int]$size, [string]$path) {
        $bmp = New-Object System.Drawing.Bitmap($size, $size)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.Clear([System.Drawing.Color]::Transparent)
            $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
            $g.DrawImage($master, 0, 0, $size, $size)
            $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            $g.Dispose()
            $bmp.Dispose()
        }
        Write-Output "saved $path"
    }

    Save-Icon 512 (Join-Path $iconsDir 'icon-512.png')
    Save-Icon 192 (Join-Path $iconsDir 'icon-192.png')
    Save-Icon 180 (Join-Path $iconsDir 'apple-touch-icon.png')
}
finally {
    $master.Dispose()
}

Copy-Item $icoPath (Join-Path $webRoot 'favicon.ico') -Force
Write-Output "saved $(Join-Path $webRoot 'favicon.ico')"
