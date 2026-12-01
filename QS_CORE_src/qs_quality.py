"""QS CORE - quantity quality helpers (v8.7).

Pure logic, no Tk and no COM, so the Quantities run (worker processes) and the tests can use it:

* Floor and discipline read from the drawing's file name (or its folder), with optional user rules
  ``*_L01* = Level 01``  -  idea taken from Spotter Takeoff Studio's "match levels by file name".
* Units check: a drawing that declares one unit but is drawn in another (an "Inches" template drawn in
  metres, a "Metres" header on a millimetre plan) is found from the size of what is drawn.  It is fixed only
  when the evidence is strong, otherwise it is flagged for review.  Nothing is changed silently: every
  decision is written to the Excel (Log / By File / Checks).
* Zones: closed polylines on the zone layer(s) of a drawing (or of one zones drawing used for all drawings),
  named by the text written inside them; every measured object is given the zone that holds its centre.
"""
from __future__ import annotations

import fnmatch
import math
import re

NO_FLOOR = "(no floor)"
NO_DISCIPLINE = "(none)"
OUTSIDE_ZONES = "(outside zones)"
NO_LOCATION = "(no location)"

# ---------------------------------------------------------------------------------------------------------
#  Floors from names
# ---------------------------------------------------------------------------------------------------------
_ORDINALS = {"first": 1, "second": 2, "third": 3, "fourth": 4, "fifth": 5, "sixth": 6, "seventh": 7,
             "eighth": 8, "ninth": 9, "tenth": 10, "eleventh": 11, "twelfth": 12, "thirteenth": 13,
             "fourteenth": 14, "fifteenth": 15, "sixteenth": 16, "seventeenth": 17, "eighteenth": 18,
             "nineteenth": 19, "twentieth": 20}
_ORD_RX = "|".join(sorted(_ORDINALS, key=len, reverse=True))

# (regex on the normalised name, builder(match) -> (floor name, order))
_FLOOR_RULES = [
    (re.compile(r"\b(?:upper\s?roof|ur)\b"), lambda m: ("Upper Roof", 1001.0)),
    (re.compile(r"\b(?:roof|rf)\b"), lambda m: ("Roof", 1000.0)),
    (re.compile(r"\b(?:basement|bsmt|b)\s?0*(\d{1,2})\b"),
     lambda m: ("Basement %02d" % int(m.group(1)), -float(m.group(1)) - 1.0)),
    (re.compile(r"\b(?:lower\s?ground(?:\s?floor)?|lgf?)\b"), lambda m: ("Lower Ground", -0.5)),
    (re.compile(r"\b(?:upper\s?ground(?:\s?floor)?|ugf?)\b"), lambda m: ("Upper Ground", 0.25)),
    (re.compile(r"\b(?:ground(?:\s?floor)?|gf|grd|gnd|(?:level|lvl|lev|l)\s?0+)\b"),
     lambda m: ("Ground Floor", 0.0)),
    (re.compile(r"\b(?:mezzanine|mezz|mz)\s?0*(\d{0,2})\b"),
     lambda m: ("Mezzanine" + (" %02d" % int(m.group(1)) if m.group(1) else ""),
                0.5 + (int(m.group(1)) if m.group(1) else 0))),
    (re.compile(r"\b(%s)\s(?:floor|level|flr)\b" % _ORD_RX),
     lambda m: ("Level %02d" % _ORDINALS[m.group(1)], float(_ORDINALS[m.group(1)]))),
    (re.compile(r"\b(?:level|lvl|lev|floor|flr|fl|l)\s?0*(\d{1,3})\b"),
     lambda m: ("Level %02d" % int(m.group(1)), float(int(m.group(1))))),
    (re.compile(r"\b0*(\d{1,3})\s?(?:st|nd|rd|th)?\s?(?:floor|flr|fl|f)\b"),
     lambda m: ("Level %02d" % int(m.group(1)), float(int(m.group(1))))),
]
# revision / version / issue tokens are never floors ("Rev B1", "_V2", "Issue 3")
_REV_RX = re.compile(r"\b(?:rev(?:ision)?|ver(?:sion)?|issue|iss|v)\s?[a-z]?\d{0,3}\b")


def _norm(text):
    """lower case, separators -> spaces, letters and digits split ('l01' stays one word for \\b, 'Level01' ok)."""
    t = str(text or "").lower()
    t = re.sub(r"\.(dwg|dxf)$", "", t)
    t = re.sub(r"[_\-\.\(\)\[\]{}+,;#@&]+", " ", t)
    t = re.sub(r"\s+", " ", t).strip()
    return _REV_RX.sub(" ", t)


