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

    <CommandMethod("tinelev")>
    Public Sub MarkElevation()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "剖面图标高注记 tinelev（连续标注，Esc 结束）")

        ' 连续标注：每点一下标一处，直到按 Esc（或右键回车）结束
        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "在剖面地形线或剖面设计纵线上点一下（标注该处高程，Esc 结束）: ")
        opt.SetRejectMessage(vbLf & prefix_name & "请选择剖面上的一条多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)

        Dim count As Integer = 0
        Do
            Dim res As PromptEntityResult = ed.GetEntity(opt)
            If res.Status <> PromptStatus.OK Then Exit Do
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                If MarkOne(ed, db, tr, res) Then count += 1
                tr.Commit()
            End Using
        Loop

        ed.WriteMessage(vbLf & prefix_name & "共标注 " & count & " 处高程（图层 " & ELEV_LAYER & "）。")
    End Sub

    ''' <summary>在拾取点标一处高程；线不合规时打印原因并返回 False。</summary>
    Private Shared Function MarkOne(ed As Editor, db As Database, tr As Transaction, res As PromptEntityResult) As Boolean
        Dim pl As Polyline = TryCast(tr.GetObject(res.ObjectId, OpenMode.ForRead), Polyline)
        If pl Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "所选对象不是多段线。")
            Return False
        End If

        Dim kind As String = Nothing
        Dim elevs As List(Of Double) = ReadNodeElevs(pl, kind)
        If elevs Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "该线没有剖面线扩展数据（程序名 " &
                            Command_SweepSlope.CUT_XDATA_APP & "、对象类型剖面地形线/剖面设计纵线），无法标注。")
            Return False
        End If
        If elevs.Count <> pl.NumberOfVertices Then
            ed.WriteMessage(vbLf & prefix_name & "该线节点高程 " & elevs.Count & " 个、多段线节点 " &
                            pl.NumberOfVertices & " 个，数量不一致，请用 tinsec 重新出图后再标注。")
            Return False
        End If

        Dim hit As Point2d
        Dim z As Double
        If Not TryInterpElev(pl, elevs, New Point2d(res.PickedPoint.X, res.PickedPoint.Y), hit, z) Then
            ed.WriteMessage(vbLf & prefix_name & "该线有效段长为 0，无法插值高程。")
            Return False
        End If

        Dim btr As BlockTableRecord = CType(tr.GetObject(pl.OwnerId, OpenMode.ForWrite), BlockTableRecord)
        ' 下三角（尖点朝下压在线上、横边与数字在上方）；三角尺寸按字高自动等比缩放，间隙取固定值
        ElevBlockHelper.InsertElevBlockTop(btr, tr, db, ELEV_LAYER, CDec(hit.X), CDec(hit.Y),
                                           z.ToString("0.00", CultureInfo.InvariantCulture),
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