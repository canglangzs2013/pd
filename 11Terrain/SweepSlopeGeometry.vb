Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>边坡放坡共用的三角网求交与挡脚线辅助函数。</summary>
Partial Public Class Command_SweepSlope

    ''' <summary>凸角处理方式：斜角=锥角截断（两段曲面求交的截断平面），圆角=扇形密射。</summary>
    Private _toeMiter As Boolean

    ''' <summary>坡面三角形：三顶点 + 平面方程 z = Pa·x + Qb·y + Rc + 平面包围盒。</summary>
    Private Class Tri3
        Public A As Point3d, B As Point3d, C As Point3d
        Public Pa As Double, Qb As Double, Rc As Double
        Public Flat As Boolean                       ' False = 近似竖直面，无法表达为 z=f(x,y)，不参与求交
        Public Cut As Boolean = True                  ' 挖/填：落图 3DFACE 时定颜色
        Public Strip As Integer = -1                  ' 所属断面条带（相邻两条断面的那一档），无交线时定位用
        Public MinX As Double, MaxX As Double, MinY As Double, MaxY As Double
    End Class

    ''' <summary>吐一个面进网格：p2 与 p3 重合为三角面，否则拆成两个三角面；退化面丢弃。</summary>
    Private Shared Sub AddMeshTri(mesh As List(Of Tri3), p0 As Point3d, p1 As Point3d, p2 As Point3d, p3 As Point3d,
                                  cut As Boolean, strip As Integer)
        If TriArea(p0, p1, p2) > 1.0E-4 Then AddTri(mesh, p0, p1, p2, cut, strip)
        If p2.DistanceTo(p3) > 0.005 AndAlso TriArea(p0, p2, p3) > 1.0E-4 Then AddTri(mesh, p0, p2, p3, cut, strip)
    End Sub

    ''' <summary>建一个坡面三角形（预存平面方程与包围盒）；近似竖直的三角形无法写成 z=f(x,y)，直接弃用。</summary>
    Private Shared Sub AddTri(mesh As List(Of Tri3), a As Point3d, b As Point3d, c As Point3d,
                              cut As Boolean, strip As Integer)
        Dim t As New Tri3()
        t.A = a : t.B = b : t.C = c : t.Cut = cut : t.Strip = strip
        t.Flat = PlaneZ(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z, t.Pa, t.Qb, t.Rc)
        t.MinX = Math.Min(a.X, Math.Min(b.X, c.X)) : t.MaxX = Math.Max(a.X, Math.Max(b.X, c.X))
        t.MinY = Math.Min(a.Y, Math.Min(b.Y, c.Y)) : t.MaxY = Math.Max(a.Y, Math.Max(b.Y, c.Y))
        mesh.Add(t)
    End Sub

    ''' <summary>三点定平面 z = p·x + q·y + r；法向与竖直方向夹角过小（近竖直面）返回 False。</summary>
    Private Shared Function PlaneZ(x1 As Double, y1 As Double, z1 As Double,
                                   x2 As Double, y2 As Double, z2 As Double,
                                   x3 As Double, y3 As Double, z3 As Double,
                                   ByRef p As Double, ByRef q As Double, ByRef r As Double) As Boolean
        Dim ux As Double = x2 - x1, uy As Double = y2 - y1, uz As Double = z2 - z1
        Dim vx As Double = x3 - x1, vy As Double = y3 - y1, vz As Double = z3 - z1
        Dim nx As Double = uy * vz - uz * vy
        Dim ny As Double = uz * vx - ux * vz
        Dim nz As Double = ux * vy - uy * vx
        Dim n2 As Double = nx * nx + ny * ny + nz * nz
        If n2 <= 1.0E-12 Then Return False
        If Math.Abs(nz) / Math.Sqrt(n2) < 0.02 Then Return False
        p = -nx / nz : q = -ny / nz : r = z1 - p * x1 - q * y1
        Return True
    End Function

    '''
    ''' 求交：坡面三角形与地形三角形都是平面，高差 F(x,y) = 坡面z − 地形z 在平面内线性，
    ''' 所以 F=0 是一条直线；把它分别裁到两个三角形得到两段共线区间，取重叠部分即精确交线，
    ''' 高程回代坡面平面。全程没有步长采样，交点是三点定面 + 线性裁剪的解析结果。
    ''' 地形三角形先按坡面网格包围盒过滤并建网格索引，避免百万级三角形全表扫描。
    '''
    Private Sub IntersectTin(mesh As List(Of Tri3), model As TerrainModel, segs As List(Of Point3d()),
                             hitStrips As HashSet(Of Integer),
                             Optional segFaces As List(Of Integer) = Nothing)
        Dim sw As System.Diagnostics.Stopwatch = System.Diagnostics.Stopwatch.StartNew()
        Dim bx0 As Double = Double.MaxValue, bx1 As Double = Double.MinValue
        Dim by0 As Double = Double.MaxValue, by1 As Double = Double.MinValue
        For Each t As Tri3 In mesh
            bx0 = Math.Min(bx0, t.MinX) : bx1 = Math.Max(bx1, t.MaxX)
            by0 = Math.Min(by0, t.MinY) : by1 = Math.Max(by1, t.MaxY)
        Next
        Dim cell As Double = Math.Max(2.0, ((bx1 - bx0) + (by1 - by0)) / 128.0)
        Dim grid As New Dictionary(Of Long, List(Of Integer))()
        Dim big As New List(Of Integer)()
        model.EnsureTinPlanes()
        For ti As Integer = 0 To model.Triangles.Count - 1
            Dim tr As TerrainTriangle = model.Triangles(ti)
            If tr.I < 0 OrElse tr.J < 0 OrElse tr.K < 0 Then Continue For
            If tr.I >= model.Points.Count OrElse tr.J >= model.Points.Count OrElse tr.K >= model.Points.Count Then Continue For
            Dim a As TerrainPoint = model.Points(tr.I), b As TerrainPoint = model.Points(tr.J), c As TerrainPoint = model.Points(tr.K)
            Dim mnx As Double = Math.Min(a.X, Math.Min(b.X, c.X)), mxx As Double = Math.Max(a.X, Math.Max(b.X, c.X))
            Dim mny As Double = Math.Min(a.Y, Math.Min(b.Y, c.Y)), mxy As Double = Math.Max(a.Y, Math.Max(b.Y, c.Y))
            If mxx < bx0 OrElse mnx > bx1 OrElse mxy < by0 OrElse mny > by1 Then Continue For
            If Not model.planeValid(ti) Then Continue For
            Dim c0 As Integer = CInt(Math.Floor((mnx - bx0) / cell)), c1 As Integer = CInt(Math.Floor((mxx - bx0) / cell))
            Dim d0 As Integer = CInt(Math.Floor((mny - by0) / cell)), d1 As Integer = CInt(Math.Floor((mxy - by0) / cell))
            If (c1 - c0 + 1) * (d1 - d0 + 1) > 16 Then
                big.Add(ti)
                Continue For
            End If
            For cx As Integer = c0 To c1
                For cy As Integer = d0 To d1
                    Dim key As Long = CellKey(cx, cy)
                    Dim lst As List(Of Integer) = Nothing
                    If Not grid.TryGetValue(key, lst) Then
                        lst = New List(Of Integer)()
                        grid(key) = lst
                    End If
                    lst.Add(ti)
                Next
            Next
        Next
        Dim tGrid As Long = sw.ElapsedMilliseconds
        Dim candCnt As Long = 0
        For Each tri As Tri3 In mesh
            If Not tri.Flat Then Continue For
            Dim seen As New HashSet(Of Integer)()
            Dim c0 As Integer = CInt(Math.Floor((tri.MinX - bx0) / cell)), c1 As Integer = CInt(Math.Floor((tri.MaxX - bx0) / cell))
            Dim d0 As Integer = CInt(Math.Floor((tri.MinY - by0) / cell)), d1 As Integer = CInt(Math.Floor((tri.MaxY - by0) / cell))
            For cx As Integer = c0 To c1
                For cy As Integer = d0 To d1
                    Dim lst As List(Of Integer) = Nothing
                    If Not grid.TryGetValue(CellKey(cx, cy), lst) Then Continue For
                    For Each ti As Integer In lst
                        If Not seen.Add(ti) Then Continue For
                        candCnt += 1
                        Dim before As Integer = segs.Count
                        AddCrossSeg(tri, ti, model, model.planeP, model.planeQ, model.planeR, segs)
                        If segs.Count > before Then hitStrips.Add(tri.Strip)
                        If segFaces IsNot Nothing Then
                            For k As Integer = before To segs.Count - 1 : segFaces.Add(tri.Strip) : Next
                        End If
                    Next
                Next
            Next
            For Each ti As Integer In big
                If Not seen.Add(ti) Then Continue For
                candCnt += 1
                Dim before As Integer = segs.Count
                AddCrossSeg(tri, ti, model, model.planeP, model.planeQ, model.planeR, segs)
                If segs.Count > before Then hitStrips.Add(tri.Strip)
                If segFaces IsNot Nothing Then
                    For k As Integer = before To segs.Count - 1 : segFaces.Add(tri.Strip) : Next
                End If
            Next
        Next
        _advIntersectTiming &= "[" & tGrid & "/" & (sw.ElapsedMilliseconds - tGrid) & " c=" & candCnt & " m=" & mesh.Count & "]"
    End Sub

    ''' <summary>格网键：格号拼接成一个 Long（坐标范围远小于 2^21，不会溢出相撞）。</summary>
    Private Shared Function CellKey(cx As Integer, cy As Integer) As Long
        Return (CLng(cx) << 21) Xor CLng(cy)
    End Function

    ''' <summary>一个坡面三角形与一个地形三角形求交，得一条线段（共线区间重叠部分）。</summary>
    Private Shared Sub AddCrossSeg(tri As Tri3, ti As Integer, model As TerrainModel,
                                   pp As Double(), qq As Double(), rr As Double(), segs As List(Of Point3d()))
        Dim tr As TerrainTriangle = model.Triangles(ti)
        Dim a As TerrainPoint = model.Points(tr.I), b As TerrainPoint = model.Points(tr.J), c As TerrainPoint = model.Points(tr.K)
        ' 同一网格桶内的地形三角形不一定与坡面三角形相交，先按平面包围盒剔除，避免无谓的求交裁剪。
        If Math.Max(a.X, Math.Max(b.X, c.X)) < tri.MinX OrElse Math.Min(a.X, Math.Min(b.X, c.X)) > tri.MaxX OrElse
           Math.Max(a.Y, Math.Max(b.Y, c.Y)) < tri.MinY OrElse Math.Min(a.Y, Math.Min(b.Y, c.Y)) > tri.MaxY Then Return
        Dim dA As Double = tri.Pa - pp(ti), dB As Double = tri.Qb - qq(ti), dC As Double = tri.Rc - rr(ti)
        Dim den As Double = dA * dA + dB * dB
        If den < 1.0E-10 Then Return                              ' 两片近乎平行，无确定性交线
        Dim x0 As Double = -dA * dC / den, y0 As Double = -dB * dC / den
        Dim dl As Double = Math.Sqrt(den)
        Dim ux As Double = -dB / dl, uy As Double = dA / dl       ' 交线单位方向
        Dim ta1 As Double, tb1 As Double, ta2 As Double, tb2 As Double
        If Not ClipToTriCoords(tri.A.X, tri.A.Y, tri.B.X, tri.B.Y, tri.C.X, tri.C.Y, x0, y0, ux, uy, ta1, tb1) Then Return
        If Not ClipToTriCoords(a.X, a.Y, b.X, b.Y, c.X, c.Y, x0, y0, ux, uy, ta2, tb2) Then Return
        Dim lo As Double = Math.Max(ta1, ta2), hi As Double = Math.Min(tb1, tb2)
        If hi - lo <= 1.0E-6 Then Return
        segs.Add(New Point3d() {PlanePt(tri, x0 + ux * lo, y0 + uy * lo), PlanePt(tri, x0 + ux * hi, y0 + uy * hi)})
    End Sub

    ''' <summary>无数组分配的三角形裁剪：直线与三角形三条边逐个求参数区间，算法与 ClipToTri 完全一致。</summary>
    Private Shared Function ClipToTriCoords(ax As Double, ay As Double, bx As Double, by As Double,
                                            cx As Double, cy As Double,
                                            x0 As Double, y0 As Double, ux As Double, uy As Double,
                                            ByRef ta As Double, ByRef tb As Double) As Boolean
        Dim mx As Double = (ax + bx + cx) / 3.0, my As Double = (ay + by + cy) / 3.0
        ta = Double.NegativeInfinity : tb = Double.PositiveInfinity
        If Not ClipTriEdge(ax, ay, bx, by, mx, my, x0, y0, ux, uy, ta, tb) Then Return False
        If Not ClipTriEdge(bx, by, cx, cy, mx, my, x0, y0, ux, uy, ta, tb) Then Return False
        If Not ClipTriEdge(cx, cy, ax, ay, mx, my, x0, y0, ux, uy, ta, tb) Then Return False
        Return tb - ta > 1.0E-6
    End Function

    Private Shared Function ClipTriEdge(ax As Double, ay As Double, bx As Double, by As Double,
                                        mx As Double, my As Double,
                                        x0 As Double, y0 As Double, ux As Double, uy As Double,
                                        ByRef ta As Double, ByRef tb As Double) As Boolean
        Dim ex As Double = bx - ax, ey As Double = by - ay
        Dim s As Double = If(ex * (my - ay) - ey * (mx - ax) >= 0.0, 1.0, -1.0)
        Dim g0 As Double = s * (ex * (y0 - ay) - ey * (x0 - ax))
        Dim gd As Double = s * (ex * uy - ey * ux)
        If Math.Abs(gd) < 1.0E-12 Then Return g0 >= -1.0E-9
        Dim t As Double = -g0 / gd
        If gd > 0.0 Then
            If t > ta Then ta = t
        Else
            If t < tb Then tb = t
        End If
        Return ta <= tb
    End Function

    ''' <summary>平面上的点（平面高程回代）。</summary>
    Private Shared Function PlanePt(t As Tri3, x As Double, y As Double) As Point3d
        Return New Point3d(x, y, t.Pa * x + t.Qb * y + t.Rc)
    End Function

    ''' <summary>
    ''' 直线 P(t) = (x0 + ux·t, y0 + uy·t) 落在三角形内的参数区间 [ta, tb]；无重叠返回 False。
    ''' 三条边各给一个半平面约束，边内侧符号用质心判定，与顶点绕向无关。
    ''' </summary>
    Private Shared Function ClipToTri(xs As Double(), ys As Double(),
                                      x0 As Double, y0 As Double, ux As Double, uy As Double,
                                      ByRef ta As Double, ByRef tb As Double) As Boolean
        Dim cx As Double = (xs(0) + xs(1) + xs(2)) / 3.0
        Dim cy As Double = (ys(0) + ys(1) + ys(2)) / 3.0
        ta = Double.NegativeInfinity : tb = Double.PositiveInfinity
        For i As Integer = 0 To 2
            Dim k As Integer = (i + 1) Mod 3
            Dim ex As Double = xs(k) - xs(i), ey As Double = ys(k) - ys(i)
            Dim s As Double = If(ex * (cy - ys(i)) - ey * (cx - xs(i)) >= 0.0, 1.0, -1.0)
            Dim g0 As Double = s * (ex * (y0 - ys(i)) - ey * (x0 - xs(i)))
            Dim gd As Double = s * (ex * uy - ey * ux)
            If Math.Abs(gd) < 1.0E-12 Then
                If g0 < -1.0E-9 Then Return False
                Continue For
            End If
            Dim t As Double = -g0 / gd
            If gd > 0.0 Then
                If t > ta Then ta = t
            Else
                If t < tb Then tb = t
            End If
            If ta > tb Then Return False
        Next
        Return tb - ta > 1.0E-6
    End Function

    ''' <summary>清掉指定图层上已有的图元（重绘前调用；先收集再删，避免边遍历边改）。</summary>
    Private Shared Sub ClearToeLayer(tr As Transaction, btr As BlockTableRecord, lid As ObjectId)
        Dim doomed As New List(Of ObjectId)()
        For Each oid As ObjectId In btr
            Dim e As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
            If e IsNot Nothing AndAlso e.LayerId = lid Then doomed.Add(oid)
        Next
        For Each oid As ObjectId In doomed
            CType(tr.GetObject(oid, OpenMode.ForWrite), Entity).Erase()
        Next
    End Sub

    ''' <summary>三维点列压成平面点列（AddPlanPolyline 的入参）。</summary>
    Private Shared Function ToeFlat(pts As List(Of Point3d)) As List(Of Point2d)
        Dim res As New List(Of Point2d)(pts.Count)
        For Each p As Point3d In pts
            res.Add(New Point2d(p.X, p.Y))
        Next
        Return res
    End Function

    ''' <summary>三维点列的各点 Z（与 ToeFlat 一一对应）。</summary>
    Private Shared Function ToeZs(pts As List(Of Point3d)) As Double()
        Dim zs(pts.Count - 1) As Double
        For i As Integer = 0 To pts.Count - 1
            zs(i) = pts(i).Z
        Next
        Return zs
    End Function

End Class