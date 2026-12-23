Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 地形图裁切命令：clipmap。
''' 选择一条边界多段线（首尾相连即可，不要求闭合，支持轻量/二维/三维多段线）作为边界，清理边界外对象：
''' 块参照 / 文字 / 点 / 属性按定位点判断；直线、多段线逐段与边界求交，只保留内侧段；
''' 圆弧 / 圆 / 椭圆及其他对象按中心（包围盒中心）判断。
''' 边界自身保留，仅处理模型空间顶级对象。
''' </summary>
Public Class Class_ClipMap

    <CommandMethod("clipmap")>
    Public Sub ClipTerrain()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "地形图裁切 clipmap")

        ' 1. 选择边界多段线（首尾相连即可，不要求闭合）
        Dim boundaryId As ObjectId
        If Not SelectBoundary(ed, boundaryId) Then Return

        Dim polygon As List(Of Point2d)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = TryCast(tr.GetObject(boundaryId, OpenMode.ForRead), Entity)
            polygon = ReadBoundaryPolygon(ent)
            If polygon.Count < 3 Then
                ed.WriteMessage(vbLf & prefix_name & "边界不是有效多段线，命令退出。")
                Return
            End If
            tr.Commit()
        End Using

        ' 2. 只读遍历，分类收集待删除 / 待裁断对象
        Dim toErase As New List(Of ObjectId)()
        Dim toTrimLine As New List(Of ObjectId)()
        Dim toTrimPoly As New List(Of ObjectId)()
        Dim toTrimHatch As New List(Of ObjectId)()
        Dim examined As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead), BlockTableRecord)
            For Each oid As ObjectId In btr
                If oid = boundaryId Then Continue For
                Try
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing Then Continue For
                    examined += 1
                    Classify(ent, polygon, toErase, toTrimLine, toTrimPoly, toTrimHatch)
                Catch
                End Try
            Next
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "共检查对象 " & examined & " 个：将删除 " & toErase.Count &
                        " 个，裁断直线 " & toTrimLine.Count & " 条，裁断多段线 " & toTrimPoly.Count &
                        " 条，裁断填充 " & toTrimHatch.Count & " 个。")
        If toErase.Count = 0 AndAlso toTrimLine.Count = 0 AndAlso toTrimPoly.Count = 0 AndAlso toTrimHatch.Count = 0 Then
            ed.WriteMessage(vbLf & "边界内无需清理的对象。")
            Return
        End If

        If Not PromptHelper.GetYesNo(ed, "确认删除边界外对象并裁断伸出线条、填充？") Then
            ed.WriteMessage(vbLf & "已取消。")
            Return
        End If

        ' 3. 执行删除与裁断：逐条容错，单个对象失败跳过并计数，不中断整体。
        Dim erased As Integer = 0
        Dim trimmedLine As Integer = 0
        Dim trimmedPoly As Integer = 0
        Dim fragments As Integer = 0
        Dim trimmedHatch As Integer = 0
        Dim failed As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim boundary As Polyline = BoundaryCurve(tr.GetObject(boundaryId, OpenMode.ForRead))
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)

            ' 锁定图层上的对象 ForWrite 打开会抛异常：先记录并临时解锁，结束后恢复
            Dim lockedLayers As New List(Of ObjectId)()
            Dim layerTable As LayerTable = CType(tr.GetObject(db.LayerTableId, OpenMode.ForRead), LayerTable)
            For Each layerId As ObjectId In layerTable
                Dim ltr As LayerTableRecord = CType(tr.GetObject(layerId, OpenMode.ForWrite), LayerTableRecord)
                If ltr.IsLocked Then
                    lockedLayers.Add(layerId)
                    ltr.IsLocked = False
                End If
            Next

            Try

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

            For Each oid As ObjectId In toTrimLine
                Try
                    Dim line As Line = TryCast(tr.GetObject(oid, OpenMode.ForWrite), Line)
                    If line IsNot Nothing Then
                        TrimLine(line, boundary, polygon)
                        trimmedLine += 1
                    End If
                Catch
                    failed += 1
                End Try
            Next

            For Each oid As ObjectId In toTrimPoly
                Try
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForWrite), Entity)
                    If ent Is Nothing Then Continue For
                    If TypeOf ent Is Polyline Then
                        fragments += TrimPolyline(CType(ent, Polyline), boundary, polygon, btr, tr)
                        trimmedPoly += 1
                    ElseIf TypeOf ent Is Polyline2d OrElse TypeOf ent Is Polyline3d Then
                        fragments += TrimLegacyPolyline(ent, boundary, polygon, btr, tr)
                        trimmedPoly += 1
                    End If
                Catch
                    failed += 1
                End Try
            Next

            For Each oid As ObjectId In toTrimHatch
                Try
                    Dim hatch As Hatch = TryCast(tr.GetObject(oid, OpenMode.ForWrite), Hatch)
                    If hatch IsNot Nothing Then
                        If TrimHatch(hatch, polygon, btr, tr) Then trimmedHatch += 1
                    End If
                Catch
                    failed += 1
                End Try
            Next
            Finally
                ' 恢复原锁定的图层
                For Each layerId As ObjectId In lockedLayers
                    Dim ltr As LayerTableRecord = CType(tr.GetObject(layerId, OpenMode.ForWrite), LayerTableRecord)
                    ltr.IsLocked = True
                Next
            End Try

            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "裁切完成：删除 " & erased & " 个，裁断直线 " & trimmedLine &
                        " 条，裁断多段线 " & trimmedPoly & " 条（生成内侧片段 " & fragments &
                        " 段），裁断填充 " & trimmedHatch & " 个。")
        If failed > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "提示：" & failed & " 个对象处理失败，已跳过（未影响其余对象）。")
        End If
    End Sub

    ''' <summary>选择一条边界多段线（首尾相连即可，不要求闭合）作为裁切边界；ESC / 取消返回 False。</summary>
    Private Function SelectBoundary(ed As Editor, ByRef boundaryId As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "请选择作为裁切边界的多段线（首尾相连即可，支持轻量/二维/三维多段线）：")
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline2d), False)
        opt.AddAllowedClass(GetType(Polyline3d), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        boundaryId = res.ObjectId
        Return True
    End Function

    ''' <summary>读取边界多段线顶点为平面多边形。</summary>
    Private Shared Function ReadPolygon(boundary As Polyline) As List(Of Point2d)
        Dim pts As New List(Of Point2d)()
        For i As Integer = 0 To boundary.NumberOfVertices - 1
            pts.Add(boundary.GetPoint2dAt(i))
        Next
        Return pts
    End Function

    ''' <summary>边界实体转平面多边形：轻量多段线取顶点；老式二维/三维多段线取拉伸点（弧段按弦近似）。</summary>
    Private Shared Function ReadBoundaryPolygon(ent As Entity) As List(Of Point2d)
        Dim pl = TryCast(ent, Polyline)
        If pl IsNot Nothing Then Return ReadPolygon(pl)
        If ent Is Nothing Then Return New List(Of Point2d)()
        Return StretchPoints(ent)
    End Function

    ''' <summary>边界实体转用于求交的轻量多段线；老式多段线按顶点在内存中重建（弧段按弦近似）。</summary>
    Private Shared Function BoundaryCurve(ent As Entity) As Polyline
        Dim pl = TryCast(ent, Polyline)
        If pl IsNot Nothing Then Return pl
        Dim np As New Polyline()
        If ent Is Nothing Then Return np
        Dim pts = StretchPoints(ent)
        For i As Integer = 0 To pts.Count - 1
            np.AddVertexAt(i, pts(i), 0.0, 0.0, 0.0)
        Next
        Return np
    End Function

    ''' <summary>按实体类型判定归属：加入待删除或待裁断列表。</summary>
    Private Sub Classify(ent As Entity, polygon As List(Of Point2d),
                          toErase As List(Of ObjectId), toTrimLine As List(Of ObjectId),
                          toTrimPoly As List(Of ObjectId), toTrimHatch As List(Of ObjectId))
        If TypeOf ent Is BlockReference Then
            Dim blk = CType(ent, BlockReference)
            If Not InPolygon(blk.Position, polygon) Then toErase.Add(ent.ObjectId)

        ElseIf TypeOf ent Is DBText Then
            Dim t = CType(ent, DBText)
            If Not InPolygon(t.Position, polygon) Then toErase.Add(ent.ObjectId)

        ElseIf TypeOf ent Is MText Then
            Dim m = CType(ent, MText)
            If Not InPolygon(m.Location, polygon) Then toErase.Add(ent.ObjectId)

        ElseIf TypeOf ent Is DBPoint Then
            Dim p = CType(ent, DBPoint)
            If Not InPolygon(p.Position, polygon) Then toErase.Add(ent.ObjectId)

        ElseIf TypeOf ent Is AttributeReference Then
            Dim att = CType(ent, AttributeReference)
            If Not InPolygon(att.Position, polygon) Then toErase.Add(ent.ObjectId)

        ElseIf TypeOf ent Is Line Then
            Dim ln = CType(ent, Line)
            Dim startIn = InPolygon(ln.StartPoint, polygon)
            Dim endIn = InPolygon(ln.EndPoint, polygon)
            If Not startIn AndAlso Not endIn Then
                toErase.Add(ent.ObjectId)
            ElseIf startIn <> endIn Then
                toTrimLine.Add(ent.ObjectId)
            End If

        ElseIf TypeOf ent Is Polyline Then
            Dim pl = CType(ent, Polyline)
            If Not PolylineHasInside(pl, polygon) Then
                toErase.Add(ent.ObjectId)
            Else
                toTrimPoly.Add(ent.ObjectId)
            End If

        ElseIf TypeOf ent Is Polyline2d OrElse TypeOf ent Is Polyline3d Then
            If Not LegacyPolylineHasInside(ent, polygon) Then
                toErase.Add(ent.ObjectId)
            Else
                toTrimPoly.Add(ent.ObjectId)
            End If

        ElseIf TypeOf ent Is Arc Then
            Dim arc = CType(ent, Arc)
            If Not InPolygon(arc.Center, polygon) Then toErase.Add(ent.ObjectId)

        ElseIf TypeOf ent Is Circle Then
            Dim cir = CType(ent, Circle)
            If Not InPolygon(cir.Center, polygon) Then toErase.Add(ent.ObjectId)

        ElseIf TypeOf ent Is Ellipse Then
            Dim ell = CType(ent, Ellipse)
            If Not InPolygon(ell.Center, polygon) Then toErase.Add(ent.ObjectId)

        ElseIf TypeOf ent Is Hatch Then
            Dim hatch = CType(ent, Hatch)
            Dim outerPts = HatchOuterPoints(hatch)
            If outerPts.Count = 0 Then
                Dim center = BoundsCenter(ent)
                If center.HasValue AndAlso Not InPolygon(center.Value, polygon) Then toErase.Add(ent.ObjectId)
            Else
                Dim hasInside = False
                For Each p In outerPts
                    If InPolygon(p, polygon) Then hasInside = True : Exit For
                Next
                If hasInside Then toTrimHatch.Add(ent.ObjectId) Else toErase.Add(ent.ObjectId)
            End If

        ElseIf TypeOf ent Is Dimension Then
            ' 标注为复合实体不裁切：测量定义点（或文字位置）全部在外才删除，任一在内整体保留。
            If DimensionOutside(CType(ent, Dimension), polygon) Then toErase.Add(ent.ObjectId)

        Else
            ' 兜底：按几何包围盒中心判断
            Dim center = BoundsCenter(ent)
            If center.HasValue AndAlso Not InPolygon(center.Value, polygon) Then toErase.Add(ent.ObjectId)
        End If
    End Sub

    ''' <summary>标注是否整体落在边界外：线性/对齐标注取两条界线引出点，其余类型取文字位置；任一在内返回 False。</summary>
    Private Shared Function DimensionOutside(dimEnt As Dimension, polygon As List(Of Point2d)) As Boolean
        Dim pts As New List(Of Point3d)()
        Dim rot = TryCast(dimEnt, RotatedDimension)
        If rot IsNot Nothing Then
            pts.Add(rot.XLine1Point)
            pts.Add(rot.XLine2Point)
        Else
            Dim al = TryCast(dimEnt, AlignedDimension)
            If al IsNot Nothing Then
                pts.Add(al.XLine1Point)
                pts.Add(al.XLine2Point)
            Else
                pts.Add(dimEnt.TextPosition)
            End If
        End If
        For Each p In pts
            If InPolygon(p, polygon) Then Return False
        Next
        Return True
    End Function

    ''' <summary>多段线是否存在落在边界内的顶点。</summary>
    Private Shared Function PolylineHasInside(pl As Polyline, polygon As List(Of Point2d)) As Boolean
        For i As Integer = 0 To pl.NumberOfVertices - 1
            If InPolygon(pl.GetPoint3dAt(i), polygon) Then Return True
        Next
        Return False
    End Function

    ''' <summary>裁断跨边界直线：保留在内侧的一端，外侧端点替换为与边界的最近交点；交点 Z 按原线段端点标高插值。</summary>
    Private Shared Sub TrimLine(line As Line, boundary As Polyline, polygon As List(Of Point2d))
        Dim startIn = InPolygon(line.StartPoint, polygon)
        Dim endIn = InPolygon(line.EndPoint, polygon)

        Dim intersections As New Point3dCollection()
        line.IntersectWith(boundary, Intersect.ExtendThis, intersections, IntPtr.Zero, IntPtr.Zero)
        If intersections.Count = 0 Then Return

        Dim origStart = line.StartPoint
        Dim origEnd = line.EndPoint
        If Not startIn Then
            line.StartPoint = InterpolatePointZ(origStart, origEnd, NearestPoint(intersections, origEnd))
        End If
        If Not endIn Then
            line.EndPoint = InterpolatePointZ(origStart, origEnd, NearestPoint(intersections, origStart))
        End If
    End Sub

    ''' <summary>线段 a→b 上平面交点 ip 的 Z 按平面距离比例线性插值，返回保留标高的 3D 交点。</summary>
    Private Shared Function InterpolatePointZ(a As Point3d, b As Point3d, ip As Point3d) As Point3d
        Dim dx As Double = b.X - a.X
        Dim dy As Double = b.Y - a.Y
        Dim len2 As Double = dx * dx + dy * dy
        If len2 < 1.0E-9 Then Return ip
        Dim t As Double = ((ip.X - a.X) * dx + (ip.Y - a.Y) * dy) / len2
        t = Math.Min(1.0, Math.Max(0.0, t))
        Dim z As Double = a.Z + t * (b.Z - a.Z)
        Return New Point3d(ip.X, ip.Y, z)
    End Function

    ''' <summary>交点集合中距参考点最近的点。</summary>
    Private Shared Function NearestPoint(pts As Point3dCollection, reference As Point3d) As Point3d
        Dim best As Point3d = pts(0)
        Dim bestDist = reference.DistanceTo(best)
        For i As Integer = 1 To pts.Count - 1
            Dim d = reference.DistanceTo(pts(i))
            If d < bestDist Then
                bestDist = d
                best = pts(i)
            End If
        Next
        Return best
    End Function

    ''' <summary>
    ''' 逐段裁断多段线：保留边界内侧的折线段，重组为一条或多条新多段线，原线删除。
    ''' 返回生成的内侧片段条数。
    ''' </summary>
    Private Function TrimPolyline(pl As Polyline, boundary As Polyline, polygon As List(Of Point2d),
                                  btr As BlockTableRecord, tr As Transaction) As Integer
        Dim n = pl.NumberOfVertices
        If n < 2 Then Return 0
        Dim pts As New List(Of Point2d)()
        For i As Integer = 0 To n - 1
            pts.Add(pl.GetPoint2dAt(i))
        Next

        Dim fragments = BuildFragments(pts, pl.Closed, boundary, polygon)
        AppendFragments(fragments, pl.LayerId, pl.Color, pl.LinetypeId, pl.LineWeight, pl.LinetypeScale,
                        pl.Elevation, btr, tr)
        pl.Erase()
        Return fragments.Count
    End Function

    ''' <summary>
    ''' 裁断老式二维 / 三维多段线：提取顶点逐段裁断，重建为轻量多段线，原线删除。返回片段条数。
    ''' </summary>
    Private Function TrimLegacyPolyline(ent As Entity, boundary As Polyline, polygon As List(Of Point2d),
                                        btr As BlockTableRecord, tr As Transaction) As Integer
        Dim pts = StretchPoints(ent)
        If pts.Count < 2 Then Return 0
        Dim fragments = BuildFragments(pts, False, boundary, polygon)
        AppendFragments(fragments, ent.LayerId, ent.Color, ent.LinetypeId, ent.LineWeight, ent.LinetypeScale,
                        LegacyElevation(ent), btr, tr)
        ent.Erase()
        Return fragments.Count
    End Function

    ''' <summary>提取实体拉伸点（顶点）的平面坐标。</summary>
    Private Shared Function StretchPoints(ent As Entity) As List(Of Point2d)
        Dim pts3d As New Point3dCollection()
        ent.GetStretchPoints(pts3d)
        Dim pts As New List(Of Point2d)()
        For Each p As Point3d In pts3d
            pts.Add(New Point2d(p.X, p.Y))
        Next
        Return pts
    End Function

    ''' <summary>读取老式多段线的标高：取首个拉伸点的 Z；取不到返回 0。</summary>
    Private Shared Function LegacyElevation(ent As Entity) As Double
        Try
            Dim pts3d As New Point3dCollection()
            ent.GetStretchPoints(pts3d)
            If pts3d.Count > 0 Then Return pts3d(0).Z
        Catch
        End Try
        Return 0.0
    End Function

    ''' <summary>老式多段线是否存在落在边界内的顶点。</summary>
    Private Shared Function LegacyPolylineHasInside(ent As Entity, polygon As List(Of Point2d)) As Boolean
        For Each p In StretchPoints(ent)
            If InPolygon(p, polygon) Then Return True
        Next
        Return False
    End Function

    ''' <summary>逐段裁断：由顶点序列生成边界内侧的折线段片段。</summary>
    Private Shared Function BuildFragments(pts As List(Of Point2d), closed As Boolean,
                                           boundary As Polyline, polygon As List(Of Point2d)) As List(Of List(Of Point2d))
        Dim n = pts.Count
        Dim fragments As New List(Of List(Of Point2d))
        Dim current As List(Of Point2d) = Nothing
        Dim segCount As Integer = If(closed, n, n - 1)

        For i As Integer = 0 To segCount - 1
            Dim a = pts(i)
            Dim b = pts((i + 1) Mod n)
            Dim aIn = InPolygon(a, polygon)
            Dim bIn = InPolygon(b, polygon)

            If aIn AndAlso bIn Then
                If current Is Nothing Then
                    current = New List(Of Point2d)
                    current.Add(a)
                End If
                current.Add(b)
            ElseIf Not aIn AndAlso Not bIn Then
                FinishFragment(current, fragments)
                current = Nothing
            Else
                Dim ip = SegmentIntersection(a, b, boundary)
                If ip.HasValue Then
                    If aIn Then
                        If current IsNot Nothing Then current.Add(ip.Value)
                        FinishFragment(current, fragments)
                        current = Nothing
                    Else
                        FinishFragment(current, fragments)
                        current = New List(Of Point2d)
                        current.Add(ip.Value)
                        current.Add(b)
                    End If
                Else
                    FinishFragment(current, fragments)
                    current = Nothing
                End If
            End If
        Next
        FinishFragment(current, fragments)
        Return fragments
    End Function

    ''' <summary>按原线属性把内侧片段写回为轻量多段线；保留原线标高（Elevation）。</summary>
    Private Shared Sub AppendFragments(fragments As List(Of List(Of Point2d)), layerId As ObjectId,
                                       color As ZwSoft.ZwCAD.Colors.Color, linetypeId As ObjectId,
                                       lineWeight As LineWeight, linetypeScale As Double,
                                       elevation As Double,
                                       btr As BlockTableRecord, tr As Transaction)
        For Each frag In fragments
            If frag.Count < 2 Then Continue For
            Dim np As New Polyline()
            For k As Integer = 0 To frag.Count - 1
                np.AddVertexAt(k, frag(k), 0.0, 0.0, 0.0)
            Next
            np.Closed = False
            np.LayerId = layerId
            np.Color = color
            np.LinetypeId = linetypeId
            np.LineWeight = lineWeight
            np.LinetypeScale = linetypeScale
            np.Elevation = elevation
            btr.AppendEntity(np)
            tr.AddNewlyCreatedDBObject(np, True)
        Next
    End Sub

    ''' <summary>结束当前片段：点数不少于 2 才收入片段列表。</summary>
    Private Shared Sub FinishFragment(ByRef current As List(Of Point2d), fragments As List(Of List(Of Point2d)))
        If current IsNot Nothing AndAlso current.Count >= 2 Then fragments.Add(current)
        current = Nothing
    End Sub

    ''' <summary>
    ''' 裁剪并重建填充：提取外环边界，用边界多边形裁剪，按原图案在内侧新建填充，删除原填充。
    ''' 裁剪后无有效区域时仅删除原填充。返回 True 表示已生成内侧填充，False 表示整体删除。
    ''' </summary>
    Private Function TrimHatch(hatch As Hatch, polygon As List(Of Point2d),
                                btr As BlockTableRecord, tr As Transaction) As Boolean
        Dim srcPts = HatchOuterPoints(hatch)
        If srcPts.Count < 3 Then
            hatch.Erase()
            Return False
        End If

        Dim clipPts = PolygonClip(srcPts, polygon)
        If clipPts.Count < 3 Then
            hatch.Erase()
            Return False
        End If

        ' 快照原填充属性
        Dim isSolid = hatch.IsSolidFill
        Dim patternType = hatch.PatternType
        Dim patternName = hatch.PatternName
        Dim patternScale = hatch.PatternScale
        Dim patternAngle = hatch.PatternAngle
        Dim layerId = hatch.LayerId
        Dim color = hatch.Color
        Dim normal = hatch.Normal
        Dim elevation = hatch.Elevation
        Dim origin = hatch.Origin

        Dim nh As New Hatch()
        Dim patternOk = False
        ' 原图案非实心且图案名有效时，按原图案参数重建；失败或不支持时回退实心填充。
        If Not isSolid AndAlso Not String.IsNullOrWhiteSpace(patternName) Then
            Try
                nh.SetHatchPattern(patternType, patternName)
                nh.PatternScale = patternScale
                nh.PatternAngle = patternAngle
                nh.Origin = origin
                patternOk = True
            Catch
                patternOk = False
            End Try
        End If
        If Not patternOk Then
            nh = New Hatch()
            nh.SetHatchPattern(HatchPatternType.PreDefined, "SOLID")
        End If
        nh.Normal = normal
        nh.Elevation = elevation
        nh.LayerId = layerId
        nh.Color = color
        nh.Associative = False
        btr.AppendEntity(nh)
        tr.AddNewlyCreatedDBObject(nh, True)

        Dim pts2d As New Point2dCollection()
        Dim bulges As New DoubleCollection()
        For Each p In clipPts
            pts2d.Add(p)
            bulges.Add(0.0)
        Next
        nh.AppendLoop(HatchLoopTypes.Outermost, pts2d, bulges)
        nh.EvaluateHatch(True)

        hatch.Erase()
        Return True
    End Function

    ''' <summary>读取填充第一个外环的平面顶点；无法提取时返回空列表。</summary>
    Private Shared Function HatchOuterPoints(hatch As Hatch) As List(Of Point2d)
        For i As Integer = 0 To hatch.NumberOfLoops - 1
            Dim hLoop = hatch.GetLoopAt(i)
            If Not IsOuterLoop(hLoop.LoopType) Then Continue For
            Dim pts As New List(Of Point2d)()
            If hLoop.IsPolyline Then
                For Each v As BulgeVertex In hLoop.Polyline
                    pts.Add(v.Vertex)
                Next
            Else
                For Each c As Curve2d In hLoop.Curves
                    If c.HasStartPoint Then pts.Add(c.StartPoint)
                    If c.HasEndPoint Then pts.Add(c.EndPoint)
                Next
            End If
            If pts.Count >= 3 Then Return pts
        Next
        Return New List(Of Point2d)()
    End Function

    ''' <summary>判断环类型是否为外环（排除文字、岛洞等内环）。</summary>
    Private Shared Function IsOuterLoop(lt As HatchLoopTypes) As Boolean
        Return lt = HatchLoopTypes.Default OrElse
               lt.HasFlag(HatchLoopTypes.Outermost) OrElse
               lt.HasFlag(HatchLoopTypes.External)
    End Function

    ''' <summary>Sutherland–Hodgman 多边形裁剪：返回 subject 落在 clip 内的多边形。</summary>
    Private Shared Function PolygonClip(subject As List(Of Point2d), clip As List(Of Point2d)) As List(Of Point2d)
        If subject.Count < 3 OrElse clip.Count < 3 Then Return New List(Of Point2d)(subject)
        Dim area = SignedArea(clip)
        Dim output As New List(Of Point2d)(subject)
        Dim n = clip.Count
        For i = 0 To n - 1
            If output.Count = 0 Then Exit For
            Dim A = clip(i)
            Dim B = clip((i + 1) Mod n)
            Dim input = output
            output = New List(Of Point2d)()
            If input.Count = 0 Then Exit For
            Dim S = input(input.Count - 1)
            For Each E In input
                Dim sIn = InsideHalfPlane(S, A, B, area)
                Dim eIn = InsideHalfPlane(E, A, B, area)
                If eIn Then
                    If Not sIn Then
                        Dim ip = LineSegIntersect(S, E, A, B)
                        If ip.HasValue Then output.Add(ip.Value)
                    End If
                    output.Add(E)
                ElseIf sIn Then
                    Dim ip = LineSegIntersect(S, E, A, B)
                    If ip.HasValue Then output.Add(ip.Value)
                End If
                S = E
            Next
        Next
        Return output
    End Function

    ''' <summary>多边形有符号面积（正值逆时针，负值顺时针）。</summary>
    Private Shared Function SignedArea(poly As List(Of Point2d)) As Double
        Dim a = 0.0
        Dim n = poly.Count
        For i = 0 To n - 1
            Dim j = (i + 1) Mod n
            a += poly(i).X * poly(j).Y - poly(j).X * poly(i).Y
        Next
        Return a / 2.0
    End Function

    ''' <summary>点是否位于边 A→B 的多边形内侧半平面。</summary>
    Private Shared Function InsideHalfPlane(p As Point2d, a As Point2d, b As Point2d, area As Double) As Boolean
        Dim cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X)
        If area >= 0.0 Then Return cross >= -1.0E-9
        Return cross <= 1.0E-9
    End Function

    ''' <summary>求线段 S-E 与线段 A-B 的交点；不相交返回 Nothing。</summary>
    Private Shared Function LineSegIntersect(s As Point2d, e As Point2d, a As Point2d, b As Point2d) As Point2d?
        Dim d1x = e.X - s.X : Dim d1y = e.Y - s.Y
        Dim d2x = b.X - a.X : Dim d2y = b.Y - a.Y
        Dim denom = d1x * d2y - d1y * d2x
        If Math.Abs(denom) < 1.0E-12 Then Return Nothing
        Dim t = ((a.X - s.X) * d2y - (a.Y - s.Y) * d2x) / denom
        Dim u = ((a.X - s.X) * d1y - (a.Y - s.Y) * d1x) / denom
        If t < -1.0E-9 OrElse t > 1.0 + 1.0E-9 OrElse u < -1.0E-9 OrElse u > 1.0 + 1.0E-9 Then Return Nothing
        Return New Point2d(s.X + t * d1x, s.Y + t * d1y)
    End Function

    ''' <summary>求线段 a-b 与边界的交点；无交点返回 Nothing。</summary>
    Private Shared Function SegmentIntersection(a As Point2d, b As Point2d, boundary As Polyline) As Point2d?
        Dim ln As New Line(New Point3d(a.X, a.Y, 0.0), New Point3d(b.X, b.Y, 0.0))
        Dim pts As New Point3dCollection()
        ln.IntersectWith(boundary, Intersect.ExtendThis, pts, IntPtr.Zero, IntPtr.Zero)
        If pts.Count = 0 Then Return Nothing
        Return New Point2d(pts(0).X, pts(0).Y)
    End Function

    ''' <summary>取实体几何包围盒中心；无法获取时返回 Nothing。</summary>
    Private Shared Function BoundsCenter(ent As Entity) As Point3d?
        Try
            Dim ext = ent.GeometricExtents
            Return New Point3d(
                (ext.MinPoint.X + ext.MaxPoint.X) / 2.0,
                (ext.MinPoint.Y + ext.MaxPoint.Y) / 2.0,
                (ext.MinPoint.Z + ext.MaxPoint.Z) / 2.0)
        Catch
            Return Nothing
        End Try
    End Function

    ''' <summary>射线法判断平面点是否在多边形内（边界上视为在内）。</summary>
    Private Shared Function InPolygon(pt As Point3d, polygon As List(Of Point2d)) As Boolean
        Return InPolygon(New Point2d(pt.X, pt.Y), polygon)
    End Function

    Private Shared Function InPolygon(pt As Point2d, polygon As List(Of Point2d)) As Boolean
        Dim n = polygon.Count
        If n < 3 Then Return False
        Dim inside = False
        Dim j = n - 1
        For i As Integer = 0 To n - 1
            Dim xi = polygon(i).X : Dim yi = polygon(i).Y
            Dim xj = polygon(j).X : Dim yj = polygon(j).Y
            If (yi > pt.Y) <> (yj > pt.Y) Then
                Dim xCross = (xj - xi) * (pt.Y - yi) / (yj - yi) + xi
                If pt.X < xCross Then inside = Not inside
            End If
            j = i
        Next
        Return inside
    End Function

End Class
