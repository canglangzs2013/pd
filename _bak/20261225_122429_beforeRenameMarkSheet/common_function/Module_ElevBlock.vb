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
    Private Const TRI_WIDTH As Double = 0.01
    Private Const TRI_HALF As Double = 0.15   ' 三角形半宽
    Private Const TRI_H As Double = 0.2        ' 三角形高度
    Private Const TEXT_GAP As Double = 0.1     ' 底部块文字与三角横边的间隙

    ' 缓存：块名 -> 块定义 / 属性定义 ObjectId（同一会话内避免重复查表）
    Private ReadOnly m_cache As New Dictionary(Of String, BlockCache)
    Private m_lastDb As Database = Nothing

    Private Structure BlockCache
        Public BlockId As ObjectId
        Public AttDefId As ObjectId
    End Structure

    ''' <summary>
    ''' 顶部高程块（桩顶 / 冠梁顶、剖面图标高注记）：三角尖点朝下落在插入点，横边在上方，文字在横边之上。
    ''' 块名与图层同名（由调用方传入 name）；不共享块的符号把字高等区分信息写进 name（如 HW_高程符号_剖面标注_3.5）。
    ''' 尺寸随字高等比：比例系数 k = 字高 / TEXT_H（基准字高 0.35），三角半宽、高、线宽都乘 k；
    ''' 文字与横边的间隙 gap 为绝对值，不参与缩放。尺寸只在块首次创建时生效，同名块直接复用。
    ''' </summary>
    Public Sub InsertElevBlockTop(btr As BlockTableRecord, tr As Transaction, db As Database,
                                   name As String, x As Decimal, y As Decimal, text As String,
                                   Optional textH As Double = TEXT_H, Optional gap As Double = TEXT_GAP)
        If String.IsNullOrWhiteSpace(name) OrElse String.IsNullOrWhiteSpace(text) Then Return
        Dim k As Double = textH / TEXT_H
        Dim layerId As ObjectId = EnsureLayer(db, tr, name, 6)
        Dim cache As BlockCache = EnsureBlock(db, tr, name, layerId, False,
                                              TRI_HALF * k, TRI_H * k, textH, gap, TRI_WIDTH * k)
        InsertRef(btr, tr, cache, layerId, CDbl(x), CDbl(y), text)
    End Sub

    ''' <summary>
    ''' 底部高程块（桩底 / 肋柱底）：三角形颠倒，尖点朝上落在插入点，横边在下方，文字在横边之下。
    ''' 图层/块名为 name 后追加“_底”，与顶部块分层；尺寸随字高按同一比例系数缩放。
    ''' </summary>
    Public Sub InsertElevBlockBottom(btr As BlockTableRecord, tr As Transaction, db As Database,
                                      name As String, x As Decimal, y As Decimal, text As String,
                                      Optional textH As Double = TEXT_H, Optional gap As Double = TEXT_GAP)
        If String.IsNullOrWhiteSpace(name) OrElse String.IsNullOrWhiteSpace(text) Then Return
        Dim k As Double = textH / TEXT_H
        Dim botName As String = name & "_底"
        Dim layerId As ObjectId = EnsureLayer(db, tr, botName, 6)
        Dim cache As BlockCache = EnsureBlock(db, tr, botName, layerId, True,
                                              TRI_HALF * k, TRI_H * k, textH, gap, TRI_WIDTH * k)
        InsertRef(btr, tr, cache, layerId, CDbl(x), CDbl(y), text)
    End Sub

    ''' <summary>在插入点放置块参照并写入高程属性。</summary>
    Private Sub InsertRef(btr As BlockTableRecord, tr As Transaction, cache As BlockCache,
                           layerId As ObjectId, x As Double, y As Double, text As String)
        Dim ins As New Point3d(x, y, 0)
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

    ''' <summary>确保同名块定义存在；存在则复用并取出属性定义 ObjectId。flipped=True 为底部颠倒三角。
    ''' 尺寸参数返回默认值时沿用桩基模块的老口径；剖面图标高等量级不同，由调用方显式传入。</summary>
    Private Function EnsureBlock(db As Database, tr As Transaction, name As String,
                                  layerId As ObjectId, flipped As Boolean,
                                  Optional triHalf As Double = TRI_HALF, Optional triH As Double = TRI_H,
                                  Optional textH As Double = TEXT_H, Optional gap As Double = TEXT_GAP,
                                  Optional triWidth As Double = TRI_WIDTH) As BlockCache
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

        ' 三角形：顶部块插入点(0,0)=下尖点、横边 y=+triH；底部块颠倒，尖点在上、横边 y=-triH
        Dim tri As New Polyline()
        If flipped Then
            tri.AddVertexAt(0, New Point2d(0, 0), 0, 0, 0)
            tri.AddVertexAt(1, New Point2d(triHalf, -triH), 0, 0, 0)
            tri.AddVertexAt(2, New Point2d(-triHalf, -triH), 0, 0, 0)
        Else
            tri.AddVertexAt(0, New Point2d(0, 0), 0, 0, 0)
            tri.AddVertexAt(1, New Point2d(triHalf, triH), 0, 0, 0)
            tri.AddVertexAt(2, New Point2d(-triHalf, triH), 0, 0, 0)
        End If
        tri.Closed = True
        If triWidth > 0.0 Then tri.ConstantWidth = triWidth Else tri.ColorIndex = 256
        tri.LayerId = layerId
        defRec.AppendEntity(tri)
        tr.AddNewlyCreatedDBObject(tri, True)

        ' 高程属性文字：顶部块在横边之上（底部对齐 y=+triH）；底部块在横边之下留 gap 间隙（顶部对齐）。
        ' 注意：必须先设 HorizontalMode/VerticalMode，最后再赋 AlignmentPoint，
        ' 否则切换对齐模式会把对齐点重置为 (0,0)。
        Dim edgeY As Double = If(flipped, -triH - gap, triH)
        Dim def As New AttributeDefinition()
        def.TextString = "0.00"
        def.Tag = "ELEV"
        def.Prompt = "高程"
        def.Height = textH
        def.WidthFactor = TextHelper.WidthFactor
        def.HorizontalMode = TextHorizontalMode.TextCenter
        def.VerticalMode = If(flipped, TextVerticalMode.TextTop, TextVerticalMode.TextBottom)
        def.Position = New Point3d(0, edgeY, 0)
        def.AlignmentPoint = New Point3d(0, edgeY, 0)
        def.TextStyleId = TextHelper.EnsureStyle(db, tr)
        def.LayerId = layerId
        defRec.AppendEntity(def)
        tr.AddNewlyCreatedDBObject(def, True)

        cached = New BlockCache() With {.BlockId = bt(name), .AttDefId = def.ObjectId}
        m_cache(name) = cached
        Return cached
    End Function

    ''' <summary>确保图层存在（缺省 ACI 颜色），返回图层 ObjectId。</summary>
    Private Function EnsureLayer(db As Database, tr As Transaction, layerName As String, aciIndex As Integer) As ObjectId
        Return TextHelper.EnsureLayer(db, tr, layerName, aciIndex)
    End Function

End Module
