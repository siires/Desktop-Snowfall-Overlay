param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$outDir = Join-Path $root "build"
$outExe = Join-Path $outDir "DesktopSnowfallOverlay.exe"
$iconPath = Join-Path $outDir "app.ico"

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# Locate Roslyn csc.exe (fallback to .NET Framework csc.exe if needed)
$roslynCsc = "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
$fxCsc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (Test-Path $roslynCsc) {
    $csc = $roslynCsc
} elseif (Test-Path $fxCsc) {
    $csc = $fxCsc
} else {
    throw "No C# compiler found."
}

# Generate minimalist snowflake .ico
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 32, 32
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)
$bgBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(230, 28, 42, 62))
$g.FillEllipse($bgBrush, 1, 1, 30, 30)
$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(245, 250, 255)), 2.2
$pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$cx = 16.0; $cy = 16.0; $r = 12.0
for ($k = 0; $k -lt 6; $k++) {
    $a = $k * ([Math]::PI / 3.0) - ([Math]::PI / 2.0)
    $x2 = $cx + [Math]::Cos($a) * $r
    $y2 = $cy + [Math]::Sin($a) * $r
    $g.DrawLine($pen, [float]$cx, [float]$cy, [float]$x2, [float]$y2)
    $bx = $cx + [Math]::Cos($a) * $r * 0.58
    $by = $cy + [Math]::Sin($a) * $r * 0.58
    $br = $r * 0.28
    $g.DrawLine($pen, [float]$bx, [float]$by, [float]($bx + [Math]::Cos($a - 0.62) * $br), [float]($by + [Math]::Sin($a - 0.62) * $br))
    $g.DrawLine($pen, [float]$bx, [float]$by, [float]($bx + [Math]::Cos($a + 0.62) * $br), [float]($by + [Math]::Sin($a + 0.62) * $br))
}
$g.Dispose(); $pen.Dispose(); $bgBrush.Dispose()

# Save as valid PNG-embedded 32x32 .ico
$pngStream = New-Object System.IO.MemoryStream
$bmp.Save($pngStream, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = $pngStream.ToArray()
$pngStream.Dispose()
$bmp.Dispose()

$fs = [System.IO.File]::Open($iconPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0)      # Reserved
$bw.Write([uint16]1)      # Type: Icon
$bw.Write([uint16]1)      # Count
$bw.Write([byte]32)       # Width
$bw.Write([byte]32)       # Height
$bw.Write([byte]0)        # ColorCount
$bw.Write([byte]0)        # Reserved
$bw.Write([uint16]1)      # Planes
$bw.Write([uint16]32)     # BitCount
$bw.Write([uint32]$pngBytes.Length)
$bw.Write([uint32]22)     # Offset
$bw.Write($pngBytes)
$bw.Dispose()
$fs.Dispose()

$fxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpfDir = Join-Path $fxDir "WPF"
$sources = Get-ChildItem -Path (Join-Path $root "src") -Filter "*.cs" -Recurse | ForEach-Object { $_.FullName }

$args = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/unsafe+",
    "/out:$outExe",
    "/win32manifest:$(Join-Path $root 'app.manifest')",
    "/win32icon:$iconPath",
    "/reference:$fxDir\System.dll",
    "/reference:$fxDir\System.Core.dll",
    "/reference:$fxDir\System.Drawing.dll",
    "/reference:$fxDir\System.Windows.Forms.dll",
    "/reference:$fxDir\System.Runtime.Serialization.dll",
    "/reference:$fxDir\System.Xml.dll",
    "/reference:$wpfDir\WindowsBase.dll",
    "/reference:$wpfDir\PresentationCore.dll"
)

if ($Configuration -eq "Debug") {
    $args += "/debug+"
} else {
    $args += "/optimize+"
}

$args += $sources

Write-Host "Compiling DesktopSnowfallOverlay ($Configuration)..."
& $csc @args
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

# Copy background audio tracks from project root to build output
Get-ChildItem -Path $root -File | Where-Object { $_.Extension -in ".m4a", ".mp3", ".wav", ".wma" } | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $outDir $_.Name) -Force
}

Write-Host "Build succeeded: $outExe"
