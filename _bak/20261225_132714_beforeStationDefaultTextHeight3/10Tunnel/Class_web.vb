Imports System.Diagnostics
Imports System.IO
Imports System.Net
Imports System.Net.Sockets
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Threading

''' <summary>
''' 保存完成事件参数。
''' </summary>
Public Class JsonSavedEventArgs
    Inherits EventArgs

    Public Sub New(filePath As String, bytesWritten As Integer, savedTime As DateTime)
        Me.FilePath = filePath
        Me.BytesWritten = bytesWritten
        Me.SavedTime = savedTime
    End Sub

    Public ReadOnly Property FilePath As String
    Public ReadOnly Property BytesWritten As Integer
    Public ReadOnly Property SavedTime As DateTime

End Class

''' <summary>
''' JSON 网页编辑器（无界面，纯类，可直接放入现有项目）。
'''
''' 用法：
''' <code>
''' Using editor As New JsonWebEditor("C:\路径\xxx.json")
'''     AddHandler editor.Saved, Sub(s, e) Console.WriteLine("已保存 " &amp; e.FilePath)
'''     editor.Open()          ' 启动本地服务 + 用默认浏览器打开编辑页
'''     Console.ReadLine()     ' 进程需保持存活；Dispose 后网页失效
''' End Using
''' </code>
'''
''' JSON 文件支持 JSONC 注释。行尾注释可用 | 分成三段来约束输入：
'''   "width": 2, // 列名|double:0.1~20|这里写较长的注释说明
'''   "type": 1,  // 超前支护类型|enum:0=无,1=超前小导管,2=超前锚杆|说明文字
''' 类型支持：double、int、string、bool、enum:值1=说明,值2=说明…
''' 数值范围写法：double:最小~最大（单边如 int:0~ 或 double:~20）。
''' 不写类型时按当前值自动推断（数字→数字框、带引号→文本框）。
''' </summary>
Public Class JsonWebEditor
    Implements IDisposable

    ''' <summary>浏览器里点保存、文件写回成功后触发（在工作线程上触发）。</summary>
    Public Event Saved As EventHandler(Of JsonSavedEventArgs)

    Private ReadOnly jsonPathValue As String
    Private listener As TcpListener
    Private portValue As Integer
    Private htmlCache As Byte() = New Byte() {}
    Private hasBom As Boolean
    Private fileEncoding As Encoding = Encoding.UTF8
    Private ReadOnly syncRoot As New Object()
    Private disposedValue As Boolean = False

    Public Sub New(jsonPath As String)
        If String.IsNullOrWhiteSpace(jsonPath) Then Throw New ArgumentNullException(NameOf(jsonPath))
        If Not File.Exists(jsonPath) Then Throw New FileNotFoundException("找不到 JSON 文件：", jsonPath)
        jsonPathValue = Path.GetFullPath(jsonPath)
    End Sub

    ''' <summary>要编辑的 JSON 文件完整路径。</summary>
    Public ReadOnly Property JsonPath As String
        Get
            Return jsonPathValue
        End Get
    End Property

    ''' <summary>实际使用的本地端口（Open 之后有效）。</summary>
    Public ReadOnly Property Port As Integer
        Get
            Return portValue
        End Get
    End Property

    ''' <summary>编辑页地址（Open 之后有效，浏览器可手动访问）。</summary>
    Public ReadOnly Property Url As String
        Get
            Return "http://localhost:" & portValue.ToString() & "/"
        End Get
    End Property

    ''' <summary>
    ''' 启动本地 HTTP 服务，并用系统默认浏览器打开编辑页面。
    ''' </summary>
    Public Sub Open()
        BuildCache()
        EnsureServerStarted()
        Try
            Process.Start(New ProcessStartInfo(Url) With {.UseShellExecute = True})
        Catch ex As Exception
            Throw New Exception("无法调用默认浏览器（" & ex.Message & "），请手动访问：" & Url, ex)
        End Try
    End Sub

    ''' <summary>只启动服务不打开浏览器（返回页面地址）。</summary>
    Public Function Start() As String
        BuildCache()
        EnsureServerStarted()
        Return Url
    End Function

    ''' <summary>立即根据磁盘上的最新文件重新生成页面（浏览器刷新即可看到）。</summary>
    Public Sub Refresh()
        BuildCache()
    End Sub

    '==================== 文件读取 / 编码识别 ====================

    ''' <summary>读取文件并生成页面，结果缓存到 htmlCache。调用方需持有 syncRoot。</summary>
    Private Sub BuildCache()
        SyncLock syncRoot
            Dim raw As String = ReadTextSmart(jsonPathValue)
            Dim html As String = BuildHtml(raw, jsonPathValue)
            htmlCache = Encoding.UTF8.GetBytes(html)
        End SyncLock
    End Sub

    ''' <summary>读取文件：检测 UTF-8 BOM；严格校验 UTF-8，非法则按 GB18030 处理。</summary>
    Private Function ReadTextSmart(path As String) As String
        Dim bytes As Byte() = File.ReadAllBytes(path)
        hasBom = bytes.Length >= 3 AndAlso bytes(0) = &HEF AndAlso bytes(1) = &HBB AndAlso bytes(2) = &HBF
        Dim offset As Integer = If(hasBom, 3, 0)
        fileEncoding = Encoding.UTF8
        Dim strictUtf8 As New UTF8Encoding(False, True)
        Try
            Return strictUtf8.GetString(bytes, offset, bytes.Length - offset)
        Catch
            Try
                Dim gb As Encoding = Encoding.GetEncoding("GB18030")
                fileEncoding = gb
                hasBom = False
                Return gb.GetString(bytes, offset, bytes.Length - offset)
            Catch
                fileEncoding = Encoding.UTF8
                Return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset)
            End Try
        End Try
    End Function

    '==================== 本地 HTTP 服务 ====================

    Private Sub EnsureServerStarted()
        If listener IsNot Nothing Then Return
        Dim started As Boolean = False
        Dim firstException As Exception = Nothing
        ' 从 58123 起尝试 100 个端口，避免端口被占用
        For p As Integer = 58123 To 58223
            Try
                Dim l As New TcpListener(IPAddress.Loopback, p)
                l.Start()
                listener = l
                portValue = p
                started = True
                Exit For
            Catch ex As Exception
                If firstException Is Nothing Then firstException = ex
            End Try
        Next
        If Not started Then Throw New Exception("无法启动本地服务（58123-58223 端口都被占用）", firstException)
        Dim t As New Thread(AddressOf AcceptLoop) With {.IsBackground = True}
        t.Start()
    End Sub

    Private Sub AcceptLoop()
        While True
            Dim client As TcpClient = Nothing
            Try
                client = listener.AcceptTcpClient()
            Catch
                Exit While
            End Try
            ThreadPool.QueueUserWorkItem(AddressOf HandleClient, client)
        End While
    End Sub

    Private Sub HandleClient(state As Object)
        Dim client As TcpClient = DirectCast(state, TcpClient)
        Try
            client.ReceiveTimeout = 15000
            client.SendTimeout = 15000
            Using ns As NetworkStream = client.GetStream()
                Dim ms As New MemoryStream()
                Dim buf(8191) As Byte
                Dim headerEnd As Integer = -1
                ' 读到完整的 HTTP 头（\r\n\r\n）
                While headerEnd < 0
                    Dim n As Integer = ns.Read(buf, 0, buf.Length)
                    If n <= 0 Then Return
                    ms.Write(buf, 0, n)
                    headerEnd = FindHeaderEnd(ms.GetBuffer(), CInt(ms.Length))
                End While

                Dim headerText As String = Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd)
                Dim eol As Integer = headerText.IndexOf(vbCrLf, StringComparison.Ordinal)
                If eol < 0 Then Return
                Dim requestLine As String = headerText.Substring(0, eol)
                Dim seg As String() = requestLine.Split(" "c)
                Dim method As String = If(seg.Length > 0, seg(0), "")
                Dim rawUrl As String = If(seg.Length > 1, seg(1), "")

                Dim contentLength As Integer = 0
                For Each hline As String In headerText.Split(New String() {vbCrLf}, StringSplitOptions.RemoveEmptyEntries)
                    If hline.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) Then
                        Integer.TryParse(hline.Substring("Content-Length:".Length).Trim(), contentLength)
                    End If
                Next

                ' 继续读 body
                Dim bodyStart As Integer = headerEnd + 4
                While CInt(ms.Length) < bodyStart + contentLength
                    Dim n As Integer = ns.Read(buf, 0, buf.Length)
                    If n <= 0 Then Exit While
                    ms.Write(buf, 0, n)
                End While

                Dim bodyLen As Integer = CInt(ms.Length) - bodyStart
                Dim body As Byte()
                If bodyLen > 0 Then
                    body = New Byte(bodyLen - 1) {}
                    Array.Copy(ms.GetBuffer(), bodyStart, body, 0, bodyLen)
                Else
                    body = New Byte() {}
                End If

                If method = "POST" AndAlso rawUrl = "/save" Then
                    If contentLength > 10 * 1024 * 1024 Then
                        SendResponse(ns, 413, "application/json; charset=utf-8",
                                     Encoding.UTF8.GetBytes("{""ok"":false,""msg"":""数据过大""}"))
                    Else
                        Dim resp As Byte() = SaveBody(body)
                        SendResponse(ns, 200, "application/json; charset=utf-8", resp)
                    End If
                ElseIf method = "GET" AndAlso (rawUrl = "/" OrElse rawUrl = "/index.html") Then
                    ' 每次访问都按磁盘最新文件重新生成，保证外部修改后刷新即可见
                    BuildCache()
                    Dim page As Byte()
                    SyncLock syncRoot
                        page = htmlCache
                    End SyncLock
                    SendResponse(ns, 200, "text/html; charset=utf-8", page)
                Else
                    SendResponse(ns, 404, "application/json; charset=utf-8",
                                 Encoding.UTF8.GetBytes("{""ok"":false,""msg"":""not found""}"))
                End If
            End Using
        Catch
        Finally
            Try
                client.Close()
            Catch
            End Try
        End Try
    End Sub

    Private Function FindHeaderEnd(buf As Byte(), len As Integer) As Integer
        For i As Integer = 0 To len - 4
            If buf(i) = 13 AndAlso buf(i + 1) = 10 AndAlso buf(i + 2) = 13 AndAlso buf(i + 3) = 10 Then
                Return i
            End If
        Next
        Return -1
    End Function

    Private Sub SendResponse(ns As NetworkStream, code As Integer, contentType As String, body As Byte())
        Dim reason As String
        Select Case code
            Case 200 : reason = "OK"
            Case 404 : reason = "Not Found"
            Case 413 : reason = "Payload Too Large"
            Case Else : reason = "Error"
        End Select
        Dim head As String =
            "HTTP/1.1 " & code.ToString() & " " & reason & vbCrLf &
            "Content-Type: " & contentType & vbCrLf &
            "Content-Length: " & body.Length.ToString() & vbCrLf &
            "Cache-Control: no-store" & vbCrLf &
            "Connection: close" & vbCrLf & vbCrLf
        Dim headBytes As Byte() = Encoding.ASCII.GetBytes(head)
        ns.Write(headBytes, 0, headBytes.Length)
        ns.Write(body, 0, body.Length)
        ns.Flush()
    End Sub

    ''' <summary>把浏览器提交的内容写回磁盘（保留 BOM / 原编码），并触发 Saved 事件。</summary>
    Private Function SaveBody(body As Byte()) As Byte()
        Dim ok As Boolean = True
        Dim detail As String
        Try
            SyncLock syncRoot
                Using fs As New FileStream(jsonPathValue, FileMode.Create, FileAccess.Write)
                    If fileEncoding.CodePage = 65001 Then
                        If hasBom Then fs.Write(New Byte() {&HEF, &HBB, &HBF}, 0, 3)
                        fs.Write(body, 0, body.Length)
                    Else
                        ' 原文件为 GB18030 等编码：浏览器发来的是 UTF-8，需转码
                        Dim text As String = Encoding.UTF8.GetString(body)
                        Dim b2 As Byte() = fileEncoding.GetBytes(text)
                        fs.Write(b2, 0, b2.Length)
                    End If
                End Using
            End SyncLock
            detail = Now.ToString("yyyy-MM-dd HH:mm:ss") & " 已保存 " & body.Length.ToString() & " 字节 → " & jsonPathValue
            RaiseEvent Saved(Me, New JsonSavedEventArgs(jsonPathValue, body.Length, Now))
        Catch ex As Exception
            ok = False
            detail = "写入失败：" & ex.Message
        End Try
        Dim json As String = "{""ok"":" & If(ok, "true", "false") & ",""msg"":""" & JsonEsc(detail) & """}"
        Return Encoding.UTF8.GetBytes(json)
    End Function

    '==================== 生成 HTML ====================

    Private Class RowSpec
        Public Kind As String = "text"      ' number / int / string / bool / enum / text
        Public MinValue As String = Nothing
        Public MaxValue As String = Nothing
        Public Options As New List(Of String())  ' 每项：value / label
    End Class

    Private Function BuildHtml(raw As String, filePath As String) As String
        Dim isCrlf As Boolean = raw.Contains(vbCrLf)
        Dim nl As String = If(isCrlf, vbCrLf, vbLf)
        Dim lines As String() = If(isCrlf,
            raw.Split(New String() {vbCrLf}, StringSplitOptions.None),
            raw.Split(New String() {vbLf}, StringSplitOptions.None))

        ' 匹配 "key": value, // comment
        ' pre = 缩进 + "key": ；val = 值；post = 逗号 + 注释（原样保留）
        Dim rxRow As New Regex("(?<pre>\s*""(?<key>[^""]+)""\s*:\s*)(?<val>.+?)(?<post>,?\s*(//.*)?)$")
        ' 类型标记：double / int / string / bool / enum（可带 :参数）
        Dim rxSpec As New Regex("^(?<kind>double|int|integer|string|bool|boolean|enum)\s*(:\s*(?<arg>.*))?$", RegexOptions.IgnoreCase)
        Dim rxNum As New Regex("^-?\d+(\.\d+)?$")

        Dim rowsJs As New StringBuilder()
        Dim body As New StringBuilder()
        Dim rowId As Integer = 0

        body.AppendLine("<div class=""thead""><span>列名</span><span>参数名</span><span>参数</span><span>注释</span></div>")

        For i As Integer = 0 To lines.Length - 1
            Dim line As String = lines(i)
            Dim m As Match = rxRow.Match(line)
            If m.Success Then
                Dim pre As String = m.Groups("pre").Value
                Dim key As String = m.Groups("key").Value
                Dim val As String = m.Groups("val").Value.Trim()
                Dim post As String = m.Groups("post").Value

                ' ---- 解析注释：列名 | 类型标记 | 注释 ----
                Dim commentAll As String = ""
                Dim cm As Match = Regex.Match(post, "//.*")
                If cm.Success Then commentAll = cm.Value.Substring(2).Trim()

                Dim displayName As String = key
                Dim noteText As String = ""
                Dim spec As New RowSpec()

                If commentAll <> "" Then
                    Dim segments As String() = commentAll.Split("|"c)
                    Dim specIdx As Integer = -1
                    For k As Integer = 0 To segments.Length - 1
                        If rxSpec.IsMatch(segments(k).Trim()) Then
                            specIdx = k
                            Exit For
                        End If
                    Next
                    If specIdx >= 0 Then
                        ParseSpec(segments(specIdx).Trim(), spec)
                        ' 类型标记之前的第一段（若有）作为列名
                        If specIdx > 0 AndAlso segments(0).Trim() <> "" Then displayName = segments(0).Trim()
                        ' 类型标记之后的所有段拼为注释
                        Dim restCount As Integer = segments.Length - specIdx - 1
                        If restCount > 0 Then
                            Dim rest(restCount - 1) As String
                            Array.Copy(segments, specIdx + 1, rest, 0, restCount)
                            For k As Integer = 0 To restCount - 1
                                rest(k) = rest(k).Trim()
                            Next
                            noteText = String.Join(" | ", rest).Trim()
                        End If
                    Else
                        ' 没有 | 也没有类型标记：整段当列名
                        displayName = commentAll
                    End If
                End If

                ' ---- 无标记时按当前值推断类型 ----
                If commentAll = "" OrElse Not HasSpec(commentAll, rxSpec) Then
                    If val.StartsWith("""", StringComparison.Ordinal) AndAlso
                       val.EndsWith("""", StringComparison.Ordinal) AndAlso val.Length >= 2 Then
                        spec.Kind = "string"
                    ElseIf rxNum.IsMatch(val) Then
                        spec.Kind = "number"
                    ElseIf val = "true" OrElse val = "false" Then
                        spec.Kind = "bool"
                    Else
                        spec.Kind = "text"
                    End If
                End If

                ' ---- 渲染参数控件 ----
                Dim ctl As String
                Dim inner As String = If(spec.Kind = "string", val.Trim(""""c), val)
                Select Case spec.Kind
                    Case "number", "int"
                        Dim attrs As String = " step=""" & If(spec.Kind = "int", "1", "any") & """"
                        If spec.MinValue IsNot Nothing Then attrs &= " min=""" & HtmlEsc(spec.MinValue) & """"
                        If spec.MaxValue IsNot Nothing Then attrs &= " max=""" & HtmlEsc(spec.MaxValue) & """"
                        ctl = "<input id=""f" & rowId.ToString() & """ data-row=""" & rowId.ToString() &
                              """ type=""number""" & attrs & " value=""" & HtmlEsc(val) & """>"
                    Case "bool"
                        If val = "true" OrElse val = "false" Then
                            ctl = "<input id=""f" & rowId.ToString() & """ data-row=""" & rowId.ToString() &
                                  """ type=""checkbox""" & If(val = "true", " checked", "") & ">"
                        Else
                            ctl = "<input id=""f" & rowId.ToString() & """ data-row=""" & rowId.ToString() &
                                  """ type=""text"" value=""" & HtmlEsc(val) & """>"
                        End If
                    Case "enum"
                        ctl = "<select id=""f" & rowId.ToString() & """ data-row=""" & rowId.ToString() & """>"
                        Dim found As Boolean = False
                        For Each opt As String() In spec.Options
                            Dim selected As String = If(opt(0) = val, " selected", "")
                            If opt(0) = val Then found = True
                            ctl &= "<option value=""" & HtmlEsc(opt(0)) & """" & selected & ">" &
                                   HtmlEsc(If(opt(1) <> "", opt(1) & "（" & opt(0) & "）", opt(0))) & "</option>"
                        Next
                        If Not found Then
                            ctl &= "<option value=""" & HtmlEsc(val) & """ selected>" & HtmlEsc(val) & "（当前值）</option>"
                        End If
                        ctl &= "</select>"
                    Case Else ' string / text
                        ctl = "<input id=""f" & rowId.ToString() & """ data-row=""" & rowId.ToString() &
                              """ type=""text"" value=""" & HtmlEsc(inner) & """>"
                End Select

                body.AppendLine("<div class=""row"">")
                body.Append("  <span class=""name"">").Append(HtmlEsc(displayName)).AppendLine("</span>")
                body.Append("  <span class=""key"">").Append(HtmlEsc(key)).AppendLine("</span>")
                body.Append("  <div class=""ctl"">").Append(ctl).AppendLine("</div>")
                body.Append("  <span class=""note"">").Append(HtmlEsc(noteText)).AppendLine("</span>")
                body.AppendLine("</div>")

                ' ---- JS 行数据 ----
                Dim minJs As String = If(Not String.IsNullOrEmpty(spec.MinValue) AndAlso rxNum.IsMatch(spec.MinValue), spec.MinValue, "null")
                Dim maxJs As String = If(Not String.IsNullOrEmpty(spec.MaxValue) AndAlso rxNum.IsMatch(spec.MaxValue), spec.MaxValue, "null")
                rowsJs.Append("{""id"":").Append(rowId.ToString()).Append(",")
                rowsJs.Append("""line"":").Append(i.ToString()).Append(",")
                rowsJs.Append("""pre"":""").Append(JsEsc(pre)).Append(""",")
                rowsJs.Append("""post"":""").Append(JsEsc(post)).Append(""",")
                rowsJs.Append("""kind"":""").Append(spec.Kind).Append(""",")
                rowsJs.Append("""min"":").Append(minJs).Append(",")
                rowsJs.Append("""max"":").Append(maxJs).Append(",")
                rowsJs.Append("""key"":""").Append(JsEsc(key)).Append("""},")
                rowId += 1
            ElseIf line.TrimStart().StartsWith("//", StringComparison.Ordinal) Then
                Dim title As String = line.Trim().Substring(2).Trim()
                If title <> "" Then body.AppendLine("<h3>" & HtmlEsc(title) & "</h3>")
            End If
        Next

        If rowId = 0 Then
            Throw New Exception("文件中没有找到可编辑的 ""字段名: 值"" 行（不是预期的 JSONC 格式）")
        End If

        Dim rawJs As New StringBuilder()
        For i As Integer = 0 To lines.Length - 1
            If i > 0 Then rawJs.Append(",")
            rawJs.Append("""").Append(JsEsc(lines(i))).Append("""")
        Next

        Dim html As New StringBuilder()
        html.AppendLine("<!DOCTYPE html>")
        html.AppendLine("<html lang=""zh-CN"">")
        html.AppendLine("<head>")
        html.AppendLine("<meta charset=""utf-8"">")
        html.AppendLine("<meta name=""viewport"" content=""width=device-width, initial-scale=1"">")
        html.AppendLine("<title>JSON 参数编辑 — " & HtmlEsc(Path.GetFileName(filePath)) & "</title>")
        html.AppendLine("<style>")
        html.AppendLine("*{box-sizing:border-box}")
        html.AppendLine("body{font-family:'Microsoft YaHei',system-ui,sans-serif;margin:0;background:#f5f6f8;color:#222}")
        html.AppendLine("header{position:sticky;top:0;background:#fff;border-bottom:1px solid #e2e5ea;padding:10px 20px;display:flex;align-items:center;gap:14px;z-index:10}")
        html.AppendLine("header .t{font-size:16px;font-weight:600;white-space:nowrap}")
        html.AppendLine("header .p{color:#888;font-size:12px;flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}")
        html.AppendLine("#saveBtn{background:#2563eb;color:#fff;border:0;border-radius:6px;padding:8px 18px;font-size:14px;cursor:pointer;white-space:nowrap}")
        html.AppendLine("#saveBtn:hover{background:#1d4ed8}")
        html.AppendLine("#saveBtn:disabled{background:#93c5fd;cursor:default}")
        html.AppendLine("#status{font-size:13px;color:#666;white-space:nowrap}")
        html.AppendLine("main{max-width:1180px;margin:16px auto 60px;padding:0 16px}")
        html.AppendLine("h3{font-size:14px;color:#374151;border-left:4px solid #2563eb;padding-left:8px;margin:24px 0 6px}")
        html.AppendLine(".thead,.row{display:grid;grid-template-columns:180px 160px 350px 1fr;gap:10px;align-items:center}") '列宽
        html.AppendLine(".thead{font-size:12px;color:#6b7280;padding:2px 12px}")
        html.AppendLine(".row{background:#fff;border:1px solid #e5e7eb;border-radius:6px;padding:8px 12px;margin:4px 0}")
        html.AppendLine(".row:hover{border-color:#c5d5f0}")
        html.AppendLine(".name{font-size:13px}")
        html.AppendLine(".key{font-family:Consolas,monospace;font-size:12px;color:#9ca3af;word-break:break-all}")
        html.AppendLine(".ctl input,.ctl select{font:inherit;padding:6px 8px;border:1px solid #d1d5db;border-radius:4px;width:100%}")
        html.AppendLine(".ctl input[type=checkbox]{width:auto;transform:scale(1.3);margin:4px}")
        html.AppendLine(".ctl input:focus,.ctl select:focus{outline:2px solid #93c5fd;border-color:#2563eb}")
        html.AppendLine(".note{font-size:12px;color:#6b7280;word-break:break-all}")
        html.AppendLine("</style>")
        html.AppendLine("</head>")
        html.AppendLine("<body>")
        html.AppendLine("<header>")
        'html.AppendLine("<span class=""t"">JSON 隧道参数编辑</span>")
        html.AppendLine("<span class=""t"">JSON 隧道参数编辑 - " & HtmlEsc(Path.GetFileNameWithoutExtension(filePath)) & "</span>")
        html.AppendLine("<span class=""p"">" & HtmlEsc(filePath) & "</span>")
        html.AppendLine("<button id=""saveBtn"">保存到 JSON 文件</button>")
        html.AppendLine("<span id=""status""></span>")
        html.AppendLine("</header>")
        html.AppendLine("<main>")
        html.Append(body.ToString())
        html.AppendLine("</main>")
        html.AppendLine("<script>")
        html.AppendLine("const ROWS=[" & rowsJs.ToString().TrimEnd(","c) & "];")
        html.AppendLine("const RAW=[" & rawJs.ToString() & "];")
        html.AppendLine("const NL=""" & If(isCrlf, "\r\n", "\n") & """;")
        html.AppendLine("let dirty=false;")
        html.AppendLine("function setStatus(text,kind){var s=document.getElementById('status');s.textContent=text;s.style.color=kind==='ok'?'#15803d':(kind==='err'?'#b91c1c':'#666');}")
        html.AppendLine("function fail(el,key,msg){setStatus('字段「'+key+'」'+msg,'err');el.focus();return true;}")
        html.AppendLine("document.querySelectorAll('input[data-row],select[data-row]').forEach(function(el){")
        html.AppendLine("  var h=function(){if(!dirty){dirty=true;document.body.classList.add('dirty');setStatus('有未保存的修改…','');}};")
        html.AppendLine("  el.addEventListener('input',h);el.addEventListener('change',h);")
        html.AppendLine("});")
        html.AppendLine("document.getElementById('saveBtn').addEventListener('click',doSave);")
        html.AppendLine("async function doSave(){")
        html.AppendLine("  var lines=RAW.slice();")
        html.AppendLine("  for(var i=0;i<ROWS.length;i++){")
        html.AppendLine("    var r=ROWS[i];")
        html.AppendLine("    var el=document.getElementById('f'+r.id);")
        html.AppendLine("    var v;")
        html.AppendLine("    if(r.kind==='bool'){v=el.checked?'true':'false';}")
        html.AppendLine("    else if(r.kind==='enum'){v=el.value;}")
        html.AppendLine("    else if(r.kind==='string'||r.kind==='text'){v=JSON.stringify(el.value);}")
        html.AppendLine("    else{")
        html.AppendLine("      v=el.value.trim();")
        html.AppendLine("      if(v===''){if(fail(el,r.key,'不能为空'))return;}")
        html.AppendLine("      else if(!/^-?\d+(\.\d+)?$/.test(v)){if(fail(el,r.key,'必须是数字'))return;}")
        html.AppendLine("      else if(r.kind==='int'&&!/^-?\d+$/.test(v)){if(fail(el,r.key,'必须是整数'))return;}")
        html.AppendLine("      else{")
        html.AppendLine("        var n=Number(v);")
        html.AppendLine("        if(r.min!==null&&n<r.min){if(fail(el,r.key,'不能小于'+r.min))return;}")
        html.AppendLine("        if(r.max!==null&&n>r.max){if(fail(el,r.key,'不能大于'+r.max))return;}")
        html.AppendLine("      }")
        html.AppendLine("    }")
        html.AppendLine("    lines[r.line]=r.pre+v+r.post;")
        html.AppendLine("  }")
        html.AppendLine("  var btn=document.getElementById('saveBtn');")
        html.AppendLine("  btn.disabled=true;btn.textContent='保存中…';")
        html.AppendLine("  try{")
        html.AppendLine("    var resp=await fetch('/save',{method:'POST',body:lines.join(NL)});")
        html.AppendLine("    var j=await resp.json();")
        html.AppendLine("    if(j.ok){dirty=false;document.body.classList.remove('dirty');setStatus('✔ '+j.msg,'ok');}")
        html.AppendLine("    else{setStatus('保存失败：'+j.msg,'err');}")
        html.AppendLine("  }catch(e){")
        html.AppendLine("    setStatus('保存失败：'+e.message+'（本程序是否已关闭？）','err');")
        html.AppendLine("  }")
        html.AppendLine("  btn.disabled=false;btn.textContent='保存到 JSON 文件';")
        html.AppendLine("}")
        html.AppendLine("window.addEventListener('beforeunload',function(e){if(dirty){e.preventDefault();e.returnValue='';}});")
        html.AppendLine("</script>")
        html.AppendLine("</body>")
        html.AppendLine("</html>")
        Return html.ToString()
    End Function

    ''' <summary>注释中是否含有类型标记段。</summary>
    Private Function HasSpec(commentAll As String, rxSpec As Regex) As Boolean
        For Each segm As String In commentAll.Split("|"c)
            If rxSpec.IsMatch(segm.Trim()) Then Return True
        Next
        Return False
    End Function

    ''' <summary>解析类型标记段：kind[:arg]。</summary>
    Private Sub ParseSpec(specText As String, ByRef spec As RowSpec)
        Dim rxSpec As New Regex("^(?<kind>double|int|integer|string|bool|boolean|enum)\s*(:\s*(?<arg>.*))?$", RegexOptions.IgnoreCase)
        Dim m As Match = rxSpec.Match(specText)
        If Not m.Success Then Return
        Dim kind As String = m.Groups("kind").Value.ToLowerInvariant()
        Dim arg As String = m.Groups("arg").Value.Trim()

        Select Case kind
            Case "double"
                spec.Kind = "number"
                ParseRange(arg, spec)
            Case "int", "integer"
                spec.Kind = "int"
                ParseRange(arg, spec)
            Case "string"
                spec.Kind = "string"
            Case "bool", "boolean"
                spec.Kind = "bool"
            Case "enum"
                spec.Kind = "enum"
                For Each token As String In arg.Split(","c)
                    Dim t As String = token.Trim()
                    If t = "" Then Continue For
                    Dim eq As Integer = t.IndexOf("="c)
                    If eq >= 0 Then
                        spec.Options.Add(New String() {t.Substring(0, eq).Trim(), t.Substring(eq + 1).Trim()})
                    Else
                        spec.Options.Add(New String() {t, ""})
                    End If
                Next
        End Select
    End Sub

    ''' <summary>解析范围：min~max（单边 0~ / ~20；无 ~ 视为固定值）。</summary>
    Private Sub ParseRange(arg As String, ByRef spec As RowSpec)
        If arg = "" Then Return
        Dim tilde As Integer = arg.IndexOf("~"c)
        If tilde < 0 Then
            spec.MinValue = arg
            spec.MaxValue = arg
        Else
            spec.MinValue = arg.Substring(0, tilde).Trim()
            spec.MaxValue = arg.Substring(tilde + 1).Trim()
        End If
    End Sub

    '==================== 转义工具 ====================

    Private Function HtmlEsc(s As String) As String
        Return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("""", "&quot;")
    End Function

    Private Function JsEsc(s As String) As String
        Return s.Replace("\", "\\").Replace("""", "\""")
    End Function

    Private Function JsonEsc(s As String) As String
        Return s.Replace("\", "\\").Replace("""", "\""")
    End Function

    '==================== 释放 ====================

    Protected Overridable Sub Dispose(disposing As Boolean)
        If Not disposedValue Then
            If disposing Then
                Try
                    If listener IsNot Nothing Then listener.Stop()
                Catch
                End Try
            End If
            disposedValue = True
        End If
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        Dispose(True)
        GC.SuppressFinalize(Me)
    End Sub

End Class

