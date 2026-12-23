@echo off
chcp 65001 >nul
set "HERE=%~dp0"
where pwsh >nul 2>nul
if %errorlevel%==0 (
  pwsh -NoProfile -ExecutionPolicy Bypass -File "%HERE%backup_sources.ps1" %*
) else (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%backup_sources.ps1" %*
)
pause
