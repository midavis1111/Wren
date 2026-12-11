@echo off
rem Builds the front end into the server's wwwroot. Installs the packages first if this checkout has none.
setlocal
set "ROOT=%~dp0.."

if not exist "%ROOT%\web\node_modules" (
    echo Installing front-end packages...
    call npm ci --prefix "%ROOT%\web" || goto :failed
)

echo Building the front end...
call npm run build --prefix "%ROOT%\web" || goto :failed
echo Front end built.
exit /b 0

:failed
echo Front-end build failed.
exit /b 1
