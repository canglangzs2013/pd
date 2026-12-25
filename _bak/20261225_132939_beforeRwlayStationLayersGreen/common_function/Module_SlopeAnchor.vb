Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 边坡锚杆（多段线 + 标注文字）通用助手：方向计算、几何刷新、标注布置、XData 读写与句柄取对象。
''' 供边坡锚杆绘制、编辑、格式刷等命令复用。
''' </summary>
Public Module SlopeAnchorHelper

    Public Const Eps As Double = 0.000001
    Public Const TextGap As Double = 0.05
    Public Const AnchorWidth As Double = 0.05
    Public Const DefaultSpacing As Double = 3.0

    ''' <summary>锚杆 XData 程序名与图层名。</summary>
    Public ReadOnly XdataApp As String = app_name_simple & "_ANCHOR"
    Public ReadOnly LayerAnchor As String = app_name_simple & "_边坡_锚杆"

    ''' <summary>按倾角（度）与水平侧别生成锚杆方向（竖直向下）。</summary>
    Public Function AnchorDir(angleDeg As Double, side As Double) As Vector3d
        Dim a As Double = angleDeg * Math.PI / 180.0
        Return New Vector3d(side * Math.Cos(a), -Math.Sin(a), 0)
    End Function

    ''' <summary>
    ''' 构建/刷新锚杆多段线：单段两点、统一全局宽度。
    ''' 不清空到 0 顶点：按目标顶点数从尾部增减，再就地写坐标与线宽，避免删除最后顶点触发异常。
    ''' </summary>
    Public Sub RefreshGeometry(pl As Polyline, head As Point3d, endPt As Point3d)
        Dim w As Double = AnchorWidth
        Dim pts As New List(Of Point2d)() From {
            New Point2d(head.X, head.Y),
            New Point2d(endPt.X, endPt.Y)}

        While pl.NumberOfVertices > pts.Count
            pl.RemoveVertexAt(pl.NumberOfVertices - 1)
        End While
        While pl.NumberOfVertices < pts.Count
            Dim i As Integer = pl.NumberOfVertices
            pl.AddVertexAt(i, pts(i), 0, w, w)
        End While
        For i As Integer = 0 To pts.Count - 1
            pl.SetPointAt(i, pts(i))
            pl.SetStartWidthAt(i, w)
            pl.SetEndWidthAt(i, w)
        Next
    End Sub

    ''' <summary>
    ''' 布置标注文字：平行锚杆、向上（法向 Y 分量为正）偏移 TextGap；
    ''' 终点在起点左侧时文字起点贴终点（左对齐），终点在右侧时文字终点贴终点（右对齐），不计算文字长度。
    ''' </summary>
    Public Sub PlaceLabel(txt As DBText, head As Point3d, endPt As Point3d, d As AnchorData)
        Dim dx As Double = endPt.X - head.X
        Dim dy As Double = endPt.Y - head.Y
        Dim dist As Double = Math.Sqrt(dx * dx + dy * dy)
        Dim ang As Double = If(dist > Eps, Math.Atan2(dy, dx), 0.0)
        Dim rot As Double = If(Math.Cos(ang) < 0, ang + Math.PI, ang)

        Dim nx As Double = 0.0, ny As Double = 1.0
        If dist > Eps Then
            nx = -dy / dist : ny = dx / dist
            If ny < 0 Then nx = -nx : ny = -ny
        End If
        Dim anchorPt As New Point3d(endPt.X + nx * TextGap, endPt.Y + ny * TextGap, 0)

        txt.TextString = d.Name & " L=" & d.Length.ToString("0.##", CultureInfo.InvariantCulture) & "m 倾角" &
                         d.Angle.ToString("0.##", CultureInfo.InvariantCulture) & "°"
        txt.Rotation = rot
        txt.VerticalMode = TextVerticalMode.TextBottom
        txt.HorizontalMode = If(endPt.X < head.X, TextHorizontalMode.TextLeft, TextHorizontalMode.TextRight)
        txt.Position = anchorPt
        txt.AlignmentPoint = anchorPt
    End Sub

    ''' <summary>写入锚杆多段线 XData（含标注句柄）。</summary>
    Public Sub WriteData(pl As Polyline, d As AnchorData, labelHandle As String)
        Dim bondText As String = If(d.IsCable, d.BondLen.ToString("0.##", CultureInfo.InvariantCulture), "")
        Dim vals() As TypedValue = {
            New TypedValue(DxfCode.ExtendedDataInteger16, d.TypeId),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "N=" & d.Name),
            New TypedValue(DxfCode.ExtendedDataReal, d.Angle),
            New TypedValue(DxfCode.ExtendedDataReal, d.Length),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "B=" & bondText),
            New TypedValue(DxfCode.ExtendedDataReal, d.HoleDia),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "L=" & labelHandle)}
        XDataHelper.Write(pl, XdataApp, vals)
    End Sub

    ''' <summary>文字实体 XData 回存锚杆多段线句柄。</summary>
    Public Sub WriteLabelXData(txt As DBText, anchorHandle As String)
        Dim vals() As TypedValue = {
            New TypedValue(DxfCode.ExtendedDataAsciiString, "A=" & anchorHandle)}
        XDataHelper.Write(txt, XdataApp, vals)
    End Sub

    ''' <summary>读取锚杆 XData；非本程序锚杆返回 Nothing，labelHandle 带出标注句柄。</summary>
    Public Function ReadData(pl As Polyline, ByRef labelHandle As String) As AnchorData
        Dim rb As ResultBuffer = XDataHelper.Read(pl, XdataApp)
        If rb Is Nothing Then Return Nothing
        Dim d As New AnchorData()
        d.TypeId = XDataHelper.GetInt16(rb, 1)
        d.Name = XDataHelper.GetString(rb, "N=")
        d.Angle = XDataHelper.GetReal(rb, 1)
        d.Length = XDataHelper.GetReal(rb, 2)
        d.HoleDia = XDataHelper.GetReal(rb, 3)
        Dim bondText As String = XDataHelper.GetString(rb, "B=")
        labelHandle = XDataHelper.GetString(rb, "L=")
        If String.IsNullOrEmpty(d.Name) Then d.Name = AnchorData.DefaultAnchorName
        If d.IsCable Then Double.TryParse(bondText, NumberStyles.Any, CultureInfo.InvariantCulture, d.BondLen)
        Return d
    End Function

    ''' <summary>按句柄直取标注文字并按新参数刷新；句柄失效、文字已删或取对象异常则跳过，不做就近匹配。</summary>
    Public Sub RefreshLabel(tr As Transaction, db As Database, labelHandle As String,
                            head As Point3d, endPt As Point3d, d As AnchorData)
        Dim oid As ObjectId = ObjectIdByHandle(db, labelHandle)
        If oid.IsNull OrElse Not oid.IsValid OrElse oid.IsEffectivelyErased Then Return
        Dim txt As DBText
        Try
            txt = TryCast(tr.GetObject(oid, OpenMode.ForWrite), DBText)
        Catch
            Return
        End Try
        If txt Is Nothing OrElse txt.IsErased Then Return
        PlaceLabel(txt, head, endPt, d)
    End Sub

    ''' <summary>确保锚杆图层存在（洋红），返回图层 ObjectId。</summary>
    Public Function EnsureLayer(db As Database, tr As Transaction, layerName As String) As ObjectId
        Dim lt As LayerTable = tr.GetObject(db.LayerTableId, OpenMode.ForRead)
        Dim magenta As ZwSoft.ZwCAD.Colors.Color = ZwSoft.ZwCAD.Colors.Color.FromRgb(255, 0, 255)
        If lt.Has(layerName) Then
            Dim existRec As LayerTableRecord = tr.GetObject(lt(layerName), OpenMode.ForWrite)
            existRec.Color = magenta
            Return existRec.ObjectId
        End If
        lt.UpgradeOpen()
        Dim rec As New LayerTableRecord()
        rec.Name = layerName
        rec.Color = magenta
        lt.Add(rec)
        tr.AddNewlyCreatedDBObject(rec, True)
        Return lt(layerName)
    End Function

    Private Function ObjectIdByHandle(db As Database, handleStr As String) As ObjectId
        If String.IsNullOrWhiteSpace(handleStr) Then Return ObjectId.Null
        Dim hv As Long
        If Not Long.TryParse(handleStr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, hv) Then Return ObjectId.Null
        Try
            Dim h As New Handle(hv)
            Return db.GetObjectId(False, h, 0)
        Catch
            Return ObjectId.Null
        End Try
    End Function

    Public Function Dist2d(a As Point3d, b As Point3d) As Double
        Return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y))
    End Function

End Module
