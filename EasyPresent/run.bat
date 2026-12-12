@echo off
REM Builds and starts EasyPresent. Needs the free .NET 10 SDK: https://dotnet.microsoft.com/download
cd /d "%~dp0"

REM The app used to be called StageLight. If an old StageLight.csproj is still in this folder
REM (from unzipping over the old files), set it aside so only EasyPresent builds.
if exist "StageLight.csproj" (
    ren "StageLight.csproj" "StageLight.csproj.old"
    echo Moved the old StageLight.csproj out of the way.
)
if exist "obj" rmdir /s /q "obj"

dotnet run -c Release --project EasyPresent.csproj
if errorlevel 1 pause
