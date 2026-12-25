Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 锚杆挡墙命令1：mgexp  导出立面数据到数据文件
''' 分别选择锚杆挡墙顶部纵设计线、底部纵地形线存入 dt_sqx_yt / dt_sqx_yb（ID、x、y）；支持轻量多段线和二维多段线；
''' 高程口径与挡墙 RWEXP 一致：带本程序剖面 XData 的纵线直接取 XData 节点高程，不带的按已知高程点差值平移（最多提示一次）；
''' 点选起讫位置并校验 X 落在两条纵线范围内；dt_x_start_end 记录 x_start、x_end（一行）；
''' 导出为 xlsx（工作表：顶纵线 / 底纵线 / 起讫位置）。
''' </summary>
Public Class Class_wallexport

    <CommandMethod("AWEXP")>
    Public Sub ExportWallProfile()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ' 统一提示：横纵向比例须均为 1:1000（图形 1 单位 = 1 m），否则高程计算会出错
        ed.WriteMessage(vbLf & prefix_name & "提示：锚杆挡墙纵断面所用剖面图的横向、竖向比例必须均为 1:1000（图形 1 单位 = 1 m），否则高程计算会出错。")

        Try
            ' 1. 分别选择锚杆挡墙顶部纵设计线、底部纵地形线
            Dim topId As ObjectId
            If Not SelectPolyline(ed, "第1步:请选择锚杆挡墙顶部纵设计线: ", topId) Then Return
            Dim bottomId As ObjectId
            If Not SelectPolyline(ed, "第2步:请选择锚杆挡墙底部纵地形线: ", bottomId) Then Return

            Dim dtYt As System.Data.DataTable
            Dim dtYb As System.Data.DataTable
            Using tr0 As Transaction = db.TransactionManager.StartTransaction()
                dtYt = BuildProfile(tr0, topId)
                dtYb = BuildProfile(tr0, bottomId)
                tr0.Commit()
            End Using

            If dtYt.Rows.Count = 0 OrElse dtYb.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "纵线无顶点，命令退出。")
                Return
            End If

            ' 高程基准：带本程序剖面 XData 的纵线直接取 XData 节点高程；不带的需点选已知高程点并输入真实高程（最多一次）
            Dim topHasElev As Boolean = HasProfileXData(dtYt)
            Dim botHasElev As Boolean = HasProfileXData(dtYb)
            If topHasElev Then ed.WriteMessage(vbLf & prefix_name & "顶部纵设计线带剖面高程扩展数据，直接采用其高程。")
            If botHasElev Then ed.WriteMessage(vbLf & prefix_name & "底部纵地形线带剖面高程扩展数据，直接采用其高程。")
            Dim dy As Double = 0.0
            If Not (topHasElev AndAlso botHasElev) Then
                Dim knownPt As Point3d
                If Not PromptHelper.GetPointRequired(ed, "请点选已知高程点: ", knownPt) Then Return
                Dim knownElev As Double? = PromptHelper.GetDoubleRequired(ed, "请输入该点真实高程(m)")
                If Not knownElev.HasValue Then Return
                dy = knownElev.Value - knownPt.Y
                ed.WriteMessage(vbLf & prefix_name & "已知高程换算差值：" & dy.ToString("0.000") & " m（仅作用于无剖面高程扩展数据的纵线）。")
            End If
            ApplyProfileElev(dtYt, dy)
            ApplyProfileElev(dtYb, dy)

            ' 2. 点选起始位置，校验 X ≥ 两条纵线起始 X
            Dim pStart As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择锚杆挡墙起始位置: ")
            If pStart.Status <> PromptStatus.OK Then Return
            Dim xStart As Double = pStart.Value.X
            If xStart < MinX(dtYt) - 0.000001 OrElse xStart < MinX(dtYb) - 0.000001 Then
                ed.WriteMessage(vbLf & "起始位置 X 小于纵线起始 X，命令退出。")
                Return
            End If

            ' 3. 点选终止位置，校验 X ≤ 两条纵线终止 X
            Dim pEnd As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择锚杆挡墙终止位置: ")
            If pEnd.Status <> PromptStatus.OK Then Return
            Dim xEnd As Double = pEnd.Value.X
            If xEnd > MaxX(dtYt) + 0.000001 OrElse xEnd > MaxX(dtYb) + 0.000001 Then
                ed.WriteMessage(vbLf & "终止位置 X 大于纵线终止 X，命令退出。")
                Return
            End If
            If xEnd <= xStart + 0.000001 Then
                ed.WriteMessage(vbLf & "终止位置必须大于起始位置，命令退出。")
                Return
            End If

            ' 4. 起讫位置表（一行，x_start / x_end，Decimal）
            Dim dtSE As New System.Data.DataTable("起讫位置")
            dtSE.Columns.Add("x_start", GetType(Decimal))
            dtSE.Columns.Add("x_end", GetType(Decimal))
            Dim rowSE As System.Data.DataRow = dtSE.NewRow()
            rowSE("x_start") = Math.Round(CDec(xStart), 4)
            rowSE("x_end") = Math.Round(CDec(xEnd), 4)
            dtSE.Rows.Add(rowSE)

            ' 5. 装入 DataSet 并导出
            dtYt.TableName = "顶纵线"
            dtYb.TableName = "底纵线"

            Dim ds As New System.Data.DataSet()
            Dim sheetNames As New ArrayList()
            ds.Tables.Add(dtYt) : sheetNames.Add("顶纵线")
            ds.Tables.Add(dtYb) : sheetNames.Add("底纵线")
            ds.Tables.Add(dtSE) : sheetNames.Add("起讫位置")

            Dim dwgDir As String = Path.GetDirectoryName(db.Filename)
            If String.IsNullOrEmpty(dwgDir) Then
                dwgDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            End If

            Dim sfd As New System.Windows.Forms.SaveFileDialog()
            sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            sfd.FileName = app_name_simple & "_锚杆挡墙立面数据"
            sfd.InitialDirectory = dwgDir
            sfd.Title = prefix_name & "选择锚杆挡墙数据保存位置"
            If sfd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then
                ed.WriteMessage(vbLf & "已取消导出。")
                Return
            End If

            Dim filePath As String = sfd.FileName
            If Not filePath.ToLowerInvariant().EndsWith(".xlsx") Then filePath &= ".xlsx"

            ' 保存前：文件被占用则尽早退出
            If Not IsFileWritable(filePath) Then
                ed.WriteMessage(vbLf & "文件被占用，请先关闭后重试：" & filePath)
                Return
            End If

            If Export_dataset_to_excel(ds, filePath, sheetNames) = False Then
                ed.WriteMessage(vbLf & prefix_name & "文件被占用或无法写入，未保存，程序退出：" & filePath & Environment.NewLine)
                Return
            End If
            ed.WriteMessage(prefix_name & "###锚杆挡墙地形线数据导出完毕！### 起讫 X=[" &
                            rowSE("x_start").ToString() & ", " & rowSE("x_end").ToString() & "]" & Environment.NewLine)
            ed.WriteMessage(prefix_name & "文件保存位置：" & filePath & Environment.NewLine)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "导出出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>单选一条多段线（兼容轻量多段线和二维多段线）。</summary>
    Private Function SelectPolyline(ed As Editor, prompt As String, ByRef id As ObjectId) As Boolean
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & prompt)
        opt.SetRejectMessage(vbLf & prefix_name & "无效对象，请选择多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        opt.AddAllowedClass(GetType(Polyline2d), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return False
        id = res.ObjectId
        Return True
    End Function

    ''' <summary>读取纵线顶点生成 ID/x/y/elev_xdata 表并按 x 升序；elev_xdata 为剖面 XData 节点高程（无则 DBNull）。</summary>
    Private Function BuildProfile(tr As Transaction, id As ObjectId) As System.Data.DataTable
        Dim pts As New Point3dCollection()
        Dim elevs As List(Of Double) = Nothing
        Dim ent As Entity = CType(tr.GetObject(id, OpenMode.ForRead), Entity)
        If TypeOf ent Is Polyline Then
            Dim pl As Polyline = CType(ent, Polyline)
            For n As Integer = 0 To pl.NumberOfVertices - 1
                pts.Add(pl.GetPoint3dAt(n))
            Next
        Else
            ent.GetStretchPoints(pts)   ' 二维多段线取顶点
        End If
        elevs = ReadSectionElevs(ent, pts.Count)

        Dim dt As New System.Data.DataTable()
        dt.Columns.Add("ID", GetType(String))
        dt.Columns.Add("x", GetType(Double))
        dt.Columns.Add("y", GetType(Double))
        dt.Columns.Add("elev_xdata", GetType(Double))
        For n As Integer = 0 To pts.Count - 1
            Dim dr As System.Data.DataRow = dt.NewRow()
            dr("ID") = n
            dr("x") = pts(n).X
            dr("y") = pts(n).Y
            If elevs IsNot Nothing AndAlso n < elevs.Count Then
                dr("elev_xdata") = elevs(n)
            Else
                dr("elev_xdata") = System.DBNull.Value
            End If
            dt.Rows.Add(dr)
        Next

        dt.DefaultView.Sort = "x ASC"
        Return dt.DefaultView.ToTable()
    End Function

    ''' <summary>纵线表是否带有效的本程序剖面高程扩展数据（按 TNELE 同一口径读取）。</summary>
    Private Shared Function HasProfileXData(dt As System.Data.DataTable) As Boolean
        If dt Is Nothing OrElse dt.Rows.Count = 0 OrElse Not dt.Columns.Contains("elev_xdata") Then Return False
        For Each r As System.Data.DataRow In dt.Rows
            If r.IsNull("elev_xdata") Then Return False
        Next
        Return True
    End Function

    ''' <summary>确定纵线 y 列的真实高程：带剖面 XData 的行直接取 XData 高程，其余行按已知高程差值 dy 平移；随后移除临时高程列。</summary>
    Private Shared Sub ApplyProfileElev(dt As System.Data.DataTable, dy As Double)
        For Each r As System.Data.DataRow In dt.Rows
            If Not r.IsNull("elev_xdata") Then
                r("y") = CDbl(r("elev_xdata"))
            Else
                r("y") = CDbl(r("y")) + dy
            End If
        Next
        dt.Columns.Remove("elev_xdata")
    End Sub

    ''' <summary>严格按「标注剖面高程」口径读剖面线 XData 节点高程：程序名 CUT_XDATA_APP，首字段对象类型须为剖面地形线/剖面设计纵线，
    ''' 其余字段全为实数且个数与节点数一致（至少 2 个）；不符合返回 Nothing。</summary>
    Private Shared Function ReadSectionElevs(ent As Entity, vertexCount As Integer) As List(Of Double)
        Dim vals As List(Of TypedValue) = XDataHelper.Values(ent, Command_SweepSlope.CUT_XDATA_APP)
        If vals Is Nothing OrElse vals.Count = 0 Then Return Nothing
        If vals(0).TypeCode <> DxfCode.ExtendedDataAsciiString Then Return Nothing
        Dim name As String = CStr(vals(0).Value)
        If name <> SectionPlotter.SectionGroundKind AndAlso name <> SectionPlotter.SectionDesignKind Then Return Nothing
        Dim elevs As New List(Of Double)()
        For i As Integer = 1 To vals.Count - 1
            If vals(i).TypeCode <> DxfCode.ExtendedDataReal Then Return Nothing
            elevs.Add(CDbl(vals(i).Value))
        Next
        If elevs.Count < 2 OrElse elevs.Count <> vertexCount Then Return Nothing
        Return elevs
    End Function

    ''' <summary>取 x 列最小值。</summary>
    Private Shared Function MinX(dt As System.Data.DataTable) As Double
        Dim v As Double? = Nothing
        For Each r As System.Data.DataRow In dt.Rows
            Dim x As Double = CDbl(r("x"))
            If Not v.HasValue OrElse x < v.Value Then v = x
        Next
        Return If(v.HasValue, v.Value, 0.0)
    End Function

    ''' <summary>取 x 列最大值。</summary>
    Private Shared Function MaxX(dt As System.Data.DataTable) As Double
        Dim v As Double? = Nothing
        For Each r As System.Data.DataRow In dt.Rows
            Dim x As Double = CDbl(r("x"))
            If Not v.HasValue OrElse x > v.Value Then v = x
        Next
        Return If(v.HasValue, v.Value, 0.0)
    End Function

End Class