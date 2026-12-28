@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Setup.ps1"
set "setupResult=%ERRORLEVEL%"
if not "%setupResult%"=="0" (
    echo Setup did not complete. Read the error above and see README.txt.
    pause
)
exit /b %setupResult%
