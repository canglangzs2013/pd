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
    ' 射线 id 标注（平面图射线末端，字高 0.1）与逐射线横剖面（立面图下方网格：仅边坡轮廓）的间距/字高
    Private Const RAY_ID_H As Double = 0.1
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






    ''' <summary>桩号所属边坡段编号（无段时 0）。</summary>
    Private Function GroupNoAt(station As Double) As Integer
        Dim g As SlopeGroup = GroupAtStation(station)
        Return If(g IsNot Nothing, g.No, 0)
    End Function



    ' ===== 射线 dt 布置（第 4 步：先零点射线，再法向/角度射线） =====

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


    ' ===== dt_slope_group（边坡段表）=====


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



    ''' <summary>理论坡面在偏距 v 处的高程：按参数表逐级 1:m 爬升 + 马道平台，走完设定级数后按末级坡度延伸。sgn=+1 挖 / -1 填。</summary>
    Private Shared Function ProfileZAt(designZ As Double, sgn As Integer, v As Double) As Double
        Return _par.ProfileZ(sgn > 0, designZ, sgn, v)
    End Function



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















    ''' <summary>由射线构造断面节点链（dt_nodes）：放坡起点即设计纵线点（无偏移），沿射线方向逐级放坡并与地面求交（射线法）。
    ''' 节点向后装填：只有算出下一个节点，才装入上一节点的坐标与性质——
    ''' 一级马道点算出→装一级边坡点；二级边坡点算出→装一级马道点；坡口点算出→装上一级马道点。
    ''' 末级边坡点之后先走该级马道（含末级），马道走完再按同坡度延伸交地时，该边坡点舍弃（延伸段与末级坡面共线），
    ''' 其后的延伸中间点也不装；马道中途交地则该点即坡口点，马道点不入链（宽度不足照收）。
    ''' 挖方/填方参数各自独立（dt_slope_W / dt_slope_T，逐级「坡度 1:m + 马道宽」），级高挖/填可调（默认挖 8m、填 10m），
    ''' 朝同一射向外升/外降；末级马道之后不再设马道，按末级坡度连续外放至交地。</summary>
    ''' <summary>交点判读用的探测步长：沿射线内外各取一点，比较坡面与地面的相对位置。</summary>
    Private Const TOE_PROBE As Double = 0.05








    ' ===== 特征线（标签法：按偏距+高程，不按序号） =====



    ' ===== 绘图 =====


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







    ' ===================== 放坡数据导出（xlsx） =====================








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
