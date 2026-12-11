@echo off
rem All three: builds the front end, starts the server in its own window, then opens the page once it answers.
rem Release (5170) by default; "wren dev" for dev (5171).
setlocal
call "%~dp0build-web.cmd" || exit /b 1
start "Wren server" cmd /k ""%~dp0start-server.cmd" %~1"
call "%~dp0open-wren.cmd" %~1
