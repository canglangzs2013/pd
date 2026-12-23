# 地形剖切组图标生成器（40×40 母版，面板按 20×20 显示）
# 统一规格：逻辑坐标 40×40，线宽 2.6，圆头圆角；主色 #343E46，强调色 #E65A28，弱化色 #9AA6AE
# 输出：本目录 *.png（40×40，32 位带 Alpha），可直接覆盖到程序目录 Icons\
Add-Type -AssemblyName System.Drawing

$ErrorActionPreference = 'Stop'
$outDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$SS = 4                                   # 超采样倍数：160 画布缩到 40
$C = 40
$base = [System.Drawing.Color]::FromArgb(255, 52, 62, 70)
$accent = [System.Drawing.Color]::FromArgb(255, 230, 90, 40)
$soft = [System.Drawing.Color]::FromArgb(255, 154, 166, 174)

function NewPen([System.Drawing.Color]$c, [double]$w = 2.6, [string]$dash = 'Solid') {
    $lw = [single]($w * $SS)
    $p = New-Object System.Drawing.Pen -ArgumentList @($c, $lw)
    $p.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $p.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $p.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    if ($dash -ne 'Solid') { $p.DashStyle = [System.Drawing.Drawing2D.DashStyle]::$dash }
    return $p
}
function Pts([double[]]$xy) {
    $n = [int]($xy.Count / 2)
    $r = [System.Drawing.PointF[]]::new($n)
    for ($i = 0; $i -lt $n; $i++) {
        $r[$i] = [System.Drawing.PointF]::new([single]($xy[2 * $i] * $SS), [single]($xy[2 * $i + 1] * $SS))
    }
    Write-Output -NoEnumerate $r
}
function Line($g, $pen, [double]$x1, [double]$y1, [double]$x2, [double]$y2) {
    $g.DrawLine($pen, [single]($x1 * $SS), [single]($y1 * $SS), [single]($x2 * $SS), [single]($y2 * $SS))
}
function Poly($g, $pen, [double[]]$xy, [bool]$closed = $false) {
    $pts = Pts $xy
    if ($closed) { $g.DrawPolygon($pen, $pts) } else { $g.DrawLines($pen, $pts) }
}
function Fill($g, $brush, [double[]]$xy) { $g.FillPolygon($brush, (Pts $xy)) }
function Circle($g, $pen, [double]$cx, [double]$cy, [double]$r, $brush = $null) {
    $x = ($cx - $r) * $SS; $y = ($cy - $r) * $SS; $d = 2 * $r * $SS
    if ($brush -ne $null) { $g.FillEllipse($brush, [single]$x, [single]$y, [single]$d, [single]$d) }
    if ($pen -ne $null) { $g.DrawEllipse($pen, [single]$x, [single]$y, [single]$d, [single]$d) }
}
function Arc($g, $pen, [double]$cx, [double]$cy, [double]$r, [double]$a0, [double]$a1) {
    $x = ($cx - $r) * $SS; $y = ($cy - $r) * $SS; $d = 2 * $r * $SS
    $g.DrawArc($pen, [single]$x, [single]$y, [single]$d, [single]$d, [single]$a0, [single]$a1)
}
function Txt($g, [string]$s, [double]$x, [double]$y, [double]$size, $color) {
    $f = New-Object System.Drawing.Font('Segoe UI', [single]($size * $SS), [System.Drawing.FontStyle]::Bold)
    $b = New-Object System.Drawing.SolidBrush($color)
    $sz = $g.MeasureString($s, $f)
    $g.DrawString($s, $f, $b, [single](($x * $SS) - $sz.Width / 2), [single](($y * $SS) - $sz.Height / 2))
    $f.Dispose(); $b.Dispose()
}

function New-Icon([string]$name, [scriptblock]$draw) {
    $bmp = New-Object System.Drawing.Bitmap -ArgumentList ([int]($C * $SS)), ([int]($C * $SS)), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    & $draw $g
    $g.Dispose()
    # 缩到 40×40
    $small = New-Object System.Drawing.Bitmap -ArgumentList $C, $C, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g2 = [System.Drawing.Graphics]::FromImage($small)
    $g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g2.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g2.DrawImage($bmp, (New-Object System.Drawing.Rectangle -ArgumentList 0, 0, $C, $C))
    $g2.Dispose(); $bmp.Dispose()
    $small.Save((Join-Path $outDir "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $small.Dispose()
    Write-Host "  $name.png"
}

$bp = NewPen $base
$ap = NewPen $accent
$sp = NewPen $soft
$sd = NewPen $soft 1.6 'Dash'
$ad = NewPen $accent 2.0 'Dash'
$bf = New-Object System.Drawing.SolidBrush($base)
$af = New-Object System.Drawing.SolidBrush($accent)
$sf = New-Object System.Drawing.SolidBrush($soft)
$afL = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(70, 230, 90, 40))
$bfL = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(40, 52, 62, 70))

