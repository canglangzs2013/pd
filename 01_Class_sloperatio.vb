Imports System
Imports Autodesk.AutoCAD.ApplicationServices
Imports Autodesk.AutoCAD.DatabaseServices
Imports Autodesk.AutoCAD.EditorInput
Imports Autodesk.AutoCAD.Geometry
Imports Autodesk.AutoCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

Public Class Class_sloperatio

    ''' <summary>
    ''' 命令：DrawSlope
    ''' 功能：根据输入的坡率（如1:2.5），绘制一条二维斜线。
    ''' </summary>
    Private Const Eps As Double = 0.000001

    <CommandMethod("pdd")>
    Public Sub DrawSlopeLine()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name)

        ' 1. 输入坡率 1:m（m），回车取默认 1.5
        Dim slopeRatio As Double = 0.0
        Dim pso As New PromptDoubleOptions(vbLf & prefix_name & "请输入边坡坡率 (如 1:m 请输入m，默认1.5): ")
        pso.AllowNone = True
        Dim pdr As PromptDoubleResult = ed.GetDouble(pso)
        If pdr.Status = PromptStatus.OK Then
            slopeRatio = pdr.Value
        ElseIf pdr.Status = PromptStatus.None Then
            slopeRatio = 1.5
        Else
            Return
        End If
        If slopeRatio = 0 Then
            ed.WriteMessage(vbLf & "边坡坡率不能为 0。") : Return
        End If

        ' 2. 起点
        Dim pprStart As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请指定线起点: ")
        If pprStart.Status <> PromptStatus.OK Then Return
        Dim ptStart As Point3d = pprStart.Value

        ' 3. 方向参考点：只定左右/上下方向；长度模式下同时取其距离作为坡线长
        Dim pprRef As New PromptPointOptions(vbLf & prefix_name & "请指定方向参考点: ")
        pprRef.BasePoint = ptStart
        pprRef.UseBasePoint = True
        Dim pprResult As PromptPointResult = ed.GetPoint(pprRef)
        If pprResult.Status <> PromptStatus.OK Then Return
        Dim ptRef As Point3d = pprResult.Value

        Dim signX As Double = If(ptRef.X >= ptStart.X, 1.0, -1.0)
        Dim signY As Double = If(ptRef.Y >= ptStart.Y, 1.0, -1.0)

        ' 坡线与水平方向夹角：cos=m/√(1+m²)，sin=1/√(1+m²)
        Dim k As Double = 1.0 / Math.Sqrt(1.0 + slopeRatio * slopeRatio)
        Dim cosA As Double = slopeRatio * k
        Dim sinA As Double = k

        Dim endX As Double, endY As Double
        Dim useHeight As Boolean = PromptHelper.GetYesNo(ed, "是否按边坡高度画线")
        If useHeight Then
            ' 坡高为竖直方向高度 H；水平投影 = m·H，坡面长 = H·√(1+m²)
            Dim hgt As Double = PromptHelper.GetDouble(ed, "边坡高度（竖直方向，m）", 8.0)
            If Double.IsNaN(hgt) OrElse hgt <= Eps Then
                ed.WriteMessage(vbLf & "边坡高度必须大于 0，命令退出。") : Return
            End If
            Dim run As Double = slopeRatio * hgt
            endX = ptStart.X + signX * run
            endY = ptStart.Y + signY * hgt
        Else
            Dim refDist As Double = Dist2d(ptStart, ptRef)
            endX = ptStart.X + signX * refDist * cosA
            endY = ptStart.Y + signY * refDist * sinA
        End If

        Dim newPt As New Point3d(endX, endY, 0.0)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
            Dim pline1 As New Polyline()
            pline1.AddVertexAt(0, New Point2d(ptStart.X, ptStart.Y), 0, 0, 0)
            pline1.AddVertexAt(1, New Point2d(newPt.X, newPt.Y), 0, 0, 0)
            btr.AppendEntity(pline1)
            tr.AddNewlyCreatedDBObject(pline1, True)
            tr.Commit()
            ed.WriteMessage(vbLf & "坡线绘制完成！")
        End Using
    End Sub

    Private Shared Function Dist2d(a As Point3d, b As Point3d) As Double
        Return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y))
    End Function
    ''' <summary>
    ''' 命令：pdd
    ''' 功能：拾取2个点，计算连线的角度与边坡坡比1:N，输出到状态栏
    ''' </summary>
    ''' <summary>
    ''' 命令：pdd
    ''' 功能：拾取2个点，计算连线的角度与边坡坡比1:N，输出到状态栏+命令行
    ''' </summary>
    '<CommandMethod("gpd")>
    'Public Sub getSlope()
    '    Dim doc As Document = Application.DocumentManager.MdiActiveDocument
    '    Dim db As Database = doc.Database
    '    Dim ed As Editor = doc.Editor

    '    '拾取第1点
    '    Dim pprStart As PromptPointResult = ed.GetPoint(vbLf & "请选择第一个点：")
    '    If pprStart.Status <> PromptStatus.OK Then Return
    '    Dim pt1 As Point3d = pprStart.Value

    '    '拾取第2点，橡皮筋预览
    '    Dim opt2 As New PromptPointOptions(vbLf & "请选择第二个点：")
    '    opt2.BasePoint = pt1
    '    opt2.UseBasePoint = True
    '    Dim pprEnd As PromptPointResult = ed.GetPoint(opt2)
    '    If pprEnd.Status <> PromptStatus.OK Then Return
    '    Dim pt2 As Point3d = pprEnd.Value

    '    '投影XY平面二维计算，忽略Z
    '    Dim p1_2d As New Point2d(pt1.X, pt1.Y)
    '    Dim p2_2d As New Point2d(pt2.X, pt2.Y)

    '    Dim dx As Double = p2_2d.X - p1_2d.X
    '    Dim dy As Double = p2_2d.Y - p1_2d.Y

    '    Dim horizDist As Double = Math.Sqrt(dx ^ 2 + dy ^ 2) '水平投影长度
    '    Dim deltaY As Double = Math.Abs(dy) '竖向高差绝对值

    '    Dim statusMsg As String

    '    If Math.Abs(horizDist) < 0.00000001 Then
    '        '竖直线
    '        statusMsg = "【竖直】角度：90.00°，坡比：--（无水平分量）"
    '    ElseIf Math.Abs(deltaY) < 0.00000001 Then
    '        '水平线
    '        statusMsg = "【水平】角度：0.00°，坡比：--（无高差）"
    '    Else
    '        Dim angleRad As Double = Math.Atan2(Math.Abs(dy), horizDist)
    '        Dim angleDeg As Double = angleRad * 180.0 / Math.PI
    '        Dim slopeM As Double = horizDist / deltaY '坡比1:M中的M

    '        statusMsg = String.Format("角度:{0:F2}°   边坡坡比 1 : {1:F3}", angleDeg, slopeM)
    '    End If

    '    ' ==========中望CAD设置状态栏文字==========
    '    'Application.ShowStatusBarText(statusMsg)
    '    '命令行同时输出
    '    ed.WriteMessage(vbLf & statusMsg)
    'End Sub


    <CommandMethod("gpd")>
    Public Sub getSlope()
        Const Eps As Double = 0.00000001
        Const TextHeight As Double = 0.3    '文字高度
        Const TextGap As Double = 0.05      '文字与坡线之间的净间距（垂直于坡线）
        Const LayerSlopeText As String = "边坡_坡度标注文字"
        Dim layerName As String = app_name_simple & LayerSlopeText
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor


        ed.WriteMessage(vbLf & app_name)
        '拾取两点
        Dim pprStart As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择剖面线上第一个点：")
        If pprStart.Status <> PromptStatus.OK Then Return
        Dim pt1 As Point3d = pprStart.Value

        Dim opt2 As New PromptPointOptions(vbLf & prefix_name & "请选择剖面线上第二个点：")
        opt2.BasePoint = pt1
        opt2.UseBasePoint = True
        Dim pprEnd As PromptPointResult = ed.GetPoint(opt2)
        If pprEnd.Status <> PromptStatus.OK Then Return
        Dim pt2 As Point3d = pprEnd.Value

        '剖面：X水平、Y高程；统一为从左到右，使文字侧别与拾取顺序无关
        Dim ptA As Point3d = pt1
        Dim ptB As Point3d = pt2
        If ptB.X < ptA.X Then
            Dim tmp As Point3d = ptA
            ptA = ptB
            ptB = tmp
        End If
        Dim dx As Double = ptB.X - ptA.X
        Dim dy As Double = ptB.Y - ptA.Y
        Dim horizLen As Double = Math.Abs(dx)
        Dim dh As Double = Math.Abs(dy)

        Dim slopeText As String = ""
        Dim angleRad As Double = 0.0
        Dim statusMsg As String

        If horizLen < Eps Then
            statusMsg = "【竖直】角度：90.00°，坡比：--（无水平分量）"
        ElseIf dh < Eps Then
            statusMsg = "【水平】角度：0.00°，坡比：--（无高差）"
        Else
            Dim angleDeg As Double = Math.Atan2(dh, horizLen) * 180.0 / Math.PI
            Dim slopeM As Double = Math.Round(horizLen / dh, 3)
            '最多三位小数，省略末尾的 0：2→2，1.25→1.25，1.256→1.256，不出现 1.250
            slopeText = String.Format("1:{0:0.###}", slopeM)
            Dim slopePct As Double = dh / horizLen * 100.0  '百分比坡度 = 高差/水平距
            angleRad = Math.Atan2(dy, dx) '坡线整体方向角（用于文字旋转）
            statusMsg = String.Format("角度:{0:F2}°   边坡坡比 {1}   坡度 {2:F2}%", angleDeg, slopeText, slopePct)
        End If
        ed.WriteMessage(vbLf & statusMsg)

        '===== 标注文字（非水平、非竖直才写文字）=====
        If slopeText <> "" Then
            Dim midPt As Point3d = New Point3d((ptA.X + ptB.X) / 2.0, (ptA.Y + ptB.Y) / 2.0, 0)
            '左法线：方向已统一为从左到右，其 Y 分量恒为正，即文字恒位于线上侧
            '底部对齐：锚点即文字底边，偏移只取净间距，不再叠加半个字高
            Dim normalRad As Double = angleRad + Math.PI / 2.0
            Dim normalDist As Double = TextGap
            Dim offX As Double = Math.Cos(normalRad) * normalDist
            Dim offY As Double = Math.Sin(normalRad) * normalDist
            Dim textInsPt As Point3d = New Point3d(midPt.X + offX, midPt.Y + offY, 0)

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                Dim layerId As ObjectId = EnsureMagentaLayer(db, tr, layerName)
                Dim styleId As ObjectId = TextHelper.EnsureStyle(db, tr)
                Using txt As New DBText()
                    txt.Position = textInsPt
                    txt.TextString = slopeText
                    txt.TextStyleId = styleId
                    txt.Height = TextHeight
                    txt.WidthFactor = TextHelper.WidthFactor
                    txt.Rotation = angleRad
                    txt.LayerId = layerId
                    txt.HorizontalMode = TextHorizontalMode.TextCenter
                    txt.VerticalMode = TextVerticalMode.TextBottom
                    txt.AlignmentPoint = textInsPt
                    btr.AppendEntity(txt)
                    tr.AddNewlyCreatedDBObject(txt, True)
                End Using
                tr.Commit()
            End Using
        End If
    End Sub

    ''' <summary>确保图层存在并刷成洋红 RGB(255,0,255)，返回图层 ObjectId。</summary>
    Private Shared Function EnsureMagentaLayer(db As Database, tr As Transaction, layerName As String) As ObjectId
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


End Class