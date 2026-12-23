Imports System.Collections.Generic
Imports System.Globalization
Imports System.Text
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：wfpdiag  放坡角部诊断（定位"锥角棱线后马道点没搜到"是断面链问题还是射线 dt 问题）。
''' 逐个锥角（Miter）断面，打印棱线前后窗口内的：
'''   ① 射线 dt 行（桩号/性质/编号/scale）—— 看桩号有没有布；
'''   ② 断面链节点明细（逐节点性质[等级]@偏距）—— 看 KD_BERME 节点在不在链里；
'''   ③ 缺马道归因：断面在、链里缺马道节点 → 断面链问题（ComputeLevel 在马道段交地/截断提前收尾，
'''      收尾点性质被改判 KD_TOE/KD_STOP）；窗口内缺射线或缺断面 → 射线 dt 问题。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>诊断窗口：棱线前 1 m 对照、棱线后 4 m（过了锥角棱线的断面是主角）。</summary>
    Private Const DIAG_BEFORE As Double = 1.0
    Private Const DIAG_AFTER As Double = 4.0

    <CommandMethod("wfpdiag")>
    Public Sub DiagMiterSections()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "放坡角部诊断 wfpdiag")

        If Not CacheMatches(db) OrElse _cacheSecs Is Nothing OrElse _cacheSecs.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "未找到放坡结果（断面缓存为空），请先运行 wfpsw2。")
            Return
        End If

        Dim miters As New List(Of SlopeSection)()
        Dim seenSta As New HashSet(Of Double)()
        For Each s As SlopeSection In _cacheSecs
            ' 锥角断面：旧斜接射线（Miter）或凸点锥坡虚拟射线（MiterVirtual）。
            ' 虚拟射线法下同一凸点桩号有 T1/T2/多条虚拟断面，按桩号去重、每凸点只开一个诊断窗口。
            If s.Kind = SectionKindE.Miter OrElse s.Kind = SectionKindE.MiterVirtual Then
                If Not seenSta.Contains(s.Station) Then
                    seenSta.Add(s.Station)
                    miters.Add(s)
                End If
            End If
        Next
        If miters.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "断面缓存中没有锥角（虚拟射线/斜接）断面；本命令针对凸角锥角方式（参数勾选锥角）。")
            Return
        End If

        Dim nMissingTotal As Integer = 0
        For Each m As SlopeSection In miters
            Dim lo As Double = m.Station - DIAG_BEFORE, hi As Double = m.Station + DIAG_AFTER
            ed.WriteMessage(vbLf & prefix_name & "== 锥角棱线 桩号 " & StationHelper.FormatStation(CDec(m.Station)) &
                            "（窗口 " & lo.ToString("0.#", CultureInfo.InvariantCulture) & " ~ " &
                            hi.ToString("0.#", CultureInfo.InvariantCulture) & " m）==")

            ' ① 射线 dt：桩号有没有布
            Dim nRay As Integer = 0
            For Each r As SlopeRay In _raysDt
                If r.Station < lo - Eps OrElse r.Station > hi + Eps Then Continue For
                ed.WriteMessage(vbLf & prefix_name & "  射线 " & StationHelper.FormatStation(CDec(r.Station)) &
                                "  " & r.Kind & "  RayNo=" & r.RayNo.ToString(CultureInfo.InvariantCulture) &
                                "  scale=" & r.Scale.ToString("0.###", CultureInfo.InvariantCulture))
                nRay += 1
            Next
            If nRay = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "  ** 射线 dt 在窗口内一条都没有：射线 dt 问题（凸点两侧法向射线没布）")
            End If

            ' ② 断面链 + ③ 缺马道归因
            For Each s As SlopeSection In _cacheSecs
                If s.Station < lo - Eps OrElse s.Station > hi + Eps Then Continue For
                Dim sb As New StringBuilder()
                For Each n As SecNode In s.Nodes
                    If n.Kind = KD_DESIGN Then Continue For
                    Dim o As Double = (n.X - s.X) * s.DirX + (n.Y - s.Y) * s.DirY
                    sb.Append("  " & NodeLabel(n) & "@" & o.ToString("0.#", CultureInfo.InvariantCulture))
                Next
                ed.WriteMessage(vbLf & prefix_name & "  断面 Order=" & s.Order.ToString(CultureInfo.InvariantCulture) &
                                "  " & StationHelper.FormatStation(CDec(s.Station)) & "  " & KindLabel(s) &
                                "  段" & s.GroupId.ToString(CultureInfo.InvariantCulture) &
                                If(s.IsCut, " 挖", If(s.IsFill, " 填", " 无地形")) &
                                If(sb.Length = 0, "  （链里除设计点外无节点）", sb.ToString()))

                If s.Kind <> SectionKindE.Normal AndAlso s.Kind <> SectionKindE.Miter AndAlso
                   s.Kind <> SectionKindE.MiterVirtual Then Continue For
                Dim miss As String = MissingBermInfo(s)
                If miss <> "" Then
                    nMissingTotal += 1
                    ed.WriteMessage(vbLf & prefix_name & "    ** " & miss)
                End If
            Next
        Next

        If nMissingTotal = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "结论：窗口内断面链的马道节点齐全——若马道线仍断在棱线后，" &
                            "问题在下游连线（ExtractFeatures 链序断线无锥角桥接 / 补插区间过滤）。")
        Else
            ed.WriteMessage(vbLf & prefix_name & "结论：共 " & nMissingTotal.ToString(CultureInfo.InvariantCulture) &
                            " 个断面链内缺马道节点 → 断面链问题（马道段被交地/截断提前收尾，" &
                            "节点性质判成坡口点/截断点，不再是马道点）。")
        End If
    End Sub

    ''' <summary>节点一行标签：性质[等级]，如 马道点[1]。</summary>
    Private Shared Function NodeLabel(n As SecNode) As String
        Return n.Kind & "[" & n.Level.ToString(CultureInfo.InvariantCulture) & "]"
    End Function

    ''' <summary>断面种类中文（诊断输出用）。</summary>
    Private Shared Function KindLabel(s As SlopeSection) As String
        Select Case s.Kind
            Case SectionKindE.Miter : Return "锥角"
            Case SectionKindE.MiterVirtual : Return "锥坡虚拟"
            Case SectionKindE.ChineRay : Return "凹角"
            Case SectionKindE.Fan : Return "扇形"
            Case Else : Return "常规"
        End Select
    End Function

    ''' <summary>
    ''' 断面链缺马道判定：期望马道级（1..级数-1，马道宽>0）与链内实有 KD_BERME 等级之差；
    ''' 缺时按链末节点性质归因（坡口点=交地提前、截断点=cap/TIN 边界、延伸点=超限兜底）。
    ''' </summary>
    Private Function MissingBermInfo(s As SlopeSection) As String
        Dim nLv As Integer = _par.CountOf(s.IsCut)
        Dim expect As New List(Of Integer)()
        For k As Integer = 1 To nLv - 1
            If _par.BermAt(s.IsCut, k) > Eps Then expect.Add(k)
        Next
        If expect.Count = 0 Then Return ""
        Dim have As New HashSet(Of Integer)()
        For Each n As SecNode In s.Nodes
            If n.Kind = KD_BERME Then have.Add(n.Level)
        Next
        Dim missing As New List(Of Integer)()
        For Each k As Integer In expect
            If Not have.Contains(k) Then missing.Add(k)
        Next
        If missing.Count = 0 Then Return ""
        Dim last As SecNode = s.Nodes(s.Nodes.Count - 1)
        Dim cause As String
        Select Case last.Kind
            Case KD_TOE : cause = "马道段中途交地，收尾点判成坡口点"
            Case KD_STOP : cause = "马道段被 cap/TIN 边界截断，收尾点判成截断点（锥角 scale 拉长偏距更易撞界）"
            Case KD_EXTEND : cause = "走完虚拟级仍未交地（超限兜底）"
            Case Else : cause = "链末性质 " & last.Kind & "（请人工核对）"
        End Select
        Dim ks As New StringBuilder()
        For Each k As Integer In missing
            If ks.Length > 0 Then ks.Append("、")
            ks.Append(k.ToString(CultureInfo.InvariantCulture))
        Next
        Return "缺马道级 " & ks.ToString() & "：断面链问题——" & cause
    End Function

End Class
