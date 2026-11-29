Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime
Imports WinApp = System.Windows.Forms.Application

''' <summary>
''' 命令：tinbld  由当前图纸 GCD（高程点）、DGX（等高线）图层构建地形 TIN 数模并保存。
''' 数模文件默认与当前 CAD 图纸同名、同文件夹，扩展名 .tin。
''' </summary>
Public Class Command_TinBuild

    <CommandMethod("tinbld")>
    Public Sub BuildTerrainModel()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "构建地形数模 tinbld")

        Try
            ' 1. 提取 GCD / DGX 原始节点与等高线约束边
            Dim gcdCount As Integer = 0
            Dim dgxCount As Integer = 0
            Dim constraints As List(Of (Integer, Integer)) = Nothing
            Dim raw As List(Of TerrainPoint)
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                raw = TerrainExtractor.Extract(db, tr, gcdCount, dgxCount, constraints)
                tr.Commit()
            End Using

            If raw Is Nothing OrElse raw.Count < 3 Then
                ed.WriteMessage(vbLf & prefix_name & "GCD/DGX 提取到的节点不足 3 个，无法建模。")
                Return
            End If

            ' 2. 剖分与落盘在后台线程执行（纯内存几何 + 文件写盘，不触碰 CAD 数据库），主线程保活刷新
            Dim tinPath As String = DefaultTinPath(db.Filename)
            Dim model As TerrainModel = BuildInBackground(raw, constraints, tinPath, ed)
            If model Is Nothing OrElse model.TriangleCount = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "三角剖分失败，未生成有效三角形。" & TinBuilder.LastError)
                Return
            End If
            If Not String.IsNullOrEmpty(TinBuilder.LastError) Then
                ed.WriteMessage(vbLf & prefix_name & TinBuilder.LastError)
            End If

            ed.WriteMessage(vbLf & prefix_name & "数模建立完成：高程点实体 " & gcdCount &
                            " 个，等高线实体 " & dgxCount & " 条，节点 " & model.PointCount &
                            " 个，三角形 " & model.TriangleCount & " 个。")
            ed.WriteMessage(vbLf & prefix_name & "约束边：输入 " & TinBuilder.InputConstraints &
                            " 条，保留 " & TinBuilder.OutputSegments &
                            " 条，" & If(TinBuilder.UsedConstrained, "约束 Delaunay 构网", "已退回纯 Delaunay 构网。"))
            ed.WriteMessage(vbLf & prefix_name & "数模文件：" & tinPath)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "建模出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>后台线程执行三角剖分与落盘；主线程分段等待并刷新消息循环。输入点集/约束为纯内存数据，不触碰 CAD 数据库。</summary>
    Friend Shared Function BuildInBackground(raw As List(Of TerrainPoint),
                                       constraints As List(Of (Integer, Integer)),
                                       tinPath As String, ed As Editor) As TerrainModel
        ed.WriteMessage(vbLf & prefix_name & "正在三角剖分并写盘，请稍候...")
        Dim buildTask As Task(Of TerrainModel) = Task.Run(
            Function()
                Dim m As TerrainModel = TinBuilder.Build(raw, constraints)
                If m IsNot Nothing AndAlso m.TriangleCount > 0 Then m.SaveTin(tinPath)
                Return m
            End Function)
        Do
            If buildTask.Wait(200) Then Exit Do
            WinApp.DoEvents()
        Loop
        Return buildTask.Result
    End Function

    ''' <summary>按当前图纸路径推导默认 .tin 路径（同名同目录）；图纸未保存时回退我的文档。</summary>
    Friend Shared Function DefaultTinPath(dwgFilename As String) As String
        If String.IsNullOrWhiteSpace(dwgFilename) Then
            Return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                                app_name_simple & "_地形数模.tin")
        End If
        Dim dir As String = Path.GetDirectoryName(dwgFilename)
        Dim name As String = Path.GetFileNameWithoutExtension(dwgFilename)
        Return Path.Combine(dir, name & ".tin")
    End Function

End Class
