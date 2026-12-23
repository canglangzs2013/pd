Imports System.Collections.Generic
Imports System.Globalization
Imports System.Data

''' <summary>
''' 通用查表线性插值：输入关键字与数据表，按指定列取值列线性插值；
''' 越界取端点，空表/无匹配返回 Nothing。关键字与结果均为 Decimal。
''' </summary>
Public Module InterpHelper

    ''' <summary>通用插值：keyCol 为输入值所在列，valCol 为返回值所在列。</summary>
    Public Function Interp(dt As DataTable, key As Decimal?, keyCol As String, valCol As String) As Decimal?
        If key Is Nothing OrElse dt Is Nothing Then Return Nothing

        Dim pts As New List(Of KV)()
        For Each r As DataRow In dt.Rows
            Dim k As Decimal? = Dec(Cell(r, keyCol))
            Dim v As Decimal? = Dec(Cell(r, valCol))
            If k.HasValue AndAlso v.HasValue Then pts.Add(New KV(k.Value, v.Value))
        Next
        If pts.Count = 0 Then Return Nothing

        pts.Sort(Function(a, b) a.K.CompareTo(b.K))
        Dim c As Decimal = key.Value
        If c <= pts(0).K Then Return pts(0).V
        If c >= pts(pts.Count - 1).K Then Return pts(pts.Count - 1).V

        For i As Integer = 0 To pts.Count - 2
            If c >= pts(i).K AndAlso c <= pts(i + 1).K Then
                If Math.Abs(pts(i + 1).K - pts(i).K) < 1E-9D Then Return pts(i).V
                Dim t As Decimal = (c - pts(i).K) / (pts(i + 1).K - pts(i).K)
                Return pts(i).V + t * (pts(i + 1).V - pts(i).V)
            End If
        Next
        Return Nothing
    End Function

    ''' <summary>常用 x/y 表重载：按 x 查 y。</summary>
    Public Function Interp(dt As DataTable, key As Decimal?) As Decimal?
        Return Interp(dt, key, "x", "y")
    End Function

    Private Function Cell(r As DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As DataColumn In r.Table.Columns
                If c.ColumnName.EndsWith(col, StringComparison.OrdinalIgnoreCase) Then
                    idx = c.Ordinal : Exit For
                End If
            Next
        End If
        If idx < 0 Then Return ""
        Dim v As Object = r(idx)
        If v Is Nothing OrElse v Is System.DBNull.Value Then Return ""
        Return v.ToString()
    End Function

    Private Function Dec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

    Private Structure KV
        Public K As Decimal
        Public V As Decimal
        Public Sub New(k As Decimal, v As Decimal)
            Me.K = k
            Me.V = v
        End Sub
    End Structure

End Module
