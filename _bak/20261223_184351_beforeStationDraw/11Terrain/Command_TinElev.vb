Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：tinelev  在剖面图上标注某一点的高程。
''' 做法：在剖面地形线或剖面设计纵线上点一下，读该线 CUT_XDATA_APP 扩展数据
''' （第 1 个字段为对象类型“剖面地形线”/“剖面设计纵线”，其后逐节点记录高程），
''' 先校验对象类型与节点高程个数是否与该多段线节点数一致，再按点击点落在哪一段、
''' 该段上的相对位置线性插值出高程，最后用上三角高程块（三角尖朝上）标出三角与高程数字。
''' 线不是本程序出的（无该程序名扩展数据）或节点高程个数对不上时，只提示，不标注。
''' </summary>
Public Class Command_TinElev

    ''' <summary>高程三角与数字的图层（块名同名，颜色 ACI 6）。</summary>
    Private Const ELEV_LAYER As String = "HW_地形剖切_剖面图_高程符号"
    ''' <summary>三角符号字高：剖面图刻度字高 3、注释字高 2，取 3 与刻度齐平；三角尺寸由函数按字高自动等比缩放。</summary>
    Private Const ELEV_TEXT_H As Double = 3.0
    ''' <summary>数字与三角横边间隙（绝对值，不随字高缩放）。</summary>
    Private Const ELEV_TEXT_GAP As Double = 0.3

    <CommandMethod("TNELE")>
    Public Sub MarkElevation()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "剖面图标高注记 tinelev（连续标注，Esc 结束）")

        ' 连续点选：像画多段线取第一个点一样直接取点（可带对象捕捉），
        ' 不要求先选中剖面线实体；每次按最近的设计/地形剖面线插值高程。
        Dim opt As New PromptPointOptions(vbLf & prefix_name & "在剖面地形线或剖面设计纵线上点一下（标注该处高程，Esc 结束）: ")
        opt.AllowNone = False

        Dim count As Integer = 0
        Do
            Dim res As PromptPointResult = ed.GetPoint(opt)
            If res.Status <> PromptStatus.OK Then Exit Do
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                If MarkOne(ed, db, tr, res.Value) Then count += 1
                tr.Commit()
            End Using
        Loop

        ed.WriteMessage(vbLf & prefix_name & "共标注 " & count & " 处高程（图层 " & ELEV_LAYER & "）。")
    End Sub

    ''' <summary>按取点位置在所有带剖面 XData 的多段线中找最近的线段，插值高程并落高程符号块。</summary>
    Private Shared Function MarkOne(ed As Editor, db As Database, tr As Transaction, pick As Point3d) As Boolean
        Dim pick2 As New Point2d(pick.X, pick.Y)
        Dim bestD As Double = Double.MaxValue
        Dim bestHit As Point2d
        Dim bestZ As Double = 0.0
        Dim bestPl As Polyline = Nothing
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        Dim ms As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
        For Each id As ObjectId In ms
            Dim pl As Polyline = TryCast(tr.GetObject(id, OpenMode.ForRead), Polyline)
            If pl Is Nothing Then Continue For
            Dim kind As String = Nothing
            Dim elevs As List(Of Double) = ReadNodeElevs(pl, kind)
            If elevs Is Nothing OrElse elevs.Count <> pl.NumberOfVertices Then Continue For
            Dim hit As Point2d
            Dim z As Double
            If Not TryInterpElev(pl, elevs, pick2, hit, z) Then Continue For
            Dim d2 As Double = (pick2.X - hit.X) ^ 2 + (pick2.Y - hit.Y) ^ 2
            If d2 < bestD Then
                bestD = d2
                bestHit = hit
                bestZ = z
                bestPl = pl
            End If
        Next
        If bestPl Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "点击位置附近没有找到可标注的剖面地形线或剖面设计纵线（需要带剖面 XData）。")
            Return False
        End If
        Dim btr As BlockTableRecord = CType(tr.GetObject(bestPl.OwnerId, OpenMode.ForWrite), BlockTableRecord)
        ElevBlockHelper.InsertElevBlockTop(btr, tr, db, ELEV_LAYER, CDec(bestHit.X), CDec(bestHit.Y),
                                           bestZ.ToString("0.00", CultureInfo.InvariantCulture),
                                           ELEV_TEXT_H, ELEV_TEXT_GAP)
        Return True
    End Function

    ''' <summary>读剖面线扩展数据里的逐节点高程：对象类型必须是剖面地形线/设计纵线且至少有 2 个高程；
    ''' 不符合返回 Nothing，符合返回高程列表（顺序与多段线节点一致），kind 回传对象类型。</summary>
    Private Shared Function ReadNodeElevs(pl As Polyline, ByRef kind As String) As List(Of Double)
        Dim vals As List(Of TypedValue) = XDataHelper.Values(pl, Command_SweepSlope.CUT_XDATA_APP)
        If vals Is Nothing OrElse vals.Count = 0 Then Return Nothing
        If vals(0).TypeCode <> DxfCode.ExtendedDataAsciiString Then Return Nothing

        Dim name As String = CStr(vals(0).Value)
        If name <> SectionPlotter.SectionGroundKind AndAlso name <> SectionPlotter.SectionDesignKind Then Return Nothing

        Dim elevs As New List(Of Double)()
        For i As Integer = 1 To vals.Count - 1
            If vals(i).TypeCode <> DxfCode.ExtendedDataReal Then Return Nothing
            elevs.Add(CDbl(vals(i).Value))
        Next
        If elevs.Count < 2 Then Return Nothing
        kind = name
        Return elevs
    End Function

    ''' <summary>按点击点找最近的一段，用该段上的投影参数在两端节点高程间线性插值；
    ''' hit 回传投影点（三角符号落在这里，压在线身上）。</summary>
    Private Shared Function TryInterpElev(pl As Polyline, elevs As List(Of Double), pick As Point2d,
                                          ByRef hit As Point2d, ByRef z As Double) As Boolean
        Dim bestDist As Double = Double.MaxValue
        Dim bestT As Double = 0.0
        Dim bestSeg As Integer = -1
        For i As Integer = 0 To pl.NumberOfVertices - 2
            Dim a As Point2d = pl.GetPoint2dAt(i)
            Dim b As Point2d = pl.GetPoint2dAt(i + 1)
            Dim dx As Double = b.X - a.X
            Dim dy As Double = b.Y - a.Y
            Dim len2 As Double = dx * dx + dy * dy
            If len2 <= 1.0E-12 Then Continue For
            Dim t As Double = ((pick.X - a.X) * dx + (pick.Y - a.Y) * dy) / len2
            t = Math.Max(0.0, Math.Min(1.0, t))
            Dim px As Double = a.X + dx * t
            Dim py As Double = a.Y + dy * t
            Dim d2 As Double = (pick.X - px) ^ 2 + (pick.Y - py) ^ 2
            If d2 < bestDist Then
                bestDist = d2
                bestT = t
                bestSeg = i
            End If
        Next
        If bestSeg < 0 Then Return False
        Dim s0 As Point2d = pl.GetPoint2dAt(bestSeg)
        Dim s1 As Point2d = pl.GetPoint2dAt(bestSeg + 1)
        hit = New Point2d(s0.X + (s1.X - s0.X) * bestT, s0.Y + (s1.Y - s0.Y) * bestT)
        z = elevs(bestSeg) + (elevs(bestSeg + 1) - elevs(bestSeg)) * bestT
        Return True
    End Function

End Class
