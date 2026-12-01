"""QS CORE - safe Quantities runs: memory-aware scheduling, crash isolation, results cache (v9.0).

Why (field reports on large hotel drawings):
* every worker process holds one whole drawing in memory (ezdxf: ~16-20x the DXF size, measured on a
  30 MB / 120,000-object DXF = 490 MB); 7 workers on big drawings ran Windows out of memory;
* when one worker died the process pool broke, and every drawing still running was measured again from
  the start, all at once, inside the QS CORE window itself -> the window ran out of memory too;
* nothing finished was kept, so the next run started from zero again.

This module has no Tk / COM / ezdxf code, so it is covered by tests:
* available_ram(), estimate_need(): how much a drawing needs vs. what is free;
* MemoryGate: a drawing starts only when its estimate fits in the budget (one always runs);
* ResultCache: finished drawings (unchanged file + same settings) are reused - a crashed / stopped run
  resumes where it stopped, and a repeat run is instant.
"""
from __future__ import annotations

import hashlib
import json
import os
import pickle
import sys

CACHE_FORMAT = 1                       # bump when the record layout changes -> old cache entries are ignored
BASE_NEED = 220 * 1024 ** 2            # Python + ezdxf + QS CORE in a fresh worker process
DXF_FACTOR = 20                        # measured 16x (30 MB DXF -> 490 MB peak); 20x leaves a margin
DWG_TO_DXF = 5                         # DWG not converted yet: the DXF is usually 3-6x larger
RESERVE = 900 * 1024 ** 2              # kept free for Windows, AutoCAD and the QS CORE window itself
BUDGET_SHARE = 0.85                    # of what is free when the run starts


def available_ram():
    """Free physical memory in bytes, or None when it cannot be read."""
    try:
        if os.name == "nt":
            import ctypes

            class MEMORYSTATUSEX(ctypes.Structure):
                _fields_ = [("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong),
                            ("ullTotalPhys", ctypes.c_ulonglong), ("ullAvailPhys", ctypes.c_ulonglong),
                            ("ullTotalPageFile", ctypes.c_ulonglong), ("ullAvailPageFile", ctypes.c_ulonglong),
                            ("ullTotalVirtual", ctypes.c_ulonglong), ("ullAvailVirtual", ctypes.c_ulonglong),
                            ("sullAvailExtendedVirtual", ctypes.c_ulonglong)]
            m = MEMORYSTATUSEX()
            m.dwLength = ctypes.sizeof(MEMORYSTATUSEX)
            if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m)):
                return int(m.ullAvailPhys)
            return None
        with open("/proc/meminfo", encoding="ascii") as f:
            for line in f:
                if line.startswith("MemAvailable:"):
                    return int(line.split()[1]) * 1024
    except Exception:
        pass
    try:
        import psutil
        return int(psutil.virtual_memory().available)
    except Exception:
        return None


def drawing_size(path, cached_dxf=None):
    """Bytes of the DXF that will be read: the converted copy when there is one, else an estimate."""
    try:
        if cached_dxf and os.path.isfile(cached_dxf):
            return os.path.getsize(cached_dxf)
        n = os.path.getsize(path)
    except OSError:
        return 0
    return n * DWG_TO_DXF if path.lower().endswith(".dwg") else n


def estimate_need(path, cached_dxf=None):
    """Peak memory (bytes) of one worker measuring this drawing."""
    return BASE_NEED + DXF_FACTOR * drawing_size(path, cached_dxf)


