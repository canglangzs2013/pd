' 核心运行时和应用程序服务
Imports ZwSoft.ZwCAD.Runtime
Imports ZwSoft.ZwCAD.ApplicationServices

' 数据库和几何操作
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.Geometry
' 用户交互
Imports ZwSoft.ZwCAD.EditorInput
Imports System.IO

Public Class AutoStartup : Implements IExtensionApplication
    Private Const AutorunLogName As String = "slope_autorun.log"

    ' CAD加载DLL时自动调用
    Public Sub Initialize() Implements IExtensionApplication.Initialize
        Try
            ' 解析同目录下的托管依赖（NPOI 及其 System.Memory 等），忽略版本号差异
            AddHandler AppDomain.CurrentDomain.AssemblyResolve, AddressOf ResolveManagedAssembly
            ' 使用空闲事件延迟执行，确保CAD完全就绪
            AddHandler Application.Idle, AddressOf OnApplicationIdle
        Catch ex As Exception
            WriteLog("Initialize 失败: " & ex.Message)
        End Try
    End Sub

    ''' <summary>
    ''' 程序集解析回退：ZWCAD 进程无 app.config 绑定重定向，NPOI 依赖的
    ''' System.Memory 等版本号与本地副本不一致时，从插件同目录按简单名加载。
    ''' </summary>
    Private Function ResolveManagedAssembly(sender As Object, args As ResolveEventArgs) As System.Reflection.Assembly
        Try
            Dim simpleName As String = New System.Reflection.AssemblyName(args.Name).Name
            If String.IsNullOrEmpty(simpleName) Then Return Nothing
            Dim dir As String = Path.GetDirectoryName(GetType(AutoStartup).Assembly.Location)
            Dim candidates As String() = {
                Path.Combine(dir, simpleName & ".dll"),
                Path.Combine(dir, simpleName & ".exe")
            }
            For Each p As String In candidates
                If File.Exists(p) Then
                    Return System.Reflection.Assembly.LoadFrom(p)
                End If
            Next
        Catch ex As Exception
            WriteLog("程序集解析失败: " & args.Name & "；原因: " & ex.Message)
        End Try
        Return Nothing
    End Function

    Private Sub OnApplicationIdle(sender As Object, e As EventArgs)
        ' 移除事件处理器，确保只执行一次
        RemoveHandler Application.Idle, AddressOf OnApplicationIdle
        ' 执行自动运行逻辑
        ExecuteAutoRun()
    End Sub

    Private Sub ExecuteAutoRun()
        Try
            Dim doc As Document = Application.DocumentManager.MdiActiveDocument
            If doc Is Nothing Then Return
            Dim ed As Editor = doc.Editor

            ' 显示成功加载消息
            ed.WriteMessage(vbLf & "==========================================")
            ed.WriteMessage(vbLf & "✅ 『寒武岩土工具箱 for ZWCAD』 已成功加载！")
            ed.WriteMessage(vbLf & "💡 提示: 输入 sxy 打开工具箱面板")
            ed.WriteMessage(vbLf & "==========================================" & vbLf)

            ' 启动后自动弹出工具箱面板
            SlopeToolBoxManager.ShowOnStartup()

        Catch ex As Exception
            WriteLog("AutoRun 错误: " & ex.ToString())
            Try
                Dim doc As Document = Application.DocumentManager.MdiActiveDocument
                If doc IsNot Nothing Then
                    doc.Editor.WriteMessage(vbLf & "⚠ 寒武岩土工具箱自动加载失败，详情见 %TEMP%\slope_autorun.log" & vbLf)
                End If
            Catch
            End Try
        End Try
    End Sub

    Private Sub WriteLog(message As String)
        Try
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), AutorunLogName),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "  " & message & vbCrLf)
        Catch
        End Try
    End Sub

    Public Sub Terminate() Implements IExtensionApplication.Terminate
        ' 清理资源（可选）
    End Sub
End Class