Write-Host '地形剖切图标：'

# 地形处理：图层叠片 + 强调叉（清理）
New-Icon 'clrlyr' {
    param($g)
    Poly $g $bp @(12, 12, 22, 7, 32, 12, 22, 17) $true
    Poly $g $sp @(9, 16, 19, 21, 29, 16) $false
    Poly $g $sp @(9, 21, 19, 26, 29, 21) $false
    Line $g $ap 27 27 33 33
    Line $g $ap 33 27 27 33
}

# 地形图置灰：左彩右灰的等高线
New-Icon 'graymap' {
    param($g)
    Line $g $sd 20 6 20 34
    Poly $g $bp @(7, 26, 12, 20, 15, 23, 18, 18)
    Poly $g $sp @(22, 26, 27, 20, 30, 23, 33, 18)
    Poly $g $bp @(7, 32, 13, 26, 18, 31)
    Poly $g $sp @(22, 32, 28, 26, 33, 31)
}

# 地形图裁切：裁剪框（对角橙色角标）+ 框内地形线
New-Icon 'clipmap' {
    param($g)
    Poly $g $sd @(9, 9, 31, 9, 31, 31, 9, 31) $true
    Poly $g $bp @(12, 25, 17, 18, 20, 22, 24, 16, 28, 22)
    Poly $g $bp @(12, 29, 18, 24, 22, 27, 28, 25)
    Line $g $ap 6 6 12 6
    Line $g $ap 6 6 6 12
    Line $g $ap 34 34 28 34
    Line $g $ap 34 34 34 28
}

# 构建数模：三角剖分网格 + 强调角片
New-Icon 'tinbld' {
    param($g)
    Poly $g $bp @(5, 31, 5, 10, 35, 10, 35, 31) $true
    Poly $g $bp @(5, 10, 20, 22, 35, 31) $false
    Poly $g $bp @(35, 10, 20, 22, 5, 31) $false
    Poly $g $bp @(5, 10, 20, 22, 20, 10) $false
    Fill $g $af @(35, 31, 35, 22, 27, 27)
}

# 指定数模文件：文件 + 定位针
New-Icon 'tinpts' {
    param($g)
    Poly $g $bp @(5, 8, 19, 8, 25, 14, 25, 33, 5, 33) $true
    Poly $g $bp @(19, 8, 19, 14, 25, 14) $false
    Circle $g $af 31 16 4.4
    Poly $g $ap @(31, 19.6, 27.9, 26, 31, 24, 34.1, 26) $true
}

# 标注平面构造物：平面多边形 + 引线标签
New-Icon 'wfobj' {
    param($g)
    Poly $g $bp @(6, 22, 13, 10, 24, 12, 26, 24, 15, 29) $true
    Line $g $ap 24 24 32 18
    $r = New-Object System.Drawing.RectangleF([single](28 * $SS), [single](11 * $SS), [single](8 * $SS), [single](8 * $SS))
    $g.FillRectangle($af, $r)
}

# 切剖面图：地形线 + 竖向剖切（右侧剖面短线）
New-Icon 'tinsec' {
    param($g)
    Poly $g $bp @(4, 27, 12, 19, 18, 24, 26, 15, 36, 22)
    Line $g $sp 4 33 36 33
    Line $g $ap 21 33 21 10
    Line $g $ap 21 16 27 16
    Line $g $ap 21 22 27 22
    Line $g $ap 21 28 27 28
}

# 设置设计纵线高程：纵断面折线 + 高程三角标
New-Icon 'hwslope' {
    param($g)
    Poly $g $bp @(5, 27, 14, 20, 22, 24, 30, 12, 35, 16)
    Line $g $sp 5 33 35 33
    Line $g $ap 22 24 22 10
    Poly $g $af @(19, 13, 25, 13, 22, 7) $true
}

