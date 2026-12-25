Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.Data
Imports System.Drawing
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput
Imports WinApp = System.Windows.Forms.Application
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 命令：exptitle  导出图号/图名到对照表 xlsx。
''' 选择图纸文件夹，后台遍历每张 dwg，按固定图框数据库（FRAME_DB_FILE）配置定位图框块，
''' 取 Segment0=图号、Segment1=图名，存入 DataTable 后导出 xlsx。
''' 输出口径与批量改图号（Renumdwg）的读取一致：首工作表 A 列图号、B 列图名。
''' </summary>
Public Class Class_titleexport

    <CommandMethod("TTEXP")>
    Public Sub ExportTitle()
        Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
        If ed Is Nothing Then Return
        Try
            MainFlow(ed)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导出图号图名出错：" & ex.Message)
            Try
                MessageBox.Show("程序出错：" & ex.Message, "导出图号图名", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Catch
            End Try
        End Try
    End Sub

    ' ======================================================
    ' 主流程
    ' ======================================================
    Private Shared Sub MainFlow(ByVal ed As Editor)
        ed.WriteMessage(vbLf & "===== 导出图号/图名对照表（exptitle）=====")

        ' 1. 选图纸文件夹
        Dim folder As String = PickFolder(ed, "第一步：选择 DWG 图纸所在文件夹")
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
            MessageBox.Show("该文件夹里没有找到 DWG 文件！", "导出图号图名", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        ' 2. 图框数据库（固定文件名：程序目录 → 桌面，不再弹窗选择）
        Dim frameTxt As String = ResolveFrameTxt()
        If String.IsNullOrEmpty(frameTxt) Then
            ed.WriteMessage(vbLf & "未找到图框数据库文件（" & FRAME_DB_FILE & "），请放到程序目录或桌面，退出。")
            Return
        End If

        Dim frames As Dictionary(Of String, List(Of FrameSeg)) = LoadFrames(frameTxt)
        If frames.Count = 0 Then
            MessageBox.Show(FRAME_DB_FILE & " 里没有解析到任何图框配置！", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End If
        ed.WriteMessage(vbLf & "图框配置: " & System.IO.Path.GetFileName(frameTxt) & "（" & frames.Count.ToString() & " 个图框块）")

        ' 3. 确认
        Dim msg As String =
            "DWG 文件：" & dwgFiles.Count.ToString() & " 个" & vbCrLf &
            "图框类型：" & frames.Count.ToString() & " 种" & vbCrLf & vbCrLf &
            "即将逐个后台打开图纸并提取图号、图名。" & vbCrLf &
            "请先保存并关闭这些图纸（不要在 CAD 编辑器里同时打开它们）。" & vbCrLf & vbCrLf &
            "确认开始？"
        If MessageBox.Show(msg, "确认开始", MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then
            ed.WriteMessage(vbLf & "用户取消。")
            Return
        End If

        ' 结果表：A=图号，B=图名（与批量改图号读取口径一致），其余为追溯辅助列
        Dim dt As New System.Data.DataTable("图号图名对照表")
        dt.Columns.Add("图号", GetType(String))
        dt.Columns.Add("图名", GetType(String))
        dt.Columns.Add("文件名", GetType(String))
        dt.Columns.Add("布局", GetType(String))
        dt.Columns.Add("图框块", GetType(String))
        dt.Columns.Add("备注", GetType(String))

        ' 进度窗口
        Dim prog As New Form()
        prog.Text = "导出图号图名"
        prog.Width = 560
        prog.Height = 150
        prog.FormBorderStyle = FormBorderStyle.FixedToolWindow
        prog.StartPosition = FormStartPosition.CenterScreen
        prog.TopMost = True
        prog.ControlBox = False
        Dim lbl As New Label()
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

        Dim i As Integer = 0
        For Each path As String In dwgFiles
            i += 1
            Dim fn As String = System.IO.Path.GetFileName(path)
            lbl.Text = "[" & i.ToString() & "/" & dwgFiles.Count.ToString() & "] " & fn & "  提取中..."
            bar.Value = i
            prog.Refresh()
            WinApp.DoEvents()

            Dim openDoc As Object = FrameHelper.FindOpenDocument(path)
            If openDoc IsNot Nothing Then
                Dim docLock As Object = Nothing
                Try
                    Dim activeDoc As Object = ZwApp.DocumentManager.MdiActiveDocument
                    If activeDoc Is Nothing OrElse Not String.Equals(DirectCast(openDoc, ZwSoft.ZwCAD.ApplicationServices.Document).Name,
                                                                       DirectCast(activeDoc, ZwSoft.ZwCAD.ApplicationServices.Document).Name,
                                                                       StringComparison.OrdinalIgnoreCase) Then
                        docLock = DirectCast(openDoc, ZwSoft.ZwCAD.ApplicationServices.Document).LockDocument()
                    End If
                    ScanDatabase(DirectCast(openDoc, ZwSoft.ZwCAD.ApplicationServices.Document).Database, fn, frames, dt)
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " : 已打开，读取当前图形")
                Catch ex As System.Exception
                    AddRow(dt, "", "", fn, "", "", "处理失败：" & ex.Message)
                    ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & "（已打开）失败：" & ex.Message)
                Finally
                    If docLock IsNot Nothing Then DirectCast(docLock, IDisposable).Dispose()
                End Try
                Continue For
            End If

            Dim db As Database = Nothing
            Try
                db = New Database(False, True)
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndReadShare, True, "")
                ScanDatabase(db, fn, frames, dt)
            Catch ex As System.Exception
                AddRow(dt, "", "", fn, "", "", "处理失败：" & ex.Message)
                ed.WriteMessage(vbLf & "[" & i & "/" & dwgFiles.Count & "] " & fn & " 失败：" & ex.Message)
            Finally
                If db IsNot Nothing Then db.Dispose()
            End Try
        Next

        prog.Close()
        prog.Dispose()

        ' 4. 选择保存位置并导出 xlsx
        Dim sfd As New SaveFileDialog()
        sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
        sfd.FileName = app_name_simple & "_图号图名数据"
        sfd.InitialDirectory = folder
        If sfd.ShowDialog() <> DialogResult.OK Then
            ed.WriteMessage(vbLf & "已取消导出。")
            Return
        End If

        Dim filePath As String = sfd.FileName
        If Not filePath.ToLowerInvariant().EndsWith(".xlsx") Then filePath &= ".xlsx"

        Dim ds As New System.Data.DataSet()
        ds.Tables.Add(dt)
        Dim sheetNames As New ArrayList()
        sheetNames.Add("图号图名对照表")

        If Export_dataset_to_excel(ds, filePath, sheetNames) Then
            ed.WriteMessage(vbLf & "导出完成：共 " & dt.Rows.Count.ToString() & " 条记录，文件：" & filePath)
            MessageBox.Show("导出完成！" & vbCrLf & vbCrLf &
                            "记录：" & dt.Rows.Count.ToString() & " 条" & vbCrLf &
                            "文件：" & filePath,
                            "完成", MessageBoxButtons.OK, MessageBoxIcon.Information)
        Else
            ed.WriteMessage(vbLf & "导出失败，文件可能被占用：" & filePath)
            MessageBox.Show("导出失败，文件可能正在被 Excel 占用：" & filePath, "警告",
                            MessageBoxButtons.OK, MessageBoxIcon.Error)
        End If
    End Sub

    ' ======================================================
    ' 单张图提取（侧数据库，只读，不经过编辑器）
    ' ======================================================
    Private Shared Sub ScanDatabase(ByVal db As Database, ByVal fname As String,
            ByVal frames As Dictionary(Of String, List(Of FrameSeg)), ByVal dt As System.Data.DataTable)

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)

            Dim definedNames As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Dim layoutBtrs As New List(Of BlockTableRecord)()
            For Each obj As Object In bt
                Dim id As ObjectId = DirectCast(obj, ObjectId)
                Dim btr As BlockTableRecord = TryCast(tr.GetObject(id, OpenMode.ForRead), BlockTableRecord)
                If btr Is Nothing Then Continue For
                If btr.Name IsNot Nothing Then definedNames.Add(btr.Name)
                If btr.IsLayout Then layoutBtrs.Add(btr)
            Next

            Dim hasFrame As Boolean = False
            For Each frameName As String In frames.Keys
                If definedNames.Contains(frameName) Then
                    hasFrame = True
                    Exit For
                End If
            Next
            If Not hasFrame Then
                tr.Commit()
                Return
            End If

            For Each btr As BlockTableRecord In layoutBtrs
                Dim lname As String = btr.Name
                Try
                    Dim lay As Layout = TryCast(tr.GetObject(btr.LayoutId, OpenMode.ForRead), Layout)
                    If lay IsNot Nothing AndAlso Not String.IsNullOrEmpty(lay.LayoutName) Then
                        lname = lay.LayoutName
                    End If
                Catch
                End Try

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

                For Each fr As FrameInst In frameList
                    Dim fw As Double = fr.MaxP.X - fr.MinP.X
                    Dim fh As Double = fr.MaxP.Y - fr.MinP.Y
                    Dim segCount As Integer = fr.Segs.Count
                    If segCount < 2 Then
                        AddRow(dt, "", "", fname, lname, fr.Name, "图框配置字段数异常")
                        Continue For
                    End If

                    ' 归一化坐标 → 绝对坐标区域（外扩 15% 容差）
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

                    ' 每个区域找包含率最高的文字（完全在框内优先）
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

                    ' Segment0=图号，Segment1=图名
                    Dim noRec As TextRec = segText(0)
                    Dim nameRec As TextRec = segText(1)

                    Dim no As String = If(noRec IsNot Nothing, CleanText(noRec.Content), "")
                    Dim nm As String = If(nameRec IsNot Nothing, CleanText(nameRec.Content), "")
                    Dim note As String = ""

                    If nameRec Is Nothing AndAlso noRec Is Nothing Then
                        note = "图名和图号区域均未找到文字"
                    ElseIf nameRec Is Nothing Then
                        note = "图名区域未找到文字"
                    ElseIf noRec Is Nothing Then
                        note = "图号区域未找到文字"
                    End If

                    If noRec IsNot Nothing Then noRec.Used = True
                    If nameRec IsNot Nothing Then nameRec.Used = True
                    AddRow(dt, no, nm, fname, lname, fr.Name, note)
                Next
            Next

            tr.Commit()
        End Using
    End Sub

    Private Shared Sub AddRow(ByVal dt As System.Data.DataTable, ByVal no As String, ByVal nm As String,
            ByVal fname As String, ByVal lname As String, ByVal frameName As String, ByVal note As String)
        Dim r As System.Data.DataRow = dt.NewRow()
        r("图号") = If(no, "")
        r("图名") = If(nm, "")
        r("文件名") = fname
        r("布局") = lname
        r("图框块") = frameName
        r("备注") = If(note, "")
        dt.Rows.Add(r)
    End Sub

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
    ' 文字清洗
    ' ======================================================
    Private Shared ReadOnly FmtCodeReal As New Regex("\\" & "[A-Za-z][^;\\]{0,40};")
    Private Shared ReadOnly WSCode As New Regex("[\s\u3000]+")

    Private Shared Function CleanText(ByVal s As String) As String
        If String.IsNullOrEmpty(s) Then Return ""
        s = s.Replace("\P", " ").Replace("\~", " ")
        s = FmtCodeReal.Replace(s, "")
        s = s.Replace("{", "").Replace("}", "")
        Return s.Trim()
    End Function

    Private Shared Function NormKey(ByVal s As String) As String
        Return WSCode.Replace(CleanText(s), "")
    End Function

    ' ======================================================
    ' 图框数据库定位（固定文件名：程序目录 → 桌面）
    ' ======================================================
    Private Shared Function ResolveFrameTxt() As String
        Dim dllDir As String = System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location)
        Dim desk As String = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        Dim candidates As String() = {
            System.IO.Path.Combine(dllDir, FRAME_DB_FILE),
            System.IO.Path.Combine(desk, FRAME_DB_FILE)
        }
        For Each c As String In candidates
            If File.Exists(c) Then Return c
        Next
        Return Nothing
    End Function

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
    ' 弹窗
    ' ======================================================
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
