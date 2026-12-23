Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports DataTable = System.Data.DataTable
Imports DataRow = System.Data.DataRow

''' <summary>
''' 设计曲面的 3DFACE 版本：命令 wf3dface 把三维预览那张设计曲面（与算量同源的三角）写成 3DFACE，
''' CAD 里可直接旋转观察、按层开关、切片；三维预览窗口的「曲面：3D面」读的就是这批面。
''' 面按「挖填 + 级别 + 坡面/马道」上色（挖方暖色带、填方冷色带，同级马道取同色相浅色），
''' 面积走几何面片求和（路径 B）：一片 = 0.5·|u×v|，即该面片的法向斜面积；
''' 相邻两轮廓同一级的上下四点**四点共面**时写成一片四边形 3DFACE（实体数比逐片三角少一半），
''' 不共面一律拆两片三角；两种写法的面积都按两片三角度量，与逐片口径完全一致。
''' 马道默认取 XY 投影多边形面积（本就水平，与空间面积相等），需要时用 BermArea3D 切到空间面积。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>3D 面图层（设计曲面）。</summary>
    Private Const FACE_LAYER As String = "HW_地形剖切_3dface"
    ''' <summary>两面重合判定容差（m）：3DFACE 的三角就是第 3、4 点重合。</summary>
    Private Const FACE_DUP_TOL As Double = 1.0E-9
    ''' <summary>
