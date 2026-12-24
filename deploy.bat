@echo off
chcp 65001 >nul
setlocal EnableExtensions

rem ============================================================
rem  寒武岩土工具箱 一键部署脚本：编译 Release 并复制到安装目录
rem  工程/安装目录若变动，只改下面这三组路径
rem ============================================================

set "MSBUILD=C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
set "ROOT=D:\移动云盘同步盘\B 分类整理资料（原微云同步助手）\微云同步盘\14 软件开发项目\2025新平台开发\15边坡坡度-中望cad\sloperatio"
set "SLN=%ROOT%\HW_TOOLBOX.sln"
set "SRC=%ROOT%\bin\Release"
set "DST=C:\Users\XD\AppData\Local\Programs\寒武岩土工具箱"

echo [1/3] 编译 Release 版本...
if not exist "%MSBUILD%" (
    echo 未找到 MSBuild：%MSBUILD%
    pause
    exit /b 1
)
"%MSBUILD%" "%SLN%" /p:Configuration=Release /v:minimal /nologo /clp:ErrorsOnly
if errorlevel 1 (
    echo 编译失败，请查看上方错误信息。
    pause
    exit /b 1
)

echo.
echo [2/3] 检查 ZWCAD 是否运行...
tasklist /FI "IMAGENAME eq ZWCAD.exe" | find /I "ZWCAD.exe" >nul
if not errorlevel 1 (
    echo 警告：检测到 ZWCAD 正在运行，安装目录 DLL 会被占用。
    choice /C YN /N /M "是否仍要尝试复制？(Y=继续 / N=退出) "
    if errorlevel 2 (
        echo 已退出。请先完全关闭 ZWCAD，再重新运行本脚本。
        pause
        exit /b 1
    )
)

echo.
echo [3/3] 部署到安装目录...
copy /Y "%SRC%\Slope_ratio.dll" "%DST%\Slope_ratio.dll" >nul
if errorlevel 1 (
    echo 复制 Slope_ratio.dll 失败：文件被占用，请完全关闭 ZWCAD 后重新运行本脚本。
    pause
    exit /b 1
)
copy /Y "%SRC%\Slope_ratio.pdb" "%DST%\Slope_ratio.pdb" >nul
copy /Y "%SRC%\Slope_ratio.xml" "%DST%\Slope_ratio.xml" >nul
if exist "%ROOT%\HW目录模板.xlsx" copy /Y "%ROOT%\HW目录模板.xlsx" "%DST%\HW目录模板.xlsx" >nul

rem 附带的独立滑坡计算程序（HPCal）整目录同步到安装目录
robocopy "%ROOT%\HPCal" "%DST%\HPCal" /E /NFL /NDL /NJH /NJS /NP >nul

rem 附带的独立工程量速算表程序（CAL_quantities）整目录同步到安装目录
robocopy "%ROOT%\CAL_quantities" "%DST%\CAL_quantities" /E /NFL /NDL /NJH /NJS /NP >nul

echo.
echo 部署完成：%DST%\Slope_ratio.dll
echo 请重启 ZWCAD 后加载新版本。
pause
