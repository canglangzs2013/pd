Imports System.IO
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime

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
            ' 1. 提取 GCD / DGX 原始节点
            Dim gcdCount As Integer = 0
            Dim dgxCount As Integer = 0
            Dim raw As List(Of TerrainPoint)
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                raw = TerrainExtractor.Extract(db, tr, gcdCount, dgxCount)
                tr.Commit()
            End Using

            If raw Is Nothing OrElse raw.Count < 3 Then
                ed.WriteMessage(vbLf & prefix_name & "GCD/DGX 提取到的节点不足 3 个，无法建模。")
                Return
            End If

            ' 2. Delaunay 三角剖分
            Dim model As TerrainModel = TinBuilder.Build(raw)
            If model Is Nothing OrElse model.TriangleCount = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "三角剖分失败，未生成有效三角形。")
                Return
            End If

            ' 3. 落盘：默认与图纸同名同目录
            Dim tinPath As String = DefaultTinPath(db.Filename)
            model.SaveTin(tinPath)

            ed.WriteMessage(vbLf & prefix_name & "数模建立完成：高程点实体 " & gcdCount &
                            " 个，等高线实体 " & dgxCount & " 条，节点 " & model.PointCount &
                            " 个，三角形 " & model.TriangleCount & " 个。")
            ed.WriteMessage(vbLf & prefix_name & "数模文件：" & tinPath)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & prefix_name & "建模出错：" & ex.Message)
        End Try
    End Sub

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
