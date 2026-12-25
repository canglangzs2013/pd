Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令 TOERAY / TOERAYJ（试验）：把偏移法坡口线用的那批断面射线按 dt 原样画出来，
''' 一条射线一条线（起点=设计纵线上的设计点，终点=该断面的坡口点），并在图旁画图例。
'''
''' 分色按射线类型（_raysDt 里的 Kind 字符串，不是 InsertedFeat 标记——补插射线在
''' InsertInterpolatedSections 里并未置该标记，Kind 才可靠）：
'''   灰 8  法向射线（RayStep 档）
'''   青 4  马道补插 / 凸点锥角马道补插
'''   绿 3  边坡补插 / 凸点锥角边坡补插
'''   蓝 5  凸点扇形角度射线
'''   洋红 6 凸点起始/终止/虚拟射线
'''   红 1  凸点锥角截断 / 凹点截断射线
'''   黄 2  无坡口点（被凹点截断平面切掉）
''' 命令栏同时打印各类条数、相邻桩号差 min/max/avg，以及偏离 RayStep 超 1 mm 的桩号清单。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const RAY_DUMP_LAYER As String = "HW_试验_射线"

    ''' <summary>命令 TOERAY：图上取设计纵线，与 TOEOFF 同一条链路（不含马道/边坡补插）。</summary>
    Public Sub DrawSectionRays()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "断面射线显示（试验）TOERAY")

        Dim ctx As TrimContext = Nothing
        If Not PrepareTrim(doc, ed, ctx) Then Return
        _toeMiter = PromptHelper.GetBinaryChoice(ed, "凸角处理方式", "斜角（锥角截断）", "圆角（扇形密射）")
        _par.ConvexMiter = _toeMiter
        Dim model As TerrainModel = Command_TinSection.LoadModel(doc.Database, ed)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，未计算。")
            Return
        End If
        Dim secs As List(Of SlopeSection) = PlanSectionsTrial(model, ctx.Verts, ctx.NodeZ, False)
        If secs Is Nothing OrElse secs.Count = 0 Then Return
        DrawRaysAndReport(ed, doc.Database)
    End Sub

    ''' <summary>命令 TOERAYJ：吃参数 JSON，与 TOEOFFJ 同一条链路（不含补插），用于对照。</summary>
    Public Sub DrawSectionRaysFromJson()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "断面射线显示（试验）TOERAYJ")

        Dim def As String = IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "未命名设计纵线.json")
        Dim opt As New PromptStringOptions(vbLf & prefix_name & "参数 JSON 路径 <回车默认 " & def & ">: ")
        opt.AllowSpaces = True
        Dim ps As PromptResult = ed.GetString(opt)
        Dim json As String = If(ps.Status = PromptStatus.OK AndAlso ps.StringResult.Trim() <> "",
                                ps.StringResult.Trim(), def)
        If Not IO.File.Exists(json) Then
            ed.WriteMessage(vbLf & prefix_name & "找不到参数文件：" & json)
            Return
        End If

        Dim par As SlopeParams = Nothing, nodes As List(Of DesignNode) = Nothing, err As String = ""
        If Not SlopeParams.LoadBundle(json, par, nodes, err) OrElse nodes Is Nothing OrElse nodes.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "参数文件无效：" & err)
            Return
        End If
        Dim model As TerrainModel = TerrainModel.LoadTin(par.TinPath)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "数模载入失败：" & par.TinPath)
            Return
        End If

        Dim verts As New List(Of Point3d)(), nodeZ(nodes.Count - 1) As Double
        For i As Integer = 0 To nodes.Count - 1
            verts.Add(New Point3d(nodes(i).X, nodes(i).Y, nodes(i).Z))
            nodeZ(i) = nodes(i).Z
        Next
        _sideLeft = Not PromptHelper.GetBinaryChoice(ed, "放坡方向（相对设计纵线前进方向）", "右侧", "左侧")
        _par = par
        _toeMiter = PromptHelper.GetBinaryChoice(ed, "凸角处理方式", "斜角（锥角截断）", "圆角（扇形密射）")
        _par.ConvexMiter = _toeMiter
        Dim secs As List(Of SlopeSection) = PlanSectionsTrial(model, verts, nodeZ, False)
        If secs Is Nothing OrElse secs.Count = 0 Then Return
        DrawRaysAndReport(ed, doc.Database)
    End Sub

    ''' <summary>
    ''' 与 PlanSections（PlanOffset.vb:1313）同序的射线/断面准备，差别只有两点：
    ''' ① 数模直接吃传进来的对象（TOEOFFJ 用 par.TinPath），不从图纸 LoadModel；
    ''' ② includeInterp=False 时不调 InsertInterpolatedSections，即不做马道/边坡补插。
    ''' 顺序：零点射线 → 桩号射线（含凸点锥角/扇形）→ 断面 → 凹点平面裁剪 → 分组 →（补插）→ 零点断面。
    ''' </summary>
    Private Function PlanSectionsTrial(model As TerrainModel, verts As List(Of Point3d), nodeZ As Double(),
                                       includeInterp As Boolean,
                                       Optional extraSta As List(Of Double) = Nothing) As List(Of SlopeSection)
        Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
        _chineCorners.Clear() : _miterCorners.Clear()
        _model = model
        BuildDesignLineTable(verts, nodeZ)

        Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(verts, nodeZ)
        ' 零点落在设计纵线转折点上时按零点保留，不再冲突终止。
        If Not Double.IsNaN(FirstZeroOnTurnSameNature(verts, zeros, nodeZ)) Then
            ed.WriteMessage(vbLf & prefix_name & "零点落在转折点上且前后边坡性质相同，未计算。")
            Return Nothing
        End If
        _groups = BuildSlopeGroups(verts, nodeZ, zeros)

        _raysDt = New List(Of SlopeRay)()
        InsertZeroPointRays(zeros, _raysDt)
        AddExtraStationRays(verts, extraSta)      ' 先插马道/边坡端点的补插桩号
        BuildRaysDt(verts, nodeZ, _raysDt)        ' 再按 0.5 m 步长布桩号
        SortRaysDt(_raysDt)

        ' 参数窗口的「交地点计算方式」接到断面链：2=继续放坡（一条射线可出多个交地点），1=首个交地点即停。
        ' 只在本次断面计算内生效，算完立刻复位，不影响原有放坡命令。
        ContinueAfterToe = True
        Dim secs As List(Of SlopeSection) = ComputeSections()
        ContinueAfterToe = False
        If secs Is Nothing OrElse secs.Count = 0 Then Return secs
        ClipNormalRaysByConcavePlanes(secs)
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
        AssignGroups(secs)
        If includeInterp Then InsertInterpolatedSections(secs)
        InsertZeroPointSections(secs, zeros)
        AssignGroups(secs)
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
        Return secs
    End Function

    ''' <summary>把 _raysDt 逐条落成三维线，统计各类条数，并在图旁画图例（两个入口共用）。</summary>
    Private Sub DrawRaysAndReport(ed As Editor, db As Database)
        Dim cnt As New Dictionary(Of String, Integer)()
        Dim box As New Extents3d()
        Dim hasBox As Boolean = False
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, RAY_DUMP_LAYER, 7)
            For Each r As SlopeRay In _raysDt
                Dim ex As Double = r.Ex, ey As Double = r.Ey
                If Double.IsNaN(ex) OrElse Double.IsNaN(ey) Then Continue For
                Dim key As String = RayKindName(r)
                If cnt.ContainsKey(key) Then cnt(key) += 1 Else cnt(key) = 1
                Dim zS As Double = SafeZ(r.Sz), zE As Double = SafeZ(r.Ez)
                AddPlanPolyline(tr, btr, lid,
                                New List(Of Point2d) From {New Point2d(r.Sx, r.Sy), New Point2d(ex, ey)},
                                RayAci(r), New Double() {zS, zE}, 0.0)
                If Not hasBox Then
                    box = New Extents3d(New Point3d(r.Sx, r.Sy, zS), New Point3d(r.Sx, r.Sy, zS))
                    hasBox = True
                End If
                box.AddPoint(New Point3d(r.Sx, r.Sy, zS))
                box.AddPoint(New Point3d(ex, ey, zE))
            Next
            If hasBox Then DrawRayLegend(tr, btr, lid, box, cnt)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "射线已画 " & _raysDt.Count & " 条到图层 " & RAY_DUMP_LAYER & "。")
        For Each kv As KeyValuePair(Of String, Integer) In cnt
            ed.WriteMessage(vbLf & "    " & RayAciOfName(kv.Key) & " 色  " & kv.Key & "：" & kv.Value & " 条")
        Next
        ReportRaySpacing(ed)
    End Sub

    ''' <summary>射线类型 → 中文名（与 Kind 字符串一致，补插/锥角补插统一成 4 类便于看）。</summary>
    Private Shared Function RayKindName(r As SlopeRay) As String
        Select Case r.Kind
            Case RK_BERM_FILL, RK_MT_BERM_FILL : Return "马道补插"
            Case RK_SLOPE_FILL, RK_MT_SLOPE_FILL : Return "边坡补插"
            Case RK_ANGLE : Return "凸点扇形角度"
            Case RK_MITER_START, RK_MITER_END, RK_MITER_VIRTUAL : Return "凸点锥角/虚拟"
            Case RK_CONVEX_TRIM, RK_CHINE_TRIM, RK_CHINE_CRITICAL : Return "棱线截断"
            Case RK_NO_TOE : Return "无坡口点"
            Case Else : Return "法向射线"
        End Select
    End Function

    ''' <summary>类型 → 颜色：灰=法向、青=马道补插、绿=边坡补插、蓝=扇形、洋红=锥角、红=截断、黄=无坡口点。</summary>
    Private Shared Function RayAci(r As SlopeRay) As Integer
        Return RayAciOfName(RayKindName(r))
    End Function

    Private Shared Function RayAciOfName(name As String) As Integer
        Select Case name
            Case "马道补插" : Return 4
            Case "边坡补插" : Return 3
            Case "凸点扇形角度" : Return 5
            Case "凸点锥角/虚拟" : Return 6
            Case "棱线截断" : Return 1
            Case "无坡口点" : Return 2
            Case Else : Return 8
        End Select
    End Function

    ''' <summary>图例：在射线包围盒下方逐行画「色条 + 名称（条数）」，字高随图幅自适应。</summary>
    Private Sub DrawRayLegend(tr As Transaction, btr As BlockTableRecord, lid As ObjectId,
                              box As Extents3d, cnt As Dictionary(Of String, Integer))
        Dim spanX As Double = box.MaxPoint.X - box.MinPoint.X
        Dim spanY As Double = box.MaxPoint.Y - box.MinPoint.Y
        Dim h As Double = Math.Max(0.8, Math.Max(spanX, spanY) / 300.0)
        Dim rowH As Double = 2.6 * h, barLen As Double = 6.0 * h
        Dim x0 As Double = box.MinPoint.X, y As Double = box.MinPoint.Y - 2.0 * rowH
        Dim z As Double = box.MinPoint.Z

        ' 标题
        AddLegendRow(tr, btr, lid, x0, y, z, 0.0, rowH, h, 7, "断面射线图例")
        y -= rowH
        Dim order As String() = {"法向射线", "马道补插", "边坡补插", "凸点扇形角度", "凸点锥角/虚拟", "棱线截断", "无坡口点"}
        For Each name As String In order
            Dim n As Integer = If(cnt.ContainsKey(name), cnt(name), 0)
            Dim aci As Integer = RayAciOfName(name)
            AddPlanPolyline(tr, btr, lid,
                            New List(Of Point2d) From {New Point2d(x0, y), New Point2d(x0 + barLen, y)},
                            aci, New Double() {z, z}, 0.0)
            Dim tx As New DBText()
            tx.SetDatabaseDefaults(btr.Database)
            tx.TextString = name & "（" & n & " 条）"
            tx.Height = h
            tx.Position = New Point3d(x0 + barLen + 1.5 * h, y - h * 0.5, z)
            tx.LayerId = lid
            tx.ColorIndex = aci
            btr.AppendEntity(tx) : tr.AddNewlyCreatedDBObject(tx, True)
            y -= rowH
        Next
    End Sub

    Private Sub AddLegendRow(tr As Transaction, btr As BlockTableRecord, lid As ObjectId,
                             x As Double, y As Double, z As Double, barW As Double, rowH As Double,
                             h As Double, aci As Integer, text As String)
        If barW > 0.0 Then
            AddPlanPolyline(tr, btr, lid,
                            New List(Of Point2d) From {New Point2d(x, y), New Point2d(x + barW, y)},
                            aci, New Double() {z, z}, 0.0)
        End If
        Dim tx As New DBText()
        tx.SetDatabaseDefaults(btr.Database)
        tx.TextString = text
        tx.Height = h * 1.25
        tx.Position = New Point3d(x, y, z)
        tx.LayerId = lid
        tx.ColorIndex = aci
        btr.AppendEntity(tx) : tr.AddNewlyCreatedDBObject(tx, True)
    End Sub

    ''' <summary>Z 无效（NaN / 超大）时退回 0，免得图元跑到无穷远。</summary>
    Private Shared Function SafeZ(z As Double) As Double
        Return If(Double.IsNaN(z) OrElse Math.Abs(z) > 1.0E9, 0.0, z)
    End Function

    ''' <summary>
    ''' 桩号间距核对：按 dt 顺序算相邻桩号差，打印 min/max/avg，并把偏离 RayStep 超 1 mm 的桩号
    ''' 逐条列出（带该桩号的射线类型），直接看“哪一档不是 0.5、是什么射线导致的”。
    ''' </summary>
    Private Sub ReportRaySpacing(ed As Editor)
        Dim st As New List(Of Double)()
        Dim nameOfSta As New Dictionary(Of Double, String)()
        For Each r As SlopeRay In _raysDt
            If r.StationKind = SK_ZERO Then Continue For
            If Double.IsNaN(r.Ex) OrElse Double.IsNaN(r.Ey) Then Continue For
            If Not st.Contains(r.Station) Then st.Add(r.Station)
            Dim nm As String = RayKindName(r)
            If nameOfSta.ContainsKey(r.Station) Then
                If Not nameOfSta(r.Station).Contains(nm) Then nameOfSta(r.Station) &= "/" & nm
            Else
                nameOfSta(r.Station) = nm
            End If
        Next
        st.Sort()
        If st.Count < 2 Then Return
        Dim dMin As Double = Double.MaxValue, dMax As Double = 0.0, sum As Double = 0.0, badCnt As Integer = 0
        Dim bad As New List(Of String)()
        For i As Integer = 1 To st.Count - 1
            Dim d As Double = st(i) - st(i - 1)
            dMin = Math.Min(dMin, d) : dMax = Math.Max(dMax, d) : sum += d
            If Math.Abs(d - RayStep) > 0.001 Then
                badCnt += 1
                If bad.Count < 30 Then
                    bad.Add("    " & J(st(i - 1)) & " → " & J(st(i)) & "  差 " & d.ToString("F4") & "  " & nameOfSta(st(i)))
                End If
            End If
        Next
        ed.WriteMessage(vbLf & prefix_name & "唯一桩号 " & st.Count & " 个；相邻桩号差 min " & dMin.ToString("F4") &
                        " / max " & dMax.ToString("F4") & " / 平均 " & (sum / (st.Count - 1)).ToString("F4") &
                        "（RayStep=" & RayStep.ToString("F2") & "）")
        If badCnt = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "全部桩号严格按 " & RayStep.ToString("F2") & " m 等分。")
        Else
            ed.WriteMessage(vbLf & prefix_name & "偏离 " & RayStep.ToString("F2") & " m 的档数 " & badCnt & "（列前 " & bad.Count & "）：")
            For Each s As String In bad : ed.WriteMessage(vbLf & s) : Next
        End If
    End Sub

''' <summary>
    ''' 命令 TOECHK（试验）：量马道/边坡补插射线坡口点的误差。
    ''' 对每条补插射线做两件事：
    '''   1) 残差 resZ = 射线坡口点 Z（数模地面） − 断面链在该偏距处的高程（坡面/马道面），即点偏离坡面的量；
    '''   2) 沿同一方向重算真实交地点偏距 vTrue（链高 − 地面 = 0 的根，二分），误差 errV = vTrue − 现有偏距。
    ''' 再抽一批普通法向射线做同样测量作对照（它们由 ComputeSections 直接求根，errV 应接近 0）。
    ''' 命令栏输出各类补插的条数、|errV| 与 |resZ| 的 max/mean，以及最差的 10 条明细。
    ''' </summary>
    Public Sub CheckInterpToeError()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "补插坡口点误差核查（试验）TOECHK")

        Dim ctx As TrimContext = Nothing
        If Not PrepareTrim(doc, ed, ctx) Then Return
        _toeMiter = PromptHelper.GetBinaryChoice(ed, "凸角处理方式", "斜角（锥角截断）", "圆角（扇形密射）")
        _par.ConvexMiter = _toeMiter
        Dim secs As List(Of SlopeSection) = PlanSections(ed, doc.Database, ctx.Verts, ctx.NodeZ)
        If secs Is Nothing OrElse secs.Count = 0 Then Return

        ' 补插射线逐条量；普通射线抽样对照
        MeatureRays(ed, True)
        MeatureRays(ed, False)
    End Sub

    ''' <summary>统计一批射线（interp=True 取补插、False 取普通法向抽样 40 条）的偏距误差与坡面残差。</summary>
    Private Sub MeatureRays(ed As Editor, interp As Boolean)
        Dim cnt As Integer = 0, sampleStep As Integer = Math.Max(1, _raysDt.Count \ 40)
        Dim worst As New List(Of Tuple(Of Double, String))()
        Dim maxErr As Double = 0.0, sumErr As Double = 0.0, maxRes As Double = 0.0, sumRes As Double = 0.0
        For idx As Integer = 0 To _raysDt.Count - 1
            Dim r As SlopeRay = _raysDt(idx)
            Dim isInterp As Boolean = IsInterpKind(r.Kind)
            If isInterp <> interp Then Continue For
            If Not interp AndAlso idx Mod sampleStep <> 0 Then Continue For
            Dim s As SlopeSection = Nothing
            If Not _secByRay.TryGetValue(r, s) OrElse s Is Nothing Then Continue For
            If s.Nodes Is Nothing OrElse s.Nodes.Count < 2 OrElse r.Len_2d <= 0.0 Then Continue For

            Dim v As Double = r.Len_2d
            Dim resZ As Double = GroundZAt(r.Ex, r.Ey) - ChainZAt(s, v)
            Dim vTrue As Double = TrueToeDist(s, v)
            Dim err As Double = If(Double.IsNaN(vTrue), Double.NaN, vTrue - v)
            cnt += 1
            If Not Double.IsNaN(err) Then
                maxErr = Math.Max(maxErr, Math.Abs(err)) : sumErr += Math.Abs(err)
            End If
            If Not Double.IsNaN(resZ) Then
                maxRes = Math.Max(maxRes, Math.Abs(resZ)) : sumRes += Math.Abs(resZ)
            End If
            If Not Double.IsNaN(err) AndAlso Math.Abs(err) > 0.002 AndAlso worst.Count < 400 Then
                worst.Add(Tuple.Create(Math.Abs(err), "    桩号 " & J(r.Station) & "  " & RayKindName(r) &
                                       "  偏距 " & v.ToString("F3") & "  真解 " & vTrue.ToString("F3") &
                                       "  误差 " & err.ToString("F4") & " m  坡面残差 " & resZ.ToString("F4") & " m"))
            End If
        Next
        If cnt = 0 Then Return
        worst.Sort(Function(a, b) b.Item1.CompareTo(a.Item1))
        Dim head As String = If(interp, "补插射线", "普通射线（对照）")
        ed.WriteMessage(vbLf & prefix_name & head & " " & cnt & " 条：|偏距误差| max " & maxErr.ToString("F4") &
                        " / mean " & (sumErr / cnt).ToString("F4") & " m；|坡面残差| max " & maxRes.ToString("F4") &
                        " / mean " & (sumRes / cnt).ToString("F4") & " m")
        For i As Integer = 0 To Math.Min(10, worst.Count) - 1
            ed.WriteMessage(vbLf & worst(i).Item2)
        Next
    End Sub

    ''' <summary>补插类射线的类型判定（马道/边坡补插，含凸点锥角补插）。</summary>
    Private Shared Function IsInterpKind(kind As String) As Boolean
        Return kind = RK_BERM_FILL OrElse kind = RK_SLOPE_FILL OrElse
               kind = RK_MT_BERM_FILL OrElse kind = RK_MT_SLOPE_FILL
    End Function

    ''' <summary>断面链在偏距 v 处的高程（节点沿射线方向按距离线性内插，超出末节点按末段延长）。</summary>
    Private Shared Function ChainZAt(s As SlopeSection, v As Double) As Double
        Dim n As List(Of SecNode) = s.Nodes
        If v <= NodeDist(s, n(0)) Then Return n(0).Z
        For i As Integer = 1 To n.Count - 1
            Dim d0 As Double = NodeDist(s, n(i - 1)), d1 As Double = NodeDist(s, n(i))
            If v <= d1 + 1.0E-9 Then
                If d1 - d0 < 1.0E-9 Then Return n(i).Z
                Return n(i - 1).Z + (n(i).Z - n(i - 1).Z) * (v - d0) / (d1 - d0)
            End If
        Next
        Dim a As SecNode = n(n.Count - 2), b As SecNode = n(n.Count - 1)
        Dim da As Double = NodeDist(s, a), db As Double = NodeDist(s, b)
        If db - da < 1.0E-9 Then Return b.Z
        Return a.Z + (b.Z - a.Z) * (v - da) / (db - da)
    End Function

    Private Shared Function NodeDist(s As SlopeSection, n As SecNode) As Double
        Return Math.Sqrt((n.X - s.X) ^ 2 + (n.Y - s.Y) ^ 2)
    End Function

    ''' <summary>链高−地面 的零点（在现有偏距 ±3 m 窗口内找，取离现有偏距最近的根），返回偏距；找不到返回 NaN。</summary>
    Private Function TrueToeDist(s As SlopeSection, vGuess As Double) As Double
        Const WIN As Double = 3.0, STP As Double = 0.1
        Dim lo As Double = Math.Max(0.02, vGuess - WIN), hi As Double = vGuess + WIN
        Dim best As Double = Double.NaN, bestGap As Double = Double.MaxValue
        Dim pv As Double = lo, pf As Double = ChainMinusGround(s, lo)
        Dim v As Double = lo + STP
        Do While v <= hi + 1.0E-9
            Dim f As Double = ChainMinusGround(s, v)
            If Not Double.IsNaN(pf) AndAlso Not Double.IsNaN(f) AndAlso pf * f <= 0.0 Then
                Dim root As Double = Bisect(s, pv, v)
                If Not Double.IsNaN(root) AndAlso Math.Abs(root - vGuess) < bestGap Then
                    bestGap = Math.Abs(root - vGuess) : best = root
                End If
            End If
            pv = v : pf = f : v += STP
        Loop
        Return best
    End Function

    ''' <summary>链高 − 地面：>0 表示坡面还在地面之上（未到交地点）。</summary>
    Private Function ChainMinusGround(s As SlopeSection, v As Double) As Double
        Dim g As Double = GroundZAt(s.X + s.DirX * v, s.Y + s.DirY * v)
        If Double.IsNaN(g) Then Return Double.NaN
        Return ChainZAt(s, v) - g
    End Function

    Private Function Bisect(s As SlopeSection, a As Double, b As Double) As Double
        Dim fa As Double = ChainMinusGround(s, a), fb As Double = ChainMinusGround(s, b)
        If Double.IsNaN(fa) OrElse Double.IsNaN(fb) OrElse fa = 0.0 Then Return a
        For k As Integer = 1 To 40
            Dim m As Double = (a + b) * 0.5, fm As Double = ChainMinusGround(s, m)
            If Double.IsNaN(fm) Then Exit For
            If fm = 0.0 OrElse (b - a) < 1.0E-6 Then Return m
            If fa * fm < 0.0 Then b = m : fb = fm Else a = m : fa = fm
        Next
        Return (a + b) * 0.5
    End Function

    ''' <summary>
    ''' 命令 TOEJOIN（试验）：把马道线/边坡线的端点与交点并入坡口线，使坡口线严格经过这些点。
    ''' 流程：选坡口线 → 选马道线/边坡线（可多选）→ 对每条特征线取
    '''   ① 两个端点（垂足吸附到坡口线上，Z 用特征线自己的 Z——马道/坡顶端的 Z 就在坡面上）
    '''   ② 它与坡口线折线的平面交点（Z 按特征线段线性内插）
    ''' 全部按弧长排序插进坡口线顶点表，原位重画（同图层、同颜色），原坡口线被替换。
    ''' 吸附容差 TOE_JOIN_TOL，重合判定 TOE_JOIN_DEDUP。
    ''' </summary>
    Public Sub JoinFeatureEndsToToe()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "坡口线并入马道/边坡端点（试验）TOEJOIN")

        Dim peo As New PromptEntityOptions(vbLf & prefix_name & "选择坡口线: ")
        peo.SetRejectMessage(vbLf & prefix_name & "请选择多段线。")
        Dim per As PromptEntityResult = ed.GetEntity(peo)
        If per.Status <> PromptStatus.OK Then Return
        Dim pso As New PromptSelectionOptions()
        pso.MessageForAdding = vbLf & prefix_name & "选择马道线/边坡线（可多选，回车结束）: "
        Dim psr As PromptSelectionResult = ed.GetSelection(pso)
        If psr.Status <> PromptStatus.OK Then Return

        Dim db As Database = doc.Database
        Dim msg As String = ""
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim toeEnt As Entity = CType(tr.GetObject(per.ObjectId, OpenMode.ForWrite), Entity)
            Dim toePts As List(Of Point3d) = EntityPts3d(tr, toeEnt)
            If toePts.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "所选坡口线不是多段线或不含顶点，未处理。")
                Return
            End If

            ' 待并入点：特征线端点（垂足吸附）+ 与坡口线的平面交点
            Dim adds As New List(Of Point3d)()
            Dim endCnt As Integer = 0, crossCnt As Integer = 0
            For Each oid As ObjectId In psr.Value.GetObjectIds()
                Dim fe As Entity = CType(tr.GetObject(oid, OpenMode.ForRead), Entity)
                Dim fp As List(Of Point3d) = EntityPts3d(tr, fe)
                If fp.Count < 2 Then Continue For
                For Each ep As Point3d In New Point3d() {fp(0), fp(fp.Count - 1)}
                    Dim qx As Double, qy As Double, key As Double
                    Dim d As Double = NearestOnToe(toePts, ep.X, ep.Y, qx, qy, key)
                    If d <= TOE_JOIN_TOL Then
                        adds.Add(New Point3d(qx, qy, ep.Z)) : endCnt += 1
                    End If
                Next
                For i As Integer = 0 To fp.Count - 2
                    For j As Integer = 0 To toePts.Count - 2
                        Dim hit As Point3d
                        If SegmentCross2d(fp(i), fp(i + 1), toePts(j), toePts(j + 1), hit) Then
                            adds.Add(hit) : crossCnt += 1
                        End If
                    Next
                Next
            Next
            If adds.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "没有找到可并入的端点或交点（吸附容差 " &
                                TOE_JOIN_TOL.ToString("F2") & " m），坡口线未改。")
                Return
            End If

            Dim insCnt As Integer = 0
            Dim merged As List(Of Point3d) = MergeIntoToe(toePts, adds, insCnt)
            If insCnt = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "端点/交点与现有顶点重合，坡口线未改。")
                Return
            End If

            Dim lid As ObjectId = toeEnt.LayerId, aci As Integer = toeEnt.ColorIndex
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim flat As New List(Of Point2d)(merged.Count)
            Dim zs(merged.Count - 1) As Double
            For i As Integer = 0 To merged.Count - 1
                flat.Add(New Point2d(merged(i).X, merged(i).Y)) : zs(i) = merged(i).Z
            Next
            toeEnt.Erase()
            AddPlanPolyline(tr, btr, lid, flat, aci, zs, 0.0)
            tr.Commit()
            msg = "坡口线已重画：并入端点 " & endCnt & " 个、交点 " & crossCnt & " 个，实际新增顶点 " & insCnt &
                  " 个，顶点数 " & toePts.Count & " → " & merged.Count & "。"
        End Using
        ed.WriteMessage(vbLf & prefix_name & msg)
    End Sub

    Private Const TOE_JOIN_TOL As Double = 1.0
    Private Const TOE_JOIN_DEDUP As Double = 0.005

    ''' <summary>点到坡口线折线的最近点：返回平面距离，ByRef 输出垂足坐标与该点的弧长键（用于排序插入）。</summary>
    Private Shared Function NearestOnToe(toe As List(Of Point3d), x As Double, y As Double,
                                         ByRef qx As Double, ByRef qy As Double, ByRef key As Double) As Double
        Dim best As Double = Double.MaxValue, cum As Double = 0.0
        For i As Integer = 0 To toe.Count - 2
            Dim ax As Double = toe(i).X, ay As Double = toe(i).Y
            Dim dx As Double = toe(i + 1).X - ax, dy As Double = toe(i + 1).Y - ay
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy), l2 As Double = dx * dx + dy * dy
            Dim t As Double = If(l2 < 1.0E-12, 0.0, ((x - ax) * dx + (y - ay) * dy) / l2)
            t = Math.Max(0.0, Math.Min(1.0, t))
            Dim px As Double = ax + dx * t, py As Double = ay + dy * t
            Dim d As Double = Math.Sqrt((x - px) ^ 2 + (y - py) ^ 2)
            If d < best Then
                best = d : qx = px : qy = py : key = cum + len * t
            End If
            cum += len
        Next
        Return best
    End Function

    ''' <summary>两条平面线段的交点（含端点），hit.Z 按第一条线段线性内插。</summary>
    Private Shared Function SegmentCross2d(a1 As Point3d, a2 As Point3d, b1 As Point3d, b2 As Point3d,
                                           ByRef hit As Point3d) As Boolean
        Dim d1x As Double = a2.X - a1.X, d1y As Double = a2.Y - a1.Y
        Dim d2x As Double = b2.X - b1.X, d2y As Double = b2.Y - b1.Y
        Dim den As Double = d1x * d2y - d1y * d2x
        If Math.Abs(den) < 1.0E-12 Then Return False
        Dim wx As Double = b1.X - a1.X, wy As Double = b1.Y - a1.Y
        Dim t As Double = (wx * d2y - wy * d2x) / den
        Dim u As Double = (wx * d1y - wy * d1x) / den
        If t < -1.0E-9 OrElse t > 1.0 + 1.0E-9 OrElse u < -1.0E-9 OrElse u > 1.0 + 1.0E-9 Then Return False
        hit = New Point3d(a1.X + d1x * t, a1.Y + d1y * t, a1.Z + (a2.Z - a1.Z) * t)
        Return True
    End Function

    Private Shared Function Dist2d(a As Point3d, b As Point3d) As Double
        Return Math.Sqrt((a.X - b.X) ^ 2 + (a.Y - b.Y) ^ 2)
    End Function

    ''' <summary>把待并入点按弧长插进坡口线顶点表（顺序保持），去掉与相邻顶点 5 mm 内的重合点。</summary>
    Private Shared Function MergeIntoToe(toe As List(Of Point3d), adds As List(Of Point3d), ByRef insCnt As Integer) As List(Of Point3d)
        Dim cum(toe.Count - 1) As Double
        For i As Integer = 1 To toe.Count - 1
            cum(i) = cum(i - 1) + Dist2d(toe(i - 1), toe(i))
        Next

        Dim keyed As New List(Of Tuple(Of Double, Point3d))()
        For Each p As Point3d In adds
            Dim qx As Double, qy As Double, key As Double
            NearestOnToe(toe, p.X, p.Y, qx, qy, key)
            keyed.Add(Tuple.Create(key, p))
        Next
        keyed.Sort(Function(a, b) a.Item1.CompareTo(b.Item1))

        Dim res As New List(Of Point3d)(toe.Count + keyed.Count)
        Dim k As Integer = 0
        For i As Integer = 0 To toe.Count - 1
            AddJoined(res, toe(i))
            If i = toe.Count - 1 Then Exit For
            Do While k < keyed.Count AndAlso keyed(k).Item1 <= cum(i + 1) + 1.0E-9
                If AddJoined(res, keyed(k).Item2) Then insCnt += 1
                k += 1
            Loop
        Next
        While k < keyed.Count
            If AddJoined(res, keyed(k).Item2) Then insCnt += 1
            k += 1
        End While
        Return res
    End Function

    ''' <summary>追加点到结果表；与上一点重合（5 mm 内）则不追加，返回是否真的追加了。</summary>
    Private Shared Function AddJoined(res As List(Of Point3d), p As Point3d) As Boolean
        If res.Count > 0 Then
            Dim q As Point3d = res(res.Count - 1)
            If Dist2d(p, q) <= TOE_JOIN_DEDUP AndAlso Math.Abs(p.Z - q.Z) <= TOE_JOIN_DEDUP Then Return False
        End If
        res.Add(p)
        Return True
    End Function

