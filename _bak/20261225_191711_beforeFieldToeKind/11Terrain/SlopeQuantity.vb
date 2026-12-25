Imports System.Collections.Generic
Imports System.Data
Imports System.Diagnostics
Imports System.Globalization
Imports System.Linq
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports DataTable = System.Data.DataTable
Imports DataColumn = System.Data.DataColumn

''' <summary>
''' 边坡工程量模块（Command_SweepSlope 的 Partial 部分，与 Command_SweepSlope.vb 合成同一个类）：
'''   · 主算法：两曲面叠合解析积分（ComputeQuantitiesSolid，设计曲面取自断面链三角）；
'''   · 校核算法：以落图 3D 面为设计曲面再算一遍（ComputeQuantitiesFromFaces），两者共用 TriCutFill；
'''   · 出表版式：单列自上而下——表1 挖填方量 / 表1b 3D 面法校核 / 表2 坡面面积 / 表3 马道面积；
'''   · 入口：命令 wfqty（SlopeQty.vb 的 DrawTrimRayQuantity），表位由用户点取左上角。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>算量时没被地形三角覆盖的零碎位置（每条：面积 + 设计三角质心 X/Y），供命令栏核对是否真在数模外。</summary>
    Friend Shared _uncoveredLog As New List(Of String)()
    Friend Shared _uncoveredMost As Double = 0.0

    ' ===================== 断面缓存（供 hsec / wfp3d 复用） =====================






    ' ===================== 算量出表：两套方法各一列 + 对比列 =====================


    ''' <summary>单列自上而下排表：topY 为第一张表顶标高，返回最后一列底部标高。</summary>
    Private Shared Function DrawTableColumn(tr As Transaction, db As Database, btr As BlockTableRecord,
                                            dts As List(Of DataTable), titles As List(Of String),
                                            x As Double, topY As Double, gapY As Double,
                                            Optional notes As List(Of String) = Nothing) As Double
        Dim y As Double = topY
        For i As Integer = 0 To dts.Count - 1
            Dim dt As DataTable = dts(i)
            If dt Is Nothing OrElse dt.Columns.Count = 0 Then Continue For
            Dim sz As Double() = TableHelper.MeasureDataTable(dt, 0.3)
            Dim oy As Double = y - sz(1)
            DrawQuantityTable(tr, db, btr, dt, New Point3d(x, oy, 0), titles(i))
            If notes IsNot Nothing AndAlso i < notes.Count AndAlso Not String.IsNullOrWhiteSpace(notes(i)) Then
                TextHelper.AddText(btr, tr, db, notes(i), 0.3,
                                   New Point3d(x, oy - 0.35, 0), 0.0,
                                   TextHorizontalMode.TextLeft, TextVerticalMode.TextTop,
                                   app_name_simple & "_表格", 7)
            End If
            y = oy - gapY
        Next
        Return y
    End Function


    ' ===================== 算量结果数据结构 =====================

    ''' <summary>
    ''' 一个边坡段的工程量：挖方量、填方量（都记正数，一段边坡可能局部挖局部填，两列各自独立）、
    ''' 各级坡面法向面积与水平投影面积、各级马道水平投影面积与长度。
    ''' 方量由断面链的曲面三角网与原地形的高差积分得到（与 wfp3d 预览的曲面完全同源）；
    ''' 法向面积取各级坡面三角形的真实三维面积，投影面积取其平面面积，马道（水平段）不计。
    ''' </summary>
    Private Class GroupQuantity
        Public CutVolume As Double
        Public FillVolume As Double
        Public LevelArea As New Dictionary(Of Integer, Double)()
        ''' <summary>各级坡面水平投影面积（图上没有 3D 面时表2 的兜底）。</summary>
        Public LevelProj As New Dictionary(Of Integer, Double)()
        ''' <summary>各级马道水平投影面积。</summary>
        Public BermArea As New Dictionary(Of Integer, Double)()
        ''' <summary>起点水平延伸（场平）投影面积，不分等级，口径同马道。</summary>
        Public FieldArea As Double = 0.0
        ''' <summary>场平部分的挖方量、填方量（含在 CutVolume / FillVolume 内，表1 出表时从边坡两列中扣出单列）。</summary>
        Public FieldCutVolume As Double = 0.0, FieldFillVolume As Double = 0.0
        ''' <summary>各级马道长度（条带内缘/外缘沿纵线水平长度的均值累计；扇形补丁三角只计面积）。</summary>
        Public BermLen As New Dictionary(Of Integer, Double)()
        ''' <summary>各级马道二维（平面）长度。</summary>
        Public BermLen2d As New Dictionary(Of Integer, Double)()
    End Class

    ''' <summary>
    ''' 算量专用：把断面链复制一份，被截断断面（Tail=Clip，凹角窗口截断 / 过冲修正）在末尾补插
    ''' 角平分线交点的虚拟节点（坡口点+未接地）：平面位置直接用截断时已算好的 RayEndX/Y（凹角求交在
    ''' 二维平面进行、忽略 Z），高程取理论坡面在该偏距处的外延值 ProfileZAt（该点在坡面上，
    ''' 不在原地形上，故不能查数模）。只改副本不回写 secs——wfp3d / hsec / 平面图 / dt_nodes 均不受影响。
    ''' 返回与 secs 平行的节点链列表。
    ''' </summary>
    Private Function BuildQtyChains(secs As List(Of SlopeSection)) As List(Of List(Of SecNode))
        Dim res As New List(Of List(Of SecNode))()
        For Each s As SlopeSection In secs
            Dim nodes As New List(Of SecNode)()
            nodes.AddRange(s.Nodes)
            ' 链可为 1（只有设计点）：截断偏距小于一级坡顶时 TruncateToBisector 会把链截到只剩设计点，
            ' 此时同样补插虚拟节点，与设计点连成 2 节点链参与积分，否则角部大片区域漏算。
            If s.Tail = TailState.Clip AndAlso nodes.Count >= 1 AndAlso Not Double.IsNaN(s.RayEndX) Then
                Dim vEnd As Double = (s.RayEndX - s.X) * s.DirX + (s.RayEndY - s.Y) * s.DirY
                Dim last As SecNode = nodes(nodes.Count - 1)
                Dim vLast As Double = (last.X - s.X) * s.DirX + (last.Y - s.Y) * s.DirY
                If vEnd > vLast + Eps Then
                    Dim n As New SecNode(s.RayEndX, s.RayEndY, ProfileZAt(s.DesignZ, s.SlopeSign, vEnd))
                    n.Kind = KD_TOE : n.Rel = REL_NONE : n.Src = SRC_CUT : n.Level = 0 : n.Num = nodes.Count
                    nodes.Add(n)
                End If
            End If
            res.Add(nodes)
        Next
        Return res
    End Function

    ' ===== 两曲面围合实体法（设计曲面 TIN × 地形 TIN 叠合解析积分） =====

    ''' <summary>设计曲面三角（断面链生成，与 wfp3d 预览曲面同源），带边坡段号/等级/是否马道。</summary>
    Private Class DesignTri
        Public A As SecNode
        Public B As SecNode
        Public C As SecNode
        Public GroupNo As Integer
        Public Level As Integer
        Public IsBerm As Boolean
        ''' <summary>尾部扇形补丁三角（仅计马道面积，不计马道长度）。</summary>
        Public IsFan As Boolean
    End Class

    ''' <summary>地形 TIN 的包围盒网格索引：单片设计三角逐块取候选地形三角，避免全表扫描（两套算法共用）。</summary>
    Private Class SolidGrid
        Public Points As List(Of TerrainPoint)
        Public Tris As List(Of TerrainTriangle)
        Public MinX, MinY, CellW, CellH As Double
        Public NCell As Integer
        Public Buckets As New Dictionary(Of Integer, List(Of Integer))()
    End Class

    ''' <summary>链条级数不一致的相邻断面对数（斜角/凹角的虚拟射线头被截断平面切掉造成），供命令栏核查。</summary>
    Friend _chainMismatch As Integer = 0
    ''' <summary>级数不一致的前几处明细（桩号 + 两侧节点数），最多记 3 条。</summary>
    Private _chainMismatchLog As String = ""

    ''' <summary>把断面链铺成设计曲面三角网（BuildQtyChains 补插后的链，与叠合积分同一批断面链）。</summary>
    Private Function CollectDesignTris(secs As List(Of SlopeSection)) As List(Of DesignTri)
        Dim res As New List(Of DesignTri)()
        _chainMismatch = 0 : _chainMismatchLog = ""
        If secs Is Nothing OrElse secs.Count < 2 Then Return res
        Dim grpByNo As New Dictionary(Of Integer, SlopeGroup)()
        For Each g As SlopeGroup In _groups
            grpByNo(g.No) = g
        Next
        Dim chains As List(Of List(Of SecNode)) = BuildQtyChains(secs)
        For i As Integer = 0 To secs.Count - 2
            Dim a As SlopeSection = secs(i), b As SlopeSection = secs(i + 1)
            Dim na As List(Of SecNode) = chains(i), nb As List(Of SecNode) = chains(i + 1)
            If na.Count < 2 OrElse nb.Count < 2 Then Continue For
            Dim gid As Integer = a.GroupId
            If gid = 0 Then gid = b.GroupId
            If Not grpByNo.ContainsKey(gid) Then Continue For
            AddDesignSweep(res, a, b, na, nb, gid)
        Next
        Return res
    End Function

    ''' <summary>
    ''' 两条断面链之间铺三角带（与轮廓成面同一套配对：按节点高程对齐，见 ChainPairSteps）。
    ''' 同级各段配成一片四边，只有一侧有的段（头部被截断平面切掉、尾部被坡口/地面切掉）收口成三角。
    ''' </summary>
    Private Sub AddDesignSweep(res As List(Of DesignTri), a As SlopeSection, b As SlopeSection,
                               na As List(Of SecNode), nb As List(Of SecNode), gid As Integer)
        Dim lvA As Integer() = SegmentLevels(na)
        Dim lvB As Integer() = SegmentLevels(nb)
        If na.Count <> nb.Count Then
            _chainMismatch += 1
            If _chainMismatchLog.Length < 120 Then
                _chainMismatchLog &= " 桩 " & a.Station.ToString("F1") & " 链 " & na.Count & "/" & nb.Count & "；"
            End If
        End If
        For Each st As Integer() In ChainPairSteps(SecZs(na), SecZs(nb))
            Dim i As Integer = st(1), j As Integer = st(2)
            Select Case st(0)
                Case 0
                    AddDesignTri(res, na(i), na(i + 1), nb(j + 1), gid, lvA(i), IsBermSeg(na, i))
                    AddDesignTri(res, na(i), nb(j + 1), nb(j), gid, lvB(j), IsBermSeg(nb, j))
                Case 1
                    AddDesignTri(res, na(i), na(i + 1), nb(Math.Min(j, nb.Count - 1)),
                                 gid, lvA(i), IsBermSeg(na, i))
                Case Else
                    AddDesignTri(res, na(Math.Min(i, na.Count - 1)), nb(j + 1), nb(j),
                                 gid, lvB(j), IsBermSeg(nb, j))
            End Select
        Next
    End Sub

    ''' <summary>断面链逐点高程数组（配对只按高程对齐）。</summary>
    Private Shared Function SecZs(nodes As List(Of SecNode)) As Double()
        Dim res(nodes.Count - 1) As Double
        For k As Integer = 0 To nodes.Count - 1
            res(k) = nodes(k).Z
        Next
        Return res
    End Function

    ''' <summary>登记一个设计三角（绕向：A→B 沿坡面外推，C 在对侧链上）。</summary>
    Private Shared Sub AddDesignTri(res As List(Of DesignTri), pa As SecNode, pb As SecNode, pc As SecNode,
                                    gid As Integer, level As Integer, isBerm As Boolean)
        Dim t As New DesignTri()
        t.A = pa : t.B = pb : t.C = pc
        t.GroupNo = gid : t.Level = level : t.IsBerm = isBerm
        res.Add(t)
    End Sub

    ''' <summary>
    ''' 两曲面围合实体法：设计曲面 TIN 与地形 TIN 叠合求围合体积。
    ''' 每个设计三角形按地形三角形逐块裁剪（Sutherland–Hodgman），在每块凸多边形上解析积分
    ''' 「地面−设计面」的高度差（两曲面各自线性 → 差也是线性，三角形扇剖分后 ∫dA = Σ 面积×三顶点均值），
    ''' 块内跨零线时再按 d=0 把多边形切成正/负两半分别积分。
    ''' 符号约定：挖方记正、填方记正记录（净方量=挖−填）。
    ''' </summary>
Private Function ComputeQuantitiesSolid(secs As List(Of SlopeSection),
                                            ByRef uncoveredArea As Double,
                                            ByRef triCount As Integer) As Dictionary(Of Integer, GroupQuantity)
        uncoveredArea = 0.0 : triCount = 0
        _uncoveredLog.Clear() : _uncoveredMost = 0.0
        Dim dict As New Dictionary(Of Integer, GroupQuantity)()
        For Each sg As SlopeGroup In _groups
            dict(sg.No) = New GroupQuantity()
        Next
        Dim tris As List(Of DesignTri) = CollectDesignTris(secs)
        triCount = tris.Count
        If tris.Count = 0 Then Return dict
        Dim grid As SolidGrid = BuildTerrainGrid()
        If grid Is Nothing Then Return dict

        Dim cand As New HashSet(Of Integer)()
        For Each t As DesignTri In tris
            Dim q As GroupQuantity = Nothing
            If Not dict.TryGetValue(t.GroupNo, q) OrElse q Is Nothing Then Continue For
            Dim covered As Double = 0.0
            Dim v As Double() = TriCutFill(grid, cand, t.A, t.B, t.C, covered)
            Dim aPlan As Double = v(2)
            If aPlan <= 0.0 Then Continue For
            q.CutVolume += v(0)
            q.FillVolume += v(1)
            ' 马道：水平投影面积取设计三角形平面面积（马道长度不在此累加，由 RebuildBermLens 按几何实测重算）
            Dim lvQ As Integer = Math.Max(1, t.Level)
            If t.IsBerm Then AccD(q.BermArea, lvQ, aPlan)
            If aPlan > covered + 1.0E-6 Then
                Dim miss As Double = aPlan - covered
                uncoveredArea += miss
                If miss > _uncoveredMost Then _uncoveredMost = miss
                If _uncoveredLog.Count < 8 Then
                    _uncoveredLog.Add(Num(miss) & " m² @ (" & ((t.A.X + t.B.X + t.C.X) / 3.0).ToString("0.00") & ", " &
                                     ((t.A.Y + t.B.Y + t.C.Y) / 3.0).ToString("0.00") & ")")
                End If
            End If
            ' 坡面：法向（三维）面积与水平投影面积，按等级累加
            If Not t.IsBerm Then
                Dim a3d As Double = DesignTriArea3D(t.A, t.B, t.C)
                If a3d > Eps Then
                    AccD(q.LevelArea, lvQ, a3d)
                    AccD(q.LevelProj, lvQ, aPlan)
                End If
            End If
        Next
        Return dict
    End Function


    ''' <summary>
    ''' 单片设计三角与地形 TIN 叠合：按地形三角逐块裁剪（Sutherland–Hodgman），在每块凸多边形上解析积分
    ''' 「地面−设计面」的高度差（两曲面各自线性 → 差也是线性，三角形扇剖分后 ∫dA = Σ 面积×三顶点均值），
    ''' 块内跨零线时再按 d=0 把多边形切成正/负两半分别积分。
    ''' 返回 {挖方, 填方, 平面面积}；covered 回传已被地形三角覆盖的平面面积（平面面积减它即落在数模外）。
    ''' </summary>
    Private Shared Function TriCutFill(grid As SolidGrid, cand As HashSet(Of Integer),
                                       a As SecNode, b As SecNode, c As SecNode,
                                       ByRef covered As Double) As Double()
        covered = 0.0
        Dim res As Double() = New Double() {0.0, 0.0, 0.0}
        Dim poly As New List(Of Point2d)()
        poly.Add(New Point2d(a.X, a.Y)) : poly.Add(New Point2d(b.X, b.Y)) : poly.Add(New Point2d(c.X, c.Y))
        Dim aPlan As Double = Math.Abs(PolyArea2(poly))
        If aPlan <= 1.0E-6 Then Return res
        res(2) = aPlan
        If PolyArea2(poly) < 0.0 Then poly.Reverse()

        cand.Clear()
        Dim jx0 As Integer = CInt(Math.Floor((Math.Min(a.X, Math.Min(b.X, c.X)) - grid.MinX) / grid.CellW))
        Dim jx1 As Integer = CInt(Math.Floor((Math.Max(a.X, Math.Max(b.X, c.X)) - grid.MinX) / grid.CellW))
        Dim jy0 As Integer = CInt(Math.Floor((Math.Min(a.Y, Math.Min(b.Y, c.Y)) - grid.MinY) / grid.CellH))
        Dim jy1 As Integer = CInt(Math.Floor((Math.Max(a.Y, Math.Max(b.Y, c.Y)) - grid.MinY) / grid.CellH))
        For iy As Integer = jy0 To jy1
            For ix As Integer = jx0 To jx1
                Dim lst As List(Of Integer) = Nothing
                If grid.Buckets.TryGetValue(iy * (grid.NCell + 1) + ix, lst) Then
                    For Each ti As Integer In lst
                        cand.Add(ti)
                    Next
                End If
            Next
        Next

        For Each ti As Integer In cand
            Dim p0 As TerrainPoint = grid.Points(grid.Tris(ti).I)
            Dim p1 As TerrainPoint = grid.Points(grid.Tris(ti).J)
            Dim p2 As TerrainPoint = grid.Points(grid.Tris(ti).K)
            Dim cp As New List(Of Point2d)()
            cp.Add(New Point2d(p0.X, p0.Y)) : cp.Add(New Point2d(p1.X, p1.Y)) : cp.Add(New Point2d(p2.X, p2.Y))
            If Math.Abs(PolyArea2(cp)) <= 1.0E-9 Then Continue For
            If PolyArea2(cp) < 0.0 Then cp.Reverse()
            Dim ip As List(Of Point2d) = ClipConvexPoly(poly, cp)
            If ip.Count < 3 Then Continue For
            Dim ar As Double = Math.Abs(PolyArea2(ip))
            If ar <= 1.0E-9 Then Continue For
            Dim dv As New List(Of Double)()
            Dim ok As Boolean = True
            For Each pp As Point2d In ip
                Dim zs As Double = PlaneZD(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z, pp.X, pp.Y)
                Dim zg As Double = PlaneZD(p0.X, p0.Y, p0.Z, p1.X, p1.Y, p1.Z, p2.X, p2.Y, p2.Z, pp.X, pp.Y)
                If Double.IsNaN(zs) OrElse Double.IsNaN(zg) Then
                    ok = False
                    Exit For
                End If
                dv.Add(zg - zs)                 ' 地面−设计面：正=挖、负=填
            Next
            If Not ok Then Continue For
            covered += ar
            Dim hasPos As Boolean = False, hasNeg As Boolean = False
            For Each d As Double In dv
                If d > Eps Then hasPos = True
                If d < -Eps Then hasNeg = True
            Next
            If Not hasNeg Then
                res(0) += PolyIntegral2(ip, dv)
            ElseIf Not hasPos Then
                Dim nd As New List(Of Double)()
                For Each d As Double In dv
                    nd.Add(-d)
                Next
                res(1) += PolyIntegral2(ip, nd)
            Else
                ' 块内跨零：按 d=0 直线切成正/负两半，各自积分（挖填分界严格落在零线上）
                Dim ipPos As List(Of Point2d) = ClipHalfPlane(ip, dv, True)
                If ipPos.Count >= 3 Then
                    Dim dp As New List(Of Double)()
                    For Each pp As Point2d In ipPos
                        dp.Add(DiffAtTri(a, b, c, p0, p1, p2, pp.X, pp.Y))
                    Next
                    res(0) += PolyIntegral2(ipPos, dp)
                End If
                Dim ipNeg As List(Of Point2d) = ClipHalfPlane(ip, dv, False)
                If ipNeg.Count >= 3 Then
                    Dim dn As New List(Of Double)()
                    For Each pp As Point2d In ipNeg
                        dn.Add(-DiffAtTri(a, b, c, p0, p1, p2, pp.X, pp.Y))
                    Next
                    res(1) += PolyIntegral2(ipNeg, dn)
                End If
            End If
        Next
        Return res
    End Function

    ''' <summary>最近一次算量用的地形网格索引；同一份数模重复算量不再重建。</summary>
    Private Shared _qtyGridModel As TerrainModel = Nothing
    Private Shared _qtyGridCached As SolidGrid = Nothing

    ''' <summary>按地形三角包围盒分桶建网格索引（两套算法共用）；数模为空或范围退化时返回 Nothing。</summary>
    Private Function BuildTerrainGrid() As SolidGrid
        If _model Is Nothing OrElse _model.Triangles Is Nothing OrElse _model.Triangles.Count = 0 Then Return Nothing
        If _qtyGridCached IsNot Nothing AndAlso _qtyGridModel Is _model Then Return _qtyGridCached
        Dim grid As New SolidGrid()
        grid.Points = _model.Points
        grid.Tris = _model.Triangles
        Dim minX As Double = Double.MaxValue, maxX As Double = Double.MinValue
        Dim minY As Double = Double.MaxValue, maxY As Double = Double.MinValue
        For Each p As TerrainPoint In grid.Points
            If p.X < minX Then minX = p.X
            If p.X > maxX Then maxX = p.X
            If p.Y < minY Then minY = p.Y
            If p.Y > maxY Then maxY = p.Y
        Next
        If maxX <= minX OrElse maxY <= minY Then Return Nothing
        grid.MinX = minX : grid.MinY = minY
        grid.NCell = Math.Max(1, CInt(Math.Sqrt(grid.Tris.Count)))
        grid.CellW = Math.Max(1.0E-6, (maxX - minX) / grid.NCell)
        grid.CellH = Math.Max(1.0E-6, (maxY - minY) / grid.NCell)
        For ti As Integer = 0 To grid.Tris.Count - 1
            Dim p0 As TerrainPoint = grid.Points(grid.Tris(ti).I)
            Dim p1 As TerrainPoint = grid.Points(grid.Tris(ti).J)
            Dim p2 As TerrainPoint = grid.Points(grid.Tris(ti).K)
            Dim ix0 As Integer = Math.Max(0, CInt(Math.Floor((Math.Min(p0.X, Math.Min(p1.X, p2.X)) - minX) / grid.CellW)))
            Dim ix1 As Integer = Math.Min(grid.NCell, CInt(Math.Floor((Math.Max(p0.X, Math.Max(p1.X, p2.X)) - minX) / grid.CellW)))
            Dim iy0 As Integer = Math.Max(0, CInt(Math.Floor((Math.Min(p0.Y, Math.Min(p1.Y, p2.Y)) - minY) / grid.CellH)))
            Dim iy1 As Integer = Math.Min(grid.NCell, CInt(Math.Floor((Math.Max(p0.Y, Math.Max(p1.Y, p2.Y)) - minY) / grid.CellH)))
            For iy As Integer = iy0 To iy1
                For ix As Integer = ix0 To ix1
                    Dim key As Integer = iy * (grid.NCell + 1) + ix
                    Dim lst As List(Of Integer) = Nothing
                    If Not grid.Buckets.TryGetValue(key, lst) Then
                        lst = New List(Of Integer)()
                        grid.Buckets(key) = lst
                    End If
                    lst.Add(ti)
                Next
            Next
        Next
        _qtyGridModel = _model
        _qtyGridCached = grid
        Return grid
    End Function



    ''' <summary>设计三角（三点）与某地形三角形的高差（地面−设计面，挖方为正）。</summary>
    Private Shared Function DiffAtTri(a As SecNode, b As SecNode, c As SecNode,
                                      p0 As TerrainPoint, p1 As TerrainPoint, p2 As TerrainPoint,
                                      x As Double, y As Double) As Double
        Dim zs As Double = PlaneZD(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z, x, y)
        Dim zg As Double = PlaneZD(p0.X, p0.Y, p0.Z, p1.X, p1.Y, p1.Z, p2.X, p2.Y, p2.Z, x, y)
        If Double.IsNaN(zs) OrElse Double.IsNaN(zg) Then Return 0.0
        Return zg - zs
    End Function

    ''' <summary>三点平面的高程插值（三点共线返回 NaN）。</summary>
    Private Shared Function PlaneZD(ax As Double, ay As Double, az As Double,
                                    bx As Double, by As Double, bz As Double,
                                    cx As Double, cy As Double, cz As Double,
                                    x As Double, y As Double) As Double
        Dim ux As Double = bx - ax, uy As Double = by - ay
        Dim vx As Double = cx - ax, vy As Double = cy - ay
        Dim det As Double = ux * vy - uy * vx
        If Math.Abs(det) < 1.0E-12 Then Return Double.NaN
        Dim dzdx As Double = ((bz - az) * vy - (cz - az) * uy) / det
        Dim dzdy As Double = ((cz - az) * ux - (bz - az) * vx) / det
        Return az + dzdx * (x - ax) + dzdy * (y - ay)
    End Function

    ''' <summary>多边形有向面积（逆时针为正）。</summary>
    Private Shared Function PolyArea2(pts As List(Of Point2d)) As Double
        If pts.Count < 3 Then Return 0.0
        Dim a As Double = 0.0
        For i As Integer = 0 To pts.Count - 1
            Dim p As Point2d = pts(i), qq As Point2d = pts((i + 1) Mod pts.Count)
            a += p.X * qq.Y - qq.X * p.Y
        Next
        Return a / 2.0
    End Function

    ''' <summary>凸多边形求交（Sutherland–Hodgman）；两者均按逆时针传入。</summary>
    Private Shared Function ClipConvexPoly(subject As List(Of Point2d), clip As List(Of Point2d)) As List(Of Point2d)
        Dim cur As New List(Of Point2d)(subject)
        For i As Integer = 0 To clip.Count - 1
            If cur.Count = 0 Then Exit For
            Dim a As Point2d = clip(i), b As Point2d = clip((i + 1) Mod clip.Count)
            Dim nx As Double = b.X - a.X, ny As Double = b.Y - a.Y
            Dim nxt As New List(Of Point2d)()
            For j As Integer = 0 To cur.Count - 1
                Dim p As Point2d = cur(j), qq As Point2d = cur((j + 1) Mod cur.Count)
                Dim dp As Double = nx * (p.Y - a.Y) - ny * (p.X - a.X)
                Dim dq As Double = nx * (qq.Y - a.Y) - ny * (qq.X - a.X)
                If dp >= 0.0 Then nxt.Add(p)
                If (dp > 0.0 AndAlso dq < 0.0) OrElse (dp < 0.0 AndAlso dq > 0.0) Then
                    Dim tt As Double = dp / (dp - dq)
                    nxt.Add(New Point2d(p.X + (qq.X - p.X) * tt, p.Y + (qq.Y - p.Y) * tt))
                End If
            Next
            cur = nxt
        Next
        ' 去重合点（含首尾重合）
        Dim res As New List(Of Point2d)()
        For Each p As Point2d In cur
            If res.Count = 0 Then
                res.Add(p)
            Else
                Dim l As Point2d = res(res.Count - 1)
                If Math.Abs(p.X - l.X) > 1.0E-9 OrElse Math.Abs(p.Y - l.Y) > 1.0E-9 Then res.Add(p)
            End If
        Next
        If res.Count > 1 Then
            Dim f As Point2d = res(0), l As Point2d = res(res.Count - 1)
            If Math.Abs(f.X - l.X) <= 1.0E-9 AndAlso Math.Abs(f.Y - l.Y) <= 1.0E-9 Then res.RemoveAt(res.Count - 1)
        End If
        Return res
    End Function

    ''' <summary>按线性函数 d 的零线裁凸多边形，取正值侧（keepPositive=True）或负值侧。</summary>
    Private Shared Function ClipHalfPlane(poly As List(Of Point2d), dv As List(Of Double),
                                          keepPositive As Boolean) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        Dim n As Integer = poly.Count
        If n < 3 Then Return res
        Dim s As Double = If(keepPositive, 1.0, -1.0)
        For i As Integer = 0 To n - 1
            Dim p As Point2d = poly(i), qq As Point2d = poly((i + 1) Mod n)
            Dim dp As Double = dv(i) * s, dq As Double = dv((i + 1) Mod n) * s
            If dp >= 0.0 Then res.Add(p)
            If (dp > 0.0 AndAlso dq < 0.0) OrElse (dp < 0.0 AndAlso dq > 0.0) Then
                Dim tt As Double = dp / (dp - dq)
                res.Add(New Point2d(p.X + (qq.X - p.X) * tt, p.Y + (qq.Y - p.Y) * tt))
            End If
        Next
        Return res
    End Function

    ''' <summary>凸多边形上线性函数 d(x,y) 的积分：三角形扇剖分，∫dA = Σ 面积×(三顶点均值)。</summary>
    Private Shared Function PolyIntegral2(poly As List(Of Point2d), dv As List(Of Double)) As Double
        If poly.Count < 3 OrElse dv.Count <> poly.Count Then Return 0.0
        Dim v As Double = 0.0
        For i As Integer = 1 To poly.Count - 2
            Dim area2 As Double = (poly(i).X - poly(0).X) * (poly(i + 1).Y - poly(0).Y) -
                               (poly(i + 1).X - poly(0).X) * (poly(i).Y - poly(0).Y)
            If area2 < 0.0 Then area2 = -area2
            v += area2 * (dv(0) + dv(i) + dv(i + 1)) / 6.0
        Next
        Return v
    End Function

    ''' <summary>三角形真实三维面积。</summary>
    Private Shared Function DesignTriArea3D(a As SecNode, b As SecNode, c As SecNode) As Double
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim cx As Double = uy * vz - uz * vy
        Dim cy As Double = uz * vx - ux * vz
        Dim cz As Double = ux * vy - uy * vx
        Return 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz)
    End Function


    ''' <summary>字典逐级累加（键不存在即新建）。</summary>
    Private Shared Sub AccD(d As Dictionary(Of Integer, Double), k As Integer, v As Double)
        If d.ContainsKey(k) Then d(k) += v Else d(k) = v
    End Sub



    ''' <summary>
    ''' 断面第 k 段（节点 k→k+1）所属边坡等级：按马道段数分级，不按坡度判。
    ''' 放坡的级界就是马道——设计点 → 第 1 级坡面 → 马道 → 第 2 级坡面 → … → 末级坡面 → 坡口，
    ''' 所以每过一段水平段（马道，IsBermSeg 判定）级号加一，马道本身归上一级。
    ''' 同一级坡面被截断点、补插点切成几小段时级号不变（以前按坡度变化升级，才会出现十几级）。
    ''' </summary>
    Private Function SegmentLevels(nodes As List(Of SecNode)) As Integer()
        Dim n As Integer = nodes.Count
        Dim res(Math.Max(0, n - 1)) As Integer
        Dim lv As Integer = 1
        For k As Integer = 0 To n - 2
            res(k) = lv
            If IsBermSeg(nodes, k) Then lv += 1
        Next
        Return res
    End Function

    ''' <summary>是否为马道段（水平段）：高差不超过水平长度的 2%（且不小于 1 cm 底噪）即视为水平。
    ''' 末段（坡口收尾，可能因交地而近似水平）一律不算马道。</summary>
    Private Shared Function IsBermSeg(nodes As List(Of SecNode), k As Integer) As Boolean
        If k < 0 OrElse k >= nodes.Count - 2 Then Return False
        Dim p As SecNode = nodes(k), q As SecNode = nodes(k + 1)
        Dim len2d As Double = Math.Sqrt((q.X - p.X) ^ 2 + (q.Y - p.Y) ^ 2)
        If len2d <= Eps Then Return False
        Return Math.Abs(q.Z - p.Z) <= Math.Max(0.01, 0.02 * len2d)
    End Function










    ''' <summary>绘制一张表（表格 + 表名）；origin 为表格左下角。layerName 为空时用工程默认的「_表格」层。</summary>
    Private Shared Sub DrawQuantityTable(tr As Transaction, db As Database, btr As BlockTableRecord,
                                         dt As DataTable, origin As Point3d, title As String,
                                         Optional layerName As String = Nothing)
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then Return
        Dim tblLayer As String = If(String.IsNullOrEmpty(layerName), app_name_simple & "_表格", layerName)
        TableHelper.DrawDataTable(btr, tr, db, dt, origin, 0.3, tblLayer)
        Dim sz As Double() = TableHelper.MeasureDataTable(dt, 0.3)
        TextHelper.AddText(btr, tr, db, title, 0.5,
                           New Point3d(origin.X, origin.Y + sz(1) + 0.6, 0), 0.0,
                           TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom,
                           tblLayer, 7)
    End Sub

    ''' <summary>一套算法的挖填总量（都记正数，均含马道面）。</summary>
    Private Shared Sub VolumeSum(qty As Dictionary(Of Integer, GroupQuantity), ByRef cut As Double, ByRef fill As Double)
        cut = 0.0 : fill = 0.0
        For Each kv As KeyValuePair(Of Integer, GroupQuantity) In qty
            cut += kv.Value.CutVolume
            fill += kv.Value.FillVolume
        Next
    End Sub

    ''' <summary>体积/面积数值：Double → Decimal（保留两位）；NaN / 无穷按 0 处理。dt 里的数值一律十进制。</summary>
    Private Shared Function Num(v As Double) As Decimal
        If Double.IsNaN(v) OrElse Double.IsInfinity(v) Then Return 0D
        Return Decimal.Round(CDec(v), 2)
    End Function

    ''' <summary>百分比（保留一位；分母为 0 时返回 0）。</summary>
    Private Shared Function Pct(a As Double, total As Double) As Decimal
        If total <= Eps Then Return 0D
        Return Decimal.Round(CDec(a / total * 100.0), 1)
    End Function

End Class
