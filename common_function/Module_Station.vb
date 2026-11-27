Imports System.Globalization

''' <summary>
''' 里程桩号格式化助手：纯数字米制里程转为 K1+234 形式。
''' </summary>
Public Module StationHelper

    ''' <summary>
    ''' 米制里程 → 桩号文本：1274 → K1+274；1274.1 → K1+274.1；0 → K0+000。
    ''' 保留 1 位小数，整米不带小数点；满 1 公里自动进位。
    ''' </summary>
    Public Function FormatStation(meters As Decimal) As String
        Dim m As Decimal = Math.Round(meters, 1, MidpointRounding.AwayFromZero)
        Dim nKm As Integer = CInt(Math.Floor(m / 1000D))
        Dim rest As Decimal = Math.Round(m - nKm * 1000D, 1, MidpointRounding.AwayFromZero)
        If rest >= 1000D Then
            nKm += 1
            rest -= 1000D
        End If

        Dim restInt As Integer = CInt(Math.Round(rest, 0, MidpointRounding.AwayFromZero))
        If Math.Abs(rest - restInt) < 0.0001D Then
            Return String.Format(CultureInfo.InvariantCulture, "K{0}+{1:000}", nKm, restInt)
        End If
        Return String.Format(CultureInfo.InvariantCulture, "K{0}+{1:000.0}", nKm, rest)
    End Function

End Module
