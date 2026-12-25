<Global.Microsoft.VisualBasic.CompilerServices.DesignerGenerated()>
Partial Class Form_DesignLineProps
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
        Me.lblName = New System.Windows.Forms.Label()
        Me._txtName = New System.Windows.Forms.TextBox()
        Me._lblNodesTip = New System.Windows.Forms.Label()
        Me._gridNodes = New System.Windows.Forms.DataGridView()
        Me.colNodeNo = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colNodeX = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colNodeY = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.colNodeZ = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.btnOk = New System.Windows.Forms.Button()
        Me.btnCancel = New System.Windows.Forms.Button()
        CType(Me._gridNodes, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.SuspendLayout()
        '
        'lblInfo
        '
        Me.lblInfo.Location = New System.Drawing.Point(16, 12)
        Me.lblInfo.Name = "lblInfo"
        Me.lblInfo.Size = New System.Drawing.Size(588, 22)
        Me.lblInfo.TabIndex = 0
        Me.lblInfo.Text = "对象类型：设计纵线"
        Me.lblInfo.TextAlign = System.Drawing.ContentAlignment.MiddleLeft
        '
        'lblName
        '
        Me.lblName.Location = New System.Drawing.Point(16, 44)
        Me.lblName.Name = "lblName"
        Me.lblName.Size = New System.Drawing.Size(80, 26)
        Me.lblName.TabIndex = 1
        Me.lblName.Text = "名称："
        Me.lblName.TextAlign = System.Drawing.ContentAlignment.MiddleLeft
        '
        '_txtName
        '
        Me._txtName.Location = New System.Drawing.Point(100, 41)
        Me._txtName.MaxLength = 100
        Me._txtName.Name = "_txtName"
        Me._txtName.Size = New System.Drawing.Size(504, 26)
        Me._txtName.TabIndex = 2
        '
        '_lblNodesTip
        '
        Me._lblNodesTip.AutoSize = True
        Me._lblNodesTip.Location = New System.Drawing.Point(16, 82)
        Me._lblNodesTip.Name = "_lblNodesTip"
        Me._lblNodesTip.Size = New System.Drawing.Size(380, 17)
        Me._lblNodesTip.TabIndex = 3
        Me._lblNodesTip.Text = "可直接修改「设计高程 Z」列；X、Y 为多段线节点平面坐标（只读）。"
        '
        '_gridNodes
        '
        Me._gridNodes.AllowUserToAddRows = False
        Me._gridNodes.AllowUserToDeleteRows = False
        Me._gridNodes.AllowUserToResizeRows = False
        Me._gridNodes.Anchor = CType((((System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Bottom) Or System.Windows.Forms.AnchorStyles.Left) Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me._gridNodes.AutoSizeColumnsMode = System.Windows.Forms.DataGridViewAutoSizeColumnsMode.Fill
        Me._gridNodes.BackgroundColor = System.Drawing.Color.White
        Me._gridNodes.ColumnHeadersHeight = 28
        Me._gridNodes.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing
        Me._gridNodes.Columns.AddRange(New System.Windows.Forms.DataGridViewColumn() {Me.colNodeNo, Me.colNodeX, Me.colNodeY, Me.colNodeZ})
        Me._gridNodes.Location = New System.Drawing.Point(16, 108)
        Me._gridNodes.MultiSelect = False
        Me._gridNodes.Name = "_gridNodes"
        Me._gridNodes.RowHeadersVisible = False
        Me._gridNodes.RowTemplate.Height = 26
        Me._gridNodes.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.FullRowSelect
        Me._gridNodes.Size = New System.Drawing.Size(588, 372)
        Me._gridNodes.TabIndex = 4
        '
        'colNodeNo
        '
        Me.colNodeNo.FillWeight = 12.0!
        Me.colNodeNo.HeaderText = "节点"
        Me.colNodeNo.MinimumWidth = 8
        Me.colNodeNo.Name = "colNodeNo"
        Me.colNodeNo.ReadOnly = True
        Me.colNodeNo.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colNodeX
        '
        Me.colNodeX.FillWeight = 30.0!
        Me.colNodeX.HeaderText = "X"
        Me.colNodeX.MinimumWidth = 8
        Me.colNodeX.Name = "colNodeX"
        Me.colNodeX.ReadOnly = True
        Me.colNodeX.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colNodeY
        '
        Me.colNodeY.FillWeight = 30.0!
        Me.colNodeY.HeaderText = "Y"
        Me.colNodeY.MinimumWidth = 8
        Me.colNodeY.Name = "colNodeY"
        Me.colNodeY.ReadOnly = True
        Me.colNodeY.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'colNodeZ
        '
        Me.colNodeZ.FillWeight = 28.0!
        Me.colNodeZ.HeaderText = "设计高程 Z"
        Me.colNodeZ.MinimumWidth = 8
        Me.colNodeZ.Name = "colNodeZ"
        Me.colNodeZ.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'btnOk
        '
        Me.btnOk.Location = New System.Drawing.Point(394, 500)
        Me.btnOk.Name = "btnOk"
        Me.btnOk.Size = New System.Drawing.Size(100, 36)
        Me.btnOk.TabIndex = 5
        Me.btnOk.Text = "确定"
        Me.btnOk.UseVisualStyleBackColor = True
        '
        'btnCancel
        '
        Me.btnCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel
        Me.btnCancel.Location = New System.Drawing.Point(504, 500)
        Me.btnCancel.Name = "btnCancel"
        Me.btnCancel.Size = New System.Drawing.Size(100, 36)
        Me.btnCancel.TabIndex = 6
        Me.btnCancel.Text = "取消"
        Me.btnCancel.UseVisualStyleBackColor = True
        '
        'Form_DesignLineProps
        '
        Me.AcceptButton = Me.btnOk
        Me.AutoScaleMode = System.Windows.Forms.AutoScaleMode.None
        Me.CancelButton = Me.btnCancel
        Me.ClientSize = New System.Drawing.Size(620, 552)
        Me.Controls.Add(Me.lblInfo)
        Me.Controls.Add(Me.lblName)
        Me.Controls.Add(Me._txtName)
        Me.Controls.Add(Me._lblNodesTip)
        Me.Controls.Add(Me._gridNodes)
        Me.Controls.Add(Me.btnOk)
        Me.Controls.Add(Me.btnCancel)
        Me.Font = New System.Drawing.Font("微软雅黑", 9.0!)
        Me.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle
        Me.MaximizeBox = False
        Me.MinimizeBox = False
        Me.Name = "Form_DesignLineProps"
        Me.ShowInTaskbar = False
        Me.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen
        Me.Text = "设计纵线属性"
        Me.TopMost = True
        CType(Me._gridNodes, System.ComponentModel.ISupportInitialize).EndInit()
        Me.ResumeLayout(False)
        Me.PerformLayout()

    End Sub

    Friend WithEvents lblInfo As System.Windows.Forms.Label
    Friend WithEvents lblName As System.Windows.Forms.Label
    Friend WithEvents _txtName As System.Windows.Forms.TextBox
    Friend WithEvents _lblNodesTip As System.Windows.Forms.Label
    Friend WithEvents _gridNodes As System.Windows.Forms.DataGridView
    Friend WithEvents colNodeNo As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colNodeX As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colNodeY As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents colNodeZ As System.Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents btnOk As System.Windows.Forms.Button
    Friend WithEvents btnCancel As System.Windows.Forms.Button
End Class