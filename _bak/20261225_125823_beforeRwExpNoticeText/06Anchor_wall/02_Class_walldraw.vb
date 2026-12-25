Imports System
Imports System.Collections
Imports System.Collections.Generic
Imports System.Globalization
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

''' <summary>
''' 锚杆挡墙命令2：mgdraw  导入立面数据绘图
''' 只读 mgjs 计算保存的 xlsx（肋柱设计数据 / 冠梁顶 / 冠梁底 / 顶/底纵线 / 起讫位置），
''' 按表内既有高程与边线顶 y 直接画线；本命令不做复杂计算、不回写文件。
''' 各 DataTable 列类型均为 Decimal。
''' </summary>
Public Class Class_walldraw

    Private Const BEAM_RIB_WIDTH As Double = 0.02  ' 肋柱/冠梁全局线宽
    Private Const DIM_OFF As Double = 1.2          ' 水平尺寸线距最低肋柱底的向下偏移
    Private Const DIM_TEXT_H As Double = 0.25      ' 标注文字高度

    Private ReadOnly LAYER_RIB As String = app_name_simple & "_锚杆挡墙_肋柱"
    Private ReadOnly LAYER_BEAM As String = app_name_simple & "_锚杆挡墙_冠梁"
    Private ReadOnly LAYER_YT As String = app_name_simple & "_锚杆挡墙_顶纵线"
    Private ReadOnly LAYER_YB As String = app_name_simple & "_锚杆挡墙_底纵线"
    Private ReadOnly LAYER_DIM_H As String = app_name_simple & "_锚杆挡墙_立面图_水平标注"
    Private ReadOnly ANCHOR_NAME As String = app_name_simple & "_锚杆挡墙_锚杆"
    ''' <summary>顶高程符号的块名/图层同名（底部为 名称_底）。</summary>
    Private ReadOnly ELEV_NAME As String = app_name_simple & "_高程符号_锚杆挡墙"

    Private m_ox As Double = 0.0
    Private m_oy As Double = 0.0

    <CommandMethod("AWDRW")>
    Public Sub DrawWall()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor

        ed.WriteMessage(vbLf & app_name & "绘制锚杆挡墙立面图 mgdraw")

        Try
            ' 1. 选择立面数据文件
            Dim ofd As New System.Windows.Forms.OpenFileDialog()
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.Title = prefix_name & "选择锚杆挡墙立面数据文件（mgjs 计算保存）"
            If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim filePath As String = ofd.FileName

            Dim ds As System.Data.DataSet = Read_Xlsx_To_DataSet(filePath)
            Dim dtMgdq As System.Data.DataTable = GetSheet(ds, "肋柱设计数据")
            If dtMgdq Is Nothing Then dtMgdq = GetSheet(ds, "肋柱数据")
            Dim dtYt As System.Data.DataTable = GetSheet(ds, "设计顶纵线")
            Dim dtYb As System.Data.DataTable = GetSheet(ds, "设计底纵线")
            Dim dtGLtop As System.Data.DataTable = GetSheet(ds, "冠梁顶")
            Dim dtGLbot As System.Data.DataTable = GetSheet(ds, "冠梁底")

            If dtMgdq Is Nothing OrElse dtYt Is Nothing OrElse dtYb Is Nothing OrElse
               dtGLtop Is Nothing OrElse dtGLbot Is Nothing Then
                ed.WriteMessage(vbLf & "数据文件缺少 肋柱设计数据 / 冠梁顶 / 冠梁底 / 设计顶纵线 / 设计底纵线 工作表，命令退出。")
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
                Dim md As Decimal? = ToDec(Cell(r, "MD"))
                Dim anchorNum As Decimal? = ToDec(Cell(r, "anchor_num"))
                Dim topY As Decimal? = ToDec(Cell(r, "top_anchor_y"))
                Dim lTop As Decimal? = ToDec(Cell(r, "左边线顶y"))
                Dim rTop As Decimal? = ToDec(Cell(r, "右边线顶y"))
                If Not (x.HasValue AndAlso yt.HasValue AndAlso yTop.HasValue AndAlso
                        yb.HasValue AndAlso yBot.HasValue AndAlso lTop.HasValue AndAlso rTop.HasValue) Then Continue For
                ribs.Add(New WallRib(x.Value, yt.Value, yTop.Value, yb.Value, yBot.Value,
                                     pw.GetValueOrDefault(0.4D), md.GetValueOrDefault(2.5D),
                                     anchorNum.GetValueOrDefault(0D), topY.GetValueOrDefault(0D),
                                     lTop.Value, rTop.Value))
            Next

            If ribs.Count = 0 Then
                ed.WriteMessage(vbLf & "肋柱数据为空，命令退出。")
                Return
            End If

            ribs.Sort(Function(a, b) a.X.CompareTo(b.X))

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

            If Not PromptHelper.GetLowerLeft(ed, "请选择绘图区域的左下角 <回车按原坐标绘制>: ", minX, minY, m_ox, m_oy) Then Return

            ' 4. 绘图：纵线 → 冠梁 → 肋柱 → 锚杆 → 高程块
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)
                Dim idRib As ObjectId = EnsureLayer(db, tr, LAYER_RIB, 6)
                Dim idBeam As ObjectId = EnsureLayer(db, tr, LAYER_BEAM, 6)
                Dim idYt As ObjectId = EnsureLayer(db, tr, LAYER_YT, 4)
                Dim idYb As ObjectId = EnsureLayer(db, tr, LAYER_YB, 4)
                Dim idDimH As ObjectId = EnsureLayer(db, tr, LAYER_DIM_H, 3)

                DrawProfile(btr, tr, idYt, dtYt)
                DrawProfile(btr, tr, idYb, dtYb)
                DrawBeam(btr, tr, idBeam, dtGLtop, dtGLbot)
                DrawRibs(btr, tr, idRib, ribs)
                DrawAnchors(btr, tr, db, ribs)

                For Each rib As WallRib In ribs
                    ElevBlockHelper.InsertElevBlockTop(btr, tr, db, ELEV_NAME, rib.X + CDec(m_ox), rib.YtSqx + CDec(m_oy), Fmt2(rib.YtSqx))
                    ElevBlockHelper.InsertElevBlockBottom(btr, tr, db, ELEV_NAME, rib.X + CDec(m_ox), rib.YBot + CDec(m_oy), Fmt2(rib.YBot))
                Next

                ' 首末肋柱中心间距水平标注：尺寸线落在最低肋柱底高程以下偏移处，避免遮挡
                Dim first As WallRib = ribs(0)
                Dim last As WallRib = ribs(ribs.Count - 1)
                Dim minBot As Decimal = ribs(0).YBot
                For Each rib As WallRib In ribs
                    If rib.YBot < minBot Then minBot = rib.YBot
                Next
                DimHelper.AddHorizontalDim(btr, tr, idDimH, TextHelper.EnsureStyle(db, tr),
                    CDbl(first.X), CDbl(last.X), CDbl(minBot), -DIM_OFF,
                    Fmt2(last.X - first.X), DIM_TEXT_H, TextHelper.WidthFactor, m_ox, m_oy)

                tr.Commit()
                ed.WriteMessage(vbLf & "锚杆挡墙立面图绘制完成，共 " & ribs.Count & " 根肋柱。")
            End Using
            ' 绘图完成后把刚绘制的立面图居中显示（含高程符号和标注的余量）
            Dim pad As Double = DIM_OFF + 3.0
            ViewHelper.ZoomToExtents(ed, New Extents3d(
                New Point3d(minX + m_ox - pad, minY + m_oy - pad, 0),
                New Point3d(maxX + m_ox + pad, maxY + m_oy + pad, 0)), False)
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
                WallAnchorHelper.InsertAnchorBlock(btr, tr, db, ANCHOR_NAME,
                                               rib.X + CDec(m_ox), y + CDec(m_oy))
                y -= rib.MD
            Next
        Next
    End Sub

    ''' <summary>逐根绘制肋柱：左右边线顶 y 直接取表内 左边线顶y / 右边线顶y。</summary>
    Private Sub DrawRibs(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                         ribs As List(Of WallRib))
        Dim half As Decimal = ribs(0).PW / 2D
        For Each rib As WallRib In ribs
            Dim xL As Decimal = rib.X - half
            Dim xR As Decimal = rib.X + half

            Dim pl As New Polyline()
            pl.AddVertexAt(0, New Point2d(CDbl(xL) + m_ox, CDbl(rib.YBot) + m_oy), 0, 0, 0)
            pl.AddVertexAt(1, New Point2d(CDbl(xL) + m_ox, CDbl(rib.LeftTopY) + m_oy), 0, 0, 0)
            pl.AddVertexAt(2, New Point2d(CDbl(xR) + m_ox, CDbl(rib.RightTopY) + m_oy), 0, 0, 0)
            pl.AddVertexAt(3, New Point2d(CDbl(xR) + m_ox, CDbl(rib.YBot) + m_oy), 0, 0, 0)
            pl.Closed = True
            pl.ConstantWidth = BEAM_RIB_WIDTH
            pl.LayerId = layerId
            btr.AppendEntity(pl)
            tr.AddNewlyCreatedDBObject(pl, True)
        Next
    End Sub

    ''' <summary>按冠梁顶/底表画顶线、底线与起讫端封口。</summary>
    Private Sub DrawBeam(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                         dtGLtop As System.Data.DataTable, dtGLbot As System.Data.DataTable)
        Dim topPl As Polyline = ProfilePolyline(dtGLtop)
        Dim botPl As Polyline = ProfilePolyline(dtGLbot)
        topPl.ConstantWidth = BEAM_RIB_WIDTH : topPl.LayerId = layerId
        botPl.ConstantWidth = BEAM_RIB_WIDTH : botPl.LayerId = layerId
        btr.AppendEntity(topPl) : tr.AddNewlyCreatedDBObject(topPl, True)
        btr.AppendEntity(botPl) : tr.AddNewlyCreatedDBObject(botPl, True)

        ' 起讫端封口：左端/右端 底线 → 顶线
        Dim topPts As List(Of PointD) = ReadPts(dtGLtop)
        Dim botPts As List(Of PointD) = ReadPts(dtGLbot)
        If topPts.Count > 0 AndAlso botPts.Count > 0 Then
            AddSeg(btr, tr, layerId, CDbl(botPts(0).S), CDbl(botPts(0).V), CDbl(topPts(0).S), CDbl(topPts(0).V))
            Dim li As Integer = topPts.Count - 1, bi As Integer = botPts.Count - 1
            AddSeg(btr, tr, layerId, CDbl(botPts(bi).S), CDbl(botPts(bi).V), CDbl(topPts(li).S), CDbl(topPts(li).V))
        End If
    End Sub

    ''' <summary>按纵线表(x/y)绘制一条开放多段线，全局宽度 0（随层）。</summary>
    Private Sub DrawProfile(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                            dt As System.Data.DataTable)
        Dim pl As Polyline = ProfilePolyline(dt)
        If pl Is Nothing Then Return
        pl.ConstantWidth = 0
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>读 x/y 表生成多段线；无顶点返回 Nothing。</summary>
    Private Function ProfilePolyline(dt As System.Data.DataTable) As Polyline
        Dim pts As List(Of PointD) = ReadPts(dt)
        If pts.Count = 0 Then Return Nothing
        Dim pl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            pl.AddVertexAt(i, New Point2d(CDbl(pts(i).S) + m_ox, CDbl(pts(i).V) + m_oy), 0, 0, 0)
        Next
        Return pl
    End Function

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

    Private Shared Function ReadPts(dt As System.Data.DataTable) As List(Of PointD)
        Dim pts As New List(Of PointD)()
        If dt Is Nothing Then Return pts
        For Each r As System.Data.DataRow In dt.Rows
            Dim s As Decimal? = ToDec(Cell(r, "x"))
            Dim v As Decimal? = ToDec(Cell(r, "y"))
            If s.HasValue AndAlso v.HasValue Then pts.Add(New PointD(s.Value, v.Value))
        Next
        pts.Sort(Function(a, b) a.S.CompareTo(b.S))
        Return pts
    End Function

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

    Private Class WallRib
        Public X As Decimal
        Public YtSqx As Decimal
        Public YTop As Decimal
        Public YbSqx As Decimal
        Public YBot As Decimal
        Public PW As Decimal
        Public MD As Decimal
        Public AnchorNum As Decimal
        Public TopAnchorY As Decimal
        Public LeftTopY As Decimal
        Public RightTopY As Decimal
        Public Sub New(x As Decimal, ytSqx As Decimal, yTop As Decimal, ybSqx As Decimal, yBot As Decimal,
                       pw As Decimal, md As Decimal, anchorNum As Decimal, topY As Decimal,
                       leftTopY As Decimal, rightTopY As Decimal)
            Me.X = x
            Me.YtSqx = ytSqx
            Me.YTop = yTop
            Me.YbSqx = ybSqx
            Me.YBot = yBot
            Me.PW = pw
            Me.MD = md
            Me.AnchorNum = anchorNum
            Me.TopAnchorY = topY
            Me.LeftTopY = leftTopY
            Me.RightTopY = rightTopY
        End Sub
    End Class

End Class
