# Builds DualDisplayFix.exe with the C# compiler that ships with Windows (.NET Framework 4.8). Nothing is installed.
param([string]$OutDir = (Split-Path $PSScriptRoot))
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$fw = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"

# Icon: two overlapping screens, drawn here so no image files are needed.
Add-Type -AssemblyName System.Drawing
$frames = foreach ($n in 16, 24, 32, 48, 256) {
    $b = New-Object Drawing.Bitmap $n, $n; $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $k = $n / 32.0
    $back = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(11, 116, 104)); $front = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(240, 170, 82)); $gap = New-Object Drawing.Pen ([Drawing.Color]::White), ([single](2 * $k))
    foreach ($r in @(@($back, 2, 4, 19, 14), @($front, 11, 13, 19, 14))) {
        $x = [single]($r[1] * $k); $y = [single]($r[2] * $k); $w = [single]($r[3] * $k); $h = [single]($r[4] * $k); $d = [single](5 * $k)
        $p = New-Object Drawing.Drawing2D.GraphicsPath; $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90); $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90); $p.CloseFigure()
        $g.DrawPath($gap, $p); $g.FillPath($r[0], $p); $p.Dispose()
    }
    $g.Dispose(); $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); [pscustomobject]@{ Size = $n; Data = $m.ToArray() }
}
$ico = New-Object IO.MemoryStream; $o = New-Object IO.BinaryWriter $ico
$o.Write([uint16]0); $o.Write([uint16]1); $o.Write([uint16]$frames.Count); $at = 6 + 16 * $frames.Count
foreach ($f in $frames) { $s = [byte]($f.Size % 256); $o.Write($s); $o.Write($s); $o.Write([uint16]0); $o.Write([uint16]1); $o.Write([uint16]32); $o.Write([uint32]$f.Data.Length); $o.Write([uint32]$at); $at += $f.Data.Length }
foreach ($f in $frames) { $o.Write([byte[]]$f.Data) }
[IO.File]::WriteAllBytes("$src\app.ico", $ico.ToArray())

$exe = Join-Path $OutDir 'DualDisplayFix.exe'
$refs = 'WPF\PresentationFramework.dll', 'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll', 'System.Xaml.dll', 'System.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll' | ForEach-Object { "/reference:$fw\$_" }
& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /unsafe+ /codepage:65001 "/out:$exe" "/win32icon:$src\app.ico" "/win32manifest:$src\app.manifest" "/resource:$src\MainWindow.xaml,MainWindow.xaml" "/resource:$src\app.ico,app.ico" $refs "$src\Lang.cs" "$src\Engine.cs" "$src\Live.cs" "$src\Themes.cs" "$src\Surface.cs" "$src\Stage.cs" "$src\App.cs"
if ($LASTEXITCODE -ne 0) { throw "compile failed ($LASTEXITCODE)" }
Copy-Item "$src\app.config" "$exe.config" -Force
Get-Item $exe | ForEach-Object { "built $($_.Name), $([math]::Round($_.Length / 1KB)) KB" }
