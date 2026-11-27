Imports System.Collections.Generic
Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinsec  读取地形数模，选择一条剖切多段线，沿线内插高程并在当前图内绘制地形剖面图。
''' 数模默认取与当前图纸同名同目录的 .tin；缺失时可手动选择 .tin 文件。
''' </summary>
Public Class Command_TinSection

    Private Const SECTION_LAYER As String = "HW_地形剖面"
    Private Const LINE_ACI As Short = 4
    Private Const TEXT_H As Double = 0.25

    <CommandMethod("tinsec")>
    Public Sub DrawSection()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "地形数模剖切剖面 tinsec")

        Try
            ' 1. 定位并加载数模
            Dim model As TerrainModel = LoadModel(db, ed)
            If model Is Nothing Then Return

            ' 2. 选择剖切多段线
            Dim sectionId As ObjectId
            If Not SelectPolyline(ed, "请选择剖切多段线: ", sectionId) Then Return

            ' 3. 沿线内插高程，生成里程-高程剖面序列
            Dim profile As New List(Of ProfilePoint)()
            Dim outsideCount As Integer = 0
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                ReadSection(tr, sectionId, model, profile, outsideCount)
                tr.Commit()
            End Using

            If profile.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "剖切线有效采样点不足 2 个，无法绘制剖面。")
                Return
            End If

            ' 4. 定位剖面图左下角（回车默认按原始里程/高程落图）
            Dim minElev As Decimal = profile(0).Elev
            Dim maxElev As Decimal = profile(0).Elev
            For Each q As ProfilePoint In profile
                If q.Elev < minElev Then minElev = q.Elev
                If q.Elev > maxElev Then maxElev = q.Elev
            Next

            Dim ox As Double, oy As Double
            If Not PromptHelper.GetLowerLeft(ed, "请点取剖面图左下角位置（回车默认原坐标）: ", 0, CDbl(minElev), ox, oy) Then Return

            ' 5. 绘制剖面地面线与高程标注
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                DrawProfile(tr, db, btr, profile, ox, oy)
                tr.Commit()
            End Using

            Dim length As Decimal = profile(profile.Count - 1).Station
            ed.WriteMessage(vbLf & prefix_name & "剖面绘制完成：采样点 " & profile.Count &
                            " 个，剖面长度 " & Fmt(length) & " m，高程范围 " &
                            Fmt(minElev) & " ~ " & Fmt(maxElev) & " m。")
            If outsideCount > 0 Then
                ed.WriteMessage(vbLf & prefix_name & "提示：" & outsideCount & " 个采样点落在数模范围外，已跳过。")
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "剖切剖面出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>加载默认同名 .tin；缺失时弹窗选择；均失败返回 Nothing。</summary>
    Private Function LoadModel(db As Database, ed As Editor) As TerrainModel
        Dim defaultPath As String = Command_TinBuild.DefaultTinPath(db.Filename)
        If File.Exists(defaultPath) Then
            Dim model As TerrainModel = TerrainModel.LoadTin(defaultPath)
            If model IsNot Nothing Then Return model
        End If

        Dim ofd As New System.Windows.Forms.OpenFileDialog()
        ofd.Filter = "地形数模 (*.tin)|*.tin"
        ofd.Title = "选择地形数模文件"
        If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
            ed.WriteMessage(vbLf & prefix_name & "未选择数模文件，命令退出。")
            Return Nothing
        End If

        Dim loaded As TerrainModel = TerrainModel.LoadTin(ofd.FileName)
        If loaded Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "数模文件无法读取：" & ofd.FileName)
        End If
        Return loaded
    End Function

    ''' <summary>单选一条多段线。</summary>
    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>读取剖切折线顶点，累积里程并内插高程。</summary>
    Private Sub ReadSection(tr As Transaction, sectionId As ObjectId, model As TerrainModel,
                            profile As List(Of ProfilePoint), ByRef outsideCount As Integer)
        Dim ent As Entity = CType(tr.GetObject(sectionId, OpenMode.ForRead), Entity)
        Dim pl As Polyline = CType(ent, Polyline)

        Dim station As Decimal = 0D
        Dim prev As Point3d = Nothing
        Dim hasPrev As Boolean = False

        For n As Integer = 0 To pl.NumberOfVertices - 1
            Dim p As Point3d = pl.GetPoint3dAt(n)
            If hasPrev Then
                station += CDec(Math.Sqrt((p.X - prev.X) ^ 2 + (p.Y - prev.Y) ^ 2))
            End If

            Dim elev As Decimal? = model.ElevateAt(CDec(p.X), CDec(p.Y))
            If elev.HasValue Then
                profile.Add(New ProfilePoint(station, elev.Value))
            Else
                outsideCount += 1
            End If

            prev = p
            hasPrev = True
        Next
    End Sub

    ''' <summary>在模型空间绘制剖面坐标轴、刻度、地面线与拐点高程标注。</summary>
    Private Sub DrawProfile(tr As Transaction, db As Database, btr As BlockTableRecord,
                             profile As List(Of ProfilePoint), ox As Double, oy As Double)
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, SECTION_LAYER, LINE_ACI)

        Dim minElev As Decimal = profile(0).Elev
        Dim maxElev As Decimal = profile(0).Elev
        Dim maxStation As Decimal = profile(profile.Count - 1).Station
        For Each q As ProfilePoint In profile
            If q.Elev < minElev Then minElev = q.Elev
            If q.Elev > maxElev Then maxElev = q.Elev
        Next

        ' 1. 坐标轴与刻度
        DrawAxes(btr, tr, db, layerId, ox, oy, CDbl(maxStation), CDbl(minElev), CDbl(maxElev))

        ' 2. 剖面地面线
        Dim pl As New Polyline()
        For i As Integer = 0 To profile.Count - 1
            Dim q As ProfilePoint = profile(i)
            pl.AddVertexAt(i, New Point2d(ox + CDbl(q.Station), oy + CDbl(q.Elev)), 0, 0, 0)
        Next
        pl.Closed = False
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)

        ' 3. 拐点高程标注（置于点上方）
        For Each q As ProfilePoint In profile
            Dim pt As New Point3d(ox + CDbl(q.Station), oy + CDbl(q.Elev), 0)
            TextHelper.AddText(btr, tr, db, Fmt(q.Elev), TEXT_H, pt, 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom,
                               SECTION_LAYER, LINE_ACI)
        Next
    End Sub

    ''' <summary>绘制水平里程轴、竖向高程轴及自动刻度短线与注记。</summary>
    Private Sub DrawAxes(btr As BlockTableRecord, tr As Transaction, db As Database,
                          layerId As ObjectId, ox As Double, oy As Double,
                          maxStation As Double, minElev As Double, maxElev As Double)
        Const TICK As Double = 0.3

        ' 坐标轴：水平里程轴 + 竖向高程轴
        DrawLine(btr, tr, layerId, New Point3d(ox, oy + minElev, 0), New Point3d(ox + maxStation, oy + minElev, 0))
        DrawLine(btr, tr, layerId, New Point3d(ox, oy + minElev, 0), New Point3d(ox, oy + maxElev, 0))

        ' 水平里程刻度
        Dim stepX As Double = NiceStep(maxStation, 8.0)
        Dim x As Double = 0.0
        Do While x <= maxStation + 1.0E-6
            Dim px As Double = ox + x
            DrawLine(btr, tr, layerId, New Point3d(px, oy + minElev, 0), New Point3d(px, oy + minElev + TICK, 0))
            TextHelper.AddText(btr, tr, db, Fmt(CDec(x)), TEXT_H, New Point3d(px, oy + minElev, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextTop, SECTION_LAYER, LINE_ACI)
            x += stepX
        Loop

        ' 竖向高程刻度
        Dim stepY As Double = NiceStep(Math.Max(maxElev - minElev, 1.0), 8.0)
        Dim y As Double = Math.Ceiling(minElev / stepY) * stepY
        Do While y <= maxElev + 1.0E-6
            Dim py As Double = oy + y
            DrawLine(btr, tr, layerId, New Point3d(ox - TICK, py, 0), New Point3d(ox, py, 0))
            TextHelper.AddText(btr, tr, db, Fmt(CDec(y)), TEXT_H, New Point3d(ox, py, 0), 0.0,
                               TextHorizontalMode.TextRight, TextVerticalMode.TextVerticalMid, SECTION_LAYER, LINE_ACI)
            y += stepY
        Loop
    End Sub

    ''' <summary>画一条直线实体并入库。</summary>
    Private Sub DrawLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                          p1 As Point3d, p2 As Point3d)
        Dim ln As New Line(p1, p2)
        ln.LayerId = layerId
        btr.AppendEntity(ln)
        tr.AddNewlyCreatedDBObject(ln, True)
    End Sub

    ''' <summary>按量程自动选取整齐刻度步长（1/2/5×10^n），目标刻度数约 target 个。</summary>
    Private Shared Function NiceStep(range As Double, target As Double) As Double
        If range <= 0 OrElse target <= 0 Then Return 1.0
        Dim raw As Double = range / target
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
        Return mult * mag
    End Function

    Private Shared Function Fmt(v As Decimal) As String
        Return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
    End Function

    ''' <summary>剖面采样点：里程 + 高程。</summary>
    Private Structure ProfilePoint
        Public Station As Decimal
        Public Elev As Decimal
        Public Sub New(station As Decimal, elev As Decimal)
            Me.Station = station
            Me.Elev = elev
        End Sub
    End Structure

End Class
