Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 命令：impz  从数据文件导入抗滑桩平面布置
''' 读取 expz 导出的 xlsx（抗滑桩坐标 / 抗滑桩中心线），按原坐标 X、Y 直接绘制
''' 中心线与各抗滑桩块（块名、旋转方向取自文件），不做点位干预。
''' </summary>
Public Class Class_pileimport

    Private Const SHEET_PM As String = "抗滑桩坐标"
    Private Const SHEET_CENTER As String = "抗滑桩中心线"

    <CommandMethod("impz")>
    Public Sub ImportPileLayout()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "从文件导入抗滑桩平面布置 impz")

        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = "选择抗滑桩坐标文件（expz 导出）"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim filePath As String = ofd.FileName

            Dim ds As System.Data.DataSet = Read_Xlsx_To_DataSet(filePath)
            Dim dtPm As System.Data.DataTable = GetSheet(ds, SHEET_PM)
            Dim dtCenter As System.Data.DataTable = GetSheet(ds, SHEET_CENTER)
            If dtPm Is Nothing OrElse dtPm.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "坐标文件缺少 抗滑桩坐标 工作表或无数据，命令退出。")
                Return
            End If

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)

                ' 中心线（独立图层）
                Dim layerCenter As ObjectId = PileBlockHelper.EnsureCenterLayer(db, tr)
                DrawCenterLine(btr, tr, layerCenter, dtCenter)

                ' 逐桩按文件坐标与转角插入
                Dim cnt As Integer = 0
                For Each r As DataRow In dtPm.Rows
                    Dim no As String = Cell(r, "桩编号")
                    Dim x As Decimal? = ToDec(Cell(r, "X"))
                    Dim y As Decimal? = ToDec(Cell(r, "Y"))
                    If String.IsNullOrWhiteSpace(no) OrElse Not x.HasValue OrElse Not y.HasValue Then Continue For

                    Dim angleDeg As Decimal = ToDec(Cell(r, "转角")).GetValueOrDefault(0D)
                    Dim blockName As String = Cell(r, "块名")
                    Dim wid As Double = CDbl(ToDec(Cell(r, "桩宽")).GetValueOrDefault(2D))
                    If String.IsNullOrWhiteSpace(blockName) Then
                        blockName = PileBlockHelper.BuildBlockName(True, 3.0, wid, wid)
                    End If

                    Dim isSquare As Boolean
                    Dim hgt As Double, blockWid As Double, dia As Double
                    PileBlockHelper.ParseBlockName(blockName, isSquare, hgt, blockWid, dia)

                    Dim layerId As ObjectId = PileBlockHelper.EnsurePileLayer(
                        db, tr, If(isSquare, PileBlockHelper.LayerSquare, PileBlockHelper.LayerCircle))
                    Dim blockId As ObjectId, attDefId As ObjectId
                    PileBlockHelper.EnsureBlock(db, tr, blockName, isSquare, hgt, blockWid, dia,
                                                layerId, blockId, attDefId)

                    Dim insPt As New Point3d(CDbl(x.Value), CDbl(y.Value), 0.0)
                    Dim angle As Double = CDbl(angleDeg) * Math.PI / 180.0
                    PileBlockHelper.InsertPile(btr, tr, blockId, attDefId, insPt, angle, no, layerId)
                    cnt += 1
                Next

                tr.Commit()
                ed.WriteMessage(vbLf & "导入完成，共插入 " & cnt & " 根桩，中心线 1 条。")
            End Using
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
