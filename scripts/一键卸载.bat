@echo off
chcp 65001 >nul
title Sts2McpTeammate 一键卸载
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
echo.
pause
