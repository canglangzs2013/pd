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
''' 选择一根多段线后弹出桩号设置窗口：起始、终止桩号（纯数字，单位 m）可编辑，
''' 可添加平面转折点、按间距等间距布置，设置桩号在线路左侧/右侧及桩号线长度后绘制。
''' 桩号标记统一由 StationHelper.DrawStationMark 绘制（与挡墙平面布置图共用）。
''' </summary>
Public Class Command_StationDraw

    Private Shared ReadOnly LAYER_LINE As String = app_name_simple & "_桩号_桩号线"
    Private Shared ReadOnly LAYER_TEXT As String = app_name_simple & "_桩号_桩号文字"
    Private Const STATION_COLOR As Integer = 3

    <CommandMethod("BSZH")>
    Public Sub DrawStations()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        Dim db As Database = doc.Database
        ed.WriteMessage(vbLf & app_name & "绘制桩号 bszh")
        Try
            Dim plId As ObjectId = ObjectId.Null
            If Not Module_DqPlan.SelectPolyline(ed, "请选择需要绘制桩号的多段线（一次只能选一根）", plId) Then Return

            Dim path As PolylinePath
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim pl As Polyline = TryCast(tr.GetObject(plId, OpenMode.ForRead), Polyline)
                If pl Is Nothing Then Return
                If pl.Closed Then
                    ed.WriteMessage(vbLf & "闭合多段线没有起终点，请选择非闭合多段线，命令退出。")
                    Return
                End If
                path = New PolylinePath(pl)
                tr.Commit()
            End Using
            If path.TotalLength <= 0.0 Then
                ed.WriteMessage(vbLf & "所选多段线长度为 0，命令退出。")
                Return
            End If

            Dim count As Integer = 0
            Using form As New Form_StationDraw(path)
                If form.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                    ed.WriteMessage(vbLf & "已取消绘制桩号。")
                    Return
                End If
                count = DrawByResult(db, path, form.ResultStations, form.TickLength, form.IsLeftSide)
            End Using
            ed.WriteMessage(vbLf & prefix_name & "已绘制 " & count & " 个桩号。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘制桩号出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>按设置窗口的结果逐桩绘制桩号标记，返回绘制数量。</summary>
    Private Shared Function DrawByResult(db As Database, path As PolylinePath, dt As DataTable,
                                         tickLen As Double, leftSide As Boolean) As Integer
        Dim count As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            For Each r As DataRow In dt.Rows
                Dim angle As Double = 0.0
                Dim p As Point2d = path.PointAt(Convert.ToDouble(r("距离")), angle)
                StationHelper.DrawStationMark(btr, tr, db, CDec(r("桩号")), p.X, p.Y, angle, tickLen,
                                              LAYER_LINE, LAYER_TEXT, leftSide, StationHelper.DefaultTextHeight,
                                              StationHelper.DefaultTextOffset, STATION_COLOR)
                count += 1
            Next
            tr.Commit()
        End Using
        Return count
    End Function

End Class

''' <summary>多段线（含圆弧 bulge）按平面里程取点与切线方向：供桩号沿线路定位。</summary>
Public Class PolylinePath

    Private Class Segment
        Public Start As Point2d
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
    Private ReadOnly _segs As New List(Of Segment)()

    Public Sub New(pl As Polyline)
        Dim n As Integer = pl.NumberOfVertices
        For i As Integer = 0 To n - 1
            Vertices.Add(pl.GetPoint2dAt(i))
        Next
        VertexDists.Add(0.0)
        For i As Integer = 0 To n - 2
            Dim seg As Segment = BuildSegment(Vertices(i), Vertices(i + 1), pl.GetBulgeAt(i))
            _segs.Add(seg)
            TotalLength += seg.Length
            VertexDists.Add(TotalLength)
        Next
    End Sub

    ''' <summary>由起终点与 bulge（tan(转角/4)）构造直线或圆弧段，圆弧段带圆心、半径与带符号转角。</summary>
    Private Shared Function BuildSegment(a As Point2d, b As Point2d, bulge As Double) As Segment
        Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
        Dim chord As Double = Math.Sqrt(dx * dx + dy * dy)
        Dim seg As New Segment With {.Start = a, .Length = chord}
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

End Class