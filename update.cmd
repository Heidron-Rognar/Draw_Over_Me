@echo off
rem ---------------------------------------------------------------------------
rem  FlowTrace updater for Windows cmd.
rem
rem  update.cmd                     install or update to the latest release
rem  update.cmd --check             report only (exit 2 when an update exists)
rem  update.cmd --source            update to origin/main, rebuild and deploy
rem  update.cmd --rollback          back to the previously installed version
rem  update.cmd --uninstall         remove the Revit manifests
rem  update.cmd --revit 2024,2025   limit to specific Revit years
rem  update.cmd --help              full list of options
rem
rem  The real work happens in tools\Update-FlowTrace.ps1; this file only
rem  normalises "--flag" into "-flag" so both spellings work in cmd.
rem ---------------------------------------------------------------------------
setlocal EnableExtensions EnableDelayedExpansion

set "PS_SCRIPT=%~dp0tools\Update-FlowTrace.ps1"

if not exist "%PS_SCRIPT%" (
    echo.
    echo   x Cannot find tools\Update-FlowTrace.ps1
    echo     Run update.cmd from the root of the FlowTrace checkout.
    echo.
    exit /b 1
)

where powershell.exe >nul 2>nul
if errorlevel 1 (
    echo.
    echo   x Windows PowerShell was not found on PATH.
    echo     FlowTrace needs Windows PowerShell 5.1 or newer.
    echo.
    exit /b 1
)

set "ARGS="
if not "%~1"=="" (
    for %%A in (%*) do call :Normalize "%%~A"
)

rem A marker, then the exit code: if the marker appears and the banner does not, Windows
rem PowerShell produced nothing at all, which is a machine problem rather than a script bug.
echo   ^> powershell -File tools\Update-FlowTrace.ps1 !ARGS!
powershell.exe -NoProfile -NoLogo -ExecutionPolicy Bypass -File "%PS_SCRIPT%" !ARGS!
set "RC=%ERRORLEVEL%"
if not "%RC%"=="0" (
    echo.
    echo   x updater exited with code %RC%
)
exit /b %RC%

:Normalize
rem Accepts "--flag" and "-flag" alike, and keeps quotes for paths with spaces.
rem PowerShell parameter names contain no hyphens, so "--no-pull" has to arrive at the
rem script as "-nopull" (it binds to -NoPull). Only arguments that start with a dash are
rem treated as flags; values (paths, versions, years) keep their hyphens.
set "VALUE=%~1"
if not "!VALUE:~0,1!"=="-" goto :NormalizeValue
set "VALUE=!VALUE:-=!"
set "VALUE=-!VALUE!"
:NormalizeValue
set "WRAPPED=!VALUE!"
echo(!VALUE!| findstr /C:" " >nul
if not errorlevel 1 set "WRAPPED="!VALUE!""
set "ARGS=!ARGS! !WRAPPED!"
goto :eof