''' 四边写成一片 3DFACE 的共面判据（m）：第 4 点到前三点平面的距离≤此值才算共面，超过就拆两片三角。
''' 取值 0.1mm——大坐标（Y 上千万）下双精度叉积的舍入误差量级，既不会把真共面误判成翘曲，也不放过真翘曲。
''' </summary>
    Private Const FACE_QUAD_WARP_TOL As Double = 1.0E-4
    ''' <summary>级别配色色相步长（度）：挖方自 0°、填方自 180° 起，逐级递进。</summary>
    Private Const FACE_HUE_STEP As Double = 24.0
    ''' <summary>面编号图层：编号字写在面形心，单独一层，方便整体关掉或筛选。</summary>
    Private Const FACE_LABEL_LAYER As String = "HW_3D面_编号"
    ''' <summary>编号字高（m）：取 0.03，缩小看不影响图形，放大即可对号。</summary>
    Private Const FACE_LABEL_H As Double = 0.03
    ''' <summary>3D 面面积统计表图层：单独一层，重生成时先清空，避免多张表叠在一起（放坡也会自动生成）。</summary>
    Private Const FACE_TABLE_LAYER As String = "HW_3D面_面积统计表"
    ''' <summary>投影空洞边界图层：检测到空洞才画，红色闭合多段线（Z=0），便于对着图找缺面位置。</summary>
    Private Const FACE_HOLE_LAYER As String = "HW_3D面_空洞"
    ''' <summary>空洞最小面积（m²）：0.0001 即 1 cm²，再小当三角缝忽略。</summary>
    Private Const HOLE_MIN_AREA As Double = 1.0E-4
    ''' <summary>外轮廓窄缝的进出口最大宽度（m）：再宽就不是缝、而是真的豁口。</summary>
    Private Const OUTLINE_GAP_MAX As Double = 0.6
    ''' <summary>边坡范围线图层（3D 面 XY 投影的外轮廓 + 内部空洞）。</summary>
    Private Const FACE_BOUND_LAYER As String = "HW_地形剖切_边坡范围线"
    ''' <summary>边坡范围线图层颜色：青色（与坡口线、马道线、边坡线一致），实体一律随层。</summary>
    Private Const FACE_BOUND_ACI As Integer = 4
    ''' <summary>边坡范围线全局宽度（图形单位 m）：1:1000 打印正好 0.2mm。</summary>
    Private Const FACE_BOUND_WIDTH As Double = 0.2

    ''' <summary>马道面积口径开关：False（默认）=按 XY 投影多边形面积统计；True=同坡面一样取空间面片面积。</summary>
    Friend Shared BermArea3D As Boolean = False

    ''' <summary>面片明细表（一行一片三角，四边占两行）：编号（= 图上形心号，四边两行同号）/ 类型 / 边坡编号 / 级别 /
    ''' 部位 / 挖填 / 投影面积 / 空间面积 / 四点坐标 P0~P3，每次执行重建。</summary>
    Friend Shared ReadOnly _faceDetailDt As DataTable = NewFaceDetailTable()

    ''' <summary>面片诊断表（逐面全量：编号、类型、属性、四点坐标、边长、翘曲），执行时另存 CSV 供对号。</summary>
    Friend Shared ReadOnly _faceDiagDt As DataTable = NewFaceDiagTable()

    ''' <summary>本次成面的面积汇总（键 = 边坡编号 &lt;&lt; 17 | 级别 &lt;&lt; 1 | 马道，值 = {投影面积, 法向面积}），
    ''' 与 3D 面各级面积统计表同一份、未舍入：算量表（wfqty / 放坡出表）直接拿它对拍，不再走明细表二次累加。</summary>
    Friend Shared _faceAreaAcc As Dictionary(Of Long, Double()) = Nothing

    ''' <summary>诊断表结构：按编号可回溯到面的四点坐标、属性与几何指标（边长、对角线、翘曲）。
    ''' 数值列一律 Decimal、不预先格式化（三维预览要直接从这张表还原三角，字符串会白转一趟）；
    ''' CSV 里补几位小数在导出时按列名决定。</summary>
    Private Shared Function NewFaceDiagTable() As DataTable
        Dim dt As New DataTable("3D面诊断")
        For Each h As String In New String() {"编号", "类型", "三角序号", "边坡编号", "级别", "部位", "挖填", "边坡性质", "翘曲(mm)",
                                             "投影面积(m²)", "空间面积(m²)", "中心X", "中心Y", "中心Z",
                                             "P0X", "P0Y", "P0Z", "P1X", "P1Y", "P1Z",
                                             "P2X", "P2Y", "P2Z", "P3X", "P3Y", "P3Z",
                                             "边01", "边12", "边23", "边30", "对角02", "对角13"}
            dt.Columns.Add(h, DtTypeOf(h))
        Next
        Return dt
    End Function

    ''' <summary>
    ''' 面片明细表（dt_3dface）的列类型：编号 / 序号类用 Integer，文本类用 String，其余数值一律 Decimal（不用 Double）。
    ''' 列名没列在上面的都按数值处理，坐标列（P0X…P3Z）因此自动是 Decimal。
    ''' </summary>
    Private Shared Function DtTypeOf(colName As String) As Type
        Select Case colName
            Case "编号", "序号", "边坡编号", "级别", "级数", "节点数", "LineNo", "GroupNo", "Ord", "PtNo",
                 "当前类型编号"
                Return GetType(Integer)
            Case "类型", "三角序号", "部位", "挖填", "边坡性质", "名称", "Kind", "边坡名称", "边坡类型"
                Return GetType(String)
        End Select
        Return GetType(Decimal)
    End Function

    ''' <summary>
    ''' 命令 wf3dface（BSFCX）：按图上轮廓逐绘图级配对重算边坡曲面，并把 3D 面图层设为可见；
    ''' 放坡（wftrimray3）自动调用同一套成面算法，但保持面层不可见。
    ''' 成面实现在 FaceTrialBuild.vb（BuildTrialFaceTris：读图上轮廓、按绘图级配对），
    ''' 落图、编号、XData、面积统计在 FaceSurfaceBuild.vb（BuildSlopeFaces）。
    ''' </summary>
    <CommandMethod("BSFCX")>
    Public Sub DrawSlopeFaces()
        BuildSlopeFaces(True, BuildTrialFaceTris())
    End Sub


    ''' <summary>三个点转一个预览三角。</summary>
    Private Shared Function MakeTri(a As Point3d, b As Point3d, c As Point3d, isFill As Boolean) As Preview3DTri
        Return New Preview3DTri() With {.X0 = a.X, .Y0 = a.Y, .Z0 = a.Z,
                                        .X1 = b.X, .Y1 = b.Y, .Z1 = b.Z,
                                        .X2 = c.X, .Y2 = c.Y, .Z2 = c.Z,
                                        .IsFill = isFill}
    End Function

    ''' <summary>两点重合判定（1e-9 m）。</summary>
    Private Shared Function SamePt(a As Point3d, b As Point3d) As Boolean
        Return Math.Abs(a.X - b.X) <= FACE_DUP_TOL AndAlso
               Math.Abs(a.Y - b.Y) <= FACE_DUP_TOL AndAlso
               Math.Abs(a.Z - b.Z) <= FACE_DUP_TOL
    End Function

    ''' <summary>两点空间距离（m）。</summary>
    Private Shared Function Dist3d(a As Point3d, b As Point3d) As Double
        Return Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2 + (b.Z - a.Z) ^ 2)
    End Function

    ''' <summary>在面形心写编号（独立图层、居中对齐），仅用于按号定位异常面。</summary>
    Private Shared Sub LabelFace(tr As Transaction, btr As BlockTableRecord, layerId As ObjectId,
                                 no As Integer, cen As Point3d)
        Dim tx As New DBText()
        tx.Position = cen
        tx.Height = FACE_LABEL_H
        tx.TextString = no.ToString()
        tx.HorizontalMode = TextHorizontalMode.TextCenter
        tx.VerticalMode = TextVerticalMode.TextVerticalMid
        tx.AlignmentPoint = cen
        tx.LayerId = layerId
        tx.ColorIndex = 7
        btr.AppendEntity(tx)
        tr.AddNewlyCreatedDBObject(tx, True)
    End Sub

    ''' <summary>面片诊断表另存 CSV：与图纸同目录，未存盘时落到临时目录；返回文件路径。</summary>
    Private Shared Function ExportFaceDiag(db As Database) As String
        Return ExportDt(_faceDiagDt, db, "3D面诊断.csv", True)
    End Function

    ''' <summary>诊断表数值列：Double → Decimal；NaN / 无穷 / 超 Decimal 范围按 0（几何退化时不抛异常）。</summary>
    Private Shared Function Dec(v As Double) As Decimal
        If Double.IsNaN(v) OrElse Double.IsInfinity(v) Then Return 0D
        If Math.Abs(v) > 7.9E28 Then Return 0D
        Return CDec(v)
    End Function

    ''' <summary>诊断表数值列导出时的小数位：翘曲/边长保留 4 位，坐标保留 3 位，面积保留 2 位（不补零）。</summary>
    Private Shared Function CsvFormatOf(colName As String) As String
        Select Case colName
            Case "翘曲(mm)", "边01", "边12", "边23", "边30", "对角02", "对角13"
                Return "0.0000"
            Case "投影面积(m²)", "空间面积(m²)"
                Return "0.##"
        End Select
        Return "0.000"
    End Function

    ''' <summary>
    ''' 任意诊断表另存 CSV（逐面诊断与逐片明细共用）：与图纸同目录，未存盘时落到临时目录。
    ''' fmtNumbers=True 时数值列按列名补小数位（表里存的是未格式化的 Decimal）。
    ''' </summary>
    Private Shared Function ExportDt(src As DataTable, db As Database, fileName As String,
                                     Optional fmtNumbers As Boolean = False) As String
        Dim dir As String = ""
        Try
            ' 图未存盘时 db.Filename 指向 ZWCAD 模板目录，会把诊断表写进程序目录；没有对应 dwg 文件就退回临时目录
            If Not String.IsNullOrEmpty(db.Filename) AndAlso IO.File.Exists(db.Filename) Then
                dir = IO.Path.GetDirectoryName(db.Filename)
            End If
        Catch
        End Try
        If String.IsNullOrEmpty(dir) OrElse Not IO.Directory.Exists(dir) Then dir = IO.Path.GetTempPath()
        Dim path As String = IO.Path.Combine(dir, fileName)
        Dim sb As New System.Text.StringBuilder()
        ' 逐列拼表头：这里必须走下标，DataColumn 与 ZwSoft.ZwCAD.DatabaseServices.DataColumn 同名，写类型会撞
        For c As Integer = 0 To src.Columns.Count - 1
            sb.Append(src.Columns(c).ColumnName & ",")
        Next
        sb.AppendLine()
        For Each row As System.Data.DataRow In src.Rows
            For c As Integer = 0 To src.Columns.Count - 1
                Dim v As Object = row(c)
                Dim s As String
                If v Is Nothing OrElse v Is DBNull.Value Then
                    s = ""
                ElseIf fmtNumbers AndAlso TypeOf v Is Decimal Then
                    s = CDec(v).ToString(CsvFormatOf(src.Columns(c).ColumnName),
                                         System.Globalization.CultureInfo.InvariantCulture)
                Else
                    s = v.ToString()
                End If
                sb.Append(s.Replace(",", " ") & ",")
            Next
            sb.AppendLine()
        Next
        Try
            IO.File.WriteAllText(path, sb.ToString(), New System.Text.UTF8Encoding(True))
            Return path
        Catch ex As Exception
            Return "写 CSV 失败（" & ex.Message & "），数据仍在 " & src.TableName
        End Try
    End Function

    ''' <summary>三角面三维面积（m²）。</summary>
    Friend Shared Function TriArea(a As Point3d, b As Point3d, c As Point3d) As Double
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim cx As Double = uy * vz - uz * vy
        Dim cy As Double = uz * vx - ux * vz
        Dim cz As Double = ux * vy - uy * vx
        Return Math.Sqrt(cx * cx + cy * cy + cz * cz) / 2.0
    End Function

    ''' <summary>
    ''' 外轮廓上的窄缝：两条边从一点拐进去又立刻出来，进出口相距 ≤0.6 m、两条边都比它长 3 倍以上。
    ''' 这种缝属于外轮廓的一部分（绕一圈能闭合），只查「内环」的空洞检查看不出它，
    ''' 但它就是图上肉眼能见到的那道缺口。返回每处缺口的平面面积，maxGap 回传最大进出口宽度。
    ''' </summary>
    Private Shared Function OutlineNotches(rings As List(Of List(Of Double())), ByRef maxGap As Double) As List(Of Double())
        Dim res As New List(Of Double())()
        maxGap = 0.0
        For Each rg As List(Of Double()) In rings
            Dim n As Integer = rg.Count
            If n < 4 Then Continue For
            For i As Integer = 0 To n - 1
                Dim p As Double() = rg((i - 1 + n) Mod n), c As Double() = rg(i), q As Double() = rg((i + 1) Mod n)
                Dim gap As Double = Math.Sqrt((q(0) - p(0)) * (q(0) - p(0)) + (q(1) - p(1)) * (q(1) - p(1)))
                If gap <= 0.001 OrElse gap > OUTLINE_GAP_MAX Then Continue For
                Dim l1 As Double = Math.Sqrt((c(0) - p(0)) * (c(0) - p(0)) + (c(1) - p(1)) * (c(1) - p(1)))
                Dim l2 As Double = Math.Sqrt((q(0) - c(0)) * (q(0) - c(0)) + (q(1) - c(1)) * (q(1) - c(1)))
                If Math.Min(l1, l2) < 3.0 * gap Then Continue For
                Dim a2 As Double = 0.5 * Math.Abs((c(0) - p(0)) * (q(1) - p(1)) - (q(0) - p(0)) * (c(1) - p(1)))
                If a2 < HOLE_MIN_AREA Then Continue For
                res.Add(New Double() {a2})
                maxGap = Math.Max(maxGap, gap)
            Next
        Next
        Return res
    End Function

    ''' <summary>
    ''' 3D 面 XY 投影的空洞检查（命令栏用）：设计面是连续曲面，正常不该有洞，
    ''' 有洞就报处数、合计面积与前几处位置。
    ''' </summary>
    Private Shared Function PlanHoleReport(holes As List(Of HoleInfo)) As String
        If holes.Count = 0 Then Return "XY 投影检查：无空洞。"
        Dim tot As Double = 0.0
        Dim where As String = ""
        For i As Integer = 0 To holes.Count - 1
            tot += holes(i).Area
            If i < 3 Then
                where &= vbLf & "    " & holes(i).Area.ToString("0.00") & " m²（中心 " &
                         holes(i).Cx.ToString("0.00") & "," & holes(i).Cy.ToString("0.00") &
                         "，边界 " & holes(i).Pts.Count & " 点、周长 " & holes(i).Perim().ToString("0.0") & " m）"
            End If
        Next
        Return "⚠ XY 投影有空洞 " & holes.Count & " 处、合计 " & tot.ToString("0.00") &
               " m²，边界已画在 " & FACE_HOLE_LAYER & " 层；最大 3 处：" & where
    End Function

    ''' <summary>投影覆盖格网：Cov=1 表示被面片覆盖，Ext=True 表示连到格网外（外部）。</summary>
    Private Class CoverGrid
        Public X0 As Double, Y0 As Double, Cell As Double
        Public Nx As Integer, Ny As Integer
        Public Cov As Byte()
        Public Ext As Boolean()
    End Class

    ''' <summary>
    ''' 把三角集合按 XY 投影铺成格网：扫描线填三角，再从格网四边泛洪标出外部。
    ''' 格网 0.3m，面很大时按倍数放大，把格数压在 600 万以内。
    ''' 空洞检测与边坡范围线共用这一张图，口径完全一致。
    ''' </summary>
    Private Shared Function BuildCoverGrid(tris As List(Of Point3d())) As CoverGrid
        If tris Is Nothing OrElse tris.Count = 0 Then Return Nothing
        Dim g As New CoverGrid()
        Dim x0 As Double = Double.MaxValue, y0 As Double = Double.MaxValue
        Dim x1 As Double = Double.MinValue, y1 As Double = Double.MinValue
        For Each t As Point3d() In tris
            For Each p As Point3d In t
                x0 = Math.Min(x0, p.X) : x1 = Math.Max(x1, p.X)
                y0 = Math.Min(y0, p.Y) : y1 = Math.Max(y1, p.Y)
            Next
        Next
        g.Cell = 0.3
        While (x1 - x0) / g.Cell * ((y1 - y0) / g.Cell) > 6.0E6
            g.Cell *= 2.0
        End While
        g.X0 = x0 : g.Y0 = y0
        g.Nx = CInt((x1 - x0) / g.Cell) + 3
        g.Ny = CInt((y1 - y0) / g.Cell) + 3
        g.Cov = New Byte(g.Nx * g.Ny - 1) {}
        g.Ext = New Boolean(g.Nx * g.Ny - 1) {}
        ' 扫描线填充：每片三角按行取边交点，填中间的 x 区间
        For Each t As Point3d() In tris
            Dim iyLo As Integer = Math.Max(0, CInt(Math.Floor((Math.Min(Math.Min(t(0).Y, t(1).Y), t(2).Y) - y0) / g.Cell)))
            Dim iyHi As Integer = Math.Min(g.Ny - 1, CInt(Math.Ceiling((Math.Max(Math.Max(t(0).Y, t(1).Y), t(2).Y) - y0) / g.Cell)))
            For iy As Integer = iyLo To iyHi
                Dim yy As Double = y0 + iy * g.Cell
                Dim lo As Double = Double.MaxValue, hi As Double = Double.MinValue
                For k As Integer = 0 To 2
                    Dim p As Point3d = t(k), q As Point3d = t((k + 1) Mod 3)
                    If Math.Abs(q.Y - p.Y) > 1.0E-9 AndAlso (p.Y - yy) * (q.Y - yy) <= 0.0 Then
                        Dim cx As Double = p.X + (q.X - p.X) * (yy - p.Y) / (q.Y - p.Y)
                        lo = Math.Min(lo, cx) : hi = Math.Max(hi, cx)
                    End If
                Next
                If hi < lo Then Continue For
                Dim ixLo As Integer = Math.Max(0, CInt(Math.Floor((lo - x0) / g.Cell)))
                Dim ixHi As Integer = Math.Min(g.Nx - 1, CInt(Math.Ceiling((hi - x0) / g.Cell)))
                For ix As Integer = ixLo To ixHi
                    g.Cov(iy * g.Nx + ix) = 1
                Next
            Next
        Next
        ' 四边泛洪：连到格网边界的空白都是外部
        Dim qu As New Queue(Of Integer)()
        Dim edge As New List(Of Integer)()
        For ix As Integer = 0 To g.Nx - 1
            edge.Add(ix) : edge.Add((g.Ny - 1) * g.Nx + ix)
        Next
        For iy As Integer = 0 To g.Ny - 1
            edge.Add(iy * g.Nx) : edge.Add(iy * g.Nx + g.Nx - 1)
        Next
        For Each idx As Integer In edge
            If g.Cov(idx) = 0 AndAlso Not g.Ext(idx) Then
                g.Ext(idx) = True : qu.Enqueue(idx)
            End If
        Next
        Flood(g.Cov, g.Ext, qu, g.Nx, g.Ny)
        Return g
    End Function

    ''' <summary>
    ''' 按三角边拓扑精确查洞：同一条边被两片面共用是内部边，只被一片面用到就是边界边；
    ''' 边界边按面的绕向首尾相接串成环，绕向与外轮廓相反的环就是洞。
    ''' 与面片大小无关，0.01 m² 的缝也查得出（格网法一格 0.3 m，缝比一格还小就整块被盖住）。
    ''' broken 回传串不成环的边界边条数，&gt;0 说明顶点没对上、结果不可信。
    ''' </summary>
    Private Shared Function ExactHoles(tris As List(Of Point3d()), ByRef broken As Integer) As List(Of HoleInfo)
        Dim res As New List(Of HoleInfo)()
        broken = 0
        If tris Is Nothing OrElse tris.Count = 0 Then Return res
        ' 顶点按 1 mm 取整做键：同一处顶点由不同面给出来也能认成同一个
        Dim ox As Double = Double.MaxValue, oy As Double = Double.MaxValue
        For Each t0 As Point3d() In tris
            For j As Integer = 0 To 2
                ox = Math.Min(ox, t0(j).X) : oy = Math.Min(oy, t0(j).Y)
            Next
        Next
        Dim vno As New Dictionary(Of Long, Integer)()
        Dim vpt As New List(Of Point2d)()
        Dim use As New Dictionary(Of Long, Integer)()          ' 无向边 → 被几片面用到
        Dim dir As New Dictionary(Of Long, Long)()             ' 无向边 → 其中一片面给的有向写法
        For Each t As Point3d() In tris
            Dim k(2) As Integer
            For j As Integer = 0 To 2
                Dim key As Long = VertexKey(t(j), ox, oy)
                Dim idx As Integer = -1
                If Not vno.TryGetValue(key, idx) Then
                    idx = vpt.Count : vno(key) = idx : vpt.Add(New Point2d(t(j).X, t(j).Y))
                End If
                k(j) = idx
            Next
            For j As Integer = 0 To 2
                Dim a As Integer = k(j), b As Integer = k((j + 1) Mod 3)
                If a = b Then Continue For
                Dim ek As Long = EdgeKey(a, b)
                Dim n As Integer = 0
                use.TryGetValue(ek, n) : use(ek) = n + 1
                If n = 0 Then dir(ek) = (CLng(a) << 32) Or (CLng(b) And &HFFFFFFFFL)
            Next
        Next
        ' 边界边建有向表：起点顶点号 → 终点顶点号（凹角处一个起点可有多条）
        Dim nexts As New Dictionary(Of Integer, List(Of Integer))()
        For Each kv As KeyValuePair(Of Long, Integer) In use
            If kv.Value <> 1 Then Continue For
            Dim d As Long = dir(kv.Key)
            Dim a As Integer = CInt(d >> 32), b As Integer = CInt(d And &HFFFFFFFFL)
            Dim lst As List(Of Integer) = Nothing
            If Not nexts.TryGetValue(a, lst) Then lst = New List(Of Integer)() : nexts(a) = lst
            lst.Add(b)
        Next
        ' 串环：从任一未用的边界边出发跟到底，回到起点就是闭合环
        While nexts.Count > 0
            Dim start As Integer = nexts.Keys.First()
            Dim cur As Integer = start
            Dim ring As New List(Of Integer)()
            Do
                Dim outs As List(Of Integer) = Nothing
                If Not nexts.TryGetValue(cur, outs) Then Exit Do
                Dim nxt As Integer = outs(0)
                outs.RemoveAt(0)
                If outs.Count = 0 Then nexts.Remove(cur)
                ring.Add(cur)
                cur = nxt
            Loop While cur <> start AndAlso nexts.ContainsKey(cur)
            If ring.Count < 3 OrElse cur <> start Then
                broken += Math.Max(1, ring.Count - 1)
                Continue While
            End If
            Dim area As Double = 0.0, cx As Double = 0.0, cy As Double = 0.0
            For j As Integer = 0 To ring.Count - 1
                Dim a2 As Point2d = vpt(ring(j)), b2 As Point2d = vpt(ring((j + 1) Mod ring.Count))
                area += a2.X * b2.Y - b2.X * a2.Y
                cx += a2.X : cy += a2.Y
            Next
            area *= 0.5
            If Math.Abs(area) < HOLE_MIN_AREA Then Continue While
            Dim h As New HoleInfo()
            h.Area = Math.Abs(area)
            h.Cx = cx / ring.Count : h.Cy = cy / ring.Count
            h.Sign = If(area < 0.0, -1, 1)
            For Each v As Integer In ring
                h.Pts.Add(New Double() {vpt(v).X, vpt(v).Y})
            Next
            res.Add(h)
        End While
        ' 最大那块是外轮廓，绕向与它相反的才是洞（面片绕向一致时外轮廓与洞必然反向）
        If res.Count = 0 Then Return res
        Dim outer As HoleInfo = res(0)
        For Each h As HoleInfo In res
            If h.Area > outer.Area Then outer = h
        Next
        Dim keep As New List(Of HoleInfo)()
        For Each h As HoleInfo In res
            If h.Sign <> outer.Sign Then keep.Add(h)
        Next
        keep.Sort(Function(u As HoleInfo, v As HoleInfo) v.Area.CompareTo(u.Area))
        Return keep
    End Function

    ''' <summary>顶点按 1 mm 取整合成键：先减掉数据左下角，免得大坐标乘 1000 后溢出 32 位。</summary>
    Private Shared Function VertexKey(p As Point3d, ox As Double, oy As Double) As Long
        Dim ix As Long = CLng(Math.Round((p.X - ox) * 1000.0))
        Dim iy As Long = CLng(Math.Round((p.Y - oy) * 1000.0))
        Return (ix << 32) Xor (iy And &HFFFFFFFFL)
    End Function

    ''' <summary>无向边键：小号在前。</summary>
    Private Shared Function EdgeKey(a As Integer, b As Integer) As Long
        If a > b Then Dim t As Integer = a : a = b : b = t
        Return (CLng(a) << 32) Or (CLng(b) And &HFFFFFFFFL)
    End Function

    ''' <summary>
    ''' 三角集合 XY 投影的内部空洞：先按边拓扑精确查（ExactHoles，能抓到比格还小的缝），
    ''' 拓扑串不成环时才退回格网法（BuildCoverGrid + 泛洪，面外轮廓的豁口不算洞）。
    ''' 返回按面积从大到小排序的空洞表。
    ''' </summary>
    Private Shared Function PlanHoles(tris As List(Of Point3d())) As List(Of HoleInfo)
        Dim res As New List(Of HoleInfo)()
        Dim broken As Integer = 0
        res = ExactHoles(tris, broken)
        ' 拓扑查洞是精确的：图上顶点都能对上（broken=0，或已查出洞）就以它为准；
        ' 只有网格真有缝、串不成环时才退回格网法兜底
        If res.Count > 0 OrElse broken = 0 Then Return res
        res.Clear()
        Dim g As CoverGrid = BuildCoverGrid(tris)
        If g Is Nothing Then Return res
        ' 剩下的空白按连通块汇总（Ext 这里兼作已访问标记）
        For iy As Integer = 1 To g.Ny - 2
            For ix As Integer = 1 To g.Nx - 2
                Dim idx As Integer = iy * g.Nx + ix
                If g.Cov(idx) <> 0 OrElse g.Ext(idx) Then Continue For
                Dim cells As New List(Of Integer)()
                Dim q2 As New Queue(Of Integer)()
                g.Ext(idx) = True : q2.Enqueue(idx)
                Dim cnt As Integer = 0, sx As Long = 0, sy As Long = 0
                While q2.Count > 0
                    Dim cur As Integer = q2.Dequeue()
                    cells.Add(cur)
                    Dim cx2 As Integer = cur Mod g.Nx, cy2 As Integer = cur \ g.Nx
                    cnt += 1 : sx += cx2 : sy += cy2
                    For d As Integer = 0 To 3
                        Dim jx As Integer = cx2 + If(d = 0, 1, If(d = 1, -1, 0))
                        Dim jy As Integer = cy2 + If(d = 2, 1, If(d = 3, -1, 0))
                        If jx < 0 OrElse jx >= g.Nx OrElse jy < 0 OrElse jy >= g.Ny Then Continue For
                        Dim j As Integer = jy * g.Nx + jx
                        If g.Cov(j) = 0 AndAlso Not g.Ext(j) Then
                            g.Ext(j) = True : q2.Enqueue(j)
                        End If
                    Next
                End While
                Dim h As New HoleInfo()
                h.Area = cnt * g.Cell * g.Cell
                h.Cx = g.X0 + sx / cnt * g.Cell
                h.Cy = g.Y0 + sy / cnt * g.Cell
                h.Pts = HoleRing(cells, g.Nx, g.X0, g.Y0, g.Cell)
                res.Add(h)
            Next
        Next
        res.Sort(Function(u As HoleInfo, v As HoleInfo) v.Area.CompareTo(u.Area))
        Return res
    End Function

    ''' <summary>
    ''' 从覆盖图里取边界环：holeSide=False 取外轮廓（外侧格连到外部），
    ''' holeSide=True 取内部空洞的边界（外侧格是洞）。返回若干条闭合折线（世界坐标）。
    ''' </summary>
    Private Shared Function GridRings(g As CoverGrid, holeSide As Boolean) As List(Of List(Of Double()))
        Dim res As New List(Of List(Of Double()))()
        If g Is Nothing Then Return res
        Dim nexts As New Dictionary(Of Long, List(Of Long))()
        For iy As Integer = 0 To g.Ny - 1
            For ix As Integer = 0 To g.Nx - 1
                If g.Cov(iy * g.Nx + ix) = 0 Then Continue For
                If GridSide(g, ix, iy - 1, holeSide) Then AddSeg(nexts, ix, iy, ix + 1, iy)
                If GridSide(g, ix + 1, iy, holeSide) Then AddSeg(nexts, ix + 1, iy, ix + 1, iy + 1)
                If GridSide(g, ix, iy + 1, holeSide) Then AddSeg(nexts, ix + 1, iy + 1, ix, iy + 1)
                If GridSide(g, ix - 1, iy, holeSide) Then AddSeg(nexts, ix, iy + 1, ix, iy)
            Next
        Next
        ' 边表串成若干闭合环（多块时逐个串）
        While nexts.Count > 0
            Dim start As Long = nexts.Keys.First()
            Dim cur As Long = start
            Dim ring As New List(Of Double())()
            Do
                Dim outs As List(Of Long) = Nothing
                If Not nexts.TryGetValue(cur, outs) Then Exit Do
                Dim nxt As Long = outs(0)
                outs.RemoveAt(0)
                If outs.Count = 0 Then nexts.Remove(cur)
                ring.Add(New Double() {g.X0 + (cur \ 10000000L) * g.Cell, g.Y0 + (cur Mod 10000000L) * g.Cell})
                cur = nxt
            Loop While cur <> start AndAlso nexts.Count > 0
            AlignRingCorner(ring, g.Cell)
            Dim out As List(Of Double()) = Simplify(ring, g.Cell * 1.5)
            If out.Count > 3 AndAlso
               Math.Abs(out(0)(0) - out(out.Count - 1)(0)) <= g.Cell * 1.5 AndAlso
               Math.Abs(out(0)(1) - out(out.Count - 1)(1)) <= g.Cell * 1.5 Then
                out.RemoveAt(out.Count - 1)
            End If
            If out.Count >= 3 Then res.Add(out)
        End While
        Return res
    End Function

    ''' <summary>
    ''' 把闭合环的起点旋到第一个拐角上：串环的起点落在某条格边中间时，
    ''' 抽稀会把这个角连同后面一小段一起削平（实测 8×8 的洞少 4 m²），旋到拐角就不会。
    ''' </summary>
    Private Shared Sub AlignRingCorner(ring As List(Of Double()), cell As Double)
        Dim n As Integer = ring.Count
        If n < 4 Then Return
        For k As Integer = 0 To n - 1
            Dim p As Double() = ring((k + n - 1) Mod n), c As Double() = ring(k), q As Double() = ring((k + 1) Mod n)
            If Math.Abs((c(0) - p(0)) - (q(0) - c(0))) > cell * 0.5 OrElse
               Math.Abs((c(1) - p(1)) - (q(1) - c(1))) > cell * 0.5 Then
                If k = 0 Then Return
                Dim rot As New List(Of Double())()
                For m As Integer = 0 To n - 1
                    rot.Add(ring((k + m) Mod n))
                Next
                ring.Clear()
                ring.AddRange(rot)
                Return
            End If
        Next
    End Sub

    ''' <summary>格点 (ix,iy) 是不是指定那一侧的边界：落在格网内、未被覆盖、且内外属性相符。</summary>
    Private Shared Function GridSide(g As CoverGrid, ix As Integer, iy As Integer, holeSide As Boolean) As Boolean
        If ix < 0 OrElse iy < 0 OrElse ix >= g.Nx OrElse iy >= g.Ny Then Return False
        Dim k As Integer = iy * g.Nx + ix
        If g.Cov(k) <> 0 Then Return False
        Return g.Ext(k) = Not holeSide
    End Function

    ''' <summary>闭合折线围出的面积（鞋带公式，m²）。</summary>
    Private Shared Function RingArea(pts As List(Of Double())) As Double
        Dim s As Double = 0.0
        For k As Integer = 0 To pts.Count - 1
            Dim a As Double() = pts(k), b As Double() = pts((k + 1) Mod pts.Count)
            s += a(0) * b(1) - b(0) * a(1)
        Next
        Return Math.Abs(s) / 2.0
    End Function

    ''' <summary>带符号面积：逆时针为正（外环），顺时针为负（空洞）。</summary>
    Private Shared Function RingSignedArea(pts As List(Of Double())) As Double
        Dim s As Double = 0.0
        For k As Integer = 0 To pts.Count - 1
            Dim a As Double() = pts(k), b As Double() = pts((k + 1) Mod pts.Count)
            s += a(0) * b(1) - b(0) * a(1)
        Next
        Return s / 2.0
    End Function

    ''' <summary>
    ''' 三角网的真实边界环（不经栅格）：同一条边被两片共用即内部边——正反各出现一次，
    ''' 落单的有向边就是边界，按顶点串成闭合环。
    ''' 顶点按 1 mm 量化配对，所以轮廓就是三角网本身的折线，没有 0.3 m 格距带来的锯齿与半格外扩。
    ''' 接缝（顶点出度/入度不为 1 处）用首尾直接相连闭合，最大缺口经 ByRef 回报，供命令栏提示哪里没接上。
    ''' </summary>
    Private Shared Function ExactBoundaryRings(tris As List(Of Point3d()), ByRef gapMax As Double) As List(Of List(Of Double()))
        gapMax = 0.0
        Dim res As New List(Of List(Of Double()))()
        Const Q As Double = 1.0E-3
        Dim idxOf As New Dictionary(Of String, Integer)()
        Dim vx As New List(Of Double)(), vy As New List(Of Double)()
        Dim vertIdx As Func(Of Point3d, Integer) =
            Function(p As Point3d) As Integer
                Dim k As String = CLng(Math.Round(p.X / Q)).ToString() & "," & CLng(Math.Round(p.Y / Q)).ToString()
                Dim i As Integer
                If idxOf.TryGetValue(k, i) Then Return i
                i = vx.Count : idxOf(k) = i : vx.Add(p.X) : vy.Add(p.Y)
                Return i
            End Function
        Dim edgeCnt As New Dictionary(Of String, Integer)()
        For Each t As Point3d() In tris
            Dim ia As Integer = vertIdx(t(0)), ib As Integer = vertIdx(t(1)), ic As Integer = vertIdx(t(2))
            Dim e As String() = {ia.ToString() & ">" & ib.ToString(), ib.ToString() & ">" & ic.ToString(),
                                 ic.ToString() & ">" & ia.ToString()}
            For Each s As String In e
                Dim n As Integer = 0
                edgeCnt(s) = If(edgeCnt.TryGetValue(s, n), n + 1, 1)
            Next
        Next
        ' 落单的有向边 = 边界；同时记每点的出边（接缝处可能两条，按未用过的取一条）
        Dim outAdj As New Dictionary(Of Integer, List(Of Integer))()
        Dim used As New HashSet(Of String)()
        For Each kv As KeyValuePair(Of String, Integer) In edgeCnt
            Dim ab As String() = kv.Key.Split(">"c)
            Dim a As Integer = CInt(ab(0)), b As Integer = CInt(ab(1))
            If edgeCnt.ContainsKey(b.ToString() & ">" & a.ToString()) Then Continue For
            Dim lst As List(Of Integer) = Nothing
            If Not outAdj.TryGetValue(a, lst) Then
                lst = New List(Of Integer)()
                outAdj(a) = lst
            End If
            lst.Add(b)
        Next
        ' 逐环串起来：出边用完即止；回到起点就是闭合环，回不到说明该处接缝没接上，首尾直接相连
        For Each st As Integer In outAdj.Keys.ToList()
            Dim ring As New List(Of Integer)()
            Dim cur As Integer = st
            Do
                Dim cand As List(Of Integer) = Nothing
                If Not outAdj.TryGetValue(cur, cand) Then Exit Do
                Dim nxt As Integer = -1
                For Each c As Integer In cand
                    If Not used.Contains(cur.ToString() & ">" & c.ToString()) Then nxt = c : Exit For
                Next
                If nxt < 0 Then Exit Do
                used.Add(cur.ToString() & ">" & nxt.ToString())
                ring.Add(cur)
                cur = nxt
                If cur = st Then Exit Do
            Loop
            If ring.Count < 3 Then Continue For
            Dim gap As Double = Math.Sqrt((vx(cur) - vx(st)) ^ 2 + (vy(cur) - vy(st)) ^ 2)
            If gap > 0.0 Then gapMax = Math.Max(gapMax, gap)
            Dim pts As New List(Of Double())()
            For Each i As Integer In ring
                pts.Add(New Double() {vx(i), vy(i)})
            Next
            res.Add(pts)
        Next
        ' 环按面积从大到小，外环在前
        res.Sort(Function(u As List(Of Double()), v As List(Of Double()))
                     Return Math.Abs(RingSignedArea(v)).CompareTo(Math.Abs(RingSignedArea(u)))
                 End Function)
        Return res
    End Function

    ''' <summary>点是否在闭合折线内（奇偶射线法）。</summary>
    Private Shared Function PointInRing(p As Double(), ring As List(Of Double())) As Boolean
        Dim inside As Boolean = False
        Dim n As Integer = ring.Count
        For i As Integer = 0 To n - 1
            Dim a As Double() = ring(i), b As Double() = ring((i + 1) Mod n)
            If (a(1) > p(1)) <> (b(1) > p(1)) Then
                Dim x As Double = a(0) + (p(1) - a(1)) * (b(0) - a(0)) / (b(1) - a(1))
                If p(0) < x Then inside = Not inside
            End If
        Next
        Return inside
    End Function

    ''' <summary>
    ''' 环分内外：被更大环包住的算空洞，其余算外轮廓。
    ''' 挖方与填方两组面的三角绕向相反，不能靠环的正负号分，只能靠包含关系。
    ''' </summary>
    Private Shared Sub ClassifyRings(rings As List(Of List(Of Double())),
                                     outer As List(Of List(Of Double())), holes As List(Of List(Of Double())))
        For i As Integer = 0 To rings.Count - 1
            Dim ai As Double = Math.Abs(RingSignedArea(rings(i)))
            Dim host As Integer = -1
            For j As Integer = 0 To rings.Count - 1
                If i = j OrElse Math.Abs(RingSignedArea(rings(j))) <= ai Then Continue For
                If Not PointInRing(rings(i)(0), rings(j)) Then Continue For
                If host < 0 OrElse Math.Abs(RingSignedArea(rings(j))) < Math.Abs(RingSignedArea(rings(host))) Then host = j
            Next
            If host < 0 Then outer.Add(rings(i)) Else holes.Add(rings(i))
        Next
    End Sub

    ''' <summary>
    ''' 图上本工具箱 3D 面（认对象类型，不认图层名）的 XY 投影边界：外轮廓与空洞分列，gapMax 回传三角网接缝最大缺口。
    ''' 范围线（wfbnd）与平面布置图（wfplan）共用；一个面都没有时返回 False。
    ''' </summary>
    Private Shared Function BoundaryRings(db As Database,
                                          ByRef outer As List(Of List(Of Double())),
                                          ByRef holes As List(Of List(Of Double())),
                                          ByRef gapMax As Double) As Boolean
        Dim tris As New List(Of Point3d())()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim f As Face = TryCast(tr.GetObject(id, OpenMode.ForRead), Face)
                If f Is Nothing Then Continue For
                Dim off As Integer = 0
                If FaceValsOf(f, off) Is Nothing Then Continue For
                Dim v0 As Point3d = f.GetVertexAt(0), v1 As Point3d = f.GetVertexAt(1)
                Dim v2 As Point3d = f.GetVertexAt(2), v3 As Point3d = f.GetVertexAt(3)
                tris.Add(New Point3d() {v0, v1, v2})
                If Dist3d(v3, v2) > FACE_DUP_TOL Then tris.Add(New Point3d() {v0, v2, v3})
            Next
            tr.Commit()
        End Using
        If tris.Count = 0 Then Return False
        Dim gap As Double = 0.0
        ClassifyRings(ExactBoundaryRings(tris, gap), outer, holes)
        gapMax = gap
        ' 轴侧改成沿设计纵线走：3D 面的轴侧边界是逐条射线头连出来的折线，棱线/截断点处还会向内塌几米，
        ' 画出来沿纵线是一排锯齿。范围线本该是「设计纵线 + 坡口线 + 两端封口」一个闭合多边形。
        Dim axis As List(Of Point2d) = ReadAxisChain(db)
        _bndAxisFound = axis.Count >= 2 : _bndSnapNo = 0
        If _bndAxisFound Then
            For k As Integer = 0 To outer.Count - 1
                Dim rg As List(Of Double()) = SnapRingToAxis(outer(k), axis)
                If rg IsNot outer(k) Then _bndSnapNo += 1
                outer(k) = rg
            Next
        End If
        Return True
    End Function

    ''' <summary>本轮范围线是否找到设计纵线、有几条外轮廓的轴侧换成了沿纵线的折线（供命令栏回显）。</summary>
    Private Shared _bndAxisFound As Boolean = False
    Private Shared _bndSnapNo As Integer = 0

    ''' <summary>
    ''' 图上的设计纵线（KIND_AXIS）按折点顺序接成一条 XY 链；没有则返回空表。
    ''' 只认真正的设计纵线（带「设计纵线」属性或就在设计纵线图层上）；坡顶线与旧版设计纵线已废弃，
    ''' LineKindOf 不再认它们，免得几条线混着串成来回折的链、轴侧不贴纵线。
    ''' 同一段线被导入两次（首末点重合）只留一条。
    ''' </summary>
    Private Shared Function ReadAxisChain(db As Database) As List(Of Point2d)
        Dim segs As New List(Of List(Of Point3d))()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing OrElse LineKindOf(ent) <> KIND_AXIS Then Continue For
                Dim pts As List(Of Point3d) = AxisPtsOf(tr, ent)
                If pts Is Nothing OrElse pts.Count < 2 Then Continue For
                If Not HasAxisSeg(segs, pts) Then segs.Add(pts)
            Next
            tr.Commit()
        End Using
        Dim res As New List(Of Point2d)()
        For Each p As Point3d In MergeAxis(segs)
            res.Add(New Point2d(p.X, p.Y))
        Next
        _bndAxisPts = res
        Return res
    End Function

    ''' <summary>本轮范围线用的纵线链（ReadAxisChain 顺手存下），供贴合率回显用。</summary>
    Private Shared _bndAxisPts As List(Of Point2d) = Nothing

    ''' <summary>设计纵线的平面节点（三维多段线 / 轻量多段线都认）。</summary>
    Private Shared Function AxisPtsOf(tr As Transaction, ent As Entity) As List(Of Point3d)
        Dim pts As New List(Of Point3d)()
        Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
        If p3 IsNot Nothing Then
            For Each vid As ObjectId In p3
                pts.Add(DirectCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
            Next
            Return pts
        End If
        Dim lw As Polyline = TryCast(ent, Polyline)
        If lw IsNot Nothing Then
            For i As Integer = 0 To lw.NumberOfVertices - 1
                pts.Add(lw.GetPoint3dAt(i))
            Next
        End If
        Return pts
    End Function

    ''' <summary>列表里是否已有同一条纵线（首末点都在容差内，正反都算）。</summary>
    Private Shared Function HasAxisSeg(segs As List(Of List(Of Point3d)), pts As List(Of Point3d)) As Boolean
        Dim a As Point3d = pts(0), b As Point3d = pts(pts.Count - 1)
        For Each s As List(Of Point3d) In segs
            Dim a2 As Point3d = s(0), b2 As Point3d = s(s.Count - 1)
            If (PlanDist(a, a2) <= AXIS_DUP_TOL AndAlso PlanDist(b, b2) <= AXIS_DUP_TOL) OrElse
               (PlanDist(a, b2) <= AXIS_DUP_TOL AndAlso PlanDist(b, a2) <= AXIS_DUP_TOL) Then Return True
        Next
        Return False
    End Function

    ''' <summary>同一条纵线重复入列的判定容差(m)。</summary>
    Private Const AXIS_DUP_TOL As Double = 0.05

    ''' <summary>轴侧贴纵线容差(m)与回显文本：纵线链有多少点/多长、范围线有多少米真的压在纵线上。
    ''' 轴侧缺失时「贴着」只有 0 m，一眼能看出是没换成纵线还是换了但位置不对。</summary>
    Private Const AXIS_HUG_TOL As Double = 0.05
    Private Shared Function AxisHugText(ringList As List(Of List(Of Double()))) As String
        Dim axis As List(Of Point2d) = _bndAxisPts
        If axis Is Nothing OrElse axis.Count < 2 Then Return ""
        Dim axisLen As Double = 0.0
        For k As Integer = 0 To axis.Count - 2
            axisLen += Math.Sqrt((axis(k + 1).X - axis(k).X) ^ 2 + (axis(k + 1).Y - axis(k).Y) ^ 2)
        Next
        Dim near As Double = 0.0, tot As Double = 0.0
        For Each rg As List(Of Double()) In ringList
            For k As Integer = 0 To rg.Count - 1
                Dim a As Double() = rg(k), b As Double() = rg((k + 1) Mod rg.Count)
                Dim len As Double = Math.Sqrt((b(0) - a(0)) ^ 2 + (b(1) - a(1)) ^ 2)
                If len <= 1.0E-9 Then Continue For
                Dim p As Double = 0.0, d As Double = 0.0, p2 As Double = 0.0, d2 As Double = 0.0
                NearestOnPoly(axis, a(0), a(1), p, d)
                NearestOnPoly(axis, b(0), b(1), p2, d2)
                tot += len
                If d <= AXIS_HUG_TOL AndAlso d2 <= AXIS_HUG_TOL Then near += len
            Next
        Next
        Return "纵线链 " & axis.Count & " 点、" & axisLen.ToString("0.0") & " m；轴侧贴纵线 " &
               near.ToString("0.0") & " m（范围线周长 " & tot.ToString("0.0") & " m）"
    End Function

    ''' <summary>点 (x,y) 到折线的最近点：回传沿折线的累计长度参数与垂距。</summary>
    Private Shared Sub NearestOnPoly(axis As List(Of Point2d), x As Double, y As Double,
                                     ByRef param As Double, ByRef dist As Double)
        param = 0.0 : dist = Double.MaxValue
        Dim acc As Double = 0.0
        For k As Integer = 0 To axis.Count - 2
            Dim a As Point2d = axis(k), b As Point2d = axis(k + 1)
            Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len <= 1.0E-9 Then Continue For
            Dim t As Double = ((x - a.X) * dx + (y - a.Y) * dy) / (len * len)
            t = Math.Max(0.0, Math.Min(1.0, t))
            Dim d As Double = Math.Sqrt((x - a.X - dx * t) ^ 2 + (y - a.Y - dy * t) ^ 2)
            If d < dist Then dist = d : param = acc + len * t
            acc += len
        Next
    End Sub

    ''' <summary>折线上参数 s 处的点。</summary>
    Private Shared Function PointAtParam(axis As List(Of Point2d), s As Double) As Point2d
        Dim acc As Double = 0.0
        For k As Integer = 0 To axis.Count - 2
            Dim a As Point2d = axis(k), b As Point2d = axis(k + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= 1.0E-9 Then Continue For
            If s <= acc + len + 1.0E-9 Then
                Dim t As Double = Math.Max(0.0, Math.Min(1.0, (s - acc) / len))
                Return New Point2d(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t)
            End If
            acc += len
        Next
        Return axis(axis.Count - 1)
    End Function

    ''' <summary>折线上 s0 与 s1 之间的点（含两端、带上中间折点）；s1&lt;s0 时返回同一条、方向反过来。</summary>
    Private Shared Function PolyBetween(axis As List(Of Point2d), s0 As Double, s1 As Double) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        Dim lo As Double = Math.Min(s0, s1), hi As Double = Math.Max(s0, s1)
        res.Add(PointAtParam(axis, lo))
        Dim acc As Double = 0.0
        For k As Integer = 0 To axis.Count - 2
            Dim a As Point2d = axis(k), b As Point2d = axis(k + 1)
            acc += Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If acc > lo + 1.0E-6 AndAlso acc < hi - 1.0E-6 Then res.Add(b)
        Next
        res.Add(PointAtParam(axis, hi))
        If s1 < s0 Then res.Reverse()
        Return res
    End Function

    ''' <summary>
    ''' 把范围线贴纵线的那一侧换成沿设计纵线走的折线。
    ''' 容差不写死（坡脚离纵线有路基半宽+边沟，写死 3m 会一点都吸不上）：先量环上每个顶点到
    ''' 纵线的垂距，对垂距做一维二分（近侧/远侧两类），取最长的一段连续「近侧」顶点，
    ''' 用纵线在首末投影之间的折线替换，接上坡口线与两端封口就是闭合多边形。
    ''' </summary>
    Private Shared Function SnapRingToAxis(ring As List(Of Double()), axis As List(Of Point2d)) As List(Of Double())
        Dim n As Integer = If(ring Is Nothing, 0, ring.Count)
        If axis Is Nothing OrElse axis.Count < 2 OrElse n < 8 Then Return ring
        Dim prm(n - 1) As Double, near(n - 1) As Boolean, dist(n - 1) As Double
        Dim dmin As Double = Double.MaxValue, dmax As Double = 0.0
        For k As Integer = 0 To n - 1
            NearestOnPoly(axis, ring(k)(0), ring(k)(1), prm(k), dist(k))
            dmin = Math.Min(dmin, dist(k)) : dmax = Math.Max(dmax, dist(k))
        Next
        ' 整条环都贴着纵线：没什么可换的
        If dmax - dmin < 1.0 Then Return ring
        ' 垂距一维二分：近侧（坡脚线这一带）与远侧（坡口线）分开，阈值取两类中心的均值
        Dim thr As Double = (dmin + dmax) / 2
        For it As Integer = 1 To 10
            Dim c0 As Double = 0.0, s0 As Double = 0.0, c1 As Double = 0.0, s1 As Double = 0.0
            For k As Integer = 0 To n - 1
                If dist(k) <= thr Then s0 += dist(k) : c0 += 1 Else s1 += dist(k) : c1 += 1
            Next
            If c0 = 0.0 OrElse c1 = 0.0 Then Exit For
            thr = (s0 / c0 + s1 / c1) / 2
        Next
        For k As Integer = 0 To n - 1
            near(k) = dist(k) <= thr
        Next
        ' 环上最长的连续贴纵线段（只从段首起数，允许跨首尾）。门槛只要求「够划一段」：
        ' 原来还要求至少占环顶点数 1/10，坡口线细密时（一个环几百个点、轴侧只几十个点）会一句话都不换，
        ' 轴侧就留在面片边界的锯齿上，看着就是不贴纵线。
        Dim start As Integer = -1, bestLen As Integer = 0
        For k As Integer = 0 To n - 1
            If Not near(k) OrElse near((k + n - 1) Mod n) Then Continue For
            Dim len As Integer = 0
            While len < n AndAlso near((k + len) Mod n)
                len += 1
            End While
            If len > bestLen Then bestLen = len : start = k
        Next
        If start < 0 OrElse bestLen >= n OrElse bestLen < 3 Then Return ring
        Dim rot As New List(Of Double())(n), prm2 As New List(Of Double)(n)
        For k As Integer = 0 To n - 1
            rot.Add(ring((start + k) Mod n)) : prm2.Add(prm((start + k) Mod n))
        Next
        Dim axisPts As List(Of Point2d) = PolyBetween(axis, prm2(0), prm2(bestLen - 1))
        ' PolyBetween 自带方向：给的就是 prm2(0)→prm2(最后) 这一段，与环的走向一致，不要再倒
        Dim out As New List(Of Double())(n)
        For Each p As Point2d In axisPts
            out.Add(New Double() {p.X, p.Y})
        Next
        For k As Integer = bestLen To n - 1
            out.Add(rot(k))
        Next
        Dim clean As List(Of Double()) = CleanRing(out)
        Return If(clean.Count >= 3, clean, ring)
    End Function

    ''' <summary>闭合环去重：相邻重合点去掉、首末重合的末点去掉（闭合多段线不能有重合首末点）。</summary>
    Private Shared Function CleanRing(pts As List(Of Double())) As List(Of Double())
        Dim res As New List(Of Double())()
        For Each p As Double() In pts
            If res.Count > 0 AndAlso Math.Abs(res(res.Count - 1)(0) - p(0)) < 1.0E-6 AndAlso
               Math.Abs(res(res.Count - 1)(1) - p(1)) < 1.0E-6 Then Continue For
            res.Add(p)
        Next
        If res.Count > 1 AndAlso Math.Abs(res(0)(0) - res(res.Count - 1)(0)) < 1.0E-6 AndAlso
           Math.Abs(res(0)(1) - res(res.Count - 1)(1)) < 1.0E-6 Then res.RemoveAt(res.Count - 1)
        Return res
    End Function

    ''' <summary>
    ''' 边坡范围线按「坡口线 + 设计纵线」围合，一条边坡一个闭合多边形：
    '''   坡口线 = 该边坡逐条射线回填出来的外边界（对象类型「坡口线」，同边坡的各分段按分段编号首尾串齐）；
    '''   轴侧 = 坡口线两端在纵线上的投影之间那一段（即 dt_group 的起止桩号），沿纵线走，不再用面片边界；
    '''   两端直接封口，闭合多边形自然成立。
    ''' 坡口线本身就是坡面与地面的交线，比 3D 面 XY 投影边界干净：凸点/凹点处不会向内塌成锯齿。
    ''' 读不到坡口线或纵线时返回 False，调用方退回 3D 面投影边界。
    ''' </summary>
    Private Shared Function ToeBoundaryRings(db As Database, rings As List(Of List(Of Double()))) As Boolean
        Dim axis As List(Of Point2d) = ReadAxisChain(db)
        If axis.Count < 2 Then Return False
        Dim byGroup As New Dictionary(Of Integer, List(Of KeyValuePair(Of Integer, List(Of Point2d))))()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing OrElse LineKindOf(ent) <> KIND_TOE Then Continue For
                ' 坡口线属性：对象类型 / 坡口线id / 边坡编号 / 边坡类型 / 分段编号
                Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, CUT_XDATA_APP)
                If vals Is Nothing OrElse vals.Count < 5 Then Continue For
                Dim pts As List(Of Point2d) = PlanPtsOf(tr, ent)
                If pts Is Nothing OrElse pts.Count < 2 Then Continue For
                Dim gno As Integer = CInt(vals(2).Value)
                Dim lst As List(Of KeyValuePair(Of Integer, List(Of Point2d))) = Nothing
                If Not byGroup.TryGetValue(gno, lst) Then
                    lst = New List(Of KeyValuePair(Of Integer, List(Of Point2d)))()
                    byGroup(gno) = lst
                End If
                lst.Add(New KeyValuePair(Of Integer, List(Of Point2d))(CInt(vals(4).Value), pts))
            Next
            tr.Commit()
        End Using
        If byGroup.Count = 0 Then Return False
        For Each kv As KeyValuePair(Of Integer, List(Of KeyValuePair(Of Integer, List(Of Point2d)))) In byGroup
            Dim toe As List(Of Point2d) = ChainToe(kv.Value)
            If toe Is Nothing OrElse toe.Count < 2 Then Continue For
            Dim s0 As Double = 0.0, s1 As Double = 0.0, d As Double = 0.0
            NearestOnPoly(axis, toe(0).X, toe(0).Y, s0, d)
            NearestOnPoly(axis, toe(toe.Count - 1).X, toe(toe.Count - 1).Y, s1, d)
            If Math.Abs(s1 - s0) <= 1.0 Then Continue For
            ' 纵线那一段按 s0 → s1 给点（PolyBetween 带方向），坡口线就从大头（s1 端）接回 s0 端
            Dim ring As New List(Of Double())()
            For Each p As Point2d In PolyBetween(axis, s0, s1)
                ring.Add(New Double() {p.X, p.Y})
            Next
            For k As Integer = toe.Count - 1 To 0 Step -1
                ring.Add(New Double() {toe(k).X, toe(k).Y})
            Next
            Dim clean As List(Of Double()) = CleanRing(ring)
            If clean.Count >= 3 Then rings.Add(clean)
        Next
        Return rings.Count > 0
    End Function

    ''' <summary>同一边坡的各段坡口线按分段编号排序后首尾相接成一条（接哪头取决于离已串链尾的远近）。</summary>
    Private Shared Function ChainToe(segs As List(Of KeyValuePair(Of Integer, List(Of Point2d)))) As List(Of Point2d)
        If segs Is Nothing OrElse segs.Count = 0 Then Return Nothing
        segs.Sort(Function(a, b) a.Key.CompareTo(b.Key))
        Dim chain As New List(Of Point2d)(segs(0).Value)
        For k As Integer = 1 To segs.Count - 1
            Dim seg As List(Of Point2d) = segs(k).Value
            Dim tail As Point2d = chain(chain.Count - 1)
            Dim dHead As Double = Math.Sqrt((tail.X - seg(0).X) ^ 2 + (tail.Y - seg(0).Y) ^ 2)
            Dim dTail As Double = Math.Sqrt((tail.X - seg(seg.Count - 1).X) ^ 2 + (tail.Y - seg(seg.Count - 1).Y) ^ 2)
            If dTail < dHead Then
                For i As Integer = seg.Count - 1 To 0 Step -1
                    chain.Add(seg(i))
                Next
            Else
                chain.AddRange(seg)
            End If
        Next
        Return chain
    End Function

    ''' <summary>实体的平面节点（三维多段线 / 轻量多段线都认）。</summary>
    Private Shared Function PlanPtsOf(tr As Transaction, ent As Entity) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
        If p3 IsNot Nothing Then
            For Each vid As ObjectId In p3
                Dim p As Point3d = DirectCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position
                res.Add(New Point2d(p.X, p.Y))
            Next
            Return res
        End If
        Dim lw As Polyline = TryCast(ent, Polyline)
        If lw IsNot Nothing Then
            For i As Integer = 0 To lw.NumberOfVertices - 1
                res.Add(lw.GetPoint2dAt(i))
            Next
        End If
        Return res
    End Function

    ''' <summary>把外轮廓与空洞环逐个画成闭合多段线（青色图层随层、Z=0、宽度 0.2）。纯平面落图，不写属性。</summary>
    Private Shared Sub DrawRings(db As Database, outer As List(Of List(Of Double())),
                                 holes As List(Of List(Of Double())))
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, FACE_BOUND_LAYER, FACE_BOUND_ACI)
            Dim all As New List(Of List(Of List(Of Double())))()
            all.Add(outer) : all.Add(holes)
            For Each group As List(Of List(Of Double())) In all
                For Each ring As List(Of Double()) In group
                    Dim pl As New Polyline(ring.Count)
                    For k As Integer = 0 To ring.Count - 1
                        pl.AddVertexAt(k, New Point2d(ring(k)(0), ring(k)(1)), 0.0, 0.0, 0.0)
                    Next
                    pl.Closed = True
                    pl.ConstantWidth = FACE_BOUND_WIDTH
                    pl.LayerId = lid
                    pl.ColorIndex = 256
                    btr.AppendEntity(pl)
                    tr.AddNewlyCreatedDBObject(pl, True)
                Next
            Next
            tr.Commit()
        End Using
    End Sub

    ''' <summary>
    ''' 命令 wfbnd：把边坡范围画成闭合多段线（一条边坡一条），图层 HW_地形剖切_边坡范围线、
    ''' 青色（实体随层）、Z=0、全局宽度 0.2。优先按「坡口线 + 设计纵线」围合（轴侧沿纵线、两端封口）；
    ''' 图上没有坡口线时退回 3D 面 XY 投影边界，并报空洞与接缝。
    ''' </summary>
    <CommandMethod("BSBND")>
    Public Sub DrawFaceBoundary()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "绘制边坡范围线 wfbnd")
        Try
            Dim rings As New List(Of List(Of Double()))()
            Dim fromToe As Boolean = ToeBoundaryRings(db, rings)
            Dim holes As New List(Of List(Of Double()))()
            Dim gapMax As Double = 0.0
            If Not fromToe Then
                If Not BoundaryRings(db, rings, holes, gapMax) Then
                    ed.WriteMessage(vbLf & prefix_name & "图上没有本工具箱的 3D 面，请先运行 ⑦ 生成边坡3d曲面。")
                    Return
                End If
            End If
            Dim totOut As Double = 0.0
            For Each rg As List(Of Double()) In rings
                totOut += RingArea(rg)
            Next
            DrawRings(db, rings, holes)
            ed.WriteMessage(vbLf & prefix_name & "边坡范围线 " & rings.Count & " 条（合计 " & totOut.ToString("0.0") &
                            " m²），图层 " & FACE_BOUND_LAYER & "（青色、Z=0、宽度 " & FACE_BOUND_WIDTH & "）；" &
                            If(fromToe, "按坡口线 + 设计纵线围合（轴侧沿纵线走、两端封口，一条边坡一条）",
                               "按三角网真实边界边生成，未经栅格"))
            Dim hug As String = AxisHugText(rings)
            If hug <> "" Then ed.WriteMessage(vbLf & prefix_name & hug)
            If fromToe Then
                ed.WriteMessage(vbLf & prefix_name & "空洞/接缝检查在放坡（wftrimray3）时给出，此处按坡口线成形不做投影栅格检查。")
                Return
            End If
            If _bndAxisFound Then
                ed.WriteMessage(vbLf & prefix_name & "轴侧已换成沿设计纵线走的折线：" & _bndSnapNo & "/" & rings.Count &
                                " 条外轮廓（其余凸点/凹点处保留原折线）。")
            Else
                ed.WriteMessage(vbLf & prefix_name & "⚠ 图上没找到设计纵线（对象类型「设计纵线」）或坡口线，轴侧仍按面片边界画。")
            End If
            If gapMax > 0.0 Then
                ed.WriteMessage(vbLf & prefix_name & "⚠ 三角网边界有接缝，最大缺口 " & gapMax.ToString("0.000") &
                                " m（已按首尾相连闭合）：该处相邻面片没共用顶点。")
            End If
            Dim notchGap As Double = 0.0
            Dim notches As New List(Of Double())()
            If Not fromToe Then notches = OutlineNotches(rings, notchGap)
            If holes.Count = 0 AndAlso notches.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "XY 投影检查：无空洞、无缝。")
            Else
                If holes.Count = 0 Then
                    ed.WriteMessage(vbLf & prefix_name & "XY 投影检查：无闭合空洞。")
                Else
                    Dim tot As Double = 0.0
                    For Each r As List(Of Double()) In holes
                        tot += RingArea(r)
                    Next
                    ed.WriteMessage(vbLf & prefix_name & "⚠ 边坡有空洞 " & holes.Count & " 处、合计 " & tot.ToString("0.0") &
                                    " m²，已一并绘制：")
                    For i As Integer = 0 To Math.Min(holes.Count, 5) - 1
                        ed.WriteMessage(vbLf & "    第" & (i + 1) & "处 " & RingArea(holes(i)).ToString("0.0") & " m²")
                    Next
                End If
                If notches.Count > 0 Then
                    Dim nt As Double = 0.0
                    For Each a As Double() In notches
                        nt += a(0)
                    Next
                    ed.WriteMessage(vbLf & prefix_name & "⚠ 外轮廓上有窄缝 " & notches.Count & " 处、合计 " & nt.ToString("0.00") &
                                    " m²（最大进出口 " & notchGap.ToString("0.000") & " m）：缝属于外轮廓，绕一圈能闭合，" &
                                    "所以以前报「无空洞」——两片面在级边界上错开几厘米，中间那条边根本没生成。")
                End If
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "绘制边坡范围线出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>一处投影空洞：面积、中心、边界折线（逆时针，世界坐标，Z 恒为 0 的平面位置）。</summary>
    Private Class HoleInfo
        Public Area As Double
        Public Cx As Double, Cy As Double
        ''' <summary>边界绕向：+1 逆时针、-1 顺时针（只用于分辨外轮廓与洞）。</summary>
        Public Sign As Integer = 1
        Public Pts As New List(Of Double())()
        ''' <summary>边界周长（m）。</summary>
        Public Function Perim() As Double
            Dim s As Double = 0.0
            For k As Integer = 0 To Pts.Count - 1
                Dim a As Double() = Pts(k), b As Double() = Pts((k + 1) Mod Pts.Count)
                s += Math.Sqrt((b(0) - a(0)) ^ 2 + (b(1) - a(1)) ^ 2)
            Next
            Return s
        End Function
    End Class

    ''' <summary>
    ''' 空洞格块的边界折线：逐格看四邻域，格外那一侧的格边就是边界边（按逆时针给方向），
    ''' 按起点串成闭合环，再抽稀成少量顶点（容差 1.5 格）。格网是 4 邻接，环必闭合且无分叉。
    ''' </summary>
    Private Shared Function HoleRing(cells As List(Of Integer), nx As Integer,
                                     x0 As Double, y0 As Double, cell As Double) As List(Of Double())
        Dim ring As New List(Of Double())()
        Dim inSet As New HashSet(Of Integer)(cells)
        ' 有向边表：起点格点键 → 终点格点键；格点 (gx,gy) 键 = gx * 1e7 + gy
        Dim nexts As New Dictionary(Of Long, List(Of Long))()
        For Each idx As Integer In cells
            Dim ix As Integer = idx Mod nx, iy As Integer = idx \ nx
            If Not inSet.Contains(idx - nx) Then AddSeg(nexts, ix, iy, ix + 1, iy)
            If Not inSet.Contains(idx + 1) Then AddSeg(nexts, ix + 1, iy, ix + 1, iy + 1)
            If Not inSet.Contains(idx + nx) Then AddSeg(nexts, ix + 1, iy + 1, ix, iy + 1)
            If Not inSet.Contains(idx - 1) Then AddSeg(nexts, ix, iy + 1, ix, iy)
        Next
        If nexts.Count = 0 Then Return ring
        Dim start As Long = nexts.Keys.First()
        Dim cur As Long = start
        Do
            Dim outs As List(Of Long) = Nothing
            If Not nexts.TryGetValue(cur, outs) Then Exit Do
            Dim nxt As Long = outs(0)
            outs.RemoveAt(0)
            If outs.Count = 0 Then nexts.Remove(cur)
            ring.Add(New Double() {x0 + (cur \ 10000000L) * cell, y0 + (cur Mod 10000000L) * cell})
            cur = nxt
        Loop While cur <> start AndAlso nexts.Count > 0
        ' 闭合环的首尾本来是同一个格点：抽稀后末点与首点只差一格，去掉它，环由 Closed 自动闭合
        Dim out As List(Of Double()) = Simplify(ring, cell * 1.5)
        If out.Count > 3 AndAlso
           Math.Abs(out(0)(0) - out(out.Count - 1)(0)) <= cell * 1.5 AndAlso
           Math.Abs(out(0)(1) - out(out.Count - 1)(1)) <= cell * 1.5 Then
            out.RemoveAt(out.Count - 1)
        End If
        Return out
    End Function

    ''' <summary>往有向边表里加一条格边（同一格点可有两条出边，凹角处要都能留住）。</summary>
    Private Shared Sub AddSeg(d As Dictionary(Of Long, List(Of Long)), x1 As Integer, y1 As Integer,
                              x2 As Integer, y2 As Integer)
        Dim a As Long = x1 * 10000000L + y1
        Dim lst As List(Of Long) = Nothing
        If Not d.TryGetValue(a, lst) Then
            lst = New List(Of Long)()
            d(a) = lst
        End If
        lst.Add(x2 * 10000000L + y2)
    End Sub

    ''' <summary>折线抽稀（Douglas-Peucker，迭代版）：只保留偏离弦超过 tol 的点。</summary>
    Private Shared Function Simplify(pts As List(Of Double()), tol As Double) As List(Of Double())
        If pts.Count < 3 Then Return pts
        Dim keep(pts.Count - 1) As Boolean
        keep(0) = True : keep(pts.Count - 1) = True
        Dim stack As New Stack(Of Integer)()
        stack.Push(0) : stack.Push(pts.Count - 1)
        While stack.Count > 0
            Dim j As Integer = stack.Pop(), i As Integer = stack.Pop()
            Dim maxD As Double = 0.0, mid As Integer = -1
            For k As Integer = i + 1 To j - 1
                Dim d As Double = DistToSeg(pts(k), pts(i), pts(j))
                If d > maxD Then maxD = d : mid = k
            Next
            If mid < 0 OrElse maxD <= tol Then Continue While
            keep(mid) = True
            stack.Push(i) : stack.Push(mid)
            stack.Push(mid) : stack.Push(j)
        End While
        Dim out As New List(Of Double())()
        For k As Integer = 0 To pts.Count - 1
            If keep(k) Then out.Add(pts(k))
        Next
        Return out
    End Function

    ''' <summary>点到线段（XY）的距离。</summary>
    Private Shared Function DistToSeg(p As Double(), a As Double(), b As Double()) As Double
        Dim vx As Double = b(0) - a(0), vy As Double = b(1) - a(1)
        Dim wx As Double = p(0) - a(0), wy As Double = p(1) - a(1)
        Dim vv As Double = vx * vx + vy * vy
        Dim t As Double = If(vv < 1.0E-12, 0.0, Math.Max(0.0, Math.Min(1.0, (wx * vx + wy * vy) / vv)))
        Return Math.Sqrt((wx - vx * t) ^ 2 + (wy - vy * t) ^ 2)
    End Function

    ''' <summary>把空洞边界画成红色闭合多段线（Z=0，独立图层），便于对着图找缺面位置。</summary>
    Private Shared Sub DrawHoleRings(db As Database, holes As List(Of HoleInfo))
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, FACE_HOLE_LAYER)
            For Each h As HoleInfo In holes
                If h.Pts.Count < 3 Then Continue For
                Dim pl As New Polyline(h.Pts.Count)
                For k As Integer = 0 To h.Pts.Count - 1
                    pl.AddVertexAt(k, New Point2d(h.Pts(k)(0), h.Pts(k)(1)), 0.0, 0.0, 0.0)
                Next
                pl.Closed = True
                pl.LayerId = lid
                pl.ColorIndex = 1
                btr.AppendEntity(pl)
                tr.AddNewlyCreatedDBObject(pl, True)
            Next
            tr.Commit()
        End Using
    End Sub

    ''' <summary>从队列里把 0 格四邻域连通块整片标成外部。</summary>
    Private Shared Sub Flood(cov As Byte(), ext As Boolean(), qu As Queue(Of Integer), nx As Integer, ny As Integer)
        While qu.Count > 0
            Dim cur As Integer = qu.Dequeue()
            Dim cx As Integer = cur Mod nx, cy As Integer = cur \ nx
            For d As Integer = 0 To 3
                Dim jx As Integer = cx + If(d = 0, 1, If(d = 1, -1, 0))
                Dim jy As Integer = cy + If(d = 2, 1, If(d = 3, -1, 0))
                If jx < 0 OrElse jx >= nx OrElse jy < 0 OrElse jy >= ny Then Continue For
                Dim j As Integer = jy * nx + jx
                If cov(j) = 0 AndAlso Not ext(j) Then
                    ext(j) = True : qu.Enqueue(j)
                End If
            Next
        End While
    End Sub

    ''' <summary>三角面水平投影面积（m²）。</summary>
    Private Shared Function PlanArea(a As Point3d, b As Point3d, c As Point3d) As Double
        Return Math.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2.0
    End Function

    ''' <summary>XY 投影的有符号面积：大于 0 即从上往下看逆时针，法向朝上、朝坡外（三点的朝向判据）。</summary>
    Private Shared Function SignedPlanArea(a As Point3d, b As Point3d, c As Point3d) As Double
        Return ((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2.0
    End Function

    ''' <summary>
    ''' 相邻两片三角能否拼成一片四边：同挖填（色相带不同不能拼），且共用一条边。
    ''' 支持两种成面顺序：① (A,B,C)+(A,C,D) → 四边 A,B,C,D（同级正常配对）；
    ''' ② (A,B,C)+(A,E,C) → 四边 A,B,C,E（两条轮廓节点数不等、按短边收口时就是这种）。
    ''' 边坡段/级别/马道只决定配色与分级统计，不参与能否拼的判定——收口、马道尖灭处两侧
    ''' 对同一段的判级可能差一级，按属性拦会把明显共面的四边强行拆成两片三角。
    ''' 能拼时用 ByRef 回传第 4 点。
    ''' </summary>
    Private Shared Function TryMergeQuad(t1 As Preview3DTri, t2 As Preview3DTri, ByRef p3 As Point3d) As Boolean
        p3 = Nothing
        If t1.IsFill <> t2.IsFill Then Return False
        Dim a As New Point3d(t1.X0, t1.Y0, t1.Z0)
        Dim c As New Point3d(t1.X2, t1.Y2, t1.Z2)
        Dim q0 As New Point3d(t2.X0, t2.Y0, t2.Z0)
        If Not SamePt(q0, a) Then Return False
        If SamePt(New Point3d(t2.X1, t2.Y1, t2.Z1), c) Then
            p3 = New Point3d(t2.X2, t2.Y2, t2.Z2)
            Return True
        End If
        If SamePt(New Point3d(t2.X2, t2.Y2, t2.Z2), c) Then
            p3 = New Point3d(t2.X1, t2.Y1, t2.Z1)
            Return True
        End If
        Return False
    End Function

    ''' <summary>四点的翘曲量（m）：第 4 点到前三点平面的距离；前三点共线时返回极大值（不能合面）。</summary>
    Private Shared Function QuadWarp(a As Point3d, b As Point3d, c As Point3d, d As Point3d) As Double
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim nx As Double = uy * vz - uz * vy
        Dim ny As Double = uz * vx - ux * vz
        Dim nz As Double = ux * vy - uy * vx
        Dim nl As Double = Math.Sqrt(nx * nx + ny * ny + nz * nz)
        If nl <= 1.0E-12 Then Return Double.MaxValue
        Return Math.Abs(((d.X - a.X) * nx + (d.Y - a.Y) * ny + (d.Z - a.Z) * nz) / nl)
    End Function

    ''' <summary>面的级别（0=未定级，按第 1 级处理）。</summary>
    Private Shared Function FaceLevelOf(t As Preview3DTri) As Integer
        Return Math.Max(1, t.Level)
    End Function

    ''' <summary>
    ''' 面上色：级别定色相（挖方 0° 起、填方 180° 起，逐级 +24°，各自在 160° 内循环，7 级以上复用）；
    ''' 坡面用饱和色，马道用同级同色相的浅色。色相带即挖填标记，预览读图时按色相还原（见 IsFillRgb）。
    ''' </summary>
    Private Shared Function FaceColorOf(isFill As Boolean, level As Integer, isBerm As Boolean) As ZwSoft.ZwCAD.Colors.Color
        Dim hue As Double = (If(isFill, 180.0, 0.0) + ((level - 1) * FACE_HUE_STEP) Mod 160.0) Mod 360.0
        Dim rgb As Byte() = HsvRgb(hue, If(isBerm, 0.18, 0.85), If(isBerm, 0.98, 0.9))
        Return ZwSoft.ZwCAD.Colors.Color.FromRgb(rgb(0), rgb(1), rgb(2))
    End Function

    ''' <summary>HSV → RGB（h 为度，s/v 取 0~1）。</summary>
    Private Shared Function HsvRgb(h As Double, s As Double, v As Double) As Byte()
        Dim c As Double = v * s
        Dim x As Double = c * (1.0 - Math.Abs((h / 60.0) Mod 2.0 - 1.0))
        Dim m As Double = v - c
        Dim r As Double = 0.0, g As Double = 0.0, b As Double = 0.0
        Select Case CInt(Math.Floor(h / 60.0)) Mod 6
            Case 0 : r = c : g = x
            Case 1 : r = x : g = c
            Case 2 : g = c : b = x
            Case 3 : g = x : b = c
            Case 4 : r = x : b = c
            Case 5 : r = c : b = x
        End Select
        Return New Byte() {To255(r + m), To255(g + m), To255(b + m)}
    End Function

    ''' <summary>0~1 分量转 0~255 字节（越界截断）。</summary>
    Private Shared Function To255(v As Double) As Byte
        Return CByte(Math.Max(0.0, Math.Min(255.0, Math.Round(v * 255.0))))
    End Function

    ''' <summary>面上是挖还是填：新面按色相（真彩色），旧面按 ACI（填=4 青）。</summary>
    Private Shared Function IsFillOf(f As Face) As Boolean
        If f.ColorIndex <> 256 Then Return f.ColorIndex = FILL_ACI
        Return IsFillRgb(f.Color)
    End Function

    ''' <summary>颜色还原挖/填：色相在冷色带（170°~350°）算填方；灰阶（按层色/旧图）算挖方。</summary>
    Private Shared Function IsFillRgb(c As ZwSoft.ZwCAD.Colors.Color) As Boolean
        If c Is Nothing Then Return False
        Dim r As Double = c.Red, g As Double = c.Green, b As Double = c.Blue
        Dim mx As Double = Math.Max(r, Math.Max(g, b))
        Dim mn As Double = Math.Min(r, Math.Min(g, b))
        If mx - mn <= 1.0 Then Return False
        Dim hue As Double
        If mx = r Then
            hue = 60.0 * ((g - b) / (mx - mn))
        ElseIf mx = g Then
            hue = 60.0 * ((b - r) / (mx - mn) + 2.0)
        Else
            hue = 60.0 * ((r - g) / (mx - mn) + 4.0)
        End If
        If hue < 0.0 Then hue += 360.0
        Return hue >= 170.0 AndAlso hue <= 350.0
    End Function

    ''' <summary>
    ''' 累计一片三角的面积（路径 B：几何面片求和）：坡面取空间面片面积 0.5·|u×v|，即该面片的法向斜面积；
    ''' 马道按 BermArea3D 开关取空间面积或 XY 投影面积（默认投影）。同一片同时记入面片明细，
    ''' 明细行带所属面的编号（同图上形心号）与这一片的四个点 pts = P0 P1 P2 P3（三角的 P3 与 P2 重合）。
    ''' </summary>
    Private Shared Sub AddFaceArea(acc As Dictionary(Of Long, Double()), t As Preview3DTri,
                                   faceNo As Integer, pts As Point3d(), isQuad As Boolean)
        Dim level As Integer = FaceLevelOf(t)
        Dim key As Long = StatKeyOf(t.GroupNo, level, t.IsBerm)
        Dim plan As Double = PlanArea(pts(0), pts(1), pts(2))
        Dim area3d As Double = TriArea(pts(0), pts(1), pts(2))
        Dim rec As Double() = Nothing
        If Not acc.TryGetValue(key, rec) Then
            rec = New Double() {0.0, 0.0}
            acc(key) = rec
        End If
        Dim area As Double = If(t.IsBerm AndAlso Not BermArea3D, plan, area3d)
        rec(0) += plan
        rec(1) += area
        Dim row As New List(Of Object) From {faceNo, If(isQuad, "四边", "三角"), t.GroupNo, level,
                                            If(t.IsBerm, "马道", "坡面"), If(t.IsFill, "填方", "挖方"),
                                            GroupNature(t.GroupNo), Dec3(plan), Dec3(area)}
        For Each p As Point3d In pts
            row.Add(Dec3(p.X)) : row.Add(Dec3(p.Y)) : row.Add(Dec3(p.Z))
        Next
        _faceDetailDt.Rows.Add(row.ToArray())
    End Sub

    ''' <summary>Double → Decimal（保留 3 位小数）：dt 里的数值一律十进制，坐标、面积、长度都走这里入表。</summary>
    Friend Shared Function Dec3(v As Double) As Decimal
        Return Decimal.Round(CDec(v), 3)
    End Function

    ''' <summary>边坡段的挖填性质（取自 dt_slope_group 的边坡段）：1 起编号，越界返回空串。</summary>
    Friend Shared Function GroupNature(grpNo As Integer) As String
        If _groups Is Nothing OrElse grpNo < 1 OrElse grpNo > _groups.Count Then Return ""
        Return If(_groups(grpNo - 1).IsFill, "填方边坡", "挖方边坡")
    End Function

    ''' <summary>边坡段的挖填类型（取自 dt_slope_group 的边坡段）：挖方 / 填方，越界返回空串。</summary>
    Friend Shared Function GroupTypeOf(grpNo As Integer) As String
        If _groups Is Nothing OrElse grpNo < 1 OrElse grpNo > _groups.Count Then Return ""
        Return _groups(grpNo - 1).Type
    End Function

    ''' <summary>边坡段名称（取自 dt_slope_group 的边坡段）：越界返回空串。</summary>
    Friend Shared Function GroupNameOf(grpNo As Integer) As String
        If _groups Is Nothing OrElse grpNo < 1 OrElse grpNo > _groups.Count Then Return ""
        Return _groups(grpNo - 1).Name
    End Function

    ''' <summary>面片明细表结构（逐片投影面积与空间面积，供与统计表对拍）。
    ''' 「编号」是图上形心写的那个面号，与 3D面诊断 完全一致；四边拆成的两片共用同一编号，
    ''' 按「编号」去重即为实体面数。「类型」记这片属于三角面还是四边面。
    ''' 每行带这一片的四个点，按 CAD 顶层口径 0 基命名 P0~P3，三角时 P3 与 P2 重合；坐标与面积均为 Decimal。</summary>
    Private Shared Function NewFaceDetailTable() As DataTable
        Dim dt As New DataTable("dt_3dface")
        For Each h As String In New String() {"编号", "类型", "边坡编号", "级别", "部位", "挖填", "边坡性质",
                                             "投影面积(m²)", "空间面积(m²)",
                                             "P0X", "P0Y", "P0Z", "P1X", "P1Y", "P1Z",
                                             "P2X", "P2Y", "P2Z", "P3X", "P3Y", "P3Z"}
            dt.Columns.Add(h, DtTypeOf(h))
        Next
        Return dt
    End Function

    ''' <summary>
    ''' 三维预览的坡面唯一数据源：把 wf3dface 的逐面 dt（_faceDiagDt）还原成三角表，四边记录拆两片。
    ''' 面上自带边坡编号/级别/马道/挖填，预览分色、分坡过滤与算量都按这三列走，不再另算一份。
    ''' </summary>
    Friend Shared Function FaceTrisFromDt() As List(Of Preview3DTri)
        Dim res As New List(Of Preview3DTri)()
        If _faceDiagDt Is Nothing OrElse _faceDiagDt.Rows.Count = 0 Then Return res
        For Each r As DataRow In _faceDiagDt.Rows
            Dim q(3) As Point3d
            For k As Integer = 0 To 3
                q(k) = New Point3d(CDbl(r("P" & k & "X")), CDbl(r("P" & k & "Y")), CDbl(r("P" & k & "Z")))
            Next
            Dim isFill As Boolean = r("挖填").ToString() = "填方"
            Dim grp As Integer = CInt(r("边坡编号"))
            Dim lv As Integer = CInt(r("级别"))
            Dim isBerm As Boolean = r("部位").ToString() = "马道"
            res.Add(New Preview3DTri() With {.X0 = q(0).X, .Y0 = q(0).Y, .Z0 = q(0).Z,
                                            .X1 = q(1).X, .Y1 = q(1).Y, .Z1 = q(1).Z,
                                            .X2 = q(2).X, .Y2 = q(2).Y, .Z2 = q(2).Z,
                                            .IsFill = isFill, .GroupNo = grp, .Level = lv, .IsBerm = isBerm})
            If r("类型").ToString() = "四边" Then
                res.Add(New Preview3DTri() With {.X0 = q(0).X, .Y0 = q(0).Y, .Z0 = q(0).Z,
                                                .X1 = q(2).X, .Y1 = q(2).Y, .Z1 = q(2).Z,
                                                .X2 = q(3).X, .Y2 = q(3).Y, .Z2 = q(3).Z,
                                                .IsFill = isFill, .GroupNo = grp, .Level = lv, .IsBerm = isBerm})
            End If
        Next
        Return res
    End Function

    ''' <summary>四边自交（蝴蝶形）判定：两片三角的平面绕向相反即为自交，不能拼成一片。</summary>
    Private Shared Function QuadBowtie(a As Point3d, b As Point3d, c As Point3d, d As Point3d) As Boolean
        Dim s1 As Double = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)
        Dim s2 As Double = (c.X - a.X) * (d.Y - a.Y) - (c.Y - a.Y) * (d.X - a.X)
        Return s1 * s2 < 0.0
    End Function

    ''' <summary>统计键：边坡编号 << 17 | 级别 << 1 | 马道（升序即「边坡 → 级别 → 坡面/马道」）。</summary>
    Private Shared Function StatKeyOf(grpNo As Integer, level As Integer, isBerm As Boolean) As Long
        Dim lv As Long = Math.Min(Math.Max(level, 1), 60000)
        Dim berm As Long = If(isBerm, 1L, 0L)
        Return (CLng(Math.Max(0, grpNo)) << 17) Or (lv << 1) Or berm
    End Function

    ' ===== 3D 面属性（XData）与查询命令 =====

    ''' <summary>把面的属性写进自身 XData：选面即可读，不必按形心回查文字与诊断表。
    ''' 程序名与四类线统一为 CUT_XDATA_APP，第一个字段是对象类型 3dface，其后：
    ''' 编号 / 边坡编号 / 级别 / 部位 / 挖填 / 边坡类型 / 空间面积 / 投影面积 / 边坡名称。</summary>
    Private Shared Sub TagFace(db As Database, tr As Transaction, face As Face, no As Integer,
                               t As Preview3DTri, plan As Double, area As Double)
        XDataHelper.EnsureRegApp(db, tr, CUT_XDATA_APP)
        XDataHelper.Write(face, CUT_XDATA_APP, New TypedValue() {
            New TypedValue(DxfCode.ExtendedDataAsciiString, OT_FACE),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(no)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(t.GroupNo)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(FaceLevelOf(t))),
            New TypedValue(DxfCode.ExtendedDataAsciiString, If(t.IsBerm, "马道", "坡面")),
            New TypedValue(DxfCode.ExtendedDataAsciiString, If(t.IsFill, "填方", "挖方")),
            New TypedValue(DxfCode.ExtendedDataAsciiString, GroupTypeOf(t.GroupNo)),
            New TypedValue(DxfCode.ExtendedDataReal, area),
            New TypedValue(DxfCode.ExtendedDataReal, plan),
            New TypedValue(DxfCode.ExtendedDataAsciiString, GroupNameOf(t.GroupNo))})
    End Sub

    ''' <summary>
    ''' 3D 面的属性字段：读统一程序名 HW_terrain，第一个字段是对象类型 3dface，
    ''' 业务字段从 1 起，offset 回传 1。没有或不是面属性返回 Nothing。
    ''' </summary>
    Friend Shared Function FaceValsOf(face As Face, ByRef offset As Integer) As List(Of TypedValue)
        offset = 1
        Dim vals As List(Of TypedValue) = XDataHelper.Values(face, CUT_XDATA_APP)
        If vals IsNot Nothing AndAlso vals.Count > 0 AndAlso
           vals(0).TypeCode = DxfCode.ExtendedDataAsciiString AndAlso CStr(vals(0).Value) = OT_FACE Then
            Return vals
        End If
        Return Nothing
    End Function

    ''' <summary>
    ''' 命令 wf3dfaceinfo（按钮「3D属性查询」）：选任意本插件的对象，按它身上 XData 的程序名
    ''' 认出来是 3D 面 / 轮廓线 / 坡口线 / 马道线 / 边坡线，把该类的全部属性打到命令栏。
    ''' 3D 面的面积按几何现算，老图没有 XData 时按形心就近找编号文字。
    ''' </summary>
    <CommandMethod("BSINF")>
    Public Sub QueryEntityInfo()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "3D属性查询 wf3dfaceinfo")
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "请选择对象（3D面 / 轮廓 / 坡口线 / 马道线 / 边坡线）: ")
        Dim res As PromptEntityResult
        Try
            res = ed.GetEntity(opt)
        Catch
            Return
        End Try
        If res.Status <> PromptStatus.OK Then Return
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = TryCast(tr.GetObject(res.ObjectId, OpenMode.ForRead), Entity)
            ed.WriteMessage(vbLf & prefix_name & BuildEntityInfo(db, tr, ent))
            tr.Commit()
        End Using
    End Sub

    ''' <summary>
    ''' 对象属性文本（命令与自测共用）：先按线类型（对象类型字段）分派到轮廓 / 坡口线 / 马道线 / 边坡线，
    ''' 3D 面单独处理；线属性都读统一程序名 HW_terrain，第一个字段是对象类型。
    ''' 都不是时说明该对象没有本插件属性。
    ''' </summary>
    Friend Shared Function BuildEntityInfo(db As Database, tr As Transaction, ent As Entity) As String
        If ent Is Nothing Then Return "没有选中对象。"
        Dim face As Face = TryCast(ent, Face)
        If face IsNot Nothing Then Return BuildFaceInfo(db, tr, face)
        Dim kind As String = LineKindOf(ent)
        Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, CUT_XDATA_APP)
        If vals IsNot Nothing Then
            Select Case kind
                Case KIND_CONTOUR
                    Return BuildProfileInfo(tr, ent, vals)
                Case KIND_TOE
                    Return BuildToeLineInfo(tr, ent, vals)
                Case KIND_BERM, KIND_SLOPE
                    Return BuildLevelLineInfo(tr, ent, vals, kind)
            End Select
        End If
        Return "该对象没有本插件属性（类型 " & ent.GetType().Name & "、图层 " & ent.Layer & "）。" &
               vbLf & "  请选择 wftrimray3 / wf3dface 生成的对象。"
    End Function

    ''' <summary>轮廓线属性：对象类型 / 边坡编号 / 边坡类型 / 桩号 / 轮廓id / 轮廓分段编号 / 射线性质 / 桩号性质，
    ''' 另附顶点数与三维长度。</summary>
    Private Shared Function BuildProfileInfo(tr As Transaction, ent As Entity, vals As List(Of TypedValue)) As String
        Dim sb As New Text.StringBuilder()
        sb.Append("轮廓线（属性程序名 " & CUT_XDATA_APP & "）")
        sb.Append(vbLf & "  边坡编号 " & CInt(vals(1).Value) & "（" & CStr(vals(2).Value) & "）、桩号 " &
                  CDbl(vals(3).Value).ToString("0.000"))
        sb.Append(vbLf & "  轮廓id " & CDbl(vals(4).Value).ToString("0") &
                  "、轮廓分段编号 " & CInt(vals(5).Value))
        If vals.Count >= 8 Then
            sb.Append(vbLf & "  射线性质 " & CStr(vals(6).Value) & "、桩号性质 " & CStr(vals(7).Value))
        End If
        sb.Append(vbLf & LineSummary(tr, ent))
        Return sb.ToString()
    End Function

    ''' <summary>坡口线属性：对象类型 / 坡口线id / 边坡编号 / 边坡类型 / 坡口线分段编号，另附顶点数与三维长度。</summary>
    Private Shared Function BuildToeLineInfo(tr As Transaction, ent As Entity, vals As List(Of TypedValue)) As String
        Dim sb As New Text.StringBuilder()
        sb.Append("坡口线（属性程序名 " & CUT_XDATA_APP & "）")
        sb.Append(vbLf & "  坡口线id " & CDbl(vals(1).Value).ToString("0") &
                  "、边坡编号 " & CInt(vals(2).Value) & "（" & CStr(vals(3).Value) & "）")
        sb.Append(vbLf & "  坡口线分段编号 " & CInt(vals(4).Value))
        sb.Append(vbLf & LineSummary(tr, ent))
        Return sb.ToString()
    End Function

    ''' <summary>马道线 / 边坡线属性：对象类型 / 边坡编号 / 边坡类型 / 边坡等级，另附顶点数与三维长度。</summary>
    Private Shared Function BuildLevelLineInfo(tr As Transaction, ent As Entity, vals As List(Of TypedValue),
                                               kind As String) As String
        Dim sb As New Text.StringBuilder()
        sb.Append(kind & "（属性程序名 " & CUT_XDATA_APP & "）")
        sb.Append(vbLf & "  边坡编号 " & CInt(vals(1).Value) & "（" & CStr(vals(2).Value) & "）" &
                  "、边坡等级 " & CInt(vals(3).Value))
        sb.Append(vbLf & LineSummary(tr, ent))
        Return sb.ToString()
    End Function

    ''' <summary>线的几何概况：顶点数、三维长度、图层；不是三维多段线时给类型与图层。</summary>
    Private Shared Function LineSummary(tr As Transaction, ent As Entity) As String
        Dim pl As Polyline3d = TryCast(ent, Polyline3d)
        If pl Is Nothing Then Return "  类型 " & ent.GetType().Name & "、图层 " & ent.Layer
        Dim n As Integer = 0
        Dim len As Double = 0.0
        Dim prev As Point3d = Point3d.Origin
        For Each vid As ObjectId In pl
            Dim v As PolylineVertex3d = TryCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d)
            If v Is Nothing Then Continue For
            If n > 0 Then len += Dist3d(prev, v.Position)
            prev = v.Position
            n += 1
        Next
        Return "  顶点 " & n & " 个、三维长度 " & len.ToString("0.000") & " m、图层 " & pl.Layer
    End Function

    ''' <summary>
    ''' 单片 3D 面的属性文本（命令与自测共用）：编号 / 边坡编号（挖填性质）/ 等级 / 部位 /
    ''' 面片挖填 / 空间（法向）面积 / 投影面积。面积按几何现算，属性读 XData，缺则按形心回退。
    ''' </summary>
    Friend Shared Function BuildFaceInfo(db As Database, tr As Transaction, face As Face) As String
        Dim p0 As Point3d = face.GetVertexAt(0), p1 As Point3d = face.GetVertexAt(1)
        Dim p2 As Point3d = face.GetVertexAt(2), p3 As Point3d = face.GetVertexAt(3)
        Dim isQuad As Boolean = Not (SamePt(p2, p3))
        Dim area3d As Double = TriArea(p0, p1, p2) + If(isQuad, TriArea(p0, p2, p3), 0.0)
        Dim areaPlan As Double = PlanArea(p0, p1, p2) + If(isQuad, PlanArea(p0, p2, p3), 0.0)
        Dim no As Integer = 0, grp As Integer = 0, lv As Integer = 0
        Dim part As String = "", cf As String = "", gnat As String = "", gname As String = ""
        Dim xa As Double = 0
        Dim rb As ResultBuffer = Nothing
        Dim offset As Integer = 0
        Dim vals As List(Of TypedValue) = FaceValsOf(face, offset)
        If vals IsNot Nothing Then
            If vals.Count >= 8 + offset Then
                no = CInt(vals(offset + 0).Value) : grp = CInt(vals(offset + 1).Value) : lv = CInt(vals(offset + 2).Value)
                part = CStr(vals(offset + 3).Value) : cf = CStr(vals(offset + 4).Value)
                gnat = CStr(vals(offset + 5).Value)
                xa = CDbl(vals(offset + 6).Value)
            End If
            If vals.Count >= 9 + offset Then gname = CStr(vals(offset + 8).Value)     ' 边坡名称（末位，老图没有）
        End If
        If no <= 0 Then no = NearestFaceNo(db, tr, New Point3d((p0.X + p2.X) / 2.0, (p0.Y + p2.Y) / 2.0, 0))
        If grp > 0 AndAlso gnat = "" Then gnat = GroupTypeOf(grp)
        If gnat.EndsWith("边坡") Then gnat = gnat.Substring(0, gnat.Length - 2)   ' 老图存的是「填方边坡」
        If grp > 0 AndAlso gname = "" Then gname = GroupNameOf(grp)
        If part = "" Then part = If(SegIsBermFace(p0, p1, p2, p3, isQuad), "马道", "坡面")
        Dim sb As New Text.StringBuilder()
        sb.Append("3D 面编号 " & If(no > 0, no.ToString(), "未知（面未写编号）"))
        If grp > 0 Then
            sb.Append(vbLf & "  边坡编号 " & grp & If(gnat <> "", "（" & gnat & "）", "") &
                      "、边坡名称 " & If(gname <> "", gname, "—") & "、边坡等级 " & lv & "、部位 " & part)
            sb.Append(vbLf & "  面片挖填 " & If(cf <> "", cf, "—") & "；所属边坡类型 " & If(gnat <> "", gnat, "—"))
        Else
            sb.Append(vbLf & "  该面没有边坡属性（老图未写属性，请重跑 wf3dface）：部位 " & part)
        End If
        sb.Append(vbLf & "  空间（法向）面积 " & area3d.ToString("0.000") & " m²、投影面积 " &
                  areaPlan.ToString("0.000") & " m²" &
                  If(xa > 0.0 AndAlso Math.Abs(xa - area3d) > 0.01, "（记录值 " & xa.ToString("0.000") & "）", ""))
        Return sb.ToString()
    End Function

    ''' <summary>形心就近的编号文字（老图没有 XData 时的回退）：无编号文字返回 0。</summary>
    Private Shared Function NearestFaceNo(db As Database, tr As Transaction, near As Point3d) As Integer
        Dim best As Double = Double.MaxValue
        Dim no As Integer = 0
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
        For Each id As ObjectId In btr
            Dim tx As DBText = TryCast(tr.GetObject(id, OpenMode.ForRead), DBText)
            If tx Is Nothing OrElse Not String.Equals(tx.Layer, FACE_LABEL_LAYER, StringComparison.OrdinalIgnoreCase) Then Continue For
            Dim d As Double = Math.Sqrt((tx.Position.X - near.X) ^ 2 + (tx.Position.Y - near.Y) ^ 2)
            If d < best Then best = d : no = CInt(Val(tx.TextString))
        Next
        Return If(best <= 5.0, no, 0)
    End Function

    ''' <summary>按面片几何判部位：四点近乎同一高程带且两段水平 → 马道，否则坡面（XData 缺失时的回退）。</summary>
    Private Shared Function SegIsBermFace(p0 As Point3d, p1 As Point3d, p2 As Point3d, p3 As Point3d,
                                          isQuad As Boolean) As Boolean
        Dim dz As Double = Math.Max(Math.Max(p0.Z, p1.Z), Math.Max(p2.Z, If(isQuad, p3.Z, p2.Z))) -
                           Math.Min(Math.Min(p0.Z, p1.Z), Math.Min(p2.Z, If(isQuad, p3.Z, p2.Z)))
        Return dz <= 0.02 * Math.Max(0.01, Math.Sqrt((p1.X - p0.X) ^ 2 + (p1.Y - p0.Y) ^ 2))
    End Function

End Class
