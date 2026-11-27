Imports System.Collections
Imports System.Data
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.EditorInput
Imports DataTable = System.Data.DataTable

''' <summary>
''' 挡墙设计坐标匹配命令：rwst。
''' 先选挡墙平面数据文件（挡墙中心线坐标 / dt_dq_pm），再选挡墙纵断面成果文件（挡墙成果）；
''' 校验纵断面终止桩号末值不超过平面线终点里程，按桩号在平面线上线性插值起止坐标，
''' 生成「挡墙设计坐标表」（含挡墙长度、起止顶高程）并覆盖保存回平面数据文件。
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
            Dim planePath As String = PickXlsx(prefix_name & "选择挡墙平面数据文件（含「挡墙中心线坐标」表）")
            If String.IsNullOrEmpty(planePath) Then Return
            Dim dsPlane As DataSet = Read_Xlsx_To_DataSet(planePath)
            Dim dtPm As DataTable = GetSheet(dsPlane, SHEET_PM)
            If dtPm Is Nothing OrElse dtPm.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "平面数据文件缺少「挡墙中心线坐标」表，命令退出。") : Return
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

            ' 4. 组装设计坐标表：编号 / 起止桩号取自成果，平面坐标按桩号插值，挡墙属性随段一并带出
            Dim dtSt As New DataTable(DT_ST)
            dtSt.Columns.Add("挡墙编号", GetType(Integer))
            dtSt.Columns.Add("分段号", GetType(String))
            dtSt.Columns("挡墙编号").Caption = "挡墙编号"
            dtSt.Columns("分段号").Caption = "分段号"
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
            dtSt.Columns.Add("挡墙长度L", GetType(Decimal))
            dtSt.Columns.Add("起始挡墙顶高程", GetType(Decimal))
            dtSt.Columns.Add("终止挡墙顶高程", GetType(Decimal))
            dtSt.Columns("挡墙长度L").Caption = "挡墙长度(m)"
            dtSt.Columns("起始挡墙顶高程").Caption = "起始顶高程(m)"
            dtSt.Columns("终止挡墙顶高程").Caption = "终止顶高程(m)"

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
                row("分段号") = Cell(r, "分段号")
                row("桩号起始") = Math.Round(st0.Value, 4)
                row("桩号终止") = Math.Round(st1.Value, 4)
                SetCoord(row, "pm_x_start", x0) : SetCoord(row, "pm_y_start", y0)
                SetCoord(row, "pm_x_end", x1) : SetCoord(row, "pm_y_end", y1)
                CopyResultVal(row, "挡墙长度L", Cell(r, "挡墙长度L"), 2)
                CopyResultVal(row, "起始挡墙顶高程", Cell(r, "起始挡墙顶高程"), 2)
                CopyResultVal(row, "终止挡墙顶高程", Cell(r, "终止挡墙顶高程"), 2)
                dtSt.Rows.Add(row)
            Next

            If dtSt.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "没有可匹配的挡墙分段，命令退出。") : Return
            End If

            ' 5. 覆盖保存回平面数据文件：保留原有表，替换「挡墙设计坐标表」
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
                ed.WriteMessage(vbLf & prefix_name & "设计坐标匹配完成，共 " & dtSt.Rows.Count & " 道挡墙，已保存：" & planePath)
            Else
                ed.WriteMessage(vbLf & "保存失败：" & ExportLastError)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "处理出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>成果数值写入结果行：可解析则按指定位数四舍五入，否则写 DBNull。</summary>
    Private Shared Sub CopyResultVal(row As DataRow, col As String, text As String, Optional digits As Integer = 4)
        Dim v As Decimal? = ToDec(text)
        If v.HasValue Then
            row(col) = Math.Round(v.Value, digits)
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
