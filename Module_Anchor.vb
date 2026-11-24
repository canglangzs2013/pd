Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 通用锚杆布置计算与锚杆块绘图助手，锚杆挡墙、抗滑桩立面均可复用。
''' </summary>
Public Module AnchorHelper

    Private Const ANCHOR_RADIUS As Double = 0.1
    ''' <summary>通用默认锚杆间距（m），抗滑桩未单独录入间距时采用。</summary>
    Public Const ANCHOR_MD As Decimal = 2.5D
    ' 缓存：块名 -> 块定义 ObjectId（同一会话内避免重复查表）
    Private ReadOnly m_blockCache As New Dictionary(Of String, ObjectId)
    Private m_lastDb As Database = Nothing

    ''' <summary>向下按 0.5m 取整：15.9→15.5，15.1→15.0。纯 Decimal 运算，避免浮点灰尘。</summary>
    Public Function Floor05(v As Decimal) As Decimal
        Return Math.Floor(v * 2) / 2
    End Function

    ''' <summary>
    ''' 计算单根肋柱/桩的锚杆布置。
    ''' </summary>
    ''' <param name="yTop">肋柱(桩)顶高程</param>
    ''' <param name="yGround">地面(嵌固)高程</param>
    ''' <param name="md">锚杆间距</param>
    ''' <param name="tMin">首锚距肋柱顶最小距离</param>
    ''' <param name="bMin">末锚距地面最小距离</param>
    Public Function CalcAnchors(yTop As Decimal, yGround As Decimal, md As Decimal,
                                 tMin As Decimal, bMin As Decimal) As AnchorResult
        Dim elevations As New List(Of Decimal)()
        If md <= 0 OrElse yTop <= yGround Then Return New AnchorResult(elevations)

        ' 首锚：自肋柱顶下探 tMin，再向下按 0.5m 取整
        Dim first As Decimal = Floor05(yTop - tMin)
        ' 首锚不得高于“顶 - tMin”；距地面不足 bMin 则不布置
        If first > yTop - tMin Then first = Floor05(first - 0.0001D)
        If first - yGround < bMin Then Return New AnchorResult(elevations)

        Dim cur As Decimal = first
        elevations.Add(cur)

        ' 后续按 md 向下，末锚距地面须 ≥ bMin
        While True
            Dim nextY As Decimal = cur - md
            If nextY - yGround < bMin Then Exit While
            elevations.Add(nextY)
            cur = nextY
        End While
        Return New AnchorResult(elevations)
    End Function

    ''' <summary>
    ''' 在 (x, y) 插入锚杆块（圆心在插入点的圆）；块名与图层同名。
    ''' </summary>
    Public Sub InsertAnchorBlock(btr As BlockTableRecord, tr As Transaction, db As Database,
                                 name As String, x As Decimal, y As Decimal)
        If String.IsNullOrWhiteSpace(name) Then Return

        Dim layerId As ObjectId = EnsureLayer(db, tr, name, 3)
        Dim blockId As ObjectId = EnsureBlock(db, tr, name, layerId)

        Dim ins As New Point3d(CDbl(x), CDbl(y), 0)
        Dim br As New BlockReference(ins, blockId)
        br.LayerId = layerId
        btr.AppendEntity(br)
        tr.AddNewlyCreatedDBObject(br, True)
    End Sub

    ''' <summary>确保锚杆块定义存在（原点圆心圆），存在则复用。</summary>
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

        Dim cir As New Circle(New Point3d(0, 0, 0), Vector3d.ZAxis, ANCHOR_RADIUS)
        cir.LayerId = layerId
        defRec.AppendEntity(cir)
        tr.AddNewlyCreatedDBObject(cir, True)

        m_blockCache(name) = defRec.ObjectId
        Return defRec.ObjectId
    End Function

    ''' <summary>确保图层存在（ACI 绿色 3），返回 ObjectId。</summary>
    Private Function EnsureLayer(db As Database, tr As Transaction, layerName As String, aciIndex As Integer) As ObjectId
        Dim lt As LayerTable = tr.GetObject(db.LayerTableId, OpenMode.ForRead)
        If lt.Has(layerName) Then Return lt(layerName)
        lt.UpgradeOpen()
        Dim rec As New LayerTableRecord()
        rec.Name = layerName
        rec.Color = ZwSoft.ZwCAD.Colors.Color.FromColorIndex(ZwSoft.ZwCAD.Colors.ColorMethod.ByAci, CShort(aciIndex))
        lt.Add(rec)
        tr.AddNewlyCreatedDBObject(rec, True)
        Return lt(layerName)
    End Function

End Module

''' <summary>锚杆计算结果：自上而下锚杆标高列表。</summary>
Public Class AnchorResult
    Public ReadOnly Elevations As List(Of Decimal)

    Public Sub New(elevations As List(Of Decimal))
        Me.Elevations = elevations
    End Sub

    Public ReadOnly Property Count As Integer
        Get
            Return Elevations.Count
        End Get
    End Property
End Class
