Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Text
Imports System.Text.RegularExpressions

''' <summary>
''' 挡墙高度档位表（档高 → 基础埋深）通用助手。
''' 档位必须按档高升序；选档规则：取满足「档高 − 基础埋深 ≥ 地形高差」的最小一档，不足兜底最大档。
''' 档位表持久化在程序目录 WallTiers.json；成果 xlsx 不再导出、也不从 xlsx 回读档位表。
''' </summary>
Public Module WallGradeHelper

    Public Const Eps As Decimal = 0.000001D
    Public Const DivStep As Decimal = 0.5D          ' 分割线步长（m）
    Public Const MergeThreshold As Decimal = 1.0D   ' 同段内相邻挡墙底标高合并阈值（m）
    Public Const MinSegmentLength As Decimal = 2.0D ' 最小分段长度（m）
    Public Const ConfigFileName As String = "WallTiers.json"

    Private _tiers As New List(Of WallTier)()
    Private ReadOnly _fallbackHs As New List(Of Decimal)()

    Sub New()
        ResetToDefault()
        LoadJson()
    End Sub

    ''' <summary>恢复内置默认档位（升序）。</summary>
    Public Sub ResetToDefault()
        _tiers.Clear()
        FillDefaults(_tiers)
    End Sub

    ''' <summary>内置默认档位副本（升序），不改变当前内存档位。</summary>
    Public Function DefaultTiers() As List(Of WallTier)
        Dim tmp As New List(Of WallTier)()
        FillDefaults(tmp)
        Return tmp
    End Function

    Private Sub FillDefaults(tiers As List(Of WallTier))
        tiers.Add(New WallTier(1D, 0.5D)) : tiers.Add(New WallTier(2D, 1D))
        tiers.Add(New WallTier(3D, 1D)) : tiers.Add(New WallTier(4.5D, 1D))
        tiers.Add(New WallTier(5.5D, 1.5D)) : tiers.Add(New WallTier(6.5D, 1.5D))
        tiers.Add(New WallTier(7.5D, 1.5D)) : tiers.Add(New WallTier(8.5D, 1.5D))
        tiers.Add(New WallTier(9.5D, 2D)) : tiers.Add(New WallTier(10.5D, 2D))
        tiers.Add(New WallTier(11D, 2D)) : tiers.Add(New WallTier(11.5D, 2D))
        tiers.Add(New WallTier(12.5D, 2D)) : tiers.Add(New WallTier(13.5D, 2D))
        tiers.Add(New WallTier(14D, 2D))
    End Sub

    ''' <summary>当前档位副本（升序）。</summary>
    Public Function Tiers() As List(Of WallTier)
        Return New List(Of WallTier)(_tiers)
    End Function

    ''' <summary>选档：满足「档高 − 基础埋深 ≥ h」的最小档高；都不满足兜底最大档，并记录超差高差。</summary>
    Public Function PickGrade(h As Decimal, ByRef fallback As Boolean) As Decimal
        fallback = False
        If _tiers.Count = 0 Then Return 0D
        For Each t As WallTier In _tiers
            If t.Grade - t.Foundation >= h Then Return t.Grade
        Next
        fallback = True
        _fallbackHs.Add(h)
        Return _tiers(_tiers.Count - 1).Grade
    End Function

    ''' <summary>按档高取基础埋深：取不大于该档高的最大一档；比最小档还小则用最小档。</summary>
    Public Function FoundationOf(grade As Decimal) As Decimal
        If _tiers.Count = 0 Then Return 0D
        Dim key As Decimal = Decimal.MinValue
        For Each t As WallTier In _tiers
            If t.Grade <= grade AndAlso t.Grade > key Then key = t.Grade
        Next
        If key = Decimal.MinValue Then key = _tiers(0).Grade
        Return _tiers.First(Function(t) t.Grade = key).Foundation
    End Function

    ''' <summary>当前最大档高。</summary>
    Public Function MaxGrade() As Decimal
        If _tiers.Count = 0 Then Return 0D
        Return _tiers(_tiers.Count - 1).Grade
    End Function

    ''' <summary>清空本次计算记录的超差兜底高差（每次设计命令开始时复位）。</summary>
    Public Sub ResetFallbackWarnings()
        _fallbackHs.Clear()
    End Sub

    ''' <summary>本次计算记录的超差高差副本。</summary>
    Public Function FallbackItems() As List(Of Decimal)
        Return New List(Of Decimal)(_fallbackHs)
    End Function

    ''' <summary>校验、去重、按档高升序后写入内存档位表，并保存到程序目录 JSON。</summary>
    Public Sub SaveTiers(input As List(Of WallTier))
        ApplyTiers(input)
        SaveJson()
    End Sub

    ''' <summary>校验、去重、按档高升序后写入内存档位表。</summary>
    Public Sub ApplyTiers(input As List(Of WallTier))
        If input Is Nothing OrElse input.Count = 0 Then
            Throw New ArgumentException("挡墙高度列表不能为空。")
        End If

        Dim tmp As New List(Of WallTier)()
        For Each t As WallTier In input
            If t.Grade <= Eps Then
                Throw New ArgumentException("挡墙高度必须大于 0。")
            End If
            If t.Foundation < 0D Then
                Throw New ArgumentException("基础埋深不能为负数。")
            End If
            If t.Foundation >= t.Grade Then
                Throw New ArgumentException($"档高 {t.Grade:0.###} 的基础埋深必须小于档高。")
            End If
            If tmp.Any(Function(x) x.Grade = t.Grade) Then
                Throw New ArgumentException($"挡墙高度 {t.Grade:0.###} 重复，请删除重复档位。")
            End If
            tmp.Add(New WallTier(t.Grade, t.Foundation))
        Next

        tmp.Sort(Function(a, b) a.Grade.CompareTo(b.Grade))
        _tiers = tmp
    End Sub

    ' ---------------- JSON 持久化 ----------------

    Private Function ConfigFilePath() As String
        Dim asmPath As String = System.Reflection.Assembly.GetExecutingAssembly().Location
        Dim dir As String = Path.GetDirectoryName(asmPath)
        If String.IsNullOrEmpty(dir) Then dir = AppDomain.CurrentDomain.BaseDirectory
        Return Path.Combine(dir, ConfigFileName)
    End Function

    Private Sub LoadJson()
        Dim path As String = ConfigFilePath()
        If Not File.Exists(path) Then
            SaveJson()
            Return
        End If

        Try
            Dim json As String = File.ReadAllText(path, Encoding.UTF8)
            Dim tmp As New List(Of WallTier)()
            If TryParseTiers(json, tmp) Then _tiers = tmp
        Catch
            Try
                File.Copy(path, path & ".broken", True)
            Catch
            End Try
            ResetToDefault()
        End Try
    End Sub

    Private Sub SaveJson()
        Dim path As String = ConfigFilePath()
        File.WriteAllText(path, SerializeTiers(_tiers), New UTF8Encoding(False))
    End Sub

    Private Function SerializeTiers(tiers As List(Of WallTier)) As String
        Dim sb As New StringBuilder()
        sb.Append("{""tiers"":[")
        For i As Integer = 0 To tiers.Count - 1
            If i > 0 Then sb.Append(",")
            Dim t As WallTier = tiers(i)
            sb.Append("{""grade"":")
            sb.Append(t.Grade.ToString(CultureInfo.InvariantCulture))
            sb.Append(",""foundation"":")
            sb.Append(t.Foundation.ToString(CultureInfo.InvariantCulture))
            sb.Append("}")
        Next
        sb.Append("]}")
        Return sb.ToString()
    End Function

    Private Function TryParseTiers(json As String, ByRef tiers As List(Of WallTier)) As Boolean
        tiers.Clear()
        If String.IsNullOrWhiteSpace(json) Then Return False

        Dim gradeMatches As MatchCollection = Regex.Matches(json, """grade""\s*:\s*([-+]?[0-9]*\.?[0-9]+)")
        Dim foundationMatches As MatchCollection = Regex.Matches(json, """foundation""\s*:\s*([-+]?[0-9]*\.?[0-9]+)")
        If gradeMatches.Count = 0 OrElse gradeMatches.Count <> foundationMatches.Count Then Return False

        Dim tmp As New List(Of WallTier)()
        For i As Integer = 0 To gradeMatches.Count - 1
            Dim g As Decimal, f As Decimal
            If Not Decimal.TryParse(gradeMatches(i).Groups(1).Value, NumberStyles.Any, CultureInfo.InvariantCulture, g) Then Return False
            If Not Decimal.TryParse(foundationMatches(i).Groups(1).Value, NumberStyles.Any, CultureInfo.InvariantCulture, f) Then Return False
            If g <= 0D OrElse f < 0D OrElse f >= g OrElse tmp.Any(Function(x) x.Grade = g) Then Continue For
            tmp.Add(New WallTier(g, f))
        Next

        If tmp.Count = 0 Then Return False
        tmp.Sort(Function(a, b) a.Grade.CompareTo(b.Grade))
        tiers = tmp
        Return True
    End Function

End Module

''' <summary>挡墙档位：档高 + 对应基础埋深。</summary>
Public Structure WallTier
    Public Grade As Decimal
    Public Foundation As Decimal
    Public Sub New(grade As Decimal, foundation As Decimal)
        Me.Grade = grade
        Me.Foundation = foundation
    End Sub
End Structure
