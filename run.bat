@echo off
REM Legacy launcher -- after running setup.bat the JamaDownloader.exe sits in
REM this folder directly, so you can also use the Desktop shortcut.
setlocal EnableExtensions
cd /d "%~dp0"

if exist "JamaDownloader.exe" (
    start "" "JamaDownloader.exe"
    exit /b 0
)

REM Fall back to the dev-build exe locations
for %%P in (
    "JamaDownloader\bin\Release\net8.0-windows\JamaDownloader.exe"
    "JamaDownloader\bin\Release\net8.0-windows\win-x64\JamaDownloader.exe"
    "JamaDownloader\bin\Debug\net8.0-windows\JamaDownloader.exe"
) do (
    if exist %%P (
        start "" "%%~P"
        exit /b 0
    )
)

echo App not built yet. Run setup.bat first.
pause
exit /b 1
