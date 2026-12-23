Imports Microsoft.Win32

Public Class PathManager

    ' ★ 注册表路径：跟随当前用户配置，卸载/重置CAD时自动清理
    Private Const RegSubKey As String = "SOFTWARE\ZWSOFT\ZWCAD\CurrentVersion\Profiles\CurrentProfile\MyPlugin"
    Private Const ValName As String = "LastFilePath"

    ''' <summary>保存路径到注册表</summary>
    Public Shared Sub SavePath(filePath As String)
        SaveSetting(ValName, filePath)
    End Sub

    ''' <summary>从注册表读取路径，读不到返回默认值</summary>
    Public Shared Function LoadPath(Optional defaultPath As String = "") As String
        Return LoadSetting(ValName, defaultPath)
    End Function

    ''' <summary>保存插件字符串配置到注册表（静默失败，不影响主流程）</summary>
    Public Shared Sub SaveSetting(settingName As String, value As String)
        Try
            Using rk As RegistryKey = Registry.CurrentUser.CreateSubKey(RegSubKey)
                rk.SetValue(settingName, value, RegistryValueKind.String)
            End Using
        Catch ex As Exception
        End Try
    End Sub

    ''' <summary>从注册表读取插件字符串配置，读不到返回默认值</summary>
    Public Shared Function LoadSetting(settingName As String, Optional defaultValue As String = "") As String
        Try
            Using rk As RegistryKey = Registry.CurrentUser.OpenSubKey(RegSubKey)
                If rk IsNot Nothing Then
                    Dim val As Object = rk.GetValue(settingName)
                    If val IsNot Nothing AndAlso Not String.IsNullOrEmpty(val.ToString()) Then
                        Return val.ToString()
                    End If
                End If
            End Using
        Catch ex As Exception
        End Try
        Return defaultValue
    End Function

End Class