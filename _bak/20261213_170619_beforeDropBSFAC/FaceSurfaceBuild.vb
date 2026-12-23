Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports DataTable = System.Data.DataTable

''' <summary>
''' 设计曲面落图（3DFACE）的生成入口：wf3dface 命令与 ③ 放坡共用本方法，
''' 面片计算、分色、编号、诊断表、面积统计表全部走 FaceSurface.vb 的同一批函数。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>
    ''' 把设计三角（放坡按射线 dt 铺好的 _rayFaceTris，没有则退回读图上轮廓重建）写成 3DFACE。
    ''' showFaces=True：3D 面图层设为可见（独立命令 wf3dface，用户要看面）；
    ''' showFaces=False：3D 面图层设为不可见（放坡自动生成，面已备好但不糊图面，需要时再运行 wf3dface）。
    ''' 每次执行先清面层、编号层、面积统计表层上的旧对象，重跑不会叠加。
    ''' </summary>
    ''' <summary>
    ''' 把设计面三角落成 3DFACE 并写属性、统计表、诊断表。
    ''' givenTris 为空＝正式命令（wf3dface / 放坡后自动生成）走 _rayFaceTris；试验命令（wf3dface2）
    ''' 由调用方把自己算的三角传进来。两者落图口径完全一样，不会同时跑。
    ''' </summary>
    Friend Sub BuildSlopeFaces(showFaces As Boolean, Optional givenTris As List(Of Preview3DTri) = Nothing)
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "生成边坡3d曲面" & If(showFaces, " wf3dface", "（放坡自动生成，面层保持不可见）"))
        Try
            ' 正式命令：优先用 ⑥ 放坡时按射线 dt 桩号顺序铺好的三角（相邻轮廓两两成面，斜角处 TJ/AJ 收口）；
            ' 没有那批数据（本次启动后没跑过放坡）时，退回读图上的轮廓重新构面。
            ' 试验命令由调用方把自己算的三角传进来（givenTris）：传空表就是「试验算法一片面也没算出来」，
            ' 不能再退回旧算法，否则看着像试验成功。
            Dim tris As List(Of Preview3DTri) = givenTris
            If tris Is Nothing Then
                tris = _rayFaceTris
                If tris Is Nothing OrElse tris.Count = 0 Then
                    Dim data As Preview3DData = BuildTrimRay3dData()
                    If data IsNot Nothing Then tris = data.Tris
                End If
            End If
            If tris Is Nothing OrElse tris.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "没有可成面的射线轮廓，请先运行 ③ 放坡。")
                Return
            End If

            ' 键 = 边坡编号 << 17 | 级别 << 1 | 马道，值 = {XY 投影面积, 法向面积}
            Dim acc As New Dictionary(Of Long, Double())()
            _faceDetailDt.Rows.Clear()
            _faceDiagDt.Rows.Clear()
            Dim made As Integer = 0, nCut As Integer = 0, nFill As Integer = 0, nQuad As Integer = 0, nSliver As Integer = 0
            ' 跨级面（纵向跨过 1.6 个级高）计数与面编号：配对串级的典型特征，只报编号供在明细表里回查
            Dim nCross As Integer = 0
            Dim cross As New List(Of Integer)()
            ' 投影空洞检测用：与出图同一套三角划分（四边按 a-c 对角线拆两片）
            Dim holeTris As New List(Of Point3d())()
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, FACE_LAYER)
                Dim labelLayerId As ObjectId = TextHelper.EnsureLayer(db, tr, FACE_LABEL_LAYER)
                Dim tableLayerId As ObjectId = TextHelper.EnsureLayer(db, tr, FACE_TABLE_LAYER)
                ' 面层、编号层、统计表层同开同关：放坡后台生成时全关（图面只留线），wf3dface 时全开
                For Each lid As ObjectId In New ObjectId() {layerId, labelLayerId, tableLayerId}
                    DirectCast(tr.GetObject(lid, OpenMode.ForWrite), LayerTableRecord).IsOff = Not showFaces
                Next
                Dim old As New List(Of ObjectId)()
                For Each id As ObjectId In btr
                    Dim e As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                    If e IsNot Nothing AndAlso (e.LayerId = layerId OrElse e.LayerId = labelLayerId OrElse
                                                e.LayerId = tableLayerId) Then old.Add(id)
                Next
                For Each id As ObjectId In old
                    DirectCast(tr.GetObject(id, OpenMode.ForWrite), Entity).Erase()
                Next
                Dim i As Integer = 0
                While i < tris.Count
                    Dim t As Preview3DTri = tris(i)
                    Dim a As New Point3d(t.X0, t.Y0, t.Z0)
                    Dim b As New Point3d(t.X1, t.Y1, t.Z1)
                    Dim c As New Point3d(t.X2, t.Y2, t.Z2)
                    If TriArea(a, b, c) <= FACE_DUP_TOL Then
                        i += 1
                        Continue While
                    End If
                    ' 相邻两片三角同属一片四边（相邻两轮廓同一级的上下四点）且四点共面 → 写成一片四边形 3DFACE；
                    ' 不共面时按两片三角写，保证 CAD 里的显示与面积统计口径一致
                    Dim p3 As New Point3d(t.X2, t.Y2, t.Z2)
                    Dim isQuad As Boolean = i + 1 < tris.Count AndAlso TryMergeQuad(t, tris(i + 1), p3)
                    If isQuad Then
                        ' 两片三角绕向相反时拼成一片就是自交的蝴蝶面（面积统计翻倍、显示成一道交叉），退回两片三角
                        isQuad = Not QuadBowtie(a, b, c, p3) AndAlso QuadWarp(a, b, c, p3) <= FACE_QUAD_WARP_TOL
                    End If
                    ' 法向朝外：设计面都是外表面，四点绕向统一成「从上往下看逆时针」（XY 投影有符号面积为正）；
                    ' 反向的片把点序倒过来，诊断表与 3DFACE 记的就是同一套朝外点序。
                    ' 近垂直片（投影面积≈0）判不出朝向，保持原序，不来回翻
                    If SignedPlanArea(a, b, c) < -FACE_DUP_TOL Then
                        If isQuad Then
                            Dim t1 As Point3d = a : a = p3 : p3 = t1
                            Dim t2 As Point3d = b : b = c : c = t2
                        Else
                            Dim t3 As Point3d = b : b = c : c = t3
                        End If
                    End If
                    Dim face As Face = If(isQuad,
                                          New Face(a, b, c, p3, True, True, True, True),
                                          New Face(a, b, c, True, True, True, True))
                    face.LayerId = layerId
                    face.Color = FaceColorOf(t.IsFill, FaceLevelOf(t), t.IsBerm)
                    btr.AppendEntity(face)
                    tr.AddNewlyCreatedDBObject(face, True)
                    ' 第 4 点：四边是 p3，三角与第 3 点重合（CAD 的 3DFACE 就是四个点，三角时 P3=P2）
                    Dim p4 As Point3d = If(isQuad, p3, c)
                    ' 属性随面存进 XData：wf3dfaceinfo 选面即读，不必再按几何回查；
                    ' 编号与图上形心号、诊断表、明细表同一个号（1 起）
                    TagFace(db, tr, face, made + 1, t,
                            PlanArea(a, b, c) + If(isQuad, PlanArea(a, c, p3), 0.0),
                            TriArea(a, b, c) + If(isQuad, TriArea(a, c, p3), 0.0))
                    made += 1
                    If isQuad Then nQuad += 1
                    If t.IsFill Then nFill += 1 Else nCut += 1
                    ' 面积/分级统计仍逐片三角记账：拼成四边形只是少一个实体，
                    ' 两侧属性（马道/级别/边坡段）各自有效，收口、尖灭处不会被算错级
                    AddFaceArea(acc, t, made, New Point3d() {a, b, c, p4}, isQuad)
                    holeTris.Add(New Point3d() {a, b, c})
                    If isQuad Then
                        holeTris.Add(New Point3d() {a, c, p3})
                    End If
                    If isQuad Then
                        Dim t2 As Preview3DTri = tris(i + 1)
                        AddFaceArea(acc, t2, made, New Point3d() {a, c, p3, p3}, isQuad)
                    End If
                    ' 编号 + 诊断：形心写编号，逐面记四点坐标、边长、对角线、翘曲，供按号追查异常面
                    Dim cen As Point3d
                    If isQuad Then
                        cen = New Point3d((a.X + b.X + c.X + p3.X) / 4.0, (a.Y + b.Y + c.Y + p3.Y) / 4.0,
                                          (a.Z + b.Z + c.Z + p3.Z) / 4.0)
                    Else
                        cen = New Point3d((a.X + b.X + c.X) / 3.0, (a.Y + b.Y + c.Y) / 3.0,
                                          (a.Z + b.Z + c.Z) / 3.0)
                    End If
                    ' 编号文字只在手动 wf3dface（面层可见）时写：放坡自动生成时面层/编号层都是关的，
                    ' 写了也看不见，一万多片就是一万多个 DBText，成面时间全耗在建文字上
                    If showFaces Then LabelFace(tr, btr, labelLayerId, made, cen)
                    Dim e01 As Double = Dist3d(a, b), e12 As Double = Dist3d(b, c)
                    Dim e23 As Double = If(isQuad, Dist3d(c, p3), 0.0), e30 As Double = If(isQuad, Dist3d(p3, a), 0.0)
                    Dim eMin As Double = Math.Min(Math.Min(e01, e12), Math.Min(If(e23 > 0.0, e23, Double.MaxValue),
                                                                            If(e30 > 0.0, e30, Double.MaxValue)))
                    Dim eMax As Double = Math.Max(Math.Max(e01, e12), Math.Max(e23, e30))
                    If eMin < 0.3 AndAlso eMax > 40.0 * eMin Then nSliver += 1
                    ' 跨级面：四边按三角拆开量，任一三角纵向高差超过 1.6 个级高即视为配对串级（两轮廓节点数不一致、错开一级）。
                    ' 末级不参检——末级坡面按末端控制沿坡率一路延伸到交地，跨几十米（好几个级高）本来就是设计如此。
                    Dim lvF As Integer = FaceLevelOf(t)
                    Dim nLvF As Integer = _par.CountOf(Not t.IsFill)
                    If lvF < nLvF Then
                        Dim dzF As Double = Math.Max(Math.Max(a.Z, b.Z), c.Z) - Math.Min(Math.Min(a.Z, b.Z), c.Z)
                        If isQuad Then
                            dzF = Math.Max(dzF, Math.Max(Math.Max(a.Z, c.Z), p4.Z) - Math.Min(Math.Min(a.Z, c.Z), p4.Z))
                        End If
                        Dim hF As Double = _par.HAt(Not t.IsFill, Math.Max(1, lvF))
                        If dzF > 1.6 * hF Then
                            nCross += 1
                            cross.Add(made)
                        End If
                    End If
                    _faceDiagDt.Rows.Add(made,
                                         If(isQuad, "四边", "三角"),
                                         If(isQuad, i & "+" & (i + 1), i.ToString()),
                                         t.GroupNo, FaceLevelOf(t),
                                         If(t.IsBerm, "马道", "坡面"), If(t.IsFill, "填方", "挖方"),
                                         GroupNature(t.GroupNo),
                                         Dec(If(isQuad, QuadWarp(a, b, c, p3), 0.0) * 1000.0),
                                         Dec(PlanArea(a, b, c) + If(isQuad, PlanArea(a, c, p3), 0.0)),
                                         Dec(TriArea(a, b, c) + If(isQuad, TriArea(a, c, p3), 0.0)),
                                         Dec(cen.X), Dec(cen.Y), Dec(cen.Z),
                                         Dec(a.X), Dec(a.Y), Dec(a.Z),
                                         Dec(b.X), Dec(b.Y), Dec(b.Z),
                                         Dec(c.X), Dec(c.Y), Dec(c.Z),
                                         Dec(p4.X), Dec(p4.Y), Dec(p4.Z),
                                         Dec(e01), Dec(e12), Dec(e23), Dec(e30),
                                         Dec(Dist3d(a, c)),
                                         Dec(If(isQuad, Dist3d(b, p3), 0.0)))
                    If isQuad Then
                        i += 2
                    Else
                        i += 1
                    End If
                End While
                tr.Commit()
            End Using
            ' 面积汇总留一份给算量：表2/表3 用这一份数，避免两边各算一次对不上
            _faceAreaAcc = acc
            Dim holes As List(Of HoleInfo) = PlanHoles(holeTris)
            ed.WriteMessage(vbLf & prefix_name & PlanHoleReport(holes))
            If holes.Count > 0 Then DrawHoleRings(db, holes)
            ed.WriteMessage(vbLf & prefix_name & "3D 面 " & made & " 个（四边形 " & nQuad & "、三角 " & (made - nQuad) &
                            "；挖 " & nCut & "、填 " & nFill & "），图层 " & FACE_LAYER &
                            If(showFaces, "（面层/编号层/统计表层已设为可见）", "（面层/编号层/统计表层保持不可见，需要查看时运行 wf3dface）") &
                            "；重复执行会先清除本层旧面。")
            If nSliver > 0 Then
                ed.WriteMessage(vbLf & prefix_name & "提示：尖细面（短边<0.3m 且长宽比>40）" & nSliver & " 片，多为相邻两条轮廓过近所致。")
            End If
            If nCross > 0 Then
                ed.WriteMessage(vbLf & prefix_name & "提示：跨级面（非末级，一片跨过 1.6 个级高，配对串级）" & nCross &
                                " 片，面编号：" & String.Join("、", cross))
            End If
            If showFaces Then
                ed.WriteMessage(vbLf & prefix_name & "面编号 1~" & made & " 已写在 " & FACE_LABEL_LAYER & " 层（字高 " &
                                FACE_LABEL_H & "，形心居中）。")
            End If
            ed.WriteMessage(vbLf & prefix_name & "逐面诊断表：" & ExportFaceDiag(db))
            ed.WriteMessage(vbLf & "✅ 面积按面片几何求和（坡面=空间法向斜面积，马道=" &
                            If(BermArea3D, "空间面积", "XY 投影面积") & "），要成表用 wfqty；" &
                            "面片明细 " & _faceDetailDt.Rows.Count & " 行（「编号」同图上形心号，四边两行同号；「类型」区分三角/四边）：" &
                            ExportDt(_faceDetailDt, db, "dt_3dface.csv"))
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "生成3D面出错：" & ex.Message)
        End Try
    End Sub

End Class