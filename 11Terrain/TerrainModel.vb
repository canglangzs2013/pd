Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO

''' <summary>地形 TIN 节点（平面坐标 + 高程）。</summary>
Public Structure TerrainPoint
    Public X As Decimal
    Public Y As Decimal
    Public Z As Decimal

    Public Sub New(x As Decimal, y As Decimal, z As Decimal)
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

    ''' <summary>追加节点，返回节点索引。</summary>
    Public Function AddPoint(x As Decimal, y As Decimal, z As Decimal) As Integer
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

    ''' <summary>
    ''' 按平面坐标内插高程：定位包含该点的三角形，用重心坐标加权三节点高程。
    ''' 点落在数模范围外（无包含三角形）时返回 Nothing。
    ''' </summary>
    Public Function ElevateAt(x As Decimal, y As Decimal) As Decimal?
        Dim px As Double = CDbl(x)
        Dim py As Double = CDbl(y)

        For Each tri As TerrainTriangle In Triangles
            If tri.I < 0 OrElse tri.J < 0 OrElse tri.K < 0 Then Continue For
            If tri.I >= Points.Count OrElse tri.J >= Points.Count OrElse tri.K >= Points.Count Then Continue For

            Dim a As TerrainPoint = Points(tri.I)
            Dim b As TerrainPoint = Points(tri.J)
            Dim c As TerrainPoint = Points(tri.K)

            Dim ax As Double = CDbl(a.X), ay As Double = CDbl(a.Y)
            Dim bx As Double = CDbl(b.X), by As Double = CDbl(b.Y)
            Dim cx As Double = CDbl(c.X), cy As Double = CDbl(c.Y)

            Dim v0x As Double = bx - ax, v0y As Double = by - ay
            Dim v1x As Double = cx - ax, v1y As Double = cy - ay
            Dim v2x As Double = px - ax, v2y As Double = py - ay

            Dim d00 As Double = v0x * v0x + v0y * v0y
            Dim d01 As Double = v0x * v1x + v0y * v1y
            Dim d11 As Double = v1x * v1x + v1y * v1y
            Dim d20 As Double = v2x * v0x + v2y * v0y
            Dim d21 As Double = v2x * v1x + v2y * v1y

            Dim denom As Double = d00 * d11 - d01 * d01
            If Math.Abs(denom) < Eps Then Continue For

            Dim v As Double = (d11 * d20 - d01 * d21) / denom
            Dim w As Double = (d00 * d21 - d01 * d20) / denom
            Dim u As Double = 1.0 - v - w

            If u >= -Eps AndAlso v >= -Eps AndAlso w >= -Eps Then
                Dim za As Double = CDbl(a.Z), zb As Double = CDbl(b.Z), zc As Double = CDbl(c.Z)
                Dim z As Double = u * za + v * zb + w * zc
                Return CDec(z)
            End If
        Next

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

    ''' <summary>从 .tin 文本文件加载；文件不存在或格式错误时返回 Nothing。</summary>
    Public Shared Function LoadTin(path As String) As TerrainModel
        If Not File.Exists(path) Then Return Nothing

        Dim model As New TerrainModel()
        Dim pointCount As Integer = -1
        Dim triangleCount As Integer = -1
        Dim section As Integer = 0 ' 0=头, 1=点, 2=三角形

        For Each raw As String In File.ReadAllLines(path, System.Text.Encoding.UTF8)
            Dim line As String = raw.Trim()
            If line.Length = 0 OrElse line.StartsWith("#") Then Continue For

            If line.StartsWith("Points=", StringComparison.OrdinalIgnoreCase) Then
                Integer.TryParse(line.Substring(7), NumberStyles.Integer, CultureInfo.InvariantCulture, pointCount)
                Continue For
            End If
            If line.StartsWith("Triangles=", StringComparison.OrdinalIgnoreCase) Then
                Integer.TryParse(line.Substring(10), NumberStyles.Integer, CultureInfo.InvariantCulture, triangleCount)
                Continue For
            End If

            Dim parts As String() = line.Split(New Char() {" "c}, StringSplitOptions.RemoveEmptyEntries)

            If section = 0 Then
                ' 头部之后先进入点段
                section = 1
            End If

            If section = 1 Then
                If parts.Length >= 3 Then
                    Dim x As Decimal, y As Decimal, z As Decimal
                    If Decimal.TryParse(parts(0), NumberStyles.Any, CultureInfo.InvariantCulture, x) AndAlso
                       Decimal.TryParse(parts(1), NumberStyles.Any, CultureInfo.InvariantCulture, y) AndAlso
                       Decimal.TryParse(parts(2), NumberStyles.Any, CultureInfo.InvariantCulture, z) Then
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
        Next

        If model.PointCount = 0 Then Return Nothing
        Return model
    End Function

    Private Shared Function Fmt(v As Decimal) As String
        Return v.ToString("0.######", CultureInfo.InvariantCulture)
    End Function

End Class
