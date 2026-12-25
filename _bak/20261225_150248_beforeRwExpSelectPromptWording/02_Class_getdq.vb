'Imports Autodesk.AutoCAD
'Imports System.Runtime.InteropServices
'Imports Autodesk

Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Runtime.CompilerServices
'Imports System.Windows.Forms

' 核心运行时和应用程序服务
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices

' 数据库和几何操作
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
' 用户交互
Imports ZwSoft.ZwCAD.EditorInput
'Imports Autodesk.AutoCAD
'Imports Autodesk.AutoCAD.ApplicationServices
'Imports Autodesk.AutoCAD.Colors
'Imports Autodesk.AutoCAD.DatabaseServices
'Imports Autodesk.AutoCAD.DatabaseServices.Filters
'Imports Autodesk.AutoCAD.EditorInput
''Imports Autodesk.AutoCAD.GraphicsInterface‘注意该空间也有polyline，避免混淆’
'Imports Autodesk.AutoCAD.Geometry
'Imports Autodesk.AutoCAD.GraphicsSystem
'Imports Autodesk.AutoCAD.LayerManager
''//*******************************************//
''//               Type Library                //
''//*******************************************//
''//               acdbmgd.dll                 //
''//*******************************************//
'Imports Autodesk.AutoCAD.Runtime
'Imports Autodesk.AutoCAD.Windows
''//********************************************//
''//--------------------------------------------//
''//                 acmgd.dll                  //
''//--------------------------------------------//
'Imports Autodesk.AutoCAD.Windows.ToolPalette
Imports NPOI.HSSF.UserModel
Imports NPOI.SS.UserModel
Imports NPOI.XSSF.UserModel
Public Class Class_getdq
    ''Public doc As AcadDocument
    '' 自动执行
    '<CommandMethod("AutoRun")>
    'Public Shared Sub AutoRun()
    '    Dim doc As Document = Application.DocumentManager.MdiActiveDocument
    '    Dim ed As Editor = doc.Editor
    '    ed.WriteMessage(vbLf & "🎉『SITUO 传递系数法』 Getslidedata.dll 已成功加载！")
    '    ed.WriteMessage(vbLf & "📋 可用命令: Getslidedata")
    'End Sub
    <CommandMethod("RWEXP")> Public Sub Test()

        Dim docs As DocumentCollection = Application.DocumentManager
        Dim doc As Document = docs.MdiActiveDocument
        'Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
        Dim ed As Editor = doc.Editor
        Dim db As Database = doc.Database

        ' 统一提示：纵横向比例须均为 1:1000（图形 1 单位 = 1 m），否则高程计算会出错
        ed.WriteMessage(vbLf & prefix_name & "提示：挡墙纵断面所用剖面图的横向、竖向比例必须均为 1:1000（图形 1 单位 = 1 m），否则高程计算会出错。")

        Try
        'Dim pile_x As New List(Of Double)() '记录桩的X坐标
        'Public doc As AcadDocument


        'Dim number As Integer = 99999999
        'Dim ss_split_line As SelectionSet
        ''Dim ss_water As SelectionSet
        'Dim ss_landslide_point As SelectionSet
        'Dim ss_pile As SelectionSet
        'Dim ss_dim As AcadSelectionSet
        'Dim ss_water As AcadSelectionSet
        'Dim ss_point As AcadSelectionSet

        'Dim flag_water As Boolean ' 默认值为False
        'Dim number_AB_point As Integer = 0
        'Dim output_list As ArrayList = New ArrayList
        Dim arr As ArrayList = New ArrayList
        'Dim dataset_landslide_caldata As System.Data.DataSet = New DataSet
        'Dim dataset_geometry_data As DataSet = New DataSet '存储点位坐标信息的各个datatable，如果没有没有地下水，则没有必要使用，因为只有一个datatable

        'dt_landslide_AB_point
        Dim dataset_DQ As DataSet = New DataSet

        ' 第1步：挡墙顶部纵设计线 → 顶纵线
        Dim datatable_T As System.Data.DataTable = ReadProfileTable(ed, db, "第1步:请选择挡墙顶部纵设计线")
        If datatable_T Is Nothing Then Return
        dataset_DQ.Tables.Add(datatable_T)
        arr.Add("顶纵线")

        ' 第2步：挡墙底部纵地形线 → 底纵线
        Dim datatable_B As System.Data.DataTable = ReadProfileTable(ed, db, "第2步:请选择挡墙底部纵地形线")
        If datatable_B Is Nothing Then Return
        dataset_DQ.Tables.Add(datatable_B)
        arr.Add("底纵线")

        If datatable_T.Rows.Count = 0 OrElse datatable_B.Rows.Count = 0 Then
            ed.WriteMessage(vbLf & "纵线无顶点，命令退出。")
            Return
        End If

        ' 高程基准：带本程序剖面 XData 的纵线直接取 XData 节点高程；不带的需点选已知高程点并输入真实高程（最多一次）
        Dim topHasElev As Boolean = HasProfileXData(datatable_T)
        Dim botHasElev As Boolean = HasProfileXData(datatable_B)
        If topHasElev Then ed.WriteMessage(vbLf & prefix_name & "顶部纵设计线带剖面高程扩展数据，直接采用其高程。")
        If botHasElev Then ed.WriteMessage(vbLf & prefix_name & "底部纵地形线带剖面高程扩展数据，直接采用其高程。")
        Dim dy As Double = 0.0
        If Not (topHasElev AndAlso botHasElev) Then
            Dim knownPt As Point3d
            If Not PromptHelper.GetPointRequired(ed, "请点选已知高程点: ", knownPt) Then Return
            Dim knownElev As Double? = PromptHelper.GetDoubleRequired(ed, "请输入该点真实高程(m)")
            If Not knownElev.HasValue Then Return
            dy = knownElev.Value - knownPt.Y
            ed.WriteMessage(vbLf & prefix_name & "已知高程换算差值：" & dy.ToString("0.000") & " m（仅作用于无剖面高程扩展数据的纵线）。")
        End If
        ApplyProfileElev(datatable_T, dy)
        ApplyProfileElev(datatable_B, dy)

        ' 3. 点选起始位置，校验 X ≥ 两条纵线起始 X
        Dim pStart As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择挡墙起始位置: ")
        If pStart.Status <> PromptStatus.OK Then Return
        Dim xStart As Double = pStart.Value.X
        If xStart < MinX(datatable_T) - 0.000001 OrElse xStart < MinX(datatable_B) - 0.000001 Then
            ed.WriteMessage(vbLf & "起始位置 X 小于纵线起始 X，命令退出。")
            Return
        End If

        ' 4. 点选终止位置，校验 X ≤ 两条纵线终止 X
        Dim pEnd As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择挡墙终止位置: ")
        If pEnd.Status <> PromptStatus.OK Then Return
        Dim xEnd As Double = pEnd.Value.X
        If xEnd > MaxX(datatable_T) + 0.000001 OrElse xEnd > MaxX(datatable_B) + 0.000001 Then
            ed.WriteMessage(vbLf & "终止位置 X 大于纵线终止 X，命令退出。")
            Return
        End If
        If xEnd <= xStart + 0.000001 Then
            ed.WriteMessage(vbLf & "终止位置必须大于起始位置，命令退出。")
            Return
        End If

        ' 5. 起讫位置表（一行，x_start / x_end，Decimal）
        Dim dtSE As New System.Data.DataTable("起讫位置")
        dtSE.Columns.Add("x_start", GetType(Decimal))
        dtSE.Columns.Add("x_end", GetType(Decimal))
        Dim rowSE As System.Data.DataRow = dtSE.NewRow()
        rowSE("x_start") = Math.Round(CDec(xStart), 4)
        rowSE("x_end") = Math.Round(CDec(xEnd), 4)
        dtSE.Rows.Add(rowSE)
        dataset_DQ.Tables.Add(dtSE)
        arr.Add("起讫位置")

        'dataset_geometry_data.Tables.Add(dt_temp)


        ' 选择保存位置（默认当前图纸目录）
        Dim str_dir As String = System.IO.Path.GetDirectoryName(db.Filename)
        If String.IsNullOrEmpty(str_dir) Then str_dir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        Dim sfd As New System.Windows.Forms.SaveFileDialog()
        sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
        sfd.FileName = app_name_simple & "_挡墙纵断面数据"
        sfd.InitialDirectory = str_dir
        sfd.Title = prefix_name & "选择挡墙数据保存位置"
        If sfd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
            ed.WriteMessage(vbLf & "已取消导出。")
            Return
        End If
        Dim str_file As String = sfd.FileName
        If Not str_file.ToLowerInvariant().EndsWith(".xlsx") Then str_file &= ".xlsx"

        ' 保存前：文件被占用则尽早退出
        If Not IsFileWritable(str_file) Then
            ed.WriteMessage(vbLf & "文件被占用，请先关闭后重试：" & str_file)
            Return
        End If
        'Dim str_file2 As String = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(db.Filename), "挡墙几何图形数据" & DateTime.Now.ToString("yyyyMMddHHmmss") & ".xlsx")
        'HH为24小时，hh为12小时，文件名不能有：冒号yyyyMMdd
        'Application.ShowAlertDialog(dataset_landslide_caldata.Tables.Count)
        'Application.ShowAlertDialog(dataset_geometry_data.Tables.Count)
        'Export_dataset_to_excel(dataset_landslide_caldata, str_file, arr)

        'ExportDataTableToExcel(dt_temp, str_file)
        'SaveDataTableToCsv(dt_temp, str_file)
        'SaveDataTableToExcel(dt_temp, str_file)
        'Export_dataset_to_excel(dataset_geometry_data, str_file, arr)
        'myexcelHelper.ExportToExcelWithStyle(dt_temp, str_file)
        'ExportDataTableToExcel(dt_temp, str_file)
        If Export_dataset_to_excel(dataset_DQ, str_file, arr) = False Then
            ed.WriteMessage(vbLf & prefix_name & "文件被占用或无法写入，未保存，程序退出：" & str_file & Environment.NewLine)
            Return
        End If
        ed.WriteMessage(prefix_name & "###挡墙纵断面数据导出完毕！### 起讫 X=[" &
                        rowSE("x_start").ToString() & ", " & rowSE("x_end").ToString() & "]" & Environment.NewLine)
        ed.WriteMessage(prefix_name & "文件保存位置：" & str_file & Environment.NewLine)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导出出错：" & ex.Message)
        End Try
    End Sub

    'Private Sub LogError(ex As system.Exception)
    '    File.AppendAllText("C:\CAD_Errors.log",
    '    $"[{DateTime.Now}] {ex.ToString()}{vbCrLf}{vbCrLf}")
    'End Sub


    ''' <summary>选择纵线多段线（兼容轻量多段线和二维多段线），读取顶点生成 ID/x/y/elev_xdata 表并按 x 升序；取消返回 Nothing。
    ''' elev_xdata 为该线携带的本程序剖面 XData 节点高程（无则 DBNull），由 ApplyProfileElev 换算后移除。</summary>
    Private Shared Function ReadProfileTable(ed As Editor, db As Database, prompt As String) As System.Data.DataTable
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效的对象，请选择多段线（支持多段线和二维多段线）。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline2d), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return Nothing

        Dim pts As New Point3dCollection()
        Dim elevs As List(Of Double) = Nothing
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = CType(tr.GetObject(res.ObjectId, OpenMode.ForRead), Entity)
            If TypeOf ent Is Polyline Then
                Dim pl As Polyline = CType(ent, Polyline)
                For n As Integer = 0 To pl.NumberOfVertices - 1
                    pts.Add(pl.GetPoint3dAt(n))
                Next
            Else
                ent.GetStretchPoints(pts)   ' 二维多段线取顶点
            End If
            elevs = ReadSectionElevs(ent, pts.Count)
            tr.Commit()
        End Using

        Dim dt As New System.Data.DataTable()
        dt.Columns.Add("ID", GetType(String))
        dt.Columns.Add("x", GetType(Double))
        dt.Columns.Add("y", GetType(Double))
        dt.Columns.Add("elev_xdata", GetType(Double))
        For n As Integer = 0 To pts.Count - 1
            Dim dr As System.Data.DataRow = dt.NewRow()
            dr("ID") = n
            dr("x") = pts(n).X
            dr("y") = pts(n).Y
            If elevs IsNot Nothing AndAlso n < elevs.Count Then
                dr("elev_xdata") = elevs(n)
            Else
                dr("elev_xdata") = System.DBNull.Value
            End If
            dt.Rows.Add(dr)
        Next
        dt.DefaultView.Sort = "x ASC"
        Return dt.DefaultView.ToTable()
    End Function

    ''' <summary>纵线表是否带有效的本程序剖面高程扩展数据（按 TNELE 同一口径读取）。</summary>
    Private Shared Function HasProfileXData(dt As System.Data.DataTable) As Boolean
        If dt Is Nothing OrElse dt.Rows.Count = 0 OrElse Not dt.Columns.Contains("elev_xdata") Then Return False
        For Each r As System.Data.DataRow In dt.Rows
            If r.IsNull("elev_xdata") Then Return False
        Next
        Return True
    End Function

    ''' <summary>确定纵线 y 列的真实高程：带剖面 XData 的行直接取 XData 高程，其余行按已知高程差值 dy 平移；随后移除临时高程列。</summary>
    Private Shared Sub ApplyProfileElev(dt As System.Data.DataTable, dy As Double)
        For Each r As System.Data.DataRow In dt.Rows
            If Not r.IsNull("elev_xdata") Then
                r("y") = CDbl(r("elev_xdata"))
            Else
                r("y") = CDbl(r("y")) + dy
            End If
        Next
        dt.Columns.Remove("elev_xdata")
    End Sub

    ''' <summary>严格按「标注剖面高程」口径读剖面线 XData 节点高程：程序名 CUT_XDATA_APP，首字段对象类型须为剖面地形线/剖面设计纵线，
    ''' 其余字段全为实数且个数与节点数一致（至少 2 个）；不符合返回 Nothing。</summary>
    Private Shared Function ReadSectionElevs(ent As Entity, vertexCount As Integer) As List(Of Double)
        Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, Command_SweepSlope.CUT_XDATA_APP)
        If vals Is Nothing OrElse vals.Count = 0 Then Return Nothing
        If vals(0).TypeCode <> DxfCode.ExtendedDataAsciiString Then Return Nothing
        Dim name As String = CStr(vals(0).Value)
        If name <> SectionPlotter.SectionGroundKind AndAlso name <> SectionPlotter.SectionDesignKind Then Return Nothing
        Dim elevs As New List(Of Double)()
        For i As Integer = 1 To vals.Count - 1
            If vals(i).TypeCode <> DxfCode.ExtendedDataReal Then Return Nothing
            elevs.Add(CDbl(vals(i).Value))
        Next
        If elevs.Count < 2 OrElse elevs.Count <> vertexCount Then Return Nothing
        Return elevs
    End Function


    Public Function Get_entity_by_objectid(ByVal db As Database, ByVal id As ObjectId) As Entity
        Using acTrans As Transaction = db.TransactionManager.StartTransaction()
            Dim dbo As Entity = acTrans.GetObject(id, OpenMode.ForRead)
            acTrans.Commit()
            Return dbo
        End Using
        'Return Nothing
    End Function

    ''' <summary>取 x 列最小值。</summary>
    Private Shared Function MinX(dt As System.Data.DataTable) As Double
        Dim v As Double? = Nothing
        For Each r As System.Data.DataRow In dt.Rows
            Dim x As Double = CDbl(r("x"))
            If Not v.HasValue OrElse x < v.Value Then v = x
        Next
        Return If(v.HasValue, v.Value, 0.0)
    End Function

    ''' <summary>取 x 列最大值。</summary>
    Private Shared Function MaxX(dt As System.Data.DataTable) As Double
        Dim v As Double? = Nothing
        For Each r As System.Data.DataRow In dt.Rows
            Dim x As Double = CDbl(r("x"))
            If Not v.HasValue OrElse x > v.Value Then v = x
        Next
        Return If(v.HasValue, v.Value, 0.0)
    End Function

    'Public Sub Create_Layer(ByVal acdoc As Document, ByVal acCurDb As Database)
    '    '' 获取当前文档和数据库
    '    'Dim acDoc As Document = Application.DocumentManager.MdiActiveDocument
    '    'Dim acCurDb As Database = acDoc.Database
    '    '' 启动事务
    '    Using acTrans As Transaction = acCurDb.TransactionManager.StartTransaction()
    '        '' 以读模式打开图层表
    '        Dim acLyrTbl As LayerTable
    '        acLyrTbl = acTrans.GetObject(acCurDb.LayerTableId, OpenMode.ForRead)

    '        Dim sLayerName As String = "ABC"
    '        Dim acLyrTblRec As LayerTableRecord
    '        If acLyrTbl.Has(sLayerName) = False Then
    '            acLyrTblRec = New LayerTableRecord()
    '            '' 给图层名赋值
    '            acLyrTblRec.Name = sLayerName
    '            '' 以写模式升级打开图层表
    '            acLyrTbl.UpgradeOpen()
    '            '' 添加新图层到图层表，记录事务
    '            acLyrTbl.Add(acLyrTblRec)
    '            acTrans.AddNewlyCreatedDBObject(acLyrTblRec, True)
    '        Else
    '            acLyrTblRec = acTrans.GetObject(acLyrTbl(sLayerName), _
    '            OpenMode.ForWrite)
    '        End If


    '        If acLyrTbl.Has(sLayerName) = True Then
    '            ''设置图层 Center 为当前图层
    '            acCurDb.Clayer = acLyrTbl(sLayerName)
    '            'acdoc. = doc.Layers.Item("滑坡条分编号_DUJINLONG")
    '        End If


    '        '' 锁定图层
    '        acLyrTblRec.IsLocked = True
    '        '' 保存修改，关闭事务
    '        acTrans.Commit()
    '    End Using
    'End Sub

    'Public Sub Create_TEXT(ByVal acdoc As Document, ByVal acCurDb As Database, ByVal datatable_temp As System.Data.DataTable)


    '    '' 获取当前文档及数据库

    '    'Dim acDoc As Document = Application.DocumentManager.MdiActiveDocument
    '    'Dim acCurDb As Database = acDoc.Database
    '    '' 启动事务
    '    Using acTrans As Transaction = acCurDb.TransactionManager.StartTransaction()
    '        '' 以读模式打开 Block 表
    '        Dim acBlkTbl As BlockTable
    '        acBlkTbl = acTrans.GetObject(acCurDb.BlockTableId,
    '        OpenMode.ForRead)
    '        ''以写模式打开 Block 表记录 Model 空间
    '        Dim acBlkTblRec As BlockTableRecord
    '        acBlkTblRec = acTrans.GetObject(acBlkTbl(BlockTableRecord.ModelSpace),
    '        OpenMode.ForWrite)



    '        For i = 0 To datatable_temp.Rows.Count - 1

    '            Dim x As Double = (datatable_temp.Rows(i)("x") + datatable_temp.Rows(i + 1)("x")) / 2
    '            Dim y As Double = (datatable_temp.Rows(i)("y1") + datatable_temp.Rows(i)("y2") + datatable_temp.Rows(i + 1)("y1") + datatable_temp.Rows(i + 1)("y2")) / 4

    '            'Dim startpoint(2) As Double
    '            '        startpoint(0) = (dataset_temp.Tables(0).Rows(ii)("xx") + dataset_temp.Tables(0).Rows(ii + 1)("xx")) / 2
    '            '        startpoint(1) = (dataset_temp.Tables(0).Rows(ii)("y1") + dataset_temp.Tables(0).Rows(ii)("y2") + dataset_temp.Tables(0).Rows(ii + 1)("y1") + dataset_temp.Tables(0).Rows(ii + 1)("y2")) / 4

    '            '' 创建一个单行文字对象
    '            Dim acText As DBText = New DBText()
    '            'acText.Position = New Point3d(2, 2, 0)
    '            acText.Position = New Point3d(x, y, 0)
    '            acText.Height = 2
    '            'acText.TextString = "Hello,World."
    '            acText.TextString = i + 1
    '            acBlkTblRec.AppendEntity(acText)
    '            acTrans.AddNewlyCreatedDBObject(acText, True)
    '            '' 保存修改，关闭事务
    '        Next
    '        acTrans.Commit()
    '    End Using

    'End Sub
    Public Function Is_straight_line(ByVal ent As Entity) As Boolean
        Dim ent_dim As Entity = ent
        '检查剖面线是否为一条竖直线’
        Dim X1_temp As Double
        Dim X2_temp As Double
        If TypeOf ent_dim Is Line Then
            Dim lint_temp As Line = ent_dim
            X1_temp = lint_temp.StartPoint.X
            X2_temp = lint_temp.EndPoint.X

        ElseIf TypeOf ent_dim Is Polyline Then
            Dim lint_temp As Polyline = ent_dim
            X1_temp = lint_temp.StartPoint.X
            X2_temp = lint_temp.EndPoint.X
        Else
            Return False
            Exit Function
        End If

        If X1_temp <> X2_temp Then
            Return False
            ''Application.ShowAlertDialog("发现不合格剖面线（剖面线不竖直）!不影响程序运行。。。") '如果用框选的方法，则此处多余，因为可能是水位线和地面线和滑带
            'Continue For '执行下一个循环，不要用exit for
        Else
            'If pile_x.Contains(X1_temp) = False Then
            '    pile_x.Add(X1_temp)
            'End If\
            Return True
        End If
    End Function


    Public Sub LogError(ex As System.Exception,
                  <CallerLineNumber> Optional lineNumber As Integer = 0,
                  <CallerMemberName> Optional methodName As String = "",
                  <CallerFilePath> Optional filePath As String = "")

        Dim logText = $"错误位置: {methodName} (行号: {lineNumber}){vbCrLf}" &
                  $"详细错误: {ex.ToString()}"

        ' 写入日志文件
        File.AppendAllText(" D:\CAD_Errors.log", logText)

        ' 显示在CAD命令行
        Try
            Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
            ed.WriteMessage($"{vbCrLf}错误发生在: {methodName} 第{lineNumber}行{vbCrLf}")
        Catch
        End Try
    End Sub
End Class