def parse_floor_rules(text):
    """'*_L01* = Level 01; *GF* = Ground' (one per line or ';') -> [(pattern, floor)]."""
    out = []
    for part in re.split(r"[;\n]+", str(text or "")):
        pat, sep, fl = part.partition("=")
        pat, fl = pat.strip().strip('"'), fl.strip().strip('"')
        if sep and pat and fl:
            out.append((pat, fl))
    return out


def floor_of_text(text):
    """Floor from one text (file name or folder name) -> (floor, order) or (None, None)."""
    t = _norm(text)
    if not t:
        return None, None
    for rx, build in _FLOOR_RULES:
        m = rx.search(t)
        if m:
            return build(m)
    return None, None


def floor_from_name(name, subfolder="", rules=None):
    """-> (floor, order, source).  User rules first (wildcards on the file name, then on folder/name), then the
    built-in name reading on the file name, then on the folder names (innermost first)."""
    base = str(name or "")
    rel = (str(subfolder or "").replace("\\", "/").strip("/") + "/" + base).strip("/")
    for pat, fl in rules or []:
        p = pat.lower()
        if fnmatch.fnmatch(base.lower(), p) or fnmatch.fnmatch(rel.lower(), p):
            o = floor_of_text(fl)[1]
            return fl, (o if o is not None else 500.0), "Rule: %s" % pat
    fl, o = floor_of_text(base)
    if fl:
        return fl, o, "File name"
    parts = [p for p in str(subfolder or "").replace("\\", "/").split("/") if p and p != "."]
    for p in reversed(parts):
        fl, o = floor_of_text(p)
        if fl:
            return fl, o, "Folder name"
    return NO_FLOOR, 9999.0, "Not found"


def floor_sort_key(floor):
    """Sort floors bottom -> top (Basement 02, Basement 01, Ground, Mezzanine, Level 01 … Roof)."""
    if floor == NO_FLOOR:
        return (2, 0.0, "")
    o = floor_of_text(floor)[1]
    return (0, o, str(floor).lower()) if o is not None else (1, 0.0, str(floor).lower())


_DISCIPLINES = [
    ({"ar", "arc", "arch", "architecture", "architectural"}, "Architecture"),
    ({"id", "int", "interior", "interiors"}, "Interior Design"),
    ({"st", "str", "struct", "structure", "structural"}, "Structure"),
    ({"mep"}, "MEP"),
    ({"me", "mech", "mechanical", "hvac", "hv", "ac"}, "Mechanical"),
    ({"el", "elec", "elect", "electrical"}, "Electrical"),
    ({"pl", "plb", "plumb", "plumbing", "drainage"}, "Plumbing / Drainage"),
    ({"fp", "fire", "fa"}, "Fire"),
    ({"ls", "la", "land", "landscape"}, "Landscape"),
    ({"cv", "civ", "civil", "inf", "infra"}, "Civil / Infrastructure"),
    ({"fc", "fac", "facade", "fcd", "cw", "elev", "elevation", "elevations"}, "Facade"),
]
_SHEET_NO = re.compile(r"^([amsepcl])\s?\d{2,4}\b")
_SINGLE = {"a": "Architecture", "m": "Mechanical", "s": "Structure", "e": "Electrical", "p": "Plumbing / Drainage",
           "c": "Civil / Infrastructure", "l": "Landscape"}


def discipline_from_name(name, subfolder=""):
    """Discipline code in the name ('-AR-', '_ID_', 'MEP', 'A-101' sheet numbers) -> name or '(none)'."""
    for txt in (name, ) + tuple(reversed([p for p in str(subfolder or "").replace("\\", "/").split("/") if p])):
        t = re.sub(r"\.(dwg|dxf)$", "", str(txt or "").lower())
        words = [w for w in re.split(r"[^a-z0-9]+", t) if w]
        for codes, label in _DISCIPLINES:
            if any(w in codes for w in words):
                return label
        m = _SHEET_NO.match(re.sub(r"[_\-\.]+", " ", t).strip())
        if m:
            return _SINGLE[m.group(1)]
    return NO_DISCIPLINE


