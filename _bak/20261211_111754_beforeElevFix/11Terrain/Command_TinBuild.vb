Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime
Imports WinApp = System.Windows.Forms.Application

''' <summary>
''' 命令：tinbld  构建地形 TIN 数模并保存。
''' 启动后先选择构网方式：
'''  方式1：高程点 + 等高线，约束 Delaunay 构网；
'''  方式2：等高线按步长离散加密后与高程点一起，纯 Delaunay 构网；
''' 两种方式均输出图纸同名 .tin，落盘前做一道网格清洗（剔除零高飞点、共线退化面与狭长飞边）。
''' </summary>
Public Class Command_TinBuild

    Private Const DEFAULT_STEP As Double = 5.0

    <CommandMethod("tinbld")>
    Public Sub BuildTerrainModel()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "构建地形数模 tinbld")

        Try
            ' 1. 选择构网方式
            Dim modeIdx As Integer = PromptHelper.GetNumberChoice(
                ed, "选择数模构网方式",
                New String() {"高程点和等高线构网", "等高线离散化后和高程点一起构网"}, 0)
            If modeIdx < 0 Then Return
            Dim byPoints As Boolean = (modeIdx = 1)

            Dim stepVal As Double = DEFAULT_STEP
            If byPoints Then
                stepVal = PromptHelper.GetDouble(ed, "等高线离散步长(米)", DEFAULT_STEP)
                If Double.IsNaN(stepVal) Then Return
                If stepVal <= 1.0E-9 Then stepVal = DEFAULT_STEP
            End If

            ' 2. 提取 GCD 高程点 / DGX 等高线
            Dim gcdCount As Integer = 0
            Dim dgxCount As Integer = 0
            Dim constraints As List(Of (Integer, Integer)) = Nothing
            Dim raw As List(Of TerrainPoint)
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                raw = TerrainExtractor.Extract(db, tr, gcdCount, dgxCount, constraints,
                                               If(byPoints, stepVal, 0.0), Not byPoints)
                tr.Commit()
            End Using

            If raw Is Nothing OrElse raw.Count < 3 Then
                ed.WriteMessage(vbLf & prefix_name & "提取到的节点不足 3 个，无法建模。")
                Return
            End If

            ' 3. 确定输出文件：两种构网方式均写图纸同名 .tin，不按方式区分文件名
            Dim tinPath As String = DefaultTinPath(db.Filename)

            ' 4. 后台剖分、清洗并写盘
            Dim model As TerrainModel = BuildInBackground(raw, constraints, tinPath, ed)
            If model Is Nothing OrElse model.TriangleCount = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "三角剖分失败，未生成有效三角形。" & TinBuilder.LastError)
                Return
            End If
            If Not String.IsNullOrEmpty(TinBuilder.LastError) Then
                ed.WriteMessage(vbLf & prefix_name & TinBuilder.LastError)
            End If

            Dim modeName As String = If(byPoints, "离散散点方式（纯 Delaunay）", "等高线约束方式（约束 Delaunay）")
            ed.WriteMessage(vbLf & prefix_name & "数模建立完成：" & modeName & "，高程点实体 " & gcdCount &
                            " 个，等高线实体 " & dgxCount & " 条，节点 " & model.PointCount &
                            " 个，三角形 " & model.TriangleCount & " 个。")
            If TinBuilder.CleanupDroppedTriangles > 0 OrElse TinBuilder.CleanupDroppedPoints > 0 Then
                ed.WriteMessage(vbLf & prefix_name & "网格清洗：剔除退化/狭长三角形 " &
                                TinBuilder.CleanupDroppedTriangles & " 个，孤立/零高节点 " &
                                TinBuilder.CleanupDroppedPoints & " 个。")
            End If
            ed.WriteMessage(vbLf & prefix_name & "数模文件：" & tinPath)
            ' 新数模已落盘，清掉内存旧实例，强制下次用到时重新选择/加载
            TinModelManager.Invalidate()
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "建模出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>后台线程执行三角剖分、清洗与写盘；主线程分段等待并刷新消息循环。输入点集/约束为纯内存数据。</summary>
    Friend Shared Function BuildInBackground(raw As List(Of TerrainPoint),
                                       constraints As List(Of (Integer, Integer)),
                                       tinPath As String, ed As Editor) As TerrainModel
        ed.WriteMessage(vbLf & prefix_name & "正在三角剖分并写盘，请稍候...")
        Dim buildTask As Task(Of TerrainModel) = Task.Run(
            Function()
                Dim m As TerrainModel = TinBuilder.Build(raw, constraints)
                If m IsNot Nothing AndAlso m.TriangleCount > 0 Then
                    Dim stats As TerrainModel.CleanupStats = m.Cleanup()
                    TinBuilder.CleanupDroppedTriangles = stats.DroppedTriangles
                    TinBuilder.CleanupDroppedPoints = stats.DroppedPoints
                    m.SaveTin(tinPath)
                End If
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
