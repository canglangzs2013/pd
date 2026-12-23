Imports System.Collections.Generic
Imports System.Data
Imports System.Diagnostics
Imports System.Globalization
Imports System.Linq
Imports System.Text
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports DataTable = System.Data.DataTable
Imports DataColumn = System.Data.DataColumn

''' <summary>
''' 命令：wfpsw  沿设计纵线放坡（挖填均处理）。一条主线（全部在本文件）：
''' 0) 提示用户选择设计纵线（放坡基准线，须已用 HW_slope 设置过各节点设计高程）→ 读顶点 verts；
''' 1) 校验该纵线是否有效：从设计纵线 XData 读取节点设计高程（程序名 HW_slope，
'''    成对存放"节点编号+节点设计高程"）；无此数据、程序名不符、节点高程数量与当前节点数
'''    不一致（增删过节点但没重设）、或节点编号不完整时弹窗提示纵线无效并终止；
''' 2) 校验通过才弹出放坡参数窗口（Form_SlopeParams）：挖方 dt_slope_W / 填方 dt_slope_T
'''    各自逐级设置"坡度 1:m 的 m + 该级马道宽"，行数即级数，另有两个开关决定是否进行挖方/填方；
'''    窗口初始化自动读图纸所在文件夹的参数 json（无/无效则载入内置默认），可保存/导入；
'''    点取消则命令结束。以下计算全程使用这套参数（不再有内置写死的坡比/马道）；
''' 3) 载入地形数模 → BuildDesignLineTable 建 dt_design_line（设计纵线节点表：id/节点标号/节点x/节点y/
'''    地形z（数模查询）/设计高程z/折点类型（凸点/凹点/空）），射线起点等按桩号从本表插值查询；
'''    然后沿设计纵线逐桩号（步长 RayStep）作法向横断面放坡。
''' 3) FindZeroPoints 求填挖交界零点 → FirstZeroOnTurn 校验（零点落在凸点/凹点上则弹窗并终止，
'''    保证桩号性质四类互斥：普通点（零点）/普通点（非零点）/凹点/凸点）→ BuildSlopeGroups 生成 dt_slope_group
'''    （边坡标号 / 同类型编号 / 边坡名称 / 起止桩号 / 边坡类型 / 起止 xy / 沿纵线三维长度）；
''' 4) 射线 dt：4.1 InsertZeroPointRays（先插零点射线，长度 0、终点=起点）→ 4.2~4.4 BuildRaysDt
'''    （法向射线按 0.5m 步长，与已有射线桩号距离不足 0.5m 者不插；凹点只插 1 条凹点截断射线 AJ，
'''    方向按真/视倾角公式 φ=arctan[(g_a−g_b)/(g_a+g_b)·tanβ]（g=前后段第一级坡率，两侧相等即角平分线）；
'''    凸角二选一：圆弧=扇形 2~36 条；锥坡=虚拟射线法 T1（凸点起始）/TJ（凸点截断射线，方向同真/视倾角公式）/
'''    T2（凸点终止）+ 虚拟平行射线（前后组均 0.5m 间距），
'''    断面即时预计算并置"是否已计算=Y"，坡口越过凸点截断平面者在交点截断；两组虚拟射线的临界射线即 D1/D2）
'''    → 4.6 SortRaysDt（桩号升序、同桩号按射线编号升序；编号布设时定死——凸点锥角 T1/前组虚拟/TJ/后组虚拟/T2 连续编号，
'''      虚拟射线按其终点在设计纵线上的投影桩号（xy）升序；末尾校验主键 (桩号, 射线编号) 唯一，重复即提示并终止）；
''' 5) 断面链：ComputeSections 按射线 dt 的桩号逐条遍历，只算"是否已计算=N"且非棱线射线（AJ/TJ）的射线
'''    （零点射线不计算；AJ/TJ 留到凹点/凸点阶段统一算）；
'''    凹点阶段：TrimChineOvershoot 窗口截断（截断射线补标"法向射线（无坡口点）"）→ InsertChineBoundaryRays
'''    在相邻法向射线与无坡口点射线之间插值"坡口距离=截断平面距离"的临界桩号（后段侧=A1、前段侧=A2，
'''    性质=法向射线（凹点临界补插射线））→
'''    AJ 终点=A1 坡口点 AD1、第二终点=A2 坡口点 AD2 → 按临时放坡参数（Scale=1/g_ridge，棱线视坡率口径：
'''    g_ridge=g_a·sin(β−φ)=g_b·sin(β+φ)，坡率更缓、马道更宽、级高不变）计算马道点/边坡点、忽略坡口点
'''    （TrimAngleRaySection）；坡口折线凹点处经 AJ 终点衔接（规格：凹点处依此为 S1、AJ 终点、S2）；
'''    凸点阶段：TJ 终点=D1 坡口点 TD1、第二终点=D2 坡口点 TD2 → 同临时放坡参数算法；
'''    节点表 dt_nodes（SecNode：编号/x/y/z/性质/等级/分段编号）采用"向后装填"——只有算出下一个节点，
'''    才装入上一节点的坐标与性质；末级边坡点之后需按同坡度延伸交地时该点舍弃（延伸段共线，坡面形状不变）；
''' 6) 出图：DrawPlan（射线层绘制所有长度>0 的射线（零长射线跳过）+ 按 dt_slope_group 分段依次连射线终点的
'''    坡口线 + 按 dt_nodes 分级起线的坡顶线/马道线）、DrawElevation（复用 SectionPlotter）；
'''    不再自动生成 json（参数由参数窗口保存）；
'''    7) 坡口线：每段挡墙取本段射线 dt 的终点坐标依次连线（仅跳过无坡口点；AJ/TJ 终点参与，
'''      与相邻临界射线终点重合、由连续重复点去重消除）；
'''    8) 坡顶线/马道线：从 dt_nodes 按性质+等级+分段编号逐条起线，每段边坡、每一级都重新起线，
'''    某级在段内断开时按分段编号拆成多条。
''' 射线 dt 列序：桩号 / 起点x / 起点y / 长度 / 终点x / 终点y / 方向 / 桩号性质 / 射线性质 /
'''   射线编号 / 是否已计算。桩号性质：普通点（零点）/ 普通点（非零点）/ 凹点 / 凸点；
'''   射线性质（十一类）：法向射线 / 角度射线（凸点扇形）/ 凹点截断射线 / 凸点截断射线 /
'''   法向射线（无坡口点）/ 法向射线（马道补插）/ 法向射线（边坡补插）/ 法向射线（凹点临界补插射线）/
'''   法向射线（凸点起始）/ 法向射线（凸点终止）/ 法向射线（凸点虚拟）。
'''   终点：常规断面=坡口点 xy 投影；凹点窗口内被截断面=与截断平面交点；
'''   棱线 AJ=AD1（第二终点 AD2）、TJ=TD1（第二终点 TD2）。不设填挖性质列——需判挖/填时按桩号查 dt_slope_group（GroupAtStation）。
''' 放坡参数：逐级取自 dt_slope_W / dt_slope_T（每级坡比 m、马道宽），每级坡高挖/填分别可调（默认挖 8m、填 10m），
''' 走完设定级数（含末级马道）后按末级坡度继续延伸到地面；马道中途交地即在交地点收口（马道宽度不足照收）。
''' 放坡起点即设计纵线本身（无偏移），断面沿纵线各桩号的法向逐级与地面求交。
''' 挖填切换处各自独立成段（= dt_slope_group 的分段），坡口/马道/边坡线按段重新起线。
''' 平/立面/横断面统一配色：设计纵线黄色（ACI 2）、挖方洋红（ACI 6）、填方青色（ACI 4）。
''' 凹角固定采用锥角 chine：凹点只插一条凹点截断射线 AJ（截断范围同法向射线，按数模边界收口），凹点不布法向射线；
'''   凹点窗口内被截断的断面性质=法向射线（无坡口点）；A1/A2 临界补插射线性质=法向射线（凹点临界补插射线），
'''   终点=坡口点、参与坡口折线；AJ 按临时放坡参数（Scale=1/g_ridge 视坡率口径）算各级坡顶/马道点，
'''   斜接点接入平面坡顶线/马道线（凹角处跨过被截断缺级断面续接，形成外凸 V 形）。
''' 凸角外楔角扇形断面的射线数按最大角度间隔 5° 自适应，并以 2~36 条内置上下限兜底。
''' wftrimraysec 指定桩号出单张横断面、hwsec 三维剖切：都用 CutDesignProfile 直接切图上三维线取设计线，
'''   地面线查数模，两个命令同一把尺子（不再取最近轮廓、不再重建设计三角网）。
''' 工程量：画立面图时在同一事务内直接出表（不再询问用户），唯一算法为两曲面叠合法；
'''   表位取立面框右侧 8m、顶部与立面框顶对齐，单列自上而下依次为"挖填方量 / 坡面面积 / 马道面积"。
''' 算量代码（两曲面叠合法、表构建与出表）在 SlopeQuantity.vb，与本文件同为一个 Partial 类。
''' </summary>
Partial Public Class Command_SweepSlope

    ' ===== 图层（HW_模块_对象） =====
    Private Const LAYER_TOE As String = "HW_地形剖切_坡口线"
    Private Const LAYER_TOP As String = "HW_地形剖切_坡顶线"
    Private Const LAYER_BERME As String = "HW_地形剖切_马道线"
    ''' <summary>设计纵线图层（剖面图绘制设计纵线时复用同名图层，保证平/立/横/剖面一致）。</summary>
    Friend Const LAYER_DESIGN As String = "HW_地形剖切_设计线"
    Private Const LAYER_GROUND As String = "HW_地形剖切_地面线"
    Private Const LAYER_RAY As String = "HW_地形剖切_断面射线"

    ' 平面特征线标签（易懂中文，与图层名呼应）：设计线/坡口线/坡顶线{k}/马道线{k}
    Private Const TAG_DESIGN As String = "设计线"
    Private Const TAG_DAYLIGHT As String = "坡口线"
    Private Const TAG_TOP As String = "坡顶线"
    Private Const TAG_BERME As String = "马道线"

    ' dt_nodes 节点表的两列：Kind=节点在断面里的角色（只有 4 个），Rel=该点与地形的关系（只有 3 个）。
    ' 设计与放坡两种算法共用：算法只决定链的长短，不新增角色。
    Private Const KD_DESIGN As String = "设计点"
    Private Const KD_SLOPE As String = "边坡点"
    Private Const KD_BERME As String = "马道点"
    Private Const KD_TOE As String = "坡口点"

    ' SecNode.Rel 取值（与地关系）：只看该点相对地面的位置，与角色无关
    Private Const REL_IN As String = "入土"      ' 坡面在地面以下（挖方侧，要挖掉）
    Private Const REL_OUT As String = "出土"     ' 坡面在地面以上（填方侧，要填上）
    Private Const REL_NONE As String = "未接地"  ' 无地形覆盖，或被角部截断平面切掉：不是真交地点
    Private Const REL_TOL As Double = 0.02       ' 判「正好贴地」（真坡口）的高差容差(m)

    ' SecNode.Src 取值（来源）：这个点是怎么来的，与角色、与地关系三者互相独立
    Private Const SRC_CALC As String = "常规"    ' 按放坡参数一级一级算出来的点
    Private Const SRC_EXT As String = "延伸"     ' 超过设定级数后按末级坡度继续外放的点
    Private Const SRC_CUT As String = "截断"     ' 被角部截断平面 / cap 截断后补出来的点

    ' 射线 dt 的"桩号性质"列取值：每个桩号点必属且仅属其一（零点/普通点/凹点/凸点，互不重叠）
    Private Const SK_ZERO As String = "普通点（零点）"     ' 填挖交界零点（射线长度 0，不参与断面计算）
    Private Const SK_NORMAL As String = "普通点（非零点）" ' 常规法向射线桩号（含各类补插桩号：A1/A2、马道/边坡补插）
    Private Const SK_CONCAVE As String = "凹点"            ' 凹角：仅 1 条凹点截断射线 AJ
    Private Const SK_CONVEX As String = "凸点"             ' 凸角：扇形多条角度射线（锥角模式为 T1/TJ/T2+虚拟射线）

    ' 射线 dt 的"射线性质"列取值（规格·射线 dt 数据结构，十一类互斥）：
    '   法向射线               —— 沿设计纵线每 RayStep 布出的常规断面；
    '   角度射线               —— 凸点圆弧过渡的扇形放射断面 TSJ；
    '   凹点截断射线           —— 凹点棱线 AJ：方向按真/视倾角公式由前后段第一级坡率定（两侧相等即角平分线），
    '                          桩号性质=凹点；
    '   凸点截断射线           —— 凸点棱线 TJ：锥角过渡，方向同真/视倾角公式，桩号性质=凸点；
    '   法向射线（无坡口点）—— 凹点窗口内被截断到凹点截断平面的断面，桩号性质=普通点，
    '                          终点不是真坡口点，平面图不参与坡口折线；
    '   法向射线（马道补插） —— 断面链算完后，坡口偏距跨过某级马道偏距时补插的临界断面；
    '                          桩号性质=普通点（非零点），终点=该特征点处坡口，进坡口折线。
    '   法向射线（边坡补插） —— 断面链算完后，坡口偏距跨过某级坡顶偏距时补插的临界断面；
    '                          桩号性质=普通点（非零点），终点=该特征点处坡口，进坡口折线。
    '   法向射线（凹点临界补插射线）—— 凹点两侧"到截断平面距离=到坡口点距离"的临界桩号断面：
    '                          后段侧 A1、前段侧 A2，桩号性质=普通点（非零点），终点=坡口点，
    '                          坡口折线依次连到 A1、A2。
    '   法向射线（凸点起始/凸点终止） —— 凸角选锥角（虚拟射线法）时，位于凸点的两条射线 T1/T2
    '                          （T1 平行前段法向、T2 平行后段法向，均朝放坡方向）；桩号性质=凸点。
    '   法向射线（凸点虚拟） —— 凸角锥坡虚拟射线：从凸点沿纵线按 0.5m 偏移（前组沿前段前进方向、
    '                          后组沿纵线逆后段走向）、方向平行 T1/T2 的虚拟断面；坡口越过凸点
    '                          截断平面（过凸点、含凸点截断射线 TJ 的竖直平面）者在交点截断（起点改交点、
    '                          舍弃交点之前的节点、保留交点到坡口段）；桩号性质=凸点、桩号=凸点桩号；
    '                          两组的临界射线（坡口恰在截断平面上，坡口点即 TD1/TD2；临界射线本身不入射线表）。
    Private Const RK_NORMAL As String = "法向射线"
    Private Const RK_ANGLE As String = "角度射线"
    Private Const RK_CHINE_TRIM As String = "凹点截断射线"
    Private Const RK_CONVEX_TRIM As String = "凸点截断射线"
    Private Const RK_NO_TOE As String = "法向射线（无坡口点）"
    Private Const RK_BERM_FILL As String = "法向射线（马道补插）"
    Private Const RK_SLOPE_FILL As String = "法向射线（边坡补插）"
    Private Const RK_CHINE_CRITICAL As String = "法向射线（凹点临界补插射线）"
    Private Const RK_MITER_START As String = "法向射线（凸点起始）"
    Private Const RK_MITER_END As String = "法向射线（凸点终止）"
    Private Const RK_MITER_VIRTUAL As String = "法向射线（凸点虚拟）"
    Private Const RK_MT_BERM_FILL As String = "法向射线（凸点锥角虚拟射线马道补插）"
    Private Const RK_MT_SLOPE_FILL As String = "法向射线（凸点锥角虚拟射线边坡补插）"

    ''' <summary>棱线（AJ/TJ）方向角 φ 的归零阈值（度）：|φ| 小于该值按 0 处理，即回到角平分线。</summary>
    Private Const RIDGE_PHI_ZERO_DEG As Double = 1.0
    ''' <summary>棱线视坡率死区下限：sin(β−φ) 或 sin(β+φ) 小于该值时降级为竖直截断平面（角平分线），并提示用户。</summary>
    Private Const RIDGE_MIN_SIN As Double = 0.2

    ' ===== 放坡参数（交接文档 v3 §8 的扩展：改为逐级可设，由 Form_SlopeParams 窗口给出）=====
    ' 挖方 dt_slope_W / 填方 dt_slope_T：每行 = 一级，含「坡度 1:m 的 m」和「该级马道宽度」，行数即级数；
    ' 每级坡高挖/填分别可调（默认挖 8m、填 10m）；各级马道（含末级）都参与计算，走完末级马道后按末级坡度继续外放至交地。
    ' 是否计算挖方/填方由 DoCut/DoFill 两个开关控制（SlopeSign：挖 +1、填 -1）。
    ''' <summary>本次计算的放坡参数（命令开始时由参数窗口确定，全部计算共用）。</summary>
    Private Shared _par As SlopeParams = SlopeParams.Defaults()
    ''' <summary>
    ''' 射线法采样步长(m)：沿设计线的法向射线布线间距，也是凸点锥坡虚拟射线的偏移间距（前后两组共用）。
    ''' 0.5 = 出图口径（当前统一值）；0.1 = 精细复核。改这里一处即可，全部射线法命令共用。
    ''' </summary>
    Private Shared RayStep As Double = 0.5
    ''' <summary>
    ''' 交地后继续搜索（马道尖灭）：true 时断面在设定级数内交地不收口——
    ''' 交地点只作本级坡口候选，该级马道按尖灭处理（宽度取 0 照收），坡面按理论偏距继续向外求下一级，
    ''' 直到走完设定级数；最终以最后一次交地点收口。raytoe 打开，其余命令默认关闭。
    ''' </summary>
    Friend Shared ContinueAfterToe As Boolean = False
    ''' <summary>平/立面/横断面/剖切剖面统一配色：设计纵线黄色=2。</summary>
    Friend Const DESIGN_ACI As Short = 2
    ''' <summary>平/立面/横断面统一配色：挖方要素（射线/坡口线/坡顶线/马道线）洋红=6。</summary>
    Private Const CUT_ACI As Short = 6
    ''' <summary>平/立面/横断面统一配色：填方要素（射线/坡口线/马道线/边坡线）青色=4。</summary>
    Private Const FILL_ACI As Short = 4
    ''' <summary>
    ''' 断面搜索按数模边界截断时，边界内退让距离(m)：射线有效截断长度 = 射线与 TIN 边界最远交点 − 该值。
    ''' 行进采样被 cap 限定在边界内退让处，查询点严格落在 TIN 覆盖区内，不碰边界边缘的数值抖动；
    ''' 2m 与 5m 无功能差别，取 2m 多保留搜索范围。射线不穿过边界（如起点已在界外）时无截断，走原兜底。
    ''' </summary>
    Private Const TIN_CAP_MARGIN As Double = 2.0
    ''' <summary>
    ''' 凹角角度射线水平拉长系数 1/cos(δ/2) 的 cos 下限（偏转角 δ 接近 180° 折返时的限幅）。
    ''' 取 cos(85°)，即拉长系数最大约 11.5，防止锐折返导致射线无限拉长。
    ''' </summary>
    Private Const CHINE_MIN_COS As Double = 0.08715574274765817
    ''' <summary>
    ''' 凹角处坡顶线/马道线允许跨过的"缺该级节点断面"数量上限（链序跨度）。
    ''' 凹点两侧 S1/S2 为相邻桩号间插值断面，中间被截断的断面通常只有 1~3 个；
    ''' 超过该跨度说明该级边坡早已在别处收口（不是凹角斜接），此时仍按原规则断线，避免长距离误连。
    ''' </summary>
    Private Const CHINE_BRIDGE_SPAN As Integer = 4
    ''' <summary>凹点窗口兜底裁剪范围：凹点两侧该桩号窗口内、坡口越过凹点截断平面的断面一律截断到交点。</summary>
    Private Const CHINE_TRIM_WINDOW As Double = 30.0
    ''' <summary>凸点锥坡单侧虚拟射线条数上限（防坡口始终不缩回时死循环），超限停止并在命令栏提示。</summary>
    Private Const MITER_MAX_N As Integer = 2000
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
    ' MarchLevel 采样按段长自适应：点数 = ceil(段长/间距)+1，钳下限。
    Private Const MARCH_SPACING As Double = 0.2  ' 最大采样间距(m)：窄尖坎宽度小于间距时会整段跳过穿零
    Private Const MARCH_N_MIN As Integer = 4     ' 点数下限：cap 截断后的超短段也要保证符号判定（段长≤0.6m 时取 4 点）
    Private Const BISECT_N As Integer = 24
    Private Const OFFSET_RANGE As Double = 30.0
    Private Const OFFSET_STEP As Double = 1.0
    ' 横断面地形线剖切范围（与 wfp3d 三维预览右下角横断面同一口径）：
    ' 未放坡侧固定外探 10m（实际再与中桩到横轴起点距离取大）；放坡侧到坡口节点偏距之外再外探 15m。
    Private Const GROUND_LEFT_PAD As Double = 10.0
    Private Const GROUND_RIGHT_PAD As Double = 15.0
    ' 立面随图角部横断面（凸/凹角截断射线）：排成一列横排，位于立面框下方，相邻两图横向净距
    Private Const CORNER_SEC_GAP As Double = 20.0
    Private Const CORNER_SEC_DROP As Double = 30.0
    ' 射线 id 标注（平面图射线末端，字高 0.1）与逐射线横剖面（立面图下方网格：仅边坡轮廓）的间距/字高
    Private Const RAY_ID_H As Double = 0.1
    Private Const RAY_SEC_GAP As Double = 10.0
    Private Const RAY_SEC_COL_GAP As Double = 8.0
    Private Const RAY_SEC_ROW_GAP As Double = 8.0
    Private Const RAY_SEC_TITLE_H As Double = 1.5
    ' 逐射线横剖面：顶/底高程标注字高、图名相对断面顶边的上移量
    Private Const RAY_SEC_ELEV_H As Double = 0.05
    Private Const RAY_SEC_TITLE_GAP As Double = 1.0
    Private Const TOL_O As Double = 0.05
    Private Const Eps As Double = 1.0E-9
    ''' <summary>水平距离小于此值（1µm）的坡段按垂直段（1:0）处理，走单点查数模分支。</summary>
    Private Const VERT_EPS As Double = 1.0E-6

    ' ===== 实例状态 =====
    Private _model As TerrainModel
    ''' <summary>放坡侧：False=设计纵线前进方向的右侧（默认），True=左侧；只影响法向取侧与凹/凸点判定。</summary>
    Private _sideLeft As Boolean = False
    ''' <summary>各凹角的参数：顶点、截断平面方向（AJ）、棱线射线断面，供凹点阶段求交裁剪。</summary>
    Private _chineCorners As New List(Of ChineCorner)()
    ''' <summary>各凸角锥角（虚拟射线法）的 TJ 与两侧临界射线记录，供棱线计算（ComputeRidgeSections）使用。</summary>
    Private _miterCorners As New List(Of MiterCornerInfo)()

    ' ===== hsec/wfp3d 跨命令断面缓存 =====
    ' 数模实例统一由 TinModelManager 单例持有，此处只缓存本次放坡算出的断面链与边坡段。
    Private Shared _cacheSecs As List(Of SlopeSection)
    ''' <summary>断面缓存来源图纸文件名（按图纸隔离；用通用 Filename 比较，不依赖平台原生指针）。</summary>
    Private Shared _cacheSourceFile As String = String.Empty

    ''' <summary>
    ''' 全局节点表 dt_nodes（新数据本体）：所有断面节点平铺为一张表，每行带 (桩号,射线编号) 外键。
    ''' 阶段一与断面链并存（断面计算完成后由 ExportNodesDt 双写），后续消费方逐个改读本表后即可删除断面链。
    ''' </summary>
    Private Shared _nodes As New List(Of SecNode)()

    ''' <summary>
    ''' 断面节点表（dt_nodes）的一行，列：节点编号 / 坐标x / 坐标y / 高程z / 节点性质 / 所属边坡等级。
    ''' 编号在断面内从 0 递增（截断重建后重排）；节点采用"向后装填"——只有算出下一个节点，
    ''' 上一节点的坐标与性质才装入本表；末级边坡点之后需按同坡度延伸才能交地时，该边坡点与其后的
    ''' 延伸中间点不装入（延伸段与末级坡面共线，坡面形状不变），平面坡顶线因此无需"虚假折点"过滤。
    ''' </summary>
    Private Class SecNode
        Public Num As Integer              ' 节点编号（同一断面内从 0 递增）
        Public X, Y, Z As Double           ' 坐标 x / y / 高程 z
        Public Kind As String = KD_DESIGN  ' 节点性质（角色）：设计点/边坡点/马道点/坡口点
        ''' <summary>与地关系：入土（坡面在地面以下）/出土（坡面在地面以上）/未接地（无地形或被截断平面切掉）。
        ''' 真交地点 = Kind=坡口点 且 Rel≠未接地；特征线、坡口线只认真交地点。</summary>
        Public Rel As String = ""
        ''' <summary>来源：常规（按放坡参数算出）/延伸（超设定级数继续外放）/截断（被截断平面切后补点）。
        ''' 与 Kind、Rel 互相独立，一个点可同时是「坡口点 + 未接地 + 截断」。</summary>
        Public Src As String = SRC_CALC
        Public Level As Integer = 0        ' 所属边坡等级（1 起算；0=无等级：设计点/坡口点）
        ''' <summary>同段同级边坡的特征线分段编号（1 起算，0=未参与特征线）：
        ''' 某一段边坡内部的某一级边坡可能有多段断开的马道线/边坡线，同一条折线内编号相同。</summary>
        Public SegNo As Integer = 0
        ''' <summary>关联键之桩号：所属射线在 dt_design_line 上的桩号（平铺为全局 dt_nodes 后定位断面用）。</summary>
        Public Station As Double = 0.0
        ''' <summary>关联键之射线编号：同一桩号处多根射线的序号，与桩号共同构成 (桩号,射线编号) 稳定外键。</summary>
        Public RayNo As Integer = 0
        ''' <summary>关联到射线对象（平铺表内部引用，重建断面视图时按 RayRef 还原主表行）。</summary>
        Public RayRef As SlopeRay = Nothing
        Public Sub New(x As Double, y As Double, z As Double)
            Me.X = x : Me.Y = y : Me.Z = z
        End Sub
    End Class

    ''' <summary>一个凹点（凹角）的记录：顶点、凹点截断平面（含棱线 AJ 的竖直平面）、棱线射线 AJ 与临界补插射线 A1/A2。</summary>
    Private Class ChineCorner
        Public Vx, Vy As Double
        ''' <summary>截断平面方向（凹点截断射线 AJ 的单位方向；规格：真/视倾角公式，两侧坡率相等时退化为角平分线）。</summary>
        Public BisX, BisY As Double
        ''' <summary>角平分线单位方向（备用口径：|φ|&lt;1° 归零或死区降级时 AJ 与其重合）。</summary>
        Public CornerBisX, CornerBisY As Double
        ''' <summary>棱线视坡率 g_ridge = g_a·sin(β−φ) = g_b·sin(β+φ)（AJ 断面水平拉长系数 = 1/g_ridge·视坡率口径；两值同时用于校验）。</summary>
        Public GRidgeA As Double = Double.NaN, GRidgeB As Double = Double.NaN
        ''' <summary>凹点截断射线（射线 dt 中的"凹点"射线），断面链计算得到后挂在 _secByRay。</summary>
        Public Ray As SlopeRay
        ''' <summary>凹点后一段侧临界补插射线 A1（坡口距离=截断平面距离，性质=法向射线（凹点临界补插射线））；无则 Nothing。</summary>
        Public RayA1 As SlopeRay
        ''' <summary>凹点前一段侧临界补插射线 A2（同上，前段侧）；无则 Nothing。</summary>
        Public RayA2 As SlopeRay
    End Class

    ''' <summary>凸点锥角（虚拟射线法）一个凸点的记录：棱线 TJ 与前后两组虚拟射线的临界射线，
    ''' 供棱线计算更新 TJ 终点（TD1/TD2）并按临时放坡参数计算马道点/边坡点。</summary>
    Private Class MiterCornerInfo
        ''' <summary>凸点桩号。</summary>
        Public Station As Double = 0.0
        ''' <summary>凸点截断射线 TJ（真/视倾角公式方向、性质=凸点截断射线、Scale=棱线视坡率口径）。</summary>
        Public TJ As SlopeRay
        ''' <summary>前组（平行 T1）临界射线（坡口恰在截断平面上，坡口点即 D1）；无则 Nothing。</summary>
        Public D1 As SlopeRay
        ''' <summary>后组（平行 T2）临界射线（坡口点即 D2）；无则 Nothing。</summary>
        Public D2 As SlopeRay
        ''' <summary>两侧沿棱线的视坡率（RidgePlaneDirection 回传，正常时两者相等；降级时按角平分线放大）。</summary>
        Public GRidgeA As Double = Double.NaN, GRidgeB As Double = Double.NaN
    End Class

    ''' <summary>
    ''' 一个交地点：射线与地面相交处。LeaveGround=True 表示坡面由地下穿出地面（真坡口点），
    ''' False 表示坡面被地面埋住（交地后继续搜索时的入地点，只备查、不出坡口线）。
    ''' </summary>
    Friend Class ToeHit
        Public O As Double                  ' 沿射线的偏距
        Public X As Double, Y As Double, Z As Double
        Public LeaveGround As Boolean
    End Class

    ''' <summary>
    ''' 射线 dt 的一行，列序：桩号 Station / 起点 Sx,Sy,Sz / 长度 Len_2d / 长度 Len_3d /
    ''' 终点 Ex,Ey,Ez / 方向 DirX,DirY / 桩号性质 / 射线性质 / 射线编号 RayNo / 射线是否已计算。
    ''' Sz：设计线上的点（射线起点）z，按当前桩号在存储节点高程的数组中插值查询；
    ''' Len_2d：射线二维长度（忽略起点与终点 z），暂时无用；Len_3d：射线三维长度，暂时无用；
    ''' 终点 Ex,Ey：坡口点 xy 投影（常规断面）；凹点窗口内被截断面=与凹点截断平面的交点；棱线 AJ=AD1、TJ=TD1；
    ''' Ez：由终点坐标 x,y 在数模查询得到——法向射线（无坡口点）的射线终点不是坡口点，其余射线终点就是坡口点；
    ''' 截断仍在二维平面做射线求交计算，忽略射线起点与终点的 z；
    ''' 不保留填挖性质列：需要判挖/填时按桩号从 dt_slope_group 查（GroupAtStation）。
    ''' </summary>
    Private Class SlopeRay
        Public Station As Double
        Public Sx As Double, Sy As Double
        ''' <summary>射线二维长度（忽略起点与终点 z），暂时无用。</summary>
        Public Len_2d As Double
        ''' <summary>射线三维长度，暂时无用。</summary>
        Public Len_3d As Double
        Public Ex As Double, Ey As Double
        Public DirX As Double, DirY As Double
        ''' <summary>起点 Sz：设计线上的点（射线起点）z，按当前桩号在设计纵线高程数组中插值。</summary>
        Public Sz As Double
        ''' <summary>终点 Ez：由终点 Ex,Ey 在数模查询得到（无坡口点断面的终点不是坡口点，也照查）；查不到为 NaN。</summary>
        Public Ez As Double = Double.NaN
        ''' <summary>射线第二终点：一般空；凹点截断射线 AJ=AD2（终点=AD1）、凸点截断射线 TJ=TD2（终点=TD1）。</summary>
        Public Ex2 As Double = Double.NaN, Ey2 As Double = Double.NaN, Ez2 As Double = Double.NaN
        ''' <summary>本条射线上全部交地点（按偏距升序）。交地后继续搜索时一条射线可有多个，
        ''' Ex/Ez 仍取最后一个；凹点/锥角双终点仍走 Ex2/Ez2，与本列表互不干扰。</summary>
        Public ToePts As New List(Of ToeHit)()
        ''' <summary>轮廓法终点序列（第1终点、第2终点……）：轮廓被地面分割成多段时，
        ''' 第1段终点、第2段起点、第3段终点……依此填入，供 dt坡口线 按 (桩号,射线编号,序号) 展开。</summary>
        Public EndPts As New List(Of ToeHit)()
        ''' <summary>桩号性质：普通点（零点）/ 普通点（非零点）/ 凹点 / 凸点（四类互斥，不重叠）。</summary>
        Public StationKind As String = SK_NORMAL
        ''' <summary>是否由马道点/边坡点补插出来的射线（wftrimray3）。</summary>
        Public InsertedFeat As Boolean = False
        ''' <summary>补插射线所属边坡段（由产生它的那条马道线/边坡线指定）：</summary>
        ''' <summary>组端桩号同时是两个边坡的端点，按桩号查会取错边坡，故由产生方直接给定。</summary>
        Public HintGrp As SlopeGroup = Nothing
        ''' <summary>射线性质：法向射线（常规断面）/ 角度射线（凸点扇形）/ 凹点截断射线（AJ 棱线）/
        ''' 凸点截断射线（TJ 棱线）/ 法向射线（无坡口点）（凹点窗口内被截断的断面）/
        ''' 法向射线（马道补插）/ 法向射线（边坡补插）/ 法向射线（凹点临界补插射线）（A1/A2）。</summary>
        Public Kind As String = RK_NORMAL
        ''' <summary>射线编号：同一凸点锥角处 T1/前组虚拟/TJ/后组虚拟/T2 布设时定死（T1=0 起连续），其余射线为 0；同桩号按此编号升序排列。</summary>
        Public RayNo As Integer = 0
        ''' <summary>凸点锥角虚拟射线所在直线与设计纵线（xy 平面）交点的桩号，布设时算好，供同组虚拟射线按升序编号。</summary>
        Public ProjSta As Double = Double.NaN
        ''' <summary>射线是否已计算：True=断面链已算出（预计算过的射线置 Y），False=待第 5 步计算。</summary>
        Public Computed As Boolean = False
        ''' <summary>射线 id：每次 SortRaysDt 后从 0 重排，仅用于配对顺序/数组定位，不作外键。</summary>
        Public Id As Integer = 0
        ''' <summary>射线收尾方式（Day/Cap/Clip/Max/None）：断面计算或凹角裁剪后由断面回填，取代断面层 TailState 的对外列。</summary>
        Public Tail As TailState = TailState.None

        ' ===== 断面计算所需的内部字段（不属于 dt 对外列，仅程序内部用） =====
        Public Scale As Double = 1.0             ' 水平拉长系数（棱线 AJ/TJ 按视坡率口径 = 1/g_ridge，其余 1.0）
        Public Cap As Double = Double.MaxValue   ' 断面外放截断长度（首次计算断面时并入数模边界截断长度）
        Public CapBndDone As Boolean = False     ' 数模边界截断长度是否已并入 Cap（每射线只算一次）
        Public IsFan As Boolean                  ' 角部放射断面（凸点扇形 TSJ）
        Public IsVertex As Boolean               ' 设计纵线顶点断面
        Public IsChine As Boolean                ' 凹点截断射线 AJ 断面
        Public IsMiter As Boolean                ' 凸点截断射线 TJ 断面（与 IsFan/IsChine 互斥）
        Public IsMiterStart As Boolean           ' 凸点锥坡起始射线 T1/T2（位于凸点、平行前/后段法向）
        Public IsMiterVirtual As Boolean         ' 凸点锥坡虚拟平行射线（0.5m 偏移、截断平面交点截断）
        ''' <summary>凹点临界补插侧别：0=非补插；1=A1（后段侧临界桩号）；2=A2（前段侧临界桩号）。</summary>
        Public ChineSide As Integer = 0
    End Class

    ''' <summary>
    ''' dt_slope_group 的一行（一段挡墙/边坡段）。列序：边坡标号 / 当前类型边坡编号 / 边坡名称 / 起始桩号 / 终止桩号 /
    ''' 边坡类型（挖方/填方）/ 起始桩号x / 起始桩号y / 终止桩号x / 终止桩号y / 边坡长度（沿设计纵线的三维长度）。
    ''' 分段依据：零点（填挖交界）与纵线起终点，同类型连续段合并为一段；坡口线按本表逐段绘制。
    ''' 边坡名称在本表准备的最后阶段统一回填：填方=T+当前类型边坡编号、挖方=W+当前类型边坡编号。
    ''' </summary>
    Private Class SlopeGroup
        Public No As Integer                ' 边坡标号（全局 1 起算，= SlopeSection.GroupId）
        Public TypeNo As Integer            ' 当前类型边坡编号（同类型内 1 起算）
        ''' <summary>边坡名称：填方=T+TypeNo、挖方=W+TypeNo（dt_slope_group 最后阶段回填，供预览标签与工程量各表直接取用）。</summary>
        Public Name As String = ""
        Public Type As String               ' 挖方 / 填方
        Public StartStation As Double
        Public EndStation As Double
        Public StartX As Double, StartY As Double
        Public EndX As Double, EndY As Double
        Public Len3D As Double              ' 沿设计纵线的三维长度
        Public ReadOnly Property IsFill As Boolean
            Get
                Return Type = "填方"
            End Get
        End Property
    End Class

    ''' <summary>
    ''' dt_design_line 的一行（设计纵线节点表）。列序：id / 节点标号 / 节点x / 节点y /
    ''' 地形z（数模查询，界外=NaN） / 设计高程z / 折点类型（凸点/凹点，默认空，仅记录凸点和凹点）。
    ''' 另存辅助列 Station（沿纵线累计桩号），供射线起点等按桩号插值查询——非规格 7 列，仅查询索引用。
    ''' 折点类型判定与射线布设同口径：凹点=IsConcaveRight、凸点=非直行且非凹点、直行与起终点为空。
    ''' </summary>
    Private Class DesignLineNode
        Public Id As Integer                ' 全表从 0 递增（= 节点标号，纵线节点序号）
        Public NodeNo As Integer            ' 节点标号
        Public X As Double                  ' 节点x
        Public Y As Double                  ' 节点y
        Public GroundZ As Double            ' 地形z（数模查询；节点在 TIN 范围外为 NaN）
        Public DesignZ As Double            ' 设计高程z（HW_slope 写入的节点设计高程）
        Public TurnKind As String = ""      ' 折点类型：凸点 / 凹点 / 空
        Public Station As Double            ' （辅助列）沿纵线累计桩号
    End Class

    ''' <summary>全部断面射线（按桩号升序、同桩号按射线编号升序），供平面绘图与断面链计算从头至尾遍历。</summary>
    Private _raysDt As List(Of SlopeRay)

    ''' <summary>dt_design_line：设计纵线节点表（规格第 1 步，数模载入后建表），射线起点等按桩号从本表插值查询。</summary>
    Private Shared _designLine As New List(Of DesignLineNode)()

    ''' <summary>dt_slope_group：按零点与纵线起终点划分的边坡段表（挖/填各成段），供分段绘坡口线与着色。
    ''' Shared 缓存：与 _cacheSecs 同生命周期，跨命令供 wfp3d 三维预览按段切换。</summary>
    Private Shared _groups As New List(Of SlopeGroup)()

    ''' <summary>断面缓存是否属于当前图纸（按 Filename 隔离；未存盘图纸活动唯一，判同）；无缓存或来源不符返回 False。</summary>
    Private Shared Function CacheMatches(db As Database) As Boolean
        If _cacheSecs Is Nothing OrElse _cacheSecs.Count = 0 Then Return False
        If db Is Nothing Then Return False
        Dim cur As String = db.Filename
        If String.IsNullOrEmpty(cur) Then Return True
        Return String.Equals(_cacheSourceFile, cur, StringComparison.OrdinalIgnoreCase)
    End Function

    ''' <summary>射线 → 已算断面。凹点/凸点阶段预计算与第 5 步断面链计算共用，同一射线只算一次。</summary>
    Private _secByRay As New Dictionary(Of SlopeRay, SlopeSection)()

    ''' <summary>填挖交界零点：DesignZ-GroundZ=0 的设计纵线点，坡口偏距为 0（坡口点即设计线点）。</summary>
    Private Class ZeroPointInfo
        Public Station As Double
        Public X As Double, Y As Double
        Public DirX As Double, DirY As Double
        Public DesignZ As Double
    End Class

    ''' <summary>断面尾部收口状态（原魔法字符串 "" / "day" / "cap" / "clip" / "max"）。</summary>
    Private Enum TailState
        None = 0    ' 未收口（尚未放坡完成 / 未闭口）
        Day         ' 已交地（坡面命中地面）
        Cap         ' 达外放截断长度被截断
        Clip        ' 凹点窗口被凹点截断平面截断
        Max         ' 走完最大虚拟级数仍未交地（防死循环兜底收尾）
    End Enum

    ''' <summary>断面分类（原 IsFan+IsChineRay 两布尔合并，消除组合歧义空间）。</summary>
    Private Enum SectionKindE
        Normal = 0      ' 常规断面（含零点断面、插值断面）
        Fan             ' 凸点圆弧扇形角度射线断面
        ChineRay        ' 凹点截断射线 AJ 断面
        Miter           ' 凸点截断射线 TJ 断面
        MiterVirtual    ' 凸点锥坡虚拟平行射线断面（不参与凹点裁剪/补插/TrimChineOvershoot）
    End Enum

    ''' <summary>一个放坡断面（常规/锥面放射/凸角扇形）。Order 为链序，连线专用，不用桩号。</summary>
    Private Class SlopeSection
        Public X, Y, DesignZ, GroundZ, Station, DirX, DirY As Double
        Public Order As Integer
        ''' <summary>所属边坡段编号：连续同类型（挖/填）断面为一段，类型切换即开启新段；特征线按段独立成线。</summary>
        Public GroupId As Integer = 0
        ''' <summary>
        ''' 水平拉长系数（只作用于断面方向的水平量：每级水平投影 m·级高、马道宽；级高不变）。
        ''' 常规断面/凸点扇形 = 1.0；棱线 AJ/TJ = 1/g_ridge（视坡率口径 g_ridge=g_a·sin(β−φ)=g_b·sin(β+φ)，
        ''' 因为棱线上偏距 d 处的点到两侧设计线的垂距按该视坡率缩小，而坡面高程只由垂距决定。
        ''' </summary>
        Public Scale As Double = 1.0
        ''' <summary>断面三态：常规 / 凸点扇形 / 凹点截断射线（见 SectionKindE）。</summary>
        Public Kind As SectionKindE = SectionKindE.Normal
        ''' <summary>本断面由哪条射线算出（零点断面/插值断面等非射线断面为 Nothing），供截断后回写射线终点。</summary>
        Public RayRef As SlopeRay = Nothing
        ''' <summary>断面节点表（dt_nodes）：节点行见 SecNode（编号/x/y/z/性质/等级），向后装填。</summary>
        Public Nodes As New List(Of SecNode)()
        Public DayIdx As Integer = -1
        ''' <summary>尾部收口状态（TailState：None 未收口 / Day 交地 / Cap 截断 / Clip 凹点截断 / Max 兜底到限）。</summary>
        Public Tail As TailState = TailState.None
        ''' <summary>断面射线是否跑出 TIN 覆盖范围（无地面高程）而未闭口，供命令栏提示用户核对。</summary>
        Public OutOfTin As Boolean = False
        Public ToeR As Double = Double.NaN
        Public ToeZ As Double = Double.NaN
        ''' <summary>放坡命中地面的原始坡口偏距（不受 chine 裁剪清除），末端口 = (X+DirX·RawToeR, Y+DirY·RawToeR) 即坡口点 xy 投影，供射线绘制用。</summary>
        Public RawToeR As Double = Double.NaN
        ''' <summary>被凹点截断平面截断前的原始坡口偏距：供凹点临界补插（A1/A2）线性插值用；未截断面为 NaN。</summary>
        Public ToeBeforeTrim As Double = Double.NaN
        ''' <summary>凸点虚拟射线已在截断平面交点截断（起点已移到交点）：不参与马道/边坡补插。</summary>
        Public MiterCut As Boolean = False
        ''' <summary>平面射线记录的终点坐标：凹点窗口内被截断面=与凹点截断平面的交点，棱线 AJ=AD1、TJ=TD1；未记录时回退 RawToeR 投影。</summary>
        Public RayEndX As Double = Double.NaN
        Public RayEndY As Double = Double.NaN
        ''' <summary>棱线 AJ/TJ 的第二终点（AD2 / TD2）；其余断面为 NaN。</summary>
        Public RayEndX2 As Double = Double.NaN
        Public RayEndY2 As Double = Double.NaN
        ''' <summary>填挖交界零点断面的强制性质：+1=挖、-1=填、0=按设计/地面高程判断。零点处 DesignZ≈GroundZ 无法靠高程判，用它锁定所属段性质。</summary>
        Public ForceCutFill As Integer = 0
        ''' <summary>放坡方向：挖方 +1（高程逐级外升）、填方 -1（高程逐级外降）；由 IsCut 推导，杜绝与挖填性质不一致。</summary>
        Public ReadOnly Property SlopeSign As Integer
            Get
                Return If(IsCut, 1, -1)
            End Get
        End Property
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

    ''' <summary>
    ''' 点相对设计纵线的最近投影：返回 {桩号, X, Y, Z, 切线X, 切线Y}（切线为单位向量，指向大桩号）；
    ''' 投影落在节点上（平面转折点，法向不唯一）返回 Nothing。
    ''' </summary>
    Private Shared Function StationOnAxis(design As List(Of Double()), x As Double, y As Double) As Double()
        Dim bestDist As Double = Double.MaxValue
        Dim best As Double() = Nothing
        For k As Integer = 0 To design.Count - 2
            Dim ax As Double = design(k)(1), ay As Double = design(k)(2)
            Dim vx As Double = design(k + 1)(1) - ax, vy As Double = design(k + 1)(2) - ay
            Dim len As Double = Math.Sqrt(vx * vx + vy * vy)
            If len <= 1.0E-9 Then Continue For
            Dim t As Double = ((x - ax) * vx + (y - ay) * vy) / (len * len)
            Dim tc As Double = Math.Max(0.0, Math.Min(1.0, t))
            Dim px As Double = ax + vx * tc, py As Double = ay + vy * tc
            Dim dist As Double = (x - px) ^ 2 + (y - py) ^ 2
            If dist >= bestDist Then Continue For
            bestDist = dist
            If t <= 1.0E-6 AndAlso k > 0 Then Return Nothing
            If t >= 1.0 - 1.0E-6 AndAlso k < design.Count - 2 Then Return Nothing
            Dim z As Double = design(k)(3) + (design(k + 1)(3) - design(k)(3)) * tc
            best = New Double() {design(k)(0) + len * tc, px, py, z, vx / len, vy / len}
        Next
        Return best
    End Function

    ''' <summary>
    ''' 图上三维线相对设计纵线的带符号垂距（左法向为正）：返回 {最小值, 最大值}，
    ''' 用来定横断面剖线两侧各伸多长——坡面那一侧到最大偏距再外探，另一侧只留地面外探。
    ''' </summary>
    Private Shared Function AxisOffsets(design As List(Of Double()), lines As List(Of PlanLine)) As Double()
        Dim lo As Double = 0.0, hi As Double = 0.0
        For Each ln As PlanLine In lines
            If ln.KindCode = PLAN_KIND_DESIGN Then Continue For
            For Each p As Point3d In ln.Pts
                Dim o As Double = AxisSignedOffset(design, p.X, p.Y)
                If Double.IsNaN(o) Then Continue For
                lo = Math.Min(lo, o) : hi = Math.Max(hi, o)
            Next
        Next
        Return New Double() {lo, hi}
    End Function

    ''' <summary>点相对设计纵线的带符号垂距：取最近线段的左法向（n = 切线逆时针转 90°）为正方向。</summary>
    Private Shared Function AxisSignedOffset(design As List(Of Double()), x As Double, y As Double) As Double
        Dim bestDist As Double = Double.MaxValue
        Dim best As Double = Double.NaN
        For k As Integer = 0 To design.Count - 2
            Dim ax As Double = design(k)(1), ay As Double = design(k)(2)
            Dim vx As Double = design(k + 1)(1) - ax, vy As Double = design(k + 1)(2) - ay
            Dim len As Double = Math.Sqrt(vx * vx + vy * vy)
            If len <= 1.0E-9 Then Continue For
            Dim t As Double = Math.Max(0.0, Math.Min(1.0, ((x - ax) * vx + (y - ay) * vy) / (len * len)))
            Dim px As Double = ax + vx * t, py As Double = ay + vy * t
            Dim dist As Double = (x - px) ^ 2 + (y - py) ^ 2
            If dist >= bestDist Then Continue For
            bestDist = dist
            best = (-vy / len) * (x - px) + (vx / len) * (y - py)
        Next
        Return best
    End Function

    ''' <summary>
    ''' 单断面横剖面曲线（地面线 + 理论轮廓线），横轴按 OFFSET_RANGE 平移到自 0 起；
    ''' 同时回传绘图范围（maxX、minY、maxY）。数模未覆盖（地面点不足 2 个）返回 Nothing。
    ''' hsec 与立面随图的角部横断面共用本函数，保证两者口径一致。
    ''' </summary>
    Private Function BuildSectionCurves(s As SlopeSection, ByRef maxX As Double,
                                        ByRef minY As Double, ByRef maxY As Double) As List(Of SectionPlotter.ProfileCurve)
        ' 地面线：沿法向左右展开，x 平移 OFFSET_RANGE 使断面图自 0 起。
        ' 剖切范围与 wfp3d 三维预览右下角横断面同一口径：未放坡侧外探 GROUND_LEFT_PAD；
        ' 放坡侧到坡口节点偏距（无节点时回退坡口偏距）之外再外探 GROUND_RIGHT_PAD。
        Dim toeOffset As Double = If(Not Double.IsNaN(s.RawToeR), s.RawToeR,
                                     If(Not Double.IsNaN(s.ToeR), s.ToeR, Double.NaN))
        Dim maxO As Double = 0.0
        For Each nd As SecNode In s.Nodes
            Dim o As Double = (nd.X - s.X) * s.DirX + (nd.Y - s.Y) * s.DirY
            If o > maxO Then maxO = o
        Next
        If maxO <= Eps AndAlso Not Double.IsNaN(toeOffset) Then maxO = toeOffset
        ' 截断断面（凸/凹角截断射线）节点链只到最后一个特征点，实际终点在 RayEnd（截断点/交地点）：
        ' 剖面与地形采样范围都要延伸到该点，否则图上只有坡面没有截断点外的地形
        Dim endO As Double = maxO
        If Not Double.IsNaN(s.RayEndX) Then
            endO = Math.Max(endO, (s.RayEndX - s.X) * s.DirX + (s.RayEndY - s.Y) * s.DirY)
        End If
        Dim oLo As Double = -Math.Max(GROUND_LEFT_PAD, OFFSET_RANGE)
        Dim oHi As Double = endO + GROUND_RIGHT_PAD
        Dim ground As New List(Of SectionPlotter.ProfilePoint)()
        Dim model As TerrainModel = TinModelManager.Current
        Dim d As Double = oLo
        Do While d <= oHi + Eps
            If model IsNot Nothing Then
                Dim g As Decimal? = model.ElevateAt(CDec(s.X + s.DirX * d), CDec(s.Y + s.DirY * d))
                If g.HasValue Then ground.Add(New SectionPlotter.ProfilePoint(CDec(d + OFFSET_RANGE), g.Value))
            End If
            d += OFFSET_STEP
        Loop
        If ground.Count < 2 Then Return Nothing
        ' 理论轮廓：断面节点链（设计线→各级坡顶/马道→坡口）；截断断面再按末段坡度延伸到 RayEnd
        Dim theory As New List(Of SectionPlotter.ProfilePoint)()
        theory.Add(New SectionPlotter.ProfilePoint(CDec(OFFSET_RANGE), CDec(s.DesignZ)))
        For i As Integer = 1 To s.Nodes.Count - 1
            Dim n As SecNode = s.Nodes(i)
            Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
            theory.Add(New SectionPlotter.ProfilePoint(CDec(OFFSET_RANGE + o), CDec(n.Z)))
        Next
        Dim lastT As SectionPlotter.ProfilePoint = theory(theory.Count - 1)
        If CDbl(lastT.Station) < OFFSET_RANGE + endO - Eps AndAlso theory.Count >= 2 Then
            ' 末段为直线坡段：按前两点连线的坡度外推到截断终点（截断点高程 = 坡面高程）
            Dim p1 As SectionPlotter.ProfilePoint = theory(theory.Count - 2)
            Dim k As Double = If(CDbl(lastT.Station) - CDbl(p1.Station) > Eps,
                                 (CDbl(lastT.Elev) - CDbl(p1.Elev)) / (CDbl(lastT.Station) - CDbl(p1.Station)), 0.0)
            theory.Add(New SectionPlotter.ProfilePoint(CDec(OFFSET_RANGE + endO),
                                                       CDec(CDbl(lastT.Elev) + k * (OFFSET_RANGE + endO - CDbl(lastT.Station)))))
        End If
        maxX = 0.0 : minY = s.DesignZ : maxY = Double.MinValue
        For Each q As SectionPlotter.ProfilePoint In ground
            minY = Math.Min(minY, CDbl(q.Elev)) : maxY = Math.Max(maxY, CDbl(q.Elev))
            maxX = Math.Max(maxX, CDbl(q.Station))
        Next
        For Each q As SectionPlotter.ProfilePoint In theory
            minY = Math.Min(minY, CDbl(q.Elev)) : maxY = Math.Max(maxY, CDbl(q.Elev))
            maxX = Math.Max(maxX, CDbl(q.Station))
        Next
        ' 坡面轮廓配色与平面坡口线/坡顶线严格同源：按桩号查 dt_slope_group 的边坡段性质
        ' （填方青、挖方洋红），不用断面自身的 IsCut/IsFill——填挖交界零点附近断面设计与地面几乎
        ' 等高，IsFill 落空（默认按挖方取色）就会与平面同段颜色相反。
        Dim gAt As SlopeGroup = GroupAtStation(s.Station)
        Dim isFillSec As Boolean = If(gAt IsNot Nothing, gAt.IsFill, s.IsFill)
        Dim out As New List(Of SectionPlotter.ProfileCurve)()
        out.Add(New SectionPlotter.ProfileCurve(ground, LAYER_GROUND, 8))
        out.Add(New SectionPlotter.ProfileCurve(theory, LAYER_TOE, If(isFillSec, FILL_ACI, CUT_ACI)))
        Return out
    End Function


    ''' <summary>平面点是否在多边形内（射线法；poly 为 [x,y] 闭合序列，末点不必重复首点）。</summary>
    Private Shared Function PtInPoly(px As Double, py As Double, poly As List(Of Double())) As Boolean
        Dim inside As Boolean = False
        Dim j As Integer = poly.Count - 1
        For i As Integer = 0 To poly.Count - 1
            Dim xi As Double = poly(i)(0), yi As Double = poly(i)(1)
            Dim xj As Double = poly(j)(0), yj As Double = poly(j)(1)
            If (yi > py) <> (yj > py) AndAlso
               px < (xj - xi) * (py - yi) / (yj - yi) + xi Then inside = Not inside
            j = i
        Next
        Return inside
    End Function

    ''' <summary>桩号所属边坡段编号（无段时 0）。</summary>
    Private Function GroupNoAt(station As Double) As Integer
        Dim g As SlopeGroup = GroupAtStation(station)
        Return If(g IsNot Nothing, g.No, 0)
    End Function

    ''' <summary>追加一个预览三角面（三个节点 + 挖填属性 + 所属边坡段编号）。</summary>
    Private Shared Sub AddPreviewTri(d As Preview3DData, a As SecNode, b As SecNode, c As SecNode,
                                     isFill As Boolean, groupNo As Integer)
        Dim t As New Preview3DTri()
        t.X0 = a.X : t.Y0 = a.Y : t.Z0 = a.Z
        t.X1 = b.X : t.Y1 = b.Y : t.Z1 = b.Z
        t.X2 = c.X : t.Y2 = c.Y : t.Z2 = c.Z
        t.IsFill = isFill
        t.GroupNo = groupNo
        d.Tris.Add(t)
    End Sub

    ''' <summary>追加一段预览结构线。</summary>
    Private Shared Sub AddPreviewLine(d As Preview3DData, a As SecNode, b As SecNode, kind As Short, groupNo As Integer)
        Dim ln As New Preview3DLine()
        ln.X0 = a.X : ln.Y0 = a.Y : ln.Z0 = a.Z
        ln.X1 = b.X : ln.Y1 = b.Y : ln.Z1 = b.Z
        ln.Kind = kind
        ln.GroupNo = groupNo
        d.Lines.Add(ln)
    End Sub

    ' ===== 射线 dt 布置（第 4 步：先零点射线，再法向/角度射线） =====
    ''' <summary>
    ''' 4.2~4.4 布置断面射线（零点射线已先插入 dt）：沿设计纵线逐段按 RayStep 布法向射线，
    ''' 插入前若与任一零点射线桩号距离小于 RayStep 则跳过；顶点处：凹点只插 1 条凹点截断射线 AJ
    ''' （方向按真/视倾角公式，桩号性质=凹点），凸点插扇形角度射线（桩号性质=凸点，间隔≤5°、2~36 条）。
    ''' 本步只登记射线几何与性质，断面链留到凹点/凸点阶段与第 5 步（逐射线计算）按需计算。
    ''' </summary>
    Private Sub BuildRaysDt(verts As List(Of Point3d), nodeZ As Double(), dt As List(Of SlopeRay))
        ' 已占桩号：零点射线 + 会生成角度射线的顶点（凹点/凸点）——
        ' 法向射线与它们的桩号距离不足 RayStep 时不插入（4.2 去重）
        Dim blockSt As New List(Of Double)()
        For Each ray As SlopeRay In dt
            If ray.StationKind = SK_ZERO Then blockSt.Add(ray.Station)
        Next
        Dim stAcc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim segA As Point3d = verts(i), segB As Point3d = verts(i + 1)
            Dim segLen As Double = Math.Sqrt((segB.X - segA.X) ^ 2 + (segB.Y - segA.Y) ^ 2)
            If segLen <= Eps Then Continue For
            stAcc += segLen
            If i < verts.Count - 2 Then
                Dim nextNode As Point3d = verts(i + 2)
                If IsConcaveRight(segA, segB, nextNode, _sideLeft) OrElse Not IsStraight(segA, segB, nextNode, _sideLeft) Then blockSt.Add(stAcc)
            End If
        Next
        Dim station As Double = 0.0
        Dim nseg As Integer = verts.Count - 2
        For i As Integer = 0 To nseg
            Dim a As Point3d = verts(i)
            Dim b As Point3d = verts(i + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= Eps Then Continue For
            Dim na As Vector2d = SegNormal(a.X, a.Y, b.X, b.Y)
            If _sideLeft Then na = New Vector2d(-na.X, -na.Y)   ' 左侧放坡：法向取反（SegNormal 为右法向）

            ' 后顶点类型：凹点 / 凸点 / 直行
            Dim backNeg As Boolean = False
            Dim backStraight As Boolean = True
            Dim nbBack As Vector2d = New Vector2d(na.X, na.Y)
            If i < nseg Then
                Dim nxt As Point3d = verts(i + 2)
                nbBack = SegNormal(b.X, b.Y, nxt.X, nxt.Y)
                If _sideLeft Then nbBack = New Vector2d(-nbBack.X, -nbBack.Y)
                backNeg = IsConcaveRight(a, b, nxt, _sideLeft)
                backStraight = IsStraight(a, b, nxt, _sideLeft)
            End If

            ' 4.2 段内法向射线（段首由上一段的顶点处理，纵线起点桩号 0 单独布）；
            '     射线起点 Sx/Sy/Sz 按桩号从 dt_design_line 插值查询（节点x/节点y/设计高程z）
            Dim s As Double = If(i = 0, 0.0, RayStep)
            Do While s < len - Eps
                Dim rx As Double, ry As Double, rz As Double
                DesignLineXyZAt(station + s, rx, ry, rz)
                AddNormalRay(dt, blockSt, station + s, rx, ry, rz, na.X, na.Y, False)
                s += RayStep
            Loop

            ' 顶点处理
            station += len
            If i < nseg Then
                Dim v As Point3d = b
                If backNeg Then
                    ' 4.3 凹点：只插 1 条凹点截断射线 AJ（射线性质=凹点截断射线；截断到数模边界，同法向射线），
                    '     凹点不插法向射线；两侧坡口线与棱线交点由凹点计算阶段（TrimChineOvershoot/
                    '     InsertChineBoundaryRays）处理。
                    '     AJ 方向按真/视坡率公式：φ=arctan[(m_a−m_b)/(m_a+m_b)·cotβ]，m 取前后段第一级坡率
                    '     （1:m 的 m，按桩号所属边坡段挖填性质从参数表取；两侧相等时即角平分线）；
                    '     临时放坡 Scale=1/cos(β−φ)（视坡率更缓、马道同比例加宽、级高不变）。
                    Dim ux As Double = na.X + nbBack.X, uy As Double = na.Y + nbBack.Y
                    Dim bl As Double = Math.Sqrt(ux * ux + uy * uy)
                    If bl > Eps Then
                        Dim ga As Double = FirstSlopeMOf(station - Eps), gb As Double = FirstSlopeMOf(station + Eps)
                        Dim gRa As Double = Double.NaN, gRb As Double = Double.NaN, warn As String = Nothing
                        Dim stretch As Double = 1.0
                        Dim ridge As Vector2d = RidgePlaneDirection(na, nbBack, ga, gb, gRa, gRb, stretch, warn)
                        If warn IsNot Nothing Then
                            Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
                            ed.WriteMessage(vbLf & prefix_name & "提示：桩号 " & J(station) & " 处" & warn & "。")
                        End If
                        ' 棱线（AJ/TJ）临时放坡参数（规格：按棱线角度和前一段边坡的放坡参数）：
                        ' 视坡率 m_ridge = m / cos(棱线与坡面法向夹角)（真/视坡率关系，水平向放大、级高不变），
                        ' 水平拉长系数 stretch = 1/cos(β−φ) 由 RidgePlaneDirection 一并给出（马道同比例加宽）。
                        Dim ray As SlopeRay = AddAngleRay(dt, station, v.X, v.Y, nodeZ(i + 1),
                                                          ridge.X, ridge.Y, stretch, Double.MaxValue,
                                                          SK_CONCAVE, 0, True)
                        ray.Kind = RK_CHINE_TRIM
                        ' 棱线的临时放坡参数取「前段」所属边坡段：折点桩号正落在挖填分界上时，
                        ' 按顶点桩号查段会落到后段（本例后段填方 m=0.5），而棱线两侧坡面按前段（挖方 m=1）放，
                        ' 视坡率差一倍（1:0.579 对 1:1.0），同一高程在棱线与射线上错开 6~8m，角部只能靠楔形三角收口
                        Dim gF As SlopeGroup = GroupAtStation(station - Eps)
                        ray.HintGrp = gF
                        If gF IsNot Nothing Then
                            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage(
                                vbLf & prefix_name & "凹点 " & J(station) & "：棱线临时坡率 1:" &
                                (_par.MAt(Not gF.IsFill, 1) * stretch).ToString("F3") &
                                "（取前段" & If(gF.IsFill, "填方", "挖方") & " 第1级 m=" &
                                _par.MAt(Not gF.IsFill, 1).ToString("F2") & "）")
                        End If
                        Dim c As New ChineCorner()
                        ' 放坡起点即设计纵线本身（已取消偏移）：AJ 起点 = 设计纵线凹点 v。
                        c.Vx = v.X : c.Vy = v.Y
                        c.BisX = ridge.X : c.BisY = ridge.Y
                        c.CornerBisX = ux / bl : c.CornerBisY = uy / bl
                        c.GRidgeA = gRa : c.GRidgeB = gRb : c.Ray = ray
                        _chineCorners.Add(c)
                    End If
                ElseIf Not backStraight Then
                    ' 4.4 凸角：二选一——
                    '   圆弧（默认）：两端为 T1/T2（法向射线（凸点起始/终止）），中间外楔角按最大角度间隔自适应等分
                    '   为角度射线 TSJ（无 cap、无 scale）；
                    '   锥角（虚拟射线法）：凸点布 T1/T2 起始射线 + 两侧 0.5m 间距虚拟平行射线，
                    '   坡口越过凸点截断平面者在交点截断（详见 BuildConvexMiterRays）。
                    Dim sweep As Double = SignedAngle(na, nbBack)
                    If _par.ConvexMiter Then
                        Dim nxtV As Point3d = verts(i + 2)   ' 后段终点（nxt 在上面 If 块内声明，此处重新取）
                        BuildConvexMiterRays(verts, nodeZ, i, station, v, a, nxtV, na, nbBack, dt)
                    Else
                        Dim fanN As Integer = ConvexFanCount(sweep)
                        ' T1/T2 与过渡方式无关、一律插入（法向射线（凸点起始/终止）），中间为角度射线 TSJ；编号 0..fanN
                        AddMiterStartRay(dt, station, v, nodeZ(i + 1), na, 0)
                        For k As Integer = 1 To fanN - 1
                            Dim dr As Vector2d = Rot(na, sweep * k / fanN)
                            AddAngleRay(dt, station, v.X, v.Y, nodeZ(i + 1), dr.X, dr.Y, 1.0,
                                        Double.MaxValue, SK_CONVEX, k, False)
                        Next
                        AddMiterStartRay(dt, station, v, nodeZ(i + 1), nbBack, fanN, RK_MITER_END)
                    End If
                End If
            Else
                ' 纵线终点：法向射线
                AddNormalRay(dt, blockSt, station, b.X, b.Y, nodeZ(nseg + 1), na.X, na.Y, True)
            End If
        Next
    End Sub

    ''' <summary>法向射线插入最小间距(m)：与已有射线（零点射线/顶点角度射线）桩号距离小于该值时不插入。</summary>
    Private Const MIN_RAY_GAP As Double = 0.5

    ''' <summary>4.2 追加一条法向射线：桩号与已有射线（零点射线/顶点角度射线）距离不足 MIN_RAY_GAP(0.5m) 时不插入。</summary>
    Private Sub AddNormalRay(dt As List(Of SlopeRay), blockSt As List(Of Double), station As Double,
                             x As Double, y As Double, designZ As Double, dx As Double, dy As Double,
                             isVertex As Boolean)
        For Each bs As Double In blockSt
            If Math.Abs(bs - station) < MIN_RAY_GAP - 1.0E-9 Then Return
        Next
        Dim r As New SlopeRay()
        r.Station = station : r.Sx = x : r.Sy = y : r.Sz = designZ
        r.DirX = dx : r.DirY = dy
        r.StationKind = SK_NORMAL : r.Kind = RK_NORMAL : r.RayNo = 0
        r.IsVertex = isVertex
        dt.Add(r)
    End Sub

    ''' <summary>4.3/4.4 追加一条角度射线（凹点截断 AJ / 凸点扇形），记录射线性质与桩号性质。</summary>
    Private Function AddAngleRay(dt As List(Of SlopeRay), station As Double, x As Double, y As Double, designZ As Double,
                                 dx As Double, dy As Double, scale As Double, cap As Double,
                                 stationKind As String, rayNo As Integer, isChine As Boolean) As SlopeRay
        Dim r As New SlopeRay()
        r.Station = station : r.Sx = x : r.Sy = y : r.Sz = designZ
        r.DirX = dx : r.DirY = dy
        r.StationKind = stationKind : r.Kind = RK_ANGLE : r.RayNo = rayNo
        r.Scale = scale : r.Cap = cap
        r.IsFan = True : r.IsVertex = True : r.IsChine = isChine
        dt.Add(r)
        Return r
    End Function

    ''' <summary>取桩号所在边坡段第一级坡率（1:m 的 m）：按 dt_slope_group 定挖填性质，从参数表第一级取 m。
    ''' 前段侧查询传 station−ε（顶点前一桩号）、后段侧传 station+ε；查不到段或表为空返回 0（触发棱线降级）。</summary>
    Private Function FirstSlopeMOf(station As Double) As Double
        Dim g As SlopeGroup = GroupAtStation(station)
        If g Is Nothing Then Return 0.0
        Dim lv As List(Of SlopeLevel) = _par.LevelsOf(Not g.IsFill)
        If lv Is Nothing OrElse lv.Count = 0 Then Return 0.0
        Dim m As Double = lv(0).M
        If Double.IsNaN(m) OrElse m <= 0.0 Then Return 0.0
        Return m
    End Function

    ' ===== 凸点锥坡（虚拟射线法，ConvexMiter=True 时替代扇形放射断面）=====

    ''' <summary>
    ''' 4.4 凸点锥坡虚拟射线法。几何：凸点 v（桩号 station、设计高程 nodeZ(i+1)），前段 a→v、后段 v→nxt，
    ''' 截断平面为过 v、包含凸点截断射线 TJ 的竖直平面（TJ 方向=真/视倾角公式 φ=arctan[(g_a−g_b)/(g_a+g_b)·tanβ]，
    ''' g 取前后段第一级坡率；两侧相等时 φ=0 即外角平分线）。
    '''   · T1 位于凸点、平行前段法向 na（朝放坡方向）、射线性质=法向射线（凸点起始）；T2 位于凸点、
    '''     平行后段法向 nbBack、射线性质=法向射线（凸点终止）；桩号性质均为凸点。
    '''   · 虚拟平行射线从凸点沿纵线偏移——前组沿前段前进方向（a→v 延长线）、间距 0.5m；
    '''     后组沿纵线逆后段走向（nxt→v 方向越过凸点）、间距 0.5m；方向分别平行 T1/T2；
    '''     起点设计高程按所属段纵坡线性外推（设计纵线可为倾斜），每条按放坡参数计算断面得坡口偏距。
    '''   · 停止条件：某条射线的起点到截断平面的交点参数 t0 大于其坡口偏距（坡口不再越过平面）时，
    '''     与上一条（首条左端点用 d=0 的起始射线）线性插值求临界偏移、生成临界射线后停止。
    '''   · 截断：所有虚拟射线（含临界）若与截断平面相交（交点在射线长度内），在交点截断——
    '''     射线起点坐标改为交点、舍弃交点之前的设计点/边坡点/马道点、保留交点到坡口段。
    '''   · 全部射线入射线 dt（桩号=凸点桩号、桩号性质=凸点；RayNo 布设时定死：T1=0、前组虚拟 1..M
    '''     （按射线终点在设计纵线的投影桩号升序）、TJ=M+1、后组虚拟 M+2..M+N+1（同样按终点投影升序）、
    '''     T2=M+N+2），断面即时计算并挂缓存（是否已计算=Y），节点随断面链平铺进 dt_nodes。
    ''' </summary>
    Private Sub BuildConvexMiterRays(verts As List(Of Point3d), nodeZ As Double(), i As Integer,
                                     station As Double, v As Point3d, a As Point3d, nxt As Point3d,
                                     na As Vector2d, nbBack As Vector2d, dt As List(Of SlopeRay))
        ' TJ 方向（截断平面内线）：真/视倾角公式，g 取前后段第一级坡率（桩号±ε 所属边坡段）。
        Dim ga As Double = FirstSlopeMOf(station - Eps), gb As Double = FirstSlopeMOf(station + Eps)
        Dim gRa As Double = Double.NaN, gRb As Double = Double.NaN, warn As String = Nothing
        Dim stretch As Double = 1.0
        Dim bis As Vector2d = RidgePlaneDirection(na, nbBack, ga, gb, gRa, gRb, stretch, warn)
        If warn IsNot Nothing Then
            Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
            ed.WriteMessage(vbLf & prefix_name & "提示：桩号 " & J(station) & " 处" & warn & "。")
        End If
        ' 棱线（AJ/TJ）临时放坡参数（规格：按棱线角度和前一段边坡的放坡参数）：
        ' 视坡率 m_ridge = m / cos(棱线与坡面法向夹角)，水平拉长系数 stretch = 1/cos(β−φ) 由
        ' RidgePlaneDirection 一并给出（马道按同一系数加宽、级高不变）；降级时为 1/cos(半角)。
        Dim vx As Double = v.X, vy As Double = v.Y, zV As Double = nodeZ(i + 1)

        ' 同桩号射线编号方案（布设时定死，SortRaysDt 只按 (桩号, 编号) 排序并校验主键唯一）：
        ' T1=0、前组虚拟=1..M、TJ=M+1、后组虚拟=M+2..M+N+1、T2=M+N+2（虚拟射线按其直线与纵线交点桩号升序）

        ' TJ（凸点截断射线：真/视倾角公式方向、性质=凸点截断射线、Scale=1/g_ridge 视坡率拉长；
        '     断面不在主循环计算——棱线计算阶段按 TD1/TD2 定终点，再算马道点/边坡点、忽略坡口点）
        '     RayNo 为占位 0，前组虚拟数量 M 确定后回填为 M+1。
        Dim tj As SlopeRay = AddMiterAngleRay(dt, station, v, zV, bis, stretch)
        ' 同 AJ：棱线参数取前段所属边坡段，避免折点落在挖填分界上时取到后段参数表
        tj.HintGrp = GroupAtStation(station - Eps)
        Dim mc As New MiterCornerInfo()
        mc.Station = station : mc.TJ = tj
        mc.GRidgeA = gRa : mc.GRidgeB = gRb
        _miterCorners.Add(mc)

        ' T1（前段法向，RayNo=0）
        Dim r1 As SlopeRay = AddMiterStartRay(dt, station, v, zV, na, 0)
        Dim s1 As SlopeSection = GetSection(r1)
        Dim toe1 As Double = ToeLenOf(s1)

        ' 前组虚拟：沿前段前进方向（a→v 延长）偏移，方向平行 T1；间距 0.5m；纵坡外推 (nodeZ(i+1)-nodeZ(i))/段长；
        ' 编号 1..M：按射线终点在设计纵线上的投影桩号（xy）升序
        Dim lenA As Double = Math.Sqrt((v.X - a.X) ^ 2 + (v.Y - a.Y) ^ 2)
        Dim lenB As Double = Math.Sqrt((nxt.X - v.X) ^ 2 + (nxt.Y - v.Y) ^ 2)
        Dim nFront As Integer = 0
        Dim d1 As SlopeRay = Nothing
        If lenA > Eps Then
            Dim frontRays As List(Of SlopeRay) = BuildMiterRayGroup(dt, station, vx, vy, zV, na, bis,
                                        (v.X - a.X) / lenA, (v.Y - a.Y) / lenA,
                                        (nodeZ(i + 1) - nodeZ(i)) / lenA, toe1, RayStep,
                                        If(lenB > Eps, (nxt.X - v.X) / lenB, 0.0),
                                        If(lenB > Eps, (nxt.Y - v.Y) / lenB, 1.0), d1)
            nFront = AssignMiterGroupRayNos(frontRays, 1)
        End If
        mc.D1 = d1
        tj.RayNo = nFront + 1

        ' T2（后段法向，射线性质=法向射线（凸点终止）；RayNo 为占位，后组虚拟数量 N 确定后回填为 M+N+2）
        Dim r2 As SlopeRay = AddMiterStartRay(dt, station, v, zV, nbBack, 0, RK_MITER_END)
        Dim s2 As SlopeSection = GetSection(r2)
        Dim toe2 As Double = ToeLenOf(s2)

        ' 后组虚拟：沿纵线逆后段走向（nxt→v 方向越过凸点）偏移，方向平行 T2；间距 0.5m；
        ' 纵坡外推：朝 nxt 反向走 d，z = nodeZ(i+1) − 后段坡率·d；编号 M+2..M+N+1（按射线直线与纵线交点桩号升序）
        Dim d2 As SlopeRay = Nothing
        Dim nBack As Integer = 0
        If lenB > Eps Then
            Dim backRays As List(Of SlopeRay) = BuildMiterRayGroup(dt, station, vx, vy, zV, nbBack, bis,
                               (v.X - nxt.X) / lenB, (v.Y - nxt.Y) / lenB,
                               (nodeZ(i + 1) - nodeZ(i + 2)) / lenB, toe2, RayStep,
                               If(lenA > Eps, (v.X - a.X) / lenA, 0.0),
                               If(lenA > Eps, (v.Y - a.Y) / lenA, 1.0), d2)
            nBack = AssignMiterGroupRayNos(backRays, nFront + 2)
        End If
        mc.D2 = d2
        r2.RayNo = nFront + nBack + 2
    End Sub

    ''' <summary>追加凸点截断射线 TJ：位于凸点、真/视倾角公式方向（两侧坡率相等时即外角平分线）、
    ''' 桩号性质=凸点、射线性质=凸点截断射线；Scale=1/g_ridge（棱线视坡率口径的水平拉长：
    ''' 坡率更缓、马道更宽、级高不变）。断面不在射线布设阶段计算，由凸点计算阶段（ComputeMiterAngleSections）统一处理。</summary>
    Private Function AddMiterAngleRay(dt As List(Of SlopeRay), station As Double, v As Point3d,
                                      designZ As Double, ridge As Vector2d, stretch As Double) As SlopeRay
        Dim r As New SlopeRay()
        r.Station = station : r.Sx = v.X : r.Sy = v.Y : r.Sz = designZ
        r.DirX = ridge.X : r.DirY = ridge.Y
        r.StationKind = SK_CONVEX : r.Kind = RK_CONVEX_TRIM : r.RayNo = 0    ' 占位：前组虚拟数量确定后回填 M+1
        r.Scale = stretch : r.Cap = Double.MaxValue
        r.IsVertex = True : r.IsMiter = True
        dt.Add(r)
        Return r
    End Function

    ''' <summary>
    ''' 凸点锥坡单侧虚拟射线组：从 d=stepLen 起按 stepLen 间距沿 (offX,offY) 偏移布平行 dir 的射线，
    ''' 逐条计算断面求坡口偏距；起点到截断平面（过 vx,vy、含 bis）的交点参数 t0 大于坡口偏距时，
    ''' 与上一条（左端点 d=0 为起始射线，t0=0、坡口偏距=d0R）线性插值求临界偏移、生成临界射线后停止。
    ''' 返回本组射线列表（布设顺序，不含临界射线；RayNo 未编号，由调用方 AssignMiterGroupRayNos 按射线直线与纵线交点桩号升序编号）；
    ''' critical 带回临界射线（坡口恰在截断平面上，坡口点即 TD1/TD2；按规格不入射线表，无则 Nothing）。
    ''' t0 平行平面（+∞）/平面在起点后方（≤0）时不穿平面，立即停止布设。
    ''' (adjX,adjY) 为相邻纵线段的单位方向（前组=后段 v→nxt，后组=前段 a→v），射线直线与纵线段无交点时退回该段延长线求交点桩号。
    ''' </summary>
    Private Function BuildMiterRayGroup(dt As List(Of SlopeRay), station As Double,
                                        vx As Double, vy As Double, zV As Double,
                                        dir As Vector2d, bis As Vector2d,
                                        offX As Double, offY As Double, slopeZ As Double,
                                        d0R As Double, stepLen As Double,
                                        adjX As Double, adjY As Double,
                                        ByRef critical As SlopeRay) As List(Of SlopeRay)
        Dim group As New List(Of SlopeRay)()
        Dim prevD As Double = 0.0, prevT0 As Double = 0.0, prevR As Double = d0R
        Dim k As Integer = 1
        Do While k <= MITER_MAX_N
            Dim d As Double = k * stepLen
            Dim rv As SlopeRay = AddMiterVirtualRay(dt, station, vx + offX * d, vy + offY * d,
                                                   zV + slopeZ * d, dir)
            rv.ProjSta = RayLineCrossStation(rv.Sx, rv.Sy, rv.DirX, rv.DirY, vx, vy, adjX, adjY, station)
            Dim sv As SlopeSection = GetSection(rv)
            Dim toeLen As Double = ToeLenOf(sv)
            Dim t0 As Double = PlaneHitT(vx, vy, bis, rv.Sx, rv.Sy, rv.DirX, rv.DirY)
            Dim stopNow As Boolean = False
            If Double.IsNaN(toeLen) Then
                stopNow = True                     ' 断面无节点链（无地形覆盖等异常）：停止布设
            ElseIf Double.IsInfinity(t0) OrElse t0 <= Eps Then
                stopNow = True                     ' 平行平面/平面在起点后方：不穿平面，停止
            ElseIf t0 > toeLen + Eps Then
                ' 临界偏移插值：t0(x)、坡口偏距(x) 在 prevD..d 之间线性，求 t0=坡口偏距 处的 d*
                Dim aSlope As Double = (t0 - prevT0) / (d - prevD)
                Dim bSlope As Double = If(Double.IsNaN(prevR), 0.0, (toeLen - prevR) / (d - prevD))
                If Math.Abs(aSlope - bSlope) > Eps Then
                    Dim dStar As Double = prevD + (prevR - prevT0) / (aSlope - bSlope)
                    If dStar > prevD + Eps AndAlso dStar < d - Eps Then
                        Dim rc As SlopeRay = AddMiterVirtualRay(dt, station, vx + offX * dStar, vy + offY * dStar,
                                                                zV + slopeZ * dStar, dir)
                        Dim sc As SlopeSection = GetSection(rc)
                        dt.Remove(rc)                  ' 临界射线 BTLS/ATLS 不入射线表，其坡口点即 TD1/TD2
                        critical = rc
                    End If
                End If
                ' 本条即 BTLSP/ATLSP（坡口已不到截断平面）：不入射线表，断面表按射线表重建，随之不入
                dt.Remove(rv)
                Return group
            Else
                ' 穿过截断平面：只保留截断点→坡口点；保留段为空则本条不入射线表，按布设终止处理
                If Not TruncateMiterRay(rv, sv, t0) Then
                    dt.Remove(rv)
                    Return group
                End If
            End If
            group.Add(rv)
            If stopNow Then Exit Do
            prevD = d : prevT0 = t0 : prevR = toeLen
            k += 1
        Loop
        If k > MITER_MAX_N Then
            Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
            ed.WriteMessage(vbLf & prefix_name & "提示：凸点锥坡虚拟射线超过上限 " & MITER_MAX_N &
                            " 条（桩号 " & J(station) & "），已停止布设，请核对地形与放坡参数。")
        End If
        Return group
    End Function

    ''' <summary>凸点虚拟射线组统一编号：按射线所在直线与设计纵线交点的桩号（ProjSta）升序、从 baseNo 起连续编号
    ''' （规格：T1、TX1、TJ、TX2、T2；投影仅 xy 平面）。返回本组条数。</summary>
    Private Shared Function AssignMiterGroupRayNos(group As List(Of SlopeRay), baseNo As Integer) As Integer
        If group Is Nothing OrElse group.Count = 0 Then Return 0
        group.Sort(Function(a As SlopeRay, b As SlopeRay) As Integer
                       Dim pa As Double = a.ProjSta, pb As Double = b.ProjSta
                       If Double.IsNaN(pa) AndAlso Double.IsNaN(pb) Then Return 0
                       If Double.IsNaN(pa) Then Return 1
                       If Double.IsNaN(pb) Then Return -1
                       Return pa.CompareTo(pb)
                   End Function)
        For i As Integer = 0 To group.Count - 1
            group(i).RayNo = baseNo + i
        Next
        Return group.Count
    End Function

    ''' <summary>射线所在直线（起点 sx,sy 方向 dx,dy，忽略 z）与设计纵线的交点桩号：
    ''' 逐段求两直线交点，取落在纵线段内且离射线起点最近者；都不在段内时，退回过凸点 (vx,vy)、方向 (adjX,adjY)
    ''' 的相邻纵线段延长线求交（桩号 = 凸点桩号 + 交点沿该方向的投影长度）。</summary>
    Private Shared Function RayLineCrossStation(sx As Double, sy As Double, dx As Double, dy As Double,
                                                vx As Double, vy As Double,
                                                adjX As Double, adjY As Double, station As Double) As Double
        Dim best As Double = Double.NaN, bestD2 As Double = Double.PositiveInfinity
        For k As Integer = 0 To _designLine.Count - 2
            Dim n0 As DesignLineNode = _designLine(k), n1 As DesignLineNode = _designLine(k + 1)
            Dim ex As Double = n1.X - n0.X, ey As Double = n1.Y - n0.Y
            Dim den As Double = dx * ey - dy * ex
            If Math.Abs(den) < Eps Then Continue For
            Dim wx As Double = n0.X - sx, wy As Double = n0.Y - sy
            Dim u As Double = (wx * dy - wy * dx) / den       ' 交点在纵线段上的参数（0..1 为段内）
            If u < -Eps OrElse u > 1.0 + Eps Then Continue For
            Dim px As Double = n0.X + ex * u - sx, py As Double = n0.Y + ey * u - sy
            Dim d2 As Double = px * px + py * py
            If d2 < bestD2 Then
                bestD2 = d2
                best = n0.Station + (n1.Station - n0.Station) * u
            End If
        Next
        If Not Double.IsNaN(best) Then Return best
        ' 退回相邻段延长线：交点 = 凸点 + t·(adjX,adjY)，t 由两直线求交得到
        Dim den2 As Double = dx * adjY - dy * adjX
        If Math.Abs(den2) < Eps Then Return Double.NaN
        Return station + ((vx - sx) * dy - (vy - sy) * dx) / den2
    End Function

    ''' <summary>追加凸点起始/终止射线 T1/T2：位于凸点、平行前/后段法向，桩号性质=凸点；
    ''' 射线性质 T1=法向射线（凸点起始）、T2=法向射线（凸点终止）（由 kind 参数指定）。</summary>
    Private Function AddMiterStartRay(dt As List(Of SlopeRay), station As Double, v As Point3d,
                                      designZ As Double, dir As Vector2d, rayNo As Integer,
                                      Optional kind As String = Nothing) As SlopeRay
        Dim r As New SlopeRay()
        r.Station = station : r.Sx = v.X : r.Sy = v.Y : r.Sz = designZ
        r.DirX = dir.X : r.DirY = dir.Y
        r.StationKind = SK_CONVEX : r.Kind = If(String.IsNullOrEmpty(kind), RK_MITER_START, kind) : r.RayNo = rayNo
        r.Cap = Double.MaxValue
        r.IsVertex = True : r.IsMiterStart = True
        dt.Add(r)
        Return r
    End Function

    ''' <summary>追加凸点锥坡虚拟平行射线：起点在纵线偏移处（设计高程已按纵坡外推）、方向平行 T1/T2，
    ''' 桩号性质=凸点、桩号=凸点桩号、射线性质=法向射线（凸点虚拟）；RayNo 占位 0，
    ''' 由 AssignMiterGroupRayNos 按终点投影桩号升序编号。</summary>
    Private Function AddMiterVirtualRay(dt As List(Of SlopeRay), station As Double,
                                        x As Double, y As Double, designZ As Double,
                                        dir As Vector2d) As SlopeRay
        Dim r As New SlopeRay()
        r.Station = station : r.Sx = x : r.Sy = y : r.Sz = designZ
        r.DirX = dir.X : r.DirY = dir.Y
        r.StationKind = SK_CONVEX : r.Kind = RK_MITER_VIRTUAL : r.RayNo = 0    ' 占位：组内按终点投影升序编号
        r.Cap = Double.MaxValue
        r.IsMiterVirtual = True
        dt.Add(r)
        Return r
    End Function

    ''' <summary>射线（起点 sx,sy 方向 dx,dy）与截断平面（过 vx,vy、含方向 bis 的竖直平面）的交点参数 t：
    ''' 交点 = 起点 + t·方向。两线平行（不相交）返回 +∞；t&lt;0 表示平面在起点后方、t=0 起点即在平面上。</summary>
    Private Shared Function PlaneHitT(vx As Double, vy As Double, bis As Vector2d,
                                      sx As Double, sy As Double, dx As Double, dy As Double) As Double
        Dim den As Double = dx * bis.Y - dy * bis.X
        If Math.Abs(den) < Eps Then Return Double.PositiveInfinity
        Return ((vx - sx) * bis.Y - (vy - sy) * bis.X) / den
    End Function

    ''' <summary>断面的有效坡口偏距：优先 RawToeR（放坡命中地面的原始坡口），否则取节点链最大偏距兜底；
    ''' 无节点链返回 NaN。</summary>
    Private Shared Function ToeLenOf(s As SlopeSection) As Double
        If s Is Nothing Then Return Double.NaN
        If Not Double.IsNaN(s.RawToeR) AndAlso s.RawToeR > Eps Then Return s.RawToeR
        Return NodesMaxOffset(s)
    End Function

    ''' <summary>断面的原始坡口偏距（不论是否被凹点截断）：被截断者取截断前原值。</summary>
    Private Shared Function ToeBeforeTrimOf(s As SlopeSection) As Double
        Return If(Double.IsNaN(s.RawToeR), s.ToeBeforeTrim, s.RawToeR)
    End Function

    ''' <summary>凸点虚拟射线在截断平面交点处截断：只保留「截断点 → 坡口点」这一段——射线起点改到交点，
    ''' 舍弃起点到交点之间（偏距 &lt; t0）的设计点/边坡点/马道点，坡口终点位置不变；
    ''' ToeR/RawToeR 减 t0（基准换到新起点）、DayIdx 重算、节点编号重排、射线起点/终点/长度回写。
    ''' 交点不在保留段内（坡口已不到截断平面）时返回 False，调用方应丢弃该射线。</summary>
    Private Shared Function TruncateMiterRay(r As SlopeRay, s As SlopeSection, t0 As Double) As Boolean
        If Double.IsNaN(s.RawToeR) OrElse Double.IsNaN(t0) OrElse Double.IsInfinity(t0) Then Return False
        Dim toeR As Double = s.RawToeR                       ' 截断前坡口偏距（自原起算点）
        If toeR <= Eps Then Return False
        Dim cut As Double = If(t0 < 0.0, 0.0, t0)            ' 平面在起点后方时按起点截断（等效不截）
        If cut >= toeR - Eps Then Return False               ' 坡口不到截断平面：保留段为空
        Dim kept As New List(Of SecNode)(), before As SecNode = Nothing
        For Each nd As SecNode In s.Nodes
            Dim o As Double = (nd.X - s.X) * s.DirX + (nd.Y - s.Y) * s.DirY
            If o > cut + Eps Then kept.Add(nd) Else before = nd        ' 只留截断点之后的点（坡口点在内）
        Next
        ' 链首补截断点：不补则第一个节点直接是截断线之后的马道点/边坡点，断面以马道开头、丢掉截断点到该点的坡面
        If before IsNot Nothing AndAlso kept.Count > 0 AndAlso cut > Eps Then
            kept.Insert(0, InterpSecNode(s, before, kept(0), cut, KD_TOE, REL_NONE, SRC_CUT))
        End If
        Dim ox As Double = s.X + s.DirX * cut, oy As Double = s.Y + s.DirY * cut
        s.Nodes = kept
        s.ToeBeforeTrim = toeR                               ' 截断前坡口偏距（自原起算点），供补插按原起算点插值
        s.X = ox : s.Y = oy
        s.ToeR = toeR - cut : s.RawToeR = s.ToeR
        For i As Integer = 0 To s.Nodes.Count - 1 : s.Nodes(i).Num = i : Next
        s.DayIdx = -1
        For i As Integer = 0 To s.Nodes.Count - 1
            If s.Nodes(i).Kind = KD_TOE AndAlso s.Nodes(i).Rel <> REL_NONE Then s.DayIdx = i : Exit For
        Next
        ' 补插断面以该级特征点（马道点/坡顶点）收坡，末节点即坡口点：同样记为坡口
        If s.DayIdx < 0 AndAlso s.Nodes.Count > 0 Then
            Dim last As SecNode = s.Nodes(s.Nodes.Count - 1)
            If Math.Abs((last.X - ox) * s.DirX + (last.Y - oy) * s.DirY - s.ToeR) < 1.0E-6 Then
                s.DayIdx = s.Nodes.Count - 1
            End If
        End If
        s.MiterCut = True
        r.Sx = ox : r.Sy = oy                                ' 射线起点 = 截断点
        r.Len_2d = s.ToeR
        r.Ex = ox + s.DirX * s.ToeR : r.Ey = oy + s.DirY * s.ToeR   ' 终点仍是坡口点
        ' Tail 保持原收尾方式：终点仍是坡口点（交地/截断语义不变）
        Return True
    End Function

    ' ===== dt_design_line（设计纵线节点表）=====

    ''' <summary>
    ''' 1) 建 dt_design_line：遍历设计纵线节点，逐节点查地形 z（数模 ElevateAtD，界外=NaN）、
    ''' 记设计高程 z（HW_slope XData）与折点类型（凹点=IsConcaveRight、凸点=非直行且非凹点、
    ''' 直行与起终点为空，与射线布设 4.3/4.4 同口径）。每次放坡重建。
    ''' </summary>
    Private Sub BuildDesignLineTable(verts As List(Of Point3d), nodeZ As Double())
        _designLine.Clear()
        Dim stAcc As Double = 0.0
        For k As Integer = 0 To verts.Count - 1
            If k > 0 Then
                stAcc += Math.Sqrt((verts(k).X - verts(k - 1).X) ^ 2 + (verts(k).Y - verts(k - 1).Y) ^ 2)
            End If
            Dim n As New DesignLineNode()
            n.Id = k : n.NodeNo = k
            n.X = verts(k).X : n.Y = verts(k).Y
            n.DesignZ = nodeZ(k)
            n.Station = stAcc
            Dim g As Double? = _model.ElevateAtD(verts(k).X, verts(k).Y)
            n.GroundZ = If(g.HasValue, g.Value, Double.NaN)
            If k > 0 AndAlso k < verts.Count - 1 Then
                If IsConcaveRight(verts(k - 1), verts(k), verts(k + 1), _sideLeft) Then
                    n.TurnKind = "凹点"
                ElseIf Not IsStraight(verts(k - 1), verts(k), verts(k + 1), _sideLeft) Then
                    n.TurnKind = "凸点"
                End If
            End If
            _designLine.Add(n)
        Next
    End Sub

    ''' <summary>按桩号从 dt_design_line 插值查询：节点x / 节点y / 设计高程z（桩号钳制到 [0, 总桩号]）。</summary>
    Private Sub DesignLineXyZAt(st As Double, ByRef x As Double, ByRef y As Double, ByRef dz As Double)
        If _designLine.Count = 0 Then
            x = 0.0 : y = 0.0 : dz = 0.0 : Return
        End If
        If st <= _designLine(0).Station Then
            x = _designLine(0).X : y = _designLine(0).Y : dz = _designLine(0).DesignZ : Return
        End If
        Dim last As DesignLineNode = _designLine(_designLine.Count - 1)
        If st >= last.Station Then
            x = last.X : y = last.Y : dz = last.DesignZ : Return
        End If
        For k As Integer = 0 To _designLine.Count - 2
            Dim n0 As DesignLineNode = _designLine(k), n1 As DesignLineNode = _designLine(k + 1)
            If st >= n0.Station AndAlso st <= n1.Station Then
                Dim t As Double = (st - n0.Station) / Math.Max(n1.Station - n0.Station, Eps)
                x = n0.X + (n1.X - n0.X) * t
                y = n0.Y + (n1.Y - n0.Y) * t
                dz = n0.DesignZ + (n1.DesignZ - n0.DesignZ) * t
                Return
            End If
        Next
        x = last.X : y = last.Y : dz = last.DesignZ
    End Sub

    ' ===== dt_slope_group（边坡段表）=====

    ''' <summary>
    ''' 零点是否落在平面转折点（凸点/凹点）上：有则返回该零点桩号（调用方弹窗并终止后续计算），否则返回 NaN。
    ''' 判定容差取半个采样步长（RayStep/2），保证"每个桩号点只属一类性质"（零点/普通点/凹点/凸点不重叠）。
    ''' </summary>
    Private Shared Function FirstZeroOnTurn(verts As List(Of Point3d), zeros As List(Of ZeroPointInfo),
                                            sideLeft As Boolean) As Double
        If zeros.Count = 0 Then Return Double.NaN
        Dim acc As Double = 0.0
        Dim vStat As New List(Of Double)()
        vStat.Add(0.0)
        For i As Integer = 0 To verts.Count - 2
            acc += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
            vStat.Add(acc)
        Next
        For i As Integer = 1 To verts.Count - 2
            Dim isTurn As Boolean = IsConcaveRight(verts(i - 1), verts(i), verts(i + 1), sideLeft) OrElse
                                    Not IsStraight(verts(i - 1), verts(i), verts(i + 1), sideLeft)
            If Not isTurn Then Continue For
            For Each z As ZeroPointInfo In zeros
                If Math.Abs(z.Station - vStat(i)) <= RayStep / 2.0 Then Return z.Station
            Next
        Next
        Return Double.NaN
    End Function

    ''' <summary>
    ''' 只查“零点同时是平面转折点，且前后两段边坡性质相同”的冲突。
    ''' 前后性质不同的零点属于正常挖填分界，允许保留。
    ''' </summary>
    Private Function FirstZeroOnTurnSameNature(verts As List(Of Point3d), zeros As List(Of ZeroPointInfo),
                                                nodeZ As Double()) As Double
        If zeros.Count = 0 OrElse verts Is Nothing OrElse verts.Count < 3 OrElse nodeZ Is Nothing Then Return Double.NaN
        Dim acc As Double = 0.0
        Dim vStat As New List(Of Double)()
        vStat.Add(0.0)
        For i As Integer = 0 To verts.Count - 2
            acc += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
            vStat.Add(acc)
        Next
        For i As Integer = 1 To verts.Count - 2
            If IsStraight(verts(i - 1), verts(i), verts(i + 1), True) Then Continue For
            For Each z As ZeroPointInfo In zeros
                If Math.Abs(z.Station - vStat(i)) > RayStep / 2.0 Then Continue For
                Dim eps As Double = Math.Min(1.0, Math.Max(0.05, Math.Min(vStat(i), vStat(i + 1) - vStat(i)) * 0.25))
                Dim sL As Double = Math.Max(0.0, z.Station - eps)
                Dim sR As Double = Math.Min(vStat(vStat.Count - 1), z.Station + eps)
                Dim tL As Integer = NatureSignAt(verts, nodeZ, sL)
                Dim tR As Integer = NatureSignAt(verts, nodeZ, sR)
                If tL <> 0 AndAlso tL = tR Then Return z.Station
            Next
        Next
        Return Double.NaN
    End Function

    Private Function NatureSignAt(verts As List(Of Point3d), nodeZ As Double(), sta As Double) As Integer
        If _model Is Nothing Then Return 0
        Dim zDes As Double = DesignZAtStation(verts, nodeZ, sta)
        Dim x As Double, y As Double
        PointAtStation(verts, sta, x, y)
        Dim g As Double? = _model.ElevateAtD(x, y, False)
        If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Return 0
        Dim f As Double = zDes - g.Value
        If Math.Abs(f) <= 1.0E-3 Then Return 0
        Return If(f < 0.0, -1, 1)
    End Function

    ''' <summary>
    ''' 生成 dt_slope_group：以零点与纵线起终点为断点，沿纵线按"设计高程-地面高程"符号划分边坡段，
    ''' 同类型且首尾相接的区间合并为一段；登记边坡标号 / 同类型编号 / 桩号区间 / 起终点 xy / 三维长度。
    ''' </summary>
    Private Function BuildSlopeGroups(verts As List(Of Point3d), nodeZ As Double(),
                                      zeros As List(Of ZeroPointInfo)) As List(Of SlopeGroup)
        Dim groups As New List(Of SlopeGroup)()
        Dim total As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            total += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
        Next
        Dim breaks As New List(Of Double)()
        breaks.Add(0.0)
        For Each z As ZeroPointInfo In zeros : breaks.Add(z.Station) : Next
        breaks.Add(total)
        breaks.Sort()
        Dim bs As New List(Of Double)()
        For Each b As Double In breaks
            If bs.Count = 0 OrElse b - bs(bs.Count - 1) > 1.0E-6 Then bs.Add(b)
        Next
        Dim cutNo As Integer = 0, fillNo As Integer = 0
        ' 第一遍：逐区间判定挖/填；无地形覆盖或恰为零（|f|≤Eps）的区间先留空，
        ' 第二遍再按前后已知类型补齐——保证分段连续覆盖整条纵线（否则该区间无边坡段，
        ' 平面坡口线会在该处断开，看起来就是"零点前后不接触"）。
        Dim s0s As New List(Of Double)(), s1s As New List(Of Double)(), typs As New List(Of String)()
        For i As Integer = 0 To bs.Count - 2
            Dim s0 As Double = bs(i), s1 As Double = bs(i + 1)
            If s1 - s0 <= Eps Then Continue For
            Dim mid As Double = (s0 + s1) / 2.0
            Dim zDes As Double = DesignZAtStation(verts, nodeZ, mid)
            Dim xx As Double, yy As Double
            PointAtStation(verts, mid, xx, yy)
            Dim g As Double? = _model.ElevateAtD(xx, yy, False)
            Dim typ As String = ""
            If g.HasValue Then
                ' 符号口径与 SlopeSection.IsCut/IsFill 严格一致：设计高程低于地面=挖方（f<0）、高于地面=填方（f>0）。
                ' （原先写成 f>0 判挖方，与断面自身的挖填判定相反，导致按段查到的类型与断面相反，
                '   平面坡口线/坡顶线/马道线的挖填配色跟着反，且 AssignGroups 匹配不上段号。）
                Dim f As Double = zDes - g.Value
                If Math.Abs(f) > Eps Then typ = If(f < 0.0, "挖方", "填方")
            End If
            s0s.Add(s0) : s1s.Add(s1) : typs.Add(typ)
        Next
        For i As Integer = 0 To typs.Count - 1
            If typs(i) <> "" Then Continue For
            Dim t As String = ""
            For k As Integer = i - 1 To 0 Step -1
                If typs(k) <> "" Then t = typs(k) : Exit For
            Next
            If t = "" Then
                For k As Integer = i + 1 To typs.Count - 1
                    If typs(k) <> "" Then t = typs(k) : Exit For
                Next
            End If
            typs(i) = t
        Next
        For i As Integer = 0 To typs.Count - 1
            Dim s0 As Double = s0s(i), s1 As Double = s1s(i), typ As String = typs(i)
            If typ = "" Then Continue For
            ' 同类型且与上一段桩号首尾相接 → 合并（零点处性质未变时不会拆段）
            If groups.Count > 0 AndAlso groups(groups.Count - 1).Type = typ AndAlso
               Math.Abs(groups(groups.Count - 1).EndStation - s0) <= 1.0E-6 Then
                Dim gl As SlopeGroup = groups(groups.Count - 1)
                gl.EndStation = s1
                PointAtStation(verts, s1, gl.EndX, gl.EndY)
                Continue For
            End If
            Dim grp As New SlopeGroup()
            grp.No = groups.Count + 1
            grp.Type = typ
            If typ = "挖方" Then
                cutNo += 1 : grp.TypeNo = cutNo
            Else
                fillNo += 1 : grp.TypeNo = fillNo
            End If
            grp.StartStation = s0 : grp.EndStation = s1
            PointAtStation(verts, s0, grp.StartX, grp.StartY)
            PointAtStation(verts, s1, grp.EndX, grp.EndY)
            groups.Add(grp)
        Next
        ' dt_slope_group 准备的最后阶段：回填三维长度与边坡名称（填=T+类型编号、挖=W+类型编号）
        For Each grp As SlopeGroup In groups
            grp.Len3D = Len3DOfStationRange(verts, nodeZ, grp.StartStation, grp.EndStation)
            grp.Name = If(grp.IsFill, "T", "W") & grp.TypeNo.ToString(CultureInfo.InvariantCulture)
        Next
        Return groups
    End Function

    ''' <summary>桩号处设计高程（沿纵线线性插值）。</summary>
    Private Shared Function DesignZAtStation(verts As List(Of Point3d), nodeZ As Double(), station As Double) As Double
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= Eps Then Continue For
            If station <= acc + len + Eps Then
                Dim t As Double = Math.Max(0.0, Math.Min(1.0, (station - acc) / len))
                Return nodeZ(i) + (nodeZ(i + 1) - nodeZ(i)) * t
            End If
            acc += len
        Next
        Return nodeZ(nodeZ.Length - 1)
    End Function

    ''' <summary>桩号处平面坐标（沿纵线线性插值），用于 dt_slope_group 的起终点 xy。</summary>
    Private Shared Sub PointAtStation(verts As List(Of Point3d), station As Double, ByRef x As Double, ByRef y As Double)
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim a As Point3d = verts(i), b As Point3d = verts(i + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= Eps Then Continue For
            If station <= acc + len + Eps Then
                Dim t As Double = Math.Max(0.0, Math.Min(1.0, (station - acc) / len))
                x = a.X + (b.X - a.X) * t : y = a.Y + (b.Y - a.Y) * t
                Return
            End If
            acc += len
        Next
        x = verts(verts.Count - 1).X : y = verts(verts.Count - 1).Y
    End Sub

    ''' <summary>桩号区间内设计纵线的三维长度（按 0.5m 采样累加 sqrt(ds²+dz²)）。</summary>
    Private Shared Function Len3DOfStationRange(verts As List(Of Point3d), nodeZ As Double(),
                                                s0 As Double, s1 As Double) As Double
        Dim len As Double = 0.0
        Dim s As Double = s0
        Dim zStart As Double = DesignZAtStation(verts, nodeZ, s)
        Do While s < s1 - Eps
            Dim sn As Double = Math.Min(s1, s + RayStep)
            Dim zEnd As Double = DesignZAtStation(verts, nodeZ, sn)
            len += Math.Sqrt((sn - s) ^ 2 + (zEnd - zStart) ^ 2)
            s = sn : zStart = zEnd
        Loop
        Return len
    End Function

    ''' <summary>
    ''' 按 dt_slope_group 的桩号区间给断面分配边坡标号（GroupId）：桩号落在两段分界的零点上时按断面自身
    ''' 挖/填性质选段；无地形覆盖等异常断面沿用上一段的标号。
    ''' </summary>
    Private Sub AssignGroups(secs As List(Of SlopeSection))
        If _groups.Count = 0 Then Return
        Dim lastGid As Integer = _groups(0).No
        For Each s As SlopeSection In secs
            Dim gid As Integer = 0
            For Each g As SlopeGroup In _groups
                If s.Station < g.StartStation - Eps OrElse s.Station > g.EndStation + Eps Then Continue For
                If s.IsCut AndAlso g.Type <> "挖方" Then Continue For
                If s.IsFill AndAlso g.Type <> "填方" Then Continue For
                gid = g.No : Exit For
            Next
            If gid = 0 Then gid = lastGid
            s.GroupId = gid : lastGid = gid
        Next
    End Sub

    ''' <summary>射线 dt 排序：桩号升序为主，同桩号按射线编号升序（射线编号布设时定死，此处不重排）。
    ''' 末尾校验主键 (桩号, 射线编号) 唯一性：重复时命令栏提示用户并抛异常，终止后续计算（由命令入口 Catch 接住）。</summary>
    Private Shared Sub SortRaysDt(dt As List(Of SlopeRay))
        dt.Sort(Function(a As SlopeRay, b As SlopeRay) As Integer
                    Dim c As Integer = a.Station.CompareTo(b.Station)
                    If c <> 0 Then Return c
                    Return a.RayNo.CompareTo(b.RayNo)
                End Function)
        ' id = 排序后的行号，每次重排从 0 递增；仅用于配对顺序/数组定位，不作外键。
        For i As Integer = 0 To dt.Count - 1 : dt(i).Id = i : Next
        ' 主键唯一性校验：排序后相邻同桩号且同编号即重复（桩号容差与同桩号分组一致）。
        Dim dupMsg As String = ""
        Dim k As Integer = 0
        While k < dt.Count - 1
            If Math.Abs(dt(k).Station - dt(k + 1).Station) <= 1.0E-9 AndAlso dt(k).RayNo = dt(k + 1).RayNo Then
                Dim st As Double = dt(k).Station, no As Integer = dt(k).RayNo
                Dim m As Integer = 0
                While k + m < dt.Count AndAlso Math.Abs(dt(k + m).Station - st) <= 1.0E-9 AndAlso
                      dt(k + m).RayNo = no
                    m += 1
                End While
                dupMsg &= "桩号 " & J(st) & " 编号 " & no & "（" & m & " 条，性质「" & dt(k).Kind & "」）；"
                k += m
            Else
                k += 1
            End If
        End While
        If dupMsg.Length > 0 Then
            Dim msg As String = "射线表主键 (桩号, 射线编号) 重复：" & dupMsg & "已终止后续计算，请核对设计纵线与放坡参数。"
            Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
            ed.WriteMessage(vbLf & prefix_name & msg)
            Throw New System.InvalidOperationException(msg)
        End If
    End Sub

    ''' <summary>
    ''' 沿设计纵线求填挖交界零点（桩号/xy/方向/设计高程），供射线 dt 与断面链共用，保证两处零点完全一致。
    ''' 求解走通用函数 ZeroPointFinder（输入/输出均为 dt）：纵线 × 数模三角形解析求交，不再依赖采样步长。
    ''' </summary>
    Private Function FindZeroPoints(verts As List(Of Point3d), nodeZ As Double()) As List(Of ZeroPointInfo)
        Dim out As New List(Of ZeroPointInfo)()
        If _model Is Nothing OrElse verts Is Nothing OrElse verts.Count < 2 Then Return out
        Dim dt As DataTable = ZeroPointFinder.Find(ZeroPointFinder.LineTable(verts, nodeZ), _model, RayStep)
        For Each r As DataRow In dt.Rows
            Dim z As New ZeroPointInfo()
            z.Station = CDbl(r(ZeroPointFinder.Z_STA))
            z.X = CDbl(r(ZeroPointFinder.Z_X))
            z.Y = CDbl(r(ZeroPointFinder.Z_Y))
            z.DirX = CDbl(r(ZeroPointFinder.Z_DIRX))
            z.DirY = CDbl(r(ZeroPointFinder.Z_DIRY))
            z.DesignZ = CDbl(r(ZeroPointFinder.Z_DZ))
            out.Add(z)
        Next
        Return out
    End Function

    ''' <summary>4.1 把填挖交界零点以"零点射线"加入射线 dt：桩号性质=普通点（零点），射线性质=法向射线，
    ''' 长度 0、终点=起点；该射线不参与断面链计算（第 5 步跳过）。</summary>
    Private Sub InsertZeroPointRays(zeros As List(Of ZeroPointInfo), dt As List(Of SlopeRay))
        For Each z As ZeroPointInfo In zeros
            Dim r As New SlopeRay()
            r.Station = z.Station
            r.Sx = z.X : r.Sy = z.Y : r.Ex = z.X : r.Ey = z.Y : r.Len_2d = 0.0 : r.Len_3d = 0.0
            r.DirX = z.DirX : r.DirY = z.DirY : r.Sz = z.DesignZ
            r.StationKind = SK_ZERO : r.Kind = RK_NORMAL : r.RayNo = 0
            r.Computed = False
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
                If s.Kind <> SectionKindE.Normal Then Continue For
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
                s.ForceCutFill = typ
                s.Nodes.Add(New SecNode(z.X, z.Y, z.DesignZ))
                s.Nodes(0).Kind = KD_DESIGN : s.Nodes(0).Level = 0 : s.Nodes(0).Num = 0
                s.DayIdx = 0 : s.ToeR = 0.0 : s.ToeZ = z.DesignZ : s.Tail = TailState.Day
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

    ''' <summary>理论坡面在偏距 v 处的高程：按参数表逐级 1:m 爬升 + 马道平台，走完设定级数后按末级坡度延伸。sgn=+1 挖 / -1 填。</summary>
    Private Shared Function ProfileZAt(designZ As Double, sgn As Integer, v As Double) As Double
        Return _par.ProfileZ(sgn > 0, designZ, sgn, v)
    End Function

    ''' <summary>把区间内断面截断到与凹点截断平面的交点：保留交点之前的节点（边坡点/马道点），清除坡口点，记录射线终点坐标。
    ''' 函数名沿用 Bisector=内部历史名（φ=0 特例下截断平面即角平分线）。</summary>
    Private Sub TruncateToBisector(s As SlopeSection, c As ChineCorner)
        Dim den As Double = s.DirX * c.BisY - s.DirY * c.BisX
        If Math.Abs(den) < Eps Then Return
        Dim wx As Double = c.Vx - s.X, wy As Double = c.Vy - s.Y
        Dim t0 As Double = (wx * c.BisY - wy * c.BisX) / den
        If t0 < 0.0 Then t0 = 0.0
        Dim kept As New List(Of SecNode)(), after As SecNode = Nothing
        For Each n As SecNode In s.Nodes
            Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
            If o <= t0 + Eps Then
                kept.Add(n)
            ElseIf after Is Nothing Then
                after = n
            End If
        Next
        If kept.Count = 0 AndAlso s.Nodes.Count > 0 Then kept.Add(s.Nodes(0))
        ' 链尾补截断点：不补则断面止于最后一个马道点/边坡点，末段坡面丢失（表现为"底部有马道"）
        If after IsNot Nothing AndAlso kept.Count > 0 AndAlso t0 > Eps AndAlso
           Not ReferenceEquals(after, kept(kept.Count - 1)) Then
            kept.Add(InterpSecNode(s, kept(kept.Count - 1), after, t0, KD_TOE, REL_NONE, SRC_CUT))
        End If
        s.Nodes = kept
        s.DayIdx = -1 : s.ToeR = Double.NaN : s.ToeZ = Double.NaN : s.RawToeR = Double.NaN
        s.Tail = TailState.Clip
        s.RayEndX = s.X + s.DirX * t0
        s.RayEndY = s.Y + s.DirY * t0
        ' 重排节点编号列（断面内从 0 递增）
        For i As Integer = 0 To s.Nodes.Count - 1 : s.Nodes(i).Num = i : Next
    End Sub

    ''' <summary>
    ''' 桩号插值：相邻断面间坡口偏距跨越某级坡顶/马道偏距时，插出一个"坡口恰落在该级特征点"的断面，
    ''' 使各级特征线与坡口线在端点严格相接，消除 0.5m 桩号步长造成的线头空隙。插入后重排 Order。
    ''' 补插断面分两类性质并入射线 dt（桩号性质=普通点（非零点））：坡顶补插（含延伸段）=
    ''' 「法向射线（边坡补插）」、马道补插=「法向射线（马道补插）」：
    ''' 插入前排除凸点/凹点位置及已有射线桩号，全部插入后统一 SortRaysDt 重排。
    ''' </summary>
    Private Sub InsertInterpolatedSections(secs As List(Of SlopeSection))
        Dim adds As New List(Of Tuple(Of Integer, Double, SlopeSection))()
        ' 已占用桩号：插入前射线 dt 的全部桩号 + 本轮已接收的补插桩号（后者防多区间补到同一桩号）
        Dim usedSta As New List(Of Double)()
        If _raysDt IsNot Nothing Then
            For Each r0 As SlopeRay In _raysDt : usedSta.Add(r0.Station) : Next
        End If
        For i As Integer = 0 To secs.Count - 2
            Dim a As SlopeSection = secs(i), b As SlopeSection = secs(i + 1)
            ' 仅同边坡段、链序相邻、同法向、均有坡口者参与。T1/T2（IsMiterStart）属凸点锥角/圆弧组，
            ' 与前段末根/后段首根普通射线之间不补插（原误判为 normalPair，在凸点前后直线段多出补差线）；
            ' 组内则全额补插：锥角 T1/T2↔虚拟射线、相邻虚拟射线（棱线 TJ 拉长≠1 在下方排除），
            ' 圆弧 T1/T2↔扇形、相邻扇形。
            If b.Order - a.Order <> 1 OrElse a.GroupId <> b.GroupId Then Continue For
            Dim ra0 As SlopeRay = a.RayRef, rb0 As SlopeRay = b.RayRef
            ' 棱线 TJ 与其相邻虚拟射线之间不补插
            If (ra0 IsNot Nothing AndAlso ra0.IsMiter) OrElse (rb0 IsNot Nothing AndAlso rb0.IsMiter) Then Continue For
            Dim aStart As Boolean = ra0 IsNot Nothing AndAlso ra0.IsMiterStart
            Dim bStart As Boolean = rb0 IsNot Nothing AndAlso rb0.IsMiterStart
            Dim normalPair As Boolean = a.Kind = SectionKindE.Normal AndAlso b.Kind = SectionKindE.Normal AndAlso
                                        Not aStart AndAlso Not bStart
            Dim miterPair As Boolean = (a.Kind = SectionKindE.MiterVirtual OrElse aStart) AndAlso
                                       (b.Kind = SectionKindE.MiterVirtual OrElse bStart)
            Dim arcPair As Boolean = Not normalPair AndAlso Not miterPair AndAlso ra0 IsNot Nothing AndAlso rb0 IsNot Nothing AndAlso
                ra0.Station = rb0.Station AndAlso ra0.StationKind = SK_CONVEX AndAlso rb0.StationKind = SK_CONVEX AndAlso
                (ra0.Kind = RK_ANGLE OrElse aStart) AndAlso (rb0.Kind = RK_ANGLE OrElse bStart)
            If Not normalPair AndAlso Not miterPair AndAlso Not arcPair Then Continue For
            ' 圆弧过渡的角度射线带水平拉长系数（各级偏距按比例放大），不要求系数为 1、方向相同
            If Not arcPair AndAlso (Math.Abs(a.Scale - 1.0) > TOL_O OrElse Math.Abs(b.Scale - 1.0) > TOL_O) Then Continue For
            If Not arcPair AndAlso (Math.Abs(a.DirX - b.DirX) > 1.0E-6 OrElse Math.Abs(a.DirY - b.DirY) > 1.0E-6) Then Continue For
            If a.DayIdx < 0 OrElse b.DayIdx < 0 Then Continue For
            ' 已在凸点截断平面截断的断面：坡口偏距、起算点均还原到截断前（原起点）；cutA/cutB = 被截掉的起点长度（未截断为 0）
            Dim rA As Double = If(a.MiterCut, a.ToeBeforeTrim, a.ToeR), rB As Double = If(b.MiterCut, b.ToeBeforeTrim, b.ToeR)
            Dim cutA As Double = rA - a.ToeR, cutB As Double = rB - b.ToeR
            If Double.IsNaN(rA) OrElse Double.IsNaN(rB) Then Continue For
            Dim nLv As Integer = _par.CountOf(a.IsCut)
            ' 某级点的偏距 = 参数偏距 × 该射线的水平拉长系数（非圆弧均为 1），在 a、b 两断面上分别为 v0·sA、v0·sB；
            ' 小于该断面的坡口偏距即该断面有此级点。一侧有一侧没有时，在该级线与坡口线的交点处补插
            Dim sA As Double = If(arcPair, a.Scale, 1.0), sB As Double = If(arcPair, b.Scale, 1.0)
            Dim ax As Double = a.X - a.DirX * cutA, ay As Double = a.Y - a.DirY * cutA
            Dim bx As Double = b.X - b.DirX * cutB, by As Double = b.Y - b.DirY * cutB
            Dim addFill As Action(Of Double, Integer, String) =
                Sub(v0 As Double, lv As Integer, kind As String)
                    Dim vA As Double = v0 * sA, vB As Double = v0 * sB
                    ' 某断面有此级点：偏距 ≥ 被截掉的起点长度（锥角过渡的射线在凸点截断平面处截断）且 < 坡口偏距
                    Dim hasA As Boolean = vA >= cutA - Eps AndAlso vA < rA - Eps
                    Dim hasB As Boolean = vB >= cutB - Eps AndAlso vB < rB - Eps
                    If hasA = hasB Then Exit Sub
                    ' 补插位置取两侧分界偏距的交点：分界 = 坡口偏距（该级线与坡口线相交处）或截断长度（该级线与截断平面相交处）
                    Dim byToeA As Boolean = Not hasA AndAlso vA >= rA - Eps, byToeB As Boolean = Not hasB AndAlso vB >= rB - Eps
                    Dim xA As Double = If(Not byToeA AndAlso (Not hasA OrElse Not byToeB), cutA, rA)
                    Dim xB As Double = If(Not byToeB AndAlso (Not hasB OrElse Not byToeA), cutB, rB)
                    If Math.Abs(xB - xA) <= Eps Then Exit Sub
                    Dim t As Double = (vA - xA) / (xB - xA)
                    If t <= Eps OrElse t >= 1.0 - Eps Then Exit Sub
                    Dim sc As SlopeSection = MakeInterpSection(a, b, t, v0 * (sA + (sB - sA) * t), lv, kind, lv, ax, ay, bx, by,
                                                               sA + (sB - sA) * t)
                    ' 圆弧过渡：方向 = 自 a 方向转向 b 方向，旋转角 = 两射线总转角 × t，按原始相邻射线 a、b 计算；
                    ' 节点原沿 a 方向生成，随之绕起点旋转
                    If arcPair Then
                        Dim dr As Vector2d = Rot(New Vector2d(a.DirX, a.DirY),
                                                 SignedAngle(New Vector2d(a.DirX, a.DirY), New Vector2d(b.DirX, b.DirY)) * t)
                        For Each nd As SecNode In sc.Nodes
                            Dim o As Double = (nd.X - sc.X) * sc.DirX + (nd.Y - sc.Y) * sc.DirY
                            nd.X = sc.X + dr.X * o : nd.Y = sc.Y + dr.Y * o
                        Next
                        sc.DirX = dr.X : sc.DirY = dr.Y : sc.Kind = SectionKindE.Fan
                    End If
                    ' 凸点（圆弧/锥角）虚拟射线：各射线桩号、起点均与凸点相同，不能按桩号查重，直接接收
                    If arcPair OrElse miterPair OrElse CanInsertInterp(sc, usedSta) Then
                        If Not arcPair AndAlso Not miterPair Then usedSta.Add(sc.Station)
                        adds.Add(Tuple.Create(i + 1, t, sc))
                    End If
                End Sub
            For k As Integer = 1 To nLv
                ' 第 k 级坡顶偏距、第 k 级马道外缘偏距（含末级马道；延伸段无坡顶线/马道线，不补插）
                Dim vTop As Double = _par.TopO(a.IsCut, k, 1.0)
                addFill(vTop, k, KD_SLOPE)
                Dim vBerm As Double = _par.BermO(a.IsCut, k, 1.0)
                If vBerm > vTop + Eps Then addFill(vBerm, k, KD_BERME)
            Next
        Next
        ' 插入位置降序、同位置按插值参数降序，保证从后往前插入后顺序正确
        adds.Sort(Function(x As Tuple(Of Integer, Double, SlopeSection), y As Tuple(Of Integer, Double, SlopeSection))
                       If x.Item1 <> y.Item1 Then Return y.Item1.CompareTo(x.Item1)
                       Return y.Item2.CompareTo(x.Item2)
                   End Function)
        For Each it In adds
            secs.Insert(it.Item1, it.Item3)
            Dim s As SlopeSection = it.Item3
            If _raysDt Is Nothing Then Continue For
            Dim r As SlopeRay = MakeInterpRay(s)
            ' 凸点锥角处补插：桩号性质=凸点、断面性质=凸点虚拟；投影桩号取两邻虚拟射线的线性插值，供组内重排序编号
            Dim ra As SlopeRay = secs(it.Item1 - 1).RayRef, rb As SlopeRay = secs(it.Item1 + 1).RayRef
            If ra Is Nothing OrElse rb Is Nothing Then Continue For
            If ra.Station = rb.Station AndAlso ra.StationKind = SK_CONVEX Then
                ' 凸点处补插射线：桩号性质=凸点、桩号=凸点桩号；投影桩号取两邻射线的线性插值，供组内重排序编号
                r.StationKind = SK_CONVEX
                r.ProjSta = ra.ProjSta + (rb.ProjSta - ra.ProjSta) * it.Item2
                If ra.Kind = RK_ANGLE OrElse rb.Kind = RK_ANGLE Then
                    ' 圆弧过渡：性质=角度射线（方向与节点已在补插时按原始相邻射线旋转到位）
                    r.Kind = RK_ANGLE : r.IsFan = True : r.IsVertex = True
                Else
                    ' 锥角过渡：性质=法向射线（凸点锥角虚拟射线马道/边坡补插）；与同组虚拟射线一样在凸点截断平面交点截断
                    s.Kind = SectionKindE.MiterVirtual : r.IsMiterVirtual = True
                    Dim lastNode As SecNode = If(s.Nodes.Count > 0, s.Nodes(s.Nodes.Count - 1), Nothing)
                    r.Kind = If(lastNode IsNot Nothing AndAlso lastNode.Kind = KD_BERME, RK_MT_BERM_FILL, RK_MT_SLOPE_FILL)
                    Dim mc As MiterCornerInfo = _miterCorners.Find(Function(m As MiterCornerInfo) m.TJ.Station = r.Station)
                    If mc IsNot Nothing AndAlso
                       Not TruncateMiterRay(r, s, PlaneHitT(mc.TJ.Sx, mc.TJ.Sy, New Vector2d(mc.TJ.DirX, mc.TJ.DirY),
                                                           r.Sx, r.Sy, r.DirX, r.DirY)) Then
                        ' 坡口已不到截断平面（保留段为空）：该级特征点补插在本桩号不成立，整条作废
                        secs.RemoveAt(it.Item1)
                        Continue For
                    End If
                End If
            End If
            s.RayRef = r              ' 断面与射线互挂，重算时直接复用、不重复生成
            _secByRay(r) = s
            _raysDt.Add(r)
        Next
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
        RenumberMiterRays()
        If _raysDt IsNot Nothing Then SortRaysDt(_raysDt)   ' 统一重排：桩号升序、同桩号按射线编号升序
    End Sub

    ''' <summary>凸点锥角处射线重新编号（补插射线插入后调用）：T1=0、与 T1 同向的射线（虚拟+补插）按投影桩号升序、
    ''' TJ、与 T2 同向的射线（虚拟+补插）按投影桩号升序、T2；保证 (桩号, 射线编号) 唯一且顺序为 T1→TX1→TJ→TX2→T2。</summary>
    Private Sub RenumberMiterRays()
        For Each tj As SlopeRay In _raysDt
            If tj.Kind <> RK_CONVEX_TRIM Then Continue For
            Dim t1 As SlopeRay = Nothing, t2 As SlopeRay = Nothing
            Dim same As New List(Of SlopeRay)()
            For Each r As SlopeRay In _raysDt
                If r.Station <> tj.Station Then Continue For
                If r.Kind = RK_MITER_START Then t1 = r
                If r.Kind = RK_MITER_END Then t2 = r
                If r.Kind = RK_MITER_VIRTUAL OrElse r.Kind = RK_BERM_FILL OrElse r.Kind = RK_SLOPE_FILL OrElse
                   r.Kind = RK_MT_BERM_FILL OrElse r.Kind = RK_MT_SLOPE_FILL Then same.Add(r)
            Next
            If t1 Is Nothing OrElse t2 Is Nothing Then Continue For
            Dim no As Integer = 1
            For Each side As SlopeRay In New SlopeRay() {t1, t2}
                If side Is t2 Then tj.RayNo = no : no += 1
                Dim grp As New List(Of SlopeRay)(same.FindAll(Function(r As SlopeRay) As Boolean
                                                                 Return Math.Abs(r.DirX - side.DirX) < 1.0E-6 AndAlso
                                                                        Math.Abs(r.DirY - side.DirY) < 1.0E-6
                                                             End Function))
                grp.Sort(Function(x As SlopeRay, y As SlopeRay) x.ProjSta.CompareTo(y.ProjSta))
                For Each r As SlopeRay In grp
                    r.RayNo = no : no += 1
                Next
            Next
            t1.RayNo = 0 : t2.RayNo = no
        Next
        ' 圆弧过渡的凸点（同桩号无 TJ）：T1=0、角度射线（含补插）自 T1 方向向后段方向旋转的角度升序、T2 最后
        For Each t1 As SlopeRay In _raysDt
            If t1.Kind <> RK_MITER_START Then Continue For
            Dim tjHere As SlopeRay = _raysDt.Find(Function(r As SlopeRay) As Boolean
                                                      Return r.Kind = RK_CONVEX_TRIM AndAlso r.Station = t1.Station
                                                  End Function)
            Dim t2 As SlopeRay = _raysDt.Find(Function(r As SlopeRay) As Boolean
                                                  Return r.Kind = RK_MITER_END AndAlso r.Station = t1.Station
                                              End Function)
            If tjHere IsNot Nothing OrElse t2 Is Nothing Then Continue For
            Dim fan As New List(Of SlopeRay)(_raysDt.FindAll(Function(r As SlopeRay) As Boolean
                                                                 Return r.Station = t1.Station AndAlso r.Kind = RK_ANGLE
                                                             End Function))
            fan.Sort(Function(x As SlopeRay, y As SlopeRay) As Integer
                         Return SignedAngle(New Vector2d(t1.DirX, t1.DirY), New Vector2d(x.DirX, x.DirY)).
                                CompareTo(SignedAngle(New Vector2d(t1.DirX, t1.DirY), New Vector2d(y.DirX, y.DirY)))
                     End Function)
            For i As Integer = 0 To fan.Count - 1 : fan(i).RayNo = i + 1 : Next
            t2.RayNo = fan.Count + 1
        Next
    End Sub

    ''' <summary>补插断面能否并入射线 dt：①位置不在凸点/凹点（已有角度射线的起点）上；②桩号不与已有射线重复。</summary>
    Private Function CanInsertInterp(s As SlopeSection, usedSta As List(Of Double)) As Boolean
        If _raysDt IsNot Nothing Then
            For Each r As SlopeRay In _raysDt
                If r.StationKind <> SK_CONCAVE AndAlso r.StationKind <> SK_CONVEX Then Continue For
                Dim dx As Double = s.X - r.Sx, dy As Double = s.Y - r.Sy
                If dx * dx + dy * dy <= TOL_O * TOL_O Then Return False
            Next
        End If
        For Each st As Double In usedSta
            If Math.Abs(st - s.Station) <= 1.0E-6 Then Return False
        Next
        Return True
    End Function

    ''' <summary>由补插断面构造射线：按末节点性质区分——马道点=「法向射线（马道补插）」、
    ''' 边坡点/坡口点（坡顶及延伸段）=「法向射线（边坡补插）」；桩号性质普通点（非零点），终点=该特征点处坡口。</summary>
    Private Function MakeInterpRay(s As SlopeSection) As SlopeRay
        Dim r As New SlopeRay()
        r.Station = s.Station
        r.Sx = s.X : r.Sy = s.Y : r.Sz = s.DesignZ
        r.DirX = s.DirX : r.DirY = s.DirY
        Dim v As Double = s.ToeR
        r.Len_2d = v
        r.Ex = s.X + s.DirX * v : r.Ey = s.Y + s.DirY * v
        Dim gz As Double? = Nothing
        If _model IsNot Nothing Then gz = _model.ElevateAtD(r.Ex, r.Ey, False)
        r.Ez = If(gz.HasValue, gz.Value, Double.NaN)
        Dim dz As Double = If(Double.IsNaN(r.Ez), 0.0, r.Ez - r.Sz)
        r.Len_3d = Math.Sqrt(v * v + dz * dz)
        r.StationKind = SK_NORMAL : r.Kind = If(s.Nodes.Count > 0 AndAlso s.Nodes(s.Nodes.Count - 1).Kind = KD_BERME,
                                                RK_BERM_FILL, RK_SLOPE_FILL)
        r.RayNo = 0
        r.Computed = True
        Return r
    End Function

    ''' <summary>构造桩号插值断面：位置/设计高程线性插值，节点链按参数表（逐级坡度+马道宽）生成，坡口强制落在偏距 v（第 k 级特征点）。
    ''' kindToe/levelToe=坡口节点的性质与等级：坡顶插值传（边坡点,k）使坡顶线端点与坡口线在此严格相接；
    ''' 马道插值传（马道点,k）；k&gt;级数 的延伸插值传（坡口点,0）。</summary>
    Private Function MakeInterpSection(a As SlopeSection, b As SlopeSection, t As Double,
                                       v As Double, k As Integer, kindToe As String, levelToe As Integer,
                                       Optional startX As Double = Double.NaN, Optional startY As Double = Double.NaN,
                                       Optional endX As Double = Double.NaN, Optional endY As Double = Double.NaN,
                                       Optional scale As Double = 1.0) As SlopeSection
        ' startX/Y、endX/Y：断面 a、b 的起算点（凸点截断断面传截断前的原起点；默认取各自起点）
        ' scale：补插断面的水平拉长系数（圆弧过渡的角度射线按两邻射线内插；其余为 1），各级偏距按它放大
        If Double.IsNaN(startX) Then startX = a.X : startY = a.Y
        If Double.IsNaN(endX) Then endX = b.X : endY = b.Y
        Dim s As New SlopeSection()
        s.X = startX + (endX - startX) * t : s.Y = startY + (endY - startY) * t
        s.Station = a.Station + (b.Station - a.Station) * t
        s.DesignZ = a.DesignZ + (b.DesignZ - a.DesignZ) * t
        s.DirX = a.DirX : s.DirY = a.DirY
        s.GroupId = a.GroupId : s.Scale = scale
        Dim g As Double? = _model.ElevateAtD(s.X, s.Y, False)
        s.GroundZ = If(g.HasValue, g.Value, Double.NaN)
        s.ToeR = v : s.ToeZ = s.DesignZ + s.SlopeSign * _par.CumH(s.IsCut, k) : s.RawToeR = v : s.Tail = TailState.Day
        s.Nodes.Add(New SecNode(s.X, s.Y, s.DesignZ))
        s.Nodes(0).Kind = KD_DESIGN : s.Nodes(0).Level = 0 : s.Nodes(0).Num = 0
        Dim nLv As Integer = _par.CountOf(s.IsCut)
        Dim j As Integer = 1
        Dim cumH As Double = 0.0
        Do While j <= nLv
            cumH += _par.HAt(s.IsCut, j)
            Dim vTop As Double = _par.TopO(s.IsCut, j, scale)
            If vTop >= v - Eps Then Exit Do
            s.Nodes.Add(New SecNode(s.X + s.DirX * vTop, s.Y + s.DirY * vTop,
                                    s.DesignZ + s.SlopeSign * cumH))
            s.Nodes(s.Nodes.Count - 1).Kind = KD_SLOPE : s.Nodes(s.Nodes.Count - 1).Level = j
            s.Nodes(s.Nodes.Count - 1).Num = s.Nodes.Count - 1
            ' 该级马道（含末级）：坡口落在马道内（宽度不足）时马道点不入链，坡口点即交地点
            Dim vBerm As Double = _par.BermO(s.IsCut, j, scale)
            If vBerm > v - Eps Then Exit Do
            If vBerm > vTop + Eps Then
                s.Nodes.Add(New SecNode(s.X + s.DirX * vBerm, s.Y + s.DirY * vBerm,
                                        s.DesignZ + s.SlopeSign * cumH))
                s.Nodes(s.Nodes.Count - 1).Kind = KD_BERME : s.Nodes(s.Nodes.Count - 1).Level = j
                s.Nodes(s.Nodes.Count - 1).Num = s.Nodes.Count - 1
            End If
            If j >= nLv Then Exit Do
            j += 1
        Loop
        Dim nToe As New SecNode(s.X + s.DirX * v, s.Y + s.DirY * v, s.ToeZ)
        nToe.Kind = kindToe : nToe.Level = levelToe : nToe.Num = s.Nodes.Count
        s.Nodes.Add(nToe)
        s.DayIdx = nToe.Num
        Return s
    End Function

    ''' <summary>
    ''' 5. 断面链计算：按射线 dt 的桩号逐条遍历，只计算"射线是否已计算=N"的射线（预计算过的直接复用），
    ''' 返回按 dt 顺序排列的断面表。零点射线不参与计算：长度 0、终点=起点。
    ''' </summary>
    Private Function ComputeSections() As List(Of SlopeSection)
        Dim secs As New List(Of SlopeSection)()
        For Each r As SlopeRay In _raysDt
            ' 5.2 零点射线不计算断面：长度 0、终点=起点
            If r.StationKind = SK_ZERO Then
                r.Computed = False : r.Len_2d = 0.0 : r.Len_3d = 0.0 : r.Ex = r.Sx : r.Ey = r.Sy : r.Ez = r.Sz
                Continue For
            End If
            ' 5.3 棱线射线不在主循环计算（规格：凹点/凸点计算阶段统一计算——
            '     AJ/TJ 需先完成凹点裁剪与 A1/A2（凸点 D1/D2）临界补插才能定终点）
            If r.Kind = RK_ANGLE OrElse r.Kind = RK_CHINE_TRIM OrElse r.Kind = RK_CONVEX_TRIM Then Continue For
            ' 4.5 凹点/凸点锥坡预计算过的射线（已计算=Y）直接取用，不重复计算
            If r.Computed Then
                Dim done As SlopeSection = Nothing
                If _secByRay.TryGetValue(r, done) AndAlso done IsNot Nothing Then secs.Add(done)
                Continue For
            End If
            secs.Add(GetSection(r))
        Next
        ' 兜底：地形起伏使 (m-n) 非单调时，个别断面的坡口会越过截断平面却落在 A1/A2 之外，
        ' 在凹点桩号窗口内逐条检查，交点落在桩号点~坡口点之间且在凹点截断射线正侧者一律截断到交点。
        TrimChineOvershoot(secs)
        ' 凹点临界补插：与「无坡口点」射线相邻的法向射线之间插值出「坡口距离=截断平面距离」的临界桩号
        ' （后段侧=A1、前段侧=A2，补插射线性质=法向射线（凹点临界补插射线））
        InsertChineBoundaryRays(secs)
        ' 棱线射线（凹点 AJ / 凸点 TJ）：终点=A1/D1 坡口点、第二终点=A2/D2 坡口点，按临时放坡参数计算马道点/边坡点
        ComputeRidgeSections(secs)
        ' 兜底：圆弧过渡的凸点扇形角度射线（RK_ANGLE）仍按常规方式计算（保留坡口点，不参与棱线收尾）；
        ' AJ/TJ 已由上面的棱线函数算过（Computed=Y），此处只补算未算的扇形射线
        For Each r As SlopeRay In _raysDt
            If r.Kind <> RK_ANGLE OrElse r.Computed Then Continue For
            GetSection(r)
        Next
        ' 按射线 dt 顺序重建断面链（纳入新插入的 A1/A2 与角度射线断面），重排链序
        secs.Clear()
        For Each r As SlopeRay In _raysDt
            If r.StationKind = SK_ZERO Then Continue For
            Dim s As SlopeSection = Nothing
            If _secByRay.TryGetValue(r, s) AndAlso s IsNot Nothing Then secs.Add(s)
        Next
        For i As Integer = 0 To secs.Count - 1 : secs(i).Order = i : Next
        SyncRays()
        Return secs
    End Function

    ''' <summary>凹点两侧桩号窗口内，坡口越过凹点截断平面的断面截断到交点（不记坡口点、终点记交点）。</summary>
    Private Sub TrimChineOvershoot(secs As List(Of SlopeSection))
        If _chineCorners.Count = 0 Then Return
        For Each c As ChineCorner In _chineCorners
            Dim cStation As Double = c.Ray.Station
            For Each s As SlopeSection In secs
                If s.Kind <> SectionKindE.Normal Then Continue For
                If Math.Abs(s.Station - cStation) > CHINE_TRIM_WINDOW Then Continue For
                If Double.IsNaN(s.RawToeR) OrElse s.RawToeR <= Eps Then Continue For
                Dim den As Double = s.DirX * c.BisY - s.DirY * c.BisX
                If Math.Abs(den) < Eps Then Continue For
                Dim wx As Double = c.Vx - s.X, wy As Double = c.Vy - s.Y
                Dim t0 As Double = (wx * c.BisY - wy * c.BisX) / den
                Dim t1 As Double = (wx * s.DirY - wy * s.DirX) / den
                If t0 <= Eps OrElse t0 >= s.RawToeR - Eps Then Continue For
                If t1 < -Eps Then Continue For
                s.ToeBeforeTrim = s.RawToeR      ' 截断会清掉 RawToeR，先留原值给 A1/A2 插值
                TruncateToBisector(s, c)
                ' 补标射线性质：被截断到凹点截断平面的断面终点不是坡口点（规格：法向射线（无坡口点））；
                '     仅普通法向射线才重标，A1/A2（凹点临界补插射线）保持原性质不被升级
                If s.RayRef IsNot Nothing AndAlso s.RayRef.Kind = RK_NORMAL Then s.RayRef.Kind = RK_NO_TOE
            Next
        Next
    End Sub

    ''' <summary>
    ''' 凹点临界补插（规格·凹点射线计算）：凹点窗口内被截断成「法向射线（无坡口点）」的射线，
    ''' 与其相邻的法向射线之间必存在一个「到截断平面距离=到坡口点距离」的桩号——线性插值求出并插入射线 dt：
    ''' 后段侧记 A1、前段侧记 A2（挂到 ChineCorner.RayA1/RayA2），射线性质=法向射线（凹点临界补插射线）、
    ''' 桩号性质=普通点（非零点）、终点=坡口点（参与坡口折线）。断面即时计算（GetSection，已计算=Y），
    ''' 插入后 SortRaysDt 统一重排。
    ''' </summary>
    Private Sub InsertChineBoundaryRays(secs As List(Of SlopeSection))
        If _chineCorners.Count = 0 Then Return
        Dim added As Boolean = False
        Dim doneNormal As New HashSet(Of SlopeRay)()
        For Each c As ChineCorner In _chineCorners
            Dim cSt As Double = c.Ray.Station
            For i As Integer = 0 To _raysDt.Count - 1
                Dim rn As SlopeRay = _raysDt(i)
                ' 只认「法向射线（无坡口点）」（窗口内被截断的普通法向射线；A1/A2 临界射线不参与配对）
                If rn.Kind <> RK_NO_TOE Then Continue For
                If Math.Abs(rn.Station - cSt) > CHINE_TRIM_WINDOW Then Continue For
                If i > 0 AndAlso _raysDt(i - 1).Kind = RK_NORMAL AndAlso doneNormal.Add(_raysDt(i - 1)) Then
                    If TryInsertChineBoundary(c, _raysDt(i - 1), rn, secs) Then added = True
                End If
                If i < _raysDt.Count - 1 AndAlso _raysDt(i + 1).Kind = RK_NORMAL AndAlso doneNormal.Add(_raysDt(i + 1)) Then
                    If TryInsertChineBoundary(c, _raysDt(i + 1), rn, secs) Then added = True
                End If
            Next
        Next
        If added Then SortRaysDt(_raysDt)
    End Sub

    ''' <summary>在法向射线 rN（坡口未越平面）与「无坡口点」射线 rC（坡口已越平面）之间，
    ''' 按「坡口偏距 − 平面交点参数」线性插值求零点桩号，插入临界射线（A1/A2）并计算其断面。</summary>
    Private Function TryInsertChineBoundary(c As ChineCorner, rN As SlopeRay, rC As SlopeRay,
                                            secs As List(Of SlopeSection)) As Boolean
        Dim sN As SlopeSection = Nothing, sC As SlopeSection = Nothing
        If Not _secByRay.TryGetValue(rN, sN) OrElse sN Is Nothing Then Return False
        If Not _secByRay.TryGetValue(rC, sC) OrElse sC Is Nothing Then Return False
        ' 坡口偏距：被截断的「无坡口点」射线 RawToeR 已清空，取截断前原值
        Dim toeN As Double = ToeBeforeTrimOf(sN), toeC As Double = ToeBeforeTrimOf(sC)
        If Double.IsNaN(toeN) OrElse Double.IsNaN(toeC) Then Return False
        Dim bis As New Vector2d(c.BisX, c.BisY)
        Dim t0N As Double = PlaneHitT(c.Vx, c.Vy, bis, rN.Sx, rN.Sy, rN.DirX, rN.DirY)
        Dim t0C As Double = PlaneHitT(c.Vx, c.Vy, bis, rC.Sx, rC.Sy, rC.DirX, rC.DirY)
        If Double.IsInfinity(t0N) OrElse Double.IsInfinity(t0C) Then Return False
        ' f = 坡口偏距 − 平面交点参数：法向射线 f<0（坡口未越平面）、无坡口点射线 f>0（坡口已越平面）
        Dim fN As Double = toeN - t0N
        Dim fC As Double = toeC - t0C
        If fN >= 0.0 OrElse fC <= 0.0 OrElse (fC - fN) < Eps Then Return False
        Dim sta As Double = rN.Station + (rC.Station - rN.Station) * (-fN) / (fC - fN)
        If sta <= rN.Station + Eps OrElse sta >= rC.Station - Eps Then Return False
        Dim bx As Double, by As Double, bz As Double
        DesignLineXyZAt(sta, bx, by, bz)
        Dim r As New SlopeRay()
        r.Station = sta : r.Sx = bx : r.Sy = by : r.Sz = bz
        r.DirX = rN.DirX : r.DirY = rN.DirY
        r.StationKind = SK_NORMAL : r.Kind = RK_CHINE_CRITICAL : r.RayNo = 0
        r.Cap = rN.Cap
        r.ChineSide = If(sta < c.Ray.Station, 2, 1)   ' 前段侧=A2、后段侧=A1
        ' S1/S2 只算断面求坡口点 AD1/AD2，不入射线表和节点表（规格）
        GetSection(r)
        If r.ChineSide = 1 Then
            c.RayA1 = r
        Else
            c.RayA2 = r
        End If
        Return True
    End Function

    ''' <summary>
    ''' 棱线射线计算（凹点截断射线 AJ / 凸点截断射线 TJ，规格·凹点/凸点射线计算）：
    ''' 射线终点=第一临界射线坡口点（AJ→AD1，TJ→TD1），第二终点=第二临界射线坡口点（AD2，TD2），均位于截断平面内；
    ''' 断面按临时放坡参数计算（Scale=1/g_ridge 棱线视坡率口径：坡率更缓、马道更宽、级高不变），
    ''' 自身算出的坡口点忽略。
    ''' </summary>
    Private Sub ComputeRidgeSections(secs As List(Of SlopeSection))
        Dim ridges As New List(Of Tuple(Of SlopeRay, SlopeRay, SlopeRay))()
        For Each c As ChineCorner In _chineCorners
            ridges.Add(Tuple.Create(c.Ray, c.RayA1, c.RayA2))
        Next
        For Each m As MiterCornerInfo In _miterCorners
            ridges.Add(Tuple.Create(m.TJ, m.D1, m.D2))
        Next
        For Each t As Tuple(Of SlopeRay, SlopeRay, SlopeRay) In ridges
            Dim ridge As SlopeRay = t.Item1
            If ridge Is Nothing OrElse ridge.Computed Then Continue For
            Dim ex As Double = Double.NaN, ey As Double = Double.NaN
            Dim ex2 As Double = Double.NaN, ey2 As Double = Double.NaN
            If t.Item2 IsNot Nothing Then RayToeXY(t.Item2, ex, ey)
            If t.Item3 IsNot Nothing Then RayToeXY(t.Item3, ex2, ey2)
            If Double.IsNaN(ex) AndAlso Double.IsNaN(ex2) Then
                ' 两侧临界射线均缺失（临界插值失败或该侧未布出虚拟射线）：棱线终点无法确定，
                ' 不做截断，保留整条节点链（TrimAngleRaySection 对 dEnd=NaN 直接返回）
                Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage(
                    vbLf & prefix_name & "提示：桩号 " & J(ridge.Station) & " 处棱线射线两侧临界射线均缺失，未能确定终点，断面不做截断，保留整条节点链。")
            ElseIf Double.IsNaN(ex) Then
                ex = ex2 : ey = ey2                    ' 第一临界射线缺失时以第二终点作终点
            End If
            Dim s As SlopeSection = GetSection(ridge)
            TrimAngleRaySection(s, ridge, ex, ey, ex2, ey2)
            secs.Add(s)
        Next
    End Sub

    ''' <summary>取射线坡口点 xy（断面 RawToeR 沿射线方向投影）；无坡口（NaN/≤0）返回 False。</summary>
    Private Function RayToeXY(r As SlopeRay, ByRef px As Double, ByRef py As Double) As Boolean
        Dim s As SlopeSection = Nothing
        If Not _secByRay.TryGetValue(r, s) OrElse s Is Nothing Then Return False
        If Double.IsNaN(s.RawToeR) OrElse s.RawToeR <= Eps Then Return False
        px = s.X + s.DirX * s.RawToeR : py = s.Y + s.DirY * s.RawToeR
        Return True
    End Function

    ''' <summary>棱线射线：凹点截断射线 AJ / 凸点截断射线 TJ。它们的断面只描述设计坡面，不参与交地判定。</summary>
    Private Shared Function IsRidgeRay(r As SlopeRay) As Boolean
        If r Is Nothing Then Return False
        Return r.Kind = RK_CHINE_TRIM OrElse r.Kind = RK_CONVEX_TRIM
    End Function

    ''' <summary>
    ''' 棱线射线（AJ/TJ）断面收尾：只保留设计点与各级边坡点/马道点，坡口点/延伸点/截断点一律舍弃
    ''' （规格：忽略计算出的坡口点）；终点记第一终点、第二终点（缺失为 NaN），收尾方式记 Clip。
    ''' 节点链不按终点偏距裁剪：棱线是两侧坡面的交线，每一级都必须在棱线上有节点，
    ''' 否则各级坡面在角部无处可配，全部收口到一个点上（凸点曾因此只算出 3 个点）。
    ''' </summary>
    Private Sub TrimAngleRaySection(s As SlopeSection, r As SlopeRay, ex As Double, ey As Double,
                                    ex2 As Double, ey2 As Double)
        Dim kept As New List(Of SecNode)()
        For Each n As SecNode In s.Nodes
            If n.Src = SRC_CALC AndAlso
               (n.Kind = KD_DESIGN OrElse n.Kind = KD_SLOPE OrElse n.Kind = KD_BERME) Then kept.Add(n)
        Next
        If kept.Count = 0 Then Return          ' 无断面（未放坡/挖填关闭）：保持原状
        s.Nodes = kept
        For i As Integer = 0 To s.Nodes.Count - 1 : s.Nodes(i).Num = i : Next
        s.DayIdx = -1 : s.ToeR = Double.NaN : s.ToeZ = Double.NaN : s.RawToeR = Double.NaN
        s.Tail = TailState.Clip
        s.RayEndX = ex : s.RayEndY = ey : s.RayEndX2 = ex2 : s.RayEndY2 = ey2
    End Sub

    ''' <summary>取射线对应断面（未算则按该射线的放坡参数计算并登记）；同一射线只算一次，算过即置"已计算=Y"。</summary>
    Private Function GetSection(r As SlopeRay) As SlopeSection
        Dim s As SlopeSection = Nothing
        If _secByRay.TryGetValue(r, s) AndAlso s IsNot Nothing Then Return s
        s = BuildSection(r)
        s.RayRef = r
        _secByRay(r) = s
        r.Computed = True
        Return s
    End Function

    ''' <summary>射线有效截断长度 = min(布设 cap，数模边界最远交点 − TIN_CAP_MARGIN)，惰性计算一次并回写 r.Cap。
    ''' 全部射线（法向/凸角扇形/凹角角度射线）统一取 min(布设 cap, 边界截断)；由"无限延伸"改为"到数模边界前 2m 截断"。
    ''' 数模未加载或射线不穿过边界（起点在界外且方向背离数模）时保持原 cap，走原有"跑出数模"兜底。
    ''' 截断后复用既有 cap 收尾链路：Tail=Cap、「截断点」节点、射线终点=起点，下游特征线/工程量/绘图无需感知。</summary>
    Private Function CapOf(r As SlopeRay) As Double
        If Not r.CapBndDone Then
            r.CapBndDone = True
            If _model IsNot Nothing AndAlso _model.Triangles.Count > 0 Then
                Dim bnd As Double = _model.RayBoundaryCap(r.Sx, r.Sy, r.DirX, r.DirY, TIN_CAP_MARGIN)
                If bnd < r.Cap Then r.Cap = bnd
            End If
        End If
        Return r.Cap
    End Function

    ''' <summary>
    ''' 按断面几何回写射线 dt 的终点与长度：优先与角度射线的交点（RayEndX/Y），否则坡口点 xy 投影（RawToeR）；
    ''' 两者皆无（无地形覆盖 / 被截断 / 零点）时终点=起点、长度 0。截断后必须调用本方法保持射线与断面一致。
    ''' </summary>
    Private Sub SyncRays()
        For Each r As SlopeRay In _raysDt
            If r.StationKind = SK_ZERO Then
                r.Len_2d = 0.0 : r.Len_3d = 0.0 : r.Ex = r.Sx : r.Ey = r.Sy : r.Ez = r.Sz
                Continue For
            End If
            Dim s As SlopeSection = Nothing
            If Not _secByRay.TryGetValue(r, s) OrElse s Is Nothing Then Continue For
            If Not Double.IsNaN(s.RayEndX) Then
                r.Ex = s.RayEndX : r.Ey = s.RayEndY
            ElseIf Not Double.IsNaN(s.RawToeR) AndAlso s.RawToeR >= -Eps Then
                r.Ex = s.X + s.DirX * Math.Max(0.0, s.RawToeR)
                r.Ey = s.Y + s.DirY * Math.Max(0.0, s.RawToeR)
            Else
                r.Ex = s.X : r.Ey = s.Y
                ' 棱线射线（AJ/TJ）终点塌回起点会漏画（规格：凸点/凹点截断射线必须绘制）：
                ' 临界射线缺失（RayEndX 未写）+ 断面被 cap 截断（RawToeR=NaN）时用节点链最大偏距
                ' （截断点/最远节点）兜底为终点。
                If (r.Kind = RK_CHINE_TRIM OrElse r.Kind = RK_CONVEX_TRIM) AndAlso s.Nodes.Count > 0 Then
                    Dim mx As Double = NodesMaxOffset(s)
                    If Not Double.IsNaN(mx) AndAlso mx > Eps Then
                        r.Ex = s.X + s.DirX * mx : r.Ey = s.Y + s.DirY * mx
                    End If
                End If
            End If
            ' 终点 Ez / 第二终点 Ez2：由 xy 在数模查询；查不到（界外/无数模）为 NaN，Len_3d 退化为按 dz=0 计
            Dim groundAt = Function(x As Double, y As Double) As Double
                                 If _model Is Nothing Then Return Double.NaN
                                 Dim g As Double? = _model.ElevateAtD(x, y, False)
                                 Return If(g.HasValue, g.Value, Double.NaN)
                             End Function
            r.Ez = groundAt(r.Ex, r.Ey)
            If Not Double.IsNaN(s.RayEndX2) Then
                r.Ex2 = s.RayEndX2 : r.Ey2 = s.RayEndY2 : r.Ez2 = groundAt(r.Ex2, r.Ey2)
            End If
            Dim dx2 As Double = (r.Ex - r.Sx) ^ 2 + (r.Ey - r.Sy) ^ 2
            r.Len_2d = Math.Sqrt(dx2)
            Dim dz As Double = If(Double.IsNaN(r.Ez), 0.0, r.Ez - r.Sz)
            r.Len_3d = Math.Sqrt(dx2 + dz * dz)
        Next
    End Sub

    ''' <summary>由射线构造断面节点链（dt_nodes）：放坡起点即设计纵线点（无偏移），沿射线方向逐级放坡并与地面求交（射线法）。
    ''' 节点向后装填：只有算出下一个节点，才装入上一节点的坐标与性质——
    ''' 一级马道点算出→装一级边坡点；二级边坡点算出→装一级马道点；坡口点算出→装上一级马道点。
    ''' 末级边坡点之后先走该级马道（含末级），马道走完再按同坡度延伸交地时，该边坡点舍弃（延伸段与末级坡面共线），
    ''' 其后的延伸中间点也不装；马道中途交地则该点即坡口点，马道点不入链（宽度不足照收）。
    ''' 挖方/填方参数各自独立（dt_slope_W / dt_slope_T，逐级「坡度 1:m + 马道宽」），级高挖/填可调（默认挖 8m、填 10m），
    ''' 朝同一射向外升/外降；末级马道之后不再设马道，按末级坡度连续外放至交地。</summary>
    ''' <summary>交点判读用的探测步长：沿射线内外各取一点，比较坡面与地面的相对位置。</summary>
    Private Const TOE_PROBE As Double = 0.05

    ''' <summary>记录一个交地点（ToePts 按偏距升序）。dzdo 为该段坡面沿射线的有向坡率 dz/do。
    ''' 令 F=设计面Z-地面Z，坡面暴露侧为 F·SlopeSign>0（挖方暴露在地上、填方暴露在地下）；
    ''' 沿射线外行时 F·SlopeSign 由负变正即为坡面穿出地面（坡口点），否则为入地点（被地面埋住，只备查）。</summary>
    Private Sub RecordToeHit(s As SlopeSection, r As SlopeRay, n As SecNode, dzdo As Double)
        If r Is Nothing OrElse n Is Nothing Then Return
        Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
        Dim leave As Boolean = True
        Dim gA As Double? = _model.ElevateAtD(s.X + s.DirX * (o - TOE_PROBE), s.Y + s.DirY * (o - TOE_PROBE))
        Dim gB As Double? = _model.ElevateAtD(s.X + s.DirX * (o + TOE_PROBE), s.Y + s.DirY * (o + TOE_PROBE))
        If gA.HasValue AndAlso gB.HasValue Then
            leave = (n.Z - dzdo * TOE_PROBE - gA.Value) * s.SlopeSign < 0.0 AndAlso
                    (n.Z + dzdo * TOE_PROBE - gB.Value) * s.SlopeSign > 0.0
        End If
        r.ToePts.Add(New ToeHit() With {.O = o, .X = n.X, .Y = n.Y, .Z = n.Z, .LeaveGround = leave})
    End Sub

    ''' <summary>边坡段的有向坡率 dz/do；水平投影≈0 的垂直段取极大值，判读必为出地。</summary>
    Private Shared Function LevelDzDo(s As SlopeSection, mh As Double, hj As Double) As Double
        If Math.Abs(mh) < Eps Then Return 1.0E6 * s.SlopeSign
        Return s.SlopeSign * hj / mh
    End Function

    Private Function BuildSection(r As SlopeRay) As SlopeSection
        Dim s As New SlopeSection()
        s.X = r.Sx : s.Y = r.Sy : s.DesignZ = r.Sz : s.DirX = r.DirX : s.DirY = r.DirY
        s.Station = r.Station : s.Scale = r.Scale
        s.Kind = If(r.IsMiterVirtual, SectionKindE.MiterVirtual,
                    If(r.IsMiter, SectionKindE.Miter,
                    If(r.IsChine, SectionKindE.ChineRay, If(r.IsFan, SectionKindE.Fan, SectionKindE.Normal))))
        s.RayRef = r
        ' 棱线（AJ/TJ）的挖填性质随所属边坡段：IsCut 默认按起点地面高程判，而棱线起点正是折点，
        ' 折点处地面与两侧常不一致（本例折点地面 1461、设计 1470 → 误判填方），断面与轮廓就会用错参数表
        If IsRidgeRay(r) AndAlso r.HintGrp IsNot Nothing Then s.ForceCutFill = If(r.HintGrp.IsFill, -1, 1)
        ' 棱线射线（TJ 凸点 / AJ 凹点）不做交地判定：它的断面是设计坡面沿棱线切出来的，
        ' 自身算出的坡口按规格忽略，长度由两侧临界射线的坡口（TrimAngleRaySection 的 dEnd）决定。
        ' 若让它自己判交地，棱线方向地面一高一低就只算出两三个节点，棱线一带的网格全错。
        Dim checkToe As Boolean = Not IsRidgeRay(r)
        Dim g As Decimal? = _model.ElevateAt(CDec(s.X), CDec(s.Y))
        s.GroundZ = If(g.HasValue, CDbl(g.Value), Double.NaN)
        ' 是否参与由参数窗口的两个开关决定；无地形覆盖/挖填为零者保留断面但不放坡。
        If s.IsCut Then
            If Not _par.DoCut Then Return s
        ElseIf s.IsFill Then
            If Not _par.DoFill Then Return s
        Else
            Return s
        End If
        ' SlopeSign 已改为只读属性（由 IsCut 推导），无需赋值
        r.ToePts.Clear()          ' 交地点列表按本条射线重算

        Dim scale As Double = r.Scale, cap As Double = CapOf(r)
        Dim nLv As Integer = _par.CountOf(s.IsCut)                 ' 设定级数（参数表行数）
        Dim tailMode As Integer = _par.TailModeOf(s.IsCut)         ' 末端控制方式 1/2
        Dim chain As New List(Of SecNode)()               ' 已确认节点（dt_nodes 行）
        Dim pend As SecNode = NewNode(s, 0.0, s.DesignZ, KD_DESIGN, 0)   ' 待确认节点：下一个点算出时装入
        Dim done As Boolean = False
        Dim oCur As Double = 0.0, zCur As Double = s.DesignZ
        Dim toeNode As SecNode = Nothing                  ' 交地收尾点（装配后定位 DayIdx）
        Dim lastExt As SecNode = Nothing                  ' 延伸段最后一个算出的点（max 兜底收尾用）

        ' 设定级数内每级之间留马道；走完后不再加马道，按末级坡度连续外放直到交地。
        For j As Integer = 1 To nLv + SlopeParams.ExtLevels
            ' ---- 垂直延伸交地（末端控制方式 2 时，j=级数+1 处一次判定）----
            ' 坡面在最后一级坡顶偏距 oCur 处竖直升高：单点查数模得地形高程 g，
            ' g 高于坡顶（按坡面方向）即竖直穿越地面，交点直接取 (oCur, g)；
            ' g 低于坡顶则竖直面整体在地上、不可能交地；oCur 处无地形覆盖则标记 OutOfTin。
            ' 一次查询即得全部结果，无需逐虚拟级爬升试探。
            If j = nLv + 1 AndAlso tailMode = 2 Then
                Dim gv As Double? = Nothing
                If checkToe Then gv = _model.ElevateAtD(s.X + s.DirX * oCur, s.Y + s.DirY * oCur)
                If checkToe AndAlso Not gv.HasValue Then
                    s.OutOfTin = True
                ElseIf checkToe AndAlso s.SlopeSign * (gv.Value - zCur) > Eps Then
                    ' 竖直穿越地面：交点 (oCur, g) 记坡口点收口；末级边坡点（待确认）按规则舍弃
                    Dim toePt As SecNode = NewNode(s, oCur, gv.Value, KD_TOE, 0)
                    If pend IsNot Nothing AndAlso
                       Not (pend.Kind = KD_SLOPE AndAlso pend.Level = nLv) Then chain.Add(pend)
                    chain.Add(toePt)
                    toeNode = toePt
                    RecordToeHit(s, r, toePt, 1.0E6 * s.SlopeSign)
                    s.ToeR = oCur : s.ToeZ = gv.Value : s.RawToeR = oCur : s.Tail = TailState.Day
                    done = True
                End If
                If Not done Then
                    ' 未交地/无地形：装入一个延伸收尾点，走既有 max 兜底收尾（不参与特征线）
                    lastExt = NewNode(s, oCur, zCur, KD_SLOPE, 0, "", SRC_EXT)
                End If
                Exit For
            End If
            ' ---- 边坡段 j（坡度/坡高取参数表第 j 级；j>级数 为延伸段，取末级坡度与末级坡高）----
            Dim hj As Double = _par.HAt(s.IsCut, j)          ' 第 j 级坡高；超级数时按末级坡高延伸
            Dim extM As Double = _par.MAt(s.IsCut, j)           ' 第 j 级坡率；超级数时按末级坡率延伸
            Dim mh As Double = extM * hj
            If mh < -Eps Then Exit For                     ' 防御：负坡度参数（窗口已校验，不会出现）
            ' mh≈0 为合法垂直段（1:0 挡墙级）：水平投影 0，由 ComputeLevel 的垂直分支单点查数模判交地
            Dim closed As Boolean = False, toeHit As Boolean = False
            Dim n As SecNode = ComputeLevel(s, oCur, zCur, oCur + mh * scale, zCur + s.SlopeSign * hj, cap,
                                            KD_SLOPE, If(j <= nLv, j, 0), checkToe, closed, toeHit)
            ' 延伸段（j>级数）的中间点记来源=延伸；真交地点（坡口点）不改
            If j > nLv AndAlso n IsNot Nothing AndAlso n.Kind <> KD_TOE Then n.Src = SRC_EXT
            If closed Then
                ' 交地后继续搜索（仅设定级数内）：交地点作本级坡口候选，该级马道尖灭（宽度按 0 照收），
                ' 坡面按理论偏距继续向外求下一级；断面不在此收口。
                If ContinueAfterToe AndAlso toeHit AndAlso j <= nLv Then
                    If pend IsNot Nothing Then chain.Add(pend)
                    If n IsNot Nothing Then chain.Add(n) : toeNode = n
                    RecordToeHit(s, r, n, LevelDzDo(s, mh, hj))
                    pend = Nothing
                    oCur += mh * scale : zCur += s.SlopeSign * hj
                    Continue For
                End If
                ' 交地/截断收尾：装入待确认节点与收尾点，断面结束。
                ' 延伸段(j>级数)收尾时，待确认节点是末级边坡点——该点之后仍要按同坡度延伸到地面，
                ' 它只是坡面上的中间点，按规则舍弃（否则坡顶线{nLv} 会在此类断面多出孤立点）。
                Dim dropPend As Boolean = (j > nLv AndAlso pend IsNot Nothing AndAlso
                                           pend.Kind = KD_SLOPE AndAlso pend.Level = nLv)
                If pend IsNot Nothing AndAlso Not dropPend Then chain.Add(pend)
                If n IsNot Nothing Then
                    chain.Add(n)
                    If toeHit Then
                        toeNode = n
                        RecordToeHit(s, r, n, LevelDzDo(s, mh, hj))
                    End If
                End If
                done = True : Exit For
            End If
            ' 段末点算出：j≤级数 装入上一节点、本点转为待确认；
            ' j>级数 为延伸段——末级边坡点舍弃、延伸中间点不装（pend 置空后不再装入）。
            If j <= nLv Then
                chain.Add(pend) : pend = n
            Else
                If pend IsNot Nothing AndAlso pend.Kind = KD_SLOPE AndAlso pend.Level = nLv Then pend = Nothing
                lastExt = n
            End If
            oCur += mh * scale : zCur += s.SlopeSign * hj
            ' ---- 马道段（含末级马道：末级坡面走完后同样走该级马道，交地即在此收口；马道之后才延伸）----
            If j <= nLv Then
                Dim bw As Double = _par.BermAt(s.IsCut, j)
                If bw > Eps Then
                    Dim nb As SecNode = ComputeLevel(s, oCur, zCur, oCur + bw * scale, zCur, cap,
                                                     KD_BERME, j, checkToe, closed, toeHit)
                    If closed Then
                        ' 马道尖灭：马道段被地面切掉时不收口，交点作坡口候选，继续下一级
                        If ContinueAfterToe AndAlso toeHit Then
                            If pend IsNot Nothing Then chain.Add(pend)
                            If nb IsNot Nothing Then chain.Add(nb) : toeNode = nb
                            RecordToeHit(s, r, nb, 0.0)
                            pend = Nothing
                            oCur += bw * scale
                            Continue For
                        End If
                        If pend IsNot Nothing Then chain.Add(pend)
                        If nb IsNot Nothing Then
                            chain.Add(nb)
                            If toeHit Then
                                toeNode = nb
                                RecordToeHit(s, r, nb, 0.0)
                            End If
                        End If
                        done = True : Exit For
                    End If
                    chain.Add(pend) : pend = nb
                    oCur += bw * scale
                End If
            End If
        Next
        If Not done Then
            If toeNode IsNot Nothing Then
                ' 交地后继续搜索走完设定级数：以最后一次交地点收口（Tail/ToeR/ToeZ 已随该次交地记好）
                s.Tail = TailState.Day
            Else
                ' 走完最大虚拟级数仍未交地（防死循环兜底）：装入最后一个延伸点收尾，不参与特征线
                If lastExt IsNot Nothing Then chain.Add(lastExt)
                s.Tail = TailState.Max
            End If
        End If
        ' 编号列（断面内从 0 递增）并装入断面
        For i As Integer = 0 To chain.Count - 1 : chain(i).Num = i : Next
        s.Nodes = chain
        s.DayIdx = If(toeNode IsNot Nothing, toeNode.Num, -1)
        Return s
    End Function

    ''' <summary>新建节点表行：偏距 o 沿断面方向投影到世界坐标，性质 kind、等级 level。</summary>
    Private Function NewNode(s As SlopeSection, o As Double, z As Double, kind As String, level As Integer,
                             Optional rel As String = "", Optional src As String = SRC_CALC) As SecNode
        Dim n As New SecNode(s.X + s.DirX * o, s.Y + s.DirY * o, z)
        n.Kind = kind : n.Level = level : n.Rel = rel : n.Src = src
        Return n
    End Function

    ''' <summary>在两相邻节点之间按偏距线性插值出一个节点（两节点在同一坡面/马道上，Z 亦线性），
    ''' 供截断处补"截断点"用：只删节点不补点会让断面链首/链尾落在马道点或边坡点上，丢掉截断点到该点的那段坡面。</summary>
    Private Shared Function InterpSecNode(s As SlopeSection, a As SecNode, b As SecNode,
                                          off As Double, kind As String, Optional rel As String = "",
                                          Optional src As String = SRC_CALC) As SecNode
        Dim oa As Double = (a.X - s.X) * s.DirX + (a.Y - s.Y) * s.DirY
        Dim ob As Double = (b.X - s.X) * s.DirX + (b.Y - s.Y) * s.DirY
        Dim t As Double = If(Math.Abs(ob - oa) < Eps, 0.0, (off - oa) / (ob - oa))
        Dim n As New SecNode(s.X + s.DirX * off, s.Y + s.DirY * off, a.Z + (b.Z - a.Z) * t)
        n.Kind = kind : n.Rel = rel : n.Src = src : n.SegNo = a.SegNo : n.Station = a.Station : n.RayNo = a.RayNo : n.RayRef = a.RayRef
        Return n
    End Function

    ''' <summary>计算一个坡段/马道段：返回段末（或交地/截断收尾）点，closed=断面在此结束，toeHit=因交地收尾。
    ''' 中途交地 → 性质"坡口点"；恰在段末交地 → 段性质（边坡点/马道点，坡面在此触地即收口）；
    ''' cap 截断 → "截断点"；完整走完 → 段性质。交地时同步记 ToeR/ToeZ/RawToeR/Tail=Day；截断记 Tail=Cap。
    ''' 返回 Nothing 且 closed=True：cap 已落在段起点（零长段），无收尾点。</summary>
    Private Function ComputeLevel(s As SlopeSection, offStart As Double, zStart As Double, offEnd As Double, zEnd As Double,
                                  cap As Double, kindSeg As String, levelSeg As Integer, checkToe As Boolean,
                                  ByRef closed As Boolean, ByRef toeHit As Boolean) As SecNode
        closed = False : toeHit = False
        ' ---- 垂直段（1:0 挡墙级）：offEnd=offStart，水平投影 0，无法沿水平方向行进求交——
        ' 直接在 offStart 坐标处单点查数模，判地形高程 g 是否落在 [zStart,zEnd] 竖直区间（判定口径与 MarchLevel 一致）。
        If Math.Abs(offEnd - offStart) <= VERT_EPS Then
            If offStart > cap + Eps Then
                s.Tail = TailState.Cap : closed = True
                Return Nothing
            End If
            Dim gv As Double? = Nothing
            If checkToe Then gv = _model.ElevateAtD(s.X + s.DirX * offStart, s.Y + s.DirY * offStart)
            If checkToe AndAlso Not gv.HasValue Then
                s.OutOfTin = True       ' offStart 处无地形覆盖：交地判定失效，仅标记提示，整段照常收
                Return NewNode(s, offStart, zEnd, kindSeg, levelSeg)
            End If
            If Not checkToe Then Return NewNode(s, offStart, zEnd, kindSeg, levelSeg)
            Dim sgV As Integer = s.SlopeSign
            Dim signStart As Double = sgV * (zStart - gv.Value)
            Dim signEnd As Double = sgV * (zEnd - gv.Value)
            If signStart < -Eps AndAlso signEnd >= -Eps Then
                ' 竖直穿越地面：交点就是 (offStart, g)，记坡口点收口
                Dim toeNode As SecNode = NewNode(s, offStart, gv.Value, KD_TOE, 0)
                s.ToeR = offStart : s.ToeZ = gv.Value : s.RawToeR = offStart : s.Tail = TailState.Day
                closed = True : toeHit = True
                Return toeNode
            End If
            ' 不交地：整段在地下（未穿出）或起点已在地上（上一级应已交地，防御）——按整段走完收
            Return NewNode(s, offStart, zEnd, kindSeg, levelSeg)
        End If
        Dim offLimit As Double = Math.Min(offEnd, cap)
        If offLimit <= offStart + Eps Then closed = True : Return Nothing
        Dim zLimit As Double = zStart + (zEnd - zStart) * (offLimit - offStart) / (offEnd - offStart)
        Dim offHit As Double? = Nothing
        If checkToe Then offHit = MarchLevel(s, offStart, zStart, offLimit, zLimit)
        If offHit.HasValue Then
            Dim z As Double = zStart + (zEnd - zStart) * (offHit.Value - offStart) / (offEnd - offStart)
            Dim atEnd As Boolean = offHit.Value >= offEnd - Eps AndAlso offEnd <= cap + Eps
            Dim n As SecNode = NewNode(s, offHit.Value, z, If(atEnd, kindSeg, KD_TOE), If(atEnd, levelSeg, 0))
            s.ToeR = offHit.Value : s.ToeZ = z : s.RawToeR = offHit.Value : s.Tail = TailState.Day
            closed = True : toeHit = True
            Return n
        End If
        Dim nEnd As SecNode = NewNode(s, offLimit, zLimit, If(offLimit < offEnd - Eps, KD_TOE, kindSeg),
                                      If(offLimit < offEnd - Eps, 0, levelSeg),
                                      If(offLimit < offEnd - Eps, REL_NONE, ""), If(offLimit < offEnd - Eps, SRC_CUT, SRC_CALC))
        If offLimit < offEnd - Eps Then
            s.Tail = TailState.Cap
            closed = True
        End If
        Return nEnd
    End Function

    ''' <summary>沿断面方向在 [offStart,offEnd] 上按段长自适应采样（最大间距 MARCH_SPACING，点数钳下限
    ''' MARCH_N_MIN），找坡面首次穿出地面的偏距并二分精化。
    ''' 命中判据方向无关：sgn*(z坡-z地)>=0 —— 挖方(sgn=+1)坡面抬升穿出地面，填方(sgn=-1)坡面下降穿出地面。
    ''' 射线跑出 TIN 覆盖时不做高程延拓，仅标记 OutOfTin，由命令栏提示用户。</summary>
    Private Function MarchLevel(s As SlopeSection, offStart As Double, zStart As Double, offEnd As Double, zEnd As Double) As Double?
        Dim span As Double = offEnd - offStart
        Dim segs As Integer = CInt(Math.Ceiling(span / MARCH_SPACING))
        If segs < MARCH_N_MIN - 1 Then segs = MARCH_N_MIN - 1   ' 短段至少 4 点，保证能判符号变化
        Dim stepO As Double = span / segs
        Dim sg As Integer = s.SlopeSign
        Dim miss As Integer = 0
        Dim sx As Double = s.X, sy As Double = s.Y, dx As Double = s.DirX, dy As Double = s.DirY
        For i As Integer = 1 To segs
            Dim off As Double = offStart + stepO * i
            Dim z As Double = zStart + (zEnd - zStart) * i / segs
            Dim g As Double? = _model.ElevateAtD(sx + dx * off, sy + dy * off)
            If Not g.HasValue Then
                s.OutOfTin = True       ' 射线超出地形覆盖，交地判定失效，仅提示用户，不自行延拓
                ' 连续多个采样点都查不到高程（射线已明显跑出数模）则提前收兵：
                ' 去掉点数上限后长兜底段全量扫完会有上千次无效查询，是启动变慢的来源之一。
                miss += 1
                If miss >= 8 Then Return Nothing
                Continue For
            End If
            miss = 0
            If sg * (z - g.Value) >= -Eps Then
                Dim lo As Double = off - stepO, hi As Double = off
                For k As Integer = 1 To BISECT_N
                    Dim mid As Double = (lo + hi) / 2.0
                    Dim zMid As Double = zStart + (zEnd - zStart) * (mid - offStart) / (offEnd - offStart)
                    Dim gm As Double? = _model.ElevateAtD(sx + dx * mid, sy + dy * mid)
                    If gm.HasValue AndAlso sg * (zMid - gm.Value) >= 0.0 Then hi = mid Else lo = mid
                Next
                Return New Double?((lo + hi) / 2.0)
            End If
        Next
        Return Nothing
    End Function

    ' ===== 特征线（标签法：按偏距+高程，不按序号） =====

    ''' <summary>
    ''' 按 dt_nodes 节点性质查表连线（性质/等级在装节点时已写入 SecNode）；同名特征节点按链序连折线。
    ''' 映射：设计点→设计线；边坡点(等级k)→坡顶线{k}；马道点(等级k)→马道线{k+1}；坡口点经 DayIdx 归入坡口线；
    ''' 延伸点/截断点不连线。末级边坡点在延伸工况已按"向后装填"规则舍弃，无需再做"虚假折点"过滤。
    ''' 断线规则：设计线全段连续；其余线在「边坡段切换」或「断面链序不连续（中间断面缺该级节点）」处断开，
    ''' 防止马道线/坡顶线跨越提前闭口断面而穿越坡口线。
    ''' </summary>
    Private Function ExtractFeatures(secs As List(Of SlopeSection), allowGap As Boolean,
                                     Optional ByRef lineFill As Dictionary(Of String, Boolean) = Nothing) As Dictionary(Of String, List(Of Point2d))
        Dim lines As New Dictionary(Of String, List(Of Point2d))()
        If lineFill Is Nothing Then lineFill = New Dictionary(Of String, Boolean)()
        Dim lastOrder As New Dictionary(Of String, Integer)()   ' baseKey -> 上次该标签所在断面 Order
        Dim curKey As New Dictionary(Of String, String)()       ' baseKey -> 当前正在累积的线 key
        ' 凹角角度射线断面的链序集合：角度射线按"级高不变、水平量 ×1/cos(δ/2)"的放坡参数，
        ' 在角平分线上算出各级坡顶/马道斜接点。凹点两侧被裁掉坡口点/缺该级节点的断面会使链序不连续，
        ' 坡顶线/马道线必须在此处跨过这些空断面续接，才能把斜接点接进折线、形成凹角外凸的 V 形。
        Dim chineOrders As New HashSet(Of Integer)()
        For Each s0 As SlopeSection In secs
            If s0.Kind = SectionKindE.ChineRay Then chineOrders.Add(s0.Order)
        Next
        For Each s As SlopeSection In secs
            ' 坡口点属于该段的坡口线（每段一条，分段编号记 1）；本段坡口线由射线终点连成，不由节点表连线
            If s.DayIdx >= 0 AndAlso s.DayIdx < s.Nodes.Count Then s.Nodes(s.DayIdx).SegNo = 1
            ' 节点性质→特征线：设计点→设计线；边坡点(等级k≥1)→坡顶线{k}；马道点(等级k)→马道线{k+1}；
            ' 坡口点/延伸段中间点(边坡点 Level=0)不映射特征线——坡口线按射线 dt 的终点直接连。
            For ni As Integer = 0 To s.Nodes.Count - 1
                Dim p As SecNode = s.Nodes(ni)
                Dim nm As String = Nothing
                Select Case p.Kind
                    Case KD_DESIGN : nm = TAG_DESIGN
                    Case KD_SLOPE : If p.Src = SRC_CALC Then nm = TAG_TOP & p.Level.ToString()
                    Case KD_BERME : nm = TAG_BERME & (p.Level + 1).ToString()
                End Select
                If nm IsNot Nothing Then AddFeatPoint(lines, lastOrder, curKey, nm, s, p, allowGap, chineOrders, lineFill)
            Next
        Next
        Return lines
    End Function

    ''' <summary>
    ''' 把一个节点按标签归入对应特征线（设计线全段连续；其余按段号分键、链序断线）。
    ''' 例外：坡口线可跳空续接（凹角 D1→角度射线→D2 过渡）；
    ''' 坡顶线/马道线仅在凹角角度射线断面处放开链序检查（跨度 ≤ CHINE_BRIDGE_SPAN），
    ''' 使角度射线上按拉长参数算出的各级斜接点接进折线，形成凹角外凸 V 形；其他缺节点断面仍断线。
    ''' </summary>
    Private Shared Sub AddFeatPoint(lines As Dictionary(Of String, List(Of Point2d)),
                                    lastOrder As Dictionary(Of String, Integer),
                                    curKey As Dictionary(Of String, String),
                                    nm As String, s As SlopeSection, p As SecNode,
                                    Optional allowGap As Boolean = False,
                                    Optional chineOrders As HashSet(Of Integer) = Nothing,
                                    Optional lineFill As Dictionary(Of String, Boolean) = Nothing)
        Dim baseKey As String = If(nm = TAG_DESIGN, nm, nm & "#" & s.GroupId.ToString())
        Dim prevOrder As Integer = -1
        Dim key As String = Nothing
        Dim cont As Boolean = False
        If nm = TAG_DESIGN Then
            cont = lastOrder.ContainsKey(baseKey)
            If cont Then key = curKey(baseKey)
        ElseIf lastOrder.TryGetValue(baseKey, prevOrder) Then
            ' 坡口线在 chine 模式跳过空坡口点断面续接（凹角处 D1→角度射线→D2 过渡）。
            ' 马道线/各级坡顶线原则上必须严格按链序连接——遇缺该级节点的断面即断线、重新起线，
            ' 绝不能从上一段边坡的马道线/边坡线末端直接跨越缺节点断面连到下一段。
            Dim useGap As Boolean = allowGap AndAlso (nm = TAG_DAYLIGHT)
            ' 凹角例外：角度射线断面上按拉长参数算出的各级斜接点是坡顶线/马道线的一部分。
            ' 凹点两侧被截断的断面缺该级节点，链序在同一凹角内被打断；此处放开——
            ' 仅当本次节点在角度射线断面上，或上次节点在角度射线断面上（即正从斜接点接出去），
            ' 且跨度不超过 CHINE_BRIDGE_SPAN（防长距离误连；跨段由 baseKey 的段号天然隔离）。
            If Not useGap AndAlso allowGap AndAlso chineOrders IsNot Nothing AndAlso
               s.Order - prevOrder <= CHINE_BRIDGE_SPAN Then
                useGap = chineOrders.Contains(s.Order) OrElse chineOrders.Contains(prevOrder)
            End If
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
            ' 该折线起点断面自身的挖/填性质：平面出图据此着色（与立面/横断面同一判据 s.IsFill），
            ' 同一条折线整条同色——马道线/坡顶线属哪一侧边坡就按那一侧的颜色。
            If lineFill IsNot Nothing Then lineFill(key) = s.IsFill
        End If
        ' dt_nodes 的"同段同级边坡的特征线分段编号"：同一(性质, 段号) 内的第几条折线（1 起算）
        Dim segNo As Integer = 0
        Dim atI As Integer = key.LastIndexOf("@"c)
        If atI >= 0 Then Integer.TryParse(key.Substring(atI + 1), segNo)
        p.SegNo = segNo + 1
        lines(key).Add(New Point2d(p.X, p.Y))
        lastOrder(baseKey) = s.Order
    End Sub

    ' ===== 绘图 =====

    ''' <summary>
    ''' 平面出图（第 6 步）：射线层绘制所有长度>0 的射线（零长射线跳过），按射线性质分色并在包围盒右上角绘制图例；
    ''' 坡口线按 dt_slope_group 分段、逐段依次连接本段射线 dt 的终点；
    ''' 坡顶线/马道线从 dt_nodes 按性质+等级+分段编号逐条起线（每段边坡、每一级都重新起线，不从上一段末端续线）。
    ''' 统一配色：设计纵线黄（ACI 2）、挖方洋红（随层）、填方青（ACI 4）；射线例外——按射线性质分色（RayKindAci）。
    ''' </summary>
    Private Function DrawPlan(tr As Transaction, db As Database, btr As BlockTableRecord, secs As List(Of SlopeSection)) As String
        For Each nm As String In {LAYER_TOE, LAYER_TOP, LAYER_BERME, LAYER_RAY}
            TextHelper.EnsureLayer(db, tr, nm, CUT_ACI, LineWeight.LineWeight005)
        Next
        TextHelper.EnsureLayer(db, tr, LAYER_DESIGN, DESIGN_ACI, LineWeight.LineWeight005)
        ' 出图统计（命令栏回报，便于核对坡口线/坡顶线/马道线条数是否与预期一致）
        Dim nToe As Integer = 0, nTop As Integer = 0, nBerme As Integer = 0, nDesign As Integer = 0
        Dim nRayAngle As Integer = 0
        ' 凹点窗口内被截断的射线数（终点在凹点截断平面上、非坡口点，坡口折线已跳过）
        Dim nNoToe As Integer = Enumerable.Count(_raysDt, Function(r As SlopeRay) r.Kind = RK_NO_TOE)

        ' 7. 坡口线：按 dt_slope_group 逐段，依次连接本段射线 dt 的终点坐标。
        '    跳过「法向射线（无坡口点）」（规格·绘图模块）；临界补插射线 S1/S2 与锥角临界射线不入射线表，天然不参与。
        '    凹角/凸角处由截断射线的两个终点衔接（AD1/AD2、TD1/TD2 均在截断平面内）：先第一终点、后第二终点。
        '    零点射线长度为 0、终点=设计线点，保留可让坡口线在填挖交界处落到设计纵线上。
        '    「法向射线（马道补插/边坡补插）」终点就是特征点，保留可让坡口折线严格接到特征线端点。
        '    零点桩号是前后两段的公共端点：段首/段尾若为填挖交界零点，强制把该设计线点接到折线两端。
        Dim zeroTouch As New List(Of Tuple(Of Double, Point2d))()
        For Each r As SlopeRay In _raysDt
            If r.StationKind = SK_ZERO Then zeroTouch.Add(Tuple.Create(r.Station, New Point2d(r.Ex, r.Ey)))
        Next
        For Each g As SlopeGroup In _groups
            Dim pts As New List(Of Point2d)()
            Dim addPt As Action(Of Double, Double) =
                Sub(x As Double, y As Double)
                    ' 无第二终点（NaN）不加；与前一点重合不加
                    If Double.IsNaN(x) Then Return
                    If pts.Count > 0 AndAlso Math.Abs(pts(pts.Count - 1).X - x) < 1.0E-9 AndAlso
                       Math.Abs(pts(pts.Count - 1).Y - y) < 1.0E-9 Then Return
                    pts.Add(New Point2d(x, y))
                End Sub
            For Each r As SlopeRay In _raysDt
                If r.Station < g.StartStation - Eps OrElse r.Station > g.EndStation + Eps Then Continue For
                If r.Kind = RK_NO_TOE Then Continue For
                ' 无地形覆盖/未闭口的法向射线长度为 0（终点=起点），不参与坡口折线
                If r.StationKind <> SK_ZERO AndAlso r.Len_2d <= Eps Then Continue For
                ' 双终点射线（第二终点非空，即凹点/凸点截断射线）：先第一终点、后第二终点
                addPt(r.Ex, r.Ey)
                addPt(r.Ex2, r.Ey2)
            Next
            ' 段首/段尾零点的设计线点强制接入（已有则去重），使相邻段坡口线在零点严格接触
            Dim zs As Point2d? = ZeroTouchAt(zeroTouch, g.StartStation)
            If zs.HasValue AndAlso (pts.Count = 0 OrElse Not SamePt(pts(0), zs.Value)) Then pts.Insert(0, zs.Value)
            Dim ze As Point2d? = ZeroTouchAt(zeroTouch, g.EndStation)
            If ze.HasValue AndAlso (pts.Count = 0 OrElse Not SamePt(pts(pts.Count - 1), ze.Value)) Then pts.Add(ze.Value)
            If pts.Count < 2 Then Continue For
            ' 全部放入坡口线图层，填方段用实体色（青）区分挖/填，图层本身仍是"坡口线"
            Dim aci As Short = If(g.IsFill, FILL_ACI, CUT_ACI)
            DrawPolyline2d(btr, tr, db, LAYER_TOE, pts, aci)
            nToe += 1
        Next

        ' 8. 坡顶线/马道线：从 dt_nodes 提取，按(性质, 段号)分组，每条折线独立成段。
        '    设计线不重画：放坡起点=设计纵线本身，断面设计点与用户原多段线平面位置 1:1 重合，
        '    重画（还是 RDP 0.2m 抽稀近似）会严丝合缝盖在原线上，让人误以为原线消失。
        Dim lineFill As New Dictionary(Of String, Boolean)()      ' 折线 key -> 起点断面是否填方
        Dim singlePts As New List(Of String)()                    ' 只有 1 个断面、无法成线的马道线（key）
        Dim feats As Dictionary(Of String, List(Of Point2d)) = ExtractFeatures(secs, True, lineFill)
        For Each kv As KeyValuePair(Of String, List(Of Point2d)) In feats
            ' 只有 1 个断面的特征线无法成线（例如极短边坡段、或某级仅一处到达地面）——不画，计入统计之外
            If kv.Value.Count < 2 Then
                If LayerOf(kv.Key) = LAYER_BERME Then singlePts.Add(kv.Key)
                Continue For
            End If
            Dim nmLayer As String = LayerOf(kv.Key)
            ' 设计线跳过（用户原多段线仍在原处，避免重复遮挡）
            If nmLayer = LAYER_DESIGN Then Continue For
            Dim pts As List(Of Point2d) = GeometryHelper.RdpSimplify(kv.Value, 0.2)
            ' 坡顶线/马道线按"该折线所属边坡的挖填性质"着色：
            ' 挖方洋红、填方青（实体色，与立/横完全一致，判据同为断面自身的 IsFill）。
            Dim aci As Short = CUT_ACI
            Dim isFill As Boolean = False
            If lineFill.TryGetValue(kv.Key, isFill) AndAlso isFill Then aci = FILL_ACI
            DrawPolyline2d(btr, tr, db, nmLayer, pts, aci)
            If nmLayer = LAYER_TOP Then
                nTop += 1
            ElseIf nmLayer = LAYER_BERME Then
                nBerme += 1
            Else
                nDesign += 1
            End If
        Next

        ' 射线层：绘制所有射线（长度>0），线宽统一 0.03，按射线性质分色（色号见 RayKindAci），图例锚在射线包围盒右上角。
        ' 零点射线与无地形覆盖的零长度法向射线（终点=起点）为退化零长线，跳过不画。
        Dim nRayMiter As Integer = 0, nRayBerm As Integer = 0, nRayNoToe As Integer = 0, nRayNormal As Integer = 0
        Dim nRayChineTrim As Integer = 0, nRayConvexTrim As Integer = 0, nRayChineCrit As Integer = 0, nRaySlopeFill As Integer = 0
        Dim rayMaxX As Double = Double.MinValue, rayMaxY As Double = Double.MinValue
        Dim rayIds As Dictionary(Of SlopeRay, Integer) = BuildRayIds()
        For Each r As SlopeRay In _raysDt
            If r.Len_2d <= Eps Then Continue For
            rayMaxX = Math.Max(rayMaxX, Math.Max(r.Sx, r.Ex))
            rayMaxY = Math.Max(rayMaxY, Math.Max(r.Sy, r.Ey))
            DrawPolyline2d(btr, tr, db, LAYER_RAY,
                           New List(Of Point2d) From {New Point2d(r.Sx, r.Sy), New Point2d(r.Ex, r.Ey)},
                           RayKindAci(r.Kind), 0.03)
            ' 射线 id（dt 顺序，1 起）：字高 0.1，标在射线末端外侧，与立面图下方逐射线横剖面图名同号
            If rayIds.ContainsKey(r) Then
                TextHelper.AddText(btr, tr, db, rayIds(r).ToString(CultureInfo.InvariantCulture), RAY_ID_H,
                                   New Point3d(r.Ex + r.DirX * RAY_ID_H * 3.0, r.Ey + r.DirY * RAY_ID_H * 3.0, 0), 0.0,
                                   TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom,
                                   LAYER_RAY, 7, CInt(RayKindAci(r.Kind)))
            End If
            If r.Kind = RK_ANGLE Then
                nRayAngle += 1
            ElseIf r.Kind = RK_CHINE_TRIM Then
                nRayChineTrim += 1
            ElseIf r.Kind = RK_CONVEX_TRIM Then
                nRayConvexTrim += 1
            ElseIf r.Kind = RK_CHINE_CRITICAL Then
                nRayChineCrit += 1
            ElseIf r.Kind = RK_MITER_START OrElse r.Kind = RK_MITER_END OrElse r.Kind = RK_MITER_VIRTUAL Then
                nRayMiter += 1
            ElseIf r.Kind = RK_BERM_FILL Then
                nRayBerm += 1
            ElseIf r.Kind = RK_SLOPE_FILL Then
                nRaySlopeFill += 1
            ElseIf r.Kind = RK_NO_TOE Then
                nRayNoToe += 1
            Else
                nRayNormal += 1
            End If
        Next

        ' 射线图例：只列本次实际出现的射线性质（色段+性质名+说明+条数），锚在射线包围盒右上角
        If nRayAngle + nRayChineTrim + nRayConvexTrim + nRayChineCrit + nRayMiter + nRayBerm + nRaySlopeFill + nRayNoToe + nRayNormal > 0 Then
            DrawRayLegend(tr, db, btr, rayMaxX + 8.0, rayMaxY)
        End If

        Dim nRayAll As Integer = nRayAngle + nRayChineTrim + nRayConvexTrim + nRayChineCrit + nRayMiter + nRayBerm + nRaySlopeFill + nRayNoToe + nRayNormal
        Dim info As String = "平面图：坡口线 " & nToe & " 条、坡顶线 " & nTop & " 条、马道线 " & nBerme &
                             " 条、设计线 " & nDesign & " 条；射线 " & nRayAll &
                             " 条（法向 " & nRayNormal & "、角度射线 " & nRayAngle &
                             If(nRayChineTrim > 0, "、凹点截断射线 " & nRayChineTrim, "") &
                             If(nRayConvexTrim > 0, "、凸点截断射线 " & nRayConvexTrim, "") &
                             If(nRayChineCrit > 0, "、凹点临界补插 " & nRayChineCrit, "") &
                             If(nRayMiter > 0, "、凸点锥坡 " & nRayMiter, "") &
                             If(nRayBerm > 0, "、马道补插 " & nRayBerm, "") &
                             If(nRaySlopeFill > 0, "、边坡补插 " & nRaySlopeFill, "") &
                             If(nRayNoToe > 0, "、无坡口点 " & nRayNoToe, "") & "）。"
        If nNoToe > 0 Then info &= "坡口线已跳过法向射线（无坡口点） " & nNoToe & " 条。"
        ' 单点马道线提示：某(级别, 段)只在 1 个断面出现该级马道点，无法连成线（常见于极短边坡段/坡高不足）
        If singlePts.Count > 0 Then
            info &= vbLf & prefix_name & "未成线的单点马道线 " & singlePts.Count & " 处（名称#段号@序号）：" &
                    String.Join("、", singlePts.ToArray())
        End If
        Return info
    End Function

    ''' <summary>取桩号处的零点设计线点（零点射线记录），无则返回 Nothing。</summary>
    Private Shared Function ZeroTouchAt(zeroTouch As List(Of Tuple(Of Double, Point2d)), station As Double) As Point2d?
        For Each z As Tuple(Of Double, Point2d) In zeroTouch
            If Math.Abs(z.Item1 - station) <= 1.0E-6 Then Return New Point2d?(z.Item2)
        Next
        Return Nothing
    End Function

    ''' <summary>两点是否重合（容差 1e-9）。</summary>
    Private Shared Function SamePt(a As Point2d, b As Point2d) As Boolean
        Return Math.Abs(a.X - b.X) < 1.0E-9 AndAlso Math.Abs(a.Y - b.Y) < 1.0E-9
    End Function

    ''' <summary>按桩号从 dt_slope_group 查所属边坡段（起终点含端点；零点处两段都命中时取先出现者）；
    ''' 查不到（无地形覆盖等）返回 Nothing，调用方按"非填方"处理。射线 dt 不存填挖性质，一律由此判定。</summary>
    Private Function GroupAtStation(station As Double) As SlopeGroup
        For Each g As SlopeGroup In _groups
            If station >= g.StartStation - Eps AndAlso station <= g.EndStation + Eps Then Return g
        Next
        Return Nothing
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

    ''' <summary>立面图：地面线、设计线、坡口高程线、各级坡顶（马道）高程线，交给 SectionPlotter。
    ''' cornerTopY &gt; 0 时，同时把凸/凹角截断射线（TJ/AJ）的横断面横排在立面框下方该顶边线上。
    ''' 返回角部横断面块所用到的最低 y（含图下备注）；未画角部断面时返回 0。</summary>
    Private Function DrawElevation(tr As Transaction, db As Database, btr As BlockTableRecord,
                                   secs As List(Of SlopeSection), ox As Double, oy As Double,
                                   Optional cornerTopY As Double = 0.0) As Double
        Dim curves As New List(Of SectionPlotter.ProfileCurve)()
        ' 地面线/设计线属路线本身，跨段连续不断开；设计线统一黄色
        curves.AddRange(CurvesOf(secs, Function(s) If(Double.IsNaN(s.GroundZ), New Double?(), New Double?(s.GroundZ)), LAYER_GROUND, 8))
        curves.AddRange(CurvesOf(secs, Function(s) New Double?(s.DesignZ), LAYER_DESIGN, DESIGN_ACI))
        ' 坡口高程线/各级马道高程线属边坡实体，挖填切换处按段断开；挖方洋红、填方青色（同图层实体色，
        ' 与平面/横断面一致，不再另建"_填"图层，也不会出现红色）。
        ' 坡口线跳过无坡口点断面（S1~S2 区间被截断者）继续连接，与平面坡口线一致
        curves.AddRange(CurvesOf(secs, Function(s) If(Double.IsNaN(s.ToeZ), New Double?(), New Double?(s.ToeZ)), LAYER_TOE, CUT_ACI, True, True, FILL_ACI))
        ' 各级坡顶（马道）高程线：级数取参数表挖/填较大者；该级无节点者自动不出线
        For j As Integer = 1 To Math.Max(1, _par.MaxCount() - 1)
            Dim jj As Integer = j
            curves.AddRange(CurvesOf(secs, Function(s) LevelZ(s, jj), LAYER_BERME, CUT_ACI, True, False, FILL_ACI))
        Next
        SectionPlotter.DrawProfiles(tr, db, btr, curves, ox, oy, GLOBAL_WIDTH)
        If cornerTopY <= 0.0 Then Return 0.0
        Return DrawCornerCrossSections(tr, db, btr, secs, ox, cornerTopY)
    End Function

    ''' <summary>
    ''' 立面随图：凸点/凹点的截断射线（TJ / AJ）断面各出一张横断面，横排在立面框下方，
    ''' 口径与 hsec 完全一致（同一 BuildSectionCurves）；各图顶边（含图名）对齐在同一条水平线上，
    ''' 断面高度不同则向下延伸，避免与立面图重叠；图名标桩号与“凸角/凹角截断射线”，图下备注临时放坡参数。
    ''' </summary>
    Private Function DrawCornerCrossSections(tr As Transaction, db As Database, btr As BlockTableRecord,
                                             secs As List(Of SlopeSection), x0 As Double, topY As Double) As Double
        Dim x As Double = x0
        Dim n As Integer = 0
        Dim bot As Double = Double.MaxValue
        For Each s As SlopeSection In secs
            If s.RayRef Is Nothing Then Continue For
            Dim isConvex As Boolean = (s.RayRef.Kind = RK_CONVEX_TRIM)
            If Not isConvex AndAlso s.RayRef.Kind <> RK_CHINE_TRIM Then Continue For
            Dim maxX As Double, minY As Double, maxY As Double
            Dim curves As List(Of SectionPlotter.ProfileCurve) = BuildSectionCurves(s, maxX, minY, maxY)
            If curves Is Nothing Then Continue For
            Dim padY As Double = If(maxY - minY > 1.0E-9, (maxY - minY) * 0.10, 1.0)
            Dim oy As Double = topY - (maxY + padY)          ' 顶边对齐 topY
            SectionPlotter.DrawProfiles(tr, db, btr, curves, x, oy, GLOBAL_WIDTH)
            Dim title As String = StationHelper.FormatStation(CDec(s.Station)) &
                                  If(isConvex, " 凸角截断射线", " 凹角截断射线")
            TextHelper.AddText(btr, tr, db, title, 3.0,
                               New Point3d(x + maxX / 2.0, topY + 1.5, 0), 0.0,
                               TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom,
                               LAYER_DESIGN, DESIGN_ACI)
            ' 图下备注：该射线的临时放坡参数（各级视坡率、级高、马道宽）
            bot = Math.Min(bot, oy + minY - padY)
            bot = Math.Min(bot, DrawTempParamsNote(btr, tr, db, s, x, oy + minY - padY - 10.0))
            x += maxX + CORNER_SEC_GAP
            n += 1
        Next
        If n > 0 Then
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage(
                vbLf & prefix_name & "凸/凹角截断射线横断面 " & n & " 张（排于立面图下方）。")
            Return bot
        End If
        Return 0.0
    End Function

    ''' <summary>角部射线临时放坡参数备注：视坡率 = 参数表坡率 × 断面放大系数（1/cosθ），级高不变、马道同比例加宽。
    ''' 返回备注块最低 y（首个文字顶对齐 y，逐行下移行距）。</summary>
    Private Function DrawTempParamsNote(btr As BlockTableRecord, tr As Transaction, db As Database,
                                        s As SlopeSection, x As Double, y As Double) As Double
        Const H As Double = 2.0
        Dim dy As Double = H * 1.6
        Dim isCut As Boolean = s.IsCut
        Dim nLv As Integer = _par.CountOf(isCut)
        Dim lines As New List(Of String)()
        lines.Add("临时放坡参数（" & If(isCut, "挖方", "填方") & " " & nLv & "级，放大系数 " &
                  s.Scale.ToString("0.####", CultureInfo.InvariantCulture) & "）")
        For j As Integer = 1 To nLv
            Dim t As String = j & "级 1:" & (_par.MAt(isCut, j) * s.Scale).ToString("0.###", CultureInfo.InvariantCulture) &
                              " 高" & _par.HAt(isCut, j).ToString("0.##", CultureInfo.InvariantCulture)
            If j <= nLv Then
                t &= " 马道" & (_par.BermAt(isCut, j) * s.Scale).ToString("0.###", CultureInfo.InvariantCulture)
            End If
            lines.Add(t)
        Next
        For i As Integer = 0 To lines.Count - 1
            TextHelper.AddText(btr, tr, db, lines(i), H, New Point3d(x, y - i * dy, 0), 0.0,
                               TextHorizontalMode.TextLeft, TextVerticalMode.TextTop,
                               LAYER_DESIGN, DESIGN_ACI)
        Next
        Return y - lines.Count * dy
    End Function

    ''' <summary>射线 id（dt 顺序，1 起）：平面图射线末端标注与立面图下方逐射线横剖面图名共用同一编号。</summary>
    Private Function BuildRayIds() As Dictionary(Of SlopeRay, Integer)
        Dim ids As New Dictionary(Of SlopeRay, Integer)()
        For i As Integer = 0 To _raysDt.Count - 1 : ids(_raysDt(i)) = i + 1 : Next
        Return ids
    End Function

    ''' <summary>
    ''' 立面图下方逐射线横剖面（仅边坡）：每个边坡段（dt_slope_group）占一排，排内所有断面共用同一高程基准
    ''' （取该排第一个断面的顶高程，等高程的点必在同一水平线上）；只画断面节点链
    ''' （设计点→各级边坡点/马道点→坡口点/截断点）构成的坡面轮廓，不画地面线、网格与图框；
    ''' 图名 = 射线 id（与平面图射线末端标注同号），并标顶高程/底高程（字高 RAY_SEC_ELEV_H）。
    ''' </summary>
    Private Sub DrawRayCrossSections(tr As Transaction, db As Database, btr As BlockTableRecord,
                                     secs As List(Of SlopeSection), x0 As Double, topY As Double,
                                     blockWidth As Double)
        Dim ids As Dictionary(Of SlopeRay, Integer) = BuildRayIds()
        Dim y As Double = topY, n As Integer = 0
        For Each g As SlopeGroup In _groups
            ' 本边坡段的断面：预算宽度与高程范围（横轴=沿射线偏距，竖轴=高程）
            Dim items As New List(Of Tuple(Of SlopeSection, List(Of Point2d), Double, Double, Double))()
            For Each s As SlopeSection In secs
                If s.GroupId <> g.No OrElse s.RayRef Is Nothing OrElse s.Nodes.Count < 2 Then Continue For
                Dim pts As New List(Of Point2d)(), wMax As Double = 0.0
                Dim zMin As Double = Double.MaxValue, zMax As Double = Double.MinValue
                For Each nd As SecNode In s.Nodes
                    Dim o As Double = (nd.X - s.X) * s.DirX + (nd.Y - s.Y) * s.DirY
                    pts.Add(New Point2d(o, nd.Z))
                    wMax = Math.Max(wMax, o) : zMin = Math.Min(zMin, nd.Z) : zMax = Math.Max(zMax, nd.Z)
                Next
                If wMax > Eps AndAlso zMax - zMin > Eps Then items.Add(Tuple.Create(s, pts, wMax, zMin, zMax))
            Next
            If items.Count = 0 Then Continue For
            ' 本排基准 = 该排第一个断面的顶高程（相对值，排内一律共用，保证同标高在同一水平线）
            Dim baseZ As Double = items(0).Item5
            Dim x As Double = x0, rowBottom As Double = y
            For Each it As Tuple(Of SlopeSection, List(Of Point2d), Double, Double, Double) In items
                Dim aci As Short = If(it.Item1.IsFill, FILL_ACI, CUT_ACI)
                Dim shifted As New List(Of Point2d)()
                For Each q As Point2d In it.Item2 : shifted.Add(New Point2d(x + q.X, y - (baseZ - q.Y))) : Next
                DrawPolyline2d(btr, tr, db, LAYER_TOE, shifted, aci)
                ' 顶/底高程（字高 0.05）：标在断面竖直范围的上端与下端
                Dim cx As Double = x + it.Item3 / 2.0
                TextHelper.AddText(btr, tr, db, it.Item5.ToString("0.00", CultureInfo.InvariantCulture), RAY_SEC_ELEV_H,
                                   New Point3d(cx, y + RAY_SEC_ELEV_H, 0), 0.0,
                                   TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom, LAYER_TOE, 7, CInt(aci))
                TextHelper.AddText(btr, tr, db, it.Item4.ToString("0.00", CultureInfo.InvariantCulture), RAY_SEC_ELEV_H,
                                   New Point3d(cx, y - (baseZ - it.Item4) - RAY_SEC_ELEV_H, 0), 0.0,
                                   TextHorizontalMode.TextCenter, TextVerticalMode.TextTop, LAYER_TOE, 7, CInt(aci))
                ' 图名只用射线 id（与平面图标注同号），不显示桩号
                Dim title As String = If(ids.ContainsKey(it.Item1.RayRef), ids(it.Item1.RayRef).ToString(CultureInfo.InvariantCulture), "-")
                TextHelper.AddText(btr, tr, db, title, RAY_SEC_TITLE_H,
                                   New Point3d(cx, y + RAY_SEC_TITLE_GAP, 0), 0.0,
                                   TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom,
                                   LAYER_DESIGN, DESIGN_ACI)
                rowBottom = Math.Min(rowBottom, y - (baseZ - it.Item4))
                x += it.Item3 + RAY_SEC_COL_GAP
                n += 1
            Next
            y = rowBottom - RAY_SEC_ROW_GAP
        Next
        If n > 0 Then
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage(
                vbLf & prefix_name & "逐射线横剖面 " & n & " 张（按边坡段分排、排内同标高对齐，仅边坡轮廓）。")
        End If
    End Sub

    ' ===================== 放坡数据导出（xlsx） =====================

    ''' <summary>末端控制方式的中文说明（1 按坡比延伸交地 / 2 垂直延伸交地）。</summary>
    Private Function TailModeText(isCut As Boolean) As String
        Select Case _par.TailModeOf(isCut)
            Case 2 : Return "2 垂直延伸交地"
            Case Else : Return "1 按坡比延伸交地"
        End Select
    End Function

    ''' <summary>数值导出：NaN/无穷按空单元写（xlsx 不接受 NaN）。</summary>
    Private Shared Function CellNum(v As Double) As Object
        Return If(Double.IsNaN(v) OrElse Double.IsInfinity(v), CType("", Object), CType(v, Object))
    End Function

    ''' <summary>建一张空表（列名即表头）并挂到 dataset，同时登记工作表名。</summary>
    Private Function NewSheet(ds As DataSet, names As ArrayList, sheet As String, cols As String()) As DataTable
        Dim dt As New DataTable(sheet)
        For Each c As String In cols : dt.Columns.Add(c) : Next
        ds.Tables.Add(dt) : names.Add(sheet)
        Return dt
    End Function

    ''' <summary>
    ''' 放坡数据导出：把本次放坡的全部数组（参数表、设计纵线、边坡段、射线、断面、节点、角部棱线）写成多工作表
    ''' xlsx，默认与 dwg 同目录（未存盘时放桌面），文件名带时间戳。用于离线分析/复核；
    ''' 导出失败只在命令栏提示，不影响出图。返回导出文件路径（失败为空串）。
    ''' </summary>
    Private Function ExportSlopeXlsx(secs As List(Of SlopeSection), db As Database) As String
        EnsureNodeRel(secs)
        Dim ds As New DataSet("bfslope")
        Dim names As New ArrayList()
        Dim isCut As Boolean, r As SlopeRay, s As SlopeSection

        ' 1) 汇总
        Dim dtInfo As DataTable = NewSheet(ds, names, "汇总", New String() {"项目", "值"})
        Dim cutCnt As Integer = 0, fillCnt As Integer = 0
        For Each s In secs
            If s.IsCut Then
                cutCnt += 1
            ElseIf s.IsFill Then
                fillCnt += 1
            End If
        Next
        dtInfo.Rows.Add("图纸文件", If(db Is Nothing, "", db.Filename))
        dtInfo.Rows.Add("导出时间", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
        dtInfo.Rows.Add("断面数", secs.Count) : dtInfo.Rows.Add("挖方断面", cutCnt) : dtInfo.Rows.Add("填方断面", fillCnt)
        dtInfo.Rows.Add("射线数", _raysDt.Count) : dtInfo.Rows.Add("节点数", _nodes.Count)
        dtInfo.Rows.Add("边坡段数", _groups.Count) : dtInfo.Rows.Add("凹点数", _chineCorners.Count)
        dtInfo.Rows.Add("凸点数", _miterCorners.Count) : dtInfo.Rows.Add("数模文件", _par.TinPath)
        dtInfo.Rows.Add("挖方级数", _par.CountOf(True)) : dtInfo.Rows.Add("填方级数", _par.CountOf(False))
        dtInfo.Rows.Add("挖方参与", _par.DoCut) : dtInfo.Rows.Add("填方参与", _par.DoFill)
        dtInfo.Rows.Add("挖方末端控制", TailModeText(True)) : dtInfo.Rows.Add("填方末端控制", TailModeText(False))
        dtInfo.Rows.Add("交地点方式", "继续放坡") : dtInfo.Rows.Add("凸点锥角过渡", _par.ConvexMiter)

        ' 2) 参数表 dt_slope_W / dt_slope_T（逐级：坡度 m、级高 h、马道宽 b）
        For Each pair As KeyValuePair(Of Boolean, String) In {New KeyValuePair(Of Boolean, String)(True, "dt_slope_W"),
                                                              New KeyValuePair(Of Boolean, String)(False, "dt_slope_T")}
            isCut = pair.Key
            Dim dtLv As DataTable = NewSheet(ds, names, pair.Value,
                                             New String() {"级号", "坡度m", "级高h", "马道宽b", "累计高", "本级水平投影"})
            For j As Integer = 1 To _par.CountOf(isCut)
                dtLv.Rows.Add(j, CellNum(_par.MAt(isCut, j)), CellNum(_par.HAt(isCut, j)), CellNum(_par.BermAt(isCut, j)),
                              CellNum(_par.CumH(isCut, j)), CellNum(_par.MAt(isCut, j) * _par.HAt(isCut, j)))
            Next
        Next

        ' 3) 设计纵线 dt_design_line
        Dim dtDl As DataTable = NewSheet(ds, names, "dt_design_line",
                                         New String() {"节点标号", "X", "Y", "地形Z", "设计Z", "折点类型", "桩号"})
        For Each nd As DesignLineNode In _designLine
            dtDl.Rows.Add(nd.NodeNo, CellNum(nd.X), CellNum(nd.Y), CellNum(nd.GroundZ), CellNum(nd.DesignZ), nd.TurnKind, CellNum(nd.Station))
        Next

        ' 4) 边坡段 dt_slope_group
        Dim dtGrp As DataTable = NewSheet(ds, names, "dt_slope_group",
                                          New String() {"边坡标号", "类型编号", "名称", "类型", "起始桩号", "终止桩号",
                                                        "起点X", "起点Y", "终点X", "终点Y", "三维长度"})
        For Each g As SlopeGroup In _groups
            dtGrp.Rows.Add(g.No, g.TypeNo, g.Name, g.Type, CellNum(g.StartStation), CellNum(g.EndStation),
                           CellNum(g.StartX), CellNum(g.StartY), CellNum(g.EndX), CellNum(g.EndY), CellNum(g.Len3D))
        Next

        ' 5) 射线 dt_ray（含内部口径 Scale/Cap/收尾，便于复核角部临时放坡）
        Dim dtRay As DataTable = NewSheet(ds, names, "dt_ray",
                                          New String() {"序号", "桩号", "射线编号", "桩号性质", "射线性质",
                                                        "起点X", "起点Y", "起点Z", "终点X", "终点Y", "终点Z",
                                                        "第二终点X", "第二终点Y", "第二终点Z", "方向X", "方向Y",
                                                        "长度2D", "长度3D", "水平拉长系数", "外放长度", "投影桩号",
                                                        "已计算", "收尾", "断面节点数"})
        Dim ids As Dictionary(Of SlopeRay, Integer) = BuildRayIds()
        For Each r In _raysDt
            Dim nCnt As Integer = 0
            If _secByRay.TryGetValue(r, s) AndAlso s IsNot Nothing Then nCnt = s.Nodes.Count
            dtRay.Rows.Add(ids(r), CellNum(r.Station), r.RayNo, r.StationKind, r.Kind,
                           CellNum(r.Sx), CellNum(r.Sy), CellNum(r.Sz), CellNum(r.Ex), CellNum(r.Ey), CellNum(r.Ez),
                           CellNum(r.Ex2), CellNum(r.Ey2), CellNum(r.Ez2), CellNum(r.DirX), CellNum(r.DirY),
                           CellNum(r.Len_2d), CellNum(r.Len_3d), CellNum(r.Scale), CellNum(r.Cap), CellNum(r.ProjSta),
                           r.Computed, r.Tail.ToString(), nCnt)
        Next

        ' 6) 节点 dt_nodes（平铺节点表，带偏距便于直接核算坡面）：性质(角色) + 与地关系 + 来源 三列
        Dim dtNd As DataTable = NewSheet(ds, names, "dt_nodes",
                                         New String() {"桩号", "射线编号", "射线序号", "节点号", "节点性质", "与地关系",
                                                       "来源", "等级", "分段号", "X", "Y", "Z", "偏距"})
        For Each nd As SecNode In _nodes
            Dim rr As SlopeRay = nd.RayRef
            Dim off As Double = If(rr Is Nothing, Double.NaN,
                                   (nd.X - rr.Sx) * rr.DirX + (nd.Y - rr.Sy) * rr.DirY)
            dtNd.Rows.Add(CellNum(nd.Station), nd.RayNo, If(rr Is Nothing, 0, ids(rr)),
                          nd.Num, nd.Kind, nd.Rel, nd.Src, nd.Level, nd.SegNo,
                          CellNum(nd.X), CellNum(nd.Y), CellNum(nd.Z), CellNum(off))
        Next

        ' 7) 断面 dt_section
        Dim dtSec As DataTable = NewSheet(ds, names, "dt_section",
                                          New String() {"断面序号", "桩号", "射线编号", "断面种类", "挖填", "设计高程",
                                                        "地形高程", "水平拉长系数", "节点数", "坡口偏距", "坡口高程",
                                                        "原始坡口偏距", "截断前坡口偏距", "收尾", "坡口节点下标",
                                                        "超出数模", "射线终点X", "射线终点Y"})
        Dim k As Integer = 0
        For Each s In secs
            dtSec.Rows.Add(k, CellNum(s.Station), If(s.RayRef Is Nothing, 0, s.RayRef.RayNo), s.Kind.ToString(),
                           If(s.IsCut, "挖方", If(s.IsFill, "填方", "-")), CellNum(s.DesignZ), CellNum(s.GroundZ),
                           CellNum(s.Scale), s.Nodes.Count, CellNum(s.ToeR), CellNum(s.ToeZ), CellNum(s.RawToeR),
                           CellNum(s.ToeBeforeTrim), s.Tail.ToString(), s.DayIdx, s.OutOfTin,
                           CellNum(s.RayEndX), CellNum(s.RayEndY))
            k += 1
        Next

        ' 8) 角部棱线 dt_corner（AJ/TJ）：方向、视坡率、临界射线、裁剪阈值与首级坡顶偏距对照
        Dim dtCn As DataTable = NewSheet(ds, names, "dt_corner",
                                         New String() {"桩号", "类型", "方向X", "方向Y", "方位角(°)", "放大系数",
                                                       "侧1视坡率", "侧2视坡率", "是否降级", "临界1", "临界2",
                                                       "临界1坡口偏距", "临界2坡口偏距", "临界坡口投影dEnd",
                                                       "首级坡顶偏距", "节点数", "节点核对"})
        Dim corners As New List(Of Tuple(Of SlopeRay, SlopeRay, SlopeRay, Double, Double))
        For Each c As ChineCorner In _chineCorners
            corners.Add(Tuple.Create(c.Ray, c.RayA1, c.RayA2, c.GRidgeA, c.GRidgeB))
        Next
        For Each m As MiterCornerInfo In _miterCorners
            corners.Add(Tuple.Create(m.TJ, m.D1, m.D2, m.GRidgeA, m.GRidgeB))
        Next
        For Each t As Tuple(Of SlopeRay, SlopeRay, SlopeRay, Double, Double) In corners
            r = t.Item1
            If r Is Nothing Then Continue For
            Dim d1 As Double = Double.NaN, d2 As Double = Double.NaN
            If t.Item2 IsNot Nothing AndAlso _secByRay.ContainsKey(t.Item2) AndAlso
               Not Double.IsNaN(_secByRay(t.Item2).RawToeR) Then
                Dim q As SlopeSection = _secByRay(t.Item2)
                d1 = (q.RawToeR)                       ' 临界射线自身坡口偏距
            End If
            If t.Item3 IsNot Nothing AndAlso _secByRay.ContainsKey(t.Item3) AndAlso
               Not Double.IsNaN(_secByRay(t.Item3).RawToeR) Then d2 = _secByRay(t.Item3).RawToeR
            ' 裁剪阈值按 TrimAngleRaySection 口径：两侧临界坡口点沿棱线投影取大者
            Dim dEnd As Double = Double.NaN
            If Not Double.IsNaN(d1) Then dEnd = ProjOfToe(t.Item2, r)
            If Not Double.IsNaN(d2) Then
                Dim v2 As Double = ProjOfToe(t.Item3, r)
                If Double.IsNaN(dEnd) OrElse v2 > dEnd Then dEnd = v2
            End If
            Dim nKeep As Integer = 0, topOff As Double = Double.NaN, want As Integer = 0
            If _secByRay.TryGetValue(r, s) AndAlso s IsNot Nothing Then
                nKeep = s.Nodes.Count
                isCut = s.IsCut
                topOff = _par.MAt(isCut, 1) * _par.HAt(isCut, 1) * s.Scale
                want = 1 + 2 * _par.CountOf(isCut)       ' 设计点 + 每级坡脚/边坡点 + 马道点
            End If
            Dim verdict As String
            If want = 0 Then
                verdict = "无断面：未判定"
            ElseIf nKeep >= want Then
                verdict = "各级节点齐全"
            Else
                verdict = "缺节点：" & nKeep & "/" & want
            End If
            Dim ang As Double = Math.Atan2(r.DirY, r.DirX) * 180.0 / Math.PI
            dtCn.Rows.Add(CellNum(r.Station), If(r.Kind = RK_CHINE_TRIM, "凹点", "凸点"),
                          CellNum(r.DirX), CellNum(r.DirY), CellNum(ang), CellNum(r.Scale), CellNum(t.Item4), CellNum(t.Item5),
                          IIf(Double.IsNaN(t.Item4), "是", "否"),
                          If(t.Item2 Is Nothing, "缺", "有"), If(t.Item3 Is Nothing, "缺", "有"),
                          CellNum(d1), CellNum(d2), CellNum(dEnd), CellNum(topOff), nKeep, verdict)
        Next

        ' 文件路径：与 dwg 同目录；未存盘时放桌面
        Dim dir As String = If(String.IsNullOrEmpty(db.Filename), Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                               System.IO.Path.GetDirectoryName(db.Filename))
        Dim path As String = System.IO.Path.Combine(dir, "边坡放坡数据_" & DateTime.Now.ToString("yyyyMMdd_HHmmss") & ".xlsx")
        If Export_dataset_to_excel(ds, path, names) Then Return path
        Return ""
    End Function

    ''' <summary>临界射线坡口点沿棱线方向到棱线起点的投影距离（与 TrimAngleRaySection 的 dEnd 同口径）。</summary>
    Private Function ProjOfToe(crit As SlopeRay, ridge As SlopeRay) As Double
        If crit Is Nothing Then Return Double.NaN
        Dim s As SlopeSection = Nothing
        If Not _secByRay.TryGetValue(crit, s) OrElse s Is Nothing Then Return Double.NaN
        If Double.IsNaN(s.RawToeR) OrElse s.RawToeR <= Eps Then Return Double.NaN
        Dim px As Double = s.X + s.DirX * s.RawToeR, py As Double = s.Y + s.DirY * s.RawToeR
        Return (px - ridge.Sx) * ridge.DirX + (py - ridge.Sy) * ridge.DirY
    End Function

    ''' <summary>第 k 级坡顶线（坡顶线{k}）高程：查 dt_nodes 取"边坡点"且等级=k 的节点（延伸工况该点已舍弃，k 只到 设定级数-1）。</summary>
    Private Shared Function LevelZ(s As SlopeSection, k As Integer) As Double?
        For Each n As SecNode In s.Nodes
            If n.Kind = KD_SLOPE AndAlso n.Level = k Then Return New Double?(n.Z)
        Next
        Return Nothing
    End Function

    ''' <summary>按链序 Order 生成里程-高程曲线；值缺失、链序不连续或（可选）边坡段切换即断线。
    ''' allowSkipNoValue=True（chine 坡口线）时跳过无值断面但不打断曲线。
    ''' fillAci>0 且该段为填方时，同图层上用实体色 fillAci（青）；挖方段用 aci（洋红）。平/立/横三图配色一致。</summary>
    Private Shared Function CurvesOf(secs As List(Of SlopeSection), getZ As Func(Of SlopeSection, Double?),
                                     layerName As String, aci As Short,
                                     Optional splitByGroup As Boolean = False,
                                     Optional allowSkipNoValue As Boolean = False,
                                     Optional fillAci As Short = 0) As List(Of SectionPlotter.ProfileCurve)
        Dim out As New List(Of SectionPlotter.ProfileCurve)()
        Dim pts As New List(Of SectionPlotter.ProfilePoint)()
        Dim prevOrder As Integer = -1
        Dim prevGroup As Integer = -1
        Dim segIsFill As Boolean = False
        For i As Integer = 0 To secs.Count - 1
            Dim s As SlopeSection = secs(i)
            ' 转折点处多条射线（T1/T2、虚拟射线、棱线、补插射线）桩号相同：立面图上只需首末两条（前侧、后侧），中间的略去
            If i > 0 AndAlso i < secs.Count - 1 AndAlso secs(i - 1).Station = s.Station AndAlso secs(i + 1).Station = s.Station Then
                prevOrder = s.Order : prevGroup = s.GroupId : segIsFill = s.IsFill
                Continue For
            End If
            Dim z As Double? = getZ(s)
            If allowSkipNoValue AndAlso Not z.HasValue Then Continue For
            ' 同桩号且同高程的点与上一点重合（如设计线在转折点处），不重复添加
            If z.HasValue AndAlso pts.Count > 0 AndAlso pts(pts.Count - 1).Station = CDec(s.Station) AndAlso
               pts(pts.Count - 1).Elev = CDec(z.Value) Then Continue For
            Dim brk As Boolean = Not z.HasValue OrElse (Not allowSkipNoValue AndAlso prevOrder >= 0 AndAlso s.Order - prevOrder > 1) _
                                 OrElse (splitByGroup AndAlso prevGroup >= 0 AndAlso s.GroupId <> prevGroup)
            If brk Then
                If pts.Count >= 2 Then
                    out.Add(New SectionPlotter.ProfileCurve(pts, layerName,
                            If(fillAci > 0 AndAlso segIsFill, fillAci, aci)))
                End If
                pts = New List(Of SectionPlotter.ProfilePoint)()
            End If
            If z.HasValue Then pts.Add(New SectionPlotter.ProfilePoint(CDec(s.Station), CDec(z.Value)))
            prevOrder = s.Order
            prevGroup = s.GroupId
            segIsFill = s.IsFill
        Next
        If pts.Count >= 2 Then
            out.Add(New SectionPlotter.ProfileCurve(pts, layerName,
                    If(fillAci > 0 AndAlso segIsFill, fillAci, aci)))
        End If
        Return out
    End Function

    ' ===== 几何辅助 =====

    Private Shared Function SegNormal(ax As Double, ay As Double, bx As Double, by As Double) As Vector2d
        Dim dx As Double = bx - ax : Dim dy As Double = by - ay
        Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
        If len <= Eps Then Return New Vector2d(1.0, 0.0)
        Return New Vector2d(dy / len, -dx / len)
    End Function

    ''' <summary>v 是否为放坡侧的凹点：右侧放坡=右转（叉积为负），左侧放坡=左转（叉积为正）。</summary>
    Private Shared Function IsConcaveRight(a As Point3d, v As Point3d, b As Point3d, sideLeft As Boolean) As Boolean
        Dim tAx As Double = v.X - a.X : Dim tAy As Double = v.Y - a.Y
        Dim lA As Double = Math.Sqrt(tAx * tAx + tAy * tAy)
        Dim tBx As Double = b.X - v.X : Dim tBy As Double = b.Y - v.Y
        Dim lB As Double = Math.Sqrt(tBx * tBx + tBy * tBy)
        If lA <= Eps OrElse lB <= Eps Then Return False
        Dim cr As Double = (tAx / lA) * (tBy / lB) - (tAy / lA) * (tBx / lB)
        Return If(sideLeft, cr > Eps, cr < -Eps)
    End Function

    Private Shared Function IsStraight(a As Point3d, v As Point3d, b As Point3d, sideLeft As Boolean) As Boolean
        If IsConcaveRight(a, v, b, sideLeft) Then Return False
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

    ''' <summary>
    ''' 棱线（凹点截断射线 AJ / 凸点截断射线 TJ）方向与临时放坡参数：真/视坡率口径。
    ''' β=放坡侧转角半角（|SignedAngle(na,nb)|/2，na/nb 为前后段外法向，棱线与两侧法向夹角即 β∓φ），
    ''' m_a、m_b = 前段/后段第一级坡率（1:m 的 m），φ = arctan[(m_a−m_b)/(m_a+m_b)·cotβ]，
    ''' 方向 = Rot(na, sign(sweep)·(β−φ))（朝放坡方向；坡率大（陡）一侧棱线向其靠拢）。
    ''' 视坡率 m_ridge = m_a/cos(β−φ) = m_b/cos(β+φ)（坡面沿棱线方向的真坡率，水平拉长、级高不变），
    ''' 水平拉长系数 stretch = m_ridge/m = 1/cos(β−φ)。
    ''' 保护：|φ|&lt;RIDGE_PHI_ZERO_DEG(1°) 归零；cos(β−φ) 或 cos(β+φ) &lt; RIDGE_MIN_SIN(0.2) 时
    ''' 降级为角平分线并按 1/cos(β) 拉长，同时返回提示消息（该凸/凹点棱线降级为竖直截断平面）。
    ''' </summary>
    Private Shared Function RidgePlaneDirection(na As Vector2d, nbBack As Vector2d,
                                                ga As Double, gb As Double,
                                                ByRef gRidgeA As Double, ByRef gRidgeB As Double,
                                                ByRef stretch As Double, ByRef warn As String) As Vector2d
        stretch = 1.0
        Dim sweep As Double = SignedAngle(na, nbBack)
        Dim half As Double = Math.Abs(sweep) / 2.0
        Dim phi As Double = 0.0
        Dim degen As Double = Math.Max(1.0 / Math.Max(Math.Cos(half), CHINE_MIN_COS), 1.0)
        ' 两侧坡率都有值时按 (m_a−m_b)/(m_a+m_b)·cotβ 求棱线偏离角；cotβ 由 tan(半角) 取倒数
        If ga > Eps AndAlso gb > Eps AndAlso Math.Abs(ga - gb) > 1.0E-9 AndAlso Math.Tan(half) > Eps Then
            phi = Math.Atan((ga - gb) / (ga + gb) / Math.Tan(half))
        End If
        If Math.Abs(phi * 180.0 / Math.PI) < RIDGE_PHI_ZERO_DEG Then phi = 0.0
        Dim cosL As Double = Math.Cos(half - phi)            ' 棱线与前段法向夹角余弦
        Dim cosR As Double = Math.Cos(half + phi)            ' 棱线与后段法向夹角余弦
        Dim bis As Vector2d = Rot(na, sweep / 2.0)
        Dim bl As Double = Math.Sqrt(bis.X * bis.X + bis.Y * bis.Y)
        If bl <= Eps Then Return New Vector2d(na.X, na.Y)
        bis = New Vector2d(bis.X / bl, bis.Y / bl)
        If ga <= Eps OrElse gb <= Eps OrElse cosL < RIDGE_MIN_SIN OrElse cosR < RIDGE_MIN_SIN Then
            ' 降级/特例：角平分线 + 1/cos(半角) 拉长（φ=0 特例即角平分线，无需提示）
            If ga <= Eps OrElse gb <= Eps Then warn = "棱线方向降级为角平分线（坡率缺失）"
            If phi <> 0.0 Then warn = "棱线方向降级为角平分线（视坡率死区 cos(β−φ)＜0.2）"
            stretch = degen
            gRidgeA = Math.Max(ga, 0.0) * degen : gRidgeB = Math.Max(gb, 0.0) * degen
            Return bis
        End If
        stretch = 1.0 / cosL
        gRidgeA = ga / cosL : gRidgeB = gb / cosR
        If phi = 0.0 Then Return bis
        Return Rot(na, Math.Sign(sweep) * (half - phi))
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

    ''' <summary>点取位置是否为平面转折点：角点处会布置多条扇形/锥面射线断面（Kind=角度射线，基点重合于顶点），
    ''' 若附近有角度射线断面即判为凸点/凹点，禁止出单张横断面。</summary>
    Private Shared Function IsTurnPointAt(pt As Point3d, secs As List(Of SlopeSection)) As Boolean
        Dim lim2 As Double = RayStep * RayStep
        For Each s As SlopeSection In secs
            If s.Kind <> SectionKindE.Normal AndAlso (s.X - pt.X) ^ 2 + (s.Y - pt.Y) ^ 2 <= lim2 Then Return True
        Next
        Return False
    End Function

    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        If _advUsePreselection Then
            Dim ps As PromptSelectionResult = ed.SelectImplied()
            AdvTrace("selImplied flag=" & _advUsePreselection & " status=" & ps.Status.ToString() & " cnt=" & If(ps.Value Is Nothing, -1, ps.Value.Count))
            If ps.Status = PromptStatus.OK AndAlso ps.Value IsNot Nothing AndAlso ps.Value.Count = 1 Then
                Dim pid As ObjectId = ps.Value(0).ObjectId
                Using tr As Transaction = Application.DocumentManager.MdiActiveDocument.Database.TransactionManager.StartTransaction()
                    Dim ent As Entity = TryCast(tr.GetObject(pid, OpenMode.ForRead, False), Entity)
                    If TypeOf ent Is Polyline OrElse TypeOf ent Is Polyline3d Then
                        ed.SetImpliedSelection(New ObjectId() {})
                        id = pid
                        Return True
                    End If
                End Using
            End If
        End If
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择设计纵线（三维多段线或二维多段线）。")
        Command_HwSlope.AllowAxisClasses(opt)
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

    ''' <summary>射线按性质分色的色号（平面射线层与图例共用）：
    ''' 法向=灰8、角度射线=红1、无坡口点=蓝5、马道补插=绿3、边坡补插=绿121、凹点临界补插=洋红6、
    ''' 凹点截断射线=洋红6、凸点截断射线=红6（注：凹点/凸点截断共用 6）、凸点起始/终止=黄2、凸点虚拟=橙30。</summary>
    Private Shared Function RayKindAci(kind As String) As Short
        Select Case kind
            Case RK_ANGLE : Return 1
            Case RK_CHINE_TRIM, RK_CONVEX_TRIM, RK_CHINE_CRITICAL : Return 6
            Case RK_NO_TOE : Return 5
            Case RK_BERM_FILL : Return 3
            Case RK_SLOPE_FILL : Return 121
            Case RK_MITER_START, RK_MITER_END : Return 2
            Case RK_MITER_VIRTUAL : Return 30
            Case RK_MT_BERM_FILL : Return 122
            Case RK_MT_SLOPE_FILL : Return 152
            Case Else : Return 8
        End Select
    End Function

    ''' <summary>平面图旁的射线图例：只列本次实际出现的射线性质（色段+性质名+说明+条数），锚在射线包围盒右上角。</summary>
    Private Sub DrawRayLegend(tr As Transaction, db As Database, btr As BlockTableRecord,
                              anchorX As Double, anchorY As Double)
        ' 行结构 (分组键, 性质名, 说明)："MITER" 组=凸点起始+凸点终止两性质合并一行
        Dim rows As Object()() = {
            New Object() {RK_NORMAL, RK_NORMAL, "0.5m 步长法向布设的常规断面"},
            New Object() {RK_ANGLE, RK_ANGLE, "凸点圆弧过渡的扇形放射断面"},
            New Object() {RK_CHINE_TRIM, RK_CHINE_TRIM, "棱线 AJ：终点=AD1，第二终点=AD2"},
            New Object() {RK_CONVEX_TRIM, RK_CONVEX_TRIM, "棱线 TJ：终点=TD1，第二终点=TD2"},
            New Object() {RK_CHINE_CRITICAL, RK_CHINE_CRITICAL, "A1/A2 临界桩号断面"},
            New Object() {RK_NO_TOE, RK_NO_TOE, "被凹点竖直截断平面截断，终点非坡口点"},
            New Object() {RK_BERM_FILL, RK_BERM_FILL, "坡口跨马道特征点时补插的临界断面"},
            New Object() {RK_SLOPE_FILL, RK_SLOPE_FILL, "坡口跨坡顶特征点时补插的临界断面"},
            New Object() {"MITER", "法向射线（凸点起始/终止）", "凸点两侧 T1/T2 断面"},
            New Object() {RK_MITER_VIRTUAL, RK_MITER_VIRTUAL, "凸点锥坡虚拟断面"},
            New Object() {RK_MT_BERM_FILL, RK_MT_BERM_FILL, "凸点锥角虚拟射线间按马道点补插"},
            New Object() {RK_MT_SLOPE_FILL, RK_MT_SLOPE_FILL, "凸点锥角虚拟射线间按边坡点补插"}}
        TextHelper.AddText(btr, tr, db, "断面射线图例（按射线性质分色）", 2.0,
                           New Point3d(anchorX, anchorY, 0), 0.0,
                           TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom, LAYER_RAY)
        Dim y As Double = anchorY - 4.0
        For Each row As Object() In rows
            Dim group As String = CStr(row(0))
            Dim cnt As Integer = RayLegendCount(group)
            If cnt = 0 Then Continue For
            Dim aci As Short = RayKindAci(If(group = "MITER", RK_MITER_START, CStr(row(1))))
            ' 色段画在文字中部高度（文字底=行基线 y，高 1.5）
            DrawPolyline2d(btr, tr, db, LAYER_RAY, New List(Of Point2d) From {
                New Point2d(anchorX, y + 0.75), New Point2d(anchorX + 5.0, y + 0.75)}, aci)
            TextHelper.AddText(btr, tr, db, CStr(row(1)) & "（" & CStr(row(2)) & "）× " & cnt & " 条", 1.5,
                               New Point3d(anchorX + 6.5, y, 0), 0.0,
                               TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom, LAYER_RAY)
            y -= 3.0
        Next
    End Sub

    ''' <summary>图例行分组计数（"MITER"=凸点起始+终止合计），只计长度>0 的已画射线。</summary>
    Private Function RayLegendCount(group As String) As Integer
        Dim n As Integer = 0
        For Each r As SlopeRay In _raysDt
            If r.Len_2d <= Eps Then Continue For
            If group = "MITER" Then
                If r.Kind = RK_MITER_START OrElse r.Kind = RK_MITER_END Then n += 1
            ElseIf r.Kind = group Then
                n += 1
            End If
        Next
        Return n
    End Function

    Private Shared Sub DrawPolyline2d(btr As BlockTableRecord, tr As Transaction, db As Database,
                                      layerName As String, pts As List(Of Point2d),
                                      Optional aci As Short = 0, Optional width As Double = GLOBAL_WIDTH)
        If pts.Count < 2 Then Return
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, pts(i), 0.0, 0.0, 0.0)
        Next
        pl.ConstantWidth = width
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
