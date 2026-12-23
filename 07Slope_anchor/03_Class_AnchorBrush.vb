Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 边坡锚杆格式刷：abrs。
''' 先选一根源锚杆读取其 XData 参数，再框选/点选多根目标锚杆，按源参数回写并刷新几何与标注文字；
''' 目标锚杆的起点与左右侧别保持不变。
''' </summary>
Public Class Class_AnchorBrush

    <CommandMethod("ANBRS")>
    Public Sub MatchAnchors()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "锚杆格式刷 abrs")

        ' 1. 选择源锚杆，读取其 XData 参数
        Dim srcOpt As New PromptEntityOptions(vbLf & prefix_name & "请选择源锚杆（读取其参数）：")
        srcOpt.SetRejectMessage(vbLf & prefix_name & "无效的对象，请选择锚杆多段线。")
        srcOpt.AddAllowedClass(GetType(Polyline), False)
        Dim srcRes As PromptEntityResult = ed.GetEntity(srcOpt)
        If srcRes.Status <> PromptStatus.OK Then Return

        Dim srcData As AnchorData
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim srcPl As Polyline = TryCast(tr.GetObject(srcRes.ObjectId, OpenMode.ForRead), Polyline)
            If srcPl Is Nothing OrElse srcPl.NumberOfVertices < 2 Then
                ed.WriteMessage(vbLf & "所选对象不是锚杆多段线，命令退出。") : Return
            End If
            Dim srcLabel As String = ""
            srcData = SlopeAnchorHelper.ReadData(srcPl, srcLabel)
            If srcData Is Nothing Then
                ed.WriteMessage(vbLf & "源锚杆未读取到参数（XData），命令退出。") : Return
            End If
            tr.Commit()
        End Using

        ' 2. 框选/点选目标锚杆（可多选）
        ed.WriteMessage(vbLf & prefix_name & "请框选或点选需要套用参数的锚杆（可多选）：")
        Dim filter() As TypedValue = {
            New TypedValue(DxfCode.Operator, "<OR"),
            New TypedValue(DxfCode.Start, "LWPOLYLINE"),
            New TypedValue(DxfCode.Start, "POLYLINE"),
            New TypedValue(DxfCode.Operator, "OR>")}
        Dim psr As PromptSelectionResult = ed.GetSelection(New SelectionFilter(filter))
        If psr.Status <> PromptStatus.OK OrElse psr.Value Is Nothing Then
            ed.WriteMessage(vbLf & "未选中锚杆，命令退出。") : Return
        End If

        Dim count As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            XDataHelper.EnsureRegApp(db, tr, SlopeAnchorHelper.XdataApp)

            For Each oid As ObjectId In psr.Value.GetObjectIds()
                If oid = srcRes.ObjectId Then Continue For

                Dim pl As Polyline = TryCast(tr.GetObject(oid, OpenMode.ForWrite), Polyline)
                If pl Is Nothing OrElse pl.NumberOfVertices < 2 Then Continue For

                Dim labelHandle As String = ""
                If SlopeAnchorHelper.ReadData(pl, labelHandle) Is Nothing Then Continue For

                Dim p0 As Point2d = pl.GetPoint2dAt(0)
                Dim p1 As Point2d = pl.GetPoint2dAt(1)
                Dim side As Double = 1.0
                If Math.Abs(p1.X - p0.X) > SlopeAnchorHelper.Eps Then side = Math.Sign(p1.X - p0.X)

                Dim dir As Vector3d = SlopeAnchorHelper.AnchorDir(srcData.Angle, side)
                Dim head As New Point3d(p0.X, p0.Y, 0)
                Dim endPt As New Point3d(p0.X + dir.X * srcData.Length, p0.Y + dir.Y * srcData.Length, 0)

                SlopeAnchorHelper.RefreshGeometry(pl, head, endPt)
                SlopeAnchorHelper.WriteData(pl, srcData, labelHandle)
                SlopeAnchorHelper.RefreshLabel(tr, db, labelHandle, head, endPt, srcData)
                count += 1
            Next
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "已套用源参数到 " & count & " 根锚杆。")
    End Sub

End Class
