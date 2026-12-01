Imports System.Collections.Generic
Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports WinApp = System.Windows.Forms.Application

''' <summary>
''' 命令：tinsec  读取地形数模，选择一条剖切多段线，沿线内插高程并在当前图内绘制地形剖面图。
''' 数模搜索当前图纸目录下的 .tin（不要求同名）：唯一时直接加载，多个时弹窗让用户选择；无 .tin 或解析失败时弹框让用户选择/重选。
''' 剖面绘图由独立绘图器 SectionPlotter 完成，本命令只负责取数模、选线与高程内插。
''' </summary>
Public Class Command_TinSection

    Private Const BOUNDARY_LAYER As String = "HW_数模边界"
    Private Const BOUNDARY_ACI As Short = 8
    ''' <summary>剖面采样步长（m）：线段内部按该步长加密，避免长直线只取两端点而漏掉地形起伏。</summary>
    Private Const SAMPLE_STEP As Double = 2.0

    <CommandMethod("tinsec")>
    Public Sub DrawSection()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "地形数模剖切剖面 tinsec")

        Try
            ' 1. 定位并加载数模
            Dim model As TerrainModel = LoadModel(db, ed)
            If model Is Nothing Then Return

            ' 1.5 绘制数模外缘边界圈（Z=0 平面闭合多段线），作剖切参照
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                DrawBoundary(btr, tr, db, model)
                tr.Commit()
            End Using

            ' 2. 选择剖切多段线
            Dim sectionId As ObjectId
            If Not SelectPolyline(ed, "请选择剖切多段线: ", sectionId) Then Return

            ' 3. 沿线内插高程，生成里程-高程剖面序列
            Dim profile As New List(Of SectionPlotter.ProfilePoint)()
            Dim outsideCount As Integer = 0
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                ReadSection(tr, sectionId, model, profile, outsideCount)
                tr.Commit()
            End Using

            If profile.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "剖切线有效采样点不足 2 个，无法绘制剖面。")
                Return
            End If

            ' 4. 定位剖面图左下角（回车默认按原始里程/高程落图）
            Dim minElev As Decimal = profile(0).Elev
            Dim maxElev As Decimal = profile(0).Elev
            For Each q As SectionPlotter.ProfilePoint In profile
                If q.Elev < minElev Then minElev = q.Elev
                If q.Elev > maxElev Then maxElev = q.Elev
            Next

            Dim ox As Double, oy As Double
            If Not PromptHelper.GetLowerLeft(ed, "请点取剖面图左下角位置（回车默认原坐标）: ", 0, CDbl(minElev), ox, oy) Then Return

            ' 5. 绘制剖面地面线与高程标注
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                SectionPlotter.DrawProfile(tr, db, btr, profile, ox, oy)
                tr.Commit()
            End Using

            Dim length As Decimal = profile(profile.Count - 1).Station
            ed.WriteMessage(vbLf & "✅ " & prefix_name & "剖面绘制完成！")
            ed.WriteMessage(vbLf & "💡 采样点 " & profile.Count & " 个，剖面长度 " & Fmt(length) &
                            " m，高程范围 " & Fmt(minElev) & " ~ " & Fmt(maxElev) & " m。")
            ed.WriteMessage(vbLf & "💡 数模文件：" & model.SourcePath)
            If outsideCount > 0 Then
                ed.WriteMessage(vbLf & "⚠ 提示：" & outsideCount & " 个采样点落在数模范围外，已跳过。")
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "剖切剖面出错：" & ex.Message)
            ed.WriteMessage(vbLf & ex.ToString())
            Try
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "tinsec_error.log"),
                                   DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "  " & ex.ToString() & vbCrLf)
            Catch
            End Try
        End Try
    End Sub

    ''' <summary>
    ''' 统一数模定位：搜索当前图纸目录下的 .tin（不要求与图纸同名）。
    ''' 仅 1 个时直接加载；多于 1 个时弹窗列出候选让用户选择，绝不自动挑最新；
    ''' 目录下无 .tin 或加载失败时，弹框让用户选择/重选（可选其他目录），取消则退出。
    ''' 数模解析在后台线程执行，主线程循环保活刷新，避免大文件加载时界面冻结。
    ''' </summary>
    Friend Shared Function LoadModel(db As Database, ed As Editor) As TerrainModel
        Dim dir As String = Path.GetDirectoryName(db.Filename)
        Dim candidates As New List(Of String)()

        If Not String.IsNullOrEmpty(dir) AndAlso Directory.Exists(dir) Then
            candidates.AddRange(Directory.GetFiles(dir, "*.tin"))
        End If
        ' 按修改时间从新到旧排列，仅作展示顺序，不自动选中加载
        candidates.Sort(Function(a As String, b As String) File.GetLastWriteTime(b).CompareTo(File.GetLastWriteTime(a)))

        ' 1. 唯一 .tin：直接加载
        If candidates.Count = 1 Then
            ed.WriteMessage(vbLf & prefix_name & "自动定位数模：" & candidates(0))
            Dim m As TerrainModel = TryLoadModel(candidates(0), ed)
            If m IsNot Nothing Then Return m
            ed.WriteMessage(vbLf & prefix_name & "自动定位的数模解析失败，请手动选择。")

        ' 2. 多个 .tin：弹窗让用户选择，不自动取最新
        ElseIf candidates.Count > 1 Then
            Do
                ed.WriteMessage(vbLf & prefix_name & "当前图纸目录发现 " & candidates.Count & " 个 .tin 文件，请手动选择。")
                Dim picked As String = Nothing
                Using dlg As New TinPickerDialog(candidates, dir)
                    If dlg.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                        ed.WriteMessage(vbLf & prefix_name & "未选择数模文件，命令退出。")
                        Return Nothing
                    End If
                    picked = dlg.SelectedPath
                End Using
                If picked Is Nothing Then
                    ed.WriteMessage(vbLf & prefix_name & "未选择数模文件，命令退出。")
                    Return Nothing
                End If
                Dim m As TerrainModel = TryLoadModel(picked, ed)
                If m IsNot Nothing Then Return m
                ed.WriteMessage(vbLf & prefix_name & "数模文件错误或无法解析：" & picked & "，请重新选择。")
            Loop
        End If

        ' 3. 无 .tin，或唯一 .tin 自动加载失败：循环弹框，直到成功或用户取消
        Do
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "地形数模 (*.tin)|*.tin"
            ofd.Title = "选择地形数模文件"
            If Not String.IsNullOrEmpty(dir) AndAlso Directory.Exists(dir) Then
                ofd.InitialDirectory = dir
            End If
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                ed.WriteMessage(vbLf & prefix_name & "未选择数模文件，命令退出。")
                Return Nothing
            End If
            Dim m As TerrainModel = TryLoadModel(ofd.FileName, ed)
            If m IsNot Nothing Then Return m
            ed.WriteMessage(vbLf & prefix_name & "数模文件错误或无法解析：" & ofd.FileName & "，请重新选择。")
        Loop
    End Function

    ''' <summary>
    ''' 当前图纸目录存在多个 .tin 时的选择弹窗：列出文件名与修改时间，双击或点确定选择。
    ''' 仅提供选择，不自动加载任何文件。
    ''' </summary>
    Private Class TinPickerDialog
        Inherits System.Windows.Forms.Form

        Private ReadOnly _paths As List(Of String)
        Private ReadOnly _list As New System.Windows.Forms.ListBox()

        Public ReadOnly Property SelectedPath As String
            Get
                If _list.SelectedIndex >= 0 AndAlso _list.SelectedIndex < _paths.Count Then
                    Return _paths(_list.SelectedIndex)
                End If
                Return Nothing
            End Get
        End Property

        Public Sub New(paths As List(Of String), dir As String)
            _paths = paths
            Me.Text = "检测到多个地形数模，请选择"
            Me.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen
            Me.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog
            Me.MaximizeBox = False
            Me.MinimizeBox = False
            Me.ClientSize = New System.Drawing.Size(560, 300)

            Dim tip As New System.Windows.Forms.Label()
            tip.Text = "当前图纸目录发现 " & paths.Count & " 个 .tin 文件（按修改时间从新到旧），请选择一个：" &
                       vbCrLf & dir
            tip.Dock = System.Windows.Forms.DockStyle.Top
            tip.Height = 42
            tip.Padding = New System.Windows.Forms.Padding(8, 6, 8, 2)
            Me.Controls.Add(tip)

            _list.Dock = System.Windows.Forms.DockStyle.Fill
            _list.IntegralHeight = False
            _list.Font = New System.Drawing.Font("Consolas", 9.0F)
            For Each p As String In paths
                _list.Items.Add(Path.GetFileName(p) & "    " & File.GetLastWriteTime(p).ToString("yyyy-MM-dd HH:mm:ss"))
            Next
            If _list.Items.Count > 0 Then _list.SelectedIndex = 0
            AddHandler _list.DoubleClick, Sub(sender As Object, e As EventArgs) Me.DialogResult = System.Windows.Forms.DialogResult.OK
            Me.Controls.Add(_list)

            Dim bar As New System.Windows.Forms.Panel()
            bar.Dock = System.Windows.Forms.DockStyle.Bottom
            bar.Height = 42
            Dim btnOk As New System.Windows.Forms.Button()
            btnOk.Text = "确定"
            btnOk.DialogResult = System.Windows.Forms.DialogResult.OK
            btnOk.Location = New System.Drawing.Point(380, 8)
            btnOk.Size = New System.Drawing.Size(80, 26)
            bar.Controls.Add(btnOk)
            Dim btnCancel As New System.Windows.Forms.Button()
            btnCancel.Text = "取消"
            btnCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel
            btnCancel.Location = New System.Drawing.Point(468, 8)
            btnCancel.Size = New System.Drawing.Size(80, 26)
            bar.Controls.Add(btnCancel)
            Me.Controls.Add(bar)

            Me.AcceptButton = btnOk
            Me.CancelButton = btnCancel
        End Sub
    End Class

    ''' <summary>加载单个 .tin；解析失败或抛异常返回 Nothing，不中断选择流程。</summary>
    Private Shared Function TryLoadModel(path As String, ed As Editor) As TerrainModel
        Try
            Dim m As TerrainModel = LoadInBackground(path, ed)
            If m Is Nothing OrElse m.PointCount = 0 Then Return Nothing
            Return m
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "数模解析异常：" & ex.Message)
            Return Nothing
        End Try
    End Function

    ''' <summary>后台线程解析 .tin；主线程分段等待并刷新消息循环，加载完成后返回纯内存模型（不触碰 CAD 数据库）。</summary>
    Friend Shared Function LoadInBackground(path As String, ed As Editor) As TerrainModel
        ed.WriteMessage(vbLf & prefix_name & "正在加载数模文件，请稍候...")
        Dim loadTask As Task(Of TerrainModel) = Task.Run(Function() TerrainModel.LoadTin(path))
        Do
            If loadTask.Wait(200) Then Exit Do
            WinApp.DoEvents()
        Loop
        Return loadTask.Result
    End Function

    ''' <summary>单选一条多段线。</summary>
    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>读取剖切折线，沿每条线段按 SAMPLE_STEP 步长加密内插高程，累积里程。</summary>
    Private Sub ReadSection(tr As Transaction, sectionId As ObjectId, model As TerrainModel,
                            profile As List(Of SectionPlotter.ProfilePoint), ByRef outsideCount As Integer)
        Dim ent As Entity = CType(tr.GetObject(sectionId, OpenMode.ForRead), Entity)
        Dim pl As Polyline = CType(ent, Polyline)

        Dim station As Decimal = 0D
        Dim prev As Point3d = Nothing
        Dim hasPrev As Boolean = False

        For n As Integer = 0 To pl.NumberOfVertices - 1
            Dim p As Point3d = pl.GetPoint3dAt(n)

            If hasPrev Then
                Dim segLen As Double = Math.Sqrt((p.X - prev.X) ^ 2 + (p.Y - prev.Y) ^ 2)
                If segLen > 1.0E-9 Then
                    Dim steps As Integer = Math.Max(1, CInt(Math.Ceiling(segLen / SAMPLE_STEP)))
                    For k As Integer = 1 To steps
                        Dim t As Double = k / steps
                        Dim sx As Double = prev.X + (p.X - prev.X) * t
                        Dim sy As Double = prev.Y + (p.Y - prev.Y) * t
                        Dim st As Decimal = station + CDec(segLen * t)
                        AddSample(model, CDec(sx), CDec(sy), st, profile, outsideCount)
                    Next
                    station += CDec(segLen)
                End If
            Else
                AddSample(model, CDec(p.X), CDec(p.Y), station, profile, outsideCount)
            End If

            prev = p
            hasPrev = True
        Next
    End Sub

    ''' <summary>对单个平面点内插高程并写入剖面序列；范围外计入 outsideCount。</summary>
    Private Sub AddSample(model As TerrainModel, x As Decimal, y As Decimal, station As Decimal,
                          profile As List(Of SectionPlotter.ProfilePoint), ByRef outsideCount As Integer)
        Dim elev As Decimal? = model.ElevateAt(x, y)
        If elev.HasValue Then
            profile.Add(New SectionPlotter.ProfilePoint(station, elev.Value))
        Else
            outsideCount += 1
        End If
    End Sub

    ''' <summary>绘制数模外缘边界圈：闭合多段线，顶点 Z 恒为 0（纯平面圈）。</summary>
    Friend Shared Sub DrawBoundary(btr As BlockTableRecord, tr As Transaction, db As Database, model As TerrainModel)
        Dim ring As List(Of TerrainPoint) = model.GetOuterBoundary()
        If ring.Count < 3 Then Return

        Dim pl As New Polyline()
        For i As Integer = 0 To ring.Count - 1
            pl.AddVertexAt(i, New Point2d(ring(i).X, ring(i).Y), 0.0, 0.0, 0.0)
        Next
        pl.Closed = True
        pl.LayerId = TextHelper.EnsureLayer(db, tr, BOUNDARY_LAYER, BOUNDARY_ACI)
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    Private Shared Function Fmt(v As Decimal) As String
        Return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
    End Function

End Class
