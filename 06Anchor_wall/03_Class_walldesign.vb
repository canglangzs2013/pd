Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 锚杆挡墙命令：mgjs  纵断面设计计算（对应桩 expjs）
''' 读取 mgexp 导出的 xlsx（设计顶纵线 / 设计底纵线 / 起讫位置），录入肋柱宽度 PW、
''' 肋柱间距 PD、冠梁高度 GH、锚杆间距 MD、顶/底锚杆净距 T_min_dis / B_min_dis；
''' 按间距布肋柱并插值计算顶/底高程与锚杆数量、间距串，覆盖保存肋柱数据。
''' 除 top_anchor_y 为首锚标高（Decimal，已向下 0.5m 取整）外，各 DataTable 列类型均为 Decimal。
''' </summary>
Public Class Class_walldesign

    Private Const Eps As Double = 0.00000001

    <CommandMethod("mgjs")>
    Public Sub DesignWall()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "锚杆挡墙纵断面设计计算 mgjs")

        Try
            ' 1. 选择立面数据文件
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = prefix_name & "选择锚杆挡墙立面数据文件（命令1导出）"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim filePath As String = ofd.FileName

            Dim ds As System.Data.DataSet = Read_Xlsx_To_DataSet(filePath)
            Dim dtYt As System.Data.DataTable = GetSheet(ds, "设计顶纵线")
            Dim dtYb As System.Data.DataTable = GetSheet(ds, "设计底纵线")
            Dim dtSE As System.Data.DataTable = GetSheet(ds, "起讫位置")

            If dtYt Is Nothing OrElse dtYb Is Nothing OrElse dtSE Is Nothing Then
                ed.WriteMessage(vbLf & "数据文件缺少 设计顶纵线 / 设计底纵线 / 起讫位置 工作表，命令退出。")
                Return
            End If

            Dim xStart As Decimal? = ToDec(Cell(dtSE.Rows(0), "x_start"))
            Dim xEnd As Decimal? = ToDec(Cell(dtSE.Rows(0), "x_end"))
            If Not xStart.HasValue OrElse Not xEnd.HasValue OrElse xEnd.Value <= xStart.Value Then
                ed.WriteMessage(vbLf & "起讫位置数据无效，命令退出。")
                Return
            End If

            ' 2. 录入肋柱宽度、间距、冠梁高度、锚杆间距、顶/底净距
            Dim pw As Double = PromptHelper.GetDouble(ed, "肋柱宽度 PW（m）", 0.4)
            If Double.IsNaN(pw) Then Return
            Dim pd As Double = PromptHelper.GetDouble(ed, "肋柱间距 PD（m）", 2.5)
            If Double.IsNaN(pd) OrElse pd <= Eps Then
                ed.WriteMessage(vbLf & "肋柱间距必须大于 0，命令退出。") : Return
            End If
            Dim gh As Double = PromptHelper.GetDouble(ed, "冠梁高度 GH（m）", 0.3)
            If Double.IsNaN(gh) Then Return
            Dim md As Double = PromptHelper.GetDouble(ed, "锚杆间距 MD（m）", 2.5)
            If Double.IsNaN(md) Then Return
            Dim mSlope As Double = PromptHelper.GetDouble(ed, "面坡坡率 1:m（m）", 0.05)
            If Double.IsNaN(mSlope) OrElse mSlope < 0 Then
                ed.WriteMessage(vbLf & "面坡坡率不能为负，命令退出。") : Return
            End If
            Dim tMin As Double = PromptHelper.GetDouble(ed, "最上方锚杆距肋柱顶最小距离 T_min_dis（m）", 0.5)
            If Double.IsNaN(tMin) Then Return
            Dim bMin As Double = PromptHelper.GetDouble(ed, "最下方锚杆距地面最小距离 B_min_dis（m）", 0.5)
            If Double.IsNaN(bMin) Then Return
            Dim modeStr As String = PromptHelper.GetChoice(ed, "锚杆布置方式：1=自下而上(与地面线平行) 2=自上而下(与顶梁平行) 3=横平竖直",
                                                           New String() {"1", "2", "3"}, 1)
            If modeStr = "" Then Return
            Dim anchorMode As AnchorMode = CType(Integer.Parse(modeStr, CultureInfo.InvariantCulture), AnchorMode)
            ' 方式3 横平竖直按肋柱顶下推对齐排线，不使用起始距离；仅方式1/2 录入
            Dim dsStart As Double = 0.0
            If anchorMode <> AnchorMode.Aligned Then
                dsStart = PromptHelper.GetDouble(ed, "起始锚杆距地面线/肋柱顶距离 dis_start（m）", 1.0)
                If Double.IsNaN(dsStart) Then Return
            End If

            Dim lbDbl As Double = PromptHelper.GetDouble(ed, "基础埋深 lb（m）", 0.5)
            If Double.IsNaN(lbDbl) Then Return

            Dim dPW As Decimal = CDec(pw)
            Dim dPD As Decimal = CDec(pd)
            Dim dGH As Decimal = CDec(gh)
            Dim dMD As Decimal = CDec(md)
            Dim dTMin As Decimal = CDec(tMin)
            Dim dBMin As Decimal = CDec(bMin)
            Dim dM As Decimal = CDec(mSlope)
            Dim dDisStart As Decimal = CDec(dsStart)
            Dim dLb As Decimal = CDec(lbDbl)
            ' 斜面系数：立面长度/面积 × k = 斜面长度/面积
            Dim kSlope As Decimal = CDec(Math.Sqrt(1.0 + mSlope * mSlope))

            ' 3. 初始化肋柱数据表（PW/PD/GH/MD/T/B 与锚杆结果随每行保存）
            Dim dtMgdq As New System.Data.DataTable("肋柱设计数据")
            dtMgdq.Columns.Add("x", GetType(Decimal))
            dtMgdq.Columns.Add("PW", GetType(Decimal))
            dtMgdq.Columns.Add("PD", GetType(Decimal))
            dtMgdq.Columns.Add("GH", GetType(Decimal))
            dtMgdq.Columns.Add("MD", GetType(Decimal))
            dtMgdq.Columns.Add("面坡坡率", GetType(Decimal))
            dtMgdq.Columns.Add("yt_sqx", GetType(Decimal))
            dtMgdq.Columns.Add("y_pile_top", GetType(Decimal))
            dtMgdq.Columns.Add("yb_sqx", GetType(Decimal))
            dtMgdq.Columns.Add("La", GetType(Decimal))
            dtMgdq.Columns.Add("Lb", GetType(Decimal))
            dtMgdq.Columns.Add("L", GetType(Decimal))
            dtMgdq.Columns.Add("y_pile_bot", GetType(Decimal))
            dtMgdq.Columns.Add("T_min_dis", GetType(Decimal))
            dtMgdq.Columns.Add("B_min_dis", GetType(Decimal))
            dtMgdq.Columns.Add("anchor_num", GetType(Decimal))
            dtMgdq.Columns.Add("top_anchor_y", GetType(Decimal))
            dtMgdq.Columns.Add("anchor_mode", GetType(Integer))
            dtMgdq.Columns.Add("dis_start", GetType(Decimal))
            dtMgdq.Columns.Add("面板面积", GetType(Decimal))
            dtMgdq.Columns.Add("左边线顶y", GetType(Decimal))
            dtMgdq.Columns.Add("右边线顶y", GetType(Decimal))

            ' 4. 按间距布肋柱并插值计算、布置锚杆
            Dim ribCount As Integer = 0
            Dim lastX As Decimal = xStart.Value
            Dim x As Decimal = xStart.Value
            Dim yFirstAnchor As Decimal? = Nothing   ' 方式3 横平竖直：首柱首锚高程，跨肋柱共享
            While x <= xEnd.Value + CDec(Eps)
                ribCount += AddRib(dtYt, dtYb, dtMgdq, x, dPW, dPD, dGH, dMD, dTMin, dBMin, dM,
                                   dLb, anchorMode, dDisStart, yFirstAnchor)
                lastX = x
                x += dPD
            End While
            ' 末端不足一个间距时，补最后一根到终止位置
            If ribCount > 0 AndAlso xEnd.Value - lastX > CDec(Eps) Then
                ribCount += AddRib(dtYt, dtYb, dtMgdq, xEnd.Value, dPW, dPD, dGH, dMD, dTMin, dBMin, dM,
                                   dLb, anchorMode, dDisStart, yFirstAnchor)
            End If

            If ribCount = 0 Then
                ed.WriteMessage(vbLf & "没有可计算的肋柱，命令退出。")
                Return
            End If

            ' 5. 生成冠梁顶/底折线顶点表（设计几何数据，绘图端只读表画线）
            Dim dtGLtop As System.Data.DataTable, dtGLbot As System.Data.DataTable
            BuildBeamTables(dtYt, dtMgdq, dGH, dtGLtop, dtGLbot)

            ' 6. 肋柱左右边线顶 y：在冠梁底表插值；缺值取肋柱顶 y_pile_top
            Dim rows As System.Data.DataRowCollection = dtMgdq.Rows
            Dim half As Decimal = dPW / 2D
            For Each r As System.Data.DataRow In rows
                Dim xL As Decimal = CDec(r("x")) - half
                Dim xR As Decimal = CDec(r("x")) + half
                Dim yTop As Decimal = CDec(r("y_pile_top"))
                r("左边线顶y") = Math.Round(If(InterpHelper.Interp(dtGLbot, xL).HasValue, InterpHelper.Interp(dtGLbot, xL).Value, yTop), 4)
                r("右边线顶y") = Math.Round(If(InterpHelper.Interp(dtGLbot, xR).HasValue, InterpHelper.Interp(dtGLbot, xR).Value, yTop), 4)
            Next

            ' 7. 相邻肋柱间面板（梯形）面积：前肋柱右边线 ~ 后肋柱左边线，左右边平行
            Dim lenFace As Decimal = 0D, anchorSum As Decimal = 0D, panelFace As Decimal = 0D
            For Each r As System.Data.DataRow In rows
                lenFace += CDec(r("L"))
                anchorSum += CDec(r("anchor_num"))
                r("面板面积") = 0D
            Next
            For i As Integer = 0 To rows.Count - 2
                Dim r1 As System.Data.DataRow = rows(i), r2 As System.Data.DataRow = rows(i + 1)
                Dim w As Decimal = CDec(r2("x")) - CDec(r1("x")) - CDec(r1("PW"))
                If w <= 0 Then Continue For
                Dim h1 As Decimal = CDec(r1("yt_sqx")) - CDec(r1("yb_sqx"))
                Dim h2 As Decimal = CDec(r2("yt_sqx")) - CDec(r2("yb_sqx"))
                Dim area As Decimal = (h1 + h2) / 2D * w
                r1("面板面积") = Math.Round(area, 4)
                panelFace += area
            Next

            ' 8. 工程量汇总表 dt_mgdq_sum：number 为斜面量，备忘记立面量
            Dim beamLen As Decimal = PolylineLength(dtGLtop)
            Dim dtSum As New System.Data.DataTable("dt_mgdq_sum")
            dtSum.Columns.Add("id", GetType(Integer))
            dtSum.Columns.Add("name", GetType(String))
            dtSum.Columns.Add("number", GetType(Decimal))
            dtSum.Columns.Add("备忘", GetType(String))
            Dim sid As Integer = 1
            AddSum(dtSum, sid, "肋柱汇总长度", Math.Round(lenFace * kSlope, 4), "已考虑斜率，立面长度 " & Fmt(lenFace))
            AddSum(dtSum, sid, "冠梁汇总长度", Math.Round(beamLen, 4), "")
            AddSum(dtSum, sid, "锚杆汇总数量", anchorSum, "")

            ' 逐排统计锚杆：取单根肋柱锚杆数量最大值为排数；第 n 排计入 anchor_num ≥ n 的肋柱（自下而上，最底部为第 1 排）
            Dim maxNum As Integer = 0
            For Each r As System.Data.DataRow In rows
                Dim an As Integer = CInt(CDec(r("anchor_num")))
                If an > maxNum Then maxNum = an
            Next
            For n As Integer = 1 To maxNum
                Dim cnt As Decimal = 0D
                For Each r As System.Data.DataRow In rows
                    If CInt(CDec(r("anchor_num"))) >= n Then cnt += 1D
                Next
                AddSum(dtSum, sid, "第" & n & "排锚杆", cnt, "自下而上，最底部锚杆为第1排")
            Next

            AddSum(dtSum, sid, "砼面板汇总面积", Math.Round(panelFace * kSlope, 4), "已考虑斜率，立面面积 " & Fmt(panelFace))

            ' 9. 覆盖保存：肋柱设计数据 + 工程量汇总 + 冠梁顶/底 + 顶/底纵线 + 起讫位置
            ds.Tables.Remove(dtYt)
            ds.Tables.Remove(dtYb)
            ds.Tables.Remove(dtSE)

            Dim dsOut As New System.Data.DataSet()
            Dim names As New ArrayList()
            dsOut.Tables.Add(dtMgdq) : names.Add("肋柱设计数据")
            dsOut.Tables.Add(dtSum) : names.Add("工程量汇总")
            dsOut.Tables.Add(dtGLtop) : names.Add("冠梁顶")
            dsOut.Tables.Add(dtGLbot) : names.Add("冠梁底")
            dsOut.Tables.Add(dtYt) : names.Add("设计顶纵线")
            dsOut.Tables.Add(dtYb) : names.Add("设计底纵线")
            dsOut.Tables.Add(dtSE) : names.Add("起讫位置")

            If Export_dataset_to_excel(dsOut, filePath, names) Then
                ed.WriteMessage(vbLf & "计算完成，共 " & ribCount & " 根肋柱，已覆盖保存：" & filePath)
            Else
                ed.WriteMessage(vbLf & "保存失败，文件可能被占用：" & filePath)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "计算出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>插值计算一根肋柱的高程、长度与锚杆布置，写入肋柱数据表；成功返回 1。</summary>
    Private Function AddRib(dtYt As System.Data.DataTable, dtYb As System.Data.DataTable,
                             dtMgdq As System.Data.DataTable,
                             x As Decimal, PW As Decimal, PD As Decimal, GH As Decimal,
                             MD As Decimal, TMin As Decimal, BMin As Decimal, M As Decimal,
                             lbFixed As Decimal,
                             mode As AnchorMode, disStart As Decimal,
                             ByRef yFirstAnchor As Decimal?) As Integer
        Dim yt As Decimal? = InterpHelper.Interp(dtYt, x)
        Dim yb As Decimal? = InterpHelper.Interp(dtYb, x)
        If Not yt.HasValue OrElse Not yb.HasValue Then Return 0

        Dim yTop As Decimal = Math.Round(yt.Value - GH, 4)   ' 肋柱顶高程（与写表一致）
        Dim ybGround As Decimal = Math.Round(yb.Value, 4)    ' 嵌固/地面高程（与写表一致）
        Dim La As Decimal = yTop - ybGround                  ' 自由段长度
        Dim Lb As Decimal = lbFixed   ' 基础埋深（直接录入值）
        Dim L As Decimal = La + Lb                            ' 肋柱长度
        Dim yBot As Decimal = Math.Round(yTop - L, 4)       ' 肋柱底高程

        ' 锚杆布置：按所选方式搜索标高，得数量与首锚标高
        Dim anchor As AnchorResult = WallAnchorHelper.CalcAnchorsByMode(mode, yTop, yt.Value,
                                                                        ybGround, MD, TMin, BMin,
                                                                        disStart, yFirstAnchor)

        Dim dr As System.Data.DataRow = dtMgdq.NewRow()
        dr("x") = Math.Round(x, 4)
        dr("PW") = Math.Round(PW, 4)
        dr("PD") = Math.Round(PD, 4)
        dr("GH") = Math.Round(GH, 4)
        dr("MD") = Math.Round(MD, 4)
        dr("面坡坡率") = Math.Round(M, 4)
        dr("yt_sqx") = Math.Round(yt.Value, 4)
        dr("y_pile_top") = yTop
        dr("yb_sqx") = ybGround
        dr("La") = Math.Round(La, 4)
        dr("Lb") = Math.Round(Lb, 4)
        dr("L") = Math.Round(L, 4)
        dr("y_pile_bot") = yBot
        dr("T_min_dis") = Math.Round(TMin, 4)
        dr("B_min_dis") = Math.Round(BMin, 4)
        dr("anchor_num") = anchor.Count
        dr("top_anchor_y") = If(anchor.Count > 0, Math.Round(anchor.Elevations(0), 4), 0D)
        dr("anchor_mode") = CInt(mode)
        dr("dis_start") = Math.Round(disStart, 4)
        dtMgdq.Rows.Add(dr)
        Return 1
    End Function

    ' ====================== 数据辅助 ======================

    ''' <summary>向汇总表追加一行工程量。</summary>
    Private Shared Sub AddSum(dtSum As System.Data.DataTable, ByRef id As Integer,
                              name As String, num As Decimal, memo As String)
        Dim dr As System.Data.DataRow = dtSum.NewRow()
        dr("id") = id
        dr("name") = name
        dr("number") = num
        dr("备忘") = memo
        dtSum.Rows.Add(dr)
        id += 1
    End Sub

    ''' <summary>生成冠梁顶/底折线顶点表：首柱左边线起、末柱右边线止，顶高程取顶纵线插值，底=顶−GH。</summary>
    Private Sub BuildBeamTables(dtYt As System.Data.DataTable, dtMgdq As System.Data.DataTable, GH As Decimal,
                                ByRef dtGLtop As System.Data.DataTable, ByRef dtGLbot As System.Data.DataTable)
        dtGLtop = New System.Data.DataTable("冠梁顶")
        dtGLtop.Columns.Add("ID", GetType(Integer))
        dtGLtop.Columns.Add("x", GetType(Decimal))
        dtGLtop.Columns.Add("y", GetType(Decimal))
        dtGLbot = New System.Data.DataTable("冠梁底")
        dtGLbot.Columns.Add("ID", GetType(Integer))
        dtGLbot.Columns.Add("x", GetType(Decimal))
        dtGLbot.Columns.Add("y", GetType(Decimal))

        Dim rows As System.Data.DataRowCollection = dtMgdq.Rows
        Dim half As Decimal = CDec(rows(0)("PW")) / 2D
        Dim xL As Decimal = CDec(rows(0)("x")) - half
        Dim xR As Decimal = CDec(rows(rows.Count - 1)("x")) + half
        Dim topL As Decimal = If(InterpHelper.Interp(dtYt, xL).HasValue, InterpHelper.Interp(dtYt, xL).Value, CDec(rows(0)("yt_sqx")))
        Dim topR As Decimal = If(InterpHelper.Interp(dtYt, xR).HasValue, InterpHelper.Interp(dtYt, xR).Value, CDec(rows(rows.Count - 1)("yt_sqx")))

        Dim pts As New List(Of BeamPt)()
        pts.Add(New BeamPt(xL, topL, topL - GH))
        For Each r As System.Data.DataRow In rows
            pts.Add(New BeamPt(CDec(r("x")), CDec(r("yt_sqx")), CDec(r("yt_sqx")) - GH))
        Next
        pts.Add(New BeamPt(xR, topR, topR - GH))

        For i As Integer = 0 To pts.Count - 1
            Dim rt As System.Data.DataRow = dtGLtop.NewRow()
            rt("ID") = i : rt("x") = Math.Round(pts(i).X, 4) : rt("y") = Math.Round(pts(i).TopY, 4)
            dtGLtop.Rows.Add(rt)
            Dim rb As System.Data.DataRow = dtGLbot.NewRow()
            rb("ID") = i : rb("x") = Math.Round(pts(i).X, 4) : rb("y") = Math.Round(pts(i).BotY, 4)
            dtGLbot.Rows.Add(rb)
        Next
    End Sub

    ''' <summary>折线表(x/y)逐段求长度，返回 Decimal。</summary>
    Private Shared Function PolylineLength(dt As System.Data.DataTable) As Decimal
        Dim pts As New List(Of PointD)()
        For Each r As System.Data.DataRow In dt.Rows
            Dim s As Decimal? = ToDec(Cell(r, "x")), v As Decimal? = ToDec(Cell(r, "y"))
            If s.HasValue AndAlso v.HasValue Then pts.Add(New PointD(s.Value, v.Value))
        Next
        If pts.Count < 2 Then Return 0D
        Dim len As Decimal = 0D
        For i As Integer = 1 To pts.Count - 1
            Dim dx As Double = CDbl(pts(i).S - pts(i - 1).S)
            Dim dy As Double = CDbl(pts(i).V - pts(i - 1).V)
            len += CDec(Math.Sqrt(dx * dx + dy * dy))
        Next
        Return len
    End Function

    Private Shared Function GetSheet(ds As System.Data.DataSet, name As String) As System.Data.DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As System.Data.DataTable In ds.Tables
            If String.Equals(t.TableName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    Private Shared Function Cell(r As System.Data.DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As System.Data.DataColumn In r.Table.Columns
                If c.ColumnName.EndsWith(col, StringComparison.OrdinalIgnoreCase) Then
                    idx = c.Ordinal
                    Exit For
                End If
            Next
        End If
        If idx < 0 Then Return ""
        Dim v As Object = r(idx)
        If v Is Nothing OrElse v Is System.DBNull.Value Then Return ""
        Return v.ToString()
    End Function

    Private Shared Function ToDec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

    Private Shared Function Fmt(v As Double) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

    Private Structure PointD
        Public S As Decimal
        Public V As Decimal
        Public Sub New(s As Decimal, v As Decimal)
            Me.S = s
            Me.V = v
        End Sub
    End Structure

    Private Class BeamPt
        Public X As Decimal
        Public TopY As Decimal
        Public BotY As Decimal
        Public Sub New(x As Decimal, topY As Decimal, botY As Decimal)
            Me.X = x
            Me.TopY = topY
            Me.BotY = botY
        End Sub
    End Class

End Class

