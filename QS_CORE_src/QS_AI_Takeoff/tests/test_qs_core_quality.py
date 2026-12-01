"""QS CORE v8.7 helpers next to the main program: qs_quality (floors / zones / units check) and qs_spotter
(Spotter Takeoff Studio take-off reader).  No AutoCAD, no Navisworks, no Tk."""
from __future__ import annotations

import os
import sys

import pytest

CORE = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
if CORE not in sys.path:
    sys.path.insert(0, CORE)

import qs_quality as QQ  # noqa: E402
import qs_spotter as QSP  # noqa: E402


@pytest.mark.parametrize("name, sub, floor", [
    ("Arch_L01.dwg", "", "Level 01"),
    ("GF.dwg", "", "Ground Floor"),
    ("Zones-B1.dwg", "", "Basement 01"),
    ("Level 02 plan.dwg", "", "Level 02"),
    ("RHD-AR-L03-Plan_RevB1.dwg", "", "Level 03"),        # 'Rev B1' is a revision, not basement 1
    ("First Floor Plan.dwg", "", "Level 01"),
    ("3rd Floor.dwg", "", "Level 03"),
    ("1F.dwg", "", "Level 01"),
    ("Roof Plan.dwg", "", "Roof"),
    ("LG-Plan.dwg", "", "Lower Ground"),
    ("plan.dwg", "Hotel/L07", "Level 07"),                 # from the folder
    ("Detail-Rev C2.dwg", "", QQ.NO_FLOOR),
    ("Section A.dwg", "", QQ.NO_FLOOR),
])
def test_floor_from_name(name, sub, floor):
    assert QQ.floor_from_name(name, sub)[0] == floor


def test_floor_rules_first_and_sorting():
    rules = QQ.parse_floor_rules("*_P1_* = Podium 1; *gf* = Ground")
    assert QQ.floor_from_name("X_P1_plan.dwg", "", rules)[:1] == ("Podium 1",)
    assert QQ.floor_from_name("GF.dwg", "", rules)[0] == "Ground"
    got = sorted(["Roof", "Level 02", "Ground Floor", "Basement 01", "Basement 02", "Level 10", QQ.NO_FLOOR],
                 key=QQ.floor_sort_key)
    assert got == ["Basement 02", "Basement 01", "Ground Floor", "Level 02", "Level 10", "Roof", QQ.NO_FLOOR]


@pytest.mark.parametrize("name, disc", [
    ("RHD-AR-L01.dwg", "Architecture"), ("5264-RHD-ID-L01-FFE-001.dwg", "Interior Design"),
    ("MEP_B2.dxf", "MEP"), ("A-101 Ground Floor Plan.dwg", "Architecture"), ("Plan.dwg", QQ.NO_DISCIPLINE),
])
def test_discipline(name, disc):
    assert QQ.discipline_from_name(name) == disc


def test_robust_span_ignores_stray_objects():
    pts = [(x, y) for x in range(0, 61, 2) for y in (0, 30)] + [(5000.0, 5000.0)]
    assert 55 <= QQ.robust_span(pts) <= 65


def test_units_check_cases():
    # hotel plan drawn in metres, declared Inches, metric header -> fixed to metres
    r = QQ.check_units(60.0, 0.0254, "Inches", measurement=1)
    assert r["status"] == "Fixed" and r["label"] == "Metres" and r["factor"] == 1.0
    # same, imperial header: only flagged
    assert QQ.check_units(60.0, 0.0254, "Inches", measurement=0)["status"] == "Suspect"
    # millimetre plan declared metres: 60 km wide -> fixed to millimetres
    r = QQ.check_units(60000.0, 1.0, "Metres", measurement=1)
    assert r["status"] == "Fixed" and r["label"] == "Millimetres"
    # a 400 mm detail in millimetres is never "fixed" - only flagged
    assert QQ.check_units(400.0, 0.001, "Millimetres", measurement=1)["status"] == "Suspect"
    # believable plan, flag-only mode, user override, too few objects
    assert QQ.check_units(56000.0, 0.001, "Millimetres", measurement=1)["status"] == "OK"
    assert QQ.check_units(60.0, 0.0254, "Inches", mode="Flag only", measurement=1)["status"] == "Suspect"
    assert QQ.check_units(60.0, 0.0254, "Inches", source="User override")["status"] == "Not checked"
    assert QQ.check_units(None, 1.0, "Metres")["status"] == "Not checked"
    # the unitless fallback label 'Millimetres (mm)' counts as metric
    assert QQ.check_units(60.0, 0.001, "Millimetres (mm)", measurement=0)["status"] == "Fixed"


def test_zones_named_by_text_and_layer():
    sq = lambda x0, y0, x1, y1: [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]
    zones = QQ.name_zones([("Z", sq(0, 0, 10, 10)), ("Z", sq(10, 0, 20, 10)), ("Z-B", sq(0, 20, 5, 25))],
                          [(5, 5, "z-west"), (15, 5, "  z-east ")])
    names = {z["name"] for z in zones}
    assert names == {"z-west", "z-east", "Z-B"}
    assert QQ.zone_of(2, 2, zones) == "z-west"
    assert QQ.zone_of(50, 50, zones) == QQ.OUTSIDE_ZONES
    assert QQ.zone_of(None, None, zones) == QQ.NO_LOCATION


