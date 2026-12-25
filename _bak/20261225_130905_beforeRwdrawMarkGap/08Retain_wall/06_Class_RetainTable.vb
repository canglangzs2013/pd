Imports System.Data
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput
Imports DataTable = System.Data.DataTable

''' <summary>
''' 挡墙设计坐标表绘制命令：rwtb。
''' 选择挡墙平面数据文件，读取「挡墙设计坐标表」，按点选左下角把表格绘制到 CAD；回车按原坐标绘制。
''' </summary>
Public Class Class_RetainTable

    <CommandMethod("RWTAB")>
    Public Sub DrawRetainTable()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制挡墙设计坐标表 rwtb")

        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = prefix_name & "选择挡墙平面数据文件（含「挡墙设计坐标表」）"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return

            Dim ds As DataSet = Read_Xlsx_To_DataSet(ofd.FileName)
            Dim dtSt As DataTable = GetSheet(ds, SHEET_ST)
            If dtSt Is Nothing OrElse dtSt.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "文件缺少「挡墙设计坐标表」，命令退出。") : Return
            End If

            FormatStationColumn(dtSt, "桩号起始")
            FormatStationColumn(dtSt, "桩号终止")

            Dim pt As Point3d
            If Not PromptHelper.GetPointRequired(ed, "请选择绘图区域左下角: ", pt) Then Return

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                TableHelper.DrawDataTable(btr, tr, db, dtSt, pt)
                tr.Commit()
            End Using
            ' 绘制完成后把刚绘制的表格居中显示
            Dim sz As Double() = TableHelper.MeasureDataTable(dtSt)
            ViewHelper.ZoomToExtents(ed, New Extents3d(
                New Point3d(pt.X, pt.Y, 0), New Point3d(pt.X + sz(0), pt.Y + sz(1), 0)), False)
            ed.WriteMessage(vbLf & prefix_name & "设计坐标表绘制完成，共 " & dtSt.Rows.Count & " 行。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘图出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>把指定桩号列中的纯数字里程转为 K+ 桩号文本；已是桩号文本的保持不变。</summary>
    Private Sub FormatStationColumn(dt As DataTable, colName As String)
        If Not dt.Columns.Contains(colName) Then Return
        Dim col As System.Data.DataColumn = dt.Columns(colName)
        For Each row As DataRow In dt.Rows
            Dim s As String = row(col).ToString().Trim()
            Dim v As Decimal
            If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then
                row(col) = StationHelper.FormatStation(v)
            End If
        Next
    End Sub

End Class
