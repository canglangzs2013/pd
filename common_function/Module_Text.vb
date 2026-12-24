Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Colors

''' <summary>
''' 通用单行文字助手：统一使用 HW_宋体 文字样式（默认字高 0.3、宽因子 0.7）。
''' 样式/图层在会话内缓存，调用方传入事务与块表记录，可批量插入而不重复查表。
''' </summary>
Public Module TextHelper

    Public ReadOnly StyleName As String = app_name_simple & "_宋体"
    Public Const DefaultHeight As Double = 0.3
    Public Const WidthFactor As Double = 0.7

    Private _styleId As ObjectId
    Private _lastDb As Database = Nothing
    Private ReadOnly _layers As New Dictionary(Of String, ObjectId)

    ''' <summary>确保 HW_宋体 文字样式存在，返回其 ObjectId；失败回退当前默认样式。</summary>
    Public Function EnsureStyle(db As Database, tr As Transaction) As ObjectId
        ResetCache(db)
        If _styleId <> ObjectId.Null Then Return _styleId
        Try
            Dim tt As TextStyleTable = tr.GetObject(db.TextStyleTableId, OpenMode.ForRead)
            If tt.Has(StyleName) Then
                _styleId = tt(StyleName)
                Return _styleId
            End If
            tt.UpgradeOpen()

            Dim cs As Integer = 134, pf As Integer = 0, fB As Boolean = False, fI As Boolean = False
            Try
                Dim d = CType(tr.GetObject(db.TextStyle, OpenMode.ForRead), TextStyleTableRecord).Font
                cs = d.CharacterSet : pf = d.PitchAndFamily : fB = d.Bold : fI = d.Italic
            Catch
            End Try

            Dim rec As New TextStyleTableRecord()
            rec.Name = StyleName
            rec.BigFontFileName = ""
            rec.XScale = WidthFactor
            rec.Font = New ZwSoft.ZwCAD.GraphicsInterface.FontDescriptor("宋体", fB, fI, cs, pf)
            tt.Add(rec)
            tr.AddNewlyCreatedDBObject(rec, True)
            _styleId = tt(StyleName)
        Catch
            _styleId = db.TextStyle
        End Try
        Return _styleId
    End Function

    ''' <summary>确保图层存在，返回其 ObjectId；显式传入颜色（非 7）或线宽（非 ByLayer）时，已存在图层也同步刷新。
    ''' keepColor=True 时只给新建图层设色，已存在的图层保留用户改过的颜色（出图实体一律随层）。</summary>
    Public Function EnsureLayer(db As Database, tr As Transaction, layerName As String,
                                Optional aciIndex As Integer = 7,
                                Optional lineWeight As LineWeight = LineWeight.ByLayer,
                                Optional keepColor As Boolean = False) As ObjectId
        ResetCache(db)
        Dim oid As ObjectId
        If _layers.TryGetValue(layerName, oid) Then Return oid

        Dim lt As LayerTable = tr.GetObject(db.LayerTableId, OpenMode.ForRead)
        If lt.Has(layerName) Then
            oid = lt(layerName)
        Else
            lt.UpgradeOpen()
            Dim rec As New LayerTableRecord()
            rec.Name = layerName
            rec.Color = Color.FromColorIndex(ColorMethod.ByAci, CShort(aciIndex))
            If lineWeight <> LineWeight.ByLayer Then rec.LineWeight = lineWeight
            lt.Add(rec)
            tr.AddNewlyCreatedDBObject(rec, True)
            oid = lt(layerName)
        End If

        If Not keepColor AndAlso (aciIndex <> 7 OrElse lineWeight <> LineWeight.ByLayer) Then
            Dim rec As LayerTableRecord = CType(tr.GetObject(oid, OpenMode.ForWrite), LayerTableRecord)
            rec.Color = Color.FromColorIndex(ColorMethod.ByAci, CShort(aciIndex))
            If lineWeight <> LineWeight.ByLayer Then rec.LineWeight = lineWeight
        End If
        _layers(layerName) = oid
        Return oid
    End Function

    ''' <summary>
    ''' 插入单行文字。高度、旋转角、对齐方式、图层名与缺省颜色由调用方给定；
    ''' 复用调用方事务，供批量插入。
    ''' </summary>
    Public Function AddText(btr As BlockTableRecord, tr As Transaction, db As Database, text As String,
                            height As Double, pt As Point3d, rotation As Double,
                            hAlign As TextHorizontalMode, vAlign As TextVerticalMode,
                            layerName As String, Optional aciIndex As Integer = 7,
                            Optional colorAci As Integer? = Nothing) As DBText
        If String.IsNullOrWhiteSpace(text) Then Return Nothing

        Dim txt As New DBText()
        txt.TextString = text
        txt.Height = height
        txt.WidthFactor = WidthFactor
        txt.Rotation = rotation
        txt.HorizontalMode = hAlign
        txt.VerticalMode = vAlign
        txt.Position = pt
        txt.AlignmentPoint = pt
        txt.TextStyleId = EnsureStyle(db, tr)
        txt.LayerId = EnsureLayer(db, tr, layerName, aciIndex)
        If colorAci.HasValue Then txt.Color = Color.FromColorIndex(ColorMethod.ByAci, CShort(colorAci.Value))
        btr.AppendEntity(txt)
        tr.AddNewlyCreatedDBObject(txt, True)
        Return txt
    End Function

    ''' <summary>切换图纸后清空样式/图层缓存，避免复用失效 ObjectId。</summary>
    Private Sub ResetCache(db As Database)
        If Not ReferenceEquals(_lastDb, db) Then
            _styleId = ObjectId.Null
            _layers.Clear()
            _lastDb = db
        End If
    End Sub

End Module
