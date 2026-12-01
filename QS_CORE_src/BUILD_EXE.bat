@echo off
REM ============================================================================
REM  QS CORE - build QS_CORE.exe  (double-click this file)
REM  Output: dist\QS_CORE\QS_CORE.exe   +   dist\QS_CORE_v<ver>_win64.zip
REM ============================================================================
setlocal EnableExtensions
cd /d "%~dp0"
title QS CORE - building QS_CORE.exe

set "PY=python"
if exist ".venv\Scripts\python.exe" (
    set "PY=.venv\Scripts\python.exe"
) else (
    py -3.12 -c "1" >nul 2>nul && set "PY=py -3.12"
)
echo Using Python: %PY%
%PY% -c "import sys; print(sys.version)" || goto :nopy

echo.
echo [1/3] Installing build tools and runtime packages ...
%PY% -m pip install --disable-pip-version-check -q "pyinstaller>=6.10" || goto :fail
%PY% -m pip install --disable-pip-version-check -q -r QS_AI_Takeoff\requirements-runtime.txt || goto :fail

echo.
echo [2/3] Building QS_CORE.exe (takes a few minutes) ...
%PY% -m PyInstaller --noconfirm --clean --log-level WARN QS_CORE.spec || goto :fail

echo.
echo [3/3] Zipping the build ...
set "VER=build"
if exist "dist\QS_CORE\VERSION.txt" set /p VER=<"dist\QS_CORE\VERSION.txt"
set "ZIP=dist\QS_CORE_v%VER%_win64.zip"
if exist "%ZIP%" del "%ZIP%"
powershell -NoProfile -Command "Compress-Archive -Path 'dist\QS_CORE' -DestinationPath '%ZIP%' -CompressionLevel Optimal" || echo (zip skipped)

echo.
echo ============================================================================
echo  DONE   dist\QS_CORE\QS_CORE.exe
echo         %ZIP%
echo  Keep QS_CORE.exe together with its _internal and app folders.
echo ============================================================================
start "" explorer "dist\QS_CORE"
pause
exit /b 0

:nopy
echo Python 3.12 was not found. Install it from python.org (tick "Add python.exe to PATH") and run again.
pause
exit /b 1

:fail
echo.
echo BUILD FAILED - see the messages above.
pause
exit /b 1
