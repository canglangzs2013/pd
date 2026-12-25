Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 试验命令 TOETIN：办法三——坡面 TIN × 地形 TIN 求交得坡口线（与 TOEOFF 并存的另一条路线）。
'''   ① 每段设计纵线（按边坡段拆分，凸点/凹点在射线布设时已按锥角截断或扇形密射处理）自成一张坡面网格；
'''   ② 相邻断面链按沿射线偏距归并铺三角形，末级沿末段方向再抬 TIN_TAIL_RISE，保证坡面确实穿过地面；
'''   ③ 坡面三角形与地形三角形的交线是解析的：两片都是平面，高差 F 在平面内线性，
'''      F=0 的直线分别裁到两个三角形再取重叠段，即精确交线，不受任何采样步长影响；
'''   ④ 交线首尾按 1 mm 量化接成多段线。坡面与地面相交几处就出几条线（等价于「继续放坡」的全分支）。
''' 不改动 wfpsw / BSVW / TOEOFF 任何一行：射线布设、断面计算全部调用既有函数。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>求交坡口线图层（圆角/斜角分开，便于与偏移法结果叠看）。</summary>
    Private Const TIN_TOE_LAYER As String = "HW_试验_坡口线TIN"

    ''' <summary>被求交的坡面网格落图图层（只在需要核对时画，3DFACE）。</summary>
    Private Const TIN_MESH_LAYER As String = "HW_试验_TIN坡面"

    ''' <summary>末级外延竖向高度(m)：让坡面穿过地面，求交线落在网格内部而不是边界上。</summary>
    Private Const TIN_TAIL_RISE As Double = 0.5

    ''' <summary>交线端点归并精度(m)：同一交点由相邻三角形各算一次，量化到 1 mm 视为同一点。</summary>
    Private Const TIN_NODE_TOL As Double = 0.001

    ''' <summary>本命令落图图层名。</summary>
    Private Function TinToeLayer() As String
        Return TIN_TOE_LAYER & If(_toeMiter, "_斜角", "_圆角")
    End Function

    ''' <summary>图上取设计纵线 → 断面 → 坡面网格 → 与地形 TIN 求交 → 落坡口线。</summary>
    Public Sub DrawToeByTinIntersect()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "坡口线 TIN 求交（试验）TOETIN")

        Dim ctx As New TrimContext()
        If Not PrepareTrim(doc, ed, ctx) Then Return

        ' 凸角处理方式以放坡参数窗口为准：斜角=锥角截断（两段曲面求交的截断平面），圆角=扇形密射
        _toeMiter = _par.ConvexMiter
        Dim model As TerrainModel = Command_TinSection.LoadModel(doc.Database, ed)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，坡口线不绘。")
            Return
        End If
        If model.Triangles.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "地形数模没有三角形，坡口线不绘。")
            Return
        End If

        Dim secs As List(Of SlopeSection) = PlanSectionsTrial(model, ctx.Verts, ctx.NodeZ, False)
        If secs Is Nothing OrElse secs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "断面链为空，坡口线不绘。")
            Return
        End If

        Dim mesh As New List(Of Tri3)(), stripSta As New List(Of Double)()
        BuildSlopeMesh(secs, mesh, stripSta)
        If mesh.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "坡面网格为空（断面链不足两条），坡口线不绘。")
            Return
        End If

        Dim segs As New List(Of Point3d())(), hitStrips As New HashSet(Of Integer)()
        IntersectTin(mesh, model, segs, hitStrips)
        If segs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "坡面与地形无交线（末级未交地或全在界外），坡口线未生成。")
            Return
        End If

        DrawTinPolylines(ed, doc.Database, ChainSegments(segs), mesh.Count, segs.Count)
        ReportMissStrips(ed, stripSta, hitStrips)

        ' 核对用：把被求交的那张设计坡面按原样落成 3DFACE（含末级 0.5 m 外延），看得见才好判断
        If GetYesNo(ed, "是否同时画出被求交的坡面网格（3DFACE）") Then DrawMeshFaces(ed, doc.Database, mesh)
    End Sub

    ' ===== 坡面网格 =====

    ''' <summary>坡面三角形：三顶点 + 平面方程 z = Pa·x + Qb·y + Rc + 平面包围盒。</summary>
    Private Class Tri3
        Public A As Point3d, B As Point3d, C As Point3d
        Public Pa As Double, Qb As Double, Rc As Double
        Public Flat As Boolean                       ' False = 近似竖直面，无法表达为 z=f(x,y)，不参与求交
        Public Cut As Boolean = True                  ' 挖/填：落图 3DFACE 时定颜色
        Public Strip As Integer = -1                  ' 所属断面条带（相邻两条断面的那一档），无交线时定位用
        Public MinX As Double, MaxX As Double, MinY As Double, MaxY As Double
    End Class

    ''' <summary>
    ''' 相邻断面链铺坡面网格：同挖填性质、都不是零点断面才配一对；凸点扇形射线桩号相同、按 RayNo 相邻，
    ''' 角部两段曲面共用同一条断面（斜角为锥角截断平面，圆角为扇面），因此不需要再做曲面互裁。
    ''' </summary>
    Private Sub BuildSlopeMesh(secs As List(Of SlopeSection), mesh As List(Of Tri3), stripSta As List(Of Double))
        For k As Integer = 0 To secs.Count - 2
            Dim a As SlopeSection = secs(k), b As SlopeSection = secs(k + 1)
            If a.RayRef Is Nothing OrElse b.RayRef Is Nothing Then Continue For
            If a.RayRef.StationKind = SK_ZERO OrElse b.RayRef.StationKind = SK_ZERO Then Continue For
            If a.IsCut <> b.IsCut Then Continue For
            Dim strip As Integer = stripSta.Count
            stripSta.Add(a.Station)
            WalkRungs(a, b, Sub(p0, p1, p2, p3) AddMeshTri(mesh, p0, p1, p2, p3, a.IsCut, strip), TIN_TAIL_RISE)
        Next
    End Sub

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

    ' ===== 坡面网格 × 地形 TIN =====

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

    ''' <summary>汇报无交线的坡面条带及其桩号：坡口线断开处就是这些条带。</summary>
    Private Sub ReportMissStrips(ed As Editor, stripSta As List(Of Double), hitStrips As HashSet(Of Integer))
        Dim miss As New List(Of Double)()
        For i As Integer = 0 To stripSta.Count - 1
            If Not hitStrips.Contains(i) Then miss.Add(stripSta(i))
        Next
        If miss.Count = 0 Then Return
        miss.Sort()
        Dim txt As String = ""
        For i As Integer = 0 To Math.Min(miss.Count, 8) - 1
            txt &= " " & miss(i).ToString("F2")
        Next
        If miss.Count > 8 Then txt &= " …"
        ed.WriteMessage(vbLf & prefix_name & "坡面条带 " & stripSta.Count & " 条，有交线 " & hitStrips.Count &
                        " 条；" & miss.Count & " 条无交线（桩号" & txt &
                        "）——这些位置就是坡口线断开处：该级坡面在这一档没有穿过地面")
    End Sub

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

    ' ===== 交线接线与落图 =====

    ''' <summary>线段串成多段线：端点量化 1 mm 归并成节点，再沿节点一路接到底。</summary>
    Private Shared Function ChainSegments(segs As List(Of Point3d())) As List(Of List(Of Point3d))
        Dim lines As New List(Of List(Of Point3d))()
        If segs.Count = 0 Then Return lines
        Dim nodes As New List(Of Point3d)()
        Dim idOf As New Dictionary(Of Long, Integer)()
        Dim ea(segs.Count - 1) As Integer, eb(segs.Count - 1) As Integer
        For i As Integer = 0 To segs.Count - 1
            ea(i) = NodeId(segs(i)(0), nodes, idOf)
            eb(i) = NodeId(segs(i)(1), nodes, idOf)
        Next
        Dim adj As New List(Of List(Of Integer))()
        For i As Integer = 0 To nodes.Count - 1 : adj.Add(New List(Of Integer)()) : Next
        For i As Integer = 0 To segs.Count - 1
            If ea(i) = eb(i) Then Continue For
            adj(ea(i)).Add(i) : adj(eb(i)).Add(i)
        Next

        Dim used(segs.Count - 1) As Boolean
        For s As Integer = 0 To segs.Count - 1
            If used(s) OrElse ea(s) = eb(s) Then Continue For
            used(s) = True
            Dim pts As New List(Of Point3d) From {nodes(ea(s)), nodes(eb(s))}
            WalkChain(pts, nodes, adj, used, ea, eb, eb(s), True)
            WalkChain(pts, nodes, adj, used, ea, eb, ea(s), False)
            If pts.Count >= 2 Then lines.Add(pts)
        Next
        Return lines
    End Function

    ''' <summary>从一个端点往外接线段，接到分叉或端点为止；forward=False 时往链首插。</summary>
    Private Shared Sub WalkChain(pts As List(Of Point3d), nodes As List(Of Point3d),
                                 adj As List(Of List(Of Integer)), used As Boolean(),
                                 ea As Integer(), eb As Integer(), from As Integer, forward As Boolean)
        Dim cur As Integer = from
        Do
            Dim nxt As Integer = -1
            For Each k As Integer In adj(cur)
                If Not used(k) Then nxt = k : Exit For
            Next
            If nxt < 0 Then Exit Do
            used(nxt) = True
            cur = If(ea(nxt) = cur, eb(nxt), ea(nxt))
            If forward Then
                pts.Add(nodes(cur))
            Else
                pts.Insert(0, nodes(cur))
            End If
        Loop
    End Sub

    ''' <summary>端点归并成节点号（1 mm 量化）；同一交点由相邻三角形各算一次时会落到同一个节点。</summary>
    Private Shared Function NodeId(p As Point3d, nodes As List(Of Point3d), idOf As Dictionary(Of Long, Integer)) As Integer
        Dim key As Long = NodeKey(p)
        Dim id As Integer
        If idOf.TryGetValue(key, id) Then Return id
        id = nodes.Count
        nodes.Add(p)
        idOf(key) = id
        Return id
    End Function

    ''' <summary>端点量化键（1 mm）：三轴取整后乘三个大质数异或。</summary>
    Private Shared Function NodeKey(p As Point3d) As Long
        Const SC As Double = 1.0 / TIN_NODE_TOL
        Dim ix As Long = CLng(Math.Round(p.X * SC)), iy As Long = CLng(Math.Round(p.Y * SC))
        Dim iz As Long = CLng(Math.Round(p.Z * SC))
        Return (ix * 73856093L) Xor (iy * 19349663L) Xor (iz * 83492791L)
    End Function

    ''' <summary>清本图层后逐条落坡口线，并汇报网格、交线、线点数与总长。</summary>
    Private Sub DrawTinPolylines(ed As Editor, db As Database, lines As List(Of List(Of Point3d)),
                                 triCnt As Integer, segCnt As Integer)
        Dim ptCnt As Integer = 0, len As Double = 0.0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, TinToeLayer(), CUT_ACI)
            ClearToeLayer(tr, btr, lid)
            For Each ln As List(Of Point3d) In lines
                AddPlanPolyline(tr, btr, lid, ToeFlat(ln), CUT_ACI, ToeZs(ln), 0.0)
                ptCnt += ln.Count
                For i As Integer = 0 To ln.Count - 2
                    len += Math.Sqrt((ln(i + 1).X - ln(i).X) ^ 2 + (ln(i + 1).Y - ln(i).Y) ^ 2 +
                                     (ln(i + 1).Z - ln(i).Z) ^ 2)
                Next
            Next
            tr.Commit()
        End Using
        ed.WriteMessage(vbLf & prefix_name & "TIN 求交坡口线完成（凸角" & If(_toeMiter, "斜角", "圆角") & "）：坡面 " &
                        triCnt & " 个三角形、交线段 " & segCnt & "、" & lines.Count & " 条线、" & ptCnt &
                        " 个点，总长 " & len.ToString("F2") & " m（图层 " & TinToeLayer() & "）")
    End Sub

    ''' <summary>清本图层后把坡面网格逐片落成 3DFACE（挖红填青），供三维核对。</summary>
    Private Sub DrawMeshFaces(ed As Editor, db As Database, mesh As List(Of Tri3))
        Dim n As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, TIN_MESH_LAYER, CUT_ACI)
            ClearToeLayer(tr, btr, lid)
            For Each t As Tri3 In mesh
                Dim f As New Face(t.A, t.B, t.C, t.C, True, True, True, True)
                f.LayerId = lid : f.ColorIndex = If(t.Cut, CUT_ACI, FILL_ACI)
                btr.AppendEntity(f)
                tr.AddNewlyCreatedDBObject(f, True)
                n += 1
            Next
            tr.Commit()
        End Using
        ed.WriteMessage(vbLf & prefix_name & "坡面网格已落图：" & n & " 个 3DFACE（图层 " & TIN_MESH_LAYER &
                        "，三维查看用 3DORBIT；面会盖住坡口线，可关闭该图层查看）")
    End Sub

End Class
