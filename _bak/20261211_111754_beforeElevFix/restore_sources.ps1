# 从 _bak 里的某个快照整目录还原源码
# 用法：
#   .\restore_sources.ps1 -Snapshot 20261203_173000_afterRevertA
#   .\restore_sources.ps1 -Snapshot 20261203_173000_afterRevertA -DryRun   # 只列出将要覆盖的文件
param(
    [Parameter(Mandatory = $true)][string]$Snapshot,
    [switch]$DryRun
)

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root "_bak\$Snapshot"
if (-not (Test-Path -LiteralPath $src)) {
    throw "找不到快照：$src（可用快照见 _bak 目录）"
}

$files = Get-ChildItem -LiteralPath $src -Recurse -File
foreach ($f in $files) {
    $rel = $f.FullName.Substring($src.Length).TrimStart('\')
    $dst = Join-Path $root $rel
    if ($DryRun) {
        "将覆盖：$rel"
    } else {
        $parent = Split-Path -Parent $dst
        if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        Copy-Item -LiteralPath $f.FullName -Destination $dst -Force
        "已还原：$rel"
    }
}
if (-not $DryRun) { "还原完成，来源：$src" }
