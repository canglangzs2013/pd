Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 桩专用：锚索锚杆块绘图助手与默认间距常量。
''' 仅桩立面（expjs / expdraw）使用，挡墙模块不引用。
''' </summary>
Public Module PileAnchorHelper

    ''' <summary>通用默认锚杆间距（m），桩未单独录入间距时采用。</summary>
    Public Const ANCHOR_MD As Decimal = 2.5D
    Private Const ANCHOR_RADIUS As Double = 0.1
    ''' <summary>锚索块外方半边长（m），方内居中画圆。</summary>
    Private Const CABLE_BOX_HALF As Double = 0.15
    ' 缓存：块名 -> 块定义 ObjectId（同一会话内避免重复查表）
    Private ReadOnly m_blockCache As New Dictionary(Of String, ObjectId)
    Private m_lastDb As Database = Nothing

    ''' <summary>在 (x, y) 插入锚索块（外方框内居中画圆）；块名与图层同名。</summary>
    Public Sub InsertCableBlock(btr As BlockTableRecord, tr As Transaction, db As Database,
                                name As String, x As Decimal, y As Decimal)
        If String.IsNullOrWhiteSpace(name) Then Return
        Dim layerId As ObjectId = TextHelper.EnsureLayer(db, tr, name, 3)
        Dim blockId As ObjectId = EnsureBlock(db, tr, name, layerId)

        Dim ins As New Point3d(CDbl(x), CDbl(y), 0)
        Dim br As New BlockReference(ins, blockId)
        br.LayerId = layerId
        btr.AppendEntity(br)
        tr.AddNewlyCreatedDBObject(br, True)
    End Sub

    ''' <summary>确保锚索块定义存在（外方闭合多段线 + 内圆），存在则复用。</summary>
    Private Function EnsureBlock(db As Database, tr As Transaction, name As String,
                                 layerId As ObjectId) As ObjectId
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        If Not ReferenceEquals(m_lastDb, db) Then
            m_blockCache.Clear()
            m_lastDb = db
        End If

        Dim cached As ObjectId
        If m_blockCache.TryGetValue(name, cached) AndAlso cached <> ObjectId.Null AndAlso bt.Has(name) Then
            Return cached
        End If

        If bt.Has(name) Then
            cached = bt(name)
            m_blockCache(name) = cached
            Return cached
        End If

        bt.UpgradeOpen()
        Dim defRec As New BlockTableRecord()
        defRec.Name = name
        bt.Add(defRec)
        tr.AddNewlyCreatedDBObject(defRec, True)

        ' 锚索块：外方闭合多段线，居中于原点
        Dim box As New Polyline()
        box.AddVertexAt(0, New Point2d(-CABLE_BOX_HALF, -CABLE_BOX_HALF), 0, 0, 0)
        box.AddVertexAt(1, New Point2d(CABLE_BOX_HALF, -CABLE_BOX_HALF), 0, 0, 0)
        box.AddVertexAt(2, New Point2d(CABLE_BOX_HALF, CABLE_BOX_HALF), 0, 0, 0)
        box.AddVertexAt(3, New Point2d(-CABLE_BOX_HALF, CABLE_BOX_HALF), 0, 0, 0)
        box.Closed = True
        box.LayerId = layerId
        defRec.AppendEntity(box)
        tr.AddNewlyCreatedDBObject(box, True)

        Dim cir As New Circle(New Point3d(0, 0, 0), Vector3d.ZAxis, ANCHOR_RADIUS)
        cir.LayerId = layerId
        defRec.AppendEntity(cir)
        tr.AddNewlyCreatedDBObject(cir, True)

        m_blockCache(name) = defRec.ObjectId
        Return defRec.ObjectId
    End Function

End Module
