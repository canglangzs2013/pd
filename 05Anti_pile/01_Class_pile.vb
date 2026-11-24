Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

Public Class Class_pilelayout

    Private Const Eps As Double = 0.00000001

    ''' <summary>
    ''' 命令：hzpz  抗滑桩平面布桩
    ''' 沿所选多段线按中心距批量插入方桩/圆桩属性块，桩编号 1、2、3……递增。
    ''' </summary>
    <CommandMethod("hzpz")>
    Public Sub LayoutPiles()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "抗滑桩平面布桩 hzpz")

        Try
            ' 1. 选择布置多段线
            Dim optPl As New PromptEntityOptions(vbLf & "请选择抗滑桩平面布置多段线: ")
            optPl.SetRejectMessage(vbLf & "无效对象，请选择多段线。")
            optPl.AddAllowedClass(GetType(Polyline), False)
            Dim resPl As PromptEntityResult = ed.GetEntity(optPl)
            If resPl.Status <> PromptStatus.OK Then Return

            Dim pline As Polyline
            Using tr0 As Transaction = db.TransactionManager.StartTransaction()
                pline = CType(tr0.GetObject(resPl.ObjectId, OpenMode.ForRead), Polyline)
                tr0.Commit()
            End Using

            ' 2. 首桩距多段线起点的距离
            Dim d0 As Double = GetDouble(ed, "首桩距多段线起点的距离", 0.0)
            If d0 < 0 Then d0 = 0.0

            ' 3. 中心距
            Dim spacing As Double = GetDouble(ed, "桩中心距", 5.0)
            If spacing <= Eps Then
                ed.WriteMessage(vbLf & "中心距必须大于 0，命令退出。")
                Return
            End If

            ' 4. 桩型：1 方桩(默认) / 2 圆桩
            Dim pio As New PromptIntegerOptions(vbLf & "抗滑桩类型 [1=方桩(默认)/2=圆桩] <1>: ")
            pio.AllowNone = True
            pio.DefaultValue = 1
            Dim pir As PromptIntegerResult = ed.GetInteger(pio)
            If pir.Status = PromptStatus.Cancel Then Return
            Dim pileType As Integer = If(pir.Status = PromptStatus.OK, pir.Value, 1)
            Dim isSquare As Boolean = (pileType <> 2)

            Dim hgt As Double = 0.0   ' 方桩高度（垂直布置线方向）
            Dim wid As Double = 0.0   ' 方桩宽度（沿布置线方向）
            Dim dia As Double = 0.0   ' 圆桩直径

            If isSquare Then
                hgt = GetDouble(ed, "方桩截面高度(垂直布置线方向)", 3.0)
                wid = GetDouble(ed, "方桩截面宽度(沿布置线方向)", 2.0)
                If hgt <= Eps OrElse wid <= Eps Then
                    ed.WriteMessage(vbLf & "截面尺寸必须大于 0，命令退出。")
                    Return
                End If
            Else
                dia = GetDouble(ed, "圆桩直径", 2.0)
                If dia <= Eps Then
                    ed.WriteMessage(vbLf & "直径必须大于 0，命令退出。")
                    Return
                End If
            End If

            Dim layerName As String = If(isSquare, PileBlockHelper.LayerSquare, PileBlockHelper.LayerCircle)
            Dim blockName As String = PileBlockHelper.BuildBlockName(isSquare, hgt, wid, dia)

            ' 顶点与分段长度（含闭合段）
            Dim pts As New List(Of Point2d)()
            Dim n As Integer = pline.NumberOfVertices
            For i As Integer = 0 To n - 1
                Dim p3 As Point3d = pline.GetPoint3dAt(i)
                pts.Add(New Point2d(p3.X, p3.Y))
            Next

            Dim segCount As Integer = n - 1
            If pline.Closed Then segCount = n

            Dim segLen As New List(Of Double)()
            Dim segDir As New List(Of Vector2d)()
            Dim cum As New List(Of Double)()
            cum.Add(0.0)
            For k As Integer = 0 To segCount - 1
                Dim a As Point2d = pts(k)
                Dim b As Point2d = pts((k + 1) Mod n)
                Dim len As Double = a.GetDistanceTo(b)
                segLen.Add(len)
                If len > Eps Then
                    segDir.Add(New Vector2d((b.X - a.X) / len, (b.Y - a.Y) / len))
                Else
                    segDir.Add(New Vector2d(1.0, 0.0))
                End If
                cum.Add(cum(cum.Count - 1) + len)
            Next
            Dim totalLen As Double = cum(cum.Count - 1)

            If d0 > totalLen + Eps Then
                ed.WriteMessage(vbLf & "首桩距离已超出多段线总长，命令退出。")
                Return
            End If

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim layerId As ObjectId = PileBlockHelper.EnsurePileLayer(db, tr, layerName)

                ' 新建或复用同名属性块
                Dim blockId As ObjectId
                Dim attDefId As ObjectId
                PileBlockHelper.EnsureBlock(db, tr, blockName, isSquare, hgt, wid, dia, layerId, blockId, attDefId)

                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)

                Dim d As Double = d0
                Dim pileNo As Integer = 1
                While d <= totalLen + Eps
                    Dim loc As Point2d
                    Dim ang As Double
                    If LocatePoint(pts, segLen, segDir, cum, segCount, d, loc, ang) Then
                        Dim insPt As New Point3d(loc.X, loc.Y, 0.0)
                        PileBlockHelper.InsertPile(btr, tr, blockId, attDefId, insPt, ang, pileNo.ToString(), layerId)
                        pileNo += 1
                    End If
                    d += spacing
                End While

                tr.Commit()
                ed.WriteMessage(vbLf & "布桩完成，共插入 " & (pileNo - 1) & " 根桩。")
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "布桩出错：" & ex.Message)
        End Try
    End Sub

    ' ====================== 几何定位 ======================

    ''' <summary>
    ''' 按沿程距离定位点与切线方向角；转折点处取前后两段方向的平均夹角。
    ''' </summary>
    Private Function LocatePoint(pts As List(Of Point2d), segLen As List(Of Double),
                                  segDir As List(Of Vector2d), cum As List(Of Double),
                                  segCount As Integer, dist As Double,
                                  ByRef loc As Point2d, ByRef angle As Double) As Boolean
        ' 定位所在分段
        Dim k As Integer = 0
        While k < segCount - 1 AndAlso dist > cum(k + 1) + Eps
            k += 1
        End While

        Dim a As Point2d = pts(k)
        Dim b As Point2d = pts((k + 1) Mod pts.Count)
        Dim segD As Double = dist - cum(k)
        If segD < 0 Then segD = 0
        If segD > segLen(k) Then segD = segLen(k)

        loc = New Point2d(a.X + segDir(k).X * segD, a.Y + segDir(k).Y * segD)

        ' 转折点（落在顶点上）：前后方向取平均；否则取本段方向
        Dim nearStart As Boolean = segD <= Eps
        Dim nearEnd As Boolean = segLen(k) - segD <= Eps

        If nearStart AndAlso k > 0 Then
            angle = AverageAngle(segDir(k - 1), segDir(k))
        ElseIf nearEnd AndAlso k < segCount - 1 Then
            angle = AverageAngle(segDir(k), segDir(k + 1))
        Else
            angle = Math.Atan2(segDir(k).Y, segDir(k).X)
        End If
        Return True
    End Function

    ''' <summary>两段方向向量求和后取平均方向角，避免直接角度平均在 180° 附近出错。</summary>
    Private Function AverageAngle(d1 As Vector2d, d2 As Vector2d) As Double
        Dim vx As Double = d1.X + d2.X
        Dim vy As Double = d1.Y + d2.Y
        If Math.Abs(vx) < Eps AndAlso Math.Abs(vy) < Eps Then
            Return Math.Atan2(d1.Y, d1.X)
        End If
        Return Math.Atan2(vy, vx)
    End Function

    ' ====================== 交互辅助 ======================

    ''' <summary>可回车取默认值的双精度输入；ESC 取消返回 NaN。</summary>
    Private Function GetDouble(ed As Editor, prompt As String, defVal As Double) As Double
        Dim opt As New PromptDoubleOptions(vbLf & prompt & " <" & PileBlockHelper.FmtNum(defVal) & ">: ")
        opt.AllowNone = True
        opt.DefaultValue = defVal
        Dim res As PromptDoubleResult = ed.GetDouble(opt)
        If res.Status = PromptStatus.Cancel Then Return Double.NaN
        If res.Status = PromptStatus.OK Then Return res.Value
        Return defVal
    End Function

End Class
