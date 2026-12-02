@echo off
REM Locates the installed Visual Studio Build Tools, loads the x64 developer
REM environment (so msbuild/cl.exe are on PATH), then builds FireStudio.sln.
REM Usage: eng\build.cmd [Configuration] [Platform]
REM   e.g. eng\build.cmd Debug x64   (defaults shown)

setlocal

set "CONFIG=%~1"
if "%CONFIG%"=="" set "CONFIG=Debug"
set "PLATFORM=%~2"
if "%PLATFORM%"=="" set "PLATFORM=x64"

set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" (
    echo Could not find vswhere.exe at "%VSWHERE%".
    echo Install "Build Tools for Visual Studio 2026" first: https://visualstudio.microsoft.com/downloads
    exit /b 1
)

for /f "usebackq tokens=*" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do (
    set "VSPATH=%%i"
)

if "%VSPATH%"=="" (
    echo No Visual Studio installation with the C++ build tools was found.
    echo Re-run the installer and enable "Desktop development with C++" plus "C++/CLI support".
    exit /b 1
)

call "%VSPATH%\Common7\Tools\VsDevCmd.bat" -arch=x64 -no_logo
if errorlevel 1 exit /b %errorlevel%

echo.
echo === Building FireStudio.sln (%CONFIG%^|%PLATFORM%) ===
echo.

cd /d "%~dp0.."
msbuild FireStudio.sln -restore -p:Configuration=%CONFIG% -p:Platform=%PLATFORM% -nologo -verbosity:minimal

exit /b %errorlevel%
