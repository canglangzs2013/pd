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

    Private Const SHEET_PILE_DESIGN As String = "抗滑桩设计数据"
    Private Const SHEET_PILE_CENTER As String = "抗滑桩中心线"
    ' 绘图风格参数（参照挡土墙立面项目）
    Private Const DRAW_TEXT_H As Double = 0.35    ' 文字高度
    Private Const DRAW_TEXT_WF As Double = 0.7    ' 宽度因子
    Private Const PILE_WIDTH As Double = 0.05     ' 桩/冠梁线宽
    Private Const LINE_WIDTH As Double = 0.01     ' 地形/嵌固线、标高三角线宽
    Private Const BEAM_EXTEND As Double = 0.5    ' 冠梁超出桩侧面的距离
    Private Const PILE_TAG_OFF As Double = 0.25  ' 桩编号距桩底高程的向下偏移

    ' 图层（ACI 颜色：4 青，6 洋红，1 红，3 绿）
    Private ReadOnly LAYER_TERRAIN As String = app_name_simple & "_抗滑桩_立面图_地形线"
    Private ReadOnly LAYER_BED As String = app_name_simple & "_抗滑桩_立面图_嵌固线"
    Private ReadOnly LAYER_TOP As String = app_name_simple & "_抗滑桩_立面图_纵顶线"
    Private ReadOnly LAYER_PILE As String = app_name_simple & "_抗滑桩_立面图_桩"
    Private ReadOnly LAYER_BEAM As String = app_name_simple & "_抗滑桩_立面图_冠梁"
    Private ReadOnly LAYER_TAG As String = app_name_simple & "_抗滑桩_立面图_标注"
    Private ReadOnly ANCHOR_NAME As String = app_name_simple & "_抗滑桩_锚杆"

    ' 整图平移偏移（由用户点选的绘图区域左下角换算）
    Private m_ox As Double = 0.0
    Private m_oy As Double = 0.0
    Private m_textStyleId As ObjectId = ObjectId.Null
    Private m_db As Database = Nothing

    Private ReadOnly TEXT_STYLE As String = app_name_simple & "_宋体"
    Private ReadOnly ELEV_NAME As String = app_name_simple & "_抗滑桩_立面高程"

    ''' <summary>
    ''' 命令：expdraw  由数据文件绘制抗滑桩纵断面图
    ''' 读取坐标文件(dt_pm)与纵断面文件(dt_zdm)，先汇总数据算边界，由用户点选绘图区域左下角，
    ''' 再画地形线、嵌固线、各桩、冠梁、高程符号、桩编号与桩长标注。
    ''' </summary>
    <CommandMethod("expdraw")>
    Public Sub DrawProfile()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database
        Dim ed As Editor = doc.Editor
        m_db = db

        ed.WriteMessage(vbLf & app_name & "绘制抗滑桩纵断面图 expdraw")

        Try
            ' 1. 选择坐标文件与纵断面文件
            Dim ofdPm As New System.Windows.Forms.OpenFileDialog()
            ofdPm.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofdPm.Title = "选择抗滑桩坐标文件（命令2导出）"
            If ofdPm.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim pmPath As String = ofdPm.FileName

            Dim ofdZdm As New System.Windows.Forms.OpenFileDialog()
            ofdZdm.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofdZdm.Title = "选择纵断面数据文件（命令3导出）"
            If ofdZdm.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return
            Dim zdmPath As String = ofdZdm.FileName

            Dim ds_pm As System.Data.DataSet = Read_Xlsx_To_DataSet(pmPath)
            Dim dt_pile As System.Data.DataTable = GetSheet(ds_pm, SHEET_PILE_DESIGN)
            Dim ds_zdm As System.Data.DataSet = Read_Xlsx_To_DataSet(zdmPath)
            Dim dt_terrain As System.Data.DataTable = GetSheet(ds_zdm, "地面线")
            Dim dt_bed As System.Data.DataTable = GetSheet(ds_zdm, "设计嵌岩线")
            Dim dt_top As System.Data.DataTable = GetSheet(ds_zdm, "设计纵顶线")

            If dt_pile Is Nothing OrElse dt_pile.Rows.Count = 0 Then
                ed.WriteMessage(vbLf & "设计数据文件为空，命令退出。")
                Return
            End If
            If (dt_terrain Is Nothing OrElse dt_bed Is Nothing) Then
                ed.WriteMessage(vbLf & "纵断面文件缺少 地面线 或 设计嵌岩线 工作表，命令退出。")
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
                Dim rowBeamH As Decimal? = ToDec(Cell(r, "冠梁高度"))
                Dim rowCapTop As Decimal? = ToDec(Cell(r, "冠梁顶高程"))
                Dim designLen As Decimal? = ToDec(Cell(r, "设计长度"))
                Dim rowWidth As Decimal? = ToDec(Cell(r, "桩宽"))
                Dim rowMd As Decimal? = ToDec(Cell(r, "MD"))
                Dim anchorNum As Decimal? = ToDec(Cell(r, "anchor_num"))
                Dim topY As Decimal? = ToDec(Cell(r, "top_anchor_y"))
                If rowBeamH.HasValue Then beamH = rowBeamH.Value
                If rowCapTop.HasValue Then beamTop = rowCapTop.Value

                piles.Add(New PileDraw(chain.Value, rowWidth.GetValueOrDefault(1.0D), yTop.Value, yBot.Value,
                                       rowCapTop.GetValueOrDefault(), beamH, designLen, pileNo,
                                       anchorNum.GetValueOrDefault(0D), topY.GetValueOrDefault(0D),
                                       rowMd.GetValueOrDefault(AnchorHelper.ANCHOR_MD)))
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

            ' 3. 用户点选绘图区域左下角；整图边界左下角对齐到该点
            Dim pp As PromptPointResult = ed.GetPoint(vbLf & "请选择绘图区域的左下角: ")
            If pp.Status <> PromptStatus.OK Then Return
            m_ox = pp.Value.X - minX
            m_oy = pp.Value.Y - minY

            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)

                Dim idTerrain As ObjectId = EnsureLayer(db, tr, LAYER_TERRAIN, 4)
                Dim idBed As ObjectId = EnsureLayer(db, tr, LAYER_BED, 4)
                Dim idTop As ObjectId = EnsureLayer(db, tr, LAYER_TOP, 1)
                Dim idPile As ObjectId = EnsureLayer(db, tr, LAYER_PILE, 6)
                Dim idBeam As ObjectId = EnsureLayer(db, tr, LAYER_BEAM, 6)
                Dim idTag As ObjectId = EnsureLayer(db, tr, LAYER_TAG, 3)
                m_textStyleId = EnsureTextStyle(db, tr)

                ' 4. 地形线（yt）、嵌固线（yb）与设计纵顶线
                AddProfileLine(btr, tr, idTerrain, terrainPts, LINE_WIDTH)
                AddProfileLine(btr, tr, idBed, bedPts, LINE_WIDTH)
                AddProfileLine(btr, tr, idTop, topPts, LINE_WIDTH)

                ' 5. 冠梁先画：生成冠梁顶/底线数据表
                Dim dtGLtop As New System.Data.DataTable("冠梁顶")
                dtGLtop.Columns.Add("x", GetType(Decimal))
                dtGLtop.Columns.Add("y", GetType(Decimal))
                Dim dtGLbot As New System.Data.DataTable("冠梁底")
                dtGLbot.Columns.Add("x", GetType(Decimal))
                dtGLbot.Columns.Add("y", GetType(Decimal))
                If piles.Count > 0 AndAlso beamH > 0 Then
                    piles.Sort(Function(a, b) a.Chain.CompareTo(b.Chain))
                    Dim beamPiles As New List(Of PileDraw)()
                    For Each p As PileDraw In piles
                        If p.CapTop <> 0 Then beamPiles.Add(p)
                    Next
                    If beamPiles.Count > 0 Then
                        DrawBeam(btr, tr, idBeam, beamPiles, beamH, dtGLtop, dtGLbot)
                    End If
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
                        Dim lTop As Decimal? = InterpZd(dtGLbot, xL)
                        Dim rTop As Decimal? = InterpZd(dtGLbot, xR)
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
                    ElevBlockHelper.InsertElevBlock(btr, tr, db, ELEV_NAME,
                        p.Chain + CDec(m_ox), topElevVal + CDec(m_oy), Fmt2(topElevVal))

                    ' 桩底高程符号
                    ElevBlockHelper.InsertElevBlock(btr, tr, db, ELEV_NAME,
                        p.Chain + CDec(m_ox), p.YBot + CDec(m_oy), Fmt2(p.YBot))

                    ' 桩编号文字：桩底高程以下偏移一定距离，顶部对齐、水平居中
                    AddCenteredText(btr, tr, idTag, x, bot - PILE_TAG_OFF, p.No, TextVerticalMode.TextTop)

                    ' 桩长竖向标注（设计长度）
                    If p.DesignLen.HasValue Then
                        AddVerticalDim(btr, tr, idTag, x + halfW, bot, CDbl(p.YTop), Fmt2(p.DesignLen.Value))
                    End If

                    ' 锚杆块：首锚标高取 top_anchor_y，其后按本行 MD 向下，共 anchor_num 根
                    If p.AnchorNum > 0 Then
                        Dim ay As Decimal = p.TopAnchorY
                        For ai As Integer = 1 To CInt(p.AnchorNum)
                            AnchorHelper.InsertAnchorBlock(btr, tr, db, ANCHOR_NAME,
                                p.Chain + CDec(m_ox), ay + CDec(m_oy))
                            ay -= p.Md
                        Next
                    End If
                Next

                tr.Commit()
                ed.WriteMessage(vbLf & "纵断面图绘制完成，共 " & piles.Count & " 根桩。")
            End Using
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "绘图出错：" & ex.Message)
        End Try
    End Sub

    ' ====================== 绘图辅助 ======================

    ''' <summary>确保宋体文字样式存在并返回其 ObjectId（字高/宽因子在实体上设置）。</summary>
    Private Function EnsureTextStyle(db As Database, tr As Transaction) As ObjectId
        Try
            Dim tt As TextStyleTable = CType(tr.GetObject(db.TextStyleTableId, OpenMode.ForRead), TextStyleTable)
            If tt.Has(TEXT_STYLE) Then Return tt(TEXT_STYLE)
            tt.UpgradeOpen()

            ' 以当前默认样式的字体参数为底，仅把主字体替换为宋体，避免全新描述符字符集/字体族不匹配
            Dim cs As Integer = 134, pf As Integer = 0, fBold As Boolean = False, fItalic As Boolean = False
            Try
                Dim defRec As TextStyleTableRecord = CType(tr.GetObject(db.TextStyle, OpenMode.ForRead), TextStyleTableRecord)
                Dim dfd = defRec.Font
                cs = dfd.CharacterSet
                pf = dfd.PitchAndFamily
                fBold = dfd.Bold
                fItalic = dfd.Italic
            Catch
            End Try

            Dim rec As New TextStyleTableRecord()
            rec.Name = TEXT_STYLE
            rec.BigFontFileName = ""
            rec.Font = New ZwSoft.ZwCAD.GraphicsInterface.FontDescriptor("宋体", fBold, fItalic, cs, pf)
            tt.Add(rec)
            tr.AddNewlyCreatedDBObject(rec, True)
            Return tt(TEXT_STYLE)
        Catch
            ' 样式创建失败时回退到当前默认文字样式，避免文字整体不显示
            Return db.TextStyle
        End Try
    End Function

    ''' <summary>确保图层存在并按 ACI 颜色设置，返回图层 ObjectId。</summary>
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

    ''' <summary>在指定点绘制水平居中的单行文字，垂直对齐方式由 vMode 指定。</summary>
    Private Sub AddCenteredText(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                x As Double, y As Double, text As String,
                                Optional vMode As TextVerticalMode = TextVerticalMode.TextVerticalMid)
        If String.IsNullOrWhiteSpace(text) Then Return
        Dim txt As New DBText()
        Dim ins As New Point3d(x + m_ox, y + m_oy, 0)
        txt.Position = ins
        txt.TextString = text
        txt.Height = DRAW_TEXT_H
        txt.WidthFactor = DRAW_TEXT_WF
        txt.HorizontalMode = TextHorizontalMode.TextCenter
        txt.VerticalMode = vMode
        txt.AlignmentPoint = ins
        txt.TextStyleId = m_textStyleId
        txt.LayerId = layerId
        btr.AppendEntity(txt)
        tr.AddNewlyCreatedDBObject(txt, True)
        If m_db IsNot Nothing Then txt.AdjustAlignment(m_db)
    End Sub

    ''' <summary>绘制冠梁：顶/底线多段线，顶点写入冠梁顶/底数据表，两端封口为同宽多段线。</summary>
    Private Sub DrawBeam(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                          beamPiles As List(Of PileDraw), beamH As Decimal,
                          dtGLtop As System.Data.DataTable, dtGLbot As System.Data.DataTable)
        Dim first As PileDraw = beamPiles(0)
        Dim last As PileDraw = beamPiles(beamPiles.Count - 1)
        Dim xStart As Decimal = first.Chain - first.Width / 2D - CDec(BEAM_EXTEND)
        Dim xEnd As Decimal = last.Chain + last.Width / 2D + CDec(BEAM_EXTEND)

        Dim pts As New List(Of BeamPt)()
        pts.Add(New BeamPt(xStart, first.CapTop, first.CapTop - beamH))
        For Each p As PileDraw In beamPiles
            pts.Add(New BeamPt(p.Chain, p.CapTop, p.CapTop - beamH))
        Next
        pts.Add(New BeamPt(xEnd, last.CapTop, last.CapTop - beamH))

        Dim topPl As New Polyline()
        Dim botPl As New Polyline()
        For i As Integer = 0 To pts.Count - 1
            topPl.AddVertexAt(i, New Point2d(CDbl(pts(i).X) + m_ox, CDbl(pts(i).TopY) + m_oy), 0, 0, 0)
            botPl.AddVertexAt(i, New Point2d(CDbl(pts(i).X) + m_ox, CDbl(pts(i).BotY) + m_oy), 0, 0, 0)

            Dim rt As System.Data.DataRow = dtGLtop.NewRow()
            rt("x") = Math.Round(pts(i).X, 4)
            rt("y") = Math.Round(pts(i).TopY, 4)
            dtGLtop.Rows.Add(rt)

            Dim rb As System.Data.DataRow = dtGLbot.NewRow()
            rb("x") = Math.Round(pts(i).X, 4)
            rb("y") = Math.Round(pts(i).BotY, 4)
            dtGLbot.Rows.Add(rb)
        Next
        topPl.ConstantWidth = PILE_WIDTH : topPl.LayerId = layerId
        botPl.ConstantWidth = PILE_WIDTH : botPl.LayerId = layerId
        btr.AppendEntity(topPl) : tr.AddNewlyCreatedDBObject(topPl, True)
        btr.AppendEntity(botPl) : tr.AddNewlyCreatedDBObject(botPl, True)

        AddSeg(btr, tr, layerId, CDbl(xStart), CDbl(pts(0).BotY), CDbl(xStart), CDbl(pts(0).TopY), PILE_WIDTH)
        AddSeg(btr, tr, layerId, CDbl(xEnd), CDbl(pts(pts.Count - 1).BotY), CDbl(xEnd), CDbl(pts(pts.Count - 1).TopY), PILE_WIDTH)
    End Sub

    ''' <summary>
    ''' 桩长竖向标注：CAD 原生 RotatedDimension（竖向），文字样式同高程文字。
    ''' xEdge 为桩侧面 X；bot/top 为桩底/桩顶高程；text 为设计长度（覆盖测量值）。
    ''' </summary>
    Private Sub AddVerticalDim(btr As BlockTableRecord, tr As Transaction, layerId As ObjectId,
                                xEdge As Double, bot As Double, top As Double, text As String)
        Const DIM_OFF As Double = 1.2   ' 尺寸线距桩侧面
        Dim xDim As Double = xEdge + DIM_OFF

        Dim p1 As New Point3d(xEdge + m_ox, bot + m_oy, 0)
        Dim p2 As New Point3d(xEdge + m_ox, top + m_oy, 0)
        Dim pDim As New Point3d(xDim + m_ox, (bot + top) / 2.0 + m_oy, 0)

        Dim dimEnt As New RotatedDimension(Math.PI / 2.0, p1, p2, pDim, text, ObjectId.Null)
        dimEnt.LayerId = layerId
        dimEnt.TextStyleId = m_textStyleId
        dimEnt.Dimtxt = DRAW_TEXT_H
        dimEnt.Dimtfac = DRAW_TEXT_WF
        dimEnt.Dimdec = 2
        dimEnt.Dimasz = 0.2
        dimEnt.Dimexe = 0.1
        dimEnt.Dimexo = 0.0
        btr.AppendEntity(dimEnt)
        tr.AddNewlyCreatedDBObject(dimEnt, True)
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

    ''' <summary>按 X 在纵线表(x/y)线性插值；越界取端点，无数据返回 Nothing。</summary>
    Private Shared Function InterpZd(dt As System.Data.DataTable, chain As Decimal?) As Decimal?
        If chain Is Nothing OrElse dt Is Nothing Then Return Nothing
        Dim pts As New List(Of PointD)()
        For Each r As DataRow In dt.Rows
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

    Private Class PileDraw
        Public Chain As Decimal
        Public Width As Decimal
        Public YTop As Decimal
        Public YBot As Decimal
        Public CapTop As Decimal
        Public BeamH As Decimal
        Public DesignLen As Decimal?
        Public No As String
        Public AnchorNum As Decimal
        Public TopAnchorY As Decimal
        Public Md As Decimal
        Public Sub New(chain As Decimal, width As Decimal, yTop As Decimal, yBot As Decimal,
                       capTop As Decimal, beamH As Decimal, designLen As Decimal?, no As String,
                       anchorNum As Decimal, topY As Decimal, md As Decimal)
            Me.Chain = chain
            Me.Width = width
            Me.YTop = yTop
            Me.YBot = yBot
            Me.CapTop = capTop
            Me.BeamH = beamH
            Me.DesignLen = designLen
            Me.No = no
            Me.AnchorNum = anchorNum
            Me.TopAnchorY = topY
            Me.Md = md
        End Sub
    End Class

End Class
