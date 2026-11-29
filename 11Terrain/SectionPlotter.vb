Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Colors

''' <summary>
''' 地形剖面独立绘图器：输入里程-高程剖面点列，即在模型空间绘制剖面图。
''' 不依赖地形数模（TerrainModel），可被任意外部流程复用。
''' 坐标系映射：图面 x = 里程(Station)，图面 y = 高程(Elev)，ox/oy 为剖面图左下角图纸坐标。
''' </summary>
Public Class SectionPlotter

    Private Const SECTION_LAYER As String = "HW_地形剖面"
    Private Const LINE_ACI As Short = 4
    Private Const GRID_ACI As Short = 8

    ''' <summary>刻度文字默认高度。</summary>
    Private Const TICK_TEXT_H As Double = 3.0
    ''' <summary>刻度文字相对锚点的偏移量：X 方向（高程文字向 X 负方向）、Y 方向（里程文字向 Y 负方向）。</summary>
    Private Const TICK_DX As Double = 0.05
    Private Const TICK_DY As Double = 0.05
    Private Const TICK As Double = 0.3

    ''' <summary>横轴里程刻度步长上限（m）。</summary>
    Private Const MAX_STEP_X As Double = 50.0

    ''' <summary>高程方向上下留白比例（相对高程起伏）。</summary>
    Private Const PAD_RATIO As Double = 0.10

    ''' <summary>
    ''' 绘制剖面图：背景网格、地面线、坐标轴刻度与刻度注记。
    ''' 复用调用方事务与块表记录，不自行开事务。
    ''' </summary>
    Public Shared Sub DrawProfile(tr As Transaction, db As Database, btr As BlockTableRecord,
                                   profile As IList(Of ProfilePoint), ox As Double, oy As Double)
        If profile Is Nothing OrElse profile.Count < 2 Then Return

        Dim minElev As Decimal = profile(0).Elev
        Dim maxElev As Decimal = profile(0).Elev
        Dim maxStation As Decimal = profile(profile.Count - 1).Station
        For Each q As ProfilePoint In profile
            If q.Elev < minElev Then minElev = q.Elev
            If q.Elev > maxElev Then maxElev = q.Elev
        Next

        Dim rangeY As Double = CDbl(maxElev - minElev)
        Dim pad As Double = If(rangeY > 1.0E-9, rangeY * PAD_RATIO, 1.0)
        Dim plotMin As Double = CDbl(minElev) - pad
        Dim plotMax As Double = CDbl(maxElev) + pad
        Dim lenX As Double = CDbl(maxStation)
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, SECTION_LAYER, LINE_ACI)

        DrawGrid(btr, tr, layerId, ox, oy, lenX, plotMin, plotMax)
        DrawGround(btr, tr, layerId, profile, ox, oy)
        DrawAxes(btr, tr, db, layerId, ox, oy, lenX, plotMin, plotMax)
    End Sub

    ''' <summary>绘制浅灰背景网格：纵向里程线 + 横向高程线。</summary>
    Private Shared Sub DrawGrid(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                 ox As Double, oy As Double, lenX As Double, plotMin As Double, plotMax As Double)
        Dim stepX As Integer = Math.Min(CInt(MAX_STEP_X), NiceStepInteger(Math.Max(lenX, 1.0)))
        Dim stepY As Integer = NiceStepInteger(Math.Max(plotMax - plotMin, 1.0))

        Dim x As Double = 0.0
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

    ''' <summary>绘制青色地面线。</summary>
    Private Shared Sub DrawGround(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                   profile As IList(Of ProfilePoint), ox As Double, oy As Double)
        Dim pl As New Polyline()
        For i As Integer = 0 To profile.Count - 1
            Dim q As ProfilePoint = profile(i)
            pl.AddVertexAt(i, New Point2d(ox + CDbl(q.Station), oy + CDbl(q.Elev)), 0.0, 0.0, 0.0)
        Next
        pl.Closed = False
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>绘制水平里程轴、竖向高程轴及刻度短线与注记。</summary>
    Private Shared Sub DrawAxes(btr As BlockTableRecord, tr As Transaction, db As Database,
                                layerId As ObjectId, ox As Double, oy As Double,
                                maxStation As Double, minElev As Double, maxElev As Double)
        ' 图框：底、左、上、右
        DrawLine(btr, tr, layerId, New Point3d(ox, oy + minElev, 0), New Point3d(ox + maxStation, oy + minElev, 0))
        DrawLine(btr, tr, layerId, New Point3d(ox, oy + minElev, 0), New Point3d(ox, oy + maxElev, 0))
        DrawLine(btr, tr, layerId, New Point3d(ox, oy + maxElev, 0), New Point3d(ox + maxStation, oy + maxElev, 0))
        DrawLine(btr, tr, layerId, New Point3d(ox + maxStation, oy + minElev, 0), New Point3d(ox + maxStation, oy + maxElev, 0))

        ' 水平里程刻度：步长按里程长度取整数；文字中上对齐，向 Y 负方向偏移 0.05
        Dim stepX As Integer = Math.Min(CInt(MAX_STEP_X), NiceStepInteger(Math.Max(maxStation, 1.0)))
        Dim x As Double = 0.0
        Do While x <= maxStation + 1.0E-6
            Dim px As Double = ox + x
            DrawLine(btr, tr, layerId, New Point3d(px, oy + minElev, 0), New Point3d(px, oy + minElev + TICK, 0))
            TextHelper.AddText(btr, tr, db, Fmt(CDec(x)), TICK_TEXT_H,
                               New Point3d(px, oy + minElev - TICK_DY, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextTop,
                               SECTION_LAYER, LINE_ACI)
            x += stepX
        Loop

        ' 竖向高程刻度：步长按高差取整数；文字右下对齐，向 X 负方向偏移 0.05
        Dim stepY As Integer = NiceStepInteger(Math.Max(maxElev - minElev, 1.0))
        Dim y As Double = Math.Ceiling(minElev / stepY) * stepY
        Do While y <= maxElev + 1.0E-6
            Dim py As Double = oy + y
            DrawLine(btr, tr, layerId, New Point3d(ox - TICK, py, 0), New Point3d(ox, py, 0))
            TextHelper.AddText(btr, tr, db, Fmt(CDec(y)), TICK_TEXT_H,
                               New Point3d(ox - TICK_DX, py, 0), 0.0,
                               TextHorizontalMode.TextRight, TextVerticalMode.TextBottom,
                               SECTION_LAYER, LINE_ACI)
            y += stepY
        Loop
    End Sub

    ''' <summary>画一条浅灰网格线。</summary>
    Private Shared Sub DrawGridLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                     p1 As Point3d, p2 As Point3d)
        Dim ln As New Line(p1, p2)
        ln.LayerId = layerId
        ln.Color = Color.FromColorIndex(ColorMethod.ByColor, GRID_ACI)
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

End Class
