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
    Private Const TRIMRAY_TOE_LAYER As String = "HW_放坡_坡口线"
    ''' <summary>wftrimray3（含马道/边坡补插）的轮廓图层。</summary>
    Private Const TRIMRAY3_LAYER As String = "HW_放坡_射线轮廓_补插"

    ''' <summary>放坡平面（挖填截断法）的马道线、边坡线图层。</summary>
    Private Const BERM_LINE_LAYER As String = "HW_放坡_马道线"
    Private Const SLOPE_LINE_LAYER As String = "HW_放坡_边坡线"
    ''' <summary>末级之后按末端控制规则延长的竖向高度(m)。</summary>
    Private Const TAIL_RISE As Double = 500.0
    ''' <summary>凸点斜角模式虚拟射线单侧条数上限（正常按坡口收回到截断平面即停，此为兜底）。</summary>
    Private Const TEX_RAY_COUNT As Integer = 300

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

    ''' <summary>wftrimray / wftrimray2 / wftrimray3 共同主体；withEndRays=True 时补起点终点射线并支持凸点扇形轮廓，
    ''' withBermFill=True 时增加马道和边坡轮廓补插（wftrimray3）。</summary>
    Private Sub RunTrimRayProfiles(withEndRays As Boolean, layerName As String,
                                   Optional withBermFill As Boolean = False)
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "截断法向射线法求坡脚线 " &
                        If(withBermFill, "wftrimray3", If(withEndRays, "wftrimray2", "wftrimray")))

        ' 1. 设计纵线与节点设计高程
        ed.WriteMessage(vbLf & prefix_name & "请选择设计纵线（须已设置各节点设计高程）……")
        Dim lineId As ObjectId
        If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return
        Dim pl As Polyline = ReadPolyline(db, lineId)
        If pl Is Nothing OrElse pl.NumberOfVertices < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
            Return
        End If
        Dim verts As New List(Of Point3d)()
        For i As Integer = 0 To pl.NumberOfVertices - 1
            verts.Add(pl.GetPoint3dAt(i))
        Next
        Dim nodeZ(verts.Count - 1) As Double
        Dim zErr As String = ""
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
        Dim par As SlopeParams = Nothing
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
        Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，命令退出。")
            Return
        End If
        _model = model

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
                    If r.Kind <> RK_CONVEX_TRIM Then
                        FillEndPts(r, pieces)
                        SetRayEnd(r, pieces)
                    End If
                End If
                profCnt += 1
                cntKind(r.Kind) = CInt(If(cntKind.ContainsKey(r.Kind), cntKind(r.Kind), 0)) + 1
                pieceCnt += DrawPieces(pieces, RayKindAci(r.Kind), tr, btr, layerId, segCnt)
            Next
            ' 坡口线：设计面三角上追踪 g = z设计 − z地面 的零等值线，坡口线与中间交线同源同层
            Dim toeCnt As Integer = DrawToeLine(dt, cacheFull, verts, tr, btr, toeLayerId)
            Dim toeRows As Integer = If(_toeDt Is Nothing, 0, _toeDt.Rows.Count)
            ed.WriteMessage(vbLf & prefix_name & "交线（坡口线）" & toeCnt & " 条，交点 " & toeRows &
                            " 个（dt_pkx：边坡/线号/序号/X/Y/Z）" & _toeLog & "。")
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "完成：射线 " & dt.Count & " 条（凹点棱线 " & chinePlanes.Count &
                        "、凸点棱线 " & miterPlanes.Count & If(withBermFill, "、马道/边坡补插 " & fillCnt &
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

    ''' <summary>
    ''' 射线可保留碎段：建轮廓 →（凸点虚拟）按所属凸点平面裁剪 → 填挖分界截断 →
    '''（cutPlane 给定时）按该凹点截断平面截断 → 删地面以上/以下。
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
                                  (nodeZ(i + 1) - nodeZ(i)) / lenA, pl, verts, nodeZ, td1), 1)
        End If
        tj.RayNo = nFront + 1
        Dim nBack As Integer = 0
        If lenB > Eps Then
            nBack = AssignMiterGroupRayNos(
                MiterVirtualGroup(dt, station, v, zV, nbBack,
                                  (v.X - nxt.X) / lenB, (v.Y - nxt.Y) / lenB,
                                  (nodeZ(i + 1) - nodeZ(i + 2)) / lenB, pl, verts, nodeZ, td2), nFront + 2)
        End If
        r2.RayNo = nFront + nBack + 2
        ' TJ 双终点：终点=TD1（前段侧临界坡口点）、第二终点=TD2；坡口点顺序先 TD1 后 TD2
        tj.EndPts.Clear()
        If td1.HasValue Then
            tj.Ex = td1.Value.X : tj.Ey = td1.Value.Y : tj.Ez = td1.Value.Z
            tj.EndPts.Add(New ToeHit() With {.X = td1.Value.X, .Y = td1.Value.Y, .Z = td1.Value.Z})
        End If
        If td2.HasValue Then
            tj.Ex2 = td2.Value.X : tj.Ey2 = td2.Value.Y : tj.Ez2 = td2.Value.Z
            tj.EndPts.Add(New ToeHit() With {.X = td2.Value.X, .Y = td2.Value.Y, .Z = td2.Value.Z})
        End If
    End Sub

    ''' <summary>斜角模式单侧虚拟射线组：按 0.5 m 间距循环偏移起点（设计高程按纵坡外推），
    ''' 逐条「填挖分界 + 删上下」求坡口距离；某条到截断平面的距离大于其坡口距离时（BTLSP/ATLSP），
    ''' 与上一条之间按 (平面距离 − 坡口距离) 线性插值出临界射线 BTLS/ATLS（不入射线 dt），
    ''' 其坡口点即 TD1/TD2，经 criticalToe 带回。返回本组入表射线（RayNo 未编）。</summary>
    Private Function MiterVirtualGroup(dt As List(Of SlopeRay), station As Double, v As Point3d, zV As Double,
                                       dir As Vector2d, offX As Double, offY As Double, slopeZ As Double,
                                       plane As ChinePlane, verts As List(Of Point3d), nodeZ As Double(),
                                       ByRef criticalToe As Point3d?) As List(Of SlopeRay)
        criticalToe = Nothing
        Dim group As New List(Of SlopeRay)()
        Dim base As SlopeRay = MakeMiterVirtualRay(station, v.X, v.Y, zV, dir)
        Dim prevD As Double = 0.0
        Dim prevF As Double = 0.0 - ToeDistOfRay(base, verts, nodeZ)
        For k As Integer = 1 To TEX_RAY_COUNT
            Dim d As Double = k * RayStep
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
            planes(k) = pl
            ' AJ 双终点：终点=AD1、第二终点=AD2（必位于凹点截断平面上），坡口点顺序先 AD1 后 AD2
            aj.EndPts.Clear()
            If ad1.Count > 0 Then
                aj.Ex = ad1(0).X : aj.Ey = ad1(0).Y : aj.Ez = ad1(0).Z
                aj.EndPts.Add(ad1(0))
            End If
            If ad2.Count > 0 Then
                aj.Ex2 = ad2(0).X : aj.Ey2 = ad2(0).Y : aj.Ez2 = ad2(0).Z
                aj.EndPts.Add(ad2(0))
            End If
        Next
    End Sub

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
    ''' 设计面三角：按桩号相邻的两条射线，用各自「未按地面切分」的完整轮廓按绝对偏距拉链成带。
    ''' 配对守卫与 wfpplantrim3d 同一套阈值，任一条不满足就整对断开（宁可留空也不拉斜三角）。
    ''' </summary>
    Private Function BuildDesignTris(dt As List(Of SlopeRay),
                                     cacheFull As Dictionary(Of SlopeRay, List(Of Point3d)),
                                     verts As List(Of Point3d)) As List(Of Point3d())
        Dim tris As New List(Of Point3d())()
        Dim path As PathD = PathOfVerts(verts)
        Dim seq As New List(Of Tuple(Of SlopeRay, List(Of Point3d), List(Of Double), Boolean))()
        For Each r As SlopeRay In dt
            If r.StationKind = SK_ZERO Then Continue For
            Dim pts As List(Of Point3d) = Nothing
            If Not cacheFull.TryGetValue(r, pts) Then Continue For
            If pts Is Nothing OrElse pts.Count < 2 Then Continue For
            If ChainLen(pts) <= Eps Then Continue For
            Dim g As SlopeGroup = Nothing
            Dim isCut As Boolean = False
            If RayGroup(r, g, isCut) <> "" Then Continue For
            seq.Add(Tuple.Create(r, pts, AbsOffs(pts, path), Not isCut))
        Next
        Dim bad As Integer = 0
        For k As Integer = 0 To seq.Count - 2
            Dim a = seq(k), b = seq(k + 1)
            If Not SweepPairOk(a.Item1, b.Item1, a.Item2, b.Item2, a.Item3, b.Item3, a.Item4, b.Item4) Then
                Continue For
            End If
            Dim tmp As New Preview3DData()
            AddTrimSweep(tmp, a.Item2, b.Item2, a.Item4, a.Item3, b.Item3, bad)
            For Each t As Preview3DTri In tmp.Tris
                tris.Add(New Point3d() {
                    New Point3d(t.X0, t.Y0, t.Z0),
                    New Point3d(t.X1, t.Y1, t.Z1),
                    New Point3d(t.X2, t.Y2, t.Z2)})
            Next
        Next
        Return tris
    End Function

    ''' <summary>相邻两条轮廓能不能连成面：同挖填、桩号不断、方向夹角不过大、起点不远、起点偏距差不大。</summary>
    Private Shared Function SweepPairOk(ra As SlopeRay, rb As SlopeRay,
                                        a As List(Of Point3d), b As List(Of Point3d),
                                        oa As List(Of Double), ob As List(Of Double),
                                        fillA As Boolean, fillB As Boolean) As Boolean
        If fillA <> fillB Then Return False
        If Math.Abs(rb.Station - ra.Station) > TRIMRAY3D_GAP Then Return False
        Dim da As Double() = RayDirOf(a), db As Double() = RayDirOf(b)
        If da Is Nothing OrElse db Is Nothing Then Return False
        If da(0) * db(0) + da(1) * db(1) < Math.Cos(TRIMRAY3D_PAIR_ANGLE * Math.PI / 180.0) Then Return False
        If PlanDist(a(0), b(0)) > TRIMRAY3D_PAIR_START Then Return False
        If Math.Abs(oa(0) - ob(0)) > TRIMRAY3D_PAIR_OFF Then Return False
        Return True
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

    ''' <summary>
    ''' <summary>轮廓落图：颜色按射线性质分（RayKindAci），与射线图例同一套色号。
    ''' 轮廓在 RayPieces 里已经定形，这里给几段画几段，不做任何删改；每段末点都是该射线的坡口点。
    ''' </summary>
    Private Function DrawPieces(pieces As List(Of List(Of Point3d)), aci As Short,
                                tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                ByRef segCnt As Integer) As Integer
        Dim n As Integer = 0
        For Each piece As List(Of Point3d) In pieces
            If piece.Count < 2 Then Continue For
            Dim pl3 As New Polyline3d(Poly3dType.SimplePoly, ToPoints(piece), False)
            pl3.LayerId = layerId
            pl3.ColorIndex = aci
            btr.AppendEntity(pl3)
            tr.AddNewlyCreatedDBObject(pl3, True)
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
            If HasSectionAt(dt, sta) Then stat(1) += 1 : Continue For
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
            nr.RayNo = NextRayNo(dt, sta)
            nr.HintGrp = g
            dt.Add(nr)
            cand.Add(nr)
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

    ''' <summary>该桩号上是否已有算过的断面（零点射线不算：它长度为零、不落轮廓）。</summary>
    Private Shared Function HasSectionAt(dt As List(Of SlopeRay), sta As Double) As Boolean
        For Each r As SlopeRay In dt
            If r.StationKind = SK_ZERO Then Continue For
            If Math.Abs(r.Station - sta) <= 1.0E-6 Then Return True
        Next
        Return False
    End Function

    ''' <summary>该桩号上下一根可用射线编号：同桩号已有射线时从 0 之后续排。</summary>
    Private Shared Function NextRayNo(dt As List(Of SlopeRay), sta As Double) As Integer
        Dim n As Integer = 0
        For Each r As SlopeRay In dt
            If Math.Abs(r.Station - sta) <= 1.0E-6 Then n = Math.Max(n, r.RayNo + 1)
        Next
        Return n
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
        ' 平面路径与各点设计高程（与 wfpplantrim 的 ctx 同口径）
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

    ''' <summary>一条级线（坡面或马道）：偏移 → 按数模截断 → 每个保留段落图，并把两个端点登记为补插点。</summary>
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
    ''' 按地面删上下：挖方保留轮廓线在地面以下（z&lt;地面）的碎段，填方保留在地面以上（z&gt;地面）的碎段；
    ''' 穿越点二分插值，Z 取数模。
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
                If keep Then cur.Add(p)
                prevP = p : prevKeep = keep
            Next
        Next
        FlushPiece(cur, out)
        Return out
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
