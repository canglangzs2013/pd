$ErrorActionPreference = 'Stop'
$srcRoot = "D:\移动云盘同步盘\B 分类整理资料（原微云同步助手）\微云同步盘\14 软件开发项目\2025新平台开发\15边坡坡度-中望cad\sloperatio"
$bakRoot = "D:\移动云盘同步盘\B 分类整理资料（原微云同步助手）\微云同步盘\14 软件开发项目\2025新平台开发\15边坡坡度-中望cad\sloperatio\_bak\20261225_221351_beforeSeamCurtain"
Copy-Item -LiteralPath (Join-Path $bakRoot '11Terrain\Trial_DesignFace.vb') -Destination (Join-Path $srcRoot '11Terrain\Trial_DesignFace.vb') -Force
$dst = 'C:\Users\XD\AppData\Local\Programs\寒武岩土工具箱'
foreach ($ext in @('dll','pdb','xml')) {
    $from = Join-Path $bakRoot "Slope_ratio.$ext"
    $to = Join-Path $dst "Slope_ratio.$ext"
    try { Copy-Item -LiteralPath $from -Destination $to -Force -ErrorAction Stop }
    catch {
        Rename-Item -LiteralPath $to -NewName ("Slope_ratio." + $ext + ".old") -Force
        Copy-Item -LiteralPath $from -Destination $to -Force
    }
}
Write-Host '已回退源码与安装目录 DLL/PDB/XML（MD5 0EE4BFBDA1B3A0DB37D6518446A29F70）。请重启 ZWCAD 生效。'
