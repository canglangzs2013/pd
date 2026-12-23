Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>早期命令 raytoe（射线法·仅坡口线）已下线：本文件只保留被保留命令共用的两个函数。</summary>
Partial Public Class Command_SweepSlope

    ''' <summary>射线上全部交地点（按偏距升序）。一条射线可有多个坡口点：leave=1 逐个连线，leave=0 断线。
    ''' 兜底：若一条射线的交地点全判为入地（地形噪声），最外侧那个仍按坡口点出图。
    ''' 无 ToePts 记录的射线（补插断面）退回终点 Ex/Ez、第二终点 Ex2/Ez2。</summary>
    Private Function HitsOf(r As SlopeRay) As List(Of ToeHit)
        Dim hits As New List(Of ToeHit)
        If r.ToePts.Count > 0 Then
            hits.AddRange(r.ToePts)
            hits.Sort(Function(a, b) a.O.CompareTo(b.O))
            Dim anyLeave As Boolean = False
            For Each h As ToeHit In hits : anyLeave = anyLeave OrElse h.LeaveGround : Next
            If Not anyLeave Then hits(hits.Count - 1).LeaveGround = True
            Return hits
        End If
        If r.StationKind = SK_ZERO Then
            hits.Add(MakeHit(0.0, r.Sx, r.Sy, r.Sz))
            Return hits
        End If
        If Not Double.IsNaN(r.Ex) Then hits.Add(MakeHit(r.Len_2d, r.Ex, r.Ey, r.Ez))
        If Not Double.IsNaN(r.Ex2) Then hits.Add(MakeHit(r.Len_2d, r.Ex2, r.Ey2, r.Ez2))
        Return hits
    End Function

    ''' <summary>构造一个出地点记录（NaN 的 z 按 0 处理）。</summary>
    Private Function MakeHit(o As Double, x As Double, y As Double, z As Double) As ToeHit
        Return New ToeHit() With {.O = o, .X = x, .Y = y, .Z = If(Double.IsNaN(z), 0.0, z), .LeaveGround = True}
    End Function

End Class
