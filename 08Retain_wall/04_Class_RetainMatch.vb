Imports System.Collections
Imports System.Collections.Generic
Imports System.Data
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.EditorInput
Imports DataTable = System.Data.DataTable

''' <summary>
''' 挡墙设计坐标匹配命令：rwst。
''' 先选挡墙平面数据文件（挡墙中心线坐标 / dt_dq_pm），再选挡墙纵断面成果文件（挡墙最终成果）；
''' 校验纵断面终止桩号末值不超过平面线终点里程，按桩号在平面线上线性插值起止坐标，
''' 生成「挡墙设计坐标表」「挡墙平面桩号表」覆盖保存回平面数据文件，并把平面转折点桩号同步插入
''' 纵断面数据文件的「挡墙纵断面桩号表」。
''' </summary>
Public Class Class_RetainMatch

    <CommandMethod("RWXY")>
    Public Sub MatchStationCoords()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "挡墙平面坐标计算 rwst")

        Try
            ' 1. 选择挡墙平面数据文件
            Dim planePath As String = PickXlsx(prefix_name & "选择挡墙平面数据文件（含「挡墙中心线坐标」表）")
            If String.IsNullOrEmpty(planePath) Then Return
            If Not IsFileWritable(planePath) Then
                ed.WriteMessage(vbLf & "平面数据文件被占用，请先关闭后重试：" & planePath) : Return
            End If
            Dim dsPlane As DataSet = Read_Xlsx_To_DataSet(planePath)
            Dim dtPm As DataTable = GetSheet(dsPlane, SHEET_PM)
            If dtPm Is Nothing OrElse dtPm.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "平面数据文件缺少「挡墙中心线坐标」表，命令退出。") : Return
            End If

            ' 2. 选择挡墙纵断面成果文件
            Dim finalPath As String = PickXlsx(prefix_name & "选择挡墙纵断面数据文件（含「" & SHEET_FINAL & "」表）")
            If String.IsNullOrEmpty(finalPath) Then Return
            If Not IsFileWritable(finalPath) Then
                ed.WriteMessage(vbLf & "纵断面数据文件被占用，请先关闭后重试：" & finalPath) : Return
            End If
            Dim dsFinal As DataSet = Read_Xlsx_To_DataSet(finalPath)
            Dim dtFinal As DataTable = GetSheet(dsFinal, SHEET_FINAL)
            If dtFinal Is Nothing OrElse dtFinal.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "纵断面数据文件缺少「" & SHEET_FINAL & "」表，命令退出。") : Return
            End If
            Dim dtLongMark As DataTable = GetSheet(dsFinal, SHEET_PROFILE_MARK)
            If dtLongMark Is Nothing OrElse dtLongMark.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "纵断面数据文件缺少「" & SHEET_PROFILE_MARK & "」表，请先重新运行 rwjs 计算，命令退出。") : Return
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
            dtSt.Columns.Add("挡墙分段名称", GetType(String))
            dtSt.Columns.Add("挡墙名称", GetType(String))
            dtSt.Columns("挡墙分段名称").Caption = "挡墙分段名称"
            dtSt.Columns("挡墙名称").Caption = "挡墙名称"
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
                row("挡墙分段名称") = Cell(r, "挡墙分段名称")
                row("挡墙名称") = Cell(r, "挡墙名称")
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

            ' 5. 构建「挡墙平面桩号表」：桩号 / x / y / 类型 / 标记文字
            Dim dtMark As New DataTable(DT_MARK)
            dtMark.Columns.Add("桩号", GetType(Decimal))
            dtMark.Columns.Add("x", GetType(Decimal))
            dtMark.Columns.Add("y", GetType(Decimal))
            dtMark.Columns.Add("类型", GetType(String))
            dtMark.Columns.Add("标记文字", GetType(String))

            ' 1. 分段起始 / 终止桩号及坐标，标记文字为分段名称+挡墙设计起点/终点
            Dim groups As New Dictionary(Of String, List(Of DataRow))()
            For Each row As DataRow In dtSt.Rows
                Dim key As String = If(String.IsNullOrWhiteSpace(Cell(row, "挡墙分段名称")), Cell(row, "分段号"), Cell(row, "挡墙分段名称"))
                If Not groups.ContainsKey(key) Then groups(key) = New List(Of DataRow)()
                groups(key).Add(row)
            Next
            For Each kv As KeyValuePair(Of String, List(Of DataRow)) In groups
                Dim g As List(Of DataRow) = kv.Value.OrderBy(Function(r) CDec(r("桩号起始"))).ToList()
                AddMarkRow(dtMark, g(0), "桩号起始", "pm_x_start", "pm_y_start", MT_SEG_START, kv.Key & "挡墙设计起点")
                AddMarkRow(dtMark, g(g.Count - 1), "桩号终止", "pm_x_end", "pm_y_end", MT_SEG_END, kv.Key & "挡墙设计终点")
            Next

            ' 2. 补中心线遗漏桩号为平面转折点（已为分段起/终点的不重复添加）
            For Each p As DataRow In dtPm.Rows
                Dim st As Decimal? = ToDec(Cell(p, "桩号"))
                If Not st.HasValue OrElse MarkHasStation(dtMark, st.Value) Then Continue For
                Dim x As Decimal? = ToDec(Cell(p, "x"))
                Dim y As Decimal? = ToDec(Cell(p, "y"))
                AddMarkPoint(dtMark, st.Value, x, y, MT_PLAN, "")
            Next

            ' 3. 补各小挡墙起止桩号（已存在则跳过），类型记为挡墙分割点
            For Each s As DataRow In dtSt.Rows
                Dim st0 As Decimal? = ToDec(Cell(s, "桩号起始"))
                If st0.HasValue AndAlso Not MarkHasStation(dtMark, st0.Value) Then
                    AddMarkPoint(dtMark, st0.Value, ToDec(Cell(s, "pm_x_start")), ToDec(Cell(s, "pm_y_start")), MT_SPLIT, "")
                End If
                Dim st1 As Decimal? = ToDec(Cell(s, "桩号终止"))
                If st1.HasValue AndAlso Not MarkHasStation(dtMark, st1.Value) Then
                    AddMarkPoint(dtMark, st1.Value, ToDec(Cell(s, "pm_x_end")), ToDec(Cell(s, "pm_y_end")), MT_SPLIT, "")
                End If
            Next

            ' 4. 按桩号升序排列
            Dim view As DataView = dtMark.DefaultView
            view.Sort = "桩号"
            dtMark = view.ToTable()

            ' 6. 纵断面桩号表：保留原有分段起止/分割点，替换为本次平面桩号表中的平面转折点桩号
            Dim dtLongNew As DataTable = MergeProfileStations(dtLongMark, dtMark)
            dsFinal.Tables.Remove(dtLongMark)
            dsFinal.Tables.Add(dtLongNew)
            Dim finalNames As New ArrayList()
            For Each t As DataTable In dsFinal.Tables
                finalNames.Add(t.TableName)
            Next

            ' 7. 覆盖保存回平面数据文件：保留原有表，替换「挡墙设计坐标表」「挡墙平面桩号表」
            Dim oldSt As DataTable = GetSheet(dsPlane, SHEET_ST)
            If oldSt IsNot Nothing Then dsPlane.Tables.Remove(oldSt)
            Dim oldMark As DataTable = GetSheet(dsPlane, SHEET_MARK)
            If oldMark IsNot Nothing Then dsPlane.Tables.Remove(oldMark)
            dsPlane.Tables.Add(dtSt)
            dsPlane.Tables.Add(dtMark)

            Dim sheetNames As New ArrayList()
            For Each t As DataTable In dsPlane.Tables
                If t Is dtSt Then
                    sheetNames.Add(SHEET_ST)
                ElseIf t Is dtMark Then
                    sheetNames.Add(SHEET_MARK)
                Else
                    sheetNames.Add(t.TableName)
                End If
            Next

            If Not IsFileWritable(planePath) Then
                ed.WriteMessage(vbLf & "平面数据文件被占用，请先关闭后重试：" & planePath) : Return
            End If
            If Export_dataset_to_excel(dsPlane, planePath, sheetNames) Then
                If Export_dataset_to_excel(dsFinal, finalPath, finalNames) Then
                    ed.WriteMessage(vbLf & prefix_name & "设计坐标匹配完成，共 " & dtSt.Rows.Count & " 道挡墙，已保存：" & planePath)
                    ed.WriteMessage(vbLf & prefix_name & "平面转折点桩号已同步到纵断面桩号表：" & finalPath)
                Else
                    ed.WriteMessage(vbLf & "平面数据已保存，纵断面数据文件保存失败：" & ExportLastError)
                End If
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

    ''' <summary>从设计坐标表行取桩号/坐标追加一条分段桩号表记录。</summary>
    Private Shared Sub AddMarkRow(dt As DataTable, src As DataRow, stCol As String, xCol As String, yCol As String, type As String, mark As String)
        Dim st As Decimal? = ToDec(Cell(src, stCol))
        If Not st.HasValue Then Return
        Dim x As Decimal? = If(src.IsNull(xCol), Nothing, ToDec(Cell(src, xCol)))
        Dim y As Decimal? = If(src.IsNull(yCol), Nothing, ToDec(Cell(src, yCol)))
        AddMarkPoint(dt, st.Value, x, y, type, mark)
    End Sub

    ''' <summary>向分段桩号表追加一条桩号/坐标/类型/标记文字记录。</summary>
    Private Shared Sub AddMarkPoint(dt As DataTable, st As Decimal, x As Decimal?, y As Decimal?, type As String, mark As String)
        Dim r As DataRow = dt.NewRow()
        r("桩号") = Math.Round(st, 4)
        If x.HasValue Then r("x") = Math.Round(x.Value, 4) Else r("x") = System.DBNull.Value
        If y.HasValue Then r("y") = Math.Round(y.Value, 4) Else r("y") = System.DBNull.Value
        r("类型") = type
        r("标记文字") = mark
        dt.Rows.Add(r)
    End Sub

    ''' <summary>重建纵断面桩号表：保留原有分段起止/挡墙分割点行，剔除旧平面转折点后插入本次平面桩号表的平面转折点桩号（标记文字「平面转折」），按桩号升序。</summary>
    Private Shared Function MergeProfileStations(dtLong As DataTable, dtPlaneMark As DataTable) As DataTable
        Dim dt As New DataTable(SHEET_PROFILE_MARK)
        dt.Columns.Add("桩号", GetType(Decimal))
        dt.Columns.Add("类型", GetType(String))
        dt.Columns.Add("标记文字", GetType(String))

        For Each r As DataRow In dtLong.Rows
            Dim st As Decimal? = ToDec(Cell(r, "桩号"))
            If Not st.HasValue OrElse Cell(r, "类型").Trim() = MT_PLAN Then Continue For
            AddLongStationRow(dt, st.Value, Cell(r, "类型"), Cell(r, "标记文字"))
        Next

        For Each r As DataRow In dtPlaneMark.Rows
            If Cell(r, "类型").Trim() <> MT_PLAN Then Continue For
            Dim st As Decimal? = ToDec(Cell(r, "桩号"))
            If Not st.HasValue OrElse MarkHasStation(dt, st.Value) Then Continue For
            AddLongStationRow(dt, st.Value, MT_PLAN, "平面转折")
        Next

        dt.DefaultView.Sort = "桩号 ASC"
        Return dt.DefaultView.ToTable()
    End Function

    ''' <summary>向纵断面桩号表追加一行（桩号 4 位小数）。</summary>
    Private Shared Sub AddLongStationRow(dt As DataTable, st As Decimal, type As String, mark As String)
        Dim r As DataRow = dt.NewRow()
        r("桩号") = Math.Round(st, 4)
        r("类型") = type
        r("标记文字") = mark
        dt.Rows.Add(r)
    End Sub

    ''' <summary>分段桩号表是否已含指定桩号（容差比较）。</summary>
    Private Shared Function MarkHasStation(dt As DataTable, st As Decimal) As Boolean
        For Each r As DataRow In dt.Rows
            If Not r.IsNull("桩号") AndAlso Math.Abs(CDec(r("桩号")) - st) <= WallGradeHelper.Eps Then Return True
        Next
        Return False
    End Function

    ''' <summary>弹出 xlsx 选择框；取消返回空串。</summary>
    Private Shared Function PickXlsx(title As String) As String
        Dim ofd As New System.Windows.Forms.OpenFileDialog()
        ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
        ofd.Title = title
        If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return ""
        Return ofd.FileName
    End Function

End Class
