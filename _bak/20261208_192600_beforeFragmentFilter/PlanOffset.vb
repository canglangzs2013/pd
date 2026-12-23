Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports Clipper2Lib

''' <summary>
''' 命令：wfpplan   放坡平面图（偏距法）；
'''       wfpplanelev 放坡立面图（按节点 Z 展开）；
'''       wfpplan3d   边坡三维预览（按节点 Z 画三维线框）。
''' 与原命令的关系：wfpsw2 / wfpsw3 / wfp3d 一行未改。
''' wfpplan 流程：
'''   ① 边坡线 / 马道线：设计纵线按放坡参数做纯 XY 偏距（TopO / BermO 的水平距离）。
'''      挖方与填方参数不同，故按边坡段取参数——零点已把纵线切成挖段/填段，
'''      挖段用 Cut 表、填段用 Fill 表，每段只在自身桩号区间内偏移。
'''      外推交给 Clipper2；角部连接类型随「凸点连接方式」定（圆角=Round / 斜角=Miter），
'''      不再单独询问，端点固定 EndType.Butt。
'''      每条线按「级次 + 种类」独立成层（如 HW_放坡_平面_2级边坡），层内颜色只分挖(6)/填(4)。
'''   ② 坡口线：走一遍既有断面算法，按 DrawPlan 第 7 步同源口径逐段连射线终点；
'''      凸点按参数里的「圆角/斜角」走扇形射线或锥角射线（ConvexMiter），凹点沿用截断射线双终点。
'''      坡口点自带高程：取射线终点 Ez（零点射线取该桩号设计高程）。
'''   ③ 裁剪：以「坡口线 + 设计纵线」围成的闭合环为裁剪框，把各级偏距线裁到环内，
'''      只保留坡口线与设计纵线之间的那一段（开放路径裁剪走 ClipperD.AddOpenSubject）。
'''      裁剪只按 XY 求交（视同一平面），截出的新点按原线 Z 的沿线变化规律线性插值补 Z。
'''   ④ 高程：马道线/边坡线逐点投影回设计纵线取设计高程 z0，再按级次减/加 Σh；
'''      转角区（节点两段所夹锥内、离节点不超过本级转角长度）的点统一取节点桩号，
'''      转角断面高程因此为定值——圆角弧上各点垂足桩号会在 45° 处来回跳、斜角尖点会被
'''      前一段拉偏一个偏距，都不能直接拿来查高程。
'''   ⑤ 落图：所有线写成三维多段线（Polyline3d，每个节点带自己的 Z），
'''      线本身就是数据源；dt_plan_node 只是同一批点导出的表，供立面图 / 三维预览 / 算量 / 剖面复用。
''' Clipper 对开放路径外推返回"外侧链 + 端头 + 内侧链 + 端头"的闭合环，
''' 故按带符号垂距只切出放坡侧那一条链。
''' </summary>
Partial Public Class Command_SweepSlope

    ' ===== 平面图（wfpplan）图层 =====
    Private Const PLAN_LAYER_TOP As String = "HW_放坡_平面_坡顶"
    Private Const PLAN_LAYER_TOE As String = "HW_放坡_平面_坡口"
    Private Const PLAN_LAYER_PREFIX As String = "HW_放坡_平面_"
    Private Const PLAN_ARC_TOL As Double = 0.02      ' 圆弧折线化容差(m)
    Private Const PLAN_PRECISION As Integer = 4      ' 量化小数位(0.1mm)
    Private Const PLAN_MITER_LIMIT As Double = 2.0
    Private Const PLAN_ELEV_GAP As Double = 500.0    ' 立面图放在平面图下方的偏移距离(m)
    Private Const PLAN_PROFILE_STEP As Double = 20.0  ' 三维窗口探针剖面的取样步长(m)
    Private Const PLAN_ARC_MIN_DEG As Double = 2.0   ' 转角弧识别：单节点转向角下限(°)
    Private Const PLAN_ARC_MAX_DEG As Double = 60.0  ' 转角弧识别：单节点转向角上限(°)
    Private Const PLAN_ARC_SUM_DEG As Double = 20.0  ' 转角弧识别：整条弧累计转向角下限(°)
    Private Const PLAN_ORD_TOE As Integer = 999      ' 节点表行序：坡口线（排在各组偏距线之后）

    ' ===== 三维线的标记（XData）：图纸上的线是唯一数据源，靠它把线读回来分组配对 =====
    Private Const PLAN_XDATA_APP As String = "HW_WFPPLAN"
    Private Const PLAN_KIND_DESIGN As Integer = 0    ' 设计纵线
    Private Const PLAN_KIND_SLOPE As Integer = 1     ' 边坡线
    Private Const PLAN_KIND_BERME As Integer = 2     ' 马道线
    Private Const PLAN_KIND_TOE As Integer = 3       ' 坡口线

    ' ===== 平面数据表（wfpplan 落图时写；诊断导出与断面归属查 dt_slope_group）=====
    Friend Shared _planNodesDt As System.Data.DataTable
    ''' <summary>dt_slope_group：wfpplan 阶段算出的权威边坡段表（编号/名称/挖填/起止桩号/级数）。</summary>
    Friend Shared _planGroupDt As System.Data.DataTable

    ''' <summary>wfpplan：偏距法画多级边坡线/马道线（挖填各用各的参数），用坡口线裁剪，并出坡口线。</summary>
    <CommandMethod("wfpplan")>
    Public Sub DrawPlanOffset()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "放坡平面图（偏距法 + 坡口线裁剪）wfpplan")

        ' 1. 设计纵线
        Dim lineId As ObjectId
        If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return
        Dim pl As Polyline = ReadPolyline(db, lineId)
        If pl Is Nothing OrElse pl.NumberOfVertices < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
            Return
        End If
        Dim verts As New List(Of Point3d)()
        Dim path As New PathD()
        Dim pathIdx As New List(Of Integer)()
        For i As Integer = 0 To pl.NumberOfVertices - 1
            Dim p As Point3d = pl.GetPoint3dAt(i)
            verts.Add(p)
            If path.Count = 0 OrElse Math.Abs(path(path.Count - 1).x - p.X) > 1E-6 OrElse
               Math.Abs(path(path.Count - 1).y - p.Y) > 1E-6 Then
                path.Add(New PointD(p.X, p.Y))
                pathIdx.Add(i)
            End If
        Next
        If verts.Count < 2 OrElse path.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "纵线有效节点不足 2 个，命令退出。")
            Return
        End If

        ' 2. 节点设计高程
        Dim nodeZ(verts.Count - 1) As Double
        Dim zErr As String = ""
        If Not Command_HwSlope.TryReadNodeZ(db, lineId, verts.Count, nodeZ, zErr) Then
            System.Windows.Forms.MessageBox.Show(
                zErr & vbCrLf & vbCrLf & "请先运行命令 " & Command_HwSlope.XDATA_APP &
                " 设置该纵线各节点的设计高程，再运行本命令。",
                "放坡平面图 - 设计纵线无效", System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Warning)
            Return
        End If

        ' 桩号轴（沿平面纵线的累计距离，与 _groups / 射线 Station 同基准）
        Dim axis As Double() = StationAxis(verts)
        ' 设计纵线的三维口径：path 的每个节点配上它自己的设计高程（重复平面点已并掉）
        Dim axisZ As New List(Of Double)()
        For Each k As Integer In pathIdx
            axisZ.Add(nodeZ(k))
        Next

        ' 3. 放坡方向（相对纵线前进方向）
        Dim rightSide As Boolean = PromptHelper.GetBinaryChoice(ed, "放坡方向（相对设计纵线前进方向）", "右侧", "左侧")
        _sideLeft = Not rightSide
        ed.WriteMessage(vbLf & prefix_name & "放坡方向：" & If(rightSide, "右侧", "左侧") & "。")

        ' 4. 放坡参数（挖、填两张表各有一套）
        Dim par As SlopeParams = Nothing
        Dim designNodes As New List(Of DesignNode)()
        For i As Integer = 0 To verts.Count - 1
            designNodes.Add(New DesignNode(verts(i).X, verts(i).Y, nodeZ(i)))
        Next
        Using f As New Form_SlopeParams(db, designNodes, lineId)
            Dim dr As System.Windows.Forms.DialogResult
            Try
                dr = Application.ShowModalDialog(f)
            Catch
                dr = f.ShowDialog()
            End Try
            If dr <> System.Windows.Forms.DialogResult.OK OrElse f.ResultParams Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "已取消，未进行偏移。")
                Return
            End If
            par = f.ResultParams
        End Using
        _par = par
        If Not par.DoCut AndAlso Not par.DoFill Then
            ed.WriteMessage(vbLf & prefix_name & "参数里挖方、填方都未启用，命令退出。")
            Return
        End If

        ' 5. 角部连接类型随「凸点连接方式」定：圆角=Round，斜角=Miter（不再单独询问）
        Dim joinType As JoinType = If(par.ConvexMiter, JoinType.Miter, JoinType.Round)
        Dim joinName As String = If(par.ConvexMiter, "Miter 斜角", "Round 圆角")

        ' 6. 断面计算（既有算法，取坡口点坐标，同时把纵线切成挖段/填段）
        Dim secs As List(Of SlopeSection) = PlanSections(ed, db, verts, nodeZ)
        If secs Is Nothing Then Return
        If secs.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "有效断面不足，坡口线不绘、偏距线不裁。")
        End If

        ' 7. 落图
        Dim sideSign As Integer = If(rightSide, -1, 1)     ' 沿前进方向左侧为正
        Dim segCnt As Integer = 0, toeCnt As Integer = 0, trimCnt As Integer = 0
        Dim drawn As Integer = 0
        _planNodesDt = NewPlanNodeTable()
        _planGroupDt = NewPlanGroupTable()
        Dim lineNo As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            XDataHelper.EnsureRegApp(db, tr, PLAN_XDATA_APP)
            Dim idTop As ObjectId = TextHelper.EnsureLayer(db, tr, PLAN_LAYER_TOP, 2)
            Dim idToe As ObjectId = TextHelper.EnsureLayer(db, tr, PLAN_LAYER_TOE, CUT_ACI)

            Dim topPts As List(Of Point2d) = PathToPts(path)
            Dim topSta(topPts.Count - 1) As Double
            For i As Integer = 0 To topPts.Count - 1
                topSta(i) = PathLenAt(path, topPts(i).x, topPts(i).y)
            Next
            ' 设计线的 Z 就是它自己的节点高程，与平面点一一对应
            Dim topZ As Double() = axisZ.ToArray()
            AddPlanPolyline(tr, btr, idTop, topPts, 2, topZ, 0.0,
                            New Integer() {0, 0, 0, PLAN_KIND_DESIGN, 0, lineNo + 1})
            lineNo += 1
            AddPlanNodes("Design", 0, False, lineNo, topPts, topZ, topSta, 0, 0)

            Dim zeroTouch As New List(Of Tuple(Of Double, Point2d))()
            For Each r As SlopeRay In _raysDt
                If r.StationKind = SK_ZERO Then zeroTouch.Add(Tuple.Create(r.Station, New Point2d(r.Ex, r.Ey)))
            Next

            For Each g As SlopeGroup In _groups
                ' 挖填性质一律取边坡段自身（dt_slope_group）——决定参数表、偏距与 Z 的升降方向
                Dim isCut As Boolean = Not g.IsFill
                If isCut AndAlso Not par.DoCut Then Continue For
                If Not isCut AndAlso Not par.DoFill Then Continue For
                Dim basePath As PathD = SubPathByStation(path, g.StartStation, g.EndStation)
                If basePath.Count < 2 Then Continue For
                segCnt += 1

                ' 本边坡标识：挖方 W+编号、填方 T+编号（图层名用；三维分组由线的标记重建）
                Dim gCode As String = If(g.IsFill, "T", "W") & g.TypeNo
                _planGroupDt.Rows.Add(g.No, gCode, If(isCut, "挖方", "填方"),
                                      g.StartStation, g.EndStation, par.CountOf(isCut))

                ' 裁剪框：设计纵线段正向 + 坡口线反向
                Dim toeSta As List(Of Double) = Nothing
                Dim toeNodes As List(Of Point3d) = ToeNodesOf(g, zeroTouch, axis, nodeZ, toeSta)
                Dim toePts As List(Of Point2d) = ToPts2d(toeNodes)
                Dim ring As PathD = BuildClipRing(basePath, toePts)
                If ring IsNot Nothing Then trimCnt += 1

                Dim lvTab As List(Of SlopeLevel) = par.LevelsOf(isCut)
                If lvTab.Count = 0 Then
                    ed.WriteMessage(vbLf & prefix_name & "边坡 " & gCode & " 的" &
                                    If(isCut, "挖方", "填方") & "参数表为空，按缺省坡高回退，请核对参数。")
                End If

                ed.WriteMessage(vbLf & prefix_name & "边坡 " & gCode & If(isCut, "（挖方）", "（填方）") &
                                " 桩号 " & g.StartStation.ToString("F1") & "~" & g.EndStation.ToString("F1") &
                                "，采用" & If(isCut, "挖方", "填方") & "参数：" & SideParamText(par, isCut) &
                                "，坡顶偏距 " & par.TopO(isCut, par.CountOf(isCut), 1.0).ToString("F2") & "m。")

                Dim lastOffset As Double = 0.0
                For j As Integer = 1 To par.CountOf(isCut)
                    Dim drop As Double = SlopeDrop(par, isCut, j)   ' 第 j 级坡顶相对设计高程的高差 Σh

                    Dim rTop As Double = par.TopO(isCut, j, 1.0)
                    If Math.Abs(rTop - lastOffset) > 1E-6 Then
                        Dim layerId As ObjectId = LevelLayer(db, tr, gCode, "边坡", j)
                        drawn += DrawOffsetRuns(tr, btr, layerId, basePath, rTop, sideSign, joinType,
                                                ring, isCut, drop, path, axisZ, "Slope", j, 2 * j - 1, g.No, lineNo)
                        lastOffset = rTop
                    End If

                    Dim rBerme As Double = par.BermO(isCut, j, 1.0)   ' 含末级马道；宽度为 0 时不画
                    If rBerme > 1E-6 Then
                        Dim layerId As ObjectId = LevelLayer(db, tr, gCode, "马道", j)
                        drawn += DrawOffsetRuns(tr, btr, layerId, basePath, rBerme, sideSign, joinType,
                                                ring, isCut, drop, path, axisZ, "Berme", j, 2 * j, g.No, lineNo)
                        lastOffset = rBerme
                    End If
                Next

                If toeNodes.Count >= 2 Then
                    lineNo += 1
                    AddPlanPolyline(tr, btr, idToe, toePts, If(g.IsFill, FILL_ACI, CUT_ACI),
                                    ToZs3d(toeNodes), GLOBAL_WIDTH,
                                    New Integer() {g.No, PLAN_ORD_TOE, 0, PLAN_KIND_TOE, If(g.IsFill, 1, 0), lineNo})
                    AddPlanNodes("Toe", 0, g.IsFill, lineNo, toePts, ToZs3d(toeNodes), toeSta.ToArray(), g.No, PLAN_ORD_TOE)
                    toeCnt += 1
                Else
                    ed.WriteMessage(vbLf & prefix_name & "边坡 " & gCode & " 坡口点不足 2 个（" &
                                    toeNodes.Count & "），三维里该段没有坡口线可成面。")
                End If
            Next
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "平面图完成：边坡段 " & segCnt & "，JoinType=" & joinName &
                        "，EndType=Butt；偏距线 " & drawn & " 段（已按坡口线裁剪，裁剪框 " & trimCnt &
                        " 个），坡口线 " & toeCnt & " 条（凸点连接方式：" & joinName & "）。")
        ed.WriteMessage(vbLf & prefix_name & "节点表 dt_plan_node：" & _planNodesDt.Rows.Count &
                        " 个节点（带 Z，可供立面图 / 三维预览 / 算量 / 剖面用）。")
        Try
            Dim xp As String = ExportPlanXlsx(db)
            If xp <> "" Then
                ed.WriteMessage(vbLf & prefix_name & "三维诊断已导出：" & xp)
            Else
                ed.WriteMessage(vbLf & prefix_name & "三维诊断导出失败（文件可能被占用）。")
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "三维诊断导出出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>
    ''' wfpplanelev：立面图。数据源是图上的三维线，一条线一笔，横向桩号取线自身节点桩号，
    ''' 纵向 = 高程；图置于平面图下方 PLAN_ELEV_GAP 处，垂直方向可按倍数放大（默认 1:1）。
    ''' </summary>
    <CommandMethod("wfpplanelev")>
    Public Sub DrawPlanElevation()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        Dim design As New List(Of Double())()
        Dim lines As List(Of PlanLine) = ReadPlanLines(design)
        If design.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "图里没有 wfpplan 画的三维线，请先运行 wfpplan。")
            Return
        End If

        Dim zScale As Double = PromptHelper.GetDouble(ed, "立面图垂直放大倍数", 1.0)
        If Double.IsNaN(zScale) OrElse zScale <= 0.0 Then Return

        ' 包络：桩号上限、高程下限、平面基点
        Dim maxSta As Double = 0.0, minZ As Double = Double.MaxValue
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
        For Each ln As PlanLine In lines
            Dim sta As Double() = LineStationsOf(ln, design)
            For k As Integer = 0 To ln.Pts.Count - 1
                maxSta = Math.Max(maxSta, sta(k))
                minZ = Math.Min(minZ, ln.Pts(k).Z)
                minX = Math.Min(minX, ln.Pts(k).X)
                minY = Math.Min(minY, ln.Pts(k).Y)
            Next
        Next

        Dim baseY As Double = minY - PLAN_ELEV_GAP
        Dim cnt As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            For Each ln As PlanLine In ElevationLinesOf(lines)
                Dim aci As Integer = If(ln.KindCode = PLAN_KIND_DESIGN, 2, If(ln.IsFill, FILL_ACI, CUT_ACI))
                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr,
                    PLAN_LAYER_PREFIX & "立面_" & ln.GroupNo & "_" & PlanKindName(ln.KindCode) & ln.Level, CUT_ACI)
                Dim pts As New List(Of Point2d)()
                Dim sta As Double() = LineStationsOf(ln, design)
                For k As Integer = 0 To ln.Pts.Count - 1
                    pts.Add(New Point2d(minX + sta(k), baseY + (ln.Pts(k).Z - minZ) * zScale))
                Next
                AddPlanPolyline(tr, btr, layerId, pts, aci)
                cnt += 1
            Next
            tr.Commit()
        End Using
        ed.WriteMessage(vbLf & prefix_name & "立面图完成：" & cnt & " 条线，桩号 0~" &
                        maxSta.ToString("F1") & "，垂直倍数 " & zScale.ToString("F2") & "。")
    End Sub

    ''' <summary>立面图的叠放顺序：设计 → 各段各级坡顶 → 马道 → 坡口，同组同序的按线号。</summary>
    Private Shared Function ElevationLinesOf(lines As List(Of PlanLine)) As List(Of PlanLine)
        Dim out As New List(Of PlanLine)(lines)
        out.Sort(Function(a, b)
                     Dim c As Integer = a.GroupNo.CompareTo(b.GroupNo)
                     If c <> 0 Then Return c
                     c = a.KindCode.CompareTo(b.KindCode)
                     If c <> 0 Then Return c
                     c = a.Level.CompareTo(b.Level)
                     If c <> 0 Then Return c
                     Return a.LineNo.CompareTo(b.LineNo)
                 End Function)
        Return out
    End Function

    ''' <summary>线的各节点在设计纵线上的投影桩号——只作立面图横轴与段范围标注，不参与 Z 与成面。</summary>
    Private Shared Function LineStationsOf(ln As PlanLine, design As List(Of Double())) As Double()
        Dim s(ln.Pts.Count - 1) As Double
        For k As Integer = 0 To ln.Pts.Count - 1
            s(k) = StationOnPlanDesign(design, ln.Pts(k).X, ln.Pts(k).Y)
        Next
        Return s
    End Function

    ''' <summary>线类型的中文名（图层名与提示用）。</summary>
    Private Shared Function PlanKindName(kindCode As Integer) As String
        Select Case kindCode
            Case PLAN_KIND_DESIGN : Return "设计"
            Case PLAN_KIND_SLOPE : Return "坡顶"
            Case PLAN_KIND_BERME : Return "马道"
            Case Else : Return "坡口"
        End Select
    End Function

    ''' <summary>
    ''' wfpplan3d：边坡三维预览（偏距法结果）——用 dt_plan_node 的行序节点成带构面，
    ''' 打开与 wfp3d/wfp3d2 同一个可旋转三维窗口 SlopePreview3DWindow。
    ''' 与它们唯一的不同在数据来源：这里按「设计线 → 各级边坡线 → 各级马道线 → 坡口线」的行序
    ''' 沿桩号配对成带，不再按断面节点序号配对。
    ''' 需先在同一进程内跑过 wfpplan。
    ''' </summary>
    <CommandMethod("wfpplan3d")>
    Public Sub DrawPlanModel3d()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        Try
            ed.WriteMessage(vbLf & app_name & "三维预览边坡（偏距法）wfpplan3d")
            Dim data As Preview3DData = BuildPlanPreviewData()
            If data Is Nothing OrElse data.Lines.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "图里没有 wfpplan 画的三维线，请先运行 wfpplan。")
                Return
            End If
            ed.WriteMessage(vbLf & prefix_name & "偏距法曲面三角 " & data.Tris.Count & "，结构线 " &
                            data.Lines.Count & " 段，剖面 " & data.Profiles.Count & "，边坡段 " & data.Groups.Count &
                            "；中心 " & data.Center(0).ToString("F2") & "," & data.Center(1).ToString("F2") & "," &
                            data.Center(2).ToString("F2") & "；半径 " & data.Radius.ToString("F2") & "；主轴 " &
                            data.MainAngleDeg.ToString("F1") & "°。")
            For Each pg As Preview3DGroup In data.Groups
                Dim tc As Integer = 0
                For Each t As Preview3DTri In data.Tris
                    If t.GroupNo = pg.No Then tc += 1
                Next
                ed.WriteMessage(vbLf & prefix_name & "  " & pg.Label & If(pg.IsFill, "（填方）", "（挖方）") &
                                " 三角 " & tc & "，行序 " & PlanOrdSummary(pg.No) & "。")
            Next
            Dim f As New SlopePreview3DWindow(data)
            Try
                Dim owner As IntPtr = Application.MainWindow.Handle
                If owner <> IntPtr.Zero Then
                    Dim helper As New System.Windows.Interop.WindowInteropHelper(f)
                    helper.Owner = owner
                End If
            Catch
            End Try
            f.ShowDialog()
            ed.WriteMessage(vbLf & prefix_name & "三维预览已关闭。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "三维预览出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>
    ''' 图纸上的一条三维线（唯一数据源）：分组、行序、类型，加上原始节点，一点不改。
    ''' 不再存桩号——赋 Z 与成面都只看几何。
    ''' </summary>
    Private Class PlanLine
        Public GroupNo As Integer
        Public Ord As Integer
        Public Level As Integer
        Public KindCode As Integer
        Public IsFill As Boolean
        Public LineNo As Integer
        Public Pts As New List(Of Point3d)()
    End Class

    ''' <summary>
    ''' wfpplan3d：只读图上三维线——约束 Delaunay 成面（要素线当 breakline），再出结构线与探针剖面。
    ''' 三角顶点全是线上原始节点，不插值、不改线；桩号只用于剖面显示与段范围标注。
    ''' </summary>
    Private Function BuildPlanPreviewData() As Preview3DData
        Dim d As New Preview3DData()
        Dim design As New List(Of Double())()
        Dim lines As List(Of PlanLine) = ReadPlanLines(design)
        If design.Count < 2 Then Return d

        d.Groups.AddRange(PlanGroupsOf(lines, design))
        If d.Groups.Count = 0 Then Return d
        AddDesignAxisLines(d, design, d.Groups(0).No)
        For Each ln As PlanLine In lines
            AddPlanPreviewLines(d, ln, ln.GroupNo)
        Next

        ' 曲面：逐带四边形（特征线之间拉直纹面），不用平面剖分
        Dim t0 As DateTime = DateTime.Now
        BuildPlanQuads(lines, design, d)
        d.BuildLog = "曲面 " & CInt((DateTime.Now - t0).TotalMilliseconds) & "ms | " & d.Check.Summary

        ' 探针剖面：每段沿设计纵线按固定步长切平面取一列点，只给三维窗口悬停读数用
        For Each g As Preview3DGroup In d.Groups
            Dim s As Double = g.StartStation
            While s <= g.EndStation + 1.0E-6
                AddPlanProfileAt(d, g, lines, design, s)
                s += PLAN_PROFILE_STEP
            End While
        Next
        d.SectionCount = d.Profiles.Count

        ' 包围信息（窗口归一化用）：直接从线上节点算
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue, minZ As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue, maxZ As Double = Double.MinValue
        For Each ln As PlanLine In lines
            For Each p As Point3d In ln.Pts
                minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
                minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
                minZ = Math.Min(minZ, p.Z) : maxZ = Math.Max(maxZ, p.Z)
            Next
        Next
        If minX > maxX Then Return d
        d.Center = New Double() {(minX + maxX) / 2.0, (minY + maxY) / 2.0, (minZ + maxZ) / 2.0}
        d.Radius = Math.Sqrt((maxX - minX) ^ 2 + (maxY - minY) ^ 2 + (maxZ - minZ) ^ 2) / 2.0
        If d.Radius <= Eps Then d.Radius = 1.0
        d.MainAngleDeg = Math.Atan2(design(design.Count - 1)(2) - design(0)(2),
                                    design(design.Count - 1)(1) - design(0)(1)) * 180.0 / Math.PI
        Return d
    End Function

    ''' <summary>
    ''' 从图纸读回 wfpplan 画的三维线（带 XData 标记）。不用 design 时只取线本身；
    ''' design 是设计纵线的 {桩号,X,Y,Z}，只给立面图横轴、段范围标注、剖面取样当标尺用。
    ''' </summary>
    Private Shared Function ReadPlanLines(ByRef design As List(Of Double())) As List(Of PlanLine)
        Dim out As New List(Of PlanLine)()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return out
        Using tr As Transaction = doc.Database.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim p3 As Polyline3d = TryCast(tr.GetObject(id, OpenMode.ForRead), Polyline3d)
                If p3 Is Nothing Then Continue For
                Dim tag As Integer() = ReadPlanTag(p3)
                If tag Is Nothing Then Continue For
                Dim ln As New PlanLine()
                ln.GroupNo = tag(0) : ln.Ord = tag(1) : ln.Level = tag(2)
                ln.KindCode = tag(3) : ln.IsFill = (tag(4) <> 0) : ln.LineNo = tag(5)
                For Each vid As ObjectId In p3
                    ln.Pts.Add(CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
                Next
                If ln.Pts.Count >= 2 Then out.Add(ln)
            Next
            tr.Commit()
        End Using
        If out.Count = 0 Then Return out

        ' 设计纵线：桩号 = 沿自身累计长度（仅作显示标尺）
        design = New List(Of Double())()
        For Each ln As PlanLine In out
            If ln.KindCode <> PLAN_KIND_DESIGN Then Continue For
            For i As Integer = 0 To ln.Pts.Count - 1
                Dim p As Point3d = ln.Pts(i)
                Dim s As Double = 0.0
                If design.Count > 0 Then
                    Dim q As Double() = design(design.Count - 1)
                    s = q(0) + Math.Sqrt((p.X - q(1)) ^ 2 + (p.Y - q(2)) ^ 2)
                End If
                design.Add(New Double() {s, p.X, p.Y, p.Z})
            Next
        Next
        Return out
    End Function

    ''' <summary>由线的分组号与挖填标记重建边坡段表；桩号范围取本段各节点投影在设计纵线上的最小/最大值（仅显示）。</summary>
    Private Shared Function PlanGroupsOf(lines As List(Of PlanLine), design As List(Of Double())) As List(Of Preview3DGroup)
        Dim out As New List(Of Preview3DGroup)()
        Dim idx As New Dictionary(Of Integer, Preview3DGroup)()
        Dim lo As New Dictionary(Of Integer, Double)(), hi As New Dictionary(Of Integer, Double)()
        For Each ln As PlanLine In lines
            If ln.KindCode = PLAN_KIND_DESIGN OrElse ln.Pts.Count = 0 Then Continue For
            Dim pg As Preview3DGroup
            If Not idx.ContainsKey(ln.GroupNo) Then
                pg = New Preview3DGroup()
                pg.No = ln.GroupNo
                pg.TypeNo = ln.GroupNo
                pg.IsFill = ln.IsFill
                pg.Name = If(ln.IsFill, "T", "W") & ln.GroupNo
                idx.Add(ln.GroupNo, pg)
                out.Add(pg)
            Else
                pg = idx(ln.GroupNo)
            End If
            For Each p As Point3d In ln.Pts
                Dim s As Double = StationOnPlanDesign(design, p.X, p.Y)
                If lo.ContainsKey(ln.GroupNo) Then
                    lo(ln.GroupNo) = Math.Min(lo(ln.GroupNo), s)
                    hi(ln.GroupNo) = Math.Max(hi(ln.GroupNo), s)
                Else
                    lo.Add(ln.GroupNo, s) : hi.Add(ln.GroupNo, s)
                End If
            Next
        Next
        For Each pg As Preview3DGroup In out
            ' 段界优先取 wfpplan 的 dt_slope_group（权威值），没有表才用投影极值凑
            Dim fromTable As Boolean = False
            If _planGroupDt IsNot Nothing Then
                For Each r As System.Data.DataRow In _planGroupDt.Rows
                    If CInt(r("编号")) = pg.No Then
                        pg.StartStation = CDbl(r("起桩号"))
                        pg.EndStation = CDbl(r("止桩号"))
                        pg.IsFill = (CStr(r("类型")) = "填方")
                        fromTable = True
                        Exit For
                    End If
                Next
            End If
            If Not fromTable Then pg.StartStation = lo(pg.No) : pg.EndStation = hi(pg.No)
        Next
        out.Sort(Function(a, b) a.No.CompareTo(b.No))
        Return out
    End Function

    ''' <summary>设计线在桩号 s 处的插值点 {s, X, Y, Z}（越界夹到端部）。</summary>
    Private Shared Function DesignPointAt(design As List(Of Double()), s As Double) As Double()
        Dim n As Integer = design.Count
        If s <= design(0)(0) Then Return New Double() {s, design(0)(1), design(0)(2), design(0)(3)}
        If s >= design(n - 1)(0) Then Return New Double() {s, design(n - 1)(1), design(n - 1)(2), design(n - 1)(3)}
        For i As Integer = 0 To n - 2
            Dim s0 As Double = design(i)(0), s1 As Double = design(i + 1)(0)
            If s1 - s0 <= 1.0E-12 Then Continue For
            If s <= s1 Then
                Dim t As Double = (s - s0) / (s1 - s0)
                Return New Double() {s,
                                     design(i)(1) + (design(i + 1)(1) - design(i)(1)) * t,
                                     design(i)(2) + (design(i + 1)(2) - design(i)(2)) * t,
                                     design(i)(3) + (design(i + 1)(3) - design(i)(3)) * t}
            End If
        Next
        Return New Double() {s, design(n - 1)(1), design(n - 1)(2), design(n - 1)(3)}
    End Function

    ''' <summary>一条线 → 结构线段（原节点直连）：设计线 / 坡口线（挖填分色）/ 坡顶与马道线。</summary>
    Private Shared Sub AddPlanPreviewLines(d As Preview3DData, ln As PlanLine, groupNo As Integer)
        If ln.Pts.Count < 2 Then Return
        Dim lineKind As Short = If(ln.KindCode = PLAN_KIND_DESIGN, Preview3DLine.KIND_DESIGN,
                                   If(ln.KindCode = PLAN_KIND_TOE,
                                      If(ln.IsFill, Preview3DLine.KIND_FILL, Preview3DLine.KIND_CUT),
                                      Preview3DLine.KIND_BREAK))
        For i As Integer = 0 To ln.Pts.Count - 2
            Dim p0 As Point3d = ln.Pts(i), p1 As Point3d = ln.Pts(i + 1)
            Dim pl As New Preview3DLine()
            pl.X0 = p0.X : pl.Y0 = p0.Y : pl.Z0 = p0.Z
            pl.X1 = p1.X : pl.Y1 = p1.Y : pl.Z1 = p1.Z
            pl.Kind = lineKind : pl.GroupNo = groupNo
            d.Lines.Add(pl)
        Next
    End Sub

    ''' <summary>设计纵线整条画成结构线（KIND_DESIGN）：三维窗口的基准视角与对线检查靠它。</summary>
    Private Shared Sub AddDesignAxisLines(d As Preview3DData, design As List(Of Double()), groupNo As Integer)
        For i As Integer = 0 To design.Count - 2
            Dim ln As New Preview3DLine()
            ln.X0 = design(i)(1) : ln.Y0 = design(i)(2) : ln.Z0 = design(i)(3)
            ln.X1 = design(i + 1)(1) : ln.Y1 = design(i + 1)(2) : ln.Z1 = design(i + 1)(3)
            ln.Kind = Preview3DLine.KIND_DESIGN : ln.GroupNo = groupNo
            d.Lines.Add(ln)
        Next
    End Sub

    ''' <summary>
    ''' 探针剖面：过设计点、法向为设计切线的竖直平面切本段各线，取到一列点。
    ''' 只服务三维窗口悬停读数，不参与成面与 Z。
    ''' </summary>
    Private Shared Sub AddPlanProfileAt(d As Preview3DData, g As Preview3DGroup, lines As List(Of PlanLine),
                                        design As List(Of Double()), sta As Double)
        Dim t As Double() = AxisTangent(design, sta)
        If t Is Nothing Then Return
        Dim nx As Double = -t(1), ny As Double = t(0)
        Dim dp As Double() = DesignPointAt(design, sta)
        Dim column As SortedDictionary(Of Integer, Double()) = CutPlanLinesByPlane(lines, g.No, dp(1), dp(2), nx, ny)
        If column.Count = 0 Then Return

        ' 法向翻到坡面所在一侧：最外点的偏距必须为正
        Dim outer As Double = 0.0
        For Each kv As KeyValuePair(Of Integer, Double()) In column
            Dim o As Double = (kv.Value(1) - dp(1)) * nx + (kv.Value(2) - dp(2)) * ny
            If Math.Abs(o) > Math.Abs(outer) Then outer = o
        Next
        If outer < 0.0 Then nx = -nx : ny = -ny

        Dim pf As New PreviewProfile()
        pf.Station = sta : pf.GroupNo = g.No : pf.IsFill = g.IsFill
        pf.X = dp(1) : pf.Y = dp(2) : pf.DesignZ = dp(3)
        pf.DirX = nx : pf.DirY = ny
        pf.Chain.Add(New Double() {0.0, dp(3)})
        For Each kv As KeyValuePair(Of Integer, Double()) In column
            pf.Chain.Add(New Double() {(kv.Value(1) - dp(1)) * nx + (kv.Value(2) - dp(2)) * ny, kv.Value(3)})
            If kv.Key = PLAN_ORD_TOE Then pf.ToeZ = kv.Value(3)
        Next
        If pf.Chain.Count >= 2 Then d.Profiles.Add(pf)
    End Sub

    ''' <summary>某段边坡的行序清单（Ord×节点数），供命令栏核对：0 设计、奇 坡顶、偶 马道、999 坡口。</summary>
    Private Shared Function PlanOrdSummary(groupNo As Integer) As String
        Dim cnt As New SortedDictionary(Of Integer, Integer)()
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            If CStr(r("Kind")) = "Design" OrElse CInt(r("GroupNo")) <> groupNo Then Continue For
            Dim o As Integer = CInt(r("Ord"))
            If Not cnt.ContainsKey(o) Then cnt.Add(o, 0)
            cnt(o) += 1
        Next
        If cnt.Count = 0 Then Return "无"
        Dim sb As New Text.StringBuilder()
        For Each kv As KeyValuePair(Of Integer, Integer) In cnt
            If sb.Length > 0 Then sb.Append("，")
            sb.Append(If(kv.Key = 0, "设计", If(kv.Key = PLAN_ORD_TOE, "坡口", kv.Key & "序")) & "×" & kv.Value)
        Next
        Return sb.ToString()
    End Function

    ' ================= 偏距线落图 =================

    ''' <summary>
    ''' 一条偏距线：外推 → 赋 Z → 按裁剪框裁 → 截出新点补 Z → 落图 + 写节点表。
    ''' 返回落图的段数。
    ''' </summary>
    Private Function DrawOffsetRuns(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                    basePath As PathD, offset As Double, sideSign As Integer, joinType As JoinType,
                                    ring As PathD,
                                    isCut As Boolean, drop As Double,
                                    path As PathD, axisZ As List(Of Double),
                                    kind As String, level As Integer, ord As Integer,
                                    groupNo As Integer, ByRef lineNo As Integer) As Integer
        Dim cnt As Integer = 0
        Dim isMiter As Boolean = (joinType = JoinType.Miter)
        For Each seg As PathD In OneSideOffset(basePath, offset, sideSign, joinType)
            Dim one As New List(Of PathD)()
            one.Add(seg)
            For Each run As PathD In ClipRuns(one, ring)
                Dim runPts As List(Of Point2d) = PathToPts(run)
                If runPts.Count < 2 Then Continue For
                Dim runZ(runPts.Count - 1) As Double
                Dim runSta(runPts.Count - 1) As Double
                ' Z 只看几何：节点投到设计纵线上取设计高程，再按挖/填加减坡深。
                ' 桩号只写进节点表（诊断核对用），不参与 Z，也不参与成面。
                Dim sgn As Double = If(isCut, 1.0, -1.0)
                For k As Integer = 0 To runPts.Count - 1
                    ' 展开长度只是记录（诊断与叠放排序用），不进 Z、不进面
                    runSta(k) = PathLenAt(path, runPts(k).x, runPts(k).y)
                    runZ(k) = AxisZAt(path, axisZ, runPts(k).x, runPts(k).y) + sgn * drop
                Next
                ' 圆角连接的转角弧：弧上各点统一取凸点（转角顶点）高程，不再逐点随投影漂。
                For Each chain As Integer() In ArcChainsOf(runPts)
                    Dim arcZ As Double = CornerArcZ(runPts, chain, path, axisZ) + sgn * drop
                    For k As Integer = chain(0) To chain(1)
                        runZ(k) = arcZ
                    Next
                Next
                AddPlanPolyline(tr, btr, layerId, runPts, If(isCut, CUT_ACI, FILL_ACI), runZ, 0.0,
                                New Integer() {groupNo, ord, level,
                                               If(kind = "Berme", PLAN_KIND_BERME, PLAN_KIND_SLOPE),
                                               If(isCut, 0, 1), lineNo + 1})
                lineNo += 1
                AddPlanNodes(kind, level, isCut, lineNo, runPts, runZ, runSta, groupNo, ord)
                cnt += 1
            Next
        Next
        Return cnt
    End Function

    ' ================= 高程（Z）计算 =================

    ''' <summary>
    ''' 找出折线上的转角弧：连续节点每次转向角在 2°~60° 且转向一致、累计 ≥15°，
    ''' 就是 Clipper 按弦高容差折线化出来的圆角弧。返回 {首节点, 末节点} 下标对，
    ''' 两个端点之外各留一个直线节点供反求转角顶点。
    ''' </summary>
    Private Shared Function ArcChainsOf(pts As List(Of Point2d)) As List(Of Integer())
        Dim out As New List(Of Integer())()
        Dim n As Integer = pts.Count
        Dim i As Integer = 1
        While i <= n - 2
            Dim d As Double = DeflectDeg(pts(i - 1), pts(i), pts(i + 1))
            If Math.Abs(d) < PLAN_ARC_MIN_DEG OrElse Math.Abs(d) > PLAN_ARC_MAX_DEG Then
                i += 1
                Continue While
            End If
            Dim first As Integer = i, last As Integer = i
            Dim sumDeg As Double = Math.Abs(d), sgn As Double = Math.Sign(d)
            i += 1
            While i <= n - 2
                d = DeflectDeg(pts(i - 1), pts(i), pts(i + 1))
                If Math.Abs(d) < PLAN_ARC_MIN_DEG OrElse Math.Abs(d) > PLAN_ARC_MAX_DEG OrElse
                   Math.Sign(d) <> sgn Then Exit While
                last = i
                sumDeg += Math.Abs(d)
                i += 1
            End While
            If last > first AndAlso sumDeg >= PLAN_ARC_SUM_DEG Then out.Add(New Integer() {first, last})
        End While
        Return out
    End Function

    ''' <summary>在 b 处的转向角（度），左转为正。</summary>
    Private Shared Function DeflectDeg(a As Point2d, b As Point2d, c As Point2d) As Double
        Dim x1 As Double = b.x - a.x, y1 As Double = b.y - a.y
        Dim x2 As Double = c.x - b.x, y2 As Double = c.y - b.y
        If Math.Abs(x1) + Math.Abs(y1) < 1.0E-12 OrElse Math.Abs(x2) + Math.Abs(y2) < 1.0E-12 Then Return 0.0
        Return Math.Atan2(x1 * y2 - y1 * x2, x1 * x2 + y1 * y2) * 180.0 / Math.PI
    End Function

    ''' <summary>
    ''' 转角弧的统一高程：弧两端直线延长求交得转角顶点，顶点投到设计纵线上取设计高程即凸点高程。
    ''' 求交退化（近平行）时退取弧中点。
    ''' </summary>
    Private Shared Function CornerArcZ(pts As List(Of Point2d), chain As Integer(),
        path As PathD, axisZ As List(Of Double)) As Double
        Dim a0 As Point2d = pts(chain(0) - 1), a1 As Point2d = pts(chain(0))
        Dim b0 As Point2d = pts(chain(1)), b1 As Point2d = pts(chain(1) + 1)
        Dim apex As Double() = LineCross(a0, a1, b0, b1)
        If apex Is Nothing Then
            Dim mid As Point2d = pts((chain(0) + chain(1)) \ 2)
            Return AxisZAt(path, axisZ, mid.x, mid.y)
        End If
        Return AxisZAt(path, axisZ, apex(0), apex(1))
    End Function

    ''' <summary>两条无限直线求交，返回 {x, y}；平行返回 Nothing。</summary>
    Private Shared Function LineCross(a0 As Point2d, a1 As Point2d, b0 As Point2d, b1 As Point2d) As Double()
        Dim x1 As Double = a1.x - a0.x, y1 As Double = a1.y - a0.y
        Dim x2 As Double = b1.x - b0.x, y2 As Double = b1.y - b0.y
        Dim den As Double = x1 * y2 - y1 * x2
        If Math.Abs(den) < 1.0E-9 Then Return Nothing
        Dim t As Double = ((b0.x - a0.x) * y2 - (b0.y - a0.y) * x2) / den
        Return New Double() {a0.x + x1 * t, a0.y + y1 * t}
    End Function

    ''' <summary>桩号轴：沿平面纵线各节点的累计水平距离（与 path 弧长同基准）。</summary>
    Private Shared Function StationAxis(verts As List(Of Point3d)) As Double()
        Dim n As Integer = verts.Count
        Dim axis(n - 1) As Double
        axis(0) = 0.0
        For i As Integer = 1 To n - 1
            axis(i) = axis(i - 1) + Math.Sqrt((verts(i).X - verts(i - 1).X) ^ 2 + (verts(i).Y - verts(i - 1).Y) ^ 2)
        Next
        Return axis
    End Function

    ''' <summary>设计纵线在桩号 s 处的高程（节点间线性插值）。</summary>
    Private Shared Function DesignZAt(s As Double, axis As Double(), nodeZ As Double()) As Double
        Dim n As Integer = axis.Length
        If s <= axis(0) Then Return nodeZ(0)
        If s >= axis(n - 1) Then Return nodeZ(n - 1)
        For i As Integer = 0 To n - 2
            Dim len As Double = axis(i + 1) - axis(i)
            If len < 1.0E-9 Then Continue For
            If s <= axis(i + 1) Then Return nodeZ(i) + (nodeZ(i + 1) - nodeZ(i)) * (s - axis(i)) / len
        Next
        Return nodeZ(n - 1)
    End Function

    ''' <summary>某一侧（挖/填）参数表的文字摘要：1:m × 坡高，带马道宽；用于命令栏核对取的是哪张表。</summary>
    Private Shared Function SideParamText(par As SlopeParams, isCut As Boolean) As String
        Dim lv As List(Of SlopeLevel) = par.LevelsOf(isCut)
        If lv.Count = 0 Then Return "空表（缺省坡高）"
        Dim sb As New Text.StringBuilder()
        For i As Integer = 1 To lv.Count
            If sb.Length > 0 Then sb.Append(" / ")
            sb.Append("1:" & lv(i - 1).M.ToString("0.###") & "×" & lv(i - 1).H.ToString("0.##") & "m")
            If lv(i - 1).BermeW > 0.0 Then sb.Append("+马道" & lv(i - 1).BermeW.ToString("0.##") & "m")
        Next
        Return sb.ToString()
    End Function

    ''' <summary>第 j 级坡顶相对设计高程的高差（Σh，与 TopO 的累加口径一致）。</summary>
    Private Shared Function SlopeDrop(par As SlopeParams, isCut As Boolean, level As Integer) As Double
        Dim lv As List(Of SlopeLevel) = par.LevelsOf(isCut)
        Dim sum As Double = 0.0
        For i As Integer = 1 To Math.Min(level, lv.Count)
            sum += lv(i - 1).H
        Next
        Return sum
    End Function

    ''' <summary>带 Z 点串取 Z 数组。</summary>
    Private Shared Function ToZs3d(pts As List(Of Point3d)) As Double()
        Dim zs(pts.Count - 1) As Double
        For i As Integer = 0 To pts.Count - 1
            zs(i) = pts(i).Z
        Next
        Return zs
    End Function

    ''' <summary>三维点串取平面点串。</summary>
    Private Shared Function ToPts2d(pts As List(Of Point3d)) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        For Each p As Point3d In pts
            res.Add(New Point2d(p.X, p.Y))
        Next
        Return res
    End Function

    ' ================= 节点表 =================

    ''' <summary>
    ''' dt_plan_node：Kind(Design/Slope/Berme/Toe) / Level / Fill / GroupNo / Ord / LineNo / PtNo / 展开长度 / X / Y / Z。
    ''' Ord 为断面内的行序（0=设计线、2j-1=第 j 级边坡、2j=第 j 级马道、999=坡口线）。
    ''' 展开长度是节点在设计纵线上的投影距离，纯记录用，不参与赋 Z 与成面。
    ''' </summary>
    Private Shared Function NewPlanNodeTable() As System.Data.DataTable
        Dim dt As New System.Data.DataTable("dt_plan_node")
        dt.Columns.Add("Kind", GetType(String))
        dt.Columns.Add("Level", GetType(Integer))
        dt.Columns.Add("Fill", GetType(Boolean))
        dt.Columns.Add("GroupNo", GetType(Integer))
        dt.Columns.Add("Ord", GetType(Integer))
        dt.Columns.Add("LineNo", GetType(Integer))
        dt.Columns.Add("PtNo", GetType(Integer))
        dt.Columns.Add("展开长度", GetType(Double))
        dt.Columns.Add("X", GetType(Double))
        dt.Columns.Add("Y", GetType(Double))
        dt.Columns.Add("Z", GetType(Double))
        Return dt
    End Function

    ''' <summary>
    ''' dt_slope_group：wfpplan 阶段的权威边坡段表——起止桩号来自断面计算（坡口线生成的同一口径），
    ''' 不是从线上投影反推的。断面命令的「桩号属于哪一段」就查这张表。
    ''' </summary>
    Private Shared Function NewPlanGroupTable() As System.Data.DataTable
        Dim dt As New System.Data.DataTable("dt_slope_group")
        dt.Columns.Add("编号", GetType(Integer))
        dt.Columns.Add("名称", GetType(String))
        dt.Columns.Add("类型", GetType(String))
        dt.Columns.Add("起桩号", GetType(Double))
        dt.Columns.Add("止桩号", GetType(Double))
        dt.Columns.Add("级数", GetType(Integer))
        Return dt
    End Function

    ''' <summary>把一条线的节点（展开长度 + XY + Z）写入 dt_plan_node。</summary>
    Private Shared Sub AddPlanNodes(kind As String, level As Integer, isFill As Boolean, lineNo As Integer,
                                    pts As List(Of Point2d), zs As Double(), s As Double(),
                                    groupNo As Integer, ord As Integer)
        If _planNodesDt Is Nothing OrElse pts Is Nothing Then Return
        For i As Integer = 0 To pts.Count - 1
            _planNodesDt.Rows.Add(kind, level, isFill, groupNo, ord, lineNo, i, s(i), pts(i).X, pts(i).Y, zs(i))
        Next
    End Sub

    ' ================= 诊断导出（xlsx）=================

    ''' <summary>建一张表并登记进 DataSet（与 Command_SweepSlope.NewSheet 同形，避免动公有代码）。</summary>
    Private Shared Function NewPlanSheet(ds As System.Data.DataSet, names As ArrayList,
                                         sheet As String, cols As String()) As System.Data.DataTable
        Dim dt As New System.Data.DataTable(sheet)
        For Each c As String In cols
            dt.Columns.Add(c)
        Next
        ds.Tables.Add(dt)
        names.Add(sheet)
        Return dt
    End Function

    ''' <summary>
    ''' wfpplan 结束时导出诊断 xlsx：汇总 / 段表 / 线清单 / 节点表 / 转角弧 / 坡面三角 / 探针剖面 / 检查项。
    ''' 有这张表就能离线判断三维为什么空、哪条线有病、哪个转角 Z 不齐，不必靠猜。
    ''' </summary>
    Private Function ExportPlanXlsx(db As Database) As String
        If _planNodesDt Is Nothing OrElse _planNodesDt.Rows.Count = 0 Then Return ""
        Dim data As Preview3DData = BuildPlanPreviewData()
        Dim design As New List(Of Double())()
        Dim lines As List(Of PlanLine) = ReadPlanLines(design)
        Dim ds As New System.Data.DataSet("plan_offset")
        Dim names As New ArrayList()

        Dim dtInfo As System.Data.DataTable = NewPlanSheet(ds, names, "汇总", New String() {"项目", "值"})
        dtInfo.Rows.Add("导出时间", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
        dtInfo.Rows.Add("图纸文件", If(db Is Nothing, "", db.Filename))
        dtInfo.Rows.Add("边坡段数", If(_planGroupDt IsNot Nothing, _planGroupDt.Rows.Count,
                                       If(data Is Nothing, 0, data.Groups.Count)))
        dtInfo.Rows.Add("节点行数", _planNodesDt.Rows.Count)
        dtInfo.Rows.Add("线上线数", lines.Count)
        dtInfo.Rows.Add("线上节点数", NodeCountOf(lines))
        If data IsNot Nothing Then
            dtInfo.Rows.Add("三角数", data.Tris.Count)
            dtInfo.Rows.Add("结构线段数", data.Lines.Count)
            dtInfo.Rows.Add("剖面数", data.Profiles.Count)
            dtInfo.Rows.Add("中心X", data.Center(0)) : dtInfo.Rows.Add("中心Y", data.Center(1))
            dtInfo.Rows.Add("中心Z", data.Center(2)) : dtInfo.Rows.Add("半径", data.Radius)
            dtInfo.Rows.Add("主轴方位(°)", data.MainAngleDeg)
            dtInfo.Rows.Add("曲面日志", data.BuildLog)
        End If

        Dim dtGrp As System.Data.DataTable = NewPlanSheet(ds, names, "dt_slope_group",
            New String() {"段号", "名称", "类型", "起桩号", "止桩号", "级数", "线数", "节点数", "三角数",
                          "曲面面积", "投影面积", "平均高程", "结构线段", "剖面数", "Ord清单"})
        If data Is Nothing Then Return ""
        If _planGroupDt IsNot Nothing Then
            For Each r As System.Data.DataRow In _planGroupDt.Rows
                Dim gNo As Integer = CInt(r("编号"))
                Dim triCnt As Integer = 0, lineCnt As Integer = 0, profCnt As Integer = 0
                Dim area3d As Double = 0.0, area2d As Double = 0.0, zWeight As Double = 0.0
                For Each t As Preview3DTri In data.Tris
                    If t.GroupNo <> gNo Then Continue For
                    triCnt += 1
                    Dim a3 As Double = TriArea3d(t), a2 As Double = TriArea2d(t)
                    area3d += a3
                    area2d += a2
                    zWeight += (t.Z0 + t.Z1 + t.Z2) / 3.0 * a2
                Next
                For Each ln As Preview3DLine In data.Lines
                    If ln.GroupNo = gNo Then lineCnt += 1
                Next
                For Each pf As PreviewProfile In data.Profiles
                    If pf.GroupNo = gNo Then profCnt += 1
                Next
                Dim nl As Integer = 0, np As Integer = 0
                For Each ln As PlanLine In lines
                    If ln.GroupNo <> gNo OrElse ln.KindCode = PLAN_KIND_DESIGN Then Continue For
                    nl += 1
                    np += ln.Pts.Count
                Next
                dtGrp.Rows.Add(gNo, r("名称"), r("类型"), r("起桩号"), r("止桩号"), r("级数"),
                               nl, np, triCnt, area3d, area2d,
                               If(area2d > 1.0E-6, zWeight / area2d, 0.0),
                               lineCnt, profCnt, PlanOrdSummary(gNo))
            Next
        End If

        ' 线清单：逐条线的规模、展开长度范围、Z 范围与可疑点计数
        Dim dtLine As System.Data.DataTable = NewPlanSheet(ds, names, "dt_plan_line",
            New String() {"GroupNo", "类型", "Level", "Ord", "LineNo", "Fill", "节点数",
                          "首展开长度", "末展开长度", "Zmin", "Zmax", "Z首", "Z末",
                          "转角弧数", "零长段数", "Z跳变数"})
        Dim arcRows As New List(Of Object())
        For Each ln As PlanLine In lines
            Dim zMin As Double = Double.MaxValue, zMax As Double = Double.MinValue
            Dim zeroSeg As Integer = 0, zJump As Integer = 0
            For i As Integer = 0 To ln.Pts.Count - 1
                Dim p As Point3d = ln.Pts(i)
                zMin = Math.Min(zMin, p.Z) : zMax = Math.Max(zMax, p.Z)
                If i > 0 Then
                    Dim q As Point3d = ln.Pts(i - 1)
                    If Math.Abs(p.X - q.X) + Math.Abs(p.Y - q.Y) < 1.0E-6 Then zeroSeg += 1
                    If Math.Abs(p.Z - q.Z) > 1.0 Then zJump += 1
                End If
            Next
            Dim chains As List(Of Integer()) = ArcChainsOf(ToPts2d(ln.Pts))
            For Each ch As Integer() In chains
                Dim apex As Double() = ArcApex(ln.Pts, ch)
                arcRows.Add(New Object() {ln.GroupNo, PlanKindName(ln.KindCode), ln.Level, ln.Ord, ln.LineNo,
                                          ch(0), ch(1), ch(1) - ch(0) + 1,
                                          If(apex Is Nothing, Double.NaN, apex(0)),
                                          If(apex Is Nothing, Double.NaN, apex(1)),
                                          ln.Pts(ch(0)).Z, ArcZSpread(ln.Pts, ch)})
            Next
            Dim s0 As Double = StationOnPlanDesign(design, ln.Pts(0).X, ln.Pts(0).Y)
            Dim s1 As Double = StationOnPlanDesign(design, ln.Pts(ln.Pts.Count - 1).X, ln.Pts(ln.Pts.Count - 1).Y)
            dtLine.Rows.Add(ln.GroupNo, PlanKindName(ln.KindCode), ln.Level, ln.Ord, ln.LineNo,
                            If(ln.IsFill, "填方", "挖方"), ln.Pts.Count, s0, s1,
                            zMin, zMax, ln.Pts(0).Z, ln.Pts(ln.Pts.Count - 1).Z,
                            chains.Count, zeroSeg, zJump)
        Next

        Dim dtNd As System.Data.DataTable = NewPlanSheet(ds, names, "dt_plan_node",
            New String() {"Kind", "Level", "Fill", "GroupNo", "Ord", "LineNo", "PtNo", "展开长度", "X", "Y", "Z"})
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            dtNd.Rows.Add(r("Kind"), r("Level"), r("Fill"), r("GroupNo"), r("Ord"), r("LineNo"),
                          r("PtNo"), r("展开长度"), r("X"), r("Y"), r("Z"))
        Next

        ' 转角弧：弧的位置、顶点、弧上 Z 与一致性（Zmax-Zmin 应为 0）
        Dim dtArc As System.Data.DataTable = NewPlanSheet(ds, names, "dt_plan_arc",
            New String() {"GroupNo", "类型", "Level", "Ord", "LineNo", "首PtNo", "末PtNo", "弧点数",
                          "顶点X", "顶点Y", "弧Z", "弧上Z差"})
        For Each row As Object() In arcRows
            dtArc.Rows.Add(row)
        Next

        Dim flatTri As Integer = 0
        Dim area3dAll As Double = 0.0, area2dAll As Double = 0.0
        If data IsNot Nothing AndAlso data.Tris.Count > 0 Then
            Dim dtTri As System.Data.DataTable = NewPlanSheet(ds, names, "dt_preview_tri",
                New String() {"GroupNo", "Fill", "X0", "Y0", "Z0", "X1", "Y1", "Z1", "X2", "Y2", "Z2",
                              "投影面积", "曲面面积", "坡度(%)"})
            For Each t As Preview3DTri In data.Tris
                Dim a2 As Double = TriArea2d(t), a3 As Double = TriArea3d(t)
                If a2 < 1.0E-6 Then flatTri += 1
                area2dAll += a2
                area3dAll += a3
                dtTri.Rows.Add(t.GroupNo, t.IsFill, t.X0, t.Y0, t.Z0, t.X1, t.Y1, t.Z1, t.X2, t.Y2, t.Z2,
                               a2, a3, If(a2 > 1.0E-6, Math.Sqrt(Math.Max(0.0, (a3 / a2) ^ 2 - 1.0)) * 100.0, 0.0))
            Next
        End If

        ' 探针剖面（三维窗口悬停读数用，独立列出便于核对读数是否与线一致）
        Dim dtPf As System.Data.DataTable = NewPlanSheet(ds, names, "dt_plan_profile",
            New String() {"GroupNo", "Station", "X", "Y", "DesignZ", "ToeZ", "Chain", "Terrain"})
        If data IsNot Nothing Then
            For Each pf As PreviewProfile In data.Profiles
                dtPf.Rows.Add(pf.GroupNo, pf.Station, pf.X, pf.Y, pf.DesignZ, pf.ToeZ, pf.Chain, pf.Terrain)
            Next
        End If

        ' 检查项：一眼看出哪一段没成面、哪条线有病
        Dim dtChk As System.Data.DataTable = NewPlanSheet(ds, names, "dt_check", New String() {"检查项", "值", "说明"})
        dtChk.Rows.Add("线总数", lines.Count, "图上带 HW_WFPPLAN 标记的三维多段线")
        For Each kc As Integer In New Integer() {PLAN_KIND_DESIGN, PLAN_KIND_SLOPE, PLAN_KIND_BERME, PLAN_KIND_TOE}
            Dim cnt As Integer = 0
            For Each ln As PlanLine In lines
                If ln.KindCode = kc Then cnt += 1
            Next
            dtChk.Rows.Add("线数_" & PlanKindName(kc), cnt, "按类型统计")
        Next
        dtChk.Rows.Add("节点总数", NodeCountOf(lines), "所有线节点")
        dtChk.Rows.Add("三角总数", If(data Is Nothing, 0, data.Tris.Count), "逐带四边形成面后的坡面三角")
        dtChk.Rows.Add("退化三角数", flatTri, "投影面积 < 1e-6，说明有重合节点")
        If data IsNot Nothing Then
            Dim ck As Preview3DCheck = data.Check
            dtChk.Rows.Add("成面_应成带数", ck.ExpectedBands, "逐区间在册线两两成带的累计")
            dtChk.Rows.Add("成面_缺带数", ck.MissedBands, "应成而未成型：豁口的唯一来源，应为 0")
            dtChk.Rows.Add("成面_翻折四边形", ck.FlipQuads, "两条横向边方向相反，面在此折回")
            dtChk.Rows.Add("成面_尖楔四边形", ck.WedgeQuads, "横向边长比 > 3，多半是线端点桩号没对齐")
            dtChk.Rows.Add("成面_自交四边形", ck.BowtieQuads, "平面投影自交或凹，同一 XY 会出现两个 Z")
            dtChk.Rows.Add("成面_坡度突变", ck.SlopeJumps, "同一带相邻区间坡度差 > 10%，线在桩号上错位")
            dtChk.Rows.Add("成面_重叠格", ck.OverlapCells, "0.5m 网格被多于一个面盖住（含共享边）")
            dtChk.Rows.Add("成面_多值格", ck.MultiValueCells, "重叠格里 Z 差 > 0.1m，即同一 XY 两个 Z，应为 0")
            dtChk.Rows.Add("成面_自检定位", If(ck.Issues.Count = 0, "无", String.Join("；", ck.Issues)),
                           "前 20 条问题位置（类型 段号 序位 桩号）")
        End If
        dtChk.Rows.Add("曲面面积", area3dAll, "三角曲面面积合计（算量校核用）")
        dtChk.Rows.Add("投影面积", area2dAll, "三角投影面积合计")
        dtChk.Rows.Add("曲面日志", If(data Is Nothing, "", data.BuildLog), "TriangleNet 剖分结果")
        For Each g As Preview3DGroup In data.Groups
            Dim cnt As Integer = 0
            For Each t As Preview3DTri In data.Tris
                If t.GroupNo = g.No Then cnt += 1
            Next
            If cnt = 0 Then dtChk.Rows.Add("段无三角", g.No, g.Name & "：约束剖分后没有留下坡面三角")
        Next
        Dim ordCnt As New Dictionary(Of String, Integer)()
        For Each ln As PlanLine In lines
            If ln.KindCode = PLAN_KIND_DESIGN Then Continue For
            Dim key As String = ln.GroupNo & "|" & ln.Ord
            If ordCnt.ContainsKey(key) Then ordCnt(key) += 1 Else ordCnt.Add(key, 1)
        Next
        For Each kv As KeyValuePair(Of String, Integer) In ordCnt
            If kv.Value > 1 Then dtChk.Rows.Add("同段同序多线", kv.Key, "该行序被切成 " & kv.Value & " 段（正常，转角处会分段）")
        Next

        Dim dir As String = If(String.IsNullOrEmpty(db.Filename),
                               Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                               System.IO.Path.GetDirectoryName(db.Filename))
        Dim path As String = System.IO.Path.Combine(dir, "偏距法三维预览数据_" & DateTime.Now.ToString("yyyyMMdd_HHmmss") & ".xlsx")
        If Export_dataset_to_excel(ds, path, names) Then Return path
        Return ""
    End Function


    ''' <summary>三角的投影（XY）面积。</summary>
    Private Shared Function TriArea2d(t As Preview3DTri) As Double
        Return Math.Abs((t.X1 - t.X0) * (t.Y2 - t.Y0) - (t.X2 - t.X0) * (t.Y1 - t.Y0)) / 2.0
    End Function

    ''' <summary>三角的三维面积（海伦公式）。</summary>
    Private Shared Function TriArea3d(t As Preview3DTri) As Double
        Dim a As Double = Math.Sqrt((t.X1 - t.X0) ^ 2 + (t.Y1 - t.Y0) ^ 2 + (t.Z1 - t.Z0) ^ 2)
        Dim b As Double = Math.Sqrt((t.X2 - t.X1) ^ 2 + (t.Y2 - t.Y1) ^ 2 + (t.Z2 - t.Z1) ^ 2)
        Dim c As Double = Math.Sqrt((t.X0 - t.X2) ^ 2 + (t.Y0 - t.Y2) ^ 2 + (t.Z0 - t.Z2) ^ 2)
        Dim p As Double = (a + b + c) / 2.0
        Return Math.Sqrt(Math.Max(0.0, p * (p - a) * (p - b) * (p - c)))
    End Function

    ''' <summary>线上的节点总数。</summary>
    Private Shared Function NodeCountOf(lines As List(Of PlanLine)) As Integer
        Dim cnt As Integer = 0
        For Each ln As PlanLine In lines
            cnt += ln.Pts.Count
        Next
        Return cnt
    End Function

    ''' <summary>转角弧的顶点（两侧直线延长求交）；求交退化返回 Nothing。</summary>
    Private Shared Function ArcApex(pts As List(Of Point3d), chain As Integer()) As Double()
        If chain(0) < 1 OrElse chain(1) < 1 OrElse chain(1) + 1 > pts.Count - 1 Then Return Nothing
        Dim a0 As New Point2d(pts(chain(0) - 1).X, pts(chain(0) - 1).Y)
        Dim a1 As New Point2d(pts(chain(0)).X, pts(chain(0)).Y)
        Dim b0 As New Point2d(pts(chain(1)).X, pts(chain(1)).Y)
        Dim b1 As New Point2d(pts(chain(1) + 1).X, pts(chain(1) + 1).Y)
        Return LineCross(a0, a1, b0, b1)
    End Function

    ''' <summary>弧上各点 Z 的极差；应为 0（统一取凸点高程）。</summary>
    Private Shared Function ArcZSpread(pts As List(Of Point3d), chain As Integer()) As Double
        Dim lo As Double = Double.MaxValue, hi As Double = Double.MinValue
        For k As Integer = chain(0) To chain(1)
            lo = Math.Min(lo, pts(k).Z) : hi = Math.Max(hi, pts(k).Z)
        Next
        Return hi - lo
    End Function

    ' ================= 坡口线与裁剪 =================

    ''' <summary>
    ''' 跑一遍既有断面算法（与 wfpsw2/wfpsw3 同一批函数），返回断面链并为 _groups 重建挖/填段表。
    ''' 只为取坡口点坐标，不落任何图元。失败返回 Nothing。
    ''' </summary>
    Private Function PlanSections(ed As Editor, db As Database,
                                  verts As List(Of Point3d), nodeZ As Double()) As List(Of SlopeSection)
        ' 角部记录清空（与 wfpsw2 / wfpsw3 同）
        _chineCorners.Clear()
        _miterCorners.Clear()

        ' 地形数模
        Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，坡口线不绘。")
            Return Nothing
        End If
        _model = model
        BuildDesignLineTable(verts, nodeZ)

        ed.WriteMessage(vbLf & prefix_name & "正在沿设计纵线剖切计算坡口点，请稍等。。。")
        Application.UpdateScreen()

        ' 填挖零点 + 边坡段
        Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(verts, nodeZ)
        Dim badZero As Double = FirstZeroOnTurn(verts, zeros, _sideLeft)
        If Not Double.IsNaN(badZero) Then
            System.Windows.Forms.MessageBox.Show(
                "检测到填挖交界零点落在设计纵线的平面转折点（凸点或凹点）上，桩号 " &
                StationHelper.FormatStation(CDec(badZero)) & "。" & vbCrLf & vbCrLf &
                "该处桩号无法唯一确定性质（零点 / 凸点 / 凹点重叠），请先调整设计纵线或设计高程，再重新运行。",
                "放坡平面图 - 桩号性质冲突", System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Warning)
            ed.WriteMessage(vbLf & prefix_name & "零点落在转折点上（" &
                            StationHelper.FormatStation(CDec(badZero)) & "），坡口线不绘。")
            Return Nothing
        End If
        _groups = BuildSlopeGroups(verts, nodeZ, zeros)

        ' 射线（凸点锥角 T1/TJ/T2 + 虚拟射线由 _par.ConvexMiter 触发）
        _raysDt = New List(Of SlopeRay)()
        InsertZeroPointRays(zeros, _raysDt)
        BuildRaysDt(verts, nodeZ, _raysDt)
        SortRaysDt(_raysDt)

        ' 断面链 + 凹点平面裁剪
        Dim secs As List(Of SlopeSection) = ComputeSections()
        If secs Is Nothing OrElse secs.Count = 0 Then Return secs
        Dim clipCnt As Integer = ClipNormalRaysByConcavePlanes(secs)
        If clipCnt > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "凹点平面裁剪：截断法向射线 " & clipCnt & " 条。")
        End If
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
        AssignGroups(secs)
        InsertInterpolatedSections(secs)
        InsertZeroPointSections(secs, zeros)
        AssignGroups(secs)
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
        Return secs
    End Function

    ''' <summary>
    ''' 本段坡口点（XY + Z，另出桩号）：与 DrawPlan 第 7 步同源——按射线 dt 顺序取段内终点。
    ''' 跳过「法向射线（无坡口点）」与长度 0 的未闭口射线（零点射线例外）；
    ''' 截断射线（凹点 AD1/AD2、锥角凸点 TD1/TD2）先第一终点、后第二终点；
    ''' Z 取射线终点自带的 Ez（零点射线取该桩号设计高程）；
    ''' 段首/段尾为填挖交界零点时强制接入该设计线点。
    ''' </summary>
    Private Function ToeNodesOf(g As SlopeGroup, zeroTouch As List(Of Tuple(Of Double, Point2d)),
                                axis As Double(), nodeZ As Double(), ByRef staOut As List(Of Double)) As List(Of Point3d)
        Dim pts As New List(Of Point3d)()
        staOut = New List(Of Double)()
        For Each r As SlopeRay In _raysDt
            If r.Station < g.StartStation - Eps OrElse r.Station > g.EndStation + Eps Then Continue For
            If r.Kind = RK_NO_TOE Then Continue For
            If r.StationKind <> SK_ZERO AndAlso r.Len_2d <= Eps Then Continue For
            AddToePt(pts, staOut, r.Ex, r.Ey, ToeZOf(r, r.Ez, axis, nodeZ), r.Station)
            AddToePt(pts, staOut, r.Ex2, r.Ey2, ToeZOf(r, r.Ez2, axis, nodeZ), r.Station)
        Next
        CollapseSameSta(pts, staOut)
        Dim zs As Point2d? = ZeroTouchAt(zeroTouch, g.StartStation)
        If zs.HasValue AndAlso (pts.Count = 0 OrElse Not SamePt2(pts(0), zs.Value)) Then
            pts.Insert(0, New Point3d(zs.Value.X, zs.Value.Y, DesignZAt(g.StartStation, axis, nodeZ)))
            staOut.Insert(0, g.StartStation)
        End If
        Dim ze As Point2d? = ZeroTouchAt(zeroTouch, g.EndStation)
        If ze.HasValue AndAlso (pts.Count = 0 OrElse Not SamePt2(pts(pts.Count - 1), ze.Value)) Then
            pts.Add(New Point3d(ze.Value.X, ze.Value.Y, DesignZAt(g.EndStation, axis, nodeZ)))
            staOut.Add(g.EndStation)
        End If
        Return pts
    End Function

    ''' <summary>
    ''' 同一桩号上的连续坡口点合并成一个：凸点锥角那束虚拟射线的终点桩号都记在凸点上，
    ''' 一束点串成一把刀，成带后同一 XY 出现两个 Z（坡脚折回、多值格）。
    ''' 一个桩号只应有一个坡口点，取离设计线最远的那一个——它是该桩号上的外包络，
    ''' 锥角的其余顶点被它包住；这样坡口线单调、单值，转角成为一条棱线而不是一把刀。
    ''' </summary>
    Private Shared Sub CollapseSameSta(pts As List(Of Point3d), sta As List(Of Double))
        If pts.Count < 3 Then Return
        Dim w As Integer = 0
        For i As Integer = 0 To pts.Count - 1
            If w > 0 AndAlso Math.Abs(sta(i) - sta(w - 1)) <= 1.0E-6 Then
                If AxisDistOf(pts(i).X, pts(i).Y) >= AxisDistOf(pts(w - 1).X, pts(w - 1).Y) Then
                    pts(w - 1) = pts(i) : sta(w - 1) = sta(i)
                End If
            Else
                pts(w) = pts(i) : sta(w) = sta(i) : w += 1
            End If
        Next
        If w < pts.Count Then
            pts.RemoveRange(w, pts.Count - w)
            sta.RemoveRange(w, sta.Count - w)
        End If
    End Sub

    ''' <summary>平面点到设计纵线（折线，按段截距）的垂直距离。</summary>
    Private Shared Function AxisDistOf(x As Double, y As Double) As Double
        Dim best As Double = Double.MaxValue
        For k As Integer = 0 To _designLine.Count - 2
            Dim n0 As DesignLineNode = _designLine(k), n1 As DesignLineNode = _designLine(k + 1)
            Dim vx As Double = n1.X - n0.X, vy As Double = n1.Y - n0.Y
            Dim len2 As Double = vx * vx + vy * vy
            If len2 <= 1.0E-12 Then Continue For
            Dim t As Double = ((x - n0.X) * vx + (y - n0.Y) * vy) / len2
            If t < 0.0 Then t = 0.0
            If t > 1.0 Then t = 1.0
            Dim dx As Double = x - (n0.X + vx * t), dy As Double = y - (n0.Y + vy * t)
            Dim d As Double = Math.Sqrt(dx * dx + dy * dy)
            If d < best Then best = d
        Next
        Return best
    End Function

    ''' <summary>坡口点 Z：零点射线用设计高程；其余用射线终点自带 Ez，无效时回退设计高程。</summary>
    Private Shared Function ToeZOf(r As SlopeRay, ez As Double, axis As Double(), nodeZ As Double()) As Double
        If r.StationKind = SK_ZERO Then Return DesignZAt(r.Station, axis, nodeZ)
        If Double.IsNaN(ez) OrElse Math.Abs(ez) > 1.0E9 Then Return DesignZAt(r.Station, axis, nodeZ)
        Return ez
    End Function

    ''' <summary>加入坡口点：XY 为 NaN 跳过，与上一点重合跳过。</summary>
    Private Shared Sub AddToePt(pts As List(Of Point3d), sta As List(Of Double),
                                x As Double, y As Double, z As Double, s As Double)
        If Double.IsNaN(x) OrElse Double.IsNaN(y) Then Return
        If pts.Count > 0 Then
            Dim last As Point3d = pts(pts.Count - 1)
            If Math.Abs(last.X - x) < 1.0E-9 AndAlso Math.Abs(last.Y - y) < 1.0E-9 Then Return
        End If
        pts.Add(New Point3d(x, y, If(Double.IsNaN(z), 0.0, z)))
        sta.Add(s)
    End Sub

    ''' <summary>三维点与平面点是否重合（容差 1e-9）。</summary>
    Private Shared Function SamePt2(a As Point3d, b As Point2d) As Boolean
        Return Math.Abs(a.X - b.X) < 1.0E-9 AndAlso Math.Abs(a.Y - b.Y) < 1.0E-9
    End Function

    ''' <summary>
    ''' 裁剪框：设计纵线段（正向）+ 坡口线（反向）围成的闭合环，即「坡口线与设计纵线之间」的区域。
    ''' 坡口点不足 2 个返回 Nothing（不裁剪）。
    ''' </summary>
    Private Shared Function BuildClipRing(basePath As PathD, toePts As List(Of Point2d)) As PathD
        If toePts Is Nothing OrElse toePts.Count < 2 Then Return Nothing
        Dim ring As New PathD()
        For Each p As PointD In basePath
            ring.Add(p)
        Next
        For i As Integer = toePts.Count - 1 To 0 Step -1
            ring.Add(New PointD(toePts(i).X, toePts(i).Y))
        Next
        Return If(ring.Count >= 3, ring, Nothing)
    End Function

    ''' <summary>
    ''' 用裁剪框裁开放折线（只按 XY 求交，忽略 Z），只保留框内部分。
    ''' Clipper2 的开放路径裁剪走 ClipperD.AddOpenSubject + Execute（开放结果在第 4 个参数回填）。
    ''' ring 为 Nothing 时原样返回。
    ''' </summary>
    Private Shared Function ClipRuns(runs As List(Of PathD), ring As PathD) As List(Of PathD)
        If runs Is Nothing OrElse runs.Count = 0 Then Return runs
        If ring Is Nothing Then Return runs
        Dim clipper As New ClipperD(PLAN_PRECISION)
        Dim subject As New PathsD()
        For Each run As PathD In runs
            subject.Add(run)
        Next
        clipper.AddOpenSubject(subject)
        clipper.AddClip(ring)
        Dim closedPart As New PathsD(), openPart As New PathsD()
        clipper.Execute(ClipType.Intersection, FillRule.NonZero, closedPart, openPart)
        Dim result As New List(Of PathD)()
        For Each q As PathD In openPart
            If q.Count >= 2 Then result.Add(q)
        Next
        Return result
    End Function

    ''' <summary>级次专用图层：如 HW_放坡_平面_W1_2级边坡 / HW_放坡_平面_T1_1级马道（每段边坡各自成层）。</summary>
    Private Shared Function LevelLayer(db As Database, tr As Transaction, gCode As String,
                                       kind As String, level As Integer) As ObjectId
        Return TextHelper.EnsureLayer(db, tr, PLAN_LAYER_PREFIX & gCode & "_" & level & "级" & kind, CUT_ACI)
    End Function

    ''' <summary>按桩号区间截取折线（两端按长度插值，不重复点）。用于按挖/填段各自偏移。</summary>
    Private Shared Function SubPathByStation(path As PathD, s0 As Double, s1 As Double) As PathD
        Dim res As New PathD()
        Dim acc As Double = 0.0
        For i As Integer = 0 To path.Count - 2
            Dim ax As Double = path(i).x, ay As Double = path(i).y
            Dim dx As Double = path(i + 1).x - ax, dy As Double = path(i + 1).y - ay
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len < 1E-12 Then Continue For
            Dim t0 As Double = Math.Max(0.0, (s0 - acc) / len)
            Dim t1 As Double = Math.Min(1.0, (s1 - acc) / len)
            If t1 - t0 > 1E-9 Then
                If res.Count = 0 Then res.Add(New PointD(ax + dx * t0, ay + dy * t0))
                res.Add(New PointD(ax + dx * t1, ay + dy * t1))
            End If
            acc += len
        Next
        Dim clean As New PathD()
        For Each p As PointD In res
            If clean.Count = 0 OrElse Math.Abs(clean(clean.Count - 1).x - p.x) > 1E-9 OrElse
               Math.Abs(clean(clean.Count - 1).y - p.y) > 1E-9 Then clean.Add(p)
        Next
        Return clean
    End Function

    ''' <summary>
    ''' 开放路径外推 dist，只留放坡侧那一条折线。
    ''' Clipper 对开放路径返回闭合环（外侧链 + 端头 + 内侧链 + 端头），
    ''' 按带符号垂距与放坡侧同号筛点，取连续点段，再统一成沿桩号递增方向。
    ''' </summary>
    Private Shared Function OneSideOffset(path As PathD, dist As Double, sideSign As Integer,
                                          joinType As JoinType) As List(Of PathD)
        Dim result As New List(Of PathD)()
        If dist <= 1E-6 Then Return result
        Dim subject As New PathsD()
        subject.Add(path)
        Dim loops As PathsD = Clipper.InflatePaths(subject, dist, joinType, EndType.Butt,
                                                   PLAN_MITER_LIMIT, PLAN_PRECISION, PLAN_ARC_TOL)
        For Each outline As PathD In loops
            If outline.Count < 4 Then Continue For
            Dim n As Integer = outline.Count
            Dim onSide As New List(Of Boolean)(n)
            For i As Integer = 0 To n - 1
                Dim side As Double = 0, dx As Double = 0, dy As Double = 0
                ProjectOnPath(outline(i).x, outline(i).y, path, side, dx, dy)
                onSide.Add(Math.Sign(side) = sideSign AndAlso Math.Abs(side) > dist * 0.5)
            Next

            Dim head As Integer = -1
            For i As Integer = 0 To n - 1
                If onSide(i) AndAlso Not onSide((i + n - 1) Mod n) Then head = i : Exit For
            Next
            If head < 0 Then Continue For

            Dim run As New PathD()
            Dim j As Integer = head
            Do
                If Not onSide(j) Then Exit Do
                run.Add(outline(j))
                j = (j + 1) Mod n
                If j = head Then Exit Do
            Loop
            If run.Count < 2 Then Continue For

            Dim side0 As Double = 0, sideN As Double = 0
            Dim dummyX As Double = 0, dummyY As Double = 0
            Dim sta0 As Double = ProjectOnPath(run(0).x, run(0).y, path, side0, dummyX, dummyY)
            Dim staN As Double = ProjectOnPath(run(run.Count - 1).x, run(run.Count - 1).y, path, sideN, dummyX, dummyY)
            If sta0 > staN Then run.Reverse()
            result.Add(run)
        Next
        Return result
    End Function

    ''' <summary>
    ''' 点投影到折线：返回沿线累计距离；sideDist 为带符号垂距（沿前进方向左侧为正），
    ''' dirX/dirY 为最近段的单位方向。
    ''' </summary>
    Private Shared Function ProjectOnPath(px As Double, py As Double, path As PathD,
                                          ByRef sideDist As Double, ByRef dirX As Double, ByRef dirY As Double) As Double
        Dim bestGap As Double = Double.MaxValue
        Dim bestStation As Double = 0.0
        Dim bestSide As Double = 0.0
        Dim bestDirX As Double = 1.0, bestDirY As Double = 0.0
        Dim acc As Double = 0.0
        For i As Integer = 0 To path.Count - 2
            Dim ax As Double = path(i).x, ay As Double = path(i).y
            Dim dx As Double = path(i + 1).x - ax, dy As Double = path(i + 1).y - ay
            Dim len2 As Double = dx * dx + dy * dy
            If len2 < 1E-12 Then Continue For
            Dim len As Double = Math.Sqrt(len2)
            Dim t As Double = ((px - ax) * dx + (py - ay) * dy) / len2
            If t < 0 Then t = 0
            If t > 1 Then t = 1
            Dim gap As Double = Math.Sqrt((px - ax - dx * t) ^ 2 + (py - ay - dy * t) ^ 2)
            If gap < bestGap Then
                bestGap = gap
                bestStation = acc + len * t
                bestSide = If(dx * (py - ay) - dy * (px - ax) < 0, -gap, gap)
                bestDirX = dx / len
                bestDirY = dy / len
            End If
            acc += len
        Next
        sideDist = bestSide
        dirX = bestDirX
        dirY = bestDirY
        Return bestStation
    End Function

    ''' <summary>Clipper 路径 → 二维多段线点串。</summary>
    Private Shared Function PathToPts(path As PathD) As List(Of Point2d)
        Dim pts As New List(Of Point2d)()
        For Each p As PointD In path
            pts.Add(New Point2d(p.x, p.y))
        Next
        Return pts
    End Function

    ''' <summary>
    ''' 线落图：给了 zs（与 pts 等长）就写成三维多段线 Polyline3d，每个节点带自己的 Z；
    ''' 不给 zs 才退回二维多段线（立面图是刻意压平画的，仍走二维）。
    ''' 两种实体都会跳过与上一点重合的点，zs 按 pts 的下标取值，因此不会错位。
    ''' tag = {GroupNo, Ord, Level, KindCode, IsFill, LineNo}，写成 XData 挂在线上，
    ''' 后续三维预览 / 断面命令据此把线读回来，不再另建平行数据源。
    ''' </summary>
    Private Shared Sub AddPlanPolyline(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                       pts As List(Of Point2d), aci As Integer,
                                       Optional zs As Double() = Nothing, Optional width As Double = 0.0,
                                       Optional tag As Integer() = Nothing)
        If pts Is Nothing OrElse pts.Count < 2 Then Return
        Dim is3d As Boolean = (zs IsNot Nothing AndAlso zs.Length = pts.Count)
        Dim col As Point3dCollection = Nothing
        Dim pl As Polyline = Nothing
        If is3d Then col = New Point3dCollection() Else pl = New Polyline()
        Dim k As Integer = 0
        For i As Integer = 0 To pts.Count - 1
            Dim p As Point2d = pts(i)
            If k > 0 Then
                Dim lx As Double, ly As Double
                If is3d Then
                    Dim q As Point3d = col(k - 1) : lx = q.X : ly = q.Y
                Else
                    Dim q As Point2d = pl.GetPoint2dAt(k - 1) : lx = q.X : ly = q.Y
                End If
                If Math.Abs(lx - p.X) < 1E-6 AndAlso Math.Abs(ly - p.Y) < 1E-6 Then Continue For
            End If
            If is3d Then col.Add(New Point3d(p.X, p.Y, zs(i))) Else pl.AddVertexAt(k, p, 0.0, 0.0, 0.0)
            k += 1
        Next
        If k < 2 Then Return
        Dim ent As Entity
        If is3d Then
            ent = New Polyline3d(Poly3dType.SimplePoly, col, False)
        Else
            ent = pl
        End If
        ' 三维多段线没有 ConstantWidth，线宽只对二维多段线有效（立面图用）
        If Not is3d AndAlso width > 0.0 Then pl.ConstantWidth = width
        ent.LayerId = layerId
        ent.ColorIndex = aci
        btr.AppendEntity(ent)
        tr.AddNewlyCreatedDBObject(ent, True)
        If tag IsNot Nothing Then WritePlanTag(ent, tag)
    End Sub

    ''' <summary>
    ''' 把 {GroupNo, Ord, Level, KindCode, IsFill, LineNo} 写成 XData。
    ''' 用 XDataHelper 统一口径（应用名 1001 + 整数 1070），与 HW_slope 的写入口径一致，
    ''' 不用 LispDataType 的枚举值直接当组码——那次在 ZWCAD 里 set_XData 直接 SEH 崩溃。
    ''' </summary>
    Private Shared Sub WritePlanTag(ent As Entity, tag As Integer())
        Dim vals As New List(Of TypedValue)()
        For Each v As Integer In tag
            vals.Add(New TypedValue(DxfCode.ExtendedDataInteger16, CShort(v)))
        Next
        XDataHelper.Write(ent, PLAN_XDATA_APP, vals.ToArray())
    End Sub

    ''' <summary>读线上的标记；不是本命令写的线返回 Nothing。</summary>
    Private Shared Function ReadPlanTag(ent As Entity) As Integer()
        Dim rb As ResultBuffer = XDataHelper.Read(ent, PLAN_XDATA_APP)
        If rb Is Nothing Then Return Nothing
        Try
            Dim tag(5) As Integer, got As Integer = 0
            For Each tv As TypedValue In rb
                If tv.TypeCode <> DxfCode.ExtendedDataInteger16 OrElse got >= 6 Then Continue For
                tag(got) = CInt(tv.Value)
                got += 1
            Next
            If got < 6 Then Return Nothing
            Return tag
        Catch
            Return Nothing
        Finally
            rb.Dispose()
        End Try
    End Function

End Class