# ---------------------------------------------------------------------------------------------------------
#  Units check
# ---------------------------------------------------------------------------------------------------------
UNITS_CHECK_MODES = ["Fix when sure + flag", "Flag only", "Off"]
UNIT_ALTS = [("Metres", 1.0), ("Millimetres", 0.001), ("Centimetres", 0.01), ("Feet", 0.3048), ("Inches", 0.0254)]
METRIC = {"Metres", "Millimetres", "Centimetres", "Decimetres", "Kilometres"}
BELIEVABLE_M = (5.0, 5000.0)      # overall size of a plan / elevation that is believable
ABSURD_M = (0.5, 50000.0)         # outside this the declared unit is certainly wrong


def robust_span(points):
    """Size of what is drawn without stray far-away objects (a block at 0,0, a lost line 5 km away):
    2 x the 90th percentile of the distance to the median, in X and in Y (drawing units) - up to 10 % of the
    objects can be anywhere without changing it.  -> largest of the two spans, or None (< 3 points)."""
    pts = [(float(x), float(y)) for x, y in points if x is not None and y is not None
           and math.isfinite(float(x)) and math.isfinite(float(y))]
    n = len(pts)
    if n < 3:
        return None
    if n < 5:
        return max(max(p[0] for p in pts) - min(p[0] for p in pts), max(p[1] for p in pts) - min(p[1] for p in pts))

    def half(vals):
        vals = sorted(vals)
        med = vals[len(vals) // 2]
        dev = sorted(abs(v - med) for v in vals)
        return dev[min(len(dev) - 1, int(math.ceil(0.9 * (len(dev) - 1))))]
    return 2.0 * max(half([p[0] for p in pts]), half([p[1] for p in pts]))


def header_span(extmin, extmax):
    """Span from the $EXTMIN / $EXTMAX header (None when they are unset / absurd)."""
    try:
        d = [abs(float(b) - float(a)) for a, b in zip(extmin, extmax)]
    except Exception:
        return None
    if not d or any(not math.isfinite(v) or v > 1e15 for v in d):
        return None
    s = max(d)
    return s if s > 0 else None


def _fmt_m(v):
    if v >= 1000:
        return "%.1f km" % (v / 1000.0)
    if v >= 1:
        return "%.1f m" % v
    return "%.0f mm" % (v * 1000.0)


def check_units(span, factor, label, mode=UNITS_CHECK_MODES[0], measurement=None, source=""):
    """Decide whether the declared drawing unit is believable.

    span        size of what is drawn, in drawing units (robust_span / header_span)
    factor      metres per drawing unit as declared ($INSUNITS)
    measurement $MEASUREMENT header (0 imperial, 1 metric) - a second witness
    -> dict(factor, label, status, note): status 'OK' | 'Fixed' | 'Suspect' | 'Not checked'
    """
    res = dict(factor=factor, label=label, status="Not checked", note="")
    if mode == "Off":
        res["note"] = "units check off"
        return res
    if source.startswith("User override"):
        res["note"] = "units chosen by the user"
        return res
    if not span or not factor:
        res["note"] = "too few objects to judge the drawing size"
        return res
    size = span * factor
    lo, hi = BELIEVABLE_M
    if lo <= size <= hi:
        res.update(status="OK", note="drawing size %s" % _fmt_m(size))
        return res
    cands = [(n, f) for n, f in UNIT_ALTS if abs(f - factor) > 1e-12 and lo <= span * f <= hi]
    sure = None
    if cands:
        if size > ABSURD_M[1]:                          # a plan tens of km wide: millimetres read as metres
            sure = cands[0]
        elif measurement in (0, 1):                     # too small could be a detail: fix only on a 2nd witness
            want_metric = measurement == 1
            declared_metric = re.sub(r"\s*\(.*\)$", "", str(label)) in METRIC   # 'Millimetres (mm)' too
            if want_metric != declared_metric:          # the header's own measurement system disagrees
                same = [c for c in cands if (c[0] in METRIC) == want_metric]
                sure = same[0] if same else None
    why = "declared %s gives a drawing size of %s" % (label, _fmt_m(size))
    if sure and mode == UNITS_CHECK_MODES[0]:
        n, f = sure
        res.update(factor=f, label=n, status="Fixed",
                   note="%s - not believable; read as %s (%s)" % (why, n, _fmt_m(span * f)))
    elif cands:
        res.update(status="Suspect", note="%s - check it; %s would give %s" % (
            why, cands[0][0], _fmt_m(span * cands[0][1])))
    else:
        res.update(status="Suspect", note="%s - check the drawing (detail, or stray objects)" % why)
    return res


# ---------------------------------------------------------------------------------------------------------
#  Zones
# ---------------------------------------------------------------------------------------------------------
def pats(text, default=""):
    return [p.strip() for p in re.split(r"[,;]", str(text if text is not None else default)) if p.strip()]


def match_any(name, patterns):
    n = str(name or "").lower()
    return any(fnmatch.fnmatch(n, p.lower()) for p in patterns)


def poly_area(pts):
    a = 0.0
    n = len(pts)
    for i in range(n):
        x1, y1 = pts[i]
        x2, y2 = pts[(i + 1) % n]
        a += x1 * y2 - x2 * y1
    return abs(a) / 2.0


def point_in_poly(x, y, pts):
    inside = False
    n = len(pts)
    j = n - 1
    for i in range(n):
        xi, yi = pts[i]
        xj, yj = pts[j]
        if (yi > y) != (yj > y) and x < (xj - xi) * (y - yi) / ((yj - yi) or 1e-300) + xi:
            inside = not inside
        j = i
    return inside


def make_zone(name, layer, pts):
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    return dict(name=name, layer=layer, pts=[(float(x), float(y)) for x, y in pts], area=poly_area(pts),
                bbox=(min(xs), min(ys), max(xs), max(ys)))


def name_zones(outlines, texts):
    """outlines: [(layer, pts)], texts: [(x, y, text)] -> named zones.
    Name = the text inside the outline (smallest outline holding it), else the layer name (numbered when a
    layer has several unnamed outlines, top -> bottom, left -> right)."""
    zones = [make_zone("", lay, pts) for lay, pts in outlines if len(pts) >= 3]
    zones = [z for z in zones if z["area"] > 0]
    order = sorted(range(len(zones)), key=lambda i: zones[i]["area"])
    for x, y, txt in texts:
        txt = re.sub(r"\s+", " ", str(txt or "")).strip()
        if not txt:
            continue
        for i in order:
            z = zones[i]
            b = z["bbox"]
            if b[0] <= x <= b[2] and b[1] <= y <= b[3] and point_in_poly(x, y, z["pts"]):
                if not z["name"]:
                    z["name"] = txt
                break
    by_layer = {}
    for z in zones:
        if not z["name"]:
            by_layer.setdefault(z["layer"], []).append(z)
    for lay, zs in by_layer.items():
        if len(zs) == 1:
            zs[0]["name"] = lay
        else:
            zs.sort(key=lambda z: (-round((z["bbox"][1] + z["bbox"][3]) / 2.0, 3), (z["bbox"][0] + z["bbox"][2]) / 2.0))
            for k, z in enumerate(zs, 1):
                z["name"] = "%s - %d" % (lay, k)
    return zones


def zone_of(x, y, zones):
    """Smallest zone holding the point -> name, or OUTSIDE_ZONES."""
    if x is None or y is None:
        return NO_LOCATION
    best = None
    for z in zones:
        b = z["bbox"]
        if b[0] <= x <= b[2] and b[1] <= y <= b[3] and point_in_poly(x, y, z["pts"]):
            if best is None or z["area"] < best["area"]:
                best = z
    return best["name"] if best else OUTSIDE_ZONES


class ZoneIndex:
    """Fast zone_of() for many points: zones bucketed on a grid over their extents, each bucket sorted by area
    (smallest first), so a lookup tests only the few zones near the point and stops at the first hit.
    Same answer as zone_of()."""

    def __init__(self, zones, cells=64):
        self.zones = sorted(zones, key=lambda z: z["area"])
        if not self.zones:
            self.grid = {}
            return
        x0 = min(z["bbox"][0] for z in self.zones)
        y0 = min(z["bbox"][1] for z in self.zones)
        x1 = max(z["bbox"][2] for z in self.zones)
        y1 = max(z["bbox"][3] for z in self.zones)
        self.x0, self.y0 = x0, y0
        self.x1, self.y1 = x1, y1
        self.cw = max((x1 - x0) / cells, 1e-12)
        self.ch = max((y1 - y0) / cells, 1e-12)
        self.n = cells
        grid = {}
        for z in self.zones:                          # area order is kept inside every bucket
            b = z["bbox"]
            for i in range(self._ix(b[0]), self._ix(b[2]) + 1):
                for j in range(self._iy(b[1]), self._iy(b[3]) + 1):
                    grid.setdefault((i, j), []).append(z)
        self.grid = grid

    def _ix(self, x):
        return min(self.n - 1, max(0, int((x - self.x0) / self.cw)))

    def _iy(self, y):
        return min(self.n - 1, max(0, int((y - self.y0) / self.ch)))

    def find(self, x, y):
        if x is None or y is None:
            return NO_LOCATION
        if not self.grid or x < self.x0 or x > self.x1 or y < self.y0 or y > self.y1:
            return OUTSIDE_ZONES
        for z in self.grid.get((self._ix(x), self._iy(y)), ()):
            b = z["bbox"]
            if b[0] <= x <= b[2] and b[1] <= y <= b[3] and point_in_poly(x, y, z["pts"]):
                return z["name"]
        return OUTSIDE_ZONES


def zones_from_doc(doc, layer_patterns, flatten=0.05):
    """Closed polylines (LWPOLYLINE / 2D POLYLINE, arcs flattened) and circles on the zone layers of model
    space, named by the TEXT / MTEXT on the same layers -> zones.  ``flatten`` in drawing units."""
    if not layer_patterns:
        return []
    outlines, texts = [], []
    try:
        from ezdxf import path as ezpath
    except Exception:            # pragma: no cover
        ezpath = None
    on_layer = {}                                     # layer -> matches (fnmatch once per layer, not per object)
    kinds = {"LWPOLYLINE", "POLYLINE", "CIRCLE", "TEXT", "MTEXT"}
    for e in doc.modelspace():
        t = e.dxftype()
        if t not in kinds:
            continue
        try:
            lay = e.dxf.get("layer", "0")
        except Exception:
            continue
        hit = on_layer.get(lay)
        if hit is None:
            hit = on_layer[lay] = match_any(lay, layer_patterns)
        if not hit:
            continue
        try:
            if t in ("LWPOLYLINE", "POLYLINE"):
                if t == "POLYLINE" and (e.is_poly_face_mesh or e.is_polygon_mesh):
                    continue
                if ezpath is not None:
                    pts = [(v.x, v.y) for v in ezpath.make_path(e).flattening(max(flatten, 1e-6))]
                else:
                    pts = [(p[0], p[1]) for p in e.get_points("xy")]
                if len(pts) >= 2 and math.hypot(pts[0][0] - pts[-1][0], pts[0][1] - pts[-1][1]) < 1e-9:
                    pts = pts[:-1]
                closed = bool(getattr(e, "closed", False) or (t == "POLYLINE" and e.is_closed))
                if not closed and len(pts) >= 3:
                    span = max(max(p[0] for p in pts) - min(p[0] for p in pts),
                               max(p[1] for p in pts) - min(p[1] for p in pts))
                    p0 = e.get_points("xy")[0] if t == "LWPOLYLINE" else pts[0]
                    pn = e.get_points("xy")[-1] if t == "LWPOLYLINE" else pts[-1]
                    closed = math.hypot(p0[0] - pn[0], p0[1] - pn[1]) <= 1e-6 * max(span, 1.0)
                if closed and len(pts) >= 3:
                    outlines.append((lay, pts))
            elif t == "CIRCLE":
                c, r = e.dxf.center, e.dxf.radius
                outlines.append((lay, [(c[0] + r * math.cos(a * math.pi / 36), c[1] + r * math.sin(a * math.pi / 36))
                                       for a in range(72)]))
            elif t == "TEXT":
                p = e.dxf.get("insert")
                texts.append((p[0], p[1], e.dxf.get("text", "")))
            elif t == "MTEXT":
                p = e.dxf.get("insert")
                texts.append((p[0], p[1], e.plain_text()))
        except Exception:
            continue
    return name_zones(outlines, texts)


def sample_points(doc, limit=30000):
    """Cheap location of up to ``limit`` model-space objects (no geometry is computed) for the units check."""
    out = []
    try:
        ms = doc.modelspace()
        n = len(ms)
    except Exception:
        return out
    step = max(1, n // limit) if n else 1
    for k in range(0, n, step):                       # index straight to every step-th object
        try:
            e = ms[k]
            t = e.dxftype()
            dx = e.dxf
            if t == "LINE":
                p = dx.start
            elif t in ("CIRCLE", "ARC", "ELLIPSE"):
                p = dx.center
            elif t in ("INSERT", "TEXT", "MTEXT"):
                p = dx.insert
            elif t == "POINT":
                p = dx.location
            elif t == "LWPOLYLINE":
                if not len(e):
                    continue
                p = e[0]
            elif t == "POLYLINE":
                p = e.vertices[0].dxf.location if len(e.vertices) else None
            else:
                continue
            if p is not None:
                out.append((float(p[0]), float(p[1])))
        except Exception:
            continue
    return out
