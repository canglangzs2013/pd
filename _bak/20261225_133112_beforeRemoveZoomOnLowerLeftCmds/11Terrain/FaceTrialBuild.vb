Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 生成边坡3d曲面（wf3dface 命令 BSFCX，放坡后自动生成也走这里）的成面算法：
''' 按轮廓顺序遍历，相邻两条轮廓逐「绘图级」配对。
''' 绘图级 = 轮廓上的一级坡面或一级马道，依次为 第1级坡面、第1级马道、第2级坡面、第2级马道…，
''' 末级坡面的下点直接取坡口点（交地点）——末级马道与尾段并入这一级，不再单独成级。
''' 每个绘图级有上点、下点：坡面的上点是上一级马道点（第1级坡面取轮廓起点=设计纵线处），
''' 下点是本级边坡点（末级取坡口点）；马道的上点是本级边坡点，下点是本级马道点。
''' 定级：普通射线从轮廓起点起算，段序号就是绘图级号；头部被凸点截断平面剪掉的虚拟射线
''' （凸点虚拟、斜角虚拟马道/边坡补插）与尾部被剪的无坡口点断面，按放坡参数的高差梯子定级
''' （节点落在哪一级的高差区间内就是哪一级），梯子对不上时退回「完整轮廓最大段数」的尾部对齐。
''' 落图、编号、属性、XData 全部复用 BuildSlopeFaces，不重复实现。
'''   ① 读图上轮廓（HW_terrain：对象类型/边坡编号/边坡类型/桩号/轮廓id/分段编号/射线性质/桩号性质），
'''      只取分段编号 1（地面以上那段），按（桩号, 轮廓id）排序。
'''   ② 标准生图：两侧都有 n 级 → P0/P1 两侧下点、P2/P3 两侧上点，共面出一片四边、不共面出两片三角；
'''      当前有 n、下一条无 → P0 当前 n 下点、P1 下一条 (n-1) 下点、P2=P3 当前 n 上点；
'''      当前无 n、下一条有 → P0 当前 (n-1) 下点、P1 下一条 n 下点、P2=P3 下一条 n 上点。
'''   ③ 选「下一个轮廓」：凹点截断射线 AJ 之后只配后面第一条法向射线；法向射线后紧跟「无坡口点」时
'''      改配后面第一条 AJ；其余按相邻配对（半截链自身不成面），跨边坡段不配。
'''   ④ 规则 5 的封口只由「当前轮廓」决定：当前是凸点起始/凸点虚拟/斜角虚拟马道补插/斜角虚拟边坡补插
'''      或凸点截断射线（棱线）时，1~n−1 级改配棱线走标准生图（凸点起始→凸点截断射线、
'''      凸点截断射线→凸点终止），第 n 级按 a1~a3 / b3~b5 与对面的坡口点或对面末级收口；
'''      当前是凸点终止或角度射线时按规则 4 直接标准生图。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>判定「两点等高=马道」与「节点落在梯子某一级上」的高差容差（m）：都是参数算出的数，只差浮点尾数。</summary>
    Private Const LevelZTol As Double = 0.001

    ''' <summary>一条轮廓：属性取自 XData，Pts 为第 1 段的节点（从设计线往坡外）。
    ''' FirstKey 为落图时写死的首段绘图级编号、LadN 为梯子级数（0 = 老图没记，只能反推）。</summary>
    Private Class TrialProfile
        Public Sta As Double
        Public ProfId As Double
        Public GroupNo As Integer
        Public IsFill As Boolean
        Public RayKind As String = ""
        Public StaKind As String = ""
        Public Pts As New List(Of Point3d)()
        Public FirstKey As Integer
        Public LadN As Integer
        Public Levels As New List(Of TrialLevel)()
    End Class

    ''' <summary>一个绘图级：Key 即绘图级编号（坡面 2j−1、马道 2j），上点、下点见类注释。</summary>
    Private Class TrialLevel
        Public Key As Integer
        Public IsBerm As Boolean
        Public Up As Point3d
        Public Down As Point3d
    End Class

    ''' <summary>放坡参数的高差梯子：第 j 级之前的累计高差（挖/填各一套，m）。</summary>
    Private Class TrialLadder
        Public Cut As New List(Of Double)()
        Public Fill As New List(Of Double)()
        Public Function OfSide(isFill As Boolean) As List(Of Double)
            Return If(isFill, Fill, Cut)
        End Function
    End Class

    ''' <summary>试验成面统计，供命令栏回显。</summary>
    Private Class TrialStat
        Public Profiles As Integer
        Public SkipNoToe As Integer
        Public SkipGroup As Integer
        Public SkipDup As Integer
        Public Quads As Integer
        Public Tris As Integer
        Public FillTris As Integer
        Public Miter As Integer
        Public LevelSum As Integer
    End Class

    ''' <summary>试验算法的成面三角：读图上的轮廓、按绘图级配对，返回给 BuildSlopeFaces 落图。</summary>
    Friend Shared Function BuildTrialFaceTris() As List(Of Preview3DTri)
        Dim res As New List(Of Preview3DTri)()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return res
        Dim st As New TrialStat()
        Dim profs As List(Of TrialProfile) = ReadTrialProfiles(doc.Database)
        For i As Integer = 0 To profs.Count - 1
            Dim cur As TrialProfile = profs(i)
            ' 被凹点截断平面剪过的半截链：不自己成面，也不当「上一条」，只在规则 2 里被跳过
            If cur.RayKind = RK_NO_TOE Then st.SkipNoToe += 1 : Continue For
            Dim j As Integer = TrialNextIndex(profs, i)
            If j < 0 Then Continue For
            If profs(j).GroupNo <> cur.GroupNo Then st.SkipGroup += 1 : Continue For
            ' 起终点处常有两条几何重合的轮廓（同一点位、同高程）：配出来的面零宽、还会重复一遍，直接丢掉
            If SameTrialProfile(cur, profs(j)) Then st.SkipDup += 1 : Continue For
            PairTrialLevels(res, profs, i, j, st)
        Next
        st.Profiles = profs.Count
        For Each pp As TrialProfile In profs
            st.LevelSum += pp.Levels.Count
        Next
        DumpTrialProfiles(profs)
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & prefix_name & "成面：轮廓 " & st.Profiles & " 条（跳过无坡口点半截链 " & st.SkipNoToe &
                        "、跨边坡段 " & st.SkipGroup & "、重合轮廓 " & st.SkipDup & "），四边 " & st.Quads & "、收口三角 " & st.Tris &
                        "、补面三角 " & st.FillTris & "、凸点封口 " & st.Miter &
                        "；绘图级合计 " & st.LevelSum &
                        " 个（逐条明细见 %TEMP%\wftrial_profiles.csv）。")
        Return res
    End Function

    ''' <summary>两条轮廓的节点位置完全重合（起终点重复射线），配出来的面零宽。</summary>
    Private Shared Function SameTrialProfile(a As TrialProfile, b As TrialProfile) As Boolean
        If a.Pts.Count <> b.Pts.Count Then Return False
        For k As Integer = 0 To a.Pts.Count - 1
            If Not SamePt(a.Pts(k), b.Pts(k)) Then Return False
        Next
        Return True
    End Function

    ''' <summary>读图上轮廓并切出绘图级；按（桩号, 轮廓id）排序，保证凸点那一簇同桩号射线仍是放坡时的顺序。</summary>
    Private Shared Function ReadTrialProfiles(db As Database) As List(Of TrialProfile)
        Dim list As New List(Of TrialProfile)()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim p3 As Polyline3d = TryCast(tr.GetObject(id, OpenMode.ForRead), Polyline3d)
                If p3 Is Nothing OrElse LineKindOf(p3) <> KIND_CONTOUR Then Continue For
                Dim vals As List(Of TypedValue) = XDataHelper.Values(p3, CUT_XDATA_APP)
                If vals Is Nothing OrElse vals.Count < 8 Then Continue For
                If CInt(vals(5).Value) <> 1 Then Continue For      ' 只取第 1 段（地面以上）
                Dim pp As New TrialProfile()
                pp.GroupNo = CInt(vals(1).Value)
                pp.IsFill = (Convert.ToString(vals(2).Value) = "填方")
                pp.Sta = CDbl(vals(3).Value)
                pp.ProfId = CDbl(vals(4).Value)
                pp.RayKind = Convert.ToString(vals(6).Value)
                pp.StaKind = Convert.ToString(vals(7).Value)
                For Each vid As ObjectId In p3
                    pp.Pts.Add(DirectCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
                Next
                If pp.Pts.Count < 2 Then Continue For
                If vals.Count >= 10 Then ReadProfileLevel(pp, vals)
                list.Add(pp)
            Next
            tr.Commit()
        End Using
        ' 先按边坡编号分组再按桩号排：挖填同图时不同边坡段的桩号会重叠，混排会让「下一条轮廓」落到别的边坡段上，
        ' 那一对就被当成跨段跳掉、面直接缺口
        list.Sort(Function(a As TrialProfile, b As TrialProfile)
                      If a.GroupNo <> b.GroupNo Then Return a.GroupNo.CompareTo(b.GroupNo)
                      If a.Sta <> b.Sta Then Return a.Sta.CompareTo(b.Sta)
                      Return a.ProfId.CompareTo(b.ProfId)
                  End Function)
        ' 定级：轮廓落图时已按放坡参数把逐段绘图级写进 XData（第 9~11 字段：起点高程 / 梯子 / 逐段级号），
        ' 读图侧直接照它切级——普通射线、头部被剪的虚拟射线、被数模截断的第 2、3 段用的是同一把尺。
        ' 老图没有这三个字段才反推：先按梯子反推起点高程，再退回节点序号。
        Dim lad As TrialLadder = PickLadder(list, db)
        Dim segMax As New Dictionary(Of Integer, Integer)()
        For Each pp As TrialProfile In list
            If NeedsLadderLevel(pp) Then Continue For
            Dim seg As Integer = pp.Pts.Count - 1
            Dim old As Integer = 0
            If segMax.TryGetValue(pp.GroupNo, old) AndAlso old >= seg Then Continue For
            segMax(pp.GroupNo) = seg
        Next
        For Each pp As TrialProfile In list
            If BuildWalkLevels(pp) Then Continue For
            If BuildLadderLevels(pp, lad.OfSide(pp.IsFill)) Then Continue For
            Dim base As Integer = 1
            If NeedsLadderLevel(pp) Then
                Dim full As Integer = 0
                If segMax.TryGetValue(pp.GroupNo, full) Then base = Math.Max(1, full - (pp.Pts.Count - 1) + 1)
            End If
            BuildTrialLevels(pp, base)
        Next
        Return list
    End Function

    ''' <summary>读落图时写死的「首段级号 + 梯子」（第 9、10 字段）；缺一个就当作没有，退回推断。</summary>
    Private Shared Sub ReadProfileLevel(pp As TrialProfile, vals As List(Of TypedValue))
        pp.FirstKey = 0
        pp.LadN = 0
        Dim k As Integer = CInt(vals(8).Value)
        If k <= 0 Then Return
        Dim n As Integer = 0
        For Each s As String In Convert.ToString(vals(9).Value).Split(","c)
            If s.Trim().Length = 0 Then Continue For
            n += 1
        Next
        If n = 0 Then Return
        pp.FirstKey = k
        pp.LadN = n
    End Sub

    ''' <summary>
    ''' 照落图时写死的「首段级号 + 梯子级数」一路推出每段绘图级：等高=马道（坡面后接本级马道，马道后接下一级坡面），
    ''' 不等高=坡面（本级没有马道时直接接下一级坡面）。级号一路走到 2n（末级马道）；
    ''' 末级马道之外扫到地面的延伸段单独一级 2n+1，一片面不许跨绘图级。
    ''' 头部被截断、只剩一截末级马道或延伸段的轮廓，首段级号就是 2n 或 2n+1。
    ''' 同号即同级，下点接着往下走。老图没记级号返回 False。
    ''' </summary>
    Private Shared Function BuildWalkLevels(pp As TrialProfile) As Boolean
        If pp.FirstKey <= 0 OrElse pp.LadN <= 0 Then Return False
        Dim top As Integer = 2 * pp.LadN + 1
        Dim key As Integer = Math.Min(pp.FirstKey, top)
        Dim first As Boolean = True
        For n As Integer = 1 To pp.Pts.Count - 1
            Dim a As Point3d = pp.Pts(n - 1), b As Point3d = pp.Pts(n)
            Dim isBerm As Boolean = Math.Abs(b.Z - a.Z) <= LevelZTol
            ' 重合点不算一段，级号也不动
            If isBerm AndAlso Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2) <= Eps Then Continue For
            If Not first Then
                If isBerm Then
                    If key Mod 2 = 1 Then key += 1
                Else
                    key += If(key Mod 2 = 1, 2, 1)
                End If
                If key > top Then key = top
            End If
            first = False
            Dim same As TrialLevel = TrialLevelAt(pp, key)
            If same IsNot Nothing Then same.Down = b : Continue For
            pp.Levels.Add(New TrialLevel() With {.Key = key, .IsBerm = (key Mod 2 = 0), .Up = a, .Down = b})
        Next
        Return pp.Levels.Count > 0
    End Function

    ''' <summary>头部被截断（凸点虚拟族）或尾部被截断（无坡口点）的轮廓：级号必须与放坡参数对得上，不能从 1 数段。</summary>
    Private Shared Function NeedsLadderLevel(pp As TrialProfile) As Boolean
        Return pp.RayKind = RK_MITER_VIRTUAL OrElse pp.RayKind = RK_MT_BERM_FILL OrElse
               pp.RayKind = RK_MT_SLOPE_FILL OrElse pp.RayKind = RK_NO_TOE
    End Function

    ''' <summary>
    ''' 按 z 梯子定级：先反推轮廓起点（设计纵线处）高程，再把每段的上下点折成「离起点的高差」——
    ''' 高差跨区间的是坡面（落在哪一级的高差区间就是哪一级），高差不变的是马道（取该级偶数号）。
    ''' 超过设定级数的延伸段并入末级坡面。梯子对不上返回 False，由调用方退回尾部对齐。
    ''' </summary>
    Private Shared Function BuildLadderLevels(pp As TrialProfile, cumh As List(Of Double)) As Boolean
        If cumh Is Nothing OrElse cumh.Count = 0 Then Return False
        ' 高差一律按「往外走」为正：挖方往外升高（z0 最低）、填方往外降低（z0 最高）
        Dim sgn As Integer = If(pp.IsFill, 1, -1)
        Dim z0 As Double = TrialBaseZ(pp, cumh, sgn)
        If Double.IsNaN(z0) Then Return False
        For n As Integer = 1 To pp.Pts.Count - 1
            Dim a As Point3d = pp.Pts(n - 1), b As Point3d = pp.Pts(n)
            If Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2) <= Eps AndAlso
               Math.Abs(b.Z - a.Z) <= LevelZTol Then Continue For
            Dim ra As Double = sgn * (z0 - a.Z), rb As Double = sgn * (z0 - b.Z)
            Dim isBerm As Boolean = Math.Abs(ra - rb) <= LevelZTol
            Dim key As Integer = LevelKeyOf(cumh, If(isBerm, ra, Math.Max(ra, rb)), isBerm)
            ' 同号即同级，一律并进已有那一级（下点接着往下走）：延伸段落在末级坡面上时，
            ' 它前面可能还隔着末级马道，不能只看上一段；被截断平面切断的马道也可能连成两段同号。
            Dim same As TrialLevel = TrialLevelAt(pp, key)
            If same IsNot Nothing Then
                same.Down = b
                Continue For
            End If
            pp.Levels.Add(New TrialLevel() With {.Key = key, .IsBerm = isBerm, .Up = a, .Down = b})
        Next
        TrimLastSlope(pp)
        Return pp.Levels.Count > 0
    End Function

    ''' <summary>
    ''' 高差 → 绘图级编号：坡面落到 2j−1（j = 累计高差刚好盖住它的那一级），马道落到 2j；
    ''' 马道必须真的落在梯子上（高差对上某一级的累计级高），对不上就按坡面算，免得凭空造出假马道级。
    ''' 超过设定级数的延伸段按末级坡面算（并入第 n 级）。
    ''' </summary>
    Private Shared Function LevelKeyOf(cumh As List(Of Double), depth As Double, isBerm As Boolean) As Integer
        Dim lv As Integer = 1
        While lv < cumh.Count AndAlso depth > cumh(lv - 1) + LevelZTol
            lv += 1
        End While
        If isBerm AndAlso Math.Abs(depth - cumh(lv - 1)) <= LevelZTol Then Return 2 * lv
        Return 2 * lv - 1
    End Function

    ''' <summary>
    ''' 反推轮廓起点高程：梯子上的节点（除首节点截断处、末节点交地）都满足 高差 = 某一级累计高差，
    ''' 逐个节点反推出候选起点高程，命中梯子节点最多的那个即真值（同票取离首节点最近=级数最少的）。
    ''' 一个都不命中说明梯子跟这条轮廓不同源，返回 NaN。
    ''' </summary>
    Private Shared Function TrialBaseZ(pp As TrialProfile, cumh As List(Of Double), sgn As Integer) As Double
        Dim topZ As Double = pp.Pts(0).Z
        Dim best As Double = Double.NaN, bestHit As Integer = -1
        For i As Integer = 1 To pp.Pts.Count - 2
            For k As Integer = 0 To cumh.Count
                Dim d As Double = If(k = 0, 0.0, cumh(k - 1))
                Dim cand As Double = pp.Pts(i).Z + sgn * d
                If sgn * (cand - topZ) < -LevelZTol Then Continue For   ' 起点不能低于（挖）/高于（填）首节点
                Dim hit As Integer = 0
                For j As Integer = 1 To pp.Pts.Count - 2
                    If LadderHit(cumh, sgn * (cand - pp.Pts(j).Z)) Then hit += 1
                Next
                If hit > bestHit OrElse
                   (hit = bestHit AndAlso Math.Abs(cand - topZ) < Math.Abs(best - topZ)) Then
                    best = cand : bestHit = hit
                End If
            Next
        Next
        ' 至少命中一半的中间节点才算对上（真值的每个中间节点都在梯子上）
        Dim need As Integer = Math.Max(1, (pp.Pts.Count - 2) \ 2)
        Return If(bestHit >= need, best, Double.NaN)
    End Function

    ''' <summary>高差是否落在梯子上（某个累计级高差，或 0=仍在起点高度）。</summary>
    Private Shared Function LadderHit(cumh As List(Of Double), depth As Double) As Boolean
        If Math.Abs(depth) <= LevelZTol Then Return True
        For Each c As Double In cumh
            If Math.Abs(depth - c) <= LevelZTol Then Return True
        Next
        Return False
    End Function

    ''' <summary>
    ''' 选梯子：图上设计纵线 XData 的 PARAM 段（与出图同源，换图重开也对得上）与命令内存参数各算一套，
    ''' 用「完整轮廓的每个中间节点都落在梯子上」给两套打分，取得分高的那套（都没命中用内存参数）。
    ''' </summary>
    Private Shared Function PickLadder(list As List(Of TrialProfile), db As Database) As TrialLadder
        Dim cands As New List(Of TrialLadder)()
        Dim axisLad As TrialLadder = ReadAxisLadder(db)
        If axisLad IsNot Nothing Then cands.Add(axisLad)
        cands.Add(FromParams(_par))
        Dim best As TrialLadder = cands(cands.Count - 1), bestScore As Integer = -1
        For Each c As TrialLadder In cands
            Dim sc As Integer = LadderScore(list, c)
            If sc > bestScore Then bestScore = sc : best = c
        Next
        Return best
    End Function

    ''' <summary>整套梯子的命中分：完整轮廓（级号从起点数就是对的那些）的每个中间节点都应落在梯子上。</summary>
    Private Shared Function LadderScore(list As List(Of TrialProfile), lad As TrialLadder) As Integer
        Dim score As Integer = 0
        For Each pp As TrialProfile In list
            If NeedsLadderLevel(pp) Then Continue For
            Dim cumh As List(Of Double) = lad.OfSide(pp.IsFill)
            If cumh.Count = 0 Then Continue For
            Dim sgn As Integer = If(pp.IsFill, 1, -1)
            Dim good As Boolean = True
            For i As Integer = 1 To pp.Pts.Count - 2
                If LadderHit(cumh, sgn * (pp.Pts(0).Z - pp.Pts(i).Z)) Then Continue For
                good = False : Exit For
            Next
            If good Then score += 1
        Next
        Return score
    End Function

    ''' <summary>设计纵线 XData 的 PARAM 段 → 梯子；图上没有设计纵线或没有 PARAM 段返回 Nothing。</summary>
    Private Shared Function ReadAxisLadder(db As Database) As TrialLadder
        Dim lad As TrialLadder = Nothing
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing OrElse LineKindOf(ent) <> KIND_AXIS Then Continue For
                Dim p As TrialLadder = ParseParamLadder(XDataHelper.Values(ent, CUT_XDATA_APP))
                If p IsNot Nothing Then lad = p : Exit For
            Next
            tr.Commit()
        End Using
        Return lad
    End Function

    ''' <summary>设计纵线 XData 的 PARAM 段：标记 + 挖方（级数 + 每级 m/h/马道宽）+ 填方（同构）；只取 h 累加成梯子。</summary>
    Private Shared Function ParseParamLadder(vals As List(Of TypedValue)) As TrialLadder
        If vals Is Nothing Then Return Nothing
        Try
            Dim k As Integer = -1
            For i As Integer = 0 To vals.Count - 1
                If vals(i).TypeCode = DxfCode.ExtendedDataAsciiString AndAlso
                   String.Equals(Convert.ToString(vals(i).Value), "PARAM", StringComparison.OrdinalIgnoreCase) Then
                    k = i : Exit For
                End If
            Next
            If k < 0 Then Return Nothing
            Dim lad As New TrialLadder()
            k += 1
            For side As Integer = 0 To 1
                If k + 1 >= vals.Count Then Exit For
                Dim cnt As Integer = CInt(vals(k + 1).Value)      ' k=标记（挖方/填方），k+1=级数
                If cnt <= 0 OrElse k + 2 + 3 * cnt > vals.Count Then Return Nothing
                Dim cum As New List(Of Double)(), acc As Double = 0.0
                For j As Integer = 0 To cnt - 1
                    acc += CDbl(vals(k + 3 + 3 * j).Value)        ' 三连 m/h/马道宽，取 h
                    cum.Add(acc)
                Next
                If side = 0 Then lad.Cut = cum Else lad.Fill = cum
                k += 2 + 3 * cnt
            Next
            Return If(lad.Cut.Count > 0 OrElse lad.Fill.Count > 0, lad, Nothing)
        Catch
            Return Nothing
        End Try
    End Function

    ''' <summary>命令内存参数 → 梯子（挖/填各一套）；参数为空按内置默认。</summary>
    Private Shared Function FromParams(p As SlopeParams) As TrialLadder
        Dim src As SlopeParams = If(p Is Nothing, SlopeParams.Defaults(), p)
        Dim lad As New TrialLadder()
        lad.Cut = CumHOf(src, False)
        lad.Fill = CumHOf(src, True)
        Return lad
    End Function

    ''' <summary>参数表的级高梯子：第 j 级之前的累计高差（m）。</summary>
    Private Shared Function CumHOf(p As SlopeParams, isFill As Boolean) As List(Of Double)
        Dim cum As New List(Of Double)(), acc As Double = 0.0
        For j As Integer = 1 To p.CountOf(Not isFill)
            acc += p.HAt(Not isFill, j)
            cum.Add(acc)
        Next
        Return cum
    End Function

    ''' <summary>
    ''' 切绘图级（普通射线）：按节点逐段切，两点等高=马道，否则坡面；
    ''' base 为第 1 段的段序号（1，或尾部对齐后的起始级）；零长的重合节点不算一级，但段序号仍按节点序号。
    ''' </summary>
    Private Shared Sub BuildTrialLevels(pp As TrialProfile, base As Integer)
        For n As Integer = 1 To pp.Pts.Count - 1
            Dim a As Point3d = pp.Pts(n - 1), b As Point3d = pp.Pts(n)
            Dim len2d As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            Dim dz As Double = Math.Abs(b.Z - a.Z)
            If len2d <= Eps AndAlso dz <= LevelZTol Then Continue For
            pp.Levels.Add(New TrialLevel() With {.Key = base + n - 1, .IsBerm = (dz <= LevelZTol),
                                                .Up = a, .Down = b})
        Next
        TrimLastSlope(pp)
    End Sub

    ''' <summary>末级坡面收口：最后一级坡面的下点改成坡口点，其后的末级马道与尾段并进这一级。</summary>
    Private Shared Sub TrimLastSlope(pp As TrialProfile)
        For k As Integer = pp.Levels.Count - 1 To 0 Step -1
            If pp.Levels(k).IsBerm Then Continue For
            pp.Levels(k).Down = pp.Pts(pp.Pts.Count - 1)
            If k + 1 < pp.Levels.Count Then pp.Levels.RemoveRange(k + 1, pp.Levels.Count - k - 1)
            Exit For
        Next
    End Sub

    ''' <summary>
    ''' 下一个配对面的轮廓序号（规则 1~5）：规则 2、3 跳过中间几条；
    ''' 凸点族一律先配相邻的下一条（b1/b2 的改配在 PairCornerLevels 里按级另做，末级必须逐条收口才能交地）；
    ''' 半截链自身不成面，碰到就继续越过。
    ''' </summary>
    Private Shared Function TrialNextIndex(profs As List(Of TrialProfile), i As Integer) As Integer
        Dim cur As TrialProfile = profs(i)
        ' 规则 3：当前是凹点截断射线 AJ，跳过后面的半截链，直接配后面第一条法向射线
        If cur.RayKind = RK_CHINE_TRIM Then
            Dim k0 As Integer = TrialKindIndex(profs, i + 1, cur, RK_NORMAL, False)
            If k0 >= 0 Then Return k0
        End If
        If i + 1 >= profs.Count Then Return -1
        ' 规则 2：当前是法向射线、下一条是「无坡口点」，跳过它，改配后面第一条凹点截断射线 AJ
        If cur.RayKind = RK_NORMAL AndAlso profs(i + 1).RayKind = RK_NO_TOE Then
            Dim k As Integer = TrialKindIndex(profs, i + 2, cur, RK_CHINE_TRIM, False)
            If k >= 0 Then Return k
        End If
        ' 规则 1、4、5：相邻配对；下一条若仍是「无坡口点」，继续越过（半截链自身不成面）
        Dim j As Integer = i + 1
        While j < profs.Count AndAlso profs(j).RayKind = RK_NO_TOE
            j += 1
        End While
        Return If(j < profs.Count, j, -1)
    End Function

    ''' <summary>
    ''' 从 start 起找第一条「同段边坡、射线性质为 kind」的轮廓；sameSta 时还要求同一桩号。没有返回 -1。
    ''' </summary>
    Private Shared Function TrialKindIndex(profs As List(Of TrialProfile), start As Integer, cur As TrialProfile,
                                           kind As String, sameSta As Boolean) As Integer
        For k As Integer = Math.Max(0, start) To profs.Count - 1
            If sameSta AndAlso Math.Abs(profs(k).Sta - cur.Sta) > 1.0E-06 Then Continue For
            If profs(k).GroupNo = cur.GroupNo AndAlso profs(k).RayKind = kind Then Return k
        Next
        Return -1
    End Function

    ''' <summary>两条轮廓逐绘图级配对：当前是凸点起始一侧或棱线时按规则 5 封口，其余一律标准生图。</summary>
    Private Shared Sub PairTrialLevels(res As List(Of Preview3DTri), profs As List(Of TrialProfile),
                                       i As Integer, j As Integer, st As TrialStat)
        Dim cur As TrialProfile = profs(i), nxt As TrialProfile = profs(j)
        If cur.Levels.Count = 0 OrElse nxt.Levels.Count = 0 Then Return
        If IsMiterSlope(cur) OrElse cur.RayKind = RK_CONVEX_TRIM Then
            PairCornerLevels(res, profs, i, nxt, st)
        Else
            PairLevels(res, cur, nxt, cur.Levels.Count, True, st)
        End If
    End Sub

    ''' <summary>a1~a3 / b3~b5 里「凸点起始一侧」的那四种射线（坡口端是完整的，末级下点即坡口点）。</summary>
    Private Shared Function IsMiterSlope(pp As TrialProfile) As Boolean
        Return pp.RayKind = RK_MITER_START OrElse pp.RayKind = RK_MITER_VIRTUAL OrElse
               pp.RayKind = RK_MT_BERM_FILL OrElse pp.RayKind = RK_MT_SLOPE_FILL
    End Function

    ''' <summary>凸点虚拟射线与凸点斜角补插射线：只给角部定形，不自己成面。</summary>
    Private Shared Function IsVirtualRay(pp As TrialProfile) As Boolean
        Return pp.RayKind = RK_MITER_VIRTUAL OrElse pp.RayKind = RK_MT_BERM_FILL OrElse pp.RayKind = RK_MT_SLOPE_FILL
    End Function

    ''' <summary>
    ''' 规则 5：凸点起始一侧（含虚拟射线）与棱线的封口。
    ''' b1/b2：1~n−1 级越过中间那串虚拟射线，一级铺一个整面（凸点起始→凸点截断射线、凸点截断→凸点终止），
    ''' 虚拟射线自己不重复铺这些级；b3/b4/b5：第 n 级（末级马道之外扫到地面的延伸段）逐条射线与相邻轮廓收口，
    ''' 这样坡口线才跟着地面走、能交地。
    ''' </summary>
    Private Shared Sub PairCornerLevels(res As List(Of Preview3DTri), profs As List(Of TrialProfile),
                                        i As Integer, nxt As TrialProfile, st As TrialStat)
        Dim cur As TrialProfile = profs(i)
        Dim body As TrialProfile = nxt
        If cur.RayKind = RK_MITER_START Then
            body = TrialProfileByKind(profs, i + 1, cur, RK_CONVEX_TRIM, nxt)
        ElseIf cur.RayKind = RK_CONVEX_TRIM Then
            body = TrialProfileByKind(profs, i + 1, cur, RK_MITER_END, nxt)
        End If
        If Not IsVirtualRay(cur) AndAlso cur.Levels.Count > 1 Then
            PairLevels(res, cur, body, cur.Levels.Count - 1, False, st)
        End If
        PairCornerTail(res, cur.Levels(cur.Levels.Count - 1), nxt, cur, st)
    End Sub

    ''' <summary>从 start 起找第一条同桩号同段边坡、射线性质为 kind 的轮廓；没有就用 fallback。</summary>
    Private Shared Function TrialProfileByKind(profs As List(Of TrialProfile), start As Integer,
                                               cur As TrialProfile, kind As String,
                                               fallback As TrialProfile) As TrialProfile
        Dim k As Integer = TrialKindIndex(profs, start, cur, kind, True)
        Return If(k < 0, fallback, profs(k))
    End Function

    ''' <summary>
    ''' 第 n 级封口：a1/b3 收到对面坡口点（交地点）成三角；a2/b4 与对面末级成四边；
    ''' a3/b5 由当前坡口点起三角；其余（对面既不是棱线也不是凸点起始一侧）按标准生图。
    ''' </summary>
    Private Shared Sub PairCornerTail(res As List(Of Preview3DTri), lv As TrialLevel, nxt As TrialProfile,
                                      cur As TrialProfile, st As TrialStat)
        Dim nl As TrialLevel = nxt.Levels(nxt.Levels.Count - 1)
        If cur.RayKind = RK_CONVEX_TRIM AndAlso IsMiterSlope(nxt) Then
            ' a3/b5：当前下点就是坡口点，三角收到对面末级的上点
            AddTrialTri(res, lv.Down, nl.Down, nl.Up, nxt, nl) : st.Miter += 1
        ElseIf IsMiterSlope(cur) AndAlso nxt.RayKind = RK_CONVEX_TRIM Then
            ' a1/b3：坡口越过棱线即在交点止住，三角收到对面的坡口点
            AddTrialTri(res, lv.Down, nxt.Pts(nxt.Pts.Count - 1), lv.Up, cur, lv) : st.Miter += 1
        ElseIf IsMiterSlope(cur) AndAlso IsMiterSlope(nxt) Then
            ' a2/b4：对面末级的下点就是它的坡口点
            AddTrialTri(res, lv.Down, nl.Down, nl.Up, cur, lv)
            AddTrialTri(res, lv.Down, nl.Up, lv.Up, cur, lv)
            st.Miter += 1
        Else
            Dim hit As TrialLevel = TrialLevelAt(nxt, lv.Key)
            If hit IsNot Nothing Then
                AddTrialTri(res, lv.Down, hit.Down, hit.Up, cur, lv)
                AddTrialTri(res, lv.Down, hit.Up, lv.Up, cur, lv)
                st.Quads += 1
            Else
                AddTrialTri(res, lv.Down, TrialAnchor(nxt, lv.Key), lv.Up, cur, lv)
                st.Tris += 1
            End If
        End If
    End Sub

    ''' <summary>
    ''' 标准生图：两侧都有该级 → 四边（两片三角，共面由落图那步合成一片）；
    ''' 当前有、对面无 → P0 当前下点、P1 对面 (n−1) 下点、P2=P3 当前上点；
    ''' 对面有的级再补一片三角，不留空洞。cnt = 只配对当前的前 cnt 级；fillAll = 对面多出的级也补面。
    ''' </summary>
    Private Shared Sub PairLevels(res As List(Of Preview3DTri), cur As TrialProfile, other As TrialProfile,
                                 cnt As Integer, fillAll As Boolean, st As TrialStat)
        Dim lastKey As Integer = 0
        For k As Integer = 0 To Math.Min(cnt, cur.Levels.Count) - 1
            Dim a As TrialLevel = cur.Levels(k)
            lastKey = a.Key
            Dim b As TrialLevel = TrialLevelAt(other, a.Key)
            If b IsNot Nothing Then
                AddTrialTri(res, a.Down, b.Down, b.Up, cur, a)
                AddTrialTri(res, a.Down, b.Up, a.Up, cur, a)
                st.Quads += 1
            Else
                AddTrialTri(res, a.Down, TrialAnchor(other, a.Key), a.Up, cur, a)
                st.Tris += 1
            End If
        Next
        For Each b As TrialLevel In other.Levels
            If TrialLevelAt(cur, b.Key) IsNot Nothing Then Continue For
            If Not fillAll AndAlso b.Key > lastKey Then Continue For
            AddTrialTri(res, TrialAnchor(cur, b.Key), b.Down, b.Up, other, b)
            st.FillTris += 1
        Next
    End Sub

    ''' <summary>某绘图级；没有返回 Nothing。</summary>
    Private Shared Function TrialLevelAt(pp As TrialProfile, key As Integer) As TrialLevel
        For Each lv As TrialLevel In pp.Levels
            If lv.Key = key Then Return lv
        Next
        Return Nothing
    End Function

    ''' <summary>(n-1) 绘图级的锚点：取该轮廓里编号小于 key 的最后一级（即上一段）的下点；没有则退回轮廓起点。</summary>
    Private Shared Function TrialAnchor(pp As TrialProfile, key As Integer) As Point3d
        Dim hit As TrialLevel = Nothing
        For Each lv As TrialLevel In pp.Levels
            If lv.Key < key Then hit = lv
        Next
        If hit IsNot Nothing Then Return hit.Down
        Return pp.Pts(0)
    End Function

    ''' <summary>
    ''' 登记一片试验三角：级别只用来配色/填表，坡面还是马道取该绘图级两节点是否等高（与轮廓绘制同源）。
    ''' </summary>
    Private Shared Sub AddTrialTri(res As List(Of Preview3DTri), a As Point3d, b As Point3d, c As Point3d,
                                   src As TrialProfile, lv As TrialLevel)
        If TriArea(a, b, c) <= FACE_DUP_TOL Then Return
        Dim t As Preview3DTri = MakeTri(a, b, c, src.IsFill)
        t.GroupNo = src.GroupNo
        ' 延伸段（绘图级 2n+1）仍是末级的坡面延续，算量时并入末级，级别不超界
        Dim lvNo As Integer = Math.Max(1, (lv.Key + 1) \ 2)
        If src.LadN > 0 Then lvNo = Math.Min(lvNo, src.LadN)
        t.Level = lvNo
        t.IsBerm = lv.IsBerm
        res.Add(t)
    End Sub

    ''' <summary>
    ''' 诊断：逐条轮廓的分级明细（桩号/射线性质/桩号性质/边坡编号/挖填/节点数/各绘图级编号与上下点高程），
    ''' 写到 %TEMP%\wftrial_profiles.csv。只为查「级切不出来」用，随时可删。
    ''' </summary>
    Private Shared Sub DumpTrialProfiles(profs As List(Of TrialProfile))
        Try
            Dim sb As New System.Text.StringBuilder()
            sb.AppendLine("桩号,射线性质,桩号性质,边坡编号,挖填,节点数,绘图级数,绘图级(编号:上点Z/下点Z),首段级号,梯子级数")
            For Each pp As TrialProfile In profs
                Dim ks As String = ""
                For Each lv As TrialLevel In pp.Levels
                    ks &= If(ks = "", "", " ") & lv.Key & ":" & lv.Up.Z.ToString("F2") & "/" & lv.Down.Z.ToString("F2")
                Next
                sb.AppendLine(String.Join(",", {pp.Sta.ToString("F3"), pp.RayKind, pp.StaKind, pp.GroupNo.ToString(),
                                               If(pp.IsFill, "填方", "挖方"), pp.Pts.Count.ToString(),
                                               pp.Levels.Count.ToString(), ks, pp.FirstKey.ToString(),
                                               pp.LadN.ToString()}))
            Next
            IO.File.WriteAllText(IO.Path.Combine(IO.Path.GetTempPath(), "wftrial_profiles.csv"),
                                 sb.ToString(), System.Text.Encoding.UTF8)
        Catch
        End Try
    End Sub

End Class