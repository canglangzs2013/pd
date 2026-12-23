Imports System.Collections.Generic
Imports Clipper2Lib
Imports TriangleNet.Geometry
Imports TriangleNet.Meshing
Imports NPOI.SS.UserModel
Imports NPOI.XSSF.UserModel
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令 wftrimray：截断法向射线法求坡脚线（射线驱动版）。
'''   ① 零点 + dt_slope_group（零点=设计纵线与数模三角面求交，口径不变；零点落在折点时弹窗并终止）；
'''   ② 射线准备：零点射线、每 RayStep 一条法向射线（离零点/折点不足 RayStep 不插）、凹点 1 条 AJ、
'''      凸点 T1/T2（斜角模式再加 TJ 与前/后各 300 条虚拟平行射线），最后 SortRaysDt 重排并校验主键；
'''   ③ 每条射线按自身起点/方向/拉长系数生成放坡轮廓线，末级之后按末端控制规则延长 500 m 竖向高度，
'''      再依次做凹点截断平面、凸点截断平面（仅虚拟射线）、填挖分界截断平面、按地面删上下；
'''   ④ 剩余轮廓线逐段落图（挖洋红、填青）。
''' 复用零点/dt_slope_group/放坡参数/数模的既有计算链，不做断面链。
''' </summary>
Partial Public Class Command_SweepSlope

    ' ===== wftrimray / wftrimray2 图层与常量 =====
    Private Const TRIMRAY_LAYER As String = "HW_放坡_射线剖面"
    Private Const TRIMRAY2_LAYER As String = "HW_放坡_射线轮廓"
    Private Const TRIMRAY_TOE_LAYER As String = "HW_地形剖切_坡口线"
    ''' <summary>wftrimray3（含马道/边坡补插）的轮廓图层。</summary>
    Private Const TRIMRAY3_LAYER As String = "HW_地形剖切_轮廓"

    ''' <summary>放坡平面（挖填截断法）的马道线、边坡线图层。</summary>
    Private Const BERM_LINE_LAYER As String = "HW_地形剖切_马道线"
    Private Const SLOPE_LINE_LAYER As String = "HW_地形剖切_边坡线"

    ' ===== 线上属性（四类线共用一个程序名，靠「对象类型」字段区分）=====
    ''' <summary>地形剖切组唯一的 XData 程序名：轮廓线 / 坡口线 / 马道线 / 边坡线 / 设计纵线 /
    ''' 3D 面 / 平面构造物全挂在它下面，第一个字段固定是对象类型（取值见 OT_*）。</summary>
    Friend Const CUT_XDATA_APP As String = "HW_terrain"
    ''' <summary>统一 XData 的第一个字段：对象类型（取值见 OT_*）。</summary>
    Friend Const OT_CONTOUR As String = "轮廓线"
    Friend Const OT_TOE As String = "坡口线"
    Friend Const OT_BERM As String = "马道线"
    Friend Const OT_SLOPE As String = "边坡线"
    ''' <summary>设计纵线（轻量多段线，节点高程也记在同一程序名的 XData 里）。</summary>
    Friend Const OT_AXIS As String = "设计纵线"
    Friend Const OT_FACE As String = "3dface"
    ''' <summary>平面构造物（名字写在第二个字段）。</summary>
    Friend Const OT_PLANOBJ As String = "平面构造物"

    ''' <summary>
    ''' 轮廓 id、坡口线 id：全图单调递增的唯一标识。每次执行先取本图已有最大值续着走，
    ''' 保证同一张图上多次放坡、补画都不会重号（编号用实数写，不会被 16 位整数上限截断）。
    ''' </summary>
    Private Shared _profileId As Integer = 0
    Private Shared _toeLineId As Integer = 0
    ''' <summary>末级之后按末端控制规则延长的竖向高度(m)。</summary>
    Private Const TAIL_RISE As Double = 500.0
    ''' <summary>凸点斜角模式虚拟射线单侧条数上限（正常按坡口收回到截断平面即停，此为兜底）。</summary>
    Private Const TEX_RAY_COUNT As Integer = 300
    ''' <summary>
    ''' 斜角虚拟射线的偏移方向与射线方向的正弦下限（≈1.1°）：低于它两者几乎平行，
    ''' 沿纵线偏移换不来横向间距，布多少条都是同一位置的复制品（面上就是一片密集碎面），
    ''' 此时视为斜角退化，直接把步长放到极大，首条即收口，只留 T1/TJ/T2。
    ''' </summary>
    Private Const MITER_MIN_CROSS As Double = 0.02

    ''' <summary>交点表 dt_pkx（边坡 / 线号 / 序号 / X / Y / Z）：线号 = 零等值线追踪出的曲线编号。</summary>
    Private _toeDt As System.Data.DataTable = Nothing
    ''' <summary>交线追踪的诊断补充（设计面三角数、闭合环条数等），拼进命令栏回显。</summary>
    Private _toeLog As String = ""
    ''' <summary>已落图的马道线/边坡线（每段一条折线）及其所属边坡：坡口线不许穿越它们。</summary>


    ''' <summary>
    ''' 命令 wftrimray3：截断法向射线法（补插版）——在 wftrimray2 基础上增加「马道和边坡轮廓补插」：
    ''' 取各轮廓的马道点/边坡点，沿该线法向落到设计纵线上求桩号，该桩号不是凸点也不是凹点且不足 RayStep
    ''' 时补一条法向射线；若为凸点圆弧过渡且落在 T1~T2 扇形内，补一条角度射线并按旋转角重排该组编号。
    ''' </summary>
    <CommandMethod("wftrimray3")>
    Public Sub DrawTrimRayProfiles3()
        RunTrimRayProfiles(True, TRIMRAY3_LAYER, True)
    End Sub

    ''' <summary>
    ''' 命令 wfdiag：③ 放坡的诊断模式——与 wftrimray3 走同一条流程，只是把 _diagDump 打开，
    ''' 跑完往 %TEMP% 写 4 个 csv（wftestaj_rays / _pairs / _ridge / _tris），再打印四个图层的属性核对行。
    ''' 不挂面板：平时完全不执行、零开销；放坡出几何病害（缺面、棱线断、Z 不齐）时用它取原始数据。
    ''' </summary>
    <CommandMethod("wfdiag")>
    Public Sub DrawTrimRayProfilesDiag()
        _diagDump = True
        Try
            RunTrimRayProfiles(True, TRIMRAY3_LAYER, True)
        Finally
            _diagDump = False
        End Try
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        Using tr As Transaction = doc.Database.TransactionManager.StartTransaction()
            For Each pair As String() In New String()() {New String() {TRIMRAY3_LAYER, OT_CONTOUR},
                                                         New String() {TRIMRAY_TOE_LAYER, OT_TOE},
                                                         New String() {BERM_LINE_LAYER, OT_BERM},
                                                         New String() {SLOPE_LINE_LAYER, OT_SLOPE}}
                ed.WriteMessage(vbLf & prefix_name & DescribeLineXData(doc.Database, tr, pair(0), pair(1)))
            Next
            tr.Commit()
        End Using
        ed.WriteMessage(vbLf & prefix_name & "诊断 csv 已写到 " & IO.Path.GetTempPath() &
                        "：wftestaj_rays.csv（射线）、wftestaj_pairs.csv（配面）、wftestaj_ridge.csv（棱线）、wftestaj_tris.csv（三角）。")
    End Sub

    ''' <summary>清掉上一批放坡线（轮廓 / 射线轮廓 / 坡口线 / 马道线 / 边坡线图层上的全部对象），
    ''' 设计纵线图层、3D 面、边坡范围线都不动。删除前每个对象本来就要读一遍，顺手把轮廓线、
    ''' 坡口线的最大 id 一并取出来（原先为续号又单独把全图扫了四遍）。返回删除个数；
    ''' profileMax / toeMax 出参为本图已有的最大轮廓 id / 坡口线 id。</summary>
    Private Function EraseOldSlopeLines(db As Database, contourLayer As String,
                                        ByRef profileMax As Integer, ByRef toeMax As Integer) As Integer
        Dim layers As String() = {TRIMRAY3_LAYER, TRIMRAY2_LAYER, TRIMRAY_TOE_LAYER, BERM_LINE_LAYER, SLOPE_LINE_LAYER}
        Dim n As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            Dim ids As New List(Of ObjectId)()
            For Each oid As ObjectId In btr
                Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                If ent Is Nothing Then Continue For
                Dim hit As Boolean = False
                For Each nm As String In layers
                    If String.Equals(ent.Layer, nm, StringComparison.OrdinalIgnoreCase) Then hit = True : Exit For
                Next
                If Not hit Then Continue For
                ids.Add(oid)
                If String.Equals(ent.Layer, contourLayer, StringComparison.OrdinalIgnoreCase) Then
                    profileMax = Math.Max(profileMax, XDataRealField(ent, CUT_XDATA_APP, 2))
                ElseIf String.Equals(ent.Layer, TRIMRAY_TOE_LAYER, StringComparison.OrdinalIgnoreCase) Then
                    toeMax = Math.Max(toeMax, XDataRealField(ent, CUT_XDATA_APP, 1))
                End If
            Next
            For Each oid As ObjectId In ids
                Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForWrite), Entity)
                If ent IsNot Nothing Then
                    ent.Erase()
                    n += 1
                End If
            Next
            tr.Commit()
        End Using
        Return n
    End Function

    ''' <summary>wftrimray / wftrimray2 / wftrimray3 共同主体；withEndRays=True 时补起点终点射线并支持凸点扇形轮廓，
    ''' withBermFill=True 时增加马道和边坡轮廓补插（wftrimray3）。</summary>
    Private Sub RunTrimRayProfiles(withEndRays As Boolean, layerName As String,
                                   Optional withBermFill As Boolean = False,
                                   Optional autoVerts As List(Of Point3d) = Nothing,
                                   Optional autoNodeZ As Double() = Nothing,
                                   Optional autoPar As SlopeParams = Nothing,
                                   Optional autoTin As String = "")
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "截断法向射线法求坡脚线 " &
                        If(withBermFill, "wftrimray3", If(withEndRays, "wftrimray2", "wftrimray")))

        ' 1~3. 纵线、放坡方向与参数、数模。参数齐全时（自测）完全跳过交互与对话框
        Dim verts As List(Of Point3d) = autoVerts
        Dim nodeZ() As Double = autoNodeZ
        Dim par As SlopeParams = autoPar
        Dim model As TerrainModel = Nothing
        If verts Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "请选择设计纵线（须已设置各节点设计高程）……")
            Dim lineId As ObjectId
            If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return
            verts = Command_HwSlope.AxisVertices(db, lineId)
            If verts.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
                Return
            End If
            Dim zErr As String = ""
            nodeZ = New Double(verts.Count - 1) {}
            If Not Command_HwSlope.TryReadNodeZ(db, lineId, verts.Count, nodeZ, zErr) Then
                ed.WriteMessage(vbLf & prefix_name & zErr & "命令退出。")
                Return
            End If

            ' 2. 放坡方向与放坡参数
            Dim rightSide As Boolean = PromptHelper.GetBinaryChoice(ed, "放坡方向（相对设计纵线前进方向）", "右侧", "左侧")
            _sideLeft = Not rightSide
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
                    ed.WriteMessage(vbLf & prefix_name & "已取消，未进行计算。")
                    Return
                End If
                par = f.ResultParams
            End Using
            _par = par

            ' 3. 数模
            model = Command_TinSection.LoadModel(db, ed)
            If model Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，命令退出。")
                Return
            End If
            _model = model
        Else
            ' 自测：放坡方向取右侧（与人工默认一致），数模按给定路径绑定
            _sideLeft = False
            _par = par
            If Not String.IsNullOrEmpty(autoTin) Then
                Dim ter As String = TinModelManager.LoadAndBind(db, ed, autoTin)
                If ter <> "" Then
                    ed.WriteMessage(vbLf & prefix_name & "自测：数模绑定失败 —— " & ter)
                    Return
                End If
            End If
            model = TinModelManager.Current
            If model Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "自测：没有可用数模。")
                Return
            End If
            _model = model
        End If

        ' 4. 零点 + dt_slope_group（零点按设计纵线与数模三角面求交，口径不变）
        Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(verts, nodeZ)
        Dim badZero As Double = FirstZeroOnTurn(verts, zeros, _sideLeft)
        If Not Double.IsNaN(badZero) Then
            ' 规格：零点不能是凸点或凹点——桩号性质必须唯一（普通点零点/普通点非零点/凹点/凸点）
            Dim msg As String = "零点落在设计纵线转折点上（桩号 " & StationHelper.FormatStation(CDec(badZero)) &
                                "），桩号性质不唯一；零点不允许是凸点或凹点，命令终止。"
            ed.WriteMessage(vbLf & prefix_name & msg)
            System.Windows.Forms.MessageBox.Show(msg, "放坡（截断向射线·轮廓线）",
                                                System.Windows.Forms.MessageBoxButtons.OK,
                                                System.Windows.Forms.MessageBoxIcon.Warning)
            Return
        End If
        _groups = BuildSlopeGroups(verts, nodeZ, zeros)
        BuildDesignLineTable(verts, nodeZ)

        ' 5. 射线准备：零点射线 + 法向射线 + 凹点 AJ + 凸点 T1/TJ/TX1/TX2/T2（只布射线，不算断面）
        Dim dt As New List(Of SlopeRay)()
        AddZeroRays(zeros, dt)
        Dim chinePlanes As New List(Of ChinePlane)()
        Dim miterPlanes As New List(Of ChinePlane)()
        Dim fans As New List(Of ConvexFan)()
        BuildTrimRays(verts, nodeZ, dt, chinePlanes, miterPlanes, withEndRays, fans)
        Try
            SortRaysDt(dt)      ' 桩号升序、同桩号按射线编号升序；末尾校验 (桩号,射线编号) 主键唯一
        Catch ex As System.InvalidOperationException
            System.Windows.Forms.MessageBox.Show(ex.Message, "放坡（截断向射线·轮廓线）",
                                                System.Windows.Forms.MessageBoxButtons.OK,
                                                System.Windows.Forms.MessageBoxIcon.Warning)
            Return
        End Try

        ' 5.1 清掉上一批放坡线，避免新旧叠加（设计纵线图层、3D 面与范围线不动）；
        ' 续号上限在同一次遍历里取出，多次放坡不重号（老图旧程序名里的也一并算上）
        Dim profileMax As Integer = 0, toeMax As Integer = 0
        Dim oldCnt As Integer = EraseOldSlopeLines(db, layerName, profileMax, toeMax)
        If oldCnt > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "已清除上一批放坡线 " & oldCnt &
                            " 个（轮廓 / 坡口线 / 马道线 / 边坡线图层上的对象），设计纵线保留。")
        End If

        ' 6. 第一遍：建轮廓（填挖分界截断 + 删上下）、回填终点序列（凹点平面本遍完全不参与）
        Dim profCnt As Integer = 0, pieceCnt As Integer = 0, segCnt As Integer = 0
        Dim cntNoGroup As Integer = 0, cntOff As Integer = 0, cntNoPiece As Integer = 0
        Dim cntKind As New Dictionary(Of String, Integer)()     ' 已落图射线按性质计数
        Dim cntNoToe As New Dictionary(Of String, Integer)()    ' 未落图射线按性质计数
        Dim cache As New Dictionary(Of SlopeRay, List(Of List(Of Point3d)))()
        ' 未按地面切分的完整轮廓：设计面构面用（交线要在整片设计面上追踪，被埋段也得有面）。
        Dim cacheFull As New Dictionary(Of SlopeRay, List(Of Point3d))()
        For Each r As SlopeRay In dt
            Dim g As SlopeGroup = Nothing
            Dim isCut As Boolean = False
            Dim why As String = RayGroup(r, g, isCut)
            If why = "ZERO" Then Continue For
            If why = "GROUP" Then cntNoGroup += 1 : Continue For
            If why = "OFF" Then cntOff += 1 : Continue For
            Dim truncated As Boolean = False
            Dim fullPts As List(Of Point3d) = Nothing
            Dim pieces As List(Of List(Of Point3d)) =
                RayPieces(r, g, isCut, miterPlanes, Nothing, verts, nodeZ, truncated, fullPts)
            If pieces Is Nothing Then Continue For
            cache(r) = pieces
            If fullPts IsNot Nothing AndAlso fullPts.Count >= 2 Then cacheFull(r) = fullPts
            If pieces.Count = 0 Then cntNoPiece += 1 : Continue For
            ' TJ 双终点已由临界射线 BTLS/ATLS 给出 TD1/TD2，不被自身碎段覆盖
            If r.Kind <> RK_CONVEX_TRIM Then
                FillEndPts(r, pieces)     ' 第1段末点；第2段起起点和末点都登记
                SetRayEnd(r, pieces)
            End If
        Next
        ' 7. 凹点两侧临界射线 S1/S2（不入射线 dt）→ AD1/AD2 桩号窗口 + AJ 双终点
        ResolveChineCriticalPts(dt, chinePlanes, verts, nodeZ)

        Dim fillCnt As Integer = 0
        Dim featStat(2) As Integer    ' 补插点：总数 / 不满足桩号规则 / 算不出轮廓

        ' 8. 第二遍：只把射线 AD1~AD2 之间的轮廓（AJ 自身用其所属平面）与凹点截断平面求交并截断，然后落图
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(
                CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)(BlockTableRecord.ModelSpace),
                OpenMode.ForWrite), BlockTableRecord)
            Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, layerName)
            Dim toeLayerId As ObjectId = TextHelper.EnsureLayer(db, tr, TRIMRAY_TOE_LAYER)
            ' 线属性的程序名先注册（四类线共用一个程序名，对象类型写在第一个字段）；
            ' 轮廓 id / 坡口线 id 从本图已有最大值续着走（老图旧程序名里的也一并算上），多次放坡不重号
            XDataHelper.EnsureRegApp(db, tr, CUT_XDATA_APP)
            _profileId = Math.Max(_profileId, profileMax)
            _toeLineId = Math.Max(_toeLineId, toeMax)
            ' 7.5 放坡平面（挖填截断法）的马道线、边坡线落图，并按各线端点补插射线（仅 wftrimray3）
            If withBermFill Then
                fillCnt = InsertFeatureRays(dt, cache, cacheFull, fans, miterPlanes, verts, nodeZ, db, tr, btr, featStat)
                Try
                    SortRaysDt(dt)
                Catch ex As System.InvalidOperationException
                    System.Windows.Forms.MessageBox.Show(ex.Message, "放坡（截断向射线·轮廓线）",
                                                        System.Windows.Forms.MessageBoxButtons.OK,
                                                        System.Windows.Forms.MessageBoxIcon.Warning)
                    Return
                End Try
            End If
            For Each r As SlopeRay In dt
                If r.StationKind = SK_ZERO Then Continue For
                Dim pieces As List(Of List(Of Point3d)) = Nothing
                If Not cache.TryGetValue(r, pieces) Then Continue For
                If pieces Is Nothing OrElse pieces.Count = 0 Then Continue For
                Dim g As SlopeGroup = Nothing
                Dim isCut As Boolean = False
                If RayGroup(r, g, isCut) <> "" Then Continue For
                ' 选截断平面：AJ 用自身所属平面；其余射线的桩号落在某个凹点 AD1~AD2 窗口内才截断
                Dim cp As ChinePlane
                Dim doCut As Boolean = False
                For k As Integer = 0 To chinePlanes.Count - 1
                    If r.Kind = RK_CHINE_TRIM Then
                        If Math.Abs(chinePlanes(k).Station - r.Station) <= Eps Then cp = chinePlanes(k) : doCut = True
                    ElseIf InChineWindow(chinePlanes(k), r.Station) Then
                        cp = chinePlanes(k) : doCut = True
                    End If
                Next
                If doCut Then
                    ' 规格：删除自平面交点至轮廓终点（500 m 延伸端）的部分，截断点 xyz 取该截断点
                    Dim truncated As Boolean = False
                    Dim fullPts As List(Of Point3d) = Nothing
                    pieces = RayPieces(r, g, isCut, miterPlanes, cp, verts, nodeZ, truncated, fullPts)
                    If pieces Is Nothing OrElse pieces.Count = 0 Then Continue For
                    cache(r) = pieces
                    If fullPts IsNot Nothing AndAlso fullPts.Count >= 2 Then cacheFull(r) = fullPts
                    ' 被该平面截断的非 AJ 轮廓：轮廓已定形，照样落图；只是没有坡口点、不入坡口线
                    If truncated AndAlso r.Kind = RK_NORMAL Then
                        r.Kind = RK_NO_TOE
                        cntNoToe(r.Kind) = CInt(If(cntNoToe.ContainsKey(r.Kind), cntNoToe(r.Kind), 0)) + 1
                    End If
                    ' 棱线射线（TJ 凸点 / AJ 凹点）的双终点由临界射线给出，不被本遍碎段覆盖
                    If r.Kind <> RK_CONVEX_TRIM AndAlso r.Kind <> RK_CHINE_TRIM Then
                        FillEndPts(r, pieces)
                        SetRayEnd(r, pieces)
                    End If
                End If
                profCnt += 1
                cntKind(r.Kind) = CInt(If(cntKind.ContainsKey(r.Kind), cntKind(r.Kind), 0)) + 1
                pieceCnt += DrawPieces(pieces, RayKindAci(r.Kind), tr, btr, layerId, segCnt, r, g)
            Next
            ' 设计面三角：按射线 dt 桩号顺序把相邻轮廓（含斜角处的 TJ/AJ 收口）两两铺成面，供 wf3dface 使用
            BuildRayFaceTris(dt, cache, verts, nodeZ)
            If _diagDump Then DumpRayDiag(dt, cache)
            ' 坡口线：从射线 dt 逐条取坡口点回填坡口线 dt，再按边坡段连三维多段线落图
            ' （平面坡口线只认这张表：wftrimray3 回填，wfpplantrim3d / 立面 / 算量按段读）
            BuildToeDt(dt)
            Dim toeCnt As Integer = DrawToeFromDt(tr, btr, toeLayerId)
            Dim toeRows As Integer = If(_planToeDt Is Nothing, 0, _planToeDt.Rows.Count)
            ed.WriteMessage(vbLf & prefix_name & "坡口线 " & toeCnt & " 条，坡口点 " & toeRows &
                            " 个（dt坡口线：id / 边坡编号 / 边坡名称 / 边坡类型 / 分段编号 / X / Y / Z）" &
                            If(String.IsNullOrEmpty(_toeCornerLog), "", "；" & _toeCornerLog) & "。")
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "完成：射线 " & dt.Count & " 条（凸点棱线 " & miterPlanes.Count & If(withBermFill, "、马道/边坡补插 " & fillCnt &
                        "（端点 " & featStat(0) & "：桩号规则跳过 " & featStat(1) & "、算不出轮廓 " & featStat(2) & "）", "") &
                        "），轮廓线 " & profCnt & " 条，剩余 " & pieceCnt &
                        " 段（" & segCnt & " 个线段），桩号步长 " & RayStep & " m，图层 " & layerName & "。")
        ' 落图分布（便于核对「法向射线/凸点起始/凸点终止」是否真的画出来了）
        Dim kindInfo As String = ""
        For Each kv As KeyValuePair(Of String, Integer) In cntKind
            kindInfo &= "；" & kv.Key & " " & kv.Value & " 条"
        Next
        Dim missInfo As String = ""
        For Each kv As KeyValuePair(Of String, Integer) In cntNoToe
            missInfo &= "；" & kv.Key & " " & kv.Value & " 条"
        Next
        ed.WriteMessage(vbLf & prefix_name & "已落图" & kindInfo & vbLf & prefix_name &
                        "无坡口点（已落图、不入坡口线）" & missInfo & "；未落图：无保留碎段 " & cntNoPiece &
                        " 条；无所属边坡 " & cntNoGroup & " 条；该类型放坡已关闭 " & cntOff & " 条。")

        ' 3D 面：放坡成果（射线 dt 铺好的三角）直接落成 3DFACE，与 wf3dface 同一套代码；
        ' 算量、三维剖切（剖设计面）、3D 属性查询都读这批面。
        ' 自动生成时面层保持不可见，图面只留线；要看面时运行 wf3dface（会重算并把面层打开）。
        If withBermFill Then BuildSlopeFaces(False)
    End Sub

    ''' <summary>零点射线入表：桩号性质=普通点（零点）、射线性质=法向射线、长度 0。</summary>
    Private Sub AddZeroRays(zeros As List(Of ZeroPointInfo), dt As List(Of SlopeRay))
        For Each z As ZeroPointInfo In zeros
            Dim r As New SlopeRay()
            r.Station = z.Station
            r.Sx = z.X : r.Sy = z.Y : r.Ex = z.X : r.Ey = z.Y
            r.Len_2d = 0.0 : r.Len_3d = 0.0
            r.DirX = z.DirX : r.DirY = z.DirY : r.Sz = z.DesignZ
            r.StationKind = SK_ZERO : r.Kind = RK_NORMAL : r.RayNo = 0
            dt.Add(r)
        Next
    End Sub

    ''' <summary>射线所属边坡段：补插射线用产生方给定的边坡；虚拟射线按射线直线与纵线交点的桩号
    ''' （ProjSta）定，其余按射线桩号。</summary>
    Private Function GroupOfRay(r As SlopeRay) As SlopeGroup
        If r.HintGrp IsNot Nothing Then Return r.HintGrp
        Dim g As SlopeGroup = GroupAtStation(If(Double.IsNaN(r.ProjSta), r.Station, r.ProjSta))
        If g IsNot Nothing Then Return g
        Return GroupAtStation(r.Station)
    End Function

    ''' <summary>射线出轮廓的前置条件：返回空串=可算，否则返回跳过原因（ZERO/GROUP/OFF）。</summary>
    Private Function RayGroup(r As SlopeRay, ByRef g As SlopeGroup, ByRef isCut As Boolean) As String
        If r.StationKind = SK_ZERO Then Return "ZERO"
        g = GroupOfRay(r)
        ' 纵线终点射线可能恰好落在 dt_slope_group 端点之外，按最末一段边坡处理
        If g Is Nothing AndAlso _groups.Count > 0 AndAlso
           r.Station >= _groups(_groups.Count - 1).EndStation - Eps Then g = _groups(_groups.Count - 1)
        If g Is Nothing Then Return "GROUP"
        isCut = Not g.IsFill
        If (isCut AndAlso Not _par.DoCut) OrElse (Not isCut AndAlso Not _par.DoFill) Then Return "OFF"
        Return ""
    End Function

    ''' <summary>按射线 dt 桩号顺序铺出的设计面三角（wf3dface 用它；跑过 ⑥ 放坡后才有值）。</summary>
    Friend Shared _rayFaceTris As List(Of Preview3DTri) = Nothing

    ''' <summary>诊断开关（wfdiag 置位）：置位时把射线与轮廓首段导出到临时 CSV，不改变任何几何。</summary>
    Friend Shared _diagDump As Boolean = False

    ''' <summary>
    ''' 设计面三角：按射线 dt 的桩号顺序（即沿设计纵线方向）逐条取落图轮廓的地面以上那段，相邻两条两两成面，
    ''' 因此 3D 面在地面（填挖分界）处自然截断。
    ''' 凸点虚拟射线的轮廓被棱线截断、头上少了几级，成面前先用 TJ 轮廓在折点至截断点之间的节点补齐；
    ''' 补齐后虚拟射线与 TJ 共用同一批棱线节点，按高程配对就是同级配同级。
    ''' 凹点窗口内被竖直截断平面剪过的射线（RK_NO_TOE）留下的只是棱线外侧那半截，不属于这一侧的设计面：
    ''' 棱线两侧各是一张平面、棱线只是两平面的交线，这一侧由窗口前（后）最后一条整轮廓直接与 AJ 棱线配出，
    ''' 半截链一律不参与成面（拿它配棱线只会在棱线上竖着长出一串零宽幕布三角）。
    ''' </summary>
    Private Sub BuildRayFaceTris(dt As List(Of SlopeRay), segs As Dictionary(Of SlopeRay, List(Of List(Of Point3d))),
                                 verts As List(Of Point3d), nodeZ As Double())
        Dim res As New List(Of Preview3DTri)()
        Dim prevPts As List(Of Point3d) = Nothing
        Dim prevKinks As List(Of Point3d) = Nothing
        Dim prevFill As Boolean = False
        Dim prevGrp As Integer = 0
        Dim prevRay As SlopeRay = Nothing
        _pairDumpNo = 0 : _pairRayA = Nothing : _pairRayB = Nothing : _closeSkipNo = 0
        _holeFillNo = 0 : _holeFillArea = 0.0 : _bladeHoles.Clear()
        For Each r As SlopeRay In dt
            Dim g As SlopeGroup = Nothing
            Dim isCut As Boolean = False
            If RayGroup(r, g, isCut) <> "" Then Continue For
            ' 凹点窗口内的半截链既不自己成面，也不当「上一链」：窗口前那条整轮廓直接与 AJ 棱线配对
            If r.Kind = RK_NO_TOE Then Continue For
            Dim own As List(Of Point3d) = FirstPiece(segs, r)
            If own Is Nothing OrElse own.Count < 2 Then Continue For
            Dim pts As List(Of Point3d) = DropStubNodes(own)
            Dim edgePts As List(Of Point3d) = Nothing
            Dim edge As SlopeRay = FindEdgeRay(dt, r)
            If edge IsNot Nothing Then
                edgePts = FirstPiece(segs, edge)
                If edgePts IsNot Nothing Then pts = DropStubNodes(RidgeHeadChain(edge, edgePts, pts))
            End If
            ' 棱线（TJ/AJ）参与的那一对轮廓与普通相邻对同规则：配对按节点高程对齐、走到链尾全部收口，
            ' 不设链头距离门槛（棱线两侧本来就隔着一段棱线，见 CanPair）
            If prevPts IsNot Nothing AndAlso CanPair(prevRay, prevPts, prevFill, r, pts, Not isCut) Then
                ' AddChainFaces 的两个布尔量是「是否填方」：这里原先直接传 isCut，全表挖/填标反
                ' （填方坡面从设计线外降、挖方外升，标反后配色、按挖填分组的算量与诊断筛选全反）
                ' 级别按高程定，基准取本对轮廓所在桩号的设计高程（链头被截断时不能拿链头高程当基准）
                _chainBaseZ = DesignZAtStation(verts, nodeZ, r.Station)
                _pairRayA = prevRay : _pairRayB = r
                _kinkPts = If(prevKinks, edgePts)
                AddChainFaces(res, prevPts, prevFill, prevGrp, pts, Not isCut, g.No)
                _kinkPts = Nothing
            ElseIf prevPts IsNot Nothing Then
                _pairRayA = prevRay : _pairRayB = r
                DumpPairSkip("链头相距 " & J(PlanDist(prevPts(0), pts(0))) & "m ＞ " & FACE_SEAM_GAP & "m，跨段不配")
            End If
            prevPts = pts : prevFill = Not isCut : prevGrp = g.No : prevRay = r : prevKinks = edgePts
        Next
        FillSmallHoles(res)
        _rayFaceTris = res
        If _closeSkipNo > 0 OrElse _holeFillNo > 0 Then
            Dim doc As Document = Application.DocumentManager.MdiActiveDocument
            If doc IsNot Nothing Then
                If _closeSkipNo > 0 Then
                    doc.Editor.WriteMessage(vbLf & prefix_name & "收口处近竖直片 " & _closeSkipNo &
                                            " 片未铺（一侧已交地、对侧还在下一级，那块在地面以下）")
                End If
                If _holeFillNo > 0 Then
                    doc.Editor.WriteMessage(vbLf & prefix_name & "补闭合缝 " & _holeFillNo & " 处、合计 " &
                                            _holeFillArea.ToString("0.000") & " m²（棱线顶点处漏片，按相邻面料别补上）")
                End If
            End If
        End If
        DumpFaceTris(res)
    End Sub

    ''' <summary>自测用导出：成面三角逐片原始坐标，写 %TEMP%\wftestaj_tris.csv。纯诊断，不参与几何计算。</summary>
    Private Shared Sub DumpFaceTris(res As List(Of Preview3DTri))
        If Not _diagDump Then Return
        Dim sb As New Text.StringBuilder()
        sb.AppendLine("X0,Y0,Z0,X1,Y1,Z1,X2,Y2,Z2,填方,级别,马道,分组")
        For Each t As Preview3DTri In res
            sb.AppendLine(J(t.X0) & "," & J(t.Y0) & "," & J(t.Z0) & "," & J(t.X1) & "," & J(t.Y1) & "," & J(t.Z1) & "," &
                          J(t.X2) & "," & J(t.Y2) & "," & J(t.Z2) & "," & If(t.IsFill, 1, 0) & "," & t.Level & "," &
                          If(t.IsBerm, 1, 0) & "," & t.GroupNo)
        Next
        IO.File.WriteAllText(IO.Path.Combine(IO.Path.GetTempPath(), "wftestaj_tris.csv"), sb.ToString(), Text.Encoding.UTF8)
    End Sub

    ''' <summary>
    ''' 自测用导出：每条射线的桩号、性质、起点、落图段数、首段点数/长度/首末点，写 %TEMP%\wftestaj_rays.csv。
    ''' 纯诊断，不参与任何几何计算。
    ''' </summary>
    Private Sub DumpRayDiag(dt As List(Of SlopeRay), segs As Dictionary(Of SlopeRay, List(Of List(Of Point3d))))
        Dim sb As New Text.StringBuilder()
        sb.AppendLine("编号,桩号,性质,挖填,起点X,起点Y,起点Z,段数,首段点数,首段长度,首段末X,首段末Y,首段末Z,末段末X,末段末Y,末段末Z")
        For Each r As SlopeRay In dt
            Dim g As SlopeGroup = Nothing
            Dim isCut As Boolean = False
            Dim why As String = RayGroup(r, g, isCut)
            Dim pieces As List(Of List(Of Point3d)) = Nothing
            segs.TryGetValue(r, pieces)
            Dim n As Integer = If(pieces Is Nothing, 0, pieces.Count)
            Dim cnt0 As Integer = 0
            Dim len0 As Double = 0
            Dim end0 As String = ",,"
            Dim endN As String = ",,"
            If n > 0 AndAlso pieces(0).Count > 0 Then
                cnt0 = pieces(0).Count
                For i As Integer = 1 To cnt0 - 1
                    len0 += Dist3d(pieces(0)(i - 1), pieces(0)(i))
                Next
                Dim p0 As Point3d = pieces(0)(cnt0 - 1)
                end0 = J(p0.X) & "," & J(p0.Y) & "," & J(p0.Z)
                Dim pn As Point3d = pieces(n - 1)(pieces(n - 1).Count - 1)
                endN = J(pn.X) & "," & J(pn.Y) & "," & J(pn.Z)
            End If
            Dim cutFill As String = If(why = "", If(isCut, "挖", "填"), why)
            sb.AppendLine(r.RayNo & "," & J(r.Station) & "," & r.Kind & "," & cutFill & "," &
                          J(r.Sx) & "," & J(r.Sy) & "," & J(r.Sz) & "," & n & "," & cnt0 & "," &
                          J(len0) & "," & end0 & "," & endN)
        Next
        IO.File.WriteAllText(IO.Path.Combine(IO.Path.GetTempPath(), "wftestaj_rays.csv"),
                             sb.ToString(), Text.Encoding.UTF8)
        ' 棱线（TJ/AJ）逐节点导出，附限值口径，用于核对棱线长度
        Dim rg As New Text.StringBuilder()
        rg.AppendLine("编号,性质,挖填,Scale,设计面偏距,自身交点偏距,节点序号,偏距,X,Y,Z")
        For Each r As SlopeRay In dt
            If r.Kind <> RK_CHINE_TRIM AndAlso r.Kind <> RK_CONVEX_TRIM Then Continue For
            Dim g As SlopeGroup = Nothing
            Dim isCut As Boolean = False
            RayGroup(r, g, isCut)
            Dim pieces As List(Of List(Of Point3d)) = Nothing
            segs.TryGetValue(r, pieces)
            If pieces Is Nothing OrElse pieces.Count = 0 Then Continue For
            Dim des As Double = RidgeDesignOffset(r, isCut)
            Dim crs As Double = FirstCrossOffset(BuildProfileAt(r.Sx, r.Sy, r.Sz, r.DirX, r.DirY, isCut, r.Scale), isCut)
            Dim i As Integer = 0
            For Each p As Point3d In pieces(0)
                Dim u As Double = (p.X - r.Sx) * r.DirX + (p.Y - r.Sy) * r.DirY
                rg.AppendLine(r.RayNo & "," & r.Kind & "," & If(isCut, "挖", "填") & "," & J(r.Scale) & "," &
                              J(des) & "," & J(crs) & "," & i & "," & J(u) & "," & J(p.X) & "," & J(p.Y) & "," & J(p.Z))
                i += 1
            Next
        Next
        IO.File.WriteAllText(IO.Path.Combine(IO.Path.GetTempPath(), "wftestaj_ridge.csv"),
                             rg.ToString(), Text.Encoding.UTF8)
    End Sub

    ''' <summary>
    ''' 相邻两链起点相距超过此值（m）即不是同一片设计面：不配对成面。相邻射线步长 0.5m，正常配对远小于此值；
    ''' 跨越填挖/边坡段分界、桩号跳变时两链头相隔几十米，硬配就会把上一段的链尾与下一段的链头拉成跨级长条面。
    ''' </summary>
    Private Const FACE_SEAM_GAP As Double = 2.0

    ''' <summary>
    ''' 两链能否成面。棱线（IsRidgeRay）参与的那一对放宽到「挖填同类即配」：棱线两侧本来就隔着一段棱线（凹点处可达十几米），
    ''' 拿链头距离卡会把整对丢掉、在棱线处漏一条三角带；配出来的面宽由棱线走向决定，头高差由 AddChainFaces 裁头对齐。
    ''' 其余相邻射线仍按链头距离判断是否同一片设计面。
    ''' </summary>
    Private Shared Function CanPair(prevRay As SlopeRay, prevPts As List(Of Point3d), prevFill As Boolean,
                                    r As SlopeRay, pts As List(Of Point3d), isFill As Boolean) As Boolean
        If IsRidgeRay(prevRay) OrElse IsRidgeRay(r) Then Return prevFill = isFill
        Return PlanDist(prevPts(0), pts(0)) <= FACE_SEAM_GAP
    End Function

    ''' <summary>射线落图轮廓的第 1 段（地面以上那段：轮廓已按地面切分，成面只取这一段就在地面处截断）。</summary>
    Private Shared Function FirstPiece(segs As Dictionary(Of SlopeRay, List(Of List(Of Point3d))),
                                       r As SlopeRay) As List(Of Point3d)
        Dim pieces As List(Of List(Of Point3d)) = Nothing
        If Not segs.TryGetValue(r, pieces) OrElse pieces Is Nothing OrElse pieces.Count = 0 Then Return Nothing
        Return pieces(0)
    End Function

    ''' <summary>
    ''' 凸点处要一起围面的棱线射线：锥角虚拟射线 → 同桩号的 TJ；其余射线不成棱线面。
    ''' （凹点半截链 RK_NO_TOE 已不参与成面，不再需要找 AJ 来顶替链头）
    ''' </summary>
    Private Shared Function FindEdgeRay(dt As List(Of SlopeRay), r As SlopeRay) As SlopeRay
        If Not (r.Kind = RK_MITER_VIRTUAL OrElse r.Kind = RK_MT_BERM_FILL OrElse
                r.Kind = RK_MT_SLOPE_FILL) Then Return Nothing
        For Each o As SlopeRay In dt
            If o.Kind = RK_CONVEX_TRIM AndAlso Math.Abs(o.Station - r.Station) <= 1.0E-6 Then Return o
        Next
        Return Nothing
    End Function

    ''' <summary>
    ''' 成面链的首点对齐到棱线（TJ/AJ）轮廓上：首点虽落在棱线直线上，高程却按前段坡率算、与棱线差一截，
    ''' 用棱线上同偏距的插值点顶替，马道处就不会顶出小尖。
    ''' 只换首点、不补前缀：补前缀会让同一锥坡内各条虚拟射线的头部节点数随偏移量变化，
    ''' 相邻两链结构不一致，按序号配对就整条带错开一级、翻出跨级斜条三角；
    ''' TJ 与相邻射线之间那块头部区域本来就该由三角扇覆盖（两侧转折点方向不平行，四点必翘曲）。
    ''' </summary>
    Private Shared Function RidgeHeadChain(edge As SlopeRay, edgePts As List(Of Point3d),
                                           pts As List(Of Point3d)) As List(Of Point3d)
        If edgePts Is Nothing OrElse edgePts.Count < 2 OrElse pts Is Nothing OrElse pts.Count < 2 Then Return pts
        Dim u0 As Double = (pts(0).X - edge.Sx) * edge.DirX + (pts(0).Y - edge.Sy) * edge.DirY
        If u0 <= Eps Then Return pts
        Dim copy As New List(Of Point3d)(pts)
        copy(0) = PointAtOffset(edgePts, edge.DirX, edge.DirY, u0)
        Return copy
    End Function

    ''' <summary>轮廓头部冗余节点的合并容差（m）：与前一节点近重合的点留着会让相邻两链序号错开一格。</summary>
    Private Const CHAIN_STUB_TOL As Double = 0.15
    ''' <summary>
    ''' 两条轮廓同一级边界的判定容差（m）：节点高程差在此以内即视为同一级马道/边坡分界，这一格四点整体
    ''' 配对成四边。取 2cm——同一条马道在两条轮廓上本就是同一设计高程，差值只来自数值舍入与截断平移，
    ''' 而相邻两级的间距是 10m 级，不会误配。
    ''' </summary>
    Private Const CHAIN_Z_TOL As Double = 0.02
    ''' <summary>两条轮廓头部水平距离小于此值（m）不铺面：凹点窗口内加密射线头都挤在棱线上，铺出来是零宽细条。</summary>
    Private Const FACE_MIN_STRIP As Double = 0.25
    ''' <summary>
    ''' 收口「幕布」三角的判据：投影面积与空间面积之比小于此值即立面陡过约 70°（cos70°≈0.34）。
    ''' 一侧轮廓已到交地端、另一侧还往下铺时，拿交地点直接连对侧的马道点/下一级点，就会在棱线一带立起这种片
    ''' （投影几十厘米、空间面积一两平米，跨了坡面与马道，斜角模式 TJ 射线处最典型）。设计面最陡的挖方坡
    ''' 1:0.5 也只有 63°（比值 0.45），正常收口片都在 0.45 以上，不会误伤。
    ''' </summary>
    Private Const FACE_BLADE_RATIO As Double = 0.35

    ''' <summary>本轮成面因近乎竖直放弃收口的片数（命令栏上报，0 时不出声）。</summary>
    Private Shared _closeSkipNo As Integer = 0
    ''' <summary>本轮刻意不铺的幕布片三点：补闭合缝时避开这些位置，否则又把一片竖面补回来。</summary>
    Private Shared _bladeHoles As New List(Of Point3d())()

    ''' <summary>
    ''' 去掉轮廓里与前一节点近重合的冗余节点（射线头部的重复点、截断残余点、收口碎点），首末点保留。
    ''' 这类点本身面积≈0，但会让这条链的节点序号整体偏移一格，按序号配对时同一级被配到上一级，
    ''' 整条带就翻成跨级斜条三角；先合并掉，两链才同级对同级。
    ''' </summary>
    Private Shared Function DropStubNodes(pts As List(Of Point3d)) As List(Of Point3d)
        If pts Is Nothing OrElse pts.Count < 3 Then Return pts
        Dim res As New List(Of Point3d)(pts.Count)
        res.Add(pts(0))
        For k As Integer = 1 To pts.Count - 2
            If Dist3d(pts(k), res(res.Count - 1)) > CHAIN_STUB_TOL Then res.Add(pts(k))
        Next
        res.Add(pts(pts.Count - 1))
        Return If(res.Count < 3, pts, res)
    End Function

    ''' <summary>
    ''' 两条轮廓逐段的配对步骤（成面用）。按「节点高程」对齐而不是按节点序号：
    ''' 各级马道、各级边坡分界在相邻两条轮廓上是同一设计高程（棱线的坡面只是被 1/cos 拉长，高程不变），
    ''' 而头部多一个截断点或碎点时按序号配对会整体串一级，整条带翻成跨级长斜条三角。
    ''' 每步返回 {类型, 甲段序号, 乙段序号}：0=两侧同级（配一片四边），1=只有甲有这段（三角），
    ''' 2=只有乙有这段（三角）；段序号均在本链「节点数−1」以内。配对一直走到两链链尾，一侧走完后
    ''' 另一侧剩余段全部收口到其末点——两侧本就是同一片设计面，棱线只是两平面的交线，不收口就是留白。
    ''' </summary>
    Friend Shared Function ChainPairSteps(za As Double(), zb As Double()) As List(Of Integer())
        Dim res As New List(Of Integer())()
        Dim scl As Double = Math.Sign(za(za.Length - 1) - za(0))
        If scl = 0.0 Then scl = 1.0
        Dim i As Integer = 0, j As Integer = 0
        While i < za.Length - 1 OrElse j < zb.Length - 1
            Dim canA As Boolean = i < za.Length - 1
            Dim canB As Boolean = j < zb.Length - 1
            Dim diff As Double = If(canA AndAlso canB, scl * (za(i + 1) - zb(j + 1)), 0.0)
            If canA AndAlso canB AndAlso Math.Abs(diff) <= CHAIN_Z_TOL Then
                res.Add(New Integer() {0, i, j}) : i += 1 : j += 1
            ElseIf canA AndAlso (Not canB OrElse diff < 0.0) Then
                res.Add(New Integer() {1, i, j}) : i += 1
            Else
                res.Add(New Integer() {2, i, j}) : j += 1
            End If
        End While
        Return res
    End Function

    ''' <summary>轮廓逐点高程数组（配对与分级都只用它，不另存结构）。</summary>
    Private Shared Function NodeZs(pts As List(Of Point3d)) As Double()
        Dim res(pts.Count - 1) As Double
        For k As Integer = 0 To pts.Count - 1
            res(k) = pts(k).Z
        Next
        Return res
    End Function

    ''' <summary>两条轮廓之间铺三角带：同级各段配成一片四边（两片三角），只有一侧有的段收口成三角。
    ''' 每片三角带上所属边坡、级别与马道标记，供 3D 面定色与分级面积统计。</summary>
    Private Shared Sub AddChainFaces(res As List(Of Preview3DTri),
                                     na As List(Of Point3d), fillA As Boolean, grpA As Integer,
                                     nb As List(Of Point3d), fillB As Boolean, grpB As Integer)
        If na Is Nothing OrElse nb Is Nothing OrElse na.Count < 2 OrElse nb.Count < 2 Then Return
        ' 两条轮廓完全重合（同位插入的补插射线）：它们之间铺出来只是一叠零宽细条，不铺面。
        ' 只比链头不行：凸点锥角里相邻两条射线的链头都落在棱线上、可能只隔 0.2m，
        ' 两条链整条也斜着错开 0.1~0.4m，中间那块锥面是一条 7m 长的窄带，按链头卡就会漏成一道缝。
        If NearDuplicate(na, nb) Then
            DumpPairSkip("两链重合（逐点距均≤" & CHAIN_Z_TOL & "m），整条不铺")
            Return
        End If
        ' 头部高程对不齐：窗口内射线被截断平面切掉了头部（只留交点往下），棱线仍从顶点起，
        ' 两条链头高差可达 8m，全段只能靠收口三角兜住，就是从设计点斜铺到一级坡面的那束楔形面。
        ' 先把两链裁到公共高程带再配对；被裁掉的那段本来属于平面另一侧相邻射线的面，不该在这里补。
        ' 但两链头在同一级里只是沿棱线错开（HeadsSameLevel）时不能裁：裁头是沿本链坡面方向截的，
        ' 会把本来落在棱线上的链头拉离棱线半个射线步长（0.4m 左右），棱线上就裂出一条缝。
        If na(0).Z > na(na.Count - 1).Z AndAlso nb(0).Z > nb(nb.Count - 1).Z AndAlso
           Not HeadsSameLevel(na, nb) Then
            Dim zTop As Double = Math.Min(na(0).Z, nb(0).Z)
            na = TrimChainHead(na, zTop) : nb = TrimChainHead(nb, zTop)
            If na.Count < 2 OrElse nb.Count < 2 Then
                DumpPairSkip("裁头到 Z" & J(zTop) & " 后不足两点，整条不铺")
                Return
            End If
        End If
        ' 级别按高程定：基准为本对轮廓所在桩号的设计高程（BuildRayFaceTris 已置好）；拿不到时退回较高的链头。
        If _chainBaseZ <= 0.0 Then _chainBaseZ = Math.Max(na(0).Z, nb(0).Z)
        DumpPairChains(na, nb, "")
        For Each st As Integer() In ChainPairSteps(NodeZs(na), NodeZs(nb))
            Dim i As Integer = st(1), j As Integer = st(2)
            Select Case st(0)
                Case 0
                    ' 两链首都贴在棱线上、中间夹着棱线折点时，这一对不能按同级铺四边：
                    ' 一条首在折点上方的坡段、一条在折点下方的马道段，直接连就是跨折点的弦，
                    ' 而且会把马道面从棱线高点(A)斜拉到马道内点，马道被抬成斜面。
                    ' 折点本身是顶点：按「棱线坡段 A-折点」「折点-C 马道段」分段铺三片。
                    Dim kp As Point3d? = If(i = 0 AndAlso j = 0, KinkOnEdge(na(0), nb(0)), Nothing)
                    If kp.HasValue Then
                        AddFaceTri(res, na(0), na(1), kp.Value, fillA, grpA, SegIsBerm(na, 0))
                        AddFaceTri(res, kp.Value, na(1), nb(1), fillB, grpB, True)
                        AddFaceTri(res, kp.Value, nb(1), nb(0), fillB, grpB, True)
                    Else
                        AddFaceTri(res, na(i), na(i + 1), nb(j + 1), fillA, grpA, SegIsBerm(na, i))
                        AddFaceTri(res, na(i), nb(j + 1), nb(j), fillB, grpB, SegIsBerm(nb, j))
                    End If
                Case 1
                    ' 马道端头：只有对方那条链在同一高程上的水平段（马道）在平面上把这一格盖住时才不补；
                    ' 对方只是被截断出的一个马道点、或它那段马道在平面上没盖到这里时，这一格必须收口，
                    ' 否则马道端头会留一条细长条漏面（凸点棱线两侧最常见的漏面就是这个）
                    Dim jc As Integer = Math.Min(j, nb.Count - 1)
                    Dim covered As Boolean = SegIsBerm(na, i) AndAlso
                                             BermCovers(nb, jc, na(i), na(i).Z) AndAlso
                                             BermCovers(nb, jc, na(i + 1), na(i + 1).Z)
                    If Not covered Then
                        ' 交地点接对侧马道点会立起幕布片：投影/空间面积比值过低就不补（那块本来在地面以下）
                        If BladeTri(na(i), na(i + 1), nb(jc)) Then
                            _closeSkipNo += 1
                            _bladeHoles.Add(New Point3d() {na(i), na(i + 1), nb(jc)})
                        Else
                            AddFaceTri(res, na(i), na(i + 1), nb(jc), fillA, grpA, SegIsBerm(na, i))
                        End If
                    End If
                Case Else
                    Dim ic As Integer = Math.Min(i, na.Count - 1)
                    Dim covered As Boolean = SegIsBerm(nb, j) AndAlso
                                             BermCovers(na, ic, nb(j), nb(j).Z) AndAlso
                                             BermCovers(na, ic, nb(j + 1), nb(j + 1).Z)
                    If Not covered Then
                        If BladeTri(na(ic), nb(j + 1), nb(j)) Then
                            _closeSkipNo += 1
                            _bladeHoles.Add(New Point3d() {na(ic), nb(j + 1), nb(j)})
                        Else
                            AddFaceTri(res, na(ic), nb(j + 1), nb(j), fillB, grpB, SegIsBerm(nb, j))
                        End If
                    End If
            End Select
        Next
    End Sub

    ''' <summary>
    ''' 两条轮廓是不是同一条（节点数相同，且逐点三维距离都在 CHAIN_Z_TOL 内）：
    ''' 只有同位插入的补插射线才会这样重合，铺出来只是零宽细条，一条都不铺。
    ''' 不能按链头距离卡：凸点锥角里相邻两条射线的链头都落在棱线上、可能只隔 0.2m，
    ''' 两条链整条也斜着错开 0.1~0.4m，但中间那块锥面是一条 7m 长的窄带，漏掉就是棱线边上一道缝。
    ''' </summary>
    Private Shared Function NearDuplicate(a As List(Of Point3d), b As List(Of Point3d)) As Boolean
        If a.Count <> b.Count Then Return False
        For k As Integer = 0 To a.Count - 1
            If Dist3d(a(k), b(k)) > CHAIN_Z_TOL Then Return False
        Next
        Return True
    End Function

    ''' <summary>
    ''' 两链头是不是「同一级里沿棱线错开」的一对：棱线两侧的相邻射线，链头都落在棱线上，
    ''' 只是沿棱线错开一个射线步长（约 0.9m 水平、1.7m 高差），高差必然小于各自第一段的级高。
    ''' 这种对直接连棱线成面，不能按高程裁头。
    ''' </summary>
    Private Shared Function HeadsSameLevel(na As List(Of Point3d), nb As List(Of Point3d)) As Boolean
        Dim gap As Double = Math.Abs(na(0).Z - nb(0).Z)
        Return gap <= Math.Max(Math.Abs(na(0).Z - na(1).Z), Math.Abs(nb(0).Z - nb(1).Z))
    End Function

    ''' <summary>
    ''' 该链在 k 节点处有一段同高程（z）的水平段（马道），且这段马道在平面投影上盖住了 p：
    ''' 马道端头的那一格是否已被对方那条链盖住，按这个判；只看「有没有水平段」会把没盖住的也当成盖住。
    ''' </summary>
    Private Shared Function BermCovers(pts As List(Of Point3d), k As Integer, p As Point3d, z As Double) As Boolean
        If k < 0 OrElse k >= pts.Count Then Return False
        If k > 0 AndAlso Math.Abs(pts(k - 1).Z - z) <= CHAIN_Z_TOL AndAlso
           SegDist(p, pts(k - 1), pts(k)) <= FACE_MIN_STRIP Then Return True
        If k < pts.Count - 1 AndAlso Math.Abs(pts(k + 1).Z - z) <= CHAIN_Z_TOL AndAlso
           SegDist(p, pts(k), pts(k + 1)) <= FACE_MIN_STRIP Then Return True
        Return False
    End Function

    ''' <summary>点 p 到线段 ab 的平面距离（m）。</summary>
    Private Shared Function SegDist(p As Point3d, a As Point3d, b As Point3d) As Double
        Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
        Dim len2 As Double = dx * dx + dy * dy
        If len2 <= Eps Then Return PlanDist(p, a)
        Dim t As Double = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2))
        Return Math.Sqrt((p.X - a.X - dx * t) ^ 2 + (p.Y - a.Y - dy * t) ^ 2)
    End Function

    ''' <summary>把轮廓头裁到 zTop：高于 zTop 的节点删掉，并在跨过 zTop 的那一段上按比例补一个正好 zTop 的点，
    ''' 两链链头因此严格同高，配对时就是马道段对马道段、坡段对坡段。
    ''' 旧写法只删节点不补点，链头会掉到下一个折点（可差 5m），于是把一链的马道段和另一链的坡段配成一片混合面。</summary>
    Private Shared Function TrimChainHead(pts As List(Of Point3d), zTop As Double) As List(Of Point3d)
        Dim k As Integer = 0
        While k < pts.Count - 1 AndAlso pts(k).Z > zTop + CHAIN_Z_TOL
            k += 1
        End While
        If k = 0 Then Return pts
        If k >= pts.Count - 1 Then Return pts.GetRange(pts.Count - 2, 2)
        Dim a As Point3d = pts(k - 1), b As Point3d = pts(k)
        Dim dz As Double = a.Z - b.Z
        Dim t As Double = Math.Max(0.0, Math.Min(1.0, If(Math.Abs(dz) <= Eps, 0.0, (a.Z - zTop) / dz)))
        Dim res As New List(Of Point3d)
        res.Add(New Point3d(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, zTop))
        res.AddRange(pts.GetRange(k, pts.Count - k))
        Return res
    End Function

    ''' <summary>自测用导出：逐对轮廓的射线编号/性质、链头坐标、节点高程，写 %TEMP%\wftestaj_pairs.csv。
    ''' 只给 wfdiag 用（_diagDump），正式命令不写盘；纯诊断，不参与任何几何计算。
    ''' 文件名沿用 wftestaj_ 前缀，旧的离线分析脚本可直接接着跑。</summary>
    Private Shared Sub DumpPairChains(na As List(Of Point3d), nb As List(Of Point3d), note As String)
        If Not _diagDump Then Return
        Dim path As String = IO.Path.Combine(IO.Path.GetTempPath(), "wftestaj_pairs.csv")
        If _pairDumpNo = 0 Then
            IO.File.WriteAllText(path, "序号,甲射线,甲性质,乙射线,乙性质,A点数,B点数,A首X,A首Y,A首Z,A末Z,B首Z,B末Z,备注,A_Z,B_Z,A_XYZ,B_XYZ" & vbCrLf)
        End If
        Dim sb As New Text.StringBuilder()
        sb.Append(_pairDumpNo).Append(",")
        sb.Append(RayTag(_pairRayA)).Append(",").Append(If(_pairRayA Is Nothing, "", _pairRayA.Kind)).Append(",")
        sb.Append(RayTag(_pairRayB)).Append(",").Append(If(_pairRayB Is Nothing, "", _pairRayB.Kind)).Append(",")
        If na Is Nothing OrElse nb Is Nothing Then
            sb.Append(",,,,,").Append(note).Append(",,,")
            IO.File.AppendAllText(path, sb.AppendLine().ToString())
            _pairDumpNo += 1
            Return
        End If
        sb.Append(na.Count).Append(",").Append(nb.Count).Append(",")
        sb.Append(J(na(0).X)).Append(",").Append(J(na(0).Y)).Append(",")
        sb.Append(J(na(0).Z)).Append(",").Append(J(na(na.Count - 1).Z)).Append(",")
        sb.Append(J(nb(0).Z)).Append(",").Append(J(nb(nb.Count - 1).Z)).Append(",")
        sb.Append(note).Append(",")
        For Each p As Point3d In na : sb.Append(J(p.Z)).Append(" ") : Next
        sb.Append(",")
        For Each p As Point3d In nb : sb.Append(J(p.Z)).Append(" ") : Next
        sb.Append(",")
        For Each p As Point3d In na : sb.Append(J(p.X)).Append("/").Append(J(p.Y)).Append("/").Append(J(p.Z)).Append(" ") : Next
        sb.Append(",")
        For Each p As Point3d In nb : sb.Append(J(p.X)).Append("/").Append(J(p.Y)).Append("/").Append(J(p.Z)).Append(" ") : Next
        IO.File.AppendAllText(path, sb.AppendLine().ToString())
        _pairDumpNo += 1
    End Sub

    ''' <summary>没铺面时记一行原因（同上表），便于定位漏在哪儿。</summary>
    Private Shared Sub DumpPairSkip(reason As String)
        DumpPairChains(Nothing, Nothing, reason)
    End Sub

    ''' <summary>射线标识（诊断表用）：编号(桩号)。</summary>
    Private Shared Function RayTag(r As SlopeRay) As String
        If r Is Nothing Then Return ""
        Return r.RayNo & "(" & J(r.Station) & ")"
    End Function

    ''' <summary>配面对序号（自测导出用，只增不减）。</summary>
    Private Shared _pairDumpNo As Integer = 0

    ''' <summary>当前正在配的两条射线（诊断表用）。</summary>
    Private Shared _pairRayA As SlopeRay = Nothing
    Private Shared _pairRayB As SlopeRay = Nothing

    ''' <summary>
    ''' 当前配对所涉棱线（凸点 TJ）的轮廓点；只在成面期间有值，纯读，用来查棱线折点。
    ''' </summary>
    Private Shared _kinkPts As List(Of Point3d) = Nothing

    ''' <summary>登记一片设计面三角（退化面丢弃；挖填、边坡段、级别与马道标记随面回填）。
    ''' 棱线是折线：虚拟射线的链首按偏距插到棱线上，相邻两链首可能分居棱线折点两侧，
    ''' 直接连就是一条跨折点的弦——三角一半落在坡面、一半落在马道，折点处的棱线还被抬高 0.3m。
    ''' 折点本该是顶点：先把跨折点的边按折点拆成两段，三角随之拆两片，各片按自身高程定马道。</summary>
    Private Shared Sub AddFaceTri(res As List(Of Preview3DTri), a As Point3d, b As Point3d, c As Point3d,
                                  isFill As Boolean, grpNo As Integer, isBerm As Boolean)
        Dim kp As Point3d? = KinkOnEdge(a, b)
        If kp.HasValue Then
            AddFaceTri(res, a, kp.Value, c, isFill, grpNo, isBerm) : AddFaceTri(res, kp.Value, b, c, isFill, grpNo, isBerm)
            Return
        End If
        kp = KinkOnEdge(b, c)
        If kp.HasValue Then
            AddFaceTri(res, a, b, kp.Value, isFill, grpNo, isBerm) : AddFaceTri(res, a, kp.Value, c, isFill, grpNo, isBerm)
            Return
        End If
        kp = KinkOnEdge(c, a)
        If kp.HasValue Then
            AddFaceTri(res, b, c, kp.Value, isFill, grpNo, isBerm) : AddFaceTri(res, b, kp.Value, a, isFill, grpNo, isBerm)
            Return
        End If
        If TriArea(a, b, c) <= FACE_DUP_TOL Then Return
        Dim t As Preview3DTri = MakeTri(a, b, c, isFill)
        t.GroupNo = grpNo : t.Level = LevelByZ((a.Z + b.Z + c.Z) / 3.0, isFill, _chainBaseZ)
        t.IsBerm = isBerm AndAlso FlatTri(a, b, c)          ' 马道就是水平的：拆出来的斜片归坡面
        res.Add(t)
    End Sub

    ''' <summary>三点是否同高（同一水平面）：马道片的判据。</summary>
    Private Shared Function FlatTri(a As Point3d, b As Point3d, c As Point3d) As Boolean
        Return Math.Max(a.Z, Math.Max(b.Z, c.Z)) - Math.Min(a.Z, Math.Min(b.Z, c.Z)) <= CHAIN_Z_TOL
    End Function

    ''' <summary>
    ''' 这片是不是「幕布」（近乎竖直）：投影面积 / 空间面积 低于 FACE_BLADE_RATIO（>75°）。
    ''' 只有收口分支用它——把一侧的交地点直接拉到对侧马道点上，算出来的就是这种片。
    ''' </summary>
    Private Shared Function BladeTri(a As Point3d, b As Point3d, c As Point3d) As Boolean
        Dim s As Double = TriArea(a, b, c)
        Return s > FACE_DUP_TOL AndAlso PlanArea(a, b, c) / s < FACE_BLADE_RATIO
    End Function

    ''' <summary>闭合缝补片上限（m²）：内环投影面积在此以内的直接补，超过的交诊断报告。</summary>
    Private Const HOLE_FILL_MAX As Double = 1.0
    ''' <summary>本轮补掉的闭合缝处数与面积（命令栏上报）。</summary>
    Private Shared _holeFillNo As Integer = 0
    Private Shared _holeFillArea As Double = 0.0

    ''' <summary>顶点键（1mm 网格）：同一几何点在相邻面里只差舍入，靠它把边对上。</summary>
    Private Shared Function VertKey(p As Point3d) As String
        Return Math.Round(p.X, 3).ToString("F3", Globalization.CultureInfo.InvariantCulture) & "|" &
               Math.Round(p.Y, 3).ToString("F3", Globalization.CultureInfo.InvariantCulture) & "|" &
               Math.Round(p.Z, 3).ToString("F3", Globalization.CultureInfo.InvariantCulture)
    End Function

    ''' <summary>
    ''' 补闭合缝：按顶点键建边表，只出现一次的边是边界，边界按面的绕向首尾相接成环；
    ''' 内环（绕向与外轮廓相反、面积 ≤HOLE_FILL_MAX）用扇形补片补上，料别（挖填/分组）沿用相邻面。
    ''' 补出来的任一片是幕布（BladeTri）就不补——那是交地端刻意不铺的那块。
    ''' 起因：棱线顶点处相邻两条射线的链头与棱线点之间少铺一片，留几十厘米的三角缝，栅格空洞检测看不到。
    ''' </summary>
    Private Shared Sub FillSmallHoles(res As List(Of Preview3DTri))
        If res Is Nothing OrElse res.Count < 4 Then Return
        Dim edgeCnt As New Dictionary(Of String, Integer)()
        Dim edgeDir As New Dictionary(Of String, String())()
        Dim edgeTri As New Dictionary(Of String, Integer)()
        Dim pos As New Dictionary(Of String, Point3d)()
        Dim posSign As Integer = 0
        For i As Integer = 0 To res.Count - 1
            Dim t As Preview3DTri = res(i)
            Dim p As Point3d() = {New Point3d(t.X0, t.Y0, t.Z0), New Point3d(t.X1, t.Y1, t.Z1), New Point3d(t.X2, t.Y2, t.Z2)}
            posSign += Math.Sign(SignedPlanArea(p(0), p(1), p(2)))
            For k As Integer = 0 To 2
                Dim a As Point3d = p(k), b As Point3d = p((k + 1) Mod 3)
                Dim ka As String = VertKey(a), kb As String = VertKey(b)
                Dim key As String = If(String.CompareOrdinal(ka, kb) <= 0, ka & ">" & kb, kb & ">" & ka)
                pos(ka) = a : pos(kb) = b
                If edgeCnt.ContainsKey(key) Then
                    edgeCnt(key) += 1
                Else
                    edgeCnt(key) = 1 : edgeDir(key) = New String() {ka, kb} : edgeTri(key) = i
                End If
            Next
        Next
        Dim posSignUse As Integer = If(posSign > 0, 1, -1)
        ' 边界有向边按起点归堆（同一顶点只留第一条，剩下的是重复边，忽略）
        Dim nextOf As New Dictionary(Of String, List(Of String))()
        Dim triOfEdge As New Dictionary(Of String, Integer)()
        For Each kv As KeyValuePair(Of String, Integer) In edgeCnt
            If kv.Value <> 1 Then Continue For
            Dim d As String() = edgeDir(kv.Key)
            If Not nextOf.ContainsKey(d(0)) Then nextOf(d(0)) = New List(Of String)()
            nextOf(d(0)).Add(d(1))
            triOfEdge(d(0) & ">" & d(1)) = edgeTri(kv.Key)
        Next
        Dim add As New List(Of Preview3DTri)()
        For Each kv As KeyValuePair(Of String, List(Of String)) In nextOf
            While kv.Value.Count > 0
                Dim first As String = kv.Key, nxt As String = kv.Value(0)
                kv.Value.RemoveAt(0)
                Dim loopK As New List(Of String)() : loopK.Add(first)
                Dim guard As Integer = 0
                While nxt <> first AndAlso guard < 32 AndAlso nextOf.ContainsKey(nxt) AndAlso nextOf(nxt).Count > 0
                    loopK.Add(nxt)
                    Dim nn As String = nextOf(nxt)(0)
                    nextOf(nxt).RemoveAt(0)
                    nxt = nn : guard += 1
                End While
                If nxt <> first OrElse loopK.Count < 3 OrElse loopK.Count > 12 Then Continue While
                Dim ring As New List(Of Double())()
                Dim pts As New List(Of Point3d)()
                For Each kk As String In loopK
                    ring.Add(New Double() {pos(kk).X, pos(kk).Y}) : pts.Add(pos(kk))
                Next
                Dim a2 As Double = RingSignedArea(ring)
                If Math.Sign(a2) = posSignUse Then Continue While          ' 同向外轮廓，是边界不是洞
                If Math.Abs(a2) > HOLE_FILL_MAX Then Continue While
                ' 刻意不铺的幕布片已经记了位置：那块的洞不补，补回去就是一片竖直幕布
                Dim cx As Double = 0.0, cy As Double = 0.0
                For Each p As Point3d In pts
                    cx += p.X : cy += p.Y
                Next
                cx /= pts.Count : cy /= pts.Count
                Dim skip As Boolean = False
                For Each bh As Point3d() In _bladeHoles
                    Dim bx As Double = (bh(0).X + bh(1).X + bh(2).X) / 3.0, by As Double = (bh(0).Y + bh(1).Y + bh(2).Y) / 3.0
                    If Math.Sqrt((bx - cx) ^ 2 + (by - cy) ^ 2) <= 1.2 Then skip = True : Exit For
                Next
                If skip Then Continue While
                ' 料别沿用与本环共边的那个面
                Dim src As Integer = -1
                For k As Integer = 0 To loopK.Count - 1
                    Dim ek As String = loopK(k) & ">" & loopK((k + 1) Mod loopK.Count)
                    If triOfEdge.ContainsKey(ek) Then src = triOfEdge(ek) : Exit For
                Next
                If src < 0 Then Continue While
                Dim isFill As Boolean = res(src).IsFill, grp As Integer = res(src).GroupNo
                _holeFillNo += 1 : _holeFillArea += Math.Abs(a2)
                For k As Integer = 1 To pts.Count - 2
                    Dim tmp As New List(Of Preview3DTri)()
                    AddFaceTri(tmp, pts(0), pts(k), pts(k + 1), isFill, grp, False)
                    add.AddRange(tmp)
                Next
            End While
        Next
        If add.Count > 0 Then res.AddRange(add)
    End Sub

    ''' <summary>
    ''' 棱线折点里落在 p-q 边中间的那一个（没有则 Nothing）。只认棱线自己轮廓的中间节点：
    ''' 两端都贴在棱线上、折点在这条边上时，这条边就是把折点抹平的弦。
    ''' </summary>
    Private Shared Function KinkOnEdge(p As Point3d, q As Point3d) As Point3d?
        If _kinkPts Is Nothing OrElse _kinkPts.Count < 3 Then Return Nothing
        Dim dx As Double = q.X - p.X, dy As Double = q.Y - p.Y
        Dim len2 As Double = dx * dx + dy * dy
        If len2 <= Eps Then Return Nothing
        If RidgeDist(p) > CHAIN_STUB_TOL OrElse RidgeDist(q) > CHAIN_STUB_TOL Then Return Nothing
        Dim len As Double = Math.Sqrt(len2)
        For k As Integer = 1 To _kinkPts.Count - 2
            Dim m As Point3d = _kinkPts(k)
            Dim t As Double = ((m.X - p.X) * dx + (m.Y - p.Y) * dy) / len2
            If t * len <= CHAIN_STUB_TOL OrElse (1.0 - t) * len <= CHAIN_STUB_TOL Then Continue For
            If Math.Abs((m.X - p.X) * dy - (m.Y - p.Y) * dx) / len > CHAIN_STUB_TOL Then Continue For
            Return m
        Next
        Return Nothing
    End Function

    ''' <summary>点到棱线折线的平面距离（m）。</summary>
    Private Shared Function RidgeDist(p As Point3d) As Double
        Dim best As Double = Double.MaxValue
        For k As Integer = 1 To _kinkPts.Count - 1
            best = Math.Min(best, SegDist(p, _kinkPts(k - 1), _kinkPts(k)))
        Next
        Return best
    End Function

    ''' <summary>成对成面时两条链头（设计点）的高程基准，级别一律按「面中心高程与它的高差」定级。</summary>
    Private Shared _chainBaseZ As Double = 0.0

    ''' <summary>按高程定级：从设计点往下（挖方往上）累计该级坡高 + 马道宽，
    ''' 面中心高差落在哪一段就是哪一级；超出全部级数的部分是按末端控制继续放的延伸坡，
    ''' 自成一級，级号取「级数 + 1」（4 级参数 + 延伸段 = 第 5 级）。</summary>
    Private Shared Function LevelByZ(z As Double, isFill As Boolean, baseZ As Double) As Integer
        Return LevelByDrop(Math.Abs(z - baseZ), Not isFill)
    End Function

    ''' <summary>按到设计面的高差定级（LevelByZ 的实参版，马道线/边坡线按高差直接判级也走这里）：isCut 选该侧参数表。</summary>
    Private Shared Function LevelByDrop(drop As Double, isCut As Boolean) As Integer
        Dim lvs As List(Of SlopeLevel) = _par.LevelsOf(isCut)
        If lvs Is Nothing OrElse lvs.Count = 0 Then Return 1
        Dim acc As Double = 0.0
        For j As Integer = 1 To lvs.Count
            acc += lvs(j - 1).H + lvs(j - 1).BermeW
            If drop <= acc Then Return j
        Next
        Return lvs.Count + 1
    End Function

    ''' <summary>段坡度（高差 / 水平长度），水平长度为 0 时返回 0，与算量 SegmentSlope 同口径。</summary>
    Private Shared Function SegSlope(p As Point3d, q As Point3d) As Double
        Dim len2d As Double = Math.Sqrt((q.X - p.X) ^ 2 + (q.Y - p.Y) ^ 2)
        If len2d <= Eps Then Return 0.0
        Return Math.Abs(q.Z - p.Z) / len2d
    End Function

    ''' <summary>是否马道段（水平段）：高差不超过水平长度的 2%（且不小于 1cm 底噪）即视为水平；
    ''' 末段（坡口收尾，可能因交地近似水平）一律不算马道。与算量 IsBermSeg 同口径。</summary>
    Private Shared Function SegIsBerm(pts As List(Of Point3d), k As Integer) As Boolean
        If k < 0 OrElse k >= pts.Count - 2 Then Return False
        Dim len2d As Double = Math.Sqrt((pts(k + 1).X - pts(k).X) ^ 2 + (pts(k + 1).Y - pts(k).Y) ^ 2)
        If len2d <= Eps Then Return False
        Return Math.Abs(pts(k + 1).Z - pts(k).Z) <= Math.Max(0.01, 0.02 * len2d)
    End Function

    ''' <summary>
    ''' 射线可保留碎段：建轮廓 →（凸点虚拟）按所属凸点平面裁剪 → 填挖分界截断 →    '''（cutPlane 给定时）按该凹点截断平面截断 → 删地面以上/以下。
    ''' fullPts 回传「未按地面切分」的完整轮廓（设计面构面用）：交线要在整片设计面上追踪，
    ''' 被地形埋住的那一段也必须有面，否则交线只会在最外侧收口、绕不出被埋区的闭合环。
    ''' 交地点计算方式=1 时设计面只到首个交地点为止，fullPts 取第 1 段。
    ''' </summary>
    Private Function RayPieces(r As SlopeRay, g As SlopeGroup, isCut As Boolean,
                               miterPlanes As List(Of ChinePlane), cutPlane As ChinePlane?,
                               verts As List(Of Point3d), nodeZ As Double(),
                               ByRef truncated As Boolean,
                               ByRef fullPts As List(Of Point3d)) As List(Of List(Of Point3d))
        truncated = False
        fullPts = Nothing
        Dim none As New List(Of List(Of Point3d))()
        Dim pts As List(Of Point3d) = BuildProfileAt(r.Sx, r.Sy, r.Sz, r.DirX, r.DirY, isCut, r.Scale)
        If pts Is Nothing OrElse pts.Count < 2 Then Return Nothing
        If r.Kind = RK_MITER_VIRTUAL OrElse r.Kind = RK_MT_BERM_FILL OrElse r.Kind = RK_MT_SLOPE_FILL Then
            ' 凸点虚拟射线与凸点斜角虚拟补插射线：与所属凸点截断平面相交者保留交点至终点，不相交的整条删除
            Dim cp As ChinePlane
            If Not FindPlane(miterPlanes, r.Station, cp) Then Return none
            Dim ux As Double = 0.0, uy As Double = 0.0
            If Not ProfileDir(pts, ux, uy) Then Return none
            pts = CutFromOffset(pts, ux, uy,
                                PlaneHitT(cp.Vx, cp.Vy, New Vector2d(cp.BisX, cp.BisY),
                                          pts(0).X, pts(0).Y, ux, uy))
            If pts Is Nothing Then Return none
        End If
        pts = CutByBoundary(pts, g, verts, nodeZ)                  ' 填挖分界截断平面
        If pts.Count < 2 Then Return none
        ' 棱线射线（TJ 凸点 / AJ 凹点）：轮廓 = 设计面到末级马道末点，各级边坡点/马道点必须齐全，
        ' 不按地面切分（切了上部各级就没了，相邻射线在角部无处可配，全部收口到一个点），
        ' 也不按棱线端点裁（端点只作终点登记：TD1/TD2、AD1/AD2）。
        If r.Kind = RK_CONVEX_TRIM OrElse r.Kind = RK_CHINE_TRIM Then
            ' 棱线（TJ 凸点 / AJ 凹点）轮廓按末端控制条件定长：一路扫到自身与地面交地为止（末级可为坡面延伸段），
            ' 不能只用 4 级设计面偏距截尾——那样末级还没到地就断，角部只能靠收口三角兜。
            ' 坡率范围内始终未交地（地面远低于设计面）时才退回设计面偏距，避免挂上 500 m 延伸尾。
            Dim lim As Double = RidgeDesignOffset(r, isCut)
            Dim uCross As Double = FirstCrossOffset(pts, isCut)
            If Not Double.IsNaN(uCross) AndAlso uCross > Eps Then lim = uCross
            Dim ptsDes As List(Of Point3d) = NoGroundSplit(pts, lim, r.DirX, r.DirY)
            If ptsDes Is Nothing OrElse ptsDes.Count < 2 Then Return none
            ' 棱线轮廓的起点必须是设计点本身（凹/凸点顶点）：前面的填挖分界截断会把头部削掉，
            ' 轮廓就从棱线上 1m 开外的截断处起步，起点既不在顶点也丢了首级坡段，成面从那里收口
            Dim head As New Point3d(r.Sx, r.Sy, r.Sz)
            If PlanDist(ptsDes(0), head) > Eps AndAlso Math.Abs(ptsDes(0).Z - r.Sz) > Eps Then
                ptsDes.Insert(0, head)
            End If
            fullPts = ptsDes
            Return New List(Of List(Of Point3d))() From {ptsDes}
        End If
        If cutPlane.HasValue Then
            pts = CutByChinePlanes(pts, New List(Of ChinePlane)() From {cutPlane.Value}, truncated)
        End If
        ' 轮廓在这里定形：填挖分界截断 + 删地面以上/以下之后可能剩下几段。
        ' 交地点计算方式=1：得到首个交地点即停止放坡，只留第 1 段，其余碎段全部删除；
        ' 方式=2：各段全部保留。
        Dim pieces As List(Of List(Of Point3d)) = SplitByGround(pts, isCut)
        If _par.ToeMode = 1 AndAlso pieces.Count > 1 Then
            Dim keep As List(Of List(Of Point3d)) = pieces.GetRange(0, 1)
            fullPts = New List(Of Point3d)(keep(0))
            Return keep
        End If
        fullPts = pts
        Return pieces
    End Function

    ''' <summary>射线终点回填：取保留轮廓的最外端点。</summary>
    Private Sub SetRayEnd(r As SlopeRay, pieces As List(Of List(Of Point3d)))
        Dim last As Point3d = pieces(pieces.Count - 1)(pieces(pieces.Count - 1).Count - 1)
        r.Ex = last.X : r.Ey = last.Y : r.Ez = last.Z
        r.Len_2d = PlanDist(New Point3d(r.Sx, r.Sy, 0), New Point3d(r.Ex, r.Ey, 0))
        r.Len_3d = Math.Sqrt(r.Len_2d ^ 2 + (r.Ez - r.Sz) ^ 2)
    End Sub

    ''' <summary>桩号是否落在该凹点 AD1~AD2 窗口内（两侧临界射线之间）。</summary>
    Private Shared Function InChineWindow(p As ChinePlane, sta As Double) As Boolean
        If Double.IsNaN(p.Ad1Sta) OrElse Double.IsNaN(p.Ad2Sta) Then Return False
        Dim lo As Double = Math.Min(p.Ad1Sta, p.Ad2Sta), hi As Double = Math.Max(p.Ad1Sta, p.Ad2Sta)
        Return sta > lo - Eps AndAlso sta < hi + Eps
    End Function

    ''' <summary>按所属凸点桩号找截断平面。</summary>
    Private Shared Function FindPlane(planes As List(Of ChinePlane), station As Double,
                                      ByRef plane As ChinePlane) As Boolean
        For Each p As ChinePlane In planes
            If Math.Abs(p.Station - station) <= 1.0E-6 Then
                plane = p
                Return True
            End If
        Next
        Return False
    End Function

    ''' <summary>
    ''' 射线准备（只布射线，不做断面计算）：沿纵线每 RayStep 一条法向射线（离零点/折点不足 RayStep 不插）；
    ''' 凹点插 1 条 AJ（凹点截断射线，方向=真/视坡率公式，拉长系数 1/cos(β−φ)）；
    ''' 凸点插 T1、T2，斜角模式再插 TJ 与前/后各 TEX_RAY_COUNT 条虚拟平行射线（桩号性质=凸点）。
    ''' </summary>
    Private Sub BuildTrimRays(verts As List(Of Point3d), nodeZ As Double(), dt As List(Of SlopeRay),
                              chinePlanes As List(Of ChinePlane), miterPlanes As List(Of ChinePlane),
                              withEndRays As Boolean, fans As List(Of ConvexFan))
        Dim blockSt As New List(Of Double)()
        For Each r As SlopeRay In dt
            If r.StationKind = SK_ZERO Then blockSt.Add(r.Station)
        Next
        Dim stAcc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim len As Double = PlanDist(verts(i), verts(i + 1))
            If len <= Eps Then Continue For
            stAcc += len
            If i < verts.Count - 2 Then blockSt.Add(stAcc)
        Next
        Dim station As Double = 0.0
        Dim nseg As Integer = verts.Count - 2
        For i As Integer = 0 To nseg
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim len As Double = PlanDist(a, b)
            If len <= Eps Then Continue For
            Dim na As Vector2d = SegNormal(a.X, a.Y, b.X, b.Y)
            If _sideLeft Then na = New Vector2d(-na.X, -na.Y)
            Dim nbBack As Vector2d = na
            Dim backNeg As Boolean = False
            Dim backStraight As Boolean = True
            If i < nseg Then
                Dim nxt As Point3d = verts(i + 2)
                nbBack = SegNormal(b.X, b.Y, nxt.X, nxt.Y)
                If _sideLeft Then nbBack = New Vector2d(-nbBack.X, -nbBack.Y)
                backNeg = IsConcaveRight(a, b, nxt, _sideLeft)
                backStraight = IsStraight(a, b, nxt, _sideLeft)
            End If
            ' 段内法向射线（段首由上一段的折点处理，纵线起点桩号 0 单独布）
            Dim s As Double = If(i = 0, 0.0, RayStep)
            Do While s < len - Eps
                Dim x As Double, y As Double
                PointAtStation(verts, station + s, x, y)
                AddNormalRay(dt, blockSt, station + s, x, y,
                             DesignZAtStation(verts, nodeZ, station + s), na.X, na.Y, False)
                s += RayStep
            Loop
            station += len
            If i < nseg Then
                Dim v As Point3d = b, zV As Double = nodeZ(i + 1)
                If backNeg Then
                    AddChineRay(dt, chinePlanes, station, v, zV, na, nbBack)
                ElseIf Not backStraight Then
                    AddConvexRays(verts, nodeZ, dt, miterPlanes, i, station, na, nbBack, withEndRays, fans)
                End If
            End If
        Next
        ' 设计纵线起点、终点各一条法向射线（起点 0 已在首段布过，此处补终点，规格要求必布；
        ' 与零点/折点不足 RayStep 时由 AddNormalRay 的 blockSt 过滤）
        If stAcc > Eps Then
            Dim a2 As Point3d = verts(verts.Count - 2), b2 As Point3d = verts(verts.Count - 1)
            Dim na2 As Vector2d = SegNormal(a2.X, a2.Y, b2.X, b2.Y)
            If _sideLeft Then na2 = New Vector2d(-na2.X, -na2.Y)
            AddNormalRay(dt, blockSt, stAcc, b2.X, b2.Y, nodeZ(nodeZ.Length - 1), na2.X, na2.Y, True)
        End If
    End Sub

    ''' <summary>凹点：1 条 AJ + 凹点截断平面（过凹点、含 AJ 的竖直平面）。</summary>
    Private Sub AddChineRay(dt As List(Of SlopeRay), planes As List(Of ChinePlane),
                            station As Double, v As Point3d, zV As Double,
                            na As Vector2d, nbBack As Vector2d)
        Dim gRa As Double = Double.NaN, gRb As Double = Double.NaN
        Dim stretch As Double = 1.0, warn As String = Nothing
        Dim aj As Vector2d = RidgePlaneDirection(na, nbBack,
                                                 FirstSlopeMOf(station - Eps), FirstSlopeMOf(station + Eps),
                                                 gRa, gRb, stretch, warn)
        If warn IsNot Nothing Then
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage(
                vbLf & prefix_name & "提示：桩号 " & J(station) & " 处" & warn & "。")
        End If
        Dim r As SlopeRay = AddAngleRay(dt, station, v.X, v.Y, zV, aj.X, aj.Y, stretch,
                                        Double.MaxValue, SK_CONCAVE, 0, True)
        r.Kind = RK_CHINE_TRIM
        ' 棱线临时放坡参数取「前段」所属边坡段（dt_slope_group）：折点正落在挖填分界上时，
        ' 按顶点桩号查段会落到后段（本例后段填方 m=0.5），棱线视坡率就成了 1:0.579，
        ' 而两侧坡面按前段挖方 m=1 放（1:1.158），同一高程错开 6~8m，角部只能靠楔形三角收口
        r.HintGrp = GroupAtStation(station - Eps)
        If r.HintGrp IsNot Nothing Then
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage(
                vbLf & prefix_name & "凹点 " & J(station) & "：棱线临时坡率 1:" &
                (_par.MAt(Not r.HintGrp.IsFill, 1) * stretch).ToString("F3") & "（取前段" &
                If(r.HintGrp.IsFill, "填方", "挖方") & " 第1级 m=" &
                _par.MAt(Not r.HintGrp.IsFill, 1).ToString("F2") & "）")
        End If
        Dim p As New ChinePlane()
        p.Vx = v.X : p.Vy = v.Y : p.BisX = aj.X : p.BisY = aj.Y
        p.Station = station : p.Z = zV : p.Stretch = stretch
        p.Ad1Sta = Double.NaN : p.Ad2Sta = Double.NaN
        planes.Add(p)
    End Sub

    ''' <summary>凸点：T1/T2 必布。斜角模式再布 TJ 与前/后各 TEX_RAY_COUNT 条虚拟平行射线及凸点截断平面；
    ''' 圆弧模式（allowFan）再布 TSJ 扇形角度射线，编号按旋转角从 T1(0) 到 T2(max) 递增。</summary>
    Private Sub AddConvexRays(verts As List(Of Point3d), nodeZ As Double(), dt As List(Of SlopeRay),
                              planes As List(Of ChinePlane), i As Integer, station As Double,
                              na As Vector2d, nbBack As Vector2d, allowFan As Boolean,
                              fans As List(Of ConvexFan))
        Dim a As Point3d = verts(i), v As Point3d = verts(i + 1), nxt As Point3d = verts(i + 2)
        Dim zV As Double = nodeZ(i + 1)
        Dim r1 As SlopeRay = AddMiterStartRay(dt, station, v, zV, na, 0)
        Dim r2 As SlopeRay = AddMiterStartRay(dt, station, v, zV, nbBack, 0, RK_MITER_END)
        If Not _par.ConvexMiter Then
            ' 圆弧模式：T1 → TSJ（间隔 ≤5°，旋转角递增编号）→ T2；仅完整版命令布扇形
            Dim sweep As Double = SignedAngle(na, nbBack)
            Dim fanN As Integer = If(allowFan, ConvexFanCount(sweep), 1)
            For k As Integer = 1 To fanN - 1
                Dim dr As Vector2d = Rot(na, sweep * k / fanN)
                AddAngleRay(dt, station, v.X, v.Y, zV, dr.X, dr.Y, 1.0,
                            Double.MaxValue, SK_CONVEX, k, False)
            Next
            r2.RayNo = fanN
            ' 记扇形范围，供马道/边坡补插判断节点是否落在 T1~T2 之内
            Dim f As New ConvexFan()
            f.Station = station : f.Vx = v.X : f.Vy = v.Y : f.Z = zV
            f.Nx = na.X : f.Ny = na.Y : f.Sweep = sweep
            fans.Add(f)
            Return
        End If
        Dim gRa As Double = Double.NaN, gRb As Double = Double.NaN
        Dim stretch As Double = 1.0, warn As String = Nothing
        Dim tjDir As Vector2d = RidgePlaneDirection(na, nbBack,
                                                    FirstSlopeMOf(station - Eps), FirstSlopeMOf(station + Eps),
                                                    gRa, gRb, stretch, warn)
        If warn IsNot Nothing Then
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage(
                vbLf & prefix_name & "提示：桩号 " & J(station) & " 处" & warn & "。")
        End If
        Dim tj As SlopeRay = AddMiterAngleRay(dt, station, v, zV, tjDir, stretch)
        ' 同 AJ：棱线参数取前段所属边坡段
        tj.HintGrp = GroupAtStation(station - Eps)
        Dim pl As New ChinePlane()
        pl.Vx = v.X : pl.Vy = v.Y : pl.BisX = tjDir.X : pl.BisY = tjDir.Y
        pl.Station = station : pl.Z = zV : pl.Stretch = stretch
        pl.Ad1Sta = Double.NaN : pl.Ad2Sta = Double.NaN
        planes.Add(pl)
        ' 前组：沿前段设计纵线的延长线方向偏移，方向平行 T1；后组：沿纵线逆后段走向偏移，方向平行 T2
        Dim lenA As Double = PlanDist(a, v), lenB As Double = PlanDist(v, nxt)
        Dim td1 As Point3d? = Nothing, td2 As Point3d? = Nothing
        Dim nFront As Integer = 0
        If lenA > Eps Then
            nFront = AssignMiterGroupRayNos(
                MiterVirtualGroup(dt, station, v, zV, na,
                                  (v.X - a.X) / lenA, (v.Y - a.Y) / lenA,
                                  (nodeZ(i + 1) - nodeZ(i)) / lenA, pl, verts, nodeZ, td1, lenA), 1)
        End If
        tj.RayNo = nFront + 1
        Dim nBack As Integer = 0
        If lenB > Eps Then
            nBack = AssignMiterGroupRayNos(
                MiterVirtualGroup(dt, station, v, zV, nbBack,
                                  (v.X - nxt.X) / lenB, (v.Y - nxt.Y) / lenB,
                                  (nodeZ(i + 1) - nodeZ(i + 2)) / lenB, pl, verts, nodeZ, td2, lenB), nFront + 2)
        End If
        r2.RayNo = nFront + nBack + 2
        ' TJ 双终点：终点=TD1（前段侧临界坡口点）、第二终点=TD2；坡口点顺序先 TD1 后 TD2
        tj.EndPts.Clear()
        tj.Ex = Double.NaN : tj.Ey = Double.NaN : tj.Ex2 = Double.NaN : tj.Ey2 = Double.NaN   ' 未求到即为空，不落 (0,0)
        If td1.HasValue Then
            tj.Ex = td1.Value.X : tj.Ey = td1.Value.Y : tj.Ez = td1.Value.Z
            tj.EndPts.Add(New ToeHit() With {.X = td1.Value.X, .Y = td1.Value.Y, .Z = td1.Value.Z})
        End If
        If td2.HasValue Then
            tj.Ex2 = td2.Value.X : tj.Ey2 = td2.Value.Y : tj.Ez2 = td2.Value.Z
            tj.EndPts.Add(New ToeHit() With {.X = td2.Value.X, .Y = td2.Value.Y, .Z = td2.Value.Z})
        End If
        ' TJ 不走 SetRayEnd（双终点不被碎段覆盖），长度须在此补：否则长度 0，坡口线 dt 会按「长度≈0」整条跳过
        If tj.EndPts.Count > 0 Then
            tj.Len_2d = PlanDist(New Point3d(tj.Sx, tj.Sy, 0), New Point3d(tj.Ex, tj.Ey, 0))
            tj.Len_3d = Math.Sqrt(tj.Len_2d ^ 2 + (tj.Ez - tj.Sz) ^ 2)
        End If
    End Sub

    ''' <summary>斜角模式单侧虚拟射线组：按「横向间距 0.5 m」折算起点步长循环偏移起点（设计高程按纵坡外推），
    ''' 逐条「填挖分界 + 删上下」求坡口距离；某条到截断平面的距离大于其坡口距离时（BTLSP/ATLSP），
    ''' 与上一条之间按 (平面距离 − 坡口距离) 线性插值出临界射线 BTLS/ATLS（不入射线 dt），
    ''' 其坡口点即 TD1/TD2，经 criticalToe 带回。返回本组入表射线（RayNo 未编）。</summary>
    ''' <param name="lenLimit">本段纵线长度：起点偏移不超过它，免得虚拟射线跑到邻段桩号上去。</param>
    Private Function MiterVirtualGroup(dt As List(Of SlopeRay), station As Double, v As Point3d, zV As Double,
                                       dir As Vector2d, offX As Double, offY As Double, slopeZ As Double,
                                       plane As ChinePlane, verts As List(Of Point3d), nodeZ As Double(),
                                       ByRef criticalToe As Point3d?, lenLimit As Double) As List(Of SlopeRay)
        criticalToe = Nothing
        Dim group As New List(Of SlopeRay)()
        Dim base As SlopeRay = MakeMiterVirtualRay(station, v.X, v.Y, zV, dir)
        ' 起点步长按「垂直射线方向的有效间距」反算：横向间距 = 步长 × |偏移方向 × 射线方向|。
        ' 定死 0.5 m 时，折点转角很小的地方横向间距只剩几厘米，条带全部叠在一起。
        Dim cross As Double = Math.Abs(offX * dir.Y - offY * dir.X)
        Dim stepLen As Double = RayStep / Math.Max(cross, MITER_MIN_CROSS)
        Dim prevD As Double = 0.0
        Dim prevF As Double = 0.0 - ToeDistOfRay(base, verts, nodeZ)
        For k As Integer = 1 To TEX_RAY_COUNT
            Dim d As Double = k * stepLen
            If d > lenLimit Then Exit For
            Dim r As SlopeRay = AddMiterVirtualRay(dt, station, v.X + offX * d, v.Y + offY * d, zV + slopeZ * d, dir)
            r.ProjSta = RayLineCrossStation(r.Sx, r.Sy, r.DirX, r.DirY, v.X, v.Y, offX, offY, station)
            Dim planeD As Double = PlaneHitT(plane.Vx, plane.Vy, New Vector2d(plane.BisX, plane.BisY),
                                            r.Sx, r.Sy, r.DirX, r.DirY)
            Dim toeD As Double = ToeDistOfRay(r, verts, nodeZ)
            If Double.IsNaN(toeD) OrElse Double.IsInfinity(planeD) Then
                dt.Remove(r) : Return group        ' 无坡口点/平行平面：停止
            End If
            Dim f As Double = planeD - toeD
            If f > 0.0 Then
                ' BTLSP/ATLSP：坡口已收回到截断平面之内，与上一条插值求临界偏移
                Dim dStar As Double = prevD + (d - prevD) * (-prevF) / (f - prevF)
                Dim crit As SlopeRay = MakeMiterVirtualRay(station, v.X + offX * dStar, v.Y + offY * dStar,
                                                           zV + slopeZ * dStar, dir)
                Dim gap As Double = ToeDistOfRay(crit, verts, nodeZ)
                If Not Double.IsNaN(gap) Then
                    Dim px As Double = crit.Sx + crit.DirX * gap, py As Double = crit.Sy + crit.DirY * gap
                    criticalToe = New Point3d(px, py, GroundZAt(px, py))
                End If
                dt.Remove(r)
                Return group
            End If
            group.Add(r)
            prevD = d : prevF = f
        Next
        Return group
    End Function

    ''' <summary>不加入射线 dt 的凸点虚拟射线（临界射线 BTLS/ATLS 与起始射线 T1 用）。</summary>
    Private Shared Function MakeMiterVirtualRay(station As Double, x As Double, y As Double,
                                                z As Double, dir As Vector2d) As SlopeRay
        Dim r As New SlopeRay()
        r.Station = station : r.Sx = x : r.Sy = y : r.Sz = z
        r.DirX = dir.X : r.DirY = dir.Y
        r.StationKind = SK_CONVEX : r.Kind = RK_MITER_VIRTUAL
        Return r
    End Function

    ''' <summary>候选射线的坡口距离：轮廓经填挖分界截断、删上下后起点到第 1 终点的距离；无坡口点返回 NaN。</summary>
    Private Function ToeDistOfRay(r As SlopeRay, verts As List(Of Point3d), nodeZ As Double()) As Double
        Dim g As SlopeGroup = GroupOfRay(r)
        If g Is Nothing Then Return Double.NaN
        Dim isCut As Boolean = Not g.IsFill
        Dim pts As List(Of Point3d) = BuildProfileAt(r.Sx, r.Sy, r.Sz, r.DirX, r.DirY, isCut, r.Scale)
        If pts Is Nothing OrElse pts.Count < 2 Then Return Double.NaN
        pts = CutByBoundary(pts, g, verts, nodeZ)
        Return FirstCrossOffset(pts, isCut)
    End Function

    ''' <summary>轮廓与地面的第 1 个交点（沿轮廓的偏距）：自起点起第一次「保留/不保留」翻转处，二分求交。</summary>
    Private Function FirstCrossOffset(pts As List(Of Point3d), isCut As Boolean) As Double
        Dim side As Integer = If(isCut, -1, 1)
        Dim keep0 As Boolean = InKeep(pts(0), side)
        For i As Integer = 1 To pts.Count - 1
            If InKeep(pts(i), side) = keep0 Then Continue For
            Dim lo As Double = 0.0, hi As Double = 1.0
            For it As Integer = 0 To 15
                Dim mid As Double = (lo + hi) / 2.0
                If InKeep(Lerp3d(pts(i - 1), pts(i), mid), side) = keep0 Then lo = mid Else hi = mid
            Next
            Dim oa As Double = PlanDist(pts(i - 1), pts(0)), ob As Double = PlanDist(pts(i), pts(0))
            Return oa + (ob - oa) * (lo + hi) / 2.0
        Next
        Return Double.NaN
    End Function

    ''' <summary>
    ''' 坡口点：轮廓被截断后可能分成几段。第 1 段只登记末点；从第 2 段起，**起点和末点都登记**——
    ''' 第 2 段以后的起点也是坡面与地面的交点，同样落在坡口边界上，漏了它坡口线就会跨空拉直线。
    ''' 按碎段顺序登记，因此一个桩号可以有多个坡口点。
    ''' </summary>
    Private Shared Sub FillEndPts(r As SlopeRay, pieces As List(Of List(Of Point3d)))
        r.EndPts.Clear()
        For i As Integer = 0 To pieces.Count - 1
            Dim piece As List(Of Point3d) = pieces(i)
            If piece.Count = 0 Then Continue For
            If i > 0 Then AddToe(r, piece(0))
            AddToe(r, piece(piece.Count - 1))
        Next
    End Sub

    ''' <summary>登记一个射线终点（坡口点）；O=该点沿射线的平面偏距。</summary>
    Private Shared Sub AddToe(r As SlopeRay, p As Point3d)
        Dim e As New ToeHit()
        e.X = p.X : e.Y = p.Y : e.Z = p.Z
        e.O = PlanDist(New Point3d(r.Sx, r.Sy, 0), New Point3d(p.X, p.Y, 0))
        r.EndPts.Add(e)
    End Sub

    ''' <summary>射线起点到截断平面的距离（沿射线方向）；平行平面返回 +∞。</summary>
    Private Shared Function PlaneDistOf(r As SlopeRay, pl As ChinePlane) As Double
        Return PlaneHitT(pl.Vx, pl.Vy, New Vector2d(pl.BisX, pl.BisY), r.Sx, r.Sy, r.DirX, r.DirY)
    End Function

    ''' <summary>射线起点到其第1终点的距离；无终点返回 NaN。缺 .O 时按坐标算。</summary>
    Private Shared Function EndDistOf(r As SlopeRay) As Double
        If r.EndPts.Count = 0 Then Return Double.NaN
        If r.EndPts(0).O > 0.0 Then Return r.EndPts(0).O
        Return PlanDist(New Point3d(r.Sx, r.Sy, 0), New Point3d(r.EndPts(0).X, r.EndPts(0).Y, 0))
    End Function

    ''' <summary>
    ''' 凹点两侧临界射线 S1/S2（规格：不入射线 dt）：凹点处 f=0−坡口距离<0（平面交点比坡口点还近），
    ''' 远处 f=平面距离−坡口距离>0；沿桩号自凹点向两侧扫描，取 f 首次由负转正的区间插值出临界桩号，
    ''' 该桩号即 AD1（后段侧）/AD2（前段侧）所在位置，其坡口点必落在凹点截断平面上。
    ''' </summary>
    Private Sub ResolveChineCriticalPts(dt As List(Of SlopeRay), planes As List(Of ChinePlane),
                                        verts As List(Of Point3d), nodeZ As Double())
        For k As Integer = 0 To planes.Count - 1
            Dim pl As ChinePlane = planes(k)
            Dim aj As SlopeRay = Nothing
            For Each r As SlopeRay In dt
                If r.Kind = RK_CHINE_TRIM AndAlso Math.Abs(r.Station - pl.Station) <= 1.0E-6 Then aj = r
            Next
            If aj Is Nothing Then Continue For
            Dim ad1 As New List(Of ToeHit)(), ad2 As New List(Of ToeHit)()
            Dim toe0 As Double = ToeDistAtStation(verts, nodeZ, pl.Station)   ' 凹点桩号处坡口距离
            If Double.IsNaN(toe0) Then toe0 = 0.0
            For Each side As Integer In New Integer() {1, -1}          ' +1=后段侧（AD1）、-1=前段侧（AD2）
                ' 本侧法向射线：按与凹点的桩号距离升序
                Dim near As New List(Of SlopeRay)()
                For Each r As SlopeRay In dt
                    If r.StationKind <> SK_NORMAL OrElse r.Kind <> RK_NORMAL OrElse r.EndPts.Count = 0 Then Continue For
                    Dim dS As Double = (r.Station - pl.Station) * side
                    If dS <= Eps OrElse dS > CHINE_TRIM_WINDOW Then Continue For
                    near.Add(r)
                Next
                near.Sort(Function(x, y) Math.Abs(x.Station - pl.Station).CompareTo(Math.Abs(y.Station - pl.Station)))
                Dim prevSta As Double = pl.Station, prevF As Double = -toe0
                Dim sta As Double = Double.NaN
                For Each r As SlopeRay In near
                    Dim f As Double = PlaneDistOf(r, pl) - EndDistOf(r)
                    If Double.IsNaN(f) OrElse Double.IsInfinity(f) Then Continue For
                    If f >= 0.0 Then
                        If f - prevF > Eps OrElse prevF - f > Eps Then
                            sta = prevSta + (r.Station - prevSta) * (-prevF) / (f - prevF)
                        End If
                        Exit For
                    End If
                    prevSta = r.Station : prevF = f
                Next
                If Double.IsNaN(sta) Then Continue For          ' 本侧坡口始终未被平面吃掉：无需截断
                Dim ad As Point3d? = CriticalToePoint(sta, pl, verts, nodeZ)
                If Not ad.HasValue Then Continue For
                Dim e As New ToeHit()
                e.X = ad.Value.X : e.Y = ad.Value.Y : e.Z = ad.Value.Z
                If side > 0 Then
                    ad1.Add(e)
                    pl.Ad1Sta = sta        ' 后段侧临界桩号（AD1 所在桩号）
                Else
                    ad2.Add(e)
                    pl.Ad2Sta = sta        ' 前段侧临界桩号（AD2 所在桩号）
                End If
            Next
            ' —— 以 AJ 自身扫描出的交地为唯一真值，反算 AD1/AD2 ——
            ' 上面按两条相邻射线的坡口偏距插值，等于把坡口曲线当直线，与棱线上真实交地能差 0.5~3m，
            ' 窗口边界因此与 AJ 交地对不上，成面只能把这段差用扇形兜住。这里改成从 AJ 交点投影回两侧纵线取桩号。
            Dim ajToe As Point3d? = AjToePoint(aj, pl, verts, nodeZ)
            If ajToe.HasValue Then
                Dim e As New ToeHit()
                e.X = ajToe.Value.X : e.Y = ajToe.Value.Y : e.Z = ajToe.Value.Z
                ad1.Clear() : ad2.Clear()
                ad1.Add(e) : ad2.Add(e)
                pl.Ad1Sta = StationOnLeg(verts, pl.Station, ajToe.Value, 1)
                pl.Ad2Sta = StationOnLeg(verts, pl.Station, ajToe.Value, -1)
            End If
            planes(k) = pl
            ' AJ 双终点：坡口线按桩号由低到高连点，所以先前段侧（AD2）、后段侧（AD1）；
            ' 反过来的话，凹点处坡口线先跳到后段再折回前段，图上就是这个自交的小尖角
            aj.EndPts.Clear()
            aj.Ex = Double.NaN : aj.Ey = Double.NaN : aj.Ex2 = Double.NaN : aj.Ey2 = Double.NaN   ' 未求到即为空，不落 (0,0)
            If ad2.Count > 0 Then
                aj.Ex = ad2(0).X : aj.Ey = ad2(0).Y : aj.Ez = ad2(0).Z
                aj.EndPts.Add(ad2(0))
            End If
            If ad1.Count > 0 Then
                aj.Ex2 = ad1(0).X : aj.Ey2 = ad1(0).Y : aj.Ez2 = ad1(0).Z
                aj.EndPts.Add(ad1(0))
            End If
            If aj.EndPts.Count > 0 AndAlso Not Double.IsNaN(aj.Ex) Then
                aj.Len_2d = PlanDist(New Point3d(aj.Sx, aj.Sy, 0), New Point3d(aj.Ex, aj.Ey, 0))
                aj.Len_3d = Math.Sqrt(aj.Len_2d ^ 2 + (aj.Ez - aj.Sz) ^ 2)
            End If
        Next
    End Sub

    ''' <summary>AJ 自身断面的交地点：沿棱线方向按视坡率（Scale=1/cos）建断面，截到填挖分界后取首个交地点。</summary>
    Private Function AjToePoint(aj As SlopeRay, pl As ChinePlane, verts As List(Of Point3d),
                               nodeZ As Double()) As Point3d?
        Dim g As SlopeGroup = GroupOfRay(aj)
        If g Is Nothing Then g = GroupAtStation(pl.Station)
        If g Is Nothing Then Return Nothing
        Dim isCut As Boolean = Not g.IsFill
        Dim pts As List(Of Point3d) = BuildProfileAt(aj.Sx, aj.Sy, aj.Sz, aj.DirX, aj.DirY, isCut, aj.Scale)
        pts = CutByBoundary(pts, g, verts, nodeZ)
        If pts Is Nothing OrElse pts.Count < 2 Then Return Nothing
        Dim u As Double = FirstCrossOffset(pts, isCut)
        If Double.IsNaN(u) Then Return Nothing
        Return PointAtOffset(pts, aj.DirX, aj.DirY, u)
    End Function

    ''' <summary>把点投影到设计纵线上取桩号：side=+1 后段侧、-1 前段侧。</summary>
    Private Function StationOnLeg(verts As List(Of Point3d), cornerSta As Double, p As Point3d, side As Integer) As Double
        Dim vx As Double, vy As Double, tx As Double, ty As Double
        PointAtStation(verts, cornerSta, vx, vy)
        LineDirAtStation(verts, cornerSta + side * 1.0, tx, ty)
        Return cornerSta + (p.X - vx) * tx + (p.Y - vy) * ty
    End Function

    ''' <summary>某桩号法向轮廓的起点到第 1 终点距离（凹点临界插值用）；查不到返回 NaN。</summary>
    Private Function ToeDistAtStation(verts As List(Of Point3d), nodeZ As Double(), sta As Double) As Double
        Dim g As SlopeGroup = GroupAtStation(sta)
        If g Is Nothing Then Return Double.NaN
        Dim x0 As Double, y0 As Double
        PointAtStation(verts, sta, x0, y0)
        Dim tx As Double, ty As Double
        LineDirAtStation(verts, sta, tx, ty)
        Dim nx As Double = If(_sideLeft, -ty, ty), ny As Double = If(_sideLeft, tx, -tx)
        Dim isCut As Boolean = Not g.IsFill
        Dim pts As List(Of Point3d) = BuildProfileAt(x0, y0, DesignZAtStation(verts, nodeZ, sta), nx, ny, isCut, 1.0)
        pts = CutByBoundary(pts, g, verts, nodeZ)
        Return FirstCrossOffset(pts, isCut)
    End Function

    ''' <summary>临界桩号处重建轮廓并截断，返回坡口点（轮廓与地面的交地点）。</summary>
    Private Function CriticalToePoint(sta As Double, pl As ChinePlane,
                                      verts As List(Of Point3d), nodeZ As Double()) As Point3d?
        Dim g As SlopeGroup = GroupAtStation(sta)
        If g Is Nothing Then Return Nothing
        Dim isCut As Boolean = Not g.IsFill
        Dim x0 As Double, y0 As Double
        PointAtStation(verts, sta, x0, y0)
        Dim tx As Double, ty As Double
        LineDirAtStation(verts, sta, tx, ty)
        Dim nx As Double = If(_sideLeft, -ty, ty), ny As Double = If(_sideLeft, tx, -tx)
        Dim pts As List(Of Point3d) = BuildProfileAt(x0, y0, DesignZAtStation(verts, nodeZ, sta), nx, ny, isCut, 1.0)
        Dim truncated As Boolean = False
        pts = CutByChinePlanes(pts, New List(Of ChinePlane)() From {pl}, truncated)
        pts = CutByBoundary(pts, g, verts, nodeZ)
        Dim pieces As List(Of List(Of Point3d)) = SplitByGround(pts, isCut)
        If pieces.Count = 0 Then Return Nothing
        Return pieces(0)(pieces(0).Count - 1)
    End Function

    ''' <summary>
    ''' 坡口线（交线）：在设计面三角上追踪 g = z设计 − z地面 的零等值线。
    ''' 设计面由相邻两条射线的完整轮廓（未按地面切分）按绝对偏距拉链而成——被地形埋住的那一段也必须有面，
    ''' 否则交线只会在最外侧收口，绕不出被埋区的边界。
    ''' 追踪出的每条曲线天然首尾相接：走到设计面外缘自然终止的那几条就是坡口线，被埋区边界是闭合环
    ''' 或开到设计面边界的开曲线；两者同源同层，不再按「碎段段号」人为分层。
    ''' 交点登记进 dt_pkx（边坡 / 线号 / 序号 / X / Y / Z）：线号 = 曲线编号，序号 = 曲线内的点序。
    ''' </summary>
    Private Function DrawToeLine(dt As List(Of SlopeRay),
                                 cacheFull As Dictionary(Of SlopeRay, List(Of Point3d)),
                                 verts As List(Of Point3d),
                                 tr As Transaction, btr As BlockTableRecord,
                                 layerId As ObjectId) As Integer
        _toeDt = New System.Data.DataTable("dt_pkx")
        _toeDt.Columns.Add("边坡", GetType(String))
        _toeDt.Columns.Add("线号", GetType(Integer))
        _toeDt.Columns.Add("序号", GetType(Integer))
        _toeDt.Columns.Add("X", GetType(Double))
        _toeDt.Columns.Add("Y", GetType(Double))
        _toeDt.Columns.Add("Z", GetType(Double))
        _toeLog = ""
        Dim tris As List(Of Point3d()) = BuildDesignTris(dt, cacheFull, verts)
        If tris.Count = 0 Then
            _toeLog = "；设计面为空（相邻轮廓全部被守卫断开），未追踪交线"
            Return 0
        End If
        Dim lines As List(Of List(Of Point3d)) = TraceToeLines(tris)
        Dim drawn As Integer = 0, closedCnt As Integer = 0
        For li As Integer = 0 To lines.Count - 1
            Dim pts As List(Of Point3d) = lines(li)
            If pts.Count < 2 Then Continue For
            If PlanDist(pts(0), pts(pts.Count - 1)) <= 1.0E-4 Then closedCnt += 1
            Dim g As SlopeGroup = GroupAtStation(LineStationOf(pts, verts))
            Dim gName As String = If(g Is Nothing, "", g.Name)
            For k As Integer = 0 To pts.Count - 1
                _toeDt.Rows.Add(gName, li + 1, k + 1, pts(k).X, pts(k).Y, pts(k).Z)
            Next
            Dim pl3 As New Polyline3d(Poly3dType.SimplePoly, ToPoints(pts), False)
            pl3.LayerId = layerId
            btr.AppendEntity(pl3)
            tr.AddNewlyCreatedDBObject(pl3, True)
            drawn += 1
        Next
        _toeLog = "；设计面三角 " & tris.Count & " 个，其中闭合环 " & closedCnt & " 条"
        Return drawn
    End Function

    ''' <summary>
    ''' 设计面三角：按 dt 顺序（桩号 + 射线编号，本来就是扫掠顺序）把相邻两条射线的完整轮廓拉链成带。
    ''' 归属按射线自己的起点与方向定：平行某段法向 → 该段坡面组（垂足可超出段长 = 凸点斜角虚拟射线），
    ''' 过折点 → 棱线/扇形组；虚拟射线前面补上棱线段，配对基准与守卫与 wfpplantrim3d 同一套
    ''' （SweepContours），不再用「到纵线折线的偏距」——凸点外侧楔形区里那个偏距是错的。
    ''' </summary>
    Private Function BuildDesignTris(dt As List(Of SlopeRay),
                                     cacheFull As Dictionary(Of SlopeRay, List(Of Point3d)),
                                     verts As List(Of Point3d)) As List(Of Point3d())
        Dim tris As New List(Of Point3d())()
        If verts Is Nothing OrElse verts.Count < 2 Then Return tris
        Dim sta0(verts.Count - 1) As Double
        For k As Integer = 1 To verts.Count - 1
            sta0(k) = sta0(k - 1) + PlanDist(verts(k - 1), verts(k))
        Next
        Dim contours As New List(Of TrimRay3dLine)()
        For Each r As SlopeRay In dt
            If r.StationKind = SK_ZERO Then Continue For
            Dim pts As List(Of Point3d) = Nothing
            If Not cacheFull.TryGetValue(r, pts) Then Continue For
            If pts Is Nothing OrElse pts.Count < 2 Then Continue For
            If ChainLen(pts) <= Eps Then Continue For
            Dim g As SlopeGroup = Nothing
            Dim isCut As Boolean = False
            If RayGroup(r, g, isCut) <> "" Then Continue For
            Dim c As New TrimRay3dLine() With {.Pts = pts, .IsFill = Not isCut,
                                               .DirX = r.DirX, .DirY = r.DirY}
            ClassifyRay(c, r.Sx, r.Sy, r.DirX, r.DirY, verts, sta0)
            contours.Add(c)
        Next
        Dim tmp As New Preview3DData()
        Dim triCnt As Integer = 0, gapCnt As Integer = 0, badCnt As Integer = 0
        SweepContours(tmp, contours, verts, triCnt, gapCnt, badCnt, Nothing)
        For Each t As Preview3DTri In tmp.Tris
            tris.Add(New Point3d() {
                New Point3d(t.X0, t.Y0, t.Z0),
                New Point3d(t.X1, t.Y1, t.Z1),
                New Point3d(t.X2, t.Y2, t.Z2)})
        Next
        Return tris
    End Function

    ''' <summary>
    ''' 设计面三角上的零等值线追踪：每个三角按三顶点 g 的符号产出 0~2 条线段，
    ''' 交点按「所在三角边的量化键 + 边内序号」去重（相邻三角共享同一条边，交点天然一致），
    ''' 再按端点邻接把线段串成连续曲线。
    ''' </summary>
    Private Function TraceToeLines(tris As List(Of Point3d())) As List(Of List(Of Point3d))
        Dim hits As New List(Of Point3d)()
        Dim hitIdx As New Dictionary(Of String, Integer)()
        Dim segs As New List(Of Integer())()
        For Each t As Point3d() In tris
            Dim g(2) As Double
            Dim ok As Boolean = True
            For k As Integer = 0 To 2
                g(k) = t(k).Z - GroundZAt(t(k).X, t(k).Y)
                If Double.IsNaN(g(k)) Then ok = False
            Next
            If Not ok Then Continue For          ' 三角伸到数模范围外：界外不产生交点，交线在此自然断开
            ' 恰在地面上（g≈0）的顶点按可见侧算，避免一个顶点同时连出三条线段
            Dim s0 As Integer = If(g(0) >= 0.0, 1, -1)
            Dim s1 As Integer = If(g(1) >= 0.0, 1, -1)
            Dim s2 As Integer = If(g(2) >= 0.0, 1, -1)
            If s0 = s1 AndAlso s1 = s2 Then Continue For
            ' 三条边上的交点，按三角边界顺序排成一个环
            Dim ring As New List(Of Integer)()
            For e As Integer = 0 To 2
                Dim a As Point3d = t(e), b As Point3d = t((e + 1) Mod 3)
                Dim eh As List(Of Point3d) = EdgeHits(a, b, g(e), g((e + 1) Mod 3))
                If eh.Count = 0 Then Continue For
                Dim ek As String = EdgeKey(a, b)
                For n As Integer = 0 To eh.Count - 1
                    Dim key As String = ek & "#" & n.ToString()
                    Dim hi As Integer
                    If Not hitIdx.TryGetValue(key, hi) Then
                        hi = hits.Count
                        hits.Add(eh(n))
                        hitIdx(key) = hi
                    End If
                    ring.Add(hi)
                Next
            Next
            ' 奇偶配对：环上第 0、1 个交点连一段，第 2、3 个再连一段……
            For k As Integer = 0 To ring.Count - 2 Step 2
                If ring(k) <> ring(k + 1) Then segs.Add(New Integer() {ring(k), ring(k + 1)})
            Next
        Next

        Dim lines As New List(Of List(Of Point3d))()
        If segs.Count = 0 Then Return lines
        Dim adj As New Dictionary(Of Integer, List(Of Integer))()
        For si As Integer = 0 To segs.Count - 1
            For Each h As Integer In segs(si)
                If Not adj.ContainsKey(h) Then adj(h) = New List(Of Integer)()
                adj(h).Add(si)
            Next
        Next
        Dim used(segs.Count - 1) As Boolean
        For si As Integer = 0 To segs.Count - 1
            If used(si) Then Continue For
            used(si) = True
            Dim head As New List(Of Integer)()
            Dim tail As New List(Of Integer)()
            WalkFrom(segs(si)(1), si, tail, used, segs, adj)
            WalkFrom(segs(si)(0), si, head, used, segs, adj)
            head.Reverse()
            Dim chain As New List(Of Integer)()
            chain.AddRange(head)
            chain.Add(segs(si)(0))
            chain.Add(segs(si)(1))
            chain.AddRange(tail)
            Dim pts As New List(Of Point3d)()
            For Each h As Integer In chain
                If pts.Count > 0 AndAlso PlanDist(pts(pts.Count - 1), hits(h)) <= 1.0E-6 Then Continue For
                pts.Add(hits(h))
            Next
            If pts.Count >= 2 Then lines.Add(pts)
        Next
        Return lines
    End Function

    ''' <summary>
    ''' 沿邻接表从 at 出发一路走到端点：度为 2 的交点才继续，度 1（端点）或度 &gt;2（分叉）到此为止。
    ''' </summary>
    Private Shared Sub WalkFrom(at0 As Integer, fromSeg As Integer, outList As List(Of Integer),
                                used() As Boolean, segs As List(Of Integer()),
                                adj As Dictionary(Of Integer, List(Of Integer)))
        Dim at As Integer = at0
        Dim last As Integer = fromSeg
        While True
            Dim lst As List(Of Integer) = Nothing
            If Not adj.TryGetValue(at, lst) Then Exit While
            If lst.Count <> 2 Then Exit While
            Dim nxt As Integer = If(lst(0) = last, lst(1), lst(0))
            If nxt = fromSeg OrElse used(nxt) Then Exit While
            used(nxt) = True
            Dim other As Integer = If(segs(nxt)(0) = at, segs(nxt)(1), segs(nxt)(0))
            outList.Add(other)
            last = nxt
            at = other
        End While
    End Sub

    ''' <summary>
    ''' 一条设计面边上的交点（按参数升序，通常 0~2 个）：边按 RayStep 分段采样，
    ''' 相邻采样点变号处二分求零——地面是 TIN，一条边可能跨过地面三角形的边界，符号会变两次。
    ''' 采样点落在数模范围外（NaN）的那一段不产生交点。
    ''' </summary>
    Private Function EdgeHits(a As Point3d, b As Point3d, ga As Double, gb As Double) As List(Of Point3d)
        Dim res As New List(Of Point3d)()
        ' 规范端点顺序：同一条几何边被相邻两个三角以相反方向持有时，采样顺序与边内编号必须一致，
        ' 否则两边算出的交点会挂到同一个键上却指向不同的位置。
        If QKey(a.X, a.Y) > QKey(b.X, b.Y) Then
            Dim tp As Point3d = a : a = b : b = tp
            Dim tg As Double = ga : ga = gb : gb = tg
        End If
        Dim steps As Integer = Math.Max(1, CInt(Math.Ceiling(PlanDist(a, b) / RayStep)))
        Dim prevP As Point3d = a
        Dim prevG As Double = ga
        For k As Integer = 1 To steps
            Dim p As Point3d = Lerp3d(a, b, CDbl(k) / steps)
            Dim g As Double = p.Z - GroundZAt(p.X, p.Y)
            If Not Double.IsNaN(g) AndAlso Not Double.IsNaN(prevG) AndAlso (g >= 0.0) <> (prevG >= 0.0) Then
                Dim lo As Double = CDbl(k - 1) / steps, hi As Double = CDbl(k) / steps
                Dim glo As Double = prevG
                For it As Integer = 0 To 15
                    Dim mid As Double = (lo + hi) * 0.5
                    Dim q As Point3d = Lerp3d(a, b, mid)
                    Dim qg As Double = q.Z - GroundZAt(q.X, q.Y)
                    If Double.IsNaN(qg) Then qg = glo
                    If (qg >= 0.0) = (glo >= 0.0) Then
                        lo = mid : glo = qg
                    Else
                        hi = mid
                    End If
                Next
                Dim hit As Point3d = Lerp3d(a, b, (lo + hi) * 0.5)
                Dim hz As Double = GroundZAt(hit.X, hit.Y)
                res.Add(New Point3d(hit.X, hit.Y, If(Double.IsNaN(hz), hit.Z, hz)))
            End If
            prevP = p : prevG = g
        Next
        Return res
    End Function

    ''' <summary>三角边的量化键：两端点各自量化后排序拼接，相邻三角共享的边得到同一个键。</summary>
    Private Shared Function EdgeKey(a As Point3d, b As Point3d) As String
        Dim ka As Long = QKey(a.X, a.Y), kb As Long = QKey(b.X, b.Y)
        If ka <= kb Then Return ka.ToString() & "|" & kb.ToString()
        Return kb.ToString() & "|" & ka.ToString()
    End Function

    ''' <summary>折线中点投影到设计纵线上的桩号（查所属边坡用）。</summary>
    Private Shared Function LineStationOf(pts As List(Of Point3d), verts As List(Of Point3d)) As Double
        Dim mid As Point3d = pts(pts.Count \ 2)
        Dim path As PathD = PathOfVerts(verts)
        Dim sD As Double = 0, dx As Double = 0, dy As Double = 0
        ProjectOnPath(mid.X, mid.Y, path, sD, dx, dy)
        Return sD
    End Function

    ''' <summary>点坐标量化键（×1e4 取整，重复点归并）。</summary>
    Private Shared Function QKey(x As Double, y As Double) As Long
        Return (CLng(Math.Round(x * 10000.0)) << 32) Or (CLng(Math.Round(y * 10000.0)) And &HFFFFFFFFL)
    End Function

    Private Shared Function PathOfVerts(verts As List(Of Point3d)) As PathD
        Dim path As New PathD()
        For Each v As Point3d In verts
            path.Add(New PointD(v.X, v.Y))
        Next
        Return path
    End Function

    ''' <summary>单个实体上某程序名的第 ord 个实数字段（1 起）取整；没有该 XData 返回 0。</summary>
    Private Shared Function XDataRealField(ent As Entity, appName As String, ord As Integer) As Integer
        Dim rb As ResultBuffer = XDataHelper.Read(ent, appName)
        If rb Is Nothing Then Return 0
        Dim v As Integer = CInt(XDataHelper.GetReal(rb, ord))
        rb.Dispose()
        Return v
    End Function

    ''' <summary>轮廓线属性：对象类型 / 边坡编号 / 边坡类型 / 桩号 / 轮廓id（全图递增）/ 轮廓分段编号 / 射线性质 / 桩号性质。
    ''' 后两项取该桩号那条射线的 dt 属性（射线性质 = dt射线的射线性质，桩号性质 = 凸点/凹点/普通点）。</summary>
    Private Shared Sub TagProfile(pl3 As Polyline3d, g As SlopeGroup, r As SlopeRay, segNo As Integer)
        _profileId += 1
        XDataHelper.Write(pl3, CUT_XDATA_APP, New TypedValue() {
            New TypedValue(DxfCode.ExtendedDataAsciiString, OT_CONTOUR),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(If(g Is Nothing, 0, g.No))),
            New TypedValue(DxfCode.ExtendedDataAsciiString, If(g Is Nothing, "", g.Type)),
            New TypedValue(DxfCode.ExtendedDataReal, r.Station),
            New TypedValue(DxfCode.ExtendedDataReal, CDbl(_profileId)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(segNo)),
            New TypedValue(DxfCode.ExtendedDataAsciiString, r.Kind),
            New TypedValue(DxfCode.ExtendedDataAsciiString, r.StationKind)})
    End Sub

    ''' <summary>坡口线属性：对象类型 / 坡口线id（全图递增）/ 边坡编号 / 边坡类型 / 坡口线分段编号（本边坡内自 1 起）。</summary>
    Private Shared Sub TagToeLine(pl3 As Polyline3d, g As SlopeGroup, segNo As Integer)
        _toeLineId += 1
        XDataHelper.Write(pl3, CUT_XDATA_APP, New TypedValue() {
            New TypedValue(DxfCode.ExtendedDataAsciiString, OT_TOE),
            New TypedValue(DxfCode.ExtendedDataReal, CDbl(_toeLineId)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(If(g Is Nothing, 0, g.No))),
            New TypedValue(DxfCode.ExtendedDataAsciiString, If(g Is Nothing, "", g.Type)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(segNo))})
    End Sub

    ''' <summary>马道线 / 边坡线属性：对象类型 / 边坡编号 / 边坡类型 / 边坡等级。</summary>
    Private Shared Sub TagLevelLine(pl3 As Polyline3d, g As SlopeGroup, level As Integer, isBerm As Boolean)
        XDataHelper.Write(pl3, CUT_XDATA_APP, New TypedValue() {
            New TypedValue(DxfCode.ExtendedDataAsciiString, If(isBerm, OT_BERM, OT_SLOPE)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(If(g Is Nothing, 0, g.No))),
            New TypedValue(DxfCode.ExtendedDataAsciiString, If(g Is Nothing, "", g.Type)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(level))})
    End Sub

    ''' <summary>某图层上某种线的属性核对文本（自测用）：条数、已写属性的条数、末字段分布
    ''' （轮廓/坡口线即分段编号、马道线/边坡线即边坡等级）、一条样例的组码与值。
    ''' 按对象类型（kind）过滤，不看程序名。</summary>
    Private Shared Function DescribeLineXData(db As Database, tr As Transaction,
                                              layerName As String, kind As String) As String
        Dim n As Integer = 0, tagged As Integer = 0, sample As String = ""
        Dim hist As New Dictionary(Of Integer, Integer)()
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
        For Each oid As ObjectId In btr
            Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
            If ent Is Nothing OrElse Not String.Equals(ent.Layer, layerName, StringComparison.OrdinalIgnoreCase) Then Continue For
            n += 1
            If LineKindOf(ent) <> kind Then Continue For
            Dim rb As ResultBuffer = XDataHelper.Read(ent, CUT_XDATA_APP)
            If rb Is Nothing Then Continue For
            tagged += 1
            Dim lastInt As Integer = 0
            For Each tv As TypedValue In rb
                If tv.TypeCode = DxfCode.ExtendedDataInteger16 Then lastInt = CInt(tv.Value)
                If tagged = 1 Then sample &= If(sample = "", "", " / ") & CInt(tv.TypeCode) & "=" & tv.Value.ToString()
            Next
            hist(lastInt) = CInt(If(hist.ContainsKey(lastInt), hist(lastInt), 0)) + 1
            rb.Dispose()
        Next
        Dim keys As New List(Of Integer)(hist.Keys)
        keys.Sort()
        Dim info As String = ""
        For Each k As Integer In keys
            info &= If(info = "", "", "、") & k & "=" & hist(k)
        Next
        Return layerName & "（" & TypeNameOf(kind) & "）：线 " & n & " 条，带属性 " & tagged & " 条，末字段 " & info & "，样例 " & sample
    End Function

    ''' <summary>轮廓落图：颜色按射线性质分（RayKindAci），与射线图例同一套色号。
    ''' 轮廓在 RayPieces 里已经定形，这里给几段画几段，不做任何删改；每段末点都是该射线的坡口点。
    ''' 每段写自身属性：同一桩号被地形切成几段就是几个轮廓，分段编号自设计点起 1、2、3…
    ''' </summary>
    Private Function DrawPieces(pieces As List(Of List(Of Point3d)), aci As Short,
                                tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                ByRef segCnt As Integer, r As SlopeRay, g As SlopeGroup) As Integer
        Dim n As Integer = 0
        For Each piece As List(Of Point3d) In pieces
            If piece.Count < 2 Then Continue For
            Dim pl3 As New Polyline3d(Poly3dType.SimplePoly, ToPoints(piece), False)
            pl3.LayerId = layerId
            pl3.ColorIndex = aci
            btr.AppendEntity(pl3)
            tr.AddNewlyCreatedDBObject(pl3, True)
            TagProfile(pl3, g, r, n + 1)
            segCnt += piece.Count - 1
            n += 1
        Next
        Return n
    End Function

    ''' <summary>桩号处按放坡方向生成的轮廓线（断面图 wftrimraysec 用；射线版轮廓见 BuildProfileAt）。</summary>
    Private Function BuildProfile(verts As List(Of Point3d), nodeZ As Double(),
                                  sta As Double, isCut As Boolean) As List(Of Point3d)
        Dim x0 As Double, y0 As Double
        PointAtStation(verts, sta, x0, y0)
        Dim tx As Double, ty As Double
        LineDirAtStation(verts, sta, tx, ty)
        Dim nx As Double = If(_sideLeft, -ty, ty), ny As Double = If(_sideLeft, tx, -tx)
        Return BuildProfileAt(x0, y0, DesignZAtStation(verts, nodeZ, sta), nx, ny, isCut, 1.0)
    End Function

    ''' <summary>按给定起点与水平放坡方向生成轮廓线；scale 为水平拉长系数（棱线取 1/cos(β−φ)：
    ''' 坡率与马道宽度同比例变缓/加宽，级高不变）。</summary>
    Private Function BuildProfileAt(x0 As Double, y0 As Double, z0 As Double,
                                    nx As Double, ny As Double, isCut As Boolean,
                                    scale As Double) As List(Of Point3d)
        Dim sign As Integer = If(isCut, 1, -1)
        Dim o As Double = 0.0, z As Double = z0
        Dim pts As New List(Of Point3d)()
        pts.Add(New Point3d(x0, y0, z))
        ' 第 1~nLv 级按参数表逐级走（坡面 + 马道）
        Dim nLv As Integer = _par.CountOf(isCut)
        For j As Integer = 1 To nLv
            Dim hj As Double = _par.HAt(isCut, j)
            o += _par.MAt(isCut, j) * hj * scale : z += sign * hj
            pts.Add(New Point3d(x0 + nx * o, y0 + ny * o, z))
            Dim bw As Double = _par.BermAt(isCut, j)
            If bw > Eps Then
                o += bw * scale
                pts.Add(New Point3d(x0 + nx * o, y0 + ny * o, z))
            End If
        Next
        ' 末端控制：方式 2 竖直延伸交地；方式 1 按末级坡率延伸交地，竖向高度一律 TAIL_RISE
        If _par.TailModeOf(isCut) = 2 Then
            z += sign * TAIL_RISE
        Else
            o += _par.MAt(isCut, nLv) * TAIL_RISE * scale : z += sign * TAIL_RISE
        End If
        pts.Add(New Point3d(x0 + nx * o, y0 + ny * o, z))
        Return pts
    End Function

    ''' <summary>轮廓线水平单位方向：首段可能竖直（水平投影为 0），往后取第一个有水平投影的段。</summary>
    Private Function ProfileDir(pts As List(Of Point3d), ByRef ux As Double, ByRef uy As Double) As Boolean
        For i As Integer = 1 To pts.Count - 1
            Dim dx As Double = pts(i).X - pts(0).X, dy As Double = pts(i).Y - pts(0).Y
            Dim l As Double = Math.Sqrt(dx * dx + dy * dy)
            If l > Eps Then
                ux = dx / l : uy = dy / l
                Return True
            End If
        Next
        Return False
    End Function

    ''' <summary>轮廓上偏距 limit 处的点：XY 落在轮廓水平方向上，Z 取轮廓自身的线性插值（保住坡率）。</summary>
    Private Shared Function PointAtOffset(pts As List(Of Point3d), ux As Double, uy As Double,
                                          limit As Double) As Point3d
        Dim zq As Double = pts(0).Z
        For i As Integer = 1 To pts.Count - 1
            Dim oa As Double = PlanDist(pts(i - 1), pts(0)), oi As Double = PlanDist(pts(i), pts(0))
            If oi - oa > Eps Then
                If limit <= oi + Eps Then
                    zq = pts(i - 1).Z + (pts(i).Z - pts(i - 1).Z) * (limit - oa) / (oi - oa)
                    Exit For
                End If
                zq = pts(i).Z
            Else
                zq = pts(i).Z
            End If
        Next
        Return New Point3d(pts(0).X + ux * limit, pts(0).Y + uy * limit, zq)
    End Function

    ''' <summary>
    ''' 沿轮廓按偏距 limit 截断：保留起点至 limit 的部分，删掉 limit 至轮廓终点（TAIL_RISE 延伸端）的部分。
    ''' </summary>
    Private Function CutAtOffset(pts As List(Of Point3d), ux As Double, uy As Double, limit As Double) As List(Of Point3d)
        Dim out As New List(Of Point3d)()
        For i As Integer = 0 To pts.Count - 1
            If PlanDist(pts(i), pts(0)) < limit - Eps Then out.Add(pts(i)) : Continue For
            out.Add(PointAtOffset(pts, ux, uy, limit))
            Return out
        Next
        Return out
    End Function

    ''' <summary>
    ''' 沿轮廓按偏距 limit 截断：删掉起点至 limit 的部分，保留 limit 至轮廓终点的部分；
    ''' 交点落在轮廓之外（起点之前或终点之后）返回 Nothing，即该轮廓与平面不相交。
    ''' </summary>
    Private Function CutFromOffset(pts As List(Of Point3d), ux As Double, uy As Double, limit As Double) As List(Of Point3d)
        Dim total As Double = PlanDist(pts(pts.Count - 1), pts(0))
        If Double.IsInfinity(limit) OrElse limit <= Eps OrElse limit >= total - Eps Then Return Nothing
        Dim out As New List(Of Point3d)()
        out.Add(PointAtOffset(pts, ux, uy, limit))
        For i As Integer = 0 To pts.Count - 1
            If PlanDist(pts(i), pts(0)) > limit + Eps Then out.Add(pts(i))
        Next
        Return If(out.Count >= 2, out, Nothing)
    End Function

    ''' <summary>截到偏距 limit 以内：保留 u ≤ limit 的一段，limit 处插一个点（CutFromOffset 的反向）。</summary>
    Private Shared Function CutToOffset(pts As List(Of Point3d), ux As Double, uy As Double, limit As Double) As List(Of Point3d)
        If pts Is Nothing OrElse pts.Count < 2 Then Return pts
        Dim total As Double = PlanDist(pts(pts.Count - 1), pts(0))
        If Double.IsInfinity(limit) OrElse limit >= total - Eps Then Return pts
        If limit <= Eps Then Return Nothing
        Dim out As New List(Of Point3d)()
        For i As Integer = 0 To pts.Count - 1
            If PlanDist(pts(i), pts(0)) < limit - Eps Then out.Add(pts(i))
        Next
        out.Add(PointAtOffset(pts, ux, uy, limit))
        Return If(out.Count >= 2, out, Nothing)
    End Function

    ''' <summary>棱线射线（TJ/AJ）设计面沿自身方向的总偏距：设计点→末级马道末点
    ''' （各级坡面水平投影 + 各级马道宽，均乘水平拉长系数）。</summary>
    Private Function RidgeDesignOffset(r As SlopeRay, isCut As Boolean) As Double
        Dim u As Double = 0.0
        For j As Integer = 1 To _par.CountOf(isCut)
            u += (_par.MAt(isCut, j) * _par.HAt(isCut, j) + _par.BermAt(isCut, j)) * r.Scale
        Next
        Return u
    End Function

    ''' <summary>棱线射线轮廓定形：只按偏距 limit 截尾，不做地面切分（保留自设计点起的整段设计面）。
    ''' limit 无效（≤0）时返回原轮廓，尾部交由调用方兜底。</summary>
    Private Shared Function NoGroundSplit(pts As List(Of Point3d), limit As Double,
                                          ux As Double, uy As Double) As List(Of Point3d)
        If limit <= Eps Then Return pts
        Dim cut As List(Of Point3d) = CutToOffset(pts, ux, uy, limit)
        Return If(cut Is Nothing, pts, cut)
    End Function

    ''' <summary>凸点圆弧过渡的扇形范围（马道/边坡补插时判断节点是否落在 T1~T2 之内）。</summary>
    Private Class ConvexFan
        Public Station As Double, Vx As Double, Vy As Double, Z As Double
        ''' <summary>T1 方向（前段法向）与 T1→T2 的有符号旋转角。</summary>
        Public Nx As Double, Ny As Double, Sweep As Double
    End Class

    ''' <summary>
    ''' 马道和边坡轮廓补插（wftrimray3）：先按「挖填截断法」把马道线、边坡线画到平面上；
    ''' 再取这些线的两个端点，沿其法向落回设计纵线求桩号：该桩号不是折点（凸点/凹点）、
    ''' 该桩号上还没有真正算过的射线，就在此桩号补一条对应性质的射线（马道补插 / 边坡补插），
    ''' 并记下端点所属的边坡段，避免组端桩号取错边坡。返回实际补入并算出坡口的射线条数。
    ''' </summary>
    Private Function InsertFeatureRays(dt As List(Of SlopeRay),
                                       cache As Dictionary(Of SlopeRay, List(Of List(Of Point3d))),
                                       cacheFull As Dictionary(Of SlopeRay, List(Of Point3d)),
                                       fans As List(Of ConvexFan), miterPlanes As List(Of ChinePlane),
                                       verts As List(Of Point3d), nodeZ As Double(),
                                       db As Database, tr As Transaction, btr As BlockTableRecord,
                                       ByRef stat As Integer()) As Integer
        Dim feat As New System.Data.DataTable()
        For Each col As String In New String() {"X", "Y"} : feat.Columns.Add(col, GetType(Double)) : Next
        feat.Columns.Add("IsBerm", GetType(Boolean))
        For Each col As String In New String() {"StartStation", "EndStation"} : feat.Columns.Add(col, GetType(Double)) : Next
        feat.Columns.Add("IsFill", GetType(Boolean))
        DrawPlanCutLevels(verts, nodeZ, db, tr, btr, feat)
        Dim chine As PathD = PathOfVerts(verts)
        Dim axisLen As Double = PathLength(verts)
        Dim cand As New List(Of SlopeRay)()
        ' 桩号索引一次建好：补插点上千个，若逐条扫 dt（几千条）判重与取号会退化成平方级
        Dim staNext As New Dictionary(Of Long, Integer)()
        Dim staBusy As New HashSet(Of Long)()
        For Each r0 As SlopeRay In dt
            Dim k0 As Long = StationKey(r0.Station)
            Dim v0 As Integer = 0
            If staNext.TryGetValue(k0, v0) Then staNext(k0) = Math.Max(v0, r0.RayNo + 1) Else staNext(k0) = r0.RayNo + 1
            If r0.StationKind <> SK_ZERO Then staBusy.Add(k0)
        Next
        For Each row As System.Data.DataRow In feat.Rows
            stat(0) += 1
            Dim isBerm As Boolean = CBool(row("IsBerm"))
            Dim p As New Point2d(CDbl(row("X")), CDbl(row("Y")))
            Dim g As SlopeGroup = FindGroup(CDbl(row("StartStation")), CDbl(row("EndStation")))
            If g Is Nothing Then stat(1) += 1 : Continue For
            Dim isCutRow As Boolean = Not g.IsFill
            If (isCutRow AndAlso Not _par.DoCut) OrElse (Not isCutRow AndAlso Not _par.DoFill) Then stat(1) += 1 : Continue For
            ' 凸点扇区内：斜角模式按 T1/T2 偏移补插虚拟射线、圆角模式从凸点加角度射线（桩号性质=凸点）
            If InsertCornerFeatRay(p, isBerm, g, dt, cand, fans, miterPlanes, verts, nodeZ) Then Continue For
            Dim sD As Double = 0, nx As Double = 0, ny As Double = 0
            Dim sta As Double = ProjectOnPath(p.X, p.Y, chine, sD, nx, ny)
            If Double.IsNaN(sta) Then stat(1) += 1 : Continue For
            If sta <= Eps OrElse sta >= axisLen - Eps Then stat(1) += 1 : Continue For
            If IsTurnStation(verts, sta) Then stat(1) += 1 : Continue For
            Dim staKey As Long = StationKey(sta)
            If staBusy.Contains(staKey) Then stat(1) += 1 : Continue For
            Dim isCut As Boolean = isCutRow
            Dim nr As New SlopeRay()
            nr.Station = sta
            Dim x0 As Double = 0, y0 As Double = 0
            PointAtStation(verts, sta, x0, y0)
            nr.Sx = x0 : nr.Sy = y0
            nr.Sz = DesignZAtStation(verts, nodeZ, sta)
            Dim tx2 As Double = 0, ty2 As Double = 0
            LineDirAtStation(verts, sta, tx2, ty2)
            nr.DirX = If(_sideLeft, -ty2, ty2) : nr.DirY = If(_sideLeft, tx2, -tx2)
            nr.StationKind = SK_NORMAL
            nr.Kind = If(isBerm, RK_BERM_FILL, RK_SLOPE_FILL)
            Dim nextNo As Integer = 0
            staNext.TryGetValue(staKey, nextNo)
            nr.RayNo = nextNo
            nr.HintGrp = g
            dt.Add(nr)
            cand.Add(nr)
            staBusy.Add(staKey)
            staNext(staKey) = nr.RayNo + 1
        Next
        Dim n As Integer = 0
        For Each r As SlopeRay In cand
            Dim g As SlopeGroup = Nothing
            Dim isCut As Boolean = False
            If RayGroup(r, g, isCut) <> "" Then dt.Remove(r) : stat(2) += 1 : Continue For
            Dim truncated As Boolean = False
            Dim fullPts As List(Of Point3d) = Nothing
            Dim pieces As List(Of List(Of Point3d)) = RayPieces(r, g, isCut, miterPlanes, Nothing, verts, nodeZ, truncated, fullPts)
            If pieces Is Nothing OrElse pieces.Count = 0 Then dt.Remove(r) : stat(2) += 1 : Continue For
            cache(r) = pieces
            If fullPts IsNot Nothing AndAlso fullPts.Count >= 2 Then cacheFull(r) = fullPts
            FillEndPts(r, pieces)
            SetRayEnd(r, pieces)
            r.InsertedFeat = True
            n += 1
        Next
        For Each f As ConvexFan In fans
            RenumberFanRays(dt, f)
        Next
        For Each pl As ChinePlane In miterPlanes
            RenumberMiterRays(dt, pl)
        Next
        Return n
    End Function

    ''' <summary>
    ''' 端点落在某凸点 T1~T2 之内时的补插：斜角模式按该侧 T1/T2 平行偏移加虚拟补插射线
    ''' （性质=凸点斜角虚拟射线马道/边坡补插，桩号性质=凸点）；圆角模式从凸点向该点加一条角度射线。
    ''' 不在任何凸点扇区内返回 False（由调用方按桩号补插）。
    ''' </summary>
    Private Function InsertCornerFeatRay(p As Point2d, isBerm As Boolean, g As SlopeGroup,
                                         dt As List(Of SlopeRay), cand As List(Of SlopeRay),
                                         fans As List(Of ConvexFan),
                                         miterPlanes As List(Of ChinePlane), verts As List(Of Point3d),
                                         nodeZ As Double()) As Boolean
        For Each f As ConvexFan In fans
            Dim ux As Double = p.X - f.Vx, uy As Double = p.Y - f.Vy
            Dim len As Double = Math.Sqrt(ux ^ 2 + uy ^ 2)
            If len <= Eps Then Return True                  ' 端点就在凸点上，无需补插
            ux /= len : uy /= len
            Dim a As Double = SignedAngle(New Vector2d(f.Nx, f.Ny), New Vector2d(ux, uy))
            If Not InSweep(a, f.Sweep) Then Continue For
            Dim r As SlopeRay = AddAngleRay(dt, f.Station, f.Vx, f.Vy, f.Z, ux, uy, 1.0,
                                            Double.MaxValue, SK_CONVEX, 0, False)
            r.HintGrp = g
            cand.Add(r)
            Return True
        Next
        For Each pl As ChinePlane In miterPlanes
            Dim t1 As SlopeRay = CornerRay(dt, pl.Station, RK_MITER_START)
            Dim t2 As SlopeRay = CornerRay(dt, pl.Station, RK_MITER_END)
            If t1 Is Nothing OrElse t2 Is Nothing Then Continue For
            Dim ux As Double = p.X - pl.Vx, uy As Double = p.Y - pl.Vy
            Dim len As Double = Math.Sqrt(ux ^ 2 + uy ^ 2)
            If len <= Eps Then Return True
            ux /= len : uy /= len
            Dim a As Double = SignedAngle(New Vector2d(t1.DirX, t1.DirY), New Vector2d(ux, uy))
            Dim aT2 As Double = SignedAngle(New Vector2d(t1.DirX, t1.DirY), New Vector2d(t2.DirX, t2.DirY))
            If Not InSweep(a, aT2) Then Continue For
            Dim aTJ As Double = SignedAngle(New Vector2d(t1.DirX, t1.DirY), New Vector2d(pl.BisX, pl.BisY))
            ' 端点在 TJ~T1 之间按前段前进方向偏移（T1X 补轮廓），在 TJ~T2 之间按后段后退方向偏移（T2X 补轮廓）
            Dim front As Boolean = If(aT2 > 0.0, a <= aTJ, a >= aTJ)
            Dim offX As Double = 0, offY As Double = 0, tx As Double = 0, ty As Double = 0
            If front Then
                LineDirAtStation(verts, pl.Station - 1.0E-6, tx, ty)
                offX = tx : offY = ty
            Else
                LineDirAtStation(verts, pl.Station + 1.0E-6, tx, ty)
                offX = -tx : offY = -ty
            End If
            Dim d As Double = (p.X - pl.Vx) * offX + (p.Y - pl.Vy) * offY
            If d < 0.0 Then d = 0.0
            Dim r2 As New SlopeRay()
            r2.Station = pl.Station : r2.StationKind = SK_CONVEX
            r2.Sx = pl.Vx + offX * d : r2.Sy = pl.Vy + offY * d
            r2.Sz = pl.Z + GradeAlong(verts, nodeZ, pl.Station, front) * d
            r2.DirX = If(front, t1.DirX, t2.DirX) : r2.DirY = If(front, t1.DirY, t2.DirY)
            r2.Kind = If(isBerm, RK_MT_BERM_FILL, RK_MT_SLOPE_FILL)
            r2.Cap = Double.MaxValue
            r2.IsMiterVirtual = True
            r2.ProjSta = RayLineCrossStation(r2.Sx, r2.Sy, r2.DirX, r2.DirY, pl.Vx, pl.Vy, offX, offY, pl.Station)
            r2.HintGrp = g
            dt.Add(r2)
            cand.Add(r2)
            Return True
        Next
        Return False
    End Function

    ''' <summary>相对 T1 的旋转角是否落在 0~sweep 之间（sweep 有正负，随凸点转向）。</summary>
    Private Shared Function InSweep(a As Double, sweep As Double) As Boolean
        If sweep > 0.0 Then Return a > Eps AndAlso a < sweep - Eps
        Return a < -Eps AndAlso a > sweep + Eps
    End Function

    ''' <summary>凸点桩号上指定性质的射线。</summary>
    Private Shared Function CornerRay(dt As List(Of SlopeRay), station As Double, kind As String) As SlopeRay
        For Each r As SlopeRay In dt
            If r.Kind = kind AndAlso Math.Abs(r.Station - station) <= 1.0E-6 Then Return r
        Next
        Return Nothing
    End Function

    ''' <summary>设计纵线在桩号处的纵坡（沿前段前进 / 后段后退方向，每米的高差）。</summary>
    Private Function GradeAlong(verts As List(Of Point3d), nodeZ As Double(), station As Double,
                                front As Boolean) As Double
        Dim dz As Double = DesignZAtStation(verts, nodeZ, station + 0.5) - DesignZAtStation(verts, nodeZ, station - 0.5)
        Return If(front, dz, -dz)
    End Function

    ''' <summary>斜角凸点重新编号：T1、TX1（按投影桩号升序）、TJ、TX2（按投影桩号升序）、T2。</summary>
    Private Shared Sub RenumberMiterRays(dt As List(Of SlopeRay), pl As ChinePlane)
        Dim t1 As SlopeRay = CornerRay(dt, pl.Station, RK_MITER_START)
        Dim t2 As SlopeRay = CornerRay(dt, pl.Station, RK_MITER_END)
        If t1 Is Nothing OrElse t2 Is Nothing Then Return
        Dim front As New List(Of SlopeRay)(), back As New List(Of SlopeRay)()
        For Each r As SlopeRay In dt
            If Math.Abs(r.Station - pl.Station) > 1.0E-6 Then Continue For
            If r.Kind <> RK_MITER_VIRTUAL AndAlso r.Kind <> RK_MT_BERM_FILL AndAlso
               r.Kind <> RK_MT_SLOPE_FILL Then Continue For
            If Math.Abs(r.DirX * t1.DirX + r.DirY * t1.DirY) >= 0.9 Then front.Add(r) Else back.Add(r)
        Next
        t1.RayNo = 0
        Dim n1 As Integer = AssignMiterGroupRayNos(front, 1)
        Dim tj As SlopeRay = CornerRay(dt, pl.Station, RK_CONVEX_TRIM)
        If tj IsNot Nothing Then tj.RayNo = n1 + 1
        Dim n2 As Integer = AssignMiterGroupRayNos(back, n1 + 2)
        t2.RayNo = n1 + n2 + 2
    End Sub

    ''' <summary>桩号量化键（1e-6 m）：同一桩号的射线共用一个键，替代「逐条扫整张射线表」判重与取号。</summary>
    Private Shared Function StationKey(st As Double) As Long
        Return CLng(Math.Round(st * 1.0E6))
    End Function

    ''' <summary>按起止桩号反查边坡段（补插点所属的边坡段，组端桩号也不会取错）。</summary>
    Private Function FindGroup(startStation As Double, endStation As Double) As SlopeGroup
        For Each g As SlopeGroup In _groups
            If Math.Abs(g.StartStation - startStation) <= 1.0E-6 AndAlso
               Math.Abs(g.EndStation - endStation) <= 1.0E-6 Then Return g
        Next
        Return Nothing
    End Function

    ''' <summary>
    ''' 放坡平面（挖填截断法）的马道线与边坡线：直接用挖填截断法的绘制链
    ''' （按段 SubPathByStation → OneSideOffset 偏移 → BuildCutRuns 按数模截断），逐保留段落图（挖洋红、填青）。
    ''' feat 收集这些线的端点（X、Y、是否马道线、所属边坡段起止桩号、挖/填），供补插射线用。
    ''' </summary>
    Private Sub DrawPlanCutLevels(verts As List(Of Point3d), nodeZ As Double(),
                                  db As Database, tr As Transaction, btr As BlockTableRecord,
                                  feat As System.Data.DataTable)
        Dim bermLayer As ObjectId = TextHelper.EnsureLayer(db, tr, BERM_LINE_LAYER)
        Dim slopeLayer As ObjectId = TextHelper.EnsureLayer(db, tr, SLOPE_LINE_LAYER)
        ' 平面路径与各点设计高程（与 wfpplantrim3d 的 ctx 同口径）
        Dim path As New PathD()
        Dim axisZ As New List(Of Double)()
        For i As Integer = 0 To verts.Count - 1
            If path.Count > 0 AndAlso Math.Abs(path(path.Count - 1).x - verts(i).X) <= 1.0E-6 AndAlso
               Math.Abs(path(path.Count - 1).y - verts(i).Y) <= 1.0E-6 Then Continue For
            path.Add(New PointD(verts(i).X, verts(i).Y))
            axisZ.Add(nodeZ(i))
        Next
        Dim axis As Double() = StationAxis(verts)
        Dim sideSign As Integer = If(_sideLeft, 1, -1)
        Dim joinType As JoinType = If(_par.ConvexMiter, JoinType.Miter, JoinType.Round)
        Dim dropped As Integer = 0
        For Each g As SlopeGroup In _groups
            Dim isCut As Boolean = Not g.IsFill
            If isCut AndAlso Not _par.DoCut Then Continue For
            If Not isCut AndAlso Not _par.DoFill Then Continue For
            Dim basePath As PathD = SubPathByStation(path, g.StartStation, g.EndStation)
            If basePath.Count < 2 Then Continue For
            Dim sgn As Double = If(isCut, 1.0, -1.0)
            Dim lastOffset As Double = 0.0
            For j As Integer = 1 To _par.CountOf(isCut)
                Dim drop As Double = SlopeDrop(_par, isCut, j)
                Dim rTop As Double = _par.TopO(isCut, j, 1.0)
                If Math.Abs(rTop - lastOffset) > 1.0E-6 Then
                    AddCutLine(basePath, rTop, slopeLayer, sideSign, joinType, path, axisZ,
                               sgn, drop, isCut, tr, btr, dropped, feat, g, False)
                    lastOffset = rTop
                End If
                Dim rBerme As Double = _par.BermO(isCut, j, 1.0)
                If rBerme > 1.0E-6 Then
                    AddCutLine(basePath, rBerme, bermLayer, sideSign, joinType, path, axisZ,
                               sgn, drop, isCut, tr, btr, dropped, feat, g, True)
                    lastOffset = rBerme
                End If
            Next
        Next
    End Sub

    ''' <summary>偏移落在第几级：级线是逐级偏移出来的，坡顶偏距或马道外沿偏距与参数表第 j 级对上，级号就是 j。</summary>
    Private Function LevelAtOffset(isCut As Boolean, offset As Double) As Integer
        For j As Integer = 1 To _par.CountOf(isCut)
            If Math.Abs(_par.TopO(isCut, j, 1.0) - offset) <= 1.0E-6 OrElse
               Math.Abs(_par.BermO(isCut, j, 1.0) - offset) <= 1.0E-6 Then Return j
        Next
        Return _par.CountOf(isCut)
    End Function

    ''' <summary>一条级线（坡面或马道）：偏移 → 按数模截断 → 每个保留段落图，并把两个端点登记为补插点。
    ''' 每条线写自身属性：边坡编号 / 边坡类型 / 边坡等级（取该线偏移所在的级号，不按 Z 反算）。</summary>
    Private Sub AddCutLine(basePath As PathD, offset As Double, layerId As ObjectId,
                           sideSign As Integer, joinType As JoinType, path As PathD, axisZ As List(Of Double),
                           sgn As Double, drop As Double, isCut As Boolean,
                           tr As Transaction, btr As BlockTableRecord, ByRef dropped As Integer,
                           feat As System.Data.DataTable, g As SlopeGroup, isBerm As Boolean)
        For Each seg As PathD In OneSideOffset(basePath, offset, sideSign, joinType)
            For Each run As CutRun In BuildCutRuns(seg, path, axisZ, sgn, drop, isCut, dropped, offset)
                If run.Pts.Count < 2 Then Continue For
                Dim col As New Point3dCollection()
                For k As Integer = 0 To run.Pts.Count - 1
                    col.Add(New Point3d(run.Pts(k).X, run.Pts(k).Y, run.Zs(k)))
                Next
                ' 只取两个端点：重采样点、转折点都不是补插对象
                For Each idx As Integer In New Integer() {0, run.Pts.Count - 1}
                    feat.Rows.Add(run.Pts(idx).X, run.Pts(idx).Y, isBerm, g.StartStation, g.EndStation, g.IsFill)
                Next
                Dim pl3 As New Polyline3d(Poly3dType.SimplePoly, col, False)
                pl3.LayerId = layerId
                pl3.ColorIndex = If(isCut, CUT_ACI, FILL_ACI)
                btr.AppendEntity(pl3)
                tr.AddNewlyCreatedDBObject(pl3, True)
                ' 边坡等级就是偏移落在放坡参数的哪一级（坡顶偏距/马道外沿偏距落在第 j 级即第 j 级），不按 Z 反算
                TagLevelLine(pl3, g, LevelAtOffset(isCut, offset), isBerm)
            Next
        Next
    End Sub




    ''' <summary>方向相对 T1、沿扇形旋向的转角（0~2π）。</summary>
    Private Shared Function FanAngle(dx As Double, dy As Double,
                                     nx As Double, ny As Double, sweep As Double) As Double
        Dim a As Double = Math.Atan2(nx * dy - ny * dx, nx * dx + ny * dy)
        If sweep < 0.0 Then a = -a
        If a < 0.0 Then a += Math.PI * 2.0
        Return a
    End Function

    ''' <summary>凸点圆弧过渡该组射线编号重排：按相对 T1 的旋转角升序，T1=0、T2=最大。</summary>
    Private Shared Sub RenumberFanRays(dt As List(Of SlopeRay), f As ConvexFan)
        Dim grp As New List(Of SlopeRay)()
        For Each r As SlopeRay In dt
            If r.StationKind <> SK_CONVEX OrElse Math.Abs(r.Station - f.Station) > 1.0E-6 Then Continue For
            If r.Kind <> RK_ANGLE AndAlso r.Kind <> RK_MITER_START AndAlso r.Kind <> RK_MITER_END Then Continue For
            grp.Add(r)
        Next
        grp.Sort(Function(a, b) FanAngle(a.DirX, a.DirY, f.Nx, f.Ny, f.Sweep).
                              CompareTo(FanAngle(b.DirX, b.DirY, f.Nx, f.Ny, f.Sweep)))
        For i As Integer = 0 To grp.Count - 1 : grp(i).RayNo = i : Next
    End Sub

    ''' <summary>桩号是否落在设计纵线折点（凸点/凹点）上。</summary>
    Private Shared Function IsTurnStation(verts As List(Of Point3d), sta As Double) As Boolean
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            acc += PlanDist(verts(i), verts(i + 1))
            If i < verts.Count - 2 AndAlso Math.Abs(acc - sta) <= 1.0E-6 Then Return True
        Next
        Return False
    End Function

    ''' <summary>折点竖直截断平面：过折点、垂直 XY 平面、平面内含该折点的棱线射线（凹点 AJ / 凸点 TJ）。</summary>
    Private Structure ChinePlane
        Public Vx As Double, Vy As Double, BisX As Double, BisY As Double
        ''' <summary>折点桩号、折点设计高程。</summary>
        Public Station As Double, Z As Double
        ''' <summary>棱线临时放坡的水平拉长系数 1/cos(β−φ)。</summary>
        Public Stretch As Double
        ''' <summary>凹点两侧临界射线 AD1（后段侧）/AD2（前段侧）所在桩号；未求出为 NaN。</summary>
        Public Ad1Sta As Double, Ad2Sta As Double
    End Structure

    ''' <summary>凹点截断平面裁剪：轮廓线与各凹点平面求交（交点须落在棱线 AJ 正方向、且在 toeLimit 之内），
    ''' 取最近交点，删掉该交点至轮廓终点的部分；truncated 带回是否真的被截断。</summary>
    Private Function CutByChinePlanes(pts As List(Of Point3d), planes As List(Of ChinePlane),
                                      ByRef truncated As Boolean,
                                      Optional toeLimit As Double = Double.MaxValue) As List(Of Point3d)
        truncated = False
        If planes.Count = 0 OrElse pts.Count < 2 Then Return pts
        Dim ux As Double = 0.0, uy As Double = 0.0
        If Not ProfileDir(pts, ux, uy) Then Return pts
        Dim limit As Double = Double.MaxValue
        For Each p As ChinePlane In planes
            Dim den As Double = ux * p.BisY - uy * p.BisX
            If Math.Abs(den) < 1.0E-6 Then Continue For
            Dim t As Double = ((p.Vx - pts(0).X) * p.BisY - (p.Vy - pts(0).Y) * p.BisX) / den
            If t <= Eps Then Continue For
            ' 交点落在第 1 终点之外：该平面不影响本轮廓的坡口，不算相交
            If t >= toeLimit - Eps Then Continue For
            Dim px As Double = pts(0).X + ux * t, py As Double = pts(0).Y + uy * t
            If (px - p.Vx) * p.BisX + (py - p.Vy) * p.BisY < -Eps Then Continue For
            If t < limit Then limit = t
        Next
        If limit = Double.MaxValue Then Return pts
        ' 交点落在轮廓终点之后 = 该轮廓与平面其实不相交，不得置 truncated（否则会被误判「无坡口点」而不落图）
        Dim total As Double = PlanDist(pts(pts.Count - 1), pts(0))
        If limit >= total - Eps Then Return pts
        truncated = True
        Return CutAtOffset(pts, ux, uy, limit)
    End Function

    ''' <summary>
    ''' 填挖分界截断平面：本段起、止桩号处各一张竖直平面（过该桩号点、法向为该处设计纵线切向），
    ''' 轮廓线越过哪张就先在哪截断。
    ''' </summary>
    Private Function CutByBoundary(pts As List(Of Point3d), g As SlopeGroup,
                                   verts As List(Of Point3d), nodeZ As Double()) As List(Of Point3d)
        Dim ux As Double = 0.0, uy As Double = 0.0
        If Not ProfileDir(pts, ux, uy) Then Return pts
        Dim limit As Double = Double.MaxValue
        For Each bSta As Double In New Double() {g.StartStation, g.EndStation}
            Dim vx As Double, vy As Double
            PointAtStation(verts, bSta, vx, vy)
            Dim tx As Double, ty As Double
            LineDirAtStation(verts, bSta, tx, ty)
            Dim den As Double = ux * tx + uy * ty
            If Math.Abs(den) < 1.0E-6 Then Continue For
            Dim t0 As Double = ((vx - pts(0).X) * tx + (vy - pts(0).Y) * ty) / den
            If t0 > Eps AndAlso t0 < limit Then limit = t0
        Next
        If limit = Double.MaxValue Then Return pts
        Return CutAtOffset(pts, ux, uy, limit)
    End Function

    ''' <summary>
    ''' 按地面删上下：挖方保留轮廓线在地面以下（z&lt;地面）的碎段，填方保留在地面以上（z&gt;地面）的碎段。
    ''' 采样只用来发现穿越（数模是三角网，一段直线可能反复进出地面），落点只收轮廓自身的转折节点
    ''' （马道内缘/外缘、坡顶/坡脚、坡口）与穿越点，采样点不写进轮廓——否则一个坡面上会挂上一串共线点，
    ''' 成面按节点序号配对时三角数也跟着翻倍。末尾再做一次共线抽稀，保证节点最少。
    ''' </summary>
    Private Function SplitByGround(pts As List(Of Point3d), isCut As Boolean) As List(Of List(Of Point3d))
        Dim side As Integer = If(isCut, -1, 1)          ' 保留条件：side*(z-地面) > 0
        Dim out As New List(Of List(Of Point3d))()
        Dim cur As New List(Of Point3d)()
        Dim prevP As Point3d = pts(0)
        Dim prevKeep As Boolean = InKeep(prevP, side)
        If prevKeep Then cur.Add(prevP)
        For i As Integer = 1 To pts.Count - 1
            Dim a As Point3d = pts(i - 1), b As Point3d = pts(i)
            Dim steps As Integer = Math.Max(1, CInt(Math.Ceiling(PlanDist(a, b) / RayStep)))
            For k As Integer = 1 To steps
                Dim p As Point3d = Lerp3d(a, b, CDbl(k) / steps)
                Dim keep As Boolean = InKeep(p, side)
                If keep <> prevKeep Then
                    Dim cp As Point3d = CrossOnGround(prevP, p, side)
                    If prevKeep Then
                        cur.Add(cp) : FlushPiece(cur, out)
                    Else
                        cur.Add(cp)
                    End If
                End If
                ' 只有段末的采样点才是轮廓真节点（转折点），中间采样点仅用于探查，不入轮廓
                If k = steps AndAlso keep Then cur.Add(b)
                prevP = p : prevKeep = keep
            Next
        Next
        FlushPiece(cur, out)
        Dim res As New List(Of List(Of Point3d))()
        For Each piece As List(Of Point3d) In out
            Dim s As List(Of Point3d) = SimplifyProfile(piece, PROFILE_SIMPLIFY_TOL)
            If s.Count >= 2 Then res.Add(s)
        Next
        Return res
    End Function

    ''' <summary>轮廓共线抽稀容差（m）：中间节点离相邻两点连线的偏差在此以内就删掉（只留真转折点）。</summary>
    Private Const PROFILE_SIMPLIFY_TOL As Double = 0.001

    ''' <summary>
    ''' 轮廓共线抽稀：先删与前一保留点重合的点，再删落在前后两点连线上的中间节点（偏差≤tol），
    ''' 首末点一律保留（末端延伸点是截断/交地判断的基准，不能丢）。
    ''' </summary>
    Private Shared Function SimplifyProfile(pts As List(Of Point3d), tol As Double) As List(Of Point3d)
        If pts Is Nothing OrElse pts.Count < 2 Then Return pts
        Dim uniq As New List(Of Point3d)() From {pts(0)}
        For i As Integer = 1 To pts.Count - 1
            Dim last As Point3d = uniq(uniq.Count - 1)
            If PlanDist(last, pts(i)) <= tol AndAlso Math.Abs(last.Z - pts(i).Z) <= tol Then Continue For
            uniq.Add(pts(i))
        Next
        If uniq.Count < 3 Then Return uniq
        Dim keep As New List(Of Point3d)() From {uniq(0)}
        For i As Integer = 1 To uniq.Count - 2
            If DistToLine3d(uniq(i), keep(keep.Count - 1), uniq(i + 1)) > tol Then keep.Add(uniq(i))
        Next
        keep.Add(uniq(uniq.Count - 1))
        Return keep
    End Function

    ''' <summary>点到空间直线（两点确定）的距离。</summary>
    Private Shared Function DistToLine3d(p As Point3d, a As Point3d, b As Point3d) As Double
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = p.X - a.X, vy As Double = p.Y - a.Y, vz As Double = p.Z - a.Z
        Dim cx As Double = uy * vz - uz * vy
        Dim cy As Double = uz * vx - ux * vz
        Dim cz As Double = ux * vy - uy * vx
        Dim ul As Double = Math.Sqrt(ux * ux + uy * uy + uz * uz)
        If ul <= Eps Then Return Math.Sqrt(vx * vx + vy * vy + vz * vz)
        Return Math.Sqrt(cx * cx + cy * cy + cz * cz) / ul
    End Function

    ''' <summary>该点是否属于保留侧：挖方地面以下、填方地面以上；无数模时不保留。</summary>
    Private Function InKeep(p As Point3d, side As Integer) As Boolean
        Dim g As Double = GroundZAt(p.X, p.Y)
        If Double.IsNaN(g) Then Return False
        Return side * (p.Z - g) > 0.0
    End Function

    ''' <summary>两端分属不同侧时二分求交（z 取数模，查不到取设计插值）。</summary>
    Private Function CrossOnGround(a As Point3d, b As Point3d, side As Integer) As Point3d
        Dim lo As Double = 0.0, hi As Double = 1.0
        For it As Integer = 0 To 15
            Dim mid As Double = (lo + hi) * 0.5
            If InKeep(Lerp3d(a, b, mid), side) = InKeep(a, side) Then lo = mid Else hi = mid
        Next
        Dim t As Double = (lo + hi) * 0.5
        Dim q As Point3d = Lerp3d(a, b, t)
        Dim g As Double = GroundZAt(q.X, q.Y)
        Return New Point3d(q.X, q.Y, If(Double.IsNaN(g), q.Z, g))
    End Function

    ''' <summary>凑够两点的碎段才收进结果，并清空当前段。</summary>
    Private Shared Sub FlushPiece(ByRef cur As List(Of Point3d), out As List(Of List(Of Point3d)))
        If cur.Count >= 2 Then out.Add(cur)
        cur = New List(Of Point3d)()
    End Sub

    ''' <summary>桩号处设计纵线的单位切向（所在线段方向）。</summary>
    Private Shared Sub LineDirAtStation(verts As List(Of Point3d), sta As Double,
                                        ByRef tx As Double, ByRef ty As Double)
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= Eps Then Continue For
            If sta <= acc + len + Eps Then
                tx = (b.X - a.X) / len : ty = (b.Y - a.Y) / len
                Return
            End If
            acc += len
        Next
        Dim a2 As Point3d = verts(verts.Count - 2), b2 As Point3d = verts(verts.Count - 1)
        Dim l2 As Double = Math.Sqrt((b2.X - a2.X) ^ 2 + (b2.Y - a2.Y) ^ 2)
        If l2 <= Eps Then
            tx = 1.0 : ty = 0.0
        Else
            tx = (b2.X - a2.X) / l2 : ty = (b2.Y - a2.Y) / l2
        End If
    End Sub

    ''' <summary>设计纵线平面总长。</summary>
    Private Shared Function PathLength(verts As List(Of Point3d)) As Double
        Dim total As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            total += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
        Next
        Return total
    End Function

    ''' <summary>数模高程；界外或无数模返回 NaN。</summary>
    Private Function GroundZAt(x As Double, y As Double) As Double
        If _model Is Nothing Then Return Double.NaN
        Dim g As Double? = _model.ElevateAtD(x, y, True)
        Return If(g.HasValue, g.Value, Double.NaN)
    End Function

    Private Shared Function PlanDist(a As Point3d, b As Point3d) As Double
        Return Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
    End Function

    Private Shared Function Lerp3d(a As Point3d, b As Point3d, t As Double) As Point3d
        Return New Point3d(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t)
    End Function

    Private Shared Function ToPoints(pts As List(Of Point3d)) As Point3dCollection
        Dim col As New Point3dCollection()
        For Each p As Point3d In pts : col.Add(p) : Next
        Return col
    End Function

End Class
