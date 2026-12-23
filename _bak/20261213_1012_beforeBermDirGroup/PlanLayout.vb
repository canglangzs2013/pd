Imports System.Collections.Generic
Imports System.Data
Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 边坡平面布置图（wfplan）：一次画全「边坡范围线 + 坡口线 + 马道线（示坡线线型）+ 边坡线」四条线，
''' 全部装进一个随机命名的块再插入模型空间，块参照在图上置顶；范围线内部在块内最底层做遮罩（无边框），
''' 地形图线被压在遮罩下面，图面只剩边坡布置。
''' 数据全取内存（③ 放坡跑过一次即可）：范围线取图上 3D 面的 XY 投影边界，坡口线取 dt坡口线，
''' 马道/边坡线取 dt_plan_line + dt_plan_node；示坡线挂在马道线上，比例 1，齿朝放坡方向
''' （外法线按设计纵线定，落在右侧就把线倒序，见 ToeSideFirst）。
''' 线型文件 spx示坡线du.lin 放程序目录（与 Slope_ratio.dll 同级），靠 ltypeshp.shx 的 TRACK1 齿。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const PLAN_LAYOUT_LAYER As String = "HW_地形剖切_平面布置图"
    Private Const ARROW_LT_NAME As String = "示坡线du"
    Private Const ARROW_LT_ALIAS As String = "spx"
    Private Const ARROW_LT_FILE As String = "spx示坡线du.lin"
    ''' <summary>示坡线线型比例：线型自身一个循环约 3.6 个绘图单位，比例 1 即一个齿约 3.6 m。</summary>
    Private Const ARROW_LT_SCALE As Double = 1.0

    <CommandMethod("wfplan")>
    Public Sub DrawPlanLayout()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制边坡平面布置图 wfplan")

        ' 1. 三份数据自检：范围线（坡口线 + 设计纵线围合，取不到才退回图上 3D 面投影边界）、
        ' 坡口线（dt坡口线）、马道/边坡线（dt_plan_*）
        Dim outer As New List(Of List(Of Double()))()
        Dim holes As New List(Of List(Of Double()))()
        Dim gapMax As Double = 0.0
        If Not ToeBoundaryRings(db, outer) Then
            If Not BoundaryRings(db, outer, holes, gapMax) Then
                ' 区分两种情况：图上压根没有面，还是有面但缺属性（导入模型重建的面、别人的面）
                Dim nFace As Integer = CountFaces(db)
                If nFace = 0 Then
                    ed.WriteMessage(vbLf & prefix_name & "图上没有 3D 面，画不出边坡范围线；请先运行 ③ 放坡。")
                Else
                    ed.WriteMessage(vbLf & prefix_name & "图上有 " & nFace & " 个 3D 面，但都不带本工具箱的属性（" &
                                    CUT_XDATA_APP & "），认不出哪些是放坡面；请运行 ③ 放坡重做，或导入模型后重跑。")
                End If
                Return
            End If
        End If
        Dim toeSegs As List(Of ToeSegment) = ToeSegments()
        Dim hasPlan As Boolean = _planLinesDt IsNot Nothing AndAlso _planLinesDt.Rows.Count > 0 AndAlso
                                 _planNodesDt IsNot Nothing AndAlso _planNodesDt.Rows.Count > 0
        If toeSegs.Count = 0 AndAlso Not hasPlan Then
            ed.WriteMessage(vbLf & prefix_name & "内存里没有坡口线 / 平面线数据，请先运行 ③ 放坡（wftrimray3）。")
            Return
        End If

        Try
            Dim nBound As Integer = 0, nToe As Integer = 0, nSlope As Integer = 0, nBerm As Integer = 0
            Dim ltName As String = ""
            Dim blockName As String = ""
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForWrite), BlockTable)
                Dim ms As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                ' 先清掉上一批布置图（该图层上的块参照连同其块定义），避免新旧叠在图面上
                Dim stale As New List(Of ObjectId)()
                Dim layId As ObjectId = TextHelper.EnsureLayer(db, tr, PLAN_LAYOUT_LAYER)
                For Each id As ObjectId In ms
                    Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                    If ent IsNot Nothing AndAlso ent.LayerId = layId Then stale.Add(id)
                Next
                For Each id As ObjectId In stale
                    Dim oldBr As BlockReference = TryCast(tr.GetObject(id, OpenMode.ForWrite), BlockReference)
                    If oldBr Is Nothing Then Continue For
                    Dim defId As ObjectId = oldBr.BlockTableRecord
                    oldBr.Erase()
                    Dim def As BlockTableRecord = TryCast(tr.GetObject(defId, OpenMode.ForWrite), BlockTableRecord)
                    If def IsNot Nothing AndAlso Not def.IsErased Then def.Erase()
                Next
                blockName = NewLayoutBlockName(bt)
                Dim btr As New BlockTableRecord()
                btr.Name = blockName
                bt.Add(btr)
                tr.AddNewlyCreatedDBObject(btr, True)

                ltName = EnsureArrowLinetype(db, tr, ed)

                ' 遮罩先入块：块内最底层，只遮范围线内部（空洞不遮），无边框
                HideWipeoutFrame(ed)
                For Each ring As List(Of Double()) In outer
                    AddWipeout(btr, tr, ring)
                Next

                ' 范围线：红色、宽 0.2、闭合（外轮廓与空洞都画）
                For Each group As List(Of List(Of Double())) In New List(Of List(Of List(Of Double())))() From {outer, holes}
                    For Each ring As List(Of Double()) In group
                        AddPlanPolyline(btr, tr, RingPts(ring), FACE_BOUND_LAYER, 1, FACE_BOUND_WIDTH, "", True)
                        nBound += 1
                    Next
                Next

                ' 坡口线：青、宽 0.2
                For Each seg As ToeSegment In toeSegs
                    If seg.Pts.Count < 2 Then Continue For
                    Dim pts As New List(Of Point2d)()
                    For Each p As Point3d In seg.Pts
                        pts.Add(New Point2d(p.X, p.Y))
                    Next
                    If seg.Pts(0).Z < seg.Pts(seg.Pts.Count - 1).Z Then pts.Reverse()
                    AddPlanPolyline(btr, tr, pts, TRIMRAY_TOE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                    nToe += 1
                Next

                ' 马道线挂示坡线线型，边坡线普通线型。示坡线的齿一律朝放坡方向：
                ' 齿在线型的左侧，线往哪个方向画齿就朝哪一侧，所以马道线必须先按边坡组统一走向（EnforceBermDir），
                ' 逐条各算各的会像之前那样同一条边坡里有的朝左、有的朝右。
                ' 数据源：内存 dt_plan_line（跑过平面截断 wfpplantrim3d）优先，没有就从图上按对象类型读
                Dim berms As New List(Of List(Of Point2d))()
                Dim bermGrp As New List(Of Integer)()
                Dim bermLev As New List(Of Integer)()
                If Not hasPlan Then
                    CollectPlanLinesFromDrawing(btr, ms, tr, berms, bermGrp, bermLev, nSlope)
                Else
                    Dim view As New DataView(_planLinesDt)
                    view.Sort = "GroupNo, Ord, LineNo"
                    For Each drv As DataRowView In view
                        Dim kind As String = CStr(drv.Row("类型"))
                        If kind = "边坡" Then
                            Dim sp As List(Of Point2d) = PlanLinePts2d(CInt(drv.Row("LineNo")), False)
                            If sp.Count < 2 Then Continue For
                            AddPlanPolyline(btr, tr, sp, SLOPE_LINE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                            nSlope += 1
                        ElseIf kind = "马道" Then
                            Dim bp As List(Of Point2d) = PlanLinePts2d(CInt(drv.Row("LineNo")), False)
                            If bp.Count < 2 Then Continue For
                            berms.Add(bp)
                            bermGrp.Add(CInt(drv.Row("GroupNo")))
                            bermLev.Add(CInt(drv.Row("Level")))
                        End If
                    Next
                End If
                EnforceBermDir(berms, bermGrp, bermLev, toeSegs)
                For Each bp As List(Of Point2d) In berms
                    AddPlanPolyline(btr, tr, bp, BERM_LINE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, ltName, False)
                    nBerm += 1
                Next

                ' 插块并整块置顶：块内遮罩在最底层，块参照压在模型空间所有对象之上
                Dim br As New BlockReference(Point3d.Origin, btr.ObjectId)
                br.LayerId = TextHelper.EnsureLayer(db, tr, PLAN_LAYOUT_LAYER)
                ms.AppendEntity(br)
                tr.AddNewlyCreatedDBObject(br, True)
                Dim dot As DrawOrderTable = DirectCast(tr.GetObject(ms.DrawOrderTableId, OpenMode.ForWrite), DrawOrderTable)
                dot.MoveToTop(New ObjectIdCollection() From {br.ObjectId})
                tr.Commit()
            End Using

            ed.WriteMessage(vbLf & prefix_name & "平面布置图完成：范围线 " & nBound & " 条、坡口线 " & nToe &
                            " 条、边坡线 " & nSlope & " 条、马道线 " & nBerm &
                            " 条（示坡线），已装块「" & blockName &
                            "」并置顶（图层 " & PLAN_LAYOUT_LAYER & "）。")
            If Not hasPlan AndAlso nSlope + nBerm > 0 Then
                ed.WriteMessage(vbLf & prefix_name & "内存里没有 dt_plan_line（没跑平面截断 wfpplantrim3d），" &
                                "边坡线/马道线按图上的三维线读取落图。")
            End If
            If String.IsNullOrEmpty(ltName) Then
                ed.WriteMessage(vbLf & prefix_name & "⚠ 示坡线线型没加载成功，马道线按普通线画出：" &
                                "把 " & ARROW_LT_FILE & " 放到程序目录后重跑本命令。")
            Else
                ed.WriteMessage(vbLf & prefix_name & "马道线线型 " & ltName & "（比例 " & ARROW_LT_SCALE.ToString("0.0") &
                                "，一个齿约 " & (3.6 * ARROW_LT_SCALE).ToString("0.0") & " m，齿朝放坡方向）。")
            End If
            If holes.Count > 0 Then
                ed.WriteMessage(vbLf & prefix_name & "范围线内有空洞 " & holes.Count & " 处，已画出但未加遮罩（洞是没面的地方）。")
            End If
            If gapMax > 0.0 Then
                ed.WriteMessage(vbLf & prefix_name & "⚠ 三角网边界有接缝，最大缺口 " & gapMax.ToString("0.000") & " m。")
            End If
        Catch ex As System.Exception
            ' 带上出错方法名：ZWCAD 里不少 API 是「未实现」桩，光看 Message 定位不到是哪一句
            Dim where As String = ""
            If ex.TargetSite IsNot Nothing Then
                where = "（" & ex.TargetSite.DeclaringType.Name & "." & ex.TargetSite.Name & "）"
            End If
            ed.WriteMessage(vbLf & prefix_name & "绘制边坡平面布置图出错：" & ex.Message & where)
        End Try
    End Sub

    ''' <summary>数图上的 3DFACE 个数（不管有没有属性），用于区分「没有面」和「面缺属性」。</summary>
    Private Shared Function CountFaces(db As Database) As Integer
        Dim n As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                If TypeOf tr.GetObject(id, OpenMode.ForRead) Is Face Then n += 1
            Next
            tr.Commit()
        End Using
        Return n
    End Function

    ''' <summary>随机块名：同一张图反复出图不重名，不影响既有块。</summary>
    Private Shared Function NewLayoutBlockName(bt As BlockTable) As String
        Dim name As String = ""
        Do
            name = "SLOPE_PLAN_" & Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant()
        Loop While bt.Has(name)
        Return name
    End Function

    ''' <summary>
    ''' 加载示坡线线型：.lin 与 DLL 同目录，先按文件内的中文名加载，失败再按别名 spx 加载；
    ''' 图上已有该线型则直接用。返回线型名，未加载成功返回空串（边坡线退回普通线型）。
    ''' </summary>
    Private Shared Function EnsureArrowLinetype(db As Database, tr As Transaction, ed As Editor) As String
        Dim lt As LinetypeTable = DirectCast(tr.GetObject(db.LinetypeTableId, OpenMode.ForRead), LinetypeTable)
        For Each nm As String In New String() {ARROW_LT_NAME, ARROW_LT_ALIAS}
            If lt.Has(nm) Then Return nm
        Next
        Dim path As String = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(GetType(Command_SweepSlope).Assembly.Location), ARROW_LT_FILE)
        If Not System.IO.File.Exists(path) Then Return ""
        For Each nm As String In New String() {ARROW_LT_NAME, ARROW_LT_ALIAS}
            Try
                db.LoadLineTypeFile(nm, path)
                If lt.Has(nm) Then Return nm
            Catch
                ' 换别名再试：.lin 里的中文名与系统编码不一致时靠第二段别名兜底
            End Try
        Next
        Return ""
    End Function

    ''' <summary>范围线内部遮罩：闭合环转擦除对象，关掉边框（只要遮罩效果不要线框）。
    ''' 环是三角网真实边界，点数可能上万，按 0.1 m 容差抽稀后建遮罩，形状不变但实体轻得多。</summary>
    Private Shared Sub AddWipeout(btr As BlockTableRecord, tr As Transaction, ring As List(Of Double()))
        If ring Is Nothing OrElse ring.Count < 3 Then Exit Sub
        Dim raw As New List(Of Point2d)(ring.Count)
        For Each p As Double() In ring
            raw.Add(New Point2d(p(0), p(1)))
        Next
        Dim pts As New Point2dCollection()
        For Each p As Point2d In GeometryHelper.RdpSimplify(raw, 0.1)
            pts.Add(p)
        Next
        If pts.Count < 3 Then Exit Sub
        Dim w As New Wipeout()
        w.SetFrom(pts, Vector3d.ZAxis)
        ' 边框开关不能写 w.HasFrame：ZWCAD 里那个属性是未实现桩（赋值直接抛 NotImplementedException），
        ' 只能靠系统变量 WIPEOUTFRAME 控制，见 HideWipeoutFrame。
        btr.AppendEntity(w)
        tr.AddNewlyCreatedDBObject(w, True)
    End Sub

    ''' <summary>关掉遮罩边框：WIPEOUTFRAME=0（不显示不打印）。原本已是 0 就不动，避免反复刷提示。</summary>
    Private Shared Sub HideWipeoutFrame(ed As Editor)
        Try
            If Convert.ToInt32(Application.GetSystemVariable("WIPEOUTFRAME")) <> 0 Then
                Application.SetSystemVariable("WIPEOUTFRAME", 0)
                ed.WriteMessage(vbLf & prefix_name & "遮罩边框已关（WIPEOUTFRAME 置 0）；要显示边框时手动改回 1。")
            End If
        Catch
            ' 变量名不存在或被锁就跳过：遮罩照插，只是可能带边框
        End Try
    End Sub

    ''' <summary>平面多段线入块：Z 恒为 0，指定图层/颜色/全局宽度/线型，linetype 为空则不设线型。</summary>
    Private Shared Sub AddPlanPolyline(btr As BlockTableRecord, tr As Transaction, pts As List(Of Point2d),
                                       layerName As String, aci As Integer, width As Double,
                                       linetype As String, closed As Boolean)
        Dim pl As New Polyline(pts.Count)
        For k As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(k, pts(k), 0.0, 0.0, 0.0)
        Next
        pl.Elevation = 0.0
        If width > 0.0 Then pl.ConstantWidth = width
        pl.Closed = closed
        pl.LayerId = TextHelper.EnsureLayer(btr.Database, tr, layerName)
        pl.ColorIndex = aci
        If Not String.IsNullOrEmpty(linetype) Then
            pl.Linetype = linetype
            pl.LinetypeScale = ARROW_LT_SCALE
        End If
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>
    ''' 内存里没有 dt_plan_line 时的兜底：直接读图上本工具箱的三维多段线，按对象类型认边坡线/马道线，
    ''' 边坡线当场落图；马道线只收集（连同 XData 里的边坡编号与级别），交给 EnforceBermDir 统一定向后再画。
    ''' </summary>
    Private Shared Sub CollectPlanLinesFromDrawing(btr As BlockTableRecord, ms As BlockTableRecord, tr As Transaction,
                                                   berms As List(Of List(Of Point2d)), groups As List(Of Integer),
                                                   levels As List(Of Integer), ByRef nSlope As Integer)
        For Each id As ObjectId In ms
            Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
            Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
            If p3 Is Nothing Then Continue For
            Dim kind As String = LineKindOf(ent)
            If kind <> KIND_SLOPE AndAlso kind <> KIND_BERM Then Continue For
            Dim pts As New List(Of Point2d)()
            For Each vid As ObjectId In p3
                Dim v As Point3d = DirectCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position
                pts.Add(New Point2d(v.X, v.Y))
            Next
            If pts.Count < 2 Then Continue For
            If kind = KIND_SLOPE Then
                AddPlanPolyline(btr, tr, pts, SLOPE_LINE_LAYER, PLAN2D_ACI, PLAN2D_WIDTH, "", False)
                nSlope += 1
            Else
                Dim gv As Integer() = LevelLineInfo(ent)
                berms.Add(pts) : groups.Add(gv(0)) : levels.Add(gv(1))
            End If
        Next
    End Sub

    ''' <summary>马道/边坡线 XData 里的（边坡编号, 级别）；读不到给 (0, 0)。</summary>
    Private Shared Function LevelLineInfo(ent As Entity) As Integer()
        Dim res As Integer() = {0, 0}
        Dim rb As ResultBuffer = XDataHelper.Read(ent, CUT_XDATA_APP)
        If rb Is Nothing Then Return res
        Dim i As Integer = 0
        For Each tv As TypedValue In rb
            If tv.TypeCode = DxfCode.ExtendedDataInteger16 Then
                If i = 0 Then res(0) = CInt(tv.Value)
                If i = 1 Then res(1) = CInt(tv.Value) : Exit For
                i += 1
            End If
        Next
        rb.Dispose()
        Return res
    End Function

    ''' <summary>
    ''' 马道线定一次朝向，让示坡线的齿朝放坡方向。齿画在线型的左侧，而线型图案从多段线起点铺，
    ''' 所以「起点→终点」一反过来齿就落到另一侧——同一条边坡里各条线走向不一致时，图上就是有的朝左有的朝右。
    ''' 这里按边坡编号分组，组内先算一个目标走向（见 BermTargetDir），每条线再按与目标走向的点积统一对齐。
    ''' </summary>
    Private Shared Sub EnforceBermDir(berms As List(Of List(Of Point2d)), groups As List(Of Integer),
                                      levels As List(Of Integer), toeSegs As List(Of ToeSegment))
        If berms Is Nothing OrElse berms.Count = 0 Then Return
        Dim keys As New List(Of Integer)()
        For Each g As Integer In groups
            If Not keys.Contains(g) Then keys.Add(g)
        Next
        Dim target As New Dictionary(Of Integer, Point2d)()
        For Each g As Integer In keys
            Dim pts As New List(Of List(Of Point2d))()
            Dim lvs As New List(Of Integer)()
            For i As Integer = 0 To berms.Count - 1
                If groups(i) <> g Then Continue For
                pts.Add(berms(i)) : lvs.Add(levels(i))
            Next
            target(g) = BermTargetDir(pts, lvs, AllToePts(toeSegs))
        Next
        ' 逐条对齐到目标走向：反向就整条倒序（几何不变，只翻齿的侧别）
        For i As Integer = 0 To berms.Count - 1
            Dim d As Point2d = target(groups(i))
            If d Is Nothing Then Continue For
            Dim p As List(Of Point2d) = berms(i)
            If p.Count < 2 Then Continue For
            If (p(p.Count - 1).X - p(0).X) * d.X + (p(p.Count - 1).Y - p(0).Y) * d.Y < 0.0 Then p.Reverse()
        Next
    End Sub

    ''' <summary>
    ''' 一组马道线（同一条边坡）的示坡线目标走向：取组内最长那条的弦当基准方向，
    ''' 再让放坡方向落在它的左侧（叉积 &gt; 0），否则把基准方向反转；齿在左侧，就朝放坡方向了。
    ''' </summary>
    Private Shared Function BermTargetDir(pts As List(Of List(Of Point2d)), levels As List(Of Integer),
                                          toePts As List(Of Point2d)) As Point2d
        Dim best As List(Of Point2d) = Nothing
        Dim bestLen As Double = -1.0
        For Each p As List(Of Point2d) In pts
            If p.Count < 2 Then Continue For
            Dim len As Double = Math.Sqrt((p(p.Count - 1).X - p(0).X) ^ 2 + (p(p.Count - 1).Y - p(0).Y) ^ 2)
            If len > bestLen Then bestLen = len : best = p
        Next
        If best Is Nothing Then Return Nothing
        Dim dx As Double = best(best.Count - 1).X - best(0).X
        Dim dy As Double = best(best.Count - 1).Y - best(0).Y
        Dim n As Point2d = BermOutward(pts, levels, toePts)
        If n Is Nothing Then Return New Point2d(dx, dy)
        If dx * n.Y - dy * n.X >= 0.0 Then Return New Point2d(dx, dy)
        Return New Point2d(-dx, -dy)
    End Function

    ''' <summary>
    ''' 放坡方向（外法线）：边坡是自设计面往外逐级放的，所以「最低级马道质心 → 最高级马道质心」就是朝外；
    ''' 组内只有一级时退到坡口线质心（坡口在最外）。取不到返回 Nothing。
    ''' </summary>
    Private Shared Function BermOutward(pts As List(Of List(Of Point2d)), levels As List(Of Integer),
                                        toePts As List(Of Point2d)) As Point2d
        Dim lo As Integer = Integer.MaxValue, hi As Integer = Integer.MinValue
        For Each lv As Integer In levels
            lo = Math.Min(lo, lv) : hi = Math.Max(hi, lv)
        Next
        Dim a As Point2d = LevelCentroid(pts, levels, lo)
        Dim b As Point2d = If(hi > lo, LevelCentroid(pts, levels, hi), Nothing)
        If b Is Nothing AndAlso toePts IsNot Nothing AndAlso toePts.Count > 0 Then b = AvgPt(toePts)
        If a Is Nothing OrElse b Is Nothing Then Return Nothing
        Dim nx As Double = b.X - a.X, ny As Double = b.Y - a.Y
        Dim len As Double = Math.Sqrt(nx * nx + ny * ny)
        If len <= 1.0E-9 Then Return Nothing
        Return New Point2d(nx / len, ny / len)
    End Function

    ''' <summary>某一级所有马道线节点的质心；该级没有线返回 Nothing。</summary>
    Private Shared Function LevelCentroid(pts As List(Of List(Of Point2d)), levels As List(Of Integer),
                                          level As Integer) As Point2d
        Dim all As New List(Of Point2d)()
        For i As Integer = 0 To pts.Count - 1
            If levels(i) = level Then all.AddRange(pts(i))
        Next
        Return AvgPt(all)
    End Function

    ''' <summary>点表质心；空表返回 Nothing。</summary>
    Private Shared Function AvgPt(pts As List(Of Point2d)) As Point2d
        If pts Is Nothing OrElse pts.Count = 0 Then Return Nothing
        Dim sx As Double = 0.0, sy As Double = 0.0
        For Each p As Point2d In pts
            sx += p.X : sy += p.Y
        Next
        Return New Point2d(sx / pts.Count, sy / pts.Count)
    End Function

    ''' <summary>所有坡口线的节点摊平（算外法线用）。</summary>
    Private Shared Function AllToePts(toeSegs As List(Of ToeSegment)) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        If toeSegs Is Nothing Then Return res
        For Each seg As ToeSegment In toeSegs
            If seg.Pts Is Nothing Then Continue For
            For Each p As Point3d In seg.Pts
                res.Add(New Point2d(p.X, p.Y))
            Next
        Next
        Return res
    End Function

    ''' <summary>边界环（X/Y 成对）转平面点表。</summary>
    Private Shared Function RingPts(ring As List(Of Double())) As List(Of Point2d)
        Dim res As New List(Of Point2d)(ring.Count)
        For Each p As Double() In ring
            res.Add(New Point2d(p(0), p(1)))
        Next
        Return res
    End Function

End Class