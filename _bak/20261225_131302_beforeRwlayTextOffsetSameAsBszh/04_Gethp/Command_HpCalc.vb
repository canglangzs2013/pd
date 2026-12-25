Imports System.Diagnostics
Imports System.IO
Imports System.Reflection
Imports System.Windows.Forms
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.Runtime
Imports ZwApp = ZwSoft.ZwCAD.ApplicationServices.Application

''' <summary>
''' 滑坡计算命令 HPJS：启动插件目录下附带的独立滑坡剖面计算程序（HPCal），与 CAD 分进程运行。
''' </summary>
Public Class Command_HpCalc

    <CommandMethod("HPJS")>
    Public Sub RunHpCalc()
        Dim doc As Document = ZwApp.DocumentManager.MdiActiveDocument
        Try
            Dim exeDir As String = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)
            Dim exePath As String = Path.Combine(exeDir, Module_declear.HPCAL_DIR, Module_declear.HPCAL_EXE)
            If Not File.Exists(exePath) Then
                If doc IsNot Nothing Then doc.Editor.WriteMessage(vbLf & "未找到滑坡计算程序：" & exePath)
                MessageBox.Show("未找到滑坡计算程序：" & vbCrLf & exePath, Module_declear.app_name)
                Return
            End If
            Process.Start(New ProcessStartInfo(exePath) With {
                .WorkingDirectory = Path.GetDirectoryName(exePath),
                .UseShellExecute = True
            })
        Catch ex As Exception
            If doc IsNot Nothing Then doc.Editor.WriteMessage(vbLf & "启动滑坡计算程序失败：" & ex.Message)
            MessageBox.Show("启动滑坡计算程序失败：" & ex.Message, Module_declear.app_name)
        End Try
    End Sub

End Class
