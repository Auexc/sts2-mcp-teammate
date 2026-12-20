@echo off
chcp 65001 >nul
title Sts2McpTeammate 一键安装
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Interactive %*
set "setupCode=%ERRORLEVEL%"
echo.
pause
exit /b %setupCode%
