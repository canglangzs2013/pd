Imports System.Drawing
Imports System.Windows.Forms

''' <summary>窗体通用辅助：为程序内所有窗口设置统一的标题栏图标。</summary>
Public Module CommonForm

    ''' <summary>从 DLL 旁 Icons 目录加载统一窗体图标；找不到则保留系统默认，不报错。</summary>
    Public Sub ApplyWindowIcon(form As Form)
        Try
            Dim dir As String = IO.Path.Combine(
                IO.Path.GetDirectoryName(Reflection.Assembly.GetExecutingAssembly().Location), "Icons")
            Dim icoPath As String = IO.Path.Combine(dir, "win_slope.ico")
            If IO.File.Exists(icoPath) Then
                form.Icon = New Icon(icoPath)
            End If
        Catch
            ' 图标为可选项，读失败不影响窗体打开
        End Try
    End Sub

End Module
