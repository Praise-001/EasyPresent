@echo off
REM Builds EasyPresent-Setup.exe: a normal Windows installer anyone can double-click.
REM It needs Inno Setup (free): https://jrsoftware.org/isdl.php  (install it once, on this laptop only).
cd /d "%~dp0"

set ISCC=
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe
if exist "%LocalAppData%\Programs\Inno Setup 6\ISCC.exe" set ISCC=%LocalAppData%\Programs\Inno Setup 6\ISCC.exe
if "%ISCC%"=="" (
  echo Inno Setup was not found. Install it from https://jrsoftware.org/isdl.php and run this again.
  pause
  exit /b 1
)

if exist "StageLight.csproj" ren "StageLight.csproj" "StageLight.csproj.old"
if exist "obj" rmdir /s /q "obj"
if exist "publish" rmdir /s /q "publish"
dotnet publish EasyPresent.csproj -c Release -r win-x64 --self-contained true -o publish
if errorlevel 1 (
  echo Publish failed. Please read the error above.
  pause
  exit /b 1
)

"%ISCC%" installer.iss
if errorlevel 1 (
  echo The installer could not be built. Please read the error above.
  pause
  exit /b 1
)
echo.
echo Done. Your installer is in the "installer" folder: EasyPresent-Setup.exe
pause
