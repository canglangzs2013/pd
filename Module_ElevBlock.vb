Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Colors

''' <summary>
''' 通用高程属性块助手。
''' 块名、块内三角多段线与属性文字图层、块参照图层三者同名（由调用方传入 name）。
''' 块定义不存在时先创建；同名块直接复用。插入坐标为 Decimal。
''' </summary>
Public Module ElevBlockHelper

    Private Const TEXT_H As Double = 0.35
    Private Const TEXT_WF As Double = 0.7
    Private Const TRI_WIDTH As Double = 0.01
    Private ReadOnly TEXT_STYLE As String = app_name_simple & "_宋体"

    ' 缓存：块名 -> 块定义 / 属性定义 ObjectId（同一会话内避免重复查表）
    Private ReadOnly m_cache As New Dictionary(Of String, BlockCache)
    Private m_lastDb As Database = Nothing

    Private Structure BlockCache
        Public BlockId As ObjectId
        Public AttDefId As ObjectId
    End Structure

    ''' <summary>
    ''' 在 (x, y) 插入高程属性块。
    ''' </summary>
    ''' <param name="btr">当前空间块表记录</param>
    ''' <param name="tr">事务</param>
    ''' <param name="db">数据库</param>
    ''' <param name="name">块名（同时作为图层名）</param>
    ''' <param name="x">插入点 X（Decimal）</param>
    ''' <param name="y">插入点 Y（Decimal）</param>
    ''' <param name="text">高程属性值</param>
    Public Sub InsertElevBlock(btr As BlockTableRecord, tr As Transaction, db As Database,
                                name As String, x As Decimal, y As Decimal, text As String)
        If String.IsNullOrWhiteSpace(name) OrElse String.IsNullOrWhiteSpace(text) Then Return

        Dim layerId As ObjectId = EnsureLayer(db, tr, name, 6)
        Dim cache As BlockCache = EnsureBlock(db, tr, name, layerId)

        Dim ins As New Point3d(CDbl(x), CDbl(y), 0)
        Dim br As New BlockReference(ins, cache.BlockId)
        br.LayerId = layerId
        btr.AppendEntity(br)
        tr.AddNewlyCreatedDBObject(br, True)

        If cache.AttDefId <> ObjectId.Null Then
            Dim attDef As AttributeDefinition =
                CType(tr.GetObject(cache.AttDefId, OpenMode.ForRead), AttributeDefinition)
            Dim att As New AttributeReference()
            att.SetAttributeFromBlock(attDef, br.BlockTransform)
            att.TextString = text
            att.LayerId = layerId
            br.AttributeCollection.AppendAttribute(att)
            tr.AddNewlyCreatedDBObject(att, True)
        End If
    End Sub

    ''' <summary>确保同名块定义存在；存在则复用并取出属性定义 ObjectId。</summary>
    Private Function EnsureBlock(db As Database, tr As Transaction, name As String,
                                  layerId As ObjectId) As BlockCache
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)

        ' 切换图纸后清空旧库缓存，避免复用失效 ObjectId
        If Not ReferenceEquals(m_lastDb, db) Then
            m_cache.Clear()
            m_lastDb = db
        End If

        Dim cached As BlockCache
        If m_cache.TryGetValue(name, cached) AndAlso cached.BlockId <> ObjectId.Null AndAlso bt.Has(name) Then
            Return cached
        End If

        If bt.Has(name) Then
            ' 复用已有块定义，扫描其属性定义
            Dim rec As BlockTableRecord = tr.GetObject(bt(name), OpenMode.ForRead)
            Dim attDefId As ObjectId = ObjectId.Null
            For Each oid As ObjectId In rec
                Dim o As DBObject = tr.GetObject(oid, OpenMode.ForRead)
                If TypeOf o Is AttributeDefinition Then
                    attDefId = oid
                    Exit For
                End If
            Next
            cached = New BlockCache() With {.BlockId = bt(name), .AttDefId = attDefId}
            m_cache(name) = cached
            Return cached
        End If

        bt.UpgradeOpen()
        Dim defRec As New BlockTableRecord()
        defRec.Name = name
        bt.Add(defRec)
        tr.AddNewlyCreatedDBObject(defRec, True)

        ' 三角形：插入点(0,0)=底部尖点，底边在 y+0.2
        Dim tri As New Polyline()
        tri.AddVertexAt(0, New Point2d(0, 0), 0, 0, 0)
        tri.AddVertexAt(1, New Point2d(0.15, 0.2), 0, 0, 0)
        tri.AddVertexAt(2, New Point2d(-0.15, 0.2), 0, 0, 0)
        tri.Closed = True
        tri.ConstantWidth = TRI_WIDTH
        tri.LayerId = layerId
        defRec.AppendEntity(tri)
        tr.AddNewlyCreatedDBObject(tri, True)

        ' 高程属性文字：底边对齐三角顶边 y=0.2，水平居中、底部对齐。
        ' 注意：必须先设 HorizontalMode/VerticalMode，最后再赋 AlignmentPoint，
        ' 否则切换对齐模式会把对齐点重置为 (0,0)。
        Dim def As New AttributeDefinition()
        def.TextString = "0.00"
        def.Tag = "ELEV"
        def.Prompt = "高程"
        def.Height = TEXT_H
        def.WidthFactor = TEXT_WF
        def.HorizontalMode = TextHorizontalMode.TextCenter
        def.VerticalMode = TextVerticalMode.TextBottom
        def.Position = New Point3d(0, 0.2, 0)
        def.AlignmentPoint = New Point3d(0, 0.2, 0)
        def.TextStyleId = EnsureTextStyle(db, tr)
        def.LayerId = layerId
        defRec.AppendEntity(def)
        tr.AddNewlyCreatedDBObject(def, True)

        cached = New BlockCache() With {.BlockId = bt(name), .AttDefId = def.ObjectId}
        m_cache(name) = cached
        Return cached
    End Function

    ''' <summary>确保图层存在（ACI 洋红 6），返回图层 ObjectId。</summary>
    Private Function EnsureLayer(db As Database, tr As Transaction, layerName As String, aciIndex As Integer) As ObjectId
        Dim lt As LayerTable = tr.GetObject(db.LayerTableId, OpenMode.ForRead)
        If lt.Has(layerName) Then Return lt(layerName)
        lt.UpgradeOpen()
        Dim rec As New LayerTableRecord()
        rec.Name = layerName
        rec.Color = Color.FromColorIndex(ColorMethod.ByAci, CShort(aciIndex))
        lt.Add(rec)
        tr.AddNewlyCreatedDBObject(rec, True)
        Return lt(layerName)
    End Function

    ''' <summary>确保宋体文字样式存在；失败回退当前默认样式。</summary>
    Private Function EnsureTextStyle(db As Database, tr As Transaction) As ObjectId
        Try
            Dim tt As TextStyleTable = CType(tr.GetObject(db.TextStyleTableId, OpenMode.ForRead), TextStyleTable)
            If tt.Has(TEXT_STYLE) Then Return tt(TEXT_STYLE)
            tt.UpgradeOpen()

            Dim cs As Integer = 134, pf As Integer = 0, fBold As Boolean = False, fItalic As Boolean = False
            Try
                Dim defRec As TextStyleTableRecord = CType(tr.GetObject(db.TextStyle, OpenMode.ForRead), TextStyleTableRecord)
                Dim dfd = defRec.Font
                cs = dfd.CharacterSet
                pf = dfd.PitchAndFamily
                fBold = dfd.Bold
                fItalic = dfd.Italic
            Catch
            End Try

            Dim rec As New TextStyleTableRecord()
            rec.Name = TEXT_STYLE
            rec.BigFontFileName = ""
            rec.Font = New ZwSoft.ZwCAD.GraphicsInterface.FontDescriptor("宋体", fBold, fItalic, cs, pf)
            tt.Add(rec)
            tr.AddNewlyCreatedDBObject(rec, True)
            Return tt(TEXT_STYLE)
        Catch
            Return db.TextStyle
        End Try
    End Function

End Module
