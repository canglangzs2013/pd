Imports System.Collections
Imports System.Data
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.EditorInput
Imports DataTable = System.Data.DataTable

''' <summary>
''' 挡墙桩号坐标匹配命令：rwst。
''' 先选挡墙平面数据文件（挡墙坐标 / dt_dq_pm），再选挡墙纵断面成果文件（挡墙成果）；
''' 校验纵断面终止桩号末值不超过平面线终点里程，按桩号在平面线上线性插值起止坐标，
''' 生成「桩号坐标」表并覆盖保存回平面数据文件。
''' </summary>
Public Class Class_RetainMatch

    <CommandMethod("rwst")>
    Public Sub MatchStationCoords()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "挡墙平面坐标计算 rwst")

        Try
            ' 1. 选择挡墙平面数据文件
            Dim planePath As String = PickXlsx(prefix_name & "选择挡墙平面数据文件（含「挡墙坐标」表）")
            If String.IsNullOrEmpty(planePath) Then Return
            Dim dsPlane As DataSet = Read_Xlsx_To_DataSet(planePath)
            Dim dtPm As DataTable = GetSheet(dsPlane, SHEET_PM)
            If dtPm Is Nothing OrElse dtPm.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "平面数据文件缺少「挡墙坐标」表，命令退出。") : Return
            End If

            ' 2. 选择挡墙纵断面成果文件
            Dim finalPath As String = PickXlsx(prefix_name & "选择挡墙纵断面数据文件（含「挡墙成果」表）")
            If String.IsNullOrEmpty(finalPath) Then Return
            Dim dsFinal As DataSet = Read_Xlsx_To_DataSet(finalPath)
            Dim dtFinal As DataTable = GetSheet(dsFinal, SHEET_FINAL)
            If dtFinal Is Nothing OrElse dtFinal.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "纵断面数据文件缺少「挡墙成果」表，命令退出。") : Return
            End If

            ' 3. 校验：纵断面终止桩号末值 ≤ 平面线终点里程
            Dim planeEnd As Decimal? = LastStation(dtPm, "桩号")
            Dim finalEnd As Decimal? = LastStation(dtFinal, "终止桩号")
            If Not planeEnd.HasValue OrElse Not finalEnd.HasValue Then
                ed.WriteMessage(vbLf & "桩号数据为空，无法校验，命令退出。") : Return
            End If
            If finalEnd.Value > planeEnd.Value + WallGradeHelper.Eps Then
                ed.WriteMessage(vbLf & "桩号有误：纵断面终止桩号 " & StationHelper.FormatStation(finalEnd.Value) &
                                " 超过平面布置线终点 " & StationHelper.FormatStation(planeEnd.Value) & "，命令退出。")
                Return
            End If

            ' 4. 回填挡墙属性到平面坐标表：按桩号落入的挡墙区间复制成果表数值
            EnrichPlane(dtPm, dtFinal)

            ' 5. 组装桩号坐标表：编号 / 起止桩号取自成果，平面坐标按桩号插值
            Dim dtSt As New DataTable(DT_ST)
            dtSt.Columns.Add("挡墙编号", GetType(Integer))
            dtSt.Columns.Add("桩号起始", GetType(Decimal))
            dtSt.Columns.Add("桩号终止", GetType(Decimal))
            dtSt.Columns.Add("pm_x_start", GetType(Decimal))
            dtSt.Columns.Add("pm_y_start", GetType(Decimal))
            dtSt.Columns.Add("pm_x_end", GetType(Decimal))
            dtSt.Columns.Add("pm_y_end", GetType(Decimal))
            dtSt.Columns("pm_x_start").Caption = "起点X坐标"
            dtSt.Columns("pm_y_start").Caption = "起点Y坐标"
            dtSt.Columns("pm_x_end").Caption = "终点X坐标"
            dtSt.Columns("pm_y_end").Caption = "终点Y坐标"

            For Each r As DataRow In dtFinal.Rows
                Dim noText As String = Cell(r, "挡墙编号")
                Dim st0 As Decimal? = ToDec(Cell(r, "起始桩号"))
                Dim st1 As Decimal? = ToDec(Cell(r, "终止桩号"))
                If Not st0.HasValue OrElse Not st1.HasValue Then Continue For

                Dim x0 As Decimal? = InterpHelper.Interp(dtPm, st0, "桩号", "x")
                Dim y0 As Decimal? = InterpHelper.Interp(dtPm, st0, "桩号", "y")
                Dim x1 As Decimal? = InterpHelper.Interp(dtPm, st1, "桩号", "x")
                Dim y1 As Decimal? = InterpHelper.Interp(dtPm, st1, "桩号", "y")

                Dim row As DataRow = dtSt.NewRow()
                Dim no As Integer
                row("挡墙编号") = If(Integer.TryParse(noText, NumberStyles.Any, CultureInfo.InvariantCulture, no), no, 0)
                row("桩号起始") = Math.Round(st0.Value, 4)
                row("桩号终止") = Math.Round(st1.Value, 4)
                SetCoord(row, "pm_x_start", x0) : SetCoord(row, "pm_y_start", y0)
                SetCoord(row, "pm_x_end", x1) : SetCoord(row, "pm_y_end", y1)
                dtSt.Rows.Add(row)
            Next

            If dtSt.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "没有可匹配的挡墙分段，命令退出。") : Return
            End If

            ' 5. 覆盖保存回平面数据文件：保留原有表，替换「桩号坐标」表
            Dim oldSt As DataTable = GetSheet(dsPlane, SHEET_ST)
            If oldSt IsNot Nothing Then dsPlane.Tables.Remove(oldSt)
            dsPlane.Tables.Add(dtSt)

            Dim sheetNames As New ArrayList()
            For Each t As DataTable In dsPlane.Tables
                sheetNames.Add(If(t Is dtSt, SHEET_ST, t.TableName))
            Next

            If Not IsFileWritable(planePath) Then
                ed.WriteMessage(vbLf & "平面数据文件被占用，请先关闭后重试：" & planePath) : Return
            End If
            If Export_dataset_to_excel(dsPlane, planePath, sheetNames) Then
                ed.WriteMessage(vbLf & prefix_name & "桩号坐标匹配完成，共 " & dtSt.Rows.Count & " 道挡墙，已保存：" & planePath)
            Else
                ed.WriteMessage(vbLf & "保存失败：" & ExportLastError)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "处理出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>把成果表中的挡墙高度、长度、起止顶高程回填到平面坐标表对应桩号行。</summary>
    Private Shared Sub EnrichPlane(dtPm As DataTable, dtFinal As DataTable)
        EnsurePlaneColumn(dtPm, "挡墙高度dh_dq")
        EnsurePlaneColumn(dtPm, "挡墙长度L")
        EnsurePlaneColumn(dtPm, "起始挡墙顶高程")
        EnsurePlaneColumn(dtPm, "终止挡墙顶高程")

        For Each pm As DataRow In dtPm.Rows
            Dim s As Decimal? = ToDec(Cell(pm, "桩号"))
            If Not s.HasValue Then Continue For
            For Each f As DataRow In dtFinal.Rows
                Dim st0 As Decimal? = ToDec(Cell(f, "起始桩号"))
                Dim st1 As Decimal? = ToDec(Cell(f, "终止桩号"))
                If st0.HasValue AndAlso st1.HasValue AndAlso s >= st0.Value AndAlso s <= st1.Value Then
                    CopyPlaneVal(pm, "挡墙高度dh_dq", Cell(f, "挡墙高度dh_dq"))
                    CopyPlaneVal(pm, "挡墙长度L", Cell(f, "挡墙长度L"))
                    CopyPlaneVal(pm, "起始挡墙顶高程", Cell(f, "起始挡墙顶高程"))
                    CopyPlaneVal(pm, "终止挡墙顶高程", Cell(f, "终止挡墙顶高程"))
                    Exit For
                End If
            Next
        Next
    End Sub

    Private Shared Sub EnsurePlaneColumn(dt As DataTable, name As String)
        If dt.Columns.IndexOf(name) < 0 Then dt.Columns.Add(name, GetType(Decimal))
    End Sub

    Private Shared Sub CopyPlaneVal(row As DataRow, col As String, text As String)
        Dim v As Decimal? = ToDec(text)
        If v.HasValue Then
            row(col) = Math.Round(v.Value, 4)
        Else
            row(col) = System.DBNull.Value
        End If
    End Sub

    ''' <summary>坐标插值为空时写 DBNull，否则四舍五入到 4 位小数。</summary>
    Private Shared Sub SetCoord(row As DataRow, col As String, v As Decimal?)
        If v.HasValue Then
            row(col) = Math.Round(v.Value, 4)
        Else
            row(col) = System.DBNull.Value
        End If
    End Sub

    ''' <summary>弹出 xlsx 选择框；取消返回空串。</summary>
    Private Shared Function PickXlsx(title As String) As String
        Dim ofd As New System.Windows.Forms.OpenFileDialog()
        ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
        ofd.Title = title
        If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return ""
        Return ofd.FileName
    End Function

End Class
