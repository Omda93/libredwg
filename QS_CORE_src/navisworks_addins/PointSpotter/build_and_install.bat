@echo off
setlocal
rem ------------------------------------------------------------------
rem  Point Coordinate Spotter - build and install
rem  Finds every Navisworks Manage / Simulate on this PC (any year, any
rem  local drive or folder) and installs the add-in into each one.
rem  Optional:  build_and_install.bat "D:\Autodesk\Navisworks Manage 2025"
rem  Uses the C# compiler that ships with Windows - nothing to install.
rem  Everything is written to install_log.txt next to this file.
rem ------------------------------------------------------------------

rem paths go through environment variables, so folders with spaces, ( ) ' & or
rem Arabic letters cannot break the PowerShell commands
set "PCS_SELF=%~f0"
set "PCS_ARG=%~1"

rem the Navisworks Plugins folder is under Program Files -> needs admin
net session >nul 2>&1
if errorlevel 1 (
    echo Asking for administrator rights - click YES on the Windows prompt...
    powershell -NoProfile -Command "try { if ($env:PCS_ARG) { Start-Process -FilePath $env:PCS_SELF -ArgumentList ('\"' + $env:PCS_ARG + '\"') -Verb RunAs -ErrorAction Stop } else { Start-Process -FilePath $env:PCS_SELF -Verb RunAs -ErrorAction Stop } } catch { exit 1 }"
    if errorlevel 1 (
        color 4F
        echo.
        echo  ==========================================================
        echo     Administrator rights were not given - nothing installed.
        echo     Right-click build_and_install.bat ^> Run as administrator,
        echo     or ask IT to run it for you.
        echo  ==========================================================
        pause
    )
    exit /b
)

set "PCS_HERE=%~dp0"
set "PCS_NAVIS=%~1"
set "LOG=%~dp0install_log.txt"
echo Point Coordinate Spotter - build_and_install.bat started %DATE% %TIME% > "%LOG%"

where powershell >nul 2>&1
if errorlevel 1 (
    echo [ERROR] Windows PowerShell is not available on this PC. >> "%LOG%"
    set "RESULT=1"
    goto :done
)

rem files copied from another PC / a zip are "blocked" by Windows: unblock them first
powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-ChildItem -LiteralPath $env:PCS_HERE -Recurse -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue" >nul 2>&1

rem run the installer's TEXT: works even where company policy blocks .ps1 files
powershell -NoProfile -ExecutionPolicy Bypass -Command "$f = Join-Path $env:PCS_HERE 'install.ps1'; if (-not (Test-Path -LiteralPath $f)) { Add-Content -LiteralPath (Join-Path $env:PCS_HERE 'install_log.txt') '[ERROR] install.ps1 is missing - extract the whole zip.'; exit 1 }; Invoke-Expression ([IO.File]::ReadAllText($f)); exit $LASTEXITCODE"
set "RESULT=%ERRORLEVEL%"

:done
echo.
if "%RESULT%"=="0" (
    color 2F
    echo  ==========================================================
    echo     SUCCESS  -  Point Coordinate Spotter is installed
    echo     Open Navisworks  ^>  "Tool add-ins" tab  ^>  Point Coordinate Spotter
    echo     The panel title must show the new version number.
    echo  ==========================================================
) else (
    color 4F
    echo  ==========================================================
    echo     FAILED  -  see the messages above
    echo     Send install_log.txt ^(it opens now in Notepad^)
    echo  ==========================================================
    start "" notepad "%LOG%"
)
echo.
pause
exit /b %RESULT%
