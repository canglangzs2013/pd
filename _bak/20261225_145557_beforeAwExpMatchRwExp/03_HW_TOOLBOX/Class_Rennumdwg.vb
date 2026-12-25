Option Strict On
Option Explicit On

' ============================================================
'  批量改图号（VB.NET 版，中望 ZWCAD 内部加载的 DLL）
'
'  命令：renum
'  流程：
'    1. 选图纸所在文件夹（只处理 .dwg）
'    2. 选图号/图名对照表 Excel（A列图号，B列图名，.xls/.xlsx）
'    3. 自动找程序目录或桌面的图框数据库 FRAME_DB_FILE；找不到则提示退出
'    4. 用"侧数据库"后台打开每张图（不经编辑器），扫描图框块，
'       按归一化坐标定位图名/图号文字，按 Excel 匹配后写入新图号
'    5. 保存，输出 图号填写结果.csv
' ============================================================

Imports System
Imports System.Collections.Generic
Imports System.Data
'Imports System.Data.Common
Imports System.Data.OleDb
Imports System.Diagnostics
Imports System.Drawing
Imports System.Globalization
Imports System.IO

Imports System.IO.Compression
Imports System.Linq
'Imports System.Net.Mime.MediaTypeNames
'Imports System.Reflection

Imports NPOI.SS.UserModel
Imports NPOI.XSSF.UserModel
Imports NPOI.HSSF.UserModel
'Imports System.Reflection.Emit
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Windows.Forms
Imports System.Xml.Linq
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports WinApp = System.Windows.Forms.Application
' 别名，避免 System.Windows.Forms.Application 与 ZwSoft 的 Application 重名
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

