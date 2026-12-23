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
''' 数据源（都是三维多段线，线本身就是数据）：轮廓线给断面级采样，边坡线/马道线/坡口线给折点级精度，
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
    ''' <summary>设计点合并容差（m）：同一个点被轮廓线与特征线各切一次时只留一个。</summary>
    Private Const CP_MERGE_TOL As Double = 0.02
    ''' <summary>设计线断开阈值（m）：两交点相距过远说明中间没有线可依，断开而不拉假连线。</summary>
    Private Const CP_DESIGN_GAP As Double = 60.0

    <CommandMethod("hwsec")>
    Public Sub CutProfile3D()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "三维剖切（数模曲面 + 图上三维设计线） hwsec（固定比例 1:1000）")

        Dim terrain As TerrainModel = TinModelManager.Current
        If terrain Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未绑定数模，请先加载 TIN（tinbld / tinset）。")
            Return
        End If
        ' 数据源：图上的三维线（与 ⑥ 放坡 / ⑦ 三维显示同一份），不重建任何曲面
        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(New Preview3DData())
        Dim lineCnt As Integer = CutLinesOf(inp).Count
        If lineCnt = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有可剖切的三维线（轮廓 " & TRIMRAY3_LAYER & "、边坡线 " &
                            SLOPE_LINE_LAYER & "、马道线 " & BERM_LINE_LAYER & "、坡口线 " & TRIMRAY_TOE_LAYER &
                            "，需 2 条以上），请先运行 ⑥ 放坡。")
            Return
        End If

        Dim plId As ObjectId
        If Not SelectProfileLine(ed, plId) Then Return

        ' 出图比例固定 1:1000（DrawProfiles 默认 scaleHoriz=scaleVert=1000），不再询问
        Dim curves As New List(Of SectionPlotter.ProfileCurve)()
        Dim areaCut As Double = 0.0, areaFill As Double = 0.0, totalLen As Double = 0.0
        Dim minElev As Double = Double.MaxValue
        Dim design As List(Of SectionPlotter.ProfilePoint) = Nothing
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim verts As List(Of Point3d) = ProfileVertices(tr, plId)
            If verts.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "剖切多段线顶点不足 2 个。")
                Return
            End If
            design = CutDesignProfile(verts, inp)
            If Not BuildProfile(verts, terrain, design, curves, areaCut, areaFill, totalLen, minElev) Then
                ed.WriteMessage(vbLf & prefix_name & "剖切线与数模没有交集，未出图。")
                Return
            End If

            Dim ox As Double, oy As Double
            If Not PromptHelper.GetLowerLeft(ed, "请点取剖面图左下角位置（回车默认原坐标）: ", 0, minElev, ox, oy) Then Return
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "剖切长度 " & FmtNum(totalLen) & " m；挖方面积 " & FmtNum(areaCut) &
                        " m²，填方面积 " & FmtNum(areaFill) & " m²（地面线沿数模边求交，设计线沿图上三维线求交，均无采样步长误差）")
        If design Is Nothing OrElse design.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "剖切线上没有压到设计坡面（轮廓/边坡/马道/坡口线或设计纵线），仅剖出地面线。")
        Else
            ed.WriteMessage(vbLf & prefix_name & "设计线由图上三维线求交得到，交点 " & design.Count & " 个。")
        End If
        ed.WriteMessage(vbLf & "✅ " & prefix_name & "剖面图已绘制（地面线 " & CP_LINE_GROUND &
                        "，设计面线 " & CP_LINE_DESIGN & "；固定比例 1:1000）")
    End Sub

    ' ===== 剖切三维线：图上三维线求交（hwsec 与 wftrimraysec 共用） =====

    ''' <summary>参与剖切的三维线：轮廓线 / 边坡线 / 马道线 / 坡口线 / 设计纵线（节点高程已赋 Z）。</summary>
    Friend Shared Function CutLinesOf(inp As TrimRay3dInput) As List(Of List(Of Point3d))
        Dim all As New List(Of List(Of Point3d))()
        For Each c As TrimRay3dLine In inp.Contours
            If c.Pts.Count >= 2 Then all.Add(c.Pts)
        Next
        For Each c As TrimRay3dLine In inp.Feats
            If c.Pts.Count >= 2 Then all.Add(c.Pts)
        Next
        For Each a As List(Of Point3d) In inp.AxisZ
            If a.Count >= 2 Then all.Add(a)
        Next
        Return all
    End Function

    ''' <summary>
    ''' 一条剖面折线与图上三维线求交，返回按桩号升序的设计点（桩号, 高程）。
    ''' 交点平面位置落在线上、高程沿该线内插，所以交点是坡面上的真点：
    ''' 坡面折点由边坡线/马道线/坡口线给出，断面级采样由轮廓线给出，坡面起点由设计纵线给出。
    ''' 桩号 = 沿剖面折线的平面累计长度。
    ''' </summary>
    Friend Shared Function CutDesignProfile(verts As List(Of Point3d), inp As TrimRay3dInput) As List(Of SectionPlotter.ProfilePoint)
        Dim res As New List(Of SectionPlotter.ProfilePoint)()
        Dim lines As List(Of List(Of Point3d)) = CutLinesOf(inp)
        Dim cum As Double = 0.0
        For s As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(s), b As Point3d = verts(s + 1)
            Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len > CP_TOL Then
                For Each ln As List(Of Point3d) In lines
                    CutOneLine(ln, a, dx, dy, len, cum, res)
                Next
            End If
            cum += len
        Next
        Return MergeCutPoints(res)
    End Function

    ''' <summary>
    ''' 一条三维线与剖线一段的交点：平面叉积求交、高程沿该线线性内插；
    ''' 两者几乎重合（剖线顺着这条线走，如沿轮廓出横断面）时改收线的自身节点，保证走线也有连续剖面。
    ''' </summary>
    Private Shared Sub CutOneLine(ln As List(Of Point3d), a As Point3d, dx As Double, dy As Double,
                                  len As Double, cum As Double, res As List(Of SectionPlotter.ProfilePoint))
        Dim minX As Double = Double.MaxValue, maxX As Double = Double.MinValue
        Dim minY As Double = Double.MaxValue, maxY As Double = Double.MinValue
        For Each p As Point3d In ln
            minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
            minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
        Next
        ' 平面包围盒不相交就整条跳过（线成百上千条，先粗筛）
        If maxX < Math.Min(a.X, a.X + dx) - CP_MERGE_TOL OrElse minX > Math.Max(a.X, a.X + dx) + CP_MERGE_TOL OrElse
           maxY < Math.Min(a.Y, a.Y + dy) - CP_MERGE_TOL OrElse minY > Math.Max(a.Y, a.Y + dy) + CP_MERGE_TOL Then Return

        For i As Integer = 0 To ln.Count - 2
            Dim p0 As Point3d = ln(i), p1 As Point3d = ln(i + 1)
            Dim ex As Double = p1.X - p0.X, ey As Double = p1.Y - p0.Y
            Dim ox As Double = p0.X - a.X, oy As Double = p0.Y - a.Y
            Dim den As Double = dx * ey - dy * ex
            If Math.Abs(den) > 1.0E-9 Then
                Dim t As Double = (ox * ey - oy * ex) / den       ' 剖线段参数
                Dim u As Double = (ox * dy - oy * dx) / den       ' 三维线段参数
                If t >= -CP_TOL AndAlso t <= 1.0 + CP_TOL AndAlso u >= -CP_TOL AndAlso u <= 1.0 + CP_TOL Then
                    res.Add(New SectionPlotter.ProfilePoint(CDec(cum + t * len),
                                                            CDec(p0.Z + (p1.Z - p0.Z) * u)))
                End If
            ElseIf Math.Abs(ox * dy - oy * dx) / len <= CP_MERGE_TOL Then
                ' 平行且贴线：把线段两端收进剖面（剖线沿轮廓/坡顶线走的情形）
                For Each p As Point3d In New Point3d() {p0, p1}
                    Dim t As Double = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (len * len)
                    If t >= -CP_TOL AndAlso t <= 1.0 + CP_TOL Then
                        res.Add(New SectionPlotter.ProfilePoint(CDec(cum + t * len), CDec(p.Z)))
                    End If
                Next
            End If
        Next
    End Sub

    ''' <summary>交点按桩号排序；同一位置被两条线各切一次（差 2cm 内）只留第一个。</summary>
    Private Shared Function MergeCutPoints(pts As List(Of SectionPlotter.ProfilePoint)) As List(Of SectionPlotter.ProfilePoint)
        pts.Sort(Function(p, q) p.Station.CompareTo(q.Station))
        Dim out As New List(Of SectionPlotter.ProfilePoint)()
        For Each q As SectionPlotter.ProfilePoint In pts
            If out.Count > 0 AndAlso CDbl(q.Station) - CDbl(out(out.Count - 1).Station) <= CP_MERGE_TOL Then Continue For
            out.Add(q)
        Next
        Return out
    End Function

    ''' <summary>
    ''' 设计剖面在桩号 s 处的高程：设计点之间线性内插（交点本身就是坡面折点，折点之间是直坡面）；
    ''' 超出两端、或落进大于 CP_DESIGN_GAP 的空档（该处坡面没有线可依）返回 NaN，剖面在此断开。
    ''' </summary>
    Friend Shared Function DesignElevAt(design As List(Of SectionPlotter.ProfilePoint), s As Double) As Double
        If design Is Nothing OrElse design.Count = 0 Then Return Double.NaN
        If s < CDbl(design(0).Station) - CP_TOL OrElse s > CDbl(design(design.Count - 1).Station) + CP_TOL Then Return Double.NaN
        For i As Integer = 0 To design.Count - 2
            Dim s0 As Double = CDbl(design(i).Station), s1 As Double = CDbl(design(i + 1).Station)
            If s > s1 + CP_TOL Then Continue For
            If s1 - s0 > CP_DESIGN_GAP Then
                If s - s0 <= CP_MERGE_TOL Then Return CDbl(design(i).Elev)
                If s1 - s <= CP_MERGE_TOL Then Return CDbl(design(i + 1).Elev)
                Return Double.NaN
            End If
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
    ''' 返回 False 表示整条线上没有任何地点。
    ''' </summary>
    Private Function BuildProfile(verts As List(Of Point3d), terrain As TerrainModel,
                                  design As List(Of SectionPlotter.ProfilePoint),
                                  curves As List(Of SectionPlotter.ProfileCurve),
                                  ByRef areaCut As Double, ByRef areaFill As Double,
                                  ByRef totalLen As Double, ByRef minElev As Double) As Boolean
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
        breaks.Sort()
        Dim stations As New List(Of Double)()
        For Each q As Double In breaks
            If stations.Count = 0 OrElse q - stations(stations.Count - 1) > CP_MERGE_TOL Then stations.Add(q)
        Next

        Dim gnd As List(Of SectionPlotter.ProfilePoint) = Nothing
        Dim des As List(Of SectionPlotter.ProfilePoint) = Nothing
        Dim prevZt As Double = 0.0, prevZd As Double = 0.0, prevSta As Double = 0.0
        Dim hasPrev As Boolean = False
        For Each sta As Double In stations
            Dim p As Point3d = PointAtStation(verts, cum, sta)
            Dim zt As Double? = terrain.ElevateAtD(p.X, p.Y, False)
            Dim zd As Double = DesignElevAt(design, sta)

            ' 地面线：数模范围内一律记录，出网才断开
            If zt.HasValue Then
                If gnd Is Nothing Then gnd = New List(Of SectionPlotter.ProfilePoint)()
                gnd.Add(New SectionPlotter.ProfilePoint(CDec(sta), CDec(zt.Value)))
                If zt.Value < minElev Then minElev = zt.Value
            Else
                FlushRun(curves, gnd, CP_LINE_GROUND, CShort(3)) : gnd = Nothing
            End If

            ' 设计线：只在坡面范围内记录，坡面外断开（不画假连线）
            If Not Double.IsNaN(zd) Then
                If des Is Nothing Then des = New List(Of SectionPlotter.ProfilePoint)()
                des.Add(New SectionPlotter.ProfilePoint(CDec(sta), CDec(zd)))
                If zd < minElev Then minElev = zd
            Else
                FlushRun(curves, des, CP_LINE_DESIGN, CShort(6)) : des = Nothing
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

        FlushRun(curves, gnd, CP_LINE_GROUND, CShort(3))
        FlushRun(curves, des, CP_LINE_DESIGN, CShort(6))
        Return curves.Count > 0
    End Function

    ''' <summary>一段连续剖面点转成一条曲线；点数不足 2 直接丢弃。</summary>
    Private Shared Sub FlushRun(curves As List(Of SectionPlotter.ProfileCurve),
                                pts As List(Of SectionPlotter.ProfilePoint),
                                layer As String, aci As Short)
        If pts Is Nothing OrElse pts.Count < 2 Then Return
        curves.Add(New SectionPlotter.ProfileCurve(pts, layer, aci))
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
