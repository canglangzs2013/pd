Imports System.Collections
Imports System.Data
Imports System.Globalization
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports DataTable = System.Data.DataTable
Imports DataColumn = System.Data.DataColumn

''' <summary>
''' 挡墙平面布置（导出 / 桩号匹配 / 布置图）共享助手：表名常量、取表、单元格解析、选线与顶点读取。
''' 数值列一律 Decimal，仅 id / 编号等序号列为 Integer。
''' </summary>
Public Module Module_DqPlan

    Public Const SHEET_PM As String = "挡墙中心线坐标"
    Public Const SHEET_ST As String = "挡墙设计坐标表"
    Public Const SHEET_MARK As String = "挡墙平面桩号表"
    Public Const SHEET_FINAL As String = "挡墙最终成果"
    Public Const SHEET_PROFILE_MARK As String = "挡墙纵断面桩号表"
    Public Const DT_PM As String = "dt_dq_pm"
    Public Const DT_ST As String = "dt_st"
    Public Const DT_MARK As String = "dt_mark"

    ' 分段桩号表「类型」取值
    Public Const MT_SEG_START As String = "分段起始"
    Public Const MT_SEG_END As String = "分段终止"
    Public Const MT_PLAN As String = "平面转折点"
    Public Const MT_SPLIT As String = "挡墙分割点"

    ''' <summary>按表名（忽略大小写与首尾空白）取表，找不到返回 Nothing。</summary>
    Public Function GetSheet(ds As DataSet, name As String) As DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As DataTable In ds.Tables
            If String.Equals(t.TableName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    ''' <summary>取单元格文本；列名先精确匹配，再按后缀忽略大小写匹配。</summary>
    Public Function Cell(r As DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As DataColumn In r.Table.Columns
                If c.ColumnName.EndsWith(col, StringComparison.OrdinalIgnoreCase) Then
                    idx = c.Ordinal : Exit For
                End If
            Next
        End If
        If idx < 0 OrElse r.IsNull(idx) Then Return ""
        Return r(idx).ToString()
    End Function

    ''' <summary>不变量格式解析 Decimal；失败返回 Nothing。</summary>
    Public Function ToDec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

    ''' <summary>取指定数值列的最后一个有效里程（按表内顺序）。</summary>
    Public Function LastStation(dt As DataTable, col As String) As Decimal?
        If dt Is Nothing Then Return Nothing
        For i As Integer = dt.Rows.Count - 1 To 0 Step -1
            Dim v As Decimal? = ToDec(Cell(dt.Rows(i), col))
            If v.HasValue Then Return v.Value
        Next
        Return Nothing
    End Function

    ''' <summary>单选一条多段线；取消/ESC 返回 False。</summary>
    Public Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>读取多段线顶点（XY 平面）。</summary>
    Public Function ReadVertices(tr As Transaction, id As ObjectId) As List(Of Point2d)
        Dim pts As New List(Of Point2d)()
        Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForRead), Entity)
        Dim pl As Polyline = CType(ent, Polyline)
        For i As Integer = 0 To pl.NumberOfVertices - 1
            Dim p3 As Point3d = pl.GetPoint3dAt(i)
            pts.Add(New Point2d(p3.X, p3.Y))
        Next
        Return pts
    End Function

End Module
