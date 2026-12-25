Imports System.Collections.Generic
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry
Imports ZwSoft.ZwCAD.Runtime
Imports Clipper2Lib

''' <summary>
''' 试验命令 TOEDSN（坡口线 设计面求交）：不用射线、不用断面，直接按「面」来做。
'''   ① 设计纵线每一段直线段建一张真面：横断面坡型（逐级 1:m ＋ 马道 ＋ 末级外延）沿该段方向平移复制，
'''      即棱柱面 z(x,y) = 纵线高程(t) + sgn·坡型(|v|)。段内处处精确平面，没有任何采样；
'''   ② 计算单元：先按零点（设计高程 × 地形，解析求交）把纵线平面分段再拆开，单元内挖填性质唯一；
'''      建面按单元，不再按平面分段，坡型按单元性质取（挖用挖的参数、填用填的参数）；
'''   ③ 斜角模式：每张面止于自身起终点的法向截面，转角楔口由「角平分截面」被两侧共用、逐点重合，不靠轴向加长；
'''      裁出来的折痕就是凹点谷线／凸点尖棱，既不用虚拟射线，也不用 1/cos 缩放和锥角截断平面；
'''   ④ 圆角模式：凸侧把两段面收到转角法线为止，空出的扇形由一张「以凸点为锥顶、坡型为母线」的圆锥面填满；
'''   ⑤ 裁剪后的复合面（不重叠、无缝隙、缝隙处就是折痕）可直接落成 3DFACE，避开自己拼面在凸点凹点的老问题；
'''   ⑥ 面与地形 TIN 解析求交（平面 × 平面，线性裁剪）：交线即坡口线，与断面步长完全无关。
''' 与 TOEOFF / TOETIN 并存，互不影响；原有放坡代码一行未改。
''' </summary>
Partial Public Class Command_SweepSlope

    ''' <summary>坡口线图层（斜角/圆角分开，便于与另两条路线的结果叠看）。</summary>
    Private Const DSN_TOE_LAYER As String = "HW_试验_坡口线设计面"

    ''' <summary>最终设计曲面图层：裁剪后的复合面，直接以 3DFACE 落图。</summary>
    Private Const DSN_MESH_LAYER As String = "HW_试验_设计曲面"

    ''' <summary>
    ''' TOEDSN 裁剪后的设计面 3DFACE 图层：与 wf3dface 同层，BSSFC 按此图层名读取设计面，
    ''' 不改 BSSFC 即可直接剖切。XData 也按 BSFCX 口径写入。
    ''' </summary>
    Private Const DSN_FACE3D_LAYER As String = "HW_地形剖切_3dface"

    ''' <summary>末级坡面的最小竖向外延(m)：坡型至少走这么高，地形平缓处不必再找。</summary>
    Private Const DSN_TAIL_RISE As Double = 40.0

    ''' <summary>末级竖向外延的上限(m)：找交地时坡面最多升／降这么高，防止深沟里无限外延。</summary>
    Private Const DSN_TAIL_RISE_MAX As Double = 400.0

    ''' <summary>找交地时沿法向探测数模边界的扫描上限与步长(m)；上限只是防死循环，不截断坡面。</summary>
    Private Const DSN_TAIL_LIMIT As Double = 3000.0
    Private Const DSN_TAIL_STEP As Double = 5.0

    ''' <summary>圆角锥面的扇形弦高容差(m)：决定圆周方向划几格，与偏距成比例自适应。</summary>
    Private Const DSN_ARC_SAG As Double = 0.02

    ''' <summary>
    ''' 首交判定容差(m)：内侧采样点只要没高出地面这个量，就算「仍在地面以下」，交线照留。
    ''' 取 0.5 m 是为了容忍地面小起伏贴着坡面走的情况，避免坡口线被无谓地切碎。
    ''' </summary>
    Private Const DSN_FIRST_TOL As Double = 0.5

    ''' <summary>交线段接成线时的端点归并容差(m)：求交是闭式解，同一条棱由相邻三角各算一次，误差在 1e-9 量级。</summary>
    Private Const DSN_CHAIN_TOL As Double = 1.0E-3
    ''' <summary>同组坡口线碎链拼接容差（米）：凹角接缝两侧面片与地形求交的格网误差。</summary>
    Private Const DSN_TOE_STITCH_TOL As Double = 0.1

    Private Function DsnToeLayer() As String
        ' 与流放坡同一条标准坡口线图层，BSSEC / BSELV / BSBND / BSPLN 均按此图层识别
        Return TRIMRAY_TOE_LAYER
    End Function

    ' ===== 一张设计面 =====

    ''' <summary>
    ''' 一张设计面：Kind=0 为直线段棱柱面（沿轴向 t、法向 v 展开），Kind=1 为凸点圆角锥面（锥顶 + 方位角 + 半径）。
    ''' z = Pz + Grade·t + Sgn·EdgeZ(|v|)，两种面共用同一套坡型 EdgeZ。
    ''' </summary>
    Private Class DesignFace
        Public Id As Integer = 0
        Public Tag As String = ""
        Public Kind As Integer
        Public IsCut As Boolean = True
        Public Px As Double, Py As Double, Pz As Double      ' 段起点 / 锥顶
        Public Ux As Double, Uy As Double, Grade As Double   ' 轴向单位向量、纵坡
        Public Nx As Double, Ny As Double                    ' 左法向
        Public Side As Integer = 1                           ' +1 左 / -1 右（圆角锥面为所在侧）
        Public Vb As Double() = New Double() {}              ' 坡型偏距断点（0 起到末级外延止）
        ''' <summary>高级放坡逐级侧向延伸：各坡型带在起点/终点方向单独外延的距离(m)。</summary>
        Public AdvExtStart As Double() = Nothing
        Public AdvExtEnd As Double() = Nothing
        ''' <summary>高级放坡侧向延伸产生的第一道完整坡口线（按坡型偏距边界的第一交地点连接）。</summary>
        Public AdvStartToe As Point3d() = Nothing
        Public AdvEndToe As Point3d() = Nothing
        Public T0 As Double, T1 As Double                    ' 棱柱面沿轴范围（含两端外延）
        Public Len As Double                                 ' 本计算单元的真实轴向长度（不含外延）
        ''' <summary>斜角（Miter）凸点处本面轴向前/后外延长度：让两相邻真平面在转角处重叠，再由包络裁出真实棱线。</summary>
        Public ExtStart As Double = 0.0
        Public ExtEnd As Double = 0.0
        Public A0 As Double, A1 As Double                    ' 锥面起止方位角（弧度）
        Public Station0 As Double, Station1 As Double        ' 本面在纵线上的桩号范围（写 XData 边坡编号/名称用）
        Public RuledReady As Boolean = False                 ' 两端截面已锁定，可按截面直纹面插值高程
        Public RuledTS0 As Double, RuledTE0 As Double, RuledAlS As Double, RuledAlE As Double
        Public RuledCSZ As Double, RuledCEZ As Double
        Public GroupNo As Integer = 0                        ' 边坡编号（dt_slope_group 的 No）
        Public GroupType As String = ""                      ' 边坡类型（挖方 / 填方）
        Public GroupName As String = ""                      ' 边坡名称（W1 / T1 …）
        Public HasStartExt As Boolean = False                ' Vb 最前面是否多了起点水平延伸带
        Public FlatProfile As Boolean = False                ' 场平/起点水平延伸面：横断面坡度为 0
        Public IsField As Boolean = False                    ' 起点场平面（用于部位标注和凸凹点反向）

        ''' <summary>高级放坡专用副本：基线设计面保持只读，端部延伸只改副本。</summary>
        Public Function CloneForAdvanced() As DesignFace
            Dim c As DesignFace = CType(Me.MemberwiseClone(), DesignFace)
            If Vb IsNot Nothing Then c.Vb = CType(Vb.Clone(), Double())
            If AdvExtStart IsNot Nothing Then c.AdvExtStart = CType(AdvExtStart.Clone(), Double())
            If AdvExtEnd IsNot Nothing Then c.AdvExtEnd = CType(AdvExtEnd.Clone(), Double())
            If AdvStartToe IsNot Nothing Then c.AdvStartToe = CType(AdvStartToe.Clone(), Point3d())
            If AdvEndToe IsNot Nothing Then c.AdvEndToe = CType(AdvEndToe.Clone(), Point3d())
            Return c
        End Function
    End Class

    ''' <summary>图上取设计纵线 → 建真实设计曲面 → 与地形求交 → 同时落坡口线和裁剪后的 3DFACE 设计曲面。</summary>
    <CommandMethod("BSRAY")>
    Public Sub DrawToeByDesignFace()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "放坡 BSRAY")
        ' 原放坡明确不使用高级放坡的侧向延伸状态，防止异常中断后残留状态串入。
        _advSideMode = False
        _advUsePreselection = False

        Dim ctx As TrimContext = Nothing, faces As List(Of DesignFace) = Nothing
        Dim toe As List(Of List(Of Point3d)) = Nothing
        Dim mesh As List(Of Tri3) = Nothing
        Dim patches As List(Of Patch3) = PickTrimPatches(doc, ed, ctx, faces, toe, mesh)
        If patches Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "设计面裁剪失败，未生成坡口线和 3DFACE。")
            Return
        End If
        If toe Is Nothing Then toe = New List(Of List(Of Point3d))()
        Try
            ' 放坡不再导出诊断文件，命令栏只在末尾汇总一行。
            _dsnSilent = True
            StoreDsnPreviewCache(doc.Database, ctx.Verts, patches, toe, mesh, _model, faces, _groups)
            DrawDsnPolylines(ed, doc.Database, toe)
            WriteDsnFace3D(ed, doc.Database, False, patches, faces)
            DrawDsnFeatureLines(ed, doc.Database)
        Finally
            _dsnSilent = False
        End Try
        ed.WriteMessage(vbLf & prefix_name & "放坡完成：坡口线 " & toe.Count & " 条，设计面 " & patches.Count & " 片。")
    End Sub

    ''' <summary>
    ''' 高级放坡 BSADV：沿用 BSRAY 全套流程，但对设计面开放的法向侧边沿纵线切向延展，
    ''' 让原来停在计算单元起始/终止法向截面的侧面也能继续放坡并与地形交地。
    ''' 原 BSRAY 不受影响。
    ''' </summary>
    <CommandMethod("BSADV")>
    Public Sub DrawToeByDesignFaceAdvanced()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "高级放坡 BSADV")

        Dim ctx As TrimContext = Nothing, faces As List(Of DesignFace) = Nothing
        Dim toe As List(Of List(Of Point3d)) = Nothing
        Dim mesh As List(Of Tri3) = Nothing
        Dim patches As List(Of Patch3) = Nothing
        _advUsePreselection = True
        Try
            patches = PickTrimPatchesAdvanced(doc, ed, ctx, faces, toe, mesh)
        Finally
            _advUsePreselection = False
        End Try
        If patches Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "高级放坡设计面裁剪失败，未生成坡口线和 3DFACE。")
            Return
        End If
        If toe Is Nothing Then toe = New List(Of List(Of Point3d))()
        Try
            _dsnSilent = True
            StoreDsnPreviewCache(doc.Database, ctx.Verts, patches, toe, mesh, _model, faces, _groups)
            DrawDsnPolylines(ed, doc.Database, toe)
            WriteDsnFace3D(ed, doc.Database, False, patches, faces)
            DrawDsnFeatureLines(ed, doc.Database)
        Finally
            _dsnSilent = False
        End Try
        ed.WriteMessage(vbLf & prefix_name & "高级放坡完成：坡口线 " & toe.Count & " 条，设计面 " & patches.Count & " 片。")
    End Sub

    ' ===== TOEDSN 计算结果的内存缓存（供 TOEDVW 直接预览，不再重新选线/计算） =====
    Private Shared _dsnCacheVerts As List(Of Point3d) = Nothing
    Private Shared _dsnCachePatches As List(Of Patch3) = Nothing
    Private Shared _dsnCacheToe As List(Of List(Of Point3d)) = Nothing
    Private Shared _dsnCacheMesh As List(Of Tri3) = Nothing
    Private Shared _dsnCacheModel As TerrainModel = Nothing
    Private Shared _dsnCacheFaces As List(Of DesignFace) = Nothing
    Private Shared _dsnCacheGroups As List(Of SlopeGroup) = Nothing
    Private Shared _dsnCacheDbPtr As IntPtr = IntPtr.Zero
    Private Shared _dsnPlanReady As Boolean = False
    Private Shared _dsnPlanLinesObj As System.Data.DataTable = Nothing
    Private Shared _dsnPlanNodesObj As System.Data.DataTable = Nothing
    Private Shared _dsnPlanDbPtr As IntPtr = IntPtr.Zero
    Private Shared _dsnSilent As Boolean = False
    ''' <summary>高级放坡模式：每个计算单元都按纵线切向向两端延展；原 BSRAY 始终为 False。</summary>
    Private Shared _advSideMode As Boolean = False
    ''' <summary>高级放坡允许直接使用图形预选的设计纵线，避免在提示选择时再点一次。</summary>
    Private Shared _advUsePreselection As Boolean = False
    Private Shared _advModelTiming As String = ""
    Private Shared _advPieceTiming As String = ""
    Private Shared _advIntersectTiming As String = ""
    Private Shared Sub AdvTrace(msg As String)
        Try
            IO.File.AppendAllText("C:\Users\XD\Documents\deepseek-harness\default-workspace\bsadv_trace.txt",
                                  DateTime.Now.ToString("HH:mm:ss.fff") & " " & msg & vbLf)
        Catch
        End Try
    End Sub

    ''' <summary>保存最近一次 TOEDSN 的裁剪面片/坡口线/纵线/网格/数模，供 TOEDVW 直接构图。</summary>
    Private Shared Sub StoreDsnPreviewCache(db As Database, verts As List(Of Point3d),
                                            patches As List(Of Patch3), toe As List(Of List(Of Point3d)),
                                            mesh As List(Of Tri3), model As TerrainModel,
                                            faces As List(Of DesignFace), groups As List(Of SlopeGroup))
        _dsnCacheVerts = verts
        _dsnCachePatches = patches
        _dsnCacheToe = toe
        _dsnCacheMesh = mesh
        _dsnCacheModel = model
        _dsnCacheFaces = faces
        _dsnPlanReady = False
        _dsnPlanLinesObj = Nothing
        _dsnPlanNodesObj = Nothing
        _dsnPlanDbPtr = IntPtr.Zero
        Try
            _dsnCacheDbPtr = db.UnmanagedObject
        Catch
            _dsnCacheDbPtr = IntPtr.Zero
        End Try
        If groups IsNot Nothing Then
            _dsnCacheGroups = New List(Of SlopeGroup)(groups)
        Else
            _dsnCacheGroups = Nothing
        End If
    End Sub

    ''' <summary>BSRAY 内存缓存是否属于指定图纸数据库（避免多图切换时误用上一张图的数据）。</summary>
    Private Shared Function DsnCacheBelongsTo(db As Database) As Boolean
        If db Is Nothing OrElse _dsnCacheDbPtr = IntPtr.Zero Then Return False
        Try
            Return _dsnCacheDbPtr = db.UnmanagedObject
        Catch
            Return False
        End Try
    End Function

    Private Shared Function DsnCacheBelongsToActiveDoc() As Boolean
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return False
        Return DsnCacheBelongsTo(doc.Database)
    End Function

    Private Shared Function DsnPlanTablesBelongTo(db As Database) As Boolean
        If db Is Nothing OrElse _dsnPlanDbPtr = IntPtr.Zero Then Return False
        Try
            Return _dsnPlanDbPtr = db.UnmanagedObject
        Catch
            Return False
        End Try
    End Function

    ''' <summary>旧 BERMOFF / BSBRM 重建平面线表后登记所属图纸，BSPLN 的旧偏移法回退仍可用。</summary>
    Friend Shared Sub MarkDsnPlanTablesForActiveDoc()
        _dsnPlanLinesObj = _planLinesDt
        _dsnPlanNodesObj = _planNodesDt
        _dsnPlanReady = False
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        Try
            _dsnPlanDbPtr = If(doc Is Nothing, IntPtr.Zero, doc.Database.UnmanagedObject)
        Catch
            _dsnPlanDbPtr = IntPtr.Zero
        End Try
    End Sub




    ''' <summary>
    ''' 试验：新窗口看上面那张 3DFACE。复用三维预览窗体，坡面走本命令自己的网格（UseOwnTris），
    ''' ⑨ 三维边坡预览 BSVW 的数据来源与行为一行未改。
    ''' </summary>
    <CommandMethod("BSVW")>
    Public Sub PreviewDesignMesh3d()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "三维边坡预览（读取 BSRAY 内存缓存）BSVW")
        If _dsnCachePatches Is Nothing OrElse _dsnCacheVerts Is Nothing OrElse Not DsnCacheBelongsTo(doc.Database) Then
            ed.WriteMessage(vbLf & prefix_name & "当前图纸没有 BSRAY 的内存计算结果，请先运行 BSRAY 再预览。")
            Return
        End If
        Dim data As Preview3DData = BuildMeshPreviewData(_dsnCachePatches, _dsnCacheVerts, _dsnCacheToe, _dsnCacheMesh,
                                                         _dsnCacheFaces, _dsnCacheGroups)
        AddDsnPreviewBreakLines(data, doc.Database)
        ' 边坡线/马道线是在 BuildMeshPreviewData 之后补进预览的，必须再按边坡段切一次并写 GroupNo，
        ' 否则它们 GroupNo=0，单段切换时所有段的马道线/边坡线都会一直显示。
        If data.Groups.Count > 0 AndAlso _dsnCacheVerts IsNot Nothing AndAlso _dsnCacheVerts.Count >= 2 Then
            SplitLineByGroups(data, PathOfVerts(_dsnCacheVerts))
        End If
        ' 地形默认不显示，改为第一次勾选「地形」时才按需生成，避免打开预览时先做一遍地形取面与挖方镂空。
        If _dsnCacheModel IsNot Nothing Then
            Dim modelForTerrain As TerrainModel = _dsnCacheModel
            data.TerrainFactory = Sub() AddCutTrimTerrain(data, modelForTerrain)
        End If
        ' 桩号跟随与右下角横剖面：只在这里按需生成预览用剖面（不占 TOEDSN 算量时间）
        If _dsnCacheModel IsNot Nothing AndAlso _dsnCacheFaces IsNot Nothing Then
            ' 只建设计线桩号骨架；真正横剖面等到鼠标悬停命中桩号时再按需计算
            AddDsnPreviewProfileStations(data, _dsnCacheVerts, _dsnCacheFaces)
            Dim trisRef As New List(Of Point3d())()
            For Each q As Patch3 In _dsnCachePatches
                trisRef.Add(New Point3d() {q.P0, q.P1, q.P2})
                If q.Quad Then trisRef.Add(New Point3d() {q.P0, q.P2, q.P3})
            Next
            Dim vertsRef As List(Of Point3d) = _dsnCacheVerts
            Dim modelRef As TerrainModel = _dsnCacheModel
            Dim facesRef As List(Of DesignFace) = _dsnCacheFaces
            data.ProfileFactory = Function(st As Double) BuildDsnPreviewProfile(st, trisRef, vertsRef, modelRef, facesRef)
        End If
        ed.WriteMessage(vbLf & prefix_name & "预览数据：曲面三角 " & data.Tris.Count & "，地形三角 " &
                        data.TerrainTris.Count & "，结构线 " & data.Lines.Count & " 条（设计纵线＋坡口线＋边坡线/马道线），剖面 " &
                        data.Profiles.Count & " 条")
        ShowMeshPreview3d(data)
    End Sub

    ''' <summary>
    ''' 把 TOEDSN 缓存的裁剪设计面写成 3DFACE 并显示面图层；与 BSFCX 一样的“显式生成即显示”口径。
    ''' </summary>
    <CommandMethod("BSFCX")>
    Public Sub ShowDesignFace3D()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "生成边坡3d曲面（读取 BSRAY 内存缓存）BSFCX")
        If Not WriteDsnFace3D(ed, doc.Database, True) Then
            ed.WriteMessage(vbLf & prefix_name & "当前图纸没有 BSRAY 的内存计算结果，请先运行 BSRAY。")
        End If
    End Sub

    ''' <summary>
    ''' 可复用的 3DFACE 落图函数：统一清旧面、写 3DFACE + XData、控制面图层显示/隐藏。
    ''' patches/faces 为空时读取 TOEDSN 内存缓存。
    ''' </summary>
    Private Function WriteDsnFace3D(ed As Editor, db As Database, showFaces As Boolean,
                                    Optional patches As List(Of Patch3) = Nothing,
                                    Optional faces As List(Of DesignFace) = Nothing) As Boolean
        If patches Is Nothing Then patches = _dsnCachePatches
        If faces Is Nothing Then faces = _dsnCacheFaces
        If Not DsnCacheBelongsTo(db) Then Return False
        If patches Is Nothing OrElse faces Is Nothing OrElse patches.Count = 0 Then Return False
        DrawDsnPatches(ed, db, patches, faces, DSN_FACE3D_LAYER, showFaces)
        Return True
    End Function

    ''' <summary>面片 → 预览数据：四边面拆成两片三角（预览只画三角），设计纵线/坡口线作为结构线，包围盒给地形裁剪留余量。</summary>
    Private Shared Function BuildMeshPreviewData(patches As List(Of Patch3), verts As List(Of Point3d),
                                                 Optional toe As List(Of List(Of Point3d)) = Nothing,
                                                 Optional mesh As List(Of Tri3) = Nothing,
                                                 Optional faces As List(Of DesignFace) = Nothing,
                                                 Optional groups As List(Of SlopeGroup) = Nothing) As Preview3DData
        Dim data As New Preview3DData() With {.UseOwnTris = True}
        Dim minX As Double = Double.MaxValue, minY As Double = Double.MaxValue, minZ As Double = Double.MaxValue
        Dim maxX As Double = Double.MinValue, maxY As Double = Double.MinValue, maxZ As Double = Double.MinValue
        For Each q As Patch3 In patches
            Dim src As DesignFace = Nothing
            If faces IsNot Nothing AndAlso q.Strip >= 0 AndAlso q.Strip < faces.Count Then src = faces(q.Strip)
            Dim lvl As Integer = 1, part As String = "坡面"
            If src IsNot Nothing Then DsnLevelPart(src, q.Band, lvl, part)
            Dim gno As Integer = If(src IsNot Nothing, src.GroupNo, 0)
            Dim isBerm As Boolean = (part = "马道")
            data.Tris.Add(New Preview3DTri() With {
                .X0 = q.P0.X, .Y0 = q.P0.Y, .Z0 = q.P0.Z,
                .X1 = q.P1.X, .Y1 = q.P1.Y, .Z1 = q.P1.Z,
                .X2 = q.P2.X, .Y2 = q.P2.Y, .Z2 = q.P2.Z,
                .IsFill = Not q.Cut, .GroupNo = gno, .Level = lvl, .IsBerm = isBerm})
            If q.Quad Then
                data.Tris.Add(New Preview3DTri() With {
                    .X0 = q.P0.X, .Y0 = q.P0.Y, .Z0 = q.P0.Z,
                    .X1 = q.P2.X, .Y1 = q.P2.Y, .Z1 = q.P2.Z,
                    .X2 = q.P3.X, .Y2 = q.P3.Y, .Z2 = q.P3.Z,
                    .IsFill = Not q.Cut, .GroupNo = gno, .Level = lvl, .IsBerm = isBerm})
            End If
            For Each p As Point3d In New Point3d() {q.P0, q.P1, q.P2, q.P3}
                minX = Math.Min(minX, p.X) : maxX = Math.Max(maxX, p.X)
                minY = Math.Min(minY, p.Y) : maxY = Math.Max(maxY, p.Y)
                minZ = Math.Min(minZ, p.Z) : maxZ = Math.Max(maxZ, p.Z)
            Next
        Next
        If patches.Count = 0 Then Return data
        Dim dx As Double = maxX - minX, dy As Double = maxY - minY, dz As Double = maxZ - minZ
        data.Center = New Double() {(minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2}
        data.Radius = Math.Max(1.0, 0.5 * Math.Sqrt(dx * dx + dy * dy + dz * dz))
        If groups IsNot Nothing Then
            For Each g As SlopeGroup In groups
                data.Groups.Add(New Preview3DGroup() With {
                    .No = g.No, .TypeNo = g.TypeNo, .Name = g.Name, .IsFill = g.IsFill,
                    .StartStation = g.StartStation, .EndStation = g.EndStation})
            Next
        End If
        For i As Integer = 0 To verts.Count - 2
            data.Lines.Add(New Preview3DLine() With {
                .X0 = verts(i).X, .Y0 = verts(i).Y, .Z0 = verts(i).Z,
                .X1 = verts(i + 1).X, .Y1 = verts(i + 1).Y, .Z1 = verts(i + 1).Z,
                .Kind = Preview3DLine.KIND_DESIGN, .GroupNo = 0})
        Next
        ' 坡口线也进预览：按坡口所在面的挖/填性质分色，便于在三维窗口里核对曲面边界
        If toe IsNot Nothing Then
            For Each ln As List(Of Point3d) In toe
                If ln.Count < 2 Then Continue For
                Dim kind As Short = Preview3DLine.KIND_CUT
                If mesh IsNot Nothing Then
                    Dim mid As Point3d = ln(ln.Count \ 2)
                    Dim cut As Boolean = True
                    Dim strip As Integer = -1
                    Dim zz As Double = MeshZAt(mesh, mid.X, mid.Y, cut, strip)
                    If Not Double.IsNaN(zz) AndAlso Not cut Then kind = Preview3DLine.KIND_FILL
                End If
                For i As Integer = 0 To ln.Count - 2
                    data.Lines.Add(New Preview3DLine() With {
                        .X0 = ln(i).X, .Y0 = ln(i).Y, .Z0 = ln(i).Z,
                        .X1 = ln(i + 1).X, .Y1 = ln(i + 1).Y, .Z1 = ln(i + 1).Z,
                        .Kind = kind, .GroupNo = 0})
                Next
            Next
        End If
        If data.Groups.Count > 0 Then SplitLineByGroups(data, PathOfVerts(verts))
        Return data
    End Function

    ''' <summary>把 BSRAY 提取的三维边坡线/马道线加入三维预览结构线（Kind=KIND_BREAK），供「马道线」复选框控制显示。</summary>
    Private Shared Sub AddDsnPreviewBreakLines(data As Preview3DData, db As Database)
        If data Is Nothing OrElse db Is Nothing Then Return
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = DirectCast(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim ms As BlockTableRecord = DirectCast(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForRead), BlockTableRecord)
            For Each id As ObjectId In ms
                Dim ent As Entity = TryCast(tr.GetObject(id, OpenMode.ForRead), Entity)
                Dim p3 As Polyline3d = TryCast(ent, Polyline3d)
                If p3 Is Nothing Then Continue For
                If Not String.Equals(p3.Layer, SLOPE_LINE_LAYER, StringComparison.OrdinalIgnoreCase) AndAlso
                   Not String.Equals(p3.Layer, BERM_LINE_LAYER, StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim kind As String = LineKindOf(p3)
                If kind <> KIND_SLOPE AndAlso kind <> KIND_BERM Then Continue For
                Dim pts As New List(Of Point3d)()
                For Each vid As ObjectId In p3
                    pts.Add(DirectCast(tr.GetObject(vid, OpenMode.ForRead), PolylineVertex3d).Position)
                Next
                For i As Integer = 0 To pts.Count - 2
                    data.Lines.Add(New Preview3DLine() With {
                        .X0 = pts(i).X, .Y0 = pts(i).Y, .Z0 = pts(i).Z,
                        .X1 = pts(i + 1).X, .Y1 = pts(i + 1).Y, .Z1 = pts(i + 1).Z,
                        .Kind = Preview3DLine.KIND_BREAK, .GroupNo = 0})
                Next
            Next
            tr.Commit()
        End Using
    End Sub

    ''' <summary>开三维预览窗口（与 ⑨ 同一窗体，仅数据不同）。</summary>
    Private Shared Sub ShowMeshPreview3d(data As Preview3DData)
        Dim f As New SlopePreview3DWindow(data)
        Try
            Dim owner As IntPtr = Application.MainWindow.Handle
            If owner <> IntPtr.Zero Then
                Dim helper As New System.Windows.Interop.WindowInteropHelper(f)
                helper.Owner = owner
            End If
        Catch
        End Try
        f.ShowDialog()
    End Sub

    ''' <summary>
    ''' 两条命令共用前段：选设计纵线 → 按计算单元建面 → 裁出复合面网格。
    ''' 任一环节不成立返回 Nothing（提示已写进命令栏）。
    ''' </summary>
    Private Function PickDesignMesh(doc As Document, ed As Editor,
                                    ByRef ctx As TrimContext, ByRef faces As List(Of DesignFace),
                                    Optional ByRef pieces As List(Of BandPiece) = Nothing) As List(Of Tri3)
        AdvTrace("PickDesignMesh start")
        _advModelTiming = ""
        Dim tsw As System.Diagnostics.Stopwatch = System.Diagnostics.Stopwatch.StartNew()
        ctx = New TrimContext()
        If Not PrepareTrim(doc, ed, ctx) Then
            AdvTrace("PrepareTrim false")
            Return Nothing
        End If
        AdvTrace("PrepareTrim done")
        Dim tPrep As Long = tsw.ElapsedMilliseconds
        _toeMiter = _par.ConvexMiter
        If _model Is Nothing OrElse _model.Triangles.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "地形数模不可用。")
            Return Nothing
        End If
        If Not _par.EnabledOf(True) AndAlso Not _par.EnabledOf(False) Then
            ed.WriteMessage(vbLf & prefix_name & "挖方、填方都未启用。")
            Return Nothing
        End If
        ' 计算单元：纵线平面分段 → 遇零点再拆，单元内挖填性质唯一（坡型按该性质各取一套参数）
        _advSideMode = False
        faces = BuildDesignFaces(ctx.Verts, _par.SideSignOf(True), _par.SideSignOf(False))
        If faces.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "没有可用的设计面（纵线节点不足）。")
            Return Nothing
        End If
        AssignDsnGroups(faces)
        NormalizeStartExtensionFreeEnds(faces)
        NormalizeCutConcaveTailV(faces)
        AdvTrace("faces=" & faces.Count)
        Dim tFaces As Long = tsw.ElapsedMilliseconds
        ' 真实设计曲面：棱柱面按真平面逐带建面，转角用两相邻真平面求交（包络）裁出真实棱线，
        ' 圆角凸点保留锥面；网格与面片同源，求交坡口线、TOEDSF、TOED3F/TOEDVW 共用同一曲面。
        Dim mesh As List(Of Tri3) = BuildTrueSurface(faces, pieces)
        AdvTrace("surface done")
        _advModelTiming = "准备 " & tPrep & "、建面 " & (tFaces - tPrep) & "、曲面 " & (tsw.ElapsedMilliseconds - tFaces) & "（" & _advPieceTiming & "）、网格 " & mesh.Count
        If mesh.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "真实设计曲面网格为空。")
            Return Nothing
        End If
        Return mesh
    End Function

    ''' <summary>按纵线桩号把每张设计面归入 dt_slope_group 的边坡段（编号/类型/名称），供 3DFACE XData 使用。</summary>
    Private Sub AssignDsnGroups(faces As List(Of DesignFace))
        If _groups Is Nothing OrElse _groups.Count = 0 Then Return
        For Each f As DesignFace In faces
            Dim mid As Double = (f.Station0 + f.Station1) / 2.0
            Dim typ As String = If(f.IsCut, "挖方", "填方")
            Dim best As SlopeGroup = Nothing, bestD As Double = Double.MaxValue
            For Each g As SlopeGroup In _groups
                If g.Type <> typ Then Continue For
                Dim d As Double = 0.0
                If mid < g.StartStation Then d = g.StartStation - mid
                If mid > g.EndStation Then d = mid - g.EndStation
                If d < bestD Then bestD = d : best = g
            Next
            If best IsNot Nothing Then
                f.GroupNo = best.No : f.GroupType = best.Type : f.GroupName = best.Name
            End If
        Next
    End Sub

    ' ===== 建面 =====

    ''' <summary>找出挖方凹点相邻的两张面。</summary>
    Private Shared Function CutConcaveFaceIds(faces As List(Of DesignFace)) As HashSet(Of Integer)
        Dim marks As New HashSet(Of Integer)()
        If faces Is Nothing Then Return marks
        For Each f As DesignFace In faces
            If f.Kind <> 0 OrElse Not f.IsCut Then Continue For
            Dim peers As New List(Of DesignFace)()
            For Each g As DesignFace In faces
                If g.Kind = 0 AndAlso g.IsCut AndAlso g.Side = f.Side Then peers.Add(g)
            Next
            peers.Sort(Function(a, b) a.Station0.CompareTo(b.Station0))
            Dim fi As Integer = peers.IndexOf(f)
            If fi < 0 Then Continue For
            If fi > 0 Then
                Dim g As DesignFace = peers(fi - 1)
                Dim cr As Double = g.Ux * f.Uy - g.Uy * f.Ux
                If f.Side * cr > 1.0E-6 AndAlso f.ExtStart < 1.0E-9 AndAlso g.ExtEnd < 1.0E-9 Then
                    marks.Add(f.Id) : marks.Add(g.Id)
                End If
            End If
            If fi + 1 < peers.Count Then
                Dim g As DesignFace = peers(fi + 1)
                Dim cr As Double = f.Ux * g.Uy - f.Uy * g.Ux
                If f.Side * cr > 1.0E-6 AndAlso f.ExtEnd < 1.0E-9 AndAlso g.ExtStart < 1.0E-9 Then
                    marks.Add(f.Id) : marks.Add(g.Id)
                End If
            End If
        Next
        Return marks
    End Function

    ''' <summary>挖方凹点相邻面在同一挖方组内统一尾坡上边界，避免坡顶两张面高度不一致而露缝。</summary>
    Private Shared Sub NormalizeCutConcaveTailV(faces As List(Of DesignFace))
        If faces Is Nothing Then Return
        Dim concaveIds As HashSet(Of Integer) = CutConcaveFaceIds(faces)
        If concaveIds.Count = 0 Then Return
        Dim groups As New HashSet(Of String)()
        For Each f As DesignFace In faces
            If f.Kind = 0 AndAlso f.IsCut AndAlso concaveIds.Contains(f.Id) Then
                groups.Add(f.GroupNo.ToString() & "|" & f.Side.ToString())
            End If
        Next
        If groups.Count = 0 Then Return
        Dim maxV As New Dictionary(Of String, Double)()
        For Each f As DesignFace In faces
            If f.Kind <> 0 OrElse Not f.IsCut OrElse f.Vb Is Nothing OrElse f.Vb.Length < 2 Then Continue For
            Dim key As String = f.GroupNo.ToString() & "|" & f.Side.ToString()
            If Not groups.Contains(key) Then Continue For
            Dim v As Double = f.Vb(f.Vb.Length - 1)
            Dim cur As Double = 0.0
            If Not maxV.TryGetValue(key, cur) OrElse v > cur Then maxV(key) = v
        Next
        For Each f As DesignFace In faces
            If f.Kind <> 0 OrElse Not f.IsCut OrElse f.Vb Is Nothing OrElse f.Vb.Length < 2 Then Continue For
            Dim key As String = f.GroupNo.ToString() & "|" & f.Side.ToString()
            Dim v As Double = 0.0
            If maxV.TryGetValue(key, v) AndAlso v > f.Vb(f.Vb.Length - 1) Then
                f.Vb(f.Vb.Length - 1) = v
            End If
        Next
    End Sub

    ''' <summary>凹点处与本端相接的同侧同性质相邻面；本端有斜接延长时不算凹点。</summary>
    Private Shared Function ConcavePeer(f As DesignFace, faces As List(Of DesignFace), atStart As Boolean) As DesignFace
        If f Is Nothing OrElse faces Is Nothing OrElse f.Kind <> 0 Then Return Nothing
        If If(atStart, f.ExtStart, f.ExtEnd) > 1.0E-9 Then Return Nothing
        Dim ax As Double = If(atStart, f.Px, f.Px + f.Ux * f.Len)
        Dim ay As Double = If(atStart, f.Py, f.Py + f.Uy * f.Len)
        For Each g As DesignFace In faces
            If g Is f OrElse g.Kind <> 0 OrElse g.IsCut <> f.IsCut OrElse g.Side <> f.Side Then Continue For
            Dim gx As Double = If(atStart, g.Px + g.Ux * g.Len, g.Px)
            Dim gy As Double = If(atStart, g.Py + g.Uy * g.Len, g.Py)
            If Not Near(gx, gy, ax, ay) Then Continue For
            Dim cr As Double = If(atStart, g.Ux * f.Uy - g.Uy * f.Ux, f.Ux * g.Uy - f.Uy * g.Ux)
            If f.Side * cr > 1.0E-6 Then Return g
        Next
        Return Nothing
    End Function

    ''' <summary>诊断：逐面输出桩号、性质、坡型与端边参数，放坡与高级放坡共用。</summary>
    Private Sub DumpFaces(faces As List(Of DesignFace), diag As System.Text.StringBuilder)
        If faces Is Nothing Then Return
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            Dim sb As New System.Text.StringBuilder()
            For Each v As Double In f.Vb : sb.Append(v.ToString("F2") & ",") : Next
            diag.AppendLine("face id=" & f.Id & " group=" & f.GroupNo & " type=" & If(f.IsCut, "挖方", "填方") &
                            " side=" & f.Side & " sta=" & f.Station0.ToString("F3") & "-" & f.Station1.ToString("F3") &
                            " len=" & f.Len.ToString("F3") & " extS=" & f.ExtStart.ToString("F3") &
                            " extE=" & f.ExtEnd.ToString("F3"))
            diag.AppendLine("  ruled S t0=" & f.RuledTS0.ToString("F4") & " al=" & f.RuledAlS.ToString("F5") &
                            "  E t0=" & f.RuledTE0.ToString("F4") & " al=" & f.RuledAlE.ToString("F5") &
                            "  cSZ=" & f.RuledCSZ.ToString("F3") & " cEZ=" & f.RuledCEZ.ToString("F3"))
            diag.AppendLine("  Vb=" & sb.ToString())
        Next
    End Sub

    ''' <summary>诊断：按面统计面片数与沿 t 方向的宽度分布，用于定位窄条成因（坡口线抖动 / 交线交叉打断）。</summary>
    Private Sub DumpNarrowPatches(patches As List(Of Patch3), faces As List(Of DesignFace),
                                  diag As System.Text.StringBuilder)
        If patches Is Nothing OrElse faces Is Nothing Then Return
        Dim stat As New Dictionary(Of Integer, Double())()
        For Each p As Patch3 In patches
            If p.Strip < 0 OrElse p.Strip >= faces.Count Then Continue For
            Dim f As DesignFace = faces(p.Strip)
            If f Is Nothing OrElse f.Kind <> 0 Then Continue For
            Dim cnt As Double() = Nothing
            If Not stat.TryGetValue(p.Strip, cnt) Then
                cnt = New Double() {0.0, 0.0, 0.0, 0.0, 0.0, Double.MaxValue} : stat(p.Strip) = cnt
            End If
            cnt(0) += 1.0
            Dim tmin As Double = Double.MaxValue, tmax As Double = Double.MinValue
            For Each q As Point3d In PatchVerts(p)
                Dim t As Double = 0.0, v As Double = 0.0
                PlanParamOf(f, q.X, q.Y, t, v)
                tmin = Math.Min(tmin, t) : tmax = Math.Max(tmax, t)
            Next
            Dim w As Double = tmax - tmin
            If w < 0.02 Then
                cnt(1) += 1.0
            ElseIf w < 0.1 Then
                cnt(2) += 1.0
            ElseIf w < 0.5 Then
                cnt(3) += 1.0
            Else
                cnt(4) += 1.0
            End If
            If w < cnt(5) Then cnt(5) = w
        Next
        For Each kv As KeyValuePair(Of Integer, Double()) In stat
            diag.AppendLine("  patchStat face=" & kv.Key & " count=" & CInt(kv.Value(0)) &
                            " tWidth[<0.02 / <0.1 / <0.5 / >=0.5]=" &
                            CInt(kv.Value(1)) & "/" & CInt(kv.Value(2)) & "/" & CInt(kv.Value(3)) & "/" & CInt(kv.Value(4)) &
                            " minW=" & kv.Value(5).ToString("F4"))
        Next
    End Sub

    ''' <summary>诊断：各条坡口线的点数与相邻点距，用于判断交线是否抖动。</summary>
    Private Sub DumpToeGaps(toe As List(Of List(Of Point3d)), diag As System.Text.StringBuilder)
        If toe Is Nothing Then Return
        For i As Integer = 0 To toe.Count - 1
            Dim ln As List(Of Point3d) = toe(i)
            If ln Is Nothing OrElse ln.Count < 2 Then Continue For
            Dim minGap As Double = Double.MaxValue, sumGap As Double = 0.0
            For k As Integer = 1 To ln.Count - 1
                Dim g As Double = ln(k).DistanceTo(ln(k - 1))
                sumGap += g
                If g < minGap Then minGap = g
            Next
            diag.AppendLine("  toeStat line=" & i & " pts=" & ln.Count &
                            " minGap=" & minGap.ToString("F4") &
                            " avgGap=" & (sumGap / (ln.Count - 1)).ToString("F4"))
        Next
    End Sub

    ''' <summary>诊断：输出挖方凹点相邻两面的端边、坡型与端点截面，用于定位凹角接缝不齐。</summary>
    Private Sub DumpConcaveSeams(faces As List(Of DesignFace), diag As System.Text.StringBuilder)
        Dim ids As HashSet(Of Integer) = CutConcaveFaceIds(faces)
        If ids.Count = 0 Then
            diag.AppendLine("concave: none")
            Return
        End If
        For Each f As DesignFace In faces
            If f.Kind <> 0 OrElse Not f.IsCut OrElse Not ids.Contains(f.Id) Then Continue For
            diag.AppendLine("concave face id=" & f.Id & " group=" & f.GroupNo & " side=" & f.Side &
                            " sta=" & f.Station0.ToString("F3") & "-" & f.Station1.ToString("F3") &
                            " len=" & f.Len.ToString("F3") & " T0=" & f.T0.ToString("F3") & " T1=" & f.T1.ToString("F3") &
                            " extS=" & f.ExtStart.ToString("F3") & " extE=" & f.ExtEnd.ToString("F3"))
            diag.AppendLine("  ruled S t0=" & f.RuledTS0.ToString("F4") & " al=" & f.RuledAlS.ToString("F5") &
                            "  E t0=" & f.RuledTE0.ToString("F4") & " al=" & f.RuledAlE.ToString("F5") &
                            "  cSZ=" & f.RuledCSZ.ToString("F3") & " cEZ=" & f.RuledCEZ.ToString("F3"))
            Dim sb As New System.Text.StringBuilder()
            For Each v As Double In f.Vb : sb.Append(v.ToString("F2") & ",") : Next
            diag.AppendLine("  Vb=" & sb.ToString())
            Dim wS As Double() = Nothing, wE As Double() = Nothing
            Dim cs As Point3d = EndCross(f, faces, True, wS)
            Dim ce As Point3d = EndCross(f, faces, False, wE)
            diag.AppendLine("  crossS=(" & cs.X.ToString("F3") & "," & cs.Y.ToString("F3") & "," & cs.Z.ToString("F3") & ")" &
                            " crossE=(" & ce.X.ToString("F3") & "," & ce.Y.ToString("F3") & "," & ce.Z.ToString("F3") & ")")
        Next
    End Sub

    ''' <summary>
    ''' 起点延伸只允许在真正自由端生成；同侧、同挖填性质的主坡组在同一点接续时才算内部端点。
    ''' 异性质或异侧的相邻组只是左右各有一条边坡，本组端面仍然暴露，场平面必须保留
    ''' （判据与 EndCross / GroupStartIsFree 同一口径）。
    ''' </summary>
    Private Shared Sub NormalizeStartExtensionFreeEnds(faces As List(Of DesignFace))
        If faces Is Nothing Then Return
        Dim drop As New HashSet(Of Integer)()
        For Each f As DesignFace In faces
            If f.Kind <> 0 OrElse Not f.IsField Then Continue For
            For Each g As DesignFace In faces
                If g.Kind <> 0 OrElse g.IsField OrElse g.GroupNo = f.GroupNo Then Continue For
                If g.IsCut <> f.IsCut OrElse g.Side <> -f.Side Then Continue For
                If Math.Abs(g.Station1 - f.Station0) < 1.0E-3 Then drop.Add(f.Id) : Exit For
            Next
        Next
        If drop.Count = 0 Then Return
        faces.RemoveAll(Function(x As DesignFace) x.IsField AndAlso drop.Contains(x.Id))
        For i As Integer = 0 To faces.Count - 1 : faces(i).Id = i : Next
    End Sub

    ''' <summary>
    ''' 逐计算单元建面：纵线平面分段先按零点（解析求交）拆开，单元内挖填性质唯一，坡型取该性质那一套参数。
    ''' 段端外延只在转角两侧单元性质相同时才做（异性质的两张坡面互不相干，延长只会叠面）。
    ''' 圆角模式下再给该侧凸角补圆角锥面。
    ''' </summary>
    Private Function BuildDesignFaces(verts As List(Of Point3d), cutSide As Integer, fillSide As Integer) As List(Of DesignFace)
        Dim faces As New List(Of DesignFace)()
        Dim segs As New List(Of Point3d())() : Dim lens As New List(Of Double)() : Dim src As New List(Of Integer)()
        For i As Integer = 0 To verts.Count - 2
            Dim L As Double = Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
            If L < 1.0E-6 Then Continue For
            segs.Add(New Point3d() {verts(i), verts(i + 1)}) : lens.Add(L) : src.Add(i)
        Next
        If segs.Count = 0 Then Return faces
        Dim st(segs.Count) As Double
        For k As Integer = 0 To segs.Count - 1 : st(k + 1) = st(k) + lens(k) : Next

        ' 零点：设计纵线 × 数模解析求交（与 wfpsw 同一口径），SEG 段号 / OFFSET 段内偏距
        Dim zs As New List(Of Double)() : For Each p As Point3d In verts : zs.Add(p.Z) : Next
        Dim zeros As System.Data.DataTable = ZeroPointFinder.Find(ZeroPointFinder.LineTable(verts, zs.ToArray()), _model, 0.5)

        ' 一、先按零点切出计算单元：{段号, 起偏距, 止偏距, 1=挖 0=填}
        ' 凸点、凹点（纵线折点）永远是单元边界：单元只在一个平面分段内切分，零点只在分段内部再拆
        Dim units As New List(Of Double())()
        For k As Integer = 0 To segs.Count - 1
            Dim offs As New List(Of Double)()
            offs.Add(0.0)
            For Each r As DataRow In zeros.Rows
                If CInt(r(ZeroPointFinder.Z_SEG)) = src(k) Then
                    Dim o As Double = CDbl(r(ZeroPointFinder.Z_OFF))
                    If o > 1.0E-6 AndAlso o < lens(k) - 1.0E-6 Then offs.Add(o)
                End If
            Next
            offs.Sort() : offs.Add(lens(k))
            For j As Integer = 0 To offs.Count - 2
                If offs(j + 1) - offs(j) < 1.0E-3 Then Continue For
                Dim isCut As Boolean = UnitIsCut(k, offs(j), offs(j + 1), segs, lens)
                If _par.EnabledOf(isCut) Then                       ' 该性质未启用放坡参数时整段不建面
                    Dim unitSide As Integer = If(isCut, cutSide, fillSide)
                    units.Add(New Double() {k, offs(j), offs(j + 1), If(isCut, 1.0, 0.0), unitSide})
                End If
            Next
        Next

        ' 二、逐单元建棱柱面：方向、纵坡全取本单元所在那一段直线，单元内不可能转折
        ' 段端不外延：计算单元的设计面止于自身起终点的法向截面，转角处的楔口由「角平分截面」两侧共用，不靠轴向加长
        Dim fieldFaces As New List(Of DesignFace)()
        For i As Integer = 0 To units.Count - 1
            Dim u As Double() = units(i), k As Integer = CInt(u(0))
            Dim a As Point3d = segs(k)(0), b As Point3d = segs(k)(1), L As Double = lens(k)
            Dim isCut As Boolean = u(3) > 0.5
            Dim side As Integer = CInt(u(4))
            Dim f As New DesignFace()
            f.Kind = 0 : f.IsCut = isCut : f.Side = side
            f.Ux = (b.X - a.X) / L : f.Uy = (b.Y - a.Y) / L : f.Nx = -f.Uy : f.Ny = f.Ux
            f.Grade = (b.Z - a.Z) / L
            f.Px = a.X + f.Ux * u(1) : f.Py = a.Y + f.Uy * u(1) : f.Pz = a.Z + f.Grade * u(1)
            f.T0 = 0.0 : f.T1 = u(2) - u(1) : f.Len = u(2) - u(1)
            f.Station0 = st(k) + u(1) : f.Station1 = st(k) + u(2)
            f.Vb = ProfileBreaksForFace(f)
            ' 斜角模式凸点：本面往转角外延长，相邻两面在转角处重叠（凹点不需要延长，原有域已重叠）
            If _par.ConvexMiterOf(isCut) Then
                Dim vMax As Double = f.Vb(f.Vb.Length - 1)
                If u(1) <= 1.0E-6 AndAlso k > 0 AndAlso IsConvexCorner(segs, lens, k, side) AndAlso
                   HasUnitAtCorner(units, lens, k - 1, True, side, isCut) Then
                    f.ExtStart = MiterExtent(segs, lens, k, side, vMax)
                End If
                If u(2) >= L - 1.0E-6 AndAlso k < segs.Count - 1 AndAlso IsConvexCorner(segs, lens, k + 1, side) AndAlso
                   HasUnitAtCorner(units, lens, k + 1, False, side, isCut) Then
                    f.ExtEnd = MiterExtent(segs, lens, k + 1, side, vMax)
                End If
            End If
            f.Tag = "段" & (k + 1) & If(isCut, "挖", "填") & If(side > 0, "左", "右") & Format(u(1), "0.#") & "-" & Format(u(2), "0.#")
            faces.Add(f)
            ' 起点水平延伸交地 = 场平：在放坡反方向另建一张坡度 0 的独立放坡面，直接走放坡求交出坡口线，
            ' 不与主坡坡型混在一起。两侧各有自己的端边截面、锥面和坡口线。
            If _par.StartExtendOf(isCut) Then
                Dim ff As New DesignFace()
                ff.Kind = 0 : ff.IsCut = isCut : ff.Side = -side
                ff.FlatProfile = True : ff.IsField = True
                ff.Ux = f.Ux : ff.Uy = f.Uy : ff.Nx = f.Nx : ff.Ny = f.Ny : ff.Grade = f.Grade
                ff.Px = f.Px : ff.Py = f.Py : ff.Pz = f.Pz
                ff.T0 = f.T0 : ff.T1 = f.T1 : ff.Len = f.Len
                ff.Station0 = f.Station0 : ff.Station1 = f.Station1
                Dim ext As Double = FieldExtentOf(ff)
                If ext > 1.0E-6 Then
                    ff.Vb = New Double() {0.0, ext}
                    ff.Tag = "场平" & f.Tag
                    fieldFaces.Add(ff)
                End If
            End If
        Next

        ' 三、圆角模式：凸侧两段面收到转角法线为止，空出的扇形由锥面填满（锥顶=凸点，母线=坡型）
        Dim sides As New List(Of Integer) From {cutSide}
        If fillSide <> cutSide Then sides.Add(fillSide)
        For Each side As Integer In sides
            For k As Integer = 1 To segs.Count - 1
                If Not IsConvexCorner(segs, lens, k, side) Then Continue For
                Dim c As Point3d = segs(k)(0)
                Dim nc As Double = CornerNature(units, lens, k, side)  ' 该侧转角两侧单元性质，不一致（转角正落在零点）不建锥面
                If nc < 0.0 Then Continue For
                Dim cornerCut As Boolean = nc > 0.5
                If Not _par.EnabledOf(cornerCut) Then Continue For
                If _par.ConvexMiterOf(cornerCut) Then Continue For
                Dim u1 As Double() = SegDir(segs(k - 1), lens(k - 1))
                Dim u2 As Double() = SegDir(segs(k), lens(k))
                Dim f As New DesignFace()
                f.Kind = 1 : f.IsCut = cornerCut : f.Side = side
                f.Px = c.X : f.Py = c.Y : f.Pz = c.Z
                f.Station0 = st(k) : f.Station1 = st(k)
                Dim th0 As Double = Math.Atan2(u1(0) * side, -u1(1) * side)
                Dim d As Double = Math.Atan2(u2(0) * side, -u2(1) * side) - th0
                While d > Math.PI : d -= 2.0 * Math.PI : End While
                While d <= -Math.PI : d += 2.0 * Math.PI : End While
                f.A0 = th0 : f.A1 = th0 + d
                f.Vb = ProfileBreaksForFace(f)
                f.Tag = "凸角" & k & If(side > 0, "左", "右") & "圆角"
                faces.Add(f)
            Next
        Next
        faces.AddRange(fieldFaces)
        ' 场平侧与主坡凹凸相反：主坡凹点处场平是凸点，补场平圆角锥面；主坡凸点处场平是凹点，不建锥面，重叠由裁剪处理。
        For Each side As Integer In sides
            For k As Integer = 1 To segs.Count - 1
                If IsConvexCorner(segs, lens, k, side) Then Continue For
                Dim floorCut As Double = CornerNature(units, lens, k, side)
                If floorCut < 0.0 Then Continue For
                If Not _par.StartExtendOf(floorCut > 0.5) Then Continue For
                Dim cornerSta As Double = st(k)
                Dim maxExt As Double = 0.0
                For Each f2 As DesignFace In fieldFaces
                    If f2.IsCut <> (floorCut > 0.5) OrElse f2.Side <> -side Then Continue For
                    If Math.Abs(f2.Station0 - cornerSta) > 1.0E-3 AndAlso Math.Abs(f2.Station1 - cornerSta) > 1.0E-3 Then Continue For
                    maxExt = Math.Max(maxExt, f2.Vb(f2.Vb.Length - 1))
                Next
                If maxExt <= 1.0E-6 Then Continue For
                Dim fieldSide As Integer = -side
                Dim c As Point3d = segs(k)(0)
                Dim u1 As Double() = SegDir(segs(k - 1), lens(k - 1))
                Dim u2 As Double() = SegDir(segs(k), lens(k))
                Dim f As New DesignFace()
                f.Kind = 1 : f.IsCut = (floorCut > 0.5) : f.Side = fieldSide
                f.FlatProfile = True : f.IsField = True
                f.Px = c.X : f.Py = c.Y : f.Pz = c.Z
                f.Station0 = cornerSta : f.Station1 = cornerSta
                Dim th0 As Double = Math.Atan2(u1(0) * fieldSide, -u1(1) * fieldSide)
                Dim d As Double = Math.Atan2(u2(0) * fieldSide, -u2(1) * fieldSide) - th0
                While d > Math.PI : d -= 2.0 * Math.PI : End While
                While d <= -Math.PI : d += 2.0 * Math.PI : End While
                f.A0 = th0 : f.A1 = th0 + d
                f.Vb = New Double() {0.0, maxExt}
                f.Tag = "场平凸角" & k & If(fieldSide > 0, "左", "右") & "圆角"
                faces.Add(f)
            Next
        Next
        Return TagFaces(faces)
    End Function

    ''' <summary>单元挖填性质：取单元中部一点比「设计高程 − 地形高程」，设计低于地形为挖。</summary>
    Private Function UnitIsCut(k As Integer, ta As Double, tb As Double,
                                segs As List(Of Point3d()), lens As List(Of Double)) As Boolean
        Dim a As Point3d = segs(k)(0), b As Point3d = segs(k)(1)
        Dim ux As Double = (b.X - a.X) / lens(k), uy As Double = (b.Y - a.Y) / lens(k)
        Dim m As Double = (ta + tb) / 2.0
        Dim zD As Double = a.Z + (b.Z - a.Z) * (m / lens(k))
        Dim g As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(a.X + ux * m, a.Y + uy * m, False))
        If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Return True      ' 无地形时按挖方处理（与原默认一致）
        Return g.Value > zD
    End Function

    ''' <summary>转角两侧单元的性质（1 挖 / 0 填）；两侧不一致返回 -1（转角正落在零点上）。</summary>
    Private Shared Function CornerNature(units As List(Of Double()), lens As List(Of Double), k As Integer, side As Integer) As Double
        Dim prev As Double = -1.0, nextU As Double = -1.0
        For Each u As Double() In units
            If u.Length < 5 OrElse CInt(u(4)) <> side Then Continue For
            If CInt(u(0)) = k - 1 AndAlso Math.Abs(u(2) - lens(k - 1)) < 1.0E-6 Then prev = u(3)
            If CInt(u(0)) = k AndAlso u(1) < 1.0E-6 Then nextU = u(3)
        Next
        Return If(prev = nextU, prev, -1.0)
    End Function

    ''' <summary>相邻段在该侧、该挖填性质下是否有面（用于决定斜角凸点是否需要向外延长）。</summary>
    Private Shared Function HasUnitAtCorner(units As List(Of Double()), lens As List(Of Double),
                                            segIndex As Integer, atEnd As Boolean,
                                            side As Integer, isCut As Boolean) As Boolean
        For Each u As Double() In units
            If u.Length < 5 OrElse CInt(u(0)) <> segIndex OrElse CInt(u(4)) <> side Then Continue For
            If (u(3) > 0.5) <> isCut Then Continue For
            If atEnd Then
                If Math.Abs(u(2) - lens(segIndex)) < 1.0E-6 Then Return True
            Else
                If u(1) < 1.0E-6 Then Return True
            End If
        Next
        Return False
    End Function

    ''' <summary>统一编号（网格颜色与命令栏汇报共用）。</summary>
    Private Shared Function TagFaces(faces As List(Of DesignFace)) As List(Of DesignFace)
        For i As Integer = 0 To faces.Count - 1 : faces(i).Id = i : Next
        Return faces
    End Function

    ''' <summary>段的平面单位方向。</summary>
    Private Shared Function SegDir(s As Point3d(), L As Double) As Double()
        Return New Double() {(s(1).X - s(0).X) / L, (s(1).Y - s(0).Y) / L}
    End Function

    ''' <summary>第 corner 个转角（第 corner-1 段与第 corner 段之间）在该侧是不是凸角（转角外侧）。</summary>
    Private Shared Function IsConvexCorner(segs As List(Of Point3d()), lens As List(Of Double),
                                           corner As Integer, side As Integer) As Boolean
        Dim u1 As Double() = SegDir(segs(corner - 1), lens(corner - 1))
        Dim u2 As Double() = SegDir(segs(corner), lens(corner))
        Return side * (u1(0) * u2(1) - u1(1) * u2(0)) < 0.0
    End Function

    ''' <summary>
    ''' 坡头偏距断点：0 → 各级坡顶/马道外缘 → 终点控制外延。
    ''' 起点水平延伸交地不再并入主坡坡型，另建独立的场平面（IsField）。
    ''' </summary>
    Private Function ProfileBreaksForFace(f As DesignFace) As Double()
        Dim n As Integer = _par.CountOf(f.IsCut)
        Dim vs As New List(Of Double)()
        f.HasStartExt = False
        vs.Add(0.0)
        For j As Integer = 1 To n
            vs.Add(_par.TopO(f.IsCut, j, 1.0))
            vs.Add(_par.BermO(f.IsCut, j, 1.0))
        Next
        vs.Add(TailVEnd(f.IsCut, TailRiseOf(f)))
        vs.Sort()
        Dim res As New List(Of Double)()
        For Each v As Double In vs
            If res.Count = 0 OrElse v - res(res.Count - 1) > 1.0E-6 Then res.Add(v)
        Next
        Return res.ToArray()
    End Function

    ''' <summary>场平面从设计纵线向放坡反方向延到交地的宽度：逐采样断面取首个交地点，全段取最远并加一个步长；
    ''' 该断面走到数模边界仍未交地时取边界，与末级水平延伸同一口径。</summary>
    Private Function FieldExtentOf(f As DesignFace) As Double
        Dim s0 As Double = f.T0, s1 As Double = f.T1
        Dim nS As Integer = Math.Max(8, Math.Min(24, CInt(Math.Abs(s1 - s0) / 20.0) + 1))
        Dim far As Double = 0.0
        For i As Integer = 0 To nS
            Dim a As Double = s0 + (s1 - s0) * i / nS
            Dim p0 As Point3d = FacePt(f, a, 0.0)
            Dim g0 As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p0.X, p0.Y, False))
            Dim prevDiff As Double = If(g0.HasValue AndAlso Not Double.IsNaN(g0.Value), g0.Value - p0.Z, Double.NaN)
            Dim prevV As Double = 0.0, lastValid As Double = 0.0
            Dim found As Boolean = False
            Dim v As Double = DSN_TAIL_STEP
            Do While v <= DSN_TAIL_LIMIT
                Dim p As Point3d = FacePt(f, a, v)
                Dim g As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p.X, p.Y, False))
                If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Exit Do
                lastValid = v
                Dim diff As Double = g.Value - p.Z
                If Not Double.IsNaN(prevDiff) AndAlso ((prevDiff <= 0.0 AndAlso diff >= 0.0) OrElse (prevDiff >= 0.0 AndAlso diff <= 0.0)) Then
                    Dim den As Double = Math.Abs(prevDiff) + Math.Abs(diff)
                    Dim t As Double = If(den < 1.0E-9, 0.0, Math.Abs(prevDiff) / den)
                    far = Math.Max(far, prevV + (v - prevV) * t)
                    found = True : Exit Do
                End If
                prevDiff = diff : prevV = v
                v += DSN_TAIL_STEP
            Loop
            If Not found Then far = Math.Max(far, lastValid)
        Next
        If far <= 1.0E-6 Then Return 0.0
        Return far + DSN_TAIL_STEP
    End Function

    ''' <summary>该面终点方式3的水平延伸末端偏距：按末级坡顶高程水平找交地，找不到到数模边界。</summary>
    Private Function TailHorizontalEndOf(f As DesignFace) As Double
        Dim vB As Double = _par.BermO(f.IsCut, _par.CountOf(f.IsCut), 1.0)
        Dim sgn As Double = If(f.IsCut, 1.0, -1.0)
        Dim s0 As Double = If(f.Kind = 0, f.T0, f.A0), s1 As Double = If(f.Kind = 0, f.T1, f.A1)
        Dim nS As Integer = Math.Max(8, Math.Min(24, CInt(Math.Abs(s1 - s0) / 20.0) + 1))
        Dim far As Double = vB
        For i As Integer = 0 To nS
            Dim a As Double = s0 + (s1 - s0) * i / nS
            Dim z0 As Double = If(f.Kind = 0, f.Pz + f.Grade * a, f.Pz)
            Dim target As Double = z0 + sgn * EdgeZ(f.IsCut, vB)
            Dim prevDiff As Double = Double.NaN, prevV As Double = vB
            Dim v As Double = vB + DSN_TAIL_STEP
            Dim lastValid As Double = vB
            Dim found As Boolean = False
            Do While v <= vB + DSN_TAIL_LIMIT
                Dim p As Point3d = PointAt(f, a, v)
                Dim g As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p.X, p.Y, False))
                If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Exit Do
                lastValid = v
                Dim diff As Double = g.Value - target
                If Not Double.IsNaN(prevDiff) AndAlso ((prevDiff <= 0.0 AndAlso diff >= 0.0) OrElse (prevDiff >= 0.0 AndAlso diff <= 0.0)) Then
                    Dim den As Double = Math.Abs(prevDiff) + Math.Abs(diff)
                    Dim t As Double = If(den < 1.0E-9, 0.0, Math.Abs(prevDiff) / den)
                    far = Math.Max(far, prevV + (v - prevV) * t)
                    found = True : Exit Do
                End If
                prevDiff = diff : prevV = v
                v += DSN_TAIL_STEP
            Loop
            If Not found Then far = Math.Max(far, lastValid)
        Next
        Return far + DSN_TAIL_STEP
    End Function

    ''' <summary>按面类型取参数点（棱柱=t,v；锥面=方位角,径向距离）。</summary>
    Private Function PointAt(f As DesignFace, a As Double, v As Double) As Point3d
        Return If(f.Kind = 0, FacePt(f, a, v), ConePt(f, a, v))
    End Function

    ''' <summary>末级外延的水平量：按末级坡率的横向增量；末级为垂直级或「垂直延伸交地」时按 1:0.02 近似（面必须是 z=f(x,y)）。</summary>
    Private Function TailVEnd(isCut As Boolean, tailRise As Double) As Double
        Dim n As Integer = _par.CountOf(isCut)
        Dim vB As Double = _par.BermO(isCut, n, 1.0)
        Return vB + TailSlope(isCut) * tailRise
    End Function

    ''' <summary>
    ''' 这张面的末级外延高差(m)：末级按坡比一直延到数模边界（再往外没有地形数据）为止。
    ''' 首个交地点之后还可能再出地、再交地，只有延到边界才都算得到；边界由逐站向外探测得到，
    ''' 不设固定最大偏距，也不用「第一次穿出地面」当截断条件。
    ''' </summary>
    Private Function TailRiseOf(f As DesignFace) As Double
        Dim vB As Double = _par.BermO(f.IsCut, _par.CountOf(f.IsCut), 1.0)
        Dim s0 As Double = If(f.Kind = 0, f.T0, f.A0), s1 As Double = If(f.Kind = 0, f.T1, f.A1)
        Dim nS As Integer = Math.Max(8, Math.Min(24, CInt(Math.Abs(s1 - s0) / 20.0) + 1))
        Dim far As Double = 0.0
        For i As Integer = 0 To nS
            Dim a As Double = s0 + (s1 - s0) * i / nS
            Dim v As Double = vB
            Do While v <= DSN_TAIL_LIMIT
                Dim p As Point3d = If(f.Kind = 0, FacePt(f, a, v), ConePt(f, a, v))
                Dim g As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p.X, p.Y, False))
                If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Exit Do
                far = Math.Max(far, v)
                v += DSN_TAIL_STEP
            Loop
        Next
        If far <= vB Then Return DSN_TAIL_RISE
        Return (far - vB + DSN_TAIL_STEP) / TailSlope(f.IsCut)
    End Function

    Private Function TailSlope(isCut As Boolean) As Double
        Dim m As Double = _par.MAt(isCut, _par.CountOf(isCut))
        If _par.TailModeOf(isCut) = 2 OrElse m <= 0.01 Then Return 0.02
        Return m
    End Function

    ''' <summary>
    ''' 坡型上升量（正值）：0 起逐级 1:m 爬升 + 马道平台，走完设定级数后按末级坡率外延。
    ''' 末级坡率按「1:m 的 m」理解（与 TailVEnd 一致），上升量是 (v−vB)/m；原先乘 m，填方 1:0.5 被做成了 1:2，坡面明显变缓。
    ''' </summary>
    Private Function EdgeZ(isCut As Boolean, v As Double) As Double
        Dim n As Integer = _par.CountOf(isCut)
        Dim vB As Double = _par.BermO(isCut, n, 1.0)
        ' 起点延伸按相反挖填类型、反向 1:9999 坡型处理：挖方起点按填方向下，填方起点按挖方向上。
        If v < 0.0 Then Return v / 9999.0
        If v <= vB + 1.0E-9 Then Return _par.ProfileZ(isCut, 0.0, 1, v)
        If _par.TailModeOf(isCut) = 3 Then Return _par.ProfileZ(isCut, 0.0, 1, vB)
        Dim m As Double = TailSlope(isCut)
        Return _par.ProfileZ(isCut, 0.0, 1, vB) + (v - vB) / m
    End Function

    ' ===== 网格 =====

    ''' <summary>把一张面吐成三角形：棱柱面每条坡型带一片四边形（严格平面）；锥面按弦高容差划扇格。</summary>
    Private Sub EmitFace(mesh As List(Of Tri3), f As DesignFace)
        Dim t0 As Double = f.T0, t1 As Double = f.T1
        If f.Kind = 0 Then
            For i As Integer = 0 To f.Vb.Length - 2
                AddMeshTri(mesh, FacePt(f, t0, f.Vb(i)), FacePt(f, t1, f.Vb(i)),
                           FacePt(f, t1, f.Vb(i + 1)), FacePt(f, t0, f.Vb(i + 1)), f.IsCut, f.Id)
            Next
            Return
        End If
        Dim span As Double = f.A1 - f.A0
        ' 扇格细分只为坡面本身够圆滑，末级外延到几百米后再跟着加密，锥顶附近全是细条，交线必碎
        Dim vMax As Double = Math.Max(f.Vb(Math.Max(0, f.Vb.Length - 2)), 1.0)
        Dim stepA As Double = 2.0 * Math.Acos(Math.Max(-1.0, 1.0 - DSN_ARC_SAG / vMax))
        Dim nA As Integer = Math.Max(2, CInt(Math.Ceiling(Math.Abs(span) / stepA)))
        For i As Integer = 0 To nA - 1
            Dim th0 As Double = f.A0 + span * i / nA, th1 As Double = f.A0 + span * (i + 1) / nA
            For j As Integer = 0 To f.Vb.Length - 2
                AddMeshTri(mesh,
                           ConePt(f, th0, f.Vb(j)), ConePt(f, th1, f.Vb(j)),
                           ConePt(f, th1, f.Vb(j + 1)), ConePt(f, th0, f.Vb(j + 1)), f.IsCut, f.Id)
            Next
        Next
    End Sub

    Private Function FacePt(f As DesignFace, t As Double, v As Double) As Point3d
        Dim x As Double = f.Px + f.Ux * t + f.Nx * f.Side * v
        Dim y As Double = f.Py + f.Uy * t + f.Ny * f.Side * v
        Return New Point3d(x, y, FaceZAt(f, t, v))
    End Function

    ''' <summary>
    ''' 棱柱面高程：两端截面按角平分截面锁定，截面之间对 (t,v) 做直纹插值；
    ''' 截面高程 = 转角点高程 + 坡型落差。避免相邻段纵坡不同时，同一角平分截面上
    ''' 两张真平面各算各的高程而在坡口线/马道线处出现错台。
    ''' </summary>
    Private Function FaceZAt(f As DesignFace, t As Double, v As Double) As Double
        Dim sgn As Double = If(f.IsCut, 1.0, -1.0)
        Dim ez As Double = If(f.FlatProfile, If(f.IsField, -v / 9999.0, 0.0), EdgeZ(f.IsCut, v))
        If f.Kind <> 0 OrElse Not f.RuledReady Then
            Return f.Pz + f.Grade * t + sgn * ez
        End If
        Dim tS As Double = f.RuledTS0 + f.RuledAlS * v
        Dim tE As Double = f.RuledTE0 + f.RuledAlE * v
        Dim den As Double = tE - tS
        Dim u As Double = If(Math.Abs(den) < 1.0E-12, 0.0, (t - tS) / den)
        Dim zS As Double = f.RuledCSZ + sgn * ez
        Dim zE As Double = f.RuledCEZ + sgn * ez
        Return zS + u * (zE - zS)
    End Function

    Private Function ConePt(f As DesignFace, th As Double, v As Double) As Point3d
        Dim ez As Double
        If f.FlatProfile Then
            ez = If(f.IsField, -v / 9999.0, 0.0)
        Else
            ez = EdgeZ(f.IsCut, v)
        End If
        Return New Point3d(f.Px + Math.Cos(th) * v, f.Py + Math.Sin(th) * v,
                           f.Pz + If(f.IsCut, 1.0, -1.0) * ez)
    End Function

    ' ===== 复合面：每张面裁到「自己是包络」的区域，拼成不重叠的整面 =====




    ''' <summary>
    ''' 端点截面：转角处返回转角点、射线取两面法向之和（角平分方向）；自由端返回本面轴线端点、射线取本面法向。
    ''' 圆角模式的凸角由锥面填楔口，棱柱只收到自己端点的法线上。
    ''' </summary>
    Private Function EndCross(f As DesignFace, faces As List(Of DesignFace), atStart As Boolean,
                              ByRef w As Double()) As Point3d
        Dim nx As Double = f.Nx * f.Side, ny As Double = f.Ny * f.Side
        Dim ax As Double = If(atStart, f.Px, f.Px + f.Ux * f.Len)
        Dim ay As Double = If(atStart, f.Py, f.Py + f.Uy * f.Len)
        Dim az As Double = If(atStart, f.Pz, f.Pz + f.Grade * f.Len)
        w = New Double() {nx, ny}
        If ConeAt(faces, f, ax, ay) Then Return New Point3d(ax, ay, az)
        For Each g As DesignFace In faces
            If g Is f OrElse g.Kind <> 0 OrElse g.IsCut <> f.IsCut Then Continue For
            If g.IsField <> f.IsField OrElse g.Side <> f.Side Then Continue For
            If Not (Near(g.Px, g.Py, ax, ay) OrElse
                    Near(g.Px + g.Ux * g.Len, g.Py + g.Uy * g.Len, ax, ay)) Then Continue For
            Dim bx As Double = nx + g.Nx * g.Side, by As Double = ny + g.Ny * g.Side
            Dim bl As Double = Math.Sqrt(bx * bx + by * by)
            If bl > 1.0E-9 Then w = New Double() {bx / bl, by / bl}
            Return New Point3d(ax, ay, az)
        Next
        Dim t As Double = If(atStart, f.T0, f.T1)
        Return New Point3d(f.Px + f.Ux * t, f.Py + f.Uy * t, f.Pz + f.Grade * t)
    End Function

    ''' <summary>该转角点是否有同类锥面（圆角模式才建锥面；场平与主坡各自成套，互不配对）。</summary>
    Private Shared Function ConeAt(faces As List(Of DesignFace), f As DesignFace,
                                   x As Double, y As Double) As Boolean
        For Each g As DesignFace In faces
            If g.Kind = 1 AndAlso g.IsField = f.IsField AndAlso g.Side = f.Side AndAlso
               g.IsCut = f.IsCut AndAlso Near(g.Px, g.Py, x, y) Then Return True
        Next
        Return False
    End Function

    Private Shared Function Near(ax As Double, ay As Double, bx As Double, by As Double) As Boolean
        Return Math.Abs(ax - bx) < 0.5 AndAlso Math.Abs(ay - by) < 0.5
    End Function

    ''' <summary>
    ''' 最终设计曲面在 (x,y) 处的高程；不在面上返回 NaN，cut 回传该处的挖填性质，strip 回传所属面号。
    ''' 复合面理论上不重叠，裁剪残余的叠面则按包络取（挖取低／填取高），不按三角形先后取第一个。
    ''' </summary>
    Private Shared Function MeshZAt(mesh As List(Of Tri3), x As Double, y As Double,
                                    ByRef cut As Boolean, ByRef strip As Integer) As Double
        Dim best As Double = Double.NaN
        strip = -1
        For Each t As Tri3 In mesh
            If x < t.MinX OrElse x > t.MaxX OrElse y < t.MinY OrElse y > t.MaxY Then Continue For
            Dim x1 As Double = t.A.X, y1 As Double = t.A.Y, x2 As Double = t.B.X, y2 As Double = t.B.Y
            Dim den As Double = (y2 - t.C.Y) * (x1 - t.C.X) + (t.C.X - x2) * (y1 - t.C.Y)
            If Math.Abs(den) < 1.0E-12 Then Continue For
            Dim l1 As Double = ((y2 - t.C.Y) * (x - t.C.X) + (t.C.X - x2) * (y - t.C.Y)) / den
            Dim l2 As Double = ((t.C.Y - y1) * (x - t.C.X) + (x1 - t.C.X) * (y - t.C.Y)) / den
            Dim l3 As Double = 1.0 - l1 - l2
            If l1 < -1.0E-6 OrElse l2 < -1.0E-6 OrElse l3 < -1.0E-6 Then Continue For
            Dim z As Double = l1 * t.A.Z + l2 * t.B.Z + l3 * t.C.Z
            If Double.IsNaN(best) Then
                cut = t.Cut : best = z : strip = t.Strip
            ElseIf t.Cut = cut AndAlso (If(cut, z < best, z > best)) Then
                best = z : strip = t.Strip
            End If
        Next
        Return best
    End Function

    Private Shared Function MeshZAt(mesh As List(Of Tri3), x As Double, y As Double, ByRef cut As Boolean) As Double
        Dim strip As Integer = -1
        Return MeshZAt(mesh, x, y, cut, strip)
    End Function

    ''' <summary>设计纵线上的最近点（平面垂足，端点内收）。</summary>
    Private Shared Sub AxisFoot(verts As List(Of Point3d), x As Double, y As Double,
                                     ByRef fx As Double, ByRef fy As Double)
        Dim best As Double = Double.MaxValue
        fx = verts(0).X : fy = verts(0).Y
        For i As Integer = 0 To verts.Count - 2
            Dim ax As Double = verts(i).X, ay As Double = verts(i).Y
            Dim dx As Double = verts(i + 1).X - ax, dy As Double = verts(i + 1).Y - ay
            Dim l2 As Double = dx * dx + dy * dy
            Dim t As Double = If(l2 < 1.0E-12, 0.0, ((x - ax) * dx + (y - ay) * dy) / l2)
            t = Math.Max(0.0, Math.Min(1.0, t))
            Dim px As Double = ax + dx * t, py As Double = ay + dy * t
            Dim d As Double = (x - px) ^ 2 + (y - py) ^ 2
            If d < best Then
                best = d : fx = px : fy = py
            End If
        Next
    End Sub

    ' ===== 接线：拼成平面图再走线 =====

    ''' <summary>一个切点：参数位置 + 该点的坐标（T 形接点直接取对方端点，保证两边落到同一个节点）。</summary>
    Private Class CutPt
        Public T As Double
        Public P As Point3d
    End Class

    ''' <summary>
    ''' 交线段拼成平面图再走线：端点落在别的线段中间（T 形）、两段中间交叉（X 形）都要先切成节点，
    ''' 只认端点对端点会把一条线画成几十截。分叉处取转角最小的延续，避免把线走成折返。
    ''' </summary>
    Private Shared Function ChainGraph(segs As List(Of Point3d()), tol As Double) As List(Of List(Of Point3d))
        Dim lines As New List(Of List(Of Point3d))()
        If segs.Count = 0 Then Return lines
        Dim tol2 As Double = tol * tol

        ' 一、每段记下要切开的切点：两端 + 与别的段交叉处 + 被别的段端点搭上处
        Dim cuts As New List(Of List(Of CutPt))()
        For i As Integer = 0 To segs.Count - 1
            cuts.Add(New List(Of CutPt) From {New CutPt With {.T = 0.0, .P = segs(i)(0)},
                                              New CutPt With {.T = 1.0, .P = segs(i)(1)}})
        Next
        For i As Integer = 0 To segs.Count - 1
            For j As Integer = i + 1 To segs.Count - 1
                Dim a As Point3d() = segs(i), b As Point3d() = segs(j)
                Dim dx1 As Double = a(1).X - a(0).X, dy1 As Double = a(1).Y - a(0).Y
                Dim dx2 As Double = b(1).X - b(0).X, dy2 As Double = b(1).Y - b(0).Y
                Dim den As Double = dx1 * dy2 - dy1 * dx2
                If Math.Abs(den) > 1.0E-12 Then
                    Dim t As Double = ((b(0).X - a(0).X) * dy2 - (b(0).Y - a(0).Y) * dx2) / den
                    Dim u As Double = ((b(0).X - a(0).X) * dy1 - (b(0).Y - a(0).Y) * dx1) / den
                    If t > 0.0 AndAlso t < 1.0 AndAlso u > 0.0 AndAlso u < 1.0 AndAlso
                       Math.Abs(a(0).Z + (a(1).Z - a(0).Z) * t - (b(0).Z + (b(1).Z - b(0).Z) * u)) < 0.02 Then
                        Dim x As Double = a(0).X + dx1 * t, y As Double = a(0).Y + dy1 * t
                        cuts(i).Add(New CutPt With {.T = t, .P = New Point3d(x, y, a(0).Z + (a(1).Z - a(0).Z) * t)})
                        cuts(j).Add(New CutPt With {.T = u, .P = New Point3d(x, y, b(0).Z + (b(1).Z - b(0).Z) * u)})
                    End If
                End If
                AddTCut(cuts(i), a, b(0), tol2) : AddTCut(cuts(i), a, b(1), tol2)
                AddTCut(cuts(j), b, a(0), tol2) : AddTCut(cuts(j), b, a(1), tol2)
            Next
        Next

        ' 二、按切点重排成小段，节点坐标量化为 tol 的整数倍（同一个点只建一个节点）
        Dim nodeIds As New Dictionary(Of Long, Integer)()
        Dim pts As New List(Of Point3d)()
        Dim e0 As New List(Of Integer)(), e1 As New List(Of Integer)()
        Dim edgeKeys As New HashSet(Of Long)()
        For i As Integer = 0 To segs.Count - 1
            cuts(i).Sort(Function(x, y) x.T.CompareTo(y.T))
            For k As Integer = 0 To cuts(i).Count - 2
                If cuts(i)(k + 1).T - cuts(i)(k).T < 1.0E-9 Then Continue For
                Dim n0 As Integer = NodeOf(nodeIds, pts, cuts(i)(k).P, tol)
                Dim n1 As Integer = NodeOf(nodeIds, pts, cuts(i)(k + 1).P, tol)
                If n0 = n1 Then Continue For
                '同一个交点被两侧面各算一次：只留一条，否则走线会在该处折回成发卡
                If Not edgeKeys.Add(CLng(Math.Min(n0, n1)) * 100000000L + Math.Max(n0, n1)) Then Continue For
                e0.Add(n0) : e1.Add(n1)
            Next
        Next
        If e0.Count = 0 Then Return lines

        ' 三、走线：先从断头、分叉起步走开放线；剩下的边收成闭环
        Dim adj As New List(Of List(Of Integer))()
        For i As Integer = 0 To pts.Count - 1 : adj.Add(New List(Of Integer)()) : Next
        For e As Integer = 0 To e0.Count - 1
            adj(e0(e)).Add(e) : adj(e1(e)).Add(e)
        Next
        Dim used(e0.Count - 1) As Boolean
        ' 先从断头起步：走线在分叉点按转角最小贯穿，一条坡口线不会在分叉处被切成几段；
        ' 分叉点剩下的分支再各起一条链，纯闭环最后收尾。
        For n As Integer = 0 To pts.Count - 1
            If adj(n).Count <> 1 Then Continue For
            Dim e As Integer = adj(n)(0)
            If Not used(e) Then lines.Add(WalkGraph(n, e, pts, e0, e1, adj, used))
        Next
        For pass As Integer = 0 To 1
            For n As Integer = 0 To pts.Count - 1
                If pass = 0 AndAlso adj(n).Count < 3 Then Continue For
                If pass = 1 AndAlso adj(n).Count <> 2 Then Continue For
                For Each e As Integer In adj(n)
                    If used(e) Then Continue For
                    lines.Add(WalkGraph(n, e, pts, e0, e1, adj, used))
                Next
            Next
        Next
        Return lines
    End Function

    ''' <summary>
    ''' 一个边坡的起点/终点侧向延伸后，可能多次交地并产生多条坡口线。
    ''' 正常区的坡口线全部保留；延伸区只保留离原边坡端部最近的那一条连续坡口线，
    ''' 后续再次交地产生的细碎线丢弃。特殊地形下超出法向起终点的第一条坡口线仍会保留。
    ''' </summary>
    Private Shared Function FilterFirstExtensionToe(faces As List(Of DesignFace),
                                                    segs As List(Of Point3d()),
                                                    segFaces As List(Of Integer),
                                                    chains As List(Of List(Of Point3d)),
                                                    ByRef endDist As Dictionary(Of String, Double)) As List(Of List(Of Point3d))
        endDist = New Dictionary(Of String, Double)()
        If chains Is Nothing OrElse chains.Count = 0 Then Return chains
        Dim normalKeys As New HashSet(Of String)()
        ' 点数键 -> 它所属的 (Group|挖填|坡侧|起/终) -> 离原端部的延伸距离
        Dim extTags As New Dictionary(Of String, Dictionary(Of String, Double))()
        For i As Integer = 0 To segs.Count - 1
            If i >= segFaces.Count Then Continue For
            Dim fid As Integer = segFaces(i)
            If fid < 0 OrElse fid >= faces.Count Then Continue For
            Dim f As DesignFace = faces(fid)
            If f Is Nothing OrElse f.Kind <> 0 Then Continue For
            Dim extS As Boolean = f.T0 < -1.0E-6
            Dim extE As Boolean = f.T1 > f.Len + 1.0E-6
            If Not extS AndAlso Not extE Then
                normalKeys.Add(FeaturePtKey(segs(i)(0)))
                normalKeys.Add(FeaturePtKey(segs(i)(1)))
                Continue For
            End If
            Dim mx As Double = (segs(i)(0).X + segs(i)(1).X) * 0.5
            Dim my As Double = (segs(i)(0).Y + segs(i)(1).Y) * 0.5
            Dim tm As Double = 0.0, vm As Double = 0.0
            PlanParamOf(f, mx, my, tm, vm)
            Dim inExtS As Boolean = extS AndAlso tm < -1.0E-6
            Dim inExtE As Boolean = extE AndAlso tm > f.Len + 1.0E-6
            If Not inExtS AndAlso Not inExtE Then
                normalKeys.Add(FeaturePtKey(segs(i)(0)))
                normalKeys.Add(FeaturePtKey(segs(i)(1)))
                Continue For
            End If
            Dim endTag As String = If(inExtS, "S", "E")
            Dim gkey As String = f.GroupNo.ToString() & "|" & If(f.IsCut, "C", "F") & "|" &
                                 f.Side.ToString() & "|" & endTag
            Dim dist As Double = If(inExtS, -tm, tm - f.Len)
            For Each p As Point3d In New Point3d() {segs(i)(0), segs(i)(1)}
                Dim pk As String = FeaturePtKey(p)
                Dim tags As Dictionary(Of String, Double) = Nothing
                If Not extTags.TryGetValue(pk, tags) Then
                    tags = New Dictionary(Of String, Double)()
                    extTags(pk) = tags
                End If
                If Not tags.ContainsKey(gkey) OrElse dist < tags(gkey) Then tags(gkey) = dist
            Next
        Next
        ' 先保留含正常区段的线；纯延伸线按 (Group|挖填|坡侧|端部) 只留最近的一条。
        Dim keep(chains.Count - 1) As Boolean
        Dim best As New Dictionary(Of String, Tuple(Of Integer, Double))()
        For ci As Integer = 0 To chains.Count - 1
            Dim isNormal As Boolean = False
            For Each p As Point3d In chains(ci)
                If normalKeys.Contains(FeaturePtKey(p)) Then isNormal = True : Exit For
            Next
            If isNormal Then
                keep(ci) = True
                Continue For
            End If
            For Each p As Point3d In chains(ci)
                Dim tags As Dictionary(Of String, Double) = Nothing
                If Not extTags.TryGetValue(FeaturePtKey(p), tags) Then Continue For
                For Each kv As KeyValuePair(Of String, Double) In tags
                    Dim cur As Tuple(Of Integer, Double) = Nothing
                    If Not best.TryGetValue(kv.Key, cur) OrElse kv.Value < cur.Item2 Then
                        best(kv.Key) = Tuple.Create(ci, kv.Value)
                    End If
                Next
            Next
        Next
        For Each kv As KeyValuePair(Of String, Tuple(Of Integer, Double)) In best
            keep(kv.Value.Item1) = True
        Next
        Dim res As New List(Of List(Of Point3d))()
        For i As Integer = 0 To chains.Count - 1
            If keep(i) Then
                res.Add(chains(i))
                ' 记录这条保留坡口线在各边坡端部的最大延伸距离，作为该端的截断边界。
                For Each p As Point3d In chains(i)
                    Dim tags As Dictionary(Of String, Double) = Nothing
                    If Not extTags.TryGetValue(FeaturePtKey(p), tags) Then Continue For
                    For Each kv As KeyValuePair(Of String, Double) In tags
                        Dim cur As Double = 0.0
                        If Not endDist.TryGetValue(kv.Key, cur) OrElse kv.Value > cur Then
                            endDist(kv.Key) = kv.Value
                        End If
                    Next
                Next
            End If
        Next
        Return res
    End Function

    ''' <summary>把坡口线交线段按 GroupNo 分组后分别串线，保证相邻边坡的坡口线不连成一条。默认主坡，fieldOnly=True 取场平。</summary>
    Private Shared Function BuildToeChainsByGroup(faces As List(Of DesignFace),
                                                  segs As List(Of Point3d()),
                                                  segFaces As List(Of Integer),
                                                  Optional fieldOnly As Boolean = False) As Dictionary(Of Integer, List(Of List(Of Point3d)))
        Dim res As New Dictionary(Of Integer, List(Of List(Of Point3d)))()
        Dim byGroup As New Dictionary(Of Integer, List(Of Point3d()))()
        For i As Integer = 0 To segs.Count - 1
            If i >= segFaces.Count Then Continue For
            Dim fid As Integer = segFaces(i)
            Dim f As DesignFace = Nothing
            If fid >= 0 AndAlso fid < faces.Count Then f = faces(fid)
            If f Is Nothing OrElse f.IsField <> fieldOnly Then Continue For
            Dim gno As Integer = f.GroupNo
            Dim lst As List(Of Point3d()) = Nothing
            If Not byGroup.TryGetValue(gno, lst) Then
                lst = New List(Of Point3d())()
                byGroup(gno) = lst
            End If
            lst.Add(segs(i))
        Next
        For Each kv As KeyValuePair(Of Integer, List(Of Point3d())) In byGroup
            res(kv.Key) = ChainGraph(kv.Value, DSN_CHAIN_TOL)
        Next
        Return res
    End Function

    ''' <summary>
    ''' 把设计面延伸区（虚拟设计纵线 XS1/XS2）产生的坡口线段裁掉，
    ''' 只保留本段边坡原设计纵线 XS 范围内（t∈[0,Len]）的坡口线段。
    ''' </summary>
    Private Shared Function FilterToeSegmentsToDesignRange(faces As List(Of DesignFace),
                                                           segs As List(Of Point3d()),
                                                           segFaces As List(Of Integer),
                                                           ByRef outFaces As List(Of Integer)) As List(Of Point3d())
        Dim res As New List(Of Point3d())()
        outFaces = New List(Of Integer)()
        For i As Integer = 0 To segs.Count - 1
            If i >= segFaces.Count Then Continue For
            Dim f As DesignFace = Nothing
            Dim fid As Integer = segFaces(i)
            If fid >= 0 AndAlso fid < faces.Count Then f = faces(fid)
            If f Is Nothing OrElse f.Kind <> 0 OrElse (f.T0 >= -1.0E-6 AndAlso f.T1 <= f.Len + 1.0E-6) Then
                res.Add(segs(i)) : outFaces.Add(fid)
                Continue For
            End If
            Dim a As Point3d = segs(i)(0), b As Point3d = segs(i)(1)
            Dim ta As Double = 0.0, va As Double = 0.0, tb As Double = 0.0, vb As Double = 0.0
            PlanParamOf(f, a.X, a.Y, ta, va)
            PlanParamOf(f, b.X, b.Y, tb, vb)
            If ta > tb Then
                Dim tmp As Double = ta : ta = tb : tb = tmp
                Dim pt As Point3d = a : a = b : b = pt
            End If
            If tb < -1.0E-7 OrElse ta > f.Len + 1.0E-7 Then Continue For
            Dim t0 As Double = Math.Max(0.0, ta), t1 As Double = Math.Min(f.Len, tb)
            If t1 - t0 <= 1.0E-7 Then Continue For
            Dim p0 As Point3d = a, p1 As Point3d = b
            If tb - ta > 1.0E-12 Then
                If ta < 0.0 Then
                    Dim u0 As Double = (0.0 - ta) / (tb - ta)
                    p0 = New Point3d(a.X + (b.X - a.X) * u0, a.Y + (b.Y - a.Y) * u0,
                                     a.Z + (b.Z - a.Z) * u0)
                End If
                If tb > f.Len Then
                    Dim u1 As Double = (f.Len - ta) / (tb - ta)
                    p1 = New Point3d(a.X + (b.X - a.X) * u1, a.Y + (b.Y - a.Y) * u1,
                                     a.Z + (b.Z - a.Z) * u1)
                End If
            End If
            If p0.DistanceTo(p1) > 1.0E-7 Then
                res.Add(New Point3d() {p0, p1}) : outFaces.Add(fid)
            End If
        Next
        Return res
    End Function

    ''' <summary>取边坡组的起止桩号；优先用已生成的 dt_slope_group，取不到时退回该组面片的桩号范围。</summary>
    Private Shared Sub GetGroupStationRange(ctx As TrimContext, faces As List(Of DesignFace), groupNo As Integer,
                                            ByRef s0 As Double, ByRef s1 As Double)
        s0 = Double.MaxValue : s1 = Double.MinValue
        If ctx IsNot Nothing AndAlso ctx.Groups IsNot Nothing Then
            For Each g As SlopeGroup In ctx.Groups
                If g.No = groupNo Then
                    s0 = g.StartStation : s1 = g.EndStation
                    Return
                End If
            Next
        End If
        If faces IsNot Nothing Then
            For Each f As DesignFace In faces
                If f.Kind = 0 AndAlso f.GroupNo = groupNo Then
                    s0 = Math.Min(s0, f.Station0) : s1 = Math.Max(s1, f.Station1)
                End If
            Next
        End If
        If s0 = Double.MaxValue Then s0 = 0.0 : s1 = 0.0
    End Sub

    Private Shared Sub ToeStationRange(chains As List(Of List(Of Point3d)), verts As List(Of Point3d),
                                       ByRef minSta As Double, ByRef maxSta As Double)
        minSta = Double.MaxValue : maxSta = Double.MinValue
        If chains Is Nothing Then Return
        For Each ln As List(Of Point3d) In chains
            For Each p As Point3d In ln
                Dim sta As Double = StationOnAxis(verts, p.X, p.Y)
                minSta = Math.Min(minSta, sta) : maxSta = Math.Max(maxSta, sta)
            Next
        Next
        If minSta = Double.MaxValue Then minSta = 0.0 : maxSta = 0.0
    End Sub

    ''' <summary>某个边坡组是否存在一条坡口线覆盖该组起点到终点；局部多条坡口线不必全部覆盖。</summary>
    Private Shared Function ToeChainCoversGroup(chains As List(Of List(Of Point3d)), verts As List(Of Point3d),
                                                s0 As Double, s1 As Double) As Boolean
        If chains Is Nothing Then Return False
        For Each ln As List(Of Point3d) In chains
            Dim mn As Double = Double.MaxValue, mx As Double = Double.MinValue
            For Each p As Point3d In ln
                Dim sta As Double = StationOnAxis(verts, p.X, p.Y)
                mn = Math.Min(mn, sta) : mx = Math.Max(mx, sta)
            Next
            If mn <= s0 + 0.5 AndAlso mx >= s1 - 0.5 Then Return True
        Next
        Return False
    End Function

    ''' <summary>
    ''' 检查边坡端部是否存在回到设计纵线（零偏距）的坡口线点。
    ''' 只看桩号范围会把被端部截断的开放坡口线误判成完整。
    ''' </summary>
    Private Shared Function ToeEndReachesAxis(chains As List(Of List(Of Point3d)), verts As List(Of Point3d),
                                             sta As Double) As Boolean
        If chains Is Nothing Then Return False
        For Each ln As List(Of Point3d) In chains
            For Each p As Point3d In ln
                Dim ps As Double = StationOnAxis(verts, p.X, p.Y)
                If Math.Abs(ps - sta) > 0.5 Then Continue For
                Dim ax As Point3d = Nothing
                If Not PointAtStation(verts, ps, ax) Then Continue For
                Dim d As Double = Math.Sqrt((p.X - ax.X) ^ 2 + (p.Y - ax.Y) ^ 2)
                If d <= 0.5 Then Return True
            Next
        Next
        Return False
    End Function

    Private Shared Function ToeMainChain(chains As List(Of List(Of Point3d)), verts As List(Of Point3d)) As List(Of Point3d)
        Dim best As List(Of Point3d) = Nothing
        Dim bestSpan As Double = -1.0
        If chains Is Nothing Then Return Nothing
        For Each ln As List(Of Point3d) In chains
            Dim mn As Double = 0.0, mx As Double = 0.0
            ToeStationRange(New List(Of List(Of Point3d))() From {ln}, verts, mn, mx)
            Dim span As Double = mx - mn
            If span > bestSpan OrElse (Math.Abs(span - bestSpan) <= 1.0E-9 AndAlso
                                       (best Is Nothing OrElse ln.Count > best.Count)) Then
                bestSpan = span : best = ln
            End If
        Next
        Return best
    End Function

    ''' <summary>
    ''' 把同组内首尾相接（端距不超过容差）的链按顺序拼成一条。
    ''' 凹角接缝处两张面片各自与地形求交，交点沿接缝会差几厘米，属网格误差，拼起来才是一条连续坡口线。
    ''' </summary>
    Private Shared Function StitchChains(chains As List(Of List(Of Point3d)), tol As Double) As List(Of List(Of Point3d))
        Dim res As New List(Of List(Of Point3d))()
        If chains Is Nothing Then Return res
        For Each ln As List(Of Point3d) In chains
            If ln IsNot Nothing AndAlso ln.Count >= 2 Then res.Add(New List(Of Point3d)(ln))
        Next
        Dim merged As Boolean = True
        While merged
            merged = False
            For i As Integer = 0 To res.Count - 1
                For j As Integer = i + 1 To res.Count - 1
                    Dim a As List(Of Point3d) = res(i), b As List(Of Point3d) = res(j)
                    Dim aEnd As Point3d = a(a.Count - 1), aBeg As Point3d = a(0)
                    Dim bEnd As Point3d = b(b.Count - 1), bBeg As Point3d = b(0)
                    If aEnd.DistanceTo(bBeg) <= tol Then
                        a.AddRange(b)
                    ElseIf aEnd.DistanceTo(bEnd) <= tol Then
                        b.Reverse() : a.AddRange(b)
                    ElseIf aBeg.DistanceTo(bEnd) <= tol Then
                        a.InsertRange(0, b)
                    ElseIf aBeg.DistanceTo(bBeg) <= tol Then
                        b.Reverse() : a.InsertRange(0, b)
                    Else
                        Continue For
                    End If
                    res.RemoveAt(j) : merged = True : Exit For
                Next
                If merged Then Exit For
            Next
        End While
        Return res
    End Function

    ''' <summary>
    ''' 坡口线端点落在组端边（偏距大于 0，还没回到纵线）时，沿端边补到设计纵线端点。
    ''' 组端边在参数域是一条直线 t = t0 + al·v；补点沿用坡型断点 Vb，与面片端边同一几何。
    ''' </summary>
    Private Function CloseToeOnSection(pts As List(Of Point3d), f As DesignFace, atStart As Boolean) As List(Of Point3d)
        If pts Is Nothing OrElse pts.Count < 2 OrElse f Is Nothing OrElse f.Kind <> 0 OrElse Not f.RuledReady Then Return pts
        Dim t0 As Double = If(atStart, f.RuledTS0, f.RuledTE0)
        Dim al As Double = If(atStart, f.RuledAlS, f.RuledAlE)
        ' 链的走向不定，两端都查：哪端落在这条组端边上就应从哪端补到纵线端点。
        For k As Integer = 0 To 1
            Dim idx As Integer = If(k = 0, 0, pts.Count - 1)
            Dim p As Point3d = pts(idx)
            Dim t As Double = 0.0, v As Double = 0.0
            PlanParamOf(f, p.X, p.Y, t, v)
            If v <= DSN_CHAIN_TOL OrElse Math.Abs(t - (t0 + al * v)) > 0.05 Then Continue For
            Dim ext As New List(Of Point3d)()
            ext.Add(FacePt(f, t0, 0.0))
            If f.Vb IsNot Nothing Then
                For Each vb As Double In f.Vb
                    If vb > DSN_CHAIN_TOL AndAlso vb < v - DSN_CHAIN_TOL Then ext.Add(FacePt(f, t0 + al * vb, vb))
                Next
            End If
            If idx = 0 Then
                ext.AddRange(pts)
                Return ext
            End If
            ext.Reverse()
            Dim res As New List(Of Point3d)(pts)
            res.AddRange(ext)
            Return res
        Next
        Return pts
    End Function
    ''' <summary>坡口线点必须落在地形数模面上：Z 与数模高程的偏差应在容差内。</summary>
    Private Function ToePointOnTerrain(p As Point3d) As Boolean
        If _model Is Nothing Then Return False
        Dim g As Double? = _model.ElevateAtD(p.X, p.Y, True)
        If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Return False
        Return Math.Abs(p.Z - g.Value) <= 0.05
    End Function

    ''' <summary>返回坡口线的最大高程偏差和超差点数；调用方据此判断坡口线是否有效。</summary>
    Private Function ToeChainTerrainCheck(chain As List(Of Point3d),
                                          ByRef maxErr As Double, ByRef badCount As Integer) As Boolean
        maxErr = 0.0 : badCount = 0
        If chain Is Nothing OrElse chain.Count = 0 OrElse _model Is Nothing Then Return False
        For Each p As Point3d In chain
            Dim g As Double? = _model.ElevateAtD(p.X, p.Y, True)
            If Not g.HasValue OrElse Double.IsNaN(g.Value) Then
                badCount += 1
                maxErr = Double.MaxValue
                Continue For
            End If
            Dim e As Double = Math.Abs(p.Z - g.Value)
            maxErr = Math.Max(maxErr, e)
            If e > 0.05 Then badCount += 1
        Next
        Return badCount = 0
    End Function

    Private Shared Function ChainReachesAxis(ln As List(Of Point3d), verts As List(Of Point3d), sta As Double) As Boolean
        If ln Is Nothing Then Return False
        For Each p As Point3d In ln
            Dim ps As Double = StationOnAxis(verts, p.X, p.Y)
            If Math.Abs(ps - sta) > 0.5 Then Continue For
            Dim ax As Point3d = Nothing
            If Not PointAtStation(verts, ps, ax) Then Continue For
            Dim d As Double = Math.Sqrt((p.X - ax.X) ^ 2 + (p.Y - ax.Y) ^ 2)
            If d <= 0.5 Then Return True
        Next
        Return False
    End Function

    ''' <summary>每条边坡线/马道线（以及最外侧边界）沿纵向向外延伸，找第一次与地形相交的距离；取其中最大值。</summary>
    Private Function AdvancedSideExtensionLength(f As DesignFace, atStart As Boolean) As Double
        If _model Is Nothing OrElse f Is Nothing OrElse f.Vb Is Nothing Then Return 0.0
        Dim maxD As Double = 0.0
        Dim startK As Integer = If(f.HasStartExt, 2, 1)
        For k As Integer = startK To f.Vb.Length - 1
            Dim v As Double = f.Vb(k)
            If v <= 1.0E-6 Then Continue For
            Dim d As Double = FirstTerrainHitAlongT(f, v, atStart)
            If d > maxD Then maxD = d
        Next
        Return maxD
    End Function

    Private Function FirstTerrainHitAlongT(f As DesignFace, v As Double, atStart As Boolean) As Double
        Dim t0 As Double = If(atStart, 0.0, f.Len)
        Dim dir As Double = If(atStart, -1.0, 1.0)
        Dim prevT As Double = t0
        Dim prevP As Point3d = FacePt(f, t0, v)
        Dim g0 As Double? = _model.ElevateAtD(prevP.X, prevP.Y, False)
        If Not g0.HasValue OrElse Double.IsNaN(g0.Value) Then Return 0.0
        Dim prevDiff As Double = prevP.Z - g0.Value
        If Math.Abs(prevDiff) <= 0.01 Then Return 0.0
        Dim stepLen As Double = 0.5
        Dim cap As Double = 2000.0
        Dim bnd As Double = _model.RayBoundaryCap(prevP.X, prevP.Y, f.Ux * dir, f.Uy * dir, 0.0)
        If bnd > 0.0 AndAlso bnd < cap Then cap = bnd
        Dim dist As Double = stepLen
        Do While dist <= cap + 1.0E-6
            Dim t As Double = t0 + dir * dist
            Dim p As Point3d = FacePt(f, t, v)
            Dim g As Double? = _model.ElevateAtD(p.X, p.Y, False)
            If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Exit Do
            Dim diff As Double = p.Z - g.Value
            If Math.Abs(diff) <= 0.01 Then Return dist
            If (prevDiff < 0.0 AndAlso diff > 0.0) OrElse (prevDiff > 0.0 AndAlso diff < 0.0) Then
                Dim den As Double = Math.Abs(prevDiff) + Math.Abs(diff)
                If den < 1.0E-12 Then Return dist
                Return dist - stepLen + stepLen * Math.Abs(prevDiff) / den
            End If
            prevT = t : prevDiff = diff
            dist += stepLen
        Loop
        Return 0.0
    End Function

    ''' <summary>
    ''' 按 Patch3 的纵向参数范围取舍：与原设计纵线坡段 [0, Len] 有交集就保留；
    ''' 完全落在 t&lt;0 或 t&gt;Len 的纯侧向延伸 Patch3 删除。
    ''' 不按单个 Patch3 的平面投影是否直接压到设计纵线判断。
    ''' </summary>
    Private Function FilterPatchesByAxisRange(patches As List(Of Patch3),
                                              faces As List(Of DesignFace)) As List(Of Patch3)
        If patches Is Nothing OrElse patches.Count = 0 OrElse faces Is Nothing Then Return patches
        Dim res As New List(Of Patch3)()
        For Each q As Patch3 In patches
            If q Is Nothing Then Continue For
            Dim fid As Integer = q.Strip
            If fid < 0 OrElse fid >= faces.Count Then
                res.Add(q)
                Continue For
            End If
            Dim f As DesignFace = faces(fid)
            If f Is Nothing OrElse f.Kind <> 0 Then
                ' 圆角锥面属于内部转角几何，不参与侧向延伸取舍。
                res.Add(q)
                Continue For
            End If
            ' 把面片顶点换到该面的 (t,v) 参数域，再用 XS 的 t=0、t=Len 边界真正切开。
            Dim poly As New List(Of Double())()
            Dim tmin As Double = Double.MaxValue, tmax As Double = Double.MinValue
            For Each p As Point3d In PatchVerts(q)
                Dim tt As Double = 0.0, vv As Double = 0.0
                PlanParamOf(f, p.X, p.Y, tt, vv)
                poly.Add(New Double() {tt, vv})
                tmin = Math.Min(tmin, tt) : tmax = Math.Max(tmax, tt)
            Next
            If tmax < -1.0E-6 OrElse tmin > f.Len + 1.0E-6 Then Continue For
            If tmin >= -1.0E-6 AndAlso tmax <= f.Len + 1.0E-6 Then
                res.Add(q)
                Continue For
            End If
            Dim clipped As List(Of Double()) = ClipHalfPlane(poly, 1.0, 0.0, 0.0, False)
            If clipped.Count >= 3 Then clipped = ClipHalfPlane(clipped, 1.0, 0.0, -f.Len, True)
            If clipped.Count < 3 Then Continue For
            Dim pts As New List(Of Point3d)()
            For Each p As Double() In clipped
                pts.Add(FacePt(f, p(0), p(1)))
            Next
            For k As Integer = 1 To pts.Count - 2
                AddPatch(res, New Patch3() With {
                    .P0 = pts(0), .P1 = pts(k), .P2 = pts(k + 1),
                    .Quad = False, .Cut = q.Cut, .Strip = q.Strip, .Band = q.Band})
            Next
        Next
        Return res
    End Function

    ''' <summary>
    ''' 用每个边坡端部保留的第一条坡口线的最远 t，统一截断首/末计算单元。
    ''' 后续 3DFACE 过滤、边坡线/马道线生成都读取这对 f.T0/f.T1，保证线面一致。
    ''' </summary>
    Private Shared Sub ApplyAdvancedSideLimits(faces As List(Of DesignFace),
                                               endDist As Dictionary(Of String, Double))
        If faces Is Nothing OrElse faces.Count = 0 Then Return
        Dim groups As New Dictionary(Of String, List(Of DesignFace))()
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            Dim key As String = f.GroupNo.ToString() & "|" & If(f.IsCut, "C", "F") & "|" & f.Side.ToString()
            Dim lst As List(Of DesignFace) = Nothing
            If Not groups.TryGetValue(key, lst) Then
                lst = New List(Of DesignFace)()
                groups(key) = lst
            End If
            lst.Add(f)
        Next
        For Each kv As KeyValuePair(Of String, List(Of DesignFace)) In groups
            Dim lst As List(Of DesignFace) = kv.Value
            lst.Sort(Function(a, b) a.Station0.CompareTo(b.Station0))
            If lst.Count = 0 Then Continue For
            Dim dS As Double = 0.0, dE As Double = 0.0
            If endDist IsNot Nothing Then
                endDist.TryGetValue(kv.Key & "|S", dS)
                endDist.TryGetValue(kv.Key & "|E", dE)
            End If
            lst(0).T0 = -Math.Max(0.0, dS)
            lst(lst.Count - 1).T1 = lst(lst.Count - 1).Len + Math.Max(0.0, dE)
        Next
    End Sub

    ''' <summary>
    ''' 设计纵线经过的裁剪面片组件保留；与设计纵线不连通的孤立面片组件删除。
    ''' 不按“每个 Patch3 都必须直接压到纵线”判断，否则正常坡面除顶带外的其余带都会被误删。
    ''' </summary>
    Private Shared Function FilterPatchesConnectedToAxis(patches As List(Of Patch3),
                                                         axis As List(Of Point3d)) As List(Of Patch3)
        If patches Is Nothing OrElse patches.Count = 0 OrElse axis Is Nothing OrElse axis.Count < 2 Then Return patches
        Dim n As Integer = patches.Count
        Dim parent(n - 1) As Integer
        For i As Integer = 0 To n - 1 : parent(i) = i : Next
        Dim Find As Func(Of Integer, Integer) = Nothing
        Find = Function(x As Integer) As Integer
                   Do While parent(x) <> x
                       parent(x) = parent(parent(x))
                       x = parent(x)
                   Loop
                   Return x
               End Function
        Dim Union As Action(Of Integer, Integer) = Sub(a, b)
                                                       Dim ra As Integer = Find(a), rb As Integer = Find(b)
                                                       If ra <> rb Then parent(rb) = ra
                                                   End Sub
        Dim boxes As Double()() = New Double(n - 1)() {}
        For i As Integer = 0 To n - 1
            boxes(i) = PatchBox(patches(i))
        Next
        For i As Integer = 0 To n - 1
            For j As Integer = i + 1 To n - 1
                If boxes(i)(2) < boxes(j)(0) - 0.01 OrElse boxes(j)(2) < boxes(i)(0) - 0.01 OrElse
                   boxes(i)(3) < boxes(j)(1) - 0.01 OrElse boxes(j)(3) < boxes(i)(1) - 0.01 Then Continue For
                If PatchesTouch(patches(i), patches(j)) Then Union(i, j)
            Next
        Next
        Dim seed(n - 1) As Boolean
        Dim anySeed As Boolean = False
        For i As Integer = 0 To n - 1
            If PatchTouchesAxis(patches(i), axis) Then seed(i) = True : anySeed = True
        Next
        If Not anySeed Then Return patches
        Dim keepRoot As New HashSet(Of Integer)()
        For i As Integer = 0 To n - 1
            If seed(i) Then keepRoot.Add(Find(i))
        Next
        Dim res As New List(Of Patch3)()
        For i As Integer = 0 To n - 1
            If keepRoot.Contains(Find(i)) Then res.Add(patches(i))
        Next
        Return res
    End Function

    Private Shared Function PatchVerts(q As Patch3) As List(Of Point3d)
        Dim pts As New List(Of Point3d)()
        If q Is Nothing Then Return pts
        pts.Add(q.P0) : pts.Add(q.P1) : pts.Add(q.P2)
        If q.Quad Then pts.Add(q.P3)
        Return pts
    End Function

    Private Shared Function PatchBox(q As Patch3) As Double()
        Dim pts As List(Of Point3d) = PatchVerts(q)
        Dim minx As Double = Double.MaxValue, maxx As Double = Double.MinValue
        Dim miny As Double = Double.MaxValue, maxy As Double = Double.MinValue
        For Each p As Point3d In pts
            minx = Math.Min(minx, p.X) : maxx = Math.Max(maxx, p.X)
            miny = Math.Min(miny, p.Y) : maxy = Math.Max(maxy, p.Y)
        Next
        Return New Double() {minx, miny, maxx, maxy}
    End Function

    Private Shared Function PointToSegDist2D(p As Point3d, a As Point3d, b As Point3d) As Double
        Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y
        Dim l2 As Double = dx * dx + dy * dy
        Dim u As Double = 0.0
        If l2 > 1.0E-14 Then u = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2))
        Dim qx As Double = a.X + dx * u, qy As Double = a.Y + dy * u
        Return Math.Sqrt((p.X - qx) ^ 2 + (p.Y - qy) ^ 2)
    End Function

    Private Shared Function PatchesTouch(a As Patch3, b As Patch3) As Boolean
        Dim pa As List(Of Point3d) = PatchVerts(a), pb As List(Of Point3d) = PatchVerts(b)
        If pa.Count < 3 OrElse pb.Count < 3 Then Return False
        For Each p As Point3d In pa
            For k As Integer = 0 To pb.Count - 1
                If PointToSegDist2D(p, pb(k), pb((k + 1) Mod pb.Count)) <= 0.01 Then Return True
            Next
        Next
        For Each p As Point3d In pb
            For k As Integer = 0 To pa.Count - 1
                If PointToSegDist2D(p, pa(k), pa((k + 1) Mod pa.Count)) <= 0.01 Then Return True
            Next
        Next
        Return False
    End Function

    Private Shared Function PatchTouchesAxis(q As Patch3, axis As List(Of Point3d)) As Boolean
        Dim pts As List(Of Point3d) = PatchVerts(q)
        If pts.Count < 3 Then Return False
        For i As Integer = 0 To axis.Count - 2
            Dim a As Point3d = axis(i), b As Point3d = axis(i + 1)
            For Each p As Point3d In pts
                If PointToSegDist2D(p, a, b) <= 0.02 Then Return True
            Next
            For k As Integer = 0 To pts.Count - 1
                Dim p0 As Point3d = pts(k), p1 As Point3d = pts((k + 1) Mod pts.Count)
                Dim u As Double = 0.0, v As Double = 0.0
                If SegmentIntersectParam(a.X, a.Y, b.X, b.Y, p0.X, p0.Y, p1.X, p1.Y, u, v) Then Return True
            Next
        Next
        Return False
    End Function

    ''' <summary>把端点 p 落到线段 s 上：距段不超过 tol 且不在两端，就记一个切点（切点坐标直接取 p）。</summary>
    Private Shared Sub AddTCut(cuts As List(Of CutPt), s As Point3d(), p As Point3d, tol2 As Double)
        Dim dx As Double = s(1).X - s(0).X, dy As Double = s(1).Y - s(0).Y
        Dim l2 As Double = dx * dx + dy * dy
        If l2 < 1.0E-12 Then Return
        Dim t As Double = ((p.X - s(0).X) * dx + (p.Y - s(0).Y) * dy) / l2
        If t <= 1.0E-9 OrElse t >= 1.0 - 1.0E-9 Then Return
        Dim qx As Double = s(0).X + dx * t, qy As Double = s(0).Y + dy * t
        If (qx - p.X) ^ 2 + (qy - p.Y) ^ 2 > tol2 Then Return
        cuts.Add(New CutPt With {.T = t, .P = p})
    End Sub

    ''' <summary>取节点号：先把坐标量化到 tol 的整数倍，同一个量化点复用同一个节点。</summary>
    Private Shared Function NodeOf(dict As Dictionary(Of Long, Integer), pts As List(Of Point3d),
                                   p As Point3d, tol As Double) As Integer
        Dim k As Long = CLng(Math.Round(p.X / tol)) * 1000003L + CLng(Math.Round(p.Y / tol))
        Dim id As Integer
        If Not dict.TryGetValue(k, id) Then
            id = pts.Count : dict(k) = id : pts.Add(p)
        End If
        Return id
    End Function

    ''' <summary>从一个节点往外走到底：每步取转角最小的未用边，接不上即止。</summary>
    Private Shared Function WalkGraph(start As Integer, first As Integer, pts As List(Of Point3d),
                                      e0 As List(Of Integer), e1 As List(Of Integer),
                                      adj As List(Of List(Of Integer)), used As Boolean()) As List(Of Point3d)
        Dim path As New List(Of Point3d)()
        Dim node As Integer = start, edge As Integer = first
        Do
            used(edge) = True
            Dim nxt As Integer = If(e0(edge) = node, e1(edge), e0(edge))
            If path.Count = 0 Then path.Add(pts(node))
            path.Add(pts(nxt))
            Dim inAng As Double = Math.Atan2(pts(nxt).Y - pts(node).Y, pts(nxt).X - pts(node).X)
            Dim bestE As Integer = -1, bestTurn As Double = Double.MaxValue
            For Each e As Integer In adj(nxt)
                If used(e) Then Continue For
                Dim o As Integer = If(e0(e) = nxt, e1(e), e0(e))
                Dim turn As Double = Math.Abs(Math.IEEERemainder(Math.Atan2(pts(o).Y - pts(nxt).Y, pts(o).X - pts(nxt).X) - inAng, 2.0 * Math.PI))
                If turn < bestTurn Then bestTurn = turn : bestE = e
            Next
            If bestE < 0 Then Exit Do
            node = nxt : edge = bestE
        Loop
        Return path
    End Function

' ===== 按地形坡口线裁剪：只留坡口线以内的坡面（面片优先四边形） =====

    ''' <summary>坡口线上界折线的分组格宽：棱柱面按轴向(m)，锥面按方位角(rad，0.5°)。</summary>
    Private Const DSN_TOE_BIN_T As Double = 0.5
    Private Const DSN_TOE_BIN_A As Double = 0.008726646259971648

    ''' <summary>参数采样的粗网格步长(m)：带内不被坡口线切到时，整条带就按这个档距出大面。</summary>
    Private Const DSN_TRIM_STEP As Double = 60.0

    ''' <summary>采样两端各让开的比例：斜接截面处端头偏距区间退化成一个点，整条带会被判成空段。</summary>
    Private Const DSN_TRIM_INSET As Double = 0.02

    ''' <summary>斜角模式折点处两段面各自的轴向延长度(m)：延长出重叠区，包络裁完剩下的公共边界就是棱线。</summary>
    Private Const DSN_CORNER_EXT As Double = 30.0

    ''' <summary>延长区沿轴的细分步长(m)：交线位置精度。</summary>
    Private Const DSN_CORNER_STEP As Double = 3.0

    ''' <summary>四点共面容差(m)：超差就拆成两个三角形（3DFACE 只允许三角面与四边面）。</summary>
    Private Const DSN_PLANE_TOL As Double = 0.001

    ''' <summary>偏距越界容差(m)：条带偏距超过坡口上界这么多，就当它整条在坡口线外侧，不出面。</summary>
    Private Const DSN_TRIM_GUARD As Double = 0.5

    ''' <summary>单个三角的采样上限（病态数据防爆）。</summary>
    Private Const DSN_TRIM_MAX As Integer = 1500

    ''' <summary>输出面片：P0~P3 依次相邻；三角面 P3 为 Nothing。挖填与所属面号沿用复合面。</summary>
    Private Class Patch3
        Public P0 As Point3d, P1 As Point3d, P2 As Point3d, P3 As Point3d
        ''' <summary>True = 四边面（P3 有效）；False = 三角面。</summary>
        Public Quad As Boolean
        Public Cut As Boolean
        Public Strip As Integer
        Public Band As Integer = -1          ' 所属坡型带（0 起：偶=坡面、奇=马道；末带=末级外延），写 XData 级别/部位用
    End Class

    ''' <summary>平面点在该面参数系里的 (参数, 偏距)：棱柱面 = 轴向投影/法向投影，锥面 = 方位角/半径。</summary>
    Private Shared Sub PlanParamOf(f As DesignFace, x As Double, y As Double, ByRef param As Double, ByRef perp As Double)
        If f.Kind = 0 Then
            param = (x - f.Px) * f.Ux + (y - f.Py) * f.Uy
            perp = f.Side * ((x - f.Px) * f.Nx + (y - f.Py) * f.Ny)
            Return
        End If
        param = Math.Atan2(y - f.Py, x - f.Px)
        param = f.A0 + Math.IEEERemainder(param - f.A0, 2.0 * Math.PI)
        perp = Math.Sqrt((x - f.Px) ^ 2 + (y - f.Py) ^ 2)
    End Sub

    ''' <summary>面上的 (参数, 偏距) 反算平面坐标。</summary>
    Private Shared Function PlanPt(f As DesignFace, param As Double, perp As Double) As Double()
        If f.Kind = 0 Then
            Return New Double() {f.Px + f.Ux * param + f.Nx * f.Side * perp,
                                 f.Py + f.Uy * param + f.Ny * f.Side * perp}
        End If
        Return New Double() {f.Px + Math.Cos(param) * perp, f.Py + Math.Sin(param) * perp}
    End Function

    ''' <summary>平面三角在 (x,y) 处的高程：按投影重心坐标插值（三角本身是平面，插值即该面）。</summary>
    Private Shared Function ZOnTri(t As Tri3, x As Double, y As Double) As Double
        Dim bx As Double = t.B.X - t.A.X, by As Double = t.B.Y - t.A.Y
        Dim cx As Double = t.C.X - t.A.X, cy As Double = t.C.Y - t.A.Y
        Dim den As Double = bx * cy - by * cx
        If Math.Abs(den) < 1.0E-12 Then Return t.A.Z
        Dim dx As Double = x - t.A.X, dy As Double = y - t.A.Y
        Dim w1 As Double = (dx * cy - dy * cx) / den
        Dim w2 As Double = (bx * dy - by * dx) / den
        Return (1.0 - w1 - w2) * t.A.Z + w1 * t.B.Z + w2 * t.C.Z
    End Function

    ''' <summary>该平面点落在哪个三角上（只认复合面里那一个面号，-1 表示不在面上）。</summary>
    Private Shared Function StripAt(mesh As List(Of Tri3), x As Double, y As Double) As Integer
        For Each t As Tri3 In mesh
            If x < t.MinX OrElse x > t.MaxX OrElse y < t.MinY OrElse y > t.MaxY Then Continue For
            Dim bx As Double = t.B.X - t.A.X, by As Double = t.B.Y - t.A.Y
            Dim cx As Double = t.C.X - t.A.X, cy As Double = t.C.Y - t.A.Y
            Dim den As Double = bx * cy - by * cx
            If Math.Abs(den) < 1.0E-12 Then Continue For
            Dim dx As Double = x - t.A.X, dy As Double = y - t.A.Y
            Dim w1 As Double = (dx * cy - dy * cx) / den
            Dim w2 As Double = (bx * dy - by * dx) / den
            If w1 >= -1.0E-3 AndAlso w2 >= -1.0E-3 AndAlso w1 + w2 <= 1.0 + 1.0E-3 Then Return t.Strip
        Next
        Return -1
    End Function







    ''' <summary>三点面积（用于丢弃退化面片）。</summary>
    Private Shared Function TriAreaP(a As Point3d, b As Point3d, c As Point3d) As Double
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim cx As Double = uy * vz - uz * vy, cy As Double = uz * vx - ux * vz, cz As Double = ux * vy - uy * vx
        Return 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz)
    End Function

    ''' <summary>第四点到前三点的距离（四点共面判据）。</summary>
    Private Shared Function PlaneDist(a As Point3d, b As Point3d, c As Point3d, d As Point3d) As Double
        Dim ux As Double = b.X - a.X, uy As Double = b.Y - a.Y, uz As Double = b.Z - a.Z
        Dim vx As Double = c.X - a.X, vy As Double = c.Y - a.Y, vz As Double = c.Z - a.Z
        Dim nx As Double = uy * vz - uz * vy, ny As Double = uz * vx - ux * vz, nz As Double = ux * vy - uy * vx
        Dim ln As Double = Math.Sqrt(nx * nx + ny * ny + nz * nz)
        If ln < 1.0E-12 Then Return 0.0
        Return Math.Abs(((d.X - a.X) * nx + (d.Y - a.Y) * ny + (d.Z - a.Z) * nz) / ln)
    End Function

    ''' <summary>
    ''' 面片入列：先统一成平面逆时针（法向朝上/坡外），三角面直接进；
    ''' 四边面先验四点共面（0.001m），超差拆两个三角形。
    ''' </summary>
    Private Shared Sub AddPatch(res As List(Of Patch3), q As Patch3)
        If q.Quad Then
            Dim a2 As Double = SignedAreaXY4(q.P0, q.P1, q.P2, q.P3)
            If a2 < 0.0 Then
                Dim tmp As Point3d = q.P1 : q.P1 = q.P3 : q.P3 = tmp
            End If
        Else
            Dim a2 As Double = (q.P1.X - q.P0.X) * (q.P2.Y - q.P0.Y) - (q.P1.Y - q.P0.Y) * (q.P2.X - q.P0.X)
            If a2 < 0.0 Then
                Dim tmp As Point3d = q.P1 : q.P1 = q.P2 : q.P2 = tmp
            End If
        End If
        If TriAreaP(q.P0, q.P1, q.P2) > 1.0E-4 Then
            If Not q.Quad OrElse q.P2.DistanceTo(q.P3) < 1.0E-6 Then
                q.Quad = False
                res.Add(q)
                Return
            End If
            If PlaneDist(q.P0, q.P1, q.P2, q.P3) <= DSN_PLANE_TOL Then
                q.Quad = True
                res.Add(q)
            Else
                res.Add(New Patch3() With {.P0 = q.P0, .P1 = q.P1, .P2 = q.P2, .Cut = q.Cut, .Strip = q.Strip, .Band = q.Band})
                res.Add(New Patch3() With {.P0 = q.P0, .P1 = q.P2, .P2 = q.P3, .Cut = q.Cut, .Strip = q.Strip, .Band = q.Band})
            End If
            Return
        End If
        If q.Quad AndAlso TriAreaP(q.P0, q.P2, q.P3) > 1.0E-4 Then
            res.Add(New Patch3() With {.P0 = q.P0, .P1 = q.P2, .P2 = q.P3, .Cut = q.Cut, .Strip = q.Strip, .Band = q.Band})
        End If
    End Sub

    ''' <summary>四点 XY 有向面积的两倍（正=逆时针，法向朝上/坡外）。</summary>
    Private Shared Function SignedAreaXY4(a As Point3d, b As Point3d, c As Point3d, d As Point3d) As Double
        Return (a.X * b.Y - b.X * a.Y) + (b.X * c.Y - c.X * b.Y) +
               (c.X * d.Y - d.X * c.Y) + (d.X * a.Y - a.X * d.Y)
    End Function






    ' ===== 平面出面 =====
    ' 每级坡型带在带内 z 对 (t,v) 是线性的、平面坐标也是线性的，所以「一个带就是一个平面片」，共面误差恒为 0。
    ' 于是求棱线变成两平面求交（解析直线）、坡口裁剪变成带内一维截断，全都落在 (t,v) 二维里做，不用三角网格。



    ''' <summary>平面坐标的取点简写（PlanPt 返回两元组）。</summary>
    Private Shared Sub PlanXY(f As DesignFace, t As Double, v As Double, ByRef x As Double, ByRef y As Double)
        Dim q As Double() = PlanPt(f, t, v)
        x = q(0) : y = q(1)
    End Sub







    ''' <summary>
    ''' 带内二维多边形 → 3D 面片：四边优先（同一坡型带内严格共面）；五边以上按“取前四点成四边形、
    ''' 剩下与首点续成新多边形”贪心拆成最少的四边形＋至多一个三角形，不把一个大多边形直接扇成三角。
    ''' </summary>
    Private Sub AddPlanarPatches(res As List(Of Patch3), f As DesignFace, poly As List(Of Double()),
                                 Optional band As Integer = -1)
        Dim pts As New List(Of Point3d)()
        For Each q As Double() In poly
            Dim x As Double = 0.0, y As Double = 0.0
            PlanXY(f, q(0), q(1), x, y)
            pts.Add(New Point3d(x, y, FaceZAt(f, q(0), q(1))))
        Next
        Dim cur As New List(Of Point3d)(pts)
        While cur.Count > 4
            ' 凸多边形：前四点成四边形，剩下的多边形从首点接到第 4 点（索引 3）继续
            AddPatch(res, New Patch3() With {.P0 = cur(0), .P1 = cur(1), .P2 = cur(2), .P3 = cur(3), .Quad = True,
                                             .Cut = f.IsCut, .Strip = f.Id, .Band = band})
            Dim nxt As New List(Of Point3d) From {cur(0)}
            For i As Integer = 3 To cur.Count - 1 : nxt.Add(cur(i)) : Next
            cur = nxt
        End While
        If cur.Count = 4 Then
            AddPatch(res, New Patch3() With {.P0 = cur(0), .P1 = cur(1), .P2 = cur(2), .P3 = cur(3), .Quad = True,
                                             .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        ElseIf cur.Count = 3 Then
            AddPatch(res, New Patch3() With {.P0 = cur(0), .P1 = cur(1), .P2 = cur(2), .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        End If
    End Sub

    ''' <summary>面片表的空间面积合计(m²)。</summary>
    Private Shared Function AreaOfPatches(patches As List(Of Patch3)) As Double
        Dim s As Double = 0.0
        For Each q As Patch3 In patches
            s += TriAreaP(q.P0, q.P1, q.P2)
            If q.Quad Then s += TriAreaP(q.P0, q.P2, q.P3)
        Next
        Return s
    End Function

    ''' <summary>坡口线总点数。</summary>
    Private Shared Function ToePointCount(toe As List(Of List(Of Point3d))) As Integer
        Dim n As Integer = 0
        For Each ln As List(Of Point3d) In toe : n += ln.Count : Next
        Return n
    End Function


    ''' <summary>
    ''' 前段 + 求交 + 裁剪：返回坡口线以内的面片表。
    ''' 曲面与求交网格同源（真实设计曲面），交线段按所属面号回传，裁剪边界直接压在坡口线上。
    ''' </summary>
    Private Function PickTrimPatches(doc As Document, ed As Editor, ByRef ctx As TrimContext,
                                     ByRef faces As List(Of DesignFace),
                                     Optional ByRef toeLines As List(Of List(Of Point3d)) = Nothing,
                                     Optional ByRef meshOut As List(Of Tri3) = Nothing) As List(Of Patch3)
        Dim pieces As List(Of BandPiece) = Nothing
        Dim mesh As List(Of Tri3) = PickDesignMesh(doc, ed, ctx, faces, pieces)
        If mesh Is Nothing Then Return Nothing
        meshOut = mesh
        Dim segs As New List(Of Point3d()), dummy As New HashSet(Of Integer)(), segFaces As New List(Of Integer)()
        IntersectTin(mesh, _model, segs, dummy, segFaces)
        ' BSRAY 保持原版行为：坡口线按整条设计线全局串线。
        Dim toe As List(Of List(Of Point3d)) = ChainGraph(segs, DSN_CHAIN_TOL)
        toeLines = toe
        Dim patches As List(Of Patch3) = BuildTrimPatchesTrue(faces, pieces, segs, segFaces, toe)
        Dim nTri As Integer = 0
        For Each q As Patch3 In patches
            If Not q.Quad Then nTri += 1
        Next
        If Not _dsnSilent Then
            ed.WriteMessage(vbLf & prefix_name & "真实设计面按地形裁剪：原 " & mesh.Count & " 三角 " & AreaOf(mesh).ToString("F1") &
                            " m2 → 面片 " & patches.Count & " 个（四边形 " & (patches.Count - nTri) & "、三角形 " & nTri &
                            "），" & AreaOfPatches(patches).ToString("F1") & " m2（坡口线 " & toe.Count & " 条、" &
                            ToePointCount(toe) & " 点）")
            Dim diag As New System.Text.StringBuilder()
            diag.AppendLine("=== BSRAY diagnostic ===")
            DumpFaces(faces, diag)
            DumpConcaveSeams(faces, diag)
            diag.AppendLine("patches: total=" & patches.Count)
            DumpNarrowPatches(patches, faces, diag)
            DumpToeGaps(toe, diag)
            diag.AppendLine("toe lines=" & toe.Count)
            WriteSlopeDiag(ed, diag.ToString(), "ray_diag.txt", "放坡")
        End If
        Return patches
    End Function

    ''' <summary>
    ''' 端部条件面：原端部断面各折点沿纵线求第一交地点，连接成坡口线；
    ''' 原端边与这条坡口线之间生成各坡带条带。坡口线点的高程强制取数模高程。
    ''' </summary>
    Private Function BuildAdvancedEndConditionPatches(faces As List(Of DesignFace),
                                                      startMissing As HashSet(Of Integer),
                                                      endMissing As HashSet(Of Integer),
                                                      ctx As TrimContext,
                                                      ByRef toeOut As List(Of List(Of Point3d)),
                                                      diag As System.Text.StringBuilder) As List(Of Patch3)
        Dim res As New List(Of Patch3)()
        If faces Is Nothing OrElse _model Is Nothing Then Return res
        For Each atStart As Boolean In New Boolean() {True, False}
            Dim missing As HashSet(Of Integer) = If(atStart, startMissing, endMissing)
            If missing Is Nothing OrElse missing.Count = 0 Then Continue For
            For Each gno As Integer In missing
                Dim fs As New List(Of DesignFace)()
                For Each ff As DesignFace In faces
                    If ff.Kind = 0 AndAlso ff.GroupNo = gno Then fs.Add(ff)
                Next
                fs.Sort(Function(a, b) a.Station0.CompareTo(b.Station0))
                If fs.Count = 0 Then Continue For
                Dim f As DesignFace = If(atStart, fs(0), fs(fs.Count - 1))
                Dim tb As Double = If(atStart, f.T0, f.T1)
                Dim dir As Double = If(atStart, -1.0, 1.0)
                Dim nc As Integer = f.Vb.Length
                Dim baseAll(nc - 1) As Point3d, toeAll(nc - 1) As Point3d, hitAll(nc - 1) As Boolean
                For i As Integer = 0 To nc - 1
                    Dim hitS As Double = 0.0
                    hitAll(i) = FirstTerrainHitOnLine(f, f.Vb(i), tb, dir, hitS)
                    If Not hitAll(i) Then
                        diag.AppendLine("  ext miss g=" & gno & " start=" & atStart &
                                        " v=" & f.Vb(i).ToString("F2"))
                        Continue For
                    End If
                    baseAll(i) = FacePt(f, tb, f.Vb(i))
                    Dim tp As Point3d = FacePt(f, tb + dir * hitS, f.Vb(i))
                    Dim g As Double? = _model.ElevateAtD(tp.X, tp.Y, False)
                    If g.HasValue AndAlso Not Double.IsNaN(g.Value) Then
                        tp = New Point3d(tp.X, tp.Y, g.Value)
                    End If
                    toeAll(i) = tp
                Next
                Dim bands As Integer = 0
                Dim run As List(Of Point3d) = Nothing
                For j As Integer = 0 To nc - 2
                    If hitAll(j) AndAlso hitAll(j + 1) Then
                        AddPatch(res, New Patch3() With {
                            .P0 = baseAll(j), .P1 = baseAll(j + 1),
                            .P2 = toeAll(j + 1), .P3 = toeAll(j),
                            .Quad = True, .Cut = f.IsCut, .Strip = f.Id, .Band = j
                        })
                        bands += 1
                        If run Is Nothing Then
                            run = New List(Of Point3d)()
                            run.Add(toeAll(j))
                        End If
                        run.Add(toeAll(j + 1))
                    ElseIf run IsNot Nothing Then
                        toeOut.Add(run) : run = Nothing
                    End If
                Next
                If run IsNot Nothing Then toeOut.Add(run)
                diag.AppendLine("  ext end g=" & gno & " start=" & atStart &
                                " bands=" & bands & " hitV=" & hitAll.Count(Function(h) h))
            Next
        Next
        Return res
    End Function

    ''' <summary>延伸端面片必须与正常范围面片通过公共顶点连通，否则视为孤岛。</summary>
    Private Shared Function ExtensionEndConnected(faces As List(Of DesignFace), patches As List(Of Patch3),
                                                  f As DesignFace, atStart As Boolean) As Boolean
        If faces Is Nothing OrElse patches Is Nothing OrElse f Is Nothing OrElse patches.Count = 0 Then Return False
        Dim n As Integer = patches.Count
        Dim parent(n - 1) As Integer, normal(n - 1) As Boolean
        For i As Integer = 0 To n - 1 : parent(i) = i : Next
        Dim Find As Func(Of Integer, Integer) = Nothing
        Find = Function(x As Integer) As Integer
                   Do While parent(x) <> x
                       parent(x) = parent(parent(x))
                       x = parent(x)
                   Loop
                   Return x
               End Function
        Dim Union As Action(Of Integer, Integer) = Sub(a, b)
            Dim ra As Integer = Find(a), rb As Integer = Find(b)
            If ra <> rb Then parent(ra) = rb
        End Sub
        Dim keys As New Dictionary(Of String, Integer)()
        For i As Integer = 0 To n - 1
            Dim q As Patch3 = patches(i)
            Dim qf As DesignFace = Nothing
            If q.Strip >= 0 AndAlso q.Strip < faces.Count Then qf = faces(q.Strip)
            Dim vs As List(Of Point3d) = PatchVerts(q)
            For Each p As Point3d In vs
                If qf IsNot Nothing Then
                    Dim t As Double = 0.0, v As Double = 0.0
                    PlanParamOf(qf, p.X, p.Y, t, v)
                    If t >= -1.0E-6 AndAlso t <= qf.Len + 1.0E-6 Then normal(i) = True
                End If
            Next
            ' 按公共边连通，不按单个公共顶点连通，避免仅点接触的孤岛被误判为连接。
            For k As Integer = 0 To vs.Count - 1
                Dim a As Point3d = vs(k), b As Point3d = vs((k + 1) Mod vs.Count)
                Dim ka As String = Math.Round(a.X, 3).ToString() & "," &
                                   Math.Round(a.Y, 3).ToString() & "," & Math.Round(a.Z, 3).ToString()
                Dim kb As String = Math.Round(b.X, 3).ToString() & "," &
                                   Math.Round(b.Y, 3).ToString() & "," & Math.Round(b.Z, 3).ToString()
                Dim key As String = If(String.CompareOrdinal(ka, kb) <= 0, ka & "|" & kb, kb & "|" & ka)
                Dim j As Integer = -1
                If keys.TryGetValue(key, j) Then Union(i, j) Else keys(key) = i
            Next
        Next
        Dim normalRoot As New HashSet(Of Integer)()
        For i As Integer = 0 To n - 1
            If normal(i) Then normalRoot.Add(Find(i))
        Next
        For i As Integer = 0 To n - 1
            If patches(i).Strip <> f.Id Then Continue For
            Dim ext As Boolean = False
            For Each p As Point3d In PatchVerts(patches(i))
                Dim t As Double = 0.0, v As Double = 0.0
                PlanParamOf(f, p.X, p.Y, t, v)
                If atStart Then
                    If t < -1.0E-6 Then ext = True
                Else
                    If t > f.Len + 1.0E-6 Then ext = True
                End If
            Next
            If ext AndAlso normalRoot.Contains(Find(i)) Then Return True
        Next
        Return False
    End Function

    ''' <summary>
    ''' 侧向延伸坡口线筛选：法向原始坡口线段全部保留；
    ''' 延伸区域内部的 TIN 交点全部丢弃，只用该端第一道完整坡口线（坡型边界线第一交点的连接线）替换。
    ''' </summary>
    Private Shared Sub FilterAdvancedExtensionToeSegments(faces As List(Of DesignFace),
                                                           segs As List(Of Point3d()),
                                                           segFaces As List(Of Integer))
        If faces Is Nothing OrElse segs Is Nothing OrElse segFaces Is Nothing Then Return
        Dim keepS As New List(Of Point3d()), keepF As New List(Of Integer)()
        For i As Integer = 0 To segs.Count - 1
            If i >= segFaces.Count Then Exit For
            Dim fid As Integer = segFaces(i)
            Dim f As DesignFace = Nothing
            If fid >= 0 AndAlso fid < faces.Count Then f = faces(fid)
            Dim isExt As Boolean = False
            If f IsNot Nothing AndAlso f.Kind = 0 AndAlso
               ((f.AdvExtStart IsNot Nothing) OrElse (f.AdvExtEnd IsNot Nothing)) Then
                Dim t0 As Double = 0.0, v0 As Double = 0.0, t1 As Double = 0.0, v1 As Double = 0.0
                PlanParamOf(f, segs(i)(0).X, segs(i)(0).Y, t0, v0)
                PlanParamOf(f, segs(i)(1).X, segs(i)(1).Y, t1, v1)
                If t0 < f.T0 - 1.0E-4 OrElse t1 < f.T0 - 1.0E-4 OrElse
                   t0 > f.T1 + 1.0E-4 OrElse t1 > f.T1 + 1.0E-4 Then isExt = True
            End If
            If Not isExt Then
                keepS.Add(segs(i)) : keepF.Add(fid)
            End If
        Next
        ' 每个延伸端只加一条第一道完整坡口线
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            If f.AdvStartToe IsNot Nothing Then AddToeSegments(f, f.AdvStartToe, keepS, keepF)
            If f.AdvEndToe IsNot Nothing Then AddToeSegments(f, f.AdvEndToe, keepS, keepF)
        Next
        segs.Clear() : segs.AddRange(keepS)
        segFaces.Clear() : segFaces.AddRange(keepF)
    End Sub

    Private Shared Sub AddToeSegments(f As DesignFace, pts As Point3d(),
                                      segs As List(Of Point3d()), segFaces As List(Of Integer))
        If f Is Nothing OrElse pts Is Nothing OrElse pts.Length < 2 Then Return
        For i As Integer = 0 To pts.Length - 2
            If pts(i).DistanceTo(pts(i + 1)) < 1.0E-7 Then Continue For
            segs.Add(New Point3d() {pts(i), pts(i + 1)})
            segFaces.Add(f.Id)
        Next
    End Sub

    ''' <summary>按边坡组起点/终点站号筛选坡口线：多条时只保留经过边坡起点或终点的线。</summary>
    Private Shared Function FilterToeThroughSlopeEnds(toe As List(Of List(Of Point3d)),
                                                       faces As List(Of DesignFace),
                                                       verts As List(Of Point3d)) As List(Of List(Of Point3d))
        If toe Is Nothing OrElse toe.Count <= 1 OrElse faces Is Nothing OrElse verts Is Nothing Then Return toe
        Dim lo As New Dictionary(Of String, Double)(), hi As New Dictionary(Of String, Double)()
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            Dim key As String = f.GroupNo.ToString() & "|" & If(f.IsCut, "C", "F") & "|" & f.Side.ToString()
            If Not lo.ContainsKey(key) Then
                lo(key) = f.Station0 : hi(key) = f.Station1
            Else
                lo(key) = Math.Min(lo(key), f.Station0) : hi(key) = Math.Max(hi(key), f.Station1)
            End If
        Next
        Dim bounds As New List(Of Point3d)()
        For Each kv As KeyValuePair(Of String, Double) In lo
            Dim loPoint As Point3d = Nothing, hiPoint As Point3d = Nothing
            If PointAtStation(verts, kv.Value, loPoint) Then bounds.Add(loPoint)
            If PointAtStation(verts, hi(kv.Key), hiPoint) Then bounds.Add(hiPoint)
        Next
        If bounds.Count = 0 Then Return toe
        Dim keep As New List(Of List(Of Point3d))()
        For Each ln As List(Of Point3d) In toe
            Dim hit As Boolean = False
            For Each p As Point3d In ln
                For Each b As Point3d In bounds
                    Dim d As Double = Math.Sqrt((p.X - b.X) ^ 2 + (p.Y - b.Y) ^ 2)
                    If d <= 0.5 Then hit = True : Exit For
                Next
                If hit Then Exit For
            Next
            If hit Then keep.Add(ln)
        Next
        Return If(keep.Count > 0, keep, toe)
    End Function

    Private Shared Function PointAtStation(verts As List(Of Point3d), sta As Double, ByRef p As Point3d) As Boolean
        If verts Is Nothing OrElse verts.Count < 2 Then Return False
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim dx As Double = verts(i + 1).X - verts(i).X, dy As Double = verts(i + 1).Y - verts(i).Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len < 1.0E-9 Then Continue For
            If sta <= acc + len + 1.0E-9 OrElse i = verts.Count - 2 Then
                Dim t As Double = Math.Max(0.0, Math.Min(1.0, (sta - acc) / len))
                p = New Point3d(verts(i).X + dx * t, verts(i).Y + dy * t,
                                verts(i).Z + (verts(i + 1).Z - verts(i).Z) * t)
                Return True
            End If
            acc += len
        Next
        Return False
    End Function

    Private Shared Function StationOnAxis(verts As List(Of Point3d), x As Double, y As Double) As Double
        Dim best As Double = Double.MaxValue, bestS As Double = 0.0, acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim ax As Double = verts(i).X, ay As Double = verts(i).Y
            Dim dx As Double = verts(i + 1).X - ax, dy As Double = verts(i + 1).Y - ay
            Dim l2 As Double = dx * dx + dy * dy
            If l2 < 1.0E-12 Then Continue For
            Dim t As Double = ((x - ax) * dx + (y - ay) * dy) / l2
            t = Math.Max(0.0, Math.Min(1.0, t))
            Dim px As Double = ax + dx * t, py As Double = ay + dy * t
            Dim d2 As Double = (x - px) ^ 2 + (y - py) ^ 2
            If d2 < best Then
                best = d2
                bestS = acc + Math.Sqrt(l2) * t
            End If
            acc += Math.Sqrt(l2)
        Next
        Return bestS
    End Function

    ' ===== 高级放坡：开放侧边识别 + 沿纵线切向延展 =====

    Private Shared _advSideExtCount As Integer = 0
    ''' <summary>凹角端边交叉被截断/丢弃的坡型带数（诊断用）。</summary>
    Private Shared _flipBandCount As Integer = 0
    ''' <summary>凹点两侧互裁后剩下的带片数（诊断用）。</summary>
    Private Shared _concaveClipCount As Integer = 0
    Private Shared _advSideExtMax As Double = 0.0
    Private Const ADV_SIDE_LIMIT As Double = 3000.0
    Private Const ADV_SIDE_STEP As Double = 5.0
    ''' <summary>高级放坡诊断文件：目录不可用时自动退回临时目录，写失败也不影响出图。</summary>
    Private Const ADV_DIAG_PATH As String = "C:\Users\XD\Documents\deepseek-harness\default-workspace\adv_diag.txt"
    ''' <summary>诊断文件目录：放坡与高级放坡共用，各自写自己的文件名。</summary>
    Private Const DIAG_DIR As String = "C:\Users\XD\Documents\deepseek-harness\default-workspace"

    ''' <summary>指定边坡组的棱柱面（按桩号升序）。默认取主坡面，fieldFaces=True 取场平面。</summary>
    Private Shared Function GroupPrismFaces(faces As List(Of DesignFace), groupNo As Integer,
                                            Optional fieldFaces As Boolean = False) As List(Of DesignFace)
        Dim res As New List(Of DesignFace)()
        If faces IsNot Nothing Then
            For Each f As DesignFace In faces
                If f.Kind = 0 AndAlso f.GroupNo = groupNo AndAlso f.IsField = fieldFaces Then res.Add(f)
            Next
        End If
        res.Sort(Function(a, b) a.Station0.CompareTo(b.Station0))
        Return res
    End Function

    ''' <summary>
    ''' (t,v) 是否越出本面「斜角后的真实端边」。凸点斜角本身会让标准面的 t 超出 [0,Len]，
    ''' 所以高级放坡一律按端边直线 t = t0 + alpha·v 判断延伸区，不能用 t&lt;0 / t&gt;Len。
    ''' </summary>
    Private Shared Function BeyondFaceEnd(f As DesignFace, t As Double, v As Double, atStart As Boolean) As Boolean
        If Not f.RuledReady Then Return If(atStart, t < -1.0E-6, t > f.Len + 1.0E-6)
        If atStart Then Return t < f.RuledTS0 + f.RuledAlS * v - 1.0E-6
        Return t > f.RuledTE0 + f.RuledAlE * v + 1.0E-6
    End Function

    ''' <summary>
    ''' 把延伸后裁剪出的面片按「斜角后的真实端边」裁剪，只保留越出端边的部分。
    ''' 与冻结的 BSRAY 内部面片在端边处严丝合缝，不重叠、不缺面。
    ''' </summary>
    Private Function ClipPatchBeyondEnd(f As DesignFace, q As Patch3) As List(Of Patch3)
        Dim res As New List(Of Patch3)()
        If f Is Nothing OrElse q Is Nothing OrElse Not f.RuledReady Then Return res
        Dim poly As New List(Of Double())()
        For Each p As Point3d In PatchVerts(q)
            Dim t As Double = 0.0, v As Double = 0.0
            PlanParamOf(f, p.X, p.Y, t, v)
            poly.Add(New Double() {t, v})
        Next
        If MaxOf(f.AdvExtStart) > 1.0E-6 Then poly = ClipHalfPlane(poly, 1.0, -f.RuledAlS, -f.RuledTS0, True)
        If poly.Count >= 3 AndAlso MaxOf(f.AdvExtEnd) > 1.0E-6 Then
            poly = ClipHalfPlane(poly, 1.0, -f.RuledAlE, -f.RuledTE0, False)
        End If
        If poly.Count < 3 Then Return res
        Dim pts As New List(Of Point3d)()
        For Each tv As Double() In poly
            Dim xy As Double() = PlanPt(f, tv(0), tv(1))
            pts.Add(New Point3d(xy(0), xy(1), FaceZAt(f, tv(0), tv(1))))
        Next
        ' 裁剪后仍是带内凸多边形：4 顶点直接出四边形，其余才按扇形拆三角形。
        ' 不能一律扇形拆——对角线会把原先落在坡型断点上的边切断，而边坡线/马道线是从面片边界反推的、
        ' 只认两端 v 都在断点上的边，被切断后这一带的边坡线就提取不到，交不到坡口线上。
        ' 统一走 AddPatch 保证顶点逆时针、四点共面。
        If pts.Count = 4 Then
            AddPatch(res, New Patch3() With {.P0 = pts(0), .P1 = pts(1), .P2 = pts(2), .P3 = pts(3), .Quad = True,
                                             .Cut = q.Cut, .Strip = q.Strip, .Band = q.Band})
        Else
            For i As Integer = 1 To pts.Count - 2
                AddPatch(res, New Patch3() With {.P0 = pts(0), .P1 = pts(i), .P2 = pts(i + 1),
                                                 .Cut = q.Cut, .Strip = q.Strip, .Band = q.Band})
            Next
        End If
        Return res
    End Function

    Private Shared Function MaxOf(arr As Double()) As Double
        Dim m As Double = 0.0
        If arr IsNot Nothing Then
            For i As Integer = 0 To arr.Length - 1
                If arr(i) > m Then m = arr(i)
            Next
        End If
        Return m
    End Function

    ''' <summary>诊断落盘：优先固定目录，其次临时目录；任何异常都不阻断命令。放坡与高级放坡共用。</summary>
    Private Shared Sub WriteSlopeDiag(ed As Editor, text As String, fileName As String, label As String)
        For Each p As String In New String() {System.IO.Path.Combine(DIAG_DIR, fileName),
                                              System.IO.Path.Combine(System.IO.Path.GetTempPath(), fileName)}
            Try
                Dim dir As String = System.IO.Path.GetDirectoryName(p)
                If Not System.IO.Directory.Exists(dir) Then System.IO.Directory.CreateDirectory(dir)
                System.IO.File.WriteAllText(p, text)
                ed.WriteMessage(vbLf & prefix_name & label & "诊断：" & p)
                Return
            Catch
            End Try
        Next
    End Sub

    ''' <summary>高级放坡诊断落盘。</summary>
    Private Shared Sub WriteAdvancedDiag(ed As Editor, text As String)
        WriteSlopeDiag(ed, text, "adv_diag.txt", "高级放坡")
    End Sub

    ''' <summary>
    ''' 高级放坡内部设计面直接复用 BSRAY 的 PickDesignMesh。
    ''' 内部凸点斜角、凹点、马道全部保持原放坡算法；侧向延伸只作为独立端部附加面，
    ''' 不再参与内部设计面的重建。
    ''' </summary>
    Private Function PickDesignMeshAdvanced(doc As Document, ed As Editor,
                                             ByRef ctx As TrimContext, ByRef faces As List(Of DesignFace),
                                             Optional ByRef pieces As List(Of BandPiece) = Nothing) As List(Of Tri3)
        Return PickDesignMesh(doc, ed, ctx, faces, pieces)
    End Function

    ''' <summary>
    ''' 边坡组起点是否真正自由：只有同挖填性质的相邻组才算内部接续（与 EndCross 同口径）。
    ''' 异性质的组在同一桩号相接只是左右两侧各有边坡，本组端面仍然暴露，需要延伸交地。
    ''' </summary>
    Private Shared Function GroupStartIsFree(ctx As TrimContext, groupNo As Integer) As Boolean
        If ctx Is Nothing OrElse ctx.Groups Is Nothing Then Return True
        Dim g As SlopeGroup = Nothing
        For Each q As SlopeGroup In ctx.Groups
            If q.No = groupNo Then g = q : Exit For
        Next
        If g Is Nothing Then Return True
        For Each h As SlopeGroup In ctx.Groups
            If h.No = groupNo OrElse h.EndStation - h.StartStation < 1.0E-6 Then Continue For
            If h.IsFill = g.IsFill AndAlso Math.Abs(h.EndStation - g.StartStation) < 1.0E-3 Then Return False
        Next
        Return True
    End Function

    ''' <summary>边坡组终点是否真正自由：只有同挖填性质的相邻组才算内部接续。</summary>
    Private Shared Function GroupEndIsFree(ctx As TrimContext, groupNo As Integer) As Boolean
        If ctx Is Nothing OrElse ctx.Groups Is Nothing Then Return True
        Dim g As SlopeGroup = Nothing
        For Each q As SlopeGroup In ctx.Groups
            If q.No = groupNo Then g = q : Exit For
        Next
        If g Is Nothing Then Return True
        For Each h As SlopeGroup In ctx.Groups
            If h.No = groupNo OrElse h.EndStation - h.StartStation < 1.0E-6 Then Continue For
            If h.IsFill = g.IsFill AndAlso Math.Abs(h.StartStation - g.EndStation) < 1.0E-3 Then Return False
        Next
        Return True
    End Function

    ''' <summary>
    ''' 端部延伸可用的桩号余量：到最近一个同侧边坡组的距离。
    ''' 延伸面片伸进同侧组的桩号区间会与已有边坡叠在一起（多余边坡），余量之外不延伸。
    ''' </summary>
    Private Shared Function SideFreeRoom(ctx As TrimContext, faces As List(Of DesignFace),
                                         groupNo As Integer, atStart As Boolean,
                                         Optional fieldFaces As Boolean = False) As Double
        Dim room As Double = Double.MaxValue
        If ctx Is Nothing OrElse ctx.Groups Is Nothing Then Return room
        Dim mine As List(Of DesignFace) = GroupPrismFaces(faces, groupNo, fieldFaces)
        If mine.Count = 0 Then Return room
        Dim g As SlopeGroup = Nothing
        For Each q As SlopeGroup In ctx.Groups
            If q.No = groupNo Then g = q : Exit For
        Next
        If g Is Nothing Then Return room
        Dim myFieldSide As Integer = If(fieldFaces, -mine(0).Side, 0)
        For Each h As SlopeGroup In ctx.Groups
            If h.No = groupNo OrElse h.EndStation - h.StartStation < 1.0E-6 Then Continue For
            ' 主坡保持原判据不变；场平只在同一侧有相邻组时才限制余量。
            If Not fieldFaces AndAlso h.IsFill <> g.IsFill Then Continue For
            Dim hf As List(Of DesignFace) = GroupPrismFaces(faces, h.No)
            If hf.Count = 0 Then Continue For
            If fieldFaces AndAlso hf(0).Side <> myFieldSide Then Continue For
            If atStart Then
                If h.EndStation <= g.StartStation + 1.0E-3 Then room = Math.Min(room, g.StartStation - h.EndStation)
            Else
                If h.StartStation >= g.EndStation - 1.0E-3 Then room = Math.Min(room, h.StartStation - g.EndStation)
            End If
        Next
        Return room
    End Function

    ''' <summary>同侧余量的诊断文本：没有同侧组时显示 inf。</summary>
    Private Shared Function RoomText(room As Double) As String
        If Double.IsInfinity(room) OrElse room >= Double.MaxValue / 2.0 Then Return "inf"
        Return room.ToString("F3")
    End Function

    ''' <summary>
    ''' 端部剖面诊断：端边各偏距断点的设计高程/地面高程，以及沿切向外延时设计纵线与地面的高程变化。
    ''' 用来区分「延伸后交不到地」是几何上确实不相交，还是延伸片与射线的高程口径不一致。
    ''' </summary>
    Private Sub DumpEndProfile(f As DesignFace, atStart As Boolean, cap As Double,
                               diag As System.Text.StringBuilder)
        If f Is Nothing OrElse _model Is Nothing Then Return
        Dim dir As Double = If(atStart, -1.0, 1.0)
        Dim tb As Double = If(atStart, f.T0, f.T1)
        diag.AppendLine("  ruledAlS=" & f.RuledAlS.ToString("F4") & " ruledAlE=" & f.RuledAlE.ToString("F4") &
                        " cSZ=" & f.RuledCSZ.ToString("F3") & " cEZ=" & f.RuledCEZ.ToString("F3") &
                        " grade=" & f.Grade.ToString("F5") & " Pz=" & f.Pz.ToString("F3") &
                        " cap=" & cap.ToString("F2"))
        For Each v As Double In f.Vb
            Dim p As Point3d = FacePt(f, tb, v)
            Dim g As Double? = _model.ElevateAtD(p.X, p.Y, False)
            diag.AppendLine("    endV v=" & v.ToString("F2") & " dsnZ=" & p.Z.ToString("F3") &
                            " gndZ=" & If(g.HasValue, g.Value.ToString("F3"), "null") &
                            " d=" & If(g.HasValue, (g.Value - p.Z).ToString("F3"), "null"))
        Next
        Dim stp As Double = Math.Max(5.0, cap / 12.0)
        Dim p0 As Point3d = FacePt(f, tb, 0.0)
        For s As Double = 0.0 To cap + 1.0E-6 Step stp
            Dim x As Double = p0.X + f.Ux * dir * s, y As Double = p0.Y + f.Uy * dir * s
            Dim z As Double = p0.Z + f.Grade * dir * s
            Dim g As Double? = _model.ElevateAtD(x, y, False)
            diag.AppendLine("    ray s=" & s.ToString("F1") & " dsnZ=" & z.ToString("F3") &
                            " gndZ=" & If(g.HasValue, g.Value.ToString("F3"), "null") &
                            " d=" & If(g.HasValue, (g.Value - z).ToString("F3"), "null"))
        Next
    End Sub

    ''' <summary>
    ''' 高级放坡端部延伸校验：
    ''' 1) 相邻坡面带/马道带在共用偏距断点处延伸距离是否一致；
    ''' 2) 延伸是否与端部凸点斜角同时作用；
    ''' 3) 延伸后坡口线是否仍未回到设计纵线。
    ''' </summary>
    Private Function ValidateAdvancedExtension(ctx As TrimContext,
                                               faces As List(Of DesignFace),
                                               toeByGroup As Dictionary(Of Integer, List(Of List(Of Point3d))),
                                               startMissing As HashSet(Of Integer),
                                               endMissing As HashSet(Of Integer),
                                               diag As System.Text.StringBuilder) As Integer
        Dim warns As Integer = 0
        For Each atStart As Boolean In New Boolean() {True, False}
            Dim missing As HashSet(Of Integer) = If(atStart, startMissing, endMissing)
            If missing Is Nothing Then Continue For
            For Each gno As Integer In missing
                Dim fs As List(Of DesignFace) = GroupPrismFaces(faces, gno)
                If fs.Count = 0 Then Continue For
                Dim f As DesignFace = If(atStart, fs(0), fs(fs.Count - 1))
                Dim s0 As Double = 0.0, s1 As Double = 0.0
                GetGroupStationRange(ctx, faces, gno, s0, s1)
                Dim grpType As String = f.GroupType
                Dim grpName As String = f.GroupName
                If ctx IsNot Nothing AndAlso ctx.Groups IsNot Nothing AndAlso (grpType = "" OrElse grpName = "") Then
                    For Each gg As SlopeGroup In ctx.Groups
                        If gg.No = gno Then
                            grpType = gg.Type
                            grpName = gg.Name
                            Exit For
                        End If
                    Next
                End If
                diag.AppendLine("--- EXT DETAIL group=" & gno & " type=" & grpType &
                                " name=" & grpName & " end=" & If(atStart, "S", "E") &
                                " station=" & If(atStart, s0, s1).ToString("F3") & " ---")
                diag.AppendLine("  face id=" & f.Id & " side=" & f.Side & " cut=" & f.IsCut &
                                " len=" & f.Len.ToString("F3") &
                                " T0=" & f.T0.ToString("F3") & " T1=" & f.T1.ToString("F3") &
                                " ExtStart=" & f.ExtStart.ToString("F3") &
                                " ExtEnd=" & f.ExtEnd.ToString("F3") &
                                " ruledTS0=" & f.RuledTS0.ToString("F3") &
                                " ruledTE0=" & f.RuledTE0.ToString("F3"))
                DumpEndProfile(f, atStart, AdvancedSideBoundaryLength(f, atStart), diag)
                Dim arr As Double() = If(atStart, f.AdvExtStart, f.AdvExtEnd)
                Dim miter As Double = If(atStart, f.ExtStart, f.ExtEnd)
                Dim anyExt As Boolean = False
                If arr IsNot Nothing Then
                    For i As Integer = 0 To arr.Length - 1
                        If arr(i) > 1.0E-6 Then anyExt = True
                    Next
                    For j As Integer = 0 To f.Vb.Length - 2
                        Dim v0 As Double = f.Vb(j), v1 As Double = f.Vb(j + 1)
                        Dim contact As Boolean = BandSideHasTerrainContact(f, j, atStart)
                        Dim geomD As Double = BandSideExtentDistance(f, j, atStart)
                        Dim advD As Double = 0.0
                        If j < arr.Length Then advD = arr(j)
                        diag.AppendLine("  band=" & j & " v=" & v0.ToString("F3") & "-" & v1.ToString("F3") &
                                        " contact=" & contact &
                                        " geomFirstD=" & geomD.ToString("F3") &
                                        " advD=" & advD.ToString("F3") &
                                        " diff=" & (advD - geomD).ToString("F3"))
                    Next
                    For i As Integer = 0 To arr.Length - 2
                        If arr(i) > 1.0E-6 OrElse arr(i + 1) > 1.0E-6 Then
                            If Math.Abs(arr(i) - arr(i + 1)) > 0.05 Then
                                diag.AppendLine("  EXT_RAW_BAND_DIFF group=" & gno &
                                                " end=" & If(atStart, "S", "E") &
                                                " band=" & i & "/" & (i + 1) &
                                                " d0=" & arr(i).ToString("F3") &
                                                " d1=" & arr(i + 1).ToString("F3"))
                            End If
                        End If
                    Next
                End If
                If anyExt AndAlso miter > 1.0E-6 Then
                    diag.AppendLine("  EXT_MITER group=" & gno & " end=" & If(atStart, "S", "E") &
                                    " miter=" & miter.ToString("F3"))
                    warns += 1
                End If
                Dim chains As List(Of List(Of Point3d)) = Nothing
                If toeByGroup IsNot Nothing Then toeByGroup.TryGetValue(gno, chains)
                Dim main As List(Of Point3d) = ToeMainChain(chains, ctx.Verts)
                Dim reaches As Boolean = ChainReachesAxis(main, ctx.Verts, If(atStart, s0, s1))
                diag.AppendLine("  toeChains=" & If(chains Is Nothing, 0, chains.Count) &
                                " mainReaches=" & reaches)
                If chains IsNot Nothing Then
                    For ci As Integer = 0 To chains.Count - 1
                        Dim zMax As Double = 0.0, zBad As Integer = 0
                        Dim zOk As Boolean = ToeChainTerrainCheck(chains(ci), zMax, zBad)
                        Dim cmin As Double = 0.0, cmax As Double = 0.0
                        ToeStationRange(New List(Of List(Of Point3d))() From {chains(ci)}, ctx.Verts, cmin, cmax)
                        diag.AppendLine("  chain" & ci & " pts=" & chains(ci).Count &
                                        " sta=" & cmin.ToString("F3") & "-" & cmax.ToString("F3") &
                                        " zMaxErr=" & zMax.ToString("F4") &
                                        " zBad=" & zBad & " zOK=" & zOk &
                                        " reachesS=" & ChainReachesAxis(chains(ci), ctx.Verts, s0) &
                                        " reachesE=" & ChainReachesAxis(chains(ci), ctx.Verts, s1))
                    Next
                End If
                If anyExt AndAlso Not reaches Then
                    diag.AppendLine("  EXT_TOE_MISSING group=" & gno & " end=" & If(atStart, "S", "E"))
                    warns += 1
                End If
            Next
        Next
        Return warns
    End Function

    Private Function PickTrimPatchesAdvanced(doc As Document, ed As Editor, ByRef ctx As TrimContext,
                                             ByRef faces As List(Of DesignFace),
                                             Optional ByRef toeLines As List(Of List(Of Point3d)) = Nothing,
                                             Optional ByRef meshOut As List(Of Tri3) = Nothing) As List(Of Patch3)
        Dim pieces As List(Of BandPiece) = Nothing
        _advIntersectTiming = ""
        ' 分阶段计时：高级放坡比放坡多出诊断扫描与两轮延伸求交，先量出各阶段耗时再针对性优化。
        AdvTrace("pick trim start")
        Dim sw As System.Diagnostics.Stopwatch = System.Diagnostics.Stopwatch.StartNew()
        Dim mesh As List(Of Tri3) = PickDesignMeshAdvanced(doc, ed, ctx, faces, pieces)
        AdvTrace("mesh ready")
        If mesh Is Nothing Then Return Nothing
        meshOut = mesh
        Dim tMesh As Long = sw.ElapsedMilliseconds
        ' 内部面片冻结为 BSRAY 原样结果：求交、串线、裁剪全部与 BSRAY 同口径，
        ' 凹角、坡口线、横剖面都不受端部延伸影响。
        Dim segs As New List(Of Point3d())(), segFaces As New List(Of Integer)()
        IntersectTin(mesh, _model, segs, New HashSet(Of Integer)(), segFaces)
        AdvTrace("hit1 done")
        Dim tHit1 As Long = sw.ElapsedMilliseconds
        Dim qPatches As List(Of Patch3) =
            BuildTrimPatchesTrue(faces, pieces, segs, segFaces, ChainGraph(segs, DSN_CHAIN_TOL))
        Dim tTrim1 As Long = sw.ElapsedMilliseconds
        AdvTrace("trim1 done")
        ' 端部延伸只改副本，绝不改写基线面。
        Dim workFaces As New List(Of DesignFace)()
        For Each bf As DesignFace In faces
            workFaces.Add(bf.CloneForAdvanced())
        Next
        faces = workFaces
        Dim toeByGroup As Dictionary(Of Integer, List(Of List(Of Point3d))) =
            BuildToeChainsByGroup(faces, segs, segFaces)
        _advSideExtCount = 0
        _flipBandCount = 0
        _concaveClipCount = 0
        ' 只对坡口线未回到设计纵线的端部做侧向延伸；完整端部不动。
        Dim startMissing As New HashSet(Of Integer)(), endMissing As New HashSet(Of Integer)()
        Dim fieldStartMissing As New HashSet(Of Integer)(), fieldEndMissing As New HashSet(Of Integer)()
        Dim groupIds As New HashSet(Of Integer)()
        If ctx.Groups IsNot Nothing Then
            For Each g As SlopeGroup In ctx.Groups : groupIds.Add(g.No) : Next
        End If
        For Each f As DesignFace In faces
            If f.Kind = 0 Then groupIds.Add(f.GroupNo)
        Next
        For Each gno As Integer In groupIds
            ' 零长度空组没有任何棱柱面，无从延伸；直接跳过并提示，避免整条命令因空组拿不到延伸距离。
            If GroupPrismFaces(faces, gno).Count = 0 Then
                ed.WriteMessage(vbLf & prefix_name & "边坡组 " & gno & " 没有设计面，跳过侧向延伸。")
                Continue For
            End If
            Dim s0 As Double = 0.0, s1 As Double = 0.0
            GetGroupStationRange(ctx, faces, gno, s0, s1)
            Dim chains As List(Of List(Of Point3d)) = Nothing
            toeByGroup.TryGetValue(gno, chains)
            Dim mainChain As List(Of Point3d) = ToeMainChain(chains, ctx.Verts)
            ' 端部是否交地，看端边处还有没有需要继续放坡的实坡面带（挖方设计面低于地面、填方设计面高于地面）。
            ' 不能用「坡口线是否回到设计纵线」当判据：零点处坡口线本来就会收在纵线上，
            ' 但端边处各级坡面可能仍然敞开没交地——那种端边坡线/马道线停在端边、够不到坡口线。
            Dim gfs As List(Of DesignFace) = GroupPrismFaces(faces, gno)
            Dim startOpen As Boolean = EndHasOpenBand(gfs(0), True)
            Dim endOpen As Boolean = EndHasOpenBand(gfs(gfs.Count - 1), False)
            ' 侧向延伸只补真正的自由端：该端没有同侧同性质的相邻组接续，才往外放坡交地。
            If GroupStartIsFree(ctx, gno) AndAlso startOpen Then startMissing.Add(gno)
            If GroupEndIsFree(ctx, gno) AndAlso endOpen Then endMissing.Add(gno)
            ' 场平面同样走侧向延伸交地：复用主坡的端部开放判据与延伸求交。
            Dim ffs As List(Of DesignFace) = GroupPrismFaces(faces, gno, True)
            If ffs.Count > 0 Then
                If GroupStartIsFree(ctx, gno) AndAlso EndHasOpenBand(ffs(0), True) Then fieldStartMissing.Add(gno)
                If GroupEndIsFree(ctx, gno) AndAlso EndHasOpenBand(ffs(ffs.Count - 1), False) Then fieldEndMissing.Add(gno)
            End If
        Next
        Dim tJudge As Long = sw.ElapsedMilliseconds
        Dim diag As New System.Text.StringBuilder()
        diag.AppendLine("=== BSADV diagnostic ===")
        For Each gno As Integer In groupIds
            Dim s0 As Double = 0.0, s1 As Double = 0.0
            GetGroupStationRange(ctx, faces, gno, s0, s1)
            Dim chains As List(Of List(Of Point3d)) = Nothing
            toeByGroup.TryGetValue(gno, chains)
            Dim mainChain As List(Of Point3d) = ToeMainChain(chains, ctx.Verts)
            diag.AppendLine("group=" & gno & " station=" & s0.ToString("F2") & "-" & s1.ToString("F2") &
                            " chains=" & If(chains Is Nothing, 0, chains.Count) &
                            " startFree=" & GroupStartIsFree(ctx, gno) &
                            " endFree=" & GroupEndIsFree(ctx, gno) &
                            " anyS=" & ToeEndReachesAxis(chains, ctx.Verts, s0) &
                            " anyE=" & ToeEndReachesAxis(chains, ctx.Verts, s1) &
                            " mainS=" & ChainReachesAxis(mainChain, ctx.Verts, s0) &
                            " mainE=" & ChainReachesAxis(mainChain, ctx.Verts, s1))
            If chains IsNot Nothing Then
                For ci As Integer = 0 To chains.Count - 1
                    Dim zMax As Double = 0.0, zBad As Integer = 0
                    Dim zOk As Boolean = ToeChainTerrainCheck(chains(ci), zMax, zBad)
                    Dim cmn As Double = 0.0, cmx As Double = 0.0
                    ToeStationRange(New List(Of List(Of Point3d))() From {chains(ci)}, ctx.Verts, cmn, cmx)
                    diag.AppendLine("  chain" & ci & " pts=" & chains(ci).Count &
                                    " sta=" & cmn.ToString("F2") & "-" & cmx.ToString("F2") &
                                    " zMaxErr=" & zMax.ToString("F4") & " zBad=" & zBad & " zOK=" & zOk)
                Next
            End If
            Dim fs As List(Of DesignFace) = GroupPrismFaces(faces, gno)
            If fs.Count = 0 Then Continue For
            diag.AppendLine("  faces=" & fs.Count)
            Dim firstF As DesignFace = fs(0), lastF As DesignFace = fs(fs.Count - 1)
            ' 交地距离要沿射线遍历全部地形三角形，只对真正缺失的端算；其余端给不出延伸依据，不必白跑。
            Dim sMiss As Boolean = startMissing.Contains(gno), eMiss As Boolean = endMissing.Contains(gno)
            For j As Integer = 0 To firstF.Vb.Length - 2
                diag.AppendLine("  S band=" & j & " v=" & firstF.Vb(j).ToString("F2") & "-" &
                                firstF.Vb(j + 1).ToString("F2") &
                                " contact=" & BandSideHasTerrainContact(firstF, j, True) &
                                If(sMiss, " dist=" & BandSideExtentDistance(firstF, j, True).ToString("F3"), ""))
            Next
            For j As Integer = 0 To lastF.Vb.Length - 2
                diag.AppendLine("  E band=" & j & " v=" & lastF.Vb(j).ToString("F2") & "-" &
                                lastF.Vb(j + 1).ToString("F2") &
                                " contact=" & BandSideHasTerrainContact(lastF, j, False) &
                                If(eMiss, " dist=" & BandSideExtentDistance(lastF, j, False).ToString("F3"), ""))
            Next
        Next
        Dim tScan As Long = sw.ElapsedMilliseconds
        Dim tExt As Long = tScan
        diag.AppendLine("missingS=" & String.Join(",", startMissing) & " missingE=" & String.Join(",", endMissing))
        DumpConcaveSeams(faces, diag)
        DumpFaceEnds(faces, diag)
        Dim extBands As Integer = 0
        ' 缺失端：沿纵线切向求交地距离，直接作为该端的延伸量——与放坡命令同一套射线求交。
        ' 不再「先撑到数模边界求交、再按带回调」：省掉一轮全量求交，也避免交线串链把延伸量取偏。
        ' 整端取同一个延伸量（最远交地带），端边保持一条直线——与放坡命令水平延伸
        ' （StartExtentOf / TailHorizontalEndOf 取所有采样断面最远交地）同一口径。
        ' 逐带各取各的会让相邻带端边错开成台阶，坡口线在台阶处断开、边坡线交不到坡口线上。
        ' 延伸量受同侧余量约束：伸进已有同侧边坡的桩号区间会叠出多余边坡。
        For Each atStart As Boolean In New Boolean() {True, False}
            ' 主坡与场平共用同一套侧向延伸：判自由端、同侧余量、切向交地距离、端边统一延伸量。
            For Each fieldPass As Boolean In New Boolean() {False, True}
                Dim missing As HashSet(Of Integer) =
                    If(fieldPass, If(atStart, fieldStartMissing, fieldEndMissing), If(atStart, startMissing, endMissing))
                If missing Is Nothing Then Continue For
                For Each gno As Integer In missing
                    Dim fs As List(Of DesignFace) = GroupPrismFaces(faces, gno, fieldPass)
                    If fs.Count = 0 Then Continue For
                    Dim ef As DesignFace = If(atStart, fs(0), fs(fs.Count - 1))
                    Dim room As Double = SideFreeRoom(ctx, faces, gno, atStart, fieldPass)
                    Dim d As Double = 0.0
                    For j As Integer = 0 To ef.Vb.Length - 2
                        d = Math.Max(d, BandSideExtentDistance(ef, j, atStart))
                    Next
                    ' 延伸量与放坡起点水平延伸同口径：交地距离再加一个步长（TailHorizontalEndOf 的 far + DSN_TAIL_STEP）。
                    ' 延伸片外边界正好压在交地上时，交线退化到边界上，求交会漏掉这一带的坡口线，端部断成两截。
                    If d > 1.0E-6 Then d += DSN_TAIL_STEP
                    d = Math.Max(0.0, Math.Min(d, room))
                    Dim arr As Double() = If(atStart, ef.AdvExtStart, ef.AdvExtEnd)
                    If arr Is Nothing OrElse arr.Length <> ef.Vb.Length - 1 Then
                        arr = New Double(ef.Vb.Length - 2) {}
                        If atStart Then ef.AdvExtStart = arr Else ef.AdvExtEnd = arr
                    End If
                    For j As Integer = 0 To arr.Length - 1 : arr(j) = d : Next
                    If d > 1.0E-6 Then extBands += arr.Length
                    diag.AppendLine("  ext " & If(fieldPass, "F", "") & If(atStart, "S", "E") & " g=" & gno & " faces=" & fs.Count &
                                    " side=" & ef.Side & " room=" & RoomText(room) &
                                    " d=" & If(d > 1.0E-6, d.ToString("F3"), "none"))
                    ' 延伸端一览：命令栏给出实际执行的延伸距离，便于和图面核对。
                    ed.WriteMessage(vbLf & prefix_name & If(fieldPass, "场平", "") & "侧向延伸交地：边坡组 " & gno & If(atStart, " 起点", " 终点") &
                                    If(d > 1.0E-6, " 外延 " & d.ToString("F2") & " m", " 未交地，保持原端面"))
                Next
            Next
        Next
        If extBands > 0 Then
            AdvTrace("ext rebuild start")
            ' 延伸片贴在内片外面、与内片共用端边：整张面重建后求交，内部面片仍用冻结结果，延伸片单独裁剪。
            pieces = Nothing
            mesh = BuildTrueSurface(faces, pieces)
            meshOut = mesh
            DumpMeshBackSide(faces, mesh, diag)
            segs = New List(Of Point3d())() : segFaces = New List(Of Integer)()
            IntersectTin(mesh, _model, segs, New HashSet(Of Integer)(), segFaces)
            AdvTrace("ext hit done")
            toeByGroup = BuildToeChainsByGroup(faces, segs, segFaces)
            tExt = sw.ElapsedMilliseconds
        End If
        _advSideExtCount = extBands
        ' 每组坡口线只出一条：取本组主链（覆盖全桩号那条）；端点若落在组端边（偏距>0）而没到纵线端点，
        ' 就沿端边补到纵线端点——坡口线是边坡曲面外边界，包含端边封口段。
        ' 组内其余碎链（孤立小闭环、端边残段）不落图。
        Dim toe As New List(Of List(Of Point3d))()
        Dim toeGroupKeys As New List(Of Integer)(toeByGroup.Keys)
        toeGroupKeys.Sort()
        For Each gno As Integer In toeGroupKeys
            Dim stitched As List(Of List(Of Point3d)) = StitchChains(toeByGroup(gno), DSN_TOE_STITCH_TOL)
            Dim mainChain As List(Of Point3d) = ToeMainChain(stitched, ctx.Verts)
            If mainChain Is Nothing OrElse mainChain.Count < 2 Then Continue For
            Dim gfs As List(Of DesignFace) = GroupPrismFaces(faces, gno)
            If gfs.Count = 0 Then Continue For
            Dim line As New List(Of Point3d)(mainChain)
            line = CloseToeOnSection(line, gfs(0), True)
            line = CloseToeOnSection(line, gfs(gfs.Count - 1), False)
            toe.Add(line)
        Next
        ' 场平面自身也走同一套求交/串线/封口：每组再出一条从设计纵线起点到终点的连续场平坡口线。
        Dim fieldToeByGroup As Dictionary(Of Integer, List(Of List(Of Point3d))) =
            BuildToeChainsByGroup(faces, segs, segFaces, True)
        Dim fieldKeys As New List(Of Integer)(fieldToeByGroup.Keys)
        fieldKeys.Sort()
        For Each gno As Integer In fieldKeys
            Dim fstitched As List(Of List(Of Point3d)) = StitchChains(fieldToeByGroup(gno), DSN_TOE_STITCH_TOL)
            Dim fchain As List(Of Point3d) = ToeMainChain(fstitched, ctx.Verts)
            If fchain Is Nothing OrElse fchain.Count < 2 Then Continue For
            Dim ffs As List(Of DesignFace) = GroupPrismFaces(faces, gno, True)
            If ffs.Count = 0 Then Continue For
            Dim fline As New List(Of Point3d)(fchain)
            fline = CloseToeOnSection(fline, ffs(0), True)
            fline = CloseToeOnSection(fline, ffs(ffs.Count - 1), False)
            toe.Add(fline)
        Next
        toeLines = toe
        diag.AppendLine("toeLines(按组一条)=" & toeLines.Count)
        For ti As Integer = 0 To toeLines.Count - 1
            Dim tmn As Double = 0.0, tmx As Double = 0.0
            ToeStationRange(New List(Of List(Of Point3d))() From {toeLines(ti)}, ctx.Verts, tmn, tmx)
            Dim pa As Point3d = toeLines(ti)(0), pb As Point3d = toeLines(ti)(toeLines(ti).Count - 1)
            diag.AppendLine("  toeLine" & ti & " pts=" & toeLines(ti).Count &
                            " sta=" & tmn.ToString("F3") & "-" & tmx.ToString("F3") &
                            " A=(" & pa.X.ToString("F3") & "," & pa.Y.ToString("F3") & "," & pa.Z.ToString("F3") & ")" &
                            " B=(" & pb.X.ToString("F3") & "," & pb.Y.ToString("F3") & "," & pb.Z.ToString("F3") & ")")
        Next
        ' 内部面片用冻结的 BSRAY 结果；延伸面片单独裁剪后按端边直线精确裁剪，只保留越出端边的部分，
        ' 与内部面片在端边处严丝合缝：既不拼接冻结面片（重叠闪烁），也不做包络删面（缺面、横剖面断线）。
        Dim patches As New List(Of Patch3)(qPatches)
        If extBands > 0 Then
            Dim extAll As List(Of Patch3) =
                BuildTrimPatchesTrue(faces, pieces, segs, segFaces, ChainGraph(segs, DSN_CHAIN_TOL))
            For Each q As Patch3 In extAll
                If q.Strip < 0 OrElse q.Strip >= faces.Count Then Continue For
                Dim ef As DesignFace = faces(q.Strip)
                If ef Is Nothing OrElse ef.Kind <> 0 Then Continue For
                If MaxOf(ef.AdvExtStart) <= 1.0E-6 AndAlso MaxOf(ef.AdvExtEnd) <= 1.0E-6 Then Continue For
                patches.AddRange(ClipPatchBeyondEnd(ef, q))
            Next
        End If
        diag.AppendLine("patches: base=" & qPatches.Count & " total=" & patches.Count)
        DumpToeOverrun(faces, toeByGroup, ctx, diag)
        DumpToeDetail(faces, toeByGroup, mesh, segs, segFaces, pieces, diag)
        Dim tFinal As Long = sw.ElapsedMilliseconds
        DumpNarrowPatches(patches, faces, diag)
        DumpToeGaps(toe, diag)
        ' 高级放坡不再额外拆三角/过滤 sliver：最终裁剪与普通放坡使用同一份成熟结果。
        ' 之前额外过滤会把正常但很窄的过渡三角删掉，坡面上出现细缝，看起来像缺 3DFACE。
        Dim nTri As Integer = 0
        For Each q As Patch3 In patches
            If Not q.Quad Then nTri += 1
        Next
        If Not _dsnSilent Then
            ed.WriteMessage(vbLf & prefix_name & "高级放坡按地形裁剪：原 " & mesh.Count & " 三角 " & AreaOf(mesh).ToString("F1") &
                            " m2 → 面片 " & patches.Count & " 个（四边形 " & (patches.Count - nTri) & "、三角形 " & nTri &
                            "），" & AreaOfPatches(patches).ToString("F1") & " m2（坡口线 " & toe.Count & " 条、" &
                            ToePointCount(toe) & " 点；侧边延展 " & _advSideExtCount & " 处）")
        End If
        diag.AppendLine("final toe lines=" & toe.Count)
        For ti As Integer = 0 To toe.Count - 1
            Dim fzMax As Double = 0.0, fzBad As Integer = 0
            Dim fzOk As Boolean = ToeChainTerrainCheck(toe(ti), fzMax, fzBad)
            diag.AppendLine("  finalToe" & ti & " pts=" & toe(ti).Count &
                            " zMaxErr=" & fzMax.ToString("F4") & " zBad=" & fzBad & " zOK=" & fzOk)
        Next
        Dim tVal0 As Long = sw.ElapsedMilliseconds
        Dim advWarn As Integer = ValidateAdvancedExtension(ctx, faces, toeByGroup,
                                                           startMissing, endMissing, diag)
        diag.AppendLine("advWarn=" & advWarn)
        Dim timing As String = "耗时(ms)：建模 " & tMesh & "（" & _advModelTiming & "）、首次求交 " & (tHit1 - tMesh) &
                               "、首次裁剪 " & (tTrim1 - tHit1) & "、端部判定 " & (tJudge - tTrim1) &
                               "、端部扫描 " & (tScan - tJudge) & "、延伸求交 " & (tExt - tScan) &
                               "、最终裁剪 " & (tFinal - tExt) &
                               "、延伸校验 " & (sw.ElapsedMilliseconds - tVal0) & "  求交明细：" & _advIntersectTiming
        diag.AppendLine(timing)
        If Not _dsnSilent Then ed.WriteMessage(vbLf & prefix_name & timing)
        WriteAdvancedDiag(ed, diag.ToString() & "advExtBands=" & extBands & vbLf &
                          "flipBands(凹角端边交叉被截断/丢弃的坡型带)=" & _flipBandCount & vbLf &
                          "concavePieces(凹点两侧互裁后带片数)=" & _concaveClipCount & vbLf)
        If advWarn > 0 Then
            ed.WriteMessage(vbLf & prefix_name & "高级放坡端部延伸检测到 " & advWarn &
                            " 处异常，详见 adv_diag.txt（EXT_MITER / EXT_TOE_MISSING；" &
                            "原始带间差异见 EXT_RAW_BAND_DIFF）")
        End If
        Return patches
    End Function

    ''' <summary>高级放坡：每个棱柱面都沿纵线向起止两个方向延展，直到数模边界；阈值按数模边界。</summary>
    Private Function ExtendOpenFaceSides(faces As List(Of DesignFace), verts As List(Of Point3d)) As Integer
        _advSideExtCount = 0 : _advSideExtMax = 0.0
        If faces Is Nothing OrElse verts Is Nothing OrElse verts.Count < 2 Then Return 0
        ' 侧向延伸以「边坡」为对象，并以「每级边坡」为判定单元：
        ' 同一 GroupNo / 挖填 / 坡侧的若干计算单元作为一个边坡，
        ' 只在边坡的起、终两个外端判断并延伸；边坡内部计算单元之间的凸点/凹点全部交还给
        ' 原放坡的斜角/圆弧与角部裁剪算法处理。只有某一级边坡的侧向没有接地时，
        ' 才单独延伸这一级的坡型带，其他级保持原状。
        Dim bySlope As New Dictionary(Of String, List(Of DesignFace))()
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            Dim key As String = f.GroupNo.ToString() & "|" & If(f.IsCut, "C", "F") & "|" & f.Side.ToString()
            Dim lst As List(Of DesignFace) = Nothing
            If Not bySlope.TryGetValue(key, lst) Then
                lst = New List(Of DesignFace)()
                bySlope(key) = lst
            End If
            lst.Add(f)
        Next
        Dim cnt As Integer = 0
        For Each kv As KeyValuePair(Of String, List(Of DesignFace)) In bySlope
            Dim lst As List(Of DesignFace) = kv.Value
            lst.Sort(Function(a, b) a.Station0.CompareTo(b.Station0))
            If lst.Count = 0 Then Continue For
            Dim firstF As DesignFace = lst(0)
            Dim lastF As DesignFace = lst(lst.Count - 1)
            ' 只延伸第 1 个和最后一个计算单元，但不再固定 500 m：
            ' 沿起点/终点方向一直量到 TIN 的真实三角网边界，边界给出多少就延多少。
            ' 只有一个计算单元时它同时是第 1 个和最后一个，两个方向分别求边界。
            Dim dS As Double = AdvancedSideBoundaryLength(firstF, True)
            Dim dE As Double = AdvancedSideBoundaryLength(lastF, False)
            If dS > 1.0E-6 Then firstF.T0 -= dS : cnt += 1
            If dE > 1.0E-6 Then lastF.T1 += dE : cnt += 1
            _advSideExtMax = Math.Max(_advSideExtMax, Math.Max(dS, dE))
        Next
        _advSideExtCount = cnt
        Return cnt
    End Function

    ''' <summary>挖方、填方分别与地形求交，避免两种性质的坡口线在计算阶段混合。</summary>
    Private Sub IntersectTinByType(mesh As List(Of Tri3), ByRef segs As List(Of Point3d()),
                                   ByRef segFaces As List(Of Integer))
        segs = New List(Of Point3d())() : segFaces = New List(Of Integer)()
        If mesh Is Nothing OrElse mesh.Count = 0 Then Return
        Dim meshCut As New List(Of Tri3)(), meshFill As New List(Of Tri3)()
        For Each tr As Tri3 In mesh
            If tr.Cut Then meshCut.Add(tr) Else meshFill.Add(tr)
        Next
        IntersectTin(meshCut, _model, segs, New HashSet(Of Integer)(), segFaces)
        IntersectTin(meshFill, _model, segs, New HashSet(Of Integer)(), segFaces)
    End Sub

    ''' <summary>
    ''' 只为坡口线不完整的边坡组生成虚拟延伸面 L：首、末计算单元沿各自方向延伸到 TIN 边界。
    ''' 完整边坡组的 Q 原样保留。
    ''' </summary>
    Private Function ExtendAdvancedGroupsToBoundary(faces As List(Of DesignFace),
                                                    incomplete As HashSet(Of Integer)) As Integer
        Dim cnt As Integer = 0
        If faces Is Nothing OrElse incomplete Is Nothing OrElse incomplete.Count = 0 Then Return 0
        Dim groups As New Dictionary(Of String, List(Of DesignFace))()
        For Each f As DesignFace In faces
            If f.Kind <> 0 OrElse Not incomplete.Contains(f.GroupNo) Then Continue For
            Dim key As String = f.GroupNo.ToString() & "|" & If(f.IsCut, "C", "F") & "|" & f.Side.ToString()
            Dim lst As List(Of DesignFace) = Nothing
            If Not groups.TryGetValue(key, lst) Then
                lst = New List(Of DesignFace)()
                groups(key) = lst
            End If
            lst.Add(f)
        Next
        For Each kv As KeyValuePair(Of String, List(Of DesignFace)) In groups
            Dim lst As List(Of DesignFace) = kv.Value
            lst.Sort(Function(a, b) a.Station0.CompareTo(b.Station0))
            If lst.Count = 0 Then Continue For
            Dim firstF As DesignFace = lst(0), lastF As DesignFace = lst(lst.Count - 1)
            Dim dS As Double = AdvancedSideBoundaryLength(firstF, True)
            Dim dE As Double = AdvancedSideBoundaryLength(lastF, False)
            If dS > 1.0E-6 Then firstF.T0 -= dS : cnt += 1
            If dE > 1.0E-6 Then lastF.T1 += dE : cnt += 1
            _advSideExtMax = Math.Max(_advSideExtMax, Math.Max(dS, dE))
        Next
        Return cnt
    End Function

    ''' <summary>某一级坡型带在边坡端部的两个边界点上，地形是否已经跨过该级（不取偏距步长）。</summary>
    Private Function BandSideHasTerrainContact(f As DesignFace, band As Integer, atStart As Boolean) As Boolean
        If f Is Nothing OrElse _model Is Nothing Then Return False
        Dim tb As Double = If(atStart, f.T0, f.T1)
        Dim v0 As Double = f.Vb(band), v1 As Double = f.Vb(band + 1)
        Dim p0 As Point3d = FacePt(f, tb, v0)
        Dim p1 As Point3d = FacePt(f, tb, v1)
        Dim g0 As Double? = _model.ElevateAtD(p0.X, p0.Y, False)
        Dim g1 As Double? = _model.ElevateAtD(p1.X, p1.Y, False)
        If Not g0.HasValue OrElse Not g1.HasValue OrElse Double.IsNaN(g0.Value) OrElse Double.IsNaN(g1.Value) Then Return False
        Dim d0 As Double = g0.Value - p0.Z
        Dim d1 As Double = g1.Value - p1.Z
        If Math.Abs(d0) <= 1.0E-4 OrElse Math.Abs(d1) <= 1.0E-4 Then Return True
        Return (d0 <= 0.0 AndAlso d1 >= 0.0) OrElse (d0 >= 0.0 AndAlso d1 <= 0.0)
    End Function

    ''' <summary>
    ''' 端边处是否还有需要继续放坡的坡型带（实坡面）：挖方设计面低于地面、填方设计面高于地面。
    ''' 这是端部是否交地的根本判据。坡口线是否回到设计纵线只是间接表象——零点处坡口线本来就会
    ''' 收在纵线上，但端边处各级坡面可能仍然敞开、没交地，边坡线/马道线停在端边够不到坡口线。
    ''' </summary>
    Private Function EndHasOpenBand(f As DesignFace, atStart As Boolean) As Boolean
        If f Is Nothing OrElse f.Vb Is Nothing OrElse f.Vb.Length < 2 Then Return False
        Dim tb As Double = If(atStart, f.T0, f.T1)
        Dim tbOut As Double = tb + If(atStart, -1.0, 1.0)
        For band As Integer = 0 To f.Vb.Length - 2
            Dim v0 As Double = f.Vb(band), v1 As Double = f.Vb(band + 1)
            If v1 <= 1.0E-6 Then Continue For
            Dim poly As New List(Of Double())() From {
                New Double() {tb, v0}, New Double() {tb, v1},
                New Double() {tbOut, v1}, New Double() {tbOut, v0}}
            If SurfaceValidAt(f, poly) Then Return True
        Next
        Return False
    End Function

    ''' <summary>
    ''' 逐面列出两端端边参数与端边处「地面−设计」高差：端边处坡面是否交地、端边是否斜角延长一目了然。
    ''' 特征线端点够不到坡口线时，用它直接定位到是哪个面的哪一端敞着。
    ''' </summary>
    Private Sub DumpFaceEnds(faces As List(Of DesignFace), diag As System.Text.StringBuilder)
        If faces Is Nothing Then Return
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            diag.AppendLine("faceEnd id=" & f.Id & " group=" & f.GroupNo & If(f.IsCut, " 挖", " 填") &
                            " side=" & f.Side & " T0=" & f.T0.ToString("F3") & " T1=" & f.T1.ToString("F3") &
                            " extS=" & f.ExtStart.ToString("F3") & " extE=" & f.ExtEnd.ToString("F3") &
                            " ruledS(t0=" & f.RuledTS0.ToString("F3") & " al=" & f.RuledAlS.ToString("F4") & ")" &
                            " ruledE(t0=" & f.RuledTE0.ToString("F3") & " al=" & f.RuledAlE.ToString("F4") & ")" &
                            If(f.RuledReady, "", " ruledReady=False"))
            For Each atStart As Boolean In New Boolean() {True, False}
                Dim tb As Double = If(atStart, f.T0, f.T1)
                Dim sb As New System.Text.StringBuilder()
                For Each v As Double In f.Vb
                    If v < -1.0E-6 Then Continue For
                    Dim p As Point3d = FacePt(f, tb, v)
                    Dim g As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p.X, p.Y, False))
                    sb.Append(" v" & v.ToString("F0") & "=" &
                              If(g.HasValue AndAlso Not Double.IsNaN(g.Value), (g.Value - p.Z).ToString("F2"), "null"))
                Next
                diag.AppendLine("  " & If(atStart, "S", "E") & " gnd-dsn:" & sb.ToString())
            Next
        Next
    End Sub

    ''' <summary>
    ''' 逐组检查坡口线是否越出本组设计纵线的桩号范围、是否越过设计纵线（偏距 v&lt;0）。
    ''' 坡口线不该超出所属边坡段的设计纵线；越界说明端部延伸量取大了，或端面判据漏了。
    ''' </summary>
    ''' <summary>
    ''' 诊断：设计面网格有多少顶点落在放坡反方向（偏距为负）。
    ''' 带域偏距从 Vb(0)=0 起，正常不该有顶点落到设计纵线背面；
    ''' 一旦有，与地形求交出来的坡口线就可能穿到放坡反方向。
    ''' </summary>
    Private Shared Sub DumpMeshBackSide(faces As List(Of DesignFace), mesh As List(Of Tri3),
                                        diag As System.Text.StringBuilder)
        Dim nNeg As Integer = 0, nTot As Integer = 0, firstFace As Integer = -1
        Dim worstV As Double = 0.0
        For Each tri As Tri3 In mesh
            If tri.Strip < 0 OrElse tri.Strip >= faces.Count Then Continue For
            Dim f As DesignFace = faces(tri.Strip)
            If f Is Nothing OrElse f.Kind <> 0 Then Continue For
            For Each q As Point3d In New Point3d() {tri.A, tri.B, tri.C}
                Dim t As Double = 0.0, v As Double = 0.0
                PlanParamOf(f, q.X, q.Y, t, v)
                nTot += 1
                If v >= -1.0E-6 Then Continue For
                nNeg += 1
                If v < worstV Then worstV = v
                If firstFace < 0 Then firstFace = f.Id
            Next
        Next
        diag.AppendLine("meshBackSide(设计面网格落在放坡反方向的顶点数)=" & nNeg & "/" & nTot &
                        If(nNeg > 0, " worstV=" & worstV.ToString("F3") & " firstFace=" & firstFace, ""))
    End Sub

    Private Sub DumpToeOverrun(faces As List(Of DesignFace),
                               toeByGroup As Dictionary(Of Integer, List(Of List(Of Point3d))),
                               ctx As TrimContext, diag As System.Text.StringBuilder)
        If toeByGroup Is Nothing OrElse ctx Is Nothing Then Return
        For Each kv As KeyValuePair(Of Integer, List(Of List(Of Point3d))) In toeByGroup
            Dim fs As List(Of DesignFace) = GroupPrismFaces(faces, kv.Key)
            If fs.Count = 0 Then Continue For
            Dim s0 As Double = 0.0, s1 As Double = 0.0
            GetGroupStationRange(ctx, faces, kv.Key, s0, s1)
            Dim mn As Double = Double.MaxValue, mx As Double = -Double.MaxValue, vMin As Double = Double.MaxValue
            Dim extS As Double = 0.0, extE As Double = 0.0
            For Each f As DesignFace In fs
                If f.AdvExtStart IsNot Nothing Then For Each x As Double In f.AdvExtStart : extS = Math.Max(extS, x) : Next
                If f.AdvExtEnd IsNot Nothing Then For Each x As Double In f.AdvExtEnd : extE = Math.Max(extE, x) : Next
            Next
            For Each ln As List(Of Point3d) In kv.Value
                For Each p As Point3d In ln
                    Dim st As Double = StationOnAxis(ctx.Verts, p.X, p.Y)
                    If st < mn Then mn = st
                    If st > mx Then mx = st
                    ' 偏距按点所属面算：组内设计纵线有折转，用第一个面的法向去量后面几段上的点会算出负值。
                    ' 归属按端边截线判断：凸点处端边是角平分斜交截面，t 会超出本面轴向长度，
                    ' 用 [0, Len] 筛会把斜角端边上的点漏掉；侧向延伸片同样在端边之外，一并计入。
                    For Each f As DesignFace In fs
                        Dim t As Double = 0.0, v As Double = 0.0
                        PlanParamOf(f, p.X, p.Y, t, v)
                        Dim tS As Double = f.RuledTS0 + f.RuledAlS * v - extS
                        Dim tE As Double = f.RuledTE0 + f.RuledAlE * v + extE
                        If t < Math.Min(tS, tE) - 1.0 OrElse t > Math.Max(tS, tE) + 1.0 Then Continue For
                        If v < vMin Then vMin = v
                    Next
                Next
            Next
            If mn = Double.MaxValue Then Continue For
            diag.AppendLine("toeOverrun group=" & kv.Key & " side=" & fs(0).Side & " chains=" & kv.Value.Count &
                            " station=" & s0.ToString("F2") & "-" & s1.ToString("F2") &
                            " toe=" & mn.ToString("F2") & "-" & mx.ToString("F2") &
                            " overS=" & Math.Max(0.0, s0 - mn).ToString("F2") &
                            " overE=" & Math.Max(0.0, mx - s1).ToString("F2") &
                            " vMin=" & vMin.ToString("F2"))
            DumpChainBreaks(kv.Value, DSN_CHAIN_TOL, diag)
        Next
    End Sub

    ''' <summary>
    ''' 找相邻坡口线链之间没接上的断口：两条链的端点很近但超过串链容差，输出两端坐标。
    ''' 坡口线出现缺口时，用它直接定位断在哪、差多少。
    ''' </summary>
    Private Shared Sub DumpChainBreaks(chains As List(Of List(Of Point3d)), tol As Double,
                                       diag As System.Text.StringBuilder)
        If chains Is Nothing Then Return
        For a As Integer = 0 To chains.Count - 1
            For b As Integer = a + 1 To chains.Count - 1
                Dim la As List(Of Point3d) = chains(a), lb As List(Of Point3d) = chains(b)
                If la.Count < 2 OrElse lb.Count < 2 Then Continue For
                For Each pa As Point3d In New Point3d() {la(0), la(la.Count - 1)}
                    For Each pb As Point3d In New Point3d() {lb(0), lb(lb.Count - 1)}
                        Dim d As Double = pa.DistanceTo(pb)
                        If d <= tol OrElse d > 2.0 Then Continue For
                        diag.AppendLine("  chainBreak chain" & a & "(pts=" & la.Count & ")-chain" & b &
                                        "(pts=" & lb.Count & ") d=" & d.ToString("F4") &
                                        " a=(" & pa.X.ToString("F3") & "," & pa.Y.ToString("F3") & "," & pa.Z.ToString("F3") & ")" &
                                        " b=(" & pb.X.ToString("F3") & "," & pb.Y.ToString("F3") & "," & pb.Z.ToString("F3") & ")")
                    Next
                Next
            Next
        Next
    End Sub

    ''' <summary>点是否在 (t,v) 参数域多边形内（射线法）。</summary>
    Private Shared Function PointInTVPoly(poly As List(Of Double()), t As Double, v As Double) As Boolean
        Dim inside As Boolean = False
        Dim n As Integer = poly.Count
        For i As Integer = 0 To n - 1
            Dim a As Double() = poly(i), b As Double() = poly((i + 1) Mod n)
            If (a(1) > v) <> (b(1) > v) Then
                Dim x As Double = a(0) + (v - a(1)) * (b(0) - a(0)) / (b(1) - a(1))
                If t < x Then inside = Not inside
            End If
        Next
        Return inside
    End Function

    ''' <summary>坡口线端点与断口探针：端点相对组起点/终点端边的位置，断口处设计网格与地形的高差。</summary>
    Private Sub DumpToeDetail(faces As List(Of DesignFace),
                              toeByGroup As Dictionary(Of Integer, List(Of List(Of Point3d))),
                              mesh As List(Of Tri3), segs As List(Of Point3d()), segFaces As List(Of Integer),
                              pieces As List(Of BandPiece), diag As System.Text.StringBuilder)
        If toeByGroup Is Nothing Then Return
        For Each kv As KeyValuePair(Of Integer, List(Of List(Of Point3d))) In toeByGroup
            Dim grpFaces As List(Of DesignFace) = GroupPrismFaces(faces, kv.Key)
            If grpFaces.Count = 0 Then Continue For
            Dim firstF As DesignFace = grpFaces(0), lastF As DesignFace = grpFaces(grpFaces.Count - 1)
            For ci As Integer = 0 To kv.Value.Count - 1
                Dim ln As List(Of Point3d) = kv.Value(ci)
                If ln.Count = 0 Then Continue For
                For Each endIdx As Integer In New Integer() {0, ln.Count - 1}
                    Dim p As Point3d = ln(endIdx)
                    Dim tS As Double = 0.0, vS As Double = 0.0, tE As Double = 0.0, vE As Double = 0.0
                    PlanParamOf(firstF, p.X, p.Y, tS, vS)
                    PlanParamOf(lastF, p.X, p.Y, tE, vE)
                    diag.AppendLine("  toeEnd g=" & kv.Key & " c" & ci & " i" & endIdx &
                                    " p=(" & p.X.ToString("F3") & "," & p.Y.ToString("F3") & "," & p.Z.ToString("F3") & ")" &
                                    " vS=" & vS.ToString("F3") &
                                    " dS=" & (tS - (firstF.RuledTS0 + firstF.RuledAlS * vS)).ToString("F3") &
                                    " vE=" & vE.ToString("F3") &
                                    " dE=" & (tE - (lastF.RuledTE0 + lastF.RuledAlE * vE)).ToString("F3"))
                Next
                If ln.Count <= 12 Then
                    For ki As Integer = 0 To ln.Count - 1
                        Dim pp As Point3d = ln(ki)
                        diag.AppendLine("    c" & ci & " pt" & ki & " (" & pp.X.ToString("F3") & "," & pp.Y.ToString("F3") & "," & pp.Z.ToString("F3") & ")")
                    Next
                End If
                For b As Integer = ci + 1 To kv.Value.Count - 1
                    Dim lb As List(Of Point3d) = kv.Value(b)
                    If lb.Count = 0 Then Continue For
                    For Each pa As Point3d In New Point3d() {ln(0), ln(ln.Count - 1)}
                        For Each pb As Point3d In New Point3d() {lb(0), lb(lb.Count - 1)}
                            Dim d As Double = pa.DistanceTo(pb)
                            If d <= DSN_CHAIN_TOL OrElse d > 2.0 Then Continue For
                            Dim mx As Double = (pa.X + pb.X) * 0.5, my As Double = (pa.Y + pb.Y) * 0.5
                            Dim c As Boolean = False, sid As Integer = -1
                            Dim mz As Double = MeshZAt(mesh, mx, my, c, sid)
                            Dim gz As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(mx, my, False))
                            diag.AppendLine("  gapProbe g=" & kv.Key & " c" & ci & "-c" & b &
                                            " d=" & d.ToString("F3") &
                                            " meshZ=" & If(Double.IsNaN(mz), "null", mz.ToString("F3")) &
                                            " strip=" & sid &
                                            " gndZ=" & If(gz.HasValue, gz.Value.ToString("F3"), "null") &
                                            If(gz.HasValue AndAlso Not Double.IsNaN(mz), " dz=" & (mz - gz.Value).ToString("F3"), ""))
                            For si As Integer = 0 To segs.Count - 1
                                Dim sg As Point3d() = segs(si)
                                Dim ax As Double = sg(0).X, ay As Double = sg(0).Y
                                Dim dx As Double = sg(1).X - ax, dy As Double = sg(1).Y - ay
                                Dim l2 As Double = dx * dx + dy * dy
                                Dim u As Double = If(l2 < 1.0E-12, 0.0,
                                    Math.Max(0.0, Math.Min(1.0, ((mx - ax) * dx + (my - ay) * dy) / l2)))
                                Dim dmid As Double = Math.Sqrt((mx - (ax + dx * u)) ^ 2 + (my - (ay + dy * u)) ^ 2)
                                If dmid > 1.0 Then Continue For
                                diag.AppendLine("    nearSeg#" & si & " fid=" & If(si < segFaces.Count, segFaces(si), -1) &
                                                " d=" & dmid.ToString("F3") &
                                                " a=(" & sg(0).X.ToString("F3") & "," & sg(0).Y.ToString("F3") & "," & sg(0).Z.ToString("F3") & ")" &
                                                " b=(" & sg(1).X.ToString("F3") & "," & sg(1).Y.ToString("F3") & "," & sg(1).Z.ToString("F3") & ")")
                            Next
                            For Each gf As DesignFace In grpFaces
                                If gf Is Nothing OrElse gf.Kind <> 0 Then Continue For
                                For Each probe As Point3d In New Point3d() {pa, pb}
                                    Dim tf As Double = 0.0, vf As Double = 0.0
                                    PlanParamOf(gf, probe.X, probe.Y, tf, vf)
                                    Dim zf As Double = FaceZAt(gf, tf, vf)
                                    Dim cover As Integer = 0
                                    For Each pc As BandPiece In pieces
                                        If pc.Face.Id <> gf.Id OrElse pc.Pts Is Nothing Then Continue For
                                        If Not PointInTVPoly(pc.Pts, tf, vf) Then Continue For
                                        cover += 1
                                        If cover <= 2 Then
                                            Dim sb As New System.Text.StringBuilder()
                                            For Each q As Double() In pc.Pts
                                                sb.Append("(" & q(0).ToString("F2") & "," & q(1).ToString("F2") & ")")
                                            Next
                                            diag.AppendLine("        cover f=" & gf.Id & " band=" & pc.Band & " pts=" & sb.ToString())
                                        End If
                                    Next
                                    diag.AppendLine("      atFace f=" & gf.Id &
                                                    " probe=(" & probe.X.ToString("F3") & "," & probe.Y.ToString("F3") & "," & probe.Z.ToString("F3") & ")" &
                                                    " t=" & tf.ToString("F3") & " v=" & vf.ToString("F3") &
                                                    " fz=" & zf.ToString("F3") & " inPiece=" & (cover > 0))
                                Next
                            Next
                        Next
                    Next
                Next
            Next
        Next
    End Sub

    ''' <summary>某一级坡型带沿边坡端部方向延伸时，两个边界点的第一处交地距离，取最远值。</summary>
    Private Function BandSideExtentDistance(f As DesignFace, band As Integer, atStart As Boolean) As Double
        If f Is Nothing OrElse _model Is Nothing Then Return 0.0
        Dim dir As Double = If(atStart, -1.0, 1.0)
        Dim tb As Double = If(atStart, f.T0, f.T1)
        Dim maxCross As Double = 0.0
        Dim anyCross As Boolean = False
        ' 主坡每级坡带边界就是坡型断点，取两侧边界线即可；场平只有一个大梯形带，
        ' 端部敞开的交地段在带内，必须与侧向延展同口径按带内加密偏距逐线求交。
        Dim vs As List(Of Double)
        If f.IsField Then
            vs = ProfileSampleVs(f)
        Else
            vs = New List(Of Double)() From {f.Vb(band), f.Vb(band + 1)}
        End If
        For Each v As Double In vs
            Dim hitS As Double = 0.0
            If FirstTerrainHitOnLine(f, v, tb, dir, hitS) Then
                maxCross = Math.Max(maxCross, hitS)
                anyCross = True
            End If
        Next
        Return If(anyCross, maxCross, 0.0)
    End Function

    ''' <summary>
    ''' 坡型边界线与地形 TIN 三角的精确求交（不取任何步长）。
    ''' 边界线固定偏距 v、沿纵线切向 t 走，在三维中是一条直线；
    ''' 逐个地形三角求线面交点并判断落在三角内，取延伸方向上第一个 s≥0 交点。
    ''' </summary>
    Private Function FirstTerrainHitOnLine(f As DesignFace, v As Double, tb As Double,
                                            dir As Double, ByRef hitS As Double) As Boolean
        If f Is Nothing OrElse _model Is Nothing OrElse f.Kind <> 0 Then Return False
        Dim p0 As Point3d = FacePt(f, tb, v)
        Return _model.FirstRayHit(p0.X, p0.Y, p0.Z, f.Ux * dir, f.Uy * dir, f.Grade * dir, hitS)
    End Function


    ''' <summary>
    ''' 该计算单元的起点/终点法向侧是否已有相邻计算单元（不区分挖填/左右）。
    ''' 转角两侧由原放坡的斜角/圆弧/切填零点过渡处理；这里若再延展，会从转角处
    ''' 长出一片与另一段不相干的翼状坡面，正是图上的孤立竖条。
    ''' </summary>
    Private Shared Function HasSameSlopeNeighbor(faces As List(Of DesignFace), f As DesignFace, atStart As Boolean) As Boolean
        If faces Is Nothing OrElse f Is Nothing Then Return False
        For Each g As DesignFace In faces
            If g Is f OrElse g.Kind <> 0 Then Continue For
            If atStart Then
                If Math.Abs(g.Station1 - f.Station0) <= 0.05 Then Return True
            Else
                If Math.Abs(g.Station0 - f.Station1) <= 0.05 Then Return True
            End If
        Next
        Return False
    End Function

    ''' <summary>
    ''' 原法向侧边是否已经与地形相交（即这一侧原有的坡口已经交到地）。
    ''' 已交地的侧边不再侧向延伸，只给真正断开的开放侧边补延伸。
    ''' </summary>
    Private Function SideHasTerrainContact(f As DesignFace, atStart As Boolean) As Boolean
        If f Is Nothing OrElse _model Is Nothing OrElse f.Vb Is Nothing Then Return False
        Dim tb As Double = If(atStart, f.T0, f.T1)
        Dim prevDiff As Double = Double.NaN
        For Each v As Double In ProfileSampleVs(f)
            Dim p As Point3d = FacePt(f, tb, v)
            Dim g As Double? = _model.ElevateAtD(p.X, p.Y, False)
            If Not g.HasValue OrElse Double.IsNaN(g.Value) Then
                prevDiff = Double.NaN
                Continue For
            End If
            Dim diff As Double = g.Value - p.Z
            If Math.Abs(diff) <= 1.0E-4 Then Return True
            If Not Double.IsNaN(prevDiff) AndAlso
               ((prevDiff <= 0.0 AndAlso diff >= 0.0) OrElse (prevDiff >= 0.0 AndAlso diff <= 0.0)) Then Return True
            prevDiff = diff
        Next
        Return False
    End Function

    ''' <summary>坡型带折点 + 带内 0.5m 采样，作为侧边/侧向接触检查的偏距序列。</summary>
    Private Shared Function ProfileSampleVs(f As DesignFace) As List(Of Double)
        Dim vs As New List(Of Double)()
        If f Is Nothing OrElse f.Vb Is Nothing Then Return vs
        For i As Integer = 0 To f.Vb.Length - 1
            Dim va As Double = f.Vb(i)
            vs.Add(va)
            If i < f.Vb.Length - 1 Then
                Dim vb As Double = f.Vb(i + 1)
                Dim v As Double = va + 0.5
                Do While v < vb - 1.0E-6
                    vs.Add(v)
                    v += 0.5
                Loop
            End If
        Next
        Return vs
    End Function

    ''' <summary>侧向延展距离：在断面若干控制偏距上沿纵线切向找设计面与地形的第一处交地，取最远值。</summary>
    Private Function SideExtentDistance(f As DesignFace, atStart As Boolean) As Double
        If f Is Nothing OrElse _model Is Nothing Then Return 0.0
        Dim dir As Double = If(atStart, -1.0, 1.0)
        Dim tb As Double = If(atStart, f.T0, f.T1)
        ' 侧向延伸必须把末级坡带也算进去；接触判定与延伸距离共用 0.5m 加密的带内采样。
        Dim vs As List(Of Double) = ProfileSampleVs(f)
        If vs.Count = 0 Then Return 0.0
        Dim maxCross As Double = 0.0
        Dim anyCross As Boolean = False
        For Each v As Double In vs
            Dim t As Double = tb
            Dim s As Double = 0.0
            Dim prevDiff As Double = Double.NaN
            Do While s <= ADV_SIDE_LIMIT
                Dim p As Point3d = FacePt(f, t, v)
                Dim g As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p.X, p.Y, False))
                If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Exit Do
                Dim diff As Double = g.Value - p.Z
                If Not Double.IsNaN(prevDiff) AndAlso
                   ((prevDiff <= 0.0 AndAlso diff >= 0.0) OrElse (prevDiff >= 0.0 AndAlso diff <= 0.0)) Then
                    Dim den As Double = Math.Abs(prevDiff) + Math.Abs(diff)
                    Dim k As Double = If(den < 1.0E-9, 0.0, Math.Abs(prevDiff) / den)
                    maxCross = Math.Max(maxCross, s - ADV_SIDE_STEP * (1.0 - k))
                    anyCross = True
                    Exit Do
                End If
                prevDiff = diff
                s += ADV_SIDE_STEP
                t = tb + dir * s
            Loop
        Next
        ' 一直探到数模边界仍无任何交地点：该方向不做侧向延伸，保持原法向截面。
        Return If(anyCross, maxCross, 0.0)
    End Function

    ''' <summary>
    ''' 高级放坡侧向延伸长度：从边坡起点/终点沿计算单元轴向，
    ''' 量到 TIN 真实三角网边界。返回 0 表示该方向已经没有可用的数模范围。
    ''' </summary>
    Private Function AdvancedSideBoundaryLength(f As DesignFace, atStart As Boolean) As Double
        If _model Is Nothing OrElse f Is Nothing Then Return 0.0
        Dim px As Double, py As Double, dx As Double, dy As Double
        If atStart Then
            px = f.Px : py = f.Py
            dx = -f.Ux : dy = -f.Uy
        Else
            px = f.Px + f.Ux * f.Len : py = f.Py + f.Uy * f.Len
            dx = f.Ux : dy = f.Uy
        End If
        Dim cap As Double = _model.RayBoundaryCap(px, py, dx, dy, 0.0)
        If Double.IsInfinity(cap) OrElse Double.IsNaN(cap) OrElse cap >= Double.MaxValue / 2.0 Then Return 0.0
        If cap <= 1.0E-6 Then Return 0.0
        Return cap
    End Function
    Private Shared Function TriPlanArea(a As Point3d, b As Point3d, c As Point3d) As Double
        Return 0.5 * Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X))
    End Function

    ''' <summary>高级放坡专用：平面又长又窄的退化三角，会显示成竖向尖刺。</summary>
    Private Shared Function IsPlanSliver(a As Point3d, b As Point3d, c As Point3d) As Boolean
        Dim area As Double = TriPlanArea(a, b, c)
        Dim l1 As Double = Math.Sqrt((b.X - a.X) ^ 2 + (b.Y - a.Y) ^ 2)
        Dim l2 As Double = Math.Sqrt((c.X - a.X) ^ 2 + (c.Y - a.Y) ^ 2)
        Dim l3 As Double = Math.Sqrt((c.X - b.X) ^ 2 + (c.Y - b.Y) ^ 2)
        Dim lmax As Double = Math.Max(l1, Math.Max(l2, l3))
        Return lmax > 0.5 AndAlso area / lmax < 0.02
    End Function

    ''' <summary>把 g 的一档 (t,v) 四边形变换到 f 的参数坐标（先转 XY 再投影到 f）。</summary>
    Private Shared Function BandPolyInFace(g As DesignFace, gv0 As Double, gv1 As Double,
                                           f As DesignFace) As List(Of Double())
        Dim poly As New List(Of Double())()
        Dim gt0 As Double = g.T0 - g.ExtStart
        Dim gt1 As Double = g.T1 + g.ExtEnd
        For Each q As Double() In New Double()() {
            New Double() {gt0, gv0}, New Double() {gt1, gv0},
            New Double() {gt1, gv1}, New Double() {gt0, gv1}}
            Dim x As Double = 0.0, y As Double = 0.0
            PlanXY(g, q(0), q(1), x, y)
            Dim tf As Double = 0.0, vf As Double = 0.0
            PlanParamOf(f, x, y, tf, vf)
            poly.Add(New Double() {tf, vf})
        Next
        Return poly
    End Function

    Private Shared Function PolyBoxOverlap(poly As List(Of Double()), t0 As Double, t1 As Double,
                                           v0 As Double, v1 As Double) As Boolean
        Dim minT As Double = Double.MaxValue, maxT As Double = Double.MinValue
        Dim minV As Double = Double.MaxValue, maxV As Double = Double.MinValue
        For Each p As Double() In poly
            minT = Math.Min(minT, p(0)) : maxT = Math.Max(maxT, p(0))
            minV = Math.Min(minV, p(1)) : maxV = Math.Max(maxV, p(1))
        Next
        Return Not (maxT < t0 - 1.0E-6 OrElse minT > t1 + 1.0E-6 OrElse maxV < v0 - 1.0E-6 OrElse minV > v1 + 1.0E-6)
    End Function

    ''' <summary>由三个 (t,v,z) 点拟合平面 z = A*t + B*v + C；参数域共线时失败。</summary>
    Private Shared Function FitPlane3(p0 As Double(), p1 As Double(), p2 As Double(),
                                      ByRef A As Double, ByRef B As Double, ByRef C As Double) As Boolean
        Dim dt1 As Double = p1(0) - p0(0), dv1 As Double = p1(1) - p0(1), dz1 As Double = p1(2) - p0(2)
        Dim dt2 As Double = p2(0) - p0(0), dv2 As Double = p2(1) - p0(1), dz2 As Double = p2(2) - p0(2)
        Dim den As Double = dt1 * dv2 - dt2 * dv1
        If Math.Abs(den) < 1.0E-12 Then Return False
        A = (dz1 * dv2 - dz2 * dv1) / den
        B = (dt1 * dz2 - dt2 * dz1) / den
        C = p0(2) - A * p0(0) - B * p0(1)
        Return True
    End Function

    ''' <summary>
    ''' 在 f 的 (t,v) 参数里求「f 的面片平面 − g 的面片平面」的线性差值：A*t + B*v + C。
    ''' 平面直接用面片三个顶点拟合（与网格三角形同一张平面）：斜角端边会让带片成为扭曲四边形，
    ''' 拿整带两端三点拟合会偏几十厘米，两张面在凹角交线上的高程对不上，坡口线在接缝处断开。
    ''' </summary>
    Private Function AdvancedDiffCoeffs(f As DesignFace, g As DesignFace,
                                        pf As BandPiece, pg As BandPiece,
                                        ByRef A As Double, ByRef B As Double, ByRef C As Double) As Boolean
        If pf Is Nothing OrElse pg Is Nothing OrElse pf.Pts Is Nothing OrElse pg.Pts Is Nothing Then Return False
        If pf.Pts.Count < 3 OrElse pg.Pts.Count < 3 Then Return False
        Dim fA As Double = 0.0, fB As Double = 0.0, fC As Double = 0.0
        Dim gA As Double = 0.0, gB As Double = 0.0, gC As Double = 0.0
        Dim fp As Double()() = New Double(2)() {}
        Dim gp As Double()() = New Double(2)() {}
        Dim dp As Double()() = New Double(2)() {}
        For i As Integer = 0 To 2
            Dim tf As Double = pf.Pts(i)(0), vf As Double = pf.Pts(i)(1)
            Dim tg As Double = pg.Pts(i)(0), vg As Double = pg.Pts(i)(1)
            fp(i) = New Double() {tf, vf, FaceZAt(f, tf, vf)}
            gp(i) = New Double() {tg, vg, FaceZAt(g, tg, vg)}
        Next
        If Not FitPlane3(fp(0), fp(1), fp(2), fA, fB, fC) Then Return False
        If Not FitPlane3(gp(0), gp(1), gp(2), gA, gB, gC) Then Return False
        For i As Integer = 0 To 2
            Dim tf As Double = pf.Pts(i)(0), vf As Double = pf.Pts(i)(1)
            Dim x As Double = 0.0, y As Double = 0.0
            PlanXY(f, tf, vf, x, y)
            Dim tg As Double = 0.0, vg As Double = 0.0
            PlanParamOf(g, x, y, tg, vg)
            Dim diff As Double = (fA * tf + fB * vf + fC) - (gA * tg + gB * vg + gC)
            dp(i) = New Double() {tf, vf, diff}
        Next
        Return FitPlane3(dp(0), dp(1), dp(2), A, B, C)
    End Function

    Private Shared Function PolyIntersect(poly As List(Of Double()), clip As List(Of Double())) As List(Of List(Of Double()))
        Return PolyBoolean(poly, New List(Of List(Of Double())) From {clip}, ClipType.Intersection)
    End Function

    Private Shared Function PolyDifference(poly As List(Of Double()), clips As List(Of List(Of Double()))) As List(Of List(Of Double()))
        Return PolyBoolean(poly, clips, ClipType.Difference)
    End Function

    ''' <summary>
    ''' 凸三角减去凸挖除区后可能变成带洞或凹多边形；
    ''' 直接耳切会漏面（大面积缺面），这里用 Clipper 的带洞三角化结果，保证覆盖完整。
    ''' </summary>
    Private Shared Function PolyDifferenceTriangles(poly As List(Of Double()), clips As List(Of List(Of Double()))) As List(Of List(Of Double()))
        Dim res As New List(Of List(Of Double()))()
        If poly Is Nothing OrElse poly.Count < 3 Then Return res
        Try
            Dim subj As New PathsD()
            subj.Add(ToPathD(poly))
            Dim cl As New PathsD()
            If clips IsNot Nothing Then
                For Each c As List(Of Double()) In clips
                    If c IsNot Nothing AndAlso c.Count >= 3 Then cl.Add(ToPathD(c))
                Next
            End If
            Dim clp As New ClipperD(4)
            clp.AddSubject(subj)
            If cl.Count > 0 Then clp.AddClip(cl)
            Dim out As New PathsD()
            clp.Execute(ClipType.Difference, FillRule.NonZero, out)
            If out.Count = 0 Then Return res
            Dim sol As PathsD = Nothing
            Clipper.Triangulate(out, 4, sol, False)
            If sol IsNot Nothing AndAlso sol.Count > 0 Then
                For Each p As PathD In sol
                    If p IsNot Nothing AndAlso p.Count >= 3 Then
                        Dim tri As New List(Of Double())()
                        For Each pt As PointD In p : tri.Add(New Double() {pt.x, pt.y}) : Next
                        If tri.Count = 3 Then
                            res.Add(tri)
                        Else
                            res.AddRange(TriangulatePlanPoly(tri))
                        End If
                    End If
                Next
                Return res
            End If
            ' 万一 Clipper 三角化失败，退回逐路径耳切，至少保留外轮廓。
            For Each p As PathD In out
                Dim q As New List(Of Double())()
                For Each pt As PointD In p : q.Add(New Double() {pt.x, pt.y}) : Next
                q = CleanPoly(q)
                If q.Count >= 3 Then res.AddRange(TriangulatePlanPoly(q))
            Next
        Catch
        End Try
        Return res
    End Function

    Private Shared Function PolyBoolean(poly As List(Of Double()), clips As List(Of List(Of Double())),
                                        typ As ClipType) As List(Of List(Of Double()))
        Dim res As New List(Of List(Of Double()))()
        If poly Is Nothing OrElse poly.Count < 3 Then Return res
        Try
            Dim subj As New PathsD()
            subj.Add(ToPathD(poly))
            Dim cl As New PathsD()
            If clips IsNot Nothing Then
                For Each c As List(Of Double()) In clips
                    If c IsNot Nothing AndAlso c.Count >= 3 Then cl.Add(ToPathD(c))
                Next
            End If
            Dim clipper As New ClipperD(4)
            clipper.AddSubject(subj)
            If cl.Count > 0 Then clipper.AddClip(cl)
            Dim out As New PathsD()
            clipper.Execute(typ, FillRule.NonZero, out)
            For Each p As PathD In out
                Dim q As New List(Of Double())()
                For Each pt As PointD In p : q.Add(New Double() {pt.x, pt.y}) : Next
                q = CleanPoly(q)
                If q.Count >= 3 Then res.Add(q)
            Next
        Catch
        End Try
        Return res
    End Function

    Private Shared Function ToPathD(poly As List(Of Double())) As PathD
        Dim p As New PathD()
        For Each q As Double() In poly
            p.Add(New PointD(q(0), q(1)))
        Next
        Return p
    End Function

    ''' <summary>耳切三角化：把包络裁剪后的场地/边坡带域拆成三角带片，保证后续凸多边形裁剪可用。</summary>
    Private Shared Function TriangulatePlanPoly(poly As List(Of Double())) As List(Of List(Of Double()))
        Dim res As New List(Of List(Of Double()))()
        Dim p As List(Of Double()) = CleanPoly(poly)
        If p Is Nothing OrElse p.Count < 3 Then Return res
        Dim area As Double = 0.0
        For i As Integer = 0 To p.Count - 1
            Dim a As Double() = p(i), b As Double() = p((i + 1) Mod p.Count)
            area += a(0) * b(1) - b(0) * a(1)
        Next
        If area < 0.0 Then p.Reverse()
        Dim guard As Integer = p.Count * p.Count + 10
        While p.Count > 3 AndAlso guard > 0
            guard -= 1
            Dim cut As Boolean = False
            For i As Integer = 0 To p.Count - 1
                Dim a As Double() = p((i - 1 + p.Count) Mod p.Count), b As Double() = p(i), c As Double() = p((i + 1) Mod p.Count)
                If Cross2(a, b, c) <= 1.0E-12 Then Continue For
                Dim inside As Boolean = False
                For j As Integer = 0 To p.Count - 1
                    If j = (i - 1 + p.Count) Mod p.Count OrElse j = i OrElse j = (i + 1) Mod p.Count Then Continue For
                    If PointInTri2(p(j)(0), p(j)(1), a, b, c) Then inside = True : Exit For
                Next
                If inside Then Continue For
                res.Add(New List(Of Double()) From {a, b, c})
                p.RemoveAt(i)
                cut = True : Exit For
            Next
            If Not cut Then Exit While
        End While
        If p.Count = 3 Then res.Add(p)
        Return res
    End Function

    Private Shared Function Cross2(a As Double(), b As Double(), c As Double()) As Double
        Return (b(0) - a(0)) * (c(1) - a(1)) - (b(1) - a(1)) * (c(0) - a(0))
    End Function

    Private Shared Function PointInTri2(x As Double, y As Double, a As Double(), b As Double(), c As Double()) As Boolean
        Dim o1 As Double = (b(0) - a(0)) * (y - a(1)) - (b(1) - a(1)) * (x - a(0))
        Dim o2 As Double = (c(0) - b(0)) * (y - b(1)) - (c(1) - b(1)) * (x - b(0))
        Dim o3 As Double = (a(0) - c(0)) * (y - c(1)) - (a(1) - c(1)) * (x - c(0))
        Dim neg As Boolean = o1 < -1.0E-10 OrElse o2 < -1.0E-10 OrElse o3 < -1.0E-10
        Dim pos As Boolean = o1 > 1.0E-10 OrElse o2 > 1.0E-10 OrElse o3 > 1.0E-10
        Return Not (neg AndAlso pos)
    End Function

    ''' <summary>面片落图：四边形按四点写 3DFACE（共面已验证），三角面第四点取第三点；带面属性 XData。</summary>
    Private Sub DrawDsnPatches(ed As Editor, db As Database, patches As List(Of Patch3),
                               faces As List(Of DesignFace), layerName As String,
                               Optional showFaces As Boolean = True)
        Dim n As Integer = 0, nTri As Integer = 0
        If String.IsNullOrEmpty(layerName) Then layerName = DSN_FACE3D_LAYER
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, layerName, CUT_ACI)
        ' 与放坡 / BSFCX 同一显示口径：放坡自动成面隐藏面层，显式生成（BSFCX）显示面层
            DirectCast(tr.GetObject(lid, OpenMode.ForWrite), LayerTableRecord).IsOff = Not showFaces
            ClearToeLayer(tr, btr, lid)
            XDataHelper.EnsureRegApp(db, tr, CUT_XDATA_APP)
            For Each q As Patch3 In patches
                Dim p3 As Point3d = If(q.Quad, q.P3, q.P2)
                Dim f As New Face(q.P0, q.P1, q.P2, p3, True, True, True, True)
                f.LayerId = lid : f.ColorIndex = 2 + (q.Strip Mod 6)
                btr.AppendEntity(f)
                tr.AddNewlyCreatedDBObject(f, True)
                n += 1
                If Not q.Quad Then nTri += 1
                Dim src As DesignFace = If(q.Strip >= 0 AndAlso q.Strip < faces.Count, faces(q.Strip), Nothing)
                TagDesignPatch(f, n, q, If(src IsNot Nothing, src.Tag, ""), src)
            Next
            tr.Commit()
        End Using
        If Not _dsnSilent Then
            ed.WriteMessage(vbLf & prefix_name & "设计面已落图：" & n & " 个 3DFACE（四边形 " & (n - nTri) & "、三角形 " & nTri &
                            "，图层 " & layerName & If(showFaces, "（面层已显示）", "（面层已隐藏，显示请运行 BSFCX）") &
                            "；已写 XData " & CUT_XDATA_APP & "，BSINF 可查；3DORBIT 查看）")
        End If
    End Sub

    ''' <summary>
    ''' 面片属性与 BSFCX/放坡同口径：程序名 CUT_XDATA_APP，字段依次
    ''' 对象类型 / 编号 / 边坡编号 / 级别 / 部位 / 挖填 / 边坡类型 / 空间面积 / 投影面积 / 边坡名称。
    ''' 边坡编号/类型/名称按面桩号归入 dt_slope_group；级别/部位按坡型带（偶=坡面、奇=马道、末带=末级外延）。
    ''' </summary>
    Private Shared Sub TagDesignPatch(f As Face, no As Integer, q As Patch3, unitTag As String, src As DesignFace)
        Dim a3 As Double = TriAreaP(q.P0, q.P1, q.P2), a2 As Double = AreaPlanP(q.P0, q.P1, q.P2)
        If q.Quad Then
            a3 += TriAreaP(q.P0, q.P2, q.P3)
            a2 += AreaPlanP(q.P0, q.P2, q.P3)
        End If
        Dim level As Integer = 1, part As String = "坡面"
        Dim grpNo As Integer = 0, grpType As String = "", grpName As String = unitTag
        If src IsNot Nothing Then
            DsnLevelPart(src, q.Band, level, part)
            grpNo = src.GroupNo : grpType = src.GroupType
            If src.GroupName <> "" Then grpName = src.GroupName
        End If
        XDataHelper.Write(f, CUT_XDATA_APP, New TypedValue() {
            New TypedValue(DxfCode.ExtendedDataAsciiString, OT_FACE),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(no)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(grpNo)),
            New TypedValue(DxfCode.ExtendedDataInteger16, CShort(level)),
            New TypedValue(DxfCode.ExtendedDataAsciiString, part),
            New TypedValue(DxfCode.ExtendedDataAsciiString, If(q.Cut, "挖方", "填方")),
            New TypedValue(DxfCode.ExtendedDataAsciiString, grpType),
            New TypedValue(DxfCode.ExtendedDataReal, a3),
            New TypedValue(DxfCode.ExtendedDataReal, a2),
            New TypedValue(DxfCode.ExtendedDataAsciiString, grpName)})
    End Sub

    ''' <summary>坡型带 → XData 的级别与部位：偶带=坡面第(带/2+1)级，奇带=马道第((带+1)/2)级，末带=末级外延。</summary>
    Private Shared Sub DsnLevelPart(src As DesignFace, band As Integer, ByRef level As Integer, ByRef part As String)
        level = 1 : part = "坡面"
        If src Is Nothing Then Return
        If src.IsField Then
            level = 1 : part = "场平"
            Return
        End If
        If src.Vb Is Nothing OrElse src.Vb.Length < 4 Then Return
        Dim offset As Integer = If(src.HasStartExt, 1, 0)
        Dim nLv As Integer = Math.Max(1, (src.Vb.Length - 2 - offset) \ 2)
        If band < 0 Then Return
        If band < offset Then
            level = 1 : part = "场平"       ' 起点水平延伸带 = 场平工程面（走坡面面积统计，不算马道）
        ElseIf band - offset >= 2 * nLv Then
            level = nLv                       ' 末级外延：算作末级坡面
        ElseIf (band - offset) Mod 2 = 1 Then
            level = (band - offset + 1) \ 2 : part = "马道"
        Else
            level = (band - offset) \ 2 + 1
        End If
    End Sub

    ''' <summary>三点 XY 投影面积。</summary>
    Private Shared Function AreaPlanP(a As Point3d, b As Point3d, c As Point3d) As Double
        Return 0.5 * Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X))
    End Function
    ''' <summary>三角网格的空间面积合计(m²)。</summary>
    Private Shared Function AreaOf(mesh As List(Of Tri3)) As Double
        Dim s As Double = 0.0
        For Each t As Tri3 In mesh
            s += TriAreaP(t.A, t.B, t.C)
        Next
        Return s
    End Function

    ''' <summary>清本图层后逐条落坡口线，并汇报线数、点数与总长。</summary>
    Private Sub DrawDsnPolylines(ed As Editor, db As Database, lines As List(Of List(Of Point3d)),
                                 Optional groups As List(Of SlopeGroup) = Nothing)
        Dim ptCnt As Integer = 0, len As Double = 0.0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lid As ObjectId = TextHelper.EnsureLayer(db, tr, DsnToeLayer(), CUT_ACI)
            ClearToeLayer(tr, btr, lid)
            XDataHelper.EnsureRegApp(db, tr, CUT_XDATA_APP)
            Dim segNo As Integer = 0
            Dim lineIdx As Integer = 0
            For Each ln As List(Of Point3d) In lines
                segNo += 1
                Dim mid As Point3d = ln(ln.Count \ 2)
                Dim g As SlopeGroup = Nothing
                If groups IsNot Nothing AndAlso lineIdx < groups.Count Then g = groups(lineIdx)
                If g Is Nothing Then g = DsnGroupAtPoint(mid.X, mid.Y)
                lineIdx += 1
                Dim isFill As Boolean = (g IsNot Nothing AndAlso g.Type = "填方")
                Dim aci As Short = If(isFill, FILL_ACI, CUT_ACI)
                Dim ent As Entity = AddPlanPolyline(tr, btr, lid, ToeFlat(ln), aci, ToeZs(ln), 0.0)
                ' 与 ⑥ 放坡同一条属性口径：BSSEC 只认带「对象类型=坡口线」的线
                If TypeOf ent Is Polyline3d Then TagToeLine(CType(ent, Polyline3d), g, segNo)
                ptCnt += ln.Count
                For i As Integer = 0 To ln.Count - 2
                    len += ln(i).DistanceTo(ln(i + 1))
                Next
            Next
            tr.Commit()
        End Using
        If Not _dsnSilent Then
            ed.WriteMessage(vbLf & prefix_name & "设计面求交坡口线完成（凸角" & If(_toeMiter, "斜角", "圆角") & "）：" &
                            lines.Count & " 条线、" & ptCnt & " 个点，总长 " & len.ToString("F2") &
                            " m（图层 " & DsnToeLayer() & "，已写 XData " & CUT_XDATA_APP & "/坡口线，BSSEC 可直接剖）")
        End If
    End Sub



    ''' <summary>三角形空间面积（叉积模的一半）与 XY 投影面积。</summary>
    Private Shared Function Area3d(t As Tri3) As Double
        Dim ux As Double = t.B.X - t.A.X, uy As Double = t.B.Y - t.A.Y, uz As Double = t.B.Z - t.A.Z
        Dim vx As Double = t.C.X - t.A.X, vy As Double = t.C.Y - t.A.Y, vz As Double = t.C.Z - t.A.Z
        Dim cx As Double = uy * vz - uz * vy, cy As Double = uz * vx - ux * vz, cz As Double = ux * vy - uy * vx
        Return 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz)
    End Function

    Private Shared Function AreaPlan(t As Tri3) As Double
        Return 0.5 * Math.Abs((t.B.X - t.A.X) * (t.C.Y - t.A.Y) - (t.B.Y - t.A.Y) * (t.C.X - t.A.X))
    End Function



    ' ===== 诊断数据落盘 =====




    ' ===== 真实设计曲面：真平面逐带 + 转角包络裁出真实棱线 + 按地形坡口线裁剪 =====
    '
    ' 旧复合面的做法：斜角/凹点转角取“角平分截面”，每张面在截面处截断。凸点斜角要延长、凹点要互裁，
    ' 而且纵坡不为零时角平分截面上的点不一定同时落在两张真平面上，转角棱线出现错台/缝隙。
    ' 这里的做法：
    '   ① 每张棱柱面每一坡型带都是一张真平面 z = Pz + Grade·t + sgn·EdgeZ(v)；
    '   ② 转角处把两张相邻面（同侧、同挖填）按真平面求交（挖取低/填取高），半平面裁剪得到棱线，
    '      凸点与凹点统一处理；斜角凸点先把面沿轴向外延（足够覆盖偏移最大的等级），凹点原域已重叠；
    '   ③ 圆角凸点仍由“以凸点为锥顶、坡型为母线”的锥面填楔口，与两侧棱柱面在法向截面接边；
    '   ④ 求交网格与面片同源：先得到真实曲面（平面带＋锥面三角），再用它 × 地形 TIN 求交得坡口线，
    '      最后用坡口线（按所属面参数化为偏距上界）裁掉坡口以外的坡面，输出 3DFACE。
    ' =====

    ''' <summary>偏距上界折线化容差(m)：坡口折线按此弦高容差抽稀，边界偏差不超过它。</summary>
    Private Const DSN_TRIM_SAG As Double = 0.02

    ''' <summary>斜角凸点延长的 miter 上限（以最大偏距的倍数计），避免极小夹角时外延无限大。</summary>
    Private Const DSN_MITER_LIMIT As Double = 10.0

    ''' <summary>一张棱柱面的一条坡型带（面片参数域内的凸多边形，坐标为 (轴向 t, 偏距 v)）。</summary>
    Private Class BandPiece
        Public Face As DesignFace
        Public Band As Integer
        Public Pts As List(Of Double())
    End Class




    ''' <summary>斜角凸点在转角外需要的轴向外延量：vMax·tan(转角/2)，近 180° 反向按上限截断。</summary>
    Private Shared Function MiterExtent(segs As List(Of Point3d()), lens As List(Of Double),
                                        corner As Integer, side As Integer, vMax As Double) As Double
        Dim u1 As Double() = SegDir(segs(corner - 1), lens(corner - 1))
        Dim u2 As Double() = SegDir(segs(corner), lens(corner))
        Dim dot As Double = u1(0) * u2(0) + u1(1) * u2(1)
        If dot > 1.0 Then dot = 1.0
        If dot < -1.0 Then dot = -1.0
        Dim delta As Double = Math.Acos(dot)
        If delta < 1.0E-4 Then Return 0.0
        Dim tn As Double = Math.Tan(delta / 2.0)
        If tn > DSN_MITER_LIMIT Then tn = DSN_MITER_LIMIT
        Return vMax * tn + 0.5
    End Function

    ''' <summary>半平面裁剪凸多边形：keepLE=True 保留 a*t+b*v+c≤0 一侧，否则保留 ≥0 一侧。</summary>
    Private Shared Function ClipHalfPlane(poly As List(Of Double()), a As Double, b As Double, c As Double,
                                          keepLE As Boolean) As List(Of Double())
        Dim res As New List(Of Double())()
        If poly Is Nothing OrElse poly.Count < 3 Then Return res
        Dim n As Integer = poly.Count
        For i As Integer = 0 To n - 1
            Dim p As Double() = poly(i), q As Double() = poly((i + 1) Mod n)
            Dim hp As Double = a * p(0) + b * p(1) + c
            Dim hq As Double = a * q(0) + b * q(1) + c
            Dim inp As Boolean = If(keepLE, hp <= 1.0E-12, hp >= -1.0E-12)
            Dim inq As Boolean = If(keepLE, hq <= 1.0E-12, hq >= -1.0E-12)
            If inp Then res.Add(New Double() {p(0), p(1)})
            If inp <> inq Then
                Dim den As Double = hp - hq
                If Math.Abs(den) > 1.0E-18 Then
                    Dim w As Double = hp / den
                    res.Add(New Double() {p(0) + (q(0) - p(0)) * w, p(1) + (q(1) - p(1)) * w})
                End If
            End If
        Next
        Return CleanPoly(res)
    End Function

    ''' <summary>清掉重复点、退化为点/线的多边形；保留顺序与凸性。</summary>
    Private Shared Function CleanPoly(poly As List(Of Double())) As List(Of Double())
        Dim res As New List(Of Double())()
        If poly Is Nothing Then Return res
        For Each p As Double() In poly
            If res.Count = 0 OrElse Math.Abs(p(0) - res(res.Count - 1)(0)) > 1.0E-9 OrElse
               Math.Abs(p(1) - res(res.Count - 1)(1)) > 1.0E-9 Then
                res.Add(p)
            End If
        Next
        While res.Count > 1 AndAlso Math.Abs(res(0)(0) - res(res.Count - 1)(0)) <= 1.0E-9 AndAlso
              Math.Abs(res(0)(1) - res(res.Count - 1)(1)) <= 1.0E-9
            res.RemoveAt(res.Count - 1)
        End While
        If res.Count < 3 Then res.Clear() : Return res
        Dim area As Double = 0.0
        For i As Integer = 0 To res.Count - 1
            Dim p As Double() = res(i), q As Double() = res((i + 1) Mod res.Count)
            area += p(0) * q(1) - p(1) * q(0)
        Next
        ' 两倍有向面积
        If Math.Abs(area) < 2.0E-8 Then res.Clear()
        Return res
    End Function

    ''' <summary>
    ''' 逐面逐带建“真实平面片”：先给每个坡型带一个矩形参数域（轴向 t∈[-ExtStart, Len+ExtEnd]），
    ''' 再对每个相邻同侧同性质的面，按对方的坡型分带逐个比较两张真平面（挖取低／填取高），
    ''' 把本带裁到“自己是包络”的一侧。带域被对方偏距分带切开的部分分别裁剪，保证跨带也正确。
    ''' </summary>
    ''' <summary>把 g 的带域多边形（g 的 (t,v) 域）映射到 f 的 (t,v) 域。</summary>
    Private Shared Function PiecePolyInFace(pg As BandPiece, f As DesignFace) As List(Of Double())
        Dim poly As New List(Of Double())()
        If pg Is Nothing OrElse pg.Pts Is Nothing Then Return poly
        For Each q As Double() In pg.Pts
            Dim x As Double = 0.0, y As Double = 0.0
            PlanXY(pg.Face, q(0), q(1), x, y)
            Dim tf As Double = 0.0, vf As Double = 0.0
            PlanParamOf(f, x, y, tf, vf)
            poly.Add(New Double() {tf, vf})
        Next
        Return poly
    End Function

    ''' <summary>
    ''' 凹点两侧各按自己的完整 t 域放坡，重叠部分按两张真平面逐带比较（挖取低／填取高），
    ''' 裁到「自己是包络」的一侧。裁剪只在对方面真实覆盖的范围内生效，
    ''' 对方被自己端边裁掉后本面继续延伸，凹角外侧不再露地形。
    ''' </summary>
    Private Sub ClipConcaveSeams(faces As List(Of DesignFace), pieces As List(Of BandPiece))
        Dim pairs As New List(Of DesignFace())()
        For Each f As DesignFace In faces
            Dim g As DesignFace = ConcavePeer(f, faces, False)
            If g IsNot Nothing Then pairs.Add(New DesignFace() {f, g})
        Next
        If pairs.Count = 0 Then Return
        ' 带片按网格同一套扇形拆成三角形再互裁：用三角形自身的平面比较高低，
        ' 斜角端边造成的扭曲带片不再被近似成整带平面，两张面在凹角交线上的高程严格一致。
        Dim tris As New List(Of BandPiece)()
        For Each p As BandPiece In pieces
            If p.Pts Is Nothing OrElse p.Pts.Count < 3 Then Continue For
            For k As Integer = 1 To p.Pts.Count - 2
                tris.Add(New BandPiece() With {.Face = p.Face, .Band = p.Band,
                                               .Pts = New List(Of Double()) From {p.Pts(0), p.Pts(k), p.Pts(k + 1)}})
            Next
        Next
        pieces.Clear()
        pieces.AddRange(tris)
        Dim byFace As New Dictionary(Of Integer, List(Of BandPiece))()
        For Each p As BandPiece In pieces
            Dim lst As List(Of BandPiece) = Nothing
            If Not byFace.TryGetValue(p.Face.Id, lst) Then
                lst = New List(Of BandPiece)() : byFace(p.Face.Id) = lst
            End If
            lst.Add(p)
        Next
        For Each pr As DesignFace() In pairs
            For Each k As Integer In New Integer() {0, 1}
                Dim f As DesignFace = pr(k), g As DesignFace = pr(1 - k)
                Dim fPieces As List(Of BandPiece) = Nothing, gPieces As List(Of BandPiece) = Nothing
                If Not byFace.TryGetValue(f.Id, fPieces) Then Continue For
                If Not byFace.TryGetValue(g.Id, gPieces) Then Continue For
                Dim kept As New List(Of BandPiece)()
                For Each pf As BandPiece In fPieces
                    Dim clips As New List(Of List(Of Double()))()
                    For Each pg As BandPiece In gPieces
                        Dim a As Double = 0.0, b As Double = 0.0, c As Double = 0.0
                        If Not AdvancedDiffCoeffs(f, g, pf, pg, a, b, c) Then Continue For
                        Dim poly As List(Of Double()) = PiecePolyInFace(pg, f)
                        If poly.Count < 3 Then Continue For
                        ' 挖方取低、填方取高：对方更优的一侧从本带域里让出去。
                        Dim cut As List(Of Double()) = ClipHalfPlane(poly, a, b, c, Not f.IsCut)
                        If cut.Count >= 3 Then clips.Add(cut)
                    Next
                    If clips.Count = 0 Then
                        kept.Add(pf) : Continue For
                    End If
                    For Each tri As List(Of Double()) In PolyDifferenceTriangles(pf.Pts, clips)
                        If tri IsNot Nothing AndAlso tri.Count >= 3 Then
                            kept.Add(New BandPiece() With {.Face = f, .Band = pf.Band, .Pts = tri})
                            _concaveClipCount += 1
                        End If
                    Next
                Next
                byFace(f.Id) = kept
            Next
        Next
        pieces.Clear()
        For Each kv As KeyValuePair(Of Integer, List(Of BandPiece)) In byFace
            pieces.AddRange(kv.Value)
        Next
    End Sub

    Private Function BuildPlanarPieces(faces As List(Of DesignFace)) As List(Of BandPiece)
        ' 普通放坡与高级放坡共用同一套设计曲面生成算法。
        Dim psw As System.Diagnostics.Stopwatch = System.Diagnostics.Stopwatch.StartNew()
        Dim pieces As List(Of BandPiece) = BuildBasePlanarPieces(faces)
        Dim tBase As Long = psw.ElapsedMilliseconds
        ClipConcaveSeams(faces, pieces)
        _advPieceTiming = "基片 " & tBase & "、凹缝 " & (psw.ElapsedMilliseconds - tBase)
        Return pieces
    End Function

    ''' <summary>原放坡平面片：内部凸点/凹点由 EndCross 的角平分截面和圆角锥面处理。</summary>
    Private Function BuildBasePlanarPieces(faces As List(Of DesignFace)) As List(Of BandPiece)
        Dim res As New List(Of BandPiece)()
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            ' 两端截面与旧复合面完全同源：转角取角平分截面（圆角凸点取法向截面，由锥面填楔口）。
            ' 截面射线在 (t,v) 参数域里是一条直线 t = t0 + alpha·v，坡型带因此是梯形/平行四边形，
            ' 直接作为面片域，不再用固定长度外延再互裁（固定外延会在凸点 v≈0 处多出本不属于本段的坡面）。
            Dim wS As Double() = Nothing, wE As Double() = Nothing
            Dim cS As Point3d = EndCross(f, faces, True, wS)
            Dim cE As Point3d = EndCross(f, faces, False, wE)
            Dim nxs As Double = f.Nx * f.Side, nys As Double = f.Ny * f.Side
            Dim cosS As Double = nxs * wS(0) + nys * wS(1)
            If Math.Abs(cosS) < 0.2 Then cosS = If(cosS < 0.0, -0.2, 0.2)
            Dim cosE As Double = nxs * wE(0) + nys * wE(1)
            If Math.Abs(cosE) < 0.2 Then cosE = If(cosE < 0.0, -0.2, 0.2)
            Dim ts0 As Double = (cS.X - f.Px) * f.Ux + (cS.Y - f.Py) * f.Uy
            Dim te0 As Double = (cE.X - f.Px) * f.Ux + (cE.Y - f.Py) * f.Uy
            Dim alS As Double = (wS(0) * f.Ux + wS(1) * f.Uy) / cosS
            Dim alE As Double = (wE(0) * f.Ux + wE(1) * f.Uy) / cosE
            ' 凹点处两侧各按自己的完整 t 域放坡（端边取本面法向，不做角平分截断），
            ' 重叠部分交给 ClipConcaveSeams 按两张真平面互裁；角平分截断在宽坡面时会把带域翻转。
            If ConcavePeer(f, faces, True) IsNot Nothing Then alS = 0.0
            If ConcavePeer(f, faces, False) IsNot Nothing Then alE = 0.0
            ' 两端截面的平面坐标仍按角平分截面域，高程按两截面之间直纹插值：
            ' 这样相邻面在同一截面上高程严格相等，纵坡不同也不会在转角处断坡口线或跳马道。
            f.RuledReady = True
            f.RuledTS0 = ts0 : f.RuledTE0 = te0 : f.RuledAlS = alS : f.RuledAlE = alE
            f.RuledCSZ = cS.Z : f.RuledCEZ = cE.Z
            For j As Integer = 0 To f.Vb.Length - 2
                Dim v0 As Double = f.Vb(j), v1 As Double = f.Vb(j + 1)
                If v1 - v0 < 1.0E-6 Then Continue For
                ' 高级放坡：逐级侧向延伸只改对应坡型带的端部 t，不动整张面的角部截面；
                ' 内部凸/凹点仍完全由 EndCross 的斜角/圆弧截面处理。
            ' 高级侧向延伸按偏距断点连续：相邻两带在共用断点取同一个延伸距离，
            ' 否则按带各自取最大值会在共边处形成错缝/扇形交叉。
            Dim extS0 As Double = 0.0, extS1 As Double = 0.0
            Dim extE0 As Double = 0.0, extE1 As Double = 0.0
            Dim nb As Integer = f.Vb.Length - 1
            If f.AdvExtStart IsNot Nothing AndAlso f.AdvExtStart.Length >= nb Then
                extS0 = If(j = 0, f.AdvExtStart(0), Math.Max(f.AdvExtStart(j - 1), f.AdvExtStart(j)))
                extS1 = If(j = nb - 1, f.AdvExtStart(j), Math.Max(f.AdvExtStart(j), f.AdvExtStart(j + 1)))
            End If
            If f.AdvExtEnd IsNot Nothing AndAlso f.AdvExtEnd.Length >= nb Then
                extE0 = If(j = 0, f.AdvExtEnd(0), Math.Max(f.AdvExtEnd(j - 1), f.AdvExtEnd(j)))
                extE1 = If(j = nb - 1, f.AdvExtEnd(j), Math.Max(f.AdvExtEnd(j), f.AdvExtEnd(j + 1)))
            End If
            ' 内部端边与高级放坡的延伸量分开成片：带域四边形只有两端截面斜率相同（alS=alE）时才共面，
            ' 被拆成两个三角形后各是一个平面；延伸若直接撑大这张四边形，决定三角形平面的顶点随之改变，
            ' 内部段的设计面高程跟着偏移，坡口线在内部断开、端部又被判成未交地而再延伸。
            Dim s0 As Double = ts0 + alS * v0, s1 As Double = ts0 + alS * v1
            Dim e0 As Double = te0 + alE * v0, e1 As Double = te0 + alE * v1
            ' 凹角谷线越出本面 t 域时两端截面线交叉，带域左右翻转：截到交叉处，整带翻转则不出面。
            ' 翻转带会生成法向朝下的反向面片（预览闪烁破面）、与地形求交算错坡口线，
            ' 裁剪时竖向条带分解交不出两条边而整条丢面（凹角露缝）。
            Dim w0 As Double = e0 - s0, w1 As Double = e1 - s1
            If w0 <= 1.0E-9 AndAlso w1 <= 1.0E-9 Then
                _flipBandCount += 1
                Continue For
            End If
            If w0 <= 1.0E-9 OrElse w1 <= 1.0E-9 Then
                Dim vc As Double = v0 + (v1 - v0) * (w0 / (w0 - w1))
                If w0 > 1.0E-9 Then
                    v1 = vc : s1 = ts0 + alS * v1 : e1 = te0 + alE * v1
                Else
                    v0 = vc : s0 = ts0 + alS * v0 : e0 = te0 + alE * v0
                End If
                _flipBandCount += 1
            End If
            ' 内部片与放坡命令同一张带域，坡口线、面片与 BSRAY 完全同源。
            res.Add(New BandPiece() With {
                .Face = f, .Band = j,
                .Pts = New List(Of Double()) From {
                    New Double() {s0, v0}, New Double() {e0, v0},
                    New Double() {e1, v1}, New Double() {s1, v1}}})
            ' 延伸片贴在内片外面，与内片共用端边，不参与内片的三角形定面。
            If extS0 > 1.0E-9 OrElse extS1 > 1.0E-9 Then
                res.Add(New BandPiece() With {
                    .Face = f, .Band = j,
                    .Pts = New List(Of Double()) From {
                        New Double() {s0 - extS0, v0}, New Double() {s0, v0},
                        New Double() {s1, v1}, New Double() {s1 - extS1, v1}}})
            End If
            If extE0 > 1.0E-9 OrElse extE1 > 1.0E-9 Then
                res.Add(New BandPiece() With {
                    .Face = f, .Band = j,
                    .Pts = New List(Of Double()) From {
                        New Double() {e0, v0}, New Double() {e0 + extE0, v0},
                        New Double() {e1 + extE1, v1}, New Double() {e1, v1}}})
            End If
            Next
        Next
        Return res
    End Function


    ''' <summary>真实设计曲面网格：平面带片三角化 + 圆角凸点锥面三角化（Strip 统一写面号）。</summary>
    Private Function BuildTrueSurface(faces As List(Of DesignFace), ByRef pieces As List(Of BandPiece)) As List(Of Tri3)
        pieces = BuildPlanarPieces(faces)
        Dim mesh As New List(Of Tri3)()
        For Each p As BandPiece In pieces
            Dim poly As List(Of Double()) = p.Pts
            If poly.Count < 3 Then Continue For
            Dim pts As New List(Of Point3d)()
            For Each q As Double() In poly
                pts.Add(FacePt(p.Face, q(0), q(1)))
            Next
            For k As Integer = 1 To pts.Count - 2
                Dim a As Point3d = pts(0), b As Point3d = pts(k), c As Point3d = pts(k + 1)
                If TriAreaP(a, b, c) <= 1.0E-5 Then Continue For
                ' 顶点顺序统一成平面逆时针，与 3dface 的顶点顺序约定一致；
                ' 求交用的是平面方程和质心判定，与绕向无关，这里只统一网格本身的绕向。
                If (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) < 0.0 Then
                    Dim tmp As Point3d = b : b = c : c = tmp
                End If
                AddTri(mesh, a, b, c, p.Face.IsCut, p.Face.Id)
            Next
        Next
        For Each f As DesignFace In faces
            If f.Kind = 1 Then EmitFace(mesh, f)
        Next
        Return mesh
    End Function

    ''' <summary>
    ''' 按坡口线裁剪真实设计面：
    '''   · 棱柱面：以真实坡口线段为边界，逐坡型带在 (t,v) 参数域内做竖向条带分解——每条带取
    '''     带两侧边界（马道线/坡型断点线/截面线）与坡口线之间设计-地面高低有效的区间，
    '''     相邻两条边界线围成四边形，边界收成一点或拓扑变化处成三角形；所有顶点都在边界线上，
    '''     坡口线每个折点都作为断点，Z 形折返/孔洞/尖灭按真实有效侧保留；
    '''   · 圆角锥面：沿用方位角-偏距参数域的坡口上界裁剪。
    ''' </summary>
    Private Function BuildTrimPatchesTrue(faces As List(Of DesignFace), pieces As List(Of BandPiece),
                                          segs As List(Of Point3d()), segFaces As List(Of Integer),
                                          toeChains As List(Of List(Of Point3d))) As List(Of Patch3)
        ' 先用坡口折线的全部点把交线段打断：T 形接点、X 交叉点以及坡口折线上的每个点都成为线段端点，
        ' 后续条带分解时断点表包含它们，不会漏掉坡口线上的点。
        Dim toePts As New List(Of Point3d)()
        If toeChains IsNot Nothing Then
            For Each ln As List(Of Point3d) In toeChains
                For Each p As Point3d In ln : toePts.Add(p) : Next
            Next
        End If
        Dim splitSegs As New List(Of Point3d()), splitFaces As New List(Of Integer)()
        For i As Integer = 0 To segs.Count - 1
            If i >= segFaces.Count Then Exit For
            Dim s As Point3d() = segs(i), a As Point3d = s(0), b As Point3d = s(1)
            Dim cuts As New List(Of Double)() From {0.0, 1.0}
            For Each p As Point3d In toePts
                If p.X < Math.Min(a.X, b.X) - 0.03 OrElse p.X > Math.Max(a.X, b.X) + 0.03 OrElse
                   p.Y < Math.Min(a.Y, b.Y) - 0.03 OrElse p.Y > Math.Max(a.Y, b.Y) + 0.03 Then Continue For
                Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y, dz As Double = b.Z - a.Z
                Dim l2 As Double = dx * dx + dy * dy + dz * dz
                If l2 < 1.0E-14 Then Continue For
                Dim u As Double = ((p.X - a.X) * dx + (p.Y - a.Y) * dy + (p.Z - a.Z) * dz) / l2
                If u <= 1.0E-8 OrElse u >= 1.0 - 1.0E-8 Then Continue For
                Dim q As New Point3d(a.X + dx * u, a.Y + dy * u, a.Z + dz * u)
                If q.DistanceTo(p) <= 0.02 Then cuts.Add(u)
            Next
            cuts.Sort()
            For k As Integer = 0 To cuts.Count - 2
                If cuts(k + 1) - cuts(k) < 1.0E-8 Then Continue For
                Dim u0 As Double = cuts(k), u1 As Double = cuts(k + 1)
                Dim ddx As Double = b.X - a.X, ddy As Double = b.Y - a.Y, ddz As Double = b.Z - a.Z
                Dim p0 As New Point3d(a.X + ddx * u0, a.Y + ddy * u0, a.Z + ddz * u0)
                Dim p1 As New Point3d(a.X + ddx * u1, a.Y + ddy * u1, a.Z + ddz * u1)
                If p0.DistanceTo(p1) < 1.0E-7 Then Continue For
                splitSegs.Add(New Point3d() {p0, p1})
                splitFaces.Add(segFaces(i))
            Next
        Next
        Dim byFace As New Dictionary(Of Integer, List(Of Point3d()))()
        For i As Integer = 0 To splitSegs.Count - 1
            Dim fid As Integer = splitFaces(i)
            If fid < 0 OrElse fid >= faces.Count Then Continue For
            Dim lst As List(Of Point3d()) = Nothing
            If Not byFace.TryGetValue(fid, lst) Then
                lst = New List(Of Point3d())() : byFace(fid) = lst
            End If
            lst.Add(splitSegs(i))
        Next
        Dim piecesByFace As New Dictionary(Of Integer, List(Of BandPiece))()
        For Each p As BandPiece In pieces
            Dim lst As List(Of BandPiece) = Nothing
            If Not piecesByFace.TryGetValue(p.Face.Id, lst) Then
                lst = New List(Of BandPiece)() : piecesByFace(p.Face.Id) = lst
            End If
            lst.Add(p)
        Next
        Dim res As New List(Of Patch3)()
        For Each f As DesignFace In faces
            Dim segList As List(Of Point3d()) = Nothing
            If Not byFace.TryGetValue(f.Id, segList) Then segList = New List(Of Point3d())()
            If f.Kind = 0 Then
                Dim plist As List(Of BandPiece) = Nothing
                If Not piecesByFace.TryGetValue(f.Id, plist) OrElse plist.Count = 0 Then Continue For
                For Each p As BandPiece In plist
                    ' 把本面的真实坡口线段投影到 (t,v)，并裁到本坡型带域内
                    Dim toeSegs As New List(Of Double())()
                    For Each s As Point3d() In segList
                        Dim t0 As Double = 0.0, v0 As Double = 0.0, t1 As Double = 0.0, v1 As Double = 0.0
                        PlanParamOf(f, s(0).X, s(0).Y, t0, v0)
                        PlanParamOf(f, s(1).X, s(1).Y, t1, v1)
                        Dim cs As Double() = ClipSegToConvex(t0, v0, t1, v1, p.Pts)
                        If cs IsNot Nothing Then toeSegs.Add(cs)
                    Next
                    If toeSegs.Count = 0 Then
                        ' 本带内没有坡口线：整带按地形高低判定，有效就整带出一个四边形/三角形
                        If SurfaceValidAt(f, p.Pts) Then AddPlanarPatches(res, f, p.Pts, p.Band)
                        Continue For
                    End If
                    DecomposeBandByToe(res, f, p.Pts, toeSegs, p.Band)
                    Continue For
                Next
            Else
                DecomposeConeFaceByToe(res, f, segList)
            End If
        Next
        Return res
    End Function

    ''' <summary>
    ''' 线段裁到凸多边形参数域内：返回 {t0,v0,t1,v1}；不相交返回 Nothing。
    ''' </summary>
    Private Shared Function ClipSegToConvex(t0 As Double, v0 As Double, t1 As Double, v1 As Double,
                                            poly As List(Of Double())) As Double()
        If poly Is Nothing OrElse poly.Count < 3 Then Return Nothing
        Dim cx As Double = 0.0, cy As Double = 0.0
        For Each q As Double() In poly : cx += q(0) : cy += q(1) : Next
        cx /= poly.Count : cy /= poly.Count
        Dim u0 As Double = 0.0, u1 As Double = 1.0
        For i As Integer = 0 To poly.Count - 1
            Dim a As Double() = poly(i), b As Double() = poly((i + 1) Mod poly.Count)
            Dim ex As Double = b(0) - a(0), ey As Double = b(1) - a(1)
            Dim s As Double = If(ex * (cy - a(1)) - ey * (cx - a(0)) >= 0.0, 1.0, -1.0)
            Dim g0 As Double = s * (ex * (v0 - a(1)) - ey * (t0 - a(0)))
            Dim gd As Double = s * (ex * (v1 - v0) - ey * (t1 - t0))
            If Math.Abs(gd) < 1.0E-14 Then
                If g0 < -1.0E-12 Then Return Nothing
                Continue For
            End If
            Dim u As Double = -g0 / gd
            If gd > 0.0 Then
                If u > u0 Then u0 = u
            Else
                If u < u1 Then u1 = u
            End If
            If u0 > u1 Then Return Nothing
        Next
        If u1 - u0 < 1.0E-9 Then Return Nothing
        Return New Double() {t0 + (t1 - t0) * u0, v0 + (v1 - v0) * u0,
                             t0 + (t1 - t0) * u1, v0 + (v1 - v0) * u1}
    End Function

    ''' <summary>
    ''' 一个坡型带按坡口线段做竖向条带分解：断点 = 带域顶点 t + 裁后坡口线段端点 t。
    ''' 每条带内收集 D 边界与坡口线的竖向交点，按高差（设计 vs 地面）逐区间判有效，
    ''' 有效区间上下两条直线边围成四边形，边界收成一点时为三角形。
    ''' </summary>
    Private Sub DecomposeBandByToe(res As List(Of Patch3), f As DesignFace, dpoly As List(Of Double()),
                                   toeSegs As List(Of Double()), band As Integer)
        Dim dT0 As Double = Double.MaxValue, dT1 As Double = Double.MinValue
        For Each q As Double() In dpoly
            dT0 = Math.Min(dT0, q(0)) : dT1 = Math.Max(dT1, q(0))
        Next
        Dim toeT0 As Double = Double.MaxValue, toeT1 As Double = Double.MinValue
        For Each s As Double() In toeSegs
            toeT0 = Math.Min(toeT0, Math.Min(s(0), s(2)))
            toeT1 = Math.Max(toeT1, Math.Max(s(0), s(2)))
        Next
        Dim midT0 As Double = Math.Max(dT0, toeT0), midT1 As Double = Math.Min(dT1, toeT1)
        ' 坡口线只覆盖本带某个 t 区间时，区间外整段是同一有效/无效侧：直接整块出一个大四边形，
        ' 不因为坡口线的断点把大面切成多个小条。
        If midT0 > dT0 + 1.0E-7 Then
            Dim left As List(Of Double()) = ClipHalfPlane(dpoly, 1.0, 0.0, -midT0, True)
            If left.Count >= 3 AndAlso SurfaceValidAt(f, left) Then AddPlanarPatches(res, f, left, band)
        End If
        If midT1 < dT1 - 1.0E-7 Then
            Dim right As List(Of Double()) = ClipHalfPlane(dpoly, 1.0, 0.0, -midT1, False)
            If right.Count >= 3 AndAlso SurfaceValidAt(f, right) Then AddPlanarPatches(res, f, right, band)
        End If
        If midT1 - midT0 < 1.0E-7 Then Return
        Dim evAll As New List(Of Double)() From {midT0, midT1}
        For Each q As Double() In dpoly
            If q(0) > midT0 + 1.0E-7 AndAlso q(0) < midT1 - 1.0E-7 Then evAll.Add(q(0))
        Next
        For Each s As Double() In toeSegs
            evAll.Add(s(0)) : evAll.Add(s(2))
        Next
        evAll.Sort()
        Dim ev As New List(Of Double)()
        For Each x As Double In evAll
            If ev.Count = 0 OrElse x - ev(ev.Count - 1) > 1.0E-7 Then ev.Add(x)
        Next
        For i As Integer = 0 To ev.Count - 2
            Dim x0 As Double = ev(i), x1 As Double = ev(i + 1)
            If x0 < midT0 - 1.0E-7 OrElse x1 > midT1 + 1.0E-7 Then Continue For
            If x1 - x0 < 1.0E-8 Then Continue For
            Dim mid As Double = (x0 + x1) / 2.0
            ' 带域两条边在 mid 处的交点（凸多边形，正好两条）
            Dim dLines As New List(Of Double())()
            For k As Integer = 0 To dpoly.Count - 1
                AddCrossLine(dLines, dpoly(k), dpoly((k + 1) Mod dpoly.Count), mid, x0, x1)
            Next
            If dLines.Count < 2 Then Continue For
            dLines.Sort(Function(a, b) a(0).CompareTo(b(0)))
            Dim dLo As Double() = dLines(0), dHi As Double() = dLines(dLines.Count - 1)
            ' 与带域相交的坡口线段也给出竖向交点线，按偏距插到上下边界之间
            Dim bounds As New List(Of Double())()
            bounds.Add(dLo)
            Dim toesMid As New List(Of Double())()
            For Each s As Double() In toeSegs
                Dim ta As Double = s(0), va As Double = s(1), tb As Double = s(2), vb As Double = s(3)
                If (ta < mid AndAlso tb > mid) OrElse (tb < mid AndAlso ta > mid) Then
                    Dim den As Double = tb - ta
                    Dim k0 As Double = (vb - va) / den
                    Dim vM As Double = va + k0 * (mid - ta)
                    If vM <= dLo(0) + 1.0E-8 OrElse vM >= dHi(0) - 1.0E-8 Then Continue For
                    toesMid.Add(New Double() {vM, va + k0 * (x0 - ta), va + k0 * (x1 - ta)})
                End If
            Next
            toesMid.Sort(Function(a, b) a(0).CompareTo(b(0)))
            For Each tline As Double() In toesMid : bounds.Add(tline) : Next
            bounds.Add(dHi)
            For k As Integer = 0 To bounds.Count - 2
                Dim lo As Double() = bounds(k), hi As Double() = bounds(k + 1)
                If hi(0) - lo(0) <= 1.0E-8 Then Continue For
                Dim vMid As Double = (lo(0) + hi(0)) / 2.0
                Dim p3 As Point3d = FacePt(f, mid, vMid)
                Dim gz As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p3.X, p3.Y, False))
                If Not gz.HasValue OrElse Double.IsNaN(gz.Value) Then Continue For
                Dim ok As Boolean = If(f.IsCut, p3.Z <= gz.Value + 1.0E-9, p3.Z >= gz.Value - 1.0E-9)
                If Not ok Then Continue For
                Dim lo0 As Double = lo(1), lo1 As Double = lo(2), hi0 As Double = hi(1), hi1 As Double = hi(2)
                If hi0 < lo0 Then hi0 = lo0
                If hi1 < lo1 Then hi1 = lo1
                If hi0 - lo0 <= 1.0E-9 AndAlso hi1 - lo1 <= 1.0E-9 Then Continue For
                Dim q As New List(Of Double())()
                q.Add(New Double() {x0, lo0})
                q.Add(New Double() {x1, lo1})
                If hi1 - lo1 > 1.0E-9 Then q.Add(New Double() {x1, hi1})
                If hi0 - lo0 > 1.0E-9 Then q.Add(New Double() {x0, hi0})
                If q.Count >= 3 Then AddPlanarPatches(res, f, q, band)
            Next
        Next
    End Sub

    ''' <summary>线段在参数 t=mid 处与区间 [x0,x1] 的交线：{v(mid), v(x0), v(x1)}，不跨 mid 不加入。</summary>
    Private Shared Sub AddCrossLine(lines As List(Of Double()), a As Double(), b As Double(),
                                    mid As Double, x0 As Double, x1 As Double)
        Dim ta As Double = a(0), va As Double = a(1), tb As Double = b(0), vb As Double = b(1)
        If Not ((ta < mid AndAlso tb > mid) OrElse (tb < mid AndAlso ta > mid)) Then Return
        Dim den As Double = tb - ta
        Dim k0 As Double = (vb - va) / den
        lines.Add(New Double() {va + k0 * (mid - ta), va + k0 * (x0 - ta), va + k0 * (x1 - ta)})
    End Sub












    ''' <summary>折线抽稀的递归标记：中间点偏离端点连线超过容差就保留偏离最大的点再细分。</summary>
    Private Shared Sub SimplifyMark(pts As List(Of Double()), i As Integer, j As Integer, keep As Boolean())
        If j - i < 2 Then Return
        Dim pa As Double = pts(i)(0), va As Double = pts(i)(1)
        Dim pb As Double = pts(j)(0), vb As Double = pts(j)(1)
        Dim span As Double = pb - pa
        Dim best As Double = 0.0, bestK As Integer = -1
        For k As Integer = i + 1 To j - 1
            Dim w As Double = If(Math.Abs(span) < 1.0E-12, 0.0, (pts(k)(0) - pa) / span)
            Dim dev As Double = Math.Abs(pts(k)(1) - (va + (vb - va) * w))
            If dev > best Then best = dev : bestK = k
        Next
        If best <= DSN_TRIM_SAG OrElse bestK < 0 Then Return
        keep(bestK) = True
        SimplifyMark(pts, i, bestK, keep)
        SimplifyMark(pts, bestK, j, keep)
    End Sub



    ''' <summary>多边形中部取一点比设计面与地面：挖方设计低于地面、填方设计高于地面才算实坡面。</summary>
    Private Function SurfaceValidAt(f As DesignFace, poly As List(Of Double())) As Boolean
        If _model Is Nothing Then Return False
        Dim st As Double = 0.0, sv As Double = 0.0
        For Each q As Double() In poly
            st += q(0) : sv += q(1)
        Next
        st /= poly.Count : sv /= poly.Count
        Dim p As Point3d = FacePt(f, st, sv)
        Dim g As Double? = _model.ElevateAtD(p.X, p.Y, False)
        If Not g.HasValue OrElse Double.IsNaN(g.Value) Then Return False
        If f.IsCut Then Return p.Z <= g.Value + 0.05
        Return p.Z >= g.Value - 0.05
    End Function



    ''' <summary>吐一片锥面：下沿 r=v0、上沿 r=top0/top1；v0=0 或上沿收到下沿时退化为三角形。</summary>
    Private Sub EmitConeQuad(res As List(Of Patch3), f As DesignFace, th0 As Double, th1 As Double,
                             v0 As Double, top0 As Double, top1 As Double, band As Integer)
        Dim p0 As Point3d = ConePt(f, th0, v0), p1 As Point3d = ConePt(f, th1, v0)
        Dim p2 As Point3d = ConePt(f, th1, top1), p3 As Point3d = ConePt(f, th0, top0)
        Dim top0Low As Boolean = top0 <= v0 + 1.0E-7
        Dim top1Low As Boolean = top1 <= v0 + 1.0E-7
        If v0 <= 1.0E-9 Then
            AddPatch(res, New Patch3() With {.P0 = p0, .P1 = p2, .P2 = p3, .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        ElseIf top0Low AndAlso top1Low Then
            Return
        ElseIf top0Low Then
            AddPatch(res, New Patch3() With {.P0 = p0, .P1 = p1, .P2 = p2, .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        ElseIf top1Low Then
            AddPatch(res, New Patch3() With {.P0 = p0, .P1 = p1, .P2 = p3, .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        Else
            AddPatch(res, New Patch3() With {.P0 = p0, .P1 = p1, .P2 = p2, .P3 = p3, .Quad = True,
                                             .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        End If
    End Sub

    ' ===== 设计面算量（直接使用 TOEDSN 的内存缓存） =====

    ''' <summary>
    ''' 命令 TOEDQTY：直接使用 TOEDSN 缓存在内存里的裁剪设计面片、边坡属性和地形数模算量，
    ''' 不要求重新选设计纵线、不重新建面、不重新与地形求交。
    ''' 出表口径参考 BSQTY：表1 挖填方量、表2 坡面面积（空间/投影）、表3 马道面积与长度。
    ''' </summary>
    <CommandMethod("BSQTY")>
    Public Sub DrawDesignSurfaceQuantity()
        Dim doc As Document = Application.DocumentManager.MdiActiveDocument
        If doc Is Nothing Then Return
        Dim db As Database = doc.Database, ed As Editor = doc.Editor
        ed.WriteMessage(vbLf & app_name & "算边坡工程量（读取放坡设计面内存缓存）BSQTY")

        If _dsnCachePatches Is Nothing OrElse _dsnCacheVerts Is Nothing OrElse Not DsnCacheBelongsTo(db) OrElse
           _dsnCacheModel Is Nothing OrElse _dsnCacheFaces Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "当前图纸没有放坡设计面的内存计算结果，请先运行 ⑦ 放坡 再算量。")
            Return
        End If
        If _dsnCachePatches.Count = 0 Then
            ed.WriteMessage(vbLf & prefix_name & "放坡设计面的内存设计面为空，无法算量。")
            Return
        End If

        Dim terrain As TerrainModel = _dsnCacheModel
        _model = terrain
        Dim grid As SolidGrid = BuildTerrainGrid()
        If grid Is Nothing Then
            ed.WriteMessage(vbLf & prefix_name & "地形数模不可用，无法积分方量。")
            Return
        End If

        Dim groups As List(Of SlopeGroup) = DsnGroupsFromCache(_dsnCacheFaces)
        Dim qty As New Dictionary(Of Integer, GroupQuantity)()
        For Each g As SlopeGroup In groups
            qty(g.No) = New GroupQuantity()
        Next
        Dim cand As New HashSet(Of Integer)()
        Dim nTri As Integer = 0
        Dim designPlanArea As Double = 0.0, coveredPlanArea As Double = 0.0
        For Each q As Patch3 In _dsnCachePatches
            Dim src As DesignFace = Nothing
            If q.Strip >= 0 AndAlso q.Strip < _dsnCacheFaces.Count Then src = _dsnCacheFaces(q.Strip)
            Dim grpNo As Integer = If(src IsNot Nothing, src.GroupNo, 0)
            Dim gq As GroupQuantity = Nothing
            If Not qty.TryGetValue(grpNo, gq) Then
                gq = New GroupQuantity() : qty(grpNo) = gq
                Dim g As New SlopeGroup() With {.No = grpNo, .Name = "未分段", .Type = If(q.Cut, "挖方", "填方")}
                groups.Add(g)
            End If
            Dim level As Integer = 1, part As String = "坡面"
            DsnLevelPart(src, q.Band, level, part)
            Dim isBerm As Boolean = (part = "马道")
            Dim tris As New List(Of Point3d())()
            tris.Add(New Point3d() {q.P0, q.P1, q.P2})
            If q.Quad Then tris.Add(New Point3d() {q.P0, q.P2, q.P3})
            For Each tri As Point3d() In tris
                Dim a3 As Double = TriAreaP(tri(0), tri(1), tri(2))
                Dim a2 As Double = AreaPlanP(tri(0), tri(1), tri(2))
                If a3 <= 1.0E-8 Then Continue For
                designPlanArea += a2
                If isBerm Then
                    AccD(gq.BermArea, level, a2)
                ElseIf part = "场平" Then
                    gq.FieldArea += a2
                Else
                    AccD(gq.LevelArea, level, a3)
                    AccD(gq.LevelProj, level, a2)
                End If
                Dim covered As Double = 0.0
                Dim v As Double() = TriCutFill(grid, cand,
                                               New SecNode(tri(0).X, tri(0).Y, tri(0).Z),
                                               New SecNode(tri(1).X, tri(1).Y, tri(1).Z),
                                               New SecNode(tri(2).X, tri(2).Y, tri(2).Z), covered)
                coveredPlanArea += covered
                gq.CutVolume += v(0)
                gq.FillVolume += v(1)
                nTri += 1
            Next
        Next
        ' 马道长度改按 BSRAY 提取的真实三维马道线统计实际三维长度（含圆角锥面），不再用棱柱参数区间近似
        If Not EnsureDsnPlanLineTables() Then
            ed.WriteMessage(vbLf & prefix_name & "提示：当前没有可用的三维边坡线/马道线表，表3 马道长度可能为 0。")
        End If
        Dim nodesByLine As New Dictionary(Of Integer, List(Of Point3d))()
        If _planNodesDt IsNot Nothing Then
            For Each row As DataRow In _planNodesDt.Rows
                Dim lnNo As Integer = CInt(row("LineNo"))
                Dim p As New Point3d(CDbl(row("X")), CDbl(row("Y")), CDbl(row("Z")))
                Dim lst As List(Of Point3d) = Nothing
                If Not nodesByLine.TryGetValue(lnNo, lst) Then
                    lst = New List(Of Point3d)() : nodesByLine(lnNo) = lst
                End If
                lst.Add(p)
            Next
        End If
        If _planLinesDt IsNot Nothing Then
            For Each row As DataRow In _planLinesDt.Rows
                If CStr(row("类型")) <> "马道" Then Continue For
                Dim lnNo As Integer = CInt(row("LineNo"))
                Dim pts As List(Of Point3d) = Nothing
                If Not nodesByLine.TryGetValue(lnNo, pts) OrElse pts.Count < 2 Then Continue For
                Dim total As Double = 0.0, total2d As Double = 0.0
                For i As Integer = 1 To pts.Count - 1
                    Dim dx As Double = pts(i).X - pts(i - 1).X
                    Dim dy As Double = pts(i).Y - pts(i - 1).Y
                    Dim dz As Double = pts(i).Z - pts(i - 1).Z
                    total += Math.Sqrt(dx * dx + dy * dy + dz * dz)
                    total2d += Math.Sqrt(dx * dx + dy * dy)
                Next
                Dim grpNo As Integer = CInt(row("GroupNo")), level As Integer = CInt(row("Level"))
                Dim gq As GroupQuantity = Nothing
                If qty.TryGetValue(grpNo, gq) Then
                    AccD(gq.BermLen, level, total)
                    AccD(gq.BermLen2d, level, total2d)
                End If
            Next
        End If

        Dim titles As New List(Of String) From {
            "表1  边坡挖填工程量统计表",
            "表2  边坡表面积统计表（不含马道、场平）",
            "表3  边坡马道统计表",
            "表4  边坡场平面积统计表"}
        Dim dts As New List(Of System.Data.DataTable) From {
            BuildDsnVolumeTable(qty, groups), BuildDsnAreaTable(qty, groups),
            BuildDsnBermTable(qty, groups), BuildDsnFieldTable(qty, groups)}
        Dim cutV As Double = 0.0, fillV As Double = 0.0
        VolumeSum(qty, cutV, fillV)
        Dim pos As PromptPointResult = ed.GetPoint(vbLf & "指定算量表左上角位置:")
        If pos.Status <> PromptStatus.OK Then Return
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim bt As BlockTable = CType(tr.GetObject(db.BlockTableId, OpenMode.ForRead), BlockTable)
            Dim btr As BlockTableRecord = CType(tr.GetObject(bt(BlockTableRecord.ModelSpace), OpenMode.ForWrite), BlockTableRecord)
            Dim tableNotes As New List(Of String) From {
                "净方量：" & Num(fillV - cutV) & " m³（填方−挖方，正为填方，负为挖方）", "", "", ""}
            DrawTableColumn(tr, db, btr, dts, titles, pos.Value.X, pos.Value.Y, 3.0, tableNotes)
            tr.Commit()
        End Using
        ed.WriteMessage(vbLf & prefix_name & "设计面算量完成：" & groups.Count & " 段边坡、" & _dsnCachePatches.Count &
                        " 个面片、" & nTri & " 个三角；挖方 " & Num(cutV) & " m³，填方 " & Num(fillV) &
                        " m³，挖填净量 " & Num(fillV - cutV) & " m³（正为填方、负为挖方）。")
        If designPlanArea > 1.0E-6 Then
            Dim coverPct As Double = 100.0 * coveredPlanArea / designPlanArea
            If coverPct < 99.9 Then
                ed.WriteMessage(vbLf & prefix_name & "⚠ 数模只覆盖了设计坡面投影的 " & coverPct.ToString("0.0") &
                                "%（" & Num(coveredPlanArea) & " / " & Num(designPlanArea) &
                                " m²）；覆盖范围外没有地形三角，该部分挖填方量未计入，工程量会偏小。")
            End If
        End If
    End Sub

    ''' <summary>按 TOEDSN 缓存的面属性整理边坡段表（编号/名称/类型/桩号范围）。</summary>
    Private Shared Function DsnGroupsFromCache(faces As List(Of DesignFace)) As List(Of SlopeGroup)
        Dim dict As New Dictionary(Of Integer, SlopeGroup)()
        For Each f As DesignFace In faces
            Dim no As Integer = f.GroupNo
            Dim g As SlopeGroup = Nothing
            If Not dict.TryGetValue(no, g) Then
                g = New SlopeGroup()
                g.No = no : g.Type = f.GroupType : g.Name = f.GroupName
                If no = 0 Then
                    If g.Type = "" Then g.Type = If(f.IsCut, "挖方", "填方")
                    If g.Name = "" Then g.Name = "未分段"
                Else
                    If g.Type = "" Then g.Type = If(f.IsCut, "挖方", "填方")
                    If g.Name = "" Then g.Name = If(g.Type = "填方", "T", "W") & no.ToString()
                End If
                g.StartStation = Math.Min(f.Station0, f.Station1)
                g.EndStation = Math.Max(f.Station0, f.Station1)
                dict(no) = g
            Else
                g.StartStation = Math.Min(g.StartStation, Math.Min(f.Station0, f.Station1))
                g.EndStation = Math.Max(g.EndStation, Math.Max(f.Station0, f.Station1))
            End If
        Next
        Dim res As New List(Of SlopeGroup)(dict.Values)
        res.Sort(Function(a, b) a.No.CompareTo(b.No))
        Return res
    End Function

    ''' <summary>TOEDQTY 表1：按边坡段统计挖填方量。</summary>
    Private Shared Function BuildDsnVolumeTable(qty As Dictionary(Of Integer, GroupQuantity),
                                                groups As List(Of SlopeGroup)) As System.Data.DataTable
        Dim dt As New System.Data.DataTable("边坡工程量")
        For Each h As String In New String() {"边坡编号", "边坡名称", "边坡类型", "挖方量(m³)", "填方量(m³)"}
            dt.Columns.Add(h, If(h.EndsWith("(m³)", StringComparison.Ordinal), GetType(Decimal), GetType(String)))
        Next
        Dim sumCut As Double = 0.0, sumFill As Double = 0.0
        For Each g As SlopeGroup In groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            dt.Rows.Add(g.No.ToString(), g.Name, g.Type, Num(-q.CutVolume), Num(q.FillVolume))
            sumCut += q.CutVolume : sumFill += q.FillVolume
        Next
        dt.Rows.Add("合计", "", "", Num(-sumCut), Num(sumFill))
        Return dt
    End Function

    ''' <summary>TOEDQTY 表2：按边坡段、级别统计坡面空间面积与投影面积。</summary>
    Private Shared Function BuildDsnAreaTable(qty As Dictionary(Of Integer, GroupQuantity),
                                              groups As List(Of SlopeGroup)) As System.Data.DataTable
        Dim dt As New System.Data.DataTable("边坡坡面面积")
        For Each h As String In New String() {"边坡编号", "边坡名称", "边坡类型", "边坡等级",
                                              "边坡投影面积(m²)", "边坡法向面积(m²)", "比例(%)"}
            dt.Columns.Add(h, If(h.EndsWith(")", StringComparison.Ordinal), GetType(Decimal), GetType(String)))
        Next
        Dim sAll As Double = 0.0, sAllP As Double = 0.0
        For Each g As SlopeGroup In groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            Dim maxLv As Integer = 1
            For Each kv As KeyValuePair(Of Integer, Double) In q.LevelArea
                If kv.Value > 1.0E-9 AndAlso kv.Key > maxLv Then maxLv = kv.Key
            Next
            For Each kv As KeyValuePair(Of Integer, Double) In q.LevelProj
                If kv.Value > 1.0E-9 AndAlso kv.Key > maxLv Then maxLv = kv.Key
            Next
            Dim sum As Double = 0.0, sumP As Double = 0.0
            For lv As Integer = 1 To maxLv
                Dim a As Double = 0.0, ap As Double = 0.0
                q.LevelArea.TryGetValue(lv, a) : q.LevelProj.TryGetValue(lv, ap)
                sum += a : sumP += ap
            Next
            For lv As Integer = 1 To maxLv
                Dim a As Double = 0.0, ap As Double = 0.0
                q.LevelArea.TryGetValue(lv, a) : q.LevelProj.TryGetValue(lv, ap)
                dt.Rows.Add(g.No.ToString(), g.Name, g.Type, lv.ToString(), Num(ap), Num(a), Pct(a, sum))
            Next
            dt.Rows.Add(g.No.ToString(), g.Name, g.Type, "小计", Num(sumP), Num(sum), 100D)
            sAll += sum : sAllP += sumP
        Next
        dt.Rows.Add("合计", "", "", "", Num(sAllP), Num(sAll), If(sAll > 1.0E-9, 100D, 0D))
        Return dt
    End Function

    ''' <summary>TOEDQTY 表3：按边坡段、级别统计马道投影面积与长度。</summary>
    Private Shared Function BuildDsnBermTable(qty As Dictionary(Of Integer, GroupQuantity),
                                              groups As List(Of SlopeGroup)) As System.Data.DataTable
        Dim dt As New System.Data.DataTable("边坡马道面积")
        For Each h As String In New String() {"边坡编号", "边坡名称", "边坡类型", "边坡等级",
                                              "马道投影面积(m²)", "马道三维长度(m)", "马道二维长度(m)"}
            dt.Columns.Add(h, If(h.EndsWith(")", StringComparison.Ordinal), GetType(Decimal), GetType(String)))
        Next
        Dim sAll As Double = 0.0, sLen As Double = 0.0, sLen2d As Double = 0.0
        For Each g As SlopeGroup In groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            Dim levels As New List(Of Integer)()
            For Each kv As KeyValuePair(Of Integer, Double) In q.BermArea
                If kv.Value > 1.0E-9 AndAlso Not levels.Contains(kv.Key) Then levels.Add(kv.Key)
            Next
            For Each kv As KeyValuePair(Of Integer, Double) In q.BermLen
                If kv.Value > 1.0E-9 AndAlso Not levels.Contains(kv.Key) Then levels.Add(kv.Key)
            Next
            For Each kv As KeyValuePair(Of Integer, Double) In q.BermLen2d
                If kv.Value > 1.0E-9 AndAlso Not levels.Contains(kv.Key) Then levels.Add(kv.Key)
            Next
            levels.Sort()
            If levels.Count = 0 Then Continue For
            Dim sumA As Double = 0.0, sumL As Double = 0.0, sumL2d As Double = 0.0
            For Each lv As Integer In levels
                Dim a As Double = 0.0, l As Double = 0.0, l2 As Double = 0.0
                q.BermArea.TryGetValue(lv, a) : q.BermLen.TryGetValue(lv, l) : q.BermLen2d.TryGetValue(lv, l2)
                sumA += a : sumL += l : sumL2d += l2
                dt.Rows.Add(g.No.ToString(), g.Name, g.Type, lv.ToString(), Num(a), Num(l), Num(l2))
            Next
            dt.Rows.Add(g.No.ToString(), g.Name, g.Type, "小计", Num(sumA), Num(sumL), Num(sumL2d))
            sAll += sumA : sLen += sumL : sLen2d += sumL2d
        Next
        dt.Rows.Add("合计", "", "", "", Num(sAll), Num(sLen), Num(sLen2d))
        Return dt
    End Function

    ''' <summary>TOEDQTY 表4：按边坡段统计起点水平延伸（场平）投影面积，口径同马道；无场平的段整段不出。</summary>
    Private Shared Function BuildDsnFieldTable(qty As Dictionary(Of Integer, GroupQuantity),
                                               groups As List(Of SlopeGroup)) As System.Data.DataTable
        Dim dt As New System.Data.DataTable("边坡场平面积")
        For Each h As String In New String() {"边坡编号", "边坡名称", "边坡类型", "场平投影面积(m²)"}
            dt.Columns.Add(h, If(h.EndsWith(")", StringComparison.Ordinal), GetType(Decimal), GetType(String)))
        Next
        Dim sAll As Double = 0.0
        For Each g As SlopeGroup In groups
            Dim q As GroupQuantity = Nothing
            If Not qty.TryGetValue(g.No, q) OrElse q Is Nothing Then q = New GroupQuantity()
            If q.FieldArea <= 1.0E-9 Then Continue For
            dt.Rows.Add(g.No.ToString(), g.Name, g.Type, Num(q.FieldArea))
            sAll += q.FieldArea
        Next
        dt.Rows.Add("合计", "", "", Num(sAll))
        Return dt
    End Function

    ' ===== TOEDSN 内存结果适配平面类命令（BSBND / BSTOE / BSPLN） =====

    ''' <summary>取坡口点所属的边坡段（用 TOEDSN 曲面网格定位，供坡口线属性/平面线分组用）。</summary>
    Private Shared Function DsnGroupAtPoint(x As Double, y As Double) As SlopeGroup
        If _dsnCacheMesh Is Nothing OrElse _dsnCacheFaces Is Nothing Then Return Nothing
        Dim cut As Boolean = True, strip As Integer = -1
        Dim zz As Double = MeshZAt(_dsnCacheMesh, x, y, cut, strip)
        If Double.IsNaN(zz) OrElse strip < 0 OrElse strip >= _dsnCacheFaces.Count Then Return Nothing
        Dim f As DesignFace = _dsnCacheFaces(strip)
        Return New SlopeGroup() With {.No = f.GroupNo, .Type = f.GroupType, .Name = f.GroupName}
    End Function

    ''' <summary>由 TOEDSN 内存坡口折线生成 ToeSegment 列表（供 BSTOE / BSPLN 使用）。</summary>
    Friend Shared Function ToeSegmentsFromDsnCache() As List(Of ToeSegment)
        Dim res As New List(Of ToeSegment)()
        If Not DsnCacheBelongsToActiveDoc() Then Return res
        If _dsnCacheToe Is Nothing OrElse _dsnCacheToe.Count = 0 Then Return res
        Dim idx As Integer = 0
        For Each ln As List(Of Point3d) In _dsnCacheToe
            idx += 1
            If ln Is Nothing OrElse ln.Count < 2 Then Continue For
            Dim mid As Point3d = ln(ln.Count \ 2)
            Dim g As SlopeGroup = DsnGroupAtPoint(mid.X, mid.Y)
            Dim seg As New ToeSegment() With {
                .GroupNo = If(g IsNot Nothing, g.No, 0),
                .SegNo = idx,
                .Name = If(g IsNot Nothing AndAlso g.Name <> "", g.Name, "BSRAY")}
            seg.Pts.AddRange(ln)
            res.Add(seg)
        Next
        Return res
    End Function

    ''' <summary>
    ''' 用 TOEDSN 缓存的裁剪设计面片求 XY 投影边界（外轮廓 + 空洞），供 BSBND / BSPLN 直接使用；
    ''' 无缓存返回 False，调用方仍走原有图上 3D 面/坡口线路径。
    ''' </summary>
    Private Shared Function DsnBoundaryRingsFromCache(ByRef outer As List(Of List(Of Double())),
                                                      ByRef holes As List(Of List(Of Double())),
                                                      ByRef gapMax As Double) As Boolean
        If Not DsnCacheBelongsToActiveDoc() Then Return False
        If _dsnCachePatches Is Nothing OrElse _dsnCachePatches.Count = 0 Then Return False
        Dim groups As List(Of SlopeGroup) = _dsnCacheGroups
        If groups Is Nothing OrElse groups.Count = 0 Then groups = DsnGroupsFromCache(_dsnCacheFaces)
        Dim gap As Double = 0.0
        gapMax = 0.0
        _bndAxisFound = False : _bndSnapNo = 0
        For Each g As SlopeGroup In groups
            ' 每个 dt_slope_group 段单独取本段的裁剪面片投影边界
            Dim tris As New List(Of Point3d())()
            For Each q As Patch3 In _dsnCachePatches
                If q.Strip < 0 OrElse q.Strip >= _dsnCacheFaces.Count Then Continue For
                If _dsnCacheFaces(q.Strip).GroupNo <> g.No Then Continue For
                If TriAreaP(q.P0, q.P1, q.P2) > 1.0E-8 Then tris.Add(New Point3d() {q.P0, q.P1, q.P2})
                If q.Quad AndAlso TriAreaP(q.P0, q.P2, q.P3) > 1.0E-8 Then tris.Add(New Point3d() {q.P0, q.P2, q.P3})
            Next
            If tris.Count = 0 Then Continue For
            Dim gapG As Double = 0.0
            Dim rings As List(Of List(Of Double())) = ExactBoundaryRings(tris, gapG)
            If gapG > gapMax Then gapMax = gapG
            Dim gOuter As New List(Of List(Of Double()))(), gHoles As New List(Of List(Of Double()))()
            ClassifyRings(rings, gOuter, gHoles)
            ' 轴侧按 dt_slope_group 的起止桩号取设计纵线段，贴到本段范围线
            Dim axisSeg As List(Of Point2d) = Nothing
            If _dsnCacheVerts IsNot Nothing AndAlso _dsnCacheVerts.Count >= 2 Then
                axisSeg = DsnAxisBetweenStations(_dsnCacheVerts, g.StartStation, g.EndStation)
            End If
            For Each rg As List(Of Double()) In gOuter
                Dim outRg As List(Of Double()) = rg
                If axisSeg IsNot Nothing AndAlso axisSeg.Count >= 2 Then
                    Dim snapped As List(Of Double()) = SnapRingToAxis(rg, axisSeg)
                    If snapped IsNot rg Then
                        outRg = snapped
                        _bndAxisFound = True
                        _bndSnapNo += 1
                    End If
                End If
                outer.Add(outRg)
            Next
            For Each h As List(Of Double()) In gHoles
                holes.Add(h)
            Next
        Next
        If _bndSnapNo = 0 AndAlso outer.Count > 0 Then _bndAxisFound = True
        Return outer.Count > 0 OrElse holes.Count > 0
    End Function

    ''' <summary>设计纵线在桩号区间 [s0,s1] 内的平面点链（含中间折点，两端按桩号插值）。</summary>
    Private Shared Function DsnAxisBetweenStations(verts As List(Of Point3d),
                                                   s0 As Double, s1 As Double) As List(Of Point2d)
        Dim res As New List(Of Point2d)()
        If verts Is Nothing OrElse verts.Count < 2 Then Return res
        Dim total As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            total += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
        Next
        Dim a As Double = Math.Max(0.0, Math.Min(total, s0)), b As Double = Math.Max(0.0, Math.Min(total, s1))
        If b < a Then
            Dim tmp As Double = a : a = b : b = tmp
        End If
        If b - a < 1.0E-9 Then Return res
        res.Add(DsnPointAtStation(verts, a))
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim len As Double = Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
            If len < 1.0E-9 Then Continue For
            acc += len
            If acc > a + 1.0E-8 AndAlso acc < b - 1.0E-8 Then
                res.Add(New Point2d(verts(i + 1).X, verts(i + 1).Y))
            End If
        Next
        res.Add(DsnPointAtStation(verts, b))
        Dim clean As New List(Of Point2d)()
        For Each p As Point2d In res
            If clean.Count = 0 OrElse clean(clean.Count - 1).GetDistanceTo(p) > 1.0E-8 Then clean.Add(p)
        Next
        Return clean
    End Function

    Private Shared Function DsnPointAtStation(verts As List(Of Point3d), s As Double) As Point2d
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim dx As Double = verts(i + 1).X - verts(i).X, dy As Double = verts(i + 1).Y - verts(i).Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len < 1.0E-9 Then Continue For
            If s <= acc + len + 1.0E-9 OrElse i = verts.Count - 2 Then
                Dim t As Double = Math.Max(0.0, Math.Min(1.0, (s - acc) / len))
                Return New Point2d(verts(i).X + dx * t, verts(i).Y + dy * t)
            End If
            acc += len
        Next
        Return New Point2d(verts(verts.Count - 1).X, verts(verts.Count - 1).Y)
    End Function

    ''' <summary>
    ''' 平面布置图简化范围线：每个边坡段直接用「设计纵线段 + 坡口线」围合成闭合多段线；
    ''' 坡口线两端若没有落在纵线端点上，闭合多段线的封边就是封口线（缺口自动补上）。
    ''' 坡口线取 BSRAY 缓存里的真实三维坡口折线，按边坡段桩号范围截取本段最长一段。
    ''' </summary>
    Private Shared Function DsnPlanRingsFromToeAxis(ByRef outer As List(Of List(Of Double())),
                                                     ByRef holes As List(Of List(Of Double())),
                                                     Optional ByRef closureLines As List(Of List(Of Double())) = Nothing) As Boolean
        If Not DsnCacheBelongsToActiveDoc() Then Return False
        If _dsnCacheToe Is Nothing OrElse _dsnCacheToe.Count = 0 OrElse
           _dsnCacheVerts Is Nothing OrElse _dsnCacheVerts.Count < 2 Then Return False
        Dim groups As List(Of SlopeGroup) = _dsnCacheGroups
        If groups Is Nothing OrElse groups.Count = 0 Then groups = DsnGroupsFromCache(_dsnCacheFaces)
        ' 坡口点投影桩号只算一次，避免每个边坡段重复投影
        Dim toeSta As New List(Of Double())()
        For Each ln As List(Of Point3d) In _dsnCacheToe
            If ln Is Nothing Then
                toeSta.Add(New Double() {})
                Continue For
            End If
            Dim arr(ln.Count - 1) As Double
            For i As Integer = 0 To ln.Count - 1
                Dim s As Double = 0.0, off As Double = 0.0
                NearestOnAxis(_dsnCacheVerts, ln(i).X, ln(i).Y, s, off)
                arr(i) = s
            Next
            toeSta.Add(arr)
        Next
        For Each g As SlopeGroup In groups
            Dim axisSeg As List(Of Point2d) = DsnAxisBetweenStations(_dsnCacheVerts, g.StartStation, g.EndStation)
            If axisSeg Is Nothing OrElse axisSeg.Count < 2 Then Continue For
            Dim runs As New List(Of List(Of Point3d))()
            For li As Integer = 0 To _dsnCacheToe.Count - 1
                Dim ln As List(Of Point3d) = _dsnCacheToe(li)
                If ln Is Nothing OrElse ln.Count < 2 Then Continue For
                Dim run As New List(Of Point3d)()
                For i As Integer = 0 To ln.Count - 1
                    Dim s As Double = toeSta(li)(i)
                    If s >= g.StartStation - 0.05 AndAlso s <= g.EndStation + 0.05 Then
                        run.Add(ln(i))
                    Else
                        If run.Count >= 2 Then runs.Add(run)
                        run = New List(Of Point3d)()
                    End If
                Next
                If run.Count >= 2 Then runs.Add(run)
            Next
            If runs.Count = 0 Then Continue For
            ' 每段边坡只取一条主坡口线做外范围，封口线只在它的两端生成；
            ' 其余闭合坡口圈作为孔洞保留。不能再给每个分支都生成闭合环，否则凹点附近会多出封口线。
            Dim best As List(Of Point3d) = Nothing
            Dim bestLen As Double = -1.0
            For Each run As List(Of Point3d) In runs
                If run.Count < 2 OrElse DsnToeRunLength(run) < 0.01 Then Continue For
                If run.Count >= 3 AndAlso run(0).DistanceTo(run(run.Count - 1)) <= 0.05 Then
                    Dim hr As New List(Of Double())()
                    For Each p As Point3d In run : hr.Add(New Double() {p.X, p.Y}) : Next
                    holes.Add(hr)
                    Continue For
                End If
                Dim len As Double = DsnToeRunLength(run)
                If len > bestLen Then bestLen = len : best = run
            Next
            If best Is Nothing OrElse best.Count < 2 Then Continue For
            ' 坡口线方向调成与纵线段相反（纵线段 s0→s1，坡口线 s1→s0），闭合时最后一笔自然封口
            Dim sb As Double = 0.0, se As Double = 0.0, dummy As Double = 0.0
            NearestOnAxis(_dsnCacheVerts, best(0).X, best(0).Y, sb, dummy)
            NearestOnAxis(_dsnCacheVerts, best(best.Count - 1).X, best(best.Count - 1).Y, se, dummy)
            If sb < se Then best.Reverse()
            Dim runAxis As List(Of Point2d) = DsnAxisBetweenStations(_dsnCacheVerts,
                Math.Min(sb, se), Math.Max(sb, se))
            If runAxis Is Nothing OrElse runAxis.Count < 2 Then runAxis = axisSeg
            ' 封口线：边坡起止处设计纵线与坡口线不重合时，从纵线端点沿处截面向坡口线封口。
            ' 当前把设计纵线段取到边坡段的起止桩号，坡口线方向调到高桩号→低桩号，再在两端封口。
            If closureLines IsNot Nothing Then
                Dim pEnd As Point2d = axisSeg(axisSeg.Count - 1), pStart As Point2d = axisSeg(0)
                Dim tEnd As Point3d = best(0), tStart As Point3d = best(best.Count - 1)
                If Math.Abs(pEnd.X - tEnd.X) + Math.Abs(pEnd.Y - tEnd.Y) > 1.0E-8 Then
                    closureLines.Add(New List(Of Double()) From {
                        New Double() {pEnd.X, pEnd.Y}, New Double() {tEnd.X, tEnd.Y}})
                End If
                If Math.Abs(pStart.X - tStart.X) + Math.Abs(pStart.Y - tStart.Y) > 1.0E-8 Then
                    closureLines.Add(New List(Of Double()) From {
                        New Double() {tStart.X, tStart.Y}, New Double() {pStart.X, pStart.Y}})
                End If
            End If
            Dim ring As New List(Of Double())()
            For Each p As Point2d In axisSeg
                If ring.Count = 0 OrElse Math.Abs(ring(ring.Count - 1)(0) - p.X) > 1.0E-8 OrElse
                   Math.Abs(ring(ring.Count - 1)(1) - p.Y) > 1.0E-8 Then
                    ring.Add(New Double() {p.X, p.Y})
                End If
            Next
            For Each p As Point3d In best
                If ring.Count = 0 OrElse Math.Abs(ring(ring.Count - 1)(0) - p.X) > 1.0E-8 OrElse
                   Math.Abs(ring(ring.Count - 1)(1) - p.Y) > 1.0E-8 Then
                    ring.Add(New Double() {p.X, p.Y})
                End If
            Next
            If ring.Count >= 3 Then outer.Add(ring)
        Next
        Return outer.Count > 0
    End Function

    Private Shared Function DsnToeRunLength(run As List(Of Point3d)) As Double
        Dim len As Double = 0.0
        For k As Integer = 1 To run.Count - 1
            len += Math.Sqrt((run(k).X - run(k - 1).X) ^ 2 + (run(k).Y - run(k - 1).Y) ^ 2)
        Next
        Return len
    End Function

    ''' <summary>同一边坡编号/级别/部位/挖填 的特征线段集合。</summary>
    Private Class DsnFeatureBucket
        Public Face As DesignFace
        Public Level As Integer
        Public IsBerm As Boolean
        Public Segs As New List(Of DsnFeatureSeg)()
    End Class

    ''' <summary>特征边来源：两端点 + 所属设计面编号（用于保护不同面交界处的真实转折点）。</summary>
    Private Class DsnFeatureSeg
        Public A As Point3d
        Public B As Point3d
        Public FaceId As Integer
    End Class

    ''' <summary>点到坡口线折线的最近距离；没有坡口线时返回 -1。</summary>
    Private Shared Function DistToToe(p As Point3d, toe As List(Of List(Of Point3d))) As Double
        If toe Is Nothing Then Return -1.0
        Dim best As Double = Double.MaxValue
        For Each ln As List(Of Point3d) In toe
            If ln Is Nothing Then Continue For
            For i As Integer = 0 To ln.Count - 2
                Dim a As Point3d = ln(i), b As Point3d = ln(i + 1)
                Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y, dz As Double = b.Z - a.Z
                Dim l2 As Double = dx * dx + dy * dy + dz * dz
                Dim u As Double = 0.0
                If l2 > 1.0E-14 Then
                    u = ((p.X - a.X) * dx + (p.Y - a.Y) * dy + (p.Z - a.Z) * dz) / l2
                    u = Math.Max(0.0, Math.Min(1.0, u))
                End If
                Dim qx As Double = a.X + dx * u, qy As Double = a.Y + dy * u, qz As Double = a.Z + dz * u
                Dim d As Double = Math.Sqrt((p.X - qx) ^ 2 + (p.Y - qy) ^ 2 + (p.Z - qz) ^ 2)
                If d < best Then best = d
            Next
        Next
        Return If(best = Double.MaxValue, -1.0, best)
    End Function

    ''' <summary>
    ''' 边坡线/马道线是从裁剪面片边界反推的，自由端可能停在坡口线旁边。
    ''' 在端点容差内吸附到坡口线，保证马道线/边坡线和坡口线在交地处真正相交。
    ''' </summary>
    Private Shared Sub SnapFeatureChainEndsToToe(chain As List(Of Point3d),
                                                 toe As List(Of List(Of Point3d)),
                                                 tol As Double)
        If chain Is Nothing OrElse chain.Count < 2 OrElse toe Is Nothing Then Return
        Dim p0 As Point3d = New Point3d(0, 0, 0), p1 As Point3d = New Point3d(0, 0, 0)
        If TrySnapPointToToe(chain(0), toe, tol, p0) Then chain(0) = p0
        If TrySnapPointToToe(chain(chain.Count - 1), toe, tol, p1) Then chain(chain.Count - 1) = p1
    End Sub

    Private Shared Function TrySnapPointToToe(p As Point3d, toe As List(Of List(Of Point3d)),
                                             tol As Double, ByRef best As Point3d) As Boolean
        If toe Is Nothing Then Return False
        Dim bestD2 As Double = tol * tol
        Dim found As Boolean = False
        best = p
        For Each ln As List(Of Point3d) In toe
            If ln Is Nothing Then Continue For
            For i As Integer = 0 To ln.Count - 2
                Dim a As Point3d = ln(i), b As Point3d = ln(i + 1)
                Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y, dz As Double = b.Z - a.Z
                Dim l2 As Double = dx * dx + dy * dy + dz * dz
                Dim u As Double = 0.0
                If l2 > 1.0E-14 Then
                    u = ((p.X - a.X) * dx + (p.Y - a.Y) * dy + (p.Z - a.Z) * dz) / l2
                    u = Math.Max(0.0, Math.Min(1.0, u))
                End If
                Dim q As New Point3d(a.X + dx * u, a.Y + dy * u, a.Z + dz * u)
                Dim d2 As Double = (p.X - q.X) ^ 2 + (p.Y - q.Y) ^ 2 + (p.Z - q.Z) ^ 2
                If d2 < bestD2 Then
                    bestD2 = d2
                    best = q
                    found = True
                End If
            Next
        Next
        Return found
    End Function

    ''' <summary>
    ''' <summary>
    ''' 原放坡逻辑：从最终裁剪 Patch3 的边界提取边坡线/马道线。
    ''' 凸点斜角处由 Patch3 边界决定，不能改用设计面断点线代替。
    ''' </summary>
    Private Shared Function BuildDsnFeatureBucketsFromPatches(patches As List(Of Patch3),
                                                              faces As List(Of DesignFace)) As Dictionary(Of String, DsnFeatureBucket)
        Dim buckets As New Dictionary(Of String, DsnFeatureBucket)()
        If patches Is Nothing OrElse faces Is Nothing Then Return buckets
        Dim byId As New Dictionary(Of Integer, DesignFace)()
        For Each f As DesignFace In faces : byId(f.Id) = f : Next
        For Each f As DesignFace In faces
            If f.Kind <> 0 OrElse f.IsField OrElse f.Vb Is Nothing OrElse f.Vb.Length < 2 Then Continue For
            Dim startK As Integer = If(f.HasStartExt, 2, 1)
            Dim startIdx As Integer = If(f.HasStartExt, 1, 0)
            For i As Integer = startK To f.Vb.Length - 2
                Dim v As Double = f.Vb(i)
                Dim n As Integer = i - startIdx
                Dim isBerm As Boolean = (n Mod 2 = 0)
                Dim level As Integer = If(isBerm, n \ 2, (n + 1) \ 2)
                Dim key As String = f.GroupNo.ToString() & "|" & level & "|" & If(isBerm, "1", "0") & "|" & If(f.IsCut, "1", "0")
                For Each q As Patch3 In patches
                    If q.Strip <> f.Id OrElse (q.Band <> i - 1 AndAlso q.Band <> i) Then Continue For
                    Dim tris As New List(Of Point3d())()
                    tris.Add(New Point3d() {q.P0, q.P1, q.P2})
                    If q.Quad Then tris.Add(New Point3d() {q.P0, q.P2, q.P3})
                    For Each tri As Point3d() In tris
                        For k As Integer = 0 To 2
                            Dim a As Point3d = tri(k), b As Point3d = tri((k + 1) Mod 3)
                            Dim ta As Double = 0.0, va As Double = 0.0, tb As Double = 0.0, vb As Double = 0.0
                            PlanParamOf(f, a.X, a.Y, ta, va)
                            PlanParamOf(f, b.X, b.Y, tb, vb)
                            If Math.Abs(va - v) > 0.0001 OrElse Math.Abs(vb - v) > 0.0001 OrElse a.DistanceTo(b) <= 1.0E-6 Then Continue For
                            Dim bkt As DsnFeatureBucket = Nothing
                            If Not buckets.TryGetValue(key, bkt) Then
                                bkt = New DsnFeatureBucket() With {.Face = f, .Level = level, .IsBerm = isBerm}
                                buckets(key) = bkt
                            End If
                            bkt.Segs.Add(New DsnFeatureSeg() With {.A = a, .B = b, .FaceId = f.Id})
                        Next
                    Next
                Next
            Next
        Next
        Return buckets
    End Function

    ''' <summary>
    ''' 直接从设计面的坡型断点线生成边坡线/马道线，并与坡口线显式求交。
    ''' </summary>
    Private Function BuildDsnFeatureBucketsFromFaces(faces As List(Of DesignFace),
                                                     toe As List(Of List(Of Point3d)),
                                                     diag As System.Text.StringBuilder) As Dictionary(Of String, DsnFeatureBucket)
        Dim buckets As New Dictionary(Of String, DsnFeatureBucket)()
        If faces Is Nothing Then Return buckets
        For Each f As DesignFace In faces
            If f.Kind <> 0 OrElse f.IsField OrElse f.Vb Is Nothing OrElse f.Vb.Length < 2 Then Continue For
            Dim nSeg As Integer = 0, nNoGnd As Integer = 0, nOutside As Integer = 0
            Dim startK As Integer = If(f.HasStartExt, 2, 1)
            Dim offK As Integer = If(f.HasStartExt, 1, 0)
            Dim wS As Double() = Nothing, wE As Double() = Nothing
            Dim cS As Point3d = EndCross(f, faces, True, wS)
            Dim cE As Point3d = EndCross(f, faces, False, wE)
            Dim nxs As Double = f.Nx * f.Side, nys As Double = f.Ny * f.Side
            Dim cosS As Double = nxs * wS(0) + nys * wS(1)
            If Math.Abs(cosS) < 0.2 Then cosS = If(cosS < 0.0, -0.2, 0.2)
            Dim cosE As Double = nxs * wE(0) + nys * wE(1)
            If Math.Abs(cosE) < 0.2 Then cosE = If(cosE < 0.0, -0.2, 0.2)
            Dim ts0 As Double = (cS.X - f.Px) * f.Ux + (cS.Y - f.Py) * f.Uy
            Dim te0 As Double = (cE.X - f.Px) * f.Ux + (cE.Y - f.Py) * f.Uy
            Dim alS As Double = (wS(0) * f.Ux + wS(1) * f.Uy) / cosS
            Dim alE As Double = (wE(0) * f.Ux + wE(1) * f.Uy) / cosE
            For k As Integer = startK To f.Vb.Length - 2
                Dim vBreak As Double = f.Vb(k)
                Dim rel As Integer = k - offK
                Dim isBerm As Boolean = (rel Mod 2 = 0)
                Dim level As Integer = If(isBerm, rel \ 2, (rel + 1) \ 2)
                Dim key As String = f.GroupNo.ToString() & "|" & level.ToString() & "|" &
                                    If(isBerm, "1", "0") & "|" & If(f.IsCut, "1", "0") & "|" & f.Side.ToString()
                Dim b As DsnFeatureBucket = Nothing
                If Not buckets.TryGetValue(key, b) Then
                    b = New DsnFeatureBucket() With {.Face = f, .Level = level, .IsBerm = isBerm}
                    buckets(key) = b
                End If
                Dim tS As Double = ts0 + alS * vBreak
                Dim tE As Double = te0 + alE * vBreak
                ' 断点线取两端截面之间的范围；高级放坡的侧向延伸片仍属于本段 XS，
                ' 按带取相邻两带的延伸量最大值（同 BuildBasePlanarPieces），一并取到延伸后的端边。
                Dim nb As Integer = f.Vb.Length - 1
                Dim extS As Double = 0.0, extE As Double = 0.0
                If f.AdvExtStart IsNot Nothing AndAlso f.AdvExtStart.Length >= nb Then
                    extS = If(k = 0, f.AdvExtStart(0), Math.Max(f.AdvExtStart(k - 1), f.AdvExtStart(k)))
                End If
                If f.AdvExtEnd IsNot Nothing AndAlso f.AdvExtEnd.Length >= nb Then
                    extE = If(k = 0, f.AdvExtEnd(0), Math.Max(f.AdvExtEnd(k - 1), f.AdvExtEnd(k)))
                End If
                tS -= extS : tE += extE
                If Math.Abs(tE - tS) < 1.0E-7 Then Continue For
                Dim rawA As Point3d = FacePt(f, tS, vBreak)
                Dim rawB As Point3d = FacePt(f, tE, vBreak)
                Dim cuts As New List(Of Tuple(Of Double, Point3d))()
                cuts.Add(Tuple.Create(0.0, rawA))
                cuts.Add(Tuple.Create(1.0, rawB))
                If toe IsNot Nothing Then
                    For Each ln As List(Of Point3d) In toe
                        If ln Is Nothing OrElse ln.Count < 2 Then Continue For
                        For i As Integer = 0 To ln.Count - 2
                            Dim u As Double = 0.0, vt As Double = 0.0
                            If SegmentIntersectParam(rawA.X, rawA.Y, rawB.X, rawB.Y,
                                                     ln(i).X, ln(i).Y, ln(i + 1).X, ln(i + 1).Y, u, vt) Then
                                If u > 1.0E-7 AndAlso u < 1.0 - 1.0E-7 Then
                                    Dim q As Point3d = New Point3d(
                                        ln(i).X + (ln(i + 1).X - ln(i).X) * vt,
                                        ln(i).Y + (ln(i + 1).Y - ln(i).Y) * vt,
                                        ln(i).Z + (ln(i + 1).Z - ln(i).Z) * vt)
                                    cuts.Add(Tuple.Create(u, q))
                                End If
                            End If
                        Next
                    Next
                End If
                cuts.Sort(Function(a, b2) a.Item1.CompareTo(b2.Item1))
                ' 交点去重，保留靠坡口线的点。
                Dim clean As New List(Of Tuple(Of Double, Point3d))()
                For Each cut As Tuple(Of Double, Point3d) In cuts
                    If clean.Count = 0 OrElse Math.Abs(cut.Item1 - clean(clean.Count - 1).Item1) > 1.0E-7 Then
                        clean.Add(cut)
                    End If
                Next
                For i As Integer = 0 To clean.Count - 2
                    Dim u0 As Double = clean(i).Item1, u1 As Double = clean(i + 1).Item1
                    If u1 - u0 < 1.0E-7 Then Continue For
                    Dim tm As Double = tS + (tE - tS) * ((u0 + u1) * 0.5)
                    Dim pm As Point3d = FacePt(f, tm, vBreak)
                    If _model Is Nothing Then Continue For
                    Dim g As Double? = _model.ElevateAtD(pm.X, pm.Y, False)
                    If Not g.HasValue OrElse Double.IsNaN(g.Value) Then
                        nNoGnd += 1
                        Continue For
                    End If
                    Dim valid As Boolean
                    If f.IsCut Then
                        valid = pm.Z <= g.Value + 0.05
                    Else
                        valid = pm.Z >= g.Value - 0.05
                    End If
                    If Not valid Then
                        nOutside += 1
                        Continue For
                    End If
                    Dim pA As Point3d = clean(i).Item2, pB As Point3d = clean(i + 1).Item2
                    If pA.DistanceTo(pB) <= 1.0E-6 Then Continue For
                    nSeg += 1
                    b.Segs.Add(New DsnFeatureSeg() With {.A = pA, .B = pB, .FaceId = f.Id})
                Next
            Next
            If diag IsNot Nothing Then
                diag.AppendLine("featFace id=" & f.Id & " group=" & f.GroupNo & " " & If(f.IsCut, "挖", "填") &
                                " side=" & f.Side & " segs=" & nSeg & " dropNoGnd=" & nNoGnd & " dropOutside=" & nOutside)
            End If
        Next
        Return buckets
    End Function

    ''' <summary>二维线段求交：返回交点沿第一段参数 u 和沿第二段参数 v（均在 0..1）。</summary>
    Private Shared Function SegmentIntersectParam(ax As Double, ay As Double, bx As Double, by As Double,
                                                  cx As Double, cy As Double, dx As Double, dy As Double,
                                                  ByRef u As Double, ByRef v As Double) As Boolean
        Dim rX As Double = bx - ax, rY As Double = by - ay
        Dim sX As Double = dx - cx, sY As Double = dy - cy
        Dim den As Double = rX * sY - rY * sX
        If Math.Abs(den) < 1.0E-12 Then Return False
        Dim qx As Double = cx - ax, qy As Double = cy - ay
        u = (qx * sY - qy * sX) / den
        v = (qx * rY - qy * rX) / den
        Return u >= -1.0E-9 AndAlso u <= 1.0 + 1.0E-9 AndAlso
               v >= -1.0E-9 AndAlso v <= 1.0 + 1.0E-9
    End Function

    ''' <summary>
    ''' 从 TOEDSN 缓存的裁剪面片边界提取边坡线/马道线：
    '''   · 棱柱面 + 圆角锥面统一提取坡型断点处的有效边界边；
    '''   · 同一组（边坡/级别/部位/挖填）的短边去重并首尾接成连续三维多段线；
    '''   · 写到标准图层 HW_地形剖切_边坡线 / HW_地形剖切_马道线，写 TagLevelLine XData；
    '''   · 同时回填 dt_plan_line / dt_plan_node，供 BSPLN 平面布置图直接读取，
    '''     下游按三维线与 XData 切线的命令可直接使用，无需 BERMOFF 偏移法。
    ''' </summary>
    Private Sub DrawDsnFeatureLines(ed As Editor, db As Database)
        If _dsnCachePatches Is Nothing OrElse _dsnCacheFaces Is Nothing Then Return
        ' 从设计面坡型断点线直接生成，再与坡口线显式求交；不再从 Patch3 边界反推。
        ' 诊断：边坡线/马道线从设计曲面提取，理论上端点必然落在坡口线上；
        ' 逐条量端点到坡口线的最近距离，未落上的打 !! 标记，可直接定位到组/级别/端别。
        Dim fdiag As New System.Text.StringBuilder()
        Dim buckets As Dictionary(Of String, DsnFeatureBucket) =
            BuildDsnFeatureBucketsFromFaces(_dsnCacheFaces, _dsnCacheToe, fdiag)
        _planLinesDt = NewPlanLineTable()
        _planNodesDt = NewPlanNodeTable()
        Dim nSlope As Integer = 0, nBerm As Integer = 0, lineNo As Integer = 0
        Dim nMiss As Integer = 0
        Using tr As Transaction = db.TransactionManager.StartTransaction()
            Dim btr As BlockTableRecord = CType(tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite), BlockTableRecord)
            Dim lidSlope As ObjectId = TextHelper.EnsureLayer(db, tr, SLOPE_LINE_LAYER, CUT_ACI)
            Dim lidBerm As ObjectId = TextHelper.EnsureLayer(db, tr, BERM_LINE_LAYER, CUT_ACI)
            ClearToeLayer(tr, btr, lidSlope)
            ClearToeLayer(tr, btr, lidBerm)
            XDataHelper.EnsureRegApp(db, tr, CUT_XDATA_APP)
            For Each b As DsnFeatureBucket In buckets.Values
                Dim f As DesignFace = b.Face
                Dim g As New SlopeGroup() With {.No = f.GroupNo, .Type = f.GroupType, .Name = f.GroupName}
                Dim aci As Short = If(f.IsCut, CUT_ACI, FILL_ACI)
                Dim layerId As ObjectId = If(b.IsBerm, lidBerm, lidSlope)
                For Each chain As List(Of Point3d) In ChainDsnFeatureSegments(b.Segs, 0.01)
                    If chain.Count < 2 Then Continue For
                    Dim col As New Point3dCollection()
                    For Each p As Point3d In chain : col.Add(p) : Next
                    Dim pl3 As New Polyline3d(Poly3dType.SimplePoly, col, False)
                    pl3.LayerId = layerId
                    pl3.ColorIndex = aci
                    btr.AppendEntity(pl3)
                    tr.AddNewlyCreatedDBObject(pl3, True)
                    TagLevelLine(pl3, g, b.Level, b.IsBerm)
                    lineNo += 1
                    ' 回填平面线表，BSPLN 可直接读取
                    Dim pts2 As New List(Of Point2d)()
                    Dim zs(chain.Count - 1) As Double, ss(chain.Count - 1) As Double
                    Dim acc As Double = 0.0
                    For i As Integer = 0 To chain.Count - 1
                        pts2.Add(New Point2d(chain(i).X, chain(i).Y))
                        zs(i) = chain(i).Z
                        If i > 0 Then
                            acc += Math.Sqrt((chain(i).X - chain(i - 1).X) ^ 2 + (chain(i).Y - chain(i - 1).Y) ^ 2)
                        End If
                        ss(i) = acc
                    Next
                    Dim ord As Integer = If(b.IsBerm, 2 * b.Level, 2 * b.Level - 1)
                    AddPlanNodes(If(b.IsBerm, "Berme", "Slope"), b.Level, Not f.IsCut, lineNo,
                                 pts2, zs, ss, f.GroupNo, ord)
                    AddPlanLine(f.GroupNo, If(b.IsBerm, "马道", "边坡"), b.Level, ord, Not f.IsCut,
                                lineNo, pts2, zs, ss)
                    If b.IsBerm Then nBerm += 1 Else nSlope += 1
                    Dim c0 As Point3d = chain(0), c1 As Point3d = chain(chain.Count - 1)
                    Dim d0 As Double = DistToToe(c0, _dsnCacheToe), d1 As Double = DistToToe(c1, _dsnCacheToe)
                    ' 端点只给桩号和坐标：bucket 按「组/级别/部位/挖填」分组，不分棱柱面与圆角锥面，
                    ' 拿 b.Face 的参数域去投影锥面顶点会算出负偏距，误导排查。
                    Dim st0 As Double = StationOnAxis(_dsnCacheVerts, c0.X, c0.Y)
                    Dim st1 As Double = StationOnAxis(_dsnCacheVerts, c1.X, c1.Y)
                    Dim miss As Boolean = d0 > 0.05 OrElse d1 > 0.05
                    If miss Then nMiss += 1
                    fdiag.AppendLine(If(miss, "!! ", "   ") & "line=" & lineNo & " group=" & f.GroupNo &
                                     " level=" & b.Level & If(b.IsBerm, " 马道", " 边坡") & If(f.IsCut, " 挖", " 填") &
                                     " face=" & f.Id & " pts=" & chain.Count &
                                     " S(sta=" & st0.ToString("F3") & " xy=" & c0.X.ToString("F3") & "," & c0.Y.ToString("F3") &
                                     " dToe=" & d0.ToString("F3") & ")" &
                                     " E(sta=" & st1.ToString("F3") & " xy=" & c1.X.ToString("F3") & "," & c1.Y.ToString("F3") &
                                     " dToe=" & d1.ToString("F3") & ")")
                Next
            Next
            tr.Commit()
        End Using
        fdiag.Insert(0, "=== 特征线诊断（从设计曲面提取）=== 边坡线 " & nSlope & " 条、马道线 " & nBerm &
                        " 条，端点未落在坡口线上 " & nMiss & " 条" & vbLf)
        WriteSlopeDiag(ed, fdiag.ToString(), "feat_diag.txt", "特征线")
        If Not _dsnSilent Then
            ed.WriteMessage(vbLf & prefix_name & "特征线已落图（三维多段线 + XData）：边坡线 " & nSlope & " 条（" &
                            SLOPE_LINE_LAYER & "）、马道线 " & nBerm & " 条（" & BERM_LINE_LAYER &
                            "）；dt_plan_line/dt_plan_node 已回填，BSELV/BSPLN 可直接使用。")
        End If
        _dsnPlanReady = True
        _dsnPlanLinesObj = _planLinesDt
        _dsnPlanNodesObj = _planNodesDt
        Try
            _dsnPlanDbPtr = db.UnmanagedObject
        Catch
            _dsnPlanDbPtr = IntPtr.Zero
        End Try
    End Sub

    ''' <summary>
    ''' 按 TOEDSN 缓存的设计曲面重新生成并回填 dt_plan_line / dt_plan_node（不落图）。
    ''' 供 BSPLN 在 BERMOFF 等旧命令覆盖了平面线表后，仍以 TOEDSN 提取的特征线为准。
    ''' </summary>
    Friend Function EnsureDsnPlanLineTables() As Boolean
        If Not DsnCacheBelongsToActiveDoc() Then Return False
        If _dsnCachePatches Is Nothing OrElse _dsnCacheFaces Is Nothing Then Return False
        If _dsnPlanReady AndAlso _dsnPlanLinesObj Is _planLinesDt AndAlso _dsnPlanNodesObj Is _planNodesDt Then
            Return _planLinesDt IsNot Nothing AndAlso _planLinesDt.Rows.Count > 0
        End If
        Dim buckets As Dictionary(Of String, DsnFeatureBucket) =
            BuildDsnFeatureBucketsFromFaces(_dsnCacheFaces, _dsnCacheToe, Nothing)
        _planLinesDt = NewPlanLineTable()
        _planNodesDt = NewPlanNodeTable()
        Dim lineNo As Integer = 0
        For Each b As DsnFeatureBucket In buckets.Values
            Dim f As DesignFace = b.Face
            For Each chain As List(Of Point3d) In ChainDsnFeatureSegments(b.Segs, 0.01)
                If chain.Count < 2 Then Continue For
                lineNo += 1
                Dim pts2 As New List(Of Point2d)()
                Dim zs(chain.Count - 1) As Double, ss(chain.Count - 1) As Double
                Dim acc As Double = 0.0
                For i As Integer = 0 To chain.Count - 1
                    pts2.Add(New Point2d(chain(i).X, chain(i).Y))
                    zs(i) = chain(i).Z
                    If i > 0 Then
                        acc += Math.Sqrt((chain(i).X - chain(i - 1).X) ^ 2 + (chain(i).Y - chain(i - 1).Y) ^ 2)
                    End If
                    ss(i) = acc
                Next
                Dim ord As Integer = If(b.IsBerm, 2 * b.Level, 2 * b.Level - 1)
                AddPlanNodes(If(b.IsBerm, "Berme", "Slope"), b.Level, Not f.IsCut, lineNo,
                             pts2, zs, ss, f.GroupNo, ord)
                AddPlanLine(f.GroupNo, If(b.IsBerm, "马道", "边坡"), b.Level, ord, Not f.IsCut,
                            lineNo, pts2, zs, ss)
            Next
        Next
        _dsnPlanReady = True
        _dsnPlanLinesObj = _planLinesDt
        _dsnPlanNodesObj = _planNodesDt
        _dsnPlanDbPtr = _dsnCacheDbPtr
        Return lineNo > 0
    End Function

    ''' <summary>三维点量化键（1mm）用于特征边去重。</summary>
    Private Shared Function FeaturePtKey(p As Point3d) As String
        Return CLng(Math.Round(p.X * 1000.0)).ToString() & "," &
               CLng(Math.Round(p.Y * 1000.0)).ToString() & "," &
               CLng(Math.Round(p.Z * 1000.0)).ToString()
    End Function

    ''' <summary>
    ''' 同组特征线段去重后首尾接成连续三维多段线；不连续段各自成线。
    ''' 不同设计面交界处的节点标为受保护点，化简时绝不删除，避免简化掉真实转折点。
    ''' </summary>
    Private Shared Function ChainDsnFeatureSegments(segs As List(Of DsnFeatureSeg), tol As Double) As List(Of List(Of Point3d))
        Dim res As New List(Of List(Of Point3d))()
        Dim uniq As New Dictionary(Of String, DsnFeatureSeg)()
        For Each s As DsnFeatureSeg In segs
            If s.A.DistanceTo(s.B) <= 1.0E-6 Then Continue For
            Dim k1 As String = FeaturePtKey(s.A), k2 As String = FeaturePtKey(s.B)
            Dim key As String = If(String.CompareOrdinal(k1, k2) <= 0, k1 & "|" & k2, k2 & "|" & k1)
            If Not uniq.ContainsKey(key) Then uniq(key) = s
        Next
        Dim list As New List(Of DsnFeatureSeg)()
        For Each s As DsnFeatureSeg In uniq.Values : list.Add(s) : Next
        ' 同一端点若被两个不同设计面的边共用，说明那里是面交界的真实转折/接缝，化简时必须保留
        Dim endFaces As New Dictionary(Of String, HashSet(Of Integer))()
        For Each s As DsnFeatureSeg In list
            For Each p As Point3d In New Point3d() {s.A, s.B}
                Dim k As String = FeaturePtKey(p)
                Dim hs As HashSet(Of Integer) = Nothing
                If Not endFaces.TryGetValue(k, hs) Then
                    hs = New HashSet(Of Integer)()
                    endFaces(k) = hs
                End If
                hs.Add(s.FaceId)
            Next
        Next
        Dim protectedKeys As New HashSet(Of String)()
        For Each kv As KeyValuePair(Of String, HashSet(Of Integer)) In endFaces
            If kv.Value.Count > 1 Then protectedKeys.Add(kv.Key)
        Next
        Dim used(list.Count - 1) As Boolean
        For i As Integer = 0 To list.Count - 1
            If used(i) Then Continue For
            used(i) = True
            Dim chain As New List(Of Point3d)()
            chain.Add(list(i).A) : chain.Add(list(i).B)
            Dim grew As Boolean = True
            While grew
                grew = False
                For j As Integer = 0 To list.Count - 1
                    If used(j) Then Continue For
                    Dim a As Point3d = list(j).A, b As Point3d = list(j).B
                    If chain(chain.Count - 1).DistanceTo(a) <= tol Then
                        chain.Add(b) : used(j) = True : grew = True : Exit For
                    ElseIf chain(chain.Count - 1).DistanceTo(b) <= tol Then
                        chain.Add(a) : used(j) = True : grew = True : Exit For
                    End If
                Next
                If grew Then Continue While
                For j As Integer = 0 To list.Count - 1
                    If used(j) Then Continue For
                    Dim a As Point3d = list(j).A, b As Point3d = list(j).B
                    If chain(0).DistanceTo(a) <= tol Then
                        chain.Insert(0, b) : used(j) = True : grew = True : Exit For
                    ElseIf chain(0).DistanceTo(b) <= tol Then
                        chain.Insert(0, a) : used(j) = True : grew = True : Exit For
                    End If
                Next
            End While
            res.Add(NormalizeFeatureChain(SimplifyDsnFeatureChain(chain, 0.002, protectedKeys)))
        Next
        Return res
    End Function

    ''' <summary>
    ''' 清理 A→B→A 这种只有两个不同点的退化折返特征线；它实际是同一条线画了往返，
    ''' 会让示坡线在两侧都出齿，也会让平面遮罩边界出现回折。
    ''' </summary>
    Private Shared Function NormalizeFeatureChain(chain As List(Of Point3d)) As List(Of Point3d)
        Dim res As New List(Of Point3d)()
        If chain Is Nothing Then Return res
        For Each p As Point3d In chain
            If res.Count = 0 OrElse res(res.Count - 1).DistanceTo(p) > 1.0E-7 Then res.Add(p)
        Next
        If res.Count >= 3 Then
            Dim openLen As Double = 0.0
            For i As Integer = 1 To res.Count - 1
                openLen += res(i - 1).DistanceTo(res(i))
            Next
            Dim endGap As Double = res(0).DistanceTo(res(res.Count - 1))
            If openLen > 1.0E-6 AndAlso endGap <= Math.Max(0.05, openLen * 0.005) Then
                Dim area2 As Double = 0.0
                For i As Integer = 0 To res.Count - 1
                    Dim a As Point3d = res(i), b As Point3d = res((i + 1) Mod res.Count)
                    area2 += a.X * b.Y - b.X * a.Y
                Next
                If Math.Abs(area2) * 0.5 <= openLen * openLen * 0.01 Then
                    Dim far As Integer = 0, farD As Double = -1.0
                    For i As Integer = 1 To res.Count - 1
                        Dim d As Double = res(0).DistanceTo(res(i))
                        If d > farD Then farD = d : far = i
                    Next
                    If far > 0 Then
                        Return New List(Of Point3d) From {res(0), res(far)}
                    End If
                End If
            End If
        End If
        Return res
    End Function

    ''' <summary>
    ''' 特征线化简（Douglas-Peucker，三维点到线段距离）：
    ''' 对整条连续多段线一次求最大偏离再递归拆分，保证被删掉的任一节点到最终折线的距离都不超过 tol，
    ''' 不会像逐点相邻三点删除那样在很平缓的圆弧上累积误差。端点、方向变化点自然保留；
    ''' 面片分解产生的共线点（误差 &lt; 1mm）全部去掉，圆角弧段只在弦高超过 tol 时保留节点。
    ''' </summary>
    Private Shared Function SimplifyDsnFeatureChain(chain As List(Of Point3d), tol As Double,
                                                    protectedKeys As HashSet(Of String)) As List(Of Point3d)
        If chain Is Nothing OrElse chain.Count <= 2 Then Return chain
        ' 先按受保护节点分段，每段各自做 Douglas-Peucker；保护点（面交界/端点）一颗不删
        Dim cuts As New List(Of Integer)()
        cuts.Add(0)
        For i As Integer = 1 To chain.Count - 2
            If protectedKeys IsNot Nothing AndAlso protectedKeys.Contains(FeaturePtKey(chain(i))) Then cuts.Add(i)
        Next
        cuts.Add(chain.Count - 1)
        Dim res As New List(Of Point3d)()
        res.Add(chain(0))
        For c As Integer = 0 To cuts.Count - 2
            Dim a As Integer = cuts(c), b As Integer = cuts(c + 1)
            If b > a + 1 Then SimplifyDsnRange(chain, a, b, tol, res)
            res.Add(chain(b))
        Next
        Dim clean As New List(Of Point3d)()
        For Each p As Point3d In res
            If clean.Count = 0 OrElse clean(clean.Count - 1).DistanceTo(p) > 1.0E-7 Then clean.Add(p)
        Next
        Return clean
    End Function

    Private Shared Sub SimplifyDsnRange(pts As List(Of Point3d), a As Integer, b As Integer,
                                        tol As Double, outPts As List(Of Point3d))
        If b <= a + 1 Then Return
        Dim maxD As Double = -1.0, idx As Integer = -1
        For i As Integer = a + 1 To b - 1
            Dim d As Double = DsnPointToSeg3D(pts(i), pts(a), pts(b))
            If d > maxD Then maxD = d : idx = i
        Next
        If maxD > tol Then
            SimplifyDsnRange(pts, a, idx, tol, outPts)
            outPts.Add(pts(idx))
            SimplifyDsnRange(pts, idx, b, tol, outPts)
        End If
    End Sub

    Private Shared Function DsnPointToSeg3D(p As Point3d, a As Point3d, b As Point3d) As Double
        Dim dx As Double = b.X - a.X, dy As Double = b.Y - a.Y, dz As Double = b.Z - a.Z
        Dim len2 As Double = dx * dx + dy * dy + dz * dz
        If len2 <= 1.0E-16 Then Return p.DistanceTo(a)
        Dim t As Double = ((p.X - a.X) * dx + (p.Y - a.Y) * dy + (p.Z - a.Z) * dz) / len2
        If t < 0.0 Then t = 0.0
        If t > 1.0 Then t = 1.0
        Dim qx As Double = a.X + dx * t, qy As Double = a.Y + dy * t, qz As Double = a.Z + dz * t
        Return Math.Sqrt((p.X - qx) ^ 2 + (p.Y - qy) ^ 2 + (p.Z - qz) ^ 2)
    End Function

    ''' <summary>线段裁到 (参数p,偏距r) 矩形域内：返回 {p0,r0,p1,r1}，不相交返回 Nothing。</summary>
    Private Shared Function ClipSegToRect(p0 As Double, r0 As Double, p1 As Double, r1 As Double,
                                          pLo As Double, pHi As Double, rLo As Double, rHi As Double) As Double()
        Dim u0 As Double = 0.0, u1 As Double = 1.0
        Dim dp As Double = p1 - p0, dr As Double = r1 - r0
        ' 四个半平面：p>=pLo, p<=pHi, r>=rLo, r<=rHi
        For Each item As Double() In New Double()() {
            New Double() {dp, p0 - pLo, 1.0},
            New Double() {-dp, pHi - p0, 1.0},
            New Double() {dr, r0 - rLo, 1.0},
            New Double() {-dr, rHi - r0, 1.0}}
            Dim gd As Double = item(0), g0 As Double = item(1)
            If Math.Abs(gd) < 1.0E-14 Then
                If g0 < -1.0E-12 Then Return Nothing
                Continue For
            End If
            Dim u As Double = -g0 / gd
            If gd > 0.0 Then
                If u > u0 Then u0 = u
            Else
                If u < u1 Then u1 = u
            End If
            If u0 > u1 Then Return Nothing
        Next
        If u1 - u0 < 1.0E-9 Then Return Nothing
        Return New Double() {p0 + dp * u0, r0 + dr * u0, p0 + dp * u1, r0 + dr * u1}
    End Function

    ''' <summary>
    ''' 圆角凸点锥面按真实坡口线段裁剪：逐坡型带在 (方位角 θ, 偏距 r) 参数域做与棱柱面同样的
    ''' 竖向条带分解；坡口线每个折点（含 T/X 接点和折返点）都进入 θ 断点表，不抽稀、不遗漏，
    ''' 有效区间两侧边界线围成锥面条带，再按共面检测拆四边形/三角形。
    ''' </summary>
    Private Sub DecomposeConeFaceByToe(res As List(Of Patch3), f As DesignFace, segList As List(Of Point3d()))
        Dim aMin As Double = Math.Min(f.A0, f.A1), aMax As Double = Math.Max(f.A0, f.A1)
        Dim vMax As Double = f.Vb(f.Vb.Length - 1)
        Dim stepA As Double = 2.0 * Math.Acos(Math.Max(-1.0, 1.0 - DSN_ARC_SAG / Math.Max(f.Vb(Math.Max(0, f.Vb.Length - 2)), 1.0)))
        Dim grid As New List(Of Double)()
        Dim nA As Integer = Math.Max(2, CInt(Math.Ceiling((aMax - aMin) / stepA)))
        For i As Integer = 0 To nA : grid.Add(aMin + (aMax - aMin) * i / nA) : Next
        ' 先把本锥面的坡口线段投影到 (θ,r)
        Dim raw As New List(Of Double())()
        For Each s As Point3d() In segList
            Dim th0 As Double = 0.0, r0 As Double = 0.0, th1 As Double = 0.0, r1 As Double = 0.0
            PlanParamOf(f, s(0).X, s(0).Y, th0, r0)
            PlanParamOf(f, s(1).X, s(1).Y, th1, r1)
            raw.Add(New Double() {th0, Math.Max(0.0, r0), th1, Math.Max(0.0, r1)})
        Next
        For j As Integer = 0 To f.Vb.Length - 2
            Dim v0 As Double = f.Vb(j), v1 As Double = f.Vb(j + 1)
            If v1 - v0 < 1.0E-6 Then Continue For
            Dim toes As New List(Of Double())()
            For Each s As Double() In raw
                Dim cs As Double() = ClipSegToRect(s(0), s(1), s(2), s(3), aMin, aMax, v0, v1)
                If cs IsNot Nothing Then toes.Add(cs)
            Next
            If toes.Count = 0 Then
                ' 本带无坡口线：按地形判整带有效/无效，有效时按原扇格细分出锥面
                Dim thm As Double = (aMin + aMax) / 2.0, rm As Double = (v0 + v1) / 2.0
                Dim p As Point3d = ConePt(f, thm, rm)
                Dim gz As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p.X, p.Y, False))
                If Not gz.HasValue OrElse Double.IsNaN(gz.Value) Then Continue For
                Dim ok As Boolean = If(f.IsCut, p.Z <= gz.Value + 1.0E-9, p.Z >= gz.Value - 1.0E-9)
                If Not ok Then Continue For
                For i As Integer = 0 To grid.Count - 2
                    EmitConeQuad(res, f, grid(i), grid(i + 1), v0, v1, v1, j)
                Next
                Continue For
            End If
            ' 断点 = 带域两端 + 扇格细分 + 全部裁后坡口线段端点
            Dim evAll As New List(Of Double)()
            evAll.AddRange(grid)
            For Each s As Double() In toes
                evAll.Add(s(0)) : evAll.Add(s(2))
            Next
            evAll.Sort()
            Dim ev As New List(Of Double)()
            For Each x As Double In evAll
                If ev.Count = 0 OrElse x - ev(ev.Count - 1) > 1.0E-7 Then ev.Add(x)
            Next
            For i As Integer = 0 To ev.Count - 2
                Dim x0 As Double = ev(i), x1 As Double = ev(i + 1)
                If x1 - x0 < 1.0E-8 Then Continue For
                Dim mid As Double = (x0 + x1) / 2.0
                Dim bounds As New List(Of Double())()
                bounds.Add(New Double() {v0, v0, v0})
                Dim toesMid As New List(Of Double())()
                For Each s As Double() In toes
                    Dim ta As Double = s(0), ra As Double = s(1), tb As Double = s(2), rb As Double = s(3)
                    If (ta < mid AndAlso tb > mid) OrElse (tb < mid AndAlso ta > mid) Then
                        Dim den As Double = tb - ta
                        Dim k0 As Double = (rb - ra) / den
                        Dim rM As Double = ra + k0 * (mid - ta)
                        If rM <= v0 + 1.0E-8 OrElse rM >= v1 - 1.0E-8 Then Continue For
                        toesMid.Add(New Double() {rM, ra + k0 * (x0 - ta), ra + k0 * (x1 - ta)})
                    End If
                Next
                toesMid.Sort(Function(a, b) a(0).CompareTo(b(0)))
                For Each tl As Double() In toesMid : bounds.Add(tl) : Next
                bounds.Add(New Double() {v1, v1, v1})
                For k As Integer = 0 To bounds.Count - 2
                    Dim lo As Double() = bounds(k), hi As Double() = bounds(k + 1)
                    If hi(0) - lo(0) <= 1.0E-8 Then Continue For
                    Dim rMid As Double = (lo(0) + hi(0)) / 2.0
                    Dim p As Point3d = ConePt(f, mid, rMid)
                    Dim gz As Double? = If(_model Is Nothing, Nothing, _model.ElevateAtD(p.X, p.Y, False))
                    If Not gz.HasValue OrElse Double.IsNaN(gz.Value) Then Continue For
                    Dim ok As Boolean = If(f.IsCut, p.Z <= gz.Value + 1.0E-9, p.Z >= gz.Value - 1.0E-9)
                    If Not ok Then Continue For
                    EmitConeRegion(res, f, x0, x1, lo(1), lo(2), hi(1), hi(2), j)
                Next
            Next
        Next
    End Sub

    ''' <summary>吐一条锥面有效条带：θ∈[th0,th1]，上下边界 r 各自线性；边界收尖自动退化为三角形。</summary>
    Private Sub EmitConeRegion(res As List(Of Patch3), f As DesignFace, th0 As Double, th1 As Double,
                               rLo0 As Double, rLo1 As Double, rHi0 As Double, rHi1 As Double, band As Integer)
        Dim p0 As Point3d = ConePt(f, th0, rLo0), p1 As Point3d = ConePt(f, th1, rLo1)
        Dim p2 As Point3d = ConePt(f, th1, rHi1), p3 As Point3d = ConePt(f, th0, rHi0)
        Dim eps As Double = 1.0E-8
        If Math.Abs(rHi0 - rLo0) <= eps AndAlso Math.Abs(rHi1 - rLo1) <= eps Then Return
        If rLo0 <= eps AndAlso rLo1 <= eps Then
            ' 锥顶到上边界：三角形
            If TriAreaP(p0, p2, p3) > 1.0E-8 Then
                AddPatch(res, New Patch3() With {.P0 = p0, .P1 = p2, .P2 = p3, .Cut = f.IsCut, .Strip = f.Id, .Band = band})
            End If
        ElseIf Math.Abs(rHi0 - rLo0) <= eps Then
            AddPatch(res, New Patch3() With {.P0 = p0, .P1 = p1, .P2 = p2, .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        ElseIf Math.Abs(rHi1 - rLo1) <= eps Then
            AddPatch(res, New Patch3() With {.P0 = p0, .P1 = p1, .P2 = p3, .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        Else
            AddPatch(res, New Patch3() With {.P0 = p0, .P1 = p1, .P2 = p2, .P3 = p3, .Quad = True,
                                             .Cut = f.IsCut, .Strip = f.Id, .Band = band})
        End If
    End Sub

    ''' <summary>三角形平面在 (x,y) 处的 Z（按重心坐标插值；退化三角形取顶点 Z）。</summary>
    Private Shared Function DsnZOnPlanTri(a As Point3d, b As Point3d, c As Point3d, x As Double, y As Double) As Double
        Dim bx As Double = b.X - a.X, by As Double = b.Y - a.Y
        Dim cx As Double = c.X - a.X, cy As Double = c.Y - a.Y
        Dim den As Double = bx * cy - by * cx
        If Math.Abs(den) < 1.0E-12 Then Return a.Z
        Dim dx As Double = x - a.X, dy As Double = y - a.Y
        Dim w1 As Double = (dx * cy - dy * cx) / den
        Dim w2 As Double = (bx * dy - by * dx) / den
        Return (1.0 - w1 - w2) * a.Z + w1 * b.Z + w2 * c.Z
    End Function

    ''' <summary>
    ''' 为 TOEDVW 构造桩号跟随/右下角横剖面数据：
    ''' 只在打开预览时生成，不进入 TOEDSN 计算；沿设计纵线按桩号取垂线，与缓存裁剪设计面片求交得到
    ''' 坡面轮廓（偏距,高程），再沿同一偏距向两侧采样地形得到地形线，供现有预览窗体复用。
    ''' </summary>
    Private Shared Sub AddDsnPreviewProfiles(data As Preview3DData, patches As List(Of Patch3),
                                             verts As List(Of Point3d), model As TerrainModel,
                                             faces As List(Of DesignFace))
        If data Is Nothing OrElse patches Is Nothing OrElse verts Is Nothing OrElse
           verts.Count < 2 OrElse model Is Nothing OrElse faces Is Nothing Then Return
        Dim tris As New List(Of Point3d())()
        For Each q As Patch3 In patches
            tris.Add(New Point3d() {q.P0, q.P1, q.P2})
            If q.Quad Then tris.Add(New Point3d() {q.P0, q.P2, q.P3})
        Next
        If tris.Count = 0 Then Return
        Dim side As Integer = -1
        For Each f As DesignFace In faces
            If f.Kind = 0 Then side = f.Side : Exit For
        Next
        Dim total As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            total += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
        Next
        If total < 1.0E-6 Then Return
        Dim stepS As Double = Math.Max(0.5, total / 600.0)
        Dim stations As New List(Of Double)()
        Dim s As Double = 0.0
        While s < total - 1.0E-6
            stations.Add(s) : s += stepS
        End While
        stations.Add(total)
        For Each sta As Double In stations
            ' 纵线上取桩号点与段方向
            Dim acc As Double = 0.0, ax As Double = 0.0, ay As Double = 0.0, az As Double = 0.0
            Dim tx As Double = 0.0, ty As Double = 0.0
            For i As Integer = 0 To verts.Count - 2
                Dim dx As Double = verts(i + 1).X - verts(i).X, dy As Double = verts(i + 1).Y - verts(i).Y
                Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
                If len < 1.0E-9 Then Continue For
                If sta <= acc + len + 1.0E-9 OrElse i = verts.Count - 2 Then
                    Dim t As Double = Math.Max(0.0, Math.Min(1.0, (sta - acc) / len))
                    ax = verts(i).X + dx * t : ay = verts(i).Y + dy * t
                    az = verts(i).Z + (verts(i + 1).Z - verts(i).Z) * t
                    tx = dx / len : ty = dy / len
                    Exit For
                End If
                acc += len
            Next
            ' 放坡侧法向：side>0 左法向，side<0 右法向
            Dim dirx As Double = If(side > 0, -ty, ty), diry As Double = If(side > 0, tx, -tx)
            Dim isFill As Boolean = False
            Dim bestOverlap As Double = Double.MinValue
            For Each f As DesignFace In faces
                If f.Kind <> 0 Then Continue For
                Dim ov As Double = Math.Min(sta, f.Station1) - Math.Max(sta, f.Station0)
                If ov > bestOverlap Then bestOverlap = ov : isFill = Not f.IsCut
            Next
            ' 与裁剪设计面片求交，得到截面上各段 (偏距, 高程)
            Dim segs As New List(Of Double())()
            For Each tri As Point3d() In tris
                Dim ta As Double = 0.0, tb As Double = 0.0
                If Not ClipToTri(New Double() {tri(0).X, tri(1).X, tri(2).X},
                                 New Double() {tri(0).Y, tri(1).Y, tri(2).Y},
                                 ax, ay, dirx, diry, ta, tb) Then Continue For
                If tb <= 1.0E-9 Then Continue For
                If ta < 0.0 Then ta = 0.0
                If tb <= ta + 1.0E-9 Then Continue For
                Dim xa As Double = ax + dirx * ta, ya As Double = ay + diry * ta
                Dim xb As Double = ax + dirx * tb, yb As Double = ay + diry * tb
                segs.Add(New Double() {ta, DsnZOnPlanTri(tri(0), tri(1), tri(2), xa, ya),
                                       tb, DsnZOnPlanTri(tri(0), tri(1), tri(2), xb, yb)})
            Next
            If segs.Count = 0 Then Continue For
            segs.Sort(Function(a, b) a(0).CompareTo(b(0)))
            Dim chain As New List(Of Double())()
            For Each sg As Double() In segs
                If chain.Count = 0 Then
                    chain.Add(New Double() {sg(0), sg(1)}) : chain.Add(New Double() {sg(2), sg(3)})
                Else
                    Dim last As Double() = chain(chain.Count - 1)
                    If sg(0) <= last(0) + 1.0E-3 Then
                        If sg(2) > last(0) + 1.0E-3 Then chain.Add(New Double() {sg(2), sg(3)})
                    Else
                        chain.Add(New Double() {sg(0), sg(1)}) : chain.Add(New Double() {sg(2), sg(3)})
                    End If
                End If
            Next
            If chain.Count < 2 Then Continue For
            If chain(0)(0) > 0.01 Then chain.Insert(0, New Double() {0.0, az})
            Dim oMax As Double = chain(chain.Count - 1)(0)
            Dim prof As New PreviewProfile() With {
                .Station = sta, .IsFill = isFill, .GroupNo = 0,
                .X = ax, .Y = ay, .DesignZ = az, .DirX = dirx, .DirY = diry,
                .ToeZ = chain(chain.Count - 1)(1)}
            For Each nd As Double() In chain : prof.Chain.Add(nd) : Next
            ' 地形线沿同一偏距采样
            Dim endO As Double = oMax * 1.05 + 2.0
            Dim stepO As Double = Math.Max(0.5, endO / 120.0)
            Dim o As Double = 0.0
            While o <= endO + 1.0E-9
                Dim gz As Double? = model.ElevateAtD(ax + dirx * o, ay + diry * o, False)
                prof.Terrain.Add(New Double() {o, If(gz.HasValue, gz.Value, Double.NaN)})
                o += stepO
            End While
            data.Profiles.Add(prof)
        Next
        data.SectionCount = data.Profiles.Count
    End Sub

    ''' <summary>BSVW 预览只放设计纵线桩号骨架，不计算坡面链/地形线（横剖面悬停时按需算）。</summary>
    Private Shared Sub AddDsnPreviewProfileStations(data As Preview3DData, verts As List(Of Point3d),
                                                    faces As List(Of DesignFace))
        If data Is Nothing OrElse verts Is Nothing OrElse verts.Count < 2 OrElse faces Is Nothing Then Return
        Dim side As Integer = -1
        For Each f As DesignFace In faces
            If f.Kind = 0 Then side = f.Side : Exit For
        Next
        Dim total As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            total += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
        Next
        If total < 1.0E-6 Then Return
        Dim stepS As Double = Math.Max(0.5, total / 600.0)
        Dim stations As New List(Of Double)()
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 1
            stations.Add(acc)
            If i < verts.Count - 1 Then
                acc += Math.Sqrt((verts(i + 1).X - verts(i).X) ^ 2 + (verts(i + 1).Y - verts(i).Y) ^ 2)
            End If
        Next
        Dim s As Double = 0.0
        While s < total - 1.0E-6
            stations.Add(s)
            s += stepS
        End While
        stations.Add(total)
        stations.Sort()
        Dim lastS As Double = -1.0
        For Each sta As Double In stations
            If lastS >= 0.0 AndAlso Math.Abs(sta - lastS) < 1.0E-4 Then Continue For
            lastS = sta
            Dim ax As Double = 0.0, ay As Double = 0.0, az As Double = 0.0, tx As Double = 0.0, ty As Double = 0.0
            If DsnStationFrame(verts, sta, side, ax, ay, az, tx, ty) Then
                Dim dirx As Double = If(side > 0, -ty, ty), diry As Double = If(side > 0, tx, -tx)
                Dim pfGno As Integer = If(data.Groups.Count > 0, GroupNoAt(data.Groups, sta), 0)
                data.Profiles.Add(New PreviewProfile() With {
                    .Station = sta, .IsFill = DsnFillAtStation(faces, sta), .GroupNo = pfGno,
                    .X = ax, .Y = ay, .DesignZ = az, .DirX = dirx, .DirY = diry})
            End If
        Next
        data.SectionCount = data.Profiles.Count
    End Sub

    Private Shared Function DsnStationFrame(verts As List(Of Point3d), sta As Double, side As Integer,
                                            ByRef ax As Double, ByRef ay As Double, ByRef az As Double,
                                            ByRef tx As Double, ByRef ty As Double) As Boolean
        Dim acc As Double = 0.0
        For i As Integer = 0 To verts.Count - 2
            Dim dx As Double = verts(i + 1).X - verts(i).X, dy As Double = verts(i + 1).Y - verts(i).Y
            Dim len As Double = Math.Sqrt(dx * dx + dy * dy)
            If len < 1.0E-9 Then Continue For
            If sta <= acc + len + 1.0E-9 OrElse i = verts.Count - 2 Then
                Dim t As Double = Math.Max(0.0, Math.Min(1.0, (sta - acc) / len))
                ax = verts(i).X + dx * t : ay = verts(i).Y + dy * t
                az = verts(i).Z + (verts(i + 1).Z - verts(i).Z) * t
                tx = dx / len : ty = dy / len
                Return True
            End If
            acc += len
        Next
        Return False
    End Function

    Private Shared Function DsnFillAtStation(faces As List(Of DesignFace), sta As Double) As Boolean
        Dim isFill As Boolean = False
        Dim bestOverlap As Double = -1.0
        Dim found As Boolean = False
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            Dim ov As Double = Math.Min(sta, f.Station1) - Math.Max(sta, f.Station0)
            If ov >= 0.0 AndAlso (Not found OrElse ov > bestOverlap) Then
                found = True : bestOverlap = ov : isFill = Not f.IsCut
            End If
        Next
        Return If(found, isFill, False)
    End Function

    ''' <summary>
    ''' 悬停时按需计算单个桩号的横剖面：与裁剪设计面片求交得到坡面链（空档插 NaN 断线），
    ''' 再沿同一偏距方向采样地形。成本只发生在鼠标真正悬停命中的桩号，不再打开预览就批量算 600 条。
    ''' </summary>
    Private Shared Function BuildDsnPreviewProfile(sta As Double, tris As List(Of Point3d()),
                                                   verts As List(Of Point3d), model As TerrainModel,
                                                   faces As List(Of DesignFace)) As PreviewProfile
        If tris Is Nothing OrElse tris.Count = 0 OrElse verts Is Nothing OrElse
           verts.Count < 2 OrElse model Is Nothing OrElse faces Is Nothing Then Return Nothing
        ' 桩号跟随按当前桩号的挖/填类型选对应放坡侧：
        ' 原实现固定取第一张面的 side，挖方侧和填方侧方向相反时，挖方边坡桩号跟随就会失效。
        Dim isFill As Boolean = DsnFillAtStation(faces, sta)
        Dim side As Integer = -1
        For Each f As DesignFace In faces
            If f.Kind <> 0 Then Continue For
            If f.IsCut = isFill Then Continue For
            If sta < f.Station0 - 0.05 OrElse sta > f.Station1 + 0.05 Then Continue For
            side = f.Side
            Exit For
        Next
        If side = -1 Then
            For Each f As DesignFace In faces
                If f.Kind = 0 Then side = f.Side : Exit For
            Next
        End If
        Dim ax As Double = 0.0, ay As Double = 0.0, az As Double = 0.0, tx As Double = 0.0, ty As Double = 0.0
        If Not DsnStationFrame(verts, sta, side, ax, ay, az, tx, ty) Then Return Nothing
        Dim dirx As Double = If(side > 0, -ty, ty), diry As Double = If(side > 0, tx, -tx)
        Dim segs As New List(Of Double())()
        For Each tri As Point3d() In tris
            Dim ta As Double = 0.0, tb As Double = 0.0
            If Not ClipToTri(New Double() {tri(0).X, tri(1).X, tri(2).X},
                             New Double() {tri(0).Y, tri(1).Y, tri(2).Y},
                             ax, ay, dirx, diry, ta, tb) Then Continue For
            If tb <= 1.0E-9 Then Continue For
            If ta < 0.0 Then ta = 0.0
            If tb <= ta + 1.0E-9 Then Continue For
            Dim xa As Double = ax + dirx * ta, ya As Double = ay + diry * ta
            Dim xb As Double = ax + dirx * tb, yb As Double = ay + diry * tb
            segs.Add(New Double() {ta, DsnZOnPlanTri(tri(0), tri(1), tri(2), xa, ya),
                                   tb, DsnZOnPlanTri(tri(0), tri(1), tri(2), xb, yb)})
        Next
        If segs.Count = 0 Then Return Nothing
        segs.Sort(Function(a, b) a(0).CompareTo(b(0)))
        Dim chain As New List(Of Double())()
        For Each sg As Double() In segs
            If chain.Count = 0 Then
                chain.Add(New Double() {sg(0), sg(1)}) : chain.Add(New Double() {sg(2), sg(3)})
            Else
                Dim last As Double() = chain(chain.Count - 1)
                If sg(0) <= last(0) + 1.0E-3 Then
                    If sg(2) > last(0) + 1.0E-3 Then chain.Add(New Double() {sg(2), sg(3)})
                Else
                    ' 中间没有设计面：插 NaN 让窗口在此断线，不再跨孔洞拉假坡面
                    chain.Add(New Double() {sg(0), Double.NaN})
                    chain.Add(New Double() {sg(0), sg(1)})
                    chain.Add(New Double() {sg(2), sg(3)})
                End If
            End If
        Next
        If chain.Count < 2 Then Return Nothing
        If chain(0)(0) > 0.01 Then chain.Insert(0, New Double() {0.0, az})
        Dim oMax As Double = 0.0
        Dim toeZ As Double = Double.NaN
        For Each nd As Double() In chain
            If Double.IsNaN(nd(1)) Then Continue For
            If nd(0) > oMax Then oMax = nd(0)
            toeZ = nd(1)
        Next
        Dim prof As New PreviewProfile() With {
            .Station = sta, .IsFill = isFill, .GroupNo = 0,
            .X = ax, .Y = ay, .DesignZ = az, .DirX = dirx, .DirY = diry, .ToeZ = toeZ}
        For Each nd As Double() In chain : prof.Chain.Add(nd) : Next
        Dim endO As Double = oMax * 1.05 + 2.0
        Dim stepO As Double = Math.Max(0.5, endO / 120.0)
        Dim o As Double = 0.0
        While o <= endO + 1.0E-9
            Dim gz As Double? = model.ElevateAtD(ax + dirx * o, ay + diry * o, False)
            prof.Terrain.Add(New Double() {o, If(gz.HasValue, gz.Value, Double.NaN)})
            o += stepO
        End While
        Return prof
    End Function

End Class
