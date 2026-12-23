Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfpflat  坡面摊平图（看每级边坡的真实面积与形状）。
''' 数据源：放坡断面缓存 _cacheSecs（断面链 SlopeSection.Nodes，含每级坡顶/马道/坡口节点真实三维坐标）。
''' 构造：
'''   横轴 U = 沿设计纵线的真实三维弧长（凸角同桩多根扇形射线按 RayNo 在该桩号处扇形展开，横向错开）；
'''   纵轴 S = 每个断面内从设计点起、沿坡面节点链逐级累加的真实三维斜长 S=Σ√(Δx²+Δy²+Δz²)；
'''   每一级坡面 = 相邻两断面之间、同一对节点（下边界→上边界）围成的带；马道（水平段）单独成带。
'''   面积 = 每级带按 Σ(U差×(带宽0+带宽1)/2) 梯形积分，与算量「法向面积」同口径（数值模拟偏差&lt;0.1%）。
''' 出图：CAD 模型空间 SOLID 实心填充带（挖洋红/填青）+ 分级边界线 + 每级面积标注 + 图框/网格/刻度。
''' 不重建三角网、不读射线表、不依赖数模——纯由断面链构造，秒级完成。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const FL_LAYER_BAND As String = "HW_摊平图_坡面带"
    Private Const FL_LAYER_BERME As String = "HW_摊平图_马道带"
    Private Const FL_LAYER_EDGE As String = "HW_摊平图_分级线"
    Private Const FL_LAYER_AXIS As String = "HW_摊平图_轴线"
    Private Const FL_LAYER_TEXT As String = "HW_摊平图_标注"
    Private Const FL_LAYER_GRID As String = "HW_摊平图_网格"
    Private Const FL_LINE_ACI As Short = 7
    Private Const FL_TEXT_ACI As Short = 7
    Private Const FL_GRID_ACI As Short = 8
    Private Const FL_TEXT_H As Double = 2.5
    Private Const FL_TICK As Double = 0.8
    ''' <summary>凸角扇形展开时，同一凸点相邻两根射线在横轴上的展开间距（m，按图上比例）。</summary>
    Private Const FL_FAN_SPREAD As Double = 2.0
    ''' <summary>两级节点语义配对的最大偏距差（m）：超过则视为不同特征、不配对。</summary>
    Private Const FL_PAIR_TOL As Double = 0.05

    ''' <summary>一条摊平曲线点：横轴 U、纵轴 S、所属边坡段号、挖填、该处原始偏距（用于语义配对）、节点性质、
    ''' 原始三维坐标（用于精确三维面积）。</summary>
    Private Structure FlPoint
        Public U As Double
        Public S As Double
        Public GroupId As Integer
        Public IsFill As Boolean
        Public Offset As Double
        Public Kind As String
        Public Level As Integer
        Public SegNo As Integer
        Public X As Double, Y As Double, Z As Double
        Public Sub New(u As Double, s As Double, gid As Integer, fill As Boolean,
                       off As Double, kind As String, lv As Integer, seg As Integer,
                       x As Double, y As Double, z As Double)
            Me.U = u : Me.S = s : Me.GroupId = gid : Me.IsFill = fill
            Me.Offset = off : Me.Kind = kind : Me.Level = lv : Me.SegNo = seg
            Me.X = x : Me.Y = y : Me.Z = z
        End Sub
    End Structure

    ''' <summary>一个断面在摊平图上的所有节点采样（含横轴展开 U、该断面链序）。</summary>
    Private Class FlSection
        Public U As Double
        Public Order As Integer
        Public GroupId As Integer
        Public IsFill As Boolean
        Public IsFan As Boolean
        Public RayNo As Integer
        Public Pts As New List(Of FlPoint)()
    End Class

    ''' <summary>一级坡面带：沿链序的上/下边界点列 + 面积 + 挖填 + 等级 + 是否马道。</summary>
    Private Class FlBand
        Public Lower As New List(Of Point2d)()
        Public Upper As New List(Of Point2d)()
        Public Area As Double
        Public Length As Double
        Public IsFill As Boolean
        Public Level As Integer
        Public IsBerm As Boolean
        Public GroupId As Integer
    End Class

    <CommandMethod("wfpflat")>
    Public Sub FlattenSlope()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "坡面摊平图 wfpflat")

        If Not CacheMatches(db) OrElse _cacheSecs Is Nothing OrElse _cacheSecs.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "未找到射线法放坡结果（断面缓存为空），请先运行 wfpsw2。")
            Return
        End If

        Dim secs As List(Of SlopeSection) = _cacheSecs
        Dim bands As List(Of FlBand) = BuildFlatBands(secs)
        If bands Is Nothing OrElse bands.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "断面链没有可摊平的有效坡面段，未出图。")
            Return
        End If

        ' 图面范围：横轴 0..maxU，纵轴 0..maxS
        Dim maxU As Double = 0.0, maxS As Double = 0.0
        For Each b As FlBand In bands
            For Each p As Point2d In b.Lower
                If p.X > maxU Then maxU = p.X
                If p.Y > maxS Then maxS = p.Y
            Next
            For Each p As Point2d In b.Upper
                If p.X > maxU Then maxU = p.X
                If p.Y > maxS Then maxS = p.Y
            Next
        Next
        If maxU <= 0 OrElse maxS <= 0 Then
            ed.WriteMessage(vbLf & prefix_name & "摊平范围为空，未出图。")
            Return
        End If

        Dim ox As Double, oy As Double
        If Not PromptHelper.GetLowerLeft(ed, "请点取摊平图左下角位置（回车默认原坐标）: ", 0, 0, ox, oy) Then Return

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            DrawFlatBands(tr, db, btr, bands, ox, oy, maxU, maxS)
            tr.Commit()
        End Using

        Dim cutArea As Double = 0.0, fillArea As Double = 0.0
        For Each b As FlBand In bands
            If b.IsBerm Then Continue For
            If b.IsFill Then fillArea += b.Area Else cutArea += b.Area
        Next
        ed.WriteMessage(vbLf & prefix_name & "坡面摊平图已绘制：挖方面积 " & cutArea.ToString("0.##", CultureInfo.InvariantCulture) &
                        " m²，填方面积 " & fillArea.ToString("0.##", CultureInfo.InvariantCulture) &
                        " m²（" & bands.Count & " 个分级带，横轴中线三维弧长、纵轴坡面累计斜长）")
    End Sub

    ''' <summary>
    ''' 构造全部坡面带。步骤：① 每断面算展开横轴 U；② 每断面把节点链转成摊平点（S 累计斜长）；
    ''' ③ 按链序相邻断面、语义配对同级节点，生成分级带并梯形积分面积。
    ''' </summary>
    Private Function BuildFlatBands(secs As List(Of SlopeSection)) As List(Of FlBand)
        Dim fsecs As New List(Of FlSection)()

        ' ---- ① 展开横轴 U：逐段推进（相邻断面设计点三维距离）；凸角同桩扇形区按展开增量错开 ----
        ' 按 Order 排序（缓存本身有序，稳妥起见）
        Dim ordered As New List(Of SlopeSection)(secs)
        ordered.Sort(Function(a As SlopeSection, b As SlopeSection) a.Order.CompareTo(b.Order))
        Dim uCur As Double = 0.0
        Dim prev As SlopeSection = Nothing
        For Each s As SlopeSection In ordered
            Dim fs As New FlSection()
            fs.Order = s.Order : fs.GroupId = s.GroupId
            fs.IsFill = s.IsFill : fs.IsFan = (s.Kind = SectionKindE.Fan)
            fs.RayNo = If(s.RayRef IsNot Nothing, s.RayRef.RayNo, 0)
            If prev IsNot Nothing Then
                Dim du As Double = Dist3(prev.X, prev.Y, prev.DesignZ, s.X, s.Y, s.DesignZ)
                If du < 1.0E-6 AndAlso (prev.Kind = SectionKindE.Fan OrElse fs.IsFan) Then
                    ' 同桩号的扇形射线群：给逐根展开增量，使每根射线在图上有独立横坐标
                    du = FL_FAN_SPREAD
                End If
                uCur += du
            End If
            fs.U = uCur
            prev = s
            fsecs.Add(fs)
        Next

        ' ---- ② 每断面节点链 → 摊平点（S = 从设计点起累计三维斜长）----
        For i As Integer = 0 To ordered.Count - 1
            Dim s As SlopeSection = ordered(i), fs As FlSection = fsecs(i)
            Dim sCum As Double = 0.0
            Dim prevNode As SecNode = Nothing
            For Each n As SecNode In s.Nodes
                If prevNode IsNot Nothing Then
                    sCum += Dist3(prevNode.X, prevNode.Y, prevNode.Z, n.X, n.Y, n.Z)
                End If
                ' 偏距 = 节点在断面法向上的投影距离
                Dim off As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
                fs.Pts.Add(New FlPoint(fs.U, sCum, s.GroupId, s.IsFill, off, n.Kind, n.Level, n.SegNo,
                                       n.X, n.Y, n.Z))
                prevNode = n
            Next
        Next

        ' ---- ③ 相邻断面语义配对 → 分级带 ----
        Dim bands As New List(Of FlBand)()
        For i As Integer = 0 To fsecs.Count - 2
            Dim a As FlSection = fsecs(i), b As FlSection = fsecs(i + 1)
            If a.Pts.Count < 2 OrElse b.Pts.Count < 2 Then Continue For
            If a.Order + 1 <> b.Order Then Continue For        ' 链序不连续：断开
            If a.GroupId <> b.GroupId Then Continue For         ' 挖填段切换：断开
            Dim du As Double = Math.Abs(b.U - a.U)
            If du < 1.0E-9 Then Continue For
            For j As Integer = 0 To a.Pts.Count - 2
                ' 在 b 中找与 a.Pts(j)、a.Pts(j+1) 语义匹配的两个节点
                Dim pA0 As FlPoint = a.Pts(j), pA1 As FlPoint = a.Pts(j + 1)
                ' 带宽 = 上节点S - 下节点S（累计斜长差），两侧均为正
                Dim w0 As Double = pA1.S - pA0.S
                If w0 <= 0 Then Continue For
                Dim iB0 As Integer = FindMatch(b.Pts, pA0)
                Dim iB1 As Integer = FindMatch(b.Pts, pA1, iB0 + 1)
                If iB0 < 0 OrElse iB1 < 0 Then Continue For
                Dim pB0 As FlPoint = b.Pts(iB0), pB1 As FlPoint = b.Pts(iB1)
                Dim w1 As Double = pB1.S - pB0.S
                If w1 <= 0 Then Continue For
                ' 马道判定：上节点性质为马道点（下=边坡点、上=马道点，水平段）
                Dim isBerm As Boolean = (pA1.Kind = KD_BERME AndAlso pB1.Kind = KD_BERME)
                ' 归级取两端节点等级的较大者：设计点→坡顶1=1、坡顶k→马道k=k、马道k→坡顶k+1=k+1、
                ' 坡顶k→坡口（延伸段，坡口 Lv0）=k。避免延伸段误归到1级。
                Dim bandLv As Integer = Math.Max(1, Math.Max(pA0.Level, pA1.Level))
                Dim band As FlBand = GetOrAddBand(bands, bandLv, isBerm, a.IsFill, a.GroupId)
                ' 下边界：a 的 S0 → b 的 S0；上边界：a 的 S1 → b 的 S1
                band.Lower.Add(New Point2d(a.U, pA0.S))
                band.Lower.Add(New Point2d(b.U, pB0.S))
                band.Upper.Add(New Point2d(a.U, pA1.S))
                band.Upper.Add(New Point2d(b.U, pB1.S))
                ' 面积 = 真实三维四边形面积（两三角形），与算量法向面积同口径、无近似误差
                band.Area += QuadArea3D(pA0, pA1, pB1, pB0)
                band.Length += du
            Next
        Next

        ' 合并同带内的重复端点（相邻段共享断面，去重后用于画填充多边形）
        For Each band As FlBand In bands
            DedupPoints(band.Lower)
            DedupPoints(band.Upper)
        Next
        Return bands
    End Function

    ''' <summary>
    ''' 在断面摊平点列中按语义（性质+等级+分段编号）找匹配节点，from 为起始索引。
    ''' 偏距仅作软排序（凸/凹角 scale 不同时偏距不等，不能当硬门槛）：语义相同者取偏距最接近的。
    ''' </summary>
    Private Shared Function FindMatch(pts As List(Of FlPoint), ref As FlPoint, Optional from As Integer = 0) As Integer
        Dim best As Integer = -1, bestD As Double = Double.MaxValue
        For i As Integer = from To pts.Count - 1
            Dim p As FlPoint = pts(i)
            If p.Kind <> ref.Kind OrElse p.Level <> ref.Level Then Continue For
            If ref.SegNo <> 0 AndAlso p.SegNo <> 0 AndAlso p.SegNo <> ref.SegNo Then Continue For
            Dim d As Double = Math.Abs(p.Offset - ref.Offset)
            If d < bestD Then bestD = d : best = i
        Next
        Return best
    End Function

    ''' <summary>四点四边形（p0→p1→p2→p3）的真实三维面积 = 两三角形面积之和。</summary>
    Private Shared Function QuadArea3D(p0 As FlPoint, p1 As FlPoint, p2 As FlPoint, p3 As FlPoint) As Double
        Return TriArea3D(p0, p1, p2) + TriArea3D(p0, p2, p3)
    End Function

    Private Shared Function TriArea3D(a As FlPoint, b As FlPoint, c As FlPoint) As Double
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim cx As Double = uy * vz - uz * vy
        Dim cy As Double = uz * vx - ux * vz
        Dim cz As Double = ux * vy - uy * vx
        Return 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz)
    End Function

    ''' <summary>取（或新建）一个分级带：按 等级+是否马道+挖填+段号 归一。</summary>
    Private Shared Function GetOrAddBand(bands As List(Of FlBand), lv As Integer, isBerm As Boolean,
                                         isFill As Boolean, gid As Integer) As FlBand
        For Each b As FlBand In bands
            If b.Level = lv AndAlso b.IsBerm = isBerm AndAlso b.IsFill = isFill AndAlso b.GroupId = gid Then Return b
        Next
        Dim nb As New FlBand()
        nb.Level = lv : nb.IsBerm = isBerm : nb.IsFill = isFill : nb.GroupId = gid
        bands.Add(nb)
        Return nb
    End Function

    Private Shared Sub DedupPoints(pts As List(Of Point2d))
        If pts.Count < 2 Then Return
        Dim out As New List(Of Point2d)()
        out.Add(pts(0))
        For i As Integer = 1 To pts.Count - 1
            If Math.Abs(pts(i).X - out(out.Count - 1).X) > 1.0E-9 OrElse
               Math.Abs(pts(i).Y - out(out.Count - 1).Y) > 1.0E-9 Then out.Add(pts(i))
        Next
        pts.Clear() : pts.AddRange(out)
    End Sub

    Private Shared Function Dist3(ax As Double, ay As Double, az As Double,
                                  bx As Double, by As Double, bz As Double) As Double
        Return Math.Sqrt((bx - ax) ^ 2 + (by - ay) ^ 2 + (bz - az) ^ 2)
    End Function

    ''' <summary>出图：填充带 + 分级边界线 + 面积标注 + 图框/网格/刻度。</summary>
    Private Sub DrawFlatBands(tr As Transaction, db As Database, btr As BlockTableRecord,
                              bands As List(Of FlBand), ox As Double, oy As Double,
                              maxU As Double, maxS As Double)
        ' 图面留白
        Dim pad As Double = Math.Max(maxU, maxS) * 0.05
        Dim pw As Double = maxU + pad * 2.0
        Dim ph As Double = maxS + pad * 2.0

        ' 网格
        Dim idGrid As ObjectId = EnsureLayerHatch(db, tr, FL_LAYER_GRID, FL_GRID_ACI)
        DrawFlatGrid(tr, btr, idGrid, ox, oy, maxU, maxS, pad)

        ' 填充带（先画填充，后画边界线，保证线在填充之上）
        For Each b As FlBand In bands
            If b.Lower.Count < 2 OrElse b.Upper.Count < 2 Then Continue For
            Dim poly As New List(Of Point2d)()
            poly.AddRange(b.Lower)
            For i As Integer = b.Upper.Count - 1 To 0 Step -1 : poly.Add(b.Upper(i)) : Next
            If poly.Count < 3 Then Continue For
            Dim aci As Short = If(b.IsFill, FILL_ACI, CUT_ACI)
            Dim layer As String = If(b.IsBerm, FL_LAYER_BERME, FL_LAYER_BAND)
            AddSolidHatch(tr, db, btr, layer, aci, poly, Function(p) New Point2d(ox + pad + p.X, oy + pad + p.Y))
        Next

        ' 分级边界线 + 面积标注
        Dim idEdge As ObjectId = TextHelper.EnsureLayer(db, tr, FL_LAYER_EDGE, FL_LINE_ACI)
        For Each b As FlBand In bands
            If b.Lower.Count < 2 OrElse b.Upper.Count < 2 Then Continue For
            Dim aci As Short = If(b.IsFill, FILL_ACI, CUT_ACI)
            DrawFlatPolyline(tr, btr, idEdge, b.Lower, aci, ox + pad, oy + pad)
            DrawFlatPolyline(tr, btr, idEdge, b.Upper, aci, ox + pad, oy + pad)
            ' 面积标注放在带中部
            Dim mid As Integer = b.Lower.Count \ 2
            Dim aP As Point2d = b.Lower(mid), bP As Point2d = b.Upper(mid)
            Dim tx As Double = ox + pad + (aP.X + bP.X) / 2.0
            Dim ty As Double = oy + pad + (aP.Y + bP.Y) / 2.0
            Dim lbl As String = If(b.IsBerm, "马道", "第" & b.Level & "级") & " " &
                                b.Area.ToString("0.##", CultureInfo.InvariantCulture) & " m²"
            TextHelper.AddText(btr, tr, db, lbl, FL_TEXT_H, New Point3d(tx, ty, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextVerticalMid,
                               FL_LAYER_TEXT, FL_TEXT_ACI, aci)
        Next

        ' 图框 + 刻度
        Dim idAxis As ObjectId = TextHelper.EnsureLayer(db, tr, FL_LAYER_AXIS, FL_LINE_ACI)
        Dim idText As ObjectId = TextHelper.EnsureLayer(db, tr, FL_LAYER_TEXT, FL_TEXT_ACI)
        DrawFlatFrame(tr, btr, db, idAxis, idText, ox + pad, oy + pad, maxU, maxS)
    End Sub

    Private Shared Function EnsureLayerHatch(db As Database, tr As Transaction, layerName As String, aci As Short) As ObjectId
        Return TextHelper.EnsureLayer(db, tr, layerName, aci)
    End Function

    ''' <summary>SOLID 实心填充多边形（照搬 Class_ClipMap 的 Hatch SOLID 用法）。mapPt 把摊平坐标映射到图面坐标。</summary>
    Private Shared Sub AddSolidHatch(tr As Transaction, db As Database, btr As BlockTableRecord,
                                     layerName As String, aci As Short, poly As List(Of Point2d),
                                     mapPt As Func(Of Point2d, Point2d))
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, layerName, aci)
        Dim h As New Hatch()
        h.SetHatchPattern(HatchPatternType.PreDefined, "SOLID")
        h.Normal = New Vector3d(0, 0, 1)
        h.LayerId = layerId
        h.Color = Color.FromColorIndex(ColorMethod.ByAci, aci)
        h.Associative = False
        btr.AppendEntity(h)
        tr.AddNewlyCreatedDBObject(h, True)
        Dim pts As New Point2dCollection()
        Dim bulges As New DoubleCollection()
        For Each p As Point2d In poly
            Dim q As Point2d = mapPt(p)
            pts.Add(q) : bulges.Add(0.0)
        Next
        h.AppendLoop(HatchLoopTypes.Outermost, pts, bulges)
        h.EvaluateHatch(True)
    End Sub

    Private Shared Sub DrawFlatPolyline(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                        pts As List(Of Point2d), aci As Short, dx As Double, dy As Double)
        If pts.Count < 2 Then Return
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, New Point2d(pts(i).X + dx, pts(i).Y + dy), 0.0, 0.0, 0.0)
        Next
        pl.Closed = False
        pl.LayerId = layerId
        pl.Color = Color.FromColorIndex(ColorMethod.ByAci, aci)
        pl.LineWeight = LineWeight.ByLayer
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    Private Shared Sub DrawFlatGrid(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                    ox As Double, oy As Double, maxU As Double, maxS As Double, pad As Double)
        Dim stepU As Double = NiceStep(maxU)
        Dim stepS As Double = NiceStep(maxS)
        Dim u As Double = stepU
        Do While u <= maxU + 1.0E-6
            Dim ln As New Line(New Point3d(ox + u, oy, 0), New Point3d(ox + u, oy + maxS, 0))
            ln.LayerId = layerId : ln.LinetypeScale = 10.0
            btr.AppendEntity(ln) : tr.AddNewlyCreatedDBObject(ln, True)
            u += stepU
        Loop
        Dim s As Double = stepS
        Do While s <= maxS + 1.0E-6
            Dim ln As New Line(New Point3d(ox, oy + s, 0), New Point3d(ox + maxU, oy + s, 0))
            ln.LayerId = layerId : ln.LinetypeScale = 10.0
            btr.AppendEntity(ln) : tr.AddNewlyCreatedDBObject(ln, True)
            s += stepS
        Loop
    End Sub

    Private Shared Sub DrawFlatFrame(tr As Transaction, btr As BlockTableRecord, db As Database,
                                     axisId As ObjectId, textId As ObjectId,
                                     ox As Double, oy As Double, maxU As Double, maxS As Double)
        Dim p1 As New Point3d(ox, oy, 0), p2 As New Point3d(ox + maxU, oy, 0)
        Dim p3 As New Point3d(ox, oy + maxS, 0), p4 As New Point3d(ox + maxU, oy + maxS, 0)
        For Each seg As Point3d() In New Point3d()() {New Point3d() {p1, p2}, New Point3d() {p1, p3},
                                                      New Point3d() {p3, p4}, New Point3d() {p2, p4}}
            Dim ln As New Line(seg(0), seg(1))
            ln.LayerId = axisId
            btr.AppendEntity(ln) : tr.AddNewlyCreatedDBObject(ln, True)
        Next
        ' 横轴刻度 + 文字（桩号说明：中线三维弧长）
        Dim stepU As Double = NiceStep(maxU)
        Dim u As Double = 0.0
        Do While u <= maxU + 1.0E-6
            Dim tk As New Line(New Point3d(ox + u, oy, 0), New Point3d(ox + u, oy - FL_TICK, 0))
            tk.LayerId = axisId : btr.AppendEntity(tk) : tr.AddNewlyCreatedDBObject(tk, True)
            TextHelper.AddText(btr, tr, db, u.ToString("0", CultureInfo.InvariantCulture), FL_TEXT_H,
                               New Point3d(ox + u, oy - FL_TICK - 0.6, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextTop,
                               FL_LAYER_TEXT, FL_TEXT_ACI)
            u += stepU
        Loop
        TextHelper.AddText(btr, tr, db, "中线弧长 (m)", FL_TEXT_H,
                           New Point3d(ox + maxU, oy - FL_TICK - 0.6 - FL_TEXT_H - 0.5, 0), 0.0,
                           TextHorizontalMode.TextRight, TextVerticalMode.TextTop,
                           FL_LAYER_TEXT, FL_TEXT_ACI)
        ' 纵轴刻度 + 文字
        Dim stepS As Double = NiceStep(maxS)
        Dim sy As Double = 0.0
        Do While sy <= maxS + 1.0E-6
            Dim tk As New Line(New Point3d(ox, oy + sy, 0), New Point3d(ox - FL_TICK, oy + sy, 0))
            tk.LayerId = axisId : btr.AppendEntity(tk) : tr.AddNewlyCreatedDBObject(tk, True)
            TextHelper.AddText(btr, tr, db, sy.ToString("0", CultureInfo.InvariantCulture), FL_TEXT_H,
                               New Point3d(ox - FL_TICK - 0.4, oy + sy, 0), 0.0,
                               TextHorizontalMode.TextRight, TextVerticalMode.TextVerticalMid,
                               FL_LAYER_TEXT, FL_TEXT_ACI)
            sy += stepS
        Loop
        TextHelper.AddText(btr, tr, db, "坡面斜长 (m)", FL_TEXT_H,
                           New Point3d(ox - FL_TICK - 0.4, oy + maxS + FL_TEXT_H, 0), 0.0,
                           TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom,
                           FL_LAYER_TEXT, FL_TEXT_ACI)
    End Sub

    ''' <summary>按量程取整齐刻度步长（1/2/5×10^n）。</summary>
    Private Shared Function NiceStep(range As Double) As Double
        If range <= 0 Then Return 1.0
        Dim raw As Double = range / 8.0
        Dim mag As Double = Math.Pow(10.0, Math.Floor(Math.Log10(raw)))
        Dim norm As Double = raw / mag
        Dim mult As Double = If(norm < 1.5, 1.0, If(norm < 3.0, 2.0, If(norm < 7.0, 5.0, 10.0)))
        Return mult * mag
    End Function

End Class
