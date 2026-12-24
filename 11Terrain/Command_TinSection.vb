Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinsec  读取地形数模，选择一条剖切多段线，沿线内插高程并在当前图内绘制地形剖面图。
''' 数模搜索当前图纸目录下的 .tin（不要求同名）：唯一时直接加载，多个时弹窗让用户选择；无 .tin 或解析失败时弹框让用户选择/重选。
''' 剖面绘图由独立绘图器 SectionPlotter 完成，本命令只负责取数模、选线与高程内插。
''' 设计纵线：若所选多段线已用命令 HW_slope 写入有效的设计高程 XData（程序名 HW_slope，
''' 节点高程数量与当前节点数一致、编号完整不重复——与「沿设计纵线放坡」同一校验函数），
''' 则剖面图同时画出该设计纵线（图层 HW_地形剖切_剖面图_剖面设计纵线，黄 ACI 2，线宽 0.15）；
''' 未设置或节点被增删后未重设者只画地面线，仅提示，不中断。
''' 剖切线切到图上带 HW_terrain 扩展属性、对象类型为「设计纵线」的多段线（二维/三维）时，
''' 在交点桩号处按平面构造物同款标记画出竖线，并标注该设计纵线的名称（XData 的 "N=..." 字段，缺省「设计纵线」）和桩号（剖切线自身就是设计纵线时不算）。
''' 出图比例：选线提示中输入 S 分别设置水平/竖向比例分母，不设置默认 1:1000；图下备注实际比例。
''' </summary>
Public Class Command_TinSection

    Private Const BOUNDARY_LAYER As String = "HW_数模边界"
    Private Const BOUNDARY_ACI As Short = 8
    ''' <summary>剖面采样步长（m）：线段内部按该步长加密，避免长直线只取两端点而漏掉地形起伏。</summary>
    Private Const SAMPLE_STEP As Double = 2.0
    ''' <summary>默认出图比例分母（1:1000）。</summary>
    Private Const DEFAULT_SCALE As Double = 1000.0

    <CommandMethod("TNSEC")>
    Public Sub DrawSection()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "地形数模剖切剖面 tinsec（默认比例 1:1000，输入 S 可设置比例）")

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

            ' 2. 选择剖切多段线：输入 S 先设水平/竖向出图比例，不设置按默认 1:1000
            Dim scaleH As Double = DEFAULT_SCALE
            Dim scaleV As Double = DEFAULT_SCALE
            Dim sectionId As ObjectId
            Do
                Dim sel As String = SelectPolyline(ed, "请选择剖切多段线或 [选项(S)]: ", sectionId)
                If sel = "S" Then
                    SetScale(ed, scaleH, scaleV)
                    Continue Do
                End If
                If sel <> "OK" Then Return
                Exit Do
            Loop

            ' 2.5 若该多段线已用命令 HW_slope 设置过有效的设计高程（XData 程序名 HW_slope，
            '     节点数与当前多段线节点数一致、编号完整不重复），则本次剖面同时绘制设计纵线。
            '     校验口径与「沿设计纵线放坡」完全一致（同一个 TryReadNodeZ）；
            '     未设置/节点被增删后未重设 者只画地面线，不弹窗、不影响出图。
            Dim nodeSt As New List(Of Decimal)()          ' 各节点里程（沿 2D 折线累计长度，与剖面里程同一口径）
            Dim nodeCount As Integer = 0
            Dim secPts As List(Of Point3d) = Command_HwSlope.AxisVertices(db, sectionId)
            nodeCount = secPts.Count
            Dim acc As Decimal = 0D
            For n As Integer = 0 To nodeCount - 1
                nodeSt.Add(acc)
                If n < nodeCount - 1 Then
                    Dim p0 As Point3d = secPts(n)
                    Dim p1 As Point3d = secPts(n + 1)
                    acc += CDec(Math.Sqrt((p1.X - p0.X) ^ 2 + (p1.Y - p0.Y) ^ 2))
                End If
            Next

            Dim designPts As New List(Of SectionPlotter.ProfilePoint)()
            Dim nodeZ() As Double = Nothing
            Dim zErr As String = ""
            If nodeCount >= 2 AndAlso Command_HwSlope.TryReadNodeZ(db, sectionId, nodeCount, nodeZ, zErr) Then
                For n As Integer = 0 To nodeCount - 1
                    designPts.Add(New SectionPlotter.ProfilePoint(nodeSt(n), CDec(nodeZ(n))))
                Next
            End If
            Dim hasDesign As Boolean = designPts.Count >= 2

            ' 3. 沿线内插高程，生成里程-高程剖面序列
            Dim profile As New List(Of SectionPlotter.ProfilePoint)()
            Dim outsideCount As Integer = 0
            ReadSection(secPts, model, profile, outsideCount)

            If profile.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "剖切线有效采样点不足 2 个，无法绘制剖面。")
                Return
            End If

            ' 4. 定位剖面图左下角（回车默认按原始里程/高程落图）；高程范围含设计纵线，
            '    避免设计线高于地面（填方）时整体落在默认落图点下方
            Dim minElev As Decimal = profile(0).Elev
            Dim maxElev As Decimal = profile(0).Elev
            For Each q As SectionPlotter.ProfilePoint In profile
                If q.Elev < minElev Then minElev = q.Elev
                If q.Elev > maxElev Then maxElev = q.Elev
            Next
            For Each q As SectionPlotter.ProfilePoint In designPts
                If q.Elev < minElev Then minElev = q.Elev
                If q.Elev > maxElev Then maxElev = q.Elev
            Next

            Dim ox As Double, oy As Double
            If Not PromptHelper.GetLowerLeft(ed, "请点取剖面图左下角位置（回车默认原坐标）: ", 0, CDbl(minElev), ox, oy) Then Return

            ' 5. 绘制剖面：地面线 + （若有效）设计纵线 + 平面构造物/设计纵线位置标记，一次交给 SectionPlotter 共用同一图框/网格/刻度
            Dim planMarks As List(Of SectionPlotter.SectionMarker) = Module_SectionMarker.PlanObjMarks(db, secPts)
            Dim designMarks As List(Of SectionPlotter.SectionMarker) = Module_SectionMarker.DesignLineMarks(db, secPts, sectionId)
            Dim marks As New List(Of SectionPlotter.SectionMarker)(planMarks)
            marks.AddRange(designMarks)
            marks = marks.OrderBy(Function(m) m.Station).ToList()
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                Dim curves As New List(Of SectionPlotter.ProfileCurve)()
                ' 地形线 / 设计纵线各归专用图层（青 / 黄，线宽 0.15，颜色随层），并写 CUT_XDATA_APP 扩展数据（对象类型 + 各节点高程）
                curves.Add(SectionPlotter.MakeSectionCurve(profile, SectionPlotter.SectionGroundKind))
                If hasDesign Then
                    curves.Add(SectionPlotter.MakeSectionCurve(designPts, SectionPlotter.SectionDesignKind))
                End If
                SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, 0.1, scaleH, scaleV, "", marks)
                tr.Commit()
            End Using

            Dim length As Decimal = profile(profile.Count - 1).Station
            ed.WriteMessage(vbLf & "✅ " & prefix_name & "剖面绘制完成！")
            ed.WriteMessage(vbLf & "💡 采样点 " & profile.Count & " 个，剖面长度 " & Fmt(length) &
                            " m，高程范围 " & Fmt(minElev) & " ~ " & Fmt(maxElev) & " m。")
            ed.WriteMessage(vbLf & "💡 出图比例：水平 1:" & scaleH.ToString("0.#", CultureInfo.InvariantCulture) &
                            "，竖向 1:" & scaleV.ToString("0.#", CultureInfo.InvariantCulture) & "。")
            If hasDesign Then
                ed.WriteMessage(vbLf & "💡 已绘制设计纵线：" & nodeCount & " 个节点（设计高程 " &
                                Fmt(CDec(nodeZ.Min())) & " ~ " & Fmt(CDec(nodeZ.Max())) & " m）。")
            Else
                ed.WriteMessage(vbLf & "💡 该剖切线未设置有效的设计高程（命令 HW_slope" &
                                "），本次仅绘制地面线。")
            End If
            ed.WriteMessage(vbLf & "💡 数模文件：" & model.SourcePath)
            If planMarks.Count > 0 Then
                ed.WriteMessage(vbLf & "💡 剖到平面构造物 " & planMarks.Count & " 处（" &
                                String.Join("、", planMarks.Select(Function(m) m.Name & " 桩号 " & Fmt(m.Station)).ToArray()) &
                                "），已在图上标名称。")
            End If
            If designMarks.Count > 0 Then
                ed.WriteMessage(vbLf & "💡 剖到设计纵线 " & designMarks.Count & " 处（" &
                                String.Join("、", designMarks.Select(Function(m) m.Name & " 桩号 " & Fmt(m.Station)).ToArray()) &
                                "），已在图上标名称和桩号。")
            End If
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
    ''' 统一数模入口：走项目单数模管理器（内存复用 + 路径/时间戳缓存）。
    ''' 内存无可用实例时弹窗选择 .tin；取消或解析失败返回 Nothing。
    ''' </summary>
    Friend Shared Function LoadModel(db As Database, ed As Editor) As TerrainModel
        Dim m As TerrainModel = TinModelManager.Resolve(db, ed, True)
        If m IsNot Nothing Then TinModelManager.ReportBound(ed)
        Return m
    End Function

    ''' <summary>单选一条多段线：二维、三维都允许（设计纵线常是三维多段线）。
    ''' 返回 "OK"=选中（id 回传），"S"=输入了设置选项，""=取消/退出。</summary>
    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As String
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择二维或三维多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline3d), False)
        opt.Keywords.Add("S", "S", "选项(S)")
        opt.AppendKeywordsToMessage = False
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status = PromptStatus.Keyword Then Return res.StringResult
        If res.Status <> PromptStatus.OK Then Return ""
        id = res.ObjectId
        Return "OK"
    End Function

    ''' <summary>输入 S 后设置出图比例：分别询问水平、竖向比例分母（回车取当前值）；
    ''' 任一步 ESC 放弃本次修改，分母 &lt;1 不采用。</summary>
    Private Sub SetScale(ed As Editor, ByRef scaleH As Double, ByRef scaleV As Double)
        Dim h As Double = PromptHelper.GetDouble(ed, "出图水平比例分母（如 1:1000 输入 1000）", scaleH)
        If Double.IsNaN(h) Then Return
        Dim v As Double = PromptHelper.GetDouble(ed, "出图竖向比例分母（如 1:1000 输入 1000）", scaleV)
        If Double.IsNaN(v) Then Return
        If h < 1.0 OrElse v < 1.0 Then
            ed.WriteMessage(vbLf & prefix_name & "比例分母必须 ≥1，本次设置未生效。")
            Return
        End If
        scaleH = h
        scaleV = v
        ed.WriteMessage(vbLf & prefix_name & "出图比例已设为：水平 1:" & scaleH.ToString("0.#", CultureInfo.InvariantCulture) &
                        "，竖向 1:" & scaleV.ToString("0.#", CultureInfo.InvariantCulture) & "。")
    End Sub

    ''' <summary>读取剖切折线顶点，沿每条线段按 SAMPLE_STEP 步长加密内插高程，累积里程。
    ''' 顶点由 AxisVertices 统一取，二维 / 三维多段线（含设计纵线）都能剖。</summary>
    Private Sub ReadSection(verts As List(Of Point3d), model As TerrainModel,
                            profile As List(Of SectionPlotter.ProfilePoint), ByRef outsideCount As Integer)
        Dim station As Decimal = 0D
        Dim prev As Point3d = Nothing
        Dim hasPrev As Boolean = False

        For Each p As Point3d In verts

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
