Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令 wftrimraysec：指定桩号画断面图（前提：放坡已完成）。
''' 本命令不再重算放坡、不改动放坡结果，只读设计纵线上保存的放坡参数与地形数模，
''' 在指定桩号处按同一套轮廓口径生成该断面的坡面线，按地面删掉地上/地下部分，
''' 再与地形剖面线一起摊平到二维，画成横断面图。挖方/填方由设计高程与地面高程比较确定，
''' 左右两侧各算一次、取坡面保留段更长的一侧（即实际放坡方向）。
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
        ed.WriteMessage(vbLf & app_name & "指定桩号画断面图 wftrimraysec（需先完成放坡）")

        ' 1. 设计纵线与节点高程
        Dim lineId As ObjectId
        If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return
        Dim pl As Polyline = ReadPolyline(db, lineId)
        If pl Is Nothing OrElse pl.NumberOfVertices < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "纵线无效，命令退出。")
            Return
        End If
        Dim verts As New List(Of Point3d)()
        For i As Integer = 0 To pl.NumberOfVertices - 1
            verts.Add(pl.GetPoint3dAt(i))
        Next
        Dim nodeZ(verts.Count - 1) As Double
        Dim zErr As String = ""
        If Not Command_HwSlope.TryReadNodeZ(db, lineId, verts.Count, nodeZ, zErr) Then
            ed.WriteMessage(vbLf & prefix_name & zErr & "命令退出。")
            Return
        End If

        ' 2. 放坡参数：纵线 XData（放坡时写回）→ 上次确认的内存参数 → 内置默认；不弹参数窗
        Dim par As SlopeParams = Nothing
        Dim perr As String = ""
        If Command_HwSlope.TryReadParams(db, lineId, par, perr) Then
            ed.WriteMessage(vbLf & prefix_name & "放坡参数取自设计纵线。")
        ElseIf SlopeParams.MemoryParams IsNot Nothing Then
            par = SlopeParams.MemoryParams.Clone()
            ed.WriteMessage(vbLf & prefix_name & "设计纵线上没有放坡参数，沿用上次确认的参数。")
        Else
            par = SlopeParams.Defaults()
            ed.WriteMessage(vbLf & prefix_name & "设计纵线上没有放坡参数，暂用内置默认参数。")
        End If
        _par = par

        ' 3. 地形数模
        Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，命令退出。")
            Return
        End If
        _model = model

        ' 4. 点取桩号 + 断面图比例 + 放置点
        Dim pr As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "在设计纵线上点一下（确定桩号）:")
        If pr.Status <> PromptStatus.OK Then Return
        Dim sta As Double = StationOfPoint(verts, pr.Value.X, pr.Value.Y)
        Dim rp As PromptDoubleResult = ed.GetDouble(New PromptDoubleOptions(
            vbLf & prefix_name & "断面图比例 1:<值>") With {.DefaultValue = 100.0, .UseDefaultValue = True})
        Dim ratio As Double = If(rp.Status = PromptStatus.OK AndAlso rp.Value > 1.0, rp.Value, 100.0)
        Dim bp As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "指定断面图放置点（图左下角）:")
        If bp.Status <> PromptStatus.OK Then Return

        ' 5. 该断面：挖填由设计高程与地面高程比较确定，左右两侧各算一次、取保留段更长的一侧
        Dim x0 As Double, y0 As Double
        PointAtStation(verts, sta, x0, y0)
        Dim zDes As Double = DesignZAtStation(verts, nodeZ, sta)
        Dim gz As Double = GroundZAt(x0, y0)
        If Double.IsNaN(gz) Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号在设计线处无地形高程（超出数模范围），命令退出。")
            Return
        End If
        Dim isCut As Boolean = zDes >= gz
        If (isCut AndAlso Not par.DoCut) OrElse (Not isCut AndAlso Not par.DoFill) Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号为" & If(isCut, "挖方", "填方") & "，放坡参数未启用该侧，命令退出。")
            Return
        End If
        Dim tx As Double, ty As Double
        LineDirAtStation(verts, sta, tx, ty)
        Dim pts As List(Of Point3d) = Nothing, pieces As List(Of List(Of Point3d)) = Nothing
        Dim bestLen As Double = -1.0
        For Each sideLeft As Boolean In New Boolean() {False, True}
            Dim nx As Double = If(sideLeft, -ty, ty), ny As Double = If(sideLeft, tx, -tx)
            Dim prof As List(Of Point3d) = BuildProfileAt(x0, y0, zDes, nx, ny, isCut, 1.0)
            Dim segs As List(Of List(Of Point3d)) = SplitByGround(prof, isCut)
            Dim len As Double = 0.0
            For Each seg As List(Of Point3d) In segs
                For i As Integer = 1 To seg.Count - 1 : len += PlanDist(seg(i - 1), seg(i)) : Next
            Next
            If len > bestLen Then bestLen = len : pts = prof : pieces = segs : _sideLeft = sideLeft
        Next
        If pieces Is Nothing OrElse pieces.Count = 0 OrElse bestLen <= Eps Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号坡面未穿出地面（放坡轮廓与地面无交），命令退出。")
            Return
        End If

        ' 6. 地形剖面线（沿已定放坡方向，自设计线内侧 SEC_BACK 起算）
        Dim nxS As Double = If(_sideLeft, -ty, ty), nyS As Double = If(_sideLeft, tx, -tx)
        Dim oMax As Double = Math.Sqrt((pts(pts.Count - 1).X - x0) ^ 2 + (pts(pts.Count - 1).Y - y0) ^ 2)
        Dim ground As New List(Of Point3d)()
        Dim zRef As Double = Double.MaxValue
        Dim o As Double = -SEC_BACK
        Do While o <= oMax + 10.0
            Dim gv As Double = GroundZAt(x0 + nxS * o, y0 + nyS * o)
            If Not Double.IsNaN(gv) Then
                ground.Add(New Point3d(o, gv, 0.0))
                zRef = Math.Min(zRef, gv)
            End If
            o += RayStep
        Loop
        For Each piece As List(Of Point3d) In pieces
            For Each q As Point3d In piece : zRef = Math.Min(zRef, q.Z) : Next
        Next
        If ground.Count = 0 OrElse zRef = Double.MaxValue Then
            ed.WriteMessage(vbLf & prefix_name & "地形剖面上没有有效高程，命令退出。")
            Return
        End If

        ' 7. 摊平到二维并落图
        Dim k As Double = 1.0 / ratio
        Dim bx As Double = bp.Value.X + SEC_BACK * k, by As Double = bp.Value.Y
        Dim segCnt As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(
                CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)(BlockTableRecord.ModelSpace),
                OpenMode.ForWrite), BlockTableRecord)
            Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, TRIMSEC_LAYER)
            ' 地形剖面线（灰）
            DrawSectionLine(btr, tr, layerId, ground, bx, by, zRef, k, 8, segCnt)
            ' 保留的坡面轮廓（挖洋红、填青）
            For Each piece As List(Of Point3d) In pieces
                Dim flat As New List(Of Point3d)()
                For Each q As Point3d In piece
                    Dim oo As Double = Math.Sqrt((q.X - x0) ^ 2 + (q.Y - y0) ^ 2) * Math.Sign((q.X - x0) * nxS + (q.Y - y0) * nyS)
                    flat.Add(New Point3d(oo, q.Z, 0.0))
                Next
                DrawSectionLine(btr, tr, layerId, flat, bx, by, zRef, k, If(isCut, CUT_ACI, FILL_ACI), segCnt)
            Next
            ' 桩号与比例文字
            Dim tb As New DBText()
            tb.TextString = "桩号 " & StationHelper.FormatStation(CDec(sta)) & "  断面  " & If(isCut, "挖方", "填方") &
                            "  1:" & ratio.ToString("0")
            tb.Height = 3.0 : tb.Position = New Point3d(bx, by - 8.0, 0.0)
            tb.LayerId = layerId
            btr.AppendEntity(tb) : tr.AddNewlyCreatedDBObject(tb, True)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "断面图完成：桩号 " & StationHelper.FormatStation(CDec(sta)) &
                        "，" & If(isCut, "挖方", "填方") & "，坡面保留 " & pieces.Count & " 段，比例 1:" &
                        ratio.ToString("0") & "，图层 " & TRIMSEC_LAYER & "。")
    End Sub

    ''' <summary>把（偏距, 高程）点列摊成二维并画多段线；少于 2 点跳过。</summary>
    Private Shared Sub DrawSectionLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                       pts As List(Of Point3d), bx As Double, by As Double,
                                       zRef As Double, k As Double, aci As Short, ByRef segCnt As Integer)
        If pts Is Nothing OrElse pts.Count < 2 Then Return
        Dim pl2 As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            Dim px As Double = bx + (pts(i).X + SEC_BACK) * k
            Dim py As Double = by + (pts(i).Y - zRef) * k
            pl2.AddVertexAt(i, New Point2d(px, py), 0, 0, 0)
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
            Dim px As Double = a.X + dx * t, py As Double = a.Y + dy * t
            Dim d As Double = (x - px) ^ 2 + (y - py) ^ 2
            If d < bestD Then
                bestD = d
                best = acc + Math.Sqrt(l2) * t
            End If
            acc += Math.Sqrt(l2)
        Next
        Return best
    End Function

End Class
