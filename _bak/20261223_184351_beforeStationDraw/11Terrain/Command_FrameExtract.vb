Imports System.Collections
Imports System.Collections.Generic
Imports System.Data
Imports DataTable = System.Data.DataTable
Imports System.Drawing
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 设置图纸打印顺序命令：tkexp；仅刷新图框的图名图号属性命令：tkrf。
''' TKEXP：选择文件夹后弹窗列出 dwg，可拖动调整文件顺序；按“文件顺序 → 模型→布局 → 图框内从上到下分行、同行从左到右”
''' 遍历搜索图框扩展信息并写入打印序号，第二窗体显示搜索结果，确认后导出 xlsx。
''' TKRF：同样遍历搜索图框，从图框内 HW_TMTH 文字刷新图名/图号并写回图框 XData，不预览、不导出。
''' </summary>
Public Class Command_FrameExtract

    Private Const FRAME_APP As String = "HW_TK"
    Private Const TEXT_APP As String = "HW_TMTH"
    Private Const TYPE_NAME As String = "图名"
    Private Const TYPE_NO As String = "图号"
    Private Const FILE_ORDER_TAG As String = "HW_FILE_ORDER"

    <CommandMethod("TKEXP")>
    Public Sub ExtractFrameInfo()
        Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
        If ed Is Nothing Then Return
        Try
            MainFlow(ed)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "设置图纸打印顺序出错：" & ex.Message)
            MessageBox.Show("程序出错：" & ex.Message, "设置图纸打印顺序", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    <CommandMethod("TKRF")>
    Public Sub RefreshFrameInfo()
        Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
        If ed Is Nothing Then Return
        Try
            RefreshFlow(ed)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "刷新图框的图名图号属性出错：" & ex.Message)
            MessageBox.Show("程序出错：" & ex.Message, "刷新图框的图名图号属性", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    <CommandMethod("TKOUT")>
    Public Sub ExportFrameInfoFile()
        Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
        If ed Is Nothing Then Return
        Try
            ed.WriteMessage(vbLf & "===== 导出图名图号到文件（tkout）=====")
            Dim folder As String = PickFolder(ed, "选择 DWG 图纸所在文件夹")
            If String.IsNullOrEmpty(folder) Then
                ed.WriteMessage(vbLf & "未选择文件夹，退出。")
                Return
            End If
            Dim dt As DataTable = ReadFrameTableReadOnly(folder, ed)
            If dt.Rows.Count = 0 Then
                MessageBox.Show("未检索到带图框标记的多段线。", "导出图名图号到文件", MessageBoxButtons.OK, MessageBoxIcon.Information)
                Return
            End If
            Dim outPath As String = ExportFrameTableToFile(folder, dt, ed)
            If outPath Is Nothing Then Return
            MessageBox.Show("导出完成！" & vbCrLf & "图框：" & dt.Rows.Count.ToString() & " 行" & vbCrLf & "文件：" & outPath,
                            "导出图名图号到文件", MessageBoxButtons.OK, MessageBoxIcon.Information)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导出图名图号到文件出错：" & ex.Message)
            MessageBox.Show("程序出错：" & ex.Message, "导出图名图号到文件", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ''' <summary>只读遍历文件夹内 DWG 图框，收集现有 XData 信息生成图名图号表，不修改任何图纸。</summary>
    Private Shared Function ReadFrameTableReadOnly(folder As String, ed As Editor) As DataTable
        Dim dt As DataTable = NewFrameTable()
        Dim dwgFiles As List(Of String) = SortBySavedOrder(CollectDwgFiles(folder))
        If dwgFiles.Count = 0 Then
            MessageBox.Show("该文件夹里没有找到 DWG 文件！", "导出图名图号到文件", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return dt
        End If

        For i As Integer = 1 To dwgFiles.Count
            Dim path As String = dwgFiles(i - 1)
            Dim fn As String = System.IO.Path.GetFileName(path)
            Dim openDoc As Document = FrameHelper.FindOpenDocument(path)
            If openDoc IsNot Nothing Then
                Dim docLock As DocumentLock = Nothing
                Try
                    If Not IsActiveDocument(openDoc) Then docLock = openDoc.LockDocument()
                    Dim beforeOpen As Integer = dt.Rows.Count
                    AppendFrameRowsReadOnly(openDoc.Database, fn, dt)
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " √ 已打开，读取当前图形 " & (dt.Rows.Count - beforeOpen).ToString() & " 个图框")
                Catch ex As System.Exception
                    AddRow(dt, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, "", "", fn, "", "处理失败：" & ex.Message)
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & "（已打开）失败：" & ex.Message)
                Finally
                    If docLock IsNot Nothing Then docLock.Dispose()
                End Try
                Continue For
            End If
            Try
                Dim before As Integer = dt.Rows.Count
                Using db As New Database(False, True)
                    db.ReadDwgFile(path, FileOpenMode.OpenForReadAndReadShare, True, "")
                    AppendFrameRowsReadOnly(db, fn, dt)
                End Using
                ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " √ 读取 " & (dt.Rows.Count - before).ToString() & " 个图框")
            Catch ex As System.Exception
                AddRow(dt, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, "", "", fn, "", "处理失败：" & ex.Message)
                ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " 失败：" & ex.Message)
            End Try
        Next
        Return dt
    End Function

    ''' <summary>只读扫描单个 DWG 的模型与布局图框，按图框坐标顺序追加到 DataTable。</summary>
    Private Shared Sub AppendFrameRowsReadOnly(db As Database, fname As String, dt As DataTable)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            For Each lay As Layout In FrameHelper.SortedLayouts(db, tr)
                Dim btr As BlockTableRecord = TryCast(tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead), BlockTableRecord)
                If btr Is Nothing Then Continue For
                Dim frames As New List(Of FrameItem)()
                For Each oid As ObjectId In btr
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing Then Continue For
                    Dim fi As FrameItem = TryGetFrame(tr, ent)
                    If fi IsNot Nothing Then frames.Add(fi)
                Next
                If frames.Count = 0 Then Continue For
                Dim lname As String = If(lay.ModelType, "模型", lay.LayoutName)
                For Each fr As FrameItem In OrderFrames(frames)
                    Dim d As FrameHelper.FrameData = fr.Data
                    Dim seqObj As Object = DBNull.Value
                    Dim seqNum As Integer
                    If Integer.TryParse(d.Seq, seqNum) Then seqObj = seqNum
                    AddRow(dt, seqObj, d.Model, d.Style, d.Orientation, d.Name, d.No, fname, lname, If(d.Seq = "", "未设置打印序号", ""))
                Next
            Next
        End Using
    End Sub

    ''' <summary>刷新图框的图名图号属性独立流程：只遍历图框、从 HW_TMTH 文字刷新图框的图名图号属性并写回 XData，不改打印序号和文件顺序编号。</summary>
    Private Shared Sub RefreshFlow(ed As Editor)
        ed.WriteMessage(vbLf & "===== 刷新图框的图名图号属性（tkrf）=====")
        Dim folder As String = PickFolder(ed, "选择 DWG 图纸所在文件夹")
        If String.IsNullOrEmpty(folder) Then
            ed.WriteMessage(vbLf & "未选择文件夹，退出。")
            Return
        End If
        Dim dwgFiles As List(Of String) = SortBySavedOrder(CollectDwgFiles(folder))
        If dwgFiles.Count = 0 Then
            MessageBox.Show("该文件夹里没有找到 DWG 文件！", "刷新图框的图名图号属性", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim totalFrames As Integer = 0
        Dim refreshedFiles As Integer = 0
        Dim openRefreshed As Integer = 0
        For i As Integer = 1 To dwgFiles.Count
            Dim path As String = dwgFiles(i - 1)
            Dim fn As String = System.IO.Path.GetFileName(path)
            Dim openDoc As Document = FrameHelper.FindOpenDocument(path)
            If openDoc IsNot Nothing Then
                If FrameHelper.IsReadOnlyDwg(openDoc, path) Then
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " : 已打开但为只读，未修改")
                    Continue For
                End If
                Dim docLock As DocumentLock = Nothing
                Try
                    If Not IsActiveDocument(openDoc) Then docLock = openDoc.LockDocument()
                    Dim openFrameCount As Integer = 0
                    Dim openChanged As Boolean = RefreshDatabaseNames(openDoc.Database, openFrameCount)
                    totalFrames += openFrameCount
                    If openChanged Then
                        refreshedFiles += 1
                        openRefreshed += 1
                        Try
                            openDoc.Editor.Regen()
                        Catch
                        End Try
                    End If
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " : 已打开，" & If(openChanged, "已刷新当前图形（请保存图纸）", "无需修改"))
                Catch ex As System.Exception
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & "（已打开）失败：" & ex.Message)
                Finally
                    If docLock IsNot Nothing Then docLock.Dispose()
                End Try
                Continue For
            End If

            Dim changed As Boolean = False
            Dim errMsg As String = ""
            Dim frameCount As Integer = 0
            If ProcessRefreshFile(path, frameCount, changed, errMsg) Then
                totalFrames += frameCount
                If changed Then refreshedFiles += 1
                ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & If(changed, " √ 已刷新图框的图名图号属性并保存", ""))
            Else
                ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " 失败：" & errMsg)
            End If
        Next

        If totalFrames = 0 Then
            MessageBox.Show("未检索到带图框标记的多段线。", "刷新图框的图名图号属性", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        ed.WriteMessage(vbLf & "刷新完成（共 " & totalFrames.ToString() & " 个图框，更新 " & refreshedFiles.ToString() & " 个文件）")
        Dim msgText As String = "刷新完成！共处理 " & totalFrames.ToString() & " 个图框，更新 " & refreshedFiles.ToString() & " 个文件。"
        If openRefreshed > 0 Then msgText &= vbCrLf & "其中 " & openRefreshed.ToString() & " 个为已打开图纸，修改已生效，请保存这些图纸。"
        MessageBox.Show(msgText, "刷新图框的图名图号属性", MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

    Private Shared Sub MainFlow(ed As Editor)
        ed.WriteMessage(vbLf & "===== 设置图纸打印顺序（tkexp）=====")

        Dim folder As String = ""
        Dim dwgFiles As List(Of String) = PickOrderedFiles(ed, folder)
        If dwgFiles Is Nothing OrElse dwgFiles.Count = 0 Then Return

        Dim dt As DataTable = NewFrameTable()

        Dim nextSeq As Integer = 1
        Dim openUpdated As Integer = 0
        For i As Integer = 1 To dwgFiles.Count
            Dim path As String = dwgFiles(i - 1)
            Dim fn As String = System.IO.Path.GetFileName(path)
            Dim openDoc As Document = FrameHelper.FindOpenDocument(path)
            If openDoc IsNot Nothing Then
                If FrameHelper.IsReadOnlyDwg(openDoc, path) Then
                    AddRow(dt, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, "", "", fn, "", "文件为只读，未修改")
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " : 已打开但为只读，未修改")
                    Continue For
                End If
                Dim docLock As DocumentLock = Nothing
                Try
                    If Not IsActiveDocument(openDoc) Then docLock = openDoc.LockDocument()
                    Dim openChanged As Boolean = WritePrintOrderToDatabase(openDoc.Database, fn, i, dt, nextSeq)
                    If openChanged Then
                        openUpdated += 1
                        Try
                            openDoc.Editor.Regen()
                        Catch
                        End Try
                    End If
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " : 已打开，" & If(openChanged, "已写入打印序号（请保存图纸）", "无需修改"))
                Catch ex As System.Exception
                    AddRow(dt, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, "", "", fn, "", "处理失败：" & ex.Message)
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & "（已打开）失败：" & ex.Message)
                Finally
                    If docLock IsNot Nothing Then docLock.Dispose()
                End Try
                Continue For
            End If

            Dim changed As Boolean = False
            Dim errMsg As String = ""
            If ProcessPrintOrderFile(path, i, dt, nextSeq, changed, errMsg) Then
                ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & If(changed, " √ 已写入打印序号并保存", ""))
            Else
                AddRow(dt, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, "", "", fn, "", "处理失败：" & errMsg)
                ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " 失败：" & errMsg)
            End If
        Next
        Dim frameCount As Integer = nextSeq - 1

        If dt.Rows.Count = 0 Then
            MessageBox.Show("未检索到带图框标记的多段线。", "设置图纸打印顺序", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        Dim previewAction As FramePreviewAction = FramePreviewAction.None
        Using previewForm As New FramePreviewForm(dt)
            If previewForm.ShowDialog() <> DialogResult.OK Then
                ed.WriteMessage(vbLf & "已取消。")
                Return
            End If
            previewAction = previewForm.Action
        End Using

        If previewAction = FramePreviewAction.ApplyChanges Then
            ApplyFrameAttributeChanges(folder, dt, ed)
            Return
        End If
        If previewAction <> FramePreviewAction.ExportFile Then
            ed.WriteMessage(vbLf & "已取消。")
            Return
        End If

        Dim outPath As String = ExportFrameTableToFile(folder, dt, ed)
        If outPath Is Nothing Then Return
        Dim doneText As String = "图纸打印顺序设置并导出完成！" & vbCrLf & "图框：" & frameCount.ToString() & " 个" & vbCrLf & "文件：" & outPath
        If openUpdated > 0 Then doneText &= vbCrLf & "其中 " & openUpdated.ToString() & " 个为已打开图纸，打印序号已生效，请保存这些图纸。"
        MessageBox.Show(doneText, "完成", MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

    ''' <summary>新建图框信息 DataTable（打印序号/图框型号/打印方式/图形方向/图名/图号/文件名/布局/备注）。</summary>
    Private Shared Function NewFrameTable() As DataTable
        Dim dt As New DataTable("图框图名图号")
        dt.Columns.Add("打印序号", GetType(Integer))
        dt.Columns.Add("图框型号", GetType(String))
        dt.Columns.Add("打印方式", GetType(String))
        dt.Columns.Add("图形方向", GetType(String))
        dt.Columns.Add("图名", GetType(String))
        dt.Columns.Add("图号", GetType(String))
        dt.Columns.Add("文件名", GetType(String))
        dt.Columns.Add("布局", GetType(String))
        dt.Columns.Add("备注", GetType(String))
        Return dt
    End Function

    ''' <summary>公共导出过程：弹出保存位置并导出图名图号 xlsx（含灰底不可编辑列与下拉验证）；取消或失败返回 Nothing。</summary>
    Private Shared Function ExportFrameTableToFile(folder As String, dt As DataTable, ed As Editor) As String
        Dim sfd As New SaveFileDialog()
        sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
        sfd.FilterIndex = 1
        sfd.FileName = "图名图号文件"
        sfd.InitialDirectory = folder
        If sfd.ShowDialog() <> DialogResult.OK Then
            ed.WriteMessage(vbLf & "已取消保存。")
            Return Nothing
        End If
        Dim outPath As String = sfd.FileName
        If Not outPath.ToLowerInvariant().EndsWith(".xlsx") Then outPath &= ".xlsx"

        Dim ds As New DataSet()
        ds.Tables.Add(dt.Copy())
        Dim sheets As New ArrayList()
        sheets.Add(dt.TableName)
        Dim ok As Boolean = Export_dataset_to_excel(ds, outPath, sheets,
            {"打印序号", "图名", "文件名", "布局", "备注"},
            New Dictionary(Of String, String()) From {
                {"图框型号", FrameHelper.Models},
                {"打印方式", {FrameHelper.StyleBlack, FrameHelper.StyleColor}},
                {"图形方向", FrameHelper.Orientations}})
        If Not ok Then
            MessageBox.Show("导出文件失败：" & ExportLastError, "导出图名图号到文件", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return Nothing
        End If
        ed.WriteMessage(vbLf & "导出完成：" & outPath)
        Return outPath
    End Function

    ''' <summary>选择文件夹并读取 DWG 文件顺序，弹窗允许拖动调整，确认后返回最终文件列表；取消返回 Nothing。</summary>
    Private Shared Function PickOrderedFiles(ed As Editor, ByRef folder As String) As List(Of String)
        folder = PickFolder(ed, "选择 DWG 图纸所在文件夹")
        If String.IsNullOrEmpty(folder) Then
            ed.WriteMessage(vbLf & "未选择文件夹，退出。")
            Return Nothing
        End If

        Dim dwgFiles As List(Of String) = CollectDwgFiles(folder)
        If dwgFiles.Count = 0 Then
            MessageBox.Show("该文件夹里没有找到 DWG 文件！", "设置图纸打印顺序", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return Nothing
        End If

        ' 初始顺序优先按 DWG 文件自定义属性中保存的文件顺序编号排列；无该属性的文件排在后面按文件名排序
        dwgFiles = SortBySavedOrder(dwgFiles)

        Using orderForm As New FrameFileOrderForm(dwgFiles)
            If orderForm.ShowDialog() <> DialogResult.OK Then
                ed.WriteMessage(vbLf & "已取消。")
                Return Nothing
            End If
            Return orderForm.OrderedFiles
        End Using
    End Function

    ''' <summary>收集文件夹内全部 DWG，按文件名排序。</summary>
    Private Shared Function CollectDwgFiles(folder As String) As List(Of String)
        Return Directory.GetFiles(folder, "*.dwg").
            Where(Function(f) String.Equals(System.IO.Path.GetExtension(f), ".dwg", StringComparison.OrdinalIgnoreCase)).
            OrderBy(Function(f) f, StringComparer.Ordinal).ToList()
    End Function

    ''' <summary>按 DWG 自定义属性 HW_FILE_ORDER 预排，无该属性或无效的排后按文件名。</summary>
    Private Shared Function SortBySavedOrder(files As List(Of String)) As List(Of String)
        Return files.OrderBy(Function(f) GetSortKey(f)).ThenBy(Function(f) f, StringComparer.Ordinal).ToList()
    End Function

    ''' <summary>判断文档是否就是当前活动文档（活动文档执行命令时无需再次加锁）。</summary>
    Private Shared Function IsActiveDocument(doc As Document) As Boolean
        Dim activeDoc As Document = ZwApp.DocumentManager.MdiActiveDocument
        Return activeDoc IsNot Nothing AndAlso String.Equals(doc.Name, activeDoc.Name, StringComparison.OrdinalIgnoreCase)
    End Function

    ''' <summary>获取当前 CAD 已打开文档的完整路径与文件名集合。</summary>
    Private Shared Function GetOpenDocumentNames() As HashSet(Of String)
        Dim names As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        For Each obj As Object In ZwApp.DocumentManager
            Dim d As Document = TryCast(obj, Document)
            If d IsNot Nothing AndAlso Not String.IsNullOrEmpty(d.Name) Then names.Add(d.Name)
        Next
        Return names
    End Function

    ''' <summary>刷新图框的图名图号属性：打开单个 DWG 读取文字并更新图框 XData；有改动时后备份保存。</summary>
    Private Shared Function ProcessRefreshFile(path As String, ByRef frameCount As Integer, ByRef changed As Boolean, ByRef errMsg As String) As Boolean
        frameCount = 0
        changed = False
        errMsg = ""
        Dim db As Database = Nothing
        Try
            db = New Database(False, True)
            db.ReadDwgFile(path, FileOpenMode.OpenForReadAndWriteNoShare, True, "")
            changed = RefreshDatabaseNames(db, frameCount)
            If changed Then SaveDwgWithBackup(db, path)
            Return True
        Catch ex As System.Exception
            Try
                Dim tmpPath As String = path & ".tmp"
                If File.Exists(tmpPath) Then File.Delete(tmpPath)
            Catch
            End Try
            errMsg = ex.Message
            Return False
        Finally
            If db IsNot Nothing Then db.Dispose()
        End Try
    End Function

    ''' <summary>设置打印顺序：打开单个 DWG 仅读取图框 XData，写入打印序号与文件顺序编号；有改动时后备份保存。</summary>
    Private Shared Function ProcessPrintOrderFile(path As String, fileOrder As Integer, dt As DataTable, ByRef nextSeq As Integer,
                                                ByRef changed As Boolean, ByRef errMsg As String) As Boolean
        changed = False
        errMsg = ""
        Dim db As Database = Nothing
        Try
            db = New Database(False, True)
            db.ReadDwgFile(path, FileOpenMode.OpenForReadAndWriteNoShare, True, "")
            changed = WritePrintOrderToDatabase(db, System.IO.Path.GetFileName(path), fileOrder, dt, nextSeq)
            If changed Then SaveDwgWithBackup(db, path)
            Return True
        Catch ex As System.Exception
            Try
                Dim tmpPath As String = path & ".tmp"
                If File.Exists(tmpPath) Then File.Delete(tmpPath)
            Catch
            End Try
            errMsg = ex.Message
            Return False
        Finally
            If db IsNot Nothing Then db.Dispose()
        End Try
    End Function

    ''' <summary>先存临时文件，释放数据库占用后原子替换原文件并保留 .bak 备份。</summary>
    Private Shared Sub SaveDwgWithBackup(ByRef db As Database, path As String)
        Dim tmpPath As String = path & ".tmp"
        db.SaveAs(tmpPath, DwgVersion.Current)
        db.Dispose()
        db = Nothing
        Dim bakPath As String = path & ".bak"
        If File.Exists(bakPath) Then File.Delete(bakPath)
        File.Replace(tmpPath, path, bakPath)
    End Sub

    ''' <summary>刷新图框的图名图号属性专用：读取 HW_TMTH 文字，仅把图名、图号写入图框 XData，保留原有打印序号与样式。</summary>
    Private Shared Function RefreshDatabaseNames(db As Database, ByRef frameCount As Integer) As Boolean
        Dim changed As Boolean = False
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            XDataHelper.EnsureRegApp(db, tr, FRAME_APP)
            For Each lay As Layout In FrameHelper.SortedLayouts(db, tr)
                Dim btr As BlockTableRecord = TryCast(tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead), BlockTableRecord)
                If btr Is Nothing Then Continue For

                Dim frames As New List(Of FrameItem)()
                Dim texts As New List(Of TextItem)()
                For Each oid As ObjectId In btr
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing Then Continue For
                    Dim fi As FrameItem = TryGetFrame(tr, ent)
                    If fi IsNot Nothing Then
                        frames.Add(fi)
                        Continue For
                    End If
                    Dim ti As TextItem = TryGetText(ent)
                    If ti IsNot Nothing Then texts.Add(ti)
                Next
                If frames.Count = 0 Then Continue For

                For Each fr As FrameItem In frames
                    frameCount += 1
                    Dim foundName As String = ""
                    Dim foundNo As String = ""
                    For Each t As TextItem In texts
                        If Not InRange(fr.Extents, t.Anchor) Then Continue For
                        If t.Type = TYPE_NAME AndAlso foundName = "" Then foundName = t.Content
                        If t.Type = TYPE_NO AndAlso foundNo = "" Then foundNo = t.Content
                    Next
                    Dim d As FrameHelper.FrameData = fr.Data
                    Dim dirty As Boolean = False
                    If foundName <> "" AndAlso d.Name <> foundName Then
                        d.Name = foundName
                        dirty = True
                    End If
                    If foundNo <> "" AndAlso d.No <> foundNo Then
                        d.No = foundNo
                        dirty = True
                    End If
                    If dirty Then
                        Dim entW As Entity = CType(tr.GetObject(fr.Id, OpenMode.ForWrite), Entity)
                        FrameHelper.WriteFrame(entW, d)
                        changed = True
                    End If
                Next
            Next
            If changed Then tr.Commit()
        End Using
        Return changed
    End Function

    ''' <summary>设置打印顺序专用：只读取图框 XData，按顺序写入递增打印序号，并更新文件顺序编号。</summary>
    Private Shared Function WritePrintOrderToDatabase(db As Database, fname As String, fileOrder As Integer,
                                                     dt As DataTable, ByRef nextSeq As Integer) As Boolean
        Dim changed As Boolean = WriteFileOrder(db, fileOrder)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            XDataHelper.EnsureRegApp(db, tr, FRAME_APP)
            For Each lay As Layout In FrameHelper.SortedLayouts(db, tr)
                Dim btr As BlockTableRecord = TryCast(tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead), BlockTableRecord)
                If btr Is Nothing Then Continue For

                Dim frames As New List(Of FrameItem)()
                For Each oid As ObjectId In btr
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing Then Continue For
                    Dim fi As FrameItem = TryGetFrame(tr, ent)
                    If fi IsNot Nothing Then frames.Add(fi)
                Next
                If frames.Count = 0 Then Continue For

                Dim lname As String = If(lay.ModelType, "模型", lay.LayoutName)
                For Each fr As FrameItem In OrderFrames(frames)
                    Dim d As FrameHelper.FrameData = fr.Data
                    d.Seq = nextSeq.ToString()
                    nextSeq += 1
                    Dim entW As Entity = CType(tr.GetObject(fr.Id, OpenMode.ForWrite), Entity)
                    FrameHelper.WriteFrame(entW, d)
                    changed = True
                    AddRow(dt, Integer.Parse(d.Seq), d.Model, d.Style, d.Orientation, d.Name, d.No, fname, lname, "")
                Next
            Next
            If changed Then tr.Commit()
        End Using
        Return changed
    End Function

    ''' <summary>把第二窗体中用户修改的图框型号、打印方式写回各 DWG 对应图框的 XData。</summary>
    Private Shared Sub ApplyFrameAttributeChanges(folder As String, dt As DataTable, ed As Editor)
        Dim rowsByFile As New Dictionary(Of String, List(Of DataRow))(StringComparer.OrdinalIgnoreCase)
        For Each r As DataRow In dt.Rows
            If r.IsNull("打印序号") Then Continue For
            Dim fn As String = CStr(r("文件名"))
            If fn = "" Then Continue For
            Dim list As List(Of DataRow) = Nothing
            If Not rowsByFile.TryGetValue(fn, list) Then
                list = New List(Of DataRow)()
                rowsByFile(fn) = list
            End If
            list.Add(r)
        Next

        Dim updatedFrames As Integer = 0
        Dim changedFiles As Integer = 0
        Dim skippedFiles As Integer = 0
        Dim failedFiles As Integer = 0
        Dim openUpdatedFiles As Integer = 0
        For Each kvp As KeyValuePair(Of String, List(Of DataRow)) In rowsByFile
            Dim fn As String = kvp.Key
            Dim path As String = System.IO.Path.Combine(folder, fn)
            Dim openDoc As Document = FrameHelper.FindOpenDocument(path)
            If openDoc IsNot Nothing Then
                If FrameHelper.IsReadOnlyDwg(openDoc, path) Then
                    skippedFiles += 1
                    ed.WriteMessage(vbLf & fn & " : 已打开但为只读，跳过写回")
                    Continue For
                End If
                Dim docLock As DocumentLock = Nothing
                Try
                    If Not IsActiveDocument(openDoc) Then docLock = openDoc.LockDocument()
                    Dim count As Integer = 0
                    UpdateFrameAttributesInDatabase(openDoc.Database, kvp.Value, count)
                    If count > 0 Then
                        openUpdatedFiles += 1
                        updatedFrames += count
                        Try
                            openDoc.Editor.Regen()
                        Catch
                        End Try
                    End If
                    ed.WriteMessage(vbLf & fn & " : 已打开，" & If(count > 0, "已更新 " & count.ToString() & " 个图框的扩展属性（请保存图纸）", "无变化"))
                Catch ex As System.Exception
                    failedFiles += 1
                    ed.WriteMessage(vbLf & fn & "（已打开）写回失败：" & ex.Message)
                Finally
                    If docLock IsNot Nothing Then docLock.Dispose()
                End Try
                Continue For
            End If
            If Not File.Exists(path) Then
                failedFiles += 1
                ed.WriteMessage(vbLf & fn & " : 文件不存在")
                Continue For
            End If

            Dim db As Database = Nothing
            Try
                db = New Database(False, True)
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndWriteNoShare, True, "")
                Dim count As Integer = 0
                UpdateFrameAttributesInDatabase(db, kvp.Value, count)
                If count > 0 Then
                    SaveDwgWithBackup(db, path)
                    changedFiles += 1
                    updatedFrames += count
                End If
                ed.WriteMessage(vbLf & fn & " : " & If(count > 0, "已更新 " & count.ToString() & " 个图框的扩展属性并保存", "无变化"))
            Catch ex As System.Exception
                failedFiles += 1
                Try
                    Dim tmpPath As String = path & ".tmp"
                    If File.Exists(tmpPath) Then File.Delete(tmpPath)
                Catch
                End Try
                ed.WriteMessage(vbLf & fn & " 写回失败：" & ex.Message)
            Finally
                If db IsNot Nothing Then db.Dispose()
            End Try
        Next

        Dim msg As String = "图框属性写回完成！" & vbCrLf & "更新图框：" & updatedFrames.ToString() & " 个" & vbCrLf & "更新文件：" & changedFiles.ToString() & " 个"
        If openUpdatedFiles > 0 Then msg &= vbCrLf & "其中 " & openUpdatedFiles.ToString() & " 个为已打开图纸，修改已生效，请保存这些图纸。"
        If skippedFiles > 0 Then msg &= vbCrLf & "跳过：" & skippedFiles.ToString() & " 个文件"
        If failedFiles > 0 Then msg &= vbCrLf & "失败：" & failedFiles.ToString() & " 个文件"
        ed.WriteMessage(vbLf & msg.Replace(vbCrLf, " "))
        MessageBox.Show(msg, "设置图纸打印顺序", MessageBoxButtons.OK, If(failedFiles > 0, MessageBoxIcon.Warning, MessageBoxIcon.Information))
    End Sub

    ''' <summary>在单个 DWG 中按打印序号匹配图框，更新其型号和打印方式。</summary>
    Private Shared Sub UpdateFrameAttributesInDatabase(db As Database, rows As List(Of DataRow), ByRef updated As Integer)
        Dim map As New Dictionary(Of String, DataRow)(StringComparer.OrdinalIgnoreCase)
        For Each r As DataRow In rows
            Dim seq As String = Convert.ToString(r("打印序号")).Trim()
            If seq <> "" Then map(seq) = r
        Next
        If map.Count = 0 Then Return

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            XDataHelper.EnsureRegApp(db, tr, FRAME_APP)
            For Each lay As Layout In FrameHelper.SortedLayouts(db, tr)
                Dim btr As BlockTableRecord = TryCast(tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead), BlockTableRecord)
                If btr Is Nothing Then Continue For
                For Each oid As ObjectId In btr
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing Then Continue For
                    Dim fi As FrameItem = TryGetFrame(tr, ent)
                    If fi Is Nothing Then Continue For
                    Dim key As String = If(fi.Data.Seq, "").Trim()
                    Dim row As DataRow = Nothing
                    If Not map.TryGetValue(key, row) Then Continue For
                    Dim newModel As String = If(row.IsNull("图框型号"), "", Convert.ToString(row("图框型号")).Trim())
                    Dim newStyle As String = If(row.IsNull("打印方式"), "", Convert.ToString(row("打印方式")).Trim())
                    Dim newOrient As String = If(row.IsNull("图形方向"), "", Convert.ToString(row("图形方向")).Trim())
                    Dim d As FrameHelper.FrameData = fi.Data
                    Dim dirty As Boolean = False
                    If newModel <> "" AndAlso d.Model <> newModel Then
                        d.Model = newModel
                        dirty = True
                    End If
                    If newStyle <> "" AndAlso d.Style <> newStyle Then
                        d.Style = newStyle
                        dirty = True
                    End If
                    If (newOrient = FrameHelper.OrientLandscape OrElse newOrient = FrameHelper.OrientPortrait) AndAlso d.Orientation <> newOrient Then
                        d.Orientation = newOrient
                        dirty = True
                    End If
                    If dirty Then
                        Dim entW As Entity = CType(tr.GetObject(fi.Id, OpenMode.ForWrite), Entity)
                        FrameHelper.WriteFrame(entW, d)
                        updated += 1
                    End If
                    map.Remove(key)
                Next
                If map.Count = 0 Then Exit For
            Next
            If updated > 0 Then tr.Commit()
        End Using
    End Sub

    ''' <summary>图框排序：先按行从上到下（左下角 Y 降序，行容差=图框高度 25% 且不小于 1），同行从左到右（X 升序）。</summary>
    Private Shared Function OrderFrames(frames As List(Of FrameItem)) As List(Of FrameItem)
        Dim remaining As New List(Of FrameItem)(frames)
        Dim result As New List(Of FrameItem)()
        While remaining.Count > 0
            Dim top As FrameItem = remaining.OrderByDescending(Function(f) f.Extents.MinPoint.Y).First()
            Dim rowH As Double = top.Extents.MaxPoint.Y - top.Extents.MinPoint.Y
            Dim tol As Double = Math.Max(1.0, rowH * 0.25)
            Dim row As List(Of FrameItem) = remaining.
                Where(Function(f) Math.Abs(f.Extents.MinPoint.Y - top.Extents.MinPoint.Y) <= tol).
                OrderBy(Function(f) f.Extents.MinPoint.X).ToList()
            result.AddRange(row)
            For Each r As FrameItem In row
                remaining.Remove(r)
            Next
        End While
        Return result
    End Function

    ''' <summary>读取图框 XData：闭合多段线、TYPE=图框 且 MODEL 非空。</summary>
    Private Shared Function TryGetFrame(tr As Transaction, ent As Entity) As FrameItem
        If Not (TypeOf ent Is Polyline OrElse TypeOf ent Is Polyline3d) Then Return Nothing
        If Not FrameHelper.IsClosedFrame(tr, ent) Then Return Nothing
        Dim fd As FrameHelper.FrameData = FrameHelper.ReadFrame(ent)
        If fd Is Nothing OrElse fd.Model = "" Then Return Nothing
        Dim ext As Extents3d
        Try
            ext = ent.GeometricExtents
        Catch
            Return Nothing
        End Try
        If ext.MaxPoint.X <= ext.MinPoint.X OrElse ext.MaxPoint.Y <= ext.MinPoint.Y Then Return Nothing
        Return New FrameItem With {.Id = ent.ObjectId, .Data = fd, .Extents = ext}
    End Function

    ''' <summary>读取带 HW_TMTH 标记的图名/图号文字（单行/多行）。</summary>
    Private Shared Function TryGetText(ent As Entity) As TextItem
        Dim t As DBText = TryCast(ent, DBText)
        Dim m As MText = TryCast(ent, MText)
        If t Is Nothing AndAlso m Is Nothing Then Return Nothing
        Dim rb As ResultBuffer = XDataHelper.Read(ent, TEXT_APP)
        If rb Is Nothing Then Return Nothing
        Dim tType As String = XDataHelper.GetString(rb, "TYPE=")
        rb.Dispose()
        If tType <> TYPE_NAME AndAlso tType <> TYPE_NO Then Return Nothing
        Dim content As String = If(t IsNot Nothing, t.TextString, m.Contents)
        Dim anchor As Point3d = If(t IsNot Nothing, t.Position, m.Location)
        Return New TextItem With {.Type = tType, .Content = CleanText(content), .Anchor = anchor}
    End Function

    Private Shared Function InRange(frame As Extents3d, anchor As Point3d) As Boolean
        Return anchor.X >= frame.MinPoint.X AndAlso anchor.X <= frame.MaxPoint.X _
           AndAlso anchor.Y >= frame.MinPoint.Y AndAlso anchor.Y <= frame.MaxPoint.Y
    End Function

    Private Shared Sub AddRow(dt As DataTable, seq As Object, model As Object, style As Object, orient As Object,
                              name As String, no As String, fname As String, layout As String, note As String)
        dt.Rows.Add(seq, model, style, orient, name, no, fname, layout, note)
    End Sub

    ''' <summary>读取 DWG 文件自定义属性 HW_FILE_ORDER 作为排序键；未设置或无效时排在后面。</summary>
    Private Shared Function GetSortKey(path As String) As Integer
        Dim orderNo As Integer = ReadFileOrderFromPath(path)
        Return If(orderNo > 0, orderNo, Integer.MaxValue)
    End Function

    ''' <summary>从已打开的数据库读取文件顺序编号。</summary>
    Private Shared Function ReadFileOrder(db As Database) As Integer
        Try
            Dim en As IDictionaryEnumerator = db.SummaryInfo.CustomProperties
            While en.MoveNext()
                If String.Equals(CStr(en.Key), FILE_ORDER_TAG, StringComparison.OrdinalIgnoreCase) Then
                    Dim orderNo As Integer
                    If Integer.TryParse(CStr(en.Value), orderNo) AndAlso orderNo > 0 Then Return orderNo
                End If
            End While
        Catch
        End Try
        Return 0
    End Function

    ''' <summary>只读打开 DWG 读取文件顺序编号，失败返回 0。</summary>
    Private Shared Function ReadFileOrderFromPath(path As String) As Integer
        Try
            Using db As New Database(False, True)
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndReadShare, True, "")
                Return ReadFileOrder(db)
            End Using
        Catch
            Return 0
        End Try
    End Function

    ''' <summary>将文件顺序编号写入 DWG 自定义属性；有变化返回 True。</summary>
    Private Shared Function WriteFileOrder(db As Database, fileOrder As Integer) As Boolean
        If fileOrder <= 0 OrElse ReadFileOrder(db) = fileOrder Then Return False
        Try
            Dim builder As New DatabaseSummaryInfoBuilder(db.SummaryInfo)
            ' 从现有 DatabaseSummaryInfo 构造时，已有自定义属性实际保存在 CustomPropertyTable 中；
            ' 若写到 CustomProperties 会与已有键冲突导致 ToDatabaseSummaryInfo 抛重复键异常。
            Dim table As IDictionary = builder.CustomPropertyTable
            Dim existingKey As String = Nothing
            For Each k As Object In table.Keys
                If String.Equals(CStr(k), FILE_ORDER_TAG, StringComparison.OrdinalIgnoreCase) Then
                    existingKey = CStr(k)
                    Exit For
                End If
            Next
            If existingKey IsNot Nothing Then
                table(existingKey) = fileOrder.ToString()
            Else
                table(FILE_ORDER_TAG) = fileOrder.ToString()
            End If
            db.SummaryInfo = builder.ToDatabaseSummaryInfo()
            Return True
        Catch
            Return False
        End Try
    End Function

    Private Shared Function PickFolder(ed As Editor, title As String) As String
        Try
            Using dlg As New OpenFileDialog()
                dlg.Title = prefix_name & title
                dlg.FileName = "选择此文件夹"
                dlg.Filter = "文件夹|*.none"
                dlg.ValidateNames = False
                dlg.CheckFileExists = False
                dlg.CheckPathExists = True
                dlg.RestoreDirectory = True
                If dlg.ShowDialog() = DialogResult.OK Then
                    Dim dirPath As String = System.IO.Path.GetDirectoryName(dlg.FileName)
                    If Directory.Exists(dirPath) Then Return dirPath
                End If
            End Using
            Return Nothing
        Catch
            Dim inputPath As String = PromptHelper.GetText(ed, title & " 请输入完整文件夹路径").Trim(""""c)
            If inputPath <> "" Then
                If Directory.Exists(inputPath) Then Return inputPath
                ed.WriteMessage(vbLf & "输入路径不存在！")
            End If
            Return Nothing
        End Try
    End Function

    Private Shared ReadOnly FmtCodeReal As New Regex("\\" & "[A-Za-z][^;\\]{0,40};")

    Private Shared Function CleanText(s As String) As String
        If String.IsNullOrEmpty(s) Then Return ""
        s = s.Replace("\P", " ").Replace("\~", " ")
        s = FmtCodeReal.Replace(s, "")
        s = s.Replace("{", "").Replace("}", "")
        Return s.Trim()
    End Function

    Private Class FrameItem
        Public Id As ObjectId
        Public Data As FrameHelper.FrameData
        Public Extents As Extents3d
    End Class

    Private Class TextItem
        Public Type As String
        Public Content As String
        Public Anchor As Point3d
    End Class

End Class

''' <summary>图纸处理顺序设置窗体：列出文件夹内 dwg，可拖动列表项调整顺序。</summary>
Public Class FrameFileOrderForm
    Inherits Form

    Private ReadOnly _list As ListBox
    Private ReadOnly _files As New List(Of String)()

    Public ReadOnly Property OrderedFiles As List(Of String)
        Get
            Return New List(Of String)(_files)
        End Get
    End Property

    Public Sub New(files As List(Of String))
        ApplyWindowIcon(Me)
        Me.Text = prefix_name & "调整图纸处理顺序（拖动列表项）"
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.FormBorderStyle = FormBorderStyle.FixedDialog
        Me.MaximizeBox = False
        Me.MinimizeBox = False
        Me.ClientSize = New Size(520, 420)
        Me.ShowInTaskbar = False

        Dim tip As New Label() With {
            .Text = "自上而下依次处理；已按文件顺序编号预排，按住列表项拖动可调整图纸顺序。",
            .Location = New Point(8, 8), .Size = New Size(504, 22), .TextAlign = ContentAlignment.MiddleLeft}
        Me.Controls.Add(tip)

        Dim btnOk As New Button() With {.Text = "确定", .Width = 80, .Height = 28, .Left = 324, .Top = 374, .Anchor = AnchorStyles.Bottom Or AnchorStyles.Right, .DialogResult = DialogResult.OK}
        Dim btnCancel As New Button() With {.Text = "取消", .Width = 80, .Height = 28, .Left = 414, .Top = 374, .Anchor = AnchorStyles.Bottom Or AnchorStyles.Right, .DialogResult = DialogResult.Cancel}
        Me.Controls.Add(btnOk)
        Me.Controls.Add(btnCancel)

        _list = New ListBox() With {.Location = New Point(8, 34), .Size = New Size(504, 330), .Anchor = AnchorStyles.Top Or AnchorStyles.Bottom Or AnchorStyles.Left Or AnchorStyles.Right, .AllowDrop = True, .IntegralHeight = False, .BorderStyle = BorderStyle.FixedSingle}
        For Each f As String In files
            _files.Add(f)
            _list.Items.Add(System.IO.Path.GetFileName(f))
        Next
        Me.Controls.Add(_list)

        AddHandler _list.MouseDown, AddressOf OnListMouseDown
        AddHandler _list.DragOver, AddressOf OnListDragOver
        AddHandler _list.DragDrop, AddressOf OnListDragDrop

        Me.AcceptButton = btnOk
        Me.CancelButton = btnCancel
    End Sub

    Private Sub OnListMouseDown(sender As Object, e As MouseEventArgs)
        If e.Button <> MouseButtons.Left Then Return
        Dim idx As Integer = _list.IndexFromPoint(e.X, e.Y)
        If idx >= 0 Then _list.DoDragDrop(idx, DragDropEffects.Move)
    End Sub

    Private Sub OnListDragOver(sender As Object, e As DragEventArgs)
        e.Effect = If(e.Data.GetDataPresent(GetType(Integer)), DragDropEffects.Move, DragDropEffects.None)
    End Sub

    Private Sub OnListDragDrop(sender As Object, e As DragEventArgs)
        If Not e.Data.GetDataPresent(GetType(Integer)) Then Return
        Dim src As Integer = CInt(e.Data.GetData(GetType(Integer)))
        Dim pt As Point = _list.PointToClient(New Point(e.X, e.Y))
        Dim dst As Integer = _list.IndexFromPoint(pt)
        If dst < 0 Then dst = _list.Items.Count - 1
        If dst = src OrElse dst < 0 Then Return

        Dim item As Object = _list.Items(src)
        Dim file As String = _files(src)
        _list.Items.RemoveAt(src)
        _files.RemoveAt(src)
        _list.Items.Insert(dst, item)
        _files.Insert(dst, file)
        _list.SelectedIndex = dst
    End Sub

End Class

''' <summary>第二窗体操作类型：导出文件或写回图框属性。</summary>
Public Enum FramePreviewAction
    None = 0
    ExportFile = 1
    ApplyChanges = 2
End Enum

''' <summary>
''' 扫描结果窗体：显示图框扩展信息；仅“图框型号”“打印方式”“图形方向”可修改。
''' 点击“导出到文件”导出 xlsx；点击“确定”把修改后的型号/打印方式写回对应图框 XData。
''' </summary>
Public Class FramePreviewForm
    Inherits Form

    Private ReadOnly _dt As DataTable
    Private ReadOnly _grid As DataGridView
    Private ReadOnly _btnExport As Button
    Private ReadOnly _btnOk As Button

    Public Property Action As FramePreviewAction = FramePreviewAction.None

    Public Sub New(dt As DataTable)
        ApplyWindowIcon(Me)
        _dt = dt
        Me.Text = "HW_图纸打印顺序"
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.FormBorderStyle = FormBorderStyle.Sizable
        Me.MinimizeBox = False
        Me.ShowInTaskbar = False
        Me.ClientSize = New Size(1180, 620)
        Me.MinimumSize = New Size(900, 480)
        Me.Padding = New Padding(8)

        Dim layout As New TableLayoutPanel() With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 3, .Margin = New Padding(0), .Padding = New Padding(0)}
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, 28))
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, 40))

        Dim tip As New Label() With {
            .Text = "以下为按当前文件顺序搜索到的图框扩展信息；仅图框型号、打印方式、图形方向可修改，点击确定写回图框扩展属性。",
            .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft, .Margin = New Padding(0, 0, 0, 4)}
        layout.Controls.Add(tip, 0, 0)

        _grid = New DataGridView() With {
            .Dock = DockStyle.Fill, .Margin = New Padding(0, 0, 0, 6),
            .ReadOnly = False, .AllowUserToAddRows = False, .AllowUserToDeleteRows = False,
            .AllowUserToResizeRows = False, .RowHeadersVisible = False, .SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            .MultiSelect = False, .AutoGenerateColumns = False, .EditMode = DataGridViewEditMode.EditOnEnter}
        BuildColumns()
        _grid.DataSource = dt
        layout.Controls.Add(_grid, 0, 1)
        ConfigureColumns()

        Dim btnBar As New TableLayoutPanel() With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .Margin = New Padding(0), .Padding = New Padding(0)}
        btnBar.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        btnBar.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        _btnExport = New Button() With {
            .Text = "导出图名图号到文件", .Width = 190, .Height = 30,
            .Anchor = AnchorStyles.Bottom Or AnchorStyles.Left, .Margin = New Padding(0, 4, 0, 0)}
        btnBar.Controls.Add(_btnExport, 0, 0)
        AddHandler _btnExport.Click, AddressOf OnExportClick

        _btnOk = New Button() With {
            .Text = "确定", .Width = 88, .Height = 30,
            .Anchor = AnchorStyles.Bottom Or AnchorStyles.Right, .Margin = New Padding(0, 4, 0, 0)}
        btnBar.Controls.Add(_btnOk, 1, 0)
        layout.Controls.Add(btnBar, 0, 2)

        Me.Controls.Add(layout)
        AddHandler _btnOk.Click, AddressOf OnOkClick
        AddHandler _grid.DataBindingComplete, AddressOf OnGridBindingComplete
        AddHandler _grid.DataError, AddressOf OnGridDataError
        Me.AcceptButton = _btnOk
    End Sub

    Private Sub BuildColumns()
        _grid.Columns.Add(TextColumn("打印序号", "打印序号"))
        _grid.Columns.Add(ComboColumn("图框型号", "图框型号", FrameHelper.Models))
        _grid.Columns.Add(ComboColumn("打印方式", "打印方式", {FrameHelper.StyleBlack, FrameHelper.StyleColor}))
        _grid.Columns.Add(ComboColumn("图形方向", "图形方向", FrameHelper.Orientations))
        _grid.Columns.Add(TextColumn("图名", "图名"))
        _grid.Columns.Add(TextColumn("图号", "图号"))
        _grid.Columns.Add(TextColumn("文件名", "文件名"))
        _grid.Columns.Add(TextColumn("布局", "布局"))
        Dim noteCol As DataGridViewTextBoxColumn = TextColumn("备注", "备注")
        noteCol.Visible = False
        _grid.Columns.Add(noteCol)
    End Sub

    Private Shared Function TextColumn(name As String, dataProp As String) As DataGridViewTextBoxColumn
        Return New DataGridViewTextBoxColumn() With {
            .Name = name, .HeaderText = name, .DataPropertyName = dataProp,
            .ReadOnly = True, .AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
            .DefaultCellStyle = New DataGridViewCellStyle() With {.BackColor = Color.FromArgb(235, 235, 235)}}
    End Function

    Private Shared Function ComboColumn(name As String, dataProp As String, items As IEnumerable(Of String)) As DataGridViewComboBoxColumn
        Dim col As New DataGridViewComboBoxColumn() With {
            .Name = name, .HeaderText = name, .DataPropertyName = dataProp,
            .ReadOnly = False, .DisplayStyle = ComboBoxStyle.DropDownList, .FlatStyle = FlatStyle.Flat,
            .AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells}
        For Each item As String In items
            col.Items.Add(item)
        Next
        Return col
    End Function

    Private Sub ConfigureColumns()
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
    End Sub

    Private Sub OnGridBindingComplete(sender As Object, e As DataGridViewBindingCompleteEventArgs)
        For Each row As DataGridViewRow In _grid.Rows
            If row.IsNewRow Then Continue For
            Dim v As Object = row.Cells(0).Value
            If v Is Nothing OrElse v Is DBNull.Value OrElse Convert.ToString(v).Trim() = "" Then
                row.ReadOnly = True
                row.DefaultCellStyle.BackColor = Color.FromArgb(235, 235, 235)
            End If
        Next
    End Sub

    Private Sub OnGridDataError(sender As Object, e As DataGridViewDataErrorEventArgs)
        e.ThrowException = False
    End Sub

    Private Function CommitGridEdits() As Boolean
        _grid.EndEdit()
        Me.BindingContext(_dt).EndCurrentEdit()
        For Each r As DataRow In _dt.Rows
            If r.IsNull("打印序号") Then Continue For
            Dim model As String = If(r.IsNull("图框型号"), "", Convert.ToString(r("图框型号")).Trim())
            If Array.IndexOf(FrameHelper.Models, model) < 0 Then
                MessageBox.Show("图框型号只能是 A3、A2、A1、A0。", "图框属性", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return False
            End If
            Dim style As String = If(r.IsNull("打印方式"), "", Convert.ToString(r("打印方式")).Trim())
            If style <> FrameHelper.StyleBlack AndAlso style <> FrameHelper.StyleColor Then
                MessageBox.Show("打印方式只能是黑白或彩色。", "图框属性", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return False
            End If
            Dim orient As String = If(r.IsNull("图形方向"), "", Convert.ToString(r("图形方向")).Trim())
            If Array.IndexOf(FrameHelper.Orientations, orient) < 0 Then
                MessageBox.Show("图形方向只能是横向或纵向。", "图框属性", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return False
            End If
        Next
        Return True
    End Function

    Private Sub OnExportClick(sender As Object, e As EventArgs)
        If Not CommitGridEdits() Then Return
        Me.Action = FramePreviewAction.ExportFile
        Me.DialogResult = DialogResult.OK
    End Sub

    Private Sub OnOkClick(sender As Object, e As EventArgs)
        If Not CommitGridEdits() Then Return
        Me.Action = FramePreviewAction.ApplyChanges
        Me.DialogResult = DialogResult.OK
    End Sub

End Class