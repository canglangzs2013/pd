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

    Private Const Eps As Double = 1.0E-9
    Private Const GRID_N As Integer = 80

    ' 平面网格空间索引：三角形按三顶点落入网格桶，内插时先取候选桶，避免全表扫描。
    Private grid As Dictionary(Of Integer, HashSet(Of Integer))
    Private gMinX As Double, gMaxX As Double, gMinY As Double, gMaxY As Double
    Private indexReady As Boolean = False

    ''' <summary>追加节点，返回节点索引。</summary>
    Public Function AddPoint(x As Double, y As Double, z As Double) As Integer
        Points.Add(New TerrainPoint(x, y, z))
        Return Points.Count - 1
    End Function

    ''' <summary>追加三角形。</summary>
    Public Sub AddTriangle(i As Integer, j As Integer, k As Integer)
        Triangles.Add(New TerrainTriangle(i, j, k))
    End Sub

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
        Do
            result.Add(Points(curr))
            Dim nextV = -1
            For Each v As Integer In adj(curr)
                If v <> prev Then
                    nextV = v
                    Exit For
                End If
            Next
            If nextV = -1 Then Exit Do
            prev = curr
            curr = nextV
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
        list.Add(b)
    End Sub

    ''' <summary>
    ''' 按平面坐标内插高程：定位包含该点的三角形，用重心坐标加权三节点高程。
    ''' 点落在数模范围外（无包含三角形）时返回 Nothing。
    ''' </summary>
    Public Function ElevateAt(x As Decimal, y As Decimal) As Decimal?
        Dim px As Double = CDbl(x)
        Dim py As Double = CDbl(y)

        EnsureIndex()
        If grid IsNot Nothing Then
            For Each ti As Integer In CandidateTris(px, py)
                Dim z As Decimal? = TestTri(ti, px, py)
                If z.HasValue Then Return z
            Next
            Return Nothing
        End If

        For ti As Integer = 0 To Triangles.Count - 1
            Dim z As Decimal? = TestTri(ti, px, py)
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
        For ti As Integer = 0 To Triangles.Count - 1
            Dim t As TerrainTriangle = Triangles(ti)
            For Each idx As Integer In New Integer() {t.I, t.J, t.K}
                If idx < 0 OrElse idx >= Points.Count Then Continue For
                Dim px As Double = Points(idx).X, py As Double = Points(idx).Y
                Dim key As Integer = BucketKey(px, py)
                Dim bucket As HashSet(Of Integer) = Nothing
                If Not grid.TryGetValue(key, bucket) Then
                    bucket = New HashSet(Of Integer)()
                    grid(key) = bucket
                End If
                bucket.Add(ti)
            Next
        Next
        indexReady = True
    End Sub

    ''' <summary>取查询点所在网格桶及周围一圈桶内的候选三角形。</summary>
    Private Function CandidateTris(px As Double, py As Double) As List(Of Integer)
        Dim result As New HashSet(Of Integer)()
        Dim ix As Integer = BucketIndex(px, gMinX, gMaxX)
        Dim iy As Integer = BucketIndex(py, gMinY, gMaxY)
        For dx As Integer = -1 To 1
            For dy As Integer = -1 To 1
                Dim nx As Integer = ix + dx, ny As Integer = iy + dy
                If nx < 0 OrElse nx >= GRID_N OrElse ny < 0 OrElse ny >= GRID_N Then Continue For
                Dim bucket As HashSet(Of Integer) = Nothing
                If grid.TryGetValue(nx * GRID_N + ny, bucket) Then
                    For Each ti As Integer In bucket
                        result.Add(ti)
                    Next
                End If
            Next
        Next
        Return New List(Of Integer)(result)
    End Function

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
            Return CDec(z)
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
