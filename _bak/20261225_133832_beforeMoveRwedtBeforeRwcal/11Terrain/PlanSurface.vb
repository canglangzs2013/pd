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

    ''' <summary>设计纵线在桩号处的单位切线 {tx, ty}；越界取端部段。</summary>
    Private Shared Function AxisTangent(design As List(Of Double()), station As Double) As Double()
        Dim n As Integer = design.Count
        If n < 2 Then Return Nothing
        Dim i As Integer = n - 2
        For k As Integer = 0 To n - 2
            If station <= design(k + 1)(0) Then
                i = k
                Exit For
            End If
        Next
        Dim tx As Double = design(i + 1)(1) - design(i)(1)
        Dim ty As Double = design(i + 1)(2) - design(i)(2)
        Dim len As Double = Math.Sqrt(tx * tx + ty * ty)
        If len <= 1.0E-9 Then Return Nothing
        Return New Double() {tx / len, ty / len}
    End Function

    ''' <summary>一条线的桩号序列与节点一一对应：节点投到设计纵线上取桩号；桩号回退的节点剔除
    ''' （转角处投影可能折返），保证序列单调，后面才能按桩号插值。</summary>
    Private Shared Function StationSeriesOf(ln As PlanLine, design As List(Of Double())) As (List(Of Double), List(Of Point3d))
        Dim st As New List(Of Double)(), pt As New List(Of Point3d)()
        For Each p As Point3d In ln.Pts
            Dim s As Double = StationOnPlanDesign(design, p.X, p.Y)
            If Double.IsNaN(s) Then Continue For
            If st.Count > 0 AndAlso s < st(st.Count - 1) + 1.0E-6 Then Continue For
            st.Add(s) : pt.Add(p)
        Next
        Return (st, pt)
    End Function

    ''' <summary>线上桩号 s 处的插值点（越界取端部；桩号序列单调，二分查找）。</summary>
    Private Shared Function LinePointAt(st As List(Of Double), pt As List(Of Point3d), s As Double) As Point3d
        If s <= st(0) Then Return pt(0)
        If s >= st(st.Count - 1) Then Return pt(pt.Count - 1)
        Dim lo As Integer = 0, hi As Integer = st.Count - 1
        While hi - lo > 1
            Dim mid As Integer = (lo + hi) \ 2
            If s < st(mid) Then hi = mid Else lo = mid
        End While
        Dim a As Point3d = pt(lo), b As Point3d = pt(hi)
        Dim t As Double = (s - st(lo)) / (st(hi) - st(lo))
        Return New Point3d(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t)
    End Function

    ''' <summary>一个三角面（顺带写段号与挖填属性，供分色）。</summary>
    Private Shared Function MakePreviewTri(a As Point3d, b As Point3d, c As Point3d,
                                           ln As PlanLine, groupNo As Integer) As Preview3DTri
        Dim t As New Preview3DTri()
        t.X0 = a.X : t.Y0 = a.Y : t.Z0 = a.Z
        t.X1 = b.X : t.Y1 = b.Y : t.Z1 = b.Z
        t.X2 = c.X : t.Y2 = c.Y : t.Z2 = c.Z
        t.IsFill = ln.IsFill : t.GroupNo = groupNo
        Return t
    End Function

    ''' <summary>自检定位：只留前 20 条，免得日志刷屏。</summary>
    Private Shared Sub NoteIssue(chk As Preview3DCheck, what As String, groupNo As Integer,
                                 ord As Integer, s As Double)
        If chk.Issues.Count >= 20 Then Return
        chk.Issues.Add(what & " 段" & groupNo & " Ord" & ord & " 桩" & s.ToString("F1"))
    End Sub

    ''' <summary>成面用的一个带：桩号区间内相邻两条线之间的四边形，四点几何与归属信息一并带上。</summary>
    Private Class PlanBand
        Public GroupNo As Integer
        Public Inner As PlanLine          ' 内线（靠设计纵线），A0/A1 落在其上
        Public Outer As PlanLine          ' 外线（靠坡口），B0/B1 落在其上
        Public A0 As Point3d, A1 As Point3d, B0 As Point3d, B1 As Point3d
        Public S0 As Double               ' 区间起桩号：只用于自检定位，不进体积计算
    End Class

    ''' <summary>
    ''' 逐带枚举：边坡面是「两条特征线之间拉出来的直纹面」，不走平面剖分。
    ''' 段内线 + 设计线按 Ord 排好（同序位只留节点最多的一条），桩号并集做公共网格，
    ''' 每个区间里取在册的线（桩号范围盖住区间）按序两两成带。
    ''' 只出几何与归属，不写三角、不做自检——三维预览与算量共用这一份带序。
    ''' </summary>
    Private Shared Function BuildPlanBands(lines As List(Of PlanLine), design As List(Of Double()),
                                           groups As List(Of Preview3DGroup)) As List(Of PlanBand)
        Dim bands As New List(Of PlanBand)()
        For Each g As Preview3DGroup In groups
            Dim pick As New List(Of PlanLine)()
            For Each ln As PlanLine In lines
                If ln.Pts.Count < 2 Then Continue For
                If ln.GroupNo = g.No OrElse ln.KindCode = PLAN_KIND_DESIGN Then pick.Add(ln)
            Next
            pick.Sort(Function(a, b) a.Ord.CompareTo(b.Ord))
            Dim keep As New List(Of PlanLine)()
            For Each ln As PlanLine In pick
                If keep.Count > 0 AndAlso keep(keep.Count - 1).Ord = ln.Ord Then
                    If ln.Pts.Count > keep(keep.Count - 1).Pts.Count Then keep(keep.Count - 1) = ln
                Else
                    keep.Add(ln)
                End If
            Next
            If keep.Count < 2 Then Continue For

            Dim lay As New List(Of (PlanLine, List(Of Double), List(Of Point3d)))()
            Dim grid As New List(Of Double)()
            For Each ln As PlanLine In keep
                Dim ser As (List(Of Double), List(Of Point3d)) = StationSeriesOf(ln, design)
                If ser.Item1.Count < 2 Then Continue For
                lay.Add((ln, ser.Item1, ser.Item2))
                grid.AddRange(ser.Item1)
            Next
            If lay.Count < 2 Then Continue For
            grid.Sort()
            Dim uniq As New List(Of Double)()
            For Each s As Double In grid
                If uniq.Count = 0 OrElse s > uniq(uniq.Count - 1) + 1.0E-4 Then uniq.Add(s)
            Next

            For i As Integer = 0 To uniq.Count - 2
                Dim s0 As Double = uniq(i), s1 As Double = uniq(i + 1)
                If s1 - s0 < 1.0E-4 Then Continue For
                Dim act As New List(Of (PlanLine, List(Of Double), List(Of Point3d)))()
                For Each it In lay
                    If it.Item2(0) - 1.0E-6 <= s0 AndAlso s1 <= it.Item2(it.Item2.Count - 1) + 1.0E-6 Then act.Add(it)
                Next
                If act.Count < 2 Then Continue For
                For k As Integer = 0 To act.Count - 2
                    bands.Add(New PlanBand() With {
                             .GroupNo = g.No,
                             .Inner = act(k).Item1, .Outer = act(k + 1).Item1,
                             .A0 = LinePointAt(act(k).Item2, act(k).Item3, s0),
                             .A1 = LinePointAt(act(k).Item2, act(k).Item3, s1),
                             .B0 = LinePointAt(act(k + 1).Item2, act(k + 1).Item3, s0),
                             .B1 = LinePointAt(act(k + 1).Item2, act(k + 1).Item3, s1),
                             .S0 = s0})
                Next
            Next
        Next
        Return bands
    End Function

    ''' <summary>
    ''' 成面：把带序写成三角（四边形拆两个三角，四点共面、面积精确）。
    ''' 顺带自检：缺带（应成未成）、退化、翻折、尖楔、自交、坡度突变，逐项计数并留定位。
    ''' 返回写入 d.Tris 的三角数。
    ''' </summary>
    Private Shared Function BuildPlanQuads(lines As List(Of PlanLine), design As List(Of Double()),
                                           d As Preview3DData) As Integer
        Dim chk As Preview3DCheck = d.Check
        Dim added As Integer = 0
        Dim bands As List(Of PlanBand) = BuildPlanBands(lines, design, d.Groups)
        chk.ExpectedBands = bands.Count
        Dim prevRatio As New Dictionary(Of Integer, Double)()
        For Each b As PlanBand In bands
            Dim lb As PlanLine = b.Outer
            ' 扭曲：两条横向边方向相反 = 翻折；长度比 > 3 = 尖楔
            Dim wx1 As Double = b.B0.X - b.A0.X, wy1 As Double = b.B0.Y - b.A0.Y
            Dim wx2 As Double = b.B1.X - b.A1.X, wy2 As Double = b.B1.Y - b.A1.Y
            Dim n1 As Double = Math.Sqrt(wx1 * wx1 + wy1 * wy1), n2 As Double = Math.Sqrt(wx2 * wx2 + wy2 * wy2)
            If n1 > 1.0E-6 AndAlso n2 > 1.0E-6 Then
                If wx1 * wx2 + wy1 * wy2 < 0.0 Then
                    chk.FlipQuads += 1 : NoteIssue(chk, "翻折", b.GroupNo, lb.Ord, b.S0)
                End If
                If Math.Max(n1, n2) > 3.0 * Math.Min(n1, n2) Then
                    chk.WedgeQuads += 1 : NoteIssue(chk, "尖楔", b.GroupNo, lb.Ord, b.S0)
                End If
            End If
            ' 平面投影自交或凹：面在同一处折回，同一 XY 就会出现两个 Z
            If Not IsPlanQuadSimple(b.A0, b.B0, b.B1, b.A1) Then
                chk.BowtieQuads += 1 : NoteIssue(chk, "自交/凹", b.GroupNo, lb.Ord, b.S0)
            End If

            Dim made As Boolean = False
            For Each t As Preview3DTri In New Preview3DTri() {
                    MakePreviewTri(b.A0, b.B0, b.B1, lb, b.GroupNo), MakePreviewTri(b.A0, b.B1, b.A1, lb, b.GroupNo)}
                Dim a2 As Double = TriArea2d(t)
                If a2 < 1.0E-6 Then
                    chk.FlatTris += 1
                    Continue For
                End If
                d.Tris.Add(t)
                added += 1 : made = True
                chk.Area2d += a2 : chk.Area3d += TriArea3d(t)
                Dim rt As Double = Math.Sqrt(Math.Max(0.0, (TriArea3d(t) / a2) ^ 2 - 1.0)) * 100.0
                ' 同一带的坡度突变：两侧都明显有坡却差过 10 个点，说明线在桩号上没对齐
                If prevRatio.ContainsKey(lb.Ord) AndAlso
                   Math.Abs(rt - prevRatio(lb.Ord)) > 10.0 AndAlso
                   Math.Min(rt, prevRatio(lb.Ord)) > 10.0 Then
                    chk.SlopeJumps += 1 : NoteIssue(chk, "坡度突变", b.GroupNo, lb.Ord, b.S0)
                End If
                prevRatio(lb.Ord) = rt
            Next
            If made Then chk.MadeBands += 1
        Next
        SamplePlanSingleValued(d, chk)
        Return added
    End Function

    ''' <summary>平面投影是否是不自交的凸四边形（四角叉积同号；三点共线的角不算错）。</summary>
    Private Shared Function IsPlanQuadSimple(p0 As Point3d, p1 As Point3d, p2 As Point3d, p3 As Point3d) As Boolean
        Dim pts As Point3d() = {p0, p1, p2, p3}
        Dim sign As Integer = 0
        For i As Integer = 0 To 3
            Dim a As Point3d = pts(i), b As Point3d = pts((i + 1) Mod 4), c As Point3d = pts((i + 2) Mod 4)
            Dim cr As Double = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X)
            If Math.Abs(cr) < 1.0E-9 Then Continue For
            Dim s As Integer = If(cr > 0.0, 1, -1)
            If sign = 0 Then
                sign = s
            ElseIf s <> sign Then
                Return False
            End If
        Next
        Return True
    End Function

    ''' <summary>
    ''' 平面单值性抽样：曲面三角投到 0.5 m 网格，统计被多于一个面盖住的格子，
    ''' 以及同格里 Z 极差超 0.1 m 的格子——后者才是真正的重叠或多值（同一 XY 两个 Z）；
    ''' 相邻带共用一条线，格心落在这条线上只差几毫米，不算。
    ''' </summary>
    Private Shared Sub SamplePlanSingleValued(d As Preview3DData, chk As Preview3DCheck)
        Const CELL As Double = 0.5
        Dim cover As New Dictionary(Of Long, Integer)()
        Dim zLo As New Dictionary(Of Long, Double)(), zHi As New Dictionary(Of Long, Double)()
        For Each t As Preview3DTri In d.Tris
            Dim bx0 As Integer = CInt(Math.Floor(Math.Min(t.X0, Math.Min(t.X1, t.X2)) / CELL))
            Dim bx1 As Integer = CInt(Math.Floor(Math.Max(t.X0, Math.Max(t.X1, t.X2)) / CELL))
            Dim by0 As Integer = CInt(Math.Floor(Math.Min(t.Y0, Math.Min(t.Y1, t.Y2)) / CELL))
            Dim by1 As Integer = CInt(Math.Floor(Math.Max(t.Y0, Math.Max(t.Y1, t.Y2)) / CELL))
            For ix As Integer = bx0 To bx1
                For iy As Integer = by0 To by1
                    Dim z As Double = PlanZAt(t, (ix + 0.5) * CELL, (iy + 0.5) * CELL)
                    If Double.IsNaN(z) Then Continue For
                    Dim key As Long = CLng(ix) * 100003L + CLng(iy)
                    If cover.ContainsKey(key) Then
                        cover(key) += 1
                        If z < zLo(key) Then zLo(key) = z
                        If z > zHi(key) Then zHi(key) = z
                    Else
                        cover.Add(key, 1) : zLo.Add(key, z) : zHi.Add(key, z)
                    End If
                Next
            Next
        Next
        chk.OverlapCells = 0 : chk.MultiValueCells = 0
        For Each kv As KeyValuePair(Of Long, Integer) In cover
            If kv.Value <= 1 Then Continue For
            chk.OverlapCells += 1
            If zHi(kv.Key) - zLo(kv.Key) > 0.1 Then chk.MultiValueCells += 1
        Next
    End Sub

    ''' <summary>三角在平面点 (x,y) 处的高程；点不在三角内返回 NaN。</summary>
    Private Shared Function PlanZAt(t As Preview3DTri, x As Double, y As Double) As Double
        Dim det As Double = (t.Y1 - t.Y2) * (t.X0 - t.X2) + (t.X2 - t.X1) * (t.Y0 - t.Y2)
        If Math.Abs(det) < 1.0E-12 Then Return Double.NaN
        Dim l0 As Double = ((t.Y1 - t.Y2) * (x - t.X2) + (t.X2 - t.X1) * (y - t.Y2)) / det
        Dim l1 As Double = ((t.Y2 - t.Y0) * (x - t.X2) + (t.X0 - t.X2) * (y - t.Y2)) / det
        Dim l2 As Double = 1.0 - l0 - l1
        If l0 < -1.0E-9 OrElse l1 < -1.0E-9 OrElse l2 < -1.0E-9 Then Return Double.NaN
        Return l0 * t.Z0 + l1 * t.Z1 + l2 * t.Z2
    End Function

    ''' <summary>
    ''' 断面一列点：过设计点 P、法向为设计切线的竖直平面，逐线与平面求交。
    ''' 同一序位（Ord）可能有多段线，全部参与求交，取离设计点最近的那个交点——
    ''' 转角处一条线被切成几段时，只有其中一段真正跨过该平面。
    ''' 行格式 {0, X, Y, Z}。
    ''' </summary>
    Private Shared Function CutPlanLinesByPlane(lines As List(Of PlanLine), groupNo As Integer,
                                               px As Double, py As Double, nx As Double, ny As Double)
        Dim column As New SortedDictionary(Of Integer, Double())()
        For Each ln As PlanLine In lines
            If ln.GroupNo <> groupNo OrElse ln.Pts.Count < 2 Then Continue For
            For i As Integer = 0 To ln.Pts.Count - 2
                Dim p0 As Point3d = ln.Pts(i), p1 As Point3d = ln.Pts(i + 1)
                Dim f0 As Double = (p0.X - px) * nx + (p0.Y - py) * ny
                Dim f1 As Double = (p1.X - px) * nx + (p1.Y - py) * ny
                If Math.Abs(f0) > 1.0E-9 AndAlso Math.Sign(f0) = Math.Sign(f1) Then Continue For
                Dim t As Double = If(Math.Abs(f0 - f1) < 1.0E-12, 0.0, f0 / (f0 - f1))
                If t < 0.0 OrElse t > 1.0 Then Continue For
                Dim qx As Double = p0.X + (p1.X - p0.X) * t
                Dim qy As Double = p0.Y + (p1.Y - p0.Y) * t
                Dim qz As Double = p0.Z + (p1.Z - p0.Z) * t
                Dim gap As Double = Math.Abs((qx - px) * nx + (qy - py) * ny)
                If column.ContainsKey(ln.Ord) Then
                    Dim old As Double() = column(ln.Ord)
                    If Math.Abs((old(1) - px) * nx + (old(2) - py) * ny) <= gap Then Continue For
                End If
                column(ln.Ord) = New Double() {0.0, qx, qy, qz}
            Next
        Next
        Return column
    End Function

End Class
