"""Strip Take-off engine (qs_strip_takeoff.py next to QS CORE) - synthetic drawing, no AutoCAD needed."""
import math
import os
import sys

import pytest

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, ROOT)
ezdxf = pytest.importorskip("ezdxf")
stk = pytest.importorskip("qs_strip_takeoff")


def _drawing():
    """U-shaped 25 mm cornice strip (two edge lines + hatch dashes) in block ROOM, inserted rotated and mirrored.
    Inner (room side) edge: 4000 + 5000 + 4000 = 13,000 mm; outer edge 13,100; centre 13,050."""
    doc = ezdxf.new("R2013")
    doc.header["$INSUNITS"] = 4
    doc.layers.add("GRG-C01")
    doc.layers.add("KEY PLAN")
    blk = doc.blocks.new("ROOM")
    a = {"layer": "GRG-C01"}
    blk.add_lwpolyline([(0, 4000), (0, 0), (5000, 0), (5000, 4000)], dxfattribs=a)          # inner edge
    blk.add_lwpolyline([(-25, 4000), (-25, -25), (5025, -25), (5025, 4000)], dxfattribs=a)  # outer edge
    for x in range(100, 4900, 60):                                                           # exploded hatch
        blk.add_line((x, -20), (x + 15, -5), dxfattribs=a)
    blk.add_line((1000, 1000), (1200, 1000), dxfattribs={"layer": "FURNITURE"})              # other layer
    msp = doc.modelspace()
    ins = [((0, 0), 30.0, 1), ((20000, 0), 0.0, -1)]
    for k, ((x, y), rot, sx) in enumerate(ins, 1):
        msp.add_blockref("ROOM", (x, y), dxfattribs={"rotation": rot, "xscale": sx})
        c = math.radians(rot)
        cx, cy = 2500 * sx, 2000
        px, py = x + cx * math.cos(c) - cy * math.sin(c), y + cx * math.sin(c) + cy * math.cos(c)
        msp.add_mtext("TSK", dxfattribs={"layer": "KEY PLAN", "insert": (px, py)})
        msp.add_text("10%d" % k, dxfattribs={"layer": "KEY PLAN", "insert": (px, py - 300), "height": 250})
    return doc


@pytest.mark.parametrize("edge,expected", [("inner", 13000.0), ("centre", 13050.0), ("outer", 13100.0)])
def test_edges_lengths(edge, expected):
    doc = _drawing()
    p = stk.StripParams(types="GRG-C01=GRG-C01*", edge=edge, name_layers="KEY PLAN", no_layers="KEY PLAN",
                        write_tags=False, write_legend=False)
    res = stk.run(doc, p, drawing="test.dxf")
    assert res["groups"] == 2
    lengths = sorted(r["length"] * 1000 for r in res["runs"])
    assert len(lengths) == 2
    for L in lengths:
        assert abs(L - expected) < 3.0, (edge, L)


def test_material_and_orthogonal():
    doc = _drawing()
    p = stk.StripParams(name_layers="KEY PLAN", no_layers="KEY PLAN")
    res = stk.run(doc, p, drawing="test.dxf")
    assert sorted(r["material"] for r in res["runs"]) == ["TSK-101", "TSK-102"]
    assert not res["issues"]
    msp = doc.modelspace()
    runs = [e for e in msp.query('LWPOLYLINE[layer=="QTO_GRG-C01"]') if e.dxf.const_width == 0]
    assert len(runs) == 2
    for e in runs:                       # every segment along the rotated / mirrored room axes - no slopes
        pts = [v[:2] for v in e.get_points()]
        angs = {round(math.degrees(math.atan2(b[1] - a[1], b[0] - a[0])) % 90, 3) for a, b in zip(pts, pts[1:])}
        assert len(angs) == 1, angs
    sw = [e for e in msp.query('LWPOLYLINE[layer=="QTO_GRG-C01"]') if e.dxf.const_width > 0]
    assert len(sw) == 1                  # one legend swatch for room type TSK - same layer + colour as its runs
    assert sw[0].dxf.color == runs[0].dxf.color


def test_skeleton_matches_zhang_suen_reference():
    np = pytest.importorskip("numpy")
    img = np.zeros((40, 80), bool)
    img[10:20, 5:75] = True
    sk = stk.skeletonize_np(img)
    assert sk.sum() > 50 and sk[:, 40].sum() == 1   # one-pixel-wide centre line
