''' <summary>
''' 三维预览边坡的纯数据容器（不引用 CAD 与 WPF 类型，只放 Double 坐标）：
''' 由 Command_SweepSlope 从放坡断面链缓存生成，交给 SlopePreview3DWindow 渲染。
''' 单位与图纸一致（m），窗口打开时统一平移/缩放到单位包围球后再画，避免大坐标精度问题。
''' </summary>
Friend Class Preview3DData

    ''' <summary>边坡曲面三角面（每个三角自带挖/填属性，用于分色）。</summary>
    Public ReadOnly Tris As New List(Of Preview3DTri)()

    ''' <summary>
    ''' True = 窗口直接画 Tris 这份三角（试验命令 TOEDVW 由内存网格直译来的面）；
    ''' False = 沿用 wf3dface 的逐面 dt（⑨ 三维边坡预览的老路，行为不变）。
    ''' </summary>
    Public UseOwnTris As Boolean = False

    ''' <summary>二维剖面数据（抽稀断面的坡面节点链 + 地形线采样），供窗口桩号探针在右下角绘制当前桩号横断面。</summary>
    Public ReadOnly Profiles As New List(Of PreviewProfile)()

    ''' <summary>
    ''' 桩号探针懒加载工厂：Profiles 里只放设计线骨架（Station/X/Y/DesignZ），
    ''' 鼠标悬停命中某桩号时才调用它计算该桩号的坡面链/地形线，避免打开预览就批量算完所有断面。
    ''' </summary>
    Public ProfileFactory As Func(Of Double, PreviewProfile) = Nothing

    ''' <summary>地形曲面三角面（取自数模、裁剪到边坡范围外扩一圈；窗口用「地形」复选框开关）。</summary>
    Public ReadOnly TerrainTris As New List(Of Preview3DTri)()

    ''' <summary>
    ''' 地形懒加载工厂：默认地形不显示，打开窗口时不重建地形三角；
    ''' 用户第一次勾选「地形」时才调用，避免 BSVW 启动时白做地形裁剪与镂空。
    ''' </summary>
    Public TerrainFactory As Action = Nothing

    ''' <summary>结构线（设计线 / 坡口线 / 坡顶马道线），按 Kind 分色，窗口里做成细长薄片绘制。</summary>
    Public ReadOnly Lines As New List(Of Preview3DLine)()

    ''' <summary>边坡段表（= dt_slope_group 的范围），按边坡编号升序；窗口据此"每次只显示一个边坡"。</summary>
    Public ReadOnly Groups As New List(Of Preview3DGroup)()

    ''' <summary>包围盒中心（x,y,z）与半径，窗口据此把模型归一化到单位球。</summary>
    Public Center As Double() = New Double() {0, 0, 0}
    Public Radius As Double = 1.0

    ''' <summary>设计纵线主方向（平面方位角，度，自 +X 逆时针），供"顺桩号/侧视"预设视角使用。</summary>
    Public MainAngleDeg As Double = 0.0

    ''' <summary>断面条数（状态栏用）。</summary>
    Public SectionCount As Integer = 0

    ''' <summary>数据构建分步耗时（命令栏诊断用），形如「曲面 12ms 线 3ms 地形 210ms 剖面 340ms」。</summary>
    Public BuildLog As String = ""

    ''' <summary>成面自检结果（逐带四边形成面时自带，随诊断表输出）。</summary>
    Public ReadOnly Check As New Preview3DCheck()

End Class

''' <summary>
''' 成面自检：面是两条特征线之间的直纹面，边界与拓扑都确定，所以能逐项验算——
''' 缺带（应成未成）、退化、翻折/尖楔/自交（投影重叠、同一 XY 出现多个 Z）、坡度突变，
''' 再加平面单值性抽样（一格多面且 Z 差大 = 重叠或多值）。
''' </summary>
Friend Class Preview3DCheck
    ''' <summary>理论上应成带数（逐区间在册线两两成带的累计）。</summary>
    Public ExpectedBands As Integer = 0
    ''' <summary>实际成面（至少落下一个三角）的带数。</summary>
    Public MadeBands As Integer = 0
    ''' <summary>投影面积趋零的三角（重合点）。</summary>
    Public FlatTris As Integer = 0
    ''' <summary>两条横向边方向相反的四边形（曲面折回，面在此处重叠）。</summary>
    Public FlipQuads As Integer = 0
    ''' <summary>两条横向边长度比过大的四边形（尖楔，多半是线端点桩号没对齐）。</summary>
    Public WedgeQuads As Integer = 0
    ''' <summary>平面投影自交或凹的四边形（同一 XY 会有两个 Z）。</summary>
    Public BowtieQuads As Integer = 0
    ''' <summary>同一带相邻区间坡度突变的次数（线在桩号上错位）。</summary>
    Public SlopeJumps As Integer = 0
    ''' <summary>单值性抽样：被多于一个面覆盖的网格个数、其中 Z 差超限的个数。</summary>
    Public OverlapCells As Integer = 0
    Public MultiValueCells As Integer = 0
    Public Area3d As Double = 0.0
    Public Area2d As Double = 0.0
    ''' <summary>自检定位（“翻折 段1 Ord5 桩102.0”），最多留 20 条。</summary>
    Public ReadOnly Issues As New List(Of String)()

    ''' <summary>应成未成的带数。</summary>
    Public ReadOnly Property MissedBands As Integer
        Get
            Return Math.Max(0, ExpectedBands - MadeBands)
        End Get
    End Property

    ''' <summary>扭曲合计：翻折 + 尖楔 + 自交。</summary>
    Public ReadOnly Property BadQuads As Integer
        Get
            Return FlipQuads + WedgeQuads + BowtieQuads
        End Get
    End Property

    ''' <summary>一行自检摘要（命令栏与诊断表共用）。</summary>
    Public ReadOnly Property Summary As String
        Get
            Return "带 " & ExpectedBands & "/" & MadeBands & " 缺带 " & MissedBands &
                   " 退化 " & FlatTris & " 扭曲 " & BadQuads &
                   " 坡度突变 " & SlopeJumps & " 重叠格 " & OverlapCells & "(多值 " & MultiValueCells & ")"
        End Get
    End Property
