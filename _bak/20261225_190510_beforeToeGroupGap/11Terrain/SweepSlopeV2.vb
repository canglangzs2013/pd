Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Globalization
Imports System.Linq
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfpsw2  改良射线法放坡（凹点竖直平面裁剪版）。
''' 与 wfpsw 的关系：主流程整体复制自 wfpsw，wfpsw 本身一行未改；本命令只在两处不同：
'''   ① 不再调用 ProcessChineCorners（删除凹角 (m-n) 变号求交 S1/S2 那一套）；
'''   ② 断面链算完后，按每个凹点的竖直平面裁剪：所有法向射线（三维射线）若穿过该凹点平面，
'''     则在该交点断开，射线终点=断开点；该断面的 nodes 同步截断——断开点之后的马道点/边坡点/坡口点全部舍弃，
'''     该断面不再记录坡口点（Tail=Clip、DayIdx=-1、RayEnd=交点），坡口折线跳过它。
''' 凹点/凸点的射线性质一律为「角度射线」，桩号性质分别为「凹点」/「凸点」（沿用 wfpsw 的 BuildRaysDt）。
''' 凸点（扇形）算法与 wfpsw 完全一致。
''' </summary>
Partial Public Class Command_SweepSlope

    ' <summary>早期 V2 放坡命令（wfpsw2）已下线：本文件仅保留两处被保留命令共用的函数。</summary>


End Class
