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
''' 数据结构两级：
'''   ① dt_slope_group（沿用原程序 _groups）：按填挖零点与纵线起终点划分的边坡段；
'''   ② dt_cal（_calUnits）：在每一段基础上，再按设计纵线的平面转折点（凸点/凹点）拆分，
'''      一个边坡段有几个转折点就拆成几段（0 个转折点 = 1 个单元）。每个单元是"生成设计曲面的基本单元"。
''' 设计曲面：单元 i 与 i+1 的坡面片求交（BooleanIntersect）得转折点处的棱线；
'''   两片互相减去交线以下的部分（BooleanSubtract），再并成一片（BooleanUnion）= 该边坡段该级的设计曲面。
''' 坡口线：设计曲面 ∩ 地形棱柱，交线落坡口线图层；设计曲面再减去地形体，只保留地面以上的真实坡面。
''' 显示：保留的设计曲面放在「HW_地形剖切_设计曲面」图层，实体视觉样式置为"着色"，不用线框显示。
''' 地形体按 A 方案：沿纵线分条取横剖面（地形点列 + 基面回折闭合），相邻两剖面 loft 成棱柱实体。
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
    ''' <summary>末级边坡再外放的延伸长度（m）：保证末级坡面一定穿出地面、坡口闭合。</summary>
    Private Const SS3D_TAIL_EXT As Double = 200.0
    ''' <summary>单个曲面的横向截面线数量上限。</summary>
    Private Const SS3D_MAX_SEC As Integer = 80
    ''' <summary>设计曲面所在图层（保留在图中，着色显示）。</summary>
    Private Const SS3D_LAYER_SURF As String = "HW_地形剖切_设计曲面"
    ''' <summary>是否保留设计曲面（否则只出坡口线/坡顶线/马道线）。</summary>
    Private Const SS3D_KEEP_SURF As Boolean = True
    ''' <summary>是否用地形体修剪设计曲面（保留地面以上真实坡面）。</summary>
    Private Const SS3D_TRIM_BY_TERR As Boolean = True
    ''' <summary>设计体收口用的"远平面"离设计线高程的距离（m），必须大于本算例的地形起伏。</summary>
    Private Const SS3D_FAR_PLANE As Double = 600.0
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

            ' 5. 零点与分段（沿用原实现，平面分段/标号/配色与原程序一致）→ dt_slope_group
            Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(verts, nodeZ)
            _groups = BuildSlopeGroups(verts, nodeZ, zeros)
            If _groups Is Nothing OrElse _groups.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "未生成有效边坡段，命令退出。")
                Return
            End If
            ' 5b. dt_cal：在 dt_slope_group 基础上再按设计纵线平面转折点（凸点/凹点）拆分，
            '     每个单元独立生成设计曲面；相邻单元同级坡面片求交即得转折点处的棱线。
            _calUnits = BuildCalUnits(verts, cumSt, nodeZ, _groups)
            ed.WriteMessage(vbLf & prefix_name & "边坡段 " & _groups.Count & " 段 → 计算单元 " & _calUnits.Count & " 个（dt_cal）。")

            ed.WriteMessage(vbLf & prefix_name & "正在构建设计坡面与地形体（ACIS），请稍等。。。")
            Application.UpdateScreen()

            Dim surfCount As Integer = 0, toeCount As Integer = 0, ridgeCount As Integer = 0, keepCount As Integer = 0
            Dim solidCount As Integer = 0
            Dim cutVol As Double = 0.0, fillVol As Double = 0.0, anaVol As Double = 0.0
            Dim failMsg As String = ""
            Dim surfIds As New List(Of ObjectId)()
            Dim keepIds As New List(Of ObjectId)()
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                For Each nm As String In {LAYER_TOE, LAYER_TOP, LAYER_BERME}
                    TextHelper.EnsureLayer(db, tr, nm, CUT_ACI, LineWeight.LineWeight005)
                Next
                Dim lyrToe As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_TOE, CUT_ACI, LineWeight.LineWeight005)
                Dim lyrSurf As ObjectId = TextHelper.EnsureLayer(db, tr, SS3D_LAYER_SURF, 8, LineWeight.LineWeight005)
                Dim vsId As ObjectId = ShadedStyleId(db, tr)

                Dim temps As New List(Of ObjectId)()
                Try
                    ' 6. 地形体：分条棱柱（两剖面 loft 成一个实体，不做布尔并，避免一处失败牵连全体）
                    Dim terrList As List(Of TerrPrism) = BuildTerrainSolid(tr, db, btr, verts, cumSt, nodeZ, totalSt, temps)
                    Dim terrTotal As Integer = terrList.Count
                    If terrTotal = 0 Then
                        ed.WriteMessage(vbLf & prefix_name & "地形体构建失败：棱柱 loft 全部异常，命令终止。")
                        Return
                    End If
                    Dim secTotal As Integer = temps.Count
                    Dim loftFail As Integer = Math.Max(0, secTotal - 1 - terrTotal)
                    ed.WriteMessage(vbLf & prefix_name & "地形棱柱 " & terrTotal & " 个（剖面 " & secTotal & " 条" &
                                    If(loftFail > 0, "，失败 " & loftFail & " 条", "") & "）。")

                    ' 7. 逐段（dt_slope_group）→ 逐单元（dt_cal）→ 逐级
                    For Each grp As SlopeGroup In _groups
                        Dim isCut As Boolean = Not grp.IsFill
                        If isCut AndAlso Not _par.DoCut Then Continue For
                        If (Not isCut) AndAlso Not _par.DoFill Then Continue For
                        Dim nLv As Integer = _par.CountOf(isCut)
                        If nLv < 1 Then Continue For
                        Dim sgn As Integer = If(isCut, 1, -1)
                        Dim aci As Short = If(isCut, CUT_ACI, FILL_ACI)

                        Dim units As New List(Of CalUnit)()
                        For Each cu As CalUnit In _calUnits
                            If cu.GroupNo = grp.No Then units.Add(cu)
                        Next
                        If units.Count = 0 Then Continue For

                        ' 平面特征线：按单元逐条独立起线（与原程序"每段每级重新起线"一致）
                        For Each cu As CalUnit In units
                            DrawLevelLines(tr, db, btr, verts, cumSt, nodeZ, cu.StartStation, cu.EndStation, isCut, sgn, aci)
                        Next

                        ' 各级：跨单元建面 → 棱线求交 → 删交线以下 → 合并 → 与地形求交/修剪 → 保留着色曲面
                        Dim surfOk As Boolean = False
                        For j As Integer = 1 To nLv
                            Dim oBot As Double = If(j = 1, 0.0, _par.BermO(isCut, j - 1, 1.0))
                            Dim zBot As Double = _par.CumH(isCut, j - 1)
                            Dim oTop As Double = _par.TopO(isCut, j, 1.0)
                            Dim zTop As Double = _par.CumH(isCut, j)
                            If oTop - oBot < 1.0E-6 AndAlso Math.Abs(zTop - zBot) < 1.0E-6 Then Continue For

                            Dim parts As List(Of Surface) = BuildGroupLevelSurface(tr, db, btr, verts, cumSt, nodeZ, units,
                                                                                    oBot, zBot, oTop, zTop, sgn, aci, lyrToe,
                                                                                    temps, surfIds, surfCount, ridgeCount, failMsg)
                            If parts IsNot Nothing AndAlso parts.Count > 0 Then surfOk = True
                            For Each sf As Surface In parts
                                If sf Is Nothing Then Continue For
                                ' 设计曲面 ∩ 地形棱柱 → 坡口线
                                IntersectSurface(tr, btr, sf, terrList, grp.StartStation, grp.EndStation,
                                                 aci, lyrToe, toeCount, failMsg)
                                ' 设计曲面 − 地形体 → 只留地面以上的真实坡面
                                Dim real As Surface = sf
                                If SS3D_TRIM_BY_TERR Then
                                    real = TrimByTerrain(tr, btr, sf, terrList, grp.StartStation, grp.EndStation, surfIds, failMsg)
                                End If
                                If real IsNot Nothing Then
                                    StyleSurface(real, lyrSurf, vsId)
                                    If SS3D_KEEP_SURF Then
                                        keepCount += 1
                                        Try
                                            If real.ObjectId.IsValid Then keepIds.Add(real.ObjectId)
                                        Catch
                                        End Try
                                    End If
                                End If
                            Next
                        Next

                        If Not surfOk Then
                            ' 曲面构造不可用（ZWCAD 托管 API 报 eNotImplementedYet）→ 解析法：
                            ' 单元内坡面为平面逐桩二分交地；折点按角平分线（凹点）或扇形（凸点）补线。
                            DrawGroupToeAnalytic(tr, db, btr, verts, cumSt, nodeZ, units, isCut, sgn, aci,
                                                 lyrToe, toeCount, ridgeCount, failMsg)
                            ' 设计坡体（Solid3d）+ 方量，并与解析断面做交叉校核
                            BuildGroupDesignSolid(tr, db, btr, verts, cumSt, nodeZ, units, isCut, sgn, aci,
                                                  lyrSurf, vsId, keepIds, terrList, temps,
                                                  solidCount, cutVol, fillVol, anaVol, failMsg)
                            Continue For
                        End If

                        ' 末级延伸片：从末级坡顶按末级坡度再外放 SS3D_TAIL_EXT 米，保证一定穿出地面（交地）
                        '  延伸片只用于求坡口线，不作为设计曲面保留。
                        Dim mLast As Double = _par.MAt(isCut, nLv)
                        If mLast > 1.0E-9 Then
                            Dim oTopEnd As Double = _par.TopO(isCut, nLv, 1.0)
                            Dim zTopEnd As Double = _par.CumH(isCut, nLv)
                            Dim ext As Double = SS3D_TAIL_EXT
                            For Each cu As CalUnit In units
                                Dim surfT As Surface = BuildLevelSurface(tr, db, btr, verts, cumSt, nodeZ,
                                                                         cu.StartStation, cu.EndStation,
                                                                         oTopEnd, zTopEnd,
                                                                         oTopEnd + ext, zTopEnd - sgn * ext / mLast,
                                                                         sgn, temps, surfIds)
                                If surfT IsNot Nothing Then
                                    surfCount += 1
                                    IntersectSurface(tr, btr, surfT, terrList, cu.StartStation, cu.EndStation,
                                                     aci, lyrToe, toeCount, failMsg)
                                End If
                            Next
                        Else
                            failMsg = "末级坡度 1:0（或未给坡比），延伸片无法生成；该段坡口可能不闭合。"
                        End If
                    Next
                Finally
                    ' 清理 loft 临时剖面线与中间曲面（保留成图的设计曲面除外）
                    For Each id As ObjectId In temps
                        Try
                            Dim o As DBObject = tr.GetObject(id, OpenMode.ForWrite)
                            If o IsNot Nothing Then o.Erase()
                        Catch
                        End Try
                    Next
                    For Each id As ObjectId In surfIds
                        If keepIds.Contains(id) Then Continue For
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

            ed.WriteMessage(vbLf & prefix_name & "坡面片 " & surfCount & " 片；坡口交线 " & toeCount & " 段；棱线 " &
                            ridgeCount & " 段；保留着色曲面 " & keepCount & " 片；设计坡体 " & solidCount & " 个。")
            If solidCount > 0 OrElse anaVol > 0.0 Then
                ed.WriteMessage(vbLf & prefix_name & String.Format(CultureInfo.InvariantCulture,
                                "方量：挖方 {0:N2} m³，填方 {1:N2} m³，净 {2:N2} m³（解析校核 {3:N2} m³）",
                                cutVol, fillVol, cutVol - fillVol, anaVol))
            End If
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

    ' ===== dt_cal（设计曲面计算单元表）=====

    ''' <summary>
    ''' dt_cal 的一行：设计曲面的计算单元。结构对齐 dt_slope_group，只多出"段内单元序号"与"两端转折性质"。
    ''' 拆分依据：设计纵线的平面转折点（凸点 / 凹点）。同一边坡段内有 N 个转折点就拆成 N+1 个单元，
    ''' 每个单元是生成设计曲面的基本单元；相邻单元同级坡面片求交即得转折点处的棱线。
    ''' </summary>
    Private Class CalUnit
        ''' <summary>单元标号（全局 1 起算，按桩号顺序）。</summary>
        Public No As Integer
        ''' <summary>所属边坡段编号（dt_slope_group 的 No）。</summary>
        Public GroupNo As Integer
        ''' <summary>所属边坡名称（W1 / T1 …，取自 dt_slope_group）。</summary>
        Public GroupName As String = ""
        ''' <summary>本段内的单元序号（1 起算）。</summary>
        Public SegNo As Integer
        ''' <summary>单元名称：边坡名称 + "-" + 段内序号，如 W1-2。</summary>
        Public Name As String = ""
        Public IsCut As Boolean
        Public StartStation As Double
        Public EndStation As Double
        Public StartX As Double, StartY As Double
        Public EndX As Double, EndY As Double
        ''' <summary>首端转折性质：0=纵线端点（或段界零点）、1=凸点、-1=凹点。</summary>
        Public StartTurn As Integer
        ''' <summary>末端转折性质：同上。</summary>
        Public EndTurn As Integer
    End Class

    ''' <summary>dt_cal：设计曲面计算单元表（Shared，与 _groups 同生命周期）。</summary>
    Private Shared _calUnits As New List(Of CalUnit)()

    ''' <summary>
    ''' 生成 dt_cal：把每个 dt_slope_group 边坡段按设计纵线的内部顶点（平面转折点）再切开。
    ''' 与 IsConcaveRight/IsStraight 同一口径判凸凹：凹点=-1、凸点=+1、近似直线顶点不算转折点（不切）。
    ''' </summary>
    Private Function BuildCalUnits(verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                   groups As List(Of SlopeGroup)) As List(Of CalUnit)
        Dim res As New List(Of CalUnit)()
        ' 纵线内部顶点的桩号与转折性质
        Dim vStat As New List(Of Double)()
        Dim vTurn As New List(Of Integer)()
        For i As Integer = 1 To verts.Count - 2
            Dim prevP As Point3d = verts(i - 1), curP As Point3d = verts(i), nextP As Point3d = verts(i + 1)
            Dim isConc As Boolean = IsConcaveRight(prevP, curP, nextP, _sideLeft)
            If Not isConc AndAlso IsStraight(prevP, curP, nextP, _sideLeft) Then Continue For
            vStat.Add(cumSt(i))
            vTurn.Add(If(isConc, -1, 1))
        Next

        For Each grp As SlopeGroup In groups
            Dim brk As New List(Of Double)()
            Dim trn As New List(Of Integer)()
            ' 段首：若正好落在纵线转折点上，记下该转折性质
            brk.Add(grp.StartStation)
            trn.Add(TurnAtStation(vStat, vTurn, grp.StartStation))
            For k As Integer = 0 To vStat.Count - 1
                If vStat(k) > grp.StartStation + 1.0E-6 AndAlso vStat(k) < grp.EndStation - 1.0E-6 Then
                    brk.Add(vStat(k))
                    trn.Add(vTurn(k))
                End If
            Next
            brk.Add(grp.EndStation)
            trn.Add(TurnAtStation(vStat, vTurn, grp.EndStation))

            Dim segNo As Integer = 0
            For i As Integer = 0 To brk.Count - 2
                Dim s0 As Double = brk(i), s1 As Double = brk(i + 1)
                If s1 - s0 <= 1.0E-6 Then Continue For
                segNo += 1
                Dim cu As New CalUnit()
                cu.No = res.Count + 1
                cu.GroupNo = grp.No
                cu.GroupName = grp.Name
                cu.SegNo = segNo
                cu.IsCut = Not grp.IsFill
                cu.StartStation = s0 : cu.EndStation = s1
                PointAtStation(verts, s0, cu.StartX, cu.StartY)
                PointAtStation(verts, s1, cu.EndX, cu.EndY)
                cu.StartTurn = trn(i) : cu.EndTurn = trn(i + 1)
                cu.Name = grp.Name & "-" & segNo.ToString(CultureInfo.InvariantCulture)
                res.Add(cu)
            Next
        Next
        Return res
    End Function

    ''' <summary>桩号处是否为纵线转折点：是则返回 ±1（1 凸点 / -1 凹点），否则 0。</summary>
    Private Shared Function TurnAtStation(vStat As List(Of Double), vTurn As List(Of Integer), st As Double) As Integer
        For k As Integer = 0 To vStat.Count - 1
            If Math.Abs(vStat(k) - st) <= 1.0E-6 Then Return vTurn(k)
        Next
        Return 0
    End Function

    ' ===== 解析兜底（ZWCAD 无 Surface 构造时）=====

    ''' <summary>
    ''' 解析法出坡口线（一个边坡段一条连续折线）：
    '''   ① 逐 dt_cal 单元、逐桩沿法向二分求交地偏距（单元内设计线为直线 → 坡面为平面）；
    '''   ② 单元之间若落在纵线折点：凹点在角平分线上补一条射线（偏距按 1/cos(δ/2) 折算），
    '''      凸点按原程序的扇形条数 ConvexFanCount 在两法向之间插射线；
    '''   ③ 折点补出的点按桩号顺序插入折线，坡口线在凹点处自然收口、凸点处成扇形包络。
    ''' </summary>
    Private Sub DrawGroupToeAnalytic(tr As Transaction, db As Database, btr As BlockTableRecord,
                                     verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                     units As List(Of CalUnit), isCut As Boolean, sgn As Integer, aci As Short,
                                     lyrToe As ObjectId, ByRef toeCount As Integer, ByRef ridgeCount As Integer,
                                     ByRef failMsg As String)
        Dim nLv As Integer = _par.CountOf(isCut)
        If nLv < 1 OrElse units.Count = 0 Then Return
        Dim total As Double = cumSt(verts.Count - 1)
        Dim eps As Double = Math.Max(0.5, SS3D_STEP)
        Dim pts As New List(Of Point2d)()
        Dim miss As Integer = 0

        For ui As Integer = 0 To units.Count - 1
            Dim cu As CalUnit = units(ui)
            Dim samps As List(Of Sample3D) = SamplesInRange(verts, cumSt, nodeZ, cu.StartStation, cu.EndStation)
            If samps.Count < 2 Then Continue For
            For Each s As Sample3D In samps
                Dim cap As Double = Double.MaxValue
                If cu.StartTurn <> 0 Then cap = Math.Min(cap, BisectorCapAt(cu.StartStation, s, verts, cumSt, nodeZ))
                If cu.EndTurn <> 0 Then cap = Math.Min(cap, BisectorCapAt(cu.EndStation, s, verts, cumSt, nodeZ))
                Dim o As Double = ToeOffsetRay(s.X, s.Y, s.Z, s.Nx, s.Ny, 1.0, isCut, sgn, nLv, cap)
                If Double.IsNaN(o) Then
                    miss += 1
                    Continue For
                End If
                pts.Add(New Point2d(s.X + s.Nx * o, s.Y + s.Ny * o))
            Next

            ' 单元之间的折点：凹点补角平分线点、凸点补扇形点
            If ui < units.Count - 1 Then
                Dim cornerSt As Double = cu.EndStation
                Dim turn As Integer = cu.EndTurn
                If turn <> 0 Then
                    Dim sPrev As Sample3D = SampleAtStation(verts, cumSt, nodeZ, Math.Max(0.0, cornerSt - eps))
                    Dim sNext As Sample3D = SampleAtStation(verts, cumSt, nodeZ, Math.Min(total, cornerSt + eps))
                    Dim px As Double, py As Double
                    PointAtStation(verts, cornerSt, px, py)
                    Dim zc As Double = DesignZAtStation(verts, nodeZ, cornerSt)
                    Dim sweep As Double = SignedAngle(New Vector2d(sPrev.Nx, sPrev.Ny), New Vector2d(sNext.Nx, sNext.Ny))
                    If Math.Abs(sweep) > 1.0E-6 Then
                        Dim a0 As Double = Math.Atan2(sPrev.Ny, sPrev.Nx)
                        If turn < 0 Then
                            ' 凹点：角平分线一条射线，偏距按 1/cos(δ/2) 折算（与射线法 Scale 口径一致）
                            Dim cosHalf As Double = Math.Sqrt(Math.Max(0.05, (1.0 + Math.Cos(sweep)) / 2.0))
                            Dim ang As Double = a0 + sweep / 2.0
                            Dim o2 As Double = ToeOffsetRay(px, py, zc, Math.Cos(ang), Math.Sin(ang), cosHalf, isCut, sgn, nLv, Double.MaxValue)
                            If Not Double.IsNaN(o2) Then
                                pts.Add(New Point2d(px + Math.Cos(ang) * o2, py + Math.Sin(ang) * o2))
                                ridgeCount += 1
                            Else
                                miss += 1
                            End If
                        Else
                            ' 凸点：两法向之间按 ConvexFanCount 插射线（不含两端，两端由相邻桩号自带）
                            Dim k As Integer = ConvexFanCount(sweep)
                            For m As Integer = 1 To k - 1
                                Dim ang As Double = a0 + sweep * m / k
                                Dim o2 As Double = ToeOffsetRay(px, py, zc, Math.Cos(ang), Math.Sin(ang), 1.0, isCut, sgn, nLv, Double.MaxValue)
                                If Not Double.IsNaN(o2) Then
                                    pts.Add(New Point2d(px + Math.Cos(ang) * o2, py + Math.Sin(ang) * o2))
                                    ridgeCount += 1
                                End If
                            Next
                        End If
                    End If
                End If
            End If
        Next

        If pts.Count >= 2 Then
            DrawPolyline2d(btr, tr, db, LAYER_TOE, pts, aci)
            toeCount += pts.Count - 1
        End If
        If miss > 0 Then
            failMsg = "边坡 " & units(0).GroupName & "：" & miss & " 个桩号/折点未交地（超出数模范围或被棱线剪没）。"
        End If
    End Sub

    ''' <summary>
    ''' 沿任意平面方向 dir 的坡口偏距：逐级扫描设计坡面高程与地面高程的首次交点，二分细化。
    ''' perpScale = 该方向上的偏距换算成"到设计线垂距"的系数（常规断面 1.0，角平分线 cos(δ/2)）。
    ''' 末级坡度 1:0（竖直面）时按固定偏距 oBot 检查地面是否落在本级高程区间内。
    ''' </summary>
    Private Function ToeOffsetRay(x0 As Double, y0 As Double, z0 As Double, dx As Double, dy As Double,
                                  perpScale As Double, isCut As Boolean, sgn As Integer, nLv As Integer,
                                  cap As Double) As Double
        Const SCAN_STEP As Double = 0.5
        For j As Integer = 1 To nLv
            Dim oBot As Double = If(j = 1, 0.0, _par.BermO(isCut, j - 1, 1.0))
            Dim zBot As Double = _par.CumH(isCut, j - 1)
            Dim oTop As Double = _par.TopO(isCut, j, 1.0)
            Dim m As Double = _par.MAt(isCut, j)
            If Double.IsNaN(oTop) Then Continue For

            If m <= 1.0E-9 Then
                ' 竖直面：偏距不再外扩，只判地面是否落在本级高程区间内
                Dim gv As Double? = _model.ElevateAtD(x0 + dx * oBot, y0 + dy * oBot)
                If Not gv.HasValue Then Return Double.NaN
                Dim zLo As Double = z0 + sgn * zBot
                Dim zHi As Double = z0 + sgn * _par.CumH(isCut, j)
                Dim g As Double = gv.Value
                If (g >= Math.Min(zLo, zHi) AndAlso g <= Math.Max(zLo, zHi)) Then Return oBot
                Continue For
            End If

            Dim o1 As Double = oBot
            Dim o2 As Double = Math.Min(oTop, cap)
            If o2 <= o1 + 1.0E-6 Then Return Double.NaN          ' 被棱线剪没
            Dim fa As Double = FaceMinusGroundRay(x0, y0, z0, dx, dy, perpScale, zBot, m, oBot, o1, sgn)
            If Double.IsNaN(fa) Then Return Double.NaN
            Dim oa As Double = o1
            Dim o As Double = o1
            Do While o < o2 - 1.0E-9
                o = Math.Min(o2, o + SCAN_STEP)
                Dim fo As Double = FaceMinusGroundRay(x0, y0, z0, dx, dy, perpScale, zBot, m, oBot, o, sgn)
                If Double.IsNaN(fo) Then Return Double.NaN
                If (fa <= 0.0 AndAlso fo >= 0.0) OrElse (fa >= 0.0 AndAlso fo <= 0.0) Then
                    Dim a As Double = oa, b As Double = o
                    For it As Integer = 1 To 24
                        Dim mid As Double = (a + b) / 2.0
                        Dim fm As Double = FaceMinusGroundRay(x0, y0, z0, dx, dy, perpScale, zBot, m, oBot, mid, sgn)
                        If Double.IsNaN(fm) Then Exit For
                        If (fa <= 0.0 AndAlso fm <= 0.0) OrElse (fa >= 0.0 AndAlso fm >= 0.0) Then
                            a = mid
                        Else
                            b = mid
                        End If
                    Next
                    Return (a + b) / 2.0
                End If
                oa = o
                fa = fo
            Loop
        Next
        Return Double.NaN
    End Function

    ''' <summary>设计坡面高程 − 地面高程（沿方向 (dx,dy) 取偏距 o 处）。地面无高程时返回 NaN。</summary>
    Private Function FaceMinusGroundRay(x0 As Double, y0 As Double, z0 As Double, dx As Double, dy As Double,
                                        perpScale As Double, zBot As Double, m As Double, oBot As Double,
                                        o As Double, sgn As Integer) As Double
        Dim gv As Double? = _model.ElevateAtD(x0 + dx * o, y0 + dy * o)
        If Not gv.HasValue Then Return Double.NaN
        Dim zFace As Double = z0 + sgn * (zBot + (o * perpScale - oBot) / m)
        Return zFace - gv.Value
    End Function

    ''' <summary>
    ''' 折点处的偏距上限：把"本桩号法向射线"与"折点角平分线射线"求交，交点之前的偏距保留。
    ''' 两段法向之和即角平分线方向；近似直线（和向量近零）时不剪，返回极大值。
    ''' </summary>
    Private Function BisectorCapAt(cornerSt As Double, s As Sample3D,
                                   verts As List(Of Point3d), cumSt As Double(), nodeZ As Double()) As Double
        Try
            Dim total As Double = cumSt(verts.Count - 1)
            Dim eps As Double = Math.Max(0.5, SS3D_STEP)
            Dim sPrev As Sample3D = SampleAtStation(verts, cumSt, nodeZ, Math.Max(0.0, cornerSt - eps))
            Dim sNext As Sample3D = SampleAtStation(verts, cumSt, nodeZ, Math.Min(total, cornerSt + eps))
            Dim dx As Double = sPrev.Nx + sNext.Nx
            Dim dy As Double = sPrev.Ny + sNext.Ny
            Dim dl As Double = Math.Sqrt(dx * dx + dy * dy)
            If dl <= 0.05 Then Return Double.MaxValue           ' 近似直线，无需剪
            dx /= dl : dy /= dl
            Dim px As Double, py As Double
            PointAtStation(verts, cornerSt, px, py)
            Dim qx As Double = s.X - px, qy As Double = s.Y - py
            Dim cr As Double = s.Nx * dy - s.Ny * dx
            If Math.Abs(cr) <= 1.0E-9 Then Return Double.MaxValue
            Dim t As Double = -(qx * dy - qy * dx) / cr
            Dim u As Double = (qy * s.Nx - qx * s.Ny) / cr
            If t > 0.0 AndAlso u >= -1.0E-9 Then Return t
        Catch
        End Try
        Return Double.MaxValue
    End Function

    ' ===== 设计曲面：逐单元建面 → 棱线 → 修剪 → 合并 =====

    ''' <summary>
    ''' 本段某一级的设计曲面：沿 dt_cal 单元依次建坡面片；
    '''   相邻两片 BooleanIntersect 得转折点处的棱线（落坡口线图层，供出图核对）；
    '''   两片互相 BooleanSubtract 删掉交线以下的重叠部分，再 BooleanUnion 并成一片。
    ''' 返回最终曲面列表（并成功时只有 1 片；布尔失败时退化为多片，仍保证几何正确）。
    ''' </summary>
    Private Function BuildGroupLevelSurface(tr As Transaction, db As Database, btr As BlockTableRecord,
                                            verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                            units As List(Of CalUnit), oBot As Double, zBot As Double,
                                            oTop As Double, zTop As Double, sgn As Integer, aci As Short,
                                            lyrToe As ObjectId, temps As List(Of ObjectId), surfIds As List(Of ObjectId),
                                            ByRef surfCount As Integer, ByRef ridgeCount As Integer,
                                            ByRef failMsg As String) As List(Of Surface)
        Dim done As New List(Of Surface)()
        Dim merged As Surface = Nothing
        For Each cu As CalUnit In units
            Dim s As Surface = BuildLevelSurface(tr, db, btr, verts, cumSt, nodeZ,
                                                 cu.StartStation, cu.EndStation,
                                                 oBot, zBot, oTop, zTop, sgn, temps, surfIds)
            If s Is Nothing Then Continue For
            surfCount += 1
            If merged Is Nothing Then
                merged = s
                Continue For
            End If
            ' 棱线：相邻单元同级坡面片求交
            IntersectSurfaces(tr, btr, merged, s, aci, lyrToe, ridgeCount, failMsg)
            ' 交线以下互相删除，再合并为一个曲面
            Dim aCut As Surface = SafeSubtract(tr, btr, merged, s, surfIds, failMsg)
            Dim bCut As Surface = SafeSubtract(tr, btr, s, merged, surfIds, failMsg)
            Dim u As Surface = SafeUnion(tr, btr, aCut, bCut, surfIds, failMsg)
            If u IsNot Nothing Then
                merged = u
            Else
                If aCut IsNot Nothing Then done.Add(aCut)
                merged = bCut
            End If
        Next
        If merged IsNot Nothing Then done.Add(merged)
        Return done
    End Function

    ''' <summary>曲面相减（a − b）：失败时返回 a 本身，保证不断链。</summary>
    Private Function SafeSubtract(tr As Transaction, btr As BlockTableRecord, a As Surface, b As Surface,
                                  surfIds As List(Of ObjectId), ByRef failMsg As String) As Surface
        If a Is Nothing Then Return Nothing
        If b Is Nothing Then Return a
        Try
            Dim r As Surface = a.BooleanSubtract(b)
            If r IsNot Nothing Then Return AttachSurface(tr, btr, r, surfIds)
        Catch ex As Exception
            If failMsg = "" Then failMsg = "曲面相减失败（已按原面继续）：" & ex.Message
        End Try
        Return a
    End Function

    ''' <summary>曲面并（a ∪ b）：失败返回 Nothing，由调用方保留两片。</summary>
    Private Function SafeUnion(tr As Transaction, btr As BlockTableRecord, a As Surface, b As Surface,
                               surfIds As List(Of ObjectId), ByRef failMsg As String) As Surface
        If a Is Nothing Then Return b
        If b Is Nothing Then Return a
        Try
            Dim r As Surface = a.BooleanUnion(b)
            If r IsNot Nothing Then Return AttachSurface(tr, btr, r, surfIds)
        Catch ex As Exception
            If failMsg = "" Then failMsg = "曲面合并失败（已保留分片）：" & ex.Message
        End Try
        Return Nothing
    End Function

    ''' <summary>设计曲面 − 地形体：只保留地面以上（地形体之外）的真实坡面。逐块棱柱相减。</summary>
    Private Function TrimByTerrain(tr As Transaction, btr As BlockTableRecord, surf As Surface,
                                   terrList As List(Of TerrPrism), st0 As Double, st1 As Double,
                                   surfIds As List(Of ObjectId), ByRef failMsg As String) As Surface
        Dim cur As Surface = surf
        For Each tp As TerrPrism In terrList
            If tp.St1 < st0 - SS3D_STEP OrElse tp.St0 > st1 + SS3D_STEP Then Continue For
            Dim solid As Solid3d
            Try
                solid = DirectCast(tr.GetObject(tp.Id, OpenMode.ForRead), Solid3d)
            Catch
                Continue For
            End Try
            Try
                Dim r As Surface = cur.BooleanSubtract(solid)
                If r IsNot Nothing Then cur = AttachSurface(tr, btr, r, surfIds)
            Catch ex As Exception
                If failMsg = "" Then failMsg = "曲面按地形修剪失败（保留原面）：" & ex.Message
            End Try
        Next
        Return cur
    End Function

    ''' <summary>设图层与视觉样式（着色），使曲面不以线框显示。</summary>
    Private Sub StyleSurface(s As Surface, lyr As ObjectId, vsId As ObjectId)
        If s Is Nothing Then Return
        Try
            s.LayerId = lyr
        Catch
        End Try
        Try
            If Not vsId.IsNull Then s.VisualStyleId = vsId
        Catch
        End Try
    End Sub

    ''' <summary>取"着色（不含边框）"视觉样式的 ObjectId；找不到返回 ObjectId.Null。</summary>
    Private Function ShadedStyleId(db As Database, tr As Transaction) As ObjectId
        Try
            Dim names As System.Collections.Specialized.StringCollection = db.GetVisualStyleList()
            If names Is Nothing Then Return ObjectId.Null
            Dim pick As String = ""
            For Each nm As String In names
                Dim l As String = nm.ToLowerInvariant()
                If l.Contains("shaded") AndAlso Not l.Contains("edge") Then pick = nm : Exit For
            Next
            If pick = "" Then
                For Each nm As String In names
                    If nm.Contains("着色") AndAlso Not nm.Contains("边框") Then pick = nm : Exit For
                Next
            End If
            If pick = "" Then Return ObjectId.Null
            Dim dict As DBDictionary = DirectCast(tr.GetObject(db.VisualStyleDictionaryId, OpenMode.ForRead), DBDictionary)
            If dict Is Nothing OrElse Not dict.Contains(pick) Then Return ObjectId.Null
            Return dict(pick)
        Catch
            Return ObjectId.Null
        End Try
    End Function

    ''' <summary>把新建的 ACIS 曲面加入图形（布尔运算要求实体在库内），并登记以便事后清理。</summary>
    Private Function AttachSurface(tr As Transaction, btr As BlockTableRecord, s As Surface,
                                   surfIds As List(Of ObjectId)) As Surface
        If s Is Nothing Then Return Nothing
        Try
            Dim id As ObjectId = btr.AppendEntity(s)
            tr.AddNewlyCreatedDBObject(s, True)
            surfIds.Add(id)
        Catch
        End Try
        Return s
    End Function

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
    ''' 单一"两截面 loft"在折线边界上容易被 ACIS 拒绝，故以前两种为主。
    ''' </summary>
    Private Function BuildLevelSurface(tr As Transaction, db As Database, btr As BlockTableRecord,
                                       verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                       st0 As Double, st1 As Double, oBot As Double, zBot As Double,
                                       oTop As Double, zTop As Double, sgn As Integer,
                                       temps As List(Of ObjectId), surfIds As List(Of ObjectId)) As Surface
        Dim samps As List(Of Sample3D) = SamplesInRange(verts, cumSt, nodeZ, st0, st1)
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

        ' 横向截面：每站一条"起坡点→坡顶点"两点线，数量控制在 ≤SS3D_MAX_SEC 条
        Dim stride As Integer = Math.Max(1, CInt(Math.Ceiling(samps.Count / CDbl(SS3D_MAX_SEC))))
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
        Dim sf As Surface = Nothing
        Try
            Dim uP As Profile3d() = New Profile3d() {
                New Profile3d(DirectCast(tr.GetObject(idBot, OpenMode.ForRead), Entity)),
                New Profile3d(DirectCast(tr.GetObject(idTop, OpenMode.ForRead), Entity))}
            Dim vP As New List(Of Profile3d)()
            For Each id As ObjectId In secIds
                vP.Add(New Profile3d(DirectCast(tr.GetObject(id, OpenMode.ForRead), Entity)))
            Next
            sf = Surface.CreateNetworkSurface(uP, vP.ToArray())
        Catch ex As Exception
            _ss3dSurfErr &= If(_ss3dSurfErr = "", "", "；") & "网络曲面：" & ex.Message
        End Try
        If sf IsNot Nothing Then Return AttachSurface(tr, btr, sf, surfIds)

        ' ② 多截面放样（≥3 截面）
        If secIds.Count >= 3 Then
            Try
                Dim profs As New List(Of LoftProfile)()
                For Each id As ObjectId In secIds
                    profs.Add(New LoftProfile(DirectCast(tr.GetObject(id, OpenMode.ForRead), Entity)))
                Next
                Dim noGuides As LoftProfile() = Nothing
                Dim noPath As LoftProfile = Nothing
                sf = Surface.CreateLoftedSurface(profs.ToArray(), noGuides, noPath, New LoftOptions())
            Catch ex As Exception
                _ss3dSurfErr &= If(_ss3dSurfErr = "", "", "；") & "多截面放样：" & ex.Message
            End Try
            If sf IsNot Nothing Then Return AttachSurface(tr, btr, sf, surfIds)
        End If

        ' ③ 两截面放样（两条纵向边界线）
        Try
            Dim profiles As LoftProfile() = New LoftProfile() {
                New LoftProfile(DirectCast(tr.GetObject(idBot, OpenMode.ForRead), Entity)),
                New LoftProfile(DirectCast(tr.GetObject(idTop, OpenMode.ForRead), Entity))}
            Dim noGuides2 As LoftProfile() = Nothing
            Dim noPath2 As LoftProfile = Nothing
            sf = Surface.CreateLoftedSurface(profiles, noGuides2, noPath2, New LoftOptions())
        Catch ex As Exception
            _ss3dSurfErr &= If(_ss3dSurfErr = "", "", "；") & "两截面放样：" & ex.Message
        End Try
        Return AttachSurface(tr, btr, sf, surfIds)
    End Function

    ''' <summary>坡面片与地形棱柱逐块求交，交线（坡口线）落坡口线图层；只与本段桩号重叠的棱柱求交。</summary>
    Private Sub IntersectSurface(tr As Transaction, btr As BlockTableRecord, surf As Surface,
                                 terrList As List(Of TerrPrism), st0 As Double, st1 As Double, aci As Short,
                                 lyrToe As ObjectId, ByRef toeCount As Integer, ByRef failMsg As String)
        If surf Is Nothing Then Return
        For Each tp As TerrPrism In terrList
            If tp.St1 < st0 - SS3D_STEP OrElse tp.St0 > st1 + SS3D_STEP Then Continue For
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
                If failMsg = "" Then failMsg = "坡口求交异常：" & ex.Message
            End Try
            DrawCurves(tr, btr, curves, lyrToe, aci, toeCount)
        Next
    End Sub

    ''' <summary>两片坡面片求交：交线即设计纵线凸点/凹点处的棱线（凹角斜接线）。</summary>
    Private Sub IntersectSurfaces(tr As Transaction, btr As BlockTableRecord, a As Surface, b As Surface,
                                  aci As Short, lyr As ObjectId, ByRef cnt As Integer, ByRef failMsg As String)
        If a Is Nothing OrElse b Is Nothing Then Return
        Dim curves As Entity() = Nothing
        Try
            curves = a.BooleanIntersect(b)
        Catch ex As Exception
            If failMsg = "" Then failMsg = "棱线求交异常：" & ex.Message
        End Try
        DrawCurves(tr, btr, curves, lyr, aci, cnt)
    End Sub

    ''' <summary>把交线实体加入图形（指定图层与颜色），并累计段数。</summary>
    Private Sub DrawCurves(tr As Transaction, btr As BlockTableRecord, curves As Entity(),
                           lyr As ObjectId, aci As Short, ByRef cnt As Integer)
        If curves Is Nothing Then Return
        For Each cv As Entity In curves
            If cv Is Nothing Then Continue For
            Try
                cv.LayerId = lyr
                cv.ColorIndex = aci
                btr.AppendEntity(cv)
                tr.AddNewlyCreatedDBObject(cv, True)
                cnt += 1
            Catch
            End Try
        Next
    End Sub

    ''' <summary>
    ''' 平面特征线：本单元每一级坡顶线{k}（偏距 TopO(k)）与马道线{k+1}（偏距 BermO(k)），按平面坐标落图。
    ''' 与射线法同图层、同配色；每单元独立起线。
    ''' </summary>
    Private Sub DrawLevelLines(tr As Transaction, db As Database, btr As BlockTableRecord,
                               verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                               st0 As Double, st1 As Double, isCut As Boolean, sgn As Integer, aci As Short)
        Dim nLv As Integer = _par.CountOf(isCut)
        Dim samps As List(Of Sample3D) = SamplesInRange(verts, cumSt, nodeZ, st0, st1)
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

    ' ===== 设计坡体（Solid3d）+ 方量交叉校核 =====

    ''' <summary>
    ''' 设计坡体：逐单元按"设计线点 → 各级坡面/马道 → 末级延伸 → 下切基面 → 回折"的闭合断面沿纵线 loft，
    ''' 同段并块成 Solid3d；着色用实体视觉样式（不是线框），落「设计曲面」图层。
    ''' 方量：总体积 MassProperties.Volume；与地形体求交得地下部分体积。
    '''   挖方段：挖方 = 交集体积，填方 = 总体积 − 交集体积；
    '''   填方段：填方 = 总体积 − 交集体积。
    ''' 同时用解析断面数值积分独立算一遍（不经过 ACIS），两者偏差 >2% 时报警 = 交叉校核。
    ''' </summary>
    Private Sub BuildGroupDesignSolid(tr As Transaction, db As Database, btr As BlockTableRecord,
                                      verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                      units As List(Of CalUnit), isCut As Boolean, sgn As Integer, aci As Short,
                                      lyrSurf As ObjectId, vsId As ObjectId, keepIds As List(Of ObjectId),
                                      terrList As List(Of TerrPrism), temps As List(Of ObjectId),
                                      ByRef solidCount As Integer, ByRef cutVol As Double, ByRef fillVol As Double,
                                      ByRef anaVol As Double, ByRef failMsg As String)
        Dim nLv As Integer = _par.CountOf(isCut)
        If nLv < 1 OrElse units.Count = 0 Then Return

        ' 断面闭合在"设计线高程面"上：坡面轮廓 + 延伸段 → 竖直回到设计线高程 → 回折到设计线点。
        ' 这样实体就是"设计面与该级高程面之间的楔形"，挖方取它与地形的交集、填方取它与地形之差，
        ' 不再把基面以下的整块土体算进来（上一版 2900 万 m³ 就是这个错）。
        Dim ext As Double = SS3D_TAIL_EXT + 20.0

        Dim unitSolids As New List(Of ObjectId)()
        Dim loftFail As Integer = 0
        Dim secTotal As Integer = 0
        For Each cu As CalUnit In units
            Dim samps As List(Of Sample3D) = SamplesInRange(verts, cumSt, nodeZ, cu.StartStation, cu.EndStation)
            If samps.Count < 2 Then Continue For
            Dim profIds As New List(Of ObjectId)()
            For Each s As Sample3D In samps
                Dim ch As List(Of Point3d) = DesignChainAt(s, isCut, sgn, nLv, ext)
                Dim pid As ObjectId = AddTempPolyline(tr, db, btr, ch, True)
                profIds.Add(pid)
                temps.Add(pid)
            Next
            secTotal += profIds.Count
            Dim pairSolids As New List(Of ObjectId)()
            For i As Integer = 0 To profIds.Count - 2
                Dim cross As Entity() = EntitiesOf(tr, profIds, i, i + 1)
                Dim sd As New Solid3d()
                Dim sid As ObjectId = btr.AppendEntity(sd)
                tr.AddNewlyCreatedDBObject(sd, True)
                Try
                    sd.CreateLoftedSolid(cross, Nothing, Nothing, New LoftOptions())
                    pairSolids.Add(sid)
                Catch
                    loftFail += 1
                    Try
                        sd.Erase()
                    Catch
                    End Try
                End Try
            Next
            If pairSolids.Count = 0 Then Continue For
            Dim merged As ObjectId = UnionSolids(tr, pairSolids)
            If merged.IsValid Then
                unitSolids.Add(merged)
            Else
                unitSolids.AddRange(pairSolids)
            End If
        Next
        If unitSolids.Count = 0 Then
            failMsg &= If(failMsg = "", "", vbLf & prefix_name) &
                       "段 " & units(0).GroupName & "：设计坡体 loft 全部失败（断面 " & secTotal & " 条）。"
            Return
        End If
        solidCount += unitSolids.Count
        If loftFail > 0 Then
            failMsg &= If(failMsg = "", "", vbLf & prefix_name) &
                       "段 " & units(0).GroupName & "：断面 " & secTotal & " 条，loft 失败 " & loftFail & " 条。"
        End If

        ' 总体积与地下体积（与地形体求交，用克隆量，避免破坏保留实体）
        Dim volAll As Double = 0.0
        Dim volIn As Double = 0.0
        For Each id As ObjectId In unitSolids
            volAll += VolumeOf(tr, id)
            volIn += IntersectVolumeWithTerrain(tr, btr, id, terrList)
        Next
        Dim matVol As Double
        ' 每个边坡段只出一种方量：挖方段算挖、填方段算填，绝不互相污染
        ' （上一版挖方段还把"设计体 − 地形"当成填方累加，200 m 延伸的那块空气楔被算成了 3600 万 m³ 填方）。
        If isCut Then
            matVol = volIn
            cutVol += volIn
        Else
            matVol = Math.Max(0.0, volAll - volIn)
            fillVol += matVol
        End If

        ' 解析断面数值积分（独立算一遍，不走 ACIS）
        Dim anaG As Double = AnalyticVolumeOf(verts, cumSt, nodeZ, units, isCut, sgn, nLv)
        anaVol += anaG
        If matVol > 1.0 AndAlso anaG > 1.0 Then
            Dim dev As Double = (anaG - matVol) / Math.Max(matVol, anaG) * 100.0
            failMsg &= If(failMsg = "", "", vbLf & prefix_name) &
                       "段 " & units(0).GroupName & "：" & If(isCut, "挖方", "填方") &
                       String.Format(CultureInfo.InvariantCulture, " 实体 {0:N1} m³ / 解析 {1:N1} m³（差 {2:N2}%）", matVol, anaG, dev)
            If Math.Abs(dev) > 2.0 Then failMsg &= " ← 交叉校核超差，请核对"
        End If

        ' 保留设计体：图层 + 着色（实体视觉样式）
        For Each id As ObjectId In unitSolids
            Try
                Dim o As Entity = DirectCast(tr.GetObject(id, OpenMode.ForWrite), Entity)
                o.LayerId = lyrSurf
                o.ColorIndex = aci
                If Not vsId.IsNull Then o.VisualStyleId = vsId
                keepIds.Add(id)
            Catch
            End Try
        Next
    End Sub

    ''' <summary>
    ''' 单元某一桩号的设计坡体闭合断面：设计线点 → 坡面/马道 → 末级延伸 → 竖直回到设计线高程 → 回折到设计线点。
    ''' 闭合边取"该桩号设计线高程 z = s.Z"（不是基面），实体才是设计面与本级高程面之间的楔形。
    ''' </summary>
    Private Function DesignChainAt(s As Sample3D, isCut As Boolean, sgn As Integer, nLv As Integer,
                                   ext As Double) As List(Of Point3d)
        Dim pts As New List(Of Point3d)()
        pts.Add(New Point3d(s.X, s.Y, s.Z))
        Dim lastO As Double = 0.0
        For j As Integer = 1 To nLv
            Dim oTop As Double = _par.TopO(isCut, j, 1.0)
            Dim zTop As Double = _par.CumH(isCut, j)
            If Double.IsNaN(oTop) Then oTop = lastO
            pts.Add(New Point3d(s.X + s.Nx * oTop, s.Y + s.Ny * oTop, s.Z + sgn * zTop))
            lastO = oTop
            If j < nLv Then
                Dim oB As Double = _par.BermO(isCut, j, 1.0)
                If Not Double.IsNaN(oB) AndAlso oB > oTop + 1.0E-6 Then
                    pts.Add(New Point3d(s.X + s.Nx * oB, s.Y + s.Ny * oB, s.Z + sgn * zTop))
                    lastO = oB
                End If
            End If
        Next
        Dim mLast As Double = _par.MAt(isCut, nLv)
        Dim oEnd As Double
        Dim zEnd As Double
        If mLast > 1.0E-9 Then
            oEnd = lastO + ext
            zEnd = s.Z + sgn * (_par.CumH(isCut, nLv) + ext / mLast)
        Else
            ' 末级 1:0（竖直面）：不水平外扩，竖直向上/下延伸一个坡长再收口
            oEnd = lastO
            zEnd = s.Z + sgn * (_par.CumH(isCut, nLv) + ext)
        End If
        pts.Add(New Point3d(s.X + s.Nx * oEnd, s.Y + s.Ny * oEnd, zEnd))
        ' 收口到"远平面"：挖方取设计高程以上 600 m（高于全部地面），填方取以下 600 m（低于全部地面）。
        ' 这样实体 = 坡面与远平面之间的帷幕体，与地形体求交/相减即得真实的挖填方，不再受 200 m 延伸片影响。
        Dim zFar As Double = s.Z + sgn * SS3D_FAR_PLANE
        pts.Add(New Point3d(s.X + s.Nx * oEnd, s.Y + s.Ny * oEnd, zFar))
        pts.Add(New Point3d(s.X, s.Y, zFar))
        Return pts
    End Function

    ''' <summary>偏距 o 处的累计坡高（不含方向符号；马道段坡高不变）。</summary>
    Private Function ChainHAt(o As Double, isCut As Boolean, nLv As Integer) As Double
        For j As Integer = 1 To nLv
            Dim oBot As Double = If(j = 1, 0.0, _par.BermO(isCut, j - 1, 1.0))
            Dim oTop As Double = _par.TopO(isCut, j, 1.0)
            Dim zBot As Double = _par.CumH(isCut, j - 1)
            Dim m As Double = _par.MAt(isCut, j)
            If o <= oBot Then Return zBot
            If o <= oTop Then
                If m > 1.0E-9 Then Return zBot + (o - oBot) / m
                Return _par.CumH(isCut, j)
            End If
        Next
        Return _par.CumH(isCut, nLv)
    End Function

    ''' <summary>断面面积：从设计线点沿方向 (dx,dy) 积分 |地面 − 设计坡面| 到坡口偏距处（m²）。</summary>
    Private Function SectionArea(x0 As Double, y0 As Double, z0 As Double, dx As Double, dy As Double,
                                 isCut As Boolean, sgn As Integer, nLv As Integer) As Double
        Dim oToe As Double = ToeOffsetRay(x0, y0, z0, dx, dy, 1.0, isCut, sgn, nLv, Double.MaxValue)
        If Double.IsNaN(oToe) OrElse oToe <= 0.0 Then Return 0.0
        Const AREA_STEP As Double = 0.5
        Dim area As Double = 0.0
        Dim o As Double = 0.0
        Do While o < oToe
            Dim oNext As Double = Math.Min(oToe, o + AREA_STEP)
            Dim gv As Double? = _model.ElevateAtD(x0 + dx * (o + oNext) / 2.0, y0 + dy * (o + oNext) / 2.0)
            If gv.HasValue Then
                Dim zFace As Double = z0 + sgn * ChainHAt((o + oNext) / 2.0, isCut, nLv)
                area += Math.Abs(gv.Value - zFace) * (oNext - o)
            End If
            o = oNext
        Loop
        Return area
    End Function

    ''' <summary>解析法方量：逐单元逐相邻桩号，断面面积 × 间距累加（不经任何 ACIS 运算）。</summary>
    Private Function AnalyticVolumeOf(verts As List(Of Point3d), cumSt As Double(), nodeZ As Double(),
                                      units As List(Of CalUnit), isCut As Boolean, sgn As Integer, nLv As Integer) As Double
        Dim vol As Double = 0.0
        For Each cu As CalUnit In units
            Dim samps As List(Of Sample3D) = SamplesInRange(verts, cumSt, nodeZ, cu.StartStation, cu.EndStation)
            For i As Integer = 0 To samps.Count - 2
                Dim a As Sample3D = samps(i)
                Dim b As Sample3D = samps(i + 1)
                Dim ds As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
                If ds <= 1.0E-9 Then Continue For
                vol += SectionArea(a.X, a.Y, a.Z, a.Nx, a.Ny, isCut, sgn, nLv) * ds
            Next
        Next
        Return vol
    End Function

    ''' <summary>实体序列并块（布尔并）；失败返回 ObjectId.Null，由调用方按分块保留。</summary>
    Private Function UnionSolids(tr As Transaction, ids As List(Of ObjectId)) As ObjectId
        If ids.Count = 0 Then Return ObjectId.Null
        If ids.Count = 1 Then Return ids(0)
        Dim first As ObjectId = ids(0)
        Dim ok As Boolean = True
        For i As Integer = 1 To ids.Count - 1
            Try
                Dim a As Solid3d = DirectCast(tr.GetObject(first, OpenMode.ForWrite), Solid3d)
                Dim b As Solid3d = DirectCast(tr.GetObject(ids(i), OpenMode.ForRead), Solid3d)
                a.BooleanOperation(BooleanOperationType.BoolUnite, b)
                Try
                    b.Erase()
                Catch
                End Try
            Catch
                ok = False
                Exit For
            End Try
        Next
        If ok Then Return first
        Return ObjectId.Null
    End Function

    ''' <summary>实体体积（m³）。</summary>
    Private Function VolumeOf(tr As Transaction, id As ObjectId) As Double
        Try
            Dim s As Solid3d = DirectCast(tr.GetObject(id, OpenMode.ForRead), Solid3d)
            Return Math.Abs(s.MassProperties.Volume)
        Catch
            Return 0.0
        End Try
    End Function

    ''' <summary>设计体与地形体交集体积（m³）：克隆实体求交，不破坏保留的设计体。</summary>
    Private Function IntersectVolumeWithTerrain(tr As Transaction, btr As BlockTableRecord, designId As ObjectId,
                                                terrList As List(Of TerrPrism)) As Double
        Dim total As Double = 0.0
        Dim src As Solid3d
        Try
            src = DirectCast(tr.GetObject(designId, OpenMode.ForRead), Solid3d)
        Catch
            Return 0.0
        End Try
        For Each tp As TerrPrism In terrList
            Dim cid As ObjectId = ObjectId.Null
            Try
                Dim terr As Solid3d = DirectCast(tr.GetObject(tp.Id, OpenMode.ForRead), Solid3d)
                Dim cp As Solid3d = DirectCast(src.Clone(), Solid3d)
                cid = btr.AppendEntity(cp)
                tr.AddNewlyCreatedDBObject(cp, True)
                cp.BooleanOperation(BooleanOperationType.BoolIntersect, terr)
                total += Math.Abs(cp.MassProperties.Volume)
            Catch
            End Try
            If cid.IsValid Then
                Try
                    DirectCast(tr.GetObject(cid, OpenMode.ForWrite), Entity).Erase()
                Catch
                End Try
            End If
        Next
        Return total
    End Function

End Class



