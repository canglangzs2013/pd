Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：expdx  把所选设计纵线及其放坡参数导出为同一 JSON 文件。
''' 流程：选择设计纵线 → 校验有效性（与 wfpsw / HW_slope 同口径，读 HW_slope 设计高程 XData）→
''' 放坡参数优先取该纵线绑定的 XData 参数，其次内存缓存，再无则取内置默认；
''' 弹出保存对话框，默认文件名「未命名设计纵线」，默认目录为当前图纸所在文件夹。
''' 导出格式与 impdx 导入命令一致（SlopeParams 捆绑 JSON：纵线节点 + 挖/填分级表）。
''' </summary>
Public Class Command_ExportDesignLine

    <CommandMethod("expdx")>
    Public Sub ExportDesignLine()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "导出设计纵线到文件 expdx")

        Try
            Dim lineId As ObjectId
            If Not SelectPolyline(ed, "请选择设计纵线多段线: ", lineId) Then Return
            Dim pl As Polyline = ReadPolyline(db, lineId)
            If pl Is Nothing OrElse pl.NumberOfVertices < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "纵线无效或节点不足 2 个，命令退出。")
                Return
            End If
            Dim verts As New List(Of Point3d)()
            For i As Integer = 0 To pl.NumberOfVertices - 1
                verts.Add(pl.GetPoint3dAt(i))
            Next

            ' 1) 校验纵线设计高程（与 wfpsw 同一口径）：无效则提示后退出。
            Dim nodeZ(verts.Count - 1) As Double
            Dim zErr As String = ""
            If Not Command_HwSlope.TryReadNodeZ(db, lineId, verts.Count, nodeZ, zErr) Then
                System.Windows.Forms.MessageBox.Show(
                    zErr & vbCrLf & vbCrLf &
                    "所选设计纵线无效，请先运行命令 " & Command_HwSlope.XDATA_APP &
                    " 设置各节点设计高程后再导出。",
                    "导出设计纵线 - 设计纵线无效", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning)
                ed.WriteMessage(vbLf & prefix_name & zErr & "请先运行 " & Command_HwSlope.XDATA_APP &
                                " 设置设计纵线的设计高程。")
                Return
            End If

            ' 2) 组装纵线节点（坐标 + 设计高程）。
            Dim nodes As New List(Of DesignNode)()
            For i As Integer = 0 To verts.Count - 1
                nodes.Add(New DesignNode(verts(i).X, verts(i).Y, nodeZ(i)))
            Next

            ' 3) 放坡参数来源：纵线 XData 绑定参数 → 内存缓存 → 内置默认。
            Dim p As SlopeParams = Nothing
            Dim perr As String = ""
            If Command_HwSlope.TryReadParams(db, lineId, p, perr) Then
                p = p.Clone()
            ElseIf SlopeParams.MemoryParams IsNot Nothing Then
                p = SlopeParams.MemoryParams.Clone()
            Else
                p = SlopeParams.Defaults()
            End If
            p.DesignLine.Clear()
            For Each n As DesignNode In nodes
                p.DesignLine.Add(New DesignNode(n.X, n.Y, n.Z))
            Next
            ' 当前有数模文件时，数模路径一并写入导出文件（导入时据此自动载入）
            p.TinPath = If(TinModelManager.Current IsNot Nothing AndAlso IO.File.Exists(TinModelManager.BoundPath),
                           TinModelManager.BoundPath, "")

            ' 4) 保存对话框：默认文件名「未命名设计纵线」，默认目录为当前图纸所在文件夹。
            Using sfd As New System.Windows.Forms.SaveFileDialog()
                sfd.Title = "导出设计纵线"
                sfd.Filter = "放坡参数文件 (*.json)|*.json|所有文件 (*.*)|*.*"
                sfd.DefaultExt = "json"
                sfd.AddExtension = True
                sfd.FileName = SlopeParams.ExportFileName
                Dim dir As String = SlopeParams.DrawingFolder(db)
                If dir <> "" AndAlso IO.Directory.Exists(dir) Then sfd.InitialDirectory = dir
                If sfd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                    ed.WriteMessage(vbLf & prefix_name & "已取消导出。")
                    Return
                End If
                Try
                    p.SaveFile(sfd.FileName)
                    System.Windows.Forms.MessageBox.Show(
                        "设计纵线与放坡参数已导出：" & vbCrLf & sfd.FileName,
                        "导出设计纵线", System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information)
                    ed.WriteMessage(vbLf & "✅ " & prefix_name & "已导出设计纵线 " & nodes.Count &
                                    " 个节点及放坡参数：" & sfd.FileName &
                                    If(p.TinPath = "", "（当前无数模，未记录数模路径）",
                                       "（数模：" & p.TinPath & "）"))
                Catch ex As System.Exception
                    System.Windows.Forms.MessageBox.Show("导出失败：" & ex.Message, "导出设计纵线",
                                    System.Windows.Forms.MessageBoxButtons.OK,
                                    System.Windows.Forms.MessageBoxIcon.Error)
                    ed.WriteMessage(vbLf & prefix_name & "导出失败：" & ex.Message)
                End Try
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "导出设计纵线出错：" & ex.Message)
        End Try
    End Sub

    Private Shared Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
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

    Private Shared Function ReadPolyline(db As Database, lineId As ObjectId) As Polyline
        Dim pl As Polyline = Nothing
        Using ro As Transaction = db.TransactionManager.StartTransaction()
            If lineId.IsValid AndAlso Not lineId.IsErased Then
                pl = CType(ro.GetObject(lineId, OpenMode.ForRead), Polyline)
            End If
            ro.Commit()
        End Using
        Return pl
    End Function

End Class
