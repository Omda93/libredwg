"""QS CORE - entry point of the Windows build (QS_CORE.exe).

Layout after BUILD_EXE.bat:
    dist\\QS_CORE\\QS_CORE.exe          <- double-click (QS CORE icon, no console)
    dist\\QS_CORE\\_internal\\          Python runtime + packages (do not edit)
    dist\\QS_CORE\\app\\                QS CORE sources, QS_AI_Takeoff (config, LISP, logs, output), add-ins

The program files stay as normal .py files in app\\ so every path the code builds from __file__
(QS_AI_Takeoff, config, icon, music, navisworks_addins, FF&E engine) works exactly as in the source version,
and config / logs / output remain writable.

    QS_CORE.exe                         -> QS CORE main window
    QS_CORE.exe --walls-rooms <main.py> [args]
                                        -> QS CORE · Walls & Rooms (started by the main window)
Also runs from source:  python QS_CORE_exe.py
"""
import os
import sys
import traceback

FROZEN = getattr(sys, "frozen", False)
BASE = os.path.dirname(sys.executable if FROZEN else os.path.abspath(__file__))
APP = os.path.join(BASE, "app") if os.path.isdir(os.path.join(BASE, "app")) else BASE
QS_AI = os.path.join(APP, "QS_AI_Takeoff")

# must happen before freeze_support(): pool workers unpickle functions from the app modules
if APP not in sys.path:
    sys.path.insert(0, APP)


def _redirect_output(name):
    """The windowed exe has no console (stdout/stderr = None): send prints and tracebacks to a log file."""
    if sys.stdout is not None and sys.stderr is not None:
        return None
    try:
        d = os.path.join(QS_AI, "logs")
        os.makedirs(d, exist_ok=True)
        path = os.path.join(d, name)
        fh = open(path, "w", encoding="utf-8", buffering=1)
        if sys.stdout is None:
            sys.stdout = fh
        if sys.stderr is None:
            sys.stderr = fh
        return path
    except Exception:  # noqa: BLE001
        return None


def _fatal(title, log_path):
    text = traceback.format_exc()
    try:
        sys.stderr.write(text)
    except Exception:  # noqa: BLE001
        pass
    try:
        import tkinter as tk
        from tkinter import messagebox
        r = tk.Tk()
        r.withdraw()
        messagebox.showerror(title, "QS CORE could not start.\n\n%s%s"
                             % (text[-1800:], "\n\nLog: %s" % log_path if log_path else ""))
        r.destroy()
    except Exception:  # noqa: BLE001
        pass
    sys.exit(1)


def run_walls_rooms(argv):
    """Run QS_AI_Takeoff/main.py inside this exe, exactly as 'pythonw main.py <args>' would."""
    import runpy
    main = argv[0] if argv and argv[0].lower().endswith("main.py") else os.path.join(QS_AI, "main.py")
    rest = argv[1:] if argv and argv[0].lower().endswith("main.py") else argv
    root = os.path.dirname(os.path.abspath(main))
    sys.argv = [main] + list(rest)
    if root not in sys.path:
        sys.path.insert(0, root)
    os.chdir(root)
    runpy.run_path(main, run_name="__main__")


def run_qs_core():
    import dwg_measure_extractor_v6 as qs_core
    qs_core.main()


if __name__ == "__main__":
    import multiprocessing
    multiprocessing.freeze_support()          # pool worker processes of the exe stop here
    walls = len(sys.argv) > 1 and sys.argv[1] == "--walls-rooms"
    log = _redirect_output("walls_rooms_exe.log" if walls else "qs_core_exe.log")
    try:
        if walls:
            run_walls_rooms(sys.argv[2:])
        else:
            run_qs_core()
    except SystemExit:
        raise
    except Exception:  # noqa: BLE001
        _fatal("QS CORE · Walls & Rooms" if walls else "QS CORE", log)
