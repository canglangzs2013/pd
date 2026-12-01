Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports System.Text
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfpsw  扫掠放坡（挖填均处理，射线法，交接文档 v3 落地）。
''' 选择设计纵线，节点设计高程 TEST 自动取地形 +15m（填方工况）；沿用户指定方向放坡，挖方与填方朝同一法向。
''' 放坡起点即设计纵线本身（已取消偏移）：断面沿法向逐级与地面求交（射线法，非曲面求交）。
''' 挖方参数：每级高 8m、坡比 1:0.75、马道 2m；填方参数：每级高 10m、坡比 1:1、马道 2m；均三级，
''' 末级未到地面则按末级坡度继续延伸到地面（此时末级坡顶为中间折点，平面坡顶线不绘制该点，挖填均然）；
''' 挖填切换处各自独立成段，坡口/马道/边坡线按段重新起线；
''' 射线 dt 列序：桩号/起点x/起点y/长度/终点x/终点y/方向/填挖性质/射线性质/射线编号。沿设计纵线按步长准备全部
''' 普通/凹角/凸角射线并标注挖填性质与编号（凸角同桩号角度射线从 0 起算），插入全部射线后再计算
''' DesignZ-GroundZ=0 的填挖交界零点，以"零点"射线加入 dt 作为起坡点记录（步长未覆盖处）；挖填边坡均适用。
''' 填挖交界处：某段最后一个法向射线之后紧跟零点射线时，平面各级坡顶线也延伸到该零点（设计线点），
''' 与坡口线一致在起坡/收坡处接触设计纵线（纯绘图层端点延伸，不动断面节点链/射线 dt）。
''' 填方的射线/坡口线/马道线/边坡线用青色（ACI 4），挖方保持各图层默认色。
''' 凹角固定采用锥角 chine（不再提供圆弧过渡方式，也不再提示用户选择）：凹点只插入一条角平分线"角度射线断面"
'''   （假定长 200m 正常放坡），凹点不布法向射线；两侧常规法向射线按放坡规则求坡口/马道/边坡点，
'''   坡口线与角度射线的交点由 (m-n) 变号（或差为零）桩号插值求得（S1/D1、S2/D2，S1/S2 作为普通法向射线
'''   并入射线 dt），角度射线终点取凹点到 D1/D2 距离较大者；S1~S2 之间（不含角度射线）的断面只保留边坡点/
'''   马道点、不记坡口点，其射线画到与角度射线的交点；平面/立面坡口线均跳过无坡口点断面续接。
'''   角度射线的放坡参数不能照搬法向断面：级高不变，水平量（每级水平投影 mh、马道宽）按 1/cos(δ/2) 拉长
'''   （δ=前后段设计纵线偏转角），故角度射线上同样能算出各级坡顶/马道点，且与两侧偏距线在凹角处斜接对齐。
''' 射线均为二维属性，统一存入射线 dt 并按桩号升序、同桩号按射线编号升序排列（任何加入射线后都重排）。
''' 凸角外楔角扇形断面的射线数按最大角度间隔 5° 自适应（无需用户设置），
''' 并以 2~36 条内置上下限兜底，避免极小程序角射线过少、异常转角断面爆炸。
''' 特征线按(偏距,高程)标签法提取；立面图复用 SectionPlotter；
''' JSON 与图纸同文件夹同名。hsec 点取桩号出单张横断面。
''' </summary>
Public Class Command_SweepSlope

    ' ===== 图层（HW_模块_对象） =====
    Private Const LAYER_TOE As String = "HW_扫掠放坡_坡口线"
    Private Const LAYER_TOP As String = "HW_扫掠放坡_坡顶线"
    Private Const LAYER_BERME As String = "HW_扫掠放坡_马道线"
    Private Const LAYER_DESIGN As String = "HW_扫掠放坡_设计线"
    Private Const LAYER_GROUND As String = "HW_扫掠放坡_地面线"
    Private Const LAYER_RAY As String = "HW_扫掠放坡_断面射线"

    ' 平面特征线标签（易懂中文，与图层名呼应）：设计线/坡口线/坡顶线{k}/马道线{k}
    Private Const TAG_DESIGN As String = "设计线"
    Private Const TAG_DAYLIGHT As String = "坡口线"
    Private Const TAG_TOP As String = "坡顶线"
    Private Const TAG_BERME As String = "马道线"

    ' ===== 内置放坡参数（交接文档 v3 §8）：挖填各自独立 =====
    ' 挖方：每级高 8m、坡比 1:0.75、马道 2m
    Private Const SLOPE_M As Double = 0.75
    Private Const STEP_H As Double = 8.0
    ' 填方：每级高 10m、坡比 1:1、马道 2m
    Private Const SLOPE_M_FILL As Double = 1.0
    Private Const STEP_H_FILL As Double = 10.0
    ' 马道宽度挖填相同
    Private Const BERME_W As Double = 2.0
    Private Const MAX_LEVELS As Integer = 3
    ''' <summary>内置级别走完后，按最后一级坡度继续外放的最大虚拟级数（防死循环；200×10=2000m 高差）。</summary>
    Private Const MAX_EXT_LEVELS As Integer = 200
    Private Const MAX_TOTAL_LEVELS As Integer = MAX_LEVELS + MAX_EXT_LEVELS
    ''' <summary>挖填均处理：挖方 SlopeSign=+1、填方 SlopeSign=-1，朝同一法向分别外升/外降放坡。</summary>
    Private Const PROCESS_FILL As Boolean = True
    Private Const SAMPLE_STEP As Double = 0.5
    ''' <summary>填方要素（射线/坡口线/马道线/边坡线）颜色 ACI：青色=4；挖方保持图层默认色。</summary>
    Private Const FILL_ACI As Short = 4
    ''' <summary>chine 模式角度射线假定的初始长度（m）：先按此放坡，终点随后取凹点到 D1/D2 距离较大者。</summary>
    Private Const CHINE_RAY_LEN As Double = 200.0
    ''' <summary>
    ''' 凹角角度射线水平拉长系数 1/cos(δ/2) 的 cos 下限（偏转角 δ 接近 180° 折返时的限幅）。
    ''' 取 cos(85°)，即拉长系数最大约 11.5，防止锐折返导致射线无限拉长。
    ''' </summary>
    Private Const CHINE_MIN_COS As Double = 0.08715574274765817
    ''' <summary>
    ''' 凸角外楔角扇形断面的射线数按此最大角度间隔（度）自适应确定，间隔越小射线越密；用户无需设置。
    ''' 转角小于该值时至少保留 1 条分段射线，避免尖角处无断面。
    ''' </summary>
    Private Const MAX_FAN_ANGLE_DEG As Double = 5.0
    Private Shared ReadOnly MAX_FAN_ANGLE As Double = MAX_FAN_ANGLE_DEG * Math.PI / 180.0
    ''' <summary>
    ''' 射线数兜底上下限：角度间隔算出的数量再钳制到该区间。
    ''' 下限 MIN_FAN_RAYS 保证极小程序角也有足够断面（不会只靠 1 条射线勉强收口）；
    ''' 上限 MAX_FAN_RAYS=180°/5° 防御异常转角造成断面爆炸，正常转角下不会触发。
    ''' 两者均为内置常量，不暴露给用户设置。
    ''' </summary>
    Private Const MIN_FAN_RAYS As Integer = 2
    Private Const MAX_FAN_RAYS As Integer = 36
    ''' <summary>所有绘制多段线的全局宽度（图纸单位）。</summary>
    Private Const GLOBAL_WIDTH As Double = 0.1
    Private Const MARCH_N As Integer = 48
    Private Const BISECT_N As Integer = 24
    Private Const OFFSET_RANGE As Double = 30.0
    Private Const OFFSET_STEP As Double = 1.0
    Private Const DESIGN_RISE As Double = 15.0
    Private Const TOL_O As Double = 0.05
    Private Const TOL_Z As Double = 0.01
    Private Const Eps As Double = 1.0E-9

    ' ===== 实例状态 =====
    Private _model As TerrainModel
    ''' <summary>各凹角的参数：顶点、角平分线方向、角度射线断面，供 ProcessChineCorners 求交裁剪。</summary>
    Private _chineCorners As New List(Of ChineCorner)()

    ' ===== hsec 跨命令缓存 =====
    Private Shared _cacheModel As TerrainModel
    Private Shared _cacheSecs As List(Of SlopeSection)

    ''' <summary>断面节点：从设计线基点沿断面方向逐级外放的点。</summary>
    Private Class SecNode
        Public X, Y, Z As Double
        Public Sub New(x As Double, y As Double, z As Double)
            Me.X = x : Me.Y = y : Me.Z = z
        End Sub
    End Class

    ''' <summary>chine 模式一个凹角的参数：顶点、角平分线单位方向、角度射线断面。</summary>
    Private Class ChineCorner
        Public Vx, Vy As Double
        Public BisX, BisY As Double
        ''' <summary>前后段设计纵线偏转角（弧度，0=直行、π=折返）。</summary>
        Public Deflect As Double = 0.0
        ''' <summary>角度射线水平拉长系数 = 1/cos(偏转角/2)：级高不变、各级特征偏距沿角平分线按此拉长。</summary>
        Public Stretch As Double = 1.0
        Public RaySec As SlopeSection
    End Class

    ''' <summary>
    ''' 射线 dt 的一行（二维属性，无标高），列序：桩号 / 起点x / 起点y / 长度 / 终点x / 终点y /
    ''' 方向 / 填挖性质 / 射线性质 / 射线编号。
    ''' 终点=坡口点 xy 投影（常规断面）或与角度射线的交点（chine 区间断面）或凹点到 D1/D2 距离较大者（角度射线）；
    ''' 填挖交界零点射线长度 0（起点=终点=设计纵线上的零点位置），填挖性质记为"零点"。
    ''' </summary>
    Private Class SlopeRay
        Public Station As Double
        Public Sx As Double, Sy As Double
        Public Len As Double
        Public Ex As Double, Ey As Double
        Public DirX As Double, DirY As Double
        ''' <summary>填挖性质：挖方 / 填方 / 零点（填挖交界）。</summary>
        Public CutFill As String = "零点"
        ''' <summary>射线性质：角度射线（凸角扇形/凹角角平分线）/ 法向射线（常规断面）。</summary>
        Public Kind As String = "法向射线"
        ''' <summary>射线编号：同一凸点处多根角度射线从 0 起算，其余射线为 0；同桩号按此编号升序排列。</summary>
        Public RayNo As Integer = 0
    End Class

    ''' <summary>全部断面射线（按桩号升序），供平面绘图与后续计算从头至尾遍历。</summary>
    Private _raysDt As List(Of SlopeRay)

    ''' <summary>填挖交界零点：DesignZ-GroundZ=0 的设计纵线点，坡口偏距为 0（坡口点即设计线点）。</summary>
    Private Class ZeroPointInfo
        Public Station As Double
        Public X As Double, Y As Double
        Public DirX As Double, DirY As Double
        Public DesignZ As Double
    End Class

    ''' <summary>一个放坡断面（常规/锥面放射/凸角扇形）。Order 为链序，连线专用，不用桩号。</summary>
    Private Class SlopeSection
        Public X, Y, DesignZ, GroundZ, Station, DirX, DirY As Double
        Public Order As Integer
        ''' <summary>所属边坡段编号：连续同类型（挖/填）断面为一段，类型切换即开启新段；特征线按段独立成线。</summary>
        Public GroupId As Integer = 0
        ''' <summary>
        ''' 水平拉长系数（只作用于断面方向的水平量：每级水平投影 mh、马道宽 BERME_W；级高不变）。
        ''' 常规断面/凸角扇形 = 1.0；凹角角度射线 = 1/cos(δ/2)（δ=前后段偏转角），
        ''' 因为角平分线上偏距 d 处的点到两侧设计线的垂距 r = d·cos(δ/2)，而坡面高程只由垂距决定。
        ''' </summary>
        Public Scale As Double = 1.0
        Public IsFan, IsVertex As Boolean
        ''' <summary>chine 模式凹角顶点沿角平分线的"角度射线断面"（正常放坡到坡口；裁剪时不裁自身）。</summary>
        Public IsChineRay As Boolean = False
        Public Nodes As New List(Of SecNode)()
        Public DayIdx As Integer = -1
        Public Tail As String = ""
        ''' <summary>断面射线是否跑出 TIN 覆盖范围（无地面高程）而未闭口，供命令栏提示用户。</summary>
        Public OutOfTin As Boolean = False
        Public ToeR As Double = Double.NaN
        Public ToeZ As Double = Double.NaN
        ''' <summary>放坡命中地面的原始坡口偏距（不受 chine 裁剪清除），末端口 = (X+DirX·RawToeR, Y+DirY·RawToeR) 即坡口点 xy 投影，供射线绘制用。</summary>
        Public RawToeR As Double = Double.NaN
        ''' <summary>平面射线记录的终点坐标：chine 区间断面=与角度射线的交点，角度射线=凹点到 D1/D2 距离较大者；未记录时回退 RawToeR 投影。</summary>
        Public RayEndX As Double = Double.NaN
        Public RayEndY As Double = Double.NaN
        ''' <summary>放坡方向：挖方 +1（高程逐级外升）、填方 -1（高程逐级外降）；命中判据 sgn*(z坡-z地)>=0。</summary>
        Public SlopeSign As Integer = 1
        ''' <summary>填挖交界零点断面的强制性质：+1=挖、-1=填、0=按设计/地面高程判断。零点处 DesignZ≈GroundZ 无法靠高程判，用它锁定所属段性质。</summary>
        Public ForceCutFill As Integer = 0
        ''' <summary>填挖交界零点断面：坡口偏距 0（坡口点=设计线点），仅用于让坡口线/坡口高程线延伸到零点。</summary>
        Public IsZeroPoint As Boolean = False
        Public ReadOnly Property IsCut As Boolean
            Get
                If ForceCutFill <> 0 Then Return ForceCutFill > 0
                Return Not Double.IsNaN(GroundZ) AndAlso DesignZ < GroundZ - Eps
            End Get
        End Property
        Public ReadOnly Property IsFill As Boolean
            Get
                If ForceCutFill <> 0 Then Return ForceCutFill < 0
                Return Not Double.IsNaN(GroundZ) AndAlso DesignZ > GroundZ + Eps
            End Get
        End Property
    End Class

    <CommandMethod("wfpsw")>
    Public Sub DrawSweepSlope()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "扫掠放坡(挖方) wfpsw")
        Try
            ' 0. 凹角固定采用锥角 chine（不再提示用户选择）
            _chineCorners.Clear()

            ' 1. 地形数模（图纸目录自动定位 / 无则提示选择 / 失败重选）
            Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
            If model Is Nothing Then Return
            _model = model

            ' 2. 设计纵线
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

            ' 选择完成后、正式计算前提示（刷新屏幕，避免长时间剖切计算期间用户误以为卡死）
            ed.WriteMessage(vbLf & prefix_name & "正在剖切计算，请稍等。。。")
            Application.UpdateScreen()

            ' 3. 节点设计高程（TEST：地形 +15m，用于测试填方工况下凸凹角算法）
            Dim nodeZ(verts.Count - 1) As Double
            For i As Integer = 0 To verts.Count - 1
                Dim g As Decimal? = model.ElevateAt(CDec(verts(i).X), CDec(verts(i).Y))
                nodeZ(i) = If(g.HasValue, CDbl(g.Value), verts(i).Z) + DESIGN_RISE
            Next

            ' 4. 按链序生成断面（含凹角角度射线 / 凸角扇形），并按挖/填类型划分为独立边坡段
            Dim secs As List(Of SlopeSection) = BuildChain(verts, nodeZ)
            AssignGroups(secs)
            ' 4b. 桩号插值：坡口偏距跨越各级坡顶/马道偏距处补临界断面，使特征线与坡口线端点相接
            InsertInterpolatedSections(secs)
            ' 4c. chine 凹角处理：(m-n) 变号/零值插值求 S1/S2 与 D1/D2，角度射线取较大者，区间断面截断到交点
            ProcessChineCorners(secs)
            ' 4d. 填挖交界零点：计算 DesignZ-GroundZ=0 的位置，插坡口偏距 0 断面使坡口线延伸到设计线，
            '     重新分组后准备射线 dt：先插零点射线，再插断面射线（法向射线起点桩号与零点重合者不重复插入），
            '     统一按桩号/射线编号升序排列
            Dim zeros As List(Of ZeroPointInfo) = FindZeroPoints(verts, nodeZ)
            InsertZeroPointSections(secs, zeros)
            AssignGroups(secs)
            _raysDt = New List(Of SlopeRay)()
            InsertZeroPointRays(zeros, _raysDt)
            BuildRaysDt(secs, _raysDt)
            If secs.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "有效断面不足，命令退出。")
                Return
            End If

            ' 5. 立面图左下角（交互在事务外）
            Dim minElev As Double = Double.MaxValue
            For Each s As SlopeSection In secs
                minElev = Math.Min(minElev, s.DesignZ)
                If Not Double.IsNaN(s.GroundZ) Then minElev = Math.Min(minElev, s.GroundZ)
                For Each n As SecNode In s.Nodes : minElev = Math.Min(minElev, n.Z) : Next
            Next
            Dim ox As Double, oy As Double
            If Not PromptHelper.GetLowerLeft(ed, "请点取立面图左下角位置（回车默认原坐标）: ", 0, minElev, ox, oy) Then Return

            ' 6. 绘图
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                DrawPlan(tr, db, btr, secs)
                DrawElevation(tr, db, btr, secs, ox, oy)
                tr.Commit()
            End Using

            ' 7. JSON
            Dim jsonPath As String = SaveJson(db, verts, nodeZ, secs.Count)

            ' 8. 缓存供 hsec
            _cacheModel = model : _cacheSecs = secs

            Dim dayCnt As Integer = Enumerable.Count(secs, Function(s) s.DayIdx >= 0)
            Dim cutCnt As Integer = Enumerable.Count(secs, Function(s) s.IsCut)
            Dim fillCnt As Integer = Enumerable.Count(secs, Function(s) s.IsFill)
            ed.WriteMessage(vbLf & prefix_name & "扫掠放坡完成：断面 " & secs.Count &
                            "（挖方 " & cutCnt & "，填方 " & fillCnt & "，坡口命中 " & dayCnt &
                            "）；挖方 8m/1:0.75、填方 10m/1:1，均三级至地面，凹角锥角(chine)、角部射线间隔≤" &
                            MAX_FAN_ANGLE_DEG.ToString("0.#", CultureInfo.InvariantCulture) & "°自适应。")
            ed.WriteMessage(vbLf & prefix_name & "纵线与参数已保存：" & jsonPath)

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
            ed.WriteMessage(vbLf & prefix_name & "扫掠放坡出错：" & ex.Message)
            Try
                IO.File.AppendAllText(IO.Path.Combine(IO.Path.GetTempPath(), "wfpsw_error.log"),
                                      DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "  " & ex.ToString() & vbCrLf)
            Catch
            End Try
        End Try
    End Sub

    ''' <summary>hsec：wfpsw 完成后点取纵线上一点，按最近断面出单张横断面（复用 SectionPlotter）。</summary>
    <CommandMethod("hsec")>
    Public Sub DrawSingleSection()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        If _cacheSecs Is Nothing OrElse _cacheSecs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "未找到放坡计算结果，请先运行 wfpsw。")
            Return
        End If
        Try
            Dim s As SlopeSection = Nothing
            Do
                Dim pt As Point3d
                If Not PromptHelper.GetPointRequired(ed, "请在设计纵线上点取桩号位置: ", pt) Then Return
                If IsTurnPointAt(pt, _cacheSecs) Then
                    ed.WriteMessage(vbLf & prefix_name & "该桩号为平面转折点（凸点或凹点），不能绘制横断面，请重新选择。")
                    Continue Do
                End If
                s = Nearest(pt, _cacheSecs)
                Exit Do
            Loop
            If s.Nodes.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "该断面无有效坡面（填方未启用或无数模覆盖），无法绘制横断面。")
                Return
            End If
            ed.WriteMessage(vbLf & prefix_name & "所选桩号 " & StationHelper.FormatStation(CDec(s.Station)))

            ' 地面线：沿法向左右展开，x 平移 OFFSET_RANGE 使断面图自 0 起。
            ' 放坡侧（法向正方向）须越过坡口交地点外 10m；非放坡侧保持 OFFSET_RANGE。
            Dim toeOffset As Double = If(Not Double.IsNaN(s.RawToeR), s.RawToeR,
                                         If(Not Double.IsNaN(s.ToeR), s.ToeR, Double.NaN))
            Dim posLimit As Double = OFFSET_RANGE
            If Not Double.IsNaN(toeOffset) Then posLimit = Math.Max(OFFSET_RANGE, toeOffset + 10.0)
            Dim ground As New List(Of SectionPlotter.ProfilePoint)()
            Dim d As Double = -OFFSET_RANGE
            Do While d <= posLimit + Eps
                Dim g As Decimal? = _cacheModel.ElevateAt(CDec(s.X + s.DirX * d), CDec(s.Y + s.DirY * d))
                If g.HasValue Then ground.Add(New SectionPlotter.ProfilePoint(CDec(d + OFFSET_RANGE), g.Value))
                d += OFFSET_STEP
            Loop
            ' 理论轮廓：断面节点链（设计线→各级坡顶/马道→坡口）
            Dim theory As New List(Of SectionPlotter.ProfilePoint)()
            theory.Add(New SectionPlotter.ProfilePoint(CDec(OFFSET_RANGE), CDec(s.DesignZ)))
            For i As Integer = 1 To s.Nodes.Count - 1
                Dim n As SecNode = s.Nodes(i)
                Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
                theory.Add(New SectionPlotter.ProfilePoint(CDec(OFFSET_RANGE + o), CDec(n.Z)))
            Next
            If ground.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "该桩号附近无数模覆盖，无法绘制横断面。")
                Return
            End If
            Dim minY As Double = s.DesignZ
            Dim maxY As Double = Double.MinValue
            For Each q As SectionPlotter.ProfilePoint In ground
                minY = Math.Min(minY, CDbl(q.Elev)) : maxY = Math.Max(maxY, CDbl(q.Elev))
            Next
            For Each q As SectionPlotter.ProfilePoint In theory
                minY = Math.Min(minY, CDbl(q.Elev)) : maxY = Math.Max(maxY, CDbl(q.Elev))
            Next
            ' 图框上边界与 SectionPlotter 一致：plotMax = 综合最高程 + 10% 起伏留白（PAD_RATIO）
            Dim rangeY As Double = maxY - minY
            Dim padY As Double = If(rangeY > 1.0E-9, rangeY * 0.10, 1.0)
            Dim plotMax As Double = maxY + padY
            Dim ox As Double, oy As Double
            If Not PromptHelper.GetLowerLeft(ed, "请点取横断面图左下角位置（回车默认原坐标）: ", 0, minY, ox, oy) Then Return
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                Dim curves As New List(Of SectionPlotter.ProfileCurve)()
                curves.Add(New SectionPlotter.ProfileCurve(ground, LAYER_GROUND, 8))
                curves.Add(New SectionPlotter.ProfileCurve(theory, LAYER_TOE, 1))
                SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, GLOBAL_WIDTH)
                ' 桩号用通用函数转 K+ 形式（FormatStation 自带 K 前缀）；置于绘图区域（图框上边界）之上，
                ' 对齐方式为中下：水平居中 + 垂直底（锚点在文字底面中点，文字在图框上方）。
                TextHelper.AddText(btr, tr, db, StationHelper.FormatStation(CDec(s.Station)), 3.0,
                                   New Point3d(ox + OFFSET_RANGE, oy + plotMax + 1.5, 0), 0.0,
                                   TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom,
                                   LAYER_DESIGN, 2)
                tr.Commit()
            End Using
            ed.WriteMessage(vbLf & "✅ " & prefix_name & "横断面绘制完成。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "单点横断面出错：" & ex.Message)
        End Try
    End Sub

    ' ===== 断面链生成（核心） =====

    ''' <summary>按链序布置断面：段内常规 → 凹角 cone（cap 递减 + 锥面放射 + cap 递增）→ 凸角扇形。</summary>
    Private Function BuildChain(verts As List(Of Point3d), nodeZ As Double()) As List(Of SlopeSection)
        Dim secs As New List(Of SlopeSection)()
        Dim order As Integer = 0
        Dim station As Double = 0.0
        Dim nseg As Integer = verts.Count - 2

        For i As Integer = 0 To nseg
            Dim a As Point3d = verts(i)
            Dim b As Point3d = verts(i + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= Eps Then Continue For
            Dim na As Vector2d = SegNormal(a.X, a.Y, b.X, b.Y)

            ' 后顶点是否为凹角（chine 角度射线断面）
            Dim backNeg As Boolean = False
            Dim nbBack As Vector2d = New Vector2d(na.X, na.Y)
            If i < nseg Then
                Dim nxt As Point3d = verts(i + 2)
                nbBack = SegNormal(b.X, b.Y, nxt.X, nxt.Y)
                If IsConcaveRight(a, b, nxt) Then backNeg = True
            End If

            ' 段内常规断面（段首由前一段或起点处理）
            Dim steps As Integer = Math.Max(2, CInt(Math.Ceiling(len / SAMPLE_STEP)))
            Dim s As Double = If(i = 0, 0.0, SAMPLE_STEP)
            Dim lastS As Double = s
            Do While s < len - Eps
                Dim t As Double = s / len
                Dim px As Double = a.X + (b.X - a.X) * t
                Dim py As Double = a.Y + (b.Y - a.Y) * t
                Dim pz As Double = nodeZ(i) + (nodeZ(i + 1) - nodeZ(i)) * t
                ' 不做 cap 截断：断面生成完整节点链，凹角处后续按角度射线交点裁剪
                AddSection(secs, order, station + s, px, py, pz, na.X, na.Y, False, False, Double.MaxValue, 1.0)
                lastS = s
                s += SAMPLE_STEP
            Loop

            ' 顶点处理
            station += len
            If i < nseg Then
                Dim v As Point3d = b
                Dim nb As Vector2d = nbBack
                If backNeg Then
                    ' 凹点只插入一条角平分线方向的"角度射线断面"（假定长 CHINE_RAY_LEN），
                    ' 凹点不插入法向射线；两侧坡口线与角度射线的交点由 ProcessChineCorners 插值求得。
                    Dim ux As Double = na.X + nb.X, uy As Double = na.Y + nb.Y
                    Dim bl As Double = Math.Sqrt(ux * ux + uy * uy)
                    If bl > Eps Then
                        Dim bis As New Vector2d(ux / bl, uy / bl)
                        ' 角度射线的放坡参数：级高不变，水平量（每级水平投影 mh、马道宽）按 1/cos(δ/2) 拉长。
                        ' 推导：角平分线上偏距 d 处的点，到前后两段设计线（延长线）的垂距都是 r = d·cos(δ/2)；
                        ' 而坡面（两侧坡面相交的斜接面）高程只由垂距决定 z = Zdes ± f(r)，
                        ' 故到达第 k 级坡顶/马道外缘的平面距离 = 法向偏距 / cos(δ/2)，即水平拉长、级高不变。
                        ' 这也正是设计线偏距线（miter 偏移线）在凹角处沿角平分线的交点距离。
                        ' δ→π（折返）时 cos→0，用 CHINE_MIN_COS 限幅避免无限拉长。
                        Dim nxt As Point3d = verts(i + 2)
                        Dim d1x As Double = b.X - a.X, d1y As Double = b.Y - a.Y        ' 进入段方向
                        Dim d2x As Double = nxt.X - b.X, d2y As Double = nxt.Y - b.Y    ' 出去段方向
                        Dim deflect As Double = 0.0
                        If d1x * d1x + d1y * d1y > Eps AndAlso d2x * d2x + d2y * d2y > Eps Then
                            ' 偏转角 δ = 两段方向的夹角（0=直行，π=折返），与转角正负无关
                            Dim cro As Double = d1x * d2y - d1y * d2x
                            Dim dot As Double = d1x * d2x + d1y * d2y
                            deflect = Math.Atan2(Math.Abs(cro), dot)
                        End If
                        Dim stretch As Double = 1.0 / Math.Max(Math.Cos(deflect / 2.0), CHINE_MIN_COS)
                        If stretch < 1.0 Then stretch = 1.0
                        Dim c As New ChineCorner()
                        ' 放坡起点即设计纵线本身（已取消偏移）：角度射线起点 = 设计纵线凹点 v。
                        c.Vx = v.X : c.Vy = v.Y
                        c.BisX = bis.X : c.BisY = bis.Y
                        c.Deflect = deflect : c.Stretch = stretch
                        Dim before As Integer = secs.Count
                        AddSection(secs, order, station, v.X, v.Y, nodeZ(i + 1),
                                   bis.X, bis.Y, True, True, CHINE_RAY_LEN, stretch)
                        If secs.Count > before Then
                            c.RaySec = secs(secs.Count - 1)
                            c.RaySec.IsChineRay = True
                            _chineCorners.Add(c)
                        End If
                    End If
                ElseIf Not IsStraight(a, b, verts(i + 2)) Then
                    ' 凸角：外楔角按最大角度间隔自适应等分，无 cap、无 scale（含两端方向）
                    Dim sweep As Double = SignedAngle(na, nb)
                    Dim fanN As Integer = ConvexFanCount(sweep)
                    For k As Integer = 0 To fanN
                        Dim dr As Vector2d = Rot(na, sweep * k / fanN)
                        AddSection(secs, order, station, v.X, v.Y, nodeZ(i + 1),
                                   dr.X, dr.Y, True, True, Double.MaxValue, 1.0)
                    Next
                End If
            Else
                ' 终点断面（不做 cap 截断，保留完整节点）
                AddSection(secs, order, station, b.X, b.Y, nodeZ(nseg + 1), na.X, na.Y, False, True, Double.MaxValue, 1.0)
            End If
        Next
        Return secs
    End Function

    ''' <summary>
    ''' 按链序把断面划成独立边坡段：连续同类型（挖方 +1 / 填方 -1）为一段，类型切换即开新段。
    ''' 无地形覆盖断面（既非挖亦非填）不产生特征线，也不打断连续段，继承当前段号。
    ''' </summary>
    Private Shared Sub AssignGroups(secs As List(Of SlopeSection))
        Dim gid As Integer = 0
        Dim prevTyp As Integer = 0
        For Each s As SlopeSection In secs
            Dim typ As Integer = If(s.IsCut, 1, If(s.IsFill, -1, 0))
            If typ <> 0 AndAlso typ <> prevTyp Then
                gid += 1
                prevTyp = typ
            End If
            s.GroupId = gid
        Next
    End Sub

    ''' <summary>
    ''' chine 模式凹角处理（射线均视为二维属性：起点+方向+长度，末端=坡口点 xy 投影）：
    ''' 1) 凹点已只插入一条角平分线"角度射线断面"（BuildChain，假定长 CHINE_RAY_LEN，水平量按 1/cos(δ/2) 拉长放坡），凹点不布法向射线；
    ''' 2) 两侧常规法向射线已按放坡规则求得坡口/马道/边坡点。m=桩号到坡口点长度，n=桩号沿法向到角度射线长度，
    '''    (m-n) 在相邻桩号间变号处插值出边界断面 S1/S2，其坡口点 D1/D2 即坡口线与角度射线的交点；
    ''' 3) 角度射线绘制终点 = 凹点到 D1/D2 沿角平分线距离较大者的坐标；
    ''' 4) S1~S2 之间（不含角度射线）的断面：只保留交点之前的边坡点/马道点、不记坡口点，
    '''    其射线终点 = 与角度射线的交点（记录 RayEndX/Y）；
    ''' 5) 平面坡口线跳过无坡口点断面续接（ExtractFeatures allowGap）。
    ''' </summary>
    Private Sub ProcessChineCorners(secs As List(Of SlopeSection))
        For Each c As ChineCorner In _chineCorners
            Dim iRay As Integer = secs.IndexOf(c.RaySec)
            If iRay < 0 Then Continue For
            ' 两侧断面链（近→远），遇角部放射断面/其他角度射线即止
            Dim aSide As New List(Of SlopeSection)()
            For i As Integer = iRay - 1 To 0 Step -1
                If secs(i).IsFan OrElse secs(i).IsChineRay Then Exit For
                aSide.Add(secs(i))
            Next
            Dim bSide As New List(Of SlopeSection)()
            For i As Integer = iRay + 1 To secs.Count - 1
                If secs(i).IsFan OrElse secs(i).IsChineRay Then Exit For
                bSide.Add(secs(i))
            Next
            ' 2/3. 变号插值求 S1/D1（凹点前一段）与 S2/D2（凹点后一段）
            Dim s1 As SlopeSection = FindToeCrossSection(secs, c, aSide)
            Dim s2 As SlopeSection = FindToeCrossSection(secs, c, bSide)
            ' 4. 角度射线终点 = 凹点到 D1/D2 沿角平分线距离较大者
            Dim maxL As Double = Double.NaN
            If s1 IsNot Nothing AndAlso s1.DayIdx >= 0 Then
                Dim p1 As SecNode = s1.Nodes(s1.DayIdx)
                maxL = (p1.X - c.Vx) * c.BisX + (p1.Y - c.Vy) * c.BisY
            End If
            If s2 IsNot Nothing AndAlso s2.DayIdx >= 0 Then
                Dim p2 As SecNode = s2.Nodes(s2.DayIdx)
                Dim l2 As Double = (p2.X - c.Vx) * c.BisX + (p2.Y - c.Vy) * c.BisY
                maxL = If(Double.IsNaN(maxL), l2, Math.Max(maxL, l2))
            End If
            If Not Double.IsNaN(maxL) AndAlso maxL > Eps Then
                c.RaySec.RayEndX = c.Vx + c.BisX * maxL
                c.RaySec.RayEndY = c.Vy + c.BisY * maxL
            End If
            ' 角度射线本身不设坡口点：坡口线在凹角处由 D1 直接连到 D2（中间无角度射线断面的坡口点）。
            ' RawToeR 保留（射线终点已由 RayEndX/Y 记录为 D1/D2 较远者，不依赖它）。
            c.RaySec.DayIdx = -1 : c.RaySec.ToeR = Double.NaN : c.RaySec.ToeZ = Double.NaN
            ' 5. S1~S2 之间（不含角度射线）断面截断到与角度射线的交点，不记坡口点。
            ' 注意：插入 S1/S2 后链序下标改变，必须重新定位角度射线断面，否则会漏截断紧邻断面。
            iRay = secs.IndexOf(c.RaySec)
            Dim iS1 As Integer = If(s1 IsNot Nothing, secs.IndexOf(s1), -1)
            Dim iS2 As Integer = If(s2 IsNot Nothing, secs.IndexOf(s2), -1)
            Dim lo As Integer = -1, hi As Integer = -1
            If iS1 >= 0 AndAlso iS2 >= 0 Then
                lo = Math.Min(iS1, iS2) : hi = Math.Max(iS1, iS2)
            ElseIf iS1 >= 0 Then
                lo = Math.Min(iS1, iRay) : hi = Math.Max(iS1, iRay)
            ElseIf iS2 >= 0 Then
                lo = Math.Min(iS2, iRay) : hi = Math.Max(iS2, iRay)
            End If
            If lo >= 0 Then
                For k As Integer = lo + 1 To hi - 1
                    If k = iRay Then Continue For
                    TruncateToBisector(secs(k), c)
                Next
            End If
            ' 兜底：地形起伏使 (m-n) 非单调时，个别断面会漏在 S1~S2 区间之外，射线末端越过角度射线。
            ' 对凹点两侧断面逐条检查：交点落在桩号点~坡口点之间且在角度射线正侧者，一律截断到交点。
            ' 范围限定在本凹角两侧断面链，避免误伤远处断面。
            For Each side As List(Of SlopeSection) In {aSide, bSide}
                For Each s As SlopeSection In side
                    If s.IsChineRay OrElse s.IsFan Then Continue For
                    If Double.IsNaN(s.RawToeR) OrElse s.RawToeR <= Eps Then Continue For
                    Dim den As Double = s.DirX * c.BisY - s.DirY * c.BisX
                    If Math.Abs(den) < Eps Then Continue For
                    Dim wx As Double = c.Vx - s.X, wy As Double = c.Vy - s.Y
                    Dim t0 As Double = (wx * c.BisY - wy * c.BisX) / den
                    Dim t1 As Double = (wx * s.DirY - wy * s.DirX) / den
                    If t0 <= Eps OrElse t0 >= s.RawToeR - Eps Then Continue For
                    If t1 < -Eps Then Continue For
                    TruncateToBisector(s, c)
                Next
            Next
        Next
        ' 插入 S1/S2 后重排链序
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
    End Sub

    ''' <summary>
    ''' 向射线 dt 追加断面射线（步骤 4d，dt 中已有零点射线）：沿设计纵线从头至尾按步长布置的断面链中，
    ''' 所有普通/凹角角度/凸角扇形射线均入表。列序：桩号、起点x/y、长度、终点x/y、方向、填挖性质、射线性质、射线编号。
    ''' 起点=桩号处坐标；终点优先取 RayEndX/Y（chine 区间断面=与角度射线交点、角度射线=凹点到 D1/D2 较远者），
    ''' 否则回退坡口点 xy 投影（RawToeR）；两者皆无的断面（无地形覆盖）不入表。
    ''' 关键点：法向射线起点桩号若与 dt 中已有零点射线桩号相同（Eps 容差），则不再插入——
    ''' 零点处只保留性质为"零点"的射线，避免同桩号再出现一条法向射线（角度射线为角平分线/扇形方向，保留）。
    ''' 凸角扇形射线编号：同一凸点（同桩号）内按断面链序从 0 起算，下一凸点重新从 0 起算；其余射线编号 0。
    ''' 入表后统一按桩号升序、同桩号按射线编号升序排列（SortRaysDt），供后续从头至尾遍历。
    ''' </summary>
    Private Sub BuildRaysDt(secs As List(Of SlopeSection), dt As List(Of SlopeRay))
        Dim fanNo As Integer = 0
        Dim fanStation As Double = Double.NaN
        ' 已有零点射线的桩号集合（先插零点射线后调用本方法），用于法向射线去重
        Dim zeroStations As New List(Of Double)()
        For Each er As SlopeRay In dt
            If er.CutFill = "零点" Then zeroStations.Add(er.Station)
        Next
        For Each s As SlopeSection In secs
            Dim ex As Double, ey As Double
            If Not Double.IsNaN(s.RayEndX) Then
                ex = s.RayEndX : ey = s.RayEndY
            ElseIf Not Double.IsNaN(s.RawToeR) AndAlso s.RawToeR >= -Eps Then
                ex = s.X + s.DirX * Math.Max(0.0, s.RawToeR)
                ey = s.Y + s.DirY * Math.Max(0.0, s.RawToeR)
            Else
                Continue For
            End If
            Dim r As New SlopeRay()
            r.Station = s.Station
            r.Sx = s.X : r.Sy = s.Y : r.Ex = ex : r.Ey = ey
            r.DirX = s.DirX : r.DirY = s.DirY
            r.Len = Math.Sqrt((ex - s.X) * (ex - s.X) + (ey - s.Y) * (ey - s.Y))
            ' 射线性质：凸角扇形与凹角角平分线为角度射线，常规断面为法向射线
            r.Kind = If(s.IsFan OrElse s.IsChineRay, "角度射线", "法向射线")
            ' 法向射线起点桩号与已有零点射线重合者不再插入（角度射线保留）
            If r.Kind = "法向射线" Then
                Dim isZero As Boolean = False
                For Each zs As Double In zeroStations
                    If Math.Abs(zs - s.Station) <= Eps Then isZero = True : Exit For
                Next
                If isZero Then Continue For
            End If
            ' 填挖性质：挖方 / 填方（无地形覆盖断面不入表）
            r.CutFill = If(s.IsCut, "挖方", If(s.IsFill, "填方", "零点"))
            ' 射线编号：凸角处同桩号多根角度射线从 0 起算，遇新凸点（桩号变化）重置
            r.RayNo = 0
            If s.IsFan AndAlso Not s.IsChineRay Then
                If Double.IsNaN(fanStation) OrElse Math.Abs(s.Station - fanStation) > Eps Then
                    fanStation = s.Station : fanNo = 0
                End If
                r.RayNo = fanNo : fanNo += 1
            End If
            dt.Add(r)
        Next
        SortRaysDt(dt)
    End Sub

    ''' <summary>射线 dt 排序：桩号升序为主，同桩号按射线编号升序。任何加入射线后都调用本方法重排。</summary>
    Private Shared Sub SortRaysDt(dt As List(Of SlopeRay))
        dt.Sort(Function(a As SlopeRay, b As SlopeRay) As Integer
                    Dim c As Integer = a.Station.CompareTo(b.Station)
                    If c <> 0 Then Return c
                    Return a.RayNo.CompareTo(b.RayNo)
                End Function)
    End Sub

    ''' <summary>
    ''' 沿设计纵线逐段采样 f=DesignZ-GroundZ，变号（或恰为零）处线性插值求零点，
    ''' 返回全部填挖交界零点（桩号/xy/方向/设计高程），供射线 dt 与断面链共用，保证两处零点完全一致。
    ''' </summary>
    Private Function FindZeroPoints(verts As List(Of Point3d), nodeZ As Double()) As List(Of ZeroPointInfo)
        Dim out As New List(Of ZeroPointInfo)()
        Dim station As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim segLen As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If segLen <= Eps Then Continue For
            Dim na As Vector2d = SegNormal(a.X, a.Y, b.X, b.Y)
            Dim addAt As New List(Of Double)()

            Dim prevS As Double = 0.0
            Dim ga As Decimal? = _model.ElevateAt(CDec(a.X), CDec(a.Y))
            Dim prevF As Double = If(ga.HasValue, CDbl(ga.Value), Double.NaN)
            If Not Double.IsNaN(prevF) Then prevF = nodeZ(i) - prevF
            Dim s As Double = SAMPLE_STEP
            Do While s < segLen
                Dim t As Double = s / segLen
                Dim px As Double = a.X + (b.X - a.X) * t
                Dim py As Double = a.Y + (b.Y - a.Y) * t
                Dim pz As Double = nodeZ(i) + (nodeZ(i + 1) - nodeZ(i)) * t
                Dim g As Decimal? = _model.ElevateAt(CDec(px), CDec(py))
                If g.HasValue Then
                    Dim f As Double = pz - CDbl(g.Value)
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
            If i = verts.Count - 2 Then
                Dim gb As Decimal? = _model.ElevateAt(CDec(b.X), CDec(b.Y))
                If gb.HasValue AndAlso Math.Abs(nodeZ(i + 1) - CDbl(gb.Value)) <= Eps Then addAt.Add(segLen)
            End If

            For Each s0 As Double In addAt
                Dim t0 As Double = s0 / segLen
                Dim z As New ZeroPointInfo()
                z.Station = station + s0
                z.X = a.X + (b.X - a.X) * t0 : z.Y = a.Y + (b.Y - a.Y) * t0
                z.DirX = na.X : z.DirY = na.Y
                z.DesignZ = nodeZ(i) + (nodeZ(i + 1) - nodeZ(i)) * t0
                out.Add(z)
            Next
            station += segLen
        Next
        Return out
    End Function

    ''' <summary>把填挖交界零点以"零点射线"加入射线 dt。</summary>
    Private Sub InsertZeroPointRays(zeros As List(Of ZeroPointInfo), dt As List(Of SlopeRay))
        For Each z As ZeroPointInfo In zeros
            Dim r As New SlopeRay()
            r.Station = z.Station
            r.Sx = z.X : r.Sy = z.Y : r.Ex = z.X : r.Ey = z.Y : r.Len = 0.0
            r.DirX = z.DirX : r.DirY = z.DirY
            r.CutFill = "零点" : r.Kind = "法向射线" : r.RayNo = 0
            dt.Add(r)
        Next
        SortRaysDt(dt)
    End Sub

    ''' <summary>
    ''' 在断面链中插入填挖交界零点断面（坡口偏距 0、坡口点=设计线点），使平面坡口线与
    ''' 立面坡口高程线在该处经过设计线、与设计纵线接触，消除计算步长造成的起坡/收坡缺口。
    ''' 挖填交界处左右两侧性质不同，各插入一个重合零点断面（分别归属左段、右段），
    ''' 使两侧坡口线都延伸到零点；零点断面 RawToeR=NaN 不生成射线（dt 零点射线由 InsertZeroPointRays 生成）。
    ''' </summary>
    Private Sub InsertZeroPointSections(secs As List(Of SlopeSection), zeros As List(Of ZeroPointInfo))
        Dim adds As New List(Of Tuple(Of Integer, SlopeSection))()
        For Each z As ZeroPointInfo In zeros
            ' 零点前后最近的两个常规断面（按桩号），据此判定左右段性质
            Dim prevS As SlopeSection = Nothing, nextS As SlopeSection = Nothing
            Dim bestPrev As Double = Double.MinValue, bestNext As Double = Double.MaxValue
            For Each s As SlopeSection In secs
                If s.IsChineRay OrElse s.IsFan Then Continue For
                If s.Station <= z.Station + Eps AndAlso z.Station - s.Station < bestPrev Then
                    bestPrev = z.Station - s.Station : prevS = s
                End If
                If s.Station > z.Station + Eps AndAlso s.Station - z.Station < bestNext Then
                    bestNext = s.Station - z.Station : nextS = s
                End If
            Next
            Dim leftTyp As Integer = If(prevS IsNot Nothing, If(prevS.IsCut, 1, If(prevS.IsFill, -1, 0)), 0)
            Dim rightTyp As Integer = If(nextS IsNot Nothing, If(nextS.IsCut, 1, If(nextS.IsFill, -1, 0)), 0)
            ' 在零点桩号处插入断面：左段一个、右段一个（性质不同时），或共用一个（同段时）
            Dim types As New List(Of Integer)()
            If leftTyp <> 0 Then types.Add(leftTyp)
            If rightTyp <> 0 AndAlso rightTyp <> leftTyp Then types.Add(rightTyp)
            For Each typ As Integer In types
                Dim s As New SlopeSection()
                s.X = z.X : s.Y = z.Y : s.Station = z.Station
                s.DesignZ = z.DesignZ : s.GroundZ = z.DesignZ
                s.DirX = z.DirX : s.DirY = z.DirY : s.Scale = 1.0
                s.ForceCutFill = typ : s.SlopeSign = typ
                s.IsZeroPoint = True
                s.Nodes.Add(New SecNode(z.X, z.Y, z.DesignZ))
                s.DayIdx = 0 : s.ToeR = 0.0 : s.ToeZ = z.DesignZ : s.Tail = "day"
                ' RawToeR 保持 NaN：BuildRaysDt 跳过它，避免与零点射线重复
                Dim at As Integer = secs.Count
                For k As Integer = 0 To secs.Count - 1
                    If secs(k).Station > z.Station + Eps Then at = k : Exit For
                Next
                ' 同零点多个断面按性质顺序（左段在前）插入，用序号微调保证稳定
                Dim ord As Integer = If(typ = leftTyp, 0, 1)
                adds.Add(Tuple.Create(at + ord, s))
            Next
        Next
        adds.Sort(Function(x As Tuple(Of Integer, SlopeSection), y As Tuple(Of Integer, SlopeSection))
                       If x.Item1 <> y.Item1 Then Return y.Item1.CompareTo(x.Item1)
                       Return 0
                   End Function)
        For Each it In adds : secs.Insert(it.Item1, it.Item2) : Next
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
    End Sub

    ''' <summary>在一侧断面链（近→远）中找 (m-n) 首个变号（或差为零）的位置：差为零的桩号本身即 S；
    ''' 变号则插值生成边界断面 S 并插入链中。返回该断面（无交点返回 Nothing）。</summary>
    Private Function FindToeCrossSection(secs As List(Of SlopeSection), c As ChineCorner,
                                         side As List(Of SlopeSection)) As SlopeSection
        Dim valid As New List(Of Tuple(Of SlopeSection, Double, Double))()   ' 断面, m=坡口偏距, n=到角度射线偏距
        For Each s As SlopeSection In side
            If s.DayIdx < 0 OrElse Double.IsNaN(s.ToeR) OrElse s.ToeR <= Eps Then Continue For
            Dim n As Double? = DistToBisector(s, c)
            If Not n.HasValue Then Continue For
            valid.Add(Tuple.Create(s, s.ToeR, n.Value))
        Next
        For i As Integer = 0 To valid.Count - 2
            Dim di As Double = valid(i).Item2 - valid(i).Item3
            Dim dj As Double = valid(i + 1).Item2 - valid(i + 1).Item3
            ' 某桩号 m=n（差为零）：该桩号本身即边界断面 S，其坡口点 D 已精确落在角度射线上
            If Math.Abs(di) <= Eps Then Return valid(i).Item1
            If Math.Abs(dj) <= Eps Then Return valid(i + 1).Item1
            If (di > Eps AndAlso dj < -Eps) OrElse (di < -Eps AndAlso dj > Eps) Then
                Dim a As SlopeSection = valid(i).Item1
                Dim b As SlopeSection = valid(i + 1).Item1
                Dim t As Double = di / (di - dj)
                ' S 断面坡口偏距取 n*（n 沿直线段精确线性），保证坡口点 D 精确落在角度射线上
                Dim nStar As Double = valid(i).Item3 + t * (valid(i + 1).Item3 - valid(i).Item3)
                Dim sec As SlopeSection = MakeChineBoundary(a, b, t, nStar)
                ' 按桩号升序插入：aSide 是"近凹点→远凹点"收集（桩号递减），bSide 桩号递增；
                ' 不能用固定的"插在 b 之前"——凹前段 S1 桩号大于 b，插到 b 之前会让断面链顺序错乱，
                ' 使射线（按桩号绘制）与坡口线（按链序绘制）错位，表现为射线末端越过坡口线。
                Dim at As Integer = secs.Count
                For k As Integer = 0 To secs.Count - 1
                    If secs(k).Station > sec.Station Then at = k : Exit For
                Next
                secs.Insert(at, sec)
                Return sec
            End If
        Next
        Return Nothing
    End Function

    ''' <summary>断面桩号点沿法向到角度射线（角平分线）的交点偏距 n；法向平行或交点不在射线正侧时返回 Nothing。</summary>
    Private Shared Function DistToBisector(s As SlopeSection, c As ChineCorner) As Double?
        Dim den As Double = s.DirX * c.BisY - s.DirY * c.BisX
        If Math.Abs(den) < Eps Then Return Nothing
        Dim wx As Double = c.Vx - s.X, wy As Double = c.Vy - s.Y
        Dim t0 As Double = (wx * c.BisY - wy * c.BisX) / den
        Dim t1 As Double = (wx * s.DirY - wy * s.DirX) / den
        If t0 <= Eps OrElse t1 < -Eps Then Return Nothing
        Return New Double?(t0)
    End Function

    ''' <summary>
    ''' 构造 chine 边界断面 S：位置/设计高程沿 a→b 线性插值，节点链按内置参数生成至偏距 v 之前，
    ''' 坡口点强制落在偏距 v（=到角度射线的距离 n*），高程按理论坡面取值。
    ''' </summary>
    Private Function MakeChineBoundary(a As SlopeSection, b As SlopeSection, t As Double, v As Double) As SlopeSection
        Dim s As New SlopeSection()
        s.X = a.X + (b.X - a.X) * t : s.Y = a.Y + (b.Y - a.Y) * t
        s.Station = a.Station + (b.Station - a.Station) * t
        s.DesignZ = a.DesignZ + (b.DesignZ - a.DesignZ) * t
        s.DirX = a.DirX : s.DirY = a.DirY
        s.GroupId = a.GroupId : s.Scale = 1.0 : s.SlopeSign = a.SlopeSign
        Dim g As Double? = _model.ElevateAtD(s.X, s.Y, False)
        s.GroundZ = If(g.HasValue, g.Value, Double.NaN)
        Dim toeZ As Double = ProfileZAt(s.DesignZ, s.SlopeSign, v)
        s.ToeR = v : s.ToeZ = toeZ : s.RawToeR = v : s.Tail = "day"
        s.Nodes.Add(New SecNode(s.X, s.Y, s.DesignZ))
        Dim sh As Double = If(s.IsCut, STEP_H, STEP_H_FILL)
        Dim sm As Double = If(s.IsCut, SLOPE_M, SLOPE_M_FILL)
        Dim mh As Double = sm * sh
        Dim j As Integer = 1
        Do While j <= MAX_TOTAL_LEVELS
            Dim vTop As Double = If(j <= MAX_LEVELS, (j - 1) * (mh + BERME_W) + mh,
                                    (MAX_LEVELS - 1) * (mh + BERME_W) + mh + (j - MAX_LEVELS) * mh)
            If vTop >= v - Eps Then Exit Do
            s.Nodes.Add(New SecNode(s.X + s.DirX * vTop, s.Y + s.DirY * vTop,
                                    s.DesignZ + s.SlopeSign * j * sh))
            If j < MAX_LEVELS Then
                Dim vBerm As Double = j * (mh + BERME_W)
                If vBerm < v - Eps Then
                    s.Nodes.Add(New SecNode(s.X + s.DirX * vBerm, s.Y + s.DirY * vBerm,
                                            s.DesignZ + s.SlopeSign * j * sh))
                End If
            End If
            j += 1
        Loop
        s.Nodes.Add(New SecNode(s.X + s.DirX * v, s.Y + s.DirY * v, toeZ))
        s.DayIdx = s.Nodes.Count - 1
        Return s
    End Function

    ''' <summary>理论坡面在偏距 v 处的高程：按挖填参数逐级 1:m 爬升 + 马道平台，末级之后按同坡度延伸。sgn=+1 挖 / -1 填。</summary>
    Private Shared Function ProfileZAt(designZ As Double, sgn As Integer, v As Double) As Double
        Dim sh As Double = If(sgn > 0, STEP_H, STEP_H_FILL)
        Dim sm As Double = If(sgn > 0, SLOPE_M, SLOPE_M_FILL)
        Dim mh As Double = sm * sh
        Dim o As Double = 0.0, z As Double = designZ
        Dim j As Integer = 1
        Do While j <= MAX_TOTAL_LEVELS
            If j = MAX_TOTAL_LEVELS OrElse v <= o + mh + Eps Then
                Return z + sgn * sh * (v - o) / mh
            End If
            z += sgn * sh : o += mh
            If j < MAX_LEVELS Then
                If v <= o + BERME_W + Eps Then Return z
                o += BERME_W
            End If
            j += 1
        Loop
        Return z
    End Function

    ''' <summary>把区间内断面截断到与角度射线的交点：保留交点之前的节点（边坡点/马道点），清除坡口点，记录射线终点坐标。</summary>
    Private Shared Sub TruncateToBisector(s As SlopeSection, c As ChineCorner)
        Dim den As Double = s.DirX * c.BisY - s.DirY * c.BisX
        If Math.Abs(den) < Eps Then Return
        Dim wx As Double = c.Vx - s.X, wy As Double = c.Vy - s.Y
        Dim t0 As Double = (wx * c.BisY - wy * c.BisX) / den
        If t0 < 0.0 Then t0 = 0.0
        Dim kept As New List(Of SecNode)()
        For Each n As SecNode In s.Nodes
            Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
            If o <= t0 + Eps Then kept.Add(n)
        Next
        If kept.Count = 0 AndAlso s.Nodes.Count > 0 Then kept.Add(s.Nodes(0))
        s.Nodes = kept
        s.DayIdx = -1 : s.ToeR = Double.NaN : s.ToeZ = Double.NaN : s.RawToeR = Double.NaN
        s.Tail = "clip"
        s.RayEndX = s.X + s.DirX * t0
        s.RayEndY = s.Y + s.DirY * t0
    End Sub

    ''' <summary>
    ''' 桩号插值：相邻断面间坡口偏距跨越某级坡顶/马道偏距时，插出一个"坡口恰落在该级特征点"的断面，
    ''' 使各级特征线与坡口线在端点严格相接，消除 0.5m 桩号步长造成的线头空隙。插入后重排 Order。
    ''' </summary>
    Private Sub InsertInterpolatedSections(secs As List(Of SlopeSection))
        Dim berm As Double = BERME_W
        Dim adds As New List(Of Tuple(Of Integer, Double, SlopeSection))()
        For i As Integer = 0 To secs.Count - 2
            Dim a As SlopeSection = secs(i), b As SlopeSection = secs(i + 1)
            ' 同段相邻断面性质一致，按 a 的挖填性质取级高/坡比
            Dim mh As Double = If(a.IsCut, SLOPE_M * STEP_H, SLOPE_M_FILL * STEP_H_FILL)
            ' 仅同边坡段、链序相邻、常规断面（非角部放射）、同法向、均有坡口者参与
            If b.Order - a.Order <> 1 OrElse a.GroupId <> b.GroupId Then Continue For
            If a.IsFan OrElse b.IsFan Then Continue For
            If Math.Abs(a.Scale - 1.0) > TOL_O OrElse Math.Abs(b.Scale - 1.0) > TOL_O Then Continue For
            If Math.Abs(a.DirX - b.DirX) > 1.0E-6 OrElse Math.Abs(a.DirY - b.DirY) > 1.0E-6 Then Continue For
            If a.DayIdx < 0 OrElse b.DayIdx < 0 Then Continue For
            Dim rA As Double = a.ToeR, rB As Double = b.ToeR
            If Double.IsNaN(rA) OrElse Double.IsNaN(rB) OrElse Math.Abs(rB - rA) < Eps Then Continue For
            Dim lo As Double = Math.Min(rA, rB), hi As Double = Math.Max(rA, rB)
            Dim k As Integer = 1
            Do While k <= MAX_TOTAL_LEVELS
                ' 第 k 级坡顶偏距（延伸段无马道，每级仅 +mh）
                Dim vTop As Double = If(k <= MAX_LEVELS, (k - 1) * (mh + berm) + mh,
                                        (MAX_LEVELS - 1) * (mh + berm) + mh + (k - MAX_LEVELS) * mh)
                If vTop > hi + Eps Then Exit Do
                If vTop > lo + Eps AndAlso vTop <= hi - Eps Then
                    Dim t As Double = (vTop - rA) / (rB - rA)
                    adds.Add(Tuple.Create(i + 1, t, MakeInterpSection(a, b, t, vTop, k)))
                End If
                ' 第 k 级马道外缘偏距（= 第 k+1 级坡脚），k < MAX_LEVELS
                If k < MAX_LEVELS Then
                    Dim vBerm As Double = k * (mh + berm)
                    If vBerm > lo + Eps AndAlso vBerm <= hi - Eps Then
                        Dim t As Double = (vBerm - rA) / (rB - rA)
                        adds.Add(Tuple.Create(i + 1, t, MakeInterpSection(a, b, t, vBerm, k)))
                    End If
                End If
                k += 1
            Loop
        Next
        ' 插入位置降序、同位置按插值参数降序，保证从后往前插入后顺序正确
        adds.Sort(Function(x As Tuple(Of Integer, Double, SlopeSection), y As Tuple(Of Integer, Double, SlopeSection))
                       If x.Item1 <> y.Item1 Then Return y.Item1.CompareTo(x.Item1)
                       Return y.Item2.CompareTo(x.Item2)
                   End Function)
        For Each it In adds : secs.Insert(it.Item1, it.Item3) : Next
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
    End Sub

    ''' <summary>构造桩号插值断面：位置/设计高程线性插值，节点链按内置参数生成，坡口强制落在偏距 v（第 k 级特征点）。</summary>
    Private Function MakeInterpSection(a As SlopeSection, b As SlopeSection, t As Double,
                                       v As Double, k As Integer) As SlopeSection
        Dim s As New SlopeSection()
        s.X = a.X + (b.X - a.X) * t : s.Y = a.Y + (b.Y - a.Y) * t
        s.Station = a.Station + (b.Station - a.Station) * t
        s.DesignZ = a.DesignZ + (b.DesignZ - a.DesignZ) * t
        s.DirX = a.DirX : s.DirY = a.DirY
        s.GroupId = a.GroupId : s.Scale = 1.0 : s.SlopeSign = a.SlopeSign
        Dim g As Double? = _model.ElevateAtD(s.X, s.Y, False)
        s.GroundZ = If(g.HasValue, g.Value, Double.NaN)
        Dim sh As Double = If(s.IsCut, STEP_H, STEP_H_FILL)
        Dim sm As Double = If(s.IsCut, SLOPE_M, SLOPE_M_FILL)
        s.ToeR = v : s.ToeZ = s.DesignZ + s.SlopeSign * k * sh : s.RawToeR = v : s.Tail = "day"
        s.Nodes.Add(New SecNode(s.X, s.Y, s.DesignZ))
        Dim mh As Double = sm * sh, berm As Double = BERME_W, j As Integer = 1
        Do While j <= MAX_LEVELS
            Dim vTop As Double = (j - 1) * (mh + berm) + mh
            If vTop < v - Eps Then
                s.Nodes.Add(New SecNode(s.X + s.DirX * vTop, s.Y + s.DirY * vTop,
                                        s.DesignZ + s.SlopeSign * j * sh))
            End If
            If j < MAX_LEVELS Then
                Dim vBerm As Double = j * (mh + berm)
                If vBerm < v - Eps Then
                    s.Nodes.Add(New SecNode(s.X + s.DirX * vBerm, s.Y + s.DirY * vBerm,
                                            s.DesignZ + s.SlopeSign * j * sh))
                End If
            End If
            If vTop >= v - Eps Then Exit Do
            j += 1
        Loop
        s.Nodes.Add(New SecNode(s.X + s.DirX * v, s.Y + s.DirY * v, s.ToeZ))
        s.DayIdx = s.Nodes.Count - 1
        Return s
    End Function

    ''' <summary>生成单个断面的节点链：放坡起点即设计纵线点（无偏移），沿法向逐级放坡并与地面求交（射线法），cap 处截断收尾。
    ''' 挖方/填方参数各自独立：级高 STEP_H[_FILL]、坡比 1:SLOPE_M[_FILL]、马道 BERME_W，朝同一法向外升/外降。</summary>
    Private Sub AddSection(secs As List(Of SlopeSection), ByRef order As Integer, station As Double,
                           x As Double, y As Double, designZ As Double, dx As Double, dy As Double,
                           isFan As Boolean, isVertex As Boolean, cap As Double, scale As Double)
        Dim bx As Double = x, by As Double = y   ' 放坡起点即设计纵线点，取消偏移
        Dim s As New SlopeSection()
        s.X = bx : s.Y = by : s.DesignZ = designZ : s.DirX = dx : s.DirY = dy
        s.Station = station : s.Order = order : order += 1
        s.IsFan = isFan : s.IsVertex = isVertex : s.Scale = scale
        Dim g As Decimal? = _model.ElevateAt(CDec(bx), CDec(by))
        s.GroundZ = If(g.HasValue, CDbl(g.Value), Double.NaN)
        ' 挖填均处理（PROCESS_FILL 恒 True）；无地形覆盖者保留断面但不放坡。
        If Not s.IsCut AndAlso Not (PROCESS_FILL AndAlso s.IsFill) Then
            secs.Add(s)
            Return
        End If
        s.SlopeSign = If(s.IsCut, 1, -1)          ' +1 挖方高程外升 / -1 填方高程外降

        s.Nodes.Add(New SecNode(bx, by, designZ))         ' 设计线基点（设计纵线点/放坡起点）
        Dim sh As Double = If(s.IsCut, STEP_H, STEP_H_FILL)       ' 该断面级高
        Dim sm As Double = If(s.IsCut, SLOPE_M, SLOPE_M_FILL)     ' 该断面坡比 m
        Dim mh As Double = sm * sh
        Dim done As Boolean = False
        Dim oCur As Double = 0.0, zCur As Double = designZ
        ' 前 MAX_LEVELS 级之间留马道；走完后不再加马道，按最后一级坡度(1:m)连续外放直到交地。
        For j As Integer = 1 To MAX_TOTAL_LEVELS
            If Not AddLevel(s, oCur, zCur, oCur + mh * scale, zCur + s.SlopeSign * sh, cap) Then
                done = True : Exit For
            End If
            oCur += mh * scale : zCur += s.SlopeSign * sh
            If j < MAX_LEVELS Then
                If Not AddLevel(s, oCur, zCur, oCur + BERME_W * scale, zCur, cap) Then
                    done = True : Exit For
                End If
                oCur += BERME_W * scale
            End If
        Next
        If Not done Then s.Tail = "max"
        secs.Add(s)
    End Sub

    ''' <summary>一个坡段/马道段：爬升命中地面则收口，到 cap 则截断收尾；返回 False 表示断面结束。</summary>
    Private Function AddLevel(s As SlopeSection, o0 As Double, z0 As Double, o1 As Double, z1 As Double,
                              cap As Double) As Boolean
        Dim lim As Double = Math.Min(o1, cap)
        If lim <= o0 + Eps Then Return False
        Dim zLim As Double = z0 + (z1 - z0) * (lim - o0) / (o1 - o0)
        Dim o As Double? = MarchLevel(s, o0, z0, lim, zLim)
        If o.HasValue Then
            Dim z As Double = z0 + (z1 - z0) * (o.Value - o0) / (o1 - o0)
            s.Nodes.Add(New SecNode(s.X + s.DirX * o.Value, s.Y + s.DirY * o.Value, z))
            s.DayIdx = s.Nodes.Count - 1
            s.ToeR = o.Value : s.ToeZ = z : s.RawToeR = o.Value : s.Tail = "day"
            Return False
        End If
        s.Nodes.Add(New SecNode(s.X + s.DirX * lim, s.Y + s.DirY * lim, zLim))
        If lim < o1 - Eps Then
            s.Tail = "cap"
            Return False
        End If
        Return True
    End Function

    ''' <summary>沿断面方向在 [o0,o1] 上 MARCH_N 段采样，找坡面首次穿出地面的偏距并二分精化。
    ''' 命中判据方向无关：sgn*(z坡-z地)>=0 —— 挖方(sgn=+1)坡面抬升穿出地面，填方(sgn=-1)坡面下降穿出地面。
    ''' 射线跑出 TIN 覆盖时不做高程延拓，仅标记 OutOfTin，由命令栏提示用户。</summary>
    Private Function MarchLevel(s As SlopeSection, o0 As Double, z0 As Double, o1 As Double, z1 As Double) As Double?
        Dim stepO As Double = (o1 - o0) / MARCH_N
        Dim sg As Integer = s.SlopeSign
        Dim sx As Double = s.X, sy As Double = s.Y, dx As Double = s.DirX, dy As Double = s.DirY
        For i As Integer = 1 To MARCH_N
            Dim o As Double = o0 + stepO * i
            Dim z As Double = z0 + (z1 - z0) * i / MARCH_N
            Dim g As Double? = _model.ElevateAtD(sx + dx * o, sy + dy * o)
            If Not g.HasValue Then
                s.OutOfTin = True       ' 射线超出地形覆盖，交地判定失效，仅提示用户，不自行延拓
                Continue For
            End If
            If sg * (z - g.Value) >= -Eps Then
                Dim lo As Double = o - stepO, hi As Double = o
                For k As Integer = 1 To BISECT_N
                    Dim mid As Double = (lo + hi) / 2.0
                    Dim zm As Double = z0 + (z1 - z0) * (mid - o0) / (o1 - o0)
                    Dim gm As Double? = _model.ElevateAtD(sx + dx * mid, sy + dy * mid)
                    If gm.HasValue AndAlso sg * (zm - gm.Value) >= 0.0 Then hi = mid Else lo = mid
                Next
                Return New Double?((lo + hi) / 2.0)
            End If
        Next
        Return Nothing
    End Function

    ' ===== 特征线（标签法：按偏距+高程，不按序号） =====

    ''' <summary>
    ''' 按 (偏距, 高程) 双条件给节点贴标签；同名节点按链序连折线。
    ''' 标签（易懂中文，与图层名呼应）：设计线 / 坡口线 / 坡顶线{k}（第 k 级坡顶）/ 马道线{k}（第 k 级马道）。
    ''' 断线规则：设计线全段连续；其余线在「边坡段切换」或「断面链序不连续（中间断面缺该级节点）」处断开，
    ''' 防止马道线/坡顶线跨越提前闭口断面而穿越坡口线。
    ''' </summary>
    Private Function ExtractFeatures(secs As List(Of SlopeSection), allowGap As Boolean) As Dictionary(Of String, List(Of Point2d))
        Dim lines As New Dictionary(Of String, List(Of Point2d))()
        Dim lastOrder As New Dictionary(Of String, Integer)()   ' baseKey -> 上次该标签所在断面 Order
        Dim curKey As New Dictionary(Of String, String)()       ' baseKey -> 当前正在累积的线 key
        ' ===== 填挖交界零点处的坡顶线端点延伸（纯绘图层，不改断面节点链/射线 dt） =====
        ' 条件：某边坡段最后一个法向射线的下一根射线是零点射线（即零点紧邻普通法向断面，非角度射线）。
        ' 此时该段各级坡顶线应延伸到零点（设计线点），与坡口线一致在起坡/收坡处接触设计纵线；
        ' 零点同时是相邻段起点的，相邻段坡顶线的起点也延伸过去。挖填均适用。
        Dim zeroStart As New Dictionary(Of Integer, Point2d)()   ' 段号 -> 段首零点（作为该段起点延伸）
        Dim zeroEnd As New Dictionary(Of Integer, Point2d)()     ' 段号 -> 段尾零点（作为该段末端延伸）
        For i As Integer = 0 To secs.Count - 1
            Dim zs As SlopeSection = secs(i)
            If Not zs.IsZeroPoint OrElse zs.GroupId <= 0 Then Continue For
            ' 紧邻断面是否为普通法向射线（非凸角扇形/凹角角度射线）
            Dim prevNormal As Boolean = i > 0 AndAlso Not secs(i - 1).IsFan AndAlso Not secs(i - 1).IsChineRay
            Dim nextNormal As Boolean = i < secs.Count - 1 AndAlso Not secs(i + 1).IsFan AndAlso Not secs(i + 1).IsChineRay
            Dim zpt As New Point2d(zs.X, zs.Y)
            Dim hasPrevSame As Boolean = i > 0 AndAlso secs(i - 1).GroupId = zs.GroupId
            Dim hasNextSame As Boolean = i < secs.Count - 1 AndAlso secs(i + 1).GroupId = zs.GroupId
            ' 段尾：零点前紧邻法向射线（"最后一个法向射线的下一根是零点射线"）→ 该段坡顶线末端延伸到零点
            If prevNormal AndAlso Not hasNextSame Then zeroEnd(zs.GroupId) = zpt
            ' 段首：零点后紧邻法向射线（零点射线之后是该段首根法向射线）→ 该段坡顶线起点延伸到零点
            If nextNormal AndAlso Not hasPrevSame Then zeroStart(zs.GroupId) = zpt
        Next
        For Each s As SlopeSection In secs
            ' 标签识别按该断面挖填性质取级高/坡比
            Dim sh As Double = If(s.IsCut, STEP_H, STEP_H_FILL)
            Dim sm As Double = If(s.IsCut, SLOPE_M, SLOPE_M_FILL)
            Dim mh As Double = sm * sh
            Dim dayNode As SecNode = If(s.DayIdx >= 0, s.Nodes(s.DayIdx), Nothing)
            ' 末级坡顶"虚假折点"判定：当第 MAX_LEVELS 级坡顶未交到地面、按该级坡度继续外放（延伸到地面或
            ' 被 cap/TIN 边界截断）时，该级坡顶只是坡面上的中间折点，不应在平面坡顶线中连线绘制。
            ' 判据（几何判据为主）：该级坡顶节点之后在本断面节点链中还有节点 —— 说明坡面越过末级坡顶继续外放；
            '   若它是节点链最后一个节点（坡口恰落在坡顶上），说明正常收口，保留。
            ' 辅助判据：坡口偏距 > 末级坡顶偏距（防御异常数据）。
            ' 用"后序节点"判据而非仅靠坡口偏距 toeR：cap 截断（射线跑出 TIN）与 chine 区间截断断面的
            ' ToeR/RawToeR 会被置 NaN，仅靠 toeR 会漏判、仍把该坡顶连线画出（此即此前"某些情况还在画"的原因）。
            ' 仅在平面特征提取处跳过该标签，不动断面节点链，故不影响计算/射线/立面/hsec 理论轮廓等其他逻辑。
            Dim lastTopR As Double = ((MAX_LEVELS - 1) * (mh + BERME_W) + mh) * s.Scale
            Dim toeR As Double = s.RawToeR
            If Double.IsNaN(toeR) Then toeR = s.ToeR
            ' 坡面是否越过末级坡顶：坡口偏距越界，或 chine 区间截断断面的截断交点偏距越界
            ' （截断时坡口字段被清 NaN，只能靠 RayEnd 交点偏距判断；角度射线断面的 RayEnd 另作别用，不参与）
            Dim toeBeyond As Boolean = Not Double.IsNaN(toeR) AndAlso toeR > lastTopR + TOL_O
            If Not s.IsChineRay AndAlso Not Double.IsNaN(s.RayEndX) Then
                Dim clipR As Double = (s.RayEndX - s.X) * s.DirX + (s.RayEndY - s.Y) * s.DirY
                If clipR > lastTopR + TOL_O Then toeBeyond = True
            End If
            For ni As Integer = 0 To s.Nodes.Count - 1
                Dim p As SecNode = s.Nodes(ni)
                Dim o As Double = (p.X - s.X) * s.DirX + (p.Y - s.Y) * s.DirY
                Dim dz As Double = p.Z - s.DesignZ
                Dim k As Integer = CInt(Math.Round(s.SlopeSign * dz / sh))
                Dim nm As String = Nothing
                If Math.Abs(dz) < TOL_Z AndAlso Math.Abs(o) < TOL_O Then
                    nm = TAG_DESIGN
                ElseIf k >= 1 AndAlso Math.Abs(dz - s.SlopeSign * k * sh) < TOL_Z Then
                    If Math.Abs(o - ((k - 1) * (mh + BERME_W) + mh) * s.Scale) < TOL_O Then
                        ' 延伸：末级坡顶之后仍有节点（延伸级/cap 截断点）或坡口偏距越过本坡顶 → 不贴坡顶线标签
                        Dim extendTop As Boolean = (ni < s.Nodes.Count - 1) OrElse toeBeyond
                        If Not (k = MAX_LEVELS AndAlso extendTop) Then nm = TAG_TOP & k.ToString()
                    ElseIf Math.Abs(o - k * (mh + BERME_W) * s.Scale) < TOL_O AndAlso k < MAX_LEVELS Then
                        nm = TAG_BERME & (k + 1).ToString()
                    End If
                End If
                ' 几何标签（坡顶/马道/设计基点）：插值断面的坡口点偏距恰在特征偏距上，也会贴到对应级标签
                If nm IsNot Nothing Then AddFeatPoint(lines, lastOrder, curKey, nm, s, p, allowGap)
                ' 坡口点再归入坡口线：两条线在该点共用端点，消除线头空隙
                If p Is dayNode Then AddFeatPoint(lines, lastOrder, curKey, TAG_DAYLIGHT, s, p, allowGap)
            Next
        Next
        ' 坡顶线端点延伸到填挖交界零点：段首零点插入线首、段尾零点追加线尾。
        ' 只对每条 baseKey（如 "坡顶线1#2"）的首条（@0）插首点、末条（@最大序号）追加尾点；
        ' 由此在挖/填交界起坡/收坡处，坡顶线与坡口线一样落到设计纵线上，不留步长缺口。
        For Each key As String In New List(Of String)(lines.Keys)
            If Not key.StartsWith(TAG_TOP, StringComparison.Ordinal) Then Continue For
            Dim gid As Integer = GroupIdOfKey(key)
            If gid <= 0 Then Continue For
            Dim at As Integer = key.LastIndexOf("@"c)
            If at < 0 Then Continue For
            Dim idx As Integer = 0 : Integer.TryParse(key.Substring(at + 1), idx)
            Dim baseKey As String = key.Substring(0, at)
            Dim maxIdx As Integer = idx
            For Each k2 As String In lines.Keys
                If k2.StartsWith(baseKey & "@", StringComparison.Ordinal) Then
                    Dim i2 As Integer = 0
                    If Integer.TryParse(k2.Substring(baseKey.Length + 1), i2) Then maxIdx = Math.Max(maxIdx, i2)
                End If
            Next
            Dim pts As List(Of Point2d) = lines(key)
            If pts.Count = 0 Then Continue For
            If idx = 0 AndAlso zeroStart.ContainsKey(gid) Then pts.Insert(0, zeroStart(gid))
            If idx = maxIdx AndAlso zeroEnd.ContainsKey(gid) Then pts.Add(zeroEnd(gid))
        Next
        Return lines
    End Function

    ''' <summary>把一个节点按标签归入对应特征线（设计线全段连续；其余按段号分键、链序断线）。</summary>
    Private Shared Sub AddFeatPoint(lines As Dictionary(Of String, List(Of Point2d)),
                                    lastOrder As Dictionary(Of String, Integer),
                                    curKey As Dictionary(Of String, String),
                                    nm As String, s As SlopeSection, p As SecNode,
                                    Optional allowGap As Boolean = False)
        Dim baseKey As String = If(nm = TAG_DESIGN, nm, nm & "#" & s.GroupId.ToString())
        Dim prevOrder As Integer = -1
        Dim key As String = Nothing
        Dim cont As Boolean = False
        If nm = TAG_DESIGN Then
            cont = lastOrder.ContainsKey(baseKey)
            If cont Then key = curKey(baseKey)
        ElseIf lastOrder.TryGetValue(baseKey, prevOrder) Then
            ' 只有坡口线在 chine 模式跳过空坡口点断面续接（凹角处 D1→角度射线→D2 过渡）；
            ' 马道线/各级坡顶线必须严格按链序连接——遇缺该级节点的断面即断线、重新起线，
            ' 绝不能从上一段边坡的马道线/边坡线末端直接跨越缺节点断面连到下一段。
            Dim useGap As Boolean = allowGap AndAlso (nm = TAG_DAYLIGHT)
            If useGap OrElse s.Order - prevOrder = 1 Then
                cont = True
                key = curKey(baseKey)
            End If
        End If
        If Not cont Then
            Dim idx As Integer = 0
            Do While lines.ContainsKey(baseKey & "@" & idx.ToString())
                idx += 1
            Loop
            key = baseKey & "@" & idx.ToString()
            curKey(baseKey) = key
            lines(key) = New List(Of Point2d)()
        End If
        lines(key).Add(New Point2d(p.X, p.Y))
        lastOrder(baseKey) = s.Order
    End Sub

    ' ===== 绘图 =====

    ''' <summary>平面：标签法特征线 + 凹凸角放射渐变线（原坐标）。填方要素实体级青色，挖方随层。</summary>
    Private Sub DrawPlan(tr As Transaction, db As Database, btr As BlockTableRecord, secs As List(Of SlopeSection))
        For Each nm As String In {LAYER_TOE, LAYER_TOP, LAYER_BERME, LAYER_DESIGN, LAYER_RAY}
            TextHelper.EnsureLayer(db, tr, nm, 6, LineWeight.LineWeight005)
        Next
        ' 段号→是否填方：特征线 key 形如 "坡口线#段号@序号"，据此判定该段要素颜色。
        Dim groupFill As New Dictionary(Of Integer, Boolean)()
        For Each s As SlopeSection In secs
            If s.GroupId > 0 AndAlso Not groupFill.ContainsKey(s.GroupId) Then groupFill(s.GroupId) = s.IsFill
        Next
        ' 被角度射线裁掉坡口点/缺节点的断面仍留在链中，特征线按同段跳过空断面续接。
        Dim feats As Dictionary(Of String, List(Of Point2d)) = ExtractFeatures(secs, True)
        For Each kv As KeyValuePair(Of String, List(Of Point2d)) In feats
            If kv.Value.Count < 2 Then Continue For
            Dim nmLayer As String = LayerOf(kv.Key)
            ' 坡口线必须逐个经过每条射线末端的坡口点，不能抽稀：
            ' RDP(0.2) 会把锥面圆弧上近共线的密集射线末端点删掉，造成坡口线"跳着连"、不接每条射线。
            Dim pts As List(Of Point2d) = If(nmLayer = LAYER_TOE,
                                             New List(Of Point2d)(kv.Value),
                                             GeometryHelper.RdpSimplify(kv.Value, 0.2))
            ' 设计线（无段号）保持随层；边坡要素（坡口/坡顶/马道）按段挖填着色
            Dim aci As Short = 0
            Dim gid As Integer = GroupIdOfKey(kv.Key)
            If gid > 0 AndAlso groupFill.ContainsKey(gid) AndAlso groupFill(gid) Then aci = FILL_ACI
            DrawPolyline2d(btr, tr, db, nmLayer, pts, aci)
        Next
        ' 平面绘制所有射线（射线 dt，桩号升序）：终点按 dt 记录坐标——
        '   常规断面 = 坡口点 xy 投影；chine 区间断面 = 与角度射线的交点；
        '   角度射线 = 凹点到 D1/D2 距离较大者。填方射线青色，挖方/未定随层。
        For Each r As SlopeRay In _raysDt
            Dim aci As Short = If(r.CutFill = "填方", FILL_ACI, CShort(0))
            DrawPolyline2d(btr, tr, db, LAYER_RAY,
                           New List(Of Point2d) From {New Point2d(r.Sx, r.Sy), New Point2d(r.Ex, r.Ey)}, aci)
        Next
    End Sub

    ''' <summary>从特征线 key（如 "坡口线#2@0"）解析段号；设计线 "设计线@0"、无段号者返回 0。</summary>
    Private Shared Function GroupIdOfKey(key As String) As Integer
        Dim p As Integer = key.IndexOf("#"c)
        If p < 0 Then Return 0
        Dim rest As String = key.Substring(p + 1)
        Dim e As Integer = rest.IndexOfAny(New Char() {"@"c})
        If e >= 0 Then rest = rest.Substring(0, e)
        Dim gid As Integer = 0
        If Integer.TryParse(rest, gid) Then Return gid
        Return 0
    End Function

    Private Shared Function LayerOf(name As String) As String
        Dim base As String = name
        Dim p As Integer = name.IndexOfAny(New Char() {"#"c, "@"c})
        If p >= 0 Then base = name.Substring(0, p)
        If base = TAG_DESIGN Then Return LAYER_DESIGN
        If base = TAG_DAYLIGHT Then Return LAYER_TOE
        If base.StartsWith(TAG_TOP, StringComparison.Ordinal) Then Return LAYER_TOP
        Return LAYER_BERME
    End Function

    ''' <summary>立面图：地面线、设计线、坡口高程线、各级坡顶（马道）高程线，交给 SectionPlotter。</summary>
    Private Sub DrawElevation(tr As Transaction, db As Database, btr As BlockTableRecord,
                              secs As List(Of SlopeSection), ox As Double, oy As Double)
        Dim curves As New List(Of SectionPlotter.ProfileCurve)()
        ' 地面线/设计线属路线本身，跨段连续不断开
        curves.AddRange(CurvesOf(secs, Function(s) If(Double.IsNaN(s.GroundZ), New Double?(), New Double?(s.GroundZ)), LAYER_GROUND, 8))
        curves.AddRange(CurvesOf(secs, Function(s) New Double?(s.DesignZ), LAYER_DESIGN, 3))
        ' 坡口高程线/各级马道高程线属边坡实体，挖填切换处按段断开；填方段青色（专用图层），挖方原色。
        ' 坡口线跳过无坡口点断面（S1~S2 区间被截断者）继续连接，与平面坡口线一致
        curves.AddRange(CurvesOf(secs, Function(s) If(Double.IsNaN(s.ToeZ), New Double?(), New Double?(s.ToeZ)), LAYER_TOE, 1, True, True, FILL_ACI))
        For j As Integer = 1 To MAX_LEVELS - 1
            Dim jj As Integer = j
            curves.AddRange(CurvesOf(secs, Function(s) LevelZ(s, jj), LAYER_BERME, 5, True, False, FILL_ACI))
        Next
        SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, GLOBAL_WIDTH)
    End Sub

    ''' <summary>第 k 级坡顶线（坡顶线{k}）高程：仅当断面节点链确实到达该级偏距+高程（延伸段无马道，k 只到 MAX_LEVELS-1）。</summary>
    Private Shared Function LevelZ(s As SlopeSection, k As Integer) As Double?
        If Not s.IsCut AndAlso Not s.IsFill Then Return Nothing
        Dim sh As Double = If(s.IsCut, STEP_H, STEP_H_FILL)
        Dim sm As Double = If(s.IsCut, SLOPE_M, SLOPE_M_FILL)
        Dim mh As Double = sm * sh
        Dim wantO As Double = ((k - 1) * (mh + BERME_W) + mh) * s.Scale
        Dim wantZ As Double = s.DesignZ + s.SlopeSign * k * sh
        For Each n As SecNode In s.Nodes
            Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
            If Math.Abs(o - wantO) < TOL_O AndAlso Math.Abs(n.Z - wantZ) < TOL_Z Then
                Return New Double?(n.Z)
            End If
        Next
        Return Nothing
    End Function

    ''' <summary>按链序 Order 生成里程-高程曲线；值缺失、链序不连续或（可选）边坡段切换即断线。
    ''' allowSkipNoValue=True（chine 坡口线）时跳过无值断面但不打断曲线。
    ''' cutAci>0 时填方段换用"图层名_填"专用图层并着该色（青），与挖方原色图层分离。</summary>
    Private Shared Function CurvesOf(secs As List(Of SlopeSection), getZ As Func(Of SlopeSection, Double?),
                                     layerName As String, aci As Short,
                                     Optional splitByGroup As Boolean = False,
                                     Optional allowSkipNoValue As Boolean = False,
                                     Optional cutAci As Short = 0) As List(Of SectionPlotter.ProfileCurve)
        Dim out As New List(Of SectionPlotter.ProfileCurve)()
        Dim pts As New List(Of SectionPlotter.ProfilePoint)()
        Dim prevOrder As Integer = -1
        Dim prevGroup As Integer = -1
        Dim segIsFill As Boolean = False
        For Each s As SlopeSection In secs
            Dim z As Double? = getZ(s)
            If allowSkipNoValue AndAlso Not z.HasValue Then Continue For
            Dim brk As Boolean = Not z.HasValue OrElse (Not allowSkipNoValue AndAlso prevOrder >= 0 AndAlso s.Order - prevOrder > 1) _
                                 OrElse (splitByGroup AndAlso prevGroup >= 0 AndAlso s.GroupId <> prevGroup)
            If brk Then
                If pts.Count >= 2 Then
                    If cutAci > 0 AndAlso segIsFill Then
                        out.Add(New SectionPlotter.ProfileCurve(pts, layerName & "_填", cutAci))
                    Else
                        out.Add(New SectionPlotter.ProfileCurve(pts, layerName, aci))
                    End If
                End If
                pts = New List(Of SectionPlotter.ProfilePoint)()
            End If
            If z.HasValue Then pts.Add(New SectionPlotter.ProfilePoint(CDec(s.Station), CDec(z.Value)))
            prevOrder = s.Order
            prevGroup = s.GroupId
            segIsFill = s.IsFill
        Next
        If pts.Count >= 2 Then
            If cutAci > 0 AndAlso segIsFill Then
                out.Add(New SectionPlotter.ProfileCurve(pts, layerName & "_填", cutAci))
            Else
                out.Add(New SectionPlotter.ProfileCurve(pts, layerName, aci))
            End If
        End If
        Return out
    End Function

    ''' <summary>路线纵线节点与放坡参数落 JSON（同文件夹同名）。</summary>
    Private Function SaveJson(db As Database, verts As List(Of Point3d), nodeZ As Double(), secCount As Integer) As String
        Dim path As String = IO.Path.ChangeExtension(db.Filename, ".json")
        If String.IsNullOrEmpty(IO.Path.GetDirectoryName(path)) Then Return "(图纸未保存到磁盘，跳过 JSON)"
        Dim sb As New StringBuilder()
        sb.AppendLine("{")
        sb.AppendLine("  ""side"": ""right"",")
        sb.AppendLine("  ""designZMode"": ""terrain+15"",")
        sb.Append("  ""slopeParams"": { ""slopeM"": ").Append(J(SLOPE_M))
        sb.Append(", ""stepH"": ").Append(J(STEP_H))
        sb.Append(", ""slopeMFill"": ").Append(J(SLOPE_M_FILL))
        sb.Append(", ""stepHFill"": ").Append(J(STEP_H_FILL))
        sb.Append(", ""bermeW"": ").Append(J(BERME_W))
        sb.Append(", ""maxLevels"": ").Append(MAX_LEVELS)
        sb.Append(", ""concaveMode"": ""chine""")
        sb.Append(", ""setbackW"": 0")
        sb.Append(", ""maxFanAngle"": ").Append(J(MAX_FAN_ANGLE_DEG))
        sb.AppendLine(", ""sectionCount"": " & secCount & " },")
        sb.AppendLine("  ""nodes"": [")
        Dim station As Double = 0.0
        For i As Integer = 0 To verts.Count - 1
            If i > 0 Then station += Math.Sqrt((verts(i).X - verts(i - 1).X) ^ 2 + (verts(i).Y - verts(i - 1).Y) ^ 2)
            Dim g As Decimal? = _model.ElevateAt(CDec(verts(i).X), CDec(verts(i).Y))
            sb.Append("    { ""no"": ").Append(i + 1)
            sb.Append(", ""x"": ").Append(J(verts(i).X))
            sb.Append(", ""y"": ").Append(J(verts(i).Y))
            sb.Append(", ""station"": ").Append(J(station))
            sb.Append(", ""designZ"": ").Append(J(nodeZ(i)))
            sb.Append(", ""groundZ"": ").Append(If(g.HasValue, J(CDbl(g.Value)), "null"))
            sb.Append(" }")
            sb.AppendLine(If(i < verts.Count - 1, ",", ""))
        Next
        sb.AppendLine("  ]")
        sb.AppendLine("}")
        IO.File.WriteAllText(path, sb.ToString(), New UTF8Encoding(False))
        Return path
    End Function

    ' ===== 几何辅助 =====

    Private Shared Function SegNormal(ax As Double, ay As Double, bx As Double, by As Double) As Vector2d
        Dim dx As Double = bx - ax : Dim dy As Double = by - ay
        Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
        If len <= Eps Then Return New Vector2d(1.0, 0.0)
        Return New Vector2d(dy / len, -dx / len)
    End Function

    Private Shared Function IsConcaveRight(a As Point3d, v As Point3d, b As Point3d) As Boolean
        Dim tAx As Double = v.X - a.X : Dim tAy As Double = v.Y - a.Y
        Dim lA As Double = Math.Sqrt(tAx * tAx + tAy * tAy)
        Dim tBx As Double = b.X - v.X : Dim tBy As Double = b.Y - v.Y
        Dim lB As Double = Math.Sqrt(tBx * tBx + tBy * tBy)
        If lA <= Eps OrElse lB <= Eps Then Return False
        Return (tAx / lA) * (tBy / lB) - (tAy / lA) * (tBx / lB) < -Eps
    End Function

    Private Shared Function IsStraight(a As Point3d, v As Point3d, b As Point3d) As Boolean
        If IsConcaveRight(a, v, b) Then Return False
        Return Math.Abs(SignedAngle(SegNormal(a.X, a.Y, v.X, v.Y), SegNormal(v.X, v.Y, b.X, b.Y))) < 1.0E-4
    End Function

    Private Shared Function SignedAngle(a As Vector2d, b As Vector2d) As Double
        Dim cr As Double = a.X * b.Y - a.Y * b.X
        Dim dt As Double = a.X * b.X + a.Y * b.Y
        Return Math.Atan2(cr, dt)
    End Function

    ''' <summary>
    ''' 凸角外楔角等分数：包含两端方向，相邻射线间隔不超过 MAX_FAN_ANGLE，
    ''' 并用 MIN_FAN_RAYS / MAX_FAN_RAYS 钳制作为兜底。
    ''' </summary>
    Private Shared Function ConvexFanCount(sweep As Double) As Integer
        Dim sw As Double = Math.Abs(sweep)
        If sw <= Eps Then Return MIN_FAN_RAYS
        Dim cells As Integer = Math.Max(1, CInt(Math.Ceiling(sw / MAX_FAN_ANGLE - 1.0E-9)))
        Return Math.Min(MAX_FAN_RAYS, Math.Max(MIN_FAN_RAYS, cells))
    End Function

    Private Shared Function Rot(v As Vector2d, ang As Double) As Vector2d
        Dim c As Double = Math.Cos(ang) : Dim s As Double = Math.Sin(ang)
        Return New Vector2d(v.X * c - v.Y * s, v.X * s + v.Y * c)
    End Function

    Private Shared Function Nearest(pt As Point3d, secs As List(Of SlopeSection)) As SlopeSection
        Dim best As SlopeSection = secs(0)
        Dim bestD As Double = Double.MaxValue
        For Each s As SlopeSection In secs
            Dim dd As Double = (s.X - pt.X) ^ 2 + (s.Y - pt.Y) ^ 2
            If dd < bestD Then bestD = dd : best = s
        Next
        Return best
    End Function

    ''' <summary>点取位置是否为平面转折点：角点处会布置多条扇形/锥面射线断面（IsFan=True，基点重合于顶点），
    ''' 若附近有 IsFan 断面即判为凸点/凹点，禁止出单张横断面。</summary>
    Private Shared Function IsTurnPointAt(pt As Point3d, secs As List(Of SlopeSection)) As Boolean
        Dim lim2 As Double = SAMPLE_STEP * SAMPLE_STEP
        For Each s As SlopeSection In secs
            If s.IsFan AndAlso (s.X - pt.X) ^ 2 + (s.Y - pt.Y) ^ 2 <= lim2 Then Return True
        Next
        Return False
    End Function

    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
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

    Private Shared Function ReadPolyline(db As Database, lineId As ObjectId) As Polyline
        Dim pl As Polyline = Nothing
        Using ro As Transaction = db.TransactionManager.StartTransaction()
            If lineId.IsValid AndAlso Not lineId.IsErased Then
                pl = CType(ro.GetObject(lineId, OpenMode.ForRead), Polyline)
            End If
            ro.Commit()
        End Using
        Return pl
    End Function

    Private Shared Sub DrawPolyline2d(btr As BlockTableRecord, tr As Transaction, db As Database,
                                      layerName As String, pts As List(Of Point2d),
                                      Optional aci As Short = 0)
        If pts.Count < 2 Then Return
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, pts(i), 0.0, 0.0, 0.0)
        Next
        pl.ConstantWidth = GLOBAL_WIDTH
        pl.LayerId = TextHelper.EnsureLayer(db, tr, layerName)
        ' 实体级颜色：填方要素强制青色（同图层上挖填混存时按实体着色）；0=随层
        If aci > 0 Then pl.ColorIndex = aci
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    Private Shared Function J(v As Double) As String
        Return v.ToString("0.####", CultureInfo.InvariantCulture)
    End Function

End Class
