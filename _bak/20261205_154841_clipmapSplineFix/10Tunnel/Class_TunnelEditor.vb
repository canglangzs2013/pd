Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices

''' <summary>
''' 隧洞参数编辑命令：tncfg。
''' 选择 JSONC 参数文件后启动本地网页编辑器；编辑器实例由插件会话保留，避免命令结束后本地服务失效。
''' </summary>
Public Class ClassTunnelEditor

    Private Shared _editor As JsonWebEditor
    Private Shared _editorPath As String

    <CommandMethod("tncfg")>
    Public Sub EditTunnelParams()
        Dim doc As Document = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument
        Dim ed = If(doc IsNot Nothing, doc.Editor, Nothing)

        Using ofd As New OpenFileDialog()
            ofd.Filter = "隧洞参数文件 (*.json)|*.json"
            ofd.Title = prefix_name & "选择隧洞参数文件"
            ofd.CheckFileExists = True
            ofd.CheckPathExists = True
            If ofd.ShowDialog() <> DialogResult.OK Then Return

            Dim path As String = ofd.FileName
            Try
                If _editor IsNot Nothing AndAlso
                   Not String.Equals(_editorPath, path, StringComparison.OrdinalIgnoreCase) Then
                    _editor.Dispose()
                    _editor = Nothing
                End If

                If _editor Is Nothing Then
                    _editor = New JsonWebEditor(path)
                    _editorPath = path
                End If
                _editor.Open()
                If ed IsNot Nothing Then
                    ed.WriteMessage(vbLf & prefix_name & "隧洞参数编辑器已在默认浏览器打开。")
                End If
            Catch ex As System.Exception
                MessageBox.Show("启动隧洞参数编辑器失败：" & ex.Message, prefix_name,
                                MessageBoxButtons.OK, MessageBoxIcon.Warning)
            End Try
        End Using
    End Sub

End Class
