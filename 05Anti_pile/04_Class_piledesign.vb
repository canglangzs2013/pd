Imports System
Imports System.Collections.Generic
Imports System.Collections
Imports System.IO
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput

Public Class Class_piledesign

    Private Const SHEET_PILE_PM As String = "抗滑桩坐标"
    Private Const SHEET_PILE_CENTER As String = "抗滑桩中心线"
    Private Const SHEET_PILE_SUM As String = "抗滑桩分段汇总"
    Private Const SHEET_PILE_DESIGN As String = "抗滑桩设计数据"

    ''' <summary>
    ''' 命令：expjs  由数据文件计算抗滑桩设计数据
    ''' 读取坐标文件(dt_pm)与纵断面文件(dt_zdm)，按桩号插值冠梁顶/嵌固高程，
    ''' 计算自由段长度 La、嵌固端 Lb、设计长度(0.5m 向上取整)、设计顶/底高程；
    ''' 有锚索锚杆时在桩顶与嵌固高程之间布置锚杆，生成 dt_pile_design 覆盖保存。
    ''' </summary>
    <CommandMethod("expjs")>
    Public Sub DesignPiles()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "抗滑桩纵断面设计计算 expjs")

        Try
            ed.WriteMessage(vbLf & "请先选择抗滑桩坐标文件，再选择纵断面数据文件。")

            ' 1. 选择坐标文件与纵断面文件
            Dim ofdPm As New System.Windows.Forms.OpenFileDialog()
            ofdPm.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofdPm.Title = "选择抗滑桩坐标文件（命令2导出）"
            If ofdPm.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim pmPath As String = ofdPm.FileName

            Dim ofdZdm As New System.Windows.Forms.OpenFileDialog()
            ofdZdm.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofdZdm.Title = "选择纵断面数据文件（命令3导出）"
            If ofdZdm.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim zdmPath As String = ofdZdm.FileName

            Dim ds_pm As System.Data.DataSet = Read_Xlsx_To_DataSet(pmPath)
            Dim dt_pm As System.Data.DataTable = GetSheet(ds_pm, SHEET_PILE_PM)
            Dim dt_center As System.Data.DataTable = GetSheet(ds_pm, SHEET_PILE_CENTER)
            If dt_center Is Nothing Then
                dt_center = New System.Data.DataTable(SHEET_PILE_CENTER)
                dt_center.Columns.Add("x", GetType(String))
                dt_center.Columns.Add("y", GetType(String))
                ds_pm.Tables.Add(dt_center)
            End If
            Dim ds_zdm As System.Data.DataSet = Read_Xlsx_To_DataSet(zdmPath)
            Dim dt_top As System.Data.DataTable = GetSheet(ds_zdm, "设计纵顶线")
            Dim dt_bed As System.Data.DataTable = GetSheet(ds_zdm, "设计嵌岩线")

            If dt_pm Is Nothing OrElse dt_pm.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "坐标文件为空，命令退出。")
                Return
            End If
            If (dt_top Is Nothing OrElse dt_bed Is Nothing OrElse
               dt_top.Rows.Count = 0 OrElse dt_bed.Rows.Count = 0) Then
                ed.WriteMessage(vbLf & "纵断面文件缺少 设计纵顶线 或 设计嵌岩线 工作表，命令退出。")
                Return
            End If

            ' 2. 录入冠梁高度；先确认有无锚索锚杆，有则录锚杆间距与顶/底净距
            Dim beamHDbl As Double = GetDouble(ed, "冠梁高度（0 表示无冠梁）", 0.0)
            If Double.IsNaN(beamHDbl) Then Return
            Dim beamH As Decimal = CDec(beamHDbl)
            Dim hasAnchor As Boolean = GetYesNo(ed, "本桩是否有锚索锚杆？(Y/N) <N>")
            Dim md As Decimal = AnchorHelper.ANCHOR_MD
            Dim tMin As Decimal = 0D, bMin As Decimal = 0D
            If hasAnchor Then
                Dim mdDbl As Double = GetDouble(ed, "锚杆间距 MD", 2.5)
                If Double.IsNaN(mdDbl) Then Return
                md = CDec(mdDbl)
                Dim tDbl As Double = GetDouble(ed, "最上方锚杆距桩顶最小距离 T_min_dis", 1.0)
                If Double.IsNaN(tDbl) Then Return
                tMin = CDec(tDbl)
                Dim bDbl As Double = GetDouble(ed, "最下方锚杆距嵌固高程最小距离 B_min_dis", 1.0)
                If Double.IsNaN(bDbl) Then Return
                bMin = CDec(bDbl)
            End If

            ' 3. 设计数据表：坐标表复制（含桩宽）+ 设计回填列
            Dim dtDesign As New System.Data.DataTable(SHEET_PILE_DESIGN)
            dtDesign.Columns.Add("桩编号", GetType(String))
            dtDesign.Columns.Add("X", GetType(Decimal))
            dtDesign.Columns.Add("Y", GetType(Decimal))
            dtDesign.Columns.Add("桩号", GetType(Decimal))
            dtDesign.Columns.Add("桩宽", GetType(Decimal))
            dtDesign.Columns.Add("冠梁高度", GetType(Decimal))
            dtDesign.Columns.Add("设计长度", GetType(Decimal))
            dtDesign.Columns.Add("y_pile_top", GetType(Decimal))
            dtDesign.Columns.Add("y_pile_bot", GetType(Decimal))
            dtDesign.Columns.Add("嵌固高程", GetType(Decimal))
            dtDesign.Columns.Add("冠梁顶高程", GetType(Decimal))
            dtDesign.Columns.Add("自由段长度", GetType(Decimal))
            dtDesign.Columns.Add("嵌固端长度Lb", GetType(Decimal))
            dtDesign.Columns.Add("有无锚杆", GetType(String))
            dtDesign.Columns.Add("T_min_dis", GetType(Decimal))
            dtDesign.Columns.Add("B_min_dis", GetType(Decimal))
            dtDesign.Columns.Add("MD", GetType(Decimal))
            dtDesign.Columns.Add("anchor_num", GetType(Decimal))
            dtDesign.Columns.Add("top_anchor_y", GetType(Decimal))

            ' 4. 逐桩按桩号插值并计算
            Dim cnt As Integer = 0
            For Each r As DataRow In dt_pm.Rows
                Dim chain As Decimal? = ToDec(Cell(r, "桩号"))
                Dim topCap As Decimal? = InterpZd(dt_top, chain)   ' 冠梁顶高程
                Dim bed As Decimal? = InterpZd(dt_bed, chain)      ' 嵌固高程
                If chain Is Nothing OrElse topCap Is Nothing OrElse bed Is Nothing Then Continue For

                Dim La As Decimal = topCap.Value - bed.Value            ' 自由段长度
                Dim Lb As Decimal = La / 3D                               ' 嵌固端长度
                Dim rawLen As Decimal = La + Lb - beamH                  ' 设计长度（未取整）
                Dim pileLen As Decimal = Ceiling05(rawLen)               ' 向上 0.5m 取整
                Dim yTop As Decimal = topCap.Value - beamH               ' 设计顶高程
                Dim yBot As Decimal = yTop - pileLen                     ' 设计底高程

                ' 锚杆：仅在桩顶 y_pile_top 与嵌固高程之间布置，首锚标高向下 0.5m 取整
                Dim anchorNum As Decimal = 0
                Dim topY As Decimal = 0D
                Dim anchorFlag As String = "N"
                If hasAnchor Then
                    anchorFlag = "Y"
                    Dim anchor As AnchorResult = AnchorHelper.CalcAnchors(
                        yTop, bed.Value, md, tMin, bMin)
                    anchorNum = anchor.Count
                    topY = If(anchor.Count > 0, Math.Round(anchor.Elevations(0), 4), 0D)
                End If

                Dim dr As DataRow = dtDesign.NewRow()
                dr("桩编号") = Cell(r, "桩编号")
                dr("X") = ToDec(Cell(r, "X")).GetValueOrDefault()
                dr("Y") = ToDec(Cell(r, "Y")).GetValueOrDefault()
                dr("桩号") = chain.Value
                dr("桩宽") = ToDec(Cell(r, "桩宽")).GetValueOrDefault()
                dr("冠梁高度") = beamH
                dr("冠梁顶高程") = Math.Round(topCap.Value, 4)
                dr("y_pile_top") = Math.Round(yTop, 4)
                dr("嵌固高程") = Math.Round(bed.Value, 4)
                dr("自由段长度") = Math.Round(La, 4)
                dr("嵌固端长度Lb") = Math.Round(Lb, 4)
                dr("设计长度") = pileLen
                dr("y_pile_bot") = Math.Round(yBot, 4)
                dr("有无锚杆") = anchorFlag
                dr("T_min_dis") = tMin
                dr("B_min_dis") = bMin
                dr("MD") = md
                dr("anchor_num") = anchorNum
                dr("top_anchor_y") = topY
                dtDesign.Rows.Add(dr)
                cnt += 1
            Next

            ' 5. 桩长分组汇总：两列（桩长、数量），桩长降序；先清掉旧版同名/旧名汇总与设计表
            Dim staleNames As String() = {SHEET_PILE_SUM, "桩长分组汇总", SHEET_PILE_DESIGN}
            For Each staleName As String In staleNames
                Dim oldT As System.Data.DataTable = GetSheet(ds_pm, staleName)
                If oldT IsNot Nothing Then ds_pm.Tables.Remove(oldT)
            Next

            Dim dt_pile_sum As New System.Data.DataTable(SHEET_PILE_SUM)
            dt_pile_sum.Columns.Add("桩长", GetType(Decimal))
            dt_pile_sum.Columns.Add("数量", GetType(Integer))
            dt_pile_sum.Columns.Add("备注", GetType(String))

            Dim lenCount As New Dictionary(Of Decimal, Integer)()
            Dim totalAnchors As Decimal = 0D
            Dim totalLen As Decimal = 0D
            For Each r As DataRow In dtDesign.Rows
                Dim len As Decimal? = ToDec(Cell(r, "设计长度"))
                If len.HasValue Then
                    If lenCount.ContainsKey(len.Value) Then lenCount(len.Value) += 1 Else lenCount(len.Value) = 1
                    totalLen += len.Value
                End If
                totalAnchors += ToDec(Cell(r, "anchor_num")).GetValueOrDefault()
            Next
            Dim totalPiles As Integer = dtDesign.Rows.Count
            Dim note As String = "总计 " & totalPiles & " 根桩，总桩长 " & Math.Round(totalLen, 2) & " m，锚杆 " & totalAnchors & " 根"

            Dim lengths As New List(Of Decimal)(lenCount.Keys)
            lengths.Sort(Function(a, b) b.CompareTo(a))   ' 桩长降序
            For idx As Integer = 0 To lengths.Count - 1
                Dim sr As DataRow = dt_pile_sum.NewRow()
                sr("桩长") = lengths(idx)
                sr("数量") = lenCount(lengths(idx))
                If idx = 0 Then sr("备注") = note
                dt_pile_sum.Rows.Add(sr)
            Next

            ds_pm.Tables.Add(dt_pile_sum)
            ds_pm.Tables.Add(dtDesign)

            ' 6. 覆盖保存：抗滑桩坐标 / 中心线 / 抗滑桩分段汇总 / 抗滑桩设计数据
            Dim sheetNames As New ArrayList()
            sheetNames.Add(SHEET_PILE_PM)
            sheetNames.Add(SHEET_PILE_CENTER)
            sheetNames.Add(SHEET_PILE_SUM)
            sheetNames.Add(SHEET_PILE_DESIGN)
            If Export_dataset_to_excel(ds_pm, pmPath, sheetNames) Then
                ed.WriteMessage(vbLf & "计算完成，共更新 " & cnt & " 根桩，已覆盖保存：" & pmPath)
            Else
                ed.WriteMessage(vbLf & "保存失败，文件可能被占用：" & pmPath)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "计算出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>按工作表名取表（忽略大小写/首尾空格），找不到返回 Nothing。</summary>
    Private Shared Function GetSheet(ds As System.Data.DataSet, name As String) As System.Data.DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As System.Data.DataTable In ds.Tables
            If String.Equals(t.TableName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    ''' <summary>按桩号在纵断面工作表(x/y)线性插值；桩号越界取端点，无数据返回 Nothing。</summary>
    Private Shared Function InterpZd(zdm As System.Data.DataTable, chain As Decimal?) As Decimal?
        If chain Is Nothing OrElse zdm Is Nothing Then Return Nothing

        Dim pts As New List(Of Point)()
        For Each r As DataRow In zdm.Rows
            Dim s As Decimal? = ToDec(Cell(r, "x"))
            Dim v As Decimal? = ToDec(Cell(r, "y"))
            If s.HasValue AndAlso v.HasValue Then pts.Add(New Point(s.Value, v.Value))
        Next
        If pts.Count = 0 Then Return Nothing

        pts.Sort(Function(a, b) a.S.CompareTo(b.S))
        Dim c As Decimal = chain.Value

        If c <= pts(0).S Then Return pts(0).V
        If c >= pts(pts.Count - 1).S Then Return pts(pts.Count - 1).V

        For i As Integer = 0 To pts.Count - 2
            If c >= pts(i).S AndAlso c <= pts(i + 1).S Then
                If Math.Abs(pts(i + 1).S - pts(i).S) < 1E-9D Then Return pts(i).V
                Dim t As Decimal = (c - pts(i).S) / (pts(i + 1).S - pts(i).S)
                Return pts(i).V + t * (pts(i + 1).V - pts(i).V)
            End If
        Next
        Return Nothing
    End Function

    ''' <summary>向上按 0.5m 的倍数取整（结果为 0.5 的倍数）。</summary>
    Private Shared Function Ceiling05(v As Decimal) As Decimal
        Return Math.Ceiling(v * 2) / 2
    End Function

    Private Shared Function ToDec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

    Private Shared Function Cell(r As DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As System.Data.DataColumn In r.Table.Columns
                If c.ColumnName.EndsWith(col, StringComparison.OrdinalIgnoreCase) Then
                    idx = c.Ordinal : Exit For
                End If
            Next
        End If
        If idx < 0 Then Return ""
        Dim v As Object = r(idx)
        If v Is Nothing OrElse v Is System.DBNull.Value Then Return ""
        Return v.ToString()
    End Function

    Private Function GetDouble(ed As Editor, prompt As String, defVal As Double) As Double
        Dim opt As New PromptDoubleOptions(vbLf & prompt & " <" & Fmt(defVal) & ">: ")
        opt.AllowNone = True
        opt.DefaultValue = defVal
        Dim res As PromptDoubleResult = ed.GetDouble(opt)
        If res.Status = PromptStatus.Cancel Then Return Double.NaN
        If res.Status = PromptStatus.OK Then Return res.Value
        Return defVal
    End Function

    ''' <summary>是/否提问，默认否；Y/y 返回 True。</summary>
    Private Shared Function GetYesNo(ed As Editor, prompt As String) As Boolean
        Dim opt As New PromptStringOptions(vbLf & prompt)
        Dim res As PromptResult = ed.GetString(opt)
        Return res.Status = PromptStatus.OK AndAlso
               String.Equals(res.StringResult.Trim(), "Y", StringComparison.OrdinalIgnoreCase)
    End Function

    Private Shared Function Fmt(v As Double) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

    Private Structure Point
        Public S As Decimal
        Public V As Decimal
        Public Sub New(s As Decimal, v As Decimal)
            Me.S = s
            Me.V = v
        End Sub
    End Structure

End Class
