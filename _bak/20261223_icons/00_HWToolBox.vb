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

    Public Sub New()
        Me.SuspendLayout()

        ' 图标规格：20×20，32位带透明Alpha
        _imgList = New ImageList()
        _imgList.ImageSize = New Size(20, 20)
        _imgList.ColorDepth = ColorDepth.Depth32Bit
        _imgList.Images.Add("group", My.Resources.ico_group)
        _imgList.Images.Add("gpd", My.Resources.gpd)
        _imgList.Images.Add("pdd", My.Resources.pdd)
        _imgList.Images.Add("hzpz", My.Resources.hzpz)
        _imgList.Images.Add("expz", My.Resources.expz)
        _imgList.Images.Add("impz", My.Resources.impz)
        _imgList.Images.Add("expyd", My.Resources.expyd)
        _imgList.Images.Add("expjs", My.Resources.expjs)
        _imgList.Images.Add("expdraw", My.Resources.expdraw)
        _imgList.Images.Add("mgexp", My.Resources.mgexp)
        _imgList.Images.Add("mgjs", My.Resources.mgjs)
        _imgList.Images.Add("mgdraw", My.Resources.mgdraw)
        _imgList.Images.Add("getdq", My.Resources.getdq)
        _imgList.Images.Add("rwjs", My.Resources.rwjs)
        _imgList.Images.Add("rwcfg", My.Resources.rwcfg)
        _imgList.Images.Add("rwdraw", My.Resources.rwdraw)
        _imgList.Images.Add("rwpm", My.Resources.rwpm)
        _imgList.Images.Add("rwst", My.Resources.rwst)
        _imgList.Images.Add("rwlay", My.Resources.rwlay)
        _imgList.Images.Add("renum", My.Resources.renum)
        _imgList.Images.Add("getdata", My.Resources.getdata)
        _imgList.Images.Add("exptitle", My.Resources.exptitle)
        _imgList.Images.Add("anchordraw", My.Resources.anchordraw)
        _imgList.Images.Add("anchorsingle", My.Resources.anchorsingle)
        _imgList.Images.Add("anchoredit", My.Resources.anchoredit)
        _imgList.Images.Add("anchorbrush", My.Resources.anchorbrush)
        _imgList.Images.Add("xltb", My.Resources.xltb)
        _imgList.Images.Add("rwtb", My.Resources.rwtb)
        _imgList.Images.Add("graymap", My.Resources.graymap)
        _imgList.Images.Add("tinpts", My.Resources.tinpts)
        ' 以下为去重后各命令独立图标（不再复用 rwcfg / mgdraw / graymap / getdata 等既有资源）
        _imgList.Images.Add("clrlyr", My.Resources.clrlyr)
        _imgList.Images.Add("clipmap", My.Resources.clipmap)
        _imgList.Images.Add("tinbld", My.Resources.tinbld)
        _imgList.Images.Add("hsec", My.Resources.hsec)
        _imgList.Images.Add("wfpsw", My.Resources.wfpsw)
        _imgList.Images.Add("tinsec", My.Resources.tinsec)
        _imgList.Images.Add("tinview", My.Resources.tinview)
        _imgList.Images.Add("tndraw", My.Resources.tndraw)
        _imgList.Images.Add("tinpz", My.Resources.tinpz)

        _imgList.Images.Add("hwslope", My.Resources.hwslope)
        _imgList.Images.Add("impdx", My.Resources.impdx)
        _imgList.Images.Add("tncfg", My.Resources.tncfg)
        _imgList.Images.Add("wfp3d", My.Resources.wfp3d)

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
        gBz.Commands.Add(New ToolCommand("标注边坡坡度", "gpd", "BSGRD"))
        gBz.Commands.Add(New ToolCommand("根据输入坡度、坡高画线", "pdd", "BSDRW"))
        gBz.Commands.Add(New ToolCommand("选边坡绘制锚杆", "anchordraw", "ANDRW"))
        gBz.Commands.Add(New ToolCommand("绘制单根锚杆", "anchorsingle", "ANSGL"))
        gBz.Commands.Add(New ToolCommand("修改锚杆参数", "anchoredit", "ANEDT"))
        gBz.Commands.Add(New ToolCommand("锚杆格式刷", "anchorbrush", "ANBRS"))
        gBz.Commands.Add(New ToolCommand("读取xlsx文件绘制表格", "xltb", "MXXLS"))

        groups.Add(gBz)

        ' 文字统一两段式：工序用 ①…⑮ 顺序号（全组只出现一次），辅助命令用「·」，两者都是全角单字，
        ' 后面的名称从同一列起排，面板上文字左边对齐。图标一律用命令名做键（Icons\*.png 可覆盖）。
        Dim gTerrain As New ToolGroup("地形剖切")
        gTerrain.Commands.Add(New ToolCommand("------地形处理------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("· 清理非地形图层", "clrlyr", "TNCLR"))
        gTerrain.Commands.Add(New ToolCommand("· 地形图一键置灰", "graymap", "TNGRY"))
        gTerrain.Commands.Add(New ToolCommand("· 地形图裁切", "clipmap", "TNCLP"))

        gTerrain.Commands.Add(New ToolCommand("------数模------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("① 构建地形数模文件", "tinbld", "TNBLD"))
        gTerrain.Commands.Add(New ToolCommand("② 指定项目数模文件", "tinpts", "TNSET"))
        gTerrain.Commands.Add(New ToolCommand("· 标注平面构造物", "wfobj", "TNOBJ"))
        gTerrain.Commands.Add(New ToolCommand("· 切剖面图", "tinsec", "TNSEC"))
        gTerrain.Commands.Add(New ToolCommand("· 标注剖面高程", "tinelev", "TNELE"))

        gTerrain.Commands.Add(New ToolCommand("------放坡设计------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("③ 设置设计纵线设计高程", "hwslope", "DLELE"))
        gTerrain.Commands.Add(New ToolCommand("④ 导入设计纵线文件绘制平面", "impdx", "DLIMP"))
        gTerrain.Commands.Add(New ToolCommand("⑤ 导出设计纵线数据到文件", "expdx", "DLEXP"))
        gTerrain.Commands.Add(New ToolCommand("⑥ 按填挖分界截断设计纵线", "splitdx", "DLSEP"))
        gTerrain.Commands.Add(New ToolCommand("⑦ 放坡", "wftrimray3", "BSRAY"))
        gTerrain.Commands.Add(New ToolCommand("⑦-2 高级放坡", "bsadv", "BSADV"))
        gTerrain.Commands.Add(New ToolCommand("⑧ 生成边坡3d曲面", "wf3dface", "BSFCX"))
        gTerrain.Commands.Add(New ToolCommand("⑨ 三维边坡预览", "wfpplantrim3d", "BSVW"))

        gTerrain.Commands.Add(New ToolCommand("⑩ 三维剖切横断面（基于设计线）", "hwsec", "BSSEC"))
        gTerrain.Commands.Add(New ToolCommand("⑪ 三维剖切横断面（基于设计面）", "hwsecf", "BSSFC"))
        gTerrain.Commands.Add(New ToolCommand("⑫ 指定桩号切横断面（基于设计线）", "wftrimraysec", "BSXS"))
        gTerrain.Commands.Add(New ToolCommand("⑬ 指定桩号切横断面（基于设计面）", "hwsecf", "BSXSF"))
        gTerrain.Commands.Add(New ToolCommand("⑭ 绘制边坡立面图（基于设计线）", "wfpplanelev", "BSELV"))

        gTerrain.Commands.Add(New ToolCommand("· 3D属性查询", "wf3dfaceinfo", "BSINF"))
        gTerrain.Commands.Add(New ToolCommand("⑮ 算边坡工程量", "wfqty", "BSQTY"))

        gTerrain.Commands.Add(New ToolCommand("------放坡绘图------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("· 计算边坡线马道线", "wfberm2d", "BERMOFF"))
        gTerrain.Commands.Add(New ToolCommand("⑯ 绘制边坡平面布置图", "wfplan", "BSPLN"))

        gTerrain.Commands.Add(New ToolCommand("------数模独立工具------", "", ""))
        gTerrain.Commands.Add(New ToolCommand("· 计算地形表面积", "hwtsa", "TNARE"))
        gTerrain.Commands.Add(New ToolCommand("· 数模点查高程", "tinpz", "TNPZ"))
        gTerrain.Commands.Add(New ToolCommand("· 数模两点查坡度", "tinslp", "TNSLP"))
        gTerrain.Commands.Add(New ToolCommand("· 简易方格网法计算", "hwgef", "TNGRD"))
        gTerrain.Commands.Add(New ToolCommand("· 数模预览", "tinview", "TNSHW"))
        groups.Add(gTerrain)

        Dim gPz As New ToolGroup("桩绘图")
        gPz.Commands.Add(New ToolCommand("① 平面布桩", "hzpz", "PILAY"))
        gPz.Commands.Add(New ToolCommand("② 导出桩平面数据到文件", "expz", "PIPLN"))
        gPz.Commands.Add(New ToolCommand("③ 导出桩纵断面数据到文件", "expyd", "PIPRF"))
        gPz.Commands.Add(New ToolCommand("④ 桩纵断面设计计算", "expjs", "PICAL"))
        gPz.Commands.Add(New ToolCommand("⑤ 绘制桩立面布置图", "expdraw", "PIDRW"))
        gPz.Commands.Add(New ToolCommand("  从文件导入桩平面布置", "impz", "PIIMP"))
        groups.Add(gPz)

        Dim gTunnel As New ToolGroup("隧洞绘图")
        gTunnel.Commands.Add(New ToolCommand("① 修改隧洞参数文件", "tncfg", "TUEDT"))
        gTunnel.Commands.Add(New ToolCommand("② 读取参数文件绘制隧洞断面", "tndraw", "TUDRW"))
        groups.Add(gTunnel)

        Dim gMg As New ToolGroup("锚杆挡墙绘图")
        gMg.Commands.Add(New ToolCommand("① 导出锚杆挡墙纵断面数据到文件", "mgexp", "AWEXP"))
        gMg.Commands.Add(New ToolCommand("② 锚杆挡墙纵断面设计计算", "mgjs", "AWCAL"))
        gMg.Commands.Add(New ToolCommand("③ 绘制锚杆挡墙立面布置图", "mgdraw", "AWDRW"))
        groups.Add(gMg)

        'Dim gHz As New ToolGroup("边坡绘制")
        'gHz.Commands.Add(New ToolCommand("根据输入坡度画线", "pdd", "BSDRW"))
        'groups.Add(gHz)

        Dim gDq As New ToolGroup("挡墙绘图")
        gDq.Commands.Add(New ToolCommand("------挡墙立面------", "", ""))
        gDq.Commands.Add(New ToolCommand("① 导出挡墙纵断面数据到文件", "getdq", "RWEXP"))
        gDq.Commands.Add(New ToolCommand("② 挡墙纵断面设计计算", "rwjs", "RWCAL"))
        gDq.Commands.Add(New ToolCommand("③ 绘制挡墙立面布置图", "rwdraw", "RWDRW"))
        gDq.Commands.Add(New ToolCommand("  修改挡墙高度列表", "rwcfg", "RWEDT"))
        'groups.Add(gDq)

        'Dim gDq2 As New ToolGroup("挡墙绘制2-平面")
        gDq.Commands.Add(New ToolCommand("------挡墙平面------", "", ""))
        gDq.Commands.Add(New ToolCommand("④ 导出挡墙平面中心线到数据文件", "rwpm", "RWPLN"))
        gDq.Commands.Add(New ToolCommand("⑤ 挡墙平面坐标计算", "rwst", "RWXY"))
        gDq.Commands.Add(New ToolCommand("⑥ 从挡墙平面文件绘制平面布置图", "rwlay", "RWLAY"))
        gDq.Commands.Add(New ToolCommand("⑦ 从挡墙平面文件绘制挡墙坐标表", "rwtb", "RWTAB"))
        groups.Add(gDq)

        Dim gTkth As New ToolGroup("图框图号")
        gTkth.Commands.Add(New ToolCommand("① 一键导出图号图名到文件", "exptitle", "TTEXP"))
        gTkth.Commands.Add(New ToolCommand("② 读文件批量修改图号", "renum", "TTNUM"))


        gTkth.Commands.Add(New ToolCommand("① 标记图框", "frame", "HW_TK"))
        gTkth.Commands.Add(New ToolCommand("· 查看（调整）图框属性", "tkedt", "TKEDT"))
        gTkth.Commands.Add(New ToolCommand("· 亮显图框", "tkhl", "TKHL"))
        gTkth.Commands.Add(New ToolCommand("· 关闭亮显图框", "tkhloff", "TKHLOFF"))
        gTkth.Commands.Add(New ToolCommand("② 标记图名图号", "tmtext", "TMTAG"))
        gTkth.Commands.Add(New ToolCommand("· 刷新图名图号", "tkrf", "TKRF"))
        gTkth.Commands.Add(New ToolCommand("③ 设置图纸打印顺序", "tkexp", "TKEXP"))
        gTkth.Commands.Add(New ToolCommand("· 导出图名图号到文件", "tkout", "TKOUT"))
        gTkth.Commands.Add(New ToolCommand("· 读图名图号文件更新图纸", "tkupd", "TKUPD"))
        gTkth.Commands.Add(New ToolCommand("④ 一键导出目录", "tktoc", "TKTOC"))
        gTkth.Commands.Add(New ToolCommand("· 读图名图号文件生成目录", "tkml", "TKML"))
        gTkth.Commands.Add(New ToolCommand("⑤ 一键打印PDF", "tkpdf", "TKPDF"))
        groups.Add(gTkth)


        Dim gHp As New ToolGroup("滑坡计算")
        gHp.Commands.Add(New ToolCommand("导出滑坡剖面数据到文件", "getdata", "MXEXP"))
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

                Dim txt As New Label()
                txt.Dock = DockStyle.Fill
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

    ''' <summary>按面板当前宽度重新测量命令文字换行后的行高，避免窄面板时换行文字被裁切。</summary>
    Private Sub AdjustRowHeights()
        If _adjustingLayout OrElse _scroll Is Nothing Then Return
        _adjustingLayout = True
        Me.SuspendLayout()
        Try
            Dim availW As Integer = Math.Max(80, _scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4)
            Dim textW As Integer = Math.Max(40, availW - IconWidth - 4)
            For Each kv As KeyValuePair(Of Panel, Label) In _textRows
                Dim sz As Size = TextRenderer.MeasureText(kv.Value.Text, kv.Value.Font, New Size(textW, Integer.MaxValue), TextFormatFlags.WordBreak)
                Dim h As Integer = Math.Max(RowHeight, sz.Height + 8)
                If kv.Key.Height <> h Then kv.Key.Height = h
            Next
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