''' <summary>
    ''' 自动遍历图上的马道线/边坡线（图层 HW_试验_马道线 / HW_试验_边坡线，即 BERMOFF 产出）：
    ''' 每条线起点、终点各判一次——沿所在段线的法向去撞设计纵线，交点弧长即桩号。
    ''' 返回补插桩号表（图上没有这类线时为空）。
    ''' </summary>
    Private Function CollectFeatureStations(db As Database, verts As List(Of Point3d)) As List(Of Tuple(Of Double, Point3d))
        Dim res As New List(Of Tuple(Of Double, Point3d))()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead), BlockTableRecord)
            For Each oid As ObjectId In btr
                Dim e As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                If e Is Nothing Then Continue For
                Dim ln As String = CType(tr.GetObject(e.LayerId, OpenMode.ForRead), LayerTableRecord).Name
                If ln <> BERM_TRIAL_LAYER_BERM AndAlso ln <> BERM_TRIAL_LAYER_SLOPE Then Continue For
                Dim fp As List(Of Point3d) = EntityPts3d(tr, e)
                If fp.Count < 2 Then Continue For
                ' 起点按首段法向、终点按末段法向（每条线判定 2 次）
                AddStationOf(res, StationByNormal(fp(0), fp(1), verts), fp(0))
                AddStationOf(res, StationByNormal(fp(fp.Count - 1), fp(fp.Count - 2), verts), fp(fp.Count - 1))
            Next
        End Using
        Return res
    End Function

    ''' <summary>桩号去重后入表（1 mm 内算同一个），同时记住产生该桩号的端点。</summary>
    Private Shared Sub AddStationOf(res As List(Of Tuple(Of Double, Point3d)), st As Double, ep As Point3d)
        If Double.IsNaN(st) Then Return
        For Each x As Tuple(Of Double, Point3d) In res
            If Math.Abs(x.Item1 - st) <= 1.0E-3 Then Return
        Next
        res.Add(Tuple.Create(st, ep))
    End Sub

    ''' <summary>
    ''' 核对补插桩号是否真的进了断面：逐条打印该桩号的射线类型、坡口点距源端点的距离。
    ''' 距离很小（厘米级）= 已进坡口线，只是端点与坡口点本身不重合；距离大 = 桩号/法向对不上。
    ''' </summary>
    Private Sub ReportExtraStations(ed As Editor, feats As List(Of Tuple(Of Double, Point3d)))
        If feats Is Nothing OrElse feats.Count = 0 Then Return
        ed.WriteMessage(vbLf & prefix_name & "补插桩号核查（桩号 / 射线类型 / 坡口点距源端点）：")
        For Each t As Tuple(Of Double, Point3d) In feats
            Dim ray As SlopeRay = Nothing
            For Each r As SlopeRay In _raysDt
                If Math.Abs(r.Station - t.Item1) <= 1.0E-6 Then ray = r : Exit For
            Next
            If ray Is Nothing Then
                ed.WriteMessage(vbLf & "    " & J(t.Item1) & "  未落成射线")
                Continue For
            End If
            Dim pts As List(Of Point3d) = ToePtsOf(ray)
            If pts Is Nothing OrElse pts.Count = 0 Then
                ed.WriteMessage(vbLf & "    " & J(t.Item1) & "  " & ray.Kind & "  无坡口点")
                Continue For
            End If
            Dim d As Double = Double.MaxValue
            For Each p As Point3d In pts
                d = Math.Min(d, Math.Sqrt((p.X - t.Item2.X) ^ 2 + (p.Y - t.Item2.Y) ^ 2 + (p.Z - t.Item2.Z) ^ 2))
            Next
            ed.WriteMessage(vbLf & "    " & J(t.Item1) & "  " & ray.Kind & "  距端点 " & d.ToString("F3") & " m")
        Next
    End Sub

    ''' <summary>从 p 沿 p→q 的法向撞设计纵线，返回交点桩号（取离 p 最近的交点）；无交点返回 NaN。</summary>
    Private Shared Function StationByNormal(p As Point3d, q As Point3d, verts As List(Of Point3d)) As Double
        Dim dx As Double = q.X - p.X, dy As Double = q.Y - p.Y
        Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
        If len < 1.0E-9 Then Return Double.NaN
        Dim nx As Double = dy / len, ny As Double = -dx / len
        Dim best As Double = Double.NaN, bestD As Double = Double.MaxValue, acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim ex As Double = b.X - a.X, ey As Double = b.Y - a.Y
            Dim segLen As Double = Math.Sqrt(ex * ex + ey * ey)
            If segLen <= 1.0E-9 Then Continue For
            Dim den As Double = nx * ey - ny * ex
            If Math.Abs(den) > 1.0E-12 Then
                Dim wx As Double = a.X - p.X, wy As Double = a.Y - p.Y
                Dim t As Double = (wx * ey - wy * ex) / den
                Dim u As Double = (wx * ny - wy * nx) / den
                If u >= -1.0E-9 AndAlso u <= 1.0 + 1.0E-9 AndAlso Math.Abs(t) < bestD Then
                    bestD = Math.Abs(t)
                    best = acc + segLen * Math.Max(0.0, Math.Min(1.0, u))
                End If
            End If
            acc += segLen
        Next
        Return best
    End Function

    ''' <summary>
    ''' 把补插桩号先落成法向射线（在 0.5 m 桩号之前）：跳过与 0.5 m 档重合（1 mm 内）以及与已有射线重合的桩号。
    ''' 射线方向取该桩号所在设计段的外法向（左侧放坡取反），与 BuildRaysDt 同口径。
    ''' </summary>
    Private Sub AddExtraStationRays(verts As List(Of Point3d), extra As List(Of Double))
        If extra Is Nothing OrElse extra.Count = 0 Then Return
        Dim blockSt As New List(Of Double)()
        Dim added As Integer = 0, skip As Integer = 0
        For Each st As Double In extra
            If Double.IsNaN(st) Then Continue For
            Dim grid As Double = Math.Round(st / RayStep) * RayStep
            If Math.Abs(st - grid) <= 1.0E-3 Then skip += 1 : Continue For
            Dim rx As Double, ry As Double, rz As Double
            DesignLineXyZAt(st, rx, ry, rz)
            Dim nx As Double, ny As Double
            If Not NormalAtStation(verts, st, nx, ny) Then skip += 1 : Continue For
            AddNormalRay(_raysDt, blockSt, st, rx, ry, rz, nx, ny, False)
            blockSt.Add(st) : added += 1
        Next
        Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
        ed.WriteMessage(vbLf & prefix_name & "马道/边坡补插桩号：" & added & " 个" &
                        If(skip > 0, "（" & skip & " 个与 0.5 m 桩号重合已跳过）", ""))
    End Sub

    ''' <summary>桩号所在设计段的放坡侧法向（与 BuildRaysDt 同口径：SegNormal 为右法向，左侧放坡取反）。</summary>
    Private Function NormalAtStation(verts As List(Of Point3d), st As Double, ByRef nx As Double, ByRef ny As Double) As Boolean
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= 1.0E-9 Then Continue For
            If st <= acc + len + 1.0E-9 Then
                Dim n As Vector2d = SegNormal(a.X, a.Y, b.X, b.Y)
                If _sideLeft Then n = New Vector2d(-n.X, -n.Y)
                nx = n.X : ny = n.Y
                Return True
            End If
            acc += len
        Next
        Return False
    End Function

End Class
