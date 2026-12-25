Imports System.IO
Imports System.Text
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 隧洞断面绘图命令：tndraw。
''' 先用 NetDXF 在离屏文档中按旧程序几何口径生成断面，临时 DXF 读入侧库后，
''' 由用户指定绘图区域左下角，再整体 Insert 到当前图纸；不改动既有边坡、挡墙、桩模块。
''' </summary>
Public Class ClassTunnelDraw

    <CommandMethod("TUDRW")>
    Public Sub DrawTunnel()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制隧洞断面 tndraw")

        Dim tempDxf As String = String.Empty
        Dim tempError As String = String.Empty
        Dim jsonPath As String = String.Empty
        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "隧洞参数文件 (*.json)|*.json"
            ofd.Title = prefix_name & "选择隧洞参数文件"
            ofd.CheckFileExists = True
            ofd.CheckPathExists = True
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            jsonPath = ofd.FileName

            Dim p As TunnelParams = TunnelDataHelper.LoadParams(jsonPath)
            If p.Width <= 0 OrElse p.Height <= 0 OrElse p.AngleTop <= 0 OrElse p.AngleTop > 180 Then
                ed.WriteMessage(vbLf & "隧洞宽度、直墙高度或顶拱角度参数无效，命令退出。")
                Return
            End If

            Dim builder As New TunnelDxfBuilder(p)
            Dim dxfDoc As netDxf.DxfDocument = builder.Build()
            Dim dt As System.Data.DataTable = TunnelQuantityCalculator.CreateRows(p, builder)
            builder.AddReportText(dxfDoc, BuildReportText(dt))

            Dim minX As Double, minY As Double, maxX As Double, maxY As Double
            builder.GetBounds(minX, minY, maxX, maxY)

            Dim ox As Double = 0.0
            Dim oy As Double = 0.0
            If Not PromptHelper.GetLowerLeft(ed, "请选择绘图区域左下角 <回车按原坐标绘制>: ", minX, minY, ox, oy) Then Return

            tempDxf = Path.Combine(Path.GetTempPath(), "Tunnel_" & Guid.NewGuid().ToString("N") & ".dxf")
            tempError = Path.Combine(Path.GetTempPath(), "Tunnel_" & Guid.NewGuid().ToString("N") & ".err")
            dxfDoc.Save(tempDxf)
            File.WriteAllText(tempError, String.Empty)

            Using srcDb As New Database(False, True)
                srcDb.DxfIn(tempDxf, tempError)
                Dim transform As Matrix3d = Matrix3d.Displacement(New Vector3d(ox, oy, 0.0))

                Using tr As Transaction = db.TransactionManager.StartTransaction()
                    db.Insert(transform, srcDb, True)
                    tr.Commit()
                End Using
            End Using

            ' 绘制完成后把本次粘贴的隧洞断面居中显示
            ViewHelper.ZoomToExtents(ed, New Extents3d(
                New Point3d(minX + ox, minY + oy, 0),
                New Point3d(maxX + ox, maxY + oy, 0)), False)
            ExportQuantity(dt, jsonPath, ed)
            ed.WriteMessage(vbLf & prefix_name & "隧洞断面已按 NetDXF 侧库粘贴完成。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "隧洞绘图出错：" & ex.GetType().Name & "：" & ex.Message)
            If ex.InnerException IsNot Nothing Then
                ed.WriteMessage(vbLf & "内部错误：" & ex.InnerException.Message)
            End If
            ed.WriteMessage(vbLf & ex.StackTrace)
        Finally
            DeleteTempFile(tempDxf)
            DeleteTempFile(tempError)
        End Try
    End Sub

    Private Sub ExportQuantity(dt As System.Data.DataTable, jsonPath As String, ed As Editor)
        If dt Is Nothing OrElse dt.Rows.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "本次参数未生成可导出的隧洞工程量。")
            Return
        End If

        Dim baseName As String = Path.GetFileNameWithoutExtension(jsonPath)
        Using sfd As New System.Windows.Forms.SaveFileDialog()
            sfd.Filter = "Excel 工作簿 (*.xlsx)|*.xlsx"
            sfd.Title = prefix_name & "选择隧洞工程量表保存位置"
            sfd.FileName = baseName & ".xlsx"
            sfd.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(jsonPath))
            sfd.DefaultExt = ".xlsx"
            sfd.AddExtension = True
            If sfd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                ed.WriteMessage(vbLf & prefix_name & "已跳过工程量表导出。")
                Return
            End If

            Try
                TunnelExcelExporter.Export(dt, sfd.FileName, baseName)
                ed.WriteMessage(vbLf & prefix_name & "隧洞工程量表已保存：" & sfd.FileName)
            Catch ex As System.Exception
                ed.WriteMessage(vbLf & "工程量表导出失败：" & ex.Message)
                System.Windows.Forms.MessageBox.Show("工程量表导出失败：" & ex.Message, prefix_name,
                                System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning)
            End Try
        End Using
    End Sub

    Private Shared Function BuildReportText(dt As System.Data.DataTable) As String
        If dt Is Nothing OrElse dt.Rows.Count = 0 Then Return String.Empty

        Dim sb As New StringBuilder()
        sb.AppendLine("========== 延米工程量统计表 ==========")
        For Each row As System.Data.DataRow In dt.Rows
            Dim name As String = row("项目名称").ToString().Trim()
            Dim unit As String = row("单位").ToString().Trim()
            Dim qty As Double = Convert.ToDouble(row("数量"))
            Dim remark As String = row("备注").ToString().Trim()
            Dim line As String = $"{name}: {qty:F3} {unit}"
            If Not String.IsNullOrEmpty(remark) Then line &= "  " & remark
            sb.AppendLine(line)
        Next

        Return sb.ToString().Replace(vbCrLf, "\P").Replace(vbLf, "\P")
    End Function

    Private Shared Sub DeleteTempFile(path As String)
        If String.IsNullOrEmpty(path) Then Return
        Try
            If File.Exists(path) Then File.Delete(path)
        Catch
        End Try
    End Sub
End Class
