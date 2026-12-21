#Requires -Version 7.2
<#
.SYNOPSIS
    Draws RDPlex's MSIX package logos and its Microsoft Store logos from the application icon (src\RDPlex\Assets\RDCM.ico).

.DESCRIPTION
    The icon is a flat design: a blue rounded square with a white monitor and a light blue bar. This script redraws those
    shapes with GDI+ at each size, using the geometry and colours measured from the icon's 256 × 256 frame, so large logos
    stay sharp instead of being scaled up. Target sizes the icon has a frame for (16, 20, 24, 32, 40, 48, 64, 256) are
    copied from it unchanged. Every run first compares the redrawn 256 × 256 icon with the icon's own frame and fails when
    they differ by more than an anti-aliasing margin, so the drawing can't drift from the icon. -CheckOnly stops there.

    -PackageDir: the logos the package manifest names (installer\msix\AppxManifest.xml), with scale and target-size
    qualifiers for makepri.
    -StoreDir: the listing images for Partner Center (store\logos): a 300 × 300 Store logo, 1:1 box art and 2:3 poster art.
#>
param(
    [string]$PackageDir,
    [string]$StoreDir,
    [switch]$CheckOnly
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$iconPath = Join-Path $repoRoot 'src\RDPlex\Assets\RDCM.ico'

# Colours measured from the icon's 256 × 256 frame.
$Blue = [System.Drawing.Color]::FromArgb(255, 46, 107, 209)
$Bar = [System.Drawing.Color]::FromArgb(255, 191, 216, 255)
$White = [System.Drawing.Color]::White

function New-RoundedRectangle([single]$X, [single]$Y, [single]$Width, [single]$Height, [single]$Radius) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = 2 * $Radius
    $path.AddArc($X, $Y, $d, $d, 180, 90)
    $path.AddArc($X + $Width - $d, $Y, $d, $d, 270, 90)
    $path.AddArc($X + $Width - $d, $Y + $Height - $d, $d, $d, 0, 90)
    $path.AddArc($X, $Y + $Height - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

# Draws the icon into a square of $Size pixels at ($Left, $Top), on the icon's 256-unit grid. -GlyphOnly leaves out the plate.
function Add-RdcmIcon([System.Drawing.Graphics]$Graphics, [single]$Left, [single]$Top, [single]$Size, [switch]$GlyphOnly) {
    $state = $Graphics.Save()
    $blueBrush = [System.Drawing.SolidBrush]::new($Blue)
    $whiteBrush = [System.Drawing.SolidBrush]::new($White)
    $barBrush = [System.Drawing.SolidBrush]::new($Bar)
    $pen = [System.Drawing.Pen]::new($White, 24)
    try {
        $Graphics.TranslateTransform($Left, $Top)
        $Graphics.ScaleTransform($Size / 256, $Size / 256)
        if (-not $GlyphOnly) {
            $plate = New-RoundedRectangle 0 0 256 256 56
            $Graphics.FillPath($blueBrush, $plate); $plate.Dispose()
        }
        # Monitor: a 24-unit outline whose centre line is a 136 × 88 rectangle with 16-unit corners.
        $outline = New-RoundedRectangle 60 68 136 88 16
        $Graphics.DrawPath($pen, $outline); $outline.Dispose()
        $screen = New-RoundedRectangle 88 102 80 20 10
        $Graphics.FillPath($barBrush, $screen); $screen.Dispose()
        $Graphics.FillRectangle($whiteBrush, 116, 166, 24, 28)
        $base = New-RoundedRectangle 80 192 96 20 10
        $Graphics.FillPath($whiteBrush, $base); $base.Dispose()
    }
    finally {
        $pen.Dispose(); $blueBrush.Dispose(); $whiteBrush.Dispose(); $barBrush.Dispose()
        $Graphics.Restore($state)
    }
}

function New-Canvas([int]$Width, [int]$Height) {
    $bitmap = [System.Drawing.Bitmap]::new($Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $graphics.Clear([System.Drawing.Color]::Transparent)
    return $bitmap, $graphics
}

function Save-Png([System.Drawing.Bitmap]$Bitmap, [string]$Path) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    $Bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
}

# A square logo: the icon filling $Size, or centred at $Fraction of a transparent square.
function Save-SquareLogo([int]$Size, [string]$Path, [double]$Fraction = 1.0) {
    $bitmap, $graphics = New-Canvas $Size $Size
    try {
        $inner = [single]($Size * $Fraction)
        Add-RdcmIcon $graphics (($Size - $inner) / 2) (($Size - $inner) / 2) $inner
        Save-Png $bitmap $Path
    }
    finally { $graphics.Dispose(); $bitmap.Dispose() }
}

function Save-WideLogo([int]$Width, [int]$Height, [string]$Path) {
    $bitmap, $graphics = New-Canvas $Width $Height
    try {
        $inner = [single]($Height * 0.66)
        Add-RdcmIcon $graphics (($Width - $inner) / 2) (($Height - $inner) / 2) $inner
        Save-Png $bitmap $Path
    }
    finally { $graphics.Dispose(); $bitmap.Dispose() }
}

# Store art: the white glyph on a full-bleed blue background, with the name under it on poster art.
function Save-StoreArt([int]$Width, [int]$Height, [string]$Path, [switch]$WithName) {
    $bitmap, $graphics = New-Canvas $Width $Height
    try {
        $graphics.Clear($Blue)
        $glyph = [single]([Math]::Min($Width, $Height) * 0.72)
        $top = if ($WithName) { ($Height - $glyph) / 2 - $Height * 0.08 } else { ($Height - $glyph) / 2 }
        Add-RdcmIcon $graphics (($Width - $glyph) / 2) $top $glyph -GlyphOnly
        if ($WithName) {
            $font = [System.Drawing.Font]::new('Segoe UI Semibold', [single]($Width * 0.13), [System.Drawing.GraphicsUnit]::Pixel)
            $brush = [System.Drawing.SolidBrush]::new($White)
            $format = [System.Drawing.StringFormat]::new()
            $format.Alignment = [System.Drawing.StringAlignment]::Center
            try {
                $area = [System.Drawing.RectangleF]::new(0, $top + $glyph * 0.92, $Width, $Height * 0.2)
                $graphics.DrawString('RDPlex', $font, $brush, $area, $format)
            }
            finally { $font.Dispose(); $brush.Dispose(); $format.Dispose() }
        }
        Save-Png $bitmap $Path
    }
    finally { $graphics.Dispose(); $bitmap.Dispose() }
}

# The icon's own PNG frames, by pixel size.
function Get-IconFrames {
    $bytes = [IO.File]::ReadAllBytes($iconPath)
    $count = [BitConverter]::ToUInt16($bytes, 4)
    $frames = @{}
    for ($i = 0; $i -lt $count; $i++) {
        $entry = 6 + 16 * $i
        $size = if ($bytes[$entry] -eq 0) { 256 } else { [int]$bytes[$entry] }
        $length = [BitConverter]::ToInt32($bytes, $entry + 8)
        $offset = [BitConverter]::ToInt32($bytes, $entry + 12)
        $frames[$size] = [byte[]]$bytes[$offset..($offset + $length - 1)]
        # Package images must be PNG; an icon frame can also be a bitmap, which would make a broken .png.
        if ([BitConverter]::ToString($frames[$size], 0, 8) -ne '89-50-4E-47-0D-0A-1A-0A') { throw "The $size x $size frame of Assets\RDCM.ico isn't PNG." }
    }
    return $frames
}

function Test-Drawing {
    $frames = Get-IconFrames
    if (-not $frames.ContainsKey(256)) { throw 'Assets\RDCM.ico has no 256 x 256 frame.' }
    $stream = [IO.MemoryStream]::new($frames[256])
    $original = [System.Drawing.Bitmap]::new($stream)
    $drawn, $graphics = New-Canvas 256 256
    try {
        Add-RdcmIcon $graphics 0 0 256
        $total = 0.0; $worst = 0.0
        for ($y = 0; $y -lt 256; $y++) {
            for ($x = 0; $x -lt 256; $x++) {
                $a = $original.GetPixel($x, $y); $b = $drawn.GetPixel($x, $y)
                # Premultiplied colour, so fully transparent pixels of different colours count as equal.
                $d = [Math]::Abs($a.A - $b.A)
                $d = [Math]::Max($d, [Math]::Abs($a.R * $a.A - $b.R * $b.A) / 255)
                $d = [Math]::Max($d, [Math]::Abs($a.G * $a.A - $b.G * $b.A) / 255)
                $d = [Math]::Max($d, [Math]::Abs($a.B * $a.A - $b.B * $b.A) / 255)
                $total += $d; if ($d -gt $worst) { $worst = $d }
            }
        }
        $mean = $total / 65536
        Write-Output ("Redrawn icon vs the 256 x 256 frame of Assets\RDCM.ico: mean difference {0:N2} of 255, largest {1:N0}." -f $mean, $worst)
        if ($mean -gt 2.0) { throw "The redrawn icon differs from Assets\RDCM.ico (mean $([Math]::Round($mean, 2)), limit 2.0)." }
    }
    finally { $graphics.Dispose(); $drawn.Dispose(); $original.Dispose(); $stream.Dispose() }
}

Test-Drawing
if ($CheckOnly) { exit 0 }

if ($PackageDir) {
    New-Item -ItemType Directory -Force -Path $PackageDir | Out-Null
    foreach ($scale in 100, 125, 150, 200, 400) {
        $factor = $scale / 100
        Save-SquareLogo ([int][Math]::Round(150 * $factor)) (Join-Path $PackageDir "Square150x150Logo.scale-$scale.png") 0.66
        Save-SquareLogo ([int][Math]::Round(44 * $factor)) (Join-Path $PackageDir "Square44x44Logo.scale-$scale.png")
        Save-SquareLogo ([int][Math]::Round(50 * $factor)) (Join-Path $PackageDir "StoreLogo.scale-$scale.png")
        Save-WideLogo ([int][Math]::Round(310 * $factor)) ([int][Math]::Round(150 * $factor)) (Join-Path $PackageDir "Wide310x150Logo.scale-$scale.png")
    }
    # Taskbar, Start and File Explorer sizes. The icon carries its own plate, so the unplated forms are the same picture.
    $frames = Get-IconFrames
    foreach ($target in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256) {
        foreach ($suffix in '', '_altform-unplated', '_altform-lightunplated') {
            $path = Join-Path $PackageDir "Square44x44Logo.targetsize-$target$suffix.png"
            if ($frames.ContainsKey($target)) { [IO.File]::WriteAllBytes($path, $frames[$target]) }
            else { Save-SquareLogo $target $path }
        }
    }
    Write-Output "$(@(Get-ChildItem -LiteralPath $PackageDir -Filter '*.png').Count) package logos in $PackageDir."
}

if ($StoreDir) {
    New-Item -ItemType Directory -Force -Path $StoreDir | Out-Null
    Save-SquareLogo 300 (Join-Path $StoreDir 'store-logo-300x300.png')
    Save-StoreArt 1080 1080 (Join-Path $StoreDir 'box-art-1080x1080.png')
    Save-StoreArt 2160 2160 (Join-Path $StoreDir 'box-art-2160x2160.png')
    Save-StoreArt 720 1080 (Join-Path $StoreDir 'poster-art-720x1080.png') -WithName
    Save-StoreArt 1440 2160 (Join-Path $StoreDir 'poster-art-1440x2160.png') -WithName
    Write-Output "$(@(Get-ChildItem -LiteralPath $StoreDir -Filter '*.png').Count) Store images in $StoreDir."
}
