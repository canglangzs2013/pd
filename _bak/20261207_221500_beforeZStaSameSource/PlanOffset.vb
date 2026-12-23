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
'''   ⑤ 节点表：所有线写入 dt_plan_node（Kind/Level/Fill/LineNo/PtNo/Station/X/Y/Z），
'''      供立面图、三维预览、算量、切剖面直接取用（平面图仍画 2D 多段线，Z 只在表里）。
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
    Private Const PLAN_STATION_TIE As Double = 0.01  ' 转角归并的容差(m)：锥边界与尖点长度的数值余量
    Private Const PLAN_ELEV_GAP As Double = 500.0    ' 立面图放在平面图下方的偏移距离(m)
    Private Const PLAN_ORD_TOE As Integer = 999      ' 节点表行序：坡口线（排在各组偏距线之后）
    Private Const PLAN_FAN_COLS As Integer = 8       ' 凸点扇面：两端列之间插入的中间列数

    ' ===== 平面节点表（立面 / 三维 / 算量 / 剖面共用）=====
    Friend Shared _planNodesDt As System.Data.DataTable
    ''' <summary>三维预览的边坡段表（dt_slope_group 的等价物），wfpplan 时同批生成。</summary>
    Friend Shared _plan3dGroups As New List(Of Preview3DGroup)()
    ''' <summary>三维预览的断面列清单（诊断用：某桩号上有哪些 Ord）。</summary>
    Friend Shared _planColsDt As System.Data.DataTable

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
        For i As Integer = 0 To pl.NumberOfVertices - 1
            Dim p As Point3d = pl.GetPoint3dAt(i)
            verts.Add(p)
            If path.Count = 0 OrElse Math.Abs(path(path.Count - 1).x - p.X) > 1E-6 OrElse
               Math.Abs(path(path.Count - 1).y - p.Y) > 1E-6 Then path.Add(New PointD(p.X, p.Y))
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
        _plan3dGroups.Clear()
        Dim lineNo As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim idTop As ObjectId = TextHelper.EnsureLayer(db, tr, PLAN_LAYER_TOP, 2)
            TextHelper.EnsureLayer(db, tr, PLAN_LAYER_TOE, CUT_ACI)

            Dim topPts As List(Of Point2d) = PathToPts(path)
            Dim topSta(topPts.Count - 1) As Double
            For i As Integer = 0 To topPts.Count - 1
                topSta(i) = StationOf(topPts(i), path, 0.0, False)
            Next
            AddPlanPolyline(tr, btr, idTop, topPts, 2)
            lineNo += 1
            AddPlanNodes("Design", 0, False, lineNo, topPts, PathZ(axis, nodeZ, topSta), topSta, 0, 0)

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

                ' 本边坡标识：挖方 W+编号、填方 T+编号（图层与三维预览分组共用）
                Dim gCode As String = If(g.IsFill, "T", "W") & g.TypeNo
                Dim pg As New Preview3DGroup()
                pg.No = g.No : pg.TypeNo = g.TypeNo
                pg.Name = If(String.IsNullOrEmpty(g.Name), gCode, g.Name)
                pg.IsFill = g.IsFill : pg.StartStation = g.StartStation : pg.EndStation = g.EndStation
                _plan3dGroups.Add(pg)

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
                                                ring, isCut, drop, path, axis, nodeZ, "Slope", j, 2 * j - 1, g.No, lineNo)
                        lastOffset = rTop
                    End If

                    Dim rBerme As Double = par.BermO(isCut, j, 1.0)   ' 末级无马道，返回 0
                    If rBerme > 1E-6 Then
                        Dim layerId As ObjectId = LevelLayer(db, tr, gCode, "马道", j)
                        drawn += DrawOffsetRuns(tr, btr, layerId, basePath, rBerme, sideSign, joinType,
                                                ring, isCut, drop, path, axis, nodeZ, "Berme", j, 2 * j, g.No, lineNo)
                        lastOffset = rBerme
                    End If
                Next

                If toeNodes.Count >= 2 Then
                    DrawPolyline2d(btr, tr, db, PLAN_LAYER_TOE, toePts, If(g.IsFill, FILL_ACI, CUT_ACI))
                    lineNo += 1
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
    ''' wfpplanelev：用 dt_plan_node 的节点 Z 画立面图。
    ''' 横轴 = 沿设计纵线展开的桩号（从 0 起），纵轴 = 高程；图置于平面图下方 PLAN_ELEV_GAP 处，
    ''' 垂直方向可按倍数放大（默认 1:1）。同一条线一笔连成折线。
    ''' 需先在同一进程内跑过 wfpplan。
    ''' </summary>
    <CommandMethod("wfpplanelev")>
    Public Sub DrawPlanElevation()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        If _planNodesDt Is Nothing OrElse _planNodesDt.Rows.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "没有平面节点表，请先运行 wfpplan。")
            Return
        End If
        Dim zScale As Double = PromptHelper.GetDouble(ed, "立面图垂直放大倍数", 1.0)
        If Double.IsNaN(zScale) OrElse zScale <= 0.0 Then Return

        ' 包络：桩号上限、高程下限、平面基点
        Dim maxSta As Double = 0.0, minZ As Double = Double.MaxValue
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            maxSta = Math.Max(maxSta, CDbl(r("Station")))
            minZ = Math.Min(minZ, CDbl(r("Z")))
            minX = Math.Min(minX, CDbl(r("X")))
            minY = Math.Min(minY, CDbl(r("Y")))
        Next

        Dim baseY As Double = minY - PLAN_ELEV_GAP
        Dim cnt As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            For Each kv As KeyValuePair(Of String, List(Of System.Data.DataRow)) In PlanLineGroups()
                Dim kind As String = CStr(kv.Value(0)("Kind"))
                Dim level As Integer = CInt(kv.Value(0)("Level"))
                Dim aci As Integer = PlanLineAci(kv.Value(0))
                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, PLAN_LAYER_PREFIX & "立面_" & CInt(kv.Value(0)("GroupNo")) & "_" & kind & level, CUT_ACI)
                Dim pts As New List(Of Point2d)()
                For Each r As System.Data.DataRow In kv.Value
                    pts.Add(New Point2d(minX + CDbl(r("Station")), baseY + (CDbl(r("Z")) - minZ) * zScale))
                Next
                AddPlanPolyline(tr, btr, layerId, pts, aci)
                cnt += 1
            Next
            tr.Commit()
        End Using
        ed.WriteMessage(vbLf & prefix_name & "立面图完成：" & cnt & " 条线，桩号 0~" &
                        maxSta.ToString("F1") & "，垂直倍数 " & zScale.ToString("F2") & "。")
    End Sub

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
        If _planNodesDt Is Nothing OrElse _planNodesDt.Rows.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "没有平面节点表，请先运行 wfpplan。")
            Return
        End If
        Try
            ed.WriteMessage(vbLf & app_name & "三维预览边坡（偏距法）wfpplan3d")
            Dim data As Preview3DData = BuildPlanPreviewData()
            If data Is Nothing OrElse data.Tris.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "偏距法曲面为空（偏距线均未被裁剪框保留），无法预览。")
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

    ''' <summary>三维预览用的一段线：原节点顺序的 Pts，按桩号排好的 Sorted（采样用）。</summary>
    Private Class PlanPiece
        Public Kind As String
        Public IsFill As Boolean
        Public Pts As List(Of Double())
        Public Sorted As List(Of Double())
    End Class

    ''' <summary>某桩号上的断面列：Ord → 点 {桩号, X, Y, Z}（缺的 Ord 就是该桩号上没有这一级）。</summary>
    Private Class PlanColumn
        Public Sta As Double
        Public Pts As New SortedDictionary(Of Integer, Double())()
        ''' <summary>本列的 Ord 序列（升序，含 0 设计 / 奇 坡顶 / 偶 马道 / 999 坡口）。</summary>
        Public ReadOnly Property Ords As List(Of Integer)
            Get
                Return New List(Of Integer)(Pts.Keys)
            End Get
        End Property
    End Class

    ''' <summary>
    ''' dt_plan_node → 预览数据（按断面列重建，不再按“上一行下一行”配带）：
    ''' ① 本段桩号集 = 各偏距线节点桩号 + 设计线拐点桩号 + 段首段末；
    ''' ② 每个桩号上按 Ord 采样各线，得到一列断面点；
    ''' ③ 相邻两列里，同一对相邻 Ord 之间成两个三角——每级坡面、每级马道都是逐桩切片，
    '''    缺级、缺线、裁剪断头只影响那一列，不会跨过去拉面；
    ''' ④ 按列同时生成 PreviewProfile（偏距-高程链），窗口的桩号探针与横断面小图因此可用。
    ''' </summary>
    Private Function BuildPlanPreviewData() As Preview3DData
        Dim d As New Preview3DData()
        d.Groups.AddRange(_plan3dGroups)
        _planColsDt = NewPlanColTable()

        ' 设计线（全局，按桩号升序）；其余按 组 → Ord → 段片(LineNo) → 点串 拆开
        Dim design As New List(Of Double())()
        Dim raw As New Dictionary(Of Integer, SortedDictionary(Of Integer, SortedDictionary(Of Integer, List(Of Double()))))()
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            Dim pt As Double() = {CDbl(r("Station")), CDbl(r("X")), CDbl(r("Y")), CDbl(r("Z"))}
            If CStr(r("Kind")) = "Design" Then
                design.Add(pt)
                Continue For
            End If
            Dim gno As Integer = CInt(r("GroupNo")), ord As Integer = CInt(r("Ord")), ln As Integer = CInt(r("LineNo"))
            If Not raw.ContainsKey(gno) Then
                raw.Add(gno, New SortedDictionary(Of Integer, SortedDictionary(Of Integer, List(Of Double())))())
            End If
            If Not raw(gno).ContainsKey(ord) Then
                raw(gno).Add(ord, New SortedDictionary(Of Integer, List(Of Double()))())
            End If
            If Not raw(gno)(ord).ContainsKey(ln) Then raw(gno)(ord).Add(ln, New List(Of Double())())
            raw(gno)(ord)(ln).Add(pt)
        Next
        If design.Count = 0 Then Return d
        design.Sort(Function(a, b) a(0).CompareTo(b(0)))

        For Each g As Preview3DGroup In d.Groups
            If Not raw.ContainsKey(g.No) Then Continue For
            Dim byOrd As SortedDictionary(Of Integer, SortedDictionary(Of Integer, List(Of Double()))) = raw(g.No)

            ' 本段桩号集
            Dim stas As New SortedSet(Of Double)()
            For Each ord As Integer In byOrd.Keys
                For Each ln As Integer In byOrd(ord).Keys
                    For Each pt As Double() In byOrd(ord)(ln)
                        If pt(0) >= g.StartStation - 1.0E-6 AndAlso pt(0) <= g.EndStation + 1.0E-6 Then stas.Add(pt(0))
                    Next
                Next
            Next
            For Each pt As Double() In design
                If pt(0) >= g.StartStation - 1.0E-6 AndAlso pt(0) <= g.EndStation + 1.0E-6 Then stas.Add(pt(0))
            Next
            stas.Add(g.StartStation) : stas.Add(g.EndStation)
            If stas.Count < 2 Then Continue For

            ' 段片：结构线按原节点顺序画，采样用按桩号排好的视图
            Dim pieces As New SortedDictionary(Of Integer, List(Of PlanPiece))()
            For Each ord As Integer In byOrd.Keys
                Dim lst As New List(Of PlanPiece)()
                For Each ln As Integer In byOrd(ord).Keys
                    Dim pc As New PlanPiece()
                    pc.Kind = If(ord = PLAN_ORD_TOE, "Toe", If(ord Mod 2 = 1, "Slope", "Berme"))
                    pc.IsFill = g.IsFill
                    pc.Pts = byOrd(ord)(ln)
                    pc.Sorted = ByStation(pc.Pts)
                    lst.Add(pc)
                Next
                pieces.Add(ord, lst)
            Next

            ' 逐桩建列：0 号为设计线（按段插值重建，纵线拐点可能一个都不落在短段里）
            Dim cols As New List(Of PlanColumn)()
            For Each s As Double In stas
                Dim col As New PlanColumn()
                col.Sta = s
                col.Pts.Add(0, DesignPointAt(design, s))
                For Each ord As Integer In pieces.Keys
                    Dim pc As PlanPiece = PieceAt(pieces(ord), s)
                    If pc IsNot Nothing Then col.Pts.Add(ord, PlanRowAt(pc.Sorted, s))
                Next
                cols.Add(col)
                If _planColsDt IsNot Nothing Then
                    Dim ordTxt As New Text.StringBuilder()
                    Dim zTxt As New Text.StringBuilder()
                    For Each kv As KeyValuePair(Of Integer, Double()) In col.Pts
                        If ordTxt.Length > 0 Then ordTxt.Append("|") : zTxt.Append("|")
                        ordTxt.Append(kv.Key) : zTxt.Append(kv.Value(3).ToString("F3"))
                    Next
                    _planColsDt.Rows.Add(g.No, g.Name, If(g.IsFill, "填方", "挖方"), s, col.Pts.Count,
                                         ordTxt.ToString(), zTxt.ToString())
                End If
            Next

            ' 凸点：各线拐点落在不同桩号上，按桩号切片会把两侧坡面拧成一片竖墙
            ' 圆角 → 绕顶点的极坐标扇形过渡；斜角 → 取各线自己的折点拼成一列尖端断面
            Dim useFan As Boolean = Not _par.ConvexMiter
            For Each cv As Double() In CornerList(g)
                cols = InsertCornerBlock(cols, pieces, design, cv, useFan)
            Next

            ' 结构线：每片按自身节点顺序连线，不跨片
            For Each ord As Integer In pieces.Keys
                For Each pc As PlanPiece In pieces(ord)
                    AddPlanPreviewLines(d, pc, g.No)
                Next
            Next

            ' 曲面：相邻两列逐对相邻 Ord 成面
            For i As Integer = 0 To cols.Count - 2
                AddColumnBand(d, cols(i), cols(i + 1), g.IsFill, g.No)
            Next

            ' 剖面：每列一条偏距-高程链（供窗口探针与横断面小图）
            For Each col As PlanColumn In cols
                AddPlanProfile(d, col, g)
            Next
        Next
        d.SectionCount = d.Profiles.Count

        ' 包围信息（窗口归一化用）
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue, minZ As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue, maxZ As Double = Double.MinValue
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            minX = Math.Min(minX, CDbl(r("X"))) : maxX = Math.Max(maxX, CDbl(r("X")))
            minY = Math.Min(minY, CDbl(r("Y"))) : maxY = Math.Max(maxY, CDbl(r("Y")))
            minZ = Math.Min(minZ, CDbl(r("Z"))) : maxZ = Math.Max(maxZ, CDbl(r("Z")))
        Next
        If minX > maxX Then Return d
        d.Center = New Double() {(minX + maxX) / 2.0, (minY + maxY) / 2.0, (minZ + maxZ) / 2.0}
        d.Radius = Math.Sqrt((maxX - minX) ^ 2 + (maxY - minY) ^ 2 + (maxZ - minZ) ^ 2) / 2.0
        If d.Radius <= Eps Then d.Radius = 1.0
        d.MainAngleDeg = Math.Atan2(design(design.Count - 1)(2) - design(0)(2),
                                    design(design.Count - 1)(1) - design(0)(1)) * 180.0 / Math.PI
        Return d
    End Function

    ''' <summary>桩号落在哪一段片里（按段片桩号范围判断）；不在任何片内返回 Nothing。</summary>
    Private Shared Function PieceAt(pieces As List(Of PlanPiece), s As Double) As PlanPiece
        For Each pc As PlanPiece In pieces
            Dim a As Double = pc.Sorted(0)(0), b As Double = pc.Sorted(pc.Sorted.Count - 1)(0)
            If s >= a - 1.0E-9 AndAlso s <= b + 1.0E-9 Then Return pc
        Next
        Return Nothing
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

    ''' <summary>一片线 → 结构线段：设计线 / 坡口线（挖填分色）/ 坡顶与马道线。</summary>
    Private Shared Sub AddPlanPreviewLines(d As Preview3DData, pc As PlanPiece, groupNo As Integer)
        If pc.Pts.Count < 2 Then Return
        Dim lineKind As Short = If(pc.Kind = "Design", Preview3DLine.KIND_DESIGN,
                                   If(pc.Kind = "Toe", If(pc.IsFill, Preview3DLine.KIND_FILL, Preview3DLine.KIND_CUT),
                                      Preview3DLine.KIND_BREAK))
        For i As Integer = 0 To pc.Pts.Count - 2
            Dim ln As New Preview3DLine()
            ln.X0 = pc.Pts(i)(1) : ln.Y0 = pc.Pts(i)(2) : ln.Z0 = pc.Pts(i)(3)
            ln.X1 = pc.Pts(i + 1)(1) : ln.Y1 = pc.Pts(i + 1)(2) : ln.Z1 = pc.Pts(i + 1)(3)
            ln.Kind = lineKind : ln.GroupNo = groupNo
            d.Lines.Add(ln)
        Next
    End Sub

    ''' <summary>
    ''' 相邻两列成带：两列的 Ord 归并成一条有序链，逐段补面。
    ''' 两侧都有这一段 → 两个三角成四边形；只有一侧有 → 把这侧收成一个点扇成三角，
    ''' 保证缺级处（某级被裁掉、桩口抬高）不会整条带被跳过而留出白洞。
    ''' </summary>
    Private Shared Sub AddColumnBand(d As Preview3DData, a As PlanColumn, b As PlanColumn,
                                     isFill As Boolean, groupNo As Integer)
        Dim merged As New SortedSet(Of Integer)(a.Pts.Keys)
        For Each k As Integer In b.Pts.Keys
            merged.Add(k)
        Next
        Dim list As List(Of Integer) = New List(Of Integer)(merged)
        For j As Integer = 0 To list.Count - 2
            Dim lo As Integer = list(j), hi As Integer = list(j + 1)
            Dim al As Boolean = a.Pts.ContainsKey(lo), ah As Boolean = a.Pts.ContainsKey(hi)
            Dim bl As Boolean = b.Pts.ContainsKey(lo), bh As Boolean = b.Pts.ContainsKey(hi)
            If al AndAlso ah AndAlso bl AndAlso bh Then
                AddPlanPreviewTri(d, a.Pts(lo), a.Pts(hi), b.Pts(hi), isFill, groupNo)
                AddPlanPreviewTri(d, a.Pts(lo), b.Pts(hi), b.Pts(lo), isFill, groupNo)
            ElseIf al AndAlso ah AndAlso (bl OrElse bh) Then
                AddPlanPreviewTri(d, a.Pts(lo), a.Pts(hi), If(bh, b.Pts(hi), b.Pts(lo)), isFill, groupNo)
            ElseIf bl AndAlso bh AndAlso (al OrElse ah) Then
                AddPlanPreviewTri(d, If(ah, a.Pts(hi), a.Pts(lo)), b.Pts(hi), b.Pts(lo), isFill, groupNo)
            End If
        Next
    End Sub

    ''' <summary>本段内的凸点：{桩号, X, Y} 三元组。</summary>
    Private Shared Function CornerList(g As Preview3DGroup) As List(Of Double())
        Dim out As New List(Of Double())()
        For Each nd As DesignLineNode In _designLine
            If nd.TurnKind <> "凸点" Then Continue For
            If nd.Station <= g.StartStation OrElse nd.Station >= g.EndStation Then Continue For
            out.Add(New Double() {nd.Station, nd.X, nd.Y})
        Next
        Return out
    End Function

    ''' <summary>
    ''' 把一个凸点区间从桩号列里换掉：区间 = 各偏距线在该转角处的拐点桩号范围（每级拐点桩号不同）。
    ''' useFan=True（圆角）：两端各取一列，中间按绕顶点的极坐标插值成扇形列；
    ''' useFan=False（斜角）：只插一列，取各线自己在顶点的折点——各级折点本就沿角平分线排开，
    ''' 这一列就是转角断面，两侧坡面在它上面相交成一条尖棱。
    ''' </summary>
    Private Shared Function InsertCornerBlock(cols As List(Of PlanColumn),
                                              pieces As SortedDictionary(Of Integer, List(Of PlanPiece)),
                                              design As List(Of Double()), cv As Double(),
                                              useFan As Boolean) As List(Of PlanColumn)
        Dim sc As Double = cv(0), vx As Double = cv(1), vy As Double = cv(2)
        ' 各线离顶点最近的折点即本级在该转角的拐点，其桩号定出区间
        Dim kmin As Double = Double.MaxValue, kmax As Double = Double.MinValue
        For Each ord As Integer In pieces.Keys
            For Each pc As PlanPiece In pieces(ord)
                Dim best As Double = Double.MaxValue, bs As Double = Double.NaN
                For Each p As Double() In pc.Pts
                    Dim d2 As Double = (p(1) - vx) ^ 2 + (p(2) - vy) ^ 2
                    If d2 < best Then best = d2 : bs = p(0)
                Next
                If Not Double.IsNaN(bs) Then
                    kmin = Math.Min(kmin, bs) : kmax = Math.Max(kmax, bs)
                End If
            Next
        Next
        If Double.IsNaN(kmin) Then Return cols

        Dim ia As Integer = -1, ib As Integer = -1
        For i As Integer = 0 To cols.Count - 1
            If cols(i).Sta < kmin - 1.0E-9 Then ia = i
        Next
        For i As Integer = 0 To cols.Count - 1
            If cols(i).Sta > kmax + 1.0E-9 Then ib = i : Exit For
        Next
        If ia < 0 OrElse ib < 0 OrElse ib <= ia Then Return cols

        Dim mid As List(Of PlanColumn)
        If useFan Then
            mid = FanColumns(cols(ia), cols(ib), vx, vy, DesignPointAt(design, sc)(3), PLAN_FAN_COLS)
        Else
            mid = New List(Of PlanColumn)()
            mid.Add(KernelColumn(pieces, design, sc, vx, vy))
        End If
        If mid.Count = 0 Then Return cols

        Dim keep As New List(Of PlanColumn)()
        For i As Integer = 0 To cols.Count - 1
            If i > ia AndAlso i < ib Then Continue For
            keep.Add(cols(i))
        Next
        keep.InsertRange(ia + 1, mid)
        Return keep
    End Function

    ''' <summary>斜角转角断面列：各级取自己在凸点处的折点（都落在角平分线上），0 号为纵线顶点。</summary>
    Private Shared Function KernelColumn(pieces As SortedDictionary(Of Integer, List(Of PlanPiece)),
                                         design As List(Of Double()), sc As Double,
                                         vx As Double, vy As Double) As PlanColumn
        Dim col As New PlanColumn()
        col.Sta = sc
        col.Pts.Add(0, DesignPointAt(design, sc))
        For Each ord As Integer In pieces.Keys
            Dim bestPt As Double() = Nothing, bestD As Double = Double.MaxValue
            For Each pc As PlanPiece In pieces(ord)
                For Each p As Double() In pc.Pts
                    Dim d2 As Double = (p(1) - vx) ^ 2 + (p(2) - vy) ^ 2
                    If d2 < bestD Then bestD = d2 : bestPt = p
                Next
            Next
            If bestPt IsNot Nothing Then col.Pts.Add(ord, bestPt)
        Next
        Return col
    End Function

    ''' <summary>凸点扇面：两端的同名 Ord 点绕顶点插值半径与方位，中间生成 count-1 列。</summary>
    Private Shared Function FanColumns(ca As PlanColumn, cb As PlanColumn, vx As Double, vy As Double,
                                       cz As Double, count As Integer) As List(Of PlanColumn)
        Dim out As New List(Of PlanColumn)()
        Dim ords As New List(Of Integer)()
        For Each k As Integer In ca.Pts.Keys
            If k = 0 Then Continue For
            If cb.Pts.ContainsKey(k) Then ords.Add(k)
        Next
        If ords.Count = 0 OrElse count < 2 Then Return out
        For n As Integer = 1 To count - 1
            Dim t As Double = n / CDbl(count)
            Dim col As New PlanColumn()
            col.Sta = ca.Sta + (cb.Sta - ca.Sta) * t
            col.Pts.Add(0, New Double() {col.Sta, vx, vy, cz})
            For Each k As Integer In ords
                Dim pa As Double() = ca.Pts(k), pb As Double() = cb.Pts(k)
                Dim ta As Double = Math.Atan2(pa(2) - vy, pa(1) - vx)
                Dim tb As Double = Math.Atan2(pb(2) - vy, pb(1) - vx)
                Dim d As Double = tb - ta
                Do While d > Math.PI : d -= 2.0 * Math.PI : Loop
                Do While d < -Math.PI : d += 2.0 * Math.PI : Loop
                Dim ra As Double = Math.Sqrt((pa(1) - vx) ^ 2 + (pa(2) - vy) ^ 2)
                Dim rb As Double = Math.Sqrt((pb(1) - vx) ^ 2 + (pb(2) - vy) ^ 2)
                Dim th As Double = ta + d * t
                Dim rr As Double = ra + (rb - ra) * t
                col.Pts.Add(k, New Double() {col.Sta, vx + rr * Math.Cos(th), vy + rr * Math.Sin(th),
                                             pa(3) + (pb(3) - pa(3)) * t})
            Next
            out.Add(col)
        Next
        Return out
    End Function

    ''' <summary>一列断面点 → PreviewProfile：沿设计点到最外点的方向取偏距，链里按 Ord 升序。</summary>
    Private Shared Sub AddPlanProfile(d As Preview3DData, col As PlanColumn, g As Preview3DGroup)
        If col.Pts.Count < 2 OrElse Not col.Pts.ContainsKey(0) Then Return
        Dim p0 As Double() = col.Pts(0)
        Dim outer As Double() = p0
        For Each p As Double() In col.Pts.Values
            outer = p
        Next
        Dim dx As Double = outer(1) - p0(1), dy As Double = outer(2) - p0(2)
        Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
        If len <= 1.0E-6 Then Return
        dx /= len : dy /= len

        Dim pf As New PreviewProfile()
        pf.Station = col.Sta : pf.GroupNo = g.No : pf.IsFill = g.IsFill
        pf.X = p0(1) : pf.Y = p0(2) : pf.DesignZ = p0(3)
        pf.DirX = dx : pf.DirY = dy
        For Each kv As KeyValuePair(Of Integer, Double()) In col.Pts
            Dim p As Double() = kv.Value
            pf.Chain.Add(New Double() {(p(1) - p0(1)) * dx + (p(2) - p0(2)) * dy, p(3)})
        Next
        pf.ToeZ = If(col.Pts.ContainsKey(PLAN_ORD_TOE), col.Pts(PLAN_ORD_TOE)(3), Double.NaN)
        d.Profiles.Add(pf)
    End Sub

    ''' <summary>按桩号排序的临时视图（不改原节点顺序）。</summary>
    Private Shared Function ByStation(pts As List(Of Double())) As List(Of Double())
        Dim copy As New List(Of Double())(pts)
        copy.Sort(Function(a, b) a(0).CompareTo(b(0)))
        Return copy
    End Function

    ''' <summary>片内按桩号线性插值取点 {s, X, Y, Z}；越界夹到端部。</summary>
    Private Shared Function PlanRowAt(pts As List(Of Double()), s As Double) As Double()
        Dim n As Integer = pts.Count
        If s <= pts(0)(0) Then Return pts(0)
        If s >= pts(n - 1)(0) Then Return pts(n - 1)
        For i As Integer = 0 To n - 2
            Dim s0 As Double = pts(i)(0), s1 As Double = pts(i + 1)(0)
            If s1 - s0 <= 1.0E-12 Then Continue For
            If s <= s1 Then
                Dim t As Double = (s - s0) / (s1 - s0)
                Return New Double() {s,
                                     pts(i)(1) + (pts(i + 1)(1) - pts(i)(1)) * t,
                                     pts(i)(2) + (pts(i + 1)(2) - pts(i)(2)) * t,
                                     pts(i)(3) + (pts(i + 1)(3) - pts(i)(3)) * t}
            End If
        Next
        Return pts(n - 1)
    End Function
    ''' <summary>列里的三个点 {桩号, X, Y, Z} 成一个三角：XYZ 取下标 1/2/3，0 是桩号只作索引。</summary>
    Private Shared Sub AddPlanPreviewTri(d As Preview3DData, p0 As Double(), p1 As Double(), p2 As Double(),
                                         isFill As Boolean, groupNo As Integer)
        Dim ux As Double = p1(1) - p0(1), uy As Double = p1(2) - p0(2), uz As Double = p1(3) - p0(3)
        Dim vx As Double = p2(1) - p0(1), vy As Double = p2(2) - p0(2), vz As Double = p2(3) - p0(3)
        Dim cx As Double = uy * vz - uz * vy
        Dim cy As Double = uz * vx - ux * vz
        Dim cz As Double = ux * vy - uy * vx
        If Math.Sqrt(cx * cx + cy * cy + cz * cz) < 1.0E-4 Then Return
        Dim t As New Preview3DTri()
        t.X0 = p0(1) : t.Y0 = p0(2) : t.Z0 = p0(3)
        t.X1 = p1(1) : t.Y1 = p1(2) : t.Z1 = p1(3)
        t.X2 = p2(1) : t.Y2 = p2(2) : t.Z2 = p2(3)
        t.IsFill = isFill : t.GroupNo = groupNo
        d.Tris.Add(t)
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

    ' ================= 节点表读取（立面 / 三维共用）=================
    ''' <summary>按「GroupNo|Kind|Level|Fill|LineNo」分组，组内按 PtNo 排序；顺序稳定便于叠放。</summary>
    Private Shared Function PlanLineGroups() As Dictionary(Of String, List(Of System.Data.DataRow))
        Dim lines As New Dictionary(Of String, List(Of System.Data.DataRow))()
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            Dim key As String = CStr(r("GroupNo")) & "|" & CStr(r("Kind")) & "|" & CStr(r("Level")) &
                                "|" & CStr(r("Fill")) & "|" & CStr(r("LineNo"))
            If Not lines.ContainsKey(key) Then lines.Add(key, New List(Of System.Data.DataRow)())
            lines(key).Add(r)
        Next
        For Each kv As KeyValuePair(Of String, List(Of System.Data.DataRow)) In lines
            kv.Value.Sort(Function(a, b) CInt(a("PtNo")).CompareTo(CInt(b("PtNo"))))
        Next
        Return lines
    End Function

    ''' <summary>线的颜色：设计线随层(2)，挖方洋红，填方青。</summary>
    Private Shared Function PlanLineAci(row As System.Data.DataRow) As Integer
        If CStr(row("Kind")) = "Design" Then Return 2
        Return If(CBool(row("Fill")), FILL_ACI, CUT_ACI)
    End Function

    ' ================= 偏距线落图 =================

    ''' <summary>
    ''' 一条偏距线：外推 → 赋 Z → 按裁剪框裁 → 截出新点补 Z → 落图 + 写节点表。
    ''' 返回落图的段数。
    ''' </summary>
    Private Function DrawOffsetRuns(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                    basePath As PathD, offset As Double, sideSign As Integer, joinType As JoinType,
                                    ring As PathD, isCut As Boolean, drop As Double,
                                    path As PathD, axis As Double(), nodeZ As Double(),
                                    kind As String, level As Integer, ord As Integer,
                                    groupNo As Integer, ByRef lineNo As Integer) As Integer
        Dim cnt As Integer = 0
        Dim isMiter As Boolean = (joinType = JoinType.Miter)
        For Each seg As PathD In OneSideOffset(basePath, offset, sideSign, joinType)
            Dim srcPts As List(Of Point2d) = PathToPts(seg)
            Dim srcZ As Double() = LineZ(srcPts, isCut, drop, offset, isMiter, path, axis, nodeZ)
            Dim one As New List(Of PathD)()
            one.Add(seg)
            For Each run As PathD In ClipRuns(one, ring)
                Dim runPts As List(Of Point2d) = PathToPts(run)
                If runPts.Count < 2 Then Continue For
                Dim runZ(runPts.Count - 1) As Double
                Dim runSta(runPts.Count - 1) As Double
                For k As Integer = 0 To runPts.Count - 1
                    runZ(k) = ZOnLine(runPts(k), srcPts, srcZ)
                    runSta(k) = StationOf(runPts(k), path, offset, isMiter)
                Next
                AddPlanPolyline(tr, btr, layerId, runPts, If(isCut, CUT_ACI, FILL_ACI))
                lineNo += 1
                AddPlanNodes(kind, level, isCut, lineNo, runPts, runZ, runSta, groupNo, ord)
                cnt += 1
            Next
        Next
        Return cnt
    End Function

    ' ================= 高程（Z）计算 =================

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

    ''' <summary>
    ''' 偏距线逐点赋 Z：投影回设计纵线取 z0 → 挖方加 Σh、填方减 Σh。
    ''' 转角区的点由 StationOf 归并到节点桩号，转角断面高程为定值。
    ''' 符号口径与 SlopeParams.ProfileZ 一致：挖方外升（+1），填方外降（-1）。
    ''' </summary>
    Private Shared Function LineZ(pts As List(Of Point2d), isCut As Boolean, drop As Double, off As Double,
                                  isMiter As Boolean, path As PathD, axis As Double(), nodeZ As Double()) As Double()
        Dim n As Integer = pts.Count
        Dim sta(n - 1) As Double, z0(n - 1) As Double
        For i As Integer = 0 To n - 1
            sta(i) = StationOf(pts(i), path, off, isMiter)
            z0(i) = DesignZAt(sta(i), axis, nodeZ)
        Next
        Dim sgn As Double = If(isCut, 1.0, -1.0)
        Dim zs(n - 1) As Double
        For i As Integer = 0 To n - 1
            zs(i) = z0(i) + sgn * drop
        Next
        Return zs
    End Function

    ''' <summary>点在参考折线（带 Z）上按最近线段的段内参数线性插值 Z。用于裁剪新点补 Z。</summary>
    Private Shared Function ZOnLine(p As Point2d, pts As List(Of Point2d), zs As Double()) As Double
        Dim bestGap As Double = Double.MaxValue
        Dim bestZ As Double = zs(0)
        For i As Integer = 0 To pts.Count - 2
            Dim dx As Double = pts(i + 1).X - pts(i).X, dy As Double = pts(i + 1).Y - pts(i).Y
            Dim len2 As Double = dx * dx + dy * dy
            If len2 < 1.0E-12 Then Continue For
            Dim t As Double = ((p.X - pts(i).X) * dx + (p.Y - pts(i).Y) * dy) / len2
            If t < 0.0 Then t = 0.0
            If t > 1.0 Then t = 1.0
            Dim gap As Double = (p.X - pts(i).X - dx * t) ^ 2 + (p.Y - pts(i).Y - dy * t) ^ 2
            If gap < bestGap Then
                bestGap = gap
                bestZ = zs(i) + (zs(i + 1) - zs(i)) * t
            End If
        Next
        Return bestZ
    End Function

    ''' <summary>
    ''' 点在设计纵线上的桩号（沿线累计距离）。
    ''' 转角区的点统一取转折节点的桩号：锥 = 节点两侧段方向所夹的角，半径 = 本级转角长度
    ''' （圆角为偏距本身，斜角为偏距/sin(半角)，不超过斜角限值），只有落在锥内且在该半径内
    ''' 才算转角点。锥外的点按最近垂足取。
    ''' off 为该线的偏距(m)，isMiter 表示斜角连接；设计线自身传 off=0（不参与归并）。
    ''' </summary>
    Private Shared Function StationOf(p As Point2d, path As PathD, off As Double, isMiter As Boolean) As Double
        Dim n As Integer = path.Count
        Dim nodeSta(n - 1) As Double
        Dim bestGap As Double = Double.MaxValue, bestSta As Double = 0.0, acc As Double = 0.0
        For i As Integer = 0 To n - 2
            nodeSta(i) = acc
            Dim ax As Double = path(i).x, ay As Double = path(i).y
            Dim dx As Double = path(i + 1).x - ax, dy As Double = path(i + 1).y - ay
            Dim len2 As Double = dx * dx + dy * dy
            If len2 < 1.0E-12 Then Continue For
            Dim len As Double = Math.Sqrt(len2)
            Dim t As Double = ((p.X - ax) * dx + (p.Y - ay) * dy) / len2
            If t < 0.0 Then t = 0.0
            If t > 1.0 Then t = 1.0
            Dim gap As Double = Math.Sqrt((p.X - ax - dx * t) ^ 2 + (p.Y - ay - dy * t) ^ 2)
            If gap < bestGap Then bestGap = gap : bestSta = acc + len * t
            acc += len
        Next
        nodeSta(n - 1) = acc
        If off <= 1.0E-6 Then Return bestSta

        Dim hit As Double = Double.NaN, hitD As Double = Double.MaxValue
        For i As Integer = 1 To n - 2
            Dim vx As Double = path(i).x, vy As Double = path(i).y
            Dim px As Double = p.X - vx, py As Double = p.Y - vy
            Dim d As Double = Math.Sqrt(px * px + py * py)
            If d >= hitD Then Continue For
            Dim ax As Double = path(i - 1).x - vx, ay As Double = path(i - 1).y - vy
            Dim bx As Double = path(i + 1).x - vx, by As Double = path(i + 1).y - vy
            Dim la As Double = Math.Sqrt(ax * ax + ay * ay), lb As Double = Math.Sqrt(bx * bx + by * by)
            If la < 1.0E-9 OrElse lb < 1.0E-9 Then Continue For
            ax /= la : ay /= la : bx /= lb : by /= lb
            Dim sinH As Double = Math.Sqrt(Math.Max(0.0, (1.0 - (ax * bx + ay * by)) * 0.5))
            If sinH < 0.05 Then Continue For      ' 近似直线：锥退化成一条缝，不归并
            Dim lim As Double = If(isMiter, Math.Min(off / sinH, PLAN_MITER_LIMIT * off), off)
            If d > lim + PLAN_STATION_TIE Then Continue For
            If px * ax + py * ay < -PLAN_STATION_TIE OrElse px * bx + py * by < -PLAN_STATION_TIE Then Continue For
            hit = nodeSta(i) : hitD = d
        Next
        Return If(Double.IsNaN(hit), bestSta, hit)
    End Function

    ''' <summary>按桩号取设计高程。</summary>
    Private Shared Function PathZ(axis As Double(), nodeZ As Double(), sta As Double()) As Double()
        Dim zs(sta.Length - 1) As Double
        For i As Integer = 0 To sta.Length - 1
            zs(i) = DesignZAt(sta(i), axis, nodeZ)
        Next
        Return zs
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
    ''' dt_plan_node：Kind(Design/Slope/Berme/Toe) / Level / Fill / GroupNo / Ord / LineNo / PtNo / Station / X / Y / Z。
    ''' Ord 为断面内的行序（0=设计线、2j-1=第 j 级边坡、2j=第 j 级马道、999=坡口线），三维成带按 Ord 递进配对。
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
        dt.Columns.Add("Station", GetType(Double))
        dt.Columns.Add("X", GetType(Double))
        dt.Columns.Add("Y", GetType(Double))
        dt.Columns.Add("Z", GetType(Double))
        Return dt
    End Function

    ''' <summary>把一条线的节点（桩号 + XY + Z）写入 dt_plan_node。</summary>
    Private Shared Sub AddPlanNodes(kind As String, level As Integer, isFill As Boolean, lineNo As Integer,
                                    pts As List(Of Point2d), zs As Double(), sta As Double(),
                                    groupNo As Integer, ord As Integer)
        If _planNodesDt Is Nothing OrElse pts Is Nothing Then Return
        For i As Integer = 0 To pts.Count - 1
            _planNodesDt.Rows.Add(kind, level, isFill, groupNo, ord, lineNo, i, sta(i), pts(i).X, pts(i).Y, zs(i))
        Next
    End Sub

    ' ================= 诊断导出（xlsx）=================

    ''' <summary>dt_plan_column：三维预览每一列断面点的 Ord 清单与各点 Z，用来核对列是否缺级。</summary>
    Private Shared Function NewPlanColTable() As System.Data.DataTable
        Dim dt As New System.Data.DataTable("dt_plan_column")
        dt.Columns.Add("GroupNo", GetType(Integer))
        dt.Columns.Add("名称", GetType(String))
        dt.Columns.Add("类型", GetType(String))
        dt.Columns.Add("Station", GetType(Double))
        dt.Columns.Add("点数", GetType(Integer))
        dt.Columns.Add("Ord清单", GetType(String))
        dt.Columns.Add("Z清单", GetType(String))
        Return dt
    End Function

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
    ''' wfpplan 结束时导出诊断 xlsx：段表 / 节点表 / 断面列 / 三维三角。
    ''' 手上有这张表就能离线判断三维为什么空、哪一段哪一列缺级，不必靠猜。
    ''' </summary>
    Private Function ExportPlanXlsx(db As Database) As String
        If _planNodesDt Is Nothing OrElse _planNodesDt.Rows.Count = 0 Then Return ""
        Dim data As Preview3DData = BuildPlanPreviewData()
        Dim ds As New System.Data.DataSet("plan_offset")
        Dim names As New ArrayList()

        Dim dtInfo As System.Data.DataTable = NewPlanSheet(ds, names, "汇总", New String() {"项目", "值"})
        dtInfo.Rows.Add("导出时间", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
        dtInfo.Rows.Add("图纸文件", If(db Is Nothing, "", db.Filename))
        dtInfo.Rows.Add("边坡段数", _plan3dGroups.Count)
        dtInfo.Rows.Add("节点行数", _planNodesDt.Rows.Count)
        dtInfo.Rows.Add("断面列数", If(_planColsDt Is Nothing, 0, _planColsDt.Rows.Count))
        If data IsNot Nothing Then
            dtInfo.Rows.Add("三角数", data.Tris.Count)
            dtInfo.Rows.Add("结构线段数", data.Lines.Count)
            dtInfo.Rows.Add("剖面数", data.Profiles.Count)
            dtInfo.Rows.Add("中心X", data.Center(0)) : dtInfo.Rows.Add("中心Y", data.Center(1))
            dtInfo.Rows.Add("中心Z", data.Center(2)) : dtInfo.Rows.Add("半径", data.Radius)
            dtInfo.Rows.Add("主轴方位(°)", data.MainAngleDeg)
        End If

        Dim dtGrp As System.Data.DataTable = NewPlanSheet(ds, names, "dt_slope_group",
            New String() {"段号", "名称", "类型", "起始桩号", "终止桩号", "三角数", "结构线段", "剖面数", "Ord清单"})
        For Each g As Preview3DGroup In _plan3dGroups
            Dim tc As Integer = 0, lc As Integer = 0, fc As Integer = 0
            If data IsNot Nothing Then
                For Each t As Preview3DTri In data.Tris
                    If t.GroupNo = g.No Then tc += 1
                Next
                For Each ln As Preview3DLine In data.Lines
                    If ln.GroupNo = g.No Then lc += 1
                Next
                For Each pf As PreviewProfile In data.Profiles
                    If pf.GroupNo = g.No Then fc += 1
                Next
            End If
            dtGrp.Rows.Add(g.No, g.Name, If(g.IsFill, "填方", "挖方"), g.StartStation, g.EndStation,
                           tc, lc, fc, PlanOrdSummary(g.No))
        Next

        Dim dtNd As System.Data.DataTable = NewPlanSheet(ds, names, "dt_plan_node",
            New String() {"Kind", "Level", "Fill", "GroupNo", "Ord", "LineNo", "PtNo", "Station", "X", "Y", "Z"})
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            dtNd.Rows.Add(r("Kind"), r("Level"), r("Fill"), r("GroupNo"), r("Ord"), r("LineNo"),
                          r("PtNo"), r("Station"), r("X"), r("Y"), r("Z"))
        Next

        If _planColsDt IsNot Nothing Then
            Dim dtCol As System.Data.DataTable = NewPlanSheet(ds, names, "dt_plan_column",
                New String() {"GroupNo", "名称", "类型", "Station", "点数", "Ord清单", "Z清单"})
            For Each r As System.Data.DataRow In _planColsDt.Rows
                dtCol.Rows.Add(r(0), r(1), r(2), r(3), r(4), r(5), r(6))
            Next
        End If

        If data IsNot Nothing AndAlso data.Tris.Count > 0 Then
            Dim dtTri As System.Data.DataTable = NewPlanSheet(ds, names, "dt_preview_tri",
                New String() {"GroupNo", "Fill", "X0", "Y0", "Z0", "X1", "Y1", "Z1", "X2", "Y2", "Z2"})
            For Each t As Preview3DTri In data.Tris
                dtTri.Rows.Add(t.GroupNo, t.IsFill, t.X0, t.Y0, t.Z0, t.X1, t.Y1, t.Z1, t.X2, t.Y2, t.Z2)
            Next
        End If

        Dim dir As String = If(String.IsNullOrEmpty(db.Filename),
                               Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                               System.IO.Path.GetDirectoryName(db.Filename))
        Dim path As String = System.IO.Path.Combine(dir, "偏距法三维预览数据_" & DateTime.Now.ToString("yyyyMMdd_HHmmss") & ".xlsx")
        If Export_dataset_to_excel(ds, path, names) Then Return path
        Return ""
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

    ''' <summary>二维多段线落图：跳过重合点，颜色按调用方给定。</summary>
    Private Shared Sub AddPlanPolyline(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                       pts As List(Of Point2d), aci As Integer)
        If pts Is Nothing OrElse pts.Count < 2 Then Return
        Dim pl As New Polyline()
        Dim k As Integer = 0
        For Each p As Point2d In pts
            If k > 0 Then
                Dim last As Point2d = pl.GetPoint2dAt(k - 1)
                If Math.Abs(last.X - p.X) < 1E-6 AndAlso Math.Abs(last.Y - p.Y) < 1E-6 Then Continue For
            End If
            pl.AddVertexAt(k, p, 0.0, 0.0, 0.0)
            k += 1
        Next
        If k < 2 Then Return
        pl.LayerId = layerId
        pl.ColorIndex = aci
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

End Class
