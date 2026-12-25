Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：hwgef  方格网法土方量。
''' 输入：一条首尾相连的多段线（计算范围）、设计高程（水平面）、两点（连线为方格网一个方向，其垂直方向为另一方向）。
''' 做法：按指定方向布置 5 m × 5 m 方格网；方格与范围求交，交块内按三角形分布地形高程（数模内插）；
'''       每个三角形按“三角棱柱法”由设计面与地面的高差求挖方、填方，高差变号的三角形沿零线分开计算，
'''       零线段相连即挖填分界线。无数模覆盖的三角形不计入土方量，其面积单独报出。
''' 输出：方格网（范围以内部分）、挖填零线；命令栏报挖方量、填方量。
''' 不支持自相交多段线与带孔洞的范围。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const GE_GRID As Double = 5.0   ' 网格间距默认值
    Private Const GE_H_TOL As Double = 1.0E-9
    Private Const LAYER_GRID As String = "HW_方格网_网格"
    Private Const LAYER_CORNER_TXT As String = "HW_方格网_角点标注"
    Private Const LAYER_CUT_TXT As String = "HW_方格网_挖方量"
    Private Const LAYER_FILL_TXT As String = "HW_方格网_填方量"
    Private Const LAYER_ZERO As String = "HW_方格网_零线"
    Private Const LAYER_RESULT As String = "HW_方格网_计算结果"
    Private Const GE_RESULT_H As Double = 2.0   ' 计算结果文字默认字高

    <CommandMethod("TNGRD")>
    Public Sub GridEarthwork()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "方格网法土方量 hwgef")

        Dim pts As List(Of Point2d) = SelectClosedPolyline(db, ed)
        If pts Is Nothing Then Return

        Dim dr As PromptDoubleResult = ed.GetDouble(New PromptDoubleOptions(vbLf & prefix_name & "输入设计高程: ") With {
            .AllowNegative = True, .AllowZero = True})
        If dr.Status <> PromptStatus.OK Then Return
        Dim designZ As Double = dr.Value

        ' 网格间距：默认 5，必须为数字、大于 0 且小于 50
        Dim grid As Double
        Do
            Dim gr As PromptDoubleResult = ed.GetDouble(New PromptDoubleOptions(vbLf & prefix_name & "输入网格间距<5>: ") With {
                .AllowNegative = False, .AllowZero = False, .DefaultValue = GE_GRID, .UseDefaultValue = True})
            If gr.Status <> PromptStatus.OK Then Return
            grid = gr.Value
            If grid <= 0.0 OrElse grid >= 50.0 Then
                ed.WriteMessage(vbLf & prefix_name & "网格间距必须大于 0 且小于 50 m，请重新输入。")
            End If
        Loop While grid <= 0.0 OrElse grid >= 50.0

        Dim r1 As PromptPointResult = ed.GetPoint(New PromptPointOptions(vbLf & prefix_name & "方格网方向：指定第一点: "))
        If r1.Status <> PromptStatus.OK Then Return
        Dim o2 As New PromptPointOptions(vbLf & prefix_name & "指定第二点（两点连线为方格网一个方向）: ")
        o2.BasePoint = r1.Value
        Dim r2 As PromptPointResult = ed.GetPoint(o2)
        If r2.Status <> PromptStatus.OK Then Return
        Dim dx As Double = r2.Value.X - r1.Value.X, dy As Double = r2.Value.Y - r1.Value.Y
        Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
        If len < TSA_TOL Then
            ed.WriteMessage(vbLf & prefix_name & "两点重合，无法确定方向，已退出。")
            Return
        End If

        Dim m As TerrainModel = TinModelManager.Resolve(db, ed)
        If m Is Nothing Then Return

        ' 局部坐标：u 沿两点连线方向，v 沿其垂直方向；方格网原点取范围最小角并向 5 m 取整
        Dim ux As Double = dx / len, uy As Double = dy / len
        Dim ox As Double = r1.Value.X, oy As Double = r1.Value.Y
        Dim uMin As Double = Double.MaxValue, vMin As Double = Double.MaxValue, uMax As Double = Double.MinValue, vMax As Double = Double.MinValue
        For Each p As Point2d In pts
            Dim u As Double = (p.X - ox) * ux + (p.Y - oy) * uy, v As Double = -(p.X - ox) * uy + (p.Y - oy) * ux
            uMin = Math.Min(uMin, u) : uMax = Math.Max(uMax, u) : vMin = Math.Min(vMin, v) : vMax = Math.Max(vMax, v)
        Next
        uMin = Math.Floor(uMin / grid) * grid : vMin = Math.Floor(vMin / grid) * grid

        If PolygonArea(pts) < 0 Then pts.Reverse()
        Dim scope As List(Of Point2d()) = Triangulate(pts)
        Dim sBB As New List(Of Double())()       ' 各范围三角形的包围盒 (minX,minY,maxX,maxY)
        For Each s As Point2d() In scope
            sBB.Add(New Double() {Math.Min(s(0).X, Math.Min(s(1).X, s(2).X)), Math.Min(s(0).Y, Math.Min(s(1).Y, s(2).Y)),
                                  Math.Max(s(0).X, Math.Max(s(1).X, s(2).X)), Math.Max(s(0).Y, Math.Max(s(1).Y, s(2).Y))})
        Next

        Dim r As New GeResult()
        Dim gridLines As New List(Of Point2d)()
        Dim cellVols As New Dictionary(Of Long, Double())()  ' 方格键 → {中心X, 中心Y, 挖方量, 填方量}（跨多个范围三角形时累加到同一格）
        Dim cornerVals As New List(Of Double())() ' 每个在范围内的方格角点：{X, Y, 设计高程, 地面高程, 高差}
        Dim cornerSeen As New HashSet(Of Long)()
        Dim gridSeen As New HashSet(Of Long)()
        Dim quad As New List(Of Point2d)(4)
        Dim nu As Integer = CInt(Math.Ceiling((uMax - uMin) / grid)), nv As Integer = CInt(Math.Ceiling((vMax - vMin) / grid))
        For iu As Integer = 0 To nu - 1
            For iv As Integer = 0 To nv - 1
                Dim u As Double = uMin + iu * grid, v As Double = vMin + iv * grid
                ' 方格四角（逆时针）：(u,v) (u+g,v) (u+g,v+g) (u,v+g)
                quad.Clear()
                For Each uv As Point2d In New Point2d() {New Point2d(u, v), New Point2d(u + grid, v),
                                                            New Point2d(u + grid, v + grid), New Point2d(u, v + grid)}
                    quad.Add(New Point2d(ox + ux * uv(0) - uy * uv(1), oy + uy * uv(0) + ux * uv(1)))
                Next
                Dim ckey As Long = CLng(iu) * 100000L + iv
                Dim cellCut As Double = 0.0, cellFill As Double = 0.0, cellArea As Double = 0.0
                Dim qBB As Double() = {Math.Min(quad(0).X, quad(2).X), Math.Min(quad(0).Y, quad(2).Y),
                                       Math.Max(quad(0).X, quad(2).X), Math.Max(quad(0).Y, quad(2).Y)}
                For k As Integer = 0 To scope.Count - 1
                    Dim sb As Double() = sBB(k)
                    If sb(2) < qBB(0) OrElse sb(0) > qBB(2) OrElse sb(3) < qBB(1) OrElse sb(1) > qBB(3) Then Continue For
                    Dim piece As List(Of Point2d) = ClipConvex(quad, scope(k))
                    If piece.Count < 3 Then Continue For
                    ' 角点标注数据（四角去重），无数模覆盖的角点跳过
                    For Each cp As Point2d In quad
                        Dim ck As Long = ZeroKey(cp)
                        If cornerSeen.Contains(ck) Then Continue For
                        Dim g As Double? = m.ElevateAtD(cp.X, cp.Y)
                        If g.HasValue Then
                            cornerSeen.Add(ck)
                            cornerVals.Add(New Double() {cp.X, cp.Y, designZ, g.Value, designZ - g.Value})
                        End If
                    Next
                    ' 只画与方格网方向平行的边（交块边界沿范围剖分三角形的斜边会产生贯穿全图的斜线，一并滤掉）
                    For j As Integer = 0 To piece.Count - 1
                        Dim pa As Point2d = piece(j), pb As Point2d = piece((j + 1) Mod piece.Count)
                        Dim ex As Double = pb.X - pa.X, ey As Double = pb.Y - pa.Y
                        Dim along As Double = Math.Abs(ex * ux + ey * uy), perp As Double = Math.Abs(ex * uy - ey * ux)
                        If Math.Min(along, perp) > TSA_TOL Then Continue For
                        Dim ka As Long = ZeroKey(pa), kb As Long = ZeroKey(pb)
                        Dim gk As Long = Math.Min(ka, kb) * 1000003L + Math.Max(ka, kb)
                        If Not gridSeen.Add(gk) Then Continue For
                        gridLines.Add(pa) : gridLines.Add(pb)
                    Next
                    ' 交块扇形剖分，逐三角形按三角棱柱法计算（用前后总量差得到本块的挖方、填方）
                    Dim cut0 As Double = r.Cut, fill0 As Double = r.Fill
                    Dim h(piece.Count - 1) As Double
                    For j As Integer = 1 To piece.Count - 1
                        h(j) = HeightDiff(m, piece(j), designZ)
                    Next
                    Dim h0 As Double = HeightDiff(m, piece(0), designZ)
                    ' 最大挖方深度、最大填方高度（取各采样点高差）
                    For j As Integer = 0 To piece.Count - 1
                        Dim hj As Double = If(j = 0, h0, h(j))
                        If hj > r.MaxFill Then r.MaxFill = hj
                        If -hj > r.MaxCut Then r.MaxCut = -hj
                    Next
                    For j As Integer = 1 To piece.Count - 2
                        AddPrism(piece(0), piece(j), piece(j + 1), h0, h(j), h(j + 1), r)
                    Next
                    cellCut += r.Cut - cut0 : cellFill += r.Fill - fill0 : cellArea += 1.0
                Next
                If cellArea > 0.0 Then
                    Dim cc As Point2d = New Point2d((quad(0).X + quad(2).X) / 2.0, (quad(0).Y + quad(2).Y) / 2.0)
                    cellVols(ckey) = New Double() {cc.X, cc.Y, cellCut, cellFill}
                End If
            Next
        Next

        ' 各要素分图层、颜色随层
        Dim cCut As [String] = "挖方量：" & r.Cut.ToString("N1", CultureInfo.InvariantCulture) & " m³"
        Dim cCutArea As [String] = "挖方投影面积：" & r.CutArea.ToString("N1", CultureInfo.InvariantCulture) & " m²"
        Dim cCutMax As [String] = "最大挖方深度：" & r.MaxCut.ToString("0.00", CultureInfo.InvariantCulture) & " m"
        Dim cFill As [String] = "填方量：" & r.Fill.ToString("N1", CultureInfo.InvariantCulture) & " m³"
        Dim cFillArea As [String] = "填方投影面积：" & r.FillArea.ToString("N1", CultureInfo.InvariantCulture) & " m²"
        Dim cFillMax As [String] = "最大填方高度：" & r.MaxFill.ToString("0.00", CultureInfo.InvariantCulture) & " m"
        Dim cNet As [String] = "挖填净量：" & (r.Fill - r.Cut).ToString("N1", CultureInfo.InvariantCulture) & " m³（正为填方，负为挖方）"
        Dim cHead As [String] = "方格网法土方量计算"
        Dim cPara As [String] = "设计高程：" & designZ.ToString("0.###", CultureInfo.InvariantCulture) & " m，方格 " &
                                grid.ToString("0.#", CultureInfo.InvariantCulture) & " m × " &
                                grid.ToString("0.#", CultureInfo.InvariantCulture) & " m"
        Dim lines As New List(Of String)() From {cHead, cPara, cCut, cCutArea, cCutMax, cFill, cFillArea, cFillMax, cNet}

        ' 绘图
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            TextHelper.EnsureLayer(db, tr, LAYER_ZERO, 1)      ' 零线红、网格黑（7），均随层
            TextHelper.EnsureLayer(db, tr, LAYER_CUT_TXT, 6)   ' 挖方洋红
            TextHelper.EnsureLayer(db, tr, LAYER_FILL_TXT, 4)  ' 填方青色
            Dim one As New List(Of Point2d)(2)
            For i As Integer = 0 To gridLines.Count - 2 Step 2
                one.Clear() : one.Add(gridLines(i)) : one.Add(gridLines(i + 1))
                DrawPolyline2d(btr, tr, db, LAYER_GRID, one, 0, 0.0)
            Next
            For i As Integer = 0 To r.ZeroSegs.Count - 2 Step 2
                one.Clear() : one.Add(r.ZeroSegs(i)) : one.Add(r.ZeroSegs(i + 1))
                DrawPolyline2d(btr, tr, db, LAYER_ZERO, one, 0, 0.3)
            Next
            ' 挖方、填方区域重心处标注“挖方”“填方”
            Dim span As Double = Math.Max(uMax - uMin, vMax - vMin)
            Dim th As Double = Math.Max(2.5, span / 30.0)
            If r.CutArea > 0.0 Then
                TextHelper.AddText(btr, tr, db, "挖方", th, New Point3d(r.CutCx / r.CutArea, r.CutCy / r.CutArea, 0.0), 0.0,
                                   TextHorizontalMode.TextCenter, TextVerticalMode.TextVerticalMid, LAYER_CUT_TXT)
            End If
            If r.FillArea > 0.0 Then
                TextHelper.AddText(btr, tr, db, "填方", th, New Point3d(r.FillCx / r.FillArea, r.FillCy / r.FillArea, 0.0), 0.0,
                                   TextHorizontalMode.TextCenter, TextVerticalMode.TextVerticalMid, LAYER_FILL_TXT)
            End If
            ' 飞时达风格标注：角点写设计高程与地面高程、高差；方格中心写挖方量、填方量
            Dim thC As Double = 0.5, thV As Double = 1.0
            Dim rot As Double = Math.Atan2(uy, ux)   ' 文字沿方格网布置方向
            Dim off As Double = grid * 0.16
            For Each cv As Double() In cornerVals
                Dim p As New Point3d(cv(0), cv(1), 0.0)
                TextHelper.AddText(btr, tr, db, cv(2).ToString("0.00", CultureInfo.InvariantCulture), thC, p, rot,
                                   TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom, LAYER_CORNER_TXT)
                TextHelper.AddText(btr, tr, db, cv(3).ToString("0.00", CultureInfo.InvariantCulture), thC, p, rot,
                                   TextHorizontalMode.TextLeft, TextVerticalMode.TextTop, LAYER_CORNER_TXT)
                TextHelper.AddText(btr, tr, db, cv(4).ToString("+0.00;-0.00", CultureInfo.InvariantCulture), thC, p, rot,
                                   TextHorizontalMode.TextRight, TextVerticalMode.TextBottom, LAYER_CORNER_TXT)
            Next
            For Each kv As KeyValuePair(Of Long, Double()) In cellVols
                Dim cvol As Double() = kv.Value
                Dim two As Integer = If(cvol(2) > 0.05, 1, 0) + If(cvol(3) > 0.05, 1, 0)
                If two = 0 Then Continue For
                Dim p As New Point3d(cvol(0), cvol(1), 0.0)
                If cvol(2) > 0.05 Then
                    TextHelper.AddText(btr, tr, db, cvol(2).ToString("N1", CultureInfo.InvariantCulture), thV,
                                       New Point3d(p.X, p.Y + If(two = 2, off, 0.0), 0.0), rot,
                                       TextHorizontalMode.TextCenter, TextVerticalMode.TextVerticalMid, LAYER_CUT_TXT)
                End If
                If cvol(3) > 0.05 Then
                    TextHelper.AddText(btr, tr, db, cvol(3).ToString("N1", CultureInfo.InvariantCulture), thV,
                                       New Point3d(p.X, p.Y - If(two = 2, off, 0.0), 0.0), rot,
                                       TextHorizontalMode.TextCenter, TextVerticalMode.TextVerticalMid, LAYER_FILL_TXT)
                End If
            Next
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "设计高程 " & designZ.ToString("0.###", CultureInfo.InvariantCulture) &
                        "，方格 " & grid.ToString("0.#", CultureInfo.InvariantCulture) & " m × " &
                        grid.ToString("0.#", CultureInfo.InvariantCulture) & " m")
        ed.WriteMessage(vbLf & prefix_name & "挖方量：" & r.Cut.ToString("N1", CultureInfo.InvariantCulture) & " m³    挖方投影面积：" &
                        r.CutArea.ToString("N1", CultureInfo.InvariantCulture) & " m²    最大挖方深度：" &
                        r.MaxCut.ToString("0.00", CultureInfo.InvariantCulture) & " m")
        ed.WriteMessage(vbLf & prefix_name & "填方量：" & r.Fill.ToString("N1", CultureInfo.InvariantCulture) & " m³    填方投影面积：" &
                        r.FillArea.ToString("N1", CultureInfo.InvariantCulture) & " m²    最大填方高度：" &
                        r.MaxFill.ToString("0.00", CultureInfo.InvariantCulture) & " m")
        ed.WriteMessage(vbLf & prefix_name & "挖填净量：" & (r.Fill - r.Cut).ToString("N1", CultureInfo.InvariantCulture) &
                        " m³（正为填方，负为挖方）")
        If r.NoData > 0.01 Then
            ed.WriteMessage(vbLf & prefix_name & "其中数模未覆盖 " & r.NoData.ToString("N2", CultureInfo.InvariantCulture) &
                            " m²（未计入土方量）。")
        End If

        ' 计算结果文字：用户指定绘图区域左下角，按行自下而上绘制
        Dim pr As PromptPointResult = ed.GetPoint(New PromptPointOptions(vbLf & prefix_name & "指定计算结果绘图区域左下角: "))
        If pr.Status <> PromptStatus.OK Then Return
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim stepY As Double = GE_RESULT_H * 1.6
            For i As Integer = 0 To lines.Count - 1
                Dim y As Double = pr.Value.Y + (lines.Count - 1 - i) * stepY
                TextHelper.AddText(btr, tr, db, lines(i), GE_RESULT_H, New Point3d(pr.Value.X, y, 0.0), 0.0,
                                   TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom, LAYER_RESULT)
            Next
            tr.Commit()
        End Using
    End Sub

    ''' <summary>方格网法计算结果：挖/填方量、投影面积、最大深度/高度、零线、面域重心（Σ面积×坐标）。</summary>
    Private Class GeResult
        Public Cut As Double, Fill As Double, NoData As Double
        Public CutArea As Double, FillArea As Double, MaxCut As Double, MaxFill As Double
        Public CutCx As Double, CutCy As Double, FillCx As Double, FillCy As Double
        Public ZeroSegs As New List(Of Point2d)(), ZeroKeys As New HashSet(Of Long)()
    End Class

    ''' <summary>单选首尾相连的多段线并返回其平面顶点（统一为闭合、不含重复末点）；失败返回 Nothing。</summary>
    Private Shared Function SelectClosedPolyline(db As Database, ed As Editor) As List(Of Point2d)
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "选择首尾相连的多段线: ")
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline3d), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return Nothing
        Dim pts As New List(Of Point2d)()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = CType(tr.GetObject(res.ObjectId, OpenMode.ForRead), Entity)
            Dim lw As Polyline = TryCast(ent, Polyline)
            If lw IsNot Nothing Then
                For i As Integer = 0 To lw.NumberOfVertices - 1
                    Dim p As Point3d = lw.GetPoint3dAt(i) : pts.Add(New Point2d(p.X, p.Y))
                Next
                If Not lw.Closed AndAlso Not CheckClosed(pts, ed) Then Return Nothing
            Else
                Dim p3 As Polyline3d = CType(ent, Polyline3d)
                For Each vid As ObjectId In p3
                    Dim p As Point3d = CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position
                    pts.Add(New Point2d(p.X, p.Y))
                Next
                If Not p3.Closed AndAlso Not CheckClosed(pts, ed) Then Return Nothing
            End If
            tr.Commit()
        End Using
        Return If(pts.Count < 3, Nothing, pts)
    End Function

    ''' <summary>设计面与地面的高差（设计 − 地面，正为填方）；无数模覆盖返回 NaN。</summary>
    Private Shared Function HeightDiff(m As TerrainModel, p As Point2d, designZ As Double) As Double
        Dim g As Double? = m.ElevateAtD(p.X, p.Y)
        Return If(g.HasValue, designZ - g.Value, Double.NaN)
    End Function

    ''' <summary>三角棱柱法：一个地形三角形（三个顶点处设计 − 地面的高差 h）上的挖方、填方。
    ''' 高差同号整体计算；变号时沿零线分成“单独一侧的小三角形 + 其余四边形（再剖成两个三角形）”。</summary>
    Private Shared Sub AddPrism(a As Point2d, b As Point2d, c As Point2d, ha As Double, hb As Double, hc As Double, r As GeResult)
        Dim area As Double = Math.Abs(Cross(a, b, c)) / 2.0
        If area < TSA_TOL Then Return
        If Double.IsNaN(ha) OrElse Double.IsNaN(hb) OrElse Double.IsNaN(hc) Then r.NoData += area : Return
        ' 顶点轮换：让单独一侧的顶点排在首位 a
        Dim sa As Boolean = ha > GE_H_TOL, sb As Boolean = hb > GE_H_TOL, sc As Boolean = hc > GE_H_TOL
        If sa = sb AndAlso sb = sc Then
            AddPart(a, b, c, area, (ha + hb + hc) / 3.0, sa, r)
            Return
        End If
        If sa = sc Then
            AddPrism(b, c, a, hb, hc, ha, r) : Return
        ElseIf sa = sb Then
            AddPrism(c, a, b, hc, ha, hb, r) : Return
        End If
        ' 零线与两条边的交点
        Dim t1 As Double = ha / (ha - hb), t2 As Double = ha / (ha - hc)
        Dim p1 As Point2d = New Point2d(a.X + (b.X - a.X) * t1, a.Y + (b.Y - a.Y) * t1)
        Dim p2 As Point2d = New Point2d(a.X + (c.X - a.X) * t2, a.Y + (c.Y - a.Y) * t2)
        ' 相邻三角形会算出同一段零线，按端点查重
        Dim k1 As Long = ZeroKey(p1) * 4000006L + ZeroKey(p2), k2 As Long = ZeroKey(p2) * 4000006L + ZeroKey(p1)
        If Not (r.ZeroKeys.Contains(k1) OrElse r.ZeroKeys.Contains(k2)) Then
            r.ZeroSegs.Add(p1) : r.ZeroSegs.Add(p2) : r.ZeroKeys.Add(k1)
        End If
        AddPart(a, p1, p2, area * t1 * t2, ha / 3.0, sa, r)
        AddPart(p1, b, c, Math.Abs(Cross(p1, b, c)) / 2.0, (hb + hc) / 3.0, sb, r)
        AddPart(p1, c, p2, Math.Abs(Cross(p1, c, p2)) / 2.0, hc / 3.0, sc, r)
    End Sub

    ''' <summary>累计一个同号三角形：体积 = 平面面积 × 平均高差；同时累计投影面积与重心。
    ''' isFill=True 为填方（设计面高于地面）。</summary>
    Private Shared Sub AddPart(a As Point2d, b As Point2d, c As Point2d, area As Double, meanH As Double, isFill As Boolean, r As GeResult)
        If area < TSA_TOL Then Return
        Dim cx As Double = (a.X + b.X + c.X) / 3.0 * area, cy As Double = (a.Y + b.Y + c.Y) / 3.0 * area
        If isFill Then
            r.Fill += area * meanH : r.FillArea += area : r.FillCx += cx : r.FillCy += cy
        Else
            r.Cut -= area * meanH : r.CutArea += area : r.CutCx += cx : r.CutCy += cy
        End If
    End Sub

    ''' <summary>零线端点查重键：坐标按 0.001 取整后各自对大素数取模再组合（坐标数值很大时不会溢出）。</summary>
    Private Shared Function ZeroKey(p As Point2d) As Long
        Dim ix As Long = CLng(Math.Round(p.X * 1000.0)) Mod 2000003L, iy As Long = CLng(Math.Round(p.Y * 1000.0)) Mod 2000003L
        Return ix * 2000003L + iy
    End Function

    End Class
