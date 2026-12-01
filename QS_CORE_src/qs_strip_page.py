# -*- coding: utf-8 -*-
"""
QS CORE - "Strip Take-off" page (2D Takeoff notebook)
=====================================================
GUI for qs_strip_takeoff.py. Follows the QS CORE conventions:
_tool_page / _trow / ResultTable, _region_tool_prep, _open_doc, the ("tool_prog" /
"tool_done") queue, the theme of the App and the cfg file for every setting.

Wired into dwg_measure_extractor_v6.py (v8.9):
  class App(StripPageMixin, tk.Tk)  ·  _build_tools_tab -> self._build_strip_page(tn)
  _on_tool_done -> "strip" routed to self._strip_done  ·  btn_strip in _busy_tools
Helpers of the main module (_open_doc, _write_dwg_via_oda, open_in_cad, ENGINES, _off_ui) are taken from
the module that defines App, so it works from QS_CORE.pyw (imported) and from the .py (run as __main__).
"""
import os
import sys
import json
import shutil
import datetime
import threading
from dataclasses import asdict, fields

import tkinter as tk
from tkinter import ttk, messagebox

import qs_strip_takeoff as stk

STRIP_SAVE = ["Save a copy  ( _STRIP )", "Save  (overwrite · backup kept)"]
EDGES = ["inner", "outer", "centre"]
GROUPS = ["name", "block", "material", "type"]

# Ready-made presets - every value can be changed and saved as a new preset.
BUILTIN_PRESETS = {
    "GRG cornice - inner edge": dict(types="GRG-C01=GRG-C01*; GRG-C02=GRG-C02*", edge="inner",
                                     strip_width_min=12, strip_width_max=30, merge_radius=25,
                                     material_template="{name}-{no}", legend_title="GRG DECORATIONS TAKE-OFF"),
    "Skirting - outer (wall) edge": dict(types="SKIRTING=*SKIRT*", edge="outer", strip_width_min=8,
                                         strip_width_max=25, merge_radius=15, legend_title="SKIRTING TAKE-OFF"),
    "Shadow gap / LED profile - centre": dict(types="SHADOW GAP=*SHADOW*,*LED*", edge="centre",
                                             strip_width_min=10, strip_width_max=60, merge_radius=35,
                                             legend_title="LINEAR PROFILES TAKE-OFF"),
    "Bulkhead edge - inner": dict(types="BULKHEAD=*BULK*", edge="inner", strip_width_min=20,
                                  strip_width_max=120, merge_radius=60, pixel=10,
                                  legend_title="BULKHEAD EDGE TAKE-OFF"),
}

GUIDE = ["Choose a preset or set the type layers (Name = layer patterns).",
         "Set the strip width range and which edge to measure: inner · outer · centre.",
         "Room name / number text layers → Material = {name}-{no}.",
         "Run → _STRIP copy with clean polylines + legend, and Excel per room."]

# (key, label, kind, hint)  kind: str | float | int | bool | edge | group
FIELDS = [
    ("sec", "What to measure"),
    ("types", "Types (Name = layers)", "str", "e.g. GRG-C01=GRG-C01*; GRG-C02=GRG-C02*"),
    ("container_blocks", "Inside inserts", "str", "top-level blocks to scan - * = whole model space"),
    ("exclude_layers", "Exclude layers", "str", "never measured, e.g. *DIM*"),
    ("sec", "Drawn strip"),
    ("strip_width_min", "Strip width min (mm)", "float", "edge-to-edge width of the drawn strip"),
    ("strip_width_max", "Strip width max (mm)", "float", None),
    ("merge_radius", "Merge radius (mm)", "float", "pieces closer than 2× this are one strip"),
    ("min_piece", "Ignore pieces < (mm)", "float", "hatch dashes / exploded pattern"),
    ("pixel", "Raster grid (mm)", "float", "smaller = finer, slower (5 mm typical)"),
    ("sec", "Clean geometry"),
    ("edge", "Measure on edge", "edge", "inner = room side · outer = wall side · centre"),
    ("orthogonal", "Orthogonal - no slopes / chamfers", "bool", None),
    ("snap_angle", "Snap angle (°)", "float", None),
    ("chamfer_max", "Remove chamfers < (mm)", "float", None),
    ("spur_max", "Remove spurs < (mm)", "float", None),
    ("merge_offset", "Merge parallel < (mm)", "float", "small steps closer than this are straightened"),
    ("simplify", "Simplify (mm)", "float", None),
    ("extend_ends", "Extend ends to the strip end", "bool", None),
    ("tjunction_tol", "T-junction snap (mm)", "float", None),
    ("closed_tol", "Closed loop tol. (mm)", "float", None),
    ("sec", "Rooms → Material"),
    ("name_layers", "Room-name layers", "str", "blank = no room labels"),
    ("no_layers", "Room-number layers", "str", None),
    ("no_regex", "Room-number pattern", "str", "regular expression"),
    ("name_regex", "Room-name pattern", "str", "optional regular expression"),
    ("label_search", "Name search margin (mm)", "float", None),
    ("no_max_dist", "Name ↔ number max (mm)", "float", "further = flagged in Checks"),
    ("material_template", "Material", "str", "{name} {no} {type} {block} {handle} {drawing}"),
    ("fallback_template", "Material if no label", "str", None),
    ("sec", "Output"),
    ("out_layer", "Output layer", "str", "{type} allowed"),
    ("colour_by", "Colour by", "group", None),
    ("legend_group", "Legend rows by", "group", None),
    ("legend_title", "Legend title", "str", None),
    ("write_material", "Write Material", "bool", None),
    ("write_tags", "Write room tags", "bool", None),
    ("write_legend", "Draw legend", "bool", None),
]


