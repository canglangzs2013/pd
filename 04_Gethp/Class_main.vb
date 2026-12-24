'Imports Autodesk.AutoCAD
'Imports System.Runtime.InteropServices
'Imports Autodesk

Imports System.IO
Imports System.Runtime.CompilerServices
Imports NPOI.SS.UserModel
Imports NPOI.HSSF.UserModel
Imports NPOI.XSSF.UserModel
'Imports System.Windows.Forms


'Imports Autodesk.AutoCAD

Imports System
Imports System.Collections.Generic
'//*******************************************//
'//               Type Library                //
'//*******************************************//
'//               acdbmgd.dll                 //
'//*******************************************//
'imports Autodesk.AutoCAD.Runtime
'imports Autodesk.AutoCAD.LayerManager
'imports Autodesk.AutoCAD.GraphicsSystem
''Imports Autodesk.AutoCAD.GraphicsInterface‘注意该空间也有polyline，避免混淆’
'imports Autodesk.AutoCAD.Geometry
'imports Autodesk.AutoCAD.DatabaseServices.Filters
'imports Autodesk.AutoCAD.DatabaseServices
'imports Autodesk.AutoCAD.Colors
''//********************************************//
''//--------------------------------------------//
''//                 acmgd.dll                  //
''//--------------------------------------------//
'imports Autodesk.AutoCAD.Windows.ToolPalette
'imports Autodesk.AutoCAD.Windows
'imports Autodesk.AutoCAD.EditorInput
'imports Autodesk.AutoCAD.ApplicationServices

' 核心运行时和应用程序服务
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices

