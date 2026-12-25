Imports System.Collections.Generic
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Colors
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 亮显图框命令：tkhl。
''' 只扫描当前空间（模型或当前布局），找出带有效 HW_TK 图框扩展属性的闭合多段线，
''' 在 HW_亮显 图层按图框尺寸绘制矩形框、两条对角线、居中打印序号，以及图框型号/打印方式标注（HW_黑体，字高为图框宽高较小值的 1/10）。
''' 黑白打印图框用红色（ACI 1），彩色打印图框用黄色（ACI 2）；横向图框型号在左上、打印方式在右上；纵向图框型号在左上、打印方式在左下。
''' 再次执行会先清除已有的亮显对象。
''' </summary>
Public Class Command_FrameHighlight

    Private Const HILITE_LAYER As String = "HW_亮显"
    Private Const TEXT_STYLE_NAME As String = "HW_黑体"

    <CommandMethod("TKHL")>
    Public Sub HighlightFrames()
        Dim doc As Document = ZwApp.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        Try
            MainFlow(doc, ed)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "亮显图框出错：" & ex.Message)
            MessageBox.Show("亮显图框出错：" & ex.Message, "亮显图框", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    <CommandMethod("TKHLOFF")>
    Public Sub ClearHighlightFrames()
        Dim doc As Document = ZwApp.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        Try
            Dim removed As Integer = 0
            Using docLock As DocumentLock = doc.LockDocument()
                Using tr As Transaction = doc.Database.TransactionManager.StartTransaction()
                    removed = RemoveHighlightEntities(doc.Database, tr)
                    tr.Commit()
                End Using
            End Using
            ed.WriteMessage(vbLf & "已关闭亮显图框，删除 " & removed.ToString() & " 个对象。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "关闭亮显图框出错：" & ex.Message)
            MessageBox.Show("关闭亮显图框出错：" & ex.Message, "关闭亮显图框", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub MainFlow(doc As Document, ed As Editor)
        Dim db As Database = doc.Database
        Dim frameCount As Integer = 0
        Using docLock As DocumentLock = doc.LockDocument()
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim space As BlockTableRecord = TryCast(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
                If space Is Nothing Then
                    ed.WriteMessage(vbLf & "未找到当前空间，退出。")
                    Return
                End If
                ' 每次亮显先清除全部已有亮显对象，避免重复叠加。
                RemoveHighlightEntities(db, tr)

                Dim layerId As ObjectId = EnsureHighlightLayer(db, tr)
                Dim styleId As ObjectId = EnsureHighlightStyle(db, tr)

                For Each oid As ObjectId In space
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing OrElse Not (TypeOf ent Is Polyline OrElse TypeOf ent Is Polyline3d) Then Continue For
                    If Not FrameHelper.IsClosedFrame(tr, ent) Then Continue For
                    Dim fd As FrameHelper.FrameData = FrameHelper.ReadFrame(ent)
                    If fd Is Nothing OrElse fd.Model = "" Then Continue For
                    Dim ext As Extents3d
                    Try
                        ext = ent.GeometricExtents
                    Catch
                        Continue For
                    End Try
                    If ext.MaxPoint.X <= ext.MinPoint.X OrElse ext.MaxPoint.Y <= ext.MinPoint.Y Then Continue For
                    DrawHighlight(space, tr, layerId, styleId, fd, ext)
                    frameCount += 1
                Next
                tr.Commit()
            End Using
        End Using
        ed.WriteMessage(vbLf & "亮显图框完成：当前空间共亮显 " & frameCount.ToString() & " 个图框。")
        If frameCount = 0 Then
            MessageBox.Show("当前空间没有找到带有效图框扩展属性的图框。", "亮显图框", MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
    End Sub

    ''' <summary>绘制单个亮显图框：矩形、对角线、居中打印序号和图框左上角的型号/打印样式标注，全部放 HW_亮显 图层。</summary>
    Private Shared Sub DrawHighlight(space As BlockTableRecord, tr As Transaction, layerId As ObjectId, styleId As ObjectId, fd As FrameHelper.FrameData, ext As Extents3d)
        Dim x0 As Double = ext.MinPoint.X
        Dim y0 As Double = ext.MinPoint.Y
        Dim x1 As Double = ext.MaxPoint.X
        Dim y1 As Double = ext.MaxPoint.Y
        Dim z As Double = ext.MinPoint.Z
        Dim frameW As Double = x1 - x0
        Dim frameH As Double = y1 - y0
        Dim textH As Double = Math.Min(frameW, frameH) * 0.1
        Dim seqH As Double = Math.Min(frameW, frameH) * 0.5
        Dim aci As Short = If(fd.Style = FrameHelper.StyleColor, CShort(2), CShort(1))
        Dim color As Color = Color.FromColorIndex(ColorMethod.ByAci, aci)

        Dim rect As New Polyline()
        rect.AddVertexAt(0, New Point2d(x0, y0), 0, 0, 0)
        rect.AddVertexAt(1, New Point2d(x1, y0), 0, 0, 0)
        rect.AddVertexAt(2, New Point2d(x1, y1), 0, 0, 0)
        rect.AddVertexAt(3, New Point2d(x0, y1), 0, 0, 0)
        rect.Closed = True
        rect.Elevation = z
        rect.LayerId = layerId
        rect.Color = color
        space.AppendEntity(rect)
        tr.AddNewlyCreatedDBObject(rect, True)

        Dim diag1 As New Line(New Point3d(x0, y0, z), New Point3d(x1, y1, z))
        diag1.LayerId = layerId
        diag1.Color = color
        space.AppendEntity(diag1)
        tr.AddNewlyCreatedDBObject(diag1, True)

        Dim diag2 As New Line(New Point3d(x0, y1, z), New Point3d(x1, y0, z))
        diag2.LayerId = layerId
        diag2.Color = color
        space.AppendEntity(diag2)
        tr.AddNewlyCreatedDBObject(diag2, True)

        Dim label As String = If(String.IsNullOrWhiteSpace(fd.Seq), "?", fd.Seq.Trim())
        Dim center As New Point3d((x0 + x1) / 2.0, (y0 + y1) / 2.0, z)
        AddHighlightText(space, tr, layerId, styleId, color, label, seqH,
                         TextHorizontalMode.TextCenter, TextVerticalMode.TextVerticalMid, center)

        Dim margin As Double = Math.Min(frameW, frameH) * 0.02
        Dim topLeft As New Point3d(x0 + margin, y1 - margin, z)
        AddHighlightText(space, tr, layerId, styleId, color, fd.Model, textH,
                         TextHorizontalMode.TextLeft, TextVerticalMode.TextTop, topLeft)

        If fd.Orientation = FrameHelper.OrientPortrait Then
            Dim bottomLeft As New Point3d(x0 + margin, y0 + margin, z)
            AddHighlightText(space, tr, layerId, styleId, color, fd.Style, textH,
                             TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom, bottomLeft)
        Else
            Dim topRight As New Point3d(x1 - margin, y1 - margin, z)
            AddHighlightText(space, tr, layerId, styleId, color, fd.Style, textH,
                             TextHorizontalMode.TextRight, TextVerticalMode.TextTop, topRight)
        End If
    End Sub

    ''' <summary>在亮显图层创建单行文字，按指定对齐方式与锚点定位。</summary>
    Private Shared Sub AddHighlightText(space As BlockTableRecord, tr As Transaction, layerId As ObjectId, styleId As ObjectId,
                                       color As Color, text As String, height As Double,
                                       hMode As TextHorizontalMode, vMode As TextVerticalMode, anchor As Point3d)
        Dim txt As New DBText()
        txt.TextString = text
        txt.Height = height
        txt.WidthFactor = 1.0
        txt.HorizontalMode = hMode
        txt.VerticalMode = vMode
        txt.Position = anchor
        txt.AlignmentPoint = anchor
        txt.TextStyleId = styleId
        txt.LayerId = layerId
        txt.Color = color
        space.AppendEntity(txt)
        tr.AddNewlyCreatedDBObject(txt, True)
    End Sub

    ''' <summary>删除全部布局空间（含模型空间）中位于 HW_亮显 图层的对象，返回删除数量。</summary>
    Private Shared Function RemoveHighlightEntities(db As Database, tr As Transaction) As Integer
        Dim removed As Integer = 0
        Dim layerId As ObjectId = ObjectId.Null
        Dim lt As LayerTable = TryCast(tr.GetObject(db.LayerTableId, OpenMode.ForRead), LayerTable)
        If lt IsNot Nothing AndAlso lt.Has(HILITE_LAYER) Then layerId = lt(HILITE_LAYER)

        Dim bt As BlockTable = TryCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        If bt Is Nothing Then Return 0
        For Each bid As ObjectId In bt
            Dim btr As BlockTableRecord = TryCast(tr.GetObject(bid, OpenMode.ForRead), BlockTableRecord)
            If btr Is Nothing OrElse Not btr.IsLayout Then Continue For
            Dim hitIds As New List(Of ObjectId)()
            For Each oid As ObjectId In btr
                Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                If ent Is Nothing Then Continue For
                Dim onLayer As Boolean = If(layerId <> ObjectId.Null, ent.LayerId = layerId,
                                             String.Equals(ent.Layer, HILITE_LAYER, StringComparison.OrdinalIgnoreCase))
                If onLayer Then hitIds.Add(oid)
            Next
            If hitIds.Count > 0 Then
                If Not btr.IsWriteEnabled Then btr.UpgradeOpen()
                For Each oid As ObjectId In hitIds
                    Dim entW As Entity = TryCast(tr.GetObject(oid, OpenMode.ForWrite), Entity)
                    If entW IsNot Nothing Then
                        entW.Erase()
                        removed += 1
                    End If
                Next
            End If
        Next
        Return removed
    End Function

    ''' <summary>确保 HW_亮显 图层存在（红色、不参与打印）。</summary>
    Private Shared Function EnsureHighlightLayer(db As Database, tr As Transaction) As ObjectId
        Dim lt As LayerTable = CType(tr.GetObject(db.LayerTableId, OpenMode.ForRead), LayerTable)
        If lt.Has(HILITE_LAYER) Then Return lt(HILITE_LAYER)
        lt.UpgradeOpen()
        Dim rec As New LayerTableRecord()
        rec.Name = HILITE_LAYER
        rec.Color = Color.FromColorIndex(ColorMethod.ByAci, CShort(1))
        rec.IsPlottable = False
        lt.Add(rec)
        tr.AddNewlyCreatedDBObject(rec, True)
        Return lt(HILITE_LAYER)
    End Function

    ''' <summary>确保 HW_黑体 文字样式存在（黑体、宽因子 1）。</summary>
    Private Shared Function EnsureHighlightStyle(db As Database, tr As Transaction) As ObjectId
        Dim tt As TextStyleTable = CType(tr.GetObject(db.TextStyleTableId, OpenMode.ForRead), TextStyleTable)
        If tt.Has(TEXT_STYLE_NAME) Then Return tt(TEXT_STYLE_NAME)
        tt.UpgradeOpen()
        Dim cs As Integer = 134, pf As Integer = 0
        Try
            Dim fd As ZwSoft.ZwCAD.GraphicsInterface.FontDescriptor =
                CType(tr.GetObject(db.TextStyle, OpenMode.ForRead), TextStyleTableRecord).Font
            cs = fd.CharacterSet
            pf = fd.PitchAndFamily
        Catch
        End Try
        Dim rec As New TextStyleTableRecord()
        rec.Name = TEXT_STYLE_NAME
        rec.BigFontFileName = ""
        rec.XScale = 1.0
        rec.Font = New ZwSoft.ZwCAD.GraphicsInterface.FontDescriptor("黑体", False, False, cs, pf)
        tt.Add(rec)
        tr.AddNewlyCreatedDBObject(rec, True)
        Return tt(TEXT_STYLE_NAME)
    End Function

End Class