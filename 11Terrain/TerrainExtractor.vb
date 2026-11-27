Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 从当前图纸提取地形原始数据：
'''  - GCD 图层：高程点（点 / 高程属性块 / 高程文字），高程优先取属性或文字数值，回退点 Z；
'''  - DGX 图层：等高线（多段线 / 直线），高程取就近的标高标注（文字 / 块属性），整条线顶点继承该高程；
'''    未匹配到标高标注时回退顶点 Z。
''' </summary>
Public Module TerrainExtractor

    Private Const LAYER_GCD As String = "GCD"
    Private Const LAYER_DGX As String = "DGX"

    ''' <summary>标高标签：位置 + 解析到的高程值。</summary>
    Private Structure ElevLabel
        Public Pos As Point3d
        Public Value As Decimal
    End Structure

    ''' <summary>单条等高线顶点集合。</summary>
    Private Structure DgxLine
        Public Pts As List(Of Point3d)
    End Structure

    ''' <summary>遍历模型空间，返回提取到的全部地形节点；同时回传两类实体计数。</summary>
    Public Function Extract(db As Database, tr As Transaction,
                             ByRef gcdCount As Integer, ByRef dgxCount As Integer) As List(Of TerrainPoint)
        Dim pts As New List(Of TerrainPoint)()
        gcdCount = 0
        dgxCount = 0

        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)

        Dim labels As New List(Of ElevLabel)()
        Dim dgxLines As New List(Of DgxLine)()

        For Each entId As ObjectId In btr
            Dim ent As Entity = CType(tr.GetObject(entId, OpenMode.ForRead), Entity)
            Dim layer As String = ent.Layer

            ' 收集全图标高标签（单行/多行文字、块属性），供等高线就近匹配
            CollectLabel(tr, ent, labels)

            If String.Equals(layer, LAYER_GCD, StringComparison.OrdinalIgnoreCase) Then
                ExtractGcd(tr, ent, pts)
                gcdCount += 1
            ElseIf String.Equals(layer, LAYER_DGX, StringComparison.OrdinalIgnoreCase) Then
                Dim line As New DgxLine()
                line.Pts = ExtractDgxPts(ent)
                dgxLines.Add(line)
            End If
        Next

        ' 等高线：匹配就近标高标注，整条线顶点继承该高程；未匹配回退顶点 Z
        Dim matched As Integer = 0
        For Each line As DgxLine In dgxLines
            Dim lineElev As Decimal? = MatchLineElev(labels, line.Pts)
            If lineElev.HasValue Then matched += 1
            For Each p As Point3d In line.Pts
                Dim z As Decimal = If(lineElev.HasValue, lineElev.Value, CDec(p.Z))
                pts.Add(New TerrainPoint(CDec(p.X), CDec(p.Y), z))
            Next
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
            pts.Add(New TerrainPoint(CDec(p.X), CDec(p.Y), z))
            Return
        End If

        If TypeOf ent Is DBText Then
            Dim txt As DBText = CType(ent, DBText)
            Dim elev As Decimal? = ParseElev(txt.TextString)
            Dim p As Point3d = txt.Position
            Dim z As Decimal = If(elev.HasValue, elev.Value, CDec(p.Z))
            pts.Add(New TerrainPoint(CDec(p.X), CDec(p.Y), z))
            Return
        End If

        If TypeOf ent Is DBPoint Then
            Dim pt As DBPoint = CType(ent, DBPoint)
            Dim p As Point3d = pt.Position
            pts.Add(New TerrainPoint(CDec(p.X), CDec(p.Y), CDec(p.Z)))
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

    ''' <summary>收集实体上的标高标签：单行文字、多行文字、块属性。</summary>
    Private Sub CollectLabel(tr As Transaction, ent As Entity, labels As List(Of ElevLabel))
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

    ''' <summary>对一条等高线，取距离折线最近的标高标签数值；无标签返回 Nothing。</summary>
    Private Function MatchLineElev(labels As List(Of ElevLabel), pts As List(Of Point3d)) As Decimal?
        If labels.Count = 0 OrElse pts.Count = 0 Then Return Nothing

        Dim best As Decimal? = Nothing
        Dim bestDist As Double = Double.MaxValue
        For Each lab As ElevLabel In labels
            For Each p As Point3d In pts
                Dim d As Double = Math.Sqrt((lab.Pos.X - p.X) ^ 2 + (lab.Pos.Y - p.Y) ^ 2)
                If d < bestDist Then
                    bestDist = d
                    best = lab.Value
                End If
            Next
        Next
        Return best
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
