Imports System.Drawing
Imports System.Windows.Forms

''' <summary>全程序 DataGridView 统一配色：不可编辑列、只读行的浅灰底色与「配置图纸打印顺序」一致。</summary>
Public Module GridStyleHelper

    ''' <summary>不可编辑（只读）单元格统一浅灰底色。</summary>
    Public ReadOnly ReadOnlyBackColor As Color = Color.FromArgb(235, 235, 235)

    ''' <summary>把列设为只读并套用统一浅灰底色（单元格继承列样式）。</summary>
    Public Sub SetReadOnlyColumn(col As DataGridViewColumn)
        If col Is Nothing Then Return
        col.ReadOnly = True
        col.DefaultCellStyle.BackColor = ReadOnlyBackColor
    End Sub

    ''' <summary>只读行/单元格套用统一浅灰底色。</summary>
    Public Sub SetReadOnlyStyle(style As DataGridViewCellStyle)
        If style IsNot Nothing Then style.BackColor = ReadOnlyBackColor
    End Sub

End Module