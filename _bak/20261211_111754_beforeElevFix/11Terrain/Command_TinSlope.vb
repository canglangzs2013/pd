Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinslp  数模两点查坡度。
''' 提示分别拾取两点，按 XY 查数模高程得到各自 Z，再按两点连线算坡度，
''' 命令栏同时给三种表达：1:m、坡度百分比%、坡度角度°，另附高差、水平距离、空间距离与方位角。
''' 任一点落在数模范围外则说明原因并重问；不改图、不建图元。
''' </summary>
Public Class Command_TinSlope

    <CommandMethod("tinslp")>
    Public Sub QueryTwoPointsSlope()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "数模两点查坡度 tinslp")

        Dim model As TerrainModel = Command_TinSection.LoadModel(db, ed)
        If model Is Nothing Then Return

        Dim p1 As Point3d = Point3d.Origin, p2 As Point3d = Point3d.Origin
        Dim z1 As Double = 0.0, z2 As Double = 0.0
        If Not PickPointWithZ(ed, model, "拾取第一点: ", "第一点", p1, z1) Then Return
        If Not PickPointWithZ(ed, model, "拾取第二点: ", "第二点", p2, z2) Then Return

        ReportSlope(ed, p1, z1, p2, z2)
    End Sub

    ''' <summary>拾取一个点并查其数模高程；点在数模范围外时给出提示并重问，取消返回 False。</summary>
    Private Shared Function PickPointWithZ(ed As Editor, model As TerrainModel, msg As String, tag As String,
                                          ByRef p As Point3d, ByRef z As Double) As Boolean
        Dim opt As New PromptPointOptions(vbLf & prefix_name & msg)
        Do
            Dim res As PromptPointResult = ed.GetPoint(opt)
            If res.Status <> PromptStatus.OK Then Return False
            p = res.Value
            Dim zq As Double? = model.ElevateAtD(p.X, p.Y, False)
            If zq.HasValue Then
                z = zq.Value
                Return True
            End If
            ed.WriteMessage(vbLf & prefix_name &
                            String.Format(CultureInfo.InvariantCulture,
                                          "{0} ({1:F3}, {2:F3}) 在数模范围之外，取不到高程，请重新拾取。", tag, p.X, p.Y))
        Loop
    End Function

    ''' <summary>输出两点连线的坡度：1:m、百分比、角度，并附高差/水平距离/空间距离/方位角。</summary>
    Private Shared Sub ReportSlope(ed As Editor, p1 As Point3d, z1 As Double, p2 As Point3d, z2 As Double)
        Dim dx As Double = p2.X - p1.X, dy As Double = p2.Y - p1.Y, dz As Double = z2 - z1
        Dim len2d As Double = Math.Sqrt(dx * dx + dy * dy)
        If len2d < 1.0E-6 Then
            ed.WriteMessage(vbLf & prefix_name & "两点平面位置重合，坡度无定义。")
            Return
        End If

        Dim grade As Double = Math.Abs(dz) / len2d          ' 高差/水平距离
        Dim slopeM As Double = If(grade > 1.0E-9, 1.0 / grade, Double.PositiveInfinity)
        Dim slopePct As Double = grade * 100.0
        Dim slopeDeg As Double = Math.Atan(grade) * 180.0 / Math.PI
        Dim len3d As Double = Math.Sqrt(len2d * len2d + dz * dz)
        Dim azimuth As Double = (Math.Atan2(dx, dy) * 180.0 / Math.PI + 360.0) Mod 360.0

        Dim rise As String = If(Math.Abs(dz) < 1.0E-9, "水平", If(dz > 0, "上升", "下降"))
        ed.WriteMessage(vbLf & prefix_name & "第一点 (" & F3(p1.X) & ", " & F3(p1.Y) & ") 高程 " & F3(z1) & " m")
        ed.WriteMessage(vbLf & prefix_name & "第二点 (" & F3(p2.X) & ", " & F3(p2.Y) & ") 高程 " & F3(z2) & " m")
        ed.WriteMessage(vbLf & prefix_name & "高差 " & F3(dz) & " m（" & rise & "），水平距离 " & F3(len2d) &
                        " m，空间距离 " & F3(len3d) & " m，方向方位角 " & F3(azimuth) & "°")
        ed.WriteMessage(vbLf & prefix_name & "坡度 1:" & F2(slopeM) & "    坡度 " & F2(slopePct) & " %    坡度角 " &
                        F2(slopeDeg) & "°")
    End Sub

    ''' <summary>三位小数输出（千分位以下四舍五入）。</summary>
    Private Shared Function F3(v As Double) As String
        Return v.ToString("0.000", CultureInfo.InvariantCulture)
    End Function

    ''' <summary>两位小数输出。</summary>
    Private Shared Function F2(v As Double) As String
        If Double.IsInfinity(v) OrElse Double.IsNaN(v) Then Return "-"
        Return v.ToString("0.00", CultureInfo.InvariantCulture)
    End Function

End Class
