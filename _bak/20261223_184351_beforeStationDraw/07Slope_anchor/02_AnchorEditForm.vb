Imports System.Globalization
Imports System.Drawing
Imports System.Windows.Forms

''' <summary>锚杆参数（XData 持久化）：1 锚杆 / 2 锚索；锚固段仅锚索填写。</summary>
Public Class AnchorData
    ''' <summary>锚杆默认名称。</summary>
    Public Const DefaultAnchorName As String = "Φ25锚杆"
    ''' <summary>锚索默认名称（设计锚固力）。</summary>
    Public Const DefaultCableName As String = "设计锚固力1000kN"
    ''' <summary>锚索默认总长（m）。</summary>
    Public Const DefaultCableLength As Double = 18.0
    ''' <summary>锚索默认锚固段长度（m）。</summary>
    Public Const DefaultCableBond As Double = 10.0
    Public Property TypeId As Integer = 1
    Public Property Name As String = DefaultAnchorName
    Public Property Angle As Double = 20.0      ' 倾角（度，相对水平面）
    Public Property Length As Double = 5.5      ' 锚杆/索总长（m）
    Public Property BondLen As Double = Double.NaN   ' 锚固段长度（m），锚杆为空
    Public Property HoleDia As Double = 90.0    ' 钻孔直径（mm）

    Public ReadOnly Property IsCable As Boolean
        Get
            Return TypeId = 2
        End Get
    End Property
End Class

''' <summary>锚杆参数编辑对话框：名称/类型/倾角/长度/锚固段/钻孔直径，确认后回写 XData 与图形。</summary>
Public Class AnchorEditForm
    Inherits Form

    Private ReadOnly _data As AnchorData
    Private _loading As Boolean
    Private _txtName As TextBox
    Private WithEvents _cboType As ComboBox
    Private _nudAngle As NumericUpDown
    Private _nudLen As NumericUpDown
    Private _nudBond As NumericUpDown
    Private _nudDia As NumericUpDown

    Public Sub New(data As AnchorData)
        ApplyWindowIcon(Me)
        _data = data
        Me.Text = prefix_name & "锚杆参数"
        Me.FormBorderStyle = FormBorderStyle.FixedDialog
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.TopMost = True
        Me.MinimizeBox = False
        Me.MaximizeBox = False
        Me.ClientSize = New Size(344, 276)
        BuildUi()
        LoadData()
    End Sub

    ''' <summary>确认后的参数（仅 DialogResult.OK 时有效）。</summary>
    Public ReadOnly Property Result As AnchorData
        Get
            Return _data
        End Get
    End Property

    Private Sub BuildUi()
        Dim lblW As Integer = 112, edLeft As Integer = 130, edW As Integer = 180, y As Integer = 14, gap As Integer = 34

        Dim lblName As New Label() With {.Text = "锚杆名称：", .Left = 14, .Top = y + 3, .Width = lblW}
        _txtName = New TextBox() With {.Left = edLeft, .Top = y, .Width = edW}
        Me.Controls.Add(lblName) : Me.Controls.Add(_txtName)
        y += gap

        Dim lblType As New Label() With {.Text = "锚杆类型：", .Left = 14, .Top = y + 3, .Width = lblW}
        _cboType = New ComboBox() With {.Left = edLeft, .Top = y, .Width = edW, .DropDownStyle = ComboBoxStyle.DropDownList}
        _cboType.Items.AddRange({"锚杆", "锚索"})
        Me.Controls.Add(lblType) : Me.Controls.Add(_cboType)
        y += gap

        _nudAngle = MakeNum("锚杆倾角（度）：", y, lblW, edLeft, edW, 0, 90, 1) : y += gap
        _nudLen = MakeNum("锚杆长度（m）：", y, lblW, edLeft, edW, 0.1, 100, 2) : y += gap
        _nudBond = MakeNum("锚固段长度（m）：", y, lblW, edLeft, edW, 0, 100, 2) : y += gap
        _nudDia = MakeNum("钻孔直径（mm）：", y, lblW, edLeft, edW, 1, 200, 0) : y += gap

        Dim btnOk As New Button() With {.Text = "确定", .Left = edLeft, .Top = y, .Width = 70, .DialogResult = DialogResult.OK}
        Dim btnCancel As New Button() With {.Text = "取消", .Left = edLeft + 76, .Top = y, .Width = 70, .DialogResult = DialogResult.Cancel}
        Me.Controls.Add(btnOk) : Me.Controls.Add(btnCancel)
        Me.AcceptButton = btnOk : Me.CancelButton = btnCancel
    End Sub

    Private Function MakeNum(label As String, top As Integer, lblW As Integer, edLeft As Integer, edW As Integer,
                             min As Double, max As Double, decimals As Integer) As NumericUpDown
        Dim lbl As New Label() With {.Text = label, .Left = 14, .Top = top + 3, .Width = lblW}
        Dim nud As New NumericUpDown() With {.Left = edLeft, .Top = top, .Width = edW, .Minimum = CDec(min), .Maximum = CDec(max), .DecimalPlaces = decimals}
        Me.Controls.Add(lbl) : Me.Controls.Add(nud)
        Return nud
    End Function

    Private Sub LoadData()
        _loading = True
        _cboType.SelectedIndex = If(_data.IsCable, 1, 0)
        _txtName.Text = _data.Name
        _nudAngle.Value = ClampDec(_data.Angle, _nudAngle)
        _nudLen.Value = ClampDec(_data.Length, _nudLen)
        _nudBond.Value = ClampDec(If(Double.IsNaN(_data.BondLen), 0, _data.BondLen), _nudBond)
        _nudDia.Value = ClampDec(_data.HoleDia, _nudDia)
        _nudBond.Enabled = _data.IsCable
        _loading = False
    End Sub

    Private Sub _cboType_SelectedIndexChanged(sender As Object, e As EventArgs) Handles _cboType.SelectedIndexChanged
        If _loading Then Return
        Dim isCable As Boolean = _cboType.SelectedIndex = 1
        If isCable Then
            _txtName.Text = AnchorData.DefaultCableName
            _nudLen.Value = CDec(AnchorData.DefaultCableLength)
            _nudBond.Value = CDec(AnchorData.DefaultCableBond)
        Else
            ' 改回锚杆：长度保持不变；锚固段清空并禁止修改。
            _txtName.Text = AnchorData.DefaultAnchorName
            _nudBond.Value = 0
        End If
        _nudBond.Enabled = isCable
    End Sub

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If Me.DialogResult <> DialogResult.OK Then Return
        _data.TypeId = If(_cboType.SelectedIndex = 1, 2, 1)
        _data.Name = _txtName.Text.Trim()
        If String.IsNullOrEmpty(_data.Name) Then
            _data.Name = If(_data.IsCable, AnchorData.DefaultCableName, AnchorData.DefaultAnchorName)
        End If
        _data.Angle = CDbl(_nudAngle.Value)
        _data.Length = CDbl(_nudLen.Value)
        _data.BondLen = If(_data.IsCable, CDbl(_nudBond.Value), Double.NaN)
        _data.HoleDia = CDbl(_nudDia.Value)
        If _data.Angle < 0 OrElse _data.Length < 0 OrElse _data.HoleDia < 0 OrElse
           (_data.IsCable AndAlso _data.BondLen < 0) Then
            MessageBox.Show("参数不能为负数。", prefix_name, MessageBoxButtons.OK, MessageBoxIcon.Warning)
            e.Cancel = True
        ElseIf _data.Length <= 0 Then
            MessageBox.Show("锚杆长度必须大于 0。", prefix_name, MessageBoxButtons.OK, MessageBoxIcon.Warning)
            e.Cancel = True
        ElseIf _data.IsCable AndAlso _data.Length <= _data.BondLen Then
            MessageBox.Show("锚杆长度必须大于锚固段长度。", prefix_name, MessageBoxButtons.OK, MessageBoxIcon.Warning)
            e.Cancel = True
        End If
        MyBase.OnFormClosing(e)
    End Sub

    Private Shared Function ClampDec(v As Double, nud As NumericUpDown) As Decimal
        Dim d As Decimal = CDec(v)
        If d < nud.Minimum Then d = nud.Minimum
        If d > nud.Maximum Then d = nud.Maximum
        Return d
    End Function
End Class
