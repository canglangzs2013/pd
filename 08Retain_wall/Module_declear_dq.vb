''' <summary>
''' 挡墙模块阈值常量：最小分段长度、墙底标高合并阈值等。
''' </summary>
Public Module Module_declear_dq

    ''' <summary>合并后挡墙最小长度（m）；起始、终止分割线均为强制线时不受此限。</summary>
    Public Const MinSegmentLength As Decimal = 2D

    ''' <summary>同一小挡墙分组内允许的墙底标高最大差值（m）。</summary>
    Public Const BotElevThreshold As Decimal = 1D

    ''' <summary>最小支挡高度阈值（m）：地形高差低于该值的剖分线不设墙；设为 0 时任意填方均设墙，填挖零点即墙端。</summary>
    Public MinRetainHeight As Decimal = 1D

End Module
