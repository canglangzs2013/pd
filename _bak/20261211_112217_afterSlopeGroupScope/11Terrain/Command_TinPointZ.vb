Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinpz  数模点查高程。
''' 循环提示拾取点，按点的 XY 查数模高程并在命令栏输出 X、Y、Z；界外或无高程时报“范围之外”。
''' ESC 或回车退出；不改图、不建图元。
''' </summary>
Public Class Command_TinPointZ

    <CommandMethod("tinpz")>
    Public Sub PickPointElevation()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "数模点查高程 tinpz")

        Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
        If model Is Nothing Then Return

        Dim opt As New PromptPointOptions(vbLf & prefix_name & "拾取要查高程的点（ESC 退出）: ")
        Do
            Dim res As PromptPointResult = ed.GetPoint(opt)
            If res.Status <> PromptStatus.OK Then Exit Do
            ReportPointElevation(ed, model, res.Value)
        Loop
        ed.WriteMessage(vbLf & prefix_name & "点查高程结束。")
    End Sub

    ''' <summary>输出一个点的数模高程；范围外或无值时写明原因。</summary>
    Private Shared Sub ReportPointElevation(ed As Editor, model As TerrainModel, p As Point3d)
        Dim z As Double? = model.ElevateAtD(p.X, p.Y, False)
        If z.HasValue Then
            ed.WriteMessage(vbLf & prefix_name &
                            String.Format("点 ({0:F3}, {1:F3}) 数模高程 = {2:F3} m", p.X, p.Y, z.Value))
        Else
            ed.WriteMessage(vbLf & prefix_name &
                            String.Format("点 ({0:F3}, {1:F3}) 在数模范围之外，无高程", p.X, p.Y))
        End If
    End Sub
End Class
