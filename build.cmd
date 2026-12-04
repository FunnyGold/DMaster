@echo off
setlocal
cd /d "%~dp0"

echo === build DMaster ===
dotnet build src\DMaster.App\DMaster.App.csproj -c Release -r win-x64 -p:SelfContained=false --no-incremental -v q --nologo
if errorlevel 1 goto fail

rem Publish into a temp dir, then copy only the needed files into dist.
rem dist also holds the user's real downloads\ and data\ folders - never touch them.
rem
rem Do NOT enable IncludeNativeLibrariesForSelfExtract. With it the single-file
rem host must unpack native libs into %TEMP%\.net\<app>\ before managed code runs,
rem and on this machine %TEMP% is not writable, so the app exits immediately with
rem "Failure processing application bundle ... Error code 5".
rem Instead WebView2Loader.dll sits next to the exe.
if exist publish_tmp rmdir /s /q publish_tmp
dotnet publish src\DMaster.App\DMaster.App.csproj -c Release -r win-x64 --no-build -p:SelfContained=false -p:PublishSingleFile=true -o publish_tmp -v q --nologo
if errorlevel 1 goto fail

if not exist dist mkdir dist

copy /y publish_tmp\DMaster.exe dist\DMaster.exe >nul
if errorlevel 1 goto fail

rem WebView2 native loader must live beside the exe for dynamic scanning
for %%f in (publish_tmp\*.dll) do copy /y "%%f" dist\ >nul

rmdir /s /q publish_tmp

if exist browser-extension (
  if exist dist\extension rmdir /s /q dist\extension
  xcopy browser-extension dist\extension /E /I /Q >nul
)

echo.
echo EXE : %~dp0dist\DMaster.exe
echo EXT : %~dp0dist\extension
exit /b 0

:fail
if exist publish_tmp rmdir /s /q publish_tmp
echo.
echo Build failed - see the errors above.
exit /b 1
