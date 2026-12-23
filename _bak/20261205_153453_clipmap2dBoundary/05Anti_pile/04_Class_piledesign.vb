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

    Private Const SHEET_PILE_PM As String = "桩坐标"
    Private Const SHEET_PILE_CENTER As String = "桩中心线"
    Private Const SHEET_PILE_SUM As String = "工程量汇总"
    Private Const SHEET_PILE_DESIGN As String = "桩设计数据"
    Private Const BEAM_EXTEND As Double = 0.5

    ''' <summary>
    ''' 命令：expjs  由数据文件计算桩设计数据
    ''' 读取坐标文件(dt_pm)与纵断面文件(dt_zdm)，按桩号插值冠梁顶/嵌固高程，
    ''' 计算自由段长度 La、嵌固端 Lb、设计长度(0.5m 向上取整)、设计顶/底高程；
    ''' 有锚索锚杆时在桩顶与嵌固高程之间布置锚杆，生成 dt_pile_design 覆盖保存。
    ''' </summary>
    <CommandMethod("expjs")>
    Public Sub DesignPiles()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "桩纵断面设计计算 expjs")

        Try
            ed.WriteMessage(vbLf & prefix_name & "第1步:请先选择桩平面数据，再选择纵断面数据文件。")

            ' 1. 选择坐标文件与纵断面文件
            Dim ofdPm As New System.Windows.Forms.OpenFileDialog()
            ofdPm.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofdPm.Title = prefix_name & "选择桩平面数据文件）"
            If ofdPm.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim pmPath As String = ofdPm.FileName

            ' 先检查待覆盖保存的坐标文件是否被占用，占用则尽早退出，避免算完才发现存不下
            If Not IsFileWritable(pmPath) Then
                ed.WriteMessage(vbLf & "文件被占用，请先关闭后重试：" & pmPath)
                Return
            End If

            Dim ofdZdm As New System.Windows.Forms.OpenFileDialog()
            ofdZdm.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofdZdm.Title = prefix_name & "第2步:选择纵断面数据文件"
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

            ' 2. 录入冠梁高度；有挡土板时录埋深；有锚索锚杆时录锚杆间距、最上排距桩顶距离与底部净距
            Dim beamHDbl As Double = PromptHelper.GetDouble(ed, "冠梁高度（0 表示无冠梁，m）", 0.0)
            If Double.IsNaN(beamHDbl) Then Return
            Dim beamH As Decimal = CDec(beamHDbl)
            Dim hasSlab As Boolean = PromptHelper.GetYesNo(ed, "本桩是否有桩间挡土板")
            Dim slabDepth As Decimal = 0D
            If hasSlab Then
                Dim dDbl As Double = PromptHelper.GetDouble(ed, "挡土板埋深（m）", 0.5)
                If Double.IsNaN(dDbl) Then Return
                slabDepth = CDec(dDbl)
            End If
            Dim hasAnchor As Boolean = PromptHelper.GetYesNo(ed, "本桩是否有锚索锚杆")
            Dim md As Decimal = PileAnchorHelper.ANCHOR_MD
            Dim topOffset As Decimal = 0D, bMin As Decimal = 0D
            If hasAnchor Then
                Dim mdDbl As Double = PromptHelper.GetDouble(ed, "锚杆间距 MD（m）", 2.5)
                If Double.IsNaN(mdDbl) Then Return
                md = CDec(mdDbl)
                Dim offDbl As Double = PromptHelper.GetDouble(ed, "最上一排锚杆距桩顶距离（m）", 2.0)
                If Double.IsNaN(offDbl) Then Return
                topOffset = CDec(offDbl)
                Dim bDbl As Double = PromptHelper.GetDouble(ed, "最下方锚杆距嵌固高程最小距离 B_min_dis（m）", 1.0)
                If Double.IsNaN(bDbl) Then Return
                bMin = CDec(bDbl)
            End If

            Dim bondM As Decimal = 0D, bondN As Decimal = 0D
            If Not BondLengthHelper.PromptBondCoefficients(ed, 1.0 / 3.0, 0.0, bondM, bondN) Then Return

            ' 3. 设计数据表：坐标表复制（含桩宽）+ 设计回填列
            Dim dtDesign As New System.Data.DataTable(SHEET_PILE_DESIGN)
            dtDesign.Columns.Add("桩编号", GetType(String))
            dtDesign.Columns.Add("X", GetType(Decimal))
            dtDesign.Columns.Add("Y", GetType(Decimal))
            dtDesign.Columns.Add("桩号", GetType(Decimal))
            dtDesign.Columns.Add("桩类型", GetType(String))
            dtDesign.Columns.Add("桩宽", GetType(Decimal))
            dtDesign.Columns.Add("桩高", GetType(Decimal))
            dtDesign.Columns.Add("桩直径", GetType(Decimal))
            dtDesign.Columns.Add("冠梁高度", GetType(Decimal))
            dtDesign.Columns.Add("设计长度", GetType(Decimal))
            dtDesign.Columns.Add("y_pile_top", GetType(Decimal))
            dtDesign.Columns.Add("y_pile_bot", GetType(Decimal))
            dtDesign.Columns.Add("嵌固高程", GetType(Decimal))
            dtDesign.Columns.Add("冠梁顶高程", GetType(Decimal))
            dtDesign.Columns.Add("自由段长度", GetType(Decimal))
            dtDesign.Columns.Add("嵌固端长度Lb", GetType(Decimal))
            dtDesign.Columns.Add("有无锚杆", GetType(String))
            dtDesign.Columns.Add("B_min_dis", GetType(Decimal))
            dtDesign.Columns.Add("MD", GetType(Decimal))
            dtDesign.Columns.Add("anchor_num", GetType(Decimal))
            dtDesign.Columns.Add("top_anchor_y", GetType(Decimal))
            dtDesign.Columns.Add("有无挡土板", GetType(String))
            dtDesign.Columns.Add("挡土板埋深", GetType(Decimal))
            dtDesign.Columns.Add("挡土板底高程", GetType(Decimal))
            dtDesign.Columns.Add("挡土板面积", GetType(Decimal))

            ' 4. 逐桩按桩号插值并计算
            Dim cnt As Integer = 0
            For Each r As DataRow In dt_pm.Rows
                Dim chain As Decimal? = ToDec(Cell(r, "桩号"))
                Dim topCap As Decimal? = InterpHelper.Interp(dt_top, chain)   ' 冠梁顶高程
                Dim bed As Decimal? = InterpHelper.Interp(dt_bed, chain)      ' 嵌固高程
                If chain Is Nothing OrElse topCap Is Nothing OrElse bed Is Nothing Then Continue For

                Dim La As Decimal = topCap.Value - bed.Value            ' 自由段长度
                Dim Lb As Decimal = BondLengthHelper.CalcBondLength(La, bondM, bondN)   ' 嵌固端长度
                Dim rawLen As Decimal = La + Lb - beamH                  ' 设计长度（未取整）
                Dim pileLen As Decimal = RoundHelper.Ceiling05(rawLen)   ' 向上 0.5m 取整
                Dim yTop As Decimal = topCap.Value - beamH               ' 设计顶高程
                Dim yBot As Decimal = yTop - pileLen                     ' 设计底高程

                ' 锚杆：首锚 = 桩顶 - 最上排距桩顶距离，向下按间距 MD 排列，末锚距嵌固高程须 ≥ B_min_dis
                Dim anchorNum As Decimal = 0
                Dim topY As Decimal = 0D
                Dim anchorFlag As String = "N"
                If hasAnchor Then
                    anchorFlag = "Y"
                    Dim elevations As New List(Of Decimal)()
                    Dim first As Decimal = yTop - topOffset
                    If first - bed.Value >= bMin Then
                        elevations.Add(first)
                        Dim cur As Decimal = first
                        Do
                            Dim nextY As Decimal = cur - md
                            If nextY - bed.Value < bMin Then Exit Do
                            elevations.Add(nextY)
                            cur = nextY
                        Loop
                    End If
                    anchorNum = elevations.Count
                    topY = If(elevations.Count > 0, Math.Round(elevations(0), 4), 0D)
                End If

                Dim dr As DataRow = dtDesign.NewRow()
                dr("桩编号") = Cell(r, "桩编号")
                dr("X") = ToDec(Cell(r, "X")).GetValueOrDefault()
                dr("Y") = ToDec(Cell(r, "Y")).GetValueOrDefault()
                dr("桩号") = chain.Value
                dr("桩类型") = Cell(r, "桩类型")
                dr("桩宽") = ToDec(Cell(r, "桩宽")).GetValueOrDefault()
                dr("桩高") = ToDec(Cell(r, "桩高")).GetValueOrDefault()
                dr("桩直径") = ToDec(Cell(r, "桩直径")).GetValueOrDefault()
                dr("冠梁高度") = beamH
                dr("冠梁顶高程") = Math.Round(topCap.Value, 4)
                dr("y_pile_top") = Math.Round(yTop, 4)
                dr("嵌固高程") = Math.Round(bed.Value, 4)
                dr("自由段长度") = Math.Round(La, 4)
                dr("嵌固端长度Lb") = Math.Round(Lb, 4)
                dr("设计长度") = pileLen
                dr("y_pile_bot") = Math.Round(yBot, 4)
                dr("有无锚杆") = anchorFlag
                dr("B_min_dis") = bMin
                dr("MD") = md
                dr("anchor_num") = anchorNum
                dr("top_anchor_y") = topY
                dr("有无挡土板") = "N"
                dr("挡土板埋深") = 0D
                dr("挡土板底高程") = 0D
                dr("挡土板面积") = 0D
                dtDesign.Rows.Add(dr)
                cnt += 1
            Next

            ' 4.0 冠梁顶/底折线表：首桩左边线外延、末桩右边线外延，中间各桩位；梁底=梁顶−梁高
            Dim dtGLtop As New System.Data.DataTable("冠梁顶")
            dtGLtop.Columns.Add("x", GetType(Decimal))
            dtGLtop.Columns.Add("y", GetType(Decimal))
            Dim dtGLbot As New System.Data.DataTable("冠梁底")
            dtGLbot.Columns.Add("x", GetType(Decimal))
            dtGLbot.Columns.Add("y", GetType(Decimal))
            If beamH > 0 AndAlso dtDesign.Rows.Count > 0 Then
                Dim beamRows As New List(Of DataRow)()
                For Each r As DataRow In dtDesign.Rows : beamRows.Add(r) : Next
                beamRows.Sort(Function(a, b) ToDec(Cell(a, "桩号")).GetValueOrDefault().CompareTo(ToDec(Cell(b, "桩号")).GetValueOrDefault()))
                Dim first As DataRow = beamRows(0), last As DataRow = beamRows(beamRows.Count - 1)
                Dim halfF As Decimal = PileHalfWidth(first), halfL As Decimal = PileHalfWidth(last)
                AddBeamPt(dtGLtop, dtGLbot, CDec(first("桩号")) - halfF - CDec(BEAM_EXTEND), CDec(first("冠梁顶高程")), beamH)
                For Each r As DataRow In beamRows
                    AddBeamPt(dtGLtop, dtGLbot, CDec(r("桩号")), CDec(r("冠梁顶高程")), beamH)
                Next
                AddBeamPt(dtGLtop, dtGLbot, CDec(last("桩号")) + halfL + CDec(BEAM_EXTEND), CDec(last("冠梁顶高程")), beamH)
            End If

            ' 4.1 相邻桩间挡土板：板底高程取两边线嵌固高程较低值减埋深；面积按冠梁有无套梯形公式
            If hasSlab AndAlso dtDesign.Rows.Count >= 2 Then
                Dim piles As New List(Of DataRow)()
                For Each r As DataRow In dtDesign.Rows : piles.Add(r) : Next
                piles.Sort(Function(a, b) ToDec(Cell(a, "桩号")).GetValueOrDefault().CompareTo(ToDec(Cell(b, "桩号")).GetValueOrDefault()))
                For i As Integer = 0 To piles.Count - 2
                    Dim ri As DataRow = piles(i), rj As DataRow = piles(i + 1)
                    Dim ci As Decimal = CDec(ri("桩号")), cj As Decimal = CDec(rj("桩号"))
                    Dim halfI As Decimal = PileHalfWidth(ri), halfJ As Decimal = PileHalfWidth(rj)
                    Dim xR As Decimal = ci + halfI, xL As Decimal = cj - halfJ
                    Dim bedR As Decimal? = InterpHelper.Interp(dt_bed, xR)
                    Dim bedL As Decimal? = InterpHelper.Interp(dt_bed, xL)
                    If Not bedR.HasValue OrElse Not bedL.HasValue Then Continue For

                    Dim hBot As Decimal = Math.Min(bedR.Value, bedL.Value) - slabDepth
                    Dim clearW As Decimal = cj - ci - 2D * halfI
                    Dim area As Decimal
                    If beamH > 0 Then
                        ' 有冠梁：边线 x 处冠梁底高程（冠梁底折线表插值）
                        Dim botR As Decimal = InterpHelper.Interp(dtGLbot, xR).GetValueOrDefault()
                        Dim botL As Decimal = InterpHelper.Interp(dtGLbot, xL).GetValueOrDefault()
                        area = (Math.Abs(hBot - botR) + Math.Abs(hBot - botL)) * clearW / 2D
                    Else
                        Dim yTopI As Decimal = CDec(ri("y_pile_top")), yTopJ As Decimal = CDec(rj("y_pile_top"))
                        area = (Math.Abs(hBot - yTopI) + Math.Abs(hBot - yTopJ)) * clearW / 2D
                    End If

                    ri("有无挡土板") = "Y"
                    ri("挡土板埋深") = slabDepth
                    ri("挡土板底高程") = Math.Round(hBot, 4)
                    ri("挡土板面积") = Math.Round(area, 4)
                Next
            End If

            ' 5. 工程量汇总：两列（桩长、数量），桩长降序；先清掉旧版同名/旧名汇总与设计表
            Dim staleNames As String() = {SHEET_PILE_SUM, "桩分段汇总", "桩长分组汇总", SHEET_PILE_DESIGN}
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
            Dim totalSlab As Decimal = 0D
            Dim totalLen As Decimal = 0D
            For Each r As DataRow In dtDesign.Rows
                Dim len As Decimal? = ToDec(Cell(r, "设计长度"))
                If len.HasValue Then
                    If lenCount.ContainsKey(len.Value) Then lenCount(len.Value) += 1 Else lenCount(len.Value) = 1
                    totalLen += len.Value
                End If
                totalAnchors += ToDec(Cell(r, "anchor_num")).GetValueOrDefault()
                totalSlab += ToDec(Cell(r, "挡土板面积")).GetValueOrDefault()
            Next
            Dim totalPiles As Integer = dtDesign.Rows.Count
            Dim note As String = "总计 " & totalPiles & " 根桩，总桩长 " & Math.Round(totalLen, 2) & " m"
            If hasAnchor Then note &= "，锚杆 " & totalAnchors & " 根"
            If hasSlab Then note &= "，挡土板面积 " & Math.Round(totalSlab, 2) & " m²"

            Dim lengths As New List(Of Decimal)(lenCount.Keys)
            lengths.Sort(Function(a, b) b.CompareTo(a))   ' 桩长降序
            For idx As Integer = 0 To lengths.Count - 1
                Dim sr As DataRow = dt_pile_sum.NewRow()
                sr("桩长") = lengths(idx)
                sr("数量") = lenCount(lengths(idx))
                If idx = 0 Then sr("备注") = note
                dt_pile_sum.Rows.Add(sr)
            Next

            ' 先清掉旧版残留的冠梁顶/底表，避免同名表重复加入 DataSet
            For Each beamOld As String In {"冠梁顶", "冠梁底"}
                Dim oldBeam As System.Data.DataTable = GetSheet(ds_pm, beamOld)
                If oldBeam IsNot Nothing Then ds_pm.Tables.Remove(oldBeam)
            Next

            ds_pm.Tables.Add(dt_pile_sum)
            ds_pm.Tables.Add(dtDesign)
            If dtGLtop.Rows.Count > 0 Then ds_pm.Tables.Add(dtGLtop)
            If dtGLbot.Rows.Count > 0 Then ds_pm.Tables.Add(dtGLbot)

            ' 6. 覆盖保存：桩坐标 / 中心线 / 工程量汇总 / 桩设计数据 / 冠梁顶 / 冠梁底
            Dim sheetNames As New ArrayList()
            sheetNames.Add(SHEET_PILE_PM)
            sheetNames.Add(SHEET_PILE_CENTER)
            sheetNames.Add(SHEET_PILE_SUM)
            sheetNames.Add(SHEET_PILE_DESIGN)
            If dtGLtop.Rows.Count > 0 Then sheetNames.Add("冠梁顶")
            If dtGLbot.Rows.Count > 0 Then sheetNames.Add("冠梁底")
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

    ''' <summary>桩有效半宽：方桩取桩宽一半，圆桩取桩直径一半。</summary>
    Private Shared Function PileHalfWidth(r As DataRow) As Decimal
        If Cell(r, "桩类型").Contains("圆桩") Then
            Return ToDec(Cell(r, "桩直径")).GetValueOrDefault() / 2D
        End If
        Return ToDec(Cell(r, "桩宽")).GetValueOrDefault() / 2D
    End Function

    ''' <summary>向冠梁顶/底表写入同一顶点：顶 y=topY，底 y=topY−梁高。</summary>
    Private Shared Sub AddBeamPt(dtTop As System.Data.DataTable, dtBot As System.Data.DataTable,
                                 x As Decimal, topY As Decimal, beamH As Decimal)
        Dim rt As DataRow = dtTop.NewRow()
        rt("x") = Math.Round(x, 4)
        rt("y") = Math.Round(topY, 4)
        dtTop.Rows.Add(rt)
        Dim rb As DataRow = dtBot.NewRow()
        rb("x") = Math.Round(x, 4)
        rb("y") = Math.Round(topY - beamH, 4)
        dtBot.Rows.Add(rb)
    End Sub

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

End Class
