Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 锚杆挡墙命令1：mgexp  导出立面数据到数据文件
''' 分别选择设计顶纵线、设计底纵线存入 dt_sqx_yt / dt_sqx_yb（x、y，Decimal）；
''' 点选起讫位置并校验 X 落在两条纵线范围内；dt_x_start_end 记录 x_start、x_end（一行）；
''' 导出为 xlsx（工作表：设计顶纵线 / 设计底纵线 / 起讫位置）。
''' </summary>
Public Class Class_wallexport

    <CommandMethod("mgexp")>
    Public Sub ExportWallProfile()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "导出锚杆挡墙立面数据 mgexp")

        Try
            ' 1. 分别选择设计顶纵线、设计底纵线
            Dim topId As ObjectId
            If Not SelectPolyline(ed, "请选择设计顶纵线: ", topId) Then Return
            Dim bottomId As ObjectId
            If Not SelectPolyline(ed, "请选择设计底纵线: ", bottomId) Then Return

            Dim dtYt As System.Data.DataTable
            Dim dtYb As System.Data.DataTable
            Using tr0 As Transaction = db.TransactionManager.StartTransaction()
                dtYt = BuildProfile(tr0, topId)
                dtYb = BuildProfile(tr0, bottomId)
                tr0.Commit()
            End Using

            If dtYt.Rows.Count = 0 OrElse dtYb.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "纵线无顶点，命令退出。")
                Return
            End If

            ' 高程换算：选已知高程点，按绘图 Y 与实际高程求偏移量，统一换算各线 y
            Dim yOff As Decimal? = GetElevationOffset(ed)
            If yOff Is Nothing Then Return
            ApplyYOffset(dtYt, yOff.Value)
            ApplyYOffset(dtYb, yOff.Value)

            ' 2. 点选起始位置，校验 X ≥ 两条纵线起始 X
            Dim pStart As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择锚杆挡墙起始位置: ")
            If pStart.Status <> PromptStatus.OK Then Return
            Dim xStart As Double = pStart.Value.X
            If xStart < MinX(dtYt) - 0.000001 OrElse xStart < MinX(dtYb) - 0.000001 Then
                ed.WriteMessage(vbLf & "起始位置 X 小于纵线起始 X，命令退出。")
                Return
            End If

            ' 3. 点选终止位置，校验 X ≤ 两条纵线终止 X
            Dim pEnd As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择锚杆挡墙终止位置: ")
            If pEnd.Status <> PromptStatus.OK Then Return
            Dim xEnd As Double = pEnd.Value.X
            If xEnd > MaxX(dtYt) + 0.000001 OrElse xEnd > MaxX(dtYb) + 0.000001 Then
                ed.WriteMessage(vbLf & "终止位置 X 大于纵线终止 X，命令退出。")
                Return
            End If
            If xEnd <= xStart + 0.000001 Then
                ed.WriteMessage(vbLf & "终止位置必须大于起始位置，命令退出。")
                Return
            End If

            ' 4. 起讫位置表（一行，x_start / x_end，Decimal）
            Dim dtSE As New System.Data.DataTable("起讫位置")
            dtSE.Columns.Add("x_start", GetType(Decimal))
            dtSE.Columns.Add("x_end", GetType(Decimal))
            Dim rowSE As System.Data.DataRow = dtSE.NewRow()
            rowSE("x_start") = Math.Round(CDec(xStart), 4)
            rowSE("x_end") = Math.Round(CDec(xEnd), 4)
            dtSE.Rows.Add(rowSE)

            ' 5. 装入 DataSet 并导出
            dtYt.TableName = "设计顶纵线"
            dtYb.TableName = "设计底纵线"

            Dim ds As New System.Data.DataSet()
            Dim sheetNames As New ArrayList()
            ds.Tables.Add(dtYt) : sheetNames.Add("设计顶纵线")
            ds.Tables.Add(dtYb) : sheetNames.Add("设计底纵线")
            ds.Tables.Add(dtSE) : sheetNames.Add("起讫位置")

            Dim dwgDir As String = Path.GetDirectoryName(db.Filename)
            If String.IsNullOrEmpty(dwgDir) Then
                dwgDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            End If

            Dim sfd As New System.Windows.Forms.SaveFileDialog()
            sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            sfd.FileName = app_name_simple & "_锚杆挡墙立面数据"
            sfd.InitialDirectory = dwgDir
            If sfd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                ed.WriteMessage(vbLf & "已取消导出。")
                Return
            End If

            Dim filePath As String = sfd.FileName
            If Not filePath.ToLowerInvariant().EndsWith(".xlsx") Then filePath &= ".xlsx"

            If Export_dataset_to_excel(ds, filePath, sheetNames) Then
                ed.WriteMessage(vbLf & "导出完成：顶纵线 " & dtYt.Rows.Count & " 点，底纵线 " &
                                dtYb.Rows.Count & " 点，起讫 X=[" &
                                rowSE("x_start").ToString() & ", " & rowSE("x_end").ToString() &
                                "]，文件：" & filePath)
            Else
                ed.WriteMessage(vbLf & "导出失败，文件可能被占用：" & filePath)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导出出错：" & ex.Message)
        End Try
    End Sub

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

    ''' <summary>读取多段线顶点，生成 x/y 表（Decimal）并按 x 升序。</summary>
    Private Function BuildProfile(tr As Transaction, id As ObjectId) As System.Data.DataTable
        Dim dt As New System.Data.DataTable()
        dt.Columns.Add("x", GetType(Decimal))
        dt.Columns.Add("y", GetType(Decimal))

        Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForRead), Entity)
        Dim pl As Polyline = CType(ent, Polyline)
        For n As Integer = 0 To pl.NumberOfVertices - 1
            Dim p3 As Point3d = pl.GetPoint3dAt(n)
            Dim dr As System.Data.DataRow = dt.NewRow()
            dr("x") = Math.Round(CDec(p3.X), 4)
            dr("y") = Math.Round(CDec(p3.Y), 4)
            dt.Rows.Add(dr)
        Next

        dt.DefaultView.Sort = "x ASC"
        Return dt.DefaultView.ToTable()
    End Function

    ''' <summary>取 x 列最小值。</summary>
    Private Shared Function MinX(dt As System.Data.DataTable) As Decimal
        Dim v As Decimal? = Nothing
        For Each r As System.Data.DataRow In dt.Rows
            Dim x As Decimal? = ToDec(r("x").ToString())
            If x.HasValue AndAlso (Not v.HasValue OrElse x.Value < v.Value) Then v = x.Value
        Next
        Return If(v.HasValue, v.Value, 0D)
    End Function

    ''' <summary>取 x 列最大值。</summary>
    Private Shared Function MaxX(dt As System.Data.DataTable) As Decimal
        Dim v As Decimal? = Nothing
        For Each r As System.Data.DataRow In dt.Rows
            Dim x As Decimal? = ToDec(r("x").ToString())
            If x.HasValue AndAlso (Not v.HasValue OrElse x.Value > v.Value) Then v = x.Value
        Next
        Return If(v.HasValue, v.Value, 0D)
    End Function

    Private Shared Function ToDec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, Globalization.NumberStyles.Any, Globalization.CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

    ''' <summary>选一个已知高程点：取其绘图 Y(y1)，录入实际高程(y2)，返回偏移量 y2-y1；取消返回 Nothing。</summary>
    Private Shared Function GetElevationOffset(ed As Editor) As Decimal?
        Dim pOpt As New PromptPointOptions(vbLf & prefix_name & "请选择一个已知高程点: ")
        Dim pRes As PromptPointResult = ed.GetPoint(pOpt)
        If pRes.Status <> PromptStatus.OK Then Return Nothing
        Dim y1 As Decimal = CDec(pRes.Value.Y)

        Dim eOpt As New PromptDoubleOptions(vbLf & prefix_name & "请输入该点的实际高程值: ")
        eOpt.AllowNone = False
        Dim eRes As PromptDoubleResult = ed.GetDouble(eOpt)
        If eRes.Status = PromptStatus.Cancel Then Return Nothing
        Dim y2 As Decimal = CDec(If(eRes.Status = PromptStatus.OK, eRes.Value, 0.0))

        Return y2 - y1
    End Function

    ''' <summary>对表内所有 y 值叠加高程偏移量（保留 4 位小数）。</summary>
    Private Shared Sub ApplyYOffset(dt As System.Data.DataTable, offset As Decimal)
        If dt Is Nothing Then Return
        For Each r As DataRow In dt.Rows
            Dim v As Decimal? = ToDec(r("y").ToString())
            If v.HasValue Then r("y") = Math.Round(v.Value + offset, 4)
        Next
    End Sub

End Class
