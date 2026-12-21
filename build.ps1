# Compila o Taskbar Studio usando o compilador C# que ja vem no Windows (.NET Framework 4.8).
# Uso:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$root   = $PSScriptRoot
$src    = Join-Path $root 'src'
$assets = Join-Path $root 'assets'
$dist   = Join-Path $root 'dist'
$fw     = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf    = Join-Path $fw 'WPF'
$csc    = Join-Path $fw 'csc.exe'

if (-not (Test-Path $csc)) { throw "csc.exe nao encontrado em $fw (.NET Framework 4.8 e necessario)." }
New-Item -ItemType Directory -Force $assets, $dist | Out-Null

# ---------- Icone (gerado por codigo, PNG dentro de .ico) ----------
$ico = Join-Path $assets 'app.ico'
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = $r * 2
        $p.AddArc($x, $y, $d, $d, 180, 90)
        $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
        $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
        $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
        $p.CloseFigure()
        return $p
    }
    function New-IconBitmap([int]$size) {
        $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $g.InterpolationMode = 'HighQualityBicubic'
        $s = $size / 256.0
        $g.ScaleTransform($s, $s)
        $rect = New-Object System.Drawing.Rectangle 0, 0, 256, 256
        $c1 = [System.Drawing.Color]::FromArgb(255, 91, 141, 239)
        $c2 = [System.Drawing.Color]::FromArgb(255, 168, 85, 247)
        $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $c1, $c2, 45
        $g.FillPath($bg, (New-RoundRect 8 8 240 240 58))
        $win = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(110, 255, 255, 255))
        $g.FillPath($win, (New-RoundRect 58 50 140 94 16))
        $bar = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(245, 255, 255, 255))
        $g.FillPath($bar, (New-RoundRect 34 164 188 52 20))
        $dots = @(
            [System.Drawing.Color]::FromArgb(255, 76, 194, 255),
            [System.Drawing.Color]::FromArgb(255, 245, 158, 11),
            [System.Drawing.Color]::FromArgb(255, 168, 85, 247)
        )
        for ($i = 0; $i -lt 3; $i++) {
            $b = New-Object System.Drawing.SolidBrush $dots[$i]
            $g.FillPath($b, (New-RoundRect (86 + $i * 32) 176 26 28 7))
        }
        $g.Dispose()
        return $bmp
    }
    $sizes = 16, 20, 24, 32, 40, 48, 64, 256
    $pngs = foreach ($sz in $sizes) {
        $bmp = New-IconBitmap $sz
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        , $ms.ToArray()
    }
    $out = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $out
    $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]; $dim = if ($sz -ge 256) { 0 } else { $sz }
        $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([UInt16]1); $bw.Write([UInt16]32)
        $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
        $offset += $pngs[$i].Length
    }
    foreach ($p in $pngs) { $bw.Write($p) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($ico, $out.ToArray())
    Write-Host "Icone gerado: $ico"
}

# ---------- Compilacao ----------
$exe = Join-Path $dist 'TaskbarStudio.exe'
$refs = @(
    "$wpf\PresentationFramework.dll", "$wpf\PresentationCore.dll", "$wpf\WindowsBase.dll",
    "$fw\System.Xaml.dll", "$fw\System.Windows.Forms.dll", "$fw\System.Drawing.dll",
    "$fw\System.dll", "$fw\System.Core.dll",
    "$wpf\UIAutomationClient.dll", "$wpf\UIAutomationTypes.dll"
) | ForEach-Object { "-r:$_" }
$sources = Get-ChildItem (Join-Path $src '*.cs') | ForEach-Object { $_.FullName }

& $csc -nologo -target:winexe -optimize+ -utf8output -codepage:65001 `
    "-out:$exe" "-win32icon:$ico" "-win32manifest:$src\app.manifest" `
    "-resource:$src\MainWindow.xaml,TaskbarStudio.MainWindow.xaml" `
    "-resource:$ico,TaskbarStudio.app.ico" `
    $refs $sources
if ($LASTEXITCODE -ne 0) { throw "Falha na compilacao." }
Write-Host "OK: $exe"

# ---------- Instalador ----------
# O app vai embutido no instalador; o mesmo exe vira o desinstalador (/uninstall).
$setup = Join-Path $dist 'TaskbarStudio-Setup.exe'
& $csc -nologo -target:winexe -optimize+ -utf8output -codepage:65001 `
    "-out:$setup" "-win32icon:$ico" "-win32manifest:$src\app.manifest" `
    "-resource:$exe,payload.TaskbarStudio.exe" `
    "-resource:$ico,payload.app.ico" `
    "-r:$wpf\PresentationFramework.dll" "-r:$wpf\PresentationCore.dll" "-r:$wpf\WindowsBase.dll" `
    "-r:$fw\System.Xaml.dll" "-r:$fw\System.dll" "-r:$fw\System.Core.dll" `
    (Join-Path $root 'installer\Setup.cs')
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar o instalador." }
Write-Host "OK: $setup"

# ---------- MSI ----------
# Gerado pela API do Windows Installer (msi.dll) + makecab, sem WiX. Veja installer\BuildMsi.cs.
$version = (Get-Item $exe).VersionInfo.FileVersion -replace '\.0$', ''
$obj = Join-Path $root 'obj'
New-Item -ItemType Directory -Force $obj | Out-Null
$tool = Join-Path $obj 'BuildMsi.exe'
& $csc -nologo -target:exe -optimize+ -utf8output -codepage:65001 "-out:$tool" (Join-Path $root 'installer\BuildMsi.cs')
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar o gerador de MSI." }
$msi = Join-Path $dist "TaskbarStudio-$version.msi"
& $tool $exe $ico $msi $version
if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar o MSI." }
