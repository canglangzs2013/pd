Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 边坡模型文件（xlsx）：把一次放坡的输入与成果整包存盘，下次导入即可接着出图、出表、看三维。
''' 六张表：模型参数 / 放坡参数 / 设计纵线 / 边坡段 / 边坡线 / 3D面。
''' 写盘复用 common_function\Module_Export.Export_dataset_to_excel，读盘复用同一模块的
''' Read_Xlsx_To_DataSet——两边同为「第 1 行标题、第 2 行表头、第 3 行起数据」，所以本文件只管拼表。
''' 不存射线级中间量（_raysDt / _rayFaceTris）：那些每次放坡重算，存了也带不回来。
''' 与 PlanOffset / FaceSurface 同属 Command_SweepSlope，故可直接取 _plan 系列表与落图标记函数。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>模型文件有效性标记（读到别的 xlsx 即判为无效）。</summary>
    Private Const MODEL_APP As String = "HW_slope_model"
    Private Const MODEL_VERSION As Integer = 1
    ''' <summary>默认文件名（不含扩展名）。</summary>
    Private Const MODEL_FILE As String = "边坡模型"

    Private Const SH_INFO As String = "模型参数"
    Private Const SH_PARAM As String = "放坡参数"
    Private Const SH_AXIS As String = "设计纵线"
    Private Const SH_GROUP As String = "边坡段"
    Private Const SH_TOE As String = "坡口线"
    Private Const SH_LINE As String = "边坡线"
    ''' <summary>线表（dt_plan_line）单独一张：节点表只有坐标，桩号、节点数、起终点这几列在它身上。</summary>
    Private Const SH_LINETAB As String = "边坡线表"
    Private Const SH_FACE As String = "3D面"

    ' ================= 导出 =================

    ''' <summary>命令 wfmodelout：把当前参数、设计纵线与放坡成果导出为边坡模型 xlsx。</summary>
    <CommandMethod("wfmodelout")>
    Public Sub ExportSlopeModel()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        Dim par As SlopeParams = SlopeParams.MemoryParams
        If par Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "内存里还没有放坡参数，请先设置放坡参数（或先导入一个模型文件）再导出。")
            Return
        End If
        Dim nodes As List(Of DesignNode) = ReadAxisNodes(db)
        If nodes.Count < 2 Then
            ed.WriteMessage(vbLf & prefix_name & "提示：图上没读到设计纵线（" & Command_HwSlope.LAYER_DESIGN &
                            " 层），模型里的纵线会是空的，导入后得重新设置。")
        End If
        Dim path As String = AskModelPath("导出边坡模型到文件", db, True)
        If path = "" Then
            ed.WriteMessage(vbLf & prefix_name & "已取消导出。")
            Return
        End If
        Dim ds As System.Data.DataSet = BuildModelDataSet(db, par, nodes)
        Dim names As New ArrayList()
        For Each t As System.Data.DataTable In ds.Tables
            names.Add(t.TableName)
        Next
        If Not Export_dataset_to_excel(ds, path, names) Then
            ed.WriteMessage(vbLf & prefix_name & "导出失败：" & ExportLastError & "（" & path & "）")
            Return
        End If
        ed.WriteMessage(vbLf & prefix_name & "边坡模型已导出：" & path)
        ed.WriteMessage(vbLf & prefix_name & "共 " & ds.Tables.Count & " 张表（" & String.Join(" / ", names.ToArray()) &
                        "）；射线级中间量不存盘，导入后重新放坡会重算。")
    End Sub

    ''' <summary>六张表的拼装。成果表（边坡段 / 边坡线 / 3D面）直接抄内存表，缺表就跳过。</summary>
    Private Shared Function BuildModelDataSet(db As Database, par As SlopeParams,
                                              nodes As List(Of DesignNode)) As System.Data.DataSet
        Dim ds As New System.Data.DataSet("slope_model")

        Dim info As System.Data.DataTable = NewModelSheet(ds, SH_INFO, New String() {"项目", "值"})
        info.Rows.Add("app", MODEL_APP)
        info.Rows.Add("version", MODEL_VERSION)
        info.Rows.Add("导出时间", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
        info.Rows.Add("图纸文件", If(db Is Nothing, "", db.Filename))
        info.Rows.Add("数模路径", par.TinPath)
        info.Rows.Add("是否挖方", If(par.DoCut, 1, 0))
        info.Rows.Add("是否填方", If(par.DoFill, 1, 0))
        info.Rows.Add("交地点方式", If(par.ToeMode = 2, 2, 1))
        info.Rows.Add("设计纵线节点数", nodes.Count)
        info.Rows.Add("边坡段数", If(_planGroupDt Is Nothing, 0, _planGroupDt.Rows.Count))
        info.Rows.Add("边坡线节点数", If(_planNodesDt Is Nothing, 0, _planNodesDt.Rows.Count))
        info.Rows.Add("边坡线数", If(_planLinesDt Is Nothing, 0, _planLinesDt.Rows.Count))
        info.Rows.Add("3D面数", _faceDiagDt.Rows.Count)

        ' 放坡参数：逐级一行；末端空置方式、凸点处理方式两项只写在该侧第 1 级那一行
        Dim pr As System.Data.DataTable = NewModelSheet(ds, SH_PARAM,
            New String() {"边坡性质", "级号", "坡率m", "级高h", "马道宽", "末端空置方式", "凸点处理方式"})
        For Each isCut As Boolean In New Boolean() {True, False}
            Dim lv As List(Of SlopeLevel) = par.LevelsOf(isCut)
            For i As Integer = 0 To lv.Count - 1
                pr.Rows.Add(If(isCut, "挖方", "填方"), i + 1, lv(i).M, lv(i).H, lv(i).BermeW,
                            If(i = 0, par.TailModeOf(isCut), CType(DBNull.Value, Object)),
                            If(i = 0 AndAlso isCut, If(par.ConvexMiter, 2, 1), CType(DBNull.Value, Object)))
            Next
        Next

        Dim ax As System.Data.DataTable = NewModelSheet(ds, SH_AXIS, New String() {"序号", "X", "Y", "Z"})
        For i As Integer = 0 To nodes.Count - 1
            ax.Rows.Add(i + 1, nodes(i).X, nodes(i).Y, nodes(i).Z)
        Next

        If _planGroupDt IsNot Nothing AndAlso _planGroupDt.Rows.Count > 0 Then ds.Tables.Add(_planGroupDt.Copy())
        If _planToeDt IsNot Nothing AndAlso _planToeDt.Rows.Count > 0 Then ds.Tables.Add(_planToeDt.Copy())
        If _planNodesDt IsNot Nothing AndAlso _planNodesDt.Rows.Count > 0 Then ds.Tables.Add(_planNodesDt.Copy())
        If _planLinesDt IsNot Nothing AndAlso _planLinesDt.Rows.Count > 0 Then ds.Tables.Add(_planLinesDt.Copy())
        If _faceDiagDt.Rows.Count > 0 Then ds.Tables.Add(_faceDiagDt.Copy())
        Return ds
    End Function

    ''' <summary>建一张表并挂进 DataSet（与 ExportPlanXlsx 的 NewPlanSheet 同形，但不需要 names 表）。</summary>
    Private Shared Function NewModelSheet(ds As System.Data.DataSet, sheet As String, cols As String()) As System.Data.DataTable
        Dim dt As New System.Data.DataTable(sheet)
        For Each c As String In cols
            dt.Columns.Add(c)
        Next
        ds.Tables.Add(dt)
        Return dt
    End Function

    ''' <summary>让用户选模型文件：导出走保存对话框、导入走打开对话框（与挡墙模块同一套做法）。
    ''' 起始目录取图纸所在目录（图纸未存盘落临时目录）；返回空串表示取消。</summary>
    Private Shared Function AskModelPath(title As String, db As Database, isSave As Boolean) As String
        Dim dir As String = ModelDir(db)
        If isSave Then
            Using dlg As New System.Windows.Forms.SaveFileDialog()
                dlg.Filter = "边坡模型 (*.xlsx)|*.xlsx"
                dlg.FileName = MODEL_FILE & ".xlsx"
                dlg.InitialDirectory = dir
                dlg.Title = prefix_name & title
                If dlg.ShowDialog() = System.Windows.Forms.DialogResult.OK Then Return dlg.FileName
            End Using
            Return ""
        End If
        Using dlg As New System.Windows.Forms.OpenFileDialog()
            dlg.Filter = "边坡模型 (*.xlsx)|*.xlsx"
            dlg.InitialDirectory = dir
            dlg.Title = prefix_name & title
            If dlg.ShowDialog() = System.Windows.Forms.DialogResult.OK Then Return dlg.FileName
        End Using
        Return ""
    End Function

    ''' <summary>模型文件目录：图纸所在目录；未存盘时落临时目录（与诊断导出同一口径）。</summary>
    Private Shared Function ModelDir(db As Database) As String
        Try
            If db IsNot Nothing AndAlso Not String.IsNullOrEmpty(db.Filename) AndAlso IO.File.Exists(db.Filename) Then
                Return IO.Path.GetDirectoryName(db.Filename)
            End If
        Catch
        End Try
        Return IO.Path.GetTempPath()
    End Function

    ''' <summary>从图上读设计纵线节点（含设计高程）：三维多段线取顶点 Z，二维多段线取节点 XData 高程；
    ''' 同层多条时取节点最多的那条（放坡只认一条纵线）。</summary>
    Private Shared Function ReadAxisNodes(db As Database) As List(Of DesignNode)
        Dim best As New List(Of DesignNode)()
        Try
            Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In btr
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If ent Is Nothing Then Continue For
                If Not String.Equals(ent.Layer, Command_HwSlope.LAYER_DESIGN, StringComparison.OrdinalIgnoreCase) AndAlso
                   Not String.Equals(ent.Layer, Command_HwSlope.LAYER_DESIGN_OLD, StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim pts As New List(Of Point3d)()
                Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
                If p3 IsNot Nothing Then
                    For Each vid As ObjectId In p3
                        pts.Add(CType(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
                    Next
                Else
                    Dim pl As Polyline = TryCast(ent, Polyline)
                    If pl Is Nothing Then Continue For
                    Dim nodeZ As Double() = Nothing
                    Dim err As String = ""
                    Command_HwSlope.TryReadNodeZ(db, id, pl.NumberOfVertices, nodeZ, err)
                    For i As Integer = 0 To pl.NumberOfVertices - 1
                        Dim q As Point3d = pl.GetPoint3dAt(i)
                        Dim z As Double = If(nodeZ IsNot Nothing AndAlso i < nodeZ.Length, nodeZ(i), 0.0)
                        pts.Add(New Point3d(q.X, q.Y, z))
                    Next
                End If
                If pts.Count > best.Count Then
                    best = New List(Of DesignNode)()
                    For Each q As Point3d In pts
                        best.Add(New DesignNode(q.X, q.Y, q.Z))
                    Next
                End If
            Next
            tr.Commit()
            End Using
        Catch
        End Try
        Return best
    End Function

    ' ================= 导入 =================

    ''' <summary>命令 wfmodelin：读回边坡模型 xlsx，恢复参数、把设计纵线与坡面线画回图上、重建 3D 面与面积汇总。</summary>
    <CommandMethod("wfmodelin")>
    Public Sub ImportSlopeModel()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        Dim path As String = AskModelPath("导入边坡模型文件", db, False)
        If path = "" Then Return
        If Not IO.File.Exists(path) Then
            ed.WriteMessage(vbLf & prefix_name & "文件不存在：" & path)
            Return
        End If
        Dim ds As System.Data.DataSet = Read_Xlsx_To_DataSet(path)
        Dim info As System.Data.DataTable = FindSheet(ds, SH_INFO)
        Dim app As String = InfoStr(info, "app")
        If Not String.Equals(app, MODEL_APP, StringComparison.OrdinalIgnoreCase) Then
            ed.WriteMessage(vbLf & prefix_name & "不是边坡模型文件（缺少标记 app=" & MODEL_APP & "）：" & path)
            Return
        End If
        Dim ver As Integer = ParseI(InfoStr(info, "version"))
        If ver <> MODEL_VERSION Then
            ed.WriteMessage(vbLf & prefix_name & "模型文件版本 " & ver & " 与当前程序 " & MODEL_VERSION & " 不一致，未导入。")
            Return
        End If

        Dim par As SlopeParams = ParamsFromSheets(info, FindSheet(ds, SH_PARAM))
        If par Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "模型里的放坡参数不完整（挖方/填方都未开或没有分级表），未导入。")
            Return
        End If
        SlopeParams.MemoryParams = par

        Dim nodes As List(Of DesignNode) = AxisFromSheet(FindSheet(ds, SH_AXIS))
        Dim drawnAxis As Integer = 0
        If nodes.Count >= 2 Then drawnAxis = DrawAxisLine(db, nodes)

        RestoreTable(EnsureGroupTable(), FindSheet(ds, SH_GROUP))
        If _planToeDt Is Nothing Then _planToeDt = NewPlanToeTable()
        RestoreTable(_planToeDt, FindSheet(ds, SH_TOE))
        RestoreTable(EnsureNodeTable(), FindSheet(ds, SH_LINE))
        ' 线表优先取文件里的：节点表只有坐标，首末桩号、节点数、起终点这几列在线表上，
        ' 由节点反推只能拿到近似值（只能拿展开长度顶桩号），所以新文件一律带这张表
        Dim lineSheet As System.Data.DataTable = FindSheet(ds, SH_LINETAB)
        If lineSheet IsNot Nothing Then RestoreTable(EnsureLineTable(), lineSheet)
        RestoreTable(_faceDiagDt, FindSheet(ds, SH_FACE))

        Dim oldCnt As Integer = 0, dummy1 As Integer = 0, dummy2 As Integer = 0
        oldCnt = EraseOldSlopeLines(db, TRIMRAY3_LAYER, dummy1, dummy2)
        Dim lineCnt As Integer = DrawPlanLinesFromNodes(db)
        Dim lineTable As Integer = If(lineSheet IsNot Nothing, If(_planLinesDt Is Nothing, 0, _planLinesDt.Rows.Count),
                                        RebuildLineTableFromNodes())
        Dim faceCnt As Integer = DrawFacesFromDiag(db)
        RebuildFaceAcc()

        ed.WriteMessage(vbLf & prefix_name & "边坡模型已导入：" & IO.Path.GetFileName(path))
        ed.WriteMessage(vbLf & prefix_name & "参数：挖方" & If(par.DoCut, "开", "关") & "、填方" & If(par.DoFill, "开", "关") &
                        "；挖末端方式 " & par.TailModeOf(True) & "、填末端方式 " & par.TailModeOf(False) &
                        "；凸点 " & If(par.ConvexMiter, "斜角", "圆弧") & "；数模 " &
                        If(String.IsNullOrEmpty(par.TinPath), "（未记录）", par.TinPath))
        If drawnAxis > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "设计纵线 " & drawnAxis & " 个节点已画回图层 " & Command_HwSlope.LAYER_DESIGN &
                            "（若该层原有纵线，导入会再画一条，多余的请手动删掉）。")
        Else
            ed.WriteMessage(vbLf & prefix_name & "提示：模型里没有设计纵线，需要重新设置设计高程才能放坡。")
        End If
        If oldCnt > 0 Then ed.WriteMessage(vbLf & prefix_name & "已清除原有放坡线 " & oldCnt & " 个。")
        ed.WriteMessage(vbLf & prefix_name & "坡面线 " & lineCnt & " 条已画回（边坡线 / 马道线 / 坡口线），线表 " & lineTable & " 行；" &
                        "3D 面 " & faceCnt & " 个已重建。")
        ed.WriteMessage(vbLf & prefix_name & "可直接用 wfpplan2d / wfqty / 三维预览；要重算射线请运行 ③ 放坡。")
    End Sub

    ''' <summary>「模型参数」+「放坡参数」两表 → SlopeParams；挖填都关或分级表为空时返回 Nothing。</summary>
    Private Shared Function ParamsFromSheets(info As System.Data.DataTable,
                                             pr As System.Data.DataTable) As SlopeParams
        If pr Is Nothing OrElse pr.Rows.Count = 0 Then Return Nothing
        Dim p As New SlopeParams()
        p.TinPath = InfoStr(info, "数模路径")
        p.DoCut = InfoStr(info, "是否挖方") <> "0"
        p.DoFill = InfoStr(info, "是否填方") <> "0"
        p.ToeMode = If(ParseI(InfoStr(info, "交地点方式")) = 2, 2, 1)
        If Not p.DoCut AndAlso Not p.DoFill Then Return Nothing

        For Each r As System.Data.DataRow In pr.Rows
            Dim isCut As Boolean = r("边坡性质").ToString().Trim() <> "填方"
            Dim no As Integer = ParseI(r("级号").ToString())
            Dim m As Double = ParseD(r("坡率m").ToString())
            Dim h As Double = ParseD(r("级高h").ToString())
            Dim bw As Double = ParseD(r("马道宽").ToString())
            If no <= 0 OrElse Double.IsNaN(m) OrElse m < 0 Then Continue For
            If bw < 0 OrElse Double.IsNaN(bw) Then bw = 0.0
            If h <= 0 OrElse Double.IsNaN(h) Then h = If(isCut, SlopeParams.StepHCutDefault, SlopeParams.StepHFillDefault)
            Dim dst As List(Of SlopeLevel) = p.LevelsOf(isCut)
            dst.Add(New SlopeLevel(dst.Count + 1, m, bw, h))
            ' 末端方式与凸点处理写在该侧第 1 级那一行，读到时一次性回填
            If no = 1 Then
                Dim tail As Integer = ParseI(r("末端空置方式").ToString())
                If tail = 1 OrElse tail = 2 Then
                    If isCut Then p.CutTailMode = tail Else p.FillTailMode = tail
                End If
                Dim cv As Integer = ParseI(r("凸点处理方式").ToString())
                If cv = 1 OrElse cv = 2 Then p.ConvexMiter = (cv = 2)
            End If
        Next
        If p.Cut.Count = 0 Then p.Cut = SlopeParams.Defaults().Cut
        If p.Fill.Count = 0 Then p.Fill = SlopeParams.Defaults().Fill
        Return p
    End Function

    ''' <summary>「设计纵线」表 → 节点表（Z 非有限值的行丢弃）。</summary>
    Private Shared Function AxisFromSheet(ax As System.Data.DataTable) As List(Of DesignNode)
        Dim out As New List(Of DesignNode)()
        If ax Is Nothing Then Return out
        For Each r As System.Data.DataRow In ax.Rows
            Dim x As Double = ParseD(r("X").ToString())
            Dim y As Double = ParseD(r("Y").ToString())
            Dim z As Double = ParseD(r("Z").ToString())
            If Double.IsNaN(x) OrElse Double.IsNaN(y) OrElse Double.IsNaN(z) Then Continue For
            out.Add(New DesignNode(x, y, z))
        Next
        Return out
    End Function

    ''' <summary>把纵线画回设计纵线图层（三维多段线，顶点 Z 即设计高程），并写节点高程 XData。</summary>
    Private Shared Function DrawAxisLine(db As Database, nodes As List(Of DesignNode)) As Integer
        Dim col As New Point3dCollection()
        Dim zs(nodes.Count - 1) As Double
        For i As Integer = 0 To nodes.Count - 1
            col.Add(New Point3d(nodes(i).X, nodes(i).Y, nodes(i).Z))
            zs(i) = nodes(i).Z
        Next
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, Command_HwSlope.LAYER_DESIGN,
                                                            Command_HwSlope.DESIGN_ACI, Command_HwSlope.DESIGN_LW)
            Dim pl As New Polyline3d(Poly3dType.SimplePoly, col, False)
            pl.LayerId = layerId
            btr.AppendEntity(pl)
            tr.AddNewlyCreatedDBObject(pl, True)
            ' 设计纵线的高程 XData 挂在 HW地形剖切 名下（写前由 WriteElevXData 自己保证注册）
            Command_HwSlope.WriteElevXData(pl, zs, tr)
            tr.Commit()
        End Using
        Return nodes.Count
    End Function

    ''' <summary>按「边坡线」表把每条线画回图上（三维多段线 + 落图标记），返回画了几条。
    ''' 设计纵线在表里也有记录，但已由 DrawAxisLine 单独画，这里跳过。</summary>
    Private Shared Function DrawPlanLinesFromNodes(db As Database) As Integer
        If _planNodesDt Is Nothing OrElse _planNodesDt.Rows.Count = 0 Then Return 0
        Dim byNo As Dictionary(Of Integer, List(Of System.Data.DataRow)) = NodeRowsByLine()
        Dim n As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            For Each kv As KeyValuePair(Of Integer, List(Of System.Data.DataRow)) In byNo
                Dim rows As List(Of System.Data.DataRow) = kv.Value
                Dim kind As String = rows(0)("Kind").ToString()
                If kind = "Design" Then Continue For
                If rows.Count < 2 Then Continue For
                Dim col As New Point3dCollection()
                For Each r As System.Data.DataRow In rows
                    col.Add(New Point3d(CDbl(r("X")), CDbl(r("Y")), CDbl(r("Z"))))
                Next
                Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, PlanLayerOf(kind))
                Dim pl As New Polyline3d(Poly3dType.SimplePoly, col, False)
                pl.LayerId = layerId
                btr.AppendEntity(pl)
                tr.AddNewlyCreatedDBObject(pl, True)
                n += 1
            Next
            tr.Commit()
        End Using
        Return n
    End Function

    ''' <summary>Kind → 落图图层（与放坡落图时一致）。</summary>
    Private Shared Function PlanLayerOf(kind As String) As String
        Select Case kind
            Case "Berme" : Return BERM_LINE_LAYER
            Case "Toe" : Return TRIMRAY_TOE_LAYER
        End Select
        Return SLOPE_LINE_LAYER
    End Function

    ''' <summary>节点表按线号分组，组内按 PtNo 升序（画线靠这个顺序连点）。</summary>
    Private Shared Function NodeRowsByLine() As Dictionary(Of Integer, List(Of System.Data.DataRow))
        Dim byNo As New Dictionary(Of Integer, List(Of System.Data.DataRow))()
        For Each r As System.Data.DataRow In _planNodesDt.Rows
            Dim no As Integer = CInt(r("LineNo"))
            Dim lst As List(Of System.Data.DataRow) = Nothing
            If Not byNo.TryGetValue(no, lst) Then
                lst = New List(Of System.Data.DataRow)()
                byNo(no) = lst
            End If
            lst.Add(r)
        Next
        For Each kv As KeyValuePair(Of Integer, List(Of System.Data.DataRow)) In byNo
            kv.Value.Sort(Function(a, b) CInt(a("PtNo")).CompareTo(CInt(b("PtNo"))))
        Next
        Return byNo
    End Function

    ''' <summary>由节点表反推 dt_plan_line（编号/分组/类型/首末桩号/首末点），返回线数。
    ''' 只给缺「边坡线表」sheet 的老模型文件兜底：节点表没有桩号列，首末桩号只能用展开长度顶。</summary>
    Private Shared Function RebuildLineTableFromNodes() As Integer
        Dim dt As System.Data.DataTable = EnsureLineTable()
        dt.Rows.Clear()
        If _planNodesDt Is Nothing OrElse _planNodesDt.Rows.Count = 0 Then Return 0
        Dim byNo As Dictionary(Of Integer, List(Of System.Data.DataRow)) = NodeRowsByLine()
        For Each kv As KeyValuePair(Of Integer, List(Of System.Data.DataRow)) In byNo
            Dim rows As List(Of System.Data.DataRow) = kv.Value
            Dim a As System.Data.DataRow = rows(0)
            Dim b As System.Data.DataRow = rows(rows.Count - 1)
            dt.Rows.Add(kv.Key, CInt(a("GroupNo")), a("Kind").ToString(), CInt(a("Level")), CInt(a("Ord")),
                        CBool(a("Fill")), rows.Count, CDec(a("展开长度")), CDec(b("展开长度")),
                        CDec(a("X")), CDec(a("Y")), CDec(a("Z")), CDec(b("X")), CDec(b("Y")), CDec(b("Z")))
        Next
        Return dt.Rows.Count
    End Function

    ''' <summary>按「3D面」表重建 3DFACE（先清同层旧面），返回面的个数。</summary>
    Private Shared Function DrawFacesFromDiag(db As Database) As Integer
        If _faceDiagDt.Rows.Count = 0 Then Return 0
        Dim n As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, FACE_LAYER)
            Dim old As New List(Of ObjectId)()
            For Each id As ObjectId In btr
                Dim e As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                If e IsNot Nothing AndAlso e.LayerId = layerId Then old.Add(id)
            Next
            For Each id As ObjectId In old
                DirectCast(tr.GetObject(id, OpenMode.ForWrite), Entity).Erase()
            Next
            For Each r As System.Data.DataRow In _faceDiagDt.Rows
                Dim p0 As Point3d = DiagPoint(r, "P0")
                Dim p1 As Point3d = DiagPoint(r, "P1")
                Dim p2 As Point3d = DiagPoint(r, "P2")
                Dim p3 As Point3d = DiagPoint(r, "P3")
                Dim isQuad As Boolean = r("类型").ToString() = "四边"
                Dim face As Face = If(isQuad,
                                      New Face(p0, p1, p2, p3, True, True, True, True),
                                      New Face(p0, p1, p2, True, True, True, True))
                face.LayerId = layerId
                face.Color = FaceColorOf(r("挖填").ToString() = "填方", CInt(r("级别")), r("部位").ToString() = "马道")
                btr.AppendEntity(face)
                tr.AddNewlyCreatedDBObject(face, True)
                TagFaceRow(face, tr, r)
                n += 1
            Next
            tr.Commit()
        End Using
        Return n
    End Function

    Private Shared Function DiagPoint(r As System.Data.DataRow, prefix As String) As Point3d
        Return New Point3d(CDbl(r(prefix & "X")), CDbl(r(prefix & "Y")), CDbl(r(prefix & "Z")))
    End Function

    ''' <summary>导入的 3D 面补写属性 XData（与放坡时 TagFace 同一结构）：类型 / 编号 / 边坡编号 / 级别 /
    ''' 部位 / 挖填 / 边坡性质 / 空间面积 / 投影面积 / 边坡名称。不写的话，wf3dfaceinfo、
    ''' wfplan 的范围线和算量的兜底都认不出这些面是干什么的。</summary>
    Private Shared Sub TagFaceRow(face As Face, tr As Transaction, r As System.Data.DataRow)
        XDataHelper.EnsureRegApp(face.Database, tr, CUT_XDATA_APP)
        XDataHelper.Write(face, CUT_XDATA_APP, New TypedValue() {
            New TypedValue(DxfCode.ExtendedDataAsciiString, OT_FACE),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(CInt(r("编号")))),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(CInt(r("边坡编号")))),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(CInt(r("级别")))),
            New TypedValue(DxfCode.ExtendedDataAsciiString, r("部位").ToString()),
            New TypedValue(DxfCode.ExtendedDataAsciiString, r("挖填").ToString()),
            New TypedValue(DxfCode.ExtendedDataAsciiString, r("边坡性质").ToString()),
            New TypedValue(DxfCode.ExtendedDataReal, CDbl(r("空间面积(m²)"))),
            New TypedValue(DxfCode.ExtendedDataReal, CDbl(r("投影面积(m²)"))),
            New TypedValue(DxfCode.ExtendedDataAsciiString, GroupNameOf(CInt(r("边坡编号"))))})
    End Sub

    ''' <summary>由 3D 面表重建面积汇总（键 = 边坡编号 &lt;&lt; 17 | 级别 &lt;&lt; 1 | 马道），供 wfqty 直接取用。</summary>
    Private Shared Sub RebuildFaceAcc()
        Dim acc As New Dictionary(Of Long, Double())()
        For Each r As System.Data.DataRow In _faceDiagDt.Rows
            Dim key As Long = StatKeyOf(CInt(r("边坡编号")), CInt(r("级别")), r("部位").ToString() = "马道")
            Dim rec As Double() = Nothing
            If Not acc.TryGetValue(key, rec) Then
                rec = New Double() {0.0, 0.0}
                acc(key) = rec
            End If
            rec(0) += CDbl(r("投影面积(m²)"))
            rec(1) += CDbl(r("空间面积(m²)"))
        Next
        _faceAreaAcc = acc
    End Sub

    ' ================= 表结构保障与通用解析 =================

    Private Shared Function EnsureGroupTable() As System.Data.DataTable
        If _planGroupDt Is Nothing Then _planGroupDt = NewPlanGroupTable()
        Return _planGroupDt
    End Function

    Private Shared Function EnsureNodeTable() As System.Data.DataTable
        If _planNodesDt Is Nothing Then _planNodesDt = NewPlanNodeTable()
        Return _planNodesDt
    End Function

    Private Shared Function EnsureLineTable() As System.Data.DataTable
        If _planLinesDt Is Nothing Then _planLinesDt = NewPlanLineTable()
        Return _planLinesDt
    End Function

    ''' <summary>把「字符串表」逐行按列名与列类型填回目标表（读 xlsx 得到的一切都是文本）。</summary>
    Private Shared Sub RestoreTable(dst As System.Data.DataTable, src As System.Data.DataTable)
        dst.Rows.Clear()
        If src Is Nothing Then Return
        For Each sr As System.Data.DataRow In src.Rows
            Dim dr As System.Data.DataRow = dst.NewRow()
            For Each dc As System.Data.DataColumn In dst.Columns
                If Not src.Columns.Contains(dc.ColumnName) Then Continue For
                dr(dc) = CellValue(dc.DataType, sr(dc.ColumnName).ToString())
            Next
            dst.Rows.Add(dr)
        Next
    End Sub

    Private Shared Function CellValue(t As Type, s As String) As Object
        If t Is GetType(Integer) Then Return ParseI(s)
        If t Is GetType(Decimal) Then
            Dim d As Double = ParseD(s)
            Return If(Double.IsNaN(d), 0D, CDec(d))
        End If
        If t Is GetType(Boolean) Then Return (s.Trim() = "1" OrElse String.Equals(s.Trim(), "True", StringComparison.OrdinalIgnoreCase))
        Return s
    End Function

    Private Shared Function FindSheet(ds As System.Data.DataSet, name As String) As System.Data.DataTable
        If ds Is Nothing OrElse Not ds.Tables.Contains(name) Then Return Nothing
        Return ds.Tables(name)
    End Function

    ''' <summary>从「项目 / 值」两列的名值表里取值。</summary>
    Private Shared Function InfoStr(info As System.Data.DataTable, key As String) As String
        If info Is Nothing OrElse Not info.Columns.Contains("项目") OrElse Not info.Columns.Contains("值") Then Return ""
        For Each r As System.Data.DataRow In info.Rows
            If r("项目").ToString().Trim() = key Then Return r("值").ToString().Trim()
        Next
        Return ""
    End Function

    Private Shared Function ParseI(s As String, Optional def As Integer = 0) As Integer
        Dim v As Integer
        If Integer.TryParse(If(s, "").Trim(), v) Then Return v
        Dim d As Double = ParseD(s)
        Return If(Double.IsNaN(d), def, CInt(d))
    End Function

    Private Shared Function ParseD(s As String) As Double
        Dim v As Double
        If Double.TryParse(If(s, "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, v) Then Return v
        Return Double.NaN
    End Function

End Class