Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Globalization
Imports System.Linq
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports Surface = ZwSoft.ZwCAD.DatabaseServices.Surface

''' <summary>
''' 命令：wfp3ds  三维放坡（ACIS 曲面布尔求交版）。
''' 核心：坡口线 = 设计放坡面 ∩ 地形体，凹角靠相邻坡面片的面面求交得到斜接线，
'''   不再逐射线步进找点、不再做 S1/S2 插值与偏距截断。
''' 地形体按 A 方案：沿纵线分条取横剖面（地形点列 + 基面回折闭合），相邻剖面 loft 成棱柱实体，
'''   分块 loft 后布尔并成一体；条内地形线性化，厘米级误差。
''' 设计面：第 j 级坡面 = 起坡线（偏距 oBot、高程 CumH(j-1)）与坡顶线（偏距 TopO(j)、高程 CumH(j)）
'''   两条三维线之间的一次 loft 直纹面；同时把坡顶线/马道线按平面坐标落图，构成平面特征线。
''' 输出：平面图 坡顶线{k} / 马道线{k+1} / 坡口线（ACIS 求交所得三维交线）。
''' 不改动原射线法核心代码：只复用纵线读取、节点高程校验、放坡参数、数模实例、零点与分段表。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>沿纵线取样步长（m）。</summary>
    Private Const SS3D_STEP As Double = 1.0
    ''' <summary>地形体分条长度（m）：每条棱柱的纵向长度。</summary>
    Private Const SS3D_STRIP As Double = 20.0
    ''' <summary>偏距向采样步长（m）。</summary>
    Private Const SS3D_OFF As Double = 2.0
    ''' <summary>地形体基面相对最低地形点的下沉量（m）。</summary>
    Private Const SS3D_BASE_DROP As Double = 80.0
    ''' <summary>单次 loft 的剖面数上限，超出分块后布尔并。</summary>
    Private Const SS3D_LOFT_CHUNK As Integer = 40
    ''' <summary>末级边坡再外放的延伸长度（m）：保证末级坡面一定穿出地面、坡口闭合。</summary>
    Private Const SS3D_TAIL_EXT As Double = 200.0
    ''' <summary>本次偏距上限（m）。</summary>
    Private Shared _ss3dVmax As Double = 60.0

    ''' <summary>沿纵线取样点：平面坐标、设计高程、放坡侧法向单位向量。</summary>
    Private Structure Sample3D
        Public X, Y, Z, Nx, Ny As Double
    End Structure

    <CommandMethod("wfp3ds")>
    Public Sub DrawSlopeSurface3D()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "三维放坡（曲面布尔求交） wfp3ds")
        Dim sw As Stopwatch = Stopwatch.StartNew()
        Try
            ' 1. 设计纵线
            ed.WriteMessage(vbLf & prefix_name & "请选择设计纵线（须已设置各节点设计高程）……")
            Dim lineId As ObjectId
            If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return
            Dim pl As Polyline = ReadPolyline(db, lineId)
            If pl Is Nothing OrElse pl.NumberOfVertices < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
                Return
            End If
            Dim verts As New List(Of Point3d)()
            For i As Integer = 0 To pl.NumberOfVertices - 1
                verts.Add(pl.GetPoint3dAt(i))
            Next
            Dim cumSt(verts.Count - 1) As Double
            For i As Integer = 1 To verts.Count - 1
                cumSt(i) = cumSt(i - 1) + Math.Sqrt((verts(i).X - verts(i - 1).X) ^ 2 + (verts(i).Y - verts(i - 1).Y) ^ 2)
            Next
            Dim totalSt As Double = cumSt(verts.Count - 1)
            If totalSt <= 1.0E-6 Then
                ed.WriteMessage(vbLf & prefix_name & "纵线长度为 0，命令退出。")
                Return
            End If

            ' 2. 节点设计高程校验（沿用原 XData 接口）
            Dim nodeZ(verts.Count - 1) As Double
            Dim zErr As String = ""
            If Not Command_HwSlope.TryReadNodeZ(db, lineId, verts.Count, nodeZ, zErr) Then
                System.Windows.Forms.MessageBox.Show(
                    zErr & vbCrLf & vbCrLf & "所选设计纵线无效。请先运行命令 " & Command_HwSlope.XDATA_APP &
                    " 重新设置该纵线各节点的设计高程，再运行本命令。",
                    "三维放坡 - 设计纵线无效", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning)
                Return
            End If

            ' 3. 方向 + 参数 + 数模
            Dim rightSide As Boolean = PromptHelper.GetBinaryChoice(ed, "放坡方向（相对设计纵线前进方向）", "右侧", "左侧")
            _sideLeft = Not rightSide

            Dim par As SlopeParams = Nothing
            Dim dr As System.Windows.Forms.DialogResult
            Dim designNodes As New List(Of DesignNode)()
            For i As Integer = 0 To verts.Count - 1
                designNodes.Add(New DesignNode(verts(i).X, verts(i).Y, nodeZ(i)))
            Next
            Using f As New Form_SlopeParams(db, designNodes, lineId)
                Try
                    dr = Application.ShowModalDialog(f)
                Catch
                    dr = f.ShowDialog()
                End Try
                If dr <> System.Windows.Forms.DialogResult.OK OrElse f.ResultParams Is Nothing Then
                    ed.WriteMessage(vbLf & prefix_name & "已取消，未进行计算。")
                    Return
                End If
                par = f.ResultParams
            End Using
            _par = par
            Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
            If model Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，命令退出。")
                Return
            End If
            _model = model

            ' 4. 偏距上限：末级坡顶偏距 + 200 m 延伸（保证末级坡面一定穿出地面）
            _ss3dVmax = 0.0
            For Each cutFlag As Boolean In New Boolean() {True, False}
                Dim n As Integer = _par.CountOf(cutFlag)
                If n < 1 Then Continue For
                Dim v As Double = _par.TopO(cutFlag, n, 1.0) + SS3D_TAIL_EXT + 10.0
                If v > _ss3dVmax Then _ss3dVmax = v
            Next
            If _ss3dVmax < 40.0 Then _ss3dVmax = 40.0

            ' 5. 零点与分段（沿用原实现，平面分段/标号/配色与原程序一致）
            Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(verts, nodeZ)
            _groups = BuildSlopeGroups(verts, nodeZ, zeros)
            If _groups Is Nothing OrElse _groups.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "未生成有效边坡段，命令退出。")
                Return
            End If

            ed.WriteMessage(vbLf & prefix_name & "正在构建设计坡面与地形体（ACIS），请稍等。。。")
            Application.UpdateScreen()

            Dim surfCount As Integer = 0, toeCount As Integer = 0
            Dim failMsg As String = ""
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                For Each nm As String In {LAYER_TOE, LAYER_TOP, LAYER_BERME}
                    TextHelper.EnsureLayer(db, tr, nm, CUT_ACI, LineWeight.LineWeight005)
                Next
                Dim lyrToe As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_TOE, CUT_ACI, LineWeight.LineWeight005)

                Dim temps As New List(Of ObjectId)()
                Dim loftFail As Integer = 0
                Try
                    ' 6. 地形体：分条棱柱（两剖面 loft 成一个实体，不做布尔并，避免一处失败牵连全体）
                    Dim terrList As List(Of TerrPrism) = BuildTerrainSolid(tr, db, btr, verts, cumSt, nodeZ, totalSt, temps)
                    Dim terrTotal As Integer = terrList.Count
                    If terrList.Count = 0 Then
                        ed.WriteMessage(vbLf & prefix_name & "地形体构建失败：棱柱 loft 全部异常，命令终止。")
                        Return
                    End If
                    ' 统计 loft 失败的剖面（成功数 < 剖面数-1 时提示）
                    Dim secTotal As Integer = temps.Count
                    loftFail = Math.Max(0, secTotal - 1 - terrTotal)
                    ed.WriteMessage(vbLf & prefix_name & "地形棱柱 " & terrTotal & " 个（剖面 " & secTotal & " 条" &
                                    If(loftFail > 0, "，失败 " & loftFail & " 条", "") & "）。")

                    ' 7. 逐段逐级：坡面片 loft → 与地形棱柱求交 → 交线即坡口线
                    For Each grp As SlopeGroup In _groups
                        Dim isCut As Boolean = Not grp.IsFill
                        If isCut AndAlso Not _par.DoCut Then Continue For
                        If (Not isCut) AndAlso Not _par.DoFill Then Continue For
                        Dim nLv As Integer = _par.CountOf(isCut)
                        If nLv < 1 Then Continue For
                        Dim sgn As Integer = If(isCut, 1, -1)
                        Dim aci As Short = If(isCut, CUT_ACI, FILL_ACI)

                        ' 平面特征线：坡顶线{k}（偏距 TopO(k)）、马道线{k+1}（偏距 BermO(k)）
                        DrawLevelLines(tr, db, btr, verts, cumSt, nodeZ, grp, isCut, sgn, aci)

                        ' 各级坡面片
                        For j As Integer = 1 To nLv
                            Dim oBot As Double = If(j = 1, 0.0, _par.BermO(isCut, j - 1, 1.0))
                            Dim zBot As Double = _par.CumH(isCut, j - 1)
                            Dim oTop As Double = _par.TopO(isCut, j, 1.0)
                            Dim zTop As Double = _par.CumH(isCut, j)
                            If oTop - oBot < 1.0E-6 AndAlso Math.Abs(zTop - zBot) < 1.0E-6 Then Continue For
                            Dim surf As Surface = BuildLevelSurface(tr, db, btr, verts, cumSt, nodeZ, grp, oBot, zBot, oTop, zTop, sgn, temps)
                            If surf Is Nothing Then
                                Continue For
                            End If
                            surfCount += 1
                            IntersectSurface(tr, btr, surf, terrList, grp, aci, lyrToe, toeCount, failMsg)
                        Next

                        ' 末级延伸片：从末级坡顶按末级坡度再外放 SS3D_TAIL_EXT 米，保证一定穿出地面（交地）
                        Dim mLast As Double = _par.MAt(isCut, nLv)
                        If mLast > 1.0E-9 Then
                            Dim oTopEnd As Double = _par.TopO(isCut, nLv, 1.0)
                            Dim zTopEnd As Double = _par.CumH(isCut, nLv)
                            Dim ext As Double = SS3D_TAIL_EXT
                            Dim oTail As Double = oTopEnd + ext
                            Dim zTail As Double = zTopEnd - sgn * ext / mLast
                            Dim surfT As Surface = BuildLevelSurface(tr, db, btr, verts, cumSt, nodeZ, grp, oTopEnd, zTopEnd, oTail, zTail, sgn, temps)
                            If surfT IsNot Nothing Then
                                surfCount += 1
                                IntersectSurface(tr, btr, surfT, terrList, grp, aci, lyrToe, toeCount, failMsg)
                            End If
                        Else
                            failMsg = "末级坡度 1:0（或未给坡比），延伸片无法生成；该段坡口可能不闭合。"
                        End If
                    Next
                Finally
                    ' 清理 loft 临时剖面线
                    For Each id As ObjectId In temps
                        Try
                            Dim o As DBObject = tr.GetObject(id, OpenMode.ForWrite)
                            If o IsNot Nothing Then o.Erase()
                        Catch
                        End Try
                    Next
                End Try
                tr.Commit()
            End Using
            doc.TransactionManager.FlushGraphics()
            sw.Stop()

            ed.WriteMessage(vbLf & prefix_name & "坡面片 " & surfCount & " 片；坡口交线 " & toeCount & " 段。")
            If surfCount = 0 AndAlso _ss3dSurfErr <> "" Then
                ed.WriteMessage(vbLf & prefix_name & "坡面构造失败：" & _ss3dSurfErr)
            End If
            If failMsg <> "" Then ed.WriteMessage(vbLf & prefix_name & failMsg)
            ed.WriteMessage(vbLf & prefix_name & "耗时 " & sw.ElapsedMilliseconds & " ms；平面图已绘制 坡顶线 / 马道线 / 坡口线。")
        Catch ex As Exception
            Try
                ed.WriteMessage(vbLf & prefix_name & "三维放坡失败：" & ex.Message)
                IO.File.AppendAllText(IO.Path.Combine(IO.Path.GetTempPath(), "wfp3ds_error.log"),
                                      DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "  " & ex.ToString() & vbCrLf)
            Catch
            End Try
        End Try
    End Sub

    ''' <summary>沿纵线按桩号取样：平面点、设计高程、放坡侧法向单位向量。</summary>
    Private Function SampleAtStation(verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(), st As Double) As Sample3D
        Dim s As New Sample3D()
        Dim last As Integer = verts.Count - 1
        If st < 0.0 Then st = 0.0
        If st > cumSt(last) Then st = cumSt(last)
        Dim k As Integer = 0
        Do While k < last - 1 AndAlso cumSt(k + 1) < st
            k += 1
        Loop
        Dim dx As Double = verts(k + 1).X - verts(k).X
        Dim dy As Double = verts(k + 1).Y - verts(k).Y
        Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
        If len <= 1.0E-9 Then len = 1.0
        Dim t As Double = (st - cumSt(k)) / len
        If t < 0.0 Then t = 0.0
        If t > 1.0 Then t = 1.0
        s.X = verts(k).X + dx * t
        s.Y = verts(k).Y + dy * t
        s.Z = nodeZ(k) + (nodeZ(k + 1) - nodeZ(k)) * t
        Dim ux As Double = dx / len, uy As Double = dy / len
        If _sideLeft Then
            s.Nx = -uy : s.Ny = ux
        Else
            s.Nx = uy : s.Ny = -ux
        End If
        Return s
    End Function

    ''' <summary>把桩号 ∈ [st0, st1] 按 SS3D_STEP 离散成取样点列（含两端）。</summary>
    Private Function SamplesInRange(verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                    st0 As Double, st1 As Double) As List(Of Sample3D)
        Dim list As New List(Of Sample3D)()
        If st1 - st0 < 1.0E-6 Then Return list
        Dim n As Integer = Math.Max(1, CInt(Math.Ceiling((st1 - st0) / SS3D_STEP)))
        For i As Integer = 0 To n
            list.Add(SampleAtStation(verts, cumSt, nodeZ, st0 + (st1 - st0) * i / n))
        Next
        Return list
    End Function

    ''' <summary>
    ''' 地形体（A 方案）：沿纵线每 SS3D_STRIP 一条横剖面（地形点列 0→vMax，再下切基面回折闭合），
    ''' 相邻两条剖面 loft 成一个棱柱实体（两截面=直纹体，不并块，避免布尔并失败牵连全体）。
    ''' 剖面顶点数固定（offN+3），无地形覆盖处按前后有效值填充，并强制高于基面，避免退化环导致 loft 失败。
    ''' </summary>
    Private Function BuildTerrainSolid(tr As Transaction, db As Database, btr As BlockTableRecord,
                                       verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                       totalSt As Double, temps As List(Of ObjectId)) As List(Of TerrPrism)
        Dim res As New List(Of TerrPrism)()
        Dim offN As Integer = Math.Max(6, CInt(Math.Ceiling(_ss3dVmax / SS3D_OFF)))
        Dim stN As Integer = Math.Max(2, CInt(Math.Ceiling(totalSt / SS3D_STRIP)))

        ' 采集各剖面地形高程（逐偏移），并求基面
        Dim raw As New List(Of Double())(), stArr As New List(Of Sample3D)()
        Dim baseZ As Double = Double.MaxValue
        For i As Integer = 0 To stN
            Dim s As Sample3D = SampleAtStation(verts, cumSt, nodeZ, totalSt * i / stN)
            stArr.Add(s)
            If s.Z < baseZ Then baseZ = s.Z
            Dim zz(offN) As Double
            For k As Integer = 0 To offN
                Dim o As Double = _ss3dVmax * k / offN
                Dim gv As Double? = _model.ElevateAtD(s.X + s.Nx * o, s.Y + s.Ny * o)
                zz(k) = If(gv.HasValue, gv.Value, Double.NaN)
                If gv.HasValue AndAlso gv.Value < baseZ Then baseZ = gv.Value
            Next
            raw.Add(zz)
        Next
        baseZ -= SS3D_BASE_DROP

        ' 闭合剖面：无地形处用前后有效值填充，并保证严格高于基面（避免竖直边长为 0 的退化环）
        Dim secPts As New List(Of List(Of Point3d))()
        For i As Integer = 0 To stArr.Count - 1
            Dim zz As Double() = raw(i)
            Dim lastV As Double = Double.NaN
            For k As Integer = 0 To offN
                If Double.IsNaN(zz(k)) Then
                    If Not Double.IsNaN(lastV) Then zz(k) = lastV
                Else
                    lastV = zz(k)
                End If
            Next
            Dim nxt As Double = Double.NaN
            For k As Integer = offN To 0 Step -1
                If Double.IsNaN(zz(k)) Then
                    If Not Double.IsNaN(nxt) Then zz(k) = nxt
                Else
                    nxt = zz(k)
                End If
            Next
            Dim good As Boolean = False
            For k As Integer = 0 To offN
                If Not Double.IsNaN(zz(k)) Then good = True
                If Double.IsNaN(zz(k)) OrElse zz(k) <= baseZ + 0.5 Then zz(k) = baseZ + 0.5
            Next
            If Not good Then Continue For        ' 整条剖面都无地形：跳过

            Dim s As Sample3D = stArr(i)
            Dim pts As New List(Of Point3d)()
            For k As Integer = 0 To offN
                Dim o As Double = _ss3dVmax * k / offN
                pts.Add(New Point3d(s.X + s.Nx * o, s.Y + s.Ny * o, zz(k)))
            Next
            pts.Add(New Point3d(s.X + s.Nx * _ss3dVmax, s.Y + s.Ny * _ss3dVmax, baseZ))
            pts.Add(New Point3d(s.X, s.Y, baseZ))
            secPts.Add(pts)
        Next
        Dim secIds As New List(Of ObjectId)()
        For Each pts As List(Of Point3d) In secPts
            Dim id As ObjectId = AddTempPolyline(tr, db, btr, pts, True)
            secIds.Add(id)
            temps.Add(id)
        Next
        If secIds.Count < 2 Then Return res

        ' 相邻两剖面 loft 成实体
        For i As Integer = 0 To secIds.Count - 2
            Dim cross As Entity() = EntitiesOf(tr, secIds, i, i + 1)
            Dim solid As New Solid3d()
            Dim sid As ObjectId = btr.AppendEntity(solid)
            tr.AddNewlyCreatedDBObject(solid, True)
            Try
                solid.CreateLoftedSolid(cross, Nothing, Nothing, New LoftOptions())
            Catch
                Try
                    solid.Erase()
                Catch
                End Try
                Continue For
            End Try
            Dim pr As New TerrPrism()
            pr.Id = sid
            pr.St0 = totalSt * i / stN
            pr.St1 = totalSt * (i + 1) / stN
            res.Add(pr)
        Next
        Return res
    End Function

    ''' <summary>地形棱柱：实体 + 其覆盖的桩号区间（求交时按段框选，减少无谓运算）。</summary>
    Private Class TerrPrism
        Public Id As ObjectId
        Public St0, St1 As Double
    End Class

    ''' <summary>最近一次坡面构造失败的原因（仅供诊断回报）。</summary>
    Private Shared _ss3dSurfErr As String = ""

    ''' <summary>
    ''' 建坡面片（起坡线→坡顶线之间）。三种构造依次尝试，任一成功即返回：
    '''   ① 网络曲面 CreateNetworkSurface（u=两条纵向边界线，v=多条横向截面线）；
    '''   ② 多截面放样 CreateLoftedSurface（截面=每站的横向短线段，数量≥3）；
    '''   ③ 两截面放样（两条纵向边界线）。
    ''' 单一"两截面 loft"在折线边界上容易被 ACIS 拒绝（上一版全部失败的原因），故以前两种为主。
    ''' </summary>
    Private Function BuildLevelSurface(tr As Transaction, db As Database, btr As BlockTableRecord,
                                       verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                       grp As SlopeGroup, oBot As Double, zBot As Double,
                                       oTop As Double, zTop As Double, sgn As Integer,
                                       temps As List(Of ObjectId)) As Surface
        Dim samps As List(Of Sample3D) = SamplesInRange(verts, cumSt, nodeZ, grp.StartStation, grp.EndStation)
        If samps.Count < 2 Then Return Nothing
        Dim bot As New List(Of Point3d)()
        Dim top As New List(Of Point3d)()
        For Each s As Sample3D In samps
            bot.Add(New Point3d(s.X + s.Nx * oBot, s.Y + s.Ny * oBot, s.Z + sgn * zBot))
            top.Add(New Point3d(s.X + s.Nx * oTop, s.Y + s.Ny * oTop, s.Z + sgn * zTop))
        Next
        Dim idBot As ObjectId = AddTempPolyline(tr, db, btr, bot, False)
        Dim idTop As ObjectId = AddTempPolyline(tr, db, btr, top, False)
        temps.Add(idBot)
        temps.Add(idTop)

        ' 横向截面：每站一条"起坡点→坡顶点"两点线，数量控制在 ≤80 条
        Dim stride As Integer = Math.Max(1, CInt(Math.Ceiling(samps.Count / 80.0)))
        Dim secIds As New List(Of ObjectId)()
        For i As Integer = 0 To samps.Count - 1 Step stride
            Dim seg As New List(Of Point3d) From {bot(i), top(i)}
            Dim id As ObjectId = AddTempPolyline(tr, db, btr, seg, False)
            secIds.Add(id)
            temps.Add(id)
        Next
        ' 末站补一条，保证放样覆盖到段尾
        If (samps.Count - 1) Mod stride <> 0 Then
            Dim seg2 As New List(Of Point3d) From {bot(samps.Count - 1), top(samps.Count - 1)}
            Dim id2 As ObjectId = AddTempPolyline(tr, db, btr, seg2, False)
            secIds.Add(id2)
            temps.Add(id2)
        End If

        ' ① 网络曲面
        _ss3dSurfErr = ""
        Try
            Dim uP As Profile3d() = New Profile3d() {
                New Profile3d(DirectCast(tr.GetObject(idBot, OpenMode.ForRead), Entity)),
                New Profile3d(DirectCast(tr.GetObject(idTop, OpenMode.ForRead), Entity))}
            Dim vP As New List(Of Profile3d)()
            For Each id As ObjectId In secIds
                vP.Add(New Profile3d(DirectCast(tr.GetObject(id, OpenMode.ForRead), Entity)))
            Next
            Return Surface.CreateNetworkSurface(uP, vP.ToArray())
        Catch ex As Exception
            _ss3dSurfErr = "网络曲面：" & ex.Message
        End Try

        ' ② 多截面放样（≥3 截面）
        If secIds.Count >= 3 Then
            Try
                Dim profs As New List(Of LoftProfile)()
                For Each id As ObjectId In secIds
                    profs.Add(New LoftProfile(DirectCast(tr.GetObject(id, OpenMode.ForRead), Entity)))
                Next
                Dim noGuides As LoftProfile() = Nothing
                Dim noPath As LoftProfile = Nothing
                Return Surface.CreateLoftedSurface(profs.ToArray(), noGuides, noPath, New LoftOptions())
            Catch ex As Exception
                _ss3dSurfErr = "多截面放样：" & ex.Message
            End Try
        End If

        ' ③ 两截面放样（两条纵向边界线）
        Try
            Dim profiles As LoftProfile() = New LoftProfile() {
                New LoftProfile(DirectCast(tr.GetObject(idBot, OpenMode.ForRead), Entity)),
                New LoftProfile(DirectCast(tr.GetObject(idTop, OpenMode.ForRead), Entity))}
            Dim noGuides2 As LoftProfile() = Nothing
            Dim noPath2 As LoftProfile = Nothing
            Return Surface.CreateLoftedSurface(profiles, noGuides2, noPath2, New LoftOptions())
        Catch ex As Exception
            _ss3dSurfErr = "两截面放样：" & ex.Message
        End Try
        Return Nothing
    End Function

    ''' <summary>坡面片与地形棱柱逐块求交，交线（坡口线）落坡口线图层；只与本段桩号重叠的棱柱求交。</summary>
    Private Sub IntersectSurface(tr As Transaction, btr As BlockTableRecord, surf As Surface,
                                 terrList As List(Of TerrPrism), grp As SlopeGroup, aci As Short,
                                 lyrToe As ObjectId, ByRef toeCount As Integer, ByRef failMsg As String)
        For Each tp As TerrPrism In terrList
            If tp.St1 < grp.StartStation - SS3D_STEP OrElse tp.St0 > grp.EndStation + SS3D_STEP Then Continue For
            Dim solid As Solid3d
            Try
                solid = DirectCast(tr.GetObject(tp.Id, OpenMode.ForRead), Solid3d)
            Catch
                Continue For
            End Try
            Dim curves As Entity() = Nothing
            Try
                curves = surf.BooleanIntersect(solid)
            Catch ex As Exception
                If failMsg = "" Then failMsg = "布尔求交异常：" & ex.Message
            End Try
            If curves Is Nothing Then Continue For
            For Each cv As Entity In curves
                If cv Is Nothing Then Continue For
                Try
                    cv.LayerId = lyrToe
                    cv.ColorIndex = aci
                    btr.AppendEntity(cv)
                    tr.AddNewlyCreatedDBObject(cv, True)
                    toeCount += 1
                Catch
                End Try
            Next
        Next
    End Sub

    ''' <summary>
    ''' 平面特征线：本段每一级坡顶线{k}（偏距 TopO(k)）与马道线{k+1}（偏距 BermO(k)），按平面坐标落图。
    ''' 与射线法同图层、同配色；超出坡口的部分暂不修剪（后续按坡口线裁剪）。
    ''' </summary>
    Private Sub DrawLevelLines(tr As Transaction, db As Database, btr As BlockTableRecord,
                               verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                               grp As SlopeGroup, isCut As Boolean, sgn As Integer, aci As Short)
        Dim nLv As Integer = _par.CountOf(isCut)
        Dim samps As List(Of Sample3D) = SamplesInRange(verts, cumSt, nodeZ, grp.StartStation, grp.EndStation)
        If samps.Count < 2 Then Return
        For j As Integer = 1 To nLv
            Dim oTop As Double = _par.TopO(isCut, j, 1.0)
            If Not Double.IsNaN(oTop) Then
                Dim pts As New List(Of Point2d)()
                For Each s As Sample3D In samps
                    pts.Add(New Point2d(s.X + s.Nx * oTop, s.Y + s.Ny * oTop))
                Next
                DrawPolyline2d(btr, tr, db, LAYER_TOP, pts, aci)
            End If
            If j < nLv Then
                Dim oB As Double = _par.BermO(isCut, j, 1.0)
                If Not Double.IsNaN(oB) Then
                    Dim pts As New List(Of Point2d)()
                    For Each s As Sample3D In samps
                        pts.Add(New Point2d(s.X + s.Nx * oB, s.Y + s.Ny * oB))
                    Next
                    DrawPolyline2d(btr, tr, db, LAYER_BERME, pts, aci)
                End If
            End If
        Next
    End Sub

    ''' <summary>建临时三维多段线并加入图形（loft 剖面必须是数据库实体）。</summary>
    Private Function AddTempPolyline(tr As Transaction, db As Database, btr As BlockTableRecord,
                                     pts As List(Of Point3d), closed As Boolean) As ObjectId
        Dim col As New Point3dCollection()
        For Each p As Point3d In pts
            col.Add(p)
        Next
        Dim pl As New Polyline3d(Poly3dType.SimplePoly, col, closed)
        Dim id As ObjectId = btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
        Return id
    End Function

    ''' <summary>取索引区间 [from, to] 的实体数组（loft 剖面）。</summary>
    Private Function EntitiesOf(tr As Transaction, ids As List(Of ObjectId), from As Integer, toIdx As Integer) As Entity()
        Dim res As New List(Of Entity)()
        For i As Integer = from To toIdx
            res.Add(DirectCast(tr.GetObject(ids(i), OpenMode.ForRead), Entity))
        Next
        Return res.ToArray()
    End Function

End Class

