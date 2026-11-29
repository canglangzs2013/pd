Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinpts  散点方式（飞时达方式）建立地形数模。
''' GCD 高程点直接入点集；DGX 等高线按指定步长离散加密成散点，不设约束边，纯 Delaunay 构网并保存 .tin。
''' 与 tinbld（约束 Delaunay）互不影响；输出文件名为同名 _pts.tin。
''' </summary>
Public Class Command_TinBuildPoints

    Private Const DEFAULT_STEP As Double = 5.0

    <CommandMethod("tinpts")>
    Public Sub BuildByPoints()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "散点方式构建地形数模 tinpts（等高线按步长离散 + 高程点，纯 Delaunay）")

        Try
            Dim stepVal As Double = PromptHelper.GetDouble(ed, "等高线离散步长(米)", DEFAULT_STEP)
            If Double.IsNaN(stepVal) Then Return
            If stepVal <= 1.0E-9 Then stepVal = DEFAULT_STEP

            Dim gcdCount As Integer = 0
            Dim dgxCount As Integer = 0
            Dim constraints As List(Of (Integer, Integer)) = Nothing
            Dim raw As List(Of TerrainPoint)
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                raw = TerrainExtractor.Extract(db, tr, gcdCount, dgxCount, constraints, stepVal, False)
                tr.Commit()
            End Using

            If raw Is Nothing OrElse raw.Count < 3 Then
                ed.WriteMessage(vbLf & prefix_name & "提取到的节点不足 3 个，无法建模。")
                Return
            End If

            Dim basePath As String = Command_TinBuild.DefaultTinPath(db.Filename)
            Dim dir As String = Path.GetDirectoryName(basePath)
            Dim stem As String = Path.GetFileNameWithoutExtension(basePath)
            Dim tinPath As String = Path.Combine(dir, stem & "_pts.tin")

            Dim model As TerrainModel = Command_TinBuild.BuildInBackground(raw, Nothing, tinPath, ed)
            If model Is Nothing OrElse model.TriangleCount = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "三角剖分失败，未生成有效三角形。" & TinBuilder.LastError)
                Return
            End If
            If Not String.IsNullOrEmpty(TinBuilder.LastError) Then
                ed.WriteMessage(vbLf & prefix_name & TinBuilder.LastError)
            End If

            ed.WriteMessage(vbLf & prefix_name & "散点数模建立完成：高程点实体 " & gcdCount &
                            " 个，等高线实体 " & dgxCount & " 条，离散步长 " &
                            stepVal.ToString("0.###", Globalization.CultureInfo.InvariantCulture) &
                            " 米，节点 " & model.PointCount & " 个，三角形 " & model.TriangleCount & " 个。")
            ed.WriteMessage(vbLf & prefix_name & "数模文件：" & tinPath)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "建模出错：" & ex.Message)
        End Try
    End Sub

End Class
