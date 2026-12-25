Imports System.Globalization
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.Colors
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 命令：bsxy  坐标标注（工具箱「边坡绘制」组）。
''' 循环进行：选取需要标注的坐标点 → 指定引线第二点；绘制引出线（坐标点 → 第二点 → 水平延长段）
''' 与两行坐标文字，上一行 X 左下对齐、下一行 Y 左上对齐。回车/Esc 退出命令。
''' 点取提示中输入 S 打开设置窗体（字高、坐标精度、横纵坐标互换、文字遮罩）；确定生效、取消不生效。
''' 取点按当前 UCS 接收，统一转 WCS（模型空间基准）后标注与落图，本命令不提供坐标系切换。
''' 引出线/文字落 HW_坐标标注_引出线 / HW_坐标标注_坐标文字（绿色 ACI 3 随层）；
''' 遮罩落 HW_坐标标注_文字遮罩（白色 ACI 7 随层），按短边 5% 外扩，每行文字独立擦除对象。
''' </summary>
Public Class Command_CoordLabel

    Private Shared ReadOnly LAYER_LEADER As String = app_name_simple & "_坐标标注_引出线"
    Private Shared ReadOnly LAYER_TEXT As String = app_name_simple & "_坐标标注_坐标文字"
    Private Shared ReadOnly LAYER_MASK As String = app_name_simple & "_坐标标注_文字遮罩"
    Private Const COLOR_GREEN As Integer = 3
    Private Const COLOR_WHITE As Integer = 7
    Private Const MAX_PRECISION As Integer = 6
    ''' <summary>遮罩外扩比例：短边 × 5%（每边），与批量文字遮罩一致。</summary>
    Private Const MASK_PAD_RATIO As Double = 0.05

    ' ===== 命令内会话级设置（S 选项窗体修改，确定后生效） =====
    Private Shared s_textHeight As Double = 3.5
    Private Shared s_precision As Integer = 3
    Private Shared s_swapXY As Boolean = False
    Private Shared s_useMask As Boolean = False

    <CommandMethod("BSXY")>
    Public Sub LabelCoordinates()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "坐标标注 bsxy（连续标注，输入 S 设置，回车/Esc 结束）")

        Dim count As Integer = 0
        Do
            Dim optPick As New PromptPointOptions(vbLf & prefix_name & "请选取需要标注的坐标点或 [选项(S)]: ")
            optPick.Keywords.Add("S", "S", "选项(S)")
            optPick.AppendKeywordsToMessage = False
            Dim resPick As PromptPointResult = ed.GetPoint(optPick)
            If resPick.Status = PromptStatus.Keyword Then
                If resPick.StringResult = "S" Then OpenSettings()
                Continue Do
            End If
            If resPick.Status <> PromptStatus.OK Then Exit Do

            Dim optTip As New PromptPointOptions(vbLf & prefix_name & "指定引线第二点（回车/Esc 退出）: ")
            optTip.BasePoint = resPick.Value
            optTip.UseBasePoint = True
            Dim resTip As PromptPointResult = ed.GetPoint(optTip)
            If resTip.Status <> PromptStatus.OK Then Exit Do

            ' 取点返回当前 UCS 坐标，统一转 WCS（模型空间基准）后标注与落图
            Dim a As Point3d = resPick.Value.TransformBy(ed.CurrentUserCoordinateSystem)
            Dim b As Point3d = resTip.Value.TransformBy(ed.CurrentUserCoordinateSystem)
            If s_useMask Then HideWipeoutFrame(ed)
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                DrawOne(db, tr, a, b)
                tr.Commit()
            End Using
            count += 1
        Loop

        ed.WriteMessage(vbLf & prefix_name & "坐标标注结束，共标注 " & count & " 处。")
    End Sub

    ''' <summary>打开设置窗体：确定写回设置，取消保留原值。</summary>
    Private Shared Sub OpenSettings()
        Using f As New Form_CoordLabel(s_textHeight, s_precision, s_swapXY, s_useMask)
            If f.ShowDialog() = System.Windows.Forms.DialogResult.OK Then
                s_textHeight = f.TextHeight
                s_precision = f.Precision
                s_swapXY = f.SwapXY
                s_useMask = f.UseMask
            End If
        End Using
    End Sub

    ''' <summary>绘制一处标注：引出线 A→B→水平延长段，上下两行坐标文字（可带遮罩）。</summary>
    Private Shared Sub DrawOne(db As Database, tr As Transaction, a As Point3d, b As Point3d)
        Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
        Dim side As Integer = If(b.X >= a.X, 1, -1)
        Dim h As Double = s_textHeight
        Dim gapX As Double = h * 0.3
        Dim gapTop As Double = h * 0.15

        Dim tx As Double = b.X + side * gapX
        ' 水平引线位于两行文字中间：上行基线在引线上方、下行顶边在引线下方，两个基准同为字符实际边缘
        Dim yX As Double = b.Y + gapTop          ' 上一行基线锚点 Y
        Dim yY As Double = b.Y - gapTop          ' 下一行顶边锚点 Y
        ' 右侧标注左对齐、左侧标注右对齐，文字始终向背离引线的一侧展开
        Dim hAlign As TextHorizontalMode = If(side > 0, TextHorizontalMode.TextLeft, TextHorizontalMode.TextRight)

        ' 两行标签固定上 X 下 Y；互换仅交换后面的值：勾选后 X 取点 Y 值、Y 取点 X 值
        Dim upper As String, lower As String
        If s_swapXY Then
            upper = "X=" & FormatCoord(a.Y)
            lower = "Y=" & FormatCoord(a.X)
        Else
            upper = "X=" & FormatCoord(a.X)
            lower = "Y=" & FormatCoord(a.Y)
        End If

        Dim txtUpper As DBText = AddCoordText(btr, tr, db, upper, tx, yX, hAlign, TextVerticalMode.TextBase)
        Dim txtLower As DBText = AddCoordText(btr, tr, db, lower, tx, yY, hAlign, TextVerticalMode.TextTop)
        Dim textIds As New ObjectIdCollection()
        textIds.Add(txtUpper.ObjectId)
        textIds.Add(txtLower.ObjectId)

        ' 按文字实际宽度定水平延长段端点；量取失败按字符宽估算兜底
        Dim minX As Double = tx, maxX As Double = tx
        Try
            CombineExtents(txtUpper, minX, maxX)
            CombineExtents(txtLower, minX, maxX)
        Catch
            Dim est As Double = Math.Max(txtUpper.TextString.Length, txtLower.TextString.Length) * h * 0.45
            minX = tx - est
            maxX = tx + est
        End Try
        Dim endX As Double = If(side > 0, maxX + gapX, minX - gapX)

        Dim leader As New Polyline()
        leader.AddVertexAt(0, New Point2d(a.X, a.Y), 0, 0, 0)
        leader.AddVertexAt(1, New Point2d(b.X, b.Y), 0, 0, 0)
        leader.AddVertexAt(2, New Point2d(endX, b.Y), 0, 0, 0)
        leader.ConstantWidth = 0
        leader.LayerId = TextHelper.EnsureLayer(db, tr, LAYER_LEADER, COLOR_GREEN)
        leader.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
        btr.AppendEntity(leader)
        tr.AddNewlyCreatedDBObject(leader, True)

        If s_useMask Then
            Dim maskLayerId As ObjectId = TextHelper.EnsureLayer(db, tr, LAYER_MASK, COLOR_WHITE)
            AddTextMask(btr, tr, maskLayerId, txtUpper)
            AddTextMask(btr, tr, maskLayerId, txtLower)
        End If

        ' 文字置顶，遮罩居引线之上
        MoveToTop(btr, tr, textIds)
    End Sub

    ''' <summary>关闭遮罩边框：WIPEOUTFRAME=0（不显示不打印），与批量文字遮罩一致。</summary>
    Private Shared Sub HideWipeoutFrame(ed As Editor)
        Try
            If Convert.ToInt32(Application.GetSystemVariable("WIPEOUTFRAME")) <> 0 Then
                Application.SetSystemVariable("WIPEOUTFRAME", 0)
                ed.WriteMessage(vbLf & prefix_name & "遮罩边框已关（WIPEOUTFRAME 置 0）。")
            End If
        Catch
        End Try
    End Sub

    ''' <summary>按当前精度格式化坐标（不变文化，避免千分位/小数点差异）。</summary>
    Private Shared Function FormatCoord(v As Double) As String
        Dim digits As Integer = Math.Min(Math.Max(s_precision, 0), MAX_PRECISION)
        Return v.ToString("F" & digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
    End Function

    ''' <summary>建一行坐标文字（HW_宋体、随层绿色），返回实体以便量取宽度与加遮罩。</summary>
    Private Shared Function AddCoordText(btr As BlockTableRecord, tr As Transaction, db As Database,
                                         text As String, x As Double, y As Double,
                                         hAlign As TextHorizontalMode, vAlign As TextVerticalMode) As DBText
        Dim txt As New DBText()
        txt.TextString = text
        txt.Height = s_textHeight
        txt.WidthFactor = TextHelper.WidthFactor
        txt.Rotation = 0.0
        txt.HorizontalMode = hAlign
        txt.VerticalMode = vAlign
        Dim pt As New Point3d(x, y, 0)
        txt.Position = pt
        txt.AlignmentPoint = pt
        txt.TextStyleId = TextHelper.EnsureStyle(db, tr)
        txt.LayerId = TextHelper.EnsureLayer(db, tr, LAYER_TEXT, COLOR_GREEN)
        txt.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
        btr.AppendEntity(txt)
        tr.AddNewlyCreatedDBObject(txt, True)
        Return txt
    End Function

    ''' <summary>为单行文字生成独立擦除对象（不建块），矩形按短边 5% 外扩。</summary>
    Private Shared Sub AddTextMask(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId, txt As DBText)
        Dim rect As Double() = GetMaskRect(txt)
        If rect Is Nothing Then Return
        Dim w As Double = rect(2) - rect(0), h As Double = rect(3) - rect(1)
        If w <= 0 OrElse h <= 0 Then Return
        ' 擦除对象只能等比缩放、SetFrom 按最长边变正方形：先单位正方形放大到 max(宽,高)，再像素空间裁剪成实际矩形
        Dim side As Double = Math.Max(w, h)
        Dim pts As New Point2dCollection()
        pts.Add(New Point2d(0.0, 0.0))
        pts.Add(New Point2d(1.0, 0.0))
        pts.Add(New Point2d(1.0, 1.0))
        pts.Add(New Point2d(0.0, 1.0))
        Dim wipe As New Wipeout()
        wipe.SetFrom(pts, Vector3d.ZAxis)
        wipe.TransformBy(Matrix3d.Scaling(side, Point3d.Origin))
        wipe.TransformBy(Matrix3d.Displacement(New Vector3d(rect(0), rect(1), 0.0)))
        Dim inv As Matrix3d = wipe.PixelToModelTransform.Inverse()
        Dim corners As Point3d() = {
            New Point3d(rect(0), rect(1), 0.0),
            New Point3d(rect(2), rect(1), 0.0),
            New Point3d(rect(2), rect(3), 0.0),
            New Point3d(rect(0), rect(3), 0.0),
            New Point3d(rect(0), rect(1), 0.0)
        }
        Dim clip As New Point2dCollection()
        For Each cp As Point3d In corners
            Dim pp As Point3d = cp.TransformBy(inv)
            clip.Add(New Point2d(pp.X, pp.Y))
        Next
        wipe.SetClipBoundary(ClipBoundaryType.Poly, clip)
        wipe.IsClipped = True
        wipe.LayerId = layerId
        wipe.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
        btr.AppendEntity(wipe)
        tr.AddNewlyCreatedDBObject(wipe, True)
    End Sub

    ''' <summary>取文字外扩后的遮罩矩形（minX,minY,maxX,maxY）；量取失败按字高字数估算兜底。</summary>
    Private Shared Function GetMaskRect(txt As DBText) As Double()
        Dim minX As Double, minY As Double, maxX As Double, maxY As Double
        Dim used As Boolean = False
        Try
            Dim ext As Extents3d = txt.GeometricExtents
            minX = ext.MinPoint.X : minY = ext.MinPoint.Y
            maxX = ext.MaxPoint.X : maxY = ext.MaxPoint.Y
            used = (maxX > minX AndAlso maxY > minY)
        Catch
        End Try
        If Not used Then
            Dim th As Double = Math.Max(txt.Height, 0.001)
            Dim totalW As Double = txt.TextString.Length * th * 0.62 * TextHelper.WidthFactor
            Dim anchor As Point3d = If(txt.IsDefaultAlignment, txt.Position, txt.AlignmentPoint)
            minX = anchor.X
            maxX = anchor.X + totalW
            minY = anchor.Y
            maxY = anchor.Y + th * 1.35
            used = (totalW > 0)
        End If
        If Not used Then Return Nothing
        Dim w As Double = maxX - minX, h As Double = maxY - minY
        Dim pad As Double = Math.Min(w, h) * MASK_PAD_RATIO
        Return New Double() {minX - pad, minY - pad, maxX + pad, maxY + pad}
    End Function

    ''' <summary>把指定文字移到绘图顺序最顶层。</summary>
    Private Shared Sub MoveToTop(btr As BlockTableRecord, tr As Transaction, ids As ObjectIdCollection)
        If btr.DrawOrderTableId.IsNull OrElse ids.Count = 0 Then Return
        Dim dot As DrawOrderTable = DirectCast(tr.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite), DrawOrderTable)
        dot.MoveToTop(ids)
    End Sub

    ''' <summary>累计文字 extents 的左右边界。</summary>
    Private Shared Sub CombineExtents(txt As DBText, ByRef minX As Double, ByRef maxX As Double)
        Dim ext As Extents3d = txt.GeometricExtents
        minX = Math.Min(minX, ext.MinPoint.X)
        maxX = Math.Max(maxX, ext.MaxPoint.X)
    End Sub

End Class
