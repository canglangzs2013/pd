Imports System.Collections.Generic
Imports System.Globalization
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 设计纵线属性窗口：只放名称与各节点设计高程 Z（其余放坡参数不在此窗口编辑）。
''' 确定时写回名称与节点高程；原纵线已有的放坡参数段保持不变，三维多段线同步节点 Z。
''' 布局在 Form_DesignLineProps.Designer.vb（可用 VS 窗体设计器拖拽调整），本文件只放初始化、表格读写与写回逻辑。
''' </summary>
Partial Public Class Form_DesignLineProps
    Inherits Form

    Private ReadOnly _db As Database
    Private ReadOnly _lineId As ObjectId
    ''' <summary>原纵线已有的放坡参数（只用于写回名称/高程后原样保留；未绑定时为 Nothing）。</summary>
    Private ReadOnly _keepParams As SlopeParams

    ''' <summary>点「确定」并写回成功后的设计纵线名称（供命令行回显）。</summary>
    Public Property SavedName As String

    ''' <summary>窗体设计器专用无参构造函数（运行时不调用），供 VS 设计器实例化预览。</summary>
    Public Sub New()
        InitializeComponent()
        ApplyWindowIcon(Me)
    End Sub

    Public Sub New(db As Database, lineId As ObjectId, verts As List(Of Point3d), axisName As String,
                   nodeZ As Double(), keepParams As SlopeParams)
        _db = db
        _lineId = lineId
        _keepParams = keepParams
        InitializeComponent()
        ApplyWindowIcon(Me)
        GridStyleHelper.SetReadOnlyColumn(colNodeNo)
        GridStyleHelper.SetReadOnlyColumn(colNodeX)
        GridStyleHelper.SetReadOnlyColumn(colNodeY)
        colNodeX.DefaultCellStyle.Format = "0.######"
        colNodeY.DefaultCellStyle.Format = "0.######"
        colNodeZ.DefaultCellStyle.Format = "0.###"
        _txtName.Text = axisName
        _gridNodes.Rows.Clear()
        Dim len2d As Double = 0.0, len3d As Double = 0.0
        For i As Integer = 0 To verts.Count - 1
            Dim z As Double = If(nodeZ IsNot Nothing AndAlso i < nodeZ.Length, nodeZ(i), verts(i).Z)
            _gridNodes.Rows.Add((i + 1).ToString(CultureInfo.InvariantCulture), verts(i).X, verts(i).Y, z)
            If i > 0 Then
                Dim dx As Double = verts(i).X - verts(i - 1).X
                Dim dy As Double = verts(i).Y - verts(i - 1).Y
                Dim dz As Double = z - If(nodeZ IsNot Nothing AndAlso i - 1 < nodeZ.Length, nodeZ(i - 1), verts(i - 1).Z)
                Dim d2 As Double = dx * dx + dy * dy
                len2d += Math.Sqrt(d2)
                len3d += Math.Sqrt(d2 + dz * dz)
            End If
        Next
        lblInfo.Text = "对象类型：设计纵线    节点数：" & verts.Count &
                       "    二维长度：" & len2d.ToString("0.00", CultureInfo.InvariantCulture) & " m" &
                       "    三维长度：" & len3d.ToString("0.00", CultureInfo.InvariantCulture) & " m"
    End Sub

    Private Shared Function TryCellDouble(v As Object, ByRef d As Double) As Boolean
        d = 0.0
        If v Is Nothing OrElse v Is DBNull.Value Then Return False
        If TypeOf v Is Double Then d = CDbl(v) : Return True
        If TypeOf v Is Single OrElse TypeOf v Is Decimal OrElse TypeOf v Is Integer OrElse TypeOf v Is Long Then
            d = Convert.ToDouble(v) : Return True
        End If
        Dim s As String = Convert.ToString(v).Trim()
        If s = "" Then Return False
        Return Double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, d) OrElse
               Double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, d)
    End Function

    Private Function ReadNodeZ(ByRef z() As Double, ByRef err As String) As Boolean
        z = Nothing : err = ""
        _gridNodes.EndEdit()
        Dim n As Integer = _gridNodes.Rows.Count
        If n = 0 Then
            err = "设计纵线没有节点。"
            Return False
        End If
        Dim arr(n - 1) As Double
        For i As Integer = 0 To n - 1
            Dim v As Double
            If Not TryCellDouble(_gridNodes.Rows(i).Cells(colNodeZ.Index).Value, v) OrElse Double.IsNaN(v) OrElse Double.IsInfinity(v) Then
                err = "第 " & (i + 1) & " 个节点的设计高程不是有效数字。"
                Return False
            End If
            arr(i) = v
        Next
        z = arr
        Return True
    End Function

    Private Sub btnOk_Click(sender As Object, e As EventArgs) Handles btnOk.Click
        Dim z() As Double = Nothing
        Dim err As String = ""
        If Not ReadNodeZ(z, err) Then
            MessageBox.Show(err, "设计纵线属性", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        Dim nm As String = _txtName.Text.Trim()
        If nm = "" Then nm = Command_SweepSlope.OT_AXIS
        Try
            Using tr As Transaction = _db.TransactionManager.StartTransaction()
                Dim ent As Entity = TryCast(tr.GetObject(_lineId, OpenMode.ForWrite), Entity)
                If ent Is Nothing Then
                    MessageBox.Show("所选设计纵线不存在或已被删除。", "设计纵线属性", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    Return
                End If
                Command_HwSlope.WriteElevXData(ent, z, tr, nm)
                If _keepParams IsNot Nothing Then Command_HwSlope.WriteParamsXData(ent, _keepParams)
                Command_HwSlope.SetAxisVertexZ(tr, ent, z)
                tr.Commit()
            End Using
        Catch ex As System.Exception
            MessageBox.Show("写入设计纵线属性失败：" & ex.Message, "设计纵线属性", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End Try
        SavedName = nm
        Me.DialogResult = DialogResult.OK
        Me.Close()
    End Sub

End Class