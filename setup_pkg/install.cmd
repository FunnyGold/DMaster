@echo off
setlocal EnableExtensions

rem ===================================================================
rem  DMaster installer (self-extracting payload)
rem
rem  This script is launched by the IExpress wrapper after it unpacks
rem  the payload. It copies the application into the user's local
rem  Programs folder, creates shortcuts and registers an uninstaller.
rem
rem  Per-user install: no admin rights required, nothing written to
rem  Program Files or HKLM.
rem ===================================================================

set "SRC=%~dp0"
set "APPDIR=%LOCALAPPDATA%\Programs\DMaster"
set "STARTMENU=%APPDATA%\Microsoft\Windows\Start Menu\Programs"
set "DESKTOP=%USERPROFILE%\Desktop"

echo.
echo   DMaster
echo   ---------------------------------------------
echo   Installing to: %APPDIR%
echo.

rem --- make sure nothing is running and holding the exe ---
taskkill /F /IM DMaster.exe >nul 2>&1
timeout /t 2 /nobreak >nul 2>&1

rem --- copy program files ---
if not exist "%APPDIR%" mkdir "%APPDIR%"
if errorlevel 1 goto :fail

xcopy "%SRC%app\*" "%APPDIR%\" /E /I /Y /Q >nul
if errorlevel 1 goto :fail

rem --- keep an uninstaller next to the app ---
if exist "%SRC%uninstall.cmd" copy /y "%SRC%uninstall.cmd" "%APPDIR%\uninstall.cmd" >nul

rem --- shortcuts ---
set "ICON=%APPDIR%\DMaster.exe"
set "LNK=%STARTMENU%\DMaster.lnk"
set "PS1=%TEMP%\dmaster_lnk.ps1"

> "%PS1%" echo $s = (New-Object -ComObject WScript.Shell).CreateShortcut('%LNK%')
>>"%PS1%" echo $s.TargetPath = '%ICON%'
>>"%PS1%" echo $s.WorkingDirectory = '%APPDIR%'
>>"%PS1%" echo $s.IconLocation = '%ICON%,0'
>>"%PS1%" echo $s.Description = 'DMaster downloader'
>>"%PS1%" echo $s.Save()
>>"%PS1%" echo $d = (New-Object -ComObject WScript.Shell).CreateShortcut('%DESKTOP%\DMaster.lnk')
>>"%PS1%" echo $d.TargetPath = '%ICON%'
>>"%PS1%" echo $d.WorkingDirectory = '%APPDIR%'
>>"%PS1%" echo $d.IconLocation = '%ICON%,0'
>>"%PS1%" echo $d.Description = 'DMaster downloader'
>>"%PS1%" echo $d.Save()

powershell -NoProfile -ExecutionPolicy Bypass -File "%PS1%" >nul 2>&1
del "%PS1%" >nul 2>&1

rem --- register uninstall entry (per user) ---
set "UNKEY=HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\DMaster"
reg add "%UNKEY%" /v DisplayName       /t REG_SZ /d "DMaster" /f >nul
reg add "%UNKEY%" /v DisplayVersion    /t REG_SZ /d "1.24.6" /f >nul
reg add "%UNKEY%" /v Publisher         /t REG_SZ /d "DMaster" /f >nul
reg add "%UNKEY%" /v DisplayIcon       /t REG_SZ /d "%APPDIR%\DMaster.exe,0" /f >nul
reg add "%UNKEY%" /v InstallLocation   /t REG_SZ /d "%APPDIR%" /f >nul
reg add "%UNKEY%" /v UninstallString   /t REG_SZ /d "\"%APPDIR%\uninstall.cmd\"" /f >nul
reg add "%UNKEY%" /v NoModify          /t REG_DWORD /d 1 /f >nul
reg add "%UNKEY%" /v NoRepair          /t REG_DWORD /d 1 /f >nul

rem --- seed a default data folder config on first install ---
if not exist "%APPDIR%\data" mkdir "%APPDIR%\data"

echo.
echo   Done. Shortcuts created on Desktop and in the Start Menu.
echo.
echo   Launching DMaster...
start "" "%ICON%"

exit /b 0

:fail
echo.
echo   Installation failed. Nothing was written outside:
echo   %APPDIR%
echo.
pause
exit /b 1
