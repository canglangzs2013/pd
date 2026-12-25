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

    ''' <summary>坡口线加密容差(m)：相邻两条射线的坡口点连成弦，弦与该处真实坡口点的偏差上限。
    ''' 填 0 关闭加密（退回 0.5 m 桩号原样连弦）。</summary>
    Private Const TOE_REFINE_TOL As Double = 0.02

    ''' <summary>加密级数上限：0.5 m 桩号最多二分 8 级（间隔约 2 mm）。</summary>
    Private Const TOE_REFINE_MAX_PASS As Integer = 8

    ''' <summary>加密桩号最小间隔(m)：小于它不再二分，防死循环。</summary>
    Private Const TOE_REFINE_MIN As Double = 0.004

    ''' <summary>加密单点偏差上限(m)：超过即判为分支跳变（第 k 个交地点已换到另一条分支），不插该射线。</summary>
    Private Const TOE_REFINE_JUMP As Double = 2.0

    ''' <summary>加密射线总数上限：地形极碎时的兜底，超出即停。</summary>
    Private Const TOE_REFINE_MAX_RAY As Integer = 20000

    ''' <summary>落图图层：圆角、斜角分开，同一张图上可直接叠看差别。</summary>
    Private Function ToeLayer() As String
        Return TOE_FAN_LAYER & If(_toeMiter, "_斜角", "_圆角")
    End Function

    ''' <summary>图上取设计纵线：选线 → 读高程 → 数模 → 分段 → 方向 → 参数，再按扇形密射出坡口线。</summary>
    Public Sub DrawToeByFanRays()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor

        Dim ctx As New TrimContext()
        If Not PrepareTrim(doc, ed, ctx) Then Return

        ' 凸角处理方式（圆角/斜角）以放坡参数窗口的「凸点连接方式」为准，不再单独追问
        _toeMiter = _par.ConvexMiter
        ' 桩号只按 0.5 m 档布：不做断面层补插，也不做马道/边坡端点的补插桩号与端点插入。
        Dim model As TerrainModel = Command_TinSection.LoadModel(doc.Database, ed)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，坡口线不绘。")
            Return
        End If
        Dim secs As List(Of SlopeSection) = PlanSectionsTrial(model, ctx.Verts, ctx.NodeZ, False)
        If secs Is Nothing OrElse secs.Count = 0 Then Return

        RefineToeRays(ed, ctx.Verts)              ' 按弦高容差在桩号上自适应加密，精度不再受 0.5 m 步长限制

        Dim runs As List(Of ToeRun) = CollectToeRuns()
        If runs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "各断面均无交地点，坡口线未生成。")
            Return
        End If
        DrawRuns(ed, doc.Database, runs, True)
    End Sub


    ''' <summary>一条射线上最内侧（沿射线偏距最小）的交地点——交地点计算方式=1 时用它。</summary>
    Private Shared Function NearestToe(pts As List(Of Point3d), r As SlopeRay) As Point3d
        Dim best As Point3d = pts(0)
        Dim oMin As Double = (best.X - r.Sx) * r.DirX + (best.Y - r.Sy) * r.DirY
        For Each p As Point3d In pts
            Dim o As Double = (p.X - r.Sx) * r.DirX + (p.Y - r.Sy) * r.DirY
            If o < oMin Then oMin = o : best = p
        Next
        Return best
    End Function

    ''' <summary>测试入口：吃参数 JSON（设计纵线 + 放坡参数 + 数模路径），不依赖图上多段线。</summary>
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
        ' 零点落在设计纵线转折点上时按零点保留，不再冲突终止。
        If Not Double.IsNaN(FirstZeroOnTurnSameNature(verts, zeros, nodeZ)) Then
            ed.WriteMessage(vbLf & prefix_name & "零点落在转折点上且前后边坡性质相同，未计算。")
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

    ''' <summary>按边坡段落坡口线，并汇报线数、点数、偏距范围。
    ''' runs 传 Nothing 时自行收集；clearLayer=True 时先清掉本图层旧线再重绘（端点插入后重绘用）。</summary>
    Private Sub DrawRuns(ed As Editor, db As Database,
                         Optional runs As List(Of ToeRun) = Nothing,
                         Optional clearLayer As Boolean = False)
        If runs Is Nothing Then runs = CollectToeRuns()
        If runs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "各断面均无交地点，坡口线未生成。")
            Return
        End If

        Dim lineCnt As Integer = 0, ptCnt As Integer = 0
        Dim dMin As Double = Double.MaxValue, dMax As Double = 0.0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, ToeLayer(), CUT_ACI)
            If clearLayer Then ClearToeLayer(tr, btr, lid)
            For Each run As ToeRun In runs
                AddPlanPolyline(tr, btr, lid, ToeFlat(run.Pts), run.Aci, ToeZs(run.Pts), 0.0)
                lineCnt += 1
                ptCnt += run.Pts.Count
                dMin = Math.Min(dMin, run.DeltaMin)
                dMax = Math.Max(dMax, run.DeltaMax)
            Next
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "偏移法坡口线完成（凸角" & If(_toeMiter, "斜角", "圆角") & "，" &
                        "继续放坡" & "）：" &
                        _raysDt.Count & " 条射线、" & lineCnt & " 条线、" & ptCnt & " 个点，偏距 " &
                        If(dMax > 0.0, dMin.ToString("F2") & "~" & dMax.ToString("F2") & " m", "0") &
                        "（图层 " & ToeLayer() & "）")
        If runs.Count > 1 Then
            ed.WriteMessage(vbLf & prefix_name & "坡口线分 " & runs.Count & " 条（同段内按交地点序号拆线）：")
            For i As Integer = 0 To runs.Count - 1
                ed.WriteMessage(vbLf & "    " & (i + 1) & ") " & runs(i).Pts.Count & " 点，偏距 " &
                                runs(i).DeltaMin.ToString("F2") & "~" & runs(i).DeltaMax.ToString("F2") & " m")
            Next
        End If
    End Sub

    ''' <summary>一条待落的坡口线：三维点列、挖填色、本线偏距范围（命令栏汇报用）。</summary>
    Private Class ToeRun
        Public Pts As New List(Of Point3d)()
        Public Aci As Integer = CUT_ACI
        Public DeltaMin As Double = Double.MaxValue
        Public DeltaMax As Double = 0.0
    End Class

    ''' <summary>一条射线参与坡口线的交地点序列：各分支全留（第 k 个 = 第 k 条线）。</summary>
    Private Function RunToePts(r As SlopeRay) As List(Of Point3d)
        Return ToePtsOf(r)
    End Function

    ''' <summary>
    ''' 坡口线加密（弦高容差法）：加密的对象是整条桩号射线，不是单个点。
    '''   ① 同段内相邻两条射线，两侧第 k 个交地点连成弦；
    '''   ② 桩号中点补一条断面，量它第 k 个交地点到弦的距离；
    '''   ③ 超过 TOE_REFINE_TOL 就把这条射线留在射线表里，然后左右两半继续二分，直到全部满足容差。
    ''' 因为每条新射线会为所有分支各出一个点，交地点计算方式 1/2 共用同一套逻辑，不需要分支特判。
    ''' </summary>
    Private Sub RefineToeRays(ed As Editor, verts As List(Of Point3d))
        If TOE_REFINE_TOL <= 0.0 Then Return
        Dim added As Integer = 0
        Dim zeroSta As New List(Of Double)()             ' 零点射线桩号：中点撞上它会造成射线表主键重复，必须避开
        For Each r As SlopeRay In _raysDt
            If r.StationKind = SK_ZERO Then zeroSta.Add(r.Station)
        Next
        ContinueAfterToe = True               ' 交地点一律全取：第 2、3…个交地点都要
        For pass As Integer = 1 To TOE_REFINE_MAX_PASS
            Dim news As New List(Of SlopeRay)(), newSecs As New List(Of SlopeSection)()
            For Each g As SlopeGroup In _groups
                Dim chain As New List(Of SlopeRay)()
                For Each r As SlopeRay In _raysDt
                    If r.InsertedFeat OrElse r.Kind = RK_NO_TOE Then Continue For
                    If r.StationKind = SK_ZERO Then Continue For
                    If GroupOfRay(r) IsNot g Then Continue For
                    chain.Add(r)
                Next
                For i As Integer = 0 To chain.Count - 2
                    Dim a As SlopeRay = chain(i), b As SlopeRay = chain(i + 1)
                    ' 分支数两边都有才比较：某一侧该分支已尖灭，属于分支真实端点，不加密
                    Dim pa As List(Of Point3d) = RunToePts(a), pb As List(Of Point3d) = RunToePts(b)
                    Dim kMax As Integer = Math.Min(pa.Count, pb.Count) - 1
                    If kMax < 0 Then Continue For
                    Dim mr As SlopeRay = MidRayOf(a, b, g, verts, zeroSta)
                    If mr Is Nothing Then Continue For
                    Dim s As SlopeSection = GetSection(mr)
                    Dim pm As List(Of Point3d) = RunToePts(mr)
                    Dim need As Boolean = False
                    For k As Integer = 0 To Math.Min(kMax, pm.Count - 1)
                        Dim dev As Double = ChordDev(pm(k), pa(k), pb(k))
                        If dev > TOE_REFINE_TOL AndAlso dev <= TOE_REFINE_JUMP Then need = True
                    Next
                    ' 该桩号无坡口点（跑出数模/被 cap 截断）就不能拿来加密：留着只会插出脱线的点
                    If need AndAlso pm.Count > 0 Then
                        news.Add(mr) : newSecs.Add(s)
                        If _raysDt.Count + news.Count >= TOE_REFINE_MAX_RAY Then Exit For
                    End If
                Next
                If _raysDt.Count + news.Count >= TOE_REFINE_MAX_RAY Then Exit For
            Next
            If news.Count = 0 Then Exit For
            _raysDt.AddRange(news)
            SortRaysDt(_raysDt)
            ClipNormalRaysByConcavePlanes(newSecs)     ' 与首遍同口径：凹点截断平面照样裁，裁掉的射线不进坡口线
            added += news.Count
        Next
        ContinueAfterToe = False
        If added > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "坡口线加密：新增 " & added & " 条射线（弦高容差 " &
                            TOE_REFINE_TOL.ToString("F3") & " m，" & _raysDt.Count & " 条射线）")
        End If
    End Sub

    ''' <summary>相邻两条射线之间的中点桩号射线：凸点扇形射线、零点桩号、间隔已足够小的都不加密。</summary>
    Private Function MidRayOf(a As SlopeRay, b As SlopeRay, g As SlopeGroup, verts As List(Of Point3d),
                              zeroSta As List(Of Double)) As SlopeRay
        If a.IsFan OrElse b.IsFan Then Return Nothing
        Dim st As Double = 0.5 * (a.Station + b.Station)
        If st - a.Station < TOE_REFINE_MIN Then Return Nothing
        For Each zs As Double In zeroSta                         ' 桩号与零点射线重合就不再插
            If Math.Abs(zs - st) <= 1.0E-6 Then Return Nothing
        Next
        Dim nx As Double, ny As Double
        If Not NormalAtStation(verts, st, nx, ny) Then Return Nothing
        Dim rx As Double, ry As Double, rz As Double
        DesignLineXyZAt(st, rx, ry, rz)
        Dim mr As New SlopeRay()
        mr.Station = st : mr.Sx = rx : mr.Sy = ry : mr.Sz = rz
        mr.DirX = nx : mr.DirY = ny
        mr.StationKind = SK_NORMAL : mr.Kind = RK_NORMAL
        mr.HintGrp = g
        Return mr
    End Function

    ''' <summary>点到弦（线段）的平面距离——即该处坡口曲线的弦高。</summary>
    Private Shared Function ChordDev(p As Point3d, a As Point3d, b As Point3d) As Double
        Dim vx As Double = b.X - a.X, vy As Double = b.Y - a.Y
        Dim len2 As Double = vx * vx + vy * vy
        Dim t As Double = If(len2 <= 1.0E-12, 0.0, ((p.X - a.X) * vx + (p.Y - a.Y) * vy) / len2)
        If t < 0.0 Then t = 0.0
        If t > 1.0 Then t = 1.0
        Dim dx As Double = p.X - (a.X + vx * t) , dy As Double = p.Y - (a.Y + vy * t)
        Return Math.Sqrt(dx * dx + dy * dy)
    End Function

    ''' <summary>
    ''' 按边坡段收集坡口点：段内按射线 dt 顺序（桩号升序、同桩号按射线编号）遍历，
    ''' 每条射线取其坡口点序列；凸点扇形射线的点同桩号，靠射线编号自然绕角展开。
    ''' 马道/边坡补插射线与「无坡口点」射线不参与，前者与坡口线无关，后者端点不是交地点。
    ''' </summary>
    Private Function CollectToeRuns() As List(Of ToeRun)
        Dim runs As New List(Of ToeRun)()
        For Each g As SlopeGroup In _groups
            ' 每条射线在本组内的交地点序列：继续放坡时可有多个，按序号拆成第 1、2…条线，避免同一条线来回折
            Dim rays As New List(Of Tuple(Of SlopeRay, List(Of Point3d)))()
            Dim maxN As Integer = 0
            For Each r As SlopeRay In _raysDt
                If r.InsertedFeat OrElse r.Kind = RK_NO_TOE Then Continue For
                If GroupOfRay(r) IsNot g Then Continue For
                Dim toep As List(Of Point3d) = RunToePts(r)
                If toep.Count = 0 Then Continue For
                rays.Add(Tuple.Create(r, toep))
                maxN = Math.Max(maxN, toep.Count)
            Next
            For k As Integer = 0 To maxN - 1
                Dim run As New ToeRun()
                run.Aci = If(g.IsFill, FILL_ACI, CUT_ACI)
                For Each t As Tuple(Of SlopeRay, List(Of Point3d)) In rays
                    If k >= t.Item2.Count Then Continue For
                    Dim p As Point3d = t.Item2(k)
                    If Not AddToePt(run.Pts, p.X, p.Y, p.Z) Then Continue For
                    Dim d As Double = Math.Sqrt((p.X - t.Item1.Sx) ^ 2 + (p.Y - t.Item1.Sy) ^ 2)
                    run.DeltaMin = Math.Min(run.DeltaMin, d)
                    run.DeltaMax = Math.Max(run.DeltaMax, d)
                Next
                If run.Pts.Count >= 2 Then runs.Add(run)
            Next
        Next
        Return runs
    End Function

    ''' <summary>清掉指定图层上已有的图元（重绘前调用；先收集再删，避免边遍历边改）。</summary>
    Private Shared Sub ClearToeLayer(tr As Transaction, btr As BlockTableRecord, lid As ObjectId)
        Dim doomed As New List(Of ObjectId)()
        For Each oid As ObjectId In btr
            Dim e As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
            If e IsNot Nothing AndAlso e.LayerId = lid Then doomed.Add(oid)
        Next
        For Each oid As ObjectId In doomed
            CType(tr.GetObject(oid, OpenMode.ForWrite), Entity).Erase()
        Next
    End Sub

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
