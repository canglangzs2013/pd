Imports System.Collections.Generic
Imports TriangleNet.Geometry
Imports TriangleNet.Meshing

''' <summary>
''' 基于 TriangleNet 的 Delaunay 三角剖分封装：由离散高程点（含等高线顶点）生成 TIN 数模。
''' 源点高程经节点 Label 回写；剖分失败或节点不足时返回 Nothing。
''' </summary>
Public Module TinBuilder

    ''' <summary>
    ''' 由输入节点构建 TIN 数模。重复平面坐标先合并（保留首次高程），再做约束 Delaunay 剖分。
    ''' </summary>
    Public Function Build(points As IList(Of TerrainPoint)) As TerrainModel
        If points Is Nothing OrElse points.Count < 3 Then Return Nothing

        ' 1. 坐标去重：键 = 平面坐标（保留 4 位小数），避免重合节点导致剖分退化
        Dim unique As New List(Of TerrainPoint)()
        Dim seen As New Dictionary(Of String, Integer)()
        For Each p As TerrainPoint In points
            Dim key As String = FmtKey(p.X) & "," & FmtKey(p.Y)
            Dim idx As Integer
            If seen.TryGetValue(key, idx) Then Continue For
            seen(key) = unique.Count
            unique.Add(p)
        Next

        If unique.Count < 3 Then Return Nothing

        ' 2. 构建三角剖分输入多边形；节点 Label 记录在唯一表中的索引
        Dim poly As New Polygon()
        For i As Integer = 0 To unique.Count - 1
            Dim p As TerrainPoint = unique(i)
            poly.Points.Add(New Vertex(CDbl(p.X), CDbl(p.Y), i))
        Next

        Dim imesh As IMesh
        Try
            imesh = poly.Triangulate()
        Catch ex As System.Exception
            System.Diagnostics.Debug.WriteLine("TriangleNet 剖分失败: " & ex.Message)
            Return Nothing
        End Try
        If imesh Is Nothing Then Return Nothing

        ' 3. 回写唯一节点到数模
        Dim model As New TerrainModel()
        For Each p As TerrainPoint In unique
            model.AddPoint(p.X, p.Y, p.Z)
        Next

        ' 4. 提取三角形：顶点 Label 即唯一表索引
        For Each triObj As Object In imesh.Triangles
            Dim tri As TriangleNet.Topology.Triangle = TryCast(triObj, TriangleNet.Topology.Triangle)
            If tri Is Nothing Then Continue For

            Dim v0 As Vertex = tri.GetVertex(0)
            Dim v1 As Vertex = tri.GetVertex(1)
            Dim v2 As Vertex = tri.GetVertex(2)
            If v0 Is Nothing OrElse v1 Is Nothing OrElse v2 Is Nothing Then Continue For

            Dim i0 As Integer = v0.Label
            Dim i1 As Integer = v1.Label
            Dim i2 As Integer = v2.Label
            If i0 < 0 OrElse i1 < 0 OrElse i2 < 0 Then Continue For
            If i0 = i1 OrElse i1 = i2 OrElse i0 = i2 Then Continue For

            model.AddTriangle(i0, i1, i2)
        Next

        If model.TriangleCount = 0 Then Return Nothing
        Return model
    End Function

    Private Function FmtKey(v As Decimal) As String
        Return Math.Round(v, 4).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)
    End Function

End Module
