Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfp  挖方放坡（平面部分）。
''' 选择设计纵线多段线，逐节点录入设计标高；对比地形数模高程判定挖方/填方段并在填挖零点加密节点；
''' 对挖方段按坡率 1:0.75、每 8m 高一级、2m 宽马道放坡至地面，绘制开口线（放坡边线）、各级坡顶线与马道线。
''' 立面投影图、横断面图在后续阶段迭代。
''' </summary>
Public Class Command_SlopeCut

    ' ===== 图层划分（命名规范：HW_模块_对象） =====
    Private Const LAYER_NODE_NO As String = "HW_地形剖切_节点编号"
    Private Const LAYER_NODE_ELEV As String = "HW_地形剖切_节点_设计标高"
    Private Const LAYER_TOE As String = "HW_地形剖切_放坡边线"
    Private Const LAYER_SLOPE_TOP As String = "HW_地形剖切_坡顶线"
    Private Const LAYER_BERME As String = "HW_地形剖切_马道线"
    ''' <summary>录标高过程中临时标记当前节点的叉号图层（录入完成后删除）。</summary>
    Private Const LAYER_CROSS As String = "HW_临时_节点标记"
    ''' <summary>凸角转点 1/2/3/4 方向射线辅助线图层。</summary>
    Private Const LAYER_RAY As String = "HW_地形剖切_转角射线"

    Private Const NODE_TEXT_H As Double = 0.3
    ''' <summary>临时节点叉号半边长（m）。</summary>
    Private Const CROSS_SIZE As Double = 0.6

    ' ===== 放坡参数 =====
    ''' <summary>边坡坡率 1:m（水平投影 / 竖直高度），固定 0.75。</summary>
    Private Const SLOPE_M As Double = 0.75
    ''' <summary>每级边坡竖直高度（m）。</summary>
    Private Const STEP_H As Double = 8.0
    ''' <summary>马道宽度（m）。</summary>
    Private Const BERME_W As Double = 2.0
    ''' <summary>平面采样步长（m）：沿设计纵线按该步长累进计算开口线。</summary>
    Private Const SAMPLE_STEP As Double = 0.1
    ''' <summary>平面坡口线连线前保形抽稀容差（m）：偏离主弦线在该距离内的冗余点被剔除，保留真实拐点；0 表示不抽稀。</summary>
    Private Const TOE_SIMPLIFY_TOL As Double = 0.20
    ''' <summary>立面图分段平铺时相邻直线段之间的横向间距（m）。</summary>
    Private Const ELEV_SEG_GAP As Double = 10.0
    ''' <summary>立面图各剖面曲线（设计线/坡口/马道）统一线宽：0.13mm（标准档无 0.10）。</summary>
    Private Shared ReadOnly ELEV_LINE_W As LineWeight = LineWeight.LineWeight013
    ''' <summary>坡口临界段地面断面采样步长（m）。</summary>
    Private Const OFFSET_STEP As Double = 1.0
    ''' <summary>坡口最大搜索距离（m）：分级爬升的偏距上限，超出判失效；后续纳入统一参数设置。</summary>
    Private Const MAX_OFFSET As Double = 200.0
    Private Const Eps As Double = 1.0E-9

    ' ===== TEST SHORTCUT（临时测试捷径，后续整段删除） =====
    Private Const TEST_SHORTCUT As Boolean = True

    ''' <summary>本次 wfp 坡口求解失效（上限内未穿出地面）的桩号集合，用于结束提示。</summary>
    Private Shared _toeMisses As New List(Of Double)()

    ''' <summary>设计纵线节点：平面坐标 + 设计标高 + 地面内插高程。</summary>
    Private Class CutNode
        Public X As Double
        Public Y As Double
        Public DesignZ As Double
        Public GroundZ As Double?

        Public Sub New(x As Double, y As Double, designZ As Double, groundZ As Double?)
            Me.X = x : Me.Y = y : Me.DesignZ = designZ : Me.GroundZ = groundZ
        End Sub

        ''' <summary>挖方判定：设计标高低于地面高程。</summary>
        Public ReadOnly Property IsCut As Boolean
            Get
                Return GroundZ.HasValue AndAlso DesignZ < GroundZ.Value - Eps
            End Get
        End Property
    End Class

    <CommandMethod("wfp")>
    Public Sub DrawCutSlope()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "挖方放坡 wfp")

        Try
            ' 1. 加载地形数模（TEST: 测试模式自动取桌面最新 .tin，后续删除）
            Dim model As TerrainModel
            If TEST_SHORTCUT Then
                model = LoadTestModel(ed)
            Else
                model = Command_TinSection.LoadModel(db, ed)
            End If
            If model Is Nothing Then Return

            ' TEST: 自动绘制数模边界圈（后续删除）
            If TEST_SHORTCUT Then
                Using tr As Transaction = db.TransactionManager.StartTransaction()
                    Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                    Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                    Command_TinSection.DrawBoundary(btr, tr, db, model)
                    tr.Commit()
                End Using
            End If

            ' 2. 选择设计纵线
            Dim lineId As ObjectId
            If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return

            ' 3. 逐节点录入设计标高并内插地面高程；当前节点画临时叉号标记，录完删除叉号。
            '    交互提示必须在事务外进行：持有写事务期间弹 Editor 输入框会导致键盘输入无法接收。
            Dim nodes As New List(Of CutNode)()
            Dim pts As New List(Of Point3d)()
            Dim pl0 As Polyline = Nothing
            Using ro As Transaction = db.TransactionManager.StartTransaction()
                If lineId.IsValid AndAlso Not lineId.IsErased Then
                    pl0 = CType(ro.GetObject(lineId, OpenMode.ForRead), Polyline)
                End If
                ro.Commit()
            End Using
            If pl0 Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "所选对象无效或已被擦除，请重新选择。")
                Return
            End If
            For i As Integer = 0 To pl0.NumberOfVertices - 1
                pts.Add(pl0.GetPoint3dAt(i))
            Next

            Dim crossIds As New List(Of ObjectId)()
            Dim cancelled As Boolean = False
            For i As Integer = 0 To pts.Count - 1
                Dim p As Point3d = pts(i)
                Using tr As Transaction = db.TransactionManager.StartTransaction()
                    Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                    Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                    EraseCross(tr, crossIds)
                    crossIds = DrawCross(btr, tr, db, p)
                    tr.Commit()
                End Using

                Dim ground As Decimal? = model.ElevateAt(CDec(p.X), CDec(p.Y))
                Dim groundD As Double? = If(ground.HasValue, CDbl(ground.Value), Nothing)
                Dim designZ As Double
                If TEST_SHORTCUT Then
                    ' TEST: 节点设计高程自动取地形 z-15（后续删除）
                    designZ = If(ground.HasValue, CDbl(ground.Value) - 15.0, p.Z - 15.0)
                Else
                    Dim defZ As Double = If(ground.HasValue, CDbl(ground.Value), p.Z)
                    designZ = PromptHelper.GetDouble(ed, "节点 " & (i + 1) & " 设计标高", defZ, "地面高程")
                    If Double.IsNaN(designZ) Then
                        cancelled = True
                        Exit For
                    End If
                End If
                nodes.Add(New CutNode(p.X, p.Y, designZ, groundD))
            Next

            ' 清理残留临时叉号
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                EraseCross(tr, crossIds)
                tr.Commit()
            End Using

            If cancelled Then Return

            If nodes.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "设计纵线节点不足 2 个，命令退出。")
                Return
            End If

            ' 4. 选择放坡方向（相对路线前进方向；单侧放坡，可选右侧或左侧，回车默认右侧）
            Dim toLeft As Boolean
            If TEST_SHORTCUT Then
                ' TEST: 自动选右侧（后续删除）
                toLeft = False
            Else
                Dim side As String = PromptHelper.GetChoice(ed, "放坡方向", {"右侧", "左侧"}, 0)
                toLeft = side = "左侧"
            End If

            ' 5. 填挖零点加密 + 分段判定
            _toeMisses.Clear()
            Dim split As List(Of CutNode) = InsertZeroCrossings(nodes)
            Dim cutSegments As Integer = CountCutSegments(split)

            ' 6. 累进采样：设计标高节点插值，地面高程数模内插；并生成坡顶点/马道点长表
            Dim samples As List(Of PlanSample) = BuildSamples(model, split, nodes, toLeft)
            Dim tops As New List(Of LevelRecord)()
            Dim bermes As New List(Of LevelRecord)()
            Dim toeRays As New List(Of LevelRecord)()
            BuildLevelTables(model, samples, tops, bermes, toeRays, nodes, toLeft)

            DumpWfpDebug(samples, tops, bermes, toeRays)

            ' 全段最小高程：作为图面纵轴基准，使点取左下角对齐图面最低高程
            Dim minElev As Double = samples(0).DesignZ
            For Each s As PlanSample In samples
                minElev = Math.Min(minElev, s.DesignZ)
                If s.GroundZ.HasValue Then minElev = Math.Min(minElev, s.GroundZ.Value)
            Next

            ' 7. 事务内绘制标注与平面放坡
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                AnnotateNodes(btr, tr, db, split)
                DrawSlopePlan(btr, tr, db, samples, tops, bermes, toeRays, toLeft)
                tr.Commit()
            End Using

            ' 8. 可选：边坡立面（纵断面）图
            If PromptHelper.GetYesNoDefaultYes(ed, "是否绘制边坡立面（纵断面）图") Then
                Dim elevOx As Double, elevOy As Double
                If PromptHelper.GetLowerLeft(ed, "请点取立面图左下角位置（回车默认原坐标）: ", 0, minElev, elevOx, elevOy) Then
                    Using tr As Transaction = db.TransactionManager.StartTransaction()
                        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                        Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                        DrawElevation(btr, tr, db, samples, bermes, elevOx, elevOy)
                        tr.Commit()
                    End Using
                End If
            End If

            ed.WriteMessage(vbLf & prefix_name & "放坡计算完成：节点 " & split.Count &
                            " 个，挖方段 " & cutSegments & " 段。")
            If _toeMisses.Count > 0 Then
                Dim missSet As New HashSet(Of Double)(_toeMisses)
                ed.WriteMessage(vbLf & prefix_name & "提示：" & missSet.Count &
                                " 个桩号在 " & MAX_OFFSET & "m 内未求到坡口交点，未做兜底，请检查地形或放大搜索距离。")
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "挖方放坡出错：" & ex.Message)
            Try
                IO.File.AppendAllText(IO.Path.Combine(IO.Path.GetTempPath(), "wfp_error.log"),
                                      DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "  " & ex.ToString() & vbCrLf)
            Catch
            End Try
        End Try
    End Sub

    ' TEST: 测试用数模加载——取桌面最新修改的 .tin（后续删除）
    Private Function LoadTestModel(ed As Editor) As TerrainModel
        Dim desk As String = Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        Dim tin As String = IO.Directory.GetFiles(desk, "*.tin").
            OrderByDescending(Function(f) IO.File.GetLastWriteTime(f)).FirstOrDefault()
        If String.IsNullOrEmpty(tin) Then
            ed.WriteMessage(vbLf & prefix_name & "桌面未找到 .tin 数模文件。")
            Return Nothing
        End If
        Return Command_TinSection.LoadInBackground(tin, ed)
    End Function

    ''' <summary>单选一条多段线；选择过程中编辑器内部异常（如命中悬空已擦除实体）时按取消处理。</summary>
    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        Dim res As PromptEntityResult
        Try
            res = ed.GetEntity(opt)
        Catch
            Return False
        End Try
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>相邻节点设计-地面高差异号时，线性插值求填挖零点并插入新节点。</summary>
    Private Function InsertZeroCrossings(source As List(Of CutNode)) As List(Of CutNode)
        Dim result As New List(Of CutNode)()
        For i As Integer = 0 To source.Count - 1
            Dim a As CutNode = source(i)
            result.Add(a)
            If i = source.Count - 1 Then Continue For
            Dim b As CutNode = source(i + 1)
            If Not a.GroundZ.HasValue OrElse Not b.GroundZ.HasValue Then Continue For

            Dim da As Double = a.DesignZ - a.GroundZ.Value
            Dim db As Double = b.DesignZ - b.GroundZ.Value
            If da * db < 0.0 Then
                Dim t As Double = da / (da - db)
                Dim zX As Double = a.X + (b.X - a.X) * t
                Dim zY As Double = a.Y + (b.Y - a.Y) * t
                Dim zDesign As Double = a.DesignZ + (b.DesignZ - a.DesignZ) * t
                result.Add(New CutNode(zX, zY, zDesign, zDesign))
            End If
        Next
        Return result
    End Function

    ''' <summary>统计相邻段中设计低于地面的挖方段数量。</summary>
    Private Function CountCutSegments(nodes As List(Of CutNode)) As Integer
        Dim n As Integer = 0
        For i As Integer = 0 To nodes.Count - 2
            If nodes(i).IsCut AndAlso nodes(i + 1).IsCut Then n += 1
        Next
        Return n
    End Function

    ''' <summary>标注各节点编号与设计标高。</summary>
    Private Sub AnnotateNodes(btr As BlockTableRecord, tr As Transaction, db As Database, nodes As List(Of CutNode))
        For i As Integer = 0 To nodes.Count - 1
            Dim n As CutNode = nodes(i)
            TextHelper.AddText(btr, tr, db, (i + 1).ToString(), NODE_TEXT_H,
                               New Point3d(n.X, n.Y + 0.4, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom,
                               LAYER_NODE_NO, 2)
            TextHelper.AddText(btr, tr, db, Fmt(CDec(n.DesignZ)), NODE_TEXT_H,
                               New Point3d(n.X, n.Y - 0.4, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextTop,
                               LAYER_NODE_ELEV, 3)
        Next
    End Sub

    ''' <summary>沿纵线按 SAMPLE_STEP 步长累进采样：设计标高由相邻节点线性插值，地面高程直接查数模内插；同时算坡口外放距离；记录所属直线段号与转折点标记；末尾兜底确保每个原始转折点都有计算点。</summary>
    Private Function BuildSamples(model As TerrainModel, nodes As List(Of CutNode), originalNodes As List(Of CutNode), toLeft As Boolean) As List(Of PlanSample)
        Dim samples As New List(Of PlanSample)()
        Dim cum As New List(Of Double)()
        Dim acc As Double = 0.0
        cum.Add(0.0)
        For i As Integer = 0 To nodes.Count - 2
            acc += Math.Sqrt((nodes(i + 1).X - nodes(i).X) ^ 2 + (nodes(i + 1).Y - nodes(i).Y) ^ 2)
            cum.Add(acc)
        Next

        Dim station As Double = 0.0
        For i As Integer = 0 To nodes.Count - 2
            Dim a As CutNode = nodes(i)
            Dim b As CutNode = nodes(i + 1)
            Dim segLen As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If segLen <= Eps Then Continue For
            Dim tx As Double = (b.X - a.X) / segLen
            Dim ty As Double = (b.Y - a.Y) / segLen
            Dim dirX As Double : Dim dirY As Double
            If toLeft Then dirX = -ty : dirY = tx Else dirX = ty : dirY = -tx
            Dim steps As Integer = Math.Max(1, CInt(Math.Ceiling(segLen / SAMPLE_STEP)))
            For k As Integer = 0 To steps
                Dim t As Double = k / steps
                Dim sx As Double = a.X + (b.X - a.X) * t
                Dim sy As Double = a.Y + (b.Y - a.Y) * t
                Dim sz As Double = a.DesignZ + (b.DesignZ - a.DesignZ) * t
                Dim ground As Decimal? = model.ElevateAt(CDec(sx), CDec(sy))
                Dim groundD As Double? = If(ground.HasValue, CDbl(ground.Value), Nothing)
                Dim toeR As Double = OffsetDistance(groundD, sz)
                Dim isVertex As Boolean = IsOriginalNode(sx, sy, originalNodes)
                Dim smp As New PlanSample(sx, sy, sz, groundD, station + segLen * t, toeR, i, isVertex, dirX, dirY)
                Dim toeHit As Boolean
                ResolveToe(model, sx, sy, sz, groundD, dirX, dirY, smp.ToeR, smp.ToeX, smp.ToeY, smp.ToeZ, toeHit)
                If Not toeHit Then _toeMisses.Add(smp.Station)
                samples.Add(smp)
            Next
            station += segLen
        Next

        ' 兜底：原始转折点若未被段采样覆盖，按其在 split 中的里程补一条计算点，避免折角漏点。
        For Each orig As CutNode In originalNodes
            If samples.Any(Function(s) Math.Abs(s.X - orig.X) <= Eps AndAlso Math.Abs(s.Y - orig.Y) <= Eps) Then Continue For
            Dim vi As Integer = FindOriginalIndex(nodes, orig.X, orig.Y)
            Dim ref As CutNode = If(vi > 0, nodes(vi - 1), nodes(vi + 1))
            Dim nx As Double = nodes(vi).X - ref.X
            Dim ny As Double = nodes(vi).Y - ref.Y
            Dim nLen As Double = Math.Sqrt(nx * nx + ny * ny)
            Dim dirX As Double = 1.0 : Dim dirY As Double = 0.0
            If nLen > Eps Then
                nx /= nLen : ny /= nLen
                If toLeft Then dirX = -ny : dirY = nx Else dirX = ny : dirY = -nx
            End If
            Dim ground As Decimal? = model.ElevateAt(CDec(orig.X), CDec(orig.Y))
            Dim groundD As Double? = If(ground.HasValue, CDbl(ground.Value), Nothing)
            Dim toeR As Double = OffsetDistance(groundD, orig.DesignZ)
            Dim smp As New PlanSample(orig.X, orig.Y, orig.DesignZ, groundD, cum(vi), toeR, vi, True, dirX, dirY)
            Dim toeHit As Boolean
            ResolveToe(model, orig.X, orig.Y, orig.DesignZ, groundD, dirX, dirY, smp.ToeR, smp.ToeX, smp.ToeY, smp.ToeZ, toeHit)
            If Not toeHit Then _toeMisses.Add(smp.Station)
            samples.Add(smp)
        Next
        Return samples
    End Function

    ''' <summary>判定平面坐标是否与某原始录入节点重合（折线转折点）。</summary>
    Private Shared Function IsOriginalNode(x As Double, y As Double, originalNodes As List(Of CutNode)) As Boolean
        For Each n As CutNode In originalNodes
            If Math.Abs(n.X - x) <= Eps AndAlso Math.Abs(n.Y - y) <= Eps Then Return True
        Next
        Return False
    End Function

    ''' <summary>由采样主表生成坡顶点表 dt_bp、马道点表 dt_md 与坡口射线表 dt_toe（长表：每点每级一行）；普通点 Ray=1 用段法向，转折点 Ray=1..4 四条射线；点坐标与编号一并落表。坡口记录 Level=0。</summary>
    Private Sub BuildLevelTables(model As TerrainModel, samples As List(Of PlanSample),
                                 ByRef tops As List(Of LevelRecord), ByRef bermes As List(Of LevelRecord),
                                 ByRef toeRays As List(Of LevelRecord),
                                 originalNodes As List(Of CutNode), toLeft As Boolean)
        tops = New List(Of LevelRecord)()
        bermes = New List(Of LevelRecord)()
        toeRays = New List(Of LevelRecord)()
        Dim topNo As Integer = 0
        Dim bermeNo As Integer = 0
        Dim toeNo As Integer = 0
        For Each s As PlanSample In samples
            Dim n As Integer = GetLevelCount(s.GroundZ, s.DesignZ)
            If n <= 1 Then Continue For
            If Not s.IsVertex Then
                If Not Double.IsNaN(s.ToeX) Then
                    Dim toeRec As New LevelRecord(s.Station, 0, s.ToeR, 0, toLeft, 1, s.DirX, s.DirY)
                    toeRec.PtX = s.ToeX : toeRec.PtY = s.ToeY : toeRec.PtZ = s.ToeZ
                    toeRec.PtNo = toeNo : toeNo += 1
                    toeRays.Add(toeRec)
                End If
                For j As Integer = 1 To n - 1
                    If TopOffset(j) >= s.ToeR - Eps Then Exit For
                    Dim topRec As New LevelRecord(s.Station, j, TopOffset(j), j * STEP_H, toLeft, 1, s.DirX, s.DirY)
                    FillPoint(model, s, s.DirX, s.DirY, TopOffset(j), j * STEP_H, Double.NaN, Double.NaN, topRec)
                    topRec.PtNo = topNo : topNo += 1
                    tops.Add(topRec)
                    If BermeOffset(j) < s.ToeR - Eps Then
                        Dim bermeRec As New LevelRecord(s.Station, j, BermeOffset(j), j * STEP_H, toLeft, 1, s.DirX, s.DirY)
                        FillPoint(model, s, s.DirX, s.DirY, BermeOffset(j), j * STEP_H, Double.NaN, Double.NaN, bermeRec)
                        bermeRec.PtNo = bermeNo : bermeNo += 1
                        bermes.Add(bermeRec)
                    End If
                Next
                Continue For
            End If
            Dim vi As Integer = FindOriginalIndex(originalNodes, s.X, s.Y)
            Dim prevNode As CutNode = Nothing
            Dim nextNode As CutNode = Nothing
            If vi > 0 Then prevNode = originalNodes(vi - 1)
            If vi >= 0 AndAlso vi < originalNodes.Count - 1 Then nextNode = originalNodes(vi + 1)
            Dim endPoint As Boolean = prevNode Is Nothing OrElse nextNode Is Nothing
            Dim concave As Boolean = Not endPoint AndAlso
                                     IsConcaveCorner(prevNode, s.X, s.Y, nextNode, toLeft)
            ' 首/尾端点只有一侧，不展开扇形；凸角展开 4 条射线过渡；凹角仅保留前后段两条法向射线，角部由两段偏移坡顶线相交收口。
            Dim rays As Integer()
            If endPoint Then
                rays = New Integer() {1}
            ElseIf concave Then
                rays = New Integer() {1, 4}
            Else
                rays = New Integer() {1, 2, 3, 4}
            End If
            For Each ray As Integer In rays
                Dim dirX As Double : Dim dirY As Double
                If prevNode Is Nothing OrElse nextNode Is Nothing Then
                    dirX = s.DirX : dirY = s.DirY
                Else
                    VertexRayNormal(prevNode, nextNode, s.X, s.Y, toLeft, ray, dirX, dirY)
                End If
                Dim tR As Double, tX As Double, tY As Double, tZ As Double
                Dim toeHit As Boolean
                ResolveToe(model, s.X, s.Y, s.DesignZ, s.GroundZ, dirX, dirY, tR, tX, tY, tZ, toeHit)
                If Not toeHit Then _toeMisses.Add(s.Station)
                If Not Double.IsNaN(tX) Then
                    Dim toeRec As New LevelRecord(s.Station, 0, tR, 0, toLeft, ray, dirX, dirY)
                    toeRec.PtX = tX : toeRec.PtY = tY : toeRec.PtZ = tZ
                    toeRec.PtNo = toeNo : toeNo += 1
                    toeRays.Add(toeRec)
                End If
                For j As Integer = 1 To n - 1
                    If TopOffset(j) >= s.ToeR - Eps Then Exit For
                    Dim topRec As New LevelRecord(s.Station, j, TopOffset(j), j * STEP_H, toLeft, ray, dirX, dirY)
                    Dim bermeIn As Boolean = BermeOffset(j) < s.ToeR - Eps
                    Dim bermeRec As New LevelRecord(s.Station, j, BermeOffset(j), j * STEP_H, toLeft, ray, dirX, dirY)
                    ' 凹角：以前后段偏移线交点作为角部控制点，替换转点法向射线外凸点。
                    If concave Then
                        Dim ctX As Double = Double.NaN, ctY As Double = Double.NaN
                        Dim cbX As Double = Double.NaN, cbY As Double = Double.NaN
                        Dim hitTop As Boolean = ConcaveIntersect(prevNode, s.X, s.Y, nextNode, toLeft, TopOffset(j), ctX, ctY)
                        Dim hitBerme As Boolean = ConcaveIntersect(prevNode, s.X, s.Y, nextNode, toLeft, BermeOffset(j), cbX, cbY)
                        If hitTop Then topRec.OverrideX = ctX : topRec.OverrideY = ctY
                        If hitBerme Then bermeRec.OverrideX = cbX : bermeRec.OverrideY = cbY
                    End If
                    FillPoint(model, s, dirX, dirY, TopOffset(j), j * STEP_H, topRec.OverrideX, topRec.OverrideY, topRec)
                    topRec.PtNo = topNo : topNo += 1
                    tops.Add(topRec)
                    If bermeIn Then
                        FillPoint(model, s, dirX, dirY, BermeOffset(j), j * STEP_H, bermeRec.OverrideX, bermeRec.OverrideY, bermeRec)
                        bermeRec.PtNo = bermeNo : bermeNo += 1
                        bermes.Add(bermeRec)
                    End If
                Next
            Next
        Next
    End Sub

    ''' <summary>返回与平面坐标重合的原始节点索引；未命中返回 -1。</summary>
    Private Shared Function FindOriginalIndex(nodes As List(Of CutNode), x As Double, y As Double) As Integer
        For i As Integer = 0 To nodes.Count - 1
            If Math.Abs(nodes(i).X - x) <= Eps AndAlso Math.Abs(nodes(i).Y - y) <= Eps Then Return i
        Next
        Return -1
    End Function

    ''' <summary>第 j 级坡顶点（马道 j 内缘）垂直纵线累计外放距离。</summary>
    Private Shared Function TopOffset(j As Integer) As Double
        Return (j - 1) * (SLOPE_M * STEP_H + BERME_W) + SLOPE_M * STEP_H
    End Function

    ''' <summary>第 j 级马道点（马道 j 外缘）垂直纵线累计外放距离。</summary>
    Private Shared Function BermeOffset(j As Integer) As Double
        Return j * (SLOPE_M * STEP_H + BERME_W)
    End Function

    ''' <summary>绘制平面放坡：坡口线（dt_toe）、各级坡顶线（dt_top）、各级马道线（dt_berme），按挖方段独立成线；三线均为洋红 ACI6、线宽 0.05。</summary>
    Private Sub DrawSlopePlan(btr As BlockTableRecord, tr As Transaction, db As Database,
                              samples As List(Of PlanSample), tops As List(Of LevelRecord),
                              bermes As List(Of LevelRecord), toeRays As List(Of LevelRecord), toLeft As Boolean)
        If samples.Count < 2 Then Return

        For Each ln As String In {LAYER_TOE, LAYER_SLOPE_TOP, LAYER_BERME}
            TextHelper.EnsureLayer(db, tr, ln, 6, LineWeight.LineWeight005)
        Next

        ' 坡口线：与坡顶/马道同一套分组连线；坡口线在连线前做保形抽稀，去掉密集采样造成的细碎锯齿
        DrawLevelPlan(btr, tr, db, toeRays, samples, LAYER_TOE, TOE_SIMPLIFY_TOL)

        ' 各级坡顶线 / 马道线：按级别—直线段—射线分组投影到平面，同组内沿里程连线（不抽稀）
        DrawLevelPlan(btr, tr, db, tops, samples, LAYER_SLOPE_TOP, 0.0)
        DrawLevelPlan(btr, tr, db, bermes, samples, LAYER_BERME, 0.0)

        ' 凸角转点 1/2/3/4 方向射线辅助线（凹角、端点不画）
        DrawCornerRays(btr, tr, db, toeRays, samples)
    End Sub

    ''' <summary>凸角转点处绘制 1/2/3/4 射线辅助线并在坡口点标注编号；射线长度取该射线各自坡口距离，仅凸角（含 ray2）绘制。</summary>
    Private Sub DrawCornerRays(btr As BlockTableRecord, tr As Transaction, db As Database,
                               toeRays As List(Of LevelRecord), samples As List(Of PlanSample))
        TextHelper.EnsureLayer(db, tr, LAYER_RAY, 8, LineWeight.LineWeight005)

        ' 桩号 -> 射线编号 -> 坡口射线记录
        Dim toeByStation As New Dictionary(Of Double, Dictionary(Of Integer, LevelRecord))()
        For Each r As LevelRecord In toeRays
            If r.Level <> 0 Then Continue For
            Dim map As Dictionary(Of Integer, LevelRecord) = Nothing
            If Not toeByStation.TryGetValue(r.Station, map) Then
                map = New Dictionary(Of Integer, LevelRecord)()
                toeByStation(r.Station) = map
            End If
            If Not map.ContainsKey(r.Ray) Then map(r.Ray) = r
        Next

        For Each s As PlanSample In samples
            If Not s.IsVertex Then Continue For
            Dim map As Dictionary(Of Integer, LevelRecord) = Nothing
            If Not toeByStation.TryGetValue(s.Station, map) Then Continue For
            If Not map.ContainsKey(2) Then Continue For   ' 仅凸角含 ray 2/3
            For ray As Integer = 1 To 4
                Dim r As LevelRecord = Nothing
                If Not map.TryGetValue(ray, r) Then Continue For
                Dim ex As Double, ey As Double
                If Not Double.IsNaN(r.PtX) AndAlso Not Double.IsNaN(r.PtY) Then
                    ex = r.PtX : ey = r.PtY
                ElseIf Not Double.IsNaN(r.Offset) AndAlso r.Offset > Eps Then
                    ex = s.X + r.DirX * r.Offset : ey = s.Y + r.DirY * r.Offset
                Else
                    Continue For
                End If
                Dim p1 As New Point3d(s.X, s.Y, 0.0)
                Dim p2 As New Point3d(ex, ey, 0.0)
                Dim ln As New Line(p1, p2)
                ln.LayerId = TextHelper.EnsureLayer(db, tr, LAYER_RAY)
                btr.AppendEntity(ln)
                tr.AddNewlyCreatedDBObject(ln, True)
                TextHelper.AddText(btr, tr, db, ray.ToString(), NODE_TEXT_H,
                                   New Point3d(ex, ey + 0.2, 0.0), 0.0,
                                   TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom,
                                   LAYER_RAY, 8)
            Next
        Next
    End Sub

    ''' <summary>平面结构点连线：长表记录按 (级别, 所属段, 射线编号) 分组，组内按点编号排序后用表内坐标连线；simplifyTol>0 时连线前对该组点列做保形抽稀。</summary>
    Private Sub DrawLevelPlan(btr As BlockTableRecord, tr As Transaction, db As Database,
                               records As List(Of LevelRecord), samples As List(Of PlanSample),
                               layerName As String, simplifyTol As Double)
        Dim byStation As New Dictionary(Of Double, PlanSample)()
        For Each s As PlanSample In samples
            If Not byStation.ContainsKey(s.Station) Then byStation(s.Station) = s
        Next
        Dim groups As New Dictionary(Of String, List(Of LevelRecord))()
        For Each r As LevelRecord In records
            Dim s As PlanSample = Nothing
            byStation.TryGetValue(r.Station, s)
            If s Is Nothing Then Continue For
            Dim key As String = r.Level & "|" & s.Segment & "|" & r.Ray
            Dim grp As List(Of LevelRecord) = Nothing
            If Not groups.TryGetValue(key, grp) Then
                grp = New List(Of LevelRecord)()
                groups(key) = grp
            End If
            grp.Add(r)
        Next
        For Each grp As List(Of LevelRecord) In groups.Values
            If grp.Count < 2 Then Continue For
            grp.Sort(Function(a, b) a.PtNo.CompareTo(b.PtNo))
            Dim pts As New List(Of Point2d)()
            For Each r As LevelRecord In grp
                pts.Add(New Point2d(r.PtX, r.PtY))
            Next
            If simplifyTol > Eps AndAlso pts.Count >= 3 Then pts = GeometryHelper.RdpSimplify(pts, simplifyTol)
            DrawPolyline2d(btr, tr, db, layerName, pts)
        Next

        ' 凸角角部衔接：同一转点同一级别，连成 n(前一法向点) → 1 → 2 → 3 → 4 → m(后一法向点) 一段独立折线；凹角（仅 1、4 射线）不参与。
        Dim trans As New Dictionary(Of String, List(Of LevelRecord))()
        For Each r As LevelRecord In records
            Dim s As PlanSample = Nothing
            byStation.TryGetValue(r.Station, s)
            If s Is Nothing OrElse Not s.IsVertex Then Continue For
            Dim tkey As String = r.Station & "|" & r.Level
            Dim tg As List(Of LevelRecord) = Nothing
            If Not trans.TryGetValue(tkey, tg) Then
                tg = New List(Of LevelRecord)()
                trans(tkey) = tg
            End If
            tg.Add(r)
        Next
        For Each tg As List(Of LevelRecord) In trans.Values
            If Not tg.Any(Function(r) r.Ray = 2 OrElse r.Ray = 3) Then Continue For
            Dim st As Double = tg(0).Station
            Dim lv As Integer = tg(0).Level
            Dim prev As LevelRecord = records.Where(Function(r) r.Level = lv AndAlso r.Ray = 1 AndAlso r.Station < st).
                OrderByDescending(Function(r) r.Station).FirstOrDefault()
            Dim nextR As LevelRecord = records.Where(Function(r) r.Level = lv AndAlso r.Ray = 1 AndAlso r.Station > st).
                OrderBy(Function(r) r.Station).FirstOrDefault()
            tg.Sort(Function(a, b) a.Ray.CompareTo(b.Ray))
            Dim pts As New List(Of Point2d)()
            If prev IsNot Nothing Then pts.Add(New Point2d(prev.PtX, prev.PtY))
            For Each r As LevelRecord In tg
                pts.Add(New Point2d(r.PtX, r.PtY))
            Next
            If nextR IsNot Nothing Then pts.Add(New Point2d(nextR.PtX, nextR.PtY))
            DrawPolyline2d(btr, tr, db, layerName, pts)
        Next
    End Sub

    ''' <summary>边坡立面（纵断面）图：按设计纵线直线段逐段出独立立面图，水平并排布置、段间留间距；每段只取本段采样点与级别记录，各段按自身段内里程投影。</summary>
    Private Sub DrawElevation(btr As BlockTableRecord, tr As Transaction, db As Database,
                              samples As List(Of PlanSample),
                              bermes As List(Of LevelRecord), ox As Double, oy As Double)
        If samples.Count < 2 Then Return

        ' 段顺序与起止里程
        Dim segStart As New Dictionary(Of Integer, Double)()
        Dim segEnd As New Dictionary(Of Integer, Double)()
        Dim segOrder As New List(Of Integer)()
        For Each s As PlanSample In samples
            If Not segStart.ContainsKey(s.Segment) Then
                segStart(s.Segment) = s.Station
                segOrder.Add(s.Segment)
            End If
            segEnd(s.Segment) = s.Station
        Next

        Dim cursorX As Double = ox
        For Each seg As Integer In segOrder
            Dim segSamples As New List(Of PlanSample)()
            For Each s As PlanSample In samples
                If s.Segment = seg Then segSamples.Add(s)
            Next

            Dim curves As New List(Of SectionPlotter.ProfileCurve)()

            ' 1. 设计高程线（段内里程起算）
            Dim designPts As New List(Of SectionPlotter.ProfilePoint)()
            For Each s As PlanSample In segSamples
                designPts.Add(New SectionPlotter.ProfilePoint(CDec(s.Station - segStart(seg)), CDec(s.DesignZ)))
            Next
            If designPts.Count >= 2 Then curves.Add(New SectionPlotter.ProfileCurve(designPts, LAYER_NODE_ELEV, 3, ELEV_LINE_W))

            ' 2. 坡口高程曲线（未求到坡口处断开）
            Dim toePts As New List(Of SectionPlotter.ProfilePoint)()
            For Each s As PlanSample In segSamples
                If Double.IsNaN(s.ToeZ) Then
                    If toePts.Count >= 2 Then curves.Add(New SectionPlotter.ProfileCurve(toePts, LAYER_TOE, 1, ELEV_LINE_W))
                    toePts = New List(Of SectionPlotter.ProfilePoint)()
                Else
                    toePts.Add(New SectionPlotter.ProfilePoint(CDec(s.Station - segStart(seg)), CDec(s.ToeZ)))
                End If
            Next
            If toePts.Count >= 2 Then curves.Add(New SectionPlotter.ProfileCurve(toePts, LAYER_TOE, 1, ELEV_LINE_W))

            ' 3. 各级马道线（仅 Ray=1 段法向），马道高程 = 设计标高 + 记录相对高差
            Dim maxLevel As Integer = 1
            For Each r As LevelRecord In bermes : maxLevel = Math.Max(maxLevel, r.Level) : Next
            For k As Integer = 1 To maxLevel
                Dim pts As New List(Of SectionPlotter.ProfilePoint)()
                For Each r As LevelRecord In bermes
                    If r.Level <> k OrElse r.Ray <> 1 Then Continue For
                    Dim hit As PlanSample = segSamples.FirstOrDefault(Function(x) Math.Abs(x.Station - r.Station) <= Eps)
                    If hit Is Nothing Then Continue For
                    pts.Add(New SectionPlotter.ProfilePoint(CDec(hit.Station - segStart(seg)), CDec(hit.DesignZ + r.Rise)))
                Next
                If pts.Count >= 2 Then curves.Add(New SectionPlotter.ProfileCurve(pts, LAYER_BERME, 5, ELEV_LINE_W))
            Next

            SectionPlotter.DrawProfiles(tr, db, btr, curves, cursorX, oy)

            cursorX += (segEnd(seg) - segStart(seg)) + ELEV_SEG_GAP
        Next
    End Sub

    ''' <summary>线段 p1-p2 与断面地面折线求交；相交返回 True 并输出交点 hit。</summary>
    Private Shared Function SegmentIntersectGround(p1 As Point2d, p2 As Point2d,
                                                   groundPts As List(Of Point2d), ByRef hit As Point2d) As Boolean
        Dim dx As Double = p2.X - p1.X
        Dim dy As Double = p2.Y - p1.Y
        For i As Integer = 0 To groundPts.Count - 2
            Dim g1 As Point2d = groundPts(i)
            Dim g2 As Point2d = groundPts(i + 1)
            Dim ex As Double = g2.X - g1.X
            Dim ey As Double = g2.Y - g1.Y
            Dim den As Double = dx * ey - dy * ex
            If Math.Abs(den) <= Eps Then Continue For
            Dim t As Double = ((g1.X - p1.X) * ey - (g1.Y - p1.Y) * ex) / den
            Dim u As Double = ((g1.X - p1.X) * dy - (g1.Y - p1.Y) * dx) / den
            If t >= -Eps AndAlso t <= 1.0 + Eps AndAlso u >= -Eps AndAlso u <= 1.0 + Eps Then
                hit = New Point2d(p1.X + t * dx, p1.Y + t * dy)
                Return True
            End If
        Next
        Return False
    End Function


    ''' <summary>当前挖方深度对应的放坡级数；非挖方返回 0。</summary>
    Private Shared Function GetLevelCount(groundZ As Double?, designZ As Double) As Integer
        If Not groundZ.HasValue Then Return 0
        Dim h As Double = groundZ.Value - designZ
        If h <= Eps Then Return 0
        Return CInt(Math.Ceiling(h / STEP_H))
    End Function

    ''' <summary>单级坡面 + 马道累计外放水平距离；非挖方返回 0。</summary>
    Private Shared Function OffsetDistance(groundZ As Double?, designZ As Double) As Double
        Dim n As Integer = GetLevelCount(groundZ, designZ)
        If n = 0 Then Return 0.0
        If n <= 1 Then Return SLOPE_M * (groundZ.Value - designZ)
        Dim run As Double = (n - 1) * (SLOPE_M * STEP_H + BERME_W)
        run += SLOPE_M * (groundZ.Value - designZ - (n - 1) * STEP_H)
        Return run
    End Function

    ''' <summary>
    ''' 单桩号求坡口：沿理论坡面逐级爬升，比较各级坡顶/马道点坡面高程与该处地面高程，
    ''' 定位第一个穿出地面的临界段；在该段偏距区间取小段地面断面与坡面线段精确求交。
    ''' 偏距上限 MAX_OFFSET 内未穿出判失效（hit=False），不做理论兜底。
    ''' </summary>
    Private Shared Sub ResolveToe(model As TerrainModel, x As Double, y As Double, designZ As Double,
                                  groundZ As Double?, dirX As Double, dirY As Double,
                                  ByRef toeR As Double, ByRef toeX As Double, ByRef toeY As Double, ByRef toeZ As Double,
                                  ByRef hit As Boolean)
        hit = False
        toeR = 0.0 : toeX = Double.NaN : toeY = Double.NaN : toeZ = Double.NaN
        If Not groundZ.HasValue OrElse groundZ.Value - designZ <= Eps Then Return

        Dim maxRange As Double = MAX_OFFSET

        ' 序列起点：设计边点，挖方状态下埋在地下；prev 记录上一个未穿出地面的坡面点。
        Dim prevOff As Double = 0.0
        Dim prevZ As Double = designZ
        Dim curOff As Double = 0.0
        Dim curZ As Double = designZ
        Dim exposed As Boolean = False
        Dim j As Integer = 1

        Do
            ' 第 j 级坡顶点
            Dim topOff As Double = TopOffset(j)
            If topOff > maxRange + Eps Then Exit Do
            Dim topZ As Double = designZ + j * STEP_H
            Dim topGround As Double? = QueryGround(model, x, y, dirX, dirY, topOff)
            If topGround.HasValue AndAlso topZ - topGround.Value > Eps Then
                curOff = topOff : curZ = topZ : exposed = True : Exit Do
            End If

            ' 第 j 级马道外缘点（与坡顶同高程）
            Dim bermOff As Double = BermeOffset(j)
            If bermOff <= maxRange + Eps Then
                Dim bermGround As Double? = QueryGround(model, x, y, dirX, dirY, bermOff)
                If bermGround.HasValue AndAlso topZ - bermGround.Value > Eps Then
                    prevOff = topOff : prevZ = topZ
                    curOff = bermOff : curZ = topZ : exposed = True : Exit Do
                End If
                prevOff = bermOff : prevZ = topZ
            Else
                prevOff = topOff : prevZ = topZ
            End If
            j += 1
        Loop

        If Not exposed Then Return

        ' 临界段 prev→cur：仅在该偏距区间取小段地面断面，与坡面线段精确求交（取第一处穿出）。
        Dim ground As New List(Of Point2d)()
        Dim d As Double = prevOff
        Do While d <= curOff + Eps
            Dim g As Decimal? = model.ElevateAt(CDec(x + dirX * d), CDec(y + dirY * d))
            If g.HasValue Then ground.Add(New Point2d(d, CDbl(g.Value)))
            d += OFFSET_STEP
        Loop

        Dim p1 As New Point2d(prevOff, prevZ)
        Dim p2 As New Point2d(curOff, curZ)
        Dim hitPt As Point2d
        If ground.Count >= 2 AndAlso SegmentIntersectGround(p1, p2, ground, hitPt) Then
            toeR = hitPt.X
            toeX = x + dirX * toeR
            toeY = y + dirY * toeR
            Dim gz As Decimal? = model.ElevateAt(CDec(toeX), CDec(toeY))
            toeZ = If(gz.HasValue, CDbl(gz.Value), hitPt.Y)
            hit = True
        End If
    End Sub

    ''' <summary>查数模在指定偏距处的地面高程；数模外返回 Nothing。</summary>
    Private Shared Function QueryGround(model As TerrainModel, x As Double, y As Double,
                                        dirX As Double, dirY As Double, off As Double) As Double?
        Dim g As Decimal? = model.ElevateAt(CDec(x + dirX * off), CDec(y + dirY * off))
        Return If(g.HasValue, CDbl(g.Value), Nothing)
    End Function

    ''' <summary>回填结构点平面坐标与高程：有角部覆盖点取覆盖坐标，否则按 设计点+方向×偏移；PtZ 按点坐标回查数模，查不到取设计+高差。</summary>
    Private Shared Sub FillPoint(model As TerrainModel, s As PlanSample, dirX As Double, dirY As Double,
                                 offset As Double, rise As Double, ovX As Double, ovY As Double, rec As LevelRecord)
        Dim px As Double, py As Double
        If Not Double.IsNaN(ovX) Then
            px = ovX : py = ovY
        Else
            px = s.X + dirX * offset : py = s.Y + dirY * offset
        End If
        rec.PtX = px : rec.PtY = py
        Dim g As Decimal? = model.ElevateAt(CDec(px), CDec(py))
        rec.PtZ = If(g.HasValue, CDbl(g.Value), s.DesignZ + rise)
    End Sub

    ''' <summary>临时诊断：把采样主表与各级坡顶/马道/坡口记录导出 CSV 到桌面，离线比对偏距与坐标（后续删除）。</summary>
    Private Shared Sub DumpWfpDebug(samples As List(Of PlanSample), tops As List(Of LevelRecord),
                                    bermes As List(Of LevelRecord), toeRays As List(Of LevelRecord))
        Try
            Dim lines As New List(Of String)()
            lines.Add("kind,station,level,offset,ray,x,y,designZ,groundZ,toeR,ptZ")
            Dim ci As System.Globalization.CultureInfo = System.Globalization.CultureInfo.InvariantCulture
            For Each s As PlanSample In samples
                lines.Add("sample," & s.Station.ToString("0.###", ci) & ",0,0,0," &
                          s.X.ToString("0.###", ci) & "," & s.Y.ToString("0.###", ci) & "," &
                          s.DesignZ.ToString("0.###", ci) & "," &
                          If(s.GroundZ.HasValue, s.GroundZ.Value.ToString("0.###", ci), "NA") & "," &
                          s.ToeR.ToString("0.###", ci) & ",NA")
            Next
            DumpRecs(lines, "top", tops, ci)
            DumpRecs(lines, "berme", bermes, ci)
            DumpRecs(lines, "toe", toeRays, ci)
            Dim desk As String = Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
            IO.File.WriteAllLines(IO.Path.Combine(desk, "wfp_debug.csv"), lines, New System.Text.UTF8Encoding(False))
        Catch
        End Try
    End Sub

    Private Shared Sub DumpRecs(lines As List(Of String), kind As String, recs As List(Of LevelRecord),
                                ci As System.Globalization.CultureInfo)
        For Each r As LevelRecord In recs
            lines.Add(kind & "," & r.Station.ToString("0.###", ci) & "," & r.Level & "," &
                      r.Offset.ToString("0.###", ci) & "," & r.Ray & "," &
                      r.PtX.ToString("0.###", ci) & "," & r.PtY.ToString("0.###", ci) & ",NA,NA,NA," &
                      r.PtZ.ToString("0.###", ci))
        Next
    End Sub

    ''' <summary>折线转折点处第 ray 条射线单位法向：ray=1 入段法向，ray=4 出段法向，ray=2/3 为夹角三等分插值方向；端点转点退化为唯一段法向。</summary>
    Private Shared Sub VertexRayNormal(prev As CutNode, nextNode As CutNode, vx As Double, vy As Double,
                                        toLeft As Boolean, ray As Integer, ByRef dirX As Double, ByRef dirY As Double)
        Dim nA As Vector2d = SegmentNormalXY(prev.X, prev.Y, vx, vy, toLeft)
        Dim nB As Vector2d = SegmentNormalXY(vx, vy, nextNode.X, nextNode.Y, toLeft)
        If ray = 1 Then dirX = nA.X : dirY = nA.Y : Return
        If ray = 4 Then dirX = nB.X : dirY = nB.Y : Return
        Dim angA As Double = Math.Atan2(nA.Y, nA.X)
        Dim angB As Double = Math.Atan2(nB.Y, nB.X)
        Dim delta As Double = angB - angA
        Do While delta > Math.PI : delta -= 2.0 * Math.PI : Loop
        Do While delta < -Math.PI : delta += 2.0 * Math.PI : Loop
        Dim t As Double = (ray - 1) / 3.0
        Dim ang As Double = angA + delta * t
        dirX = Math.Cos(ang) : dirY = Math.Sin(ang)
    End Sub

    Private Shared Function SegmentNormalXY(ax As Double, ay As Double, bx As Double, by As Double, toLeft As Boolean) As Vector2d
        Dim dx As Double = bx - ax
        Dim dy As Double = by - ay
        Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
        If len <= Eps Then Return New Vector2d(1.0, 0.0)
        dx /= len : dy /= len
        If toLeft Then Return New Vector2d(-dy, dx)
        Return New Vector2d(dy, -dx)
    End Function

    ''' <summary>判定转折点是否为放坡侧凹角：入段/出段切线叉积 cross；右侧放坡 cross 为负是凹角，左侧镜像 cross 为正为凹角。</summary>
    Private Shared Function IsConcaveCorner(prev As CutNode, vx As Double, vy As Double, nextNode As CutNode, toLeft As Boolean) As Boolean
        Dim tAx As Double = vx - prev.X : Dim tAy As Double = vy - prev.Y
        Dim lA As Double = Math.Sqrt(tAx * tAx + tAy * tAy)
        Dim tBx As Double = nextNode.X - vx : Dim tBy As Double = nextNode.Y - vy
        Dim lB As Double = Math.Sqrt(tBx * tBx + tBy * tBy)
        If lA <= Eps OrElse lB <= Eps Then Return False
        tAx /= lA : tAy /= lA : tBx /= lB : tBy /= lB
        Dim cross As Double = tAx * tBy - tAy * tBx
        If toLeft Then Return cross > Eps
        Return cross < -Eps
    End Function

    ''' <summary>凹角前后段偏移 R 的平行坡顶线交点：入段线 PA+λ·tA，出段线 PB+μ·tB；成功返回 True，交点经 cx/cy 带出。</summary>
    Private Shared Function ConcaveIntersect(prev As CutNode, vx As Double, vy As Double, nextNode As CutNode,
                                             toLeft As Boolean, offsetR As Double, ByRef cx As Double, ByRef cy As Double) As Boolean
        Dim tAx As Double = vx - prev.X : Dim tAy As Double = vy - prev.Y
        Dim lA As Double = Math.Sqrt(tAx * tAx + tAy * tAy)
        Dim tBx As Double = nextNode.X - vx : Dim tBy As Double = nextNode.Y - vy
        Dim lB As Double = Math.Sqrt(tBx * tBx + tBy * tBy)
        If lA <= Eps OrElse lB <= Eps Then Return False
        tAx /= lA : tAy /= lA : tBx /= lB : tBy /= lB
        Dim nA As Vector2d = SegmentNormalXY(prev.X, prev.Y, vx, vy, toLeft)
        Dim nB As Vector2d = SegmentNormalXY(vx, vy, nextNode.X, nextNode.Y, toLeft)
        Dim pAx As Double = vx + nA.X * offsetR : Dim pAy As Double = vy + nA.Y * offsetR
        Dim pBx As Double = vx + nB.X * offsetR : Dim pBy As Double = vy + nB.Y * offsetR
        Dim dx As Double = pBx - pAx : Dim dy As Double = pBy - pAy
        Dim cross As Double = tAx * tBy - tAy * tBx
        If Math.Abs(cross) <= Eps Then Return False
        Dim lambda As Double = (dx * tBy - dy * tBx) / cross
        cx = pAx + lambda * tAx
        cy = pAy + lambda * tAy
        Return True
    End Function

    ''' <summary>两点线段入库。</summary>
    ''' <summary>在节点处绘制临时叉号（两条交叉短线），返回实体 ObjectId 列表。</summary>
    Private Shared Function DrawCross(btr As BlockTableRecord, tr As Transaction, db As Database,
                                      p As Point3d) As List(Of ObjectId)
        Dim ids As New List(Of ObjectId)()
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_CROSS, 1)
        Dim h As Double = CROSS_SIZE
        Dim corners As Point3d() = {
            New Point3d(p.X - h, p.Y - h, p.Z), New Point3d(p.X + h, p.Y + h, p.Z),
            New Point3d(p.X - h, p.Y + h, p.Z), New Point3d(p.X + h, p.Y - h, p.Z)}
        For k As Integer = 0 To 1
            Dim ln As New Line(corners(2 * k), corners(2 * k + 1))
            ln.LayerId = layerId
            btr.AppendEntity(ln)
            tr.AddNewlyCreatedDBObject(ln, True)
            ids.Add(ln.ObjectId)
        Next
        Return ids
    End Function

    ''' <summary>删除临时叉号实体并清空列表；已擦除或打开失败的对象跳过，不中断整体。</summary>
    Private Shared Sub EraseCross(tr As Transaction, ByRef ids As List(Of ObjectId))
        If ids Is Nothing Then Return
        For Each id As ObjectId In ids
            Try
                If id.IsValid AndAlso Not id.IsErased Then
                    Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForWrite), Entity)
                    ent.Erase()
                End If
            Catch
            End Try
        Next
        ids.Clear()
    End Sub

    ''' <summary>多点折线入库。</summary>
    Private Shared Sub DrawPolyline2d(btr As BlockTableRecord, tr As Transaction, db As Database,
                                      layerName As String, pts As List(Of Point2d))
        If pts.Count < 2 Then Return
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, pts(i), 0.0, 0.0, 0.0)
        Next
        pl.LayerId = TextHelper.EnsureLayer(db, tr, layerName)
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    Private Shared Function Fmt(v As Decimal) As String
        Return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
    End Function

    ''' <summary>dt_slope 采样主表：平面坐标 + 设计/地面高程 + 里程 + 坡口线外放距离（相对设计纵线）；Segment 为所属直线段号，IsVertex 标记是否为折线转折点（原始节点）。</summary>
    Private Class PlanSample
        Public X As Double
        Public Y As Double
        Public DesignZ As Double
        Public GroundZ As Double?
        Public Station As Double
        Public ToeR As Double
        ''' <summary>坡口点平面坐标与高程（坡面与地面交点；未求到坡口时为 NaN）。</summary>
        Public ToeX As Double = Double.NaN
        Public ToeY As Double = Double.NaN
        Public ToeZ As Double = Double.NaN
        Public Segment As Integer
        Public IsVertex As Boolean
        Public DirX As Double
        Public DirY As Double

        Public Sub New(x As Double, y As Double, designZ As Double, groundZ As Double?, station As Double,
                       toeR As Double, segment As Integer, isVertex As Boolean, dirX As Double, dirY As Double)
            Me.X = x : Me.Y = y : Me.DesignZ = designZ : Me.GroundZ = groundZ
            Me.Station = station : Me.ToeR = toeR : Me.Segment = segment : Me.IsVertex = isVertex
            Me.DirX = dirX : Me.DirY = dirY
        End Sub
    End Class

    ''' <summary>dt_top / dt_berme 长表记录：某桩号某级结构点，距离与高差均相对设计纵线（设计高程）；ToLeft 记录左/右侧；Ray 记录射线编号（普通点=1，转折点 4 条射线依次 1/2/3/4）；DirX/DirY 为该射线单位平面方向。</summary>
    Private Class LevelRecord
        Public Station As Double
        Public Level As Integer
        Public Offset As Double
        Public Rise As Double
        Public ToLeft As Boolean
        Public Ray As Integer
        Public DirX As Double
        Public DirY As Double
        ''' <summary>角部控制点平面覆盖坐标；NaN 表示未覆盖，投影仍按 设计点+方向×偏移。</summary>
        Public OverrideX As Double = Double.NaN
        Public OverrideY As Double = Double.NaN
        ''' <summary>结构点平面坐标与高程（PtZ 按点坐标回查数模，查不到取设计+高差）。</summary>
        Public PtX As Double = Double.NaN
        Public PtY As Double = Double.NaN
        Public PtZ As Double = Double.NaN
        ''' <summary>点编号：表内从 0 自增，连线按编号顺序。</summary>
        Public PtNo As Integer = 0

        Public Sub New(station As Double, level As Integer, offset As Double, rise As Double, toLeft As Boolean,
                       ray As Integer, dirX As Double, dirY As Double)
            Me.Station = station : Me.Level = level : Me.Offset = offset : Me.Rise = rise
            Me.ToLeft = toLeft : Me.Ray = ray : Me.DirX = dirX : Me.DirY = dirY
        End Sub
    End Class

End Class
