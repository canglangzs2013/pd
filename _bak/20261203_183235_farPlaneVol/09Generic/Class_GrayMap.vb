Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 地形图一键置灰命令：graymap。
''' 确认后提示输入置灰色号（默认 253，范围 0-256：0=随块、256=随层、1-255=ACI 索引色），
''' 把所有图层默认色改为该色，所有对象颜色改为随层（含块定义内对象、文字等）；
''' DGX 图层线宽设为 0，DGX 层对象线宽改为随层。
''' </summary>
Public Class Class_GrayMap

    Private Const DGX_LAYER As String = "DGX"
    Private Const DEFAULT_ACI As Short = 253
    Private Const ACI_MIN As Integer = 0
    Private Const ACI_MAX As Integer = 256

    <CommandMethod("graymap")>
    Public Sub SetTerrainGray()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "地形图一键置灰 graymap")

        If Not PromptHelper.GetYesNo(ed, "是否把当前图纸设置为灰色") Then
            ed.WriteMessage(vbLf & "已取消。")
            Return
        End If

        Dim aci As Integer = PromptHelper.GetInteger(ed, "置灰色号(0=随块,256=随层,1-255=索引色)",
                                                     DEFAULT_ACI, ACI_MIN, ACI_MAX)
        Dim grayColor As Color = BuildAciColor(aci)

        Dim layerCount As Integer = 0
        Dim entCount As Integer = 0

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            ' 1. 所有图层默认色改为指定色号
            Dim lt As LayerTable = tr.GetObject(db.LayerTableId, OpenMode.ForRead)
            For Each layerId As ObjectId In lt
                Dim rec As LayerTableRecord = tr.GetObject(layerId, OpenMode.ForWrite)
                rec.Color = grayColor
                layerCount += 1
            Next

            ' 2. DGX 图层线宽设为 0
            If lt.Has(DGX_LAYER) Then
                Dim dgxRec As LayerTableRecord = tr.GetObject(lt(DGX_LAYER), OpenMode.ForWrite)
                dgxRec.LineWeight = LineWeight.LineWeight000
            End If

            ' 3. 遍历所有块定义与图纸空间中的对象：颜色随层；DGX 层对象线宽随层
            Dim bt As BlockTable = tr.GetObject(db.BlockTableId, OpenMode.ForRead)
            For Each blockId As ObjectId In bt
                Dim btr As BlockTableRecord = tr.GetObject(blockId, OpenMode.ForRead)
                For Each entId As ObjectId In btr
                    Dim ent As Entity = tr.GetObject(entId, OpenMode.ForWrite)
                    ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
                    If String.Equals(ent.Layer, DGX_LAYER, StringComparison.OrdinalIgnoreCase) Then
                        ent.LineWeight = LineWeight.ByLayer
                    End If
                    entCount += 1
                Next
            Next

            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "置灰完成（色号 " & aci & "）：图层 " & layerCount & " 个，对象 " & entCount & " 个。")
    End Sub

    ''' <summary>按 ACI 号构造颜色：0=随块、256=随层、1-255=索引色。</summary>
    Private Shared Function BuildAciColor(aci As Integer) As Color
        If aci = 256 Then Return Color.FromColorIndex(ColorMethod.ByLayer, 256)
        If aci = 0 Then Return Color.FromColorIndex(ColorMethod.ByBlock, 0)
        Return Color.FromColorIndex(ColorMethod.ByAci, CShort(aci))
    End Function

End Class
