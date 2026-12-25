Imports System.Data
Imports System.IO
Imports System.Text
Imports NPOI.SS.UserModel
Imports NPOI.XSSF.UserModel

''' <summary>
''' 隧洞工程量表导出：沿用旧程序四列结构（项目名称、单位、数量、备注），输出 .xlsx。
''' </summary>
Public Class TunnelExcelExporter

    Public Shared Function Export(dt As DataTable, filePath As String, sheetName As String) As Boolean
        If dt Is Nothing OrElse dt.Columns.Count = 0 Then Return False
        If String.IsNullOrWhiteSpace(filePath) Then Return False

        If File.Exists(filePath) Then
            Try
                Using fs As New FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
                End Using
            Catch ex As IOException
                Throw New IOException("目标文件被占用，请先关闭 Excel：" & filePath, ex)
            Catch ex As UnauthorizedAccessException
                Throw New UnauthorizedAccessException("目标文件只读或无写入权限：" & filePath, ex)
            End Try
        End If

        Dim workbook As IWorkbook = New XSSFWorkbook()
        Dim sheet As ISheet = workbook.CreateSheet(SanitizeSheetName(sheetName))

        Dim headerStyle As ICellStyle = workbook.CreateCellStyle()
        Dim headerFont As IFont = workbook.CreateFont()
        headerFont.IsBold = True
        headerFont.FontHeightInPoints = 12
        headerStyle.SetFont(headerFont)
        headerStyle.Alignment = HorizontalAlignment.Center
        headerStyle.VerticalAlignment = VerticalAlignment.Center
        SetBorder(headerStyle)

        Dim contentStyle As ICellStyle = workbook.CreateCellStyle()
        SetBorder(contentStyle)

        Dim headerRow As IRow = sheet.CreateRow(0)
        For col As Integer = 0 To dt.Columns.Count - 1
            Dim cell As ICell = headerRow.CreateCell(col)
            cell.SetCellValue(dt.Columns(col).ColumnName)
            cell.CellStyle = headerStyle
        Next

        For rowIndex As Integer = 0 To dt.Rows.Count - 1
            Dim dataRow As IRow = sheet.CreateRow(rowIndex + 1)
            dataRow.HeightInPoints = 25.0
            For col As Integer = 0 To dt.Columns.Count - 1
                Dim cell As ICell = dataRow.CreateCell(col)
                Dim value As Object = dt.Rows(rowIndex)(col)
                If TypeOf value Is Double Then
                    cell.SetCellValue(CDbl(value))
                ElseIf TypeOf value Is Decimal Then
                    cell.SetCellValue(CDbl(value))
                Else
                    cell.SetCellValue(value.ToString())
                End If
                cell.CellStyle = contentStyle
            Next
        Next

        AutoFitColumns(sheet)

        Dim folder As String = Path.GetDirectoryName(Path.GetFullPath(filePath))
        If Not Directory.Exists(folder) Then Directory.CreateDirectory(folder)

        Using fs As New FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None)
            workbook.Write(fs)
        End Using

        Return True
    End Function

    Private Shared Sub SetBorder(style As ICellStyle)
        style.BorderTop = BorderStyle.Thin
        style.BorderBottom = BorderStyle.Thin
        style.BorderLeft = BorderStyle.Thin
        style.BorderRight = BorderStyle.Thin
    End Sub

    Private Shared Function SanitizeSheetName(name As String) As String
        If String.IsNullOrWhiteSpace(name) Then Return "TunnelQuantities"
        Dim invalid As Char() = {"[", "]", ":", "*", "?", "/", "\", "'"}
        Dim sb As New StringBuilder(name.Trim())
        For Each c In invalid
            sb.Replace(c, "_"c)
        Next

        Dim result As String = sb.ToString()
        If result.Length > 31 Then result = result.Substring(0, 31)
        Return result
    End Function

    Private Shared Sub AutoFitColumns(sheet As ISheet)
        If sheet.PhysicalNumberOfRows = 0 Then Return
        Dim row0 As IRow = sheet.GetRow(0)
        If row0 Is Nothing Then Return
        Dim colCount As Integer = row0.LastCellNum

        For col As Integer = 0 To colCount - 1
            Dim maxLength As Double = 8.0
            For rowIndex As Integer = 0 To sheet.LastRowNum
                Dim row As IRow = sheet.GetRow(rowIndex)
                If row Is Nothing Then Continue For
                Dim cell As ICell = row.GetCell(col)
                If cell Is Nothing OrElse cell.CellType = CellType.Blank Then Continue For
                maxLength = Math.Max(maxLength, DisplayLength(cell.ToString()))
            Next
            sheet.SetColumnWidth(col, CInt(Math.Min(maxLength + 2.0, 60.0) * 256.0))
        Next
    End Sub

    Private Shared Function DisplayLength(text As String) As Double
        If String.IsNullOrEmpty(text) Then Return 0.0
        Dim length As Double = 0.0
        For Each c As Char In text
            If AscW(c) > &HFF Then
                length += 2.0
            Else
                length += 1.0
            End If
        Next
        Return length
    End Function
End Class
