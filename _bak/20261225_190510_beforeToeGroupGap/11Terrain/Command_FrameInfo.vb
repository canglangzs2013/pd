Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Colors

''' <summary>
''' 图框信息命令：hw_tk（连续模式）。
''' 起始提示一次图框型号（A3/A2/A1/A0），之后连续选择首尾闭合的多段线并写入 XData（应用名 HW_TK），
''' 按 ESC 结束；图名、图号、打印序号暂空。实体归入 HW_图框 图层（白色 ACI 7，随层）。
''' </summary>
Public Class Command_FrameInfo

    Private Const XDATA_APP As String = "HW_TK"
    Private Const LAYER_FRAME As String = "HW_图框"
    Private Shared ReadOnly FRAME_TYPES As String() = {"A3", "A2", "A1", "A0"}

    <CommandMethod("HW_TK")>
    Public Sub MarkFrame()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "刷图框信息 hw_tk（连续模式，ESC 结束）")

        ' 1. 图框型号只提示一次（回车默认 A3，ESC 取消）
        Dim idx As Integer = PromptHelper.GetNumberChoice(ed, "请输入图框型号", FRAME_TYPES, 0)
        If idx < 0 Then Return
        Dim frameType As String = FRAME_TYPES(idx)

        ' 2. 连续选择闭合多段线，直到 ESC
        Dim markedCount As Integer = 0
        Do
            Dim opt As New PromptEntityOptions(vbLf & prefix_name & "请选择首尾闭合的多段线（ESC 结束）: ")
            opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
            opt.AddAllowedClass(GetType(Polyline), False)
            opt.AddAllowedClass(GetType(Polyline3d), False)
            Dim res As PromptEntityResult = ed.GetEntity(opt)
            If res.Status = PromptStatus.Cancel Then Exit Do
            If res.Status <> PromptStatus.OK Then Continue Do

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim ent As Entity = CType(tr.GetObject(res.ObjectId, OpenMode.ForWrite), Entity)
                If Not FrameHelper.IsClosedFrame(tr, ent) Then
                    ed.WriteMessage(vbLf & prefix_name & "该多段线未首尾闭合，已跳过。")
                    tr.Commit()
                    Continue Do
                End If

                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_FRAME, 7)
                ent.LayerId = layerId
                ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)

                XDataHelper.EnsureRegApp(db, tr, XDATA_APP)
                Dim vals() As TypedValue = {
                    New TypedValue(DxfCode.ExtendedDataAsciiString, "TYPE=图框"),
                    New TypedValue(DxfCode.ExtendedDataAsciiString, "MODEL=" & frameType),
                    New TypedValue(DxfCode.ExtendedDataAsciiString, "NAME="),
                    New TypedValue(DxfCode.ExtendedDataAsciiString, "NO="),
                    New TypedValue(DxfCode.ExtendedDataAsciiString, "PRINTNO="),
                    New TypedValue(DxfCode.ExtendedDataAsciiString, "STYLE=" & FrameHelper.StyleBlack),
                    New TypedValue(DxfCode.ExtendedDataAsciiString, "ORIENT=" & FrameHelper.OrientLandscape)}
                XDataHelper.Write(ent, XDATA_APP, vals)

                tr.Commit()
            End Using

            markedCount += 1
            ed.WriteMessage(vbLf & prefix_name & "已连续标注" & markedCount.ToString() & "个图框（型号 " & frameType & "），图层 " & LAYER_FRAME & "。")
        Loop
        If markedCount > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "标注完成：共标注" & markedCount.ToString() & "个图框（型号 " & frameType & "）。")
        End If
    End Sub

End Class
