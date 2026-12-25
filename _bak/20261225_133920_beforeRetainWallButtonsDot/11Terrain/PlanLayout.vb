Imports System.Collections.Generic
Imports System.Data
Imports System.IO
Imports Clipper2Lib
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 边坡平面布置图（wfplan）：一次画全「边坡范围线 + 马道线（示坡线线型）+ 边坡线」，
''' 全部装进一个随机命名的块再插入模型空间，块参照在图上置顶；范围线内部在块内最底层做遮罩（无边框），
''' 地形图线被压在遮罩下面，图面只剩边坡布置。
''' 范围线本身就是「坡口线 + 设计纵线」围合的闭合多边形，坡口线不再单独画一遍。
''' 数据全取内存（③ 放坡跑过一次即可）：范围线按坡口线 + 设计纵线围合（取不到才退回 3D 面投影边界），
''' 马道/边坡线取 dt_plan_line + dt_plan_node；示坡线挂在马道线上，比例 1，齿朝放坡方向
''' （齿在线型左侧，故按边坡组统一马道线走向：放坡方向落在左侧，见 EnforceBermDir）。
''' 线型文件 spx示坡线du.lin 放程序目录（与 Slope_ratio.dll 同级），靠 ltypeshp.shx 的 TRACK1 齿。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const PLAN_LAYOUT_LAYER As String = "HW_地形剖切_平面布置图"
    ''' <summary>示坡线线型比例：线型自身一个循环约 3.6 个绘图单位，比例 1 即一个齿约 3.6 m。</summary>
    Private Const ARROW_LT_SCALE As Double = 0.6
    ' 示坡线改用代码画单侧齿：ZWCAD 对复杂线型的 shape y 偏移不可靠，
    ' TRACK1 是居中的垂直线，按线型画会变成两侧齿。以下系数沿用线型图案比例（再乘 ARROW_LT_SCALE）。
    Private Const BERM_TICK_START As Double = 0.6
    Private Const BERM_TICK_STEP As Double = 1.8
    Private Const BERM_TICK_SHORT As Double = 1.0
    Private Const BERM_TICK_LONG As Double = 2.0

    <CommandMethod("BSPLN")>
    Public Sub DrawPlanLayoutSimple()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制边坡平面布置图 wfplan")

        ' 读取图上现有的三维多段线，只取 XY 重绘；不重建几何、不生成封口线。
        Dim axisLines As New List(Of List(Of Point2d))()
        Dim toeLines As New List(Of List(Of Point2d))()
        Dim slopeLines As New List(Of List(Of Point2d))()
        Dim berms As New List(Of List(Of Point2d))()
        Dim slopeIsFill As New List(Of Boolean)()
        Dim bermIsFill As New List(Of Boolean)()
        Dim bermGrp As New List(Of Integer)()
        Dim bermLev As New List(Of Integer)()
        Dim toeSegs As New List(Of ToeSegment)()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim ms As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In ms
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing Then Continue For
                ' 只认三维多段线：标准图层上可能还留有旧命令画过的二维多段线，混进来会出现
                ' 同一条马道线一正一反两条，示坡线看起来两侧都有齿。
                If Not (TypeOf ent Is Polyline3d) Then Continue For
                Dim layer As String = ent.Layer
                Dim isAxis As Boolean = String.Equals(layer, Command_HwSlope.LAYER_DESIGN, StringComparison.OrdinalIgnoreCase)
                Dim isToe As Boolean = String.Equals(layer, TRIMRAY_TOE_LAYER, StringComparison.OrdinalIgnoreCase)
                Dim isSlope As Boolean = String.Equals(layer, SLOPE_LINE_LAYER, StringComparison.OrdinalIgnoreCase)
                Dim isBerm As Boolean = String.Equals(layer, BERM_LINE_LAYER, StringComparison.OrdinalIgnoreCase)
                If Not isAxis AndAlso Not isToe AndAlso Not isSlope AndAlso Not isBerm Then Continue For
                Dim kind As String = LineKindOf(ent)
                If isToe AndAlso kind <> KIND_TOE Then Continue For
                If isSlope AndAlso kind <> KIND_SLOPE Then Continue For
                If isBerm AndAlso kind <> KIND_BERM Then Continue For
                Dim pts3 As List(Of Point3d) = EntityPts3d(tr, ent)
                If pts3.Count < 2 Then Continue For
                Dim pts2 As New List(Of Point2d)(pts3.Count)
                For Each p As Point3d In pts3
                    pts2.Add(New Point2d(p.X, p.Y))
                Next
                pts2 = NormalizePlanPolyline(pts2)
                If pts2.Count < 2 Then Continue For
                If isAxis Then
                    axisLines.Add(pts2)
                ElseIf isToe Then
                    toeLines.Add(pts2)
                    Dim gno As Integer = 0
                    Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, CUT_XDATA_APP)
                    If vals IsNot Nothing AndAlso vals.Count >= 5 Then gno = CInt(vals(2).Value)
                    Dim seg As New ToeSegment() With {.GroupNo = gno, .SegNo = toeSegs.Count + 1, .Name = ""}
                    seg.Pts.AddRange(pts3)
                    toeSegs.Add(seg)
                ElseIf isSlope Then
                    slopeLines.Add(pts2)
                    slopeIsFill.Add(ent.ColorIndex = 4)
                ElseIf isBerm Then
                    berms.Add(pts2)
                    bermIsFill.Add(ent.ColorIndex = 4)
                    Dim gv As Integer() = LevelLineInfo(ent)
                    bermGrp.Add(gv(0)) : bermLev.Add(gv(1))
                End If
            Next
            tr.Commit()
        End Using
        If axisLines.Count + toeLines.Count + slopeLines.Count + berms.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有三维设计纵线/坡口线/边坡线/马道线，请先运行 ⑦ 放坡（BSRAY）。")
            Return
        End If
        ' 大坐标直接进 Wipeout 会让 ZWCAD 的遮罩范围异常（表现为块范围巨大）。
        ' 块内几何统一减到局部坐标，块参照再插回原位置，显示位置不变。
        Dim readBox As Double() = PlanGeometryBox(axisLines, toeLines, slopeLines, berms)
        Dim baseX As Double = If(readBox Is Nothing, 0.0, readBox(0))
        Dim baseY As Double = If(readBox Is Nothing, 0.0, readBox(1))
        ShiftPlanLines(axisLines, baseX, baseY)
        ShiftPlanLines(toeLines, baseX, baseY)
        ShiftPlanLines(slopeLines, baseX, baseY)
        ShiftPlanLines(berms, baseX, baseY)
        For Each seg As ToeSegment In toeSegs
            If seg.Pts Is Nothing Then Continue For
            For i As Integer = 0 To seg.Pts.Count - 1
                Dim p As Point3d = seg.Pts(i)
                seg.Pts(i) = New Point3d(p.X - baseX, p.Y - baseY, p.Z)
            Next
        Next
        ' 马道线按边坡方向统一定向，保证示坡线齿朝放坡方向。
        EnforceBermDir(berms, bermGrp, bermLev, toeSegs)
        ' 再按「设计纵线 → 马道线」的实际外法向逐条校正一次：
        ' 组质心法在多段边坡/单级边坡上仍有歧义，直接看本线相对设计纵线的外侧最稳。
        OrientBermsByAxis(berms, axisLines)
        ' 挖方用边坡线表示坡线：也按设计纵线定向，齿画在其反方向（右侧）。
        Dim cutSlopes As New List(Of List(Of Point2d))()
        For i As Integer = 0 To slopeLines.Count - 1
            If i < slopeIsFill.Count AndAlso Not slopeIsFill(i) Then cutSlopes.Add(slopeLines(i))
        Next
        OrientBermsByAxis(cutSlopes, axisLines)

        ' 遮罩仅作为块内不可见底图，不代表需要在图上画封口线；
        ' 用当前图上的坡口线+设计纵线生成内部范围；生成失败就不加遮罩，不影响重绘。
        ' 遮罩边界 = 该边坡的设计纵线段 + 主坡口线 + 两端封口线；不再使用设计面 XY 投影。
        Dim maskRings As New List(Of List(Of Double()))()
        Dim maskHoles As New List(Of List(Of Double()))()
        Dim closureLines As New List(Of List(Of Double()))()
        maskRings = BuildMaskRingsFromPlanLines(axisLines, toeLines, closureLines)
        ' 遮罩前先验收：范围环必须在当前图上实际三维线的包围盒内，否则说明
        ' 缓存坡口/纵线选段或封口线接错了，直接拿它建 Wipeout 会把块范围撑到很大。
        Dim geoBox As Double() = PlanGeometryBox(axisLines, toeLines, slopeLines, berms)
        Dim validMask As New List(Of List(Of Double()))()
        Dim rejectedMasks As Integer = 0
        For Each ring As List(Of Double()) In maskRings
            If MaskRingValid(ring, geoBox) Then
                validMask.Add(ring)
            Else
                rejectedMasks += 1
            End If
        Next
        maskRings = validMask

        Try
            Dim nAxis As Integer = 0, nToe As Integer = 0, nSlope As Integer = 0, nBerm As Integer = 0
            Dim nSlopeArrow As Integer = 0, nBermArrow As Integer = 0
            Dim nWipeout As Integer = 0
            Dim blockName As String = ""
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForWrite), BlockTable)
                Dim ms As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                ' 清掉上一批布置图块
                Dim stale As New List(Of ObjectId)()
                Dim layId As ObjectId = TextHelper.EnsureLayer(db, tr, PLAN_LAYOUT_LAYER)
                For Each id As ObjectId In ms
                    Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                    If ent IsNot Nothing AndAlso ent.LayerId = layId Then stale.Add(id)
                Next
                For Each id As ObjectId In stale
                    Dim oldBr As BlockReference = TryCast(tr.GetObject(id, OpenMode.ForWrite), BlockReference)
                    If oldBr Is Nothing Then Continue For
                    Dim defId As ObjectId = oldBr.BlockTableRecord
                    oldBr.Erase()
                    Dim def As BlockTableRecord = TryCast(tr.GetObject(defId, OpenMode.ForWrite), BlockTableRecord)
                    If def IsNot Nothing AndAlso Not def.IsErased Then def.Erase()
                Next
                blockName = NewLayoutBlockName(bt)
                Dim btr As New BlockTableRecord()
                btr.Name = blockName
                bt.Add(btr)
                tr.AddNewlyCreatedDBObject(btr, True)

                HideWipeoutFrame(ed)
                For Each ring As List(Of Double()) In maskRings
                    nWipeout += AddWipeout(btr, tr, ring)
                Next

                ' 1) 设计纵线
                For Each pts As List(Of Point2d) In axisLines
                    AddPlanPolyline(btr, tr, pts, Command_HwSlope.LAYER_DESIGN, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                    nAxis += 1
                Next
                ' 2) 坡口线
                For Each pts As List(Of Point2d) In toeLines
                    AddPlanPolyline(btr, tr, pts, TRIMRAY_TOE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                    nToe += 1
                Next
                ' 3) 边坡线（挖方边坡线为示坡线，齿朝放坡方向反方向）
                For i As Integer = 0 To slopeLines.Count - 1
                    Dim pts As List(Of Point2d) = slopeLines(i)
                    AddPlanPolyline(btr, tr, pts, SLOPE_LINE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                    If i >= slopeIsFill.Count OrElse Not slopeIsFill(i) Then
                        AddBermTicks(btr, tr, pts, SLOPE_LINE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, True)
                        nSlopeArrow += 1
                    End If
                    nSlope += 1
                Next
                ' 4) 马道线（填方马道线为示坡线，齿朝放坡方向）
                For i As Integer = 0 To berms.Count - 1
                    Dim pts As List(Of Point2d) = berms(i)
                    AddPlanPolyline(btr, tr, pts, BERM_LINE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                    If i >= bermIsFill.Count OrElse bermIsFill(i) Then
                        AddBermTicks(btr, tr, pts, BERM_LINE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, False)
                        nBermArrow += 1
                    End If
                    nBerm += 1
                Next
                ' 起点/终点处设计纵线与坡口线不重合时，绘制沿截面方向的封口线；
                ' 它们与设计纵线、坡口线共同围成该边坡的遮罩边界。
                Dim nClosure As Integer = 0
                For Each cl As List(Of Double()) In closureLines
                    Dim cp As New List(Of Point2d)()
                    For Each q As Double() In cl : cp.Add(New Point2d(q(0), q(1))) : Next
                    If cp.Count >= 2 Then
                        AddPlanPolyline(btr, tr, cp, FACE_BOUND_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                        nClosure += 1
                    End If
                Next

                Dim br As New BlockReference(New Point3d(baseX, baseY, 0.0), btr.ObjectId)
                br.LayerId = TextHelper.EnsureLayer(db, tr, PLAN_LAYOUT_LAYER)
                ms.AppendEntity(br)
                tr.AddNewlyCreatedDBObject(br, True)
                Dim dot As DrawOrderTable = DirectCast(tr.GetObject(ms.DrawOrderTableId, OpenMode.ForWrite), DrawOrderTable)
                dot.MoveToTop(New ObjectIdCollection() From {br.ObjectId})
                tr.Commit()
            End Using
            ed.WriteMessage(vbLf & prefix_name & "平面布置图完成：设计纵线 " & nAxis & " 条、坡口线 " & nToe &
                            " 条、边坡线 " & nSlope & " 条、马道线 " & nBerm & " 条（示坡线），已装块「" & blockName &
                            "」并置顶（图层 " & PLAN_LAYOUT_LAYER & "）。")
            ed.WriteMessage(vbLf & prefix_name & "马道线示坡线：按单侧齿绘制（比例 " & ARROW_LT_SCALE.ToString("0.0") &
                            "，齿长/" & BERM_TICK_SHORT & "-" & BERM_TICK_LONG & " 比例）；填方马道线 " & nBermArrow &
                            " 条齿朝放坡方向，挖方边坡线 " & nSlopeArrow & " 条齿朝放坡反方向。")
            If maskRings.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "遮罩生成：未生成遮罩（异常跳过 " & rejectedMasks & " 个环）。")
            Else
                ed.WriteMessage(vbLf & prefix_name & "遮罩生成：边界环 " & maskRings.Count & " 个，实际写入遮罩 " &
                                nWipeout & " 个，异常跳过 " & rejectedMasks & " 个。")
            End If
        Catch ex As System.Exception
            Dim where As String = ""
            If ex.TargetSite IsNot Nothing Then
                where = "（" & ex.TargetSite.DeclaringType.Name & "." & ex.TargetSite.Name & "）"
            End If
            ed.WriteMessage(vbLf & prefix_name & "绘制边坡平面布置图出错：" & ex.Message & where)
        End Try
    End Sub

    ''' <summary>按设计纵线逐条校正马道线方向：齿在线型左侧，使左侧指向本线相对纵线的外侧。</summary>
    Private Shared Sub OrientBermsByAxis(berms As List(Of List(Of Point2d)), axisLines As List(Of List(Of Point2d)))
        If berms Is Nothing OrElse berms.Count = 0 OrElse axisLines Is Nothing OrElse axisLines.Count = 0 Then Return
        For Each ln As List(Of Point2d) In berms
            If ln Is Nothing OrElse ln.Count < 2 Then Continue For
            ' 逐段判断而不是只看中点：马道线在转角处可能是 L 形/圆弧，
            ' 只看中点那一段会把整条线反向，导致一部分齿朝边坡、一部分朝外。
            Dim score As Double = 0.0
            Dim any As Boolean = False
            For i As Integer = 0 To ln.Count - 2
                Dim dx As Double = ln(i + 1).X - ln(i).X, dy As Double = ln(i + 1).Y - ln(i).Y
                Dim segLen As Double = Math.Sqrt(dx * dx + dy * dy)
                If segLen < 1.0E-9 Then Continue For
                Dim mx As Double = (ln(i).X + ln(i + 1).X) / 2.0, my As Double = (ln(i).Y + ln(i + 1).Y) / 2.0
                Dim bestD As Double = Double.MaxValue, nx As Double = 0.0, ny As Double = 0.0
                For Each ax As List(Of Point2d) In axisLines
                    If ax Is Nothing OrElse ax.Count < 2 Then Continue For
                    For k As Integer = 0 To ax.Count - 2
                        Dim adx As Double = ax(k + 1).X - ax(k).X, ady As Double = ax(k + 1).Y - ax(k).Y
                        Dim l2 As Double = adx * adx + ady * ady
                        If l2 < 1.0E-12 Then Continue For
                        Dim t As Double = ((mx - ax(k).X) * adx + (my - ax(k).Y) * ady) / l2
                        t = Math.Max(0.0, Math.Min(1.0, t))
                        Dim px As Double = ax(k).X + adx * t, py As Double = ax(k).Y + ady * t
                        Dim d2 As Double = (mx - px) ^ 2 + (my - py) ^ 2
                        If d2 < bestD Then bestD = d2 : nx = px : ny = py
                    Next
                Next
                If bestD >= Double.MaxValue OrElse Double.IsInfinity(bestD) Then Continue For
                Dim ox As Double = mx - nx, oy As Double = my - ny
                ' 左法向为 (-dy, dx)，要求本段外侧与左法向同向；按段长加权定整条线方向。
                score += (dx * oy - dy * ox) * segLen
                any = True
            Next
            If any AndAlso score < 0.0 Then ln.Reverse()
        Next
    End Sub


    ''' <summary>数图上的 3DFACE 个数（不管有没有属性），用于区分「没有面」和「面缺属性」。</summary>
    Private Shared Function CountFaces(db As Database) As Integer
        Dim n As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                If TypeOf tr.GetObject(id, OpenMode.ForRead) Is Face Then n += 1
            Next
            tr.Commit()
        End Using
        Return n
    End Function

    ''' <summary>随机块名：同一张图反复出图不重名，不影响既有块。</summary>
    Private Shared Function NewLayoutBlockName(bt As BlockTable) As String
        Dim name As String = ""
        Do
            name = "SLOPE_PLAN_" & Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant()
        Loop While bt.Has(name)
        Return name
    End Function

    ''' <summary>当前重绘的所有平面线点集的包围盒（minX,minY,maxX,maxY）；没有线返回 Nothing。</summary>
    Private Shared Function PlanLineLen(pts As List(Of Point2d)) As Double
        Dim len As Double = 0.0
        If pts Is Nothing Then Return len
        For i As Integer = 1 To pts.Count - 1
            len += pts(i - 1).GetDistanceTo(pts(i))
        Next
        Return len
    End Function

    ''' <summary>把一组平面多段线平移到局部坐标（块内实体不再用大地坐标建 Wipeout）。</summary>
    Private Shared Sub ShiftPlanLines(lines As List(Of List(Of Point2d)), dx As Double, dy As Double)
        If lines Is Nothing Then Return
        For Each ln As List(Of Point2d) In lines
            If ln Is Nothing Then Continue For
            For i As Integer = 0 To ln.Count - 1
                ln(i) = New Point2d(ln(i).X - dx, ln(i).Y - dy)
            Next
        Next
    End Sub

    ''' <summary>
    ''' 过滤三维特征线转换时的退化折返点：A→B→A 这种只有两个不同点的闭合折返，
    ''' 实际就是同一条线画了两遍；保留单程 A→B，避免示坡线出现正反两套齿。
    ''' </summary>
    Private Shared Function NormalizePlanPolyline(pts As List(Of Point2d)) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        If pts Is Nothing Then Return res
        For Each p As Point2d In pts
            If res.Count = 0 OrElse res(res.Count - 1).GetDistanceTo(p) > 1.0E-7 Then res.Add(p)
        Next
        If res.Count >= 3 Then
            Dim openLen As Double = PlanLineLen(res)
            Dim endGap As Double = res(0).GetDistanceTo(res(res.Count - 1))
            If openLen > 1.0E-6 AndAlso endGap <= Math.Max(0.05, openLen * 0.005) Then
                ' A→B→A、A→B→C→A 这种近乎闭合且面积极小的回折，实际是同一特征线往返；
                ' 取到最远点的一段，避免箭头线在往返两段上出现正反两套齿。
                Dim area2 As Double = 0.0
                For i As Integer = 0 To res.Count - 1
                    Dim a As Point2d = res(i), b As Point2d = res((i + 1) Mod res.Count)
                    area2 += a.X * b.Y - b.X * a.Y
                Next
                If Math.Abs(area2) * 0.5 <= openLen * openLen * 0.01 Then
                    Dim far As Integer = 0, farD As Double = -1.0
                    For i As Integer = 1 To res.Count - 1
                        Dim d As Double = res(0).GetDistanceTo(res(i))
                        If d > farD Then farD = d : far = i
                    Next
                    If far > 0 Then
                        Return New List(Of Point2d) From {res(0), res(far)}
                    End If
                End If
            End If
        End If
        Return res
    End Function

    ''' <summary>选当前图上最长的一条设计纵线，转成 3D 点表（只用来算桩号）。</summary>
    Private Shared Function MainPlanAxis3d(axisLines As List(Of List(Of Point2d))) As List(Of Point3d)
        Dim best As List(Of Point2d) = Nothing, bestLen As Double = -1.0
        If axisLines IsNot Nothing Then
            For Each ln As List(Of Point2d) In axisLines
                If ln Is Nothing OrElse ln.Count < 2 Then Continue For
                Dim len As Double = PlanLineLen(ln)
                If len > bestLen Then bestLen = len : best = ln
            Next
        End If
        Dim res As New List(Of Point3d)()
        If best IsNot Nothing Then
            For Each p As Point2d In best
                res.Add(New Point3d(p.X, p.Y, 0.0))
            Next
        End If
        Return res
    End Function

    ''' <summary>按边坡段起止桩号截取当前图上的坡口线，返回最长的一段（孔洞/闭合圈跳过）。</summary>
    Private Shared Function ClipToeRunByStations(toe As List(Of Point2d), axis As List(Of Point3d),
                                                s0 As Double, s1 As Double) As List(Of Point2d)
        If toe Is Nothing OrElse toe.Count < 2 OrElse axis Is Nothing OrElse axis.Count < 2 Then Return Nothing
        Dim best As List(Of Point2d) = Nothing, bestLen As Double = -1.0
        Dim run As New List(Of Point2d)()
        For Each p As Point2d In toe
            Dim s As Double = 0.0, off As Double = 0.0
            NearestOnAxis(axis, p.X, p.Y, s, off)
            If s >= s0 - 0.05 AndAlso s <= s1 + 0.05 Then
                If run.Count = 0 OrElse run(run.Count - 1).GetDistanceTo(p) > 1.0E-8 Then run.Add(p)
            Else
                If run.Count >= 2 Then
                    Dim closed As Boolean = run.Count >= 3 AndAlso run(0).GetDistanceTo(run(run.Count - 1)) <= 0.05
                    Dim len As Double = PlanLineLen(run)
                    If Not closed AndAlso len > bestLen Then bestLen = len : best = New List(Of Point2d)(run)
                End If
                run = New List(Of Point2d)()
            End If
        Next
        If run.Count >= 2 Then
            Dim closed As Boolean = run.Count >= 3 AndAlso run(0).GetDistanceTo(run(run.Count - 1)) <= 0.05
            Dim len As Double = PlanLineLen(run)
            If Not closed AndAlso len > bestLen Then bestLen = len : best = New List(Of Point2d)(run)
        End If
        Return best
    End Function

    ''' <summary>
    ''' 直接拿当前图上重绘用的设计纵线段、坡口线段和封口线组成闭合环，作为遮罩边界。
    ''' 不走旧缓存重新选段；坡口线/纵线对不上或出现自交时宁可不生成该遮罩。
    ''' </summary>
    Private Shared Function BuildMaskRingsFromPlanLines(axisLines As List(Of List(Of Point2d)),
                                                        toeLines As List(Of List(Of Point2d)),
                                                        closureLines As List(Of List(Of Double()))) As List(Of List(Of Double()))
        Dim res As New List(Of List(Of Double()))()
        If axisLines Is Nothing OrElse toeLines Is Nothing Then Return res
        Dim axis As List(Of Point3d) = MainPlanAxis3d(axisLines)
        If axis.Count < 2 Then Return res
        ' 在每一条实际坡口线上，按坡口线离设计纵线接近 0 的位置（切填/切挖分界、零点）
        ' 切成若干段；每段和对应的设计纵线段、两端封口线围成一个简单闭合环。
        ' 这样不依赖 BSRAY 缓存，也不会把多个边坡段/零点串成一个自交的大环。
        Dim runs As New List(Of List(Of Point2d))()
        For Each tl As List(Of Point2d) In toeLines
            If tl Is Nothing OrElse tl.Count < 2 Then Continue For
            Dim cur As New List(Of Point2d)()
            For Each p As Point2d In tl
                Dim s As Double = 0.0, off As Double = 0.0
                NearestOnAxis(axis, p.X, p.Y, s, off)
                If Math.Abs(off) > 0.15 Then
                    cur.Add(p)
                Else
                    If cur.Count >= 2 Then runs.Add(cur)
                    cur = New List(Of Point2d)()
                End If
            Next
            If cur.Count >= 2 Then runs.Add(cur)
        Next
        For Each bestToe As List(Of Point2d) In runs
            If bestToe.Count < 2 Then Continue For
            ' 坡口线按高桩号→低桩号走，和设计纵线起点→终点反向，闭合时自然形成两端封口。
            Dim s0 As Double = 0.0, s1 As Double = 0.0, dummy As Double = 0.0
            NearestOnAxis(axis, bestToe(0).X, bestToe(0).Y, s0, dummy)
            NearestOnAxis(axis, bestToe(bestToe.Count - 1).X, bestToe(bestToe.Count - 1).Y, s1, dummy)
            Dim axisSeg As List(Of Point2d) = DsnAxisBetweenStations(axis, Math.Min(s0, s1), Math.Max(s0, s1))
            If axisSeg Is Nothing OrElse axisSeg.Count < 2 Then Continue For
            If s0 < s1 Then bestToe.Reverse()
            ' 两端设计纵线端点和坡口线端点不重合时补封口线；这些线也参与环闭合。
            If closureLines IsNot Nothing Then
                Dim aStart As Point2d = axisSeg(0), aEnd As Point2d = axisSeg(axisSeg.Count - 1)
                Dim tHigh As Point2d = bestToe(0), tLow As Point2d = bestToe(bestToe.Count - 1)
                If aEnd.GetDistanceTo(tHigh) > 1.0E-6 Then
                    closureLines.Add(New List(Of Double()) From {
                        New Double() {aEnd.X, aEnd.Y}, New Double() {tHigh.X, tHigh.Y}})
                End If
                If tLow.GetDistanceTo(aStart) > 1.0E-6 Then
                    closureLines.Add(New List(Of Double()) From {
                        New Double() {tLow.X, tLow.Y}, New Double() {aStart.X, aStart.Y}})
                End If
            End If
            Dim ring As New List(Of Double())()
            For Each p As Point2d In axisSeg
                If ring.Count = 0 OrElse Math.Abs(ring(ring.Count - 1)(0) - p.X) > 1.0E-8 OrElse
                   Math.Abs(ring(ring.Count - 1)(1) - p.Y) > 1.0E-8 Then
                    ring.Add(New Double() {p.X, p.Y})
                End If
            Next
            For Each p As Point2d In bestToe
                If ring.Count = 0 OrElse Math.Abs(ring(ring.Count - 1)(0) - p.X) > 1.0E-8 OrElse
                   Math.Abs(ring(ring.Count - 1)(1) - p.Y) > 1.0E-8 Then
                    ring.Add(New Double() {p.X, p.Y})
                End If
            Next
            If ring.Count >= 3 Then res.Add(ring)
        Next
        Return res
    End Function

    ''' <summary>当前重绘的所有平面线点集的包围盒（minX,minY,maxX,maxY）；没有线返回 Nothing。</summary>
    Private Shared Function PlanGeometryBox(axisLines As List(Of List(Of Point2d)),
                                            toeLines As List(Of List(Of Point2d)),
                                            slopeLines As List(Of List(Of Point2d)),
                                            berms As List(Of List(Of Point2d))) As Double()
        Dim box As Double() = {Double.MaxValue, Double.MaxValue, Double.MinValue, Double.MinValue}
        Dim any As Boolean = False
        For Each list As List(Of List(Of Point2d)) In New List(Of List(Of List(Of Point2d)))() From {
                axisLines, toeLines, slopeLines, berms}
            If list Is Nothing Then Continue For
            For Each ln As List(Of Point2d) In list
                If ln Is Nothing Then Continue For
                For Each p As Point2d In ln
                    If p.X < box(0) Then box(0) = p.X
                    If p.Y < box(1) Then box(1) = p.Y
                    If p.X > box(2) Then box(2) = p.X
                    If p.Y > box(3) Then box(3) = p.Y
                    any = True
                Next
            Next
        Next
        Return If(any, box, Nothing)
    End Function

    ''' <summary>
    ''' 遮罩环验收：点都在当前线范围内、面积有效、不自交、非退化大折返。
    ''' 遮罩环异常时宁可不加遮罩，也不能把块范围撑大。
    ''' </summary>
    Private Shared Function MaskRingValid(ring As List(Of Double()), box As Double()) As Boolean
        If ring Is Nothing OrElse ring.Count < 3 OrElse box Is Nothing Then Return False
        Dim pts As New List(Of Point2d)(ring.Count)
        For Each q As Double() In ring
            If q Is Nothing OrElse q.Length < 2 Then Return False
            If Double.IsNaN(q(0)) OrElse Double.IsNaN(q(1)) OrElse
               Double.IsInfinity(q(0)) OrElse Double.IsInfinity(q(1)) Then Return False
            Dim p As New Point2d(q(0), q(1))
            If pts.Count = 0 OrElse pts(pts.Count - 1).GetDistanceTo(p) > 1.0E-7 Then pts.Add(p)
        Next
        If pts.Count > 2 AndAlso pts(0).GetDistanceTo(pts(pts.Count - 1)) <= 1.0E-7 Then
            pts.RemoveAt(pts.Count - 1)
        End If
        If pts.Count < 3 Then Return False
        Dim diag As Double = Math.Sqrt((box(2) - box(0)) ^ 2 + (box(3) - box(1)) ^ 2)
        Dim tol As Double = Math.Max(0.05, Math.Min(1.0, diag * 0.002))
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
        For Each p As Point2d In pts
            If p.X < minX Then minX = p.X
            If p.Y < minY Then minY = p.Y
            If p.X > maxX Then maxX = p.X
            If p.Y > maxY Then maxY = p.Y
        Next
        If minX < box(0) - tol OrElse minY < box(1) - tol OrElse
           maxX > box(2) + tol OrElse maxY > box(3) + tol Then Return False
        Dim area2 As Double = 0.0
        For i As Integer = 0 To pts.Count - 1
            Dim a As Point2d = pts(i), b As Point2d = pts((i + 1) Mod pts.Count)
            area2 += a.X * b.Y - b.X * a.Y
        Next
        If Math.Abs(area2) * 0.5 < 1.0E-4 Then Return False
        If MaskRingSelfIntersects(pts) Then Return False
        Return True
    End Function

    ''' <summary>遮罩环自交检测（不含相邻边共端点）。</summary>
    Private Shared Function MaskRingSelfIntersects(pts As List(Of Point2d)) As Boolean
        Dim n As Integer = pts.Count
        For i As Integer = 0 To n - 1
            Dim a As Point2d = pts(i), b As Point2d = pts((i + 1) Mod n)
            For j As Integer = i + 1 To n - 1
                If j = i + 1 OrElse (i = 0 AndAlso j = n - 1) Then Continue For
                Dim c As Point2d = pts(j), d As Point2d = pts((j + 1) Mod n)
                If SegmentsCross(a, b, c, d) Then Return True
            Next
        Next
        Return False
    End Function

    Private Shared Function SegmentsCross(a As Point2d, b As Point2d, c As Point2d, d As Point2d) As Boolean
        Dim eps As Double = 1.0E-9
        Dim abx As Double = b.X - a.X, aby As Double = b.Y - a.Y
        Dim cdx As Double = d.X - c.X, cdy As Double = d.Y - c.Y
        Dim o1 As Double = abx * (c.Y - a.Y) - aby * (c.X - a.X)
        Dim o2 As Double = abx * (d.Y - a.Y) - aby * (d.X - a.X)
        Dim o3 As Double = cdx * (a.Y - c.Y) - cdy * (a.X - c.X)
        Dim o4 As Double = cdx * (b.Y - c.Y) - cdy * (b.X - c.X)
        If ((o1 > eps AndAlso o2 < -eps) OrElse (o1 < -eps AndAlso o2 > eps)) AndAlso
           ((o3 > eps AndAlso o4 < -eps) OrElse (o3 < -eps AndAlso o4 > eps)) Then Return True
        If Math.Abs(o1) <= eps AndAlso OnSeg(a, b, c) Then Return True
        If Math.Abs(o2) <= eps AndAlso OnSeg(a, b, d) Then Return True
        If Math.Abs(o3) <= eps AndAlso OnSeg(c, d, a) Then Return True
        If Math.Abs(o4) <= eps AndAlso OnSeg(c, d, b) Then Return True
        Return False
    End Function

    Private Shared Function OnSeg(a As Point2d, b As Point2d, p As Point2d) As Boolean
        Const eps As Double = 1.0E-7
        Return p.X >= Math.Min(a.X, b.X) - eps AndAlso p.X <= Math.Max(a.X, b.X) + eps AndAlso
               p.Y >= Math.Min(a.Y, b.Y) - eps AndAlso p.Y <= Math.Max(a.Y, b.Y) + eps
    End Function

    ''' <summary>
    ''' 在马道线上按原示坡线比例画单侧齿。齿画在线型左侧，马道线已按放坡方向
    ''' 定向，故左侧就是边坡外侧；ZWCAD 的 TRACK1 形状不带可靠 y 偏移，直接
    ''' 用线型会导致两侧都有齿，这里改用几何短线逐齿绘制。
    ''' </summary>
    Private Shared Sub AddBermTicks(btr As BlockTableRecord, tr As Transaction, pts As List(Of Point2d),
                                    layerName As String, aci As Integer, width As Double,
                                    Optional opposite As Boolean = False)
        If pts Is Nothing OrElse pts.Count < 2 Then Return
        Dim total As Double = 0.0
        For i As Integer = 0 To pts.Count - 2
            total += pts(i).GetDistanceTo(pts(i + 1))
        Next
        If total <= 1.0E-9 Then Return
        Dim startD As Double = BERM_TICK_START * ARROW_LT_SCALE
        Dim stepD As Double = BERM_TICK_STEP * ARROW_LT_SCALE
        Dim shortLen As Double = BERM_TICK_SHORT * ARROW_LT_SCALE
        Dim longLen As Double = BERM_TICK_LONG * ARROW_LT_SCALE
        Dim d As Double = startD
        Dim tickNo As Integer = 0
        While d <= total + 1.0E-9
            Dim px As Double = 0.0, py As Double = 0.0, tx As Double = 1.0, ty As Double = 0.0
            If Not PointAndDirAtDist(pts, d, px, py, tx, ty) Then Exit While
            Dim tickLen As Double = If(tickNo Mod 2 = 0, shortLen, longLen)
            ' 左法向 (-ty, tx)=放坡方向；挖方边坡线要求齿朝放坡反方向，取右法向。
            Dim nx As Double = If(opposite, ty, -ty), ny As Double = If(opposite, -tx, tx)
            Dim tip As New Point2d(px + nx * tickLen, py + ny * tickLen)
            AddPlanPolyline(btr, tr, New List(Of Point2d) From {New Point2d(px, py), tip},
                            layerName, aci, width, "", False)
            tickNo += 1
            d += stepD
        End While
    End Sub

    ''' <summary>按沿折线距离取点与该段单位方向。</summary>
    Private Shared Function PointAndDirAtDist(pts As List(Of Point2d), dist As Double,
                                               ByRef px As Double, ByRef py As Double,
                                               ByRef tx As Double, ByRef ty As Double) As Boolean
        If pts Is Nothing OrElse pts.Count < 2 OrElse dist < 0.0 Then Return False
        Dim acc As Double = 0.0
        For i As Integer = 0 To pts.Count - 2
            Dim dx As Double = pts(i + 1).X - pts(i).X, dy As Double = pts(i + 1).Y - pts(i).Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len <= 1.0E-9 Then Continue For
            If dist <= acc + len + 1.0E-9 OrElse i = pts.Count - 2 Then
                Dim t As Double = Math.Max(0.0, Math.Min(1.0, (dist - acc) / len))
                px = pts(i).X + dx * t : py = pts(i).Y + dy * t
                tx = dx / len : ty = dy / len
                Return True
            End If
            acc += len
        Next
        Return False
    End Function

    ''' <summary>范围线内部遮罩：闭合环转擦除对象，关掉边框（只要遮罩效果不要线框）。
    ''' 环是三角网真实边界，点数可能上万，按 0.1 m 容差抽稀后建遮罩，形状不变但实体轻得多。</summary>
    Private Shared Function AddWipeout(btr As BlockTableRecord, tr As Transaction, ring As List(Of Double())) As Integer
        Dim count As Integer = 0
        If ring Is Nothing OrElse ring.Count < 3 Then Return 0
        Dim raw As New List(Of Point2d)(ring.Count)
        Dim rMinX As Double = Double.MaxValue, rMinY As Double = Double.MaxValue
        Dim rMaxX As Double = Double.MinValue, rMaxY As Double = Double.MinValue
        For Each p As Double() In ring
            raw.Add(New Point2d(p(0), p(1)))
            If p(0) < rMinX Then rMinX = p(0)
            If p(1) < rMinY Then rMinY = p(1)
            If p(0) > rMaxX Then rMaxX = p(0)
            If p(1) > rMaxY Then rMaxY = p(1)
        Next
        ' 范围线在凹点/凸点可能自交或带退化回折，直接拿原始环建 Wipeout 会让 ZWCAD
        ' 的块范围异常放大；先用 Clipper 做一次 NonZero 联合清理，得到合法简单边界再建遮罩。
        Dim cleaned As PathsD = Nothing
        Try
            Dim path As New PathD()
            For Each p As Point2d In raw
                path.Add(New PointD(p.X, p.Y))
            Next
            Dim subject As New PathsD()
            subject.Add(path)
            Dim cl As New ClipperD(4)
            cl.AddSubject(subject)
            cleaned = New PathsD()
            cl.Execute(ClipType.Union, FillRule.NonZero, cleaned)
        Catch
            cleaned = Nothing
        End Try
        If cleaned IsNot Nothing AndAlso cleaned.Count > 0 Then
            For Each path As PathD In cleaned
                If path.Count < 3 Then Continue For
                Dim pts As New Point2dCollection()
                Dim rp As New List(Of Point2d)()
                For Each q As PointD In path
                    rp.Add(New Point2d(q.x, q.y))
                Next
                For Each p As Point2d In GeometryHelper.RdpSimplify(rp, 0.1)
                    pts.Add(p)
                Next
                If pts.Count < 3 Then Continue For
                Dim w As New Wipeout()
                w.SetFrom(pts, Vector3d.ZAxis)
                btr.AppendEntity(w)
                tr.AddNewlyCreatedDBObject(w, True)
                count += 1
            Next
            Return count
        End If
        Dim rawPts As New Point2dCollection()
        For Each p As Point2d In GeometryHelper.RdpSimplify(raw, 0.1)
            rawPts.Add(p)
        Next
        If rawPts.Count < 3 Then Return 0
        Dim w2 As New Wipeout()
        w2.SetFrom(rawPts, Vector3d.ZAxis)
        ' 边框开关不能写 w.HasFrame：ZWCAD 里那个属性是未实现桩（赋值直接抛 NotImplementedException），
        ' 只能靠系统变量 WIPEOUTFRAME 控制，见 HideWipeoutFrame。
        btr.AppendEntity(w2)
        tr.AddNewlyCreatedDBObject(w2, True)
        Return count + 1
    End Function

    ''' <summary>
    ''' 遮罩实体范围守卫：ZWCAD 对自交/异常遮罩可能给出远超边界环的块范围，
    ''' 一旦发现 GeometricExtents 超出环包围盒就丢掉这个 Wipeout。
    ''' </summary>
    Private Shared Function WipeoutExtentsSane(w As Wipeout, minX As Double, minY As Double,
                                               maxX As Double, maxY As Double) As Boolean
        Try
            Dim e As Extents3d = w.GeometricExtents
            Dim tol As Double = Math.Max(0.05, Math.Max(maxX - minX, maxY - minY) * 0.02)
            If e.MinPoint.X < minX - tol OrElse e.MinPoint.Y < minY - tol OrElse
               e.MaxPoint.X > maxX + tol OrElse e.MaxPoint.Y > maxY + tol Then Return False
            Return True
        Catch
            ' 某些 ZWCAD 版本读不到范围时，不因检查失败阻止正常遮罩
            Return True
        End Try
    End Function

    ''' <summary>关掉遮罩边框：WIPEOUTFRAME=0（不显示不打印）。原本已是 0 就不动，避免反复刷提示。</summary>
    Private Shared Sub HideWipeoutFrame(ed As Editor)
        Try
            If Convert.ToInt32(Application.GetSystemVariable("WIPEOUTFRAME")) <> 0 Then
                Application.SetSystemVariable("WIPEOUTFRAME", 0)
                ed.WriteMessage(vbLf & prefix_name & "遮罩边框已关（WIPEOUTFRAME 置 0）；要显示边框时手动改回 1。")
            End If
        Catch
            ' 变量名不存在或被锁就跳过：遮罩照插，只是可能带边框
        End Try
    End Sub

    ''' <summary>平面多段线入块：Z 恒为 0，指定图层/颜色/全局宽度/线型，linetype 为空则不设线型。</summary>
    Private Shared Sub AddPlanPolyline(btr As BlockTableRecord, tr As Transaction, pts As List(Of Point2d),
                                       layerName As String, aci As Integer, width As Double,
                                       linetype As String, closed As Boolean)
        Dim pl As New Polyline(pts.Count)
        For k As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(k, pts(k), 0.0, 0.0, 0.0)
        Next
        pl.Elevation = 0.0
        If width > 0.0 Then pl.ConstantWidth = width
        pl.Closed = closed
        ' 线型连续生成（PLINEGEN=1）：示坡线是「形状+线段」的复杂线型，一个循环约 3.6 m；
        ' 圆弧段按射线加密到 0.5 m 一个节点，逐段重铺线型时每段只剩图案碎片，齿就整段都不出现。
        ' 连续生成后图案跨顶点接着铺，弧段与短段都能出齿。
        pl.Plinegen = True
        pl.LayerId = TextHelper.EnsureLayer(btr.Database, tr, layerName)
        pl.ColorIndex = aci
        If Not String.IsNullOrEmpty(linetype) Then
            pl.Linetype = linetype
            pl.LinetypeScale = ARROW_LT_SCALE
        End If
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>
    ''' 内存里没有 dt_plan_line 时的兜底：直接读图上本工具箱的三维多段线，按对象类型认边坡线/马道线，
    ''' 边坡线当场落图；马道线只收集（连同 XData 里的边坡编号与级别），交给 EnforceBermDir 统一定向后再画。
    ''' </summary>
    Private Shared Sub CollectPlanLinesFromDrawing(btr As BlockTableRecord, ms As BlockTableRecord, tr As Transaction,
                                                   berms As List(Of List(Of Point2d)), groups As List(Of Integer),
                                                   levels As List(Of Integer), ByRef nSlope As Integer)
        For Each id As ObjectId In ms
            Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
            Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
            If p3 Is Nothing Then Continue For
            Dim kind As String = LineKindOf(ent)
            If kind <> KIND_SLOPE AndAlso kind <> KIND_BERM Then Continue For
            Dim pts As New List(Of Point2d)()
            For Each vid As ObjectId In p3
                Dim v As Point3d = DirectCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position
                pts.Add(New Point2d(v.X, v.Y))
            Next
            If pts.Count < 2 Then Continue For
            If kind = KIND_SLOPE Then
                AddPlanPolyline(btr, tr, pts, SLOPE_LINE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                nSlope += 1
            Else
                Dim gv As Integer() = LevelLineInfo(ent)
                berms.Add(pts) : groups.Add(gv(0)) : levels.Add(gv(1))
            End If
        Next
    End Sub

    ''' <summary>马道/边坡线 XData 里的（边坡编号, 级别）；读不到给 (0, 0)。</summary>
    Private Shared Function LevelLineInfo(ent As Entity) As Integer()
        Dim res As Integer() = {0, 0}
        Dim rb As ResultBuffer = XDataHelper.Read(ent, CUT_XDATA_APP)
        If rb Is Nothing Then Return res
        Dim i As Integer = 0
        For Each tv As TypedValue In rb
            If tv.TypeCode = DxfCode.ExtendedDataInteger16 Then
                If i = 0 Then res(0) = CInt(tv.Value)
                If i = 1 Then res(1) = CInt(tv.Value) : Exit For
                i += 1
            End If
        Next
        rb.Dispose()
        Return res
    End Function

    ''' <summary>
    ''' 马道线定一次朝向，让示坡线的齿朝放坡方向。齿画在线型的左侧，而线型图案从多段线起点铺，
    ''' 所以「起点→终点」一反过来齿就落到另一侧——同一条边坡里各条线走向不一致时，图上就是有的朝左有的朝右。
    ''' 这里按边坡编号分组，组内先算一个目标走向（见 BermTargetDir），每条线再按与目标走向的点积统一对齐。
    ''' </summary>
    Private Shared Sub EnforceBermDir(berms As List(Of List(Of Point2d)), groups As List(Of Integer),
                                      levels As List(Of Integer), toeSegs As List(Of ToeSegment))
        If berms Is Nothing OrElse berms.Count = 0 Then Return
        Dim keys As New List(Of Integer)()
        For Each g As Integer In groups
            If Not keys.Contains(g) Then keys.Add(g)
        Next
        Dim target As New Dictionary(Of Integer, Point2d?)()
        For Each g As Integer In keys
            Dim pts As New List(Of List(Of Point2d))()
            Dim lvs As New List(Of Integer)()
            For i As Integer = 0 To berms.Count - 1
                If groups(i) <> g Then Continue For
                pts.Add(berms(i)) : lvs.Add(levels(i))
            Next
            ' 单级边坡的方向判断只能用本边坡段自己的坡口线；之前用全部边坡段的坡口点，
            ' 多段边坡时质心会偏到别处，导致某些马道线方向翻转、齿线朝向不一致。
            Dim gpToe As New List(Of Point2d)()
            If DsnCacheBelongsToActiveDoc() AndAlso _dsnCacheGroups IsNot Nothing AndAlso
               _dsnCacheToe IsNot Nothing AndAlso _dsnCacheVerts IsNot Nothing Then
                Dim gInfo As SlopeGroup = Nothing
                For Each sg As SlopeGroup In _dsnCacheGroups
                    If sg.No = g Then gInfo = sg : Exit For
                Next
                If gInfo IsNot Nothing Then
                    For Each ln As List(Of Point3d) In _dsnCacheToe
                        If ln Is Nothing Then Continue For
                        For Each p As Point3d In ln
                            Dim s As Double = 0.0, off As Double = 0.0
                            NearestOnAxis(_dsnCacheVerts, p.X, p.Y, s, off)
                            If s >= gInfo.StartStation - 0.05 AndAlso s <= gInfo.EndStation + 0.05 Then
                                gpToe.Add(New Point2d(p.X, p.Y))
                            End If
                        Next
                    Next
                End If
            End If
            If gpToe.Count = 0 AndAlso toeSegs IsNot Nothing Then
                For Each seg As ToeSegment In toeSegs
                    If seg.GroupNo = g AndAlso seg.Pts IsNot Nothing Then
                        For Each p As Point3d In seg.Pts
                            gpToe.Add(New Point2d(p.X, p.Y))
                        Next
                    End If
                Next
            End If
            If gpToe.Count = 0 Then gpToe = AllToePts(toeSegs)
            target(g) = BermTargetDir(pts, lvs, gpToe)
        Next
        ' 逐条对齐到目标走向：反向就整条倒序（几何不变，只翻齿的侧别）
        For i As Integer = 0 To berms.Count - 1
            Dim dv As Point2d? = target(groups(i))
            If Not dv.HasValue Then Continue For
            Dim d As Point2d = dv.Value
            Dim p As List(Of Point2d) = berms(i)
            If p.Count < 2 Then Continue For
            If (p(p.Count - 1).X - p(0).X) * d.X + (p(p.Count - 1).Y - p(0).Y) * d.Y < 0.0 Then p.Reverse()
        Next
    End Sub

    ''' <summary>
    ''' 一组马道线（同一条边坡）的示坡线目标走向：取组内最长那条的弦当基准方向，
    ''' 再让放坡方向落在它的左侧（叉积 &gt; 0），否则把基准方向反转；齿在左侧，就朝放坡方向了。
    ''' </summary>
    Private Shared Function BermTargetDir(pts As List(Of List(Of Point2d)), levels As List(Of Integer),
                                          toePts As List(Of Point2d)) As Point2d?
        Dim best As List(Of Point2d) = Nothing
        Dim bestLen As Double = -1.0
        For Each p As List(Of Point2d) In pts
            If p.Count < 2 Then Continue For
            Dim len As Double = Math.Sqrt((p(p.Count - 1).X - p(0).X) ^ 2 + (p(p.Count - 1).Y - p(0).Y) ^ 2)
            If len > bestLen Then bestLen = len : best = p
        Next
        If best Is Nothing Then Return Nothing
        Dim dx As Double = best(best.Count - 1).X - best(0).X
        Dim dy As Double = best(best.Count - 1).Y - best(0).Y
        Dim nv As Point2d? = BermOutward(pts, levels, toePts)
        If Not nv.HasValue Then Return New Point2d(dx, dy)
        Dim n As Point2d = nv.Value
        If dx * n.Y - dy * n.X >= 0.0 Then Return New Point2d(dx, dy)
        Return New Point2d(-dx, -dy)
    End Function

    ''' <summary>
    ''' 放坡方向（外法线）：边坡是自设计面往外逐级放的，所以「最低级马道质心 → 最高级马道质心」就是朝外；
    ''' 组内只有一级时退到坡口线质心（坡口在最外）。取不到返回 Nothing。
    ''' </summary>
    Private Shared Function BermOutward(pts As List(Of List(Of Point2d)), levels As List(Of Integer),
                                        toePts As List(Of Point2d)) As Point2d?
        Dim lo As Integer = Integer.MaxValue, hi As Integer = Integer.MinValue
        For Each lv As Integer In levels
            lo = Math.Min(lo, lv) : hi = Math.Max(hi, lv)
        Next
        Dim av As Point2d? = LevelCentroid(pts, levels, lo)
        Dim bv As Point2d? = If(hi > lo, LevelCentroid(pts, levels, hi), New Point2d?())
        If Not bv.HasValue Then bv = AvgPt(toePts)
        If Not av.HasValue OrElse Not bv.HasValue Then Return Nothing
        Dim nx As Double = bv.Value.X - av.Value.X, ny As Double = bv.Value.Y - av.Value.Y
        Dim len As Double = Math.Sqrt(nx * nx + ny * ny)
        If len <= 1.0E-9 Then Return Nothing
        Return New Point2d(nx / len, ny / len)
    End Function

    ''' <summary>某一级所有马道线节点的质心；该级没有线返回 Nothing。</summary>
    Private Shared Function LevelCentroid(pts As List(Of List(Of Point2d)), levels As List(Of Integer),
                                          level As Integer) As Point2d?
        Dim all As New List(Of Point2d)()
        For i As Integer = 0 To pts.Count - 1
            If levels(i) = level Then all.AddRange(pts(i))
        Next
        Return AvgPt(all)
    End Function

    ''' <summary>点表质心；空表返回 Nothing。</summary>
    Private Shared Function AvgPt(pts As List(Of Point2d)) As Point2d?
        If pts Is Nothing OrElse pts.Count = 0 Then Return Nothing
        Dim sx As Double = 0.0, sy As Double = 0.0
        For Each p As Point2d In pts
            sx += p.X : sy += p.Y
        Next
        Return New Point2d(sx / pts.Count, sy / pts.Count)
    End Function

    ''' <summary>所有坡口线的节点摊平（算外法线用）。</summary>
    Private Shared Function AllToePts(toeSegs As List(Of ToeSegment)) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        If toeSegs Is Nothing Then Return res
        For Each seg As ToeSegment In toeSegs
            If seg.Pts Is Nothing Then Continue For
            For Each p As Point3d In seg.Pts
                res.Add(New Point2d(p.X, p.Y))
            Next
        Next
        Return res
    End Function

    ''' <summary>边界环（X/Y 成对）转平面点表。</summary>
    Private Shared Function RingPts(ring As List(Of Double())) As List(Of Point2d)
        Dim res As New List(Of Point2d)(ring.Count)
        For Each p As Double() In ring
            res.Add(New Point2d(p(0), p(1)))
        Next
        Return res
    End Function

End Class
