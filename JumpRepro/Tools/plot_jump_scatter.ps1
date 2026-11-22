# 踏み切り時の深さ(横軸) と 頂点の高さ(縦軸) の散布図を、方式ごとに色分けして1枚のPNGに出力する。
# 追加インストール不要 (Windows PowerShell / PowerShell 7 + System.Drawing)。
# 使い方:
#   powershell -ExecutionPolicy Bypass -File JumpRepro/Tools/plot_jump_scatter.ps1
#   (引数なし: JumpRepro/Data の中で各方式の最新CSVを使う)
#   -VelocityCsv a.csv -PhysicsCsv b.csv -Out out.png で指定も可
param(
    [string]$VelocityCsv,
    [string]$PhysicsCsv,
    [string]$Out,
    [double]$Target = 2.8
)
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$dataDir = Join-Path $root 'Data'
function Latest($mode) {
    Get-ChildItem $dataDir -Filter "jump_${mode}_*.csv" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $VelocityCsv) { $VelocityCsv = Latest 'VelocityControl' }
if (-not $PhysicsCsv)  { $PhysicsCsv  = Latest 'Physics' }
if (-not $Out) { $Out = Join-Path $root 'Output\jump_scatter.png' }
if (-not $VelocityCsv -or -not $PhysicsCsv) { throw "CSV が見つかりません ($dataDir)。先に両方式を実行してください。" }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null

function Load($path) {
    Import-Csv $path | ForEach-Object {
        [pscustomobject]@{ d = [double]::Parse($_.depth_at_takeoff, [Globalization.CultureInfo]::InvariantCulture)
                           h = [double]::Parse($_.apex_height, [Globalization.CultureInfo]::InvariantCulture) }
    }
}
function Fit($pts) {   # 最小二乗直線
    $n = $pts.Count; $sx = ($pts | Measure-Object d -Sum).Sum; $sy = ($pts | Measure-Object h -Sum).Sum
    $sxx = 0; $sxy = 0; foreach ($p in $pts) { $sxx += $p.d * $p.d; $sxy += $p.d * $p.h }
    $den = $n * $sxx - $sx * $sx
    if ([math]::Abs($den) -lt 1e-9) { return @{ a = 0; b = $sy / $n } }
    $a = ($n * $sxy - $sx * $sy) / $den
    @{ a = $a; b = ($sy - $a * $sx) / $n }
}
$vel = @(Load $VelocityCsv); $phy = @(Load $PhysicsCsv)
$all = $vel + $phy
$xmin = [math]::Floor((($all | Measure-Object d -Minimum).Minimum - 0.1) * 5) / 5
$xmax = [math]::Ceiling((($all | Measure-Object d -Maximum).Maximum + 0.1) * 5) / 5
$ymin = [math]::Floor((($all | Measure-Object h -Minimum).Minimum - 0.2) * 2) / 2
$ymax = [math]::Ceiling((($all | Measure-Object h -Maximum).Maximum + 0.2) * 2) / 2
$ymin = [math]::Min($ymin, 0); $ymax = [math]::Max($ymax, $Target + 0.5)

$W = 1280; $H = 800; $L = 110; $R = 40; $T = 90; $B = 100
$bmp = New-Object Drawing.Bitmap $W, $H
$g = [Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAlias'; $g.Clear([Drawing.Color]::White)
$font = New-Object Drawing.Font 'Yu Gothic UI', 14
$fontS = New-Object Drawing.Font 'Yu Gothic UI', 12
$fontT = New-Object Drawing.Font 'Yu Gothic UI', 20, ([Drawing.FontStyle]::Bold)
$black = [Drawing.Brushes]::Black
function PX($x) { $script:L + ($x - $script:xmin) / ($script:xmax - $script:xmin) * ($script:W - $script:L - $script:R) }
function PY($y) { $script:H - $script:B - ($y - $script:ymin) / ($script:ymax - $script:ymin) * ($script:H - $script:T - $script:B) }

$grid = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(225, 225, 225)), 1
$axis = New-Object Drawing.Pen ([Drawing.Color]::Black), 2
for ($x = $xmin; $x -le $xmax + 1e-9; $x += 0.2) {
    $g.DrawLine($grid, (PX $x), (PY $ymin), (PX $x), (PY $ymax))
    $g.DrawString(('{0:0.0}' -f $x), $fontS, $black, (PX $x) - 12, (PY $ymin) + 6)
}
for ($y = $ymin; $y -le $ymax + 1e-9; $y += 0.5) {
    $g.DrawLine($grid, (PX $xmin), (PY $y), (PX $xmax), (PY $y))
    $g.DrawString(('{0:0.0}' -f $y), $fontS, $black, $L - 42, (PY $y) - 9)
}
$g.DrawRectangle($axis, $L, $T, $W - $L - $R, $H - $T - $B)

