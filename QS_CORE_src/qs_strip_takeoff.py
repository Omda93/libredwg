#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
QS CORE - Linear Strip Take-off engine
======================================
Turns messy linear finishes drawn inside blocks (GRG cornices, skirting, coving,
shadow gaps, LED profiles, gypsum bulkhead edges ...) into clean, orthogonal
LWPOLYLINES that sit EXACTLY on one edge (inner / outer) or on the centre line of
the drawn strip, then measures them per room.

The drawn strip may be any mixture of: two edge lines, polylines, thin hatches,
exploded hatch patterns. Pipeline (per block definition, cached):
  1. collect the strip geometry of the chosen layers (nested blocks flattened)
  2. rasterise + merge pieces closer than MERGE RADIUS, skeletonise -> raw path
  3. snap every segment to the block's principal directions (no slopes / chamfers)
  4. find the two strip edges for every segment -> exact centre / inner / outer
  5. corners = intersection of neighbours; free ends = real end of the strip;
     T-junction ends snapped onto the crossing run
then every block insert gets its copy with the true rotation / mirror / scale.

Room labels: the room name text inside the run outline + the nearest room number
text -> written to the polyline MATERIAL with a template ("{name}-{no}").

Requires: ezdxf, numpy, shapely, Pillow, openpyxl  (all already in QS CORE requirements)
Usage (stand-alone):
  python qs_strip_takeoff.py IN.dxf OUT.dxf --types "GRG-C01=GRG-C01*" --edge inner \
         --name-layers "KEY PLAN" --no-layers "KEY PLAN" --xlsx OUT.xlsx
