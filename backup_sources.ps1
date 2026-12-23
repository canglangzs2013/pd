# 源码快照备份：把工程内 *.vb / *.vbproj / *.resx 按时间戳整目录复制到 _bak 下
# 用法：
#   .\backup_sources.ps1                 # 只按时间戳备份
#   .\backup_sources.ps1 -Tag beforeChine # 备份并加标签，便于回退时认版本
param([string]$Tag = "")

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$name = if ($Tag) { "${stamp}_$Tag" } else { $stamp }
$dir = Join-Path $root "_bak\$name"
New-Item -ItemType Directory -Path $dir -Force | Out-Null

$files = Get-ChildItem -LiteralPath $root -Recurse -File -Include *.vb, *.vbproj, *.resx -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\_bak\\|\\obj\\|\\bin\\' }

foreach ($f in $files) {
    $rel = $f.FullName.Substring($root.Length).TrimStart('\')
    $dst = Join-Path $dir $rel
    $parent = Split-Path -Parent $dst
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    Copy-Item -LiteralPath $f.FullName -Destination $dst -Force
}

"备份完成：$dir（$($files.Count) 个文件）"
