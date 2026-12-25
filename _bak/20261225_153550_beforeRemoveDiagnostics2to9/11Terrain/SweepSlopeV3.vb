Imports System.Collections.Generic
Imports System.Globalization
Imports System.Linq
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfpsw3  特征线放坡（放坡new）。
''' 与 wfpsw2 的关系：wfpsw2 一行未改。选线 / 校验 / 参数窗口 / 数模 / 布射线 / 断面计算 / 凹点凸点裁剪
''' 全部沿用（直接调用同一批函数），只把"平面图 + 逐射线横剖面"这一段换成特征线路线：
'''   ① 断面节点按「边坡段 → 级次 → 行键」归并成连续三维特征线：
'''      行键 0 = 坡顶线（设计点，放坡起点线）；2j-1 = 边坡线 j（第 j 级坡面顶边）；2j = 马道线 j；
'''      末行（坡口点 / 截断点）= 坡口线，按射线终点连（与 wfpsw2 平面坡口线同一口径，含 AD1/AD2、TD1/TD2 双终点）。
'''   ② 由特征线网格三角化成设计坡面：列 = 同段相邻两断面，行 = 两条相邻特征线，一格一个 3DFACE。
'''      行键不同、末端截断级数不同都不会错位——只有"在两断面里都相邻"的一对特征线才成带，不按节点序号配对。
''' 不进特征线组的断面（IsToeOnlySec）：凸点锥坡虚拟平行射线、由它们补插出来的断面、凹点窗口内被截断的法向射线。
''' 它们的坡口点仍按射线终点进平面坡口线；特征线组只留真实转折点：凸点 T1/TJ/T2、凹点 AJ。
''' 立面图 / 工程量尚未接入：按同一办法另起文件复制，不动原命令。
''' </summary>
Partial Public Class Command_SweepSlope

    ' ===== 特征线（wfpsw3）图层 =====
    Private Const V3_LAYER_TOP As String = "HW_放坡_坡顶线"
    Private Const V3_LAYER_SLOPE As String = "HW_放坡_边坡线"
    Private Const V3_LAYER_BERME As String = "HW_放坡_马道线"
    Private Const V3_LAYER_TOE As String = "HW_放坡_坡口线"
    Private Const V3_LAYER_FACE As String = "HW_放坡_设计面"
    Private Const V3_FACE_ACI As Short = 8

    ''' <summary>行键（特征线级次）：0=坡顶线（设计点），2j-1=边坡线 j，2j=马道线 j，ROW_END=坡口线（坡口点/截断点）。</summary>
    Private Const ROW_END As Integer = 999

    ''' <summary>特征线种类。</summary>
    Friend Enum FeatLineKind
        Top = 0        ' 坡顶线：设计点（放坡起点线）
        Slope          ' 边坡线：第 j 级坡面顶边（边坡点）
        Berme          ' 马道线：第 j 级马道（马道点）
        Toe            ' 坡口线：与地形交线
    End Enum

    ''' <summary>一条三维特征线：种类 + 级次 + 所属边坡段 + 三维点串。</summary>
    Private Class FeatLine
        Public Kind As FeatLineKind
        Public Level As Integer
        Public GroupId As Integer
        Public IsFill As Boolean
        Public ReadOnly Pts As New List(Of Point3d)()

        Public Sub New(kind As FeatLineKind, level As Integer, groupId As Integer, isFill As Boolean)
            Me.Kind = kind
            Me.Level = level
            Me.GroupId = groupId
            Me.IsFill = isFill
        End Sub
    End Class


    ' <summary>早期命令 wfpsw3（特征线放坡）已下线；本文件保留特征线类型与图层常量，供 FeatLineTables 使用。</summary>

    ' ===== 特征线提取 =====












    ' ===== 绘图 =====







End Class
