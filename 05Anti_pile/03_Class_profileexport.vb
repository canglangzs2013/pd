Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

Public Class Class_profileexport

    ''' <summary>
    ''' 命令：expyd  由剖面图导出桩纵断面数据
    ''' 分别选择地形线、设计顶纵线(yt)、设计嵌岩线(yb)；三条线各自的转折点分别存入
    ''' 三个 DataTable（ID/x/y），保存到同一个 xlsx 的三个工作表：地面线 / 设计纵顶线 / 设计嵌岩线。
    ''' </summary>
    <CommandMethod("expyd")>
    Public Sub ExportProfileData()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "导出桩纵断面数据 expyd")

        Try
            ' 1. 分别选择三条多段线
            Dim terrainId As ObjectId
            If Not SelectPolyline(ed, "请选择地形线（地面线）: ", terrainId) Then Return
            Dim topId As ObjectId
            If Not SelectPolyline(ed, "请选择设计顶纵线（桩顶高程 yt）: ", topId) Then Return
            Dim bottomId As ObjectId
            If Not SelectPolyline(ed, "请选择设计嵌岩线（嵌固高程 yb）: ", bottomId) Then Return

            Dim dtTerrain As System.Data.DataTable
            Dim dtTop As System.Data.DataTable
            Dim dtBed As System.Data.DataTable
            Using tr0 As Transaction = db.TransactionManager.StartTransaction()
                dtTerrain = BuildTable(tr0, terrainId)
                dtTop = BuildTable(tr0, topId)
                dtBed = BuildTable(tr0, bottomId)
                tr0.Commit()
            End Using

            If dtTop.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "设计顶纵线无顶点，命令退出。")
                Return
            End If

            ' 1.5 高程换算：选已知高程点，按绘图 Y 与实际高程求偏移量，统一换算各线 y
            Dim yOff As Decimal? = GetElevationOffset(ed)
            If yOff Is Nothing Then Return
            ApplyYOffset(dtTerrain, yOff.Value)
            ApplyYOffset(dtTop, yOff.Value)
            ApplyYOffset(dtBed, yOff.Value)

            ' 2. 装入 DataSet，三个工作表
            Dim ds As New System.Data.DataSet()
            Dim sheetNames As New ArrayList()
            ds.Tables.Add(dtTerrain) : sheetNames.Add("地面线")
            ds.Tables.Add(dtTop) : sheetNames.Add("设计纵顶线")
            ds.Tables.Add(dtBed) : sheetNames.Add("设计嵌岩线")

            ' 3. 选择保存路径，默认文件名“前缀_桩纵断面数据”
            Dim dwgDir As String = Path.GetDirectoryName(db.Filename)
            If String.IsNullOrEmpty(dwgDir) Then
                dwgDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            End If

            Dim sfd As New System.Windows.Forms.SaveFileDialog()
            sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            sfd.FileName = app_name_simple & "_桩纵断面数据"
            sfd.InitialDirectory = dwgDir
            If sfd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                ed.WriteMessage(vbLf & "已取消导出。")
                Return
            End If

            Dim filePath As String = sfd.FileName
            If Not filePath.ToLowerInvariant().EndsWith(".xlsx") Then filePath &= ".xlsx"

            If Export_dataset_to_excel(ds, filePath, sheetNames) Then
                ed.WriteMessage(vbLf & "导出完成：地面线 " & dtTerrain.Rows.Count & " 点，纵顶线 " &
                                dtTop.Rows.Count & " 点，嵌固线 " & dtBed.Rows.Count & " 点，文件：" & filePath)
            Else
                ed.WriteMessage(vbLf & "导出失败，文件可能被占用：" & filePath)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导出出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>单选一条多段线。</summary>
    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>读取多段线顶点，生成 ID/x/y 表并按 x 升序。</summary>
    Private Function BuildTable(tr As Transaction, id As ObjectId) As System.Data.DataTable
        Dim dt As New System.Data.DataTable()
        dt.Columns.Add("ID", GetType(String))
        dt.Columns.Add("x", GetType(Double))
        dt.Columns.Add("y", GetType(Double))

        Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForRead), Entity)
        Dim pl As Polyline = CType(ent, Polyline)
        For n As Integer = 0 To pl.NumberOfVertices - 1
            Dim p3 As Point3d = pl.GetPoint3dAt(n)
            Dim dr As DataRow = dt.NewRow()
            dr("ID") = n.ToString()
            dr("x") = Math.Round(p3.X, 4)
            dr("y") = Math.Round(p3.Y, 4)
            dt.Rows.Add(dr)
        Next

        dt.DefaultView.Sort = "x ASC"
        Return dt.DefaultView.ToTable()
    End Function

    ''' <summary>选一个已知高程点：取其绘图 Y(y1)，录入实际高程(y2)，返回偏移量 y2-y1；取消返回 Nothing。</summary>
    Private Shared Function GetElevationOffset(ed As Editor) As Decimal?
        Dim pOpt As New PromptPointOptions(vbLf & prefix_name & "请选择一个已知高程点: ")
        Dim pRes As PromptPointResult = ed.GetPoint(pOpt)
        If pRes.Status <> PromptStatus.OK Then Return Nothing
        Dim y1 As Decimal = CDec(pRes.Value.Y)

        Dim eOpt As New PromptDoubleOptions(vbLf & prefix_name & "请输入该点的实际高程值: ")
        eOpt.AllowNone = False
        Dim eRes As PromptDoubleResult = ed.GetDouble(eOpt)
        If eRes.Status = PromptStatus.Cancel Then Return Nothing
        Dim y2 As Decimal = CDec(If(eRes.Status = PromptStatus.OK, eRes.Value, 0.0))

        Return y2 - y1
    End Function

    ''' <summary>对表内所有 y 值叠加高程偏移量（保留 4 位小数）。</summary>
    Private Shared Sub ApplyYOffset(dt As System.Data.DataTable, offset As Decimal)
        If dt Is Nothing Then Return
        For Each r As DataRow In dt.Rows
            Dim v As Double
            If Double.TryParse(r("y").ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, v) Then
                r("y") = Math.Round(v + CDbl(offset), 4)
            End If
        Next
    End Sub

End Class
