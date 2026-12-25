Imports System.Collections.Generic
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：DLATTR  查看（调整）设计纵线属性。
''' 选中设计纵线后，在一个窗体中显示并调整名称、各节点设计高程 Z；
''' 原有放坡参数段不在此窗口编辑且写回时原样保留。确定后写回 HW_terrain XData 并同步三维多段线节点 Z；
''' 地形剖切 TNSEC 切到该纵线时剖面标记按新名称显示。
''' </summary>
Public Class Command_DesignLineProps

    <CommandMethod("DLATTR")>
    Public Sub EditDesignLineProps()
        Dim doc As Document = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "查看（调整）设计纵线属性 DLATTR")
        Try
            ' 1. 选择设计纵线（二维/三维多段线）并确认带 HW_terrain 的「设计纵线」属性
            Dim lineId As ObjectId = ObjectId.Null
            Dim axisName As String = ""
            Do
                Dim opt As New PromptEntityOptions(vbLf & prefix_name & "请选择设计纵线（按 ESC 取消）: ")
                opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择设计纵线（二维多段线或三维多段线）。")
                Command_HwSlope.AllowAxisClasses(opt)
                Dim res As PromptEntityResult = ed.GetEntity(opt)
                If res.Status <> PromptStatus.OK Then
                    ed.WriteMessage(vbLf & prefix_name & "已取消，未修改设计纵线属性。")
                    Return
                End If
                If TryReadAxisName(db, res.ObjectId, axisName) Then
                    lineId = res.ObjectId
                    Exit Do
                End If
                ed.WriteMessage(vbLf & prefix_name & "所选对象不是设计纵线（缺少 " & Command_SweepSlope.CUT_XDATA_APP &
                                " 中的「" & Command_SweepSlope.OT_AXIS & "」属性），请重新选择。")
            Loop

            ' 2. 读节点坐标、节点设计高程与已有放坡参数（参数仅用于写回时原样保留）
            Dim verts As List(Of Point3d) = Command_HwSlope.AxisVertices(db, lineId)
            If verts.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "设计纵线节点不足 2 个，无法编辑属性。")
                Return
            End If
            Dim nodeZ As Double() = Nothing
            Dim zErr As String = ""
            If Not Command_HwSlope.TryReadNodeZ(db, lineId, verts.Count, nodeZ, zErr) Then
                nodeZ = New Double(verts.Count - 1) {}
                For i As Integer = 0 To verts.Count - 1
                    nodeZ(i) = verts(i).Z
                Next
                ed.WriteMessage(vbLf & prefix_name & "原节点设计高程无效（" & zErr & "），已按节点 Z 显示，确定后将按当前表重新写入。")
            End If
            Dim p As SlopeParams = Nothing
            Dim pErr As String = ""
            Command_HwSlope.TryReadParams(db, lineId, p, pErr)

            ' 3. 弹属性窗体；确定时窗体写回名称、节点 Z，并原样保留已有放坡参数
            Using dlg As New Form_DesignLineProps(db, lineId, verts, axisName, nodeZ, p)
                If dlg.ShowDialog() = DialogResult.OK Then
                    ed.WriteMessage(vbLf & prefix_name & "已更新设计纵线「" & dlg.SavedName & "」的属性（名称、节点设计高程）。")
                Else
                    ed.WriteMessage(vbLf & prefix_name & "已取消，未修改设计纵线属性。")
                End If
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "查看设计纵线属性出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>读多段线上 HW_terrain 扩展数据并确认对象类型为「设计纵线」，同时取出名称。</summary>
    Private Shared Function TryReadAxisName(db As Database, lineId As ObjectId, ByRef axisName As String) As Boolean
        axisName = Command_SweepSlope.OT_AXIS
        If Not lineId.IsValid OrElse lineId.IsErased Then Return False
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim ent As Entity = TryCast(tr.GetObject(lineId, OpenMode.ForRead), Entity)
            If ent Is Nothing Then Return False
            Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, Command_SweepSlope.CUT_XDATA_APP)
            If vals Is Nothing OrElse vals.Count = 0 Then Return False
            If Not String.Equals(Convert.ToString(vals(0).Value), Command_SweepSlope.OT_AXIS, StringComparison.Ordinal) Then Return False
            axisName = Command_HwSlope.AxisNameFromVals(vals)
            tr.Commit()
            Return True
        End Using
    End Function

End Class