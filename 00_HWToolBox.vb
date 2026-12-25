Imports System.Collections.Generic
Imports System.Drawing
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.Windows

''' <summary> 工具箱命令项 </summary>
Public Class ToolCommand
    Public Property Text As String
    Public Property IconKey As String
    Public Property Cmd As String

    Public Sub New(text As String, iconKey As String, cmd As String)
        Me.Text = text
        Me.IconKey = iconKey
        Me.Cmd = cmd
    End Sub
End Class

''' <summary> 工具箱分组 </summary>
Public Class ToolGroup
    Public Property Name As String
    Public Property Commands As New List(Of ToolCommand)

    Public Sub New(name As String)
        Me.Name = name
    End Sub
End Class

''' <summary> 命令行文字标签：换行时按行高逐行居中绘制，让每行间距与单行行高一致，避免默认换行行距过紧 </summary>
Public Class ToolRowLabel
    Inherits Label

    Public Property Lines As List(Of String)
    Public Property LinePitch As Integer = 24

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        If Lines Is Nothing OrElse Lines.Count <= 1 Then
            MyBase.OnPaint(e)
            Return
        End If
        MyBase.OnPaintBackground(e)
        Using fmt As New StringFormat()
            fmt.Alignment = StringAlignment.Near
            fmt.LineAlignment = StringAlignment.Center
            Using br As New SolidBrush(Me.ForeColor)
                For i As Integer = 0 To Lines.Count - 1
                    e.Graphics.DrawString(Lines(i), Me.Font, br, New RectangleF(0, i * LinePitch, Me.Width, LinePitch), fmt)
                Next
            End Using
        End Using
    End Sub
End Class

Public Class SlopeToolPanel
    Inherits UserControl

    Private Const RowHeight As Integer = 24
    Private Const HeaderHeight As Integer = 26
    Private Const IconWidth As Integer = 20

    Private _imgList As ImageList
    Private _scroll As Panel
    Private _tinDot As Label
    Private _stateTimer As Timer
    Private _tip As ToolTip
    Private ReadOnly _textRows As New List(Of KeyValuePair(Of Panel, Label))()
    Private _adjustingLayout As Boolean
    Private _adjustPending As Boolean

    Public Sub New()
        Me.SuspendLayout()

        ' 图标规格：20×20，32位带透明Alpha
        _imgList = New ImageList()
        _imgList.ImageSize = New Size(20, 20)
        _imgList.ColorDepth = ColorDepth.Depth32Bit
        _imgList.Images.Add("group", My.Resources.ico_group)
        _imgList.Images.Add("BSGRD", My.Resources.gpd)
        _imgList.Images.Add("BSDRW", My.Resources.pdd)
        _imgList.Images.Add("ANDRW", My.Resources.anchordraw)
        _imgList.Images.Add("ANSGL", My.Resources.anchorsingle)
        _imgList.Images.Add("ANEDT", My.Resources.anchoredit)
        _imgList.Images.Add("ANBRS", My.Resources.anchorbrush)
        _imgList.Images.Add("MXXLS", My.Resources.xltb)
        _imgList.Images.Add("TNCLR", My.Resources.clrlyr)
        _imgList.Images.Add("TNGRY", My.Resources.graymap)
        _imgList.Images.Add("TNCLP", My.Resources.clipmap)
        _imgList.Images.Add("TNBLD", My.Resources.tinbld)
        _imgList.Images.Add("TNSET", My.Resources.tinpts)
        _imgList.Images.Add("TNSEC", My.Resources.tinsec)
        _imgList.Images.Add("DLELE", My.Resources.hwslope)
        _imgList.Images.Add("DLIMP", My.Resources.impdx)
        _imgList.Images.Add("TNPZ", My.Resources.tinpz)
        _imgList.Images.Add("TNSHW", My.Resources.tinview)
        _imgList.Images.Add("PILAY", My.Resources.hzpz)
        _imgList.Images.Add("PIPLN", My.Resources.expz)
        _imgList.Images.Add("PIPRF", My.Resources.expyd)
        _imgList.Images.Add("PICAL", My.Resources.expjs)
        _imgList.Images.Add("PIDRW", My.Resources.expdraw)
        _imgList.Images.Add("PIIMP", My.Resources.impz)
        _imgList.Images.Add("TUEDT", My.Resources.tncfg)
        _imgList.Images.Add("TUDRW", My.Resources.tndraw)
        _imgList.Images.Add("AWEXP", My.Resources.mgexp)
        _imgList.Images.Add("AWCAL", My.Resources.mgjs)
        _imgList.Images.Add("AWDRW", My.Resources.mgdraw)
        _imgList.Images.Add("RWEXP", My.Resources.getdq)
        _imgList.Images.Add("RWCAL", My.Resources.rwjs)
        _imgList.Images.Add("RWDRW", My.Resources.rwdraw)
        _imgList.Images.Add("RWEDT", My.Resources.rwcfg)
        _imgList.Images.Add("RWPLN", My.Resources.rwpm)
        _imgList.Images.Add("RWXY", My.Resources.rwst)
        _imgList.Images.Add("RWLAY", My.Resources.rwlay)
        _imgList.Images.Add("RWTAB", My.Resources.rwtb)
        _imgList.Images.Add("TTEXP", My.Resources.exptitle)
        _imgList.Images.Add("TTNUM", My.Resources.renum)
        _imgList.Images.Add("MXEXP", My.Resources.getdata)
        _imgList.Images.Add("GCLJS", My.Resources.xltb)

        ' 程序目录 Icons\*.png 按文件名覆盖同名图标：换图标不用重编译，缺文件就沿用内置资源
        LoadFolderIcons()

        _scroll = New Panel()
        _scroll.Dock = DockStyle.Fill
        _scroll.AutoScroll = True
        _scroll.BackColor = Color.White
        Me.Controls.Add(_scroll)
        Me.BackColor = Color.White

        BuildGroupPanels(BuildGroups())
        AddHandler _scroll.Resize, Sub(s, e) AdjustRowHeights()
        AdjustRowHeights()

        _tip = New ToolTip()
        RefreshState()
        _stateTimer = New Timer()
        _stateTimer.Interval = 1000
        AddHandler _stateTimer.Tick, Sub(s, e) RefreshState()
        _stateTimer.Start()

        Me.ResumeLayout(False)
    End Sub

    ''' <summary>
    ''' 程序目录 Icons\ 下的 PNG 按文件名覆盖同名图标（40×40 母版，面板显示 20×20）。
    ''' 换图标只换文件即可，不用重编译；目录不存在或某张图读不出来就沿用内置资源。
    ''' </summary>
    Private Sub LoadFolderIcons()
        Try
            Dim dir As String = IO.Path.Combine(
                IO.Path.GetDirectoryName(Reflection.Assembly.GetExecutingAssembly().Location), "Icons")
            If Not IO.Directory.Exists(dir) Then Return
            For Each f As String In IO.Directory.GetFiles(dir, "*.png")
                Dim key As String = IO.Path.GetFileNameWithoutExtension(f)
                Using img As System.Drawing.Image = System.Drawing.Image.FromFile(f)
                    ' 母版 40×40，按面板的 20×20 高质量缩放，避免 ImageList 自己插值糊掉
                    Dim copy As New Bitmap(IconWidth, IconWidth)
                    Using g As System.Drawing.Graphics = System.Drawing.Graphics.FromImage(copy)
                        g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic
                        g.PixelOffsetMode = Drawing2D.PixelOffsetMode.HighQuality
                        g.DrawImage(img, New Rectangle(0, 0, IconWidth, IconWidth))
                    End Using
                    If _imgList.Images.ContainsKey(key) Then _imgList.Images.RemoveByKey(key)
                    _imgList.Images.Add(key, copy)
                End Using
            Next
        Catch
            ' 图标是可选项，读不出来就不换，不能因此让面板起不来
        End Try
    End Sub

    ' ====== 分组与命令配置：新增命令只在这里加 ======
    Private Function BuildGroups() As List(Of ToolGroup)
        Dim groups As New List(Of ToolGroup)

        Dim gBz As New ToolGroup("边坡绘制")
        gBz.Commands.Add(New ToolCommand("·　标注边坡坡度", "BSGRD", "BSGRD"))
        gBz.Commands.Add(New ToolCommand("·　根据输入坡度、坡高画线", "BSDRW", "BSDRW"))
        gBz.Commands.Add(New ToolCommand("·　选边坡绘制锚杆", "ANDRW", "ANDRW"))
        gBz.Commands.Add(New ToolCommand("·　绘制单根锚杆", "ANSGL", "ANSGL"))
        gBz.Commands.Add(New ToolCommand("·　修改锚杆参数", "ANEDT", "ANEDT"))
        gBz.Commands.Add(New ToolCommand("·　锚杆格式刷", "ANBRS", "ANBRS"))
        gBz.Commands.Add(New ToolCommand("·　读取xlsx文件绘制表格", "MXXLS", "MXXLS"))
        gBz.Commands.Add(New ToolCommand("·　批量加文字遮罩", "TXTMSK", "TXTMSK"))
        gBz.Commands.Add(New ToolCommand("·　坐标标注", "BSXY", "BSXY"))
        gBz.Commands.Add(New ToolCommand("·　工程量速算表", "GCLJS", "GCLJS"))


        groups.Add(gBz)

        ' 文字统一两段式：工序用 ①…⑮ 顺序号（全组只出现一次），辅助命令用「·」，两者都是全角单字，
        ' 后面的名称从同一列起排，面板上文字左边对齐。图标一律用命令名做键（Icons\*.png 可覆盖）。
        Dim gTerrain As New ToolGroup("地形剖切")
        gTerrain.Commands.Add(New ToolCommand("------地形处理------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("·　清理非地形图层", "TNCLR", "TNCLR"))
        gTerrain.Commands.Add(New ToolCommand("·　地形图一键置灰", "TNGRY", "TNGRY"))
        gTerrain.Commands.Add(New ToolCommand("·　地形图裁切", "TNCLP", "TNCLP"))

        gTerrain.Commands.Add(New ToolCommand("------数模构建------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("① 构建地形数模文件", "TNBLD", "TNBLD"))
        gTerrain.Commands.Add(New ToolCommand("② 指定项目数模文件", "TNSET", "TNSET"))
        gTerrain.Commands.Add(New ToolCommand("------平剖一体------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("·　标注平面构造物", "TNOBJ", "TNOBJ"))
        gTerrain.Commands.Add(New ToolCommand("·　切地形剖面图", "TNSEC", "TNSEC"))
        gTerrain.Commands.Add(New ToolCommand("·　标注剖面高程", "TNELE", "TNELE"))
        gTerrain.Commands.Add(New ToolCommand("·　绘制桩号", "BSZH", "BSZH"))

        gTerrain.Commands.Add(New ToolCommand("------放坡设计------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("③ 设置设计纵线设计高程", "DLELE", "DLELE"))
        gTerrain.Commands.Add(New ToolCommand("④ 导入设计纵线文件绘制平面", "DLIMP", "DLIMP"))
        gTerrain.Commands.Add(New ToolCommand("⑤ 导出设计纵线数据到文件", "DLEXP", "DLEXP"))
        gTerrain.Commands.Add(New ToolCommand("⑥ 按填挖分界截断设计纵线", "DLSEP", "DLSEP"))
        gTerrain.Commands.Add(New ToolCommand("·　查看（调整）设计纵线属性", "DLATTR", "DLATTR"))
        gTerrain.Commands.Add(New ToolCommand("⑦ 放坡", "BSRAY", "BSRAY"))
        gTerrain.Commands.Add(New ToolCommand("⑦-2 高级放坡", "BSADV", "BSADV"))
        gTerrain.Commands.Add(New ToolCommand("⑧ 生成边坡3d曲面", "BSFCX", "BSFCX"))
        gTerrain.Commands.Add(New ToolCommand("⑨ 三维边坡预览", "BSVW", "BSVW"))

        gTerrain.Commands.Add(New ToolCommand("⑩ 三维剖切横断面（基于设计线）", "BSSEC", "BSSEC"))
        gTerrain.Commands.Add(New ToolCommand("⑪ 三维剖切横断面（基于设计面）", "BSSFC", "BSSFC"))
        gTerrain.Commands.Add(New ToolCommand("⑫ 指定桩号切横断面（基于设计线）", "BSXS", "BSXS"))
        gTerrain.Commands.Add(New ToolCommand("⑬ 指定桩号切横断面（基于设计面）", "BSXSF", "BSXSF"))
        gTerrain.Commands.Add(New ToolCommand("⑭ 绘制边坡立面图（基于设计线）", "BSELV", "BSELV"))

        gTerrain.Commands.Add(New ToolCommand("·　3D属性查询", "BSINF", "BSINF"))
        gTerrain.Commands.Add(New ToolCommand("⑮ 算边坡工程量", "BSQTY", "BSQTY"))

        gTerrain.Commands.Add(New ToolCommand("------放坡绘图------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("·　计算边坡线马道线", "BERMOFF", "BERMOFF"))
        gTerrain.Commands.Add(New ToolCommand("⑯ 绘制边坡平面布置图", "BSPLN", "BSPLN"))

        gTerrain.Commands.Add(New ToolCommand("------数模小工具------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("·　计算地形表面积", "TNARE", "TNARE"))
        gTerrain.Commands.Add(New ToolCommand("·　数模点查高程", "TNPZ", "TNPZ"))
        gTerrain.Commands.Add(New ToolCommand("·　数模两点查坡度", "TNSLP", "TNSLP"))
        gTerrain.Commands.Add(New ToolCommand("·　简易方格网法计算", "TNGRD", "TNGRD"))
        gTerrain.Commands.Add(New ToolCommand("·　数模预览", "TNSHW", "TNSHW"))
        groups.Add(gTerrain)

        Dim gPz As New ToolGroup("桩绘图")
        gPz.Commands.Add(New ToolCommand("① 平面布桩", "PILAY", "PILAY"))
        gPz.Commands.Add(New ToolCommand("② 导出桩平面数据到文件", "PIPLN", "PIPLN"))
        gPz.Commands.Add(New ToolCommand("③ 导出桩纵断面数据到文件", "PIPRF", "PIPRF"))
        gPz.Commands.Add(New ToolCommand("④ 桩纵断面设计计算", "PICAL", "PICAL"))
        gPz.Commands.Add(New ToolCommand("⑤ 绘制桩立面布置图", "PIDRW", "PIDRW"))
        gPz.Commands.Add(New ToolCommand("·　从文件导入桩平面布置", "PIIMP", "PIIMP"))
        groups.Add(gPz)

        Dim gTunnel As New ToolGroup("隧洞绘图")
        gTunnel.Commands.Add(New ToolCommand("① 修改隧洞参数文件", "TUEDT", "TUEDT"))
        gTunnel.Commands.Add(New ToolCommand("② 读取参数文件绘制隧洞断面", "TUDRW", "TUDRW"))
        groups.Add(gTunnel)

        Dim gMg As New ToolGroup("锚杆挡墙绘图")
        gMg.Commands.Add(New ToolCommand("① 导出锚杆挡墙纵断面数据到文件", "AWEXP", "AWEXP"))
        gMg.Commands.Add(New ToolCommand("② 锚杆挡墙纵断面设计计算", "AWCAL", "AWCAL"))
        gMg.Commands.Add(New ToolCommand("③ 绘制锚杆挡墙立面布置图", "AWDRW", "AWDRW"))
        groups.Add(gMg)

        'Dim gHz As New ToolGroup("边坡绘制")
        'gHz.Commands.Add(New ToolCommand("·　根据输入坡度画线", "BSDRW", "BSDRW"))
        'groups.Add(gHz)

        Dim gDq As New ToolGroup("挡墙绘图")
        gDq.Commands.Add(New ToolCommand("------挡墙立面------", "", ""))
        gDq.Commands.Add(New ToolCommand("① 导出挡墙纵断面数据到文件", "RWEXP", "RWEXP"))
        gDq.Commands.Add(New ToolCommand("·　修改挡墙高度列表", "RWEDT", "RWEDT"))
        gDq.Commands.Add(New ToolCommand("② 挡墙纵断面设计计算", "RWCAL", "RWCAL"))
        gDq.Commands.Add(New ToolCommand("③ 从挡墙纵断面文件绘制立面布置图", "RWDRW", "RWDRW"))
        'groups.Add(gDq)

        'Dim gDq2 As New ToolGroup("挡墙绘制2-平面")
        gDq.Commands.Add(New ToolCommand("------挡墙平面------", "", ""))
        gDq.Commands.Add(New ToolCommand("④ 导出挡墙平面中心线到数据文件", "RWPLN", "RWPLN"))
        gDq.Commands.Add(New ToolCommand("⑤ 挡墙平面坐标计算", "RWXY", "RWXY"))
        gDq.Commands.Add(New ToolCommand("⑥ 从挡墙平面文件绘制平面布置图", "RWLAY", "RWLAY"))
        gDq.Commands.Add(New ToolCommand("·　从挡墙平面文件绘制挡墙坐标表", "RWTAB", "RWTAB"))
        groups.Add(gDq)

        Dim gTkth As New ToolGroup("图名图号")


        gTkth.Commands.Add(New ToolCommand("① 标记图框", "HW_TK", "HW_TK"))
        gTkth.Commands.Add(New ToolCommand("·　查看（调整）图框属性", "TKEDT", "TKEDT"))
        gTkth.Commands.Add(New ToolCommand("·　亮显图框", "TKHL", "TKHL"))
        gTkth.Commands.Add(New ToolCommand("·　关闭亮显图框", "TKHLOFF", "TKHLOFF"))
        gTkth.Commands.Add(New ToolCommand("② 标记图名图号", "TMTAG", "TMTAG"))
        gTkth.Commands.Add(New ToolCommand("③ 刷新图框的图名图号属性", "TKRF", "TKRF"))
        gTkth.Commands.Add(New ToolCommand("④ 设置图纸打印顺序", "TKEXP", "TKEXP"))
        gTkth.Commands.Add(New ToolCommand("·　导出图名图号到文件", "TKOUT", "TKOUT"))
        gTkth.Commands.Add(New ToolCommand("·　读图名图号文件更新图纸", "TKUPD", "TKUPD"))
        gTkth.Commands.Add(New ToolCommand("⑤ 一键导出目录", "TKTOC", "TKTOC"))
        gTkth.Commands.Add(New ToolCommand("·　读图名图号文件生成目录", "TKML", "TKML"))
        gTkth.Commands.Add(New ToolCommand("⑥ 一键打印PDF", "TKPDF", "TKPDF"))

        gTkth.Commands.Add(New ToolCommand("·　一键导出图号图名到文件（旧）", "TTEXP", "TTEXP"))
        gTkth.Commands.Add(New ToolCommand("·　读文件批量修改图号（旧）", "TTNUM", "TTNUM"))

        groups.Add(gTkth)


        Dim gHp As New ToolGroup("滑坡计算")
        gHp.Commands.Add(New ToolCommand("·　导出滑坡剖面数据到文件", "MXEXP", "MXEXP"))
        gHp.Commands.Add(New ToolCommand("·　滑坡计算程序", "HPJS", "HPJS"))
        groups.Add(gHp)

        Return groups
    End Function
    ' ===============================================

    Private Sub BuildGroupPanels(groups As List(Of ToolGroup))
        ' Dock=Top 后添加的排在上方，故倒序加入以保持配置顺序
        For i As Integer = groups.Count - 1 To 0 Step -1
            Dim grp As ToolGroup = groups(i)

            Dim groupPanel As New Panel()
            groupPanel.Dock = DockStyle.Top
            groupPanel.BackColor = Color.White

            ' 命令行区域
            Dim body As New Panel()
            body.Dock = DockStyle.Top
            body.BackColor = Color.White
            body.Height = grp.Commands.Count * RowHeight
            body.Tag = grp.Name

            ' 命令行（倒序加入，保证首项在最上面）：左侧固定图标位 + 右侧文字
            For j As Integer = grp.Commands.Count - 1 To 0 Step -1
                Dim cmd As ToolCommand = grp.Commands(j)

                ' Cmd 为空的是分隔标题行：只显示文字，不可执行
                If String.IsNullOrEmpty(cmd.Cmd) Then
                    body.Controls.Add(NewSeparatorRow(cmd.Text))
                    Continue For
                End If

                Dim row As New Panel()
                row.Dock = DockStyle.Top
                row.Height = RowHeight
                row.BackColor = Color.White
                row.Tag = cmd.Cmd

                Dim ico As New Label()
                ico.Dock = DockStyle.Left
                ico.Width = IconWidth
                ico.Image = If(_imgList.Images.ContainsKey(cmd.IconKey), _imgList.Images(cmd.IconKey), Nothing)
                ico.ImageAlign = ContentAlignment.MiddleCenter
                ico.BackColor = Color.Transparent

                Dim txt As New ToolRowLabel()
                txt.Dock = DockStyle.Fill
                txt.LinePitch = RowHeight
                txt.Text = $"{cmd.Text} ({cmd.Cmd})"
                txt.TextAlign = ContentAlignment.MiddleLeft
                txt.BackColor = Color.Transparent
                _textRows.Add(New KeyValuePair(Of Panel, Label)(row, txt))

                row.Controls.Add(txt)
                row.Controls.Add(ico)

                AddHandler row.Click, AddressOf Row_Click
                AddHandler ico.Click, AddressOf Row_Click
                AddHandler txt.Click, AddressOf Row_Click
                AddHandler row.MouseEnter, AddressOf Row_MouseEnter
                AddHandler ico.MouseEnter, AddressOf Row_MouseEnter
                AddHandler txt.MouseEnter, AddressOf Row_MouseEnter
                AddHandler row.MouseLeave, AddressOf Row_MouseLeave
                AddHandler ico.MouseLeave, AddressOf Row_MouseLeave
                AddHandler txt.MouseLeave, AddressOf Row_MouseLeave

                body.Controls.Add(row)
            Next

            ' 分组标题栏（灰色条，点击折叠/展开）
            Dim header As New Button()
            header.Dock = DockStyle.Top
            header.Height = HeaderHeight
            header.FlatStyle = FlatStyle.Flat
            header.FlatAppearance.BorderSize = 0
            header.BackColor = Color.FromArgb(220, 220, 220)
            header.TextAlign = ContentAlignment.MiddleLeft
            header.Font = New System.Drawing.Font("微软雅黑", 9.0F, FontStyle.Bold)
            header.Padding = New Padding(6, 0, 0, 0)
            header.Text = "▼ " & grp.Name
            header.Tag = body
            AddHandler header.Click, AddressOf Header_Click

            ' 地形剖切分组：标题右侧状态圆点（绿=内存已有数模，灰=未指定）
            If grp.Name = "地形剖切" Then
                _tinDot = New Label()
                _tinDot.Dock = DockStyle.Right
                _tinDot.Width = 12
                _tinDot.BackColor = Color.FromArgb(180, 180, 180)
                _tinDot.Margin = New Padding(0, 0, 8, 0)
                header.Controls.Add(_tinDot)
            End If

            groupPanel.Controls.Add(body)
            groupPanel.Controls.Add(header)
            groupPanel.Tag = body
            groupPanel.Height = HeaderHeight + body.Height

            _scroll.Controls.Add(groupPanel)
        Next
    End Sub

    ''' <summary>分组内的分隔标题行：灰底、居中灰字，不绑定点击（Cmd 为空的命令项用它占一行）。</summary>
    Private Shared Function NewSeparatorRow(text As String) As Panel
        Dim row As New Panel()
        row.Dock = DockStyle.Top
        row.Height = RowHeight
        row.BackColor = Color.FromArgb(240, 240, 240)
        Dim lbl As New Label()
        lbl.Dock = DockStyle.Fill
        lbl.Text = text
        lbl.TextAlign = ContentAlignment.MiddleCenter
        lbl.ForeColor = Color.FromArgb(110, 110, 110)
        lbl.Font = New System.Drawing.Font("微软雅黑", 8.5F, FontStyle.Bold)
        lbl.BackColor = Color.Transparent
        lbl.AutoEllipsis = True
        row.Controls.Add(lbl)
        Return row
    End Function

    ''' <summary>刷新地形组状态圆点：绿=内存已有数模，灰=未指定；悬停提示绑定路径。</summary>
    Public Sub RefreshState()
        If _tinDot Is Nothing Then Return
        Dim loaded As Boolean = TinModelManager.IsLoaded
        _tinDot.BackColor = If(loaded, Color.FromArgb(76, 175, 80), Color.FromArgb(180, 180, 180))
        If _tip IsNot Nothing Then
            _tip.SetToolTip(_tinDot, If(loaded, "已加载数模：" & TinModelManager.BoundPath, "未指定数模（运行 tinset 指定）"))
        End If
    End Sub

    ''' <summary>
    ''' 按 GDI+ 实际排版口径把文字拆成显示行：中文逐字可断，连续英文/数字/括号保持整体，优先在空格处换行。
    ''' </summary>
    Private Shared Function WrapText(g As Graphics, text As String, font As System.Drawing.Font, maxW As Single, lineH As Single) As List(Of String)
        Dim tokens As New List(Of String)()
        Dim word As New System.Text.StringBuilder()
        For Each ch As Char In text
            If ch >= "!"c AndAlso ch <= "~"c Then
                word.Append(ch)
            Else
                If word.Length > 0 Then
                    tokens.Add(word.ToString())
                    word.Clear()
                End If
                tokens.Add(ch.ToString())
            End If
        Next
        If word.Length > 0 Then tokens.Add(word.ToString())

        Dim lines As New List(Of String)()
        Dim cur As String = String.Empty
        For Each tk As String In tokens
            Dim cand As String = cur & tk
            If cur.Length = 0 OrElse g.MeasureString(cand.TrimEnd(), font, maxW).Height < lineH * 1.5F Then
                cur = cand
            Else
                lines.Add(cur.TrimEnd())
                cur = If(tk = " ", String.Empty, tk)
            End If
        Next
        If cur.TrimEnd().Length > 0 Then lines.Add(cur.TrimEnd())
        Return lines
    End Function

    ''' <summary>
    ''' 按面板当前宽度重排命令行的行高：单行固定为 RowHeight，文字换行成几行就取几倍（仅影响换行的命令），
    ''' 分隔标题行保持 RowHeight 不变，避免窄面板时换行文字被裁切。
    ''' </summary>
    Private Sub AdjustRowHeights()
        If _scroll Is Nothing OrElse _textRows.Count = 0 Then Return
        ' 调整行高时可能触发滚动条显隐、再次引发 Resize，记下待重算标记，本轮结束后再按新宽度算一次
        If _adjustingLayout Then
            _adjustPending = True
            Return
        End If
        _adjustingLayout = True
        Me.SuspendLayout()
        Try
            Do
                _adjustPending = False
                _scroll.PerformLayout()
                ' Label 默认 UseCompatibleTextRendering=True，内部用 GDI+ DrawString 绘制；
                ' 先按同一口径把文字拆成各行，行高按 24×行数，绘制时每行在各自 24px 行高带内居中，行距与单行一致
                Using g As Graphics = Graphics.FromHwnd(IntPtr.Zero)
                    Dim font As System.Drawing.Font = _textRows(0).Value.Font
                    Dim lineH As Single = g.MeasureString("测", font, 10000).Height
                    For Each kv As KeyValuePair(Of Panel, Label) In _textRows
                        ' 直接用文字标签自身的实际宽度测量，不再自行扣滚动条/边距
                        Dim textW As Integer = kv.Value.ClientSize.Width
                        If textW < 20 Then textW = Math.Max(40, _scroll.ClientSize.Width - IconWidth)
                        Dim lines As List(Of String) = WrapText(g, kv.Value.Text, kv.Value.Font, CSng(textW), lineH)
                        Dim h As Integer = RowHeight * Math.Max(1, lines.Count)
                        Dim lbl As ToolRowLabel = TryCast(kv.Value, ToolRowLabel)
                        If lbl IsNot Nothing Then
                            lbl.Lines = lines
                            lbl.Invalidate()
                        End If
                        If kv.Key.Height <> h Then kv.Key.Height = h
                    Next
                End Using
                For Each c As Control In _scroll.Controls
                    Dim groupPanel As Panel = TryCast(c, Panel)
                    If groupPanel Is Nothing Then Continue For
                    Dim body As Panel = TryCast(groupPanel.Tag, Panel)
                    If body Is Nothing Then Continue For
                    Dim bodyH As Integer = 0
                    For Each rowCtrl As Control In body.Controls
                        bodyH += rowCtrl.Height
                    Next
                    If body.Height <> bodyH Then body.Height = bodyH
                    Dim wantH As Integer = If(body.Visible, HeaderHeight + body.Height, HeaderHeight)
                    If groupPanel.Height <> wantH Then groupPanel.Height = wantH
                Next
            Loop While _adjustPending
        Finally
            _adjustingLayout = False
            Me.ResumeLayout()
        End Try
    End Sub

    Private Sub Header_Click(sender As Object, e As EventArgs)
        Dim header As Button = CType(sender, Button)
        Dim body As Panel = CType(header.Tag, Panel)
        Dim groupPanel As Panel = body.Parent

        body.Visible = Not body.Visible
        header.Text = If(body.Visible, "▼ ", "▶ ") & body.Tag.ToString()
        groupPanel.Height = If(body.Visible, HeaderHeight + body.Height, HeaderHeight)
    End Sub

    ' 事件可能来自图标/文字子控件，统一回溯到所在行 Panel
    Private Function GetRow(c As Control) As Panel
        Return If(TypeOf c Is Panel, c, c.Parent)
    End Function

    Private Sub Row_MouseEnter(sender As Object, e As EventArgs)
        GetRow(CType(sender, Control)).BackColor = Color.FromArgb(229, 243, 255)
    End Sub

    Private Sub Row_MouseLeave(sender As Object, e As EventArgs)
        GetRow(CType(sender, Control)).BackColor = Color.White
    End Sub

    Private Sub Row_Click(sender As Object, e As EventArgs)
        Dim row As Panel = GetRow(CType(sender, Control))
        Dim cmdName As String = row.Tag.ToString()

        ' 通用取活动文档（中望/AutoCAD 托管 API 均提供 DocumentManager.MdiActiveDocument）
        Dim doc As Document = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then
            MessageBox.Show("请先打开图纸！")
            Return
        End If

        If String.Equals(cmdName, "TXTMSK", StringComparison.OrdinalIgnoreCase) Then
            Command_TextMask.CaptureImpliedSelection(doc)
        End If
        doc.SendStringToExecute($"{cmdName} ", True, False, True)
    End Sub