# 导入设计纵线：文件 + 向下箭头
New-Icon 'impdx' {
    param($g)
    Poly $g $bp @(6, 6, 20, 6, 26, 12, 26, 26, 6, 26) $true
    Poly $g $bp @(20, 6, 20, 12, 26, 12) $false
    Line $g $ap 31 8 31 24
    Poly $g $ap @(26, 20, 31, 26, 36, 20) $false
}

# 导出设计纵线：文件 + 向上箭头
New-Icon 'expdx' {
    param($g)
    Poly $g $bp @(6, 6, 20, 6, 26, 12, 26, 26, 6, 26) $true
    Poly $g $bp @(20, 6, 20, 12, 26, 12) $false
    Line $g $ap 31 26 31 10
    Poly $g $ap @(26, 14, 31, 8, 36, 14) $false
}

# 按填挖分界截断：纵线 + 竖向分割
New-Icon 'splitdx' {
    param($g)
    Poly $g $bp @(5, 24, 16, 15, 24, 21, 35, 12)
    Line $g $ad 20 6 20 34
    Line $g $sp 8 31 18 31
    Line $g $sp 22 31 32 31
}

# 放坡：阶梯边坡（坡面 + 马道平台，首级坡面强调）
New-Icon 'wftrimray3' {
    param($g)
    Poly $g $bp @(6, 9, 12, 17, 12, 20, 19, 27, 19, 30, 27, 34) $false
    Line $g $ap 6 9 12 17
    Line $g $sp 4 34 36 34
    Line $g $sp 6 9 6 34
}

# 生成边坡3d曲面：网格曲面 + 强调一片
New-Icon 'wf3dface' {
    param($g)
    Poly $g $bp @(5, 22, 15, 12, 35, 12, 25, 22) $true
    Poly $g $bp @(5, 22, 15, 12, 17, 24, 8, 32) $true
    Line $g $sp 20 17 30 17
    Line $g $sp 12 27 22 27
    Fill $g $af @(15, 12, 35, 12, 25, 22)
}

# 三维预览：轴测块 + 网格
New-Icon 'wfpplantrim3d' {
    param($g)
    Poly $g $bp @(9, 18, 20, 12, 31, 18, 20, 24) $true
    Poly $g $bp @(9, 18, 9, 29, 20, 35, 20, 24) $false
    Poly $g $bp @(31, 18, 31, 29, 20, 35) $false
    Poly $g $sp @(14.5, 15, 25.5, 21) $false
    Poly $g $sp @(14.5, 21, 25.5, 15) $false
}

# 三维剖切横断面（设计线）：地形线 + 设计线 + 竖向剖切线
New-Icon 'hwsec' {
    param($g)
    Poly $g $bp @(4, 26, 13, 18, 21, 23, 36, 13)
    Poly $g $bp @(4, 32, 36, 32)
    Line $g $ap 22 33 22 8
    Circle $g $null 22 21 2.6 $af
}

# 三维剖切横断面（设计面）：地形线 + 设计面（填充带）+ 竖向剖切线
New-Icon 'hwsecf' {
    param($g)
    Poly $g $bp @(4, 26, 13, 18, 21, 23, 36, 13)
    Fill $g $bfL @(4, 32, 36, 32, 36, 24, 22, 29, 13, 24, 4, 32)
    Poly $g $bp @(4, 32, 36, 32)
    Line $g $ap 22 34 22 8
}

# 指定桩号切横断面：桩号线 + K
New-Icon 'wftrimraysec' {
    param($g)
    Poly $g $bp @(4, 24, 36, 16)
    Line $g $ap 23 10 23 36
    Circle $g $null 23 10 2.4 $af
    Txt $g 'K' 10 31 10 $base
}

# 绘制立面图：阶梯立面 + 竖向轴
New-Icon 'wfpplanelev' {
    param($g)
    Poly $g $sd @(6, 6, 6, 34) $false
    Poly $g $bp @(12, 30, 12, 22, 18, 22, 18, 16, 26, 16, 26, 10, 34, 10)
    Poly $g $sp @(6, 34, 34, 34) $false
    Line $g $ap 12 30 12 34
}

# 3D 属性查询：面片 + i
New-Icon 'wf3dfaceinfo' {
    param($g)
    Poly $g $bp @(6, 28, 20, 10, 34, 28) $true
    Fill $g $afL @(6, 28, 20, 10, 34, 28)
    Circle $g $null 20 20 7 (New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White))
    Txt $g 'i' 20 20 10 $accent
}

