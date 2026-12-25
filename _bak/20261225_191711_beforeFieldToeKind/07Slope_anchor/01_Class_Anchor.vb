Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 边坡锚杆命令（边坡绘制组）：
''' adrw 选坡绘制锚杆：点取坡面起终点，输入倾角/长度，从较低处向高处等间距布置，参数写入 XData，头部标注随参数生成。
''' asgl 绘制单根锚杆：点插入点与方向点定左右，参数取默认值，后续用 aedt 调整。
''' aedt 修改锚杆参数：弹窗编辑名称/类型/倾角/长度/锚固段/直径，起点与水平侧别不变，仅更新终点、XData 与标注。
''' abrs 锚杆格式刷：以源锚杆参数套用至多选目标锚杆，刷新图形与标注。
''' 锚杆多段线与标注文字通过 XData 双向句柄挂接，改参数时按句柄直取文字，不做就近猜测。
''' </summary>
Public Class Class_Anchor

    ''' <summary>adrw：选坡绘制锚杆。</summary>
    <CommandMethod("ANDRW")>
    Public Sub DrawSlopeAnchors()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "选坡绘制锚杆 adrw")

        Dim pp1 As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择边坡坡面起始点：")
        If pp1.Status <> PromptStatus.OK Then Return
        Dim pt1 As Point3d = pp1.Value

        Dim opt2 As New PromptPointOptions(vbLf & prefix_name & "请选择边坡坡面终止点：")
        opt2.BasePoint = pt1 : opt2.UseBasePoint = True
        Dim pp2 As PromptPointResult = ed.GetPoint(opt2)
        If pp2.Status <> PromptStatus.OK Then Return
        Dim pt2 As Point3d = pp2.Value

        Dim slopeLen As Double = SlopeAnchorHelper.Dist2d(pt1, pt2)
        If slopeLen < SlopeAnchorHelper.Eps Then
            ed.WriteMessage(vbLf & "坡面两点距离为 0，命令退出。") : Return
        End If

        Dim spacing As Double = PromptHelper.GetDouble(ed, "锚杆沿坡面间距", SlopeAnchorHelper.DefaultSpacing)
        If Double.IsNaN(spacing) Then Return
        If spacing <= SlopeAnchorHelper.Eps Then
            ed.WriteMessage(vbLf & "锚杆间距必须大于 0，命令退出。") : Return
        End If

        Dim data As New AnchorData()
        data.Angle = PromptHelper.GetDouble(ed, "锚杆倾角（度）", 20.0)
        If Double.IsNaN(data.Angle) Then Return
        data.Length = PromptHelper.GetDouble(ed, "锚杆长度（m）", 5.5)
        If Double.IsNaN(data.Length) OrElse data.Length <= SlopeAnchorHelper.Eps Then Return

        ' 低端点 → 高端点（水平时按 X 定左右），坡面单位切向 tangent
        Dim ptLow As Point3d = pt1, ptHigh As Point3d = pt2
        If pt2.Y < pt1.Y OrElse (Math.Abs(pt2.Y - pt1.Y) < SlopeAnchorHelper.Eps AndAlso pt2.X < pt1.X) Then
            ptLow = pt2 : ptHigh = pt1
        End If
        Dim tangent As New Vector3d((ptHigh.X - ptLow.X) / slopeLen, (ptHigh.Y - ptLow.Y) / slopeLen, 0)

        Dim count As Integer = CountAnchors(slopeLen, spacing)
        If count < 1 Then
            ed.WriteMessage(vbLf & "坡面长度不足以布置锚杆，命令退出。") : Return
        End If
        Dim gap0 As Double = (slopeLen - (count - 1) * spacing) / 2.0
        If count = 1 Then gap0 = slopeLen / 2.0

        Dim side As Double = 1.0
        If Math.Abs(tangent.X) > SlopeAnchorHelper.Eps Then side = Math.Sign(tangent.X)
        Dim dir As Vector3d = SlopeAnchorHelper.AnchorDir(data.Angle, side)

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
            Dim layerId As ObjectId = SlopeAnchorHelper.EnsureLayer(db, tr, SlopeAnchorHelper.LayerAnchor)
            Dim styleId As ObjectId = TextHelper.EnsureStyle(db, tr)
            XDataHelper.EnsureRegApp(db, tr, SlopeAnchorHelper.XdataApp)

            For i As Integer = 0 To count - 1
                Dim along As Double = gap0 + i * spacing
                Dim head As New Point3d(ptLow.X + tangent.X * along, ptLow.Y + tangent.Y * along, 0)
                Dim endPt As New Point3d(head.X + dir.X * data.Length, head.Y + dir.Y * data.Length, 0)
                AppendAnchor(btr, tr, layerId, styleId, head, endPt, data)
            Next

            tr.Commit()
            ed.WriteMessage(vbLf & "共布置锚杆 " & count & " 根，坡面长 " & slopeLen.ToString("0.##") & " m。")
        End Using
    End Sub

    ''' <summary>asgl：绘制单根锚杆/索。点插入点与方向点（仅定左右），参数取默认值，后续用 aedt 调整。</summary>
    <CommandMethod("ANSGL")>
    Public Sub DrawSingleAnchor()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "绘制单根锚杆 asgl")

        Dim pp1 As PromptPointResult = ed.GetPoint(vbLf & prefix_name & "请选择锚杆插入点：")
        If pp1.Status <> PromptStatus.OK Then Return
        Dim head As Point3d = pp1.Value

        Dim opt2 As New PromptPointOptions(vbLf & prefix_name & "请选择方向点（仅确认左/右）：")
        opt2.BasePoint = head : opt2.UseBasePoint = True
        Dim pp2 As PromptPointResult = ed.GetPoint(opt2)
        If pp2.Status <> PromptStatus.OK Then Return

        Dim side As Double = 1.0
        If Math.Abs(pp2.Value.X - head.X) > SlopeAnchorHelper.Eps Then side = Math.Sign(pp2.Value.X - head.X)

        Dim data As New AnchorData()
        data.Length = 10.0
        Dim dir As Vector3d = SlopeAnchorHelper.AnchorDir(data.Angle, side)
        Dim endPt As New Point3d(head.X + dir.X * data.Length, head.Y + dir.Y * data.Length, 0)

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
            Dim layerId As ObjectId = SlopeAnchorHelper.EnsureLayer(db, tr, SlopeAnchorHelper.LayerAnchor)
            Dim styleId As ObjectId = TextHelper.EnsureStyle(db, tr)
            XDataHelper.EnsureRegApp(db, tr, SlopeAnchorHelper.XdataApp)
            AppendAnchor(btr, tr, layerId, styleId, head, endPt, data)
            tr.Commit()
            ed.WriteMessage(vbLf & "单根锚杆已绘制，可用 aedt 修改参数。")
        End Using
    End Sub

    ''' <summary>aedt：弹窗编辑锚杆参数，起点与水平侧别不变，更新终点、XData 与标注。</summary>
    <CommandMethod("ANEDT")>
    Public Sub EditAnchor()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        Dim opt As PromptEntityOptions = New PromptEntityOptions(vbLf & prefix_name & "请选择锚杆：")
        opt.SetRejectMessage(vbLf & prefix_name & "无效的对象，请选择锚杆多段线。")
        opt.AddAllowedClass(GetType(Polyline), False)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return

        Dim p0 As Point2d, p1 As Point2d, side As Double = 1.0
        Dim data As AnchorData, labelHandle As String = ""
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim pl As Polyline = TryCast(tr.GetObject(res.ObjectId, OpenMode.ForRead), Polyline)
            If pl Is Nothing OrElse pl.NumberOfVertices < 2 Then
                ed.WriteMessage(vbLf & "所选对象不是锚杆多段线，命令退出。") : Return
            End If
            p0 = pl.GetPoint2dAt(0) : p1 = pl.GetPoint2dAt(1)
            If Math.Abs(p1.X - p0.X) > SlopeAnchorHelper.Eps Then side = Math.Sign(p1.X - p0.X)
            data = SlopeAnchorHelper.ReadData(pl, labelHandle)
            If data Is Nothing Then
                ed.WriteMessage(vbLf & "未读取到锚杆参数（XData），命令退出。") : Return
            End If
            tr.Commit()
        End Using

        Using form As New AnchorEditForm(data)
            If form.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            data = form.Result
        End Using

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim pl As Polyline = TryCast(tr.GetObject(res.ObjectId, OpenMode.ForWrite), Polyline)
            If pl Is Nothing Then Return
            Dim dir As Vector3d = SlopeAnchorHelper.AnchorDir(data.Angle, side)
            Dim endPt As New Point3d(p0.X + dir.X * data.Length, p0.Y + dir.Y * data.Length, 0)
            Dim head0 As New Point3d(p0.X, p0.Y, 0)
            SlopeAnchorHelper.RefreshGeometry(pl, head0, endPt)
            XDataHelper.EnsureRegApp(db, tr, SlopeAnchorHelper.XdataApp)
            SlopeAnchorHelper.WriteData(pl, data, labelHandle)
            SlopeAnchorHelper.RefreshLabel(tr, db, labelHandle, New Point3d(p0.X, p0.Y, 0), endPt, data)
            tr.Commit()
            ed.WriteMessage(vbLf & "锚杆参数已更新：长 " & data.Length.ToString("0.##", CultureInfo.InvariantCulture) & " m，倾角 " & data.Angle.ToString("0.##", CultureInfo.InvariantCulture) & "°。")
        End Using
    End Sub

    ' ---------------- 模块内部辅助 ----------------

    ''' <summary>绘制一根锚杆多段线 + 标注，双向写入句柄挂接 XData。</summary>
    Private Sub AppendAnchor(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId, styleId As ObjectId,
                             head As Point3d, endPt As Point3d, data As AnchorData)
        Dim pl As New Polyline()
        SlopeAnchorHelper.RefreshGeometry(pl, head, endPt)
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)

        Dim txt As New DBText()
        txt.TextStyleId = styleId
        txt.LayerId = layerId
        txt.Height = 0.3
        txt.WidthFactor = TextHelper.WidthFactor
        SlopeAnchorHelper.PlaceLabel(txt, head, endPt, data)
        btr.AppendEntity(txt)
        tr.AddNewlyCreatedDBObject(txt, True)

        SlopeAnchorHelper.WriteData(pl, data, txt.Handle.ToString())
        SlopeAnchorHelper.WriteLabelXData(txt, pl.Handle.ToString())
    End Sub

    ''' <summary>按坡面长度 slopeLen 与间距 spacing 计算锚杆数量（n 从 2 起，端隙 ≤ spacing 即停）。</summary>
    Private Shared Function CountAnchors(slopeLen As Double, spacing As Double) As Integer
        If slopeLen <= SlopeAnchorHelper.Eps OrElse spacing <= SlopeAnchorHelper.Eps Then Return 0
        Dim n As Integer = 2
        Dim gap As Double = (slopeLen - (n - 1) * spacing) / 2.0
        While gap > spacing AndAlso (slopeLen - (n - 1) * spacing) > SlopeAnchorHelper.Eps
            n += 1
            gap = (slopeLen - (n - 1) * spacing) / 2.0
        End While
        If gap < 0 Then n = Math.Max(1, n - 1)
        Return n
    End Function

End Class
