Imports System.Collections.Generic
Imports System.Drawing
Imports System.Globalization
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 放坡参数设置窗口（仿飞时达放坡参数输入）：挖方、填方分列左右，各自一个开关 + 逐级「坡度 1:m + 坡高 + 马道宽」，
''' 行数任意（几行就是几级边坡），每行可单独编辑；底部「保存/导入」读写 JSON 文件，「确定」把参数交回命令。
''' 窗口创建时先读图纸所在文件夹的参数文件（默认「放坡设置参数.json」，也接受目录内其他带
''' app="HW_slope_params" 标记的 json）；无有效文件则载入程序内置默认参数（挖 3 级 1:0.75、填 3 级 1:1，马道 2m）。
''' 每级坡高逐级独立设置（默认挖 8m、填 10m），最后一级马道保留在表中但不参与计算（末级之后按末级坡度延伸至交地）。
''' 全部界面在代码中构建，不使用 designer/resx，避免资源编译问题。
''' </summary>
Public Class Form_SlopeParams
    Inherits Form

    Private Const GRID_ROW_H As Integer = 24
    Private Const MAX_ROWS As Integer = SlopeParams.MaxLevelsAllowed

    Private ReadOnly _db As Database
    Private _lineId As ObjectId
    Private _gridCut As DataGridView
    Private _gridFill As DataGridView
    Private _chkCut As CheckBox
    Private _chkFill As CheckBox
    ''' <summary>末级延伸方式（互斥二选一，恒有一项勾选）：按末级坡比延伸 / 垂直延伸交地。</summary>
    Private _chkTailExt As CheckBox
    Private _chkTailVert As CheckBox
    ''' <summary>凸角过渡方式单选（互斥）：1=圆弧（扇形，默认） / 2=锥坡（斜接）。</summary>
    Private _rbConvexArc As RadioButton
    Private _rbConvexMiter As RadioButton
    ''' <summary>程序化设置两个延伸复选框时挂起互斥联动（避免事件级联互相改写）。</summary>
    Private _syncTail As Boolean = False
    Private _lblNote As Label
    ''' <summary>本次放坡命令已选中的设计纵线节点（保存时随参数一并写入文件）；无则 Nothing。</summary>
    Private _designLine As List(Of DesignNode)

    ''' <summary>点「确定」后的参数（取消/关闭时保持 Nothing）。</summary>
    Public Property ResultParams As SlopeParams

    ''' <summary>本次参数是否已成功写入所选设计纵线的扩展数据（供命令栏回显提示）。</summary>
    Public Property BoundOk As Boolean

    Public Sub New(db As Database, Optional designLine As List(Of DesignNode) = Nothing,
                   Optional lineId As ObjectId = Nothing)
        _db = db
        _designLine = designLine
        _lineId = lineId
        BuildUi()
        InitFromLineOrMemoryOrFileOrDefaults()
    End Sub

    ' ===== 界面构建 =====

    Private Sub BuildUi()
        Me.SuspendLayout()
        Me.Text = "放坡参数设置"
        Me.Font = New System.Drawing.Font("Microsoft YaHei", 9.0F)
        Me.ClientSize = New Size(664, 500)
        Me.FormBorderStyle = FormBorderStyle.FixedDialog
        Me.MaximizeBox = False
        Me.MinimizeBox = False
        Me.ShowInTaskbar = False
        Me.StartPosition = FormStartPosition.CenterScreen

        Dim gCut As GroupBox = MakeGroup("挖方分级", 12, True, _gridCut)
        Dim gFill As GroupBox = MakeGroup("填方分级", 332, False, _gridFill)
        Controls.Add(gCut)
        Controls.Add(gFill)

        ' 参与侧复选框：置于分组框下方；勾选后该侧才进行计算、绘图与算量。
        _chkCut = New CheckBox()
        _chkCut.Text = "挖方边坡"
        _chkCut.AutoSize = True
        _chkCut.Location = New Point(24, 316)
        _chkCut.Checked = True
        Controls.Add(_chkCut)

        _chkFill = New CheckBox()
        _chkFill.Text = "填方边坡"
        _chkFill.AutoSize = True
        _chkFill.Location = New Point(344, 316)
        _chkFill.Checked = True
        Controls.Add(_chkFill)

        ' 凸角过渡方式：单选二选一，1=圆弧（默认） / 2=锥坡（斜接）。
        Dim lblConvex As New Label()
        lblConvex.Text = "凸角过渡方式："
        lblConvex.AutoSize = True
        lblConvex.Location = New Point(24, 364)
        Controls.Add(lblConvex)

        _rbConvexArc = New RadioButton()
        _rbConvexArc.Text = "1 圆弧（默认）"
        _rbConvexArc.AutoSize = True
        _rbConvexArc.Location = New Point(118, 362)
        _rbConvexArc.Checked = True
        Controls.Add(_rbConvexArc)

        _rbConvexMiter = New RadioButton()
        _rbConvexMiter.Text = "2 锥坡（斜接）"
        _rbConvexMiter.AutoSize = True
        _rbConvexMiter.Location = New Point(238, 362)
        Controls.Add(_rbConvexMiter)

        ' 末级延伸方式：二选一（恒有一项勾选）。默认「按末级坡比延伸」= 现状原则。
        Dim lblTail As New Label()
        lblTail.Text = "末级未交地时："
        lblTail.AutoSize = True
        lblTail.Location = New Point(24, 340)
        Controls.Add(lblTail)

        _chkTailExt = New CheckBox()
        _chkTailExt.Text = "按末级坡比延伸交地"
        _chkTailExt.AutoSize = True
        _chkTailExt.Location = New Point(118, 338)
        _chkTailExt.Checked = True
        Controls.Add(_chkTailExt)

        _chkTailVert = New CheckBox()
        _chkTailVert.Text = "垂直延伸交地（坡面竖直升高到穿出地面）"
        _chkTailVert.AutoSize = True
        _chkTailVert.Location = New Point(288, 338)
        Controls.Add(_chkTailVert)

        ' 互斥联动：勾选一方取消另一方；两项都不选时自动恢复默认项，保证恒有有效选择。
        AddHandler _chkTailExt.CheckedChanged, Sub()
            If _syncTail Then Return
            If Not _chkTailExt.Checked AndAlso Not _chkTailVert.Checked Then
                _chkTailExt.Checked = True
            ElseIf _chkTailExt.Checked Then
                _chkTailVert.Checked = False
            End If
        End Sub
        AddHandler _chkTailVert.CheckedChanged, Sub()
            If _syncTail Then Return
            If Not _chkTailVert.Checked AndAlso Not _chkTailExt.Checked Then
                _chkTailExt.Checked = True
            ElseIf _chkTailVert.Checked Then
                _chkTailExt.Checked = False
            End If
        End Sub

        _lblNote = New Label()
        _lblNote.Location = New Point(12, 386)
        _lblNote.Size = New Size(640, 56)
        _lblNote.ForeColor = Color.DimGray
        _lblNote.Text = "参数随当前设计纵线保存：点「确定」即把本表绑定到已选纵线；点「取消」不绑定、终止本次放坡。" & vbCrLf &
                         "末级边坡未交地时按上方勾选的方式延伸：按末级坡比延伸至交地，或垂直延伸至交地；末级马道保留但不参与计算。" & vbCrLf &
                         "分级编号：挖方边坡自下而上编号，填方边坡自上而下编号。"
        Controls.Add(_lblNote)

        Dim btnOk As New Button()
        btnOk.Text = "确定"
        btnOk.Location = New Point(444, 454)
        btnOk.Size = New Size(100, 32)
        AddHandler btnOk.Click, AddressOf OnOkClicked
        Controls.Add(btnOk)

        Dim btnCancel As New Button()
        btnCancel.Text = "取消"
        btnCancel.Location = New Point(552, 454)
        btnCancel.Size = New Size(100, 32)
        btnCancel.DialogResult = DialogResult.Cancel
        Controls.Add(btnCancel)

        Me.AcceptButton = btnOk
        Me.CancelButton = btnCancel
        Me.ResumeLayout()
    End Sub

    ''' <summary>构建一侧的分级表分组框（复选框在分组框下方单独放置），回传表格引用。</summary>
    Private Function MakeGroup(title As String, xPos As Integer, isCut As Boolean,
                               ByRef grid As DataGridView) As GroupBox
        Dim g As New GroupBox()
        g.Text = title
        g.Location = New Point(xPos, 10)
        g.Size = New Size(320, 296)

        grid = New DataGridView()
        grid.Location = New Point(12, 26)
        grid.Size = New Size(296, 176)
        grid.AllowUserToAddRows = False
        grid.AllowUserToDeleteRows = False
        grid.AllowUserToResizeRows = False
        grid.RowHeadersVisible = False
        grid.MultiSelect = False
        grid.SelectionMode = DataGridViewSelectionMode.CellSelect
        grid.EditMode = DataGridViewEditMode.EditOnEnter
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing
        grid.ColumnHeadersHeight = 26
        grid.BackgroundColor = Color.White
        grid.RowTemplate.Height = GRID_ROW_H

        Dim colNo As New DataGridViewTextBoxColumn()
        colNo.Name = "no"
        colNo.HeaderText = "级数"
        colNo.ReadOnly = True
        colNo.FillWeight = 30
        colNo.SortMode = DataGridViewColumnSortMode.NotSortable
        grid.Columns.Add(colNo)

        Dim colM As New DataGridViewTextBoxColumn()
        colM.Name = "m"
        colM.HeaderText = "坡度 1:m"
        colM.FillWeight = 58
        colM.SortMode = DataGridViewColumnSortMode.NotSortable
        grid.Columns.Add(colM)

        Dim colH As New DataGridViewTextBoxColumn()
        colH.Name = "h"
        colH.HeaderText = "坡高（m）"
        colH.FillWeight = 58
        colH.SortMode = DataGridViewColumnSortMode.NotSortable
        grid.Columns.Add(colH)

        Dim colB As New DataGridViewTextBoxColumn()
        colB.Name = "bermeW"
        colB.HeaderText = "马道宽（m）"
        colB.FillWeight = 66
        colB.SortMode = DataGridViewColumnSortMode.NotSortable
        grid.Columns.Add(colB)
        g.Controls.Add(grid)

        Dim gridL As DataGridView = grid          ' lambda 内不能捕获 ByRef 形参，先转存局部变量
        Dim isCutL As Boolean = isCut

        Dim btnAdd As New Button()
        btnAdd.Text = "增加一级"
        btnAdd.Location = New Point(12, 212)
        btnAdd.Size = New Size(96, 30)
        AddHandler btnAdd.Click,
            Sub(s As Object, e As System.EventArgs)
                If gridL.Rows.Count >= MAX_ROWS Then
                    MessageBox.Show("级数最多 " & MAX_ROWS & " 级。", "放坡参数",
                                    MessageBoxButtons.OK, MessageBoxIcon.Information)
                    Return
                End If
                AddLevelRow(gridL, isCutL)
                Renumber(gridL)
            End Sub
        g.Controls.Add(btnAdd)

        Dim btnDel As New Button()
        btnDel.Text = "删除末级"
        btnDel.Location = New Point(116, 212)
        btnDel.Size = New Size(96, 30)
        AddHandler btnDel.Click,
            Sub(s As Object, e As System.EventArgs)
                If gridL.Rows.Count <= 1 Then
                    MessageBox.Show("至少保留一级边坡。", "放坡参数",
                                    MessageBoxButtons.OK, MessageBoxIcon.Information)
                    Return
                End If
                gridL.Rows.RemoveAt(gridL.Rows.Count - 1)
                Renumber(gridL)
            End Sub
        g.Controls.Add(btnDel)

        g.ResumeLayout()
        Return g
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
        _syncTail = True                      ' 程序化赋值期间挂起互斥联动
        _chkTailExt.Checked = Not p.TailVertical
        _chkTailVert.Checked = p.TailVertical
        _syncTail = False
        _rbConvexMiter.Checked = p.ConvexMiter
        _rbConvexArc.Checked = Not p.ConvexMiter
        FillGrid(_gridCut, p.Cut)
        FillGrid(_gridFill, p.Fill)
    End Sub

    ' ===== 表格读写 =====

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
        q.TailVertical = _chkTailVert.Checked
        q.ConvexMiter = _rbConvexMiter.Checked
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

    Private Sub OnOkClicked(sender As Object, e As EventArgs)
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
''' 命令 wfpcs：单独打开放坡参数窗口（查看/编辑/保存/导入参数，不进行计算）。
''' 参数文件写到图纸所在文件夹（默认「放坡设置参数.json」），wfpsw 下次启动会自动载入。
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
                    ed.WriteMessage(vbLf & prefix_name & "参数已确认（本窗口不计算）。如需长期使用，请在窗口中点「保存」写入 json。")
                Else
                    ed.WriteMessage(vbLf & prefix_name & "已取消。")
                End If
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "打开放坡参数窗口出错：" & ex.Message)
        End Try
    End Sub

End Class
