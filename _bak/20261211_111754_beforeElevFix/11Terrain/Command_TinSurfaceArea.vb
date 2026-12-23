Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：hwtsa  地形斜坡表面积。
''' 选择一条首尾相连的多段线，在当前数模上计算其范围内地形的表面积。
''' 做法：多段线（可非凸）耳切法剖成凸三角形；逐个地形三角形与范围求交（凸多边形裁剪），
'''       交块位于该地形三角形所在平面内，表面积 = 平面面积 × √(1 + i² + j²)（i、j 为该平面高程对 x、y 的导数）。
'''       数模未覆盖的范围不计入表面积，其平面面积单独报出。
''' 不支持自相交多段线与带孔洞的范围。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const TSA_TOL As Double = 1.0E-9

    <CommandMethod("hwtsa")>
    Public Sub TerrainSurfaceArea()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "地形斜坡表面积 hwtsa")

        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "选择首尾相连的多段线: ")
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline3d), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return

        ' 1) 读多段线平面顶点；须闭合（多段线闭合标志，或末点与首点重合）
        Dim pts As New List(Of Point2d)()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = CType(tr.GetObject(res.ObjectId, OpenMode.ForRead), Entity)
            Dim lw As Polyline = TryCast(ent, Polyline)
            If lw IsNot Nothing Then
                For i As Integer = 0 To lw.NumberOfVertices - 1
                    Dim p As Point3d = lw.GetPoint3dAt(i) : pts.Add(New Point2d(p.X, p.Y))
                Next
                If Not lw.Closed AndAlso Not CheckClosed(pts, ed) Then Return
            Else
                Dim p3 As Polyline3d = CType(ent, Polyline3d)
                For Each vid As ObjectId In p3
                    Dim p As Point3d = CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position
                    pts.Add(New Point2d(p.X, p.Y))
                Next
                If Not p3.Closed AndAlso Not CheckClosed(pts, ed) Then Return
            End If
            If pts.Count < 3 Then
                ed.WriteMessage(vbLf & prefix_name & "多段线未首尾相连或顶点不足 3 个，已退出。")
                Return
            End If
            tr.Commit()
        End Using

        ' 2) 数模
        Dim m As TerrainModel = TinModelManager.Resolve(db, ed)
        If m Is Nothing Then Return

        ' 3) 统一成逆时针，耳切成凸三角形
        If PolygonArea(pts) < 0 Then pts.Reverse()
        Dim scope As List(Of Point2d()) = Triangulate(pts)

        ' 4) 逐地形三角形与范围求交
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
        For Each t As Point2d() In scope
            For Each p As Point2d In t
                minX = Math.Min(minX, p.X) : minY = Math.Min(minY, p.Y)
                maxX = Math.Max(maxX, p.X) : maxY = Math.Max(maxY, p.Y)
            Next
        Next
        Dim surface As Double = 0.0, covered As Double = 0.0
        Dim zMin As Double = Double.MaxValue, zMax As Double = Double.MinValue
        Dim tri As New List(Of Point2d)(3)
        For Each tt As TerrainTriangle In m.Triangles
            Dim a As TerrainPoint = m.Points(tt.I), b As TerrainPoint = m.Points(tt.J), c As TerrainPoint = m.Points(tt.K)
            ' 包围盒粗筛
            If Math.Max(a.X, Math.Max(b.X, c.X)) < minX OrElse Math.Min(a.X, Math.Min(b.X, c.X)) > maxX OrElse
               Math.Max(a.Y, Math.Max(b.Y, c.Y)) < minY OrElse Math.Min(a.Y, Math.Min(b.Y, c.Y)) > maxY Then Continue For
            ' 地形三角形平面的高程导数 i=∂z/∂x、j=∂z/∂y；表面积系数 = √(1+i²+j²)
            Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, vx As Double = c.X - a.X, vy As Double = c.Y - a.Y
            Dim det As Double = ux * vy - uy * vx
            If Math.Abs(det) < TSA_TOL Then Continue For
            Dim dz1 As Double = b.Z - a.Z, dz2 As Double = c.Z - a.Z
            Dim iGrad As Double = (dz1 * vy - dz2 * uy) / det, jGrad As Double = (dz2 * ux - dz1 * vx) / det
            Dim factor As Double = Math.Sqrt(1.0 + iGrad * iGrad + jGrad * jGrad)
            tri.Clear() : tri.Add(New Point2d(a.X, a.Y)) : tri.Add(New Point2d(b.X, b.Y)) : tri.Add(New Point2d(c.X, c.Y))
            For Each s As Point2d() In scope
                Dim piece As List(Of Point2d) = ClipConvex(tri, s)
                If piece.Count < 3 Then Continue For
                Dim plan As Double = Math.Abs(PolygonArea(piece))
                covered += plan : surface += plan * factor
                ' 地形最高、最低点必在交块顶点上（数模节点或范围边界与三角形的交点），按三角形平面求高程
                For Each p As Point2d In piece
                    Dim z As Double = a.Z + iGrad * (p.X - a.X) + jGrad * (p.Y - a.Y)
                    zMin = Math.Min(zMin, z) : zMax = Math.Max(zMax, z)
                Next
            Next
        Next

        ' 5) 结果
        Dim total As Double = Math.Abs(PolygonArea(pts))
        ed.WriteMessage(vbLf & prefix_name & "范围平面面积：" & total.ToString("N2", CultureInfo.InvariantCulture) & " m²")
        ed.WriteMessage(vbLf & prefix_name & "地形斜坡表面积：" & surface.ToString("N2", CultureInfo.InvariantCulture) & " m²")
        If covered > 0.0 Then
            ed.WriteMessage(vbLf & prefix_name & "地形最高高程：" & zMax.ToString("0.000", CultureInfo.InvariantCulture) & " m，最低高程：" &
                            zMin.ToString("0.000", CultureInfo.InvariantCulture) & " m")
            ed.WriteMessage(vbLf & prefix_name & "地形高差：" & (zMax - zMin).ToString("0.000", CultureInfo.InvariantCulture) & " m")
        End If
        If total - covered > 0.01 Then
            ed.WriteMessage(vbLf & prefix_name & "其中数模未覆盖 " & (total - covered).ToString("N2", CultureInfo.InvariantCulture) &
                            " m²（未计入表面积）。")
        End If
        If surface > 0.0 Then
            ed.WriteMessage(vbLf & prefix_name & "平均坡度系数（表面积 / 平面面积）：" &
                            (surface / Math.Max(covered, TSA_TOL)).ToString("0.####", CultureInfo.InvariantCulture))
        End If
    End Sub

    ''' <summary>多段线未置闭合标志时：末点与首点重合才视为首尾相连（是则去掉重复的末点并返回 True）。</summary>
    Private Shared Function CheckClosed(pts As List(Of Point2d), ed As Editor) As Boolean
        If pts.Count >= 2 Then
            Dim f As Point2d = pts(0), l As Point2d = pts(pts.Count - 1)
            If Math.Abs(f.X - l.X) <= 1.0E-6 AndAlso Math.Abs(f.Y - l.Y) <= 1.0E-6 Then
                pts.RemoveAt(pts.Count - 1) : Return True
            End If
        End If
        ed.WriteMessage(vbLf & prefix_name & "该多段线未首尾相连，已退出。")
        Return False
    End Function

    ''' <summary>多边形有向面积（逆时针为正）。</summary>
    Private Shared Function PolygonArea(pts As List(Of Point2d)) As Double
        Dim a As Double = 0.0
        For i As Integer = 0 To pts.Count - 1
            Dim p As Point2d = pts(i), q As Point2d = pts((i + 1) Mod pts.Count)
            a += p.X * q.Y - q.X * p.Y
        Next
        Return a / 2.0
    End Function

    ''' <summary>简单多边形（逆时针、无自交）耳切法三角剖分。</summary>
    Private Shared Function Triangulate(poly As List(Of Point2d)) As List(Of Point2d())
        Dim tris As New List(Of Point2d())()
        Dim idx As New List(Of Integer)()
        For i As Integer = 0 To poly.Count - 1 : idx.Add(i) : Next
        ' 逐个剪掉“耳”：凸顶点，且多边形其余顶点均不在其三角形内
        While idx.Count > 3
            Dim n As Integer = idx.Count, ear As Integer = -1
            For k As Integer = 0 To n - 1
                Dim ia As Integer = idx((k + n - 1) Mod n), ib As Integer = idx(k), ic As Integer = idx((k + 1) Mod n)
                If Not IsConvex(poly(ia), poly(ib), poly(ic)) Then Continue For
                Dim inside As Boolean = False
                For j As Integer = 0 To n - 1
                    Dim ip As Integer = idx(j)
                    If ip = ia OrElse ip = ib OrElse ip = ic Then Continue For
                    If IsInsideTri(poly(ia), poly(ib), poly(ic), poly(ip)) Then inside = True : Exit For
                Next
                If Not inside Then ear = k : Exit For
            Next
            If ear < 0 Then ear = 0    ' 退化（如自相交）时强行剪一个，保证能结束
            Dim ia2 As Integer = idx((ear + n - 1) Mod n), ib2 As Integer = idx(ear), ic2 As Integer = idx((ear + 1) Mod n)
            tris.Add(New Point2d() {poly(ia2), poly(ib2), poly(ic2)})
            idx.RemoveAt(ear)
        End While
        tris.Add(New Point2d() {poly(idx(0)), poly(idx(1)), poly(idx(2))})
        Return tris
    End Function

    Private Shared Function Cross(a As Point2d, b As Point2d, c As Point2d) As Double
        Return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)
    End Function

    Private Shared Function IsConvex(a As Point2d, b As Point2d, c As Point2d) As Boolean
        Return Cross(a, b, c) > TSA_TOL
    End Function

    ''' <summary>点严格位于三角形内部（在边上不算）。</summary>
    Private Shared Function IsInsideTri(a As Point2d, b As Point2d, c As Point2d, p As Point2d) As Boolean
        Return Cross(a, b, p) > TSA_TOL AndAlso Cross(b, c, p) > TSA_TOL AndAlso Cross(c, a, p) > TSA_TOL
    End Function

    ''' <summary>凸多边形求交（Sutherland–Hodgman），两者均按逆时针传入；返回逆时针交块。</summary>
    Private Shared Function ClipConvex(subject As List(Of Point2d), clip As Point2d()) As List(Of Point2d)
        Dim cur As New List(Of Point2d)(subject)
        For i As Integer = 0 To clip.Length - 1
            If cur.Count = 0 Then Exit For
            Dim a As Point2d = clip(i), b As Point2d = clip((i + 1) Mod clip.Length)
            Dim nx As Double = b.X - a.X, ny As Double = b.Y - a.Y
            Dim nxt As New List(Of Point2d)()
            For j As Integer = 0 To cur.Count - 1
                Dim p As Point2d = cur(j), q As Point2d = cur((j + 1) Mod cur.Count)
                Dim dp As Double = nx * (p.Y - a.Y) - ny * (p.X - a.X)
                Dim dq As Double = nx * (q.Y - a.Y) - ny * (q.X - a.X)
                If dp >= 0.0 Then nxt.Add(p)
                If (dp > 0.0 AndAlso dq < 0.0) OrElse (dp < 0.0 AndAlso dq > 0.0) Then
                    Dim t As Double = dp / (dp - dq)
                    nxt.Add(New Point2d(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t))
                End If
            Next
            cur = nxt
        Next
        ' 去掉重合点（含首尾重合）
        Dim res As New List(Of Point2d)()
        For Each p As Point2d In cur
            If res.Count = 0 OrElse Math.Abs(p.X - res(res.Count - 1).X) > TSA_TOL OrElse
               Math.Abs(p.Y - res(res.Count - 1).Y) > TSA_TOL Then res.Add(p)
        Next
        If res.Count > 1 Then
            Dim f As Point2d = res(0), l As Point2d = res(res.Count - 1)
            If Math.Abs(f.X - l.X) <= TSA_TOL AndAlso Math.Abs(f.Y - l.Y) <= TSA_TOL Then res.RemoveAt(res.Count - 1)
        End If
        Return res
    End Function

End Class
