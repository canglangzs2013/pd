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
        _imgList.Images.Add("tncfg", My.Resources.rwcfg)
        _imgList.Images.Add("tndraw", My.Resources.mgdraw)

        _scroll = New Panel()
        _scroll.Dock = DockStyle.Fill
        _scroll.AutoScroll = True
        _scroll.BackColor = Color.White
        Me.Controls.Add(_scroll)
        Me.BackColor = Color.White

        BuildGroupPanels(BuildGroups())

        Me.ResumeLayout(False)
    End Sub

    ' ====== 分组与命令配置：新增命令只在这里加 ======
    Private Function BuildGroups() As List(Of ToolGroup)
        Dim groups As New List(Of ToolGroup)

        Dim gBz As New ToolGroup("边坡绘制")
        gBz.Commands.Add(New ToolCommand("标注边坡坡度", "gpd", "gpd"))
        gBz.Commands.Add(New ToolCommand("根据输入坡度、坡高画线", "pdd", "pdd"))
        gBz.Commands.Add(New ToolCommand("选边坡绘制锚杆", "anchordraw", "adrw"))
        gBz.Commands.Add(New ToolCommand("绘制单根锚杆", "anchorsingle", "asgl"))
        gBz.Commands.Add(New ToolCommand("修改锚杆参数", "anchoredit", "aedt"))
        gBz.Commands.Add(New ToolCommand("锚杆格式刷", "anchorbrush", "abrs"))
        gBz.Commands.Add(New ToolCommand("读取xlsx文件绘制表格", "xltb", "xltb"))

        groups.Add(gBz)

        Dim gTerrain As New ToolGroup("地形剖切")
        gTerrain.Commands.Add(New ToolCommand(" 清理非地形图层", "graymap", "clrlyr"))
        gTerrain.Commands.Add(New ToolCommand("地形图一键置灰", "graymap", "graymap"))
        gTerrain.Commands.Add(New ToolCommand("地形图裁切", "graymap", "clipmap"))
        gTerrain.Commands.Add(New ToolCommand("① 构建地形数模文件", "graymap", "tinbld"))
        gTerrain.Commands.Add(New ToolCommand("② 剖切数模绘制剖面图", "mgdraw", "tinsec"))
        gTerrain.Commands.Add(New ToolCommand("③ 数模预览", "mgdraw", "tinview"))
        gTerrain.Commands.Add(New ToolCommand("④ 挖方放坡", "graymap", "wfp"))
        gTerrain.Commands.Add(New ToolCommand("⑤ 单点横断面", "graymap", "hsec"))
        gTerrain.Commands.Add(New ToolCommand("⑦ 扫掠放坡", "graymap", "wfpsw"))
        groups.Add(gTerrain)

        Dim gPz As New ToolGroup("桩绘图")
        gPz.Commands.Add(New ToolCommand("① 平面布桩", "hzpz", "hzpz"))
        gPz.Commands.Add(New ToolCommand("② 导出桩平面数据到文件", "expz", "expz"))
        gPz.Commands.Add(New ToolCommand("③ 导出桩纵断面数据到文件", "expyd", "expyd"))
        gPz.Commands.Add(New ToolCommand("④ 桩纵断面设计计算", "expjs", "expjs"))
        gPz.Commands.Add(New ToolCommand("⑤ 绘制桩立面布置图", "expdraw", "expdraw"))
        gPz.Commands.Add(New ToolCommand("  从文件导入桩平面布置（可选）", "impz", "impz"))
        groups.Add(gPz)

        Dim gTunnel As New ToolGroup("隧洞绘图")
        gTunnel.Commands.Add(New ToolCommand("① 修改隧洞参数文件", "tncfg", "tncfg"))
        gTunnel.Commands.Add(New ToolCommand("② 读取参数文件绘制隧洞断面", "tndraw", "tndraw"))
        groups.Add(gTunnel)

        Dim gMg As New ToolGroup("锚杆挡墙绘图")
        gMg.Commands.Add(New ToolCommand("① 导出锚杆挡墙纵断面数据到文件", "mgexp", "mgexp"))
        gMg.Commands.Add(New ToolCommand("② 锚杆挡墙纵断面设计计算", "mgjs", "mgjs"))
        gMg.Commands.Add(New ToolCommand("③ 绘制锚杆挡墙立面布置图", "mgdraw", "mgdraw"))
        groups.Add(gMg)

        'Dim gHz As New ToolGroup("边坡绘制")
        'gHz.Commands.Add(New ToolCommand("根据输入坡度画线", "pdd", "pdd"))
        'groups.Add(gHz)

        Dim gDq As New ToolGroup("挡墙绘制1-立面")
        gDq.Commands.Add(New ToolCommand("① 导出挡墙纵断面数据到文件", "getdq", "getdq"))
        gDq.Commands.Add(New ToolCommand("② 挡墙纵断面设计计算", "rwjs", "rwjs"))
        gDq.Commands.Add(New ToolCommand("③ 绘制挡墙立面布置图", "rwdraw", "rwdraw"))
        gDq.Commands.Add(New ToolCommand("  修改挡墙高度列表", "rwcfg", "rwcfg"))
        groups.Add(gDq)

        Dim gDq2 As New ToolGroup("挡墙绘制2-平面")
        gDq2.Commands.Add(New ToolCommand("④ 导出挡墙平面中心线到数据文件", "rwpm", "rwpm"))
        gDq2.Commands.Add(New ToolCommand("⑤ 挡墙平面坐标计算", "rwst", "rwst"))
        gDq2.Commands.Add(New ToolCommand("⑥ 从挡墙平面文件绘制平面布置图", "rwlay", "rwlay"))
        gDq2.Commands.Add(New ToolCommand("⑦ 从挡墙平面文件绘制挡墙坐标表", "rwtb", "rwtb"))
        groups.Add(gDq2)

        Dim gTkth As New ToolGroup("图框图号")
        gTkth.Commands.Add(New ToolCommand("① 一键导出图号图名到文件", "exptitle", "exptitle"))
        gTkth.Commands.Add(New ToolCommand("② 读文件批量修改图号", "renum", "renum"))
        groups.Add(gTkth)


        Dim gHp As New ToolGroup("滑坡计算")
        gHp.Commands.Add(New ToolCommand("导出滑坡剖面数据到文件", "getdata", "getdata"))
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

                Dim row As New Panel()
                row.Dock = DockStyle.Top
                row.Height = RowHeight
                row.BackColor = Color.White
                row.Tag = cmd.Cmd

                Dim ico As New Label()
                ico.Dock = DockStyle.Left
                ico.Width = IconWidth
                ico.Image = _imgList.Images(cmd.IconKey)
                ico.ImageAlign = ContentAlignment.MiddleCenter
                ico.BackColor = Color.Transparent

                Dim txt As New Label()
                txt.Dock = DockStyle.Fill
                txt.Text = $"{cmd.Text} ({cmd.Cmd})"
                txt.TextAlign = ContentAlignment.MiddleLeft
                txt.BackColor = Color.Transparent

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

            groupPanel.Controls.Add(body)
            groupPanel.Controls.Add(header)
            groupPanel.Height = HeaderHeight + body.Height

            _scroll.Controls.Add(groupPanel)
        Next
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

        ' 中望ZWCAD .NET 稳定获取文档（无 ActiveDocument 歧义）
        Dim db As Database = HostApplicationServices.WorkingDatabase
        If db Is Nothing Then
            MessageBox.Show("请先打开图纸！")
            Return
        End If
        Dim doc As Document = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.GetDocument(db)
        If doc Is Nothing Then
            MessageBox.Show("获取文档失败！")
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

    <CommandMethod("sxy")>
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
