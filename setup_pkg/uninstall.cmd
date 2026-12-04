@echo off
setlocal EnableExtensions

rem ===================================================================
rem  DMaster uninstaller
rem
rem  Removes the program files, shortcuts and the registry entry.
rem  The user's downloads and settings are NOT touched by default:
rem  they live in the app's own "data" and "downloads" folders, and
rem  this script asks before deleting anything that could hold real
rem  downloaded files.
rem ===================================================================

set "APPDIR=%LOCALAPPDATA%\Programs\DMaster"
set "STARTMENU=%APPDATA%\Microsoft\Windows\Start Menu\Programs"
set "DESKTOP=%USERPROFILE%\Desktop"
set "UNKEY=HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\DMaster"

echo.
echo   DMaster - Uninstall
echo   ---------------------------------------------
echo.

taskkill /F /IM DMaster.exe >nul 2>&1
timeout /t 2 /nobreak >nul 2>&1

rem --- ask about user data, default = keep ---
set "KEEPDATA=Y"
if exist "%APPDIR%\downloads" (
    echo   The folder below may contain files you downloaded:
    echo     %APPDIR%\downloads
    echo.
    set /p "ANS=  Delete downloaded files as well? [y/N]: "
    if /i "%ANS%"=="y" set "KEEPDATA=N"
)

if "%KEEPDATA%"=="N" (
    rmdir /s /q "%APPDIR%\downloads" >nul 2>&1
    echo   Downloads deleted.
) else (
    echo   Downloads kept.
)

rem --- remove shortcuts ---
if exist "%STARTMENU%\DMaster.lnk" del /f /q "%STARTMENU%\DMaster.lnk" >nul 2>&1
if exist "%DESKTOP%\DMaster.lnk" del /f /q "%DESKTOP%\DMaster.lnk" >nul 2>&1

rem --- remove registry entry ---
reg delete "%UNKEY%" /f >nul 2>&1

rem --- remove program files ---
rmdir /s /q "%APPDIR%" >nul 2>&1

echo.
echo   Uninstalled.
echo.
pause
exit /b 0
