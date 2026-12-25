Imports System.Data
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports DataTable = System.Data.DataTable

''' <summary>
''' 通用 DataTable 表格绘制助手：网格线 + 居中文字。
''' 默认文字高度 0.3，复用项目通用文字样式；列宽按单元格文字长度自适应，行高按字高给定。
''' </summary>
Public Module TableHelper

    Private Const PAD_X As Double = 0.15
    Private Const MIN_COL_W As Double = 0.6

    ''' <summary>把 DataTable 绘制成 CAD 表格；origin 为表格左下角。</summary>
    Public Sub DrawDataTable(btr As BlockTableRecord, tr As Transaction, db As Database,
                              dt As DataTable, origin As Point3d,
                              Optional textH As Double = 0.3,
                              Optional layerName As String = Nothing)
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then Return

        Dim cols As Integer = dt.Columns.Count
        Dim rowCount As Integer = dt.Rows.Count + 1

        ' 列宽：取表头与各单元格文字宽度的最大值，两侧留边距
        Dim colW(cols - 1) As Double
        For c As Integer = 0 To cols - 1
            Dim widest As Double = TextWidth(HeaderText(dt.Columns(c)), textH)
            For Each r As DataRow In dt.Rows
                widest = Math.Max(widest, TextWidth(CellText(r, c), textH))
            Next
            colW(c) = Math.Max(MIN_COL_W, widest + 2D * PAD_X)
        Next

        Dim rowH As Double = textH * 1.7
        Dim totalW As Double = colW.Sum()
        Dim totalH As Double = rowH * rowCount

        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr,
            If(String.IsNullOrEmpty(layerName), app_name_simple & "_表格", layerName), 7)
        Dim styleId As ObjectId = TextHelper.EnsureStyle(db, tr)

        ' 竖向网格线
        Dim xs(cols) As Double
        xs(0) = origin.X
        For c As Integer = 1 To cols
            xs(c) = xs(c - 1) + colW(c - 1)
        Next
        For Each xv As Double In xs
            AddLine(btr, tr, layerId, xv, origin.Y, xv, origin.Y + totalH)
        Next

        ' 横向网格线
        Dim ys(rowCount) As Double
        ys(0) = origin.Y
        For r As Integer = 1 To rowCount
            ys(r) = ys(r - 1) + rowH
        Next
        For Each yv As Double In ys
            AddLine(btr, tr, layerId, origin.X, yv, origin.X + totalW, yv)
        Next

        ' 表头文字
        For c As Integer = 0 To cols - 1
            DrawCellText(btr, tr, styleId, layerId, HeaderText(dt.Columns(c)),
                xs(c) + colW(c) / 2D, origin.Y + totalH - rowH / 2D, textH)
        Next

        ' 数据行文字
        For ri As Integer = 0 To dt.Rows.Count - 1
            For c As Integer = 0 To cols - 1
                DrawCellText(btr, tr, styleId, layerId, CellText(dt.Rows(ri), c),
                    xs(c) + colW(c) / 2D, origin.Y + totalH - (ri + 1) * rowH - rowH / 2D, textH)
            Next
        Next
    End Sub

    ''' <summary>估算表格外框尺寸（下标 0=宽、1=高），排版口径与 DrawDataTable 一致；
    ''' 供一次绘制多张表时计算下一张表的位置。</summary>
    Public Function MeasureDataTable(dt As DataTable, Optional textH As Double = 0.3) As Double()
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then Return New Double() {0.0, 0.0}
        Dim w As Double = 0D
        For c As Integer = 0 To dt.Columns.Count - 1
            Dim widest As Double = TextWidth(HeaderText(dt.Columns(c)), textH)
            For Each r As DataRow In dt.Rows
                widest = Math.Max(widest, TextWidth(CellText(r, c), textH))
            Next
            w += Math.Max(MIN_COL_W, widest + 2D * PAD_X)
        Next
        Return New Double() {w, (dt.Rows.Count + 1) * textH * 1.7}
    End Function

    ''' <summary>画一条 0 宽网格线。</summary>
    Private Sub AddLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                        x1 As Double, y1 As Double, x2 As Double, y2 As Double)
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(x1, y1), 0, 0, 0)
        pl.AddVertexAt(1, New Point2d(x2, y2), 0, 0, 0)
        pl.ConstantWidth = 0
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>单元格文字：水平居中、垂直居中。</summary>
    Private Sub DrawCellText(btr As BlockTableRecord, tr As Transaction, styleId As ObjectId,
                             layerId As ObjectId, text As String, cx As Double, cy As Double, textH As Double)
        Dim txt As New DBText()
        txt.TextString = If(String.IsNullOrEmpty(text), "", text)
        txt.Height = textH
        txt.WidthFactor = TextHelper.WidthFactor
        txt.HorizontalMode = TextHorizontalMode.TextCenter
        txt.VerticalMode = TextVerticalMode.TextVerticalMid
        Dim pt As New Point3d(cx, cy, 0)
        txt.Position = pt
        txt.AlignmentPoint = pt
        txt.TextStyleId = styleId
        txt.LayerId = layerId
        btr.AppendEntity(txt)
        tr.AddNewlyCreatedDBObject(txt, True)
    End Sub

    ''' <summary>估算字符串宽度：全角字符按字高 0.9，半角按 0.55。</summary>
    Private Function TextWidth(s As String, h As Double) As Double
        If String.IsNullOrEmpty(s) Then Return 0D
        Dim w As Double = 0D
        For Each ch As Char In s
            If AscW(ch) > 255 Then
                w += h * 0.9
            Else
                w += h * 0.55
            End If
        Next
        Return w
    End Function

    Private Function CellText(r As DataRow, c As Integer) As String
        If r.IsNull(c) Then Return ""
        Return r(c).ToString()
    End Function

    ''' <summary>表头显示名：直接取 Caption（默认等于列名）；重名表头通过 Caption 保留原始显示文字。</summary>
    Private Function HeaderText(col As System.Data.DataColumn) As String
        Return If(col.Caption Is Nothing, col.ColumnName, col.Caption)
    End Function

End Module
