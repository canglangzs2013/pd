Imports System.Collections.Generic
Imports System.Globalization
Imports System.Drawing
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 档高库编辑命令：rwcfg。
''' 弹窗维护程序目录 WallTiers.json；保存前校验数值、去重并按挡墙高度升序，不导出/回读 xlsx。
''' </summary>
Public Class Class_WallTierConfig

    <CommandMethod("RWEDT")>
    Public Sub EditWallTiers()
        Using form As New WallTierEditForm()
            form.ShowDialog()
        End Using
    End Sub

End Class

''' <summary>挡墙高度列表编辑对话框：新增、删除、恢复默认、保存到 JSON。</summary>
Public Class WallTierEditForm
    Inherits Form

    Private WithEvents _grid As DataGridView
    Private WithEvents _btnAdd As Button
    Private WithEvents _btnDelete As Button
    Private WithEvents _btnReset As Button
    Private WithEvents _btnSave As Button
    Private WithEvents _btnClose As Button

    Public Sub New()
        ApplyWindowIcon(Me)
        Me.Text = prefix_name & "挡墙高度列表"
        Me.FormBorderStyle = FormBorderStyle.FixedDialog
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.MinimizeBox = False
        Me.MaximizeBox = False
        Me.Font = New Font("微软雅黑", 9.0F)
        Me.Padding = New Padding(8)
        Me.ClientSize = New Size(448, 360)
        BuildUi()
        LoadGrid(WallGradeHelper.Tiers())
    End Sub

    Private Sub BuildUi()
        _grid = New DataGridView()
        _grid.Dock = DockStyle.Top
        _grid.Height = 300
        _grid.AllowUserToAddRows = True
        _grid.AllowUserToDeleteRows = True
        _grid.ReadOnly = False
        _grid.RowHeadersVisible = False
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        _grid.RowTemplate.Height = 24
        _grid.ColumnHeadersHeight = 26
        _grid.Columns.Add("colGrade", "挡墙高度（m）")
        _grid.Columns.Add("colFoundation", "基础埋深（m）")
        Me.Controls.Add(_grid)

        Dim panel As New Panel() With {.Dock = DockStyle.Bottom, .Height = 44}
        _btnAdd = MakeButton("新增", 8)
        _btnDelete = MakeButton("删除选中", 96)
        _btnReset = MakeButton("恢复默认", 184)
        _btnSave = MakeButton("保存", 272)
        _btnClose = MakeButton("关闭", 360)
        panel.Controls.AddRange({_btnAdd, _btnDelete, _btnReset, _btnSave, _btnClose})
        Me.Controls.Add(panel)
    End Sub

    Private Function MakeButton(text As String, left As Integer) As Button
        Dim btn As New Button() With {
            .Text = text,
            .Left = left,
            .Top = 8,
            .Width = 80,
            .Height = 28
        }
        Return btn
    End Function

    Private Sub LoadGrid(tiers As List(Of WallTier))
        _grid.Rows.Clear()
        For Each t As WallTier In tiers
            _grid.Rows.Add(t.Grade.ToString(CultureInfo.InvariantCulture),
                           t.Foundation.ToString(CultureInfo.InvariantCulture))
        Next
    End Sub

    Private Function CollectTiers() As List(Of WallTier)
        _grid.EndEdit()
        Dim tmp As New List(Of WallTier)()
        For Each row As DataGridViewRow In _grid.Rows
            If row.IsNewRow Then Continue For
            Dim gText As String = Convert.ToString(row.Cells(0).Value).Trim()
            Dim fText As String = Convert.ToString(row.Cells(1).Value).Trim()
            If String.IsNullOrWhiteSpace(gText) AndAlso String.IsNullOrWhiteSpace(fText) Then Continue For

            Dim g As Decimal, f As Decimal
            If Not Decimal.TryParse(gText, NumberStyles.Any, CultureInfo.InvariantCulture, g) Then
                Throw New ArgumentException($"第 {row.Index + 1} 行挡墙高度不是合法数值：'{gText}'。")
            End If
            If Not Decimal.TryParse(fText, NumberStyles.Any, CultureInfo.InvariantCulture, f) Then
                Throw New ArgumentException($"第 {row.Index + 1} 行基础埋深不是合法数值：'{fText}'。")
            End If
            tmp.Add(New WallTier(g, f))
        Next

        If tmp.Count = 0 Then Throw New ArgumentException("挡墙高度列表不能为空。")
        Return tmp
    End Function

    Private Sub _btnAdd_Click(sender As Object, e As EventArgs) Handles _btnAdd.Click
        Dim lastGrade As Decimal = 0D
        Dim lastFoundation As Decimal = 1D
        For i As Integer = _grid.Rows.Count - 1 To 0 Step -1
            Dim row As DataGridViewRow = _grid.Rows(i)
            If row.IsNewRow Then Continue For
            Dim g As Decimal, f As Decimal
            If Decimal.TryParse(Convert.ToString(row.Cells(0).Value), NumberStyles.Any, CultureInfo.InvariantCulture, g) AndAlso
               Decimal.TryParse(Convert.ToString(row.Cells(1).Value), NumberStyles.Any, CultureInfo.InvariantCulture, f) Then
                lastGrade = g : lastFoundation = f
                Exit For
            End If
        Next
        _grid.Rows.Add((lastGrade + 0.5D).ToString(CultureInfo.InvariantCulture),
                       lastFoundation.ToString(CultureInfo.InvariantCulture))
    End Sub

    Private Sub _btnDelete_Click(sender As Object, e As EventArgs) Handles _btnDelete.Click
        Dim rows As New List(Of DataGridViewRow)()
        For Each row As DataGridViewRow In _grid.SelectedRows
            If Not row.IsNewRow Then rows.Add(row)
        Next
        For Each row As DataGridViewRow In rows
            _grid.Rows.Remove(row)
        Next
    End Sub

    Private Sub _btnReset_Click(sender As Object, e As EventArgs) Handles _btnReset.Click
        LoadGrid(WallGradeHelper.DefaultTiers())
    End Sub

    Private Sub _btnSave_Click(sender As Object, e As EventArgs) Handles _btnSave.Click
        Try
            Dim tiers As List(Of WallTier) = CollectTiers()
            WallGradeHelper.SaveTiers(tiers)
            MessageBox.Show("档高列表已保存，按挡墙高度升序写入程序目录 JSON。", prefix_name,
                            MessageBoxButtons.OK, MessageBoxIcon.Information)
            Me.DialogResult = DialogResult.OK
            Me.Close()
        Catch ex As Exception
            MessageBox.Show(ex.Message, prefix_name, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End Try
    End Sub

    Private Sub _btnClose_Click(sender As Object, e As EventArgs) Handles _btnClose.Click
        Me.DialogResult = DialogResult.Cancel
        Me.Close()
    End Sub

End Class
