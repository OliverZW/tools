@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "buildExit=1"
pushd "%~dp0" || goto :finish

if exist ".build\dotnet\dotnet.exe" (
    set "PATH=%CD%\.build\dotnet;%PATH%"
) else if exist "..\atlas\.build\dotnet\dotnet.exe" (
    set "PATH=%CD%\..\atlas\.build\dotnet;%PATH%"
)
if not defined NUGET_PACKAGES if exist ".build\packages\." set "NUGET_PACKAGES=%CD%\.build\packages"
if not defined NUGET_PACKAGES if exist ".build\nuget\." set "NUGET_PACKAGES=%CD%\.build\nuget"
if not defined DOTNET_CLI_HOME set "DOTNET_CLI_HOME=%CD%\.build\cli"
set "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=0"

set "toolPublishMode="
if "%~1"=="" (
    echo 1. Self-contained ^(includes .NET 10 runtime^)
    echo 2. Framework-dependent ^(requires .NET 10 Desktop Runtime^)
    "%SystemRoot%\System32\choice.exe" /C 12 /N /M "Choose a publish mode [1/2]: "
    if errorlevel 3 goto :popAndFinish
    if not errorlevel 1 goto :popAndFinish
    if errorlevel 2 set "toolPublishMode=-Mode FrameworkDependent"
)

"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File ".\scripts\publish.ps1" %toolPublishMode% %*
set "buildExit=%ERRORLEVEL%"

:popAndFinish
popd

:finish
if not "%buildExit%"=="0" echo Build failed with exit code %buildExit%.
if "%~1"=="" pause
exit /b %buildExit%
