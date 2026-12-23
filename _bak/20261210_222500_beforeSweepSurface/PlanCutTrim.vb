Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports Clipper2Lib

''' <summary>
''' 命令 wfpplantrim：挖填截断法放坡（不计算坡口线）。
''' 流程：
'''   ① 求填挖零点，按零点把设计纵线切成段，建 dt_slope_group（挖/填各自编号、各自一组）；
'''   ② 每段只按自己的参数做 Clipper 偏移，第一次赋 Z = 设计纵线插值 ± 累计坡深；
'''   ③ 按数模截断：挖方段删「数模以上」（坡面高于地面）的部分，
'''      填方段删「数模以下」（坡面低于地面）的部分，穿地面处插断点；
'''   ④ 截断点按同一套放坡参数再赋 Z（与第一次同法），落图并标注数模 Z / 坡面 Z。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const CUT_STEP As Double = 1.0         ' 偏移线加密步长(m)，用于找与地面的交点
    Private Const CUT_EDGE_TOL As Double = 0.05    ' 判定「是否落在交地点」的容差(m)

    ''' <summary>一条被数模截断后的偏移线：平面点、各点 Z、各点桩号。</summary>
    Private Class CutRun
        Public Pts As New List(Of Point2d)()
        Public Zs As New List(Of Double)()
        Public Sta As New List(Of Double)()
    End Class

    ''' <summary>截断法放坡的公共准备结果（wfpplantrim / wfpplantrimtoe 共用）。</summary>
    Private Class TrimContext
        ''' <summary>设计纵线全部节点（含重复点，供高程读取与桩号轴）。</summary>
        Public Verts As New List(Of Point3d)()
        ''' <summary>各节点设计高程。</summary>
        Public NodeZ As Double() = New Double() {}
        ''' <summary>去重后的平面路径（Clipper 偏移用）。</summary>
        Public Path As New PathD()
        ''' <summary>平面路径每个点对应的节点序号（与 Path 一一对应，取高程用）。</summary>
        Public PathIdx As New List(Of Integer)()
        ''' <summary>桩号轴（StationAxis 结果）。</summary>
        Public Axis As Double() = New Double() {}
        ''' <summary>平面路径各点的设计高程。</summary>
        Public AxisZ As New List(Of Double)()
        ''' <summary>按填挖零点切出的边坡段。</summary>
        Public Groups As List(Of SlopeGroup) = Nothing
        ''' <summary>放坡参数。</summary>
        Public Par As SlopeParams = Nothing
        ''' <summary>放坡侧带符号方向：右侧 -1、左侧 +1。</summary>
        Public SideSign As Integer = 1
        ''' <summary>凸角转折方式：斜接 Miter / 圆角 Round。</summary>
        Public JoinType As JoinType = JoinType.Round
    End Class

    ''' <summary>
    ''' 准备阶段：设计纵线 → 设计高程 → 数模 → 填挖零点分段 → 放坡方向 → 放坡参数。
    ''' 取消或数据不足返回 False，错误信息直接写命令栏。
    ''' </summary>
    Private Function PrepareTrim(doc As Document, ed As Editor, ByRef ctx As TrimContext) As Boolean
        ctx = New TrimContext()
        Dim db As Database = doc.Database

        ' 1. 设计纵线
        Dim lineId As ObjectId
        If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return False
        Dim pl As Polyline = ReadPolyline(db, lineId)
        If pl Is Nothing OrElse pl.NumberOfVertices < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
            Return False
        End If
        For i As Integer = 0 To pl.NumberOfVertices - 1
            Dim p As Point3d = pl.GetPoint3dAt(i)
            ctx.Verts.Add(p)
            If ctx.Path.Count = 0 OrElse Math.Abs(ctx.Path(ctx.Path.Count - 1).x - p.X) > 1E-6 OrElse
               Math.Abs(ctx.Path(ctx.Path.Count - 1).y - p.Y) > 1E-6 Then
                ctx.Path.Add(New PointD(p.X, p.Y))
                ctx.PathIdx.Add(i)
            End If
        Next

        ' 2. 设计高程 + 桩号轴
        Dim nodeZ(ctx.Verts.Count - 1) As Double
        Dim zErr As String = ""
        If Not Command_HwSlope.TryReadNodeZ(db, lineId, ctx.Verts.Count, nodeZ, zErr) Then
            ed.WriteMessage(vbLf & prefix_name & "未读到有效设计高程：" & zErr)
            Return False
        End If
        ctx.NodeZ = nodeZ
        ctx.Axis = StationAxis(ctx.Verts)
        For Each k As Integer In ctx.PathIdx
            ctx.AxisZ.Add(nodeZ(k))
        Next

        ' 3. 数模 + 零点分段
        Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，命令退出。")
            Return False
        End If
        _model = model
        BuildDesignLineTable(ctx.Verts, ctx.NodeZ)
        Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(ctx.Verts, ctx.NodeZ)
        Dim badZero As Double = FirstZeroOnTurn(ctx.Verts, zeros, _sideLeft)
        If Not Double.IsNaN(badZero) Then
            System.Windows.Forms.MessageBox.Show(
                "填挖交界零点落在设计纵线的平面转折点（凸点或凹点）上，桩号 " &
                StationHelper.FormatStation(CDec(badZero)) & "。" & vbCrLf & vbCrLf &
                "该处桩号无法唯一确定性质，请先调整设计纵线或设计高程，再重新运行。",
                "挖填截断法放坡 - 桩号性质冲突", System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Warning)
            Return False
        End If
        ctx.Groups = BuildSlopeGroups(ctx.Verts, ctx.NodeZ, zeros)
        _groups = ctx.Groups

        ' 4. 放坡方向 + 参数
        Dim rightSide As Boolean = PromptHelper.GetBinaryChoice(ed, "放坡方向（相对设计纵线前进方向）", "右侧", "左侧")
        _sideLeft = Not rightSide
        Dim designNodes As New List(Of DesignNode)()
        For i As Integer = 0 To ctx.Verts.Count - 1
            designNodes.Add(New DesignNode(ctx.Verts(i).X, ctx.Verts(i).Y, ctx.NodeZ(i)))
        Next
        Dim par As SlopeParams = Nothing
        Using f As New Form_SlopeParams(db, designNodes, lineId)
            Dim dr As System.Windows.Forms.DialogResult
            Try
                dr = Application.ShowModalDialog(f)
            Catch
                dr = f.ShowDialog()
            End Try
            If dr <> System.Windows.Forms.DialogResult.OK OrElse f.ResultParams Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "已取消，未进行偏移。")
                Return False
            End If
            par = f.ResultParams
        End Using
        ctx.Par = par
        _par = par
        ctx.SideSign = If(rightSide, -1, 1)
        ctx.JoinType = If(par.ConvexMiter, JoinType.Miter, JoinType.Round)
        Return True
    End Function

    ''' <summary>绘制马道（原「放坡平面图（挖填截断法）」）：按放坡参数做平面分段偏移，只用数模截断，不连坡口线。
    ''' 挖/填参数各自按边坡段区间生效；输出各级马道线、边坡线、设计纵线与截断端高程标注。</summary>
    <CommandMethod("wfpplantrim")>
    Public Sub DrawPlanCutTrim()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制马道 wfpplantrim（按数模截断偏移线，不连坡口线）")

        Dim ctx As TrimContext = Nothing
        If Not PrepareTrim(doc, ed, ctx) Then Return
        Dim path As PathD = ctx.Path
        Dim axis As Double() = ctx.Axis
        Dim nodeZ As Double() = ctx.NodeZ
        Dim axisZ As List(Of Double) = ctx.AxisZ
        Dim par As SlopeParams = ctx.Par
        Dim joinType As JoinType = ctx.JoinType
        Dim sideSign As Integer = ctx.SideSign

        ' 5. 分段偏移 + 截断 + 落图
        _planNodesDt = NewPlanNodeTable()
        _planGroupDt = NewPlanGroupTable()
        _planToeDt = NewPlanToeTable()
        _badCornerZ.Clear()
        Dim lineNo As Integer = 0, segCnt As Integer = 0, cutCnt As Integer = 0, dropped As Integer = 0
        Dim fillNo As Integer = 0, cutNo As Integer = 0

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            XDataHelper.EnsureRegApp(db, tr, PLAN_XDATA_APP)
            Dim idTop As ObjectId = TextHelper.EnsureLayer(db, tr, PLAN_LAYER_TOP, 2)

            For Each g As SlopeGroup In _groups
                Dim isCut As Boolean = Not g.IsFill
                If isCut AndAlso Not par.DoCut Then Continue For
                If Not isCut AndAlso Not par.DoFill Then Continue For
                ' 每段只在自己的桩号区间、用自己的参数偏移，互不混用
                Dim basePath As PathD = SubPathByStation(path, g.StartStation, g.EndStation)
                If basePath.Count < 2 Then Continue For
                segCnt += 1
                Dim typeNo As Integer
                If g.IsFill Then
                    fillNo += 1 : typeNo = fillNo
                Else
                    cutNo += 1 : typeNo = cutNo
                End If
                Dim gCode As String = If(g.IsFill, "T", "W") & typeNo
                Dim z0 As Double = DesignZAt(g.StartStation, axis, nodeZ)
                Dim z1 As Double = DesignZAt(g.EndStation, axis, nodeZ)
                Dim len2d As Double = Math.Max(0.0, g.EndStation - g.StartStation)
                _planGroupDt.Rows.Add(g.No, typeNo, gCode, If(isCut, "挖方", "填方"),
                                      g.StartStation, g.EndStation,
                                      basePath(0).x, basePath(0).y,
                                      basePath(basePath.Count - 1).x, basePath(basePath.Count - 1).y,
                                      Math.Sqrt(len2d * len2d + (z1 - z0) * (z1 - z0)),
                                      par.CountOf(isCut))

                ' 设计纵线按填挖分界成段：本段单独一条三维多段线，节点 Z 取本段设计高程
                Dim dPts As List(Of Point2d) = PathToPts(basePath)
                Dim dZ(dPts.Count - 1) As Double
                Dim dSta(dPts.Count - 1) As Double
                For i As Integer = 0 To dPts.Count - 1
                    dZ(i) = AxisZAt(path, axisZ, dPts(i).X, dPts(i).Y)
                    dSta(i) = PathLenAt(path, dPts(i).X, dPts(i).Y)
                Next
                lineNo += 1
                AddPlanPolyline(tr, btr, idTop, dPts, If(isCut, CUT_ACI, FILL_ACI), dZ, 0.0,
                                New Integer() {g.No, 0, 0, PLAN_KIND_DESIGN, If(isCut, 0, 1), lineNo})
                AddPlanNodes("Design", 0, g.IsFill, lineNo, dPts, dZ, dSta, g.No, 0)

                ed.WriteMessage(vbLf & prefix_name & "边坡 " & gCode & If(isCut, "（挖方）", "（填方）") &
                                " 桩号 " & g.StartStation.ToString("F1") & "~" & g.EndStation.ToString("F1") &
                                "，采用" & If(isCut, "挖方", "填方") & "参数：" & SideParamText(par, isCut) & "。")

                Dim lastOffset As Double = 0.0
                For j As Integer = 1 To par.CountOf(isCut)
                    Dim drop As Double = SlopeDrop(par, isCut, j)
                    Dim rTop As Double = par.TopO(isCut, j, 1.0)
                    If Math.Abs(rTop - lastOffset) > 1E-6 Then
                        Dim layerId As ObjectId = LevelLayer(db, tr, gCode, "边坡", j)
                        DrawCutLevel(tr, btr, layerId, basePath, rTop, sideSign, joinType,
                                     path, axisZ, isCut, drop, g.No, "Slope", j, 2 * j - 1, lineNo, cutCnt, dropped)
                        lastOffset = rTop
                    End If
                    Dim rBerme As Double = par.BermO(isCut, j, 1.0)
                    If rBerme > 1E-6 Then
                        Dim layerId As ObjectId = LevelLayer(db, tr, gCode, "马道", j)
                        DrawCutLevel(tr, btr, layerId, basePath, rBerme, sideSign, joinType,
                                     path, axisZ, isCut, drop, g.No, "Berme", j, 2 * j, lineNo, cutCnt, dropped)
                        lastOffset = rBerme
                    End If
                Next
            Next
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "绘制马道完成：边坡段 " & segCnt & "，保留线段 " & cutCnt &
                        " 段，按数模删掉 " & dropped & " 个点（挖方删数模以上、填方删数模以下）。")
        ed.WriteMessage(vbLf & prefix_name & "节点表 dt_plan_node：" & _planNodesDt.Rows.Count & " 个节点。")
    End Sub


    ''' <summary>一级（坡面或马道）：偏移 → 按参数赋 Z → 按数模截断 → 截断点再赋 Z → 落图。</summary>
    Private Sub DrawCutLevel(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                             basePath As PathD, offset As Double, sideSign As Integer, joinType As JoinType,
                             path As PathD, axisZ As List(Of Double), isCut As Boolean, drop As Double,
                             groupNo As Integer, kind As String, level As Integer, ord As Integer,
                             ByRef lineNo As Integer, ByRef cutCnt As Integer, ByRef dropped As Integer)
        Dim sgn As Double = If(isCut, 1.0, -1.0)
        For Each seg As PathD In OneSideOffset(basePath, offset, sideSign, joinType)
            For Each run As CutRun In BuildCutRuns(seg, path, axisZ, sgn, drop, isCut, dropped, offset)
                If run.Pts.Count < 2 Then Continue For
                lineNo += 1
                AddPlanPolyline(tr, btr, layerId, run.Pts, If(isCut, CUT_ACI, FILL_ACI), run.Zs.ToArray(), 0.0,
                                New Integer() {groupNo, ord, level, If(kind = "Berme", PLAN_KIND_BERME, PLAN_KIND_SLOPE),
                                               If(isCut, 0, 1), lineNo})
                AddPlanNodes(kind, level, Not isCut, lineNo, run.Pts, run.Zs.ToArray(), run.Sta.ToArray(), groupNo, ord)
                AnnotateCutEnds(btr, tr, seg, run, If(isCut, CUT_ACI, FILL_ACI))
                cutCnt += 1
            Next
        Next
    End Sub

    ''' <summary>
    ''' 按数模截断一条偏移线：挖方保留坡面在数模以下、填方保留坡面在数模以上；
    ''' 穿过地面的地方二分求交点并把断点按同一套参数重新赋 Z。
    ''' offset 为该级偏移量：圆角（圆弧过渡）在折点处的圆弧各点 z 保持不变，靠它识别圆弧点。
    ''' </summary>
    Private Function BuildCutRuns(seg As PathD, path As PathD, axisZ As List(Of Double),
                                  sgn As Double, drop As Double, isCut As Boolean,
                                  ByRef dropped As Integer, Optional offset As Double = 0.0) As List(Of CutRun)
        Dim res As New List(Of CutRun)()
        If seg Is Nothing OrElse seg.Count < 2 Then Return res

        ' 加密：偏移线节点很稀（只有纵线拐角），必须按 CUT_STEP 采成密点才能与地面求交
        Dim dens As New List(Of Point2d)()
        For i As Integer = 0 To seg.Count - 2
            Dim a As PointD = seg(i), b As PointD = seg(i + 1)
            Dim n As Integer = Math.Max(1, CInt(Math.Ceiling(Math.Sqrt((b.x - a.x) ^ 2 + (b.y - a.y) ^ 2) / CUT_STEP)))
            For k As Integer = 0 To n - 1
                Dim t As Double = k / CDbl(n)
                dens.Add(New Point2d(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t))
            Next
        Next
        dens.Add(New Point2d(seg(seg.Count - 1).x, seg(seg.Count - 1).y))

        ' 逐点判定：True = 该点在放坡有效一侧（保留）
        Dim zs(dens.Count - 1) As Double
        Dim keep(dens.Count - 1) As Boolean
        For k As Integer = 0 To dens.Count - 1
            zs(k) = OffsetZAt(path, axisZ, dens(k).X, dens(k).Y, offset, sgn, drop)
            Dim g As Double? = _model.ElevateAtD(dens(k).X, dens(k).Y)
            keep(k) = If(Not g.HasValue, True,
                         If(isCut, zs(k) <= g.Value, zs(k) >= g.Value))
        Next

        ' 连续保留点成段，段头段尾补上穿地面交点
        Dim k0 As Integer = 0
        While k0 < dens.Count
            If Not keep(k0) Then
                dropped += 1
                k0 += 1
                Continue While
            End If
            Dim k1 As Integer = k0
            While k1 + 1 < dens.Count AndAlso keep(k1 + 1)
                k1 += 1
            End While
            Dim run As New CutRun()
            If k0 > 0 AndAlso Not keep(k0 - 1) Then AddCutPoint(run, dens(k0 - 1), dens(k0), path, axisZ, sgn, drop)
            For k As Integer = k0 To k1
                run.Pts.Add(dens(k))
                run.Zs.Add(zs(k))
                run.Sta.Add(PathLenAt(path, dens(k).X, dens(k).Y))
            Next
            If k1 + 1 < dens.Count AndAlso Not keep(k1 + 1) Then AddCutPoint(run, dens(k1), dens(k1 + 1), path, axisZ, sgn, drop)
            res.Add(run)
            k0 = k1 + 1
        End While
        Return res
    End Function

    ''' <summary>二分求偏移线与地面的交点，按同一套放坡参数赋 Z 后接到线头/线尾。</summary>
    Private Sub AddCutPoint(run As CutRun, a As Point2d, b As Point2d,
                            path As PathD, axisZ As List(Of Double), sgn As Double, drop As Double)
        Dim lo As Double = 0.0, hi As Double = 1.0
        Dim fLo As Double = ZMinusGround(a.X, a.Y, path, axisZ, sgn, drop)
        If Double.IsNaN(fLo) Then Return
        For it As Integer = 1 To 24
            Dim m As Double = (lo + hi) / 2
            Dim f As Double = ZMinusGround(a.X + (b.X - a.X) * m, a.Y + (b.Y - a.Y) * m, path, axisZ, sgn, drop)
            If Double.IsNaN(f) Then Return
            If (f > 0) = (fLo > 0) Then lo = m Else hi = m
        Next
        Dim q As Point2d = New Point2d(a.X + (b.X - a.X) * lo, a.Y + (b.Y - a.Y) * lo)
        run.Pts.Add(q)
        run.Zs.Add(AxisZAt(path, axisZ, q.X, q.Y) + sgn * drop)
        run.Sta.Add(PathLenAt(path, q.X, q.Y))
    End Sub

    ''' <summary>该点处「坡面 Z − 地面 Z」；地面查不到返回 NaN。</summary>
    Private Function ZMinusGround(x As Double, y As Double, path As PathD,
                                  axisZ As List(Of Double), sgn As Double, drop As Double) As Double
        Dim g As Double? = _model.ElevateAtD(x, y)
        If Not g.HasValue Then Return Double.NaN
        Return AxisZAt(path, axisZ, x, y) + sgn * drop - g.Value
    End Function

    ''' <summary>
    ''' 截断端标注：只标真正的交地点（该点坡面 Z 与数模 Z 相差 ≤ 5 cm），
    ''' 两行——坡面 Z（蓝，截断后按参数新赋）、数模 Z（绿）；两值不等时再补一行差值（红）。
    ''' 自然端头（未穿地面）不标。
    ''' </summary>
    Private Sub AnnotateCutEnds(btr As BlockTableRecord, tr As Transaction, seg As PathD,
                                run As CutRun, aci As Integer)
        For Each k As Integer In New Integer() {0, run.Pts.Count - 1}
            If k = 0 AndAlso run.Pts.Count = 1 Then Continue For
            Dim p As Point2d = run.Pts(k)
            Dim g As Double? = _model.ElevateAtD(p.X, p.Y)
            If Not g.HasValue Then Continue For
            If Math.Abs(g.Value - run.Zs(k)) > CUT_EDGE_TOL Then Continue For
            Dim nb As Point2d = If(k = 0, run.Pts(1), run.Pts(k - 1))
            Dim ox As Double = p.X - nb.X, oy As Double = p.Y - nb.Y
            Dim ln As Double = Math.Sqrt(ox * ox + oy * oy)
            If ln < 1E-9 Then Continue For
            Dim gap As Double = PLAN_ZLABEL_GAP * PLAN_ZLABEL_H
            Dim px As Double = p.X + ox / ln * gap, py As Double = p.Y + oy / ln * gap
            AddZText(btr, tr, "坡面 Z=" & run.Zs(k).ToString("0.00"), px, py, run.Zs(k), PLAN_ZLABEL_ACI_NEW)
            AddZText(btr, tr, "数模 Z=" & g.Value.ToString("0.00"), px, py - gap, run.Zs(k), PLAN_ZLABEL_ACI_TIN)
            If Math.Abs(g.Value - run.Zs(k)) > 0.01 Then
                AddZText(btr, tr, "差 " & (run.Zs(k) - g.Value).ToString("0.000"), px, py - 2 * gap,
                         run.Zs(k), PLAN_ZLABEL_ACI_TOE)
            End If
        Next
    End Sub

    ''' <summary>
    ''' 命令 wfpplantrim3d：读图上 ⑥ 放坡 画的三维轮廓线，做设计曲面 + 地形，开三维窗口。
    ''' 曲面是逐带直纹面（线是唯一数据源）；最外一带因未交地可能缺，属正常。
    ''' </summary>
    <CommandMethod("wfpplantrim3d")>
    Public Sub DrawPlanCutTrim3d()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        Try
            ed.WriteMessage(vbLf & app_name & "三维显示 wfpplantrim3d")
            Dim data As Preview3DData = BuildTrimRay3dData()
            If data Is Nothing OrElse data.Tris.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "没有可成面的射线轮廓。请先运行 ⑥ 放坡，" &
                                "图上要有 " & TRIMRAY3_LAYER & "、" & BERM_LINE_LAYER & "、" & SLOPE_LINE_LAYER &
                                "、" & TRIMRAY_TOE_LAYER & "、设计纵线。")
                Return
            End If
            Dim model As TerrainModel = Command_TinSection.LoadModel(doc.Database, ed)
            If model IsNot Nothing Then AddCutTrimTerrain(data, model)
            ed.WriteMessage(vbLf & prefix_name & "设计曲面三角 " & data.Tris.Count & "，地形三角 " &
                            data.TerrainTris.Count & "，结构线 " & data.Lines.Count & "，探针剖面 " & data.Profiles.Count & " 条；" & data.BuildLog & "。")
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

    ''' <summary>相邻轮廓桩号差超过这个值就不连面（射线正常间距 0.5 m）。</summary>
    Private Const TRIMRAY3D_GAP As Double = 2.0

    ''' <summary>一条射线轮廓：三维多段线的原始节点，0 号点在设计纵线上，末点即坡口点；桩号、方向角用来排序。</summary>
    Friend Class TrimRay3dLine
        Public Pts As List(Of Point3d)
        Public IsFill As Boolean
        Public Sta As Double
        Public Ang As Double
    End Class

    ''' <summary>逐四边形预览的输入：轮廓 + 设计纵线 + 特征线（马道线/边坡线/坡口线）。</summary>
    Friend Class TrimRay3dInput
        Public Contours As New List(Of TrimRay3dLine)()
        Public Axis As New List(Of Point3d)()
        ''' <summary>特征线：马道线、边坡线、坡口线本身，作为设计面的约束边（不是结构线装饰）。</summary>
        Public Feats As New List(Of TrimRay3dLine)()
    End Class

    ''' <summary>
    ''' wfpplantrim3d：读图上这三类三维线成设计边坡面。
    ''' 做法：轮廓、马道线、边坡线、坡口线的全部节点一起进「约束 Delaunay」，
    ''' 每条折线的相邻节点都作为约束边（与地形数模 TinBuilder 同一口径，Convex=True）。
    ''' 这些线本来就是设计面的特征线，让它们成为三角网的边，面就不会像拉链配对那样
    ''' 在凸点扇形区把两条残段之间「猜」出一片斜三角；马道、坡口、级间折线都天然落在网格边上。
    ''' 约束构网失败时退回按偏距拉链配对（老办法），保证三维窗口仍有面。
    ''' </summary>
    Friend Function BuildTrimRay3dData() As Preview3DData
        Dim d As New Preview3DData()
        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(d)
        If inp.Contours.Count < 2 Then
            d.BuildLog = "轮廓少于 2 条，无法成面"
            Return d
        End If
        Dim axisPath As PathD = If(inp.Axis.Count >= 2, PathOfVerts(inp.Axis), Nothing)
        SortContoursByStation(inp)
        inp.Contours = MergeSameStation(inp.Contours, axisPath)

        ' 1. 约束剖分成设计面；再按「坡口线包络」裁掉凸包多出来的外缘三角
        Dim dpts As New List(Of TerrainPoint)()
        Dim cons As New List(Of (Integer, Integer))()
        Dim fills As New List(Of Boolean)()
        BuildDesignMeshInput(inp, dpts, cons, fills)
        Dim desTin As TerrainModel = TinBuilder.Build(dpts, cons)
        Dim triCnt As Integer = 0, dropCnt As Integer = 0
        If desTin IsNot Nothing Then
            Dim env As List(Of Double()) = OffsetEnvelope(inp)
            For Each t As TerrainTriangle In desTin.Triangles
                Dim pa As TerrainPoint = desTin.Points(t.I)
                Dim pb As TerrainPoint = desTin.Points(t.J)
                Dim pc As TerrainPoint = desTin.Points(t.K)
                ' 约束剖分（Convex=True）会把凸包也铺满，凸包在坡口线之外：
                ' 三角重心落到坡口包络之外就是多出来的「超过地面 / 反翘」的那层皮，直接丢
                Dim cx As Double = (pa.X + pb.X + pc.X) / 3.0
                Dim cy As Double = (pa.Y + pb.Y + pc.Y) / 3.0
                If Not InsideToeEnvelope(env, axisPath, cx, cy) Then dropCnt += 1 : Continue For
                AddTrimTri(d, New Point3d(pa.X, pa.Y, pa.Z), New Point3d(pb.X, pb.Y, pb.Z),
                           New Point3d(pc.X, pc.Y, pc.Z), FillOf(fills, t.I, t.J, t.K))
                triCnt += 1
            Next
        End If

        ' 2. 约束构网失败：退回偏距拉链配对
        Dim quadCnt As Integer = 0, gapCnt As Integer = 0
        If triCnt = 0 Then
            For i As Integer = 0 To inp.Contours.Count - 2
                Dim a As TrimRay3dLine = inp.Contours(i), b As TrimRay3dLine = inp.Contours(i + 1)
                If b.Sta - a.Sta > TRIMRAY3D_GAP Then gapCnt += 1 : Continue For
                quadCnt += AddTrimZipper(d, a.Pts, b.Pts, a.IsFill,
                                         AbsOffs(a.Pts, axisPath), AbsOffs(b.Pts, axisPath))
            Next
        End If

        AddTrimGroup(d, inp)
        BoundTrimRay3d(d, inp)
        AddTrimProfiles(d, inp)
        d.SectionCount = inp.Contours.Count
        If triCnt > 0 Then
            d.BuildLog = "轮廓 " & inp.Contours.Count & " 条，约束边 " & TinBuilder.InputConstraints &
                         " 条，约束 Delaunay 三角 " & triCnt & " 个，裁掉坡口外包络 " & dropCnt & " 个（约束=" &
                         TinBuilder.UsedConstrained.ToString() & "）"
        Else
            d.BuildLog = "约束构网未出三角，退回拉链配对：四边形 " & quadCnt & " 个，断开 " & gapCnt & " 处"
        End If
        Return d
    End Function

    ''' <summary>
    ''' 剖分输入：轮廓 + 马道线 + 边坡线 + 坡口线的全部节点，同一平面位置只加一次（4 位小数量化，与
    ''' TinBuilder 同一口径，因此三角形顶点索引可以直接对回 fills），每条折线的相邻节点作为约束边。
    ''' </summary>
    Private Shared Sub BuildDesignMeshInput(inp As TrimRay3dInput, pts As List(Of TerrainPoint),
                                            cons As List(Of (Integer, Integer)), fills As List(Of Boolean))
        Dim idx As New Dictionary(Of Tuple(Of Long, Long), Integer)()
        Dim chains As New List(Of TrimRay3dLine)()
        chains.AddRange(inp.Contours)
        chains.AddRange(inp.Feats)
        For Each c As TrimRay3dLine In chains
            Dim chainIdx As New List(Of Integer)()
            For Each q As Point3d In c.Pts
                Dim key As New Tuple(Of Long, Long)(CLng(Math.Round(q.X * 10000.0)), CLng(Math.Round(q.Y * 10000.0)))
                Dim i As Integer
                If Not idx.TryGetValue(key, i) Then
                    i = pts.Count
                    pts.Add(New TerrainPoint(q.X, q.Y, q.Z))
                    fills.Add(c.IsFill)
                    idx(key) = i
                End If
                chainIdx.Add(i)
            Next
            For k As Integer = 0 To chainIdx.Count - 2
                If chainIdx(k) <> chainIdx(k + 1) Then cons.Add((chainIdx(k), chainIdx(k + 1)))
            Next
        Next
    End Sub

    ''' <summary>三角面的挖/填取三个顶点的多数（约束线本身带挖填属性）。</summary>
    Private Shared Function FillOf(fills As List(Of Boolean), i As Integer, j As Integer, k As Integer) As Boolean
        Dim n As Integer = 0
        For Each v As Integer In New Integer() {i, j, k}
            If v >= 0 AndAlso v < fills.Count AndAlso fills(v) Then n += 1
        Next
        Return n * 2 > 3
    End Function

    ''' <summary>
    ''' 坡口包络：每条轮廓一行 {桩号, 坡口最大偏距, 相对纵线的一侧(+1/-1)}。
    ''' 设计面只到坡口线为止，偏距超过包络的地方都是约束剖分（Convex=True）把凸包补出来的假面。
    ''' </summary>
    Private Shared Function OffsetEnvelope(inp As TrimRay3dInput) As List(Of Double())
        Dim res As New List(Of Double())()
        For Each c As TrimRay3dLine In inp.Contours
            If c.Pts.Count < 2 Then Continue For
            Dim p0 As Point3d = c.Pts(0)
            Dim tail As Point3d = c.Pts(c.Pts.Count - 1)
            Dim dx As Double = tail.X - p0.X, dy As Double = tail.Y - p0.Y
            Dim l As Double = Math.Sqrt(dx * dx + dy * dy)
            If l < 1.0E-9 Then Continue For
            Dim ux As Double = dx / l, uy As Double = dy / l
            Dim maxO As Double = 0.0
            For Each q As Point3d In c.Pts
                maxO = Math.Max(maxO, (q.X - p0.X) * ux + (q.Y - p0.Y) * uy)
            Next
            res.Add(New Double() {c.Sta, maxO, 1.0})
        Next
        Return res
    End Function

    ''' <summary>
    ''' 点是否落在设计面覆盖区内：偏距方向与最近轮廓同一侧，且偏距不超过该桩号坡口包络（+1 m 容差）。
    ''' 没有纵线时不做判断（全部保留）。
    ''' </summary>
    Private Shared Function InsideToeEnvelope(env As List(Of Double()), path As PathD,
                                              x As Double, y As Double) As Boolean
        If env Is Nothing OrElse env.Count = 0 OrElse path Is Nothing Then Return True
        Dim sD As Double = 0, dx As Double = 0, dy As Double = 0
        Dim sta As Double = ProjectOnPath(x, y, path, sD, dx, dy)
        Dim best As Double() = env(0)
        For Each e As Double() In env
            If Math.Abs(e(0) - sta) < Math.Abs(best(0) - sta) Then best = e
        Next
        If Math.Abs(sta - best(0)) > TRIMRAY3D_GAP * 2.0 + 1.0 Then Return True   ' 离所有轮廓都远（端头），不裁
        Dim off As Double = Math.Abs(sD)
        Return off <= best(1) + 1.0
    End Function

    ''' <summary>探针地形线的采样步长（m），与射线步长同量级。</summary>
    Private Const TRIM_PROBE_STEP As Double = 0.5

    ''' <summary>
    ''' 由轮廓生成桩号探针用的二维剖面（PreviewProfile）：节点链换成「偏距, 高程」，
    ''' 偏距从最靠设计纵线的那一端（Pts(0)，轮廓已规整为「由内向外」）沿射线方向量起；
    ''' 另按 TRIM_PROBE_STEP 沿同一方向查数模补一条地形线，数模范围外写 NaN（窗口自动断线）。
    ''' 探针只读这张表，所以窗口的三维线条与探针剖面同源、不会互相矛盾。
    ''' </summary>
    Private Shared Sub AddTrimProfiles(d As Preview3DData, inp As TrimRay3dInput)
        Dim model As TerrainModel = TinModelManager.Current
        For Each c As TrimRay3dLine In inp.Contours
            If c.Pts.Count < 2 Then Continue For
            Dim p0 As Point3d = c.Pts(0)
            Dim tail As Point3d = c.Pts(c.Pts.Count - 1)
            Dim dx As Double = tail.X - p0.X, dy As Double = tail.Y - p0.Y
            Dim len2d As Double = Math.Sqrt(dx * dx + dy * dy)
            If len2d < 1.0E-9 Then Continue For
            Dim ux As Double = dx / len2d, uy As Double = dy / len2d

            Dim pf As New PreviewProfile()
            pf.Station = c.Sta
            pf.IsFill = c.IsFill
            pf.X = p0.X : pf.Y = p0.Y : pf.DesignZ = p0.Z
            pf.DirX = ux : pf.DirY = uy
            pf.ToeZ = tail.Z
            Dim maxO As Double = 0.0
            For Each p As Point3d In c.Pts
                Dim o As Double = (p.X - p0.X) * ux + (p.Y - p0.Y) * uy
                maxO = Math.Max(maxO, o)
                pf.Chain.Add(New Double() {o, p.Z})
            Next

            Dim n As Integer = Math.Max(2, CInt(Math.Ceiling(maxO / TRIM_PROBE_STEP)))
            For k As Integer = 0 To n
                Dim o As Double = maxO * k / n
                Dim g As Double? = Nothing
                If model IsNot Nothing Then g = model.ElevateAtD(p0.X + ux * o, p0.Y + uy * o)
                pf.Terrain.Add(New Double() {o, If(g.HasValue, g.Value, Double.NaN)})
            Next
            d.Profiles.Add(pf)
        Next
    End Sub

    ''' <summary>读图上五类三维线：轮廓（本命令层优先，没有就用射线轮廓层）、纵线、马道线、边坡线、坡口线。</summary>
    Friend Function ReadTrimRay3dLines(d As Preview3DData) As TrimRay3dInput
        Dim res As New TrimRay3dInput()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return res
        Dim cur As New List(Of TrimRay3dLine)(), alt As New List(Of TrimRay3dLine)()
        Dim axes As New List(Of List(Of Point3d))()
        Using tr As Transaction = doc.Database.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing Then Continue For
                Dim pts As New List(Of Point3d)()
                Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
                If p3 IsNot Nothing Then
                    For Each vid As ObjectId In p3
                        pts.Add(CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
                    Next
                Else
                    ' 设计纵线是轻量多段线（2D，节点高程存在 XData），轮廓/马道线一般是三维多段线，两种都收
                    Dim lw As Polyline = TryCast(ent, Polyline)
                    If lw Is Nothing Then Continue For
                    Dim nz As Double() = Nothing, zErr As String = ""
                    Dim hasZ As Boolean = ent.Layer = PLAN_LAYER_TOP AndAlso
                                          Command_HwSlope.TryReadNodeZ(doc.Database, id, lw.NumberOfVertices, nz, zErr)
                    For i As Integer = 0 To lw.NumberOfVertices - 1
                        Dim q As Point3d = lw.GetPoint3dAt(i)
                        pts.Add(New Point3d(q.X, q.Y, If(hasZ, nz(i), q.Z)))
                    Next
                End If
                If pts.Count < 2 Then Continue For
                Dim isFill As Boolean = (ent.ColorIndex = FILL_ACI)
                Select Case ent.Layer
                    Case TRIMRAY3_LAYER
                        cur.Add(New TrimRay3dLine() With {.Pts = pts, .IsFill = isFill})
                        AddTrimSegs(d, pts, Preview3DLine.KIND_SECTION)
                    Case TRIMRAY2_LAYER
                        alt.Add(New TrimRay3dLine() With {.Pts = pts, .IsFill = isFill})
                    Case BERM_LINE_LAYER, SLOPE_LINE_LAYER
                        AddTrimSegs(d, pts, Preview3DLine.KIND_BREAK)
                        res.Feats.Add(New TrimRay3dLine() With {.Pts = pts, .IsFill = isFill})
                    Case TRIMRAY_TOE_LAYER
                        AddTrimSegs(d, pts, If(isFill, Preview3DLine.KIND_FILL, Preview3DLine.KIND_CUT))
                        res.Feats.Add(New TrimRay3dLine() With {.Pts = pts, .IsFill = isFill})
                    Case PLAN_LAYER_TOP
                        axes.Add(pts)
                        AddTrimSegs(d, pts, Preview3DLine.KIND_DESIGN)
                End Select
            Next
            tr.Commit()
        End Using
        res.Contours = If(cur.Count > 0, cur, alt)
        res.Axis = MergeAxis(axes)
        Return res
    End Function

    ''' <summary>设计纵线可能按挖/填段分成几条，按端点最近邻串成一条（必要时反向）。</summary>
    Private Shared Function MergeAxis(segs As List(Of List(Of Point3d))) As List(Of Point3d)
        Dim chain As New List(Of Point3d)()
        If segs.Count = 0 Then Return chain
        Dim rest As New List(Of List(Of Point3d))(segs)
        chain.AddRange(rest(0))
        rest.RemoveAt(0)
        While rest.Count > 0
            Dim best As Integer = 0, rev As Boolean = False, bestD As Double = Double.MaxValue
            Dim tail As Point3d = chain(chain.Count - 1)
            For i As Integer = 0 To rest.Count - 1
                Dim s As List(Of Point3d) = rest(i)
                Dim d0 As Double = PlanDist(tail, s(0)), d1 As Double = PlanDist(tail, s(s.Count - 1))
                If d0 < bestD Then bestD = d0 : best = i : rev = False
                If d1 < bestD Then bestD = d1 : best = i : rev = True
            Next
            Dim seg As List(Of Point3d) = rest(best)
            If rev Then
                For i As Integer = seg.Count - 1 To 0 Step -1
                    chain.Add(seg(i))
                Next
            Else
                chain.AddRange(seg)
            End If
            rest.RemoveAt(best)
        End While
        Return chain
    End Function

    ''' <summary>
    ''' 轮廓按桩号排序，同桩号按射线方向角排序（凸点扇形的那一圈射线桩号相同，必须按角度顺序
    ''' 才排成扇面，否则会乱序拉出折面）。桩号取「离设计纵线最近的那个节点」的投影累计长度：
    ''' 被截断成碎段的轮廓起点本身就在离纵线几十米的马道/边坡上，用起点求桩号会在凹角处排错序。
    ''' 每条轮廓先规整为「由内向外」，方向角按这个朝向算。没有纵线时保持读入顺序。
    ''' </summary>
    Friend Shared Sub SortContoursByStation(inp As TrimRay3dInput)
        If inp.Axis.Count < 2 Then
            For i As Integer = 0 To inp.Contours.Count - 1
                inp.Contours(i).Sta = i
            Next
        Else
            Dim path As PathD = PathOfVerts(inp.Axis)
            For Each c As TrimRay3dLine In inp.Contours
                If OffOf(path, c.Pts(c.Pts.Count - 1)) < OffOf(path, c.Pts(0)) Then c.Pts.Reverse()
            Next
            For Each c As TrimRay3dLine In inp.Contours
                c.Sta = RayStaOf(c.Pts, inp.Axis, path)
                If Double.IsNaN(c.Sta) Then
                    ' 头两点求不到垂足（头段已是马道/平台）：退回「离纵线最近的节点」的投影
                    Dim near As Double = Double.MaxValue, sta As Double = 0.0
                    For Each p As Point3d In c.Pts
                        Dim sD As Double = 0, dx As Double = 0, dy As Double = 0
                        Dim s As Double = ProjectOnPath(p.X, p.Y, path, sD, dx, dy)
                        If Double.IsNaN(s) Then Continue For
                        If Math.Abs(sD) < near Then near = Math.Abs(sD) : sta = s
                    Next
                    c.Sta = sta
                End If
                Dim a As Point3d = c.Pts(0), b As Point3d = c.Pts(c.Pts.Count - 1)
                c.Ang = Math.Atan2(b.Y - a.Y, b.X - a.X)
            Next
        End If
        inp.Contours.Sort(AddressOf CompareRay)
    End Sub

    ''' <summary>先按桩号、再按射线方向角比较（扇形那一圈靠角度分先后）。</summary>
    Private Shared Function CompareRay(x As TrimRay3dLine, y As TrimRay3dLine) As Integer
        Dim c As Integer = x.Sta.CompareTo(y.Sta)
        If c <> 0 Then Return c
        Return x.Ang.CompareTo(y.Ang)
    End Function

    ''' <summary>点到设计纵线的偏距（绝对值）。</summary>
    Private Shared Function OffOf(path As PathD, p As Point3d) As Double
        Dim sD As Double = 0, dx As Double = 0, dy As Double = 0
        If Double.IsNaN(ProjectOnPath(p.X, p.Y, path, sD, dx, dy)) Then Return 0.0
        Return Math.Abs(sD)
    End Function

    ''' <summary>
    ''' 轮廓自己的桩号：把轮廓头两点连成的射线向两侧延长，与设计纵线求交，交点就是这条射线的垂足，
    ''' 取交点在纵线上的投影长度。虚拟射线被凸点截断平面裁掉后头两点仍在同一根射线上，
    ''' 所以照样求得到凸点桩号——扇形那一圈射线因此桩号相同，靠方向角分先后，不会乱序拉折面。
    ''' 求不到交点（头段已是马道平台等）返回 NaN，由调用方退回老办法。
    ''' </summary>
    Private Shared Function RayStaOf(pts As List(Of Point3d), axis As List(Of Point3d), path As PathD) As Double
        If pts.Count < 2 OrElse axis.Count < 2 Then Return Double.NaN
        Dim p0 As Point3d = pts(0)
        Dim dx As Double = pts(1).X - p0.X, dy As Double = pts(1).Y - p0.Y
        Dim l2 As Double = dx * dx + dy * dy
        If l2 < 1.0E-9 Then Return Double.NaN
        Dim bestT As Double = Double.MaxValue, bx As Double = 0.0, by As Double = 0.0
        For i As Integer = 0 To axis.Count - 2
            Dim ux As Double = axis(i).X, uy As Double = axis(i).Y
            Dim vx As Double = axis(i + 1).X - ux, vy As Double = axis(i + 1).Y - uy
            Dim den As Double = dx * vy - dy * vx
            If Math.Abs(den) < 1.0E-12 Then Continue For
            Dim s As Double = ((ux - p0.X) * dy - (uy - p0.Y) * dx) / den
            If s < -1.0E-9 OrElse s > 1.0 + 1.0E-9 Then Continue For
            Dim t As Double = ((ux - p0.X) * vy - (uy - p0.Y) * vx) / den
            If Math.Abs(t) < bestT Then
                bestT = Math.Abs(t) : bx = p0.X + t * dx : by = p0.Y + t * dy
            End If
        Next
        If bestT = Double.MaxValue Then Return Double.NaN
        Dim sD As Double = 0, gx As Double = 0, gy As Double = 0
        Return ProjectOnPath(bx, by, path, sD, gx, gy)
    End Function

    ''' <summary>
    ''' 同一条射线被地面截断成几段时，落图是几条多段线：桩号相同、方向角相同（同一根射线）、
    ''' 后一段的起点落在前一段的延长线上，三条都成立才拼回一条。凸点扇形那一圈射线桩号也相同，
    ''' 但方向角不同、或被 0.5 m 平行错开后不在同一条直线上，不会被误拼。
    ''' </summary>
    Friend Shared Function MergeSameStation(list As List(Of TrimRay3dLine), path As PathD) As List(Of TrimRay3dLine)
        If path Is Nothing Then Return list
        Dim out As New List(Of TrimRay3dLine)()
        Dim sorted As New List(Of TrimRay3dLine)(list)
        sorted.Sort(AddressOf CompareRay)
        Dim i As Integer = 0
        While i < sorted.Count
            Dim c As TrimRay3dLine = sorted(i)
            Dim j As Integer = i + 1
            While j < sorted.Count AndAlso Math.Abs(sorted(j).Sta - c.Sta) <= 0.02 AndAlso
                  Math.Abs(sorted(j).Ang - c.Ang) <= 1.0E-4
                j += 1
            End While
            If j - i = 1 Then
                out.Add(c)
            Else
                ' 同桩号同方向的一组可能是碎段，也可能是平行虚拟射线：按「接点在同一条直线上」串链
                Dim left As New List(Of TrimRay3dLine)()
                For k As Integer = i To j - 1
                    left.Add(sorted(k))
                Next
                While left.Count > 0
                    left.Sort(Function(x, y) OffOf(path, x.Pts(0)).CompareTo(OffOf(path, y.Pts(0))))
                    Dim m As New TrimRay3dLine() With {.IsFill = left(0).IsFill, .Sta = c.Sta, .Ang = c.Ang,
                                                       .Pts = New List(Of Point3d)(left(0).Pts)}
                    left.RemoveAt(0)
                    Dim grew As Boolean = True
                    While grew
                        grew = False
                        For k As Integer = 0 To left.Count - 1
                            If Not OnRay(m.Pts, left(k).Pts(0)) Then Continue For
                            For Each p As Point3d In left(k).Pts
                                If PlanDist(m.Pts(m.Pts.Count - 1), p) <= 0.02 Then Continue For
                                m.Pts.Add(p)
                            Next
                            left.RemoveAt(k) : grew = True : Exit For
                        Next
                    End While
                    If m.Pts.Count >= 2 Then out.Add(m)
                End While
            End If
            i = j
        End While
        Return out
    End Function

    ''' <summary>点是否落在该段直线上（偏距 ≤ 2 cm）。</summary>
    Private Shared Function OnRay(pts As List(Of Point3d), q As Point3d) As Boolean
        Dim a As Point3d = pts(0), b As Point3d = pts(pts.Count - 1)
        Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
        Dim l As Double = Math.Sqrt(dx * dx + dy * dy)
        If l < 0.1 Then Return True
        Return Math.Abs((q.X - a.X) * dy - (q.Y - a.Y) * dx) / l <= 0.02
    End Function

    ''' <summary>轮廓总长（沿轮廓的累计长度，用来两条轮廓对齐）。</summary>
    Private Shared Function ChainLen(pts As List(Of Point3d)) As Double
        Dim s As Double = 0.0
        For k As Integer = 0 To pts.Count - 2
            s += PlanDist(pts(k), pts(k + 1))
        Next
        Return s
    End Function

    ''' <summary>
    ''' 两条轮廓按「离纵线绝对偏距」配对成面 —— 不做通用三角剖分，也不靠级号序号。
    ''' 理由：设计面是轮廓沿桩号方向的扫掠面，偏距就是这条扫掠面的横向坐标，
    ''' 沿任意一条轮廓单调增，且两条轮廓的偏距是从同一条设计纵线量起的绝对量，
    ''' 所以被截断平面/地面从任意位置切掉前几级之后，偏距仍然可比——
    ''' 这正是凸点斜角模式 T1~T2 之间那批虚拟射线的情况：它们的轮廓起点在扇形截断面上、
    ''' 起点不在设计点，级号从头数会整体错位一格，一旦错位就把「第2级坡面」接到
    ''' 「第1级坡面」上，剖面里就是锯齿状尖牙（本版之前的现象）。
    ''' 配对规则：偏距相同（且高程也对得上）→ 一次铺四边形（拆两三角）；
    ''' 否则推进偏距小的那一侧；偏距相同但高程对不上（缺级）→ 按高程推进，用三角收口。
    ''' </summary>
    Private Shared Function AddTrimZipper(d As Preview3DData, a As List(Of Point3d), b As List(Of Point3d),
                                          isFill As Boolean, oa As List(Of Double), ob As List(Of Double)) As Integer
        If ChainLen(a) <= Eps OrElse ChainLen(b) <= Eps Then Return 0
        Const OFF_TOL As Double = 0.02, Z_TOL As Double = 0.1
        Dim i As Integer = 0, j As Integer = 0, n As Integer = 0
        While i < a.Count - 1 OrElse j < b.Count - 1
            If i >= a.Count - 1 Then
                AddTrimTri(d, b(j), b(j + 1), a(i), isFill) : j += 1
            ElseIf j >= b.Count - 1 Then
                AddTrimTri(d, a(i), a(i + 1), b(j), isFill) : i += 1
            Else
                Dim doff As Double = oa(i + 1) - ob(j + 1)
                Dim dz As Double = a(i + 1).Z - b(j + 1).Z
                If Math.Abs(doff) <= OFF_TOL AndAlso Math.Abs(dz) <= Z_TOL Then
                    AddTrimTri(d, a(i), a(i + 1), b(j + 1), isFill)
                    AddTrimTri(d, a(i), b(j + 1), b(j), isFill)
                    i += 1 : j += 1 : n += 2
                    Continue While
                End If
                Dim leadA As Boolean
                If Math.Abs(doff) > OFF_TOL Then
                    leadA = doff < 0.0                ' 偏距小者在前（马道靠内、坡面靠内的先走）
                Else
                    leadA = dz < 0.0                  ' 偏距重合但高程不同：缺级，按高程推进
                End If
                If leadA Then
                    AddTrimTri(d, a(i), a(i + 1), b(j), isFill) : i += 1
                Else
                    AddTrimTri(d, b(j), b(j + 1), a(i), isFill) : j += 1
                End If
            End If
            n += 1
        End While
        Return n
    End Function

    ''' <summary>
    ''' 各节点到设计纵线的绝对偏距（m）：有纵线时逐点投影取垂距，没有纵线时退回沿轮廓累计长度。
    ''' 用绝对量而不是「沿轮廓累计」，截断轮廓和完整轮廓才能在同一把尺子上对齐。
    ''' </summary>
    Private Shared Function AbsOffs(pts As List(Of Point3d), path As PathD) As List(Of Double)
        Dim res As New List(Of Double)()
        Dim acc As Double = 0.0
        For t As Integer = 0 To pts.Count - 1
            If path IsNot Nothing AndAlso path.Count >= 2 Then
                Dim sD As Double = 0, dx As Double = 0, dy As Double = 0
                ProjectOnPath(pts(t).X, pts(t).Y, path, sD, dx, dy)
                res.Add(Math.Abs(sD))
            Else
                If t > 0 Then acc += PlanDist(pts(t - 1), pts(t))
                res.Add(acc)
            End If
        Next
        Return res
    End Function

    ''' <summary>追加一个预览三角面（挖/填决定颜色）。</summary>
    Private Shared Sub AddTrimTri(d As Preview3DData, a As Point3d, b As Point3d, c As Point3d, isFill As Boolean)
        d.Tris.Add(New Preview3DTri() With {
            .X0 = a.X, .Y0 = a.Y, .Z0 = a.Z,
            .X1 = b.X, .Y1 = b.Y, .Z1 = b.Z,
            .X2 = c.X, .Y2 = c.Y, .Z2 = c.Z,
            .IsFill = isFill, .GroupNo = 1})
    End Sub

    ''' <summary>一条三维线按段写成预览结构线。</summary>
    Private Shared Sub AddTrimSegs(d As Preview3DData, pts As List(Of Point3d), kind As Short)
        For i As Integer = 0 To pts.Count - 2
            Dim ln As New Preview3DLine()
            ln.X0 = pts(i).X : ln.Y0 = pts(i).Y : ln.Z0 = pts(i).Z
            ln.X1 = pts(i + 1).X : ln.Y1 = pts(i + 1).Y : ln.Z1 = pts(i + 1).Z
            ln.Kind = kind : ln.GroupNo = 1
            d.Lines.Add(ln)
        Next
    End Sub

    ''' <summary>整片算一段（挖填截断法不按挖填编号分坡显示）。</summary>
    Private Shared Sub AddTrimGroup(d As Preview3DData, inp As TrimRay3dInput)
        Dim pg As New Preview3DGroup()
        pg.No = 1 : pg.TypeNo = 1 : pg.Name = "挖填截断法" : pg.IsFill = False
        Dim lo As Double = Double.MaxValue, hi As Double = Double.MinValue
        For Each c As TrimRay3dLine In inp.Contours
            lo = Math.Min(lo, c.Sta) : hi = Math.Max(hi, c.Sta)
        Next
        pg.StartStation = lo : pg.EndStation = hi
        d.Groups.Add(pg)
    End Sub

    ''' <summary>包围盒与主方向：窗口按单位球归一化用。</summary>
    Private Shared Sub BoundTrimRay3d(d As Preview3DData, inp As TrimRay3dInput)
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue, minZ As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue, maxZ As Double = Double.MinValue
        For Each c As TrimRay3dLine In inp.Contours
            For Each p As Point3d In c.Pts
                minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
                minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
                minZ = Math.Min(minZ, p.Z) : maxZ = Math.Max(maxZ, p.Z)
            Next
        Next
        If minX > maxX Then Return
        d.Center = New Double() {(minX + maxX) / 2.0, (minY + maxY) / 2.0, (minZ + maxZ) / 2.0}
        d.Radius = Math.Sqrt((maxX - minX) ^ 2 + (maxY - minY) ^ 2 + (maxZ - minZ) ^ 2) / 2.0
        If d.Radius <= Eps Then d.Radius = 1.0
        If inp.Axis.Count >= 2 Then
            Dim a As Point3d = inp.Axis(0), b As Point3d = inp.Axis(inp.Axis.Count - 1)
            d.MainAngleDeg = Math.Atan2(b.Y - a.Y, b.X - a.X) * 180.0 / Math.PI
        End If
    End Sub

    ''' <summary>地形三角：只取边坡包围盒外扩一段内的三角形，整片铺上（不挖洞）。</summary>
    Private Shared Sub AddCutTrimTerrain(d As Preview3DData, model As TerrainModel)
        If d.Lines.Count = 0 OrElse model Is Nothing Then Return
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
        For Each ln As Preview3DLine In d.Lines
            minX = Math.Min(minX, Math.Min(ln.X0, ln.X1)) : maxX = Math.Max(maxX, Math.Max(ln.X0, ln.X1))
            minY = Math.Min(minY, Math.Min(ln.Y0, ln.Y1)) : maxY = Math.Max(maxY, Math.Max(ln.Y0, ln.Y1))
        Next
        Dim ex As Double = Math.Max(d.Radius, 1.0)
        Dim tMinX As Double = minX - ex, tMaxX As Double = maxX + ex
        Dim tMinY As Double = minY - ex, tMaxY As Double = maxY + ex
        Dim pts As List(Of TerrainPoint) = model.Points
        For Each tt As TerrainTriangle In model.Triangles
            If tt.I < 0 OrElse tt.J < 0 OrElse tt.K < 0 Then Continue For
            If tt.I >= pts.Count OrElse tt.J >= pts.Count OrElse tt.K >= pts.Count Then Continue For
            Dim p0 As TerrainPoint = pts(tt.I), p1 As TerrainPoint = pts(tt.J), p2 As TerrainPoint = pts(tt.K)
            Dim bx0 As Double = Math.Min(p0.X, Math.Min(p1.X, p2.X))
            Dim bx1 As Double = Math.Max(p0.X, Math.Max(p1.X, p2.X))
            Dim by0 As Double = Math.Min(p0.Y, Math.Min(p1.Y, p2.Y))
            Dim by1 As Double = Math.Max(p0.Y, Math.Max(p1.Y, p2.Y))
            If bx1 < tMinX OrElse bx0 > tMaxX OrElse by1 < tMinY OrElse by0 > tMaxY Then Continue For
            d.TerrainTris.Add(New Preview3DTri() With {
                .X0 = p0.X, .Y0 = p0.Y, .Z0 = p0.Z,
                .X1 = p1.X, .Y1 = p1.Y, .Z1 = p1.Z,
                .X2 = p2.X, .Y2 = p2.Y, .Z2 = p2.Z,
                .IsFill = False, .GroupNo = 0})
        Next
    End Sub

End Class
