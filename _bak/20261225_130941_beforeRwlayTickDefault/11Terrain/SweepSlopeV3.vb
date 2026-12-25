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

    ''' <summary>节点的特征线行键：设计点=0、边坡点 j=2j-1、马道点 j=2j、坡口点=ROW_END；
    ''' 边坡点 Level=0（超设定级数的延伸段中间点）不参与。</summary>
    Private Shared Function RowKeyOf(n As SecNode) As Integer
        Select Case n.Kind
            Case KD_DESIGN
                Return 0
            Case KD_SLOPE
                Return If(n.Src = SRC_CALC, 2 * n.Level - 1, -1)
            Case KD_BERME
                Return 2 * n.Level
            Case KD_TOE
                Return ROW_END
            Case Else
                Return -1
        End Select
    End Function

    ''' <summary>取断面在该行键上的节点；无返回 Nothing。</summary>
    Private Shared Function NodeAtRow(s As SlopeSection, key As Integer) As SecNode
        For Each n As SecNode In s.Nodes
            If RowKeyOf(n) = key Then Return n
        Next
        Return Nothing
    End Function

    ''' <summary>
    ''' 断面在行键上的点（成带专用）：有该行键直接返回；没有时夹到最近的小于该行键的行（点仍在链上）；
    ''' 大于链上最大行键时取链尾（坡口点/截断点），比最小行键还小时取链首。
    ''' 这样一条带的四个角点两侧都能取到，不会因为某一侧缺行而整段漏面。
    ''' </summary>
    Private Shared Function PointAtRow(s As SlopeSection, key As Integer) As SecNode
        Dim best As SecNode = Nothing
        Dim bestKey As Integer = Integer.MinValue
        Dim maxKey As Integer = Integer.MinValue
        For Each n As SecNode In s.Nodes
            Dim k As Integer = RowKeyOf(n)
            If k < 0 Then Continue For
            If k = key Then Return n
            If k > maxKey Then maxKey = k
            If k < key AndAlso k > bestKey Then
                bestKey = k
                best = n
            End If
        Next
        If key > maxKey Then Return s.Nodes(s.Nodes.Count - 1)
        Return If(best IsNot Nothing, best, s.Nodes(0))
    End Function

    ''' <summary>断面出现过的行键（升序去重）：成带的行序基准。</summary>
    Private Shared Function RowsOf(s As SlopeSection) As List(Of Integer)
        Dim keys As New SortedSet(Of Integer)()
        For Each n As SecNode In s.Nodes
            Dim k As Integer = RowKeyOf(n)
            If k >= 0 Then keys.Add(k)
        Next
        Return keys.ToList()
    End Function

    ''' <summary>
    ''' 只供坡口线使用的断面（不进特征线组、不进设计面）：
    '''   ① 凸点锥坡虚拟平行射线 RK_MITER_VIRTUAL（含被它截断平面截断的那些）；
    '''   ② 由它们补插出来的断面 RK_MT_BERM_FILL / RK_MT_SLOPE_FILL（补插虚拟射线，IsMiterVirtual 同样为真）；
    '''   ③ 凹点窗口内被截断的法向射线 RK_NO_TOE（链尾停在截断点，没有坡口点，半截线）。
    ''' 它们的坡口点/截断点仍按射线终点进平面坡口线（BuildFeatLines 的坡口线段），只是不参与特征线组与设计面。
    ''' 保留并进组：凸点 T1/TJ/T2、凹点 AJ —— 是特征线本身的拐点。
    ''' </summary>
    Private Shared Function IsToeOnlySec(s As SlopeSection) As Boolean
        If s.RayRef Is Nothing Then Return False
        If s.RayRef.IsMiterVirtual Then Return True
        Select Case s.RayRef.Kind
            Case RK_MITER_VIRTUAL, RK_MT_BERM_FILL, RK_MT_SLOPE_FILL, RK_NO_TOE
                Return True
        End Select
        Return False
    End Function

    ''' <summary>某边坡段的坡面断面（按链序），剔除只供坡口线使用的断面——特征线按边坡段生成。</summary>
    Private Shared Function GroupSections(secs As List(Of SlopeSection), g As SlopeGroup) As List(Of SlopeSection)
        Dim out As New List(Of SlopeSection)()
        For Each s As SlopeSection In secs
            If s.GroupId <> g.No Then Continue For
            If IsToeOnlySec(s) Then Continue For
            out.Add(s)
        Next
        Return out
    End Function

    ''' <summary>参与设计面的全部断面（按链序）：剔除空断面与只供坡口线使用的断面。</summary>
    Private Shared Function KeptSections(secs As List(Of SlopeSection)) As List(Of SlopeSection)
        Dim out As New List(Of SlopeSection)()
        For Each s As SlopeSection In secs
            If s.Nodes.Count = 0 Then Continue For
            If IsToeOnlySec(s) Then Continue For
            out.Add(s)
        Next
        Return out
    End Function

    ''' <summary>行键 → 特征线种类与级次。</summary>
    Private Shared Sub SplitRow(key As Integer, ByRef kind As FeatLineKind, ByRef level As Integer)
        If key = 0 Then
            kind = FeatLineKind.Top : level = 0
        ElseIf key Mod 2 = 1 Then
            kind = FeatLineKind.Slope : level = (key + 1) \ 2
        Else
            kind = FeatLineKind.Berme : level = key \ 2
        End If
    End Sub

    ''' <summary>
    ''' 由断面链提取三维特征线：逐边坡段、逐行键，相邻断面在该行键上都有节点才续接（缺节点即断线）。
    ''' 坡口线单独一条：按段连本段射线终点（含凹/凸截断射线的第二终点），与 wfpsw2 平面坡口线同口径。
    ''' </summary>
    Private Function BuildFeatLines(secs As List(Of SlopeSection)) As List(Of FeatLine)
        Dim out As New List(Of FeatLine)()
        For Each g As SlopeGroup In _groups
            Dim list As List(Of SlopeSection) = GroupSections(secs, g)
            If list.Count = 0 Then Continue For
            ' 本段涉及的行键（不含末行，末行由射线终点成线）
            Dim keys As New SortedSet(Of Integer)()
            For Each s As SlopeSection In list
                For Each n As SecNode In s.Nodes
                    Dim k As Integer = RowKeyOf(n)
                    If k >= 0 AndAlso k <> ROW_END Then keys.Add(k)
                Next
            Next
            For Each k As Integer In keys
                Dim kind As FeatLineKind = FeatLineKind.Slope
                Dim level As Integer = 0
                SplitRow(k, kind, level)
                Dim line As FeatLine = Nothing
                For Each s As SlopeSection In list
                    Dim n As SecNode = NodeAtRow(s, k)
                    If n Is Nothing Then
                        line = Nothing
                        Continue For
                    End If
                    If line Is Nothing Then
                        line = New FeatLine(kind, level, g.No, g.IsFill)
                        out.Add(line)
                    End If
                    line.Pts.Add(New Point3d(n.X, n.Y, n.Z)) : TrimDupPt(line)
                Next
            Next
        Next

        ' 坡口线：每段一条，按桩号顺序连终点
        For Each g As SlopeGroup In _groups
            Dim fl As New FeatLine(FeatLineKind.Toe, 0, g.No, g.IsFill)
            For Each r As SlopeRay In _raysDt
                If r.Station < g.StartStation - Eps OrElse r.Station > g.EndStation + Eps Then Continue For
                If r.Kind = RK_NO_TOE Then Continue For
                If r.StationKind <> SK_ZERO AndAlso r.Len_2d <= Eps Then Continue For
                AddFeatPt(fl, r.Ex, r.Ey, r.Ez)
                If Not Double.IsNaN(r.Ex2) Then AddFeatPt(fl, r.Ex2, r.Ey2, r.Ez2)
            Next
            If fl.Pts.Count >= 2 Then out.Add(fl)
        Next
        Return out
    End Function

    ''' <summary>去掉折线末尾与上一点重合的点（凸点虚拟断面的设计点全部归到凸点本身，会连续重复）。</summary>
    Private Shared Sub TrimDupPt(fl As FeatLine)
        If fl.Pts.Count < 2 Then Return
        Dim a As Point3d = fl.Pts(fl.Pts.Count - 2), b As Point3d = fl.Pts(fl.Pts.Count - 1)
        If Math.Abs(a.X - b.X) < 1.0E-6 AndAlso Math.Abs(a.Y - b.Y) < 1.0E-6 AndAlso Math.Abs(a.Z - b.Z) < 1.0E-6 Then
            fl.Pts.RemoveAt(fl.Pts.Count - 1)
        End If
    End Sub

    ''' <summary>追加一个三维点：跳过 NaN 与与上一点重合的点。</summary>
    Private Shared Sub AddFeatPt(fl As FeatLine, x As Double, y As Double, z As Double)
        If Double.IsNaN(x) OrElse Double.IsNaN(y) Then Return
        Dim zz As Double = If(Double.IsNaN(z), 0.0, z)
        If fl.Pts.Count > 0 Then
            Dim p As Point3d = fl.Pts(fl.Pts.Count - 1)
            If Math.Abs(p.X - x) < 1.0E-9 AndAlso Math.Abs(p.Y - y) < 1.0E-9 Then Return
        End If
        fl.Pts.Add(New Point3d(x, y, zz))
    End Sub

    ' ===== 绘图 =====

    ''' <summary>行键/种类 → 图层名。</summary>
    Private Shared Function LayerOfKind(kind As FeatLineKind) As String
        Select Case kind
            Case FeatLineKind.Top
                Return V3_LAYER_TOP
            Case FeatLineKind.Slope
                Return V3_LAYER_SLOPE
            Case FeatLineKind.Berme
                Return V3_LAYER_BERME
            Case Else
                Return V3_LAYER_TOE
        End Select
    End Function

    ''' <summary>特征线按三维多段线写入图纸：坡顶线黄色，边坡线/马道线/坡口线按本段挖填分色（挖洋红、填青）。</summary>
    Private Sub DrawFeatLines(tr As Transaction, db As Database, btr As BlockTableRecord, lines As List(Of FeatLine))
        For Each fl As FeatLine In lines
            If fl.Pts.Count < 2 Then Continue For
            Dim col As New Point3dCollection()
            For Each p As Point3d In fl.Pts
                col.Add(p)
            Next
            Dim pl3 As New Polyline3d(Poly3dType.SimplePoly, col, False)
            pl3.LayerId = TextHelper.EnsureLayer(db, tr, LayerOfKind(fl.Kind))
            pl3.ColorIndex = If(fl.Kind = FeatLineKind.Top, DESIGN_ACI, If(fl.IsFill, FILL_ACI, CUT_ACI))
            btr.AppendEntity(pl3)
            tr.AddNewlyCreatedDBObject(pl3, True)
        Next
    End Sub

    ''' <summary>
    ''' 特征线网格 → 设计坡面：全部参与断面按链序逐对成带（不按边坡分段断开，也不按节点序号配对）。
    ''' 行键取两侧并集，四个角点各按本断面自己的链取（缺行夹到相邻行、超出链尾取坡口点/截断点），
    ''' 于是每个行段必出一条 3DFACE，退化时降为三角——级数不同、末端截断位置不同都不会漏面。
    ''' </summary>
    Private Function BuildFeatSurface(tr As Transaction, db As Database, btr As BlockTableRecord,
                                      secs As List(Of SlopeSection)) As Integer
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, V3_LAYER_FACE, V3_FACE_ACI)
        Dim list As List(Of SlopeSection) = KeptSections(secs)
        Dim cnt As Integer = 0
        For i As Integer = 0 To list.Count - 2
            Dim a As SlopeSection = list(i)
            Dim b As SlopeSection = list(i + 1)
            Dim keys As New SortedSet(Of Integer)(RowsOf(a))
            For Each k As Integer In RowsOf(b)
                keys.Add(k)
            Next
            Dim kl As List(Of Integer) = keys.ToList()
            For m As Integer = 0 To kl.Count - 2
                cnt += AddFace(btr, tr, layerId,
                               PointAtRow(a, kl(m)), PointAtRow(a, kl(m + 1)),
                               PointAtRow(b, kl(m + 1)), PointAtRow(b, kl(m)))
            Next
        Next
        Return cnt
    End Function

    ''' <summary>相邻两点的三维重合判定。</summary>
    Private Shared Function SameXyz(a As SecNode, b As SecNode) As Boolean
        Return Math.Abs(a.X - b.X) < 1.0E-6 AndAlso Math.Abs(a.Y - b.Y) < 1.0E-6 AndAlso Math.Abs(a.Z - b.Z) < 1.0E-6
    End Function

    ''' <summary>
    ''' 写一个 3DFACE：四角里任意相邻角重合（缺行夹出来的重合点、凸点虚拟断面归点）都先合并成三角；
    ''' 合并后不足三点或三点共线（零面积）则不出面，返回 0。
    ''' </summary>
    Private Shared Function AddFace(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                   p1 As SecNode, p2 As SecNode, p3 As SecNode, p4 As SecNode) As Integer
        Dim q As New List(Of SecNode)()
        For Each p As SecNode In New SecNode() {p1, p2, p3, p4}
            If q.Count = 0 OrElse Not SameXyz(q(q.Count - 1), p) Then q.Add(p)
        Next
        If q.Count > 1 AndAlso SameXyz(q(0), q(q.Count - 1)) Then q.RemoveAt(q.Count - 1)
        If q.Count < 3 Then Return 0
        Dim pa As New Point3d(q(0).X, q(0).Y, q(0).Z)
        Dim pb As New Point3d(q(1).X, q(1).Y, q(1).Z)
        Dim pc As New Point3d(q(2).X, q(2).Y, q(2).Z)
        If q.Count = 3 Then
            If SecTriArea(q(0), q(1), q(2)) < 1.0E-6 Then Return 0
            Dim ft As New Face(pa, pb, pc, pc, True, True, True, True)
            ft.LayerId = layerId
            btr.AppendEntity(ft)
            tr.AddNewlyCreatedDBObject(ft, True)
            Return 1
        End If
        Dim pd As New Point3d(q(3).X, q(3).Y, q(3).Z)
        Dim f As New Face(pa, pb, pc, pd, True, True, True, True)
        f.LayerId = layerId
        btr.AppendEntity(f)
        tr.AddNewlyCreatedDBObject(f, True)
        Return 1
    End Function

    ''' <summary>三点组成的三角形面积（海伦式退化判据用叉积一半）。</summary>
    Private Shared Function SecTriArea(a As SecNode, b As SecNode, c As SecNode) As Double
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim cx As Double = uy * vz - uz * vy
        Dim cy As Double = uz * vx - ux * vz
        Dim cz As Double = ux * vy - uy * vx
        Return Math.Sqrt(cx * cx + cy * cy + cz * cz) / 2.0
    End Function

End Class