# 目標高さ (現在の方式の設計値)
$tp = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(40, 160, 60)), 2
$tp.DashStyle = 'Dash'
$g.DrawLine($tp, (PX $xmin), (PY $Target), (PX $xmax), (PY $Target))
$g.DrawString("設計値 $Target", $fontS, (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(40, 160, 60))), (PX $xmax) - 110, (PY $Target) - 24)

$cV = [Drawing.Color]::FromArgb(30, 120, 220); $cP = [Drawing.Color]::FromArgb(230, 90, 20)
function Series($pts, $color, $label, $ly) {
    $brush = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(200, $color))
    $pen = New-Object Drawing.Pen $color, 2
    foreach ($p in $pts) { $g.FillEllipse($brush, (PX $p.d) - 6, (PY $p.h) - 6, 12, 12); $g.DrawEllipse($pen, (PX $p.d) - 6, (PY $p.h) - 6, 12, 12) }
    $f = Fit $pts
    $lp = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(140, $color)), 2
    $g.DrawLine($lp, (PX $xmin), (PY ($f.a * $xmin + $f.b)), (PX $xmax), (PY ($f.a * $xmax + $f.b)))
    $hs = $pts | ForEach-Object { $_.h }
    $range = ($hs | Measure-Object -Maximum).Maximum - ($hs | Measure-Object -Minimum).Minimum
    $g.FillEllipse($brush, $L + 20, $ly + 4, 14, 14)
    $g.DrawString(("{0}  (n={1}, 傾き {2:0.00}, 高さのばらつき幅 {3:0.00})" -f $label, $pts.Count, $f.a, $range), $font, $black, $L + 42, $ly)
}
Series $vel $cV '速度制御（現在の方式）' ($T - 70)
Series $phy $cP '物理演算（旧方式: Impulse）' ($T - 42)

$sf = New-Object Drawing.StringFormat; $sf.Alignment = 'Center'
$g.DrawString('踏み切ったときの油面からの深さ（大きいほど深く沈んでいる）', $font, $black, ($L + $W - $R) / 2, $H - 55, $sf)
$g.TranslateTransform(28, ($T + $H - $B) / 2); $g.RotateTransform(-90)
$g.DrawString('頂点の高さ（油面基準）', $font, $black, 0, 0, $sf)
$g.ResetTransform()
$bmp.Save($Out, [Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Host "出力: $Out"
Write-Host "Velocity: $VelocityCsv"
Write-Host "Physics : $PhysicsCsv"

# --- 力の大きさの調整の目安 ---
# 速度制御の平均の深さでの物理演算方式の頂点が、設計値(速度制御の平均頂点)になるように力積を提案する。
# 頂点の高さは概ね初速の2乗に比例するので、力積 ∝ sqrt(目標高さ / 現在高さ) で近似する。
$meanD = ($vel | Measure-Object d -Average).Average
$fp = Fit $phy
$predP = $fp.a * $meanD + $fp.b
$meanVelH = ($vel | Measure-Object h -Average).Average
$imp = [double]::Parse((Import-Csv $PhysicsCsv | Select-Object -First 1).force_y, [Globalization.CultureInfo]::InvariantCulture)
if ($predP -gt 0.05 -and $imp -gt 0) {
    $sug = $imp * [math]::Sqrt($meanVelH / $predP)
    Write-Host ("平均の深さ {0:0.00} での物理演算方式の頂点(回帰): {1:0.00} / 速度制御の平均頂点: {2:0.00}" -f $meanD, $predP, $meanVelH)
    Write-Host ("今回の力積 {0:0.0} -> 提案 {1:0.0}  (PlayerMover > Jump Repro > Physics Impulse に設定して再実行)" -f $imp, $sug)
}
