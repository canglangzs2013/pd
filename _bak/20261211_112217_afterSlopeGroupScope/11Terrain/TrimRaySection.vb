Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令 wftrimraysec：指定桩号画断面图。
''' 数据源与 三维剖切 / 立面图 / 三维显示 / 算量 同一份——图上 ⑥ 放坡 画的三维线：
'''   ① 点取桩号 → 在设计纵线上定出该桩号的设计点与法向；
'''   ② 过设计点作法向剖线（内侧 SEC_BACK、坡面侧到最大偏距再外探 10m）；
'''   ③ 设计线、地面线都走剖切同一条通道（CutDesignProfile / 数模内插），
'''      所以断面与 三维剖切 是同一把尺子，同一桩号出的图与剖切线压在桩号处完全一致；
'''   ④ 坡面线按（偏距, 高程）摊到二维，挖填由设计点高程与地面高程比较定色。
''' 不再取「最近一条轮廓」：指定桩号是多少就切多少，与轮廓 0.5m 间距无关，没有桩号偏移。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const TRIMSEC_LAYER As String = "HW_放坡_轮廓断面"
    ''' <summary>地形剖面线在设计线内侧延伸的长度(m)。</summary>
    Private Const SEC_BACK As Double = 20.0
    ''' <summary>坡面侧在最大偏距之外再外探的长度(m)。</summary>
    Private Const SEC_PAD As Double = 10.0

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

        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(New Preview3DData())
        If inp.Axis.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有设计纵线（图层 " & PLAN_LAYER_TOP & "），请先运行 ⑥ 放坡。")
            Return
        End If
        If CutLinesOf(inp).Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有可剖切的三维线（轮廓/边坡/马道/坡口/设计纵线），请先运行 ⑥ 放坡。")
            Return
        End If

        ' 1. 桩号：在设计纵线上点一下
        Dim pr As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "在设计纵线上点一下（确定桩号）:")
        If pr.Status <> PromptStatus.OK Then Return
        Dim sta As Double = 0.0, off As Double = 0.0
        NearestOnAxis(inp.Axis, pr.Value.X, pr.Value.Y, sta, off)

        ' 2. 该桩号的设计点与法向，坡面在哪一侧由图上三维线的偏距定
        Dim tx As Double = 1.0, ty As Double = 0.0
        Dim dp As Point3d = AxisPointAt(inp.Axis, sta, tx, ty)
        Dim nx As Double = -ty, ny As Double = tx
        Dim side As Integer = SlopeSideOf(inp, nx, ny)
        Dim maxOff As Double = 0.0
        If side < 0 Then nx = -nx : ny = -ny
        maxOff = MaxOffsetOf(inp, nx, ny)
        If maxOff < Eps Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号附近坡面偏距为零，命令退出。")
            Return
        End If

        ' 3. 剖线：内侧 SEC_BACK，坡面侧到最大偏距外 SEC_PAD
        Dim oLo As Double = -SEC_BACK, oHi As Double = maxOff + SEC_PAD
        Dim cutPts As New List(Of Point3d)()
        cutPts.Add(New Point3d(dp.X + nx * oLo, dp.Y + ny * oLo, 0.0))
        cutPts.Add(New Point3d(dp.X + nx * oHi, dp.Y + ny * oHi, 0.0))

        ' 4. 设计线（与三维剖切同一函数）与地面线
        Dim design As List(Of SectionPlotter.ProfilePoint) = CutDesignProfile(cutPts, inp)
        Dim zd0 As Double = DesignElevAt(design, SEC_BACK)
        If Double.IsNaN(zd0) Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号的设计纵线没有节点设计高程（" & Command_HwSlope.XDATA_APP &
                            "），请先运行设计纵线高程命令。")
            Return
        End If
        Dim g0 As Double? = model.ElevateAtD(dp.X, dp.Y)
        If Not g0.HasValue Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号在设计线处无地形高程（超出数模范围），命令退出。")
            Return
        End If
        Dim isFill As Boolean = zd0 > g0.Value

        ' 5. 断面图比例与放置点
        Dim rp As PromptDoubleResult = ed.GetDouble(New PromptDoubleOptions(
            vbLf & prefix_name & "断面图比例 1:<值>") With {.DefaultValue = 100.0, .UseDefaultValue = True})
        Dim ratio As Double = If(rp.Status = PromptStatus.OK AndAlso rp.Value > 1.0, rp.Value, 100.0)
        Dim bp As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "指定断面图放置点（图左下角）:")
        If bp.Status <> PromptStatus.OK Then Return

        ' 6. 摊到二维（偏距 + SEC_BACK 为横轴，自最低高程起算）
        Dim face As New List(Of Point3d)()
        Dim zRef As Double = Double.MaxValue
        For Each q As SectionPlotter.ProfilePoint In design
            Dim o As Double = CDbl(q.Station) - SEC_BACK
            face.Add(New Point3d(o, CDbl(q.Elev), 0.0))
            If CDbl(q.Elev) < zRef Then zRef = CDbl(q.Elev)
        Next
        Dim ground As New List(Of Point3d)()
        Dim oo As Double = oLo
        Do While oo <= oHi + Eps
            Dim g As Double? = model.ElevateAtD(dp.X + nx * oo, dp.Y + ny * oo, True)
            If g.HasValue Then
                ground.Add(New Point3d(oo, g.Value, 0.0))
                If g.Value < zRef Then zRef = g.Value
            End If
            oo += RayStep
        Loop
        If ground.Count < 2 OrElse zRef = Double.MaxValue Then
            ed.WriteMessage(vbLf & prefix_name & "地形剖面上没有有效高程，命令退出。")
            Return
        End If

        ' 7. 落图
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
            tb.TextString = "桩号 " & StationHelper.FormatStation(CDec(sta)) & "  断面  " &
                            If(isFill, "填方", "挖方") & "  1:" & ratio.ToString("0", CultureInfo.InvariantCulture)
            tb.Height = 3.0 : tb.Position = New Point3d(bx, by - 8.0, 0.0)
            tb.LayerId = layerId
            btr.AppendEntity(tb) : tr.AddNewlyCreatedDBObject(tb, True)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "断面图完成：桩号 " & StationHelper.FormatStation(CDec(sta)) &
                        If(isFill, "，填方", "，挖方") & "，坡面节点 " & face.Count & " 个，比例 1:" &
                        ratio.ToString("0", CultureInfo.InvariantCulture) & "，图层 " & TRIMSEC_LAYER & "。")
    End Sub

    ''' <summary>点投影到设计纵线：返回累计桩号与左法向偏距（左正右负）。</summary>
    Private Shared Sub NearestOnAxis(verts As List(Of Point3d), x As Double, y As Double,
                                     ByRef sta As Double, ByRef off As Double)
        sta = 0.0 : off = 0.0
        Dim best As Double = Double.MaxValue, acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len <= Eps Then Continue For
            Dim t As Double = Math.Max(0.0, Math.Min(1.0, ((x - a.X) * dx + (y - a.Y) * dy) / (len * len)))
            Dim px As Double = a.X + dx * t, py As Double = a.Y + dy * t
            Dim dist As Double = (x - px) ^ 2 + (y - py) ^ 2
            If dist < best Then
                best = dist
                sta = acc + len * t
                off = (-dy / len) * (x - px) + (dx / len) * (y - py)
            End If
            acc += len
        Next
    End Sub

    ''' <summary>设计纵线上桩号 sta 处的点与切向单位向量（段内线性内插）。</summary>
    Private Shared Function AxisPointAt(verts As List(Of Point3d), sta As Double,
                                        ByRef tx As Double, ByRef ty As Double) As Point3d
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len <= Eps Then Continue For
            If sta <= acc + len OrElse i = verts.Count - 2 Then
                Dim t As Double = Math.Max(0.0, Math.Min(1.0, (sta - acc) / len))
                tx = dx / len : ty = dy / len
                Return New Point3d(a.X + dx * t, a.Y + dy * t, a.Z + (b.Z - a.Z) * t)
            End If
            acc += len
        Next
        Return verts(verts.Count - 1)
    End Function

    ''' <summary>坡面在法向 n 的哪一侧：图上三维线节点落在 n 正侧多就算正侧（+1/-1）。</summary>
    Private Shared Function SlopeSideOf(inp As TrimRay3dInput, nx As Double, ny As Double) As Integer
        Dim pos As Double = 0.0, neg As Double = 0.0
        For Each ln As List(Of Point3d) In CutLinesOf(inp)
            For Each p As Point3d In ln
                Dim o As Double = p.X * nx + p.Y * ny
                If o > pos Then pos = o
                If o < neg Then neg = o
            Next
        Next
        Return If(pos + neg >= 0.0, 1, -1)
    End Function

    ''' <summary>图上三维线在法向 n 一侧的最大偏距（相对坡面起点最近的一条设计纵线点，按绝对坐标差近似为跨度）。</summary>
    Private Shared Function MaxOffsetOf(inp As TrimRay3dInput, nx As Double, ny As Double) As Double
        Dim proj As New List(Of Double)()
        For Each ln As List(Of Point3d) In CutLinesOf(inp)
            For Each p As Point3d In ln
                proj.Add(p.X * nx + p.Y * ny)
            Next
        Next
        If proj.Count = 0 Then Return 0.0
        proj.Sort()
        Return Math.Max(0.0, proj(proj.Count - 1) - proj(0))
    End Function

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

End Class
