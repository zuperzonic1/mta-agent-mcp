@echo off
setlocal
set "ROOT=%~dp0"

rem Prefer the repo-local SDK, but work with a normal .NET installation too.
set "DOTNET_EXE=%ROOT%..\.dotnet\dotnet.exe"
if exist "%DOTNET_EXE%" (
    set "DOTNET_ROOT=%ROOT%..\.dotnet"
    if not defined DOTNET_CLI_HOME set "DOTNET_CLI_HOME=%ROOT%..\.dotnet-home"
    if not defined NUGET_PACKAGES set "NUGET_PACKAGES=%ROOT%..\.nuget-packages"
) else (
    set "DOTNET_EXE=dotnet"
)

set "ASPNETCORE_URLS=http://localhost:5277"
set "ASPNETCORE_ENVIRONMENT=Production"

cd /d "%ROOT%publish"
"%DOTNET_EXE%" "MtaDebugCompanionMcp.Http.dll" >> "%ROOT%mcp.log" 2>&1
