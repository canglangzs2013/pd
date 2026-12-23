Imports System.Collections
Imports System.Collections.Generic
Imports System.Data
Imports DataTable = System.Data.DataTable
Imports System.IO
Imports System.Linq
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 一键导出目录命令：tktoc。
''' 遍历所选文件夹（含子文件夹）全部 dwg，读取图框 XData 中的图名/图号，按打印序号排序后套用目录模板导出 xlsx。
''' </summary>
Public Class Command_FrameCatalogExport

    <CommandMethod("TKTOC")>
    Public Sub ExportCatalogFromFolder()
        Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
        If ed Is Nothing Then Return
        Try
            MainFlow(ed)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "一键导出目录出错：" & ex.Message)
            MessageBox.Show("程序出错：" & ex.Message, "一键导出目录", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub MainFlow(ed As Editor)
        ed.WriteMessage(vbLf & "===== 一键导出目录（tktoc）=====")

        Dim folder As String = CatalogBuilder.PickFolder(ed, "选择 DWG 图纸所在文件夹")
        If String.IsNullOrEmpty(folder) Then
            ed.WriteMessage(vbLf & "未选择文件夹，退出。")
            Return
        End If

        Dim dwgFiles As List(Of String) = Directory.GetFiles(folder, "*.dwg", SearchOption.AllDirectories).
            Where(Function(f) String.Equals(System.IO.Path.GetExtension(f), ".dwg", StringComparison.OrdinalIgnoreCase)).
            OrderBy(Function(f) f, StringComparer.Ordinal).ToList()
        If dwgFiles.Count = 0 Then
            MessageBox.Show("该文件夹里没有找到 DWG 文件！", "一键导出目录", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim tplPath As String = CatalogBuilder.FindTemplate()
        If tplPath Is Nothing Then
            MessageBox.Show("未找到目录模板 " & CATALOG_TPL_FILE & "（需放在程序目录或桌面）。", "一键导出目录", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim activeDoc As Document = ZwApp.DocumentManager.MdiActiveDocument
        Dim openDocs As New Dictionary(Of String, Document)(StringComparer.OrdinalIgnoreCase)
        For Each obj As Object In ZwApp.DocumentManager
            Dim d As Document = TryCast(obj, Document)
            If d Is Nothing OrElse String.IsNullOrEmpty(d.Name) Then Continue For
            Try
                If System.IO.Path.IsPathRooted(d.Name) Then
                    openDocs(System.IO.Path.GetFullPath(d.Name)) = d
                Else
                    openDocs(d.Name) = d
                End If
            Catch
            End Try
        Next

        Dim rows As New List(Of FrameRow)()
        Dim order As Integer = 0
        For fileIdx As Integer = 0 To dwgFiles.Count - 1
            Dim path As String = dwgFiles(fileIdx)
            Dim fn As String = System.IO.Path.GetFileName(path)
            Dim fullPath As String = path
            Try
                fullPath = System.IO.Path.GetFullPath(path)
            Catch
            End Try
            Dim fallbackRank As Integer = 1000000 + fileIdx

            ' 已打开图纸直接读取其当前数据库，避免被漏导出
            Dim openDoc As Document = Nothing
            Dim isOpen As Boolean = openDocs.TryGetValue(fullPath, openDoc)
            If Not isOpen Then isOpen = openDocs.TryGetValue(fn, openDoc)
            If isOpen AndAlso openDoc IsNot Nothing Then
                Dim docLock As DocumentLock = Nothing
                Try
                    If activeDoc Is Nothing OrElse Not String.Equals(openDoc.Name, activeDoc.Name, StringComparison.OrdinalIgnoreCase) Then
                        docLock = openDoc.LockDocument()
                    End If
                    Dim fileRank As Integer = GetFileRank(openDoc.Database, fallbackRank)
                    ScanDatabase(openDoc.Database, fn, rows, order, fileRank)
                    ed.WriteMessage(vbLf & fn & " : 已打开，读取当前图形")
                Catch ex As System.Exception
                    ed.WriteMessage(vbLf & fn & "（已打开）读取失败：" & ex.Message)
                Finally
                    If docLock IsNot Nothing Then docLock.Dispose()
                End Try
                Continue For
            End If

            Dim db As Database = Nothing
            Try
                db = New Database(False, True)
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndWriteNoShare, True, "")
                Dim fileRank As Integer = GetFileRank(db, fallbackRank)
                ScanDatabase(db, fn, rows, order, fileRank)
            Catch ex As System.Exception
                ed.WriteMessage(vbLf & fn & " 扫描失败：" & ex.Message)
            Finally
                If db IsNot Nothing Then db.Dispose()
            End Try
        Next

        Dim ordered As List(Of FrameRow) = rows.
            OrderBy(Function(r) r.Seq).ThenBy(Function(r) r.FileRank).
            ThenBy(Function(r) r.LayoutOrder).ThenBy(Function(r) r.Order).ToList()
        If ordered.Count = 0 Then
            MessageBox.Show("未读取到带图名或图号的图框。", "一键导出目录", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        Dim dt As New DataTable("目录数据")
        dt.Columns.Add("打印序号", GetType(String))
        dt.Columns.Add("图名", GetType(String))
        dt.Columns.Add("图号", GetType(String))
        dt.Columns.Add("文件名", GetType(String))
        dt.Columns.Add("布局", GetType(String))
        For Each r As FrameRow In ordered
            dt.Rows.Add(r.SeqText, r.Name, r.No, r.FileName, r.Layout)
        Next

        Dim sfd As New SaveFileDialog()
        sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
        sfd.FileName = "图册目录"
        sfd.InitialDirectory = folder
        If sfd.ShowDialog() <> DialogResult.OK Then
            ed.WriteMessage(vbLf & "已取消保存。")
            Return
        End If
        Dim outPath As String = sfd.FileName
        If Not outPath.ToLowerInvariant().EndsWith(".xlsx") Then outPath &= ".xlsx"

        Dim err As String = ""
        Dim itemCount As Integer = 0
        If Not CatalogBuilder.BuildFromTable(dt, tplPath, outPath, err, itemCount) Then
            MessageBox.Show("导出目录失败：" & err, "一键导出目录", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End If

        ed.WriteMessage(vbLf & "目录导出完成：" & outPath & "（共 " & itemCount.ToString() & " 条）")
        MessageBox.Show("目录导出完成！" & vbCrLf & "条目：" & itemCount.ToString() & " 条" & vbCrLf & "文件：" & outPath,
                        "完成", MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

    ''' <summary>读取 DWG 文件自定义属性 HW_FILE_ORDER；未设置或失败返回 fallbackRank。</summary>
    Private Shared Function GetFileRank(db As Database, fallbackRank As Integer) As Integer
        Try
            Dim en As IDictionaryEnumerator = db.SummaryInfo.CustomProperties
            While en.MoveNext()
                If String.Equals(CStr(en.Key), "HW_FILE_ORDER", StringComparison.OrdinalIgnoreCase) Then
                    Dim orderNo As Integer
                    If Integer.TryParse(CStr(en.Value), orderNo) AndAlso orderNo > 0 Then Return orderNo
                End If
            End While
        Catch
        End Try
        Return fallbackRank
    End Function

    ''' <summary>扫描侧数据库全部布局，收集图框 XData 中的图名、图号与打印序号；同布局内按左下角坐标从上到下、从左到右排序。</summary>
    Private Shared Sub ScanDatabase(db As Database, fname As String, rows As List(Of FrameRow), ByRef order As Integer, fileRank As Integer)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim layoutIdx As Integer = 0
            For Each lay As Layout In FrameHelper.SortedLayouts(db, tr)
                Dim btr As BlockTableRecord = TryCast(tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead), BlockTableRecord)
                If btr Is Nothing Then Continue For
                Dim lname As String = If(lay.ModelType, "模型", lay.LayoutName)
                Dim local As New List(Of FrameRow)()
                For Each oid As ObjectId In btr
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing OrElse Not (TypeOf ent Is Polyline OrElse TypeOf ent Is Polyline3d) Then Continue For
                    If Not FrameHelper.IsClosedFrame(tr, ent) Then Continue For
                    Dim fd As FrameHelper.FrameData = FrameHelper.ReadFrame(ent)
                    If fd Is Nothing OrElse fd.Model = "" Then Continue For
                    If fd.Name = "" AndAlso fd.No = "" Then Continue For
                    Dim seqN As Integer
                    If Not Integer.TryParse(fd.Seq, seqN) Then seqN = Integer.MaxValue
                    Dim r As New FrameRow With {
                        .Seq = seqN, .SeqText = fd.Seq, .Name = fd.Name, .No = fd.No,
                        .FileName = fname, .Layout = lname, .FileRank = fileRank, .LayoutOrder = layoutIdx}
                    Try
                        Dim ext As Extents3d = ent.GeometricExtents
                        If ext.MaxPoint.X > ext.MinPoint.X AndAlso ext.MaxPoint.Y > ext.MinPoint.Y Then
                            r.HasExtents = True
                            r.MinX = ext.MinPoint.X
                            r.MinY = ext.MinPoint.Y
                            r.MaxY = ext.MaxPoint.Y
                        End If
                    Catch
                    End Try
                    local.Add(r)
                Next
                For Each r As FrameRow In OrderFrameRows(local)
                    r.Order = order
                    order += 1
                    rows.Add(r)
                Next
                layoutIdx += 1
            Next
            tr.Commit()
        End Using
    End Sub

    ''' <summary>同布局图框排序：先按行从上到下（左下角 Y 降序，行容差=图框高度 25% 且不小于 1），同行从左到右（X 升序）。</summary>
    Private Shared Function OrderFrameRows(frames As List(Of FrameRow)) As List(Of FrameRow)
        Dim remaining As New List(Of FrameRow)(frames)
        Dim result As New List(Of FrameRow)()
        Dim noExt As New List(Of FrameRow)()
        noExt.AddRange(remaining.Where(Function(f) Not f.HasExtents))
        remaining.RemoveAll(Function(f) Not f.HasExtents)
        While remaining.Count > 0
            Dim top As FrameRow = remaining.OrderByDescending(Function(f) f.MinY).First()
            Dim rowH As Double = top.MaxY - top.MinY
            Dim tol As Double = Math.Max(1.0, rowH * 0.25)
            Dim row As List(Of FrameRow) = remaining.
                Where(Function(f) Math.Abs(f.MinY - top.MinY) <= tol).
                OrderBy(Function(f) f.MinX).ToList()
            result.AddRange(row)
            For Each r As FrameRow In row
                remaining.Remove(r)
            Next
        End While
        result.AddRange(noExt)
        Return result
    End Function

    Private Class FrameRow
        Public Seq As Integer
        Public SeqText As String
        Public Name As String
        Public No As String
        Public FileName As String
        Public Layout As String
        Public FileRank As Integer
        Public LayoutOrder As Integer
        Public Order As Integer
        Public HasExtents As Boolean
        Public MinX As Double
        Public MinY As Double
        Public MaxY As Double
    End Class

End Class