# 算工程量：方块 + Σ
New-Icon 'wfqty' {
    param($g)
    Poly $g $bp @(7, 14, 17, 9, 27, 14, 17, 19) $true
    Poly $g $bp @(7, 14, 7, 24, 17, 29, 17, 19) $false
    Poly $g $bp @(27, 14, 27, 24, 17, 29) $false
    Txt $g 'Σ' 30 29 10 $accent
}

# 边坡范围线：闭合轮廓 + 粗边
New-Icon 'wfbnd' {
    param($g)
    Poly $g $bp @(7, 20, 12, 9, 26, 8, 33, 17, 27, 30, 13, 31) $true
    Fill $g $afL @(7, 20, 12, 9, 26, 8, 33, 17, 27, 30, 13, 31)
    Poly $g $ap @(12, 9, 26, 8) $false
}

# 坡口线：折线 + 端点
New-Icon 'wftoe2d' {
    param($g)
    Poly $g $bp @(6, 27, 14, 18, 22, 22, 30, 12, 34, 15)
    Circle $g $af 6 27 2.4
    Circle $g $af 34 15 2.4
}

# 马道线：平台线 + 示坡齿
New-Icon 'wfberm2d' {
    param($g)
    Poly $g $bp @(5, 22, 35, 22)
    for ($x = 8; $x -le 32; $x += 5) { Line $g $ap $x 22 ($x - 3) 15 }
}

# 平面布置图：图框 + 示坡线阵列
New-Icon 'wfplan' {
    param($g)
    Poly $g $bp @(6, 8, 34, 8, 34, 32, 6, 32) $true
    for ($x = 11; $x -le 29; $x += 4) { Line $g $ap $x 27 ($x + 2) 15 }
}

# 计算地形表面积：山体 + 面积斜纹
New-Icon 'hwtsa' {
    param($g)
    Fill $g $bfL @(3, 31, 13, 13, 20, 23, 27, 11, 37, 31)
    Poly $g $bp @(3, 31, 13, 13, 20, 23, 27, 11, 37, 31) $true
    Line $g $ap 14 26 20 26
    Line $g $ap 17 20 24 20
    Line $g $ap 21 26 27 26
}

# 数模点查高程：格点 + Z
New-Icon 'tinpz' {
    param($g)
    Poly $g $sd @(6, 30, 34, 30) $false
    Poly $g $sd @(6, 30, 12, 8) $false
    Circle $g $af 20 20 2.6
    Txt $g 'Z' 28 13 9 $accent
}

# 两点查坡度：两点连线 + 角弧
New-Icon 'tinslp' {
    param($g)
    Line $g $sp 6 30 34 30
    Line $g $bp 8 28 32 12
    Circle $g $af 8 28 2.4
    Circle $g $af 32 12 2.4
    Arc $g $ap 8 28 10 -50 30
}

# 方格网法：网格 + 强调格
New-Icon 'hwgef' {
    param($g)
    Line $g $bp 7 13 33 13
    Line $g $bp 7 21 33 21
    Line $g $bp 7 29 33 29
    Line $g $bp 13 7 13 35
    Line $g $bp 21 7 21 35
    Line $g $bp 29 7 29 35
    $r = New-Object System.Drawing.RectangleF([single](21 * $SS), [single](21 * $SS), [single](8 * $SS), [single](8 * $SS))
    $g.FillRectangle($afL, $r)
}

# 数模预览：网格球
New-Icon 'tinview' {
    param($g)
    Circle $g $bp 20 20 14
    Poly $g $sp @(6, 20, 34, 20) $false
    Poly $g $sp @(20, 6, 20, 34) $false
    Arc $g $sp 20 20 14 -60 120
    Arc $g $ap 20 20 14 120 60
}

# 标注剖面高程：剖面线 + 上三角高程符号
New-Icon 'tinelev' {
    param($g)
    Poly $g $bp @(6, 30, 13, 23, 19, 26, 26, 18, 34, 24)
    Poly $g $ap @(20, 15.5, 24.5, 8, 15.5, 8) $true
    Poly $g $sd @(20, 15.5, 20, 25.5) $false
    Line $g $sp 6 34 34 34
}

Write-Host "完成：$outDir"