Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinview  加载地形数模（默认同名 .tin，缺失时手动选择），弹出独立三维预览窗。
''' 预览为纯内存 GDI+ 自绘，不向当前图纸写入任何实体；大模型自动抽稀。
''' </summary>
Public Class Command_TinView

    <CommandMethod("tinview")>
    Public Sub PreviewTin()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "数模三维预览 tinview")

        Try
            Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
            If model Is Nothing Then Return
            If model.PointCount = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "数模无有效点，无法预览。")
                Return
            End If

            Using f As New TinPreviewForm(model)
                f.ShowDialog()
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "数模预览出错：" & ex.Message)
            ed.WriteMessage(vbLf & ex.ToString())
            Try
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "tinview_error.log"),
                                   DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "  " & ex.ToString() & vbCrLf)
            Catch
            End Try
        End Try
    End Sub

End Class
