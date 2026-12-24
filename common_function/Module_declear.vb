Module Module_declear
    Public app_name As String = "【寒武岩土工具箱】"

    ' 名称前缀：图层 / 块 / 文字样式 / 导出文件名的统一开头，默认 HW
    Public app_name_simple As String = "HW"
    Public prefix_name As String = "【HW】"
    ' 图框数据库配置文件（导出图号图名、批量改图号共用），固定文件名，置于程序目录或桌面
    Public FRAME_DB_FILE As String = "HW图框数据库.txt"
    ' 目录模板文件（一键生成/导出目录共用），固定文件名，置于程序目录或桌面
    Public CATALOG_TPL_FILE As String = "HW目录模板.xlsx"
    ' 附带的独立滑坡计算程序（HPCal）子目录与可执行文件名，置于插件目录下
    Public HPCAL_DIR As String = "HPCal"
    Public HPCAL_EXE As String = "HPCal.exe"
    ' 附带的独立工程量速算表程序（CAL_quantities）子目录与可执行文件名，置于插件目录下
    Public CAL_DIR As String = "CAL_quantities"
    Public CAL_EXE As String = "CAL_quantities.exe"
End Module
