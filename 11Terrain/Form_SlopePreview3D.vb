Imports System.Windows
Imports System.Windows.Controls
Imports System.Windows.Input
Imports System.Windows.Interop
Imports System.Windows.Media
Imports System.Windows.Media.Imaging
Imports System.Windows.Media.Media3D
Imports System.Windows.Shapes
Imports System.Globalization

''' <summary>
''' 三维预览边坡（WPF Viewport3D，硬件加速，无第三方依赖）：
''' 输入 Preview3DData（边坡曲面三角网 + 结构线），把模型归一化到单位包围球后绘制，
''' 左键拖动旋转（轨道球）、滚轮缩放、右键拖动平移，并提供轴测/顺桩号/侧视/俯视/反向等预设视角；
''' 工具栏还可切换"全部边坡 / 单个边坡"（单个模式下按边坡编号逐段切换，左上角标注 T/W+类型编号，可勾选隐藏）、
''' 切换彩色/单色、增减结构线线宽，用复选框分别开关马道线与地形曲面，并把当前视角导出为 PNG 图片。
''' 边坡段由数据自带的段号（挖/填分段，1 起算）决定，三角面、结构线、桩号探针三者同口径，
''' 因此"单个/全部"两种模式下桩号跟随都可用，换段后探针按新视角自动重算，不必再动鼠标。
''' 拖动只改相机参数、不重建几何，因此旋转顺滑；曲面按挖方洋红 / 填方青分色，设计线黄。
''' </summary>
Friend Class SlopePreview3DWindow
    Inherits Window

    ' ===== 着色（与平面/立面/横断面同一套色相，但取浅色系，浅底上更耐看）=====
    Private Shared ReadOnly COL_CUT As Color = Color.FromRgb(244, 172, 196)      ' 挖方：浅洋红
    Private Shared ReadOnly COL_FILL As Color = Color.FromRgb(168, 213, 227)     ' 填方：浅青
    Private Shared ReadOnly COL_DESIGN As Color = Color.FromRgb(214, 170, 52)    ' 设计线：柔和金黄
    Private Shared ReadOnly COL_BREAK As Color = Color.FromRgb(108, 118, 136)    ' 马道线/坡顶线：青灰（彩色模式下压住粉/青曲面）
    Private Shared ReadOnly COL_TERRAIN As Color = Color.FromRgb(226, 233, 214)  ' 地形曲面：浅草绿（比坡面更浅，衬托挖填分色）
    ' 单色显示（浅底印刷风格）：曲面浅灰、结构线深灰
    Private Shared ReadOnly COL_MONO_SURF As Color = Color.FromRgb(220, 226, 233)
    Private Shared ReadOnly COL_MONO_TERRAIN As Color = Color.FromRgb(238, 240, 243) ' 单色地形：更浅灰，把坡面衬托出来
    Private Shared ReadOnly COL_MONO_LINE As Color = Color.FromRgb(84, 93, 108)

    ' ===== 浅色界面配色 =====
    Private Shared ReadOnly UI_BG As Color = Color.FromRgb(242, 244, 247)       ' 窗口底色
    Private Shared ReadOnly UI_BAR As Color = Color.FromRgb(232, 235, 240)      ' 工具条/状态条
    Private Shared ReadOnly UI_VIEW As Color = Color.FromRgb(248, 249, 251)     ' 视口背景（近白浅灰）
    Private Shared ReadOnly UI_LINE As Color = Color.FromRgb(196, 201, 210)     ' 分隔线
    Private Shared ReadOnly UI_TEXT As Color = Color.FromRgb(64, 71, 84)        ' 正文
    Private Shared ReadOnly UI_HINT As Color = Color.FromRgb(112, 120, 134)     ' 提示文字

    Private ReadOnly _data As Preview3DData
    Private ReadOnly _viewport As New Viewport3D()
    Private ReadOnly _host As New Border()
    Private ReadOnly _modelGroup As New Model3DGroup()
    Private ReadOnly _cam As New PerspectiveCamera()
    Private ReadOnly _status As New TextBlock()
    Private _btnColor As Button
    Private _btnPrev As Button
    Private _btnNext As Button
    Private _btnScope As Button
    Private ReadOnly _labelBox As New Border()
    Private ReadOnly _lblMain As New TextBlock()
    Private ReadOnly _lblSub As New TextBlock()

    ' ===== 桩号探针（鼠标靠近设计线 → 红点 + K 桩号 + 右下角二维剖面）=====
    Private ReadOnly _hoverCanvas As New Canvas()
    Private ReadOnly _hoverDot As New Ellipse()
    Private ReadOnly _hoverLabel As New TextBlock()
    Private ReadOnly _secPanel As New Border()
    Private ReadOnly _secCanvas As New Canvas()
    Private _lastMouse As Point = New Point(-1, -1)

    ' 轨道球相机参数（当前显示范围已归一化：包围球半径 1，中心在原点）
    Private _yaw As Double = 45.0
    Private _pitch As Double = 26.0
    Private _dist As Double = 2.9
    Private _target As Point3D = New Point3D(0, 0, 0)

    ''' <summary>当前显示范围的包围盒中心与半径（CAD 坐标）：单坡显示时按该坡自己的范围归一化。</summary>
    Private _center As New Point3D(0, 0, 0)
    Private _radius As Double = 1.0
    ''' <summary>当前显示范围的"外法向"平面方向（设计线指向坡口侧），用于把默认视角放到坡面正面。</summary>
    Private _outX As Double = 0.0, _outY As Double = 0.0
    ''' <summary>当前显示的边坡段编号（0=全部）：BuildScene 用它过滤三角面与结构线。</summary>
    Private _curGno As Integer = 0
    ''' <summary>True=全部边坡一起显示，False=只显示当前一个边坡（此时上一坡/下一坡可用）。</summary>
    Private _showAll As Boolean = False
    ''' <summary>是否显示左上角边坡编号标记。</summary>
    Private _showLabel As Boolean = True
    ''' <summary>工具栏「坡号」复选框引用：双击左上角标签切换显隐时同步勾选状态。</summary>
    Private _chkLabel As CheckBox
    ''' <summary>工具栏「坡面」复选框引用：切到图上3D面时自动勾上，免得曲面关着像“点了没反应”。</summary>
    Private _chkSurface As CheckBox
    ''' <summary>当前边坡段下标（对应 _data.Groups，按边坡编号升序）。</summary>
    Private _groupIdx As Integer = -1

    Private _drag As Boolean = False
    Private _panning As Boolean = False
    Private _lastPos As Point
    ''' <summary>是否绘制马道线/坡顶线（沿桩号连各断面同一级转折点）；彩色与单色模式都受它控制。</summary>
    Private _showBreaks As Boolean = True
    ''' <summary>是否绘制坡面三角网（默认显示）。取消后只剩结构线，用来单独核查带 Z 的线本身是否正确。</summary>
    Private _showSurface As Boolean = True
    ''' <summary>是否绘制地形曲面（数模三角网，默认不显示）；彩色与单色模式都受它控制。</summary>
    Private _showTerrain As Boolean = False
    ''' <summary>True=地形只画设计面包围盒外扩 TERRAIN_MARGIN 米的范围；False=外扩整个场景半径（默认）。</summary>
    Private _trimTerrain As Boolean = False
    Private Const TERRAIN_MARGIN As Double = 100.0
    ''' <summary>场景里的地形面模型：旋转/平移期间整组隐藏，松开鼠标再显示（地形三角最多，是旋转卡顿的主因）。</summary>
    Private ReadOnly _terrainModels As New List(Of GeometryModel3D)()
    ''' <summary>三维窗口的绘制方式（状态栏显示）：窗口首次渲染后才读得到，之前为空。</summary>
    Private _accelText As String = ""
    ''' <summary>结构线窄带朝向：俯视角 ≥45° 时用水平窄带，否则用竖直窄带（单窄带在另一朝向下会看成一条细线）。</summary>
    Private _lineFlat As Boolean = False

    ''' <summary>坡面三角：只认 wf3dface 的逐面 dt（_faceDiagDt），首用时还原一次；未出过面则为空。</summary>
    Private _faceTris As New List(Of Preview3DTri)()
    ''' <summary>是否已尝试还原过 3D 面 dt（避免每帧重复解析）。</summary>
    Private _faceLoaded As Boolean = False
    ''' <summary>地形懒加载是否已经触发过（只触发一次，避免反复计算空结果）。</summary>
    Private _terrainFactoryUsed As Boolean = False

    ''' <summary>结构线线宽倍率（1.0 为默认，按钮按 1.35 倍步进增减）。</summary>
    Private _lineScale As Double = 1.0
    ''' <summary>True=彩色（挖洋红/填青/设计黄）；False=单色（灰阶，便于出图打印）。默认单色启动。</summary>
    Private _colored As Boolean = False

    Public Sub New(data As Preview3DData)
        _data = data
        ' 有多个边坡段时默认「全部」：先看整条坡，再按「单个」逐段核对；只有一段时两种模式等价
        _groupIdx = If(_data.Groups.Count > 0, 0, -1)
        _showAll = _data.Groups.Count > 1
        Title = "三维预览边坡"
        Width = 1120 : Height = 780
        MinWidth = 640 : MinHeight = 420
        WindowStartupLocation = WindowStartupLocation.CenterScreen
        WindowState = WindowState.Maximized
        Background = New SolidColorBrush(UI_BG)
        FontFamily = New FontFamily("Microsoft YaHei UI")
        InstallCrashGuard()
        Content = BuildLayout()
        UpdateScopeButton()
        Safe(Sub()
                 BuildScene()
                 ResetView()
                 UpdateStatus()
             End Sub)
        ' 首次渲染后向命令栏报告三维窗口的渲染级别：0=软件绘制（无硬件加速，旋转会明显卡顿），≥1=硬件加速。
        ' 必须等窗口真正渲染过再读，构造时读到的恒为 0。
        AddHandler ContentRendered, Sub(s, a)
                                       Safe(Sub()
                                                Dim tier As Integer = RenderCapability.Tier >> 16
                                                _accelText = If(tier = 0, "软件绘制（无硬件加速）", "硬件加速 L" & tier)
                                                UpdateStatus()
                                                Dim doc As ZwSoft.ZwCAD.ApplicationServices.Document =
                                                    ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument
                                                If doc Is Nothing Then Return
                                                doc.Editor.WriteMessage(vbLf & prefix_name & "三维预览渲染级别：" & _accelText)
                                            End Sub)
                                   End Sub
        AddHandler KeyDown, Sub(s, e)
                                Safe(Sub()
                                         If e.Key = Key.Escape Then Close()
                                     End Sub)
                            End Sub
    End Sub

    ' ===== 崩溃兜底（wfp3d 允许功能无反应，但绝不允许异常冲垮 ZWCAD 进程）=====

    ''' <summary>已安装 Dispatcher 未捕获异常处理器。</summary>
    Private _guardInstalled As Boolean = False

    ''' <summary>执行一个 UI 动作，任何异常一律吞掉（本窗口内宁可不反应）。</summary>
    Private Shared Sub Safe(act As Action)
        Try
            act()
        Catch
        End Try
    End Sub

    ''' <summary>挂 WPF 全局兜底：窗口存活期间 Dispatcher 线程未捕获异常一律标记 Handled，
    ''' 阻断「事件处理器异常 → Dispatcher → 进程崩溃」路径；关窗时卸载，不影响 CAD 其余部分。</summary>
    Private Sub InstallCrashGuard()
        Try
            Dim app As Application = Application.Current
            If app Is Nothing OrElse _guardInstalled Then Return
            AddHandler app.DispatcherUnhandledException, AddressOf OnDispatcherException
            _guardInstalled = True
        Catch
        End Try
    End Sub

    Private Sub UninstallCrashGuard()
        If Not _guardInstalled Then Return
        Try
            Dim app As Application = Application.Current
            If app IsNot Nothing Then RemoveHandler app.DispatcherUnhandledException, AddressOf OnDispatcherException
        Catch
        End Try
        _guardInstalled = False
    End Sub

    Private Sub OnDispatcherException(sender As Object, e As System.Windows.Threading.DispatcherUnhandledExceptionEventArgs)
        e.Handled = True
    End Sub

    ''' <summary>窗口关闭时卸载全局异常兜底。</summary>
    Protected Overrides Sub OnClosed(e As EventArgs)
        UninstallCrashGuard()
        MyBase.OnClosed(e)
    End Sub

    ' ===== 界面 =====

    Private Function BuildLayout() As FrameworkElement
        Dim root As New Grid()
        root.RowDefinitions.Add(New RowDefinition() With {.Height = New GridLength(1, GridUnitType.Auto)})
        root.RowDefinitions.Add(New RowDefinition() With {.Height = New GridLength(1, GridUnitType.Star)})
        root.RowDefinitions.Add(New RowDefinition() With {.Height = New GridLength(1, GridUnitType.Auto)})

        Dim bar As New Border()
        bar.Background = New SolidColorBrush(UI_BAR)
        bar.BorderBrush = New SolidColorBrush(UI_LINE)
        bar.BorderThickness = New Thickness(0, 0, 0, 1)
        bar.Padding = New Thickness(10, 7, 10, 7)
        Dim barPanel As New WrapPanel() With {.Orientation = Orientation.Horizontal}
        ' 分坡浏览：按边坡编号顺序，每次只显示一个边坡；到头不切换（按钮置灰）
        ' 显示范围切换：单个边坡 ↔ 全部边坡；只有"单个边坡"模式下，上一坡/下一坡才可用
        _btnScope = Btn("显示：单个", "切换全部边坡 / 单个边坡显示（单个模式下才可逐坡切换）", Sub() ToggleScope())
        _btnScope.MinWidth = 82
        barPanel.Children.Add(_btnScope)
        _btnPrev = Btn("◀ 上一坡", "按边坡编号往前切换（到头不再切换）", Sub() StepGroup(-1))
        _btnPrev.MinWidth = 70
        barPanel.Children.Add(_btnPrev)
        _btnNext = Btn("下一坡 ▶", "按边坡编号往后切换（到头不再切换）", Sub() StepGroup(1))
        _btnNext.MinWidth = 70
        barPanel.Children.Add(_btnNext)
        barPanel.Children.Add(Sep())

        ' 预设视角：基准方向取"当前显示范围"自己的桩号方向（单个边坡用该段设计线方向，
        ' 全部边坡用整条线主方向），所以单个边坡下也照样对得上；每次预设都复位视距与平移，
        ' 保证按下去一定能看到整个模型，不会因为之前缩放/平移过而"看起来没反应"。
        barPanel.Children.Add(Btn("轴测", "标准轴测视角", Sub() PresetView(-55, 28)))
        barPanel.Children.Add(Btn("顺桩号", "沿当前边坡的桩号方向看", Sub() PresetView(-90, 12)))
        barPanel.Children.Add(Btn("侧视", "从坡口一侧平看坡面", Sub() PresetSideView()))
        barPanel.Children.Add(Btn("俯视", "俯视平面", Sub() PresetView(-90, 86)))
        barPanel.Children.Add(Btn("反向", "从桩号另一端看", Sub() PresetView(90, 12)))
        barPanel.Children.Add(Btn("重置", "回到初始视角与缩放", Sub() ResetView()))

        barPanel.Children.Add(Sep())

        ' 坡面三角网：取消勾选只看结构线，用于单独核查带 Z 的线（线来自节点表原始点，不经二次加工）
        Dim chkSurface As New CheckBox()
        _chkSurface = chkSurface
        chkSurface.Content = "面"
        chkSurface.Foreground = New SolidColorBrush(UI_TEXT)
        chkSurface.VerticalAlignment = VerticalAlignment.Center
        chkSurface.IsChecked = True
        chkSurface.Margin = New Thickness(0, 0, 9, 0)
        chkSurface.ToolTip = "显示/隐藏坡面三角网；隐藏后只剩结构线（节点表原始点连成的带 Z 线）"
        AddHandler chkSurface.Click,
            Sub()
                Safe(Sub()
                         _showSurface = (chkSurface.IsChecked = True)
                         BuildScene()
                     End Sub)
            End Sub
        barPanel.Children.Add(chkSurface)

        ' 马道线：一个勾选同时控制马道线与坡顶线（后台同一类结构线），彩色/单色模式都生效
        Dim chkBreak As New CheckBox()
        chkBreak.Content = "线"
        chkBreak.Foreground = New SolidColorBrush(UI_TEXT)
        chkBreak.VerticalAlignment = VerticalAlignment.Center
        chkBreak.IsChecked = True
        chkBreak.Margin = New Thickness(0, 0, 9, 0)
        chkBreak.ToolTip = "显示/隐藏所有三维线：设计纵线、坡口线、边坡线、马道线"
        AddHandler chkBreak.Click,
            Sub()
                Safe(Sub()
                         _showBreaks = (chkBreak.IsChecked = True)
                         BuildScene()
                     End Sub)
            End Sub
        barPanel.Children.Add(chkBreak)

        ' 地形曲面：显示数模三角网（默认不显示），便于观察边坡与原地形的关系
        Dim chkTerrain As New CheckBox()
        chkTerrain.Content = "地形"
        chkTerrain.Foreground = New SolidColorBrush(UI_TEXT)
        chkTerrain.VerticalAlignment = VerticalAlignment.Center
        chkTerrain.IsChecked = False
        chkTerrain.Margin = New Thickness(0, 0, 9, 0)
        chkTerrain.ToolTip = "显示/隐藏原地形曲面（数模三角网，裁剪到边坡范围附近）"
        AddHandler chkTerrain.Click,
            Sub()
                Safe(Sub()
                         _showTerrain = (chkTerrain.IsChecked = True)
                         BuildScene()
                     End Sub)
            End Sub
        barPanel.Children.Add(chkTerrain)

        ' 地形裁边：勾选后地形只画设计面包围盒外扩 100 m 的范围（默认不勾选，画整个场景半径范围）
        Dim chkTrim As New CheckBox()
        chkTrim.Content = "裁切多余地形"
        chkTrim.Foreground = New SolidColorBrush(UI_TEXT)
        chkTrim.VerticalAlignment = VerticalAlignment.Center
        chkTrim.IsChecked = False
        chkTrim.Margin = New Thickness(0, 0, 9, 0)
        chkTrim.ToolTip = "勾选后地形只显示设计面包围盒外扩 100 m 以内的部分，三角数量少、旋转更流畅"
        AddHandler chkTrim.Click,
            Sub()
                Safe(Sub()
                         _trimTerrain = (chkTrim.IsChecked = True)
                         BuildScene()
                     End Sub)
            End Sub
        barPanel.Children.Add(chkTrim)

        ' 左上角坡号标记的显隐
        Dim chkLabel As New CheckBox()
        _chkLabel = chkLabel
        chkLabel.Content = "文字"
        chkLabel.Foreground = New SolidColorBrush(UI_TEXT)
        chkLabel.VerticalAlignment = VerticalAlignment.Center
        chkLabel.IsChecked = True
        chkLabel.Margin = New Thickness(0, 0, 9, 0)
        chkLabel.ToolTip = "显示/隐藏绘图区左上角的边坡编号文字（导出图片一并生效）"
        AddHandler chkLabel.Click,
            Sub()
                Safe(Sub()
                         _showLabel = (chkLabel.IsChecked = True)
                         UpdateOverlay()
                     End Sub)
            End Sub
        barPanel.Children.Add(chkLabel)

        barPanel.Children.Add(Sep())

        ' 线宽调整：结构线按倍率加粗/变细（曲面不受影响），状态栏回显当前倍率
        barPanel.Children.Add(Btn("线宽 +", "结构线加粗一档", Sub() ChangeLineScale(1.35)))
        barPanel.Children.Add(Btn("线宽 −", "结构线变细一档", Sub() ChangeLineScale(1.0 / 1.35)))
        _btnColor = Btn("彩色显示", "在彩色（挖洋红/填青）与单色灰阶之间切换", Sub() ToggleColor())
        _btnColor.Content = If(_colored, "单色显示", "彩色显示")   ' 默认单色启动，按钮显示可切往的目标
        _btnColor.MinWidth = 68
        barPanel.Children.Add(_btnColor)
        barPanel.Children.Add(Btn("导出图片", "把当前视角保存为 PNG 图片", Sub() ExportPng()))
        bar.Child = barPanel
        Grid.SetRow(bar, 0)
        root.Children.Add(bar)

        ' 视口 + 左上角边坡编号标记：用 Grid 叠加，导出图片时一并带上标记（取景仍是这一层）
        Dim hostGrid As New Grid()
        hostGrid.Children.Add(_viewport)

        ' 左上角坡号标记：底色与视口一致、无边框，看起来就是浮在图面上的文字；显隐由工具条「坡号」复选框控制
        _labelBox.Background = Brushes.Transparent   ' 背景透明：文字直接浮在三维场景上，不挡画面
        _labelBox.BorderThickness = New Thickness(0)
        _labelBox.CornerRadius = New CornerRadius(0)
        _labelBox.Padding = New Thickness(6, 4, 10, 5)
        _labelBox.Margin = New Thickness(14, 12, 0, 0)
        _labelBox.HorizontalAlignment = HorizontalAlignment.Left
        _labelBox.VerticalAlignment = VerticalAlignment.Top
        _labelBox.IsHitTestVisible = False          ' 不挡鼠标拖动
        _labelBox.Visibility = If(_showLabel, Visibility.Visible, Visibility.Collapsed)
        _lblMain.FontSize = 26
        _lblMain.FontWeight = FontWeights.Bold
        _lblMain.Foreground = New SolidColorBrush(Color.FromRgb(46, 52, 64))
        _lblSub.FontSize = 12
        _lblSub.Foreground = New SolidColorBrush(UI_HINT)
        _lblSub.Margin = New Thickness(0, 2, 0, 0)
        Dim labelStack As New StackPanel()
        labelStack.Children.Add(_lblMain)
        labelStack.Children.Add(_lblSub)
        _labelBox.Child = labelStack
        hostGrid.Children.Add(_labelBox)

        ' 桩号探针覆盖层：红点 + K 桩号标签（鼠标靠近设计线时显示），不拦截鼠标事件
        _hoverCanvas.IsHitTestVisible = False
        _hoverDot.Width = 9 : _hoverDot.Height = 9
        _hoverDot.Fill = Brushes.Red
        _hoverDot.Stroke = Brushes.White
        _hoverDot.StrokeThickness = 1.2
        _hoverDot.Visibility = Visibility.Collapsed
        _hoverLabel.FontSize = 14
        _hoverLabel.FontWeight = FontWeights.Bold
        _hoverLabel.Foreground = Brushes.Red
        _hoverLabel.Visibility = Visibility.Collapsed
        _hoverCanvas.Children.Add(_hoverDot)
        _hoverCanvas.Children.Add(_hoverLabel)
        _hoverCanvas.Visibility = Visibility.Collapsed
        hostGrid.Children.Add(_hoverCanvas)

        ' 右下角二维剖面小面板：显示当前桩号的坡面轮廓（探针吸附色）与地形线；背景为比窗体底色略深一档的浅灰
        _secPanel.Width = 320
        _secPanel.Height = 288
        _secPanel.Background = New SolidColorBrush(Color.FromRgb(236, 238, 242))
        _secPanel.BorderBrush = New SolidColorBrush(Color.FromRgb(216, 219, 224))
        _secPanel.BorderThickness = New Thickness(1)
        _secPanel.CornerRadius = New CornerRadius(12)
        _secPanel.Margin = New Thickness(0, 0, 12, 12)
        _secPanel.HorizontalAlignment = HorizontalAlignment.Right
        _secPanel.VerticalAlignment = VerticalAlignment.Bottom
        _secPanel.IsHitTestVisible = False
        _secPanel.Visibility = Visibility.Collapsed
        _secCanvas.Width = 300 : _secCanvas.Height = 260
        _secCanvas.Margin = New Thickness(10, 10, 10, 10)
        _secCanvas.ClipToBounds = True
        _secPanel.Child = _secCanvas
        hostGrid.Children.Add(_secPanel)

        _host.Background = New SolidColorBrush(UI_VIEW)
        _host.Child = hostGrid
        _viewport.Camera = _cam
        _viewport.ClipToBounds = True
        _host.ClipToBounds = True
        AddHandler _host.MouseLeftButtonDown, AddressOf OnLeftDown
        AddHandler _host.MouseLeftButtonUp, AddressOf OnLeftUp
        AddHandler _host.MouseRightButtonDown, AddressOf OnRightDown
        AddHandler _host.MouseRightButtonUp, AddressOf OnRightUp
        AddHandler _host.MouseMove, AddressOf OnMouseMove
        AddHandler _host.MouseWheel, AddressOf OnWheel
        AddHandler _host.MouseLeave, AddressOf OnHostMouseLeave
        Grid.SetRow(_host, 1)
        root.Children.Add(_host)

        Dim status As New Border()
        status.Background = New SolidColorBrush(UI_BAR)
        status.BorderBrush = New SolidColorBrush(UI_LINE)
        status.BorderThickness = New Thickness(0, 1, 0, 0)
        status.Padding = New Thickness(12, 6, 12, 6)
        _status.Foreground = New SolidColorBrush(UI_TEXT)
        _status.VerticalAlignment = VerticalAlignment.Center
        ' 左侧统计信息 + 右侧操作提示：提示从工具条挪到状态栏，工具条一行放得下所有按钮
        Dim hint As New TextBlock()
        hint.Text = "左键旋转 · 滚轮缩放 · 右键平移"
        hint.Foreground = New SolidColorBrush(UI_HINT)
        hint.VerticalAlignment = VerticalAlignment.Center
        hint.HorizontalAlignment = HorizontalAlignment.Right
        hint.Margin = New Thickness(16, 0, 0, 0)
        Dim stGrid As New Grid()
        stGrid.ColumnDefinitions.Add(New ColumnDefinition() With {.Width = New GridLength(1, GridUnitType.Star)})
        stGrid.ColumnDefinitions.Add(New ColumnDefinition() With {.Width = GridLength.Auto})
        stGrid.Children.Add(_status)
        Grid.SetColumn(hint, 1)
        stGrid.Children.Add(hint)
        status.Child = stGrid
        Grid.SetRow(status, 2)
        root.Children.Add(status)
        Return root
    End Function

    ''' <summary>工具条竖分隔线。</summary>
    Private Shared Function Sep() As Border
        Dim s As New Border()
        s.Width = 1 : s.Margin = New Thickness(5, 2, 7, 2)
        s.Background = New SolidColorBrush(UI_LINE)
        Return s
    End Function

    Private Shared Function Btn(text As String, tip As String, act As Action) As Button
        Dim b As New Button()
        b.Content = text
        b.ToolTip = tip
        b.Padding = New Thickness(7, 3, 7, 3)
        b.Margin = New Thickness(0, 0, 4, 0)
        b.MinWidth = 52
        AddHandler b.Click, Sub() Safe(act)
        Return b
    End Function

    ' ===== 场景 =====

    Private Sub BuildScene()
        Dim sw As Stopwatch = Stopwatch.StartNew()
        _curGno = CurrentGroupNo()
        ComputeBounds()
        _modelGroup.Children.Clear()
        _terrainModels.Clear()
        _lineFlat = Math.Abs(_pitch) >= 45.0
        ' 只用环境光 + 自发光：WPF 对背向三角形不计漫反射，平行光会让一类坡面整片发暗，
        ' 因此明暗改在加色时按面法线烘焙（Shade），灯光只负责把整体亮度抬到浅色系应有的水平。
        _modelGroup.Children.Add(New AmbientLight(Color.FromRgb(140, 144, 154)))

        If _colored Then
            If _showTerrain Then AddTerrain(COL_TERRAIN)          ' 地形先画，边坡曲面叠在其上
            If _showSurface Then AddSurface(False, COL_CUT)   ' 挖方曲面
            If _showSurface Then AddSurface(True, COL_FILL)   ' 填方曲面
            If _showBreaks Then AddLineGroup(Preview3DLine.KIND_DESIGN, COL_DESIGN, 1.1 * _lineScale)
            If _showBreaks Then AddLineGroup(Preview3DLine.KIND_CUT, COL_CUT, 1.0 * _lineScale)
            If _showBreaks Then AddLineGroup(Preview3DLine.KIND_FILL, COL_FILL, 1.0 * _lineScale)
            ' 马道线/坡顶线（青灰）：彩色模式下用中性深色，压在浅粉/浅青曲面上才看得清
            If _showBreaks Then AddLineGroup(Preview3DLine.KIND_BREAK, COL_BREAK, 0.95 * _lineScale)
        Else
            ' 单色：曲面统一浅灰；坡口线 + 坡顶线/马道线统一深灰，形体骨架完整（打印/汇报用）
            If _showTerrain Then AddTerrain(COL_MONO_TERRAIN)
            If _showSurface Then AddSurface(False, COL_MONO_SURF)
            If _showSurface Then AddSurface(True, COL_MONO_SURF)
            If _showBreaks Then AddLineGroup(Preview3DLine.KIND_DESIGN, COL_MONO_LINE, 1.1 * _lineScale)
            If _showBreaks Then AddLineGroup(Preview3DLine.KIND_CUT, COL_MONO_LINE, 1.0 * _lineScale)
            If _showBreaks Then AddLineGroup(Preview3DLine.KIND_FILL, COL_MONO_LINE, 1.0 * _lineScale)
            If _showBreaks Then AddLineGroup(Preview3DLine.KIND_BREAK, COL_MONO_LINE, 0.95 * _lineScale)
        End If

        _viewport.Children.Clear()
        Dim vis As New ModelVisual3D()
        vis.Content = _modelGroup
        _viewport.Children.Add(vis)
        HideHover()
        UpdateOverlay()
        sw.Stop()
        UpdateStatus(sw.ElapsedMilliseconds)
    End Sub

    ''' <summary>当前显示的边坡段编号（0=全部显示）；无段信息、全部模式或下标越界时返回 0。</summary>
    Private Function CurrentGroupNo() As Integer
        If _showAll Then Return 0
        If _groupIdx < 0 OrElse _groupIdx >= _data.Groups.Count Then Return 0
        Return _data.Groups(_groupIdx).No
    End Function

    ''' <summary>
    ''' 一块几何（三角面/结构线/探针剖面）在当前显示范围要不要用：全部模式全要，
    ''' 单坡模式只取本段；段号 0 表示没有段归属的公共几何，两种模式都取（数据源不分段时也不会整块消失）。
    ''' </summary>
    Private Function InScope(groupNo As Integer) As Boolean
        Return _curGno = 0 OrElse groupNo = 0 OrElse groupNo = _curGno
    End Function

    ''' <summary>
    ''' 计算当前显示范围（单坡或整体）的包围盒中心与半径，供 ToWpf 归一化：
    ''' 单坡显示时该坡会铺满视口，不会因为整条线路很长而缩成一条细线。
    ''' </summary>
    Private Sub ComputeBounds()
        Dim gno As Integer = _curGno
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue, minZ As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue, maxZ As Double = Double.MinValue
        Dim has As Boolean = False
        For Each t As Preview3DTri In SurfaceTris
            If gno <> 0 AndAlso Not InScope(t.GroupNo) Then Continue For
            has = True
            Extend(t.X0, t.Y0, t.Z0, minX, minY, minZ, maxX, maxY, maxZ)
            Extend(t.X1, t.Y1, t.Z1, minX, minY, minZ, maxX, maxY, maxZ)
            Extend(t.X2, t.Y2, t.Z2, minX, minY, minZ, maxX, maxY, maxZ)
        Next
        For Each ln As Preview3DLine In _data.Lines
            If gno <> 0 AndAlso Not InScope(ln.GroupNo) Then Continue For
            has = True
            Extend(ln.X0, ln.Y0, ln.Z0, minX, minY, minZ, maxX, maxY, maxZ)
            Extend(ln.X1, ln.Y1, ln.Z1, minX, minY, minZ, maxX, maxY, maxZ)
        Next
        If Not has Then
            _center = New Point3D(_data.Center(0), _data.Center(1), _data.Center(2))
            _radius = If(_data.Radius > 1.0E-9, _data.Radius, 1.0)
            _outX = 0.0 : _outY = 0.0
            Return
        End If
        _center = New Point3D((minX + maxX) / 2.0, (minY + maxY) / 2.0, (minZ + maxZ) / 2.0)
        Dim dx As Double = maxX - minX, dy As Double = maxY - minY, dz As Double = maxZ - minZ
        _radius = Math.Sqrt(dx * dx + dy * dy + dz * dz) / 2.0
        If _radius <= 1.0E-9 Then _radius = 1.0
        ' 外法向：各顶点相对包围盒中心的平面偏移均值（设计点在一侧、坡口点在另一侧，均值指向坡口侧）
        Dim sx As Double = 0.0, sy As Double = 0.0
        Dim n As Integer = 0
        For Each t As Preview3DTri In SurfaceTris
            If gno <> 0 AndAlso Not InScope(t.GroupNo) Then Continue For
            sx += (t.X0 - _center.X) + (t.X1 - _center.X) + (t.X2 - _center.X)
            sy += (t.Y0 - _center.Y) + (t.Y1 - _center.Y) + (t.Y2 - _center.Y)
            n += 3
        Next
        If n > 0 Then
            Dim len As Double = Math.Sqrt(sx * sx + sy * sy) / n
            If len > 1.0E-9 Then
                _outX = sx / n / len : _outY = sy / n / len
            Else
                _outX = 0.0 : _outY = 0.0
            End If
        Else
            _outX = 0.0 : _outY = 0.0
        End If
    End Sub

    Private Shared Sub Extend(x As Double, y As Double, z As Double,
                              ByRef minX As Double, ByRef minY As Double, ByRef minZ As Double,
                              ByRef maxX As Double, ByRef maxY As Double, ByRef maxZ As Double)
        If x < minX Then minX = x
        If x > maxX Then maxX = x
        If y < minY Then minY = y
        If y > maxY Then maxY = y
        If z < minZ Then minZ = z
        If z > maxZ Then maxZ = z
    End Sub

    ''' <summary>烘焙用光照方向（WPF 坐标，偏左上前方）：面法线与它的夹角决定明暗档位。</summary>
    Private Shared ReadOnly SHADE_DIR As Vector3D = New Vector3D(-0.38, 0.85, 0.36)

    ''' <summary>当前要画的坡面三角：默认取 wf3dface 的逐面 dt（四边拆两片）；试验命令自带网格时画它自己那份。</summary>
    Private ReadOnly Property SurfaceTris As List(Of Preview3DTri)
        Get
            If _data.UseOwnTris Then Return _data.Tris
            If Not _faceLoaded Then
                _faceTris = Command_SweepSlope.FaceTrisFromDt()
                _faceLoaded = True
            End If
            Return _faceTris
        End Get
    End Property

    ''' <summary>
    ''' 加一种挖/填属性的曲面（只取当前显示边坡的三角面）：每个三角独立 3 顶点，
    ''' 按面法线把明暗烘焙进颜色并分 5 档提交（不依赖场景灯光，双面都不发黑，浅色彩色也不会被灯冲白）。
    ''' </summary>
    Private Sub AddSurface(isFill As Boolean, col As Color)
        Dim sel As New List(Of Preview3DTri)()
        For Each t As Preview3DTri In SurfaceTris
            If t.IsFill <> isFill Then Continue For
            If Not InScope(t.GroupNo) Then Continue For
            sel.Add(t)
        Next
        AddTriList(sel, col, True)
    End Sub

    ''' <summary>把一组三角面提交为网格：每个三角独立 3 顶点，明暗按面法线烘焙成 5 档（双面都可见）。</summary>
    Private Sub AddTriList(tris As List(Of Preview3DTri), col As Color, flipUp As Boolean)
        Const LEVELS As Integer = 5
        Dim pos(LEVELS - 1) As Point3DCollection
        Dim nrm(LEVELS - 1) As Vector3DCollection
        Dim idx(LEVELS - 1) As Int32Collection
        Dim vi(LEVELS - 1) As Integer
        For k As Integer = 0 To LEVELS - 1
            pos(k) = New Point3DCollection() : nrm(k) = New Vector3DCollection() : idx(k) = New Int32Collection()
        Next
        For Each t As Preview3DTri In tris
            Dim a As Point3D = ToWpf(t.X0, t.Y0, t.Z0)
            Dim b As Point3D = ToWpf(t.X1, t.Y1, t.Z1)
            Dim c As Point3D = ToWpf(t.X2, t.Y2, t.Z2)
            Dim n As Vector3D = FaceNormal(a, b, c)
            ' 坡面：挖方与填方的顶点绕向相反，法线统一翻到朝上（WPF 的 +Y = CAD 的 +Z）；
            ' 明暗取 |点积| 即可，背面由 BackMaterial 兜住。
            If flipUp AndAlso n.Y < 0 Then
                Dim tmp As Point3D = b : b = c : c = tmp
                n = -n
            End If
            If Not TriValid(a, b, c, n) Then Continue For
            Dim tt As Double = Math.Abs(Vector3D.DotProduct(n, SHADE_DIR))
            Dim lv As Integer = Math.Min(LEVELS - 1, CInt((1.0 - tt) * (LEVELS - 1)))
            pos(lv).Add(a) : pos(lv).Add(b) : pos(lv).Add(c)
            nrm(lv).Add(n) : nrm(lv).Add(n) : nrm(lv).Add(n)
            idx(lv).Add(vi(lv)) : idx(lv).Add(vi(lv) + 1) : idx(lv).Add(vi(lv) + 2)
            vi(lv) += 3
        Next
        For k As Integer = 0 To LEVELS - 1
            If pos(k).Count = 0 Then Continue For
            Dim mesh As New MeshGeometry3D()
            mesh.Positions = pos(k) : mesh.Normals = nrm(k) : mesh.TriangleIndices = idx(k)
            Dim mat As Material = MakeMaterial(Shade(col, 1.0 - 0.03 * k))
            Dim gm As New GeometryModel3D(mesh, mat)
            gm.BackMaterial = mat
            _modelGroup.Children.Add(gm)
        Next
    End Sub

    ''' <summary>
    ''' 加地形曲面（数模三角网，预览数据构建时已裁到边坡范围附近）：
    ''' 渲染与边坡曲面同一路径（法线朝上烘焙明暗）；地形三角不带边坡段归属，
    ''' 按三角形包围盒与当前显示范围（外扩 0.25 倍半径）相交过滤，单坡/全部模式都适用。
    ''' </summary>
    Private Sub AddTerrain(col As Color)
        If Not _terrainFactoryUsed AndAlso _data.TerrainTris.Count = 0 AndAlso _data.TerrainFactory IsNot Nothing Then
            _terrainFactoryUsed = True
            Try
                _data.TerrainFactory()
            Catch
            End Try
        End If
        Const LEVELS As Integer = 5
        Dim pos(LEVELS - 1) As Point3DCollection
        Dim nrm(LEVELS - 1) As Vector3DCollection
        Dim idx(LEVELS - 1) As Int32Collection
        Dim vi(LEVELS - 1) As Integer
        For k As Integer = 0 To LEVELS - 1
            pos(k) = New Point3DCollection() : nrm(k) = New Vector3DCollection() : idx(k) = New Int32Collection()
        Next
        Dim ex As Double = _radius * 1.25
        Dim loX As Double = _center.X - ex, hiX As Double = _center.X + ex
        Dim loY As Double = _center.Y - ex, hiY As Double = _center.Y + ex
        If _trimTerrain Then
            ' 裁地形：按当前显示范围内的设计面包围盒外扩 TERRAIN_MARGIN
            Dim x0 As Double = Double.MaxValue, x1 As Double = Double.MinValue
            Dim y0 As Double = Double.MaxValue, y1 As Double = Double.MinValue
            For Each t As Preview3DTri In _data.Tris
                If Not InScope(t.GroupNo) Then Continue For
                x0 = Math.Min(x0, Math.Min(t.X0, Math.Min(t.X1, t.X2))) : x1 = Math.Max(x1, Math.Max(t.X0, Math.Max(t.X1, t.X2)))
                y0 = Math.Min(y0, Math.Min(t.Y0, Math.Min(t.Y1, t.Y2))) : y1 = Math.Max(y1, Math.Max(t.Y0, Math.Max(t.Y1, t.Y2)))
            Next
            If x0 <= x1 Then
                loX = x0 - TERRAIN_MARGIN : hiX = x1 + TERRAIN_MARGIN
                loY = y0 - TERRAIN_MARGIN : hiY = y1 + TERRAIN_MARGIN
            End If
        End If
        For Each t As Preview3DTri In _data.TerrainTris
            Dim bx0 As Double = Math.Min(t.X0, Math.Min(t.X1, t.X2))
            Dim bx1 As Double = Math.Max(t.X0, Math.Max(t.X1, t.X2))
            Dim by0 As Double = Math.Min(t.Y0, Math.Min(t.Y1, t.Y2))
            Dim by1 As Double = Math.Max(t.Y0, Math.Max(t.Y1, t.Y2))
            If bx1 < loX OrElse bx0 > hiX OrElse by1 < loY OrElse by0 > hiY Then Continue For
            Dim a As Point3D = ToWpf(t.X0, t.Y0, t.Z0)
            Dim b As Point3D = ToWpf(t.X1, t.Y1, t.Z1)
            Dim c As Point3D = ToWpf(t.X2, t.Y2, t.Z2)
            Dim n As Vector3D = FaceNormal(a, b, c)
            If n.Y < 0 Then
                Dim tmp As Point3D = b : b = c : c = tmp
                n = -n
            End If
            If Not TriValid(a, b, c, n) Then Continue For
            Dim tt As Double = Math.Abs(Vector3D.DotProduct(n, SHADE_DIR))
            Dim lv As Integer = Math.Min(LEVELS - 1, CInt((1.0 - tt) * (LEVELS - 1)))
            pos(lv).Add(a) : pos(lv).Add(b) : pos(lv).Add(c)
            nrm(lv).Add(n) : nrm(lv).Add(n) : nrm(lv).Add(n)
            idx(lv).Add(vi(lv)) : idx(lv).Add(vi(lv) + 1) : idx(lv).Add(vi(lv) + 2)
            vi(lv) += 3
        Next
        For k As Integer = 0 To LEVELS - 1
            If pos(k).Count = 0 Then Continue For
            Dim mesh As New MeshGeometry3D()
            mesh.Positions = pos(k) : mesh.Normals = nrm(k) : mesh.TriangleIndices = idx(k)
            Dim mat As Material = MakeMaterial(Shade(col, 1.0 - 0.03 * k))
            Dim gm As New GeometryModel3D(mesh, mat)
            gm.BackMaterial = mat
            _modelGroup.Children.Add(gm)
            _terrainModels.Add(gm)
        Next
    End Sub

    ''' <summary>旋转/平移期间把地形面从场景移出（不参与渲染），松开鼠标后再放回。</summary>
    Private Sub SetTerrainVisible(vis As Boolean)
        For Each gm As GeometryModel3D In _terrainModels
            If vis Then _modelGroup.Children.Add(gm) Else _modelGroup.Children.Remove(gm)
        Next
    End Sub

    ''' <summary>按倍率压暗颜色（烘焙明暗用；浅色系只压到 0.70 封顶，避免出现脏灰）。</summary>
    Private Shared Function Shade(col As Color, f As Double) As Color
        Return Color.FromRgb(CByte(Math.Min(255.0, col.R * f)),
                             CByte(Math.Min(255.0, col.G * f)),
                             CByte(Math.Min(255.0, col.B * f)))
    End Function

    ' ===== 几何有效性兜底：NaN/无穷坐标或零长法线进 MeshGeometry3D 会崩 WPF 渲染线程（任何 Try/Catch 都拦不住），必须在装填前剔除 =====

    Private Shared Function IsPtFin(p As Point3D) As Boolean
        Return Not (Double.IsNaN(p.X) OrElse Double.IsInfinity(p.X) OrElse
                    Double.IsNaN(p.Y) OrElse Double.IsInfinity(p.Y) OrElse
                    Double.IsNaN(p.Z) OrElse Double.IsInfinity(p.Z))
    End Function

    Private Shared Function IsVecFin(v As Vector3D) As Boolean
        Return Not (Double.IsNaN(v.X) OrElse Double.IsInfinity(v.X) OrElse
                    Double.IsNaN(v.Y) OrElse Double.IsInfinity(v.Y) OrElse
                    Double.IsNaN(v.Z) OrElse Double.IsInfinity(v.Z))
    End Function

    ''' <summary>三角三顶点与面法线全部有限才允许进入三角网；无效三角直接丢弃（宁可少画一片，不能崩进程）。</summary>
    Private Shared Function TriValid(a As Point3D, b As Point3D, c As Point3D, n As Vector3D) As Boolean
        Return IsPtFin(a) AndAlso IsPtFin(b) AndAlso IsPtFin(c) AndAlso IsVecFin(n)
    End Function

    ''' <summary>加一组结构线：每段线做成互相垂直的两片薄带（十字截面），任何视角都能看到；颜色恒定、不受灯光朝向影响。</summary>
    Private Sub AddLineGroup(kind As Short, col As Color, widthFactor As Double)
        Dim pos As New Point3DCollection()
        Dim nrm As New Vector3DCollection()
        Dim idx As New Int32Collection()
        Dim vi As Integer = 0
        Dim w As Double = 0.0022 * widthFactor * If(_lineFlat, 1.0, 1.3)   ' 归一化后的线宽（模型半径=1）；单窄带略加粗补回观感
        For Each ln As Preview3DLine In _data.Lines
            If ln.Kind <> kind Then Continue For
            If Not InScope(ln.GroupNo) Then Continue For
            Dim a As Point3D = ToWpf(ln.X0, ln.Y0, ln.Z0)
            Dim b As Point3D = ToWpf(ln.X1, ln.Y1, ln.Z1)
            If Not (IsPtFin(a) AndAlso IsPtFin(b)) Then Continue For
            AddSegment(pos, nrm, idx, vi, a, b, w)
        Next
        If pos.Count = 0 Then Return
        Dim mesh As New MeshGeometry3D()
        mesh.Positions = pos : mesh.Normals = nrm : mesh.TriangleIndices = idx
        Dim mat As Material = MakeMaterial(col)
        Dim gm As New GeometryModel3D(mesh, mat)
        gm.BackMaterial = mat
        _modelGroup.Children.Add(gm)
    End Sub

    Private Sub AddSegment(pos As Point3DCollection, nrm As Vector3DCollection, idx As Int32Collection,
                           ByRef vi As Integer, a As Point3D, b As Point3D, w As Double)
        Dim d As Vector3D = b - a
        If d.LengthSquared < 1.0E-20 Then Return
        d.Normalize()
        Dim ref As New Vector3D(0, 1, 0)
        If Math.Abs(Vector3D.DotProduct(d, ref)) > 0.97 Then ref = New Vector3D(1, 0, 0)
        Dim u As Vector3D = Vector3D.CrossProduct(d, ref)
        u.Normalize()
        ' 只画一条窄带：竖直窄带（u×d 方向）在斜视角下可见，水平窄带（u 方向）在俯视角下可见
        If _lineFlat Then
            AddQuad(pos, nrm, idx, vi, a - u * (w * 0.5), b - u * (w * 0.5), b + u * (w * 0.5), a + u * (w * 0.5))
        Else
            Dim v As Vector3D = Vector3D.CrossProduct(d, u)
            v.Normalize()
            AddQuad(pos, nrm, idx, vi, a - v * (w * 0.5), b - v * (w * 0.5), b + v * (w * 0.5), a + v * (w * 0.5))
        End If
    End Sub

    Private Shared Sub AddQuad(pos As Point3DCollection, nrm As Vector3DCollection, idx As Int32Collection,
                               ByRef vi As Integer, p0 As Point3D, p1 As Point3D, p2 As Point3D, p3 As Point3D)
        Dim n As Vector3D = FaceNormal(p0, p1, p2)
        ' 同曲面：法线朝下时反绕向，保证结构线薄片正面朝上、受光正常
        If n.Y < 0 Then
            n = -n
            Dim tmp As Point3D = p1 : p1 = p3 : p3 = tmp
        End If
        pos.Add(p0) : pos.Add(p1) : pos.Add(p2) : pos.Add(p3)
        For k As Integer = 0 To 3 : nrm.Add(n) : Next
        idx.Add(vi) : idx.Add(vi + 1) : idx.Add(vi + 2)
        idx.Add(vi) : idx.Add(vi + 2) : idx.Add(vi + 3)
        vi += 4
    End Sub

    Private Shared Function FaceNormal(p0 As Point3D, p1 As Point3D, p2 As Point3D) As Vector3D
        Dim n As Vector3D = Vector3D.CrossProduct(p1 - p0, p2 - p0)
        If n.LengthSquared < 1.0E-20 Then Return New Vector3D(0, 1, 0)
        n.Normalize()
        Return n
    End Function

    ''' <summary>曲面/线条材质：漫反射为主，配少量自发光抬底，保证背光面也保留色相、浅底上不发脏。</summary>
    Private Shared Function MakeMaterial(col As Color) As Material
        Dim g As New MaterialGroup()
        g.Children.Add(New DiffuseMaterial(New SolidColorBrush(col)))
        g.Children.Add(New EmissiveMaterial(New SolidColorBrush(Color.FromArgb(105, col.R, col.G, col.B))))
        Return g
    End Function

    ''' <summary>CAD 世界坐标 → WPF 坐标：Z 朝上映射到 WPF 的 +Y，并平移到当前显示范围的包围球中心、按半径归一化。</summary>
    Private Function ToWpf(x As Double, y As Double, z As Double) As Point3D
        Dim r As Double = If(_radius > 1.0E-9, _radius, 1.0)
        Return New Point3D((x - _center.X) / r, (z - _center.Z) / r, -(y - _center.Y) / r)
    End Function

    ' ===== 相机 =====

    Private Sub ResetView()
        _dist = BaseDist()
        _target = New Point3D(0, 0, 0)
        FrameGroup()
        ' 换段/换范围后视距与基准方向都变了：鼠标不动也要按新视角重算探针，否则红点与 K 桩号停在旧位置
        If _lastMouse.X >= 0 AndAlso _host.ActualWidth > 1.0 Then UpdateHover(_lastMouse)
    End Sub

    ''' <summary>
    ''' 基准视距：模型已归一化到半径 1 的球内，相机水平视场 42°（半角 21°），
    ''' 垂直方向的可见范围被视口宽高比压缩（宽扁窗口上下更窄）。
    ''' 取「水平装得下」与「垂直装得下」所需距离的较大者，再留 12% 余量，
    ''' 否则宽扁窗口里只看到模型底部一段，坡顶会被裁掉。
    ''' </summary>
    Private Function BaseDist() As Double
        Dim aspect As Double = Math.Max(0.5, _host.ActualWidth / Math.Max(1.0, _host.ActualHeight))
        Return 1.12 * Math.Max(1.0, aspect) / Math.Tan(21.0 * Math.PI / 180.0)
    End Function

    ''' <summary>
    ''' 当前显示范围的桩号基准方向（度）：单个边坡取该段设计纵线自身的走向（按段内设计线段方向平均），
    ''' 全部边坡或取不到时退回整条线的主方向。预设视角都相对它换算，单个边坡下方向才准确。
    ''' </summary>
    Private Function ViewBaseAngle() As Double
        If _showAll OrElse _curGno = 0 Then Return _data.MainAngleDeg
        Dim sx As Double = 0.0, sy As Double = 0.0
        For Each ln As Preview3DLine In _data.Lines
            If ln.Kind <> Preview3DLine.KIND_DESIGN Then Continue For
            If ln.GroupNo <> _curGno Then Continue For
            Dim dx As Double = ln.X1 - ln.X0, dy As Double = ln.Y1 - ln.Y0
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len < 1.0E-9 Then Continue For
            sx += dx / len : sy += dy / len
        Next
        If Math.Sqrt(sx * sx + sy * sy) < 1.0E-6 Then Return _data.MainAngleDeg
        Return Math.Atan2(sy, sx) * 180.0 / Math.PI
    End Function

    ''' <summary>预设视角：以当前范围的桩号方向为基准偏转 deltaDeg，并复位视距/平移，确保模型完整入画。</summary>
    Private Sub PresetView(deltaDeg As Double, pitchDeg As Double)
        _target = New Point3D(0, 0, 0)
        _dist = BaseDist()
        SetView(ViewBaseAngle() + deltaDeg, pitchDeg)
    End Sub

    ''' <summary>侧视：站在坡口一侧（本范围外法向）平看坡面；取不到外法向时退回垂直桩号方向。</summary>
    Private Sub PresetSideView()
        _target = New Point3D(0, 0, 0)
        _dist = BaseDist()
        Dim len As Double = Math.Sqrt(_outX * _outX + _outY * _outY)
        If len > 0.5 Then
            SetView(Math.Atan2(_outX, -_outY) * 180.0 / Math.PI, 10)
        Else
            SetView(ViewBaseAngle(), 10)
        End If
    End Sub

    ''' <summary>
    ''' 默认视角：站到坡口一侧看坡面正面（外法向方向），俯角 24°；取不到朝向时退回标准轴测。
    ''' 挖/填坡面朝向相反，按本段自己的外法向取景，切换边坡后都能一眼看到坡面而不是一条侧棱。
    ''' </summary>
    Private Sub FrameGroup()
        Dim len As Double = Math.Sqrt(_outX * _outX + _outY * _outY)
        If len > 0.5 Then
            ' 相机方位角：WPF 里 CAD 的 +Y 映射到 -Z，故 eye 的 CAD 分量为 (sin yaw, -cos yaw)
            ' 再加 180°：均值外法向指到坡口一侧，但相机要站在坡面正对面才朝向坡面，否则看见的是坡背
            SetView(Math.Atan2(_outX, -_outY) * 180.0 / Math.PI + 180.0, 24)
        Else
            SetView(ViewBaseAngle() - 55, 26)
        End If
    End Sub

    Private Sub SetView(yawDeg As Double, pitchDeg As Double)
        _yaw = yawDeg
        _pitch = Math.Max(-88.0, Math.Min(88.0, pitchDeg))
        ApplyCamera()
    End Sub

    Private Sub ApplyCamera()
        Const D2R As Double = Math.PI / 180.0
        Dim cp As Double = Math.Cos(_pitch * D2R), sp As Double = Math.Sin(_pitch * D2R)
        Dim cy As Double = Math.Cos(_yaw * D2R), sy As Double = Math.Sin(_yaw * D2R)
        Dim eye As New Point3D(_target.X + _dist * cp * sy, _target.Y + _dist * sp, _target.Z + _dist * cp * cy)
        ' NaN/无穷相机参数会崩渲染线程且无法捕获：参数无效时放弃本次更新（保持上一个有效视角）
        If Not IsPtFin(eye) OrElse Not IsPtFin(_target) OrElse
           Double.IsNaN(_dist) OrElse Double.IsInfinity(_dist) Then Return
        _cam.FieldOfView = 42
        _cam.Position = eye
        _cam.LookDirection = _target - eye
        _cam.UpDirection = New Vector3D(0, 1, 0)
        _cam.NearPlaneDistance = 0.01
        _cam.FarPlaneDistance = 200
    End Sub

    ' ===== 交互 =====

    Private Sub OnLeftDown(sender As Object, e As MouseButtonEventArgs)
        Try
            ' 双击左上角坡号标签区域：隐藏/再次显示标签（与工具栏「坡号」复选框联动）
            If e.ClickCount = 2 AndAlso IsPointInLabel(e.GetPosition(_host)) Then
                _showLabel = Not _showLabel
                If _chkLabel IsNot Nothing Then _chkLabel.IsChecked = _showLabel
                UpdateOverlay()
                Return
            End If
            _drag = True
            _lastPos = e.GetPosition(_host)
            SetTerrainVisible(False)
            _host.CaptureMouse()
            e.Handled = True
        Catch
        End Try
    End Sub

    ''' <summary>鼠标点（host 坐标）是否落在左上角坡号标签范围内。
    ''' 标签隐藏后布局尺寸归零，用最后一次可见时缓存的位置（双击原位置可重新显示）。</summary>
    Private _labelRect As Rect = Rect.Empty

    Private Function IsPointInLabel(p As Point) As Boolean
        If _labelBox.Visibility = Visibility.Visible AndAlso _labelBox.ActualWidth >= 1 Then
            Dim loc As Point = _labelBox.TransformToVisual(_host).Transform(New Point(0, 0))
            _labelRect = New Rect(loc.X - 4, loc.Y - 4, _labelBox.ActualWidth + 8, _labelBox.ActualHeight + 8)
        End If
        If _labelRect.IsEmpty OrElse _labelRect.Width < 1 Then Return False
        Return _labelRect.Contains(p)
    End Function

    Private Sub OnLeftUp(sender As Object, e As MouseButtonEventArgs)
        Try
            _drag = False
            SetTerrainVisible(True)
            _host.ReleaseMouseCapture()
            e.Handled = True
        Catch
        End Try
    End Sub

    Private Sub OnRightDown(sender As Object, e As MouseButtonEventArgs)
        Try
            _panning = True
            _lastPos = e.GetPosition(_host)
            SetTerrainVisible(False)
            _host.CaptureMouse()
            e.Handled = True
        Catch
        End Try
    End Sub

    Private Sub OnRightUp(sender As Object, e As MouseButtonEventArgs)
        Try
            _panning = False
            SetTerrainVisible(True)
            _host.ReleaseMouseCapture()
            e.Handled = True
        Catch
        End Try
    End Sub

    Private Sub OnMouseMove(sender As Object, e As MouseEventArgs)
        Try
            Dim p As Point = e.GetPosition(_host)
            If Not (_drag OrElse _panning) Then
                _lastMouse = p
                UpdateHover(p)
                Return
            End If
            HideHover()
            Dim dx As Double = p.X - _lastPos.X
            Dim dy As Double = p.Y - _lastPos.Y
            _lastPos = p
            If _drag Then
                _yaw -= dx * 0.35
                _pitch = Math.Max(-88.0, Math.Min(88.0, _pitch + dy * 0.3))
                ApplyCamera()
            Else
                ' 沿相机右/上方向平移目标点，保持视距
                Dim look As Vector3D = _cam.LookDirection
                If Not IsVecFin(look) OrElse look.LengthSquared < 1.0E-12 Then Return
                look.Normalize()
                Dim right As Vector3D = Vector3D.CrossProduct(look, New Vector3D(0, 1, 0))
                If right.LengthSquared < 1.0E-12 Then right = New Vector3D(1, 0, 0)
                right.Normalize()
                Dim up As Vector3D = Vector3D.CrossProduct(right, look)
                up.Normalize()
                Dim k As Double = _dist * 0.0016
                _target = _target - right * (dx * k) + up * (dy * k)
                ApplyCamera()
            End If
        Catch
        End Try
    End Sub

    Private Sub OnWheel(sender As Object, e As MouseWheelEventArgs)
        Try
            _dist *= Math.Pow(0.88, e.Delta / 120.0)
            _dist = Math.Max(0.6, Math.Min(30.0, _dist))
            ApplyCamera()
            If _lastMouse.X >= 0 Then UpdateHover(_lastMouse)   ' 缩放后按当前视角刷新探针吸附
            e.Handled = True
        Catch
        End Try
    End Sub

    Private Sub OnHostMouseLeave(sender As Object, e As MouseEventArgs)
        Try
            _lastMouse = New Point(-1, -1)
            HideHover()
        Catch
        End Try
    End Sub

    ' ===== 桩号探针：鼠标靠近设计线（坡顶线）→ 红点 + K 桩号 + 右下角二维剖面 =====

    ''' <summary>探针吸附阈值（屏幕像素）：只在三维视图里设计纵线这么近才激活。</summary>
    Private Const HOVER_PX As Double = 16.0

    ''' <summary>CAD 世界坐标 → 视口屏幕像素坐标；点在相机后方或远在视锥外时返回 Nothing。</summary>
    Private Function WorldToScreen(x As Double, y As Double, z As Double) As Point?
        Dim r As Double = If(_radius > 1.0E-9, _radius, 1.0)
        Dim p As New Point3D((x - _center.X) / r, (z - _center.Z) / r, -(y - _center.Y) / r)
        Dim look As Vector3D = _cam.LookDirection
        look.Normalize()
        Dim right As Vector3D = Vector3D.CrossProduct(look, _cam.UpDirection)
        If right.LengthSquared < 1.0E-12 Then Return Nothing
        right.Normalize()
        Dim up As Vector3D = Vector3D.CrossProduct(right, look)
        Dim rel As Vector3D = p - _cam.Position
        Dim zc As Double = Vector3D.DotProduct(rel, look)
        If zc < Math.Max(0.01, _cam.NearPlaneDistance) Then Return Nothing
        Dim xc As Double = Vector3D.DotProduct(rel, right)
        Dim yc As Double = Vector3D.DotProduct(rel, up)
        ' WPF PerspectiveCamera.FieldOfView 是水平视场角；垂直方向按视口宽高比换算
        Dim e As Double = 1.0 / Math.Tan(_cam.FieldOfView * Math.PI / 360.0)
        Dim aspect As Double = Math.Max(0.1, _host.ActualWidth / Math.Max(1.0, _host.ActualHeight))
        Dim ndcX As Double = xc * e / zc
        Dim ndcY As Double = yc * e * aspect / zc
        If ndcX < -1.2 OrElse ndcX > 1.2 OrElse ndcY < -1.2 OrElse ndcY > 1.2 Then Return Nothing
        Dim w As Double = Math.Max(1.0, _host.ActualWidth)
        Dim h As Double = Math.Max(1.0, _host.ActualHeight)
        Return New Point((ndcX + 1.0) * 0.5 * w, (1.0 - ndcY) * 0.5 * h)
    End Function

    ''' <summary>
    ''' 桩号跟随：把鼠标吸附到三维视图里的**设计纵线**——每条断面在设计纵线上的设计点（pf.X/Y/DesignZ）连起来就是纵线，
    ''' 只在纵线 HOVER_PX 像素范围内才激活，命中则显示红点 + K 桩号 + 右下角二维剖面。
    ''' 坡面/马道/坡口上不触发（老版口径），避免鼠标在坡面上随便一动就换断面。
    ''' </summary>
    Private Sub UpdateHover(p As Point)
        If _data.Profiles.Count = 0 Then HideHover() : Return
        ' 新预览：把鼠标连续投影到设计纵线的桩号折线上，桩号/红点连续跟随；
        ' 二维剖面仍按当前任意桩号懒计算，不再只能吸附到预置的 600 个桩号点。
        If _data.ProfileFactory IsNot Nothing AndAlso _data.Profiles.Count >= 2 Then
            Dim chit As PreviewProfile = FindContinuousProfile(p)
            If chit Is Nothing Then HideHover() : Return
            If StationDuplicated(chit) Then HideHover() : Return
            Dim cdot As Point? = WorldToScreen(chit.X, chit.Y, chit.DesignZ)
            If cdot Is Nothing Then HideHover() : Return
            _hoverCanvas.Visibility = Visibility.Visible
            _hoverDot.Visibility = Visibility.Visible
            _hoverLabel.Visibility = Visibility.Visible
            Canvas.SetLeft(_hoverDot, cdot.Value.X - 4.5)
            Canvas.SetTop(_hoverDot, cdot.Value.Y - 4.5)
            _hoverLabel.Text = StationHelper.FormatStation(CDec(chit.Station))
            Canvas.SetLeft(_hoverLabel, cdot.Value.X - 26.0)
            Canvas.SetTop(_hoverLabel, cdot.Value.Y - 24.0)
            ShowSection2D(chit)
            Return
        End If
        Dim best As Integer = -1
        Dim bestD As Double = HOVER_PX * HOVER_PX
        For i As Integer = 0 To _data.Profiles.Count - 1
            Dim pf As PreviewProfile = _data.Profiles(i)
            If Not InScope(pf.GroupNo) Then Continue For
            If pf.NoProfile Then Continue For
            ' 只吸能画成剖面的断面：端点处退化断面（只有设计点、没有坡面链）一律跳过，免得弹出一张空图
            Dim lazy As Boolean = (pf.Chain IsNot Nothing AndAlso pf.Chain.Count = 0) AndAlso _data.ProfileFactory IsNot Nothing
            If Not lazy AndAlso Not CanProbe(pf) Then Continue For
            Dim scr As Point? = WorldToScreen(pf.X, pf.Y, pf.DesignZ)
            If scr Is Nothing Then Continue For
            Dim dx As Double = scr.Value.X - p.X, dy As Double = scr.Value.Y - p.Y
            Dim d2 As Double = dx * dx + dy * dy
            If d2 < bestD Then bestD = d2 : best = i
        Next
        If best < 0 Then HideHover() : Return

        Dim hit As PreviewProfile = _data.Profiles(best)
        ' 悬停按需计算当前桩号横剖面（不再打开预览时批量计算所有桩号）
        If (hit.Chain Is Nothing OrElse hit.Chain.Count = 0) AndAlso _data.ProfileFactory IsNot Nothing Then
            Dim built As PreviewProfile = Nothing
            Try
                built = _data.ProfileFactory(hit.Station)
            Catch
            End Try
            If built Is Nothing OrElse Not CanProbe(built) Then
                hit.NoProfile = True
                HideHover()
                Return
            End If
            hit.Chain.AddRange(built.Chain)
            hit.Terrain.AddRange(built.Terrain)
            hit.ToeZ = built.ToeZ
            hit.IsFill = built.IsFill
            hit.DirX = built.DirX
            hit.DirY = built.DirY
        End If
        ' 凸点棱线处同一桩号有两条断面（TJ 双终点），桩号在这里是重复的，
        ' 跟随时会在两条之间来回跳，直接不显示；离开该桩号后自然恢复
        If StationDuplicated(hit) Then HideHover() : Return
        Dim dot As Point? = WorldToScreen(hit.X, hit.Y, hit.DesignZ)
        If dot Is Nothing Then HideHover() : Return

        ' 红点与 K 桩号标签
        _hoverCanvas.Visibility = Visibility.Visible
        _hoverDot.Visibility = Visibility.Visible
        _hoverLabel.Visibility = Visibility.Visible
        Canvas.SetLeft(_hoverDot, dot.Value.X - 4.5)
        Canvas.SetTop(_hoverDot, dot.Value.Y - 4.5)
        _hoverLabel.Text = StationHelper.FormatStation(CDec(hit.Station))
        Canvas.SetLeft(_hoverLabel, dot.Value.X - 26.0)
        Canvas.SetTop(_hoverLabel, dot.Value.Y - 24.0)
        ShowSection2D(hit)
    End Sub

    ''' <summary>
    ''' 连续桩号命中：把鼠标投影到相邻桩号骨架点连成的设计纵线折线上，返回任意桩号的懒加载剖面。
    ''' 只有骨架点用于定位，真正的坡面/地形链仍由 ProfileFactory 按需计算。
    ''' </summary>
    Private Function FindContinuousProfile(p As Point) As PreviewProfile
        If _data.ProfileFactory Is Nothing OrElse _data.Profiles.Count < 2 Then Return Nothing
        Dim bestD As Double = HOVER_PX * HOVER_PX
        Dim bestSta As Double = Double.NaN
        Dim bestGno As Integer = 0
        For i As Integer = 1 To _data.Profiles.Count - 1
            Dim a As PreviewProfile = _data.Profiles(i - 1), b As PreviewProfile = _data.Profiles(i)
            Dim ds As Double = b.Station - a.Station
            If ds <= 1.0E-7 Then Continue For
            Dim sa As Point? = WorldToScreen(a.X, a.Y, a.DesignZ)
            Dim sb As Point? = WorldToScreen(b.X, b.Y, b.DesignZ)
            If sa Is Nothing OrElse sb Is Nothing Then Continue For
            Dim ex As Double = sb.Value.X - sa.Value.X, ey As Double = sb.Value.Y - sa.Value.Y
            Dim l2 As Double = ex * ex + ey * ey
            If l2 < 1.0E-9 Then Continue For
            Dim t As Double = ((p.X - sa.Value.X) * ex + (p.Y - sa.Value.Y) * ey) / l2
            t = Math.Max(0.0, Math.Min(1.0, t))
            Dim qx As Double = sa.Value.X + ex * t, qy As Double = sa.Value.Y + ey * t
            Dim d2 As Double = (p.X - qx) ^ 2 + (p.Y - qy) ^ 2
            If d2 >= bestD Then Continue For
            Dim sta As Double = a.Station + ds * t
            Dim gno As Integer = GroupNoAtStation(sta)
            If Not InScope(gno) Then Continue For
            bestD = d2 : bestSta = sta : bestGno = gno
        Next
        If Double.IsNaN(bestSta) Then Return Nothing
        Dim built As PreviewProfile = Nothing
        Try
            built = _data.ProfileFactory(bestSta)
        Catch
        End Try
        If built Is Nothing Then Return Nothing
        built.Station = bestSta
        built.GroupNo = bestGno
        If built.Chain Is Nothing OrElse built.Chain.Count = 0 Then Return Nothing
        Return built
    End Function

    ''' <summary>按边坡段范围求桩号所属边坡编号。</summary>
    Private Function GroupNoAtStation(sta As Double) As Integer
        If _data.Groups.Count > 0 Then
            For Each g As Preview3DGroup In _data.Groups
                If sta >= g.StartStation - 0.05 AndAlso sta <= g.EndStation + 0.05 Then Return g.No
            Next
        End If
        Return 0
    End Function

    Private Sub HideHover()
        _hoverCanvas.Visibility = Visibility.Collapsed
        _secPanel.Visibility = Visibility.Collapsed
    End Sub

    ''' <summary>该断面能不能当探针：坡面链至少两点，且沿偏距方向的跨度不小于 0.5 m。
    ''' 设计纵线起止桩号的端点断面常常只剩设计点（没有放坡侧轮廓），拿它画剖面就是一张空图。</summary>
    Private Shared Function CanProbe(pf As PreviewProfile) As Boolean
        If pf.Chain Is Nothing OrElse pf.Chain.Count < 2 Then Return False
        Dim oMin As Double = Double.MaxValue, oMax As Double = Double.MinValue
        For Each nd As Double() In pf.Chain
            If Double.IsNaN(nd(1)) Then Continue For
            If nd(0) < oMin Then oMin = nd(0)
            If nd(0) > oMax Then oMax = nd(0)
        Next
        Return (oMax - oMin) >= 0.5
    End Function

    ''' <summary>同一坡段内是否存在另一条同桩号断面（差 ≤ 0.02 m）：凸点棱线的 TJ 双终点就属于这种。</summary>
    Private Function StationDuplicated(hit As PreviewProfile) As Boolean
        For Each pf As PreviewProfile In _data.Profiles
            If pf Is hit Then Continue For
            If pf.GroupNo <> hit.GroupNo Then Continue For
            If Math.Abs(pf.Station - hit.Station) > 0.02 Then Continue For
            ' 连续桩号是临时构造的剖面，骨架里同一设计点不算重复；
            ' 只有同一桩号对应两个不同设计点（TJ 双终点）才隐藏探针。
            If Math.Abs(pf.X - hit.X) < 1.0E-4 AndAlso Math.Abs(pf.Y - hit.Y) < 1.0E-4 Then Continue For
            Return True
        Next
        Return False
    End Function

    ''' <summary>右下角绘制当前桩号的二维横断面：坡面轮廓（挖/填分色）+ 原地形线（数模外断线）。
    ''' 左上角：桩号 + 挖方/填方；左下角：设计高程、坡高（交地点与设计高程差值的绝对值，各 1 位小数）。</summary>
    Private Sub ShowSection2D(pf As PreviewProfile)
        Dim W As Double = _secCanvas.Width, H As Double = _secCanvas.Height
        _secCanvas.Children.Clear()

        ' 范围：坡面链 + 地形线（NaN 不计），各留 6% 边距
        Dim oMin As Double = Double.MaxValue, oMax As Double = Double.MinValue
        Dim zMin As Double = Double.MaxValue, zMax As Double = Double.MinValue
        For Each seg As List(Of Double()) In New List(Of List(Of Double())) From {pf.Chain, pf.Terrain}
            For Each pt As Double() In seg
                If Double.IsNaN(pt(1)) Then Continue For
                If pt(0) < oMin Then oMin = pt(0)
                If pt(0) > oMax Then oMax = pt(0)
                If pt(1) < zMin Then zMin = pt(1)
                If pt(1) > zMax Then zMax = pt(1)
            Next
        Next
        If oMin > oMax OrElse zMin > zMax Then HideHover() : Return
        If oMax - oMin < 1.0E-6 Then oMax = oMin + 1.0
        If zMax - zMin < 1.0E-6 Then zMax = zMin + 1.0
        Dim padO As Double = (oMax - oMin) * 0.06, padZ As Double = (zMax - zMin) * 0.08
        oMin -= padO : oMax += padO : zMin -= padZ : zMax += padZ

        ' 绘图区上下各留白：避开左上角桩号文字与左下角高程文字，拉开与曲线的距离
        Const plotTop As Double = 34.0, plotBottomPad As Double = 38.0
        Dim plotBottom As Double = H - plotBottomPad
        ' 横向纵向等比例：面板各自拉伸会把坡率画走样（坡度看着比实际缓），取小的一档再居中
        Dim sy As Double = Math.Min(W / (oMax - oMin), (plotBottom - plotTop) / (zMax - zMin))
        Dim sx As Double = sy
        Dim yTop As Double = plotTop + ((plotBottom - plotTop) - (zMax - zMin) * sy) * 0.5
        oMin -= (W - (oMax - oMin) * sx) * 0.5 / sx

        ' 地形线（灰色；NaN 断成多段）
        Dim cur As New List(Of Point)()
        For Each pt As Double() In pf.Terrain
            If Double.IsNaN(pt(1)) Then
                If cur.Count >= 2 Then AddPolyline(_secCanvas, cur, sx, sy, oMin, zMax, yTop, 1.2, Color.FromRgb(151, 160, 174))
                cur = New List(Of Point)()
            Else
                cur.Add(New Point(pt(0), pt(1)))
            End If
        Next
        If cur.Count >= 2 Then AddPolyline(_secCanvas, cur, sx, sy, oMin, zMax, yTop, 1.2, Color.FromRgb(151, 160, 174))

        ' 坡面节点链（挖浅洋红 / 填浅青加深一档，浅底上看得清；NaN 断成多段）
        Dim chainCol As Color = If(pf.IsFill, Color.FromRgb(74, 142, 170), Color.FromRgb(206, 92, 128))
        Dim pts As New List(Of Point)()
        For Each nd As Double() In pf.Chain
            If Double.IsNaN(nd(1)) Then
                If pts.Count >= 2 Then AddPolyline(_secCanvas, pts, sx, sy, oMin, zMax, yTop, 2.0, chainCol)
                pts = New List(Of Point)()
            Else
                pts.Add(New Point(nd(0), nd(1)))
            End If
        Next
        If pts.Count >= 2 Then AddPolyline(_secCanvas, pts, sx, sy, oMin, zMax, yTop, 2.0, chainCol)

        ' 设计线点（偏距 0）竖直参考虚线：灰色细线（只画绘图区高度）
        Dim x0 As Double = (0.0 - oMin) * sx
        Dim dl As New Line() With {
            .X1 = x0, .Y1 = yTop, .X2 = x0, .Y2 = yTop + (zMax - zMin) * sy,
            .Stroke = New SolidColorBrush(Color.FromRgb(196, 201, 210)),
            .StrokeThickness = 1.0,
            .StrokeDashArray = New DoubleCollection() From {3.0, 3.0}}
        _secCanvas.Children.Add(dl)

        ' 中线设计高程红点（与三维视图探针红点同款）：位于偏距 0（中线）与设计高程的交点
        Dim dot As New Ellipse() With {
            .Width = 9, .Height = 9,
            .Fill = Brushes.Red,
            .Stroke = Brushes.White,
            .StrokeThickness = 1.2}
        Dim dotY As Double = yTop + (zMax - pf.DesignZ) * sy
        Canvas.SetLeft(dot, x0 - 4.5)
        Canvas.SetTop(dot, dotY - 4.5)
        _secCanvas.Children.Add(dot)

        ' 左上角：桩号 + 挖方/填方
        Dim tl As New TextBlock() With {
            .Text = StationHelper.FormatStation(CDec(pf.Station)) & "  " & If(pf.IsFill, "填方", "挖方"),
            .FontSize = 13, .FontWeight = FontWeights.Bold,
            .Foreground = New SolidColorBrush(UI_TEXT)}
        Canvas.SetLeft(tl, 4) : Canvas.SetTop(tl, 2)
        _secCanvas.Children.Add(tl)

        ' 左下角：设计高程、坡高（交地点高程与设计高程差值的绝对值）、坡口高程，各 1 位小数
        Dim toeZ As String = If(Double.IsNaN(pf.ToeZ), "-", pf.ToeZ.ToString("0.0", CultureInfo.InvariantCulture))
        Dim slopeH As String = If(Double.IsNaN(pf.ToeZ), "-", Math.Abs(pf.ToeZ - pf.DesignZ).ToString("0.0", CultureInfo.InvariantCulture))
        Dim bl As New TextBlock() With {
            .Text = "设计高程 " & pf.DesignZ.ToString("0.0", CultureInfo.InvariantCulture) &
                    "    坡高 " & slopeH & "    坡口高程 " & toeZ,
            .FontSize = 12,
            .Foreground = New SolidColorBrush(UI_TEXT)}
        Canvas.SetLeft(bl, 4) : Canvas.SetTop(bl, H - 24)
        _secCanvas.Children.Add(bl)

        _secPanel.Visibility = Visibility.Visible
    End Sub

    ''' <summary>把 (偏距, 高程) 折线按比例映射到画布并添加 Polyline（yTop：绘图区顶部留白，曲线只画在留白之下）。</summary>
    Private Shared Sub AddPolyline(canvas As Canvas, pts As List(Of Point),
                                   sx As Double, sy As Double, oMin As Double, zMax As Double,
                                   yTop As Double, thick As Double, col As Color)
        Dim pl As New Polyline()
        For Each p As Point In pts
            pl.Points.Add(New Point((p.X - oMin) * sx, yTop + (zMax - p.Y) * sy))
        Next
        pl.Stroke = New SolidColorBrush(col)
        pl.StrokeThickness = thick
        pl.StrokeLineJoin = PenLineJoin.Round
        pl.StrokeStartLineCap = PenLineCap.Round
        pl.StrokeEndLineCap = PenLineCap.Round
        canvas.Children.Add(pl)
    End Sub

    ' ===== 分坡切换 =====

    ''' <summary>按边坡编号顺序切换到相邻边坡（d=-1 往前 / +1 往后）：到头不切换，按钮置灰；全部模式下不响应。</summary>
    Private Sub StepGroup(d As Integer)
        If _showAll Then Return
        If _data.Groups.Count = 0 Then Return
        Dim i As Integer = If(_groupIdx < 0, 0, _groupIdx + d)
        If i < 0 OrElse i > _data.Groups.Count - 1 Then Return
        If i = _groupIdx Then Return
        _groupIdx = i
        ' 换了坡就重新取景：按本坡范围归一化 + 从坡口侧看坡面正面
        BuildScene()
        ResetView()
    End Sub

    ''' <summary>全部边坡 ↔ 单个边坡：全部模式下上一坡/下一坡不可用；切回单个模式沿用原来记住的那一段。</summary>
    Private Sub ToggleScope()
        If _data.Groups.Count <= 1 Then Return
        _showAll = Not _showAll
        If Not _showAll AndAlso _groupIdx < 0 Then _groupIdx = 0
        UpdateScopeButton()
        BuildScene()
        ResetView()
    End Sub

    ''' <summary>范围按钮文字/提示随当前模式更新（按钮显示的是"当前状态"）。</summary>
    Private Sub UpdateScopeButton()
        If _btnScope Is Nothing Then Return
        _btnScope.Content = If(_showAll, "显示：全部", "显示：单个")
        ' 只有一段时两种模式看到的是同一份几何，按钮直接置灰，免得点了没反应像"失效"
        Dim many As Boolean = _data.Groups.Count > 1
        _btnScope.IsEnabled = many
        _btnScope.ToolTip = If(Not many, "图上只有一段边坡，无需切换单个/全部",
                               If(_showAll, "当前显示全部边坡，点击切换为单个边坡显示",
                                  "当前只显示一个边坡，点击切换为全部边坡显示"))
    End Sub

    ''' <summary>左上角标记：填方 T+类型编号、挖方 W+类型编号，并给出桩号范围与段序；全部模式显示总段数与总范围。</summary>
    Private Sub UpdateOverlay()
        _labelBox.Visibility = If(_showLabel, Visibility.Visible, Visibility.Collapsed)
        If _data.Groups.Count = 0 Then
            _lblMain.Text = "全部边坡"
            _lblSub.Text = "无边坡段信息（整体显示）"
        ElseIf _showAll Then
            Dim firstGroup As Preview3DGroup = _data.Groups(0)
            Dim lastGroup As Preview3DGroup = _data.Groups(_data.Groups.Count - 1)
            _lblMain.Text = "全部边坡"
            _lblSub.Text = "共 " & _data.Groups.Count & " 段边坡 · " &
                           StationHelper.FormatStation(CDec(Math.Min(firstGroup.StartStation, lastGroup.StartStation))) & " ~ " &
                           StationHelper.FormatStation(CDec(Math.Max(firstGroup.EndStation, lastGroup.EndStation)))
        ElseIf _groupIdx >= 0 AndAlso _groupIdx < _data.Groups.Count Then
            Dim g As Preview3DGroup = _data.Groups(_groupIdx)
            _lblMain.Text = g.Label
            _lblSub.Text = StationHelper.FormatStation(CDec(g.StartStation)) & " ~ " &
                           StationHelper.FormatStation(CDec(g.EndStation)) &
                           If(g.IsFill, " · 填方", " · 挖方")
        Else
            _lblMain.Text = ""
            _lblSub.Text = ""
        End If
        ' 只有"单个边坡"模式、且确有相邻段时，切换按钮才可用
        If _btnPrev IsNot Nothing Then
            Dim oneOnly As Boolean = Not _showAll AndAlso _data.Groups.Count > 0
            _btnPrev.IsEnabled = oneOnly AndAlso _groupIdx > 0
            _btnNext.IsEnabled = oneOnly AndAlso _groupIdx >= 0 AndAlso _groupIdx < _data.Groups.Count - 1
        End If
    End Sub

    ' ===== 工具栏动作（线宽 / 单色 / 导出）=====

    ''' <summary>按倍率步进调整结构线线宽（0.4~4 倍之间），只重建几何，不动相机。</summary>
    Private Sub ChangeLineScale(k As Double)
        Dim v As Double = _lineScale * k
        _lineScale = Math.Max(0.4, Math.Min(4.0, v))
        BuildScene()
    End Sub

    ''' <summary>彩色（挖洋红/填青/设计黄）与单色灰阶之间切换。</summary>
    Private Sub ToggleColor()
        _colored = Not _colored
        If _btnColor IsNot Nothing Then _btnColor.Content = If(_colored, "单色显示", "彩色显示")
        BuildScene()
    End Sub

    ''' <summary>
    ''' 把当前视口（不含工具条/状态条）渲染为 PNG：默认目录=当前图纸所在文件夹，
    ''' 默认文件名「三维边坡图片.png」；按 192 DPI 输出，即屏幕像素的 2 倍，便于插图打印。
    ''' </summary>
    Private Sub ExportPng()
        Dim dlg As New Microsoft.Win32.SaveFileDialog()
        dlg.Title = "导出三维边坡图片"
        dlg.Filter = "PNG 图片 (*.png)|*.png"
        dlg.DefaultExt = "png"
        dlg.AddExtension = True
        dlg.FileName = "三维边坡图片"
        dlg.InitialDirectory = DefaultExportDir()
        If dlg.ShowDialog(Me) <> True Then Return

        Try
            Dim w As Double = Math.Max(320.0, _host.ActualWidth)
            Dim h As Double = Math.Max(240.0, _host.ActualHeight)
            Const DPI As Double = 192.0
            Dim rtb As New RenderTargetBitmap(CInt(Math.Round(w * DPI / 96.0)), CInt(Math.Round(h * DPI / 96.0)),
                                              DPI, DPI, PixelFormats.Pbgra32)
            rtb.Render(_host)
            Dim enc As New PngBitmapEncoder()
            enc.Frames.Add(BitmapFrame.Create(rtb))
            Using fs As New System.IO.FileStream(dlg.FileName, System.IO.FileMode.Create, System.IO.FileAccess.Write)
                enc.Save(fs)
            End Using
            MessageBox.Show(Me, "已导出 PNG 图片：" & vbLf & dlg.FileName, "三维预览边坡",
                            MessageBoxButton.OK, MessageBoxImage.Information)
        Catch ex As Exception
            MessageBox.Show(Me, "导出图片失败：" & ex.Message, "三维预览边坡",
                            MessageBoxButton.OK, MessageBoxImage.Warning)
        End Try
    End Sub

    ''' <summary>默认导出目录：当前图纸所在文件夹（未存盘/取不到时退回「我的文档」）。</summary>
    Private Shared Function DefaultExportDir() As String
        Try
            Dim doc As Object = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument
            If doc IsNot Nothing Then
                Dim fn As String = doc.Database.Filename
                If Not String.IsNullOrEmpty(fn) Then
                    Dim d As String = System.IO.Path.GetDirectoryName(fn)
                    If Not String.IsNullOrEmpty(d) AndAlso System.IO.Directory.Exists(d) Then Return d
                End If
            End If
        Catch
            ' 无 CAD 环境（如单机自检）时忽略，走下面的兜底目录
        End Try
        Return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
    End Function

    Private Sub UpdateStatus(Optional buildMs As Long = -1)
        Dim s As String = "断面 " & _data.SectionCount & " 条 · 三角面 " & SurfaceTris.Count &
                          " · 结构线 " & _data.Lines.Count & " 段 · 线宽 ×" & _lineScale.ToString("0.00") &
                          If(_colored, " · 彩色", " · 单色") &
                          If(_showAll, " · 全部边坡", " · 单个边坡") &
                          If(SurfaceTris.Count > 0, " · 3D面 dt " & SurfaceTris.Count & " 片",
                             " · 无 3D 面（先运行 wf3dface）")
        If Not _showBreaks Then s &= " · 三维线隐藏"
        If Not _showSurface Then s &= " · 坡面隐藏（仅结构线）"
        s &= If(_showTerrain, " · 地形 " & _data.TerrainTris.Count & " 面", " · 地形隐藏")
        If buildMs >= 0 Then s &= " · 建模 " & buildMs & " ms"
        If _accelText <> "" Then s &= " · " & _accelText
        If _status IsNot Nothing Then _status.Text = s
    End Sub

End Class
