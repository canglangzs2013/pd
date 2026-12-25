Imports System.Collections.Generic
Imports System.Globalization
Imports System.Text
Imports System.Web.Script.Serialization
Imports ZwSoft.ZwCAD.DatabaseServices

''' <summary>单级放坡参数（dt_slope_W / dt_slope_T 的一行）：级序号、坡度 1:m 的 m、该级马道宽度、该级坡高。</summary>
Public Class SlopeLevel

    ''' <summary>级序号（1 起，与 dt_nodes 的等级列一致）。</summary>
    Public Property No As Integer
    ''' <summary>坡度 1:m 的 m（水平:垂直），如 0.75 表示 1:0.75。</summary>
    Public Property M As Double
    ''' <summary>该级马道宽度（m）；最后一级的马道保留但计算中不使用（末级之后不再设马道）。</summary>
    Public Property BermeW As Double
    ''' <summary>该级坡高（m），逐级独立设置。</summary>
    Public Property H As Double

    Public Sub New(no As Integer, m As Double, bermeW As Double, h As Double)
        Me.No = no : Me.M = m : Me.BermeW = bermeW : Me.H = h
    End Sub

End Class

''' <summary>设计纵线节点：平面坐标 x/y + 设计高程 z（与 HW_slope 写入 XData 的高程一一对应）。</summary>
Public Class DesignNode
    Public Property X As Double
    Public Property Y As Double
    Public Property Z As Double

    Public Sub New(x As Double, y As Double, z As Double)
        Me.X = x : Me.Y = y : Me.Z = z
    End Sub

End Class