"""
from __future__ import annotations

import math
import re
import fnmatch
import collections
from dataclasses import dataclass, field, asdict

import numpy as np

try:
    import ezdxf
    from ezdxf import path as ezpath
    from ezdxf.math import Vec3, Matrix44
    from ezdxf.enums import TextEntityAlignment as TA
except Exception:  # pragma: no cover
    ezdxf = None

ENGINE_VERSION = "1.0"


# ============================================================================
#  PARAMETERS  (all lengths in MILLIMETRES - converted to drawing units)
# ============================================================================
@dataclass
class StripParams:
    # ---- what to measure -------------------------------------------------
    types: str = "GRG-C01=GRG-C01*"
    """Types to take off: 'Name=layer patterns; Name2=patterns'. A bare pattern
    ('GRG*') becomes its own type. Each type is measured separately."""
    container_blocks: str = "*"
    """Only look inside these top-level inserts (wildcards). '*' = whole model space."""
    exclude_layers: str = ""
    """Layers to ignore even if they match a type (e.g. '*DIM*')."""

    # ---- the drawn strip -------------------------------------------------
    strip_width_min: float = 12.0      # mm  narrowest drawn strip (edge-to-edge)
    strip_width_max: float = 30.0      # mm  widest drawn strip
    merge_radius: float = 25.0         # mm  pieces closer than 2x this are one strip
    min_piece: float = 40.0            # mm  shorter source pieces ignored (exploded hatch)
    pixel: float = 5.0                 # mm  raster grid (smaller = finer, slower)

    # ---- clean geometry -------------------------------------------------
    edge: str = "inner"                # inner | outer | centre
    orthogonal: bool = True            # snap to principal directions (no slopes)
    snap_angle: float = 25.0           # deg  max deviation that is snapped
    chamfer_max: float = 160.0         # mm  corner-cutting pieces shorter than this are removed
    spur_max: float = 80.0             # mm  skeleton spurs shorter than this are removed
    merge_offset: float = 30.0         # mm  parallel neighbours closer than this = one line
    simplify: float = 8.0              # mm  path simplification
    extend_ends: bool = True           # free ends to the real end of the strip
    tjunction_tol: float = 60.0        # mm  snap run ends onto a crossing run
    closed_tol: float = 60.0           # mm  path that returns within this = closed loop

    # ---- room labels -> MATERIAL -----------------------------------------
    name_layers: str = ""              # room-name text layers ('' = no labels)
    no_layers: str = ""                # room-number text layers ('' = no numbers)
    no_regex: str = r"^[A-Z]{0,3}\d{0,2}-?\d{2,4}$"
    """A text on the number layers is a room number only if it matches this."""
    name_regex: str = ""               # optional: names must match (e.g. '^[A-Z0-9-]+$')
    label_search: float = 300.0        # mm  grow run outline by this when looking for the name
    no_max_dist: float = 1500.0        # mm  name<->number pairing distance (beyond = flagged)
    material_template: str = "{name}-{no}"
    fallback_template: str = "{type}-{block}"
    """Fields: {name} {no} {type} {block} {handle} {drawing}"""

    # ---- output ----------------------------------------------------------
    out_layer: str = "QTO_{type}"
    colour_by: str = "name"            # name | block | material | type
    write_material: bool = True
    write_tags: bool = True            # small text per run group: material + length
    tag_layer: str = "QTO_STRIP_TAG"
    write_legend: bool = True
    legend_layer: str = "QTO_STRIP_LEGEND"
    legend_group: str = "name"         # name | block | material
    legend_title: str = "STRIP TAKE-OFF"

    def scaled(self, f):
        """copy with every mm length converted to drawing units (f = drawing units per mm)."""
        d = asdict(self)
        for k in ("strip_width_min", "strip_width_max", "merge_radius", "min_piece", "pixel", "chamfer_max",
                  "spur_max", "merge_offset", "simplify", "tjunction_tol", "closed_tol", "label_search",
                  "no_max_dist"):
            d[k] = d[k] * f
        return StripParams(**d)


PARAM_HELP = {
    "types": "Type name = layer patterns. 'GRG-C01=GRG-C01*; GRG-C02=GRG-C02*'",
    "container_blocks": "Top-level inserts to scan (wildcards). * = all of model space",
    "exclude_layers": "Ignore these layers",
    "strip_width_min": "Narrowest drawn strip, edge to edge (mm)",
    "strip_width_max": "Widest drawn strip, edge to edge (mm)",
    "merge_radius": "Pieces closer than 2 x this merge into one strip (mm)",
    "min_piece": "Ignore source pieces shorter than this - hatch dashes (mm)",
    "pixel": "Raster grid - smaller is finer but slower (mm)",
    "edge": "Where the polyline sits: inner (room side), outer, centre",
    "orthogonal": "Snap to the room's principal directions - no slopes",
    "snap_angle": "Max deviation that is snapped (deg)",
    "chamfer_max": "Remove corner-cutting pieces shorter than this (mm)",
    "spur_max": "Remove skeleton spurs shorter than this (mm)",
    "merge_offset": "Parallel neighbours closer than this become one line (mm)",
    "simplify": "Path simplification tolerance (mm)",
    "extend_ends": "Extend / trim free ends to the real end of the strip",
    "tjunction_tol": "Snap run ends onto a crossing run within (mm)",
    "closed_tol": "A path returning within this is a closed loop (mm)",
    "name_layers": "Room-name text layers (blank = no labels)",
    "no_layers": "Room-number text layers",
    "no_regex": "Room number pattern (regular expression)",
    "name_regex": "Optional room-name pattern (regular expression)",
    "label_search": "Grow run outline when searching the name (mm)",
    "no_max_dist": "Max name-to-number distance before flagging (mm)",
    "material_template": "Material text: {name} {no} {type} {block} {handle} {drawing}",
    "fallback_template": "Material when no room label is found",
    "out_layer": "Output layer ({type} allowed)",
    "colour_by": "Run colour by: name | block | material | type",
    "write_material": "Write the Material on every polyline",
    "write_tags": "Write a tag (material + length) per room",
    "write_legend": "Draw the legend (swatches share layer + colour = Select Similar)",
    "legend_group": "Legend rows by: name | block | material",
}

PALETTE = [5, 1, 3, 6, 30, 4, 140, 210, 40, 92, 180, 230, 2, 150, 11, 171, 51, 191, 221, 31, 121, 61, 241, 101]


# ============================================================================
#  small helpers
# ============================================================================
def pats(text, default=""):
    p = [x.strip().upper() for x in re.split(r"[,;]", text or "") if x.strip()]
    return p or ([default] if default else [])


def match(name, patterns):
    u = str(name).upper()
    return any(fnmatch.fnmatchcase(u, p) for p in patterns)


def parse_types(text):
    """'A=GRG-C01*,X*; B=GRG-C02*' -> OrderedDict(name -> [patterns])"""
    out = collections.OrderedDict()
    for part in re.split(r";", text or ""):
        part = part.strip()
        if not part:
            continue
        if "=" in part:
            k, v = part.split("=", 1)
            out[k.strip()] = pats(v)
        else:
            out[part.replace("*", "").replace("?", "").strip(" -_") or part] = pats(part)
    return out


def unit(v):
    l = math.hypot(v[0], v[1])
    return (v[0] / l, v[1] / l) if l > 1e-12 else (0.0, 0.0)


def ang_between(d1, d2):
    return math.acos(min(1.0, abs(d1[0] * d2[0] + d1[1] * d2[1])))


def inter(p1, d1, p2, d2):
    den = d1[0] * d2[1] - d1[1] * d2[0]
    if abs(den) < 1e-12:
        return None
    t = ((p2[0] - p1[0]) * d2[1] - (p2[1] - p1[1]) * d2[0]) / den
    return (p1[0] + t * d1[0], p1[1] + t * d1[1])


def plen(pl):
    return sum(math.dist(a, b) for a, b in zip(pl, pl[1:]))


def mm_per_unit(doc):
    return {1: 25.4, 2: 304.8, 4: 1.0, 5: 10.0, 6: 1000.0, 14: 100.0}.get(doc.header.get("$INSUNITS", 4), 1.0)


# ============================================================================
#  1. instances: inserts whose definition holds strip geometry
# ============================================================================
class Scanner:
    def __init__(self, doc, layer_pats, exclude):
        self.doc, self.lp, self.ex = doc, layer_pats, exclude
        self._direct, self._any, self._geo = {}, {}, {}

    def _is_target(self, e):
        if e.dxftype() not in ("LINE", "LWPOLYLINE", "POLYLINE", "ARC", "CIRCLE", "ELLIPSE", "SPLINE", "HATCH"):
            return False
        lay = e.dxf.layer.split("|")[-1]
        return match(lay, self.lp) and not (self.ex and match(lay, self.ex))

    def direct(self, name):
        if name not in self._direct:
            blk = self.doc.blocks.get(name)
            self._direct[name] = bool(blk) and any(self._is_target(e) for e in blk)
        return self._direct[name]

    def any(self, name, depth=0):
        if name not in self._any:
            self._any[name] = False
            blk = self.doc.blocks.get(name)
            if blk and depth < 30:
                self._any[name] = self.direct(name) or any(
                    self.any(e.dxf.name, depth + 1) for e in blk.query("INSERT"))
        return self._any[name]

    def instances(self, containers):
        """[(block name, insert handle, Matrix44, path)]; model-space loose geometry -> ('*MODEL', None, I)."""
        out = []
        msp = self.doc.modelspace()

        def walk(entities, M, path, depth):
            for e in entities:
                if e.dxftype() != "INSERT" or depth > 30:
                    continue
                n = e.dxf.name
                if not self.any(n):
                    continue
                Me = e.matrix44() * M
                if self.direct(n):
                    out.append((n, e.dxf.handle, Me, path + [n]))
                else:
                    walk(self.doc.blocks[n], Me, path + [n], depth + 1)

        tops = [e for e in msp.query("INSERT") if match(e.dxf.name, containers)] if containers != ["*"] else \
            list(msp.query("INSERT"))
        walk(tops, Matrix44(), [], 0)
        if containers == ["*"] and any(self._is_target(e) for e in msp):
            out.append(("*MODEL", None, Matrix44(), ["*MODEL"]))
        return out

    def geometry(self, name):
        """(lines, fills) of a block in its own frame - nested strip geometry flattened."""
        if name in self._geo:
            return self._geo[name]
        lines, fills = [], []
        ents = self.doc.modelspace() if name == "*MODEL" else self.doc.blocks[name]
        for e in ents:
            if e.dxftype() == "INSERT":
                if name != "*MODEL" and self.any(e.dxf.name):
                    M = e.matrix44()
                    l2, f2 = self.geometry(e.dxf.name)
                    tf = lambda pts: [tuple(M.transform(Vec3(x, y, 0)))[:2] for x, y in pts]
                    lines += [tf(l) for l in l2]
                    fills += [tf(f) for f in f2]
                continue
            if not self._is_target(e):
                continue
            t = e.dxftype()
            try:
                if t == "LINE":
                    lines.append([(e.dxf.start.x, e.dxf.start.y), (e.dxf.end.x, e.dxf.end.y)])
                elif t == "HATCH":
                    for p in ezpath.from_hatch(e):
                        q = [(v.x, v.y) for v in p.flattening(1.0)]
                        if len(q) > 2:
                            fills.append(q)
                            lines.append(q + [q[0]])
                else:
                    q = [(v.x, v.y) for v in ezpath.make_path(e).flattening(1.0)]
                    if len(q) > 1:
                        lines.append(q)
            except Exception:
                pass
        self._geo[name] = (lines, fills)
        return lines, fills


# ============================================================================
#  2. skeleton of the merged strip
# ============================================================================
# Zhang-Suen look-up table as used by scikit-image's skeletonize (BSD-3-Clause, scikit-image team)
_ZS_LUT = np.array([
    0, 0, 0, 1, 0, 0, 1, 3, 0, 0, 3, 1, 1, 0, 1, 3, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0,
    3, 0, 3, 3, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    2, 0, 0, 0, 3, 0, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0,
    3, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 3, 0, 2, 0, 0, 0, 3, 1, 0, 0, 1, 3, 0, 0, 0, 0,
    0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 3, 1, 0, 0, 0, 0, 0, 0,
    0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 1, 3,
    0, 0, 1, 3, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    2, 3, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 3, 3, 0, 1, 0, 0, 0, 0, 2, 2, 0, 0,
    2, 0, 0, 0,
], dtype=np.uint8)

def skeletonize_np(img):
    """Zhang-Suen thinning - numpy port of scikit-image skeletonize (identical pixels, no extra package)."""
    s = np.pad(np.asarray(img, dtype=np.uint8) != 0, 1).astype(np.uint8)
    while True:
        removed = False
        for first in (True, False):
            n = (s[:-2, :-2] + 2 * s[:-2, 1:-1] + 4 * s[:-2, 2:] + 8 * s[1:-1, 2:] + 16 * s[2:, 2:].astype(np.int32)
                 + 32 * s[2:, 1:-1].astype(np.int32) + 64 * s[2:, :-2].astype(np.int32) + 128 * s[1:-1, :-2].astype(np.int32))
            t = _ZS_LUT[n]
            rem = (s[1:-1, 1:-1] == 1) & ((t == 3) | (t == (1 if first else 2)))
            if rem.any():
                s[1:-1, 1:-1][rem] = 0
                removed = True
        if not removed:
            break
    return s[1:-1, 1:-1].astype(bool)


_NB = [(-1, -1), (-1, 0), (-1, 1), (0, -1), (0, 1), (1, -1), (1, 0), (1, 1)]


def skeleton_paths(lines, fills, p: StripParams):
    from PIL import Image, ImageDraw
    allp = [q for l in lines for q in l] + [q for f in fills for q in f]
    if not allp:
        return []
    R, PX = p.merge_radius, p.pixel
    xs, ys = zip(*allp)
    x0, y0 = min(xs) - 4 * R, min(ys) - 4 * R
    W = int((max(xs) - x0 + 4 * R) / PX) + 1
    H = int((max(ys) - y0 + 4 * R) / PX) + 1
    if W * H > 400e6:
        raise MemoryError("Strip raster too large (%dx%d) - increase 'pixel'" % (W, H))
    img = Image.new("L", (W, H), 0)
    d = ImageDraw.Draw(img)
    tf = lambda q: ((q[0] - x0) / PX, (q[1] - y0) / PX)
    w = max(1, int(round(2 * R / PX)))
    rr = R / PX
    for l in lines:
        q = [tf(x) for x in l]
        d.line(q, fill=255, width=w)
        for c in q:
            d.ellipse([c[0] - rr, c[1] - rr, c[0] + rr, c[1] + rr], fill=255)
    for f in fills:
        d.polygon([tf(x) for x in f], fill=255)
    sk = skeletonize_np(np.array(img) > 0)
    segs = _trace(sk)
    return _clean([[(x0 + c * PX, y0 + r * PX) for r, c in s] for s in segs], p)


def _trace(sk):
    pix = set(zip(*np.nonzero(sk)))
    nb = lambda q: [(q[0] + a, q[1] + b) for a, b in _NB if (q[0] + a, q[1] + b) in pix]
    nodes = {q for q in pix if len(nb(q)) != 2}
    seen, paths = set(), []

    def walk(a, b):
        pth, prev, cur = [a, b], a, b
        seen.add(frozenset((a, b)))
        while cur not in nodes:
            nx = [n for n in nb(cur) if n != prev and frozenset((cur, n)) not in seen]
            if not nx:
                break
            seen.add(frozenset((cur, nx[0])))
            prev, cur = cur, nx[0]
            pth.append(cur)
        return pth
    for n in nodes:
        for m in nb(n):
            if frozenset((n, m)) not in seen:
                paths.append(walk(n, m))
    for q in pix:
        if q not in nodes:
            for m in nb(q):
                if frozenset((q, m)) not in seen:
                    paths.append(walk(q, m))
    return paths


def _snap_clusters(ls, tol):
    from shapely.geometry import LineString
    pts = []
    for g in ls:
        pts += [g.coords[0], g.coords[-1]]
    par = list(range(len(pts)))

    def f(i):
        while par[i] != i:
            par[i] = par[par[i]]
            i = par[i]
        return i
    if pts:
        arr = np.array(pts)
        for i in range(len(pts)):
            close = np.nonzero(np.hypot(arr[i + 1:, 0] - arr[i, 0], arr[i + 1:, 1] - arr[i, 1]) <= tol)[0]
            for j in close:
                par[f(i)] = f(i + 1 + j)
    grp = collections.defaultdict(list)
    for i, q in enumerate(pts):
        grp[f(i)].append(q)
    cen = {k: (sum(q[0] for q in v) / len(v), sum(q[1] for q in v) / len(v)) for k, v in grp.items()}
    out = []
    for k, g in enumerate(ls):
        c = list(g.coords)
        c[0], c[-1] = cen[f(2 * k)], cen[f(2 * k + 1)]
        if len(c) <= 3 and math.dist(c[0], c[-1]) < 1e-3 * max(tol, 1):
            continue
        out.append(LineString(c))
    return out


def _clean(segs, p):
    from shapely.geometry import LineString
    from shapely.ops import linemerge
    ls = [LineString(s) for s in segs if len(s) > 1]
    for _ in range(3):
        if not ls:
            return []
        m = linemerge(ls)
        ls = list(m.geoms) if m.geom_type == "MultiLineString" else [m]
        ends = collections.Counter()
        key = lambda c: (round(c[0], 3), round(c[1], 3))
        for g in ls:
            ends[key(g.coords[0])] += 1
            ends[key(g.coords[-1])] += 1
        keep = []
        for g in ls:
            a, b = key(g.coords[0]), key(g.coords[-1])
            free = (ends[a] == 1) + (ends[b] == 1)
            if g.length < p.spur_max and (free == 2 or (free == 1 and (ends[a] >= 3 or ends[b] >= 3))):
                continue
            keep.append(g)
        if len(keep) == len(ls):
            break
        ls = keep
    ls = _snap_clusters(ls, 2.4 * p.pixel)
    if not ls:
        return []
    m = linemerge(ls)
    ls = list(m.geoms) if m.geom_type == "MultiLineString" else [m]
    return [list(g.simplify(p.simplify, preserve_topology=False).coords) for g in ls]


# ============================================================================
#  3-5. orthogonal refit on the chosen edge
# ============================================================================
def source_segments(lines, p):
    segs = [(a, b) for l in lines for a, b in zip(l, l[1:]) if math.dist(a, b) >= p.min_piece]
    return np.array([[a[0], a[1], b[0], b[1]] for a, b in segs]) if segs else np.zeros((0, 4))


def dominant_dirs(src):
    if not len(src):
        return []
    sd = src[:, 2:4] - src[:, 0:2]
    sl = np.hypot(sd[:, 0], sd[:, 1])
    ang = np.degrees(np.arctan2(sd[:, 1], sd[:, 0])) % 180.0
    hist = collections.Counter()
    for a, l in zip(ang, sl):
        hist[round(a * 2) / 2 % 180] += l
    tot = sum(hist.values())
    peaks = []
    for a, w in hist.most_common():
        if w < 0.03 * tot:
            break
        if all(min(abs(a - q), 180 - abs(a - q)) > 5 for q in peaks):
            peaks.append(a)
    dirs = []
    for q in peaks:
        mem = [(a, l) for a, l in zip(ang, sl) if min(abs(a - q), 180 - abs(a - q)) <= 1.0]
        s = sum(l for _, l in mem)
        dirs.append(math.radians(q + sum(((a - q + 90) % 180 - 90) * l for a, l in mem) / s))
    return dirs


def _remove_chamfers(pts, p):
    pts = [tuple(x) for x in pts]
    changed = True
    while changed and len(pts) > 3:
        changed = False
        for k in range(1, len(pts) - 2):
            a, b = pts[k], pts[k + 1]
            if math.dist(a, b) > p.chamfer_max:
                continue
            dp = unit((a[0] - pts[k - 1][0], a[1] - pts[k - 1][1]))
            dn = unit((pts[k + 2][0] - b[0], pts[k + 2][1] - b[1]))
            ds = unit((b[0] - a[0], b[1] - a[1]))
            if ang_between(dp, dn) < math.radians(30):
                continue
            if math.radians(10) < ang_between(ds, dp) < math.radians(80) and \
                    math.radians(10) < ang_between(ds, dn) < math.radians(80):
                x = inter(pts[k - 1], dp, b, dn)
                if x and math.dist(x, a) < 2 * p.chamfer_max:
                    pts = pts[:k] + [x] + pts[k + 2:]
                    changed = True
                    break
    return pts


class _Src:
    """vectorised access to the source pieces of one block."""
    def __init__(self, src):
        self.s = src
        if len(src):
            sd = src[:, 2:4] - src[:, 0:2]
            self.u = sd / np.hypot(sd[:, 0], sd[:, 1])[:, None]

    def parallel(self, d, tol=math.radians(2.0)):
        if not len(self.s):
            return self.s
        return self.s[np.abs(self.u @ np.array(d)) > math.cos(tol)]


def _edge_offsets(src, d, off, t0, t1):
    n = np.array((-d[1], d[0])); dd = np.array(d)
    s = src.parallel(d)
    if not len(s):
        return []
    o = ((s[:, 0:2] @ n) + (s[:, 2:4] @ n)) / 2 - off
    ta, tb = s[:, 0:2] @ dd, s[:, 2:4] @ dd
    ov = np.minimum(np.maximum(ta, tb), t1) - np.maximum(np.minimum(ta, tb), t0)
    k = (np.abs(o) <= 80) & (ov >= min(50.0, 0.3 * (t1 - t0)))
    return sorted(set(np.round(o[k], 1)))


def _widths(all_offs, p):
    c = collections.Counter()
    for offs in all_offs:
        for i in range(len(offs)):
            for j in range(i + 1, len(offs)):
                g = round(offs[j] - offs[i])
                if p.strip_width_min <= g <= p.strip_width_max:
                    c[g] += 1
    if not c:
        return [(p.strip_width_min + p.strip_width_max) / 2]
    top = c.most_common()
    return [float(g) for g, k in top if k >= max(2, 0.25 * top[0][1])]


def _mid(offs, widths, tol):
    best = None
    for i in range(len(offs)):
        for j in range(i + 1, len(offs)):
            if any(abs((offs[j] - offs[i]) - w) <= tol for w in widths):
                m = (offs[i] + offs[j]) / 2
                if best is None or abs(m) < abs(best[0]):
                    best = (m, (offs[j] - offs[i]) / 2)
    if best:
        return best[0], best[1], "pair"
    T = widths[0]
    near = [o for o in offs if abs(o) <= T]
    if near:
        o = min(near, key=abs)
        return (o + T / 2 if o < 0 else o - T / 2), T / 2, "single"
    return 0.0, T / 2, "none"


def _strip_end(src, s, t, first):
    d = s["d"]; n = np.array((-d[1], d[0])); dd = np.array(d)
    q = src.parallel(d)
    if not len(q):
        return t
    o = ((q[:, 0:2] @ n) + (q[:, 2:4] @ n)) / 2 - s["off"]
    ta, tb = q[:, 0:2] @ dd, q[:, 2:4] @ dd
    lo, hi = np.minimum(ta, tb), np.maximum(ta, tb)
    m = np.abs(o) <= max(20.0, s.get("half", 10) * 1.6)
    if first:
        c = m & (lo >= t - 80) & (lo <= t + 50) & (hi > t)
        return float(lo[c].min()) if c.any() else t
    c = m & (hi <= t + 80) & (hi >= t - 50) & (lo < t)
    return float(hi[c].max()) if c.any() else t


def _build(segs, c, src, p):
    P = lambda s, t: (-s["d"][1] * s["off"] + s["d"][0] * t, s["d"][0] * s["off"] + s["d"][1] * t)
    L0 = lambda s: (P(s, 0.0), s["d"])
    s0, se = segs[0], segs[-1]
    ts = c[0][0] * s0["d"][0] + c[0][1] * s0["d"][1]
    te = c[-1][0] * se["d"][0] + c[-1][1] * se["d"][1]
    if p.extend_ends:
        ts, te = _strip_end(src, s0, ts, True), _strip_end(src, se, te, False)
    pts = [P(s0, ts)]
    for s1, s2 in zip(segs, segs[1:]):
        if ang_between(s1["d"], s2["d"]) < math.radians(5):
            tj = (s1["t1"] + s2["t0"]) / 2
            pts += [P(s1, tj), P(s2, tj)]
        else:
            x = inter(*L0(s1), *L0(s2))
            pts.append(x if x else P(s1, s1["t1"]))
    pts.append(P(se, te))
    if math.dist(c[0], c[-1]) < p.closed_tol and len(segs) > 2:
        x = inter(*L0(se), *L0(s0))
        if x:
            pts[0] = pts[-1] = x
    out = [pts[0]]
    for q in pts[1:]:
        if math.dist(q, out[-1]) > 0.5:
            out.append(q)
    return out if len(out) > 1 else None


def refit_block(skel, lines, p: StripParams):
    """skeleton paths -> clean orthogonal polylines on the chosen edge (block frame)."""
    src_arr = source_segments(lines, p)
    src = _Src(src_arr)
    dirs = dominant_dirs(src_arr) if p.orthogonal else []
    runs = []
    for c in skel:
        pts = _remove_chamfers(c, p)
        segs = []
        for a, b in zip(pts, pts[1:]):
            L = math.dist(a, b)
            d0 = unit((b[0] - a[0], b[1] - a[1]))
            d = None
            if dirs:
                best, bd = None, 9.0
                for ang in dirs:
                    u = (math.cos(ang), math.sin(ang))
                    g = ang_between(d0, u)
                    if g < bd:
                        best, bd = u, g
                if bd <= math.radians(p.snap_angle):
                    d = best if best[0] * d0[0] + best[1] * d0[1] >= 0 else (-best[0], -best[1])
            if d is None:
                if p.orthogonal and L < 200:
                    continue
                d = d0
            n = (-d[1], d[0])
            off = (a[0] + b[0]) / 2 * n[0] + (a[1] + b[1]) / 2 * n[1]
            ta, tb = a[0] * d[0] + a[1] * d[1], b[0] * d[0] + b[1] * d[1]
            segs.append(dict(d=d, off=off, t0=min(ta, tb), t1=max(ta, tb), L=L))
        runs.append(segs)
    widths = _widths([_edge_offsets(src, s["d"], s["off"], s["t0"], s["t1"])
                      for segs in runs for s in segs if s["L"] >= 300], p)
    stats = collections.Counter()
    for segs in runs:
        for s in segs:
            dm, half, how = _mid(_edge_offsets(src, s["d"], s["off"], s["t0"], s["t1"]), widths, 2.5)
            s["off"] += dm
            s["half"] = half
            stats[how] += 1
    merged = []
    for segs in runs:
        mg = []
        for s in segs:
            q = mg[-1] if mg else None
            if q and ang_between(q["d"], s["d"]) < math.radians(1) and q["d"][0] * s["d"][0] + q["d"][1] * s["d"][1] > 0 \
                    and abs(q["off"] - s["off"]) < p.merge_offset:
                w = q["L"] + s["L"]
                q["off"] = (q["off"] * q["L"] + s["off"] * s["L"]) / w
                q["half"] = (q["half"] * q["L"] + s["half"] * s["L"]) / w
                q["t0"], q["t1"], q["L"] = min(q["t0"], s["t0"]), max(q["t1"], s["t1"]), w
            else:
                mg.append(dict(s))
        merged.append(mg)
    cen = ((src_arr[:, 0] + src_arr[:, 2]).mean() / 2, (src_arr[:, 1] + src_arr[:, 3]).mean() / 2) \
        if len(src_arr) else (0.0, 0.0)
    polys = []
    for segs, c in zip(merged, skel):
        if not segs:
            continue
        if p.edge == "centre":
            pl = _build(segs, c, src, p)
            if pl:
                polys.append(pl)
            continue
        cands = []
        for side in (1, -1):
            pl = _build([dict(x, off=x["off"] + side * x["half"]) for x in segs], c, src, p)
            if pl:
                mx = sum(q[0] for q in pl) / len(pl); my = sum(q[1] for q in pl) / len(pl)
                cands.append((plen(pl), math.dist((mx, my), cen), pl))
        if not cands:
            continue
        if len(cands) == 2 and abs(cands[0][0] - cands[1][0]) < 1.0:
            cands.sort(key=lambda z: z[1] if p.edge == "inner" else -z[1])
        else:
            cands.sort(key=lambda z: z[0] if p.edge == "inner" else -z[0])
        polys.append(cands[0][2])
    return _snap_tjunctions(polys, p.tjunction_tol), widths, stats


def _snap_tjunctions(polys, tol):
    polys = [list(x) for x in polys]
    for i, pl in enumerate(polys):
        if len(pl) > 3 and math.dist(pl[0], pl[-1]) < 0.5:
            continue
        for end in (0, -1):
            q = pl[end]
            nb = pl[1] if end == 0 else pl[-2]
            d = unit((q[0] - nb[0], q[1] - nb[1]))
            best = None
            for j, other in enumerate(polys):
                for a, b in zip(other, other[1:]):
                    if j == i and (q == a or q == b):
                        continue
                    od = unit((b[0] - a[0], b[1] - a[1]))
                    if ang_between(d, od) < math.radians(30):
                        continue
                    x = inter(q, d, a, od)
                    if not x:
                        continue
                    t = (x[0] - a[0]) * od[0] + (x[1] - a[1]) * od[1]
                    if -tol <= t <= math.dist(a, b) + tol and math.dist(x, q) <= tol:
                        if best is None or math.dist(x, q) < math.dist(best, q):
                            best = x
            if best and math.dist(best, q) > 0.5:
                pl[end] = best
    return polys


# ============================================================================
#  labels
# ============================================================================
def room_labels(doc, p: StripParams):
    msp = doc.modelspace()
    names, nums = [], []
    nl, ol = pats(p.name_layers), pats(p.no_layers)
    rx_no = re.compile(p.no_regex, re.I) if p.no_regex else None
    rx_nm = re.compile(p.name_regex, re.I) if p.name_regex else None
    for e in msp.query("TEXT MTEXT"):
        lay = e.dxf.layer
        txt = (e.plain_text() if e.dxftype() == "MTEXT" else e.dxf.text).replace("\n", " ").strip()
        if not txt:
            continue
        pt = Vec3(e.dxf.insert)
        is_no = bool(ol) and match(lay, ol) and (rx_no is None or rx_no.match(txt))
        if is_no:
            nums.append((txt, pt))
        elif nl and match(lay, nl) and (rx_nm is None or rx_nm.match(txt)):
            names.append((txt, pt))
    return names, nums


# ============================================================================
#  main run on one document
# ============================================================================
def run(doc, params: StripParams, drawing="", progress=None):
    """Adds the runs / legend / tags to doc and returns a result dict."""
    from shapely.geometry import MultiPoint, Point
    f = 1.0 / mm_per_unit(doc)                 # drawing units per mm
    p = params.scaled(f)
    types = parse_types(p.types)
    containers = pats(p.container_blocks, "*")
    exclude = pats(p.exclude_layers)
    names, nums = room_labels(doc, p) if p.name_layers else ([], [])
    msp = doc.modelspace()
    groups, issues, runs = [], [], []
    meta = {}
    for tname, tpats in types.items():
        sc = Scanner(doc, tpats, exclude)
        inst = sc.instances(containers)
        cache = {}
        for k, (bname, handle, M, path) in enumerate(inst):
            if bname not in cache:
                lines, fills = sc.geometry(bname)
                skel = skeleton_paths(lines, fills, p)
                polys, widths, st = refit_block(skel, lines, p)
                cache[bname] = polys
                meta[(tname, bname)] = dict(widths=[w / f for w in widths], stats=dict(st))
            polys = [[tuple(M.transform(Vec3(x, y, 0)))[:2] for x, y in pl] for pl in cache[bname]]
            if polys:
                groups.append(dict(type=tname, block=bname, handle=handle, path=path, polys=polys))
            if progress:
                progress(tname, k + 1, len(inst))
    # ---- labels -> material
    for g in groups:
        g["name"], g["no"] = None, None
        if names:
            pts_ = [q for pl in g["polys"] for q in pl]
            hull = MultiPoint(pts_).convex_hull.buffer(p.label_search)
            cen = hull.centroid
            cand = [n for n in names if hull.contains(Point(n[1].x, n[1].y))]
            if cand:
                nm = min(cand, key=lambda n: Point(n[1].x, n[1].y).distance(cen))
                if len({c[0] for c in cand}) > 1:
                    issues.append("%s %s: names inside (%s) - took %s" % (
                        g["block"], g["handle"], ", ".join(sorted({c[0] for c in cand})), nm[0]))
                g["name"], g["name_pt"] = nm[0], nm[1]
                if nums:
                    num = min(nums, key=lambda t: (t[1] - nm[1]).magnitude)
                    dn = (num[1] - nm[1]).magnitude
                    g["no"] = num[0]
                    if dn > p.no_max_dist:
                        issues.append("%s (%s): nearest number %s is %.1f m away" % (
                            nm[0], g["block"], num[0], dn / f / 1000))
            else:
                issues.append("%s %s: no room name inside the run outline" % (g["block"], g["handle"]))
        fields = dict(name=g["name"] or "", no=g["no"] or "", type=g["type"], block=g["block"],
                      handle=g["handle"] or "", drawing=drawing)
        tpl = p.material_template if g["name"] else p.fallback_template
        try:
            g["material"] = tpl.format(**fields).strip(" -")
        except (KeyError, IndexError):
            g["material"] = "%s-%s" % (g["type"], g["block"])
        g["material"] = re.sub(r'[<>/\\":;?*|,=`.]', "_", g["material"]) or g["type"]
        g["L"] = sum(plen(pl) for pl in g["polys"])
    per_mat = collections.Counter((g["type"], g["material"]) for g in groups)
    for (t, m), v in per_mat.items():
        if v > 1 and names:
            issues.append("%s %s has %d run groups (several zones / blocks) - kept under one Material" % (t, m, v))

    # ---- write runs
    colour_key = {"name": lambda g: g["name"] or "UNTAGGED", "block": lambda g: g["block"],
                  "material": lambda g: g["material"], "type": lambda g: g["type"]}[p.colour_by]
    keys = sorted({colour_key(g) for g in groups},
                  key=lambda k: (-sum(1 for g in groups if colour_key(g) == k), k))
    col_of = {k: PALETTE[i % len(PALETTE)] for i, k in enumerate(keys)}
    mats = {}

    def mat(name):
        if name not in mats:
            mats[name] = doc.materials.new(name).dxf.handle if name not in doc.materials else \
                doc.materials.get(name).dxf.handle
        return mats[name]
    for t in sorted({g["type"] for g in groups}):
        ln = p.out_layer.format(type=t)
        if ln not in doc.layers:
            doc.layers.add(ln, color=7, lineweight=50)
    for g in groups:
        lay = p.out_layer.format(type=g["type"])
        g["layer"], g["colour"] = lay, col_of[colour_key(g)]
        for r, pl in enumerate(g["polys"], 1):
            at = {"layer": lay, "color": g["colour"]}
            if p.write_material:
                at["material_handle"] = mat(g["material"])
            e = msp.add_lwpolyline(pl, dxfattribs=at)
            runs.append(dict(drawing=drawing, type=g["type"], material=g["material"], name=g["name"] or "",
                             no=g["no"] or "", block=g["block"], insert=g["handle"] or "", run=r,
                             handle=e.dxf.handle, layer=lay, length=plen(pl) / f / 1000.0,
                             x=pl[0][0], y=pl[0][1]))
    # ---- extents, tags, legend
    if groups:
        xs = [q[0] for g in groups for pl in g["polys"] for q in pl]
        ys = [q[1] for g in groups for pl in g["polys"] for q in pl]
        span = max(max(xs) - min(xs), max(ys) - min(ys)) or 1.0
        if p.write_tags:
            if p.tag_layer not in doc.layers:
                doc.layers.add(p.tag_layer, color=8)
            for g in groups:
                q = [x for pl in g["polys"] for x in pl]
                cx, cy = sum(x[0] for x in q) / len(q), sum(x[1] for x in q) / len(q)
                msp.add_text("%s  %.2f m" % (g["material"], g["L"] / f / 1000), height=span / 450,
                             dxfattribs={"layer": p.tag_layer, "color": g["colour"]}).set_placement(
                    (cx, cy), align=TA.MIDDLE_CENTER)
        if p.write_legend:
            _legend(doc, p, groups, col_of, colour_key, max(xs), max(ys), span, f, mat)
    summary = summarize(runs, p.legend_group)
    return dict(runs=runs, summary=summary, issues=issues, meta={"%s|%s" % k: v for k, v in meta.items()},
                total=sum(r["length"] for r in runs), groups=len(groups))


def summarize(runs, by="name"):
    key = {"name": lambda r: r["name"] or "UNTAGGED", "block": lambda r: r["block"],
           "material": lambda r: r["material"]}.get(by, lambda r: r["name"] or "UNTAGGED")
    agg = collections.OrderedDict()
    for r in sorted(runs, key=lambda r: (r["type"], key(r))):
        a = agg.setdefault((r["type"], key(r)), dict(type=r["type"], group=key(r), rooms=set(), runs=0, length=0.0))
        a["rooms"].add(r["material"])
        a["runs"] += 1
        a["length"] += r["length"]
    out = []
    for a in agg.values():
        a["rooms_list"] = ", ".join(sorted(a["rooms"]))
        a["rooms"] = len(a["rooms"])
        out.append(a)
    return sorted(out, key=lambda a: (a["type"], -a["length"]))


def _legend(doc, p, groups, col_of, colour_key, xmax, ymax, span, f, mat):
    msp = doc.modelspace()
    L = p.legend_layer
    if L not in doc.layers:
        doc.layers.add(L, color=7)
    gk = {"name": lambda g: g["name"] or "UNTAGGED", "block": lambda g: g["block"],
          "material": lambda g: g["material"]}.get(p.legend_group, lambda g: g["name"] or "UNTAGGED")
    rows = collections.OrderedDict()
    for g in sorted(groups, key=lambda g: (g["type"], -g["L"])):
        r = rows.setdefault((g["type"], gk(g)), dict(type=g["type"], key=gk(g), mats=set(), runs=0, L=0.0,
                                                    colour=g["colour"], layer=g["layer"]))
        r["mats"].add(g["no"] or g["material"])
        r["runs"] += len(g["polys"])
        r["L"] += g["L"]
    rows = sorted(rows.values(), key=lambda r: (r["type"], -r["L"]))
    h = span / 150
    x0, y0, rh = xmax + 8 * h, ymax, 2.2 * h
    cx = [x0 + c * h for c in (0, 7, 23, 29, 70, 76, 86)]

    def T(x, y, s, al="L", hh=None):
        msp.add_text(s, height=hh or h, dxfattribs={"layer": L}).set_placement(
            (x, y), align=TA.MIDDLE_LEFT if al == "L" else TA.MIDDLE_RIGHT)
    T(x0, y0 + 1.8 * h, p.legend_title, hh=1.4 * h)
    n = len(rows) + 2
    for k in range(n + 1):
        msp.add_line((cx[0], y0 - k * rh), (cx[-1], y0 - k * rh), dxfattribs={"layer": L})
    for x in cx:
        msp.add_line((x, y0), (x, y0 - n * rh), dxfattribs={"layer": L})
    ym = y0 - rh / 2
    T(cx[0] + .5 * h, ym, "KEY"); T(cx[1] + .5 * h, ym, "TYPE / " + p.legend_group.upper())
    T(cx[3] - .5 * h, ym, "ROOMS", "R"); T(cx[3] + .5 * h, ym, "Nos. / MATERIAL")
    T(cx[5] - .5 * h, ym, "RUNS", "R"); T(cx[6] - .5 * h, ym, "LENGTH (m)", "R")
    for k, r in enumerate(rows, 1):
        ym = y0 - (k + .5) * rh
        at = {"layer": r["layer"], "color": r["colour"], "const_width": .5 * h}
        if p.write_material:
            at["material_handle"] = mat("LEGEND-%s" % r["key"])
        msp.add_lwpolyline([(cx[0] + h, ym), (cx[1] - h, ym)], dxfattribs=at)
        T(cx[1] + .5 * h, ym, ("%s · %s" % (r["type"], r["key"]))[:22])
        T(cx[3] - .5 * h, ym, str(len(r["mats"])), "R")
        s = ", ".join(sorted(r["mats"]))
        T(cx[3] + .5 * h, ym, s if len(s) <= 62 else s[:59] + "...", hh=.75 * h)
        T(cx[5] - .5 * h, ym, str(r["runs"]), "R")
        T(cx[6] - .5 * h, ym, "%.2f" % (r["L"] / f / 1000), "R")
    ym = y0 - (n - .5) * rh
    T(cx[1] + .5 * h, ym, "TOTAL")
    T(cx[5] - .5 * h, ym, str(sum(r["runs"] for r in rows)), "R")
    T(cx[6] - .5 * h, ym, "%.2f" % (sum(r["L"] for r in rows) / f / 1000), "R")
    T(x0, y0 - n * rh - 1.3 * h, "Runs on the %s edge, %s. KEY swatch = same layer + colour (Select Similar). "
      "Data Extraction: Polyline > Material, Length, Global width - exclude Global width > 0."
      % (p.edge, "orthogonal" if p.orthogonal else "as drawn"), hh=.6 * h)


# ============================================================================
#  Excel
# ============================================================================
def write_excel(path, results, title="STRIP TAKE-OFF"):
    """results: list of run() dicts (one per drawing). Live formulas, no signature."""
    from openpyxl import Workbook
    from openpyxl.styles import Font, PatternFill, Alignment, Border, Side
    from openpyxl.chart import BarChart, Reference
    from openpyxl.utils import get_column_letter as CL
    F = lambda **k: Font(name="Arial", **k)
    HDR, TOT = PatternFill("solid", fgColor="1F3864"), PatternFill("solid", fgColor="D9E1F2")
    th = Side(style="thin", color="A6A6A6")
    B = Border(left=th, right=th, top=th, bottom=th)

    def head(ws, row, cols, widths):
        for i, (c, w) in enumerate(zip(cols, widths), 1):
            x = ws.cell(row, i, c)
            x.font, x.fill, x.border = F(bold=True, color="FFFFFF"), HDR, B
            x.alignment = Alignment(horizontal="center", vertical="center", wrap_text=True)
            ws.column_dimensions[CL(i)].width = w
        ws.row_dimensions[row].height = 30

    def put(ws, r, vals, fm=None):
        for j, v in enumerate(vals, 1):
            c = ws.cell(r, j, v)
            c.font, c.border = F(), B
            if fm and j in fm:
                c.number_format = fm[j]
    runs = [r for res in results for r in res["runs"]]
    wb = Workbook()
    wr = wb.active
    wr.title = "Runs"
    head(wr, 1, ["Drawing", "Type", "Material", "Room", "Room No.", "Block", "Insert Handle", "Run",
                 "Polyline Handle", "Layer", "Length (m)"], [22, 12, 20, 12, 10, 14, 13, 6, 14, 16, 12])
    for i, r in enumerate(runs, 2):
        put(wr, i, [r["drawing"], r["type"], r["material"], r["name"], r["no"], r["block"], r["insert"],
                    r["run"], r["handle"], r["layer"], round(r["length"], 4)], {11: "#,##0.00"})
    nR = len(runs) + 1
    wr.freeze_panes, wr.auto_filter.ref = "A2", "A1:K%d" % max(2, nR)
    rng = lambda c: "Runs!$%s$2:$%s$%d" % (c, c, max(2, nR))
    # Rooms
    wm = wb.create_sheet("Rooms", 0)
    head(wm, 1, ["Drawing", "Type", "Material", "Room", "Room No.", "Runs", "Length (m)"], [22, 12, 22, 12, 10, 8, 13])
    rooms = sorted({(r["drawing"], r["type"], r["material"], r["name"], r["no"]) for r in runs},
                   key=lambda x: (x[0], x[1], x[4], x[2]))
    for i, k in enumerate(rooms, 2):
        put(wm, i, list(k) + ['=COUNTIFS(%s,A%d,%s,B%d,%s,C%d)' % (rng("A"), i, rng("B"), i, rng("C"), i),
                              '=SUMIFS(%s,%s,A%d,%s,B%d,%s,C%d)' % (rng("K"), rng("A"), i, rng("B"), i, rng("C"), i)],
            {7: "#,##0.00"})
    t = len(rooms) + 2
    for j, v in enumerate(["TOTAL", "", "", "", "", "=SUM(F2:F%d)" % (t - 1), "=SUM(G2:G%d)" % (t - 1)], 1):
        c = wm.cell(t, j, v)
        c.font, c.fill, c.border = F(bold=True), TOT, B
    wm.cell(t, 7).number_format = "#,##0.00"
    wm.freeze_panes = "A2"
    # Summary
    ws = wb.create_sheet("Summary", 0)
    ws["A1"] = title
    ws["A1"].font = F(bold=True, size=14, color="1F3864")
    ws["A2"] = "Length on the chosen strip edge, orthogonal, per room. Formulas read the Runs sheet."
    ws["A2"].font = F(italic=True, size=9, color="595959")
    head(ws, 4, ["Type", "Room / Group", "Rooms", "Runs", "Length (m)", "Avg per Room (m)", "Share"],
         [12, 22, 8, 8, 13, 15, 9])
    grp = sorted({(r["type"], r["name"] or "UNTAGGED") for r in runs})
    r0 = 5
    tot = r0 + len(grp)
    for k, (tp, nm) in enumerate(grp):
        r = r0 + k
        crit = 'IF(B%d="UNTAGGED","",B%d)' % (r, r)
        put(ws, r, [tp, nm,
                    '=COUNTIFS(Rooms!$B$2:$B$%d,A%d,Rooms!$D$2:$D$%d,%s)' % (max(2, t - 1), r, max(2, t - 1), crit),
                    '=COUNTIFS(%s,A%d,%s,%s)' % (rng("B"), r, rng("D"), crit),
                    '=SUMIFS(%s,%s,A%d,%s,%s)' % (rng("K"), rng("B"), r, rng("D"), crit),
                    "=IF(C%d=0,0,E%d/C%d)" % (r, r, r), "=IF($E$%d=0,0,E%d/$E$%d)" % (tot, r, tot)],
            {5: "#,##0.00", 6: "#,##0.00", 7: "0.0%"})
    for j, v in enumerate(["TOTAL", "", "=SUM(C%d:C%d)" % (r0, tot - 1), "=SUM(D%d:D%d)" % (r0, tot - 1),
                           "=SUM(E%d:E%d)" % (r0, tot - 1), "=IF(C%d=0,0,E%d/C%d)" % (tot, tot, tot),
                           "=SUM(G%d:G%d)" % (r0, tot - 1)], 1):
        c = ws.cell(tot, j, v)
        c.font, c.fill, c.border = F(bold=True), TOT, B
    for j, fm in ((5, "#,##0.00"), (6, "#,##0.00"), (7, "0.0%")):
        ws.cell(tot, j).number_format = fm
    if grp:
        ch = BarChart()
        ch.type, ch.style, ch.title = "bar", 10, "Length by Room (m)"
        ch.add_data(Reference(ws, min_col=5, min_row=4, max_row=tot - 1), titles_from_data=True)
        ch.set_categories(Reference(ws, min_col=2, min_row=5, max_row=tot - 1))
        ch.legend, ch.roundedCorners = None, False
        ch.title.overlay = False
        ch.x_axis.delete = ch.y_axis.delete = False
        ch.x_axis.scaling.orientation = "maxMin"
        ch.height, ch.width = 9, 16
        ws.add_chart(ch, "I4")
    n = tot + 2
    ws.cell(n, 1, "Checks").font = F(bold=True, color="1F3864")
    k = 1
    for res in results:
        for x in res["issues"]:
            ws.cell(n + k, 1, "• " + x).font = F(size=9)
            k += 1
    wb.save(path)
    return path


# ============================================================================
#  CLI
# ============================================================================
def main(argv=None):
    import argparse
    ap = argparse.ArgumentParser(description="QS CORE linear strip take-off")
    ap.add_argument("src")
    ap.add_argument("out")
    ap.add_argument("--xlsx")
    d = StripParams()
    for k, v in asdict(d).items():
        if isinstance(v, bool):
            ap.add_argument("--" + k.replace("_", "-"), type=lambda s: s.lower() in ("1", "true", "yes", "y"),
                            default=v)
        else:
            ap.add_argument("--" + k.replace("_", "-"), type=type(v), default=v, help=PARAM_HELP.get(k, ""))
    a = ap.parse_args(argv)
    p = StripParams(**{k: getattr(a, k) for k in asdict(d)})
    doc = ezdxf.readfile(a.src)
    import os
    res = run(doc, p, drawing=os.path.basename(a.src))
    doc.saveas(a.out)
    if a.xlsx:
        write_excel(a.xlsx, [res], p.legend_title)
    print("groups %d  runs %d  total %.2f m" % (res["groups"], len(res["runs"]), res["total"]))
    for s in res["summary"]:
        print("  %-10s %-12s rooms %3d  runs %3d  %9.2f m" % (s["type"], s["group"], s["rooms"], s["runs"], s["length"]))
    for x in res["issues"]:
        print("  ! " + x)
    return res


if __name__ == "__main__":
    main()
