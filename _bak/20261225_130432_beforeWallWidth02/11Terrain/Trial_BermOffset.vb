Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports Clipper2Lib

''' <summary>
''' 命令 BERMOFF（试验）：偏移法只算「马道线 + 边坡线」，⑥ 放坡（BSRAY）的代码一行不动。
'''
''' 数据源与放坡同一套（PrepareTrim 准备）：设计纵线 + 节点设计高程 + 数模 + 填挖零点分段 +
''' 放坡方向 + 参数表。差别只在出线方式——不布射线、不算断面，逐段逐级把设计纵线按参数表
''' 的各级偏距外推：
'''   · 第 k 级边坡线（= 坡顶线）：偏距 Par.TopO(k)，坡深 Par.CumH(k)；
'''   · 第 k 级马道线（= 马道外缘，第 k+1 级坡脚）：偏距 Par.BermO(k)，坡深同 CumH(k)（马道水平）。
''' 转折点：凹角由 Clipper 自动收敛（外侧链自交处剪环）；凸角按参数框「凸角斜接」开关——
''' 勾选=Miter 尖接（延长两段求交，尖刺按 PLAN_MITER_LIMIT 截断），不勾=Round 等距圆角
''' （圆弧半径 = 该级偏距，圆弧折线化容差 PLAN_ARC_TOL）。
''' 外推后按数模截断（挖方删「坡面高于地面」段、填方删「坡面低于地面」段），穿地面处二分求交点
''' 并按同一套参数补 Z（复用的正是截断法放坡的 BuildCutRuns/DrawCutLevel 那一段）。
''' 结果落在 HW_试验_马道线 / HW_试验_边坡线，并同时写 dt_plan_line / dt_plan_node，
''' 因此随后可直接用「绘制边坡马道线」（BSBRM）、「平面布置图」（BSPLN）出二维图。
''' </summary>
Partial Public Class Command_SweepSlope

    Private Const BERM_TRIAL_LAYER_BERM As String = "HW_试验_马道线"
    Private Const BERM_TRIAL_LAYER_SLOPE As String = "HW_试验_边坡线"

    ''' <summary>命令 BERMOFF：偏移法绘制马道线 / 边坡线（只算这两类线，坡口线由放坡或 TOEOFF 出）。</summary>
    <CommandMethod("BERMOFF")>
    Public Sub DrawBermLinesByOffset()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "偏移法绘制马道线/边坡线（试验）BERMOFF")

        ' 与放坡完全相同的准备：纵线、设计高程、数模、零点分段、放坡方向、参数表
        Dim ctx As TrimContext = Nothing
        If Not PrepareTrim(doc, ed, ctx) Then Return

        Dim db As Database = doc.Database
        Dim lineNo As Integer = 0, runCnt As Integer = 0, dropped As Integer = 0
        Dim slopeCnt As Integer = 0, bermCnt As Integer = 0
        ' 内存表：本命令自己建，写进去后 BSBRM / BSPLN 立刻能出二维图
        _planLinesDt = NewPlanLineTable()
        _planNodesDt = NewPlanNodeTable()
        MarkDsnPlanTablesForActiveDoc()

        Using tr As Transaction = doc.Database.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim layerSlope As ObjectId = TextHelper.EnsureLayer(db, tr, BERM_TRIAL_LAYER_SLOPE, CUT_ACI)
            Dim layerBerm As ObjectId = TextHelper.EnsureLayer(db, tr, BERM_TRIAL_LAYER_BERM, CUT_ACI)
            XDataHelper.EnsureRegApp(db, tr, CUT_XDATA_APP)

            For Each g As SlopeGroup In ctx.Groups
                Dim isCut As Boolean = Not g.IsFill
                If Not ctx.Par.EnabledOf(isCut) Then Continue For
                ' 本段的纵线子路径（按段起终点投影到纵线上的展开长度截取，挖/填各用各的参数）
                Dim basePath As PathD = SubPathByStation(ctx.Path,
                                        PathLenAt(ctx.Path, g.StartX, g.StartY),
                                        PathLenAt(ctx.Path, g.EndX, g.EndY))
                If basePath.Count < 2 Then Continue For

                For level As Integer = 1 To ctx.Par.CountOf(isCut)
                    Dim drop As Double = ctx.Par.CumH(isCut, level)
                    ' 第 k 级边坡线（坡顶线）：坡面与本级马道的内缘
                    Dim topOff As Double = ctx.Par.TopO(isCut, level, 1.0)
                    If topOff > 1.0E-6 Then
                        DrawCutLevel(tr, btr, layerSlope, basePath, topOff, ctx.SideSign, ctx.JoinType,
                                     ctx.Path, ctx.AxisZ, isCut, drop, g.No, "Slope", level, 2 * level - 1,
                                     lineNo, runCnt, dropped)
                        slopeCnt += 1
                    End If
                    ' 第 k 级马道线：马道外缘；马道宽为 0 的级没有马道线（含末级马道）
                    Dim bermOff As Double = ctx.Par.BermO(isCut, level, 1.0)
                    If ctx.Par.BermAt(isCut, level) > 1.0E-6 AndAlso bermOff > 1.0E-6 Then
                        DrawCutLevel(tr, btr, layerBerm, basePath, bermOff, ctx.SideSign, ctx.JoinType,
                                     ctx.Path, ctx.AxisZ, isCut, drop, g.No, "Berme", level, 2 * level,
                                     lineNo, runCnt, dropped)
                        bermCnt += 1
                    End If
                Next
            Next
            tr.Commit()
        End Using

        Dim joinText As String = If(ctx.JoinType = JoinType.Miter, "凸角尖接(Miter)", "凸角圆角(Round)")
        ed.WriteMessage(vbLf & prefix_name & "共 " & ctx.Groups.Count & " 段边坡、" & ctx.Par.MaxCount() &
                        " 级参数；出线 " & lineNo & " 条（边坡线 " & slopeCnt & " 级、马道线 " & bermCnt &
                        " 级；按数模截成 " & runCnt & " 段，弃点 " & dropped & " 个），" & joinText &
                        "。图层：" & BERM_TRIAL_LAYER_SLOPE & " / " & BERM_TRIAL_LAYER_BERM &
                        "（挖方 " & CUT_ACI & " 号色、填方 " & FILL_ACI & " 号色）。")
        ed.WriteMessage(vbLf & prefix_name & "dt_plan_line / dt_plan_node 已同步写入，可直接运行「绘制边坡马道线」或「平面布置图」。")
    End Sub

End Class
