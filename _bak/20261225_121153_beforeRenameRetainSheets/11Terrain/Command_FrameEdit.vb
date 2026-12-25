Imports System.Drawing
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 图框属性查看调整命令：tkedt。
''' 选择带 HW_TK 标记的闭合多段线，弹窗修改型号、图名、图号、打印样式（黑白/彩色）、图形方向（横向/纵向），打印序号只读，确认后回写 XData。
''' </summary>
Public Class Command_FrameEdit

    <CommandMethod("TKEDT")>
    Public Sub EditFrame()
        Dim doc As Document = ZwApp.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "请选择图框：")
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择图框多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline3d), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return

        Dim data As FrameHelper.FrameData
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = CType(tr.GetObject(res.ObjectId, OpenMode.ForRead), Entity)
            If Not FrameHelper.IsClosedFrame(tr, ent) Then
                ed.WriteMessage(vbLf & prefix_name & "该多段线未首尾闭合，命令退出。")
                Return
            End If
            data = FrameHelper.ReadFrame(ent)
            If data Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "所选对象不是图框（缺 HW_TK 标记或型号为空），命令退出。")
                Return
            End If
            tr.Commit()
        End Using

        Using form As New FrameEditForm(data)
            If form.ShowDialog() <> DialogResult.OK Then Return
            data = form.Result
        End Using

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = CType(tr.GetObject(res.ObjectId, OpenMode.ForWrite), Entity)
            XDataHelper.EnsureRegApp(db, tr, FrameHelper.App)
            FrameHelper.WriteFrame(ent, data)
            tr.Commit()
            ed.WriteMessage(vbLf & prefix_name & "图框属性已更新：型号 " & data.Model & "，打印样式 " & data.Style & "，图形方向 " & data.Orientation & "。")
        End Using
    End Sub

End Class

''' <summary>图框属性编辑对话框：型号 / 图名 / 图号 / 打印样式，打印序号只读。</summary>
Public Class FrameEditForm
    Inherits Form

    Private ReadOnly _data As FrameHelper.FrameData
    Private _loading As Boolean
    Private _cboModel As ComboBox
    Private _txtName As TextBox
    Private _txtNo As TextBox
    Private _cboStyle As ComboBox
    Private _cboOrient As ComboBox
    Private _txtSeq As TextBox

    Public Sub New(data As FrameHelper.FrameData)
        ApplyWindowIcon(Me)
        _data = data
        Me.Text = prefix_name & "图框属性"
        Me.FormBorderStyle = FormBorderStyle.FixedDialog
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.TopMost = True
        Me.MinimizeBox = False
        Me.MaximizeBox = False
        Me.ClientSize = New Size(426, 272)
        BuildUi()
        LoadData()
    End Sub

    Public ReadOnly Property Result As FrameHelper.FrameData
        Get
            Return _data
        End Get
    End Property

    Private Sub BuildUi()
        Dim lblLeft As Integer = 14, edLeft As Integer = 108, edW As Integer = 300
        Dim lblW As Integer = 88, rowH As Integer = 24, gap As Integer = 34, y As Integer = 16

        Me.Controls.Add(NewLabel("图框型号：", lblLeft, y, lblW))
        _cboModel = New ComboBox() With {.Left = edLeft, .Top = y, .Width = edW, .Height = rowH, .DropDownStyle = ComboBoxStyle.DropDownList}
        _cboModel.Items.AddRange(FrameHelper.Models)
        Me.Controls.Add(_cboModel)
        y += gap

        Me.Controls.Add(NewLabel("图名：", lblLeft, y, lblW))
        _txtName = New TextBox() With {.Left = edLeft, .Top = y, .Width = edW}
        Me.Controls.Add(_txtName)
        y += gap

        Me.Controls.Add(NewLabel("图号：", lblLeft, y, lblW))
        _txtNo = New TextBox() With {.Left = edLeft, .Top = y, .Width = edW}
        Me.Controls.Add(_txtNo)
        y += gap

        Me.Controls.Add(NewLabel("打印样式：", lblLeft, y, lblW))
        _cboStyle = New ComboBox() With {.Left = edLeft, .Top = y, .Width = edW, .DropDownStyle = ComboBoxStyle.DropDownList}
        _cboStyle.Items.AddRange({FrameHelper.StyleBlack, FrameHelper.StyleColor})
        Me.Controls.Add(_cboStyle)
        y += gap

        Me.Controls.Add(NewLabel("图形方向：", lblLeft, y, lblW))
        _cboOrient = New ComboBox() With {.Left = edLeft, .Top = y, .Width = edW, .DropDownStyle = ComboBoxStyle.DropDownList}
        _cboOrient.Items.AddRange(FrameHelper.Orientations)
        Me.Controls.Add(_cboOrient)
        y += gap

        Me.Controls.Add(NewLabel("打印序号：", lblLeft, y, lblW))
        _txtSeq = New TextBox() With {.Left = edLeft, .Top = y, .Width = edW, .ReadOnly = True, .TabStop = False, .BackColor = SystemColors.Control}
        Me.Controls.Add(_txtSeq)
        y += 42

        Dim btnOk As New Button() With {.Text = "确定", .Left = edLeft, .Top = y, .Width = 80, .Height = 28, .DialogResult = DialogResult.OK}
        Dim btnCancel As New Button() With {.Text = "取消", .Left = edLeft + 90, .Top = y, .Width = 80, .Height = 28, .DialogResult = DialogResult.Cancel}
        Me.Controls.Add(btnOk) : Me.Controls.Add(btnCancel)
        Me.AcceptButton = btnOk : Me.CancelButton = btnCancel
    End Sub

    Private Shared Function NewLabel(text As String, left As Integer, top As Integer, width As Integer) As Label
        Return New Label() With {.Text = text, .Left = left, .Top = top + 3, .Width = width, .Height = 20, .AutoSize = False, .TextAlign = ContentAlignment.MiddleLeft}
    End Function

    Private Sub LoadData()
        _loading = True
        _cboModel.SelectedIndex = ModelIndex(_data.Model)
        _txtName.Text = _data.Name
        _txtNo.Text = _data.No
        _cboStyle.SelectedIndex = If(_data.Style = FrameHelper.StyleColor, 1, 0)
        _cboOrient.SelectedIndex = If(_data.Orientation = FrameHelper.OrientPortrait, 1, 0)
        _txtSeq.Text = If(_data.Seq, "")
        _loading = False
    End Sub

    Private Shared Function ModelIndex(model As String) As Integer
        For i As Integer = 0 To FrameHelper.Models.Length - 1
            If String.Equals(FrameHelper.Models(i), model, StringComparison.OrdinalIgnoreCase) Then Return i
        Next
        Return 0
    End Function

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If Me.DialogResult <> DialogResult.OK Then Return
        _data.Model = CStr(_cboModel.SelectedItem)
        _data.Name = _txtName.Text.Trim()
        _data.No = _txtNo.Text.Trim()
        _data.Style = CStr(_cboStyle.SelectedItem)
        _data.Orientation = If(_cboOrient.SelectedIndex = 1, FrameHelper.OrientPortrait, FrameHelper.OrientLandscape)
        MyBase.OnFormClosing(e)
    End Sub
End Class
