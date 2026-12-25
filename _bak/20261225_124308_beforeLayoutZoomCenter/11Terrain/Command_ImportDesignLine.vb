Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：impdx  从参数文件导入设计纵线并布置到当前图纸。
''' 读取「设计纵线和放坡参数.json」（SlopeParams 捆绑格式）：
''' 1) 文件内含有效设计纵线节点时，按原坐标绘制开放三维多段线（顶点 Z 即设计高程），
'''    写入「HW地形剖切 / 设计纵线」XData，归入设计纵线图层（黄色、0.25），
'''    口径与 HW_slope 录高程命令一致，可直接被 wfpsw 选取；
''' 2) 文件内放坡参数有效时，一并读入内存缓存（Cut/Fill 两个 dt），后续打开参数窗体直接沿用；
'''    纵线与参数相互独立：缺其一不影响另一方导入。
''' </summary>
Public Class Command_ImportDesignLine

    <CommandMethod("DLIMP")>
    Public Sub ImportDesignLine()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "从文件导入设计纵线 impdx")

        Try
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Title = prefix_name & "选择放坡参数/设计纵线文件"
            ofd.Filter = "放坡参数文件 (*.json)|*.json|所有文件 (*.*)|*.*"
            ofd.CheckFileExists = True
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim filePath As String = ofd.FileName

            Dim p As SlopeParams = Nothing
            Dim nodes As List(Of DesignNode) = Nothing
            Dim err As String = ""
            Dim bundleOk As Boolean = SlopeParams.LoadBundle(filePath, p, nodes, err)
            If Not bundleOk Then
                System.Windows.Forms.MessageBox.Show(
                    "文件不是有效的放坡参数/设计纵线文件：" & vbCrLf & err,
                    "导入设计纵线", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning)
                ed.WriteMessage(vbLf & prefix_name & "导入失败：" & err)
                Return
            End If

            ' 1) 设计纵线有效性校验：节点数 ≥2 且坐标有限；无效则提示后退出，不绘制纵线。
            If nodes Is Nothing OrElse nodes.Count < 2 OrElse Not CoordsValid(nodes) Then
                System.Windows.Forms.MessageBox.Show(
                    "文件中没有有效的设计纵线节点（至少 2 个，且坐标不能为空/无穷），未布置纵线。",
                    "导入设计纵线", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning)
                ed.WriteMessage(vbLf & prefix_name & "设计纵线无效，命令退出。")
                Return
            End If
            Dim lineDrawn As Boolean = DrawDesignLine(db, nodes)
            ed.WriteMessage(vbLf & "✅ " & prefix_name & "已按原坐标布置设计纵线 " & nodes.Count &
                            " 个节点（XData 程序名 " & Command_SweepSlope.CUT_XDATA_APP & "、对象类型 " &
                            Command_SweepSlope.OT_AXIS & "），图层 " & Command_HwSlope.LAYER_DESIGN &
                            "（颜色随层＝黄色、线宽随层＝0.25）。")
            ' 纵线不在当前视野内时自动缩放到纵线范围，免去手动 Z→E（Zoom Extents）
            ZoomIfOutside(ed, BoundsOf(nodes))

            ' 2) 放坡参数独立校验：有效才读入内存缓存（Cut/Fill 两个 dt）；无效不导入参数。
            If p IsNot Nothing Then
                SlopeParams.MemoryParams = p.Clone()
                ed.WriteMessage(vbLf & prefix_name & "放坡参数已读入内存：挖方 " &
                                p.CountOf(True) & " 级，填方 " & p.CountOf(False) & " 级。")
            Else
                ed.WriteMessage(vbLf & prefix_name & "文件内放坡参数无效，未导入参数（后续放坡将使用默认参数）。")
            End If

            ' 3) 文件内记录的数模文件：存在、未被占用且有效时一并载入并绑定到当前图纸
            Dim tin As String = If(p IsNot Nothing, p.TinPath, "")
            If tin <> "" Then
                Dim why As String = TinModelManager.LoadAndBind(db, ed, tin)
                If why = "" Then
                    ed.WriteMessage(vbLf & prefix_name & "已载入数模：" & tin & "，如需更换请重新指定数模文件（tinset）。")
                Else
                    ed.WriteMessage(vbLf & prefix_name & "文件内的数模未载入（" & why & "），如需使用请重新指定数模文件（tinset）。")
                End If
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "导入设计纵线出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>纵线节点坐标有效性：X/Y/Z 均为有限实数（非 NaN、非无穷）。</summary>
    Private Shared Function CoordsValid(nodes As List(Of DesignNode)) As Boolean
        For Each n As DesignNode In nodes
            If Double.IsNaN(n.X) OrElse Double.IsInfinity(n.X) OrElse
               Double.IsNaN(n.Y) OrElse Double.IsInfinity(n.Y) OrElse
               Double.IsNaN(n.Z) OrElse Double.IsInfinity(n.Z) Then
                Return False
            End If
        Next
        Return True
    End Function

    ''' <summary>按节点原坐标绘制开放三维多段线（顶点 Z = 设计高程），写入高程 XData、归入设计纵线图层。成功返回 True。</summary>
    Private Shared Function DrawDesignLine(db As Database, nodes As List(Of DesignNode)) As Boolean
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            XDataHelper.EnsureRegApp(db, tr, Command_SweepSlope.CUT_XDATA_APP)
            Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr,
                Command_HwSlope.LAYER_DESIGN, Command_HwSlope.DESIGN_ACI, Command_HwSlope.DESIGN_LW)

            Dim col As New Point3dCollection()
            For i As Integer = 0 To nodes.Count - 1
                col.Add(New Point3d(nodes(i).X, nodes(i).Y, nodes(i).Z))
            Next
            Dim pl As New Polyline3d(Poly3dType.SimplePoly, col, False)
            pl.LayerId = layerId
            ' 颜色随层：ByLayer 特殊索引为 256（0 是 ByBlock 随块，不可传入）
            pl.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
            pl.LineWeight = LineWeight.ByLayer

            Dim nodeZ(nodes.Count - 1) As Double
            For i As Integer = 0 To nodes.Count - 1 : nodeZ(i) = nodes(i).Z : Next

            ' 先入库再写 XData：WriteElevXData 要用 ent.Database 注册程序名，未入库的实体这个属性是 Nothing
            btr.AppendEntity(pl)
            tr.AddNewlyCreatedDBObject(pl, True)
            Command_HwSlope.WriteElevXData(pl, nodeZ, tr)
            DrawOrderHelper.BringToTop(tr, btr, pl.ObjectId)
            tr.Commit()
        End Using
        Return True
    End Function

    ''' <summary>纵线节点的平面范围（绘制在 Z=0 平面，取节点 XY 包围盒）。</summary>
    Private Shared Function BoundsOf(nodes As List(Of DesignNode)) As Extents3d
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
        For Each n As DesignNode In nodes
            If n.X < minX Then minX = n.X
            If n.X > maxX Then maxX = n.X
            If n.Y < minY Then minY = n.Y
            If n.Y > maxY Then maxY = n.Y
        Next
        Return New Extents3d(New Point3d(minX, minY, 0.0), New Point3d(maxX, maxY, 0.0))
    End Function

    ''' <summary>
    ''' 纵线完全在当前视野内（含 5% 余量）则不动视野；否则把视野缩放到纵线范围
    ''' （20% 边距 + 视口宽高比修正）。用标准 WCS→DCS 变换（含视图旋转/视点），
    ''' 平面视图与带扭转视图下都正确。
    ''' </summary>
    Private Shared Sub ZoomIfOutside(ed As Editor, ext As Extents3d)
        Dim vtr As ViewTableRecord = ed.GetCurrentView()
        If vtr Is Nothing OrElse vtr.Height <= 1.0E-9 OrElse vtr.Width <= 1.0E-9 Then Return
        ' WCS → DCS：先按视图方向立平面，再叠加视点位移与视图旋转
        Dim extDc As Extents3d = ext
        extDc.TransformBy(Matrix3d.PlaneToWorld(New Plane(Point3d.Origin, vtr.ViewDirection)))
        extDc.TransformBy(Matrix3d.Displacement(vtr.Target - Point3d.Origin) *
                          Matrix3d.Rotation(vtr.ViewTwist, vtr.ViewDirection, Point3d.Origin))

        Dim hw As Double = vtr.Width / 2.0, hh As Double = vtr.Height / 2.0
        Dim cx As Double = vtr.CenterPoint.X, cy As Double = vtr.CenterPoint.Y
        If extDc.MinPoint.X >= cx - hw * 0.95 AndAlso extDc.MaxPoint.X <= cx + hw * 0.95 AndAlso
           extDc.MinPoint.Y >= cy - hh * 0.95 AndAlso extDc.MaxPoint.Y <= cy + hh * 0.95 Then Return

        Dim w As Double = extDc.MaxPoint.X - extDc.MinPoint.X
        Dim h As Double = extDc.MaxPoint.Y - extDc.MinPoint.Y
        If w < 1.0E-9 Then w = 1.0
        If h < 1.0E-9 Then h = 1.0
        vtr.CenterPoint = New Point2d((extDc.MinPoint.X + extDc.MaxPoint.X) / 2.0,
                                      (extDc.MinPoint.Y + extDc.MaxPoint.Y) / 2.0)
        Dim ar As Double = vtr.Width / vtr.Height
        vtr.Width = Math.Max(w, h * ar) * 1.2
        vtr.Height = Math.Max(h, w / ar) * 1.2
        ed.SetCurrentView(vtr)
    End Sub

End Class
