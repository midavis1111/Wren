@echo off
rem Starts the Wren server in this window. Release (port 5170) by default; "start-server dev" starts dev (port 5171).
setlocal
set "ROOT=%~dp0.."

if /i "%~1"=="dev" (
    echo Starting dev Wren on http://localhost:5171 ...
    dotnet run --project "%ROOT%\src\Wren.Server" --no-launch-profile
) else (
    echo Starting release Wren on http://localhost:5170 ...
    dotnet run --project "%ROOT%\src\Wren.Server" --no-launch-profile -- --environment Release
)
