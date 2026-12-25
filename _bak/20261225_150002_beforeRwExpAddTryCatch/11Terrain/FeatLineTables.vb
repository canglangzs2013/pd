Imports System.Collections.Generic
Imports System.Linq
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 特征线组（dt_tzx_*）与设计面：特征线数据不再从断面节点链按行键现配，而是先按规格落成四张表，
''' 曲面只由这四张表生成。
'''   dt_tzx_sjzx 设计纵线点（射线起点）    dt_tzx_bpx 边坡点线
'''   dt_tzx_mdx  马道点线                  dt_tzx_pkx 坡口点线
''' 一律排除"法向射线（无坡口点）"，并按"点在设计纵线上的投影桩号"排序，保证顺桩号方向连线不折返。
''' 曲面：同一边坡段内按 设计线 → 边坡1 → 马道1 → 边坡2 → 马道2 … → 坡口线 逐排拉链成三角。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>特征线点（四张 dt_tzx_* 表的行）。</summary>
    Friend Class FeatPt
        Public X, Y, Z As Double
        Public Station As Double     ' 射线桩号
        Public Proj As Double        ' 端点在设计纵线上的投影桩号（排序主键）
        Public Level As Integer      ' 边坡等级，1 起算
        Public SegNo As Integer      ' 特征线分段号
        Public RayNo As Integer      ' 射线编号
        Public SubNo As Integer      ' 同一射线两个终点时的次序：0=终点，1=第二终点
    End Class

    ''' <summary>一条特征线（同一边坡段、同一等级、同一分段的一串点）。</summary>
    Friend Class FeatChain
        Public Kind As FeatLineKind
        Public GroupNo As Integer
        Public Level As Integer
        Public SegNo As Integer
        Public ReadOnly Pts As New List(Of FeatPt)()
    End Class

    ''' <summary>四张特征线表。</summary>
    Friend Class FeatTables
        Public ReadOnly Sjzx As New List(Of FeatChain)()   ' 设计纵线点
        Public ReadOnly Bpx As New List(Of FeatChain)()    ' 边坡点
        Public ReadOnly Mdx As New List(Of FeatChain)()    ' 马道点
        Public ReadOnly Pkx As New List(Of FeatChain)()    ' 坡口点
    End Class

    ''' <summary>设计面三角（四张表拉链出来的最小面单元，CAD 画 3DFACE、预览直接进场景）。</summary>
    Friend Class FeatTri
        Public X0, Y0, Z0 As Double
        Public X1, Y1, Z1 As Double
        Public X2, Y2, Z2 As Double
        Public GroupNo As Integer
        Public IsFill As Boolean
    End Class

    ' ===== 建表 =====

    ''' <summary>
    ''' 由断面链生成四张特征线表：设计点→sjzx、边坡点→bpx、马道点→mdx、坡口点→pkx（含凹/凸截断射线的第二终点）。
    ''' 排除"法向射线（无坡口点）"；点按投影桩号排序后去重，连线顺桩号不折返。
    ''' </summary>
    Private Function BuildFeatTables(secs As List(Of SlopeSection)) As FeatTables
        Dim t As New FeatTables()
        EnsureNodeRel(secs)
        For Each s As SlopeSection In secs
            If s.Nodes.Count = 0 Then Continue For
            If s.RayRef IsNot Nothing AndAlso s.RayRef.Kind = RK_NO_TOE Then Continue For
            For Each n As SecNode In s.Nodes
                ' 延伸/截断点只是链上的几何过渡，不起特征线
                If n.Src <> SRC_CALC Then Continue For
                Select Case n.Kind
                    Case KD_DESIGN
                        AddFeatPt(t.Sjzx, FeatLineKind.Top, s, n.X, n.Y, n.Z, 0, n.RayNo, 0)
                    Case KD_SLOPE
                        AddFeatPt(t.Bpx, FeatLineKind.Slope, s, n.X, n.Y, n.Z, n.Level, n.RayNo, 0)
                    Case KD_BERME
                        AddFeatPt(t.Mdx, FeatLineKind.Berme, s, n.X, n.Y, n.Z, n.Level, n.RayNo, 0)
                    Case KD_TOE
                        ' 只有真交地点进坡口线（未接地的截断点已被上面挡掉）
                        AddFeatPt(t.Pkx, FeatLineKind.Toe, s, n.X, n.Y, n.Z, 0, n.RayNo, 0)
                End Select
            Next
            ' 凹点/锥角凸点截断射线的第二终点：坡口线上紧跟终点之后
            If s.RayRef IsNot Nothing AndAlso (s.RayRef.Kind = RK_CHINE_TRIM OrElse s.RayRef.Kind = RK_CONVEX_TRIM) Then
                If Not Double.IsNaN(s.RayRef.Ex2) AndAlso Not Double.IsNaN(s.RayRef.Ey2) Then
                    AddFeatPt(t.Pkx, FeatLineKind.Toe, s, s.RayRef.Ex2, s.RayRef.Ey2,
                              If(Double.IsNaN(s.RayRef.Ez2), s.RayRef.Ez, s.RayRef.Ez2), 0, s.Nodes(0).RayNo, 1)
                End If
            End If
        Next
        NormalizeChains(t.Sjzx) : NormalizeChains(t.Bpx) : NormalizeChains(t.Mdx) : NormalizeChains(t.Pkx)
        Return t
    End Function

    ''' <summary>把一个点挂到对应的特征线（同段、同级、同分段）；该线不存在则新建。</summary>
    Private Shared Sub AddFeatPt(list As List(Of FeatChain), kind As FeatLineKind, s As SlopeSection,
                                 x As Double, y As Double, z As Double, level As Integer, rayNo As Integer, subNo As Integer)
        Dim seg As Integer = 0
        Dim c As FeatChain = Nothing
        For Each q As FeatChain In list
            If q.GroupNo = s.GroupId AndAlso q.Level = level AndAlso q.SegNo = seg Then
                c = q
                Exit For
            End If
        Next
        If c Is Nothing Then
            c = New FeatChain()
            c.Kind = kind
            c.GroupNo = s.GroupId
            c.Level = level
            c.SegNo = seg
            list.Add(c)
        End If
        Dim p As New FeatPt()
        p.X = x : p.Y = y : p.Z = z
        p.Station = s.Station
        p.Proj = ProjectStation(x, y)
        p.Level = level
        p.SegNo = seg
        p.RayNo = rayNo
        p.SubNo = subNo
        c.Pts.Add(p)
    End Sub

    ''' <summary>每条特征线按（投影桩号, 射线编号, 终点次序）排序，并去掉与上一点重合的点。</summary>
    Private Shared Sub NormalizeChains(list As List(Of FeatChain))
        Dim cmpChain As Comparison(Of FeatPt) = AddressOf CompareFeatPt
        Dim cmpProj As Comparison(Of FeatPt) = AddressOf CompareFeatProj
        For Each c As FeatChain In list
            If c.Pts.Count < 2 Then Continue For
            c.Pts.Sort(cmpChain)
            Dim out As New List(Of FeatPt)()
            For Each p As FeatPt In c.Pts
                If out.Count > 0 Then
                    Dim q As FeatPt = out(out.Count - 1)
                    If Math.Abs(p.X - q.X) < 1.0E-6 AndAlso Math.Abs(p.Y - q.Y) < 1.0E-6 Then Continue For
                End If
                out.Add(p)
            Next
            c.Pts.Clear() : c.Pts.AddRange(out)
        Next
    End Sub

    Private Shared Function CompareFeatPt(a As FeatPt, b As FeatPt) As Integer
        If Math.Abs(a.Proj - b.Proj) > 1.0E-6 Then Return a.Proj.CompareTo(b.Proj)
        If a.RayNo <> b.RayNo Then Return a.RayNo.CompareTo(b.RayNo)
        Return a.SubNo.CompareTo(b.SubNo)
    End Function

    Private Shared Function CompareFeatProj(a As FeatPt, b As FeatPt) As Integer
        Return a.Proj.CompareTo(b.Proj)
    End Function

    ''' <summary>点在设计纵线上的投影桩号（只考虑 xy 平面，取最近线段）；纵线表为空时退回 0。</summary>
    Private Shared Function ProjectStation(x As Double, y As Double) As Double
        If _designLine.Count < 2 Then Return 0.0
        Dim bestD2 As Double = Double.MaxValue
        Dim bestSt As Double = 0.0
        For k As Integer = 0 To _designLine.Count - 2
            Dim n0 As DesignLineNode = _designLine(k), n1 As DesignLineNode = _designLine(k + 1)
            Dim dx As Double = n1.X - n0.X, dy As Double = n1.Y - n0.Y
            Dim len2 As Double = dx * dx + dy * dy
            Dim tt As Double = 0.0
            If len2 > 1.0E-12 Then
                tt = ((x - n0.X) * dx + (y - n0.Y) * dy) / len2
                If tt < 0.0 Then tt = 0.0
                If tt > 1.0 Then tt = 1.0
            End If
            Dim px As Double = n0.X + tt * dx, py As Double = n0.Y + tt * dy
            Dim d2 As Double = (x - px) * (x - px) + (y - py) * (y - py)
            If d2 < bestD2 Then
                bestD2 = d2
                bestSt = n0.Station + tt * (n1.Station - n0.Station)
            End If
        Next
        Return bestSt
    End Function

    ' ===== 表 → 特征线（绘图用） =====

    ''' <summary>四张表转成绘图用的三维特征线（坡顶线/边坡线/马道线/坡口线）。</summary>
    Private Shared Function FeatLinesOf(t As FeatTables) As List(Of FeatLine)
        Dim out As New List(Of FeatLine)()
        AppendChains(out, t.Sjzx) : AppendChains(out, t.Bpx) : AppendChains(out, t.Mdx) : AppendChains(out, t.Pkx)
        Return out
    End Function

    Private Shared Sub AppendChains(out As List(Of FeatLine), chains As List(Of FeatChain))
        For Each c As FeatChain In chains
            If c.Pts.Count < 2 Then Continue For
            Dim fl As New FeatLine(c.Kind, c.Level, c.GroupNo, IsFillGroup(c.GroupNo))
            For Each p As FeatPt In c.Pts
                fl.Pts.Add(New Point3d(p.X, p.Y, p.Z))
            Next
            out.Add(fl)
        Next
    End Sub

    Private Shared Function IsFillGroup(groupNo As Integer) As Boolean
        For Each g As SlopeGroup In _groups
            If g.No = groupNo Then Return g.IsFill
        Next
        Return False
    End Function

    ''' <summary>一张特征线表的点数（命令栏统计用）。</summary>
    Private Shared Function FeatPtCount(chains As List(Of FeatChain)) As Integer
        Dim n As Integer = 0
        For Each c As FeatChain In chains
            n += c.Pts.Count
        Next
        Return n
    End Function

    ' ===== 表 → 曲面 =====

    ''' <summary>
    ''' 四张表 → 设计面三角：逐边坡段、逐分段，按 设计线 → 边坡1 → 马道1 → … → 坡口线 的排次，
    ''' 相邻两排之间按投影桩号拉链（谁的下一桩号更靠前就走谁），整排接满，不留缝。
    ''' </summary>
    Private Shared Function BuildFeatSurfaceTris(t As FeatTables) As List(Of FeatTri)
        Dim out As New List(Of FeatTri)()
        For Each g As SlopeGroup In _groups
            Dim segs As New SortedSet(Of Integer)()
            Dim maxLv As Integer = 0
            For Each c As FeatChain In t.Bpx
                If c.GroupNo <> g.No Then Continue For
                segs.Add(c.SegNo)
                If c.Level > maxLv Then maxLv = c.Level
            Next
            For Each c As FeatChain In t.Mdx
                If c.GroupNo <> g.No Then Continue For
                segs.Add(c.SegNo)
                If c.Level > maxLv Then maxLv = c.Level
            Next
            If segs.Count = 0 Then Continue For
            For Each sg As Integer In segs
                Dim lo As Double = Double.MaxValue, hi As Double = Double.MinValue
                For Each c As FeatChain In t.Bpx
                    If c.GroupNo = g.No AndAlso c.SegNo = sg Then WidenRange(c, lo, hi)
                Next
                For Each c As FeatChain In t.Mdx
                    If c.GroupNo = g.No AndAlso c.SegNo = sg Then WidenRange(c, lo, hi)
                Next
                Dim rows As New List(Of List(Of FeatPt))()
                rows.Add(SliceRow(ChainPts(t.Sjzx, g.No, 0, sg), lo, hi))
                For j As Integer = 1 To maxLv
                    rows.Add(SliceRow(ChainPts(t.Bpx, g.No, j, sg), lo, hi))
                    rows.Add(SliceRow(ChainPts(t.Mdx, g.No, j, sg), lo, hi))
                Next
                rows.Add(SliceRow(ChainPts(t.Pkx, g.No, 0, sg), lo, hi))
                Dim prev As List(Of FeatPt) = Nothing
                For Each r As List(Of FeatPt) In rows
                    If r.Count = 0 Then Continue For
                    If prev IsNot Nothing Then ZipperTris(out, prev, r, g)
                    prev = r
                Next
            Next
        Next
        Return out
    End Function

    Private Shared Sub WidenRange(c As FeatChain, ByRef lo As Double, ByRef hi As Double)
        For Each p As FeatPt In c.Pts
            If p.Station < lo Then lo = p.Station
            If p.Station > hi Then hi = p.Station
        Next
    End Sub

    ''' <summary>取某边坡段某等级某分段的特征线点（多段时按投影桩号拼成一条）。</summary>
    Private Shared Function ChainPts(chains As List(Of FeatChain), groupNo As Integer, level As Integer, seg As Integer) As List(Of FeatPt)
        Dim out As New List(Of FeatPt)()
        For Each c As FeatChain In chains
            If c.GroupNo <> groupNo Then Continue For
            If level > 0 AndAlso (c.Level <> level OrElse c.SegNo <> seg) Then Continue For
            out.AddRange(c.Pts)
        Next
        If out.Count > 1 Then
            Dim cmpProj As Comparison(Of FeatPt) = AddressOf CompareFeatProj
            out.Sort(cmpProj)
        End If
        Return out
    End Function

    ''' <summary>把整条特征线裁到分段桩号区间内。</summary>
    Private Shared Function SliceRow(pts As List(Of FeatPt), lo As Double, hi As Double) As List(Of FeatPt)
        Dim out As New List(Of FeatPt)()
        For Each p As FeatPt In pts
            If p.Station >= lo - 1.0E-6 AndAlso p.Station <= hi + 1.0E-6 Then out.Add(p)
        Next
        Return out
    End Function

    ''' <summary>相邻两排拉链成三角：推进投影桩号更靠前的一侧，直到两排都走完。</summary>
    Private Shared Sub ZipperTris(out As List(Of FeatTri), p As List(Of FeatPt), q As List(Of FeatPt), g As SlopeGroup)
        Dim i As Integer = 0, j As Integer = 0
        Do While i < p.Count - 1 OrElse j < q.Count - 1
            Dim takeP As Boolean
            If j >= q.Count - 1 Then
                takeP = True
            ElseIf i >= p.Count - 1 Then
                takeP = False
            Else
                takeP = p(i + 1).Proj <= q(j + 1).Proj
            End If
            If takeP Then
                AddFeatTri(out, p(i), p(i + 1), q(j), g)
                i += 1
            Else
                AddFeatTri(out, q(j), q(j + 1), p(i), g)
                j += 1
            End If
        Loop
    End Sub

    ''' <summary>追加一个设计面三角；三点共线或近零面积丢弃。</summary>
    Private Shared Sub AddFeatTri(out As List(Of FeatTri), a As FeatPt, b As FeatPt, c As FeatPt, g As SlopeGroup)
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim cx As Double = uy * vz - uz * vy
        Dim cy As Double = uz * vx - ux * vz
        Dim cz As Double = ux * vy - uy * vx
        If Math.Sqrt(cx * cx + cy * cy + cz * cz) < 1.0E-4 Then Return
        Dim t As New FeatTri()
        t.X0 = a.X : t.Y0 = a.Y : t.Z0 = a.Z
        t.X1 = b.X : t.Y1 = b.Y : t.Z1 = b.Z
        t.X2 = c.X : t.Y2 = c.Y : t.Z2 = c.Z
        t.GroupNo = g.No
        t.IsFill = g.IsFill
        out.Add(t)
    End Sub

    ''' <summary>设计面三角写 3DFACE。</summary>
    Private Shared Function DrawFeatTris(tr As Transaction, db As Database, btr As BlockTableRecord,
                                         tris As List(Of FeatTri)) As Integer
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, V3_LAYER_FACE, V3_FACE_ACI)
        Dim cnt As Integer = 0
        For Each t As FeatTri In tris
            Dim p0 As New SecNode(t.X0, t.Y0, t.Z0)
            Dim p1 As New SecNode(t.X1, t.Y1, t.Z1)
            Dim p2 As New SecNode(t.X2, t.Y2, t.Z2)
            cnt += AddFace(btr, tr, layerId, p0, p1, p2, p2)
        Next
        Return cnt
    End Function

End Class
