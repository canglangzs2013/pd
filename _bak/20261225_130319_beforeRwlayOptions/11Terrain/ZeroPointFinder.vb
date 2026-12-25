Imports System.Data
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 通用填挖交界零点求解：设计纵线 × 数模三角网，解析求交。
''' 
''' 输入 dt（纵线顶点表）：NO / X / Y / Z（Z = 顶点设计高程）
''' 输出 dt（零点表）    ：NO / STA / X / Y / DIRX / DIRY / DESIGNZ / SEG / OFFSET
''' 
''' 算法：逐段沿纵线在数模三角网里走三角形，收集「TIN 边交点」作为断点；
'''       任一断点—断点子区间内，地形是一个平面（线性）、设计高程沿段线性，
'''       故 f = 设计高程 − 地形高程 严格线性 —— 每段最多一个根，一次解方程即得，
'''       位置无采样误差；双变号必然被 TIN 边切开成两个子区间，不会漏检。
''' 兜底：起点落在网外/走不通时，退回按步长采样（老口径），保证行为不中断。
''' </summary>
Friend Module ZeroPointFinder

    ' ---- 输入 dt 列（纵线顶点表） ----
    Friend Const L_NO As String = "NO"
    Friend Const L_X As String = "X"
    Friend Const L_Y As String = "Y"
    Friend Const L_Z As String = "Z"

    ' ---- 输出 dt 列（零点表） ----
    Friend Const Z_NO As String = "NO"
    Friend Const Z_STA As String = "STA"        ' 桩号
    Friend Const Z_X As String = "X"
    Friend Const Z_Y As String = "Y"
    Friend Const Z_DIRX As String = "DIRX"       ' 该段法向单位向量
    Friend Const Z_DIRY As String = "DIRY"
    Friend Const Z_DZ As String = "DESIGNZ"      ' 该点设计高程
    Friend Const Z_SEG As String = "SEG"          ' 所在纵线段序号（0 起）
    Friend Const Z_OFF As String = "OFFSET"       ' 段内偏距（m）

    ''' <summary>零点桩号去重容差（m）。</summary>
    Friend Const Z_TOL As Double = 1.0E-6
    ''' <summary>|f| ≤ 该值即视为零点落在断点上。</summary>
    Friend Const Z_FTOL As Double = 1.0E-9
    ''' <summary>距纵线起终点不超过该值的零点并入端点，不单独切出微小的边坡段。</summary>
    Friend Const Z_END_TOL As Double = 0.05

    ''' <summary>把纵线顶点 + 顶点设计高程装成输入 dt。</summary>
    Friend Function LineTable(verts As List(Of Point3d), zs As Double()) As DataTable
        Dim dt As New DataTable()
        dt.Columns.Add(L_NO, GetType(Integer))
        dt.Columns.Add(L_X, GetType(Decimal))
        dt.Columns.Add(L_Y, GetType(Decimal))
        dt.Columns.Add(L_Z, GetType(Decimal))
        If verts Is Nothing OrElse zs Is Nothing Then Return dt
        Dim n As Integer = Math.Min(verts.Count, zs.Length)
        For i As Integer = 0 To n - 1
            Dim r As DataRow = dt.NewRow()
            r(L_NO) = i
            r(L_X) = verts(i).X
            r(L_Y) = verts(i).Y
            r(L_Z) = zs(i)
            dt.Rows.Add(r)
        Next
        Return dt
    End Function

    ''' <summary>单条零点命中记录。</summary>
    Private Class Hit
        Friend Sta As Double
        Friend X As Double
        Friend Y As Double
        Friend DirX As Double
        Friend DirY As Double
        Friend DesignZ As Double
        Friend SegNo As Integer
        Friend Off As Double
    End Class

    ''' <summary>
    ''' 求填挖交界零点表（解析）。dtLine 为纵线顶点表；fallbackStep 仅在三角网行走失败时用于兜底采样。
    ''' 无地形覆盖（f 无定义）的区段不出零点（原行为：跳过）。
    ''' </summary>
    Friend Function Find(dtLine As DataTable, model As TerrainModel,
                         Optional fallbackStep As Double = 0.5) As DataTable
        Dim out As New DataTable()
        out.Columns.Add(Z_NO, GetType(Integer))
        out.Columns.Add(Z_STA, GetType(Decimal))
        out.Columns.Add(Z_X, GetType(Decimal))
        out.Columns.Add(Z_Y, GetType(Decimal))
        out.Columns.Add(Z_DIRX, GetType(Decimal))
        out.Columns.Add(Z_DIRY, GetType(Decimal))
        out.Columns.Add(Z_DZ, GetType(Decimal))
        out.Columns.Add(Z_SEG, GetType(Integer))
        out.Columns.Add(Z_OFF, GetType(Decimal))
        If dtLine Is Nothing OrElse dtLine.Rows.Count < 2 OrElse model Is Nothing Then Return out

        Dim hits As New List(Of Hit)()
        Dim staBase As Double = 0.0
        For i As Integer = 0 To dtLine.Rows.Count - 2
            Dim ra As DataRow = dtLine.Rows(i), rb As DataRow = dtLine.Rows(i + 1)
            Dim ax As Double = CDbl(ra(L_X)), ay As Double = CDbl(ra(L_Y)), za As Double = CDbl(ra(L_Z))
            Dim bx As Double = CDbl(rb(L_X)), by As Double = CDbl(rb(L_Y)), zb As Double = CDbl(rb(L_Z))
            Dim dx As Double = bx - ax, dy As Double = by - ay
            Dim segLen As Double = Math.Sqrt(dx * dx + dy * dy)
            If segLen <= 1.0E-9 Then Continue For
            Dim ux As Double = dx / segLen, uy As Double = dy / segLen

            Dim offs As List(Of Double) = SegmentRoots(ax, ay, ux, uy, segLen, za, zb, model, fallbackStep)
            For Each r As Double In offs
                Dim h As New Hit()
                h.Sta = staBase + r
                h.X = ax + ux * r
                h.Y = ay + uy * r
                h.DirX = uy : h.DirY = -ux          ' 与 SegNormal 口径一致：(dy, -dx)/len
                h.DesignZ = za + (zb - za) * (r / segLen)
                h.SegNo = i
                h.Off = r
                hits.Add(h)
            Next
            staBase += segLen
        Next

        ' 按桩号升序、1e-6 去重（相邻段在顶点处可能各报一次）
        hits.Sort(Function(p As Hit, q As Hit) p.Sta.CompareTo(q.Sta))
        Dim totalSta As Double = staBase
        Dim lastSta As Double = Double.NaN
        Dim no As Integer = 0
        For Each h As Hit In hits
            ' 纵线起终点本身与地面齐平时也会解析出毫米级“零点”，
            ' 它只是端点不是挖填分界，保留会切出 K0+000~K0+000 的零碎边坡段。
            If h.Sta <= Z_END_TOL OrElse h.Sta >= totalSta - Z_END_TOL Then Continue For
            If Not Double.IsNaN(lastSta) AndAlso Math.Abs(h.Sta - lastSta) <= Z_TOL Then Continue For
            Dim r As DataRow = out.NewRow()
            r(Z_NO) = no : r(Z_STA) = h.Sta : r(Z_X) = h.X : r(Z_Y) = h.Y
            r(Z_DIRX) = h.DirX : r(Z_DIRY) = h.DirY : r(Z_DZ) = h.DesignZ
            r(Z_SEG) = h.SegNo : r(Z_OFF) = h.Off
            out.Rows.Add(r)
            no += 1
            lastSta = h.Sta
        Next
        Return out
    End Function

    ''' <summary>
    ''' 单段（自 (px,py)、方向 (ux,uy)、长 segLen、设计高程 za→zb）的零点偏距表（升序）。
    ''' 先用 TIN 边交点做断点解析求根；走不通时退回等步长采样。
    ''' </summary>
    Private Function SegmentRoots(px As Double, py As Double, ux As Double, uy As Double,
                                  segLen As Double, za As Double, zb As Double,
                                  model As TerrainModel, fallbackStep As Double) As List(Of Double)
        Dim roots As New List(Of Double)()
        Dim brk As List(Of Double) = Nothing
        Dim capPts As Integer = CInt(Math.Min(4096.0, Math.Max(64.0, segLen * 6.0)))
        Try
            brk = model.GroundBreaksAlongRay(px, py, ux, uy, segLen, capPts)
        Catch
            brk = Nothing
        End Try
        ' 起点在网外 / 一个交点都没有 / 撞到点数上限（断点不全，不能当线性处理）
        If brk Is Nothing OrElse brk.Count = 0 OrElse brk.Count >= capPts - 1 Then
            Return ScanRoots(px, py, ux, uy, segLen, za, zb, fallbackStep, model)
        End If

        ' 断点表：0 + TIN 边交点 + 段末
        Dim rs As New List(Of Double)()
        rs.Add(0.0)
        For Each r As Double In brk
            If r > Z_TOL AndAlso r < segLen - Z_TOL Then rs.Add(r)
        Next
        rs.Add(segLen)

        Dim rPrev As Double = 0.0
        Dim fPrev As Double = Double.NaN
        For k As Integer = 0 To rs.Count - 1
            Dim r As Double = rs(k)
            Dim g As Double? = model.ElevateAtD(px + ux * r, py + uy * r, False)
            If Not g.HasValue OrElse Double.IsNaN(g.Value) Then
                rPrev = r : fPrev = Double.NaN
                Continue For
            End If
            Dim zD As Double = za + (zb - za) * (r / segLen)
            Dim f As Double = zD - g.Value
            If Not Double.IsNaN(fPrev) Then
                If Math.Abs(f) <= Z_FTOL Then
                    ' 恰落在断点上：段首不记（与前一段末重复），其余记下
                    If k > 0 Then roots.Add(r)
                ElseIf Math.Abs(fPrev) <= Z_FTOL Then
                    ' 上一断点即零点，已记录过，不重复
                ElseIf (fPrev < 0.0 AndAlso f > 0.0) OrElse (fPrev > 0.0 AndAlso f < 0.0) Then
                    ' 段内严格线性 → 一次解方程即真根
                    roots.Add(rPrev + (r - rPrev) * fPrev / (fPrev - f))
                End If
            End If
            rPrev = r : fPrev = f
        Next
        roots.Sort()
        Return roots
    End Function

    ''' <summary>兜底：按步长采样 + 线性插值（与原采样口径一致），仅在三角网行走失败时使用。</summary>
    Private Function ScanRoots(px As Double, py As Double, ux As Double, uy As Double,
                               segLen As Double, za As Double, zb As Double,
                               stepLen As Double, model As TerrainModel) As List(Of Double)
        Dim roots As New List(Of Double)()
        If stepLen <= 0.0 Then stepLen = 0.5
        Dim fPrev As Double = Double.NaN
        Dim rPrev As Double = 0.0
        Dim g0 As Double? = model.ElevateAtD(px, py, False)
        If g0.HasValue AndAlso Not Double.IsNaN(g0.Value) Then fPrev = za - g0.Value

        Dim r As Double = stepLen
        Do While r < segLen - Z_TOL
            ScanOne(px, py, ux, uy, segLen, za, zb, r, model, roots, fPrev, rPrev)
            r += stepLen
        Loop
        ScanOne(px, py, ux, uy, segLen, za, zb, segLen, model, roots, fPrev, rPrev)
        roots.Sort()
        Return roots
    End Function

    ''' <summary>兜底采样的单点判定：零点命中直接记，变号则线性插值记根。</summary>
    Private Sub ScanOne(px As Double, py As Double, ux As Double, uy As Double,
                        segLen As Double, za As Double, zb As Double, r As Double,
                        model As TerrainModel, roots As List(Of Double),
                        ByRef fPrev As Double, ByRef rPrev As Double)
        If r > segLen Then r = segLen
        Dim g As Double? = model.ElevateAtD(px + ux * r, py + uy * r, False)
        If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Return
        Dim zD As Double = za + (zb - za) * (r / segLen)
        Dim f As Double = zD - g.Value
        If Math.Abs(f) <= Z_FTOL Then
            roots.Add(r)
        ElseIf Not Double.IsNaN(fPrev) AndAlso Math.Abs(fPrev) > Z_FTOL AndAlso
               ((fPrev < 0.0 AndAlso f > 0.0) OrElse (fPrev > 0.0 AndAlso f < 0.0)) Then
            roots.Add(rPrev + (r - rPrev) * fPrev / (fPrev - f))
        End If
        rPrev = r : fPrev = f
    End Sub

End Module