''' <summary>
''' 放坡参数表：挖方 dt_slope_W、填方 dt_slope_T 各自独立的「逐级 坡度 + 坡高 + 马道宽」，
''' 行数即级数；每级坡高逐级独立设置（默认挖 8m、填 10m），走完设定级数后按末级坡度继续延伸至交地。
''' 两个开关 DoCut / DoFill 决定是否计算该侧；全部数据随 JSON 文件保存/导入，
''' 默认文件名「放坡设置参数.json」，默认位置为当前图纸所在文件夹。
''' JSON 结构（app 用作有效性标记）：
''' { "app":"HW_slope_params", "version":1, "doCut":true, "doFill":true,
'''   "dt_slope_W":[{"no":1,"m":0.75,"h":8,"bermeW":2}, ...],
'''   "dt_slope_T":[{"no":1,"m":1.0,"h":10,"bermeW":2}, ...] }
''' </summary>
Public Class SlopeParams

    ''' <summary>JSON 文件有效性标记（读到别的 json 即判为无效参数）。</summary>
    Public Const AppTag As String = "HW_slope_params"
    Public Const JsonVersion As Integer = 1
    ''' <summary>默认文件名（不含扩展名）。</summary>
    Public Const DefaultFileName As String = "放坡设置参数"
    ''' <summary>窗体「保存」对话框的默认文件名（不含扩展名）：文件同时携带设计纵线与放坡参数。</summary>
    Public Const SaveFileName As String = "设计纵线和放坡参数"
    ''' <summary>「导出设计纵线到文件」命令的默认文件名（不含扩展名）。</summary>
    Public Const ExportFileName As String = "未命名设计纵线"

    ''' <summary>内存中最近一次确认/导入的有效放坡参数；Nothing 表示内存尚无有效参数，窗体回退目录文件或内置默认。</summary>
    Private Shared _memory As SlopeParams
    ''' <summary>跨命令内存参数缓存：导入命令读入、参数窗体优先取用；确认参数后同步更新。</summary>
    Public Shared Property MemoryParams As SlopeParams
        Get
            Return _memory
        End Get
        Set(value As SlopeParams)
            _memory = value
        End Set
    End Property

    ' ===== 内置级高与延伸 =====
    ''' <summary>挖方每级坡高默认值（m）。</summary>
    Public Const StepHCutDefault As Double = 8.0
    ''' <summary>填方每级坡高默认值（m）。</summary>
    Public Const StepHFillDefault As Double = 10.0
    ''' <summary>设定级数走完后，按末级坡度继续外放的最大虚拟级数（防死循环）。</summary>
    Public Const ExtLevels As Integer = 200
    ''' <summary>单侧最多级数（防误输入过大）。</summary>
    Public Const MaxLevelsAllowed As Integer = 64

    ''' <summary>是否进行挖方计算。</summary>
    Public Property DoCut As Boolean = True
    ''' <summary>是否进行填方计算。</summary>
    Public Property DoFill As Boolean = True
    ''' <summary>挖方分级表（dt_slope_W）。</summary>
    Public Property Cut As New List(Of SlopeLevel)()
    ''' <summary>填方分级表（dt_slope_T）。</summary>
    Public Property Fill As New List(Of SlopeLevel)()
    ''' <summary>随参数一并保存的设计纵线节点（平面坐标 + 设计高程）；无纵线时为空表。</summary>
    Public Property DesignLine As New List(Of DesignNode)()
    ''' <summary>随设计纵线导出/导入的地形数模文件全路径（.tin）；未记录时为空串。</summary>
    Public Property TinPath As String = ""
    ''' <summary>末端控制方式（挖方侧）：1=按坡比延伸交地（默认），2=垂直延伸交地（坡面竖直升高穿出地面）。</summary>
    Public Property CutTailMode As Integer = 1
    ''' <summary>末端控制方式（填方侧），含义同 CutTailMode。</summary>
    Public Property FillTailMode As Integer = 1
    ''' <summary>挖方边坡起点是否水平延伸交地（朝放坡方向的反方向；水平阈值=数模边界）。</summary>
    Public Property CutStartExtend As Boolean = False
    ''' <summary>填方边坡起点是否水平延伸交地（朝放坡方向的反方向；水平阈值=数模边界）。</summary>
    Public Property FillStartExtend As Boolean = False
    ''' <summary>挖方放坡方向：True=设计纵线前进方向左侧（默认），False=右侧。</summary>
    Public Property CutSideLeft As Boolean = True
    ''' <summary>填方放坡方向：True=设计纵线前进方向左侧，False=右侧。</summary>
    Public Property FillSideLeft As Boolean = False
    ''' <summary>凸角转折方式：False=扇形圆弧过渡（默认，现状）；True=锥角（斜接）过渡，
    ''' 凸点只布 1 条角平分线斜接射线（性质=法向射线（凸角补插），桩号=凸点），坡口线在此呈尖角。</summary>
    Public Property ConvexMiter As Boolean = False
    ''' <summary>挖方/填方各自的凸点连接方式（True=斜角，False=圆弧）；旧参数由 ConvexMiter 统一回填。</summary>
    Public Property CutConvexMiter As Boolean = False
    Public Property FillConvexMiter As Boolean = False
    ' 交地点计算方式已统一为「得到首个交地点后继续放坡」：一条射线后面再出地、再交地全部保留。

    ' ===== 缺省参数（程序内置那套）=====

    ''' <summary>内置默认参数：挖方 3 级 1:0.75 马道 2m 坡高 8m；填方 3 级 1:1 马道 2m 坡高 10m；挖填均参与。</summary>
    Public Shared Function Defaults() As SlopeParams
        Dim p As New SlopeParams()
        p.DoCut = True : p.DoFill = True
        For i As Integer = 1 To 3
            p.Cut.Add(New SlopeLevel(i, 0.75, 2.0, StepHCutDefault))
            p.Fill.Add(New SlopeLevel(i, 1.0, 2.0, StepHFillDefault))
        Next
        Return p
    End Function

    ''' <summary>深拷贝（弹窗取消时不影响调用方原参数）。</summary>
    Public Function Clone() As SlopeParams
        Dim p As New SlopeParams()
        p.DoCut = DoCut : p.DoFill = DoFill : p.ConvexMiter = ConvexMiter
        p.CutConvexMiter = CutConvexMiter : p.FillConvexMiter = FillConvexMiter
        p.CutTailMode = TailModeOf(True) : p.FillTailMode = TailModeOf(False)
        p.CutStartExtend = CutStartExtend : p.FillStartExtend = FillStartExtend
        p.CutSideLeft = CutSideLeft : p.FillSideLeft = FillSideLeft
                p.TinPath = TinPath
        For Each l As SlopeLevel In Cut : p.Cut.Add(New SlopeLevel(l.No, l.M, l.BermeW, l.H)) : Next
        For Each l As SlopeLevel In Fill : p.Fill.Add(New SlopeLevel(l.No, l.M, l.BermeW, l.H)) : Next
        For Each n As DesignNode In DesignLine : p.DesignLine.Add(New DesignNode(n.X, n.Y, n.Z)) : Next
        Return p
    End Function

    ' ===== 分级查询与几何辅助 =====

    ''' <summary>取某一侧的分级表（isCut=True 挖方 / False 填方）。</summary>
    Public Function LevelsOf(isCut As Boolean) As List(Of SlopeLevel)
        Return If(isCut, Cut, Fill)
    End Function

    ''' <summary>某一侧是否参与计算。</summary>
    Public Function EnabledOf(isCut As Boolean) As Boolean
        Return If(isCut, DoCut, DoFill)
    End Function

    ''' <summary>
    ''' 边坡终点控制方式：挖方 1=按末级坡率延伸交地、3=按末级坡顶高程水平延伸交地；
    ''' 填方 1=按末级坡率延伸交地、2=垂直向下交地。旧挖方 2 按 3 兼容。
    ''' </summary>
    Public Function TailModeOf(isCut As Boolean) As Integer
        If isCut Then
            Return If(CutTailMode = 2, 2, 1)
        Else
            Return If(FillTailMode = 2, 2, 1)
        End If
    End Function

    ''' <summary>该侧是否启用起点水平延伸交地。</summary>
    Public Function StartExtendOf(isCut As Boolean) As Boolean
        Return If(isCut, CutStartExtend, FillStartExtend)
    End Function

    ''' <summary>该侧放坡方向是否向左（True=左，False=右）。</summary>
    Public Function SideLeftOf(isCut As Boolean) As Boolean
        Return If(isCut, CutSideLeft, FillSideLeft)
    End Function

    ''' <summary>该侧放坡方向的侧符号：左 +1，右 -1。</summary>
    Public Function SideSignOf(isCut As Boolean) As Integer
        Return If(SideLeftOf(isCut), 1, -1)
    End Function

    ''' <summary>该侧凸点是否用斜角（True）/圆弧（False）。</summary>
    Public Function ConvexMiterOf(isCut As Boolean) As Boolean
        Return If(isCut, CutConvexMiter, FillConvexMiter)
    End Function

    ''' <summary>某一侧的级数（= 表中行数）。</summary>
    Public Function CountOf(isCut As Boolean) As Integer
        Return Math.Max(1, LevelsOf(isCut).Count)
    End Function

    ''' <summary>挖填两侧级数较大者（立面分级线绘制用）。</summary>
    Public Function MaxCount() As Integer
        Return Math.Max(CountOf(True), CountOf(False))
    End Function

    ''' <summary>某侧缺省坡高（m）：挖方默认 8、填方默认 10。</summary>
    Private Function DefaultH(isCut As Boolean) As Double
        Return If(isCut, StepHCutDefault, StepHFillDefault)
    End Function

    ''' <summary>第 j 级坡高（m，1 起；j 超过级数取末级坡高；空表回退该侧默认值）。</summary>
    Public Function HAt(isCut As Boolean, j As Integer) As Double
        Dim lv As List(Of SlopeLevel) = LevelsOf(isCut)
        If lv.Count = 0 Then Return DefaultH(isCut)
        Dim k As Integer = Math.Min(Math.Max(j, 1), lv.Count)
        Dim h As Double = lv(k - 1).H
        If Double.IsNaN(h) OrElse Double.IsInfinity(h) OrElse h <= 0.0 Then Return DefaultH(isCut)
        Return h
    End Function

    ''' <summary>前 j 级坡高累计和（m）；j 超过级数时末级坡高按延伸段摊入。</summary>
    Public Function CumH(isCut As Boolean, j As Integer) As Double
        Dim lv As List(Of SlopeLevel) = LevelsOf(isCut)
        If lv.Count = 0 Then Return DefaultH(isCut) * Math.Max(j, 0)
        Dim n As Integer = lv.Count
        Dim upto As Integer = Math.Min(Math.Max(j, 1), n)
        Dim sum As Double = 0.0
        For i As Integer = 1 To upto : sum += HAt(isCut, i) : Next
        If j > n Then sum += (j - n) * HAt(isCut, n)
        Return sum
    End Function

    ''' <summary>第 j 级坡度 m（1 起；j 超过级数时取末级坡度，用于延伸段）。</summary>
    Public Function MAt(isCut As Boolean, j As Integer) As Double
        Dim lv As List(Of SlopeLevel) = LevelsOf(isCut)
        If lv.Count = 0 Then Return 0.0
        Dim k As Integer = Math.Min(Math.Max(j, 1), lv.Count)
        Return lv(k - 1).M
    End Function

    ''' <summary>第 j 级马道宽度（1 起；含末级马道——末级坡面走完后同样走该级马道，交地即收口）。</summary>
    Public Function BermAt(isCut As Boolean, j As Integer) As Double
        Dim lv As List(Of SlopeLevel) = LevelsOf(isCut)
        If lv.Count = 0 OrElse j < 1 OrElse j > lv.Count Then Return 0.0
        Return lv(j - 1).BermeW
    End Function

    ''' <summary>第 j 级坡顶的水平偏距（沿断面法向）；j 超过级数时按末级坡度累加（延伸段）。
    ''' scale 为凹角角度射线的水平拉长系数 1/cos(δ/2)，常规断面传 1。</summary>
    Public Function TopO(isCut As Boolean, j As Integer, scale As Double) As Double
        Dim lv As List(Of SlopeLevel) = LevelsOf(isCut)
        If lv.Count = 0 Then Return 0.0
        Dim n As Integer = lv.Count
        Dim upto As Integer = Math.Min(Math.Max(j, 1), n)
        Dim o As Double = 0.0
        For i As Integer = 1 To upto
            o += lv(i - 1).M * lv(i - 1).H
            If i < upto Then o += lv(i - 1).BermeW
        Next
        If j > n Then o += lv(n - 1).BermeW + (j - n) * lv(n - 1).M * HAt(isCut, n)
        Return o * scale
    End Function

    ''' <summary>第 j 级马道外缘的水平偏距（= 第 j+1 级坡脚）；含末级马道外缘（延伸段自此起算）。</summary>
    Public Function BermO(isCut As Boolean, j As Integer, scale As Double) As Double
        Dim lv As List(Of SlopeLevel) = LevelsOf(isCut)
        If lv.Count = 0 OrElse j < 1 OrElse j > lv.Count Then Return 0.0
        Dim o As Double = 0.0
        For i As Integer = 1 To j
            o += lv(i - 1).M * lv(i - 1).H + lv(i - 1).BermeW
        Next
        Return o * scale
    End Function

    ''' <summary>理论坡面在偏距 v 处的高程：逐级 1:m 爬升 + 马道平台，走完设定级数后按末级坡度延伸；
    ''' 末端控制方式=2（垂直延伸交地）时延伸段竖直升高，单值查询取坡顶高程。</summary>
    Public Function ProfileZ(isCut As Boolean, designZ As Double, sgn As Integer, v As Double) As Double
        Dim lv As List(Of SlopeLevel) = LevelsOf(isCut)
        If lv.Count = 0 Then Return designZ
        If v < 0.0 Then Return designZ
        Dim nLv As Integer = lv.Count
        Dim o As Double = 0.0, z As Double = designZ
        For j As Integer = 1 To nLv
            Dim hj As Double = lv(j - 1).H
            Dim mh As Double = lv(j - 1).M * hj
            If mh <= 1.0E-9 Then
                ' 垂直级（1:0）：水平宽度 0，坡面在该偏距竖直跃升——理论查询越过时取段末高程（墙顶）
                z += sgn * hj
                Continue For
            End If
            If v <= o + mh + 1.0E-9 Then Return z + sgn * hj * (v - o) / mh
            z += sgn * hj
            o += mh
            ' 末级马道同样参与计算：走完末级坡面后走该级马道，马道之后才进入延伸段
            Dim bw As Double = lv(j - 1).BermeW
            If bw > 1.0E-9 Then
                If v <= o + bw + 1.0E-9 Then Return z
                o += bw
            End If
        Next
        Dim hLast As Double = HAt(isCut, Math.Max(1, nLv))
        Dim mLast As Double = lv(nLv - 1).M * hLast
        ' 末级为垂直级（1:0），或末端控制方式=2（垂直延伸交地）：延伸段竖直升高、水平不再前进——
        ' 单值查询约定：越过延伸段起点偏距后坡面高程恒取该点高程
        If mLast <= 1.0E-9 OrElse TailModeOf(isCut) = 2 Then Return z
        Return z + sgn * hLast * (v - o) / mLast
    End Function

    ' ===== 文件读写 =====

    ''' <summary>图纸所在文件夹；图纸未存盘返回空串。</summary>
    Public Shared Function DrawingFolder(db As Database) As String
        If db Is Nothing OrElse String.IsNullOrEmpty(db.Filename) Then Return ""
        Return IO.Path.GetDirectoryName(db.Filename)
    End Function

    ''' <summary>默认保存路径：图纸目录\放坡设置参数.json（图纸未存盘时返回空串）。</summary>
    Public Shared Function DefaultPath(db As Database) As String
        Dim dir As String = DrawingFolder(db)
        If dir = "" Then Return ""
        Return IO.Path.Combine(dir, DefaultFileName & ".json")
    End Function

    ''' <summary>
    ''' 窗口初始化用：先找图纸目录下的「放坡设置参数.json」，无效再依次尝试目录内其他 json
    ''' （只认带 app="HW_slope_params" 标记的文件，旧版放坡 json 会被判为无效而跳过）。
    ''' 找到有效参数返回 True 并给出 paramPath；否则 err 说明原因，由调用方回退内置默认参数。
    ''' </summary>
    Public Shared Function LoadForDrawing(db As Database, ByRef p As SlopeParams, ByRef err As String,
                                          ByRef paramPath As String) As Boolean
        p = Nothing : err = "" : paramPath = ""
        Dim dir As String = DrawingFolder(db)
        If dir = "" OrElse Not IO.Directory.Exists(dir) Then
            err = "图纸尚未保存到磁盘，无法定位参数文件夹"
            Return False
        End If
        Dim first As String = IO.Path.Combine(dir, DefaultFileName & ".json")
        Dim firstErr As String = ""
        If IO.File.Exists(first) Then
            If LoadFile(first, p, firstErr) Then
                paramPath = first
                Return True
            End If
        End If
        Dim lastErr As String = firstErr
        For Each fn As String In IO.Directory.GetFiles(dir, "*.json")
            If String.Equals(fn, first, StringComparison.OrdinalIgnoreCase) Then Continue For
            Dim tmp As SlopeParams = Nothing
            Dim loadErr As String = ""
            If LoadFile(fn, tmp, loadErr) Then
                p = tmp
                paramPath = fn
                Return True
            End If
            If lastErr = "" Then lastErr = loadErr
        Next
        err = If(lastErr <> "", lastErr, "文件夹内没有放坡参数文件")
        Return False
    End Function

    ''' <summary>读参数文件并校验；无效返回 False，err 给出原因。</summary>
    Public Shared Function LoadFile(path As String, ByRef p As SlopeParams, ByRef err As String) As Boolean
        p = Nothing : err = ""
        Dim text As String
        Try
            text = IO.File.ReadAllText(path, Encoding.UTF8)
        Catch ex As System.Exception
            err = "文件读取失败：" & ex.Message
            Return False
        End Try
        Return TryParse(text, p, err)
    End Function

    ''' <summary>解析 JSON 文本并校验是否为有效放坡参数（忽略其中可能携带的设计纵线节点）。</summary>
    Public Shared Function TryParse(text As String, ByRef p As SlopeParams, ByRef err As String) As Boolean
        p = Nothing : err = ""
        Dim jf As JFile = Deserialize(text, err)
        If jf Is Nothing Then Return False
        Return FromJFile(jf, p, err)
    End Function

    ''' <summary>
    ''' 捆绑读取：一次解析文件，同时给出放坡参数与设计纵线节点。
    ''' 参数无效时返回 False；纵线节点独立判定（nodes 为空表示文件无有效纵线），不影响参数有效性。
    ''' </summary>
    Public Shared Function LoadBundle(path As String, ByRef p As SlopeParams,
                                      ByRef nodes As List(Of DesignNode), ByRef err As String) As Boolean
        p = Nothing : nodes = New List(Of DesignNode) : err = ""
        Dim text As String
        Try
            text = IO.File.ReadAllText(path, Encoding.UTF8)
        Catch ex As System.Exception
            err = "文件读取失败：" & ex.Message
            Return False
        End Try
        Dim jf As JFile = Deserialize(text, err)
        If jf Is Nothing Then Return False
        ParseDesignLine(jf.designLine, nodes)
        Return FromJFile(jf, p, err)
    End Function

    ''' <summary>反序列化 JSON 为 JFile；失败返回 False 并在 err 说明原因。</summary>
    Private Shared Function Deserialize(text As String, ByRef err As String) As JFile
        err = ""
        If String.IsNullOrWhiteSpace(text) Then
            err = "文件内容为空"
            Return Nothing
        End If
        Dim jf As JFile
        Try
            Dim ser As New JavaScriptSerializer()
            jf = ser.Deserialize(Of JFile)(text)
        Catch ex As System.Exception
            err = "不是有效的 JSON 文件（" & ex.Message & "）"
            Return Nothing
        End Try
        If jf Is Nothing Then err = "不是有效的 JSON 文件"
        Return jf
    End Function

    ''' <summary>校验应用标记并由 JFile 填充放坡参数（挖/填分级表、开关）。</summary>
    Private Shared Function FromJFile(jf As JFile, ByRef p As SlopeParams, ByRef err As String) As Boolean
        p = Nothing : err = ""
        If String.IsNullOrEmpty(jf.app) OrElse
           Not String.Equals(jf.app, AppTag, StringComparison.OrdinalIgnoreCase) Then
            err = "不是放坡参数文件（缺少标记 app=" & AppTag & "）"
            Return False
        End If

        Dim q As New SlopeParams()
        q.DoCut = jf.doCut : q.DoFill = jf.doFill
        q.ConvexMiter = jf.convexMiter
                ' 末端控制：只有两种（1 按坡比延伸 / 2 垂直延伸）；旧文件只有全局 tailVertical（True=垂直延伸），按它回填两侧；读不到/非法一律按默认方式 1
        Dim oldVert As Integer = If(jf.tailVertical, 2, 1)
        q.CutTailMode = If(jf.cutTailMode = 1, 1,
                           If(jf.cutTailMode = 2 OrElse jf.cutTailMode = 3, 2,
                              If(oldVert = 2, 2, 1)))
        q.FillTailMode = If(jf.fillTailMode = 2, 2, If(jf.fillTailMode = 1, 1, oldVert))
        q.CutStartExtend = jf.cutStartExtend
        q.FillStartExtend = jf.fillStartExtend
        q.CutSideLeft = String.Equals(jf.cutSide, "left", StringComparison.OrdinalIgnoreCase)
        q.FillSideLeft = String.Equals(jf.fillSide, "left", StringComparison.OrdinalIgnoreCase)
        q.CutConvexMiter = If(jf.cutConvexMiter.HasValue, jf.cutConvexMiter.Value, jf.convexMiter)
        q.FillConvexMiter = If(jf.fillConvexMiter.HasValue, jf.fillConvexMiter.Value, jf.convexMiter)
        q.ConvexMiter = q.CutConvexMiter OrElse q.FillConvexMiter

        q.TinPath = If(jf.tinPath, "")
        If Not q.DoCut AndAlso Not q.DoFill Then
            err = "挖方与填方都未勾选，参数无效"
            Return False
        End If
        Dim cutErr As String = ""
        If Not ConvertLevels(jf.dt_slope_W, "挖方", q.Cut, StepHCutDefault, cutErr) Then
            If q.DoCut Then
                err = cutErr
                Return False
            Else
                q.Cut = Defaults().Cut
            End If
        End If
        If q.Cut.Count = 0 Then q.Cut = Defaults().Cut
        Dim fillErr As String = ""
        If Not ConvertLevels(jf.dt_slope_T, "填方", q.Fill, StepHFillDefault, fillErr) Then
            If q.DoFill Then
                err = fillErr
                Return False
            Else
                q.Fill = Defaults().Fill
            End If
        End If
        If q.Fill.Count = 0 Then q.Fill = Defaults().Fill
        p = q
        Return True
    End Function

    ''' <summary>JSON 纵线节点数组 → DesignNode 表；丢弃坐标/高程非有限值的节点，少于 2 个视为无有效纵线。</summary>
    Private Shared Sub ParseDesignLine(src As List(Of JDesignNode), ByRef nodes As List(Of DesignNode))
        nodes = New List(Of DesignNode)()
        If src Is Nothing Then Return
        For Each n As JDesignNode In src
            If n Is Nothing Then Continue For
            If Double.IsNaN(n.x) OrElse Double.IsInfinity(n.x) OrElse
               Double.IsNaN(n.y) OrElse Double.IsInfinity(n.y) OrElse
               Double.IsNaN(n.z) OrElse Double.IsInfinity(n.z) Then Continue For
            nodes.Add(New DesignNode(n.x, n.y, n.z))
        Next
        If nodes.Count < 2 Then nodes = New List(Of DesignNode)()
    End Sub

    ''' <summary>解析每级坡高：非有限值或不大于 0 时回退默认值。</summary>
    Private Shared Function ParseStep(v As Double, defVal As Double) As Double
        If Double.IsNaN(v) OrElse Double.IsInfinity(v) OrElse v <= 0.0 Then Return defVal
        Return v
    End Function

    ''' <summary>JSON 分级数组 → 分级表并校验（m&gt;0、马道宽≥0、坡高&gt;0、级数不超上限；缺 h 回退 defH）。</summary>
    Private Shared Function ConvertLevels(src As List(Of JLevel), sideName As String,
                                          ByRef dst As List(Of SlopeLevel), defH As Double, ByRef err As String) As Boolean
        dst = New List(Of SlopeLevel)()
        err = ""
        If src Is Nothing OrElse src.Count = 0 Then
            err = sideName & "分级表为空"
            Return False
        End If
        If src.Count > MaxLevelsAllowed Then
            err = sideName & "级数 " & src.Count & " 超过上限 " & MaxLevelsAllowed
            Return False
        End If
        For i As Integer = 0 To src.Count - 1
            Dim l As JLevel = src(i)
            If l Is Nothing Then
                err = sideName & "第 " & (i + 1) & " 级数据缺失"
                Return False
            End If
            If Double.IsNaN(l.m) OrElse Double.IsInfinity(l.m) OrElse l.m < 0.0 Then
                err = sideName & "第 " & (i + 1) & " 级坡度 1:m 的 m 不能为负（0 表示垂直挡墙级）"
                Return False
            End If
            If Double.IsNaN(l.bermeW) OrElse Double.IsInfinity(l.bermeW) OrElse l.bermeW < 0.0 Then
                err = sideName & "第 " & (i + 1) & " 级马道宽度不能为负"
                Return False
            End If
            Dim h As Double = ParseStep(l.h, defH)
            dst.Add(New SlopeLevel(i + 1, l.m, l.bermeW, h))
        Next
        Return True
    End Function

    ''' <summary>把当前参数写成 JSON 文本（带缩进，便于人工查看）。</summary>
    Public Function ToJsonText() As String
        Dim ci As CultureInfo = CultureInfo.InvariantCulture
        Dim sb As New StringBuilder()
        sb.AppendLine("{")
        sb.AppendLine("  ""app"": """ & AppTag & """,")
        sb.AppendLine("  ""version"": " & JsonVersion.ToString(ci) & ",")
        sb.AppendLine("  ""doCut"": " & If(DoCut, "true", "false") & ",")
        sb.AppendLine("  ""doFill"": " & If(DoFill, "true", "false") & ",")
        sb.AppendLine("  ""cutTailMode"": " & TailModeOf(True).ToString(ci) & ",")
        sb.AppendLine("  ""fillTailMode"": " & TailModeOf(False).ToString(ci) & ",")
        sb.AppendLine("  ""cutStartExtend"": " & If(CutStartExtend, "true", "false") & ",")
        sb.AppendLine("  ""fillStartExtend"": " & If(FillStartExtend, "true", "false") & ",")
        sb.AppendLine("  ""cutSide"": """ & If(CutSideLeft, "left", "right") & """,")
        sb.AppendLine("  ""fillSide"": """ & If(FillSideLeft, "left", "right") & """,")
        sb.AppendLine("  ""cutConvexMiter"": " & If(CutConvexMiter, "true", "false") & ",")
        sb.AppendLine("  ""fillConvexMiter"": " & If(FillConvexMiter, "true", "false") & ",")

        sb.AppendLine("  ""convexMiter"": " & If(ConvexMiter, "true", "false") & ",")
        sb.AppendLine("  ""toeMode"": 2,")
        AppendLevels(sb, "dt_slope_W", Cut, ci)
        sb.AppendLine(",")
        AppendLevels(sb, "dt_slope_T", Fill, ci)
        If DesignLine.Count > 0 Then
            sb.AppendLine(",")
            AppendDesignLine(sb, DesignLine, ci)
        End If
        If Not String.IsNullOrEmpty(TinPath) Then
            sb.AppendLine(",")
            sb.Append("  ""tinPath"": """).Append(TinPath.Replace("\", "\\").Replace("""", "\""")).Append("""")
        End If
        sb.AppendLine()
        sb.AppendLine("}")
        Return sb.ToString()
    End Function

    Private Shared Sub AppendDesignLine(sb As StringBuilder, nodes As List(Of DesignNode), ci As CultureInfo)
        sb.Append("  ""designLine"": [")
        For i As Integer = 0 To nodes.Count - 1
            If i > 0 Then sb.Append(",")
            sb.AppendLine()
            sb.Append("    { ""x"": ").Append(nodes(i).X.ToString("0.####", ci))
            sb.Append(", ""y"": ").Append(nodes(i).Y.ToString("0.####", ci))
            sb.Append(", ""z"": ").Append(nodes(i).Z.ToString("0.####", ci))
            sb.Append(" }")
        Next
        If nodes.Count > 0 Then
            sb.AppendLine()
            sb.Append("  ]")
        Else
            sb.Append("]")
        End If
    End Sub

    Private Shared Sub AppendLevels(sb As StringBuilder, name As String, lv As List(Of SlopeLevel), ci As CultureInfo)
        sb.Append("  """ & name & """: [")
        For i As Integer = 0 To lv.Count - 1
            If i > 0 Then sb.Append(",")
            sb.AppendLine()
            sb.Append("    { ""no"": ").Append((i + 1).ToString(ci))
            sb.Append(", ""m"": ").Append(lv(i).M.ToString("0.####", ci))
            sb.Append(", ""h"": ").Append(lv(i).H.ToString("0.####", ci))
            sb.Append(", ""bermeW"": ").Append(lv(i).BermeW.ToString("0.####", ci))
            sb.Append(" }")
        Next
        If lv.Count > 0 Then
            sb.AppendLine()
            sb.Append("  ]")
        Else
            sb.Append("]")
        End If
    End Sub

    ''' <summary>写入参数文件（UTF-8）。</summary>
    Public Sub SaveFile(path As String)
        IO.File.WriteAllText(path, ToJsonText(), New UTF8Encoding(False))
    End Sub

    ' ===== JavaScriptSerializer 反序列化用的扁平结构 =====

    Public Class JFile
        Public Property app As String = ""
        Public Property version As Integer = 0
        Public Property doCut As Boolean = True
        Public Property doFill As Boolean = True
        Public Property tailVertical As Boolean = False
        ''' <summary>旧文件兼容用：没有 cutTailMode/fillTailMode 时按 tailVertical 回填两侧（默认 0 = 未设置）。</summary>
        Public Property cutTailMode As Integer = 0
        Public Property fillTailMode As Integer = 0
        Public Property cutStartExtend As Boolean = False
        Public Property fillStartExtend As Boolean = False
        Public Property cutSide As String = "left"
        Public Property fillSide As String = "right"
        Public Property cutConvexMiter As Boolean? = Nothing
        Public Property fillConvexMiter As Boolean? = Nothing

        Public Property convexMiter As Boolean = False
        Public Property toeMode As Integer = 1
        Public Property stepH As Double = 0
        Public Property stepHFill As Double = 0
        Public Property dt_slope_W As List(Of JLevel) = Nothing
        Public Property dt_slope_T As List(Of JLevel) = Nothing
        Public Property designLine As List(Of JDesignNode) = Nothing
        Public Property tinPath As String = ""
    End Class

    Public Class JLevel
        Public Property no As Integer = 0
        Public Property m As Double = 0
        Public Property h As Double = 0
        Public Property bermeW As Double = 0
    End Class

    Public Class JDesignNode
        Public Property x As Double = 0
        Public Property y As Double = 0
        Public Property z As Double = 0
    End Class

End Class
