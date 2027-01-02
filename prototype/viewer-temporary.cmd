@echo off
cd /d "%~dp0"
chcp 65001 >nul
dotnet E2EE.dll --viewer --temporary
pause
