Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 批量加文字遮罩命令：txtmsk。
''' 需先选择单行文字或多行文字，执行后为每个所选文字生成矩形遮罩（擦除对象），
''' 遮罩放在 HW_文字遮罩 图层、颜色随层（新建图层默认白色）。
''' 绘图顺序统一整理为：所选文字置顶 → 文字遮罩居中间 → 其余对象置底。
''' 每个文字直接生成一个独立擦除对象，不建图块。
''' </summary>
Public Class Command_TextMask

    Private Const MASK_LAYER As String = "HW_文字遮罩"
    Private Const MASK_PAD_RATIO As Double = 0.05
    Private Shared _pendingIds As New List(Of ObjectId)()

    ''' <summary>工具箱按钮点击时先暂存预选对象，避免面板激活导致预选集丢失。</summary>
    Public Shared Sub CaptureImpliedSelection(doc As Document)
        _pendingIds.Clear()
        Try
            AddSelectionIds(doc.Editor.SelectImplied(), _pendingIds)
        Catch
        End Try
    End Sub

    <CommandMethod("TXTMSK")>
    Public Sub AddTextMasks()
        Dim doc As Document = ZwApp.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        Try
            Dim selectedIds As New List(Of ObjectId)()
            Try
                AddSelectionIds(ed.SelectImplied(), selectedIds)
            Catch
            End Try
            If selectedIds.Count = 0 AndAlso _pendingIds.Count > 0 Then selectedIds.AddRange(_pendingIds)
            _pendingIds.Clear()
            If selectedIds.Count = 0 Then
                Try
                    Dim flt As New SelectionFilter(New TypedValue() {
                        New TypedValue(CInt(DxfCode.Start), "TEXT,MTEXT")
                    })
                    AddSelectionIds(ed.GetSelection(flt), selectedIds)
                Catch
                End Try
            End If
            If selectedIds.Count = 0 Then
                ed.WriteMessage(vbLf & "请先选择需要加遮罩的文字或多行文字，再执行命令。")
                Return
            End If

            HideWipeoutFrame(ed)
            Try
                IO.File.WriteAllText(IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "txtmsk_debug.log"), "")
            Catch
            End Try
            Dim textCount As Integer = 0
            Dim mtextCount As Integer = 0
            Dim failedCount As Integer = 0
            Using tr As Transaction = doc.Database.TransactionManager.StartTransaction()
                Dim layerId As ObjectId = TextHelper.EnsureLayer(doc.Database, tr, MASK_LAYER, 7)
                Dim rectsByOwner As New Dictionary(Of ObjectId, List(Of Double()))()
                Dim textsByOwner As New Dictionary(Of ObjectId, List(Of ObjectId))()
                For Each oid As ObjectId In selectedIds
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead, False), Entity)
                    If ent Is Nothing Then Continue For
                    If Not (TypeOf ent Is DBText OrElse TypeOf ent Is MText) Then Continue For
                    Dim rect As Double() = GetMaskRect(ent)
                    If rect Is Nothing Then
                        failedCount += 1
                        Continue For
                    End If
                    If TypeOf ent Is DBText Then
                        textCount += 1
                    Else
                        mtextCount += 1
                    End If
                    GetRectList(rectsByOwner, ent.OwnerId).Add(rect)
                    GetIdList(textsByOwner, ent.OwnerId).Add(ent.ObjectId)
                Next
                For Each kv As KeyValuePair(Of ObjectId, List(Of Double())) In rectsByOwner
                    Dim maskIds As List(Of ObjectId) = CreateMaskWipeouts(tr, kv.Key, kv.Value, layerId)
                    If maskIds.Count > 0 Then ApplyDrawOrder(tr, kv.Key, textsByOwner(kv.Key), layerId)
                Next
                If textCount + mtextCount > 0 Then tr.Commit()
            End Using

            ed.SetImpliedSelection(New ObjectId() {})
            If textCount + mtextCount = 0 Then
                ed.WriteMessage(vbLf & "所选对象中没有可加遮罩的单行文字或多行文字。")
                Return
            End If
            Dim parts As New List(Of String)()
            If textCount > 0 Then parts.Add(textCount.ToString() & " 个文字")
            If mtextCount > 0 Then parts.Add(mtextCount.ToString() & " 个多行文字")
            Dim msg As String = "已为 " & String.Join("、", parts) & " 添加遮罩"
            If failedCount > 0 Then msg &= "，跳过 " & failedCount.ToString() & " 个异常文字"
            ed.WriteMessage(vbLf & msg)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "批量加文字遮罩出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>取文字外扩后的矩形范围（minX,minY,maxX,maxY）；异常返回 Nothing。</summary>
    Private Shared Function GetMaskRect(ent As Entity) As Double()
        Dim minX As Double, minY As Double, maxX As Double, maxY As Double
        Dim used As Boolean = False
        If TypeOf ent Is MText Then
            used = TryGetMTextRect(DirectCast(ent, MText), minX, minY, maxX, maxY)
        ElseIf TypeOf ent Is DBText Then
            Dim dt As DBText = DirectCast(ent, DBText)
            used = TryGetDBTextBounds(dt, minX, minY, maxX, maxY)
            If Not used Then used = TryGetDBTextRect(dt, minX, minY, maxX, maxY)
        End If
        If Not used Then
            Try
                Dim bnd As Nullable(Of Extents3d) = ent.Bounds
                If bnd.HasValue Then
                    Dim e As Extents3d = bnd.Value
                    minX = e.MinPoint.X : minY = e.MinPoint.Y
                    maxX = e.MaxPoint.X : maxY = e.MaxPoint.Y
                    used = (maxX > minX AndAlso maxY > minY)
                End If
            Catch
            End Try
        End If
        If Not used Then
            Dim ext As Extents3d
            Try
                ext = ent.GeometricExtents
            Catch
                Return Nothing
            End Try
            minX = ext.MinPoint.X : minY = ext.MinPoint.Y
            maxX = ext.MaxPoint.X : maxY = ext.MaxPoint.Y
        End If
        Dim w As Double = maxX - minX
        Dim h As Double = maxY - minY
        If w <= 0 OrElse h <= 0 Then Return Nothing
        Dim pad As Double = Math.Min(w, h) * MASK_PAD_RATIO
        Return New Double() {minX - pad, minY - pad, maxX + pad, maxY + pad}
    End Function

    ''' <summary>取单行文字的真实 Bounds，并用字数和字高做异常值校验，避免宽度被撑得离谱。</summary>
    Private Shared Function TryGetDBTextBounds(dt As DBText, ByRef minX As Double, ByRef minY As Double,
                                               ByRef maxX As Double, ByRef maxY As Double) As Boolean
        Try
            Dim bnd As Nullable(Of Extents3d) = dt.Bounds
            If Not bnd.HasValue Then Return False
            Dim e As Extents3d = bnd.Value
            minX = e.MinPoint.X : minY = e.MinPoint.Y
            maxX = e.MaxPoint.X : maxY = e.MaxPoint.Y
            Dim w As Double = maxX - minX, h As Double = maxY - minY
            If w <= 0 OrElse h <= 0 Then Return False
            Dim th As Double = Math.Max(dt.Height, 0.001)
            Dim wf As Double = Math.Max(Math.Abs(dt.WidthFactor), 0.01)
            Dim charW As Double = 0
            For Each c As Char In If(dt.TextString, "")
                charW += If(AscW(c) >= &H2E80, 1.0, 0.62)
            Next
            Dim expected As Double = Math.Max(charW * th * wf, th) + th * 2.0
            If Math.Max(w, h) > expected * 4.0 + th * 10.0 Then Return False
            Return True
        Catch
            Return False
        End Try
    End Function

    ''' <summary>单行文字 Bounds 异常时按字高、字数、宽度因子、对齐方式和旋转角估算范围。</summary>
    Private Shared Function TryGetDBTextRect(dt As DBText, ByRef minX As Double, ByRef minY As Double,
                                             ByRef maxX As Double, ByRef maxY As Double) As Boolean
        Dim txt As String = If(dt.TextString, "")
        Dim th As Double = dt.Height
        If txt.Length = 0 OrElse th <= 0 Then Return False
        Dim wf As Double = Math.Max(Math.Abs(dt.WidthFactor), 0.01)
        Dim totalW As Double = 0
        For Each c As Char In txt
            totalW += If(AscW(c) >= &H2E80, th, th * 0.62) * wf
        Next
        If totalW <= 0 Then Return False
        Dim boxH As Double = th * 1.35
        Dim anchor As Point3d = If(dt.IsDefaultAlignment, dt.Position, dt.AlignmentPoint)
        Dim x0 As Double = 0
        If Not dt.IsDefaultAlignment Then
            Dim hm As Integer = CInt(dt.HorizontalMode)
            If hm = 1 OrElse hm = 4 Then
                x0 = -totalW * 0.5
            ElseIf hm = 2 Then
                x0 = -totalW
            End If
        End If
        Dim y0 As Double = -th * 0.25
        If Not dt.IsDefaultAlignment Then
            Dim vm As Integer = CInt(dt.VerticalMode)
            If vm = 2 Then
                y0 = -boxH * 0.5
            ElseIf vm = 3 Then
                y0 = -boxH
            ElseIf vm = 1 Then
                y0 = 0
            End If
        End If
        Dim rot As Double = dt.Rotation
        Dim cs As Double = Math.Cos(rot), sn As Double = Math.Sin(rot)
        Dim lx As Double() = {x0, x0 + totalW, x0 + totalW, x0}
        Dim ly As Double() = {y0, y0, y0 + boxH, y0 + boxH}
        minX = Double.MaxValue : minY = Double.MaxValue
        maxX = Double.MinValue : maxY = Double.MinValue
        For i As Integer = 0 To 3
            Dim px As Double = anchor.X + lx(i) * cs - ly(i) * sn
            Dim py As Double = anchor.Y + lx(i) * sn + ly(i) * cs
            If px < minX Then minX = px
            If px > maxX Then maxX = px
            If py < minY Then minY = py
            If py > maxY Then maxY = py
        Next
        Return maxX > minX AndAlso maxY > minY
    End Function

    ''' <summary>按多行文字的实际宽高、插入点、对齐方式和旋转角计算其真实范围。</summary>
    Private Shared Function TryGetMTextRect(mt As MText, ByRef minX As Double, ByRef minY As Double,
                                            ByRef maxX As Double, ByRef maxY As Double) As Boolean
        Dim aw As Double = 0, ah As Double = 0
        Try
            aw = mt.ActualWidth
            ah = mt.ActualHeight
        Catch
        End Try
        If aw <= 0 OrElse ah <= 0 Then Return False

        Dim attach As Integer = CInt(mt.Attachment)
        Dim hAlign As Integer = (attach - 1) Mod 3
        Dim vRow As Integer = (attach - 1) \ 3
        Dim x0 As Double = 0
        If hAlign = 1 Then x0 = -aw * 0.5 Else If hAlign = 2 Then x0 = -aw
        Dim y0 As Double = 0
        If vRow = 0 Then y0 = -ah Else If vRow = 1 Then y0 = -ah * 0.5

        Dim loc As Point3d = mt.Location
        Dim rot As Double = mt.Rotation
        Dim cs As Double = Math.Cos(rot), sn As Double = Math.Sin(rot)
        Dim lx As Double() = {x0, x0 + aw, x0 + aw, x0}
        Dim ly As Double() = {y0, y0, y0 + ah, y0 + ah}
        minX = Double.MaxValue : minY = Double.MaxValue
        maxX = Double.MinValue : maxY = Double.MinValue
        For i As Integer = 0 To 3
            Dim px As Double = loc.X + lx(i) * cs - ly(i) * sn
            Dim py As Double = loc.Y + lx(i) * sn + ly(i) * cs
            If px < minX Then minX = px
            If px > maxX Then maxX = px
            If py < minY Then minY = py
            If py > maxY Then maxY = py
        Next
        Return maxX > minX AndAlso maxY > minY
    End Function

    ''' <summary>每个文字直接生成一个独立擦除对象（不建块）。</summary>
    Private Shared Function CreateMaskWipeouts(tr As Transaction, ownerId As ObjectId,
                                               rects As List(Of Double()), layerId As ObjectId) As List(Of ObjectId)
        Dim ids As New List(Of ObjectId)()
        If rects Is Nothing OrElse rects.Count = 0 Then Return ids
        Dim owner As BlockTableRecord = TryCast(tr.GetObject(ownerId, OpenMode.ForWrite), BlockTableRecord)
        If owner Is Nothing Then Return ids
        For Each r As Double() In rects
            Dim w As Double = r(2) - r(0), h As Double = r(3) - r(1)
            If w <= 0 OrElse h <= 0 Then Continue For
            ' ZWCAD 的擦除对象只能等比缩放，且 SetFrom 会把矩形按最长边变成正方形；
            ' 先用单位正方形建遮罩，等比放大到 max(宽,高) 的正方形覆盖目标矩形，再用像素空间裁剪边界裁成实际文字矩形
            Dim side As Double = Math.Max(w, h)
            Dim pts As New Point2dCollection()
            pts.Add(New Point2d(0.0, 0.0))
            pts.Add(New Point2d(1.0, 0.0))
            pts.Add(New Point2d(1.0, 1.0))
            pts.Add(New Point2d(0.0, 1.0))
            Dim wipe As New Wipeout()
            wipe.SetFrom(pts, Vector3d.ZAxis)
            wipe.TransformBy(Matrix3d.Scaling(side, Point3d.Origin))
            wipe.TransformBy(Matrix3d.Displacement(New Vector3d(r(0), r(1), 0.0)))
            Dim inv As Matrix3d = wipe.PixelToModelTransform.Inverse()
            Dim corners As Point3d() = {
                New Point3d(r(0), r(1), 0.0),
                New Point3d(r(2), r(1), 0.0),
                New Point3d(r(2), r(3), 0.0),
                New Point3d(r(0), r(3), 0.0),
                New Point3d(r(0), r(1), 0.0)
            }
            Dim clip As New Point2dCollection()
            For Each cp As Point3d In corners
                Dim pp As Point3d = cp.TransformBy(inv)
                clip.Add(New Point2d(pp.X, pp.Y))
            Next
            wipe.SetClipBoundary(ClipBoundaryType.Poly, clip)
            wipe.IsClipped = True
            wipe.LayerId = layerId
            wipe.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
            owner.AppendEntity(wipe)
            tr.AddNewlyCreatedDBObject(wipe, True)
            LogBadWipeout(wipe, r)
            ids.Add(wipe.ObjectId)
        Next
        Return ids
    End Function

    ''' <summary>临时诊断：记录生成后范围与目标矩形不一致的擦除对象。</summary>
    Private Shared Sub LogBadWipeout(wipe As Wipeout, r As Double())
        Try
            Dim g As Extents3d = wipe.GeometricExtents
            Dim tw As Double = r(2) - r(0), th As Double = r(3) - r(1)
            Dim gw As Double = g.MaxPoint.X - g.MinPoint.X, gh As Double = g.MaxPoint.Y - g.MinPoint.Y
            If Math.Abs(gw - tw) <= Math.Max(tw * 0.5, 1.0E-6) AndAlso
               Math.Abs(gh - th) <= Math.Max(th * 0.5, 1.0E-6) AndAlso
               Math.Abs(g.MinPoint.X - r(0)) <= Math.Max(tw * 0.5, 1.0E-6) AndAlso
               Math.Abs(g.MinPoint.Y - r(1)) <= Math.Max(th * 0.5, 1.0E-6) Then Return
            Dim line As String = "BAD handle=" & wipe.Handle.ToString() &
                                 " target=" & r(0).ToString("0.###") & "," & r(1).ToString("0.###") & "," &
                                 r(2).ToString("0.###") & "," & r(3).ToString("0.###") &
                                 " geom=" & g.MinPoint.X.ToString("0.###") & "," & g.MinPoint.Y.ToString("0.###") & "," &
                                 g.MaxPoint.X.ToString("0.###") & "," & g.MaxPoint.Y.ToString("0.###") & vbCrLf
            IO.File.AppendAllText(IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "txtmsk_debug.log"),
                                  line, System.Text.Encoding.UTF8)
        Catch
        End Try
    End Sub

    ''' <summary>按所有者空间分组收集对象 Id。</summary>
    Private Shared Function GetIdList(map As Dictionary(Of ObjectId, List(Of ObjectId)), ownerId As ObjectId) As List(Of ObjectId)
        Dim list As List(Of ObjectId) = Nothing
        If Not map.TryGetValue(ownerId, list) Then
            list = New List(Of ObjectId)()
            map(ownerId) = list
        End If
        Return list
    End Function

    ''' <summary>按所有者空间分组收集遮罩矩形（每 4 个 Double 一个矩形）。</summary>
    Private Shared Function GetRectList(map As Dictionary(Of ObjectId, List(Of Double())), ownerId As ObjectId) As List(Of Double())
        Dim list As List(Of Double()) = Nothing
        If Not map.TryGetValue(ownerId, list) Then
            list = New List(Of Double())()
            map(ownerId) = list
        End If
        Return list
    End Function

    ''' <summary>整理绘图顺序：其余对象置底，所有遮罩块保留在中间，所选文字置顶。</summary>
    Private Shared Sub ApplyDrawOrder(tr As Transaction, ownerId As ObjectId, textIds As List(Of ObjectId), maskLayerId As ObjectId)
        Dim owner As BlockTableRecord = TryCast(tr.GetObject(ownerId, OpenMode.ForRead), BlockTableRecord)
        If owner Is Nothing OrElse owner.DrawOrderTableId.IsNull Then Return
        Dim dot As DrawOrderTable = DirectCast(tr.GetObject(owner.DrawOrderTableId, OpenMode.ForWrite), DrawOrderTable)
        Dim textSet As New HashSet(Of ObjectId)(textIds)
        Dim others As New ObjectIdCollection()
        For Each id As ObjectId In owner
            If textSet.Contains(id) Then Continue For
            Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead, False), Entity)
            If ent Is Nothing Then Continue For
            If ent.LayerId = maskLayerId Then Continue For
            others.Add(id)
        Next
        If others.Count > 0 Then dot.MoveToBottom(others)
        dot.MoveToTop(New ObjectIdCollection(textIds.ToArray()))
    End Sub

    Private Shared Sub AddSelectionIds(ps As PromptSelectionResult, ids As List(Of ObjectId))
        If ps Is Nothing OrElse ps.Status <> PromptStatus.OK OrElse ps.Value Is Nothing Then Return
        For Each so As SelectedObject In ps.Value
            ids.Add(so.ObjectId)
        Next
    End Sub

    ''' <summary>关掉遮罩边框：WIPEOUTFRAME=0（不显示不打印）。</summary>
    Private Shared Sub HideWipeoutFrame(ed As Editor)
        Try
            If Convert.ToInt32(ZwApp.GetSystemVariable("WIPEOUTFRAME")) <> 0 Then
                ZwApp.SetSystemVariable("WIPEOUTFRAME", 0)
                ed.WriteMessage(vbLf & "遮罩边框已关（WIPEOUTFRAME 置 0）；要显示边框时手动改回 1。")
            End If
        Catch
        End Try
    End Sub

End Class