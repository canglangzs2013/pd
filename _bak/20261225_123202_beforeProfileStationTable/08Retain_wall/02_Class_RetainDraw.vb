Imports System
Imports System.Collections.Generic
Imports System.Data
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput
Imports DataTable = System.Data.DataTable
Imports DataRow = System.Data.DataRow
Imports DataColumn = System.Data.DataColumn

''' <summary>
''' 挡墙立面图绘制命令：rwdraw。
''' 读 rwjs 计算保存的成果 xlsx（挡墙最终成果 / 挡墙纵设线 / 挡墙纵地线），
''' 按原坐标或指定左下点绘制纵线、挡墙轮廓、基础埋深线与挡墙编号；本命令不回写文件。
''' </summary>
Public Class Class_RetainDraw

    Private Const WALL_WIDTH As Double = 0.05
    Private Const TEXT_H As Double = 0.3

    Private ReadOnly LAYER_WALL As String = app_name_simple & "_挡墙_轮廓"
    Private ReadOnly LAYER_DEEP As String = app_name_simple & "_挡墙_基础埋深线"
    Private ReadOnly LAYER_TOP As String = app_name_simple & "_挡墙_纵设线"
    Private ReadOnly LAYER_BOT As String = app_name_simple & "_挡墙_纵地线"
    Private ReadOnly LAYER_TXT As String = app_name_simple & "_挡墙_标注"
    ''' <summary>高程符号的块名/图层同名。</summary>
    Private ReadOnly LAYER_ELEV As String = app_name_simple & "_高程符号_挡墙"
    Private ReadOnly LAYER_DIM_H As String = app_name_simple & "_挡墙_水平标注"
    Private ReadOnly LAYER_DIM_V As String = app_name_simple & "_挡墙_竖向标注"
    Private ReadOnly LAYER_STATION_LINE As String = app_name_simple & "_挡墙_桩号线"
    Private ReadOnly LAYER_STATION_TXT As String = app_name_simple & "_挡墙_桩号文字"
    Private ReadOnly LAYER_NOTE As String = app_name_simple & "_挡墙立面_挡墙起始终止文字"
    Private Const DIM_CLEAR_UP As Double = 0.8
    Private Const DIM_SIDE_OFF As Double = 0.5
    Private Const DIM_TEXT_H As Double = 0.25
    Private Const STATION_SHIFT As Double = 2.2
    Private Const STATION_LINE_LEN As Double = 2.0
    Private Const STATION_TEXT_OFF As Double = 0.05

    Private m_ox As Double = 0.0
    Private m_oy As Double = 0.0

    <CommandMethod("RWDRW")>
    Public Sub DrawRetainWall()
        Dim doc As Document = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制挡墙立面图 rwdraw")

        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = prefix_name & "选择挡墙纵断面数据（rwjs 计算保存）"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim ds As DataSet = Read_Xlsx_To_DataSet(ofd.FileName)

            Dim dtFinal As DataTable = GetSheet(ds, SHEET_FINAL)
            Dim dtTop As DataTable = GetSheet(ds, "挡墙纵设线")
            Dim dtBot As DataTable = GetSheet(ds, "挡墙纵地线")
            If dtFinal Is Nothing OrElse dtFinal.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "成果文件缺少「" & SHEET_FINAL & "」表，命令退出。") : Return
            End If

            Dim walls As New List(Of WallRow)()
            For Each r As DataRow In dtFinal.Rows
                Dim x0 As Decimal? = ToDec(Cell(r, "x_start"))
                Dim x1 As Decimal? = ToDec(Cell(r, "x_end"))
                Dim dh As Decimal? = ToDec(Cell(r, "挡墙高度dh_dq"))
                Dim df As Decimal? = ToDec(Cell(r, "挡墙基础高度dh_fgx_f"))
                Dim yb As Decimal? = ToDec(Cell(r, "挡墙底标高y_dq_bot"))
                Dim no As String = Cell(r, "挡墙编号")
                Dim secNo As String = Cell(r, "分段号")
                Dim segName As String = Cell(r, "挡墙分段名称")
                Dim wallName As String = Cell(r, "挡墙名称")
                Dim st0 As String = Cell(r, "起始桩号")
                Dim st1 As String = Cell(r, "终止桩号")
                If x0.HasValue AndAlso x1.HasValue AndAlso dh.HasValue AndAlso yb.HasValue Then
                    walls.Add(New WallRow(x0.Value, x1.Value, dh.Value, df.GetValueOrDefault(0D), yb.Value, no, secNo, st0, st1, segName, wallName))
                End If
            Next
            If walls.Count = 0 Then
                ed.WriteMessage(vbLf & "没有可绘制的挡墙段，命令退出。") : Return
            End If

            ' 计算数据边界，供左下点定位
            Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
            Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
            For Each w As WallRow In walls
                UpdateBounds(CDbl(w.X0), CDbl(w.YBot), minX, minY, maxX, maxY)
                UpdateBounds(CDbl(w.X1), CDbl(w.Top), minX, minY, maxX, maxY)
            Next
            ProfileBounds(dtTop, minX, minY, maxX, maxY)
            ProfileBounds(dtBot, minX, minY, maxX, maxY)
            If minX = Double.MaxValue Then
                ed.WriteMessage(vbLf & "没有有效数据，命令退出。") : Return
            End If

            If Not PromptHelper.GetLowerLeft(ed, "请选择绘图区域左下角 <回车按原坐标绘制>: ", minX, minY, m_ox, m_oy) Then Return

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                Dim idWall As ObjectId = EnsureLayer(db, tr, LAYER_WALL, 6)
                Dim idDeep As ObjectId = EnsureLayer(db, tr, LAYER_DEEP, 6)
                Dim idTop As ObjectId = EnsureLayer(db, tr, LAYER_TOP, 4)
                Dim idBot As ObjectId = EnsureLayer(db, tr, LAYER_BOT, 4)
                Dim idTxt As ObjectId = EnsureLayer(db, tr, LAYER_TXT, 7)
                Dim idElev As ObjectId = EnsureLayer(db, tr, LAYER_ELEV, 6)
                Dim idDimH As ObjectId = EnsureLayer(db, tr, LAYER_DIM_H, 3)
                Dim idDimV As ObjectId = EnsureLayer(db, tr, LAYER_DIM_V, 3)
                Dim idStationLine As ObjectId = EnsureLayer(db, tr, LAYER_STATION_LINE, 6)
                Dim idStationTxt As ObjectId = EnsureLayer(db, tr, LAYER_STATION_TXT, 7)
                EnsureLayer(db, tr, LAYER_NOTE, 7)

                DrawProfile(btr, tr, idTop, dtTop)
                DrawProfile(btr, tr, idBot, dtBot)

                For Each w As WallRow In walls
                    DrawWall(btr, tr, idWall, w)
                    DrawDeepLine(btr, tr, idDeep, w)
                    DrawElevations(btr, tr, db, LAYER_ELEV, w)
                    DrawDims(btr, tr, db, idDimH, idDimV, w)
                    DrawLabel(btr, tr, db, w)
                Next
                DrawStations(btr, tr, db, idStationLine, idStationTxt, walls)

                tr.Commit()
                ed.WriteMessage(vbLf & prefix_name & "挡墙立面图绘制完成，共 " & walls.Count & " 道挡墙。")
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘图出错：" & ex.Message)
        End Try
    End Sub

    ' ====================== 绘图 ======================

    ''' <summary>挡墙轮廓闭合多边形：墙顶线、两侧竖边、墙底线。</summary>
    Private Sub DrawWall(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId, w As WallRow)
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(CDbl(w.X0) + m_ox, CDbl(w.Top) + m_oy), 0, 0, 0)
        pl.AddVertexAt(1, New Point2d(CDbl(w.X1) + m_ox, CDbl(w.Top) + m_oy), 0, 0, 0)
        pl.AddVertexAt(2, New Point2d(CDbl(w.X1) + m_ox, CDbl(w.YBot) + m_oy), 0, 0, 0)
        pl.AddVertexAt(3, New Point2d(CDbl(w.X0) + m_ox, CDbl(w.YBot) + m_oy), 0, 0, 0)
        pl.Closed = True
        pl.ConstantWidth = WALL_WIDTH
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>基础埋深线：墙底标高 + 基础埋深，沿挡墙长度画一条细线；埋深为 0 时不画。</summary>
    Private Sub DrawDeepLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId, w As WallRow)
        If w.Foundation <= 0D Then Return
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(CDbl(w.X0) + m_ox, CDbl(w.YBot + w.Foundation) + m_oy), 0, 0, 0)
        pl.AddVertexAt(1, New Point2d(CDbl(w.X1) + m_ox, CDbl(w.YBot + w.Foundation) + m_oy), 0, 0, 0)
        pl.ConstantWidth = 0.02
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>挡墙名称标注：墙高中点居中。</summary>
    Private Sub DrawLabel(btr As BlockTableRecord, tr As Transaction, db As Database, w As WallRow)
        Dim pt As New Point3d(CDbl((w.X0 + w.X1) / 2D) + m_ox, CDbl((w.Top + w.YBot) / 2D) + m_oy, 0)
        TextHelper.AddText(btr, tr, db, w.WallName, TEXT_H, pt, 0,
            TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom, LAYER_TXT)
    End Sub

    ''' <summary>桩号线：取各墙起止边界去重位置，墙顶以上画竖线并标注桩号；桩号文字取自成果表起止桩号列。</summary>
    Private Sub DrawStations(btr As BlockTableRecord, tr As Transaction, db As Database,
                             lineLayerId As ObjectId, txtLayerId As ObjectId, walls As List(Of WallRow))
        If walls.Count = 0 Then Return

        Dim marks As New List(Of StationMark)()
        For Each w As WallRow In walls
            marks.Add(New StationMark(w.X0, w.St0))
            marks.Add(New StationMark(w.X1, w.St1))
        Next
        marks.Sort(Function(a, b) a.X.CompareTo(b.X))

        Dim uniq As New List(Of StationMark)()
        For Each m As StationMark In marks
            If uniq.Count = 0 OrElse Math.Abs(m.X - uniq(uniq.Count - 1).X) > WallGradeHelper.Eps Then
                uniq.Add(m)
            End If
        Next

        Dim maxTop As Decimal = walls(0).Top
        For Each w As WallRow In walls
            maxTop = Math.Max(maxTop, w.Top)
        Next
        Dim yBase As Double = CDbl(maxTop) + m_oy + STATION_SHIFT

        For Each m As StationMark In uniq
            Dim px As Double = CDbl(m.X) + m_ox
            Dim line As New Polyline()
            line.AddVertexAt(0, New Point2d(px, yBase), 0, 0, 0)
            line.AddVertexAt(1, New Point2d(px, yBase + STATION_LINE_LEN), 0, 0, 0)
            line.ConstantWidth = 0.01
            line.LayerId = lineLayerId
            btr.AppendEntity(line)
            tr.AddNewlyCreatedDBObject(line, True)

            Dim pt As New Point3d(px - STATION_TEXT_OFF, yBase + STATION_LINE_LEN, 0)
            TextHelper.AddText(btr, tr, db, ResolveStation(m.Raw, m.X), TEXT_H, pt, Math.PI / 2.0,
                TextHorizontalMode.TextRight, TextVerticalMode.TextBottom, LAYER_STATION_TXT, 7)
        Next

        ' 按分段（大挡墙）分组：在每段首行起点、末行终点标注设计起点 / 终点说明，编号取分段号
        Dim startBySec As New Dictionary(Of String, WallRow)()
        Dim endBySec As New Dictionary(Of String, WallRow)()
        For Each w As WallRow In walls
            If Not startBySec.ContainsKey(w.SecNo) Then startBySec(w.SecNo) = w
            endBySec(w.SecNo) = w
        Next
        For Each kv As KeyValuePair(Of String, WallRow) In startBySec
            DrawStationNote(btr, tr, db, kv.Value.X0, kv.Value.SegName, True, yBase)
        Next
        For Each kv As KeyValuePair(Of String, WallRow) In endBySec
            DrawStationNote(btr, tr, db, kv.Value.X1, kv.Value.SegName, False, yBase)
        Next
    End Sub

    ''' <summary>分段起止桩号线旁的设计起点 / 终点说明（竖排，右上对齐桩号线末端，横向偏移 0.05）。</summary>
    Private Sub DrawStationNote(btr As BlockTableRecord, tr As Transaction, db As Database,
                                x As Decimal, secNo As String, isStart As Boolean, yBase As Double)
        If String.IsNullOrWhiteSpace(secNo) Then Return
        Dim text As String = secNo & "挡墙设计" & If(isStart, "起点", "终点")
        Dim px As Double = CDbl(x) + m_ox
        Dim pt As New Point3d(px + STATION_TEXT_OFF, yBase + STATION_LINE_LEN, 0)
        TextHelper.AddText(btr, tr, db, text, TEXT_H, pt, Math.PI / 2.0,
            TextHorizontalMode.TextRight, TextVerticalMode.TextTop, LAYER_NOTE, 7)
    End Sub

    ''' <summary>桩号文字：优先用成果表桩号列；可解析为里程时转 K1+234 形式，缺列时回退按 x 里程格式化。</summary>
    Private Shared Function ResolveStation(raw As String, x As Decimal) As String
        Dim v As Decimal
        If Decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then
            Return StationHelper.FormatStation(v)
        End If
        If raw IsNot Nothing AndAlso raw.Trim() <> "" Then Return raw.Trim()
        Return StationHelper.FormatStation(x)
    End Function

    ''' <summary>墙顶、墙底高程符号：均取小挡墙中点位置；墙底用倒三角（尖点向下）。</summary>
    Private Sub DrawElevations(btr As BlockTableRecord, tr As Transaction, db As Database,
                                elevName As String, w As WallRow)
        Dim mx As Decimal = (w.X0 + w.X1) / 2D
        ElevBlockHelper.InsertElevBlockTop(btr, tr, db, elevName, mx + CDec(m_ox), w.Top + CDec(m_oy), Fmt2(w.Top))
        ElevBlockHelper.InsertElevBlockTop(btr, tr, db, elevName, mx + CDec(m_ox), w.YBot + CDec(m_oy), Fmt2(w.YBot))
    End Sub

    ''' <summary>水平长度标注（墙顶以上）与竖向挡墙高度标注（墙侧）。</summary>
    Private Sub DrawDims(btr As BlockTableRecord, tr As Transaction, db As Database,
                         idDimH As ObjectId, idDimV As ObjectId, w As WallRow)
        Dim styleId As ObjectId = TextHelper.EnsureStyle(db, tr)
        DimHelper.AddHorizontalDim(btr, tr, idDimH, styleId,
            CDbl(w.X0), CDbl(w.X1), CDbl(w.Top), DIM_CLEAR_UP,
            Fmt2(w.X1 - w.X0), DIM_TEXT_H, TextHelper.WidthFactor, m_ox, m_oy)
        DimHelper.AddVerticalDim(btr, tr, idDimV, styleId,
            CDbl(w.X0), CDbl(w.YBot), CDbl(w.Top), DIM_SIDE_OFF,
            Fmt2(w.Grade), DIM_TEXT_H, TextHelper.WidthFactor, m_ox, m_oy)
    End Sub

    ''' <summary>按 x/y 表绘制纵线开放多段线。</summary>
    Private Sub DrawProfile(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId, dt As DataTable)
        Dim pts As List(Of PointD) = ReadPts(dt)
        If pts.Count = 0 Then Return
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, New Point2d(CDbl(pts(i).S) + m_ox, CDbl(pts(i).V) + m_oy), 0, 0, 0)
        Next
        pl.ConstantWidth = 0
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ' ====================== 辅助 ======================

    Private Function EnsureLayer(db As Database, tr As Transaction, layerName As String, aciIndex As Integer) As ObjectId
        Return TextHelper.EnsureLayer(db, tr, layerName, aciIndex)
    End Function

    Private Shared Sub UpdateBounds(x As Double, y As Double, ByRef minX As Double, ByRef minY As Double,
                                    ByRef maxX As Double, ByRef maxY As Double)
        If x < minX Then minX = x
        If x > maxX Then maxX = x
        If y < minY Then minY = y
        If y > maxY Then maxY = y
    End Sub

    Private Sub ProfileBounds(dt As DataTable, ByRef minX As Double, ByRef minY As Double,
                              ByRef maxX As Double, ByRef maxY As Double)
        For Each r As DataRow In dt.Rows
            Dim sx As Decimal? = ToDec(Cell(r, "x"))
            Dim sy As Decimal? = ToDec(Cell(r, "y"))
            If sx.HasValue AndAlso sy.HasValue Then UpdateBounds(CDbl(sx.Value), CDbl(sy.Value), minX, minY, maxX, maxY)
        Next
    End Sub

    Private Shared Function ReadPts(dt As DataTable) As List(Of PointD)
        Dim pts As New List(Of PointD)()
        If dt Is Nothing Then Return pts
        For Each r As DataRow In dt.Rows
            Dim s As Decimal? = ToDec(Cell(r, "x"))
            Dim v As Decimal? = ToDec(Cell(r, "y"))
            If s.HasValue AndAlso v.HasValue Then pts.Add(New PointD(s.Value, v.Value))
        Next
        pts.Sort(Function(a, b) a.S.CompareTo(b.S))
        Return pts
    End Function

    Private Shared Function GetSheet(ds As DataSet, name As String) As DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As DataTable In ds.Tables
            If String.Equals(t.TableName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    Private Shared Function Cell(r As DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As DataColumn In r.Table.Columns
                If c.ColumnName.EndsWith(col, StringComparison.OrdinalIgnoreCase) Then
                    idx = c.Ordinal : Exit For
                End If
            Next
        End If
        If idx < 0 OrElse r.IsNull(idx) Then Return ""
        Return r(idx).ToString()
    End Function

    Private Shared Function ToDec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

    Private Shared Function Fmt2(v As Decimal) As String
        Return v.ToString("0.##", CultureInfo.InvariantCulture)
    End Function

    Private Structure PointD
        Public S As Decimal
        Public V As Decimal
        Public Sub New(s As Decimal, v As Decimal)
            Me.S = s : Me.V = v
        End Sub
    End Structure

    Private Class WallRow
        Public X0 As Decimal
        Public X1 As Decimal
        Public Grade As Decimal
        Public Foundation As Decimal
        Public YBot As Decimal
        Public No As String
        Public SecNo As String
        Public SegName As String
        Public WallName As String
        Public St0 As String
        Public St1 As String
        Public ReadOnly Property Top As Decimal
            Get
                Return YBot + Grade
            End Get
        End Property
        Public Sub New(x0 As Decimal, x1 As Decimal, grade As Decimal, foundation As Decimal, yBot As Decimal, no As String, secNo As String, st0 As String, st1 As String, segName As String, wallName As String)
            Me.X0 = x0 : Me.X1 = x1 : Me.Grade = grade
            Me.Foundation = foundation : Me.YBot = yBot : Me.No = no
            Me.SecNo = secNo : Me.St0 = st0 : Me.St1 = st1
            Me.SegName = segName : Me.WallName = wallName
        End Sub
    End Class

    Private Class StationMark
        Public X As Decimal
        Public Raw As String
        Public Sub New(x As Decimal, raw As String)
            Me.X = x : Me.Raw = raw
        End Sub
    End Class

End Class
