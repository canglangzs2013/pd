Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime

''' <summary>
''' 试验命令 TOESURF：只用图上已有的三维多段线铺 3DFACE 坡面，不生成轮廓线、不生成射线。
'''   ① 选设计纵线；② 框选坡口线 + 各级马道线/边坡线；
'''   ③ 每条线按对设计纵线的有符号平均偏距分左右两侧，各自按偏距升序排成阶梯（设计线在最内）；
'''   ④ 相邻两条线按桩号（该点对设计纵线的最近点弧长）归并，一侧先到下一桩号出三角面、两侧同桩号出四边面。
''' 只读图上图元，现有放坡与各试验命令一律不改。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>按线铺面图层（与断面链铺面分开，便于对比）。</summary>
    Private Const LINE_FACE_LAYER As String = "HW_试验_坡面"

    ''' <summary>一条待铺面的线：三维点、各点桩号、对设计纵线的有符号平均偏距。</summary>
    Private Class FaceRow
        Public Pts As New List(Of Point3d)()
        Public Keys As New List(Of Double)()
        Public Off As Double
    End Class

    Public Sub DrawFacesFromLines()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "坡面 3DFACE（按线铺面，试验）TOESURF")

        Dim peo As New PromptEntityOptions(vbLf & prefix_name & "选择设计纵线: ")
        peo.SetRejectMessage(vbLf & prefix_name & "请选择多段线。")
        Dim per As PromptEntityResult = ed.GetEntity(peo)
        If per.Status <> PromptStatus.OK Then Return
        Dim pso As New PromptSelectionOptions()
        pso.MessageForAdding = vbLf & prefix_name & "选择坡口线/马道线/边坡线（可多选，回车结束）: "
        Dim psr As PromptSelectionResult = ed.GetSelection(pso)
        If psr.Status <> PromptStatus.OK Then Return

        Dim faceCnt As Integer = 0, skipCnt As Integer = 0, rowCnt As Integer = 0
        Using tr As Transaction = doc.Database.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim designPts As List(Of Point3d) =
                EntityPts3d(tr, CType(tr.GetObject(per.ObjectId, OpenMode.ForRead), Entity))
            If designPts.Count < 2 Then
                ed.WriteMessage(vbLf & prefix_name & "所选设计纵线不是多段线或不含顶点，未生成曲面。")
                Return
            End If

            Dim rows As New List(Of FaceRow)()
            For Each oid As ObjectId In psr.Value.GetObjectIds()
                If oid = per.ObjectId Then Continue For
                Dim row As FaceRow =
                    BuildFaceRow(EntityPts3d(tr, CType(tr.GetObject(oid, OpenMode.ForRead), Entity)), designPts)
                If row IsNot Nothing Then rows.Add(row)
            Next
            If rows.Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "所选线都不含顶点，未生成曲面。")
                Return
            End If

            Dim lid As ObjectId = TextHelper.EnsureLayer(doc.Database, tr, LINE_FACE_LAYER, CUT_ACI)
            ClearToeLayer(tr, btr, lid)

            ' 设计纵线自投影成最内一行（偏距≈0），两侧阶梯都从它起铺
            Dim design As FaceRow = BuildFaceRow(designPts, designPts)
            Dim right As New List(Of FaceRow)(), left As New List(Of FaceRow)()
            For Each row As FaceRow In rows
                If row.Off >= 0.0 Then right.Add(row) Else left.Add(row)
            Next
            right.Sort(Function(a, b) Math.Abs(a.Off).CompareTo(Math.Abs(b.Off)))
            left.Sort(Function(a, b) Math.Abs(a.Off).CompareTo(Math.Abs(b.Off)))
            right.Insert(0, design) : left.Insert(0, design)
            rowCnt = right.Count + left.Count - 1

            BridgeSide(tr, btr, lid, designPts, right, faceCnt, skipCnt)
            BridgeSide(tr, btr, lid, designPts, left, faceCnt, skipCnt)
            tr.Commit()
        End Using

        ed.WriteMessage(vbLf & prefix_name & "坡面完成：" & rowCnt & " 条线、" & faceCnt & " 个 3DFACE" &
                        If(skipCnt > 0, "（退化面跳过 " & skipCnt & " 个）", "") & "，图层 " & LINE_FACE_LAYER)
    End Sub

    ''' <summary>一侧阶梯逐对铺面：相邻两条线（内→外）按桩号归并，色按外侧线相对设计纵线的高低定挖/填。</summary>
    Private Sub BridgeSide(tr As Transaction, btr As BlockTableRecord, lid As ObjectId,
                           designPts As List(Of Point3d), side As List(Of FaceRow),
                           ByRef faceCnt As Integer, ByRef skipCnt As Integer)
        For k As Integer = 0 To side.Count - 2
            BridgeRows(tr, btr, lid, RowAci(side(k + 1), designPts), side(k), side(k + 1), faceCnt, skipCnt)
        Next
    End Sub

    ''' <summary>两条线按桩号归并：一侧先到下一桩号出三角面，两侧同桩号出四边面。</summary>
    Private Sub BridgeRows(tr As Transaction, btr As BlockTableRecord, lid As ObjectId, aci As Integer,
                           a As FaceRow, b As FaceRow, ByRef faceCnt As Integer, ByRef skipCnt As Integer)
        If a.Pts.Count < 2 OrElse b.Pts.Count < 2 Then Return
        Dim i As Integer = 0, j As Integer = 0
        Do While i < a.Pts.Count - 1 OrElse j < b.Pts.Count - 1
            Dim ia As Integer = Math.Min(i + 1, a.Pts.Count - 1)
            Dim jb As Integer = Math.Min(j + 1, b.Pts.Count - 1)
            If i = a.Pts.Count - 1 OrElse
               (j < b.Pts.Count - 1 AndAlso b.Keys(jb) + 1.0E-9 < a.Keys(ia)) Then
                AddFace(tr, btr, lid, aci, a.Pts(i), b.Pts(jb), b.Pts(j), b.Pts(j), faceCnt, skipCnt)
                j += 1
            ElseIf j = b.Pts.Count - 1 OrElse a.Keys(ia) + 1.0E-9 < b.Keys(jb) Then
                AddFace(tr, btr, lid, aci, a.Pts(i), a.Pts(ia), b.Pts(j), b.Pts(j), faceCnt, skipCnt)
                i += 1
            Else
                AddFace(tr, btr, lid, aci, a.Pts(i), a.Pts(ia), b.Pts(jb), b.Pts(j), faceCnt, skipCnt)
                i += 1 : j += 1
            End If
        Loop
    End Sub

    ''' <summary>三维点串 → 铺面用行：每点取对设计纵线最近点的弧长作桩号，有符号平均偏距定内外与左右。</summary>
    Private Shared Function BuildFaceRow(pts As List(Of Point3d), designPts As List(Of Point3d)) As FaceRow
        If pts Is Nothing OrElse pts.Count < 2 Then Return Nothing
        Dim row As New FaceRow()
        Dim sum As Double = 0.0
        For Each p As Point3d In pts
            Dim qx As Double = 0.0, qy As Double = 0.0, key As Double = 0.0
            NearestOnToe(designPts, p.X, p.Y, qx, qy, key)
            row.Pts.Add(p) : row.Keys.Add(key)
            Dim dx As Double, dy As Double
            SegDirAt(designPts, key, dx, dy)
            sum += (p.X - qx) * dy - (p.Y - qy) * dx       ' 前进方向右法向 (dy,-dx) 上的投影
        Next
        row.Off = sum / pts.Count
        Return row
    End Function

    ''' <summary>按弧长桩号取设计纵线该处的单位前进方向（右法向 = (dy,-dx)）。</summary>
    Private Shared Sub SegDirAt(designPts As List(Of Point3d), key As Double, ByRef dx As Double, ByRef dy As Double)
        Dim acc As Double = 0.0
        For i As Integer = 0 To designPts.Count - 2
            Dim a As Point3d = designPts(i), b As Point3d = designPts(i + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= 1.0E-9 Then Continue For
            If key <= acc + len + 1.0E-9 Then
                dx = (b.X - a.X) / len : dy = (b.Y - a.Y) / len
                Return
            End If
            acc += len
        Next
        Dim n As Integer = designPts.Count - 1
        dx = designPts(n).X - designPts(n - 1).X : dy = designPts(n).Y - designPts(n - 1).Y
        Dim l As Double = Math.Sqrt(dx * dx + dy * dy)
        If l > 1.0E-9 Then dx /= l : dy /= l
    End Sub

    ''' <summary>设计纵线在给定桩号处的高程（线性内插）。</summary>
    Private Shared Function DesignZAt(designPts As List(Of Point3d), key As Double) As Double
        Dim acc As Double = 0.0
        For i As Integer = 0 To designPts.Count - 2
            Dim a As Point3d = designPts(i), b As Point3d = designPts(i + 1)
            Dim len As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
            If len <= 1.0E-9 Then Continue For
            If key <= acc + len + 1.0E-9 Then
                Return a.Z + (b.Z - a.Z) * Math.Max(0.0, Math.Min(1.0, (key - acc) / len))
            End If
            acc += len
        Next
        Return designPts(designPts.Count - 1).Z
    End Function

    ''' <summary>整条线的平均高程高于同桩号设计高程 = 挖方，否则填方。</summary>
    Private Shared Function RowAci(row As FaceRow, designPts As List(Of Point3d)) As Integer
        Dim zs As Double = 0.0, ks As Double = 0.0
        For i As Integer = 0 To row.Pts.Count - 1
            zs += row.Pts(i).Z : ks += row.Keys(i)
        Next
        Return If(zs / row.Pts.Count > DesignZAt(designPts, ks / row.Keys.Count), CUT_ACI, FILL_ACI)
    End Function

End Class