def fmt_gb(n):
    return "%.1f GB" % (n / 1024.0 ** 3) if n >= 1024 ** 3 else "%d MB" % (n // 1024 ** 2)


class MemoryGate:
    """Admission control: the estimates of the drawings running together stay inside the budget.
    The largest drawing alone is always allowed (it may still fail - then it fails alone)."""

    def __init__(self, budget=None, workers=1):
        if budget is None:
            free = available_ram()
            budget = None if free is None else max(0, int((free - RESERVE) * BUDGET_SHARE))
        self.budget = budget                      # None = unknown -> only the worker count limits
        self.workers = max(1, int(workers))
        self.running = {}

    def can_start(self, need):
        if not self.running:
            return True
        if len(self.running) >= self.workers:
            return False
        if self.budget is None:
            return True
        return sum(self.running.values()) + need <= self.budget

    def start(self, key, need):
        self.running[key] = need

    def finish(self, key):
        self.running.pop(key, None)

    def describe(self):
        return "memory budget %s" % (fmt_gb(self.budget) if self.budget is not None else "unknown")


def plan_order(indices, needs):
    """Largest drawings first: they set the length of the run, and the small ones fill the gaps."""
    return sorted(indices, key=lambda i: -needs.get(i, 0))


def _canon(v):
    """JSON-safe, order-independent form of the run settings (sets are sorted, so the key is the same
    in every session - Python randomises set order between processes)."""
    if isinstance(v, dict):
        return {str(k): _canon(x) for k, x in sorted(v.items(), key=lambda kv: str(kv[0]))}
    if isinstance(v, (set, frozenset)):
        return sorted((_canon(x) for x in v), key=repr)
    if isinstance(v, (list, tuple)):
        return [_canon(x) for x in v]
    if v is None or isinstance(v, (bool, int, float, str)):
        return v
    return repr(v)


def settings_key(s, extra=()):
    """Digest of everything that changes the extracted rows."""
    data = json.dumps([CACHE_FORMAT, _canon(s), _canon(list(extra))], sort_keys=True, ensure_ascii=True)
    return hashlib.sha1(data.encode("utf-8")).hexdigest()


class ResultCache:
    """Finished drawings on disk: (info, records) per (file, size, modified time, settings)."""

    def __init__(self, folder, max_bytes=4 * 1024 ** 3):
        self.folder = folder
        self.max_bytes = max_bytes
        try:
            os.makedirs(folder, exist_ok=True)
        except OSError:
            self.folder = None

    def _file(self, path, skey):
        if not self.folder:
            return None
        try:
            st = os.stat(path)
        except OSError:
            return None
        key = "%s|%s|%s|%s" % (os.path.normcase(os.path.abspath(path)), st.st_size, st.st_mtime, skey)
        return os.path.join(self.folder, hashlib.sha1(key.encode("utf-8")).hexdigest() + ".qsr")

    def get(self, path, skey):
        fp = self._file(path, skey)
        if not fp or not os.path.isfile(fp):
            return None
        try:
            with open(fp, "rb") as f:
                fmt, info, recs = pickle.load(f)
            if fmt != CACHE_FORMAT:
                return None
            os.utime(fp, None)                     # recently used -> trimmed last
            return info, recs
        except Exception:
            try:
                os.remove(fp)
            except OSError:
                pass
            return None

    def put(self, path, skey, info, recs):
        fp = self._file(path, skey)
        if not fp:
            return False
        tmp = fp + ".tmp%d" % os.getpid()
        try:
            with open(tmp, "wb") as f:
                pickle.dump((CACHE_FORMAT, info, recs), f, protocol=pickle.HIGHEST_PROTOCOL)
            os.replace(tmp, fp)                    # never a half-written entry, even on a crash
        except Exception:
            try:
                os.remove(tmp)
            except OSError:
                pass
            return False
        self.trim()
        return True

    def trim(self):
        if not self.folder:
            return
        try:
            files = [(e.stat().st_mtime, e.stat().st_size, e.path) for e in os.scandir(self.folder)
                     if e.is_file() and e.name.endswith(".qsr")]
        except OSError:
            return
        total = sum(sz for _t, sz, _p in files)
        for _t, sz, p in sorted(files):
            if total <= self.max_bytes:
                break
            try:
                os.remove(p)
                total -= sz
            except OSError:
                pass


def oom_message(need, budget):
    """Text for a drawing whose worker process died (Windows out of memory)."""
    msg = ("Out of memory - the worker process stopped while measuring this drawing (estimated need %s"
           % fmt_gb(need))
    if budget is not None:
        msg += ", free for the run %s" % fmt_gb(budget)
    return msg + "). Close other programs and run it again, or split / purge the drawing."


def pool_kwargs(max_need):
    """Extra ProcessPoolExecutor arguments: with big drawings each worker process measures ONE drawing and
    exits, so its memory goes back to Windows (Python keeps freed memory of a large drawing otherwise)."""
    if sys.version_info < (3, 11):
        return {}
    return {"max_tasks_per_child": 1 if max_need >= 1024 ** 3 else 8}
