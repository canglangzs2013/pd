Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：hwsec  三维剖切（数模曲面 + 设计坡面）。
''' 输入：一条多段线（允许折点）+ 已绑定的数模 + 已跑过放坡（断面缓存 _cacheSecs）。
''' 做法：地面线 = 剖切线与数模三角网所有边的交点（相邻断点间地形为平面，高程零弦误差）；
'''       设计面 = 由断面链构建设计坡面三角网（与 wfp3dm / 算量同一配对口径，
'''       坡顶/马道/坡口线均为三角形边），设计线 = 剖切线与设计三角网边求交 + ElevateAtD 内插，
'''       断点恰好落在特征折点上，无采样步长误差。
''' 输出：地面线 + 设计坡面线两条剖面曲线（缺口自动断开），共用 SectionPlotter 的图框/网格/刻度；
'''       出图比例：剖切前提示输入水平/竖向比例分母（默认 1000 = 现状 1:1 图形单位），图下备注实际比例；
'''       命令栏报剖切长度、挖方面积、填方面积。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const CP_LINE_GROUND As String = "HW_剖面_地面"
    Private Const CP_LINE_DESIGN As String = "HW_剖面_设计面"
    Private Const CP_TOL As Double = 1.0E-6
    ''' <summary>兜底步长（m）：仅在射线起点落在三角网外、取不到边交点时使用。</summary>
    Private Const CP_FALLBACK_STEP As Double = 2.0

    <CommandMethod("hwsec")>
    Public Sub CutProfile3D()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "三维剖切（数模曲面 + 设计坡面） hwsec（v2 比例输入版）")

        Dim terrain As TerrainModel = TinModelManager.Current
        If terrain Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未绑定数模，请先加载 TIN（tinbld / tinset）。")
            Return
        End If
        If Not CacheMatches(db) OrElse _cacheSecs Is Nothing OrElse _cacheSecs.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "未找到射线法放坡结果（断面缓存为空），请先运行 wfpsw2。")
            Return
        End If

        ' 设计坡面三角网：与网格转实体/算量同一份断面链、同一配对口径（特征线=三角形边）。
        ' 构不出坡面时不中断，仅剖地面线。
        Dim secs As List(Of SlopeSection) = _cacheSecs
        Dim desTin As TerrainModel = BuildDesignTin(secs)
        If desTin Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "断面链有效坡面不足，仅剖地面线，设计线省略。")
        End If

        Dim plId As ObjectId
        If Not SelectProfileLine(ed, plId) Then Return

        ' 出图比例：水平/竖向分母，默认 1000（即 1:1 图形单位），ESC 取消返回 NaN 判退
        Dim scaleH As Double = PromptHelper.GetDouble(ed, "出图水平比例分母（如 1:1000 输入 1000，图形单位按 mm）", 1000.0)
        If Double.IsNaN(scaleH) Then Return
        Dim scaleV As Double = PromptHelper.GetDouble(ed, "出图竖向比例分母（如 1:1000 输入 1000）", 1000.0)
        If Double.IsNaN(scaleV) Then Return
        If scaleH < 1.0 OrElse scaleV < 1.0 Then
            ed.WriteMessage(vbLf & prefix_name & "比例分母必须 ≥1，命令退出。")
            Return
        End If

        Dim curves As New List(Of SectionPlotter.ProfileCurve)()
        Dim areaCut As Double = 0.0, areaFill As Double = 0.0, totalLen As Double = 0.0
        Dim minElev As Double = Double.MaxValue
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim verts As List(Of Point3d) = ProfileVertices(tr, plId)
            If verts.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "剖切多段线顶点不足 2 个。")
                Return
            End If
            If Not BuildProfile(verts, terrain, desTin, curves, areaCut, areaFill, totalLen, minElev) Then
                ed.WriteMessage(vbLf & prefix_name & "剖切线与数模/设计坡面没有交集，未出图。")
                Return
            End If

            Dim ox As Double, oy As Double
            If Not PromptHelper.GetLowerLeft(ed, "请点取剖面图左下角位置（回车默认原坐标）: ", 0, minElev, ox, oy) Then Return
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, 0.1, scaleH, scaleV)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "剖切长度 " & FmtNum(totalLen) & " m；挖方面积 " & FmtNum(areaCut) &
                        " m²，填方面积 " & FmtNum(areaFill) & " m²（地面线沿数模边、设计线沿设计三角网边解析求交，均无采样步长误差）")
        ed.WriteMessage(vbLf & "✅ " & prefix_name & "剖面图已绘制（地面线" &
                        " " & CP_LINE_GROUND & "，设计面线 " & CP_LINE_DESIGN &
                        "；水平 1:" & scaleH.ToString("0.#", CultureInfo.InvariantCulture) &
                        "，竖向 1:" & scaleV.ToString("0.#", CultureInfo.InvariantCulture) & "）")
    End Sub

    ''' <summary>
    ''' 沿线求剖面：地面断点 = 数模三角网边交点，设计断点 = 设计坡面三角网边交点，两套并集；
    ''' 地面线与设计线各自独立成段（地面在数模范围内一律剖，设计线只在坡面范围内剖），
    ''' 挖填面积只在两曲面都有值处累加。
    ''' 返回 False 表示整条线上没有任何同时有地形与设计面的区段。
    ''' </summary>
    Private Function BuildProfile(verts As List(Of Point3d), terrain As TerrainModel,
                                  desTin As TerrainModel,
                                  curves As List(Of SectionPlotter.ProfileCurve),
                                  ByRef areaCut As Double, ByRef areaFill As Double,
                                  ByRef totalLen As Double, ByRef minElev As Double) As Boolean
        Dim cum As Double = 0.0
        Dim gnd As List(Of SectionPlotter.ProfilePoint) = Nothing
        Dim des As List(Of SectionPlotter.ProfilePoint) = Nothing
        Dim prevZt As Double = 0.0, prevZd As Double = 0.0, prevSta As Double = 0.0
        Dim hasPrev As Boolean = False

        For s As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(s), b As Point3d = verts(s + 1)
            Dim segLen As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If segLen <= CP_TOL Then Continue For
            Dim ux As Double = (b.X - a.X) / segLen, uy As Double = (b.Y - a.Y) / segLen
            Dim rs As List(Of Double) = LineBreaks(terrain, a.X, a.Y, ux, uy, segLen)
            If desTin IsNot Nothing Then
                rs = MergeOffsets(rs, DesignEdgeBreaks(desTin, a.X, a.Y, ux, uy, segLen))
            End If

            For Each r As Double In rs
                Dim x As Double = a.X + ux * r, y As Double = a.Y + uy * r
                Dim sta As Double = cum + r
                Dim zt As Double? = terrain.ElevateAtD(x, y, False)
                Dim zd As Double = Double.NaN
                If desTin IsNot Nothing Then
                    Dim zdq As Double? = desTin.ElevateAtD(x, y, False)
                    If zdq.HasValue Then zd = zdq.Value
                End If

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

                ' 挖填面积：只有两曲面都有值时才有意义；断点之间两曲面均为平面 → 梯形即精确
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
            cum += segLen
        Next

        totalLen = cum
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

    ''' <summary>两套断点并集（升序、1e-6 去重）。</summary>
    Private Shared Function MergeOffsets(a As List(Of Double), b As List(Of Double)) As List(Of Double)
        Dim all As New List(Of Double)(a)
        all.AddRange(b)
        all.Sort()
        Dim out As New List(Of Double)()
        For Each r As Double In all
            If out.Count = 0 OrElse r - out(out.Count - 1) > CP_TOL Then out.Add(r)
        Next
        Return out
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
