Imports System.Data
Imports netDxf.Entities

''' <summary>
''' 隧洞工程量计算：口径完全沿用旧独立程序 Module_strcture.vb，仅基于已生成的离屏断面实体取长度/半径。
''' </summary>
Public Class TunnelQuantityCalculator

    Private ReadOnly P As TunnelParams
    Private ReadOnly BuilderData As TunnelDxfBuilder
    Private ReadOnly S As Double

    Private Sub New(parameters As TunnelParams, builder As TunnelDxfBuilder)
        P = parameters
        BuilderData = builder
        S = If(builder.ExposedScaleRatio > 0, builder.ExposedScaleRatio, 20.0)
    End Sub

    Public Shared Function CreateRows(parameters As TunnelParams, builder As TunnelDxfBuilder) As DataTable
        Dim calculator As New TunnelQuantityCalculator(parameters, builder)
        Return calculator.BuildDataTable()
    End Function

    Private Function BuildDataTable() As DataTable
        Dim dt As New DataTable("TunnelQuantities")
        dt.Columns.Add("项目名称", GetType(String))
        dt.Columns.Add("单位", GetType(String))
        dt.Columns.Add("数量", GetType(Double))
        dt.Columns.Add("备注", GetType(String))

        Dim excavation As Double = CalculateExcavation()
        Dim meshLength As Double
        Dim meshWeight As Double
        Dim frameLength As Double = 0.0
        Dim frameWeightPerFrame As Double = 0.0
        Dim frameWeightPerMeter As Double = 0.0
        Dim padWeightPerFrame As Double = 0.0
        Dim padWeightPerMeter As Double = 0.0
        Dim connectingCount As Double = 0.0
        Dim connectingWeightPerMeter As Double = 0.0
        Dim lining2 As Double = 0.0
        Dim lining2Arc As Double = 0.0
        Dim lining2Wall As Double = 0.0
        Dim lining2Floor As Double = 0.0
        Dim lining2Steel As Double = 0.0
        Dim formwork As Double = 0.0
        Dim cushion As Double = 0.0
        Dim backfill As Double = 0.0
        Dim backfillPvc As Double = 0.0
        Dim waterstop As Double = 0.0
        Dim waterstopPerMeter As Double = 0.0
        Dim hdpe As Double = 0.0
        Dim hdpePerMeter As Double = 0.0

        If P.TypeTunnelExcavation = 0 Then
            AddRow(dt, "石方洞挖", "m³", excavation, String.Empty)
        End If

        If P.Thickness1 <> 0 Then
            Dim shotcrete = CalculateShotcrete(meshLength, meshWeight)
            AddRow(dt, P.Thickness1 * 100.0 & "cm厚" & P.Thickness1Name, "m³", shotcrete, String.Empty)
            If P.TypeSteelMesh <> 0 Then
                AddRow(dt, "挂网钢筋" & MeshName, "kg", meshWeight, "周长" & Round3(meshLength) & "m")
            End If
        End If

        If P.TypeSteelFrame <> 0 Then
            CalculateSteelFrame(frameLength, frameWeightPerFrame, frameWeightPerMeter, padWeightPerFrame, padWeightPerMeter,
                                connectingCount, connectingWeightPerMeter)
            AddRow(dt, FrameName & "拱架", "kg", frameWeightPerMeter,
                   "单个钢拱架长度" & Round3(frameLength) & "m，布置比例为" & P.SteelFrameRatio)
            AddRow(dt, FrameName & "拱架", "kg", padWeightPerMeter,
                   "钢垫板，单个钢拱架的钢垫板重量" & Round3(padWeightPerFrame) & "kg")
            AddRow(dt, "拱架连接钢筋", "kg", connectingWeightPerMeter,
                   "连接钢筋数量(单个钢拱架)为" & connectingCount & "根")
        End If

        CalculateLining2(lining2, lining2Arc, lining2Wall, lining2Floor, lining2Steel)
        If P.TypeThickness2 = 0 Then
            AddRow(dt, P.Thickness2Name, "m³", lining2, String.Empty)
        ElseIf P.TypeThickness2 = 1 Then
            AddRow(dt, P.Thickness2Name & "(顶拱)", "m³", lining2Arc, String.Empty)
            AddRow(dt, P.Thickness2Name & "(边墙)", "m³", lining2Wall, String.Empty)
            AddRow(dt, P.Thickness2Name & "(底板)", "m³", lining2Floor, String.Empty)
        End If

        AddRow(dt, "二衬钢筋制安", "kg", lining2Steel, "配筋量" & P.SteelWeightPerVolume & "kg/m³")
        formwork = CalculateFormwork()
        AddRow(dt, "二衬钢模板", "m²", formwork, String.Empty)

        If P.ThicknessCushionLayer <> 0 Then
            cushion = (P.Width + P.Thickness2 * 2.0 + P.Deformation * 2.0) * P.ThicknessCushionLayer
            AddRow(dt, P.CushionLayerName, "m³", cushion, String.Empty)
        End If

        AddPipeRows(dt)

        If P.BackfillgroutNumberSingleSection <> 0 Then
            backfill = CalculateBackfill()
            backfillPvc = SafeDivide(P.BackfillgroutNumberSingleSection, P.BackfillgroutSpacing) * P.BackfillgroutLengthBuiltinSingle
            AddRow(dt, "回填灌浆", "m²", backfill, "灌浆范围" & P.BackfillgroutAngle & "°")
            AddRow(dt, "回灌预埋PVC管φ5cm", "m", backfillPvc, String.Empty)
        End If

        AddAnchorRows(dt)

        If P.TypeSteelFrame <> 0 Then
            Dim anchorLock As Double = SafeDivide(P.AnchorNumberLock, P.SteelFrameSpacing) * P.SteelFrameRatio
            AddRow(dt, P.AnchorNameLock, "根", anchorLock, "锁脚锁腰")
        End If

        AddConsolidationRows(dt)
        AddDrainRows(dt)

        waterstop = CalculateWaterstop()
        waterstopPerMeter = SafeDivide(waterstop, P.TunnelSectionLength)
        hdpe = lining2
        hdpePerMeter = SafeDivide(hdpe, P.TunnelSectionLength)
        AddRow(dt, P.WaterStopName, "m", waterstopPerMeter, "单根长度" & Round3(waterstop) & "m")
        AddRow(dt, "高密度聚乙烯泡沫板", "m²", hdpePerMeter, "单个伸缩缝面积" & Round3(hdpe) & "m²")

        Return dt
    End Function

    Private Function CalculateExcavation() As Double
        Dim wallHeight As Double = PolylineLength(BuilderData.ExcavationLeftPolyline)
        Dim radius As Double = If(BuilderData.ExcavationArc IsNot Nothing, BuilderData.ExcavationArc.Radius, 0.0)
        Return TunnelArea(wallHeight, radius, BuilderData.ExposedAngle2) / (S * S)
    End Function

    Private Function CalculateShotcrete(ByRef meshLength As Double, ByRef meshWeight As Double) As Double
        Dim arcLining1 As Double = ArcLength(BuilderData.Lining1Arc)
        Dim arcExcav As Double = ArcLength(BuilderData.ExcavationArc)
        Dim arcSegmentLength As Double = 0.5 * (arcLining1 + arcExcav) / S
        Dim wallLength As Double = PolylineLength(BuilderData.ExcavationLeftPolyline) / S
        meshLength = arcSegmentLength + 2.0 * wallLength
        meshWeight = meshLength * MeshDensity
        Return P.Thickness1 * meshLength
    End Function

    Private Sub CalculateSteelFrame(ByRef frameLength As Double, ByRef frameWeightPerFrame As Double,
                                    ByRef frameWeightPerMeter As Double, ByRef padWeightPerFrame As Double,
                                    ByRef padWeightPerMeter As Double, ByRef connectingCount As Double,
                                    ByRef connectingWeightPerMeter As Double)
        frameLength = (PolylineLength(BuilderData.SteelFrameLeftPolyline) +
                       PolylineLength(BuilderData.SteelFrameRightPolyline) +
                       ArcLength(BuilderData.SteelFrameArc)) / S
        frameWeightPerFrame = frameLength * FrameDensity
        frameWeightPerMeter = SafeDivide(frameWeightPerFrame, P.SteelFrameSpacing) * P.SteelFrameRatio
        padWeightPerFrame = P.SteelPadNumber * P.SteelPadWeightSingle
        padWeightPerMeter = SafeDivide(padWeightPerFrame, P.SteelFrameSpacing) * P.SteelFrameRatio

        connectingCount = Math.Ceiling(frameLength)
        Dim connectingDensity As Double = RebarDensity(P.DiameterConnectingSteelBar)
        Dim connectingLengthPerBar As Double = P.SteelFrameSpacing
        connectingWeightPerMeter = connectingCount * connectingDensity * connectingLengthPerBar /
                                   P.SteelFrameSpacing * P.SteelFrameRatio
    End Sub

    Private Sub CalculateLining2(ByRef total As Double, ByRef arc As Double, ByRef wall As Double,
                                 ByRef floor As Double, ByRef steelWeight As Double)
        Dim area1 As Double = TunnelArea(P.Height, BuilderData.ArchRadiusDrawing / S, P.AngleTop)
        Dim wallHeight3 As Double = P.Height + P.Thickness2 + BuilderData.Yy1Drawing / S
        Dim radius3 As Double = (BuilderData.ArchRadiusDrawing + P.Thickness2 * S) / S
        Dim area3 As Double = TunnelArea(wallHeight3, radius3, BuilderData.ExposedAngle1)
        total = area3 - area1
        floor = (P.Thickness2 * 2.0 + P.Width) * P.Thickness2
        wall = P.Height * P.Thickness2 * 2.0
        arc = total - floor - wall
        steelWeight = P.SteelWeightPerVolume * total
    End Sub

    Private Function CalculateFormwork() As Double
        Return PolylineLength(BuilderData.InnerPolyline) / S + ArcLength(BuilderData.InnerArc) / S - P.Width
    End Function

    Private Function CalculateBackfill() As Double
        Return P.BackfillgroutAngle / 360.0 * Math.PI * BuilderData.ExcavationArc.Radius * 2.0 / S
    End Function

    Private Function CalculateWaterstop() As Double
        Return PolylineLength(BuilderData.WaterstopPolyline) / S + ArcLength(BuilderData.WaterstopArc) / S
    End Function

    Private Sub AddPipeRows(dt As DataTable)
        Dim pipeQuantity As Double = 0.0
        Dim groutingVolume As Double = 0.0

        Select Case P.PipeType
            Case 1
                pipeQuantity = SafeDivide(P.PipeNumber, P.PipeSpacing) * P.PipeLengthSingleValue
                groutingVolume = P.PipeGroutingVolumePerMeter * pipeQuantity
                AddRow(dt, P.PipeName, "m", pipeQuantity, "超前小导管")
                AddRow(dt, "超前小导管注浆", "m³", groutingVolume, "小导管注浆" & P.PipeGroutingVolumePerMeter & "m³/m")
            Case 2
                pipeQuantity = SafeDivide(P.PipeNumber, P.PipeSpacing)
                groutingVolume = P.PipeGroutingVolumePerMeter * pipeQuantity
                AddRow(dt, P.PipeName, "根", pipeQuantity, "超前锚杆")
            Case 3
                pipeQuantity = P.PipeNumber
                AddRow(dt, P.PipeName, "m", pipeQuantity, "管棚")
        End Select
    End Sub

    Private Sub AddAnchorRows(dt As DataTable)
        If P.AnchorTopNumber = 0 Then Return

        Dim anchorTop As Double = 0.0
        If P.TypeAnchorTop = 1 Then
            anchorTop = (P.AnchorTopNumber + P.AnchorTopNumber - 1.0) / P.AnchorSpacing
            AddRow(dt, P.AnchorNameSystematic, "根", anchorTop, "顶拱，梅花形布置")
        ElseIf P.TypeAnchorTop = 2 Then
            anchorTop = P.AnchorTopNumber / P.AnchorSpacing
            AddRow(dt, P.AnchorNameSystematic, "根", anchorTop, "顶拱，矩形布置")
        End If

        Dim anchorWall As Double = 0.0
        If P.TypeAnchorWall = 1 Then
            anchorWall = (P.AnchorNumberWall + P.AnchorNumberWall - 1.0) * 0.5 / P.AnchorSpacing
            AddRow(dt, P.AnchorNameSystematic, "根", anchorWall, "直墙，梅花形布置")
        ElseIf P.TypeAnchorWall = 2 Then
            anchorWall = P.AnchorNumberWall / P.AnchorSpacing
            AddRow(dt, P.AnchorNameSystematic, "根", anchorWall, "直墙，矩形布置")
        End If
    End Sub

    Private Sub AddConsolidationRows(dt As DataTable)
        If P.TypeQtyConsolidationGrouting <> 1 AndAlso P.TypeQtyConsolidationGrouting <> 2 Then Return

        Dim numberPerSection As Double = SafeDivide(P.ConsolidationGroutingNumberSingleSection, P.ConsolidationGroutingSpacing)
        Dim lengthRock As Double = P.ConsolidationGroutingDrillRockSingle * numberPerSection
        Dim lengthConcrete As Double = P.ConsolidationGroutingDrillConcreteSingle * numberPerSection
        Dim lengthBuiltin As Double = P.ConsolidationGroutingLengthBuiltinSingle * numberPerSection

        If P.TypeQtyConsolidationGrouting = 1 Then
            AddRow(dt, "固结灌浆长度", "m", lengthRock, "钻砼")
            AddRow(dt, "固结灌浆基岩钻孔φ5cm", "m", lengthRock, String.Empty)
            AddRow(dt, "固结灌浆砼钻孔φ5cm", "m", lengthConcrete, String.Empty)
        Else
            AddRow(dt, "固结灌浆长度", "m", lengthRock, "预埋PVC灌浆孔")
            AddRow(dt, "固结灌浆基岩钻孔φ5cm", "m", lengthRock, String.Empty)
            AddRow(dt, "固结灌浆预埋PVC管φ5cm", "m", lengthBuiltin, String.Empty)
        End If
    End Sub

    Private Sub AddDrainRows(dt As DataTable)
        If P.DrainPipeNumberSingleSection = 0 Then Return

        Dim drainPipe As Double = SafeDivide(P.DrainPipeNumberSingleSection, P.DrainPipeSpacing) * P.DrainPipeLengthSingle
        Dim drillRock As Double = SafeDivide(P.DrainPipeNumberSingleSection, P.DrainPipeSpacing) * P.DrainPipeLengthDrillSingle
        Dim builtin As Double = SafeDivide(P.DrainPipeNumberSingleSection, P.DrainPipeSpacing) * P.DrainPipeLengthBuiltinSingle
        Dim geotextile As Double = SafeDivide(P.DrainPipeNumberSingleSection, P.DrainPipeSpacing) * 0.3 * 0.3

        AddRow(dt, "排水管φ5cm", "m", drainPipe, String.Empty)
        AddRow(dt, "排水管岩石钻孔φ5cm", "m", drillRock, String.Empty)
        AddRow(dt, "衬砌内排水管预埋PCV管φ7.5cm", "m", builtin, String.Empty)
        AddRow(dt, P.GeotextileName, "m²", geotextile, String.Empty)
    End Sub

    Private Shared Sub AddRow(dt As DataTable, name As String, unit As String, quantity As Double, remark As String)
        dt.Rows.Add(name, unit, Round3(quantity), remark)
    End Sub

    Private Shared Function Round3(value As Double) As Double
        Return Math.Round(value, 3, MidpointRounding.AwayFromZero)
    End Function

    Private Shared Function SafeDivide(numerator As Double, denominator As Double) As Double
        If Math.Abs(denominator) < 1.0E-12 Then Return 0.0
        Return numerator / denominator
    End Function

    Private Shared Function TunnelArea(wallHeight As Double, radius As Double, angleDegrees As Double) As Double
        If radius <= 0 OrElse wallHeight <= 0 Then Return 0.0
        Dim chordLength As Double = 2.0 * radius * Math.Sin(angleDegrees / 2.0 * Math.PI / 180.0)
        Dim rectangleArea As Double = chordLength * wallHeight
        Dim sectorArea As Double = Math.PI * radius * radius * angleDegrees / 360.0
        Dim triangleArea As Double = 0.5 * radius * radius * Math.Sin(angleDegrees * Math.PI / 180.0)
        Return rectangleArea + sectorArea - triangleArea
    End Function

    Private Shared Function PolylineLength(polyline As Polyline2D) As Double
        If polyline Is Nothing OrElse polyline.Vertexes.Count < 2 Then Return 0.0

        Dim length As Double = 0.0
        For i As Integer = 0 To polyline.Vertexes.Count - 2
            Dim current = polyline.Vertexes(i).Position
            Dim [next] = polyline.Vertexes(i + 1).Position
            length += Math.Sqrt(([next].X - current.X) ^ 2 + ([next].Y - current.Y) ^ 2)
        Next

        If polyline.IsClosed Then
            Dim first = polyline.Vertexes(0).Position
            Dim last = polyline.Vertexes(polyline.Vertexes.Count - 1).Position
            length += Math.Sqrt((first.X - last.X) ^ 2 + (first.Y - last.Y) ^ 2)
        End If

        Return length
    End Function

    Private Shared Function ArcLength(arc As Arc) As Double
        If arc Is Nothing Then Return 0.0
        Dim sweepAngle As Double = arc.EndAngle - arc.StartAngle
        If sweepAngle < 0 Then sweepAngle += 360.0
        Return arc.Radius * sweepAngle * Math.PI / 180.0
    End Function

    Private ReadOnly Property MeshDensity As Double
        Get
            Select Case P.TypeSteelMesh
                Case 1 : Return 2.96
                Case 2 : Return 2.22
                Case 3 : Return 5.267
                Case 4 : Return 3.95
                Case Else : Return 0.0
            End Select
        End Get
    End Property

    Private ReadOnly Property MeshName As String
        Get
            Select Case P.TypeSteelMesh
                Case 0 : Return "不挂网"
                Case 1 : Return "Φ6@150×150"
                Case 2 : Return "Φ6@200×200"
                Case 3 : Return "Φ8@150×150"
                Case 4 : Return "Φ8@200×200"
                Case Else : Return String.Empty
            End Select
        End Get
    End Property

    Private ReadOnly Property FrameDensity As Double
        Get
            Select Case P.TypeSteelFrame
                Case 1 : Return 14.2
                Case 2 : Return 16.9
                Case 3 : Return 20.5
                Case 4 : Return 24.1
                Case Else : Return 0.0
            End Select
        End Get
    End Property

    Private ReadOnly Property FrameName As String
        Get
            Select Case P.TypeSteelFrame
                Case 1 : Return "12#工字钢"
                Case 2 : Return "14#工字钢"
                Case 3 : Return "16#工字钢"
                Case 4 : Return "18#工字钢"
                Case Else : Return String.Empty
            End Select
        End Get
    End Property

    Private Shared Function RebarDensity(diameter As Integer) As Double
        Select Case diameter
            Case 6 : Return 0.222
            Case 8 : Return 0.395
            Case 10 : Return 0.617
            Case 12 : Return 0.888
            Case 14 : Return 1.21
            Case 16 : Return 1.58
            Case 18 : Return 2.0
            Case 20 : Return 2.47
            Case 22 : Return 2.98
            Case 25 : Return 3.85
            Case Else : Return 0.0
        End Select
    End Function
End Class
