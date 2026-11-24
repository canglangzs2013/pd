Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 锚杆挡墙命令：mgjs  纵断面设计计算（对应抗滑桩 expjs）
''' 读取 mgexp 导出的 xlsx（设计顶纵线 / 设计底纵线 / 起讫位置），录入肋柱宽度 PW、
''' 肋柱间距 PD、冠梁高度 GH、锚杆间距 MD、顶/底锚杆净距 T_min_dis / B_min_dis；
''' 按间距布肋柱并插值计算顶/底高程与锚杆数量、间距串，覆盖保存肋柱数据。
''' 除 top_anchor_y 为首锚标高（Decimal，已向下 0.5m 取整）外，各 DataTable 列类型均为 Decimal。
''' </summary>
Public Class Class_walldesign

    Private Const ANCHOR_LEN As Decimal = 0.5D   ' 肋柱锚固段长度 Lb（统一 0.5m）
    Private Const Eps As Double = 0.00000001

    <CommandMethod("mgjs")>
    Public Sub DesignWall()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "锚杆挡墙纵断面设计计算 mgjs")

        Try
            ' 1. 选择立面数据文件
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = "选择锚杆挡墙立面数据文件（命令1导出）"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim filePath As String = ofd.FileName

            Dim ds As System.Data.DataSet = Read_Xlsx_To_DataSet(filePath)
            Dim dtYt As System.Data.DataTable = GetSheet(ds, "设计顶纵线")
            Dim dtYb As System.Data.DataTable = GetSheet(ds, "设计底纵线")
            Dim dtSE As System.Data.DataTable = GetSheet(ds, "起讫位置")

            If dtYt Is Nothing OrElse dtYb Is Nothing OrElse dtSE Is Nothing Then
                ed.WriteMessage(vbLf & "数据文件缺少 设计顶纵线 / 设计底纵线 / 起讫位置 工作表，命令退出。")
                Return
            End If

            Dim xStart As Decimal? = ToDec(Cell(dtSE.Rows(0), "x_start"))
            Dim xEnd As Decimal? = ToDec(Cell(dtSE.Rows(0), "x_end"))
            If Not xStart.HasValue OrElse Not xEnd.HasValue OrElse xEnd.Value <= xStart.Value Then
                ed.WriteMessage(vbLf & "起讫位置数据无效，命令退出。")
                Return
            End If

            ' 2. 录入肋柱宽度、间距、冠梁高度、锚杆间距、顶/底净距
            Dim pw As Double = GetDouble(ed, "肋柱宽度 PW", 0.4)
            If Double.IsNaN(pw) Then Return
            Dim pd As Double = GetDouble(ed, "肋柱间距 PD", 2.5)
            If Double.IsNaN(pd) OrElse pd <= Eps Then
                ed.WriteMessage(vbLf & "肋柱间距必须大于 0，命令退出。") : Return
            End If
            Dim gh As Double = GetDouble(ed, "冠梁高度 GH", 0.3)
            If Double.IsNaN(gh) Then Return
            Dim md As Double = GetDouble(ed, "锚杆间距 MD", 2.5)
            If Double.IsNaN(md) Then Return
            Dim tMin As Double = GetDouble(ed, "最上方锚杆距肋柱顶最小距离 T_min_dis", 0.5)
            If Double.IsNaN(tMin) Then Return
            Dim bMin As Double = GetDouble(ed, "最下方锚杆距地面最小距离 B_min_dis", 0.5)
            If Double.IsNaN(bMin) Then Return

            Dim dPW As Decimal = CDec(pw)
            Dim dPD As Decimal = CDec(pd)
            Dim dGH As Decimal = CDec(gh)
            Dim dMD As Decimal = CDec(md)
            Dim dTMin As Decimal = CDec(tMin)
            Dim dBMin As Decimal = CDec(bMin)

            ' 3. 初始化肋柱数据表（PW/PD/GH/MD/T/B 与锚杆结果随每行保存）
            Dim dtMgdq As New System.Data.DataTable("肋柱数据")
            dtMgdq.Columns.Add("x", GetType(Decimal))
            dtMgdq.Columns.Add("PW", GetType(Decimal))
            dtMgdq.Columns.Add("PD", GetType(Decimal))
            dtMgdq.Columns.Add("GH", GetType(Decimal))
            dtMgdq.Columns.Add("MD", GetType(Decimal))
            dtMgdq.Columns.Add("yt_sqx", GetType(Decimal))
            dtMgdq.Columns.Add("y_pile_top", GetType(Decimal))
            dtMgdq.Columns.Add("yb_sqx", GetType(Decimal))
            dtMgdq.Columns.Add("La", GetType(Decimal))
            dtMgdq.Columns.Add("Lb", GetType(Decimal))
            dtMgdq.Columns.Add("L", GetType(Decimal))
            dtMgdq.Columns.Add("y_pile_bot", GetType(Decimal))
            dtMgdq.Columns.Add("T_min_dis", GetType(Decimal))
            dtMgdq.Columns.Add("B_min_dis", GetType(Decimal))
            dtMgdq.Columns.Add("anchor_num", GetType(Decimal))
            dtMgdq.Columns.Add("top_anchor_y", GetType(Decimal))

            ' 4. 按间距布肋柱并插值计算、布置锚杆
            Dim ribCount As Integer = 0
            Dim lastX As Decimal = xStart.Value
            Dim x As Decimal = xStart.Value
            While x <= xEnd.Value + CDec(Eps)
                ribCount += AddRib(dtYt, dtYb, dtMgdq, x, dPW, dPD, dGH, dMD, dTMin, dBMin)
                lastX = x
                x += dPD
            End While
            ' 末端不足一个间距时，补最后一根到终止位置
            If ribCount > 0 AndAlso xEnd.Value - lastX > CDec(Eps) Then
                ribCount += AddRib(dtYt, dtYb, dtMgdq, xEnd.Value, dPW, dPD, dGH, dMD, dTMin, dBMin)
            End If

            If ribCount = 0 Then
                ed.WriteMessage(vbLf & "没有可计算的肋柱，命令退出。")
                Return
            End If

            ' 5. 覆盖保存：肋柱数据 + 顶/底纵线 + 起讫位置
            ds.Tables.Remove(dtYt)
            ds.Tables.Remove(dtYb)
            ds.Tables.Remove(dtSE)

            Dim dsOut As New System.Data.DataSet()
            Dim names As New ArrayList()
            dsOut.Tables.Add(dtMgdq) : names.Add("肋柱数据")
            dsOut.Tables.Add(dtYt) : names.Add("设计顶纵线")
            dsOut.Tables.Add(dtYb) : names.Add("设计底纵线")
            dsOut.Tables.Add(dtSE) : names.Add("起讫位置")

            If Export_dataset_to_excel(dsOut, filePath, names) Then
                ed.WriteMessage(vbLf & "计算完成，共 " & ribCount & " 根肋柱，已覆盖保存：" & filePath)
            Else
                ed.WriteMessage(vbLf & "保存失败，文件可能被占用：" & filePath)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "计算出错：" & ex.Message)
        End Try
    End Sub

    ''' <summary>插值计算一根肋柱的高程、长度与锚杆布置，写入肋柱数据表；成功返回 1。</summary>
    Private Function AddRib(dtYt As System.Data.DataTable, dtYb As System.Data.DataTable,
                             dtMgdq As System.Data.DataTable,
                             x As Decimal, PW As Decimal, PD As Decimal, GH As Decimal,
                             MD As Decimal, TMin As Decimal, BMin As Decimal) As Integer
        Dim yt As Decimal? = InterpZd(dtYt, x)
        Dim yb As Decimal? = InterpZd(dtYb, x)
        If Not yt.HasValue OrElse Not yb.HasValue Then Return 0

        Dim yTop As Decimal = Math.Round(yt.Value - GH, 4)   ' 肋柱顶高程（与写表一致）
        Dim ybGround As Decimal = Math.Round(yb.Value, 4)    ' 嵌固/地面高程（与写表一致）
        Dim La As Decimal = yTop - ybGround                  ' 自由段长度
        Dim Lb As Decimal = ANCHOR_LEN                       ' 锚固段长度（统一 0.5m）
        Dim L As Decimal = La + Lb                            ' 肋柱长度
        Dim yBot As Decimal = Math.Round(yTop - L, 4)       ' 肋柱底高程

        ' 锚杆布置：顶/底净距校验，得数量与首锚标高（向下 0.5m 取整）
        Dim anchor As AnchorResult = AnchorHelper.CalcAnchors(yTop, ybGround, MD, TMin, BMin)

        Dim dr As System.Data.DataRow = dtMgdq.NewRow()
        dr("x") = Math.Round(x, 4)
        dr("PW") = Math.Round(PW, 4)
        dr("PD") = Math.Round(PD, 4)
        dr("GH") = Math.Round(GH, 4)
        dr("MD") = Math.Round(MD, 4)
        dr("yt_sqx") = Math.Round(yt.Value, 4)
        dr("y_pile_top") = yTop
        dr("yb_sqx") = ybGround
        dr("La") = Math.Round(La, 4)
        dr("Lb") = Math.Round(Lb, 4)
        dr("L") = Math.Round(L, 4)
        dr("y_pile_bot") = yBot
        dr("T_min_dis") = Math.Round(TMin, 4)
        dr("B_min_dis") = Math.Round(BMin, 4)
        dr("anchor_num") = anchor.Count
        dr("top_anchor_y") = If(anchor.Count > 0, Math.Round(anchor.Elevations(0), 4), 0D)
        dtMgdq.Rows.Add(dr)
        Return 1
    End Function

    ' ====================== 数据辅助 ======================

    Private Shared Function GetSheet(ds As System.Data.DataSet, name As String) As System.Data.DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As System.Data.DataTable In ds.Tables
            If String.Equals(t.TableName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    Private Shared Function Cell(r As System.Data.DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As System.Data.DataColumn In r.Table.Columns
                If c.ColumnName.EndsWith(col, StringComparison.OrdinalIgnoreCase) Then
                    idx = c.Ordinal
                    Exit For
                End If
            Next
        End If
        If idx < 0 Then Return ""
        Dim v As Object = r(idx)
        If v Is Nothing OrElse v Is System.DBNull.Value Then Return ""
        Return v.ToString()
    End Function

    Private Shared Function ToDec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

    ''' <summary>按桩号在纵线表(x/y)线性插值；越界取端点，无数据返回 Nothing。</summary>
    Private Shared Function InterpZd(dt As System.Data.DataTable, chain As Decimal?) As Decimal?
        If chain Is Nothing OrElse dt Is Nothing Then Return Nothing

        Dim pts As New List(Of PointD)()
        For Each r As System.Data.DataRow In dt.Rows
            Dim s As Decimal? = ToDec(Cell(r, "x"))
            Dim v As Decimal? = ToDec(Cell(r, "y"))
            If s.HasValue AndAlso v.HasValue Then pts.Add(New PointD(s.Value, v.Value))
        Next
        If pts.Count = 0 Then Return Nothing

        pts.Sort(Function(a, b) a.S.CompareTo(b.S))
        Dim c As Decimal = chain.Value

        If c <= pts(0).S Then Return pts(0).V
        If c >= pts(pts.Count - 1).S Then Return pts(pts.Count - 1).V

        For i As Integer = 0 To pts.Count - 2
            If c >= pts(i).S AndAlso c <= pts(i + 1).S Then
                If Math.Abs(pts(i + 1).S - pts(i).S) < 1E-9D Then Return pts(i).V
                Dim t As Decimal = (c - pts(i).S) / (pts(i + 1).S - pts(i).S)
                Return pts(i).V + t * (pts(i + 1).V - pts(i).V)
            End If
        Next
        Return Nothing
    End Function

    Private Function GetDouble(ed As Editor, prompt As String, defVal As Double) As Double
        Dim opt As New PromptDoubleOptions(vbLf & prompt & " <" & Fmt(defVal) & ">: ")
        opt.AllowNone = True
        opt.DefaultValue = defVal
        Dim res As PromptDoubleResult = ed.GetDouble(opt)
        If res.Status = PromptStatus.Cancel Then Return Double.NaN
        If res.Status = PromptStatus.OK Then Return res.Value
        Return defVal
    End Function

    Private Shared Function Fmt(v As Double) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

    Private Structure PointD
        Public S As Decimal
        Public V As Decimal
        Public Sub New(s As Decimal, v As Decimal)
            Me.S = s
            Me.V = v
        End Sub
    End Structure

End Class
