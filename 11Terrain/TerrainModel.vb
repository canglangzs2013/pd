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
    Private Const GRID_N As Integer = 80

    ' 平面网格空间索引：三角形按三顶点落入网格桶，内插时先取候选桶，避免全表扫描。
    Private grid As Dictionary(Of Integer, HashSet(Of Integer))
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

        grid = New Dictionary(Of Integer, HashSet(Of Integer))()
        Dim spanX As Double = gMaxX - gMinX, spanY As Double = gMaxY - gMinY
        For ti As Integer = 0 To Triangles.Count - 1
            Dim t As TerrainTriangle = Triangles(ti)
            ' 展开三顶点，避免 For Each + New 数组（184 万三角形 × 一次数组分配）
            AddToBucket(ti, t.I, spanX, spanY)
            AddToBucket(ti, t.J, spanX, spanY)
            AddToBucket(ti, t.K, spanX, spanY)
        Next
        indexReady = True
    End Sub

    ''' <summary>取查询点所在网格桶及周围一圈桶内的候选三角形（复用缓冲，零分配）。</summary>
    Private Function CandidateTris(px As Double, py As Double) As List(Of Integer)
        candSet.Clear()
        Dim ix As Integer = BucketIndex(px, gMinX, gMaxX)
        Dim iy As Integer = BucketIndex(py, gMinY, gMaxY)
        For dx As Integer = -1 To 1
            For dy As Integer = -1 To 1
                Dim nx As Integer = ix + dx, ny As Integer = iy + dy
                If nx < 0 OrElse nx >= GRID_N OrElse ny < 0 OrElse ny >= GRID_N Then Continue For
                Dim bucket As HashSet(Of Integer) = Nothing
                If grid.TryGetValue(nx * GRID_N + ny, bucket) Then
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

    ''' <summary>把三角形 ti 的顶点 idx 落入网格桶（建索引专用，span 预计算避免重复除法）。</summary>
    Private Sub AddToBucket(ti As Integer, idx As Integer, spanX As Double, spanY As Double)
        If idx < 0 OrElse idx >= Points.Count Then Return
        Dim px As Double = Points(idx).X, py As Double = Points(idx).Y
        Dim ix As Integer = 0, iy As Integer = 0
        If spanX > 1.0E-9 Then ix = Math.Min(GRID_N - 1, Math.Max(0, CInt((px - gMinX) / spanX * GRID_N)))
        If spanY > 1.0E-9 Then iy = Math.Min(GRID_N - 1, Math.Max(0, CInt((py - gMinY) / spanY * GRID_N)))
        Dim key As Integer = ix * GRID_N + iy
        Dim bucket As HashSet(Of Integer) = Nothing
        If Not grid.TryGetValue(key, bucket) Then
            bucket = New HashSet(Of Integer)()
            grid(key) = bucket
        End If
        bucket.Add(ti)
    End Sub

    Private Function BucketKey(px As Double, py As Double) As Integer
        Return BucketIndex(px, gMinX, gMaxX) * GRID_N + BucketIndex(py, gMinY, gMaxY)
    End Function

    Private Function BucketIndex(v As Double, lo As Double, hi As Double) As Integer
        Dim span As Double = hi - lo
        If span <= 1.0E-9 Then Return 0
        Return Math.Min(GRID_N - 1, Math.Max(0, CInt((v - lo) / span * GRID_N)))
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
        Return model
    End Function

    Private Shared Function Fmt(v As Double) As String
        Return v.ToString("0.######", CultureInfo.InvariantCulture)
    End Function

End Class
