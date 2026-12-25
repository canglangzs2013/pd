Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 地形剖面独立绘图器：输入里程-高程剖面点列，即在模型空间绘制剖面图。
''' 不依赖地形数模（TerrainModel），可被任意外部流程复用。
''' 坐标系映射：图面 x = 里程(Station)，图面 y = 高程(Elev)，ox/oy 为剖面图左下角图纸坐标。
''' 颜色统一随层：所有绘制对象（曲线/网格/图框/刻度/文字）不写实体色，
''' 由各图层颜色（EnsureLayer 按 Aci 设定）统一控制，改图层色即可整层变色。
''' 比例：DrawProfiles 可选 scaleHoriz / scaleVert（分母，默认 1000 即现状 1:1 图形单位），
''' 图面尺寸 = 原尺寸 × 1000/比例分母，图下备注写出实际比例。
''' </summary>
Public Class SectionPlotter

    ' ===== 图层划分（命名规范：HW_模块_对象） =====
    Private Shared ReadOnly LAYER_GROUND As String = app_name_simple & "_剖面_地面线"
    ' ===== 剖面图两条主线的专用图层（对象类型写进 CUT_XDATA_APP 扩展数据） =====
    Private Shared ReadOnly LAYER_SEC_GROUND As String = app_name_simple & "_剖面图_剖面地形线"
    Private Shared ReadOnly LAYER_SEC_DESIGN As String = app_name_simple & "_剖面图_剖面设计纵线"
    ''' <summary>剖面图扩展数据（程序名 CUT_XDATA_APP）里的对象类型。</summary>
    Private Const OT_SEC_GROUND As String = "剖面地形线"
    Private Const OT_SEC_DESIGN As String = "剖面设计纵线"
    ''' <summary>剖面线 XData 逐节点写高程的节点数上限：单个实体 XData 上限 16KB，按每节点最多 16 字节估算并留余量，超过则改写压缩记法。</summary>
    Private Const XDATA_ELEV_MAX As Integer = 800
    ''' <summary>压缩记法标记串（第 2 个字段为它）：对象类型 + 标记 + 图面基准 oy + 竖向比例 sy，高程由节点图面 Y 反算。</summary>
    Private Const XDATA_GEOM_MARK As String = "GEOM"
    Private Const SEC_GROUND_ACI As Short = 4
    Private Const SEC_DESIGN_ACI As Short = 2
    Private Shared ReadOnly SEC_LW As LineWeight = LineWeight.LineWeight015
    Private Shared ReadOnly LAYER_AXIS As String = app_name_simple & "_剖面_轴线"
    Private Shared ReadOnly LAYER_TICK As String = app_name_simple & "_剖面_刻度线"
    Private Shared ReadOnly LAYER_TEXT As String = app_name_simple & "_剖面_标注"
    Private Shared ReadOnly LAYER_GRID As String = app_name_simple & "_剖面_网格虚线"
    Private Shared ReadOnly LAYER_TICK_HALF As String = app_name_simple & "_剖面_半刻度线"
    ''' <summary>图框下方两行注释专用图层。</summary>
    Private Shared ReadOnly LAYER_SUMMARY As String = app_name_simple & "_剖面图_注释"
    ''' <summary>图框上方正中桩号专用图层（默认黄色）。</summary>
    Private Shared ReadOnly LAYER_STATION As String = app_name_simple & "_剖面_桩号"
    ''' <summary>平面构造物位置标记分三个图层：竖线、名称、桩号；三者同色，默认红色，实体颜色随层。</summary>
    Private Shared ReadOnly LAYER_MARK_LINE As String = app_name_simple & "_剖面图_平面构造物_竖线"
    Private Shared ReadOnly LAYER_MARK_NAME As String = app_name_simple & "_剖面图_平面构造物_名字"
    Private Shared ReadOnly LAYER_MARK_STA As String = app_name_simple & "_剖面图_平面构造物_桩号"
    ''' <summary>平面构造物标记：竖线最短长度（地面线贴框顶时的兜底）、文字高度、图层色（洋红）。
    ''' 文字到竖线的可见净距按 0.15×字高，与桩号绘制一致。</summary>
    Private Const MARK_MIN_LEN As Double = 1.0
    Private Const MARK_TEXT_H As Double = 3.0
    Private Const MARK_ACI As Short = 6
    Private Const LINE_ACI As Short = 4
    Private Const TEXT_ACI As Short = 7
    ''' <summary>桩号文字颜色（2＝黄色）。</summary>
    Private Const STATION_ACI As Short = 2
    Private Const GRID_ACI As Short = 8

    ''' <summary>刻度文字默认高度。</summary>
    Private Const TICK_TEXT_H As Double = 3.0
    ''' <summary>刻度文字相对刻度线终点的偏移量：高程文字向 X 负方向、里程文字向 Y 负方向。</summary>
    Private Const TICK_DX As Double = 0.2
    Private Const TICK_DY As Double = 0.25
    ''' <summary>刻度线长度（图面单位）。</summary>
    Private Const TICK As Double = 1.0
    ''' <summary>图下备注两行之间的行距（字高的倍数）。</summary>
    Private Const SUMMARY_LINE_GAP As Double = 1.8
    ''' <summary>图下两行注释的字高（默认 2）。</summary>
    Private Const SUMMARY_TEXT_H As Double = 2.0
    ''' <summary>注释第 1 行与里程刻度数字之间的净空（m）。</summary>
    Private Const SUMMARY_GAP As Double = 2.0
    ''' <summary>图框上方正中注记的字高与离图框上边的间隙（间隙为字高倍数）。</summary>
    Private Const TOP_NOTE_H As Double = 4.0
    Private Const TOP_NOTE_GAP As Double = 1.2

    ''' <summary>背景网格虚线线型名与实体线型比例。</summary>
    Private Const GRID_LINETYPE As String = "DASHED2"
    Private Const GRID_LTSCALE As Double = 10.0

    ''' <summary>横轴里程刻度步长上限（m）。</summary>
    Private Const MAX_STEP_X As Double = 50.0
    ''' <summary>横轴里程刻度步长下限（m）：量程很小时步长不小于该值，避免刻度过密。</summary>
    Private Const MIN_STEP_X As Integer = 5
    ''' <summary>纵轴高程刻度步长下限（m）。</summary>
    Private Const MIN_STEP_Y As Integer = 10

    ''' <summary>高程方向上下留白比例（相对高程起伏）。</summary>
    Private Const PAD_RATIO As Double = 0.10

    ''' <summary>
    ''' 绘制多曲线剖面：背景网格、各曲线、坐标轴刻度与注记。
    ''' 图框/网格/刻度的 x、y 轴范围按全部曲线点的综合最大最小值确定。
    ''' 复用调用方事务与块表记录，不自行开事务。
    ''' </summary>
    Public Shared Sub DrawProfiles(tr As Transaction, db As Database, btr As BlockTableRecord,
                                   curves As IList(Of ProfileCurve), ox As Double, oy As Double,
                                   Optional globalWidth As Double = 0.1,
                                   Optional scaleHoriz As Double = 1000.0,
                                   Optional scaleVert As Double = 1000.0,
                                   Optional topNote As String = "",
                                   Optional markers As IList(Of SectionMarker) = Nothing)
        If curves Is Nothing OrElse curves.Count = 0 Then Return
        Dim sx As Double = 1.0 / Math.Max(scaleHoriz, 1.0) * 1000.0
        Dim sy As Double = 1.0 / Math.Max(scaleVert, 1.0) * 1000.0

        ' 遍历全部曲线，求综合里程范围；高程范围（含上下留白）由 ElevBounds 统一给出
        Dim maxStation As Decimal = 0
        Dim hasPoint As Boolean = False
        For Each c As ProfileCurve In curves
            If c.Points Is Nothing Then Continue For
            For Each q As ProfilePoint In c.Points
                hasPoint = True
                If q.Station > maxStation Then maxStation = q.Station
            Next
        Next
        If Not hasPoint Then Return

        Dim bounds As Double() = ElevBounds(curves)
        Dim plotMin As Double = bounds(2)
        Dim plotMax As Double = bounds(3)
        Dim lenX As Double = CDbl(maxStation)

        Dim idAxis As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_AXIS, LINE_ACI)
        Dim idTick As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_TICK, LINE_ACI)
        Dim idText As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_TEXT, TEXT_ACI)
        Dim idGrid As ObjectId = EnsureDashedLayer(db, tr, LAYER_GRID, GRID_ACI)
        Dim idTickHalf As ObjectId = EnsureDashedLayer(db, tr, LAYER_TICK_HALF, LINE_ACI)

        DrawGrid(btr, tr, idGrid, ox, oy, lenX * sx, plotMin * sy, plotMax * sy)
        For Each c As ProfileCurve In curves
            If c.Points Is Nothing OrElse c.Points.Count = 0 Then Continue For
            ' 颜色统一随层：Aci/LineWeight 只用于设定图层属性（EnsureLayer），实体不写颜色
            Dim idCurve As ObjectId = TextHelper.EnsureLayer(db, tr, c.LayerName, c.Aci, c.LineWeight)
            DrawCurve(btr, tr, db, idCurve, c.Points, ox, oy, globalWidth, sx, sy, c.XDataKind)
        Next
        DrawAxes(btr, tr, db, idAxis, idTick, idText, idGrid, idTickHalf, ox, oy, lenX * sx, plotMin * sy, plotMax * sy)
        ' 平面构造物位置标记：在曲线之后画，压在坡面线之上
        DrawMarkers(btr, tr, db, markers, curves, ox, oy, sx, sy, plotMin, plotMax, lenX)
        ' 图框上方正中注记（横断面的桩号）：水平居中、贴着图框上边留一个间隙，落 HW_剖面_桩号 图层
        If topNote <> "" Then
            TextHelper.AddText(btr, tr, db, topNote, TOP_NOTE_H,
                               New Point3d(ox + lenX * sx / 2.0, oy + plotMax * sy + TOP_NOTE_GAP * TOP_NOTE_H, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom,
                               LAYER_STATION, STATION_ACI)
        End If
        ' 图下两行注记：第 1 行出图比例，第 2 行剖面长度与高差
        DrawSummary(btr, tr, db, ox, oy, plotMin * sy, maxStation, CDec(bounds(1) - bounds(0)),
                    "水平 1:" & scaleHoriz.ToString("0.#", CultureInfo.InvariantCulture) &
                    "，竖向 1:" & scaleVert.ToString("0.#", CultureInfo.InvariantCulture))
    End Sub

    ''' <summary>单曲线剖面（兼容既有调用）：内部转单曲线组调用多曲线入口。</summary>
    Public Shared Sub DrawProfile(tr As Transaction, db As Database, btr As BlockTableRecord,
                                   profile As IList(Of ProfilePoint), ox As Double, oy As Double)
        If profile Is Nothing OrElse profile.Count < 2 Then Return
        Dim one As New List(Of ProfileCurve)()
        one.Add(MakeGroundCurve(profile))
        DrawProfiles(tr, db, btr, one, ox, oy)
    End Sub

    ''' <summary>
    ''' 构造「地面线」剖面曲线（图层/配色与单曲线入口一致）：供调用方与其它曲线（如设计纵线）
    ''' 合并后一次性交给 DrawProfiles，共用同一图框、网格与刻度。
    ''' </summary>
    Public Shared Function MakeGroundCurve(profile As IList(Of ProfilePoint)) As ProfileCurve
        Return New ProfileCurve(profile, LAYER_GROUND, LINE_ACI)
    End Function

    ''' <summary>
    ''' 构造剖面图主线（地形线 / 设计纵线）：图层按对象类型定（地形线青、设计纵线黄），
    ''' 图层色与线宽 0.15 由 EnsureLayer 写入，实体颜色随层；出图时把各节点高程依次写进
    ''' CUT_XDATA_APP 扩展数据（第 1 个字段=对象类型，其后各字段=该节点高程；节点过多时改记压缩格式），供按名回读。
    ''' </summary>
    Public Shared Function MakeSectionCurve(profile As IList(Of ProfilePoint), kind As String) As ProfileCurve
        Dim isDesign As Boolean = (kind = OT_SEC_DESIGN)
        Return New ProfileCurve(profile,
                                If(isDesign, LAYER_SEC_DESIGN, LAYER_SEC_GROUND),
                                If(isDesign, SEC_DESIGN_ACI, SEC_GROUND_ACI),
                                SEC_LW, kind)
    End Function

    ''' <summary>剖面地形线的对象类型常量（扩展数据第 1 个字段）。</summary>
    Public Shared ReadOnly Property SectionGroundKind As String
        Get
            Return OT_SEC_GROUND
        End Get
    End Property

    ''' <summary>剖面设计纵线的对象类型常量（扩展数据第 1 个字段）。</summary>
    Public Shared ReadOnly Property SectionDesignKind As String
        Get
            Return OT_SEC_DESIGN
        End Get
    End Property

    ''' <summary>
    ''' 读剖面线（剖面地形线/剖面设计纵线）的逐节点高程，个数与实体顶点数一致；不是这两类线、数据不全返回 Nothing。
    ''' 兼容两种记法：逐点实数（节点不超过 XDATA_ELEV_MAX）；[对象类型, GEOM, 图面基准 oy, 竖向比例 sy]（超过时），
    ''' 压缩记法的高程按节点图面 Y 反算：高程 = (Y - oy) / sy。供标注剖面高程、纵线表等按同一口径回读。
    ''' </summary>
    Public Shared Function ReadSectionElevs(ent As Entity) As List(Of Double)
        Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, Command_SweepSlope.CUT_XDATA_APP)
        If vals Is Nothing OrElse vals.Count < 2 Then Return Nothing
        If vals(0).TypeCode <> DxfCode.ExtendedDataAsciiString Then Return Nothing
        Dim name As String = CStr(vals(0).Value)
        If name <> OT_SEC_GROUND AndAlso name <> OT_SEC_DESIGN Then Return Nothing

        Dim ys As New List(Of Double)()
        Dim pl As Polyline = TryCast(ent, Polyline)
        If pl IsNot Nothing Then
            For i As Integer = 0 To pl.NumberOfVertices - 1
                ys.Add(pl.GetPoint2dAt(i).Y)
            Next
        Else
            Dim pts As New Point3dCollection()
            ent.GetStretchPoints(pts)   ' 二维多段线取顶点
            For i As Integer = 0 To pts.Count - 1
                ys.Add(pts(i).Y)
            Next
        End If
        If ys.Count < 2 Then Return Nothing

        Dim elevs As New List(Of Double)()
        If vals(1).TypeCode = DxfCode.ExtendedDataAsciiString Then
            ' 压缩记法：节点太多写不下逐点高程，按图面基准与竖向比例反算
            If CStr(vals(1).Value) <> XDATA_GEOM_MARK OrElse vals.Count <> 4 Then Return Nothing
            If vals(2).TypeCode <> DxfCode.ExtendedDataReal OrElse vals(3).TypeCode <> DxfCode.ExtendedDataReal Then Return Nothing
            Dim baseY As Double = CDbl(vals(2).Value), sy As Double = CDbl(vals(3).Value)
            If sy <= 0.0 Then Return Nothing
            For Each y As Double In ys
                elevs.Add((y - baseY) / sy)
            Next
        Else
            For i As Integer = 1 To vals.Count - 1
                If vals(i).TypeCode <> DxfCode.ExtendedDataReal Then Return Nothing
                elevs.Add(CDbl(vals(i).Value))
            Next
            If elevs.Count <> ys.Count Then Return Nothing
        End If
        Return elevs
    End Function

    ''' <summary>
    ''' 曲线组的高程范围：{最低高程, 最高高程, 图框下边, 图框上边}，后两者按 PAD_RATIO 上下留白。
    ''' 调用方落图前用它把「点取点」对到图框下边（oy = 点取点 Y - 图框下边）；无任何点返回 {0,0,0,0}。
    ''' </summary>
    Public Shared Function ElevBounds(curves As IList(Of ProfileCurve)) As Double()
        Dim minElev As Decimal = Decimal.MaxValue
        Dim maxElev As Decimal = Decimal.MinValue
        Dim hasPoint As Boolean = False
        For Each c As ProfileCurve In curves
            If c.Points Is Nothing Then Continue For
            For Each q As ProfilePoint In c.Points
                hasPoint = True
                If q.Elev < minElev Then minElev = q.Elev
                If q.Elev > maxElev Then maxElev = q.Elev
            Next
        Next
        If Not hasPoint Then Return New Double() {0.0, 0.0, 0.0, 0.0}
        Dim rangeY As Double = CDbl(maxElev - minElev)
        Dim pad As Double = If(rangeY > 1.0E-9, rangeY * PAD_RATIO, 1.0)
        Return New Double() {CDbl(minElev), CDbl(maxElev), CDbl(minElev) - pad, CDbl(maxElev) + pad}
    End Function

    ''' <summary>绘制浅灰背景网格：纵向里程线 + 横向高程线。</summary>
    Private Shared Sub DrawGrid(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                 ox As Double, oy As Double, lenX As Double, plotMin As Double, plotMax As Double)
        Dim stepX As Integer = Math.Max(MIN_STEP_X, Math.Min(CInt(MAX_STEP_X), NiceStepInteger(Math.Max(lenX, 1.0))))
        Dim stepY As Integer = Math.Max(MIN_STEP_Y, Math.Min(50, NiceStepInteger(Math.Max(plotMax - plotMin, 1.0))))

        ' 纵向里程网格线：跳过起点 x=0（图框左边界已有实线），自第一个主间隔起画
        Dim x As Double = stepX
        Do While x <= lenX + 1.0E-6
            DrawGridLine(btr, tr, layerId, New Point3d(ox + x, oy + plotMin, 0), New Point3d(ox + x, oy + plotMax, 0))
            x += stepX
        Loop

        Dim y As Double = Math.Ceiling(plotMin / stepY) * stepY
        Do While y <= plotMax + 1.0E-6
            DrawGridLine(btr, tr, layerId, New Point3d(ox, oy + y, 0), New Point3d(ox + lenX, oy + y, 0))
            y += stepY
        Loop
    End Sub

    ''' <summary>按图层绘制一条曲线；颜色随层（图层色由 EnsureLayer 按 Aci 设定），x/y 按比例系数换算（默认 1:1 图形单位）。
    ''' 曲线上带对象类型时写 CUT_XDATA_APP 扩展数据：第一个字段对象类型，其后每个节点一个高程（节点过多时改记压缩格式，见 ReadSectionElevs）。</summary>
    Private Shared Sub DrawCurve(btr As BlockTableRecord, tr As Transaction, db As Database, layerId As ObjectId,
                                  profile As IList(Of ProfilePoint), ox As Double, oy As Double,
                                  Optional globalWidth As Double = 0.1,
                                  Optional sx As Double = 1.0,
                                  Optional sy As Double = 1.0,
                                  Optional xdataKind As String = "")
        Dim pl As New Polyline()
        For i As Integer = 0 To profile.Count - 1
            Dim q As ProfilePoint = profile(i)
            pl.AddVertexAt(i, New Point2d(ox + CDbl(q.Station) * sx, oy + CDbl(q.Elev) * sy), 0.0, 0.0, 0.0)
        Next
        pl.Closed = False
        ' 剖面地形线/设计纵线不写多段线宽度，线宽交给图层线宽（0.15）
        If globalWidth > 0.0 AndAlso xdataKind = "" Then pl.ConstantWidth = globalWidth
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
        If xdataKind <> "" Then
            Dim app As String = Command_SweepSlope.CUT_XDATA_APP
            XDataHelper.EnsureRegApp(db, tr, app)
            Dim vals As New List(Of TypedValue) From {
                New TypedValue(DxfCode.ExtendedDataAsciiString, xdataKind)}
            If profile.Count <= XDATA_ELEV_MAX Then
                For Each q As ProfilePoint In profile
                    vals.Add(New TypedValue(DxfCode.ExtendedDataReal, CDbl(q.Elev)))
                Next
            Else
                ' 节点太多逐点高程会超 XData 上限：改记图面基准 oy 与竖向比例 sy，回读时按节点图面 Y 反算
                vals.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, XDATA_GEOM_MARK))
                vals.Add(New TypedValue(DxfCode.ExtendedDataReal, oy))
                vals.Add(New TypedValue(DxfCode.ExtendedDataReal, sy))
            End If
            XDataHelper.Write(pl, app, vals.ToArray())
        End If
    End Sub

    ''' <summary>
    ''' 画平面构造物/设计纵线位置标记：每处在里程对应位置画一根竖线，起点取图框最上（Y 最大值），自上往下画到地面线。
    ''' 名称、桩号竖排写在竖线上端两侧，旋转 270°（字头朝右、自上往下读），起点均为竖线上端：
    ''' 名称在竖线右侧、底边对齐(TextBottom)向右展开，桩号在竖线左侧、顶边对齐(TextTop)向左展开，
    ''' 两者最近可见边到竖线的净距均为 0.15×字高（与桩号绘制偏移比例一致），两侧对称。
    ''' 该里程没有地面线（数模外）时，竖线画到图框下边。
    ''' </summary>
    Private Shared Sub DrawMarkers(btr As BlockTableRecord, tr As Transaction, db As Database,
                                   markers As IList(Of SectionMarker), curves As IList(Of ProfileCurve),
                                   ox As Double, oy As Double, sx As Double, sy As Double,
                                   plotMin As Double, plotMax As Double, maxStation As Double)
        If markers Is Nothing OrElse markers.Count = 0 Then Return
        ' 竖线 / 名称 / 桩号各一层，层色统一洋红（每次出图都刷新回 MARK_ACI），实体随层
        TextHelper.EnsureLayer(db, tr, LAYER_MARK_LINE, MARK_ACI)
        TextHelper.EnsureLayer(db, tr, LAYER_MARK_NAME, MARK_ACI)
        TextHelper.EnsureLayer(db, tr, LAYER_MARK_STA, MARK_ACI)
        Dim yTop As Double = oy + plotMax * sy
        For Each m As SectionMarker In markers
            Dim px As Double = ox + CDbl(m.Station) * sx
            If px < ox - 1.0E-6 OrElse px > ox + maxStation * sx + 1.0E-6 Then Continue For
            Dim gz As Double = GroundElevAt(curves, m.Station)
            Dim y0 As Double
            If m.UseBaseElev Then
                y0 = oy + m.BaseElev * sy
            Else
                y0 = If(Double.IsNaN(gz), oy + plotMin * sy, oy + gz * sy)
            End If
            Dim y1 As Double = If(m.UseTopElev, oy + m.TopElev * sy, yTop)
            If y1 < y0 Then
                Dim tmp As Double = y0 : y0 = y1 : y1 = tmp
            End If
            If y1 - y0 < MARK_MIN_LEN Then y0 = y1 - MARK_MIN_LEN
            ' 竖线自上而下画，桩号在左、名称在右，净距与对齐由通用竖向桩号函数统一处理
            StationHelper.DrawVerticalStationMark(btr, tr, db, New Point3d(px, y1, 0), y0, m.Station,
                MARK_TEXT_H, LAYER_MARK_LINE, LAYER_MARK_STA,
                lineWidth:=0.0, lineAci:=MARK_ACI, textAci:=MARK_ACI,
                noteText:=m.Name, noteLayer:=LAYER_MARK_NAME, noteAci:=MARK_ACI)
        Next
    End Sub

    ''' <summary>地面线在该里程的高程：在各地面线曲线中按里程线性插值；该里程无地面线返回 NaN。</summary>
    Private Shared Function GroundElevAt(curves As IList(Of ProfileCurve), sta As Decimal) As Double
        For Each c As ProfileCurve In curves
            If c.LayerName <> LAYER_GROUND OrElse c.Points Is Nothing Then Continue For
            Dim pts As IList(Of ProfilePoint) = c.Points
            For i As Integer = 0 To pts.Count - 2
                Dim s0 As Decimal = pts(i).Station, s1 As Decimal = pts(i + 1).Station
                If sta >= s0 AndAlso sta <= s1 Then
                    Dim w As Double = CDbl(s1 - s0)
                    If w <= 1.0E-9 Then Return CDbl(pts(i).Elev)
                    Return CDbl(pts(i).Elev) + (CDbl(pts(i + 1).Elev) - CDbl(pts(i).Elev)) * CDbl(sta - s0) / w
                End If
            Next
        Next
        Return Double.NaN
    End Function

    ''' <summary>绘制水平里程轴、竖向高程轴及刻度短线与注记。两轴刻度模式统一：主间隔实线刻度+文字，中点虚线半刻度不注记。</summary>
    Private Shared Sub DrawAxes(btr As BlockTableRecord, tr As Transaction, db As Database,
                                axisId As ObjectId, tickId As ObjectId, textId As ObjectId, gridId As ObjectId,
                                tickHalfId As ObjectId,
                                ox As Double, oy As Double,
                                maxStation As Double, minElev As Double, maxElev As Double)
        ' 图框：底、左、上、右
        DrawLine(btr, tr, axisId, New Point3d(ox, oy + minElev, 0), New Point3d(ox + maxStation, oy + minElev, 0))
        DrawLine(btr, tr, axisId, New Point3d(ox, oy + minElev, 0), New Point3d(ox, oy + maxElev, 0))
        DrawLine(btr, tr, axisId, New Point3d(ox, oy + maxElev, 0), New Point3d(ox + maxStation, oy + maxElev, 0))
        DrawLine(btr, tr, axisId, New Point3d(ox + maxStation, oy + minElev, 0), New Point3d(ox + maxStation, oy + maxElev, 0))

        ' 水平里程刻度：主刻度线自 x 轴向下画；文字中上对齐，锚点为刻度线终点并向 Y 负方向偏移 0.1
        Dim stepX As Integer = Math.Max(MIN_STEP_X, Math.Min(CInt(MAX_STEP_X), NiceStepInteger(Math.Max(maxStation, 1.0))))
        Dim x As Double = 0.0
        Do While x <= maxStation + 1.0E-6
            Dim px As Double = ox + x
            DrawTickPolyline(btr, tr, tickId, New Point3d(px, oy + minElev, 0), New Point3d(px, oy + minElev - TICK, 0))
            TextHelper.AddText(btr, tr, db, Fmt(CDec(x)), TICK_TEXT_H,
                               New Point3d(px, oy + minElev - TICK - TICK_DY, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextTop,
                               LAYER_TEXT, TEXT_ACI)
            x += stepX
        Loop

        ' 里程半刻度：主间隔中点处只画虚线刻度线，不标注文字（如间隔 50，则 25、75… 处画线）
        Dim halfX As Double = stepX / 2.0
        Do While halfX <= maxStation + 1.0E-6
            Dim ph As Double = ox + halfX
            DrawGridLine(btr, tr, tickHalfId, New Point3d(ph, oy + minElev, 0), New Point3d(ph, oy + minElev - TICK, 0))
            halfX += stepX
        Loop

        ' 竖向高程刻度：主间隔实线刻度+文字；中点半刻度与主刻度同款实线、不注记；文字右中对齐，锚点为刻度线终点并向 X 负方向偏移 0.2
        Dim stepY As Integer = Math.Max(MIN_STEP_Y, Math.Min(50, NiceStepInteger(Math.Max(maxElev - minElev, 1.0))))
        Dim mainStepY As Double = stepY * 2.0
        Dim y As Double = Math.Ceiling(minElev / mainStepY) * mainStepY
        Do While y <= maxElev + 1.0E-6
            Dim py As Double = oy + y
            DrawTickPolyline(btr, tr, tickId, New Point3d(ox, py, 0), New Point3d(ox - TICK, py, 0))
            TextHelper.AddText(btr, tr, db, Fmt(CDec(y)), TICK_TEXT_H,
                               New Point3d(ox - TICK - TICK_DX, py, 0), 0.0,
                               TextHorizontalMode.TextRight, TextVerticalMode.TextVerticalMid,
                               LAYER_TEXT, TEXT_ACI)

            Dim halfY As Double = y + mainStepY / 2.0
            If halfY <= maxElev + 1.0E-6 Then
                Dim ph As Double = oy + halfY
                DrawTickPolyline(btr, tr, tickId, New Point3d(ox, ph, 0), New Point3d(ox - TICK, ph, 0))
            End If
            y += mainStepY
        Loop
    End Sub

    ''' <summary>图框下方起点处两行注记（左对齐 x=0，图层 HW_剖面图_注释）：第 1 行出图比例，第 2 行剖面长度与高差。</summary>
    Private Shared Sub DrawSummary(btr As BlockTableRecord, tr As Transaction, db As Database,
                                   ox As Double, oy As Double, baseElev As Double,
                                   length As Decimal, diff As Decimal, scaleNote As String)
        ' 第 1 行夹在里程刻度数字下方：刻度数字自 TICK_DY 处向下约占 TICK_TEXT_H，再留 SUMMARY_GAP 净空
        Dim baseY As Double = oy + baseElev - TICK - TICK_DY - TICK_TEXT_H - SUMMARY_GAP
        WriteSummaryRow(btr, tr, db, ox, baseY, 0, scaleNote)
        WriteSummaryRow(btr, tr, db, ox, baseY, 1,
                        "剖面长度 " & Fmt(length) & " m，高差 " & Fmt(diff) & " m")
    End Sub

    ''' <summary>写图下注释的一行：row=0 为第一行，逐行按 SUMMARY_LINE_GAP 往下排，左对齐。</summary>
    Private Shared Sub WriteSummaryRow(btr As BlockTableRecord, tr As Transaction, db As Database,
                                       ox As Double, baseY As Double, row As Integer, text As String)
        Dim anchor As New Point3d(ox, baseY - SUMMARY_TEXT_H * SUMMARY_LINE_GAP * row, 0)
        TextHelper.AddText(btr, tr, db, text, SUMMARY_TEXT_H, anchor, 0.0,
                           TextHorizontalMode.TextLeft, TextVerticalMode.TextTop,
                           LAYER_SUMMARY, TEXT_ACI)
    End Sub

    ''' <summary>画一条浅灰网格线（线型随虚线图层 DASHED2，实体线型比例 10.0）。</summary>
    Private Shared Sub DrawGridLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                     p1 As Point3d, p2 As Point3d)
        Dim ln As New Line(p1, p2)
        ln.LayerId = layerId
        ln.LinetypeScale = GRID_LTSCALE
        btr.AppendEntity(ln)
        tr.AddNewlyCreatedDBObject(ln, True)
    End Sub

    ''' <summary>画一条直线实体并入库。</summary>
    Private Shared Sub DrawLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                p1 As Point3d, p2 As Point3d)
        Dim ln As New Line(p1, p2)
        ln.LayerId = layerId
        btr.AppendEntity(ln)
        tr.AddNewlyCreatedDBObject(ln, True)
    End Sub

    ''' <summary>确保虚线图层存在，并把 DASHED2 线型挂到该图层；返回图层 ObjectId。</summary>
    Private Shared Function EnsureDashedLayer(db As Database, tr As Transaction, layerName As String, aciIndex As Short) As ObjectId
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, layerName, aciIndex)
        Dim ltId As ObjectId = EnsureDashedLinetype(db, tr)
        If Not ltId.IsNull Then
            Dim rec As LayerTableRecord = CType(tr.GetObject(layerId, OpenMode.ForWrite), LayerTableRecord)
            rec.LinetypeObjectId = ltId
        End If
        Return layerId
    End Function

    ''' <summary>确保 DASHED2 线型已加载到当前图纸；失败返回 Null。</summary>
    Private Shared Function EnsureDashedLinetype(db As Database, tr As Transaction) As ObjectId
        Dim ltTable As LinetypeTable = CType(tr.GetObject(db.LinetypeTableId, OpenMode.ForRead), LinetypeTable)
        If ltTable.Has(GRID_LINETYPE) Then Return ltTable(GRID_LINETYPE)

        Dim candidates As String() = {
            "C:\Program Files\ZWSOFT\ZWCAD\UserDataCache\zh-CN\Support\zwcad.lin",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZWSOFT\ZWCAD\2025\zh-CN\Support\zwcad.lin"),
            "zwcad.lin",
            "zwcadiso.lin",
            "acad.lin",
            "acadiso.lin"}
        For Each linPath As String In candidates
            If String.IsNullOrEmpty(linPath) Then Continue For
            ' 绝对路径须存在；不带路径的文件名交给 CAD 在支持路径中查找
            If Path.IsPathRooted(linPath) AndAlso Not File.Exists(linPath) Then Continue For
            Try
                db.LoadLineTypeFile(GRID_LINETYPE, linPath)
            Catch
            End Try
            If ltTable.Has(GRID_LINETYPE) Then Exit For
        Next

        If ltTable.Has(GRID_LINETYPE) Then Return ltTable(GRID_LINETYPE)
        ' DASHED2 加载失败时退回 DASHED，避免网格退化为连续实线
        If ltTable.Has("DASHED") Then Return ltTable("DASHED")
        Return ObjectId.Null
    End Function

    ''' <summary>画一条两点多段线（刻度线）并入库。</summary>
    Private Shared Sub DrawTickPolyline(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                        p1 As Point3d, p2 As Point3d)
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(p1.X, p1.Y), 0.0, 0.0, 0.0)
        pl.AddVertexAt(1, New Point2d(p2.X, p2.Y), 0.0, 0.0, 0.0)
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>按量程选取整齐整数刻度步长（1/2/5×10^n），目标刻度数约 8 个。</summary>
    Private Shared Function NiceStepInteger(range As Double) As Integer
        If range <= 0 Then Return 1
        Dim raw As Double = range / 8.0
        Dim mag As Double = Math.Pow(10.0, Math.Floor(Math.Log10(raw)))
        Dim norm As Double = raw / mag
        Dim mult As Double = 1.0
        If norm < 1.5 Then
            mult = 1.0
        ElseIf norm < 3.0 Then
            mult = 2.0
        ElseIf norm < 7.0 Then
            mult = 5.0
        Else
            mult = 10.0
        End If
        Return CInt(mult * mag)
    End Function

    Private Shared Function Fmt(v As Decimal) As String
        Return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
    End Function

    ''' <summary>剖面图上的位置标记：沿剖线的里程 + 名称（平面构造物用），由 DrawMarkers 画成竖线加竖排文字。</summary>
    Public Structure SectionMarker
        Public Station As Decimal
        Public Name As String
        ''' <summary>True 时竖线起点改用 BaseElev（设计高程/坡口高程），不再沿地面线取点。</summary>
        Public UseBaseElev As Boolean
        Public BaseElev As Double
        ''' <summary>True 时竖线上端用 TopElev；用在横坡棱线这类只画到指定高程的标记。</summary>
        Public UseTopElev As Boolean
        Public TopElev As Double
    End Structure

    ''' <summary>剖面采样点：里程 + 高程；Kind 记该点由哪类线切出来（轮廓/坡口线/马道线/边坡线/设计纵线，空=其它）；
    ''' ToeGroup 是坡口点的归属边坡编号（0=坡口线没写边坡编号），供「不同边坡的坡口线之间不连线」判定。</summary>
    Public Structure ProfilePoint
        Public Station As Decimal
        Public Elev As Decimal
        Public Kind As String
        Public ToeGroup As Integer
        Public Sub New(station As Decimal, elev As Decimal)
            Me.Station = station
            Me.Elev = elev
        End Sub
        Public Sub New(station As Decimal, elev As Decimal, kind As String, Optional toeGroup As Integer = 0)
            Me.Station = station
            Me.Elev = elev
            Me.Kind = kind
            Me.ToeGroup = toeGroup
        End Sub
    End Structure

    ''' <summary>一条剖面曲线：采样点列 + 落图图层名与图层色（Aci/LineWeight 写入图层，实体颜色随层）。</summary>
    Public Structure ProfileCurve
        Public Points As IList(Of ProfilePoint)
        Public LayerName As String
        Public Aci As Short
        Public LineWeight As LineWeight
        ''' <summary>非空时按该对象类型写 CUT_XDATA_APP 扩展数据：节点不多时各节点高程依次追加在后面，节点过多时改记压缩格式。</summary>
        Public XDataKind As String
        Public Sub New(points As IList(Of ProfilePoint), layerName As String, aci As Short)
            Me.New(points, layerName, aci, LineWeight.ByLayer, "")
        End Sub
        Public Sub New(points As IList(Of ProfilePoint), layerName As String, aci As Short, lineWeight As LineWeight)
            Me.New(points, layerName, aci, lineWeight, "")
        End Sub
        Public Sub New(points As IList(Of ProfilePoint), layerName As String, aci As Short,
                       lineWeight As LineWeight, xdataKind As String)
            Me.Points = points
            Me.LayerName = layerName
            Me.Aci = aci
            Me.LineWeight = lineWeight
            Me.XDataKind = xdataKind
        End Sub
    End Structure

End Class