class StripPageMixin:
    """Mixed into QS CORE's App (tk.Tk)."""

    # ----- variables (stored in the QS CORE cfg like every other setting) ----
    def _strip_vars(self):
        g = self.cfg.get
        d = asdict(stk.StripParams())
        self.sv = {}
        for k, v in d.items():
            cls = tk.BooleanVar if isinstance(v, bool) else tk.DoubleVar if isinstance(v, float) else \
                tk.IntVar if isinstance(v, int) else tk.StringVar
            var = cls(value=g("strip_" + k, v))
            self.sv[k] = var
            self.vars["strip_" + k] = var
        self.v_strip_save = tk.StringVar(value=g("strip_save", STRIP_SAVE[0]))
        self.vars["strip_save"] = self.v_strip_save
        self.v_strip_preset = tk.StringVar(value=g("strip_preset", list(BUILTIN_PRESETS)[0]))
        self.vars["strip_preset"] = self.v_strip_preset
        # user presets live in the cfg through a var (QS CORE rebuilds the cfg from self.vars)
        self.v_strip_presets = tk.StringVar(value=g("strip_presets_json", "{}"))
        self.vars["strip_presets_json"] = self.v_strip_presets

    def _strip_params(self):
        kw = {}
        for f in fields(stk.StripParams):
            v = self.sv[f.name].get()
            kw[f.name] = float(v) if f.type in ("float", float) else v
        return stk.StripParams(**kw)

    def _strip_presets(self):
        try:
            user = json.loads(self.v_strip_presets.get() or "{}")
        except ValueError:
            user = {}
        allp = dict(BUILTIN_PRESETS)
        allp.update(user)
        return allp

    def _strip_apply_preset(self, _e=None):
        pr = self._strip_presets().get(self.v_strip_preset.get())
        if not pr:
            return
        base = asdict(stk.StripParams())
        base.update(pr)
        for k, v in base.items():
            if k in self.sv:
                self.sv[k].set(v)
        self._log("Strip take-off preset loaded: %s" % self.v_strip_preset.get(), "info")

    def _strip_save_preset(self):
        from tkinter import simpledialog
        name = simpledialog.askstring("Save preset", "Preset name:", initialvalue=self.v_strip_preset.get(),
                                      parent=self)
        if not name:
            return
        try:
            user = json.loads(self.v_strip_presets.get() or "{}")
        except ValueError:
            user = {}
        user[name] = {k: v.get() for k, v in self.sv.items()}
        self.v_strip_presets.set(json.dumps(user))
        self.v_strip_preset.set(name)
        self.cb_strip_preset.configure(values=list(self._strip_presets()))
        self._save_cfg()
        self._log("Strip take-off preset saved: %s" % name, "ok")

    # ----- page ------------------------------------------------------------
    def _build_strip_page(self, tn):
        if not hasattr(self, "sv"):
            self._strip_vars()
        self.GUIDES["Strip Take-off"] = GUIDE
        L, T, I = self._tool_page(tn, "  〰 Strip Take-off  ", "Linear strips → clean polylines per room",
                                  "Cornices, skirting, coving, shadow gaps, LED profiles … drawn as edge lines, "
                                  "thin hatches or exploded patterns inside blocks. Rebuilt as orthogonal "
                                  "polylines on the inner / outer edge or centre, room name + number in the "
                                  "Material, legend for Select Similar, Excel per room.")
        self.tool_tables["strip"] = (T, I)
        r = 2
        pf = ttk.Frame(L, style="Card.TFrame")
        pf.grid(row=r, column=0, columnspan=3, sticky="ew", pady=(0, 6))
        pf.columnconfigure(1, weight=1)
        ttk.Label(pf, text="Preset", style="Card.TLabel").grid(row=0, column=0, sticky="w", padx=(0, 8))
        self.cb_strip_preset = ttk.Combobox(pf, textvariable=self.v_strip_preset, state="readonly",
                                            values=list(self._strip_presets()))
        self.cb_strip_preset.grid(row=0, column=1, sticky="ew")
        self.cb_strip_preset.bind("<<ComboboxSelected>>", self._strip_apply_preset)
        ttk.Button(pf, text="💾", width=3, command=self._strip_save_preset).grid(row=0, column=2, padx=(4, 0))
        r += 1
        for item in FIELDS:
            if item[0] == "sec":
                ttk.Label(L, text=item[1], style="Card.TLabel", font=self.theme.font(10, "bold")).grid(
                    row=r, column=0, columnspan=3, sticky="w", pady=(10, 2))
                r += 1
                continue
            key, label, kind, hint = item
            var = self.sv[key]
            if kind == "bool":
                ttk.Checkbutton(L, text=label, variable=var, style="Card.TCheckbutton").grid(
                    row=r, column=0, columnspan=3, sticky="w", pady=2)
                r += 1
                continue
            if kind == "edge":
                w = ttk.Combobox(L, textvariable=var, state="readonly", values=EDGES, width=10)
            elif kind == "group":
                w = ttk.Combobox(L, textvariable=var, state="readonly", values=GROUPS, width=10)
            elif kind == "float":
                w = ttk.Spinbox(L, from_=0, to=100000, increment=1, textvariable=var, width=8)
            else:
                w = ttk.Entry(L, textvariable=var)
            self._trow(L, r, label, w, hint=hint)
            r += 2 if hint else 1
        ttk.Label(L, text="Output drawing", style="Card.TLabel", font=self.theme.font(10, "bold")).grid(
            row=r, column=0, columnspan=3, sticky="w", pady=(10, 2))
        r += 1
        self._trow(L, r, "Save", ttk.Combobox(L, textvariable=self.v_strip_save, state="readonly",
                                              values=STRIP_SAVE),
                   hint="DWG is written back through ODA; without ODA a DXF copy is written")
        r += 2
        self.btn_strip = ttk.Button(L, text="▶  Run strip take-off", style="Accent.TButton", command=self._run_strip)
        self.btn_strip.grid(row=r, column=0, columnspan=3, sticky="ew", pady=(10, 0))

    # ----- run -------------------------------------------------------------
    def _run_strip(self):
        try:
            import shapely, PIL  # noqa: F401  (both in QS CORE requirements)
        except ImportError as ex:
            messagebox.showerror(self.title(), "Strip take-off needs shapely and pillow:\n\n    pip install shapely pillow"
                                               "\n\n(%s)" % ex)
            return
        prep = self._region_tool_prep("Strip take-off", read_only=True)
        if not prep:
            return
        files, s, conv, _acad, out_dir = prep
        try:
            p = self._strip_params()
        except (ValueError, tk.TclError):
            messagebox.showwarning(self.title(), "Numbers only in the mm / degree fields.")
            return
        if not stk.parse_types(p.types):
            messagebox.showwarning(self.title(), "Set at least one type (Name = layer patterns).")
            return
        if p.strip_width_min >= p.strip_width_max:
            messagebox.showwarning(self.title(), "Strip width min must be smaller than max.")
            return
        save_mode = self.v_strip_save.get()
        self._save_cfg()
        self._busy_tools(True)
        self.btn_strip.configure(state="disabled")
        self._log("Strip take-off started - %d drawings · types: %s · edge: %s" % (len(files), p.types, p.edge),
                  "head")
        mod = sys.modules[type(self).__module__]
        _open_doc = getattr(mod, "_open_doc")
        _write_dwg = getattr(mod, "_write_dwg_via_oda", None)
        open_in_cad = getattr(mod, "open_in_cad", lambda _p: False)
        oda = getattr(mod, "ENGINES", ["ODA File Converter"])[0]

        def target_of(path):
            base, ext = os.path.splitext(path)
            if save_mode == STRIP_SAVE[0]:
                return (path if base.upper().endswith("_STRIP") else base + "_STRIP" + ext), None
            bak, k = base + "_BAK" + ext, 2
            while os.path.exists(bak):
                bak, k = "%s_BAK%d%s" % (base, k, ext), k + 1
            return path, bak

        def work():
            results = []
            if conv is not None:
                conv.batch(files, max(1, int(self.v_workers.get())),
                           progress=lambda n, m: self.q.put(("convprog", n, m)))
            for k, path in enumerate(files):
                wk = []
                try:
                    doc, _e = _open_doc(path, s, conv, wk)
                    res = stk.run(doc, p, drawing=os.path.basename(path))
                    target, bak = target_of(path)
                    if target == path and open_in_cad(path):
                        raise RuntimeError("Close the drawing in AutoCAD first (overwrite mode).")
                    if bak:
                        shutil.copy2(path, bak)
                    if path.lower().endswith(".dwg"):
                        if conv is not None and conv.engine == oda and conv.available() and _write_dwg:
                            _write_dwg(doc, conv, target, wk)
                            res["writer"] = "ODA (DWG)"
                        else:
                            target = os.path.splitext(target)[0] + ".dxf"
                            doc.saveas(target)
                            res["writer"] = "DXF copy (no ODA for DWG writing)"
                    else:
                        doc.saveas(target)
                        res["writer"] = "DXF"
                    res["target"] = target
                    results.append(res)
                    self.q.put(("tool_prog", k, ("strip", path, "%d rooms · %d runs · %.2f m → %s" % (
                        len({r["material"] for r in res["runs"]}), len(res["runs"]), res["total"],
                        os.path.basename(target)), len(files), None)))
                except Exception as ex:
                    self.q.put(("tool_prog", k, ("strip", path, "", len(files), "%s: %s" % (type(ex).__name__, ex))))
                finally:
                    for w in wk:
                        shutil.rmtree(w, ignore_errors=True)
            self.q.put(("tool_done", None, ("strip", (results, p), out_dir)))
        threading.Thread(target=work, daemon=True).start()

    # ----- results ---------------------------------------------------------
    def _strip_done(self, payload):
        _tool, (results, p), out_dir = payload
        self._busy_tools(False)
        self.btn_strip.configure(state="normal")
        table, info = self.tool_tables["strip"]
        runs = [r for res in results for r in res["runs"]]
        if not runs:
            info.configure(text="No strip geometry found - check the type layers and 'Inside inserts'.")
            self._log("Strip take-off: nothing found.", "warn")
            return
        agg = {}
        for r in runs:
            a = agg.setdefault((r["drawing"], r["type"], r["material"]), [r["name"], r["no"], 0, 0.0])
            a[2] += 1
            a[3] += r["length"]
        rows = [(d, t, m, a[0], a[1], a[2], a[3]) for (d, t, m), a in sorted(agg.items())]
        table.set(["Drawing", "Type", "Material", "Room", "Room No.", "Runs", "Length (m)"], rows,
                  [None, None, None, None, None, "#,##0", "#,##0.00"])
        ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
        path = os.path.join(out_dir, "Strip_Takeoff_%s.xlsx" % ts)
        writer = getattr(sys.modules[type(self).__module__], "_off_ui", None)
        try:
            (writer(stk.write_excel, "Writing Excel") if writer else stk.write_excel)(path, results, p.legend_title)
        except Exception as ex:
            self._log("✕ Strip take-off Excel failed: %s" % ex, "err")
            return
        total = sum(r["length"] for r in runs)
        info.configure(text="%d rooms  ·  %d runs  ·  %s m  ·  %s" % (
            len(rows), len(runs), "{:,.2f}".format(total), os.path.basename(path)))
        for res in results:
            for x in res["issues"]:
                self._log("  ! %s" % x, "warn")
        if hasattr(self, "_excel_ready"):
            self._excel_ready(path, "Strip take-off")
        else:
            self._log("Strip take-off saved: %s" % path, "head")
            self.last_output = path
            self.btn_open.configure(state="normal")
