Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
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
'''   横轴 U = 展开长度：直线展平区取相邻断面设计点的真实三维距离；
'''             凸角圆弧过渡区（同桩扇形射线）由"扇形面板"承担横向展开（锥面展开成扇形），射线不再虚构错开，网格刻度因此与真实里程一致；
'''   纵轴 S = 每个断面内从设计点起、沿坡面节点链逐级累加的真实三维斜长；
'''   矩形带：相邻两断面之间、同一对节点围成的带；扇形带：相邻两股射线的同级节点围成的楔形（锥面面积 = ½·Δ角·(R₁²−R₀²)）。
''' 面积：等比展开——每段图面高度 = 该段三维四边形面积 ÷ 水平展开长，平面带图面面积 ≡ 三维真实面积（填充=标注）；
'''       扇形楔形面积 = ½·Δ角·(R₁²−R₀²)（锥面解析式，图面扇形面积同样相等）。
''' 出图：每个分级带画闭合范围线（不填充），图层名=边坡名-级号[+M]，面积标注 + 图框/网格/刻度 + 特征棱线。
''' 旧版缺陷（已修）：横轴取纵线三维长、纵轴取链斜长再正交摆放——线向与链向夹角 γ≠90°，正交图面面积=真实/sinγ 系统性偏大，
''' 造成"填充面积 ≠ 标注面积"；等比定高后两口径严格一致，三维解析值退为命令栏校核。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const FL_LAYER_BAND As String = "HW_摊平图_坡面带"
    Private Const FL_LAYER_EDGE As String = "HW_摊平图_分级线"
    Private Const FL_LAYER_AXIS As String = "HW_摊平图_轴线"
    Private Const FL_LAYER_TEXT As String = "HW_摊平图_标注"
    Private Const FL_LAYER_GRID As String = "HW_摊平图_网格"
    Private Const FL_LAYER_RIDGE As String = "HW_摊平图_棱线"
    Private Const FL_LINE_ACI As Short = 7
    Private Const FL_TEXT_ACI As Short = 7
    Private Const FL_GRID_ACI As Short = 8
    Private Const FL_RIDGE_ACI As Short = 2
    Private Const FL_TEXT_H As Double = 2.5
    Private Const FL_LABEL_H As Double = 1.6
    Private Const FL_TICK As Double = 0.8
    ''' <summary>网格虚线线型与实体线型比例（短划约 2 m，图形单位）。</summary>
    Private Const FL_GRID_LINETYPE As String = "DASHED2"
    Private Const FL_GRID_LTSCALE As Double = 8.0
    ''' <summary>扇形楔形弧线分段角（弧度）。</summary>
    Private Const FL_ARC_STEP As Double = 0.0872665   ' 5°
    Private Const FL_ZERO As Double = 1.0E-6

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

    ''' <summary>一个断面在摊平图上的所有节点采样（含横轴 U、该断面链序）。
    ''' FanGroup ≥ 0 表示该断面属于某个凸角扇形组，Phi 为其在该组内的展开角（弧度，从竖直向上起算、向右为正）。</summary>
    Private Class FlSection
        Public U As Double
        Public Order As Integer
        Public GroupId As Integer
        Public IsFill As Boolean
        Public IsFan As Boolean
        ''' <summary>凹角角平分线断面（棱线）。</summary>
        Public IsChine As Boolean
        ''' <summary>凸角锥坡（斜接）断面（棱线）。</summary>
        Public IsMiter As Boolean
        Public RayNo As Integer
        Public DirX As Double, DirY As Double
        Public FanGroup As Integer = -1
        Public Phi As Double
        Public TopS As Double
        Public Pts As New List(Of FlPoint)()
        ''' <summary>各链段的图面高度（= 该段三维四边形面积 ÷ 水平展开长，等比展开）。</summary>
        Public SegH As List(Of Double) = Nothing
        ''' <summary>各节点图面纵坐标（SegH 累计）：图面面积与三维面积相等。</summary>
        Public Ys As List(Of Double) = Nothing
    End Class

    ''' <summary>
    ''' 一级坡面带：矩形带的上下边界点列 + 扇形带的楔形多边形，面积（三维口径），挖填/级号/马道。
    ''' LayerName = 闭合范围线图层名 = 边坡名-级号[+M]（如 W1-1 / W1-1M）。
    ''' </summary>
    Private Class FlBand
        Public Lower As New List(Of Point2d)()
        Public Upper As New List(Of Point2d)()
        Public Wedges As New List(Of List(Of Point2d))()
        Public Parts As New List(Of List(Of Point2d))()
        Public Area As Double
        Public Length As Double
        Public IsFill As Boolean
        Public Level As Integer
        Public IsBerm As Boolean
        Public GroupId As Integer
        Public LayerName As String = ""
    End Class

    ''' <summary>摊平图诊断：配对跳段计数与位置。</summary>
    Private Class FlDiag
        Public SkipCount As Integer = 0
        Public SkipU As New List(Of Double)()
    End Class

    ''' <summary>④ 配对阶段记录的一个四边形/扇形楔形（等比定高的 Y 轴算完后统一装带）。</summary>
    Private Class FlQuadInfo
        Public BandLv As Integer, IsBerm As Boolean, IsFill As Boolean, GroupId As Integer
        Public A As FlSection, B As FlSection
        Public J As Integer, IB0 As Integer, IB1 As Integer
        Public QuadA As Double, Du As Double
        Public IsWedge As Boolean
        Public ApexU As Double, R0 As Double, R1 As Double, A0 As Double, A1 As Double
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

        Dim diag As New FlDiag()
        Dim fsecs As New List(Of FlSection)()
        Dim bands As List(Of FlBand) = BuildFlatBands(_cacheSecs, diag, fsecs)
        If bands Is Nothing OrElse bands.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "断面链没有可摊平的有效坡面段，未出图。")
            Return
        End If

        ' 图面范围：扫描全部多边形（矩形带 + 楔形）
        Dim maxU As Double = 0.0, maxS As Double = 0.0
        For Each b As FlBand In bands
            For Each part As List(Of Point2d) In b.Parts
                For Each p As Point2d In part
                    If p.X > maxU Then maxU = p.X
                    If p.Y > maxS Then maxS = p.Y
                Next
            Next
            For Each w As List(Of Point2d) In b.Wedges
                For Each p As Point2d In w
                    If p.X > maxU Then maxU = p.X
                    If p.Y > maxS Then maxS = p.Y
                Next
            Next
        Next
        If maxU <= FL_ZERO OrElse maxS <= FL_ZERO Then
            ed.WriteMessage(vbLf & prefix_name & "摊平范围为空，未出图。")
            Return
        End If

        Dim ox As Double, oy As Double
        If Not PromptHelper.GetLowerLeft(ed, "请点取摊平图左下角位置（回车默认原坐标）: ", 0, 0, ox, oy) Then Return

        ' 网格/刻度统一口径：同一 NiceStep，避免两处各算导致步长错位
        Dim stepU As Double = NiceStep(maxU)
        Dim stepS As Double = NiceStep(maxS)

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            DrawFlatBands(tr, db, btr, bands, fsecs, ox, oy, maxU, maxS, stepU, stepS)
            tr.Commit()
        End Using

        ' 汇总：标注/填充面积为主口径（等比展开，与三维解析面积一致）；三维值作校核
        Dim cutFlat As Double = 0.0, fillFlat As Double = 0.0, cut3D As Double = 0.0, fill3D As Double = 0.0
        For Each b As FlBand In bands
            Dim fa As Double = FlatAreaOf(b)
            If b.IsBerm Then Continue For
            If b.IsFill Then fillFlat += fa : fill3D += b.Area Else cutFlat += fa : cut3D += b.Area
        Next
        ed.WriteMessage(vbLf & prefix_name & "坡面摊平图已绘制（" & bands.Count.ToString(CultureInfo.InvariantCulture) &
                        " 个分级带）：挖方 " & cutFlat.ToString("0.##", CultureInfo.InvariantCulture) &
                        " m²、填方 " & fillFlat.ToString("0.##", CultureInfo.InvariantCulture) &
                        " m²（标注=填充面积；三维解析校核 挖 " & cut3D.ToString("0.##", CultureInfo.InvariantCulture) &
                        " / 填 " & fill3D.ToString("0.##", CultureInfo.InvariantCulture) & " m²）")
        Dim diff As Double = Math.Abs((cut3D + fill3D) - (cutFlat + fillFlat))
        If cut3D + fill3D > FL_ZERO AndAlso diff / (cut3D + fill3D) > 0.005 Then
            ed.WriteMessage(vbLf & prefix_name & "注意：图面与三维解析面积差 " & diff.ToString("0.##", CultureInfo.InvariantCulture) &
                            " m²（>0.5%，来自变坡段/角部弦近似，请复核）")
        End If
        If diag.SkipCount > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "配对跳段 " & diag.SkipCount.ToString(CultureInfo.InvariantCulture) & " 处（断面链在该 U 处不连续）")
        End If
    End Sub

    ''' <summary>
    ''' 构造全部坡面带。① 每断面算展开横轴 U；② 每断面把节点链转成摊平点（S 累计斜长）；③ 识别凸角扇形组；
    ''' ④ 按链序相邻断面、语义配对同级节点，生成矩形带（三维四边形面积）与扇形楔形（锥面面积）。
    ''' </summary>
    Private Function BuildFlatBands(secs As List(Of SlopeSection), diag As FlDiag,
                                    fsecsOut As List(Of FlSection)) As List(Of FlBand)
        Dim fsecs As New List(Of FlSection)()

        ' ---- ① 展开横轴 U：直线区按真实三维距离推进；同桩凸角扇形射线共用同一 U（横向展开交给扇形面板）----
        Dim ordered As New List(Of SlopeSection)(secs)
        ordered.Sort(Function(a As SlopeSection, b As SlopeSection) a.Order.CompareTo(b.Order))
        Dim uCur As Double = 0.0
        Dim prev As SlopeSection = Nothing
        For Each s As SlopeSection In ordered
            Dim fs As New FlSection()
            fs.Order = s.Order : fs.GroupId = s.GroupId
            fs.IsFill = s.IsFill
            fs.IsFan = (s.Kind = SectionKindE.Fan)
            fs.IsChine = (s.Kind = SectionKindE.ChineRay)
            fs.IsMiter = (s.Kind = SectionKindE.Miter)
            fs.DirX = s.DirX : fs.DirY = s.DirY
            fs.RayNo = If(s.RayRef IsNot Nothing, s.RayRef.RayNo, 0)
            If prev IsNot Nothing Then
                Dim du As Double = Dist3(prev.X, prev.Y, prev.DesignZ, s.X, s.Y, s.DesignZ)
                ' 同桩扇形射线之间不推进横轴（原来按 FL_FAN_SPREAD 虚构 2 m 错开，
                ' 会造成"网格刻度与真实里程脱节"——即用户看到的网格错位）
                If Not (prev.Kind = SectionKindE.Fan AndAlso fs.IsFan AndAlso du <= FL_ZERO) Then uCur += du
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
                If prevNode IsNot Nothing Then sCum += Dist3(prevNode.X, prevNode.Y, prevNode.Z, n.X, n.Y, n.Z)
                Dim off As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
                fs.Pts.Add(New FlPoint(fs.U, sCum, s.GroupId, s.IsFill, off, n.Kind, n.Level, n.SegNo, n.X, n.Y, n.Z))
                prevNode = n
            Next
            fs.TopS = sCum
        Next

        ' ---- ③ 识别凸角扇形组：连续且同 U 的扇形射线 → 一组，展开角按射线序号等分 ----
        Dim fanApexU As New List(Of Double)()
        Dim fanSweep As New List(Of Double)()
        Dim fanMaxS As New List(Of Double)()
        Dim i0 As Integer = 0
        While i0 < fsecs.Count
            If fsecs(i0).IsFan Then
                Dim j0 As Integer = i0
                While j0 + 1 < fsecs.Count AndAlso fsecs(j0 + 1).IsFan AndAlso
                      Math.Abs(fsecs(j0 + 1).U - fsecs(i0).U) <= FL_ZERO
                    j0 += 1
                End While
                If j0 > i0 Then
                    Dim sweep As Double = AngleBetween(fsecs(i0).DirX, fsecs(i0).DirY, fsecs(j0).DirX, fsecs(j0).DirY)
                    Dim gid As Integer = fanApexU.Count
                    Dim sMax As Double = 0.0
                    For k As Integer = i0 To j0
                        fsecs(k).FanGroup = gid
                        fsecs(k).Phi = sweep * (k - i0) / (j0 - i0)
                        If fsecs(k).TopS > sMax Then sMax = fsecs(k).TopS
                    Next
                    fanApexU.Add(fsecs(i0).U) : fanSweep.Add(sweep) : fanMaxS.Add(sMax)
                    i0 = j0 + 1
                    Continue While
                End If
            End If
            i0 += 1
        End While

        ' ---- ④ 相邻断面语义配对 → 四边形/楔形记录（Y 轴等比定高后统一装带）----
        Dim quads As New List(Of FlQuadInfo)()
        For i As Integer = 0 To fsecs.Count - 2
            Dim a As FlSection = fsecs(i), b As FlSection = fsecs(i + 1)
            If a.Pts.Count < 2 OrElse b.Pts.Count < 2 Then Continue For
            If a.Order + 1 <> b.Order Then Continue For
            If a.GroupId <> b.GroupId Then Continue For
            If Math.Abs(b.U - a.U) <= FL_ZERO AndAlso Not (a.FanGroup >= 0 AndAlso a.FanGroup = b.FanGroup) Then Continue For
            Dim du As Double = Math.Abs(b.U - a.U)

            Dim curLv As Integer = 1
            Dim nLv As Integer = Math.Max(1, _par.CountOf(a.IsFill))
            For j As Integer = 0 To a.Pts.Count - 2
                Dim pA0 As FlPoint = a.Pts(j), pA1 As FlPoint = a.Pts(j + 1)
                If pA1.S - pA0.S <= FL_ZERO Then Continue For
                Dim iB0 As Integer = FindMatch(b.Pts, pA0)
                Dim iB1 As Integer = FindMatch(b.Pts, pA1, iB0 + 1)
                If iB0 < 0 OrElse iB1 < 0 Then
                    diag.SkipCount += 1 : diag.SkipU.Add((a.U + b.U) / 2.0)
                    Continue For
                End If
                Dim pB0 As FlPoint = b.Pts(iB0), pB1 As FlPoint = b.Pts(iB1)
                If pB1.S - pB0.S <= FL_ZERO Then
                    diag.SkipCount += 1 : diag.SkipU.Add((a.U + b.U) / 2.0)
                    Continue For
                End If

                Dim isBerm As Boolean = (pA1.Kind = KD_BERME AndAlso pB1.Kind = KD_BERME)
                Dim bandLv As Integer = curLv
                If pA1.Kind = KD_TOP Then
                    bandLv = Math.Max(1, pA1.Level)
                ElseIf pA0.Kind = KD_BERME Then
                    bandLv = Math.Max(1, pA0.Level + 1)
                ElseIf pA1.Kind = KD_BERME Then
                    bandLv = Math.Max(1, pA0.Level)
                End If
                If pA1.Kind = KD_TOP Then curLv = Math.Max(1, pA1.Level) + 1
                If pA0.Kind = KD_BERME Then curLv = Math.Max(1, pA0.Level) + 1
                If curLv > nLv Then curLv = nLv
                If pA1.Kind = KD_TOE OrElse pA1.Kind = KD_STOP Then curLv = bandLv

                Dim q As New FlQuadInfo()
                q.BandLv = bandLv : q.IsBerm = isBerm : q.IsFill = a.IsFill : q.GroupId = a.GroupId
                q.A = a : q.B = b : q.J = j : q.IB0 = iB0 : q.IB1 = iB1 : q.Du = du
                If a.FanGroup >= 0 AndAlso a.FanGroup = b.FanGroup Then
                    q.IsWedge = True
                    q.ApexU = fanApexU(a.FanGroup)
                    q.R0 = pA0.S : q.R1 = pA1.S : q.A0 = a.Phi : q.A1 = b.Phi
                Else
                    q.QuadA = QuadArea3D(pA0, pA1, pB1, pB0)
                    ' 等比展开的关键：本段图面高度 = 三维面积 ÷ 水平展开长（登记到两侧断面，供 Y 轴累计）
                    SetSegHeight(a, j, q.QuadA / du)
                    SetSegHeight(b, iB0, q.QuadA / du)
                End If
                quads.Add(q)
            Next
        Next

        ' ---- ⑤ 图面纵坐标 Y：每断面累计各段高度（无记录的段退回斜长差，保证 Ys 定长）----
        For Each fs As FlSection In fsecs
            fs.Ys = New List(Of Double)()
            Dim y As Double = 0.0
            For k As Integer = 0 To fs.Pts.Count - 1
                fs.Ys.Add(y)
                If k < fs.Pts.Count - 1 Then
                    Dim h As Double = fs.Pts(k + 1).S - fs.Pts(k).S
                    If fs.SegH IsNot Nothing AndAlso k < fs.SegH.Count AndAlso fs.SegH(k) > FL_ZERO Then h = fs.SegH(k)
                    y += h
                End If
            Next
        Next

        ' ---- ⑥ 装带：四边形用 Y 定高（图面面积=三维面积）；楔形按锥面扇形 ----
        Dim bands As New List(Of FlBand)()
        For Each q As FlQuadInfo In quads
            Dim band As FlBand = GetOrAddBand(bands, q.BandLv, q.IsBerm, q.IsFill, q.GroupId)
            If q.IsWedge Then
                band.Wedges.Add(WedgePoly(q.ApexU, q.R0, q.R1, q.A0, q.A1))
                band.Area += 0.5 * Math.Abs(q.A1 - q.A0) * (q.R1 * q.R1 - q.R0 * q.R0)
            Else
                band.Lower.Add(New Point2d(q.A.U, q.A.Ys(q.J)))
                band.Lower.Add(New Point2d(q.B.U, q.B.Ys(q.IB0)))
                band.Upper.Add(New Point2d(q.A.U, q.A.Ys(q.J + 1)))
                band.Upper.Add(New Point2d(q.B.U, q.B.Ys(q.IB1)))
                band.Area += q.QuadA
                band.Length += q.Du
            End If
        Next

        ' 收尾：矩形带排序去重 → 转成闭合多边形；宽≈0 的（角部单断面过渡）不绘图、面积仍计入
        For Each band As FlBand In bands
            SortBandByU(band)
            DedupPoints(band.Lower)
            DedupPoints(band.Upper)
            If band.Lower.Count >= 2 AndAlso band.Upper.Count >= 2 Then
                Dim poly As New List(Of Point2d)()
                poly.AddRange(band.Lower)
                For k As Integer = band.Upper.Count - 1 To 0 Step -1 : poly.Add(band.Upper(k)) : Next
                If poly.Count >= 3 Then band.Parts.Add(poly)
            End If
            For Each w As List(Of Point2d) In band.Wedges
                band.Parts.Add(w)
            Next
        Next
        fsecsOut.AddRange(fsecs)
        Return bands
    End Function

    ''' <summary>登记一个断面的第 idx 链段图面高度（惰性建表，缺省 0）。</summary>
    Private Shared Sub SetSegHeight(fs As FlSection, idx As Integer, h As Double)
        If fs.SegH Is Nothing Then
            fs.SegH = New List(Of Double)()
            For k As Integer = 0 To fs.Pts.Count - 1 : fs.SegH.Add(0.0) : Next
        End If
        If idx >= 0 AndAlso idx < fs.SegH.Count Then fs.SegH(idx) = h
    End Sub

    ''' <summary>两单位向量夹角（0..π）。</summary>
    Private Shared Function AngleBetween(ax As Double, ay As Double, bx As Double, by As Double) As Double
        Return Math.Atan2(Math.Abs(ax * by - ay * bx), ax * bx + ay * by)
    End Function

    ''' <summary>扇形楔形多边形：以 (apexU,0) 为极点，内半径 r0、外半径 r1，角度 a0→a1（从竖直向上起算、向右为正）。</summary>
    Private Shared Function WedgePoly(apexU As Double, r0 As Double, r1 As Double, a0 As Double, a1 As Double) As List(Of Point2d)
        Dim n As Integer = Math.Max(1, CInt(Math.Ceiling(Math.Abs(a1 - a0) / FL_ARC_STEP)))
        Dim pts As New List(Of Point2d)()
        For k As Integer = 0 To n
            Dim ang As Double = a0 + (a1 - a0) * k / n
            pts.Add(New Point2d(apexU + r0 * Math.Sin(ang), r0 * Math.Cos(ang)))
        Next
        For k As Integer = n To 0 Step -1
            Dim ang As Double = a0 + (a1 - a0) * k / n
            pts.Add(New Point2d(apexU + r1 * Math.Sin(ang), r1 * Math.Cos(ang)))
        Next
        Return pts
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

    ''' <summary>取（或新建）一个分级带：按 等级+是否马道+挖填+段号 归一。
    ''' 图层名 = 边坡名（dt_slope_group.Name，如 W1/T1）+ "-" + 级号 + 马道的 "M" 后缀。
    ''' </summary>
    Private Shared Function GetOrAddBand(bands As List(Of FlBand), lv As Integer, isBerm As Boolean,
                                         isFill As Boolean, gid As Integer) As FlBand
        For Each b As FlBand In bands
            If b.Level = lv AndAlso b.IsBerm = isBerm AndAlso b.IsFill = isFill AndAlso b.GroupId = gid Then Return b
        Next
        Dim nb As New FlBand()
        nb.Level = lv : nb.IsBerm = isBerm : nb.IsFill = isFill : nb.GroupId = gid
        nb.LayerName = SlopeNameOf(gid, isFill) & "-" & lv.ToString(CultureInfo.InvariantCulture) & If(isBerm, "M", "")
        bands.Add(nb)
        Return nb
    End Function

    ''' <summary>按边坡段号（GroupId = SlopeGroup.No）取边坡名（W1/T1…）；查不到时按挖填兜底 W/T+段号。</summary>
    Private Shared Function SlopeNameOf(gid As Integer, isFill As Boolean) As String
        For Each g As SlopeGroup In _groups
            If g.No = gid AndAlso Not String.IsNullOrEmpty(g.Name) Then Return g.Name
        Next
        Return If(isFill, "T", "W") & gid.ToString(CultureInfo.InvariantCulture)
    End Function

    ''' <summary>摊平图带内一点对：下边界 + 上边界（同一横轴 U）。</summary>
    Private Class FlPair
        Public Lo As Point2d
        Public Hi As Point2d
        Public Sub New(lo As Point2d, hi As Point2d)
            Me.Lo = lo : Me.Hi = hi
        End Sub
    End Class

    ''' <summary>二维鞋带公式：点列围成多边形面积（绝对值）。</summary>
    Private Shared Function PolyArea(pts As List(Of Point2d)) As Double
        If pts.Count < 3 Then Return 0.0
        Dim a As Double = 0.0
        For i As Integer = 0 To pts.Count - 1
            Dim j As Integer = (i + 1) Mod pts.Count
            a += pts(i).X * pts(j).Y - pts(j).X * pts(i).Y
        Next
        Return Math.Abs(a) / 2.0
    End Function

    ''' <summary>一个分级带的图面面积（各多边形块鞋带面积之和，即填充面积口径）。</summary>
    Private Shared Function FlatAreaOf(band As FlBand) As Double
        Dim a As Double = 0.0
        For Each part As List(Of Point2d) In band.Parts
            a += PolyArea(part)
        Next
        Return a
    End Function

    ''' <summary>
    ''' 若分级带的上下边界点列沿横轴 U 非单调（归级冲突/配对错位导致），
    ''' 则配对同步排序，保证闭合多边形不自交、无密集竖线；已单调时不动。
    ''' </summary>
    Private Shared Sub SortBandByU(band As FlBand)
        Dim n As Integer = Math.Min(band.Lower.Count, band.Upper.Count)
        If n < 2 Then Return
        Dim monotonic As Boolean = True
        For i As Integer = 1 To n - 1
            If band.Lower(i).X < band.Lower(i - 1).X - 1.0E-9 Then
                monotonic = False : Exit For
            End If
        Next
        If monotonic Then Return
        Dim items As New List(Of FlPair)()
        For i As Integer = 0 To n - 1
            items.Add(New FlPair(band.Lower(i), band.Upper(i)))
        Next
        items.Sort(Function(x As FlPair, y As FlPair) x.Lo.X.CompareTo(y.Lo.X))
        band.Lower.Clear() : band.Upper.Clear()
        For Each it As FlPair In items
            band.Lower.Add(it.Lo) : band.Upper.Add(it.Hi)
        Next
    End Sub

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

    ''' <summary>出图：每带画闭合范围线 + 面积标注（=填充口径）+ 图框/网格/刻度 + 特征棱线。</summary>
    Private Sub DrawFlatBands(tr As Transaction, db As Database, btr As BlockTableRecord,
                              bands As List(Of FlBand), fsecs As List(Of FlSection),
                              ox As Double, oy As Double, maxU As Double, maxS As Double,
                              stepU As Double, stepS As Double)
        Dim pad As Double = Math.Max(maxU, maxS) * 0.05
        Dim idGrid As ObjectId = EnsureDashedLayer(db, tr, FL_LAYER_GRID, FL_GRID_ACI)
        Dim idText As ObjectId = TextHelper.EnsureLayer(db, tr, FL_LAYER_TEXT, FL_TEXT_ACI)

        DrawFlatGrid(tr, btr, idGrid, ox + pad, oy + pad, maxU, maxS, stepU, stepS)

        For Each b As FlBand In bands
            If b.Parts.Count = 0 Then Continue For
            Dim aci As Short = If(b.IsFill, FILL_ACI, CUT_ACI)
            Dim layerName As String = If(String.IsNullOrEmpty(b.LayerName), FL_LAYER_BAND, b.LayerName)
            Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, layerName, aci)
            For Each part As List(Of Point2d) In b.Parts
                DrawClosedBand(tr, btr, layerId, part, aci, ox + pad, oy + pad)
            Next
            ' 面积标注 = 图面（填充）面积：等比展开后即真实坡面面积，填充量取与标注一致
            Dim flatA As Double = FlatAreaOf(b)
            Dim lp As Point2d = LargestPartCentroid(b)
            Dim lbl As String = layerName & "  " & flatA.ToString("0.##", CultureInfo.InvariantCulture) & " m²"
            TextHelper.AddText(btr, tr, db, lbl, FL_TEXT_H,
                               New Point3d(ox + pad + lp.X, oy + pad + lp.Y, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextVerticalMid,
                               FL_LAYER_TEXT, FL_TEXT_ACI, aci)
        Next

        Dim idAxis As ObjectId = TextHelper.EnsureLayer(db, tr, FL_LAYER_AXIS, FL_LINE_ACI)
        DrawFlatFrame(tr, btr, db, idAxis, idText, ox + pad, oy + pad, maxU, maxS, stepU, stepS)

        DrawFlatRidges(tr, db, btr, fsecs, ox + pad, oy + pad)
    End Sub

    ''' <summary>取面积最大的一块多边形的形心（标注落点，避免落在窄角部）。</summary>
    Private Shared Function LargestPartCentroid(band As FlBand) As Point2d
        Dim best As List(Of Point2d) = Nothing, bestA As Double = -1.0
        For Each part As List(Of Point2d) In band.Parts
            Dim a As Double = PolyArea(part)
            If a > bestA Then bestA = a : best = part
        Next
        If best Is Nothing Then Return New Point2d(0, 0)
        Dim sx As Double = 0.0, sy As Double = 0.0
        For Each p As Point2d In best
            sx += p.X : sy += p.Y
        Next
        Return New Point2d(sx / best.Count, sy / best.Count)
    End Function

    ''' <summary>
    ''' 摊平图特征线（图层 HW_摊平图_棱线，黄色）：
    '''   凹角（角平分线断面）→ 竖向凹角棱线 + "凹角"；
    '''   凸角锥坡（斜接断面）→ 竖向凸角棱线 + "锥坡"；
    '''   凸角圆弧过渡（同桩扇形射线组）→ 以角点为极点、按展开角放射的放射线（锥面母线）+ 外边界折线。
    ''' </summary>
    Private Sub DrawFlatRidges(tr As Transaction, db As Database, btr As BlockTableRecord,
                               fsecs As List(Of FlSection), dx As Double, dy As Double)
        Dim nChine As Integer = 0, nFan As Integer = 0, nMiter As Integer = 0
        Dim idRidge As ObjectId = TextHelper.EnsureLayer(db, tr, FL_LAYER_RIDGE, FL_RIDGE_ACI)
        Dim idText As ObjectId = TextHelper.EnsureLayer(db, tr, FL_LAYER_TEXT, FL_TEXT_ACI)
        Dim lastFanGroup As Integer = -1

        For Each fs As FlSection In fsecs
            If fs.Pts.Count < 2 OrElse fs.TopS <= FL_ZERO Then Continue For
            If fs.IsFan Then
                ' 凸角圆弧过渡：放射线（母线）从极点出发，长度 = 该射线的坡面累计斜长
                Dim ln As New Line(New Point3d(fs.U + dx, dy, 0),
                                   New Point3d(fs.U + dx + fs.TopS * Math.Sin(fs.Phi),
                                               dy + fs.TopS * Math.Cos(fs.Phi), 0))
                ln.LayerId = idRidge
                ln.Color = Color.FromColorIndex(ColorMethod.ByAci, FL_RIDGE_ACI)
                btr.AppendEntity(ln) : tr.AddNewlyCreatedDBObject(ln, True)
                nFan += 1
                If fs.FanGroup <> lastFanGroup Then
                    lastFanGroup = fs.FanGroup
                    TextHelper.AddText(btr, tr, db, "凸角圆弧", FL_LABEL_H,
                                       New Point3d(fs.U + dx - FL_LABEL_H, dy + FL_LABEL_H, 0), 0.0,
                                       TextHorizontalMode.TextRight, TextVerticalMode.TextBottom,
                                       FL_LAYER_TEXT, FL_RIDGE_ACI)
                End If
            ElseIf fs.IsChine OrElse fs.IsMiter Then
                Dim ln As New Line(New Point3d(fs.U + dx, dy, 0), New Point3d(fs.U + dx, dy + fs.TopS, 0))
                ln.LayerId = idRidge
                ln.Color = Color.FromColorIndex(ColorMethod.ByAci, FL_RIDGE_ACI)
                btr.AppendEntity(ln) : tr.AddNewlyCreatedDBObject(ln, True)
                Dim tip As String = If(fs.IsChine, "凹角", "锥坡")
                TextHelper.AddText(btr, tr, db, tip, FL_LABEL_H,
                                   New Point3d(fs.U + dx + FL_LABEL_H * 0.4, dy + fs.TopS + FL_LABEL_H * 0.4, 0), 0.0,
                                   TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom,
                                   FL_LAYER_TEXT, FL_RIDGE_ACI)
                If fs.IsChine Then nChine += 1 Else nMiter += 1
            End If
        Next

        If nChine + nFan + nMiter > 0 Then
            Dim doc As Document = Application.DocumentManager.MdiActiveDocument
            Dim parts As New List(Of String)()
            If nChine > 0 Then parts.Add("凹角棱线 " & nChine.ToString(CultureInfo.InvariantCulture))
            If nFan > 0 Then parts.Add("凸角放射线 " & nFan.ToString(CultureInfo.InvariantCulture))
            If nMiter > 0 Then parts.Add("锥坡棱线 " & nMiter.ToString(CultureInfo.InvariantCulture))
            doc.Editor.WriteMessage(vbLf & prefix_name & "摊平图特征线：" & String.Join("、", parts.ToArray()) &
                                    "（图层 " & FL_LAYER_RIDGE & "）")
        End If
    End Sub

    ''' <summary>画一条闭合范围线（不填充）。</summary>
    Private Shared Sub DrawClosedBand(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                      pts As List(Of Point2d), aci As Short, dx As Double, dy As Double)
        If pts.Count < 3 Then Return
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, New Point2d(pts(i).X + dx, pts(i).Y + dy), 0.0, 0.0, 0.0)
        Next
        pl.Closed = True
        pl.LayerId = layerId
        pl.Color = Color.FromColorIndex(ColorMethod.ByAci, aci)
        pl.LineWeight = LineWeight.ByLayer
        btr.AppendEntity(pl) : tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>网格：与图框、分级带共用同一原点与同一刻度步长；竖线自下而上、横线自左向右，虚线相位在边界对齐。</summary>
    Private Shared Sub DrawFlatGrid(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                    ox As Double, oy As Double, maxU As Double, maxS As Double,
                                    stepU As Double, stepS As Double)
        Dim u As Double = stepU
        Do While u <= maxU - 1.0E-6
            AddGridLine(tr, btr, layerId, New Point3d(ox + u, oy, 0), New Point3d(ox + u, oy + maxS, 0))
            u += stepU
        Loop
        Dim s As Double = stepS
        Do While s <= maxS - 1.0E-6
            AddGridLine(tr, btr, layerId, New Point3d(ox, oy + s, 0), New Point3d(ox + maxU, oy + s, 0))
            s += stepS
        Loop
    End Sub

    Private Shared Sub AddGridLine(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                   p1 As Point3d, p2 As Point3d)
        Dim ln As New Line(p1, p2)
        ln.LayerId = layerId
        ln.LinetypeScale = FL_GRID_LTSCALE
        btr.AppendEntity(ln) : tr.AddNewlyCreatedDBObject(ln, True)
    End Sub

    ''' <summary>确保虚线图层存在并把 DASHED2 挂到该图层（失败退回连续线，不报错）。</summary>
    Private Shared Function EnsureDashedLayer(db As Database, tr As Transaction,
                                              layerName As String, aciIndex As Short) As ObjectId
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, layerName, aciIndex)
        Dim ltId As ObjectId = EnsureDashedLinetype(db, tr)
        If Not ltId.IsNull Then
            Dim rec As LayerTableRecord = DirectCast(tr.GetObject(layerId, OpenMode.ForWrite), LayerTableRecord)
            rec.LinetypeObjectId = ltId
        End If
        Return layerId
    End Function

    ''' <summary>确保 DASHED2 线型已加载；失败返回 Null。</summary>
    Private Shared Function EnsureDashedLinetype(db As Database, tr As Transaction) As ObjectId
        Dim ltTable As LinetypeTable = DirectCast(tr.GetObject(db.LinetypeTableId, OpenMode.ForRead), LinetypeTable)
        If ltTable.Has(FL_GRID_LINETYPE) Then Return ltTable(FL_GRID_LINETYPE)
        Dim candidates As String() = {
            "C:\Program Files\ZWSOFT\ZWCAD\UserDataCache\zh-CN\Support\zwcad.lin",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZWSOFT\ZWCAD\2025\zh-CN\Support\zwcad.lin"),
            "zwcad.lin", "zwcadiso.lin", "acad.lin", "acadiso.lin"}
        For Each linPath As String In candidates
            If String.IsNullOrEmpty(linPath) Then Continue For
            If Path.IsPathRooted(linPath) AndAlso Not File.Exists(linPath) Then Continue For
            Try
                db.LoadLineTypeFile(FL_GRID_LINETYPE, linPath)
            Catch
            End Try
            If ltTable.Has(FL_GRID_LINETYPE) Then Exit For
        Next
        If ltTable.Has(FL_GRID_LINETYPE) Then Return ltTable(FL_GRID_LINETYPE)
        If ltTable.Has("DASHED") Then Return ltTable("DASHED")
        Return ObjectId.Null
    End Function

    ''' <summary>图框 + 刻度（横轴=展开长度，纵轴=坡面斜长），刻度步长与网格同一口径。</summary>
    Private Shared Sub DrawFlatFrame(tr As Transaction, btr As BlockTableRecord, db As Database,
                                     axisId As ObjectId, textId As ObjectId,
                                     ox As Double, oy As Double, maxU As Double, maxS As Double,
                                     stepU As Double, stepS As Double)
        Dim p1 As New Point3d(ox, oy, 0), p2 As New Point3d(ox + maxU, oy, 0)
        Dim p3 As New Point3d(ox, oy + maxS, 0), p4 As New Point3d(ox + maxU, oy + maxS, 0)
        For Each seg As Point3d() In New Point3d()() {New Point3d() {p1, p2}, New Point3d() {p1, p3},
                                                      New Point3d() {p3, p4}, New Point3d() {p2, p4}}
            Dim ln As New Line(seg(0), seg(1))
            ln.LayerId = axisId
            btr.AppendEntity(ln) : tr.AddNewlyCreatedDBObject(ln, True)
        Next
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
        TextHelper.AddText(btr, tr, db, "展开长度 (m)", FL_TEXT_H,
                           New Point3d(ox + maxU, oy - FL_TICK - 0.6 - FL_TEXT_H - 0.5, 0), 0.0,
                           TextHorizontalMode.TextRight, TextVerticalMode.TextTop,
                           FL_LAYER_TEXT, FL_TEXT_ACI)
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
        TextHelper.AddText(btr, tr, db, "坡面展开 (m)", FL_TEXT_H,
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
