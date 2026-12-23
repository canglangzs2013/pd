Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：splitdx  地形图截断设计纵线。
''' 流程：
''' 1) 选择一条已录设计高程（HW_slope XData）的设计纵线多段线；
''' 2) 依托当前数模，沿纵线逐采样步长比较「设计高程 - 地形高程」，求填挖交界零点（与 wfpsw
'''    FindZeroPoints 同一插值口径）；
''' 3) 在零点处把纵线断开：前段末节点与后段首节点（重合零点）的设计高程用该处地形高程代替；
''' 4) 各段重新写入高程 XData（编号从 0 起、与本段节点顺序一致），可直接被 wfpsw 选取放坡；
''' 5) 配色沿用放坡既有口径：挖方洋红 ACI6、填方青 ACI4（实体色、不随层），归入设计纵线图层。
''' 无填挖交界（全程挖方或全程填方）时不改动原图，仅提示。
''' </summary>
Public Class Command_SplitDesignLine

    ''' <summary>沿纵线采样步长（m），与 wfpsw SAMPLE_STEP 一致。</summary>
    Private Const SAMPLE_STEP As Double = 0.5
    Private Const Eps As Double = 1.0E-9

    ''' <summary>挖方实体色：洋红 ACI6（与 wfpsw 放坡配色一致）。</summary>
    Private Const CUT_ACI As Short = 6
    ''' <summary>填方实体色：青 ACI4（与 wfpsw 放坡配色一致）。</summary>
    Private Const FILL_ACI As Short = 4

    <CommandMethod("splitdx")>
    Public Sub SplitDesignLine()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "截断设计纵线 splitdx")

        Try
            ' 1. 选择设计纵线多段线并读顶点（提示输入在事务外进行）
            Dim lineId As ObjectId
            If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return

            Dim verts As New List(Of Point3d)()
            Using ro As Transaction = db.TransactionManager.StartTransaction()
                Dim pl As Polyline = Nothing
                If lineId.IsValid AndAlso Not lineId.IsErased Then
                    pl = TryCast(ro.GetObject(lineId, OpenMode.ForRead), Polyline)
                End If
                If pl IsNot Nothing Then
                    For i As Integer = 0 To pl.NumberOfVertices - 1
                        verts.Add(pl.GetPoint3dAt(i))
                    Next
                End If
                ro.Commit()
            End Using
            If verts.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
                Return
            End If

            ' 2. 读取已录入的节点设计高程（数量/编号须与当前节点一致）
            Dim nodeZ As Double() = Nothing
            Dim oldErr As String = ""
            If Not Command_HwSlope.TryReadNodeZ(db, lineId, verts.Count, nodeZ, oldErr) Then
                ed.WriteMessage(vbLf & prefix_name & "未读到有效设计高程：" & oldErr)
                ed.WriteMessage(vbLf & prefix_name & "请先运行 HW_slope 录入设计高程，再执行截断。")
                Return
            End If

            ' 3. 解析当前数模（缺省时弹窗选择；无可用数模则退出）
            Dim model As TerrainModel = TinModelManager.Resolve(db, ed, True)
            If model Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "当前未指定可用数模，无法判定填挖交界，命令退出。")
                Return
            End If
            TinModelManager.ReportBound(ed)

            ' 4. 累计桩号并求填挖交界零点
            Dim stations As Double() = BuildStations(verts)
            Dim zeros As List(Of ZeroPt) = FindZeroPoints(verts, nodeZ, stations, model)
            If zeros.Count = 0 Then
                Dim f As Double = EvalF(model, verts(0).X, verts(0).Y, nodeZ(0))
                Dim nature As String = If(f >= 0.0, "填方", "挖方")
                ed.WriteMessage(vbLf & prefix_name & "纵线全程为" & nature & "段，无填挖交界点，未作改动。")
                Return
            End If

            ' 5. 构造断开边界：起点 → 各零点（按桩号）→ 终点
            Dim bounds As List(Of Boundary) = BuildBoundaries(verts, nodeZ, stations, zeros, model)

            ' 6. 逐段生成新纵线并删除原线（同一事务）
            Dim nCut As Integer = 0, nFill As Integer = 0, nZeroGround As Integer = 0
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord =
                    CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                XDataHelper.EnsureRegApp(db, tr, Command_HwSlope.XDATA_APP)
                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr,
                    Command_HwSlope.LAYER_DESIGN, Command_HwSlope.DESIGN_ACI, Command_HwSlope.DESIGN_LW)

                For k As Integer = 0 To bounds.Count - 2
                    Dim a As Boundary = bounds(k)
                    Dim b As Boundary = bounds(k + 1)
                    Dim segNodes As List(Of SegNode) = CollectSegmentNodes(verts, nodeZ, stations, a, b)
                    Dim isFill As Boolean = SegmentIsFill(model, stations, verts, nodeZ, a.Station, b.Station)
                    Dim aci As Short = If(isFill, FILL_ACI, CUT_ACI)
                    If isFill Then nFill += 1 Else nCut += 1

                    Dim segZ(segNodes.Count - 1) As Double
                    For i As Integer = 0 To segNodes.Count - 1
                        segZ(i) = segNodes(i).Z
                        If segNodes(i).IsZero AndAlso segNodes(i).GroundHit Then nZeroGround += 1
                    Next

                    Dim pl As New Polyline()
                    For i As Integer = 0 To segNodes.Count - 1
                        pl.AddVertexAt(i, New Point2d(segNodes(i).X, segNodes(i).Y), 0.0, 0.0, 0.0)
                    Next
                    pl.ConstantWidth = Command_HwSlope.DESIGN_WIDTH
                    pl.LayerId = layerId
                    ' 实体色（不随层）：挖方洋红、填方青
                    pl.Color = Color.FromColorIndex(ColorMethod.ByAci, aci)
                    pl.LineWeight = LineWeight.ByLayer
                    Command_HwSlope.WriteElevXData(pl, segZ)

                    btr.AppendEntity(pl)
                    tr.AddNewlyCreatedDBObject(pl, True)
                    DrawOrderHelper.BringToTop(tr, btr, pl.ObjectId)
                Next

                ' 删除原纵线（新段已在原处接续）
                Dim oldEnt As Entity = CType(tr.GetObject(lineId, OpenMode.ForWrite), Entity)
                oldEnt.Erase()
                tr.Commit()
            End Using

            ed.WriteMessage(vbLf & "✅ " & prefix_name & "已在 " & zeros.Count & " 处填挖交界断开纵线，" &
                            "共生成 " & (nCut + nFill) & " 段（挖方 " & nCut & " 段、填方 " & nFill & " 段）。")
            ed.WriteMessage(vbLf & prefix_name & "交界 " & nZeroGround & " 个端点高程已替换为地形高程，各段 XData 已刷新，可直接运行 wfpsw 放坡。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "截断设计纵线出错：" & ex.Message)
        End Try
    End Sub

    ' ===== 几何与判定 =====

    ''' <summary>累计桩号：stations(0)=0，其后为逐段水平长度累加。</summary>
    Private Shared Function BuildStations(verts As List(Of Point3d)) As Double()
        Dim st(verts.Count - 1) As Double
        st(0) = 0.0
        For i As Integer = 1 To verts.Count - 1
            Dim dx As Double = verts(i).X - verts(i - 1).X
            Dim dy As Double = verts(i).Y - verts(i - 1).Y
            st(i) = st(i - 1) + Math.Sqrt(dx * dx + dy * dy)
        Next
        Return st
    End Function

    ''' <summary>
    ''' 沿纵线逐段按 SAMPLE_STEP 采样，比较 f = 设计高程 - 地形高程；变号（或恰为零）处线性插值求零点。
    ''' 口径与 wfpsw FindZeroPoints 一致：段内子区间与段末顶点都参与判定，避免漏检交界。
    ''' </summary>
    Private Function FindZeroPoints(verts As List(Of Point3d), nodeZ As Double(),
                                     stations As Double(), model As TerrainModel) As List(Of ZeroPt)
        Dim out As New List(Of ZeroPt)()
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim segLen As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If segLen <= Eps Then Continue For
            Dim addAt As New List(Of Double)()

            Dim prevS As Double = 0.0
            Dim ga As Double? = model.ElevateAtD(a.X, a.Y)
            Dim prevF As Double = If(ga.HasValue, nodeZ(i) - ga.Value, Double.NaN)

            Dim s As Double = SAMPLE_STEP
            Do While s < segLen - Eps
                Dim t As Double = s / segLen
                Dim px As Double = a.X + (b.X - a.X) * t
                Dim py As Double = a.Y + (b.Y - a.Y) * t
                Dim pz As Double = nodeZ(i) + (nodeZ(i + 1) - nodeZ(i)) * t
                Dim g As Double? = model.ElevateAtD(px, py)
                If g.HasValue Then
                    Dim f As Double = pz - g.Value
                    If Math.Abs(f) <= Eps Then
                        addAt.Add(s)
                    ElseIf Not Double.IsNaN(prevF) AndAlso Math.Abs(prevF) > Eps AndAlso
                           ((prevF < 0.0 AndAlso f > 0.0) OrElse (prevF > 0.0 AndAlso f < 0.0)) Then
                        addAt.Add(prevS + (s - prevS) * prevF / (prevF - f))
                    End If
                    prevS = s : prevF = f
                End If
                s += SAMPLE_STEP
            Loop

            ' 段末顶点判定：覆盖最后不足一个步长的子区间，或零点恰落在顶点上
            Dim gb As Double? = model.ElevateAtD(b.X, b.Y)
            If gb.HasValue Then
                Dim fEnd As Double = nodeZ(i + 1) - gb.Value
                If Math.Abs(fEnd) <= Eps Then
                    addAt.Add(segLen)
                ElseIf Not Double.IsNaN(prevF) AndAlso Math.Abs(prevF) > Eps AndAlso
                       ((prevF < 0.0 AndAlso fEnd > 0.0) OrElse (prevF > 0.0 AndAlso fEnd < 0.0)) Then
                    addAt.Add(prevS + (segLen - prevS) * prevF / (prevF - fEnd))
                End If
            End If

            For Each s0 As Double In addAt
                Dim t0 As Double = s0 / segLen
                Dim z As New ZeroPt()
                z.SegIdx = i
                z.T = t0
                z.Station = stations(i) + s0
                z.X = a.X + (b.X - a.X) * t0
                z.Y = a.Y + (b.Y - a.Y) * t0
                z.DesignZ = nodeZ(i) + (nodeZ(i + 1) - nodeZ(i)) * t0
                Dim g0 As Double? = model.ElevateAtD(z.X, z.Y)
                z.GroundZ = If(g0.HasValue, g0.Value, Double.NaN)
                out.Add(z)
            Next
        Next

        ' 按桩号升序并去重（相邻段在顶点处可能各报一次，容差 1e-6）
        out.Sort(Function(p, q) p.Station.CompareTo(q.Station))
        Dim uniq As New List(Of ZeroPt)()
        For Each z As ZeroPt In out
            If uniq.Count = 0 OrElse Math.Abs(z.Station - uniq(uniq.Count - 1).Station) > 1.0E-6 Then uniq.Add(z)
        Next
        Return uniq
    End Function

    ''' <summary>构造断开边界序列：起点、各零点、终点。零点高程取地形高程（无地形覆盖时退回插值设计高程）。</summary>
    Private Shared Function BuildBoundaries(verts As List(Of Point3d), nodeZ As Double(),
                                             stations As Double(), zeros As List(Of ZeroPt),
                                             model As TerrainModel) As List(Of Boundary)
        Dim bounds As New List(Of Boundary)()
        bounds.Add(New Boundary With {.Station = stations(0), .X = verts(0).X, .Y = verts(0).Y,
                                       .Z = nodeZ(0), .IsZero = False, .GroundHit = False})
        For Each z As ZeroPt In zeros
            Dim hit As Boolean = Not Double.IsNaN(z.GroundZ)
            Dim g As Double = If(hit, z.GroundZ, z.DesignZ)   ' 无地形覆盖：不替换，沿用插值设计高程
            bounds.Add(New Boundary With {.Station = z.Station, .X = z.X, .Y = z.Y,
                                           .Z = g, .IsZero = True, .GroundHit = hit})
        Next
        Dim last As Integer = verts.Count - 1
        bounds.Add(New Boundary With {.Station = stations(last), .X = verts(last).X, .Y = verts(last).Y,
                                      .Z = nodeZ(last), .IsZero = False, .GroundHit = False})
        Return bounds
    End Function

    ''' <summary>收集一段内节点：两端边界点 + 落在开区间 (sA, sB) 内的原纵线顶点。</summary>
    Private Shared Function CollectSegmentNodes(verts As List(Of Point3d), nodeZ As Double(),
                                                stations As Double(), a As Boundary, b As Boundary) As List(Of SegNode)
        Dim nodes As New List(Of SegNode)()
        nodes.Add(New SegNode With {.X = a.X, .Y = a.Y, .Z = a.Z, .IsZero = a.IsZero, .GroundHit = a.GroundHit})
        For i As Integer = 1 To verts.Count - 2
            If stations(i) > a.Station + Eps AndAlso stations(i) < b.Station - Eps Then
                nodes.Add(New SegNode With {.X = verts(i).X, .Y = verts(i).Y, .Z = nodeZ(i),
                                           .IsZero = False, .GroundHit = False})
            End If
        Next
        nodes.Add(New SegNode With {.X = b.X, .Y = b.Y, .Z = b.Z, .IsZero = b.IsZero, .GroundHit = b.GroundHit})
        Return nodes
    End Function

    ''' <summary>
    ''' 判定一段填挖性质：取段中点（中点无地形覆盖时退回段内首个有效采样点），f = 设计高程 - 地形高程；
    ''' f ≥ 0 为填方（设计高于地面），f &lt; 0 为挖方，与 wfpsw 判据一致。两侧均无有效地形时按挖方保守处理。
    ''' </summary>
    Private Function SegmentIsFill(model As TerrainModel, stations As Double(), verts As List(Of Point3d),
                                   nodeZ As Double(), sA As Double, sB As Double) As Boolean
        Dim mid As Double = (sA + sB) * 0.5
        Dim px As Double, py As Double, dz As Double
        LocateAt(stations, verts, nodeZ, mid, px, py, dz)
        Dim f As Double = EvalF(model, px, py, dz)
        If Double.IsNaN(f) Then
            ' 中点无地形覆盖：沿段内每 0.5m 找首个有效点
            Dim s As Double = sA + SAMPLE_STEP
            Do While s < sB - Eps
                LocateAt(stations, verts, nodeZ, s, px, py, dz)
                f = EvalF(model, px, py, dz)
                If Not Double.IsNaN(f) Then Exit Do
                s += SAMPLE_STEP
            Loop
        End If
        If Double.IsNaN(f) Then Return False
        Return f >= 0.0
    End Function

    ''' <summary>按桩号在纵线上定位水平坐标与插值设计高程。</summary>
    Private Shared Sub LocateAt(stations As Double(), verts As List(Of Point3d), nodeZ As Double(),
                                s As Double, ByRef px As Double, ByRef py As Double, ByRef dz As Double)
        Dim n As Integer = verts.Count
        Dim i As Integer = 0
        While i < n - 2 AndAlso stations(i + 1) < s - Eps
            i += 1
        End While
        Dim segLen As Double = stations(i + 1) - stations(i)
        Dim t As Double = If(segLen <= Eps, 0.0, (s - stations(i)) / segLen)
        t = Math.Max(0.0, Math.Min(1.0, t))
        px = verts(i).X + (verts(i + 1).X - verts(i).X) * t
        py = verts(i).Y + (verts(i + 1).Y - verts(i).Y) * t
        dz = nodeZ(i) + (nodeZ(i + 1) - nodeZ(i)) * t
    End Sub

    ''' <summary>计算某点 f = 设计高程 - 地形高程；地形无覆盖返回 NaN。</summary>
    Private Shared Function EvalF(model As TerrainModel, px As Double, py As Double, designZ As Double) As Double
        Dim g As Double? = model.ElevateAtD(px, py)
        If Not g.HasValue Then Return Double.NaN
        Return designZ - g.Value
    End Function

    ''' <summary>选择设计纵线多段线。</summary>
    Private Shared Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        Dim res As PromptEntityResult
        Try
            res = ed.GetEntity(opt)
        Catch
            Return False
        End Try
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ' ===== 内部数据结构 =====

    ''' <summary>填挖交界零点。</summary>
    Private Class ZeroPt
        Public SegIdx As Integer
        Public T As Double
        Public Station As Double
        Public X As Double
        Public Y As Double
        Public GroundZ As Double
        Public DesignZ As Double
    End Class

    ''' <summary>断开边界（段端点）。</summary>
    Private Class Boundary
        Public Station As Double
        Public X As Double
        Public Y As Double
        Public Z As Double
        Public IsZero As Boolean
        Public GroundHit As Boolean
    End Class

    ''' <summary>新纵线内的单个节点。</summary>
    Private Class SegNode
        Public X As Double
        Public Y As Double
        Public Z As Double
        Public IsZero As Boolean
        Public GroundHit As Boolean
    End Class

End Class
