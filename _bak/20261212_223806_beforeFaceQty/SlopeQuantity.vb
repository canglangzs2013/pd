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
'''   · 唯一算法：两曲面叠合解析积分（ComputeQuantitiesSolid）；
'''   · 出表版式：单列三张表自上而下——表1 挖填方量 / 表2 坡面面积 / 表3 马道面积；
'''   · 入口：wfpsw 画立面图时在同一事务内直接调用 DrawQuantityLayout 出表（不再询问用户），
'''     表位固定为立面框右侧 8m、顶部与立面框顶对齐（不再由用户点取）。
''' </summary>
Partial Public Class Command_SweepSlope

    ' ===================== 断面缓存（供 hsec / wfp3d 复用） =====================

    ''' <summary>记录本次放坡的断面链与来源图纸名，供 hsec / wfp3d 直接复用，不必重算。
    ''' 同时把断面链节点平铺进全局 dt_nodes（_nodes）并回填射线 id/Tail——阶段一双写并存，数值与原断面链完全一致。</summary>
    Private Shared Sub RememberCache(secs As List(Of SlopeSection), db As Database)
        _cacheSecs = secs
        _cacheSourceFile = db.Filename
        ExportNodesDt(secs)
    End Sub

    ''' <summary>
    ''' 断面链 → 全局节点表 dt_nodes 的平铺导出（阶段一双写）：
    ''' 遍历每条断面，凡是挂了射线（RayRef≠Nothing，即非零点断面）者的节点逐行写入 _nodes，
    ''' 每行标注外键 (Station, RayNo) 与射线引用；零点断面（无射线、仅设计点）按定稿不进表。
    ''' 同时把断面的收尾状态 Tail 回填到射线表对应行（射线终点/长度已在 SyncRays 回填）。
    ''' 节点表与断面链共享同一批 SecNode 对象引用，故 SegNo（DrawPlan 内算出）等后续改动同步可见。
    ''' </summary>
    Private Shared Sub ExportNodesDt(secs As List(Of SlopeSection))
        _nodes.Clear()
        If secs Is Nothing Then Return
        For Each s As SlopeSection In secs
            Dim r As SlopeRay = s.RayRef
            If r Is Nothing Then Continue For   ' 零点断面（无射线）不进节点表
            If r.StationKind = SK_ZERO Then Continue For
            For Each n As SecNode In s.Nodes
                n.Station = r.Station
                n.RayNo = r.RayNo
                n.RayRef = r
                _nodes.Add(n)
            Next
            r.Tail = s.Tail
        Next
    End Sub

    ''' <summary>
    ''' 补齐节点的「与地关系」：已显式标成"未接地"的不动；其余按该点坡面 Z 与地面 Z 的差判定，
    ''' 贴地（|差|≤REL_TOL）视为交地点，按该断面挖/填记入土或出土。可重复调用。
    ''' </summary>
    Private Sub EnsureNodeRel(secs As List(Of SlopeSection))
        If secs Is Nothing Then Return
        For Each s As SlopeSection In secs
            For Each n As SecNode In s.Nodes
                If n.Rel = "" Then n.Rel = RelOf(n, s)
            Next
        Next
    End Sub

    ''' <summary>单点与地关系：坡面在地面以下=入土、以上=出土；无地形=未接地；正好贴地按该断面挖/填定侧。</summary>
    Private Function RelOf(n As SecNode, s As SlopeSection) As String
        If _model Is Nothing Then Return ""
        Dim g As Double? = _model.ElevateAtD(n.X, n.Y)
        If Not g.HasValue Then Return REL_NONE
        Dim dz As Double = n.Z - g.Value
        If Math.Abs(dz) <= REL_TOL Then Return If(s.IsCut, REL_IN, REL_OUT)
        Return If(dz < 0.0, REL_IN, REL_OUT)
    End Function

    ''' <summary>
    ''' 节点表对拍诊断：核对全局 _nodes 与断面链的节点集合数量、外键一致性、射线 Tail 回填。
    ''' 轻量索引路线下断面链与节点表共享同一批 SecNode 引用，本诊断用于让用户确认数据本体平铺无误。
    ''' </summary>
    Private Shared Function CheckTableSync(secs As List(Of SlopeSection)) As String
        Dim expect As Integer = 0
        For Each s As SlopeSection In secs
            Dim r As SlopeRay = s.RayRef
            If r Is Nothing OrElse r.StationKind = SK_ZERO Then Continue For
            expect += s.Nodes.Count
        Next
        Dim badFk As Integer = 0
        For Each n As SecNode In _nodes
            If n.RayRef Is Nothing Then badFk += 1 : Continue For
            If Math.Abs(n.Station - n.RayRef.Station) > 1.0E-6 Then badFk += 1
            If n.RayNo <> n.RayRef.RayNo Then badFk += 1
        Next
        Dim badTail As Integer = 0
        For Each s As SlopeSection In secs
            Dim r As SlopeRay = s.RayRef
            If r Is Nothing OrElse r.StationKind = SK_ZERO Then Continue For
            If r.Tail <> s.Tail Then badTail += 1
        Next
        Dim verdict As String = If(_nodes.Count = expect AndAlso badFk = 0 AndAlso badTail = 0, "一致", "有差异")
        Return "节点表对拍：" & _nodes.Count & "/" & expect & " 节点，外键错位 " & badFk &
               "，Tail 不符 " & badTail & " → " & verdict
    End Function

    ' ===================== 算量出表：两套方法各一列 + 对比列 =====================

    ''' <summary>表格宽度（m）；空表返回 0。</summary>
    Private Shared Function TableWidth(dt As DataTable) As Double
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then Return 0.0
        Return TableHelper.MeasureDataTable(dt, 0.3)(0)
    End Function

    ''' <summary>单列自上而下排表：topY 为第一张表顶标高，返回最后一列底部标高。</summary>
    Private Shared Function DrawTableColumn(tr As Transaction, db As Database, btr As BlockTableRecord,
                                            dts As List(Of DataTable), titles As List(Of String),
                                            x As Double, topY As Double, gapY As Double) As Double
        Dim y As Double = topY
        For i As Integer = 0 To dts.Count - 1
            Dim dt As DataTable = dts(i)
            If dt Is Nothing OrElse dt.Columns.Count = 0 Then Continue For
            Dim sz As Double() = TableHelper.MeasureDataTable(dt, 0.3)
            Dim oy As Double = y - sz(1)
            DrawQuantityTable(tr, db, btr, dt, New Point3d(x, oy, 0), titles(i))
            y = oy - gapY
        Next
        Return y
    End Function

    ''' <summary>
    ''' 算量出表：只出一列——两曲面叠合法（表1 挖填方量 / 表2 坡面面积 / 表3 马道），自上而下。
    ''' anchor 为该列表格左上角，表距 3m。
    ''' </summary>
    Private Sub DrawQuantityLayout(tr As Transaction, db As Database, btr As BlockTableRecord,
                                   secs As List(Of SlopeSection), anchor As Point3d)
        Const GAP_Y As Double = 3.0
        If secs Is Nothing OrElse secs.Count < 2 Then Exit Sub

        Dim uncovered As Double = 0.0, nTri As Integer = 0
        Dim qty As Dictionary(Of Integer, GroupQuantity) = ComputeQuantitiesSolid(secs, uncovered, nTri)
        If qty Is Nothing Then Exit Sub
        RebuildBermLens(secs, qty)
        FillAreasFromFaces(db, tr, qty)      ' 表2/表3 的面积以落图 3D 面（XData）为准，图里没面时保留原断面链结果

        Dim v As DataTable = BuildVolumeTable(qty)
        Dim a As DataTable = BuildAreaTable(qty)
        Dim b As DataTable = BuildBermTable(qty)
        DrawTableColumn(tr, db, btr,
                        New List(Of DataTable) From {v, a, b},
                        QuantityTitles(),
                        anchor.X, anchor.Y, GAP_Y)
    End Sub

    ''' <summary>三张算量表的名字（放坡出表与 wfqty 共用同一份，避免两处各写一套）。</summary>
    Private Shared Function QuantityTitles() As List(Of String)
        Return New List(Of String) From {"表1  边坡挖填工程量统计表（两曲面叠合法）",
                                         "表2  边坡坡面面积统计表（不含马道）",
                                         "表3  边坡马道统计表"}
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
        ''' <summary>各级马道长度（条带内缘/外缘沿纵线水平长度的均值累计；扇形补丁三角只计面积）。</summary>
        Public BermLen As New Dictionary(Of Integer, Double)()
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
        If _model Is Nothing OrElse _model.Triangles Is Nothing OrElse _model.Triangles.Count = 0 Then Return Nothing
        Dim dict As New Dictionary(Of Integer, GroupQuantity)()
        Dim grpByNo As New Dictionary(Of Integer, SlopeGroup)()
        For Each g As SlopeGroup In _groups
            dict(g.No) = New GroupQuantity()
            grpByNo(g.No) = g
        Next
        Dim tris As List(Of DesignTri) = CollectDesignTris(secs)
        triCount = tris.Count
        If tris.Count = 0 Then Return dict

        ' 地形三角形包围盒网格索引（设计三角形逐块找候选，避免全表扫描）
        Dim tp As List(Of TerrainPoint) = _model.Points
        Dim tt As List(Of TerrainTriangle) = _model.Triangles
        Dim tMinX As Double = Double.MaxValue, tMaxX As Double = Double.MinValue
        Dim tMinY As Double = Double.MaxValue, tMaxY As Double = Double.MinValue
        For Each p As TerrainPoint In tp
            If p.X < tMinX Then tMinX = p.X
            If p.X > tMaxX Then tMaxX = p.X
            If p.Y < tMinY Then tMinY = p.Y
            If p.Y > tMaxY Then tMaxY = p.Y
        Next
        If tMaxX <= tMinX OrElse tMaxY <= tMinY Then Return dict
        Dim nCell As Integer = Math.Max(1, CInt(Math.Sqrt(tt.Count)))
        Dim cw As Double = Math.Max(1.0E-6, (tMaxX - tMinX) / nCell)
        Dim ch As Double = Math.Max(1.0E-6, (tMaxY - tMinY) / nCell)
        Dim grid As New Dictionary(Of Integer, List(Of Integer))()
        For ti As Integer = 0 To tt.Count - 1
            Dim p0 As TerrainPoint = tp(tt(ti).I), p1 As TerrainPoint = tp(tt(ti).J), p2 As TerrainPoint = tp(tt(ti).K)
            Dim x0 As Double = Math.Min(p0.X, Math.Min(p1.X, p2.X)), x1 As Double = Math.Max(p0.X, Math.Max(p1.X, p2.X))
            Dim y0 As Double = Math.Min(p0.Y, Math.Min(p1.Y, p2.Y)), y1 As Double = Math.Max(p0.Y, Math.Max(p1.Y, p2.Y))
            Dim ix0 As Integer = CInt(Math.Floor((x0 - tMinX) / cw)), ix1 As Integer = CInt(Math.Floor((x1 - tMinX) / cw))
            Dim iy0 As Integer = CInt(Math.Floor((y0 - tMinY) / ch)), iy1 As Integer = CInt(Math.Floor((y1 - tMinY) / ch))
            If ix0 < 0 Then ix0 = 0
            If iy0 < 0 Then iy0 = 0
            If ix1 > nCell Then ix1 = nCell
            If iy1 > nCell Then iy1 = nCell
            For iy As Integer = iy0 To iy1
                For ix As Integer = ix0 To ix1
                    Dim key As Integer = iy * (nCell + 1) + ix
                    Dim lst As List(Of Integer) = Nothing
                    If Not grid.TryGetValue(key, lst) Then
                        lst = New List(Of Integer)()
                        grid(key) = lst
                    End If
                    lst.Add(ti)
                Next
            Next
        Next

        Dim cand As New HashSet(Of Integer)()
        For Each t As DesignTri In tris
            Dim q As GroupQuantity = Nothing
            If Not dict.TryGetValue(t.GroupNo, q) OrElse q Is Nothing Then Continue For
            Dim poly As New List(Of Point2d)()
            poly.Add(New Point2d(t.A.X, t.A.Y))
            poly.Add(New Point2d(t.B.X, t.B.Y))
            poly.Add(New Point2d(t.C.X, t.C.Y))
            Dim aPlan As Double = Math.Abs(PolyArea2(poly))
            If aPlan <= 1.0E-6 Then Continue For
            If PolyArea2(poly) < 0.0 Then poly.Reverse()

            cand.Clear()
            Dim bx0 As Double = Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)), bx1 As Double = Math.Max(t.A.X, Math.Max(t.B.X, t.C.X))
            Dim by0 As Double = Math.Min(t.A.Y, Math.Min(t.B.Y, t.C.Y)), by1 As Double = Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y))
            Dim jx0 As Integer = CInt(Math.Floor((bx0 - tMinX) / cw)), jx1 As Integer = CInt(Math.Floor((bx1 - tMinX) / cw))
            Dim jy0 As Integer = CInt(Math.Floor((by0 - tMinY) / ch)), jy1 As Integer = CInt(Math.Floor((by1 - tMinY) / ch))
            For iy As Integer = jy0 To jy1
                For ix As Integer = jx0 To jx1
                    Dim lst As List(Of Integer) = Nothing
                    If grid.TryGetValue(iy * (nCell + 1) + ix, lst) Then
                        For Each ti As Integer In lst
                            cand.Add(ti)
                        Next
                    End If
                Next
            Next

            Dim covered As Double = 0.0, vCut As Double = 0.0, vFill As Double = 0.0
            For Each ti As Integer In cand
                Dim p0 As TerrainPoint = tp(tt(ti).I), p1 As TerrainPoint = tp(tt(ti).J), p2 As TerrainPoint = tp(tt(ti).K)
                Dim cp As New List(Of Point2d)()
                cp.Add(New Point2d(p0.X, p0.Y))
                cp.Add(New Point2d(p1.X, p1.Y))
                cp.Add(New Point2d(p2.X, p2.Y))
                If Math.Abs(PolyArea2(cp)) <= 1.0E-9 Then Continue For
                If PolyArea2(cp) < 0.0 Then cp.Reverse()
                Dim ip As List(Of Point2d) = ClipConvexPoly(poly, cp)
                If ip.Count < 3 Then Continue For
                Dim ar As Double = Math.Abs(PolyArea2(ip))
                If ar <= 1.0E-9 Then Continue For
                Dim dv As New List(Of Double)()
                Dim ok As Boolean = True
                For Each pp As Point2d In ip
                    Dim zs As Double = PlaneZD(t.A.X, t.A.Y, t.A.Z, t.B.X, t.B.Y, t.B.Z,
                                               t.C.X, t.C.Y, t.C.Z, pp.X, pp.Y)
                    Dim zg As Double = PlaneZD(p0.X, p0.Y, p0.Z, p1.X, p1.Y, p1.Z,
                                               p2.X, p2.Y, p2.Z, pp.X, pp.Y)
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
                    vCut += PolyIntegral2(ip, dv)
                ElseIf Not hasPos Then
                    Dim nd As New List(Of Double)()
                    For Each d As Double In dv
                        nd.Add(-d)
                    Next
                    vFill += PolyIntegral2(ip, nd)
                Else
                    ' 块内跨零：按 d=0 直线切成正/负两半，各自积分（挖填分界严格落在零线上）
                    Dim ipPos As List(Of Point2d) = ClipHalfPlane(ip, dv, True)
                    If ipPos.Count >= 3 Then
                        Dim dp As New List(Of Double)()
                        For Each pp As Point2d In ipPos
                            dp.Add(DiffAtSolidTri(t, p0, p1, p2, pp.X, pp.Y))
                        Next
                        vCut += PolyIntegral2(ipPos, dp)
                    End If
                    Dim ipNeg As List(Of Point2d) = ClipHalfPlane(ip, dv, False)
                    If ipNeg.Count >= 3 Then
                        Dim dn As New List(Of Double)()
                        For Each pp As Point2d In ipNeg
                            dn.Add(-DiffAtSolidTri(t, p0, p1, p2, pp.X, pp.Y))
                        Next
                        vFill += PolyIntegral2(ipNeg, dn)
                    End If
                End If
            Next

            q.CutVolume += vCut
            q.FillVolume += vFill
            ' 马道：水平投影面积取设计三角形平面面积（马道长度不在此累加，由 RebuildBermLens 按几何实测重算）
            Dim lvQ As Integer = Math.Max(1, t.Level)
            If t.IsBerm Then AccD(q.BermArea, lvQ, aPlan)
            If aPlan > covered + 1.0E-6 Then uncoveredArea += aPlan - covered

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
    ''' 表2 坡面面积、表3 马道面积的兜底取数（按落图 3D 面的 XData 统计）：只有本次成面的内存汇总
    ''' 和逐面明细表都没有时才走这里（跨会话——重启 CAD 后内存里没有面的情况），
    ''' 否则表2/表3 直接取 `_faceAreaAcc` / `_faceDetailDt`，这里的结果用不上，不必再遍历整张图。
    ''' 部位=坡面的面按空间面积与投影面积、部位=马道的面按投影面积，各归到其边坡编号与等级
    ''' （面的等级按放坡参数 Z 判定，不再用断面链分级——那套分级严重偏高）。
    ''' 图内没有带属性的 3D 面时不动原断面链结果，返回 False。
    ''' </summary>
    Private Shared Function FillAreasFromFaces(db As Database, tr As Transaction,
                                               qty As Dictionary(Of Integer, GroupQuantity)) As Boolean
        If (_faceAreaAcc IsNot Nothing AndAlso _faceAreaAcc.Count > 0) OrElse
           (_faceDetailDt IsNot Nothing AndAlso _faceDetailDt.Rows.Count > 0) Then Return False
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        Dim ms As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
        Dim slopeArea As New Dictionary(Of Integer, Double)()   ' 键 = 边坡编号*1000+等级
        Dim bermArea As New Dictionary(Of Integer, Double)()
        Dim n As Integer = 0
        For Each id As ObjectId In ms
            Dim face As Face = TryCast(tr.GetObject(id, OpenMode.ForRead), Face)
            If face Is Nothing Then Continue For
            Dim offset As Integer = 0
            Dim vals As List(Of TypedValue) = FaceValsOf(face, offset)
            If vals Is Nothing OrElse vals.Count < 8 + offset Then Continue For
            Dim grp As Integer = CInt(vals(offset + 1).Value), lv As Integer = CInt(vals(offset + 2).Value)
            Dim isBerm As Boolean = CStr(vals(offset + 3).Value) = "马道"
            If grp < 1 OrElse lv < 1 OrElse Not qty.ContainsKey(grp) Then Continue For
            Dim d As Dictionary(Of Integer, Double) = If(isBerm, bermArea, slopeArea)
            Dim a As Double = CDbl(vals(offset + If(isBerm, 7, 6)).Value)     ' 马道取投影面积、坡面取空间面积
            Dim key As Integer = grp * 1000 + lv
            If d.ContainsKey(key) Then d(key) += a Else d(key) = a
            n += 1
        Next
        If n = 0 Then Return False
        For Each q As GroupQuantity In qty.Values
            q.LevelArea.Clear() : q.LevelProj.Clear() : q.BermArea.Clear()
        Next
        For Each kv As KeyValuePair(Of Integer, Double) In slopeArea
            qty(kv.Key \ 1000).LevelArea(kv.Key Mod 1000) = kv.Value
        Next
        For Each kv As KeyValuePair(Of Integer, Double) In bermArea
            qty(kv.Key \ 1000).BermArea(kv.Key Mod 1000) = kv.Value
        Next
        Return True
    End Function

    ''' <summary>
    ''' 3D 面自检行：片数、面号范围、重复面号数、各边坡最大级别。
    ''' 面号由 wf3dface 每批从 1 起编，同一面号最多 2 片（四边形拆三角），
    ''' 出现 3 片以上说明图上叠了多批面；最大级别超出放坡参数级数说明这批面是按另一套参数写的。
    ''' 只报事实，不改数据。
    ''' </summary>
    Private Shared Function FaceStatLine(db As Database, tr As Transaction) As String
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        Dim ms As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
        Dim faceCount As New Dictionary(Of Integer, Integer)(), maxLevel As New Dictionary(Of Integer, Integer)()
        Dim total As Integer = 0
        For Each id As ObjectId In ms
            Dim face As Face = TryCast(tr.GetObject(id, OpenMode.ForRead), Face)
            If face Is Nothing Then Continue For
            Dim offset As Integer = 0
            Dim vals As List(Of TypedValue) = FaceValsOf(face, offset)
            If vals Is Nothing OrElse vals.Count < 8 + offset Then Continue For
            Dim no As Integer = CInt(vals(offset).Value)
            Dim grp As Integer = CInt(vals(offset + 1).Value), lv As Integer = CInt(vals(offset + 2).Value)
            total += 1
            Dim c As Integer = 0
            faceCount(no) = If(faceCount.TryGetValue(no, c), c + 1, 1)
            Dim m As Integer = 0
            maxLevel(grp) = If(maxLevel.TryGetValue(grp, m) AndAlso m > lv, m, lv)
        Next
        If total = 0 Then Return ""
        Dim lo As Integer = Integer.MaxValue, hi As Integer = 0, repeated As Integer = 0
        For Each kv As KeyValuePair(Of Integer, Integer) In faceCount
            lo = Math.Min(lo, kv.Key) : hi = Math.Max(hi, kv.Key)
            If kv.Value > 2 Then repeated += 1
        Next
        Dim sb As New System.Text.StringBuilder()
        sb.Append("3D 面 ").Append(total).Append(" 片，面号 ").Append(lo).Append("~").Append(hi)
        If repeated > 0 Then
            sb.Append("；其中 ").Append(repeated).Append(" 个面号出现 3 片以上（图上叠了多批面，请删掉旧面重新生成）")
        End If
        For Each kv As KeyValuePair(Of Integer, Integer) In maxLevel
            sb.Append(vbLf).Append("    边坡 ").Append(kv.Key).Append(" 面上最大级别 ").Append(kv.Value)
        Next
        Return sb.ToString()
    End Function

    ''' <summary>设计三角形与某地形三角形的高差（地面−设计面，挖方为正）。</summary>
    Private Shared Function DiffAtSolidTri(t As DesignTri, p0 As TerrainPoint, p1 As TerrainPoint, p2 As TerrainPoint,
                                           x As Double, y As Double) As Double
        Dim zs As Double = PlaneZD(t.A.X, t.A.Y, t.A.Z, t.B.X, t.B.Y, t.B.Z, t.C.X, t.C.Y, t.C.Z, x, y)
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

    ''' <summary>挖/填方量累计（挖正填负拆到两侧：本侧为正记本侧，为负记对侧）。</summary>
    Private Shared Sub AccVol(ByRef cut As Double, ByRef fill As Double,
                              vol As Double, isFill As Boolean)
        If vol >= 0.0 Then
            If isFill Then fill += vol Else cut += vol
        Else
            If isFill Then cut -= vol Else fill -= vol
        End If
    End Sub

    ''' <summary>字典逐级累加（键不存在即新建）。</summary>
    Private Shared Sub AccD(d As Dictionary(Of Integer, Double), k As Integer, v As Double)
        If d.ContainsKey(k) Then d(k) += v Else d(k) = v
    End Sub

    ''' <summary>
    ''' 马道长度改按落图线表实测：dt_plan_line 里类型=马道的线，取其 dt_plan_node 节点折线的水平长度，
    ''' 按「边坡编号 + 级别」累加。线表是断面偏移生成的原样数据（只留端头/转折点），
    ''' 长度不受断面间距限制，也不依赖相邻断面节点能否配对上。本次没跑平面放坡返回 False。
    ''' </summary>
    Private Shared Function FillBermLensFromDt(qty As Dictionary(Of Integer, GroupQuantity)) As Boolean
        If _planLinesDt Is Nothing OrElse _planNodesDt Is Nothing OrElse _planLinesDt.Rows.Count = 0 Then Return False
        Dim filled As Boolean = False
        For Each ln As DataRow In _planLinesDt.Rows
            If ln("类型").ToString() <> "马道" Then Continue For
            Dim lineNo As Integer = CInt(ln("LineNo"))
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(CInt(ln("GroupNo")), q) OrElse q Is Nothing Then Continue For
            Dim pts As New List(Of Point3d)()
            For Each p As DataRow In _planNodesDt.Rows
                If CInt(p("LineNo")) = lineNo Then pts.Add(New Point3d(CDbl(p("X")), CDbl(p("Y")), CDbl(p("Z"))))
            Next
            Dim len As Double = 0.0
            For k As Integer = 1 To pts.Count - 1
                len += Math.Sqrt((pts(k).X - pts(k - 1).X) ^ 2 + (pts(k).Y - pts(k - 1).Y) ^ 2)
            Next
            If len <= Eps Then len = Math.Abs(CDbl(ln("末桩号")) - CDbl(ln("首桩号")))
            If len <= Eps Then Continue For
            AccD(q.BermLen, Math.Max(1, CInt(ln("Level"))), len)
            filled = True
        Next
        Return filled
    End Function

    ''' <summary>
    ''' 各级马道长度（几何实测，替代原先"面积/设定宽度"的折算）：相邻两断面同一马道段配对，
    ''' 取内缘、外缘沿纵线水平长度的均值；断面节点数不等时只配公共前缀（角部条带只计面积不计长度）。
    ''' 重算前先清空各级长度，故与放坡参数的带宽无关，带宽变化也测得准。
    ''' </summary>
    Private Sub RebuildBermLens(secs As List(Of SlopeSection), qty As Dictionary(Of Integer, GroupQuantity))
        For Each kv As KeyValuePair(Of Integer, GroupQuantity) In qty
            kv.Value.BermLen.Clear()
        Next
        If FillBermLensFromDt(qty) Then Return          ' 有线表就按落图的马道线实测
        If secs Is Nothing OrElse secs.Count < 2 Then Return
        Dim chains As List(Of List(Of SecNode)) = BuildQtyChains(secs)
        For i As Integer = 0 To secs.Count - 2
            Dim a As SlopeSection = secs(i), b As SlopeSection = secs(i + 1)
            Dim na As List(Of SecNode) = chains(i), nb As List(Of SecNode) = chains(i + 1)
            Dim gid As Integer = If(a.GroupId <> 0, a.GroupId, b.GroupId)
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(gid, q) OrElse q Is Nothing Then Continue For
            Dim lvA As Integer() = SegmentLevels(na)
            Dim common As Integer = Math.Min(na.Count, nb.Count)
            For k As Integer = 0 To common - 2
                If Not IsBermSeg(na, k) OrElse Not IsBermSeg(nb, k) Then Continue For
                Dim lenInner As Double = Math.Sqrt((nb(k).X - na(k).X) ^ 2 + (nb(k).Y - na(k).Y) ^ 2)
                Dim lenOuter As Double = Math.Sqrt((nb(k + 1).X - na(k + 1).X) ^ 2 + (nb(k + 1).Y - na(k + 1).Y) ^ 2)
                AccD(q.BermLen, Math.Max(1, lvA(k)), (lenInner + lenOuter) / 2.0)
            Next
        Next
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

    ''' <summary>
    ''' 表1：按边坡编号统计方量，不再分边坡等级——一个边坡一行，末行合计。
    ''' 边坡类型（挖方/填方）只按设计纵线划分，实际一段边坡可能局部挖、局部填，
    ''' 所以挖方量与填方量各自独立累计，不做「净量」正负号折算。
    ''' </summary>
    Private Function BuildVolumeTable(qty As Dictionary(Of Integer, GroupQuantity)) As DataTable
        Dim dt As New DataTable("边坡工程量")
        Dim heads As String() = {"边坡编号", "边坡名称", "边坡类型", "挖方量(m³)", "填方量(m³)"}
        For Each h As String In heads
            dt.Columns.Add(h, If(h.EndsWith("(m³)", StringComparison.Ordinal), GetType(Decimal), GetType(String)))
        Next
        Dim sumCut As Double = 0.0, sumFill As Double = 0.0
        For Each g As SlopeGroup In _groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture), g.Name, g.Type,
                        Num(q.CutVolume), Num(q.FillVolume))
            sumCut += q.CutVolume : sumFill += q.FillVolume
        Next
        dt.Rows.Add("合计", "", "", Num(sumCut), Num(sumFill))
        Return dt
    End Function

    ''' <summary>
    ''' 表2/表3 的面积取数（三级兜底）：① 本次成面的内存汇总 `_faceAreaAcc`——与「3D 面各级面积统计表」
    ''' 同一份数、未舍入，两表逐级必然相等；② 逐面明细表 `_faceDetailDt`（每片面积已舍到 3 位，跨会话时用）；
    ''' ③ 都没有返回 Nothing，调用方退回断面链三角累加。
    ''' </summary>
    Private Shared Function FaceAreaByLevel() As Dictionary(Of String, Double())
        Dim res As New Dictionary(Of String, Double())()
        If _faceAreaAcc IsNot Nothing AndAlso _faceAreaAcc.Count > 0 Then
            For Each kv As KeyValuePair(Of Long, Double()) In _faceAreaAcc
                res(AreaKey(CInt(kv.Key >> 17), CInt((kv.Key >> 1) And &H7FFF), (kv.Key And 1L) = 1L)) = kv.Value
            Next
            Return res
        End If
        If _faceDetailDt Is Nothing OrElse _faceDetailDt.Rows.Count = 0 Then Return Nothing
        For Each r As DataRow In _faceDetailDt.Rows
            Dim key As String = AreaKey(CInt(r("边坡编号")), CInt(r("级别")), CStr(r("部位")) = "马道")
            Dim rec As Double() = Nothing
            If Not res.TryGetValue(key, rec) Then rec = New Double() {0.0, 0.0} : res(key) = rec
            rec(0) += Double.Parse(If(r("投影面积(m²)").ToString(), "0"), CultureInfo.InvariantCulture)
            rec(1) += Double.Parse(If(r("空间面积(m²)").ToString(), "0"), CultureInfo.InvariantCulture)
        Next
        Return res
    End Function

    ''' <summary>面积键：边坡编号|级别|坡面/马道。</summary>
    Private Shared Function AreaKey(grpNo As Integer, level As Integer, isBerm As Boolean) As String
        Return grpNo.ToString(CultureInfo.InvariantCulture) & "|" & level.ToString(CultureInfo.InvariantCulture) &
               "|" & If(isBerm, "马道", "坡面")
    End Function

    ''' <summary>取某段某级的面积：坡面取法向（空间）面积或水平投影面积，马道恒取水平投影面积；没有该键返回 0。</summary>
    Private Shared Function FaceArea(fa As Dictionary(Of String, Double()), grpNo As Integer,
                                      level As Integer, isBerm As Boolean,
                                      Optional projection As Boolean = False) As Double
        If fa Is Nothing Then Return 0.0
        Dim rec As Double() = Nothing
        Dim key As String = AreaKey(grpNo, level, isBerm)
        If Not fa.TryGetValue(key, rec) Then Return 0.0
        If projection OrElse isBerm Then Return rec(0)
        Return rec(1)
    End Function

    ''' <summary>某段在落图 3D 面里实际出现的最高坡面级别（键格式 边坡编号|级别|部位）；没有面返回 0。</summary>
    Private Shared Function FaceMaxLevel(fa As Dictionary(Of String, Double()), grpNo As Integer) As Integer
        If fa Is Nothing Then Return 0
        Dim pref As String = grpNo.ToString(CultureInfo.InvariantCulture) & "|"
        Dim res As Integer = 0
        For Each k As String In fa.Keys
            If k.StartsWith(pref, StringComparison.Ordinal) AndAlso k.EndsWith("|坡面", StringComparison.Ordinal) Then
                Dim lv As Integer = 0
                If Integer.TryParse(k.Substring(pref.Length).Split("|"c)(0), lv) AndAlso lv > res Then res = lv
            End If
        Next
        Return res
    End Function

    ''' <summary>表2：按边坡编号细分各级坡面的水平投影面积与法向面积（马道不计）。</summary>
    Private Function BuildAreaTable(qty As Dictionary(Of Integer, GroupQuantity)) As DataTable
        Dim dt As New DataTable("边坡坡面面积")
        Dim heads As String() = {"边坡编号", "边坡名称", "边坡类型", "边坡等级",
                                 "投影面积(m²)", "法向面积(m²)", "比例(%)"}
        For Each h As String In heads
            dt.Columns.Add(h, If(h.EndsWith(")", StringComparison.Ordinal), GetType(Decimal), GetType(String)))
        Next
        Dim sAll As Double = 0.0, sAllP As Double = 0.0
        Dim fa As Dictionary(Of String, Double()) = FaceAreaByLevel()
        For Each g As SlopeGroup In _groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            Dim maxLv As Integer = FaceMaxLevel(fa, g.No)
            If maxLv = 0 Then
                maxLv = 1
                For Each kv As KeyValuePair(Of Integer, Double) In q.LevelArea
                    If kv.Value > Eps AndAlso kv.Key > maxLv Then maxLv = kv.Key
                Next
            End If
            Dim sum As Double = 0.0, sumP As Double = 0.0
            For lv As Integer = 1 To maxLv
                sum += LevelAreaOf(fa, q, g.No, lv, False)
                sumP += LevelAreaOf(fa, q, g.No, lv, True)
            Next
            For lv As Integer = 1 To maxLv
                Dim a As Double = LevelAreaOf(fa, q, g.No, lv, False)
                dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture),
                            g.Name,
                            g.Type, lv.ToString(CultureInfo.InvariantCulture),
                            Num(LevelAreaOf(fa, q, g.No, lv, True)), Num(a), Pct(a, sum))
            Next
            dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture),
                        g.Name,
                        g.Type, "小计", Num(sumP), Num(sum), 100D)
            sAll += sum : sAllP += sumP
        Next
        dt.Rows.Add("合计", "", "", "", Num(sAllP), Num(sAll), If(sAll > Eps, 100D, 0D))
        Return dt
    End Function

    ''' <summary>某段某级坡面的面积：有落图 3D 面就取面属性，没面时退回断面链三角累加；
    ''' projection 取水平投影面积，否则法向（空间）面积。</summary>
    Private Shared Function LevelAreaOf(fa As Dictionary(Of String, Double()), q As GroupQuantity,
                                       grpNo As Integer, level As Integer, projection As Boolean) As Double
        If fa IsNot Nothing Then Return FaceArea(fa, grpNo, level, False, projection)
        Dim d As Dictionary(Of Integer, Double) = If(projection, q.LevelProj, q.LevelArea)
        Dim v As Double = 0.0
        d.TryGetValue(level, v)
        Return v
    End Function

    ''' <summary>表3：按边坡编号分边坡等级统计马道投影面积与马道长度。
    ''' 只列该段实际有马道的等级（不按 1..最大级补 0 行）；无马道的段整段不出；每段小计，末行合计；
    ''' 凹角扇形补丁三角只计面积不计长度。</summary>
    Private Function BuildBermTable(qty As Dictionary(Of Integer, GroupQuantity)) As DataTable
        Dim dt As New DataTable("边坡马道面积")
        Dim heads As String() = {"边坡编号", "边坡名称", "边坡类型", "边坡等级",
                                 "马道投影面积(m²)", "马道长度(m)"}
        For Each h As String In heads
            dt.Columns.Add(h, If(h.EndsWith(")", StringComparison.Ordinal), GetType(Decimal), GetType(String)))
        Next
        Dim sAll As Double = 0.0, sLen As Double = 0.0
        Dim fa As Dictionary(Of String, Double()) = FaceAreaByLevel()
        For Each g As SlopeGroup In _groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            Dim levels As List(Of Integer) = BermLevels(q)
            If levels.Count = 0 Then Continue For
            Dim sumA As Double = 0.0, sumL As Double = 0.0
            For Each lv As Integer In levels
                Dim a As Double = If(fa Is Nothing, If(q.BermArea.ContainsKey(lv), q.BermArea(lv), 0.0),
                                     FaceArea(fa, g.No, lv, True))
                Dim l As Double = 0.0
                q.BermLen.TryGetValue(lv, l)
                sumA += a : sumL += l
                dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture), g.Name, g.Type,
                            lv.ToString(CultureInfo.InvariantCulture), Num(a), Num(l))
            Next
            dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture), g.Name, g.Type,
                        "小计", Num(sumA), Num(sumL))
            sAll += sumA : sLen += sumL
        Next
        dt.Rows.Add("合计", "", "", "", Num(sAll), Num(sLen))
        Return dt
    End Function

    ''' <summary>该边坡段实际有马道的等级（面积或长度非零的等级键，升序）；
    ''' 只被写过 0 值的等级不算，从而表格行数与该段实际马道级数一致。</summary>
    Private Shared Function BermLevels(q As GroupQuantity) As List(Of Integer)
        Dim res As New List(Of Integer)()
        For Each kv As KeyValuePair(Of Integer, Double) In q.BermArea
            If kv.Value > Eps AndAlso Not res.Contains(kv.Key) Then res.Add(kv.Key)
        Next
        For Each kv As KeyValuePair(Of Integer, Double) In q.BermLen
            If kv.Value > Eps AndAlso Not res.Contains(kv.Key) Then res.Add(kv.Key)
        Next
        res.Sort()
        Return res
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
