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
    Private Const PLAN_LAYER_PREFIX As String = "HW_放坡_平面_"
    Private Const PLAN_ARC_TOL As Double = 0.02      ' 圆弧折线化容差(m)
    Private Const PLAN_PRECISION As Integer = 4      ' 量化小数位(0.1mm)
    Private Const PLAN_MITER_LIMIT As Double = 2.0
    Private Const ELEV_LAYER_PREFIX As String = "HW_放坡_立面_"   ' 立面图各线的图层前缀
    Private Const PLAN_PROFILE_STEP As Double = 20.0  ' 三维窗口探针剖面的取样步长(m)
    Private Const PLAN_ARC_MIN_DEG As Double = 2.0   ' 转角弧识别：单节点转向角下限(°)
    Private Const PLAN_ARC_MAX_DEG As Double = 60.0  ' 转角弧识别：单节点转向角上限(°)
    Private Const PLAN_ARC_SUM_DEG As Double = 20.0  ' 转角弧识别：整条弧累计转向角下限(°)
    Private Const PLAN_ORD_TOE As Integer = 999      ' 节点表行序：坡口线（排在各组偏距线之后）
    Private Const PLAN_LAYER_TRIMTXT As String = "HW_放坡_平面_截断标注"   ' 截断点高程标注层
    Private Const PLAN_ZLABEL_H As Double = 0.2      ' 截断标注字高(m)
    Private Const PLAN_ZLABEL_GAP As Double = 1.4    ' 标注离截断点的距离（字高倍数）
    Private Const PLAN_ZLABEL_ACI_NEW As Integer = 5     ' 截断后新赋 Z（蓝）
    Private Const PLAN_ZLABEL_ACI_TOE As Integer = 1     ' 坡口线 Z（红）
    Private Const PLAN_ZLABEL_ACI_TIN As Integer = 3     ' 数模 Z（绿）
    Private Const PLAN_LAYER_NODEZ As String = "HW_放坡_平面_节点高程"
    Private Const PLAN_NODEZ_H As Double = 0.2      ' 节点高程字高(m)
    Private Const PLAN_NODEZ_OFF As Double = 0.5     ' 节点高程离节点的法向距离(m)
    Private Const PLAN_RAY_WIDTH As Double = 0.03    ' 平面射线线宽(m)
    Private Const PLAN_LEGEND_OFF As Double = 8.0    ' 射线图例离射线包围盒右边的距离(m)
    Private Const PLAN_RAY_ENDZ_H As Double = 0.1    ' 射线终点两行 Z 标注字高(m)
    Private Const PLAN_RAY_ENDZ_OFF As Double = 0.35 ' 射线终点 Z 标注离终点的距离(m)

    ' ===== 三维线的类型码：dt_plan_line 的身份数据用，不做图面标记 =====
    Private Const PLAN_KIND_DESIGN As Integer = 0    ' 设计纵线
    Private Const PLAN_KIND_SLOPE As Integer = 1     ' 边坡线
    Private Const PLAN_KIND_BERME As Integer = 2     ' 马道线
    Private Const PLAN_KIND_TOE As Integer = 3       ' 坡口线

    ' ===== 平面数据表（wfpplan 落图时写；诊断导出与断面归属查 dt_slope_group）=====
    Friend Shared _planNodesDt As System.Data.DataTable
    ''' <summary>dt_plan_line：一行一条落图的三维多段线（设计纵线 / 边坡线 / 马道线），节点见 dt_plan_node。</summary>
    Friend Shared _planLinesDt As System.Data.DataTable
    ''' <summary>dt_slope_group：wfpplan 阶段算出的权威边坡段表（编号/名称/挖填/起止桩号/级数）。</summary>
    Friend Shared _planGroupDt As System.Data.DataTable

    ''' <summary>dt坡口线：id / group_no / group_name / group_type / seg_no / x / y / z。wftrimray3 从射线 dt 回填，平面坡口线及下游（立面、成面、算量）只按段读这张表。</summary>
    Friend Shared _planToeDt As System.Data.DataTable
    ''' <summary>坡口线 dt 里棱线双终点的写出条数（凸点 TJ / 凹点 AJ），仅用于命令栏核对。</summary>
    Friend Shared _toeCornerLog As String
    ''' <summary>截断点 Z 与坡口线 Z 不等的明细（每条一个字符串，空表 = 全部吻合）。只记录、只标注，不中止。</summary>
    Friend Shared _badCornerZ As New List(Of String)()


    ''' <summary>
    ''' wfpplanelev：放坡立面图——图上三维线沿设计纵线投影，1:1 落图，不再询问比例：
    '''   线上每个节点 → (在设计纵线上的投影桩号, 该节点 Z)，一条三维线投影成一条「桩号—高程」曲线。
    '''   数据源只有图上的线本身（不经 BuildTrimRay3dData，立面只要线、不要成面）：
    '''   坡口线、马道线、边坡线，均是三维多段线，按实体色分挖(6)/填(4)；
    '''   设计纵线单独读——三维多段线，或 2D 多段线 + 节点设计高程（XData HW_slope）。
    '''   轮廓线不纳入：数量按射线密度（0.5 m 一条），投上去会糊成一片，看不出坡面分级。
    '''   点取点即图框左下角（GetLowerLeft 扣掉图框下边高程），图框/网格/刻度仍交给 SectionPlotter。
    ''' </summary>
    <CommandMethod("BSELV")>
    Public Sub DrawPlanElevation()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        Dim axisSegs As New List(Of List(Of Point3d))()
        Dim lines As List(Of ElevLine) = ReadElevLines(axisSegs)
        Dim axis As List(Of Point3d) = MergeAxis(axisSegs)
        If axis.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有带设计高程的设计纵线（图层 " &
                            Command_HwSlope.LAYER_DESIGN & "），请先运行 ④ 设置设计纵线设计高程。")
            Return
        End If
        If lines.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有可投影的坡口线 / 马道线 / 边坡线，未成图。")
            Return
        End If

        ' 设计纵线 → 里程表 {桩号, X, Y, Z}：桩号沿纵线累计平面长度
        Dim design As New List(Of Double())()
        Dim axisPts As New List(Of SectionPlotter.ProfilePoint)()
        Dim acc As Double = 0.0
        For i As Integer = 0 To axis.Count - 1
            If i > 0 Then acc += PlanDist(axis(i - 1), axis(i))
            Dim p As Point3d = axis(i)
            design.Add(New Double() {acc, p.X, p.Y, p.Z})
            axisPts.Add(New SectionPlotter.ProfilePoint(CDec(acc), CDec(p.Z)))
        Next

        ' 设计纵线转折点：从设计线高程竖直引到图框顶（ymax）并标注。
        Dim marks As New List(Of SectionPlotter.SectionMarker)()
        Dim terr As TerrainModel = TinModelManager.Current
        For i As Integer = 1 To axis.Count - 2
            Dim a As Point3d = axis(i - 1), b As Point3d = axis(i), c As Point3d = axis(i + 1)
            Dim u1x As Double = b.X - a.X, u1y As Double = b.Y - a.Y
            Dim u2x As Double = c.X - b.X, u2y As Double = c.Y - b.Y
            Dim l1 As Double = Math.Sqrt(u1x ^ 2 + u1y ^ 2), l2 As Double = Math.Sqrt(u2x ^ 2 + u2y ^ 2)
            If l1 < 1.0E-9 OrElse l2 < 1.0E-9 Then Continue For
            Dim crs As Double = (u1x / l1) * (u2y / l2) - (u1y / l1) * (u2x / l2)
            If Math.Abs(crs) <= 1.0E-6 Then Continue For
            Dim sta As Double = design(i)(0)
            ' 转折点竖线下端取该处设计纵线与地形的较低值（不是坡口线）。
            Dim terrZ As Double = Double.NaN
            If terr IsNot Nothing Then
                Dim gz As Double? = terr.ElevateAtD(b.X, b.Y, False)
                If gz.HasValue Then terrZ = gz.Value
            End If
            Dim baseZ As Double = If(Double.IsNaN(terrZ), b.Z, Math.Min(b.Z, terrZ))
            marks.Add(New SectionPlotter.SectionMarker() With {
                .Station = CDec(sta), .Name = "转折点",
                .UseBaseElev = True, .BaseElev = baseZ})
        Next

        ' 逐条线投影；设计纵线最后加，压在坡面线之上
        Dim curves As New List(Of SectionPlotter.ProfileCurve)()
        Dim lineCnt As Integer = 0, ptCnt As Integer = 0
        For Each ln As ElevLine In lines
            For Each ch As List(Of SectionPlotter.ProfilePoint) In ProjectToElevation(ln.Pts, design)
                curves.Add(New SectionPlotter.ProfileCurve(ch, ELEV_LAYER_PREFIX & ln.Name, ln.Aci,
                                                           LineWeight.ByLayer, SectionPlotter.SectionGroundKind))
                lineCnt += 1
                ptCnt += ch.Count
            Next
        Next
        curves.Add(New SectionPlotter.ProfileCurve(axisPts, ELEV_LAYER_PREFIX & "设计线", DESIGN_ACI,
                                                   LineWeight.ByLayer, SectionPlotter.SectionDesignKind))

        ' 落图：点取点即图框左下角；高程方向 1:1，图框下边高程由 ElevBounds 给出
        Dim bounds As Double() = SectionPlotter.ElevBounds(curves)
        Dim ox As Double, oy As Double
        If Not PromptHelper.GetLowerLeft(ed, "请点取立面图左下角位置（回车默认原坐标）: ", 0.0, bounds(2), ox, oy) Then Return

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, 0.1, 1000.0, 1000.0, "", marks)
            tr.Commit()
        End Using
        ed.WriteMessage(vbLf & prefix_name & "立面图完成：投影 " & lineCnt & " 条三维线、" & ptCnt &
                        " 个点，桩号 0~" & acc.ToString("F1") & " m，设计线 " & axis.Count & " 个节点，竖线标记 " &
                        marks.Count & " 处。")
    End Sub

    ''' <summary>立面投影用：3DFACE 三角边去重与属性判定。</summary>
    Private Class ElevEdgeInfo
        Public A As Point3d, B As Point3d
        Public Attr As String = ""
        Public IsFill As Boolean = False
        Public Count As Integer = 0
        Public AttrChanged As Boolean = False
    End Class

    ''' <summary>立面图的一条待投影线：节点 + 落图图层名 + 挖填色（线本身即数据源）。</summary>
    Private Class ElevLine
        Public Pts As List(Of Point3d)
        Public Name As String
        Public Aci As Short
    End Class

    ''' <summary>
    ''' 读图上的立面数据源：坡口线、马道线、边坡线（三维多段线，按实体色分挖 6 / 填 4），
    ''' 设计纵线各段归入 axisSegs（三维多段线，或 2D 多段线 + 节点设计高程 XData）。
    ''' 轮廓线不纳入——数量太多（0.5 m 一条），投影后只剩一片竖线。
    ''' </summary>
    Private Shared Function ReadElevLines(axisSegs As List(Of List(Of Point3d))) As List(Of ElevLine)
        Dim out As New List(Of ElevLine)()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return out
        Using tr As Transaction = doc.Database.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing Then Continue For
                ' 设计线只认设计纵线图层：坡顶线、旧版设计纵线都已废弃，不再当设计线读
                Dim isDesign As Boolean = (ent.Layer = Command_HwSlope.LAYER_DESIGN)
                Dim kind As String = ElevKindOf(ent.Layer)
                If Not isDesign AndAlso kind = "" Then Continue For
                Dim pts As List(Of Point3d) = PolylineNodes(tr, ent, isDesign)
                If pts Is Nothing OrElse pts.Count < 2 Then Continue For
                If isDesign Then
                    axisSegs.Add(pts)
                Else
                    Dim isFill As Boolean = (ent.ColorIndex = FILL_ACI)
                    out.Add(New ElevLine() With {.Pts = pts,
                                                 .Name = kind & If(isFill, "填", "挖"),
                                                 .Aci = If(isFill, FILL_ACI, CUT_ACI)})
                End If
            Next
            tr.Commit()
        End Using
        Return out
    End Function

    ''' <summary>立面图按图层定线名：坡口 / 马道 / 边坡；其它图层返回空串。</summary>
    Private Shared Function ElevKindOf(layer As String) As String
        Select Case layer
            Case TRIMRAY_TOE_LAYER : Return "坡口线"
            Case BERM_LINE_LAYER : Return "马道线"
            Case SLOPE_LINE_LAYER : Return "边坡线"
            Case Else : Return ""
        End Select
    End Function

    ''' <summary>
    ''' 一条线的节点：三维多段线直读各节点；设计纵线的 2D 多段线按节点设计高程（XData HW_slope）补 Z，
    ''' 没有设计高程的 2D 多段线返回 Nothing（不参与立面，免得在 Z=0 处拖出一条假线）。
    ''' </summary>
    Private Shared Function PolylineNodes(tr As Transaction, ent As Entity, isDesign As Boolean) As List(Of Point3d)
        Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
        If p3 IsNot Nothing Then
            Dim pts As New List(Of Point3d)()
            For Each vid As ObjectId In p3
                pts.Add(CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
            Next
            Return pts
        End If
        Dim lw As Polyline = TryCast(ent, Polyline)
        If lw Is Nothing OrElse Not isDesign Then Return Nothing
        Dim nz As Double() = Nothing, zErr As String = ""
        If Not Command_HwSlope.TryReadNodeZ(ent.Database, ent.ObjectId, lw.NumberOfVertices, nz, zErr) Then Return Nothing
        Dim res As New List(Of Point3d)()
        For i As Integer = 0 To lw.NumberOfVertices - 1
            Dim q As Point3d = lw.GetPoint3dAt(i)
            res.Add(New Point3d(q.X, q.Y, nz(i)))
        Next
        Return res
    End Function

    ''' <summary>
    ''' 一条三维线 → 立面「桩号—高程」链：只把每个顶点按垂足投到设计纵线上取桩号，
    ''' Z 原样保留，点序原样保留；不做横向过滤、反向、压桩号、断链或去重，是多少就是多少。
    ''' </summary>
    Private Shared Function ProjectToElevation(pts As List(Of Point3d),
                                               design As List(Of Double())) As List(Of List(Of SectionPlotter.ProfilePoint))
        Dim chains As New List(Of List(Of SectionPlotter.ProfilePoint))()
        If pts Is Nothing OrElse pts.Count < 2 OrElse design Is Nothing OrElse design.Count < 2 Then Return chains
        Dim cur As New List(Of SectionPlotter.ProfilePoint)()
        For Each p As Point3d In pts
            Dim s As Double = StationOnPlanDesign(design, p.X, p.Y)
            If Double.IsNaN(s) Then Continue For
            cur.Add(New SectionPlotter.ProfilePoint(CDec(s), CDec(p.Z)))
        Next
        If cur.Count >= 2 Then chains.Add(cur)
        Return chains
    End Function

    ''' <summary>点在设计纵线上的投影桩号：design 为 {桩号,X,Y,Z}，取最近线段垂足按线性插值算桩号；
    ''' 纵线不足两点返回 NaN。</summary>
    Private Shared Function StationOnPlanDesign(design As List(Of Double()), x As Double, y As Double) As Double
        If design Is Nothing OrElse design.Count < 2 Then Return Double.NaN
        Dim best As Double = Double.MaxValue, sta As Double = Double.NaN
        For i As Integer = 1 To design.Count - 1
            Dim a As Double() = design(i - 1), b As Double() = design(i)
            Dim vx As Double = b(1) - a(1), vy As Double = b(2) - a(2)
            Dim len2 As Double = vx * vx + vy * vy
            Dim t As Double = 0.0
            If len2 > 1.0E-20 Then t = ((x - a(1)) * vx + (y - a(2)) * vy) / len2
            If t < 0.0 Then t = 0.0
            If t > 1.0 Then t = 1.0
            Dim d2 As Double = (x - (a(1) + vx * t)) ^ 2 + (y - (a(2) + vy * t)) ^ 2
            If d2 < best Then
                best = d2
                sta = a(0) + (b(0) - a(0)) * t
            End If
        Next
        Return sta
    End Function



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




    ''' <summary>实体节点（三维多段线 / 二维多段线都支持，二维的 Z 取高程）。</summary>
    Private Shared Function EntityPts3d(tr As Transaction, ent As Entity) As List(Of Point3d)
        Dim res As New List(Of Point3d)()
        Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
        If p3 IsNot Nothing Then
            For Each vid As ObjectId In p3
                res.Add(CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
            Next
            Return res
        End If
        Dim pl As Polyline = TryCast(ent, Polyline)
        If pl IsNot Nothing Then
            For i As Integer = 0 To pl.NumberOfVertices - 1
                res.Add(pl.GetPoint3dAt(i))
            Next
        End If
        Return res
    End Function









    ' ================= 偏距线落图 =================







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



    ''' <summary>第 j 级坡顶相对设计高程的高差（Σh，与 TopO 的累加口径一致）。</summary>
    Private Shared Function SlopeDrop(par As SlopeParams, isCut As Boolean, level As Integer) As Double
        Dim lv As List(Of SlopeLevel) = par.LevelsOf(isCut)
        Dim sum As Double = 0.0
        For i As Integer = 1 To Math.Min(level, lv.Count)
            sum += lv(i - 1).H
        Next
        Return sum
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
        dt.Columns.Add("展开长度", GetType(Decimal))
        dt.Columns.Add("X", GetType(Decimal))
        dt.Columns.Add("Y", GetType(Decimal))
        dt.Columns.Add("Z", GetType(Decimal))
        Return dt
    End Function




    ''' <summary>dt坡口线：id / group_no / group_name / group_type / seg_no / x / y / z，一行一个坡口点。
    ''' group_no、group_name、group_type 取自 dt_slope_group（边坡编号、名称、挖方/填方）；
    ''' seg_no 是该边坡内的坡口线分段编号，0 起算——一条射线出两个坡口点（凹角双终点 / 凸点锥角）时
    ''' 两点分属前后两段坡口线，靠它区分，一个边坡因此可能有多段坡口线（少见，多数边坡只有 seg_no = 0）。
    ''' 坡口线按 (group_no, seg_no) 分组、组内按 id 顺序连点。</summary>
    Private Shared Function NewPlanToeTable() As System.Data.DataTable
        Dim dt As New System.Data.DataTable("dt坡口线")
        dt.Columns.Add("id", GetType(Integer))
        dt.Columns.Add("group_no", GetType(Integer))
        dt.Columns.Add("group_name", GetType(String))
        dt.Columns.Add("group_type", GetType(String))
        dt.Columns.Add("seg_no", GetType(Integer))
        dt.Columns.Add("x", GetType(Decimal))
        dt.Columns.Add("y", GetType(Decimal))
        dt.Columns.Add("z", GetType(Decimal))
        Return dt
    End Function

    ''' <summary>
    ''' dt_plan_line：一行一条落图的三维多段线（设计纵线 / 边坡线 / 马道线），
    ''' 只留下游要用的身份与规模——编号、分组、类型、级别、行序、挖填、节点数、首末桩号、首末点；
    ''' 节点本身在 dt_plan_node，按 LineNo 关联。坡口线另见 dt坡口线。
    ''' </summary>
    Private Shared Function NewPlanLineTable() As System.Data.DataTable
        Dim dt As New System.Data.DataTable("dt_plan_line")
        dt.Columns.Add("LineNo", GetType(Integer))
        dt.Columns.Add("GroupNo", GetType(Integer))
        dt.Columns.Add("类型", GetType(String))
        dt.Columns.Add("Level", GetType(Integer))
        dt.Columns.Add("Ord", GetType(Integer))
        dt.Columns.Add("Fill", GetType(Boolean))
        dt.Columns.Add("节点数", GetType(Integer))
        dt.Columns.Add("首桩号", GetType(Decimal))
        dt.Columns.Add("末桩号", GetType(Decimal))
        dt.Columns.Add("起点X", GetType(Decimal))
        dt.Columns.Add("起点Y", GetType(Decimal))
        dt.Columns.Add("起点Z", GetType(Decimal))
        dt.Columns.Add("终点X", GetType(Decimal))
        dt.Columns.Add("终点Y", GetType(Decimal))
        dt.Columns.Add("终点Z", GetType(Decimal))
        Return dt
    End Function

    ''' <summary>登记一条落图的三维多段线（与 AddPlanNodes 成对调用：线表存身份，点表存坐标）。</summary>
    Private Shared Sub AddPlanLine(groupNo As Integer, kind As String, level As Integer, ord As Integer,
                                   isFill As Boolean, lineNo As Integer,
                                   pts As List(Of Point2d), zs As Double(), s As Double())
        If _planLinesDt Is Nothing OrElse pts Is Nothing OrElse pts.Count = 0 Then Return
        Dim n As Integer = pts.Count - 1
        Dim hasSta As Boolean = s IsNot Nothing AndAlso s.Length > n
        _planLinesDt.Rows.Add(lineNo, groupNo, kind, level, ord, isFill, pts.Count,
                              If(hasSta, s(0), 0.0), If(hasSta, s(n), 0.0),
                              pts(0).X, pts(0).Y, zs(0), pts(n).X, pts(n).Y, zs(n))
    End Sub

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









    ' ================= 坡口线与裁剪 =================


    ''' <summary>
    ''' 从射线 dt 回填坡口线 dt（id / group_no / group_name / group_type / seg_no / x / y / z），一行一个坡口点。
    ''' 边坡编号/名称/类型 取自 dt_slope_group；段归属与断面计算同口径（补插射线看所属边坡、虚拟射线看投影桩号），
    ''' 按 dt 顺序（桩号升序、同桩号按射线编号）逐条取坡口点。seg_no 在本环节一次算定，0 起算：
    ''' 正常断面取坡口点归当前段（一条射线出两个点也同段，两点相连形成折返）；
    ''' 只有断面本身不出坡口点（挖方已到位 / 射线长度为 0 / 无交点）才把段号加一，坡口线在此断开。
    ''' 段首/段尾为填挖交界零点时补该设计纵线上的点，使相邻段在零点严格相接。
    ''' </summary>
    Private Sub BuildToeDt(rays As List(Of SlopeRay))
        _planToeDt = NewPlanToeTable()
        If rays Is Nothing OrElse rays.Count = 0 OrElse _groups Is Nothing OrElse _groups.Count = 0 Then Return

        Dim zeroTouch As New List(Of Tuple(Of Double, Point2d))()
        Dim badCorner As New List(Of String)()              ' 没算出坡口点的棱线（命令栏提示用）
        For Each r As SlopeRay In rays
            If r.StationKind = SK_ZERO Then zeroTouch.Add(Tuple.Create(r.Station, New Point2d(r.Ex, r.Ey)))
        Next

        For Each g As SlopeGroup In _groups
            Dim pts As New List(Of Point3d)()
            Dim segs As New List(Of Integer)()              ' 与 pts 平行：每个坡口点落在该边坡的第几段
            Dim segNo As Integer = 0                        ' 本边坡当前的坡口线分段号（0 起算）
            For Each r As SlopeRay In rays
                Dim gp As SlopeGroup = GroupOfRay(r)
                Dim isCorner As Boolean = (r.Kind = RK_CONVEX_TRIM OrElse r.Kind = RK_CHINE_TRIM)
                ' 棱线点同时属于前后两个边坡段：两点都落在棱线上，前段全取、后段只取最后一点，
                ' 两侧坡口线在棱线处首尾相接，凸点/凹点不会缺口
                If gp IsNot g AndAlso (Not isCorner OrElse GroupAtStation(r.Station + Eps) IsNot g) Then Continue For
                ' 凹点窗口内的法向射线（无坡口点）：端点落在坡面与截断平面的交线上，那是坡面点、不是交地点，
                ' 收进坡口线会把整条线抬离地面（窗口 44 m 内能抬到设计线附近），跳过且不换段。
                ' 凸点虚拟族不在跳过之列：截断平面只裁它们的头，尾点仍是真交地，正是锥角的坡脚线。
                If r.Kind = RK_NO_TOE Then Continue For
                ' 棱线射线（TJ 凸点 / AJ 凹点）的坡口点由临界射线给定，不受长度判定影响
                If r.StationKind <> SK_ZERO AndAlso r.Len_2d <= Eps AndAlso Not isCorner Then segNo += 1 : Continue For
                Dim tp As List(Of Point3d) = ToePtsOf(r)
                If isCorner Then
                    ' 棱线只取一个点：TJ 是自身交地点（两侧锥角虚拟族的尾点已按序入线），AJ 的两个临界点本就重合。
                    ' 同一交点属于前后两段：后段只接这一点，交界处两条线首尾相接、不重复落点。
                    If tp.Count > 1 AndAlso SamePt3(tp(0), tp(tp.Count - 1)) Then
                        tp = New List(Of Point3d) From {tp(0)}
                    End If
                    If tp.Count = 0 Then
                        badCorner.Add(If(r.Kind = RK_CONVEX_TRIM, "TJ", "AJ") & " 桩号 " & J(r.Station))
                    End If
                    If gp IsNot g AndAlso tp.Count > 0 Then tp = New List(Of Point3d) From {tp(tp.Count - 1)}
                End If
                If tp.Count = 0 Then segNo += 1 : Continue For
                For Each p As Point3d In tp
                    If AddToePt(pts, p.X, p.Y, p.Z) Then segs.Add(segNo)
                Next
            Next
            Dim zs As Point2d? = ZeroTouchAt(zeroTouch, g.StartStation)
            If zs.HasValue AndAlso (pts.Count = 0 OrElse Not SamePt2(pts(0), zs.Value)) Then
                pts.Insert(0, New Point3d(zs.Value.X, zs.Value.Y, ZeroZOf(rays, g.StartStation)))
                segs.Insert(0, 0)
            End If
            Dim ze As Point2d? = ZeroTouchAt(zeroTouch, g.EndStation)
            If ze.HasValue AndAlso (pts.Count = 0 OrElse Not SamePt2(pts(pts.Count - 1), ze.Value)) Then
                pts.Add(New Point3d(ze.Value.X, ze.Value.Y, ZeroZOf(rays, g.EndStation)))
                segs.Add(If(segs.Count = 0, 0, segs(segs.Count - 1)))
            End If
            For i As Integer = 0 To pts.Count - 1
                Dim p As Point3d = pts(i)
                _planToeDt.Rows.Add(_planToeDt.Rows.Count + 1, g.No, g.Name, g.Type, segs(i), p.X, p.Y, p.Z)
            Next
        Next
        _toeCornerLog = ""
        If badCorner.Count > 0 Then
            _toeCornerLog = "无坡口点的棱线 " & badCorner.Count & " 条（" &
                            String.Join("；", badCorner.ToArray()) & "）"
        End If
    End Sub

    ''' <summary>一条射线的坡口点（沿射线由内向外）：棱线射线（凹点 AJ / 凸点 TJ）按终点序列全取
    ''' （AJ 是 AD2→AD1、TJ 是 TD1→TJ 交点→TD2）；其余射线取终点序列（方式1 只留第 1 段=1 个点，
    ''' 方式2 各段起点、末点都算），无终点序列时退回交地点记录、再退回两个终点。</summary>
    Private Shared Function ToePtsOf(r As SlopeRay) As List(Of Point3d)
        Dim res As New List(Of Point3d)()
        If r.StationKind = SK_ZERO Then
            res.Add(New Point3d(r.Sx, r.Sy, r.Sz))                 ' 零点=设计纵线上的点
            Return res
        End If
        If r.Kind = RK_CHINE_TRIM OrElse r.Kind = RK_CONVEX_TRIM Then
            For Each h As ToeHit In r.EndPts
                res.Add(New Point3d(h.X, h.Y, h.Z))
            Next
            If res.Count = 0 Then
                AddEndPt(res, r.Ex, r.Ey, r.Ez)
                AddEndPt(res, r.Ex2, r.Ey2, r.Ez2)
            End If
            Return res
        End If
        For Each h As ToeHit In r.EndPts                          ' 终点序列：逐段交点，全入
            res.Add(New Point3d(h.X, h.Y, h.Z))
        Next
        If res.Count > 0 Then Return res
        If r.ToePts.Count > 0 Then
            For Each h As ToeHit In r.ToePts
                If h.LeaveGround Then res.Add(New Point3d(h.X, h.Y, h.Z))
            Next
            If res.Count = 0 Then
                Dim last As ToeHit = r.ToePts(r.ToePts.Count - 1)   ' 全判入地：最外侧仍按坡口点
                res.Add(New Point3d(last.X, last.Y, last.Z))
            End If
            Return res
        End If
        AddEndPt(res, r.Ex, r.Ey, r.Ez)
        AddEndPt(res, r.Ex2, r.Ey2, r.Ez2)
        Return res
    End Function

    ''' <summary>追加一个射线终点（NaN 跳过）。</summary>
    Private Shared Sub AddEndPt(pts As List(Of Point3d), x As Double, y As Double, z As Double)
        If Double.IsNaN(x) OrElse Double.IsNaN(y) Then Return
        pts.Add(New Point3d(x, y, z))
    End Sub

    ''' <summary>零点桩号处的设计高程（零点射线的起点 Sz）；查不到返回 NaN。</summary>
    Private Shared Function ZeroZOf(rays As List(Of SlopeRay), sta As Double) As Double
        For Each r As SlopeRay In rays
            If r.StationKind = SK_ZERO AndAlso Math.Abs(r.Station - sta) <= 1.0E-6 Then Return r.Sz
        Next
        Return Double.NaN
    End Function






    ''' <summary>加入坡口点：XY 为 NaN 跳过，与上一点重合跳过；返回是否真的加入（调用方据此对齐分段号）。</summary>
    Private Shared Function AddToePt(pts As List(Of Point3d), x As Double, y As Double, z As Double) As Boolean
        If Double.IsNaN(x) OrElse Double.IsNaN(y) Then Return False
        If pts.Count > 0 Then
            Dim last As Point3d = pts(pts.Count - 1)
            If Math.Abs(last.X - x) < 1.0E-9 AndAlso Math.Abs(last.Y - y) < 1.0E-9 Then Return False
        End If
        pts.Add(New Point3d(x, y, If(Double.IsNaN(z), 0.0, z)))
        Return True
    End Function

    ''' <summary>两点是否重合（1 mm 容差，含 Z）：棱线双终点重合时坡口线只取第一终点。</summary>
    Private Shared Function SamePt3(a As Point3d, b As Point3d) As Boolean
        Return Math.Abs(a.X - b.X) <= 1.0E-3 AndAlso Math.Abs(a.Y - b.Y) <= 1.0E-3 AndAlso
               Math.Abs(a.Z - b.Z) <= 1.0E-3
    End Function

    ''' <summary>一条坡口线点链：边坡编号、该边坡内的坡口线分段号（0 起算）、边坡名称、点（带自身 Z）。</summary>
    Friend Class ToeSegment
        Public GroupNo As Integer
        Public SegNo As Integer
        Public Name As String = ""
        Public Pts As New List(Of Point3d)()
    End Class

    ''' <summary>
    ''' 把 dt坡口线 按 (group_no, seg_no) 拆成一条条点链，组内按 id 顺序。边坡名称直接取行内的 group_name。
    ''' 平面坡口线、三维坡口线、本命令的二维坡口线都用它，保证同源同分段。
    ''' </summary>
    Friend Shared Function ToeSegments() As List(Of ToeSegment)
        Dim res As New List(Of ToeSegment)()
        ' TOEDSN 结果优先：新流程下坡口线以设计面缓存的真实坡口折线为准
        If _dsnCacheToe IsNot Nothing AndAlso _dsnCacheToe.Count > 0 Then Return ToeSegmentsFromDsnCache()
        If _planToeDt Is Nothing OrElse _planToeDt.Rows.Count = 0 Then
            ' 没有旧放坡的 dt坡口线 时，读取 TOEDSN 内存坡口折线（BSTOE / BSPLN 适配 TOEDSN）
            Return ToeSegmentsFromDsnCache()
        End If
        Dim cur As ToeSegment = Nothing
        Dim view As New DataView(_planToeDt)
        view.Sort = "group_no, seg_no, id"
        For Each drv As DataRowView In view
            Dim row As System.Data.DataRow = drv.Row
            Dim gno As Integer = CInt(row("group_no")), sno As Integer = CInt(row("seg_no"))
            If cur Is Nothing OrElse cur.GroupNo <> gno OrElse cur.SegNo <> sno Then
                cur = New ToeSegment() With {.GroupNo = gno, .SegNo = sno, .Name = Convert.ToString(row("group_name"))}
                res.Add(cur)
            End If
            cur.Pts.Add(New Point3d(CDbl(row("x")), CDbl(row("y")), CDbl(row("z"))))
        Next
        Return res
    End Function

    ''' <summary>按坡口线 dt 连三维多段线落图：每段边坡、每个坡口线分段各一条，按 id 顺序连点。返回画的条数。
    ''' 每条写自身属性：坡口线 id（全图递增）/ 边坡编号 / 边坡类型 / 坡口线分段编号（本边坡内自 1 起）。</summary>
    Private Function DrawToeFromDt(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId) As Integer
        Dim drawn As Integer = 0
        For Each seg As ToeSegment In ToeSegments()
            If seg.Pts.Count < 2 Then Continue For
            Dim col As New Point3dCollection()
            For Each p As Point3d In seg.Pts : col.Add(p) : Next
            Dim pl3 As New Polyline3d(Poly3dType.SimplePoly, col, False)
            pl3.LayerId = layerId
            btr.AppendEntity(pl3)
            tr.AddNewlyCreatedDBObject(pl3, True)
            TagToeLine(pl3, GroupOf(seg.GroupNo), seg.SegNo)
            drawn += 1
        Next
        Return drawn
    End Function

    ''' <summary>按边坡编号取边坡段对象（找不到返回 Nothing，属性里编号记 0）。</summary>
    Private Shared Function GroupOf(groupNo As Integer) As SlopeGroup
        If _groups Is Nothing Then Return Nothing
        For Each g As SlopeGroup In _groups
            If g.No = groupNo Then Return g
        Next
        Return Nothing
    End Function

    ' ===== 平面二维线（坡口线 wftoe2d）=====
    ''' <summary>二维平面线外观：青色（填方色）、全局宽度 0.2 m（1:1000 打图 0.2 mm）、Z 恒为 0。</summary>
    Private Const PLAN2D_WIDTH As Double = 0.2
    Private Const PLAN2D_ACI As Integer = 4






    ''' <summary>三维点与平面点是否重合（容差 1e-9）。</summary>
    Private Shared Function SamePt2(a As Point3d, b As Point2d) As Boolean
        Return Math.Abs(a.X - b.X) < 1.0E-9 AndAlso Math.Abs(a.Y - b.Y) < 1.0E-9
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


    ''' <summary>
    ''' 线落图：给了 zs（与 pts 等长）就写成三维多段线 Polyline3d，每个节点带自己的 Z；
    ''' 不给 zs 才退回二维多段线（立面图是刻意压平画的，仍走二维）。
    ''' 两种实体都会跳过与上一点重合的点，zs 按 pts 的下标取值，因此不会错位。
    ''' 线本身不带扩展属性：身份数据只在内存的 dt_plan_line / dt_plan_node 里。
    ''' </summary>
    ''' <summary>落一条平面/三维多段线，返回建好的实体（调用方要写 XData 时拿它）。</summary>
    Private Shared Function AddPlanPolyline(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                            pts As List(Of Point2d), aci As Integer,
                                            Optional zs As Double() = Nothing, Optional width As Double = 0.0) As Entity
        If pts Is Nothing OrElse pts.Count < 2 Then Return Nothing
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
        If k < 2 Then Return Nothing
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
        Return ent
    End Function

End Class
