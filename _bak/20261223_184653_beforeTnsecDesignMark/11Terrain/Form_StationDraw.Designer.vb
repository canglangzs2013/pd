<Global.Microsoft.VisualBasic.CompilerServices.DesignerGenerated()>
Partial Class Form_StationDraw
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
        Me.lblInfo = New System.Windows.Forms.Label()
        Me._grid = New System.Windows.Forms.DataGridView()
        Me.colNo = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colStation = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colType = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.btnAddTurn = New System.Windows.Forms.Button()
        Me.lblSpacing = New System.Windows.Forms.Label()
        Me._nudSpacing = New System.Windows.Forms.NumericUpDown()
        Me.btnEqual = New System.Windows.Forms.Button()
        Me.btnDelete = New System.Windows.Forms.Button()
        Me.grpSetting = New System.Windows.Forms.GroupBox()
        Me.lblSide = New System.Windows.Forms.Label()
        Me._rbLeft = New System.Windows.Forms.RadioButton()
        Me._rbRight = New System.Windows.Forms.RadioButton()
        Me.lblTickLen = New System.Windows.Forms.Label()
        Me._nudTickLen = New System.Windows.Forms.NumericUpDown()
        Me.btnDraw = New System.Windows.Forms.Button()
        Me.btnCancel = New System.Windows.Forms.Button()
        CType(Me._grid, System.ComponentModel.ISupportInitialize).BeginInit()
        CType(Me._nudSpacing, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.grpSetting.SuspendLayout()
        CType(Me._nudTickLen, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.SuspendLayout()
        '
        'lblInfo
        '
        Me.lblInfo.AutoSize = True
        Me.lblInfo.Location = New System.Drawing.Point(16, 12)
        Me.lblInfo.Name = "lblInfo"
        Me.lblInfo.Size = New System.Drawing.Size(300, 17)
        Me.lblInfo.TabIndex = 0
        Me.lblInfo.Text = "已选多段线总长：0 m（表格中桩号为纯数字，单位 m）"
        '
        '_grid
        '
        Me._grid.AllowUserToAddRows = False
        Me._grid.AllowUserToDeleteRows = False
        Me._grid.AllowUserToResizeRows = False
        Me._grid.AutoSizeColumnsMode = System.Windows.Forms.DataGridViewAutoSizeColumnsMode.Fill
        Me._grid.BackgroundColor = System.Drawing.Color.White
        Me._grid.ColumnHeadersHeight = 28
        Me._grid.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing
        Me._grid.Columns.AddRange(New System.Windows.Forms.DataGridViewColumn() {Me.colNo, Me.colStation, Me.colType})
        Me._grid.Location = New System.Drawing.Point(16, 40)
        Me._grid.MultiSelect = False
        Me._grid.Name = "_grid"
        Me._grid.RowHeadersVisible = False
        Me._grid.RowTemplate.Height = 26
        Me._grid.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.FullRowSelect
        Me._grid.Size = New System.Drawing.Size(364, 310)
        Me._grid.TabIndex = 1
        '
        'colNo
        '
        Me.colNo.FillWeight = 22.0!
        Me.colNo.HeaderText = "序号"
        Me.colNo.MinimumWidth = 8
        Me.colNo.Name = "colNo"
        Me.colNo.ReadOnly = True
        Me.colNo.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colStation
        '
        Me.colStation.FillWeight = 46.0!
        Me.colStation.HeaderText = "桩号（m）"
        Me.colStation.MinimumWidth = 8
        Me.colStation.Name = "colStation"
        Me.colStation.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colType
        '
        Me.colType.FillWeight = 32.0!
        Me.colType.HeaderText = "类型"
        Me.colType.MinimumWidth = 8
        Me.colType.Name = "colType"
        Me.colType.ReadOnly = True
        Me.colType.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'btnAddTurn
        '
        Me.btnAddTurn.Location = New System.Drawing.Point(394, 40)
        Me.btnAddTurn.Name = "btnAddTurn"
        Me.btnAddTurn.Size = New System.Drawing.Size(170, 36)
        Me.btnAddTurn.TabIndex = 2
        Me.btnAddTurn.Text = "添加平面转折点"
        Me.btnAddTurn.UseVisualStyleBackColor = True
        '
        'lblSpacing
        '
        Me.lblSpacing.AutoSize = True
        Me.lblSpacing.Location = New System.Drawing.Point(394, 92)
        Me.lblSpacing.Name = "lblSpacing"
        Me.lblSpacing.Size = New System.Drawing.Size(82, 17)
        Me.lblSpacing.TabIndex = 3
        Me.lblSpacing.Text = "等间距（m）："
        '
        '_nudSpacing
        '
        Me._nudSpacing.DecimalPlaces = 3
        Me._nudSpacing.Increment = New Decimal(New Integer() {1, 0, 0, 0})
        Me._nudSpacing.Location = New System.Drawing.Point(394, 116)
        Me._nudSpacing.Maximum = New Decimal(New Integer() {100000, 0, 0, 0})
        Me._nudSpacing.Minimum = New Decimal(New Integer() {1, 0, 0, 65536})
        Me._nudSpacing.Name = "_nudSpacing"
        Me._nudSpacing.Size = New System.Drawing.Size(170, 26)
        Me._nudSpacing.TabIndex = 4
        Me._nudSpacing.ThousandsSeparator = False
        Me._nudSpacing.Value = New Decimal(New Integer() {20, 0, 0, 0})
        '
        'btnEqual
        '
        Me.btnEqual.Location = New System.Drawing.Point(394, 156)
        Me.btnEqual.Name = "btnEqual"
        Me.btnEqual.Size = New System.Drawing.Size(170, 36)
        Me.btnEqual.TabIndex = 5
        Me.btnEqual.Text = "等间距布置"
        Me.btnEqual.UseVisualStyleBackColor = True
        '
        'btnDelete
        '
        Me.btnDelete.Location = New System.Drawing.Point(394, 204)
        Me.btnDelete.Name = "btnDelete"
        Me.btnDelete.Size = New System.Drawing.Size(170, 36)
        Me.btnDelete.TabIndex = 6
        Me.btnDelete.Text = "删除选中行"
        Me.btnDelete.UseVisualStyleBackColor = True
        '
        'grpSetting
        '
        Me.grpSetting.Controls.Add(Me.lblSide)
        Me.grpSetting.Controls.Add(Me._rbLeft)
        Me.grpSetting.Controls.Add(Me._rbRight)
        Me.grpSetting.Controls.Add(Me.lblTickLen)
        Me.grpSetting.Controls.Add(Me._nudTickLen)
        Me.grpSetting.Location = New System.Drawing.Point(16, 362)
        Me.grpSetting.Name = "grpSetting"
        Me.grpSetting.Size = New System.Drawing.Size(548, 86)
        Me.grpSetting.TabIndex = 7
        Me.grpSetting.TabStop = False
        Me.grpSetting.Text = "桩号标注设置"
        '
        'lblSide
        '
        Me.lblSide.AutoSize = True
        Me.lblSide.Location = New System.Drawing.Point(18, 35)
        Me.lblSide.Name = "lblSide"
        Me.lblSide.Size = New System.Drawing.Size(68, 17)
        Me.lblSide.TabIndex = 0
        Me.lblSide.Text = "桩号位置："
        '
        '_rbLeft
        '
        Me._rbLeft.AutoSize = True
        Me._rbLeft.Location = New System.Drawing.Point(96, 33)
        Me._rbLeft.Name = "_rbLeft"
        Me._rbLeft.Size = New System.Drawing.Size(50, 21)
        Me._rbLeft.TabIndex = 1
        Me._rbLeft.Text = "左侧"
        Me._rbLeft.UseVisualStyleBackColor = True
        '
        '_rbRight
        '
        Me._rbRight.AutoSize = True
        Me._rbRight.Checked = True
        Me._rbRight.Location = New System.Drawing.Point(176, 33)
        Me._rbRight.Name = "_rbRight"
        Me._rbRight.Size = New System.Drawing.Size(50, 21)
        Me._rbRight.TabIndex = 2
        Me._rbRight.TabStop = True
        Me._rbRight.Text = "右侧"
        Me._rbRight.UseVisualStyleBackColor = True
        '
        'lblTickLen
        '
        Me.lblTickLen.AutoSize = True
        Me.lblTickLen.Location = New System.Drawing.Point(280, 35)
        Me.lblTickLen.Name = "lblTickLen"
        Me.lblTickLen.Size = New System.Drawing.Size(113, 17)
        Me.lblTickLen.TabIndex = 3
        Me.lblTickLen.Text = "桩号线长度（m）："
        '
        '_nudTickLen
        '
        Me._nudTickLen.DecimalPlaces = 3
        Me._nudTickLen.Increment = New Decimal(New Integer() {5, 0, 0, 65536})
        Me._nudTickLen.Location = New System.Drawing.Point(418, 31)
        Me._nudTickLen.Maximum = New Decimal(New Integer() {1000, 0, 0, 0})
        Me._nudTickLen.Minimum = New Decimal(New Integer() {1, 0, 0, 65536})
        Me._nudTickLen.Name = "_nudTickLen"
        Me._nudTickLen.Size = New System.Drawing.Size(110, 26)
        Me._nudTickLen.TabIndex = 4
        Me._nudTickLen.ThousandsSeparator = False
        Me._nudTickLen.Value = New Decimal(New Integer() {3, 0, 0, 0})
        '
        'btnDraw
        '
        Me.btnDraw.Location = New System.Drawing.Point(352, 462)
        Me.btnDraw.Name = "btnDraw"
        Me.btnDraw.Size = New System.Drawing.Size(100, 36)
        Me.btnDraw.TabIndex = 8
        Me.btnDraw.Text = "绘制"
        Me.btnDraw.UseVisualStyleBackColor = True
        '
        'btnCancel
        '
        Me.btnCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel
        Me.btnCancel.Location = New System.Drawing.Point(462, 462)
        Me.btnCancel.Name = "btnCancel"
        Me.btnCancel.Size = New System.Drawing.Size(100, 36)
        Me.btnCancel.TabIndex = 9
        Me.btnCancel.Text = "取消"
        Me.btnCancel.UseVisualStyleBackColor = True
        '
        'Form_StationDraw
        '
        Me.AutoScaleMode = System.Windows.Forms.AutoScaleMode.None
        Me.CancelButton = Me.btnCancel
        Me.ClientSize = New System.Drawing.Size(580, 512)
        Me.Controls.Add(Me.lblInfo)
        Me.Controls.Add(Me._grid)
        Me.Controls.Add(Me.btnAddTurn)
        Me.Controls.Add(Me.lblSpacing)
        Me.Controls.Add(Me._nudSpacing)
        Me.Controls.Add(Me.btnEqual)
        Me.Controls.Add(Me.btnDelete)
        Me.Controls.Add(Me.grpSetting)
        Me.Controls.Add(Me.btnDraw)
        Me.Controls.Add(Me.btnCancel)
        Me.Font = New System.Drawing.Font("微软雅黑", 9.0!)
        Me.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle
        Me.MaximizeBox = False
        Me.MinimizeBox = False
        Me.Name = "Form_StationDraw"
        Me.ShowInTaskbar = False
        Me.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen
        Me.Text = "绘制桩号设置"
        Me.TopMost = True
        CType(Me._grid, System.ComponentModel.ISupportInitialize).EndInit()
        CType(Me._nudSpacing, System.ComponentModel.ISupportInitialize).EndInit()
        Me.grpSetting.ResumeLayout(False)
        Me.grpSetting.PerformLayout()
        CType(Me._nudTickLen, System.ComponentModel.ISupportInitialize).EndInit()
        Me.ResumeLayout(False)
        Me.PerformLayout()

    End Sub

    Friend WithEvents lblInfo As System.Windows.Forms.Label
    Friend WithEvents _grid As System.Windows.Forms.DataGridView
    Friend WithEvents colNo As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colStation As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colType As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents btnAddTurn As System.Windows.Forms.Button
    Friend WithEvents lblSpacing As System.Windows.Forms.Label
    Friend WithEvents _nudSpacing As System.Windows.Forms.NumericUpDown
    Friend WithEvents btnEqual As System.Windows.Forms.Button
    Friend WithEvents btnDelete As System.Windows.Forms.Button
    Friend WithEvents grpSetting As System.Windows.Forms.GroupBox
    Friend WithEvents lblSide As System.Windows.Forms.Label
    Friend WithEvents _rbLeft As System.Windows.Forms.RadioButton
    Friend WithEvents _rbRight As System.Windows.Forms.RadioButton
    Friend WithEvents lblTickLen As System.Windows.Forms.Label
    Friend WithEvents _nudTickLen As System.Windows.Forms.NumericUpDown
    Friend WithEvents btnDraw As System.Windows.Forms.Button
    Friend WithEvents btnCancel As System.Windows.Forms.Button
End Class