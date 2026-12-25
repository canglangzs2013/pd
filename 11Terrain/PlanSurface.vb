Imports System.Collections.Generic
Imports Clipper2Lib
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 偏距法放坡的曲面与断面：线是唯一数据源，这里只做几何运算，不引入桩号与射线。
'''   · 赋 Z：平面点投到设计纵线上线性插值（AxisZAt）
'''   · 成面：段内按 Ord 排带、按桩号切公共网格，网格区间内两两成带出四边形（BuildPlanQuads），
'''           带自检（缺带 / 退化 / 扭曲 / 坡度突变 / 平面单值性）
'''   · 断面：以设计点 + 切线定竖直切平面，逐线与平面求交（CutPlanLinesByPlane）
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>平面点投到设计纵线上取 Z：按最近线段的比例在两端设计高程之间线性插值。</summary>
    Private Shared Function AxisZAt(path As PathD, axisZ As List(Of Double), x As Double, y As Double) As Double
        Dim bestDist As Double = Double.MaxValue
        Dim bestZ As Double = If(axisZ.Count > 0, axisZ(0), 0.0)
        For i As Integer = 0 To path.Count - 2
            Dim ax As Double = path(i).x, ay As Double = path(i).y
            Dim vx As Double = path(i + 1).x - ax, vy As Double = path(i + 1).y - ay
            Dim len2 As Double = vx * vx + vy * vy
            If len2 <= 1.0E-12 Then Continue For
            Dim t As Double = ((x - ax) * vx + (y - ay) * vy) / len2
            If t < 0.0 Then t = 0.0
            If t > 1.0 Then t = 1.0
            Dim dx As Double = x - (ax + vx * t), dy As Double = y - (ay + vy * t)
            Dim dist As Double = dx * dx + dy * dy
            If dist < bestDist Then
                bestDist = dist
                bestZ = axisZ(i) + (axisZ(i + 1) - axisZ(i)) * t
            End If
        Next
        Return bestZ
    End Function

    ''' <summary>
    ''' 平面点投到折线上的展开长度（沿折线自首节点累计的水平距离）。纯几何量，
    ''' 只用于排序与节点表记录，不参与赋 Z、不参与成面。
    ''' </summary>
    Private Shared Function PathLenAt(path As PathD, x As Double, y As Double) As Double
        Dim bestLen As Double = 0.0
        Dim bestDist As Double = Double.MaxValue
        Dim acc As Double = 0.0
        For i As Integer = 0 To path.Count - 2
            Dim ax As Double = path(i).x, ay As Double = path(i).y
            Dim vx As Double = path(i + 1).x - ax, vy As Double = path(i + 1).y - ay
            Dim len As Double = Math.Sqrt(vx * vx + vy * vy)
            If len > 1.0E-12 Then
                Dim t As Double = ((x - ax) * vx + (y - ay) * vy) / (len * len)
                If t < 0.0 Then t = 0.0
                If t > 1.0 Then t = 1.0
                Dim dx As Double = x - (ax + vx * t), dy As Double = y - (ay + vy * t)
                Dim dist As Double = dx * dx + dy * dy
                If dist < bestDist Then
                    bestDist = dist
                    bestLen = acc + len * t
                End If
                acc += len
            End If
        Next
        Return bestLen
    End Function

    ''' <summary>
    ''' 偏移线上一点的坡面 Z：落在折点圆角（圆弧过渡）的圆弧上时 z 保持不变（取该折点设计高程±级差），
    ''' 其余点（直线段、与圆弧的交点、截断点）按纵坡线性取值——交点处线性值本就等于折点高程，两法不冲突。
    ''' 圆弧判据：到某折点水平距离≈本级偏移量，且投影到纵线后落在折点附近（直线段上的点投影远离折点）。
    ''' </summary>
    Private Shared Function OffsetZAt(path As PathD, axisZ As List(Of Double), x As Double, y As Double,
                                      offset As Double, sgn As Double, drop As Double) As Double
        If offset > 1.0E-6 Then
            Dim gap As Double = 0.2 * offset + 0.05
            For i As Integer = 1 To path.Count - 2
                Dim dx As Double = x - path(i).x, dy As Double = y - path(i).y
                Dim r As Double = Math.Sqrt(dx * dx + dy * dy)
                If Math.Abs(r - offset) > 0.02 * offset + 0.05 Then Continue For
                If Math.Abs(PathLenAt(path, x, y) - PathLenOfVertex(path, i)) <= gap Then Return axisZ(i) + sgn * drop
            Next
        End If
        Return AxisZAt(path, axisZ, x, y) + sgn * drop
    End Function

    ''' <summary>纵线自首节点到第 i 个节点的累计水平长度。</summary>
    Private Shared Function PathLenOfVertex(path As PathD, i As Integer) As Double
        Dim acc As Double = 0.0
        For k As Integer = 0 To i - 1
            acc += Math.Sqrt((path(k + 1).x - path(k).x) ^ 2 + (path(k + 1).y - path(k).y) ^ 2)
        Next
        Return acc
    End Function






    ''' <summary>成面用的一个带：桩号区间内相邻两条线之间的四边形，四点几何与归属信息一并带上。</summary>
    Private Class PlanBand
        Public GroupNo As Integer
        Public Inner As PlanLine          ' 内线（靠设计纵线），A0/A1 落在其上
        Public Outer As PlanLine          ' 外线（靠坡口），B0/B1 落在其上
        Public A0 As Point3d, A1 As Point3d, B0 As Point3d, B1 As Point3d
        Public S0 As Double               ' 区间起桩号：只用于自检定位，不进体积计算
    End Class







End Class
