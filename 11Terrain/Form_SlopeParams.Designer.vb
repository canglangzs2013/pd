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
        Me.cutNo = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.cutM = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.cutH = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.cutBermeW = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.btnAddCut = New System.Windows.Forms.Button()
        Me.btnDeleteCut = New System.Windows.Forms.Button()
        Me.lblTailCut = New System.Windows.Forms.Label()
        Me._rbCutFlate = New System.Windows.Forms.RadioButton()
        Me._rbCutVert = New System.Windows.Forms.RadioButton()
        Me.pnlCutSide = New System.Windows.Forms.Panel()
        Me.lblCutSide = New System.Windows.Forms.Label()
        Me._rbCutSideLeft = New System.Windows.Forms.RadioButton()
        Me._rbCutSideRight = New System.Windows.Forms.RadioButton()
        Me._chkCutStart = New System.Windows.Forms.CheckBox()
        Me.gFill = New System.Windows.Forms.GroupBox()
        Me._gridFill = New System.Windows.Forms.DataGridView()
        Me.fillNo = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.fillM = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.fillH = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.fillBermeW = New System.Windows.Forms.DataGridViewTextBoxColumn()
        Me.btnAddFill = New System.Windows.Forms.Button()
        Me.btnDeleteFill = New System.Windows.Forms.Button()
        Me.lblTailFill = New System.Windows.Forms.Label()
        Me._rbFillFlate = New System.Windows.Forms.RadioButton()
        Me._rbFillVert = New System.Windows.Forms.RadioButton()
        Me.pnlFillSide = New System.Windows.Forms.Panel()
        Me.lblFillSide = New System.Windows.Forms.Label()
        Me._rbFillSideLeft = New System.Windows.Forms.RadioButton()
        Me._rbFillSideRight = New System.Windows.Forms.RadioButton()
        Me._chkFillStart = New System.Windows.Forms.CheckBox()
        Me._chkCut = New System.Windows.Forms.CheckBox()
        Me._chkFill = New System.Windows.Forms.CheckBox()
        Me.lblConvex = New System.Windows.Forms.Label()
        Me._rbConvexArc = New System.Windows.Forms.RadioButton()
        Me._rbConvexMiter = New System.Windows.Forms.RadioButton()
        Me._lblNote = New System.Windows.Forms.Label()
        Me.btnOk = New System.Windows.Forms.Button()
        Me.btnCancel = New System.Windows.Forms.Button()
        Me.Label1 = New System.Windows.Forms.Label()
        Me.picRound = New System.Windows.Forms.PictureBox()
        Me.picMiter = New System.Windows.Forms.PictureBox()
        Me.pnlConvex = New System.Windows.Forms.Panel()
        Me._rbFillConvexMiter = New System.Windows.Forms.RadioButton()
        Me._rbFillConvexArc = New System.Windows.Forms.RadioButton()
        Me.lblFillConvex = New System.Windows.Forms.Label()
        Me.pnlFillConvex = New System.Windows.Forms.Panel()
        Me.gCut.SuspendLayout()
        CType(Me._gridCut, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.pnlCutSide.SuspendLayout()
        Me.gFill.SuspendLayout()
        CType(Me._gridFill, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.pnlFillSide.SuspendLayout()
        CType(Me.picRound, System.ComponentModel.ISupportInitialize).BeginInit()
        CType(Me.picMiter, System.ComponentModel.ISupportInitialize).BeginInit()
        Me.pnlConvex.SuspendLayout()
        Me.pnlFillConvex.SuspendLayout()
        Me.SuspendLayout()
        '
        'gCut
        '
        Me.gCut.Controls.Add(Me._gridCut)
        Me.gCut.Controls.Add(Me.btnAddCut)
        Me.gCut.Controls.Add(Me.btnDeleteCut)
        Me.gCut.Controls.Add(Me.lblTailCut)
        Me.gCut.Controls.Add(Me._rbCutFlate)
        Me.gCut.Controls.Add(Me._rbCutVert)
        Me.gCut.Controls.Add(Me.pnlCutSide)
        Me.gCut.Location = New System.Drawing.Point(18, 15)
        Me.gCut.Margin = New System.Windows.Forms.Padding(4)
        Me.gCut.Name = "gCut"
        Me.gCut.Padding = New System.Windows.Forms.Padding(4)
        Me.gCut.Size = New System.Drawing.Size(516, 477)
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
        Me._gridCut.ColumnHeadersHeight = 26
        Me._gridCut.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing
        Me._gridCut.Columns.AddRange(New System.Windows.Forms.DataGridViewColumn() {Me.cutNo, Me.cutM, Me.cutH, Me.cutBermeW})
        Me._gridCut.Location = New System.Drawing.Point(15, 36)
        Me._gridCut.Margin = New System.Windows.Forms.Padding(4)
        Me._gridCut.MultiSelect = False
        Me._gridCut.Name = "_gridCut"
        Me._gridCut.RowHeadersVisible = False
        Me._gridCut.RowHeadersWidth = 62
        Me._gridCut.RowTemplate.Height = 24
        Me._gridCut.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.CellSelect
        Me._gridCut.Size = New System.Drawing.Size(486, 250)
        Me._gridCut.TabIndex = 0
        '
        'cutNo
        '
        Me.cutNo.FillWeight = 30.0!
        Me.cutNo.HeaderText = "级数"
        Me.cutNo.MinimumWidth = 8
        Me.cutNo.Name = "cutNo"
        Me.cutNo.ReadOnly = True
        Me.cutNo.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'cutM
        '
        Me.cutM.FillWeight = 58.0!
        Me.cutM.HeaderText = "坡度 1:m"
        Me.cutM.MinimumWidth = 8
        Me.cutM.Name = "cutM"
        Me.cutM.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'cutH
        '
        Me.cutH.FillWeight = 58.0!
        Me.cutH.HeaderText = "坡高（m）"
        Me.cutH.MinimumWidth = 8
        Me.cutH.Name = "cutH"
        Me.cutH.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'cutBermeW
        '
        Me.cutBermeW.FillWeight = 66.0!
        Me.cutBermeW.HeaderText = "马道宽（m）"
        Me.cutBermeW.MinimumWidth = 8
        Me.cutBermeW.Name = "cutBermeW"
        Me.cutBermeW.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'btnAddCut
        '
        Me.btnAddCut.Location = New System.Drawing.Point(15, 294)
        Me.btnAddCut.Margin = New System.Windows.Forms.Padding(4)
        Me.btnAddCut.Name = "btnAddCut"
        Me.btnAddCut.Size = New System.Drawing.Size(144, 45)
        Me.btnAddCut.TabIndex = 1
        Me.btnAddCut.Text = "增加一级"
        Me.btnAddCut.UseVisualStyleBackColor = True
        '
        'btnDeleteCut
        '
        Me.btnDeleteCut.Location = New System.Drawing.Point(167, 294)
        Me.btnDeleteCut.Margin = New System.Windows.Forms.Padding(4)
        Me.btnDeleteCut.Name = "btnDeleteCut"
        Me.btnDeleteCut.Size = New System.Drawing.Size(144, 45)
        Me.btnDeleteCut.TabIndex = 2
        Me.btnDeleteCut.Text = "删除末级"
        Me.btnDeleteCut.UseVisualStyleBackColor = True
        '
        'lblTailCut
        '
        Me.lblTailCut.AutoSize = True
        Me.lblTailCut.Location = New System.Drawing.Point(16, 357)
        Me.lblTailCut.Margin = New System.Windows.Forms.Padding(4, 0, 4, 0)
        Me.lblTailCut.Name = "lblTailCut"
        Me.lblTailCut.Size = New System.Drawing.Size(116, 17)
        Me.lblTailCut.TabIndex = 20
        Me.lblTailCut.Text = "边坡终点控制方式："
        '
        '_rbCutFlate
        '
        Me._rbCutFlate.AutoSize = True
        Me._rbCutFlate.Checked = True
        Me._rbCutFlate.Location = New System.Drawing.Point(20, 393)
        Me._rbCutFlate.Margin = New System.Windows.Forms.Padding(4)
        Me._rbCutFlate.Name = "_rbCutFlate"
        Me._rbCutFlate.Size = New System.Drawing.Size(145, 21)
        Me._rbCutFlate.TabIndex = 21
        Me._rbCutFlate.TabStop = True
        Me._rbCutFlate.Text = "1 按末级坡率延伸交地"
        Me._rbCutFlate.UseVisualStyleBackColor = True
        '
        '_rbCutVert
        '
        Me._rbCutVert.AutoSize = True
        Me._rbCutVert.Location = New System.Drawing.Point(20, 429)
        Me._rbCutVert.Margin = New System.Windows.Forms.Padding(4)
        Me._rbCutVert.Name = "_rbCutVert"
        Me._rbCutVert.Size = New System.Drawing.Size(109, 21)
        Me._rbCutVert.TabIndex = 22
        Me._rbCutVert.Text = "2 水平延伸交地"
        Me._rbCutVert.UseVisualStyleBackColor = True
        '
        'pnlCutSide
        '
        Me.pnlCutSide.BackColor = System.Drawing.Color.Transparent
        Me.pnlCutSide.Controls.Add(Me.lblCutSide)
        Me.pnlCutSide.Controls.Add(Me._rbCutSideLeft)
        Me.pnlCutSide.Controls.Add(Me._rbCutSideRight)
        Me.pnlCutSide.Controls.Add(Me._chkCutStart)
        Me.pnlCutSide.Location = New System.Drawing.Point(292, 348)
        Me.pnlCutSide.Name = "pnlCutSide"
        Me.pnlCutSide.Size = New System.Drawing.Size(214, 104)
        Me.pnlCutSide.TabIndex = 3
        '
        'lblCutSide
        '
        Me.lblCutSide.AutoSize = True
        Me.lblCutSide.Location = New System.Drawing.Point(0, 0)
        Me.lblCutSide.Margin = New System.Windows.Forms.Padding(4, 0, 4, 0)
        Me.lblCutSide.Name = "lblCutSide"
        Me.lblCutSide.Size = New System.Drawing.Size(68, 17)
        Me.lblCutSide.TabIndex = 0
        Me.lblCutSide.Text = "放坡方向："
        '
        '_rbCutSideLeft
        '
        Me._rbCutSideLeft.AutoSize = True
        Me._rbCutSideLeft.Location = New System.Drawing.Point(5, 30)
        Me._rbCutSideLeft.Margin = New System.Windows.Forms.Padding(4)
        Me._rbCutSideLeft.Name = "_rbCutSideLeft"
        Me._rbCutSideLeft.Size = New System.Drawing.Size(38, 21)
        Me._rbCutSideLeft.TabIndex = 1
        Me._rbCutSideLeft.Text = "左"
        Me._rbCutSideLeft.UseVisualStyleBackColor = True
        '
        '_rbCutSideRight
        '
        Me._rbCutSideRight.AutoSize = True
        Me._rbCutSideRight.Checked = True
        Me._rbCutSideRight.Location = New System.Drawing.Point(85, 30)
        Me._rbCutSideRight.Margin = New System.Windows.Forms.Padding(4)
        Me._rbCutSideRight.Name = "_rbCutSideRight"
        Me._rbCutSideRight.Size = New System.Drawing.Size(38, 21)
        Me._rbCutSideRight.TabIndex = 2
        Me._rbCutSideRight.TabStop = True
        Me._rbCutSideRight.Text = "右"
        Me._rbCutSideRight.UseVisualStyleBackColor = True
        '
        '_chkCutStart
        '
        Me._chkCutStart.AutoSize = True
        Me._chkCutStart.Location = New System.Drawing.Point(5, 62)
        Me._chkCutStart.Margin = New System.Windows.Forms.Padding(4)
        Me._chkCutStart.Name = "_chkCutStart"
        Me._chkCutStart.Size = New System.Drawing.Size(123, 21)
        Me._chkCutStart.TabIndex = 3
        Me._chkCutStart.Text = "起点水平延伸交地"
        Me._chkCutStart.UseVisualStyleBackColor = True
        '
        'gFill
        '
        Me.gFill.Controls.Add(Me._gridFill)
        Me.gFill.Controls.Add(Me.btnAddFill)
        Me.gFill.Controls.Add(Me.btnDeleteFill)
        Me.gFill.Controls.Add(Me.lblTailFill)
        Me.gFill.Controls.Add(Me._rbFillFlate)
        Me.gFill.Controls.Add(Me._rbFillVert)
        Me.gFill.Controls.Add(Me.pnlFillSide)
        Me.gFill.Location = New System.Drawing.Point(546, 15)
        Me.gFill.Margin = New System.Windows.Forms.Padding(4)
        Me.gFill.Name = "gFill"
        Me.gFill.Padding = New System.Windows.Forms.Padding(4)
        Me.gFill.Size = New System.Drawing.Size(516, 477)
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
        Me._gridFill.ColumnHeadersHeight = 26
        Me._gridFill.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing
        Me._gridFill.Columns.AddRange(New System.Windows.Forms.DataGridViewColumn() {Me.fillNo, Me.fillM, Me.fillH, Me.fillBermeW})
        Me._gridFill.Location = New System.Drawing.Point(15, 36)
        Me._gridFill.Margin = New System.Windows.Forms.Padding(4)
        Me._gridFill.MultiSelect = False
        Me._gridFill.Name = "_gridFill"
        Me._gridFill.RowHeadersVisible = False
        Me._gridFill.RowHeadersWidth = 62
        Me._gridFill.RowTemplate.Height = 24
        Me._gridFill.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.CellSelect
        Me._gridFill.Size = New System.Drawing.Size(486, 250)
        Me._gridFill.TabIndex = 0
        '
        'fillNo
        '
        Me.fillNo.FillWeight = 30.0!
        Me.fillNo.HeaderText = "级数"
        Me.fillNo.MinimumWidth = 8
        Me.fillNo.Name = "fillNo"
        Me.fillNo.ReadOnly = True
        Me.fillNo.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'fillM
        '
        Me.fillM.FillWeight = 58.0!
        Me.fillM.HeaderText = "坡度 1:m"
        Me.fillM.MinimumWidth = 8
        Me.fillM.Name = "fillM"
        Me.fillM.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'fillH
        '
        Me.fillH.FillWeight = 58.0!
        Me.fillH.HeaderText = "坡高（m）"
        Me.fillH.MinimumWidth = 8
        Me.fillH.Name = "fillH"
        Me.fillH.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'fillBermeW
        '
        Me.fillBermeW.FillWeight = 66.0!
        Me.fillBermeW.HeaderText = "马道宽（m）"
        Me.fillBermeW.MinimumWidth = 8
        Me.fillBermeW.Name = "fillBermeW"
        Me.fillBermeW.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
        '
        'btnAddFill
        '
        Me.btnAddFill.Location = New System.Drawing.Point(15, 294)
        Me.btnAddFill.Margin = New System.Windows.Forms.Padding(4)
        Me.btnAddFill.Name = "btnAddFill"
        Me.btnAddFill.Size = New System.Drawing.Size(144, 45)
        Me.btnAddFill.TabIndex = 1
        Me.btnAddFill.Text = "增加一级"
        Me.btnAddFill.UseVisualStyleBackColor = True
        '
        'btnDeleteFill
        '
        Me.btnDeleteFill.Location = New System.Drawing.Point(174, 294)
        Me.btnDeleteFill.Margin = New System.Windows.Forms.Padding(4)
        Me.btnDeleteFill.Name = "btnDeleteFill"
        Me.btnDeleteFill.Size = New System.Drawing.Size(144, 45)
        Me.btnDeleteFill.TabIndex = 2
        Me.btnDeleteFill.Text = "删除末级"
        Me.btnDeleteFill.UseVisualStyleBackColor = True
        '
        'lblTailFill
        '
        Me.lblTailFill.AutoSize = True
        Me.lblTailFill.Location = New System.Drawing.Point(22, 357)
        Me.lblTailFill.Margin = New System.Windows.Forms.Padding(4, 0, 4, 0)
        Me.lblTailFill.Name = "lblTailFill"
        Me.lblTailFill.Size = New System.Drawing.Size(116, 17)
        Me.lblTailFill.TabIndex = 3
        Me.lblTailFill.Text = "边坡终点控制方式："
        '
        '_rbFillFlate
        '
        Me._rbFillFlate.AutoSize = True
        Me._rbFillFlate.Checked = True
        Me._rbFillFlate.Location = New System.Drawing.Point(26, 393)
        Me._rbFillFlate.Margin = New System.Windows.Forms.Padding(4)
        Me._rbFillFlate.Name = "_rbFillFlate"
        Me._rbFillFlate.Size = New System.Drawing.Size(145, 21)
        Me._rbFillFlate.TabIndex = 4
        Me._rbFillFlate.TabStop = True
        Me._rbFillFlate.Text = "1 按末级坡率延伸交地"
        Me._rbFillFlate.UseVisualStyleBackColor = True
        '
        '_rbFillVert
        '
        Me._rbFillVert.AutoSize = True
        Me._rbFillVert.Location = New System.Drawing.Point(26, 429)
        Me._rbFillVert.Margin = New System.Windows.Forms.Padding(4)
        Me._rbFillVert.Name = "_rbFillVert"
        Me._rbFillVert.Size = New System.Drawing.Size(109, 21)
        Me._rbFillVert.TabIndex = 5
        Me._rbFillVert.Text = "2 垂直向下交地"
        Me._rbFillVert.UseVisualStyleBackColor = True
        '
        'pnlFillSide
        '
        Me.pnlFillSide.BackColor = System.Drawing.Color.Transparent
        Me.pnlFillSide.Controls.Add(Me.lblFillSide)
        Me.pnlFillSide.Controls.Add(Me._rbFillSideLeft)
        Me.pnlFillSide.Controls.Add(Me._rbFillSideRight)
        Me.pnlFillSide.Controls.Add(Me._chkFillStart)
        Me.pnlFillSide.Location = New System.Drawing.Point(292, 348)
        Me.pnlFillSide.Name = "pnlFillSide"
        Me.pnlFillSide.Size = New System.Drawing.Size(214, 104)
        Me.pnlFillSide.TabIndex = 6
        '
        'lblFillSide
        '
        Me.lblFillSide.AutoSize = True
        Me.lblFillSide.Location = New System.Drawing.Point(0, 0)
        Me.lblFillSide.Margin = New System.Windows.Forms.Padding(4, 0, 4, 0)
        Me.lblFillSide.Name = "lblFillSide"
        Me.lblFillSide.Size = New System.Drawing.Size(68, 17)
        Me.lblFillSide.TabIndex = 0
        Me.lblFillSide.Text = "放坡方向："
        '
        '_rbFillSideLeft
        '
        Me._rbFillSideLeft.AutoSize = True
        Me._rbFillSideLeft.Location = New System.Drawing.Point(5, 30)
        Me._rbFillSideLeft.Margin = New System.Windows.Forms.Padding(4)
        Me._rbFillSideLeft.Name = "_rbFillSideLeft"
        Me._rbFillSideLeft.Size = New System.Drawing.Size(38, 21)
        Me._rbFillSideLeft.TabIndex = 1
        Me._rbFillSideLeft.Text = "左"
        Me._rbFillSideLeft.UseVisualStyleBackColor = True
        '
        '_rbFillSideRight
        '
        Me._rbFillSideRight.AutoSize = True
        Me._rbFillSideRight.Checked = True
        Me._rbFillSideRight.Location = New System.Drawing.Point(85, 30)
        Me._rbFillSideRight.Margin = New System.Windows.Forms.Padding(4)
        Me._rbFillSideRight.Name = "_rbFillSideRight"
        Me._rbFillSideRight.Size = New System.Drawing.Size(38, 21)
        Me._rbFillSideRight.TabIndex = 2
        Me._rbFillSideRight.TabStop = True
        Me._rbFillSideRight.Text = "右"
        Me._rbFillSideRight.UseVisualStyleBackColor = True
        '
        '_chkFillStart
        '
        Me._chkFillStart.AutoSize = True
        Me._chkFillStart.Location = New System.Drawing.Point(5, 62)
        Me._chkFillStart.Margin = New System.Windows.Forms.Padding(4)
        Me._chkFillStart.Name = "_chkFillStart"
        Me._chkFillStart.Size = New System.Drawing.Size(123, 21)
        Me._chkFillStart.TabIndex = 3
        Me._chkFillStart.Text = "起点水平延伸交地"
        Me._chkFillStart.UseVisualStyleBackColor = True
        '
        '_chkCut
        '
        Me._chkCut.AutoSize = True
        Me._chkCut.Checked = True
        Me._chkCut.CheckState = System.Windows.Forms.CheckState.Checked
        Me._chkCut.Location = New System.Drawing.Point(225, 500)
        Me._chkCut.Margin = New System.Windows.Forms.Padding(4)
        Me._chkCut.Name = "_chkCut"
        Me._chkCut.Size = New System.Drawing.Size(75, 21)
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
        Me._chkFill.Location = New System.Drawing.Point(424, 500)
        Me._chkFill.Margin = New System.Windows.Forms.Padding(4)
        Me._chkFill.Name = "_chkFill"
        Me._chkFill.Size = New System.Drawing.Size(75, 21)
        Me._chkFill.TabIndex = 3
        Me._chkFill.Text = "填方边坡"
        Me._chkFill.UseVisualStyleBackColor = True
        '
        'lblConvex
        '
        Me.lblConvex.AutoSize = True
        Me.lblConvex.Location = New System.Drawing.Point(0, 3)
        Me.lblConvex.Margin = New System.Windows.Forms.Padding(4, 0, 4, 0)
        Me.lblConvex.Name = "lblConvex"
        Me.lblConvex.Size = New System.Drawing.Size(116, 17)
        Me.lblConvex.TabIndex = 7
        Me.lblConvex.Text = "挖方凸点连接方式："
        '
        '_rbConvexArc
        '
        Me._rbConvexArc.AutoSize = True
        Me._rbConvexArc.Checked = True
        Me._rbConvexArc.Location = New System.Drawing.Point(207, 0)
        Me._rbConvexArc.Margin = New System.Windows.Forms.Padding(4)
        Me._rbConvexArc.Name = "_rbConvexArc"
        Me._rbConvexArc.Size = New System.Drawing.Size(61, 21)
        Me._rbConvexArc.TabIndex = 8
        Me._rbConvexArc.TabStop = True
        Me._rbConvexArc.Text = "1 圆角"
        Me._rbConvexArc.UseVisualStyleBackColor = True
        '
        '_rbConvexMiter
        '
        Me._rbConvexMiter.AutoSize = True
        Me._rbConvexMiter.Location = New System.Drawing.Point(357, 0)
        Me._rbConvexMiter.Margin = New System.Windows.Forms.Padding(4)
        Me._rbConvexMiter.Name = "_rbConvexMiter"
        Me._rbConvexMiter.Size = New System.Drawing.Size(61, 21)
        Me._rbConvexMiter.TabIndex = 9
        Me._rbConvexMiter.Text = "2 斜角"
        Me._rbConvexMiter.UseVisualStyleBackColor = True
        '
        '_lblNote
        '
        Me._lblNote.Anchor = CType(((System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Left) _
            Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me._lblNote.ForeColor = System.Drawing.Color.DimGray
        Me._lblNote.Location = New System.Drawing.Point(20, 626)
        Me._lblNote.Margin = New System.Windows.Forms.Padding(4, 0, 4, 0)
        Me._lblNote.Name = "_lblNote"
        Me._lblNote.Size = New System.Drawing.Size(664, 61)
        Me._lblNote.TabIndex = 10
        Me._lblNote.Text = "放坡参数随当前设计纵线保存：点「确定」即把本表（含边坡终点控制方式）写入已选纵线的扩展数据（保存在图纸）。" & Global.Microsoft.VisualBasic.ChrW(13) & Global.Microsoft.VisualBasic.ChrW(10) & "边坡分级编号顺序：挖方边坡自下而上编号，填方边坡自上" &
    "而下编号。" & Global.Microsoft.VisualBasic.ChrW(13) & Global.Microsoft.VisualBasic.ChrW(10) & "放坡方式可选择仅进行挖方或填方。"
        '
        'btnOk
        '
        Me.btnOk.Anchor = CType((System.Windows.Forms.AnchorStyles.Bottom Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me.btnOk.Location = New System.Drawing.Point(767, 680)
        Me.btnOk.Margin = New System.Windows.Forms.Padding(4)
        Me.btnOk.Name = "btnOk"
        Me.btnOk.Size = New System.Drawing.Size(150, 48)
        Me.btnOk.TabIndex = 11
        Me.btnOk.Text = "确定"
        Me.btnOk.UseVisualStyleBackColor = True
        '
        'btnCancel
        '
        Me.btnCancel.Anchor = CType((System.Windows.Forms.AnchorStyles.Bottom Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)
        Me.btnCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel
        Me.btnCancel.Location = New System.Drawing.Point(923, 680)
        Me.btnCancel.Margin = New System.Windows.Forms.Padding(4)
        Me.btnCancel.Name = "btnCancel"
        Me.btnCancel.Size = New System.Drawing.Size(150, 48)
        Me.btnCancel.TabIndex = 12
        Me.btnCancel.Text = "取消"
        Me.btnCancel.UseVisualStyleBackColor = True
        '
        'Label1
        '
        Me.Label1.AutoSize = True
        Me.Label1.Location = New System.Drawing.Point(20, 504)
        Me.Label1.Margin = New System.Windows.Forms.Padding(4, 0, 4, 0)
        Me.Label1.Name = "Label1"
        Me.Label1.Size = New System.Drawing.Size(68, 17)
        Me.Label1.TabIndex = 13
        Me.Label1.Text = "放坡方式："
        '
        'picRound
        '
        Me.picRound.BackColor = System.Drawing.Color.Transparent
        Me.picRound.Image = Global.Slope_ratio.My.Resources.Resources.icon_round
        Me.picRound.Location = New System.Drawing.Point(293, 535)
        Me.picRound.Name = "picRound"
        Me.picRound.Size = New System.Drawing.Size(70, 70)
        Me.picRound.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom
        Me.picRound.TabIndex = 14
        Me.picRound.TabStop = False
        '
        'picMiter
        '
        Me.picMiter.BackColor = System.Drawing.Color.Transparent
        Me.picMiter.Image = Global.Slope_ratio.My.Resources.Resources.icon_miter
        Me.picMiter.Location = New System.Drawing.Point(441, 535)
        Me.picMiter.Name = "picMiter"
        Me.picMiter.Size = New System.Drawing.Size(70, 70)
        Me.picMiter.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom
        Me.picMiter.TabIndex = 15
        Me.picMiter.TabStop = False
        '
        'pnlConvex
        '
        Me.pnlConvex.BackColor = System.Drawing.Color.Transparent
        Me.pnlConvex.Controls.Add(Me.lblConvex)
        Me.pnlConvex.Controls.Add(Me._rbConvexArc)
        Me.pnlConvex.Controls.Add(Me._rbConvexMiter)
        Me.pnlConvex.Location = New System.Drawing.Point(18, 543)
        Me.pnlConvex.Name = "pnlConvex"
        Me.pnlConvex.Size = New System.Drawing.Size(418, 21)
        Me.pnlConvex.TabIndex = 7
        '
        '_rbFillConvexMiter
        '
        Me._rbFillConvexMiter.AutoSize = True
        Me._rbFillConvexMiter.Location = New System.Drawing.Point(357, 0)
        Me._rbFillConvexMiter.Margin = New System.Windows.Forms.Padding(4)
        Me._rbFillConvexMiter.Name = "_rbFillConvexMiter"
        Me._rbFillConvexMiter.Size = New System.Drawing.Size(61, 21)
        Me._rbFillConvexMiter.TabIndex = 18
        Me._rbFillConvexMiter.Text = "2 斜角"
        Me._rbFillConvexMiter.UseVisualStyleBackColor = True
        '
        '_rbFillConvexArc
        '
        Me._rbFillConvexArc.AutoSize = True
        Me._rbFillConvexArc.Checked = True
        Me._rbFillConvexArc.Location = New System.Drawing.Point(207, 0)
        Me._rbFillConvexArc.Margin = New System.Windows.Forms.Padding(4)
        Me._rbFillConvexArc.Name = "_rbFillConvexArc"
        Me._rbFillConvexArc.Size = New System.Drawing.Size(61, 21)
        Me._rbFillConvexArc.TabIndex = 17
        Me._rbFillConvexArc.TabStop = True
        Me._rbFillConvexArc.Text = "1 圆角"
        Me._rbFillConvexArc.UseVisualStyleBackColor = True
        '
        'lblFillConvex
        '
        Me.lblFillConvex.AutoSize = True
        Me.lblFillConvex.Location = New System.Drawing.Point(0, 5)
        Me.lblFillConvex.Margin = New System.Windows.Forms.Padding(4, 0, 4, 0)
        Me.lblFillConvex.Name = "lblFillConvex"
        Me.lblFillConvex.Size = New System.Drawing.Size(116, 17)
        Me.lblFillConvex.TabIndex = 16
        Me.lblFillConvex.Text = "填方凸点连接方式："
        '
        'pnlFillConvex
        '
        Me.pnlFillConvex.BackColor = System.Drawing.Color.Transparent
        Me.pnlFillConvex.Controls.Add(Me.lblFillConvex)
        Me.pnlFillConvex.Controls.Add(Me._rbFillConvexArc)
        Me.pnlFillConvex.Controls.Add(Me._rbFillConvexMiter)
        Me.pnlFillConvex.Location = New System.Drawing.Point(18, 583)
        Me.pnlFillConvex.Name = "pnlFillConvex"
        Me.pnlFillConvex.Size = New System.Drawing.Size(418, 21)
        Me.pnlFillConvex.TabIndex = 16
        '
        'Form_SlopeParams
        '
        Me.AcceptButton = Me.btnOk
        Me.AutoScaleMode = System.Windows.Forms.AutoScaleMode.None
        Me.CancelButton = Me.btnCancel
        Me.ClientSize = New System.Drawing.Size(1080, 741)
        Me.Controls.Add(Me.picMiter)
        Me.Controls.Add(Me.picRound)
        Me.Controls.Add(Me.Label1)
        Me.Controls.Add(Me.gCut)
        Me.Controls.Add(Me.gFill)
        Me.Controls.Add(Me._chkCut)
        Me.Controls.Add(Me._chkFill)
        Me.Controls.Add(Me.pnlConvex)
        Me.Controls.Add(Me.pnlFillConvex)
        Me.Controls.Add(Me._lblNote)
        Me.Controls.Add(Me.btnOk)
        Me.Controls.Add(Me.btnCancel)
        Me.Font = New System.Drawing.Font("微软雅黑", 9.0!)
        Me.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle
        Me.Margin = New System.Windows.Forms.Padding(4)
        Me.MaximizeBox = False
        Me.MinimizeBox = False
        Me.Name = "Form_SlopeParams"
        Me.ShowInTaskbar = False
        Me.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen
        Me.Text = "放坡参数设置"
        Me.gCut.ResumeLayout(False)
        Me.gCut.PerformLayout()
        CType(Me._gridCut, System.ComponentModel.ISupportInitialize).EndInit()
        Me.pnlCutSide.ResumeLayout(False)
        Me.pnlCutSide.PerformLayout()
        Me.gFill.ResumeLayout(False)
        Me.gFill.PerformLayout()
        CType(Me._gridFill, System.ComponentModel.ISupportInitialize).EndInit()
        Me.pnlFillSide.ResumeLayout(False)
        Me.pnlFillSide.PerformLayout()
        CType(Me.picRound, System.ComponentModel.ISupportInitialize).EndInit()
        CType(Me.picMiter, System.ComponentModel.ISupportInitialize).EndInit()
        Me.pnlConvex.ResumeLayout(False)
        Me.pnlConvex.PerformLayout()
        Me.pnlFillConvex.ResumeLayout(False)
        Me.pnlFillConvex.PerformLayout()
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
    Friend WithEvents _lblNote As System.Windows.Forms.Label
    Friend WithEvents btnOk As System.Windows.Forms.Button
    Friend WithEvents btnCancel As System.Windows.Forms.Button
    Friend WithEvents cutNo As Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents cutM As Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents cutH As Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents cutBermeW As Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents fillNo As Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents fillM As Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents fillH As Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents fillBermeW As Windows.Forms.DataGridViewTextBoxColumn
    Friend WithEvents Label1 As Windows.Forms.Label
    Friend WithEvents picRound As Windows.Forms.PictureBox
    Friend WithEvents picMiter As Windows.Forms.PictureBox
    Friend WithEvents pnlConvex As Windows.Forms.Panel
    Friend WithEvents pnlCutSide As Windows.Forms.Panel
    Friend WithEvents lblCutSide As Windows.Forms.Label
    Friend WithEvents _rbCutSideLeft As Windows.Forms.RadioButton
    Friend WithEvents _rbCutSideRight As Windows.Forms.RadioButton
    Friend WithEvents _chkCutStart As Windows.Forms.CheckBox
    Friend WithEvents pnlFillSide As Windows.Forms.Panel
    Friend WithEvents lblFillSide As Windows.Forms.Label
    Friend WithEvents _rbFillSideLeft As Windows.Forms.RadioButton
    Friend WithEvents _rbFillSideRight As Windows.Forms.RadioButton
    Friend WithEvents _chkFillStart As Windows.Forms.CheckBox
    Friend WithEvents _rbFillConvexMiter As Windows.Forms.RadioButton
    Friend WithEvents _rbFillConvexArc As Windows.Forms.RadioButton
    Friend WithEvents lblFillConvex As Windows.Forms.Label
    Friend WithEvents pnlFillConvex As Windows.Forms.Panel
End Class
