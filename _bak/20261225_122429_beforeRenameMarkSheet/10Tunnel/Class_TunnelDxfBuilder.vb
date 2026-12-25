Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports netDxf
Imports netDxf.Entities
Imports netDxf.Tables

''' <summary>
''' 按旧隧洞程序的 NetDXF 几何口径生成离屏 DXF 文档；本类不直接写当前 CAD 图纸。
''' 生成结果由命令层写入临时 DXF，再通过侧库 DxfIn + Database.Insert 粘贴到当前图纸。
''' </summary>
Public Class TunnelDxfBuilder

    Private ReadOnly P As TunnelParams
    Private ReadOnly S As Double
    Private ReadOnly W As Double
    Private ReadOnly H As Double
    Private ReadOnly T2 As Double
    Private ReadOnly T1 As Double
    Private ReadOnly Def As Double
    Private ReadOnly Cushion As Double
    Private ReadOnly WaterStop As Double

    Private ArchRadius As Double
    Private YRadius As Double
    Private CenterY As Double
    Private Angle1 As Double
    Private Angle2 As Double
    Private Angle2A As Double
    Private Angle3 As Double
    Private AngleWaterStop As Double
    Private Yy1 As Double
    Private Yy2 As Double
    Private Yy3 As Double
    Private Yy4 As Double
    Private YyWaterStop As Double
    Private PolyWaterstop As Polyline2D
    Private ArcWaterstop As Arc
    Private ReportLineCount As Integer
    Private PolyInner As Polyline2D
    Private PolyLining1 As Polyline2D
    Private PolyLining2 As Polyline2D
    Private PolyExcavLeft As Polyline2D
    Private PolyExcavRight As Polyline2D
    Private PolyFrameLeft As Polyline2D
    Private PolyFrameRight As Polyline2D
    Private ArcInner As Arc
    Private ArcLining1 As Arc
    Private ArcLining2 As Arc
    Private ArcExcav As Arc
    Private ArcFrame As Arc

    Private Const DimTextHeight As Double = 2.5
    Private Const NoteTextHeight As Double = 3.5
    Private Const TextFontFile As String = "simsun.ttc"
    Private Const TextFontFamilyName As String = "宋体"
    Private Const PlaceholderFontFile As String = "simhei.ttf"

    Public Sub New(parameters As TunnelParams)
        P = parameters
        S = If(parameters.ScaleRatio > 0, parameters.ScaleRatio, 20.0)
        W = parameters.Width * S
        H = parameters.Height * S
        T2 = parameters.Thickness2 * S
        T1 = parameters.Thickness1 * S
        Def = parameters.Deformation * S
        Cushion = parameters.ThicknessCushionLayer * S
        WaterStop = parameters.DistanceWaterStop * S

        ArchRadius = (W / 2.0) / Math.Sin(parameters.AngleTop / 2.0 * Math.PI / 180.0)
        YRadius = ArchRadius * Math.Cos(parameters.AngleTop / 2.0 * Math.PI / 180.0)
        CenterY = H - YRadius

        Angle1 = CallAngle(W + 2.0 * T2, ArchRadius + T2)
        Angle2 = CallAngle(W + 2.0 * T2 + 2.0 * T1 + 2.0 * Def, ArchRadius + T2 + T1 + Def)
        Angle2A = CallAngle(W + 2.0 * T2 + 2.0 * Def, ArchRadius + T2 + Def)
        Angle3 = CallAngle(W + 2.0 * T2 + T1 + 2.0 * Def, ArchRadius + T2 + 0.5 * T1 + Def)
        AngleWaterStop = CallAngle(W + T2, ArchRadius + T2 * 0.5)

        Yy1 = (ArchRadius + T2) * Math.Cos(Angle1 / 2.0 * Math.PI / 180.0) - YRadius
        Yy2 = (ArchRadius + T2 + T1 + Def) * Math.Cos(Angle2 / 2.0 * Math.PI / 180.0) - YRadius
        Yy3 = (ArchRadius + T2 + 0.5 * T1 + Def) * Math.Cos(Angle3 / 2.0 * Math.PI / 180.0) - YRadius
        Yy4 = (ArchRadius + T2 + Def) * Math.Cos(Angle2A / 2.0 * Math.PI / 180.0) - YRadius
        YyWaterStop = (ArchRadius + T2 * 0.5) * Math.Cos(AngleWaterStop / 2.0 * Math.PI / 180.0) - YRadius
    End Sub

    Public Function Build() As DxfDocument
        Dim doc As New DxfDocument()
        DrawContours(doc)
        DrawArcs(doc)
        DrawTopAnchors(doc)
        DrawLockAnchors(doc)
        DrawPipes(doc)
        AddConcreteHatch(doc)
        AddDimensions(doc)
        AddNoteText(doc)
        Return doc
    End Function

    Public Sub GetBounds(ByRef minX As Double, ByRef minY As Double, ByRef maxX As Double, ByRef maxY As Double)
        Dim sideX As Double = W / 2.0 + T2 + T1 + Def + 2.0 * T2 + T1
        minX = -sideX
        maxX = sideX + W
        minY = -T2 - Cushion - 3.0 * S - NoteTextHeight * ReportLineCount
        maxY = H + Yy2 + T1 + S
    End Sub

    Private Sub DrawContours(doc As DxfDocument)
        PolyInner = New Polyline2D(New List(Of Vector2) From {
            New Vector2(-W / 2.0, H), New Vector2(-W / 2.0, 0),
            New Vector2(W / 2.0, 0), New Vector2(W / 2.0, H)})

        PolyLining2 = New Polyline2D(New List(Of Vector2) From {
            New Vector2(-(W / 2.0 + T2), H + Yy1), New Vector2(-(W / 2.0 + T2), -T2),
            New Vector2((W / 2.0 + T2), -T2), New Vector2((W / 2.0 + T2), H + Yy1)})

        PolyLining1 = New Polyline2D(New List(Of Vector2) From {
            New Vector2(-(W / 2.0 + T2 + Def), H + Yy4),
            New Vector2(-(W / 2.0 + T2 + Def), -T2 - Cushion),
            New Vector2((W / 2.0 + T2 + Def), -T2 - Cushion),
            New Vector2((W / 2.0 + T2 + Def), H + Yy4)})

        PolyExcavLeft = New Polyline2D(New List(Of Vector2) From {
            New Vector2(-(W / 2.0 + T2 + T1 + Def), H + Yy2),
            New Vector2(-(W / 2.0 + T2 + T1 + Def), -T2 - Cushion)})

        PolyExcavRight = New Polyline2D(New List(Of Vector2) From {
            New Vector2((W / 2.0 + T2 + T1 + Def), -T2 - Cushion),
            New Vector2((W / 2.0 + T2 + T1 + Def), H + Yy2)})

        doc.Entities.Add(PolyInner)
        doc.Entities.Add(PolyLining1)
        doc.Entities.Add(PolyLining2)
        doc.Entities.Add(PolyExcavLeft)
        doc.Entities.Add(PolyExcavRight)

        If P.TypeSteelFrame <> 0 Then
            PolyFrameLeft = New Polyline2D(New List(Of Vector2) From {
                New Vector2(-(W / 2.0 + T2 + T1 / 2.0 + Def), H + Yy3),
                New Vector2(-(W / 2.0 + T2 + T1 / 2.0 + Def), -T2 - Cushion)})
            PolyFrameRight = New Polyline2D(New List(Of Vector2) From {
                New Vector2((W / 2.0 + T2 + T1 / 2.0 + Def), -T2 - Cushion),
                New Vector2((W / 2.0 + T2 + T1 / 2.0 + Def), H + Yy3)})
            PolyFrameLeft.Color = AciColor.Red
            PolyFrameRight.Color = AciColor.Red
            doc.Entities.Add(PolyFrameLeft)
            doc.Entities.Add(PolyFrameRight)
        End If

        If Cushion <> 0 Then
            doc.Entities.Add(New Polyline2D(New List(Of Vector2) From {
                New Vector2(-(W / 2.0 + T2 + Def), -T2),
                New Vector2((W / 2.0 + T2 + Def), -T2)}))
        End If

        doc.Entities.Add(New Polyline2D(New List(Of Vector2) From {
            New Vector2(-(W / 2.0 + T2 + Def + T1), -T2 - Cushion),
            New Vector2(-(W / 2.0 + T2 + Def), -T2 - Cushion)}))
        doc.Entities.Add(New Polyline2D(New List(Of Vector2) From {
            New Vector2((W / 2.0 + T2 + Def + T1), -T2 - Cushion),
            New Vector2((W / 2.0 + T2 + Def), -T2 - Cushion)}))

        ' 旧程序止水带轮廓不加入图纸，但保留对象供后续止水带长度/算量沿用原口径。
        PolyWaterstop = New Polyline2D(New List(Of Vector2) From {
            New Vector2(-W / 2.0 - WaterStop, H + YyWaterStop),
            New Vector2(-W / 2.0 - WaterStop, -WaterStop),
            New Vector2(W / 2.0 + WaterStop, -WaterStop),
            New Vector2(W / 2.0 + WaterStop, H + YyWaterStop)})
    End Sub

    Private Sub DrawArcs(doc As DxfDocument)
        ArcInner = New Arc(New Vector2(0, CenterY), ArchRadius,
            (180.0 - P.AngleTop) / 2.0, 90.0 + P.AngleTop / 2.0)
        ArcLining1 = New Arc(New Vector2(0, CenterY), ArchRadius + T2 + Def,
            (180.0 - Angle2A) / 2.0, 90.0 + Angle2A / 2.0)
        ArcLining2 = New Arc(New Vector2(0, CenterY), ArchRadius + T2,
            (180.0 - Angle1) / 2.0, 90.0 + Angle1 / 2.0)
        ArcExcav = New Arc(New Vector2(0, CenterY), ArchRadius + T2 + T1 + Def,
            (180.0 - Angle2) / 2.0, 90.0 + Angle2 / 2.0)

        doc.Entities.Add(ArcInner)
        doc.Entities.Add(ArcLining1)
        doc.Entities.Add(ArcLining2)
        doc.Entities.Add(ArcExcav)

        If P.TypeSteelFrame <> 0 Then
            ArcFrame = New Arc(New Vector2(0, CenterY),
                ArchRadius + T2 + T1 * 0.5 + Def,
                (180.0 - Angle3) / 2.0, 90.0 + Angle3 / 2.0)
            ArcFrame.Color = AciColor.Red
            doc.Entities.Add(ArcFrame)
        End If

        ' 旧程序止水带圆弧不加入图纸，但保留对象供后续止水带长度/算量沿用原口径。
        ArcWaterstop = New Arc(New Vector2(0, CenterY), ArchRadius + WaterStop,
            (180.0 - AngleWaterStop) / 2.0, 90.0 + AngleWaterStop / 2.0)
    End Sub

    Private Sub DrawTopAnchors(doc As DxfDocument)
        If P.TypeAnchorTop = 0 Then Return

        If P.AnchorTopNumber <> 0 Then
            Dim n As Integer = P.AnchorTopNumber
            Dim lStart As Double = ArchRadius + T2 + Def
            Dim lEnd As Double = ArchRadius + T2 + T1 + Def + 2.0 * T2
            Dim angStart As Double = (180.0 - P.AnchorAngle) / 2.0

            For i As Integer = 0 To n - 1
                Dim ang As Double = If(n > 1, angStart + i * P.AnchorAngle / (n - 1), angStart)
                AddTopAnchor(doc, ang, lStart, lEnd, Nothing)
            Next

            If P.TypeAnchorTop = 1 AndAlso n > 1 Then
                Dim dashed As Linetype = LoadDashed(doc)
                For i As Integer = 0 To n - 2
                    Dim ang As Double = angStart + P.AnchorAngle / (n - 1) * 0.5 + i * P.AnchorAngle / (n - 1)
                    AddTopAnchor(doc, ang, lStart, lEnd, dashed)
                Next
            End If
        End If

        ' 旧程序中直墙锚杆挂在顶拱系统锚杆条件块内；保持原口径，不在此处另开条件。
        DrawWallAnchors(doc)
    End Sub

    Private Sub AddTopAnchor(doc As DxfDocument, angDeg As Double, lStart As Double, lEnd As Double, dashed As Linetype)
        Dim rad As Double = angDeg * Math.PI / 180.0
        Dim x1 As Double = -lStart * Math.Cos(rad)
        Dim y1 As Double = CenterY + lStart * Math.Sin(rad)
        Dim x2 As Double = -lEnd * Math.Cos(rad)
        Dim y2 As Double = CenterY + lEnd * Math.Sin(rad)
        Dim anchor As New Polyline2D(New List(Of Vector2) From {New Vector2(x1, y1), New Vector2(x2, y2)})
        If dashed IsNot Nothing Then
            anchor.Linetype = dashed
            anchor.LinetypeScale = 1.0
            anchor.LinetypeGeneration = True
        End If
        doc.Entities.Add(anchor)
    End Sub

    Private Sub DrawWallAnchors(doc As DxfDocument)
        If P.AnchorNumberWall <= 1 Then Return
        Dim numSide As Double = Math.Round(P.AnchorNumberWall / 2.0, 0)
        If numSide <= 0 Then Return
        Dim dis As Double = H / numSide
        Dim len As Double = 2.0 * T2 + T1
        Dim rad As Double = P.AnchorWallAngle * Math.PI / 180.0
        Dim xLeft As Double = -(W / 2.0 + Def + T2)
        Dim xRight As Double = W / 2.0 + Def + T2

        For i As Integer = 0 To CInt(numSide) - 1
            Dim y1 As Double = dis / 2.0 + i * dis
            AddWallAnchor(doc, xLeft, y1, -len, rad, Nothing)
            AddWallAnchor(doc, xRight, y1, len, rad, Nothing)
        Next

        If P.TypeAnchorWall = 1 AndAlso numSide > 1 Then
            Dim dashed As Linetype = LoadDashed(doc)
            For m As Integer = 0 To CInt(numSide) - 2
                Dim y1 As Double = dis + m * dis
                AddWallAnchor(doc, xLeft, y1, -len, rad, dashed)
                AddWallAnchor(doc, xRight, y1, len, rad, dashed)
            Next
        End If
    End Sub

    Private Sub AddWallAnchor(doc As DxfDocument, x1 As Double, y1 As Double, len As Double,
                              rad As Double, dashed As Linetype)
        Dim x2 As Double = x1 + len * Math.Cos(rad)
        Dim y2 As Double = y1 - len * Math.Sin(rad)
        Dim anchor As New Polyline2D(New List(Of Vector2) From {New Vector2(x1, y1), New Vector2(x2, y2)})
        If dashed IsNot Nothing Then
            anchor.Linetype = dashed
            anchor.LinetypeScale = 1.0
            anchor.LinetypeGeneration = True
        End If
        doc.Entities.Add(anchor)
    End Sub

    Private Sub DrawLockAnchors(doc As DxfDocument)
        If P.DrawAnchorLock <> 1 OrElse P.AnchorNumberLock <= 1 Then Return
        Dim len As Double = 1.3 * (2.0 * T2 + T1)
        Dim rad As Double = P.AnchorLockAngle * Math.PI / 180.0
        Dim x1 As Double = W / 2.0 + Def + T2
        Dim y1 As Double = -T2 * 0.5
        Dim x2 As Double = x1 + len * Math.Cos(rad)
        Dim y2 As Double = y1 - len * Math.Sin(rad)
        doc.Entities.Add(New Polyline2D(New List(Of Vector2) From {New Vector2(x1, y1), New Vector2(x2, y2)}))
        doc.Entities.Add(New Polyline2D(New List(Of Vector2) From {New Vector2(-x1, y1), New Vector2(-x2, y2)}))
    End Sub

    Private Sub DrawPipes(doc As DxfDocument)
        If P.PipeNumber = 0 Then Return
        Dim len As Double = ArchRadius + T2 + T1 + Def + T1 * 1.2
        Dim angStart As Double = (180.0 - P.PipeAngle) / 2.0
        Dim t1Temp As Double = If(T1 <> 0, T1, T2 * 0.25)
        Dim radius As Double
        Select Case P.PipeType
            Case 1 : radius = t1Temp * 0.4
            Case 2 : radius = t1Temp * 0.2
            Case 3 : radius = t1Temp * 0.55
            Case Else : radius = 0
        End Select
        If radius <= 0 Then Return

        For i As Integer = 0 To P.PipeNumber - 1
            Dim ang As Double = If(P.PipeNumber > 1, angStart + i * P.PipeAngle / (P.PipeNumber - 1), angStart)
            Dim rad As Double = ang * Math.PI / 180.0
            Dim cx As Double = -len * Math.Cos(rad)
            Dim cy As Double = CenterY + len * Math.Sin(rad)
            doc.Entities.Add(New Circle(New Vector2(cx, cy), radius))
        Next
    End Sub

    Private Sub AddConcreteHatch(doc As DxfDocument)
        Dim asmDir As String = Path.GetDirectoryName(Me.GetType().Assembly.Location)
        Dim patCandidates As String() = {
            Path.Combine(asmDir, "钢筋混凝土.pat"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "钢筋混凝土.pat"),
            "钢筋混凝土.pat"}
        Dim patPath As String = patCandidates.FirstOrDefault(Function(p) File.Exists(p))
        If String.IsNullOrEmpty(patPath) Then Return

        Dim pattern As HatchPattern = HatchPattern.Load(patPath, "CONCRETE")
        If pattern Is Nothing Then Return

        Dim outerBoundary As New List(Of EntityObject) From {
            ArcLining2, PolyLining2}
        Dim islandBoundary As New List(Of EntityObject) From {
            ArcInner, PolyInner}

        Dim boundaryPaths As New List(Of HatchBoundaryPath) From {
            New HatchBoundaryPath(outerBoundary), New HatchBoundaryPath(islandBoundary)}
        pattern.Scale = 0.5
        pattern.Angle = 0.0
        doc.Entities.Add(New Hatch(pattern, boundaryPaths, False))
    End Sub

    ''' <summary>确保离屏 DXF 内存在本程序默认 HW_宋体 文字样式。</summary>
    Private Function EnsureTextStyle(doc As DxfDocument) As TextStyle
        Dim style As TextStyle = Nothing
        If doc.TextStyles.TryGetValue(TextHelper.StyleName, style) Then Return style

        ' netDxf 构造器和 FontFile 属性只允许 TTF/SHX，会拒绝 Windows 宋体 TTC；
        ' 先用可通过校验的占位 TTF 初始化对象，再直接写入宋体 TTC 后端字段。
        style = New TextStyle(TextHelper.StyleName, PlaceholderFontFile)
        Dim binding As System.Reflection.BindingFlags = System.Reflection.BindingFlags.NonPublic Or System.Reflection.BindingFlags.Instance
        style.GetType().GetField("file", binding).SetValue(style, TextFontFile)
        style.GetType().GetField("fontFamilyName", binding).SetValue(style, TextFontFamilyName)
        style.WidthFactor = TextHelper.WidthFactor
        doc.TextStyles.Add(style)
        Return style
    End Function

    Private Sub AddDimensions(doc As DxfDocument)
        Dim textStyle As TextStyle = EnsureTextStyle(doc)
        Dim dimStyle As New DimensionStyle("TunnelDim")
        dimStyle.TextStyle = textStyle
        dimStyle.TextHeight = DimTextHeight
        doc.DimensionStyles.Add(dimStyle)

        Dim len As Double = ArchRadius
        Dim xStartAngle As Double = -len * Math.Sin(P.AngleTop / 2.0 * Math.PI / 180.0)
        Dim yStartAngle As Double = len * Math.Cos(P.AngleTop / 2.0 * Math.PI / 180.0) + CenterY
        Dim xEndAngle As Double = len * Math.Sin(P.AngleTop / 2.0 * Math.PI / 180.0)
        Dim center As New Vector2(0, CenterY)
        Dim startAngle As New Vector2(xStartAngle, yStartAngle)
        Dim endAngle As New Vector2(xEndAngle, yStartAngle)

        Dim lineStart As New Line(center, endAngle)
        Dim lineEnd As New Line(center, startAngle)
        doc.Entities.Add(lineStart)
        doc.Entities.Add(lineEnd)
        doc.Entities.Add(New Angular3PointDimension(center, endAngle, startAngle, 5.0, dimStyle))

        Dim xCoords As Double()
        If Def = 0 Then
            xCoords = {-W / 2.0 - T2 - T1, -W / 2.0 - T2, -W / 2.0, W / 2.0,
                       W / 2.0 + T2, W / 2.0 + T2 + T1}
        Else
            xCoords = {-W / 2.0 - T2 - T1 - Def, -W / 2.0 - T2 - Def, -W / 2.0 - T2, -W / 2.0,
                       W / 2.0, W / 2.0 + T2, W / 2.0 + T2 + Def, W / 2.0 + T2 + T1 + Def}
        End If
        AddLinearXDimensions(doc, xCoords, -T2 - Cushion, dimStyle)

        Dim yCoords As Double()
        Dim dimX As Double = -W / 2.0 - T2 - T1 - Def
        If Cushion <> 0 Then
            If Def = 0 Then
                yCoords = {-T2 - Cushion, -T2, 0, H, H + ArchRadius - YRadius,
                           H + ArchRadius - YRadius + T2, H + ArchRadius - YRadius + T2 + T1}
            Else
                yCoords = {-T2 - Cushion, -T2, 0, H, H + ArchRadius - YRadius,
                           H + ArchRadius - YRadius + T2, H + ArchRadius - YRadius + T2 + Def,
                           H + ArchRadius - YRadius + T2 + Def + T1}
            End If
        Else
            If Def = 0 Then
                yCoords = {-T2, 0, H, H + ArchRadius - YRadius,
                           H + ArchRadius - YRadius + T2, H + ArchRadius - YRadius + T2 + T1}
            Else
                yCoords = {-T2, 0, H, H + Def, H + Def + ArchRadius - YRadius,
                           H + Def + ArchRadius - YRadius + T2, H + Def + ArchRadius - YRadius + T2 + T1}
            End If
        End If
        AddLinearYDimensions(doc, yCoords, dimX, dimStyle)
    End Sub

    Private Sub AddLinearXDimensions(doc As DxfDocument, xCoords As Double(), y As Double, dimStyle As DimensionStyle)
        For i As Integer = 0 To xCoords.Length - 2
            Dim line As New Line(New Vector2(xCoords(i), y), New Vector2(xCoords(i + 1), y))
            doc.Entities.Add(New LinearDimension(line, 0.3 * S, 180.0, dimStyle))
        Next
        Dim totalLine As New Line(New Vector2(xCoords(0), y), New Vector2(xCoords(xCoords.Length - 1), y))
        doc.Entities.Add(New LinearDimension(totalLine, 0.7 * S, 180.0, dimStyle))
    End Sub

    Private Sub AddLinearYDimensions(doc As DxfDocument, yCoords As Double(), x As Double, dimStyle As DimensionStyle)
        For i As Integer = 0 To yCoords.Length - 2
            Dim line As New Line(New Vector2(x, yCoords(i)), New Vector2(x, yCoords(i + 1)))
            doc.Entities.Add(New LinearDimension(line, 0.5 * S, -270.0, dimStyle))
        Next
        Dim totalLine As New Line(New Vector2(x, yCoords(0)), New Vector2(x, yCoords(yCoords.Length - 1)))
        doc.Entities.Add(New LinearDimension(totalLine, 0.9 * S, -270.0, dimStyle))
    End Sub

    Private Sub AddNoteText(doc As DxfDocument)
        Dim lines As New List(Of String)()
        If T1 <> 0 Then lines.Add($"{FormatNumber(T1 / S * 100)}cm厚{P.Thickness1Name.Trim()}")
        lines.Add($"{FormatNumber(T2 / S * 100)}cm厚模筑{P.Thickness2Name.Trim()}")
        If P.TypeAnchorTop <> 0 Then lines.Add($"系统锚杆：{P.AnchorNameSystematic}，间距{P.AnchorSpacing}m")
        If P.PipeType <> 0 AndAlso P.PipeNumber <> 0 Then
            lines.Add($"拱部{FormatNumber(P.PipeAngle)}°范围{P.PipeName}")
        End If

        Dim text As String = String.Join("\P", lines)
        Dim textStyle As TextStyle = EnsureTextStyle(doc)
        Dim mText As New MText(text, New Vector3(W / 2.0 + T2 + T1 + Def + S, H + Yy2, 0), NoteTextHeight)
        mText.Style = textStyle
        doc.Entities.Add(mText)
    End Sub

    ''' <summary>在断面下方追加工程量说明大段文字，沿用默认 HW_宋体 与 3.5 字高。</summary>
    Public Sub AddReportText(doc As DxfDocument, text As String)
        If String.IsNullOrWhiteSpace(text) Then Return

        ReportLineCount = If(text.Contains("\P"), text.Split({"\P"}, StringSplitOptions.None).Length, 1)
        Dim textStyle As TextStyle = EnsureTextStyle(doc)
        Dim mText As New MText(text, New Vector3(0.0, -T2 - Cushion - 3.0 * S, 0.0), NoteTextHeight)
        mText.Style = textStyle
        doc.Entities.Add(mText)
    End Sub

    Private Function LoadDashed(doc As DxfDocument) As Linetype
        Dim candidates As String() = {
            "C:\Program Files\ZWSOFT\ZWCAD\UserDataCache\zh-CN\Support\zwcad.lin",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZWSOFT\ZWCAD\2025\zh-CN\Support\zwcad.lin"),
            "acad.lin"}
        For Each linPath As String In candidates
            If Not String.IsNullOrEmpty(linPath) AndAlso (linPath = "acad.lin" OrElse File.Exists(linPath)) Then
                Dim lt As Linetype = Linetype.Load(linPath, "DASHED")
                If lt IsNot Nothing Then
                    doc.Linetypes.Add(lt)
                    Return lt
                End If
            End If
        Next
        Return Nothing
    End Function

    Public ReadOnly Property ExcavationLeftPolyline As Polyline2D
        Get
            Return PolyExcavLeft
        End Get
    End Property

    Public ReadOnly Property ExcavationRightPolyline As Polyline2D
        Get
            Return PolyExcavRight
        End Get
    End Property

    Public ReadOnly Property ExcavationArc As Arc
        Get
            Return ArcExcav
        End Get
    End Property

    Public ReadOnly Property InnerPolyline As Polyline2D
        Get
            Return PolyInner
        End Get
    End Property

    Public ReadOnly Property InnerArc As Arc
        Get
            Return ArcInner
        End Get
    End Property

    Public ReadOnly Property Lining1Polyline As Polyline2D
        Get
            Return PolyLining1
        End Get
    End Property

    Public ReadOnly Property Lining1Arc As Arc
        Get
            Return ArcLining1
        End Get
    End Property

    Public ReadOnly Property Lining2Polyline As Polyline2D
        Get
            Return PolyLining2
        End Get
    End Property

    Public ReadOnly Property Lining2Arc As Arc
        Get
            Return ArcLining2
        End Get
    End Property

    Public ReadOnly Property SteelFrameLeftPolyline As Polyline2D
        Get
            Return PolyFrameLeft
        End Get
    End Property

    Public ReadOnly Property SteelFrameRightPolyline As Polyline2D
        Get
            Return PolyFrameRight
        End Get
    End Property

    Public ReadOnly Property SteelFrameArc As Arc
        Get
            Return ArcFrame
        End Get
    End Property

    Public ReadOnly Property WaterstopPolyline As Polyline2D
        Get
            Return PolyWaterstop
        End Get
    End Property

    Public ReadOnly Property WaterstopArc As Arc
        Get
            Return ArcWaterstop
        End Get
    End Property

    Public ReadOnly Property ExposedScaleRatio As Double
        Get
            Return S
        End Get
    End Property

    Public ReadOnly Property ArchRadiusDrawing As Double
        Get
            Return ArchRadius
        End Get
    End Property

    Public ReadOnly Property ExposedAngle1 As Double
        Get
            Return Angle1
        End Get
    End Property

    Public ReadOnly Property ExposedAngle2 As Double
        Get
            Return Angle2
        End Get
    End Property

    Public ReadOnly Property Yy1Drawing As Double
        Get
            Return Yy1
        End Get
    End Property

    Public ReadOnly Property DrawingHeight As Double
        Get
            Return H
        End Get
    End Property

    Private Function CallAngle(chordLength As Double, radius As Double) As Double
        If radius <= 0 OrElse chordLength <= 0 Then Return 0.0
        Dim half As Double = Math.Asin(chordLength / (2.0 * radius))
        Return 2.0 * half * 180.0 / Math.PI
    End Function

    Private Function FormatNumber(v As Double) As String
        Return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
    End Function
End Class
