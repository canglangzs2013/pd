Imports System.Collections.Generic
Imports System.Linq
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 剖面图上的「平面构造物」位置标记：剖切折线与图上带 HW_terrain 属性、对象类型为平面构造物的多段线求交，
''' 交点换算成沿剖线的里程后交给 SectionPlotter 画竖线并标注名称。
''' 三个剖切命令（tinsec / hwsec / hwsecf）共用本函数，里程口径与各自的剖面点一致（沿折线平面累计长度）。
''' 里程一律是 XY 平面里程，不含 Z：三维多段线的顶点只取平面投影，竖直段里程为 0、不增长；
''' 与剖面曲线的桩号同一把尺子，标记竖线才不会偏位。
''' </summary>
Friend Module Module_SectionMarker

    ''' <summary>
    ''' 一条剖切线切到的全部平面构造物交点：里程 + 构造物名称，按里程升序。
    ''' 面状构造物被剖开时进出各有一个交点，各出一根竖线；顶点处相邻两边共用的交点按「同名 + 1 cm 内」合并。
    ''' </summary>
    Friend Function PlanObjMarks(db As Database, verts As List(Of Point3d)) As List(Of SectionPlotter.SectionMarker)
        Dim marks As New List(Of SectionPlotter.SectionMarker)()
        If verts Is Nothing OrElse verts.Count < 2 Then Return marks

        Dim cum As New List(Of Double)()          ' 各节点的累计里程，与剖面点同一口径
        cum.Add(0.0)
        For i As Integer = 1 To verts.Count - 1
            cum.Add(cum(i - 1) + PlanLength(verts(i - 1), verts(i)))
        Next

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(
                CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)(BlockTableRecord.ModelSpace),
                OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim pl As Polyline = TryCast(tr.GetObject(id, OpenMode.ForRead), Polyline)
                If pl Is Nothing Then Continue For
                Dim vals As List(Of TypedValue) = XDataHelper.Values(pl, Command_SweepSlope.CUT_XDATA_APP)
                If vals Is Nothing OrElse vals.Count < 2 Then Continue For
                If TypeNameOf(vals(0).Value) <> Command_SweepSlope.OT_PLANOBJ Then Continue For
                CollectHits(pl, verts, cum, TypeNameOf(vals(1).Value), marks)
            Next
            tr.Commit()
        End Using

        Dim res As New List(Of SectionPlotter.SectionMarker)()
        For Each m As SectionPlotter.SectionMarker In marks.OrderBy(Function(q As SectionPlotter.SectionMarker) q.Station).ToList()
            If res.Count > 0 Then
                Dim last As SectionPlotter.SectionMarker = res(res.Count - 1)
                If last.Name = m.Name AndAlso Math.Abs(CDbl(last.Station - m.Station)) < 0.01 Then Continue For
            End If
            res.Add(m)
        Next
        Return res
    End Function

    ''' <summary>一条平面构造物多段线与剖切折线的全部交点，按里程写入 marks。</summary>
    Private Sub CollectHits(pl As Polyline, verts As List(Of Point3d), cum As List(Of Double),
                            objName As String, marks As List(Of SectionPlotter.SectionMarker))
        Dim n As Integer = pl.NumberOfVertices
        Dim edgeCnt As Integer = If(pl.Closed, n, n - 1)
        For k As Integer = 0 To edgeCnt - 1
            Dim a As Point2d = pl.GetPoint2dAt(k)
            Dim b As Point2d = pl.GetPoint2dAt((k + 1) Mod n)
            For s As Integer = 0 To verts.Count - 2
                Dim t As Double = 0.0
                If TrySegHit(a.X, a.Y, b.X, b.Y, verts(s).X, verts(s).Y, verts(s + 1).X, verts(s + 1).Y, t) Then
                    marks.Add(New SectionPlotter.SectionMarker() With {
                        .Station = CDec(cum(s) + PlanLength(verts(s), verts(s + 1)) * t),
                        .Name = objName})
                End If
            Next
        Next
    End Sub

    ''' <summary>两线段求交：命中时返回交点沿第二条线（剖切段）的比例 t∈[0,1]。平行或共线视为不交，交给相邻边。</summary>
    Private Function TrySegHit(ax As Double, ay As Double, bx As Double, by As Double,
                               cx As Double, cy As Double, dx As Double, dy As Double,
                               ByRef t As Double) As Boolean
        Dim rx As Double = bx - ax, ry As Double = by - ay
        Dim sx As Double = dx - cx, sy As Double = dy - cy
        Dim den As Double = rx * sy - ry * sx
        If Math.Abs(den) < 1.0E-12 Then Return False
        Dim qx As Double = cx - ax, qy As Double = cy - ay
        Dim u As Double = (qx * sy - qy * sx) / den          ' 构造物边上的比例
        t = (qx * ry - qy * rx) / den                        ' 剖切段上的比例
        Return u >= -1.0E-9 AndAlso u <= 1.0 + 1.0E-9 AndAlso t >= -1.0E-9 AndAlso t <= 1.0 + 1.0E-9
    End Function

    ''' <summary>XData 字段取字符串：空值返回空串，不抛异常。</summary>
    Private Function TypeNameOf(v As Object) As String
        If v Is Nothing Then Return ""
        Return v.ToString()
    End Function

    ''' <summary>两点平面距离。</summary>
    Private Function PlanLength(a As Point3d, b As Point3d) As Double
        Return Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
    End Function

End Module