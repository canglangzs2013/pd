Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 从当前图纸提取地形原始数据：
'''  - GCD 图层：高程点（点 / 高程属性块 / 高程文字），高程优先取属性或文字数值，回退点 Z；
'''  - DGX 图层：等高线（多段线 / 直线），高程优先取线自带标高(组码38)，其次就近标高标注，回退顶点 Z；
'''    相邻顶点记入约束边。
''' </summary>
Public Module TerrainExtractor

    Private Const LAYER_GCD As String = "GCD"
    Private Const LAYER_DGX As String = "DGX"

    ''' <summary>标签高程超出 GCD 高程包络上下各该余量时判为离群，弃用该标签、回退顶点 Z。</summary>
    Private Const OUTLIER_PAD As Decimal = 50.0D

    ''' <summary>标高标签：位置 + 解析到的高程值。</summary>
    Private Structure ElevLabel
        Public Pos As Point3d
        Public Value As Decimal
    End Structure

    ''' <summary>单条等高线顶点集合；LineElev 为多段线自带标高（DXF 组码 38），无则 Nothing。</summary>
    Private Structure DgxLine
        Public Pts As List(Of Point3d)
        Public LineElev As Double?
    End Structure

    ''' <summary>遍历模型空间，返回提取到的全部地形节点；同时回传等高线约束线段（源点索引对）与两类实体计数。
    ''' lineStep &gt; 0 时等高线按该步长离散插点；buildConstraints=False 时不生成约束边（纯散点构网）。</summary>
    Public Function Extract(db As Database, tr As Transaction,
                             ByRef gcdCount As Integer, ByRef dgxCount As Integer,
                             ByRef constraints As List(Of (Integer, Integer)),
                             Optional lineStep As Double = 0.0,
                             Optional buildConstraints As Boolean = True) As List(Of TerrainPoint)
        Dim pts As New List(Of TerrainPoint)()
        gcdCount = 0
        dgxCount = 0
        constraints = New List(Of (Integer, Integer))()

        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)

        Dim labels As New List(Of ElevLabel)()
        Dim dgxLines As New List(Of DgxLine)()

        For Each entId As ObjectId In btr
            Dim ent As Entity = CType(tr.GetObject(entId, OpenMode.ForRead), Entity)
            Dim layer As String = ent.Layer

            ' 收集标高标签（仅 GCD / DGX 地形图层上的文字与块属性），供等高线就近匹配
            CollectLabel(tr, ent, layer, labels)

            If String.Equals(layer, LAYER_GCD, StringComparison.OrdinalIgnoreCase) Then
                ExtractGcd(tr, ent, pts)
                gcdCount += 1
            ElseIf String.Equals(layer, LAYER_DGX, StringComparison.OrdinalIgnoreCase) Then
                Dim line As New DgxLine()
                line.Pts = ExtractDgxPts(ent)
                line.LineElev = ExtractDgxElevation(ent)
                dgxLines.Add(line)
            End If
        Next

        ' 标签按平面网格分桶，等高线就近匹配时只查邻近桶，避免全图标签 × 顶点双重循环
        Dim labelGrid As Dictionary(Of Integer, List(Of ElevLabel)) = Nothing
        Dim lMinX As Double = 0, lMaxX As Double = 0, lMinY As Double = 0, lMaxY As Double = 0
        BuildLabelGrid(labels, labelGrid, lMinX, lMaxX, lMinY, lMaxY)

        ' 统计 GCD 高程包络：此时 pts 内仅含高程点（等高线尚未加入），作为标签量级校验基准
        Dim gcdMin As Decimal? = Nothing
        Dim gcdMax As Decimal? = Nothing
        If pts.Count > 0 Then
            gcdMin = CDec(pts(0).Z)
            gcdMax = CDec(pts(0).Z)
            For Each tp As TerrainPoint In pts
                Dim zv As Decimal = CDec(tp.Z)
                If zv < gcdMin.Value Then gcdMin = zv
                If zv > gcdMax.Value Then gcdMax = zv
            Next
        End If

        ' 等高线：高程优先级 = 线自带标高(38) > 就近标高标注 > 顶点 Z；相邻顶点记入约束边
        Dim matched As Integer = 0
        For Each line As DgxLine In dgxLines
            Dim labelElev As Decimal? = MatchLineElev(labelGrid, lMinX, lMaxX, lMinY, lMaxY, line.Pts, gcdMin, gcdMax)
            If labelElev.HasValue Then matched += 1
            Dim densePts As List(Of Point3d) = If(lineStep > 1.0E-9, DensifyLine(line.Pts, lineStep), line.Pts)
            Dim startIdx As Integer = pts.Count
            For Each p As Point3d In densePts
                Dim z As Decimal
                If line.LineElev.HasValue Then
                    z = CDec(line.LineElev.Value)
                ElseIf labelElev.HasValue Then
                    z = labelElev.Value
                Else
                    z = CDec(p.Z)
                End If
                pts.Add(New TerrainPoint(p.X, p.Y, CDbl(z)))
            Next
            If buildConstraints Then
                For k As Integer = 0 To densePts.Count - 2
                    constraints.Add((startIdx + k, startIdx + k + 1))
                Next
            End If
            dgxCount += 1
        Next

        Return pts
    End Function

    ''' <summary>提取单个 GCD 高程点。</summary>
    Private Sub ExtractGcd(tr As Transaction, ent As Entity, pts As List(Of TerrainPoint))
        If TypeOf ent Is BlockReference Then
            Dim br As BlockReference = CType(ent, BlockReference)
            Dim elev As Decimal? = ReadAttributeElev(tr, br)
            Dim p As Point3d = br.Position
            Dim z As Decimal = If(elev.HasValue, elev.Value, CDec(p.Z))
            pts.Add(New TerrainPoint(p.X, p.Y, CDbl(z)))
            Return
        End If

        If TypeOf ent Is DBText Then
            Dim txt As DBText = CType(ent, DBText)
            Dim elev As Decimal? = ParseElev(txt.TextString)
            Dim p As Point3d = txt.Position
            Dim z As Decimal = If(elev.HasValue, elev.Value, CDec(p.Z))
            pts.Add(New TerrainPoint(p.X, p.Y, CDbl(z)))
            Return
        End If

        If TypeOf ent Is DBPoint Then
            Dim pt As DBPoint = CType(ent, DBPoint)
            Dim p As Point3d = pt.Position
            pts.Add(New TerrainPoint(p.X, p.Y, p.Z))
        End If
    End Sub

    ''' <summary>提取单条等高线的全部顶点。</summary>
    Private Function ExtractDgxPts(ent As Entity) As List(Of Point3d)
        Dim pts As New List(Of Point3d)()

        If TypeOf ent Is Polyline Then
            Dim pl As Polyline = CType(ent, Polyline)
            For n As Integer = 0 To pl.NumberOfVertices - 1
                pts.Add(pl.GetPoint3dAt(n))
            Next
            Return pts
        End If

        If TypeOf ent Is Line Then
            Dim ln As Line = CType(ent, Line)
            pts.Add(ln.StartPoint)
            pts.Add(ln.EndPoint)
        End If

        Return pts
    End Function

    ''' <summary>沿折线按固定步长线性插值加密；stepSize 无效或顶点不足时原样返回。重合端点由构网层平面去重。</summary>
    Private Function DensifyLine(pts As List(Of Point3d), stepSize As Double) As List(Of Point3d)
        If pts Is Nothing OrElse pts.Count = 0 Then Return pts
        If stepSize <= 1.0E-9 OrElse pts.Count = 1 Then Return pts

        Dim result As New List(Of Point3d)()
        result.Add(pts(0))
        For i As Integer = 0 To pts.Count - 2
            Dim a As Point3d = pts(i)
            Dim b As Point3d = pts(i + 1)
            Dim dx As Double = b.X - a.X
            Dim dy As Double = b.Y - a.Y
            Dim dz As Double = b.Z - a.Z
            Dim L As Double = Math.Sqrt(dx * dx + dy * dy + dz * dz)
            If L < 1.0E-9 Then Continue For
            Dim n As Integer = CInt(Math.Floor(L / stepSize))
            For k As Integer = 1 To n
                Dim t As Double = k * stepSize / L
                result.Add(New Point3d(a.X + dx * t, a.Y + dy * t, a.Z + dz * t))
            Next
            result.Add(b)
        Next
        Return result
    End Function

    ''' <summary>读取多段线自带标高（DXF 组码 38 / Polyline.Elevation）；非多段线或标高为 0 时返回 Nothing。</summary>
    Private Function ExtractDgxElevation(ent As Entity) As Double?
        If TypeOf ent Is Polyline Then
            Dim elev As Double = CType(ent, Polyline).Elevation
            If Not Double.IsNaN(elev) AndAlso Math.Abs(elev) > 1.0E-9 Then Return elev
        End If
        Return Nothing
    End Function

    ''' <summary>收集实体上的标高标签：单行文字、多行文字、块属性。仅收 GCD / DGX 地形图层，
    ''' 其余图层（本工具节点编号、剖面刻度、设计标高注记等）一律不作为高程标签。</summary>
    Private Sub CollectLabel(tr As Transaction, ent As Entity, layer As String, labels As List(Of ElevLabel))
        If Not (String.Equals(layer, LAYER_GCD, StringComparison.OrdinalIgnoreCase) OrElse
                String.Equals(layer, LAYER_DGX, StringComparison.OrdinalIgnoreCase)) Then Return

        If TypeOf ent Is DBText Then
            Dim txt As DBText = CType(ent, DBText)
            Dim elev As Decimal? = ParseElev(txt.TextString)
            If elev.HasValue Then labels.Add(New ElevLabel() With {.Pos = txt.Position, .Value = elev.Value})
            Return
        End If

        If TypeOf ent Is MText Then
            Dim mt As MText = CType(ent, MText)
            Dim elev As Decimal? = ParseElev(mt.Contents)
            If elev.HasValue Then labels.Add(New ElevLabel() With {.Pos = mt.Location, .Value = elev.Value})
            Return
        End If

        If TypeOf ent Is BlockReference Then
            Dim br As BlockReference = CType(ent, BlockReference)
            Dim elev As Decimal? = ReadAttributeElev(tr, br)
            ' 块属性标签位置取块插入点（属性位置由块变换确定，近似用插入点）
            If elev.HasValue Then labels.Add(New ElevLabel() With {.Pos = br.Position, .Value = elev.Value})
        End If
    End Sub

    Private Const LABEL_GRID_N As Integer = 64

    ''' <summary>标高标签按平面坐标分桶，键 = ix*N+iy；空标签时网格保持 Nothing。</summary>
    Private Sub BuildLabelGrid(labels As List(Of ElevLabel),
                               ByRef grid As Dictionary(Of Integer, List(Of ElevLabel)),
                               ByRef minX As Double, ByRef maxX As Double,
                               ByRef minY As Double, ByRef maxY As Double)
        grid = Nothing
        If labels.Count = 0 Then Return

        minX = Double.MaxValue : maxX = Double.MinValue
        minY = Double.MaxValue : maxY = Double.MinValue
        For Each lab As ElevLabel In labels
            If lab.Pos.X < minX Then minX = lab.Pos.X
            If lab.Pos.X > maxX Then maxX = lab.Pos.X
            If lab.Pos.Y < minY Then minY = lab.Pos.Y
            If lab.Pos.Y > maxY Then maxY = lab.Pos.Y
        Next

        grid = New Dictionary(Of Integer, List(Of ElevLabel))()
        For Each lab As ElevLabel In labels
            Dim key As Integer = LabelBucketKey(lab.Pos.X, lab.Pos.Y, minX, maxX, minY, maxY)
            Dim bucket As List(Of ElevLabel) = Nothing
            If Not grid.TryGetValue(key, bucket) Then
                bucket = New List(Of ElevLabel)()
                grid(key) = bucket
            End If
            bucket.Add(lab)
        Next
    End Sub

    ''' <summary>在标签网格邻近 3×3 桶内找离折线最近的标签；平方距离比较，不开方。
    ''' 候选标签高程超出 GCD 高程包络（含 OUTLIER_PAD 余量）时判为离群跳过，避免编号等小整数污染等高线。</summary>
    Private Function MatchLineElev(grid As Dictionary(Of Integer, List(Of ElevLabel)),
                                   minX As Double, maxX As Double, minY As Double, maxY As Double,
                                   pts As List(Of Point3d), gcdMin As Decimal?, gcdMax As Decimal?) As Decimal?
        If grid Is Nothing OrElse pts.Count = 0 Then Return Nothing

        Dim best As Decimal? = Nothing
        Dim bestSq As Double = Double.MaxValue
        Dim spanX As Double = maxX - minX
        Dim spanY As Double = maxY - minY
        Dim hasRange As Boolean = gcdMin.HasValue AndAlso gcdMax.HasValue
        Dim lo As Decimal = If(hasRange, gcdMin.Value - OUTLIER_PAD, Decimal.Zero)
        Dim hi As Decimal = If(hasRange, gcdMax.Value + OUTLIER_PAD, Decimal.Zero)

        For Each p As Point3d In pts
            Dim ix As Integer = LabelBucketIndex(p.X, minX, spanX)
            Dim iy As Integer = LabelBucketIndex(p.Y, minY, spanY)
            For dx As Integer = -1 To 1
                For dy As Integer = -1 To 1
                    Dim nx As Integer = ix + dx, ny As Integer = iy + dy
                    If nx < 0 OrElse nx >= LABEL_GRID_N OrElse ny < 0 OrElse ny >= LABEL_GRID_N Then Continue For
                    Dim bucket As List(Of ElevLabel) = Nothing
                    If Not grid.TryGetValue(nx * LABEL_GRID_N + ny, bucket) Then Continue For
                    For Each lab As ElevLabel In bucket
                        If hasRange AndAlso (lab.Value < lo OrElse lab.Value > hi) Then Continue For
                        Dim ddx As Double = lab.Pos.X - p.X
                        Dim ddy As Double = lab.Pos.Y - p.Y
                        Dim d2 As Double = ddx * ddx + ddy * ddy
                        If d2 < bestSq Then
                            bestSq = d2
                            best = lab.Value
                        End If
                    Next
                Next
            Next
        Next
        Return best
    End Function

    Private Function LabelBucketKey(x As Double, y As Double, minX As Double, maxX As Double, minY As Double, maxY As Double) As Integer
        Return LabelBucketIndex(x, minX, maxX - minX) * LABEL_GRID_N + LabelBucketIndex(y, minY, maxY - minY)
    End Function

    Private Function LabelBucketIndex(v As Double, lo As Double, span As Double) As Integer
        If span <= 1.0E-9 Then Return 0
        Return Math.Min(LABEL_GRID_N - 1, Math.Max(0, CInt((v - lo) / span * LABEL_GRID_N)))
    End Function

    ''' <summary>读取块参照属性集合中的第一个可解析数值作为高程。</summary>
    Private Function ReadAttributeElev(tr As Transaction, br As BlockReference) As Decimal?
        If br.AttributeCollection Is Nothing Then Return Nothing
        For Each attId As ObjectId In br.AttributeCollection
            Dim att As AttributeReference = TryCast(tr.GetObject(attId, OpenMode.ForRead), AttributeReference)
            If att IsNot Nothing Then
                Dim elev As Decimal? = ParseElev(att.TextString)
                If elev.HasValue Then Return elev
            End If
        Next
        Return Nothing
    End Function

    ''' <summary>解析字符串为高程数值；去除逗号与空白，失败返回 Nothing。</summary>
    Private Function ParseElev(s As String) As Decimal?
        If String.IsNullOrWhiteSpace(s) Then Return Nothing
        Dim cleaned As String = s.Trim().Replace(",", "").Replace("，", "")
        Dim v As Decimal
        If Decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

End Module
