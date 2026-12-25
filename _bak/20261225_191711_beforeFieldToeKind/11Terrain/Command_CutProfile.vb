Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：hwsec  三维剖切（数模曲面 + 图上三维设计线）。
''' 输入：一条剖切多段线（允许折点）+ 已绑定数模 + 图上「⑥ 放坡」画的三维线。
''' 数据源（都是三维多段线，线本身就是数据）：边坡线/马道线/坡口线给折点级精度，轮廓线不再参与，
'''       设计纵线虽是二维多段线，但各节点设计高程记在 XData 里，用来给坡面起点高程。
''' 做法：地面线 = 剖切线与数模三角网所有边的交点（相邻断点间地形为平面，高程零弦误差）；
'''       设计线 = 剖切线与上述三维线逐段平面求交，交点高程沿该线内插——
'''       交点就落在坡面上，不再由轮廓重建设计三角网，也没有扇形桥接三角压出来的尖牙与成面断带。
''' 输出：地面线 + 设计线两条剖面曲线（缺口自动断开），共用 SectionPlotter 的图框/网格/刻度；
'''       出图比例固定 1:1000（现状 1:1 图形单位），图下备注比例；
'''       命令栏报剖切长度、挖方面积、填方面积。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const CP_LINE_GROUND As String = "HW_剖面_地面"
    Private Const CP_LINE_DESIGN As String = "HW_剖面_设计面"
    Private Const CP_TOL As Double = 1.0E-6
    ''' <summary>兜底步长（m）：仅在射线起点落在三角网外、取不到边交点时使用。</summary>
    Private Const CP_FALLBACK_STEP As Double = 2.0
    ''' <summary>设计点合并容差（m）：同一个点被轮廓线与特征线各切一次时只留一个。
    ''' 取 1mm——只吸收浮点相接，实测真实缝宽 60mm~500mm，不会被误吞（原先 20mm 会把 6cm 的缝藏掉）。</summary>
    Private Const CP_MERGE_TOL As Double = 1.0E-3
    ''' <summary>求交前包围盒粗筛外扩（m）：几何上不需要余量，只防浮点擦边。</summary>
    Private Const CP_BOX_TOL As Double = 1.0E-6
    ''' <summary>设计线收口搜索步长（m）。</summary>
    Private Const CP_TIE_STEP As Double = 0.25
    ''' <summary>设计线收口最远延长距离（m）：超过还没交地就不猜了。</summary>
    Private Const CP_TIE_MAX As Double = 30.0
    ''' <summary>设计线端点已在地面上（m）的判定容差，小于它不再收口。</summary>
    Private Const CP_TIE_TOL As Double = 0.05

    <CommandMethod("BSSEC")>
    Public Sub CutProfile3D()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "三维剖切（剖设计线：切图上三维线） hwsec（固定比例 1:1000）")

        Dim terrain As TerrainModel = TinModelManager.Current
        If terrain Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未绑定数模，请先加载 TIN（tinbld / tinset）。")
            Return
        End If
        ' 数据源：图上带「HW地形剖切」属性、对象类型为本工具线之一的三维线（严格口径，不看图层兜底）
        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(New Preview3DData(), strict:=True, includeContours:=False)
        Dim lineCnt As Integer = CutLinesOf(inp).Count
        If lineCnt = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有可剖切的三维线。" & vbLf &
                            "只剖带属性「程序名 " & CUT_XDATA_APP & "、对象类型 坡口线/马道线/边坡线/设计纵线」的线，" &
                            "请先运行 BSRAY 生成本工具箱的三维线。")
            Return
        End If

        Dim plId As ObjectId
        If Not SelectProfileLine(ed, plId) Then Return

        Dim verts As List(Of Point3d)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            verts = ProfileVertices(tr, plId)
            tr.Commit()
        End Using
        If verts.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "剖切多段线顶点不足 2 个。")
            Return
        End If
        PlotCutSection(ed, db, verts, terrain, inp)
    End Sub

    ' ===== 剖切三维线：图上三维线求交（hwsec 与 wftrimraysec 共用） =====

    ''' <summary>
    ''' 一条剖切线出剖面图（hwsec 与 wftrimraysec 共用）：切图上三维线得设计线、查数模得地面线、
    ''' 挖填面积、点选绘图区域左下角、交给 SectionPlotter 出图报数。返回 False 表示没画（无地面线或用户取消）。
    ''' scale 为出图比例分母（1:scale），长剖面与单张横断面都由调用方给（默认 1000）；
    ''' topNote 非空时写在图框上方正中（横断面用它标桩号）。
    ''' </summary>
    Friend Function PlotCutSection(ed As Editor, db As Database, verts As List(Of Point3d),
                                   terrain As TerrainModel, inp As TrimRay3dInput,
                                   Optional scale As Double = 1000.0,
                                   Optional topNote As String = "") As Boolean
        Dim design As List(Of SectionPlotter.ProfilePoint) = CutDesignProfile(verts, inp, terrain)
        ' 设计面覆盖范围以图上 3D 面为准：剖线落在没有 3D 面覆盖的区间才断线、不计面积。
        ' 不能拿「相邻两设计点相距多远」当判据——场平面内部没有边坡线/马道线，两点天然隔得很远。
        Dim faceGaps As List(Of Double()) = FaceGapRanges(db, verts)
        If faceGaps Is Nothing Then
            faceGaps = New List(Of Double())()
            ed.WriteMessage(vbLf & prefix_name & "图上没有 3D 面（图层 " & CF_FACE_LAYER &
                            "），设计线空档只按坡口线判（相邻不同边坡的坡口线之间不连线）。")
        End If
        Dim curves As New List(Of SectionPlotter.ProfileCurve)()
        Dim areaCut As Double = 0.0, areaFill As Double = 0.0, totalLen As Double = 0.0
        Dim minElev As Double = Double.MaxValue
        If Not BuildProfile(verts, terrain, design, curves, areaCut, areaFill, totalLen, minElev, faceGaps) Then
            ed.WriteMessage(vbLf & prefix_name & "剖切线与数模没有交集，未出图。")
            Return False
        End If

        Dim ox As Double, oy As Double
        If Not PromptHelper.GetLowerLeft(ed, "请点取剖面图左下角位置（回车默认原坐标）: ", 0, minElev, ox, oy) Then Return False
        Dim marks As List(Of SectionPlotter.SectionMarker) = Module_SectionMarker.PlanObjMarks(db, verts)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, 0.1, scale, scale, topNote, marks)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "剖切长度 " & FmtNum(totalLen) & " m；挖方面积 " & FmtNum(areaCut) &
                        " m²，填方面积 " & FmtNum(areaFill) & " m²（地面线沿数模边求交，设计线沿图上三维线求交，均无采样步长误差）")
        If design Is Nothing OrElse design.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "剖切线上没有压到设计坡面（轮廓/边坡/马道/坡口线或设计纵线），仅剖出地面线。")
        Else
            Dim toeCnt As Integer = 0
            For Each q As SectionPlotter.ProfilePoint In design
                If q.Kind = KIND_TOE Then toeCnt += 1
            Next
            ed.WriteMessage(vbLf & prefix_name & "设计线由图上三维线求交得到，交点 " & design.Count &
                            " 个（落在坡口线上的 " & toeCnt & " 个；不连线段：相邻不同边坡坡口 " & ToeGapsOf(design).Count &
                            " 段、无 3D 面覆盖空档 " & faceGaps.Count & " 段）。")
        End If
        ed.WriteMessage(vbLf & "✅ " & prefix_name & "剖面图已绘制（地面线 " & CP_LINE_GROUND &
                        "，设计面线 " & CP_LINE_DESIGN & "；比例 1:" & scale.ToString("0") & "）")
        If marks.Count > 0 Then
            Dim names As New List(Of String)()
            For Each m As SectionPlotter.SectionMarker In marks
                names.Add(m.Name & " 桩号 " & FmtNum(CDbl(m.Station)))
            Next
            ed.WriteMessage(vbLf & prefix_name & "剖到平面构造物 " & marks.Count & " 处（" &
                            String.Join("、", names.ToArray()) & "），已在图上标名称。")
        End If
        Return True
    End Function

    ''' <summary>
    ''' 参与剖切的三维线：边坡线 / 马道线 / 坡口线 / 设计纵线（节点高程已赋 Z），每条带自身类型。
    ''' 轮廓线不再参与基于设计线的剖切（BSSEC / BSXS 共用）。
    ''' </summary>
    Friend Shared Function CutLinesOf(inp As TrimRay3dInput) As List(Of TrimRay3dLine)
        Dim all As New List(Of TrimRay3dLine)()
        For Each c As TrimRay3dLine In inp.Feats
            If c.Pts.Count >= 2 Then all.Add(c)
        Next
        For Each a As List(Of Point3d) In inp.AxisZ
            If a.Count >= 2 Then all.Add(New TrimRay3dLine() With {.Pts = a, .Kind = KIND_AXIS})
        Next
        Return all
    End Function

    ''' <summary>
    ''' 一条剖面折线与图上三维线求交，返回按桩号升序的设计点（桩号, 高程, 来源类型）。
    ''' 交点平面位置落在线上、高程沿该线内插，所以交点是坡面上的真点：
    ''' 坡面折点由边坡线/马道线/坡口线给出，断面级采样由轮廓线给出，坡面起点由设计纵线给出。
    ''' 每条点的类型取自线的 XData 程序名（见 LineKindOf），坡口点还带线的边坡编号，
    ''' 供「相邻两坡口线分属不同边坡才不连线」判定。
    ''' 桩号 = 沿剖面折线的平面累计长度。给了数模时再把外端沿末级坡面收到地面（CloseToGround），
    ''' 斜切处设计线不会悬空。
    ''' </summary>
    Friend Shared Function CutDesignProfile(verts As List(Of Point3d), inp As TrimRay3dInput,
                                            Optional terrain As TerrainModel = Nothing) As List(Of SectionPlotter.ProfilePoint)
        Dim res As New List(Of SectionPlotter.ProfilePoint)()
        Dim lines As List(Of TrimRay3dLine) = CutLinesOf(inp)
        Dim cum As Double = 0.0
        For s As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(s), b As Point3d = verts(s + 1)
            Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len > CP_TOL Then
                For Each ln As TrimRay3dLine In lines
                    CutOneLine(ln, a, dx, dy, len, cum, res)
                Next
            End If
            cum += len
        Next
        Return CloseToGround(MergeCutPoints(res), verts, terrain)
    End Function

    ''' <summary>
    ''' 设计线收口：剖线与轮廓不共线时（折点扇射、马道/边坡补插射线、凹点截断射线，方向都偏离法向），
    ''' 剖线是斜着切过轮廓的，最后那个设计交点落在坡面上、并不是轮廓末端的交地点，
    ''' 设计线因此停在半空、与地面线之间差一截（斜得越狠、级数越少越明显）。
    ''' 处理：沿最后一坡面（末两点的坡率）向前延长，与地面线第一次相交处补一个交地点，
    ''' 高程取数模，桩号与地面线共用同一个 → 设计线正好落在地面线上。
    ''' 端点本来就在地面上（±CP_TIE_TOL）、无数模、或延长 CP_TIE_MAX 还不交地，都不动。
    ''' </summary>
    Private Shared Function CloseToGround(design As List(Of SectionPlotter.ProfilePoint),
                                          verts As List(Of Point3d), terrain As TerrainModel) As List(Of SectionPlotter.ProfilePoint)
        If design Is Nothing OrElse design.Count < 2 OrElse terrain Is Nothing Then Return design
        Dim cum As New List(Of Double)()
        cum.Add(0.0)
        For k As Integer = 0 To verts.Count - 2
            cum.Add(cum(k) + PlanDist(verts(k), verts(k + 1)))
        Next
        Dim sEnd As Double = cum(cum.Count - 1)
        Dim n As Integer = design.Count
        Dim s0 As Double = CDbl(design(n - 2).Station), z0 As Double = CDbl(design(n - 2).Elev)
        Dim s1 As Double = CDbl(design(n - 1).Station), z1 As Double = CDbl(design(n - 1).Elev)
        If s1 - s0 <= CP_TOL Then Return design
        Dim g1 As Double? = GroundAt(verts, cum, terrain, s1)
        If Not g1.HasValue OrElse Math.Abs(z1 - g1.Value) <= CP_TIE_TOL Then Return design
        Dim slope As Double = (z1 - z0) / (s1 - s0)          ' 最后一坡面的坡率（沿剖线）
        Dim sPrev As Double = s1, dPrev As Double = z1 - g1.Value
        Dim cur As Double = s1
        Do
            cur = Math.Min(cur + CP_TIE_STEP, sEnd)
            Dim g As Double? = GroundAt(verts, cum, terrain, cur)
            If g.HasValue Then
                Dim d As Double = z1 + slope * (cur - s1) - g.Value
                If d * dPrev <= 0.0 Then
                    Dim tie As Double = If(Math.Abs(dPrev - d) <= CP_TOL, sPrev, sPrev + (cur - sPrev) * dPrev / (dPrev - d))
                    Dim gt As Double? = GroundAt(verts, cum, terrain, tie)
                    design.Add(New SectionPlotter.ProfilePoint(CDec(tie), CDec(If(gt.HasValue, gt.Value, g.Value))))
                    Return design
                End If
                sPrev = cur : dPrev = d
            End If
            If cur >= sEnd - CP_TOL OrElse cur - s1 > CP_TIE_MAX Then Return design
        Loop
    End Function

    ''' <summary>剖线上某桩号处的数模地面高程；出网返回 Nothing。</summary>
    Private Shared Function GroundAt(verts As List(Of Point3d), cum As List(Of Double),
                                     terrain As TerrainModel, sta As Double) As Double?
        Dim p As Point3d = PointAtStation(verts, cum, sta)
        Return terrain.ElevateAtD(p.X, p.Y, False)
    End Function

    ''' <summary>
    ''' 一条三维线与剖线一段的交点：平面叉积求交、高程沿该线线性内插，交点带上该线类型；
    ''' 两者几乎重合（剖线顺着这条线走，如沿轮廓出横断面）时改收线的自身节点，保证走线也有连续剖面。
    ''' </summary>
    Private Shared Sub CutOneLine(ln As TrimRay3dLine, a As Point3d, dx As Double, dy As Double,
                                  len As Double, cum As Double, res As List(Of SectionPlotter.ProfilePoint))
        Dim pts As List(Of Point3d) = ln.Pts
        Dim minX As Double = Double.MaxValue, maxX As Double = Double.MinValue
        Dim minY As Double = Double.MaxValue, maxY As Double = Double.MinValue
        For Each p As Point3d In pts
            minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
            minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
        Next
        ' 平面包围盒不相交就整条跳过（线成百上千条，先粗筛）
        If maxX < Math.Min(a.X, a.X + dx) - CP_BOX_TOL OrElse minX > Math.Max(a.X, a.X + dx) + CP_BOX_TOL OrElse
           maxY < Math.Min(a.Y, a.Y + dy) - CP_BOX_TOL OrElse minY > Math.Max(a.Y, a.Y + dy) + CP_BOX_TOL Then Return

        For i As Integer = 0 To pts.Count - 2
            Dim p0 As Point3d = pts(i), p1 As Point3d = pts(i + 1)
            Dim ex As Double = p1.X - p0.X, ey As Double = p1.Y - p0.Y
            Dim ox As Double = p0.X - a.X, oy As Double = p0.Y - a.Y
            Dim den As Double = dx * ey - dy * ex
            If Math.Abs(den) > 1.0E-9 Then
                Dim t As Double = (ox * ey - oy * ex) / den       ' 剖线段参数
                Dim u As Double = (ox * dy - oy * dx) / den       ' 三维线段参数
                If t >= -CP_TOL AndAlso t <= 1.0 + CP_TOL AndAlso u >= -CP_TOL AndAlso u <= 1.0 + CP_TOL Then
                    res.Add(New SectionPlotter.ProfilePoint(CDec(cum + t * len),
                                                            CDec(p0.Z + (p1.Z - p0.Z) * u), ln.Kind, ToeGroupOf(ln)))
                End If
            ElseIf Math.Abs(ox * dy - oy * dx) / len <= CP_MERGE_TOL Then
                ' 平行且贴线：把线段两端收进剖面（剖线沿轮廓/坡顶线走的情形）
                For Each p As Point3d In New Point3d() {p0, p1}
                    Dim t As Double = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (len * len)
                    If t >= -CP_TOL AndAlso t <= 1.0 + CP_TOL Then
                        res.Add(New SectionPlotter.ProfilePoint(CDec(cum + t * len), CDec(p.Z), ln.Kind, ToeGroupOf(ln)))
                    End If
                Next
            End If
        Next
    End Sub

    ''' <summary>交点带走的边坡编号：只有坡口线才有（取自线的 XData 边坡编号），其它线给 0。</summary>
    Private Shared Function ToeGroupOf(ln As TrimRay3dLine) As Integer
        Return If(ln.Kind = KIND_TOE, ln.GroupNo, 0)
    End Function

    ''' <summary>交点按桩号排序；同一位置被两条线各切一次（差 2cm 内）只留一个。
    ''' 轮廓末点就在坡口线上，坡口位置必然被「坡口线」与「轮廓线」各切一次：
    ''' 坐标/高程取其它线那个点（它才是坡面上的真点），但「这里是坡口」和「归属哪条边坡的坡口线」必须留下——
    ''' 「相邻不同边坡的坡口点之间不连线」全靠这两个标记，早先整点换成轮廓点，标记一丢判据永远不成立。
    ''' 正常穿过设计面时两坡口点之间隔着整条坡面（大量轮廓交点），不会因此误判成空档。</summary>
    Private Shared Function MergeCutPoints(pts As List(Of SectionPlotter.ProfilePoint)) As List(Of SectionPlotter.ProfilePoint)
        pts.Sort(Function(p, q) p.Station.CompareTo(q.Station))
        Dim out As New List(Of SectionPlotter.ProfilePoint)()
        For Each q As SectionPlotter.ProfilePoint In pts
            Dim k As Integer = out.Count - 1
            ' 只有「同一个三维点被两条线各切一次」才合并；同桩号但高程差得远的是竖直段的两端
            ' （末端垂直交地：坡顶线与坡口线平面重合、高程差一整级），合并就把这段竖线抹掉了
            If k >= 0 AndAlso CDbl(q.Station) - CDbl(out(k).Station) <= CP_MERGE_TOL AndAlso
               Math.Abs(CDbl(q.Elev) - CDbl(out(k).Elev)) <= CP_MERGE_TOL Then
                Dim prevToe As Boolean = (out(k).Kind = KIND_TOE)
                Dim pick As SectionPlotter.ProfilePoint = If(q.Kind <> KIND_TOE, q, out(k))
                If prevToe OrElse q.Kind = KIND_TOE Then
                    pick.Kind = KIND_TOE
                    pick.ToeGroup = If(prevToe AndAlso out(k).ToeGroup <> 0, out(k).ToeGroup, q.ToeGroup)
                End If
                out(k) = pick
                Continue For
            End If
            out.Add(q)
        Next
        OrderVerticalRuns(out)
        Return out
    End Function

    ''' <summary>同桩号竖直段定向：竖线两端谁在前，按「离前一个剖面点更近的那端先走」定，
    ''' 剖面折线才不会从坡顶先斜穿到坡口再折回来。竖直段就一段两点，逐对检查即可。</summary>
    Private Shared Sub OrderVerticalRuns(pts As List(Of SectionPlotter.ProfilePoint))
        For i As Integer = 0 To pts.Count - 2
            Dim a As SectionPlotter.ProfilePoint = pts(i), b As SectionPlotter.ProfilePoint = pts(i + 1)
            If CDbl(b.Station) - CDbl(a.Station) > CP_MERGE_TOL Then Continue For
            If Math.Abs(CDbl(b.Elev) - CDbl(a.Elev)) <= CP_MERGE_TOL Then Continue For
            Dim refZ As Double = Double.NaN
            If i > 0 Then
                refZ = CDbl(pts(i - 1).Elev)
            ElseIf i + 2 < pts.Count Then
                refZ = CDbl(pts(i + 2).Elev)
            End If
            If Double.IsNaN(refZ) Then Continue For
            If Math.Abs(CDbl(b.Elev) - refZ) < Math.Abs(CDbl(a.Elev) - refZ) Then
                pts(i) = b : pts(i + 1) = a
            End If
        Next
    End Sub

    ''' <summary>
    ''' 设计剖面在桩号 s 处的高程：设计点之间线性内插（交点本身就是坡面折点，折点之间是直坡面）；
    ''' 超出两端、或落进 blocked 空档（没有 3D 面覆盖的区间 / 相邻不同边坡的坡口线之间）返回 NaN，剖面在此断开。
    ''' </summary>
    Friend Shared Function DesignElevAt(design As List(Of SectionPlotter.ProfilePoint),
                                        blocked As List(Of Double()), s As Double) As Double
        If design Is Nothing OrElse design.Count = 0 Then Return Double.NaN
        If s < CDbl(design(0).Station) - CP_TOL OrElse s > CDbl(design(design.Count - 1).Station) + CP_TOL Then Return Double.NaN
        If InGap(blocked, s) Then Return Double.NaN
        For i As Integer = 0 To design.Count - 2
            Dim s0 As Double = CDbl(design(i).Station), s1 As Double = CDbl(design(i + 1).Station)
            If s > s1 + CP_TOL Then Continue For
            If s1 - s0 <= CP_TOL Then Return CDbl(design(i).Elev)
            Dim t As Double = Math.Max(0.0, Math.Min(1.0, (s - s0) / (s1 - s0)))
            Return CDbl(design(i).Elev) + (CDbl(design(i + 1).Elev) - CDbl(design(i).Elev)) * t
        Next
        Return CDbl(design(design.Count - 1).Elev)
    End Function

    ''' <summary>
    ''' 沿线求剖面：桩号表 = 数模三角网边交点 ∪ 设计交点桩号，两条线共用同一把尺子；
    ''' 地面线在数模范围内一律画，设计线只在坡面范围内画，挖填面积只在两曲面都有值处累加
    ''' （断点之间两曲面均为平面 → 梯形即精确）。
    ''' gaps 是额外的「设计线不连」区间：剖设计面时是两片 3D 面之间的空档，
    ''' 剖设计线时是图上 3D 面没有覆盖到的区段（与坡口空档同一套判据）；
    ''' 区间内设计高程取 NaN，剖面在此断开、也不计挖填面积。
    ''' 返回 False 表示整条线上没有任何地点。
    ''' </summary>
    Private Function BuildProfile(verts As List(Of Point3d), terrain As TerrainModel,
                                  design As List(Of SectionPlotter.ProfilePoint),
                                  curves As List(Of SectionPlotter.ProfileCurve),
                                  ByRef areaCut As Double, ByRef areaFill As Double,
                                  ByRef totalLen As Double, ByRef minElev As Double,
                                  Optional gaps As List(Of Double()) = Nothing) As Boolean
        ' 各顶点累计桩号
        Dim cum As New List(Of Double)()
        cum.Add(0.0)
        For s As Integer = 0 To verts.Count - 2
            cum.Add(cum(s) + PlanDist(verts(s), verts(s + 1)))
        Next
        totalLen = cum(cum.Count - 1)

        ' 桩号表：地面断点 + 设计交点
        Dim breaks As New List(Of Double)()
        For s As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(s), b As Point3d = verts(s + 1)
            Dim segLen As Double = cum(s + 1) - cum(s)
            If segLen <= CP_TOL Then Continue For
            Dim ux As Double = (b.X - a.X) / segLen, uy As Double = (b.Y - a.Y) / segLen
            For Each r As Double In LineBreaks(terrain, a.X, a.Y, ux, uy, segLen)
                breaks.Add(cum(s) + r)
            Next
        Next
        If design IsNot Nothing Then
            For Each q As SectionPlotter.ProfilePoint In design
                breaks.Add(CDbl(q.Station))
            Next
        End If
        ' 相邻两坡口点分属不同边坡：坡口线是沿坡脚的横向线，剖线连着切过两条不同边坡的坡口线时，
        ' 它们之间的连线不是设计坡面，这一段设计线断开、也不计挖填面积（否则就是在两个坡脚点之间拉一条假连线）；
        ' 同一边坡的坡口线被切两次仍照常连线。剖设计面时再加上面片之间的空档，两者同一套判据
        Dim blocked As List(Of Double()) = ToeGapsOf(design)
        If gaps IsNot Nothing Then blocked.AddRange(gaps)
        ' 空档里补一个桩号：两点之间若正好没有别的采样点，只靠端点判定命中不了空档，假连线照样画出来
        For Each g As Double() In blocked
            If g(1) - g(0) > CP_MERGE_TOL Then breaks.Add((g(0) + g(1)) / 2.0)
        Next
        breaks.Sort()
        Dim stations As New List(Of Double)()
        For Each q As Double In breaks
            If stations.Count = 0 OrElse q - stations(stations.Count - 1) > CP_MERGE_TOL Then stations.Add(q)
        Next

        Dim gnd As List(Of SectionPlotter.ProfilePoint) = Nothing
        Dim prevZt As Double = 0.0, prevZd As Double = 0.0, prevSta As Double = 0.0
        Dim hasPrev As Boolean = False
        For Each sta As Double In stations
            Dim p As Point3d = PointAtStation(verts, cum, sta)
            Dim zt As Double? = terrain.ElevateAtD(p.X, p.Y, False)
            Dim zd As Double = DesignElevAt(design, blocked, sta)

            ' 地面线：数模范围内一律记录，出网才断开
            If zt.HasValue Then
                If gnd Is Nothing Then gnd = New List(Of SectionPlotter.ProfilePoint)()
                gnd.Add(New SectionPlotter.ProfilePoint(CDec(sta), CDec(zt.Value)))
                If zt.Value < minElev Then minElev = zt.Value
            Else
                FlushRun(curves, gnd, CP_LINE_GROUND, CShort(3), SectionPlotter.SectionGroundKind) : gnd = Nothing
            End If

            ' 挖填面积：只有两曲面都有值时才有意义
            If zt.HasValue AndAlso Not Double.IsNaN(zd) Then
                If hasPrev Then
                    Dim d0 As Double = prevZd - prevZt, d1 As Double = zd - zt.Value
                    Dim w As Double = sta - prevSta
                    If d0 >= 0.0 AndAlso d1 >= 0.0 Then
                        areaFill += (d0 + d1) * w / 2.0
                    ElseIf d0 <= 0.0 AndAlso d1 <= 0.0 Then
                        areaCut += (-d0 - d1) * w / 2.0
                    Else
                        Dim t As Double = d0 / (d0 - d1)
                        Dim a0 As Double = Math.Abs(d0) * w * t / 2.0
                        Dim a1 As Double = Math.Abs(d1) * w * (1.0 - t) / 2.0
                        If d0 > 0.0 Then areaFill += a0 : areaCut += a1 Else areaCut += a0 : areaFill += a1
                    End If
                End If
                prevZt = zt.Value : prevZd = zd : prevSta = sta : hasPrev = True
            Else
                hasPrev = False
            End If
        Next

        FlushRun(curves, gnd, CP_LINE_GROUND, CShort(3), SectionPlotter.SectionGroundKind)
        DrawDesignRun(curves, design, blocked, minElev)
        Return curves.Count > 0
    End Function

    ''' <summary>
    ''' 设计线按交点自身成折线（不再按桩号表逐站插值）：桩号表是单值映射，同一桩号只能给一个高程，
    ''' 末端垂直交地处「坡顶线 + 坡口线」在同一桩号上下两点，逐站取值必然只剩一点、竖线丢失。
    ''' 断开只按 blocked 判：相邻不同边坡的坡口线之间、或没有 3D 面覆盖的区段；交点相距多远本身不构成断口
    ''' （场平面内部没有边坡线/马道线，两个交点本来就隔得远，但它是一整片平面）。
    ''' </summary>
    Private Shared Sub DrawDesignRun(curves As List(Of SectionPlotter.ProfileCurve),
                                     design As List(Of SectionPlotter.ProfilePoint),
                                     blocked As List(Of Double()), ByRef minElev As Double)
        If design Is Nothing OrElse design.Count < 2 Then Return
        Dim run As New List(Of SectionPlotter.ProfilePoint)()
        For Each q As SectionPlotter.ProfilePoint In design
            If run.Count > 0 Then
                Dim pv As SectionPlotter.ProfilePoint = run(run.Count - 1)
                If SpanCrossesGap(CDbl(pv.Station), CDbl(q.Station), blocked) Then
                    FlushDesignRun(curves, run)
                    run = New List(Of SectionPlotter.ProfilePoint)()
                End If
            End If
            run.Add(q)
            If CDbl(q.Elev) < minElev Then minElev = CDbl(q.Elev)
        Next
        FlushDesignRun(curves, run)
    End Sub

    ''' <summary>一段设计线（桩号 a~b）是否穿过任一空档区间（只要区间内部与它有重叠就算）。</summary>
    Private Shared Function SpanCrossesGap(a As Double, b As Double, gaps As List(Of Double())) As Boolean
        If gaps Is Nothing Then Return False
        For Each g As Double() In gaps
            If b > g(0) + CP_MERGE_TOL AndAlso a < g(1) - CP_MERGE_TOL Then Return True
        Next
        Return False
    End Function

    ''' <summary>一段设计线转曲线：全程用设计面图层与洋红，不再按坡面/马道分色。</summary>
    Private Shared Sub FlushDesignRun(curves As List(Of SectionPlotter.ProfileCurve),
                                      pts As List(Of SectionPlotter.ProfilePoint))
        FlushRun(curves, pts, CP_LINE_DESIGN, CShort(6), SectionPlotter.SectionDesignKind)
    End Sub

    ''' <summary>相邻两个设计交点都在坡口线上、且归属不同边坡（XData 边坡编号不同）时，这两点之间是一段空档。
    ''' 同一边坡的坡口线被剖线切两次照常连线；边坡编号未知（0，坡口线没写属性）按不同边坡处理，保持不连线。</summary>
    Private Shared Function ToeGapsOf(design As List(Of SectionPlotter.ProfilePoint)) As List(Of Double())
        Dim gaps As New List(Of Double())()
        If design Is Nothing OrElse design.Count < 2 Then Return gaps
        For i As Integer = 0 To design.Count - 2
            If design(i).Kind = KIND_TOE AndAlso design(i + 1).Kind = KIND_TOE Then
                Dim g0 As Integer = design(i).ToeGroup, g1 As Integer = design(i + 1).ToeGroup
                If g0 <= 0 OrElse g1 <= 0 OrElse g0 <> g1 Then
                    gaps.Add(New Double() {CDbl(design(i).Station), CDbl(design(i + 1).Station)})
                End If
            End If
        Next
        Return gaps
    End Function

    ''' <summary>桩号是否落在空档区间内（端点本身仍是设计点，不判在空档里）。</summary>
    Private Shared Function InGap(gaps As List(Of Double()), sta As Double) As Boolean
        For Each g As Double() In gaps
            If sta > g(0) + CP_MERGE_TOL AndAlso sta < g(1) - CP_MERGE_TOL Then Return True
        Next
        Return False
    End Function

    ''' <summary>
    ''' 一段连续剖面点转成一条曲线；点数不足 2 直接丢弃。
    ''' kind 非空时按对象类型写 CUT_XDATA_APP 扩展数据（第 1 个字段对象类型，其后逐节点一个高程），
    ''' 与 tinsec 出来的剖面线同一口径，TNELE 才能在线上标高程。
    ''' </summary>
    Private Shared Sub FlushRun(curves As List(Of SectionPlotter.ProfileCurve),
                                pts As List(Of SectionPlotter.ProfilePoint),
                                layer As String, aci As Short, kind As String)
        If pts Is Nothing OrElse pts.Count < 2 Then Return
        curves.Add(New SectionPlotter.ProfileCurve(pts, layer, aci, LineWeight.ByLayer, kind))
    End Sub

    ''' <summary>沿剖切折线的桩号取平面点（段内线性内插）。</summary>
    Private Shared Function PointAtStation(verts As List(Of Point3d), cum As List(Of Double), s As Double) As Point3d
        If s <= cum(0) Then Return verts(0)
        For i As Integer = 0 To cum.Count - 2
            If s > cum(i + 1) Then Continue For
            Dim len As Double = cum(i + 1) - cum(i)
            If len <= CP_TOL Then Return verts(i)
            Dim t As Double = (s - cum(i)) / len
            Return New Point3d(verts(i).X + (verts(i + 1).X - verts(i).X) * t,
                               verts(i).Y + (verts(i + 1).Y - verts(i).Y) * t, 0.0)
        Next
        Return verts(verts.Count - 1)
    End Function

    ''' <summary>
    ''' 一条线段与三角网边交点的偏距（含两端 0 与 L）。走不通（起点在网外）时退回固定步长兜底。
    ''' </summary>
    Private Function LineBreaks(model As TerrainModel, px As Double, py As Double,
                                ux As Double, uy As Double, segLen As Double) As List(Of Double)
        Dim rs As List(Of Double) = Nothing
        Try
            rs = model.GroundBreaksAlongRay(px, py, ux, uy, segLen, CInt(Math.Min(4096.0, Math.Max(64.0, segLen * 6.0))))
        Catch
            rs = Nothing
        End Try
        If rs Is Nothing OrElse rs.Count = 0 Then
            rs = New List(Of Double)()
            Dim r As Double = 0.0
            Do While r < segLen
                rs.Add(r)
                r += CP_FALLBACK_STEP
            Loop
        End If
        If rs(0) > CP_TOL Then rs.Insert(0, 0.0)
        If rs(rs.Count - 1) < segLen - CP_TOL Then rs.Add(segLen)
        Return rs
    End Function

    ''' <summary>单选一条剖切多段线（轻量多段线 / 三维多段线均可）。</summary>
    Private Function SelectProfileLine(ed As Editor, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "选择剖切多段线（可带折点）: ")
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline3d), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>读多段线顶点（平面坐标，Z 忽略）。</summary>
    Private Function ProfileVertices(tr As Transaction, id As ObjectId) As List(Of Point3d)
        Dim pts As New List(Of Point3d)()
        Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
        Dim lw As Polyline = TryCast(ent, Polyline)
        If lw IsNot Nothing Then
            For i As Integer = 0 To lw.NumberOfVertices - 1
                pts.Add(lw.GetPoint3dAt(i))
            Next
            Return pts
        End If
        Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
        If p3 IsNot Nothing Then
            For Each vid As ObjectId In p3
                Dim v As PolylineVertex3d = TryCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d)
                If v IsNot Nothing Then pts.Add(v.Position)
            Next
        End If
        Return pts
    End Function

    ''' <summary>数值文本（千分位 + 两位小数）。</summary>
    Private Shared Function FmtNum(v As Double) As String
        Return v.ToString("N2", CultureInfo.InvariantCulture)
    End Function

End Class
