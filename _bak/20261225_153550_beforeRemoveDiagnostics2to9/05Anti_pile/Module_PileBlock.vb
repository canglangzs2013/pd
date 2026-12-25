Imports System.Globalization
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 桩平面块 XData 参数：1 方桩 / 2 圆桩；方桩直径为空，圆桩宽/高为空。
''' 程序名称 HWpile 为只读标识，用于识别本程序生成的桩块。
''' </summary>
Public Class PileData
    ''' <summary>XData 程序名称（不可修改）。</summary>
    Public Const AppName As String = "HWpile"
    Public Shared ReadOnly RegApp As String = app_name_simple & "_PILE"

    Public Property TypeId As Integer = 1
    Public Property Hgt As Double   ' 方桩截面高（垂直布置线方向，m）
    Public Property Wid As Double   ' 方桩截面宽（沿布置线方向，m）
    Public Property Dia As Double   ' 圆桩直径（m）

    Public ReadOnly Property IsSquare As Boolean
        Get
            Return TypeId <> 2
        End Get
    End Property

    ''' <summary>从块参照 XData 读取桩参数；非本程序桩块返回 Nothing。</summary>
    Public Shared Function FromXData(br As BlockReference) As PileData
        Dim rb As ResultBuffer = XDataHelper.Read(br, RegApp)
        If rb Is Nothing OrElse XDataHelper.GetString(rb, "APP=") <> AppName Then Return Nothing
        Dim d As New PileData()
        d.TypeId = XDataHelper.GetInt16(rb, 1)
        d.Hgt = XDataHelper.GetReal(rb, 1)
        d.Wid = XDataHelper.GetReal(rb, 2)
        d.Dia = XDataHelper.GetReal(rb, 3)
        Return d
    End Function

    ''' <summary>把桩参数写入块参照 XData。</summary>
    Public Sub WriteTo(br As BlockReference)
        Dim vals() As TypedValue = {
            New TypedValue(DxfCode.ExtendedDataAsciiString, "APP=" & AppName),
            New TypedValue(DxfCode.ExtendedDataInteger16, TypeId),
            New TypedValue(DxfCode.ExtendedDataReal, Hgt),
            New TypedValue(DxfCode.ExtendedDataReal, Wid),
            New TypedValue(DxfCode.ExtendedDataReal, Dia)}
        XDataHelper.Write(br, RegApp, vals)
    End Sub
End Class

''' <summary>
''' 桩平面块通用助手：图层、块定义命名、新建/复用属性块、插入块。
''' 平面布桩（hzpz）与文件导入（impz）共用，避免重复实现。
''' </summary>
Public Module PileBlockHelper

    Public Const ATT_TAG As String = "PILE_NO"

    ''' <summary>平面布桩 / 文件导入桩块轮廓默认线宽。</summary>
    Public Const PlanBlockWidth As Double = 0.05

    ''' <summary>方桩图层（洋红）。</summary>
    Public ReadOnly Property LayerSquare As String
        Get
            Return app_name_simple & "_桩_方桩"
        End Get
    End Property

    ''' <summary>圆桩图层（洋红）。</summary>
    Public ReadOnly Property LayerCircle As String
        Get
            Return app_name_simple & "_桩_圆桩"
        End Get
    End Property

    ''' <summary>平面中心线图层（青色）。</summary>
    Public ReadOnly Property LayerCenter As String
        Get
            Return app_name_simple & "_桩_平面中心线"
        End Get
    End Property

    ''' <summary>按桩型与截面尺寸生成块名：方桩 前缀_方桩_高_宽；圆桩 前缀_圆桩_直径。</summary>
    Public Function BuildBlockName(isSquare As Boolean, hgt As Double, wid As Double, dia As Double) As String
        If isSquare Then
            Return app_name_simple & "_方桩_" & FmtNum(hgt) & "_" & FmtNum(wid)
        End If
        Return app_name_simple & "_圆桩_" & FmtNum(dia)
    End Function

    ''' <summary>确保桩型图层存在（洋红）；已存在则沿用并刷成洋红，返回图层 ObjectId。</summary>
    Public Function EnsurePileLayer(db As Database, tr As Transaction, layerName As String) As ObjectId
        Dim lt As LayerTable = CType(tr.GetObject(db.LayerTableId, OpenMode.ForRead), LayerTable)
        Dim magenta As ZwSoft.ZwCAD.Colors.Color = ZwSoft.ZwCAD.Colors.Color.FromRgb(255, 0, 255)
        If lt.Has(layerName) Then
            Dim existRec As LayerTableRecord = CType(tr.GetObject(lt(layerName), OpenMode.ForWrite), LayerTableRecord)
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

    ''' <summary>确保平面中心线图层存在（青色 ACI 4），返回图层 ObjectId。</summary>
    Public Function EnsureCenterLayer(db As Database, tr As Transaction) As ObjectId
        Dim lt As LayerTable = CType(tr.GetObject(db.LayerTableId, OpenMode.ForRead), LayerTable)
        If lt.Has(LayerCenter) Then Return lt(LayerCenter)
        lt.UpgradeOpen()
        Dim rec As New LayerTableRecord()
        rec.Name = LayerCenter
        rec.Color = ZwSoft.ZwCAD.Colors.Color.FromColorIndex(ZwSoft.ZwCAD.Colors.ColorMethod.ByAci, 4)
        lt.Add(rec)
        tr.AddNewlyCreatedDBObject(rec, True)
        Return lt(LayerCenter)
    End Function

    ''' <summary>
    ''' 新建或复用同名属性块：已存在则返回其块定义与编号属性定义；
    ''' 否则按截面尺寸绘制方桩矩形 / 圆桩圆，并附加居中编号属性。
    ''' lineWidth 为桩身轮廓线宽；attHeight 为块内编号属性文字字高。
    ''' </summary>
    Public Sub EnsureBlock(db As Database, tr As Transaction, blockName As String, isSquare As Boolean,
                           hgt As Double, wid As Double, dia As Double, lineWidth As Double, attHeight As Double,
                           layerId As ObjectId, ByRef blockId As ObjectId, ByRef attDefId As ObjectId)
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)

        If bt.Has(blockName) Then
            blockId = bt(blockName)
            attDefId = ObjectId.Null
            Dim existRec As BlockTableRecord = CType(tr.GetObject(blockId, OpenMode.ForRead), BlockTableRecord)
            For Each oid As ObjectId In existRec
                Dim o As DBObject = tr.GetObject(oid, OpenMode.ForRead)
                If TypeOf o Is AttributeDefinition Then
                    attDefId = oid : Exit For
                End If
            Next
            Return
        End If

        bt.UpgradeOpen()
        Dim defRec As New BlockTableRecord()
        defRec.Name = blockName
        bt.Add(defRec)
        tr.AddNewlyCreatedDBObject(defRec, True)

        If isSquare Then
            Dim hw As Double = wid / 2.0, hh As Double = hgt / 2.0
            Dim pl As New Polyline()
            pl.AddVertexAt(0, New Point2d(-hw, -hh), 0, 0, 0)
            pl.AddVertexAt(1, New Point2d(hw, -hh), 0, 0, 0)
            pl.AddVertexAt(2, New Point2d(hw, hh), 0, 0, 0)
            pl.AddVertexAt(3, New Point2d(-hw, hh), 0, 0, 0)
            pl.Closed = True
            pl.ConstantWidth = lineWidth
            pl.LayerId = layerId
            defRec.AppendEntity(pl)
            tr.AddNewlyCreatedDBObject(pl, True)
        Else
            Dim cir As New Circle(Point3d.Origin, Vector3d.ZAxis, dia / 2.0)
            cir.LayerId = layerId
            defRec.AppendEntity(cir)
            tr.AddNewlyCreatedDBObject(cir, True)
        End If

        ' 编号属性：位于桩中心，水平/垂直均居中
        Dim def As New AttributeDefinition()
        def.Position = Point3d.Origin
        def.AlignmentPoint = Point3d.Origin
        def.TextString = "1"
        def.Tag = ATT_TAG
        def.Prompt = "桩编号"
        def.Height = attHeight
        def.WidthFactor = TextHelper.WidthFactor
        def.HorizontalMode = TextHorizontalMode.TextCenter
        def.VerticalMode = TextVerticalMode.TextVerticalMid
        def.TextStyleId = TextHelper.EnsureStyle(db, tr)
        def.LayerId = layerId
        defRec.AppendEntity(def)
        tr.AddNewlyCreatedDBObject(def, True)

        blockId = bt(blockName)
        attDefId = def.ObjectId
    End Sub

    ''' <summary>
    ''' 在指定位置插入桩块并写入编号文字；angleRad 为弧度（绕 Z 轴）。
    ''' 块朝向朝左（cos&lt;0）时编号翻转 180°，保证阅读方向不倒置。
    ''' </summary>
    Public Sub InsertPile(btr As BlockTableRecord, tr As Transaction, blockId As ObjectId,
                          attDefId As ObjectId, insPt As Point3d, angleRad As Double,
                          pileNoText As String, layerId As ObjectId, data As PileData)
        Dim br As New BlockReference(insPt, blockId)
        br.Rotation = angleRad
        br.LayerId = layerId
        btr.AppendEntity(br)
        tr.AddNewlyCreatedDBObject(br, True)

        If data IsNot Nothing Then data.WriteTo(br)

        If attDefId <> ObjectId.Null Then
            Dim attDef As AttributeDefinition = CType(tr.GetObject(attDefId, OpenMode.ForRead), AttributeDefinition)
            Dim att As New AttributeReference()
            att.SetAttributeFromBlock(attDef, br.BlockTransform)
            att.TextString = pileNoText
            att.LayerId = layerId
            att.Rotation = If(Math.Cos(angleRad) < 0, angleRad + Math.PI, angleRad)
            br.AttributeCollection.AppendAttribute(att)
            tr.AddNewlyCreatedDBObject(att, True)
        End If
    End Sub

    ''' <summary>数字按去尾零格式化为块名用字符串。</summary>
    Public Function FmtNum(v As Double) As String
        Return v.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

End Module
