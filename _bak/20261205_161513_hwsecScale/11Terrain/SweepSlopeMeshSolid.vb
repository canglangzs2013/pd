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
''' 命令：wfp3dm  网格转实体（射线法断面 → 闭合环 loft → Solid3d）。
''' 输入：wfpsw（射线法放坡）算出的断面链缓存 _cacheSecs —— 即"射线桩号表"里每条射线
'''       （起点=设计线点、终点=坡口/截断点）连同中间坡顶/马道节点的真实三维坐标。
''' 做法：每个断面把「射线上的断面节点」+「沿射线从坡口回到设计点的地面点」串成一条闭合环
'''       （断面楔形：坡面 + 原地形），环按弧长重采样到固定点数（保证相邻两环顶点数一致，
'''       loft 成功率高），相邻两环用 Solid3d.CreateLoftedSolid 放样成实体，逐段累加体积。
''' 输出：实体放在「HW_地形剖切_设计体」图层，视觉样式置为"着色"（不是线框），挖方洋红、填方青色。
''' 不改动射线法核心代码，只读缓存 + 复用 partial 类内的 loft/图层/样式工具。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>
    ''' 单个边坡段参与 loft 的断面环数上限。现在环间距 = 断面桩号间距（断面按 SAMPLE_STEP=0.5 m 布设），
    ''' 所以这个上限只是防极端长段（>200 m 段）把环数撑爆；多截面一次放样时不增加放样次数。
    ''' </summary>
    Private Const SSM_MAX_SEC As Integer = 400
    ''' <summary>坡口点回到设计点之间的地面采样步长（m）：仅在三角网求交失败、退回等步长采样时使用。</summary>
    Private Const SSM_GROUND_STEP As Double = 2.0
    ''' <summary>单个断面地面采样的段数上限（长射线时限幅，避免环点数爆炸）。</summary>
    Private Const SSM_GROUND_MAX As Integer = 40
    ''' <summary>三角网求交节点的最小允许间距（m）：比它更近的折点合并，控制环点数。</summary>
    Private Const SSM_BREAK_MIN As Double = 0.5
    ''' <summary>设计体图层。</summary>
    Private Const SSM_LAYER As String = "HW_地形剖切_设计体"

    ' ===== 耗时统计（wfp3dm 单次运行内累计；内层用同一个秒表顺序计时，不嵌套） =====
    Private Shared _prBreak As Long       ' 射线与三角网各边求交
    Private Shared _prElev As Long        ' 逐点 ElevateAtD 取高程
    Private Shared _prElevN As Integer    ' ElevateAtD 调用次数
    Private Shared ReadOnly _prSw As New Stopwatch()

    ''' <summary>一行耗时记录。</summary>
    Private Class TimingRow
        Public Name As String
        Public Ticks As Long
        Public Note As String
    End Class

    ''' <summary>追加一行耗时（同名累加）。</summary>
    Private Shared Sub AddRow(rows As List(Of TimingRow), name As String, ticks As Long, Optional note As String = "")
        If ticks <= 0 Then Return
        rows.Add(New TimingRow With {.Name = name, .Ticks = ticks, .Note = note})
    End Sub

    ''' <summary>按耗时降序打印明细（含占比）。</summary>
    Private Shared Sub PrintTiming(ed As Editor, totalTicks As Long, rows As List(Of TimingRow))
        If rows Is Nothing OrElse rows.Count = 0 Then Return
        rows.Sort(Function(a As TimingRow, b As TimingRow) b.Ticks.CompareTo(a.Ticks))
        Dim sb As New System.Text.StringBuilder()
        sb.Append(vbLf & prefix_name & "耗时明细（总计 " & FmtMs(totalTicks) & " ms，按耗时降序）：")
        For Each r As TimingRow In rows
            Dim pct As Double = If(totalTicks > 0, r.Ticks * 100.0 / totalTicks, 0.0)
            sb.Append(vbLf & prefix_name & "  " & r.Name & "：" & FmtMs(r.Ticks) & " ms  " &
                      pct.ToString("0.0", CultureInfo.InvariantCulture) & "%")
            If Not String.IsNullOrEmpty(r.Note) Then sb.Append("  （" & r.Note & "）")
        Next
        ed.WriteMessage(sb.ToString())
    End Sub

    ''' <summary>实体体积（MassProperties，取绝对值）；失败返回 0。</summary>
    Private Function VolumeOf(tr As Transaction, id As ObjectId) As Double
        Try
            Dim s As Solid3d = DirectCast(tr.GetObject(id, OpenMode.ForRead), Solid3d)
            Return Math.Abs(s.MassProperties.Volume)
        Catch
            Return 0.0
        End Try
    End Function

    ''' <summary>把一组点按闭合/开放建成临时 3D 多段线（loft 截面），返回其 ObjectId。</summary>
    Private Function AddTempPolyline(tr As Transaction, db As Database, btr As BlockTableRecord,
                                     pts As List(Of Point3d), closed As Boolean) As ObjectId
        Dim col As New Point3dCollection()
        For Each p As Point3d In pts
            col.Add(p)
        Next
        Dim pl As New Polyline3d(Poly3dType.SimplePoly, col, closed)
        Dim id As ObjectId = btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
        Return id
    End Function

    ''' <summary>取索引区间 [from, to] 的实体数组（loft 截面）。</summary>
    Private Function EntitiesOf(tr As Transaction, ids As List(Of ObjectId), from As Integer, toIdx As Integer) As Entity()
        Dim res As New List(Of Entity)()
        For i As Integer = from To toIdx
            res.Add(DirectCast(tr.GetObject(ids(i), OpenMode.ForRead), Entity))
        Next
        Return res.ToArray()
    End Function

    ''' <summary>取"着色"视觉样式 ObjectId（不取带边框的），失败返回 ObjectId.Null。</summary>
    Private Function ShadedStyleId(db As Database, tr As Transaction) As ObjectId
        Try
            Dim names As System.Collections.Specialized.StringCollection = db.GetVisualStyleList()
            If names Is Nothing Then Return ObjectId.Null
            Dim pick As String = ""
            For Each nm As String In names
                Dim l As String = nm.ToLowerInvariant()
                If l.Contains("shaded") AndAlso Not l.Contains("edge") Then pick = nm : Exit For
            Next
            If pick = "" Then
                For Each nm As String In names
                    If nm.Contains("着色") AndAlso Not nm.Contains("边框") Then pick = nm : Exit For
                Next
            End If
            If pick = "" Then Return ObjectId.Null
            Dim dict As DBDictionary = DirectCast(tr.GetObject(db.VisualStyleDictionaryId, OpenMode.ForRead), DBDictionary)
            If dict Is Nothing OrElse Not dict.Contains(pick) Then Return ObjectId.Null
            Return dict(pick)
        Catch
            Return ObjectId.Null
        End Try
    End Function

    ''' <summary>秒表 tick → 毫秒（数值）。</summary>
    Private Shared Function TicksToMs(ticks As Long) As Double
        Return ticks * 1000.0 / Stopwatch.Frequency
    End Function

    ''' <summary>秒表 tick → 毫秒文本。</summary>
    Private Shared Function FmtMs(ticks As Long) As String
        Return TicksToMs(ticks).ToString("N0", CultureInfo.InvariantCulture)
    End Function

    <CommandMethod("wfp3dm")>
    Public Sub BuildSlopeSolidFromMesh()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "网格转实体（射线法断面） wfp3dm")

        ' 1. 必须有射线法放坡结果（同一图纸的断面缓存）
        If Not CacheMatches(db) OrElse _cacheSecs Is Nothing OrElse _cacheSecs.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "未找到射线法放坡结果（断面缓存为空或不属于当前图纸），" &
                            "请先运行 wfpsw2 完成放坡，再运行本命令。")
            Return
        End If
        Dim model As TerrainModel = TinModelManager.Current
        If model IsNot Nothing Then TinModelManager.ReportBound(ed)
        ed.WriteMessage(vbLf & prefix_name & "读取射线断面 " & _cacheSecs.Count & " 条，正在生成实体，请稍等。。。")
        Application.UpdateScreen()

        Dim sw As Stopwatch = Stopwatch.StartNew()
        Dim solidTotal As Integer = 0
        Dim ringTotal As Integer = 0
        Dim failTotal As Integer = 0
        Dim cutVol As Double = 0.0, fillVol As Double = 0.0
        Dim tinCutAll As Double = 0.0, tinFillAll As Double = 0.0
        Dim log As New System.Text.StringBuilder()

        ' 计时归零
        _prBreak = 0 : _prElev = 0 : _prElevN = 0
        Dim tChainQty As Long = 0, tRing As Long = 0, tPad As Long = 0
        Dim tEnt As Long = 0, tPoly As Long = 0, tLoftAll As Long = 0, tLoftPair As Long = 0
        Dim tVol As Long = 0, tTin As Long = 0, tFlush As Long = 0
        Dim loftAllTry As Integer = 0, loftPairTry As Integer = 0, loftPairFail As Integer = 0
        Dim ringPts As Integer = 0
        Dim swP As New Stopwatch()

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim lyr As ObjectId = TextHelper.EnsureLayer(db, tr, SSM_LAYER, 8, LineWeight.LineWeight005)
            Dim vsId As ObjectId = ShadedStyleId(db, tr)
            Dim temps As New List(Of ObjectId)()

            Try
                swP.Restart()
                Dim chains As List(Of List(Of SecNode)) = BuildQtyChains(_cacheSecs)
                ' 棱柱法（断面法）方量，供实体体积做交叉校核
                Dim qty As Dictionary(Of Integer, GroupQuantity) = ComputeQuantities(_cacheSecs)
                tChainQty += swP.ElapsedTicks

                For Each g As SlopeGroup In _groups
                    Dim aci As Short = If(g.IsFill, FILL_ACI, CUT_ACI)
                    ' 本段的断面序号（按断面链顺序，保证沿桩号连续）
                    Dim idx As New List(Of Integer)()
                    For i As Integer = 0 To _cacheSecs.Count - 1
                        If _cacheSecs(i).GroupId = g.No Then idx.Add(i)
                    Next
                    If idx.Count < 2 Then Continue For

                    ' 环间距 = 断面桩号间距（正常 0.5 m，不抽稀）；仅当段内断面超过 SSM_MAX_SEC 时才等步长取，末条必取
                    Dim stride As Integer = 1
                    If idx.Count > SSM_MAX_SEC Then stride = CInt(Math.Ceiling(idx.Count / CDbl(SSM_MAX_SEC)))
                    Dim pick As New List(Of Integer)()
                    For k As Integer = 0 To idx.Count - 1 Step stride
                        pick.Add(idx(k))
                    Next
                    If pick(pick.Count - 1) <> idx(idx.Count - 1) Then pick.Add(idx(idx.Count - 1))

                    ' 逐断面生成闭合环（保留断面折点原样，不做弧长重采样，否则坡顶/马道/坡口折点被抹平，
                    ' 相邻断面折点位置对不上，边坡线就成了斜线/鼓包）；再按段内最大点数补点（只在直边上插点，
                    ' 几何不变），保证相邻两环顶点数一致、loft 一一对应。
                    Dim rings As New List(Of List(Of Point3d))()
                    Dim ringIdx As New List(Of Integer)()
                    For Each i As Integer In pick
                        swP.Restart()
                        Dim ring As List(Of Point3d) = BuildSectionRing(_cacheSecs(i), chains(i), model)
                        tRing += swP.ElapsedTicks
                        If ring Is Nothing Then Continue For
                        rings.Add(ring)
                        ringIdx.Add(i)
                        ringPts += ring.Count
                    Next
                    If rings.Count < 2 Then
                        log.Append(vbLf & prefix_name & "段 " & g.Name & "：闭合环不足 2 个，跳过。")
                        Continue For
                    End If
                    Dim target As Integer = 0
                    For Each r As List(Of Point3d) In rings
                        If r.Count > target Then target = r.Count
                    Next
                    swP.Restart()
                    For Each r As List(Of Point3d) In rings
                        PadRingOnStraight(r, target)
                    Next
                    tPad += swP.ElapsedTicks

                    Dim profIds As New List(Of ObjectId)()
                    swP.Restart()
                    For Each r As List(Of Point3d) In rings
                        Dim rid As ObjectId = AddTempPolyline(tr, db, btr, r, True)
                        profIds.Add(rid)
                        temps.Add(rid)
                    Next
                    tPoly += swP.ElapsedTicks
                    ringTotal += profIds.Count
                    If profIds.Count < 2 Then
                        log.Append(vbLf & prefix_name & "段 " & g.Name & "：闭合环不足 2 个，跳过。")
                        Continue For
                    End If

                    ' 相邻两环 loft 成实体：逐对放样为主路径（实测 24 ms/对、成功率 100%）；
                    ' 多截面一次放样仅作救援 —— 某处逐对连续失败时，把连续失败区段的环合并一次多截面再试。
                    ' （此前"先多截面后回退"的结构在环串复杂时每次白烧 ~33 s 且全部失败，纯倒贴耗时，故拆掉。）
                    Dim solIds As New List(Of ObjectId)()
                    Dim grpVol As Double = 0.0
                    Dim failRuns As New List(Of Integer())()   ' 连续失败区段（环索引闭区间 [起,止]，止=失败对的后一环-1）
                    Dim failStart As Integer = -1
                    For i As Integer = 0 To profIds.Count - 2
                        swP.Restart()
                        Dim crossPair As Entity() = EntitiesOf(tr, profIds, i, i + 1)
                        tEnt += swP.ElapsedTicks
                        Dim sdP As New Solid3d()
                        Dim sidP As ObjectId = btr.AppendEntity(sdP)
                        tr.AddNewlyCreatedDBObject(sdP, True)
                        Dim okP As Boolean = False
                        swP.Restart()
                        Try
                            sdP.CreateLoftedSolid(crossPair, Nothing, Nothing, New LoftOptions())
                            okP = True
                        Catch
                            okP = False
                        End Try
                        tLoftPair += swP.ElapsedTicks
                        loftPairTry += 1
                        If okP Then
                            solIds.Add(sidP)
                            If failStart >= 0 Then
                                failRuns.Add(New Integer() {failStart, i - 1})
                                failStart = -1
                            End If
                        Else
                            loftPairFail += 1
                            Try
                                sdP.Erase()
                            Catch
                            End Try
                            If failStart < 0 Then failStart = i
                        End If
                    Next
                    If failStart >= 0 Then failRuns.Add(New Integer() {failStart, profIds.Count - 2})

                    ' 救援：连续失败区段合并一次「多截面放样」；仍失败才真正放弃（按失败对数计入）
                    For Each fr As Integer() In failRuns
                        swP.Restart()
                        Dim cross As Entity() = EntitiesOf(tr, profIds, fr(0), fr(1) + 1)
                        tEnt += swP.ElapsedTicks
                        Dim sd As New Solid3d()
                        Dim sid As ObjectId = btr.AppendEntity(sd)
                        tr.AddNewlyCreatedDBObject(sd, True)
                        Dim ok As Boolean = False
                        swP.Restart()
                        Try
                            sd.CreateLoftedSolid(cross, Nothing, Nothing, New LoftOptions())
                            ok = True
                        Catch
                            ok = False
                        End Try
                        tLoftAll += swP.ElapsedTicks
                        loftAllTry += 1
                        If ok Then
                            solIds.Add(sid)
                        Else
                            failTotal += fr(1) - fr(0) + 1
                            Try
                                sd.Erase()
                            Catch
                            End Try
                        End If
                    Next
                    If solIds.Count = 0 Then
                        log.Append(vbLf & prefix_name & "段 " & g.Name & "：loft 全部失败（环 " & profIds.Count & " 个）。")
                        Continue For
                    End If

                    ' 图层 / 配色 / 着色视觉样式；体积累加
                    swP.Restart()
                    For Each sid As ObjectId In solIds
                        Try
                            Dim o As Entity = DirectCast(tr.GetObject(sid, OpenMode.ForWrite), Entity)
                            o.LayerId = lyr
                            o.ColorIndex = aci
                            If Not vsId.IsNull Then o.VisualStyleId = vsId
                        Catch
                        End Try
                        grpVol += VolumeOf(tr, sid)
                    Next
                    tVol += swP.ElapsedTicks
                    solidTotal += solIds.Count
                    If g.IsFill Then fillVol += grpVol Else cutVol += grpVol

                    ' 第三路：数模三角网口径（三角形用数模原始坐标，不重采样；上表面即 TIN 三角形）
                    Dim tinCut As Double = 0.0, tinFill As Double = 0.0
                    Dim tinTri As Integer = 0, tinArea As Double = 0.0
                    If model IsNot Nothing Then
                        Dim gSecs As New List(Of SlopeSection)()
                        Dim gChains As New List(Of List(Of SecNode))()
                        For Each i As Integer In idx
                            gSecs.Add(_cacheSecs(i))
                            gChains.Add(chains(i))
                        Next
                        swP.Restart()
                        TinTriangleVolume(gSecs, gChains, model, g.IsFill, tinCut, tinFill, tinTri, tinArea)
                        tTin += swP.ElapsedTicks
                        tinCutAll += tinCut
                        tinFillAll += tinFill
                        log.Append(vbLf & prefix_name & "  数模三角网法：三角形 " & tinTri & " 个，投影面积 " &
                                    FormatVolume(tinArea) & " m²，挖 " & FormatVolume(tinCut) &
                                    " m³，填 " & FormatVolume(tinFill) & " m³。")
                    End If
                    ' 与棱柱法（断面法）对比：抽稀到只用部分断面时实体偏小，差值即为抽稀损失
                    Dim ref As GroupQuantity = Nothing
                    Dim refVol As Double = 0.0
                    If qty IsNot Nothing AndAlso qty.TryGetValue(g.No, ref) AndAlso ref IsNot Nothing Then
                        refVol = If(g.IsFill, ref.FillVolume, ref.CutVolume)
                    End If
                    Dim devTxt As String = ""
                    If refVol > 1.0 Then
                        devTxt = "，棱柱法 " & FormatVolume(refVol) & " m³（差 " &
                                ((grpVol - refVol) / refVol * 100.0).ToString("0.00", CultureInfo.InvariantCulture) & "%）"
                    End If
                    Dim ringGap As Double = 0.0
                    If pick.Count > 1 Then
                        ringGap = (_cacheSecs(pick(pick.Count - 1)).Station - _cacheSecs(pick(0)).Station) / (pick.Count - 1)
                    End If
                    log.Append(vbLf & prefix_name & "段 " & g.Name & "（" & g.Type & "）：断面 " & idx.Count &
                                " 条 → 环 " & profIds.Count & " 个（环间距 " & ringGap.ToString("0.00", CultureInfo.InvariantCulture) &
                                " m）→ 实体 " & solIds.Count & " 个，" &
                                FormatVolume(grpVol) & " m³" & devTxt & "。")
                Next
            Finally
                ' 清理 loft 用的临时断面环（实体已建好）
                For Each id As ObjectId In temps
                    Try
                        Dim o As DBObject = tr.GetObject(id, OpenMode.ForWrite)
                        If o IsNot Nothing Then o.Erase()
                    Catch
                    End Try
                Next
            End Try
            tr.Commit()
        End Using

        swP.Restart()
        doc.TransactionManager.FlushGraphics()
        tFlush += swP.ElapsedTicks
        sw.Stop()
        If log.Length > 0 Then ed.WriteMessage(log.ToString())
        ed.WriteMessage(vbLf & prefix_name & "实体 " & solidTotal & " 个（环 " & ringTotal & " 个，loft 失败 " &
                        failTotal & " 条）；挖方 " & FormatVolume(cutVol) & " m³，填方 " & FormatVolume(fillVol) &
                        " m³，净 " & FormatVolume(cutVol - fillVol) & " m³；耗时 " & sw.ElapsedMilliseconds & " ms。")
        If tinCutAll > 0.0 OrElse tinFillAll > 0.0 Then
            ed.WriteMessage(vbLf & prefix_name & "数模三角网口径：挖方 " & FormatVolume(tinCutAll) &
                            " m³，填方 " & FormatVolume(tinFillAll) & " m³，净 " &
                            FormatVolume(tinCutAll - tinFillAll) & " m³。")
        End If
        ' ==== 耗时明细（哪一步最慢，一眼看出） ====
        Dim rows As New List(Of TimingRow)()
        AddRow(rows, "① 环构建（地面求交 + 取高程）", tRing,
               "环 " & ringTotal & " 个，平均点数 " & If(ringTotal > 0, (ringPts / CDbl(ringTotal)).ToString("0.0", CultureInfo.InvariantCulture), "0"))
        AddRow(rows, "   其中 射线×三角网边求交", _prBreak, "调 " & ringTotal & " 次")
        AddRow(rows, "   其中 ElevateAtD 逐点取高程", _prElev,
               _prElevN & " 点，" & If(_prElevN > 0, (TicksToMs(_prElev) / _prElevN).ToString("0.000", CultureInfo.InvariantCulture), "0") & " ms/点")
        AddRow(rows, "② 环点数对齐 PadRingOnStraight", tPad, "")
        AddRow(rows, "③ 临时断面环建库（Polyline3d）", tPoly, ringTotal & " 条")
        AddRow(rows, "④ 取放样截面 EntitiesOf", tEnt, "")
        AddRow(rows, "⑤ 放样 loft（逐对）", tLoftPair, loftPairTry & " 次调用，失败 " & loftPairFail)
        AddRow(rows, "⑥ 放样 loft（多截面救援）", tLoftAll, loftAllTry & " 次调用")
        AddRow(rows, "⑦ 实体体积 MassProperties", tVol, solidTotal & " 个实体")
        AddRow(rows, "⑧ 数模三角网方量", tTin, "")
        AddRow(rows, "⑨ 断面链 + 棱柱方量", tChainQty, "")
        AddRow(rows, "⑩ 刷新显示 FlushGraphics", tFlush, "")
        PrintTiming(ed, sw.ElapsedTicks, rows)
        If solidTotal = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "未生成任何实体：断面环退化（坡口未交地 / 截断段过短），请核对放坡结果。")
        Else
            ed.WriteMessage(vbLf & "✅ " & prefix_name & "网格转实体完成，实体在图层「" & SSM_LAYER & "」，已置着色显示。")
        End If
    End Sub

    ''' <summary>体积文本（千分位 + 两位小数）。</summary>
    Private Shared Function FormatVolume(v As Double) As String
        Return v.ToString("N2", CultureInfo.InvariantCulture)
    End Function

    ''' <summary>
    ''' 一个断面的闭合环（断面楔形）：射线上的断面节点（设计点 → 坡顶/马道 → 坡口/截断点）
    ''' + 沿射线方向从末节点回到设计点的地面采样点（z 查数模，查不到按首末高程线性插值）
    ''' + 回到设计点闭合。折点保持原样（不重采样），点数对齐由 PadRingOnStraight 处理。
    ''' 退化（末节点偏距过小 / 环点数不足）返回 Nothing。
    ''' </summary>
    Private Function BuildSectionRing(s As SlopeSection, nodes As List(Of SecNode),
                                      model As TerrainModel, Optional exactGround As Boolean = True) As List(Of Point3d)
        If s Is Nothing OrElse nodes Is Nothing OrElse nodes.Count < 2 Then Return Nothing
        Dim dx As Double = s.DirX, dy As Double = s.DirY
        If Math.Abs(dx) < 1.0E-9 AndAlso Math.Abs(dy) < 1.0E-9 Then Return Nothing

        Dim pts As New List(Of Point3d)()
        ' 1) 断面节点（坡面轮廓），剔除与前一点重合的点（退化边会让 loft 失败）
        For Each n As SecNode In nodes
            Dim p As New Point3d(n.X, n.Y, n.Z)
            If pts.Count = 0 OrElse p.DistanceTo(pts(pts.Count - 1)) > 1.0E-3 Then pts.Add(p)
        Next
        If pts.Count < 2 Then Return Nothing

        ' 2) 末节点（坡口/截断点）的偏距；太小说明断面没放出去
        Dim last As Point3d = pts(pts.Count - 1)
        Dim rEnd As Double = (last.X - s.X) * dx + (last.Y - s.Y) * dy
        If rEnd < 0.5 Then Return Nothing

        ' 3) 地面回程：从 rEnd 内侧回到 r=0。
        '    优先用「射线与数模三角形边求交」的真交点 —— 节点就是地形折线的折点，弦误差为零；
        '    求交失败（无数模 / 射线落在数模外）时退回等步长采样（SSM_GROUND_STEP）。
        Dim zBase As Double = If(Double.IsNaN(s.GroundZ), s.DesignZ, s.GroundZ)
        Dim zEnd As Double = last.Z
        Dim brk As List(Of Double) = Nothing
        If exactGround AndAlso model IsNot Nothing Then
            _prSw.Restart()
            brk = model.GroundBreaksAlongRay(s.X, s.Y, dx, dy, rEnd, SSM_GROUND_MAX * 2)
            _prBreak += _prSw.ElapsedTicks
        End If
        If brk IsNot Nothing AndAlso brk.Count > 0 Then
            Dim prevR As Double = rEnd
            For j As Integer = brk.Count - 1 To 0 Step -1
                Dim r As Double = brk(j)
                If r <= 0.05 OrElse r >= rEnd - 0.05 Then Continue For
                If prevR - r < SSM_BREAK_MIN Then Continue For
                AppendGroundPoint(pts, s, r, zBase, zEnd, model)
                prevR = r
            Next
            AppendGroundPoint(pts, s, 0.0, zBase, zEnd, model)
        Else
            Dim nSeg As Integer = CInt(Math.Ceiling(rEnd / SSM_GROUND_STEP))
            If nSeg < 1 Then nSeg = 1
            If nSeg > SSM_GROUND_MAX Then nSeg = SSM_GROUND_MAX
            For j As Integer = 1 To nSeg
                Dim r As Double = rEnd * (1.0 - j / CDbl(nSeg))
                If j = nSeg Then r = 0.0
                AppendGroundPoint(pts, s, r, zBase, zEnd, model)
            Next
        End If

        ' 4) 环闭合到设计点（首点）：首点即设计线点，闭合边为该点的竖直切面
        If pts.Count < 3 Then Return Nothing
        Return pts
    End Function

    ''' <summary>
    ''' 向断面环追加一个地面点：偏距 r 处的 z 取原地形（数模三角面插值）；
    ''' 数模查不到时在 r=0 与 r=rEnd 之间按偏距比例线性插值。
    ''' </summary>
    Private Shared Sub AppendGroundPoint(pts As List(Of Point3d), s As SlopeSection, r As Double,
                                         zBase As Double, zEnd As Double, model As TerrainModel)
        If pts Is Nothing OrElse pts.Count = 0 Then Return
        Dim rEnd As Double = (pts(pts.Count - 1).X - s.X) * s.DirX + (pts(pts.Count - 1).Y - s.Y) * s.DirY
        Dim x As Double = s.X + s.DirX * r
        Dim y As Double = s.Y + s.DirY * r
        Dim z As Double
        Dim gz As Double? = Nothing
        If model IsNot Nothing Then
            _prSw.Restart()
            gz = model.ElevateAtD(x, y, False)
            _prElev += _prSw.ElapsedTicks
            _prElevN += 1
        End If
        If gz.HasValue AndAlso Not Double.IsNaN(gz.Value) Then
            z = gz.Value
        Else
            If rEnd <= 1.0E-6 Then Return
            z = zBase + (zEnd - zBase) * (r / rEnd)
        End If
        Dim p As New Point3d(x, y, z)
        If p.DistanceTo(pts(pts.Count - 1)) > 1.0E-3 Then pts.Add(p)
    End Sub

    ''' <summary>
    ''' 环的形状、折点位置、体积都不变，只为让相邻两环顶点数一致、loft 顶点一一对应。
    ''' </summary>
    Private Shared Sub PadRingOnStraight(ring As List(Of Point3d), target As Integer)
        If ring Is Nothing Then Return
        If ring.Count >= target Then Return
        Dim need As Integer = target - ring.Count
        Dim n As Integer = ring.Count
        If n < 2 OrElse need <= 0 Then Return

        ' 找最长边（含闭合边），在它的中间等分插点
        Dim bi As Integer = 0
        Dim bl As Double = -1.0
        For i As Integer = 0 To n - 1
            Dim a As Point3d = ring(i)
            Dim b As Point3d = ring((i + 1) Mod n)
            Dim L As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2 + (b.Z - a.Z) ^ 2)
            If L > bl Then bl = L : bi = i
        Next
        Dim pa As Point3d = ring(bi)
        Dim pb As Point3d = ring((bi + 1) Mod n)

        Dim add As New List(Of Point3d)()
        For k As Integer = 1 To need
            Dim u As Double = k / CDbl(need + 1)
            add.Add(New Point3d(pa.X + (pb.X - pa.X) * u, pa.Y + (pb.Y - pa.Y) * u, pa.Z + (pb.Z - pa.Z) * u))
        Next
        ring.InsertRange(bi + 1, add)
    End Sub

    ''' <summary>
    ''' 数模三角网口径方量（第三路独立算法，与实体体积、棱柱法互校）：
    ''' 1) 用本段各断面的「设计点」链 + 「坡口点」链围成平面楔形范围（多边形）；
    ''' 2) 遍历数模三角形，质心落在范围内的三角形参与统计 —— 三角形用数模原始节点坐标，
    '''    不重采样、不插格网，几何上就是数模那张三角网；
    ''' 3) 每块三角形按"竖向棱柱"积分：体积 = 三角形平面投影面积 × 质心处（地形高程 − 设计坡面高程）；
    ''' 4) 高差为正计入挖方、为负计入填方，各段按自身挖/填性质取用。
    ''' 说明：设计坡面在三角形内按断面链线性插值（三角形面积约 0.7 m²，插值误差可忽略）。
    ''' </summary>
    Private Function TinTriangleVolume(secs As List(Of SlopeSection), chains As List(Of List(Of SecNode)),
                                       model As TerrainModel, isFill As Boolean,
                                       ByRef cutV As Double, ByRef fillV As Double,
                                       ByRef triN As Integer, ByRef areaXY As Double) As Boolean
        If model Is Nothing OrElse secs Is Nothing OrElse secs.Count = 0 Then Return False

        ' 1) 平面楔形范围：设计点链 + 坡口点链（反向闭合）
        Dim dp As New List(Of Point3d)()
        Dim tp As New List(Of Point3d)()
        For i As Integer = 0 To secs.Count - 1
            Dim ch As List(Of SecNode) = chains(i)
            If ch Is Nothing OrElse ch.Count < 2 Then Continue For
            Dim p0 As New Point3d(ch(0).X, ch(0).Y, 0.0)
            Dim pn As New Point3d(ch(ch.Count - 1).X, ch(ch.Count - 1).Y, 0.0)
            If dp.Count = 0 OrElse p0.DistanceTo(dp(dp.Count - 1)) > 1.0E-3 Then
                dp.Add(p0)
                tp.Add(pn)
            End If
        Next
        If dp.Count < 2 Then Return False

        Dim poly As New List(Of Point3d)()
        poly.AddRange(dp)
        For i As Integer = tp.Count - 1 To 0 Step -1
            poly.Add(tp(i))
        Next
        If poly.Count < 3 Then Return False

        Dim minX As Double = Double.MaxValue, maxX As Double = Double.MinValue
        Dim minY As Double = Double.MaxValue, maxY As Double = Double.MinValue
        For Each p As Point3d In poly
            If p.X < minX Then minX = p.X
            If p.X > maxX Then maxX = p.X
            If p.Y < minY Then minY = p.Y
            If p.Y > maxY Then maxY = p.Y
        Next

        ' 2~4) 逐三角形积分
        Dim cnt As Integer = model.Triangles.Count
        For t As Integer = 0 To cnt - 1
            Dim tri As TerrainTriangle = model.Triangles(t)
            Dim pa As TerrainPoint = model.Points(tri.I)
            Dim pb As TerrainPoint = model.Points(tri.J)
            Dim pc As TerrainPoint = model.Points(tri.K)
            Dim cx As Double = (pa.X + pb.X + pc.X) / 3.0
            Dim cy As Double = (pa.Y + pb.Y + pc.Y) / 3.0
            If cx < minX OrElse cx > maxX OrElse cy < minY OrElse cy > maxY Then Continue For
            If Not PointInPoly(cx, cy, poly) Then Continue For

            Dim axy As Double = Math.Abs((pb.X - pa.X) * (pc.Y - pa.Y) - (pc.X - pa.X) * (pb.Y - pa.Y)) / 2.0
            If axy < 1.0E-6 Then Continue For
            Dim zT As Double = (pa.Z + pb.Z + pc.Z) / 3.0
            Dim zS As Double = SlopeSurfaceZ(secs, chains, cx, cy)
            If Double.IsNaN(zS) Then Continue For

            Dim dz As Double = zT - zS
            If dz >= 0.0 Then cutV += axy * dz Else fillV += axy * (-dz)
            triN += 1
            areaXY += axy
        Next
        Return True
    End Function

    ''' <summary>设计坡面在平面点 (x,y) 处的高程：在相邻两断面之间按桩号插值（各断面内按偏距线性插值）。</summary>
    Private Function SlopeSurfaceZ(secs As List(Of SlopeSection), chains As List(Of List(Of SecNode)),
                                   x As Double, y As Double) As Double
        Dim n As Integer = secs.Count
        If n = 1 Then Return ChainZAt(secs(0), chains(0), x, y)

        ' 找最近的设计点连线段（断面序即桩号序）
        Dim bestK As Integer = -1
        Dim bestT As Double = 0.0
        Dim bestD2 As Double = Double.MaxValue
        For k As Integer = 0 To n - 2
            Dim ca As List(Of SecNode) = chains(k), cb As List(Of SecNode) = chains(k + 1)
            If ca.Count = 0 OrElse cb.Count = 0 Then Continue For
            Dim x0 As Double = ca(0).X, y0 As Double = ca(0).Y
            Dim dx As Double = cb(0).X - x0, dy As Double = cb(0).Y - y0
            Dim L2 As Double = dx * dx + dy * dy
            If L2 < 1.0E-9 Then Continue For
            Dim t As Double = ((x - x0) * dx + (y - y0) * dy) / L2
            If t < 0.0 Then t = 0.0
            If t > 1.0 Then t = 1.0
            Dim qx As Double = x0 + dx * t, qy As Double = y0 + dy * t
            Dim d2 As Double = (x - qx) ^ 2 + (y - qy) ^ 2
            If d2 < bestD2 Then
                bestD2 = d2
                bestK = k
                bestT = t
            End If
        Next
        If bestK < 0 Then Return Double.NaN

        Dim za As Double = ChainZAt(secs(bestK), chains(bestK), x, y)
        Dim zb As Double = ChainZAt(secs(bestK + 1), chains(bestK + 1), x, y)
        If Double.IsNaN(za) Then Return zb
        If Double.IsNaN(zb) Then Return za
        Return za + (zb - za) * bestT
    End Function

    ''' <summary>断面链在平面点 (x,y) 处的高程：按偏距在节点链上线性插值，超出末端按最后一段坡度延伸。</summary>
    Private Function ChainZAt(s As SlopeSection, ch As List(Of SecNode), x As Double, y As Double) As Double
        If s Is Nothing OrElse ch Is Nothing OrElse ch.Count = 0 Then Return Double.NaN
        Dim r As Double = (x - s.X) * s.DirX + (y - s.Y) * s.DirY
        Dim r0 As Double = (ch(0).X - s.X) * s.DirX + (ch(0).Y - s.Y) * s.DirY
        Dim z0 As Double = ch(0).Z
        If ch.Count = 1 Then Return z0
        For i As Integer = 1 To ch.Count - 1
            Dim r1 As Double = (ch(i).X - s.X) * s.DirX + (ch(i).Y - s.Y) * s.DirY
            Dim z1 As Double = ch(i).Z
            If (r >= r0 AndAlso r <= r1) OrElse (r <= r0 AndAlso r >= r1) Then
                Dim d As Double = r1 - r0
                If Math.Abs(d) < 1.0E-9 Then Return z1
                Return z0 + (z1 - z0) * (r - r0) / d
            End If
            r0 = r1
            z0 = z1
        Next
        ' 超出末端（坡口点以外）：按最后一段坡度延伸（末段通常就是末级坡面，坡度一致）
        Dim rLast As Double = (ch(ch.Count - 1).X - s.X) * s.DirX + (ch(ch.Count - 1).Y - s.Y) * s.DirY
        Dim rPrev As Double = (ch(ch.Count - 2).X - s.X) * s.DirX + (ch(ch.Count - 2).Y - s.Y) * s.DirY
        Dim dLast As Double = rLast - rPrev
        If Math.Abs(dLast) < 1.0E-9 Then Return ch(ch.Count - 1).Z
        Return ch(ch.Count - 1).Z + (ch(ch.Count - 1).Z - ch(ch.Count - 2).Z) * (r - rLast) / dLast
    End Function

    ''' <summary>平面点在多边形内（射线交叉计数，poly 视为闭合）。</summary>
    Private Shared Function PointInPoly(px As Double, py As Double, poly As List(Of Point3d)) As Boolean
        Dim inside As Boolean = False
        Dim n As Integer = poly.Count
        Dim j As Integer = n - 1
        For i As Integer = 0 To n - 1
            Dim xi As Double = poly(i).X, yi As Double = poly(i).Y
            Dim xj As Double = poly(j).X, yj As Double = poly(j).Y
            If ((yi > py) <> (yj > py)) Then
                Dim xCross As Double = (xj - xi) * (py - yi) / (yj - yi) + xi
                If px < xCross Then inside = Not inside
            End If
            j = i
        Next
        Return inside
    End Function

End Class

