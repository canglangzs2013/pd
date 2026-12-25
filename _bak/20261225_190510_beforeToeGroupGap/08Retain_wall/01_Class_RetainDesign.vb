Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.Data
Imports System.Globalization
Imports System.IO
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices

''' <summary>
''' 重力式挡墙纵断面设计计算命令：rwjs。
''' 读入「顶纵线 / 底纵线 / 起讫位置」三表，依次生成：
''' dt_section 分段 → dt_fgx 分割线 → dt_dq_ini 挡墙初始成果 → dt_dq_final 挡墙最终成果 → 纵断面桩号表 → dt_sum 工程量汇总，
''' 连同档高库与原始线位另存结果 xlsx。倾斜墙顶段本期不设挡墙，仅在分段表记录类型。
''' </summary>
Public Class Class_RetainDesign

    <CommandMethod("RWCAL")>
    Public Sub DesignRetainWall()
        Dim doc As Document = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed = doc.Editor
        ed.WriteMessage(vbLf & app_name & "挡墙纵断面设计计算 rwjs")

        Dim openDlg As New OpenFileDialog()
        openDlg.Filter = "Excel 文件(*.xlsx)|*.xlsx"
        openDlg.Title = prefix_name & "选择挡墙纵断面数据文件"
        If openDlg.ShowDialog() <> DialogResult.OK Then Return
        Dim srcPath As String = openDlg.FileName

        Dim dsIn As DataSet = Read_Xlsx_To_DataSet(srcPath)
        Dim dtTop As DataTable = GetTable(dsIn, "顶纵线")
        Dim dtBot As DataTable = GetTable(dsIn, "底纵线")
        Dim dtRange As DataTable = GetTable(dsIn, "起讫位置")
        If dtTop Is Nothing OrElse dtBot Is Nothing OrElse dtRange Is Nothing OrElse
           dtTop.Rows.Count < 2 OrElse dtBot.Rows.Count < 2 OrElse dtRange.Rows.Count = 0 Then
            ed.WriteMessage(vbLf & "数据缺少「顶纵线 / 底纵线 / 起讫位置」表或点数不足，命令退出。") : Return
        End If
        dtTop.TableName = "顶纵线"
        dtBot.TableName = "底纵线"

        Dim xStart As Decimal = Parse(Cell(dtRange.Rows(0), "x_start"))
        Dim xEnd As Decimal = Parse(Cell(dtRange.Rows(0), "x_end"))
        If xEnd - xStart <= WallGradeHelper.Eps Then
            ed.WriteMessage(vbLf & "起讫位置无效，命令退出。") : Return
        End If

        WallGradeHelper.ResetFallbackWarnings()

        Dim dtSection As DataTable = BuildSections(dtTop, dtBot, xStart, xEnd)
        Dim dtFgx As DataTable = BuildFgx(dtTop, dtBot, dtSection)
        Dim dtIni As DataTable = BuildIni(dtFgx)
        Dim dtFinal As DataTable = BuildFinal(dtIni, xStart, dtTop)
        AssignWallNames(dtFinal)
        Dim dtStation As DataTable = BuildStationTable(dtFinal, xStart)
        Dim dtSum As DataTable = BuildSum(dtFinal)

        Dim dsOut As New DataSet()
        dsOut.Tables.Add(dtSection)
        dsOut.Tables.Add(dtFgx)
        dsOut.Tables.Add(dtIni)
        dsOut.Tables.Add(dtFinal)
        dsOut.Tables.Add(dtStation)
        dsOut.Tables.Add(dtSum)
        dsOut.Tables.Add(dtTop.Copy())
        dsOut.Tables.Add(dtBot.Copy())
        dsOut.Tables.Add(dtRange.Copy())

        ' 直接覆盖所选原文件，不弹保存位置选择框
        Dim outPath As String = srcPath

        Dim names As New ArrayList()
        For Each t As DataTable In dsOut.Tables
            names.Add(t.TableName)
        Next
        If Not Export_dataset_to_excel(dsOut, outPath, names) Then
            ed.WriteMessage(vbLf & "成果保存失败：" & ExportLastError) : Return
        End If
        ed.WriteMessage(vbLf & prefix_name & "分段 " & dtSection.Rows.Count & " 段，挡墙 " &
                        dtFinal.Rows.Count & " 道，成果已保存。")

        Dim fallbacks As List(Of Decimal) = WallGradeHelper.FallbackItems()
        If fallbacks.Count > 0 Then
            Dim maxH As Decimal = fallbacks.Max()
            Dim maxG As Decimal = WallGradeHelper.MaxGrade()
            MessageBox.Show($"没有挡墙高度满足「挡墙高度 - 基础埋深 >= {maxH:0.###}」，共 {fallbacks.Count} 处超差，已按最大高度 {maxG:0.###} 兜底。" & vbCrLf &
                            "请检查地形高差，或用 rwcfg 在挡墙高度列表中补充更大的挡墙高度。",
                            "挡墙高度不足", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End If

    End Sub

    ' ---------------- 一、挡墙分段 ----------------

    Private Function BuildSections(dtTop As DataTable, dtBot As DataTable, x0 As Decimal, x1 As Decimal) As DataTable
        Dim dt As New DataTable("挡墙分段")
        dt.Columns.Add("分段号", GetType(Integer))
        dt.Columns.Add("x_start", GetType(Decimal))
        dt.Columns.Add("x_end", GetType(Decimal))
        dt.Columns.Add("长度L", GetType(Decimal))
        dt.Columns.Add("类型", GetType(String))

        Dim t As Decimal = Module_declear_dq.MinRetainHeight
        Dim break As New SortedSet(Of Decimal)()
        break.Add(x0) : break.Add(x1)
        AddRange(break, dtTop, x0, x1)
        AddRange(break, dtBot, x0, x1)
        For Each ix As Decimal In IntersectXThreshold(dtTop, dtBot, x0, x1, t)
            If ix > x0 AndAlso ix < x1 Then break.Add(ix)
        Next

        Dim arr As List(Of Decimal) = break.ToList()

        ' 阈值交点把全线切成 ≥t 保留段与 <t 放弃段（挖方、低填方一并放弃）；
        ' 相邻同类型保留区间合并为同一分段；放弃段跳过时，前后保留段不得跨段合并。
        Dim runs As New List(Of SectionRun)()
        Dim skipped As Boolean = False
        For i As Integer = 0 To arr.Count - 2
            Dim xa As Decimal = arr(i), xb As Decimal = arr(i + 1)
            If xb - xa <= WallGradeHelper.Eps Then Continue For
            Dim mid As Decimal = (xa + xb) / 2D
            Dim h As Decimal = Y(dtTop, mid) - Y(dtBot, mid)
            If h < t - WallGradeHelper.Eps Then
                skipped = True : Continue For   ' 低于支挡阈值：挖方或低填方，不设挡墙
            End If
            Dim slope As Decimal = (Y(dtTop, xb) - Y(dtTop, xa)) / (xb - xa)
            Dim type As String = If(Math.Abs(slope) <= WallGradeHelper.Eps, "水平", "倾斜")

            If runs.Count > 0 AndAlso Not skipped AndAlso runs(runs.Count - 1).Type = type Then
                Dim r As SectionRun = runs(runs.Count - 1)
                r.XEnd = xb
                runs(runs.Count - 1) = r
            Else
                runs.Add(New SectionRun(xa, xb, type))
            End If
            skipped = False
        Next

        Dim secNo As Integer = 0
        For Each run As SectionRun In runs
            Dim dr As DataRow = dt.NewRow()
            dr("分段号") = secNo
            dr("x_start") = run.XStart
            dr("x_end") = run.XEnd
            dr("长度L") = run.XEnd - run.XStart
            dr("类型") = run.Type
            dt.Rows.Add(dr)
            secNo += 1
        Next
        Return dt
    End Function

    ''' <summary>收集线位落在 (x0,x1) 内的折点 X。</summary>
    Private Sub AddRange(break As SortedSet(Of Decimal), dt As DataTable, x0 As Decimal, x1 As Decimal)
        For Each r As DataRow In dt.Rows
            Dim x As Decimal = Parse(Cell(r, "x"))
            If x > x0 AndAlso x < x1 Then break.Add(x)
        Next
    End Sub

    ''' <summary>求设线与地线高差等于阈值 t 的交点 X：沿原始折点分段，端点差值变号后线性插值；t=0 即填挖零点。</summary>
    Private Function IntersectXThreshold(dtTop As DataTable, dtBot As DataTable, x0 As Decimal, x1 As Decimal, t As Decimal) As List(Of Decimal)
        Dim res As New List(Of Decimal)()
        Dim break As New SortedSet(Of Decimal)()
        break.Add(x0) : break.Add(x1)
        AddRange(break, dtTop, x0, x1)
        AddRange(break, dtBot, x0, x1)
        Dim arr As List(Of Decimal) = break.ToList()

        Dim fa As Decimal = Y(dtTop, arr(0)) - Y(dtBot, arr(0)) - t
        For i As Integer = 1 To arr.Count - 1
            Dim xb As Decimal = arr(i)
            Dim fb As Decimal = Y(dtTop, xb) - Y(dtBot, xb) - t
            If Math.Abs(fa) <= WallGradeHelper.Eps Then
                AddUnique(res, arr(i - 1))
            ElseIf Math.Abs(fb) <= WallGradeHelper.Eps Then
                AddUnique(res, xb)
            ElseIf (fa > 0D) <> (fb > 0D) Then
                Dim xc As Decimal = arr(i - 1) - fa * (xb - arr(i - 1)) / (fb - fa)
                AddUnique(res, xc)
            End If
            fa = fb
        Next
        Return res
    End Function

    Private Sub AddUnique(lst As List(Of Decimal), x As Decimal)
        For Each v As Decimal In lst
            If Math.Abs(v - x) <= WallGradeHelper.Eps Then Return
        Next
        lst.Add(x)
    End Sub

    ' ---------------- 二、挡墙分割线 ----------------

    Private Function BuildFgx(dtTop As DataTable, dtBot As DataTable, dtSection As DataTable) As DataTable
        Dim dt As New DataTable("挡墙分割线")
        dt.Columns.Add("分段号", GetType(Integer))
        dt.Columns.Add("id", GetType(Integer))
        dt.Columns.Add("x", GetType(Decimal))
        dt.Columns.Add("y_sqx_top", GetType(Decimal))
        dt.Columns.Add("y_sqx_bot", GetType(Decimal))
        dt.Columns.Add("类型", GetType(String))
        dt.Columns.Add("h_sqx", GetType(Decimal))
        dt.Columns.Add("dh_fgx_dq", GetType(Decimal))
        dt.Columns.Add("dh_fgx_f", GetType(Decimal))
        dt.Columns.Add("y_dq_fgx_bot", GetType(Decimal))

        Dim id As Integer = 0
        For Each sec As DataRow In dtSection.Rows
            Dim secNo As Integer = CInt(sec("分段号"))
            If CStr(sec("类型")) = "倾斜" Then Continue For   ' 倾斜墙顶段本期不设挡墙
            Dim xa As Decimal = CDec(sec("x_start")), xb As Decimal = CDec(sec("x_end"))
            ' 先插强制线（大挡墙起终点），再插普通线；普通线距任一强制线小于步长则跳过
            Dim forced As New List(Of Decimal) From {xa, xb}
            Dim normals As New List(Of Decimal)()
            Dim x As Decimal = xa + WallGradeHelper.DivStep
            While x < xb - WallGradeHelper.Eps
                Dim nearForced As Boolean = forced.Any(Function(f) Math.Abs(x - f) < WallGradeHelper.DivStep)
                If Not nearForced Then normals.Add(x)
                x += WallGradeHelper.DivStep
            End While
            Dim xs As List(Of Decimal) = forced.Concat(normals).OrderBy(Function(v) v).ToList()

            For Each xi As Decimal In xs
                Dim yTop As Decimal = Y(dtTop, xi)
                Dim yBot As Decimal = Y(dtBot, xi)
                Dim h As Decimal = yTop - yBot
                Dim fallback As Boolean
                Dim grade As Decimal = WallGradeHelper.PickGrade(Math.Max(h, 0D), fallback)
                Dim f As Decimal = WallGradeHelper.FoundationOf(grade)
                Dim yWallBot As Decimal = yTop - grade
                Dim kind As String = If(Math.Abs(xi - xa) <= WallGradeHelper.Eps OrElse
                                        Math.Abs(xi - xb) <= WallGradeHelper.Eps, "强制", "普通")

                id += 1
                Dim dr As DataRow = dt.NewRow()
                dr("分段号") = secNo : dr("id") = id : dr("x") = xi
                dr("y_sqx_top") = yTop : dr("y_sqx_bot") = yBot
                dr("类型") = kind : dr("h_sqx") = h
                dr("dh_fgx_dq") = grade : dr("dh_fgx_f") = f : dr("y_dq_fgx_bot") = yWallBot
                dt.Rows.Add(dr)
            Next
        Next
        Return dt
    End Function

    ' ---------------- 三、挡墙初始化 ----------------

    Private Function BuildIni(dtFgx As DataTable) As DataTable
        Dim dt As New DataTable("挡墙初始成果")
        dt.Columns.Add("id", GetType(Integer))
        dt.Columns.Add("分段号", GetType(Integer))
        dt.Columns.Add("x_start", GetType(Decimal))
        dt.Columns.Add("x_end", GetType(Decimal))
        dt.Columns.Add("挡墙长度L", GetType(Decimal))
        dt.Columns.Add("挡墙高度dh_dq", GetType(Decimal))
        dt.Columns.Add("挡墙基础高度dh_fgx_f", GetType(Decimal))
        dt.Columns.Add("挡墙底标高y_dq_bot", GetType(Decimal))
        dt.Columns.Add("起始线类型", GetType(String))
        dt.Columns.Add("终止线类型", GetType(String))

        Dim id As Integer = 0
        For Each secNo As Integer In SectionNos(dtFgx)
            Dim rows As List(Of DataRow) = dtFgx.AsEnumerable().
                Where(Function(r) CInt(r("分段号")) = secNo).
                OrderBy(Function(r) CDec(r("x"))).ToList()
            For i As Integer = 0 To rows.Count - 2
                Dim a As DataRow = rows(i), b As DataRow = rows(i + 1)
                ' 地形高差低于最小支挡高度的剖分线不设墙，不参与成墙（零点边界仍保留在分段表）
                If CDec(a("h_sqx")) < Module_declear_dq.MinRetainHeight - WallGradeHelper.Eps OrElse
                   CDec(b("h_sqx")) < Module_declear_dq.MinRetainHeight - WallGradeHelper.Eps Then Continue For
                Dim sel As DataRow = If(CDec(a("y_dq_fgx_bot")) <= CDec(b("y_dq_fgx_bot")), a, b)
                id += 1
                Dim dr As DataRow = dt.NewRow()
                dr("id") = id : dr("分段号") = secNo
                dr("x_start") = CDec(a("x")) : dr("x_end") = CDec(b("x"))
                dr("挡墙长度L") = CDec(b("x")) - CDec(a("x"))
                dr("挡墙高度dh_dq") = CDec(sel("dh_fgx_dq"))
                dr("挡墙基础高度dh_fgx_f") = CDec(sel("dh_fgx_f"))
                dr("挡墙底标高y_dq_bot") = CDec(sel("y_dq_fgx_bot"))
                dr("起始线类型") = CStr(a("类型"))
                dr("终止线类型") = CStr(b("类型"))
                dt.Rows.Add(dr)
            Next
        Next
        Return dt
    End Function

    ' ---------------- 四、挡墙合并 ----------------

    Private Function BuildFinal(dtIni As DataTable, refStart As Decimal, dtTop As DataTable) As DataTable
        Dim dt As New DataTable("挡墙最终成果")
        dt.Columns.Add("id", GetType(Integer))
        dt.Columns.Add("分段号", GetType(Integer))
        dt.Columns.Add("挡墙编号", GetType(Integer))
        dt.Columns.Add("x_start", GetType(Decimal))
        dt.Columns.Add("x_end", GetType(Decimal))
        dt.Columns.Add("起始桩号", GetType(Decimal))
        dt.Columns.Add("终止桩号", GetType(Decimal))
        dt.Columns.Add("挡墙高度dh_dq", GetType(Decimal))
        dt.Columns.Add("挡墙长度L", GetType(Decimal))
        dt.Columns.Add("挡墙基础高度dh_fgx_f", GetType(Decimal))
        dt.Columns.Add("挡墙底标高y_dq_bot", GetType(Decimal))
        dt.Columns.Add("起始挡墙顶高程", GetType(Decimal))
        dt.Columns.Add("终止挡墙顶高程", GetType(Decimal))
        dt.Columns.Add("挡墙分段名称", GetType(String))
        dt.Columns.Add("挡墙名称", GetType(String))

        Dim wallNo As Integer = 0
        Dim id As Integer = 0
        For Each secNo As Integer In SectionNos(dtIni)
            Dim rows As List(Of DataRow) = dtIni.AsEnumerable().
                Where(Function(r) CInt(r("分段号")) = secNo).
                OrderBy(Function(r) CDec(r("x_start"))).ToList()

            ' 初步分组：强制分割线必须作为分界；同组墙底标高差不超过阈值
            Dim prelim As New List(Of List(Of DataRow))()
            Dim cur As New List(Of DataRow)()
            For Each r As DataRow In rows
                If cur.Count > 0 Then
                    Dim prev As DataRow = cur(cur.Count - 1)
                    Dim forcedBoundary As Boolean =
                        CStr(prev("终止线类型")) = "强制" OrElse CStr(r("起始线类型")) = "强制"
                    Dim bot As Decimal = CDec(r("挡墙底标高y_dq_bot"))
                    Dim grpMin As Decimal = cur.Min(Function(x) CDec(x("挡墙底标高y_dq_bot")))
                    Dim grpMax As Decimal = cur.Max(Function(x) CDec(x("挡墙底标高y_dq_bot")))
                    Dim heightBoundary As Boolean =
                        Math.Max(grpMax, bot) - Math.Min(grpMin, bot) > Module_declear_dq.BotElevThreshold
                    If forcedBoundary OrElse heightBoundary Then
                        prelim.Add(cur)
                        cur = New List(Of DataRow)()
                    End If
                End If
                cur.Add(r)
            Next
            If cur.Count > 0 Then prelim.Add(cur)

            ' 短段处理：优先满足最小分段长度，其次才满足墙底标高差阈值；最多只回退调整前一分段
            Dim i As Integer = 0
            While i < prelim.Count
                Dim g As List(Of DataRow) = prelim(i)
                Dim len As Decimal = GroupLen(g)
                If len >= Module_declear_dq.MinSegmentLength Then
                    i += 1 : Continue While
                End If
                Dim startForced As Boolean = CStr(g(0)("起始线类型")) = "强制"
                Dim endForced As Boolean = CStr(g(g.Count - 1)("终止线类型")) = "强制"

                If startForced AndAlso endForced Then
                    ' 情况1：起止均为强制线，无法调整，保留短段
                    i += 1
                ElseIf startForced Then
                    ' 情况2：起始强制，仅统筹后一分段；不改动后一分段终止线，按剖分线逐行重划分分界
                    If i < prelim.Count - 1 Then
                        Dim nextGroup As List(Of DataRow) = prelim(i + 1)
                        Dim comb As List(Of DataRow) = g.Concat(nextGroup).ToList()
                        If GroupLen(comb) < 2D * Module_declear_dq.MinSegmentLength Then
                            ' 2.2 无论怎么统筹两段都难达标，合并为一道墙；放开阈值，不再受最小长度限制
                            g.AddRange(nextGroup)
                            prelim.RemoveAt(i + 1)
                        Else
                            ' 2.3 存在使前后两段均达标的分界点则重新划分；找不到则兜底合并
                            Dim split As Integer = -1
                            For k As Integer = 1 To comb.Count - 1
                                Dim frontLen As Decimal = CDec(comb(k - 1)("x_end")) - CDec(comb(0)("x_start"))
                                Dim backLen As Decimal = CDec(comb(comb.Count - 1)("x_end")) - CDec(comb(k)("x_start"))
                                If frontLen >= Module_declear_dq.MinSegmentLength AndAlso
                                   backLen >= Module_declear_dq.MinSegmentLength Then
                                    split = k
                                End If
                            Next
                            If split >= 0 Then
                                prelim(i) = comb.GetRange(0, split)
                                prelim(i + 1) = comb.GetRange(split, comb.Count - split)
                            Else
                                g.AddRange(nextGroup)
                                prelim.RemoveAt(i + 1)
                            End If
                        End If
                    End If
                    i += 1
                ElseIf endForced Then
                    ' 情况3：终止强制，仅统筹前一分段；不改动前一分段起始线，只调整其终止分界
                    If i > 0 Then
                        Dim prev As List(Of DataRow) = prelim(i - 1)
                        Dim comb As List(Of DataRow) = prev.Concat(g).ToList()
                        If GroupLen(comb) < 2D * Module_declear_dq.MinSegmentLength Then
                            ' 3.2 无论怎么统筹两段都难达标，合并为一道墙；放开阈值，不再受最小长度限制
                            prelim(i - 1).AddRange(g)
                            prelim.RemoveAt(i)
                        Else
                            ' 3.3 存在使左右两段均达标的分界点则重新划分，最多只回退前一分段；找不到则兜底合并
                            Dim split As Integer = -1
                            For k As Integer = 1 To comb.Count - 1
                                Dim leftLen As Decimal = CDec(comb(k - 1)("x_end")) - CDec(comb(0)("x_start"))
                                Dim rightLen As Decimal = CDec(comb(comb.Count - 1)("x_end")) - CDec(comb(k)("x_start"))
                                If leftLen >= Module_declear_dq.MinSegmentLength AndAlso
                                   rightLen >= Module_declear_dq.MinSegmentLength Then
                                    split = k
                                End If
                            Next
                            If split >= 0 Then
                                prelim(i - 1) = comb.GetRange(0, split)
                                prelim(i) = comb.GetRange(split, comb.Count - split)
                            Else
                                prelim(i - 1).AddRange(g)
                                prelim.RemoveAt(i)
                                Continue While
                            End If
                        End If
                    End If
                    i += 1
                Else
                    ' 无强制线：并入相邻组（优先向后，末段并入前组）
                    If i < prelim.Count - 1 Then
                        prelim(i + 1).InsertRange(0, g)
                        prelim.RemoveAt(i)
                    ElseIf i > 0 Then
                        prelim(i - 1).AddRange(g)
                        prelim.RemoveAt(i)
                    Else
                        i += 1
                    End If
                End If
            End While

            For Each g As List(Of DataRow) In prelim
                FlushGroup(dt, g, secNo, wallNo, id, refStart, dtTop)
                wallNo += 1
            Next
        Next
        Return dt
    End Function

    ''' <summary>分组水平长度（m）。</summary>
    Private Function GroupLen(group As List(Of DataRow)) As Decimal
        Return CDec(group(group.Count - 1)("x_end")) - CDec(group(0)("x_start"))
    End Function

    Private Sub FlushGroup(dt As DataTable, group As List(Of DataRow), secNo As Integer,
                           wallNo As Integer, ByRef id As Integer, refStart As Decimal, dtTop As DataTable)
        Dim sel As DataRow = group.OrderBy(Function(r) CDec(r("挡墙底标高y_dq_bot"))).First()
        Dim gStart As Decimal = CDec(group(0)("x_start"))
        Dim gEnd As Decimal = CDec(group(group.Count - 1)("x_end"))
        id += 1
        Dim dr As DataRow = dt.NewRow()
        dr("id") = id
        dr("分段号") = secNo
        dr("挡墙编号") = wallNo
        dr("x_start") = gStart
        dr("x_end") = gEnd
        dr("起始桩号") = Decimal.Round(gStart - refStart, 3, MidpointRounding.AwayFromZero)
        dr("终止桩号") = Decimal.Round(gEnd - refStart, 3, MidpointRounding.AwayFromZero)
        dr("挡墙高度dh_dq") = CDec(sel("挡墙高度dh_dq"))
        dr("挡墙长度L") = gEnd - gStart
        dr("挡墙基础高度dh_fgx_f") = CDec(sel("挡墙基础高度dh_fgx_f"))
        dr("挡墙底标高y_dq_bot") = CDec(sel("挡墙底标高y_dq_bot"))
        dr("起始挡墙顶高程") = Y(dtTop, gStart)
        dr("终止挡墙顶高程") = Y(dtTop, gEnd)
        dt.Rows.Add(dr)
    End Sub

    ' ---------------- 四之二、挡墙纵断面桩号表 ----------------

    ''' <summary>挡墙纵断面桩号表：分段起止（带标记文字）+ 各道挡墙起止桩号补挡墙分割点，桩号 4 位小数、按桩号升序。</summary>
    Private Function BuildStationTable(dtFinal As DataTable, refStart As Decimal) As DataTable
        Dim dt As New DataTable(SHEET_PROFILE_MARK)
        dt.Columns.Add("桩号", GetType(Decimal))
        dt.Columns.Add("类型", GetType(String))
        dt.Columns.Add("标记文字", GetType(String))

        ' 1. 每个挡墙分段首道墙起点为分段起始、末道墙终点为分段终止
        For Each g In dtFinal.AsEnumerable().GroupBy(Function(r) Cell(r, "挡墙分段名称"))
            Dim rows As List(Of DataRow) = g.OrderBy(Function(r) CDec(r("x_start"))).ToList()
            If rows.Count = 0 Then Continue For
            AddStationRow(dt, CDec(rows(0)("x_start")) - refStart, MT_SEG_START, g.Key & "挡墙设计起点")
            AddStationRow(dt, CDec(rows(rows.Count - 1)("x_end")) - refStart, MT_SEG_END, g.Key & "挡墙设计终点")
        Next

        ' 2. 各道挡墙起止桩号，桩号表里还没有的记为挡墙分割点
        For Each r As DataRow In dtFinal.Rows
            AddSplitStation(dt, CDec(r("x_start")) - refStart)
            AddSplitStation(dt, CDec(r("x_end")) - refStart)
        Next

        dt.DefaultView.Sort = "桩号 ASC"
        Return dt.DefaultView.ToTable()
    End Function

    ''' <summary>追加一行纵断面桩号（桩号按 4 位小数四舍五入）。</summary>
    Private Sub AddStationRow(dt As DataTable, station As Decimal, type As String, mark As String)
        Dim r As DataRow = dt.NewRow()
        r("桩号") = Math.Round(station, 4, MidpointRounding.AwayFromZero)
        r("类型") = type
        r("标记文字") = mark
        dt.Rows.Add(r)
    End Sub

    ''' <summary>桩号表尚无该桩号时追加挡墙分割点。</summary>
    Private Sub AddSplitStation(dt As DataTable, station As Decimal)
        Dim st As Decimal = Math.Round(station, 4, MidpointRounding.AwayFromZero)
        For Each r As DataRow In dt.Rows
            If Math.Abs(CDec(r("桩号")) - st) <= WallGradeHelper.Eps Then Return
        Next
        AddStationRow(dt, st, MT_SPLIT, "")
    End Sub

    ' ---------------- 五、工程汇总 ----------------

    Private Function BuildSum(dtFinal As DataTable) As DataTable
        Dim dt As New DataTable("工程汇总")
        dt.Columns.Add("挡墙高度", GetType(Decimal))
        dt.Columns.Add("挡墙长度", GetType(Decimal))
        If dtFinal.Rows.Count = 0 Then Return dt

        Dim groups = dtFinal.AsEnumerable().
            GroupBy(Function(r) CDec(r("挡墙高度dh_dq"))).
            OrderBy(Function(g) g.Key)
        For Each g In groups
            Dim dr As DataRow = dt.NewRow()
            dr("挡墙高度") = g.Key
            dr("挡墙长度") = g.Sum(Function(r) CDec(r("挡墙长度L")))
            dt.Rows.Add(dr)
        Next
        Dim drTotal As DataRow = dt.NewRow()
        drTotal("挡墙长度") = Convert.ToDecimal(dt.Compute("Sum(挡墙长度)", String.Empty))
        dt.Rows.Add(drTotal)
        Return dt
    End Function

    ' ---------------- 通用小助手 ----------------

    Private Function SectionNos(dt As DataTable) As List(Of Integer)
        Return dt.AsEnumerable().Select(Function(r) CInt(r("分段号"))).Distinct().OrderBy(Function(n) n).ToList()
    End Function

    ''' <summary>
    ''' 按成果表顺序赋展示名称：挡墙分段名称为分段出现顺序号（从 1 递增，非分段号）；
    ''' 挡墙名称 = 分段名称-段内序号，段内序号从 1 起、进入下一段重置。分段号/挡墙编号/id 保持不动。
    ''' </summary>
    Private Sub AssignWallNames(dt As DataTable)
        Dim secOrder As New Dictionary(Of Integer, Integer)()
        Dim inSecNo As New Dictionary(Of Integer, Integer)()
        Dim orderNo As Integer = 0
        For Each r As DataRow In dt.Rows
            Dim rawSec As Integer = CInt(r("分段号"))
            If Not secOrder.ContainsKey(rawSec) Then
                orderNo += 1
                secOrder(rawSec) = orderNo
                inSecNo(rawSec) = 0
            End If
            inSecNo(rawSec) += 1
            r("挡墙分段名称") = secOrder(rawSec).ToString()
            r("挡墙名称") = secOrder(rawSec).ToString() & "-" & inSecNo(rawSec).ToString()
        Next
    End Sub

    Private Function Y(dt As DataTable, x As Decimal) As Decimal
        Dim v As Decimal? = InterpHelper.Interp(dt, x)
        Return If(v.HasValue, v.Value, 0D)
    End Function

    Private Function GetTable(ds As DataSet, name As String) As DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As DataTable In ds.Tables
            If String.Equals(t.TableName, name, StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    Private Function Cell(r As DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As DataColumn In r.Table.Columns
                If c.ColumnName.EndsWith(col, StringComparison.OrdinalIgnoreCase) Then idx = c.Ordinal : Exit For
            Next
        End If
        If idx < 0 OrElse r.IsNull(idx) Then Return ""
        Return r(idx).ToString()
    End Function

    ''' <summary>相邻同类型填方区间合并后的分段描述。</summary>
    Private Structure SectionRun
        Public XStart As Decimal
        Public XEnd As Decimal
        Public Type As String
        Public Sub New(xs As Decimal, xe As Decimal, type As String)
            Me.XStart = xs : Me.XEnd = xe : Me.Type = type
        End Sub
    End Structure

    Private Function Parse(s As String) As Decimal
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return 0D
    End Function

End Class
