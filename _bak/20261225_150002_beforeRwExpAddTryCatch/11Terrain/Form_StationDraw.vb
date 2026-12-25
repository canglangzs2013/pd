Imports System.Collections
Imports System.Collections.Generic
Imports System.Data
Imports System.Globalization
Imports System.Linq
Imports System.Windows.Forms
Imports DataTable = System.Data.DataTable

''' <summary>
''' 绘制桩号设置窗口：表格列出待绘制的桩号（桩号纯数字，单位 m；初始只有起点、终点），
''' 可添加多段线平面转折点、按间距等间距布置、删除选中行；设置桩号在左侧/中间/右侧及桩号线长度后「绘制」。
''' 表格行 = 沿多段线的平面距离（「距离」列）+ 显示用桩号（「桩号」列），修改起始桩号时其余桩号同步平移。
''' 布局在 Form_StationDraw.Designer.vb（可用 VS 窗体设计器拖拽调整），本文件只放初始化、表格读写与事件逻辑。
''' </summary>
Partial Public Class Form_StationDraw
    Inherits Form

    Private Const KIND_START As String = StationHelper.KIND_START
    Private Const KIND_END As String = StationHelper.KIND_END
    Private Const KIND_TURN As String = StationHelper.KIND_TURN
    Private Const KIND_EQUAL As String = StationHelper.KIND_EQUAL
    Private Const KIND_IMPORT As String = "导入"
    Private Const KIND_PLANOBJ As String = Command_SweepSlope.OT_PLANOBJ
    Private Const KIND_AXIS As String = Command_SweepSlope.OT_AXIS
    ''' <summary>桩号重合判定容差（m）与等间距数量上限。</summary>
    Private Const NEAR_TOL As Double = 0.001
    Private Const MAX_EQUAL_COUNT As Integer = 5000

    Private ReadOnly _path As PolylinePath
    Private _scanner As Func(Of Boolean, DataTable)
    Private _stations As New DataTable()
    Private _updating As Boolean

    ''' <summary>窗体设计器专用无参构造函数（运行时不调用），供 VS 设计器实例化预览。</summary>
    Public Sub New()
        InitializeComponent()
        ApplyWindowIcon(Me)
    End Sub

    Public Sub New(path As PolylinePath)
        InitializeComponent()
        ApplyWindowIcon(Me)
        GridStyleHelper.SetReadOnlyColumn(colNo)
        GridStyleHelper.SetReadOnlyColumn(colStation)
        GridStyleHelper.SetReadOnlyColumn(colType)
        _path = path
        InitStations()
    End Sub

    ''' <summary>带相交扫描委托（入参 True=设计纵线、False=平面构造物，返回列 距离/名称 的 DataTable），
    ''' 并可带线路扩展字典中已保存的桩号表和设置恢复到窗体。</summary>
    Public Sub New(path As PolylinePath, scanner As Func(Of Boolean, DataTable),
                   Optional savedData As DataTable = Nothing, Optional savedSettings As DataTable = Nothing)
        Me.New(path)
        _scanner = scanner
        If savedData IsNot Nothing AndAlso savedData.Rows.Count > 0 Then RestoreStations(savedData)
        If savedSettings IsNot Nothing Then RestoreSettings(savedSettings)
    End Sub

    ''' <summary>点「绘制」后的桩号表：列 序号 / 桩号 / 距离 / 类型 / 名称，按距离升序。</summary>
    Public ReadOnly Property ResultStations As DataTable
        Get
            Return _stations
        End Get
    End Property

    ''' <summary>桩号线长度（m）。</summary>
    Public ReadOnly Property TickLength As Double
        Get
            Return CDbl(_nudTickLen.Value)
        End Get
    End Property

    ''' <summary>桩号是否在线路左侧（False 为右侧）。</summary>
    Public ReadOnly Property IsLeftSide As Boolean
        Get
            Return _rbLeft.Checked
        End Get
    End Property

    ''' <summary>桩号是否在线路中间（桩号线中点位于线路桩号处）。</summary>
    Public ReadOnly Property IsMiddle As Boolean
        Get
            Return _rbMiddle.Checked
        End Get
    End Property

    ''' <summary>桩号文字字高（m）。</summary>
    Public ReadOnly Property TextHeight As Double
        Get
            Return CDbl(_nudTextHeight.Value)
        End Get
    End Property

    ''' <summary>桩号前缀（默认 "K"，可为空或其它字符串）。</summary>
    Public ReadOnly Property StationPrefix As String
        Get
            Return _txtPrefix.Text.Trim()
        End Get
    End Property

    ''' <summary>桩号精度文本（"0"、"0.0"、"0.00"…，默认 "0.0" 即一位小数）。</summary>
    Public ReadOnly Property StationPrecision As String
        Get
            If _cbPrecision.SelectedItem Is Nothing Then Return "0.0"
            Return Convert.ToString(_cbPrecision.SelectedItem)
        End Get
    End Property

    Private Sub InitStations()
        _stations.Columns.Add("序号", GetType(Integer))
        _stations.Columns.Add("桩号", GetType(Decimal))
        _stations.Columns.Add("距离", GetType(Double))
        _stations.Columns.Add("类型", GetType(String))
        _stations.Columns.Add("名称", GetType(String))
        _nudTickLen.Value = CDec(StationHelper.DefaultTickLength)
        _nudTextHeight.Value = CDec(StationHelper.DefaultTextHeight)
        ResetStations()
    End Sub

    ''' <summary>从线路扩展字典恢复的桩号表（列 桩号/类型/名称）：按当前线路总长重算距离、按起始桩号换算并排序。</summary>
    Private Sub RestoreStations(saved As DataTable)
        If saved Is Nothing OrElse saved.Rows.Count = 0 Then Return
        Dim total As Double = _path.TotalLength
        Dim startBase As Decimal = 0D
        Dim hasStart As Boolean = False
        For Each r As DataRow In saved.Rows
            If Convert.ToString(r("类型")).Trim() = KIND_START Then
                startBase = CDec(r("桩号"))
                hasStart = True
                Exit For
            End If
        Next
        If Not hasStart Then
            Dim firstStation As Boolean = True
            For Each r As DataRow In saved.Rows
                Dim st As Decimal = CDec(r("桩号"))
                If firstStation OrElse st < startBase Then startBase = st : firstStation = False
            Next
        End If
        Dim dtNew As DataTable = _stations.Clone()
        For Each r As DataRow In saved.Rows
            Dim st As Decimal = CDec(r("桩号"))
            Dim d As Double = Math.Max(0.0, Math.Min(total, CDbl(st - startBase)))
            dtNew.Rows.Add(0, st, d, Convert.ToString(r("类型")).Trim(), Convert.ToString(r("名称")).Trim())
        Next
        _stations = dtNew
        SortStations()
        _lblInfo.Text = "已选多段线总长：" & FormatNumber(Decimal.Round(CDec(total), 3, MidpointRounding.AwayFromZero)) & " m（表格中桩号为纯数字，单位 m）"
        RefreshGrid()
    End Sub

    ''' <summary>恢复线路扩展字典中保存的绘制设置（位置/桩号线长度/字高/前缀/精度）。</summary>
    Private Sub RestoreSettings(settings As DataTable)
        If settings Is Nothing OrElse settings.Rows.Count = 0 Then Return
        For Each r As DataRow In settings.Rows
            Dim key As String = Convert.ToString(r("键")).Trim()
            Dim val As String = Convert.ToString(r("值")).Trim()
            Select Case key
                Case "position"
                    _rbLeft.Checked = (val = "left")
                    _rbMiddle.Checked = (val = "middle")
                    _rbRight.Checked = (val = "right")
                    If Not (_rbLeft.Checked OrElse _rbMiddle.Checked OrElse _rbRight.Checked) Then _rbRight.Checked = True
                Case "tick_length"
                    SetNumericValue(_nudTickLen, val)
                Case "text_height"
                    SetNumericValue(_nudTextHeight, val)
                Case "prefix"
                    _txtPrefix.Text = val
                Case "precision"
                    For i As Integer = 0 To _cbPrecision.Items.Count - 1
                        If Convert.ToString(_cbPrecision.Items(i)) = val Then _cbPrecision.SelectedIndex = i : Exit For
                    Next
            End Select
        Next
    End Sub

    Private Shared Sub SetNumericValue(nud As NumericUpDown, text As String)
        Dim d As Decimal
        If Not Decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, d) Then Return
        d = Math.Max(nud.Minimum, Math.Min(nud.Maximum, d))
        nud.Value = d
    End Sub

    ''' <summary>恢复初始桩号：清空后只保留起点桩号 0 与终点桩号（多段线总长）。</summary>
    Private Sub ResetStations()
        _stations.Rows.Clear()
        Dim total As Decimal = Decimal.Round(CDec(_path.TotalLength), 3, MidpointRounding.AwayFromZero)
        _stations.Rows.Add(1, 0D, 0.0, KIND_START, "")
        _stations.Rows.Add(2, total, _path.TotalLength, KIND_END, "")
        _lblInfo.Text = "已选多段线总长：" & FormatNumber(total) & " m（表格中桩号为纯数字，单位 m）"
        RefreshGrid()
    End Sub

    ' ===== 表格读写 =====

    Private Sub RefreshGrid()
        _updating = True
        _grid.Rows.Clear()
        For Each r As DataRow In _stations.Rows
            _grid.Rows.Add(r("序号"), FormatNumber(CDec(r("桩号"))), r("类型"), r("名称"))
        Next
        _grid.ClearSelection()
        _updating = False
    End Sub

    ''' <summary>按「距离」升序重排桩号表并重编序号。</summary>
    Private Sub SortStations()
        Dim sorted As DataTable = _stations.Clone()
        For Each r As DataRow In _stations.AsEnumerable().OrderBy(Function(x) x.Field(Of Double)("距离"))
            sorted.ImportRow(r)
        Next
        _stations = sorted
        For i As Integer = 0 To _stations.Rows.Count - 1
            _stations.Rows(i)("序号") = i + 1
        Next
    End Sub

    Private Function StationOfKind(kind As String) As Decimal
        Dim r As DataRow = FindKindRow(kind)
        Return If(r Is Nothing, 0D, CDec(r("桩号")))
    End Function

    Private Function FindKindRow(kind As String) As DataRow
        For Each r As DataRow In _stations.Rows
            If Convert.ToString(r("类型")) = kind Then Return r
        Next
        Return Nothing
    End Function

    Private Shared Function FindStationRowIn(dt As DataTable, distance As Double) As DataRow
        For Each r As DataRow In dt.Rows
            If Math.Abs(Convert.ToDouble(r("距离")) - distance) < NEAR_TOL Then Return r
        Next
        Return Nothing
    End Function

    Private Function FindStationRow(distance As Double) As DataRow
        Return FindStationRowIn(_stations, distance)
    End Function

    Private Function HasStationNear(distance As Double) As Boolean
        Return FindStationRow(distance) IsNot Nothing
    End Function

    Private Shared Function FormatNumber(v As Decimal) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

    ' ===== 界面事件 =====

    ''' <summary>编辑名称单元格：名称是唯一可编辑列，编辑完成后同步写回桩号表。</summary>
    Private Sub _grid_CellEndEdit(sender As Object, e As DataGridViewCellEventArgs) Handles _grid.CellEndEdit
        If _updating OrElse e.RowIndex < 0 OrElse e.ColumnIndex <> colName.Index Then Return
        If e.RowIndex >= _stations.Rows.Count Then Return
        Dim newName As String = Convert.ToString(_grid.Rows(e.RowIndex).Cells(colName.Index).Value).Trim()
        _stations.Rows(e.RowIndex)("名称") = newName
        _updating = True
        _grid.Rows(e.RowIndex).Cells(colName.Index).Value = newName
        _updating = False
    End Sub

    ''' <summary>「添加平面转折点」：把多段线每个方向改变的内部顶点按里程加入桩号表（已在表中的跳过）。</summary>
    Private Sub btnAddTurn_Click(sender As Object, e As EventArgs) Handles btnAddTurn.Click
        _grid.EndEdit()
        Dim turns As List(Of Integer) = _path.TurnVertexIndices()
        If turns.Count = 0 Then
            MessageBox.Show("所选多段线没有平面转折点。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Dim startStation As Decimal = StationOfKind(KIND_START)
        Dim added As Integer = 0
        For Each idx As Integer In turns
            Dim d As Double = _path.VertexDists(idx)
            If HasStationNear(d) Then Continue For
            Dim st As Decimal = Decimal.Round(startStation + CDec(d), 3, MidpointRounding.AwayFromZero)
            _stations.Rows.Add(0, st, d, KIND_TURN, "")
            added += 1
        Next
        If added = 0 Then
            MessageBox.Show("平面转折点已全部在桩号表中。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        SortStations()
        RefreshGrid()
    End Sub

    ''' <summary>「添加平面构造物」：扫描图中带平面构造物属性的对象，把与线路相交的桩号、名称写入桩号表。</summary>
    Private Sub btnAddPlanObj_Click(sender As Object, e As EventArgs) Handles btnAddPlanObj.Click
        AddIntersections(False)
    End Sub

    ''' <summary>「添加设计纵线」：扫描图中带设计纵线属性的对象，把与线路相交的桩号、名称写入桩号表。</summary>
    Private Sub btnAddDesignLine_Click(sender As Object, e As EventArgs) Handles btnAddDesignLine.Click
        AddIntersections(True)
    End Sub

    ''' <summary>扫描图中与线路相交的平面构造物/设计纵线并写入桩号表；同里程已有行的合并名称并更新类型（起终点类型保留）。</summary>
    Private Sub AddIntersections(designLine As Boolean)
        _grid.EndEdit()
        If _scanner Is Nothing Then Return
        Dim kind As String = If(designLine, KIND_AXIS, KIND_PLANOBJ)
        Dim hits As DataTable
        Try
            hits = _scanner(designLine)
        Catch ex As Exception
            MessageBox.Show("读取相交对象失败：" & ex.Message, "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End Try
        If hits.Rows.Count = 0 Then
            MessageBox.Show("未发现与线路相交的" & kind & "。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        Dim startStation As Decimal = StationOfKind(KIND_START)
        Dim added As Integer = 0, updated As Integer = 0
        For Each hr As DataRow In hits.Rows
            Dim d As Double = CDbl(hr("距离"))
            Dim objName As String = Convert.ToString(hr("名称"))
            Dim st As Decimal = Decimal.Round(startStation + CDec(d), 3, MidpointRounding.AwayFromZero)
            Dim target As DataRow = FindStationRow(d)
            If target Is Nothing Then
                _stations.Rows.Add(0, st, d, kind, objName)
                added += 1
            Else
                Dim oldType As String = Convert.ToString(target("类型"))
                If oldType <> KIND_START AndAlso oldType <> KIND_END Then target("类型") = kind
                Dim oldName As String = Convert.ToString(target("名称"))
                Dim names() As String = oldName.Split(New Char() {"、"c}, StringSplitOptions.RemoveEmptyEntries)
                If Array.IndexOf(names, objName) < 0 Then
                    target("名称") = If(oldName = "", objName, oldName & "、" & objName)
                    updated += 1
                End If
            End If
        Next
        SortStations()
        RefreshGrid()
        If added = 0 AndAlso updated = 0 Then
            MessageBox.Show("相交的" & kind & "桩号已全部在桩号表中。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
        ElseIf added > 0 Then
            MessageBox.Show("已添加 " & added & " 个" & kind & "桩号" & If(updated > 0, "，更新 " & updated & " 处名称", "") & "。",
                            "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
        Else
            MessageBox.Show("已更新 " & updated & " 个相交桩号的名称/类型。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
    End Sub

    ''' <summary>「等间距布置」：按整桩号（间距的整数倍）在起终桩号之间重新生成等间距桩号，跳过与已有桩号重合处。</summary>
    Private Sub btnEqual_Click(sender As Object, e As EventArgs) Handles btnEqual.Click
        _grid.EndEdit()
        Dim spacing As Decimal = CDec(_nudSpacing.Value)
        Dim s0 As Decimal = StationOfKind(KIND_START)
        Dim s1 As Decimal = StationOfKind(KIND_END)
        If s1 <= s0 Then
            MessageBox.Show("终止桩号必须大于起始桩号。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        If spacing <= 0D Then
            MessageBox.Show("等间距必须大于 0。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        Dim estimate As Decimal = Decimal.Floor((s1 - s0) / spacing)
        If estimate > MAX_EQUAL_COUNT Then
            MessageBox.Show("等间距桩号数量超过 " & MAX_EQUAL_COUNT & " 个，请增大间距。", "绘制桩号",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        For i As Integer = _stations.Rows.Count - 1 To 0 Step -1
            If Convert.ToString(_stations.Rows(i)("类型")) = KIND_EQUAL Then _stations.Rows.RemoveAt(i)
        Next
        Dim total As Double = _path.TotalLength
        Dim k As Decimal = Decimal.Floor(s0 / spacing) + 1D
        Dim st As Decimal = k * spacing
        Dim added As Integer = 0
        While st < s1 - 0.0005D
            Dim d As Double = CDbl(st - s0)
            If d > 0.0005 AndAlso d < total - 0.0005 AndAlso Not HasStationNear(d) Then
                _stations.Rows.Add(0, st, d, KIND_EQUAL, "")
                added += 1
            End If
            k += 1D
            st = k * spacing
        End While
        SortStations()
        RefreshGrid()
        If added = 0 Then
            MessageBox.Show("未生成新的等间距桩号（间距过大或与已有桩号重合）。", "绘制桩号",
                            MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
    End Sub

    ''' <summary>「删除选中行」：起点、终点不可删除。</summary>
    Private Sub btnDelete_Click(sender As Object, e As EventArgs) Handles btnDelete.Click
        _grid.EndEdit()
        If _grid.CurrentRow Is Nothing Then Return
        Dim idx As Integer = _grid.CurrentRow.Index
        Dim kind As String = Convert.ToString(_stations.Rows(idx)("类型"))
        If kind = KIND_START OrElse kind = KIND_END Then
            MessageBox.Show("起点、终点桩号不能删除。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        _stations.Rows.RemoveAt(idx)
        SortStations()
        RefreshGrid()
    End Sub

    ''' <summary>「恢复初始桩号」：丢弃转折点、等间距点及桩号修改，恢复为只含起点、终点。</summary>
    Private Sub btnReset_Click(sender As Object, e As EventArgs) Handles btnReset.Click
        _grid.EndEdit()
        ResetStations()
    End Sub

    ''' <summary>「导出桩号到文件」：把当前桩号表全部列（序号/桩号/距离/类型/名称）按带表头 CSV 文本导出到 *.st 文件。</summary>
    Private Sub btnExport_Click(sender As Object, e As EventArgs) Handles btnExport.Click
        _grid.EndEdit()
        Using sfd As New SaveFileDialog()
            sfd.Title = prefix_name & "选择桩号文件保存位置"
            sfd.Filter = "桩号文件 (*.st)|*.st|所有文件 (*.*)|*.*"
            sfd.DefaultExt = "st"
            sfd.FileName = "桩号.st"
            sfd.OverwritePrompt = True
            If sfd.ShowDialog(Me) <> DialogResult.OK Then Return
            Try
                Dim count As Integer = StationHelper.WriteStFile(sfd.FileName, _stations)
                MessageBox.Show("已导出 " & count & " 个桩号到：" & vbCrLf & sfd.FileName, "绘制桩号",
                                MessageBoxButtons.OK, MessageBoxIcon.Information)
            Catch ex As Exception
                MessageBox.Show("导出桩号文件失败：" & ex.Message, "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            End Try
        End Using
    End Sub

    ''' <summary>「导入桩号文件」：读取桩号文件（*.st），兼容带表头的全列表格文件和旧式「桩号 [名称]」文本，按当前线路换算平面距离并重建桩号表。</summary>
    Private Sub btnImport_Click(sender As Object, e As EventArgs) Handles btnImport.Click
        _grid.EndEdit()
        Using ofd As New OpenFileDialog()
            ofd.Title = prefix_name & "选择桩号文件（*.st）"
            ofd.Filter = "桩号文件 (*.st)|*.st"
            If ofd.ShowDialog(Me) <> DialogResult.OK Then Return
            Dim incoming As DataTable
            Try
                incoming = StationHelper.ReadStFile(ofd.FileName)
            Catch ex As Exception
                MessageBox.Show("读取桩号文件失败：" & ex.Message, "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return
            End Try
            If incoming.Rows.Count = 0 Then
                MessageBox.Show("桩号文件中没有有效桩号。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
                Return
            End If
            ApplyImportedStations(incoming)
        End Using
    End Sub

    ''' <summary>把导入的桩号表映射到当前线路：QD 桩号作为起始桩号（无 QD 沿用当前起点），ZD 作为终点；其余按距离并入并保留名称。</summary>
    Private Sub ApplyImportedStations(incoming As DataTable)
        Dim total As Double = _path.TotalLength
        Dim oldStart As DataRow = FindKindRow(KIND_START)
        Dim oldEnd As DataRow = FindKindRow(KIND_END)
        Dim oldStartStation As Decimal = If(oldStart Is Nothing, 0D, CDec(oldStart("桩号")))
        Dim importStart As DataRow = Nothing
        Dim importEnd As DataRow = Nothing
        For Each r As DataRow In incoming.Rows
            Dim nm As String = Convert.ToString(r("名称")).Trim()
            Dim tp As String = Convert.ToString(r("类型")).Trim()
            If importStart Is Nothing AndAlso (tp = KIND_START OrElse nm.Equals("QD", StringComparison.OrdinalIgnoreCase)) Then importStart = r
            If importEnd Is Nothing AndAlso (tp = KIND_END OrElse nm.Equals("ZD", StringComparison.OrdinalIgnoreCase)) Then importEnd = r
        Next
        Dim startBase As Decimal = If(importStart Is Nothing, oldStartStation, CDec(importStart("桩号")))
        Dim tol As Decimal = 0.01D
        For i As Integer = 0 To incoming.Rows.Count - 1
            Dim st As Decimal = CDec(incoming.Rows(i)("桩号"))
            If st < startBase - tol OrElse st > startBase + CDec(total) + tol Then
                MessageBox.Show("桩号文件第 " & (i + 1) & " 个桩号 " & FormatNumber(st) &
                                " 超出当前线路桩号范围 [" & FormatNumber(startBase) & ", " & FormatNumber(startBase + CDec(total)) & "]，未导入。",
                                "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return
            End If
        Next

        Dim newEndStation As Decimal = If(importEnd Is Nothing, startBase + CDec(total), CDec(importEnd("桩号")))
        Dim newEndDist As Double = Math.Max(0.0, Math.Min(total, CDbl(newEndStation - startBase)))
        Dim dtNew As DataTable = _stations.Clone()
        Dim rStart As DataRow = dtNew.NewRow()
        rStart("桩号") = startBase
        rStart("距离") = 0.0
        rStart("类型") = KIND_START
        rStart("名称") = If(importStart Is Nothing,
                            If(oldStart Is Nothing, "", Convert.ToString(oldStart("名称"))),
                            Convert.ToString(importStart("名称")).Trim())
        dtNew.Rows.Add(rStart)
        If newEndDist > NEAR_TOL Then
            Dim rEnd As DataRow = dtNew.NewRow()
            rEnd("桩号") = newEndStation
            rEnd("距离") = newEndDist
            rEnd("类型") = KIND_END
            rEnd("名称") = If(importEnd Is Nothing,
                              If(oldEnd Is Nothing, "", Convert.ToString(oldEnd("名称"))),
                              Convert.ToString(importEnd("名称")).Trim())
            dtNew.Rows.Add(rEnd)
        End If

        For Each r As DataRow In incoming.Rows
            Dim nm As String = Convert.ToString(r("名称")).Trim()
            Dim kind As String = Convert.ToString(r("类型")).Trim()
            If kind = "" Then kind = ImportedKindOf(nm)
            If kind = KIND_START OrElse kind = KIND_END Then Continue For
            Dim st As Decimal = CDec(r("桩号"))
            Dim d As Double = Math.Max(0.0, Math.Min(total, CDbl(st - startBase)))
            Dim target As DataRow = FindStationRowIn(dtNew, d)
            If target Is Nothing Then
                Dim nr As DataRow = dtNew.NewRow()
                nr("桩号") = Decimal.Round(st, 3)
                nr("距离") = d
                nr("类型") = kind
                nr("名称") = nm
                dtNew.Rows.Add(nr)
            Else
                target("名称") = MergeName(Convert.ToString(target("名称")), nm)
                Dim oldType As String = Convert.ToString(target("类型"))
                If oldType <> KIND_START AndAlso oldType <> KIND_END AndAlso kind <> "" AndAlso kind <> KIND_IMPORT Then target("类型") = kind
            End If
        Next
        _stations = dtNew
        SortStations()
        RefreshGrid()
        MessageBox.Show("已导入 " & incoming.Rows.Count & " 个桩号（起始桩号 " & FormatNumber(startBase) & "）。",
                        "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

    ''' <summary>按导入文件的点名判断类型：QD→起点，ZD→终点，ZZ+数字→平面转折点，其余→导入。</summary>
    Private Shared Function ImportedKindOf(name As String) As String
        Dim code As String = name.Trim().ToUpperInvariant()
        If code = "QD" Then Return KIND_START
        If code = "ZD" Then Return KIND_END
        Dim n As Integer
        If code.Length > 2 AndAlso code.StartsWith("ZZ") AndAlso Integer.TryParse(code.Substring(2), n) Then Return KIND_TURN
        Return KIND_IMPORT
    End Function

    ''' <summary>合并同里程名称（用「、」连接，不重复）。</summary>
    Private Shared Function MergeName(oldName As String, newName As String) As String
        If String.IsNullOrWhiteSpace(newName) Then Return oldName
        Dim names() As String = oldName.Split(New Char() {"、"c}, StringSplitOptions.RemoveEmptyEntries)
        If Array.IndexOf(names, newName) >= 0 Then Return oldName
        Return If(String.IsNullOrEmpty(oldName), newName, oldName & "、" & newName)
    End Function

    Private Sub btnExportCoord_Click(sender As Object, e As EventArgs) Handles btnExportCoord.Click
        _grid.EndEdit()
        Using sfd As New SaveFileDialog()
            sfd.Title = prefix_name & "选择逐桩坐标表保存位置"
            sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            sfd.DefaultExt = "xlsx"
            sfd.FileName = "逐桩坐标表.xlsx"
            sfd.OverwritePrompt = True
            If sfd.ShowDialog(Me) <> DialogResult.OK Then Return
            Dim filePath As String = sfd.FileName
            If Not filePath.ToLowerInvariant().EndsWith(".xlsx") Then filePath &= ".xlsx"
            Try
                Dim dt As New DataTable()
                dt.Columns.Add("Station", GetType(String)).Caption = "桩号"
                dt.Columns.Add("North", GetType(Double)).Caption = "N (X)"
                dt.Columns.Add("East", GetType(Double)).Caption = "E (Y)"
                For Each r As DataRow In _stations.AsEnumerable().OrderBy(Function(x) CDbl(x("距离")))
                    Dim angle As Double = 0.0
                    Dim pt As ZwSoft.ZwCAD.Geometry.Point2d = _path.PointAt(CDbl(r("距离")), angle)
                    Dim nr As DataRow = dt.NewRow()
                    nr("Station") = StationHelper.FormatStation(CDec(r("桩号")), StationPrefix, StationPrecision)
                    nr("North") = Math.Round(pt.Y, 3)
                    nr("East") = Math.Round(pt.X, 3)
                    dt.Rows.Add(nr)
                Next
                Dim ds As New DataSet()
                ds.Tables.Add(dt)
                Dim names As New ArrayList()
                names.Add("逐桩坐标表")
                If Not Export_dataset_to_excel(ds, filePath, names) Then
                    MessageBox.Show("导出逐桩坐标表失败：" & ExportLastError, "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    Return
                End If
                MessageBox.Show("已导出 " & dt.Rows.Count & " 个桩号坐标到：" & vbCrLf & filePath, "绘制桩号",
                                MessageBoxButtons.OK, MessageBoxIcon.Information)
            Catch ex As Exception
                MessageBox.Show("导出逐桩坐标表失败：" & ex.Message, "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            End Try
        End Using
    End Sub

    Private Sub btnDraw_Click(sender As Object, e As EventArgs) Handles btnDraw.Click
        _grid.EndEdit()
        If _stations.Rows.Count < 2 Then
            MessageBox.Show("至少需要起点、终点两个桩号。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        Me.DialogResult = DialogResult.OK
        Me.Close()
    End Sub

End Class