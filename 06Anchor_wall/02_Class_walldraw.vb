Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 锚杆挡墙命令2：mgdraw  导入立面数据绘图
''' 读取 mgjs 计算保存的 xlsx（肋柱数据 / 设计顶纵线 / 设计底纵线 / 起讫位置），
''' 绘制顶/底纵线、冠梁、肋柱、高程属性块与锚杆块；最后把肋柱数据、冠梁顶/底等回写原 xlsx。
''' 除特别注明外，各 DataTable 列类型均为 Decimal。
''' </summary>
Public Class Class_walldraw

    ' 绘图风格参数
    Private Const BEAM_RIB_WIDTH As Double = 0.02  ' 肋柱/冠梁全局线宽
    Private Const Eps As Double = 0.00000001

    ' 图层（ACI：6 洋红；锚杆 3 绿色）
    Private ReadOnly LAYER_RIB As String = app_name_simple & "_锚杆挡墙_肋柱"
    Private ReadOnly LAYER_BEAM As String = app_name_simple & "_锚杆挡墙_冠梁"
    Private ReadOnly LAYER_YT As String = app_name_simple & "_锚杆挡墙_顶纵线"
    Private ReadOnly LAYER_YB As String = app_name_simple & "_锚杆挡墙_底纵线"
    Private ReadOnly ANCHOR_NAME As String = app_name_simple & "_锚杆挡墙_锚杆"

    Private ReadOnly ELEV_NAME As String = app_name_simple & "_锚杆挡墙_立面高程"

    Private m_db As Database = Nothing
    Private m_ox As Double = 0.0
    Private m_oy As Double = 0.0

    <CommandMethod("mgdraw")>
    Public Sub DrawWall()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        m_db = db

        ed.WriteMessage(vbLf & app_name & "绘制锚杆挡墙立面图 mgdraw")

        Try
            ' 1. 选择立面数据文件
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = "选择锚杆挡墙立面数据文件（mgjs 计算保存）"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim filePath As String = ofd.FileName

            Dim ds As System.Data.DataSet = Read_Xlsx_To_DataSet(filePath)
            Dim dtMgdq As System.Data.DataTable = GetSheet(ds, "肋柱数据")
            Dim dtYt As System.Data.DataTable = GetSheet(ds, "设计顶纵线")
            Dim dtYb As System.Data.DataTable = GetSheet(ds, "设计底纵线")
            Dim dtSE As System.Data.DataTable = GetSheet(ds, "起讫位置")

            If dtMgdq Is Nothing OrElse dtYt Is Nothing OrElse dtYb Is Nothing OrElse dtSE Is Nothing Then
                ed.WriteMessage(vbLf & "数据文件缺少 肋柱数据 / 设计顶纵线 / 设计底纵线 / 起讫位置 工作表，命令退出。")
                Return
            End If

            ' 2. 读取肋柱数据到内存列表
            Dim ribs As New List(Of WallRib)()
            For Each r As DataRow In dtMgdq.Rows
                Dim x As Decimal? = ToDec(Cell(r, "x"))
                Dim yt As Decimal? = ToDec(Cell(r, "yt_sqx"))
                Dim yTop As Decimal? = ToDec(Cell(r, "y_pile_top"))
                Dim yb As Decimal? = ToDec(Cell(r, "yb_sqx"))
                Dim yBot As Decimal? = ToDec(Cell(r, "y_pile_bot"))
                Dim pw As Decimal? = ToDec(Cell(r, "PW"))
                Dim gh As Decimal? = ToDec(Cell(r, "GH"))
                Dim md As Decimal? = ToDec(Cell(r, "MD"))
                Dim anchorNum As Decimal? = ToDec(Cell(r, "anchor_num"))
                Dim topY As Decimal? = ToDec(Cell(r, "top_anchor_y"))
                If Not (x.HasValue AndAlso yt.HasValue AndAlso yTop.HasValue AndAlso
                        yb.HasValue AndAlso yBot.HasValue) Then Continue For
                ribs.Add(New WallRib(x.Value, yt.Value, yTop.Value, yb.Value, yBot.Value,
                                     pw.GetValueOrDefault(0.4D), gh.GetValueOrDefault(0.3D),
                                     md.GetValueOrDefault(2.5D), anchorNum.GetValueOrDefault(0D),
                                     topY.GetValueOrDefault(0D)))
            Next

            If ribs.Count = 0 Then
                ed.WriteMessage(vbLf & "肋柱数据为空，命令退出。")
                Return
            End If

            Dim dPW As Decimal = ribs(0).PW
            Dim dGH As Decimal = ribs(0).GH

            ' 3. 计算数据边界，供绘图区域左下点定位
            Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
            Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
            For Each r As DataRow In dtYt.Rows
                Dim sx As Decimal? = ToDec(Cell(r, "x")), sy As Decimal? = ToDec(Cell(r, "y"))
                If sx.HasValue AndAlso sy.HasValue Then UpdateBounds(CDbl(sx.Value), CDbl(sy.Value), minX, minY, maxX, maxY)
            Next
            For Each r As DataRow In dtYb.Rows
                Dim sx As Decimal? = ToDec(Cell(r, "x")), sy As Decimal? = ToDec(Cell(r, "y"))
                If sx.HasValue AndAlso sy.HasValue Then UpdateBounds(CDbl(sx.Value), CDbl(sy.Value), minX, minY, maxX, maxY)
            Next
            For Each rib As WallRib In ribs
                UpdateBounds(CDbl(rib.X), CDbl(rib.YTop), minX, minY, maxX, maxY)
                UpdateBounds(CDbl(rib.X), CDbl(rib.YBot), minX, minY, maxX, maxY)
                UpdateBounds(CDbl(rib.X), CDbl(rib.YtSqx), minX, minY, maxX, maxY)
            Next
            If minX = Double.MaxValue Then
                ed.WriteMessage(vbLf & "没有可绘制的有效数据，命令退出。")
                Return
            End If

            Dim pp As PromptPointResult = ed.GetPoint(vbLf & "请选择绘图区域的左下角: ")
            If pp.Status <> PromptStatus.OK Then Return
            m_ox = pp.Value.X - minX
            m_oy = pp.Value.Y - minY

            ' 冠梁顶/底坐标数据表（ID、x、y，Decimal）
            Dim dtGLtop As New System.Data.DataTable("冠梁顶")
            dtGLtop.Columns.Add("ID", GetType(Integer))
            dtGLtop.Columns.Add("x", GetType(Decimal))
            dtGLtop.Columns.Add("y", GetType(Decimal))
            Dim dtGLbot As New System.Data.DataTable("冠梁底")
            dtGLbot.Columns.Add("ID", GetType(Integer))
            dtGLbot.Columns.Add("x", GetType(Decimal))
            dtGLbot.Columns.Add("y", GetType(Decimal))

            ' 4. 绘图：先冠梁（生成 GL_top/GL_bot），再肋柱、锚杆、高程块
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                Dim idRib As ObjectId = EnsureLayer(db, tr, LAYER_RIB, 6)
                Dim idBeam As ObjectId = EnsureLayer(db, tr, LAYER_BEAM, 6)
                Dim idYt As ObjectId = EnsureLayer(db, tr, LAYER_YT, 4)
                Dim idYb As ObjectId = EnsureLayer(db, tr, LAYER_YB, 4)

                ' 先绘顶/底设计纵线（置于冠梁、肋柱之下）
                DrawProfile(btr, tr, idYt, dtYt)
                DrawProfile(btr, tr, idYb, dtYb)

                DrawBeam(btr, tr, idBeam, dtYt, ribs, dPW, dGH, dtGLtop, dtGLbot)
                DrawRibs(btr, tr, idRib, dtGLbot, ribs, dPW, dGH)
                DrawAnchors(btr, tr, db, ribs)

                ' 每根肋柱的冠梁顶高程与底高程
                For Each rib As WallRib In ribs
                    ElevBlockHelper.InsertElevBlock(btr, tr, db, ELEV_NAME, rib.X + CDec(m_ox), rib.YtSqx + CDec(m_oy), Fmt2(rib.YtSqx))
                    ElevBlockHelper.InsertElevBlock(btr, tr, db, ELEV_NAME, rib.X + CDec(m_ox), rib.YBot + CDec(m_oy), Fmt2(rib.YBot))
                Next

                tr.Commit()
                ed.WriteMessage(vbLf & "锚杆挡墙立面图绘制完成，共 " & ribs.Count & " 根肋柱。")
            End Using

            ' 5. 回写原数据文件：肋柱数据 + 顶/底纵线 + 起讫位置 + 冠梁顶/底
            ' 源 DataSet 中的表先脱离，避免“DataTable 已属于另一个 DataSet”
            ds.Tables.Remove(dtMgdq)
            ds.Tables.Remove(dtYt)
            ds.Tables.Remove(dtYb)
            ds.Tables.Remove(dtSE)

            Dim dsOut As New System.Data.DataSet()
            Dim names As New ArrayList()
            dsOut.Tables.Add(dtMgdq) : names.Add("肋柱数据")
            dsOut.Tables.Add(dtYt) : names.Add("设计顶纵线")
            dsOut.Tables.Add(dtYb) : names.Add("设计底纵线")
            dsOut.Tables.Add(dtSE) : names.Add("起讫位置")
            dsOut.Tables.Add(dtGLtop) : names.Add("冠梁顶")
            dsOut.Tables.Add(dtGLbot) : names.Add("冠梁底")
            If Not Export_dataset_to_excel(dsOut, filePath, names) Then
                ed.WriteMessage(vbLf & "数据回写失败，文件可能被占用：" & filePath)
            End If
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘图出错：" & ex.Message)
        End Try
    End Sub

    ' ====================== 绘图 ======================

    ''' <summary>纯绘图：首锚标高取 top_anchor_y，其后按 MD 依次向下，共 anchor_num 根。</summary>
    Private Sub DrawAnchors(btr As BlockTableRecord, tr As Transaction, db As Database,
                            ribs As List(Of WallRib))
        For Each rib As WallRib In ribs
            Dim y As Decimal = rib.TopAnchorY
            For i As Integer = 1 To CInt(rib.AnchorNum)
                AnchorHelper.InsertAnchorBlock(btr, tr, db, ANCHOR_NAME,
                                               rib.X + CDec(m_ox), y + CDec(m_oy))
                y -= rib.MD
            Next
        Next
    End Sub

    ''' <summary>逐根绘制肋柱：闭合多段线（左右边线 + 顶边 + 底边），全局宽度同冠梁；
    ''' 顶边按 GL_bot 在边缘 X 处插值再减 GH。</summary>
    Private Sub DrawRibs(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                         dtGLbot As System.Data.DataTable, ribs As List(Of WallRib),
                         PW As Decimal, GH As Decimal)
        Dim half As Decimal = PW / 2D
        For Each rib As WallRib In ribs
            Dim xL As Decimal = rib.X - half
            Dim xR As Decimal = rib.X + half
            Dim yBot As Double = CDbl(rib.YBot)

            Dim yLbotD As Decimal? = InterpZd(dtGLbot, xL)
            Dim yRbotD As Decimal? = InterpZd(dtGLbot, xR)
            Dim yLtop As Double = CDbl(If(yLbotD.HasValue, yLbotD.Value, rib.YTop))
            Dim yRtop As Double = CDbl(If(yRbotD.HasValue, yRbotD.Value, rib.YTop))

            Dim pl As New Polyline()
            pl.AddVertexAt(0, New Point2d(CDbl(xL) + m_ox, yBot + m_oy), 0, 0, 0)   ' 左下
            pl.AddVertexAt(1, New Point2d(CDbl(xL) + m_ox, yLtop + m_oy), 0, 0, 0)  ' 左上
            pl.AddVertexAt(2, New Point2d(CDbl(xR) + m_ox, yRtop + m_oy), 0, 0, 0)  ' 右上
            pl.AddVertexAt(3, New Point2d(CDbl(xR) + m_ox, yBot + m_oy), 0, 0, 0)    ' 右下
            pl.Closed = True
            pl.ConstantWidth = BEAM_RIB_WIDTH
            pl.LayerId = layerId
            btr.AppendEntity(pl)
            tr.AddNewlyCreatedDBObject(pl, True)
        Next
    End Sub

    ''' <summary>绘制冠梁：顶线、底线与起讫端封口；顶点坐标写入 GL_top / GL_bot。</summary>
    Private Sub DrawBeam(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                          dtYt As System.Data.DataTable, ribs As List(Of WallRib),
                          PW As Decimal, GH As Decimal,
                          dtGLtop As System.Data.DataTable, dtGLbot As System.Data.DataTable)
        Dim half As Decimal = PW / 2D
        Dim xBeamL As Decimal = ribs(0).X - half
        Dim xBeamR As Decimal = ribs(ribs.Count - 1).X + half

        Dim topL As Decimal = If(InterpZd(dtYt, xBeamL).HasValue, InterpZd(dtYt, xBeamL).Value, ribs(0).YtSqx)
        Dim topR As Decimal = If(InterpZd(dtYt, xBeamR).HasValue, InterpZd(dtYt, xBeamR).Value, ribs(ribs.Count - 1).YtSqx)

        Dim pts As New List(Of BeamPt)()
        pts.Add(New BeamPt(xBeamL, topL, topL - GH))
        For Each rib As WallRib In ribs
            pts.Add(New BeamPt(rib.X, rib.YtSqx, rib.YtSqx - GH))
        Next
        pts.Add(New BeamPt(xBeamR, topR, topR - GH))

        Dim topPl As New Polyline()
        Dim botPl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            topPl.AddVertexAt(i, New Point2d(CDbl(pts(i).X) + m_ox, CDbl(pts(i).TopY) + m_oy), 0, 0, 0)
            botPl.AddVertexAt(i, New Point2d(CDbl(pts(i).X) + m_ox, CDbl(pts(i).BotY) + m_oy), 0, 0, 0)

            Dim rt As System.Data.DataRow = dtGLtop.NewRow()
            rt("ID") = i
            rt("x") = Math.Round(pts(i).X, 4)
            rt("y") = Math.Round(pts(i).TopY, 4)
            dtGLtop.Rows.Add(rt)

            Dim rb As System.Data.DataRow = dtGLbot.NewRow()
            rb("ID") = i
            rb("x") = Math.Round(pts(i).X, 4)
            rb("y") = Math.Round(pts(i).BotY, 4)
            dtGLbot.Rows.Add(rb)
        Next

        topPl.ConstantWidth = BEAM_RIB_WIDTH : topPl.LayerId = layerId
        botPl.ConstantWidth = BEAM_RIB_WIDTH : botPl.LayerId = layerId
        btr.AppendEntity(topPl) : tr.AddNewlyCreatedDBObject(topPl, True)
        btr.AppendEntity(botPl) : tr.AddNewlyCreatedDBObject(botPl, True)

        ' 起讫端封口多段线（宽度同冠梁）
        AddSeg(btr, tr, layerId, CDbl(xBeamL), CDbl(topL - GH), CDbl(xBeamL), CDbl(topL))
        AddSeg(btr, tr, layerId, CDbl(xBeamR), CDbl(topR - GH), CDbl(xBeamR), CDbl(topR))
    End Sub

    ''' <summary>按纵线表(x/y)绘制一条开放多段线，全局宽度 0（随层）。</summary>
    Private Sub DrawProfile(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                            dt As System.Data.DataTable)
        Dim pts As New List(Of PointD)()
        For Each r As System.Data.DataRow In dt.Rows
            Dim s As Decimal? = ToDec(Cell(r, "x"))
            Dim v As Decimal? = ToDec(Cell(r, "y"))
            If s.HasValue AndAlso v.HasValue Then pts.Add(New PointD(s.Value, v.Value))
        Next
        If pts.Count = 0 Then Return

        pts.Sort(Function(a, b) a.S.CompareTo(b.S))
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, New Point2d(CDbl(pts(i).S) + m_ox, CDbl(pts(i).V) + m_oy), 0, 0, 0)
        Next
        pl.ConstantWidth = 0
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ' ====================== 基础绘图辅助 ======================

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

    Private Sub AddSeg(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                        x1 As Double, y1 As Double, x2 As Double, y2 As Double)
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(x1 + m_ox, y1 + m_oy), 0, 0, 0)
        pl.AddVertexAt(1, New Point2d(x2 + m_ox, y2 + m_oy), 0, 0, 0)
        pl.ConstantWidth = BEAM_RIB_WIDTH
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ' ====================== 数据辅助 ======================

    Private Shared Sub UpdateBounds(x As Double, y As Double, ByRef minX As Double, ByRef minY As Double,
                                    ByRef maxX As Double, ByRef maxY As Double)
        If x < minX Then minX = x
        If x > maxX Then maxX = x
        If y < minY Then minY = y
        If y > maxY Then maxY = y
    End Sub

    Private Shared Function GetSheet(ds As System.Data.DataSet, name As String) As System.Data.DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As System.Data.DataTable In ds.Tables
            If String.Equals(t.TableName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    Private Shared Function Cell(r As System.Data.DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            For Each c As System.Data.DataColumn In r.Table.Columns
                If c.ColumnName.EndsWith(col, StringComparison.OrdinalIgnoreCase) Then
                    idx = c.Ordinal
                    Exit For
                End If
            Next
        End If
        If idx < 0 Then Return ""
        Dim v As Object = r(idx)
        If v Is Nothing OrElse v Is System.DBNull.Value Then Return ""
        Return v.ToString()
    End Function

    Private Shared Function ToDec(s As String) As Decimal?
        Dim v As Decimal
        If Decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, v) Then Return v
        Return Nothing
    End Function

    ''' <summary>按桩号在纵线表(x/y)线性插值；越界取端点，无数据返回 Nothing。</summary>
    Private Shared Function InterpZd(dt As System.Data.DataTable, chain As Decimal?) As Decimal?
        If chain Is Nothing OrElse dt Is Nothing Then Return Nothing

        Dim pts As New List(Of PointD)()
        For Each r As System.Data.DataRow In dt.Rows
            Dim s As Decimal? = ToDec(Cell(r, "x"))
            Dim v As Decimal? = ToDec(Cell(r, "y"))
            If s.HasValue AndAlso v.HasValue Then pts.Add(New PointD(s.Value, v.Value))
        Next
        If pts.Count = 0 Then Return Nothing

        pts.Sort(Function(a, b) a.S.CompareTo(b.S))
        Dim c As Decimal = chain.Value

        If c <= pts(0).S Then Return pts(0).V
        If c >= pts(pts.Count - 1).S Then Return pts(pts.Count - 1).V

        For i As Integer = 0 To pts.Count - 2
            If c >= pts(i).S AndAlso c <= pts(i + 1).S Then
                If Math.Abs(pts(i + 1).S - pts(i).S) < 1E-9D Then Return pts(i).V
                Dim t As Decimal = (c - pts(i).S) / (pts(i + 1).S - pts(i).S)
                Return pts(i).V + t * (pts(i + 1).V - pts(i).V)
            End If
        Next
        Return Nothing
    End Function

    Private Shared Function Fmt2(v As Decimal) As String
        Return v.ToString("0.##", CultureInfo.InvariantCulture)
    End Function

    Private Structure PointD
        Public S As Decimal
        Public V As Decimal
        Public Sub New(s As Decimal, v As Decimal)
            Me.S = s
            Me.V = v
        End Sub
    End Structure

    Private Class BeamPt
        Public X As Decimal
        Public TopY As Decimal
        Public BotY As Decimal
        Public Sub New(x As Decimal, topY As Decimal, botY As Decimal)
            Me.X = x
            Me.TopY = topY
            Me.BotY = botY
        End Sub
    End Class

    Private Class WallRib
        Public X As Decimal
        Public YtSqx As Decimal
        Public YTop As Decimal
        Public YbSqx As Decimal
        Public YBot As Decimal
        Public PW As Decimal
        Public GH As Decimal
        Public MD As Decimal
        Public AnchorNum As Decimal
        Public TopAnchorY As Decimal
        Public Sub New(x As Decimal, ytSqx As Decimal, yTop As Decimal, ybSqx As Decimal, yBot As Decimal,
                        pw As Decimal, gh As Decimal, md As Decimal, anchorNum As Decimal, topY As Decimal)
            Me.X = x
            Me.YtSqx = ytSqx
            Me.YTop = yTop
            Me.YbSqx = ybSqx
            Me.YBot = yBot
            Me.PW = pw
            Me.GH = gh
            Me.MD = md
            Me.AnchorNum = anchorNum
            Me.TopAnchorY = topY
        End Sub
    End Class

End Class
