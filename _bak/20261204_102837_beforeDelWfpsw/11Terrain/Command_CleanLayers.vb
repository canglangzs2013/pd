Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 非地形图层清理命令：clrlyr。
''' 删除除 GCD（高程点）、DGX（等高线）以外图层上的全部对象（含 0、Defpoints 上的对象）；
''' 图层删除时保留 0、Defpoints、GCD、DGX（系统层与地形层均不删图层本身）。执行前提示用户确认，回车默认 N。
''' </summary>
Public Class Command_CleanLayers

    Private Const LAYER_GCD As String = "GCD"
    Private Const LAYER_DGX As String = "DGX"
    Private Const LAYER_DEFPOINTS As String = "Defpoints"

    <CommandMethod("clrlyr")>
    Public Sub CleanNonTerrainLayers()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "清理非地形图层 clrlyr")

        ' 1. 只读遍历当前空间，收集待删除对象与涉及图层名
        Dim toErase As New List(Of ObjectId)()
        Dim dropLayers As New SortedSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead), BlockTableRecord)
            For Each oid As ObjectId In btr
                Try
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing Then Continue For
                    If Not IsObjectProtected(ent.Layer) Then
                        toErase.Add(oid)
                        dropLayers.Add(ent.Layer)
                    End If
                Catch
                End Try
            Next
            tr.Commit()
        End Using

        If toErase.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "除 GCD / DGX 外无需清理的对象。")
            Return
        End If

        ed.WriteMessage(vbLf & prefix_name & "将删除非地形对象 " & toErase.Count & " 个，涉及图层 " &
                        dropLayers.Count & " 个：" & String.Join("、", dropLayers))
        If Not PromptHelper.GetYesNo(ed, "确认删除上述图层及其全部对象") Then
            ed.WriteMessage(vbLf & "已取消。")
            Return
        End If

        ' 2. 删除收集到的对象，逐条容错，单个失败跳过不中断
        Dim erased As Integer = 0
        Dim failed As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            For Each oid As ObjectId In toErase
                Try
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForWrite), Entity)
                    If ent IsNot Nothing Then
                        ent.Erase()
                        erased += 1
                    End If
                Catch
                    failed += 1
                End Try
            Next
            tr.Commit()
        End Using

        ' 3. 清理残留空图层；仍被引用或非空的图层删除失败，跳过计数
        Dim droppedLayers As Integer = 0
        Dim layerFailed As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim lt As LayerTable = CType(tr.GetObject(db.LayerTableId, OpenMode.ForRead), LayerTable)
            For Each layerId As ObjectId In lt
                Try
                    Dim rec As LayerTableRecord = CType(tr.GetObject(layerId, OpenMode.ForWrite), LayerTableRecord)
                    If IsLayerProtected(rec.Name) Then Continue For
                    rec.Erase()
                    droppedLayers += 1
                Catch
                    layerFailed += 1
                End Try
            Next
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "清理完成：删除对象 " & erased & " 个，删除空图层 " & droppedLayers & " 个。")
        If failed > 0 OrElse layerFailed > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "提示：" & (failed + layerFailed) & " 项处理失败，已跳过（未影响其余对象）。")
        End If
    End Sub

    ''' <summary>图层保护（不删除图层本身）：0、Defpoints 系统层 + GCD、DGX 地形层。</summary>
    Private Shared Function IsLayerProtected(layerName As String) As Boolean
        If String.Equals(layerName, "0", StringComparison.OrdinalIgnoreCase) Then Return True
        If String.Equals(layerName, LAYER_DEFPOINTS, StringComparison.OrdinalIgnoreCase) Then Return True
        If IsObjectProtected(layerName) Then Return True
        Return False
    End Function

    ''' <summary>对象保护（层上实体不删除）：仅地形图层 GCD、DGX；0、Defpoints 上的对象照常清理。</summary>
    Private Shared Function IsObjectProtected(layerName As String) As Boolean
        If String.Equals(layerName, LAYER_GCD, StringComparison.OrdinalIgnoreCase) Then Return True
        If String.Equals(layerName, LAYER_DGX, StringComparison.OrdinalIgnoreCase) Then Return True
        Return False
    End Function

End Class
