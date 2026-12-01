# -*- mode: python ; coding: utf-8 -*-
# PyInstaller spec for QS_CORE.exe  -  run through BUILD_EXE.bat (or: python -m PyInstaller --noconfirm QS_CORE.spec)
#
# Result:  dist\QS_CORE\QS_CORE.exe  +  _internal\ (runtime)  +  app\ (QS CORE sources, QS_AI_Takeoff, add-ins)
# The app modules are analysed so every package they need is bundled, then removed from the archive and shipped
# as plain files in app\ - paths built from __file__ (config, icon, music, LISP, logs, output) keep working.
import fnmatch
import json
import os
import re
import shutil

from PyInstaller.utils.hooks import collect_submodules
try:                                                    # Windows only (exe properties: product / version)
    from PyInstaller.utils.win32.versioninfo import (FixedFileInfo, StringFileInfo, StringStruct, StringTable,
                                                     VarFileInfo, VarStruct, VSVersionInfo)
except ImportError:
    VSVersionInfo = None

SRC = os.path.abspath(SPECPATH)
QS_AI = os.path.join(SRC, "QS_AI_Takeoff")
ICON = os.path.join(QS_AI, "config", "qs_core.ico")

# ---- version from the app (APP_VERSION = "8.9") --------------------------------------------------------------
with open(os.path.join(SRC, "dwg_measure_extractor_v6.py"), encoding="utf-8") as _f:
    _m = re.search(r'^APP_VERSION\s*=\s*"([^"]+)"', _f.read(), re.M)
APP_VERSION = _m.group(1) if _m else "1.0"
_nums = [int(x) for x in re.findall(r"\d+", APP_VERSION)][:4]
_nums += [0] * (4 - len(_nums))

# ---- the app's own modules (shipped as files in app\, not inside the exe) ------------------------------------
TOP_FILES = ["dwg_measure_extractor_v6.py", "QS_CORE.pyw", "qs_quality.py", "qs_spotter.py", "qs_ffe_takeoff.py",
             "qs_strip_page.py", "qs_strip_takeoff.py", "qs_runsafe.py", "qs_xlsx_fast.py"]
QS_PACKAGES = ["gui", "services", "engine", "reports"]


def _pkg_modules(pkg):
    out = []
    d = os.path.join(QS_AI, pkg)
    for f in sorted(os.listdir(d)):
        if f.endswith(".py"):
            out.append(pkg if f == "__init__.py" else "%s.%s" % (pkg, f[:-3]))
    return out


OWN_TOP = {os.path.splitext(f)[0] for f in TOP_FILES if f.endswith(".py")} | set(QS_PACKAGES) | {"main"}
own_hidden = [m for m in OWN_TOP if m not in QS_PACKAGES] + [m for p in QS_PACKAGES for m in _pkg_modules(p)]

# packages that load parts of themselves dynamically
third_party = []
for pkg in ("ezdxf", "openpyxl", "shapely", "win32com", "fitz", "pymupdf", "PIL", "lxml"):
    try:
        third_party += collect_submodules(pkg, filter=lambda n: ".tests" not in n and ".test_" not in n)
    except Exception as e:  # noqa: BLE001
        print("[spec] skip %s: %s" % (pkg, e))
third_party += ["pythoncom", "pywintypes", "win32api", "win32con", "win32gui", "winreg",
                "tkinter", "tkinter.ttk", "tkinter.filedialog", "tkinter.messagebox", "tkinter.font",
                "concurrent.futures.process", "multiprocessing.pool"]

a = Analysis(
    ["QS_CORE_exe.py"],
    pathex=[SRC, QS_AI],
    binaries=[],
    datas=[],
    hiddenimports=own_hidden + third_party,
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=["pytest", "cv2", "scipy", "matplotlib", "IPython", "jupyter", "notebook", "pandas.tests",
              "numpy.tests", "PyQt5", "PyQt6", "PySide2", "PySide6"],
    noarchive=False,
    optimize=0,
)

# drop the app's own modules from the archive -> the files in app\ are imported instead
a.pure = [e for e in a.pure if e[0].split(".")[0] not in OWN_TOP]

pyz = PYZ(a.pure)

