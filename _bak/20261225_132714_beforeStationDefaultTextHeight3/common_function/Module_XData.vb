Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.DatabaseServices

''' <summary>
''' 实体 XData 读写通用助手：RegApp 注册、写入、按前缀/序号解析，供锚杆、桩等模块复用。
''' </summary>
Public Module XDataHelper

    ''' <summary>确保 RegApp 已注册，返回其 ObjectId。</summary>
    Public Function EnsureRegApp(db As Database, tr As Transaction, appName As String) As ObjectId
        Dim rt As RegAppTable = tr.GetObject(db.RegAppTableId, OpenMode.ForRead)
        If rt.Has(appName) Then Return rt(appName)
        rt.UpgradeOpen()
        Dim rec As New RegAppTableRecord()
        rec.Name = appName
        rt.Add(rec)
        tr.AddNewlyCreatedDBObject(rec, True)
        Return rt(appName)
    End Function

    ''' <summary>写入实体 XData；vals 为业务字段（不含 1001 应用名），助手自动补应用名头。</summary>
    Public Sub Write(ent As DBObject, appName As String, vals As TypedValue())
        Dim all As New List(Of TypedValue) From {
            New TypedValue(DxfCode.ExtendedDataRegAppName, appName)}
        all.AddRange(vals)
        ent.XData = New ResultBuffer(all.ToArray())
    End Sub

    ''' <summary>读取实体指定应用的 XData；无则返回 Nothing。</summary>
    Public Function Read(ent As DBObject, appName As String) As ResultBuffer
        Return ent.GetXDataForApplication(appName)
    End Function

    ''' <summary>读某应用的业务字段（已去掉 1001 应用名，位置即业务字段顺序）；没有该应用返回 Nothing。</summary>
    Public Function Values(ent As DBObject, appName As String) As List(Of TypedValue)
        Dim rb As ResultBuffer = Read(ent, appName)
        If rb Is Nothing Then Return Nothing
        Dim vals As New List(Of TypedValue)()
        For Each tv As TypedValue In rb
            If tv.TypeCode <> DxfCode.ExtendedDataRegAppName Then vals.Add(tv)
        Next
        rb.Dispose()
        Return vals
    End Function

    ''' <summary>取带前缀的字符串字段（如 N=xxx），无前缀匹配返回空串。</summary>
    Public Function GetString(rb As ResultBuffer, prefix As String) As String
        If rb Is Nothing Then Return ""
        For Each tv As TypedValue In rb
            If tv.TypeCode = DxfCode.ExtendedDataAsciiString Then
                Dim s As String = CStr(tv.Value)
                If s.StartsWith(prefix) Then Return s.Substring(prefix.Length)
            End If
        Next
        Return ""
    End Function

    ''' <summary>按出现序号取实数值（1 起）；越界返回 0。</summary>
    Public Function GetReal(rb As ResultBuffer, ordinal As Integer) As Double
        If rb Is Nothing Then Return 0.0
        Dim n As Integer = 0
        For Each tv As TypedValue In rb
            If tv.TypeCode = DxfCode.ExtendedDataReal Then
                n += 1
                If n = ordinal Then Return CDbl(tv.Value)
            End If
        Next
        Return 0.0
    End Function

    ''' <summary>取 16 位整数字段；无则返回默认值。</summary>
    Public Function GetInt16(rb As ResultBuffer, def As Integer) As Integer
        If rb Is Nothing Then Return def
        For Each tv As TypedValue In rb
            If tv.TypeCode = DxfCode.ExtendedDataInteger16 Then Return CInt(tv.Value)
        Next
        Return def
    End Function
End Module
