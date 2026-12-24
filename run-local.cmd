@echo off
setlocal
set "sdk=%LOCALAPPDATA%\OneCAssist\dotnet-11.0.101"
if exist "%sdk%\dotnet.exe" (
  set "DOTNET_ROOT_X64=%sdk%"
  set "PATH=%sdk%;%PATH%"
)
set "app=%~dp0OneCAssist\bin\Release\net11.0-windows\OneCAssist.exe"
if not exist "%app%" (
  echo Build OneCAssist in Release mode first.
  pause
  exit /b 1
)
start "" "%app%"