version = None if VSVersionInfo is None else VSVersionInfo(
    ffi=FixedFileInfo(filevers=tuple(_nums), prodvers=tuple(_nums), mask=0x3F, flags=0x0, OS=0x40004,
                      fileType=0x1, subtype=0x0, date=(0, 0)),
    kids=[
        StringFileInfo([StringTable("040904B0", [
            StringStruct("CompanyName", "MOBCO Construction"),
            StringStruct("FileDescription", "QS CORE - Quantity Surveying Platform"),
            StringStruct("FileVersion", APP_VERSION),
            StringStruct("InternalName", "QS_CORE"),
            StringStruct("OriginalFilename", "QS_CORE.exe"),
            StringStruct("ProductName", "QS CORE"),
            StringStruct("ProductVersion", APP_VERSION)])]),
        VarFileInfo([VarStruct("Translation", [1033, 1200])]),
    ],
)

exe = EXE(
    pyz,
    a.scripts,
    [],
    exclude_binaries=True,
    name="QS_CORE",
    icon=ICON,
    version=version,
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=False,
    console=False,              # GUI app: no console window
    disable_windowed_traceback=False,
)

coll = COLLECT(exe, a.binaries, a.datas, strip=False, upx=False, name="QS_CORE")

# ---- app\ folder next to the exe ----------------------------------------------------------------------------
DIST_APP = os.path.join(DISTPATH, "QS_CORE", "app")
if os.path.exists(DIST_APP):
    shutil.rmtree(DIST_APP)
os.makedirs(DIST_APP)

for f in TOP_FILES:
    if os.path.isfile(os.path.join(SRC, f)):
        shutil.copy2(os.path.join(SRC, f), DIST_APP)

EXCLUDE_DIRS = {"__pycache__", ".pytest_cache", "tests", "output", "logs", "dist", "build", ".venv", ".git",
                "tools", "bin", "obj"}
EXCLUDE_FILES = ["*.pyc", "*.log", "*.xlsx", "*_qs_scan.json", "*.qs_backup_*", "*.bak", "audit.jsonl",
                 "install_log.txt", "pytest.ini", "Start_QS_Takeoff.bat"]


def _copy_tree(src, dst):
    n = 0
    for root, dirs, files in os.walk(src):
        dirs[:] = sorted(d for d in dirs if d not in EXCLUDE_DIRS)
        for f in sorted(files):
            if any(fnmatch.fnmatch(f, p) for p in EXCLUDE_FILES):
                continue
            out = os.path.join(dst, os.path.relpath(os.path.join(root, f), src))
            os.makedirs(os.path.dirname(out), exist_ok=True)
            shutil.copy2(os.path.join(root, f), out)
            n += 1
    return n


n_qs = _copy_tree(QS_AI, os.path.join(DIST_APP, "QS_AI_Takeoff"))
for d in ("output", "logs"):                                  # writable folders the tools expect
    os.makedirs(os.path.join(DIST_APP, "QS_AI_Takeoff", d), exist_ok=True)
nav = os.path.join(SRC, "navisworks_addins")
n_nav = _copy_tree(nav, os.path.join(DIST_APP, "navisworks_addins")) if os.path.isdir(nav) else 0

# no personal paths in the shipped config (same rule as tools\build_dist.py)
_rules = os.path.join(DIST_APP, "QS_AI_Takeoff", "config", "project_rules.json")
try:
    with open(_rules, encoding="utf-8") as fh:
        rules = json.load(fh)
    rules["source_drawing"] = ""
    if os.path.isabs(str(rules.get("output_dir", ""))):
        rules["output_dir"] = "output"
    with open(_rules, "w", encoding="utf-8") as fh:
        json.dump(rules, fh, indent=2, ensure_ascii=False)
except Exception as e:  # noqa: BLE001
    print("[spec] config not sanitised: %s" % e)

with open(os.path.join(DISTPATH, "QS_CORE", "VERSION.txt"), "w", encoding="ascii") as fh:
    fh.write(APP_VERSION)

print("[spec] QS CORE v%s  app files: QS_AI_Takeoff %d, navisworks_addins %d" % (APP_VERSION, n_qs, n_nav))
