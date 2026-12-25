Imports System.Collections.Generic
Imports System.Linq
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 特征线组（dt_tzx_*）与设计面：特征线数据不再从断面节点链按行键现配，而是先按规格落成四张表，
''' 曲面只由这四张表生成。
'''   dt_tzx_sjzx 设计纵线点（射线起点）    dt_tzx_bpx 边坡点线
'''   dt_tzx_mdx  马道点线                  dt_tzx_pkx 坡口点线
''' 一律排除"法向射线（无坡口点）"，并按"点在设计纵线上的投影桩号"排序，保证顺桩号方向连线不折返。
''' 曲面：同一边坡段内按 设计线 → 边坡1 → 马道1 → 边坡2 → 马道2 … → 坡口线 逐排拉链成三角。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>特征线点（四张 dt_tzx_* 表的行）。</summary>
    Friend Class FeatPt
        Public X, Y, Z As Double
        Public Station As Double     ' 射线桩号
        Public Proj As Double        ' 端点在设计纵线上的投影桩号（排序主键）
        Public Level As Integer      ' 边坡等级，1 起算
        Public SegNo As Integer      ' 特征线分段号
        Public RayNo As Integer      ' 射线编号
        Public SubNo As Integer      ' 同一射线两个终点时的次序：0=终点，1=第二终点
    End Class

    ''' <summary>一条特征线（同一边坡段、同一等级、同一分段的一串点）。</summary>
    Friend Class FeatChain
        Public Kind As FeatLineKind
        Public GroupNo As Integer
        Public Level As Integer
        Public SegNo As Integer
        Public ReadOnly Pts As New List(Of FeatPt)()
    End Class

    ''' <summary>四张特征线表。</summary>
    Friend Class FeatTables
        Public ReadOnly Sjzx As New List(Of FeatChain)()   ' 设计纵线点
        Public ReadOnly Bpx As New List(Of FeatChain)()    ' 边坡点
        Public ReadOnly Mdx As New List(Of FeatChain)()    ' 马道点
        Public ReadOnly Pkx As New List(Of FeatChain)()    ' 坡口点
    End Class

    ''' <summary>设计面三角（四张表拉链出来的最小面单元，CAD 画 3DFACE、预览直接进场景）。</summary>
    Friend Class FeatTri
        Public X0, Y0, Z0 As Double
        Public X1, Y1, Z1 As Double
        Public X2, Y2, Z2 As Double
        Public GroupNo As Integer
        Public IsFill As Boolean
    End Class

    ' ===== 建表 =====







    ' ===== 表 → 特征线（绘图用） =====





    ' ===== 表 → 曲面 =====








End Class
