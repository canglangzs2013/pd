Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO

''' <summary>地形 TIN 节点（平面坐标 + 高程，内部按 Double 存储，与 CAD 原生坐标类型一致）。</summary>
Public Structure TerrainPoint
    Public X As Double
    Public Y As Double
    Public Z As Double

    Public Sub New(x As Double, y As Double, z As Double)
        Me.X = x
        Me.Y = y
        Me.Z = z
    End Sub
End Structure

''' <summary>地形 TIN 三角形（三个节点索引）。</summary>
Public Structure TerrainTriangle
    Public I As Integer
    Public J As Integer
    Public K As Integer

    Public Sub New(i As Integer, j As Integer, k As Integer)
        Me.I = i
        Me.J = j
        Me.K = k
    End Sub
End Structure

''' <summary>
''' 地形数模（不规则三角网 TIN）数据模型。
''' 负责节点/三角形存储、.tin 文本序列化，以及按平面坐标的三角形定位与重心坐标内插高程。
''' 本类不依赖 CAD 与第三方三角剖分库，便于离线复用与单元验证。
''' </summary>
Public Class TerrainModel

    Public ReadOnly Points As New List(Of TerrainPoint)
    Public ReadOnly Triangles As New List(Of TerrainTriangle)

    ''' <summary>本次加载的 .tin 文件完整路径（命令行溯源提示用）。</summary>
    Public SourcePath As String = String.Empty

    Private Const Eps As Double = 1.0E-9
    ' 网格边数按三角形规模自适应：下限 80（小模型沿用旧口径），上限 512（控内存）。
    ' 124 万三角形的数模由 80×80 提到 512×512，单桶候选从约 2600 降到几十，内插查询快一个数量级。
    ' 纯提速不改结果：索引只决定扫描哪些候选三角形，包含点的三角形与插值结果不变。
    Private Const GRID_N_MIN As Integer = 80
    Private Const GRID_N_MAX As Integer = 512
    Private gridN As Integer = GRID_N_MIN

    ' 平面网格空间索引：三角形按包围盒落入其覆盖的所有网格桶（稀疏大三角形不漏判），
    ' 内插时先取候选桶（3×3 邻域必含包含点所在三角形），避免全表扫描。
    Private grid As Dictionary(Of Integer, List(Of Integer))
    Private gMinX As Double, gMaxX As Double, gMinY As Double, gMaxY As Double
    Private indexReady As Boolean = False

    ' 查询候选缓冲：ElevateAt 每秒调用数十万次，复用可避免每次 new HashSet/List 的分配与 GC 压力。
    Private candSet As New HashSet(Of Integer)()
    Private candList As New List(Of Integer)()

    ' 空间局部性提示：上次命中三角形索引（-1 无）。射线沿同一方向连续采样，相邻点几乎必在同一三角形，
    ' 先测它可把单次查询从遍历约 2600 个候选降到 1 次三角形测试。高程结果严格等价（边上相邻三角形插值相同）。
    Private hintTri As Integer = -1

    ''' <summary>追加节点，返回节点索引。</summary>
    Public Function AddPoint(x As Double, y As Double, z As Double) As Integer
        Points.Add(New TerrainPoint(x, y, z))
        Return Points.Count - 1
    End Function

    ''' <summary>追加三角形。</summary>
    Public Sub AddTriangle(i As Integer, j As Integer, k As Integer)
        Triangles.Add(New TerrainTriangle(i, j, k))
    End Sub

    ' ===== 构网清洗阈值 =====
    Private Const ZeroZ As Double = 1.0E-9          ' 高程绝对值小于该值视为零高飞点
    Private Const DegenerateArea As Double = 1.0E-6 ' 平面面积 2 倍下限，低于判共线退化
    Private Const LongEdgeLimit As Double = 100.0   ' 单边超过该长度(m)判狭长飞边

    ''' <summary>清洗统计结果。</summary>
    Public Class CleanupStats
        Public DroppedTriangles As Integer
        Public DroppedPoints As Integer
    End Class

    ''' <summary>
    ''' 构网后清洗：剔除零高程无效点及其关联三角形，筛掉共线退化面与含超长边的狭长三角形；
    ''' 清理未被任何三角形引用的孤立点并重排索引。返回剔除统计。
    ''' </summary>
    Public Function Cleanup() As CleanupStats
        Dim stats As New CleanupStats()
        If Points.Count = 0 OrElse Triangles.Count = 0 Then Return stats

        Dim badPoint As New HashSet(Of Integer)()
        For i As Integer = 0 To Points.Count - 1
            If Math.Abs(Points(i).Z) < ZeroZ Then badPoint.Add(i)
        Next

        Dim keptTri As New List(Of TerrainTriangle)()
        For Each t As TerrainTriangle In Triangles
            If IsBadTriangle(t, badPoint) Then
                stats.DroppedTriangles += 1
                Continue For
            End If
            keptTri.Add(t)
        Next

        Dim used As New HashSet(Of Integer)()
        For Each t As TerrainTriangle In keptTri
            used.Add(t.I) : used.Add(t.J) : used.Add(t.K)
        Next

        Dim remap As New Dictionary(Of Integer, Integer)()
        Dim newPoints As New List(Of TerrainPoint)()
        For i As Integer = 0 To Points.Count - 1
            If used.Contains(i) Then
                remap(i) = newPoints.Count
                newPoints.Add(Points(i))
            End If
        Next

        Dim newTris As New List(Of TerrainTriangle)()
        For Each t As TerrainTriangle In keptTri
            newTris.Add(New TerrainTriangle(remap(t.I), remap(t.J), remap(t.K)))
        Next

        stats.DroppedPoints = Points.Count - newPoints.Count

        Points.Clear()
        For Each p As TerrainPoint In newPoints : Points.Add(p)
        Next
        Triangles.Clear()
        For Each t As TerrainTriangle In newTris : Triangles.Add(t)
        Next
        Return stats
    End Function

    ''' <summary>判定三角形是否应剔除：顶点无效/越界、零高飞点、共线退化或含超长边。</summary>
    Private Function IsBadTriangle(t As TerrainTriangle, badPoint As HashSet(Of Integer)) As Boolean
        If t.I < 0 OrElse t.J < 0 OrElse t.K < 0 Then Return True
        If t.I >= Points.Count OrElse t.J >= Points.Count OrElse t.K >= Points.Count Then Return True
        If badPoint.Contains(t.I) OrElse badPoint.Contains(t.J) OrElse badPoint.Contains(t.K) Then Return True

        Dim a As TerrainPoint = Points(t.I)
        Dim b As TerrainPoint = Points(t.J)
        Dim c As TerrainPoint = Points(t.K)

        Dim cross As Double = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)
        If Math.Abs(cross) < DegenerateArea Then Return True

        If EdgeLen(a, b) > LongEdgeLimit OrElse EdgeLen(b, c) > LongEdgeLimit OrElse EdgeLen(c, a) > LongEdgeLimit Then
            Return True
        End If
        Return False
    End Function

    Private Shared Function EdgeLen(a As TerrainPoint, b As TerrainPoint) As Double
        Dim dx As Double = b.X - a.X
        Dim dy As Double = b.Y - a.Y
        Return Math.Sqrt(dx * dx + dy * dy)
    End Function

    ''' <summary>节点数。</summary>
    Public ReadOnly Property PointCount As Integer
        Get
            Return Points.Count
        End Get
    End Property

    ''' <summary>三角形数。</summary>
    Public ReadOnly Property TriangleCount As Integer
        Get
            Return Triangles.Count
        End Get
    End Property

    ''' <summary>提取三角网外缘环：仅被一条三角形使用的边首尾相接，返回按环序排列的顶点；无外缘时返回空列表。</summary>
    Public Function GetOuterBoundary() As List(Of TerrainPoint)
        Dim result As New List(Of TerrainPoint)()
        If Points.Count = 0 OrElse Triangles.Count = 0 Then Return result

        Dim edgeCount As New Dictionary(Of Long, Integer)()
        Dim slot As Long = Points.Count + 1

        For Each t As TerrainTriangle In Triangles
            CountEdge(edgeCount, slot, t.I, t.J)
            CountEdge(edgeCount, slot, t.J, t.K)
            CountEdge(edgeCount, slot, t.K, t.I)
        Next

        ' 外缘边邻接表
        Dim adj As New Dictionary(Of Integer, List(Of Integer))()
        For Each kv As KeyValuePair(Of Long, Integer) In edgeCount
            If kv.Value <> 1 Then Continue For
            Dim a = CInt(kv.Key \ slot)
            Dim b = CInt(kv.Key Mod slot)
            AddNeighbor(adj, a, b)
            AddNeighbor(adj, b, a)
        Next

        If adj.Count = 0 Then Return result

        ' 从起点沿邻接边遍历成环
        Dim start = adj.Keys.First
        Dim prev = -1
        Dim curr = start
        Dim steps As Integer = 0
        Do
            If curr < 0 OrElse curr >= Points.Count Then Exit Do
            result.Add(Points(curr))

            ' 收集除上一节点外的候选邻居
            Dim cands As New List(Of Integer)()
            For Each v As Integer In adj(curr)
                If v <> prev Then cands.Add(v)
            Next
            If cands.Count = 0 Then Exit Do

            Dim nextV As Integer
            If cands.Count = 1 OrElse prev = -1 Then
                nextV = cands(0)
            Else
                ' 分叉顶点：沿入边切线方向，选出边与入边点积最大（转角最顺）的邻居，避免走错局部环
                Dim ix As Double = Points(curr).X - Points(prev).X
                Dim iy As Double = Points(curr).Y - Points(prev).Y
                Dim bestDot As Double = Double.NegativeInfinity
                nextV = cands(0)
                For Each v As Integer In cands
                    Dim ox As Double = Points(v).X - Points(curr).X
                    Dim oy As Double = Points(v).Y - Points(curr).Y
                    Dim dot As Double = ix * ox + iy * oy
                    If dot > bestDot Then
                        bestDot = dot
                        nextV = v
                    End If
                Next
            End If

            prev = curr
            curr = nextV
            steps += 1
            If steps >= Points.Count Then Exit Do   ' 防护异常局部环：上限到点数即退出，避免无限追加耗尽内存
        Loop While curr <> start

        Return result
    End Function

    Private Shared Sub CountEdge(edgeCount As Dictionary(Of Long, Integer), slot As Long, i As Integer, j As Integer)
        If i < 0 OrElse j < 0 Then Return
        Dim lo = Math.Min(i, j)
        Dim hi = Math.Max(i, j)
        Dim key = lo * slot + hi
        Dim c As Integer
        If edgeCount.TryGetValue(key, c) Then
            edgeCount(key) = c + 1
        Else
            edgeCount(key) = 1
        End If
    End Sub

    Private Shared Sub AddNeighbor(adj As Dictionary(Of Integer, List(Of Integer)), a As Integer, b As Integer)
        Dim list As List(Of Integer) = Nothing
        If Not adj.TryGetValue(a, list) Then
            list = New List(Of Integer)()
            adj(a) = list
        End If
        If Not list.Contains(b) Then list.Add(b)
    End Sub

    ''' <summary>
    ''' 按平面坐标内插高程：定位包含该点的三角形，用重心坐标加权三节点高程。
    ''' 点落在数模范围外（无包含三角形）时返回 Nothing。
    ''' </summary>
    Public Function ElevateAt(x As Decimal, y As Decimal) As Decimal?
        Dim z As Double? = ElevateAtD(CDbl(x), CDbl(y), False)
        If z.HasValue Then Return New Decimal?(CDec(z.Value))
        Return Nothing
    End Function

    ''' <summary>Double 版高程内插：供高频射线求交调用，避免 Decimal 往返转换；算法与 ElevateAt 完全一致。
    ''' useHint=True 时用空间局部性提示加速（射线连续采样场景），结果等价。</summary>
    Public Function ElevateAtD(px As Double, py As Double, Optional useHint As Boolean = True) As Double?
        EnsureIndex()

        ' 空间局部性：先测上次命中的三角形。射线连续采样相邻点高程等价，命中即返回，省去候选桶遍历。
        If useHint AndAlso hintTri >= 0 AndAlso hintTri < Triangles.Count Then
            Dim hz As Double? = TestTriD(hintTri, px, py)
            If hz.HasValue Then Return hz
        End If

        If grid IsNot Nothing Then
            For Each ti As Integer In CandidateTris(px, py)
                Dim z As Double? = TestTriD(ti, px, py)
                If z.HasValue Then
                    If useHint Then hintTri = ti   ' 仅 hint 模式记录，供下次相邻采样复用
                    Return z
                End If
            Next
            If useHint Then hintTri = -1
            Return Nothing
        End If

        If useHint Then hintTri = -1
        For ti As Integer = 0 To Triangles.Count - 1
            Dim z As Double? = TestTriD(ti, px, py)
            If z.HasValue Then Return z
        Next
        Return Nothing
    End Function

    ''' <summary>构建网格索引（惰性，首次内插前执行一次）。</summary>
    Private Sub EnsureIndex()
        If indexReady Then Return
        If Triangles.Count = 0 Then Return

        gMinX = Double.MaxValue : gMaxX = Double.MinValue
        gMinY = Double.MaxValue : gMaxY = Double.MinValue
        For Each p As TerrainPoint In Points
            Dim px As Double = p.X, py As Double = p.Y
            If px < gMinX Then gMinX = px
            If px > gMaxX Then gMaxX = px
            If py < gMinY Then gMinY = py
            If py > gMaxY Then gMaxY = py
        Next

        grid = New Dictionary(Of Integer, List(Of Integer))()
        ' 自适应网格密度：三角形越多格越细，目标单桶候选数十量级；小模型不低于 80。
        gridN = Math.Min(GRID_N_MAX, Math.Max(GRID_N_MIN, CInt(Math.Sqrt(Triangles.Count) * 2)))
        Dim spanX As Double = gMaxX - gMinX, spanY As Double = gMaxY - gMinY
        For ti As Integer = 0 To Triangles.Count - 1
            Dim t As TerrainTriangle = Triangles(ti)
            If t.I < 0 OrElse t.J < 0 OrElse t.K < 0 Then Continue For
            If t.I >= Points.Count OrElse t.J >= Points.Count OrElse t.K >= Points.Count Then Continue For
            ' 展开三顶点求包围盒，落入其覆盖的所有桶——原按三顶点落桶的做法，
            ' 稀疏大三角形中心区域查询点距三顶点桶均超 3×3 邻域时会漏判为"数模外"。
            Dim ax As Double = Points(t.I).X, ay As Double = Points(t.I).Y
            Dim bx As Double = Points(t.J).X, by As Double = Points(t.J).Y
            Dim cx As Double = Points(t.K).X, cy As Double = Points(t.K).Y
            Dim ix0 As Integer = 0, ix1 As Integer = 0, iy0 As Integer = 0, iy1 As Integer = 0
            If spanX > 1.0E-9 Then
                ix0 = Math.Min(gridN - 1, Math.Max(0, CInt((Math.Min(ax, Math.Min(bx, cx)) - gMinX) / spanX * gridN)))
                ix1 = Math.Min(gridN - 1, Math.Max(0, CInt((Math.Max(ax, Math.Max(bx, cx)) - gMinX) / spanX * gridN)))
            End If
            If spanY > 1.0E-9 Then
                iy0 = Math.Min(gridN - 1, Math.Max(0, CInt((Math.Min(ay, Math.Min(by, cy)) - gMinY) / spanY * gridN)))
                iy1 = Math.Min(gridN - 1, Math.Max(0, CInt((Math.Max(ay, Math.Max(by, cy)) - gMinY) / spanY * gridN)))
            End If
            For gx As Integer = ix0 To ix1
                Dim rowBase As Integer = gx * gridN
                For gy As Integer = iy0 To iy1
                    Dim key As Integer = rowBase + gy
                    Dim bucket As List(Of Integer) = Nothing
                    If Not grid.TryGetValue(key, bucket) Then
                        bucket = New List(Of Integer)()
                        grid(key) = bucket
                    End If
                    bucket.Add(ti)
                Next
            Next
        Next
        indexReady = True
    End Sub

    ' ===== TIN 边界（仅被一个三角形引用的无向边，外边界与内洞边界都算）=====
    ' 供断面搜索"到数模边界为止"截断：射线与边界求交取最远交点，减去退让量作截断长度。
    Private bndReady As Boolean = False
    ' 边界边坐标转数组存储：RayBoundaryCap 每条射线遍历全部边界边，数组比 List 快数倍
    Private bndAx As Double(), bndAy As Double()
    Private bndBx As Double(), bndBy As Double()
    ' 射线查询快速预剔除用：边中点与半边长。边两端点到射线线带符号垂距异号（与线相交的必要条件）
    ' 时必有 |中点垂距| ≤ 半边长，故 |中点垂距| > 半边长 + 容差的边可安全跳过（精确无漏判）。
    Private bndMx As Double(), bndMy As Double(), bndHl As Double()

    ''' <summary>提取 TIN 边界边（惰性，首次查询前执行一次）。
    ''' 无向边键 = 顶点索引对（小在前），排序后统计：只出现一次的边即边界边。
    ''' 键数组 3×三角形数 个 Long（124 万三角形约 30MB 临时内存），排序后即释放。</summary>
    Private Sub EnsureBoundary()
        If bndReady Then Return
        bndReady = True
        Dim ax As New List(Of Double)(), ay As New List(Of Double)()
        Dim bx As New List(Of Double)(), by As New List(Of Double)()
        If Triangles.Count = 0 Then Return

        Dim keys(Triangles.Count * 3 - 1) As Long
        Dim n As Integer = 0
        For Each t As TerrainTriangle In Triangles
            If t.I < 0 OrElse t.J < 0 OrElse t.K < 0 Then Continue For
            If t.I >= Points.Count OrElse t.J >= Points.Count OrElse t.K >= Points.Count Then Continue For
            keys(n) = EdgeKey(t.I, t.J) : n += 1
            keys(n) = EdgeKey(t.J, t.K) : n += 1
            keys(n) = EdgeKey(t.K, t.I) : n += 1
        Next
        Array.Sort(keys, 0, n)
        Dim i As Integer = 0
        While i < n
            Dim j As Integer = i + 1
            While j < n AndAlso keys(j) = keys(i)
                j += 1
            End While
            If j - i = 1 Then
                Dim k As Long = keys(i)
                Dim a As Integer = CInt(k >> 32)
                Dim b As Integer = CInt(k And &H7FFFFFFFL)
                Dim pax As Double = Points(a).X, pay As Double = Points(a).Y
                Dim pbx As Double = Points(b).X, pby As Double = Points(b).Y
                ax.Add(pax) : ay.Add(pay)
                bx.Add(pbx) : by.Add(pby)
            End If
            i = j
        End While
        bndAx = ax.ToArray() : bndAy = ay.ToArray()
        bndBx = bx.ToArray() : bndBy = by.ToArray()
        bndMx = New Double(bndAx.Length - 1) {}
        bndMy = New Double(bndAx.Length - 1) {}
        bndHl = New Double(bndAx.Length - 1) {}
        For e As Integer = 0 To bndAx.Length - 1
            bndMx(e) = (bndAx(e) + bndBx(e)) * 0.5
            bndMy(e) = (bndAy(e) + bndBy(e)) * 0.5
            Dim dx As Double = bndBx(e) - bndAx(e), dy As Double = bndBy(e) - bndAy(e)
            bndHl(e) = Math.Sqrt(dx * dx + dy * dy) * 0.5
        Next
    End Sub

    ''' <summary>无向边键：两端点索引小在前，键 = (a << 32) Or b（b < 2^31，低 31 位足够）。</summary>
    Private Shared Function EdgeKey(a As Integer, b As Integer) As Long
        If a > b Then
            Dim t As Integer = a : a = b : b = t
        End If
        Return (CLng(a) << 32) Or CLng(b)
    End Function

    ''' <summary>查询射线（起点 px,py、方向 dx,dy，不必单位化）与 TIN 边界边的最远正向交点距离 tMax，
    ''' 返回 tMax − margin 作为断面搜索截断长度；无正向交点返回 Double.MaxValue（射线不穿过边界，
    ''' 交由原有"跑出数模"兜底）。取最远交点：射线中途穿洞/跨岛时仍能覆盖其后方的数模区域。</summary>
    Public Function RayBoundaryCap(px As Double, py As Double, dx As Double, dy As Double,
                                   margin As Double) As Double
        EnsureBoundary()
        Dim n As Integer = If(bndAx IsNot Nothing, bndAx.Length, 0)
        If n = 0 Then Return Double.MaxValue
        Dim dl As Double = Math.Sqrt(dx * dx + dy * dy)
        If dl <= Eps Then Return Double.MaxValue
        Dim ux As Double = dx / dl, uy As Double = dy / dl
        Dim tMax As Double = -1.0
        Dim nx As Double = -uy, ny As Double = ux    ' 射线线单位法向（预剔除用）
        For i As Integer = 0 To n - 1
            ' 快速预剔除 1：边中点到射线线的垂直距离超过半边长 → 边与线不可能相交，跳过。
            ' 依据：边两端点带符号垂距异号（与线相交的必要条件）时必有 |中点垂距| ≤ 半边长（精确无漏判）。
            Dim wx As Double = bndMx(i) - px, wy As Double = bndMy(i) - py
            If Math.Abs(wx * nx + wy * ny) > bndHl(i) + 0.01 Then Continue For
            ' 快速预剔除 2：边整体在射线起点之后（沿方向分量 + 半长 < 0）→ 无正向交点
            If wx * ux + wy * uy < -bndHl(i) - 0.01 Then Continue For
            Dim ex As Double = bndBx(i) - bndAx(i), ey As Double = bndBy(i) - bndAy(i)
            Dim den As Double = ux * ey - uy * ex        ' 射线×边的叉积；平行边跳过（相邻边仍给出交点）
            If Math.Abs(den) < 1.0E-12 Then Continue For
            Dim ox As Double = bndAx(i) - px, oy As Double = bndAy(i) - py
            Dim t As Double = (ox * ey - oy * ex) / den  ' 交点沿射线的参数
            If t <= tMax Then Continue For
            Dim sg As Double = (ox * uy - oy * ux) / den ' 交点沿边的参数
            If sg < -1.0E-9 OrElse sg > 1.0 + 1.0E-9 Then Continue For
            tMax = t
        Next
        If tMax <= 0.0 Then Return Double.MaxValue
        Dim cap As Double = tMax - margin
        Return If(cap > 0.0, cap, 0.0)
    End Function

    ''' <summary>取查询点所在网格桶及周围一圈桶内的候选三角形（复用缓冲，零分配）。</summary>
    Private Function CandidateTris(px As Double, py As Double) As List(Of Integer)
        candSet.Clear()
        Dim ix As Integer = BucketIndex(px, gMinX, gMaxX)
        Dim iy As Integer = BucketIndex(py, gMinY, gMaxY)
        For dx As Integer = -1 To 1
            For dy As Integer = -1 To 1
                Dim nx As Integer = ix + dx, ny As Integer = iy + dy
                If nx < 0 OrElse nx >= gridN OrElse ny < 0 OrElse ny >= gridN Then Continue For
                Dim bucket As List(Of Integer) = Nothing
                If grid.TryGetValue(nx * gridN + ny, bucket) Then
                    For Each ti As Integer In bucket
                        candSet.Add(ti)
                    Next
                End If
            Next
        Next
        candList.Clear()
        For Each ti As Integer In candSet : candList.Add(ti) : Next
        Return candList
    End Function

    Private Function BucketIndex(v As Double, lo As Double, hi As Double) As Integer
        Dim span As Double = hi - lo
        If span <= 1.0E-9 Then Return 0
        Return Math.Min(gridN - 1, Math.Max(0, CInt((v - lo) / span * gridN)))
    End Function

    ''' <summary>测试编号 ti 的三角形是否包含 (px,py)，包含则返回重心加权高程，否则 Nothing。</summary>
    Private Function TestTri(ti As Integer, px As Double, py As Double) As Decimal?
        Dim z As Double? = TestTriD(ti, px, py)
        If z.HasValue Then Return New Decimal?(CDec(z.Value))
        Return Nothing
    End Function

    ''' <summary>TestTri 的 Double 版：算法完全一致，避免逐点 Decimal 转换。</summary>
    Private Function TestTriD(ti As Integer, px As Double, py As Double) As Double?
        Dim tri As TerrainTriangle = Triangles(ti)
        If tri.I < 0 OrElse tri.J < 0 OrElse tri.K < 0 Then Return Nothing
        If tri.I >= Points.Count OrElse tri.J >= Points.Count OrElse tri.K >= Points.Count Then Return Nothing

        Dim a As TerrainPoint = Points(tri.I)
        Dim b As TerrainPoint = Points(tri.J)
        Dim c As TerrainPoint = Points(tri.K)

        Dim ax As Double = a.X, ay As Double = a.Y
        Dim bx As Double = b.X, by As Double = b.Y
        Dim cx As Double = c.X, cy As Double = c.Y

        Dim v0x As Double = bx - ax, v0y As Double = by - ay
        Dim v1x As Double = cx - ax, v1y As Double = cy - ay
        Dim v2x As Double = px - ax, v2y As Double = py - ay

        Dim d00 As Double = v0x * v0x + v0y * v0y
        Dim d01 As Double = v0x * v1x + v0y * v1y
        Dim d11 As Double = v1x * v1x + v1y * v1y
        Dim d20 As Double = v2x * v0x + v2y * v0y
        Dim d21 As Double = v2x * v1x + v2y * v1y

        Dim denom As Double = d00 * d11 - d01 * d01
        If Math.Abs(denom) < Eps Then Return Nothing

        Dim v As Double = (d11 * d20 - d01 * d21) / denom
        Dim w As Double = (d00 * d21 - d01 * d20) / denom
        Dim u As Double = 1.0 - v - w

        If u >= -Eps AndAlso v >= -Eps AndAlso w >= -Eps Then
            Dim za As Double = a.Z, zb As Double = b.Z, zc As Double = c.Z
            Dim z As Double = u * za + v * zb + w * zc
            If Double.IsNaN(z) OrElse Double.IsInfinity(z) Then Return Nothing
            Return New Double?(z)
        End If
        Return Nothing
    End Function

    ''' <summary>返回包含 (px,py) 的三角形编号（落在三角网外返回 -1）；复用网格桶索引，零额外构造成本。</summary>
    Public Function TriContaining(px As Double, py As Double) As Integer
        EnsureIndex()
        If Triangles Is Nothing OrElse Triangles.Count = 0 Then Return -1
        For Each ti As Integer In CandidateTris(px, py)
            If TestTriD(ti, px, py) IsNot Nothing Then Return ti
        Next
        Return -1
    End Function

    ''' <summary>
    ''' 射线（起点 px,py，单位方向 dx,dy）与三角网各条边的交点偏距，升序返回（不含 0 与 cap 端点）。
    ''' 用途：把断面地面折线取成"真实交点"而不是等步长采样 —— 节点一定落在地形折面上，无弦误差。
    ''' 走法：从起点所在三角形开始，逐个三角形算出口边（射线×边线段求交），跨到相邻三角形继续，直到 cap。
    ''' 起点落在三角网外、或走不通时返回空表（调用方自行退回等步长采样）。
    ''' </summary>
    Public Function GroundBreaksAlongRay(px As Double, py As Double, dx As Double, dy As Double,
                                         cap As Double, maxPts As Integer) As List(Of Double)
        Dim rs As New List(Of Double)()
        If cap <= 0.0 OrElse Triangles Is Nothing OrElse Triangles.Count = 0 Then Return rs
        Dim dl As Double = Math.Sqrt(dx * dx + dy * dy)
        If dl <= Eps Then Return rs
        Dim ux As Double = dx / dl, uy As Double = dy / dl
        Dim ti As Integer = TriContaining(px, py)
        If ti < 0 Then Return rs

        Dim r As Double = 0.0
        Dim guard As Integer = 0
        Dim ia(2) As Integer
        While r < cap - 1.0E-6 AndAlso guard < 1024 AndAlso rs.Count < maxPts
            guard += 1
            Dim tri As TerrainTriangle = Triangles(ti)
            If tri.I < 0 OrElse tri.J < 0 OrElse tri.K < 0 Then Exit While
            ia(0) = tri.I : ia(1) = tri.J : ia(2) = tri.K
            Dim tNext As Double = Double.MaxValue
            For e As Integer = 0 To 2
                Dim pa As TerrainPoint = Points(ia(e))
                Dim pb As TerrainPoint = Points(ia((e + 1) Mod 3))
                Dim ex As Double = pb.X - pa.X, ey As Double = pb.Y - pa.Y
                Dim den As Double = ux * ey - uy * ex
                If Math.Abs(den) < 1.0E-12 Then Continue For
                Dim ox As Double = pa.X - px, oy As Double = pa.Y - py
                Dim t As Double = (ox * ey - oy * ex) / den
                If t <= r + 1.0E-6 OrElse t >= tNext Then Continue For
                Dim sg As Double = (ox * uy - oy * ux) / den
                If sg < -1.0E-9 OrElse sg > 1.0 + 1.0E-9 Then Continue For
                tNext = t
            Next
            If tNext = Double.MaxValue Then Exit While
            If tNext >= cap - 1.0E-6 Then Exit While
            rs.Add(tNext)
            r = tNext
            Dim nxt As Integer = -1
            For k As Integer = 1 To 2
                nxt = TriContaining(px + ux * (r + 0.0001 * k), py + uy * (r + 0.0001 * k))
                If nxt >= 0 AndAlso nxt <> ti Then Exit For
            Next
            If nxt < 0 OrElse nxt = ti Then Exit While
            ti = nxt
        End While
        rs.Sort()
        Return rs
    End Function

    ''' <summary>缓存每个三角形的平面系数 z=p·x+q·y+r（近竖直面标为无效），供多次求交复用。</summary>
    Friend planeValid As Boolean(), planeP As Double(), planeQ As Double(), planeR As Double()
    Private planeReady As Boolean = False

    Friend Sub EnsureTinPlanes()
        If planeReady Then Return
        Try
            IO.File.AppendAllText("C:\Users\XD\Documents\deepseek-harness\default-workspace\bsadv_trace.txt",
                                  DateTime.Now.ToString("HH:mm:ss.fff") & " EnsureTinPlanes start n=" & Triangles.Count & vbLf)
        Catch
        End Try
        Dim n As Integer = Triangles.Count
        ReDim planeValid(n - 1) : ReDim planeP(n - 1) : ReDim planeQ(n - 1) : ReDim planeR(n - 1)
        For ti As Integer = 0 To n - 1
            Dim tr As TerrainTriangle = Triangles(ti)
            If tr.I < 0 OrElse tr.J < 0 OrElse tr.K < 0 Then Continue For
            If tr.I >= Points.Count OrElse tr.J >= Points.Count OrElse tr.K >= Points.Count Then Continue For
            Dim a As TerrainPoint = Points(tr.I), b As TerrainPoint = Points(tr.J), c As TerrainPoint = Points(tr.K)
            Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
            Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
            Dim nx As Double = uy * vz - uz * vy
            Dim ny As Double = uz * vx - ux * vz
            Dim nz As Double = ux * vy - uy * vx
            Dim n2 As Double = nx * nx + ny * ny + nz * nz
            If n2 <= 1.0E-12 Then Continue For
            If Math.Abs(nz) / Math.Sqrt(n2) < 0.02 Then Continue For
            Dim p As Double = -nx / nz, q As Double = -ny / nz
            planeP(ti) = p : planeQ(ti) = q : planeR(ti) = a.Z - p * a.X - q * a.Y
            planeValid(ti) = True
        Next
        planeReady = True
        Try
            IO.File.AppendAllText("C:\Users\XD\Documents\deepseek-harness\default-workspace\bsadv_trace.txt",
                                  DateTime.Now.ToString("HH:mm:ss.fff") & " EnsureTinPlanes done" & vbLf)
        Catch
        End Try
    End Sub

    ''' <summary>取与给定平面包围盒重叠的模型网格桶内候选三角形（含桶取整邻域，保证不漏）。</summary>
    Friend Sub CollectBoxCandidates(minX As Double, maxX As Double, minY As Double, maxY As Double,
                                   seen As HashSet(Of Integer), dst As List(Of Integer))
        EnsureIndex()
        If Triangles.Count = 0 Then Return
        If grid Is Nothing Then
            For ti As Integer = 0 To Triangles.Count - 1
                dst.Add(ti)
            Next
            Return
        End If
        If maxX < gMinX OrElse minX > gMaxX OrElse maxY < gMinY OrElse minY > gMaxY Then Return
        Dim spanX As Double = gMaxX - gMinX, spanY As Double = gMaxY - gMinY
        Dim ix0 As Integer = 0, ix1 As Integer = 0, iy0 As Integer = 0, iy1 As Integer = 0
        If spanX > 1.0E-9 Then
            ix0 = Math.Min(gridN - 1, Math.Max(0, CInt(Math.Floor((minX - gMinX) / spanX * gridN))))
            ix1 = Math.Min(gridN - 1, Math.Max(0, CInt(Math.Floor((maxX - gMinX) / spanX * gridN))))
        End If
        If spanY > 1.0E-9 Then
            iy0 = Math.Min(gridN - 1, Math.Max(0, CInt(Math.Floor((minY - gMinY) / spanY * gridN))))
            iy1 = Math.Min(gridN - 1, Math.Max(0, CInt(Math.Floor((maxY - gMinY) / spanY * gridN))))
        End If
        For gx As Integer = Math.Max(0, ix0 - 1) To Math.Min(gridN - 1, ix1 + 1)
            Dim rowBase As Integer = gx * gridN
            For gy As Integer = Math.Max(0, iy0 - 1) To Math.Min(gridN - 1, iy1 + 1)
                Dim bucket As List(Of Integer) = Nothing
                If Not grid.TryGetValue(rowBase + gy, bucket) Then Continue For
                For Each ti As Integer In bucket
                    If seen.Add(ti) Then dst.Add(ti)
                Next
            Next
        Next
    End Sub

    ''' <summary>
    ''' 三维直线（起点 p、方向 d，XY 方向为单位向量）与地形三角面的第一个交点参数 s（s≥0）。
    ''' 沿模型已建好的平面网格逐格前进，只测射线穿过的网格桶内三角形，结果与全表扫描一致。
    ''' </summary>
    Public Function FirstRayHit(px As Double, py As Double, pz As Double,
                                dx As Double, dy As Double, dz As Double,
                                ByRef hitS As Double) As Boolean
        hitS = 0.0
        If Triangles.Count = 0 OrElse Points.Count = 0 Then Return False
        EnsureIndex()
        Dim spanX As Double = gMaxX - gMinX, spanY As Double = gMaxY - gMinY
        Dim dl As Double = Math.Sqrt(dx * dx + dy * dy)
        If spanX <= 1.0E-9 OrElse spanY <= 1.0E-9 OrElse dl <= 1.0E-12 OrElse grid Is Nothing Then
            Return FirstRayHitFull(px, py, pz, dx, dy, dz, hitS)
        End If
        Dim tEnter As Double = 0.0, tExit As Double = Double.MaxValue
        If dx > 1.0E-15 OrElse dx < -1.0E-15 Then
            Dim ta As Double = (gMinX - px) / dx, tb As Double = (gMaxX - px) / dx
            If ta > tb Then
                Dim q As Double = ta : ta = tb : tb = q
            End If
            tEnter = Math.Max(tEnter, ta) : tExit = Math.Min(tExit, tb)
        ElseIf px < gMinX OrElse px > gMaxX Then
            Return False
        End If
        If dy > 1.0E-15 OrElse dy < -1.0E-15 Then
            Dim ta As Double = (gMinY - py) / dy, tb As Double = (gMaxY - py) / dy
            If ta > tb Then
                Dim q As Double = ta : ta = tb : tb = q
            End If
            tEnter = Math.Max(tEnter, ta) : tExit = Math.Min(tExit, tb)
        ElseIf py < gMinY OrElse py > gMaxY Then
            Return False
        End If
        If tExit < tEnter OrElse tExit < 0.0 Then Return False
        Dim cellW As Double = spanX / gridN, cellH As Double = spanY / gridN
        Dim t As Double = Math.Max(0.0, tEnter)
        Dim ix As Integer = Math.Min(gridN - 1, Math.Max(0, CInt(Math.Floor((px + dx * t - gMinX) / cellW))))
        Dim iy As Integer = Math.Min(gridN - 1, Math.Max(0, CInt(Math.Floor((py + dy * t - gMinY) / cellH))))
        Dim stepX As Integer = If(dx > 0.0, 1, If(dx < 0.0, -1, 0))
        Dim stepY As Integer = If(dy > 0.0, 1, If(dy < 0.0, -1, 0))
        Dim tMaxX As Double = Double.MaxValue, tDelX As Double = Double.MaxValue
        If stepX > 0 Then
            tMaxX = (gMinX + (ix + 1) * cellW - px) / dx : tDelX = cellW / dx
        ElseIf stepX < 0 Then
            tMaxX = (gMinX + ix * cellW - px) / dx : tDelX = cellW / -dx
        End If
        Dim tMaxY As Double = Double.MaxValue, tDelY As Double = Double.MaxValue
        If stepY > 0 Then
            tMaxY = (gMinY + (iy + 1) * cellH - py) / dy : tDelY = cellH / dy
        ElseIf stepY < 0 Then
            tMaxY = (gMinY + iy * cellH - py) / dy : tDelY = cellH / -dy
        End If

        Dim seen As New HashSet(Of Integer)()
        Dim best As Double = Double.MaxValue
        Dim guard As Integer = 0
        Do While guard < 100000
            guard += 1
            For gx As Integer = Math.Max(0, ix - 1) To Math.Min(gridN - 1, ix + 1)
                For gy As Integer = Math.Max(0, iy - 1) To Math.Min(gridN - 1, iy + 1)
                    Dim bucket As List(Of Integer) = Nothing
                    If Not grid.TryGetValue(gx * gridN + gy, bucket) Then Continue For
                    For Each ti As Integer In bucket
                        If Not seen.Add(ti) Then Continue For
                        Dim tr As TerrainTriangle = Triangles(ti)
                        If tr.I < 0 OrElse tr.J < 0 OrElse tr.K < 0 Then Continue For
                        If tr.I >= Points.Count OrElse tr.J >= Points.Count OrElse tr.K >= Points.Count Then Continue For
                        Dim s As Double = 0.0
                        If RayTriHit(tr, px, py, pz, dx, dy, dz, s) AndAlso s >= -1.0E-7 AndAlso s < best Then best = s
                    Next
                Next
            Next
            Dim tStep As Double = Math.Min(tMaxX, tMaxY)
            If tStep > tExit + 1.0E-9 OrElse tStep = Double.MaxValue Then Exit Do
            If best < Double.MaxValue AndAlso tStep > best Then Exit Do
            If tMaxX <= tMaxY Then
                ix += stepX : tMaxX += tDelX
                If tMaxY = tMaxX - tDelX Then
                    iy += stepY : tMaxY += tDelY
                End If
            Else
                iy += stepY : tMaxY += tDelY
            End If
            If ix < 0 OrElse ix >= gridN OrElse iy < 0 OrElse iy >= gridN Then Exit Do
        Loop
        If best = Double.MaxValue Then Return False
        hitS = Math.Max(0.0, best)
        Return True
    End Function

    Private Function FirstRayHitFull(px As Double, py As Double, pz As Double,
                                     dx As Double, dy As Double, dz As Double,
                                     ByRef hitS As Double) As Boolean
        Dim best As Double = Double.MaxValue
        For ti As Integer = 0 To Triangles.Count - 1
            Dim tr As TerrainTriangle = Triangles(ti)
            If tr.I < 0 OrElse tr.J < 0 OrElse tr.K < 0 Then Continue For
            If tr.I >= Points.Count OrElse tr.J >= Points.Count OrElse tr.K >= Points.Count Then Continue For
            Dim s As Double = 0.0
            If RayTriHit(tr, px, py, pz, dx, dy, dz, s) AndAlso s >= -1.0E-7 AndAlso s < best Then best = s
        Next
        If best = Double.MaxValue Then Return False
        hitS = Math.Max(0.0, best)
        Return True
    End Function

    ''' <summary>三维直线与单个地形三角所在平面的交点参数 s，并校验交点 XY 落在三角形内。</summary>
    Private Function RayTriHit(tr As TerrainTriangle, px As Double, py As Double, pz As Double,
                                      dx As Double, dy As Double, dz As Double, ByRef s As Double) As Boolean
        Dim a As TerrainPoint = Points(tr.I), b As TerrainPoint = Points(tr.J), c As TerrainPoint = Points(tr.K)
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim nx As Double = uy * vz - uz * vy
        Dim ny As Double = uz * vx - ux * vz
        Dim nz As Double = ux * vy - uy * vx
        If Math.Abs(nx) < 1.0E-14 AndAlso Math.Abs(ny) < 1.0E-14 AndAlso Math.Abs(nz) < 1.0E-14 Then Return False
        Dim denom As Double = nx * dx + ny * dy + nz * dz
        If Math.Abs(denom) < 1.0E-14 Then Return False
        s = (nx * (a.X - px) + ny * (a.Y - py) + nz * (a.Z - pz)) / denom
        Dim qx As Double = px + dx * s, qy As Double = py + dy * s
        Dim det As Double = ux * vy - uy * vx
        If Math.Abs(det) < 1.0E-14 Then Return False
        Dim qpx As Double = qx - a.X, qpy As Double = qy - a.Y
        Dim w1 As Double = (qpx * vy - vx * qpy) / det
        Dim w2 As Double = (ux * qpy - qpx * uy) / det
        If w1 < -1.0E-7 OrElse w2 < -1.0E-7 OrElse w1 + w2 > 1.0 + 1.0E-7 Then Return False
        Return True
    End Function

    ''' <summary>保存为 .tin 文本文件（UTF-8，不变文化数字格式）。</summary>
    Public Sub SaveTin(path As String)
        Dim lines As New List(Of String)
        lines.Add("# HW Terrain TIN")
        lines.Add("Points=" & Points.Count.ToString(CultureInfo.InvariantCulture))
        lines.Add("Triangles=" & Triangles.Count.ToString(CultureInfo.InvariantCulture))

        For Each p As TerrainPoint In Points
            lines.Add(Fmt(p.X) & " " & Fmt(p.Y) & " " & Fmt(p.Z))
        Next
        For Each t As TerrainTriangle In Triangles
            lines.Add(t.I.ToString(CultureInfo.InvariantCulture) & " " &
                      t.J.ToString(CultureInfo.InvariantCulture) & " " &
                      t.K.ToString(CultureInfo.InvariantCulture))
        Next

        File.WriteAllLines(path, lines, New System.Text.UTF8Encoding(False))
    End Sub

    ''' <summary>从 .tin 文本文件加载；文件不存在或格式错误时返回 Nothing。流式逐行读取，按头部计数预分配容量，避免大文件全量读入造成的峰值内存与 List 反复扩容。</summary>
    Public Shared Function LoadTin(path As String) As TerrainModel
        If Not File.Exists(path) Then Return Nothing
        Dim fi As New FileInfo(path)
        Dim cacheLen As Long = fi.Length
        Dim cacheTicks As Long = fi.LastWriteTimeUtc.Ticks
        Dim cached As TerrainModel = TryLoadTinCache(path, cacheLen, cacheTicks)
        If cached IsNot Nothing Then Return cached

        Dim model As New TerrainModel()
        model.SourcePath = path
        Dim pointCount As Integer = -1
        Dim triangleCount As Integer = -1
        Dim section As Integer = 0 ' 0=头, 1=点, 2=三角形

        Using sr As New StreamReader(path, New System.Text.UTF8Encoding(False))
            Dim line As String
            Do
                line = sr.ReadLine()
                If line Is Nothing Then Exit Do
                line = line.Trim()
                If line.Length = 0 OrElse line.StartsWith("#") Then Continue Do

                If line.StartsWith("Points=", StringComparison.OrdinalIgnoreCase) Then
                    Integer.TryParse(line.Substring(7), NumberStyles.Integer, CultureInfo.InvariantCulture, pointCount)
                    If pointCount > 0 Then model.Points.Capacity = pointCount
                    Continue Do
                End If
                If line.StartsWith("Triangles=", StringComparison.OrdinalIgnoreCase) Then
                    Integer.TryParse(line.Substring(10), NumberStyles.Integer, CultureInfo.InvariantCulture, triangleCount)
                    If triangleCount > 0 Then model.Triangles.Capacity = triangleCount
                    Continue Do
                End If

                Dim parts As String() = line.Split(New Char() {" "c}, StringSplitOptions.RemoveEmptyEntries)

                If section = 0 Then section = 1

                If section = 1 Then
                    If parts.Length >= 3 Then
                        Dim x As Double, y As Double, z As Double
                        If Double.TryParse(parts(0), NumberStyles.Any, CultureInfo.InvariantCulture, x) AndAlso
                           Double.TryParse(parts(1), NumberStyles.Any, CultureInfo.InvariantCulture, y) AndAlso
                           Double.TryParse(parts(2), NumberStyles.Any, CultureInfo.InvariantCulture, z) Then
                            model.AddPoint(x, y, z)
                        End If
                    End If
                    If pointCount >= 0 AndAlso model.PointCount >= pointCount Then section = 2
                Else
                    If parts.Length = 3 Then
                        Dim i As Integer, j As Integer, k As Integer
                        If Integer.TryParse(parts(0), NumberStyles.Integer, CultureInfo.InvariantCulture, i) AndAlso
                           Integer.TryParse(parts(1), NumberStyles.Integer, CultureInfo.InvariantCulture, j) AndAlso
                           Integer.TryParse(parts(2), NumberStyles.Integer, CultureInfo.InvariantCulture, k) Then
                            model.AddTriangle(i, j, k)
                        End If
                    End If
                End If
            Loop
        End Using

        If model.PointCount = 0 Then Return Nothing
        TrySaveTinCache(path, model, cacheLen, cacheTicks)
        Return model
    End Function

    ' ===== 数模二进制缓存：文本 .tin 首次解析后缓存到本机临时目录，后续会话直接按原值读取 =====
    Private Const CACHE_MAGIC As Integer = &H48575431
    Private Const CACHE_VERSION As Integer = 1
    Private Const CACHE_HEADER As Integer = 32

    Private Shared Function TinCachePath(srcPath As String) As String
        Dim dir As String = Path.Combine(Path.GetTempPath(), "HW_TinCache")
        Directory.CreateDirectory(dir)
        Dim md5 As System.Security.Cryptography.MD5 = System.Security.Cryptography.MD5.Create()
        Dim keyBytes As Byte() = System.Text.Encoding.UTF8.GetBytes(srcPath.ToLowerInvariant())
        Dim key As String = BitConverter.ToString(md5.ComputeHash(keyBytes)).Replace("-", "")
        md5.Dispose()
        Return Path.Combine(dir, key & ".bin")
    End Function

    Private Shared Function TryLoadTinCache(path As String, fileLen As Long, writeTicks As Long) As TerrainModel
        Try
            Dim cpath As String = TinCachePath(path)
            If Not File.Exists(cpath) Then Return Nothing
            Using fs As New FileStream(cpath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.SequentialScan)
                Using br As New BinaryReader(fs, System.Text.Encoding.UTF8)
                    If fs.Length < CACHE_HEADER Then Return Nothing
                    If br.ReadInt32() <> CACHE_MAGIC OrElse br.ReadInt32() <> CACHE_VERSION Then Return Nothing
                    If br.ReadInt64() <> fileLen OrElse br.ReadInt64() <> writeTicks Then Return Nothing
                    Dim np As Integer = br.ReadInt32()
                    Dim nt As Integer = br.ReadInt32()
                    If np < 0 OrElse nt < 0 OrElse fs.Length <> CACHE_HEADER + np * 24 + nt * 12 Then Return Nothing
                    Dim model As New TerrainModel()
                    model.SourcePath = path
                    model.Points.Capacity = np
                    For i As Integer = 1 To np
                        model.Points.Add(New TerrainPoint(br.ReadDouble(), br.ReadDouble(), br.ReadDouble()))
                    Next
                    model.Triangles.Capacity = nt
                    For i As Integer = 1 To nt
                        model.Triangles.Add(New TerrainTriangle(br.ReadInt32(), br.ReadInt32(), br.ReadInt32()))
                    Next
                    Return model
                End Using
            End Using
        Catch
            Return Nothing
        End Try
    End Function

    Private Shared Sub TrySaveTinCache(path As String, model As TerrainModel, fileLen As Long, writeTicks As Long)
        Dim tmp As String = Nothing
        Try
            Dim np As Integer = model.Points.Count
            Dim nt As Integer = model.Triangles.Count
            If np = 0 Then Return
            Dim cpath As String = TinCachePath(path)
            tmp = cpath & "." & Process.GetCurrentProcess().Id.ToString() & ".tmp"
            Using fs As New FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1048576)
                Using bw As New BinaryWriter(fs, System.Text.Encoding.UTF8)
                    bw.Write(CACHE_MAGIC)
                    bw.Write(CACHE_VERSION)
                    bw.Write(fileLen)
                    bw.Write(writeTicks)
                    bw.Write(np)
                    bw.Write(nt)
                    For Each p As TerrainPoint In model.Points
                        bw.Write(p.X) : bw.Write(p.Y) : bw.Write(p.Z)
                    Next
                    For Each t As TerrainTriangle In model.Triangles
                        bw.Write(t.I) : bw.Write(t.J) : bw.Write(t.K)
                    Next
                End Using
            End Using
            File.Copy(tmp, cpath, True)
        Catch
            ' 缓存写入失败不影响正常加载
        Finally
            If Not String.IsNullOrEmpty(tmp) Then
                Try
                    If File.Exists(tmp) Then File.Delete(tmp)
                Catch
                End Try
            End If
        End Try
    End Sub

    Private Shared Function Fmt(v As Double) As String
        Return v.ToString("0.######", CultureInfo.InvariantCulture)
    End Function

End Class