' 数据库和几何操作
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
' 用户交互
Imports ZwSoft.ZwCAD.EditorInput
Public Class Class_main
    ''Public doc As AcadDocument
    '' 自动执行
    '<CommandMethod("AutoRun")>
    'Public Shared Sub AutoRun()
    '    Dim doc As Document = Application.DocumentManager.MdiActiveDocument
    '    Dim ed As Editor = doc.Editor
    '    ed.WriteMessage(vbLf & "🎉『SITUO 传递系数法』 Getslidedata.dll 已成功加载！")
    '    ed.WriteMessage(vbLf & "📋 可用命令: Getslidedata")
    'End Sub
    <CommandMethod("MXEXP", CommandFlags.UsePickSet)> Public Sub Test()
        Try

            Dim docs As DocumentCollection = Application.DocumentManager
            Dim doc As Document = docs.MdiActiveDocument
            'Dim ed As Editor = Application.DocumentManager.MdiActiveDocument.Editor
            Dim ed As Editor = doc.Editor
            Dim db As Database = doc.Database

            Dim pile_x As New List(Of Double)() '记录桩的X坐标
            'Public doc As AcadDocument

            Dim version_name As String = "『SITUO 传递系数法』"
            ed.WriteMessage("####################################" & Environment.NewLine)
            ed.WriteMessage("开发者：杜金龙 1969399672@QQ.com" & Environment.NewLine)
            ed.WriteMessage(version_name & Environment.NewLine)
            ed.WriteMessage("####################################" & Environment.NewLine)

            'Dim number As Integer = 99999999
            'Dim ss_split_line As SelectionSet
            ''Dim ss_water As SelectionSet
            'Dim ss_landslide_point As SelectionSet
            'Dim ss_pile As SelectionSet
            'Dim ss_dim As AcadSelectionSet
            'Dim ss_water As AcadSelectionSet
            'Dim ss_point As AcadSelectionSet

            Dim flag_water As Boolean ' 默认值为False
            'Dim number_AB_point As Integer = 0
            'Dim output_list As ArrayList = New ArrayList
            Dim arr As ArrayList = New ArrayList
            Dim dataset_landslide_caldata As System.Data.DataSet = New DataSet
            Dim dataset_geometry_data As DataSet = New DataSet '存储点位坐标信息的各个datatable，如果没有没有地下水，则没有必要使用，因为只有一个datatable

            'dt_landslide_AB_point
            Dim datatable_landslide_AB_point As System.Data.DataTable = New System.Data.DataTable '注意这是一个仅仅存储滑坡前后缘点的datable。但是其结构和存储整个滑坡坐标的datatable相同，也可以使用其结构
            Dim dataset_landslide_AB_point As DataSet = New DataSet

            datatable_landslide_AB_point.Columns.Add("ID", System.Type.GetType("System.String"))
            datatable_landslide_AB_point.Columns.Add("x", System.Type.GetType("System.Double"))
            datatable_landslide_AB_point.Columns.Add("y1", System.Type.GetType("System.Double"))
            datatable_landslide_AB_point.Columns.Add("y2", System.Type.GetType("System.Double"))
            datatable_landslide_AB_point.Columns.Add("yw", System.Type.GetType("System.Double"))

            ' 滑坡滑动方向：默认从右往左滑动（后缘在右，x 降序），选 2 为从左往右滑动（后缘在左，x 升序）
            Dim slideDirIdx As Integer = PromptHelper.GetNumberChoice(ed, "请选择滑坡滑动方向",
                                                                       New String() {"从右往左", "从左往右"}, 0)
            If slideDirIdx < 0 Then Return
            Dim slideLeftToRight As Boolean = (slideDirIdx = 1)

            ed.WriteMessage(prefix_name & version_name & "第1步（1/4）：请选择滑坡水位线! (按工况顺序依次选择多个工况水位线，无水位线请按ESC或回车取消)" & Environment.NewLine)

            '' 创建 TypedValue 数组，定义过滤条件
            Dim acTypValAr_water(4) As TypedValue
            acTypValAr_water.SetValue(New TypedValue(DxfCode.Operator, "<OR"), 0)
            acTypValAr_water.SetValue(New TypedValue(DxfCode.Start, "Line"), 1)
            acTypValAr_water.SetValue(New TypedValue(DxfCode.Start, "LWPOLYLINE"), 2)
            acTypValAr_water.SetValue(New TypedValue(DxfCode.Start, "Polyline"), 3)
            acTypValAr_water.SetValue(New TypedValue(DxfCode.Operator, "OR>"), 4)
            '' 将过滤条件赋给 SelectionFilter 对象
            Dim acSelFtr_water As SelectionFilter = New SelectionFilter(acTypValAr_water)
            Dim psr_water As PromptSelectionResult = ed.GetSelection(acSelFtr_water)



            If psr_water.Status = PromptStatus.OK Then
                'ss_water = psr_water.Value

                'If ss_water.Count > 0 Then
                If psr_water.Value.Count > 0 Then
                    flag_water = True
                Else
                    ed.WriteMessage(version_name & "###未选择滑坡水位线！不影响运行###" & Environment.NewLine)
                    flag_water = False
                End If
            Else '如果不选择水位线，不影响运行
                ed.WriteMessage(version_name & "###未选择滑坡水位线！不影响运行###" & Environment.NewLine)
                flag_water = False '有意义，不要删’其他的不选也就不选了
            End If

            ed.WriteMessage(Environment.NewLine & prefix_name & version_name & "第2步（2/4）：请选择需要补充的点!（如滑坡前缘点、后缘点，需提前绘制并更改点样式以方便选择。无需要补充的点请按ESC或回车取消。）" & Environment.NewLine)

            '' 创建 TypedValue 数组，定义过滤条件
            Dim acTypValAr_landslide_point(0) As TypedValue
            acTypValAr_landslide_point.SetValue(New TypedValue(DxfCode.Start, "Point"), 0)
            Dim acSelFtr_point As SelectionFilter = New SelectionFilter(acTypValAr_landslide_point) ' 将过滤条件赋给 SelectionFilter 对象
            Dim psr_landslide_point As PromptSelectionResult = ed.GetSelection(acSelFtr_point)


            If psr_landslide_point.Status = PromptStatus.Cancel Then '如果不选择点，不影响运行
                'ed.WriteMessage(version_name & "###未选择滑坡前缘点、后缘点！###" & Environment.NewLine)
                'Application.ShowAlertDialog(version_name & "###未选择滑坡前缘点、后缘点！不影响运行###" & Environment.NewLine)
                ed.WriteMessage(version_name & "###未选择滑坡前缘点、后缘点！不影响运行###" & Environment.NewLine)
                'Exit Sub
            ElseIf psr_landslide_point.Status = PromptStatus.OK Then
                'ss_landslide_point = psr_landslide_point.Value
                If psr_landslide_point.Value.Count > 0 Then
                    Dim oids As ObjectId() = psr_landslide_point.Value.GetObjectIds
                    'number_AB_point = oids.Length
                    For ii = 0 To oids.Length - 1 Step 1
                        Dim oid As ObjectId = oids(ii)
                        Dim ent As Entity = Get_entity_by_objectid(db, oid)
                        If ent <> Nothing Then
                            If TypeOf (ent) Is DBPoint Then
                                Dim dbp As DBPoint = ent
                                Dim p3d As Point3d = dbp.Position
                                Dim dr As DataRow = datatable_landslide_AB_point.NewRow
                                dr("x") = p3d.X
                                dr("y1") = p3d.Y
                                dr("y2") = p3d.Y
                                dr("yw") = p3d.Y
                                datatable_landslide_AB_point.Rows.Add(dr)
                                'number_AB_point = number_AB_point + 1
                            End If
                        End If
                    Next
                End If
            End If

            ed.WriteMessage(Environment.NewLine & prefix_name & version_name & "第3步（3/4）：请选择桩所在的滑坡条块剖分线!(顺序随意，无桩请按ESC或回车取消。)" & Environment.NewLine)

            '' 创建 TypedValue 数组，定义过滤条件
            Dim acTypValAr_pile(4) As TypedValue
            acTypValAr_pile.SetValue(New TypedValue(DxfCode.Operator, "<OR"), 0)
            acTypValAr_pile.SetValue(New TypedValue(DxfCode.Start, "Line"), 1)
            acTypValAr_pile.SetValue(New TypedValue(DxfCode.Start, "LWPOLYLINE"), 2)
            acTypValAr_pile.SetValue(New TypedValue(DxfCode.Start, "Polyline"), 3)
            acTypValAr_pile.SetValue(New TypedValue(DxfCode.Operator, "OR>"), 4)
            Dim acSelFtr_pile As SelectionFilter = New SelectionFilter(acTypValAr_pile) ' 将过滤条件赋给 SelectionFilter 对象

            Dim psr_pile As PromptSelectionResult = ed.GetSelection(acSelFtr_pile)

            If psr_pile.Status = PromptStatus.Cancel Then
                'Application.ShowAlertDialog(version_name & "###未选择桩所在的滑坡条块剖分线！不影响运行###" & Environment.NewLine)
                ed.WriteMessage(version_name & "###未选择桩所在的滑坡条块剖分线！不影响运行###" & Environment.NewLine)
            ElseIf psr_pile.Status = PromptStatus.OK Then

                'ss_pile = psr_pile.Value
                'If ss_pile.Count > 0 Then
                If psr_pile.Value.Count > 0 Then
                    Dim objectIds_pile As ObjectId() = psr_pile.Value.GetObjectIds
                    For j = 0 To objectIds_pile.Length - 1
                        Dim id As ObjectId = objectIds_pile(j)
                        Dim ent_dim As Entity = Get_entity_by_objectid(db, id)

                        ''检查剖面线是否为一条竖直线’
                        'Dim X1_temp As Double
                        'Dim X2_temp As Double
                        'If TypeOf ent_dim Is Line Then
                        '    Dim lint_temp As Line = ent_dim
                        '    X1_temp = lint_temp.StartPoint.X
                        '    X2_temp = lint_temp.EndPoint.X

                        'ElseIf TypeOf ent_dim Is Polyline Then
                        '    Dim lint_temp As Polyline = ent_dim
                        '    X1_temp = lint_temp.StartPoint.X
                        '    X2_temp = lint_temp.EndPoint.X
                        'End If

                        'If X1_temp <> X2_temp Then
                        '    'Application.ShowAlertDialog("发现不合格剖面线（剖面线不竖直）!不影响程序运行。。。") '如果用框选的方法，则此处多余，因为可能是水位线和地面线和滑带
                        '    Continue For '执行下一个循环，不要用exit for
                        'ElseIf X1_temp = X2_temp Then
                        '    If pile_x.Contains(X1_temp) = False Then
                        '        pile_x.Add(X1_temp)
                        '    End If
                        'End If
                        If Is_straight_line(ent_dim) = True Then
                            Dim X1_temp As Double
                            If TypeOf ent_dim Is Line Then
                                Dim lint_temp As Line = ent_dim
                                X1_temp = lint_temp.StartPoint.X
                            ElseIf TypeOf ent_dim Is Polyline Then
                                Dim lint_temp As Polyline = ent_dim
                                X1_temp = lint_temp.StartPoint.X
                            End If

                            If pile_x.Contains(X1_temp) = False Then
                                pile_x.Add(X1_temp)
                            End If
                        Else
                            Continue For '执行下一个循环，不要用exit for
                            '发现不合格剖面线（剖面线不竖直）!不影响程序运行
                        End If
                        'If Is_straight_line(ent_dim) = True Then
                        '    Dim lint_temp As Line = ent_dim
                        '    Dim X1_temp As Double = lint_temp.StartPoint.X
                        '    If pile_x.Contains(X1_temp) = False Then
                        '        pile_x.Add(X1_temp)
                        '    End If
                        'Else
                        '    Continue For '执行下一个循环，不要用exit for
                        'End If

                        'Dim X, Y1, Y2, Yw As Double
                        'If TypeOf ent_dim Is Line Then
                        '    Dim lint_temp As Line = ent_dim
                        '    X = lint_temp.StartPoint.X
                        '    Y1 = Math.Min(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                        '    Y2 = Math.Max(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                        '    Yw = Y1
                        'ElseIf TypeOf ent_dim Is Polyline Then
                        '    Dim lint_temp As Polyline = ent_dim
                        '    X = lint_temp.StartPoint.X
                        '    Y1 = Math.Min(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                        '    Y2 = Math.Max(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                        '    Yw = Y1
                        'End If
                        'Dim dr As DataRow = dt_temp.NewRow
                        'dr("x") = X
                        'dr("y1") = Y1
                        'dr("y2") = Y2
                        'dr("yw") = Yw
                        'dt_temp.Rows.Add(dr)


                    Next

                Else
                    ed.WriteMessage(version_name & "###未选择桩所在的滑坡条块剖分线！不影响运行###" & Environment.NewLine)
                End If
            End If


            ed.WriteMessage(Environment.NewLine & prefix_name & version_name & "第4步（4/4）：请选择滑坡条块剖分线!(选择所有条块剖分线，顺序随意)" & Environment.NewLine)

            '' 创建 TypedValue 数组，定义过滤条件
            Dim acTypValAr_split_line(4) As TypedValue
            acTypValAr_split_line.SetValue(New TypedValue(DxfCode.Operator, "<OR"), 0)
            acTypValAr_split_line.SetValue(New TypedValue(DxfCode.Start, "Line"), 1)
            acTypValAr_split_line.SetValue(New TypedValue(DxfCode.Start, "LWPOLYLINE"), 2)
            acTypValAr_split_line.SetValue(New TypedValue(DxfCode.Start, "Polyline"), 3)
            acTypValAr_split_line.SetValue(New TypedValue(DxfCode.Operator, "OR>"), 4)
            Dim acSelFtr_split_line As SelectionFilter = New SelectionFilter(acTypValAr_split_line) ' 将过滤条件赋给 SelectionFilter 对象

            Dim psr_split_line As PromptSelectionResult = ed.GetSelection(acSelFtr_split_line)

            'If psr_split_line.Status = PromptStatus.Cancel Then '如果不选择剖面线，则无法继续运行
            '    Application.ShowAlertDialog(version_name & "###未选择剖面线,程序无法运行，已退出（#1）！###" & Environment.NewLine)
            '    Exit Sub
            'End If

            'If psr_split_line.Status = PromptStatus.OK Then
            '    'ss_split_line = psr_split_line.Value
            '    'If ss_split_line.Count = 0 Then
            '    If psr_split_line.Value.Count = 0 Then
            '        ed.WriteMessage(version_name & "###未选择剖面线,程序无法运行，已退出（#2）！###" & Environment.NewLine)
            '        Exit Sub
            '    End If

            If psr_split_line.Status = PromptStatus.Cancel Then
                ed.WriteMessage(version_name & "###未选择剖面线,程序无法运行，已退出（#1）！###" & Environment.NewLine)
                'Exit Sub
                Return
            ElseIf psr_split_line.Status = PromptStatus.OK Then
                'ss_split_line = psr_split_line.Value
                'If ss_split_line.Count = 0 Then
                If psr_split_line.Value.Count = 0 Then
                    ed.WriteMessage(version_name & "###未选择剖面线,程序无法运行，已退出（#2）！###" & Environment.NewLine)
                    'Exit Sub
                    Return
                End If
            Else
                '如果直接回车或者空格，那么psr_split_line.Status=error而不是ok，ok应该是已经选择了对象之后
                ed.WriteMessage(version_name & "###未选择剖面线,程序无法运行，已退出（#3）！###" & Environment.NewLine)
                Return '退出程序 估计和Exit Sub一样
            End If
            ed.WriteMessage(version_name & "###已选择剖分线数量(未剔除不合格剖分线)#：" & psr_split_line.Value.Count & Environment.NewLine)

            If flag_water = False Then '无地下水’
                Dim dt_temp As System.Data.DataTable = datatable_landslide_AB_point.Copy '注意此时dt_point已经包含了滑坡前后缘的点，复制结构和数据
                Dim objectIds_split_line As ObjectId() = psr_split_line.Value.GetObjectIds
                For j = 0 To objectIds_split_line.Length - 1
                    Dim id As ObjectId = objectIds_split_line(j)
                    Dim ent_dim As Entity = Get_entity_by_objectid(db, id)


                    ''检查剖面线是否为一条竖直线’
                    'Dim X1_temp As Double
                    'Dim X2_temp As Double
                    'If TypeOf ent_dim Is Line Then
                    '    Dim lint_temp As Line = ent_dim
                    '    X1_temp = lint_temp.StartPoint.X
                    '    X2_temp = lint_temp.EndPoint.X

                    'ElseIf TypeOf ent_dim Is Polyline Then
                    '    Dim lint_temp As Polyline = ent_dim
                    '    X1_temp = lint_temp.StartPoint.X
                    '    X2_temp = lint_temp.EndPoint.X
                    'End If

                    'If X1_temp <> X2_temp Then
                    '    'Application.ShowAlertDialog("发现不合格剖面线（剖面线不竖直）!不影响程序运行。。。") '如果用框选的方法，则此处多余，因为可能是水位线和地面线和滑带
                    '    Continue For '执行下一个循环，不要用exit for
                    'End If

                    'Dim X1_temp As Double
                    'Dim X2_temp As Double
                    If Is_straight_line(ent_dim) = True Then
                        'Dim lint_temp As Line = ent_dim
                        'X1_temp = lint_temp.StartPoint.X
                        'X2_temp = lint_temp.EndPoint.X
                    Else
                        Continue For '执行下一个循环，不要用exit for
                    End If

                    Dim X, Y1, Y2, Yw As Double
                    If TypeOf ent_dim Is Line Then
                        Dim lint_temp As Line = ent_dim
                        X = lint_temp.StartPoint.X
                        Y1 = Math.Min(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                        Y2 = Math.Max(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                        Yw = Y1
                    ElseIf TypeOf ent_dim Is Polyline Then
                        Dim lint_temp As Polyline = ent_dim
                        X = lint_temp.StartPoint.X
                        Y1 = Math.Min(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                        Y2 = Math.Max(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                        Yw = Y1
                    End If
                    Dim dr As DataRow = dt_temp.NewRow
                    dr("x") = X
                    dr("y1") = Y1
                    dr("y2") = Y2
                    dr("yw") = Yw
                    If pile_x.Contains(X) = False Then
                        dr("ID") = "*"
                    End If
                    dt_temp.Rows.Add(dr)

                Next

                dt_temp = SortLandslideSlices(ed, dt_temp, slideLeftToRight)
                dt_temp = NormalizeData(dt_temp)
                Dim dt_g As System.Data.DataTable = Process_data(dt_temp)
                dataset_landslide_caldata.Tables.Add(dt_g)
                arr.Add(" 工况" & 1)
                dataset_geometry_data.Tables.Add(dt_temp)


            End If

            If flag_water = True Then '有地下水’
                Dim objectIds_water As ObjectId() = psr_water.Value.GetObjectIds
                Dim objectIds_split_line As ObjectId() = psr_split_line.Value.GetObjectIds

                '####寻找前后缘点与水位线交点

                '注意 如果无前后缘点，则dataset_point_temp为空，有，则其tables数量为工况数（水位数），故后面使用要判定

                'If number_AB_point > 0 Then
                '    For j = 0 To datatable_landslide_AB_point.Rows.Count - 1
                '        Dim x1 As Double = datatable_landslide_AB_point.Rows(j)("x")
                '        Dim y1 As Double = datatable_landslide_AB_point.Rows(j)("y1")
                '        Dim x2 As Double = datatable_landslide_AB_point.Rows(j)("x")
                '        Dim y2 As Double = datatable_landslide_AB_point.Rows(j)("y1") + 1
                '        Dim ptStart As Point3d = New Point3d(x1, y1, 0)
                '        Dim ptEnd As Point3d = New Point3d(x2, y2, 0)
                '        Dim acLine As Line = New Line(ptStart, ptEnd)

                '        For n = 0 To objectIds_water.Length - 1
                '            Dim oid_water As ObjectId = objectIds_water(n)
                '            Dim ent_water As Entity = Get_entity_by_objectid(db, oid_water)
                '            Dim pt3dCol As Point3dCollection = New Point3dCollection()
                '            'Dim oid_dim As ObjectId = oids_dim(j)
                '            'Dim ent_dim As Entity = Get_entity_by_objectid(db, oid_dim)
                '            acLine.IntersectWith(ent_water, Intersect.ExtendThis, pt3dCol, IntPtr.Zero, IntPtr.Zero)
                '            'Dim dt_temp As System.Data.DataTable = datatable_landslide_AB_point.Copy

                '            If pt3dCol.Count = 0 Then '没有交点
                '                Application.ShowAlertDialog("寻找前后缘点与水位线交点报错1#！。。。")
                '            ElseIf pt3dCol.Count = 1 Then
                '                Dim poi As Point3d = pt3dCol(0)
                '                Dim Y, Yw As Double
                '                Y = datatable_landslide_AB_point.Rows(j)("y1")
                '                Yw = poi.Y
                '                If Yw < y1 Then
                '                    'dt_temp.Rows(j)("yw") = y1
                '                    datatable_landslide_AB_point.Rows(j)("yw") = y1
                '                Else
                '                    'dt_temp.Rows(j)("yw") = Yw
                '                    datatable_landslide_AB_point.Rows(j)("yw") = Yw
                '                End If
                '            Else
                '                Application.ShowAlertDialog("寻找前后缘点与水位线交点报错2#！。。。")
                '            End If
                '            'dataset_geometry_data.Tables.Add(dt_temp)
                '        Next
                '    Next

                ''End If
                'If number_AB_point > 0 Then
                If datatable_landslide_AB_point.Rows.Count > 0 Then
                    For n = 0 To objectIds_water.Length - 1
                        Dim oid_water As ObjectId = objectIds_water(n)
                        Dim ent_water As Entity = Get_entity_by_objectid(db, oid_water)

                        'Dim oid_dim As ObjectId = oids_dim(j)
                        'Dim ent_dim As Entity = Get_entity_by_objectid(db, oid_dim)

                        For j = 0 To datatable_landslide_AB_point.Rows.Count - 1
                            Dim x1 As Double = datatable_landslide_AB_point.Rows(j)("x")
                            Dim y1 As Double = datatable_landslide_AB_point.Rows(j)("y1")
                            Dim x2 As Double = datatable_landslide_AB_point.Rows(j)("x")
                            Dim y2 As Double = datatable_landslide_AB_point.Rows(j)("y1") + 1
                            Dim ptStart As Point3d = New Point3d(x1, y1, 0)
                            Dim ptEnd As Point3d = New Point3d(x2, y2, 0)
                            Dim acLine As Line = New Line(ptStart, ptEnd)
                            Dim pt3dCol As Point3dCollection = New Point3dCollection()
                            acLine.IntersectWith(ent_water, Intersect.ExtendThis, pt3dCol, IntPtr.Zero, IntPtr.Zero)
                            'Intersect.ExtendThis
                            '延长当前实体（acLine）来寻找与其他实体（ent_water）的交点
                            'Dim dt_temp As System.Data.DataTable = datatable_landslide_AB_point.Copy
                            'If IsDBNull(pt3dCol) Then
                            '    Application.ShowAlertDialog("报错IsDBNull(pt3dCol) ！。。。")
                            'End If

                            If pt3dCol.Count = 0 Then '没有交点
                                Application.ShowAlertDialog("寻找前后缘点与水位线交点报错（#4）！。。。没有交点")
                            ElseIf pt3dCol.Count = 1 Then
                                Dim poi As Point3d = pt3dCol(0)
                                Dim Y, Yw As Double
                                Y = datatable_landslide_AB_point.Rows(j)("y1")
                                Yw = poi.Y
                                If Yw < y1 Then
                                    'dt_temp.Rows(j)("yw") = y1
                                    datatable_landslide_AB_point.Rows(j)("yw") = y1
                                Else
                                    'dt_temp.Rows(j)("yw") = Yw
                                    datatable_landslide_AB_point.Rows(j)("yw") = Yw
                                End If
                            ElseIf pt3dCol.Count > 1 Then
                                Application.ShowAlertDialog("寻找前后缘点与水位线交点报错（#5）！。。。交点个数" & pt3dCol.Count & ">1" & pt3dCol(0).X & pt3dCol(0).Y & pt3dCol(1).X & pt3dCol(1).Y)
                            End If
                            'dataset_geometry_data.Tables.Add(dt_temp)
                        Next
                        Dim dt_g As System.Data.DataTable = datatable_landslide_AB_point.Copy
                        dataset_landslide_AB_point.Tables.Add(dt_g)
                    Next
                End If


                '####寻找剖面线与水位线交点
                For i = 0 To objectIds_water.Length - 1
                    'Dim dt_temp As System.Data.DataTable = datatable_landslide_AB_point.Copy '注意cad的命名空间里面也有1个datatable类型注意dt_point 可能为空，仅复制结构
                    Dim dt_temp As System.Data.DataTable
                    If dataset_landslide_AB_point.Tables.Count > 0 Then
                        dt_temp = dataset_landslide_AB_point.Tables(i).Copy ''bug，如果没有选择前后点，20251014
                    Else
                        dt_temp = datatable_landslide_AB_point.Copy '此时其实仅仅复制结构
                    End If


                    'If dataset_geometry_data.Tables.Count > 0 Then '看不懂20251012  dataset_point_temp.Tables(i).Copy似乎无必要
                    '    dt_temp = dataset_geometry_data.Tables(i).Copy
                    'Else
                    '    dt_temp = dt_landslide_AB_point.Copy
                    'End If
                    'dt_temp = datatable_landslide_AB_point.Copy

                    'For Each ent In ss_dim
                    Dim oid_water As ObjectId = objectIds_water(i)
                    Dim ent_water As Entity = Get_entity_by_objectid(db, oid_water)

                    For j = 0 To objectIds_split_line.Length - 1
                        Dim pt3dCol As Point3dCollection = New Point3dCollection()
                        Dim oid_dim As ObjectId = objectIds_split_line(j)
                        Dim ent_dim As Entity = Get_entity_by_objectid(db, oid_dim)

                        ''检查剖面线是否为一条竖直线’
                        'Dim X1_temp As Double
                        'Dim X2_temp As Double
                        'If TypeOf ent_dim Is Line Then
                        '    Dim lint_temp As Line = ent_dim
                        '    X1_temp = lint_temp.StartPoint.X
                        '    X2_temp = lint_temp.EndPoint.X

                        'ElseIf TypeOf ent_dim Is Polyline Then
                        '    Dim lint_temp As Polyline = ent_dim
                        '    X1_temp = lint_temp.StartPoint.X
                        '    X2_temp = lint_temp.EndPoint.X
                        'End If

                        'If X1_temp <> X2_temp Then
                        '    'Application.ShowAlertDialog("发现不合格剖面线（剖面线不竖直）!不影响程序运行。。。") '如果用框选的方法，则此处多余，因为可能是水位线和地面线和滑带
                        '    Continue For '执行下一个循环，不要用exit for
                        'End If

                        If Is_straight_line(ent_dim) = True Then

                        Else
                            Continue For '执行下一个循环，不要用exit for
                        End If

                        '确定交点
                        ent_dim.IntersectWith(ent_water, Intersect.ExtendThis, pt3dCol, IntPtr.Zero, IntPtr.Zero)
                        If pt3dCol.Count = 0 Then '没有交点
                            Dim X, Y1, Y2, Yw As Double
                            If TypeOf ent_dim Is Line Then
                                Dim lint_temp As Line = ent_dim
                                X = lint_temp.StartPoint.X
                                Y1 = Math.Min(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                                Y2 = Math.Max(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                                Yw = Y1
                            ElseIf TypeOf ent_dim Is Polyline Then
                                Dim lint_temp As Polyline = ent_dim
                                X = lint_temp.StartPoint.X
                                Y1 = Math.Min(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                                Y2 = Math.Max(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                                Yw = Y1
                            End If
                            Dim dr As DataRow = dt_temp.NewRow
                            dr("x") = X
                            dr("y1") = Y1
                            dr("y2") = Y2
                            dr("yw") = Yw 'yw就是y1
                            dt_temp.Rows.Add(dr)
                            Application.ShowAlertDialog("寻找剖面线与水位线交点，无交点(，不常见，需注意)!。。。")
                        ElseIf pt3dCol.Count = 1 Then
                            'ed.WriteMessage(version_name & "有1个交点。。。" & Environment.NewLine)
                            Dim poi As Point3d = pt3dCol(0)
                            Dim X, Y1, Y2, Yw As Double
                            If TypeOf ent_dim Is Line Then
                                Dim lint_temp As Line = ent_dim
                                X = lint_temp.StartPoint.X
                                Y1 = Math.Min(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                                Y2 = Math.Max(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                                Yw = poi.Y
                            ElseIf TypeOf ent_dim Is Polyline Then
                                Dim lint_temp As Polyline = ent_dim
                                X = lint_temp.StartPoint.X
                                Y1 = Math.Min(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                                Y2 = Math.Max(lint_temp.StartPoint.Y, lint_temp.EndPoint.Y)
                                Yw = poi.Y
                            End If
                            Dim dr As DataRow = dt_temp.NewRow
                            dr("x") = X
                            dr("y1") = Y1
                            dr("y2") = Y2

                            If Yw < Y1 Then
                                dr("yw") = Y1
                            Else
                                dr("yw") = Yw
                            End If

                            If pile_x.Contains(X) = True Then
                                dr("ID") = "*"
                            End If
                            dt_temp.Rows.Add(dr)

                        ElseIf pt3dCol.Count > 1 Then
                            Dim poi As Point3d = pt3dCol(0)
                            'ed.WriteMessage(version_name & "寻找交点报错。。。" & Environment.NewLine)
                            Application.ShowAlertDialog("（#6）寻找剖面线与水位线交点报错，交点数>1。。。" & "条块编号=" & j & ",交点数量=" & pt3dCol.Count & "x=" & poi.X & "y=" & poi.Y)
                            Dim poi2 As Point3d = pt3dCol(1)
                            Application.ShowAlertDialog("（#7）寻找剖面线与水位线交点报错，交点数>1。。。" & "条块编号=" & j & ",交点数量=" & pt3dCol.Count & "x2=" & poi2.X & "y2=" & poi2.Y)
                        End If



                    Next
                    dt_temp = SortLandslideSlices(ed, dt_temp, slideLeftToRight)
                    dt_temp = NormalizeData(dt_temp)
                    Dim dt_g As System.Data.DataTable = Process_data(dt_temp)
                    dataset_landslide_caldata.Tables.Add(dt_g)
                    arr.Add(" 工况" & i + 1)
                    dataset_geometry_data.Tables.Add(dt_temp) 'bug
                Next


            End If

            'Dim str_file As String = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(db.Filename), "剖面" & DateTime.Now.ToString("hh:mm:ss") & ".xls")
            Dim str_file As String = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(db.Filename), "剖面计算数据" & DateTime.Now.ToString("yyyyMMddHHmmss") & ".xlsx")
            '剖面几何图形数据并入同一工作簿，作为隐藏工作表（剖面几何图形数据_工况i）
            Dim hidden_sheet_names As New System.Collections.Generic.List(Of String)
            Dim geo_index As Integer = 0
            Do While dataset_geometry_data.Tables.Count > 0
                geo_index += 1
                Dim dt_geo As System.Data.DataTable = dataset_geometry_data.Tables(0)
                Dim geo_sheet_name As String = "剖面几何图形数据_工况" & geo_index
                dataset_geometry_data.Tables.Remove(dt_geo)
                dt_geo.TableName = geo_sheet_name
                dataset_landslide_caldata.Tables.Add(dt_geo)
                arr.Add(geo_sheet_name)
                hidden_sheet_names.Add(geo_sheet_name)
            Loop
            Export_dataset_to_excel(dataset_landslide_caldata, str_file, arr, Nothing, Nothing, hidden_sheet_names.ToArray())
            ed.WriteMessage(version_name & "###滑坡条块数据导出完毕！###" & Environment.NewLine)
            ed.WriteMessage(version_name & "文件保存位置：" & str_file & Environment.NewLine)
        Catch ex As system.Exception
            LogError(ex) ' 记录错误
            Application.ShowAlertDialog($"崩溃: {ex.Message}")
        End Try
    End Sub

    'Private Sub LogError(ex As System.Exception)
    '    File.AppendAllText("C:\CAD_Errors.log",
    '    $"[{DateTime.Now}] {ex.ToString()}{vbCrLf}{vbCrLf}")
    'End Sub


    Public Function Get_entity_by_objectid(ByVal db As Database, ByVal id As ObjectId) As Entity
        Using acTrans As Transaction = db.TransactionManager.StartTransaction()
            Dim dbo As Entity = acTrans.GetObject(id, OpenMode.ForRead)
            acTrans.Commit()
            Return dbo
        End Using
        'Return Nothing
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
