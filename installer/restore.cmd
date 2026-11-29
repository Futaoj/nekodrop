@echo off
rem nekodrop one-click rollback: gives the Wi-Fi card back to Intel's driver.
rem Double-click it; it asks for administrator rights. Log: %ProgramData%\nekodrop\restore.log
setlocal DisableDelayedExpansion
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0restore.ps1" -Elevate %*
set "rc=%errorlevel%"
echo.
pause
exit /b %rc%
