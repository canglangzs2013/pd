''' <summary>
''' 凸角转角不再做任何「扇面重排」：圆角/斜角的形状已经在偏距线本身（Clipper 按弦高容差
''' 折线化，斜角是各级的尖点），三维面直接拿线上的原始节点连三角即可。
''' 本文件保留为占位，避免动工程文件；成面逻辑在 PlanSurface.vb 的 BuildPlanQuads（逐带四边形）。
''' </summary>
Partial Public Class Command_SweepSlope
End Class
