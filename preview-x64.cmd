@echo off
set "DOTNET=E:\Program Files\dotnet\dotnet.exe"
set "PROJ=%~dp0src\WwanSmsToolkit\WwanSmsToolkit.csproj"
echo Building and launching x64 local UI preview...
"%DOTNET%" run --project "%PROJ%" -c Release -r win-x64
if %ERRORLEVEL% NEQ 0 pause