End Class

''' <summary>一个三角面：三个顶点 + 是否填方 + 所属边坡段编号（0=不属于任何段）+ 级别 + 是否马道。</summary>
Friend Class Preview3DTri
    Public X0, Y0, Z0 As Double
    Public X1, Y1, Z1 As Double
    Public X2, Y2, Z2 As Double
    Public IsFill As Boolean
    Public GroupNo As Integer = 0
    ''' <summary>所属边坡级别（1 起算；0=未定级，按第 1 级处理）。</summary>
    Public Level As Integer = 0
    ''' <summary>是否马道（水平段）：3D 面定色与面积折算用。</summary>
    Public IsBerm As Boolean = False
End Class

''' <summary>
''' 一个抽稀断面的二维剖面（桩号探针用）：设计线点平面位置与射线方向、坡面节点链（偏距,高程）、
''' 地形线采样（偏距,高程，数模范围外为 NaN，绘图时断线）。
''' </summary>
Friend Class PreviewProfile
    Public Station As Double = 0.0
    Public IsFill As Boolean = False
    Public GroupNo As Integer = 0
    ''' <summary>设计线点平面坐标（探针吸附目标）。</summary>
    Public X, Y, DesignZ As Double
    Public DirX, DirY As Double
    ''' <summary>交地点（坡口）高程：坡高 = |ToeZ - DesignZ|；零点断面 = DesignZ，NaN 时窗口不显示坡高。</summary>
    Public ToeZ As Double = Double.NaN
    ''' <summary>懒加载时该桩号已尝试计算但没有可用剖面；后续悬停不再重复计算。</summary>
    Public NoProfile As Boolean = False
    ''' <summary>坡面节点链 {偏距, 高程}（沿射线方向，0=设计线点）。</summary>
    Public ReadOnly Chain As New List(Of Double())()
    ''' <summary>地形线采样 {偏距, 高程}（NaN 表示数模外，绘图时断线）。</summary>
    Public ReadOnly Terrain As New List(Of Double())()
End Class

''' <summary>一条结构线：两个端点 + 线型 + 所属边坡段编号。Kind：0=设计线 1=挖方坡口线 2=填方坡口线
''' 4=坡顶/马道线。</summary>
Friend Class Preview3DLine
    Public Const KIND_DESIGN As Short = 0
    Public Const KIND_CUT As Short = 1
    Public Const KIND_FILL As Short = 2
    ''' <summary>坡顶线/马道线：沿桩号连接各断面同一级转折点（单色模式下的形体骨架）。</summary>
    Public Const KIND_BREAK As Short = 4

    Public X0, Y0, Z0 As Double
    Public X1, Y1, Z1 As Double
    Public Kind As Short = KIND_DESIGN
    Public GroupNo As Integer = 0
End Class

''' <summary>一个边坡段（对应 dt_slope_group 的一行）：编号 + 类型 + 桩号范围，供窗口分坡显示。</summary>
Friend Class Preview3DGroup
    ''' <summary>边坡编号（全局 1 起算，= SlopeSection.GroupId，也是切换顺序）。</summary>
    Public No As Integer = 0
    ''' <summary>当前类型边坡编号（同类型内 1 起算）。</summary>
    Public TypeNo As Integer = 0
    ''' <summary>边坡名称：取自 dt_slope_group 的边坡名称列（填=T+类型编号、挖=W+类型编号）。</summary>
    Public Name As String = ""
    Public IsFill As Boolean = False
    Public StartStation As Double = 0.0
    Public EndStation As Double = 0.0
    ''' <summary>图上标记：dt_slope_group 的边坡名称（兜底：填方 T+类型编号、挖方 W+类型编号）。</summary>
    Public ReadOnly Property Label As String
        Get
            If Not String.IsNullOrEmpty(Name) Then Return Name
            Return If(IsFill, "T", "W") & TypeNo
        End Get
    End Property
End Class
