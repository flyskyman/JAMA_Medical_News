@echo off
REM JAMA Medical News downloader -- one-time install
REM   1) Verify .NET 8 SDK (offer winget install)
REM   2) Build single-file JamaDownloader.exe
REM   3) Pre-download Whisper small.en model (~466 MB) so the first run is fast
REM   4) Create Desktop shortcut
setlocal EnableExtensions EnableDelayedExpansion
cd /d "%~dp0"

call :find_dotnet
if defined DOTNET_EXE goto :dotnet_ok

echo .NET 8 SDK was not found.
where winget >nul 2>&1
if errorlevel 1 (
    echo winget not available.
    echo Install .NET 8 SDK manually: https://dotnet.microsoft.com/download/dotnet/8.0
    pause
    exit /b 1
)
set /p ANSWER=Install .NET 8 SDK via winget now? [Y/n] 
if /i "!ANSWER!"=="n" (echo Aborted. & pause & exit /b 1)
winget install -e --id Microsoft.DotNet.SDK.8 --accept-package-agreements --accept-source-agreements --silent
call :find_dotnet
if not defined DOTNET_EXE (
    echo dotnet still not found. Open a new Command Prompt and re-run setup.bat.
    pause & exit /b 1
)

:dotnet_ok
echo Using: "%DOTNET_EXE%"
"%DOTNET_EXE%" --version

pushd JamaDownloader
if exist bin rmdir /S /Q bin
if exist obj rmdir /S /Q obj

echo.
echo === Publishing single-file JamaDownloader.exe ===
"%DOTNET_EXE%" publish -c Release -r win-x64 --self-contained false -o "..\_publish" -v quiet
if errorlevel 1 (popd & echo publish failed. & pause & exit /b 1)
popd

if exist JamaDownloader.exe del /q JamaDownloader.exe
copy /Y "_publish\JamaDownloader.exe" "JamaDownloader.exe" >nul
rmdir /S /Q _publish 2>nul

echo.
echo === Pre-downloading Whisper model (one-time, ~466 MB) ===
set "MODEL_DIR=%LocalAppData%\JamaDownloader\models"
set "MODEL_PATH=%MODEL_DIR%\ggml-small.en.bin"
if not exist "%MODEL_DIR%" mkdir "%MODEL_DIR%"
if exist "%MODEL_PATH%" (
    for %%F in ("%MODEL_PATH%") do set "MODEL_SIZE=%%~zF"
    if !MODEL_SIZE! GTR 100000000 (
        echo Model already present at "%MODEL_PATH%"
        goto :model_ok
    )
)
echo Downloading from huggingface.co/ggerganov/whisper.cpp ...
powershell -ExecutionPolicy Bypass -NoProfile -Command ^
  "$ProgressPreference = 'Continue';" ^
  "try { Invoke-WebRequest -Uri 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin' -OutFile '%MODEL_PATH%' -UseBasicParsing } catch { Write-Host $_; exit 1 }"
if errorlevel 1 (
    echo [warn] Model download failed -- the app will retry on first run.
)
:model_ok

echo.
echo === Creating Desktop shortcut ===
powershell -ExecutionPolicy Bypass -NoProfile -Command ^
  "$s = (New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Desktop') + '\JAMA Medical News.lnk');" ^
  "$s.TargetPath = '%CD%\JamaDownloader.exe';" ^
  "$s.WorkingDirectory = '%CD%';" ^
  "$s.IconLocation = '%CD%\JamaDownloader.exe,0';" ^
  "$s.Save()"

echo.
echo ============================================================
echo  Install complete.
echo  Run JamaDownloader.exe (or use the new Desktop shortcut).
echo ============================================================
pause
exit /b 0

:find_dotnet
set "DOTNET_EXE="
where dotnet >nul 2>&1
if not errorlevel 1 (
    for /f "delims=" %%i in ('where dotnet') do if not defined DOTNET_EXE set "DOTNET_EXE=%%i"
)
if not defined DOTNET_EXE if exist "%ProgramFiles%\dotnet\dotnet.exe" set "DOTNET_EXE=%ProgramFiles%\dotnet\dotnet.exe"
if not defined DOTNET_EXE if exist "%LocalAppData%\Microsoft\dotnet\dotnet.exe" set "DOTNET_EXE=%LocalAppData%\Microsoft\dotnet\dotnet.exe"
exit /b 0
