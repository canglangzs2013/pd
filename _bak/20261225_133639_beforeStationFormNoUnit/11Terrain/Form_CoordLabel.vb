Imports System.Windows.Forms

''' <summary>
''' 坐标标注设置窗口：文字高度、坐标精度（0/0.0/0.00/0.000…，默认 0.000）、横纵坐标值互换、文字遮罩。
''' 布局在 Form_CoordLabel.Designer.vb（可用 VS 窗体设计器拖拽调整），本文件只放初始化与结果读写。
''' </summary>
Partial Public Class Form_CoordLabel
    Inherits Form

    Private Const MIN_HEIGHT As Double = 0.1
    Private Const MAX_HEIGHT As Double = 100.0
    Private Const MAX_PRECISION As Integer = 6

    ''' <summary>窗体设计器专用无参构造函数（运行时不调用），供 VS 设计器实例化预览。</summary>
    Public Sub New()
        InitializeComponent()
        ApplyWindowIcon(Me)
    End Sub

    Public Sub New(textHeight As Double, precision As Integer, swapXY As Boolean, useMask As Boolean)
        InitializeComponent()
        ApplyWindowIcon(Me)
        _nudHeight.Value = CDec(Math.Min(Math.Max(textHeight, MIN_HEIGHT), MAX_HEIGHT))
        _cbPrecision.SelectedIndex = Math.Min(Math.Max(precision, 0), MAX_PRECISION)
        _chkSwap.Checked = swapXY
        _chkMask.Checked = useMask
    End Sub

    ''' <summary>文字高度（m）。</summary>
    Public ReadOnly Property TextHeight As Double
        Get
            Return CDbl(_nudHeight.Value)
        End Get
    End Property

    ''' <summary>坐标精度小数位数（由「0.000」等格式选项换算，0~6）。</summary>
    Public ReadOnly Property Precision As Integer
        Get
            Dim fmt As String = Convert.ToString(_cbPrecision.SelectedItem)
            Dim dot As Integer = fmt.IndexOf("."c)
            Return If(dot < 0, 0, fmt.Length - dot - 1)
        End Get
    End Property

    ''' <summary>横纵坐标值互换（标签仍上 X 下 Y，X 取点 Y 值、Y 取点 X 值）。</summary>
    Public ReadOnly Property SwapXY As Boolean
        Get
            Return _chkSwap.Checked
        End Get
    End Property

    ''' <summary>是否为两行坐标文字加遮罩。</summary>
    Public ReadOnly Property UseMask As Boolean
        Get
            Return _chkMask.Checked
        End Get
    End Property

    Private Sub btnOk_Click(sender As Object, e As EventArgs) Handles btnOk.Click
        Me.DialogResult = DialogResult.OK
        Me.Close()
    End Sub

End Class
