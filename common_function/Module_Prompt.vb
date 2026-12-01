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
        If res.Status = PromptStatus.OK Then Return res.Value
        Return defVal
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
    ''' 从候选编号（字符串）中选择一项；提示列出全部候选并标注默认值。
    ''' 回车取默认；输入与候选不匹配时回退默认；ESC 取消返回空串。
    ''' </summary>
    Public Function GetChoice(ed As Editor, label As String, choices As String(), defIdx As Integer) As String
        Dim list As String = String.Join("/", choices)
        Dim def As String = choices(defIdx)
        Dim opt As New PromptStringOptions(vbLf & prefix_name & label & " (" & list & ") <默认 " & def & ">: ")
        Dim res As PromptResult = ed.GetString(opt)
        If res.Status = PromptStatus.Cancel Then Return ""
        If res.Status = PromptStatus.OK Then
            Dim v As String = res.StringResult.Trim()
            For Each c As String In choices
                If String.Equals(v, c, StringComparison.OrdinalIgnoreCase) Then Return c
            Next
        End If
        Return def
    End Function

    ''' <summary>
    ''' 是/否提问，默认否。提示统一为“问题？(Y/N) &lt;回车默认N&gt;: ”；
    ''' 输入 Y/y/Yes 视为是，回车、N/n/其他输入视为否；ESC 取消视为否。
    ''' </summary>
    Public Function GetYesNo(ed As Editor, question As String) As Boolean
        Dim q As String = If(question, "").Trim().TrimEnd("？"c, "?"c).Trim()
        Dim opt As New PromptStringOptions(vbLf & prefix_name & q & "？(Y/N) <回车默认N>: ")
        Dim res As PromptResult = ed.GetString(opt)
        If res.Status <> PromptStatus.OK Then Return False
        Dim v As String = res.StringResult.Trim().ToLowerInvariant()
        Return v = "y" OrElse v = "yes"
    End Function

    ''' <summary>
    ''' 是/否提问，默认是。提示统一为“问题？(Y/N) &lt;回车默认Y&gt;: ”；
    ''' 回车、Y/y/Yes 视为是，N/n/No 视为否；ESC 取消视为否。
    ''' </summary>
    Public Function GetYesNoDefaultYes(ed As Editor, question As String) As Boolean
        Dim q As String = If(question, "").Trim().TrimEnd("？"c, "?"c).Trim()
        Dim opt As New PromptStringOptions(vbLf & prefix_name & q & "？(Y/N) <回车默认Y>: ")
        Dim res As PromptResult = ed.GetString(opt)
        If res.Status <> PromptStatus.OK Then Return False
        Dim v As String = res.StringResult.Trim().ToLowerInvariant()
        Return Not (v = "n" OrElse v = "no")
    End Function

    ''' <summary>数字去尾零格式化（提示用）。</summary>
    Private Function Fmt(v As Double) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

End Module
