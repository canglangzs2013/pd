Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.EditorInput

Public Class Class_piledraw

    Private Const SHEET_PILE_DESIGN As String = "桩设计数据"
    Private Const SHEET_PILE_CENTER As String = "桩中心线"
    ' 绘图风格参数（参照挡土墙立面项目）
    Private Const DIM_TEXT_H As Double = 0.25      ' 标注文字高度
    Private Const PILE_WIDTH As Double = 0.03     ' 桩/冠梁线宽
    Private Const TAG_TEXT_H As Double = 0.6      ' 立面编号块属性文字字高
    Private Const LINE_WIDTH As Double = 0.01     ' 地形/嵌固线、标高三角线宽
    Private Const PILE_TAG_OFF As Double = 1.0   ' 桩编号块距桩底高程的向下偏移（原 0.25 的 4 倍）
    Private Const DIM_OFF As Double = 1.2        ' 尺寸线距桩侧面的距离

    ' 图层（ACI 颜色：4 青，6 洋红，3 绿）
    Private ReadOnly LAYER_TERRAIN As String = app_name_simple & "_桩_立面图_地形线"
    Private ReadOnly LAYER_BED As String = app_name_simple & "_桩_立面图_嵌固线"
    Private ReadOnly LAYER_TOP As String = app_name_simple & "_桩_立面图_纵顶线"
    Private ReadOnly LAYER_PILE As String = app_name_simple & "_桩_立面图_桩"
    Private ReadOnly LAYER_SLAB As String = app_name_simple & "_桩_立面图_挡土板"
    Private ReadOnly LAYER_BEAM As String = app_name_simple & "_桩_立面图_冠梁"
    Private ReadOnly LAYER_DIM_V As String = app_name_simple & "_桩_立面图_竖向标注"
    Private ReadOnly LAYER_TAG_NO As String = app_name_simple & "_桩_立面_桩编号"
    Private ReadOnly CABLE_NAME As String = app_name_simple & "_桩_锚索"

    ' 整图平移偏移（由用户点选的绘图区域左下角换算）
    Private m_ox As Double = 0.0
    Private m_oy As Double = 0.0
    Private m_textStyleId As ObjectId = ObjectId.Null
    Private m_db As Database = Nothing

    ''' <summary>顶高程符号的块名/图层同名（桩底为 名称_底）。</summary>
    Private ReadOnly ELEV_NAME As String = app_name_simple & "_高程符号_桩"

    ''' <summary>
    ''' 命令：expdraw  由数据文件绘制桩纵断面图
    ''' 读取坐标文件(dt_pm)与纵断面文件(dt_zdm)，先汇总数据算边界，由用户点选绘图区域左下角，
    ''' 再画地形线、嵌固线、各桩、冠梁、高程符号、桩编号与桩长标注。
    ''' </summary>
    <CommandMethod("PIDRW")>
    Public Sub DrawProfile()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        m_db = db

        ed.WriteMessage(vbLf & app_name & "绘制桩纵断面图 expdraw")

        Try
            ' 1. 选择坐标文件与纵断面文件
            Dim ofdPm As New System.Windows.Forms.OpenFileDialog()
            ofdPm.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofdPm.Title = prefix_name & "第1步：选择桩平面数据文件"
            If ofdPm.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim pmPath As String = ofdPm.FileName

            Dim ofdZdm As New System.Windows.Forms.OpenFileDialog()
            ofdZdm.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofdZdm.Title = prefix_name & "第2步：选择桩纵断面数据文件"
            If ofdZdm.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim zdmPath As String = ofdZdm.FileName

            Dim ds_pm As System.Data.DataSet = Read_Xlsx_To_DataSet(pmPath)
            Dim dt_pile As System.Data.DataTable = GetSheet(ds_pm, SHEET_PILE_DESIGN)
            Dim dtGLtop As System.Data.DataTable = GetSheet(ds_pm, "冠梁顶")
            Dim dtGLbot As System.Data.DataTable = GetSheet(ds_pm, "冠梁底")
            Dim ds_zdm As System.Data.DataSet = Read_Xlsx_To_DataSet(zdmPath)
            Dim dt_terrain As System.Data.DataTable = GetSheet(ds_zdm, "地面线")
            Dim dt_bed As System.Data.DataTable = GetSheet(ds_zdm, "设计嵌岩线")
            Dim dt_top As System.Data.DataTable = GetSheet(ds_zdm, "设计纵顶线")

            If dt_pile Is Nothing OrElse dt_pile.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "桩平面数据文件的设计数据为空，命令退出。")
                Return
            End If
            If (dt_terrain Is Nothing OrElse dt_bed Is Nothing) Then
                ed.WriteMessage(vbLf & "桩纵断面数据文件缺少 地面线 或 设计嵌岩线 工作表，命令退出。")
                Return
            End If

            ' 2. 先汇总桩数据（不绘图），同时收集纵断面线顶点，计算整图边界
            Dim piles As New List(Of PileDraw)()
            Dim terrainPts As New List(Of Point2d)()
            Dim bedPts As New List(Of Point2d)()
            Dim topPts As New List(Of Point2d)()

            CollectProfile(dt_terrain, "x", "y", terrainPts)
            CollectProfile(dt_bed, "x", "y", bedPts)
            CollectProfile(dt_top, "x", "y", topPts)

            Dim beamH As Decimal = 0
            Dim beamTop As Decimal = 0

            For Each r As DataRow In dt_pile.Rows
                Dim chain As Decimal? = ToDec(Cell(r, "桩号"))
                Dim yTop As Decimal? = ToDec(Cell(r, "y_pile_top"))
                Dim yBot As Decimal? = ToDec(Cell(r, "y_pile_bot"))
                If chain Is Nothing OrElse yTop Is Nothing OrElse yBot Is Nothing Then Continue For

                Dim pileNo As String = Cell(r, "桩编号")
                Dim typeText As String = Cell(r, "桩类型")
                Dim isSquare As Boolean = Not typeText.Contains("圆桩")
                Dim rowBeamH As Decimal? = ToDec(Cell(r, "冠梁高度"))
                Dim rowCapTop As Decimal? = ToDec(Cell(r, "冠梁顶高程"))
                Dim designLen As Decimal? = ToDec(Cell(r, "设计长度"))
                Dim rowWidth As Decimal? = ToDec(Cell(r, "桩宽"))
                Dim rowHgt As Decimal? = ToDec(Cell(r, "桩高"))
                Dim rowDia As Decimal? = ToDec(Cell(r, "桩直径"))
                Dim rowMd As Decimal? = ToDec(Cell(r, "MD"))
                Dim anchorNum As Decimal? = ToDec(Cell(r, "anchor_num"))
                Dim topY As Decimal? = ToDec(Cell(r, "top_anchor_y"))
                Dim slabBot As Decimal? = ToDec(Cell(r, "挡土板底高程"))
                Dim hasSlab As Boolean = Cell(r, "有无挡土板").Trim().Equals("Y", StringComparison.OrdinalIgnoreCase)
                If rowBeamH.HasValue Then beamH = rowBeamH.Value
                If rowCapTop.HasValue Then beamTop = rowCapTop.Value

                piles.Add(New PileDraw(chain.Value, rowWidth.GetValueOrDefault(1.0D), rowHgt.GetValueOrDefault(0D),
                                       rowDia.GetValueOrDefault(0D), isSquare, yTop.Value, yBot.Value,
                                       rowCapTop.GetValueOrDefault(), beamH, designLen, pileNo,
                                       anchorNum.GetValueOrDefault(0D), topY.GetValueOrDefault(0D),
                                       rowMd.GetValueOrDefault(PileAnchorHelper.ANCHOR_MD),
                                       hasSlab, slabBot.GetValueOrDefault(0D)))
            Next

            ' 计算数据边界
            Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue
            Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue
            For Each p As Point2d In terrainPts : UpdateBounds(p.X, p.Y, minX, minY, maxX, maxY)
            Next
            For Each p As Point2d In bedPts : UpdateBounds(p.X, p.Y, minX, minY, maxX, maxY)
            Next
            For Each p As Point2d In topPts : UpdateBounds(p.X, p.Y, minX, minY, maxX, maxY)
            Next
            For Each p As PileDraw In piles
                UpdateBounds(CDbl(p.Chain), CDbl(p.YBot), minX, minY, maxX, maxY)
                UpdateBounds(CDbl(p.Chain), CDbl(p.YTop), minX, minY, maxX, maxY)
                If p.CapTop <> 0 Then UpdateBounds(CDbl(p.Chain), CDbl(p.CapTop), minX, minY, maxX, maxY)
            Next
            If minX = Double.MaxValue Then
                ed.WriteMessage(vbLf & "没有可绘制的有效数据，命令退出。")
                Return
            End If

            ' 3. 用户点选绘图区域左下角；回车默认按原始坐标绘制，不平移
            If Not PromptHelper.GetLowerLeft(ed, "请选择绘图区域的左下角 <回车按原坐标绘制>: ", minX, minY, m_ox, m_oy) Then Return

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)

                Dim idTerrain As ObjectId = EnsureLayer(db, tr, LAYER_TERRAIN, 4)
                Dim idBed As ObjectId = EnsureLayer(db, tr, LAYER_BED, 4)
                Dim idTop As ObjectId = EnsureLayer(db, tr, LAYER_TOP, 4)
                Dim idPile As ObjectId = EnsureLayer(db, tr, LAYER_PILE, 6)
                Dim idSlab As ObjectId = EnsureLayer(db, tr, LAYER_SLAB, 6)
                Dim idBeam As ObjectId = EnsureLayer(db, tr, LAYER_BEAM, 6)
                Dim idDimV As ObjectId = EnsureLayer(db, tr, LAYER_DIM_V, 3)
                Dim idTagNo As ObjectId = EnsureLayer(db, tr, LAYER_TAG_NO, 6)
                m_textStyleId = TextHelper.EnsureStyle(db, tr)

                ' 4. 地形线（yt）、嵌固线（yb）与设计纵顶线
                AddProfileLine(btr, tr, idTerrain, terrainPts, LINE_WIDTH)
                AddProfileLine(btr, tr, idBed, bedPts, LINE_WIDTH)
                AddProfileLine(btr, tr, idTop, topPts, LINE_WIDTH)

                ' 5. 冠梁先画：顶点取自设计计算已保存的冠梁顶/底表
                If beamH > 0 AndAlso dtGLbot IsNot Nothing AndAlso dtGLbot.Rows.Count > 0 Then
                    DrawBeamTable(btr, tr, idBeam, dtGLtop, dtGLbot)
                End If

                ' 6. 逐桩绘制：有冠梁时左右边线顶端从冠梁底线表插值；无冠梁(beamH=0)直接取桩顶高程
                For Each p As PileDraw In piles
                    Dim x As Double = CDbl(p.Chain)
                    Dim halfW As Double = CDbl(p.Width) / 2.0
                    Dim bot As Double = CDbl(p.YBot)
                    Dim xL As Decimal = p.Chain - p.Width / 2D
                    Dim xR As Decimal = p.Chain + p.Width / 2D
                    Dim yLtop As Double, yRtop As Double
                    If beamH > 0 Then
                        Dim lTop As Decimal? = InterpHelper.Interp(dtGLbot, xL)
                        Dim rTop As Decimal? = InterpHelper.Interp(dtGLbot, xR)
                        yLtop = CDbl(If(lTop.HasValue, lTop.Value, p.YTop))
                        yRtop = CDbl(If(rTop.HasValue, rTop.Value, p.YTop))
                    Else
                        yLtop = CDbl(p.YTop)
                        yRtop = CDbl(p.YTop)
                    End If

                    ' 桩身闭合多段线
                    AddPileBody(btr, tr, idPile, x - halfW, bot, x + halfW, yLtop, yRtop, PILE_WIDTH)

                    ' 顶高程符号：有冠梁取冠梁顶高程；冠梁高度为 0 取桩顶高程 y_pile_top
                    Dim topElevVal As Decimal
                    If beamH > 0 AndAlso p.CapTop <> 0 Then
                        topElevVal = p.CapTop
                    Else
                        topElevVal = p.YTop
                    End If
                    ElevBlockHelper.InsertElevBlockTop(btr, tr, db, ELEV_NAME,
                        p.Chain + CDec(m_ox), topElevVal + CDec(m_oy), Fmt2(topElevVal))

                    ' 桩底高程符号（颠倒三角，文字在横边之下；块名/图层为 ELEV_NAME & "_底"）
                    ElevBlockHelper.InsertElevBlockBottom(btr, tr, db, ELEV_NAME,
                        p.Chain + CDec(m_ox), p.YBot + CDec(m_oy), Fmt2(p.YBot))

                    ' 桩编号截面块：桩底以下偏移一定距离插入桩块（不旋转），同时显示截面形状与编号
                    AddPileTagBlock(btr, tr, db, idTagNo, p, x, bot)

                    ' 桩长竖向标注（设计长度）
                    If p.DesignLen.HasValue Then
                        DimHelper.AddVerticalDim(btr, tr, idDimV, m_textStyleId, x + halfW, bot, CDbl(p.YTop),
                            DIM_OFF, Fmt2(p.DesignLen.Value), DIM_TEXT_H, TextHelper.WidthFactor, m_ox, m_oy)
                    End If

                    ' 锚索块：首锚标高取 top_anchor_y，其后按本行 MD 向下，共 anchor_num 根
                    If p.AnchorNum > 0 Then
                        Dim ay As Decimal = p.TopAnchorY
                        For ai As Integer = 1 To CInt(p.AnchorNum)
                            PileAnchorHelper.InsertCableBlock(btr, tr, db, CABLE_NAME,
                                p.Chain + CDec(m_ox), ay + CDec(m_oy))
                            ay -= p.Md
                        Next
                    End If
                Next

                ' 7. 桩间挡土板：相邻桩间画板底线；无冠梁时再加板顶线
                For i As Integer = 0 To piles.Count - 2
                    Dim p1 As PileDraw = piles(i), p2 As PileDraw = piles(i + 1)
                    If Not p1.HasSlab Then Continue For
                    Dim half1 As Decimal = If(p1.IsSquare, p1.Width, p1.Dia) / 2D
                    Dim half2 As Decimal = If(p2.IsSquare, p2.Width, p2.Dia) / 2D
                    Dim xR As Decimal = p1.Chain + half1
                    Dim xL As Decimal = p2.Chain - half2
                    AddSeg(btr, tr, idSlab, CDbl(xR), CDbl(p1.SlabBot), CDbl(xL), CDbl(p1.SlabBot), LINE_WIDTH)
                    If beamH <= 0 Then
                        AddSeg(btr, tr, idSlab, CDbl(xR), CDbl(p1.YTop), CDbl(xL), CDbl(p2.YTop), LINE_WIDTH)
                    End If
                Next

                tr.Commit()
                ed.WriteMessage(vbLf & "纵断面图绘制完成，共 " & piles.Count & " 根桩。")
            End Using
            ' 绘图完成后把刚绘制的纵断面图居中显示（含高程符号、桩号块和标注的余量）
            Dim pad As Double = DIM_OFF + 3.0
            ViewHelper.ZoomToExtents(ed, New Extents3d(
                New Point3d(minX + m_ox - pad, minY + m_oy - pad, 0),
                New Point3d(maxX + m_ox + pad, maxY + m_oy + pad, 0)), False)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘图出错：" & ex.Message)
        End Try
    End Sub

    ' ====================== 绘图辅助 ======================

    ''' <summary>确保图层存在并按 ACI 颜色设置，返回图层 ObjectId。</summary>
    Private Function EnsureLayer(db As Database, tr As Transaction, layerName As String, aciIndex As Integer) As ObjectId
        Return TextHelper.EnsureLayer(db, tr, layerName, aciIndex)
    End Function

    ''' <summary>按工作表名取表（忽略大小写/首尾空格），找不到返回 Nothing。</summary>
    Private Shared Function GetSheet(ds As System.Data.DataSet, name As String) As System.Data.DataTable
        If ds Is Nothing Then Return Nothing
        For Each t As System.Data.DataTable In ds.Tables
            If String.Equals(t.TableName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase) Then Return t
        Next
        Return Nothing
    End Function

    ''' <summary>从 DataTable 收集两列顶点（不绘图）。</summary>
    Private Sub CollectProfile(dt As System.Data.DataTable, colX As String, colY As String, pts As List(Of Point2d))
        If Not dt.Columns.Contains(colX) OrElse Not dt.Columns.Contains(colY) Then Return
        For Each r As DataRow In dt.Rows
            Dim x As Decimal? = ToDec(Cell(r, colX))
            Dim y As Decimal? = ToDec(Cell(r, colY))
            If x.HasValue AndAlso y.HasValue Then
                pts.Add(New Point2d(CDbl(x.Value), CDbl(y.Value)))
            End If
        Next
    End Sub

    ''' <summary>按顶点列表绘制一条多段线（按 X 排序，整体平移偏移）。</summary>
    Private Sub AddProfileLine(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                pts As List(Of Point2d), width As Double)
        If pts.Count = 0 Then Return
        Dim sorted As New List(Of Point2d)(pts)
        sorted.Sort(Function(a, b) a.X.CompareTo(b.X))

        Dim pl As New Polyline()
        For i As Integer = 0 To sorted.Count - 1
            pl.AddVertexAt(i, New Point2d(sorted(i).X + m_ox, sorted(i).Y + m_oy), 0, 0, 0)
        Next
        pl.ConstantWidth = width
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>桩身闭合多段线：左右边线顶端按梁底插值，整体平移偏移。</summary>
    Private Sub AddPileBody(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                             x1 As Double, bot As Double, x2 As Double, yLtop As Double, yRtop As Double, width As Double)
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(x1 + m_ox, bot + m_oy), 0, 0, 0)
        pl.AddVertexAt(1, New Point2d(x1 + m_ox, yLtop + m_oy), 0, 0, 0)
        pl.AddVertexAt(2, New Point2d(x2 + m_ox, yRtop + m_oy), 0, 0, 0)
        pl.AddVertexAt(3, New Point2d(x2 + m_ox, bot + m_oy), 0, 0, 0)
        pl.Closed = True
        pl.ConstantWidth = width
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>两点封口多段线（宽度同冠梁），整体平移偏移。</summary>
    Private Sub AddSeg(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                       x1 As Double, y1 As Double, x2 As Double, y2 As Double, width As Double)
        Dim pl As New Polyline()
        pl.AddVertexAt(0, New Point2d(x1 + m_ox, y1 + m_oy), 0, 0, 0)
        pl.AddVertexAt(1, New Point2d(x2 + m_ox, y2 + m_oy), 0, 0, 0)
        pl.ConstantWidth = width
        pl.LayerId = layerId
        btr.AppendEntity(pl)
        tr.AddNewlyCreatedDBObject(pl, True)
    End Sub

    ''' <summary>
    ''' 桩底编号截面块：复用平面桩块定义（方桩矩形 / 圆桩圆），不旋转插入到桩底下方偏移处，
    ''' 同时显示截面形状与编号；截面尺寸取自设计表。
    ''' </summary>
    Private Sub AddPileTagBlock(btr As BlockTableRecord, tr As Transaction, db As Database,
                                layerId As ObjectId, p As PileDraw, x As Double, bot As Double)
        If String.IsNullOrWhiteSpace(p.No) Then Return

        Dim hgt As Double = CDbl(p.Hgt)
        Dim wid As Double = CDbl(p.Width)
        Dim dia As Double = CDbl(p.Dia)
        Dim blockName As String = PileBlockHelper.BuildBlockName(p.IsSquare, hgt, wid, dia)

        Dim blkId As ObjectId, attDefId As ObjectId
        PileBlockHelper.EnsureBlock(db, tr, blockName, p.IsSquare, hgt, wid, dia, PILE_WIDTH, TAG_TEXT_H, layerId, blkId, attDefId)

        Dim mkH As Double = If(p.IsSquare, hgt, dia)
        Dim insPt As New Point3d(x + m_ox, bot - PILE_TAG_OFF - mkH / 2.0 + m_oy, 0)
        PileBlockHelper.InsertPile(btr, tr, blkId, attDefId, insPt, 0.0, p.No, layerId, Nothing)
    End Sub

    ''' <summary>按设计计算已保存的冠梁顶/底表绘制冠梁：顶/底折线 + 两端封口。</summary>
    Private Sub DrawBeamTable(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                              dtGLtop As System.Data.DataTable, dtGLbot As System.Data.DataTable)
        Dim n As Integer = dtGLbot.Rows.Count
        If n = 0 Then Return
        Dim topPl As New Polyline()
        Dim botPl As New Polyline()
        For i As Integer = 0 To n - 1
            Dim rb As DataRow = dtGLbot.Rows(i)
            Dim xB As Decimal = CDec(rb("x")), yB As Decimal = CDec(rb("y"))
            botPl.AddVertexAt(i, New Point2d(CDbl(xB) + m_ox, CDbl(yB) + m_oy), 0, 0, 0)
            Dim yT As Decimal = yB
            If dtGLtop IsNot Nothing AndAlso i < dtGLtop.Rows.Count Then
                yT = CDec(dtGLtop.Rows(i)("y"))
            End If
            topPl.AddVertexAt(i, New Point2d(CDbl(xB) + m_ox, CDbl(yT) + m_oy), 0, 0, 0)
        Next
        topPl.ConstantWidth = PILE_WIDTH : topPl.LayerId = layerId
        botPl.ConstantWidth = PILE_WIDTH : botPl.LayerId = layerId
        btr.AppendEntity(topPl) : tr.AddNewlyCreatedDBObject(topPl, True)
        btr.AppendEntity(botPl) : tr.AddNewlyCreatedDBObject(botPl, True)

        Dim firstB As DataRow = dtGLbot.Rows(0)
        Dim lastB As DataRow = dtGLbot.Rows(n - 1)
        Dim firstT As DataRow = If(dtGLtop IsNot Nothing AndAlso dtGLtop.Rows.Count > 0, dtGLtop.Rows(0), firstB)
        Dim lastT As DataRow = If(dtGLtop IsNot Nothing AndAlso dtGLtop.Rows.Count > 0, dtGLtop.Rows(n - 1), lastB)
        AddSeg(btr, tr, layerId, CDbl(firstB("x")), CDbl(firstB("y")), CDbl(firstB("x")), CDbl(firstT("y")), PILE_WIDTH)
        AddSeg(btr, tr, layerId, CDbl(lastB("x")), CDbl(lastB("y")), CDbl(lastB("x")), CDbl(lastT("y")), PILE_WIDTH)
    End Sub

    ''' <summary>数值格式：最多 2 位小数，去尾零（13 → "13"，13.5 → "13.5"，13.25 → "13.25"）。</summary>
    Private Shared Function Fmt2(v As Decimal) As String
        Return v.ToString("0.##", CultureInfo.InvariantCulture)
    End Function

    ''' <summary>更新边界极值。</summary>
    Private Shared Sub UpdateBounds(x As Double, y As Double, ByRef minX As Double, ByRef minY As Double,
                                    ByRef maxX As Double, ByRef maxY As Double)
        If x < minX Then minX = x
        If x > maxX Then maxX = x
        If y < minY Then minY = y
        If y > maxY Then maxY = y
    End Sub

    ' ====================== 数据辅助 ======================

    Private Shared Function Cell(r As DataRow, col As String) As String
        Dim idx As Integer = r.Table.Columns.IndexOf(col)
        If idx < 0 Then
            ' 精确匹配失败时，按列名后缀兜底（兼容表头前导损坏字符）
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

    Private Class PileDraw
        Public Chain As Decimal
        Public Width As Decimal
        Public Hgt As Decimal
        Public Dia As Decimal
        Public IsSquare As Boolean
        Public YTop As Decimal
        Public YBot As Decimal
        Public CapTop As Decimal
        Public BeamH As Decimal
        Public DesignLen As Decimal?
        Public No As String
        Public AnchorNum As Decimal
        Public TopAnchorY As Decimal
        Public Md As Decimal
        Public HasSlab As Boolean
        Public SlabBot As Decimal
        Public Sub New(chain As Decimal, width As Decimal, hgt As Decimal, dia As Decimal, isSquare As Boolean,
                       yTop As Decimal, yBot As Decimal, capTop As Decimal, beamH As Decimal,
                       designLen As Decimal?, no As String, anchorNum As Decimal, topY As Decimal, md As Decimal,
                       hasSlab As Boolean, slabBot As Decimal)
            Me.Chain = chain
            Me.Width = width
            Me.Hgt = hgt
            Me.Dia = dia
            Me.IsSquare = isSquare
            Me.YTop = yTop
            Me.YBot = yBot
            Me.CapTop = capTop
            Me.BeamH = beamH
            Me.DesignLen = designLen
            Me.No = no
            Me.AnchorNum = anchorNum
            Me.TopAnchorY = topY
            Me.Md = md
            Me.HasSlab = hasSlab
            Me.SlabBot = slabBot
        End Sub
    End Class

End Class
