Imports System
Imports System.Collections.Generic
Imports System.Collections
Imports System.Globalization
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

Public Class Class_pileexport

    Private Const SHEET_PILE_PM As String = "抗滑桩坐标"
    Private Const SHEET_PILE_CENTER As String = "抗滑桩中心线"

    ''' <summary>
    ''' 命令：expz  导出抗滑桩坐标（xlsx：抗滑桩坐标 + 抗滑桩中心线）
    ''' </summary>
    <CommandMethod("expz")>
    Public Sub ExportPileCoords()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "导出抗滑桩坐标 expz")

        Try
            ' 0. 选择抗滑桩平面布置多段线（用于计算沿程里程桩号）
            Dim layoutId As ObjectId
            If Not SelectLayoutPolyline(ed, "请选择抗滑桩平面布置多段线: ", layoutId) Then Return
            Dim layoutPts As List(Of Point2d)
            Using tr0 As Transaction = db.TransactionManager.StartTransaction()
                layoutPts = ReadVertices(tr0, layoutId)
                tr0.Commit()
            End Using

            ' 1. 原生框选/点选：可拖窗口、交叉窗口，也可逐个点选
            ed.WriteMessage(vbLf & "请框选或点选抗滑桩块（可窗口、交叉窗口选择）: ")
            Dim tf() As TypedValue = {New TypedValue(DxfCode.Start, "INSERT")}
            Dim filter As New SelectionFilter(tf)
            Dim psr As PromptSelectionResult = ed.GetSelection(filter)
            If psr.Status <> PromptStatus.OK OrElse psr.Value Is Nothing Then
                ed.WriteMessage(vbLf & "未选中任何块。")
                Return
            End If

            ' 2. 按图层收集块名与坐标
            Dim listSq As New List(Of PileRow)()
            Dim listCi As New List(Of PileRow)()

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                For Each oid As ObjectId In psr.Value.GetObjectIds()
                    Dim ent As Entity = CType(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    Dim br As BlockReference = TryCast(ent, BlockReference)
                    If br Is Nothing Then Continue For

                    ' 读取桩编号属性值；无属性或编号为空的块直接舍弃
                    Dim pileNo As String = ""
                    For Each attId As ObjectId In br.AttributeCollection
                        Dim att As AttributeReference = CType(tr.GetObject(attId, OpenMode.ForRead), AttributeReference)
                        If att.Tag = PileBlockHelper.ATT_TAG Then
                            pileNo = att.TextString
                            Exit For
                        End If
                    Next
                    If String.IsNullOrWhiteSpace(pileNo) Then Continue For

                    Dim station As Double = PolylineStation(layoutPts, New Point2d(br.Position.X, br.Position.Y))
                    Dim row As New PileRow(pileNo.Trim(), br.Position.X, br.Position.Y, ParseWidth(br.Name),
                                           station, br.Rotation * 180.0 / Math.PI, br.Name)
                    If br.Layer = PileBlockHelper.LayerSquare Then
                        listSq.Add(row)
                    ElseIf br.Layer = PileBlockHelper.LayerCircle Then
                        listCi.Add(row)
                    End If
                Next
                tr.Commit()
            End Using

            If listSq.Count = 0 AndAlso listCi.Count = 0 Then
                ed.WriteMessage(vbLf & "所选范围内未找到抗滑桩属性块。")
                Return
            End If

            ' 3. 两层都有时，提示选择输出哪一层
            Dim target As List(Of PileRow)
            If listSq.Count > 0 AndAlso listCi.Count > 0 Then
                Dim pio As New PromptIntegerOptions(vbLf & "同时找到方桩(" & listSq.Count & ")和圆桩(" & listCi.Count & ")，输出哪个？1=方桩层，2=圆桩层 <1>: ")
                pio.AllowNone = True
                pio.DefaultValue = 1
                Dim pir As PromptIntegerResult = ed.GetInteger(pio)
                If pir.Status = PromptStatus.Cancel Then Return
                target = If(pir.Status = PromptStatus.OK AndAlso pir.Value = 2, listCi, listSq)
            ElseIf listSq.Count > 0 Then
                target = listSq
            Else
                target = listCi
            End If

            ' 4. 是否交换 X 和 Y 坐标，默认不交换（回车=N）
            Dim ynOpt As New PromptStringOptions(vbLf & "是否交换 X 和 Y 坐标？(Y/N) <N>: ")
            Dim ynRes As PromptResult = ed.GetString(ynOpt)
            Dim swapXY As Boolean = (ynRes.Status = PromptStatus.OK AndAlso
                                    String.Equals(ynRes.StringResult.Trim(), "Y", StringComparison.OrdinalIgnoreCase))

            ' 5. 按桩编号自然升序：支持 Z1、Z2、Z10 这类带前缀编号；前缀相同再比尾部数字
            target.Sort(Function(a, b) ComparePileNo(a.Name, b.Name))

            ' 组装坐标 DataTable：桩编号、X、Y、桩号、桩宽、转角(度)、块名
            Dim dt As New System.Data.DataTable(SHEET_PILE_PM)
            dt.Columns.Add("桩编号", GetType(String))
            dt.Columns.Add("X", GetType(Decimal))
            dt.Columns.Add("Y", GetType(Decimal))
            dt.Columns.Add("桩号", GetType(Decimal))
            dt.Columns.Add("桩宽", GetType(Decimal))
            dt.Columns.Add("转角", GetType(Decimal))
            dt.Columns.Add("块名", GetType(String))

            For Each r As PileRow In target
                ' 坐标保留 4 位小数
                Dim xv As Decimal = Math.Round(CDec(r.X), 4)
                Dim yv As Decimal = Math.Round(CDec(r.Y), 4)
                If swapXY Then
                    Dim t As Decimal = xv : xv = yv : yv = t
                End If
                Dim row As DataRow = dt.NewRow()
                row("桩编号") = r.Name
                row("X") = xv
                row("Y") = yv
                row("桩号") = CDec(Math.Round(r.Station, 4))
                row("桩宽") = CDec(Math.Round(r.Width, 4))
                row("转角") = CDec(Math.Round(r.AngleDeg, 4))
                row("块名") = r.BlockName
                dt.Rows.Add(row)
            Next

            ' 中心线 DataTable：所选平面布置多段线的顶点 x/y（工作表 抗滑桩中心线）
            Dim dt_pm As New System.Data.DataTable(SHEET_PILE_CENTER)
            dt_pm.Columns.Add("ID", GetType(Integer))
            dt_pm.Columns.Add("x", GetType(Decimal))
            dt_pm.Columns.Add("y", GetType(Decimal))
            Dim centerIdx As Integer = 0
            For Each p As Point2d In layoutPts
                Dim cRow As DataRow = dt_pm.NewRow()
                cRow("ID") = centerIdx
                centerIdx += 1
                cRow("x") = Math.Round(CDec(p.X), 4)
                cRow("y") = Math.Round(CDec(p.Y), 4)
                dt_pm.Rows.Add(cRow)
            Next

            ' 选择保存路径，默认文件名“前缀_抗滑桩平面数据”
            Dim dwgDir As String = Path.GetDirectoryName(db.Filename)
            If String.IsNullOrEmpty(dwgDir) Then
                dwgDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            End If

            Dim sfd As New System.Windows.Forms.SaveFileDialog()
            sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            sfd.FileName = app_name_simple & "_抗滑桩平面数据"
            sfd.InitialDirectory = dwgDir
            If sfd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                ed.WriteMessage(vbLf & "已取消导出。")
                Return
            End If

            Dim filePath As String = sfd.FileName
            If Not filePath.ToLowerInvariant().EndsWith(".xlsx") Then filePath &= ".xlsx"

            Dim dsOut As New System.Data.DataSet()
            dsOut.Tables.Add(dt)
            dsOut.Tables.Add(dt_pm)
            Dim sheetNames As New ArrayList()
            sheetNames.Add(SHEET_PILE_PM)
            sheetNames.Add(SHEET_PILE_CENTER)

            If Export_dataset_to_excel(dsOut, filePath, sheetNames) Then
                ed.WriteMessage(vbLf & "导出完成，共 " & dt.Rows.Count & " 根桩，文件：" & filePath)
            Else
                ed.WriteMessage(vbLf & "导出失败，文件可能被占用：" & filePath)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导出出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>临时存放桩编号、坐标、桩宽、转角(度)、块名与沿程里程桩号</summary>
    Private Class PileRow
        Public Name As String
        Public X As Double
        Public Y As Double
        Public Width As Double
        Public Station As Double
        Public AngleDeg As Double
        Public BlockName As String
        Public Sub New(name As String, x As Double, y As Double, width As Double, station As Double,
                       angleDeg As Double, blockName As String)
            Me.Name = name
            Me.X = x
            Me.Y = y
            Me.Width = width
            Me.Station = station
            Me.AngleDeg = angleDeg
            Me.BlockName = blockName
        End Sub
    End Class

    ''' <summary>单选一条多段线。</summary>
    Private Function SelectLayoutPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prompt)
        opt.SetRejectMessage(vbLf & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>读取多段线顶点（XY 平面）。</summary>
    Private Function ReadVertices(tr As Transaction, id As ObjectId) As List(Of Point2d)
        Dim pts As New List(Of Point2d)()
        Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForRead), Entity)
        Dim pl As Polyline = CType(ent, Polyline)
        For i = 0 To pl.NumberOfVertices - 1
            Dim p3 As Point3d = pl.GetPoint3dAt(i)
            pts.Add(New Point2d(p3.X, p3.Y))
        Next
        Return pts
    End Function

    ''' <summary>
    ''' 计算点在多段线上的投影点，返回自起点沿多段线的里程（弧长）。
    ''' 点不在线上时取最近线段的投影位置。
    ''' </summary>
    Private Function PolylineStation(pts As List(Of Point2d), pt As Point2d) As Double
        If pts Is Nothing OrElse pts.Count = 0 Then Return 0.0
        If pts.Count = 1 Then Return 0.0

        ' 各顶点累计弧长
        Dim cum As New List(Of Double)()
        cum.Add(0.0)
        For i = 1 To pts.Count - 1
            cum.Add(cum(i - 1) + pts(i - 1).GetDistanceTo(pts(i)))
        Next

        Dim bestSeg As Integer = 0
        Dim bestT As Double = 0.0
        Dim bestD As Double = Double.MaxValue

        For seg = 0 To pts.Count - 2
            Dim a As Point2d = pts(seg)
            Dim b As Point2d = pts(seg + 1)
            Dim dx As Double = b.X - a.X
            Dim dy As Double = b.Y - a.Y
            Dim len2 As Double = dx * dx + dy * dy
            Dim t As Double = 0.0
            If len2 > 1E-12 Then
                t = ((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / len2
                t = Math.Max(0.0, Math.Min(1.0, t))
            End If
            Dim px As Double = a.X + t * dx
            Dim py As Double = a.Y + t * dy
            Dim d As Double = (pt.X - px) * (pt.X - px) + (pt.Y - py) * (pt.Y - py)
            If d < bestD Then
                bestD = d
                bestSeg = seg
                bestT = t
            End If
        Next

        Dim segLen As Double = pts(bestSeg).GetDistanceTo(pts(bestSeg + 1))
        Return cum(bestSeg) + segLen * bestT
    End Function

    ''' <summary>从块名解析桩宽：前缀_方桩_高_宽 取末段宽度；前缀_圆桩_直径 取直径。</summary>
    Private Shared Function ParseWidth(blockName As String) As Double
        If String.IsNullOrEmpty(blockName) Then Return 0.0
        Dim parts As String() = blockName.Split("_"c)
        If parts.Length < 2 Then Return 0.0
        Dim v As Double
        If Double.TryParse(parts(parts.Length - 1), NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return 0.0
    End Function

    ''' <summary>桩编号自然排序：拆成“前缀 + 尾部数字”，先比前缀再比数字。</summary>
    Private Shared Function ComparePileNo(x As String, y As String) As Integer
        Dim px As String = "", py As String = ""
        Dim nx As Integer = 0, ny As Integer = 0
        Dim xHas As Boolean = SplitPileNo(x, px, nx)
        Dim yHas As Boolean = SplitPileNo(y, py, ny)
        If xHas AndAlso yHas Then
            Dim c As Integer = String.CompareOrdinal(px, py)
            If c <> 0 Then Return c
            Return nx.CompareTo(ny)
        End If
        Return String.CompareOrdinal(x, y)
    End Function

    ''' <summary>拆分桩编号：前缀=开头非数字部分，数字=尾部连续数字；无尾部数字返回 False。</summary>
    Private Shared Function SplitPileNo(s As String, ByRef prefix As String, ByRef num As Integer) As Boolean
        prefix = ""
        num = 0
        If String.IsNullOrEmpty(s) Then Return False
        Dim i As Integer = 0
        While i < s.Length AndAlso Not Char.IsDigit(s(i))
            i += 1
        End While
        prefix = s.Substring(0, i)
        If i >= s.Length Then Return False
        Return Integer.TryParse(s.Substring(i), num)
    End Function

End Class
