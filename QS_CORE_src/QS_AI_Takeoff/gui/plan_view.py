"""Smooth zoom / pan plan canvas shared by the Room Boundaries preview and the Draw preview.

* Wheel zoom and drag pan move the existing canvas items at once (canvas.scale / canvas.move),
  the full redraw follows ~0.15 s after the last wheel / drag event -> no stutter on big plans.
* Background lines are culled to the view and decimated (pieces shorter than ~1 px are skipped
  when the view holds many lines).
* Colours follow the active theme (gui.theme.C).
* HUD: scale bar (bottom-left) and cursor coordinates in metres (bottom-right) when unit_to_m is set.
* Keys: F / Home = fit, + / - = zoom.
"""
from __future__ import annotations

import tkinter as tk

import numpy as np

from gui import theme

MAX_BG = 70000          # background line items per redraw
ROOM_PALETTE = ("#4C8DF6", "#2FBF71", "#E0B03A", "#A371F7", "#22C3D6", "#F57C3A", "#E255A1", "#8BC34A",
                "#5C6BC0", "#26A69A", "#FF7043", "#AB47BC", "#29B6F6", "#D4E157", "#EC407A", "#E5484D")


class PlanView(tk.Canvas):
    def __init__(self, master, **kw):
        super().__init__(master, highlightthickness=1, width=kw.pop("width", 640), height=kw.pop("height", 460),
                         cursor="crosshair", **kw)
        self.bg_lines = np.empty((0, 4))
        self.scale_, self.ox, self.oy = 1.0, 0.0, 0.0
        self._pan0 = None
        self._job = None
        self._dragging = False
        self.colors = {}
        self.unit_to_m = None           # drawing unit in metres -> scale bar + coordinates
        self._cursor = None
        theme.on_change(self._paint)
        self.bind("<Configure>", lambda e: self.schedule(0))
        self.bind("<MouseWheel>", self._wheel)                     # Windows / macOS
        self.bind("<Button-4>", lambda e: self._wheel(e, 120))     # X11
        self.bind("<Button-5>", lambda e: self._wheel(e, -120))
        for b in ("2", "3"):
            self.bind(f"<ButtonPress-{b}>", self._pan_start)
            self.bind(f"<B{b}-Motion>", self._pan_move)
            self.bind(f"<ButtonRelease-{b}>", self._pan_end)
        for k in ("f", "F", "<Home>"):
            self.bind(k if k.startswith("<") else f"<Key-{k}>", lambda e: self.fit())
        for k, f in (("<plus>", 1.25), ("<equal>", 1.25), ("<KP_Add>", 1.25), ("<minus>", 0.8),
                     ("<KP_Subtract>", 0.8)):
            self.bind(k, lambda e, f=f: self.zoom_center(f))
        self.bind("<Motion>", self._hud_motion, add="+")
        self.bind("<Leave>", lambda e: (setattr(self, "_cursor", None), self.delete("hudxy")), add="+")

    # ------------------------------------------------------------------ theme
    def _paint(self, c):
        dark = sum(int(c["card"][i:i + 2], 16) for i in (1, 3, 5)) < 384
        self.colors = dict(
            bg=c["entry"], line=theme.blend(c["entry"], c["fg"], 0.38), fg=c["fg"], muted=c["muted"],
            accent=c["accent"], sel=c["warn"], ok=c["ok"], err=c["err"], accent2=c["accent2"],
            fill=theme.blend(c["entry"], c["accent"], 0.45 if dark else 0.35),
            fill_off=theme.blend(c["entry"], c["muted"], 0.18), border=c["border"], dark=dark,
            font=c.get("font", "Segoe UI"),
            chip=theme.blend(c["entry"], c["card"], 0.6), chip_fg=c["fg"],
            rooms=[theme.blend(c["entry"], p, 0.30 if dark else 0.24) for p in ROOM_PALETTE],
            rooms_hi=[theme.blend(c["entry"], p, 0.55 if dark else 0.48) for p in ROOM_PALETTE],
            rooms_edge=[theme.blend(c["entry"], p, 0.85) for p in ROOM_PALETTE])
        self.configure(bg=self.colors["bg"], highlightbackground=c["border"], highlightcolor=c["accent"])
        self.schedule(0)

    # -------------------------------------------------------------- transform
    def w2s(self, x, y):
        return (x - self.ox) * self.scale_, (self.oy - y) * self.scale_

    def s2w(self, sx, sy):
        return sx / self.scale_ + self.ox, self.oy - sy / self.scale_

    def px(self, n=1.0) -> float:
        """n screen pixels in drawing units."""
        return n / max(self.scale_, 1e-12)

    def view_box(self):
        W, H = self.winfo_width(), self.winfo_height()
        x0, y1 = self.s2w(0, 0)
        x1, y0 = self.s2w(W, H)
        return x0, y0, x1, y1

    def extent(self):
        """World bounding box of everything (override to add more)."""
        if len(self.bg_lines):
            a = self.bg_lines
            return (float(min(a[:, 0].min(), a[:, 2].min())), float(min(a[:, 1].min(), a[:, 3].min())),
                    float(max(a[:, 0].max(), a[:, 2].max())), float(max(a[:, 1].max(), a[:, 3].max())))
        return None

    def fit_box(self, bb, margin=0.92):
        if not bb:
            return
        W, H = max(self.winfo_width(), 100), max(self.winfo_height(), 100)
        w, h = max(bb[2] - bb[0], 1e-6), max(bb[3] - bb[1], 1e-6)
        self.scale_ = margin * min(W / w, H / h)
        cx, cy = (bb[0] + bb[2]) / 2, (bb[1] + bb[3]) / 2
        self.ox, self.oy = cx - W / 2 / self.scale_, cy + H / 2 / self.scale_
        self.redraw()

    def fit(self, *_a):
        self.fit_box(self.extent())

    # ---------------------------------------------------------------- drawing
    def set_bg_lines(self, segs):
        self.bg_lines = np.asarray(segs, dtype=float).reshape(-1, 4) if len(segs) else np.empty((0, 4))

    def schedule(self, delay=150):
        if self._job:
            self.after_cancel(self._job)
        self._job = self.after(delay, self._do_redraw)

    def _do_redraw(self):
        self._job = None
        self.redraw()

    def redraw(self):
        self.delete("all")
        if not self.colors:
            return
        self.draw_bg()
        self.draw_overlay()
        self.draw_hud()

    def draw_bg(self):
        a = self.bg_lines
        if not len(a):
            return
        x0, y0, x1, y1 = self.view_box()
        vis = ~((np.maximum(a[:, 0], a[:, 2]) < x0) | (np.minimum(a[:, 0], a[:, 2]) > x1) |
                (np.maximum(a[:, 1], a[:, 3]) < y0) | (np.minimum(a[:, 1], a[:, 3]) > y1))
        v = a[vis]
        if len(v) > 4000:                               # many lines: skip the sub-pixel ones
            ln = np.hypot(v[:, 2] - v[:, 0], v[:, 3] - v[:, 1]) * self.scale_
            v = v[ln >= 1.0]
        if len(v) > MAX_BG:
            v = v[np.argsort(-np.hypot(v[:, 2] - v[:, 0], v[:, 3] - v[:, 1]))[:MAX_BG]]
        s = self.scale_
        sx1, sy1 = (v[:, 0] - self.ox) * s, (self.oy - v[:, 1]) * s
        sx2, sy2 = (v[:, 2] - self.ox) * s, (self.oy - v[:, 3]) * s
        col = self.colors["line"]
        # one Tcl script for all lines: a Python -> Tk call per line is the slow part on big plans
        w = str(self)
        cmds = [f"{w} create line {a:.1f} {b:.1f} {c:.1f} {d:.1f} -fill {col} -tags bg"
                for a, b, c, d in zip(sx1.tolist(), sy1.tolist(), sx2.tolist(), sy2.tolist())]
        if cmds:
            self.tk.eval("\n".join(cmds))

    def draw_overlay(self):
        """Override: rooms, bridges, generated lines..."""

    # --------------------------------------------------------------- HUD
    def _nice(self, v):
        """1, 2, 5 x 10^n not above v."""
        import math
        if v <= 0:
            return 0
        e = 10 ** math.floor(math.log10(v))
        return max(m * e for m in (1, 2, 5) if m * e <= v)

    def draw_hud(self):
        self.delete("hud")
        if not self.unit_to_m or not self.colors:
            return
        c = self.colors
        H = self.winfo_height()
        m_per_px = self.px(1) * self.unit_to_m
        L = self._nice(m_per_px * 140)                        # bar <= 140 px
        if L <= 0:
            return
        px = L / m_per_px
        x0, y0 = 14, H - 16
        self.create_rectangle(x0 - 6, y0 - 20, x0 + px + 46, y0 + 8, fill=c["chip"], outline=c["border"],
                              tags=("hud",))
        for i in range(4):                                    # alternating 4-part bar, like a drawing sheet
            a, b = x0 + px * i / 4, x0 + px * (i + 1) / 4
            self.create_rectangle(a, y0 - 3, b, y0 + 2, fill=c["fg"] if i % 2 == 0 else c["chip"],
                                  outline=c["fg"], tags=("hud",))
        txt = f"{L:g} m" if L >= 1 else f"{L * 1000:g} mm"
        self.create_text(x0, y0 - 6, text="0", anchor="sw", fill=c["muted"], font=(c["font"], 8), tags=("hud",))
        self.create_text(x0 + px + 4, y0, text=txt, anchor="w", fill=c["fg"], font=(c["font"], 8, "bold"),
                         tags=("hud",))
        self._draw_xy()

    def _draw_xy(self):
        self.delete("hudxy")
        if not self.unit_to_m or not self._cursor or not self.colors:
            return
        c = self.colors
        x, y = self.s2w(*self._cursor)
        u = self.unit_to_m
        t = self.create_text(self.winfo_width() - 12, self.winfo_height() - 10, anchor="se",
                             text=f"X {x * u:,.2f} m   Y {y * u:,.2f} m", fill=c["muted"],
                             font=(c["font"], 8), tags=("hudxy",))
        b = self.bbox(t)
        if b:
            r = self.create_rectangle(b[0] - 6, b[1] - 3, b[2] + 6, b[3] + 3, fill=c["chip"], outline=c["border"],
                                      tags=("hudxy",))
            self.tag_lower(r, t)

    def _hud_motion(self, e):
        self._cursor = (e.x, e.y)
        if not self._dragging:
            self._draw_xy()

    def zoom_center(self, f):
        class _E:
            pass
        e = _E()
        e.x, e.y, e.delta = self.winfo_width() / 2, self.winfo_height() / 2, 1 if f > 1 else -1
        self._wheel(e)

    # ------------------------------------------------------------ navigation
    def _wheel(self, e, delta=None):
        d = delta if delta is not None else e.delta
        f = 1.25 if d > 0 else 0.8
        wx, wy = self.s2w(e.x, e.y)
        self.scale_ *= f
        self.ox, self.oy = wx - e.x / self.scale_, wy + e.y / self.scale_
        self.scale("all", e.x, e.y, f, f)               # instant feedback
        self.schedule(160)

    def _pan_start(self, e):
        self._pan0 = (e.x, e.y)
        self._dragging = True
        self.configure(cursor="fleur")

    def _pan_move(self, e):
        if not self._pan0:
            return
        dx, dy = e.x - self._pan0[0], e.y - self._pan0[1]
        self._pan0 = (e.x, e.y)
        self.ox -= dx / self.scale_
        self.oy += dy / self.scale_
        self.move("all", dx, dy)

    def _pan_end(self, _e):
        self._pan0 = None
        self._dragging = False
        self.configure(cursor="crosshair")
        self.schedule(10)


def legend(parent, items):
    """Small colour legend row: items = [(colour_key, text, dash)]."""
    f = tk.Frame(parent)

    def paint(c):
        f.configure(bg=c["bg"])
        for w in f.winfo_children():
            if isinstance(w, tk.Label):
                w.configure(bg=c["bg"], fg=c["muted"], font=(c["font"], 9))
            elif isinstance(w, tk.Canvas):
                w.configure(bg=c["bg"])
                k = str(w._key)
                w.itemconfigure("s", fill=k if k.startswith("#") else c.get(k, c["muted"]))
    for key, text, dash in items:
        cv = tk.Canvas(f, width=22, height=10, highlightthickness=0)
        cv._key = key
        cv.create_line(1, 5, 21, 5, width=3, dash=dash or "", tags=("s",))
        cv.pack(side="left", padx=(8, 2))
        tk.Label(f, text=text).pack(side="left")
    theme.on_change(paint)
    return f
