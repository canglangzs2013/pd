Imports System.IO
Imports System.Text
Imports System.Threading.Tasks
Imports System.Web.Script.Serialization
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports WinApp = System.Windows.Forms.Application

''' <summary>
''' 项目单数模管理器：当前项目只持有一份地形数模（TerrainModel）。
''' 取值顺序：内存有效实例 → 当前图纸绑定路径自动加载 → 按命令口径弹窗选择。
''' 内存实例按「全路径 + 修改时间 + 长度」指纹复用，边界提取等派生数据随实例一起复用；
''' 绑定路径持久化在图纸内部（模型空间扩展字典 Xrecord），随图纸保存/携带；未存盘图纸仅本次内存有效。
''' </summary>
Public Module TinModelManager

    ''' <summary>绑定记录在图纸扩展字典中的键名（同时作为 XData 应用名口径）。</summary>
    Private Const BindKey As String = "HW_TINBIND"

    Private _model As TerrainModel
    Private _cachePath As String = String.Empty
    Private _cacheWriteUtc As DateTime = DateTime.MinValue
    Private _cacheLength As Long = -1
    Private _boundPath As String = String.Empty
    ''' <summary>内存实例来源图纸文件名（按图纸隔离：切换图纸即失效；用通用 Filename 比较，不依赖平台原生指针）。</summary>
    Private _sourceFile As String = String.Empty

    ''' <summary>当前内存中的数模实例；无则 Nothing。</summary>
    Public ReadOnly Property Current As TerrainModel
        Get
            Return _model
        End Get
    End Property

    ''' <summary>内存中是否已有可直接使用的数模实例。</summary>
    Public ReadOnly Property IsLoaded As Boolean
        Get
            Return _model IsNot Nothing
        End Get
    End Property

    ''' <summary>当前项目绑定/已加载的数模路径；无则空串。</summary>
    Public ReadOnly Property BoundPath As String
        Get
            If _model IsNot Nothing AndAlso Not String.IsNullOrEmpty(_model.SourcePath) Then
                Return _model.SourcePath
            End If
            Return _boundPath
        End Get
    End Property

    ''' <summary>命令栏输出当前使用的数模文件全路径；未绑定/未加载时不输出。</summary>
    Public Sub ReportBound(ed As Editor)
        If ed Is Nothing Then Return
        Dim p As String = BoundPath
        If String.IsNullOrEmpty(p) Then Return
        ed.WriteMessage(vbLf & prefix_name & "当前使用数模：" & p)
    End Sub

    ''' <summary>
    ''' 获取当前项目数模。
    ''' </summary>
    ''' <param name="promptMissing">内存与绑定均无可用实例时是否弹窗选择 .tin；False 时不弹窗、直接返回 Nothing（供地形高程仅作参考值的场景）。</param>
    Public Function Resolve(db As Database, ed As Editor, Optional promptMissing As Boolean = True) As TerrainModel
        Dim bind As String = ReadBinding(db)

        ' 1. 内存实例属当前图纸、指纹有效，且与当前图纸绑定一致 → 直接复用
        If _model IsNot Nothing Then
            If IsSameSource(db) AndAlso IsFresh(_cachePath, _cacheWriteUtc, _cacheLength) AndAlso
               (String.IsNullOrEmpty(bind) OrElse
                String.Equals(bind, _cachePath, StringComparison.OrdinalIgnoreCase)) Then
                Return _model
            End If
            Invalidate()
        End If

        ' 2. 按绑定路径自动加载（不弹窗）
        If Not String.IsNullOrEmpty(bind) Then
            _boundPath = bind
            Dim m As TerrainModel = TryLoad(bind, ed)
            If m IsNot Nothing Then
                Cache(m, db)
                Return _model
            End If
            ' 绑定文件已失效：清除旧绑定记录
            SaveBinding(db, "")
            _boundPath = String.Empty
        End If

        ' 3. 仍无模型：按口径弹窗选择，或直接返回 Nothing
        If Not promptMissing Then Return Nothing

        Dim path As String = PickTinFile(db)
        If String.IsNullOrEmpty(path) Then Return Nothing

        Dim picked As TerrainModel = TryLoad(path, ed)
        If picked Is Nothing OrElse picked.PointCount = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "所选数模无有效节点，请重新选择。")
            Return Nothing
        End If
        SaveBinding(db, path)
        _boundPath = path
        Cache(picked, db)
        Return _model
    End Function

    ''' <summary>
    ''' 指定（绑定）当前项目数模文件：弹窗选择 .tin，加载成功后写入绑定记录并驻留内存。
    ''' </summary>
    ''' <returns>绑定并加载成功返回 True；取消或解析失败返回 False。</returns>
    Public Function BindModel(db As Database, ed As Editor) As Boolean
        Dim path As String = PickTinFile(db)
        If String.IsNullOrEmpty(path) Then Return False

        Dim m As TerrainModel = TryLoad(path, ed)
        If m Is Nothing OrElse m.PointCount = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "所选数模无有效节点，绑定未生效。")
            Return False
        End If
        SaveBinding(db, path)
        _boundPath = path
        Cache(m, db)
        DrawBoundary(db, m)
        Return True
    End Function

    ''' <summary>按指定路径载入数模并绑定到当前图纸（导入设计纵线文件时调用）：文件须存在、未被其他程序占用、
    ''' 解析后有有效节点。成功返回空串，失败返回原因。</summary>
    Public Function LoadAndBind(db As Database, ed As Editor, path As String) As String
        If String.IsNullOrEmpty(path) OrElse Not File.Exists(path) Then Return "数模文件不存在：" & path
        Try
            Using fs As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)
            End Using
        Catch ex As System.Exception
            Return "数模文件被占用或无法读取：" & ex.Message
        End Try
        Dim m As TerrainModel = TryLoad(path, ed)
        If m Is Nothing OrElse m.PointCount = 0 Then Return "数模文件无有效节点：" & path
        SaveBinding(db, path)
        _boundPath = path
        Cache(m, db)
        DrawBoundary(db, m)
        Return ""
    End Function

    ''' <summary>数模载入后绘制数模外缘边界圈（与地形剖切命令所画的同一个图层）。</summary>
    Private Sub DrawBoundary(db As Database, m As TerrainModel)
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Command_TinSection.DrawBoundary(btr, tr, db, m)
            tr.Commit()
        End Using
    End Sub

    ''' <summary>清空内存数模实例与指纹（重新构网 / 切换图纸后调用，强制下次重新加载）；绑定记录保留。</summary>
    Public Sub Invalidate()
        _model = Nothing
        _cachePath = String.Empty
        _cacheWriteUtc = DateTime.MinValue
        _cacheLength = -1
        _sourceFile = String.Empty
    End Sub

    ''' <summary>内存实例是否来自当前图纸（按 Filename 隔离；未存盘图纸活动唯一，判同）。</summary>
    Private Function IsSameSource(db As Database) As Boolean
        If db Is Nothing Then Return False
        Dim cur As String = db.Filename
        If String.IsNullOrEmpty(cur) Then Return True
        Return String.Equals(_sourceFile, cur, StringComparison.OrdinalIgnoreCase)
    End Function

    ''' <summary>校验缓存文件未被改写：存在、长度与最后写入时间均一致。</summary>
    Private Function IsFresh(path As String, writeUtc As DateTime, length As Long) As Boolean
        If String.IsNullOrEmpty(path) OrElse length < 0 OrElse Not File.Exists(path) Then Return False
        Try
            Dim fi As New FileInfo(path)
            Return fi.Length = length AndAlso fi.LastWriteTimeUtc = writeUtc
        Catch
            Return False
        End Try
    End Function

    Private Sub Cache(m As TerrainModel, db As Database)
        _model = m
        _sourceFile = db.Filename
        _cachePath = m.SourcePath
        Try
            Dim fi As New FileInfo(_cachePath)
            _cacheLength = fi.Length
            _cacheWriteUtc = fi.LastWriteTimeUtc
        Catch
            _cacheLength = -1
            _cacheWriteUtc = DateTime.MinValue
        End Try
    End Sub

    ''' <summary>弹文件对话框选择 .tin；初始目录取当前图纸所在目录。取消返回 Nothing。</summary>
    Private Function PickTinFile(db As Database) As String
        Dim ofd As New System.Windows.Forms.OpenFileDialog()
        ofd.Filter = "地形数模 (*.tin)|*.tin|所有文件 (*.*)|*.*"
        ofd.Title = "选择地形数模文件"
        ofd.DefaultExt = "tin"
        ofd.AddExtension = True
        Dim dir As String = Path.GetDirectoryName(db.Filename)
        If Not String.IsNullOrEmpty(dir) AndAlso Directory.Exists(dir) Then
            ofd.InitialDirectory = dir
        End If
        If ofd.ShowDialog() <> System.Windows.Forms.DialogResult.OK Then Return Nothing
        Return ofd.FileName
    End Function

    ''' <summary>后台线程解析 .tin；主线程分段等待并刷新消息循环，避免大文件加载时界面冻结。</summary>
    Private Function TryLoad(path As String, ed As Editor) As TerrainModel
        ed.WriteMessage(vbLf & prefix_name & "正在加载数模文件，请稍候...")
        Dim loadTask As Task(Of TerrainModel) = Task.Run(Function() TerrainModel.LoadTin(path))
        Do
            If loadTask.Wait(200) Then Exit Do
            WinApp.DoEvents()
        Loop
        Return loadTask.Result
    End Function

    ' ===== 绑定路径持久化（图纸内部：模型空间扩展字典 Xrecord）=====

    ''' <summary>写入图纸内绑定路径；path 为空表示清除绑定。未存盘图纸仅写入内存库，保存时才随图落盘。</summary>
    Private Sub SaveBinding(db As Database, path As String)
        If db Is Nothing Then Return
        Try
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = GetModelSpace(db, tr, OpenMode.ForWrite)
                If btr Is Nothing Then Return

                Dim dictId As ObjectId = btr.ExtensionDictionary
                If dictId.IsNull Then
                    btr.CreateExtensionDictionary()
                    dictId = btr.ExtensionDictionary
                End If
                Dim dict As DBDictionary = CType(tr.GetObject(dictId, OpenMode.ForWrite), DBDictionary)

                If String.IsNullOrEmpty(path) Then
                    If dict.Contains(BindKey) Then
                        Dim old As Xrecord = CType(tr.GetObject(dict.GetAt(BindKey), OpenMode.ForWrite), Xrecord)
                        old.Erase()
                    End If
                Else
                    Dim rb As New ResultBuffer(New TypedValue(DxfCode.ExtendedDataAsciiString, "P=" & path))
                    If dict.Contains(BindKey) Then
                        Dim xrec As Xrecord = CType(tr.GetObject(dict.GetAt(BindKey), OpenMode.ForWrite), Xrecord)
                        xrec.Data = rb
                    Else
                        Dim xrec As New Xrecord()
                        xrec.Data = rb
                        dict.SetAt(BindKey, xrec)
                        tr.AddNewlyCreatedDBObject(xrec, True)
                    End If
                End If
                tr.Commit()
            End Using
        Catch
            ' 绑定写库失败不阻断内存加载流程
        End Try
    End Sub

    ''' <summary>读取图纸内绑定路径；图纸内无记录时回退旧版目录 json（一次性兼容迁移）。</summary>
    Private Function ReadBinding(db As Database) As String
        If db Is Nothing Then Return String.Empty
        Try
            Using tr As Transaction = db.TransactionManager.StartTransaction()
                Dim btr As BlockTableRecord = GetModelSpace(db, tr, OpenMode.ForRead)
                If btr IsNot Nothing AndAlso Not btr.ExtensionDictionary.IsNull Then
                    Dim dict As DBDictionary = CType(tr.GetObject(btr.ExtensionDictionary, OpenMode.ForRead), DBDictionary)
                    If dict.Contains(BindKey) Then
                        Dim xrec As Xrecord = CType(tr.GetObject(dict.GetAt(BindKey), OpenMode.ForRead), Xrecord)
                        Dim p As String = ReadBindPath(xrec.Data)
                        If p <> "" Then Return p
                    End If
                End If
            End Using
        Catch
        End Try
        Return ReadLegacyJson(db)
    End Function

    Private Function GetModelSpace(db As Database, tr As Transaction, mode As OpenMode) As BlockTableRecord
        Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
        Return CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), mode), BlockTableRecord)
    End Function

    Private Function ReadBindPath(rb As ResultBuffer) As String
        If rb Is Nothing Then Return String.Empty
        For Each tv As TypedValue In rb
            If tv.TypeCode = DxfCode.ExtendedDataAsciiString Then
                Dim s As String = CStr(tv.Value)
                If s.StartsWith("P=") Then Return s.Substring(2)
                Return s
            End If
        Next
        Return String.Empty
    End Function

    ' ----- 旧版目录 json 兜底（兼容已按旧口径保存的图纸）-----

    Private Function BindFile(db As Database) As String
        If String.IsNullOrEmpty(db.Filename) Then Return String.Empty
        Dim dir As String = Path.GetDirectoryName(db.Filename)
        If String.IsNullOrEmpty(dir) OrElse Not Directory.Exists(dir) Then Return String.Empty
        Return Path.Combine(dir, "HW_数模绑定.json")
    End Function

    Private Function ReadLegacyJson(db As Database) As String
        Dim f As String = BindFile(db)
        If f = String.Empty OrElse Not File.Exists(f) Then Return String.Empty
        Try
            Dim ser As New JavaScriptSerializer()
            Dim dict As Dictionary(Of String, String) =
                ser.Deserialize(Of Dictionary(Of String, String))(File.ReadAllText(f, Encoding.UTF8))
            If dict IsNot Nothing AndAlso dict.ContainsKey("tin") Then Return dict("tin")
        Catch
        End Try
        Return String.Empty
    End Function

End Module
