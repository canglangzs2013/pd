Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Globalization
Imports System.Linq
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfp3dm  网格转实体（交集棱柱法）。
''' 设计曲面 TIN × 地形 TIN 逐块求交，交集多边形按高差零线切挖/填，每块生成一个竖向棱柱实体。
''' 与算量表2「两曲面叠合法」同源，角部无断面配对问题；实体放在「HW_地形剖切_设计体」图层。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>设计体图层。</summary>
    Private Const SSM_LAYER As String = "HW_地形剖切_设计体"

    ''' <summary>把一组点按闭合/开放建成临时 3D 多段线（棱柱上下环），返回其 ObjectId。</summary>
    Private Function AddTempPolyline(tr As Transaction, db As Database, btr As BlockTableRecord,
                                     pts As List(Of Point3d), closed As Boolean) As ObjectId
        Dim col As New Point3dCollection()
        For Each p As Point3d In pts
            col.Add(p)
        Next
        Dim pl As New Polyline3d(Poly3dType.SimplePoly, col, closed)
        Dim id As ObjectId = btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
        Return id
    End Function

    ''' <summary>取"着色"视觉样式 ObjectId（不取带边框的），失败返回 ObjectId.Null。</summary>
    Private Function ShadedStyleId(db As Database, tr As Transaction) As ObjectId
        Try
            Dim names As System.Collections.Specialized.StringCollection = db.GetVisualStyleList()
            If names Is Nothing Then Return ObjectId.Null
            Dim pick As String = ""
            For Each nm As String In names
                Dim l As String = nm.ToLowerInvariant()
                If l.Contains("shaded") AndAlso Not l.Contains("edge") Then pick = nm : Exit For
            Next
            If pick = "" Then
                For Each nm As String In names
                    If nm.Contains("着色") AndAlso Not nm.Contains("边框") Then pick = nm : Exit For
                Next
            End If
            If pick = "" Then Return ObjectId.Null
            Dim dict As DBDictionary = DirectCast(tr.GetObject(db.VisualStyleDictionaryId, OpenMode.ForRead), DBDictionary)
            If dict Is Nothing OrElse Not dict.Contains(pick) Then Return ObjectId.Null
            Return dict(pick)
        Catch
            Return ObjectId.Null
        End Try
    End Function


    ''' <summary>体积文本（千分位 + 两位小数）。</summary>
    Private Shared Function FormatVolume(v As Double) As String
        Return v.ToString("N2", CultureInfo.InvariantCulture)
    End Function

    ' ===================== 交集棱柱法实体（现行 wfp3dm） =====================
    ' 思路：与算量表2「两曲面叠合法」同源——设计曲面 TIN × 地形 TIN 逐块求交，
    ' 每个交集凸多边形按高差 d=地面−设计 的零线切成全挖/全填块，块内两曲面均为线性，
    ' 生成一个竖向棱柱实体：顶面=设计面片、底面=地面面片、侧面竖直（上下环 xy 完全相同）。
    ' 角部无「断面配对」概念，天然无洞无自交；体积与算量精确一致。

    ''' <summary>单个交集棱柱：凸多边形 xy + 各顶点的设计面高程 zs / 地面高程 zg + 挖填性质。</summary>
    Private Class PrismPoly
        Public Poly As List(Of Point2d)
        Public Zs As List(Of Double)
        Public Zg As List(Of Double)
        Public GroupNo As Integer
        Public IsFill As Boolean
        Public Vol As Double
    End Class

    <CommandMethod("wfp3dm")>
    Public Sub BuildSlopeSolidFromMeshPrism()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "网格转实体（交集棱柱法） wfp3dm")

        If Not CacheMatches(db) OrElse _cacheSecs Is Nothing OrElse _cacheSecs.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "未找到射线法放坡结果（断面缓存为空或不属于当前图纸），" &
                            "请先运行 wfpsw2 完成放坡，再运行本命令。")
            Return
        End If
        Dim model As TerrainModel = TinModelManager.Current
        If model Is Nothing OrElse model.Triangles Is Nothing OrElse model.Triangles.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "数模未加载，无法生成实体。请先加载地形 TIN。")
            Return
        End If
        ed.WriteMessage(vbLf & prefix_name & "读取断面 " & _cacheSecs.Count & " 条、地形三角 " &
                        model.Triangles.Count & " 个，正在生成交集棱柱，请稍等。。。")
        Application.UpdateScreen()

        Dim sw As Stopwatch = Stopwatch.StartNew()
        Dim blocks As List(Of PrismPoly) = CollectPrismBlocks(_cacheSecs, model)
        If blocks Is Nothing OrElse blocks.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "未生成任何交集棱柱：设计面与地形无有效交叠，请核对放坡结果与数模范围。")
            Return
        End If

        Dim solidTotal As Integer = 0, failTotal As Integer = 0
        Dim cutVol As Double = 0.0, fillVol As Double = 0.0
        Dim log As New System.Text.StringBuilder()
        Dim grpVol As New Dictionary(Of Integer, Double)()
        Dim grpName As New Dictionary(Of Integer, String)()
        For Each g As SlopeGroup In _groups
            grpName(g.No) = g.Name
        Next

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim lyr As ObjectId = TextHelper.EnsureLayer(db, tr, SSM_LAYER, 8, LineWeight.LineWeight005)
            Dim vsId As ObjectId = ShadedStyleId(db, tr)
            Dim grpAci As New Dictionary(Of Integer, Short)()
            For Each g As SlopeGroup In _groups
                grpAci(g.No) = If(g.IsFill, FILL_ACI, CUT_ACI)
            Next

            For Each b As PrismPoly In blocks
                If b.Poly Is Nothing OrElse b.Poly.Count < 3 Then Continue For
                Dim aci As Short = 8
                If Not grpAci.TryGetValue(b.GroupNo, aci) Then aci = 8
                If AddPrismSolid(tr, db, btr, lyr, vsId, b, aci) Then
                    solidTotal += 1
                    Dim v As Double = 0.0
                    grpVol.TryGetValue(b.GroupNo, v)
                    grpVol(b.GroupNo) = v + b.Vol
                    If b.IsFill Then fillVol += b.Vol Else cutVol += b.Vol
                Else
                    failTotal += 1
                End If
            Next
            tr.Commit()
        End Using

        doc.TransactionManager.FlushGraphics()
        sw.Stop()
        For Each kv As KeyValuePair(Of Integer, Double) In grpVol
            Dim nm As String = kv.Key.ToString()
            grpName.TryGetValue(kv.Key, nm)
            log.Append(vbLf & prefix_name & "段 " & nm & "：实体体积 " & FormatVolume(kv.Value) & " m³。")
        Next
        If log.Length > 0 Then ed.WriteMessage(log.ToString())
        ed.WriteMessage(vbLf & prefix_name & "交集棱柱 " & blocks.Count & " 块 → 实体 " & solidTotal &
                        " 个（失败 " & failTotal & "）；挖方 " & FormatVolume(cutVol) & " m³，填方 " &
                        FormatVolume(fillVol) & " m³，净 " & FormatVolume(cutVol - fillVol) &
                        " m³；耗时 " & sw.ElapsedMilliseconds & " ms。")
        If solidTotal = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "未生成任何实体，请核对交集块是否有效。")
        Else
            ed.WriteMessage(vbLf & "✅ " & prefix_name & "网格转实体完成，实体在图层「" & SSM_LAYER & "」，已置着色显示。")
        End If
    End Sub

    ''' <summary>
    ''' 收集所有交集棱柱块：设计三角 × 地形三角凸裁剪 → 交集多边形 → 按高差零线切挖/填 → 逐块建 PrismPoly。
    ''' 复用算量表2的 CollectDesignTris / ClipConvexPoly / PlaneZD / ClipHalfPlane / PolyIntegral2，口径完全一致。
    ''' </summary>
    Private Function CollectPrismBlocks(secs As List(Of SlopeSection), model As TerrainModel) As List(Of PrismPoly)
        Dim res As New List(Of PrismPoly)()
        Dim tris As List(Of DesignTri) = CollectDesignTris(secs)
        If tris.Count = 0 Then Return res

        Dim tp As List(Of TerrainPoint) = model.Points
        Dim tt As List(Of TerrainTriangle) = model.Triangles
        Dim tMinX As Double = Double.MaxValue, tMaxX As Double = Double.MinValue
        Dim tMinY As Double = Double.MaxValue, tMaxY As Double = Double.MinValue
        For Each p As TerrainPoint In tp
            If p.X < tMinX Then tMinX = p.X
            If p.X > tMaxX Then tMaxX = p.X
            If p.Y < tMinY Then tMinY = p.Y
            If p.Y > tMaxY Then tMaxY = p.Y
        Next
        If tMaxX <= tMinX OrElse tMaxY <= tMinY Then Return res
        Dim nCell As Integer = Math.Max(1, CInt(Math.Sqrt(tt.Count)))
        Dim cw As Double = Math.Max(1.0E-6, (tMaxX - tMinX) / nCell)
        Dim ch As Double = Math.Max(1.0E-6, (tMaxY - tMinY) / nCell)
        Dim grid As New Dictionary(Of Integer, List(Of Integer))()
        For ti As Integer = 0 To tt.Count - 1
            Dim p0 As TerrainPoint = tp(tt(ti).I), p1 As TerrainPoint = tp(tt(ti).J), p2 As TerrainPoint = tp(tt(ti).K)
            Dim x0 As Double = Math.Min(p0.X, Math.Min(p1.X, p2.X)), x1 As Double = Math.Max(p0.X, Math.Max(p1.X, p2.X))
            Dim y0 As Double = Math.Min(p0.Y, Math.Min(p1.Y, p2.Y)), y1 As Double = Math.Max(p0.Y, Math.Max(p1.Y, p2.Y))
            Dim ix0 As Integer = CInt(Math.Floor((x0 - tMinX) / cw)), ix1 As Integer = CInt(Math.Floor((x1 - tMinX) / cw))
            Dim iy0 As Integer = CInt(Math.Floor((y0 - tMinY) / ch)), iy1 As Integer = CInt(Math.Floor((y1 - tMinY) / ch))
            If ix0 < 0 Then ix0 = 0
            If iy0 < 0 Then iy0 = 0
            If ix1 > nCell Then ix1 = nCell
            If iy1 > nCell Then iy1 = nCell
            For iy As Integer = iy0 To iy1
                For ix As Integer = ix0 To ix1
                    Dim key As Integer = iy * (nCell + 1) + ix
                    Dim lst As List(Of Integer) = Nothing
                    If Not grid.TryGetValue(key, lst) Then
                        lst = New List(Of Integer)()
                        grid(key) = lst
                    End If
                    lst.Add(ti)
                Next
            Next
        Next

        Dim cand As New HashSet(Of Integer)()
        For Each t As DesignTri In tris
            Dim poly As New List(Of Point2d)()
            poly.Add(New Point2d(t.A.X, t.A.Y))
            poly.Add(New Point2d(t.B.X, t.B.Y))
            poly.Add(New Point2d(t.C.X, t.C.Y))
            If Math.Abs(PolyArea2(poly)) <= 1.0E-6 Then Continue For
            If PolyArea2(poly) < 0.0 Then poly.Reverse()

            cand.Clear()
            Dim bx0 As Double = Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)), bx1 As Double = Math.Max(t.A.X, Math.Max(t.B.X, t.C.X))
            Dim by0 As Double = Math.Min(t.A.Y, Math.Min(t.B.Y, t.C.Y)), by1 As Double = Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y))
            Dim jx0 As Integer = CInt(Math.Floor((bx0 - tMinX) / cw)), jx1 As Integer = CInt(Math.Floor((bx1 - tMinX) / cw))
            Dim jy0 As Integer = CInt(Math.Floor((by0 - tMinY) / ch)), jy1 As Integer = CInt(Math.Floor((by1 - tMinY) / ch))
            For iy As Integer = jy0 To jy1
                For ix As Integer = jx0 To jx1
                    Dim lst As List(Of Integer) = Nothing
                    If grid.TryGetValue(iy * (nCell + 1) + ix, lst) Then
                        For Each ti As Integer In lst
                            cand.Add(ti)
                        Next
                    End If
                Next
            Next

            For Each ti As Integer In cand
                Dim p0 As TerrainPoint = tp(tt(ti).I), p1 As TerrainPoint = tp(tt(ti).J), p2 As TerrainPoint = tp(tt(ti).K)
                Dim cp As New List(Of Point2d)()
                cp.Add(New Point2d(p0.X, p0.Y))
                cp.Add(New Point2d(p1.X, p1.Y))
                cp.Add(New Point2d(p2.X, p2.Y))
                If Math.Abs(PolyArea2(cp)) <= 1.0E-9 Then Continue For
                If PolyArea2(cp) < 0.0 Then cp.Reverse()
                Dim ip As List(Of Point2d) = ClipConvexPoly(poly, cp)
                If ip.Count < 3 Then Continue For
                If Math.Abs(PolyArea2(ip)) <= 1.0E-9 Then Continue For

                Dim zsL As New List(Of Double)(), zgL As New List(Of Double)(), dvL As New List(Of Double)()
                Dim ok As Boolean = True
                For Each pp As Point2d In ip
                    Dim zs As Double = PlaneZD(t.A.X, t.A.Y, t.A.Z, t.B.X, t.B.Y, t.B.Z,
                                               t.C.X, t.C.Y, t.C.Z, pp.X, pp.Y)
                    Dim zg As Double = PlaneZD(p0.X, p0.Y, p0.Z, p1.X, p1.Y, p1.Z,
                                               p2.X, p2.Y, p2.Z, pp.X, pp.Y)
                    If Double.IsNaN(zs) OrElse Double.IsNaN(zg) Then
                        ok = False
                        Exit For
                    End If
                    zsL.Add(zs) : zgL.Add(zg) : dvL.Add(zg - zs)
                Next
                If Not ok Then Continue For

                Dim hasPos As Boolean = False, hasNeg As Boolean = False
                For Each d As Double In dvL
                    If d > Eps Then hasPos = True
                    If d < -Eps Then hasNeg = True
                Next
                If hasPos AndAlso hasNeg Then
                    ' 跨零线：按 d=0 切成全挖/全填两块，各块重算 zs/zg（切点处插值）
                    AddHalfPrism(ip, zsL, zgL, dvL, True, t, p0, p1, p2, res)
                    AddHalfPrism(ip, zsL, zgL, dvL, False, t, p0, p1, p2, res)
                Else
                    Dim isFill As Boolean = (Not hasPos) AndAlso hasNeg
                    Dim dd As New List(Of Double)(dvL)
                    If isFill Then
                        For k As Integer = 0 To dd.Count - 1
                            dd(k) = -dd(k)
                        Next
                    End If
                    If Math.Abs(PolyIntegral2(ip, dd)) <= 1.0E-9 Then Continue For
                    res.Add(New PrismPoly With {
                        .Poly = New List(Of Point2d)(ip),
                        .Zs = New List(Of Double)(zsL),
                        .Zg = New List(Of Double)(zgL),
                        .GroupNo = t.GroupNo,
                        .IsFill = isFill,
                        .Vol = PolyIntegral2(ip, dd)
                    })
                End If
            Next
        Next
        Return res
    End Function

    ''' <summary>跨零交集块切开成全挖或全填的半块，重算切点处的设计/地面高程后加入结果。</summary>
    Private Sub AddHalfPrism(ip As List(Of Point2d), zsL As List(Of Double), zgL As List(Of Double), dvL As List(Of Double),
                             keepPositive As Boolean, t As DesignTri,
                             p0 As TerrainPoint, p1 As TerrainPoint, p2 As TerrainPoint, res As List(Of PrismPoly))
        Dim half As List(Of Point2d) = ClipHalfPlane(ip, dvL, keepPositive)
        If half.Count < 3 OrElse Math.Abs(PolyArea2(half)) <= 1.0E-9 Then Return
        Dim zs2 As New List(Of Double)(), zg2 As New List(Of Double)(), dd As New List(Of Double)()
        For Each pp As Point2d In half
            Dim zs As Double = PlaneZD(t.A.X, t.A.Y, t.A.Z, t.B.X, t.B.Y, t.B.Z,
                                       t.C.X, t.C.Y, t.C.Z, pp.X, pp.Y)
            Dim zg As Double = PlaneZD(p0.X, p0.Y, p0.Z, p1.X, p1.Y, p1.Z,
                                       p2.X, p2.Y, p2.Z, pp.X, pp.Y)
            If Double.IsNaN(zs) OrElse Double.IsNaN(zg) Then Return
            zs2.Add(zs) : zg2.Add(zg)
            dd.Add(If(keepPositive, zg - zs, zs - zg))
        Next
        Dim v As Double = PolyIntegral2(half, dd)
        If Math.Abs(v) <= 1.0E-9 Then Return
        res.Add(New PrismPoly With {
            .Poly = half, .Zs = zs2, .Zg = zg2,
            .GroupNo = t.GroupNo, .IsFill = Not keepPositive, .Vol = v
        })
    End Sub

    ''' <summary>把一个交集凸多边形生成竖向棱柱实体：上环=设计面、下环=地面面，xy 完全相同；侧面竖直。</summary>
    Private Function AddPrismSolid(tr As Transaction, db As Database, btr As BlockTableRecord, lyr As ObjectId, vsId As ObjectId,
                                   b As PrismPoly, aci As Short) As Boolean
        If b.Poly Is Nothing OrElse b.Poly.Count < 3 Then Return False
        Dim n As Integer = b.Poly.Count
        Dim idTop As New List(Of Point3d)(), idBot As New List(Of Point3d)()
        For i As Integer = 0 To n - 1
            Dim pp As Point2d = b.Poly(i)
            idTop.Add(New Point3d(pp.X, pp.Y, b.Zs(i)))
            idBot.Add(New Point3d(pp.X, pp.Y, b.Zg(i)))
        Next
        ' 顶面取设计面、底面取地面面：挖方时地面高于设计面（顶=地面、底=设计），填方反之。
        ' 统一以「上=max(zs,zg)、下=min」保证实体在上、体积为正，侧面仍竖直。
        For i As Integer = 0 To n - 1
            Dim zHi As Double = Math.Max(b.Zs(i), b.Zg(i))
            Dim zLo As Double = Math.Min(b.Zs(i), b.Zg(i))
            idTop(i) = New Point3d(idTop(i).X, idTop(i).Y, zHi)
            idBot(i) = New Point3d(idBot(i).X, idBot(i).Y, zLo)
        Next
        ' 高差全为零的退化块跳过
        Dim maxD As Double = 0.0
        For i As Integer = 0 To n - 1
            maxD = Math.Max(maxD, idTop(i).Z - idBot(i).Z)
        Next
        If maxD <= 1.0E-4 Then Return False

        Dim pTop As ObjectId = AddTempPolyline(tr, db, btr, idTop, True)
        Dim pBot As ObjectId = AddTempPolyline(tr, db, btr, idBot, True)
        Dim sd As New Solid3d()
        Dim sid As ObjectId = btr.AppendEntity(sd)
        tr.AddNewlyCreatedDBObject(sd, True)
        Dim ok As Boolean = False
        Try
            Dim cross As Entity() = New Entity() {
                DirectCast(tr.GetObject(pTop, OpenMode.ForRead), Entity),
                DirectCast(tr.GetObject(pBot, OpenMode.ForRead), Entity)
            }
            sd.CreateLoftedSolid(cross, Nothing, Nothing, New LoftOptions())
            ok = True
        Catch
            ok = False
        End Try
        ' 删除临时截面环
        For Each tid As ObjectId In New ObjectId() {pTop, pBot}
            Try
                Dim o As DBObject = tr.GetObject(tid, OpenMode.ForWrite)
                If o IsNot Nothing Then o.Erase()
            Catch
            End Try
        Next
        If Not ok Then
            Try
                sd.Erase()
            Catch
            End Try
            Return False
        End If
        Try
            sd.LayerId = lyr
            sd.ColorIndex = aci
            If Not vsId.IsNull Then sd.VisualStyleId = vsId
        Catch
        End Try
        Return True
    End Function

End Class

