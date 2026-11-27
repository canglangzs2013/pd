''' <summary>
''' 通用取整助手：整数向上/向下取整，以及按 0.5m 步长向上/向下取整。
''' 纯 Decimal 运算，避免浮点灰尘；供桩长、锚杆标高等跨模块场景复用。
''' </summary>
Public Module RoundHelper

    ''' <summary>向上取整到最近整数：15.1→16，15.9→16，15.0→15。</summary>
    Public Function Ceiling(v As Decimal) As Decimal
        Return Math.Ceiling(v)
    End Function

    ''' <summary>向下取整到最近整数：15.1→15，15.9→15，15.0→15。</summary>
    Public Function Floor(v As Decimal) As Decimal
        Return Math.Floor(v)
    End Function

    ''' <summary>向上按 0.5m 倍数取整：15.1→15.5，15.6→16.0。</summary>
    Public Function Ceiling05(v As Decimal) As Decimal
        Return Math.Ceiling(v * 2D) / 2D
    End Function

    ''' <summary>向下按 0.5m 倍数取整：15.9→15.5，15.1→15.0。</summary>
    Public Function Floor05(v As Decimal) As Decimal
        Return Math.Floor(v * 2D) / 2D
    End Function

End Module
