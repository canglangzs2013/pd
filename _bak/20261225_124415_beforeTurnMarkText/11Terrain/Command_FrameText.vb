Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Colors

''' <summary>
''' 图名/图号标注命令：tmtag（连续模式）。
''' 起始提示一次标注类型（图名 / 图号），之后连续选择单行文字或多行文字并写入 XData（应用名 HW_TMTH），
''' 按 ESC 结束。图名归入 HW_图名 图层、图号归入 HW_图号 图层（白色 ACI 7，随层）。
''' </summary>
Public Class Command_FrameText

    Private Const XDATA_APP As String = "HW_TMTH"
    Private Const LAYER_PREFIX As String = "HW_"
    Private Shared ReadOnly TEXT_TYPES As String() = {"图名", "图号"}

    <CommandMethod("TMTAG")>
    Public Sub MarkFrameText()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "刷图名图号 tmtag（连续模式，ESC 结束）")

        ' 1. 标注类型只提示一次（回车默认图名，ESC 取消）
        Dim idx As Integer = PromptHelper.GetNumberChoice(ed, "请选择标注类型", TEXT_TYPES, 0)
        If idx < 0 Then Return
        Dim textType As String = TEXT_TYPES(idx)

        ' 2. 连续选择文字 / 多行文字，直到 ESC
        Dim markedCount As Integer = 0
        Do
            Dim opt As New PromptEntityOptions(vbLf & prefix_name & "请选择文字或多行文字（ESC 结束）: ")
            opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择单行文字或多行文字。")
            opt.AddAllowedClass(GetType(DBText), False)
            opt.AddAllowedClass(GetType(MText), False)
            Dim res As PromptEntityResult = ed.GetEntity(opt)
            If res.Status = PromptStatus.Cancel Then Exit Do
            If res.Status <> PromptStatus.OK Then Continue Do

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim ent As Entity = CType(tr.GetObject(res.ObjectId, OpenMode.ForWrite), Entity)

                Dim textLayer As String = LAYER_PREFIX & textType
                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, textLayer, 7)
                ent.LayerId = layerId
                ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)

                XDataHelper.EnsureRegApp(db, tr, XDATA_APP)
                Dim vals() As TypedValue = {
                    New TypedValue(DxfCode.ExtendedDataAsciiString, "TYPE=" & textType)}
                XDataHelper.Write(ent, XDATA_APP, vals)

                tr.Commit()
            End Using

            markedCount += 1
            ed.WriteMessage(vbLf & prefix_name & "已连续标注" & markedCount.ToString() & "个文字为" & textType & "，图层 " & LAYER_PREFIX & textType & "。")
        Loop
        If markedCount > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "标注完成：共标注" & markedCount.ToString() & "个文字为" & textType & "。")
        End If
    End Sub

End Class
