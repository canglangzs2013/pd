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

    ' ===== 三维线的标记（XData）：图纸上的线是唯一数据源，靠它把线读回来分组配对 =====
    Private Const PLAN_XDATA_APP As String = "HW_WFPPLAN"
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
    <CommandMethod("wfpplanelev")>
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
            ed.WriteMessage(vbLf & prefix_name & "图上没有可投影的坡口线 / 马道线 / 边坡线 / 角部棱线，未成图。")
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

        ' 逐条线投影；设计纵线最后加，压在坡面线之上
        Dim curves As New List(Of SectionPlotter.ProfileCurve)()
        Dim lineCnt As Integer = 0, ptCnt As Integer = 0
        Dim cornerCnt As New Dictionary(Of String, Integer)()
        For Each ln As ElevLine In lines
            Dim isCorner As Boolean = (ln.Name = CHINE_NAME OrElse ln.Name = MITER_NAME OrElse ln.Name = ROUND_NAME)
            For Each ch As List(Of SectionPlotter.ProfilePoint) In ProjectToElevation(ln.Pts, design)
                curves.Add(New SectionPlotter.ProfileCurve(ch, ELEV_LAYER_PREFIX & ln.Name, ln.Aci))
                lineCnt += 1
                ptCnt += ch.Count
                If isCorner Then cornerCnt(ln.Name) = CInt(If(cornerCnt.ContainsKey(ln.Name), cornerCnt(ln.Name), 0)) + 1
            Next
        Next
        curves.Add(New SectionPlotter.ProfileCurve(axisPts, ELEV_LAYER_PREFIX & "设计线", DESIGN_ACI))

        ' 落图：点取点即图框左下角；高程方向 1:1，图框下边高程由 ElevBounds 给出
        Dim bounds As Double() = SectionPlotter.ElevBounds(curves)
        Dim ox As Double, oy As Double
        If Not PromptHelper.GetLowerLeft(ed, "请点取立面图左下角位置（回车默认原坐标）: ", 0.0, bounds(2), ox, oy) Then Return

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, 0.1, 1000.0, 1000.0)
            tr.Commit()
        End Using
        Dim cornerTxt As String = ""
        For Each nm As String In New String() {CHINE_NAME, MITER_NAME, ROUND_NAME}
            If cornerCnt.ContainsKey(nm) Then cornerTxt &= "、" & nm & " " & cornerCnt(nm) & " 根"
        Next
        ed.WriteMessage(vbLf & prefix_name & "立面图完成：投影 " & lineCnt & " 条三维线、" & ptCnt &
                        " 个点，桩号 0~" & acc.ToString("F1") & " m，设计线 " & axis.Count & " 个节点" &
                        If(cornerTxt = "", "", "；角部棱线" & cornerTxt.Substring(1)) & "。")
    End Sub

    ''' <summary>立面图的一条待投影线：节点 + 落图图层名 + 挖填色（线本身即数据源）。</summary>
    Private Class ElevLine
        Public Pts As List(Of Point3d)
        Public Name As String
        Public Aci As Short
    End Class

    ''' <summary>
    ''' 读图上的立面数据源：坡口线、马道线、边坡线（三维多段线，按实体色分挖 6 / 填 4），
    ''' 角部棱线（落在轮廓层，按 XData 射线性质认：凹点 AJ 红、凸点斜角 TJ 橙、凸点圆角边界 T1/T2 绿），
    ''' 设计纵线各段归入 axisSegs（三维多段线，或 2D 多段线 + 节点设计高程 XData）。
    ''' 其余轮廓线（法向射线，0.5 m 一条）不纳入——数量太多，投影后只剩一片竖线。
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
                Dim isDesign As Boolean = (ent.Layer = PLAN_LAYER_TOP OrElse ent.Layer = Command_HwSlope.LAYER_DESIGN OrElse
                                           ent.Layer = Command_HwSlope.LAYER_DESIGN_OLD)
                Dim kind As String = ElevKindOf(ent.Layer)
                ' 角部棱线落在轮廓层：轮廓层有几千条法向射线，只能靠 XData 的「射线性质」认。
                ' 凹点 AJ 常被拆成两段落图（AD1 侧、AD2 侧），所以立面上会出现两根；
                ' 凸点斜角模式给 TJ，圆角模式给扇形两条边界 T1/T2
                Dim corner As String = ""
                If kind = "" AndAlso String.Equals(ent.Layer, TRIMRAY3_LAYER, StringComparison.OrdinalIgnoreCase) Then
                    corner = CornerRayNameOf(ent)
                    kind = corner
                End If
                If Not isDesign AndAlso kind = "" Then Continue For
                Dim pts As List(Of Point3d) = PolylineNodes(tr, ent, isDesign)
                If pts Is Nothing OrElse pts.Count < 2 Then Continue For
                If isDesign Then
                    axisSegs.Add(pts)
                ElseIf corner <> "" Then
                    out.Add(New ElevLine() With {.Pts = pts, .Name = corner, .Aci = CornerAciOf(corner)})
                Else
                    Dim isFill As Boolean = (ent.ColorIndex = FILL_ACI)
                    out.Add(New ElevLine() With {.Pts = pts,
                                                 .Name = kind & If(isFill, "填", "挖"),
                                                 .Aci = If(isFill, FILL_ACI, CUT_ACI)})
                End If
            Next
            tr.Commit()
        End Using
        ' 斜角模式只画 TJ：那里的 T1/T2 就是锥角两侧的法向射线，画上去与坡面线重叠；
        ' 图上出现 TJ 即说明本次是斜角模式，圆角模式不会有 TJ
        If out.Exists(Function(e) e.Name = MITER_NAME) Then out.RemoveAll(Function(e) e.Name = ROUND_NAME)
        Return out
    End Function

    ''' <summary>立面图按图层定线名：坡口 / 马道 / 边坡；其它图层（含轮廓层）返回空串。
    ''' 轮廓层里只有凹点棱线（AJ）会单独认出来，见 IsChineRayContour。</summary>
    Private Shared Function ElevKindOf(layer As String) As String
        Select Case layer
            Case TRIMRAY_TOE_LAYER : Return "坡口线"
            Case BERM_LINE_LAYER : Return "马道线"
            Case SLOPE_LINE_LAYER : Return "边坡线"
            Case Else : Return ""
        End Select
    End Function

    ''' <summary>轮廓层上这条线属于哪种角部棱线：读 CUT_XDATA_APP 第 7 个字段「射线性质」。
    ''' 凹点截断射线＝AJ 棱线；凸点截断射线＝斜角模式的 TJ 棱线；凸点起始/终止射线＝圆角模式扇形的两条边界。
    ''' 都不是（法向射线、虚拟射线、补插射线）返回空串。</summary>
    Private Shared Function CornerRayNameOf(ent As Entity) As String
        Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, CUT_XDATA_APP)
        If vals Is Nothing OrElse vals.Count < 7 Then Return ""
        Dim v As Object = vals(6).Value
        If v Is Nothing Then Return ""
        Select Case v.ToString()
            Case RK_CHINE_TRIM : Return CHINE_NAME
            Case RK_CONVEX_TRIM : Return MITER_NAME
            Case RK_MITER_START, RK_MITER_END : Return ROUND_NAME
        End Select
        Return ""
    End Function

    ''' <summary>角部棱线的立面颜色：凹点红、斜角橙、圆角绿。</summary>
    Private Shared Function CornerAciOf(name As String) As Short
        Select Case name
            Case CHINE_NAME : Return CHINE_ACI
            Case MITER_NAME : Return MITER_ACI
            Case Else : Return ROUND_ACI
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
    ''' 投影桩号回退容差（m）：角部桩号的小幅回退在此以内压成同一桩号（立面上成一条竖线），
    ''' 超出即视为凹角截断 / 往返回折，直接断链。
    ''' </summary>
    Private Const ELEV_STA_TOL As Double = 0.5
    ''' <summary>凹点棱线（AJ）在立面图上的线名 / 图层后缀，颜色红色（与挖 6 / 填 4 / 设计线 2 分开）。</summary>
    Private Const CHINE_NAME As String = "凹点棱线"
    Private Const CHINE_ACI As Short = 1
    ''' <summary>凸点斜角模式（ConvexMiter）的 TJ 截断棱线：橙色。同一次放坡只会有斜角或圆角一种。</summary>
    Private Const MITER_NAME As String = "凸点斜角线"
    Private Const MITER_ACI As Short = 30
    ''' <summary>凸点圆角模式的扇形两条边界（T1/T2）：绿色。扇形中间的虚拟射线不取，一条 0.5 m 画了糊成一片。</summary>
    Private Const ROUND_NAME As String = "凸点圆角线"
    Private Const ROUND_ACI As Short = 3

    ''' <summary>
    ''' 一条三维线 → 立面「桩号—高程」链（投影只做垂足取桩号，Z 原样保留）。
    '''   ① 走向：首末桩号整体回退时先反向，使桩号走向与设计纵线一致；
    '''   ② 凸点：绕角扇形 / 锥角给出了同桩号的一串点，桩号小幅跳动，压成同一桩号——
    '''     立面上表现为角点处的一条竖线（与真实角部扫掠一致），不会折返打结；
    '''   ③ 凹点：轮廓被角平分面截断、坡口线在角部往返回折，桩号回退会超过容差，
    '''     在此断成新链——两段各自单调，不会跨角拉出折返大三角；
    '''   ④ 相邻重复点（同桩号同高程）去重，避免零长度线段。
    ''' </summary>
    Private Shared Function ProjectToElevation(pts As List(Of Point3d),
                                               design As List(Of Double())) As List(Of List(Of SectionPlotter.ProfilePoint))
        Dim staOf As New List(Of Double)(), zOf As New List(Of Double)()
        For Each p As Point3d In pts
            Dim s As Double = StationOnPlanDesign(design, p.X, p.Y)
            If Double.IsNaN(s) Then Continue For
            staOf.Add(s) : zOf.Add(p.Z)
        Next
        If staOf.Count >= 2 AndAlso staOf(staOf.Count - 1) < staOf(0) Then
            staOf.Reverse() : zOf.Reverse()
        End If

        Dim chains As New List(Of List(Of SectionPlotter.ProfilePoint))()
        Dim cur As New List(Of SectionPlotter.ProfilePoint)()
        Dim lastSta As Double = Double.NaN
        For i As Integer = 0 To staOf.Count - 1
            Dim s As Double = staOf(i), z As Double = zOf(i)
            If Not Double.IsNaN(lastSta) Then
                If s < lastSta - ELEV_STA_TOL Then
                    If cur.Count >= 2 Then chains.Add(cur)
                    cur = New List(Of SectionPlotter.ProfilePoint)()
                    lastSta = Double.NaN
                ElseIf s < lastSta Then
                    s = lastSta                  ' 角点小幅回退：压成同桩号，成竖线
                End If
            End If
            If cur.Count > 0 Then
                Dim prev As SectionPlotter.ProfilePoint = cur(cur.Count - 1)
                If Math.Abs(prev.Station - CDec(s)) < 0.001D AndAlso Math.Abs(prev.Elev - CDec(z)) < 0.001D Then
                    lastSta = s
                    Continue For
                End If
            End If
            cur.Add(New SectionPlotter.ProfilePoint(CDec(s), CDec(z)))
            lastSta = s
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
                        pg.Name = CStr(r("名称"))      ' 段名一律取 dt_slope_group（T+当前类型编号 / W+当前类型编号）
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
                                    toePts As List(Of Point2d), toeZ As Double(),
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
                ' 截断点 Z 与坡口线 Z 的差异：只登记明细（命令栏末尾汇总），图上照画，不中止。
                RecordCornerToeZDiff(runPts, runZ, runSta, toePts, toeZ,
                                     If(kind = "Berme", "马道", "边坡") & level & "级", groupNo)
                ' 截断点高程标注：坡口线 Z 与被裁断线裁剪后新赋的 Z 并排写在旁边
                AddTrimZLabel(btr, tr, seg, runPts, runZ, toePts, toeZ, kind, level)
                AddPlanPolyline(tr, btr, layerId, runPts, If(isCut, CUT_ACI, FILL_ACI), runZ, 0.0,
                                New Integer() {groupNo, ord, level,
                                               If(kind = "Berme", PLAN_KIND_BERME, PLAN_KIND_SLOPE),
                                               If(isCut, 0, 1), lineNo + 1})
                AnnotateNodeZ(btr, tr, runPts, runZ, If(isCut, CUT_ACI, FILL_ACI))
                lineNo += 1
                AddPlanNodes(kind, level, isCut, lineNo, runPts, runZ, runSta, groupNo, ord)
                cnt += 1
            Next
        Next
        Return cnt
    End Function

    ''' <summary>
    ''' 截断点三高程标注：本条线被坡口线裁断的端头，旁边写三行、三色——
    ''' 数模 Z（绿）、坡口线插值 Z（红）、被裁断线裁剪后新赋的 Z（蓝）。
    ''' 只标真正的裁断端（与未裁剪偏距路径的端头比对得出），自然端头、以及切在设计纵线上的端头不标。
    ''' </summary>
    Private Sub AddTrimZLabel(btr As BlockTableRecord, tr As Transaction, seg As PathD,
                              runPts As List(Of Point2d), runZ As Double(),
                              toePts As List(Of Point2d), toeZ As Double(),
                              kind As String, level As Integer)
        If toePts Is Nothing OrElse toeZ Is Nothing OrElse toePts.Count < 2 Then Return
        For Each k As Integer In TrimEndsOf(seg, runPts)
            Dim p As Point2d = runPts(k)
            Dim zt As Double = ToeZAtPoint(toePts, toeZ, p.X, p.Y)
            If Double.IsNaN(zt) Then Continue For                       ' 端点不在坡口线上 = 切在设计纵线上
            Dim nb As Point2d = If(k = 0, runPts(1), runPts(k - 1))
            Dim ox As Double = p.X - nb.X, oy As Double = p.Y - nb.Y    ' 沿线的朝外方向
            Dim ln As Double = Math.Sqrt(ox * ox + oy * oy)
            If ln < 1.0E-9 Then Continue For
            Dim gap As Double = PLAN_ZLABEL_GAP * PLAN_ZLABEL_H
            Dim px As Double = p.X + ox / ln * gap, py As Double = p.Y + oy / ln * gap
            Dim name As String = If(kind = "Berme", "马道", "边坡") & level & "级"
            Dim zTin As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p.X, p.Y))
            AddZText(btr, tr, name & " Z=" & runZ(k).ToString("0.00"), px, py, runZ(k), PLAN_ZLABEL_ACI_NEW)
            AddZText(btr, tr, "坡口线 Z=" & zt.ToString("0.00"), px, py - gap, runZ(k), PLAN_ZLABEL_ACI_TOE)
            If zTin.HasValue Then
                AddZText(btr, tr, "数模 Z=" & zTin.Value.ToString("0.00"), px, py - 2.0 * gap, runZ(k), PLAN_ZLABEL_ACI_TIN)
            End If
        Next
    End Sub

    ''' <summary>截断标注一行文字（横排、左对齐、底部对齐，颜色固定，便于一眼分辨三个 Z）。</summary>
    Private Shared Sub AddZText(btr As BlockTableRecord, tr As Transaction, text As String,
                                x As Double, y As Double, z As Double, aci As Integer,
                                Optional height As Double = PLAN_ZLABEL_H,
                                Optional layer As String = PLAN_LAYER_TRIMTXT)
        TextHelper.AddText(btr, tr, btr.Database, text, height, New Point3d(x, y, z), 0.0,
                           TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom, layer, aci)
    End Sub

    ''' <summary>
    ''' 边坡线 / 马道线的节点高程：每个顶点标一个 Z（字高 0.2，颜色随该线的挖填色），
    ''' 沿线的法向偏移 0.5 m 摆放，与截断端的三行三色标注分开，互不遮挡。
    ''' </summary>
    Private Shared Sub AnnotateNodeZ(btr As BlockTableRecord, tr As Transaction,
                                     pts As List(Of Point2d), zs As Double(), aci As Integer)
        For k As Integer = 0 To pts.Count - 1
            Dim nb0 As Point2d = pts(If(k > 0, k - 1, k)), nb1 As Point2d = pts(If(k < pts.Count - 1, k + 1, k))
            Dim tx As Double = nb1.X - nb0.X, ty As Double = nb1.Y - nb0.Y
            Dim ln As Double = Math.Sqrt(tx * tx + ty * ty)
            If ln < 1.0E-9 Then ln = 1.0                                  ' 单点/重复点：直接竖直摆
            AddZText(btr, tr, zs(k).ToString("0.00"),
                     pts(k).X - ty / ln * PLAN_NODEZ_OFF, pts(k).Y + tx / ln * PLAN_NODEZ_OFF, zs(k), aci,
                     PLAN_NODEZ_H, PLAN_LAYER_NODEZ)
        Next
    End Sub

    ''' <summary>被判为裁断的端点下标：结果端头与未裁剪偏距路径的端头不重合即为裁断。</summary>
    Private Shared Function TrimEndsOf(seg As PathD, runPts As List(Of Point2d)) As List(Of Integer)
        Dim out As New List(Of Integer)()
        If seg Is Nothing OrElse seg.Count < 2 OrElse runPts.Count < 2 Then Return out
        If Not NearXY(runPts(0).X, runPts(0).Y, seg(0).x, seg(0).y) Then out.Add(0)
        Dim n As Integer = runPts.Count - 1
        If Not NearXY(runPts(n).X, runPts(n).Y, seg(seg.Count - 1).x, seg(seg.Count - 1).y) Then out.Add(n)
        Return out
    End Function

    ''' <summary>平面两点是否重合（Clipper 量化到 0.1mm）。</summary>
    Private Shared Function NearXY(x0 As Double, y0 As Double, x1 As Double, y1 As Double) As Boolean
        Return Math.Abs(x0 - x1) < 1.0E-4 AndAlso Math.Abs(y0 - y1) < 1.0E-4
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
        dt.Columns.Add("展开长度", GetType(Decimal))
        dt.Columns.Add("X", GetType(Decimal))
        dt.Columns.Add("Y", GetType(Decimal))
        dt.Columns.Add("Z", GetType(Decimal))
        Return dt
    End Function

    ''' <summary>
    ''' dt_slope_group：wfpplan 阶段的权威边坡段表——起止桩号来自断面计算（坡口线生成的同一口径），
    ''' 不是从线上投影反推的。断面命令的「桩号属于哪一段」就查这张表。
    ''' </summary>
    Private Shared Function NewPlanGroupTable() As System.Data.DataTable
        Dim dt As New System.Data.DataTable("dt_slope_group")
        dt.Columns.Add("编号", GetType(Integer))
        dt.Columns.Add("当前类型编号", GetType(Integer))
        dt.Columns.Add("名称", GetType(String))
        dt.Columns.Add("类型", GetType(String))
        dt.Columns.Add("起桩号", GetType(Decimal))
        dt.Columns.Add("止桩号", GetType(Decimal))
        dt.Columns.Add("起点X", GetType(Decimal))
        dt.Columns.Add("起点Y", GetType(Decimal))
        dt.Columns.Add("终点X", GetType(Decimal))
        dt.Columns.Add("终点Y", GetType(Decimal))
        dt.Columns.Add("三维长度", GetType(Decimal))
        dt.Columns.Add("级数", GetType(Integer))
        Return dt
    End Function

    ''' <summary>
    ''' 平面图上的全部断面射线：长度&gt;0 的才画（零点射线、无地形覆盖的零长法向射线跳过），
    ''' 按射线性质分色（色号与 wfpsw 共用 RayKindAci），图例锚在射线包围盒右上角。
    ''' </summary>
    Private Function DrawPlanRays(tr As Transaction, db As Database, btr As BlockTableRecord) As Integer
        Dim n As Integer = 0
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
        For Each r As SlopeRay In _raysDt
            If r.Len_2d <= Eps Then Continue For
            DrawPolyline2d(btr, tr, db, LAYER_RAY,
                           New List(Of Point2d) From {New Point2d(r.Sx, r.Sy), New Point2d(r.Ex, r.Ey)},
                           RayKindAci(r.Kind), PLAN_RAY_WIDTH)
            AnnotateRayEndZ(btr, tr, r)
            maxX = Math.Max(maxX, Math.Max(r.Sx, r.Ex))
            maxY = Math.Max(maxY, Math.Max(r.Sy, r.Ey))
            n += 1
        Next
        If n > 0 Then DrawRayLegend(tr, db, btr, maxX + PLAN_LEGEND_OFF, maxY)
        Return n
    End Function

    ''' <summary>
    ''' 射线终点标注两行（字高 0.1）：第一行射线终点自带 Z（蓝），第二行按终点 XY 查数模得 Z（绿）。
    ''' 摆在终点外侧一个偏距处；Z 无效（NaN 或未算）写“—”，不写假数。
    ''' </summary>
    Private Sub AnnotateRayEndZ(btr As BlockTableRecord, tr As Transaction, r As SlopeRay)
        Dim dx As Double = r.Ex - r.Sx, dy As Double = r.Ey - r.Sy
        Dim ln As Double = Math.Sqrt(dx * dx + dy * dy)
        If ln < 1.0E-9 Then
            dx = 0.0 : dy = 1.0 : ln = 1.0
        End If
        Dim px As Double = r.Ex + dx / ln * PLAN_RAY_ENDZ_OFF
        Dim py As Double = r.Ey + dy / ln * PLAN_RAY_ENDZ_OFF
        Dim ez As String = If(Double.IsNaN(r.Ez) OrElse Math.Abs(r.Ez) > 1.0E9, "—", r.Ez.ToString("0.00"))
        AddZText(btr, tr, "射线 Z=" & ez, px, py, 0.0, PLAN_ZLABEL_ACI_NEW,
                 PLAN_RAY_ENDZ_H, PLAN_LAYER_TRIMTXT)
        Dim g As Double? = Nothing
        If _model IsNot Nothing Then g = _model.ElevateAtD(r.Ex, r.Ey)
        Dim gz As String = If(Not g.HasValue, "—", g.Value.ToString("0.00"))
        AddZText(btr, tr, "数模 Z=" & gz, px, py - 2.5 * PLAN_RAY_ENDZ_H, 0.0, PLAN_ZLABEL_ACI_TIN,
                 PLAN_RAY_ENDZ_H, PLAN_LAYER_TRIMTXT)
    End Sub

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
            New String() {"段号", "当前类型编号", "名称", "类型", "起桩号", "止桩号", "起点X", "起点Y",
                          "终点X", "终点Y", "三维长度", "级数", "线数", "节点数", "三角数",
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
                dtGrp.Rows.Add(gNo, r("当前类型编号"), r("名称"), r("类型"), r("起桩号"), r("止桩号"),
                               r("起点X"), r("起点Y"), r("终点X"), r("终点Y"), r("三维长度"), r("级数"),
                               nl, np, triCnt, area3d, area2d,
                               If(area2d > 1.0E-6, zWeight / area2d, 0.0),
                               lineCnt, profCnt, PlanOrdSummary(gNo))
            Next
        End If

        ' 线清单：直接抄落图时登记的 dt_plan_line（身份 + 节点数 + 首末桩号 + 首末点）
        Dim dtLine As System.Data.DataTable = NewPlanSheet(ds, names, "dt_plan_line",
            New String() {"LineNo", "GroupNo", "类型", "Level", "Ord", "Fill", "节点数",
                          "首桩号", "末桩号", "起点X", "起点Y", "起点Z", "终点X", "终点Y", "终点Z"})
        Dim arcRows As New List(Of Object)
        If _planLinesDt IsNot Nothing Then
            For Each r As System.Data.DataRow In _planLinesDt.Rows
                dtLine.Rows.Add(r.ItemArray)
            Next
        End If
        For Each ln As PlanLine In lines
            Dim chains As List(Of Integer()) = ArcChainsOf(ToPts2d(ln.Pts))
            For Each ch As Integer() In chains
                Dim apex As Double() = ArcApex(ln.Pts, ch)
                arcRows.Add(New Object() {ln.GroupNo, PlanKindName(ln.KindCode), ln.Level, ln.Ord, ln.LineNo,
                                          ch(0), ch(1), ch(1) - ch(0) + 1,
                                          If(apex Is Nothing, Double.NaN, apex(0)),
                                          If(apex Is Nothing, Double.NaN, apex(1)),
                                          ln.Pts(ch(0)).Z, ArcZSpread(ln.Pts, ch)})
            Next
        Next

        Dim dtNd As System.Data.DataTable = NewPlanSheet(ds, names, "dt_plan_node",
            New String() {"Kind", "Level", "Fill", "GroupNo", "Ord", "LineNo", "PtNo", "展开长度", "X", "Y", "Z"})
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            dtNd.Rows.Add(r("Kind"), r("Level"), r("Fill"), r("GroupNo"), r("Ord"), r("LineNo"),
                          r("PtNo"), r("展开长度"), r("X"), r("Y"), r("Z"))
        Next

        ' dt坡口线：一行一个坡口点（id / 边坡编号 / 边坡名称 / 边坡类型 / 分段编号 / X / Y / Z），按 (group_no, seg_no) 分组连点
        Dim dtToe As System.Data.DataTable = NewPlanSheet(ds, names, "dt坡口线",
            New String() {"id", "group_no", "group_name", "group_type", "seg_no", "x", "y", "z"})
        If _planToeDt IsNot Nothing Then
            For Each row As System.Data.DataRow In _planToeDt.Rows
                dtToe.Rows.Add(row("id"), row("group_no"), row("group_name"), row("group_type"), row("seg_no"),
                               row("x"), row("y"), row("z"))
            Next
        End If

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
        Dim tj2 As Integer = 0, aj2 As Integer = 0          ' 写出双终点的棱线射线条数
        Dim badCorner As New List(Of String)()              ' 坡口点不足 2 个的棱线（命令栏提示用）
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
                ' 棱线点同时属于前后两个边坡段：前段取棱线靠前的那一点（TD1/AD2），后段取靠后的一点（TD2/AD1），
                ' 两侧坡口线各自收到棱线上，交界处才接得上；两侧同属一个边坡时两点都留，线在棱线处折一下
                Dim gn As SlopeGroup = If(isCorner, GroupAtStation(r.Station + Eps), Nothing)
                If gp IsNot g AndAlso gn IsNot g Then Continue For
                If r.Kind = RK_NO_TOE Then segNo += 1 : Continue For
                ' 棱线射线（TJ 凸点 / AJ 凹点）的坡口点由临界射线给定，不受长度判定影响
                If r.StationKind <> SK_ZERO AndAlso r.Len_2d <= Eps AndAlso Not isCorner Then segNo += 1 : Continue For
                Dim tp As List(Of Point3d) = ToePtsOf(r)
                If isCorner AndAlso tp.Count = 2 Then
                    If gp IsNot g Then tp = New List(Of Point3d) From {tp(1)}
                    If gn IsNot g Then tp = New List(Of Point3d) From {tp(0)}
                End If
                If isCorner AndAlso tp.Count <> 2 Then
                    badCorner.Add(If(r.Kind = RK_CONVEX_TRIM, "TJ", "AJ") & " 桩号 " & J(r.Station) &
                                  " 坡口点 " & tp.Count & " 个")
                End If
                If tp.Count = 0 Then segNo += 1 : Continue For
                If tp.Count = 2 Then
                    If r.Kind = RK_CONVEX_TRIM Then tj2 += 1
                    If r.Kind = RK_CHINE_TRIM Then aj2 += 1
                End If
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
        _toeCornerLog = "凸点双终点 " & tj2 & " 条、凹点双终点 " & aj2 & " 条"
        If badCorner.Count > 0 Then
            _toeCornerLog &= "；坡口点不足 2 个的棱线 " & badCorner.Count & " 条（" &
                             String.Join("；", badCorner.ToArray()) & "）"
        End If
    End Sub

    ''' <summary>一条射线的坡口点（沿射线由内向外）：棱线射线（凹点 AJ / 凸点 TJ）固定两个终点，
    ''' 先第一终点、后第二终点；其余射线取终点序列（方式1 只留第 1 段=1 个点，
    ''' 方式2 各段起点、末点都算），无终点序列时退回交地点记录、再退回两个终点。</summary>
    Private Shared Function ToePtsOf(r As SlopeRay) As List(Of Point3d)
        Dim res As New List(Of Point3d)()
        If r.StationKind = SK_ZERO Then
            res.Add(New Point3d(r.Sx, r.Sy, r.Sz))                 ' 零点=设计纵线上的点
            Return res
        End If
        If r.Kind = RK_CHINE_TRIM OrElse r.Kind = RK_CONVEX_TRIM Then
            AddEndPt(res, r.Ex, r.Ey, r.Ez)
            AddEndPt(res, r.Ex2, r.Ey2, r.Ez2)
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

        ''' <summary>
    ''' 截断点 Z 与坡口线 Z 的差异登记：逐个裁断端比对，超出 0.01 m 就记一条明细（段号/级别/桩号/两个 Z/差值）。
    ''' 只记录不改数据、不中止——图上另有三行高程标注供现场核对。
    ''' </summary>
    Private Shared Sub RecordCornerToeZDiff(pts As List(Of Point2d), zs As Double(), sta As Double(),
                                            toePts As List(Of Point2d), toeZ As Double(),
                                            label As String, groupNo As Integer)
        If pts Is Nothing OrElse toePts Is Nothing Then Return
        For k As Integer = 0 To pts.Count - 1
            Dim zt As Double = ToeZAtPoint(toePts, toeZ, pts(k).X, pts(k).Y)
            If Double.IsNaN(zt) Then Continue For
            If Math.Abs(zt - zs(k)) <= 0.01 Then Continue For
            _badCornerZ.Add("段" & groupNo & " " & label & " 桩号 " & sta(k).ToString("F3") &
                            " Z=" & zs(k).ToString("F3") & " 坡口线 Z=" & zt.ToString("F3") &
                            " 差 " & (zt - zs(k)).ToString("F3") & "m")
        Next
    End Sub

    ''' <summary>把截断点 Z 差异汇总打到命令栏（只提示，不中止）；超过 30 条时只列前 30 条并给出总数。</summary>
    Private Shared Sub ReportCornerToeZDiff(ed As Editor)
        If _badCornerZ Is Nothing OrElse _badCornerZ.Count = 0 Then Return
        ed.WriteMessage(vbLf & prefix_name & "截断点 Z 与坡口线 Z 不等 " & _badCornerZ.Count &
                        " 处（已照常落线，图上截断点另有三行高程标注）：")
        For i As Integer = 0 To Math.Min(_badCornerZ.Count, 30) - 1
            ed.WriteMessage(vbLf & "    " & _badCornerZ(i))
        Next
        If _badCornerZ.Count > 30 Then
            ed.WriteMessage(vbLf & "    ……其余 " & (_badCornerZ.Count - 30) & " 处省略")
        End If
    End Sub

''' <summary>
    ''' 截断点高程对齐：按 XY 找到坡口线对应的那一段（容差内），返回该处坡口线高程。
    ''' 找不到（点不落在坡口线上）返回 NaN，保留本位高程。
    ''' </summary>
    Private Shared Function ToeZAtPoint(toePts As List(Of Point2d), toeZ As Double(), x As Double, y As Double) As Double
        If toePts Is Nothing OrElse toeZ Is Nothing OrElse toePts.Count < 2 Then Return Double.NaN
        Dim best As Double = 0.05                 ' 0.05m 容差：Clipper 交点本来就在边界上，取个保险
        Dim bz As Double = Double.NaN
        For k As Integer = 0 To Math.Min(toePts.Count, toeZ.Length) - 2
            Dim x0 As Double = toePts(k).X, y0 As Double = toePts(k).Y
            Dim vx As Double = toePts(k + 1).X - x0, vy As Double = toePts(k + 1).Y - y0
            Dim len2 As Double = vx * vx + vy * vy
            Dim t As Double = If(len2 <= 1.0E-12, 0.0, ((x - x0) * vx + (y - y0) * vy) / len2)
            If t < 0.0 Then t = 0.0
            If t > 1.0 Then t = 1.0
            Dim dx As Double = x - (x0 + vx * t), dy As Double = y - (y0 + vy * t)
            Dim d As Double = Math.Sqrt(dx * dx + dy * dy)
            If d < best Then
                best = d
                bz = toeZ(k) + (toeZ(k + 1) - toeZ(k)) * t
            End If
        Next
        Return bz
    End Function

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
        If _planToeDt Is Nothing OrElse _planToeDt.Rows.Count = 0 Then Return res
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

    ''' <summary>
    ''' 命令 wftoe2d：按 dt坡口线 逐段（边坡 + 边坡内坡口线分段）画二维多段线，Z 恒为 0；
    ''' 图层 HW_地形剖切_坡口线、青色、全局宽度 0.2。
    ''' 命令栏逐段报：边坡名称、该边坡内的坡口线分段编号、坡口线三维长度（按 dt 坡口点链算）、
    ''' 平面长度（按刚画出的多段线量），两条长度之差即坡口线沿线的高差影响。
    ''' </summary>
    <CommandMethod("wftoe2d")>
    Public Sub DrawToePlan2d()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制边坡坡口线 wftoe2d")
        Dim segs As List(Of ToeSegment) = ToeSegments()
        If segs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "没有坡口线数据（dt坡口线 为空），请先运行 ⑥ 放坡（wftrimray3）。")
            Return
        End If
        Try
            Dim drawn As Integer = 0
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, TRIMRAY_TOE_LAYER, PLAN2D_ACI)
                For Each seg As ToeSegment In segs
                    If seg.Pts.Count < 2 Then Continue For
                    Dim pl As New Polyline(seg.Pts.Count)
                    For k As Integer = 0 To seg.Pts.Count - 1
                        pl.AddVertexAt(k, New Point2d(seg.Pts(k).X, seg.Pts(k).Y), 0.0, 0.0, 0.0)
                    Next
                    pl.Elevation = 0.0
                    pl.ConstantWidth = PLAN2D_WIDTH
                    pl.LayerId = lid
                    pl.ColorIndex = PLAN2D_ACI
                    btr.AppendEntity(pl)
                    tr.AddNewlyCreatedDBObject(pl, True)
                    ed.WriteMessage(vbLf & "    " & ToeSegLabel(seg) & "：三维长 " & ToeLen3d(seg.Pts).ToString("0.000") &
                                    " m、平面长 " & pl.Length.ToString("0.000") & " m（" & seg.Pts.Count & " 个坡口点）")
                    drawn += 1
                Next
                tr.Commit()
            End Using
            ed.WriteMessage(vbLf & prefix_name & "边坡坡口线 " & drawn & " 条，图层 " & TRIMRAY_TOE_LAYER &
                            "（青色、Z=0、宽度 " & PLAN2D_WIDTH & "）。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "绘制边坡坡口线出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>命令栏上的坡口线身份：边坡名称（缺名称时用边坡编号）+ 该边坡内的坡口线分段编号（0 起算）。</summary>
    Private Shared Function ToeSegLabel(seg As ToeSegment) As String
        Dim nm As String = If(String.IsNullOrEmpty(seg.Name), "边坡" & seg.GroupNo, seg.Name)
        Return nm & " 分段 " & seg.SegNo
    End Function

    ''' <summary>坡口线三维长度：沿 dt 坡口点链累加空间距离（含高差）。</summary>
    Private Shared Function ToeLen3d(pts As List(Of Point3d)) As Double
        Dim s As Double = 0.0
        For i As Integer = 1 To pts.Count - 1
            s += pts(i).DistanceTo(pts(i - 1))
        Next
        Return s
    End Function

    ''' <summary>
    ''' 命令 wfberm2d：按 dt_plan_line（类型 = 边坡 / 马道）逐条画二维多段线，节点取 dt_plan_node（按 LineNo 关联）。
    ''' 边坡线入 HW_地形剖切_边坡线、马道线入 HW_地形剖切_马道线，均为青色、Z=0、全局宽度 0.2。
    ''' 同一条线被截断成多段时，每段独立一条，与 dt_plan_line 的行一一对应。
    ''' 数据只在内存：跑过 ⑥ 放坡（wftrimray3）或「绘制马道」后表就有内容，不必先画三维线。
    ''' </summary>
    <CommandMethod("wfberm2d")>
    Public Sub DrawBermSlopePlan2d()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制边坡线与马道线 wfberm2d")
        If _planLinesDt Is Nothing OrElse _planLinesDt.Rows.Count = 0 OrElse
           _planNodesDt Is Nothing OrElse _planNodesDt.Rows.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "内存里没有 dt_plan_line / dt_plan_node，请先运行 ⑥ 放坡（wftrimray3）或「绘制马道」。")
            Return
        End If
        Try
            Dim nSlope As Integer = 0, nBerm As Integer = 0
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                Dim lidSlope As ObjectId = TextHelper.EnsureLayer(db, tr, SLOPE_LINE_LAYER, PLAN2D_ACI)
                Dim lidBerm As ObjectId = TextHelper.EnsureLayer(db, tr, BERM_LINE_LAYER, PLAN2D_ACI)
                Dim view As New DataView(_planLinesDt)
                view.Sort = "GroupNo, Ord, LineNo"
                For Each drv As DataRowView In view
                    Dim row As System.Data.DataRow = drv.Row
                    Dim kind As String = CStr(row("类型"))
                    Dim isSlope As Boolean = (kind = "边坡")
                    If Not isSlope AndAlso kind <> "马道" Then Continue For
                    Dim pts As List(Of Point2d) = PlanLinePts2d(CInt(row("LineNo")))
                    If pts.Count < 2 Then Continue For
                    Dim pl As New Polyline(pts.Count)
                    For k As Integer = 0 To pts.Count - 1
                        pl.AddVertexAt(k, pts(k), 0.0, 0.0, 0.0)
                    Next
                    pl.Elevation = 0.0
                    pl.ConstantWidth = PLAN2D_WIDTH
                    pl.LayerId = If(isSlope, lidSlope, lidBerm)
                    pl.ColorIndex = PLAN2D_ACI
                    btr.AppendEntity(pl)
                    tr.AddNewlyCreatedDBObject(pl, True)
                    If isSlope Then nSlope += 1 Else nBerm += 1
                Next
                tr.Commit()
            End Using
            ed.WriteMessage(vbLf & prefix_name & "边坡线 " & nSlope & " 条（" & SLOPE_LINE_LAYER & "）、马道线 " &
                            nBerm & " 条（" & BERM_LINE_LAYER & "），青色、Z=0、宽度 " & PLAN2D_WIDTH & "。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "绘制边坡线与马道线出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>按 LineNo 取一条线的节点（dt_plan_node，PtNo 升序，只取平面坐标）。
    ''' byZDesc=True 时按 Z 由高到低排（坡顶→坡脚），供示坡线朝向放坡方向用。</summary>
    Private Shared Function PlanLinePts2d(lineNo As Integer, Optional byZDesc As Boolean = False) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        If _planNodesDt Is Nothing Then Return res
        Dim rows As System.Data.DataRow() = _planNodesDt.Select("LineNo = " & lineNo, "PtNo")
        If byZDesc AndAlso rows.Length >= 2 AndAlso
           CDbl(rows(0)("Z")) < CDbl(rows(rows.Length - 1)("Z")) Then Array.Reverse(rows)
        For Each row As System.Data.DataRow In rows
            res.Add(New Point2d(CDbl(row("X")), CDbl(row("Y"))))
        Next
        Return res
    End Function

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
        If tag IsNot Nothing Then WritePlanTag(ent, tag, tr)
    End Sub

    ''' <summary>
    ''' 把 {GroupNo, Ord, Level, KindCode, IsFill, LineNo} 写成 XData。
    ''' 用 XDataHelper 统一口径（应用名 1001 + 整数 1070），与 HW_slope 的写入口径一致，
    ''' 不用 LispDataType 的枚举值直接当组码——那次在 ZWCAD 里 set_XData 直接 SEH 崩溃。
    ''' </summary>
    Private Shared Sub WritePlanTag(ent As Entity, tag As Integer(), tr As Transaction)
        XDataHelper.EnsureRegApp(ent.Database, tr, PLAN_XDATA_APP)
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
