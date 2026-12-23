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
''' 1) 文件内含有效设计纵线节点时，按原坐标绘制开放多段线，写入 HW_slope 设计高程 XData，
'''    归入设计纵线图层（黄色、0.15），口径与 HW_slope 录高程命令一致，可直接被 wfpsw 选取；
''' 2) 文件内放坡参数有效时，一并读入内存缓存（Cut/Fill 两个 dt），后续打开参数窗体直接沿用；
'''    纵线与参数相互独立：缺其一不影响另一方导入。
''' </summary>
Public Class Command_ImportDesignLine

    <CommandMethod("impdx")>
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
                            " 个节点（XData 设计高程已写入）。")

            ' 2) 放坡参数独立校验：有效才读入内存缓存（Cut/Fill 两个 dt）；无效不导入参数。
            If p IsNot Nothing Then
                SlopeParams.MemoryParams = p.Clone()
                ed.WriteMessage(vbLf & prefix_name & "放坡参数已读入内存：挖方 " &
                                p.CountOf(True) & " 级，填方 " & p.CountOf(False) & " 级。")
            Else
                ed.WriteMessage(vbLf & prefix_name & "文件内放坡参数无效，未导入参数（后续放坡将使用默认参数）。")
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

    ''' <summary>按节点原坐标绘制开放多段线并写入高程 XData、归入设计纵线图层。成功返回 True。</summary>
    Private Shared Function DrawDesignLine(db As Database, nodes As List(Of DesignNode)) As Boolean
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            XDataHelper.EnsureRegApp(db, tr, Command_HwSlope.XDATA_APP)
            Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr,
                Command_HwSlope.LAYER_DESIGN, Command_HwSlope.DESIGN_ACI, Command_HwSlope.DESIGN_LW)

            Dim pl As New Polyline()
            For i As Integer = 0 To nodes.Count - 1
                pl.AddVertexAt(i, New Point2d(nodes(i).X, nodes(i).Y), 0.0, 0.0, 0.0)
            Next
            pl.ConstantWidth = Command_HwSlope.DESIGN_WIDTH
            pl.LayerId = layerId
            ' 颜色随层：ByLayer 特殊索引为 256（0 是 ByBlock 随块，不可传入）
            pl.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
            pl.LineWeight = LineWeight.ByLayer

            Dim nodeZ(nodes.Count - 1) As Double
            For i As Integer = 0 To nodes.Count - 1 : nodeZ(i) = nodes(i).Z : Next
            Command_HwSlope.WriteElevXData(pl, nodeZ)

            btr.AppendEntity(pl)
            tr.AddNewlyCreatedDBObject(pl, True)
            DrawOrderHelper.BringToTop(tr, btr, pl.ObjectId)
            tr.Commit()
        End Using
        Return True
    End Function

End Class
