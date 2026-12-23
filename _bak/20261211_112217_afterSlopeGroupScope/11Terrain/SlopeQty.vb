Imports System.Collections.Generic
Imports System.Globalization
Imports Clipper2Lib
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfqty  边坡算量（两曲面叠合法）。
''' 算法沿用 SlopeQuantity.vb 的 ComputeQuantitiesSolid（设计曲面 × 地形曲面叠合解析积分），
''' 数据源是图上「⑥ 放坡」画的三维轮廓线：轮廓即逐断面的坡面节点链，相邻轮廓按节点序号配成
''' 四边形铺成设计曲面（与 ⑦ 三维显示的曲面完全同源），再与数模三角网叠合求挖填方量。
'''   ① 轮廓 → SlopeSection 断面链：设计点、坡面节点、坡口都在轮廓上，挖填由轮廓颜色锁定（ForceCutFill）；
'''   ② 连续同类型（挖/填）断面并为一段边坡，段表供表1 按段统计；
'''   ③ 分级与马道按几何判定：水平段即马道、坡度改变即进入下一级（同坡延续算原级），与放坡参数无关；
'''   ④ 出表仍是三张（表1 方量 / 表2 各级法向面积 / 表3 各级马道面积与长度），版式与放坡出表一致。
''' </summary>
Partial Public Class Command_SweepSlope

    <CommandMethod("wfqty")>
    Public Sub DrawTrimRayQuantity()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "边坡算量（两曲面叠合法） wfqty")

        Dim terrain As TerrainModel = TinModelManager.Current
        If terrain Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未绑定数模，请先加载 TIN（tinbld / tinset）。")
            Return
        End If

        Dim data As New Preview3DData()
        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(data)
        If inp.Contours.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有「⑥ 放坡」的轮廓线（图层 " & TRIMRAY3_LAYER & "），请先运行 ⑥ 放坡。")
            Return
        End If
        SortContoursByStation(inp)
        Dim axisPath As PathD = If(inp.Axis.Count >= 2, PathOfVerts(inp.Axis), Nothing)
        inp.Contours = MergeSameStation(inp.Contours, axisPath)

        _model = terrain
        Dim secs As New List(Of SlopeSection)()
        Dim groups As New List(Of SlopeGroup)()
        BuildQtySecs(inp.Contours, terrain, secs, groups)
        If secs.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "有效断面不足 2 个，无法叠合积分。")
            Return
        End If
        _groups = groups

        Dim uncovered As Double = 0.0, nTri As Integer = 0
        Dim qty As Dictionary(Of Integer, GroupQuantity) = ComputeQuantitiesSolid(secs, uncovered, nTri)
        If qty Is Nothing OrElse nTri = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "设计曲面没铺出三角面（数模为空或轮廓不足），未出表。")
            Return
        End If
        RebuildBermLens(secs, qty)

        Dim pos As PromptPointResult = ed.GetPoint(vbLf & "指定算量表左上角位置:")
        If pos.Status <> PromptStatus.OK Then Return

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            DrawTableColumn(tr, db, btr,
                            New List(Of System.Data.DataTable) From {BuildVolumeTable(qty), BuildAreaTable(qty), BuildBermTable(qty)},
                            New List(Of String) From {"表1  边坡工程量统计表（两曲面叠合法）",
                                                      "表2  各级边坡法向面积统计表（不含马道）",
                                                      "表3  各级边坡马道面积与长度统计表"},
                            pos.Value.X, pos.Value.Y, 3.0)
            tr.Commit()
        End Using

        Dim cutV As Double = 0.0, fillV As Double = 0.0
        For Each kv As KeyValuePair(Of Integer, GroupQuantity) In qty
            cutV += kv.Value.CutVolume
            fillV += kv.Value.FillVolume
        Next
        ed.WriteMessage(vbLf & prefix_name & "两曲面叠合算量完成：" & groups.Count & " 段边坡、" & secs.Count &
                        " 个断面、设计三角 " & nTri.ToString(CultureInfo.InvariantCulture) &
                        " 个；挖方 " & Num(cutV) & " m³，填方 " & Num(fillV) & " m³，挖填净量 " & Num(fillV - cutV) &
                        " m³（正为填方、负为挖方）。")
        If uncovered > 0.5 Then
            ed.WriteMessage(vbLf & prefix_name & "提示：设计面约有 " & Num(uncovered) & " m² 落在数模范围外，这部分未参与积分。")
        End If
    End Sub

    ''' <summary>
    ''' 轮廓 → 断面链 + 边坡段表：轮廓节点即断面节点（0 号在设计纵线上、末点即坡口），
    ''' 挖填由轮廓颜色锁定（ForceCutFill，不依赖设计/地面高差）；连续同类型断面并为一段，GroupId 指向该段。
    ''' </summary>
    Private Sub BuildQtySecs(contours As List(Of TrimRay3dLine), terrain As TerrainModel,
                             secs As List(Of SlopeSection), groups As List(Of SlopeGroup))
        Dim grp As SlopeGroup = Nothing
        Dim cutNo As Integer = 0, fillNo As Integer = 0
        For Each c As TrimRay3dLine In contours
            If c.Pts.Count < 1 Then Continue For
            Dim p0 As Point3d = c.Pts(0)
            Dim g0 As Double? = terrain.ElevateAtD(p0.X, p0.Y)
            ' 挖填由几何定：设计点高于地面 = 填方（要填到设计面），低于地面 = 挖方。
            ' 轮廓线的实体颜色是射线种类色（法向/凹点/凸点…），不是挖填色，不能拿来判。
            Dim isFill As Boolean = If(g0.HasValue, p0.Z > g0.Value, c.IsFill)
            If grp Is Nothing OrElse grp.IsFill <> isFill Then
                grp = New SlopeGroup()
                grp.No = groups.Count + 1
                If isFill Then
                    fillNo += 1 : grp.TypeNo = fillNo : grp.Type = "填方" : grp.Name = "T" & fillNo
                Else
                    cutNo += 1 : grp.TypeNo = cutNo : grp.Type = "挖方" : grp.Name = "W" & cutNo
                End If
                grp.StartStation = c.Sta
                grp.StartX = p0.X : grp.StartY = p0.Y
                groups.Add(grp)
            End If
            grp.EndStation = Math.Max(grp.EndStation, c.Sta)
            grp.EndX = c.Pts(c.Pts.Count - 1).X : grp.EndY = c.Pts(c.Pts.Count - 1).Y

            Dim sec As New SlopeSection()
            sec.X = p0.X : sec.Y = p0.Y : sec.DesignZ = p0.Z
            sec.GroundZ = If(g0.HasValue, g0.Value, Double.NaN)
            sec.Station = c.Sta
            sec.Order = secs.Count
            sec.GroupId = grp.No
            sec.ForceCutFill = If(isFill, -1, 1)
            sec.Tail = TailState.Day
            Dim tail As Point3d = c.Pts(c.Pts.Count - 1)
            Dim dx As Double = tail.X - p0.X, dy As Double = tail.Y - p0.Y
            Dim len2d As Double = Math.Sqrt(dx * dx + dy * dy)
            If len2d > 1.0E-9 Then
                sec.DirX = dx / len2d : sec.DirY = dy / len2d
            End If
            FillSecNodes(sec, c, sec.DirX, sec.DirY)
            secs.Add(sec)
        Next
        For Each g As SlopeGroup In groups
            g.Len3D = Math.Max(0.0, g.EndStation - g.StartStation)
        Next
    End Sub

    ''' <summary>把轮廓节点写成 SecNode：首点设计点、末点坡口、中间延伸点（分级由坡度几何判定，不靠性质标签）。</summary>
    Private Sub FillSecNodes(sec As SlopeSection, c As TrimRay3dLine, ux As Double, uy As Double)
        For i As Integer = 0 To c.Pts.Count - 1
            Dim p As Point3d = c.Pts(i)
            Dim kind As String = KD_EXTEND
            If i = 0 Then
                kind = KD_DESIGN
            ElseIf i = c.Pts.Count - 1 Then
                kind = KD_TOE
            End If
            Dim n As New SecNode(p.X, p.Y, p.Z)
            n.Num = i : n.Kind = kind
            sec.Nodes.Add(n)
        Next
    End Sub

    ''' <summary>把逐四边形预览数据（⑦ 三维显示同一份）重建成 TerrainModel，供剖切 / 算量共用。</summary>
    Friend Shared Function TinOfPreview(d As Preview3DData) As TerrainModel
        If d Is Nothing OrElse d.Tris.Count = 0 Then Return Nothing
        Dim tin As New TerrainModel()
        Dim idx As New Dictionary(Of String, Integer)()
        For Each t As Preview3DTri In d.Tris
            tin.AddTriangle(VertIdxOf(tin, idx, t.X0, t.Y0, t.Z0),
                            VertIdxOf(tin, idx, t.X1, t.Y1, t.Z1),
                            VertIdxOf(tin, idx, t.X2, t.Y2, t.Z2))
        Next
        Return tin
    End Function

    ''' <summary>顶点去重（毫米级键），同一顶点只 AddPoint 一次，三角面才能连成网。</summary>
    Private Shared Function VertIdxOf(tin As TerrainModel, idx As Dictionary(Of String, Integer),
                                      x As Double, y As Double, z As Double) As Integer
        Dim key As String = Math.Round(x, 3).ToString(CultureInfo.InvariantCulture) & "|" &
                            Math.Round(y, 3).ToString(CultureInfo.InvariantCulture) & "|" &
                            Math.Round(z, 3).ToString(CultureInfo.InvariantCulture)
        Dim i As Integer
        If idx.TryGetValue(key, i) Then Return i
        i = tin.AddPoint(x, y, z)
        idx(key) = i
        Return i
    End Function

End Class
