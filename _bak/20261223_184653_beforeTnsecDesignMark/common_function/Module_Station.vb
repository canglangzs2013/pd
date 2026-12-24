Imports System.Globalization
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 里程桩号助手：纯数字米制里程格式化（→ K1+234 形式）与通用桩号标记绘制。
''' </summary>
Public Module StationHelper

    ''' <summary>桩号文字默认字高（m）。</summary>
    Public Const DefaultTextHeight As Double = 0.3
    ''' <summary>桩号文字沿切线方向距桩号线端头的默认偏移（m）。</summary>
    Public Const DefaultTextOffset As Double = 0.05
    ''' <summary>桩号线默认长度（m）。</summary>
    Public Const DefaultTickLength As Double = 3.0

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

    ''' <summary>
    ''' 绘制单个桩号标记：桩号线（自桩点沿法向延伸的短线）+ 桩号文字，可选附注文字。
    ''' angle 为线路前进方向切线角（弧度）；法向默认取前进方向右侧，leftSide=True 取左侧。
    ''' 文字沿桩号线方向书写、字头朝线路前进方向：右侧时文字自端头向桩点方向排列（右对齐），
    ''' 左侧时自端头向桩点方向排列（左对齐）。useKmFormat=False 时桩号按纯数字输出，否则按 K 桩号。
    ''' 返回桩号线端头坐标。挡墙平面布置图与「绘制桩号」命令共用本函数。
    ''' </summary>
    Public Function DrawStationMark(btr As BlockTableRecord, tr As Transaction, db As Database,
                                    station As Decimal, px As Double, py As Double, angle As Double,
                                    tickLen As Double, lineLayer As String, textLayer As String,
                                    Optional leftSide As Boolean = False,
                                    Optional textHeight As Double = DefaultTextHeight,
                                    Optional textOffset As Double = DefaultTextOffset,
                                    Optional colorAci As Integer = 3,
                                    Optional useKmFormat As Boolean = True,
                                    Optional noteText As String = "", Optional noteLayer As String = "") As Point3d
        Dim tx As Double = Math.Cos(angle), ty As Double = Math.Sin(angle)
        ' 前进方向右侧法向为 (ty, -tx)，左侧取反
        Dim nx As Double = ty, ny As Double = -tx
        If leftSide Then nx = -nx : ny = -ny

        Dim ex As Double = px + nx * tickLen
        Dim ey As Double = py + ny * tickLen
        Dim tick As New Polyline()
        tick.AddVertexAt(0, New Point2d(px, py), 0, 0, 0)
        tick.AddVertexAt(1, New Point2d(ex, ey), 0, 0, 0)
        tick.ConstantWidth = 0
        tick.LayerId = TextHelper.EnsureLayer(db, tr, lineLayer, colorAci)
        tick.Color = Color.FromColorIndex(ColorMethod.ByColor, CShort(colorAci))
        btr.AppendEntity(tick)
        tr.AddNewlyCreatedDBObject(tick, True)

        ' 文字基线沿右侧法向（自桩点向外），字头朝前进方向；左右两侧文字朝向一致，仅对齐方式不同
        Dim textAngle As Double = Math.Atan2(-tx, ty)
        Dim ptText As New Point3d(ex + tx * textOffset, ey + ty * textOffset, 0)
        Dim hAlign As TextHorizontalMode = If(leftSide, TextHorizontalMode.TextLeft, TextHorizontalMode.TextRight)
        Dim text As String = If(useKmFormat, FormatStation(station),
                                station.ToString("0.###", CultureInfo.InvariantCulture))
        TextHelper.AddText(btr, tr, db, text, textHeight, ptText, textAngle,
                           hAlign, TextVerticalMode.TextBottom, textLayer, colorAci, colorAci)

        If Not String.IsNullOrWhiteSpace(noteText) AndAlso Not String.IsNullOrWhiteSpace(noteLayer) Then
            Dim ptNote As New Point3d(ex - tx * textOffset, ey - ty * textOffset, 0)
            TextHelper.AddText(btr, tr, db, noteText, textHeight, ptNote, textAngle,
                               TextHorizontalMode.TextRight, TextVerticalMode.TextTop, noteLayer, colorAci, colorAci)
        End If
        Return New Point3d(ex, ey, 0)
    End Function

End Module