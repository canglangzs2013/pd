Imports System.Collections.Generic

''' <summary>
''' 设计坡面三角网（hwsec 专用）：与 wfp3dm / 算量同一份数据源 —— BuildQtyChains 加工后的
''' 断面链（凹角截断断面补插角平分线交点虚拟节点）。相邻断面按节点序对齐组成四边形拆两个三角，
''' 节点数不等处尾部扇形补丁封角部（与 ComputeQuantities / AddTailFanTris 同一配对口径）。
''' 坡顶线/马道线/坡口线均为三角形边：剖切线与三角网边求交（GroundBreaksAlongRay），
''' 断点恰好落在特征折点上，无采样步长误差；高程查询走 ElevateAtD 自适应网格邻域加速。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>由断面链构建设计坡面三角网；无可用坡面（有效链不足 2 条）返回 Nothing。</summary>
    Private Function BuildDesignTin(secs As List(Of SlopeSection)) As TerrainModel
        If secs Is Nothing OrElse secs.Count < 2 Then Return Nothing
        Dim chains As List(Of List(Of SecNode)) = BuildQtyChains(secs)
        Dim tin As New TerrainModel()
        ' 点表先行装入：ids(i) 为第 i 条链各节点在全局点表中的索引
        Dim ids As New List(Of Integer())()
        For Each ch As List(Of SecNode) In chains
            Dim arr(CInt(Math.Max(ch.Count - 1, 0))) As Integer
            For j As Integer = 0 To ch.Count - 1
                arr(j) = tin.AddPoint(ch(j).X, ch(j).Y, ch(j).Z)
            Next
            ids.Add(arr)
        Next
        ' 相邻断面配对成四边形拆两个三角（与 ComputeQuantities 同口径：节点序对齐、双链均≥2 节点才配）
        For i As Integer = 0 To secs.Count - 2
            Dim na As List(Of SecNode) = chains(i), nb As List(Of SecNode) = chains(i + 1)
            If na.Count < 2 OrElse nb.Count < 2 Then Continue For
            Dim ia As Integer() = ids(i), ib As Integer() = ids(i + 1)
            Dim nn As Integer = Math.Min(na.Count, nb.Count)
            For k As Integer = 0 To nn - 2
                tin.AddTriangle(ia(k), ia(k + 1), ib(k + 1))
                tin.AddTriangle(ia(k), ib(k + 1), ib(k))
            Next
            ' 尾部扇形补丁：节点数不等时长链剩余段对短链末节点连扇形三角，封住角部
            ' （凹角截断位置不同 / 凸角扇形截断级数不同），绕向与正常配对一致
            If na.Count <> nb.Count Then
                Dim longIds As Integer() = ia, shortEnd As Integer = ib(nb.Count - 1)
                Dim longIsA As Boolean = True
                If nb.Count > na.Count Then
                    longIds = ib : shortEnd = ia(na.Count - 1) : longIsA = False
                End If
                For k As Integer = nn - 1 To longIds.Length - 2
                    If longIsA Then
                        tin.AddTriangle(longIds(k), longIds(k + 1), shortEnd)
                    Else
                        tin.AddTriangle(shortEnd, longIds(k + 1), longIds(k))
                    End If
                Next
            End If
        Next
        If tin.TriangleCount = 0 Then Return Nothing
        Return tin
    End Function

    ''' <summary>
    ''' 剖切线段与设计三角网全部唯一边的交点偏距（升序去重，不含两端 0 与 L——由地面线断点并集补齐）。
    ''' 不走三角形逐步转移（GroundBreaksAlongRay 的 guard&lt;1024 与「探测点落回原三角形即收兵」
    ''' 在边密集的设计面上会中途截断 → 断点缺失 → 稀疏连折线成弯折、坡口处提前断线不接地），
    ''' 直接枚举全部唯一边做二维线段求交：设计面三角网仅数千边，毫秒级，断点一个不少。
    ''' </summary>
    Private Shared Function DesignEdgeBreaks(tin As TerrainModel, px As Double, py As Double,
                                             ux As Double, uy As Double, segLen As Double) As List(Of Double)
        Dim rs As New List(Of Double)()
        If tin Is Nothing OrElse tin.Triangles.Count = 0 OrElse segLen <= CP_TOL Then Return rs
        Dim seen As New HashSet(Of Long)()
        For Each tri As TerrainTriangle In tin.Triangles
            If tri.I < 0 OrElse tri.J < 0 OrElse tri.K < 0 Then Continue For
            Dim v0 As Integer = tri.I, v1 As Integer = tri.J, v2 As Integer = tri.K
            For e As Integer = 0 To 2
                Dim i1 As Integer = v0, i2 As Integer = v1
                If e = 1 Then i1 = v1 : i2 = v2
                If e = 2 Then i1 = v2 : i2 = v0
                Dim key As Long = If(i1 < i2, CLng(i1) << 32 Or CLng(i2), CLng(i2) << 32 Or CLng(i1))
                If Not seen.Add(key) Then Continue For
                Dim pa As TerrainPoint = tin.Points(i1), pb As TerrainPoint = tin.Points(i2)
                Dim ex As Double = pb.X - pa.X, ey As Double = pb.Y - pa.Y
                Dim den As Double = ux * ey - uy * ex
                If Math.Abs(den) < 1.0E-12 Then Continue For
                Dim ox As Double = pa.X - px, oy As Double = pa.Y - py
                Dim r As Double = (ox * ey - oy * ex) / den          ' 剖切线参数
                Dim s As Double = (ox * uy - oy * ux) / den          ' 边参数
                If r > CP_TOL AndAlso r < segLen - CP_TOL AndAlso
                   s >= -1.0E-9 AndAlso s <= 1.0 + 1.0E-9 Then rs.Add(r)
            Next
        Next
        rs.Sort()
        Dim out As New List(Of Double)()
        For Each r As Double In rs
            If out.Count = 0 OrElse r - out(out.Count - 1) > CP_TOL Then out.Add(r)
        Next
        Return out
    End Function

End Class
