Imports System.Collections.Generic
Imports System.Data
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports DataTable = System.Data.DataTable

''' <summary>
''' 绘制桩号命令：bszh（工具箱「边坡绘制」组）。
''' 选择一根多段线（支持二维多段线与三维多段线，三维多段线忽略节点 Z，按平面多段线处理）后弹出桩号设置窗口：
''' 桩号表列 序号/桩号/类型只读、名称可编辑，可导入 .st 桩号文件、添加平面转折点、按间距等间距布置、
''' 添加平面构造物与设计纵线交点；设置桩号在线路左侧/中间/右侧及桩号线长度后绘制。
''' 桩号标记统一由 StationHelper.DrawStationMark 绘制（与挡墙平面布置图共用）；桩号名称非空时同时标注名称。
''' </summary>
Public Class Command_StationDraw

    Private Shared ReadOnly LAYER_LINE As String = app_name_simple & "_绘制桩号_桩号线"
    Private Shared ReadOnly LAYER_TEXT As String = app_name_simple & "_绘制桩号_桩号文字"
    Private Const STATION_COLOR As Integer = 6

    <CommandMethod("BSZH")>
    Public Sub DrawStations()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        Dim db As Database = doc.Database
        ed.WriteMessage(vbLf & app_name & "绘制桩号 bszh")
        Try
            Dim plId As ObjectId = ObjectId.Null
            If Not SelectStationPolyline(ed, plId) Then Return

            Dim path As PolylinePath
            Dim savedData As DataTable = Nothing, savedSettings As DataTable = Nothing
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim ent As Entity = TryCast(tr.GetObject(plId, OpenMode.ForRead), Entity)
                path = BuildPlanPath(tr, ent)
                If path Is Nothing Then Return
                If path.Closed Then
                    ed.WriteMessage(vbLf & "闭合多段线没有起终点，请选择非闭合多段线，命令退出。")
                    Return
                End If
                savedData = StationHelper.ReadStationTable(tr, plId)
                savedSettings = StationHelper.ReadStationSettings(tr, plId)
                tr.Commit()
            End Using
            If path.TotalLength <= 0.0 Then
                ed.WriteMessage(vbLf & "所选多段线长度为 0，命令退出。")
                Return
            End If

            Dim count As Integer = 0
            Using form As New Form_StationDraw(path, Function(designLine As Boolean) ScanRouteIntersections(db, path, plId, designLine), savedData, savedSettings)
                If form.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                    ed.WriteMessage(vbLf & "已取消绘制桩号。")
                    Return
                End If
                count = DrawByResult(db, path, form.ResultStations, form.TickLength, form.IsLeftSide, form.IsMiddle, form.TextHeight,
                                 form.StationPrefix, form.StationPrecision)
                SaveStationExtension(db, plId, form)
            End Using
            ed.WriteMessage(vbLf & prefix_name & "已绘制 " & count & " 个桩号。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘制桩号出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>单选一条多段线（支持二维/三维多段线）；取消/ESC 返回 False。</summary>
    Private Shared Function SelectStationPolyline(ed As Editor, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "请选择需要绘制桩号的多段线（支持多段线/三维多段线）")
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline3d), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>扫描模型空间里带 HW_terrain 属性的平面构造物或设计纵线，求它们与线路的平面交点，
    ''' 返回 DataTable（列：距离 = 沿线路距起点的里程 m，名称 = 构造物/设计纵线名称），按距离升序。</summary>
    Public Shared Function ScanRouteIntersections(db As Database, path As PolylinePath,
                                                   routeId As ObjectId, designLine As Boolean) As DataTable
        Dim dt As New DataTable()
        dt.Columns.Add("距离", GetType(Double))
        dt.Columns.Add("名称", GetType(String))
        Dim wantKind As String = If(designLine, Command_SweepSlope.OT_AXIS, Command_SweepSlope.OT_PLANOBJ)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                If id = routeId Then Continue For
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing Then Continue For
                If Not (TypeOf ent Is Polyline OrElse TypeOf ent Is Polyline3d) Then Continue For
                Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, Command_SweepSlope.CUT_XDATA_APP)
                If vals Is Nothing OrElse vals.Count < 2 Then Continue For
                If Convert.ToString(vals(0).Value) <> wantKind Then Continue For
                Dim cand As PolylinePath = BuildPlanPath(tr, ent)
                If cand Is Nothing OrElse cand.Vertices.Count < 2 Then Continue For
                Dim objName As String
                If designLine Then
                    objName = Command_HwSlope.AxisNameFromVals(vals)
                Else
                    objName = Convert.ToString(vals(1).Value).Trim()
                    If objName = "" Then objName = Command_SweepSlope.OT_PLANOBJ
                End If
                For Each d As Double In path.IntersectStations(cand)
                    dt.Rows.Add(d, objName)
                Next
            Next
            tr.Commit()
        End Using
        Return dt
    End Function

    ''' <summary>按平面投影构造路径：二维/三维多段线一律只取 X、Y，忽略节点 Z（标高）与三维属性。</summary>
    Private Shared Function BuildPlanPath(tr As Transaction, ent As Entity) As PolylinePath
        Dim pl As Polyline = TryCast(ent, Polyline)
        If pl IsNot Nothing Then Return New PolylinePath(pl)
        Dim pl3 As Polyline3d = TryCast(ent, Polyline3d)
        If pl3 IsNot Nothing Then Return New PolylinePath(tr, pl3)
        Return Nothing
    End Function

    ''' <summary>按设置窗口的结果逐桩绘制桩号标记，返回绘制数量。</summary>
    Private Shared Function DrawByResult(db As Database, path As PolylinePath, dt As DataTable,
                                         tickLen As Double, leftSide As Boolean, middle As Boolean, textHeight As Double,
                                         stationPrefix As String, stationPrecision As String) As Integer
        Dim count As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            For Each r As DataRow In dt.Rows
                Dim angle As Double = 0.0
                Dim p As Point2d = path.PointAt(Convert.ToDouble(r("距离")), angle)
                Dim markName As String = Convert.ToString(r("名称")).Trim()
                StationHelper.DrawStationMark(btr, tr, db, CDec(r("桩号")), p.X, p.Y, angle, tickLen,
                                              LAYER_LINE, LAYER_TEXT, leftSide, textHeight,
                                              textHeight * StationHelper.TextOffsetRatio, STATION_COLOR,
                                              useKmFormat:=True, noteText:=markName, noteLayer:=LAYER_TEXT,
                                              byLayerColor:=True, stationPrefix:=stationPrefix, stationPrecision:=stationPrecision,
                                              centerTick:=middle)
                count += 1
            Next
            tr.Commit()
        End Using
        Return count
    End Function

    ''' <summary>把本次绘制采用的桩号表和设置写回线路对象的扩展字典，下次选同一线路自动恢复。</summary>
    Private Shared Sub SaveStationExtension(db As Database, routeId As ObjectId, form As Form_StationDraw)
        Dim settings As DataTable = StationHelper.BuildStationSettings(form.TickLength, form.IsLeftSide, form.IsMiddle,
                                                                      form.TextHeight, form.StationPrefix, form.StationPrecision)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            StationHelper.WriteStationExtension(db, tr, routeId, form.ResultStations, settings)
            tr.Commit()
        End Using
    End Sub

End Class

''' <summary>多段线（含圆弧 bulge）按平面里程取点与切线方向：供桩号沿线路定位。</summary>
Public Class PolylinePath

    Private Class Segment
        Public Start As Point2d
        Public EndPoint As Point2d
        Public Length As Double
        Public IsArc As Boolean
        Public Center As Point2d
        Public Radius As Double
        Public StartAngle As Double
        Public Sweep As Double
    End Class

    Public ReadOnly Vertices As New List(Of Point2d)()
    Public ReadOnly VertexDists As New List(Of Double)()
    Public Property TotalLength As Double
    Public ReadOnly Property Closed As Boolean
    Private ReadOnly _segs As New List(Of Segment)()

    ''' <summary>统一取平面坐标：所有参与桩号交点计算的多段线（线路、平面构造物、设计纵线）一律只看 X、Y，
    ''' 忽略标高 Z、三维多段线的高程变化等三维属性。</summary>
    Private Shared Function PlanPoint(p As Point3d) As Point2d
        Return New Point2d(p.X, p.Y)
    End Function

    Public Sub New(pl As Polyline)
        Closed = pl.Closed
        Dim n As Integer = pl.NumberOfVertices
        For i As Integer = 0 To n - 1
            Vertices.Add(PlanPoint(pl.GetPoint3dAt(i)))
        Next
        VertexDists.Add(0.0)
        For i As Integer = 0 To n - 2
            Dim seg As Segment = BuildSegment(Vertices(i), Vertices(i + 1), pl.GetBulgeAt(i))
            _segs.Add(seg)
            TotalLength += seg.Length
            VertexDists.Add(TotalLength)
        Next
        If Closed AndAlso n >= 2 Then
            Dim closeSeg As Segment = BuildSegment(Vertices(n - 1), Vertices(0), pl.GetBulgeAt(n - 1))
            _segs.Add(closeSeg)
            TotalLength += closeSeg.Length
        End If
    End Sub

    ''' <summary>三维多段线构造路径：逐顶点投影到 XY 平面按直线段多段线处理，完全忽略节点的 Z（三维属性）。</summary>
    Public Sub New(tr As Transaction, pl As Polyline3d)
        Closed = pl.Closed
        For Each vid As ObjectId In pl
            Dim v As PolylineVertex3d = TryCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d)
            If v IsNot Nothing Then Vertices.Add(PlanPoint(v.Position))
        Next
        VertexDists.Add(0.0)
        Dim n As Integer = Vertices.Count
        Dim edgeCnt As Integer = If(Closed AndAlso n >= 2, n, n - 1)
        For i As Integer = 0 To edgeCnt - 1
            Dim seg As Segment = BuildSegment(Vertices(i), Vertices((i + 1) Mod n), 0.0)
            _segs.Add(seg)
            TotalLength += seg.Length
            If i < n - 1 Then VertexDists.Add(TotalLength)
        Next
    End Sub

    ''' <summary>由起终点与 bulge（tan(转角/4)）构造直线或圆弧段，圆弧段带圆心、半径与带符号转角。</summary>
    Private Shared Function BuildSegment(a As Point2d, b As Point2d, bulge As Double) As Segment
        Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
        Dim chord As Double = Math.Sqrt(dx * dx + dy * dy)
        Dim seg As New Segment With {.Start = a, .EndPoint = b, .Length = chord}
        If Math.Abs(bulge) < 1.0E-12 OrElse chord < 1.0E-12 Then Return seg

        Dim sweep As Double = 4.0 * Math.Atan(bulge)
        Dim radius As Double = chord / (2.0 * Math.Sin(Math.Abs(sweep) / 2.0))
        Dim ux As Double = dx / chord, uy As Double = dy / chord
        ' 圆心：弦中点沿弦左法向偏移，偏移量带 sweep 符号（负 bulge 为顺时针，圆心在另一侧）
        Dim h As Double = Math.Sign(sweep) * radius * Math.Cos(sweep / 2.0)
        Dim center As New Point2d((a.X + b.X) / 2.0 - uy * h, (a.Y + b.Y) / 2.0 + ux * h)
        seg.IsArc = True
        seg.Center = center
        seg.Radius = radius
        seg.StartAngle = Math.Atan2(a.Y - center.Y, a.X - center.X)
        seg.Sweep = sweep
        seg.Length = radius * Math.Abs(sweep)
        Return seg
    End Function

    ''' <summary>取距多段线起点 d（m）处的点与线路前进方向切线角（弧度）；顶点处取前后方向角平分线。</summary>
    Public Function PointAt(d As Double, ByRef angle As Double) As Point2d
        If d < 0.0 Then d = 0.0
        If d > TotalLength Then d = TotalLength
        For i As Integer = 0 To Vertices.Count - 1
            If Math.Abs(d - VertexDists(i)) <= 1.0E-6 Then
                angle = VertexAngle(i)
                Return Vertices(i)
            End If
        Next
        For i As Integer = 0 To _segs.Count - 1
            If d > VertexDists(i + 1) + 1.0E-9 Then Continue For
            Dim seg As Segment = _segs(i)
            If seg.Length <= 1.0E-12 Then Continue For
            Dim s As Double = Math.Max(0.0, Math.Min(seg.Length, d - VertexDists(i)))
            If seg.IsArc Then
                Dim ang As Double = seg.StartAngle + seg.Sweep * (s / seg.Length)
                angle = ang + Math.Sign(seg.Sweep) * Math.PI / 2.0
                Return New Point2d(seg.Center.X + seg.Radius * Math.Cos(ang),
                                   seg.Center.Y + seg.Radius * Math.Sin(ang))
            End If
            Dim b As Point2d = Vertices(i + 1)
            Dim t As Double = s / seg.Length
            angle = Math.Atan2(b.Y - seg.Start.Y, b.X - seg.Start.X)
            Return New Point2d(seg.Start.X + (b.X - seg.Start.X) * t, seg.Start.Y + (b.Y - seg.Start.Y) * t)
        Next
        angle = VertexAngle(Vertices.Count - 1)
        Return Vertices(Vertices.Count - 1)
    End Function

    ''' <summary>平面转折点（线路方向发生改变的内部顶点）序号列表。</summary>
    Public Function TurnVertexIndices() As List(Of Integer)
        Dim list As New List(Of Integer)()
        For i As Integer = 1 To Vertices.Count - 2
            If _segs(i - 1).Length <= 1.0E-12 OrElse _segs(i).Length <= 1.0E-12 Then Continue For
            Dim d1 As Point2d = SegmentDirection(i - 1, True)
            Dim d2 As Point2d = SegmentDirection(i, False)
            Dim cross As Double = d1.X * d2.Y - d1.Y * d2.X
            Dim dot As Double = d1.X * d2.X + d1.Y * d2.Y
            If Math.Abs(Math.Atan2(cross, dot)) > 1.0E-6 Then list.Add(i)
        Next
        Return list
    End Function

    ''' <summary>第 segIndex 段在起点或终点处的单位切线方向。</summary>
    Private Function SegmentDirection(segIndex As Integer, atEnd As Boolean) As Point2d
        Dim seg As Segment = _segs(segIndex)
        Dim a As Double
        If seg.IsArc Then
            a = seg.StartAngle + If(atEnd, seg.Sweep, 0.0) + Math.Sign(seg.Sweep) * Math.PI / 2.0
        Else
            Dim b As Point2d = Vertices(segIndex + 1)
            a = Math.Atan2(b.Y - seg.Start.Y, b.X - seg.Start.X)
        End If
        Return New Point2d(Math.Cos(a), Math.Sin(a))
    End Function

    ''' <summary>顶点处线路前进方向角：前后段单位切线向量求和（角平分）；端点取单侧方向，掉头取来向。</summary>
    Private Function VertexAngle(vi As Integer) As Double
        Dim sx As Double = 0.0, sy As Double = 0.0
        If vi > 0 AndAlso _segs(vi - 1).Length > 1.0E-12 Then
            Dim d As Point2d = SegmentDirection(vi - 1, True)
            sx += d.X : sy += d.Y
        End If
        If vi < _segs.Count AndAlso _segs(vi).Length > 1.0E-12 Then
            Dim d As Point2d = SegmentDirection(vi, False)
            sx += d.X : sy += d.Y
        End If
        If Math.Sqrt(sx * sx + sy * sy) < 1.0E-9 Then
            If vi > 0 AndAlso _segs(vi - 1).Length > 1.0E-12 Then
                Dim d As Point2d = SegmentDirection(vi - 1, True)
                Return Math.Atan2(d.Y, d.X)
            End If
            Return 0.0
        End If
        Return Math.Atan2(sy, sx)
    End Function

    ' ===== 与另一条多段线求平面交点（支持直线段、圆弧段、闭合段）=====

    ''' <summary>求本路径与另一条路径的全部平面交点，返回沿本路径距起点的里程列表（升序去重）。</summary>
    Public Function IntersectStations(other As PolylinePath) As List(Of Double)
        Dim hits As New List(Of Double)()
        For i As Integer = 0 To _segs.Count - 1
            Dim a As Segment = _segs(i)
            If a.Length <= 1.0E-12 Then Continue For
            For j As Integer = 0 To other._segs.Count - 1
                Dim b As Segment = other._segs(j)
                If b.Length <= 1.0E-12 Then Continue For
                For Each t As Double In SegmentHits(a, b)
                    hits.Add(Math.Max(0.0, Math.Min(TotalLength, VertexDists(i) + a.Length * t)))
                Next
            Next
        Next
        hits.Sort()
        Dim res As New List(Of Double)()
        For Each d As Double In hits
            If res.Count = 0 OrElse Math.Abs(d - res(res.Count - 1)) > 1.0E-4 Then res.Add(d)
        Next
        Return res
    End Function

    ''' <summary>两段求交，返回交点在本段（a）上的比例 t∈[0,1]；平行/共线视为不交。</summary>
    Private Shared Function SegmentHits(a As Segment, b As Segment) As List(Of Double)
        Dim res As New List(Of Double)()
        If Not a.IsArc AndAlso Not b.IsArc Then
            Dim rx As Double = a.EndPoint.X - a.Start.X, ry As Double = a.EndPoint.Y - a.Start.Y
            Dim sx As Double = b.EndPoint.X - b.Start.X, sy As Double = b.EndPoint.Y - b.Start.Y
            Dim den As Double = rx * sy - ry * sx
            If Math.Abs(den) < 1.0E-12 Then Return res
            Dim qx As Double = b.Start.X - a.Start.X, qy As Double = b.Start.Y - a.Start.Y
            Dim t As Double = (qx * sy - qy * sx) / den
            Dim u As Double = (qx * ry - qy * rx) / den
            If t >= -1.0E-9 AndAlso t <= 1.0 + 1.0E-9 AndAlso u >= -1.0E-9 AndAlso u <= 1.0 + 1.0E-9 Then
                AddSegParam(res, t)
            End If
        ElseIf Not a.IsArc AndAlso b.IsArc Then
            Dim roots As New List(Of Double)()
            LineCircleRoots(a, b, roots)
            For Each t As Double In roots
                If Not Double.IsNaN(ArcParam(b, SegPoint(a, t))) Then res.Add(t)
            Next
        ElseIf a.IsArc AndAlso Not b.IsArc Then
            Dim roots As New List(Of Double)()
            LineCircleRoots(b, a, roots)
            For Each u As Double In roots
                Dim ta As Double = ArcParam(a, SegPoint(b, u))
                If Not Double.IsNaN(ta) Then res.Add(ta)
            Next
        Else
            ArcArcHits(a, b, res)
        End If
        Return res
    End Function

    ''' <summary>直线段与整圆求交，返回直线段上的比例 t（已筛 [0,1]）。</summary>
    Private Shared Sub LineCircleRoots(line As Segment, arc As Segment, roots As List(Of Double))
        Dim rx As Double = line.EndPoint.X - line.Start.X, ry As Double = line.EndPoint.Y - line.Start.Y
        Dim fx As Double = line.Start.X - arc.Center.X, fy As Double = line.Start.Y - arc.Center.Y
        Dim qa As Double = rx * rx + ry * ry
        If qa < 1.0E-24 Then Return
        Dim qb As Double = 2.0 * (fx * rx + fy * ry)
        Dim qc As Double = fx * fx + fy * fy - arc.Radius * arc.Radius
        Dim disc As Double = qb * qb - 4.0 * qa * qc
        If disc < -1.0E-9 Then Return
        If disc < 0.0 Then disc = 0.0
        Dim sq As Double = Math.Sqrt(disc)
        AddSegParam(roots, (-qb - sq) / (2.0 * qa))
        If sq > 1.0E-9 Then AddSegParam(roots, (-qb + sq) / (2.0 * qa))
    End Sub

    ''' <summary>两圆弧求交（整圆求交后校验各自转角范围），返回 a 上的比例 t。</summary>
    Private Shared Sub ArcArcHits(a As Segment, b As Segment, res As List(Of Double))
        Dim dx As Double = b.Center.X - a.Center.X, dy As Double = b.Center.Y - a.Center.Y
        Dim d As Double = Math.Sqrt(dx * dx + dy * dy)
        If d < 1.0E-12 Then Return
        If d > a.Radius + b.Radius + 1.0E-9 OrElse d < Math.Abs(a.Radius - b.Radius) - 1.0E-9 Then Return
        Dim aa As Double = (a.Radius * a.Radius - b.Radius * b.Radius + d * d) / (2.0 * d)
        Dim h2 As Double = a.Radius * a.Radius - aa * aa
        If h2 < -1.0E-9 Then Return
        Dim h As Double = Math.Sqrt(Math.Max(0.0, h2))
        Dim ux As Double = dx / d, uy As Double = dy / d
        Dim mx As Double = a.Center.X + ux * aa, my As Double = a.Center.Y + uy * aa
        Dim cnt As Integer = If(h > 1.0E-9, 2, 1)
        For k As Integer = 0 To cnt - 1
            Dim sgn As Double = If(k = 0, -1.0, 1.0)
            Dim pt As New Point2d(mx - uy * h * sgn, my + ux * h * sgn)
            Dim ta As Double = ArcParam(a, pt)
            If Not Double.IsNaN(ta) AndAlso Not Double.IsNaN(ArcParam(b, pt)) Then AddSegParam(res, ta)
        Next
    End Sub

    ''' <summary>比例在 [0,1] 内（含容差）才加入列表，并夹紧到端点。</summary>
    Private Shared Sub AddSegParam(list As List(Of Double), t As Double)
        If t >= -1.0E-9 AndAlso t <= 1.0 + 1.0E-9 Then list.Add(Math.Max(0.0, Math.Min(1.0, t)))
    End Sub

    ''' <summary>圆弧上一点对应的比例 t∈[0,1]；超出圆弧转角范围返回 NaN。</summary>
    Private Shared Function ArcParam(s As Segment, pt As Point2d) As Double
        Dim twoPi As Double = Math.PI * 2.0
        Dim ang As Double = Math.Atan2(pt.Y - s.Center.Y, pt.X - s.Center.X)
        If Double.IsNaN(ang) Then Return Double.NaN
        Dim delta As Double
        If s.Sweep >= 0.0 Then
            delta = ((ang - s.StartAngle) Mod twoPi + twoPi) Mod twoPi
            If delta > twoPi - 1.0E-9 Then delta = 0.0
            If delta > s.Sweep + 1.0E-9 Then Return Double.NaN
        Else
            delta = -(((s.StartAngle - ang) Mod twoPi + twoPi) Mod twoPi)
            If delta < -(twoPi - 1.0E-9) Then delta = 0.0
            If delta < s.Sweep - 1.0E-9 Then Return Double.NaN
        End If
        If Math.Abs(s.Sweep) < 1.0E-12 Then Return Double.NaN
        Return Math.Max(0.0, Math.Min(1.0, delta / s.Sweep))
    End Function

    ''' <summary>段上比例 t 处的点（直线按端点插值，圆弧按起始角 + 转角比例取点）。</summary>
    Private Shared Function SegPoint(s As Segment, t As Double) As Point2d
        If s.IsArc Then
            Dim ang As Double = s.StartAngle + s.Sweep * t
            Return New Point2d(s.Center.X + s.Radius * Math.Cos(ang), s.Center.Y + s.Radius * Math.Sin(ang))
        End If
        Return New Point2d(s.Start.X + (s.EndPoint.X - s.Start.X) * t,
                            s.Start.Y + (s.EndPoint.Y - s.Start.Y) * t)
    End Function

End Class