Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 标注平面构造物（wfobj）：选一条多段线、输一个名字，给它挂属性（程序名 HW，对象类型 平面构造物），
''' 多段线移到 HW_地形剖切_平面构造物 层（青色、0.15），并在起始段起点的法向外侧 0.05 处写名字
''' （字高 0.5、与起始段平行、左下对齐、随层青色，图层 HW_地形剖切_平面构造物_文字）。
''' </summary>
Public Class Command_PlanObject

    Private Const OBJ_LAYER As String = "HW_地形剖切_平面构造物"
    Private Const OBJ_TEXT_LAYER As String = "HW_地形剖切_平面构造物_文字"
    ''' <summary>属性程序名：按需求用 HW（与本程序 app_name_simple 同一个名）。</summary>
    Private Const OBJ_APP As String = "HW"
    Private Const OBJ_TYPE As String = "平面构造物"
    ''' <summary>图层与文字统一青色。</summary>
    Private Const OBJ_ACI As Integer = 4
    Private Const TEXT_H As Double = 0.5
    ''' <summary>文字锚点从多段线起点沿起始段左法线外移的距离，避免文字压线。</summary>
    Private Const TEXT_OFF As Double = 0.05
    ''' <summary>名字的默认值：直接回车就用它。</summary>
    Private Const DEFAULT_OBJ_NAME As String = "未知平面构造物"

    <CommandMethod("wfobj")>
    Public Sub MarkPlanObject()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "标注平面构造物 wfobj")

        Dim opt As New PromptEntityOptions(vbLf & prefix_name & "选择平面构造物的多段线（闭合不闭合都行）: ")
        opt.SetRejectMessage(vbLf & prefix_name & "只能选多段线。")
        opt.AddAllowedClass(GetType(Polyline), True)
        Dim res As PromptEntityResult = ed.GetEntity(opt)
        If res.Status <> PromptStatus.OK Then Return

        Dim so As New PromptStringOptions(vbLf & prefix_name & "输入构造物名字: ")
        so.AllowSpaces = True
        so.UseDefaultValue = True
        so.DefaultValue = DEFAULT_OBJ_NAME
        Dim sr As PromptResult = ed.GetString(so)
        If sr.Status <> PromptStatus.OK Then Return
        Dim objName As String = sr.StringResult.Trim()
        If objName = "" Then objName = DEFAULT_OBJ_NAME

        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim pl As Polyline = TryCast(tr.GetObject(res.ObjectId, OpenMode.ForWrite), Polyline)
            If pl Is Nothing Then Return
            If pl.NumberOfVertices < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "多段线不足两个顶点，定不出起始段方向，未标注。")
                Return
            End If

            ' 线：入构造物图层（青、0.15），实体颜色与线宽随层
            pl.LayerId = TextHelper.EnsureLayer(db, tr, OBJ_LAYER, OBJ_ACI, LineWeight.LineWeight015)
            pl.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
            pl.LineWeight = LineWeight.ByLayer

            ' 属性：程序名 HW，第一个字段是对象类型，第二个是名字
            XDataHelper.EnsureRegApp(db, tr, OBJ_APP)
            XDataHelper.Write(pl, OBJ_APP, New TypedValue() {
                New TypedValue(DxfCode.ExtendedDataAsciiString, OBJ_TYPE),
                New TypedValue(DxfCode.ExtendedDataAsciiString, objName)})

            ' 起始段方向定文字转角；锚点取起点，沿走向左法线外移，避免文字压在线上
            Dim p0 As Point2d = pl.GetPoint2dAt(0), p1 As Point2d = pl.GetPoint2dAt(1)
            Dim ang As Double = Math.Atan2(p1.Y - p0.Y, p1.X - p0.X)
            Dim anchor As New Point3d(p0.X - Math.Sin(ang) * TEXT_OFF, p0.Y + Math.Cos(ang) * TEXT_OFF, pl.Elevation)

            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            TextHelper.AddText(btr, tr, db, objName, TEXT_H, anchor, ang,
                               TextHorizontalMode.TextLeft, TextVerticalMode.TextBottom, OBJ_TEXT_LAYER, OBJ_ACI)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "已标注「" & objName & "」：多段线入 " & OBJ_LAYER &
                        "（青、线宽 0.15），文字入 " & OBJ_TEXT_LAYER & "（字高 " & TEXT_H.ToString("0.0") &
                        "、与起始段平行、左下对齐、法向偏 " & TEXT_OFF.ToString("0.00") & "）。")
    End Sub

End Class