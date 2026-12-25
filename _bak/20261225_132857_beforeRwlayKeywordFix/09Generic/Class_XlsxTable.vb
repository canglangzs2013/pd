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
''' 通用 xlsx 表格绘制命令：xltb。
''' 选择 xlsx 文件后列出全部非空工作表，由用户选择要绘制的表；
''' 载入临时 DataTable（列结构沿用工作表首行表头），点选绘图左下角后调用通用表格助手绘制。
''' </summary>
Public Class Class_XlsxTable

    <CommandMethod("MXXLS")>
    Public Sub DrawXlsxTable()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "读取 xlsx 绘制表格 xltb")

        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx;*.xls)|*.xlsx;*.xls"
            ofd.Title = prefix_name & "选择要出表的 Excel 文件"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return

            Dim ds As DataSet = Read_Xlsx_To_DataSet(ofd.FileName)
            Dim sheets As List(Of DataTable) = ds.Tables.Cast(Of DataTable)().
                Where(Function(t) t.Rows.Count > 0).ToList()
            If sheets.Count = 0 Then
                ed.WriteMessage(vbLf & "文件中没有非空工作表，命令退出。") : Return
            End If

            ed.WriteMessage(vbLf & prefix_name & "非空工作表：")
            For i As Integer = 0 To sheets.Count - 1
                ed.WriteMessage(vbLf & "  " & (i + 1) & ". " & sheets(i).TableName)
            Next

            Dim opt As New PromptStringOptions(vbLf & prefix_name & "请输入要绘制的工作表序号或表名: ")
            opt.AllowSpaces = False
            Dim res As PromptResult = ed.GetString(opt)
            If res.Status = PromptStatus.Cancel Then Return

            Dim input As String = res.StringResult.Trim()
            Dim sel As DataTable = Nothing
            Dim selNo As Integer
            If Integer.TryParse(input, NumberStyles.Any, CultureInfo.InvariantCulture, selNo) AndAlso
               selNo >= 1 AndAlso selNo <= sheets.Count Then
                sel = sheets(selNo - 1)
            Else
                For Each t As DataTable In sheets
                    If String.Equals(t.TableName.Trim(), input, StringComparison.OrdinalIgnoreCase) Then
                        sel = t : Exit For
                    End If
                Next
            End If
            If sel Is Nothing Then
                ed.WriteMessage(vbLf & "工作表无效，命令退出。") : Return
            End If

            Dim dt_temp As DataTable = sel.Copy()

            Dim pt As Point3d
            If Not PromptHelper.GetPointRequired(ed, "请选择绘图区域左下角: ", pt) Then Return

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                TableHelper.DrawDataTable(btr, tr, db, dt_temp, pt)
                tr.Commit()
            End Using
            ' 绘制完成后把刚绘制的表格居中显示
            Dim sz As Double() = TableHelper.MeasureDataTable(dt_temp)
            ViewHelper.ZoomToExtents(ed, New Extents3d(
                New Point3d(pt.X, pt.Y, 0), New Point3d(pt.X + sz(0), pt.Y + sz(1), 0)), False)
            ed.WriteMessage(vbLf & prefix_name & "表格绘制完成：" & dt_temp.TableName & "，共 " &
                            dt_temp.Rows.Count & " 行。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘图出错：" & ex.Message)
        End Try
    End Sub

End Class
