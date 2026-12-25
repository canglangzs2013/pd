Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 试验命令 TOEFACE：只用断面节点链铺 3DFACE 曲面，不出轮廓线、不出射线、不出马道/边坡特征线。
'''   每条断面射线自带一条横向点串（断面链）：设计点 → 各级边坡点/马道点 → 坡口点，
'''   这串点就是「设计纵线 / 边坡线 / 马道线 / 坡口线」在同一桩号上的交点。
'''   相邻两条射线按各自沿射线的偏距 o 归并配对，前进快的一侧出三角面；
'''   凸角扇形/锥角射线的桩号相同、按 RayNo 顺序排，绕角展开后同样两两配对。
''' 与 TOEOFF 共用同一套射线准备与断面计算，不改动任何既有代码。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>3DFACE 曲面图层（圆角/斜角分开，便于叠看）。</summary>
    Private Const TOE_FACE_LAYER As String = "HW_试验_坡口面"

    ''' <summary>图上取设计纵线 → 凸角方式 → 断面 → 相邻断面配对铺 3DFACE。</summary>
    Public Sub DrawToeFaces()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "坡口面 3DFACE（试验）TOEFACE")

        Dim ctx As New TrimContext()
        If Not PrepareTrim(doc, ed, ctx) Then Return

        _toeMiter = PromptHelper.GetBinaryChoice(ed, "凸角处理方式", "斜角（锥角截断）", "圆角（扇形密射）")
        _par.ConvexMiter = _toeMiter

        Dim secs As List(Of SlopeSection) = PlanSectionsTrial(_model, ctx.Verts, ctx.NodeZ, False)
        If secs Is Nothing OrElse secs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "断面链为空，未生成曲面。")
            Return
        End If

        Dim faceCnt As Integer, skipCnt As Integer
        DrawFaceStrips(doc.Database, secs, faceCnt, skipCnt)
        ed.WriteMessage(vbLf & prefix_name & "坡口面完成（凸角" & If(_toeMiter, "斜角", "圆角") & "）：" &
                        secs.Count & " 个断面、" & faceCnt & " 个 3DFACE" &
                        If(skipCnt > 0, "（退化面跳过 " & skipCnt & " 个）", "") & "，图层 " & FaceLayer())
    End Sub

    ''' <summary>本命令落图图层名。</summary>
    Private Function FaceLayer() As String
        Return TOE_FACE_LAYER & If(_toeMiter, "_斜角", "_圆角")
    End Function

    ''' <summary>
    ''' 相邻断面两两配对铺面：同一边坡段内、按断面链顺序取前后两条，
    ''' 清掉本图层旧面后重绘（重复执行不叠面）。返回面数与退化面数。
    ''' </summary>
    Private Sub DrawFaceStrips(db As Database, secs As List(Of SlopeSection),
                               ByRef faceCnt As Integer, ByRef skipCnt As Integer)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, FaceLayer(), CUT_ACI)
            ClearToeLayer(tr, btr, lid)
            For k As Integer = 0 To secs.Count - 2
                If secs(k).GroupId <> secs(k + 1).GroupId Then Continue For
                Dim aci As Integer = If(secs(k).IsCut, CUT_ACI, FILL_ACI)
                BridgeRungs(tr, btr, lid, aci, secs(k), secs(k + 1), faceCnt, skipCnt)
            Next
            tr.Commit()
        End Using
    End Sub

    ''' <summary>
    ''' 两条断面链之间铺面：按沿射线的偏距 o 归并前进，一侧先到下一节点就出一个三角面，
    ''' 两侧同时到（同级边坡/马道同偏距）时出四边面；一侧已到坡口点则另一边扇形收口。
    ''' </summary>
    Private Sub BridgeRungs(tr As Transaction, btr As BlockTableRecord, lid As ObjectId, aci As Integer,
                            a As SlopeSection, b As SlopeSection,
                            ByRef faceCnt As Integer, ByRef skipCnt As Integer)
        Dim f As Integer = faceCnt, k As Integer = skipCnt
        WalkRungs(a, b, Sub(p0, p1, p2, p3) AddFace(tr, btr, lid, aci, p0, p1, p2, p3, f, k))
        faceCnt = f : skipCnt = k
    End Sub

    ''' <summary>
    ''' 断面链归并步进（铺面算法的公共内核，落 3DFACE 与建求交网格共用）：
    ''' 每次吐出四个角点，p2 与 p3 重合即为三角面。tailRise>0 时断面链末端沿末段方向再抬该竖向高度，
    ''' 保证坡面穿过地面、求交线落在网格内部而不是边界上。
    ''' </summary>
    Private Sub WalkRungs(a As SlopeSection, b As SlopeSection,
                          emit As Action(Of Point3d, Point3d, Point3d, Point3d),
                          Optional tailRise As Double = 0.0)
        Dim pa As List(Of Point3d) = RungPts(a, tailRise), pb As List(Of Point3d) = RungPts(b, tailRise)
        If pa.Count < 2 OrElse pb.Count < 2 Then Return
        Dim oa As List(Of Double) = RungOffsets(a, pa), ob As List(Of Double) = RungOffsets(b, pb)
        Dim i As Integer = 0, j As Integer = 0
        Do
            If i = pa.Count - 1 AndAlso j = pb.Count - 1 Then Exit Do
            Dim ia As Integer = Math.Min(i + 1, pa.Count - 1)
            Dim jb As Integer = Math.Min(j + 1, pb.Count - 1)
            If i = pa.Count - 1 OrElse (j < pb.Count - 1 AndAlso ob(jb) + 1.0E-9 < oa(ia)) Then
                emit(pa(i), pb(jb), pb(j), pb(j))
                j += 1
            ElseIf j = pb.Count - 1 OrElse oa(ia) + 1.0E-9 < ob(jb) Then
                emit(pa(i), pa(ia), pb(j), pb(j))
                i += 1
            Else
                ' 两侧同时到下一节点：四边面（坡面同级、马道同宽时）
                emit(pa(i), pa(ia), pb(jb), pb(j))
                i += 1 : j += 1
            End If
        Loop
    End Sub

    ''' <summary>断面链三维点表（跳过坐标非有限值的节点，避免出现破面）；tailRise>0 时末端再外延一段。</summary>
    Private Function RungPts(s As SlopeSection, Optional tailRise As Double = 0.0) As List(Of Point3d)
        Dim res As New List(Of Point3d)(s.Nodes.Count)
        For Each n As SecNode In s.Nodes
            If Double.IsNaN(n.X) OrElse Double.IsNaN(n.Y) OrElse Double.IsNaN(n.Z) Then Continue For
            res.Add(New Point3d(n.X, n.Y, n.Z))
        Next
        If tailRise > 0.0 Then AddTailPt(res, tailRise)
        Return res
    End Function

    ''' <summary>
    ''' 末级外延：沿断面链最后一段方向前探，直到跨过地面（有数模时）或竖向落差达到 tailRise，最多探 20 m。
    ''' 目的：坡面确实穿过地面，坡口线求交时交线落在网格内部；断面链本就停在地面上时按 1 m 越过即可，
    ''' 末级停在地面一侧（棱线断面忽略坡口点、级数用尽被 cap 截断）时则一直探到越过地面为止。
    ''' </summary>
    Private Sub AddTailPt(pts As List(Of Point3d), tailRise As Double)
        If pts.Count < 2 Then Return
        Dim a As Point3d = pts(pts.Count - 2), b As Point3d = pts(pts.Count - 1)
        Dim vx As Double = b.X - a.X, vy As Double = b.Y - a.Y, vz As Double = b.Z - a.Z
        Dim len As Double = Math.Sqrt(vx * vx + vy * vy + vz * vz)
        If len <= 1.0E-9 Then Return
        vx /= len : vy /= len : vz /= len
        Dim f0 As Double = GroundGap(b, 0.0, 0.0, 0.0)
        Dim t As Double = 0.0
        While t < 20.0
            t += 1.0
            Dim f As Double = GroundGap(b, vx * t, vy * t, vz * t)
            If Not Double.IsNaN(f0) AndAlso Not Double.IsNaN(f) AndAlso (f > 0.0) <> (f0 > 0.0) Then
                pts.Add(New Point3d(b.X + vx * t, b.Y + vy * t, b.Z + vz * t))
                Return
            End If
            If Math.Abs(vz * t) >= tailRise Then Exit While
        End While
        Dim k As Double = If(Math.Abs(vz) > 1.0E-6, tailRise / Math.Abs(vz), tailRise)
        pts.Add(New Point3d(b.X + vx * k, b.Y + vy * k, b.Z + vz * k))
    End Sub

    ''' <summary>点的高程与地面高程之差（无地形/界外返回 NaN）；dx/dy/dz 为相对 base 的偏移量。</summary>
    Private Function GroundGap(base As Point3d, dx As Double, dy As Double, dz As Double) As Double
        If _model Is Nothing Then Return Double.NaN
        Dim g As Double? = _model.ElevateAtD(base.X + dx, base.Y + dy)
        If Not g.HasValue Then Return Double.NaN
        Return base.Z + dz - g.Value
    End Function

    ''' <summary>各节点沿射线方向的偏距 o（用于两条断面链归并配对）。</summary>
    Private Shared Function RungOffsets(s As SlopeSection, pts As List(Of Point3d)) As List(Of Double)
        Dim res As New List(Of Double)(pts.Count)
        For Each p As Point3d In pts
            res.Add((p.X - s.X) * s.DirX + (p.Y - s.Y) * s.DirY)
        Next
        Return res
    End Function

    ''' <summary>落一个 3DFACE；三角面把 p3 传成 p2。相邻点重合或面积近零的退化面跳过。</summary>
    Private Shared Sub AddFace(tr As Transaction, btr As BlockTableRecord, lid As ObjectId, aci As Integer,
                               p0 As Point3d, p1 As Point3d, p2 As Point3d, p3 As Point3d,
                               ByRef faceCnt As Integer, ByRef skipCnt As Integer)
        If p0.DistanceTo(p1) <= 0.005 OrElse p1.DistanceTo(p2) <= 0.005 OrElse p0.DistanceTo(p2) <= 0.005 Then
            skipCnt += 1
            Return
        End If
        Dim area As Double = TriArea(p0, p1, p2)
        Dim tri As Boolean = p2.DistanceTo(p3) <= 0.005
        If Not tri Then
            If p0.DistanceTo(p3) <= 0.005 Then skipCnt += 1 : Return
            area += TriArea(p0, p2, p3)
        End If
        If area <= 1.0E-4 Then skipCnt += 1 : Return
        Dim f As New Face(p0, p1, p2, If(tri, p2, p3), True, True, True, True)
        f.LayerId = lid : f.ColorIndex = aci
        btr.AppendEntity(f)
        tr.AddNewlyCreatedDBObject(f, True)
        faceCnt += 1
    End Sub

End Class
