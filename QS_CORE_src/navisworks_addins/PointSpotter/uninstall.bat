@echo off
rem Removes Point Coordinate Spotter from every Navisworks on this PC (any year, any drive).
net session >nul 2>&1
if errorlevel 1 (
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$dirs = @(); foreach ($d in Get-PSDrive -PSProvider FileSystem) { foreach ($b in 'Program Files\Autodesk','Program Files (x86)\Autodesk','Autodesk') { $p = Join-Path $d.Root $b; if (Test-Path $p) { $dirs += Get-ChildItem $p -Directory -Filter 'Navisworks*' -ErrorAction SilentlyContinue } } };" ^
  "foreach ($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*') { Get-ItemProperty $k -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*Navisworks*' -and $_.InstallLocation -and (Test-Path $_.InstallLocation) } | ForEach-Object { $dirs += Get-Item $_.InstallLocation } };" ^
  "$n = 0; foreach ($x in ($dirs | Sort-Object FullName -Unique)) { $t = Join-Path $x.FullName 'Plugins\PointSpotter'; if (Test-Path $t) { Remove-Item $t -Recurse -Force; Write-Host ('Removed ' + $t); $n++ } };" ^
  "Write-Host ('Done - removed from ' + $n + ' Navisworks installation(s).')"
pause
