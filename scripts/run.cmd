@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0.."
if not defined WUWA_ROOT set "WUWA_ROOT=%CD%"
REM 局域网/公网接入必须显式设置以下三项（示例）：
REM   set WUWA_HOST=192.168.1.10
REM   set WUWA_HTTP_BIND=0.0.0.0
REM   set WUWA_KCP_BIND=0.0.0.0
if exist "dist\win-x64\wuwa-server.exe" (
  "dist\win-x64\wuwa-server.exe"
) else (
  dotnet run -c Release --project WuwaServer.csproj
)
pause
