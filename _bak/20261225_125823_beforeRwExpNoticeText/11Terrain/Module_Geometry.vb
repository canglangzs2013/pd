Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 通用平面几何工具：曲线保形抽稀（Ramer–Douglas–Peucker）。
''' 抽稀结果仅用于出图连线；本模块全部为纯函数——只读输入、返回全新副本，
''' 不回写源记录/源数据表，不改变原始计算精度。立面曲线、剖面地形线后续可复用。
''' </summary>
Public Module GeometryHelper

    Private Const Eps As Double = 1.0E-9

    ''' <summary>Point2d 折线保形抽稀；tol<=0 或点数不足时返回与输入等点的新副本（不持有源引用）。</summary>
    Public Function RdpSimplify(pts As IList(Of Point2d), tol As Double) As List(Of Point2d)
        If pts Is Nothing OrElse pts.Count = 0 Then Return New List(Of Point2d)()
        If pts.Count < 3 OrElse tol <= Eps Then Return New List(Of Point2d)(pts)

        Dim x As Double() = New Double(pts.Count - 1) {}
        Dim y As Double() = New Double(pts.Count - 1) {}
        For i As Integer = 0 To pts.Count - 1
            x(i) = pts(i).X
            y(i) = pts(i).Y
        Next

        Dim keep As Boolean() = BuildMask(pts.Count, x, y, tol)
        Dim out As New List(Of Point2d)(pts.Count)
        For i As Integer = 0 To pts.Count - 1
            If keep(i) Then out.Add(pts(i))
        Next
        Return out
    End Function

    ''' <summary>生成保留点掩码：首尾必留，其余按距主弦线最大垂直距离递归判定。</summary>
    Private Function BuildMask(n As Integer, x As Double(), y As Double(), tol As Double) As Boolean()
        Dim keep As Boolean() = New Boolean(n - 1) {}
        keep(0) = True
        keep(n - 1) = True
        Recurse(x, y, 0, n - 1, tol, keep)
        Return keep
    End Function

    Private Sub Recurse(x As Double(), y As Double(), i0 As Integer, i1 As Integer, tol As Double, keep As Boolean())
        If i1 <= i0 + 1 Then Return

        Dim ax As Double = x(i0), ay As Double = y(i0)
        Dim bx As Double = x(i1), by As Double = y(i1)
        Dim maxDist As Double = -1.0
        Dim idx As Integer = -1
        For i As Integer = i0 + 1 To i1 - 1
            Dim d As Double = PerpDist(x(i), y(i), ax, ay, bx, by)
            If d > maxDist Then
                maxDist = d
                idx = i
            End If
        Next

        If maxDist > tol Then
            keep(idx) = True
            Recurse(x, y, i0, idx, tol, keep)
            Recurse(x, y, idx, i1, tol, keep)
        End If
    End Sub

    ''' <summary>点 (px,py) 到线段 a-b 的垂直距离；线段退化时返回到 a 的距离。</summary>
    Private Function PerpDist(px As Double, py As Double, ax As Double, ay As Double, bx As Double, by As Double) As Double
        Dim dx As Double = bx - ax
        Dim dy As Double = by - ay
        Dim len2 As Double = dx * dx + dy * dy
        If len2 <= Eps Then Return Math.Sqrt((px - ax) ^ 2 + (py - ay) ^ 2)
        Return Math.Abs(dx * (ay - py) - (ax - px) * dy) / Math.Sqrt(len2)
    End Function

End Module
