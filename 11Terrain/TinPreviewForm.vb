Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms
Imports System.Collections.Generic

''' <summary>
''' 地形 TIN 数模独立预览窗：GDI+ 自绘三维三角网。
''' 左键拖拽旋转，滚轮缩放，右键拖拽平移，双击复位；支持着色/线框与高程夸张。
''' 大模型按三角形均匀抽稀到上限以内，不改动 .tin 原文件。
''' </summary>
Public Class TinPreviewForm
    Inherits Form

    ''' <summary>预览保留的三角形上限，超出则按步长均匀抽稀。</summary>
    Private Const MAX_TRIANGLES As Integer = 20000
    ''' <summary>高程颜色分档数量，预生成刷子复用，避免每帧分配。</summary>
    Private Const ELEV_BANDS As Integer = 32
    ''' <summary>方位预设俯角（度）：往下斜视 30°。</summary>
    Private Const PRESET_PITCH_DEG As Double = 30.0

    Private ReadOnly _points As List(Of TerrainPoint)
    Private ReadOnly _tris As List(Of TerrainTriangle)
    Private ReadOnly _keep As New List(Of Integer)

    ' 归一化包围盒
    Private _cx As Double, _cy As Double, _cz As Double, _span As Double
    ' 预归一化顶点坐标，避免每帧重复除法
    Private _nx() As Double
    Private _ny() As Double
    Private _nz() As Double
    ' 高程色带刷子（按档复用）
    Private _elevBrushes As SolidBrush()

    ' 视图状态
    Private _rotX As Double = 0.5
    Private _rotY As Double = 0.0
    Private _scale As Double = 1.0
    Private _offX As Double = 0.0
    Private _offY As Double = 0.0
    Private _zExag As Double = 1.0
    Private _wireframe As Boolean = False

    ' 鼠标状态
    Private _mouseDown As Boolean
    Private _button As MouseButtons
    Private _lastX As Integer
    Private _lastY As Integer

    Private _view As Panel
    Private _tool As Panel
    Private _cboMode As ComboBox
    Private _nudExag As NumericUpDown

    Public Sub New(model As TerrainModel)
        _points = model.Points
        _tris = model.Triangles
        ComputeExtent()
        FillNormalized()
        BuildColorBands()
        ThinOut()
        BuildUi()
        ResetView()
        Text = prefix_name & "数模三维预览（点 " & _points.Count & "，三角形 " & _keep.Count & "）"
    End Sub

    ''' <summary>预计算每个顶点的归一化坐标（平面居中、按最大尺度归一）。</summary>
    Private Sub FillNormalized()
        Dim n = _points.Count
        ReDim _nx(n - 1) : ReDim _ny(n - 1) : ReDim _nz(n - 1)
        For i As Integer = 0 To n - 1
            Dim p = _points(i)
            _nx(i) = (p.X - _cx) / _span
            _ny(i) = (p.Y - _cy) / _span
            _nz(i) = (p.Z - _cz) / _span
        Next
    End Sub

    ''' <summary>预生成高程色带刷子，渲染时按档取用，不再每帧创建。</summary>
    Private Sub BuildColorBands()
        ReDim _elevBrushes(ELEV_BANDS - 1)
        For b As Integer = 0 To ELEV_BANDS - 1
            Dim t = b / CDbl(ELEV_BANDS - 1)
            _elevBrushes(b) = New SolidBrush(ColorForElev(t))
        Next
    End Sub

    ''' <summary>计算包围盒并把平面尺度归一化。</summary>
    Private Sub ComputeExtent()
        If _points.Count = 0 Then Return
        Dim minX = Double.MaxValue : Dim maxX = Double.MinValue
        Dim minY = Double.MaxValue : Dim maxY = Double.MinValue
        Dim minZ = Double.MaxValue : Dim maxZ = Double.MinValue
        For Each p As TerrainPoint In _points
            If p.X < minX Then minX = p.X
            If p.X > maxX Then maxX = p.X
            If p.Y < minY Then minY = p.Y
            If p.Y > maxY Then maxY = p.Y
            If p.Z < minZ Then minZ = p.Z
            If p.Z > maxZ Then maxZ = p.Z
        Next
        _cx = (minX + maxX) / 2.0
        _cy = (minY + maxY) / 2.0
        _cz = (minZ + maxZ) / 2.0
        _span = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ))
        If _span <= 1.0E-9 Then _span = 1.0
    End Sub

    ''' <summary>三角形均匀抽稀到上限以内。</summary>
    Private Sub ThinOut()
        Dim stride As Integer = 1
        If _tris.Count > MAX_TRIANGLES Then
            stride = CInt(Math.Ceiling(_tris.Count / MAX_TRIANGLES))
        End If
        For i As Integer = 0 To _tris.Count - 1 Step stride
            _keep.Add(i)
        Next
    End Sub

    Private Sub BuildUi()
        Me.FormBorderStyle = FormBorderStyle.Sizable
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.MinimumSize = New Size(640, 480)
        Me.ClientSize = New Size(860, 620)

        _tool = New Panel() With {.Dock = DockStyle.Top, .Height = 34, .BackColor = Color.White}
        Dim btnReset As New Button() With {.Text = "复位视角", .Left = 12, .Top = 5, .Width = 76, .Height = 24}
        AddHandler btnReset.Click, AddressOf OnResetClick

        ' 方位预设：俯角固定 30°，偏航角按东南西北四向
        Dim presetX = 96
        Dim presetTexts = {"东北", "东南", "西南", "西北"}
        Dim presetYaws = {45.0, 135.0, 225.0, 315.0}
        For k As Integer = 0 To presetTexts.Length - 1
            Dim btn As New Button() With {
                .Text = presetTexts(k), .Left = presetX, .Top = 5, .Width = 46, .Height = 24, .Tag = presetYaws(k)}
            AddHandler btn.Click, AddressOf OnPresetView
            _tool.Controls.Add(btn)
            presetX += 52
        Next

        _cboMode = New ComboBox() With {.Left = presetX + 4, .Top = 5, .Width = 88, .DropDownStyle = ComboBoxStyle.DropDownList}
        _cboMode.Items.AddRange({"着色", "线框"})
        _cboMode.SelectedIndex = 0
        AddHandler _cboMode.SelectedIndexChanged, AddressOf OnModeChanged

        Dim modeRight = presetX + 4 + 88
        Dim lblExag As New Label() With {.Text = "高程夸张", .Left = modeRight + 12, .Top = 9, .AutoSize = True}
        Dim exagLeft = modeRight + 12 + 56
        _nudExag = New NumericUpDown() With {.Left = exagLeft, .Top = 5, .Width = 60, .Minimum = 0.1D, .Maximum = 10D, .DecimalPlaces = 1, .Increment = 0.5D, .Value = 1.0D}
        AddHandler _nudExag.ValueChanged, AddressOf OnExagChanged

        Dim lblHint As New Label() With {.Text = "左键旋转 · 滚轮缩放 · 右键平移", .Left = exagLeft + 70, .Top = 9, .AutoSize = True, .ForeColor = Color.Gray}

        _tool.Controls.AddRange(New Control() {btnReset, _cboMode, lblExag, _nudExag, lblHint})

        _view = New Panel() With {.Dock = DockStyle.Fill, .BackColor = Color.White, .TabStop = True}
        AddHandler _view.Paint, AddressOf OnViewPaint
        AddHandler _view.MouseDown, AddressOf OnMouseDown
        AddHandler _view.MouseMove, AddressOf OnMouseMove
        AddHandler _view.MouseUp, AddressOf OnMouseUp
        AddHandler _view.MouseWheel, AddressOf OnMouseWheel
        AddHandler _view.DoubleClick, AddressOf OnDoubleClick
        AddHandler _view.Resize, AddressOf OnViewResize

        Me.Controls.Add(_tool)
        Me.Controls.Add(_view)
    End Sub

    Private Sub ResetView()
        _rotX = PRESET_PITCH_DEG * Math.PI / 180.0
        _rotY = 0.0
        _offX = _view.ClientSize.Width / 2.0
        _offY = _view.ClientSize.Height / 2.0
        _scale = Math.Min(_view.ClientSize.Width, _view.ClientSize.Height) / 1.4
        _view.Invalidate()
    End Sub

    ' ====== 交互 ======

    Private Sub OnResetClick(sender As Object, e As EventArgs)
        ResetView()
    End Sub

    ''' <summary>切换到指定方位视角：俯角固定 30°，偏航角取按钮标记。</summary>
    Private Sub OnPresetView(sender As Object, e As EventArgs)
        Dim btn = CType(sender, Button)
        _rotX = PRESET_PITCH_DEG * Math.PI / 180.0
        _rotY = CDbl(btn.Tag) * Math.PI / 180.0
        _view.Invalidate()
    End Sub

    Private Sub OnModeChanged(sender As Object, e As EventArgs)
        _wireframe = (_cboMode.SelectedIndex = 1)
        _view.Invalidate()
    End Sub

    Private Sub OnExagChanged(sender As Object, e As EventArgs)
        _zExag = CDbl(_nudExag.Value)
        _view.Invalidate()
    End Sub

    Private Sub OnViewResize(sender As Object, e As EventArgs)
        _view.Invalidate()
    End Sub

    Private Shadows Sub OnMouseDown(sender As Object, e As MouseEventArgs)
        _mouseDown = True
        _button = e.Button
        _lastX = e.X
        _lastY = e.Y
        _view.Focus()
    End Sub

    Private Shadows Sub OnMouseMove(sender As Object, e As MouseEventArgs)
        If Not _mouseDown Then Return
        Dim dx = e.X - _lastX
        Dim dy = e.Y - _lastY
        _lastX = e.X
        _lastY = e.Y

        If _button = MouseButtons.Left Then
            _rotY += dx * 0.01
            _rotX += dy * 0.01
            If _rotX < -1.5 Then _rotX = -1.5
            If _rotX > 1.5 Then _rotX = 1.5
        ElseIf _button = MouseButtons.Right Then
            _offX += dx
            _offY += dy
        End If
        _view.Invalidate()
    End Sub

    Private Shadows Sub OnMouseUp(sender As Object, e As MouseEventArgs)
        _mouseDown = False
    End Sub

    Private Shadows Sub OnMouseWheel(sender As Object, e As MouseEventArgs)
        Dim factor = If(e.Delta > 0, 1.1, 0.9)
        _scale *= factor
        If _scale < 1.0 Then _scale = 1.0
        _view.Invalidate()
    End Sub

    Private Shadows Sub OnDoubleClick(sender As Object, e As EventArgs)
        ResetView()
    End Sub

    ' ====== 渲染 ======

    ''' <summary>单个三角形的投影结果与深度，用于画家算法排序。</summary>
    Private Structure ProjectedTri
        Public P0, P1, P2 As PointF
        Public Depth As Double
        Public Elev As Double
    End Structure

    ''' <summary>单个顶点的投影结果。</summary>
    Private Structure ProjPoint
        Public Pt As PointF
        Public Depth As Double
        Public Nz As Double
    End Structure

    Private Sub OnViewPaint(sender As Object, e As PaintEventArgs)
        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.HighSpeed
        g.Clear(Color.White)
        If _keep.Count = 0 OrElse _points.Count = 0 Then Return

        Dim cY = Math.Cos(_rotY) : Dim sY = Math.Sin(_rotY)
        Dim cX = Math.Cos(_rotX) : Dim sX = Math.Sin(_rotX)
        Dim projected As New List(Of ProjectedTri)(_keep.Count)

        For Each ti As Integer In _keep
            Dim t = _tris(ti)
            If t.I < 0 OrElse t.J < 0 OrElse t.K < 0 OrElse
               t.I >= _points.Count OrElse t.J >= _points.Count OrElse t.K >= _points.Count Then Continue For

            Dim p0 = Project(t.I, cY, sY, cX, sX)
            Dim p1 = Project(t.J, cY, sY, cX, sX)
            Dim p2 = Project(t.K, cY, sY, cX, sX)

            Dim tri As New ProjectedTri()
            tri.P0 = p0.Pt : tri.P1 = p1.Pt : tri.P2 = p2.Pt
            tri.Depth = (p0.Depth + p1.Depth + p2.Depth) / 3.0
            tri.Elev = (p0.Nz + p1.Nz + p2.Nz) / 3.0
            projected.Add(tri)
        Next

        ' 画家算法：深度小（远）的先画
        projected.Sort(Function(a, b) a.Depth.CompareTo(b.Depth))

        If _wireframe Then
            ' 第一遍：远→近以背景色填充三角面，遮蔽被前方面挡住的远线，实现线框消隐。
            Using whiteBrush As New SolidBrush(Color.White)
                For Each tri In projected
                    g.FillPolygon(whiteBrush, {tri.P0, tri.P1, tri.P2})
                Next
            End Using
            ' 第二遍：描出可见棱线。
            Using pen As New Pen(Color.FromArgb(90, 90, 90))
                For Each tri In projected
                    g.DrawPolygon(pen, {tri.P0, tri.P1, tri.P2})
                Next
            End Using
        Else
            For Each tri In projected
                Dim pts = {tri.P0, tri.P1, tri.P2}
                Dim t = Math.Max(0.0, Math.Min(1.0, tri.Elev + 0.5))
                Dim band = CInt(t * (ELEV_BANDS - 1))
                If band < 0 Then band = 0
                If band > ELEV_BANDS - 1 Then band = ELEV_BANDS - 1
                g.FillPolygon(_elevBrushes(band), pts)
            Next
        End If
    End Sub

    ''' <summary>归一化坐标旋转 + 正交投影到屏幕坐标。</summary>
    Private Function Project(i As Integer, cY As Double, sY As Double, cX As Double, sX As Double) As ProjPoint
        Dim nx = _nx(i)
        Dim ny = _ny(i)
        Dim nz = _nz(i) * _zExag

        ' 绕 Y 轴（偏航）
        Dim x1 = nx * cY + nz * sY
        Dim z1 = -nx * sY + nz * cY
        Dim y1 = ny
        ' 绕 X 轴（俯仰）
        Dim y2 = y1 * cX - z1 * sX
        Dim z2 = y1 * sX + z1 * cX
        Dim x2 = x1

        Dim screenX = CSng(_offX + x2 * _scale)
        Dim screenY = CSng(_offY - y2 * _scale)
        Return New ProjPoint() With {.Pt = New PointF(screenX, screenY), .Depth = z2, .Nz = _nz(i)}
    End Function

    ''' <summary>高程 0..1 映射为地形色：低绿 → 中浅绿 → 高棕黄。</summary>
    Private Shared Function ColorForElev(t As Double) As Color
        Dim low = Color.FromArgb(46, 125, 50)
        Dim mid = Color.FromArgb(129, 199, 132)
        Dim high = Color.FromArgb(193, 154, 90)
        If t < 0.5 Then
            Return Lerp(low, mid, t / 0.5)
        End If
        Return Lerp(mid, high, (t - 0.5) / 0.5)
    End Function

    Private Shared Function Lerp(a As Color, b As Color, k As Double) As Color
        k = Math.Max(0.0, Math.Min(1.0, k))
        Dim ar = CInt(a.R) : Dim ag = CInt(a.G) : Dim ab = CInt(a.B)
        Dim br = CInt(b.R) : Dim bg = CInt(b.G) : Dim bb = CInt(b.B)
        Return Color.FromArgb(
            CInt(ar + (br - ar) * k),
            CInt(ag + (bg - ag) * k),
            CInt(ab + (bb - ab) * k))
    End Function

    Protected Overrides Sub OnFormClosed(e As FormClosedEventArgs)
        MyBase.OnFormClosed(e)
        If _elevBrushes IsNot Nothing Then
            For Each brush In _elevBrushes
                brush.Dispose()
            Next
        End If
    End Sub

End Class
