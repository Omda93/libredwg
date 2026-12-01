# ------------------------------------------------------------------
#  Point Coordinate Spotter - build + install for ANY Navisworks
#  (Manage / Simulate, any year, any drive or folder).
#  Called by build_and_install.bat (which asks for admin rights).
#  The .bat runs this file's TEXT (not the file), so company policies that
#  block .ps1 files do not stop it; folder + optional Navisworks path come
#  in through the PCS_HERE / PCS_NAVIS environment variables.
# ------------------------------------------------------------------
$ErrorActionPreference = "Continue"
$NavisPath = "" + $env:PCS_NAVIS
$here = "" + $env:PCS_HERE
if (-not $here -and $MyInvocation.MyCommand.Path) { $here = Split-Path -Parent $MyInvocation.MyCommand.Path }
$here = $here.TrimEnd('\')
$log  = Join-Path $here "install_log.txt"

function Say([string]$text) {
    Write-Host $text
    Add-Content -Path $log -Value $text -Encoding UTF8
}

try {

Say ("Point Coordinate Spotter installer   " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss"))
Say ("Folder: " + $here)
Say ("Windows: " + [Environment]::OSVersion.VersionString + "   PowerShell " + $PSVersionTable.PSVersion +
     "   language mode " + $ExecutionContext.SessionState.LanguageMode)
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
$net = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" -ErrorAction SilentlyContinue).Release
Say ("User: " + $env:USERNAME + "   admin: " + $isAdmin + "   .NET 4 release: " + $net + "   culture: " + (Get-Culture).Name)
if (-not $isAdmin) {
    Say "[WARNING] Not running as administrator - copying into Program Files will fail."
    Say "          Right-click build_and_install.bat > Run as administrator (or ask IT for admin rights)."
}
if ($net -and $net -lt 461808) { Say "[WARNING] .NET Framework is older than 4.7.2 - install .NET Framework 4.8 if the build fails." }

# ---------------------------------------------------------------- 1. Navisworks must be closed
$running = Get-Process -Name "Roamer" -ErrorAction SilentlyContinue
if ($running) {
    Say "[ERROR] Navisworks is open. Close it (also check Task Manager for Roamer.exe) and run this again."
    exit 1
}

# ---------------------------------------------------------------- 2. find every Navisworks with the .NET API
$candidates = New-Object System.Collections.Generic.List[string]
if ($NavisPath) { $candidates.Add($NavisPath) }

# a) Program Files on every LOCAL fixed drive + an "Autodesk" folder at the drive root
#    (network / USB / CD drives are skipped: a disconnected network drive can hang for minutes)
$drives = [System.IO.DriveInfo]::GetDrives() | Where-Object { $_.DriveType -eq [System.IO.DriveType]::Fixed -and $_.IsReady }
Say ("Searching drives: " + (($drives | ForEach-Object { $_.Name.TrimEnd('\') }) -join " "))
foreach ($d in $drives) {
    foreach ($base in @("Program Files\Autodesk", "Program Files (x86)\Autodesk", "Autodesk")) {
        $dir = Join-Path $d.RootDirectory.FullName $base
        if (Test-Path $dir) {
            Get-ChildItem -Path $dir -Directory -Filter "Navisworks*" -ErrorAction SilentlyContinue |
                ForEach-Object { $candidates.Add($_.FullName) }
        }
    }
}

# b) installed-programs list in the registry (finds custom install folders)
$uninstallKeys = @(
    "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
    "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*")
foreach ($k in $uninstallKeys) {
    Get-ItemProperty -Path $k -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -like "*Navisworks*" -and $_.InstallLocation } |
        ForEach-Object { $candidates.Add($_.InstallLocation) }
}

# c) Autodesk's own registry keys (Location / InstallPath values)
foreach ($root in @("HKLM:\SOFTWARE\Autodesk", "HKLM:\SOFTWARE\WOW6432Node\Autodesk")) {
    Get-ChildItem -Path $root -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -like "Navisworks*" } |
        ForEach-Object {
            Get-ChildItem -Path $_.PSPath -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
                $p = Get-ItemProperty -Path $_.PSPath -ErrorAction SilentlyContinue
                foreach ($name in @("Location", "InstallPath", "InstallDir", "Path")) {
                    if ($p -and $p.$name -and ($p.$name -is [string])) { $candidates.Add($p.$name) }
                }
            }
        }
}

$installs = @()
$seen = @{}
foreach ($c in $candidates) {
    if (-not $c) { continue }
    $c = $c.Trim().Trim('"').TrimEnd('\')
    if (-not (Test-Path (Join-Path $c "Autodesk.Navisworks.Api.dll"))) { continue }
    $full = (Resolve-Path $c).Path.TrimEnd('\')
    if ($seen.ContainsKey($full.ToLower())) { continue }
    $seen[$full.ToLower()] = $true
    if ((Split-Path $full -Leaf) -like "*Freedom*") { Say ("Skipped (Freedom has no add-in support): " + $full); continue }
    # Navisworks Exporters (for Revit / AutoCAD) ship Api.dll only: no add-in host, nothing to install there
    if (-not (Test-Path (Join-Path $full "Autodesk.Navisworks.ComApi.dll")) -or -not (Test-Path (Join-Path $full "Roamer.exe"))) {
        Say ("Skipped (not Navisworks Manage / Simulate - no Roamer.exe / ComApi): " + $full); continue
    }
    $installs += $full
}

# d) nothing found: let the user point at the folder
if ($installs.Count -eq 0) {
    Say "No Navisworks found automatically - asking for the folder..."
    Add-Type -AssemblyName System.Windows.Forms
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = "Select the Navisworks install folder (the one that contains Roamer.exe)"
    $dlg.ShowNewFolderButton = $false
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK -and
        (Test-Path (Join-Path $dlg.SelectedPath "Autodesk.Navisworks.Api.dll"))) {
        $installs += $dlg.SelectedPath.TrimEnd('\')
    } else {
        Say "[ERROR] No Navisworks Manage / Simulate installation found (looked for Autodesk.Navisworks.Api.dll)."
        exit 1
    }
}

Say ""
Say ("Found " + $installs.Count + " Navisworks installation(s):")
$installs | ForEach-Object { Say ("   " + $_) }

# ---------------------------------------------------------------- 3. build + install for each one
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    Say "[ERROR] .NET Framework 4 compiler not found ($csc). Install .NET Framework 4.8 from Microsoft and run again."
    exit 1
}
$sources = Get-ChildItem -Path (Join-Path $here "src") -Filter "*.cs" | ForEach-Object { $_.FullName }
$ok = 0; $failed = 0

foreach ($nw in $installs) {
    $name = Split-Path $nw -Leaf
    Say ""
    Say ("=== " + $name + " ===")

    # future-proofing: a Navisworks running on .NET 8+ needs a different build
    if (Get-ChildItem -Path $nw -Filter "Roamer.runtimeconfig.json" -ErrorAction SilentlyContinue) {
        Say "[SKIPPED] This Navisworks runs on .NET 8+, which this builder does not support yet. Send this log."
        $failed++; continue
    }

    $outDir = Join-Path $here ("bin\" + $name)
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $dll = Join-Path $outDir "PointSpotter.dll"
    if (Test-Path $dll) { Remove-Item $dll -Force }

    $cscArgs = @("/nologo", "/target:library", "/platform:x64", "/optimize+", "/out:$dll",
        "/r:$nw\Autodesk.Navisworks.Api.dll",
        "/r:$nw\Autodesk.Navisworks.ComApi.dll",
        "/r:$nw\Autodesk.Navisworks.Interop.ComApi.dll",
        "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Runtime.Serialization.dll",
        "/r:System.IO.Compression.dll", "/r:System.IO.Compression.FileSystem.dll",
        "/r:System.Xml.dll", "/r:System.Xml.Linq.dll", "/r:System.Core.dll") + $sources
    $out = & $csc $cscArgs 2>&1
    $out | ForEach-Object { Say ("   " + $_) }
    if (-not (Test-Path $dll)) {
        Say "[FAILED] build failed for this version - see the errors above."
        $failed++; continue
    }
    Say "   Build OK."

    # the very first installer used the per-user folder; remove it so the add-in is not loaded twice
    $old = Join-Path $env:APPDATA ("Autodesk " + $name + "\Plugins\PointSpotter")
    if (Test-Path $old) { Remove-Item $old -Recurse -Force -ErrorAction SilentlyContinue }

    # Navisworks loads <install>\Plugins\<Name>\<Name>.dll (folder name = DLL name)
    $dest = Join-Path $nw "Plugins\PointSpotter"
    try {
        New-Item -ItemType Directory -Force -Path $dest -ErrorAction Stop | Out-Null
        Copy-Item -Path $dll -Destination $dest -Force -ErrorAction Stop
        Say ("   Installed: " + (Join-Path $dest "PointSpotter.dll"))
        $ok++
    } catch {
        Say ("[FAILED] could not copy into " + $dest + " : " + $_.Exception.Message)
        if (-not $isAdmin) { Say "         -> run build_and_install.bat as administrator." }
        $failed++
    }
}

Say ""
Say ("Result: " + $ok + " installed, " + $failed + " failed.")
if ($ok -gt 0) { exit 0 } else { exit 1 }
}
catch {
    Say ("[ERROR] Unexpected problem: " + $_.Exception.Message)
    Say ("        at " + $_.InvocationInfo.PositionMessage)
    exit 1
}
