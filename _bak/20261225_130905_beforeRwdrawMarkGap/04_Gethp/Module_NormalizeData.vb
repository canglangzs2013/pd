Imports ZwSoft.ZwCAD.EditorInput

Module Module_NormalizeData
    ''' <summary>
    ''' 按滑动方向排序条块行：从右往左滑动（默认）= x 降序（后缘在右），从左往右滑动 = x 升序（后缘在左）。
    ''' </summary>
    Public Function SortBySlideDirection(dt As DataTable, slideLeftToRight As Boolean) As DataTable
        Dim dv As New DataView(dt)
        dv.Sort = If(slideLeftToRight, "x ASC", "x DESC")
        Return dv.ToTable()
    End Function

    ''' <summary>
    ''' 按滑动方向排序；若首末条块滑面高程与所选方向相反（坡降方向对不上），询问是否自动按相反方向排序。
    ''' </summary>
    Public Function SortLandslideSlices(ed As Editor, dt As DataTable, slideLeftToRight As Boolean) As DataTable
        Dim sorted As DataTable = SortBySlideDirection(dt, slideLeftToRight)
        If sorted.Rows.Count < 2 Then Return sorted
        If CDbl(sorted.Rows(0)("y1")) < CDbl(sorted.Rows(sorted.Rows.Count - 1)("y1")) Then
            If PromptHelper.GetBinaryChoice(ed, "所选滑动方向与坡降（首末条块滑面高程）相反，是否自动按相反方向排序",
                                            "自动纠正", "仍按所选方向") Then
                sorted = SortBySlideDirection(dt, Not slideLeftToRight)
            End If
        End If
        Return sorted
    End Function

    Public Function NormalizeData(dt As DataTable) As DataTable
        If dt Is Nothing OrElse dt.Rows.Count = 0 Then
            Return dt
        End If

        ' 创建新DataTable保留原始结构
        Dim normalizedDt As DataTable = dt.Clone()

        ' 计算最小值
        Dim minX As Double = dt.AsEnumerable().Min(Function(r) r.Field(Of Double)("X"))

        ' Y1、Y2、YW使用同一个最小值（三列中的最小值）
        Dim minY1 As Double = dt.AsEnumerable().Min(Function(r) r.Field(Of Double)("Y1"))
        Dim minY2 As Double = dt.AsEnumerable().Min(Function(r) r.Field(Of Double)("Y2"))
        Dim minYw As Double = dt.AsEnumerable().Min(Function(r) r.Field(Of Double)("YW"))
        Dim minY As Double = Math.Min(minY1, Math.Min(minY2, minYw)) ' 取三者的最小值

        ' 标准化数据
        Dim num_temp As Integer = 0
        For Each row As DataRow In dt.Rows

            Dim newRow As DataRow = normalizedDt.NewRow()
            'newRow("ID") = row.Field(Of String)("ID")
            newRow("X") = row.Field(Of Double)("X") - minX
            newRow("Y1") = row.Field(Of Double)("Y1") - minY
            newRow("Y2") = row.Field(Of Double)("Y2") - minY
            newRow("YW") = row.Field(Of Double)("YW") - minY

            If row.IsNull("ID") OrElse String.IsNullOrEmpty(row.Field(Of String)("ID")) Then
                newRow("ID") = num_temp
            ElseIf row.Field(Of String)("ID").ToString.Contains("*") = True Then
                newRow("ID") = num_temp.ToString & "*"
            Else
                newRow("ID") = num_temp
            End If
            num_temp = num_temp + 1 '第一条线从0而不是1开始标
            normalizedDt.Rows.Add(newRow)
        Next

        Return normalizedDt
    End Function
End Module
