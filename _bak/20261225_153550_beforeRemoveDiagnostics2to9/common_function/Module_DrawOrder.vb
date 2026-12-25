Imports ZwSoft.ZwCAD.DatabaseServices

''' <summary>
''' 实体绘图顺序助手：把指定实体在所属块内移到最上层（最后绘制，压在其他实体之上）。
''' </summary>
Public Module DrawOrderHelper

    ''' <summary>把实体在所属块内的绘图顺序置顶。实体为空或所在块无绘图顺序表时直接返回。</summary>
    Public Sub BringToTop(tr As Transaction, btr As BlockTableRecord, entId As ObjectId)
        If entId.IsNull OrElse btr Is Nothing Then Return
        If btr.DrawOrderTableId.IsNull Then Return
        Dim dot As DrawOrderTable = CType(tr.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite), DrawOrderTable)
        Dim ids As New ObjectIdCollection(New ObjectId() {entId})
        dot.MoveToTop(ids)
    End Sub

End Module