End Class

Public Class SlopeToolBoxManager
    Private Shared _paletteSet As PaletteSet = Nothing
    Private Shared _panelCtrl As SlopeToolPanel = Nothing
    Private Shared ReadOnly _paletteGuid As New Guid("6F88B690-7824-4B22-9235-788C62778888")

    Private Shared Sub CreatePalette()
        _paletteSet = New PaletteSet("寒武岩土工具箱", _paletteGuid)
        _panelCtrl = New SlopeToolPanel()
        _paletteSet.Add("寒武岩土工具箱", _panelCtrl)
        _paletteSet.Size = New Size(240, 450)
        _paletteSet.Dock = DockSides.Left
    End Sub

    <CommandMethod("MXTOL")>
    Public Sub ToggleSlopeToolBox()
        If _paletteSet Is Nothing Then CreatePalette()
        _paletteSet.Visible = Not _paletteSet.Visible
    End Sub

    ''' <summary>启动后自动弹出工具箱面板（在 CAD 空闲事件中调用）。</summary>
    Public Shared Sub ShowOnStartup()
        Try
            If _paletteSet Is Nothing Then CreatePalette()
            _paletteSet.Visible = True
        Catch ex As System.Exception
            System.Diagnostics.Debug.WriteLine("面板自动加载失败: " & ex.Message)
        End Try
    End Sub
End Class
