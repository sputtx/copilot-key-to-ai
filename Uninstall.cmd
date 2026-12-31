@echo off
title Copilot Key to AI - Uninstaller
set "TMP_UNINSTALL=%TEMP%\CopilotKeyToAI_uninstall_%RANDOM%.ps1"
copy /Y "%~dp0uninstall.ps1" "%TMP_UNINSTALL%" >nul
cd /d "%TEMP%"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%TMP_UNINSTALL%"
del /F /Q "%TMP_UNINSTALL%" >nul 2>&1
echo.
pause
