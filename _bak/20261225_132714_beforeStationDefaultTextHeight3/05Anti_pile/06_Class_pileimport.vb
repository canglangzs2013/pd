Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 命令：impz  从数据文件导入桩平面布置
''' 读取 expz 导出的 xlsx（桩坐标 / 桩中心线），按原坐标 X、Y 直接绘制
''' 中心线与各桩块（桩型、截面尺寸、旋转方向取自文件），不做点位干预。
''' </summary>
Public Class Class_pileimport

    Private Const SHEET_PM As String = "桩坐标"
    Private Const SHEET_CENTER As String = "桩中心线"

    <CommandMethod("PIIMP")>
    Public Sub ImportPileLayout()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "从文件导入桩平面布置 impz")

        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = prefix_name & "选择桩平面数据文件（expz 导出）"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim filePath As String = ofd.FileName

            Dim ds As System.Data.DataSet = Read_Xlsx_To_DataSet(filePath)
            Dim dtPm As System.Data.DataTable = GetSheet(ds, SHEET_PM)
            Dim dtCenter As System.Data.DataTable = GetSheet(ds, SHEET_CENTER)
            If dtPm Is Nothing OrElse dtPm.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "桩平面数据文件缺少 桩坐标 工作表或无数据，命令退出。")
                Return
            End If

            ' 统计本次导入内容范围，供绘制完成后居中显示
            Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
            Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
            For Each r As DataRow In dtPm.Rows
                Dim x As Decimal? = ToDec(Cell(r, "X")), y As Decimal? = ToDec(Cell(r, "Y"))
                If x.HasValue AndAlso y.HasValue Then
                    minX = Math.Min(minX, CDbl(x.Value)) : maxX = Math.Max(maxX, CDbl(x.Value))
                    minY = Math.Min(minY, CDbl(y.Value)) : maxY = Math.Max(maxY, CDbl(y.Value))
                End If
            Next
            If dtCenter IsNot Nothing Then
                For Each r As DataRow In dtCenter.Rows
                    Dim x As Decimal? = ToDec(Cell(r, "x")), y As Decimal? = ToDec(Cell(r, "y"))
                    If x.HasValue AndAlso y.HasValue Then
                        minX = Math.Min(minX, CDbl(x.Value)) : maxX = Math.Max(maxX, CDbl(x.Value))
                        minY = Math.Min(minY, CDbl(y.Value)) : maxY = Math.Max(maxY, CDbl(y.Value))
                    End If
                Next
            End If

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                XDataHelper.EnsureRegApp(db, tr, PileData.RegApp)

                ' 中心线（独立图层）
                Dim layerCenter As ObjectId = PileBlockHelper.EnsureCenterLayer(db, tr)
                DrawCenterLine(btr, tr, layerCenter, dtCenter)

                ' 逐桩按文件坐标、转角与截面字段插入
                Dim cnt As Integer = 0
                For Each r As DataRow In dtPm.Rows
                    Dim no As String = Cell(r, "桩编号")
                    Dim x As Decimal? = ToDec(Cell(r, "X"))
                    Dim y As Decimal? = ToDec(Cell(r, "Y"))
                    If String.IsNullOrWhiteSpace(no) OrElse Not x.HasValue OrElse Not y.HasValue Then Continue For

                    Dim angleDeg As Decimal = ToDec(Cell(r, "转角")).GetValueOrDefault(0D)
                    Dim typeText As String = Cell(r, "桩类型")
                    Dim isSquare As Boolean = Not typeText.Contains("圆桩")
                    Dim hgt As Double = CDbl(ToDec(Cell(r, "桩高")).GetValueOrDefault(0D))
                    Dim wid As Double = CDbl(ToDec(Cell(r, "桩宽")).GetValueOrDefault(0D))
                    Dim dia As Double = CDbl(ToDec(Cell(r, "桩直径")).GetValueOrDefault(0D))
                    Dim data As New PileData() With {.TypeId = If(isSquare, 1, 2), .Hgt = hgt, .Wid = wid, .Dia = dia}

                    Dim blockName As String = PileBlockHelper.BuildBlockName(isSquare, hgt, wid, dia)
                    Dim layerId As ObjectId = PileBlockHelper.EnsurePileLayer(
                        db, tr, If(isSquare, PileBlockHelper.LayerSquare, PileBlockHelper.LayerCircle))
                    Dim blockId As ObjectId, attDefId As ObjectId
                    PileBlockHelper.EnsureBlock(db, tr, blockName, isSquare, hgt, wid, dia,
                                                PileBlockHelper.PlanBlockWidth, 1.0, layerId, blockId, attDefId)

                    Dim insPt As New Point3d(CDbl(x.Value), CDbl(y.Value), 0.0)
                    Dim angle As Double = CDbl(angleDeg) * Math.PI / 180.0
                    PileBlockHelper.InsertPile(btr, tr, blockId, attDefId, insPt, angle, no, layerId, data)
                    cnt += 1
                Next

                tr.Commit()
                ed.WriteMessage(vbLf & "导入完成，共插入 " & cnt & " 根桩，中心线 1 条。")
            End Using
            If minX < Double.MaxValue Then
                Dim pad As Double = 3.0
                ViewHelper.ZoomToExtents(ed, New Extents3d(
                    New Point3d(minX - pad, minY - pad, 0),
                    New Point3d(maxX + pad, maxY + pad, 0)), False)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导入出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>按中心线表顶点绘制开放多段线（按 ID 顺序）。</summary>
    Private Sub DrawCenterLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                               dtCenter As System.Data.DataTable)
        If dtCenter Is Nothing Then Return
        Dim pts As New List(Of Point2d)()
        For Each r As DataRow In dtCenter.Rows
            Dim sx As Decimal? = ToDec(Cell(r, "x"))
            Dim sy As Decimal? = ToDec(Cell(r, "y"))
            If sx.HasValue AndAlso sy.HasValue Then pts.Add(New Point2d(CDbl(sx.Value), CDbl(sy.Value)))
        Next
        If pts.Count = 0 Then Return

        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, pts(i), 0, 0, 0)
        Next
        pl.ConstantWidth = 0.01
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ' ====================== 数据辅助 ======================

    Private Shared Function GetSheet(ds As System.Data.DataSet, name As String) As System.Data.DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As System.Data.DataTable In ds.Tables
            If String.Equals(t.TableName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    Private Shared Function Cell(r As DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As System.Data.DataColumn In r.Table.Columns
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

    Private Shared Function ToDec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

End Class
