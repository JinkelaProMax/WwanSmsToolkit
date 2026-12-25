@echo off
set "DOTNET=E:\Program Files\dotnet\dotnet.exe"
set "PROJ=%~dp0src\WwanSmsToolkit\WwanSmsToolkit.csproj"

echo [1/2] Publishing native ARM64 release (win-arm64)...
"%DOTNET%" publish "%PROJ%" -c Release -r win-arm64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "%~dp0publish\win-arm64"
if %ERRORLEVEL% NEQ 0 (
    pause
    exit /b %ERRORLEVEL%
)

echo [2/2] Publishing native x64 release (win-x64)...
"%DOTNET%" publish "%PROJ%" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "%~dp0publish\win-x64"
if %ERRORLEVEL% NEQ 0 (
    pause
    exit /b %ERRORLEVEL%
)

echo.
echo Done!
echo   ARM64: %~dp0publish\win-arm64\WwanSmsToolkit.exe
echo   x64  : %~dp0publish\win-x64\WwanSmsToolkit.exe
pause
