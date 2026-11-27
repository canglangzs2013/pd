Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry

''' <summary>
''' 通用尺寸标注助手：CAD 原生 RotatedDimension，支持竖向 / 水平两种方向。
''' 坐标为未平移的模型坐标，整体偏移 ox/oy 由调用方传入；text 覆盖自动测量值。
''' </summary>
Public Module DimHelper

    ''' <summary>竖向标注：同一 X 上 y1~y2 两点，尺寸线向 +X 偏移 off。</summary>
    Public Sub AddVerticalDim(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                              styleId As ObjectId, x As Double, y1 As Double, y2 As Double,
                              off As Double, text As String, txtH As Double, txtWf As Double,
                              ox As Double, oy As Double)
        Dim p1 As New Point3d(x + ox, y1 + oy, 0)
        Dim p2 As New Point3d(x + ox, y2 + oy, 0)
        Dim pDim As New Point3d(x + off + ox, (y1 + y2) / 2.0 + oy, 0)
        BuildDim(btr, tr, layerId, styleId, Math.PI / 2.0, p1, p2, pDim, text, txtH, txtWf)
    End Sub

    ''' <summary>水平标注：同一 Y 上 x1~x2 两点，尺寸线向 +Y 偏移 off。</summary>
    Public Sub AddHorizontalDim(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                styleId As ObjectId, x1 As Double, x2 As Double, y As Double,
                                off As Double, text As String, txtH As Double, txtWf As Double,
                                ox As Double, oy As Double)
        Dim p1 As New Point3d(x1 + ox, y + oy, 0)
        Dim p2 As New Point3d(x2 + ox, y + oy, 0)
        Dim pDim As New Point3d((x1 + x2) / 2.0 + ox, y + off + oy, 0)
        BuildDim(btr, tr, layerId, styleId, 0.0, p1, p2, pDim, text, txtH, txtWf)
    End Sub

    ''' <summary>按方向角生成旋转标注实体并入库。</summary>
    Private Sub BuildDim(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                         styleId As ObjectId, rotation As Double, p1 As Point3d, p2 As Point3d,
                         pDim As Point3d, text As String, txtH As Double, txtWf As Double)
        Dim dimEnt As New RotatedDimension(rotation, p1, p2, pDim, text, styleId)
        dimEnt.LayerId = layerId
        dimEnt.TextStyleId = styleId
        dimEnt.Dimtxt = txtH
        dimEnt.Dimgap = 0.05
        dimEnt.Dimdec = 2
        dimEnt.Dimasz = 0.2
        dimEnt.Dimexe = 0.1   ' 尺寸界线超出尺寸线的长度
        dimEnt.Dimexo = 0.1   ' 标注原点（插入点）到尺寸界线起点的偏移
        btr.AppendEntity(dimEnt)
        tr.AddNewlyCreatedDBObject(dimEnt, True)
    End Sub

End Module
