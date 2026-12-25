Imports System.Collections
Imports System.Collections.Generic
Imports System.IO
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 图框 XData（应用名 HW_TK）字段读写与共用判断：TYPE/MODEL/NAME/NO/PRINTNO/STYLE/ORIENT（打印序号键兼容旧 SEQ）。
''' STYLE=黑白（默认）或彩色；ORIENT=横向（默认）或纵向，用于一键打印 PDF 选择纸张与内容方向。
''' </summary>
Public Module FrameHelper

    Public Const App As String = "HW_TK"
    Public Const TypeFrame As String = "图框"
    Public Const StyleBlack As String = "黑白"
    Public Const StyleColor As String = "彩色"
    Public Const BlackCtb As String = "HW_黑白打印样式.ctb"
    Public Const OrientLandscape As String = "横向"
    Public Const OrientPortrait As String = "纵向"
    Public ReadOnly Models As String() = {"A3", "A2", "A1", "A0"}
    Public ReadOnly Orientations As String() = {OrientLandscape, OrientPortrait}

    ''' <summary>图框 XData 持久化数据。</summary>
    Public Class FrameData
        Public Property Model As String = ""
        Public Property Name As String = ""
        Public Property No As String = ""
        Public Property Seq As String = ""
        Public Property Style As String = StyleBlack
        Public Property Orientation As String = OrientLandscape
    End Class

    ''' <summary>读取图框 XData；非图框（未闭合由调用方判断）或型号为空返回 Nothing。</summary>
    Public Function ReadFrame(ent As Entity) As FrameData
        Dim rb As ResultBuffer = XDataHelper.Read(ent, App)
        If rb Is Nothing Then Return Nothing
        Dim fType As String = XDataHelper.GetString(rb, "TYPE=")
        Dim model As String = XDataHelper.GetString(rb, "MODEL=")
        If fType <> TypeFrame OrElse model = "" Then
            rb.Dispose()
            Return Nothing
        End If
        Dim printNo As String = XDataHelper.GetString(rb, "PRINTNO=")
        If printNo = "" Then printNo = XDataHelper.GetString(rb, "SEQ=")
        Dim d As New FrameData With {
            .Model = model,
            .Name = XDataHelper.GetString(rb, "NAME="),
            .No = XDataHelper.GetString(rb, "NO="),
            .Seq = printNo,
            .Style = XDataHelper.GetString(rb, "STYLE="),
            .Orientation = XDataHelper.GetString(rb, "ORIENT=")}
        rb.Dispose()
        If d.Style <> StyleColor Then d.Style = StyleBlack
        If d.Orientation <> OrientPortrait Then d.Orientation = OrientLandscape
        Return d
    End Function

    ''' <summary>按当前字段整体回写图框 XData。</summary>
    Public Sub WriteFrame(ent As DBObject, d As FrameData)
        Dim vals() As TypedValue = {
            New TypedValue(DxfCode.ExtendedDataAsciiString, "TYPE=" & TypeFrame),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "MODEL=" & d.Model),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "NAME=" & d.Name),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "NO=" & d.No),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "PRINTNO=" & d.Seq),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "STYLE=" & d.Style),
            New TypedValue(DxfCode.ExtendedDataAsciiString, "ORIENT=" & d.Orientation)}
        XDataHelper.Write(ent, App, vals)
    End Sub

    ''' <summary>查找与给定 DWG 路径或文件名匹配的已打开文档；未打开返回 Nothing。</summary>
    Public Function FindOpenDocument(path As String) As Document
        Dim fullPath As String = path
        Try
            fullPath = IO.Path.GetFullPath(path)
        Catch
        End Try
        Dim fn As String = IO.Path.GetFileName(path)
        For Each obj As Object In ZwApp.DocumentManager
            Dim d As Document = TryCast(obj, Document)
            If d Is Nothing OrElse String.IsNullOrEmpty(d.Name) Then Continue For
            Try
                If String.Equals(d.Name, path, StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(d.Name, fullPath, StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(IO.Path.GetFileName(d.Name), fn, StringComparison.OrdinalIgnoreCase) Then
                    Return d
                End If
            Catch
            End Try
        Next
        Return Nothing
    End Function

    ''' <summary>判断已打开图纸是否为只读：优先文档只读标记，再查文件只读属性。</summary>
    Public Function IsReadOnlyDwg(doc As Document, path As String) As Boolean
        Try
            Dim pi = GetType(Document).GetProperty("IsReadOnly")
            If pi IsNot Nothing Then
                Dim v As Object = pi.GetValue(doc, Nothing)
                If TypeOf v Is Boolean AndAlso CBool(v) Then Return True
            End If
        Catch
        End Try
        Try
            If IO.File.Exists(path) Then
                Return (IO.File.GetAttributes(path) And FileAttributes.ReadOnly) = FileAttributes.ReadOnly
            End If
        Catch
        End Try
        Return False
    End Function

    ''' <summary>布局排序：模型空间优先，其余按 TabOrder 递增。</summary>
    Public Function SortedLayouts(db As Database, tr As Transaction) As List(Of Layout)
        Dim res As New List(Of Layout)()
        Dim ld As DBDictionary = DirectCast(tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead), DBDictionary)
        For Each e As DictionaryEntry In ld
            Dim lay As Layout = TryCast(tr.GetObject(DirectCast(e.Value, ObjectId), OpenMode.ForRead), Layout)
            If lay IsNot Nothing Then res.Add(lay)
        Next
        res.Sort(Function(a, b) If(a.ModelType <> b.ModelType, If(a.ModelType, -1, 1), a.TabOrder.CompareTo(b.TabOrder)))
        Return res
    End Function

    ''' <summary>判断多段线是否首尾闭合（闭合标志，或末点与首点重合均可）。</summary>
    Public Function IsClosedFrame(tr As Transaction, ent As Entity) As Boolean
        Const tol As Double = 1.0E-6
        Dim lw As Polyline = TryCast(ent, Polyline)
        If lw IsNot Nothing Then
            If lw.Closed Then Return True
            If lw.NumberOfVertices < 2 Then Return False
            Return SameEnds(lw.GetPoint3dAt(0), lw.GetPoint3dAt(lw.NumberOfVertices - 1), tol)
        End If

        Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
        If p3 IsNot Nothing Then
            If p3.Closed Then Return True
            Dim vids As New List(Of ObjectId)(p3)
            If vids.Count < 2 Then Return False
            Dim f As PolylineVertex3d = CType(tr.GetObject(vids(0), OpenMode.ForRead), PolylineVertex3d)
            Dim l As PolylineVertex3d = CType(tr.GetObject(vids(vids.Count - 1), OpenMode.ForRead), PolylineVertex3d)
            Return SameEnds(f.Position, l.Position, tol)
        End If
        Return False
    End Function

    Private Function SameEnds(a As Point3d, b As Point3d, tol As Double) As Boolean
        Return Math.Abs(a.X - b.X) <= tol AndAlso Math.Abs(a.Y - b.Y) <= tol
    End Function
End Module
