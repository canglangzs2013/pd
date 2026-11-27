Imports System.Collections
Imports System.Data
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput
Imports DataTable = System.Data.DataTable

''' <summary>
''' 挡墙平面布置线导出命令：rwpm。
''' 选择一条多段线，提取顶点坐标与自起点累计里程（桩号），导出到 xlsx；
''' 工作表「挡墙坐标」，默认文件名「挡墙平面数据」。
''' </summary>
Public Class Class_RetainPlane

    <CommandMethod("rwpm")>
    Public Sub ExportPlaneLine()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "导出挡墙平面布置线 rwpm")

        Try
            Dim layoutId As ObjectId
            If Not SelectPolyline(ed, "请选择挡墙平面布置多段线: ", layoutId) Then Return

            Dim pts As List(Of Point2d)
            Using tr0 As Transaction = db.TransactionManager.StartTransaction()
                pts = ReadVertices(tr0, layoutId)
                tr0.Commit()
            End Using
            If pts.Count = 0 Then
                ed.WriteMessage(vbLf & "所选多段线没有顶点，命令退出。") : Return
            End If

            Dim dt As New DataTable(DT_PM)
            dt.Columns.Add("id", GetType(Integer))
            dt.Columns.Add("x", GetType(Decimal))
            dt.Columns.Add("y", GetType(Decimal))
            dt.Columns.Add("桩号", GetType(Decimal))
            dt.Columns.Add("挡墙高度dh_dq", GetType(Decimal))
            dt.Columns.Add("挡墙长度L", GetType(Decimal))
            dt.Columns.Add("起始挡墙顶高程", GetType(Decimal))
            dt.Columns.Add("终止挡墙顶高程", GetType(Decimal))

            Dim station As Decimal = 0D
            For i As Integer = 0 To pts.Count - 1
                If i > 0 Then station += CDec(pts(i - 1).GetDistanceTo(pts(i)))
                Dim row As DataRow = dt.NewRow()
                row("id") = i
                row("x") = Math.Round(CDec(pts(i).X), 4)
                row("y") = Math.Round(CDec(pts(i).Y), 4)
                row("桩号") = Math.Round(station, 4)
                dt.Rows.Add(row)
            Next

            Dim dwgDir As String = Path.GetDirectoryName(db.Filename)
            If String.IsNullOrEmpty(dwgDir) Then
                dwgDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            End If

            Dim sfd As New System.Windows.Forms.SaveFileDialog()
            sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            sfd.FileName = "挡墙平面数据"
            sfd.InitialDirectory = dwgDir
            sfd.Title = prefix_name & "选择挡墙平面数据保存位置"
            If sfd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                ed.WriteMessage(vbLf & "已取消导出。") : Return
            End If

            Dim filePath As String = sfd.FileName
            If Not filePath.ToLowerInvariant().EndsWith(".xlsx") Then filePath &= ".xlsx"
            If Not IsFileWritable(filePath) Then
                ed.WriteMessage(vbLf & "文件被占用，请先关闭后重试：" & filePath) : Return
            End If

            Dim dsOut As New DataSet()
            dsOut.Tables.Add(dt)
            Dim sheetNames As New ArrayList()
            sheetNames.Add(SHEET_PM)

            If Export_dataset_to_excel(dsOut, filePath, sheetNames) Then
                ed.WriteMessage(vbLf & prefix_name & "平面布置线导出完成，共 " & dt.Rows.Count & " 个顶点，文件：" & filePath)
            Else
                ed.WriteMessage(vbLf & "导出失败：" & ExportLastError)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导出出错：" & ex.Message)
        End Try
    End Sub

End Class
