<Global.Microsoft.VisualBasic.CompilerServices.DesignerGenerated()>
Partial Class Form_SlopeParams
    Inherits System.Windows.Forms.Form

    'Form 重写 Dispose，以清理组件列表。
    <System.Diagnostics.DebuggerNonUserCode()>
    Protected Overrides Sub Dispose(ByVal disposing As Boolean)
        Try
            If disposing AndAlso components IsNot Nothing Then
                components.Dispose()
            End If
        Finally
            MyBase.Dispose(disposing)
        End Try
    End Sub

    'Windows 窗体设计器所必需的
    Private components As System.ComponentModel.IContainer

    '注意: 以下过程是 Windows 窗体设计器所必需的
    '可以使用 Windows 窗体设计器修改它。不要使用代码编辑器修改它。
    <System.Diagnostics.DebuggerStepThrough()>
    Private Sub InitializeComponent()
        Me.gCut = New System.Windows.Forms.GroupBox()
        Me._gridCut = New System.Windows.Forms.DataGridView()
        Me.colCutNo = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colCutM = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colCutH = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colCutBermeW = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.btnAddCut = New System.Windows.Forms.Button()
        Me.btnDeleteCut = New System.Windows.Forms.Button()
        Me.gFill = New System.Windows.Forms.GroupBox()
        Me._gridFill = New System.Windows.Forms.DataGridView()
        Me.colFillNo = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colFillM = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colFillH = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colFillBermeW = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.btnAddFill = New System.Windows.Forms.Button()
        Me.btnDeleteFill = New System.Windows.Forms.Button()
        Me.lblTailCut = New System.Windows.Forms.Label()
        Me._rbCutFlate = New System.Windows.Forms.RadioButton()
        Me._rbCutVert = New System.Windows.Forms.RadioButton()
        Me.lblTailFill = New System.Windows.Forms.Label()
        Me._rbFillFlate = New System.Windows.Forms.RadioButton()
        Me._rbFillVert = New System.Windows.Forms.RadioButton()
        Me._chkCut = New System.Windows.Forms.CheckBox()
        Me._chkFill = New System.Windows.Forms.CheckBox()
        Me.lblConvex = New System.Windows.Forms.Label()
        Me._rbConvexArc = New System.Windows.Forms.RadioButton()
        Me._rbConvexMiter = New System.Windows.Forms.RadioButton()
        Me.lblToeMode = New System.Windows.Forms.Label()
        Me._rbToeStop = New System.Windows.Forms.RadioButton()
        Me._rbToeCont = New System.Windows.Forms.RadioButton()
        Me._lblNote = New System.Windows.Forms.Label()
        Me.btnOk = New System.Windows.Forms.Button()
        Me.btnCancel = New System.Windows.Forms.Button()
        Me.gCut.SuspendLayout()
        CType(Me._gridCut, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.gFill.SuspendLayout()
        CType(Me._gridFill, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.SuspendLayout()
        '
        'gCut
        '
        Me.gCut.Anchor = CType(((System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Left) _
            Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me.gCut.Controls.Add(Me._gridCut)
        Me.gCut.Controls.Add(Me.btnAddCut)
        Me.gCut.Controls.Add(Me.btnDeleteCut)
        Me.gCut.Controls.Add(Me.lblTailCut)
        Me.gCut.Controls.Add(Me._rbCutFlate)
        Me.gCut.Controls.Add(Me._rbCutVert)
        Me.gCut.Location = New System.Drawing.Point(12, 10)
        Me.gCut.Name = "gCut"
        Me.gCut.Size = New System.Drawing.Size(344, 318)
        Me.gCut.TabIndex = 0
        Me.gCut.TabStop = False
        Me.gCut.Text = "挖方分级"
        '
        '_gridCut
        '
        Me._gridCut.AllowUserToAddRows = False
        Me._gridCut.AllowUserToDeleteRows = False
        Me._gridCut.AllowUserToResizeRows = False
        Me._gridCut.Anchor = CType(((System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Left) _
            Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me._gridCut.AutoSizeColumnsMode = System.Windows.Forms.DataGridViewAutoSizeColumnsMode.Fill
        Me._gridCut.BackgroundColor = System.Drawing.Color.White
        Me._gridCut.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing
        Me._gridCut.ColumnHeadersHeight = 26
        Me._gridCut.Columns.AddRange(New System.Windows.Forms.DataGridViewColumn() {Me.colCutNo, Me.colCutM, Me.colCutH, Me.colCutBermeW})
        Me._gridCut.EditMode = System.Windows.Forms.DataGridViewEditMode.EditOnKeystrokeOrF2
        Me._gridCut.Location = New System.Drawing.Point(10, 24)
        Me._gridCut.MultiSelect = False
        Me._gridCut.Name = "_gridCut"
        Me._gridCut.ReadOnly = False
        Me._gridCut.RowHeadersVisible = False
        Me._gridCut.RowTemplate.Height = 24
        Me._gridCut.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.CellSelect
        Me._gridCut.Size = New System.Drawing.Size(324, 150)
        Me._gridCut.TabIndex = 0
        '
        'colCutNo
        '
        Me.colCutNo.FillWeight = 30.0!
        Me.colCutNo.HeaderText = "级数"
        Me.colCutNo.Name = "cutNo"
        Me.colCutNo.ReadOnly = True
        Me.colCutNo.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colCutM
        '
        Me.colCutM.FillWeight = 58.0!
        Me.colCutM.HeaderText = "坡度 1:m"
        Me.colCutM.Name = "cutM"
        Me.colCutM.ReadOnly = False
        Me.colCutM.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colCutH
        '
        Me.colCutH.FillWeight = 58.0!
        Me.colCutH.HeaderText = "坡高（m）"
        Me.colCutH.Name = "cutH"
        Me.colCutH.ReadOnly = False
        Me.colCutH.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colCutBermeW
        '
        Me.colCutBermeW.FillWeight = 66.0!
        Me.colCutBermeW.HeaderText = "马道宽（m）"
        Me.colCutBermeW.Name = "cutBermeW"
        Me.colCutBermeW.ReadOnly = False
        Me.colCutBermeW.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'btnAddCut
        '
        Me.btnAddCut.Location = New System.Drawing.Point(10, 180)
        Me.btnAddCut.Name = "btnAddCut"
        Me.btnAddCut.Size = New System.Drawing.Size(96, 30)
        Me.btnAddCut.TabIndex = 1
        Me.btnAddCut.Text = "增加一级"
        Me.btnAddCut.UseVisualStyleBackColor = True
        '
        'btnDeleteCut
        '
        Me.btnDeleteCut.Location = New System.Drawing.Point(116, 180)
        Me.btnDeleteCut.Name = "btnDeleteCut"
        Me.btnDeleteCut.Size = New System.Drawing.Size(96, 30)
        Me.btnDeleteCut.TabIndex = 2
        Me.btnDeleteCut.Text = "删除末级"
        Me.btnDeleteCut.UseVisualStyleBackColor = True
        '
        'gFill
        '
        Me.gFill.Anchor = CType(((System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Left) _
            Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me.gFill.Controls.Add(Me._gridFill)
        Me.gFill.Controls.Add(Me.btnAddFill)
        Me.gFill.Controls.Add(Me.btnDeleteFill)
        Me.gFill.Controls.Add(Me.lblTailFill)
        Me.gFill.Controls.Add(Me._rbFillFlate)
        Me.gFill.Controls.Add(Me._rbFillVert)
        Me.gFill.Location = New System.Drawing.Point(364, 10)
        Me.gFill.Name = "gFill"
        Me.gFill.Size = New System.Drawing.Size(344, 318)
        Me.gFill.TabIndex = 1
        Me.gFill.TabStop = False
        Me.gFill.Text = "填方分级"
        '
        '_gridFill
        '
        Me._gridFill.AllowUserToAddRows = False
        Me._gridFill.AllowUserToDeleteRows = False
        Me._gridFill.AllowUserToResizeRows = False
        Me._gridFill.Anchor = CType(((System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Left) _
            Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me._gridFill.AutoSizeColumnsMode = System.Windows.Forms.DataGridViewAutoSizeColumnsMode.Fill
        Me._gridFill.BackgroundColor = System.Drawing.Color.White
        Me._gridFill.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing
        Me._gridFill.ColumnHeadersHeight = 26
        Me._gridFill.Columns.AddRange(New System.Windows.Forms.DataGridViewColumn() {Me.colFillNo, Me.colFillM, Me.colFillH, Me.colFillBermeW})
        Me._gridFill.EditMode = System.Windows.Forms.DataGridViewEditMode.EditOnKeystrokeOrF2
        Me._gridFill.Location = New System.Drawing.Point(10, 24)
        Me._gridFill.MultiSelect = False
        Me._gridFill.Name = "_gridFill"
        Me._gridFill.ReadOnly = False
        Me._gridFill.RowHeadersVisible = False
        Me._gridFill.RowTemplate.Height = 24
        Me._gridFill.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.CellSelect
        Me._gridFill.Size = New System.Drawing.Size(324, 150)
        Me._gridFill.TabIndex = 0
        '
        'colFillNo
        '
        Me.colFillNo.FillWeight = 30.0!
        Me.colFillNo.HeaderText = "级数"
        Me.colFillNo.Name = "fillNo"
        Me.colFillNo.ReadOnly = True
        Me.colFillNo.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colFillM
        '
        Me.colFillM.FillWeight = 58.0!
        Me.colFillM.HeaderText = "坡度 1:m"
        Me.colFillM.Name = "fillM"
        Me.colFillM.ReadOnly = False
        Me.colFillM.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colFillH
        '
        Me.colFillH.FillWeight = 58.0!
        Me.colFillH.HeaderText = "坡高（m）"
        Me.colFillH.Name = "fillH"
        Me.colFillH.ReadOnly = False
        Me.colFillH.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colFillBermeW
        '
        Me.colFillBermeW.FillWeight = 66.0!
        Me.colFillBermeW.HeaderText = "马道宽（m）"
        Me.colFillBermeW.Name = "fillBermeW"
        Me.colFillBermeW.ReadOnly = False
        Me.colFillBermeW.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'btnAddFill
        '
        Me.btnAddFill.Location = New System.Drawing.Point(10, 180)
        Me.btnAddFill.Name = "btnAddFill"
        Me.btnAddFill.Size = New System.Drawing.Size(96, 30)
        Me.btnAddFill.TabIndex = 1
        Me.btnAddFill.Text = "增加一级"
        Me.btnAddFill.UseVisualStyleBackColor = True
        '
        'btnDeleteFill
        '
        Me.btnDeleteFill.Location = New System.Drawing.Point(116, 180)
        Me.btnDeleteFill.Name = "btnDeleteFill"
        Me.btnDeleteFill.Size = New System.Drawing.Size(96, 30)
        Me.btnDeleteFill.TabIndex = 2
        Me.btnDeleteFill.Text = "删除末级"
        Me.btnDeleteFill.UseVisualStyleBackColor = True
        '
        'lblTailCut
        '
        Me.lblTailCut.AutoSize = True
        Me.lblTailCut.Location = New System.Drawing.Point(10, 218)
        Me.lblTailCut.Name = "lblTailCut"
        Me.lblTailCut.TabIndex = 20
        Me.lblTailCut.Text = "末端控制方式（末级未交地）："
        '
        '_rbCutFlate
        '
        Me._rbCutFlate.AutoSize = True
        Me._rbCutFlate.Checked = True
        Me._rbCutFlate.Location = New System.Drawing.Point(10, 242)
        Me._rbCutFlate.Name = "_rbCutFlate"
        Me._rbCutFlate.TabStop = True
        Me._rbCutFlate.Text = "1 按坡比延伸交地"
        Me._rbCutFlate.UseVisualStyleBackColor = True
        '
        '_rbCutVert
        '
        Me._rbCutVert.AutoSize = True
        Me._rbCutVert.Location = New System.Drawing.Point(10, 270)
        Me._rbCutVert.Name = "_rbCutVert"
        Me._rbCutVert.Text = "2 垂直延伸交地（坡面竖直升高穿出地面）"
        Me._rbCutVert.UseVisualStyleBackColor = True
        '
        'lblTailFill
        '
        Me.lblTailFill.AutoSize = True
        Me.lblTailFill.Location = New System.Drawing.Point(10, 218)
        Me.lblTailFill.Name = "lblTailFill"
        Me.lblTailFill.Text = "末端控制方式（末级未交地）："
        '
        '_rbFillFlate
        '
        Me._rbFillFlate.AutoSize = True
        Me._rbFillFlate.Checked = True
        Me._rbFillFlate.Location = New System.Drawing.Point(10, 242)
        Me._rbFillFlate.Name = "_rbFillFlate"
        Me._rbFillFlate.TabStop = True
        Me._rbFillFlate.Text = "1 按坡比延伸交地"
        Me._rbFillFlate.UseVisualStyleBackColor = True
        '
        '_rbFillVert
        '
        Me._rbFillVert.AutoSize = True
        Me._rbFillVert.Location = New System.Drawing.Point(10, 270)
        Me._rbFillVert.Name = "_rbFillVert"
        Me._rbFillVert.Text = "2 垂直延伸交地（坡面竖直延伸穿出地面）"
        Me._rbFillVert.UseVisualStyleBackColor = True
        '
        '_chkCut
        '
        Me._chkCut.AutoSize = True
        Me._chkCut.Checked = True
        Me._chkCut.CheckState = System.Windows.Forms.CheckState.Checked
        Me._chkCut.Location = New System.Drawing.Point(12, 336)
        Me._chkCut.Name = "_chkCut"
        Me._chkCut.TabIndex = 2
        Me._chkCut.Text = "挖方边坡"
        Me._chkCut.UseVisualStyleBackColor = True
        '
        '_chkFill
        '
        Me._chkFill.Anchor = CType((System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me._chkFill.AutoSize = True
        Me._chkFill.Checked = True
        Me._chkFill.CheckState = System.Windows.Forms.CheckState.Checked
        Me._chkFill.Location = New System.Drawing.Point(364, 336)
        Me._chkFill.Name = "_chkFill"
        Me._chkFill.TabIndex = 3
        Me._chkFill.Text = "填方边坡"
        Me._chkFill.UseVisualStyleBackColor = True
        '
        'lblConvex
        '
        Me.lblConvex.AutoSize = True
        Me.lblConvex.Location = New System.Drawing.Point(12, 364)
        Me.lblConvex.Name = "lblConvex"
        Me.lblConvex.TabIndex = 7
        Me.lblConvex.Text = "凸点连接方式："
        '
        '_rbConvexArc
        '
        Me._rbConvexArc.AutoSize = True
        Me._rbConvexArc.Checked = True
        Me._rbConvexArc.Location = New System.Drawing.Point(150, 362)
        Me._rbConvexArc.Name = "_rbConvexArc"
        Me._rbConvexArc.TabIndex = 8
        Me._rbConvexArc.TabStop = True
        Me._rbConvexArc.Text = "1 圆角"
        Me._rbConvexArc.UseVisualStyleBackColor = True
        '
        '_rbConvexMiter
        '
        Me._rbConvexMiter.AutoSize = True
        Me._rbConvexMiter.Location = New System.Drawing.Point(250, 362)
        Me._rbConvexMiter.Name = "_rbConvexMiter"
        Me._rbConvexMiter.TabIndex = 9
        Me._rbConvexMiter.Text = "2 斜角"
        Me._rbConvexMiter.UseVisualStyleBackColor = True
        '
        'lblToeMode
        '
        Me.lblToeMode.AutoSize = True
        Me.lblToeMode.Location = New System.Drawing.Point(12, 392)
        Me.lblToeMode.Name = "lblToeMode"
        Me.lblToeMode.TabIndex = 10
        Me.lblToeMode.Text = "交地点计算方式："
        '
        '_rbToeStop
        '
        Me._rbToeStop.AutoSize = True
        Me._rbToeStop.Checked = True
        Me._rbToeStop.Location = New System.Drawing.Point(150, 390)
        Me._rbToeStop.Name = "_rbToeStop"
        Me._rbToeStop.TabIndex = 11
        Me._rbToeStop.TabStop = True
        Me._rbToeStop.Text = "1 得到首个交地点后即停止放坡（轮廓只留第 1 段）"
        Me._rbToeStop.UseVisualStyleBackColor = True
        '
        '_rbToeCont
        '
        Me._rbToeCont.AutoSize = True
        Me._rbToeCont.Location = New System.Drawing.Point(150, 418)
        Me._rbToeCont.Name = "_rbToeCont"
        Me._rbToeCont.TabIndex = 12
        Me._rbToeCont.Text = "2 得到首个交地点后继续放坡"
        Me._rbToeCont.UseVisualStyleBackColor = True
        '
        '_lblNote
        '
        Me._lblNote.Anchor = CType(((System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Left) _
            Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me._lblNote.ForeColor = System.Drawing.Color.DimGray
        Me._lblNote.Location = New System.Drawing.Point(12, 452)
        Me._lblNote.Name = "_lblNote"
        Me._lblNote.Size = New System.Drawing.Size(696, 96)
        Me._lblNote.TabIndex = 10
        '
        'btnOk
        '
        Me.btnOk.Anchor = CType((System.Windows.Forms.AnchorStyles.Bottom Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me.btnOk.Location = New System.Drawing.Point(500, 566)
        Me.btnOk.Name = "btnOk"
        Me.btnOk.Size = New System.Drawing.Size(100, 32)
        Me.btnOk.TabIndex = 11
        Me.btnOk.Text = "确定"
        Me.btnOk.UseVisualStyleBackColor = True
        '
        'btnCancel
        '
        Me.btnCancel.Anchor = CType((System.Windows.Forms.AnchorStyles.Bottom Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me.btnCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel
        Me.btnCancel.Location = New System.Drawing.Point(612, 566)
        Me.btnCancel.Name = "btnCancel"
        Me.btnCancel.Size = New System.Drawing.Size(100, 32)
        Me.btnCancel.TabIndex = 12
        Me.btnCancel.Text = "取消"
        Me.btnCancel.UseVisualStyleBackColor = True
        '
        'Form_SlopeParams
        '
        Me.AcceptButton = Me.btnOk
        Me.AutoScaleDimensions = New System.Drawing.SizeF(96.0!, 96.0!)
        Me.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi
        Me.CancelButton = Me.btnCancel
        Me.ClientSize = New System.Drawing.Size(720, 618)
        Me.Controls.Add(Me.gCut)
        Me.Controls.Add(Me.gFill)
        Me.Controls.Add(Me._chkCut)
        Me.Controls.Add(Me._chkFill)
        Me.Controls.Add(Me.lblConvex)
        Me.Controls.Add(Me._rbConvexArc)
        Me.Controls.Add(Me._rbConvexMiter)
        Me.Controls.Add(Me.lblToeMode)
        Me.Controls.Add(Me._rbToeStop)
        Me.Controls.Add(Me._rbToeCont)
        Me.Controls.Add(Me._lblNote)
        Me.Controls.Add(Me.btnOk)
        Me.Controls.Add(Me.btnCancel)
        Me.Font = New System.Drawing.Font("Microsoft YaHei", 9.0!)
        Me.FormBorderStyle = System.Windows.Forms.FormBorderStyle.Sizable
        Me.MaximizeBox = True
        Me.MinimumSize = New System.Drawing.Size(736, 657)
        Me.MinimizeBox = False
        Me.Name = "Form_SlopeParams"
        Me.ShowInTaskbar = False
        Me.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen
        Me.Text = "放坡参数设置"
        Me.gCut.ResumeLayout(False)
        CType(Me._gridCut, System.ComponentModel.ISupportInitialize).EndInit()
        Me.gFill.ResumeLayout(False)
        CType(Me._gridFill, System.ComponentModel.ISupportInitialize).EndInit()
        Me.ResumeLayout(False)
        Me.PerformLayout()

    End Sub

    Friend WithEvents gCut As System.Windows.Forms.GroupBox
    Friend WithEvents _gridCut As System.Windows.Forms.DataGridView
    Friend WithEvents colCutNo As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colCutM As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colCutH As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colCutBermeW As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents btnAddCut As System.Windows.Forms.Button
    Friend WithEvents btnDeleteCut As System.Windows.Forms.Button
    Friend WithEvents gFill As System.Windows.Forms.GroupBox
    Friend WithEvents _gridFill As System.Windows.Forms.DataGridView
    Friend WithEvents colFillNo As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colFillM As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colFillH As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colFillBermeW As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents btnAddFill As System.Windows.Forms.Button
    Friend WithEvents btnDeleteFill As System.Windows.Forms.Button
    Friend WithEvents lblTailCut As System.Windows.Forms.Label
    Friend WithEvents _rbCutFlate As System.Windows.Forms.RadioButton
    Friend WithEvents _rbCutVert As System.Windows.Forms.RadioButton
    Friend WithEvents lblTailFill As System.Windows.Forms.Label
    Friend WithEvents _rbFillFlate As System.Windows.Forms.RadioButton
    Friend WithEvents _rbFillVert As System.Windows.Forms.RadioButton
    Friend WithEvents _chkCut As System.Windows.Forms.CheckBox
    Friend WithEvents _chkFill As System.Windows.Forms.CheckBox
    Friend WithEvents lblConvex As System.Windows.Forms.Label
    Friend WithEvents _rbConvexArc As System.Windows.Forms.RadioButton
    Friend WithEvents _rbConvexMiter As System.Windows.Forms.RadioButton
    Friend WithEvents lblToeMode As System.Windows.Forms.Label
    Friend WithEvents _rbToeStop As System.Windows.Forms.RadioButton
    Friend WithEvents _rbToeCont As System.Windows.Forms.RadioButton
    Friend WithEvents _lblNote As System.Windows.Forms.Label
    Friend WithEvents btnOk As System.Windows.Forms.Button
    Friend WithEvents btnCancel As System.Windows.Forms.Button
End Class
