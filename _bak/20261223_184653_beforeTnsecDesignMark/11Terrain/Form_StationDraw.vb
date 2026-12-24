Imports System.Collections.Generic
Imports System.Data
Imports System.Globalization
Imports System.Linq
Imports System.Windows.Forms
Imports DataTable = System.Data.DataTable

''' <summary>
''' 绘制桩号设置窗口：表格列出待绘制的桩号（桩号纯数字，单位 m；初始只有起点、终点），
''' 可添加多段线平面转折点、按间距等间距布置、删除选中行；设置桩号在左侧/右侧及桩号线长度后「绘制」。
''' 表格行 = 沿多段线的平面距离（「距离」列）+ 显示用桩号（「桩号」列），修改起始桩号时其余桩号同步平移。
''' 布局在 Form_StationDraw.Designer.vb（可用 VS 窗体设计器拖拽调整），本文件只放初始化、表格读写与事件逻辑。
''' </summary>
Partial Public Class Form_StationDraw
    Inherits Form

    Private Const KIND_START As String = "起点"
    Private Const KIND_END As String = "终点"
    Private Const KIND_TURN As String = "平面转折点"
    Private Const KIND_EQUAL As String = "等间距"
    ''' <summary>桩号重合判定容差（m）与等间距数量上限。</summary>
    Private Const NEAR_TOL As Double = 0.001
    Private Const MAX_EQUAL_COUNT As Integer = 5000

    Private ReadOnly _path As PolylinePath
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
        _path = path
        InitStations()
    End Sub

    ''' <summary>点「绘制」后的桩号表：列 序号 / 桩号 / 距离 / 类型，按距离升序。</summary>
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

    Private Sub InitStations()
        _stations.Columns.Add("序号", GetType(Integer))
        _stations.Columns.Add("桩号", GetType(Decimal))
        _stations.Columns.Add("距离", GetType(Double))
        _stations.Columns.Add("类型", GetType(String))
        Dim total As Decimal = Decimal.Round(CDec(_path.TotalLength), 3, MidpointRounding.AwayFromZero)
        _stations.Rows.Add(1, 0D, 0.0, KIND_START)
        _stations.Rows.Add(2, total, _path.TotalLength, KIND_END)
        _lblInfo.Text = "已选多段线总长：" & FormatNumber(total) & " m（表格中桩号为纯数字，单位 m）"
        _nudTickLen.Value = CDec(StationHelper.DefaultTickLength)
        RefreshGrid()
    End Sub

    ' ===== 表格读写 =====

    Private Sub RefreshGrid()
        _updating = True
        _grid.Rows.Clear()
        For Each r As DataRow In _stations.Rows
            _grid.Rows.Add(r("序号"), FormatNumber(CDec(r("桩号"))), r("类型"))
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
        For Each r As DataRow In _stations.Rows
            If Convert.ToString(r("类型")) = kind Then Return CDec(r("桩号"))
        Next
        Return 0D
    End Function

    Private Function HasStationNear(distance As Double) As Boolean
        For Each r As DataRow In _stations.Rows
            If Math.Abs(Convert.ToDouble(r("距离")) - distance) < NEAR_TOL Then Return True
        Next
        Return False
    End Function

    Private Shared Function TryParseDecimal(s As String, ByRef value As Decimal) As Boolean
        value = 0D
        If String.IsNullOrWhiteSpace(s) Then Return False
        Dim t As String = s.Trim()
        Return Decimal.TryParse(t, NumberStyles.Float Or NumberStyles.AllowThousands, CultureInfo.CurrentCulture, value) OrElse
               Decimal.TryParse(t, NumberStyles.Float Or NumberStyles.AllowThousands, CultureInfo.InvariantCulture, value)
    End Function

    Private Shared Function FormatNumber(v As Decimal) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

    ' ===== 界面事件 =====

    ''' <summary>编辑桩号单元格：起始桩号改变时其余桩号整体平移；其余行只改本行显示桩号，位置不变。</summary>
    Private Sub _grid_CellEndEdit(sender As Object, e As DataGridViewCellEventArgs) Handles _grid.CellEndEdit
        If _updating OrElse e.RowIndex < 0 OrElse e.ColumnIndex <> colStation.Index Then Return
        Dim row As DataRow = _stations.Rows(e.RowIndex)
        Dim cell As DataGridViewCell = _grid.Rows(e.RowIndex).Cells(e.ColumnIndex)
        Dim oldVal As Decimal = CDec(row("桩号"))
        Dim newVal As Decimal = 0D
        If Not TryParseDecimal(Convert.ToString(cell.Value), newVal) Then
            MessageBox.Show("桩号请输入有效数字（单位 m）。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            SetCellText(cell, FormatNumber(oldVal))
            Return
        End If
        newVal = Decimal.Round(newVal, 3, MidpointRounding.AwayFromZero)
        If newVal = oldVal Then
            SetCellText(cell, FormatNumber(oldVal))
            Return
        End If

        Dim isStart As Boolean = Convert.ToString(row("类型")) = KIND_START
        Dim delta As Decimal = newVal - oldVal
        row("桩号") = newVal
        If isStart Then
            For Each r As DataRow In _stations.Rows
                If r IsNot row Then r("桩号") = Decimal.Round(CDec(r("桩号")) + delta, 3, MidpointRounding.AwayFromZero)
            Next
        End If

        _updating = True
        For i As Integer = 0 To _stations.Rows.Count - 1
            _grid.Rows(i).Cells(colStation.Index).Value = FormatNumber(CDec(_stations.Rows(i)("桩号")))
        Next
        _updating = False
    End Sub

    Private Sub SetCellText(cell As DataGridViewCell, text As String)
        _updating = True
        cell.Value = text
        _updating = False
    End Sub

    ''' <summary>「添加平面转折点」：把多段线每个方向改变的内部顶点按里程加入桩号表（已在表中的跳过）。</summary>
    Private Sub btnAddTurn_Click(sender As Object, e As EventArgs) Handles btnAddTurn.Click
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
            _stations.Rows.Add(0, st, d, KIND_TURN)
            added += 1
        Next
        If added = 0 Then
            MessageBox.Show("平面转折点已全部在桩号表中。", "绘制桩号", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        SortStations()
        RefreshGrid()
    End Sub

    ''' <summary>「等间距布置」：按整桩号（间距的整数倍）在起终桩号之间重新生成等间距桩号，跳过与已有桩号重合处。</summary>
    Private Sub btnEqual_Click(sender As Object, e As EventArgs) Handles btnEqual.Click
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
                _stations.Rows.Add(0, st, d, KIND_EQUAL)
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