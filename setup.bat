@echo off
setlocal
pushd "%~dp0" || exit /b 1
dotnet build .github\style\CheckStyle.csproj --nologo -v:q -o .github\style\bin\setup
if errorlevel 1 (
    echo Setup requires the .NET 10 SDK. Check the build output above.
    set "result=1"
) else (
    powershell.exe -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File ".github\style\bin\setup\Setup.ps1" %*
    if errorlevel 1 (set "result=1") else (set "result=0")
)
popd
if "%~1"=="" pause
exit /b %result%
