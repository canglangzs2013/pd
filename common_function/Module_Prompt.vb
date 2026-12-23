Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 命令行交互输入通用助手。
''' 默认值提示采用 CAD 惯例：标签后以单对括号给出默认值，如“锚杆间距 MD &lt;默认 2.5&gt;: ”；
''' 不设置 PromptOptions.DefaultValue，避免编辑器再追加一对默认值括号造成重复。
''' </summary>
Public Module PromptHelper

    ''' <summary>可回车取默认值的双精度输入；ESC 取消返回 NaN。defaultLabel 指定括号内默认值的说明文字（缺省“默认”）。</summary>
    Public Function GetDouble(ed As Editor, label As String, defVal As Double,
                              Optional defaultLabel As String = "默认") As Double
        Dim opt As New PromptDoubleOptions(vbLf & prefix_name & label & " <" & defaultLabel & " " & Fmt(defVal) & ">: ")
        opt.AllowNone = True
        Dim res As PromptDoubleResult = ed.GetDouble(opt)
        If res.Status = PromptStatus.Cancel Then Return Double.NaN
        If res.Status = PromptStatus.OK Then
            If Double.IsNaN(res.Value) OrElse Double.IsInfinity(res.Value) Then Return defVal
            Return res.Value
        End If
        Return defVal
    End Function

    ''' <summary>
    ''' 必输双精度（无默认）：返回 Double?，Nothing 表示 ESC 取消或输入非法。
    ''' 不提供回车默认；结果经 NaN/无穷大校验，非法视为无效。
    ''' </summary>
    Public Function GetDoubleRequired(ed As Editor, label As String) As Double?
        Dim opt As New PromptDoubleOptions(vbLf & prefix_name & label & ": ")
        opt.AllowNone = False
        Dim res As PromptDoubleResult = ed.GetDouble(opt)
        If res.Status <> PromptStatus.OK Then Return Nothing
        If Double.IsNaN(res.Value) OrElse Double.IsInfinity(res.Value) Then Return Nothing
        Return res.Value
    End Function

    ''' <summary>自由文字输入（无默认）：空格键等同回车，ESC/空回车返回空串。</summary>
    Public Function GetText(ed As Editor, label As String) As String
        Dim opt As New PromptStringOptions(vbLf & prefix_name & label & ": ")
        opt.AllowSpaces = False
        Dim res As PromptResult = ed.GetString(opt)
        If res.Status <> PromptStatus.OK Then Return ""
        Return res.StringResult.Trim()
    End Function

    ''' <summary>自由文字输入（有默认）：空格键等同回车，回车/ESC/空白输入取 defVal。</summary>
    Public Function GetTextDefault(ed As Editor, label As String, defVal As String) As String
        Dim opt As New PromptStringOptions(vbLf & prefix_name & label & " <默认 " & defVal & ">: ")
        opt.AllowSpaces = False
        Dim res As PromptResult = ed.GetString(opt)
        If res.Status <> PromptStatus.OK Then Return defVal
        Dim v As String = res.StringResult.Trim()
        If v = "" Then Return defVal
        Return v
    End Function

    ''' <summary>
    ''' 点选绘图区域左下角；直接回车（默认）时不平移，按原始 x/y 坐标绘制（ox=oy=0）。
    ''' ESC 取消返回 False；点取或回车返回 True。
    ''' </summary>
    Public Function GetLowerLeft(ed As Editor, label As String, minX As Double, minY As Double,
                                 ByRef ox As Double, ByRef oy As Double) As Boolean
        Dim opt As New PromptPointOptions(vbLf & prefix_name & label)
        opt.AllowNone = True
        Dim pp As PromptPointResult = ed.GetPoint(opt)
        If pp.Status = PromptStatus.Cancel Then Return False
        If pp.Status = PromptStatus.OK Then
            ox = pp.Value.X - minX
            oy = pp.Value.Y - minY
        Else
            ox = 0.0
            oy = 0.0
        End If
        Return True
    End Function

    ''' <summary>必选点：不提供回车默认值，返回 WCS 点；ESC/取消返回 False。</summary>
    Public Function GetPointRequired(ed As Editor, label As String, ByRef pt As Point3d) As Boolean
        Dim opt As New PromptPointOptions(vbLf & prefix_name & label)
        opt.AllowNone = False
        Dim pp As PromptPointResult = ed.GetPoint(opt)
        If pp.Status <> PromptStatus.OK Then Return False
        pt = pp.Value.TransformBy(ed.CurrentUserCoordinateSystem)
        Return True
    End Function

    ''' <summary>
    ''' 数字编号方案选择：options 为各方案文字（不含编号），返回 0 基索引。
    ''' 输入 1..N 选对应方案；回车取 defIdx；输入越界/非法回退 defIdx；ESC 取消返回 -1。
    ''' </summary>
    Public Function GetNumberChoice(ed As Editor, label As String, options As String(), defIdx As Integer) As Integer
        Dim parts As New List(Of String)
        For i As Integer = 0 To options.Length - 1
            parts.Add((i + 1).ToString(CultureInfo.InvariantCulture) & "=" & options(i))
        Next
        Dim def As String = (defIdx + 1).ToString(CultureInfo.InvariantCulture) & "=" & options(defIdx)
        Dim opt As New PromptStringOptions(vbLf & prefix_name & label & " (" & String.Join("/", parts) &
                                           ") <回车默认 " & def & ">: ")
        opt.AllowSpaces = False
        Dim res As PromptResult = ed.GetString(opt)
        If res.Status = PromptStatus.Cancel Then Return -1
        Dim v As String = res.StringResult.Trim()
        If v = "" Then Return defIdx
        Dim n As Integer
        If Integer.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, n) AndAlso
           n >= 1 AndAlso n <= options.Length Then
            Return n - 1
        End If
        Return defIdx
    End Function

    ''' <summary>
    ''' 带范围校验的整数输入：回车/ESC/非整数/越界回退 defVal；minV..maxV 为合法区间。
    ''' </summary>
    Public Function GetInteger(ed As Editor, label As String, defVal As Integer,
                                minV As Integer, maxV As Integer) As Integer
        Dim opt As New PromptStringOptions(vbLf & prefix_name & label & " <默认 " & defVal & ">: ")
        opt.AllowSpaces = False
        Dim res As PromptResult = ed.GetString(opt)
        If res.Status = PromptStatus.Cancel Then Return defVal
        Dim v As String = res.StringResult.Trim()
        If v = "" Then Return defVal
        Dim n As Integer
        If Integer.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, n) AndAlso
           n >= minV AndAlso n <= maxV Then
            Return n
        End If
        Return defVal
    End Function

    ''' <summary>
    ''' 回车、ESC 取默认侧；Y/y/Yes 取默认侧；N/n/No 取另一侧。
    ''' 返回 True=默认侧(yesLabel)，False=另一侧(noLabel)；defaultYes 仅决定回车/ESC 落到哪一侧。
    ''' </summary>
    Public Function GetBinaryChoice(ed As Editor, question As String, yesLabel As String, noLabel As String,
                                    Optional defaultYes As Boolean = True) As Boolean
        Dim q As String = If(question, "").Trim().TrimEnd("？"c, "?"c).Trim()
        Dim defLabel As String = If(defaultYes, yesLabel, noLabel)
        Dim opt As New PromptStringOptions(vbLf & prefix_name & q & "？(Y=" & yesLabel & " / N=" & noLabel &
                                           ") <回车默认" & defLabel & ">: ")
        opt.AllowSpaces = False
        Dim res As PromptResult = ed.GetString(opt)
        If res.Status <> PromptStatus.OK Then Return defaultYes
        Dim v As String = res.StringResult.Trim().ToLowerInvariant()
        If v = "" Then Return defaultYes
        Return Not (v = "n" OrElse v = "no")
    End Function

    ''' <summary>
    ''' 是/否提问，默认否。回车、N/n/No 视为否，Y/y/Yes 视为是；ESC 取消视为否。
    ''' </summary>
    Public Function GetYesNo(ed As Editor, question As String) As Boolean
        Return GetBinaryChoice(ed, question, "是", "否", False)
    End Function

    ''' <summary>
    ''' 是/否提问，默认是。回车、Y/y/Yes 视为是，N/n/No 视为否；ESC 取消视为否。
    ''' </summary>
    Public Function GetYesNoDefaultYes(ed As Editor, question As String) As Boolean
        Return GetBinaryChoice(ed, question, "是", "否", True)
    End Function

    ''' <summary>数字去尾零格式化（提示用）。</summary>
    Private Function Fmt(v As Double) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

End Module
