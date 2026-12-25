Imports System.Collections.Generic
Imports System.Data
Imports System.Globalization
Imports System.IO
Imports System.Text
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports DataTable = System.Data.DataTable
Imports DataColumn = System.Data.DataColumn

''' <summary>
''' 里程桩号助手：纯数字米制里程格式化（→ K1+234 形式）与通用桩号标记绘制。
''' </summary>
Public Module StationHelper

    ''' <summary>桩号文字默认字高（m）。</summary>
    Public Const DefaultTextHeight As Double = 3.5
    ''' <summary>桩号文字沿切线方向距桩号线端头的默认偏移（m）。</summary>
    Public Const DefaultTextOffset As Double = 0.05
    ''' <summary>桩号文字与桩号线的法向偏移比例：0.15 × 字高（与坐标标注命令一致）。</summary>
    Public Const TextOffsetRatio As Double = 0.15
    ''' <summary>桩号线默认长度（m）。</summary>
    Public Const DefaultTickLength As Double = 25.0

    ''' <summary>桩号表中的桩号类型名称（绘制桩号窗体与 ST 文件导出共用）。</summary>
    Public Const KIND_START As String = "起点"
    Public Const KIND_END As String = "终点"
    Public Const KIND_TURN As String = "平面转折点"
    Public Const KIND_EQUAL As String = "等间距"

    ''' <summary>米制里程 → 桩号文本：1274 → K1+274；1274.1 → K1+274.1；0 → K0+000。
    ''' prefix 为桩号前缀（默认 "K"，可为空或其它字符串，如空时 0+334）。
    ''' precision 为桩号精度（默认 "0.0"，即一位小数；可选 "0"、"0.00"、"0.000" 等），按小数位数四舍五入，末尾零省略。
    ''' </summary>
    Public Function FormatStation(meters As Decimal, Optional prefix As String = "K",
                                   Optional precision As String = "0.0") As String
        Dim decPlaces As Integer = 1
        If precision IsNot Nothing Then
            Dim dot As Integer = precision.IndexOf("."c)
            decPlaces = If(dot < 0, 0, precision.Length - dot - 1)
        End If
        decPlaces = Math.Max(0, Math.Min(6, decPlaces))
        Dim m As Decimal = Math.Round(meters, decPlaces, MidpointRounding.AwayFromZero)
        Dim nKm As Integer = CInt(Math.Floor(m / 1000D))
        Dim rest As Decimal = Math.Round(m - nKm * 1000D, decPlaces, MidpointRounding.AwayFromZero)
        If rest >= 1000D Then
            nKm += 1
            rest -= 1000D
        End If

        Dim fmt As String = "000"
        If decPlaces > 0 Then fmt &= "." & New String("0"c, decPlaces)
        Dim restText As String = rest.ToString(fmt, CultureInfo.InvariantCulture)
        If decPlaces > 0 Then restText = restText.TrimEnd("0"c).TrimEnd("."c)
        Return prefix & nKm.ToString(CultureInfo.InvariantCulture) & "+" & restText
    End Function

    ''' <summary>
    ''' 绘制单个桩号标记：桩号线（自桩点沿法向延伸的短线）+ 桩号文字，可选附注文字（如桩号名称）。
    ''' angle 为线路前进方向切线角（弧度）；法向默认取前进方向右侧，leftSide=True 取左侧；
    ''' centerTick=True 时桩号线以桩点为中心左右对称（中点位于线路上），文字居中排布（桩号中下、名称中上）。
    ''' 文字沿桩号线方向书写、字头朝线路前进方向：右侧时文字自端头向桩点方向排列（右对齐），
    ''' 左侧时自端头向桩点方向排列（左对齐）。附注文字（noteText）画在桩号线另一侧，
    ''' 与桩号文字同向、同起点（端头）排列，左右侧均不会与桩号文字重叠。
    ''' useKmFormat=False 时桩号按纯数字输出，否则按 K 桩号。
    ''' byLayerColor=True 时实体颜色随层，层默认颜色为 colorAci；False 时实体显式取 colorAci 颜色。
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
                                    Optional noteText As String = "", Optional noteLayer As String = "",
                                    Optional byLayerColor As Boolean = False,
                                    Optional stationPrefix As String = "K",
                                    Optional stationPrecision As String = "0.0",
                                    Optional centerTick As Boolean = False) As Point3d
        Dim tx As Double = Math.Cos(angle), ty As Double = Math.Sin(angle)
        ' 前进方向右侧法向为 (ty, -tx)，左侧取反
        Dim nx As Double = ty, ny As Double = -tx
        If leftSide Then nx = -nx : ny = -ny

        Dim sx As Double = px, sy As Double = py
        Dim ex As Double, ey As Double
        If centerTick Then
            Dim half As Double = tickLen * 0.5
            sx = px - nx * half : sy = py - ny * half
            ex = px + nx * half : ey = py + ny * half
        Else
            ex = px + nx * tickLen
            ey = py + ny * tickLen
        End If
        Dim tick As New Polyline()
        tick.AddVertexAt(0, New Point2d(sx, sy), 0, 0, 0)
        tick.AddVertexAt(1, New Point2d(ex, ey), 0, 0, 0)
        tick.ConstantWidth = 0
        tick.LayerId = TextHelper.EnsureLayer(db, tr, lineLayer, colorAci)
        If byLayerColor Then
            tick.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
        Else
            tick.Color = Color.FromColorIndex(ColorMethod.ByColor, CShort(colorAci))
        End If
        btr.AppendEntity(tick)
        tr.AddNewlyCreatedDBObject(tick, True)

        ' 文字沿桩号线方向排布，沿前进方向前后对称偏移分居桩号线两侧
        Dim textAngle As Double = Math.Atan2(-tx, ty)
        Dim ax As Double = If(centerTick, px, ex), ay As Double = If(centerTick, py, ey)
        Dim ptText As New Point3d(ax + tx * textOffset, ay + ty * textOffset, 0)
        Dim ptNote As New Point3d(ax - tx * textOffset, ay - ty * textOffset, 0)
        Dim hAlign As TextHorizontalMode = If(centerTick, TextHorizontalMode.TextCenter,
                                              If(leftSide, TextHorizontalMode.TextLeft, TextHorizontalMode.TextRight))
        ' 与坐标标注一致：上行桩号文字用基线对齐(TextBase)、下行名称用顶边对齐(TextTop)
        Dim vText As TextVerticalMode = TextVerticalMode.TextBase
        Dim text As String = If(useKmFormat, FormatStation(station, stationPrefix, stationPrecision),
                                station.ToString("0.###", CultureInfo.InvariantCulture))
        Dim textColorAci As Integer? = Nothing
        If Not byLayerColor Then textColorAci = colorAci
        Dim stationTxt As DBText = TextHelper.AddText(btr, tr, db, text, textHeight, ptText, 0.0,
                                                      hAlign, vText, textLayer, colorAci, textColorAci)

        If Not String.IsNullOrWhiteSpace(noteText) AndAlso Not String.IsNullOrWhiteSpace(noteLayer) Then
            Dim noteTxt As DBText = TextHelper.AddText(btr, tr, db, noteText, textHeight, ptNote, 0.0,
                                                       hAlign, TextVerticalMode.TextTop, noteLayer, colorAci, textColorAci)
            AlignNoteGap(stationTxt, noteTxt, textOffset, tx, ty)
            If noteTxt IsNot Nothing Then noteTxt.Rotation = textAngle
        End If
        If stationTxt IsNot Nothing Then stationTxt.Rotation = textAngle
        Return New Point3d(ex, ey, 0)
    End Function

    ''' <summary>
    ''' 绘制竖向桩号标记（立面图 / 剖面图共用）：竖线 + 桩号文字 + 可选标记文字。
    ''' topPt 为竖线上端锚点（文字起点），bottomY 为竖线下端 Y；文字旋转 270°（字头朝右、自上往下读）：
    ''' 桩号在竖线左侧、顶边对齐(TextTop)，标记文字在右侧、底边对齐(TextBottom)，均以文字外边缘为锚点，
    ''' 到竖线的可见净距均为 0.15×字高（TextOffsetRatio）；noteText 为空时只画竖线和桩号。
    ''' lineWidth 为竖线全局宽度；各图层实体颜色随层，aci 仅在图层不存在时用来建层。
    ''' </summary>
    Public Sub DrawVerticalStationMark(btr As BlockTableRecord, tr As Transaction, db As Database,
                                       topPt As Point3d, bottomY As Double, station As Decimal,
                                       textHeight As Double, lineLayer As String, textLayer As String,
                                       Optional lineWidth As Double = 0.0,
                                       Optional lineAci As Integer = 7, Optional textAci As Integer = 7,
                                       Optional noteText As String = "", Optional noteLayer As String = "",
                                       Optional noteAci As Integer = 7)
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(topPt.X, topPt.Y), 0, 0, 0)
        pl.AddVertexAt(1, New Point2d(topPt.X, bottomY), 0, 0, 0)
        pl.ConstantWidth = lineWidth
        pl.LayerId = TextHelper.EnsureLayer(db, tr, lineLayer, lineAci)
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)

        Dim textOff As Double = textHeight * TextOffsetRatio
        Dim markAngle As Double = 3.0 * Math.PI / 2.0
        TextHelper.AddText(btr, tr, db, FormatStation(station), textHeight,
                           New Point3d(topPt.X - textOff, topPt.Y, 0), markAngle,
                           TextHorizontalMode.TextLeft, TextVerticalMode.TextTop, textLayer, textAci)
        If Not String.IsNullOrWhiteSpace(noteText) AndAlso Not String.IsNullOrWhiteSpace(noteLayer) Then
            TextHelper.AddText(btr, tr, db, noteText.Trim(), textHeight,
                               New Point3d(topPt.X + textOff, topPt.Y, 0), markAngle,
                               TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom, noteLayer, noteAci)
        End If
    End Sub

    ''' <summary>在文字旋转前量取未旋转状态的局部 Y 范围，按两行到桩号线的实际可见间隙微调名称行位置；
    ''' 避免对旋转文字用世界轴对齐包围盒量取造成误判。</summary>
    Private Sub AlignNoteGap(stationTxt As DBText, noteTxt As DBText,
                             offset As Double, tx As Double, ty As Double)
        If stationTxt Is Nothing OrElse noteTxt Is Nothing Then Return
        Try
            Dim sMin As Double, sMax As Double, nMin As Double, nMax As Double
            TextLocalYRange(stationTxt, sMin, sMax)
            TextLocalYRange(noteTxt, nMin, nMax)
            ' 桩号行锚点位于 +offset 侧(TextBase，下缘为 min)，名称行锚点位于 -offset 侧(TextTop，上缘为 max)
            Dim stationGap As Double = offset + sMin
            Dim noteGap As Double = -offset + nMax
            Dim delta As Double = -stationGap - noteGap
            If Math.Abs(delta) < 0.000001 Then Return
            ' 名称行沿文字局部 +Y（线路前进方向切线）平移
            noteTxt.TransformBy(Matrix3d.Displacement(New Vector3d(tx * delta, ty * delta, 0)))
        Catch
        End Try
    End Sub

    ''' <summary>取未旋转文字外包框相对对齐点的局部 Y 范围。</summary>
    Private Sub TextLocalYRange(txt As DBText, ByRef minV As Double, ByRef maxV As Double)
        Dim e As Extents3d = txt.GeometricExtents
        Dim anchor As Point3d = If(txt.IsDefaultAlignment, txt.Position, txt.AlignmentPoint)
        minV = e.MinPoint.Y - anchor.Y
        maxV = e.MaxPoint.Y - anchor.Y
    End Sub

    ''' <summary>
    ''' 写出桩号表到 *.st 文本文件：带表头的 CSV 文本，导出 DataTable 的全部列（如 序号、桩号、距离、类型、名称），
    ''' 数值保留最多 3 位小数，UTF-8 编码；返回写出的数据行数（不含表头）。
    ''' </summary>
    Public Function WriteStFile(filePath As String, dt As DataTable) As Integer
        File.WriteAllText(filePath, SerializeTableCsv(dt), Encoding.UTF8)
        Return dt.Rows.Count
    End Function

    ''' <summary>把 DataTable 全部列序列化为带表头 CSV 文本（首个数值最多 3 位小数）。</summary>
    Private Function SerializeTableCsv(dt As DataTable) As String
        Dim lines As New List(Of String)()
        Dim headers As New List(Of String)()
        For Each c As DataColumn In dt.Columns
            headers.Add(CsvEscape(c.ColumnName))
        Next
        lines.Add(String.Join(",", headers.ToArray()))
        For Each r As DataRow In dt.Rows
            Dim fields As New List(Of String)()
            For Each c As DataColumn In dt.Columns
                Dim v As Object = r(c)
                If v Is Nothing OrElse v Is DBNull.Value Then
                    fields.Add("")
                ElseIf TypeOf v Is Double OrElse TypeOf v Is Decimal OrElse TypeOf v Is Single Then
                    fields.Add(CsvEscape(Convert.ToDecimal(v).ToString("0.###", CultureInfo.InvariantCulture)))
                Else
                    fields.Add(CsvEscape(Convert.ToString(v, CultureInfo.InvariantCulture)))
                End If
            Next
            lines.Add(String.Join(",", fields.ToArray()))
        Next
        Return String.Join(ControlChars.CrLf, lines.ToArray())
    End Function

    ''' <summary>
    ''' 读取桩号文件（*.st）：兼容带表头的全列表格文件（按「桩号」「名称」「类型」列读取）和旧式无表头「桩号 [名称]」文本；
    ''' 空行及 #、; 开头注释行跳过；桩号支持米制纯数字（如 123.45）或 K 桩号形式（如 K1+234.5）。
    ''' 返回列「桩号」(Decimal)、「名称」(String)、「类型」(String，旧式文件为空)，保持文件顺序。
    ''' </summary>
    Public Function ReadStFile(filePath As String) As DataTable
        Return ParseStLines(File.ReadAllLines(filePath))
    End Function

    ''' <summary>解析桩号文本行（带表头 CSV 或旧式无表头文本）为「桩号/名称/类型」DataTable。</summary>
    Private Function ParseStLines(lines() As String) As DataTable
        Dim dt As New DataTable()
        dt.Columns.Add("桩号", GetType(Decimal))
        dt.Columns.Add("名称", GetType(String))
        dt.Columns.Add("类型", GetType(String))
        If lines Is Nothing Then Return dt
        Dim first As Integer = -1
        For i As Integer = 0 To lines.Length - 1
            Dim ln As String = lines(i).Trim()
            If ln <> "" AndAlso Not ln.StartsWith("#") AndAlso Not ln.StartsWith(";") Then
                first = i : Exit For
            End If
        Next
        If first < 0 Then Return dt

        Dim headFields As List(Of String) = SplitCsvLine(lines(first))
        Dim idxStation As Integer = -1, idxName As Integer = -1, idxType As Integer = -1
        For i As Integer = 0 To headFields.Count - 1
            Dim h As String = headFields(i).Trim().TrimStart(ChrW(&HFEFF))
            If h = "桩号" Then idxStation = i
            If h = "名称" Then idxName = i
            If h = "类型" Then idxType = i
        Next
        If idxStation >= 0 Then
            For i As Integer = first + 1 To lines.Length - 1
                Dim ln As String = lines(i).Trim()
                If ln = "" OrElse ln.StartsWith("#") OrElse ln.StartsWith(";") Then Continue For
                Dim f As List(Of String) = SplitCsvLine(lines(i))
                If idxStation >= f.Count Then Continue For
                Dim st As Decimal
                If Not TryParseStationToken(f(idxStation), st) Then
                    Throw New InvalidDataException("第 " & (i + 1) & " 行桩号格式无效：" & lines(i))
                End If
                Dim nm As String = If(idxName >= 0 AndAlso idxName < f.Count, f(idxName).Trim(), "")
                Dim tp As String = If(idxType >= 0 AndAlso idxType < f.Count, f(idxType).Trim(), "")
                dt.Rows.Add(st, nm, tp)
            Next
            Return dt
        End If

        For i As Integer = first To lines.Length - 1
            Dim line As String = lines(i).Trim()
            If line = "" OrElse line.StartsWith("#") OrElse line.StartsWith(";") Then Continue For
            Dim parts() As String = line.Split(New Char() {" "c, ControlChars.Tab, ","c}, StringSplitOptions.RemoveEmptyEntries)
            If parts.Length = 0 Then Continue For
            Dim st As Decimal
            If Not TryParseStationToken(parts(0), st) Then
                Throw New InvalidDataException("第 " & (i + 1) & " 行桩号格式无效：" & line)
            End If
            Dim nm As String = If(parts.Length > 1, String.Join(" ", parts, 1, parts.Length - 1).Trim(), "")
            dt.Rows.Add(st, nm, "")
        Next
        Return dt
    End Function

    Private Function CsvEscape(s As String) As String
        If s Is Nothing Then Return ""
        Dim quote As String = Chr(34)
        If s.IndexOfAny(New Char() {","c, quote(0), ControlChars.Cr, ControlChars.Lf}) >= 0 Then
            Return quote & s.Replace(quote, quote & quote) & quote
        End If
        Return s
    End Function

    ''' <summary>解析一行 CSV（支持双引号包裹与引号转义）。</summary>
    Private Function SplitCsvLine(line As String) As List(Of String)
        Dim result As New List(Of String)()
        Dim sb As New StringBuilder()
        Dim inQuotes As Boolean = False
        Dim i As Integer = 0
        While i < line.Length
            Dim ch As Char = line(i)
            If inQuotes Then
                If ch = Chr(34) Then
                    If i + 1 < line.Length AndAlso line(i + 1) = Chr(34) Then
                        sb.Append(Chr(34)) : i += 1
                    Else
                        inQuotes = False
                    End If
                Else
                    sb.Append(ch)
                End If
            ElseIf ch = Chr(34) Then
                inQuotes = True
            ElseIf ch = ","c Then
                result.Add(sb.ToString()) : sb.Length = 0
            Else
                sb.Append(ch)
            End If
            i += 1
        End While
        result.Add(sb.ToString())
        Return result
    End Function

    Private Function TryParseStationToken(token As String, ByRef station As Decimal) As Boolean
        station = 0D
        Dim t As String = token.Trim()
        If t = "" Then Return False
        Dim plus As Integer = t.IndexOf("+"c)
        If plus > 0 Then
            Dim kmText As String = t.Substring(0, plus).Trim()
            Do While kmText.Length > 0 AndAlso Char.IsLetter(kmText(0))
                kmText = kmText.Substring(1)
            Loop
            Dim km As Decimal, rest As Decimal
            If Decimal.TryParse(kmText, NumberStyles.Number, CultureInfo.InvariantCulture, km) AndAlso
               Decimal.TryParse(t.Substring(plus + 1), NumberStyles.Number, CultureInfo.InvariantCulture, rest) Then
                station = km * 1000D + rest
                Return True
            End If
        End If
        Return Decimal.TryParse(t, NumberStyles.Float Or NumberStyles.AllowThousands, CultureInfo.InvariantCulture, station) OrElse
               Decimal.TryParse(t, NumberStyles.Float Or NumberStyles.AllowThousands, CultureInfo.CurrentCulture, station)
    End Function

    ' ===== 桩号表与绘制设置：保存到线路对象的扩展字典（ExtensionDictionary + Xrecord）=====

    Public Const STATION_TABLE_KEY As String = "HW_STATION_TABLE"
    Public Const STATION_SETTINGS_KEY As String = "HW_STATION_SETTINGS"
    ''' <summary>线路桩号数据的 XData 程序名（与 HW_terrain 同风格）及对象类型标记。</summary>
    Public Const STATION_XDATA_APP As String = "HW_station"
    Public Const STATION_OBJECT_TYPE As String = "桩号中心线"
    Private Const XREC_CHUNK_CHARS As Integer = 80

    ''' <summary>把当前桩号表和绘制设置写入线路对象扩展字典，并在线路 XData 写入程序名/对象类型标记；已有记录则覆盖。</summary>
    Public Sub WriteStationExtension(db As Database, tr As Transaction, entId As ObjectId, dt As DataTable, settings As DataTable)
        Dim ent As Entity = TryCast(tr.GetObject(entId, OpenMode.ForWrite), Entity)
        If ent Is Nothing Then Return
        If ent.ExtensionDictionary.IsNull Then ent.CreateExtensionDictionary()
        Dim dict As DBDictionary = TryCast(tr.GetObject(ent.ExtensionDictionary, OpenMode.ForWrite), DBDictionary)
        If dict Is Nothing Then Return
        WriteXRecordText(tr, dict, STATION_TABLE_KEY, If(dt Is Nothing, "", SerializeTableCsv(dt)))
        If settings IsNot Nothing Then WriteXRecordText(tr, dict, STATION_SETTINGS_KEY, SerializeTableCsv(settings))
        XDataHelper.EnsureRegApp(db, tr, STATION_XDATA_APP)
        XDataHelper.Write(ent, STATION_XDATA_APP, New TypedValue() {
            New TypedValue(DxfCode.ExtendedDataAsciiString, STATION_OBJECT_TYPE)
        })
    End Sub

    ''' <summary>读取线路对象扩展字典中的桩号表；无记录返回 Nothing。返回列 桩号/名称/类型，距离与序号由调用方按当前线路重建。</summary>
    Public Function ReadStationTable(tr As Transaction, entId As ObjectId) As DataTable
        Dim text As String = ReadXRecordText(tr, entId, STATION_TABLE_KEY)
        If String.IsNullOrEmpty(text) Then Return Nothing
        Try
            Return ParseStLines(SplitTextLines(text))
        Catch
            Return Nothing
        End Try
    End Function

    ''' <summary>读取线路对象扩展字典中的桩号绘制设置；无记录返回 Nothing。返回列 键/值。</summary>
    Public Function ReadStationSettings(tr As Transaction, entId As ObjectId) As DataTable
        Dim text As String = ReadXRecordText(tr, entId, STATION_SETTINGS_KEY)
        If String.IsNullOrEmpty(text) Then Return Nothing
        Try
            Return ParseKeyValueTable(text)
        Catch
            Return Nothing
        End Try
    End Function

    ''' <summary>组织绘制设置表（列 键/值）：position、tick_length、text_height、prefix、precision。</summary>
    Public Function BuildStationSettings(tickLen As Double, leftSide As Boolean, middle As Boolean,
                                         textHeight As Double, prefix As String, precision As String) As DataTable
        Dim dt As New DataTable()
        dt.Columns.Add("键", GetType(String))
        dt.Columns.Add("值", GetType(String))
        Dim pos As String = If(middle, "middle", If(leftSide, "left", "right"))
        dt.Rows.Add("position", pos)
        dt.Rows.Add("tick_length", tickLen.ToString("0.###", CultureInfo.InvariantCulture))
        dt.Rows.Add("text_height", textHeight.ToString("0.###", CultureInfo.InvariantCulture))
        dt.Rows.Add("prefix", If(prefix, ""))
        dt.Rows.Add("precision", If(precision, "0.0"))
        Return dt
    End Function

    Private Function ParseKeyValueTable(text As String) As DataTable
        Dim dt As New DataTable()
        dt.Columns.Add("键", GetType(String))
        dt.Columns.Add("值", GetType(String))
        For Each ln As String In SplitTextLines(text)
            Dim line As String = ln.Trim()
            If line = "" Then Continue For
            Dim f As List(Of String) = SplitCsvLine(ln)
            If f.Count < 2 Then Continue For
            Dim k As String = f(0).Trim().TrimStart(ChrW(&HFEFF))
            If k = "键" OrElse k = "" Then Continue For
            dt.Rows.Add(k, f(1))
        Next
        Return dt
    End Function

    Private Function SplitTextLines(text As String) As String()
        If String.IsNullOrEmpty(text) Then Return New String() {}
        Return text.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf).Split(New Char() {ControlChars.Lf})
    End Function

    ''' <summary>按每条不超过 80 字符分块写入 Xrecord（避免 DXF 字符串 255 字节限制，中文按双字节也安全）。</summary>
    Private Sub WriteXRecordText(tr As Transaction, dict As DBDictionary, key As String, text As String)
        Dim vals As New List(Of TypedValue)()
        If String.IsNullOrEmpty(text) Then
            vals.Add(New TypedValue(1, ""))
        Else
            For i As Integer = 0 To text.Length - 1 Step XREC_CHUNK_CHARS
                Dim len As Integer = Math.Min(XREC_CHUNK_CHARS, text.Length - i)
                vals.Add(New TypedValue(1, text.Substring(i, len)))
            Next
        End If
        Dim rb As New ResultBuffer(vals.ToArray())
        If dict.Contains(key) Then
            Dim rec As Xrecord = CType(tr.GetObject(dict.GetAt(key), OpenMode.ForWrite), Xrecord)
            rec.Data = rb
        Else
            Dim rec As New Xrecord()
            rec.Data = rb
            dict.SetAt(key, rec)
            tr.AddNewlyCreatedDBObject(rec, True)
        End If
    End Sub

    Private Function ReadXRecordText(tr As Transaction, entId As ObjectId, key As String) As String
        Try
            Dim ent As Entity = TryCast(tr.GetObject(entId, OpenMode.ForRead), Entity)
            If ent Is Nothing OrElse ent.ExtensionDictionary.IsNull Then Return Nothing
            Dim dict As DBDictionary = TryCast(tr.GetObject(ent.ExtensionDictionary, OpenMode.ForRead), DBDictionary)
            If dict Is Nothing OrElse Not dict.Contains(key) Then Return Nothing
            Dim rec As Xrecord = TryCast(tr.GetObject(dict.GetAt(key), OpenMode.ForRead), Xrecord)
            If rec Is Nothing OrElse rec.Data Is Nothing Then Return Nothing
            Dim sb As New StringBuilder()
            For Each tv As TypedValue In rec.Data.AsArray()
                If tv.TypeCode = 1 AndAlso tv.Value IsNot Nothing Then sb.Append(Convert.ToString(tv.Value))
            Next
            Return sb.ToString()
        Catch
            Return Nothing
        End Try
    End Function

End Module