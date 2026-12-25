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
    ''' <summary>
    ''' 凹点竖直截断平面裁剪：每个凹点定义一个经过凹点、垂直于 XY 平面的竖直平面，平面内即该凹点的截断射线 AJ
    ''' （方向=真/视倾角公式，两侧坡率相等时即角平分线）。
    ''' 所有法向射线断面依次与该平面求交：交点 t0 落在射线长度内、且在 AJ 正方向时，即在该处断开——
    ''' nodes 截断到交点之前（断开点之后的马道点/边坡点/坡口点全部舍弃），Tail=Clip、DayIdx=-1、
    ''' ToeR/RawToeR 清空（不再记录坡口点）、RayEnd=交点；射线终点同步为交点并改性质为「法向射线（无坡口点）」。
    ''' 返回被截断的断面条数。凸点（扇形断面）不参与裁剪。
    ''' </summary>
    Private Function ClipNormalRaysByConcavePlanes(secs As List(Of SlopeSection)) As Integer
        If _chineCorners.Count = 0 Then Return 0
        Dim cnt As Integer = 0
        For Each c As ChineCorner In _chineCorners
            For Each s As SlopeSection In secs
                If s.Kind <> SectionKindE.Normal Then Continue For
                If s.Nodes.Count < 2 Then Continue For
                Dim den As Double = s.DirX * c.BisY - s.DirY * c.BisX
                If Math.Abs(den) < Eps Then Continue For
                Dim wx As Double = c.Vx - s.X, wy As Double = c.Vy - s.Y
                Dim t0 As Double = (wx * c.BisY - wy * c.BisX) / den
                If t0 <= Eps Then Continue For
                Dim rLen As Double = If(Not Double.IsNaN(s.RawToeR) AndAlso s.RawToeR > Eps, s.RawToeR, NodesMaxOffset(s))
                If Double.IsNaN(rLen) OrElse t0 >= rLen - Eps Then Continue For
                Dim px As Double = s.X + s.DirX * t0
                Dim py As Double = s.Y + s.DirY * t0
                Dim u As Double = (px - c.Vx) * c.BisX + (py - c.Vy) * c.BisY
                If u < -Eps Then Continue For
                TruncateToBisector(s, c)
                cnt += 1
                Dim r As SlopeRay = s.RayRef
                If r IsNot Nothing Then
                    r.Ex = s.RayEndX
                    r.Ey = s.RayEndY
                    If _model IsNot Nothing Then
                        Dim gz As Double? = _model.ElevateAtD(r.Ex, r.Ey, False)
                        r.Ez = If(gz.HasValue, gz.Value, Double.NaN)
                    End If
                    Dim dx2 As Double = (r.Ex - r.Sx) ^ 2 + (r.Ey - r.Sy) ^ 2
                    r.Len_2d = Math.Sqrt(dx2)
                    Dim dz As Double = If(Double.IsNaN(r.Ez), 0.0, r.Ez - r.Sz)
                    r.Len_3d = Math.Sqrt(dx2 + dz * dz)
                    ' 射线性质改为「法向射线（无坡口点）」：终点是凹点截断平面上的断开点，不是坡口点，
                    ' 坡口折线与出图统计都不再把它当作坡口点；仅普通法向射线才重标——
                    ' 凹点截断射线 AJ / 凸点截断射线 TJ / A1/A2 临界射线保持原性质。
                    If r.Kind = RK_NORMAL Then r.Kind = RK_NO_TOE
                    r.Computed = True
                End If
            Next
        Next
        Return cnt
    End Function

    ''' <summary>断面链节点的最大偏距（没算出坡口时作为射线长度兜底）。</summary>
    Private Shared Function NodesMaxOffset(s As SlopeSection) As Double
        Dim m As Double = Double.NaN
        For Each n As SecNode In s.Nodes
            Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
            If Double.IsNaN(m) OrElse o > m Then m = o
        Next
        Return m
    End Function

End Class
