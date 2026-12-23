Imports System.Collections.Generic
Imports System.Drawing
Imports System.Globalization
Imports System.Linq
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 放坡参数设置窗口（仿飞时达放坡参数输入）：挖方、填方分列左右，各自一个开关 + 逐级「坡度 1:m + 坡高 + 马道宽」，
''' 行数任意（几行就是几级边坡），每行可单独编辑；「确定」把参数交回命令并绑定到设计纵线，「取消」终止放坡。
''' 窗口创建时先读设计纵线已绑定的参数，其次用内存中上次确认的参数，再读图纸所在文件夹的参数文件
''' （默认「放坡设置参数.json」，也接受目录内其他带 app="HW_slope_params" 标记的 json）；都无则载入内置默认参数
''' （挖 3 级 1:0.75、填 3 级 1:1，马道 2m）。
''' 每级坡高逐级独立设置（默认挖 8m、填 10m），最后一级马道保留在表中但不参与计算（末级之后按末级坡度延伸至交地）。
''' 布局在 Form_SlopeParams.Designer.vb（可用 VS 窗体设计器拖拽调整），本文件只放初始化、表格读写与事件逻辑。
''' </summary>
Partial Public Class Form_SlopeParams
    Inherits Form

    Private Const MAX_ROWS As Integer = SlopeParams.MaxLevelsAllowed

    Private ReadOnly _db As Database
    Private _lineId As ObjectId
    ''' <summary>本次放坡命令已选中的设计纵线节点（保存时随参数一并写入文件）；无则 Nothing。</summary>
    Private _designLine As List(Of DesignNode)

    ''' <summary>点「确定」后的参数（取消/关闭时保持 Nothing）。</summary>
    Public Property ResultParams As SlopeParams

    ''' <summary>本次参数是否已成功写入所选设计纵线的扩展数据（供命令栏回显提示）。</summary>
    Public Property BoundOk As Boolean

    ''' <summary>窗体设计器专用无参构造函数（运行时不调用）：只初始化布局，供 Visual Studio 设计器实例化预览。</summary>
    Public Sub New()
        InitializeComponent()
    End Sub

    Public Sub New(db As Database, Optional designLine As List(Of DesignNode) = Nothing,
                   Optional lineId As ObjectId = Nothing)
        _db = db
        _designLine = designLine
        _lineId = lineId
        InitializeComponent()
        WrapOptionGroups()
        FitGridRows()
        '_lblNote.Text = "参数随当前设计纵线保存：点「确定」即把本表（含末端控制方式）写入已选纵线的扩展数据（保存在图纸）；点「取消」不绑定、终止本次放坡。" & vbCrLf &
        '                 "边坡分级编号顺序：挖方边坡自下而上编号，填方边坡自上而下编号。" & vbCrLf &
        ' "放坡方式可选择仅进行挖方或填方。"
        InitFromLineOrMemoryOrFileOrDefaults()
    End Sub

    ''' <summary>
    ''' 表格行高按当前字高实测：设计器里写死的 24px 装不下微软雅黑 9pt（下拉笔画被切），
    ''' 这里用 TextRenderer 量一行字再留上下留白，DPI 变化时自动跟着变；表头同步撑开。
    ''' </summary>
    Private Sub FitGridRows()
        For Each grid As DataGridView In New DataGridView() {_gridCut, _gridFill}
            Dim rowH As Integer = TextRenderer.MeasureText("级1:m2.", grid.Font).Height + 10
            grid.RowTemplate.Height = rowH
            grid.ColumnHeadersHeight = rowH + 2
            For Each row As DataGridViewRow In grid.Rows
                row.Height = rowH
            Next
        Next
    End Sub

    ' ===== 界面事件（布局在 Form_SlopeParams.Designer.vb，用 VS 设计器拖拽调整）=====

    ''' <summary>
    ''' WinForms 的单选钮按「父容器」分组：窗体上若平铺四只单选钮，会被当成四选一。
    ''' 「凸点连接方式」「交地点计算方式」是两组相互独立的 2 选项，故各自包进一个 Panel，屏幕位置不变。
    ''' 挖方 / 填方 的末端控制方式本来就在各自的 GroupBox 里，无需处理。
    ''' </summary>
    Private Sub WrapOptionGroups()
        WrapRadioPair(lblConvex, _rbConvexArc, _rbConvexMiter)
        WrapRadioPair(lblToeMode, _rbToeStop, _rbToeCont)
    End Sub

    ''' <summary>把「标题 + 两个单选钮」装进同一只透明 Panel（外接矩形与设计器完全一致，位置尺寸都不写死）。</summary>
    Private Sub WrapRadioPair(lbl As Label, rbFirst As RadioButton, rbSecond As RadioButton)
        Dim host As Control = lbl.Parent
        Dim area As Rectangle = Rectangle.Union(Rectangle.Union(lbl.Bounds, rbFirst.Bounds), rbSecond.Bounds)
        Dim pnl As New Panel With {
            .Location = area.Location,
            .Size = area.Size,
            .BackColor = Color.Transparent}
        For Each ctl As Control In New Control() {rbSecond, rbFirst, lbl}
            host.Controls.Remove(ctl)
            ctl.Location = New Point(ctl.Left - area.Left, ctl.Top - area.Top)
            pnl.Controls.Add(ctl)
        Next
        host.Controls.Add(pnl)
        pnl.BringToFront()
    End Sub



    ''' <summary>「增加一级」：沿用末级的坡度/坡高/马道宽追加一行，挖填两侧共用（按按钮所在分组框找表格）。</summary>
    Private Sub OnAddLevel(sender As Object, e As EventArgs) Handles btnAddCut.Click, btnAddFill.Click
        Dim grid As DataGridView = LevelGridOf(DirectCast(sender, Button))
        If grid.Rows.Count >= MAX_ROWS Then
            MessageBox.Show("级数最多 " & MAX_ROWS & " 级。", "放坡参数", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        AddLevelRow(grid, grid Is _gridCut)
        Renumber(grid)
    End Sub

    ''' <summary>「删除末级」：删最后一行并重排序号，至少保留一级。</summary>
    Private Sub OnDeleteLevel(sender As Object, e As EventArgs) Handles btnDeleteCut.Click, btnDeleteFill.Click
        Dim grid As DataGridView = LevelGridOf(DirectCast(sender, Button))
        If grid.Rows.Count <= 1 Then
            MessageBox.Show("至少保留一级边坡。", "放坡参数", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        grid.Rows.RemoveAt(grid.Rows.Count - 1)
        Renumber(grid)
    End Sub

    Private Shared Function LevelGridOf(btn As Button) As DataGridView
        Return btn.Parent.Controls.OfType(Of DataGridView)().First()
    End Function

    ' ===== 初始化（图纸目录 json → 否则内置默认）=====

    Private Sub InitFromLineOrMemoryOrFileOrDefaults()
        ' 1) 本纵线 XData 已绑定的参数（方案 A 逐值链式记录）→ 优先采用。
        If _lineId.IsValid Then
            Dim sp As SlopeParams = Nothing
            Dim err As String = ""
            If Command_HwSlope.TryReadParams(_db, _lineId, sp, err) Then
                Apply(sp)
                Return
            End If
        End If
        ' 2) 内存已有有效参数（导入命令读入/上次确认）→ 直接采用，不再填内置默认。
        If SlopeParams.MemoryParams IsNot Nothing Then
            Apply(SlopeParams.MemoryParams)
            Return
        End If
        ' 3) 图纸目录下的参数文件；4) 都无则内置默认。
        Dim p As SlopeParams = Nothing
        Dim err2 As String = ""
        Dim path As String = ""
        If SlopeParams.LoadForDrawing(_db, p, err2, path) Then
            Apply(p)
        Else
            Apply(SlopeParams.Defaults())
        End If
    End Sub

    Private Sub Apply(p As SlopeParams)
        _chkCut.Checked = p.DoCut
        _chkFill.Checked = p.DoFill
        ApplyTail(_rbCutFlate, _rbCutVert, p.CutTailMode)
        ApplyTail(_rbFillFlate, _rbFillVert, p.FillTailMode)
        _rbConvexMiter.Checked = p.ConvexMiter
        _rbConvexArc.Checked = Not p.ConvexMiter
        _rbToeCont.Checked = (p.ToeMode = 2)
        _rbToeStop.Checked = (p.ToeMode <> 2)
        FillGrid(_gridCut, p.Cut)
        FillGrid(_gridFill, p.Fill)
    End Sub

    ''' <summary>把一侧的末端控制方式回填到该侧的两个单选。</summary>
    Private Shared Sub ApplyTail(rbFlate As RadioButton, rbVert As RadioButton, mode As Integer)
        rbVert.Checked = (mode = 2)
        rbFlate.Checked = (mode <> 2)
    End Sub

    ''' <summary>读一侧的末端控制方式：选中方式 2 为垂直延伸，其余为按坡比延伸（默认）。</summary>
    Private Shared Sub ReadTail(rbVert As RadioButton, ByRef mode As Integer)
        mode = If(rbVert.Checked, 2, 1)
    End Sub

    ' ===== 表格读写 ======

    Private Shared Sub FillGrid(grid As DataGridView, lv As List(Of SlopeLevel))
        grid.Rows.Clear()
        For i As Integer = 0 To lv.Count - 1
            grid.Rows.Add((i + 1).ToString(CultureInfo.InvariantCulture),
                          Fmt(lv(i).M), Fmt(lv(i).H), Fmt(lv(i).BermeW))
        Next
    End Sub

    Private Shared Sub AddLevelRow(grid As DataGridView, isCut As Boolean)
        Dim m As Double = If(isCut, 0.75, 1.0)
        Dim h As Double = If(isCut, SlopeParams.StepHCutDefault, SlopeParams.StepHFillDefault)
        Dim bw As Double = 2.0
        If grid.Rows.Count > 0 Then
            Dim last As DataGridViewRow = grid.Rows(grid.Rows.Count - 1)
            Dim vm As Double, vh As Double, vb As Double
            If TryParseNum(Convert.ToString(last.Cells(1).Value), vm) Then m = vm
            If TryParseNum(Convert.ToString(last.Cells(2).Value), vh) Then h = vh
            If TryParseNum(Convert.ToString(last.Cells(3).Value), vb) Then bw = vb
        End If
        grid.Rows.Add((grid.Rows.Count + 1).ToString(CultureInfo.InvariantCulture),
                      Fmt(m), Fmt(h), Fmt(bw))
        grid.CurrentCell = grid.Rows(grid.Rows.Count - 1).Cells(1)
        grid.BeginEdit(True)
    End Sub

    Private Shared Sub Renumber(grid As DataGridView)
        For i As Integer = 0 To grid.Rows.Count - 1
            grid.Rows(i).Cells(0).Value = (i + 1).ToString(CultureInfo.InvariantCulture)
        Next
    End Sub

    ''' <summary>读表格为分级表并校验（m&gt;0、马道宽≥0、级数 1~上限）。</summary>
    Private Shared Function ReadGrid(grid As DataGridView, sideName As String,
                                     ByRef list As List(Of SlopeLevel), ByRef err As String) As Boolean
        list = New List(Of SlopeLevel)()
        err = ""
        grid.EndEdit()
        If grid.Rows.Count = 0 Then
            err = sideName & "至少需要一级边坡。"
            Return False
        End If
        If grid.Rows.Count > MAX_ROWS Then
            err = sideName & "级数超过上限 " & MAX_ROWS & "。"
            Return False
        End If
        For i As Integer = 0 To grid.Rows.Count - 1
            Dim m As Double, h As Double, bw As Double
            If Not TryParseNum(Convert.ToString(grid.Rows(i).Cells(1).Value), m) Then
                err = sideName & "第 " & (i + 1) & " 级坡度不是有效数字。"
                Return False
            End If
            If m < 0.0 Then
                err = sideName & "第 " & (i + 1) & " 级坡度 1:m 的 m 不能为负（0 表示垂直挡墙级）。"
                Return False
            End If
            If Not TryParseNum(Convert.ToString(grid.Rows(i).Cells(2).Value), h) Then
                err = sideName & "第 " & (i + 1) & " 级坡高不是有效数字。"
                Return False
            End If
            If h <= 0.0 Then
                err = sideName & "第 " & (i + 1) & " 级坡高必须大于 0。"
                Return False
            End If
            If Not TryParseNum(Convert.ToString(grid.Rows(i).Cells(3).Value), bw) Then
                err = sideName & "第 " & (i + 1) & " 级马道宽度不是有效数字。"
                Return False
            End If
            If bw < 0.0 Then
                err = sideName & "第 " & (i + 1) & " 级马道宽度不能为负。"
                Return False
            End If
            list.Add(New SlopeLevel(i + 1, m, bw, h))
        Next
        Return True
    End Function

    ''' <summary>从界面收集参数并校验；返回 False 时 err 说明原因。</summary>
    Private Function Collect(ByRef p As SlopeParams, ByRef err As String) As Boolean
        p = Nothing : err = ""
        Dim q As New SlopeParams()
        q.DoCut = _chkCut.Checked
        q.DoFill = _chkFill.Checked
        Dim cutMode As Integer, fillMode As Integer
        ReadTail(_rbCutVert, cutMode)
        ReadTail(_rbFillVert, fillMode)
        q.CutTailMode = cutMode
        q.FillTailMode = fillMode
        q.ConvexMiter = _rbConvexMiter.Checked
        q.ToeMode = If(_rbToeCont.Checked, 2, 1)
        If Not q.DoCut AndAlso Not q.DoFill Then
            err = "请至少勾选「挖方边坡」或「填方边坡」；都不勾选将终止放坡命令。"
            Return False
        End If
        Dim cutErr As String = ""
        If Not ReadGrid(_gridCut, "挖方", q.Cut, cutErr) Then
            ' 未参与计算的一侧允许保留无效内容，回退默认值，避免挡住确定
            If q.DoCut Then
                err = cutErr
                Return False
            End If
            q.Cut = SlopeParams.Defaults().Cut
        End If
        Dim fillErr As String = ""
        If Not ReadGrid(_gridFill, "填方", q.Fill, fillErr) Then
            If q.DoFill Then
                err = fillErr
                Return False
            End If
            q.Fill = SlopeParams.Defaults().Fill
        End If
        p = q
        Return True
    End Function

    ' ===== 按钮 =====

    Private Sub OnOkClicked(sender As Object, e As EventArgs) Handles btnOk.Click
        Dim p As SlopeParams = Nothing
        Dim err As String = ""
        If Not Collect(p, err) Then
            MessageBox.Show(err, "放坡参数", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        ResultParams = p
        SlopeParams.MemoryParams = p.Clone()
        BoundOk = False
        ' 确定：把本表参数回绑到之前选定的设计纵线（XData 逐值链式记录）；取消则不进入本方法、不绑定。
        If _lineId.IsValid Then
            Try
                Using tr As Transaction = _db.TransactionManager.StartTransaction()
                    Dim ent As Entity = TryCast(tr.GetObject(_lineId, OpenMode.ForWrite), Entity)
                    If ent IsNot Nothing Then
                        Command_HwSlope.WriteParamsXData(ent, p)
                        BoundOk = True
                    End If
                    tr.Commit()
                End Using
            Catch ex As System.Exception
                MessageBox.Show("参数写入纵线扩展数据失败：" & ex.Message, "放坡参数",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning)
            End Try
        End If
        Me.DialogResult = DialogResult.OK
        Me.Close()
    End Sub

    ' ===== 小工具 =====

    Private Shared Function TryParseNum(s As String, ByRef v As Double) As Boolean
        v = 0.0
        If String.IsNullOrWhiteSpace(s) Then Return False
        Dim t As String = s.Trim()
        If Double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, v) Then Return True
        Return Double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, v)
    End Function

    Private Shared Function Fmt(v As Double) As String
        Return v.ToString("0.####", CultureInfo.InvariantCulture)
    End Function


End Class

''' <summary>
''' 命令 wfpcs：单独打开放坡参数窗口（查看/编辑参数，不进行计算）。窗口内的「确定/取消」逻辑与 wfpsw 一致。
''' </summary>
Public Class Command_SlopeParams

    <CommandMethod("wfpcs")>
    Public Sub EditSlopeParams()
        Dim doc As Document = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "放坡参数设置 wfpcs")
        Try
            Using f As New Form_SlopeParams(doc.Database)
                Dim dr As DialogResult
                Try
                    dr = ZwSoft.ZwCAD.ApplicationServices.Application.ShowModalDialog(f)
                Catch
                    dr = f.ShowDialog()
                End Try
                If dr = DialogResult.OK AndAlso f.ResultParams IsNot Nothing Then
                    ed.WriteMessage(vbLf & prefix_name & "参数已确认（本窗口不计算），下次放坡将沿用。")
                Else
                    ed.WriteMessage(vbLf & prefix_name & "已取消。")
                End If
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "打开放坡参数窗口出错：" & ex.Message)
        End Try
    End Sub

End Class
