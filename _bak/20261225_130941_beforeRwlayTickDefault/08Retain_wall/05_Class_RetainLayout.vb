Imports System.Collections.Generic
Imports System.Data
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.EditorInput
Imports DataTable = System.Data.DataTable

''' <summary>
''' 挡墙平面布置图绘制命令：rwlay。
''' 数据源为「挡墙平面桩号表」（桩号 / x / y / 类型 / 标记文字）：
''' 中心线细线贯穿全部点；分段起终、平面转折点、挡墙分割点按类型分层画桩号线与桩号文字；
''' 分段起终之间叠加加粗墙身折线；标记文字非空时一并绘制。
''' </summary>
Public Class Class_RetainLayout

    Private Const CENTER_WIDTH As Double = 0.01
    Private Const WALL_WIDTH As Double = 0.2
    Private Const TEXT_OFF As Double = 0.05
    Private Const COLOR_GREEN As Integer = 3
    Private Const COLOR_PURPLE As Integer = 210

    Private ReadOnly LAYER_CENTER As String = app_name_simple & "_挡墙平面图_挡墙中心线"
    Private ReadOnly LAYER_SEG_LINE As String = app_name_simple & "_挡墙平面图_挡墙分段桩号线"
    Private ReadOnly LAYER_SEG_TXT As String = app_name_simple & "_挡墙平面图_挡墙分段桩号"
    Private ReadOnly LAYER_SEG_NOTE As String = app_name_simple & "_挡墙平面图_挡墙分段桩号标记文字"
    Private ReadOnly LAYER_TURN_LINE As String = app_name_simple & "_挡墙平面图_地形转折点桩号线"
    Private ReadOnly LAYER_TURN_TXT As String = app_name_simple & "_挡墙平面图_地形转折点桩号"
    Private ReadOnly LAYER_WALL_LINE As String = app_name_simple & "_挡墙平面图_加粗挡墙纵线"

    <CommandMethod("RWLAY")>
    Public Sub DrawLayout()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制挡墙布置图 rwlay（输入 S 设置字高、桩号线长度、布置方向）")

        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = prefix_name & "选择挡墙平面数据文件"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return

            Dim ds As DataSet = Read_Xlsx_To_DataSet(ofd.FileName)
            Dim dtMark As DataTable = GetSheet(ds, SHEET_MARK)
            If dtMark Is Nothing OrElse dtMark.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "文件缺少「" & SHEET_MARK & "」，请先执行 rwst 匹配，命令退出。") : Return
            End If

            Dim pts As List(Of MarkPt) = ReadMarks(dtMark)
            If pts.Count = 0 Then
                ed.WriteMessage(vbLf & SHEET_MARK & "无有效数据，命令退出。") : Return
            End If
            pts.Sort(Function(a, b) a.Station.CompareTo(b.Station))
            ComputeAngles(pts)

            ' 绘制参数：字高默认 3.5，桩号线长度默认当前方案长度（起终点桩号差），布置方向默认右侧
            Dim textH As Double = StationHelper.DefaultTextHeight
            Dim schemeLen As Double = CDbl(pts(pts.Count - 1).Station - pts(0).Station)
            Dim tickLen As Double = If(schemeLen > 0.0, schemeLen, 3.0)
            Dim leftSide As Boolean = False
            Do
                Dim optSet As New PromptKeywordOptions(vbLf & prefix_name & "按回车绘制挡墙布置图或 [选项(S)]: ")
                optSet.Keywords.Add("S", "S", "选项(S)")
                optSet.AllowNone = True
                optSet.AppendKeywordsToMessage = False
                Dim resSet As PromptResult = ed.GetKeywords(optSet)
                If resSet.Status = PromptStatus.Keyword AndAlso resSet.StringResult = "S" Then
                    SetLayoutParams(ed, textH, tickLen, leftSide)
                    Continue Do
                End If
                If resSet.Status = PromptStatus.Cancel Then Return
                Exit Do
            Loop

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                Dim idCenter As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_CENTER, COLOR_GREEN)
                Dim idSegLine As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_SEG_LINE, 3)
                TextHelper.EnsureLayer(db, tr, LAYER_SEG_TXT, 7)
                TextHelper.EnsureLayer(db, tr, LAYER_SEG_NOTE, 7)
                Dim idTurnLine As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_TURN_LINE, 5)
                TextHelper.EnsureLayer(db, tr, LAYER_TURN_TXT, 7)
                Dim idWallLine As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_WALL_LINE, COLOR_PURPLE)

                ' 5.1 中心线细线：全部点贯穿连线
                DrawPolyline(btr, tr, idCenter, pts, CENTER_WIDTH)

                ' 5.4 加粗墙身折线：分段起始 → 挡墙分割点 / 平面转折点 → 分段终止，分段间不连
                DrawWallSegments(btr, tr, idWallLine, pts)

                ' 5.2 / 5.3 / 5.4 各类型点桩号线、桩号文字与标记文字
                DrawMarks(btr, tr, db, pts, tickLen, textH, leftSide)

                tr.Commit()
            End Using
            ' 绘图完成后把刚绘制的布置图居中显示
            ViewHelper.ZoomToExtents(ed, BoundsOfMarks(pts, tickLen, textH), False)
            ed.WriteMessage(vbLf & prefix_name & "挡墙布置图绘制完成。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘图出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>输入 S 后设置绘制参数：字高（默认当前值 3.5）、桩号线长度（默认当前方案长度）、布置方向（默认右侧）；
    ''' 任一步 ESC 放弃本次修改，数值须大于 0。</summary>
    Private Sub SetLayoutParams(ed As Editor, ByRef textH As Double, ByRef tickLen As Double, ByRef leftSide As Boolean)
        Dim h As Double = PromptHelper.GetDouble(ed, "字高（m）", textH)
        If Double.IsNaN(h) Then Return
        Dim len As Double = PromptHelper.GetDouble(ed, "桩号线长度（m）", tickLen)
        If Double.IsNaN(len) Then Return
        If h <= 0.0 OrElse len <= 0.0 Then
            ed.WriteMessage(vbLf & prefix_name & "字高和桩号线长度必须大于 0，本次设置未生效。")
            Return
        End If
        Dim rightSide As Boolean = PromptHelper.GetBinaryChoice(ed, "桩号线布置方向（相对线路前进方向）", "右侧", "左侧")
        textH = h : tickLen = len : leftSide = Not rightSide
        ed.WriteMessage(vbLf & prefix_name & "绘制设置：字高 " & h.ToString("0.###", CultureInfo.InvariantCulture) &
                        "，桩号线长度 " & len.ToString("0.###", CultureInfo.InvariantCulture) &
                        "，布置方向 " & If(leftSide, "左侧", "右侧") & "。")
    End Sub

    ''' <summary>刚绘制的布置图 WCS 范围：桩点包围盒外扩桩号线长度（含桩号文字与标记文字）。</summary>
    Private Shared Function BoundsOfMarks(pts As List(Of MarkPt), tickLen As Double, textH As Double) As Extents3d
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
        For Each m As MarkPt In pts
            minX = Math.Min(minX, CDbl(m.X)) : maxX = Math.Max(maxX, CDbl(m.X))
            minY = Math.Min(minY, CDbl(m.Y)) : maxY = Math.Max(maxY, CDbl(m.Y))
        Next
        Dim pad As Double = tickLen + TEXT_OFF + textH
        Return New Extents3d(New Point3d(minX - pad, minY - pad, 0.0), New Point3d(maxX + pad, maxY + pad, 0.0))
    End Function

    ''' <summary>读取分段桩号表：桩号 / x / y / 类型 / 标记文字。</summary>
    Private Shared Function ReadMarks(dt As DataTable) As List(Of MarkPt)
        Dim list As New List(Of MarkPt)()
        For Each r As DataRow In dt.Rows
            Dim st As Decimal? = ToDec(Cell(r, "桩号"))
            Dim x As Decimal? = ToDec(Cell(r, "x"))
            Dim y As Decimal? = ToDec(Cell(r, "y"))
            If Not (st.HasValue AndAlso x.HasValue AndAlso y.HasValue) Then Continue For
            list.Add(New MarkPt(st.Value, x.Value, y.Value, Cell(r, "类型"), Cell(r, "标记文字")))
        Next
        Return list
    End Function

    ''' <summary>
    ''' 计算各点切线角：直线段取沿前进方向；地形转折处取前后两段单位方向向量之和的角（方向平均）。
    ''' </summary>
    Private Shared Sub ComputeAngles(pts As List(Of MarkPt))
        Dim n As Integer = pts.Count
        If n = 0 Then Return
        For i As Integer = 0 To n - 1
            Dim sx As Double = 0.0, sy As Double = 0.0
            If i > 0 Then
                Dim dx As Double = CDbl(pts(i).X - pts(i - 1).X)
                Dim dy As Double = CDbl(pts(i).Y - pts(i - 1).Y)
                Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
                If len > WallGradeHelper.Eps Then sx += dx / len : sy += dy / len
            End If
            If i < n - 1 Then
                Dim dx As Double = CDbl(pts(i + 1).X - pts(i).X)
                Dim dy As Double = CDbl(pts(i + 1).Y - pts(i).Y)
                Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
                If len > WallGradeHelper.Eps Then sx += dx / len : sy += dy / len
            End If
            pts(i).Angle = If(Math.Sqrt(sx * sx + sy * sy) > WallGradeHelper.Eps,
                              Math.Atan2(sy, sx), 0.0)
        Next
    End Sub

    ''' <summary>沿顶点连成多段线，按给定全局线宽与图层输出。</summary>
    Private Sub DrawPolyline(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                             pts As List(Of MarkPt), width As Double)
        If pts.Count = 0 Then Return
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, New Point2d(CDbl(pts(i).X), CDbl(pts(i).Y)), 0, 0, 0)
        Next
        pl.ConstantWidth = width
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>加粗墙身折线：按分段起始开段，段内挡墙分割点与平面转折点依次入段，分段终止闭段，分段间隙不连线。</summary>
    Private Sub DrawWallSegments(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId, pts As List(Of MarkPt))
        Dim cur As New List(Of MarkPt)()
        Dim openSeg As Boolean = False
        For Each m As MarkPt In pts
            Select Case m.Type
                Case MT_SEG_START
                    cur = New List(Of MarkPt)()
                    cur.Add(m)
                    openSeg = True
                Case MT_SPLIT, MT_PLAN
                    If openSeg Then cur.Add(m)
                Case MT_SEG_END
                    If openSeg Then
                        cur.Add(m)
                        DrawPolyline(btr, tr, layerId, cur, WALL_WIDTH)
                        openSeg = False
                        cur = New List(Of MarkPt)()
                    End If
            End Select
        Next
    End Sub

    ''' <summary>各类型点桩号线 / 桩号文字；分段起终额外绘制标记文字。</summary>
    Private Sub DrawMarks(btr As BlockTableRecord, tr As Transaction, db As Database, pts As List(Of MarkPt),
                          tickLen As Double, textH As Double, leftSide As Boolean)
        For Each m As MarkPt In pts
            Dim lineLayer As String, txtLayer As String, noteLayer As String
            Select Case m.Type
                Case MT_SEG_START, MT_SEG_END
                    lineLayer = LAYER_SEG_LINE : txtLayer = LAYER_SEG_TXT : noteLayer = LAYER_SEG_NOTE
                Case MT_PLAN
                    lineLayer = LAYER_TURN_LINE : txtLayer = LAYER_TURN_TXT : noteLayer = ""
                Case Else
                    Continue For
            End Select

            ' 桩号线、桩号文字与标记文字统一由通用桩号函数绘制
            StationHelper.DrawStationMark(btr, tr, db, m.Station, CDbl(m.X), CDbl(m.Y), m.Angle,
                                          tickLen, lineLayer, txtLayer, leftSide, textH, TEXT_OFF, COLOR_GREEN, True,
                                          m.Mark, noteLayer)
        Next
    End Sub

    Private Class MarkPt
        Public Station As Decimal
        Public X As Decimal
        Public Y As Decimal
        Public Angle As Double
        Public Type As String
        Public Mark As String
        Public Sub New(station As Decimal, x As Decimal, y As Decimal, type As String, mark As String)
            Me.Station = station : Me.X = x : Me.Y = y : Me.Type = type : Me.Mark = mark
        End Sub
    End Class

End Class
