Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports Clipper2Lib

''' <summary>
''' 命令 wfpplantrim3d：挖填截断法放坡（不计算坡口线）。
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

    ''' <summary>截断法放坡的公共准备结果（wfpplantrim3d / wfpplantrim3dtoe 共用）。</summary>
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

        ' 1. 设计纵线（三维多段线或二维多段线）
        Dim lineId As ObjectId
        If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return False
        Dim verts As List(Of Point3d) = Command_HwSlope.AxisVertices(db, lineId)
        If verts.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
            Return False
        End If
        For i As Integer = 0 To verts.Count - 1
            Dim p As Point3d = verts(i)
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
        ' 二维多段线的几何 Z 只有 Elevation（常为 0），设计高程在 XData 里。
        ' 后续建面/求交统一吃 ctx.Verts 的 Z，这里必须把 XData 高程回填到顶点，
        ' 否则设计面会建在 Z=0，和地形完全不相交，坡口线为 0 条。
        For i As Integer = 0 To ctx.Verts.Count - 1
            Dim q As Point3d = ctx.Verts(i)
            ctx.Verts(i) = New Point3d(q.X, q.Y, nodeZ(i))
        Next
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
        ' 4. 参数（放坡方向现在也在参数界面里，命令栏不再询问）
        Dim designNodes As New List(Of DesignNode)()
        For i As Integer = 0 To ctx.Verts.Count - 1
            designNodes.Add(New DesignNode(ctx.Verts(i).X, ctx.Verts(i).Y, ctx.NodeZ(i)))
        Next
        Dim par As SlopeParams = Nothing
        Using f As New Form_SlopeParams(db, designNodes, lineId)
            Dim dr As System.Windows.Forms.DialogResult = f.ShowDialog()
            If dr <> System.Windows.Forms.DialogResult.OK OrElse f.ResultParams Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "已取消，未进行偏移。")
                Return False
            End If
            par = f.ResultParams
        End Using
        ctx.Par = par
        _par = par
        _sideLeft = par.CutSideLeft
        ' 零点落在设计纵线平面转折点上时按零点保留，不再作为冲突禁止。
        ' 零点左右的填挖性质不同，各自独立成段即可。
        ' 若零点正好在凸点/凹点上且前后两段性质相同，说明两段是分别设计的同性质边坡，
        ' 不能简单合并成内部转角；保留保护提示，避免坡口线相互干扰。
        Dim sameZero As Double = FirstZeroOnTurnSameNature(ctx.Verts, zeros, ctx.NodeZ)
        If Not Double.IsNaN(sameZero) Then
            System.Windows.Forms.MessageBox.Show(
                "填挖零点落在设计纵线的平面转折点（凸点或凹点）上，且前后两段边坡性质相同，桩号 " &
                StationHelper.FormatStation(CDec(sameZero)) & "。" & vbCrLf & vbCrLf &
                "两段边坡分别设计，不能按内部凸点/凹点合并，否则坡口线可能相互干扰。" &
                "请调整设计纵线或设计高程，或把其中一段的边界错开。",
                "挖填截断法放坡 - 同性质零点与转折点冲突",
                System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning)
            Return False
        End If
        ctx.Groups = BuildSlopeGroups(ctx.Verts, ctx.NodeZ, zeros)
        _groups = ctx.Groups
        ctx.SideSign = If(par.CutSideLeft, 1, -1)
        ctx.JoinType = If(par.ConvexMiter, JoinType.Miter, JoinType.Round)
        Return True
    End Function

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
                Dim ent As Entity = AddPlanPolyline(tr, btr, layerId, run.Pts, If(isCut, CUT_ACI, FILL_ACI), run.Zs.ToArray(), 0.0)
                ' 与 ⑥ 放坡同一条属性口径：BSSEC 只认带「对象类型=边坡线/马道线」的线，缺这条线剖不出设计坡面
                If TypeOf ent Is Polyline3d Then TagLevelLine(CType(ent, Polyline3d), Nothing, level, kind = "Berme")
                AddPlanNodes(kind, level, Not isCut, lineNo, run.Pts, run.Zs.ToArray(), run.Sta.ToArray(), groupNo, ord)
                AddPlanLine(groupNo, If(kind = "Berme", "马道", "边坡"), level, ord, Not isCut,
                            lineNo, run.Pts, run.Zs.ToArray(), run.Sta.ToArray())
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
        ' corner 标记该密点是不是偏移线的原节点（转折点），成线时只留转折点与端头
        Dim dens As New List(Of Point2d)()
        Dim corner As New List(Of Boolean)()
        For i As Integer = 0 To seg.Count - 2
            Dim a As PointD = seg(i), b As PointD = seg(i + 1)
            Dim n As Integer = Math.Max(1, CInt(Math.Ceiling(Math.Sqrt((b.x - a.x) ^ 2 + (b.y - a.y) ^ 2) / CUT_STEP)))
            For k As Integer = 0 To n - 1
                Dim t As Double = k / CDbl(n)
                dens.Add(New Point2d(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t))
                corner.Add(k = 0)
            Next
        Next
        dens.Add(New Point2d(seg(seg.Count - 1).x, seg(seg.Count - 1).y))
        corner.Add(True)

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
                ' 只留端头与转折点：中间密点在同一直线段上，Z 也随位置线性，删掉不改几何
                If corner(k) OrElse k = k0 OrElse k = k1 Then AddRunPoint(run, dens(k), zs(k), path)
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
        AddRunPoint(run, q, AxisZAt(path, axisZ, q.X, q.Y) + sgn * drop, path)
    End Sub

    ''' <summary>追加一个线节点；与上一点贴得太近（&lt; CUT_EDGE_TOL）就跳过，避免截断点与相邻密点叠成零长段。</summary>
    Private Shared Sub AddRunPoint(run As CutRun, p As Point2d, z As Double, path As PathD)
        If run.Pts.Count > 0 Then
            Dim q As Point2d = run.Pts(run.Pts.Count - 1)
            If Math.Sqrt((p.X - q.X) ^ 2 + (p.Y - q.Y) ^ 2) < CUT_EDGE_TOL Then Return
        End If
        run.Pts.Add(p) : run.Zs.Add(z) : run.Sta.Add(PathLenAt(path, p.X, p.Y))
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

    ''' <summary>相邻轮廓桩号差超过这个值就不连面（射线正常间距 0.5 m）。</summary>
    Private Const TRIMRAY3D_GAP As Double = 2.0
    ''' <summary>轮廓方向与某段纵线法向的夹角上限（度）：不超过就算「平行于该段法向」，归入该段坡面组。</summary>
    Private Const TRIMRAY3D_PAR_ANGLE As Double = 0.5
    ''' <summary>轮廓直线到折点的距离上限（m）：不超过就算「过该折点」，归入该折点的棱线/扇形组。</summary>
    Private Const TRIMRAY3D_ON_VERTEX As Double = 0.02
    ''' <summary>相邻轮廓配对守卫：射线方向夹角上限（度）。超过说明中间隔着折点，不连。</summary>
    Private Const TRIMRAY3D_PAIR_ANGLE As Double = 60.0
    ''' <summary>相邻轮廓配对守卫：两条轮廓起点间距上限（m）。</summary>
    Private Const TRIMRAY3D_PAIR_START As Double = 3.0
    ''' <summary>相邻轮廓配对守卫：两条轮廓起点偏距差上限（m）。超过说明有一条被截掉了头几级，不连。</summary>
    Private Const TRIMRAY3D_PAIR_OFF As Double = 2.0
    ''' <summary>两条轮廓末端偏距差超过这个值（m）就不做扇形收口，只铺共同覆盖的那一段。</summary>
    Private Const TRIMRAY3D_TAIL_MAX As Double = 8.0
    ''' <summary>三角平面面积（两倍）下限，低于判退化直接丢弃。</summary>
    Private Const TRIMRAY3D_MIN_AREA As Double = 1.0E-6

    ''' <summary>图上三维线的类型：按线身上 XData 的程序名认（老图没有属性时退回图层）。</summary>
    Friend Const KIND_CONTOUR As String = "轮廓"
    Friend Const KIND_TOE As String = "坡口线"
    Friend Const KIND_BERM As String = "马道线"
    Friend Const KIND_SLOPE As String = "边坡线"
    Friend Const KIND_AXIS As String = "设计纵线"

    ''' <summary>一条射线轮廓：三维多段线的原始节点，0 号点在设计纵线上，末点即坡口点；桩号、方向角用来排序。</summary>
    Friend Class TrimRay3dLine
        Public Pts As List(Of Point3d)
        Public IsFill As Boolean
        Public Sta As Double
        Public Ang As Double
        ''' <summary>线类型（KIND_CONTOUR / KIND_TOE / KIND_BERM / KIND_SLOPE / KIND_AXIS）。</summary>
        Public Kind As String = ""
        ''' <summary>轮廓水平方向（由内向外，单位向量）。</summary>
        Public DirX As Double = 1.0, DirY As Double = 0.0
        ''' <summary>所属坡面段（设计纵线段序号）；-1 表示折点上的棱线/扇形射线。</summary>
        Public Seg As Integer = -1
        ''' <summary>所属折点序号（Seg = -1 时有效）。</summary>
        Public Vertex As Integer = -1
        ''' <summary>段内位置：轮廓直线在该段直线（含延长线）上的垂足沿该段方向的距离（m），虚拟射线会超出段长。</summary>
        Public Pos As Double = 0.0
        ''' <summary>折点组内的排序角：轮廓方向相对前段外法向的有符号转角（弧度）。</summary>
        Public FanAng As Double = 0.0
        ''' <summary>所属边坡段编号（按挖/填分段，1 起算；0=尚未分配）。三维预览据此单坡显示。</summary>
        Public GroupNo As Integer = 0
    End Class

    ''' <summary>一对相邻轮廓拉链用的横向坐标基准：某段纵线所在直线（按有向垂距）或折点（按到折点的平面距离）。</summary>
    Private Class SweepRef
        Public Ox As Double, Oy As Double
        Public Nx As Double, Ny As Double
        Public Radial As Boolean
    End Class

    ''' <summary>三维预览的输入：轮廓 + 设计纵线 + 特征线（马道线/边坡线/坡口线）。</summary>
    Friend Class TrimRay3dInput
        Public Contours As New List(Of TrimRay3dLine)()
        Public Axis As New List(Of Point3d)()
        ''' <summary>特征线：马道线、边坡线、坡口线本身，作为设计面的约束边（不是结构线装饰）。</summary>
        Public Feats As New List(Of TrimRay3dLine)()
        ''' <summary>带节点设计高程的设计纵线（一层一条，Z 已按 XData 赋好）——剖切时作坡面起点高程用。</summary>
        Public AxisZ As New List(Of List(Of Point3d))()
        ''' <summary>坡口线本身（交地点连线）：指定桩号出断面时用来定剖线要伸到多远的交地点。</summary>
        Public ToeLines As New List(Of List(Of Point3d))()
    End Class

    ''' <summary>
    ''' wfpplantrim3d / hwsec 共用：读图上 ⑥ 放坡 画的三维线成设计边坡面。
    ''' 曲面的唯一数据源仍是轮廓线，但成面走的是 wfqty 算量那条链：
    ''' 轮廓 → 断面链（BuildQtySecs）→ 设计三角（CollectDesignTris：按节点序号配四边 + 尾部扇形补丁）。
    ''' 三维看到的三角与算量积分的三角是同一批，不再有两套成面算法各说各话。
    ''' 马道线、边坡线、坡口线只作为结构线显示，不参与构面。
    ''' </summary>
    Friend Function BuildTrimRay3dData() As Preview3DData
        Dim d As New Preview3DData()
        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(d)
        If inp.Contours.Count < 2 Then
            d.BuildLog = "轮廓少于 2 条，无法成面"
            Return d
        End If
        Dim hasAxis As Boolean = inp.Axis.Count >= 2
        Dim axisPath As PathD = If(hasAxis, PathOfVerts(inp.Axis), Nothing)
        SortContoursByStation(inp)
        inp.Contours = MergeSameStation(inp.Contours, axisPath)

        ' 与 wfqty 同一批断面链、同一批三角：断面分段写回轮廓的 GroupNo，结构线与探针剖面按它归属
        Dim secs As New List(Of SlopeSection)()
        Dim groups As New List(Of SlopeGroup)()
        BuildQtySecs(inp.Contours, TinModelManager.Current, secs, groups)
        _groups = groups
        For Each g As SlopeGroup In groups
            d.Groups.Add(New Preview3DGroup() With {.No = g.No, .TypeNo = g.TypeNo, .Name = g.Name,
                                                   .IsFill = g.IsFill,
                                                   .StartStation = g.StartStation, .EndStation = g.EndStation})
        Next
        Dim tris As List(Of DesignTri) = CollectDesignTris(secs)
        For Each t As DesignTri In tris
            AddTrimTri(d, t.A, t.B, t.C, groups(t.GroupNo - 1).IsFill, t.GroupNo, t.Level, t.IsBerm)
        Next

        SplitLineByGroups(d, axisPath)
        BoundTrimRay3d(d, inp)
        AddTrimProfiles(d, inp)
        d.SectionCount = secs.Count
        d.BuildLog = "轮廓 " & inp.Contours.Count & " 条，断面 " & secs.Count & " 个，分段 " & groups.Count &
                     " 段（单坡/全部可切换），设计三角 " & tris.Count & " 个（与 wfqty 算量同源）"
        ' 级数不一致 = 斜角/凹角处虚拟射线轮廓被截断平面切了头，两条链坡级对不上（成面按偏距对齐，不再错级）
        If _chainMismatch > 0 Then
            d.BuildLog &= "；链级数不一致 " & _chainMismatch & " 对（" & _chainMismatchLog.TrimEnd("；"c) & "）"
        End If
        Return d
    End Function

    ''' <summary>
    ''' 按给定顺序把相邻轮廓拉链成面（现仅 wftrimray 坡口线设计面在用；⑦ 三维显示改走 wfqty 的断面链）：
    ''' 虚拟射线前面补上棱线段、每对轮廓用同一个横向坐标基准、守卫不过就整对断开并记下原因。
    ''' 轮廓须已按扫掠顺序排好（射线 dt 自带桩号 + 射线编号顺序）。
    ''' </summary>
    Private Shared Sub SweepContours(d As Preview3DData, contours As List(Of TrimRay3dLine),
                                     axis As List(Of Point3d),
                                     ByRef triCnt As Integer, ByRef gapCnt As Integer, ByRef badCnt As Integer,
                                     reasons As List(Of String))
        triCnt = 0 : gapCnt = 0 : badCnt = 0
        Dim hasAxis As Boolean = axis IsNot Nothing AndAlso axis.Count >= 2
        Dim sweepPts As List(Of List(Of Point3d)) = BuildSweepPts(contours, axis)
        Dim side As Integer = If(hasAxis, SlopeSide(contours, axis), 1)
        Dim fanCnt As Integer() = VertexFanCount(contours, If(hasAxis, axis.Count, 0))

        For i As Integer = 0 To contours.Count - 2
            Dim a As TrimRay3dLine = contours(i), b As TrimRay3dLine = contours(i + 1)
            Dim why As String = ""
            Dim r As SweepRef = If(hasAxis, RefOf(a, b, axis, side, fanCnt), Nothing)
            If hasAxis AndAlso r Is Nothing Then why = "隔着折点却没有棱线轮廓"
            If why = "" Then
                Dim oa As List(Of Double) = OffsOf(sweepPts(i), r), ob As List(Of Double) = OffsOf(sweepPts(i + 1), r)
                If PairOk(a, b, sweepPts(i), sweepPts(i + 1), oa, ob, why) Then
                    triCnt += AddTrimSweep(d, sweepPts(i), sweepPts(i + 1), a.IsFill, a.GroupNo, oa, ob, badCnt)
                    Continue For
                End If
            End If
            gapCnt += 1
            If reasons IsNot Nothing AndAlso reasons.Count < 8 Then
                reasons.Add("桩 " & a.Sta.ToString("F1") & "→" & b.Sta.ToString("F1") & "：" & why)
            End If
        Next
    End Sub

    ''' <summary>
    ''' 相邻两条轮廓能不能连成面：同挖填、方向夹角不过大、起点不远、起点偏距差不大；
    ''' 同段（或共线两段）再要求桩号不断。跨折点的配对不查桩号——棱线两侧的轮廓桩号不在同一把尺子上。
    ''' 任一条不满足就整对断开（宁可留空也不拉斜三角），原因写回 why 供命令栏回显。
    ''' </summary>
    Private Shared Function PairOk(a As TrimRay3dLine, b As TrimRay3dLine,
                                   pa As List(Of Point3d), pb As List(Of Point3d),
                                   oa As List(Of Double), ob As List(Of Double),
                                   ByRef why As String) As Boolean
        why = ""
        If pa.Count < 2 OrElse pb.Count < 2 Then why = "点数不足" : Return False
        If a.IsFill <> b.IsFill Then why = "挖填不同" : Return False
        If a.Seg >= 0 AndAlso b.Seg >= 0 AndAlso Math.Abs(b.Sta - a.Sta) > TRIMRAY3D_GAP Then
            why = "桩号断开" : Return False
        End If
        If a.DirX * b.DirX + a.DirY * b.DirY < Math.Cos(TRIMRAY3D_PAIR_ANGLE * Math.PI / 180.0) Then
            why = "方向夹角过大" : Return False
        End If
        If PlanDist(pa(0), pb(0)) > TRIMRAY3D_PAIR_START Then why = "起点相距过远" : Return False
        If Math.Abs(oa(0) - ob(0)) > TRIMRAY3D_PAIR_OFF Then why = "起点偏距差过大" : Return False
        Return True
    End Function

    ''' <summary>
    ''' 这一对轮廓的横向坐标基准：同段两条用该段直线（坡面层级 = 到该段直线的垂距，虚拟射线垂足落在延长线上也准）；
    ''' 折点组内部（圆角扇形射线）用折点（锥面层级 = 到折点的平面距离）；
    ''' 坡面段与折点棱线配对用该段直线（棱线节点按拉长系数正好落在该段坡面的层级上；圆角扇形仍用折点）；
    ''' 跨段且两段不共线（中间隔着折点却没有棱线轮廓）不配对，返回 Nothing。
    ''' </summary>
    Private Shared Function RefOf(a As TrimRay3dLine, b As TrimRay3dLine, axis As List(Of Point3d),
                                  side As Integer, fanCnt As Integer()) As SweepRef
        If a.Seg >= 0 AndAlso b.Seg >= 0 Then
            If a.Seg <> b.Seg Then
                If Math.Abs(a.Seg - b.Seg) <> 1 Then Return Nothing
                If Not SameDir(axis(a.Seg), axis(a.Seg + 1), axis(b.Seg), axis(b.Seg + 1)) Then Return Nothing
            End If
            Return LineRef(a.Seg, axis, side)
        End If
        If a.Seg < 0 AndAlso b.Seg < 0 Then
            If a.Vertex <> b.Vertex Then Return Nothing
            Return New SweepRef() With {.Ox = axis(a.Vertex).X, .Oy = axis(a.Vertex).Y, .Radial = True}
        End If
        Dim segC As TrimRay3dLine = If(a.Seg >= 0, a, b)
        Dim vtx As Integer = If(a.Seg >= 0, b.Vertex, a.Vertex)
        If vtx < 0 OrElse vtx >= fanCnt.Length Then Return Nothing
        If fanCnt(vtx) >= 2 Then
            Return New SweepRef() With {.Ox = axis(vtx).X, .Oy = axis(vtx).Y, .Radial = True}
        End If
        Return LineRef(segC.Seg, axis, side)
    End Function

    ''' <summary>某段纵线所在直线作横向坐标基准：垂距方向取该段的放坡侧外法向。</summary>
    Private Shared Function LineRef(seg As Integer, axis As List(Of Point3d), side As Integer) As SweepRef
        Dim ux As Double = axis(seg + 1).X - axis(seg).X, uy As Double = axis(seg + 1).Y - axis(seg).Y
        Dim ul As Double = Math.Sqrt(ux * ux + uy * uy)
        If ul <= Eps Then Return Nothing
        Return New SweepRef() With {.Ox = axis(seg).X, .Oy = axis(seg).Y,
                                   .Nx = side * (-uy / ul), .Ny = side * (ux / ul)}
    End Function

    ''' <summary>两段纵线是否共线同向（直线上的折点：两段共用一个顶点，方向相同即共线）。</summary>
    Private Shared Function SameDir(a0 As Point3d, a1 As Point3d, b0 As Point3d, b1 As Point3d) As Boolean
        Dim ax As Double = a1.X - a0.X, ay As Double = a1.Y - a0.Y
        Dim bx As Double = b1.X - b0.X, by As Double = b1.Y - b0.Y
        Dim al As Double = Math.Sqrt(ax * ax + ay * ay), bl As Double = Math.Sqrt(bx * bx + by * by)
        If al <= Eps OrElse bl <= Eps Then Return False
        If (ax * bx + ay * by) / (al * bl) <= 0.0 Then Return False
        Return Math.Abs(ax * by - ay * bx) / (al * bl) <= Math.Sin(TRIMRAY3D_PAR_ANGLE * Math.PI / 180.0)
    End Function

    ''' <summary>各折点上的棱线/扇形轮廓条数（1 条 = 斜角棱线，多条 = 圆角扇形）。</summary>
    Private Shared Function VertexFanCount(list As List(Of TrimRay3dLine), axisCount As Integer) As Integer()
        Dim cnt(Math.Max(axisCount - 1, 0)) As Integer
        For Each c As TrimRay3dLine In list
            If c.Seg < 0 AndAlso c.Vertex >= 0 AndAlso c.Vertex < cnt.Length Then cnt(c.Vertex) += 1
        Next
        Return cnt
    End Function

    ''' <summary>
    ''' 扫掠用点列：凸点斜角虚拟射线（垂足落在坡面段之外、头部被截断平面切掉的轮廓）前面补上
    ''' 棱线轮廓上「折点 → 轮廓直线与棱线交点」之间的节点。补完之后每条虚拟射线都从折点起算，
    ''' 相邻两条之间的内侧边界就是棱线本身：棱线上的坡面/马道折点不会漏，起点偏距也都归零，
    ''' 配对守卫（起点间距、起点偏距差）不必放宽。其余轮廓原样返回。
    ''' </summary>
    Private Shared Function BuildSweepPts(contours As List(Of TrimRay3dLine),
                                         axis As List(Of Point3d)) As List(Of List(Of Point3d))
        Dim res As New List(Of List(Of Point3d))()
        For Each c As TrimRay3dLine In contours
            res.Add(c.Pts)
        Next
        If axis Is Nothing OrElse axis.Count < 3 Then Return res
        Dim ridge As New Dictionary(Of Integer, TrimRay3dLine)()
        Dim cnt As New Dictionary(Of Integer, Integer)()
        For Each c As TrimRay3dLine In contours
            If c.Seg >= 0 OrElse c.Vertex < 1 OrElse c.Vertex > axis.Count - 2 Then Continue For
            cnt(c.Vertex) = If(cnt.ContainsKey(c.Vertex), cnt(c.Vertex), 0) + 1
            ridge(c.Vertex) = c
        Next
        For i As Integer = 0 To contours.Count - 1
            Dim c As TrimRay3dLine = contours(i)
            If c.Seg < 0 OrElse c.Pts.Count < 2 Then Continue For
            Dim len As Double = PlanDist(axis(c.Seg), axis(c.Seg + 1))
            Dim vtx As Integer = If(c.Pos > len + TRIMRAY3D_ON_VERTEX, c.Seg + 1,
                                    If(c.Pos < -TRIMRAY3D_ON_VERTEX, c.Seg, -1))
            If vtx < 1 OrElse vtx > axis.Count - 2 Then Continue For
            If Not cnt.ContainsKey(vtx) OrElse cnt(vtx) <> 1 Then Continue For
            Dim rd As TrimRay3dLine = ridge(vtx)
            Dim v As Point3d = axis(vtx)
            Dim rx As Double = rd.DirX, ry As Double = rd.DirY
            Dim wx As Double = c.Pts(0).X - v.X, wy As Double = c.Pts(0).Y - v.Y
            ' 轮廓直线与棱线的交点（沿棱线从折点量 tau0）：起点就落在棱线上（被截断平面切掉头部），
            ' 或已被地面 / 填挖分界切得更靠外；交点不在折点外侧的不补
            Dim den As Double = c.DirX * ry - c.DirY * rx
            If Math.Abs(den) < 1.0E-9 Then Continue For
            Dim tau0 As Double = -(wx * c.DirY - wy * c.DirX) / den
            If tau0 <= TRIMRAY3D_ON_VERTEX Then Continue For
            Dim head As New List(Of Point3d)()
            For Each q As Point3d In rd.Pts
                Dim qx As Double = q.X - v.X, qy As Double = q.Y - v.Y
                Dim tau As Double = qx * rx + qy * ry
                If tau < -TRIMRAY3D_ON_VERTEX OrElse tau > tau0 - TRIMRAY3D_ON_VERTEX Then Continue For
                If Math.Abs(qx * ry - qy * rx) > TRIMRAY3D_ON_VERTEX Then Continue For
                head.Add(q)
            Next
            If head.Count = 0 Then Continue For
            head.AddRange(c.Pts)
            res(i) = head
        Next
        Return res
    End Function

    ''' <summary>探针地形线的最少采样份数（老版口径 TERRAIN_N=72）。</summary>
    Private Const TRIM_PROBE_N As Integer = 72
    ''' <summary>探针地形线按 1 m 加密后的采样份数上限（长边坡不至于把点数拉爆）。</summary>
    Private Const TRIM_PROBE_N_MAX As Integer = 400
    ''' <summary>采样偏距去重容差(m)：小于它的两个偏距只留一个。</summary>
    Private Const TRIM_PROBE_EPS As Double = 0.01
    ''' <summary>探针地形线在非放坡侧（设计线内侧）外探的长度(m)。</summary>
    Private Const TRIM_PROBE_BACK As Double = 10.0
    ''' <summary>探针地形线在放坡侧、交地点（坡口）之外再外探的长度(m)。</summary>
    Private Const TRIM_PROBE_PAD As Double = 15.0

    ''' <summary>
    ''' 由轮廓生成桩号探针用的二维剖面（PreviewProfile）：节点链换成「偏距, 高程」，
    ''' 偏距从最靠设计纵线的那一端（Pts(0)，轮廓已规整为「由内向外」）沿射线方向量起；
    ''' 另沿同一方向查数模补一条地形线（内侧外探 TRIM_PROBE_BACK、放坡侧外探 TRIM_PROBE_PAD，
    ''' 采样偏距含坡面节点偏距、按 1 m 加密），数模范围外写 NaN（窗口自动断线）。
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
            pf.GroupNo = c.GroupNo
            pf.X = p0.X : pf.Y = p0.Y : pf.DesignZ = p0.Z
            pf.DirX = ux : pf.DirY = uy
            pf.ToeZ = tail.Z
            Dim maxO As Double = 0.0
            For Each p As Point3d In c.Pts
                Dim o As Double = (p.X - p0.X) * ux + (p.Y - p0.Y) * uy
                maxO = Math.Max(maxO, o)
                pf.Chain.Add(New Double() {o, p.Z})
            Next

            ' 地形线采样：非放坡侧（内侧）[-TRIM_PROBE_BACK, 0]，放坡侧 [0, 交地点 + TRIM_PROBE_PAD]。
            ' 偏距集合 = 均匀网格 ∪ 坡面节点偏距：坡口（交地点）的偏距必须在采样点上，
            ' 否则它落在两个采样点之间，地面线只能线性插值，插值高程与坡口高程差一截，
            ' 画出来就是「设计曲线不交地」；坡长大时按 1 m 加密，插值误差随之压小。
            ' useHint=True：同一剖面沿法向连续采样，相邻点几乎必在同一三角形，上次命中即返回。
            Dim oLo As Double = -TRIM_PROBE_BACK
            Dim oHi As Double = maxO + TRIM_PROBE_PAD
            Dim span As Double = oHi - oLo
            Dim steps As Integer = CInt(Math.Ceiling(span))
            If steps < TRIM_PROBE_N Then steps = TRIM_PROBE_N
            If steps > TRIM_PROBE_N_MAX Then steps = TRIM_PROBE_N_MAX
            Dim offs As New List(Of Double)(steps + pf.Chain.Count + 2)
            For k As Integer = 0 To steps
                offs.Add(oLo + span * k / steps)
            Next
            For Each nd As Double() In pf.Chain
                offs.Add(nd(0))
            Next
            offs.Sort()
            Dim lastO As Double = Double.NaN
            For Each o As Double In offs
                If Not Double.IsNaN(lastO) AndAlso Math.Abs(o - lastO) < TRIM_PROBE_EPS Then Continue For
                lastO = o
                Dim g As Double? = Nothing
                If model IsNot Nothing Then g = model.ElevateAtD(p0.X + ux * o, p0.Y + uy * o, True)
                pf.Terrain.Add(New Double() {o, If(g.HasValue, g.Value, Double.NaN)})
            Next
            d.Profiles.Add(pf)
        Next
    End Sub

    ''' <summary>读图上五类三维线：轮廓（本命令层优先，没有就用射线轮廓层）、纵线、马道线、边坡线、坡口线。
    ''' strict = True 时只认「属性程序名 HW地形剖切 + 对象类型为五类线之一」的线，不再按图层或旧程序名兜底
    ''' （三维剖切 hwsec 用这个口径）。</summary>
    Friend Function ReadTrimRay3dLines(d As Preview3DData, Optional strict As Boolean = False,
                                      Optional includeContours As Boolean = True) As TrimRay3dInput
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
                Dim kind As String = If(strict, CutKindOf(ent), LineKindOf(ent))
                If kind = "" Then Continue For
                If Not includeContours AndAlso kind = KIND_CONTOUR Then Continue For
                Dim pts As New List(Of Point3d)()
                Dim zOk As Boolean = True
                Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
                If p3 IsNot Nothing Then
                    For Each vid As ObjectId In p3
                        pts.Add(CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
                    Next
                Else
                    ' 严格口径只剖三维多段线；轻量多段线只可能是老图的设计纵线或平面落图线，一律不读
                    If strict Then Continue For
                    If kind <> KIND_AXIS Then Continue For
                    Dim lw As Polyline = TryCast(ent, Polyline)
                    If lw Is Nothing Then Continue For
                    Dim nz As Double() = Nothing, zErr As String = ""
                    Dim hasZ As Boolean = Command_HwSlope.TryReadNodeZ(doc.Database, id, lw.NumberOfVertices, nz, zErr)
                    zOk = hasZ
                    For i As Integer = 0 To lw.NumberOfVertices - 1
                        Dim q As Point3d = lw.GetPoint3dAt(i)
                        pts.Add(New Point3d(q.X, q.Y, If(hasZ, nz(i), q.Z)))
                    Next
                End If
                If pts.Count < 2 Then Continue For
                Dim isFill As Boolean = (ent.ColorIndex = FILL_ACI)
                Select Case kind
                    Case KIND_CONTOUR
                        ' 老命令 wftrimray2 画的轮廓没有属性，按图层分到备用组（严格口径下不存在这一类）
                        Dim ln As New TrimRay3dLine() With {.Pts = pts, .IsFill = isFill, .Kind = kind}
                        If Not strict AndAlso Not HasXData(ent, CUT_XDATA_APP) AndAlso ent.Layer = TRIMRAY2_LAYER Then
                            alt.Add(ln)
                        Else
                            cur.Add(ln)
                        End If
                    Case KIND_BERM, KIND_SLOPE
                        AddTrimSegs(d, pts, Preview3DLine.KIND_BREAK)
                        res.Feats.Add(New TrimRay3dLine() With {.Pts = pts, .IsFill = isFill, .Kind = kind})
                    Case KIND_TOE
                        AddTrimSegs(d, pts, If(isFill, Preview3DLine.KIND_FILL, Preview3DLine.KIND_CUT))
                        res.Feats.Add(New TrimRay3dLine() With {.Pts = pts, .IsFill = isFill, .Kind = kind})
                        res.ToeLines.Add(pts)
                    Case KIND_AXIS
                        ' 纵线只用来定坡面段和排序（平面几何），读不到节点高程就不画进预览，免得在 Z=0 处拖走视野
                        axes.Add(pts)
                        If zOk Then
                            AddTrimSegs(d, pts, Preview3DLine.KIND_DESIGN)
                            res.AxisZ.Add(pts)
                        End If
                End Select
            Next
            tr.Commit()
        End Using
        res.Contours = If(cur.Count > 0, cur, alt)
        res.Axis = MergeAxis(axes)
        Return res
    End Function

    ''' <summary>
    ''' 线的类型：按统一程序名 HW_terrain 的第一个字段「对象类型」认；
    ''' 没有属性时退回按图层认；都不是返回空串。
    ''' </summary>
    Friend Shared Function LineKindOf(ent As Entity) As String
        Dim kind As String = CutKindOf(ent)
        If kind <> "" Then Return kind
        Select Case ent.Layer
            Case TRIMRAY3_LAYER, TRIMRAY2_LAYER
                Return KIND_CONTOUR
            Case TRIMRAY_TOE_LAYER
                Return KIND_TOE
            Case BERM_LINE_LAYER
                Return KIND_BERM
            Case SLOPE_LINE_LAYER
                Return KIND_SLOPE
            Case Command_HwSlope.LAYER_DESIGN
                Return KIND_AXIS
        End Select
        Return ""
    End Function

    ''' <summary>读统一程序名 CUT_XDATA_APP 的第一个字段「对象类型」，转成 KIND_*；没有或不是四类线返回空串。</summary>
    Friend Shared Function CutKindOf(ent As Entity) As String
        Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, CUT_XDATA_APP)
        If vals Is Nothing OrElse vals.Count = 0 Then Return ""
        If vals(0).TypeCode <> DxfCode.ExtendedDataAsciiString Then Return ""
        Return KindOfTypeName(CStr(vals(0).Value))
    End Function

    ''' <summary>对象类型文本（轮廓线 / 坡口线 / 马道线 / 边坡线 / 设计纵线）→ 线类型常量。</summary>
    Friend Shared Function KindOfTypeName(typeName As String) As String
        Select Case typeName
            Case OT_CONTOUR
                Return KIND_CONTOUR
            Case OT_TOE
                Return KIND_TOE
            Case OT_BERM
                Return KIND_BERM
            Case OT_SLOPE
                Return KIND_SLOPE
            Case OT_AXIS
                Return KIND_AXIS
        End Select
        Return ""
    End Function

    ''' <summary>线类型常量 → 对象类型文本（写 XData、打印属性用）。</summary>
    Friend Shared Function TypeNameOf(kind As String) As String
        Select Case kind
            Case KIND_CONTOUR
                Return OT_CONTOUR
            Case KIND_TOE
                Return OT_TOE
            Case KIND_BERM
                Return OT_BERM
            Case KIND_SLOPE
                Return OT_SLOPE
            Case KIND_AXIS
                Return OT_AXIS
        End Select
        Return ""
    End Function

    ''' <summary>对象上是否有该程序名的 XData。</summary>
    Private Shared Function HasXData(ent As Entity, appName As String) As Boolean
        Dim rb As ResultBuffer = XDataHelper.Read(ent, appName)
        If rb Is Nothing Then Return False
        rb.Dispose()
        Return True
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
    ''' 轮廓按「所属坡面段 + 段内位置」排序，折点上的棱线/扇形射线插在前后两段之间、按转角排序。
    ''' 平行于某段法向的轮廓（法向射线、T1/T2、凸点斜角虚拟射线）归入该段坡面组，位置取轮廓直线在
    ''' 该段直线（含延长线）上的垂足位置：虚拟射线被截断平面切掉头部后垂足仍在凸点外侧，
    ''' 按「轮廓直线与纵线折线的交点桩号」排会把前组虚拟射线甩到后段、后组塞进前段，
    ''' 相邻配对横跨整个转角，棱线附近就会拉出斜面。方向不平行于任何段法向、又过某个折点的轮廓
    ''' （凸点棱线 TJ、凹点棱线 AJ、圆角扇形射线）归入该折点组，按相对前段外法向的转角排序。
    ''' 每条轮廓先规整为「由内向外」。没有纵线时保持读入顺序。
    ''' </summary>
    Friend Shared Sub SortContoursByStation(inp As TrimRay3dInput)
        If inp.Axis.Count < 2 Then
            For i As Integer = 0 To inp.Contours.Count - 1
                Dim c As TrimRay3dLine = inp.Contours(i)
                c.Sta = i
                If c.Pts.Count < 2 Then Continue For
                Dim a As Point3d = c.Pts(0), b As Point3d = c.Pts(c.Pts.Count - 1)
                Dim l As Double = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y))
                If l < 1.0E-6 Then Continue For
                c.DirX = (b.X - a.X) / l : c.DirY = (b.Y - a.Y) / l
                c.Ang = Math.Atan2(c.DirY, c.DirX)
            Next
            Return
        End If
        Dim axis As List(Of Point3d) = inp.Axis
        Dim path As PathD = PathOfVerts(axis)
        Dim sta0(axis.Count - 1) As Double
        For k As Integer = 1 To axis.Count - 1
            sta0(k) = sta0(k - 1) + PlanDist(axis(k - 1), axis(k))
        Next
        For Each c As TrimRay3dLine In inp.Contours
            LocateContour(c, axis, path, sta0)
        Next
        Dim side As Integer = SlopeSide(inp.Contours, axis)
        For Each c As TrimRay3dLine In inp.Contours
            If c.Seg >= 0 Then Continue For
            Dim j As Integer = c.Vertex - 1
            If j < 0 OrElse j > axis.Count - 2 Then Continue For
            Dim ux As Double = axis(j + 1).X - axis(j).X, uy As Double = axis(j + 1).Y - axis(j).Y
            Dim ul As Double = Math.Sqrt(ux * ux + uy * uy)
            If ul <= Eps Then Continue For
            ' 前段外法向 = 放坡侧 × 左法向；棱线/扇形按相对它的转角排（凸点从 T1 转向 T2）
            Dim nx As Double = side * (-uy / ul), ny As Double = side * (ux / ul)
            c.FanAng = Math.Atan2(nx * c.DirY - ny * c.DirX, nx * c.DirX + ny * c.DirY)
        Next
        inp.Contours.Sort(AddressOf CompareRay)
    End Sub

    ''' <summary>给一条轮廓定归属：规整为「由内向外」、算方向，再按起点与方向定坡面段或折点。</summary>
    Private Shared Sub LocateContour(c As TrimRay3dLine, axis As List(Of Point3d), path As PathD, sta0 As Double())
        If c.Pts.Count < 2 Then Return
        Dim a As Point3d = c.Pts(0), b As Point3d = c.Pts(c.Pts.Count - 1)
        Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
        Dim l As Double = Math.Sqrt(dx * dx + dy * dy)
        If l < 1.0E-6 Then Return
        dx /= l : dy /= l
        ' 朝向：平行于某段法向的按「到该段直线的垂距」判，其余（棱线/扇形）按到纵线折线的偏距判
        Dim cr As Double = 0.0
        Dim seg As Integer = ParallelSeg(axis, dx, dy, cr)
        Dim par As Boolean = seg >= 0 AndAlso cr <= Math.Sin(TRIMRAY3D_PAR_ANGLE * Math.PI / 180.0)
        If par Then
            If SegLineDist(axis, seg, b.X, b.Y) < SegLineDist(axis, seg, a.X, a.Y) Then
                c.Pts.Reverse() : dx = -dx : dy = -dy : a = b
            End If
        ElseIf OffOf(path, b) < OffOf(path, a) Then
            c.Pts.Reverse() : dx = -dx : dy = -dy : a = b
        End If
        c.DirX = dx : c.DirY = dy
        c.Ang = Math.Atan2(dy, dx)
        ClassifyRay(c, a.X, a.Y, dx, dy, axis, sta0)
    End Sub

    ''' <summary>
    ''' 按起点与单位方向定归属：方向平行某段法向（≤0.5°）→ 该段坡面组，Seg=段序号、Pos=直线在该段直线
    ''' （含延长线）上的垂足位置（虚拟射线会超出段长）；方向不平行任何段法向、又过某个折点（≤2 cm）→
    ''' 折点组，Seg=-1、Vertex=折点序号；都不满足退回最平行的段。sta0 是各折点的累计桩号。
    ''' </summary>
    Private Shared Sub ClassifyRay(c As TrimRay3dLine, x As Double, y As Double, dx As Double, dy As Double,
                                   axis As List(Of Point3d), sta0 As Double())
        Dim l As Double = Math.Sqrt(dx * dx + dy * dy)
        If l < 1.0E-6 Then Return
        dx /= l : dy /= l
        Dim cr As Double = 0.0
        Dim seg As Integer = ParallelSeg(axis, dx, dy, cr)
        If Not (seg >= 0 AndAlso cr <= Math.Sin(TRIMRAY3D_PAR_ANGLE * Math.PI / 180.0)) Then
            Dim vk As Integer = -1, bestD As Double = Double.MaxValue
            For k As Integer = 1 To axis.Count - 2
                Dim dd As Double = Math.Abs((axis(k).X - x) * dy - (axis(k).Y - y) * dx)
                If dd < bestD Then bestD = dd : vk = k
            Next
            If vk >= 0 AndAlso bestD <= TRIMRAY3D_ON_VERTEX Then
                c.Seg = -1 : c.Vertex = vk : c.Sta = sta0(vk)
                Return
            End If
            If seg < 0 Then Return
        End If
        Dim sx As Double = axis(seg + 1).X - axis(seg).X, sy As Double = axis(seg + 1).Y - axis(seg).Y
        Dim sl As Double = Math.Sqrt(sx * sx + sy * sy)
        If sl <= Eps Then Return
        c.Seg = seg : c.Vertex = -1
        c.Pos = ((x - axis(seg).X) * sx + (y - axis(seg).Y) * sy) / sl
        c.Sta = sta0(seg) + c.Pos
    End Sub

    ''' <summary>法向与给定方向最平行的纵线段（返回段序号；cr = 方向与该段法向夹角的正弦，
    ''' 即方向与该段方向的点积绝对值——法向射线与该段垂直，点积为 0）。</summary>
    Private Shared Function ParallelSeg(axis As List(Of Point3d), dx As Double, dy As Double,
                                       ByRef cr As Double) As Integer
        Dim seg As Integer = -1
        cr = Double.MaxValue
        For j As Integer = 0 To axis.Count - 2
            Dim ux As Double = axis(j + 1).X - axis(j).X, uy As Double = axis(j + 1).Y - axis(j).Y
            Dim ul As Double = Math.Sqrt(ux * ux + uy * uy)
            If ul <= Eps Then Continue For
            Dim v As Double = Math.Abs(ux * dx + uy * dy) / ul
            If v < cr Then cr = v : seg = j
        Next
        Return seg
    End Function

    ''' <summary>点到某段纵线所在直线的垂距（绝对值）。</summary>
    Private Shared Function SegLineDist(axis As List(Of Point3d), seg As Integer, x As Double, y As Double) As Double
        Dim sx As Double = axis(seg + 1).X - axis(seg).X, sy As Double = axis(seg + 1).Y - axis(seg).Y
        Dim sl As Double = Math.Sqrt(sx * sx + sy * sy)
        If sl <= Eps Then Return 0.0
        Return Math.Abs((x - axis(seg).X) * sy - (y - axis(seg).Y) * sx) / sl
    End Function

    ''' <summary>放坡侧符号：轮廓方向在纵线前进方向左侧为 +1、右侧为 -1。整条纵线同一侧，按多数轮廓定。</summary>
    Private Shared Function SlopeSide(list As List(Of TrimRay3dLine), axis As List(Of Point3d)) As Integer
        Dim vote As Integer = 0
        For Each c As TrimRay3dLine In list
            Dim j As Integer = If(c.Seg >= 0, c.Seg, c.Vertex - 1)
            If j < 0 OrElse j > axis.Count - 2 Then Continue For
            Dim ux As Double = axis(j + 1).X - axis(j).X, uy As Double = axis(j + 1).Y - axis(j).Y
            vote += If(ux * c.DirY - uy * c.DirX > 0.0, 1, -1)
        Next
        Return If(vote >= 0, 1, -1)
    End Function

    ''' <summary>先按归属排（坡面段序号；折点组夹在前后两段之间），再按段内位置 / 折点组转角排。</summary>
    Private Shared Function CompareRay(x As TrimRay3dLine, y As TrimRay3dLine) As Integer
        Dim gx As Double = If(x.Seg >= 0, x.Seg, x.Vertex - 0.5)
        Dim gy As Double = If(y.Seg >= 0, y.Seg, y.Vertex - 0.5)
        Dim c As Integer = gx.CompareTo(gy)
        If c <> 0 Then Return c
        If x.Seg >= 0 Then Return x.Pos.CompareTo(y.Pos)
        Return x.FanAng.CompareTo(y.FanAng)
    End Function

    ''' <summary>点到设计纵线的偏距（绝对值）。</summary>
    Private Shared Function OffOf(path As PathD, p As Point3d) As Double
        Dim sD As Double = 0, dx As Double = 0, dy As Double = 0
        If Double.IsNaN(ProjectOnPath(p.X, p.Y, path, sD, dx, dy)) Then Return 0.0
        Return Math.Abs(sD)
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
                                                       .DirX = left(0).DirX, .DirY = left(0).DirY,
                                                       .Seg = left(0).Seg, .Vertex = left(0).Vertex,
                                                       .Pos = left(0).Pos, .FanAng = left(0).FanAng,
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
    ''' 两条相邻轮廓按配对基准量出的横向坐标拉链成带 —— 设计面是轮廓沿桩号方向的扫掠面，
    ''' 横向坐标就是这条扫掠面的层级：沿任意一条轮廓单调增，且两条轮廓的横向坐标是从同一个基准
    ''' （坡面段用该段直线、折点扇形用折点）量起的，所以被截断平面 / 地面从任意位置切掉前几级之后，
    ''' 层级仍然可比 —— 这正是凸点斜角模式那批虚拟射线的情况（轮廓起点不在设计点，级号从头数会整体错位一格）。
    ''' 配对规则：横向坐标相同（且高程也对得上）→ 铺一个四边形（拆两三角，先查平面是否自交/翻折）；
    ''' 否则推进坐标小的那一侧；坐标相同但高程对不上（缺级）→ 按高程推进，用三角收口。
    ''' 末端坐标差过大时不做扇形收口（只铺两条轮廓共同覆盖的那一段），避免拉出大斜三角。
    ''' </summary>
    Private Shared Function AddTrimSweep(d As Preview3DData, a As List(Of Point3d), b As List(Of Point3d),
                                         isFill As Boolean, groupNo As Integer, oa As List(Of Double), ob As List(Of Double),
                                         ByRef badCnt As Integer) As Integer
        If ChainLen(a) <= Eps OrElse ChainLen(b) <= Eps Then Return 0
        Const OFF_TOL As Double = 0.02, Z_TOL As Double = 0.1
        Dim allowTail As Boolean = Math.Abs(oa(oa.Count - 1) - ob(ob.Count - 1)) <= TRIMRAY3D_TAIL_MAX
        Dim i As Integer = 0, j As Integer = 0, n As Integer = 0
        While i < a.Count - 1 OrElse j < b.Count - 1
            If i >= a.Count - 1 Then
                If Not allowTail Then Exit While
                If TryTrimTri(d, b(j), b(j + 1), a(i), isFill, groupNo, badCnt) Then n += 1
                j += 1
            ElseIf j >= b.Count - 1 Then
                If Not allowTail Then Exit While
                If TryTrimTri(d, a(i), a(i + 1), b(j), isFill, groupNo, badCnt) Then n += 1
                i += 1
            Else
                Dim doff As Double = oa(i + 1) - ob(j + 1)
                Dim dz As Double = a(i + 1).Z - b(j + 1).Z
                If Math.Abs(doff) <= OFF_TOL AndAlso Math.Abs(dz) <= Z_TOL Then
                    If IsPlanQuadSimple(a(i), a(i + 1), b(j + 1), b(j)) Then
                        If TryTrimTri(d, a(i), a(i + 1), b(j + 1), isFill, groupNo, badCnt) Then n += 1
                        If TryTrimTri(d, a(i), b(j + 1), b(j), isFill, groupNo, badCnt) Then n += 1
                    Else
                        badCnt += 1
                    End If
                    i += 1 : j += 1
                    Continue While
                End If
                Dim leadA As Boolean
                If Math.Abs(doff) > OFF_TOL Then
                    leadA = doff < 0.0                ' 偏距小者在前（马道靠内、坡面靠内的先走）
                Else
                    leadA = dz < 0.0                  ' 偏距重合但高程不同：缺级，按高程推进
                End If
                If leadA Then
                    If TryTrimTri(d, a(i), a(i + 1), b(j), isFill, groupNo, badCnt) Then n += 1
                    i += 1
                Else
                    If TryTrimTri(d, b(j), b(j + 1), a(i), isFill, groupNo, badCnt) Then n += 1
                    j += 1
                End If
            End If
        End While
        Return n
    End Function

    ''' <summary>
    ''' 写一个三角面：平面退化（两倍面积过小）的直接丢弃，不进预览数据。两顶点重合属于共用棱线点的
    ''' 正常收口（补了棱线段的虚拟射线与棱线轮廓配对时会出现），不计入丢弃数；其余退化三角才计数。
    ''' </summary>
    Private Shared Function TryTrimTri(d As Preview3DData, p0 As Point3d, p1 As Point3d, p2 As Point3d,
                                       isFill As Boolean, groupNo As Integer, ByRef badCnt As Integer) As Boolean
        Dim a2 As Double = (p1.X - p0.X) * (p2.Y - p0.Y) - (p1.Y - p0.Y) * (p2.X - p0.X)
        If Math.Abs(a2) < TRIMRAY3D_MIN_AREA Then
            If PlanDist(p0, p1) > TRIMRAY3D_ON_VERTEX AndAlso PlanDist(p1, p2) > TRIMRAY3D_ON_VERTEX AndAlso
               PlanDist(p2, p0) > TRIMRAY3D_ON_VERTEX Then badCnt += 1
            Return False
        End If
        AddTrimTri(d, p0, p1, p2, isFill, groupNo)
        Return True
    End Function

    ''' <summary>
    ''' 各节点的横向坐标（m）：直线基准取到该直线的有向垂距，折点基准取到折点的平面距离，
    ''' 没有基准（无纵线）时退回沿轮廓累计长度。配对的两条轮廓必须用同一个基准才可比。
    ''' </summary>
    Private Shared Function OffsOf(pts As List(Of Point3d), r As SweepRef) As List(Of Double)
        Dim res As New List(Of Double)()
        Dim acc As Double = 0.0
        For t As Integer = 0 To pts.Count - 1
            If r Is Nothing Then
                If t > 0 Then acc += PlanDist(pts(t - 1), pts(t))
                res.Add(acc)
            ElseIf r.Radial Then
                res.Add(PlanDist(pts(t), New Point3d(r.Ox, r.Oy, 0.0)))
            Else
                res.Add((pts(t).X - r.Ox) * r.Nx + (pts(t).Y - r.Oy) * r.Ny)
            End If
        Next
        Return res
    End Function

    ''' <summary>追加一个预览三角面（挖/填决定颜色，段号决定单坡显示归属，级别/马道供 3D 面定色与面积统计）。</summary>
    Private Shared Sub AddTrimTri(d As Preview3DData, a As Point3d, b As Point3d, c As Point3d,
                                  isFill As Boolean, groupNo As Integer,
                                  Optional level As Integer = 0, Optional isBerm As Boolean = False)
        d.Tris.Add(New Preview3DTri() With {
            .X0 = a.X, .Y0 = a.Y, .Z0 = a.Z,
            .X1 = b.X, .Y1 = b.Y, .Z1 = b.Z,
            .X2 = c.X, .Y2 = c.Y, .Z2 = c.Z,
            .IsFill = isFill, .GroupNo = groupNo, .Level = level, .IsBerm = isBerm})
    End Sub

    ''' <summary>追加一个预览三角面（断面节点版：直吃 wfqty 算量的设计三角，保证两处曲面同一批）。</summary>
    Private Shared Sub AddTrimTri(d As Preview3DData, a As SecNode, b As SecNode, c As SecNode,
                                  isFill As Boolean, groupNo As Integer,
                                  Optional level As Integer = 0, Optional isBerm As Boolean = False)
        AddTrimTri(d, New Point3d(a.X, a.Y, a.Z), New Point3d(b.X, b.Y, b.Z), New Point3d(c.X, c.Y, c.Z),
                   isFill, groupNo, level, isBerm)
    End Sub

    ''' <summary>一条三维线按段写成预览结构线（段号由 SplitLineByGroups 按桩号回填）。</summary>
    Private Shared Sub AddTrimSegs(d As Preview3DData, pts As List(Of Point3d), kind As Short)
        For i As Integer = 0 To pts.Count - 2
            Dim ln As New Preview3DLine()
            ln.X0 = pts(i).X : ln.Y0 = pts(i).Y : ln.Z0 = pts(i).Z
            ln.X1 = pts(i + 1).X : ln.Y1 = pts(i + 1).Y : ln.Z1 = pts(i + 1).Z
            ln.Kind = kind : ln.GroupNo = 0
            d.Lines.Add(ln)
        Next
    End Sub

    ''' <summary>桩号落在哪个边坡段（落在段界外就归最近的一段）。</summary>
    Private Shared Function GroupNoAt(groups As List(Of Preview3DGroup), sta As Double) As Integer
        Dim best As Integer = 0, bestGap As Double = Double.MaxValue
        For Each g As Preview3DGroup In groups
            If sta >= g.StartStation AndAlso sta <= g.EndStation Then Return g.No
            Dim gap As Double = Math.Min(Math.Abs(sta - g.StartStation), Math.Abs(sta - g.EndStation))
            If gap < bestGap Then bestGap = gap : best = g.No
        Next
        Return best
    End Function

    ''' <summary>
    ''' 结构线按桩号分到各边坡段：跨段的长线（设计纵线、马道线、坡口线）在段界处切开，
    ''' 否则单坡显示时会把邻居那一大段一起画进来，视野被拉成一条细线。
    ''' 两节点连成的小段（坡口线、马道线）本来就是一节一节，切一刀也是原样。
    ''' </summary>
    Private Shared Sub SplitLineByGroups(d As Preview3DData, path As PathD)
        If d.Groups.Count = 0 Then Return
        If d.Groups.Count = 1 OrElse path Is Nothing Then
            For Each ln As Preview3DLine In d.Lines
                ln.GroupNo = d.Groups(0).No
            Next
            Return
        End If
        Dim src As New List(Of Preview3DLine)(d.Lines)
        d.Lines.Clear()
        For Each ln As Preview3DLine In src
            Dim s0 As Double = PathLenAt(path, ln.X0, ln.Y0)
            Dim s1 As Double = PathLenAt(path, ln.X1, ln.Y1)
            Dim span As Double = s1 - s0
            ' 段界在线上对应的参数位置（相邻两段共用一条界，重复的只留一个）
            Dim ts As New List(Of Double)() From {0.0}
            If Math.Abs(span) > 1.0E-6 Then
                Dim cuts As New List(Of Double)()
                For Each g As Preview3DGroup In d.Groups
                    For Each b As Double In New Double() {g.StartStation, g.EndStation}
                        cuts.Add((b - s0) / span)
                    Next
                Next
                cuts.Sort()
                For Each t As Double In cuts
                    If t > ts(ts.Count - 1) + 1.0E-6 AndAlso t < 1.0 - 1.0E-6 Then ts.Add(t)
                Next
            End If
            ts.Add(1.0)
            For i As Integer = 0 To ts.Count - 2
                Dim t0 As Double = ts(i), t1 As Double = ts(i + 1)
                Dim part As New Preview3DLine() With {.Kind = ln.Kind}
                part.X0 = ln.X0 + (ln.X1 - ln.X0) * t0 : part.Y0 = ln.Y0 + (ln.Y1 - ln.Y0) * t0
                part.Z0 = ln.Z0 + (ln.Z1 - ln.Z0) * t0
                part.X1 = ln.X0 + (ln.X1 - ln.X0) * t1 : part.Y1 = ln.Y0 + (ln.Y1 - ln.Y0) * t1
                part.Z1 = ln.Z0 + (ln.Z1 - ln.Z0) * t1
                part.GroupNo = GroupNoAt(d.Groups, s0 + span * (t0 + t1) * 0.5)
                d.Lines.Add(part)
            Next
        Next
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
        ' 挖方坡面投影范围内把地形三角镂空，避免原地形把挖方坡面挡住。
        HollowTerrainUnderCut(d)
    End Sub

    ''' <summary>预览时按挖方设计面投影裁剪地形：落在挖方坡面 XY 投影内的地形三角不显示。</summary>
    Private Shared Sub HollowTerrainUnderCut(d As Preview3DData)
        If d Is Nothing OrElse d.TerrainTris.Count = 0 OrElse d.Tris.Count = 0 Then Return
        Dim cut As New List(Of Preview3DTri)()
        For Each t As Preview3DTri In d.Tris
            If Not t.IsFill Then cut.Add(t)
        Next
        If cut.Count = 0 Then Return
        Dim idx As CutHoleIndex = BuildCutHoleIndex(cut)
        If idx Is Nothing Then Return
        Dim keep As New List(Of Preview3DTri)(d.TerrainTris.Count)
        For Each tt As Preview3DTri In d.TerrainTris
            AppendHollowTerrain(tt, idx, keep, 0)
        Next
        d.TerrainTris.Clear()
        d.TerrainTris.AddRange(keep)
    End Sub

    ''' <summary>
    ''' 地形三角只在与挖方投影相交时细分，细分到小三角后按形心是否在挖方投影内决定去留，
    ''' 避免大三角只要有一个点落进挖方范围就被整块删掉，形成巨大镂空。
    ''' </summary>
    Private Shared Sub AppendHollowTerrain(tt As Preview3DTri, idx As CutHoleIndex,
                                            keep As List(Of Preview3DTri), depth As Integer)
        Dim rel As Integer = TerrainCutRelation(tt, idx)
        If rel = 0 Then
            keep.Add(tt)
            Return
        End If
        If rel = 2 Then Return
        Dim e01 As Double = Math.Sqrt((tt.X1 - tt.X0) ^ 2 + (tt.Y1 - tt.Y0) ^ 2)
        Dim e12 As Double = Math.Sqrt((tt.X2 - tt.X1) ^ 2 + (tt.Y2 - tt.Y1) ^ 2)
        Dim e20 As Double = Math.Sqrt((tt.X0 - tt.X2) ^ 2 + (tt.Y0 - tt.Y2) ^ 2)
        Dim maxEdge As Double = Math.Max(e01, Math.Max(e12, e20))
        If depth < 4 AndAlso maxEdge > 5.0 Then
            Dim m01x As Double = (tt.X0 + tt.X1) / 2, m01y As Double = (tt.Y0 + tt.Y1) / 2
            Dim m12x As Double = (tt.X1 + tt.X2) / 2, m12y As Double = (tt.Y1 + tt.Y2) / 2
            Dim m20x As Double = (tt.X2 + tt.X0) / 2, m20y As Double = (tt.Y2 + tt.Y0) / 2
            Dim m01z As Double = (tt.Z0 + tt.Z1) / 2, m12z As Double = (tt.Z1 + tt.Z2) / 2, m20z As Double = (tt.Z2 + tt.Z0) / 2
            AppendHollowTerrain(New Preview3DTri() With {.X0 = tt.X0, .Y0 = tt.Y0, .Z0 = tt.Z0, .X1 = m01x, .Y1 = m01y, .Z1 = m01z, .X2 = m20x, .Y2 = m20y, .Z2 = m20z}, idx, keep, depth + 1)
            AppendHollowTerrain(New Preview3DTri() With {.X0 = m01x, .Y0 = m01y, .Z0 = m01z, .X1 = tt.X1, .Y1 = tt.Y1, .Z1 = tt.Z1, .X2 = m12x, .Y2 = m12y, .Z2 = m12z}, idx, keep, depth + 1)
            AppendHollowTerrain(New Preview3DTri() With {.X0 = m20x, .Y0 = m20y, .Z0 = m20z, .X1 = m12x, .Y1 = m12y, .Z1 = m12z, .X2 = tt.X2, .Y2 = tt.Y2, .Z2 = tt.Z2}, idx, keep, depth + 1)
            AppendHollowTerrain(New Preview3DTri() With {.X0 = m01x, .Y0 = m01y, .Z0 = m01z, .X1 = m12x, .Y1 = m12y, .Z1 = m12z, .X2 = m20x, .Y2 = m20y, .Z2 = m20z}, idx, keep, depth + 1)
            Return
        End If
        Dim cx As Double = (tt.X0 + tt.X1 + tt.X2) / 3.0
        Dim cy As Double = (tt.Y0 + tt.Y1 + tt.Y2) / 3.0
        If Not PointInCutUnion(cx, cy, idx) Then keep.Add(tt)
    End Sub

    ''' <summary>0=完全在挖方投影外，2=三个顶点都在挖方投影内，1=部分相交。</summary>
    Private Shared Function TerrainCutRelation(tt As Preview3DTri, idx As CutHoleIndex) As Integer
        Dim in0 As Boolean = PointInCutUnion(tt.X0, tt.Y0, idx)
        Dim in1 As Boolean = PointInCutUnion(tt.X1, tt.Y1, idx)
        Dim in2 As Boolean = PointInCutUnion(tt.X2, tt.Y2, idx)
        If in0 AndAlso in1 AndAlso in2 Then Return 2
        If in0 OrElse in1 OrElse in2 Then Return 1
        Dim tminx As Double = Math.Min(tt.X0, Math.Min(tt.X1, tt.X2)), tmaxx As Double = Math.Max(tt.X0, Math.Max(tt.X1, tt.X2))
        Dim tminy As Double = Math.Min(tt.Y0, Math.Min(tt.Y1, tt.Y2)), tmaxy As Double = Math.Max(tt.Y0, Math.Max(tt.Y1, tt.Y2))
        If idx Is Nothing OrElse idx.Tris.Count = 0 Then Return 0
        If tmaxx < idx.MinX OrElse tminx > idx.MaxX OrElse tmaxy < idx.MinY OrElse tminy > idx.MaxY Then Return 0
        Dim ix0 As Integer = CInt(Math.Floor((tminx - idx.MinX) / idx.Cell))
        Dim ix1 As Integer = CInt(Math.Floor((tmaxx - idx.MinX) / idx.Cell))
        Dim iy0 As Integer = CInt(Math.Floor((tminy - idx.MinY) / idx.Cell))
        Dim iy1 As Integer = CInt(Math.Floor((tmaxy - idx.MinY) / idx.Cell))
        For ix As Integer = ix0 To ix1
            For iy As Integer = iy0 To iy1
                Dim lst As List(Of Integer) = Nothing
                If Not idx.Cells.TryGetValue(CutCellKey(ix, iy), lst) OrElse lst Is Nothing Then Continue For
                For Each ci As Integer In lst
                    Dim c As Preview3DTri = idx.Tris(ci)
                    Dim cb As Double() = idx.Boxes(ci)
                    If cb(2) < tminx OrElse cb(0) > tmaxx OrElse cb(3) < tminy OrElse cb(1) > tmaxy Then Continue For
                    If PtInTri2(c.X0, c.Y0, tt) OrElse PtInTri2(c.X1, c.Y1, tt) OrElse PtInTri2(c.X2, c.Y2, tt) OrElse
                       PtInTri2((c.X0 + c.X1 + c.X2) / 3.0, (c.Y0 + c.Y1 + c.Y2) / 3.0, tt) Then Return 1
                Next
            Next
        Next
        Return 0
    End Function

    Private Shared Function PointInCutUnion(x As Double, y As Double, idx As CutHoleIndex) As Boolean
        If idx Is Nothing OrElse idx.Tris.Count = 0 Then Return False
        If x < idx.MinX OrElse x > idx.MaxX OrElse y < idx.MinY OrElse y > idx.MaxY Then Return False
        Dim ix As Integer = CInt(Math.Floor((x - idx.MinX) / idx.Cell))
        Dim iy As Integer = CInt(Math.Floor((y - idx.MinY) / idx.Cell))
        Dim lst As List(Of Integer) = Nothing
        If Not idx.Cells.TryGetValue(CutCellKey(ix, iy), lst) OrElse lst Is Nothing Then Return False
        For Each ci As Integer In lst
            Dim cb As Double() = idx.Boxes(ci)
            If x < cb(0) OrElse x > cb(2) OrElse y < cb(1) OrElse y > cb(3) Then Continue For
            If PtInTri2(x, y, idx.Tris(ci)) Then Return True
        Next
        Return False
    End Function

    ''' <summary>预览挖方投影三角的均匀网格索引，避免打开三维预览时挖方三角×地形三角全量两两比较。</summary>
    Private NotInheritable Class CutHoleIndex
        Public Tris As List(Of Preview3DTri)
        Public Boxes As List(Of Double())
        Public Cells As Dictionary(Of Long, List(Of Integer))
        Public MinX As Double, MinY As Double, MaxX As Double, MaxY As Double
        Public Cell As Double
    End Class

    Private Shared Function BuildCutHoleIndex(cut As List(Of Preview3DTri)) As CutHoleIndex
        If cut Is Nothing OrElse cut.Count = 0 Then Return Nothing
        Dim idx As New CutHoleIndex() With {.Tris = cut, .Boxes = New List(Of Double())(cut.Count), .Cells = New Dictionary(Of Long, List(Of Integer))()}
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
        For Each t As Preview3DTri In cut
            Dim b As Double() = {
                Math.Min(t.X0, Math.Min(t.X1, t.X2)), Math.Min(t.Y0, Math.Min(t.Y1, t.Y2)),
                Math.Max(t.X0, Math.Max(t.X1, t.X2)), Math.Max(t.Y0, Math.Max(t.Y1, t.Y2))}
            idx.Boxes.Add(b)
            minX = Math.Min(minX, b(0)) : minY = Math.Min(minY, b(1))
            maxX = Math.Max(maxX, b(2)) : maxY = Math.Max(maxY, b(3))
        Next
        idx.MinX = minX : idx.MinY = minY : idx.MaxX = maxX : idx.MaxY = maxY
        Dim ex As Double = Math.Max(1.0, Math.Max(maxX - minX, maxY - minY))
        idx.Cell = Math.Max(0.5, ex / Math.Max(1.0, Math.Sqrt(cut.Count)))
        For ci As Integer = 0 To cut.Count - 1
            Dim b As Double() = idx.Boxes(ci)
            Dim ix0 As Integer = CInt(Math.Floor((b(0) - minX) / idx.Cell))
            Dim ix1 As Integer = CInt(Math.Floor((b(2) - minX) / idx.Cell))
            Dim iy0 As Integer = CInt(Math.Floor((b(1) - minY) / idx.Cell))
            Dim iy1 As Integer = CInt(Math.Floor((b(3) - minY) / idx.Cell))
            For ix As Integer = ix0 To ix1
                For iy As Integer = iy0 To iy1
                    Dim key As Long = CutCellKey(ix, iy)
                    Dim lst As List(Of Integer) = Nothing
                    If Not idx.Cells.TryGetValue(key, lst) Then
                        lst = New List(Of Integer)()
                        idx.Cells.Add(key, lst)
                    End If
                    lst.Add(ci)
                Next
            Next
        Next
        Return idx
    End Function

    Private Shared Function CutCellKey(ix As Integer, iy As Integer) As Long
        Return CLng(ix) * 1000000L + CLng(iy)
    End Function

    Private Shared Function PtInTri2(x As Double, y As Double, t As Preview3DTri) As Boolean
        Dim ax As Double = t.X0, ay As Double = t.Y0
        Dim bx As Double = t.X1, by As Double = t.Y1
        Dim cx As Double = t.X2, cy As Double = t.Y2
        Dim den As Double = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy)
        If Math.Abs(den) < 1.0E-12 Then Return False
        Dim w1 As Double = ((by - cy) * (x - cx) + (cx - bx) * (y - cy)) / den
        Dim w2 As Double = ((cy - ay) * (x - cx) + (ax - cx) * (y - cy)) / den
        Dim w3 As Double = 1.0 - w1 - w2
        Return w1 >= -1.0E-9 AndAlso w2 >= -1.0E-9 AndAlso w3 >= -1.0E-9
    End Function

End Class
