Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 嵌入段（嵌固端/锚固段）长度通用计算：Lb = m×La + n。
''' 供抗滑桩、锚杆挡墙肋柱等模块复用，与锚杆布置助手解耦。
''' </summary>
Public Module BondLengthHelper

    ''' <summary>嵌入段长度：Lb = m×La + n。纯 Decimal 运算。</summary>
    Public Function CalcBondLength(la As Decimal, m As Decimal, n As Decimal) As Decimal
        Return m * la + n
    End Function

    ''' <summary>
    ''' 命令行录入嵌入段长度系数 m 与常数 n（Lb = m×La + n）。
    ''' ESC 取消返回 False；成功 ByRef 输出 m、n。
    ''' </summary>
    Public Function PromptBondCoefficients(ed As Editor, defaultM As Double, defaultN As Double,
                                           ByRef m As Decimal, ByRef n As Decimal) As Boolean
        Dim mM As Double = PromptHelper.GetDouble(ed, "嵌入段长度系数 m（Lb = m×La + n）", defaultM)
        If Double.IsNaN(mM) Then Return False
        Dim nN As Double = PromptHelper.GetDouble(ed, "嵌入段长度常数 n（m）", defaultN)
        If Double.IsNaN(nN) Then Return False
        m = CDec(mM)
        n = CDec(nN)
        Return True
    End Function

End Module