Namespace BatchRenumber

    Public Class RenumberCommands

        <CommandMethod("TTNUM")>
        Public Sub RunRenumber()
            Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
            Try
                MainLoop(ed)
            Catch ex As System.Exception
                Try
                    MessageBox.Show("程序出错：" & ex.Message & vbCrLf & vbCrLf & ex.StackTrace,
                                    "批量改图号", MessageBoxButtons.OK, MessageBoxIcon.Error)
                Catch
                End Try
                ed.WriteMessage(vbLf & "程序出错：" & ex.Message)
            End Try
        End Sub

        ' ======================================================
        ' 主流程
        ' ======================================================
        Private Shared Sub MainLoop(ByVal ed As Editor)
            ed.WriteMessage(vbLf & "===== 批量改图号（.NET 版，中望 CAD 内部运行）=====")
            ed.WriteMessage(vbLf & "=====作者:杜金龙 =====")
            ' ---- 第一步：选图纸文件夹 ----
            Dim folder As String = PickFolder(ed, "第一步：选择 DWG 图纸所在文件夹")
            If String.IsNullOrEmpty(folder) Then
                ed.WriteMessage(vbLf & "未选择文件夹，退出。")
                Return
            End If



            Dim dwgFiles As New List(Of String)()
            For Each f As String In Directory.GetFiles(folder, "*.dwg")
                If String.Equals(Path.GetExtension(f), ".dwg", StringComparison.OrdinalIgnoreCase) Then
                    dwgFiles.Add(f)
                End If
            Next
            dwgFiles.Sort(AddressOf String.Compare)
            If dwgFiles.Count = 0 Then
                MessageBox.Show("该文件夹里没有找到 DWG 文件！", "批量改图号", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return
            End If

            ' ---- 第二步：选 Excel 对照表 ----
            '支持 xls / xlsx 两种格式（由 NPOI 解析）
            Dim xlsPath As String = PickOpenFile(ed,
                "第二步：选择图号图名对照表 Excel（A列图号，B列图名）",
                "Excel 文件|*.xls;*.xlsx|所有文件|*.*")
            If String.IsNullOrEmpty(xlsPath) Then
                ed.WriteMessage(vbLf & "未选择对照表，退出。")
                Return
            End If

            ' ---- 第三步：图框数据库（固定文件名：程序目录 → 桌面，不再弹窗选择） ----
            Dim frameTxt As String = Nothing
            Dim dllDir As String = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location)
            Dim desktop As String = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            Dim frameCandidates As String() = {
                Path.Combine(dllDir, FRAME_DB_FILE),
                Path.Combine(desktop, FRAME_DB_FILE)
            }
            For Each c As String In frameCandidates
                If File.Exists(c) Then frameTxt = c : Exit For
            Next
            If String.IsNullOrEmpty(frameTxt) Then
                ed.WriteMessage(vbLf & "未找到图框数据库文件（" & FRAME_DB_FILE & "），请放到程序目录或桌面，退出。")
                Return
            End If

            ' ---- 加载数据 ----
            Dim frames As Dictionary(Of String, List(Of FrameSeg)) = LoadFrames(frameTxt)
            Dim rows As List(Of String()) = LoadRows(xlsPath)
            Dim dups As List(Of String) = Nothing
            Dim totalRows As Integer = 0
            Dim mapping As Dictionary(Of String, String) = BuildMapping(rows, dups, totalRows)

            ed.WriteMessage(vbLf & "图框配置: " & Path.GetFileName(frameTxt) & "（" & frames.Count.ToString() & " 个图框块）")
            ed.WriteMessage(vbLf & "对照表:   " & Path.GetFileName(xlsPath) &
                            "（" & totalRows.ToString() & " 条图名，" & mapping.Count.ToString() & " 个可用键）")
            If dups.Count > 0 Then
                ed.WriteMessage(vbLf & "  ! 警告：以下图名在 Excel 中重复，将只使用第一个图号：")
                For Each d As String In dups
                    ed.WriteMessage(vbLf & "      " & d)
                Next
            End If

            If frames.Count = 0 Then
                MessageBox.Show(FRAME_DB_FILE & " 里没有解析到任何图框配置！", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error)
                Return
            End If
            If mapping.Count = 0 Then
                MessageBox.Show("Excel 里没有读到有效的图名/图号！", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error)
                Return
            End If

            ' ---- 确认 ----
            Dim msg As String =
                "DWG 文件：" & dwgFiles.Count.ToString() & " 个" & vbCrLf &
                "对照表图名：" & mapping.Count.ToString() & " 条" & vbCrLf &
                "图框类型：" & frames.Count.ToString() & " 种" & vbCrLf & vbCrLf &
                "即将逐个后台打开图纸并修改图号。" & vbCrLf &
                "请先保存并关闭这些图纸（不要在 CAD 编辑器里同时打开它们）。" & vbCrLf & vbCrLf &
                "确认开始？"
            If MessageBox.Show(msg, "确认开始", MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then
                ed.WriteMessage(vbLf & "用户取消。")
                Return
            End If

            ' ---- 进度窗口 ----
            Dim prog As New Form()
            prog.Text = "批量改图号"
            prog.Width = 560
            prog.Height = 150
            prog.FormBorderStyle = FormBorderStyle.FixedToolWindow
            prog.StartPosition = FormStartPosition.CenterScreen
            prog.TopMost = True
            prog.ControlBox = False
            Dim lbl As New System.Windows.Forms.Label()
            lbl.SetBounds(10, 10, 522, 46)
            lbl.TextAlign = ContentAlignment.MiddleLeft
            lbl.Anchor = AnchorStyles.Top Or AnchorStyles.Left Or AnchorStyles.Right
            Dim bar As New ProgressBar()
            bar.SetBounds(10, 62, 522, 23)
            bar.Anchor = AnchorStyles.Top Or AnchorStyles.Left Or AnchorStyles.Right
            bar.Minimum = 0
            bar.Maximum = dwgFiles.Count
            prog.Controls.Add(bar)
            prog.Controls.Add(lbl)
            prog.Show()
            WinApp.DoEvents()

            Dim results As New List(Of String())()
            Dim errFiles As New List(Of String)()
            Dim nDone As Integer = 0
            Dim nUpdatedFile As Integer = 0
            Dim swAll As Stopwatch = Stopwatch.StartNew()

            Dim i As Integer = 0
            For Each path As String In dwgFiles
                i += 1
                Dim fn As String = System.IO.Path.GetFileName(path)
                lbl.Text = "[" & i.ToString() & "/" & dwgFiles.Count.ToString() & "] " & fn & "  处理中..."
                bar.Value = i
                prog.Refresh()
                WinApp.DoEvents()

                Dim openDoc As Document = FrameHelper.FindOpenDocument(path)
                If openDoc IsNot Nothing Then
                    If FrameHelper.IsReadOnlyDwg(openDoc, path) Then
                        results.Add(New String() {fn, "", "", "", "", "", "文件为只读，未修改"})
                        ed.WriteMessage(vbLf & "[{0}/{1}] {2} : 已打开但为只读，未修改", i, dwgFiles.Count, fn)
                        nDone += 1
                        Continue For
                    End If
                    Dim docLock As DocumentLock = Nothing
                    Try
                        Dim activeDoc As Document = ZwApp.DocumentManager.MdiActiveDocument
                        If activeDoc Is Nothing OrElse Not String.Equals(openDoc.Name, activeDoc.Name, StringComparison.OrdinalIgnoreCase) Then
                            docLock = openDoc.LockDocument()
                        End If
                        Dim openChanged As Boolean = ProcessDatabase(openDoc.Database, fn, frames, mapping, results)
                        If openChanged Then
                            nUpdatedFile += 1
                            Try
                                openDoc.Editor.Regen()
                            Catch
                            End Try
                        End If
                        ed.WriteMessage(vbLf & "[{0}/{1}] {2}: {3}", i, dwgFiles.Count, fn,
                                        If(openChanged, "√ 已打开，已直接更新当前图形（请保存图纸）", "- 已打开，无需修改"))
                    Catch ex As System.Exception
                        results.Add(New String() {fn, "", "", "", "", "", "处理失败：" & ex.Message})
                        errFiles.Add(fn)
                        ed.WriteMessage(vbLf & "[{0}/{1}] {2}（已打开）处理失败：{3}", i, dwgFiles.Count, fn, ex.Message)
                    Finally
                        If docLock IsNot Nothing Then docLock.Dispose()
                    End Try
                    nDone += 1
                    Continue For
                End If

                Dim changed As Boolean = False
                Dim db As Database = Nothing
                Dim swFile As Stopwatch = Stopwatch.StartNew()
                Dim tmpPath As String = path & ".tmp"
                Try
                    db = New Database(False, True)
                    db.ReadDwgFile(path, FileOpenMode.OpenForReadAndWriteNoShare, True, "")
                    changed = ProcessDatabase(db, fn, frames, mapping, results)

                    If changed Then
                        ' 1) 先把修改后的数据另存到临时文件（此时 db 还活着，修改数据还在内存里）
                        db.SaveAs(tmpPath, DwgVersion.Current)

                        ' 2) 关闭数据库，释放对原文件的占用（否则无法替换原文件）
                        db.Dispose()
                        db = Nothing

                        ' 3) 用临时文件原子替换原文件，并自动生成 .bak 备份
                        Dim bakPath As String = path & ".bak"
                        If File.Exists(bakPath) Then File.Delete(bakPath)
                        File.Replace(tmpPath, path, bakPath)
                        ' 替换后临时文件已被系统消化，无需再删

                        nUpdatedFile += 1
                    End If

                Catch ex As System.Exception
                    Try
                        ' 万一出错，把可能残留的临时文件删干净，避免下次冲突
                        If File.Exists(tmpPath) Then File.Delete(tmpPath)
                    Catch
                    End Try
                    results.Add(New String() {fn, "", "", "", "", "", "处理失败：" & ex.Message})
                    errFiles.Add(fn)
                Finally
                    If db IsNot Nothing Then
                        db.Dispose()
                    End If
                End Try

                swFile.Stop()
                ed.WriteMessage(vbLf & "[{0}/{1}] {2}（{3:F1}秒）: {4}",
                                i, dwgFiles.Count, fn, swFile.Elapsed.TotalSeconds,
                                If(changed, "√ 已更新并保存", "- 无需修改"))
                nDone += 1
            Next

            swAll.Stop()
            prog.Close()
            prog.Dispose()

            ' ---- 写报告 ----
            Dim reportPath As String = Path.Combine(folder, "图号填写结果.csv")
            Try
                Using sw As New StreamWriter(reportPath, False, New UTF8Encoding(True))
                    sw.WriteLine("文件,布局,图框块,图名,旧图号,新图号,状态")
                    For Each r As String() In results
                        sw.WriteLine(String.Join(",", Array.ConvertAll(r, AddressOf CsvField)))
                    Next
                End Using
            Catch ex As System.Exception
                ed.WriteMessage(vbLf & "报告写入失败：" & ex.Message)
            End Try

            Dim nOk As Integer = 0
            For Each r As String() In results
                If r.Length > 6 AndAlso r(6) = "已更新" Then nOk += 1
            Next

            Dim sbStat As New StringBuilder()
            Dim stat As New Dictionary(Of String, Integer)()
            For Each r As String() In results
                If r.Length > 6 Then
                    Dim s As String = r(6)
                    If stat.ContainsKey(s) Then stat(s) += 1 Else stat(s) = 1
                End If
            Next
            For Each kv As KeyValuePair(Of String, Integer) In stat
                sbStat.Append("  ").Append(kv.Key).Append(" : ").Append(kv.Value.ToString()).Append(vbCrLf)
            Next

            ed.WriteMessage(vbLf & "============================================================")
            ed.WriteMessage(vbLf & "完成！共处理 {0} 个文件，{1} 个文件被修改，{2} 个图框更新成功。总用时 {3}。",
                            nDone, nUpdatedFile, nOk, FormatTime(swAll.Elapsed.TotalSeconds))
            If errFiles.Count > 0 Then
                ed.WriteMessage(vbLf & "出错文件: " & String.Join(", ", errFiles.ToArray()))
            End If
            If results.Count > 0 Then
                ed.WriteMessage(vbLf & "明细报告: " & reportPath)
                ed.WriteMessage(vbLf & "状态统计：")
                For Each kv As KeyValuePair(Of String, Integer) In stat
                    ed.WriteMessage(vbLf & "  " & kv.Key & " : " & kv.Value.ToString())
                Next
            End If
            ed.WriteMessage(vbLf & "============================================================")

            Dim fin As String =
                "处理完成！" & vbCrLf & vbCrLf &
                "文件：" & nDone.ToString() & " 个" & vbCrLf &
                "成功更新：" & nOk.ToString() & " 个图框" & vbCrLf &
                "被修改文件：" & nUpdatedFile.ToString() & " 个" & vbCrLf &
                "出错文件：" & errFiles.Count.ToString() & " 个" & vbCrLf &
                "总用时：" & FormatTime(swAll.Elapsed.TotalSeconds) & vbCrLf & vbCrLf &
                "明细报告：" & vbCrLf & reportPath
            MessageBox.Show(fin, "完成", MessageBoxButtons.OK, MessageBoxIcon.Information)
        End Sub

        ' ======================================================
        ' 单张图处理（侧数据库，不经过编辑器）
        ' ======================================================
        Private Shared Function ProcessDatabase(ByVal db As Database, ByVal fname As String,
                ByVal frames As Dictionary(Of String, List(Of FrameSeg)),
                ByVal mapping As Dictionary(Of String, String),
                ByVal results As List(Of String())) As Boolean

            Dim changed As Boolean = False

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)

                ' 第一遍：收集块定义名 + 找出所有布局空间 BTR
                Dim definedNames As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                Dim layoutBtrs As New List(Of BlockTableRecord)()
                For Each obj As Object In bt
                    Dim id As ObjectId = DirectCast(obj, ObjectId)
                    Dim btr As BlockTableRecord = TryCast(tr.GetObject(id, OpenMode.ForRead), BlockTableRecord)
                    If btr Is Nothing Then Continue For
                    If btr.Name IsNot Nothing Then definedNames.Add(btr.Name)
                    If btr.IsLayout Then layoutBtrs.Add(btr)
                Next

                ' 预检：块定义里有没有图框块名？没有就秒退
                Dim hasFrame As Boolean = False
                For Each frameName As String In frames.Keys
                    If definedNames.Contains(frameName) Then
                        hasFrame = True
                        Exit For
                    End If
                Next
                If Not hasFrame Then
                    tr.Commit()
                    Return False
                End If

                ' 逐布局处理
                For Each btr As BlockTableRecord In layoutBtrs
                    Dim lname As String = btr.Name
                    Try
                        Dim lay As Layout = TryCast(tr.GetObject(btr.LayoutId, OpenMode.ForRead), Layout)
                        If lay IsNot Nothing AndAlso Not String.IsNullOrEmpty(lay.LayoutName) Then
                            lname = lay.LayoutName
                        End If
                    Catch
                    End Try

                    ' 单次遍历：图框块 + 文字
                    Dim frameList As New List(Of FrameInst)()
                    Dim textList As New List(Of TextRec)()
                    For Each obj As Object In btr
                        Dim eid As ObjectId = DirectCast(obj, ObjectId)
                        Dim ent As Entity = TryCast(tr.GetObject(eid, OpenMode.ForRead), Entity)
                        If ent Is Nothing Then Continue For

                        Dim br As BlockReference = TryCast(ent, BlockReference)
                        If br IsNot Nothing Then
                            Dim bn As String = br.Name
                            Dim segs As List(Of FrameSeg) = Nothing
                            If bn IsNot Nothing AndAlso frames.TryGetValue(bn, segs) AndAlso segs IsNot Nothing AndAlso segs.Count > 0 Then
                                Try
                                    Dim ext As Extents3d = br.GeometricExtents
                                    If ext.MaxPoint.X > ext.MinPoint.X AndAlso ext.MaxPoint.Y > ext.MinPoint.Y Then
                                        frameList.Add(New FrameInst With {.Name = bn, .MinP = ext.MinPoint, .MaxP = ext.MaxPoint, .Segs = segs})
                                    End If
                                Catch
                                End Try
                            End If
                        ElseIf TypeOf ent Is DBText OrElse TypeOf ent Is MText Then
                            Try
                                Dim ext As Extents3d = ent.GeometricExtents
                                textList.Add(New TextRec With {.Ent = ent, .MinP = ext.MinPoint, .MaxP = ext.MaxPoint, .Content = GetText(ent), .Used = False})
                            Catch
                            End Try
                        End If
                    Next

                    If frameList.Count = 0 Then Continue For

                    ' 每个图框
                    For Each fr As FrameInst In frameList
                        Dim fw As Double = fr.MaxP.X - fr.MinP.X
                        Dim fh As Double = fr.MaxP.Y - fr.MinP.Y
                        Dim segCount As Integer = fr.Segs.Count
                        If segCount < 2 Then
                            results.Add(New String() {fname, lname, fr.Name, "", "", "", "图框配置字段数异常"})
                            Continue For
                        End If

                        ' 归一化坐标 -> 绝对坐标区域（外扩 15% 容差）
                        Dim regions As New List(Of Double())()
                        For Each seg As FrameSeg In fr.Segs
                            Dim w As Double = seg.Maxx - seg.Minx
                            Dim h As Double = seg.Maxy - seg.Miny
                            regions.Add(New Double() {
                                fr.MinP.X + seg.Minx * fw - w * fw * 0.15,
                                fr.MinP.Y + seg.Miny * fh - h * fh * 0.15,
                                fr.MinP.X + seg.Maxx * fw + w * fw * 0.15,
                                fr.MinP.Y + seg.Maxy * fh + h * fh * 0.15})
                        Next

                        ' 每个区域找重叠面积最大的文字
                        'Dim segText As New List(Of TextRec)()
                        'For Each rg As Double() In regions
                        '    Dim best As TextRec = Nothing
                        '    Dim bestOv As Double = 0.0
                        '    For Each rec As TextRec In textList
                        '        If rec.Used Then Continue For
                        '        Dim ov As Double = Overlap(rec.MinP, rec.MaxP, rg(0), rg(1), rg(2), rg(3))
                        '        If ov > 0 AndAlso ov > bestOv Then
                        '            bestOv = ov
                        '            best = rec
                        '        End If
                        '    Next
                        '    segText.Add(best)
                        'Next
                        ' 每个区域找包含率最高的文字（完全在框内的优先）
                        Dim segText As New List(Of TextRec)()
                        For Each rg As Double() In regions
                            Dim best As TextRec = Nothing
                            Dim bestContainment As Double = -1.0
                            For Each rec As TextRec In textList
                                If rec.Used Then Continue For
                                Dim ov As Double = Overlap(rec.MinP, rec.MaxP, rg(0), rg(1), rg(2), rg(3))
                                If ov <= 0 Then Continue For
                                Dim tw As Double = rec.MaxP.X - rec.MinP.X
                                Dim th As Double = rec.MaxP.Y - rec.MinP.Y
                                Dim recArea As Double = tw * th
                                If recArea < 0.001 Then Continue For
                                Dim containment As Double = ov / recArea
                                If containment < 0.8 Then Continue For
                                If containment > bestContainment Then
                                    bestContainment = containment
                                    best = rec
                                End If
                            Next
                            segText.Add(best)
                        Next

                        ' ---- 固定角色：Segment0=图号(写入目标)，Segment1=图名(匹配Excel) ----
                        ' 图框数据库中所有图框类型的 Segment0 都是下方小框(图号)，Segment1 都是上方大框(图名)
                        ' 只用 Segment1 的文字去匹配 Excel，图号文字不参与匹配，杜绝角色反转
                        Dim noRec As TextRec = segText(0)   ' Segment0 = 图号文字（待写入）
                        Dim nameRec As TextRec = segText(1) ' Segment1 = 图名文字（匹配Excel）

                        If nameRec Is Nothing AndAlso noRec Is Nothing Then
                            results.Add(New String() {fname, lname, fr.Name, "", "", "", "图名和图号区域均未找到文字"})
                            Continue For
                        End If

                        If nameRec Is Nothing Then
                            Dim shown As String = If(noRec IsNot Nothing, CleanText(noRec.Content), "")
                            results.Add(New String() {fname, lname, fr.Name, "", shown, "", "图名区域未找到文字，无法匹配"})
                            Continue For
                        End If

                        ' 用图名文字匹配Excel
                        Dim nameKey As String = NormKey(nameRec.Content)
                        If nameKey.Length = 0 OrElse Not mapping.ContainsKey(nameKey) Then
                            results.Add(New String() {fname, lname, fr.Name, CleanText(nameRec.Content), "", "", "图名未在Excel对照表中找到"})
                            nameRec.Used = True
                            Continue For
                        End If

                        Dim newNo As String = mapping(nameKey)

                        If noRec Is Nothing Then
                            results.Add(New String() {fname, lname, fr.Name, CleanText(nameRec.Content), "", newNo, "图号区域没有文字可写入"})
                            nameRec.Used = True
                            Continue For
                        End If

                        Dim oldNo As String = CleanText(noRec.Content)
                        If oldNo = newNo Then
                            results.Add(New String() {fname, lname, fr.Name, CleanText(nameRec.Content), oldNo, newNo, "已是该图号(未变)"})
                            noRec.Used = True
                            nameRec.Used = True
                            Continue For
                        End If

                        Try
                            noRec.Ent.UpgradeOpen()
                            Dim t As DBText = TryCast(noRec.Ent, DBText)
                            If t IsNot Nothing Then
                                t.TextString = newNo
                            Else
                                Dim m As MText = DirectCast(noRec.Ent, MText)
                                m.Contents = newNo
                            End If
                            noRec.Used = True
                            nameRec.Used = True
                            changed = True
                            results.Add(New String() {fname, lname, fr.Name, CleanText(nameRec.Content), oldNo, newNo, "已更新"})
                        Catch ex As System.Exception
                            results.Add(New String() {fname, lname, fr.Name, CleanText(nameRec.Content), oldNo, newNo, "写入失败:" & ex.Message})
                        End Try
                    Next
                Next

                tr.Commit()
            End Using

            Return changed
        End Function

        ' ======================================================
        ' 几何辅助
        ' ======================================================
        Private Shared Function Overlap(ByVal minp As Point3d, ByVal maxp As Point3d,
                                        ByVal x1 As Double, ByVal y1 As Double,
                                        ByVal x2 As Double, ByVal y2 As Double) As Double
            Dim ox As Double = Math.Min(maxp.X, x2) - Math.Max(minp.X, x1)
            Dim oy As Double = Math.Min(maxp.Y, y2) - Math.Max(minp.Y, y1)
            If ox <= 0 OrElse oy <= 0 Then Return 0.0
            Return ox * oy
        End Function

        Private Shared Function GetText(ByVal ent As Entity) As String
            Dim t As DBText = TryCast(ent, DBText)
            If t IsNot Nothing Then Return t.TextString
            Dim m As MText = TryCast(ent, MText)
            If m IsNot Nothing Then Return m.Contents
            Return ""
        End Function

        ' ======================================================
        ' 文字清洗与匹配键
        ' ======================================================
        Private Shared ReadOnly FmtCodeReal As New Regex("\\" & "[A-Za-z][^;\\]{0,40};")
        Private Shared ReadOnly WSCode As New Regex("[\s\u3000]+")

        Public Shared Function CleanText(ByVal s As String) As String
            If String.IsNullOrEmpty(s) Then Return ""
            s = s.Replace("\P", " ").Replace("\~", " ")
            s = FmtCodeReal.Replace(s, "")
            s = s.Replace("{", "").Replace("}", "")
            Return s.Trim()
        End Function

        Public Shared Function NormKey(ByVal s As String) As String
            Return WSCode.Replace(CleanText(s), "")
        End Function

        ' ======================================================
        ' 图框数据库解析
        ' ======================================================
        Private Shared Function ReadTextSmart(ByVal path As String) As String
            Dim bytes As Byte() = File.ReadAllBytes(path)
            If bytes.Length >= 3 AndAlso CInt(bytes(0)) = &HEF AndAlso CInt(bytes(1)) = &HBB AndAlso CInt(bytes(2)) = &HBF Then
                Dim enc As New UTF8Encoding(False, True)
                Return enc.GetString(bytes, 3, bytes.Length - 3)
            End If
            Dim strict As New UTF8Encoding(False, True)
            Try
                Return strict.GetString(bytes)
            Catch
                Return Encoding.GetEncoding("GB18030").GetString(bytes)
            End Try
        End Function

        Private Shared Function LoadFrames(ByVal path As String) As Dictionary(Of String, List(Of FrameSeg))
            Dim raw As String = ReadTextSmart(path)
            Dim frames As New Dictionary(Of String, List(Of FrameSeg))(StringComparer.OrdinalIgnoreCase)
            Dim segs As List(Of FrameSeg) = Nothing

            Using sr As New StringReader(raw)
                Dim line As String = sr.ReadLine()
                While line IsNot Nothing
                    Dim t As String = line.Trim()
                    If t.Length > 0 Then
                        If t.StartsWith("[") Then
                            Dim sec As String = t.Trim("["c, "]"c).Trim()
                            If sec.StartsWith("FrameNameMethod-", StringComparison.OrdinalIgnoreCase) Then
                                Dim nm As String = sec.Substring("FrameNameMethod-".Length).Trim()
                                segs = New List(Of FrameSeg)()
                                frames(nm) = segs
                            Else
                                segs = Nothing
                            End If
                        ElseIf segs IsNot Nothing AndAlso t.Contains("=") Then
                            Dim eq As Integer = t.IndexOf("="c)
                            Dim k As String = t.Substring(0, eq).Trim()
                            Dim v As String = t.Substring(eq + 1).Trim().Trim("'"c).Trim(""""c).Trim()
                            Dim mIdx As Match = Regex.Match(k, "^Segment(\d+)$")
                            If mIdx.Success Then
                                Dim idx As Integer = Integer.Parse(mIdx.Groups(1).Value, CultureInfo.InvariantCulture)
                                While segs.Count <= idx
                                    segs.Add(New FrameSeg())
                                End While
                            Else
                                Dim mPt As Match = Regex.Match(k, "^SegmentPt(Min[xy]|Max[xy])(\d+)$")
                                If mPt.Success Then
                                    Dim idx As Integer = Integer.Parse(mPt.Groups(2).Value, CultureInfo.InvariantCulture)
                                    While segs.Count <= idx
                                        segs.Add(New FrameSeg())
                                    End While
                                    Dim d As Double
                                    If Double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, d) Then
                                        Select Case mPt.Groups(1).Value
                                            Case "Minx" : segs(idx).Minx = d
                                            Case "Miny" : segs(idx).Miny = d
                                            Case "Maxx" : segs(idx).Maxx = d
                                            Case "Maxy" : segs(idx).Maxy = d
                                        End Select
                                    End If
                                End If
                            End If
                        End If
                    End If
                    line = sr.ReadLine()
                End While
            End Using

            ' 过滤坐标不完整的段
            Dim out As New Dictionary(Of String, List(Of FrameSeg))(StringComparer.OrdinalIgnoreCase)
            For Each kv As KeyValuePair(Of String, List(Of FrameSeg)) In frames
                Dim good As New List(Of FrameSeg)()
                For Each s As FrameSeg In kv.Value
                    If s.HasAll() Then good.Add(s)
                Next
                If good.Count > 0 Then out(kv.Key) = good
            Next
            Return out
        End Function

        ' ======================================================
        ' Excel 读取（基于 NPOI，统一处理 .xls / .xlsx）
        ' ======================================================
        Private Shared Function LoadRows(ByVal path As String) As List(Of String())
            Return ReadExcelRows(path)
        End Function

        ' 用 NPOI 读取 Excel（按文件内容自动识别 .xls / .xlsx），取第一个工作表的前 2 列
        Private Shared Function ReadExcelRows(ByVal path As String) As List(Of String())
            Dim rows As New List(Of String())()

            Dim ext As String = System.IO.Path.GetExtension(path).ToLowerInvariant()
            If ext <> ".xls" AndAlso ext <> ".xlsx" Then
                Throw New System.Exception("不支持的 Excel 扩展名：" & ext & "（仅支持 .xls / .xlsx）")
            End If

            Using fs As FileStream = File.OpenRead(path)
                ' WorkbookFactory.Create 会按文件内容自动识别 .xls (HSSF) 或 .xlsx (XSSF)
                Using workbook As IWorkbook = WorkbookFactory.Create(fs)
                    If workbook Is Nothing Then
                        Throw New System.Exception("无法识别该 Excel 文件（既不是 .xls 也不是 .xlsx）")
                    End If

                    If workbook.NumberOfSheets = 0 Then
                        Throw New System.Exception("Excel 文件中没有工作表")
                    End If

                    Dim sheet As ISheet = workbook.GetSheetAt(0)
                    If sheet Is Nothing Then
                        Throw New System.Exception("第一个工作表为空")
                    End If

                    For r As Integer = 0 To sheet.LastRowNum
                        Dim row As IRow = sheet.GetRow(r)
                        If row Is Nothing Then Continue For

                        Dim a As String = GetCellString(row.GetCell(0))
                        Dim b As String = GetCellString(row.GetCell(1))
                        rows.Add(New String() {a, b})
                    Next
                End Using
            End Using
            Return rows
        End Function

        ' 任意类型单元格 → 字符串；整数去小数点；日期格式化为 yyyy-MM-dd
        Private Shared Function GetCellString(ByVal cell As ICell) As String
            If cell Is Nothing Then Return ""

            Select Case cell.CellType
                Case NPOI.SS.UserModel.CellType.String
                    Dim s As String = cell.StringCellValue
                    If s Is Nothing Then Return ""
                    Return s.Trim()

                Case NPOI.SS.UserModel.CellType.Numeric
                    ' 日期单元格也走 Numeric 分支，用 DateUtil 区分
                    If DateUtil.IsCellDateFormatted(cell) Then
                        Try
                            Dim dt As DateTime = If(cell.DateCellValue.HasValue, cell.DateCellValue.Value, DateTime.MinValue)
                            Return dt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                        Catch
                            Return ""
                        End Try
                    End If
                    Dim d As Double = cell.NumericCellValue
                    If d = Math.Floor(d) AndAlso Math.Abs(d) < 1.0E+15 Then
                        Return CLng(d).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    End If
                    Return d.ToString(System.Globalization.CultureInfo.InvariantCulture)

                Case NPOI.SS.UserModel.CellType.Boolean
                    Return cell.BooleanCellValue.ToString()

                Case NPOI.SS.UserModel.CellType.Formula
                    Return GetCellStringFromCached(cell)

                Case NPOI.SS.UserModel.CellType.Blank, NPOI.SS.UserModel.CellType.Error
                    Return ""

                Case Else
                    Return ""
            End Select
        End Function

        ' 公式单元格的缓存结果再走一次归一化
        Private Shared Function GetCellStringFromCached(ByVal cell As ICell) As String
            Select Case cell.CachedFormulaResultType
                Case NPOI.SS.UserModel.CellType.String
                    Dim s As String = cell.StringCellValue
                    If s Is Nothing Then Return ""
                    Return s.Trim()
                Case NPOI.SS.UserModel.CellType.Numeric
                    Dim d As Double = cell.NumericCellValue
                    If d = Math.Floor(d) AndAlso Math.Abs(d) < 1.0E+15 Then
                        Return CLng(d).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    End If
                    Return d.ToString(System.Globalization.CultureInfo.InvariantCulture)
                Case NPOI.SS.UserModel.CellType.Boolean
                    Return cell.BooleanCellValue.ToString()
                Case Else
                    Return ""
            End Select
        End Function

        Private Shared Function BuildMapping(ByVal rows As List(Of String()),
                ByRef dups As List(Of String), ByRef totalRows As Integer) As Dictionary(Of String, String)
            Dim mapping As New Dictionary(Of String, String)()
            dups = New List(Of String)()
            totalRows = 0
            Dim headerWords As String() = {"图号", "图名", "编号", "序号", "名称", "图纸名称", "图别"}
            For Each r As String() In rows
                Dim a As String = If(r.Length > 0, r(0), "")
                Dim b As String = If(r.Length > 1, r(1), "")
                If a = "" AndAlso b = "" Then Continue For
                Dim isHeader As Boolean = False
                For Each w As String In headerWords
                    If a = w OrElse b = w Then isHeader = True : Exit For
                Next
                If isHeader Then Continue For
                totalRows += 1
                Dim key As String = NormKey(b)
                If key = "" Then Continue For
                If mapping.ContainsKey(key) Then
                    If Not dups.Contains(key) Then dups.Add(key)
                Else
                    mapping(key) = a
                End If
            Next
            Return mapping
        End Function

        ' ======================================================
        ' 弹窗（WinForms，失败退回命令行输入）
        ' ======================================================
        'Private Shared Function PickFolder(ByVal ed As Editor, ByVal title As String) As String
        '    Try
        '        Using fbd As New FolderBrowserDialog()
        '            fbd.Description = title
        '            fbd.ShowNewFolderButton = False
        '            If fbd.ShowDialog() = DialogResult.OK Then
        '                Return fbd.SelectedPath
        '            End If
        '            Return Nothing
        '        End Using
        '    Catch
        '        Dim res As PromptResult = ed.GetString(vbLf & title & "（对话框无法显示，请输入完整路径并回车）: ")
        '        If res.Status = PromptStatus.OK Then
        '            Return res.StringResult.Trim().Trim(""""c)
        '        End If
        '        Return Nothing
        '    End Try
        'End Function
        Private Shared Function PickFolder(ByVal ed As Editor, ByVal title As String) As String
            Try
                Using dlg As New OpenFileDialog()
                    dlg.Title = prefix_name & title
                    dlg.FileName = "选择此文件夹"
                    dlg.Filter = "文件夹|*.none"
                    dlg.ValidateNames = False
                    dlg.CheckFileExists = False
                    dlg.CheckPathExists = True
                    dlg.RestoreDirectory = True
                    dlg.InitialDirectory = PathManager.LoadPath("")
                    If dlg.ShowDialog() = DialogResult.OK Then
                        '取目录部分，丢弃伪文件名
                        Dim dirPath As String = System.IO.Path.GetDirectoryName(dlg.FileName)
                        If System.IO.Directory.Exists(dirPath) Then
                            PathManager.SavePath(dirPath) '保存到注册表，下次用
                            Return dirPath
                        End If
                    End If
                End Using
                Return Nothing
            Catch
                '对话框无法弹出（CAD模态、无桌面会话等），退到命令行手动输入路径
                Dim inputPath As String = PromptHelper.GetText(ed, title & " 请输入完整文件夹路径").Trim(""""c)
                If inputPath <> "" Then
                    If System.IO.Directory.Exists(inputPath) Then
                        Return inputPath
                    Else
                        ed.WriteMessage(vbLf & "输入路径不存在！")
                    End If
                End If
                Return Nothing
            End Try
        End Function
        Private Shared Function PickOpenFile(ByVal ed As Editor, ByVal title As String, ByVal filter As String) As String
            Try
                Using ofd As New OpenFileDialog()
                    ofd.Title = prefix_name & title
                    ofd.Filter = filter
                    ofd.CheckFileExists = True
                    ofd.Multiselect = False
                    If ofd.ShowDialog() = DialogResult.OK Then
                        Return ofd.FileName
                    End If
                    Return Nothing
                End Using
            Catch
                Dim inputPath As String = PromptHelper.GetText(ed, title & "（对话框无法显示，请输入完整路径）").Trim(""""c)
                If inputPath = "" Then Return Nothing
                Return inputPath
            End Try
        End Function

        ' ======================================================
        ' 杂项
        ' ======================================================
        Private Shared Function FormatTime(ByVal sec As Double) As String
            Dim s As Integer = CInt(Math.Floor(sec))
            If s < 60 Then Return s.ToString() & "秒"
            Return (s \ 60).ToString() & "分" & (s Mod 60).ToString("00") & "秒"
        End Function

        Private Shared Function CsvField(ByVal s As String) As String
            If s Is Nothing Then Return ""
            If s.Contains(",") OrElse s.Contains("""") OrElse s.Contains(vbCrLf) OrElse s.Contains(vbLf) Then
                Return """" & s.Replace("""", """""") & """"
            End If
            Return s
        End Function

        ' ======================================================
        ' 内部数据类
        ' ======================================================
        Private Class FrameSeg
            Public Minx As Double
            Public Miny As Double
            Public Maxx As Double
            Public Maxy As Double
            Public Sub New()
                Minx = Double.MinValue
                Miny = Double.MinValue
                Maxx = Double.MinValue
                Maxy = Double.MinValue
            End Sub
            Public ReadOnly Property HasAll() As Boolean
                Get
                    Return Minx > Double.MinValue AndAlso Miny > Double.MinValue _
                           AndAlso Maxx > Double.MinValue AndAlso Maxy > Double.MinValue
                End Get
            End Property
        End Class

        Private Class FrameInst
            Public Name As String
            Public MinP As Point3d
            Public MaxP As Point3d
            Public Segs As List(Of FrameSeg)
        End Class

        Private Class TextRec
            Public Ent As Entity
            Public MinP As Point3d
            Public MaxP As Point3d
            Public Content As String
            Public Used As Boolean
        End Class

    End Class

End Namespace
