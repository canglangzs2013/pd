Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：HW_slope  设置设计纵线的设计高程（挖填判定与放坡起算的基准高程）。
''' 流程：
''' 1) 选择设计纵线多段线 → 读顶点（节点编号 0 起，与 wfpsw 的节点顺序一致）；
''' 2) 逐节点提示输入设计高程（默认取该线已存的设计高程；首次设置取多段线节点自身的 Z），
'''    录入时在当前节点画临时叉号，便于用户对照图面定位；ESC 取消则不修改任何数据；
''' 3) 全部节点录完后写入该多段线的 XData：程序名 HW_slope，
'''    数据为成对的「节点编号(1070 整数) + 节点设计高程(1040 实数)」，即
'''    编号0,高程0, 编号1,高程1, … 一一对应；多段线原有的其他程序 XData 保留不动；
''' 4) 同时把该设计纵线归入图层 HW_地形剖切_设计纵线（默认黄色、线宽 0.25），
'''    实体颜色/线宽改为随层，保证平立横出图与设计纵线配色一致。
''' wfpsw（沿设计纵线放坡）在选线后按同一程序名读取该校验：数量须与当前节点数一致、
''' 编号须完整不重复，否则提示用户先运行本命令设置设计高程。
''' </summary>
Public Class Command_HwSlope

    ''' <summary>设计纵线名称在 XData 中的前缀标记（1000 字符串 "N=名称"），缺省为「设计纵线」。</summary>
    Friend Const AXIS_NAME_TAG As String = "N="

    ''' <summary>设计纵线数据挂在统一程序名 HW_terrain 下，前三个字段与其它线同形：
    ''' 对象类型（设计纵线）/ 边坡编号（占位 0）/ 边坡类型（占位空串），第四个字段为名称（"N=设计纵线"），
    ''' 其后才是节点编号+高程、参数段。</summary>
    Private Shared Function AxisHead(Optional axisName As String = "") As List(Of TypedValue)
        Return New List(Of TypedValue) From {
            New TypedValue(DxfCode.ExtendedDataAsciiString, Command_SweepSlope.OT_AXIS),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(0)),
            New TypedValue(DxfCode.ExtendedDataAsciiString, ""),
            New TypedValue(DxfCode.ExtendedDataAsciiString, AXIS_NAME_TAG & NormalizeAxisName(axisName))}
    End Function

    ''' <summary>名称空串/空白时取默认「设计纵线」。</summary>
    Private Shared Function NormalizeAxisName(name As String) As String
        Dim s As String = If(name, "").Trim()
        Return If(s = "", Command_SweepSlope.OT_AXIS, s)
    End Function

    ''' <summary>从设计纵线 XData 业务字段中取名称（找 "N=..." 字段）；旧数据没有名称字段时返回「设计纵线」。</summary>
    Friend Shared Function AxisNameFromVals(vals As List(Of TypedValue)) As String
        If vals IsNot Nothing Then
            For Each tv As TypedValue In vals
                If tv.TypeCode = DxfCode.ExtendedDataAsciiString Then
                    Dim s As String = Convert.ToString(tv.Value)
                    If s.StartsWith(AXIS_NAME_TAG, StringComparison.OrdinalIgnoreCase) Then
                        Return NormalizeAxisName(s.Substring(AXIS_NAME_TAG.Length))
                    End If
                End If
            Next
        End If
        Return Command_SweepSlope.OT_AXIS
    End Function

    ''' <summary>读实体上设计纵线的名称；无 XData 或旧数据无名称字段时返回「设计纵线」。</summary>
    Public Shared Function ReadAxisName(ent As Entity) As String
        If ent Is Nothing Then Return Command_SweepSlope.OT_AXIS
        Return AxisNameFromVals(XDataHelper.Values(ent, Command_SweepSlope.CUT_XDATA_APP))
    End Function

    ''' <summary>设计纵线专用图层：录入 / 导入 / 拆分后都归入此层。</summary>
    Public Const LAYER_DESIGN As String = "HW_地形剖切_设计纵线"
    ''' <summary>设计纵线图层颜色：黄色（ACI 2），与平/立面设计线配色一致。</summary>
    Public Const DESIGN_ACI As Integer = 2
    ''' <summary>设计纵线图层线宽：0.25mm。</summary>
    Public Shared ReadOnly DESIGN_LW As LineWeight = LineWeight.LineWeight025
    ''' <summary>设计纵线二维轻量多段线的全局几何宽度：0.25（三维多段线不支持，靠图层线宽）。</summary>
    Public Const DESIGN_WIDTH As Double = 0.25

    ' ===== 放坡参数段（方案 A：逐值链式记录在同一 HW_slope 分组内）=====
    ''' <summary>参数段起始标记（1001 之后的 1000 字符串），其后为挖/填分级链式数值。</summary>
    Private Const PARAM_TAG As String = "PARAM"
    ''' <summary>挖方分级段标记。</summary>
    Private Const SIDE_CUT As String = "W"
    ''' <summary>填方分级段标记。</summary>
    Private Const SIDE_FILL As String = "T"
    ''' <summary>「末级未交地垂直延伸交地」开关标记；旧 XData 无此标记 = 按末级坡比延伸（默认）。</summary>
    Private Const TAIL_VERT_TAG As String = "VERT"
    ''' <summary>「凸角用锥角（斜接）过渡」开关标记；旧 XData 无此标记 = 扇形圆弧过渡（默认）。</summary>
    Private Const CONVEX_MITER_TAG As String = "MITR"
    ''' <summary>「交地点计算方式=2（继续放坡）」标记；旧 XData 无此标记 = 方式 1（得到首个交地点即停止，默认）。</summary>
    Private Const TOE_CONT_TAG As String = "TOEC"
    ''' <summary>末端控制方式（挖方/填方各一个）：标签后紧跟一个值字符串（1=按坡比延伸交地，2=垂直延伸交地）。</summary>
    Private Const TMC_TAG As String = "TMC"
    Private Const TMF_TAG As String = "TMF"
    ''' <summary>起点水平延伸交地开关：标签后跟 1/0。</summary>
    Private Const STC_TAG As String = "STC"
    Private Const STF_TAG As String = "STF"
    ''' <summary>放坡方向：标签后跟 L/R。</summary>
    Private Const SDC_TAG As String = "SDC"
    Private Const SDF_TAG As String = "SDF"
    ''' <summary>挖/填凸点连接方式：标签后跟 1=斜角 / 0=圆弧。</summary>
    Private Const CMC_TAG As String = "CMC"
    Private Const FMC_TAG As String = "FMC"
    ''' <summary>录入高程时的临时节点标记图层（录完即删除标记实体，图层保留）。</summary>
    Private Const LAYER_MARK As String = "HW_设计纵线_节点标记"
    ''' <summary>临时叉号半臂长（m）。</summary>
    Private Const MARK_SIZE As Double = 1.5

    <CommandMethod("DLELE")>
    Public Sub SetDesignElevations()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "设置设计纵线设计高程 HW_slope")
        Try
            ' 1. 选择设计纵线（三维多段线或二维多段线）并读顶点（读操作单独事务，提示输入必须在事务外进行）
            Dim lineId As ObjectId
            If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return
            Dim verts As List(Of Point3d) = AxisVertices(db, lineId)
            If verts.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
                Return
            End If

            ' 2. 已有设计高程作为本次录入的默认值（数量/编号不匹配时按无数据处理，只影响默认值）
            Dim oldZ As Double() = Nothing
            Dim oldErr As String = ""
            Dim hasOld As Boolean = TryReadNodeZ(db, lineId, verts.Count, oldZ, oldErr)
            If hasOld Then
                ed.WriteMessage(vbLf & prefix_name & "该纵线已有 " & verts.Count & " 个节点的设计高程，回车可沿用原值。")
            End If

            ' 可选加载数模：有则以地形高程作默认参考；无则询问是否选择数模文件，否则退回节点自身 Z
            Dim tinModel As TerrainModel = TinModelManager.Resolve(db, ed, False)
            If tinModel Is Nothing AndAlso
               PromptHelper.GetYesNo(ed, "当前未指定数模，是否选择数模文件以地形高程作为默认值") Then
                If TinModelManager.BindModel(db, ed) Then
                    tinModel = TinModelManager.Current
                End If
            End If
            If tinModel IsNot Nothing Then TinModelManager.ReportBound(ed)

            ' 3. 逐节点录入设计高程（当前节点画临时叉号，录完删除）
            Dim nodeZ(verts.Count - 1) As Double
            Dim markIds As New List(Of ObjectId)()
            Dim cancelled As Boolean = False
            For i As Integer = 0 To verts.Count - 1
                Dim p As Point3d = verts(i)
                Using tr As Transaction = db.TransactionManager.StartTransaction()
                    Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                    Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                    EraseMark(tr, markIds)
                    markIds = DrawMark(btr, tr, db, p)
                    tr.Commit()
                End Using

                Dim defZ As Double
                Dim defLabel As String
                If hasOld Then
                    defZ = oldZ(i) : defLabel = "原设计高程"
                ElseIf tinModel IsNot Nothing Then
                    Dim ground As Double? = tinModel.ElevateAtD(p.X, p.Y)
                    If ground.HasValue Then
                        defZ = ground.Value : defLabel = "地形高程"
                    Else
                        defZ = p.Z : defLabel = "节点Z"
                    End If
                Else
                    defZ = p.Z : defLabel = "节点Z"
                End If
                Dim z As Double = PromptHelper.GetDouble(
                    ed, "节点 " & (i + 1) & "/" & verts.Count & " 设计高程", defZ, defLabel)
                If Double.IsNaN(z) Then
                    cancelled = True
                    Exit For
                End If
                nodeZ(i) = z
            Next

            ' 清理临时叉号
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
                EraseMark(tr, markIds)
                tr.Commit()
            End Using
            If cancelled Then
                ed.WriteMessage(vbLf & prefix_name & "已取消，未修改设计高程。")
                Return
            End If

            ' 4. 写入 XData（成对：节点编号 + 设计高程），并把纵线归入设计纵线图层、置顶绘图顺序。
            '    图层不存在则新建（黄、0.25）；已存在也按黄/0.25 刷新，保证与平立横设计线配色一致。
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim ent As Entity = CType(tr.GetObject(lineId, OpenMode.ForWrite), Entity)
                XDataHelper.EnsureRegApp(db, tr, Command_SweepSlope.CUT_XDATA_APP)
                WriteElevXData(ent, nodeZ, tr)
                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_DESIGN, DESIGN_ACI, DESIGN_LW)
                ent.LayerId = layerId
                ' 实体颜色/线宽改为随层，使图层的黄与 0.25 生效（ByLayer 特殊索引为 256；0 是 ByBlock 随块）
                ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
                ent.LineWeight = LineWeight.ByLayer
                Dim plDesign As Polyline = TryCast(ent, Polyline)
                If plDesign IsNot Nothing Then plDesign.ConstantWidth = DESIGN_WIDTH
                ' 三维多段线：顶点 Z 同步成设计高程，几何与 XData 一致
                SetAxisVertexZ(tr, ent, nodeZ)
                Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
                Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
                DrawOrderHelper.BringToTop(tr, btr, lineId)
                tr.Commit()
            End Using

            ed.WriteMessage(vbLf & "✅ " & prefix_name & "已设置设计纵线 " & verts.Count &
                            " 个节点的设计高程（XData 程序名 " & Command_SweepSlope.CUT_XDATA_APP &
                            "、对象类型 " & Command_SweepSlope.OT_AXIS & "）。")
            ed.WriteMessage(vbLf & prefix_name & "设计纵线已归入图层 " & LAYER_DESIGN &
                            "（颜色随层＝黄色、线宽随层＝0.25）。")
            Dim zmin As Double = Double.MaxValue, zmax As Double = Double.MinValue
            For i As Integer = 0 To nodeZ.Length - 1
                zmin = Math.Min(zmin, nodeZ(i))
                zmax = Math.Max(zmax, nodeZ(i))
            Next
            ed.WriteMessage(vbLf & prefix_name & "设计高程范围 " & J(zmin) & " ~ " & J(zmax) & "，可运行 wfpsw2 沿设计纵线放坡。")
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "设置设计高程出错：" & ex.Message)
        End Try
    End Sub

    ' ===== XData 读写 =====

    ''' <summary>
    ''' 读取设计纵线节点设计高程：校验 XData 程序名、成对数量、节点数与编号完整性。
    ''' 成功返回 True 并给出 nodeZ(0..n-1)；失败返回 False 并在 err 中说明原因（err 已含处理建议）。
    ''' </summary>
    Public Shared Function TryReadNodeZ(db As Database, lineId As ObjectId, vertCount As Integer,
                                        ByRef nodeZ As Double(), ByRef err As String) As Boolean
        nodeZ = Nothing
        err = ""
        If vertCount <= 0 Then
            err = "设计纵线无节点。"
            Return False
        End If
        Dim idxs As New List(Of Integer)()
        Dim vals As New List(Of Double)()
        Dim appNames As New List(Of String)()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = Nothing
            If lineId.IsValid AndAlso Not lineId.IsErased Then
                ent = TryCast(tr.GetObject(lineId, OpenMode.ForRead), Entity)
            End If
            If ent Is Nothing Then
                err = "所选设计纵线无效或已被删除。"
                tr.Commit()
                Return False
            End If
            Dim rb As ResultBuffer = ent.GetXDataForApplication(Command_SweepSlope.CUT_XDATA_APP)
            If rb Is Nothing Then
                ' 无本程序名的数据：区分「完全没有扩展数据」与「有扩展数据但程序名不对」
                Dim other As String = OtherAppNames(ent)
                If other.Length = 0 Then
                    err = "所选多段线没有设计高程数据（未找到扩展数据程序名 " & Command_SweepSlope.CUT_XDATA_APP &
                          " 下的「" & Command_SweepSlope.OT_AXIS & "」）。"
                Else
                    err = "所选多段线有扩展数据，但程序名为 " & other & "，没有 " & Command_SweepSlope.CUT_XDATA_APP &
                          " 下的设计纵线数据。"
                End If
                tr.Commit()
                Return False
            End If
            ' 按「编号紧跟高程」配对收集：整数先暂存为待配对编号，随后出现的实数才记为一组高程；
            ' 孤立的整数/实数（含头部三个字段 对象类型/边坡编号/边坡类型）会被下一个同类值覆盖，
            ' 不参与计数，因此头部字段多寡、空字符串是否落盘都不影响解析。遇 PARAM 段即停止。
            Dim pendIdx As Integer? = Nothing
            For Each tv As TypedValue In rb
                Select Case tv.TypeCode
                    Case DxfCode.ExtendedDataRegAppName
                        appNames.Add(CStr(tv.Value))
                    Case DxfCode.ExtendedDataAsciiString
                        If String.Equals(CStr(tv.Value), PARAM_TAG, StringComparison.OrdinalIgnoreCase) Then Exit For
                    Case DxfCode.ExtendedDataInteger16, DxfCode.ExtendedDataInteger32
                        pendIdx = CInt(tv.Value)
                    Case DxfCode.ExtendedDataReal
                        If pendIdx.HasValue Then
                            idxs.Add(pendIdx.Value)
                            vals.Add(CDbl(tv.Value))
                            pendIdx = Nothing
                        End If
                End Select
            Next
            rb.Dispose()
            tr.Commit()
        End Using

        ' 程序名校验：只认统一程序名
        For Each nm As String In appNames
            If Not String.Equals(nm, Command_SweepSlope.CUT_XDATA_APP, StringComparison.OrdinalIgnoreCase) Then
                err = "所选多段线的扩展数据程序名为 " & nm & "，不是 " & Command_SweepSlope.CUT_XDATA_APP & "。"
                Return False
            End If
        Next

        If idxs.Count <> vals.Count Then
            err = "设计高程数据不完整（编号 " & idxs.Count & " 个、高程 " & vals.Count & " 个），请重新运行 HW_slope 设置。"
            Return False
        End If
        If idxs.Count <> vertCount Then
            err = "设计高程的节点数（" & idxs.Count & "）与设计纵线当前节点数（" & vertCount &
                  "）不一致（纵线可能已被增删节点）。"
            Return False
        End If

        Dim arr(vertCount - 1) As Double
        Dim seen(vertCount - 1) As Boolean
        For k As Integer = 0 To idxs.Count - 1
            Dim ix As Integer = idxs(k)
            If ix < 0 OrElse ix >= vertCount OrElse seen(ix) Then
                err = "设计高程的节点编号不完整或重复（第 " & (k + 1) & " 组编号 " & ix & "）。"
                Return False
            End If
            seen(ix) = True
            arr(ix) = vals(k)
        Next
        nodeZ = arr
        Return True
    End Function

    ''' <summary>该实体上已登记的其他 XData 程序名（逗号分隔）；无扩展数据返回空串。</summary>
    Private Shared Function OtherAppNames(ent As Entity) As String
        Dim names As New List(Of String)()
        Dim rb As ResultBuffer = ent.XData
        If rb Is Nothing Then Return ""
        Try
            For Each tv As TypedValue In rb
                If tv.TypeCode = DxfCode.ExtendedDataRegAppName Then names.Add(CStr(tv.Value))
            Next
        Finally
            rb.Dispose()
        End Try
        Return String.Join(", ", names.ToArray())
    End Function

    ''' <summary>
    ''' 写入「节点编号 + 节点设计高程」成对 XData，挂在统一程序名 HW_terrain 下（对象类型 = 设计纵线）；
    ''' 只替换本程序名分组，其它应用程序的 XData 原样保留。名称：axisName 非空用它，否则沿用实体原名称，没有则默认「设计纵线」。
    ''' 调用前实体必须已加入数据库（ent.Database 不能为空），注册程序名要用它。</summary>
    Public Shared Sub WriteElevXData(ent As Entity, nodeZ As Double(), tr As Transaction,
                                     Optional axisName As String = Nothing)
        Dim db As Database = ent.Database
        If db Is Nothing Then
            Throw New InvalidOperationException("写设计纵线 XData 前必须先把实体加入数据库。")
        End If
        Dim nm As String = If(String.IsNullOrWhiteSpace(axisName), ReadAxisName(ent), axisName)
        XDataHelper.EnsureRegApp(db, tr, Command_SweepSlope.CUT_XDATA_APP)
        Dim all As New List(Of TypedValue)()
        all.AddRange(GroupsExceptAxis(ent))
        all.Add(New TypedValue(DxfCode.ExtendedDataRegAppName, Command_SweepSlope.CUT_XDATA_APP))
        all.AddRange(AxisHead(nm))
        For i As Integer = 0 To nodeZ.Length - 1
            all.Add(New TypedValue(DxfCode.ExtendedDataInteger16, CShort(i)))
            all.Add(New TypedValue(DxfCode.ExtendedDataReal, nodeZ(i)))
        Next
        ent.XData = New ResultBuffer(all.ToArray())
    End Sub

    ''' <summary>取出实体上除「统一设计纵线分组」以外的 XData（原样，含各自的程序名）。</summary>
    Private Shared Function GroupsExceptAxis(ent As Entity) As List(Of TypedValue)
        Dim keep As New List(Of TypedValue)()
        Dim old As ResultBuffer = ent.XData
        If old Is Nothing Then Return keep
        Dim skip As Boolean = False
        For Each tv As TypedValue In old
            If tv.TypeCode = DxfCode.ExtendedDataRegAppName Then
                Dim nm As String = CStr(tv.Value)
                skip = String.Equals(nm, Command_SweepSlope.CUT_XDATA_APP, StringComparison.OrdinalIgnoreCase)
                If skip Then Continue For
            End If
            If Not skip Then keep.Add(tv)
        Next
        Try
            old.Dispose()
        Catch
        End Try
        Return keep
    End Function

    ' ===== 放坡参数段读写（方案 A：逐值链式，挂在同一 HW_terrain 分组内）=====

    ''' <summary>
    ''' 从设计纵线 XData 读取挖/填分级参数段；无参数段返回 False（非错误，调用方回退内存/默认），
    ''' 段内数据损坏时 err 说明原因并返回 False。
    ''' </summary>
    Public Shared Function TryReadParams(db As Database, lineId As ObjectId,
                                         ByRef p As SlopeParams, ByRef err As String) As Boolean
        p = Nothing : err = ""
        Dim cutBuf As New List(Of Double)()
        Dim fillBuf As New List(Of Double)()
        Dim hasParam As Boolean = False
        Dim side As String = ""   ' C=挖方 F=填方
        Dim tailVert As Boolean = False
        Dim tailModeC As Integer = 0, tailModeF As Integer = 0
        Dim startC As Boolean = False, startF As Boolean = False
        Dim sideC As String = "L", sideF As String = "R"
        Dim cutConvMiter As Boolean = False, fillConvMiter As Boolean = False
        Dim hasCutConv As Boolean = False, hasFillConv As Boolean = False

        Dim convexMiter As Boolean = False
        Dim toeCont As Boolean = False
        Dim pend As String = ""
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = TryCast(tr.GetObject(lineId, OpenMode.ForRead), Entity)
            If ent Is Nothing Then
                err = "所选设计纵线无效或已被删除。"
                tr.Commit()
                Return False
            End If
            Dim rb As ResultBuffer = ent.GetXDataForApplication(Command_SweepSlope.CUT_XDATA_APP)
            If rb IsNot Nothing Then
                For Each tv As TypedValue In rb
                    If tv.TypeCode = DxfCode.ExtendedDataAsciiString Then
                        Dim s As String = CStr(tv.Value)
                        ' 末端控制标签后面紧跟一个值字符串（方式号），先收值再继续
                        If pend <> "" Then
                            Select Case pend
                                Case TMC_TAG : Integer.TryParse(s, tailModeC)
                                Case TMF_TAG : Integer.TryParse(s, tailModeF)
                                Case STC_TAG : startC = (s = "1" OrElse String.Equals(s, "true", StringComparison.OrdinalIgnoreCase))
                                Case STF_TAG : startF = (s = "1" OrElse String.Equals(s, "true", StringComparison.OrdinalIgnoreCase))
                                Case SDC_TAG : sideC = If(String.Equals(s, "L", StringComparison.OrdinalIgnoreCase) OrElse String.Equals(s, "left", StringComparison.OrdinalIgnoreCase), "L", "R")
                                Case SDF_TAG : sideF = If(String.Equals(s, "L", StringComparison.OrdinalIgnoreCase) OrElse String.Equals(s, "left", StringComparison.OrdinalIgnoreCase), "L", "R")
                                Case CMC_TAG : cutConvMiter = (s = "1" OrElse String.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) : hasCutConv = True
                                Case FMC_TAG : fillConvMiter = (s = "1" OrElse String.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) : hasFillConv = True
                            End Select
                            pend = "" : Continue For
                        End If
                        If String.Equals(s, TMC_TAG, StringComparison.OrdinalIgnoreCase) OrElse
                           String.Equals(s, TMF_TAG, StringComparison.OrdinalIgnoreCase) OrElse
                           String.Equals(s, STC_TAG, StringComparison.OrdinalIgnoreCase) OrElse
                           String.Equals(s, STF_TAG, StringComparison.OrdinalIgnoreCase) OrElse
                           String.Equals(s, SDC_TAG, StringComparison.OrdinalIgnoreCase) OrElse
                           String.Equals(s, SDF_TAG, StringComparison.OrdinalIgnoreCase) OrElse
                           String.Equals(s, CMC_TAG, StringComparison.OrdinalIgnoreCase) OrElse
                           String.Equals(s, FMC_TAG, StringComparison.OrdinalIgnoreCase) Then
                            pend = s : Continue For
                        End If
                        If String.Equals(s, PARAM_TAG, StringComparison.OrdinalIgnoreCase) Then
                            hasParam = True : side = "" : Continue For
                        End If
                        If String.Equals(s, SIDE_CUT, StringComparison.OrdinalIgnoreCase) Then
                            side = "C" : Continue For
                        End If
                        If String.Equals(s, SIDE_FILL, StringComparison.OrdinalIgnoreCase) Then
                            side = "F" : Continue For
                        End If
                        If String.Equals(s, TAIL_VERT_TAG, StringComparison.OrdinalIgnoreCase) Then
                            tailVert = True : Continue For
                        End If
                        If String.Equals(s, CONVEX_MITER_TAG, StringComparison.OrdinalIgnoreCase) Then
                            convexMiter = True : Continue For
                        End If
                        If String.Equals(s, TOE_CONT_TAG, StringComparison.OrdinalIgnoreCase) Then
                            toeCont = True : Continue For
                        End If
                    End If
                    If Not hasParam Then Continue For
                    If tv.TypeCode = DxfCode.ExtendedDataReal Then
                        If side = "C" Then cutBuf.Add(CDbl(tv.Value))
                        If side = "F" Then fillBuf.Add(CDbl(tv.Value))
                    End If
                Next
                rb.Dispose()
            End If
            tr.Commit()
        End Using
        If Not hasParam Then Return False

        Dim sp As New SlopeParams()
        Dim cutErr As String = "", fillErr As String = ""
        If Not LevelsFromRaw(cutBuf, "挖方", sp.Cut, cutErr) Then err = cutErr : Return False
        If Not LevelsFromRaw(fillBuf, "填方", sp.Fill, fillErr) Then err = fillErr : Return False
        sp.DoCut = sp.Cut.Count > 0
        sp.DoFill = sp.Fill.Count > 0
        ' 末端控制：新标签优先；旧图只有 VERT（=两侧都垂直延伸）；都没有则按默认（方式 1、按坡比延伸）
        sp.CutTailMode = If(tailModeC = 1, 1, If(tailModeC = 2 OrElse tailModeC = 3, 2, If(tailVert, 2, 1)))
        sp.FillTailMode = If(tailModeF = 2, 2, If(tailVert, 2, 1))
        sp.CutStartExtend = startC
        sp.FillStartExtend = startF
        sp.CutSideLeft = (sideC = "L")
        sp.FillSideLeft = (sideF = "L")
        sp.CutConvexMiter = If(hasCutConv, cutConvMiter, convexMiter)
        sp.FillConvexMiter = If(hasFillConv, fillConvMiter, convexMiter)
        sp.ConvexMiter = sp.CutConvexMiter OrElse sp.FillConvexMiter
        If Not sp.DoCut AndAlso Not sp.DoFill Then
            err = "参数段内挖方、填方均无有效分级。"
            Return False
        End If
        p = sp
        Return True
    End Function

    ''' <summary>把挖/填分级参数写入纵线 XData：保留其他程序分组与本程序分组的高程段，仅替换参数段。</summary>
    Public Shared Sub WriteParamsXData(ent As Entity, p As SlopeParams)
        Dim other As New List(Of TypedValue)()
        Dim elev As New List(Of TypedValue)()
        Dim old As ResultBuffer = ent.XData
        If old IsNot Nothing Then
            Dim curApp As String = ""
            Dim inParam As Boolean = False
            For Each tv As TypedValue In old
                If tv.TypeCode = DxfCode.ExtendedDataRegAppName Then
                    curApp = CStr(tv.Value)
                    inParam = False
                    If String.Equals(curApp, Command_SweepSlope.CUT_XDATA_APP, StringComparison.OrdinalIgnoreCase) Then
                        elev.Add(tv)          ' 统一分组头留在这里，后面接高程段
                    End If
                    Continue For
                End If
                If String.Equals(curApp, Command_SweepSlope.CUT_XDATA_APP, StringComparison.OrdinalIgnoreCase) Then
                    If tv.TypeCode = DxfCode.ExtendedDataAsciiString AndAlso
                       String.Equals(CStr(tv.Value), PARAM_TAG, StringComparison.OrdinalIgnoreCase) Then
                        inParam = True
                        Continue For
                    End If
                    If Not inParam Then elev.Add(tv)
                Else
                    other.Add(tv)
                End If
            Next
            Try
                old.Dispose()
            Catch
            End Try
        End If
        If elev.Count = 0 Then
            elev.Add(New TypedValue(DxfCode.ExtendedDataRegAppName, Command_SweepSlope.CUT_XDATA_APP))
            elev.AddRange(AxisHead())
        End If
        Dim all As New List(Of TypedValue)()
        all.AddRange(other)
        all.AddRange(elev)
        all.AddRange(BuildParamValues(p))
        ent.XData = New ResultBuffer(all.ToArray())
    End Sub

    ''' <summary>参数段链式数值：标记 + 挖方（级数 + 每级 m/h/马道宽）+ 填方（同构）。</summary>
    Private Shared Function BuildParamValues(p As SlopeParams) As List(Of TypedValue)
        Dim v As New List(Of TypedValue)()
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, PARAM_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, SIDE_CUT))
        v.Add(New TypedValue(DxfCode.ExtendedDataInteger16, CShort(p.Cut.Count)))
        For Each lv As SlopeLevel In p.Cut
            v.Add(New TypedValue(DxfCode.ExtendedDataReal, lv.M))
            v.Add(New TypedValue(DxfCode.ExtendedDataReal, lv.H))
            v.Add(New TypedValue(DxfCode.ExtendedDataReal, lv.BermeW))
        Next
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, SIDE_FILL))
        v.Add(New TypedValue(DxfCode.ExtendedDataInteger16, CShort(p.Fill.Count)))
        For Each lv As SlopeLevel In p.Fill
            v.Add(New TypedValue(DxfCode.ExtendedDataReal, lv.M))
            v.Add(New TypedValue(DxfCode.ExtendedDataReal, lv.H))
            v.Add(New TypedValue(DxfCode.ExtendedDataReal, lv.BermeW))
        Next
        ' 末端控制方式（挖/填各一）：值用紧跟标签的字符串，顺序无关、旧读法不受影响
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, TMC_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, p.TailModeOf(True).ToString(CultureInfo.InvariantCulture)))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, TMF_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, p.TailModeOf(False).ToString(CultureInfo.InvariantCulture)))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, STC_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, If(p.CutStartExtend, "1", "0")))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, STF_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, If(p.FillStartExtend, "1", "0")))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, SDC_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, If(p.CutSideLeft, "L", "R")))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, SDF_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, If(p.FillSideLeft, "L", "R")))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, CMC_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, If(p.CutConvexMiter, "1", "0")))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, FMC_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, If(p.FillConvexMiter, "1", "0")))
        If p.ConvexMiter Then v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, CONVEX_MITER_TAG))
        v.Add(New TypedValue(DxfCode.ExtendedDataAsciiString, TOE_CONT_TAG))
        Return v
    End Function

    ''' <summary>实数三元组（m、h、马道宽）组装为分级表并校验；该侧为空视为缺省（返回 True、空表）。</summary>
    Private Shared Function LevelsFromRaw(raw As List(Of Double), sideName As String,
                                          ByRef list As List(Of SlopeLevel), ByRef err As String) As Boolean
        list = New List(Of SlopeLevel)()
        err = ""
        If raw.Count = 0 Then Return True
        If raw.Count Mod 3 <> 0 Then
            err = sideName & "分级数据不完整（实数 " & raw.Count & " 个，应为 3 的倍数）。"
            Return False
        End If
        Dim k As Integer = 0
        While k < raw.Count
            Dim m As Double = raw(k), h As Double = raw(k + 1), bw As Double = raw(k + 2)
            If m <= 0.0 OrElse h <= 0.0 OrElse bw < 0.0 Then
                err = sideName & "第 " & (k \ 3 + 1) & " 级参数无效（坡度 m>0、坡高>0、马道宽≥0）。"
                Return False
            End If
            list.Add(New SlopeLevel(k \ 3 + 1, m, bw, h))
            k += 3
        End While
        Return True
    End Function

    ' ===== 交互与临时标记 =====

    ''' <summary>设计纵线允许的对象类型：三维多段线（新图，顶点 Z 即设计高程）与轻量多段线（老图，高程只在 XData）。</summary>
    Friend Shared Sub AllowAxisClasses(opt As PromptEntityOptions)
        opt.AddAllowedClass(GetType(Polyline3d), False)
        opt.AddAllowedClass(GetType(Polyline), False)
    End Sub

    ''' <summary>取设计纵线节点坐标：三维多段线取顶点（Z 是几何高程），二维多段线取节点平面坐标（Z 按 0，高程另读 XData）。</summary>
    Friend Shared Function AxisVertices(db As Database, lineId As ObjectId) As List(Of Point3d)
        Dim pts As New List(Of Point3d)()
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = Nothing
            If lineId.IsValid AndAlso Not lineId.IsErased Then
                ent = TryCast(tr.GetObject(lineId, OpenMode.ForRead), Entity)
            End If
            Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
            If p3 IsNot Nothing Then
                For Each vid As ObjectId In p3
                    pts.Add(CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
                Next
            Else
                Dim pl As Polyline = TryCast(ent, Polyline)
                If pl IsNot Nothing Then
                    For i As Integer = 0 To pl.NumberOfVertices - 1
                        pts.Add(pl.GetPoint3dAt(i))
                    Next
                End If
            End If
            tr.Commit()
        End Using
        Return pts
    End Function

    ''' <summary>把设计高程写进三维多段线顶点 Z（二维多段线不改几何，高程只走 XData）。</summary>
    Friend Shared Sub SetAxisVertexZ(tr As Transaction, ent As Entity, nodeZ As Double())
        Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
        If p3 Is Nothing Then Return
        Dim i As Integer = 0
        For Each vid As ObjectId In p3
            If i >= nodeZ.Length Then Exit For
            Dim v As PolylineVertex3d = TryCast(tr.GetObject(vid, OpenMode.ForWrite), PolylineVertex3d)
            If v IsNot Nothing Then
                Dim q As Point3d = v.Position
                v.Position = New Point3d(q.X, q.Y, nodeZ(i))
            End If
            i += 1
        Next
    End Sub

    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择设计纵线（三维多段线或二维多段线）。")
        AllowAxisClasses(opt)
        Dim res As PromptEntityResult
        Try
            res = ed.GetEntity(opt)
        Catch
            Return False
        End Try
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>当前输入节点画「×」临时标记，返回其 ObjectId 供下一步擦除。</summary>
    Private Shared Function DrawMark(btr As BlockTableRecord, tr As Transaction, db As Database,
                                     p As Point3d) As List(Of ObjectId)
        Dim ids As New List(Of ObjectId)()
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_MARK, 1)
        Dim h As Double = MARK_SIZE
        Dim corners As Point3d() = {
            New Point3d(p.X - h, p.Y - h, p.Z), New Point3d(p.X + h, p.Y + h, p.Z),
            New Point3d(p.X - h, p.Y + h, p.Z), New Point3d(p.X + h, p.Y - h, p.Z)}
        For k As Integer = 0 To 1
            Dim ln As New Line(corners(2 * k), corners(2 * k + 1))
            ln.LayerId = layerId
            btr.AppendEntity(ln)
            tr.AddNewlyCreatedDBObject(ln, True)
            ids.Add(ln.ObjectId)
        Next
        Return ids
    End Function

    ''' <summary>删除临时叉号并清空列表；已擦除或打开失败的对象跳过，不中断整体。</summary>
    Private Shared Sub EraseMark(tr As Transaction, ByRef ids As List(Of ObjectId))
        If ids Is Nothing Then Return
        For Each id As ObjectId In ids
            Try
                If id.IsValid AndAlso Not id.IsErased Then
                    Dim o As DBObject = tr.GetObject(id, OpenMode.ForWrite)
                    o.Erase()
                End If
            Catch
            End Try
        Next
        ids.Clear()
    End Sub

    Private Shared Function J(v As Double) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

End Class
