@echo off
rem ---------------------------------------------------------------------------
rem  FlowTrace updater, double-click edition.
rem
rem  Asks GitHub whether a newer release exists, then updates when you press Y.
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

echo.
echo   Checking GitHub for a newer FlowTrace...
echo.
powershell.exe -NoProfile -NoLogo -ExecutionPolicy Bypass -File "%PS_SCRIPT%" -Check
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
powershell.exe -NoProfile -NoLogo -ExecutionPolicy Bypass -File "%PS_SCRIPT%"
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
