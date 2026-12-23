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
    Private Shared ReadOnly LAYER_AXIS As String = app_name_simple & "_剖面_轴线"
    Private Shared ReadOnly LAYER_TICK As String = app_name_simple & "_剖面_刻度线"
    Private Shared ReadOnly LAYER_TEXT As String = app_name_simple & "_剖面_标注"
    Private Shared ReadOnly LAYER_GRID As String = app_name_simple & "_剖面_网格虚线"
    Private Shared ReadOnly LAYER_TICK_HALF As String = app_name_simple & "_剖面_半刻度线"
    Private Const LINE_ACI As Short = 4
    Private Const TEXT_ACI As Short = 7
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
                                   Optional designPts As IList(Of ProfilePoint) = Nothing)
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
            DrawCurve(btr, tr, idCurve, c.Points, ox, oy, globalWidth, sx, sy)
        Next
        DrawAxes(btr, tr, db, idAxis, idTick, idText, idGrid, idTickHalf, ox, oy, lenX * sx, plotMin * sy, plotMax * sy)
        ' 地面线（首条曲线）首末点高程：给图下备注另起一行标注起点/终点高程
        Dim ground As ProfileCurve = curves(0)
        Dim startElev As Double = Double.NaN, endElev As Double = Double.NaN
        If ground.Points IsNot Nothing AndAlso ground.Points.Count > 0 Then
            startElev = CDbl(ground.Points(0).Elev)
            endElev = CDbl(ground.Points(ground.Points.Count - 1).Elev)
        End If
        DrawSummary(btr, tr, db, ox, oy, plotMin * sy, maxStation, CDec(bounds(1) - bounds(0)),
                    "水平 1:" & scaleHoriz.ToString("0.#", CultureInfo.InvariantCulture) &
                    "，竖向 1:" & scaleVert.ToString("0.#", CultureInfo.InvariantCulture),
                    startElev, endElev, DesignEndElevs(designPts))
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

    ''' <summary>按图层绘制一条曲线；颜色随层（图层色由 EnsureLayer 按 Aci 设定），x/y 按比例系数换算（默认 1:1 图形单位）。</summary>
    Private Shared Sub DrawCurve(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                  profile As IList(Of ProfilePoint), ox As Double, oy As Double,
                                  Optional globalWidth As Double = 0.1,
                                  Optional sx As Double = 1.0,
                                  Optional sy As Double = 1.0)
        Dim pl As New Polyline()
        For i As Integer = 0 To profile.Count - 1
            Dim q As ProfilePoint = profile(i)
            pl.AddVertexAt(i, New Point2d(ox + CDbl(q.Station) * sx, oy + CDbl(q.Elev) * sy), 0.0, 0.0, 0.0)
        Next
        pl.Closed = False
        If globalWidth > 0.0 Then pl.ConstantWidth = globalWidth
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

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

    ''' <summary>图框下方起点处标注剖面长度、高差与出图比例（左对齐 x=0；比例备注可省略）；
    ''' 给地形线首末点高程时下一行标注，再给设计纵线首末点高程（designElevs = {起点Z, 终点Z}）时再下一行。</summary>
    Private Shared Sub DrawSummary(btr As BlockTableRecord, tr As Transaction, db As Database,
                                   ox As Double, oy As Double, baseElev As Double,
                                   length As Decimal, diff As Decimal,
                                   Optional scaleNote As String = "",
                                   Optional startElev As Double = Double.NaN,
                                   Optional endElev As Double = Double.NaN,
                                   Optional designElevs As Double() = Nothing)
        Dim summary As String = "剖面长度 " & Fmt(length) & " m，高差 " & Fmt(diff) & " m"
        If scaleNote <> "" Then summary &= "，比例 " & scaleNote
        Dim baseY As Double = oy + baseElev - TICK - TICK_DY - TICK_TEXT_H - 0.8
        Dim row As Integer = 0
        WriteSummaryRow(btr, tr, db, ox, baseY, row, summary)
        If Double.IsNaN(startElev) OrElse Double.IsNaN(endElev) Then Return
        row += 1
        WriteSummaryRow(btr, tr, db, ox, baseY, row,
                        "地形线起点高程 " & Fmt(CDec(startElev)) & " m，地形线终点高程 " & Fmt(CDec(endElev)) & " m")
        If designElevs Is Nothing OrElse designElevs.Length < 2 Then Return
        row += 1
        WriteSummaryRow(btr, tr, db, ox, baseY, row,
                        "设计纵线起点高程 " & Fmt(CDec(designElevs(0))) & " m，设计纵线终点高程 " & Fmt(CDec(designElevs(1))) & " m")
    End Sub

    ''' <summary>写图下备注的一行：row=0 为第一行，逐行按 SUMMARY_LINE_GAP 往下排，左对齐。</summary>
    Private Shared Sub WriteSummaryRow(btr As BlockTableRecord, tr As Transaction, db As Database,
                                       ox As Double, baseY As Double, row As Integer, text As String)
        Dim anchor As New Point3d(ox, baseY - TICK_TEXT_H * SUMMARY_LINE_GAP * row, 0)
        TextHelper.AddText(btr, tr, db, text, TICK_TEXT_H, anchor, 0.0,
                           TextHorizontalMode.TextLeft, TextVerticalMode.TextTop,
                           LAYER_TEXT, TEXT_ACI)
    End Sub

    ''' <summary>设计纵线首末点高程 {起点Z, 终点Z}；无设计点时返回 Nothing。</summary>
    Private Shared Function DesignEndElevs(pts As IList(Of ProfilePoint)) As Double()
        If pts Is Nothing OrElse pts.Count = 0 Then Return Nothing
        Return New Double() {CDbl(pts(0).Elev), CDbl(pts(pts.Count - 1).Elev)}
    End Function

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

    ''' <summary>剖面采样点：里程 + 高程。</summary>
    Public Structure ProfilePoint
        Public Station As Decimal
        Public Elev As Decimal
        Public Sub New(station As Decimal, elev As Decimal)
            Me.Station = station
            Me.Elev = elev
        End Sub
    End Structure

    ''' <summary>一条剖面曲线：采样点列 + 落图图层名与图层色（Aci/LineWeight 写入图层，实体颜色随层）。</summary>
    Public Structure ProfileCurve
        Public Points As IList(Of ProfilePoint)
        Public LayerName As String
        Public Aci As Short
        Public LineWeight As LineWeight
        Public Sub New(points As IList(Of ProfilePoint), layerName As String, aci As Short)
            Me.New(points, layerName, aci, LineWeight.ByLayer)
        End Sub
        Public Sub New(points As IList(Of ProfilePoint), layerName As String, aci As Short, lineWeight As LineWeight)
            Me.Points = points
            Me.LayerName = layerName
            Me.Aci = aci
            Me.LineWeight = lineWeight
        End Sub
    End Structure

End Class
