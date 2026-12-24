Imports System.Collections.Generic
Imports System.Collections.Specialized
Imports System.Drawing
Imports System.Globalization
Imports System.IO
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Windows.Forms
Imports PdfSharp.Pdf
Imports PdfSharp.Pdf.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.PlottingServices
Imports Db = ZwSoft.ZwCAD.DatabaseServices
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 一键打印 PDF 命令：tkpdf。
''' 遍历所选文件夹下全部 dwg 的模型与布局空间，定位带 HW_TK XData（TYPE=图框、型号非空）的闭合多段线，
''' 按 XData 打印序号排序，依图框型号幅面高度与图形方向（横向/纵向）适配出图（宽度随实际加长）；图框打印样式为黑白套黑白 ctb，彩色不套样式表，多图合并为一个 PDF。
''' 出图前弹窗选择当前可用出图设备并记住选择，逐图框打印进度。
''' </summary>
Public Class Command_FramePdf

    Private Const DefaultMarginMm As Double = 2.0
    Private Const NoStyleText As String = "（不套样式表）"
    Private Const DebugLogName As String = "tkpdf_debug.log"

    ''' <summary>临时诊断日志（定位幅面落空环节），写桌面，失败静默。</summary>
    Private Shared Sub DebugLog(msg As String)
        Try
            File.AppendAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DebugLogName),
                               DateTime.Now.ToString("HH:mm:ss.fff") & "  " & msg & vbCrLf)
        Catch
        End Try
    End Sub

    <CommandMethod("TKPDF")>
    Public Sub PlotFramePdf()
        Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
        If ed Is Nothing Then Return
        Try
            MainFlow(ed)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "一键打印 PDF 出错：" & ex.Message)
            MessageBox.Show("程序出错：" & ex.Message, "一键打印 PDF", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub MainFlow(ed As Editor)
        ed.WriteMessage(vbLf & "===== 一键打印 PDF（tkpdf）=====")
        Try
            File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DebugLogName), "")
        Catch
        End Try

        ' 1. 选择图纸文件夹
        Dim folder As String = PickFolder(ed, "选择 DWG 图纸所在文件夹")
        If String.IsNullOrEmpty(folder) Then
            ed.WriteMessage(vbLf & "未选择文件夹，退出。")
            Return
        End If

        Dim dwgFiles As New List(Of String)()
        For Each f As String In Directory.GetFiles(folder, "*.dwg")
            If String.Equals(Path.GetExtension(f), ".dwg", StringComparison.OrdinalIgnoreCase) Then dwgFiles.Add(f)
        Next
        dwgFiles.Sort(StringComparer.Ordinal)
        If dwgFiles.Count = 0 Then
            MessageBox.Show("该文件夹里没有找到 DWG 文件！", "一键打印 PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        ' 2. 选择 PDF 保存位置与文件名
        Dim sfd As New SaveFileDialog()
        sfd.Title = prefix_name & "选择图纸 PDF 文件保存位置"
        sfd.Filter = "PDF 文件 (*.pdf)|*.pdf"
        sfd.FileName = "图册pdf"
        sfd.InitialDirectory = folder
        sfd.OverwritePrompt = False
        If sfd.ShowDialog() <> DialogResult.OK Then
            ed.WriteMessage(vbLf & "已取消保存。")
            Return
        End If
        Dim pdfPath As String = sfd.FileName
        If Not pdfPath.ToLowerInvariant().EndsWith(".pdf") Then pdfPath &= ".pdf"

        Dim overwriteExisting As Boolean = File.Exists(pdfPath)
        If overwriteExisting Then
            If MessageBox.Show("PDF 文件已存在：" & vbCrLf & pdfPath & vbCrLf & "是否覆盖？", "一键打印 PDF",
                               MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then
                ed.WriteMessage(vbLf & "已取消覆盖，退出。")
                Return
            End If
            Dim reason As String = Nothing
            If Not CanOverwritePdf(pdfPath, reason) Then
                MessageBox.Show("该文件被占用或无法覆盖，无法继续打印：" & vbCrLf & pdfPath & vbCrLf & reason,
                                "一键打印 PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                ed.WriteMessage(vbLf & "目标 PDF 无法覆盖（" & reason & "），退出。")
                Return
            End If
        End If

        ' 3. 扫描图框（已打开图纸直接读取当前数据库，不跳过）
        Dim activeDoc As Document = ZwApp.DocumentManager.MdiActiveDocument
        Dim frames As New List(Of FramePlot)()
        Dim heldDbs As New List(Of Db.Database)()
        For Each path As String In dwgFiles
            Dim fn As String = System.IO.Path.GetFileName(path)
            Dim openDoc As Document = FrameHelper.FindOpenDocument(path)
            If openDoc IsNot Nothing Then
                Dim docLock As DocumentLock = Nothing
                Try
                    If activeDoc Is Nothing OrElse Not String.Equals(openDoc.Name, activeDoc.Name, StringComparison.OrdinalIgnoreCase) Then
                        docLock = openDoc.LockDocument()
                    End If
                    ScanDatabase(openDoc.Database, fn, frames)
                    ed.WriteMessage(vbLf & fn & " : 已打开，读取当前图形")
                Catch ex As System.Exception
                    ed.WriteMessage(vbLf & fn & "（已打开）扫描失败：" & ex.Message)
                Finally
                    If docLock IsNot Nothing Then docLock.Dispose()
                End Try
                Continue For
            End If

            Dim db As Db.Database = Nothing
            Try
                db = New Db.Database(False, True)
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndWriteNoShare, True, "")
                heldDbs.Add(db)
                ScanDatabase(db, fn, frames)
            Catch ex As System.Exception
                ed.WriteMessage(vbLf & fn & " 扫描失败：" & ex.Message)
            End Try
        Next

        frames.Sort(Function(a, b) a.Seq.CompareTo(b.Seq))
        If frames.Count = 0 Then
            ReleaseDbs(heldDbs)
            MessageBox.Show("未检索到带图框标记的多段线。", "一键打印 PDF", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        ' 4. 选择出图设备、打印样式与留白，打印并弹窗提示
        Dim opts As PdfPlotOptions = ChoosePlotOptions(ed)
        If opts Is Nothing Then
            ReleaseDbs(heldDbs)
            ed.WriteMessage(vbLf & "已取消出图设置，退出。")
            Return
        End If
        ed.WriteMessage(vbLf & "当前出图设备：" & opts.Device & "，黑白样式：" & opts.BlackStyle & "，彩色样式：" & opts.ColorStyle &
                        "，留白：" & opts.MarginMm.ToString("0.##") & "mm，共 " & frames.Count.ToString() & " 个图框，开始出图 …")
        If Not EnsurePdfOutputWritable(pdfPath, overwriteExisting) Then
            ReleaseDbs(heldDbs)
            ed.WriteMessage(vbLf & "输出 PDF 无法写入，已退出。")
            Return
        End If
        PlotFrames(ed, frames, opts, pdfPath)
        ReleaseDbs(heldDbs)
        ClearPdfPageRotation(pdfPath)

        ed.WriteMessage(vbLf & "出图完成：" & pdfPath)
        MessageBox.Show("出图完成！" & vbCrLf & "图框：" & frames.Count.ToString() & " 个" & vbCrLf & "文件：" & pdfPath,
                        "完成", MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

    ''' <summary>检查已有文件是否可覆盖：非只读，且能独占读写打开（未被 PDF 阅读器等程序占用）。</summary>
    Private Shared Function CanOverwritePdf(pdfPath As String, ByRef reason As String) As Boolean
        reason = ""
        Try
            Dim attrs As FileAttributes = File.GetAttributes(pdfPath)
            If (attrs And FileAttributes.ReadOnly) = FileAttributes.ReadOnly Then
                reason = "文件为只读"
                Return False
            End If
            Using fs As New FileStream(pdfPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
                Return True
            End Using
        Catch ex As System.Exception
            reason = "文件正在被其他程序占用，或没有写入权限"
            Return False
        End Try
    End Function

    ''' <summary>出图前确认输出 PDF 可写：目录存在且有写入权限；已有文件须用户已确认覆盖、仍可覆盖并删除旧文件。</summary>
    Private Shared Function EnsurePdfOutputWritable(pdfPath As String, overwriteConfirmed As Boolean) As Boolean
        Dim dir As String = Path.GetDirectoryName(pdfPath)
        If String.IsNullOrEmpty(dir) OrElse Not Directory.Exists(dir) Then
            MessageBox.Show("PDF 保存目录不存在：" & dir, "一键打印 PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return False
        End If
        If overwriteConfirmed AndAlso File.Exists(pdfPath) Then
            Dim reason As String = Nothing
            If Not CanOverwritePdf(pdfPath, reason) Then
                MessageBox.Show("该文件被占用或无法覆盖，无法继续打印：" & vbCrLf & pdfPath & vbCrLf & reason,
                                "一键打印 PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return False
            End If
            Try
                File.Delete(pdfPath)
            Catch ex As System.Exception
                MessageBox.Show("该文件被占用或无法覆盖，无法继续打印：" & vbCrLf & pdfPath & vbCrLf & ex.Message,
                                "一键打印 PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return False
            End Try
            Return True
        End If
        Return ProbeWritePermission(dir)
    End Function

    ''' <summary>清除 PDF 页面的 /Rotate 标记：中望导出时会把旋转同时写进页面方向，导致显示时又被转回原方向。</summary>
    Private Shared Sub ClearPdfPageRotation(pdfPath As String)
        Dim tmp As String = pdfPath & ".tkpdf_tmp"
        Try
            Dim doc As PdfDocument = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Modify)
            Try
                Dim changed As Boolean = False
                For Each pg As PdfPage In doc.Pages
                    If pg.Rotate <> 0 Then
                        pg.Rotate = 0
                        changed = True
                    End If
                Next
                If Not changed Then Return
                doc.Save(tmp)
            Finally
                doc.Close()
            End Try
            File.Delete(pdfPath)
            File.Move(tmp, pdfPath)
        Catch ex As System.Exception
            DebugLog("清理 PDF 页面旋转标记失败：" & ex.Message)
            Try
                If File.Exists(tmp) Then File.Delete(tmp)
            Catch
            End Try
        End Try
    End Sub

    ''' <summary>在输出目录试写并删除临时文件，确认目录确实可写。</summary>
    Private Shared Function ProbeWritePermission(dir As String) As Boolean
        Dim probe As String = Path.Combine(dir, "tkpdf_write_test_" & Guid.NewGuid().ToString("N") & ".tmp")
        Try
            File.WriteAllText(probe, "")
            File.Delete(probe)
            Return True
        Catch ex As System.Exception
            Try
                If File.Exists(probe) Then File.Delete(probe)
            Catch
            End Try
            MessageBox.Show("PDF 保存目录没有写入权限：" & dir & vbCrLf & ex.Message,
                            "一键打印 PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return False
        End Try
    End Function

    Private Shared Sub ReleaseDbs(dbs As List(Of Db.Database))
        For Each db As Db.Database In dbs
            Try
                db.Dispose()
            Catch
            End Try
        Next
    End Sub

    ''' <summary>扫描侧数据库全部布局空间，归集带 HW_TK 标记的图框。</summary>
    Private Shared Sub ScanDatabase(db As Db.Database, fname As String, frames As List(Of FramePlot))
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            For Each obj As Object In bt
                Dim btr As BlockTableRecord = TryCast(tr.GetObject(DirectCast(obj, ObjectId), OpenMode.ForRead), BlockTableRecord)
                If btr Is Nothing OrElse Not btr.IsLayout Then Continue For

                Dim lay As Layout = TryCast(tr.GetObject(btr.LayoutId, OpenMode.ForRead), Layout)
                Dim lname As String = If(lay IsNot Nothing AndAlso Not String.IsNullOrEmpty(lay.LayoutName), lay.LayoutName, btr.Name)
                Dim modelType As Boolean = If(lay IsNot Nothing, lay.ModelType, False)

                For Each oid As ObjectId In btr
                    Dim ent As Entity = TryCast(tr.GetObject(oid, OpenMode.ForRead), Entity)
                    If ent Is Nothing Then Continue For
                    Dim frame As FramePlot = TryGetFrame(tr, ent)
                    If frame IsNot Nothing Then
                        frame.LayoutId = btr.LayoutId
                        frame.ModelType = modelType
                        frame.Source = fname
                        frame.LayoutName = lname
                        frames.Add(frame)
                    End If
                Next
            Next
            tr.Commit()
        End Using
    End Sub

    ''' <summary>读取图框 XData：首尾相连、TYPE=图框 且 MODEL 非空；不符合返回 Nothing。</summary>
    Private Shared Function TryGetFrame(tr As Transaction, ent As Entity) As FramePlot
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

        Dim seqN As Integer
        If Not Integer.TryParse(fd.Seq, seqN) Then seqN = Integer.MaxValue
        Return New FramePlot With {.Model = fd.Model, .Name = fd.Name, .No = fd.No, .Seq = seqN, .Style = fd.Style,
                                   .Orientation = fd.Orientation, .Extents = ext}
    End Function

    ''' <summary>按图框型号取目标幅面高度（mm，短边为高）。</summary>
    Private Shared Function ModelHeightMm(model As String) As Double
        Select Case model.Trim().ToUpperInvariant()
            Case "A0" : Return 841.0
            Case "A1" : Return 594.0
            Case "A2" : Return 420.0
            Case "A3" : Return 297.0
            Case "A4" : Return 210.0
            Case Else : Return 420.0
        End Select
    End Function

    ''' <summary>计算单张图框的出图参数：图框外扩留白为打印范围，该范围短边缩放到型号标准高度，同比例得页面宽高（mm）。</summary>
    Private Shared Sub CalcPaper(f As FramePlot, marginMm As Double, ByRef scaleMmPerUnit As Double, ByRef paperW As Double, ByRef paperH As Double)
        Dim e As Extents3d = f.Extents
        Dim geoW As Double = e.MaxPoint.X - e.MinPoint.X
        Dim geoH As Double = e.MaxPoint.Y - e.MinPoint.Y
        Dim shortSide As Double = Math.Min(geoW, geoH)
        Dim longSide As Double = Math.Max(geoW, geoH)
        paperH = ModelHeightMm(f.Model)
        scaleMmPerUnit = (paperH - marginMm * 2.0) / shortSide
        ' 向上取到 0.01mm，保证纸张不小于打印范围
        paperW = Math.Ceiling((longSide * scaleMmPerUnit + marginMm * 2.0) * 100.0) / 100.0
    End Sub

    ''' <summary>按图形方向决定旋转与纸张宽高：横向不旋转；纵向把图框逆时针旋转 90°（Degrees270），并按旋转后的范围确定纸张横纵。</summary>
    Private Shared Function CalcPageSize(f As FramePlot, paperLong As Double, paperShort As Double,
                                         ByRef pageW As Double, ByRef pageH As Double) As Db.PlotRotation
        Dim e As Extents3d = f.Extents
        Dim geoLandscape As Boolean = (e.MaxPoint.X - e.MinPoint.X) >= (e.MaxPoint.Y - e.MinPoint.Y)
        Dim rotate As Boolean = (f.Orientation = FrameHelper.OrientPortrait)
        Dim pagePortrait As Boolean = (geoLandscape = rotate)
        If pagePortrait Then
            pageW = paperShort
            pageH = paperLong
        Else
            pageW = paperLong
            pageH = paperShort
        End If
        Return If(rotate, Db.PlotRotation.Degrees270, Db.PlotRotation.Degrees000)
    End Function

    ''' <summary>定位当前用户 ZWCAD 配置目录下的 Plotters 目录。</summary>
    Private Shared Function FindPlotterDir() As String
        Try
            Dim root As String = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZWSOFT", "ZWCAD")
            If Directory.Exists(root) Then
                For Each verDir As String In Directory.GetDirectories(root)
                    For Each langDir As String In Directory.GetDirectories(verDir)
                        Dim plotDir As String = Path.Combine(langDir, "Plotters")
                        If Directory.Exists(plotDir) Then Return plotDir
                    Next
                Next
            End If
        Catch
        End Try
        Return Nothing
    End Function

    ''' <summary>定位 ZWCAD 内置 PDF 绘图仪配置（.pc5）；优先带 PMP 自定义加长幅面的设备，不选系统打印机。</summary>
    Private Shared Function ResolvePdfDevice() As String
        Dim candidates As String() = {"ZWPLOT_PDF.pc5", "M_PDF.pc5", "DWG to PDF.pc5", "ZWCAD PDF(General Documentation).pc5"}
        Dim found As String = Nothing
        Dim plotDir As String = FindPlotterDir()
        If plotDir IsNot Nothing Then
            For Each cand As String In candidates
                If File.Exists(Path.Combine(plotDir, cand)) Then found = cand : Exit For
            Next
        End If
        If found Is Nothing Then found = "DWG to PDF.pc5"
        DebugLog("选中内置 PDF 绘图仪: " & found)
        Return found
    End Function

    Private Const PdfDeviceSetting As String = "TkPdfDevice"
    Private Shared ReadOnly PdfDeviceCandidates As String() = {
        "ZWPLOT_PDF.pc5", "DWG To PDF.pc3", "M_PDF.pc5", "DWG to PDF.pc5", "ZWCAD PDF(General Documentation).pc5"}

    ''' <summary>弹窗选择出图设备、黑白/彩色打印样式与留白；设备选择写入注册表记住。</summary>
    Private Shared Function ChoosePlotOptions(ed As Editor) As PdfPlotOptions
        Dim devices As New List(Of String)()
        Try
            Dim sc As StringCollection = PlotSettingsValidator.Current.GetPlotDeviceList()
            If sc IsNot Nothing Then
                For Each raw As String In sc
                    Dim nm As String = If(raw, "").Trim()
                    If nm = "" OrElse nm.Equals("None", StringComparison.OrdinalIgnoreCase) Then Continue For
                    If Not devices.Exists(Function(x) String.Equals(x, nm, StringComparison.OrdinalIgnoreCase)) Then devices.Add(nm)
                Next
            End If
        Catch ex As System.Exception
            DebugLog("枚举出图设备失败：" & Detail(ex))
        End Try
        If devices.Count = 0 Then devices.Add(ResolvePdfDevice())

        Dim last As String = PathManager.LoadSetting(PdfDeviceSetting, "")
        devices.Sort(Function(a, b)
                         Dim ra As Integer = DeviceRank(a, last)
                         Dim rb As Integer = DeviceRank(b, last)
                         If ra <> rb Then Return ra.CompareTo(rb)
                         Return String.Compare(a, b, StringComparison.OrdinalIgnoreCase)
                     End Function)

        Dim styleNames As List(Of String) = CollectStyleSheetNames()
        Using dlg As New PdfDeviceForm(devices, devices(0), styleNames)
            If dlg.ShowDialog() <> DialogResult.OK Then Return Nothing
            Dim opts As PdfPlotOptions = dlg.Result
            If String.IsNullOrEmpty(opts.Device) Then Return Nothing
            PathManager.SaveSetting(PdfDeviceSetting, opts.Device)
            Return opts
        End Using
    End Function

    ''' <summary>枚举当前 CAD 可用的 .ctb 打印样式表名（去重、去路径）。</summary>
    Private Shared Function CollectStyleSheetNames() As List(Of String)
        Dim names As New List(Of String)()
        If Not names.Exists(Function(x) String.Equals(x, FrameHelper.BlackCtb, StringComparison.OrdinalIgnoreCase)) Then
            names.Add(FrameHelper.BlackCtb)
        End If
        Try
            Dim list As StringCollection = PlotSettingsValidator.Current.GetPlotStyleSheetList()
            If list IsNot Nothing Then
                For Each item As String In list
                    Dim nm As String = If(item, "").Trim()
                    If nm = "" Then Continue For
                    nm = Path.GetFileName(nm)
                    If nm = "" Then Continue For
                    If Not names.Exists(Function(x) String.Equals(x, nm, StringComparison.OrdinalIgnoreCase)) Then names.Add(nm)
                Next
            End If
        Catch ex As System.Exception
            DebugLog("枚举打印样式表失败：" & Detail(ex))
        End Try
        Return names
    End Function

    Private Shared Function DeviceRank(name As String, last As String) As Integer
        If Not String.IsNullOrEmpty(last) AndAlso String.Equals(name, last, StringComparison.OrdinalIgnoreCase) Then Return 0
        For i As Integer = 0 To PdfDeviceCandidates.Length - 1
            If String.Equals(name, PdfDeviceCandidates(i), StringComparison.OrdinalIgnoreCase) Then Return 10 + i
        Next
        If name.IndexOf("PDF", StringComparison.OrdinalIgnoreCase) >= 0 Then Return 100
        Return 200
    End Function

    ''' <summary>打印进度中的图框标题：【图名】（ 图号 ）；缺失的项省略，都为空时退回文件名/布局。</summary>
    Private Shared Function FrameCaption(f As FramePlot) As String
        Dim nm As String = If(f.Name, "").Trim()
        Dim no As String = If(f.No, "").Trim()
        If nm <> "" AndAlso no <> "" Then Return "【" & nm & "】（ " & no & " ）"
        If nm <> "" Then Return "【" & nm & "】"
        If no <> "" Then Return "（ " & no & " ）"
        Return "【" & If(Not String.IsNullOrEmpty(f.Source), f.Source, "图框") & " / " & f.LayoutName & "】"
    End Function

    ''' <summary>把各图框的精确页面尺寸写入 ZWPLOT_PDF.pmp：以安装目录默认幅面为底，追加短边=标准高度的精确幅面条目。</summary>
    Private Shared Sub PrepareCustomPaper(frames As List(Of FramePlot), marginMm As Double)
        Try
            Dim plotDir As String = FindPlotterDir()
            If plotDir Is Nothing Then Exit Sub
            Dim pmpPath As String = Path.Combine(plotDir, "PMP Files", "ZWPLOT_PDF.pmp")
            Dim lang As String = Path.GetFileName(Path.GetDirectoryName(plotDir))
            Dim exeDir As String = Path.GetDirectoryName(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName)
            Dim tplPath As String = Path.Combine(exeDir, "UserDataCache", lang, "Plotters", "PMP Files", "ZWPLOT_PDF.pmp")
            If Not File.Exists(tplPath) Then
                DebugLog("未找到 PMP 模板：" & tplPath)
                Exit Sub
            End If

            Dim gbk As Encoding = Encoding.GetEncoding(936)
            Dim inv As CultureInfo = CultureInfo.InvariantCulture
            Dim text As String = File.ReadAllText(tplPath, gbk)
            Dim sizes As New List(Of Double())()
            For Each m As Match In Regex.Matches(text, "(?m)^paper_name\d+=UserDefinedMetric \(([0-9.]+) x ([0-9.]+)")
                Dim a As Double, b As Double
                If Double.TryParse(m.Groups(1).Value, NumberStyles.Float, inv, a) AndAlso
                   Double.TryParse(m.Groups(2).Value, NumberStyles.Float, inv, b) Then
                    sizes.Add(New Double() {a, b})
                End If
            Next

            Dim userdef As Integer = 0
            Dim mc As Match = Regex.Match(text, "(?m)^userdef_num=(\d+)")
            If mc.Success Then Integer.TryParse(mc.Groups(1).Value, userdef)

            Dim sb As New StringBuilder()
            Dim added As Integer = 0
            For Each f As FramePlot In frames
                Dim scaleMm As Double, paperLong As Double, paperShort As Double, pageW As Double, pageH As Double
                CalcPaper(f, marginMm, scaleMm, paperLong, paperShort)
                CalcPageSize(f, paperLong, paperShort, pageW, pageH)
                If sizes.Exists(Function(sz) Math.Abs(sz(0) - pageW) < 0.01 AndAlso Math.Abs(sz(1) - pageH) < 0.01) Then Continue For
                sizes.Add(New Double() {pageW, pageH})
                sb.Append(vbCrLf).Append(PmpEntry(userdef + added, pageW, pageH))
                added += 1
            Next
            If added = 0 Then Exit Sub

            text = Regex.Replace(text, "(?m)^userdef_num=\d+", "userdef_num=" & (userdef + added).ToString()) & sb.ToString()
            Dim bak As String = pmpPath & ".tkpdf_bak"
            If File.Exists(pmpPath) AndAlso Not File.Exists(bak) Then File.Copy(pmpPath, bak, True)
            File.WriteAllText(pmpPath, text, gbk)
            DebugLog($"写入自定义幅面 {added} 项（共 {userdef + added}）：{pmpPath}")
        Catch ex As System.Exception
            DebugLog("写入自定义幅面失败：" & ex.Message)
        End Try
    End Sub

    ''' <summary>按模板格式拼一条 PMP 自定义幅面条目（整张可打印，无内缩）。</summary>
    Private Shared Function PmpEntry(idx As Integer, w As Double, h As Double) As String
        Dim inv As CultureInfo = CultureInfo.InvariantCulture
        Dim lines As String() = {
            String.Format(inv, "paper_name{0}=UserDefinedMetric ({1:0.00} x {2:0.00} 毫米)", idx, w, h),
            String.Format(inv, "paper_local_name{0}=TKPDF_{1:0.00}x{2:0.00}", idx, w, h),
            String.Format(inv, "size_x{0}={1:0.000000}", idx, w),
            String.Format(inv, "size_y{0}={1:0.000000}", idx, h),
            String.Format(inv, "llx{0}=0.000000", idx),
            String.Format(inv, "lly{0}=0.000000", idx),
            String.Format(inv, "urx{0}={1:0.000000}", idx, w),
            String.Format(inv, "ury{0}={1:0.000000}", idx, h),
            String.Format(inv, "actual_x{0}={1:0.000000}", idx, w),
            String.Format(inv, "actual_y{0}={1:0.000000}", idx, h),
            String.Format(inv, "area{0}={1:0.000000}", idx, w * h),
            String.Format(inv, "Unit{0}=1", idx)
        }
        Return String.Join(vbCrLf, lines)
    End Function

    ''' <summary>在同一个发布引擎会话内把全部图框依次出到合并 PDF。</summary>
    Private Shared Sub PlotFrames(ed As Editor, frames As List(Of FramePlot), opts As PdfPlotOptions, pdfPath As String)
        PrepareCustomPaper(frames, opts.MarginMm)
        Dim settingsValidator As PlotSettingsValidator = PlotSettingsValidator.Current
        Dim infoValidator As New PlotInfoValidator()
        ' 标准幅面匹配不到时，允许按目标尺寸生成临时自定义幅面（不写入 PMP），兼容加长图
        infoValidator.MediaMatchingPolicy = MatchingPolicy.MatchEnabledTemporaryCustom
        Dim engine As PlotEngine = PlotFactory.CreatePublishEngine()
        Dim lastIdx As Integer = frames.Count - 1

        Dim headInfo As PlotInfo
        Try
            headInfo = PrepareInfo(settingsValidator, infoValidator, frames(0), opts)
        Catch ex As System.Exception
            engine.Destroy()
            Throw New System.Exception("构造首页出图设置失败：" & Detail(ex), ex)
        End Try

        Try
            DebugLog("开始发布：输出=" & pdfPath & "，设备=" & opts.Device)
            engine.BeginPlot(Nothing, Nothing)
            DebugLog("BeginPlot 完成")
            engine.BeginDocument(headInfo, app_name_simple & " 图框汇总", Nothing, 1, True, pdfPath)
            DebugLog("BeginDocument 完成")
        Catch ex As System.Exception
            DebugLog("启动发布引擎失败：" & Detail(ex) & "，输出=" & pdfPath)
            engine.Destroy()
            Throw New System.Exception("启动发布引擎失败（输出：" & pdfPath & "）：" & Detail(ex), ex)
        End Try

        Try
            Using prog As New PdfProgressForm(frames.Count)
                prog.Show()
                Try
                    For i As Integer = 0 To lastIdx
                        Dim f As FramePlot = frames(i)
                        Dim msg As String = "正在打印" & (i + 1).ToString() & "/" & frames.Count.ToString() & "  " & FrameCaption(f)
                        prog.SetProgress(msg, i + 1, frames.Count)
                        ed.WriteMessage(vbLf & msg & vbCrLf)
                        Try
                            Dim info As PlotInfo = PrepareInfo(settingsValidator, infoValidator, f, opts)
                            engine.BeginPage(New PlotPageInfo(), info, i = lastIdx, Nothing)
                            engine.BeginGenerateGraphics(Nothing)
                            engine.EndGenerateGraphics(Nothing)
                            engine.EndPage(Nothing)
                        Catch ex As System.Exception
                            ed.WriteMessage(vbLf & "跳过：" & f.Source & " / " & f.LayoutName & "（" & Detail(ex) & "）" & vbCrLf)
                        End Try
                    Next
                Finally
                    prog.Close()
                End Try
            End Using
        Finally
            engine.EndDocument(Nothing)
            engine.EndPlot(Nothing)
            engine.Destroy()
        End Try
    End Sub

    ''' <summary>构造单页出图信息：出图设置 + 布局 + 校验。</summary>
    Private Shared Function PrepareInfo(v As PlotSettingsValidator, infoValidator As PlotInfoValidator,
                                        f As FramePlot, opts As PdfPlotOptions) As PlotInfo
        Dim settings As PlotSettings = BuildSettings(v, f, f.ModelType, opts)
        Dim info As New PlotInfo()
        info.Layout = f.LayoutId
        info.OverrideSettings = settings
        Try
            infoValidator.Validate(info)
        Catch ex As System.Exception
            Throw New System.Exception("[校验出图信息] " & Detail(ex), ex)
        End Try
        DebugLog($"{f.Source}/{f.LayoutName} 校验后 幅面=[{settings.CanonicalMediaName}] 纸张={settings.PlotPaperSize.X:0.0}x{settings.PlotPaperSize.Y:0.0}")
        Return info
    End Function

    Private Shared Function Detail(ex As System.Exception) As String
        Dim msg As String = ex.Message
        If ex.InnerException IsNot Nothing Then msg &= " / " & ex.InnerException.Message
        Return msg
    End Function

    ''' <summary>按图框范围、型号高度与用户留白构造出图设置；出错时抛出失败步骤方便定位。</summary>
    Private Shared Function BuildSettings(v As PlotSettingsValidator, f As FramePlot, modelType As Boolean, opts As PdfPlotOptions) As PlotSettings
        Dim e As Extents3d = f.Extents
        Dim geoW As Double = e.MaxPoint.X - e.MinPoint.X
        Dim geoH As Double = e.MaxPoint.Y - e.MinPoint.Y
        Dim scaleMmPerUnit As Double, paperLong As Double, paperShort As Double, pageW As Double, pageH As Double
        CalcPaper(f, opts.MarginMm, scaleMmPerUnit, paperLong, paperShort)
        Dim rotation As Db.PlotRotation = CalcPageSize(f, paperLong, paperShort, pageW, pageH)
        Dim marginUnit As Double = opts.MarginMm / scaleMmPerUnit

        Dim s As New PlotSettings(modelType)
        Dim stepName As String = "设置出图设备"
        Try
            ' 媒体名传 Nothing（默认媒体），兼容只接受空引用的情形再退回空串
            Try
                v.SetPlotConfigurationName(s, opts.Device, Nothing)
            Catch
                v.SetPlotConfigurationName(s, Path.GetFileNameWithoutExtension(opts.Device), "")
            End Try
            v.RefreshLists(s)
            stepName = "设置纸张单位"
            v.SetPlotPaperUnits(s, Db.PlotPaperUnit.Millimeters)
            stepName = "设置出图范围类型"
            v.SetPlotType(s, Db.PlotType.Window)
            stepName = "设置窗口范围"
            v.SetPlotWindowArea(s, New Extents2d(e.MinPoint.X - marginUnit, e.MinPoint.Y - marginUnit,
                                                e.MaxPoint.X + marginUnit, e.MaxPoint.Y + marginUnit))
            stepName = "设置居中出图"
            v.SetPlotCentered(s, True)
            stepName = "设置出图方向"
            v.SetPlotRotation(s, rotation)
            stepName = "设置打印样式表"
            ApplyStyleSheet(v, s, f.Style, opts)
            stepName = "设置布满图纸比例"
            v.SetUseStandardScale(s, True)
            v.SetStdScaleType(s, Db.StdScaleType.ScaleToFit)
            stepName = "匹配纸张幅面"
            Dim mediaName As String = ChooseMedia(v, s, pageW, pageH)
            If mediaName <> "" Then
                v.SetCanonicalMediaName(s, mediaName)
            Else
                v.SetClosestMediaName(s, pageW, pageH, Db.PlotPaperUnit.Millimeters, False)
            End If
            DebugLog($"{f.Source}/{f.LayoutName} 型号={f.Model} 方向={f.Orientation} 旋转={rotation} 几何={geoW:0.0}x{geoH:0.0} 比例={scaleMmPerUnit:0.000} 目标={pageW:0.00}x{pageH:0.00}mm 选中=[{mediaName}] 设置后 幅面=[{s.CanonicalMediaName}] 纸张={s.PlotPaperSize.X:0.0}x{s.PlotPaperSize.Y:0.0}")
        Catch ex As System.Exception
            Throw New System.Exception("[" & stepName & "] " & Detail(ex), ex)
        End Try
        Return s
    End Function

    
    ''' <summary>选短边等于型号标准高度、长边能容纳页面长边的幅面，优先与目标纸张同方向（横/纵）；匹配不到返回空串。</summary>
    Private Shared Function ChooseMedia(v As PlotSettingsValidator, s As PlotSettings, pageW As Double, pageH As Double) As String
        Dim list As StringCollection
        Try
            list = v.GetCanonicalMediaNameList(s)
        Catch
            Return ""
        End Try
        If list Is Nothing OrElse list.Count = 0 Then
            DebugLog("媒体列表为空")
            Return ""
        End If

        Dim pageShort As Double = Math.Min(pageW, pageH)
        Dim pageLong As Double = Math.Max(pageW, pageH)
        Dim wantPortrait As Boolean = pageH > pageW
        Dim best As String = ""
        Dim bestLong As Double = Double.MaxValue
        Dim fallback As String = ""
        Dim fallbackLong As Double = Double.MaxValue
        For Each name As String In list
            Dim wh As Double() = ParseMediaSize(name)
            If wh Is Nothing Then Continue For
            Dim mw As Double = wh(0)
            Dim mh As Double = wh(1)
            Dim mShort As Double = Math.Min(mw, mh)
            Dim mLong As Double = Math.Max(mw, mh)
            If Math.Abs(mShort - pageShort) > 0.3 Then Continue For
            If mLong < pageLong - 0.05 Then Continue For
            Dim sameOrient As Boolean = Math.Abs(mw - mh) < 0.01 OrElse (mh > mw) = wantPortrait
            If sameOrient AndAlso mLong < bestLong Then
                bestLong = mLong
                best = name
            ElseIf mLong < fallbackLong Then
                fallbackLong = mLong
                fallback = name
            End If
        Next
        If best = "" Then best = fallback
        If best = "" Then DebugLog($"未匹配 {pageW:0.00}x{pageH:0.00} 幅面（媒体 {list.Count} 项）")
        Return best
    End Function

    ''' <summary>从幅面规范名解析宽高（mm）；英寸名换算为毫米。解析失败返回 Nothing。</summary>
    Private Shared Function ParseMediaSize(name As String) As Double()
        If String.IsNullOrEmpty(name) Then Return Nothing
        Dim nums As New List(Of Double)
        For Each m As Match In Regex.Matches(name, "[0-9]+(?:\.[0-9]+)?")
            Dim val As Double
            If Double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, val) Then nums.Add(val)
        Next
        If nums.Count < 2 Then Return Nothing
        Dim w As Double = nums(0)
        Dim h As Double = nums(1)
        If name.ToLowerInvariant().Contains("inch") Then
            w *= 25.4
            h *= 25.4
        End If
        If w <= 0 OrElse h <= 0 Then Return Nothing
        Return New Double() {w, h}
    End Function

    ''' <summary>按图框黑白/彩色取窗口中的样式表：非空按样式打印，空则关闭按样式打印；同时输出对象线宽。</summary>
    Private Shared Sub ApplyStyleSheet(v As PlotSettingsValidator, s As PlotSettings, style As String, opts As PdfPlotOptions)
        Dim styleTable As String = If(style = FrameHelper.StyleColor, opts.ColorStyle, opts.BlackStyle).Trim()
        If styleTable = "" Then
            Try
                v.SetCurrentStyleSheet(s, "")
            Catch
            End Try
            s.PlotPlotStyles = False
        Else
            v.SetCurrentStyleSheet(s, FindStyleSheet(v, styleTable))
            s.PlotPlotStyles = True
        End If
        s.PrintLineweights = opts.PrintLineweights
    End Sub

    ''' <summary>从 CAD 打印样式表列表定位样式表全路径，找不到再在用户配置目录里找，最后回退文件名。</summary>
    Private Shared Function FindStyleSheet(v As PlotSettingsValidator, fileName As String) As String
        Dim baseName As String = Path.GetFileName(fileName.Trim())
        If baseName = "" Then baseName = fileName.Trim()
        Try
            For Each item As String In v.GetPlotStyleSheetList()
                If item IsNot Nothing AndAlso
                   String.Equals(Path.GetFileName(item), baseName, StringComparison.OrdinalIgnoreCase) Then
                    Return item
                End If
            Next
        Catch
        End Try
        Try
            Dim root As String = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZWSOFT\ZWCAD")
            If Directory.Exists(root) Then
                For Each hit As String In Directory.GetFiles(root, baseName, SearchOption.AllDirectories)
                    Return hit
                Next
            End If
        Catch
        End Try
        If File.Exists(fileName.Trim()) Then Return fileName.Trim()
        Return baseName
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
                    Dim dirPath As String = Path.GetDirectoryName(dlg.FileName)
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

    ''' <summary>一键打印 PDF 设置：设备、黑白/彩色打印样式表、留白(mm)。</summary>
    Private Class PdfPlotOptions
        Public Device As String = ""
        Public BlackStyle As String = FrameHelper.BlackCtb
        Public ColorStyle As String = ""
        Public MarginMm As Double = DefaultMarginMm
        Public PrintLineweights As Boolean = False
    End Class

    ''' <summary>出图设置弹窗：设备下拉、黑白/彩色打印样式（可下拉选择或输入，留空不套）、留白(mm)。</summary>
    Private Class PdfDeviceForm
        Inherits Form

        Private ReadOnly _cboDevice As ComboBox
        Private ReadOnly _cboBlack As ComboBox
        Private ReadOnly _cboColor As ComboBox
        Private ReadOnly _numMargin As NumericUpDown
        Private ReadOnly _chkLineweights As CheckBox
        Private ReadOnly _result As New PdfPlotOptions()

        Public ReadOnly Property Result As PdfPlotOptions
            Get
                Return _result
            End Get
        End Property

        Public Sub New(devices As List(Of String), selectedDevice As String, styleNames As List(Of String))
            ApplyWindowIcon(Me)
            Me.Text = prefix_name & "一键打印 PDF 设置"
            Me.StartPosition = FormStartPosition.CenterScreen
            Me.FormBorderStyle = FormBorderStyle.FixedDialog
            Me.MaximizeBox = False
            Me.MinimizeBox = False
            Me.ClientSize = New Size(460, 256)
            Me.ShowInTaskbar = False

            Dim lblW As Integer = 100
            Dim ctlLeft As Integer = 120
            Dim ctlW As Integer = 320

            Me.Controls.Add(New Label() With {.Text = "出图设备：", .Location = New Point(14, 8), .Size = New Size(lblW, 24), .TextAlign = ContentAlignment.MiddleLeft})
            _cboDevice = MakeCombo(devices, False, ctlLeft, 8, ctlW)
            Dim idx As Integer = 0
            For i As Integer = 0 To devices.Count - 1
                If String.Equals(devices(i), selectedDevice, StringComparison.OrdinalIgnoreCase) Then idx = i : Exit For
            Next
            If _cboDevice.Items.Count > 0 Then _cboDevice.SelectedIndex = idx
            Me.Controls.Add(_cboDevice)

            Me.Controls.Add(New Label() With {.Text = "黑白打印样式：", .Location = New Point(14, 42), .Size = New Size(lblW, 24), .TextAlign = ContentAlignment.MiddleLeft})
            _cboBlack = MakeCombo(styleNames, True, ctlLeft, 42, ctlW)
            _cboBlack.Text = FrameHelper.BlackCtb
            Me.Controls.Add(_cboBlack)

            Me.Controls.Add(New Label() With {.Text = "彩色打印样式：", .Location = New Point(14, 76), .Size = New Size(lblW, 24), .TextAlign = ContentAlignment.MiddleLeft})
            _cboColor = MakeCombo(styleNames, True, ctlLeft, 76, ctlW)
            _cboColor.SelectedIndex = -1
            _cboColor.Text = ""
            Me.Controls.Add(_cboColor)

            Me.Controls.Add(New Label() With {.Text = "留白(mm)：", .Location = New Point(14, 110), .Size = New Size(lblW, 26), .TextAlign = ContentAlignment.MiddleLeft})
            _numMargin = New NumericUpDown() With {
                .Location = New Point(ctlLeft, 110), .Size = New Size(100, 26),
                .DecimalPlaces = 1, .Minimum = 0, .Maximum = 20, .Increment = 0.5D,
                .Value = CDec(DefaultMarginMm), .TextAlign = HorizontalAlignment.Right}
            Me.Controls.Add(_numMargin)
            _chkLineweights = New CheckBox() With {.Text = "打印对象线宽", .Location = New Point(14, 144), .Size = New Size(180, 22), .Checked = False}
            Me.Controls.Add(_chkLineweights)

            Me.Controls.Add(New Label() With {.Text = "图框外扩留白 0～20mm；样式留空表示不套样式表。",
                                              .Location = New Point(14, 172), .Size = New Size(432, 20), .ForeColor = SystemColors.GrayText})

            Dim btnOk As New Button() With {.Text = "确定", .Location = New Point(266, 212), .Size = New Size(84, 28)}
            Dim btnCancel As New Button() With {.Text = "取消", .Location = New Point(360, 212), .Size = New Size(84, 28), .DialogResult = DialogResult.Cancel}
            AddHandler btnOk.Click, AddressOf OnOkClick
            Me.Controls.Add(btnOk)
            Me.Controls.Add(btnCancel)
            Me.AcceptButton = btnOk
            Me.CancelButton = btnCancel
        End Sub

        Private Shared Function MakeCombo(items As List(Of String), editable As Boolean, left As Integer, top As Integer, width As Integer) As ComboBox
            Dim cbo As New ComboBox() With {
                .Location = New Point(left, top), .Size = New Size(width, 24),
                .DropDownStyle = If(editable, ComboBoxStyle.DropDown, ComboBoxStyle.DropDownList)}
            If items IsNot Nothing Then
                For Each s As String In items
                    cbo.Items.Add(s)
                Next
            End If
            Return cbo
        End Function

        Private Sub OnOkClick(sender As Object, e As EventArgs)
            _numMargin.Validate()
            _result.Device = If(_cboDevice.SelectedItem Is Nothing, "", _cboDevice.SelectedItem.ToString())
            _result.BlackStyle = NormalizeStyle(_cboBlack.Text)
            _result.ColorStyle = NormalizeStyle(_cboColor.Text)
            _result.MarginMm = Convert.ToDouble(_numMargin.Value)
            _result.PrintLineweights = _chkLineweights.Checked
            Me.DialogResult = DialogResult.OK
        End Sub

        Private Shared Function NormalizeStyle(s As String) As String
            Dim v As String = If(s, "").Trim()
            If v = NoStyleText Then Return ""
            Return v
        End Function
    End Class

    ''' <summary>出图进度小窗口：逐页刷新当前打印进度。</summary>
    Private Class PdfProgressForm
        Inherits Form

        Private ReadOnly _lblMsg As Label
        Private ReadOnly _bar As ProgressBar

        Public Sub New(total As Integer)
            Me.Text = prefix_name & "一键打印 PDF"
            Me.FormBorderStyle = FormBorderStyle.FixedSingle
            Me.ControlBox = False
            Me.StartPosition = FormStartPosition.CenterScreen
            Me.ShowInTaskbar = False
            Me.TopMost = True
            Me.ClientSize = New Size(560, 96)
            _lblMsg = New Label() With {
                .Location = New Point(12, 12), .Size = New Size(536, 42),
                .TextAlign = ContentAlignment.MiddleLeft, .AutoEllipsis = True, .Text = "准备打印…"}
            _bar = New ProgressBar() With {
                .Location = New Point(12, 60), .Size = New Size(536, 18),
                .Minimum = 0, .Maximum = Math.Max(1, total), .Value = 0}
            Me.Controls.Add(_lblMsg)
            Me.Controls.Add(_bar)
        End Sub

        Public Sub SetProgress(msg As String, current As Integer, total As Integer)
            _lblMsg.Text = msg
            _bar.Maximum = Math.Max(1, total)
            _bar.Value = Math.Max(0, Math.Min(current, _bar.Maximum))
            Me.Refresh()
        End Sub
    End Class

    Private Class FramePlot
        Public LayoutId As ObjectId
        Public ModelType As Boolean
        Public Model As String
        Public Name As String
        Public No As String
        Public Seq As Integer
        Public Style As String
        Public Orientation As String = FrameHelper.OrientLandscape
        Public Extents As Extents3d
        Public Source As String
        Public LayoutName As String
    End Class

End Class
