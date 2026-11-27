Imports System.Globalization
Imports System.IO
Imports System.Text.RegularExpressions

''' <summary>
''' 城门型隧洞参数：字段与原隧洞 JSON 输入项保持一致；未读取到的字段采用模板默认值。
''' </summary>
Public Class TunnelParams
    Public ScaleRatio As Double = 20.0
    Public Width As Double = 2.2
    Public Height As Double = 1.4
    Public AngleTop As Double = 180.0
    Public Thickness2 As Double = 0.3
    Public Thickness1 As Double = 0.1
    Public Deformation As Double = 0.0
    Public ThicknessCushionLayer As Double = 0.1
    Public AnchorTopNumber As Integer = 4
    Public AnchorAngle As Double = 160.0
    Public PipeNumber As Integer = 5
    Public PipeAngle As Double = 140.0

    Public AnchorSpacing As Double = 1.0
    Public TypeAnchorTop As Integer = 1
    Public TypeAnchorWall As Integer = 2
    Public AnchorWallAngle As Double = 5.0
    Public AnchorLockAngle As Double = 0.0
    Public AnchorNumberWall As Double = 4.0
    Public AnchorNumberLock As Double = 6.0
    Public DrawAnchorLock As Integer = 1

    Public TypeSteelMesh As Integer = 1
    Public TypeSteelFrame As Integer = 1
    Public SteelFrameSpacing As Double = 2.0
    Public SteelFrameRatio As Double = 1.0
    Public TunnelSectionLength As Double = 12.0
    Public DiameterConnectingSteelBar As Integer = 16
    Public SteelPadNumber As Double = 12.0
    Public SteelPadWeightSingle As Double = 16.0
    Public SteelWeightPerVolume As Double = 120.0
    Public TypeThickness2 As Integer = 0
    Public TypeTunnelExcavation As Integer = 0
    Public DistanceWaterStop As Double = 0.15
    Public PipeType As Integer = 2
    Public PipeSpacing As Double = 2.1
    Public PipeLengthSingle As String = "3.5"
    Public PipeLengthSingleValue As Double = 3.5
    Public PipeGroutingVolumePerMeter As Double = 0.03

    Public BackfillgroutNumberSingleSection As Double = 0.0
    Public BackfillgroutSpacing As Double = 1.0
    Public BackfillgroutLengthBuiltinSingle As Double = 0.0
    Public BackfillgroutAngle As Double = 120.0
    Public TypeQtyConsolidationGrouting As Integer = 0
    Public ConsolidationGroutingNumberSingleSection As Double = 0.0
    Public ConsolidationGroutingDrillConcreteSingle As Double = 0.0
    Public ConsolidationGroutingDrillRockSingle As Double = 0.0
    Public ConsolidationGroutingSpacing As Double = 1.0
    Public ConsolidationGroutingLengthBuiltinSingle As Double = 0.0
    Public DrainPipeNumberSingleSection As Double = 0.0
    Public DrainPipeLengthSingle As Double = 0.0
    Public DrainPipeSpacing As Double = 1.0
    Public DrainPipeLengthDrillSingle As Double = 0.0
    Public DrainPipeLengthBuiltinSingle As Double = 0.0

    Public Thickness2Name As String = "二衬C25W6F100砼"
    Public Thickness1Name As String = "喷C25砼(平洞支护)"
    Public CushionLayerName As String = "C25F50砼（垫层）"
    Public PipeName As String = "超前支护"
    Public AnchorNameSystematic As String = "系统锚杆"
    Public AnchorNameLock As String = "锁脚锚杆"
    Public WaterStopName As String = "橡胶止水"
    Public GeotextileName As String = "土工布"
End Class

''' <summary>
''' 隧洞 JSONC 参数读取助手；当前插件不引入 Newtonsoft.Json，按键名正则提取数值与字符串。
''' </summary>
Public Module TunnelDataHelper

    Public Function LoadParams(path As String) As TunnelParams
        Dim text As String = File.ReadAllText(path, System.Text.Encoding.UTF8)
        Dim p As New TunnelParams()

        p.ScaleRatio = GetNumber(text, "scale_ratio", p.ScaleRatio)
        p.Width = GetNumber(text, "width", p.Width)
        p.Height = GetNumber(text, "height", p.Height)
        p.AngleTop = GetNumber(text, "angle_top", p.AngleTop)
        p.Thickness2 = GetNumber(text, "thickness_2", p.Thickness2)
        p.Thickness1 = GetNumber(text, "thickness_1", p.Thickness1)
        p.Deformation = GetNumber(text, "deformation", p.Deformation)
        p.ThicknessCushionLayer = GetNumber(text, "thickness_cushion_layer", p.ThicknessCushionLayer)
        p.AnchorTopNumber = CInt(GetNumber(text, "anchor_top_number", p.AnchorTopNumber))
        p.AnchorAngle = GetNumber(text, "anchor_angle", p.AnchorAngle)
        p.PipeNumber = CInt(GetNumber(text, "pipe_number", p.PipeNumber))
        p.PipeAngle = GetNumber(text, "pipe_angle", p.PipeAngle)

        p.AnchorSpacing = GetNumber(text, "anchor_spacing", p.AnchorSpacing)
        p.TypeAnchorTop = CInt(GetNumber(text, "type_anchor_top", p.TypeAnchorTop))
        p.TypeAnchorWall = CInt(GetNumber(text, "type_anchor_wall", p.TypeAnchorWall))
        p.AnchorWallAngle = GetNumber(text, "anchor_wall_angle", p.AnchorWallAngle)
        p.AnchorLockAngle = GetNumber(text, "anchor_lock_angle", p.AnchorLockAngle)
        p.AnchorNumberWall = GetNumber(text, "anchor_number_wall", p.AnchorNumberWall)
        p.AnchorNumberLock = GetNumber(text, "anchor_number_lock", p.AnchorNumberLock)
        p.DrawAnchorLock = CInt(GetNumber(text, "draw_anchor_lock", p.DrawAnchorLock))

        p.TypeSteelMesh = CInt(GetNumber(text, "type_steelmesh", p.TypeSteelMesh))
        p.TypeSteelFrame = CInt(GetNumber(text, "type_steelframe", p.TypeSteelFrame))
        p.SteelFrameSpacing = GetNumber(text, "steelframe_spacing", p.SteelFrameSpacing)
        p.SteelFrameRatio = GetNumber(text, "steelframe_ratio", p.SteelFrameRatio)
        p.TunnelSectionLength = GetNumber(text, "tunnel_section_length", p.TunnelSectionLength)
        p.DiameterConnectingSteelBar = CInt(GetNumber(text, "diameter_connecting_steel_bar", p.DiameterConnectingSteelBar))
        p.SteelPadNumber = GetNumber(text, "steel_pad_number", p.SteelPadNumber)
        p.SteelPadWeightSingle = GetNumber(text, "steel_pad_weight_single", p.SteelPadWeightSingle)
        p.SteelWeightPerVolume = GetNumber(text, "steel_weight_per_volume", p.SteelWeightPerVolume)
        p.TypeThickness2 = CInt(GetNumber(text, "type_thickness2", p.TypeThickness2))
        p.TypeTunnelExcavation = CInt(GetNumber(text, "type_tunnel_excavation", p.TypeTunnelExcavation))
        p.DistanceWaterStop = GetNumber(text, "distance_waterstop", p.DistanceWaterStop)
        p.PipeType = CInt(GetNumber(text, "pipe_type", p.PipeType))
        p.PipeSpacing = GetNumber(text, "pipe_spacing", p.PipeSpacing)
        p.PipeLengthSingle = GetString(text, "pipe_length_single", p.PipeLengthSingle)
        p.PipeLengthSingleValue = GetParsedNumber(text, "pipe_length_single", p.PipeLengthSingleValue)
        p.PipeGroutingVolumePerMeter = GetNumber(text, "pipe_grouting_volume_per_meter", p.PipeGroutingVolumePerMeter)

        p.BackfillgroutNumberSingleSection = GetNumber(text, "backfillgrout_number_single_section", p.BackfillgroutNumberSingleSection)
        p.BackfillgroutSpacing = GetNumber(text, "backfillgrout_spacing", p.BackfillgroutSpacing)
        p.BackfillgroutLengthBuiltinSingle = GetNumber(text, "backfillgrout_length_builtin_single", p.BackfillgroutLengthBuiltinSingle)
        p.BackfillgroutAngle = GetNumber(text, "backfillgrout_angle", p.BackfillgroutAngle)
        p.TypeQtyConsolidationGrouting = CInt(GetNumber(text, "type_qty_consolidation_grouting", p.TypeQtyConsolidationGrouting))
        p.ConsolidationGroutingNumberSingleSection = GetNumber(text, "consolidation_grouting_number_single_section", p.ConsolidationGroutingNumberSingleSection)
        p.ConsolidationGroutingDrillConcreteSingle = GetNumber(text, "consolidation_grouting_drill_concrete_single", p.ConsolidationGroutingDrillConcreteSingle)
        p.ConsolidationGroutingDrillRockSingle = GetNumber(text, "consolidation_grouting_drill_rock_single", p.ConsolidationGroutingDrillRockSingle)
        p.ConsolidationGroutingSpacing = GetNumber(text, "consolidation_grouting_spacing", p.ConsolidationGroutingSpacing)
        p.ConsolidationGroutingLengthBuiltinSingle = GetNumber(text, "consolidation_grouting_length_builtin_single", p.ConsolidationGroutingLengthBuiltinSingle)
        p.DrainPipeNumberSingleSection = GetNumber(text, "drain_pipe_number_single_section", p.DrainPipeNumberSingleSection)
        p.DrainPipeLengthSingle = GetNumber(text, "drain_pipe_length_single", p.DrainPipeLengthSingle)
        p.DrainPipeSpacing = GetNumber(text, "drain_pipe_spacing", p.DrainPipeSpacing)
        p.DrainPipeLengthDrillSingle = GetNumber(text, "drain_pipe_length_drill_single", p.DrainPipeLengthDrillSingle)
        p.DrainPipeLengthBuiltinSingle = GetNumber(text, "drain_pipe_length_builtin_single", p.DrainPipeLengthBuiltinSingle)

        p.Thickness2Name = GetString(text, "thickness_2_name", p.Thickness2Name)
        p.Thickness1Name = GetString(text, "thickness_1_name", p.Thickness1Name)
        p.CushionLayerName = GetString(text, "cushion_layer_name", p.CushionLayerName)
        p.PipeName = GetString(text, "pipe_name", p.PipeName)
        p.AnchorNameSystematic = GetString(text, "anchor_name_systematic", p.AnchorNameSystematic)
        p.AnchorNameLock = GetString(text, "anchor_name_lock", p.AnchorNameLock)
        p.WaterStopName = GetString(text, "waterstop_name", p.WaterStopName)
        p.GeotextileName = GetString(text, "geotextile_name", p.GeotextileName)
        Return p
    End Function

    Private Function GetNumber(json As String, key As String, defVal As Double) As Double
        Dim rx As New Regex("""" & Regex.Escape(key) & """\s*:\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)
        Dim m As Match = rx.Match(json)
        If Not m.Success Then Return defVal
        Dim v As Double
        If Double.TryParse(m.Groups(1).Value, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return defVal
    End Function

    Private Function GetParsedNumber(json As String, key As String, defVal As Double) As Double
        Dim numericRx As New Regex("""" & Regex.Escape(key) & """\s*:\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)
        Dim m As Match = numericRx.Match(json)
        If Not m.Success Then
            Dim stringRx As New Regex("""" & Regex.Escape(key) & """\s*:\s*""([^""]*)""", RegexOptions.IgnoreCase)
            m = stringRx.Match(json)
            If Not m.Success Then Return defVal
        End If

        Dim v As Double
        If Double.TryParse(m.Groups(1).Value, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return defVal
    End Function

    Private Function GetString(json As String, key As String, defVal As String) As String
        Dim rx As New Regex("""" & Regex.Escape(key) & """\s*:\s*""([^""]*)""", RegexOptions.IgnoreCase)
        Dim m As Match = rx.Match(json)
        Return If(m.Success, m.Groups(1).Value, defVal)
    End Function
End Module
