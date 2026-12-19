@echo off
rem ---------------------------------------------------------------------------
rem  FlowTrace updater, double-click edition.
rem
rem  Asks GitHub whether a newer release exists, then updates when you press Y.
rem  With --source it tracks origin/main instead (git pull + dotnet build on Y).
rem  The scripted, prompt-free version is update.cmd in the same folder.
rem ---------------------------------------------------------------------------
setlocal EnableExtensions EnableDelayedExpansion
title FlowTrace updater

if /I "%~1"=="--shortcut" goto :shortcut
if /I "%~1"=="--shortcut-desktop" goto :shortcutdesktop

set "PS_SCRIPT=%~dp0tools\Update-FlowTrace.ps1"
if not exist "%PS_SCRIPT%" (
    echo.
    echo   x Cannot find tools\Update-FlowTrace.ps1 next to this file.
    echo     Run this from the FlowTrace checkout.
    set "RC=1"
    goto :done
)

rem --source tracks origin/main instead of the latest release: the check fetches
rem for new commits, and Y runs git pull + dotnet build + deploy (git + .NET SDK).
set "ARG=%~1"
if /I "%ARG:~0,2%"=="--" set "ARG=%ARG:~2%"
if /I "%ARG:~0,1%"=="-" set "ARG=%ARG:~1%"
set "EXTRA="
set "CHECKMSG=Checking GitHub for a newer FlowTrace..."
if /I "%ARG%"=="source" set "EXTRA= -Source"
if not "%EXTRA%"=="" set "CHECKMSG=Checking origin/main for newer commits..."

echo.
echo   %CHECKMSG%
echo.
powershell.exe -NoProfile -NoLogo -ExecutionPolicy Bypass -File "%PS_SCRIPT%" -Check%EXTRA%
set "RC=%ERRORLEVEL%"

if "%RC%"=="2" goto :offer
if "%RC%"=="0" goto :uptodate
if "%RC%"=="3" goto :uptodate
echo.
echo   x The check failed with code %RC%. Nothing was changed.
goto :done

:offer
choice /C YN /N /M "  Update now?   [Y] yes   [N] no "
if errorlevel 2 goto :declined
echo.
powershell.exe -NoProfile -NoLogo -ExecutionPolicy Bypass -File "%PS_SCRIPT%"%EXTRA%
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo   + Done. Restart Revit to load the new build.
) else (
    echo   x The update failed with code %RC%. Your current build is still installed.
)
goto :done

:declined
echo.
echo   Nothing changed.
goto :done

:uptodate
echo.
echo   + Nothing to do.
goto :done

:done
echo.
pause
exit /b %RC%

:shortcut
powershell.exe -NoProfile -NoLogo -ExecutionPolicy Bypass -File "%~dp0tools\New-StartMenuShortcut.ps1"
echo.
pause
exit /b 0

:shortcutdesktop
powershell.exe -NoProfile -NoLogo -ExecutionPolicy Bypass -File "%~dp0tools\New-StartMenuShortcut.ps1" -Desktop
echo.
pause
exit /b 0
