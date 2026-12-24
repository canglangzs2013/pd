Imports System.Collections.Generic
Imports System.Linq
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 剖面图上的位置标记（竖线 + 名称 + 桩号）：剖切折线与图上带 HW_terrain 扩展属性（程序名 CUT_XDATA_APP）的对象求交，
''' 交点换算成沿剖线的里程后交给 SectionPlotter 画竖线并标注名称与桩号。
''' 两类对象都只靠扩展属性识别（不看图层）：
''' 1) 平面构造物（对象类型 平面构造物，名称写在第 2 个字段）：tinsec / hwsec / hwsecf 用 PlanObjMarks；
''' 2) 桩号中心线（程序名 HW_station，对象类型 桩号中心线，二维/三维多段线都认，名称固定「桩号中心线」）：同 PlanObjMarks；
''' 3) 设计纵线（对象类型 设计纵线，二维/三维多段线都认，名称取 XData 中 "N=..." 字段，默认「设计纵线」）：tinsec 用 DesignLineMarks。
''' 里程口径与各自的剖面点一致（沿折线平面累计长度）；里程一律是 XY 平面里程，不含 Z：
''' 三维多段线的顶点只取平面投影，竖直段里程为 0、不增长；与剖面曲线的桩号同一把尺子，标记竖线才不会偏位。
''' </summary>
Friend Module Module_SectionMarker

    ''' <summary>
    ''' 一条剖切线切到的全部平面构造物交点：里程 + 构造物名称，按里程升序。
    ''' 面状构造物被剖开时进出各有一个交点，各出一根竖线；顶点处相邻两边共用的交点按「同名 + 1 cm 内」合并。
    ''' </summary>
    Friend Function PlanObjMarks(db As Database, verts As List(Of Point3d)) As List(Of SectionPlotter.SectionMarker)
        Return ScanMarks(db, verts, False, ObjectId.Null)
    End Function

    ''' <summary>
    ''' 一条剖切线切到的全部设计纵线交点：里程 + 名称（取 XData 的 "N=..." 字段，缺省「设计纵线」），按里程升序，合并规则同平面构造物。
    ''' excludeId 为本次剖切线本身（它自己就是设计纵线时不算切到，不出标记）。
    ''' </summary>
    Friend Function DesignLineMarks(db As Database, verts As List(Of Point3d),
                                    excludeId As ObjectId) As List(Of SectionPlotter.SectionMarker)
        Return ScanMarks(db, verts, True, excludeId)
    End Function

    ''' <summary>沿剖切折线扫描模型空间求交点：designLine=False 找平面构造物，True 找设计纵线；按里程升序并合并同名近点。</summary>
    Private Function ScanMarks(db As Database, verts As List(Of Point3d), designLine As Boolean,
                               excludeId As ObjectId) As List(Of SectionPlotter.SectionMarker)
        Dim marks As New List(Of SectionPlotter.SectionMarker)()
        If verts Is Nothing OrElse verts.Count < 2 Then Return marks

        Dim cum As New List(Of Double)()          ' 各节点的累计里程，与剖面点同一口径
        cum.Add(0.0)
        For i As Integer = 1 To verts.Count - 1
            cum.Add(cum(i - 1) + PlanLength(verts(i - 1), verts(i)))
        Next

        Dim wantKind As String = If(designLine, Command_SweepSlope.OT_AXIS, Command_SweepSlope.OT_PLANOBJ)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(
                CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)(BlockTableRecord.ModelSpace),
                OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                If designLine AndAlso id = excludeId Then Continue For
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing Then Continue For
                ' 先认平面构造物（只认轻量多段线），再认桩号中心线（二维、三维多段线都认）；设计纵线单独一条分支
                Dim objName As String = ""
                If designLine Then
                    Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, Command_SweepSlope.CUT_XDATA_APP)
                    If vals Is Nothing OrElse vals.Count < 2 Then Continue For
                    If TypeNameOf(vals(0).Value) <> wantKind Then Continue For
                    objName = Command_HwSlope.AxisNameFromVals(vals)
                Else
                    Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, Command_SweepSlope.CUT_XDATA_APP)
                    If vals IsNot Nothing AndAlso vals.Count >= 2 AndAlso TypeNameOf(vals(0).Value) = wantKind Then
                        If Not (TypeOf ent Is Polyline) Then Continue For
                        objName = TypeNameOf(vals(1).Value)
                    Else
                        vals = XDataHelper.Values(ent, StationHelper.STATION_XDATA_APP)
                        If vals Is Nothing OrElse vals.Count < 1 Then Continue For
                        If TypeNameOf(vals(0).Value) <> StationHelper.STATION_OBJECT_TYPE Then Continue For
                        objName = StationHelper.STATION_OBJECT_TYPE
                    End If
                End If
                Dim closed As Boolean = False
                Dim pts As List(Of Point3d) = PolyPoints(tr, ent, closed)
                If pts Is Nothing OrElse pts.Count < 2 Then Continue For
                CollectHits(pts, closed, verts, cum, objName, marks)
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

    ''' <summary>取多段线顶点（二维轻量多段线 / 三维多段线都支持，其它实体返回 Nothing），closed 回传闭合标志。</summary>
    Private Function PolyPoints(tr As Transaction, ent As Entity, ByRef closed As Boolean) As List(Of Point3d)
        closed = False
        Dim pts As New List(Of Point3d)()
        Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
        If p3 IsNot Nothing Then
            closed = p3.Closed
            For Each vid As ObjectId In p3
                pts.Add(CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
            Next
            Return pts
        End If
        Dim pl As Polyline = TryCast(ent, Polyline)
        If pl Is Nothing Then Return Nothing
        closed = pl.Closed
        For i As Integer = 0 To pl.NumberOfVertices - 1
            pts.Add(pl.GetPoint3dAt(i))
        Next
        Return pts
    End Function

    ''' <summary>一条多段线（pts + closed）与剖切折线的全部交点，按里程写入 marks。</summary>
    Private Sub CollectHits(pts As List(Of Point3d), closed As Boolean, verts As List(Of Point3d), cum As List(Of Double),
                            objName As String, marks As List(Of SectionPlotter.SectionMarker))
        Dim n As Integer = pts.Count
        Dim edgeCnt As Integer = If(closed, n, n - 1)
        For k As Integer = 0 To edgeCnt - 1
            Dim a As Point3d = pts(k)
            Dim b As Point3d = pts((k + 1) Mod n)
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