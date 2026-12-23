Imports System.Collections.Generic
Imports TriangleNet.Geometry
Imports TriangleNet.Meshing

''' <summary>
''' 基于 TriangleNet 的 Delaunay 三角剖分封装：由离散高程点（含等高线顶点）生成 TIN 数模。
''' 源点高程经节点 Label 回写；剖分失败或节点不足时返回 Nothing。
''' </summary>
Public Module TinBuilder

    ''' <summary>最近一次构网的错误/提示信息，供命令行回显。</summary>
    Public LastError As String = ""

    ''' <summary>实际加入剖分的约束边数量（去重、去零长之后）。</summary>
    Public InputConstraints As Integer = 0
    ''' <summary>剖分输出网格中保留的约束/边界子段数量。</summary>
    Public OutputSegments As Integer = 0
    ''' <summary>本次是否成功走约束 Delaunay 构网；False 表示已退回纯 Delaunay。</summary>
    Public UsedConstrained As Boolean = False

    ''' <summary>最近一次构网清洗剔除的三角形数量。</summary>
    Public CleanupDroppedTriangles As Integer = 0
    ''' <summary>最近一次构网清洗剔除的节点数量。</summary>
    Public CleanupDroppedPoints As Integer = 0

    ''' <summary>
    ''' 由输入节点构建 TIN 数模。重复平面坐标先合并（保留首次高程），先做约束 Delaunay 剖分；
    ''' constraints 为等高线相邻顶点的源点索引对，作为约束边强制保留。约束构网失败时退回普通 Delaunay。
    ''' </summary>
    Public Function Build(points As IList(Of TerrainPoint), constraints As IList(Of (Integer, Integer))) As TerrainModel
        LastError = ""
        InputConstraints = 0
        OutputSegments = 0
        UsedConstrained = False
        If points Is Nothing OrElse points.Count < 3 Then Return Nothing

        ' 1. 坐标去重：键 = 平面坐标量化值（保留 4 位小数），避免重合节点导致剖分退化。
        '    量化 Long 结构键替代原字符串拼接键：同一量化口径、同一结果，省去字符串分配与比较。
        Dim unique As New List(Of TerrainPoint)()
        Dim seen As New Dictionary(Of PKey, Integer)()
        For Each p As TerrainPoint In points
            Dim key As New PKey() With {.Qx = QuantKey(p.X), .Qy = QuantKey(p.Y)}
            Dim idx As Integer
            If seen.TryGetValue(key, idx) Then Continue For
            seen(key) = unique.Count
            unique.Add(p)
        Next

        If unique.Count < 3 Then Return Nothing

        ' 2. 约束 Delaunay：先带等高线约束边构网
        Dim constrained As New Polygon()
        Dim verts As New List(Of Vertex)()
        For i As Integer = 0 To unique.Count - 1
            Dim p As TerrainPoint = unique(i)
            Dim v As New Vertex(p.X, p.Y, i)
            constrained.Points.Add(v)
            verts.Add(v)
        Next

        If constraints IsNot Nothing Then
            For Each c As (Integer, Integer) In constraints
                Dim ci As Integer = c.Item1
                Dim cj As Integer = c.Item2
                If ci < 0 OrElse ci >= points.Count OrElse cj < 0 OrElse cj >= points.Count Then Continue For
                Dim ki As New PKey() With {.Qx = QuantKey(points(ci).X), .Qy = QuantKey(points(ci).Y)}
                Dim kj As New PKey() With {.Qx = QuantKey(points(cj).X), .Qy = QuantKey(points(cj).Y)}
                Dim ai As Integer, aj As Integer
                If Not seen.TryGetValue(ki, ai) OrElse Not seen.TryGetValue(kj, aj) OrElse ai = aj Then Continue For
                ' 过滤零长度约束段
                Dim pa As TerrainPoint = unique(ai)
                Dim pb As TerrainPoint = unique(aj)
                If Math.Abs(pa.X - pb.X) < 1.0E-9 AndAlso Math.Abs(pa.Y - pb.Y) < 1.0E-9 Then Continue For
                constrained.Add(New Segment(verts(ai), verts(aj)), False)
                InputConstraints += 1
            Next
        End If

        Dim model As TerrainModel = TryTriangulate(constrained, unique)
        If model IsNot Nothing AndAlso model.TriangleCount > 0 Then
            UsedConstrained = True
            Return model
        End If

        ' 3. 约束构网失败：退回普通 Delaunay（纯点集），保证建模不中断
        LastError &= "约束构网未生成有效三角形，已退回普通 Delaunay 构网。"
        Dim plain As New Polygon()
        For i As Integer = 0 To unique.Count - 1
            Dim p As TerrainPoint = unique(i)
            plain.Points.Add(New Vertex(p.X, p.Y, i))
        Next
        model = TryTriangulate(plain, unique)
        Return model
    End Function

    ''' <summary>执行剖分并回写节点/三角形；失败返回 Nothing 并记录异常。</summary>
    Private Function TryTriangulate(poly As Polygon, unique As List(Of TerrainPoint)) As TerrainModel
        Dim imesh As IMesh
        Try
            ' Convex=true：保护凸包边界，避免约束模式下开放约束链被掏空成空网格
            Dim options As New ConstraintOptions()
            options.Convex = True
            imesh = poly.Triangulate(options)
        Catch ex As System.Exception
            LastError &= " 剖分异常: " & ex.Message
            Return Nothing
        End Try
        If imesh Is Nothing Then Return Nothing

        OutputSegments = 0
        For Each segObj As Object In imesh.Segments
            OutputSegments += 1
        Next

        Dim model As New TerrainModel()
        For Each p As TerrainPoint In unique
            model.AddPoint(p.X, p.Y, p.Z)
        Next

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

    ''' <summary>去重键：平面坐标量化值（×10⁴ 取整，= 保留 4 位小数）。两个 Long 字段打包成结构，
    ''' 值类型相等比较走 CLR 快路径，无字符串分配。坐标值×10⁴ 后在 Long 范围内（±10¹¹ 级）无截断。</summary>
    Private Structure PKey
        Public Qx As Long
        Public Qy As Long
    End Structure

    ''' <summary>平面坐标量化为 Long（等效于 Math.Round(v, 4)，再乘 10⁴）。</summary>
    Private Function QuantKey(v As Double) As Long
        Return CLng(Math.Round(v * 10000.0))
    End Function

End Module
