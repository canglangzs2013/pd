Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 试验命令 toeoff / toeoffj：扇形密射法绘制坡口线（偏移法简化版）。
'''   ① 节点 = 设计纵线上按 RayStep 等距布的法向射线起点，填挖零点单独成节点（与放坡射线准备同口径）；
'''   ② 每个节点的坡口偏距取自断面解，端点 = 起点 + 法向 × 偏距；
'''   ③ 凸角两种口径二选一：圆角 = 凸点处一圈角度射线（扇形密射）逼近角部；
'''      斜角 = 走既有锥角截断通道（虚拟平行射线 + 截断平面，出 D1–TJ–D2 折线）。
'''      两者只差一个 ConvexMiter 开关，射线、断面、坡口点提取完全共用；
'''   ④ 只出坡口线：不含马道线、边坡线、三维预览与工程量。
''' toeoffj 为无图元的测试入口：直接吃参数 JSON（含设计纵线、放坡参数、数模路径），
''' 不选多段线、不开参数窗体，适合回归对比。
''' 不改动 wfpsw / BSVW 任何一行：射线布设、断面计算与坡口点提取全部调用既有函数。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>试验坡口线图层（与正式命令的坡口线分开，便于对比）。</summary>
    Private Const TOE_FAN_LAYER As String = "HW_试验_坡口线"

    ''' <summary>凸角处理方式：True = 斜角（走既有锥角截断通道），False = 圆角（凸点扇形密射）。</summary>
    Private _toeMiter As Boolean

    ''' <summary>落图图层：圆角、斜角分开，同一张图上可直接叠看差别。</summary>
    Private Function ToeLayer() As String
        Return TOE_FAN_LAYER & If(_toeMiter, "_斜角", "_圆角")
    End Function

    ''' <summary>图上取设计纵线：选线 → 读高程 → 数模 → 分段 → 方向 → 参数，再按扇形密射出坡口线。</summary>
    <CommandMethod("TOEOFF")>
    Public Sub DrawToeByFanRays()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor

        Dim ctx As New TrimContext()
        If Not PrepareTrim(doc, ed, ctx) Then Return

        _toeMiter = PromptHelper.GetBinaryChoice(ed, "凸角处理方式", "斜角（锥角截断）", "圆角（扇形密射）")
        _par.ConvexMiter = _toeMiter
        Dim secs As List(Of SlopeSection) = PlanSections(ed, doc.Database, ctx.Verts, ctx.NodeZ)
        If secs Is Nothing OrElse secs.Count = 0 Then Return

        DrawRuns(ed, doc.Database)
    End Sub

    ''' <summary>测试入口：吃参数 JSON（设计纵线 + 放坡参数 + 数模路径），不依赖图上多段线。</summary>
    <CommandMethod("TOEOFFJ")>
    Public Sub DrawToeByFanRaysFromJson()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor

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
        If Not SlopeParams.LoadBundle(json, par, nodes, err) Then
            ed.WriteMessage(vbLf & prefix_name & "参数文件无效：" & err)
            Return
        End If
        If nodes Is Nothing OrElse nodes.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "文件里没有设计纵线节点。")
            Return
        End If
        If Not IO.File.Exists(par.TinPath) Then
            ed.WriteMessage(vbLf & prefix_name & "数模文件不存在：" & par.TinPath)
            Return
        End If

        Dim verts As New List(Of Point3d)(), nodeZ(nodes.Count - 1) As Double
        For i As Integer = 0 To nodes.Count - 1
            verts.Add(New Point3d(nodes(i).X, nodes(i).Y, nodes(i).Z))
            nodeZ(i) = nodes(i).Z
        Next

        Dim rightSide As Boolean = PromptHelper.GetBinaryChoice(ed, "放坡方向（相对设计纵线前进方向）", "右侧", "左侧")
        _sideLeft = Not rightSide
        _par = par
        _toeMiter = PromptHelper.GetBinaryChoice(ed, "凸角处理方式", "斜角（锥角截断）", "圆角（扇形密射）")
        _par.ConvexMiter = _toeMiter

        Dim model As TerrainModel = TerrainModel.LoadTin(par.TinPath)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "数模载入失败：" & par.TinPath)
            Return
        End If
        _model = model
        If Not BuildScene(verts, nodeZ) Then Return

        DrawRuns(ed, doc.Database)
    End Sub

    ''' <summary>射线与断面准备：节点表、填挖零点、边坡段、射线（含凸点扇形）、断面链、凹点平面裁剪。</summary>
    Private Function BuildScene(verts As List(Of Point3d), nodeZ As Double()) As Boolean
        Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
        _chineCorners.Clear()
        _miterCorners.Clear()
        _secByRay = New Dictionary(Of SlopeRay, SlopeSection)()
        BuildDesignLineTable(verts, nodeZ)

        Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(verts, nodeZ)
        If Not Double.IsNaN(FirstZeroOnTurn(verts, zeros, _sideLeft)) Then
            ed.WriteMessage(vbLf & prefix_name & "填挖零点落在设计纵线转折点上，桩号性质冲突，未计算。")
            Return False
        End If
        _groups = BuildSlopeGroups(verts, nodeZ, zeros)

        _raysDt = New List(Of SlopeRay)()
        InsertZeroPointRays(zeros, _raysDt)
        BuildRaysDt(verts, nodeZ, _raysDt)
        SortRaysDt(_raysDt)

        Dim secs As List(Of SlopeSection) = ComputeSections()
        If secs Is Nothing OrElse secs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "断面链为空，未计算。")
            Return False
        End If
        ClipNormalRaysByConcavePlanes(secs)
        Return True
    End Function

    ''' <summary>按边坡段落坡口线，并汇报线数、点数、偏距范围。</summary>
    Private Sub DrawRuns(ed As Editor, db As Database)
        Dim runs As List(Of ToeRun) = CollectToeRuns()
        If runs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "各断面均无交地点，坡口线未生成。")
            Return
        End If

        Dim lineCnt As Integer = 0, ptCnt As Integer = 0
        Dim dMin As Double = Double.MaxValue, dMax As Double = 0.0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, ToeLayer(), CUT_ACI)
            For Each run As ToeRun In runs
                AddPlanPolyline(tr, btr, lid, ToeFlat(run.Pts), run.Aci, ToeZs(run.Pts), 0.0)
                lineCnt += 1
                ptCnt += run.Pts.Count
                dMin = Math.Min(dMin, run.DeltaMin)
                dMax = Math.Max(dMax, run.DeltaMax)
            Next
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "偏移法坡口线完成（凸角" & If(_toeMiter, "斜角", "圆角") & "）：" &
                        _raysDt.Count & " 条射线、" & lineCnt & " 条线、" & ptCnt & " 个点，偏距 " &
                        If(dMax > 0.0, dMin.ToString("F2") & "~" & dMax.ToString("F2") & " m", "0") &
                        "（图层 " & ToeLayer() & "）")
    End Sub

    ''' <summary>一条待落的坡口线：三维点列、挖填色、本线偏距范围（命令栏汇报用）。</summary>
    Private Class ToeRun
        Public Pts As New List(Of Point3d)()
        Public Aci As Integer = CUT_ACI
        Public DeltaMin As Double = Double.MaxValue
        Public DeltaMax As Double = 0.0
    End Class

    ''' <summary>
    ''' 按边坡段收集坡口点：段内按射线 dt 顺序（桩号升序、同桩号按射线编号）遍历，
    ''' 每条射线取其坡口点序列；凸点扇形射线的点同桩号，靠射线编号自然绕角展开。
    ''' 马道/边坡补插射线与「无坡口点」射线不参与，前者与坡口线无关，后者端点不是交地点。
    ''' </summary>
    Private Function CollectToeRuns() As List(Of ToeRun)
        Dim runs As New List(Of ToeRun)()
        For Each g As SlopeGroup In _groups
            Dim run As New ToeRun()
            run.Aci = If(g.IsFill, FILL_ACI, CUT_ACI)
            For Each r As SlopeRay In _raysDt
                If r.InsertedFeat OrElse r.Kind = RK_NO_TOE Then Continue For
                If GroupOfRay(r) IsNot g Then Continue For
                For Each p As Point3d In ToePtsOf(r)
                    If Not AddToePt(run.Pts, p.X, p.Y, p.Z) Then Continue For
                    Dim d As Double = Math.Sqrt((p.X - r.Sx) ^ 2 + (p.Y - r.Sy) ^ 2)
                    run.DeltaMin = Math.Min(run.DeltaMin, d)
                    run.DeltaMax = Math.Max(run.DeltaMax, d)
                Next
            Next
            If run.Pts.Count >= 2 Then runs.Add(run)
        Next
        Return runs
    End Function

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