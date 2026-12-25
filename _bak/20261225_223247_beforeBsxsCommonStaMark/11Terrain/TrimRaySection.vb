Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令 wftrimraysec：指定桩号画断面图。
''' 与 三维剖切 同一条通道，只多一步「按桩号生成剖线」：
'''   ① 在设计纵线上点一下定桩号（只有落在纵线 PICK_PX=10 屏幕像素范围内才认，随缩放自动换算） → 取该桩号的设计点与切线法向；
'''   ② 过设计点作法向剖线：放坡侧剖到坡口线（交地点）再外探 SEC_PAD=10m；
'''      另一侧有场平时剖到场平交地点再外探 SEC_PAD=10m，无场平时按设计纵线外扩 SEC_BACK=10m；
'''      坡面在哪一侧只按放坡侧几何（边坡线/马道线、非场平 3D 面）定，场平不参与，免得被更宽的场平带偏；
'''   ③ 剖线交给 PlotCutSection（与 hwsec 共用）：设计线切图上三维线、地面线沿数模边求交、
'''      同一个图框/网格/刻度出图，命令栏报长度与挖填面积；
'''   ④ 平面图桩号线画在没有放坡的一侧。
''' 三维预览窗口右下角的桩号跟随横剖面不在这里（见 PlanCutTrim.AddTrimProfiles 与 Form_SlopePreview3D）。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>非放坡侧没有场平时，自设计纵线外扩的长度(m)。</summary>
    Private Const SEC_BACK As Double = 10.0
    ''' <summary>放坡侧坡口线（交地点）、非放坡侧场平交地点以外再外探的长度(m)。</summary>
    Private Const SEC_PAD As Double = 10.0
    ''' <summary>取截面宽度时只看该桩号前后这个范围内的线上节点(m)。</summary>
    Private Const AXIS_NEAR As Double = 10.0
    ''' <summary>点取桩号时允许的离纵线偏距（屏幕像素）：不管缩放到多少倍，都是屏幕这么远以内才认。</summary>
    Private Const PICK_PX As Double = 10.0
    ''' <summary>单张横断面出图比例分母（1:SEC_SCALE）：固定 1:1000，不询问。</summary>
    Private Const SEC_SCALE As Double = 1000.0
    ''' <summary>剖线按坡口线延长时允许超出的最大距离(m)：超了说明交到了别的坡段，不认。</summary>
    Private Const TOE_EXTEND_MAX As Double = 200.0
    ''' <summary>平面图上的桩号标记：短多段线长度、文字高度、文字离线的偏移。</summary>
    Private Const STA_MARK_LEN As Double = 20.0
    Private Const STA_MARK_TEXT_H As Double = 1.5
    Private Const STA_MARK_TEXT_OFF As Double = 0.05
    Private Const STA_MARK_ACI As Short = 4
    Private Const STA_MARK_LINE_LAYER As String = "HW_地形剖切_平面图_桩号线"
    Private Const STA_MARK_TEXT_LAYER As String = "HW_地形剖切_平面图_桩号文字"
    ''' <summary>折点判定的最小容差(m)：屏幕像素换算的容差太小时，点在折点近旁也不会被判出来。</summary>
    Private Const CORNER_TOL_MIN As Double = 0.5

    <CommandMethod("BSXS")>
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

        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(New Preview3DData(), strict:=True, includeContours:=False)
        If inp.Axis.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有设计纵线（图层 " & Command_HwSlope.LAYER_DESIGN & "），请先运行 ⑥ 放坡。")
            Return
        End If
        If CutLinesOf(inp).Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有可剖切的三维线（边坡/马道/坡口/场平坡口/场平棱线/设计纵线），请先运行 ⑦ 放坡。")
            Return
        End If

        ' 1. 桩号：在设计纵线上点一下（只有落在纵线 PICK_PX 像素范围内才认，点远了提示重新点）
        Dim sta As Double = 0.0, off As Double = 0.0
        Dim tol As Double = PICK_PX * WorldPerPixel()
        If tol <= 0.0 Then tol = AXIS_NEAR
        Dim cornerTol As Double = Math.Max(tol, CORNER_TOL_MIN)
        Do
            Dim pr As PromptPointResult = ed.GetPoint(vbLf & prefix_name &
                                                    "在需要绘制横断面的设计纵线上某处点击（确定桩号）:")
            If pr.Status <> PromptStatus.OK Then Return
            NearestOnAxis(inp.Axis, pr.Value.X, pr.Value.Y, sta, off)
            If Math.Abs(off) > tol Then
                ed.WriteMessage(vbLf & prefix_name & "该点离设计纵线 " & Math.Abs(off).ToString("0.00") &
                                " m（超过 " & tol.ToString("0.00") & " m），请重新在设计纵线上点。")
                Continue Do
            End If
            ' 折点处法向不唯一、左右两侧坡面也不同，横断面在那里没有意义，让用户挪开再点
            Dim cornerKind As String = CornerKindAt(inp.Axis, sta, cornerTol)
            If cornerKind <> "" Then
                ed.WriteMessage(vbLf & prefix_name & "该点是设计纵线的" & cornerKind &
                                "点（折点），横断面法向不唯一，不能在此绘制，请重新选点。")
                Continue Do
            End If
            Exit Do
        Loop

        ' 2. 该桩号的设计点、法向；坡面在哪一侧、最大偏距多少（只按放坡侧的边坡线/马道线定，场平不参与）
        Dim x0 As Double = 0.0, y0 As Double = 0.0, tx As Double = 1.0, ty As Double = 0.0
        PointAtStation(inp.Axis, sta, x0, y0)
        LineDirAtStation(inp.Axis, sta, tx, ty)
        Dim nx As Double = -ty, ny As Double = tx
        Dim maxOff As Double = 0.0
        Dim side As Integer = AxisOffsetRange(inp, sta, maxOff)
        If side < 0 Then nx = -nx : ny = -ny
        ' 3. 放坡侧剖到坡口线：凹点/折点附近近处节点算出的 maxOff 偏小（射线是斜的、节点落在桩号窗口外），
        '    直接按它截断剖面就切不到坡口，改成按坡口线在该法向上的最远交点定外端，再外扩 SEC_PAD
        Dim toeOff As Double = ToeRayOffset(inp.ToeLines, x0, y0, nx, ny)
        If toeOff > maxOff AndAlso toeOff <= maxOff + TOE_EXTEND_MAX Then maxOff = toeOff
        If maxOff < Eps Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号附近坡面偏距为零，命令退出。")
            Return
        End If
        ' 4. 另一侧：不一定有场平坡口线（可能没有场平，或那一侧是另一条边坡的坡口线）；
        '    把坡口线、场平坡口线都拿来在该法向上找最远交点：找到就剖到交地点外 SEC_PAD，都找不到就按纵线外扩 SEC_BACK
        Dim backOff As Double = SEC_BACK
        Dim otherLines As New List(Of List(Of Point3d))(inp.FieldToeLines.Count + inp.ToeLines.Count)
        otherLines.AddRange(inp.FieldToeLines)
        otherLines.AddRange(inp.ToeLines)
        Dim fieldOff As Double = ToeRayOffset(otherLines, x0, y0, -nx, -ny)
        If fieldOff > Eps Then backOff = fieldOff + SEC_PAD

        ' 5. 剖线：非放坡侧 backOff，放坡侧到坡口线外 SEC_PAD
        Dim cutPts As New List(Of Point3d)()
        cutPts.Add(New Point3d(x0 - nx * backOff, y0 - ny * backOff, 0.0))
        cutPts.Add(New Point3d(x0 + nx * (maxOff + SEC_PAD), y0 + ny * (maxOff + SEC_PAD), 0.0))

        ' 6. 出图：与 hwsec 共用 PlotCutSection，比例固定 1:1000（不询问），图框上方正中标桩号
        Dim staTxt As String = StationHelper.FormatStation(CDec(sta))
        If Not PlotCutSection(ed, db, cutPts, model, inp, SEC_SCALE, staTxt) Then Return
        ' 7. 平面图上留桩号标记：垂直纵线的短多段线（放在没有放坡的一侧）+ 沿线平行的桩号文字
        DrawStaMark(db, x0, y0, tx, ty, nx, ny, sta)
        ed.WriteMessage(vbLf & prefix_name & "断面桩号 " & staTxt &
                        "（剖线长 " & (backOff + maxOff + SEC_PAD).ToString("0.0") & " m）。")
    End Sub

    ''' <summary>
    ''' 命令 wftrimraysecf：指定桩号画断面图（基于设计面）。
    ''' 与 BSXS 同一套纵线点选/法向剖线/出图流程，区别是设计线来源：
    ''' 不切图上的边坡线/马道线/坡口线，而是切图层 HW_地形剖切_3dface 上的 3DFACE 设计面，
    ''' 与 BSSFC（hwsecf，三维剖切基于设计面）使用同一套 ReadFaceTris / PlotCutSectionFace。
    ''' </summary>
    <CommandMethod("BSXSF")>
    Public Sub DrawTrimRaySectionByFace()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "指定桩号画断面图（基于设计面） wftrimraysecf（与三维剖切基于设计面同一套剖面出图）")

        Dim model As TerrainModel = TinModelManager.Current
        If model Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "未绑定数模，请先加载 TIN（tinbld / tinset）。")
            Return
        End If

        Dim faces As List(Of FaceTri)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            faces = ReadFaceTris(db, tr, btr)
            tr.Commit()
        End Using
        If faces.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有 3D 面（图层 " & CF_FACE_LAYER &
                            "），请先运行 ⑦ 放坡 或 ⑧ 生成边坡3d曲面。")
            Return
        End If

        Dim inp As TrimRay3dInput = ReadTrimRay3dLines(New Preview3DData(), strict:=True, includeContours:=False)
        If inp.Axis.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "图上没有设计纵线（图层 " & Command_HwSlope.LAYER_DESIGN & "），请先运行 DLIMP 导入设计纵线。")
            Return
        End If

        ' 1. 与 BSXS 完全一致：在设计纵线上点取桩号，折点不允许切
        Dim sta As Double = 0.0, off As Double = 0.0
        Dim tol As Double = PICK_PX * WorldPerPixel()
        If tol <= 0.0 Then tol = AXIS_NEAR
        Dim cornerTol As Double = Math.Max(tol, CORNER_TOL_MIN)
        Do
            Dim pr As PromptPointResult = ed.GetPoint(vbLf & prefix_name &
                                                    "在需要绘制横断面的设计纵线上某处点击（确定桩号）:")
            If pr.Status <> PromptStatus.OK Then Return
            NearestOnAxis(inp.Axis, pr.Value.X, pr.Value.Y, sta, off)
            If Math.Abs(off) > tol Then
                ed.WriteMessage(vbLf & prefix_name & "该点离设计纵线 " & Math.Abs(off).ToString("0.00") &
                                " m（超过 " & tol.ToString("0.00") & " m），请重新在设计纵线上点。")
                Continue Do
            End If
            Dim cornerKind As String = CornerKindAt(inp.Axis, sta, cornerTol)
            If cornerKind <> "" Then
                ed.WriteMessage(vbLf & prefix_name & "该点是设计纵线的" & cornerKind &
                                "点（折点），横断面法向不唯一，不能在此绘制，请重新选点。")
                Continue Do
            End If
            Exit Do
        Loop

        ' 2. 坡面在哪一侧、最大偏距多少：只按非场平的 3D 面（坡面/马道）定，场平面在放坡另一侧，不参与判侧
        Dim x0 As Double = 0.0, y0 As Double = 0.0, tx As Double = 1.0, ty As Double = 0.0
        PointAtStation(inp.Axis, sta, x0, y0)
        LineDirAtStation(inp.Axis, sta, tx, ty)
        Dim nx As Double = -ty, ny As Double = tx
        Dim maxOff As Double = 0.0
        Dim side As Integer = FaceOffsetRange(faces, inp.Axis, sta, maxOff)
        If side < 0 Then nx = -nx : ny = -ny
        ' 放坡侧外端按射线与设计面的实际交点取（3D 面已被地形裁剪，面最远处就是坡口线）
        Dim toeOff As Double = FaceRayOffset(faces, x0, y0, nx, ny, False)
        If toeOff > Eps Then maxOff = toeOff
        If maxOff < Eps Then
            ed.WriteMessage(vbLf & prefix_name & "该桩号附近 3D 面偏距为零，命令退出。")
            Return
        End If
        ' 3. 另一侧：有场平面就剖到场平交地点外 SEC_PAD，没有场平就按纵线外扩 SEC_BACK
        Dim backOff As Double = SEC_BACK
        Dim fieldOff As Double = FaceRayOffset(faces, x0, y0, -nx, -ny, True)
        If fieldOff > Eps Then backOff = fieldOff + SEC_PAD

        ' 4. 剖线：非放坡侧 backOff，放坡侧到坡口线外 SEC_PAD
        Dim cutPts As New List(Of Point3d)()
        cutPts.Add(New Point3d(x0 - nx * backOff, y0 - ny * backOff, 0.0))
        cutPts.Add(New Point3d(x0 + nx * (maxOff + SEC_PAD), y0 + ny * (maxOff + SEC_PAD), 0.0))

        ' 5. 与 BSSFC 共用面剖切出图，图框上方标桩号
        Dim staTxt As String = StationHelper.FormatStation(CDec(sta))
        If Not PlotCutSectionFace(ed, db, cutPts, model, faces, staTxt) Then Return
        ' 6. 与 BSXS 一致，平面图上留桩号标记（没有放坡的一侧）
        DrawStaMark(db, x0, y0, tx, ty, nx, ny, sta)
        ed.WriteMessage(vbLf & prefix_name & "断面桩号 " & staTxt &
                        "（基于设计面，剖线长 " & (backOff + maxOff + SEC_PAD).ToString("0.0") & " m）。")
    End Sub

    ''' <summary>
    ''' 平面图桩号标记：从设计点起、垂直设计纵线朝放坡方向的另一侧画 STA_MARK_LEN 长的二维多段线；
    ''' 桩号文字与该线平行（基线方向 ty,-tx，文字顶部正对纵线前进方向 tx,ty），
    ''' 锚点取桩号线终点（远离设计纵线那端），沿前进方向偏 STA_MARK_TEXT_OFF 贴线不压线，
    ''' 左下对齐、字高 STA_MARK_TEXT_H、K+ 形式。
    ''' </summary>
    Private Sub DrawStaMark(db As Database, x0 As Double, y0 As Double, tx As Double, ty As Double,
                            nx As Double, ny As Double, sta As Double)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim ex As Double = x0 - nx * STA_MARK_LEN, ey As Double = y0 - ny * STA_MARK_LEN
            Dim pl As New Polyline()
            pl.AddVertexAt(0, New Point2d(x0, y0), 0.0, 0.0, 0.0)
            pl.AddVertexAt(1, New Point2d(ex, ey), 0.0, 0.0, 0.0)
            pl.LayerId = TextHelper.EnsureLayer(db, tr, STA_MARK_LINE_LAYER, STA_MARK_ACI)
            btr.AppendEntity(pl)
            tr.AddNewlyCreatedDBObject(pl, True)

            TextHelper.AddText(btr, tr, db, StationHelper.FormatStation(CDec(sta)), STA_MARK_TEXT_H,
                               New Point3d(ex + tx * STA_MARK_TEXT_OFF, ey + ty * STA_MARK_TEXT_OFF, 0.0),
                               Math.Atan2(-tx, ty), TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom,
                               STA_MARK_TEXT_LAYER, STA_MARK_ACI)
            tr.Commit()
        End Using
    End Sub

    ''' <summary>
    ''' 桩号是否落在设计纵线的折点上：沿纵线累计桩号，内部顶点处 1 cm 内即算命中，
    ''' 按前后两段的平面叉积判凸（正，左转）凹（负，右转）；不是折点返回空串。
    ''' </summary>
    Private Shared Function CornerKindAt(verts As List(Of Point3d), sta As Double, tol As Double) As String
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            If i > 0 AndAlso Math.Abs(sta - acc) <= tol Then
                Dim p0 As Point3d = verts(i - 1)
                Dim cr As Double = (a.X - p0.X) * (b.Y - a.Y) - (a.Y - p0.Y) * (b.X - a.X)
                Return If(cr >= 0.0, "凸", "凹")
            End If
            acc += Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
        Next
        Return ""
    End Function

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

    ''' <summary>
    ''' 当前视口一个屏幕像素等于多少世界单位（VIEWSIZE 视口高度 ÷ SCREENSIZE 视口像素高度）。
    ''' 取不到视口信息时返回 0，调用方自己退回一个米数阈值。
    ''' </summary>
    Private Shared Function WorldPerPixel() As Double
        Try
            Dim viewH As Double = Convert.ToDouble(Application.GetSystemVariable("VIEWSIZE"))
            Dim scr As Object = Application.GetSystemVariable("SCREENSIZE")
            Dim pix As Double = 0.0
            If TypeOf scr Is Point3d Then
                pix = DirectCast(scr, Point3d).Y
            ElseIf TypeOf scr Is Point2d Then
                pix = DirectCast(scr, Point2d).Y
            Else
                Double.TryParse(Convert.ToString(scr), pix)
            End If
            If viewH > Eps AndAlso pix > 0.0 Then Return viewH / pix
        Catch
        End Try
        Return 0.0
    End Function

    ''' <summary>
    ''' 3D 面顶点相对设计纵线的偏距极值：坡面在左（+1）还是右（-1），坡面侧最大偏距多少。
    ''' 用于基于设计面的指定桩号横断面：剖线宽度按 3DFACE 顶点偏距取，顶点离该桩号太远时退回全部面顶点。
    ''' 只统计非场平面（坡面/马道）——场平面在放坡另一侧，算进来会把放坡侧判反。
    ''' </summary>
    Private Shared Function FaceOffsetRange(faces As List(Of FaceTri), axis As List(Of Point3d),
                                            sta As Double, ByRef maxOff As Double) As Integer
        Dim lo As Double = 0.0, hi As Double = 0.0
        Dim hit As Integer = 0
        Dim s As Double = 0.0, off As Double = 0.0
        For Phase As Integer = 0 To 1
            For Each f As FaceTri In faces
                If f.IsField Then Continue For
                For Each p As Point3d In New Point3d() {f.V0, f.V1, f.V2}
                    NearestOnAxis(axis, p.X, p.Y, s, off)
                    If Phase = 0 AndAlso Math.Abs(s - sta) > AXIS_NEAR Then Continue For
                    hit += 1
                    If off < lo Then lo = off
                    If off > hi Then hi = off
                Next
            Next
            If hit > 0 Then Exit For
        Next
        If hit = 0 Then Return 1
        If hi + lo >= 0.0 Then
            maxOff = hi
            Return 1
        End If
        maxOff = -lo
        Return -1
    End Function

    ''' <summary>
    ''' 图上三维线相对设计纵线的偏距极值：坡面在左（+1）还是右（-1），坡面侧最大偏距多少。
    ''' 只取放坡侧的边坡线/马道线（场平棱线、坡口线、场平坡口线不参与——坡口线/场平坡口线分属放坡侧与非放坡侧）；
    ''' 老图没有边坡线/马道线时才退回除场平棱线、场平坡口线外的全部线（设计纵线、边坡线、马道线、坡口线）。
    ''' 先只看该桩号前后 AXIS_NEAR 范围内的节点（不被别处更宽的段撑开）；局部窗口内找不到节点再退回全部节点。
    ''' </summary>
    Private Shared Function AxisOffsetRange(inp As TrimRay3dInput, sta As Double, ByRef maxOff As Double) As Integer
        Dim lo As Double = 0.0, hi As Double = 0.0
        Dim hit As Integer = 0
        Dim s As Double = 0.0, off As Double = 0.0
        For Pass As Integer = 0 To 1
            hit = 0 : lo = 0.0 : hi = 0.0
            For Phase As Integer = 0 To 1
                For Each ln As TrimRay3dLine In CutLinesOf(inp)
                    If ln.Kind = KIND_FIELD_RIDGE OrElse ln.Kind = KIND_FIELD_TOE Then Continue For
                    If Pass = 0 AndAlso ln.Kind <> KIND_SLOPE AndAlso ln.Kind <> KIND_BERM Then Continue For
                    For Each p As Point3d In ln.Pts
                        NearestOnAxis(inp.Axis, p.X, p.Y, s, off)
                        If Phase = 0 AndAlso Math.Abs(s - sta) > AXIS_NEAR Then Continue For
                        hit += 1
                        If off < lo Then lo = off
                        If off > hi Then hi = off
                    Next
                Next
                If hit > 0 Then Exit For
            Next
            If hit > 0 Then Exit For
        Next
        If hit = 0 Then Return 1
        If hi + lo >= 0.0 Then
            maxOff = hi
            Return 1
        End If
        maxOff = -lo
        Return -1
    End Function

    ''' <summary>
    ''' 设计点沿给定法向的射线与 3D 面（XY 投影）相交的最远偏距：放坡侧取非场平面即到坡口线，
    ''' 非放坡侧取场平面（fieldOnly=True）即到场平交地点；不相交返回 0。
    ''' </summary>
    Private Shared Function FaceRayOffset(faces As List(Of FaceTri), x0 As Double, y0 As Double,
                                          dx As Double, dy As Double, fieldOnly As Boolean) As Double
        Dim best As Double = 0.0
        For Each f As FaceTri In faces
            If f.IsField <> fieldOnly Then Continue For
            Dim px As Double() = {f.V0.X, f.V1.X, f.V2.X}
            Dim py As Double() = {f.V0.Y, f.V1.Y, f.V2.Y}
            For k As Integer = 0 To 2
                Dim j As Integer = If(k = 2, 0, k + 1)
                Dim ex As Double = px(j) - px(k), ey As Double = py(j) - py(k)
                Dim den As Double = dx * ey - dy * ex
                If Math.Abs(den) <= 1.0E-12 Then Continue For
                Dim ox As Double = px(k) - x0, oy As Double = py(k) - y0
                Dim t As Double = (ox * ey - oy * ex) / den          ' 沿射线的偏距
                Dim u As Double = (ox * dy - oy * dx) / den          ' 三角边的段内参数
                If t > best AndAlso u >= -1.0E-9 AndAlso u <= 1.0 + 1.0E-9 Then best = t
            Next
        Next
        Return best
    End Function

    ''' <summary>
    ''' 坡口线 / 场平坡口线（交地点连线）在设计点沿给定法向上的最远交点偏距：剖线据此伸到真正的交地点。
    ''' 起点为设计点、方向为法向，按平面线段求交，取最大的正偏距；没有对应坡口线或不相交返回 0。
    ''' </summary>
    Private Shared Function ToeRayOffset(lines As List(Of List(Of Point3d)), x0 As Double, y0 As Double,
                                         nx As Double, ny As Double) As Double
        Dim best As Double = 0.0
        For Each ln As List(Of Point3d) In lines
            For i As Integer = 0 To ln.Count - 2
                Dim ex As Double = ln(i + 1).X - ln(i).X, ey As Double = ln(i + 1).Y - ln(i).Y
                Dim den As Double = nx * ey - ny * ex
                If Math.Abs(den) <= 1.0E-12 Then Continue For
                Dim ox As Double = ln(i).X - x0, oy As Double = ln(i).Y - y0
                Dim t As Double = (ox * ey - oy * ex) / den          ' 沿法向的偏距
                Dim u As Double = (ox * ny - oy * nx) / den          ' 坡口线段参数
                If t > best AndAlso u >= -1.0E-9 AndAlso u <= 1.0 + 1.0E-9 Then best = t
            Next
        Next
        Return best
    End Function

End Class