def test_zones_from_dxf(tmp_path):
    ezdxf = pytest.importorskip("ezdxf")
    doc = ezdxf.new()
    ms = doc.modelspace()
    ms.add_lwpolyline([(0, 0), (35, 0), (35, 30), (0, 30)], close=True, dxfattribs={"layer": "Z-ZONES"})
    ms.add_lwpolyline([(35, 0), (70, 0), (70, 30), (35, 30)], close=True, dxfattribs={"layer": "Z-ZONES"})
    ms.add_mtext("Zone A", dxfattribs={"layer": "Z-ZONES", "insert": (10, 10)})
    ms.add_lwpolyline([(0, 0), (5, 0), (5, 5)], close=True, dxfattribs={"layer": "A-WALL"})
    zones = QQ.zones_from_doc(doc, ["z-*"])
    assert sorted(z["name"] for z in zones) == ["Z-ZONES", "Zone A"]
    assert len(QQ.sample_points(doc)) == 4


def _spotter_book(path):
    from openpyxl import Workbook
    wb = Workbook()
    t = wb.active
    t.title = "Take-off"
    t.append(["Itemized Quantity Take-off - All zones"])
    t.append(["Model: C:\\M\\Hotel.nwd    Date: 2026-11-16 14:20    Elements: 10"])
    t.append(["FAILED floors: First Floor"])
    t.append(["No.", "Zone", "Floor / Level", "CSI Code", "CSI Section", "Item Description", "Unit", "Quantity",
              "Count", "Elements cut", "Qty of whole elements", "Counted %", "Level check"])
    t.append(["04 - Masonry"])
    t.append([1, "z-north", "Ground Floor", "04 22 00", "CMU", "Block wall", "m²", 340.2, 40, 0, 340.2, 100, "OK"])
    t.append([2, "z-south", "(no level)", "04 22 00", "CMU", "Block wall", "m²", 10.0, 2, 1, 12.0, 83.3, "OK"])
    t.append(["08 - Openings"])
    t.append([3, "z-north", "Ground Floor", "08 14 00", "Wood Doors", "Door", "EA", 24, 24, 0, 24, 100, "OK"])
    c = wb.create_sheet("Checks")
    c.append(["Checks"])
    c.append(["1. Total per unit in each sheet"])
    c.append(["Unit", "Take-off", "By floor", "Zone x Floor", "Elements", "Largest difference", "Status",
              "What it means"])
    c.append(["m²", 350.2, 350.2, 350.2, 350.2, 0, "OK", "agree"])
    c.append(["2. Counting checks"])
    c.append(["Check", "Value", "", "", "", "", "Status", "What it means"])
    c.append(["Element rows without a floor", 2, "", "", "", "", "CHECK", "no floor"])
    z = wb.create_sheet("Zone x Floor")
    z.append(["Zone x Floor"])
    z.append(["Unit: m²"])
    z.append(["Zone", "Ground Floor", "(no level)", "Total"])
    z.append(["z-north", 340.2, None, 340.2])
    z.append(["z-south", None, 10.0, 10.0])
    z.append(["Total", 340.2, 10.0, 350.2])
    wb.save(path)


def test_spotter_reader(tmp_path):
    p = str(tmp_path / "takeoff.xlsx")
    _spotter_book(p)
    r = QSP.read_takeoff(p)
    assert r["meta"]["model"] == "C:\\M\\Hotel.nwd" and r["meta"]["date"] == "2026-11-16 14:20"
    assert r["meta"]["warning"].startswith("FAILED")
    assert [(i["division"], i["unit"], i["qty"]) for i in r["items"]] == [
        ("04 - Masonry", "m²", 340.2), ("04 - Masonry", "m²", 10.0), ("08 - Openings", "EA", 24.0)]
    assert [QSP.flagged(i) for i in r["items"]] == [False, True, False]
    assert [(c["check"], c["status"]) for c in r["checks"]] == [("m²", "OK"), ("Element rows without a floor", "CHECK")]
    assert r["zone_floor"]["m²"]["rows"][1] == ("z-south", [None, 10.0], 10.0)
    sm = QSP.summarize(r["items"])
    assert sm["by_unit"] == {"m²": 350.2, "EA": 24.0} and sm["cut"] == 1
    assert QSP.group_qty(r["items"], "zone", "m²") == [("z-north", 340.2), ("z-south", 10.0)]


def test_spotter_reader_rejects_other_books(tmp_path):
    from openpyxl import Workbook
    p = str(tmp_path / "other.xlsx")
    Workbook().save(p)
    with pytest.raises(ValueError):
        QSP.read_takeoff(p)


def test_zone_index_gives_the_same_answer_as_zone_of():
    import random
    rnd = random.Random(7)
    zones = []
    for k in range(40):                               # overlapping, non-rectangular zones
        x, y, w, h = rnd.uniform(0, 500), rnd.uniform(0, 300), rnd.uniform(10, 200), rnd.uniform(10, 200)
        zones.append(QQ.make_zone("z%d" % k, "Z", [(x, y), (x + w, y), (x + 0.6 * w, y + h), (x, y + 0.8 * h)]))
    idx = QQ.ZoneIndex(zones)
    for _ in range(20000):
        px, py = rnd.uniform(-50, 800), rnd.uniform(-50, 600)
        assert idx.find(px, py) == QQ.zone_of(px, py, zones)
    assert idx.find(None, 1) == QQ.NO_LOCATION
    assert QQ.ZoneIndex([]).find(1, 1) == QQ.OUTSIDE_ZONES
