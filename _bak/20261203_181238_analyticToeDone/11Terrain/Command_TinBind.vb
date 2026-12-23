Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinset  指定当前项目使用的地形数模文件。
''' 弹窗选择 .tin，加载成功后驻留内存并把绑定路径写入图纸内部；
''' 后续剖切、预览、放坡、算量、录高程等功能直接复用该内存数模，无需重复加载。
''' </summary>
Public Class Command_TinBind

    <CommandMethod("tinset")>
    Public Sub BindTerrainModel()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "指定当前项目数模 tinset")

        If TinModelManager.BindModel(db, ed) Then
            ed.WriteMessage(vbLf & "✅ " & prefix_name & "数模已指定并加载到内存：" & TinModelManager.BoundPath)
        Else
            ed.WriteMessage(vbLf & prefix_name & "未指定数模。")
        End If
    End Sub

End Class
