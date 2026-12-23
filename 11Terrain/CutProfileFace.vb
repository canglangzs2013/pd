Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：hwsecf  三维剖切（剖设计面）。
''' 数据源：⑦「生成边坡3d曲面」（wf3dface）写在图层 HW_地形剖切_3dface 上的 3DFACE 实体，属性在其 XData。
''' 做法：剖切线与每片设计面在平面上求交，得到「进入-离开」桩号区间；区间内高程按三角面平面方程取。
'''       面本身就是设计面，不存在「这段没有线可依」，所以不需要靠坡口线标记去判空档：
'''       两片面之间本来就是空的，剖面在那里自然断开，不画假连线。
''' 性能：每段剖线先按面的 XY 包围盒粗筛，只有包围盒相交的面才做三角求交，不遍历全部面片做几何运算。
''' 地面线仍查数模；桩号表、挖填面积、出图与 hwsec 共用 BuildProfile / SectionPlotter。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>3D 面图层名（与 wf3dface 写入的图层一致，XData 程序名同名）。</summary>
    Private Const CF_FACE_LAYER As String = "HW_地形剖切_3dface"
    ''' <summary>面属性缺失时判马道的高差容差（m）：马道面是水平的，只容忍插值点的浮点误差。</summary>
    Private Const CF_FLAT_TOL As Double = 1.0E-3
    ''' <summary>求交判「点落在三角内/边上」的容差：回到严格判定。
    ''' 相邻两片不共顶点（缝宽 0.5m 量级）是成面节点网的问题，不靠容差掩盖：
    ''' SegHit 里的参数是 0~1 归一化值，放大会按边长成比例外延（25m 长条 × 0.02 = 0.5m），
    ''' 正好把错位的边拉长去盖缝，短边却几乎不动，同一容差在不同边上差百倍。</summary>
    Private Const CF_SEAM_TOL As Double = 1.0E-6
    ''' <summary>三角面与铅垂面近乎平行（近乎竖直面）时的法向分量下限，用它判退化。</summary>
    Private Const CF_NZ_TOL As Double = 1.0E-9
    ''' <summary>法向与水平面夹角的判据（相对量）：|nz|/|n| 小于它即竖直面（末端垂直交地的坡面）。</summary>
    Private Const CF_VERT_NX As Double = 1.0E-6

    ''' <summary>
    ''' 一片三角面（四边形 3DFACE 按对角线拆成两片）：三点 + XY 包围盒 + 属性。
    ''' 包围盒在读数时算好，剖切求交前先用它粗筛。
    ''' </summary>
    Private Class FaceTri
        Public V0 As Point3d, V1 As Point3d, V2 As Point3d
        Public MinX As Double, MaxX As Double, MinY As Double, MaxY As Double
        Public IsBerm As Boolean, IsFill As Boolean
        Public Level As Integer, GNo As Integer

        Public Sub New(a As Point3d, b As Point3d, c As Point3d, berm As Boolean, fill As Boolean, lvl As Integer, gno As Integer)
            V0 = a : V1 = b : V2 = c
            MinX = Math.Min(a.X, Math.Min(b.X, c.X)) : MaxX = Math.Max(a.X, Math.Max(b.X, c.X))
            MinY = Math.Min(a.Y, Math.Min(b.Y, c.Y)) : MaxY = Math.Max(a.Y, Math.Max(b.Y, c.Y))
            IsBerm = berm : IsFill = fill : Level = lvl : GNo = gno
        End Sub
    End Class

    ''' <summary>剖线与一片设计面的交段：桩号区间 + 两端高程 + 属性。</summary>
    Private Class FaceSpan
        Public S0 As Double, S1 As Double
        Public Z0 As Double, Z1 As Double
        ''' <summary>竖直面（末端垂直交地的坡面）：桩号只有一个点，Z0/Z1 是这段竖线的高程上下界。</summary>
        Public IsVertical As Boolean
        Public IsBerm As Boolean, IsFill As Boolean
        Public Level As Integer, GNo As Integer
    End Class

    ' ===== 命令入口 =====

    <CommandMethod("BSSFC")>
    Public Sub CutProfileByFace()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "三维剖切（剖设计面：切 3D 面） hwsecf（固定比例 1:1000）")

        Dim terrain As TerrainModel = TinModelManager.Current
        If terrain Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未绑定数模，请先加载 TIN（tinbld / tinset）。")
            Return
        End If

        Dim faces As List(Of FaceTri)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            faces = ReadFaceTris(db, tr, btr)
            tr.Commit()
        End Using
        LogCutFace("命令启动；图上 3D 面 " & faces.Count & " 片")
        If faces.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有 3D 面（图层 " & CF_FACE_LAYER &
                            "），请先运行 ⑦ 生成边坡3d曲面（wf3dface），或改用 hwsec（剖设计线）。")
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

        PlotCutSectionFace(ed, db, verts, terrain, faces)
    End Sub

    ' ===== 读 3D 面 =====

    ''' <summary>读图层 CF_FACE_LAYER 上的全部 3DFACE；四边形按对角线拆成两片三角，三角面按顶点重合判定。</summary>
    Private Shared Function ReadFaceTris(db As Database, tr As Transaction, btr As BlockTableRecord) As List(Of FaceTri)
        Dim res As New List(Of FaceTri)()
        Dim lt As LayerTable = DirectCast(tr.GetObject(db.LayerTableId, OpenMode.ForRead), LayerTable)
        If Not lt.Has(CF_FACE_LAYER) Then Return res
        Dim layerId As ObjectId = lt(CF_FACE_LAYER)
        For Each id As ObjectId In btr
            Dim f As Face = TryCast(tr.GetObject(id, OpenMode.ForRead), Face)
            If f Is Nothing OrElse Not f.LayerId.Equals(layerId) Then Continue For
            Dim berm As Boolean, fill As Boolean
            Dim lvl As Integer, gno As Integer
            FacePropsOf(f, berm, fill, lvl, gno)
            Dim a As Point3d = f.GetVertexAt(0), b As Point3d = f.GetVertexAt(1)
            Dim c As Point3d = f.GetVertexAt(2), d As Point3d = f.GetVertexAt(3)
            res.Add(New FaceTri(a, b, c, berm, fill, lvl, gno))
            ' 第 4 点与第 3 点不重合才是四边形（3DFACE 的三角形把第 4 点写成与第 3 点相同）
            If d.DistanceTo(c) > CP_TOL Then res.Add(New FaceTri(a, c, d, berm, fill, lvl, gno))
        Next
        Return res
    End Function

    ''' <summary>
    ''' 面的属性：统一程序名下第一个字段是对象类型 3dface，其后 = 编号 / 边坡编号 / 级别 / 部位 / 挖填 /
    ''' 边坡类型 / 空间面积 / 投影面积 / 边坡名称；老图退回旧程序名，字段少一个对象类型。
    ''' 都没有时按三点几乎同高程回退判马道（与 wf3dfaceinfo 一致）。
    ''' </summary>
    Private Shared Sub FacePropsOf(f As Face, ByRef berm As Boolean, ByRef fill As Boolean,
                                   ByRef lvl As Integer, ByRef gno As Integer)
        berm = False : fill = False : lvl = 0 : gno = 0
        Dim offset As Integer = 0
        Dim vals As List(Of TypedValue) = FaceValsOf(f, offset)
        If vals IsNot Nothing AndAlso vals.Count >= 8 + offset Then
            gno = CInt(vals(offset + 1).Value) : lvl = CInt(vals(offset + 2).Value)
            berm = (CStr(vals(offset + 3).Value) = "马道")
            fill = (CStr(vals(offset + 4).Value) = "填方")
            Return
        End If
        Dim a As Point3d = f.GetVertexAt(0), b As Point3d = f.GetVertexAt(1), c As Point3d = f.GetVertexAt(2)
        berm = Math.Max(Math.Max(a.Z, b.Z), c.Z) - Math.Min(Math.Min(a.Z, b.Z), c.Z) <= CF_FLAT_TOL
    End Sub

    ' ===== 剖线与设计面求交 =====

    ''' <summary>
    ''' 一条剖面折线与全部设计面求交，返回按桩号排序的交段表。
    ''' 每段剖线先算包围盒，逐面判包围盒是否相交（粗筛），只有相交的面才做三角求交。
    ''' </summary>
    Private Shared Function CutFaceSpans(verts As List(Of Point3d), faces As List(Of FaceTri)) As List(Of FaceSpan)
        Dim res As New List(Of FaceSpan)()
        Dim cum As Double = 0.0
        For s As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(s), b As Point3d = verts(s + 1)
            Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len <= CP_TOL Then Continue For
            Dim loX As Double = Math.Min(a.X, b.X) - CP_BOX_TOL, hiX As Double = Math.Max(a.X, b.X) + CP_BOX_TOL
            Dim loY As Double = Math.Min(a.Y, b.Y) - CP_BOX_TOL, hiY As Double = Math.Max(a.Y, b.Y) + CP_BOX_TOL
            For Each t As FaceTri In faces
                If t.MaxX < loX OrElse t.MinX > hiX OrElse t.MaxY < loY OrElse t.MinY > hiY Then Continue For
                If IsVerticalTri(t) Then
                    ' 竖直面（末端垂直交地）：XY 投影退化成一条线，求不出「桩号区间 + 两端高程」，
                    ' 只能按剖面线与它的平面交点取一个桩号，高程取该处竖线的上下界
                    For Each uu As Double In ClipVerticalTri(t, a.X, a.Y, b.X, b.Y)
                        Dim px As Double = a.X + dx * uu, py As Double = a.Y + dy * uu
                        Dim zl As Double = 0.0, zh As Double = 0.0
                        If Not VerticalZRange(t, px, py, zl, zh) Then Continue For
                        If zh - zl <= CP_MERGE_TOL Then Continue For
                        res.Add(New FaceSpan With {.S0 = cum + uu * len, .S1 = cum + uu * len,
                                                   .Z0 = zl, .Z1 = zh, .IsVertical = True,
                                                   .IsBerm = False, .IsFill = t.IsFill,
                                                   .Level = t.Level, .GNo = t.GNo})
                    Next
                    Continue For
                End If
                Dim u0 As Double = 0.0, u1 As Double = 0.0
                If Not ClipTri(t, a.X, a.Y, b.X, b.Y, u0, u1) Then Continue For
                Dim z0 As Double = ZOnTri(t, a.X + dx * u0, a.Y + dy * u0)
                Dim z1 As Double = ZOnTri(t, a.X + dx * u1, a.Y + dy * u1)
                If Double.IsNaN(z0) OrElse Double.IsNaN(z1) Then Continue For
                res.Add(New FaceSpan With {.S0 = cum + u0 * len, .S1 = cum + u1 * len,
                                           .Z0 = z0, .Z1 = z1,
                                           .IsBerm = t.IsBerm, .IsFill = t.IsFill,
                                           .Level = t.Level, .GNo = t.GNo})
            Next
            cum += len
        Next
        res.Sort(Function(p, q) p.S0.CompareTo(q.S0))
        Return res
    End Function

    ''' <summary>三角面是否竖直（法向水平）：末端垂直交地的坡面就是这种面，按 nz 求高程取不到值。</summary>
    Private Shared Function IsVerticalTri(t As FaceTri) As Boolean
        Dim ux As Double = t.V1.X - t.V0.X, uy As Double = t.V1.Y - t.V0.Y, uz As Double = t.V1.Z - t.V0.Z
        Dim vx As Double = t.V2.X - t.V0.X, vy As Double = t.V2.Y - t.V0.Y, vz As Double = t.V2.Z - t.V0.Z
        Dim nx As Double = uy * vz - uz * vy
        Dim ny As Double = uz * vx - ux * vz
        Dim nz As Double = ux * vy - uy * vx
        Dim nl As Double = Math.Sqrt(nx * nx + ny * ny + nz * nz)
        If nl <= 1.0E-12 Then Return False                ' 全退化面，交给原逻辑跳过
        Return Math.Abs(nz) / nl <= CF_VERT_NX
    End Function

    ''' <summary>竖直面与剖线段的平面交点参数（0~1）：投影退化成一条线，一般只有一个交点，共线时给两端。</summary>
    Private Shared Function ClipVerticalTri(t As FaceTri, ax As Double, ay As Double,
                                            bx As Double, by As Double) As List(Of Double)
        Dim px As Double() = {t.V0.X, t.V1.X, t.V2.X}
        Dim py As Double() = {t.V0.Y, t.V1.Y, t.V2.Y}
        Dim hits As New List(Of Double)()
        For k As Integer = 0 To 2
            Dim j As Integer = If(k = 2, 0, k + 1)
            Dim u As Double = 0.0
            If SegHit(ax, ay, bx, by, px(k), py(k), px(j), py(j), u) Then hits.Add(u)
        Next
        If PointInTri(ax, ay, t) Then hits.Add(0.0)
        If PointInTri(bx, by, t) Then hits.Add(1.0)
        Dim res As New List(Of Double)()
        If hits.Count = 0 Then Return res
        Dim lo As Double = hits(0), hi As Double = hits(0)
        For Each h As Double In hits
            lo = Math.Min(lo, h) : hi = Math.Max(hi, h)
        Next
        lo = Math.Max(0.0, lo) : hi = Math.Min(1.0, hi)
        If hi < lo Then Return res
        res.Add(lo)
        If hi - lo > CP_MERGE_TOL Then res.Add(hi)
        Return res
    End Function

    ''' <summary>
    ''' 竖直面在 (x,y) 处的竖线高程上下界：三角 XY 投影退化成线，找投影重合的那对顶点当竖直边，
    ''' 另一端按桩号比例插值，两端高程即这条竖线的上下界（垂直交地段的坡面就是这根线）。
    ''' </summary>
    Private Shared Function VerticalZRange(t As FaceTri, x As Double, y As Double,
                                           ByRef zLow As Double, ByRef zHigh As Double) As Boolean
        Dim v As Point3d() = {t.V0, t.V1, t.V2}
        For i As Integer = 0 To 2
            Dim j As Integer = If(i = 2, 0, i + 1), k As Integer = If(j = 2, 0, j + 1)
            Dim dx As Double = v(i).X - v(j).X, dy As Double = v(i).Y - v(j).Y
            If Math.Sqrt(dx * dx + dy * dy) > CF_SEAM_TOL Then Continue For
            Dim ex As Double = v(k).X - v(i).X, ey As Double = v(k).Y - v(i).Y
            Dim len2 As Double = ex * ex + ey * ey
            Dim eta As Double = If(len2 <= CF_SEAM_TOL, 0.0, ((x - v(i).X) * ex + (y - v(i).Y) * ey) / len2)
            eta = Math.Max(0.0, Math.Min(1.0, eta))
            Dim za As Double = v(i).Z + (v(k).Z - v(i).Z) * eta
            Dim zb As Double = v(j).Z + (v(k).Z - v(j).Z) * eta
            zLow = Math.Min(za, zb) : zHigh = Math.Max(za, zb)
            Return True
        Next
        Return False
    End Function

    ''' <summary>
    ''' 线段 AB 与三角面在 XY 平面上的交段（参数 0~1）：三条边各求一次交，端点在面内也算。
    ''' 三角是凸的，交集必然是单区间，取最小与最大参数即得「进入-离开」。
    ''' </summary>
    Private Shared Function ClipTri(t As FaceTri, ax As Double, ay As Double, bx As Double, by As Double,
                                    ByRef u0 As Double, ByRef u1 As Double) As Boolean
        Dim px As Double() = {t.V0.X, t.V1.X, t.V2.X}
        Dim py As Double() = {t.V0.Y, t.V1.Y, t.V2.Y}
        Dim hits As New List(Of Double)()
        For k As Integer = 0 To 2
            Dim j As Integer = If(k = 2, 0, k + 1)
            Dim u As Double = 0.0
            If SegHit(ax, ay, bx, by, px(k), py(k), px(j), py(j), u) Then hits.Add(u)
        Next
        If PointInTri(ax, ay, t) Then hits.Add(0.0)
        If PointInTri(bx, by, t) Then hits.Add(1.0)
        If hits.Count < 2 Then Return False
        Dim lo As Double = hits(0), hi As Double = hits(0)
        For Each h As Double In hits
            lo = Math.Min(lo, h) : hi = Math.Max(hi, h)
        Next
        u0 = Math.Max(0.0, lo) : u1 = Math.Min(1.0, hi)
        Return u1 - u0 > CP_TOL
    End Function

    ''' <summary>线段 AB 与线段 CD 的平面交点，返回 AB 上的参数（都在段内才算相交）。</summary>
    Private Shared Function SegHit(ax As Double, ay As Double, bx As Double, by As Double,
                                   cx As Double, cy As Double, dx As Double, dy As Double, ByRef u As Double) As Boolean
        Dim vx As Double = bx - ax, vy As Double = by - ay
        Dim ex As Double = dx - cx, ey As Double = dy - cy
        Dim wx As Double = cx - ax, wy As Double = cy - ay
        Dim den As Double = vx * ey - vy * ex
        If Math.Abs(den) < 1.0E-12 Then Return False
        Dim t As Double = (wx * ey - wy * ex) / den
        Dim k As Double = (wx * vy - wy * vx) / den
        If t < -CF_SEAM_TOL OrElse t > 1.0 + CF_SEAM_TOL OrElse k < -CF_SEAM_TOL OrElse k > 1.0 + CF_SEAM_TOL Then Return False
        u = Math.Max(0.0, Math.Min(1.0, t))
        Return True
    End Function

    ''' <summary>点是否在三角的 XY 投影内（同向叉积法，允许在边上或缝宽容差内）。</summary>
    Private Shared Function PointInTri(x As Double, y As Double, t As FaceTri) As Boolean
        Dim d0 As Double = Cross2(x, y, t.V0, t.V1)
        Dim d1 As Double = Cross2(x, y, t.V1, t.V2)
        Dim d2 As Double = Cross2(x, y, t.V2, t.V0)
        Dim pos As Boolean = d0 > CF_SEAM_TOL OrElse d1 > CF_SEAM_TOL OrElse d2 > CF_SEAM_TOL
        Dim neg As Boolean = d0 < -CF_SEAM_TOL OrElse d1 < -CF_SEAM_TOL OrElse d2 < -CF_SEAM_TOL
        Return Not (pos AndAlso neg)
    End Function

    Private Shared Function Cross2(x As Double, y As Double, a As Point3d, b As Point3d) As Double
        Return (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X)
    End Function

    ''' <summary>三角面在 (x,y) 处的高程：由面法向解平面方程。近乎竖直（nz≈0）返回 NaN。</summary>
    Private Shared Function ZOnTri(t As FaceTri, x As Double, y As Double) As Double
        Dim ux As Double = t.V1.X - t.V0.X, uy As Double = t.V1.Y - t.V0.Y, uz As Double = t.V1.Z - t.V0.Z
        Dim vx As Double = t.V2.X - t.V0.X, vy As Double = t.V2.Y - t.V0.Y, vz As Double = t.V2.Z - t.V0.Z
        Dim nx As Double = uy * vz - uz * vy
        Dim ny As Double = uz * vx - ux * vz
        Dim nz As Double = ux * vy - uy * vx
        If Math.Abs(nz) < CF_NZ_TOL Then Return Double.NaN
        Return t.V0.Z - (nx * (x - t.V0.X) + ny * (y - t.V0.Y)) / nz
    End Function

    ' ===== 交段转剖面点 =====

    ''' <summary>
    ''' 交段表归一成互不重叠的区间（后段被前段盖住的部分截掉），转成设计点列与段间空档表。
    ''' 设计点带类型（坡面 / 马道），只用于日志与面积统计，出图统一洋红；段间空档交给 BuildProfile 断开，不画假连线。
    ''' </summary>
    Private Shared Sub BuildFaceProfile(spans As List(Of FaceSpan),
                                        design As List(Of SectionPlotter.ProfilePoint), gaps As List(Of Double()))
        Dim first As Boolean = True
        Dim prevEnd As Double = 0.0
        Dim prevZ As Double = Double.NaN
        For Each sp As FaceSpan In spans
            ' 竖直面：桩号只有一个点、上下两个高程，按「先接前一点」的顺序落成一段竖线
            If sp.IsVertical Then
                Dim za As Double = sp.Z0, zb As Double = sp.Z1
                If Not Double.IsNaN(prevZ) AndAlso Math.Abs(zb - prevZ) < Math.Abs(za - prevZ) Then
                    za = sp.Z1 : zb = sp.Z0
                End If
                Dim kindV As String = If(sp.IsBerm, "马道", "坡面")
                design.Add(New SectionPlotter.ProfilePoint(CDec(sp.S0), CDec(za), kindV))
                design.Add(New SectionPlotter.ProfilePoint(CDec(sp.S0), CDec(zb), kindV))
                prevZ = zb
                prevEnd = sp.S1 : first = False
                Continue For
            End If
            Dim s0 As Double = If(first, sp.S0, Math.Max(sp.S0, prevEnd))
            If sp.S1 - s0 <= CP_MERGE_TOL Then Continue For
            If Not first AndAlso s0 > prevEnd + CP_MERGE_TOL Then gaps.Add(New Double() {prevEnd, s0})
            Dim kind As String = If(sp.IsBerm, "马道", "坡面")
            design.Add(New SectionPlotter.ProfilePoint(CDec(s0), CDec(ZAtSpan(sp, s0)), kind))
            design.Add(New SectionPlotter.ProfilePoint(CDec(sp.S1), CDec(ZAtSpan(sp, sp.S1)), kind))
            prevZ = CDbl(design(design.Count - 1).Elev)
            prevEnd = sp.S1 : first = False
        Next
    End Sub

    ''' <summary>交段内桩号处的高程（段内是直坡，线性内插）。</summary>
    Private Shared Function ZAtSpan(sp As FaceSpan, s As Double) As Double
        Dim w As Double = sp.S1 - sp.S0
        If w <= CP_TOL Then Return sp.Z0
        Return sp.Z0 + (sp.Z1 - sp.Z0) * (s - sp.S0) / w
    End Function

    ''' <summary>自测日志：仅在环境变量 HW_PROFILE_LOG 指向文件时写，正式使用不落盘。</summary>
    Private Shared Sub LogCutFace(msg As String)
        Dim p As String = Environment.GetEnvironmentVariable("HW_PROFILE_LOG")
        If String.IsNullOrEmpty(p) Then Return
        Try
            IO.File.AppendAllText(p, msg & vbCrLf)
        Catch
        End Try
    End Sub

    ' ===== 出图 =====

    ''' <summary>
    ''' 一条剖切线出剖面图（剖设计面）：切 3D 面得设计线、查数模得地面线、算挖填面积、点取图位后出图。
    ''' 桩号表、断开判定、面积、绘图全部复用 BuildProfile / SectionPlotter，与 hwsec 口径一致。
    ''' </summary>
    Private Function PlotCutSectionFace(ed As Editor, db As Database, verts As List(Of Point3d),
                                        terrain As TerrainModel, faces As List(Of FaceTri),
                                        Optional topNote As String = "") As Boolean
        Dim spans As List(Of FaceSpan) = CutFaceSpans(verts, faces)
        Dim design As New List(Of SectionPlotter.ProfilePoint)()
        Dim gaps As New List(Of Double())()
        BuildFaceProfile(spans, design, gaps)
        LogCutFace("读面 " & faces.Count & " 片；交段 " & spans.Count & " 条；设计点 " & design.Count & " 个；空档 " & gaps.Count & " 处")
        If design.Count >= 2 Then
            Dim slopeLen As Double = 0.0, bermLen As Double = 0.0
            Dim zLo As Double = Double.MaxValue, zHi As Double = Double.MinValue
            For i As Integer = 0 To design.Count - 2
                Dim w As Double = CDbl(design(i + 1).Station) - CDbl(design(i).Station)
                If w <= 0.0 Then Continue For            ' 竖直段零宽，不计入坡面/马道覆盖长度
                If design(i).Kind = "马道" Then bermLen += w Else slopeLen += w
            Next
            For Each q As SectionPlotter.ProfilePoint In design
                zLo = Math.Min(zLo, CDbl(q.Elev)) : zHi = Math.Max(zHi, CDbl(q.Elev))
            Next
            LogCutFace("设计面覆盖：坡面 " & slopeLen.ToString("0.00") & " m、马道 " & bermLen.ToString("0.00") &
                       " m；桩号 " & CDbl(design(0).Station).ToString("0.00") & "~" &
                       CDbl(design(design.Count - 1).Station).ToString("0.00") &
                       "；高程 " & zLo.ToString("0.000") & "~" & zHi.ToString("0.000"))
        End If

        Dim curves As New List(Of SectionPlotter.ProfileCurve)()
        Dim areaCut As Double = 0.0, areaFill As Double = 0.0, totalLen As Double = 0.0
        Dim minElev As Double = Double.MaxValue
        If Not BuildProfile(verts, terrain, design, curves, areaCut, areaFill, totalLen, minElev, gaps) Then
            LogCutFace("BuildProfile 失败：没有地点")
            ed.WriteMessage(vbLf & prefix_name & "剖切线与数模没有交集，未出图。")
            Return False
        End If
        LogCutFace("剖面曲线 " & curves.Count & " 条；长 " & totalLen.ToString("0.00") & " m；挖 " &
                   areaCut.ToString("0.00") & "、填 " & areaFill.ToString("0.00"))

        Dim ox As Double, oy As Double
        If Not PromptHelper.GetLowerLeft(ed, "请点取剖面图左下角位置（回车默认原坐标）: ", 0, minElev, ox, oy) Then Return False
        LogCutFace("图位 " & ox.ToString("0.00") & "," & oy.ToString("0.00"))
        Dim marks As List(Of SectionPlotter.SectionMarker) = Module_SectionMarker.PlanObjMarks(db, verts)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, 0.1, 1000.0, 1000.0, topNote, marks)
            tr.Commit()
        End Using

        Dim nBerm As Integer = 0
        For Each sp As FaceSpan In spans
            If sp.IsBerm Then nBerm += 1
        Next
        ed.WriteMessage(vbLf & prefix_name & "剖切长度 " & FmtNum(totalLen) & " m；挖方面积 " & FmtNum(areaCut) &
                        " m²，填方面积 " & FmtNum(areaFill) & " m²（设计面按 3D 面平面求交、地面线沿数模边求交，均无采样步长误差）")
        If spans.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "剖切线上没有压到 3D 面（图层 " & CF_FACE_LAYER & "），仅剖出地面线。")
        Else
            ed.WriteMessage(vbLf & prefix_name & "切到 3D 面 " & faces.Count & " 片中 " & spans.Count & " 段（坡面 " &
                            (spans.Count - nBerm) & " 段、马道 " & nBerm & " 段），段间空档 " & gaps.Count & " 处不连线。")
            ' 空档就是剖切线上没有 3D 面覆盖的区间（两片区之间本来就是空的），打出桩号便于对照图面
            For i As Integer = 0 To Math.Min(gaps.Count, 5) - 1
                ed.WriteMessage(vbLf & "    空档 " & FmtNum(gaps(i)(1) - gaps(i)(0)) & " m（桩号 " &
                                FmtNum(gaps(i)(0)) & " ~ " & FmtNum(gaps(i)(1)) & "，该段没有 3D 面）")
            Next
        End If
        ed.WriteMessage(vbLf & "✅ " & prefix_name & "剖面图已绘制（地面线 " & CP_LINE_GROUND &
                        "，设计面 " & CP_LINE_DESIGN & " 洋红；比例 1:1000）")
        Return True
    End Function

End Class
