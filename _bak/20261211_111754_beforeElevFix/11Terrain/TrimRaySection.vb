Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令 wftrimraysec：指定桩号画断面图。
''' 数据源与 立面图 / 三维显示 / 算量 同一份——图上 ⑥ 放坡 画出的三维轮廓线：
'''   ① 点取桩号 → 取距该桩号最近的一条轮廓（轮廓本身就是该断面的坡面节点链，含各级坡面与马道）；
'''   ② 地面线 = 沿该轮廓方向逐点查数模（自设计线内侧 SEC_BACK 起，步长 RayStep）；
'''   ③ 坡面线按轮廓原样摊平（偏距, 高程），挖填由轮廓起点设计高程与地面高程比较定色；
'''   ④ 二者同比例、同基准高程摊到二维，画在「HW_放坡_轮廓断面」图层。
''' 不再用放坡参数重算轮廓：图上实际放出来的轮廓（含截断、补插）就是断面，
''' 所以指定桩号一定有图，且与放坡结果一致。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const TRIMSEC_LAYER As String = "HW_放坡_轮廓断面"
    ''' <summary>地形剖面线在设计线内侧延伸的长度(m)。</summary>
    Private Const SEC_BACK As Double = 20.0

    <CommandMethod("wftrimraysec")>
    Public Sub DrawTrimRaySection()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "指定桩号画断面图 wftrimraysec")

        Dim model As TerrainModel = TinModelManager.Current
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未绑定数模，请先加载 TIN（tinbld / tinset）。")
            Return
        End If

        Dim data As New Preview3DData()
        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(data)
        If inp.Axis.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有设计纵线（图层 " & PLAN_LAYER_TOP & "），请先运行 ⑥ 放坡。")
            Return
        End If
        If inp.Contours.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有「⑥ 放坡」的轮廓线（图层 " & TRIMRAY3_LAYER & "），请先运行 ⑥ 放坡。")
            Return
        End If
        SortContoursByStation(inp)

        ' 1. 桩号：在设计纵线上点一下
        Dim pr As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "在设计纵线上点一下（确定桩号）:")
        If pr.Status <> PromptStatus.OK Then Return
        Dim sta As Double = StationOfPoint(inp.Axis, pr.Value.X, pr.Value.Y)

        ' 2. 最近轮廓：轮廓即该断面的坡面节点链
        Dim best As TrimRay3dLine = Nothing
        Dim bestD As Double = Double.MaxValue
        For Each c As TrimRay3dLine In inp.Contours
            If c.Pts.Count < 2 Then Continue For
            Dim d As Double = Math.Abs(c.Sta - sta)
            If d < bestD Then bestD = d : best = c
        Next
        If best Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号附近没有可用的轮廓线，命令退出。")
            Return
        End If
        Dim p0 As Point3d = best.Pts(0)
        Dim tail As Point3d = best.Pts(best.Pts.Count - 1)
        Dim dx As Double = tail.X - p0.X, dy As Double = tail.Y - p0.Y
        Dim len2d As Double = Math.Sqrt(dx * dx + dy * dy)
        If len2d < Eps Then
            ed.WriteMessage(vbLf & prefix_name & "该轮廓水平投影为零，命令退出。")
            Return
        End If
        Dim ux As Double = dx / len2d, uy As Double = dy / len2d

        ' 3. 挖填：设计点（轮廓起点，落在纵线上）高于地面 = 填方，低于地面 = 挖方
        Dim g0 As Double? = model.ElevateAtD(p0.X, p0.Y)
        If Not g0.HasValue Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号在设计线处无地形高程（超出数模范围），命令退出。")
            Return
        End If
        Dim isFill As Boolean = p0.Z > g0.Value

        ' 4. 断面图比例与放置点
        Dim rp As PromptDoubleResult = ed.GetDouble(New PromptDoubleOptions(
            vbLf & prefix_name & "断面图比例 1:<值>") With {.DefaultValue = 100.0, .UseDefaultValue = True})
        Dim ratio As Double = If(rp.Status = PromptStatus.OK AndAlso rp.Value > 1.0, rp.Value, 100.0)
        Dim bp As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "指定断面图放置点（图左下角）:")
        If bp.Status <> PromptStatus.OK Then Return

        ' 5. 坡面线（轮廓摊平）与地面线（沿同一方向查数模）
        Dim face As New List(Of Point3d)()
        Dim maxO As Double = 0.0
        For Each q As Point3d In best.Pts
            Dim o As Double = (q.X - p0.X) * ux + (q.Y - p0.Y) * uy
            If o > maxO Then maxO = o
            face.Add(New Point3d(o, q.Z, 0.0))
        Next

        Dim ground As New List(Of Point3d)()
        Dim zRef As Double = Double.MaxValue
        Dim oo As Double = -SEC_BACK
        Do While oo <= maxO + 10.0
            Dim g As Double? = model.ElevateAtD(p0.X + ux * oo, p0.Y + uy * oo, True)
            If g.HasValue Then
                ground.Add(New Point3d(oo, g.Value, 0.0))
                If g.Value < zRef Then zRef = g.Value
            End If
            oo += RayStep
        Loop
        For Each q As Point3d In face
            If q.Y < zRef Then zRef = q.Y
        Next
        If ground.Count < 2 OrElse zRef = Double.MaxValue Then
            ed.WriteMessage(vbLf & prefix_name & "地形剖面上没有有效高程，命令退出。")
            Return
        End If

        ' 6. 摊平到二维并落图
        Dim k As Double = 1.0 / ratio
        Dim bx As Double = bp.Value.X, by As Double = bp.Value.Y
        Dim segCnt As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(
                CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)(BlockTableRecord.ModelSpace),
                OpenMode.ForWrite), BlockTableRecord)
            Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, TRIMSEC_LAYER)
            DrawSectionLine(btr, tr, layerId, ground, bx, by, zRef, k, 8, segCnt)              ' 地面线（灰）
            DrawSectionLine(btr, tr, layerId, face, bx, by, zRef, k,
                            CShort(If(isFill, FILL_ACI, CUT_ACI)), segCnt)                     ' 坡面线（挖洋红 / 填青）
            Dim tb As New DBText()
            tb.TextString = "桩号 " & StationHelper.FormatStation(CDec(best.Sta)) & "  断面  " &
                            If(isFill, "填方", "挖方") & "  1:" & ratio.ToString("0", CultureInfo.InvariantCulture)
            tb.Height = 3.0 : tb.Position = New Point3d(bx, by - 8.0, 0.0)
            tb.LayerId = layerId
            btr.AppendEntity(tb) : tr.AddNewlyCreatedDBObject(tb, True)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "断面图完成：指定桩号 " & StationHelper.FormatStation(CDec(sta)) &
                        "，取最近轮廓桩号 " & StationHelper.FormatStation(CDec(best.Sta)) & "（差 " &
                        bestD.ToString("0.0", CultureInfo.InvariantCulture) & " m），" &
                        If(isFill, "填方", "挖方") & "，坡面节点 " & face.Count & " 个，比例 1:" &
                        ratio.ToString("0", CultureInfo.InvariantCulture) & "，图层 " & TRIMSEC_LAYER & "。")
    End Sub

    ''' <summary>把（偏距, 高程）点列摊成二维并画多段线；少于 2 点跳过。</summary>
    Private Shared Sub DrawSectionLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                       pts As List(Of Point3d), bx As Double, by As Double,
                                       zRef As Double, k As Double, aci As Short, ByRef segCnt As Integer)
        If pts Is Nothing OrElse pts.Count < 2 Then Return
        Dim pl2 As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl2.AddVertexAt(i, New Point2d(bx + (pts(i).X + SEC_BACK) * k, by + (pts(i).Y - zRef) * k), 0, 0, 0)
        Next
        pl2.LayerId = layerId
        pl2.ColorIndex = aci
        btr.AppendEntity(pl2)
        tr.AddNewlyCreatedDBObject(pl2, True)
        segCnt += pts.Count - 1
    End Sub

    ''' <summary>点投影到设计纵线的最近点，返回其桩号（平面弧长）。</summary>
    Private Shared Function StationOfPoint(verts As List(Of Point3d), x As Double, y As Double) As Double
        Dim best As Double = 0.0, bestD As Double = Double.MaxValue, acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
            Dim l2 As Double = dx * dx + dy * dy
            If l2 <= Eps * Eps Then Continue For
            Dim t As Double = Math.Max(0.0, Math.Min(1.0, ((x - a.X) * dx + (y - a.Y) * dy) / l2))
            Dim d As Double = (x - (a.X + dx * t)) ^ 2 + (y - (a.Y + dy * t)) ^ 2
            If d < bestD Then
                bestD = d
                best = acc + Math.Sqrt(l2) * t
            End If
            acc += Math.Sqrt(l2)
        Next
        Return best
    End Function

End Class
