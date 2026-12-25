<Global.Microsoft.VisualBasic.CompilerServices.DesignerGenerated()>
Partial Class Form_CoordLabel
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
        Me.lblHeight = New System.Windows.Forms.Label()
        Me._nudHeight = New System.Windows.Forms.NumericUpDown()
        Me.lblPrec = New System.Windows.Forms.Label()
        Me._cbPrecision = New System.Windows.Forms.ComboBox()
        Me._chkSwap = New System.Windows.Forms.CheckBox()
        Me._chkMask = New System.Windows.Forms.CheckBox()
        Me.btnOk = New System.Windows.Forms.Button()
        Me.btnCancel = New System.Windows.Forms.Button()
        CType(Me._nudHeight, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.SuspendLayout()
        '
        'lblHeight
        '
        Me.lblHeight.AutoSize = False
        Me.lblHeight.Location = New System.Drawing.Point(24, 29)
        Me.lblHeight.Name = "lblHeight"
        Me.lblHeight.Size = New System.Drawing.Size(160, 26)
        Me.lblHeight.TabIndex = 0
        Me.lblHeight.Text = "文字高度（m）："
        Me.lblHeight.TextAlign = System.Drawing.ContentAlignment.MiddleLeft
        '
        '_nudHeight
        '
        Me._nudHeight.DecimalPlaces = 3
        Me._nudHeight.Increment = 0.5D
        Me._nudHeight.Location = New System.Drawing.Point(200, 26)
        Me._nudHeight.Maximum = 100D
        Me._nudHeight.Minimum = 0.1D
        Me._nudHeight.Name = "_nudHeight"
        Me._nudHeight.Size = New System.Drawing.Size(170, 26)
        Me._nudHeight.TabIndex = 1
        Me._nudHeight.ThousandsSeparator = False
        Me._nudHeight.Value = 3.5D
        '
        'lblPrec
        '
        Me.lblPrec.AutoSize = False
        Me.lblPrec.Location = New System.Drawing.Point(24, 71)
        Me.lblPrec.Name = "lblPrec"
        Me.lblPrec.Size = New System.Drawing.Size(160, 26)
        Me.lblPrec.TabIndex = 2
        Me.lblPrec.Text = "坐标精度："
        Me.lblPrec.TextAlign = System.Drawing.ContentAlignment.MiddleLeft
        '
        '_cbPrecision
        '
        Me._cbPrecision.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList
        Me._cbPrecision.FormattingEnabled = True
        Me._cbPrecision.Items.AddRange(New Object() {"0", "0.0", "0.00", "0.000", "0.0000", "0.00000", "0.000000"})
        Me._cbPrecision.Location = New System.Drawing.Point(200, 68)
        Me._cbPrecision.Name = "_cbPrecision"
        Me._cbPrecision.Size = New System.Drawing.Size(170, 26)
        Me._cbPrecision.TabIndex = 3
        Me._cbPrecision.SelectedIndex = 3
        '
        '_chkSwap
        '
        Me._chkSwap.AutoSize = True
        Me._chkSwap.Location = New System.Drawing.Point(24, 114)
        Me._chkSwap.Name = "_chkSwap"
        Me._chkSwap.Size = New System.Drawing.Size(110, 21)
        Me._chkSwap.TabIndex = 4
        Me._chkSwap.Text = "横纵坐标值互换"
        Me._chkSwap.UseVisualStyleBackColor = True
        '
        '_chkMask
        '
        Me._chkMask.AutoSize = True
        Me._chkMask.Location = New System.Drawing.Point(24, 152)
        Me._chkMask.Name = "_chkMask"
        Me._chkMask.Size = New System.Drawing.Size(84, 21)
        Me._chkMask.TabIndex = 5
        Me._chkMask.Text = "文字遮罩"
        Me._chkMask.UseVisualStyleBackColor = True
        '
        'btnOk
        '
        Me.btnOk.Location = New System.Drawing.Point(220, 200)
        Me.btnOk.Name = "btnOk"
        Me.btnOk.Size = New System.Drawing.Size(100, 36)
        Me.btnOk.TabIndex = 6
        Me.btnOk.Text = "确定"
        Me.btnOk.UseVisualStyleBackColor = True
        '
        'btnCancel
        '
        Me.btnCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel
        Me.btnCancel.Location = New System.Drawing.Point(330, 200)
        Me.btnCancel.Name = "btnCancel"
        Me.btnCancel.Size = New System.Drawing.Size(100, 36)
        Me.btnCancel.TabIndex = 7
        Me.btnCancel.Text = "取消"
        Me.btnCancel.UseVisualStyleBackColor = True
        '
        'Form_CoordLabel
        '
        Me.AcceptButton = Me.btnOk
        Me.AutoScaleMode = System.Windows.Forms.AutoScaleMode.None
        Me.CancelButton = Me.btnCancel
        Me.ClientSize = New System.Drawing.Size(450, 252)
        Me.Controls.Add(Me.lblHeight)
        Me.Controls.Add(Me._nudHeight)
        Me.Controls.Add(Me.lblPrec)
        Me.Controls.Add(Me._cbPrecision)
        Me.Controls.Add(Me._chkSwap)
        Me.Controls.Add(Me._chkMask)
        Me.Controls.Add(Me.btnOk)
        Me.Controls.Add(Me.btnCancel)
        Me.Font = New System.Drawing.Font("微软雅黑", 9.0!)
        Me.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle
        Me.MaximizeBox = False
        Me.MinimizeBox = False
        Me.Name = "Form_CoordLabel"
        Me.ShowInTaskbar = False
        Me.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen
        Me.Text = "坐标标注 - 设置"
        Me.TopMost = True
        CType(Me._nudHeight, System.ComponentModel.ISupportInitialize).EndInit()
        Me.ResumeLayout(False)
        Me.PerformLayout()

    End Sub

    Friend WithEvents lblHeight As System.Windows.Forms.Label
    Friend WithEvents _nudHeight As System.Windows.Forms.NumericUpDown
    Friend WithEvents lblPrec As System.Windows.Forms.Label
    Friend WithEvents _cbPrecision As System.Windows.Forms.ComboBox
    Friend WithEvents _chkSwap As System.Windows.Forms.CheckBox
    Friend WithEvents _chkMask As System.Windows.Forms.CheckBox
    Friend WithEvents btnOk As System.Windows.Forms.Button
    Friend WithEvents btnCancel As System.Windows.Forms.Button
End Class
