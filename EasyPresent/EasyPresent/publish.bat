@echo off
REM Makes a copy of EasyPresent that runs on any 64-bit Windows 10 / 11 laptop, even one that has
REM nothing installed (the .NET runtime is included). Result: the "publish" folder.
cd /d "%~dp0"
if exist "StageLight.csproj" ren "StageLight.csproj" "StageLight.csproj.old"
if exist "obj" rmdir /s /q "obj"
if exist "publish" rmdir /s /q "publish"
dotnet publish EasyPresent.csproj -c Release -r win-x64 --self-contained true -o publish
if errorlevel 1 (
  echo.
  echo Publish failed. Please read the error above.
  pause
  exit /b 1
)
echo.
echo Done. Open publish\EasyPresent.exe, or copy the whole "publish" folder to another laptop.
echo To make a proper installer (Setup.exe), run make-installer.bat instead.
pause
