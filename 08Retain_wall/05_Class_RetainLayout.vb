Imports System.Collections.Generic
Imports System.Data
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput
Imports DataTable = System.Data.DataTable

''' <summary>
''' 挡墙平面布置图绘制命令：rwlay。
''' 读挡墙平面数据文件：必须含「桩号坐标」表；由「挡墙坐标」表绘布置线（全局宽度 0），
''' 由「桩号坐标」表绘各分段起止连线（全局线宽 0.06）与去重后的桩号、桩号线。
''' </summary>
Public Class Class_RetainLayout

    Private Const PLAN_WIDTH As Double = 0
    Private Const SEG_WIDTH As Double = 0.06
    Private Const TEXT_H As Double = 0.3
    Private Const TICK_LEN As Double = 1.5
    Private Const TEXT_OFF As Double = 0.05

    Private ReadOnly LAYER_PLAN As String = app_name_simple & "_挡墙_布置线"
    Private ReadOnly LAYER_SEG As String = app_name_simple & "_挡墙_分段线"
    Private ReadOnly LAYER_STATION_LINE As String = app_name_simple & "_挡墙_桩号线"
    Private ReadOnly LAYER_STATION_TXT As String = app_name_simple & "_挡墙_桩号文字"

    <CommandMethod("rwlay")>
    Public Sub DrawLayout()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制挡墙布置图 rwlay")

        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = prefix_name & "选择挡墙平面数据文件"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return

            Dim ds As DataSet = Read_Xlsx_To_DataSet(ofd.FileName)
            Dim dtSt As DataTable = GetSheet(ds, SHEET_ST)
            If dtSt Is Nothing OrElse dtSt.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "文件缺少「桩号坐标」表，请先执行 rwst 匹配，命令退出。") : Return
            End If
            Dim dtPm As DataTable = GetSheet(ds, SHEET_PM)
            If dtPm Is Nothing OrElse dtPm.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "文件缺少「挡墙坐标」表，命令退出。") : Return
            End If

            ' 布置线顶点（按里程排序）
            Dim planPts As List(Of PlanPt) = ReadPlanPts(dtPm)
            If planPts.Count = 0 Then
                ed.WriteMessage(vbLf & "挡墙坐标表无有效数据，命令退出。") : Return
            End If

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                Dim idPlan As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_PLAN, 6)
                Dim idSeg As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_SEG, 3)
                Dim idStLine As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_STATION_LINE, 6)
                Dim idStTxt As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_STATION_TXT, 7)

                DrawPlanLine(btr, tr, idPlan, planPts)

                Dim marks As New List(Of StationMark)()
                For Each r As DataRow In dtSt.Rows
                    Dim x0 As Decimal? = ToDec(Cell(r, "pm_x_start"))
                    Dim y0 As Decimal? = ToDec(Cell(r, "pm_y_start"))
                    Dim x1 As Decimal? = ToDec(Cell(r, "pm_x_end"))
                    Dim y1 As Decimal? = ToDec(Cell(r, "pm_y_end"))
                    Dim st0 As Decimal? = ToDec(Cell(r, "桩号起始"))
                    Dim st1 As Decimal? = ToDec(Cell(r, "桩号终止"))
                    If Not (x0.HasValue AndAlso y0.HasValue AndAlso x1.HasValue AndAlso y1.HasValue) Then Continue For

                    DrawSegment(btr, tr, idSeg, x0.Value, y0.Value, x1.Value, y1.Value)

                    Dim ang As Double = Math.Atan2(CDbl(y1.Value - y0.Value), CDbl(x1.Value - x0.Value))
                    If st0.HasValue Then marks.Add(New StationMark(st0.Value, x0.Value, y0.Value, ang))
                    If st1.HasValue Then marks.Add(New StationMark(st1.Value, x1.Value, y1.Value, ang))
                Next

                DrawStationMarks(btr, tr, db, idStLine, idStTxt, marks)

                tr.Commit()
                ed.WriteMessage(vbLf & prefix_name & "挡墙布置图绘制完成。")
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘图出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>布置线：沿平面顶点连线，全局宽度 0。</summary>
    Private Sub DrawPlanLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId, pts As List(Of PlanPt))
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, New Point2d(CDbl(pts(i).X), CDbl(pts(i).Y)), 0, 0, 0)
        Next
        pl.ConstantWidth = PLAN_WIDTH
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>分段起止连线，全局线宽 0.06。</summary>
    Private Sub DrawSegment(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                            x0 As Decimal, y0 As Decimal, x1 As Decimal, y1 As Decimal)
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(CDbl(x0), CDbl(y0)), 0, 0, 0)
        pl.AddVertexAt(1, New Point2d(CDbl(x1), CDbl(y1)), 0, 0, 0)
        pl.ConstantWidth = SEG_WIDTH
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>桩号标记：按里程去重，沿线段法向画桩号线，文字平行桩号短线、按前进方向可读。</summary>
    Private Sub DrawStationMarks(btr As BlockTableRecord, tr As Transaction, db As Database,
                                 lineLayerId As ObjectId, txtLayerId As ObjectId, marks As List(Of StationMark))
        If marks.Count = 0 Then Return
        marks.Sort(Function(a, b) a.Station.CompareTo(b.Station))

        Dim uniq As New List(Of StationMark)()
        For Each m As StationMark In marks
            If uniq.Count = 0 OrElse Math.Abs(m.Station - uniq(uniq.Count - 1).Station) > WallGradeHelper.Eps Then
                uniq.Add(m)
            End If
        Next

        For Each m As StationMark In uniq
            Dim px As Double = CDbl(m.X)
            Dim py As Double = CDbl(m.Y)
            ' 前进方向右侧法向
            Dim nx As Double = Math.Sin(m.Angle)
            Dim ny As Double = -Math.Cos(m.Angle)

            Dim tick As New Polyline()
            tick.AddVertexAt(0, New Point2d(px, py), 0, 0, 0)
            tick.AddVertexAt(1, New Point2d(px + nx * TICK_LEN, py + ny * TICK_LEN), 0, 0, 0)
            tick.ConstantWidth = 0
            tick.LayerId = lineLayerId
            btr.AppendEntity(tick)
            tr.AddNewlyCreatedDBObject(tick, True)

            ' 对齐点取桩号线中点，再沿法向偏移 0.05；文字平行桩号短线（路线法向），按前进方向保持可读
            Dim midX As Double = px + nx * TICK_LEN / 2.0
            Dim midY As Double = py + ny * TICK_LEN / 2.0
            Dim pt As New Point3d(midX + nx * TEXT_OFF, midY + ny * TEXT_OFF, 0)
            Dim tickAngle As Double = m.Angle + Math.PI / 2.0
            If Math.Cos(tickAngle) < 0D Then tickAngle += Math.PI
            TextHelper.AddText(btr, tr, db, StationHelper.FormatStation(m.Station), TEXT_H, pt, tickAngle,
                TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom, LAYER_STATION_TXT, 7)
        Next
    End Sub

    ''' <summary>读取平面坐标点（里程 / x / y），按里程升序。</summary>
    Private Shared Function ReadPlanPts(dt As DataTable) As List(Of PlanPt)
        Dim pts As New List(Of PlanPt)()
        For Each r As DataRow In dt.Rows
            Dim st As Decimal? = ToDec(Cell(r, "桩号"))
            Dim x As Decimal? = ToDec(Cell(r, "x"))
            Dim y As Decimal? = ToDec(Cell(r, "y"))
            If st.HasValue AndAlso x.HasValue AndAlso y.HasValue Then
                pts.Add(New PlanPt(st.Value, x.Value, y.Value))
            End If
        Next
        pts.Sort(Function(a, b) a.Station.CompareTo(b.Station))
        Return pts
    End Function

    Private Structure PlanPt
        Public Station As Decimal
        Public X As Decimal
        Public Y As Decimal
        Public Sub New(station As Decimal, x As Decimal, y As Decimal)
            Me.Station = station : Me.X = x : Me.Y = y
        End Sub
    End Structure

    Private Class StationMark
        Public Station As Decimal
        Public X As Decimal
        Public Y As Decimal
        Public Angle As Double
        Public Sub New(station As Decimal, x As Decimal, y As Decimal, angle As Double)
            Me.Station = station : Me.X = x : Me.Y = y : Me.Angle = angle
        End Sub
    End Class

End Class
