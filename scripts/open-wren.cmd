@echo off
rem Waits up to 2 minutes for Wren to answer, then opens it in the default browser. "open-wren dev" opens dev (5171).
setlocal
set "PORT=5170"
if /i "%~1"=="dev" set "PORT=5171"
set "URL=http://localhost:%PORT%/"
set /a TRIES=0

echo Waiting for Wren on %URL% ...
:wait
curl.exe -s -o nul --max-time 2 "%URL%" && goto :open
set /a TRIES+=1
if %TRIES% geq 60 (
    echo Wren did not answer on %URL% after 2 minutes.
    exit /b 1
)
rem ping, not timeout: timeout fails without a console, and Git Bash puts its own timeout on PATH.
ping -n 3 127.0.0.1 >nul
goto :wait

:open
start "" "%URL%"
exit /b 0
