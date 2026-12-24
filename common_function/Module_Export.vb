'Imports Autodesk.AutoCAD
Imports System.Runtime.InteropServices
Imports System.IO
Imports NPOI.SS.UserModel
Imports NPOI.HSSF.UserModel
Imports NPOI.XSSF.UserModel
Module Module_Export

    ''' <summary>最近一次导出失败的异常信息，供调用方提示。</summary>
    Public ExportLastError As String = ""

    ''' <summary>检查目标文件能否被本进程独占写入（未被其他程序占用）；文件不存在视为可写。</summary>
    Public Function IsFileWritable(path As String) As Boolean
        If String.IsNullOrWhiteSpace(path) Then Return False
        If Not File.Exists(path) Then Return True
        Try
            Using fs As New FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
                Return True
            End Using
        Catch
            Return False
        End Try
    End Function

    'Function Export_datatable_to_excel(ByVal datatable_temp As DataTable, ByVal workbookname As String, ByVal sheetname As String) As Boolean
    '    Dim wb As HSSFWorkbook = New HSSFWorkbook()
    '    'Dim sheet1 As HSSFSheet = workbook.CreateSheet("sheet1")
    '    Dim sheet1 As HSSFSheet = wb.CreateSheet(sheetname)
    '    Dim font As HSSFFont = wb.CreateFont()
    '    Dim cellStyle As HSSFCellStyle = wb.CreateCellStyle

    '    '//边框    
    '    cellStyle.BorderBottom = NPOI.SS.UserModel.BorderStyle.Thin
    '    cellStyle.BorderLeft = NPOI.SS.UserModel.BorderStyle.Thin
    '    cellStyle.BorderRight = NPOI.SS.UserModel.BorderStyle.Thin
    '    cellStyle.BorderTop = NPOI.SS.UserModel.BorderStyle.Thin
    '    cellStyle.Alignment = NPOI.SS.UserModel.HorizontalAlignment.Center   '//水平对齐    
    '    cellStyle.VerticalAlignment = VerticalAlignment.Center      '//垂直对齐 
    '    cellStyle.WrapText = True  '//自动换行 


    '    font.FontHeightInPoints = 14
    '    'font.FontName = "黑体"
    '    font.Boldweight = FontBoldWeight.Bold
    '    font.IsBold = True
    '    cellStyle.SetFont(font)


    '    Dim row_tablename As HSSFRow
    '    row_tablename = sheet1.CreateRow(0)
    '    row_tablename.Height = 35 * 20
    '    Dim cell_tablename As HSSFCell
    '    cell_tablename = row_tablename.CreateCell(0)
    '    cell_tablename.SetCellValue(sheetname)
    '    cell_tablename.CellStyle = cellStyle
    '    Dim cellRangeAddress As NPOI.SS.Util.CellRangeAddress = New NPOI.SS.Util.CellRangeAddress(0, 0, 0, datatable_temp.Columns.Count - 1)
    '    sheet1.AddMergedRegion(cellRangeAddress)
    '    cell_tablename.CellStyle = cellStyle

    '    font.FontHeightInPoints = 10
    '    'font.FontName = "宋体"
    '    font.Boldweight = FontBoldWeight.Bold
    '    font.IsBold = True
    '    cellStyle.SetFont(font)

    '    Dim row_header As HSSFRow
    '    row_header = sheet1.CreateRow(1)
    '    row_header.Height = 20 * 20
    '    Dim cell_header As HSSFCell

    '    For j = 0 To datatable_temp.Columns.Count - 1
    '        cell_header = row_header.CreateCell(j)
    '        cell_header.SetCellValue(datatable_temp.Columns(j).Caption)
    '        cell_header.CellStyle = cellStyle
    '    Next


    '    font.FontHeightInPoints = 10
    '    'font.FontName = "宋体"
    '    font.Boldweight = FontBoldWeight.None
    '    font.IsBold = False
    '    cellStyle.SetFont(font)
    '    Dim row As HSSFRow
    '    Dim cell As HSSFCell
    '    Dim rowIndex As Integer = 0
    '    For i = 0 To datatable_temp.Rows.Count - 1
    '        row = sheet1.CreateRow(i + 2)
    '        row.Height = 20 * 20
    '        'Dim colIndex As Integer = 0
    '        For j = 0 To datatable_temp.Columns.Count - 1
    '            cell = row.CreateCell(j)
    '            If String.IsNullOrEmpty(datatable_temp.Rows(i)(j).ToString) = False Then
    '                cell.SetCellValue(datatable_temp.Rows(i)(j))
    '                'Else

    '                '    cell.SetCellValue("djl")
    '            End If
    '            cell.CellStyle = cellStyle
    '        Next
    '        'While colIndex <= rowIndex
    '        '    cell = row.CreateCell(colIndex)
    '        '    cell.SetCellValue([String].Format("{0}*{1}={2}", rowIndex + 1, colIndex + 1, (rowIndex + 1) * (colIndex + 1)))
    '        '    System.Math.Max(System.Threading.Interlocked.Increment(colIndex), colIndex - 1)
    '        'End While
    '        'System.Math.Max(System.Threading.Interlocked.Increment(rowIndex), rowIndex - 1)
    '    Next

    '    'Dim file As New FileStream(Path.Combine(System.Windows.Forms.Application.StartupPath, workbookname & ".xls"), FileMode.Create)
    '    Dim file As New FileStream(Path.Combine("d:\", workbookname & ".xls"), FileMode.OpenOrCreate)
    '    wb.Write(file)

    '    file.Close()
    '    Return True
    'End Function

    Function Export_dataset_to_excel(ByVal dataset_temp As DataSet, ByVal workbookname As String, ByVal sheetname As ArrayList,
                                     Optional ByVal grayCols As String() = Nothing,
                                     Optional ByVal comboCols As System.Collections.Generic.Dictionary(Of String, String()) = Nothing,
                                     Optional ByVal hiddenSheets As String() = Nothing) As Boolean
        '提取cad数据到excel

        '保存前检查：目标文件被占用（如已在Excel中打开）则放弃保存
        ExportLastError = ""
        If File.Exists(workbookname) Then
            Try
                Using fs As New FileStream(workbookname, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
                End Using
            Catch ex As Exception
                ExportLastError = "目标文件被占用：" & ex.Message
                Return False
            End Try
        End If

        '真正的xlsx：用NPOI.OOXML的XSSFWorkbook
        Dim wb As IWorkbook = New XSSFWorkbook()
        'Dim sheet1 As ISheet = workbook.CreateSheet("sheet1")

        Dim font As IFont = wb.CreateFont()
        Dim cellStyle As ICellStyle = wb.CreateCellStyle

        '//边框    
        cellStyle.BorderBottom = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle.BorderLeft = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle.BorderRight = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle.BorderTop = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle.Alignment = NPOI.SS.UserModel.HorizontalAlignment.Center   '//水平对齐    
        cellStyle.VerticalAlignment = VerticalAlignment.Center      '//垂直对齐 
        cellStyle.WrapText = True  '//自动换行 


        font.FontHeightInPoints = 14
        'font.FontName = "黑体"
        font.IsBold = True
        cellStyle.SetFont(font)
        For ss = 0 To dataset_temp.Tables.Count - 1

            Dim datatable_temp As DataTable = dataset_temp.Tables(ss).Copy
            Dim colCount As Integer = datatable_temp.Columns.Count
            Dim grayFlags(colCount - 1) As Boolean
            Dim comboMap As New Dictionary(Of Integer, String())()
            For j = 0 To colCount - 1
                Dim colName As String = datatable_temp.Columns(j).ColumnName
                If grayCols IsNot Nothing AndAlso Array.IndexOf(grayCols, colName) >= 0 Then grayFlags(j) = True
                If comboCols IsNot Nothing AndAlso comboCols.ContainsKey(colName) Then comboMap(j) = comboCols(colName)
            Next

            Dim sheet1 As ISheet = wb.CreateSheet(sheetname(ss))
            Dim row_tablename As IRow
            row_tablename = sheet1.CreateRow(0)
            'row_tablename.Height = 35 * 20
            row_tablename.Height = 35 * 20
            Dim cell_tablename As ICell
            cell_tablename = row_tablename.CreateCell(0)
            cell_tablename.SetCellValue(CStr(sheetname(ss)))
            cell_tablename.CellStyle = cellStyle
            Dim cellRangeAddress As NPOI.SS.Util.CellRangeAddress = New NPOI.SS.Util.CellRangeAddress(0, 0, 0, datatable_temp.Columns.Count - 1)
            sheet1.AddMergedRegion(cellRangeAddress)
            cell_tablename.CellStyle = cellStyle

            font.FontHeightInPoints = 10
            'font.FontName = "宋体"
            font.IsBold = True
            cellStyle.SetFont(font)

            Dim row_header As IRow
            row_header = sheet1.CreateRow(1)
            'row_header.Height = 20 * 20
            row_header.Height = 45 * 20
            Dim cell_header As ICell

            For j = 0 To datatable_temp.Columns.Count - 1
                cell_header = row_header.CreateCell(j)
                cell_header.SetCellValue(datatable_temp.Columns(j).Caption)
                cell_header.CellStyle = cellStyle
            Next


            font.FontHeightInPoints = 10
            'font.FontName = "宋体"
            font.IsBold = False
            cellStyle.SetFont(font)

            Dim grayStyle As ICellStyle = Nothing
            If grayCols IsNot Nothing Then
                grayStyle = wb.CreateCellStyle()
                grayStyle.CloneStyleFrom(cellStyle)
                grayStyle.FillPattern = FillPattern.SolidForeground
                grayStyle.FillForegroundColor = IndexedColors.Grey25Percent.Index
            End If

            Dim row As IRow
            Dim cell As ICell
            Dim rowIndex As Integer = 0
            For i = 0 To datatable_temp.Rows.Count - 1
                row = sheet1.CreateRow(i + 2)
                row.Height = 20 * 20
                'Dim colIndex As Integer = 0
                For j = 0 To datatable_temp.Columns.Count - 1
                    cell = row.CreateCell(j)
                    Dim v As Object = datatable_temp.Rows(i)(j)
                    If String.IsNullOrEmpty(v.ToString) = False Then
                        If TypeOf v Is Double OrElse TypeOf v Is Integer OrElse TypeOf v Is Decimal OrElse TypeOf v Is Single Then
                            cell.SetCellValue(CDbl(v))
                        ElseIf TypeOf v Is Date Then
                            cell.SetCellValue(CDate(v))
                        Else
                            cell.SetCellValue(v.ToString())
                        End If
                    End If
                    cell.CellStyle = If(grayFlags(j) AndAlso grayStyle IsNot Nothing, grayStyle, cellStyle)
                Next

                'While colIndex <= rowIndex
                '    cell = row.CreateCell(colIndex)
                '    cell.SetCellValue([String].Format("{0}*{1}={2}", rowIndex + 1, colIndex + 1, (rowIndex + 1) * (colIndex + 1)))
                '    System.Math.Max(System.Threading.Interlocked.Increment(colIndex), colIndex - 1)
                'End While
                'System.Math.Max(System.Threading.Interlocked.Increment(rowIndex), rowIndex - 1)
            Next

            If comboCols IsNot Nothing AndAlso datatable_temp.Rows.Count > 0 Then
                Dim helper As IDataValidationHelper = sheet1.GetDataValidationHelper()
                For j = 0 To colCount - 1
                    If Not comboMap.ContainsKey(j) Then Continue For
                    Dim constraint As IDataValidationConstraint = helper.CreateExplicitListConstraint(comboMap(j))
                    Dim range As New NPOI.SS.Util.CellRangeAddressList(2, datatable_temp.Rows.Count + 1, j, j)
                    Dim dv As IDataValidation = helper.CreateValidation(constraint, range)
                    dv.CreateErrorBox("输入无效", "请从下拉列表中选择允许的值。")
                    dv.ShowErrorBox = True
                    ' NPOI 的 XSSF 写 showDropDown 属性与“是否隐藏箭头”相反：这里赋 True 才会在 Excel/WPS 中显示下拉箭头。
                    dv.SuppressDropDownArrow = True
                    dv.EmptyCellAllowed = False
                    sheet1.AddValidationData(dv)
                Next
            End If

            AutoFitColumns(sheet1, datatable_temp, 40)

            If hiddenSheets IsNot Nothing AndAlso Array.IndexOf(hiddenSheets, CStr(sheetname(ss))) >= 0 Then
                wb.SetSheetHidden(ss, SheetVisibility.Hidden)
            End If

            '2020.5删
            'If dt_hp.Rows(0)("method") = "隐式解" Then

            '    sheet1.SetColumnWidth(17, 0)
            '    sheet1.SetColumnWidth(19, 0)
            'Else

            '    sheet1.SetColumnWidth(17, 3267.5)
            '    sheet1.SetColumnWidth(19, 3267.5)
            'End If


        Next

        'Dim file As New FileStream(Path.Combine(System.Windows.Forms.Application.StartupPath, workbookname & ".xls"), FileMode.Create)
        'Dim file As New FileStream(Path.Combine("d:\", workbookname & ".xls"), FileMode.OpenOrCreate)

        '写入阶段同样捕获异常（防止检查后文件被抢锁），失败则不保存
        Try
            Using file As New FileStream(workbookname, FileMode.Create)
                wb.Write(file)
            End Using
            wb = Nothing
        Catch ex As Exception
            ExportLastError = ex.Message
            Return False
        End Try

        Return True
    End Function

    ''' <summary>按表头与各单元格内容长度自动调整列宽（中文按 2 字符宽计），maxChars 为列宽上限。</summary>
    Private Sub AutoFitColumns(sheet As ISheet, dt As DataTable, maxChars As Integer)
        Dim n As Integer = dt.Columns.Count
        Dim widths(n - 1) As Integer
        For j = 0 To n - 1
            widths(j) = TextDisplayWidth(dt.Columns(j).Caption)
        Next
        For Each row As DataRow In dt.Rows
            For j = 0 To n - 1
                Dim v As Object = row(j)
                Dim s As String = If(v Is Nothing, "", v.ToString())
                Dim w As Integer = TextDisplayWidth(s)
                If w > widths(j) Then widths(j) = w
            Next
        Next
        For j = 0 To n - 1
            Dim w As Integer = Math.Min(widths(j) + 2, maxChars)
            sheet.SetColumnWidth(j, w * 256)
        Next
    End Sub

    ''' <summary>文本显示宽度：非 ASCII（中文等）按 2，其余按 1。</summary>
    Private Function TextDisplayWidth(s As String) As Integer
        If String.IsNullOrEmpty(s) Then Return 0
        Dim w As Integer = 0
        For Each ch As Char In s
            If AscW(ch) > 255 Then w += 2 Else w += 1
        Next
        Return w
    End Function

    '不知道有没有用，这个函数
    Function Export_hp_dataset_to_excel(ByVal dataset_temp As DataSet, ByVal workbookname As String, ByVal sheetname As ArrayList) As Boolean
        '保存滑坡数据dataset到excel
        Dim wb As HSSFWorkbook = New HSSFWorkbook()
        'Dim sheet1 As HSSFSheet = workbook.CreateSheet("sheet1")

        Dim font As HSSFFont = wb.CreateFont()
        Dim font_title As HSSFFont = wb.CreateFont()
        Dim cellStyle As HSSFCellStyle = wb.CreateCellStyle
        Dim cellStyle_title As HSSFCellStyle = wb.CreateCellStyle
        '//边框    
        cellStyle.BorderBottom = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle.BorderLeft = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle.BorderRight = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle.BorderTop = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle.Alignment = NPOI.SS.UserModel.HorizontalAlignment.Center   '//水平对齐    
        cellStyle.VerticalAlignment = VerticalAlignment.Center      '//垂直对齐 
        cellStyle.WrapText = True  '//自动换行 

        font.FontHeightInPoints = 10
        font.FontName = "宋体"
        font.IsBold = False

        cellStyle.SetFont(font)

        '//边框    
        cellStyle_title.BorderBottom = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle_title.BorderLeft = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle_title.BorderRight = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle_title.BorderTop = NPOI.SS.UserModel.BorderStyle.Thin
        cellStyle_title.Alignment = NPOI.SS.UserModel.HorizontalAlignment.Center   '//水平对齐    
        cellStyle_title.VerticalAlignment = VerticalAlignment.Center      '//垂直对齐 
        cellStyle_title.WrapText = True  '//自动换行 

        font_title.FontHeightInPoints = 14
        font_title.FontName = "宋体"
        'font_title.Boldweight = FontBoldWeight.Bold
        'font_title.IsBold = True

        cellStyle_title.SetFont(font_title)




        For ss = 0 To dataset_temp.Tables.Count - 1



            Dim datatable_temp As DataTable = dataset_temp.Tables(ss).Copy

            Dim sheet1 As HSSFSheet = wb.CreateSheet(sheetname(ss))
            'sheet1.SetColumnWidth(3, 30 * 256)
            Dim row_tablename As HSSFRow = sheet1.CreateRow(0)

            row_tablename.Height = 35 * 20
            Dim cell_tablename As HSSFCell
            cell_tablename = row_tablename.CreateCell(0)
            cell_tablename.SetCellValue(sheetname(ss) & "  稳定性及剩余下滑力计算表")
            cell_tablename.CellStyle = cellStyle_title

            For cn = 0 To datatable_temp.Columns.Count - 7 '设定标题行单元格格式
                Dim row111 As HSSFRow = sheet1.GetRow(0)
                If row111 Is Nothing Then row111 = sheet1.CreateRow(0)
                Dim cell_co As HSSFCell = row111.GetCell(cn)
                If cell_co Is Nothing Then cell_co = row111.CreateCell(cn)
                cell_co.CellStyle = cellStyle_title
            Next

            'Dim cellRangeAddress As NPOI.SS.Util.CellRangeAddress = New NPOI.SS.Util.CellRangeAddress(0, 0, 0, datatable_temp.Columns.Count - 1)
            'Dim cellRangeAddress As NPOI.SS.Util.CellRangeAddress = New NPOI.SS.Util.CellRangeAddress(0, 0, 0, datatable_temp.Columns.Count - 6) '标题单元格合并
            Dim cellRangeAddress As NPOI.SS.Util.CellRangeAddress = New NPOI.SS.Util.CellRangeAddress(0, 0, 0, datatable_temp.Columns.Count - 7) '标题单元格合并
            sheet1.AddMergedRegion(cellRangeAddress)


            sheet1.PrintSetup.Landscape = True '横向打印
            sheet1.PrintSetup.PaperSize = 9 'A4
            sheet1.HorizontallyCenter = True '水平居中打印
            'sheet1.PrintSetup.
            'font.FontHeightInPoints = 10
            'font.FontName = "宋体"
            'font.Boldweight = FontBoldWeight.Bold
            'font.IsBold = True
            'cellStyle.SetFont(font)

            '　　　　//横向打印
            'sheet.PrintSetup.Landscape = true;
            '//纸张大小
            'sheet.PrintSetup.PaperSize = (int)PaperSize.A4_Small;
            '//缩放比：100% 不缩放
            'sheet.PrintSetup.Scale = 100;
            '//不缩放到一页
            'sheet.FitToPage = false;
            '//居中对齐
            'sheet.HorizontallyCenter = true;
            'sheet.VerticallyCenter = true;
            '//设置打印边距，数值为打印设置里的边距设置(厘米)/3
            '这里设置的是窄边距
            sheet1.SetMargin(MarginType.RightMargin, 0.64 / 3)
            sheet1.SetMargin(MarginType.TopMargin, 1.91 / 3)
            sheet1.SetMargin(MarginType.LeftMargin, 0.64 / 3)
            sheet1.SetMargin(MarginType.BottomMargin, 1.91 / 3)
            '打印时将所有列调整为一页，而非将所有行调整调整为一页
            sheet1.PrintSetup.FitWidth = 1
            sheet1.PrintSetup.FitHeight = 0
            'sheet1.SetMargin(MarginType.RightMargin, (double)1.6/3);
            'sheet1.SetMargin(MarginType.TopMargin, (double)0.8/3);
            'sheet1.SetMargin(MarginType.LeftMargin, (double)1.6 / 3);
            'sheet1.SetMargin(MarginType.BottomMargin, (double)0.8 / 3);
            '//设置打印区域
            'workbook.SetPrintArea(1, 0, 5, 0, rowIndex - 1);
            '//设置重复出现的行（表头）
            '//sheet.RepeatingRows = new NPOI.SS.Util.CellRangeAddress(0, 1, 0, 5);

            Dim row_header As HSSFRow
            row_header = sheet1.CreateRow(1)
            'row_header.Height = 20 * 20
            row_header.Height = 55 * 20
            Dim cell_header As HSSFCell

            For j = 0 To datatable_temp.Columns.Count - 1
                cell_header = row_header.CreateCell(j)
                cell_header.SetCellValue(datatable_temp.Columns(j).Caption)
                cell_header.CellStyle = cellStyle
            Next

            Dim cellRangeAddress2 As NPOI.SS.Util.CellRangeAddress = New NPOI.SS.Util.CellRangeAddress(0, 1, 0, datatable_temp.Columns.Count - 4)
            '参数:         起始行号, 终止行号, 起始列号, 终止列号
            sheet1.RepeatingRows = cellRangeAddress2



            'font.FontHeightInPoints = 10
            'font.FontName = "宋体"
            'font.Boldweight = FontBoldWeight.None
            'font.IsBold = False
            'cellStyle.SetFont(font)

            Dim row As HSSFRow
            Dim cell As HSSFCell
            Dim rowIndex As Integer = 0
            For i = 0 To datatable_temp.Rows.Count - 1
                row = sheet1.CreateRow(i + 2)
                row.Height = 20 * 20
                'Dim colIndex As Integer = 0
                For j = 0 To datatable_temp.Columns.Count - 1
                    cell = row.CreateCell(j)
                    If String.IsNullOrEmpty(datatable_temp.Rows(i)(j).ToString) = False Then
                        cell.SetCellValue(datatable_temp.Rows(i)(j))
                        'Else

                        '    cell.SetCellValue("djl")
                    End If
                    cell.CellStyle = cellStyle
                Next
                'While colIndex <= rowIndex
                '    cell = row.CreateCell(colIndex)
                '    cell.SetCellValue([String].Format("{0}*{1}={2}", rowIndex + 1, colIndex + 1, (rowIndex + 1) * (colIndex + 1)))
                '    System.Math.Max(System.Threading.Interlocked.Increment(colIndex), colIndex - 1)
                'End While
                'System.Math.Max(System.Threading.Interlocked.Increment(rowIndex), rowIndex - 1)
            Next
            '设置打印区域
            'wb.SetPrintArea(ss, 0, datatable_temp.Columns.Count - 6, 0, datatable_temp.Rows.Count - 1 + 2)
            wb.SetPrintArea(ss, 0, datatable_temp.Columns.Count - 7, 0, datatable_temp.Rows.Count - 1 + 2)
        Next

        'Dim file As New FileStream(Path.Combine(System.Windows.Forms.Application.StartupPath, workbookname & ".xls"), FileMode.Create)
        'Dim file As New FileStream(Path.Combine("d:\", workbookname & ".xls"), FileMode.OpenOrCreate)
        Try
            Dim file As New FileStream(workbookname, FileMode.OpenOrCreate)
            wb.Write(file)

            file.Close()
            Return True
        Catch
            'MessageBox.Show("文件" & workbookname & "被占用,保存文件失败！", "警告", MessageBoxButtons.OK, MessageBoxIcon.Error)
            'cad  不可用
            Return False
        End Try


    End Function

    ''' <summary>
    ''' 将 DataTable 导出为 CSV 文件（UTF-8 带 BOM，Excel 打开中文不乱码）。
    ''' 数值按固定区域格式输出，不含千分位；含逗号/引号/换行的字段自动加双引号转义。
    ''' </summary>
    Function Export_DataTable_To_Csv(ByVal dt As DataTable, ByVal filePath As String) As Boolean
        Try
            Dim enc As New System.Text.UTF8Encoding(True)
            Dim sb As New System.Text.StringBuilder()

            ' 表头
            Dim header As New System.Collections.Generic.List(Of String)
            For Each col As DataColumn In dt.Columns
                header.Add(CsvField(col.Caption))
            Next
            sb.AppendLine(String.Join(",", header))

            ' 数据行
            For Each row As DataRow In dt.Rows
                Dim fields As New System.Collections.Generic.List(Of String)
                For Each col As DataColumn In dt.Columns
                    Dim v As Object = row(col)
                    Dim s As String = If(v Is Nothing, "", v.ToString())
                    If TypeOf v Is Decimal OrElse TypeOf v Is Double OrElse TypeOf v Is Single OrElse TypeOf v Is Integer Then
                        s = CType(v, IFormattable).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)
                    End If
                    fields.Add(CsvField(s))
                Next
                sb.AppendLine(String.Join(",", fields))
            Next

            File.WriteAllText(filePath, sb.ToString(), enc)
            Return True
        Catch
            Return False
        End Try
    End Function

    ''' <summary>CSV 字段转义：含逗号、双引号、回车换行时用双引号包裹，内部双引号翻倍。</summary>
    Private Function CsvField(ByVal s As String) As String
        If s Is Nothing Then s = ""
        If s.Contains(",") OrElse s.Contains("""") OrElse s.Contains(vbCr) OrElse s.Contains(vbLf) Then
            Return """" & s.Replace("""", """""") & """"
        End If
        Return s
    End Function

    ''' <summary>读取 CSV 文件到 DataTable（自动识别 UTF-8 BOM / 无 BOM UTF-8 / GBK，兼容双引号转义）。</summary>
    Function Read_Csv_To_DataTable(ByVal filePath As String) As DataTable
        Dim dt As New DataTable()
        If Not File.Exists(filePath) Then Return dt

        Dim bytes As Byte() = File.ReadAllBytes(filePath)
        Dim enc As System.Text.Encoding
        If bytes.Length >= 3 AndAlso bytes(0) = &HEF AndAlso bytes(1) = &HBB AndAlso bytes(2) = &HBF Then
            enc = New System.Text.UTF8Encoding(True)
        Else
            ' 无 BOM：先按严格 UTF-8 解码，失败（出现非法字节序列）则回退 GBK(936)
            Dim strict As New System.Text.UTF8Encoding(False, True)
            Try
                strict.GetString(bytes)
                enc = strict
            Catch
                enc = System.Text.Encoding.GetEncoding(936)
            End Try
        End If
        Dim raw As String = enc.GetString(bytes)
        ' 去掉解码后残留在文首的 BOM 字符(U+FEFF)
        If raw.Length > 0 AndAlso raw(0) = ChrW(&HFEFF) Then raw = raw.Substring(1)
        Dim lines As String() = raw.Split({vbCrLf, vbLf, vbCr}, StringSplitOptions.None)
        If lines.Length = 0 Then Return dt

        Dim headers As List(Of String) = ParseCsvLine(lines(0))
        Dim used As New System.Collections.Generic.HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        For Each h As String In headers
            Dim name As String = CleanCsvHeader(h)
            If String.IsNullOrEmpty(name) Then name = "列"
            Dim baseName As String = name
            Dim k As Integer = 2
            While used.Contains(name)
                name = baseName & "_" & k
                k += 1
            End While
            used.Add(name)
            dt.Columns.Add(name, GetType(String))
        Next

        For i As Integer = 1 To lines.Length - 1
            If String.IsNullOrWhiteSpace(lines(i)) Then Continue For
            Dim fields As List(Of String) = ParseCsvLine(lines(i))
            Dim row As DataRow = dt.NewRow()
            For j As Integer = 0 To headers.Count - 1
                row(j) = If(j < fields.Count, fields(j), "")
            Next
            dt.Rows.Add(row)
        Next
        Return dt
    End Function

    ''' <summary>清理 CSV 表头：去首尾空白、文首 BOM 字符(U+FEFF)，以及损坏遗留的前导问号。</summary>
    Private Function CleanCsvHeader(h As String) As String
        If h Is Nothing Then Return ""
        Dim s As String = h.Trim()
        s = s.TrimStart(ChrW(&HFEFF)).TrimStart("?"c)
        Return s.Trim()
    End Function

    ''' <summary>解析单行 CSV，处理双引号包裹与内部转义引号。</summary>
    Private Function ParseCsvLine(ByVal line As String) As List(Of String)
        Dim res As New List(Of String)()
        Dim sb As New System.Text.StringBuilder()
        Dim inQuote As Boolean = False
        For i As Integer = 0 To line.Length - 1
            Dim c As Char = line(i)
            If inQuote Then
                If c = """"c Then
                    If i + 1 < line.Length AndAlso line(i + 1) = """"c Then
                        sb.Append(""""c)
                        i += 1
                    Else
                        inQuote = False
                    End If
                Else
                    sb.Append(c)
                End If
            Else
                If c = """"c Then
                    inQuote = True
                ElseIf c = ","c Then
                    res.Add(sb.ToString())
                    sb.Clear()
                Else
                    sb.Append(c)
                End If
            End If
        Next
        res.Add(sb.ToString())
        Return res
    End Function

    ''' <summary>
    ''' 读取 xlsx/xls 全部工作表到 DataSet（第1行为标题、第2行为表头、第3行起为数据）。
    ''' 工作表名作为 DataTable 名；读取失败返回空 DataSet。
    ''' </summary>
    Function Read_Xlsx_To_DataSet(ByVal filePath As String) As DataSet
        Dim ds As New DataSet()
        If Not File.Exists(filePath) Then Return ds
        Try
            Using fs As New FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
                Dim wb As IWorkbook = WorkbookFactory.Create(fs)
                For s As Integer = 0 To wb.NumberOfSheets - 1
                    Dim sh As ISheet = wb.GetSheetAt(s)
                    Dim dt As New DataTable(wb.GetSheetName(s))

                    Dim headerRow As IRow = sh.GetRow(1)
                    Dim cols As New List(Of String)()
                    If headerRow IsNot Nothing Then
                        For j As Integer = 0 To headerRow.LastCellNum - 1
                            cols.Add(XlsxCellString(headerRow.GetCell(j, MissingCellPolicy.RETURN_NULL_AND_BLANK)).Trim())
                        Next
                    End If
                    If cols.Count = 0 Then cols.AddRange({"ID", "x", "y"})
                    For j As Integer = 0 To cols.Count - 1
                        Dim header As String = cols(j)
                        Dim colName As String = If(header = "", "列" & (j + 1), header)
                        Dim baseName As String = colName
                        Dim suffix As Integer = 2
                        While dt.Columns.Contains(colName)
                            colName = baseName & "_" & suffix.ToString()
                            suffix += 1
                        End While
                        Dim col As DataColumn = dt.Columns.Add(colName, GetType(String))
                        col.Caption = header
                    Next

                    For i As Integer = 2 To sh.LastRowNum
                        Dim row As IRow = sh.GetRow(i)
                        If row Is Nothing Then Continue For
                        Dim dr As DataRow = dt.NewRow()
                        Dim hasData As Boolean = False
                        For j As Integer = 0 To dt.Columns.Count - 1
                            Dim v As String = XlsxCellString(row.GetCell(j, MissingCellPolicy.RETURN_NULL_AND_BLANK))
                            dr(j) = v
                            If v <> "" Then hasData = True
                        Next
                        If hasData Then dt.Rows.Add(dr)
                    Next
                    ds.Tables.Add(dt)
                Next
                wb.Close()
            End Using
        Catch
        End Try
        Return ds
    End Function

    ''' <summary>取 xlsx 单元格文本（数值按 0.#### 不变量格式）。</summary>
    Private Function XlsxCellString(ByVal cell As ICell) As String
        If cell Is Nothing Then Return ""
        Select Case cell.CellType
            Case CellType.Numeric
                Return cell.NumericCellValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)
            Case CellType.String
                Return cell.StringCellValue
            Case CellType.Boolean
                Return cell.BooleanCellValue.ToString()
            Case CellType.Formula
                If cell.CachedFormulaResultType = CellType.Numeric Then
                    Return cell.NumericCellValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)
                End If
                Return cell.StringCellValue
            Case Else
                Return ""
        End Select
    End Function

    'Function Export_dataset_to_excel_in_onepage(ByVal dataset_temp As DataSet, ByVal workbookname As String, ByVal sheetname As ArrayList) As Boolean
    '    Dim wb As HSSFWorkbook = New HSSFWorkbook()
    '    'Dim sheet1 As HSSFSheet = workbook.CreateSheet("sheet1")

    '    Dim font As HSSFFont = wb.CreateFont()
    '    Dim cellStyle As HSSFCellStyle = wb.CreateCellStyle

    '    '//边框    
    '    cellStyle.BorderBottom = NPOI.SS.UserModel.BorderStyle.Thin
    '    cellStyle.BorderLeft = NPOI.SS.UserModel.BorderStyle.Thin
    '    cellStyle.BorderRight = NPOI.SS.UserModel.BorderStyle.Thin
    '    cellStyle.BorderTop = NPOI.SS.UserModel.BorderStyle.Thin
    '    cellStyle.Alignment = NPOI.SS.UserModel.HorizontalAlignment.Center   '//水平对齐    
    '    cellStyle.VerticalAlignment = VerticalAlignment.Center      '//垂直对齐 
    '    cellStyle.WrapText = True  '//自动换行 


    '    font.FontHeightInPoints = 14
    '    'font.FontName = "黑体"
    '    font.Boldweight = FontBoldWeight.Bold
    '    font.IsBold = True
    '    cellStyle.SetFont(font)


    '    Dim sheet1 As HSSFSheet = wb.CreateSheet("计算书")
    '    Dim count_row As Int32 = 0
    '    For ss = 0 To dataset_temp.Tables.Count - 1

    '        Dim datatable_temp As DataTable = dataset_temp.Tables(ss).Copy

    '        Dim row_tablename As HSSFRow
    '        row_tablename = sheet1.CreateRow(count_row + 0)
    '        row_tablename.Height = 35 * 20
    '        Dim cell_tablename As HSSFCell
    '        cell_tablename = row_tablename.CreateCell(0)
    '        cell_tablename.SetCellValue(sheetname(ss))
    '        cell_tablename.CellStyle = cellStyle
    '        Dim cellRangeAddress As NPOI.SS.Util.CellRangeAddress = New NPOI.SS.Util.CellRangeAddress(count_row, count_row, 0, datatable_temp.Columns.Count - 1)
    '        sheet1.AddMergedRegion(cellRangeAddress)
    '        cell_tablename.CellStyle = cellStyle

    '        font.FontHeightInPoints = 10
    '        'font.FontName = "宋体"
    '        font.Boldweight = FontBoldWeight.Bold
    '        font.IsBold = True
    '        cellStyle.SetFont(font)

    '        Dim row_header As HSSFRow
    '        row_header = sheet1.CreateRow(1)
    '        row_header.Height = 20 * 20
    '        Dim cell_header As HSSFCell

    '        For j = 0 To datatable_temp.Columns.Count - 1
    '            cell_header = row_header.CreateCell(j)
    '            cell_header.SetCellValue(datatable_temp.Columns(j).Caption)
    '            cell_header.CellStyle = cellStyle
    '        Next


    '        font.FontHeightInPoints = 10
    '        'font.FontName = "宋体"
    '        font.Boldweight = FontBoldWeight.None
    '        font.IsBold = False
    '        cellStyle.SetFont(font)
    '        Dim row As HSSFRow
    '        Dim cell As HSSFCell
    '        Dim rowIndex As Integer = 0
    '        count_row = count_row + 1
    '        For i = 0 To datatable_temp.Rows.Count - 1
    '            row = sheet1.CreateRow(count_row + i + 2)
    '            row.Height = 20 * 20
    '            'Dim colIndex As Integer = 0
    '            For j = 0 To datatable_temp.Columns.Count - 1
    '                cell = row.CreateCell(j)
    '                If String.IsNullOrEmpty(datatable_temp.Rows(i)(j).ToString) = False Then
    '                    cell.SetCellValue(datatable_temp.Rows(i)(j))
    '                    'Else

    '                    '    cell.SetCellValue("djl")
    '                End If
    '                cell.CellStyle = cellStyle
    '            Next
    '            'While colIndex <= rowIndex
    '            '    cell = row.CreateCell(colIndex)
    '            '    cell.SetCellValue([String].Format("{0}*{1}={2}", rowIndex + 1, colIndex + 1, (rowIndex + 1) * (colIndex + 1)))
    '            '    System.Math.Max(System.Threading.Interlocked.Increment(colIndex), colIndex - 1)
    '            'End While
    '            'System.Math.Max(System.Threading.Interlocked.Increment(rowIndex), rowIndex - 1)
    '        Next

    '    Next

    '    'Dim file As New FileStream(Path.Combine(System.Windows.Forms.Application.StartupPath, workbookname & ".xls"), FileMode.Create)
    '    Dim file As New FileStream(Path.Combine("d:\", workbookname & ".xls"), FileMode.OpenOrCreate)
    '    wb.Write(file)

    '    file.Close()
    '    Return True
    'End Function
End Module
