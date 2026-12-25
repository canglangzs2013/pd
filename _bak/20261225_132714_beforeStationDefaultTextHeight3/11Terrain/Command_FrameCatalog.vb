Imports System.Collections.Generic
Imports System.Data
Imports DataTable = System.Data.DataTable
Imports System.IO
Imports System.Linq
Imports System.Reflection
Imports System.Text.RegularExpressions
Imports System.Windows.Forms
Imports NPOI.SS.UserModel
Imports NPOI.SS.Util
Imports NPOI.XSSF.UserModel
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 一键生成目录命令：tkml。
''' 选择刷新图框图号信息导出的 xlsx 文件，按目录模板（程序目录/桌面 HW目录模板.xlsx）新建 xlsx 并填入；
''' 每个分页两栏，先填左栏自上而下，再填右栏自上而下，不够时动态克隆分页，多余分页自动删除。
''' 兼容只有图名没有图号、只有图号没有图名。
''' </summary>
Public Class Command_FrameCatalog

    <CommandMethod("TKML")>
    Public Sub BuildCatalogFromCsv()
        Dim ed As Editor = ZwApp.DocumentManager.MdiActiveDocument.Editor
        If ed Is Nothing Then Return
        Try
            MainFlow(ed)
        Catch ex As System.Exception
            ed.WriteMessage(vbLf & "一键生成目录出错：" & ex.Message)
            MessageBox.Show("程序出错：" & ex.Message, "一键生成目录", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Shared Sub MainFlow(ed As Editor)
        ed.WriteMessage(vbLf & "===== 一键生成目录（tkml）=====")

        Dim inputPath As String = Nothing
        Using ofd As New OpenFileDialog()
            ofd.Title = prefix_name & "选择图名图号 Excel 文件"
            ofd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
            ofd.RestoreDirectory = True
            If ofd.ShowDialog() <> DialogResult.OK Then
                ed.WriteMessage(vbLf & "已取消。")
                Return
            End If
            inputPath = ofd.FileName
        End Using
        If Not File.Exists(inputPath) Then Return

        Dim ds As DataSet = Read_Xlsx_To_DataSet(inputPath)
        Dim dt As DataTable = If(ds IsNot Nothing AndAlso ds.Tables.Count > 0, ds.Tables(0), Nothing)
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then
            MessageBox.Show("Excel 文件为空或无法读取！", "一键生成目录", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim tplPath As String = CatalogBuilder.FindTemplate()
        If tplPath Is Nothing Then
            MessageBox.Show("未找到目录模板 " & CATALOG_TPL_FILE & "（需放在程序目录或桌面）。", "一键生成目录", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If

        Dim sfd As New SaveFileDialog()
        sfd.Filter = "Excel 文件 (*.xlsx)|*.xlsx"
        sfd.FileName = System.IO.Path.GetFileNameWithoutExtension(inputPath) & "_目录"
        sfd.InitialDirectory = System.IO.Path.GetDirectoryName(inputPath)
        If sfd.ShowDialog() <> DialogResult.OK Then
            ed.WriteMessage(vbLf & "已取消保存。")
            Return
        End If
        Dim outPath As String = sfd.FileName
        If Not outPath.ToLowerInvariant().EndsWith(".xlsx") Then outPath &= ".xlsx"

        Dim err As String = ""
        Dim itemCount As Integer = 0
        If Not CatalogBuilder.BuildFromTable(dt, tplPath, outPath, err, itemCount) Then
            MessageBox.Show("生成目录失败：" & err, "一键生成目录", MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return
        End If

        ed.WriteMessage(vbLf & "目录生成完成：" & outPath & "（共 " & itemCount.ToString() & " 条）")
        MessageBox.Show("目录生成完成！" & vbCrLf & "条目：" & itemCount.ToString() & " 条" & vbCrLf & "文件：" & outPath,
                        "完成", MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

End Class

''' <summary>目录模板读写公共逻辑：识别模板分页、动态增删分页、两栏顺序填充、分页符与打印区域重建。</summary>
Public Class CatalogBuilder

    ''' <summary>查找目录模板：程序目录优先，其次桌面。</summary>
    Public Shared Function FindTemplate() As String
        Dim dirs As New List(Of String)()
        Try
            dirs.Add(System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location))
        Catch
        End Try
        dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))
        For Each dirPath As String In dirs
            If String.IsNullOrEmpty(dirPath) Then Continue For
            Dim p As String = System.IO.Path.Combine(dirPath, CATALOG_TPL_FILE)
            If File.Exists(p) Then Return p
        Next
        Return Nothing
    End Function

    ''' <summary>选择文件夹（OpenFileDialog 文件夹模式，失败时退回命令行输入路径）。</summary>
    Public Shared Function PickFolder(ed As Editor, title As String) As String
        Try
            Using dlg As New OpenFileDialog()
                dlg.Title = prefix_name & title
                dlg.FileName = "选择此文件夹"
                dlg.Filter = "文件夹|*.none"
                dlg.ValidateNames = False
                dlg.CheckFileExists = False
                dlg.CheckPathExists = True
                dlg.RestoreDirectory = True
                If dlg.ShowDialog() = DialogResult.OK Then
                    Dim dirPath As String = System.IO.Path.GetDirectoryName(dlg.FileName)
                    If Directory.Exists(dirPath) Then Return dirPath
                End If
            End Using
            Return Nothing
        Catch
            Dim inputPath As String = PromptHelper.GetText(ed, title & " 请输入完整文件夹路径").Trim(""""c)
            If inputPath <> "" Then
                If Directory.Exists(inputPath) Then Return inputPath
                ed.WriteMessage(vbLf & "输入路径不存在！")
            End If
            Return Nothing
        End Try
    End Function

    ''' <summary>从 DataTable 提取图名/图号条目（按列名自动匹配，任一为空均可）。</summary>
    Public Shared Function ExtractItems(dt As DataTable) As List(Of String())
        Dim items As New List(Of String())()
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then Return items

        Dim nameCol As Integer = FindColumn(dt, "图名", "图纸名称", "名称", "标题")
        Dim noCol As Integer = FindColumn(dt, "图号", "图纸编号", "编号")
        If nameCol < 0 AndAlso noCol < 0 Then
            If dt.Columns.Count = 1 Then
                nameCol = 0
            Else
                nameCol = 0
                noCol = 1
            End If
        End If

        For Each row As DataRow In dt.Rows
            Dim nm As String = If(nameCol >= 0, SafeStr(row(nameCol)), "").Trim()
            Dim no As String = If(noCol >= 0, SafeStr(row(noCol)), "").Trim()
            If nm <> "" OrElse no <> "" Then items.Add(New String() {nm, no})
        Next
        Return items
    End Function

    ''' <summary>按模板生成目录文件；失败返回 False 并带 err，成功返回写入条目数。</summary>
    Public Shared Function BuildFromTable(dt As DataTable, tplPath As String, outPath As String, ByRef err As String, ByRef itemCount As Integer) As Boolean
        err = ""
        itemCount = 0
        Try
            If Not File.Exists(tplPath) Then
                err = "未找到目录模板：" & tplPath
                Return False
            End If
            Dim items As List(Of String()) = ExtractItems(dt)
            itemCount = items.Count
            If itemCount = 0 Then
                err = "没有可写入的图名或图号数据"
                Return False
            End If
            If Not IsFileWritable(outPath) Then
                err = "目标文件被占用或不可写：" & outPath
                Return False
            End If

            Dim wb As XSSFWorkbook
            Using fs As New FileStream(tplPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
                wb = New XSSFWorkbook(fs)
            End Using
            Dim sh As ISheet = wb.GetSheetAt(0)
            Dim blocks As List(Of CatalogBlock) = FindBlocks(sh)
            If blocks.Count = 0 Then
                err = "模板中未找到包含目录的标题行"
                Return False
            End If

            Dim colStyles As New Dictionary(Of Integer, ICellStyle)()
            For Each col As Integer In DataColumns
                colStyles(col) = FindColumnStyle(sh, blocks(0), col)
            Next
            For Each b As CatalogBlock In blocks
                ClearBlock(sh, b, colStyles)
            Next

            Dim capacity As Integer = blocks.Sum(Function(b) (b.DataEnd - b.DataStart + 1) * 2)
            While capacity < itemCount
                Dim added As CatalogBlock = CloneBlock(sh, blocks(blocks.Count - 1))
                blocks.Add(added)
                capacity += (added.DataEnd - added.DataStart + 1) * 2
            End While

            Dim idx As Integer = 0
            Dim usedBlocks As Integer = 1
            For bi As Integer = 0 To blocks.Count - 1
                If idx >= itemCount Then Exit For
                Dim b As CatalogBlock = blocks(bi)
                usedBlocks = bi + 1
                FillColumn(sh, b.DataStart, b.DataEnd, 0, 1, 2, items, idx)
                FillColumn(sh, b.DataStart, b.DataEnd, 4, 5, 6, items, idx)
            Next
            If usedBlocks < blocks.Count Then TrimBlocks(sh, blocks, usedBlocks)
            For bi As Integer = 0 To blocks.Count - 1
                RenumberTitle(sh, blocks(bi), bi + 1)
            Next
            ApplyCatalogFont(sh, wb, blocks)
            RebuildPageSetup(wb, sh, blocks)

            Using outFs As New FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None)
                wb.Write(outFs)
            End Using
            wb.Close()
            Return True
        Catch ex As System.Exception
            err = ex.Message
            Return False
        End Try
    End Function

    Private Shared ReadOnly DataColumns As Integer() = {0, 1, 2, 4, 5, 6}

    Private Const CATALOG_FONT_NAME As String = "楷体"
    Private Const CATALOG_FONT_SIZE As Single = 15.0F

    ''' <summary>目录内序号、图名、图号单元格统一为楷体 15 号并居中（保留边框、换行等样式）。</summary>
    Private Shared Sub ApplyCatalogFont(sh As ISheet, wb As XSSFWorkbook, blocks As List(Of CatalogBlock))
        Dim styleMap As New Dictionary(Of Short, ICellStyle)()
        For Each b As CatalogBlock In blocks
            For r As Integer = b.DataStart To b.DataEnd
                Dim row As IRow = sh.GetRow(r)
                If row Is Nothing Then Continue For
                For Each col As Integer In DataColumns
                    Dim cell As ICell = row.GetCell(col)
                    If cell Is Nothing OrElse CellText(cell) = "" Then Continue For
                    Dim srcStyle As ICellStyle = cell.CellStyle
                    If srcStyle Is Nothing Then Continue For
                    Dim newStyle As ICellStyle = Nothing
                    If Not styleMap.TryGetValue(srcStyle.Index, newStyle) Then
                        newStyle = wb.CreateCellStyle()
                        newStyle.CloneStyleFrom(srcStyle)
                        Dim font As IFont = wb.CreateFont()
                        font.FontName = CATALOG_FONT_NAME
                        font.FontHeightInPoints = CATALOG_FONT_SIZE
                        newStyle.SetFont(font)
                        newStyle.Alignment = NPOI.SS.UserModel.HorizontalAlignment.Center
                        newStyle.VerticalAlignment = NPOI.SS.UserModel.VerticalAlignment.Center
                        styleMap(srcStyle.Index) = newStyle
                    End If
                    cell.CellStyle = newStyle
                Next
            Next
        Next
    End Sub

    Private Class CatalogBlock
        Public TitleRow As Integer
        Public DataStart As Integer
        Public DataEnd As Integer
    End Class

    Private Shared Function FindBlocks(sh As ISheet) As List(Of CatalogBlock)
        Dim titles As New List(Of Integer)()
        For r As Integer = sh.FirstRowNum To sh.LastRowNum
            Dim row As IRow = sh.GetRow(r)
            If row Is Nothing Then Continue For
            Dim txt As String = CellText(row.GetCell(0))
            If txt = "" Then Continue For
            Dim compact As String = txt.Replace(" ", "").Replace("　", "")
            If compact.Contains("目录") AndAlso IsTitleMerged(sh, r) Then titles.Add(r)
        Next
        Dim blocks As New List(Of CatalogBlock)()
        For i As Integer = 0 To titles.Count - 1
            Dim tRow As Integer = titles(i)
            Dim dataStart As Integer = tRow + 2
            Dim dataEnd As Integer = If(i + 1 < titles.Count, titles(i + 1) - 1, sh.LastRowNum)
            If dataEnd >= dataStart Then
                blocks.Add(New CatalogBlock With {.TitleRow = tRow, .DataStart = dataStart, .DataEnd = dataEnd})
            End If
        Next
        Return blocks
    End Function

    Private Shared Function IsTitleMerged(sh As ISheet, row As Integer) As Boolean
        For i As Integer = 0 To sh.NumMergedRegions - 1
            Dim mr As CellRangeAddress = sh.GetMergedRegion(i)
            If mr.FirstRow = row AndAlso mr.LastRow = row AndAlso mr.FirstColumn = 0 AndAlso mr.LastColumn >= 6 Then Return True
        Next
        Return False
    End Function

    Private Shared Function FindColumnStyle(sh As ISheet, b As CatalogBlock, col As Integer) As ICellStyle
        For r As Integer = b.DataStart To b.DataEnd
            Dim row As IRow = sh.GetRow(r)
            If row Is Nothing Then Continue For
            Dim cell As ICell = row.GetCell(col)
            If cell IsNot Nothing Then Return cell.CellStyle
        Next
        For r As Integer = b.TitleRow To b.DataEnd
            Dim row As IRow = sh.GetRow(r)
            If row Is Nothing Then Continue For
            Dim cell As ICell = row.GetCell(col)
            If cell IsNot Nothing Then Return cell.CellStyle
        Next
        Return Nothing
    End Function

    Private Shared Sub ClearBlock(sh As ISheet, b As CatalogBlock, colStyles As Dictionary(Of Integer, ICellStyle))
        For r As Integer = b.DataStart To b.DataEnd
            Dim row As IRow = sh.GetRow(r)
            If row Is Nothing Then row = sh.CreateRow(r)
            For Each col As Integer In DataColumns
                Dim cell As ICell = row.GetCell(col)
                If cell Is Nothing Then
                    cell = row.CreateCell(col)
                    If colStyles(col) IsNot Nothing Then cell.CellStyle = colStyles(col)
                End If
                cell.SetBlank()
            Next
        Next
    End Sub

    ''' <summary>在模板末尾克隆一个分页（标题行+表头+数据行，连同合并区与行高样式）。</summary>
    Private Shared Function CloneBlock(sh As ISheet, src As CatalogBlock) As CatalogBlock
        Dim offset As Integer = sh.LastRowNum + 1 - src.TitleRow
        Dim merges As New List(Of CellRangeAddress)()
        For i As Integer = 0 To sh.NumMergedRegions - 1
            merges.Add(sh.GetMergedRegion(i))
        Next

        For r As Integer = src.TitleRow To src.DataEnd
            Dim srcRow As IRow = sh.GetRow(r)
            If srcRow Is Nothing Then Continue For
            Dim dstRow As IRow = sh.CreateRow(r + offset)
            dstRow.Height = srcRow.Height
            For Each cell As ICell In srcRow.Cells
                Dim dstCell As ICell = dstRow.CreateCell(cell.ColumnIndex)
                dstCell.CellStyle = cell.CellStyle
                CopyCellValue(cell, dstCell)
            Next
        Next
        For Each mr As CellRangeAddress In merges
            If mr.FirstRow < src.TitleRow OrElse mr.LastRow > src.DataEnd Then Continue For
            Dim newMr As New CellRangeAddress(mr.FirstRow + offset, mr.LastRow + offset, mr.FirstColumn, mr.LastColumn)
            If Not sh.IsMergedRegion(newMr) Then sh.AddMergedRegion(newMr)
        Next
        Return New CatalogBlock With {.TitleRow = src.TitleRow + offset, .DataStart = src.DataStart + offset, .DataEnd = src.DataEnd + offset}
    End Function

    Private Shared Sub CopyCellValue(src As ICell, dst As ICell)
        Select Case src.CellType
            Case CellType.Numeric
                dst.SetCellValue(src.NumericCellValue)
            Case CellType.Boolean
                dst.SetCellValue(src.BooleanCellValue)
            Case CellType.Formula
                dst.SetCellFormula(src.CellFormula)
            Case CellType.String
                dst.SetCellValue(src.StringCellValue)
            Case Else
                dst.SetBlank()
        End Select
    End Sub

    Private Shared Sub FillColumn(sh As ISheet, startRow As Integer, endRow As Integer,
                                  colSeq As Integer, colName As Integer, colNo As Integer,
                                  items As List(Of String()), ByRef idx As Integer)
        For r As Integer = startRow To endRow
            If idx >= items.Count Then Exit For
            Dim row As IRow = sh.GetRow(r)
            If row Is Nothing Then row = sh.CreateRow(r)
            SetCellValue(row, colSeq, idx + 1)
            SetCellValue(row, colName, items(idx)(0))
            SetCellValue(row, colNo, items(idx)(1))
            idx += 1
        Next
    End Sub

    Private Shared Sub SetCellValue(row As IRow, col As Integer, value As Object)
        Dim cell As ICell = row.GetCell(col)
        If cell Is Nothing Then cell = row.CreateCell(col)
        If TypeOf value Is Integer Then
            cell.SetCellValue(CDbl(CInt(value)))
        Else
            cell.SetCellValue(CStr(value))
        End If
    End Sub

    Private Shared Sub TrimBlocks(sh As ISheet, blocks As List(Of CatalogBlock), keepCount As Integer)
        If keepCount >= blocks.Count OrElse keepCount < 1 Then Return
        Dim cutRow As Integer = blocks(keepCount).TitleRow
        For i As Integer = sh.NumMergedRegions - 1 To 0 Step -1
            If sh.GetMergedRegion(i).FirstRow >= cutRow Then sh.RemoveMergedRegion(i)
        Next
        Dim maxRow As Integer = sh.LastRowNum
        For r As Integer = maxRow To cutRow Step -1
            Dim row As IRow = sh.GetRow(r)
            If row IsNot Nothing Then sh.RemoveRow(row)
        Next
        blocks.RemoveRange(keepCount, blocks.Count - keepCount)
    End Sub

    Private Shared Sub RenumberTitle(sh As ISheet, b As CatalogBlock, pageNo As Integer)
        Dim row As IRow = sh.GetRow(b.TitleRow)
        If row Is Nothing Then Return
        Dim cell As ICell = row.GetCell(0)
        If cell Is Nothing Then Return
        Dim text As String = CellText(cell)
        If text = "" Then Return
        Dim cn As String = ChineseNumber(pageNo)
        Dim replaced As String = Regex.Replace(text, "([\(（])[一二三四五六七八九十百零〇]+([\)）])", "$1" & cn & "$2")
        If replaced = text AndAlso Not Regex.IsMatch(text, "[一二三四五六七八九十百零〇]") Then
            replaced = text & "（" & cn & "）"
        End If
        cell.SetCellValue(replaced)
    End Sub

    Private Shared Sub RebuildPageSetup(wb As XSSFWorkbook, sh As ISheet, blocks As List(Of CatalogBlock))
        Dim breaks() As Integer = sh.RowBreaks
        If breaks IsNot Nothing Then
            For Each br As Integer In breaks
                sh.RemoveRowBreak(br)
            Next
        End If
        For i As Integer = 0 To blocks.Count - 2
            sh.SetRowBreak(blocks(i).DataEnd)
        Next
        wb.SetPrintArea(0, 0, 6, 0, blocks(blocks.Count - 1).DataEnd)
    End Sub

    Private Shared Function ChineseNumber(n As Integer) As String
        Dim digits As String = "零一二三四五六七八九"
        If n <= 0 Then Return "零"
        If n < 10 Then Return digits(n).ToString()
        If n < 20 Then Return "十" & If(n = 10, "", digits(n - 10).ToString())
        If n < 100 Then Return digits(n \ 10).ToString() & "十" & If(n Mod 10 = 0, "", digits(n Mod 10).ToString())
        Return n.ToString()
    End Function

    Private Shared Function CellText(cell As ICell) As String
        If cell Is Nothing Then Return ""
        Select Case cell.CellType
            Case CellType.String : Return If(cell.StringCellValue, "")
            Case CellType.Numeric : Return cell.NumericCellValue.ToString()
            Case CellType.Boolean : Return cell.BooleanCellValue.ToString()
            Case Else : Return ""
        End Select
    End Function

    Private Shared Function FindColumn(dt As DataTable, ParamArray keys As String()) As Integer
        For Each key As String In keys
            For j As Integer = 0 To dt.Columns.Count - 1
                Dim h As String = dt.Columns(j).ColumnName.Replace(" ", "").Replace("　", "")
                If h.Contains(key) Then Return j
            Next
        Next
        Return -1
    End Function

    Private Shared Function SafeStr(v As Object) As String
        If v Is Nothing OrElse v Is DBNull.Value Then Return ""
        Return v.ToString()
    End Function

End Class