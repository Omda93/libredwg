"""Drawing units checked against the geometry (pure, no GUI / COM).

$INSUNITS is often wrong: a plan drawn in millimetres but saved with INSUNITS = 6 (metres) makes every
tolerance 1000x too small - door openings are never closed and wall slivers become "rooms".
The wall thickness gives the real unit: the gap between the two parallel faces of a wall is 80-450 mm in
every architectural plan. The plan extent (2 m - 2 km) is a second, weaker check.
"""
from __future__ import annotations

import math
from collections import defaultdict

import numpy as np

CANDIDATES = ((0.001, "Millimetres"), (0.01, "Centimetres"), (0.0254, "Inches"), (0.3048, "Feet"), (1.0, "Metres"))
PLAN_LO, PLAN_HI = 2.0, 2000.0                   # m - plausible plan extent


def unit_name(u: float) -> str:
    return next((n for c, n in CANDIDATES if abs(c - u) <= c * 1e-6), f"{u:g} m")


def _segs(lines, max_n):
    a = np.array([[float(l["x1"]), float(l["y1"]), float(l["x2"]), float(l["y2"])]
                  for l in lines if not l.get("chord")], dtype=float).reshape(-1, 4)
    L = np.hypot(a[:, 2] - a[:, 0], a[:, 3] - a[:, 1])
    keep = L > 0
    a, L = a[keep], L[keep]
    if len(a) > max_n:                               # longest lines: wall faces, not hatch / detail
        o = np.argsort(-L)[:max_n]
        a, L = a[o], L[o]
    return a, L


def wall_gaps(lines, max_n: int = 5000) -> np.ndarray:
    """For each long line: distance to the nearest parallel line that overlaps it (drawing units).
    In a plan most of these are wall thicknesses."""
    a, L = _segs(lines, max_n)
    if len(a) < 4:
        return np.zeros(0)
    a, L = a[L >= np.percentile(L, 40)], L[L >= np.percentile(L, 40)]
    dx, dy = a[:, 2] - a[:, 0], a[:, 3] - a[:, 1]
    ang = np.mod(np.degrees(np.arctan2(dy, dx)), 180.0)
    bins = np.round(ang).astype(int) % 180
    by = defaultdict(list)
    for i, b in enumerate(bins.tolist()):
        by[b].append(i)
    out = []
    for b, idx in by.items():
        cand = np.array(idx + by.get((b + 1) % 180, []) + by.get((b - 1) % 180, []))
        if len(cand) < 2:
            continue
        th = math.radians(b)
        ux, uy, nx, ny = math.cos(th), math.sin(th), -math.sin(th), math.cos(th)
        s = a[cand]
        off = s[:, 0] * nx + s[:, 1] * ny                       # offset across the direction
        t1, t2 = s[:, 0] * ux + s[:, 1] * uy, s[:, 2] * ux + s[:, 3] * uy
        lo, hi = np.minimum(t1, t2), np.maximum(t1, t2)
        for k in range(len(idx)):                               # only the lines of this bin as "self"
            d = np.abs(off - off[k])
            ov = np.minimum(hi, hi[k]) - np.maximum(lo, lo[k])
            ok = (d > 1e-9) & (ov > 0.3 * (hi[k] - lo[k]))
            if ok.any():
                out.append(float(d[ok].min()))
    return np.array(out)


def guess_unit_to_m(lines, declared: float | None = None, texts=()) -> dict:
    """Best unit for the plan from its geometry and text heights.

    Every candidate unit is scored on three checks (lower = better):
      walls   share of parallel-line gaps that become 80-450 mm (wall faces); finish / frame double lines
              (20-50 mm) make this check alone ambiguous between mm and cm, so
      texts   the median text height must be a real lettering size, 0.04-0.8 m;
      extent  the plan must be 2 m - 2 km wide.
    Returns {unit_to_m, name, wall_m, text_m, extent_m, confident, declared_ok, reason}. declared_ok is False
    when the declared unit fails a check that another unit passes - the caller should switch."""
    gaps = wall_gaps(lines)
    gaps = gaps[gaps > 0]
    a, _L = _segs(lines, 200000)
    ext = 0.0
    if len(a):
        xs, ys = np.concatenate([a[:, 0], a[:, 2]]), np.concatenate([a[:, 1], a[:, 3]])
        ext = float(max(np.percentile(xs, 98) - np.percentile(xs, 2), np.percentile(ys, 98) - np.percentile(ys, 2)))
    th = np.array([float(t.get("h") or t.get("height") or 0) for t in texts or ()], dtype=float)
    th = th[th > 0]
    tmed = float(np.median(th)) if len(th) >= 3 else 0.0
    if len(gaps) < 8 or ext <= 0:
        return dict(unit_to_m=declared, name=unit_name(declared or 0.001), wall_m=None, text_m=None,
                    extent_m=None, confident=False, declared_ok=True, reason="too few lines to check the units")

    def parts(u):
        fw = float(np.mean((gaps * u >= 0.08) & (gaps * u <= 0.45)))
        txt_ok = (0.04 <= tmed * u <= 0.8) if tmed else True
        ext_ok = PLAN_LO <= ext * u <= PLAN_HI
        return (1.0 - fw) + (0.0 if txt_ok else 1.5) + (0.0 if ext_ok else 1.0), fw

    def score(u):
        return parts(u)[0]

    def wall_of(u):
        w = gaps[(gaps * u >= 0.08) & (gaps * u <= 0.45)]
        return round(float(np.median(w)) * u, 3) if len(w) else None

    best = min(CANDIDATES, key=lambda c: score(c[0]))
    u = best[0]

    def info(v, name):
        return dict(unit_to_m=v, name=name, wall_m=wall_of(v), text_m=round(tmed * v, 3) if tmed else None,
                    extent_m=round(ext * v, 1))

    res = dict(info(u, best[1]), confident=score(u) < 1.0, declared_ok=True, reason="")
    if declared is not None and abs(u - declared) > declared * 1e-6:
        if res["confident"] and score(declared) - score(u) >= 0.9:
            res["declared_ok"] = False
            d = info(declared, unit_name(declared))
            why = []
            if tmed and not 0.04 <= tmed * declared <= 0.8:
                why.append(f"texts {d['text_m']:,.2f} m tall")
            if not PLAN_LO <= ext * declared <= PLAN_HI:
                why.append(f"a plan {d['extent_m']:,.0f} m wide")
            if parts(declared)[1] < 0.05:
                why.append("no wall 80-450 mm thick")
            res["reason"] = (f"The drawing says {unit_name(declared).lower()}, which gives "
                             f"{', '.join(why) or 'impossible sizes'}. In {best[1].lower()}: walls "
                             f"{res['wall_m'] or '-'} m, texts {res['text_m'] or '-'} m, plan {res['extent_m']:,} m"
                             f" - the plan is drawn in {best[1].lower()}.")
        else:
            res.update(info(declared, unit_name(declared)))
    return res
