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
'''   ④ 出表四张（表1 挖填方量 / 表1b 3D 面法校核 / 表2 坡面面积 / 表3 马道），版式与放坡出表一致。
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
        ' 表2/表3 的面积与等级以落图 3D 面（XData）为准：面等级按放坡参数 Z 定，不会再出现断面链分级的虚高级
        Dim qty3d As Dictionary(Of Integer, GroupQuantity) = Nothing
        Dim nFace As Integer = 0, nFaceTri As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            FillAreasFromFaces(db, tr, qty)
            ' 校核：同一批 3D 面按面自身几何再算一遍方量（表1b），与叠合法并排，差值即漏面/叠面/串级
            qty3d = ComputeQuantitiesFromFaces(db, tr, nFace, nFaceTri)
            Dim faceStat As String = FaceStatLine(db, tr)
            If faceStat <> "" Then ed.WriteMessage(vbLf & prefix_name & faceStat)
            tr.Commit()
        End Using
        RebuildBermLens(secs, qty)

        Dim pos As PromptPointResult = ed.GetPoint(vbLf & "指定算量表左上角位置:")
        If pos.Status <> PromptStatus.OK Then Return

        Dim dts As New List(Of System.Data.DataTable) From {BuildVolumeTable(qty), Nothing, BuildAreaTable(qty), BuildBermTable(qty)}
        If qty3d IsNot Nothing Then dts(1) = BuildVolumeTable(qty3d)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            DrawTableColumn(tr, db, btr, dts, QuantityTitles(), pos.Value.X, pos.Value.Y, 3.0)
            tr.Commit()
        End Using

        Dim cutV As Double = 0.0, fillV As Double = 0.0
        VolumeSum(qty, cutV, fillV)
        ed.WriteMessage(vbLf & prefix_name & "两曲面叠合算量完成：" & groups.Count & " 段边坡、" & secs.Count &
                        " 个断面、设计三角 " & nTri.ToString(CultureInfo.InvariantCulture) &
                        " 个；挖方 " & Num(cutV) & " m³，填方 " & Num(fillV) & " m³，挖填净量 " & Num(fillV - cutV) &
                        " m³（正为填方、负为挖方）。")
        If qty3d IsNot Nothing Then
            Dim cutF As Double = 0.0, fillF As Double = 0.0
            VolumeSum(qty3d, cutF, fillF)
            ed.WriteMessage(vbLf & prefix_name & "3D 面法校核（" & nFace & " 片面、" & nFaceTri & " 片三角）：挖方 " &
                            Num(cutF) & " m³，填方 " & Num(fillF) & " m³；与叠合法相差 挖 " & Num(cutF - cutV) &
                            " m³、填 " & Num(fillF - fillV) & " m³（两法均含马道）。")
        End If
        If uncovered > 0.5 Then
            ed.WriteMessage(vbLf & prefix_name & "提示：设计面约有 " & Num(uncovered) & " m² 落在数模范围外，这部分未参与积分。")
            If _uncoveredLog.Count > 0 Then
                ed.WriteMessage(vbLf & prefix_name & "    最大一块 " & Num(_uncoveredMost) & " m²，" & _uncoveredLog.Count &
                                " 处位置（设计三角质心）：" & String.Join("；", _uncoveredLog.ToArray()))
            End If
        End If
    End Sub

    ''' <summary>
    ''' 轮廓 → 断面链 + 边坡段表：轮廓节点即断面节点（0 号在设计纵线上、末点即坡口），
    ''' 连续同类型断面并为一段，GroupId 指向该段，段号同时回写到轮廓（三维显示按段切换用）。
    ''' 断面数、分段、节点与 wfqty 算量、⑦ 三维显示完全共用，三者是同一批断面链。
    ''' terrain 允许传 Nothing（三维显示未绑定数模时）：挖填退回轮廓自带标记，地面高程留 NaN。
    ''' </summary>
    Private Sub BuildQtySecs(contours As List(Of TrimRay3dLine), terrain As TerrainModel,
                             secs As List(Of SlopeSection), groups As List(Of SlopeGroup))
        Dim grp As SlopeGroup = Nothing
        Dim cutNo As Integer = 0, fillNo As Integer = 0
        For Each c As TrimRay3dLine In contours
            If c.Pts.Count < 1 Then Continue For
            Dim p0 As Point3d = c.Pts(0)
            Dim g0 As Double? = If(terrain Is Nothing, Nothing, terrain.ElevateAtD(p0.X, p0.Y))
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
            c.GroupNo = grp.No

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

    ''' <summary>把轮廓节点写成 SecNode：首点设计点、末点坡口、中间为坡面点（来源=延伸，等级由坡度几何判定）。</summary>
    Private Sub FillSecNodes(sec As SlopeSection, c As TrimRay3dLine, ux As Double, uy As Double)
        For i As Integer = 0 To c.Pts.Count - 1
            Dim p As Point3d = c.Pts(i)
            Dim kind As String = KD_SLOPE
            Dim src As String = SRC_EXT
            If i = 0 Then
                kind = KD_DESIGN : src = SRC_CALC
            ElseIf i = c.Pts.Count - 1 Then
                kind = KD_TOE : src = SRC_CALC
            End If
            Dim n As New SecNode(p.X, p.Y, p.Z)
            n.Num = i : n.Kind = kind : n.Src = src
            sec.Nodes.Add(n)
        Next
    End Sub

End Class
