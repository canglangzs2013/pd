Imports System.Collections.Generic

''' <summary>
''' 设计坡面三角网（直纹面）：按断面序逐格配对建网，不做 Delaunay（坡面是各断面坡率扫出的直纹面，
''' 只有按节点对应关系配对才与放坡、网格转实体一致）。
''' 容器复用 TerrainModel（网格桶索引 + ElevateAtD），建好后即可随时按 (x,y) 查设计高程；
''' 数据源与 wfp3dm 同一个 BuildQtyChains（凹角虚拟角平分线交点只在那里补），所以两处设计面完全一致。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>
    ''' 由断面链（BuildQtyChains 结果）建设计坡面三角网，返回 TerrainModel（点/三角形/查高程一体）。
    ''' 断面链不足 2 条或全部退化时返回 Nothing。
    ''' </summary>
    Private Shared Function BuildDesignSurface(chains As List(Of List(Of SecNode))) As TerrainModel
        If chains Is Nothing OrElse chains.Count < 2 Then Return Nothing
        Dim m As New TerrainModel()

        ' 节点全部进点表（同一坐标不去重：退化三角形在下面按投影面积过滤）
        Dim ids As New List(Of List(Of Integer))()
        For Each ch As List(Of SecNode) In chains
            Dim one As New List(Of Integer)()
            For Each n As SecNode In ch
                one.Add(m.AddPoint(n.X, n.Y, n.Z))
            Next
            ids.Add(one)
        Next

        For i As Integer = 0 To chains.Count - 2
            Dim pa As List(Of Integer()) = PairNodes(chains(i), ids(i), chains(i + 1), ids(i + 1))
            For k As Integer = 0 To pa.Count - 2
                AddDesignTri(m, pa(k)(0), pa(k + 1)(0), pa(k + 1)(1))
                AddDesignTri(m, pa(k)(0), pa(k + 1)(1), pa(k)(1))
            Next
        Next

        If m.Triangles.Count = 0 Then Return Nothing
        Return m
    End Function

    ''' <summary>
    ''' 相邻两断面的节点配对（返回 (A 点索引, B 点索引) 序列）：先设计点必配，再按「等级 + 性质 + 分段号」
    ''' 逐个对应 —— 某级在某条断面缺失（坡口先交地、凹角截断位置不同）时扇接到对侧当前节点，
    ''' 一侧面走完后把另一面的尾巴继续扇接到它的末节点，保证不丢面、不跳级。
    ''' </summary>
    Private Shared Function PairNodes(na As List(Of SecNode), ia As List(Of Integer),
                                      nb As List(Of SecNode), ib As List(Of Integer)) As List(Of Integer())
        Dim pairs As New List(Of Integer())()
        If na.Count = 0 OrElse nb.Count = 0 Then Return pairs
        pairs.Add(New Integer() {ia(0), ib(0)})       ' 设计点（两侧同名同级，必配）
        Dim jb As Integer = 1
        For ka As Integer = 1 To na.Count - 1
            Dim key As String = NodeKey(na(ka))
            Dim found As Integer = -1
            For k As Integer = jb To nb.Count - 1
                If NodeKey(nb(k)) = key Then found = k : Exit For
            Next
            If found >= 0 Then jb = found + 1 Else found = Math.Min(jb, nb.Count - 1)
            pairs.Add(New Integer() {ia(ka), ib(found)})
        Next
        Dim lastA As Integer = ia(ia.Count - 1)
        For kb As Integer = jb To nb.Count - 1
            pairs.Add(New Integer() {lastA, ib(kb)})
        Next
        Return pairs
    End Function

    ''' <summary>节点配对键：等级 + 性质 + 同段同级特征线分段号。</summary>
    Private Shared Function NodeKey(n As SecNode) As String
        Return n.Level.ToString() & "|" & n.Kind & "|" & n.SegNo.ToString()
    End Function

    ''' <summary>追加三角形：重合/共线（平面投影面积≈0）跳过，避免退化面污染桶索引。</summary>
    Private Shared Sub AddDesignTri(m As TerrainModel, i As Integer, j As Integer, k As Integer)
        If i = j OrElse j = k OrElse i = k Then Return
        Dim pa As TerrainPoint = m.Points(i), pb As TerrainPoint = m.Points(j), pc As TerrainPoint = m.Points(k)
        Dim s As Double = Math.Abs((pb.X - pa.X) * (pc.Y - pa.Y) - (pc.X - pa.X) * (pb.Y - pa.Y))
        If s <= 1.0E-9 Then Return
        m.AddTriangle(i, j, k)
    End Sub

End Class
