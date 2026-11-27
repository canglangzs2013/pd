Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Text
Imports System.Windows.Forms
Imports Microsoft.Win32

Module Program
    Private Const PluginAssemblyName As String = "Slope_ratio.dll"
    Private Const StartupLspName As String = "SlopeRatioStartup.lsp"
    Private Const AppKeyName As String = "SlopeRatioToolbox"
    Private Const RegisterLogName As String = "slope_register.log"

    <STAThread>
    Sub Main(args As String())
        Try
            Dim mode = ParseMode(args)
            Dim appDir = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar)
            Dim pluginPath = Path.Combine(appDir, PluginAssemblyName)
            Dim startupLsp = Path.Combine(appDir, StartupLspName)

            If mode = "unregister" Then
                UnregisterAll(startupLsp)
                Return
            End If

            If Not File.Exists(pluginPath) Then
                WriteLog($"未找到插件文件：{pluginPath}")
                If mode = "startup" Then ShowError($"未找到插件文件：{pluginPath}")
                Return
            End If

            CreateStartupLisp(pluginPath, startupLsp)

            Dim profiles = DetectProfiles()
            If profiles.Count = 0 Then
                ' 未探测到 CAD 版本/语言时，保留默认兜底路径，便于后续手动确认
                profiles.Add(New CadProfile("2025", "zh-CN"))
            End If

            For Each profile In profiles
                Try
                    RegisterProfile(profile, pluginPath, startupLsp)
                Catch ex As Exception
                    WriteLog($"注册 {profile.Version}/{profile.Language} 失败：{ex.Message}")
                End Try
            Next

            If mode = "register" Then Return

            Dim cadPath = FindCadExecutable()
            If String.IsNullOrEmpty(cadPath) Then
                ShowError("未找到中望 CAD（ZWCAD）安装路径，请先安装中望 CAD。")
                Return
            End If

            If Not IsSupportedCad(cadPath) Then
                ShowWarning("当前识别到的可执行文件不像中望 CAD，可能存在版本不匹配。")
            End If

            StartCad(cadPath)
        Catch ex As Exception
            WriteLog($"启动器发生错误：{ex.Message}")
            ShowError($"启动器发生错误：{ex.Message}")
        End Try
    End Sub

    Private Function ParseMode(args As String()) As String
        If args Is Nothing Then Return "startup"
        For Each arg In args
            If String.Equals(arg, "/unregister", StringComparison.OrdinalIgnoreCase) OrElse
               String.Equals(arg, "--unregister", StringComparison.OrdinalIgnoreCase) Then
                Return "unregister"
            End If
            If String.Equals(arg, "/register", StringComparison.OrdinalIgnoreCase) OrElse
               String.Equals(arg, "--register", StringComparison.OrdinalIgnoreCase) Then
                Return "register"
            End If
        Next
        Return "startup"
    End Function

    ' ====== 版本 / 语言探测 ======

    Private Function DetectProfiles() As List(Of CadProfile)
        Dim result As New List(Of CadProfile)
        Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)

        AddRegistryProfiles(Registry.CurrentUser, result, seen)
        AddRegistryProfiles(Registry.LocalMachine, result, seen)
        AddAppDataProfiles(result, seen)

        Return result
    End Function

    Private Sub AddRegistryProfiles(root As RegistryKey, result As List(Of CadProfile), seen As HashSet(Of String))
        Using zwcadRoot = root.OpenSubKey(Path.Combine("Software", "ZWSOFT", "ZWCAD"))
            If zwcadRoot Is Nothing Then Return

            For Each versionName In zwcadRoot.GetSubKeyNames()
                For Each languageName In New String() {"zh-CN", "en-US"}
                    Using languageKey = zwcadRoot.OpenSubKey(Path.Combine(versionName, languageName))
                        If languageKey IsNot Nothing Then
                            AddProfile(result, seen, versionName, languageName)
                        End If
                    End Using
                Next
            Next
        End Using
    End Sub

    Private Sub AddAppDataProfiles(result As List(Of CadProfile), seen As HashSet(Of String))
        Dim appDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ZWSOFT", "ZWCAD")
        If Not Directory.Exists(appDataRoot) Then Return

        For Each versionDir In Directory.GetDirectories(appDataRoot)
            Dim versionName = Path.GetFileName(versionDir)
            For Each languageDir In Directory.GetDirectories(versionDir)
                AddProfile(result, seen, versionName, Path.GetFileName(languageDir))
            Next
        Next
    End Sub

    Private Sub AddProfile(result As List(Of CadProfile), seen As HashSet(Of String), versionName As String, languageName As String)
        Dim key = $"{versionName}\{languageName}"
        If seen.Add(key) Then result.Add(New CadProfile(versionName, languageName))
    End Sub

    ' ====== 注册 / 注销 ======

    Private Sub RegisterProfile(profile As CadProfile, pluginPath As String, startupLsp As String)
        WriteRegistryApplication(profile, pluginPath)
        RegisterAutoLoadLists(profile, startupLsp)
        RegisterStartupRegistry(profile, startupLsp)
    End Sub

    Private Sub WriteRegistryApplication(profile As CadProfile, pluginPath As String)
        Dim targetKeyPath = Path.Combine(
            "Software", "ZWSOFT", "ZWCAD", profile.Version, profile.Language, "Applications", AppKeyName)
        Using appKey = Registry.CurrentUser.CreateSubKey(targetKeyPath)
            If appKey Is Nothing Then Throw New InvalidOperationException("无法创建 ZWCAD 应用加载项注册表键。")
            appKey.SetValue("DESCRIPTION", "寒武岩土工具箱", RegistryValueKind.String)
            appKey.SetValue("LOADER", pluginPath, RegistryValueKind.String)
            appKey.SetValue("MANAGED", "1", RegistryValueKind.String)
            appKey.SetValue("LOADCTRLS", 13, RegistryValueKind.DWord)
        End Using
    End Sub

    ''' <summary>生成启动 LISP：ZWCAD 启动组不能直接托管加载 .NET DLL，需要由 LISP 调用 _netload。</summary>
    Private Sub CreateStartupLisp(pluginPath As String, lspPath As String)
        Dim dllUri = pluginPath.Replace("\", "/")
        Dim content =
            "(if (not SlopeRatioLoaded)" & Environment.NewLine &
            "  (progn" & Environment.NewLine &
            "    (setq SlopeRatioLoaded T)" & Environment.NewLine &
            "    (command ""_netload"" """ & dllUri & """)" & Environment.NewLine &
            "  )" & Environment.NewLine &
            ")" & Environment.NewLine &
            "(princ)" & Environment.NewLine
        File.WriteAllText(lspPath, content, Encoding.GetEncoding(936))
    End Sub

    ''' <summary>把启动 LISP 写入 ZWCAD 启动组清单（appload.dfs 与 AppAutoLoad.app）。</summary>
    Private Sub RegisterAutoLoadLists(profile As CadProfile, startupLsp As String)
        Dim root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ZWSOFT", "ZWCAD", profile.Version, profile.Language)
        Directory.CreateDirectory(root)

        ' 两个启动清单均为 UTF-16 LE 带 BOM，每行一个路径，CRLF 结尾。
        Dim encoding As Encoding = New UnicodeEncoding(False, True)
        RegisterAutoLoadFile(Path.Combine(root, "appload.dfs"), startupLsp, encoding)
        RegisterAutoLoadFile(Path.Combine(root, "AppAutoLoad.app"), startupLsp, encoding)
    End Sub

    Private Sub RegisterAutoLoadFile(listPath As String, startupLsp As String, encoding As Encoding)
        Dim keptLines As New List(Of String)()
        If File.Exists(listPath) Then
            For Each line In File.ReadAllLines(listPath, encoding)
                If Not IsOwnEntry(line, startupLsp) Then keptLines.Add(line)
            Next
        End If
        keptLines.Add(startupLsp.Replace("\", "/"))
        File.WriteAllLines(listPath, keptLines, encoding)
    End Sub

    ''' <summary>把启动 LISP 写入注册表启动组 Profiles\...\Appload\Startup。</summary>
    Private Sub RegisterStartupRegistry(profile As CadProfile, startupLsp As String)
        Dim startupPath = Path.Combine(
            "Software", "ZWSOFT", "ZWCAD", profile.Version, profile.Language,
            "Profiles", "Default", "Dialogs", "Appload", "Startup")

        Using startupKey = Registry.CurrentUser.CreateSubKey(startupPath)
            If startupKey Is Nothing Then Throw New InvalidOperationException("无法创建启动组注册表键。")

            Dim keptPaths As New List(Of String)()
            For Each valueName In startupKey.GetValueNames()
                If String.Equals(valueName, "NumStartup", StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim value = Convert.ToString(startupKey.GetValue(valueName, String.Empty))
                If Not IsOwnEntry(value, startupLsp) Then keptPaths.Add(value)
            Next

            startupKey.DeleteValue("NumStartup", False)
            For Each valueName In startupKey.GetValueNames()
                startupKey.DeleteValue(valueName, False)
            Next

            Dim index = 1
            For Each kept In keptPaths
                startupKey.SetValue($"{index}Startup", kept, RegistryValueKind.String)
                index += 1
            Next
            startupKey.SetValue($"{index}Startup", startupLsp.Replace("\", "/"), RegistryValueKind.String)
            startupKey.SetValue("NumStartup", index, RegistryValueKind.DWord)
        End Using
    End Sub

    Private Sub UnregisterAll(startupLsp As String)
        Dim profiles = DetectProfiles()
        For Each profile In profiles
            Try
                RemoveRegistryApplication(profile)
                RemoveFromAutoLoadLists(profile, startupLsp)
                RemoveFromStartupRegistry(profile, startupLsp)
            Catch ex As Exception
                WriteLog($"注销 {profile.Version}/{profile.Language} 失败：{ex.Message}")
            End Try
        Next
    End Sub

    Private Sub RemoveRegistryApplication(profile As CadProfile)
        Dim targetKeyPath = Path.Combine(
            "Software", "ZWSOFT", "ZWCAD", profile.Version, profile.Language, "Applications", AppKeyName)
        Registry.CurrentUser.DeleteSubKeyTree(targetKeyPath, False)
    End Sub

    Private Sub RemoveFromAutoLoadLists(profile As CadProfile, startupLsp As String)
        Dim root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ZWSOFT", "ZWCAD", profile.Version, profile.Language)
        Dim encoding As Encoding = New UnicodeEncoding(False, True)

        For Each listName In New String() {"appload.dfs", "AppAutoLoad.app"}
            Dim listPath = Path.Combine(root, listName)
            If Not File.Exists(listPath) Then Continue For

            Dim keptLines As New List(Of String)()
            For Each line In File.ReadAllLines(listPath, encoding)
                If Not IsOwnEntry(line, startupLsp) Then keptLines.Add(line)
            Next
            File.WriteAllLines(listPath, keptLines, encoding)
        Next
    End Sub

    Private Sub RemoveFromStartupRegistry(profile As CadProfile, startupLsp As String)
        Dim startupPath = Path.Combine(
            "Software", "ZWSOFT", "ZWCAD", profile.Version, profile.Language,
            "Profiles", "Default", "Dialogs", "Appload", "Startup")

        Using startupKey = Registry.CurrentUser.OpenSubKey(startupPath, True)
            If startupKey Is Nothing Then Return

            Dim keptPaths As New List(Of String)()
            For Each valueName In startupKey.GetValueNames()
                If String.Equals(valueName, "NumStartup", StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim value = Convert.ToString(startupKey.GetValue(valueName, String.Empty))
                If Not IsOwnEntry(value, startupLsp) Then keptPaths.Add(value)
            Next

            For Each valueName In startupKey.GetValueNames()
                startupKey.DeleteValue(valueName, False)
            Next

            Dim index = 1
            For Each kept In keptPaths
                startupKey.SetValue($"{index}Startup", kept, RegistryValueKind.String)
                index += 1
            Next
            If keptPaths.Count > 0 Then
                startupKey.SetValue("NumStartup", keptPaths.Count, RegistryValueKind.DWord)
            Else
                startupKey.DeleteValue("NumStartup", False)
            End If
        End Using
    End Sub

    Private Function IsOwnEntry(line As String, startupLsp As String) As Boolean
        If String.IsNullOrWhiteSpace(line) Then Return False
        Dim candidate = line.Trim().Replace("\", "/")
        Dim target = startupLsp.Replace("\", "/")
        Return String.Equals(candidate, target, StringComparison.OrdinalIgnoreCase) OrElse
               String.Equals(Path.GetFileName(candidate), StartupLspName, StringComparison.OrdinalIgnoreCase)
    End Function

    ' ====== CAD 可执行文件探测（启动模式使用） ======

    Private Function FindCadExecutable() As String
        Dim runningPath = FindFromRunningProcess()
        If Not String.IsNullOrEmpty(runningPath) Then Return runningPath

        Dim uninstallPath = FindFromUninstallRegistry()
        If Not String.IsNullOrEmpty(uninstallPath) Then Return uninstallPath

        Return FindFromCommonLocations()
    End Function

    Private Function FindFromRunningProcess() As String
        For Each processName In New String() {"ZWCAD", "zwcad"}
            Try
                For Each proc In Process.GetProcessesByName(processName)
                    Try
                        Dim path = proc.MainModule.FileName
                        If File.Exists(path) Then Return path
                    Catch
                    End Try
                Next
            Catch
            End Try
        Next
        Return String.Empty
    End Function

    Private Function FindFromUninstallRegistry() As String
        Dim roots = New RegistryKey() {Registry.LocalMachine, Registry.CurrentUser}

        For Each root In roots
            For Each subKeyPath In New String() {
                "Software\Microsoft\Windows\CurrentVersion\Uninstall",
                "Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            }
                Using uninstallRoot = root.OpenSubKey(subKeyPath)
                    If uninstallRoot Is Nothing Then Continue For

                    For Each subKeyName In uninstallRoot.GetSubKeyNames()
                        Using appKey = uninstallRoot.OpenSubKey(subKeyName)
                            If appKey Is Nothing Then Continue For

                            Dim displayName = Convert.ToString(appKey.GetValue("DisplayName", String.Empty))
                            Dim installLocation = Convert.ToString(appKey.GetValue("InstallLocation", String.Empty))

                            If IsCadDisplayName(displayName) AndAlso Not String.IsNullOrEmpty(installLocation) Then
                                Dim candidate = Path.Combine(installLocation, "ZWCAD.exe")
                                If File.Exists(candidate) Then Return candidate
                            End If
                        End Using
                    Next
                End Using
            Next
        Next

        Return String.Empty
    End Function

    Private Function FindFromCommonLocations() As String
        Dim rootCandidates = New List(Of String) From {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "D:\Program Files",
            "C:\Program Files"
        }

        Dim relativeCandidates = New String() {
            Path.Combine("ZWSOFT", "ZWCAD", "ZWCAD.exe"),
            Path.Combine("ZWSOFT", "ZWCAD2025", "ZWCAD.exe"),
            Path.Combine("ZWSOFT", "ZWCAD 2025", "ZWCAD.exe")
        }

        For Each root In rootCandidates
            If String.IsNullOrEmpty(root) OrElse Not Directory.Exists(root) Then Continue For
            For Each relative In relativeCandidates
                Dim candidate = Path.Combine(root, relative)
                If File.Exists(candidate) Then Return candidate
            Next
        Next

        Return String.Empty
    End Function

    Private Function IsCadDisplayName(displayName As String) As Boolean
        If String.IsNullOrEmpty(displayName) Then Return False
        Return displayName.IndexOf("ZWCAD", StringComparison.OrdinalIgnoreCase) >= 0 OrElse
               displayName.IndexOf("中望CAD", StringComparison.OrdinalIgnoreCase) >= 0
    End Function

    Private Function IsSupportedCad(cadPath As String) As Boolean
        Try
            Dim version = FileVersionInfo.GetVersionInfo(cadPath)
            Dim companyName = Convert.ToString(version.CompanyName)
            Dim productName = Convert.ToString(version.ProductName)
            Dim fileDescription = Convert.ToString(version.FileDescription)

            Return companyName.IndexOf("ZWSOFT", StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                   productName.IndexOf("ZWCAD", StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                   fileDescription.IndexOf("ZWCAD", StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                   productName.IndexOf("中望", StringComparison.OrdinalIgnoreCase) >= 0
        Catch
            Return False
        End Try
    End Function

    Private Sub StartCad(cadPath As String)
        Dim startInfo = New ProcessStartInfo With {
            .FileName = cadPath,
            .WorkingDirectory = Path.GetDirectoryName(cadPath),
            .UseShellExecute = True
        }
        Process.Start(startInfo)
    End Sub

    ' ====== 日志与提示 ======

    Private Sub WriteLog(message As String)
        Try
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), RegisterLogName),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "  " & message & Environment.NewLine,
                Encoding.UTF8)
        Catch
        End Try
    End Sub

    Private Sub ShowError(message As String)
        MessageBox.Show(message, "寒武岩土工具箱启动器", MessageBoxButtons.OK, MessageBoxIcon.Error)
    End Sub

    Private Sub ShowWarning(message As String)
        MessageBox.Show(message, "寒武岩土工具箱启动器", MessageBoxButtons.OK, MessageBoxIcon.Warning)
    End Sub

    Private Class CadProfile
        Public Property Version As String
        Public Property Language As String

        Public Sub New(version As String, language As String)
            Me.Version = version
            Me.Language = language
        End Sub
    End Class
End Module
