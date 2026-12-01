Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinview  加载地形数模（默认同名 .tin，缺失时手动选择），将 TIN 三角面写入当前图纸专用图层，
''' 由 ZWCAD 自带三维显示引擎负责着色与轨道观察；不再使用独立弹窗软件渲染。
''' 重复执行会先清除本图层上一次写入的预览面，避免叠加。
''' </summary>
Public Class Command_TinView

    ''' <summary>三维预览面所在图层（命名规范：HW_模块_对象）。</summary>
    Private Shared ReadOnly PREVIEW_LAYER As String = app_name_simple & "_数模预览_三角面"
    Private Const PREVIEW_ACI As Short = 8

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

            Dim faceCount As Integer = 0
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)

                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, PREVIEW_LAYER, PREVIEW_ACI)
                ClearLayerEntities(tr, btr, layerId)

                For Each t As TerrainTriangle In model.Triangles
                    If t.I < 0 OrElse t.J < 0 OrElse t.K < 0 OrElse
                       t.I >= model.PointCount OrElse t.J >= model.PointCount OrElse t.K >= model.PointCount Then Continue For

                    Dim face As New Face(ToPoint3d(model.Points(t.I)),
                                         ToPoint3d(model.Points(t.J)),
                                         ToPoint3d(model.Points(t.K)),
                                         True, True, True, True)
                    face.LayerId = layerId
                    btr.AppendEntity(face)
                    tr.AddNewlyCreatedDBObject(face, True)
                    faceCount += 1
                Next
                tr.Commit()
            End Using

            FitView(doc, db, ed, model)

            ed.WriteMessage(vbLf & "✅ " & prefix_name & "三维数模已写入当前图纸！")
            ed.WriteMessage(vbLf & "💡 三角面 " & faceCount & " 个，点数 " & model.PointCount & "，图层：" & PREVIEW_LAYER)
            ed.WriteMessage(vbLf & "💡 数模文件：" & model.SourcePath)
            ed.WriteMessage(vbLf & "💡 提示：拖动三维轨道(3DORBIT)可旋转观察；删除本图层实体即可移除预览面。")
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

    ''' <summary>清除指定图层在模型空间中的既有实体，避免重复预览叠加。</summary>
    Private Shared Sub ClearLayerEntities(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId)
        Dim ids As New List(Of ObjectId)()
        For Each id As ObjectId In btr
            Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForRead), Entity)
            If ent.LayerId = layerId Then ids.Add(id)
        Next
        For Each id As ObjectId In ids
            Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForWrite), Entity)
            ent.Erase()
        Next
    End Sub

    ''' <summary>切西南等轴测视角、范围缩放并切概念视觉样式；视角/命令失败不影响已写入实体。</summary>
    Private Shared Sub FitView(doc As Document, db As Database, ed As Editor, model As TerrainModel)
        Try
            Dim center As Point3d = GetModelCenter(model)
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim vtRec As ViewTableRecord = CType(tr.GetObject(db.CurrentViewportTableRecordId, OpenMode.ForWrite), ViewTableRecord)
                vtRec.ViewDirection = New Vector3d(1.0, -1.0, 1.0)
                vtRec.Target = center
                tr.Commit()
            End Using
            ed.UpdateTiledViewportsFromDatabase()
        Catch
        End Try
        Try
            doc.SendStringToExecute("ZOOM E ", True, False, True)
        Catch
        End Try
        Try
            doc.SendStringToExecute("VSCURRENT C ", True, False, True)
        Catch
        End Try
    End Sub

    ''' <summary>求数模包围盒中心，作为视口目标点。</summary>
    Private Shared Function GetModelCenter(model As TerrainModel) As Point3d
        Dim minX = Double.MaxValue : Dim maxX = Double.MinValue
        Dim minY = Double.MaxValue : Dim maxY = Double.MinValue
        Dim minZ = Double.MaxValue : Dim maxZ = Double.MinValue
        For Each p As TerrainPoint In model.Points
            If p.X < minX Then minX = p.X
            If p.X > maxX Then maxX = p.X
            If p.Y < minY Then minY = p.Y
            If p.Y > maxY Then maxY = p.Y
            If p.Z < minZ Then minZ = p.Z
            If p.Z > maxZ Then maxZ = p.Z
        Next
        Return New Point3d((minX + maxX) / 2.0, (minY + maxY) / 2.0, (minZ + maxZ) / 2.0)
    End Function

    Private Shared Function ToPoint3d(p As TerrainPoint) As Point3d
        Return New Point3d(p.X, p.Y, p.Z)
    End Function

End Class
