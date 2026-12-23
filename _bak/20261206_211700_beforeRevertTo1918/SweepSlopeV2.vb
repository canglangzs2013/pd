Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Globalization
Imports System.Linq
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfpsw2  改良射线法放坡（凹点竖直平面裁剪版）。
''' 与 wfpsw 的关系：主流程整体复制自 wfpsw，wfpsw 本身一行未改；本命令只在两处不同：
'''   ① 不再调用 ProcessChineCorners（删除凹角 (m-n) 变号求交 S1/S2 那一套）；
'''   ② 断面链算完后，按每个凹点的竖直平面裁剪：所有法向射线（三维射线）若穿过该凹点平面，
'''     则在该交点断开，射线终点=断开点；该断面的 nodes 同步截断——断开点之后的马道点/边坡点/坡口点全部舍弃，
'''     该断面不再记录坡口点（Tail=Clip、DayIdx=-1、RayEnd=交点），坡口折线跳过它。
''' 凹点/凸点的射线性质一律为「角度射线」，桩号性质分别为「凹点」/「凸点」（沿用 wfpsw 的 BuildRaysDt）。
''' 凸点（扇形）算法与 wfpsw 完全一致。
''' </summary>
Partial Public Class Command_SweepSlope

    <CommandMethod("wfpsw2")>
    Public Sub DrawSweepSlopeV2()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "沿设计纵线放坡·改良射线法 wfpsw2")
        Try
            ' 0. 凹角固定采用锥角 chine（不再提示用户选择）
            _chineCorners.Clear()
            _miterCorners.Clear()

            ' 1. 设计纵线：命令入口第一步就是选它（放坡基准线，须已用 HW_slope 设过各节点设计高程）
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
            Dim totalSt As Double = 0.0
            For i As Integer = 0 To verts.Count - 2
                totalSt += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
            Next
            ed.WriteMessage(vbLf & prefix_name & "已选择设计纵线：节点 " & verts.Count & " 个，桩号 0 ~ " &
                            StationHelper.FormatStation(CDec(totalSt)) & "，正在校验节点设计高程……")

            ' 2. 校验纵线有效性：读设计纵线 XData（命令 HW_slope 写入的「节点编号+节点设计高程」），
            '    无扩展数据 / 程序名不符 / 高程数量与当前节点数不一致（增删过节点未重设）/ 编号不完整，
            '    均弹窗提示先设置设计高程后终止——校验不过不弹参数窗口，避免用户白填一遍参数。
            Dim nodeZ(verts.Count - 1) As Double
            Dim zErr As String = ""
            If Not Command_HwSlope.TryReadNodeZ(db, lineId, verts.Count, nodeZ, zErr) Then
                System.Windows.Forms.MessageBox.Show(
                    zErr & vbCrLf & vbCrLf &
                    "所选设计纵线无效。请先运行命令 " & Command_HwSlope.XDATA_APP &
                    " 重新设置该纵线各节点的设计高程，再运行本命令。",
                    "沿设计纵线放坡 - 设计纵线无效", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning)
                ed.WriteMessage(vbLf & prefix_name & zErr & "请先运行 " & Command_HwSlope.XDATA_APP &
                                " 设置设计纵线的设计高程。")
                Return
            End If
            ed.WriteMessage(vbLf & prefix_name & "设计纵线有效：节点 " & verts.Count &
                            " 个，设计高程 " & nodeZ.Min().ToString("0.###", CultureInfo.InvariantCulture) &
                            " ~ " & nodeZ.Max().ToString("0.###", CultureInfo.InvariantCulture) & "。")

            ' 2.5 放坡方向：相对设计纵线前进方向的单侧放坡，回车默认右侧，输入 N 取左侧。
            '     放在纵线校验通过之后、参数窗口之前——校验不过不问方向，避免无效提问。
            Dim rightSide As Boolean = PromptHelper.GetBinaryChoice(ed, "放坡方向（相对设计纵线前进方向）", "右侧", "左侧")
            _sideLeft = Not rightSide
            Dim side As String = If(rightSide, "右侧", "左侧")
            ed.WriteMessage(vbLf & prefix_name & "放坡方向：" & side & "（相对设计纵线前进方向）。")

            ' 3. 放坡参数窗口：纵线校验通过后弹出，用户可修改/保存/导入参数。
            '    窗口初始化时优先采用内存参数，其次图纸目录 json，无则载入内置默认；
            '    点「确定」后本次计算全程使用这套 dt_slope_W / dt_slope_T，点取消则不计算。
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
                If f.BoundOk Then
                    ed.WriteMessage(vbLf & prefix_name & "放坡参数已绑定到所选设计纵线。")
                End If
            End Using
            _par = par
            ed.WriteMessage(vbLf & prefix_name & "放坡参数：挖方" & If(_par.DoCut, " " & _par.CountOf(True) & " 级", "不参与") &
                            "，填方" & If(_par.DoFill, " " & _par.CountOf(False) & " 级", "不参与") & "。")

            ' 4. 地形数模（图纸目录自动定位 / 无则提示选择 / 失败重选）
            Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
            If model Is Nothing Then
                ed.WriteMessage(vbLf & prefix_name & "未载入地形数模，命令退出。")
                Return
            End If
            _model = model

            ' 4.5 建 dt_design_line（设计纵线节点表）：id/节点标号/节点x/节点y/地形z（数模查询）/
            '     设计高程z/折点类型（凸点/凹点/空）——后续射线起点等按桩号从本表插值查询。
            BuildDesignLineTable(verts, nodeZ)

            ' 选择完成后、正式计算前提示（刷新屏幕，避免长时间剖切计算期间用户误以为卡死）
            ed.WriteMessage(vbLf & prefix_name & "正在沿设计纵线剖切计算，请稍等。。。")
            Application.UpdateScreen()

            ' 5. 填挖交界零点 + dt_slope_group：零点按 DesignZ-GroundZ 变号插值；
            '    零点若正落在平面转折点（凸点/凹点）上则弹窗提示并终止（保证桩号性质四类互斥、不重叠）。
            Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(verts, nodeZ)
            Dim badZero As Double = FirstZeroOnTurn(verts, zeros, _sideLeft)
            If Not Double.IsNaN(badZero) Then
                System.Windows.Forms.MessageBox.Show(
                    "检测到填挖交界零点落在设计纵线的平面转折点（凸点或凹点）上，桩号 " &
                    StationHelper.FormatStation(CDec(badZero)) & "。" & vbCrLf & vbCrLf &
                    "该处桩号无法唯一确定性质（零点 / 凸点 / 凹点重叠），请先调整设计纵线或设计高程，再重新运行。",
                    "沿设计纵线放坡 - 桩号性质冲突", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning)
                ed.WriteMessage(vbLf & prefix_name & "零点落在转折点上（" &
                                StationHelper.FormatStation(CDec(badZero)) & "），命令终止。")
                Return
            End If
            _groups = BuildSlopeGroups(verts, nodeZ, zeros)

            ' 6. 射线 dt：6.1 先插入零点射线；6.2~6.4 再布法向射线（距已有射线不足 0.5m 者不插）与
            '    凹点截断射线 AJ/凸点扇形角度射线（锥角模式则布 T1/TJ/后组虚拟/T2）；
            '    4.6 统一按桩号升序、同桩号按射线编号升序排序，并校验主键 (桩号, 射线编号) 唯一（重复即提示并终止）。
            _raysDt = New List(Of SlopeRay)()
            _secByRay.Clear()
            InsertZeroPointRays(zeros, _raysDt)
            BuildRaysDt(verts, nodeZ, _raysDt)
            SortRaysDt(_raysDt)

            ' 6.5 改良版删除凹角 (m-n) 变号求交（不调用 ProcessChineCorners）：
            '     凹点只保留 1 条截断射线 AJ（方向=真/视倾角公式），相邻法向射线不再靠插 S1/S2 收口，
            '     改由第 7 步"凹点竖直截断平面裁剪 + A1/A2 临界补插 + AJ 临时放坡"处理；凸点锥坡（ConvexMiter）
            '     走虚拟射线法：T1/TJ/T2 起始射线 + 前后组各 0.5m 间距虚拟平行射线在 BuildRaysDt 阶段已布好
            '     并预计算断面，TJ 的终点与马道点/边坡点在 ComputeSections 的凸点阶段统一计算。
            SortRaysDt(_raysDt)

            ' 7. 断面链计算：按射线 dt 桩号逐条遍历，只计算"是否已计算=N"的射线；零点射线不计算（长度已为 0）。
            Dim secs As List(Of SlopeSection) = ComputeSections()
            If secs.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "有效断面不足，命令退出。")
                Return
            End If

            ' 7.5 凹点竖直截断平面裁剪（改良核心）：每个凹点定义一个经过凹点、垂直 XY 平面的竖直平面，
            '     平面内即该凹点的截断射线 AJ（方向=真/视倾角公式，两侧坡率相等时即角平分线）。
            '     所有法向射线若与该平面相交（交点位于射线长度内、且在 AJ 正方向），就在交点断开：
            '     射线终点=断开点；断面 nodes 截断到交点，断开点之后的马道点/边坡点/坡口点全部舍弃，
            '     该断面不再记录坡口点。
            Dim clipCnt As Integer = ClipNormalRaysByConcavePlanes(secs)
            If clipCnt > 0 Then
                ed.WriteMessage(vbLf & prefix_name & "凹点平面裁剪：截断法向射线 " & clipCnt & " 条。")
            End If

            ' 5b. 断面链序 = 射线 dt 顺序；边坡段号按 dt_slope_group 的桩号区间分配；
            '     再补插临界断面/零点断面（马道补插断面同步以「法向射线（马道补插）」写入射线 dt 并重排），
            '     最后重排链序
            For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
            AssignGroups(secs)
            InsertInterpolatedSections(secs)
            InsertZeroPointSections(secs, zeros)
            AssignGroups(secs)
            For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
            ' 诊断：导出凸点处断面连线数据（临时，定位梳齿状特征线问题）
            If _miterCorners.Count > 0 Then DumpMiterDebug(secs)

            ' 8. 立面图左下角（交互在事务外）；同时求立面框尺寸，供工程量表自动排到图右侧
            Dim minElev As Double = Double.MaxValue
            Dim maxElev As Double = Double.MinValue
            Dim maxStation As Double = 0.0
            For Each s As SlopeSection In secs
                minElev = Math.Min(minElev, s.DesignZ)
                maxElev = Math.Max(maxElev, s.DesignZ)
                If Not Double.IsNaN(s.GroundZ) Then
                    minElev = Math.Min(minElev, s.GroundZ)
                    maxElev = Math.Max(maxElev, s.GroundZ)
                End If
                For Each n As SecNode In s.Nodes
                    minElev = Math.Min(minElev, n.Z)
                    maxElev = Math.Max(maxElev, n.Z)
                Next
                maxStation = Math.Max(maxStation, s.Station)
            Next
            Dim ox As Double, oy As Double
            If Not PromptHelper.GetLowerLeft(ed, "请点取立面图左下角位置（回车默认原坐标）: ", 0, minElev, ox, oy) Then Return

            ' 9. 绘图：平面、立面
            '    立面图坐标映射（SectionPlotter）：图面 y = oy + 高程，图框顶 = oy + maxElev + 上下各 10% 留白
            Dim rangeY As Double = If(maxElev > minElev, maxElev - minElev, 0.0)
            Dim padY As Double = If(rangeY > 1.0E-9, rangeY * 0.10, 1.0)
            ' 工程量表位置：顶部与立面框顶对齐、贴在立面右侧 8m（单列，紧邻立面图）
            Dim tblAnchor As New Point3d(ox + maxStation + 8.0, oy + maxElev + padY, 0)
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                DrawPlan(tr, db, btr, secs)
                DrawElevation(tr, db, btr, secs, ox, oy)
                ' 工程量：唯一算法（两曲面叠合法），随立面图一并出表，不再询问用户
                DrawQuantityLayout(tr, db, btr, secs, tblAnchor)
                tr.Commit()
            End Using

            ' 10. 不再自动生成 json：放坡参数由参数窗口的「保存」按钮写入（默认「放坡设置参数.json」）。

            ' 11. 缓存供 hsec / wfp3d 复用（同时平铺全局节点表 dt_nodes）
            RememberCache(secs, db)
            ed.WriteMessage(vbLf & prefix_name & CheckTableSync(secs))

            Dim cutCnt As Integer = Enumerable.Count(secs, Function(s) s.IsCut)
            Dim fillCnt As Integer = Enumerable.Count(secs, Function(s) s.IsFill)
            ' 出图后只做基本提示（详细统计不再刷屏）
            ed.WriteMessage(vbLf & prefix_name & "放坡出图完成：断面 " & secs.Count &
                            "（挖方 " & cutCnt & "，填方 " & fillCnt & "），平面图、立面图与工程量表（立面右侧）已绘制。")

            ' 射线跑出 TIN 覆盖的断面不做高程延拓，仅在命令栏提示用户核对地形范围
            Dim missed As New List(Of SlopeSection)()
            For Each s As SlopeSection In secs
                If s.OutOfTin Then missed.Add(s)
            Next
            If missed.Count > 0 Then
                Dim st As String = ""
                For i As Integer = 0 To Math.Min(missed.Count, 12) - 1
                    st &= "K" & J(missed(i).Station) & " "
                Next
                If missed.Count > 12 Then st &= "…"
                ed.WriteMessage(vbLf & prefix_name & "提示：" & missed.Count &
                                " 个断面射线超出地形(TIN)范围、坡口未闭口（未做高程延拓），请核对地形覆盖：" & st)
            End If

        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "沿设计纵线放坡出错：" & ex.Message)
            Try
                IO.File.AppendAllText(IO.Path.Combine(IO.Path.GetTempPath(), "wfpsw_error.log"),
                                      DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "  " & ex.ToString() & vbCrLf)
            Catch
            End Try
        End Try
    End Sub

    ''' <summary>
    ''' 凹点竖直截断平面裁剪：每个凹点定义一个经过凹点、垂直于 XY 平面的竖直平面，平面内即该凹点的截断射线 AJ
    ''' （方向=真/视倾角公式，两侧坡率相等时即角平分线）。
    ''' 所有法向射线断面依次与该平面求交：交点 t0 落在射线长度内、且在 AJ 正方向时，即在该处断开——
    ''' nodes 截断到交点之前（断开点之后的马道点/边坡点/坡口点全部舍弃），Tail=Clip、DayIdx=-1、
    ''' ToeR/RawToeR 清空（不再记录坡口点）、RayEnd=交点；射线终点同步为交点并改性质为「法向射线（无坡口点）」。
    ''' 返回被截断的断面条数。凸点（扇形断面）不参与裁剪。
    ''' </summary>
    Private Function ClipNormalRaysByConcavePlanes(secs As List(Of SlopeSection)) As Integer
        If _chineCorners.Count = 0 Then Return 0
        Dim cnt As Integer = 0
        For Each c As ChineCorner In _chineCorners
            For Each s As SlopeSection In secs
                If s.Kind <> SectionKindE.Normal Then Continue For
                If s.Nodes.Count < 2 Then Continue For
                Dim den As Double = s.DirX * c.BisY - s.DirY * c.BisX
                If Math.Abs(den) < Eps Then Continue For
                Dim wx As Double = c.Vx - s.X, wy As Double = c.Vy - s.Y
                Dim t0 As Double = (wx * c.BisY - wy * c.BisX) / den
                If t0 <= Eps Then Continue For
                Dim rLen As Double = If(Not Double.IsNaN(s.RawToeR) AndAlso s.RawToeR > Eps, s.RawToeR, NodesMaxOffset(s))
                If Double.IsNaN(rLen) OrElse t0 >= rLen - Eps Then Continue For
                Dim px As Double = s.X + s.DirX * t0
                Dim py As Double = s.Y + s.DirY * t0
                Dim u As Double = (px - c.Vx) * c.BisX + (py - c.Vy) * c.BisY
                If u < -Eps Then Continue For
                TruncateToBisector(s, c)
                cnt += 1
                Dim r As SlopeRay = s.RayRef
                If r IsNot Nothing Then
                    r.Ex = s.RayEndX
                    r.Ey = s.RayEndY
                    If _model IsNot Nothing Then
                        Dim gz As Double? = _model.ElevateAtD(r.Ex, r.Ey, False)
                        r.Ez = If(gz.HasValue, gz.Value, Double.NaN)
                    End If
                    Dim dx2 As Double = (r.Ex - r.Sx) ^ 2 + (r.Ey - r.Sy) ^ 2
                    r.Len_2d = Math.Sqrt(dx2)
                    Dim dz As Double = If(Double.IsNaN(r.Ez), 0.0, r.Ez - r.Sz)
                    r.Len_3d = Math.Sqrt(dx2 + dz * dz)
                    ' 射线性质改为「法向射线（无坡口点）」：终点是凹点截断平面上的断开点，不是坡口点，
                    ' 坡口折线与出图统计都不再把它当作坡口点；仅普通法向射线才重标——
                    ' 凹点截断射线 AJ / 凸点截断射线 TJ / A1/A2 临界射线保持原性质。
                    If r.Kind = RK_NORMAL Then r.Kind = RK_NO_TOE
                    r.Computed = True
                End If
            Next
        Next
        Return cnt
    End Function

    ''' <summary>断面链节点的最大偏距（没算出坡口时作为射线长度兜底）。</summary>
    Private Shared Function NodesMaxOffset(s As SlopeSection) As Double
        Dim m As Double = Double.NaN
        For Each n As SecNode In s.Nodes
            Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
            If Double.IsNaN(m) OrElse o > m Then m = o
        Next
        Return m
    End Function

End Class
