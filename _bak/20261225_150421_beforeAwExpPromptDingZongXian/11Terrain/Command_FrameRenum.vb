Imports System.Collections.Generic
Imports System.Data
Imports DataTable = System.Data.DataTable
Imports DataRow = System.Data.DataRow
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
''' 读图框图名图号文件更新图纸命令：tkupd。
''' 选择“导出图名图号到文件”生成的 xlsx（图框型号、打印方式、图形方向、图号可编辑），
''' 遍历文件夹下全部 dwg 的模型与布局空间，按图框扩展属性中的图名匹配 xlsx 的图名，
''' 更新图框 XData 的图框型号、打印方式、图形方向、图号，并同步修改图框范围内的图号文字；
''' 同时检查图框范围内的图名文字与图框扩展属性图名是否一致，不一致时弹窗提醒。
''' 不改动图框原有打印序号与图名属性。
''' </summary>
Public Class Command_FrameRenum

    Private Const FRAME_APP As String = "HW_TK"
    Private Const TEXT_APP As String = "HW_TMTH"
    Private Const TYPE_NAME As String = "图名"
    Private Const TYPE_NO As String = "图号"

    <CommandMethod("TKUPD")>
    Public Sub UpdateFrameTitle()
        Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
        If ed Is Nothing Then Return
        Try
            MainFlow(ed)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "读图框图名图号文件更新图纸出错：" & ex.Message)
            MessageBox.Show("程序出错：" & ex.Message, "读图框图名图号文件更新图纸", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub MainFlow(ed As Editor)
        ed.WriteMessage(vbLf & "===== 读图框图名图号文件更新图纸（tkupd）=====")

        ' 1. 选择 xlsx 对照表
        Dim xlsxPath As String = PickXlsx(ed)
        If String.IsNullOrEmpty(xlsxPath) Then
            ed.WriteMessage(vbLf & "未选择 Excel 文件，退出。")
            Return
        End If

        Dim ds As DataSet = Read_Xlsx_To_DataSet(xlsxPath)
        Dim dt As DataTable = If(ds IsNot Nothing AndAlso ds.Tables.Count > 0, ds.Tables(0), Nothing)
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then
            MessageBox.Show("Excel 文件为空或无法读取！", "读图框图名图号文件更新图纸", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        If Not dt.Columns.Contains("图名") OrElse Not dt.Columns.Contains("图框型号") OrElse
           Not dt.Columns.Contains("打印方式") OrElse Not dt.Columns.Contains("图号") Then
            MessageBox.Show("Excel 缺少必要列：图名、图框型号、打印方式、图号！", "读图框图名图号文件更新图纸", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim map As New Dictionary(Of String, FileRow)(StringComparer.OrdinalIgnoreCase)
        For Each row As DataRow In dt.Rows
            Dim nm As String = NormKey(ColValue(dt, row, "图名"))
            If nm = "" OrElse map.ContainsKey(nm) Then Continue For
            Dim model As String = ColValue(dt, row, "图框型号").ToUpperInvariant()
            Dim style As String = ColValue(dt, row, "打印方式")
            map(nm) = New FileRow With {.Model = model, .Style = style, .Orientation = ColValue(dt, row, "图形方向"), .No = ColValue(dt, row, "图号")}
        Next
        If map.Count = 0 Then
            MessageBox.Show("Excel 中没有可用的图名对照记录！", "读图框图名图号文件更新图纸", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        ' 2. 选择图纸文件夹
        Dim folder As String = PickFolder(ed, "选择 DWG 图纸所在文件夹")
        If String.IsNullOrEmpty(folder) Then
            ed.WriteMessage(vbLf & "未选择文件夹，退出。")
            Return
        End If

        Dim dwgFiles As New List(Of String)()
        For Each f As String In Directory.GetFiles(folder, "*.dwg")
            If String.Equals(System.IO.Path.GetExtension(f), ".dwg", StringComparison.OrdinalIgnoreCase) Then
                dwgFiles.Add(f)
            End If
        Next
        dwgFiles.Sort(AddressOf String.Compare)
        If dwgFiles.Count = 0 Then
            MessageBox.Show("该文件夹里没有找到 DWG 文件！", "读图框图名图号文件更新图纸", MessageBoxButtons.OK, MessageBoxIcon.Warning)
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

        Dim nUpdated As Integer = 0
        Dim nOpenUpdated As Integer = 0
        Dim nSkipped As Integer = 0
        Dim nFrames As Integer = 0
        Dim warnings As New List(Of String)()
        Dim i As Integer = 0
        For Each path As String In dwgFiles
            i += 1
            Dim fn As String = System.IO.Path.GetFileName(path)
            Dim fullPath As String = path
            Try
                fullPath = System.IO.Path.GetFullPath(path)
            Catch
            End Try

            ' 已打开图纸直接处理其当前数据库，避免被跳过而看起来“无效”
            Dim openDoc As Document = Nothing
            Dim isOpen As Boolean = openDocs.TryGetValue(fullPath, openDoc)
            If Not isOpen Then isOpen = openDocs.TryGetValue(fn, openDoc)
            If isOpen AndAlso openDoc IsNot Nothing Then
                If FrameHelper.IsReadOnlyDwg(openDoc, fullPath) Then
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " : 已打开但为只读，跳过")
                    nSkipped += 1
                    Continue For
                End If
                Dim docLock As DocumentLock = Nothing
                Try
                    If activeDoc Is Nothing OrElse Not String.Equals(openDoc.Name, activeDoc.Name, StringComparison.OrdinalIgnoreCase) Then
                        docLock = openDoc.LockDocument()
                    End If
                    If ProcessDatabase(openDoc.Database, fn, map, ed, warnings, nFrames) Then
                        nUpdated += 1
                        nOpenUpdated += 1
                        Try
                            openDoc.Editor.Regen()
                        Catch
                        End Try
                        ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " : 已打开，已直接更新当前图形（请保存图纸）")
                    Else
                        ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " : 已打开，无需更新")
                    End If
                Catch ex As System.Exception
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & "（已打开）处理失败：" & ex.Message)
                    nSkipped += 1
                Finally
                    If docLock IsNot Nothing Then docLock.Dispose()
                End Try
                Continue For
            End If

            Dim changed As Boolean = False
            Dim db As Database = Nothing
            Dim tmpPath As String = path & ".tmp"
            Try
                db = New Database(False, True)
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndWriteNoShare, True, "")
                changed = ProcessDatabase(db, fn, map, ed, warnings, nFrames)

                If changed Then
                    db.SaveAs(tmpPath, DwgVersion.Current)
                    db.Dispose()
                    db = Nothing
                    Dim bakPath As String = path & ".bak"
                    If File.Exists(bakPath) Then File.Delete(bakPath)
                    File.Replace(tmpPath, path, bakPath)
                    nUpdated += 1
                End If
            Catch ex As System.Exception
                Try
                    If File.Exists(tmpPath) Then File.Delete(tmpPath)
                Catch
                End Try
                ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " 失败：" & ex.Message)
                nSkipped += 1
            Finally
                If db IsNot Nothing Then db.Dispose()
            End Try
        Next

        For Each w As String In warnings
            ed.WriteMessage(vbLf & w)
        Next
        ed.WriteMessage(vbLf & "===== 完成：更新 " & nUpdated & " 个文件（其中已打开 " & nOpenUpdated & " 个），" & nFrames & " 个图框，跳过 " & nSkipped & " 个 =====")
        Dim msgDone As String = "更新完成！" & vbCrLf & "已更新文件：" & nUpdated & " 个" & vbCrLf &
                        "已更新图框：" & nFrames & " 个" & vbCrLf & "跳过：" & nSkipped & " 个"
        If nOpenUpdated > 0 Then msgDone &= vbCrLf & "其中 " & nOpenUpdated & " 个为已打开图纸，修改已生效，请保存这些图纸。"
        MessageBox.Show(msgDone, "完成", MessageBoxButtons.OK, MessageBoxIcon.Information)

        If warnings.Count > 0 Then
            Dim shown As Integer = Math.Min(warnings.Count, 15)
            Dim msg As String = String.Join(vbCrLf, warnings.Take(shown).ToArray())
            If warnings.Count > shown Then msg &= vbCrLf & "... 其余 " & (warnings.Count - shown).ToString() & " 条见命令行。"
            MessageBox.Show("发现 " & warnings.Count.ToString() & " 处图名文字与图框扩展属性不一致或缺失：" & vbCrLf & msg,
                            "图名不一致提醒", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End If
    End Sub

    ''' <summary>扫描数据库全部布局，按图框 XData 图名匹配 xlsx，更新图框型号/打印方式/图形方向/图号及图号文字。</summary>
    Private Shared Function ProcessDatabase(db As Database, fname As String,
                                            map As Dictionary(Of String, FileRow), ed As Editor,
                                            warnings As List(Of String), ByRef frameUpdated As Integer) As Boolean
        Dim changed As Boolean = False
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            XDataHelper.EnsureRegApp(db, tr, FRAME_APP)
            For Each lay As Layout In FrameHelper.SortedLayouts(db, tr)
                Dim btr As BlockTableRecord = TryCast(tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead), BlockTableRecord)
                If btr Is Nothing Then Continue For

                Dim frames As New List(Of FrameInfo)()
                Dim texts As New List(Of TextInfo)()
                For Each oid As ObjectId In btr
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing Then Continue For

                    Dim frame As FrameInfo = TryGetFrame(tr, ent)
                    If frame IsNot Nothing Then
                        frames.Add(frame)
                        Continue For
                    End If

                    Dim txt As TextInfo = TryGetText(ent)
                    If txt IsNot Nothing Then texts.Add(txt)
                Next

                For Each frame In frames
                    Dim key As String = NormKey(frame.Data.Name)
                    If key = "" Then
                        ed.WriteMessage(vbLf & fname & " 图框缺少图名扩展属性，跳过。")
                        Continue For
                    End If
                    Dim src As FileRow = Nothing
                    If Not map.TryGetValue(key, src) Then
                        ed.WriteMessage(vbLf & fname & " 图框图名「" & frame.Data.Name & "」在 Excel 中无对照，跳过。")
                        Continue For
                    End If

                    Dim nameTxt As TextInfo = Nothing
                    Dim noTxt As TextInfo = Nothing
                    For Each t In texts
                        If Not InRange(frame.Extents, t.Anchor) Then Continue For
                        If t.Type = TYPE_NAME AndAlso nameTxt Is Nothing Then nameTxt = t
                        If t.Type = TYPE_NO AndAlso noTxt Is Nothing Then noTxt = t
                        If nameTxt IsNot Nothing AndAlso noTxt IsNot Nothing Then Exit For
                    Next

                    ' 检查图框内图名文字与图框扩展属性图名是否一致；不一致只提醒，不改图名属性
                    If nameTxt Is Nothing Then
                        warnings.Add(fname & " 图框「" & frame.Data.Name & "」范围内未找到图名文字。")
                    ElseIf NormKey(nameTxt.Content) <> key Then
                        warnings.Add(fname & "：图名图号文件的图名「" & frame.Data.Name & "」与图框实际图名文字「" & nameTxt.Content &
                                     "」不一致（图框属性中的图名为「" & frame.Data.Name & "」）；如修改了CAD中的图名文字，请使用「刷新图框的图名图号属性」命令更新图框属性中的图名。")
                    End If

                    Dim newModel As String = src.Model
                    If newModel = "" Then newModel = frame.Data.Model
                    If Array.IndexOf(FrameHelper.Models, newModel) < 0 Then
                        If src.Model <> "" Then
                            warnings.Add(fname & " 图框「" & frame.Data.Name & "」对应的图框型号「" & src.Model & "」无效，保留原型号。")
                        End If
                        newModel = frame.Data.Model
                    End If
                    Dim newStyle As String = src.Style
                    If newStyle = "" Then newStyle = frame.Data.Style
                    If newStyle <> FrameHelper.StyleBlack AndAlso newStyle <> FrameHelper.StyleColor Then
                        warnings.Add(fname & " 图框「" & frame.Data.Name & "」对应的打印方式「" & src.Style & "」无效，保留原方式。")
                        newStyle = frame.Data.Style
                    End If
                    Dim newOrient As String = src.Orientation
                    If newOrient = "" Then newOrient = frame.Data.Orientation
                    If newOrient <> FrameHelper.OrientLandscape AndAlso newOrient <> FrameHelper.OrientPortrait Then
                        warnings.Add(fname & " 图框「" & frame.Data.Name & "」对应的图形方向「" & src.Orientation & "」无效，保留原方向。")
                        newOrient = frame.Data.Orientation
                    End If
                    Dim newNo As String = src.No

                    Dim dirty As Boolean = False
                    If frame.Data.Model <> newModel Then
                        frame.Data.Model = newModel
                        dirty = True
                    End If
                    If frame.Data.Style <> newStyle Then
                        frame.Data.Style = newStyle
                        dirty = True
                    End If
                    If frame.Data.Orientation <> newOrient Then
                        frame.Data.Orientation = newOrient
                        dirty = True
                    End If
                    If frame.Data.No <> newNo Then
                        frame.Data.No = newNo
                        dirty = True
                    End If

                    If noTxt Is Nothing Then
                        warnings.Add(fname & " 图框「" & frame.Data.Name & "」范围内未找到图号文字。")
                    ElseIf noTxt.Content <> newNo Then
                        SetTextContent(tr, noTxt.Id, newNo)
                        dirty = True
                    End If

                    If dirty Then
                        Dim entW As Entity = CType(tr.GetObject(frame.Id, OpenMode.ForWrite), Entity)
                        If Not entW.IsWriteEnabled Then entW.UpgradeOpen()
                        FrameHelper.WriteFrame(entW, frame.Data)
                        changed = True
                        frameUpdated += 1
                        ed.WriteMessage(vbLf & fname & " 「" & frame.Data.Name & "」→ 型号 " & frame.Data.Model &
                                        "，打印方式 " & frame.Data.Style & "，图形方向 " & frame.Data.Orientation & "，图号 " & frame.Data.No)
                    End If
                Next
            Next
            If changed Then tr.Commit()
        End Using
        Return changed
    End Function

    ''' <summary>读取图框 XData：首尾相连、TYPE=图框 且 MODEL 非空；不符合返回 Nothing。</summary>
    Private Shared Function TryGetFrame(tr As Transaction, ent As Entity) As FrameInfo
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
        Return New FrameInfo With {.Id = ent.ObjectId, .Data = fd, .Extents = ext}
    End Function

    ''' <summary>读取文字 XData：TYPE 为图名/图号；不符合返回 Nothing。</summary>
    Private Shared Function TryGetText(ent As Entity) As TextInfo
        Dim content As String = GetText(ent)
        If content Is Nothing Then Return Nothing
        Dim rb As ResultBuffer = XDataHelper.Read(ent, TEXT_APP)
        If rb Is Nothing Then Return Nothing
        Dim tType As String = XDataHelper.GetString(rb, "TYPE=")
        rb.Dispose()
        If tType <> TYPE_NAME AndAlso tType <> TYPE_NO Then Return Nothing

        Return New TextInfo With {.Id = ent.ObjectId, .Type = tType,
                                  .Content = CleanText(content), .Anchor = GetAnchor(ent)}
    End Function

    ''' <summary>把新图号写入图号文字（单行文字 / 多行文字）。</summary>
    Private Shared Sub SetTextContent(tr As Transaction, id As ObjectId, newText As String)
        Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForWrite), Entity)
        If Not ent.IsWriteEnabled Then ent.UpgradeOpen()
        Dim t As DBText = TryCast(ent, DBText)
        If t IsNot Nothing Then
            t.TextString = newText
        Else
            Dim m As MText = DirectCast(ent, MText)
            m.Contents = newText
        End If
    End Sub

    Private Shared Function ColValue(dt As DataTable, row As DataRow, colName As String) As String
        If Not dt.Columns.Contains(colName) Then Return ""
        Dim v As Object = row(colName)
        If v Is Nothing OrElse v Is DBNull.Value Then Return ""
        Return v.ToString().Trim()
    End Function

    ''' <summary>文字锚点必须落在图框范围内，不做外扩。</summary>
    Private Shared Function InRange(frame As Extents3d, anchor As Point3d) As Boolean
        Return anchor.X >= frame.MinPoint.X AndAlso anchor.X <= frame.MaxPoint.X _
           AndAlso anchor.Y >= frame.MinPoint.Y AndAlso anchor.Y <= frame.MaxPoint.Y
    End Function

    Private Shared Function GetAnchor(ent As Entity) As Point3d
        Dim t As DBText = TryCast(ent, DBText)
        If t IsNot Nothing Then Return t.Position
        Dim m As MText = TryCast(ent, MText)
        If m IsNot Nothing Then Return m.Location
        Return Point3d.Origin
    End Function

    Private Shared Function GetText(ent As Entity) As String
        Dim t As DBText = TryCast(ent, DBText)
        If t IsNot Nothing Then Return t.TextString
        Dim m As MText = TryCast(ent, MText)
        If m IsNot Nothing Then Return m.Contents
        Return Nothing
    End Function

    Private Shared ReadOnly FmtCodeReal As New Regex("\\" & "[A-Za-z][^;\\]{0,40};")
    Private Shared ReadOnly WSCode As New Regex("[\s\u3000]+")

    Private Shared Function CleanText(s As String) As String
        If String.IsNullOrEmpty(s) Then Return ""
        s = s.Replace("\P", " ").Replace("\~", " ")
        s = FmtCodeReal.Replace(s, "")
        s = s.Replace("{", "").Replace("}", "")
        Return s.Trim()
    End Function

    ''' <summary>匹配键：去格式码并去掉全部空白（含全角空格），忽略大小写。</summary>
    Private Shared Function NormKey(s As String) As String
        Return WSCode.Replace(CleanText(s), "")
    End Function

    Private Shared Function PickXlsx(ed As Editor) As String
        Using dlg As New OpenFileDialog()
            dlg.Title = prefix_name & "选择图框图名图号 Excel 文件"
            dlg.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            dlg.RestoreDirectory = True
            If dlg.ShowDialog() = DialogResult.OK Then Return dlg.FileName
        End Using
        Return Nothing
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

    Private Class FileRow
        Public Model As String
        Public Style As String
        Public Orientation As String
        Public No As String
    End Class

    Private Class FrameInfo
        Public Id As ObjectId
        Public Data As FrameHelper.FrameData
        Public Extents As Extents3d
    End Class

    Private Class TextInfo
        Public Id As ObjectId
        Public Type As String
        Public Content As String
        Public Anchor As Point3d
    End Class

End Class