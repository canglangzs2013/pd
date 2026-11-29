Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 锚杆挡墙专用：锚杆高程排布计算与锚杆块绘图助手。
''' 仅挡墙立面（mgjs / mgdraw）使用，桩模块不引用。
''' </summary>
Public Module WallAnchorHelper

    Private Const ANCHOR_RADIUS As Double = 0.1
    ' 缓存：块名 -> 块定义 ObjectId（同一会话内避免重复查表）
    Private ReadOnly m_blockCache As New Dictionary(Of String, ObjectId)
    Private m_lastDb As Database = Nothing

    ''' <summary>锚杆布置方式：1 自下而上（锚杆与地面线平行），2 自上而下（锚杆与顶梁平行），3 横平竖直。</summary>
    Public Enum AnchorMode
        ''' <summary>自设计底纵线向上起排，锚杆与地面线平行。</summary>
        BottomUp = 1
        ''' <summary>自设计顶纵线向下起排，锚杆与顶梁平行。</summary>
        TopDown = 2
        ''' <summary>各肋柱锚杆对齐到同一排线网格，锚杆横平竖直；基准高程由首柱确定，后续柱按自身柱顶向上补排。</summary>
        Aligned = 3
    End Enum

    ''' <summary>
    ''' 按指定方式计算单根肋柱的锚杆布置，返回自上而下锚杆标高列表。
    ''' </summary>
    ''' <param name="mode">布置方式</param>
    ''' <param name="yTop">肋柱顶高程（y_pile_top）</param>
    ''' <param name="ytSqx">设计顶纵线高程</param>
    ''' <param name="yGround">地面（嵌固）高程（yb_sqx）</param>
    ''' <param name="md">锚杆间距</param>
    ''' <param name="tMin">最上方锚杆距肋柱顶最小距离</param>
    ''' <param name="bMin">最下方锚杆距地面最小距离</param>
    ''' <param name="disStart">起始锚杆距地面线（方式1）或顶纵线（方式2）的距离</param>
    ''' <param name="yFirstAnchor">方式3 首柱首锚高程（跨肋柱共享，首柱写入，后续柱对齐）</param>
    Public Function CalcAnchorsByMode(mode As AnchorMode, yTop As Decimal, ytSqx As Decimal,
                                      yGround As Decimal, md As Decimal, tMin As Decimal,
                                      bMin As Decimal, disStart As Decimal,
                                      ByRef yFirstAnchor As Decimal?) As AnchorResult
        Dim elevations As New List(Of Decimal)()
        If md <= 0 OrElse yTop <= yGround Then Return New AnchorResult(elevations)

        Select Case mode
            Case AnchorMode.BottomUp
                ' 底部第一根：自地面线向上 disStart；向上累加，最上锚距肋柱顶须 ≥ tMin
                Dim bottom0 As Decimal = yGround + disStart
                If yTop - bottom0 < tMin Then Return New AnchorResult(elevations)
                Dim up As New List(Of Decimal)()
                Dim cur As Decimal = bottom0
                up.Add(cur)
                While True
                    Dim nxt As Decimal = cur + md
                    If nxt > yTop - tMin Then Exit While
                    up.Add(nxt)
                    cur = nxt
                End While
                up.Reverse()   ' 转换为自上而下存储
                Return New AnchorResult(up)

            Case AnchorMode.TopDown
                ' 顶部第一根：自设计顶纵线向下 disStart；向下累加，末锚距地面须 ≥ bMin
                Dim first As Decimal = ytSqx - disStart
                Return New AnchorResult(FillDown(first, yGround, md, bMin))

            Case AnchorMode.Aligned
                ' 首柱：肋柱顶下推 tMin，向下 0.5m 取整得对齐基准 yFirstAnchor；该基准仅确定横平竖直的排线网格。
                Dim baseY As Decimal = yTop - tMin
                If yFirstAnchor Is Nothing Then
                    Dim yf As Decimal = RoundHelper.Floor05(baseY)
                    If yf > baseY Then yf = RoundHelper.Floor05(yf - 0.0001D)
                    yFirstAnchor = yf
                End If
                ' 各柱锚杆均落在基准网格 { yFirstAnchor + n·md } 上，横平竖直；
                ' 取网格中不高于本柱 baseY 的最高一排：本柱冠梁顶更高时在基准线之上向上补排，避免漏锚杆。
                Dim n As Decimal = Math.Floor((baseY - yFirstAnchor.Value) / md)
                Dim top As Decimal = yFirstAnchor.Value + n * md
                Return New AnchorResult(FillDown(top, yGround, md, bMin))
        End Select
        Return New AnchorResult(elevations)
    End Function

    ''' <summary>自首锚标高向下按 md 排布，末锚距地面须 ≥ bMin；返回自上而下标高列表。</summary>
    Private Function FillDown(first As Decimal, yGround As Decimal, md As Decimal,
                              bMin As Decimal) As List(Of Decimal)
        Dim list As New List(Of Decimal)()
        If first - yGround < bMin Then Return list
        Dim cur As Decimal = first
        list.Add(cur)
        While True
            Dim nxt As Decimal = cur - md
            If nxt - yGround < bMin Then Exit While
            list.Add(nxt)
            cur = nxt
        End While
        Return list
    End Function

    ''' <summary>在 (x, y) 插入锚杆块（圆心在插入点的圆）；块名与图层同名。</summary>
    Public Sub InsertAnchorBlock(btr As BlockTableRecord, tr As Transaction, db As Database,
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

    ''' <summary>确保锚杆块定义存在（圆），存在则复用。</summary>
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
