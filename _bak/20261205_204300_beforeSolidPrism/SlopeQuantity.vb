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
'''   · 两套算法并存、字段同构（GroupQuantity）：棱柱法（断面法）/ 两曲面叠合解析积分；
'''   · 出表版式：第1列棱柱法（表1-1 方量 / 1-2 法向面积 / 1-3 马道）自上而下，
'''     第2列两曲面叠合法（表2-1 / 2-2 / 2-3）同结构自上而下，第3列为两方案净方量对比表；
'''   · 入口：wfpsw 画完立面图后提问"是否计算边坡工程量"（默认否），选是才调用 DrawQuantityLayout，
'''     表位固定为立面框右侧 8m、顶部与立面框顶对齐（不再由用户点取）；原独立命令 wfpq 已删除。
''' </summary>
Partial Public Class Command_SweepSlope
    ' ===================== 断面缓存（供 hsec / wfp3d 复用） =====================

    ''' <summary>记录本次放坡的断面链与来源图纸名，供 hsec / wfp3d 直接复用，不必重算。
    ''' 同时把断面链节点平铺进全局 dt_nodes（_nodesDt）并回填射线 id/Tail——阶段一双写并存，数值与原断面链完全一致。</summary>
    Private Shared Sub RememberCache(secs As List(Of SlopeSection), db As Database)
        _cacheSecs = secs
        _cacheSourceFile = db.Filename
        ExportNodesDt(secs)
    End Sub

    ''' <summary>
    ''' 断面链 → 全局节点表 dt_nodes 的平铺导出（阶段一双写）：
    ''' 遍历每条断面，凡是挂了射线（RayRef≠Nothing，即非零点断面）者的节点逐行写入 _nodesDt，
    ''' 每行标注外键 (Station, RayNo) 与射线引用；零点断面（无射线、仅设计点）按定稿不进表。
    ''' 同时把断面的收尾状态 Tail 回填到射线表对应行（射线终点/长度已在 SyncRays 回填）。
    ''' 节点表与断面链共享同一批 SecNode 对象引用，故 SegNo（DrawPlan 内算出）等后续改动同步可见。
    ''' </summary>
    Private Shared Sub ExportNodesDt(secs As List(Of SlopeSection))
        _nodesDt.Clear()
        If secs Is Nothing Then Return
        For Each s As SlopeSection In secs
            Dim r As SlopeRay = s.RayRef
            If r Is Nothing Then Continue For   ' 零点断面（无射线）不进节点表
            If r.StationKind = SK_ZERO Then Continue For
            For Each n As SecNode In s.Nodes
                n.Station = r.Station
                n.RayNo = r.RayNo
                n.RayRef = r
                _nodesDt.Add(n)
            Next
            r.Tail = s.Tail
        Next
    End Sub

    ''' <summary>
    ''' 节点表对拍诊断：核对全局 _nodesDt 与断面链的节点集合数量、外键一致性、射线 Tail 回填。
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
        For Each n As SecNode In _nodesDt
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
        Dim verdict As String = If(_nodesDt.Count = expect AndAlso badFk = 0 AndAlso badTail = 0, "一致", "有差异")
        Return "节点表对拍：" & _nodesDt.Count & "/" & expect & " 节点，外键错位 " & badFk &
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
    ''' 算量出表统一版式：第1列棱柱法（表1-1 方量 / 表1-2 法向面积 / 表1-3 马道），
    ''' 第2列两曲面叠合法（表2-1 / 2-2 / 2-3，同口径同结构），
    ''' 第3列两方案对比（表3-1 净方量 / 3-2 法向面积 / 3-3 马道面积与长度）。
    ''' 三列并排、各列自上而下；anchor 为整组表格左上角，列距 6m、表距 3m。
    ''' 两套算法的 GroupQuantity 字段完全同构，三个表构建函数对两套结果通用。
    ''' </summary>
    Private Sub DrawQuantityLayout(tr As Transaction, db As Database, btr As BlockTableRecord,
                                   secs As List(Of SlopeSection), anchor As Point3d)
        Const GAP_X As Double = 6.0
        Const GAP_Y As Double = 3.0
        If secs Is Nothing OrElse secs.Count < 2 Then Exit Sub

        Dim qtyA As Dictionary(Of Integer, GroupQuantity) = ComputeQuantities(secs)
        Dim uncovered As Double = 0.0, nTri As Integer = 0
        Dim qtyB As Dictionary(Of Integer, GroupQuantity) = ComputeQuantitiesSolid(secs, uncovered, nTri)

        Dim aV As DataTable = BuildVolumeTable(qtyA)
        Dim aA As DataTable = BuildAreaTable(qtyA)
        Dim aB As DataTable = BuildBermTable(qtyA)
        Dim bV As DataTable = Nothing, bA As DataTable = Nothing, bB As DataTable = Nothing
        If qtyB IsNot Nothing Then
            bV = BuildVolumeTable(qtyB) : bA = BuildAreaTable(qtyB) : bB = BuildBermTable(qtyB)
        End If
        Dim cmp As List(Of DataTable) = Nothing
        If qtyB IsNot Nothing Then
            cmp = New List(Of DataTable) From {
                BuildCompareTableBy(qtyA, qtyB, {"净方量"}, {"(m³)"},
                                    Function(q As GroupQuantity) New Double() {q.NetVolume},
                                    Function(q As GroupQuantity) New Double() {q.NetVolume}),
                BuildCompareTableBy(qtyA, qtyB, {"法向面积"}, {"(m²)"},
                                    Function(q As GroupQuantity) New Double() {SumDict(q.LevelArea)},
                                    Function(q As GroupQuantity) New Double() {SumDict(q.LevelArea)}),
                BuildCompareTableBy(qtyA, qtyB, {"马道面积", "马道长度"}, {"(m²)", "(m)"},
                                    Function(q As GroupQuantity) New Double() {SumDict(q.BermArea), SumDict(q.BermLen)},
                                    Function(q As GroupQuantity) New Double() {SumDict(q.BermArea), SumDict(q.BermLen)})
            }
        End If

        Dim w1 As Double = Math.Max(TableWidth(aV), Math.Max(TableWidth(aA), TableWidth(aB)))
        Dim w2 As Double = If(qtyB IsNot Nothing,
                              Math.Max(TableWidth(bV), Math.Max(TableWidth(bA), TableWidth(bB))), 0.0)
        Dim w3 As Double = 0.0
        If cmp IsNot Nothing Then
            For Each t As DataTable In cmp
                w3 = Math.Max(w3, TableWidth(t))
            Next
        End If
        Dim x1 As Double = anchor.X
        Dim x2 As Double = x1 + w1 + GAP_X
        Dim x3 As Double = x2 + w2 + GAP_X

        DrawTableColumn(tr, db, btr,
                        New List(Of DataTable) From {aV, aA, aB},
                        New List(Of String) From {"表1-1  边坡工程量统计表（棱柱法·断面法）",
                                                  "表1-2  各级边坡法向面积统计表（棱柱法·不含马道）",
                                                  "表1-3  各级边坡马道面积统计表（棱柱法）"},
                        x1, anchor.Y, GAP_Y)

        If qtyB IsNot Nothing Then
            DrawTableColumn(tr, db, btr,
                            New List(Of DataTable) From {bV, bA, bB},
                            New List(Of String) From {"表2-1  边坡工程量统计表（两曲面叠合法）",
                                                      "表2-2  各级边坡法向面积统计表（两曲面叠合法·不含马道）",
                                                      "表2-3  各级边坡马道面积统计表（两曲面叠合法）"},
                            x2, anchor.Y, GAP_Y)
            DrawTableColumn(tr, db, btr,
                            cmp,
                            New List(Of String) From {"表3-1  两方案净方量对比（棱柱法 / 两曲面叠合积分）",
                                                      "表3-2  两方案各级法向面积合计对比",
                                                      "表3-3  两方案马道面积与长度对比"},
                            x3, anchor.Y, GAP_Y)
        End If
    End Sub

    ' ===================== 算量结果数据结构 =====================

    ''' <summary>一级的挖/填方量记录（挖正填负拆到两侧，逐级合计=段总量，含马道段方量）。</summary>
    Private Class LevelVol
        Public Cut As Double
        Public Fill As Double
    End Class

    ''' <summary>
    ''' 一个边坡段的工程量：挖方量（正）、填方量（正记录，出表时净方量取挖-填）、各级边坡法向面积、
    ''' 各级挖/填方量、各级马道水平投影面积与长度。
    ''' 方量由断面链的曲面三角网与原地形的高差积分得到（与 wfp3d 预览的曲面完全同源）；
    ''' 法向面积取各级坡面三角形的真实三维面积，马道（水平段）不计。
    ''' </summary>
    Private Class GroupQuantity
        Public CutVolume As Double
        Public FillVolume As Double
        Public LevelArea As New Dictionary(Of Integer, Double)()
        ''' <summary>各级挖/填方量（含马道段，逐级合计=段总量）。</summary>
        Public LevelVolume As New Dictionary(Of Integer, LevelVol)()
        ''' <summary>各级马道水平投影面积。</summary>
        Public BermArea As New Dictionary(Of Integer, Double)()
        ''' <summary>各级马道长度（条带内缘/外缘沿纵线水平长度的均值累计；扇形补丁三角只计面积）。</summary>
        Public BermLen As New Dictionary(Of Integer, Double)()
        Public ReadOnly Property NetVolume As Double
            Get
                Return CutVolume - FillVolume
            End Get
        End Property
    End Class

    ''' <summary>
    ''' 算量专用：把断面链复制一份，被截断断面（Tail=Clip，凹角窗口截断 / 过冲修正）在末尾补插
    ''' 角平分线交点的虚拟节点（KD_STOP）：平面位置直接用截断时已算好的 RayEndX/Y（凹角求交在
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
                    n.Kind = KD_STOP : n.Level = 0 : n.Num = nodes.Count
                    nodes.Add(n)
                End If
            End If
            res.Add(nodes)
        Next
        Return res
    End Function

    ''' <summary>尾部扇形补丁：两断面节点数不等时，公共前缀之后长链剩余段对短链末节点连扇形三角，
    ''' 封住角部（凹角截断位置不同 / 凸角扇形截断级数不同）的尾部缝隙。绕向与正常配对一致。</summary>
    Private Sub AddTailFanTris(q As GroupQuantity, grp As SlopeGroup,
                               na As List(Of SecNode), nb As List(Of SecNode),
                               lvA As Integer(), lvB As Integer())
        If na.Count = nb.Count Then Return
        Dim longC As List(Of SecNode) = na, lv As Integer() = lvA
        Dim shortEnd As SecNode = nb(nb.Count - 1)
        Dim longIsA As Boolean = True
        If nb.Count > na.Count Then
            longC = nb : lv = lvB : shortEnd = na(na.Count - 1) : longIsA = False
        End If
        Dim nn As Integer = Math.Min(na.Count, nb.Count)
        For k As Integer = nn - 1 To longC.Count - 2
            ' 长链在 a 侧：三角 (a[k], a[k+1], b末)；在 b 侧：三角 (a末, b[k+1], b[k]) —— 与正常配对同绕向
            If longIsA Then
                AddTriQuantity(q, grp, longC(k), longC(k + 1), shortEnd, lv(k), IsBermSeg(longC, k))
                If IsBermSeg(longC, k) Then AddBermTri(q, longC(k), longC(k + 1), shortEnd, lv(k))
            Else
                AddTriQuantity(q, grp, shortEnd, longC(k + 1), longC(k), lv(k), IsBermSeg(longC, k))
                If IsBermSeg(longC, k) Then AddBermTri(q, shortEnd, longC(k + 1), longC(k), lv(k))
            End If
        Next
    End Sub

    ''' <summary>
    ''' 由断面链统计各边坡段的方量与各级法向面积：
    ''' 相邻两断面按节点序号对齐组成四边形（与 wfp3d 曲面三角网同一算法），拆成两个三角：
    '''   方量：三角形平面投影面积 × 三个节点处「坡面-原地形」高差的平均值（棱柱法）；
    '''         挖方断面高差取 地面-坡面、填方取 坡面-地面，负值视为相反方量。
    '''   法向面积：非马道段的三角形真实三维面积，按该段所属边坡等级累加。
    ''' 节点链先经 BuildQtyChains 加工（凹角截断断面补插角平分线交点虚拟节点），
    ''' 再加尾部扇形补丁，凹角/凸角角部条带严格闭合；原始断面链不被修改。
    ''' </summary>
    Private Function ComputeQuantities(secs As List(Of SlopeSection)) As Dictionary(Of Integer, GroupQuantity)
        Dim dict As New Dictionary(Of Integer, GroupQuantity)()
        Dim grpByNo As New Dictionary(Of Integer, SlopeGroup)()
        For Each g As SlopeGroup In _groups
            dict(g.No) = New GroupQuantity()
            grpByNo(g.No) = g
        Next
        If secs Is Nothing OrElse secs.Count < 2 Then Return dict
        Dim chains As List(Of List(Of SecNode)) = BuildQtyChains(secs)

        For i As Integer = 0 To secs.Count - 2
            Dim a As SlopeSection = secs(i), b As SlopeSection = secs(i + 1)
            Dim na As List(Of SecNode) = chains(i), nb As List(Of SecNode) = chains(i + 1)
            If na.Count < 2 OrElse nb.Count < 2 Then Continue For
            Dim gid As Integer = a.GroupId
            If gid = 0 Then gid = b.GroupId
            Dim grp As SlopeGroup = Nothing
            If Not grpByNo.TryGetValue(gid, grp) OrElse grp Is Nothing Then Continue For
            Dim q As GroupQuantity = dict(gid)
            Dim lvA As Integer() = SegmentLevels(na, a.IsCut)
            Dim lvB As Integer() = SegmentLevels(nb, b.IsCut)
            Dim nn As Integer = Math.Min(na.Count, nb.Count)
            For k As Integer = 0 To nn - 2
                ' 四边形 a[k] → a[k+1] → b[k+1] → b[k] 拆两个三角；坡面面积按各自的段等级归级
                AddTriQuantity(q, grp, na(k), na(k + 1), nb(k + 1), lvA(k), IsBermSeg(na, k))
                AddTriQuantity(q, grp, na(k), nb(k + 1), nb(k), lvB(k), IsBermSeg(nb, k))
                ' 马道段四边形：水平投影面积 + 马道长度
                If IsBermSeg(na, k) OrElse IsBermSeg(nb, k) Then
                    AddBermQuad(q, na(k), na(k + 1), nb(k), nb(k + 1), lvA(k))
                End If
            Next
            ' 尾部扇形补丁：节点数不等时封住尾部楔形缝
            AddTailFanTris(q, grp, na, nb, lvA, lvB)
        Next
        Return dict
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
        ''' <summary>尾部扇形补丁三角（仅计马道面积，不计马道长度，与棱柱法口径一致）。</summary>
        Public IsFan As Boolean
    End Class

    ''' <summary>把断面链铺成设计曲面三角网（配对规则与 ComputeQuantities 完全一致：
    ''' 同样经 BuildQtyChains 补插凹角虚拟节点 + 尾部扇形补丁，两方案口径一致）。</summary>
    Private Function CollectDesignTris(secs As List(Of SlopeSection)) As List(Of DesignTri)
        Dim res As New List(Of DesignTri)()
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
            Dim lvA As Integer() = SegmentLevels(na, a.IsCut)
            Dim lvB As Integer() = SegmentLevels(nb, b.IsCut)
            Dim nn As Integer = Math.Min(na.Count, nb.Count)
            For k As Integer = 0 To nn - 2
                Dim t1 As New DesignTri()
                t1.A = na(k) : t1.B = na(k + 1) : t1.C = nb(k + 1)
                t1.GroupNo = gid : t1.Level = lvA(k) : t1.IsBerm = IsBermSeg(na, k)
                res.Add(t1)
                Dim t2 As New DesignTri()
                t2.A = na(k) : t2.B = nb(k + 1) : t2.C = nb(k)
                t2.GroupNo = gid : t2.Level = lvB(k) : t2.IsBerm = IsBermSeg(nb, k)
                res.Add(t2)
            Next
            ' 尾部扇形补丁：与棱柱法完全同一批三角，保证两方案可比
            If na.Count <> nb.Count Then
                Dim longC As List(Of SecNode) = na, lv As Integer() = lvA
                Dim shortEnd As SecNode = nb(nb.Count - 1)
                Dim longIsA As Boolean = True
                If nb.Count > na.Count Then
                    longC = nb : lv = lvB : shortEnd = na(na.Count - 1) : longIsA = False
                End If
                For k As Integer = nn - 1 To longC.Count - 2
                    Dim t As New DesignTri()
                    If longIsA Then
                        t.A = longC(k) : t.B = longC(k + 1) : t.C = shortEnd
                    Else
                        t.A = shortEnd : t.B = longC(k + 1) : t.C = longC(k)
                    End If
                    t.GroupNo = gid : t.Level = lv(k) : t.IsBerm = IsBermSeg(longC, k) : t.IsFan = True
                    res.Add(t)
                Next
            End If
        Next
        Return res
    End Function

    ''' <summary>
    ''' 两曲面围合实体法：设计曲面 TIN 与地形 TIN 叠合求围合体积。
    ''' 每个设计三角形按地形三角形逐块裁剪（Sutherland–Hodgman），在每块凸多边形上解析积分
    ''' 「地面−设计面」的高度差（两曲面各自线性 → 差也是线性，三角形扇剖分后 ∫dA = Σ 面积×三顶点均值），
    ''' 块内跨零线时再按 d=0 把多边形切成正/负两半分别积分。
    ''' 结果与棱柱法符号约定一致：挖方记正、填方记正记录（净方量=挖−填）。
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
            ' 逐级方量：与棱柱法同口径（含马道段，级取设计三角所属等级），供表1 出逐级行
            Dim lvQ As Integer = Math.Max(1, t.Level)
            Dim recQ As LevelVol = Nothing
            If Not q.LevelVolume.TryGetValue(lvQ, recQ) Then
                recQ = New LevelVol() : q.LevelVolume(lvQ) = recQ
            End If
            recQ.Cut += vCut : recQ.Fill += vFill
            ' 马道：水平投影面积取设计三角形平面面积；长度按 面积/该级马道设定宽度 折算
            '（棱柱法按条带内/外缘沿纵线长度的均值累计，宽度恒定时两者数学等价）
            If t.IsBerm Then
                AccD(q.BermArea, lvQ, aPlan)
                Dim grpQ As SlopeGroup = Nothing
                If grpByNo.TryGetValue(t.GroupNo, grpQ) AndAlso grpQ IsNot Nothing Then
                    Dim wB As Double = _par.BermAt(Not grpQ.IsFill, lvQ)
                    ' 尾部扇形补丁只计面积、不计长度（与棱柱法 BermLen 的口径一致）
                    If wB > Eps AndAlso Not t.IsFan Then AccD(q.BermLen, lvQ, aPlan / wB)
                End If
            End If
            If aPlan > covered + 1.0E-6 Then uncoveredArea += aPlan - covered

            ' 法向面积与棱柱法同口径：非马道三角形的真实三维面积，按等级累加
            If Not t.IsBerm Then
                Dim a3d As Double = DesignTriArea3D(t.A, t.B, t.C)
                If a3d > Eps Then
                    Dim lv As Integer = Math.Max(1, t.Level)
                    If q.LevelArea.ContainsKey(lv) Then
                        q.LevelArea(lv) += a3d
                    Else
                        q.LevelArea(lv) = a3d
                    End If
                End If
            End If
        Next
        Return dict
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

    ''' <summary>单个三角的方量（棱柱法，同步按级累计）、（非马道时）法向面积累加。</summary>
    Private Sub AddTriQuantity(q As GroupQuantity, g As SlopeGroup,
                               p1 As SecNode, p2 As SecNode, p3 As SecNode,
                               level As Integer, isBerm As Boolean)
        Dim lv As Integer = Math.Max(1, level)
        ' 平面投影面积
        Dim ux As Double = p2.X - p1.X, uy As Double = p2.Y - p1.Y
        Dim vx As Double = p3.X - p1.X, vy As Double = p3.Y - p1.Y
        Dim aPlan As Double = Math.Abs(ux * vy - uy * vx) / 2.0

        ' 体积：三个节点处坡面与原地形的高差（无地形覆盖的节点不参与）
        Dim sumH As Double = 0.0
        Dim cnt As Integer = 0
        For Each p As SecNode In New SecNode() {p1, p2, p3}
            Dim zg As Double? = _model.ElevateAtD(p.X, p.Y)
            If Not zg.HasValue Then Continue For
            sumH += If(g.IsFill, p.Z - zg.Value, zg.Value - p.Z)
            cnt += 1
        Next
        If cnt > 0 AndAlso aPlan > Eps Then
            Dim vol As Double = aPlan * sumH / cnt
            AccVol(q.CutVolume, q.FillVolume, vol, g.IsFill)
            Dim rec As LevelVol = Nothing
            If Not q.LevelVolume.TryGetValue(lv, rec) Then
                rec = New LevelVol() : q.LevelVolume(lv) = rec
            End If
            AccVol(rec.Cut, rec.Fill, vol, g.IsFill)
        End If

        ' 法向面积：马道（水平段）不计
        If isBerm Then Return
        Dim uz As Double = p2.Z - p1.Z, vz As Double = p3.Z - p1.Z
        Dim cx As Double = uy * vz - uz * vy
        Dim cy As Double = uz * vx - ux * vz
        Dim cz As Double = ux * vy - uy * vx
        Dim a3d As Double = 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz)
        If a3d <= Eps Then Return
        AccD(q.LevelArea, lv, a3d)
    End Sub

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

    ''' <summary>马道段四边形累计：a1/a2 为本断面马道内缘/外缘点，b1/b2 为相邻断面对应点。
    ''' 水平投影面积（鞋带公式）+ 马道长度（内缘、外缘沿纵线水平长度的均值）。</summary>
    Private Shared Sub AddBermQuad(q As GroupQuantity,
                                   a1 As SecNode, a2 As SecNode,
                                   b1 As SecNode, b2 As SecNode, level As Integer)
        Dim lv As Integer = Math.Max(1, level)
        AccD(q.BermArea, lv, QuadPlanArea(a1, a2, b2, b1))
        Dim lenInner As Double = Math.Sqrt((b1.X - a1.X) ^ 2 + (b1.Y - a1.Y) ^ 2)
        Dim lenOuter As Double = Math.Sqrt((b2.X - a2.X) ^ 2 + (b2.Y - a2.Y) ^ 2)
        AccD(q.BermLen, lv, (lenInner + lenOuter) / 2.0)
    End Sub

    ''' <summary>马道扇形补丁三角累计：只计水平投影面积，不计长度（角部条带不构成规则条带）。</summary>
    Private Shared Sub AddBermTri(q As GroupQuantity,
                                  p1 As SecNode, p2 As SecNode, p3 As SecNode, level As Integer)
        Dim ux As Double = p2.X - p1.X, uy As Double = p2.Y - p1.Y
        Dim vx As Double = p3.X - p1.X, vy As Double = p3.Y - p1.Y
        AccD(q.BermArea, Math.Max(1, level), Math.Abs(ux * vy - uy * vx) / 2.0)
    End Sub

    ''' <summary>四边形 p1→p2→p3→p4 的水平投影面积（鞋带公式，绕向不限取绝对值）。</summary>
    Private Shared Function QuadPlanArea(p1 As SecNode, p2 As SecNode,
                                         p3 As SecNode, p4 As SecNode) As Double
        Return Math.Abs((p1.X * p2.Y - p2.X * p1.Y) + (p2.X * p3.Y - p3.X * p2.Y) +
                        (p3.X * p4.Y - p4.X * p3.Y) + (p4.X * p1.Y - p1.X * p4.Y)) / 2.0
    End Function

    ''' <summary>断面第 k 段（节点 k→k+1）所属边坡等级：坡顶→马道为马道段（等级占位），
    ''' 马道→坡顶取坡顶等级，设计点→首级/坡脚收尾取当前行进级数；
    ''' 末级之后的延伸段（按末级坡度继续交地）仍归末级，故行进级数封顶到设定级数。
    ''' 接受节点链副本（算量补插后的链），isCut 取自所属断面。</summary>
    Private Function SegmentLevels(nodes As List(Of SecNode), isCut As Boolean) As Integer()
        Dim nLv As Integer = Math.Max(1, _par.CountOf(isCut))
        Dim n As Integer = nodes.Count
        Dim res(Math.Max(0, n - 1)) As Integer
        Dim cur As Integer = 1
        For k As Integer = 0 To n - 2
            Dim p As SecNode = nodes(k), q As SecNode = nodes(k + 1)
            Dim lv As Integer = cur
            If q.Kind = KD_TOP Then
                lv = Math.Max(1, q.Level)
            ElseIf p.Kind = KD_BERME Then
                lv = Math.Max(1, p.Level + 1)
            ElseIf q.Kind = KD_BERME Then
                lv = Math.Max(1, p.Level)
            End If
            res(k) = lv
            If q.Kind = KD_TOP Then cur = Math.Max(1, q.Level) + 1
            If p.Kind = KD_BERME Then cur = Math.Max(1, p.Level) + 1
            If cur > nLv Then cur = nLv
            If q.Kind = KD_TOE OrElse q.Kind = KD_STOP Then cur = lv
        Next
        Return res
    End Function

    ''' <summary>是否为马道段（水平段）：坡顶→马道，或高差近似为零的其他段（接受节点链副本）。</summary>
    Private Shared Function IsBermSeg(nodes As List(Of SecNode), k As Integer) As Boolean
        If k < 0 OrElse k >= nodes.Count - 1 Then Return False
        Dim p As SecNode = nodes(k), q As SecNode = nodes(k + 1)
        If p.Kind = KD_TOP AndAlso q.Kind = KD_BERME Then Return True
        If Math.Abs(q.Z - p.Z) <= 0.01 AndAlso q.Kind <> KD_TOE AndAlso q.Kind <> KD_STOP Then Return True
        Return False
    End Function

    ''' <summary>表1：按边坡编号分边坡等级统计挖方量、填方量、净方量（挖正填负），
    ''' 每段给出小计，末行合计；逐级行的桩号/长度/平均断面积为段级属性，留「-」。</summary>
    Private Function BuildVolumeTable(qty As Dictionary(Of Integer, GroupQuantity)) As DataTable
        Dim dt As New DataTable("边坡工程量")
        Dim heads As String() = {"边坡编号", "边坡名称", "边坡类型", "边坡级别", "起点桩号", "终点桩号",
                                 "长度(m)", "平均断面积(m²)", "挖方量(m³)", "填方量(m³)", "净方量(m³)"}
        For Each h As String In heads
            dt.Columns.Add(New DataColumn(h))
        Next
        Dim sLen As Double = 0.0, sCut As Double = 0.0, sFill As Double = 0.0
        For Each g As SlopeGroup In _groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            Dim len As Double = g.Len3D
            Dim avg As Double = If(len > Eps, (q.CutVolume + q.FillVolume) / len, 0.0)
            ' 逐级方量行
            Dim maxLv As Integer = 0
            For Each kv As KeyValuePair(Of Integer, LevelVol) In q.LevelVolume
                If kv.Key > maxLv Then maxLv = kv.Key
            Next
            For lv As Integer = 1 To maxLv
                Dim rec As LevelVol = Nothing
                q.LevelVolume.TryGetValue(lv, rec)
                Dim c As Double = If(rec IsNot Nothing, rec.Cut, 0.0)
                Dim f As Double = If(rec IsNot Nothing, rec.Fill, 0.0)
                dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture), g.Name, g.Type,
                            "第" & lv.ToString(CultureInfo.InvariantCulture) & "级", "-", "-", "-",
                            "-", Num(c), Num(f), Num(c - f))
            Next
            ' 单边坡小计行
            dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture), g.Name, g.Type, "小计",
                        StationHelper.FormatStation(CDec(g.StartStation)),
                        StationHelper.FormatStation(CDec(g.EndStation)),
                        Num(len), Num(avg), Num(q.CutVolume), Num(q.FillVolume),
                        Num(q.NetVolume))
            sLen += len : sCut += q.CutVolume : sFill += q.FillVolume
        Next
        dt.Rows.Add("合计", "", "", "", "", "", Num(sLen), Num(If(sLen > Eps, (sCut + sFill) / sLen, 0.0)),
                    Num(sCut), Num(sFill), Num(sCut - sFill))
        Return dt
    End Function

    ''' <summary>表2：按边坡编号细分各级边坡的法向面积（马道不计）。</summary>
    Private Function BuildAreaTable(qty As Dictionary(Of Integer, GroupQuantity)) As DataTable
        Dim dt As New DataTable("边坡法向面积")
        Dim heads As String() = {"边坡编号", "边坡名称", "边坡类型", "边坡级别", "法向面积(m²)", "比例(%)"}
        For Each h As String In heads
            dt.Columns.Add(New DataColumn(h))
        Next
        Dim sAll As Double = 0.0
        For Each g As SlopeGroup In _groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            Dim maxLv As Integer = 1
            For Each kv As KeyValuePair(Of Integer, Double) In q.LevelArea
                If kv.Value > Eps AndAlso kv.Key > maxLv Then maxLv = kv.Key
            Next
            Dim sum As Double = 0.0
            For lv As Integer = 1 To maxLv
                Dim a As Double = 0.0
                q.LevelArea.TryGetValue(lv, a)
                sum += a
            Next
            For lv As Integer = 1 To maxLv
                Dim a As Double = 0.0
                q.LevelArea.TryGetValue(lv, a)
                dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture),
                            g.Name,
                            g.Type, "第" & lv.ToString(CultureInfo.InvariantCulture) & "级",
                            Num(a), Pct(a, sum))
            Next
            dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture),
                        g.Name,
                        g.Type, "小计", Num(sum), "100.0")
            sAll += sum
        Next
        dt.Rows.Add("合计", "", "", "", Num(sAll), If(sAll > Eps, "100.0", "0.0"))
        Return dt
    End Function

    ''' <summary>表3：按边坡编号分边坡等级统计马道水平投影面积与马道长度，
    ''' 每段给出小计，末行合计；凹角扇形补丁三角只计面积不计长度。</summary>
    Private Function BuildBermTable(qty As Dictionary(Of Integer, GroupQuantity)) As DataTable
        Dim dt As New DataTable("边坡马道面积")
        Dim heads As String() = {"边坡编号", "边坡名称", "边坡类型", "边坡级别",
                                 "马道水平投影面积(m²)", "马道长度(m)"}
        For Each h As String In heads
            dt.Columns.Add(New DataColumn(h))
        Next
        Dim sAll As Double = 0.0, sLen As Double = 0.0
        For Each g As SlopeGroup In _groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            Dim maxLv As Integer = 0
            For Each kv As KeyValuePair(Of Integer, Double) In q.BermArea
                If kv.Key > maxLv Then maxLv = kv.Key
            Next
            For Each kv As KeyValuePair(Of Integer, Double) In q.BermLen
                If kv.Key > maxLv Then maxLv = kv.Key
            Next
            Dim sumA As Double = 0.0, sumL As Double = 0.0
            For lv As Integer = 1 To maxLv
                Dim a As Double = 0.0, l As Double = 0.0
                q.BermArea.TryGetValue(lv, a)
                q.BermLen.TryGetValue(lv, l)
                sumA += a : sumL += l
                dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture), g.Name, g.Type,
                            "第" & lv.ToString(CultureInfo.InvariantCulture) & "级", Num(a), Num(l))
            Next
            dt.Rows.Add(g.No.ToString(CultureInfo.InvariantCulture), g.Name, g.Type,
                        "小计", Num(sumA), Num(sumL))
            sAll += sumA : sLen += sumL
        Next
        dt.Rows.Add("合计", "", "", "", Num(sAll), Num(sLen))
        Return dt
    End Function

    ''' <summary>两方案对比表（通用）：按边坡段逐行比较给定指标，末行合计。
    ''' 每个指标 4 列：棱柱法值 / 叠合法值 / 差值 / 相对差(%)；names/units 逐项对应。</summary>
    Private Function BuildCompareTableBy(qtyA As Dictionary(Of Integer, GroupQuantity),
                                         qtyB As Dictionary(Of Integer, GroupQuantity),
                                         names As String(), units As String(),
                                         getA As Func(Of GroupQuantity, Double()),
                                         getB As Func(Of GroupQuantity, Double())) As DataTable
        Dim nm As Integer = names.Length
        Dim dt As New DataTable("方案对比")
        dt.Columns.Add(New DataColumn("边坡编号"))
        dt.Columns.Add(New DataColumn("边坡名称"))
        dt.Columns.Add(New DataColumn("边坡类型"))
        For i As Integer = 0 To nm - 1
            dt.Columns.Add(New DataColumn("棱柱法" & names(i) & units(i)))
            dt.Columns.Add(New DataColumn("叠合法" & names(i) & units(i)))
            dt.Columns.Add(New DataColumn(names(i) & "差值" & units(i)))
            dt.Columns.Add(New DataColumn(names(i) & "相对差(%)"))
        Next
        Dim totA(nm - 1) As Double
        Dim totB(nm - 1) As Double
        For Each g As SlopeGroup In _groups
            Dim qa As GroupQuantity = Nothing
            Dim qb As GroupQuantity = Nothing
            If qtyA IsNot Nothing Then qtyA.TryGetValue(g.No, qa)
            If qtyB IsNot Nothing Then qtyB.TryGetValue(g.No, qb)
            If qa Is Nothing Then qa = New GroupQuantity()
            If qb Is Nothing Then qb = New GroupQuantity()
            Dim va As Double() = getA(qa)
            Dim vb As Double() = getB(qb)
            Dim row As New List(Of String)()
            row.Add(g.No.ToString(CultureInfo.InvariantCulture))
            row.Add(g.Name)
            row.Add(g.Type)
            For i As Integer = 0 To nm - 1
                totA(i) += va(i)
                totB(i) += vb(i)
                row.Add(Num(va(i)))
                row.Add(Num(vb(i)))
                row.Add(Num(vb(i) - va(i)))
                row.Add(DiffPct(vb(i), va(i)))
            Next
            dt.Rows.Add(row.ToArray())
        Next
        Dim totRow As New List(Of String)()
        totRow.Add("合计")
        totRow.Add("")
        totRow.Add("")
        For i As Integer = 0 To nm - 1
            totRow.Add(Num(totA(i)))
            totRow.Add(Num(totB(i)))
            totRow.Add(Num(totB(i) - totA(i)))
            totRow.Add(DiffPct(totB(i), totA(i)))
        Next
        dt.Rows.Add(totRow.ToArray())
        Return dt
    End Function

    ''' <summary>字典值求和（缺项当 0）。</summary>
    Private Shared Function SumDict(d As Dictionary(Of Integer, Double)) As Double
        If d Is Nothing Then Return 0.0
        Dim s As Double = 0.0
        For Each kv As KeyValuePair(Of Integer, Double) In d
            s += kv.Value
        Next
        Return s
    End Function

    ''' <summary>相对差（新-旧)/|旧|，百分比保留 3 位；旧值为 0 时返回「-」。</summary>
    Private Shared Function DiffPct(newV As Double, oldV As Double) As String
        If Math.Abs(oldV) <= 1.0E-6 Then Return "-"
        Return ((newV - oldV) / Math.Abs(oldV) * 100.0).ToString("0.000", CultureInfo.InvariantCulture)
    End Function

    ''' <summary>绘制一张表（表格 + 表名）；origin 为表格左下角。</summary>
    Private Shared Sub DrawQuantityTable(tr As Transaction, db As Database, btr As BlockTableRecord,
                                         dt As DataTable, origin As Point3d, title As String)
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then Return
        TableHelper.DrawDataTable(btr, tr, db, dt, origin, 0.3)
        Dim sz As Double() = TableHelper.MeasureDataTable(dt, 0.3)
        TextHelper.AddText(btr, tr, db, title, 0.5,
                           New Point3d(origin.X, origin.Y + sz(1) + 0.6, 0), 0.0,
                           TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom,
                           app_name_simple & "_表格", 7)
    End Sub

    ''' <summary>体积/面积数值格式：保留两位小数。</summary>
    Private Shared Function Num(v As Double) As String
        If Double.IsNaN(v) OrElse Double.IsInfinity(v) Then Return "-"
        Return v.ToString("0.00", CultureInfo.InvariantCulture)
    End Function

    ''' <summary>百分比格式（分母为 0 时返回 0.0）。</summary>
    Private Shared Function Pct(a As Double, total As Double) As String
        If total <= Eps Then Return "0.0"
        Return (a / total * 100.0).ToString("0.0", CultureInfo.InvariantCulture)
    End Function

End Class
