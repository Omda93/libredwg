"""Units checked against the geometry ($INSUNITS is often wrong) and opening layers (door / window / detail lines
that close openings but never shape a room)."""
import pytest

from engine.roomline_engine import detect_rooms
from engine.units import guess_unit_to_m
from services.block_expander import expand_scan
from services.scan_loader import scan_dxf
from tools.make_rooms_test import build


@pytest.fixture(scope="module")
def scan(tmp_path_factory):
    p = tmp_path_factory.mktemp("uo") / "rooms_test.dxf"
    build(str(p))
    return expand_scan(scan_dxf(str(p)))


def _ln(x1, y1, x2, y2, layer, **kw):
    return dict(x1=x1, y1=y1, x2=x2, y2=y2, layer=layer, **kw)


def test_millimetre_plan_saved_as_metres_is_corrected(scan):
    texts = [dict(t, h=t.get("h") or 200) for t in scan["texts"]]
    g = guess_unit_to_m(scan["lines"], 1.0, texts)
    assert not g["declared_ok"] and g["unit_to_m"] == 0.001
    assert 0.1 <= g["wall_m"] <= 0.3 and 8 <= g["extent_m"] <= 20
    assert "millimetres" in g["reason"]


def test_correct_units_are_kept(scan):
    g = guess_unit_to_m(scan["lines"], 0.001, scan["texts"])
    assert g["declared_ok"] and g["unit_to_m"] == 0.001


def test_too_few_lines_keeps_the_declared_unit():
    g = guess_unit_to_m([_ln(0, 0, 1, 0, "W")], 1.0)
    assert g["declared_ok"] and g["unit_to_m"] == 1.0


def test_opening_layers_do_not_change_the_rooms(scan):
    base, _ = detect_rooms(scan["lines"], ["A-WALL", "A-COLS"], 0.001)
    opn, _ = detect_rooms(scan["lines"], ["A-WALL", "A-COLS"], 0.001,
                          opening_layers=["A-DOOR", "A-GLAZ", "A-FURN"])
    assert sorted(r.area_m2 for r in opn) == sorted(r.area_m2 for r in base)


def _box(x0, y0, x1, y1, layer):
    return [_ln(x0, y0, x1, y0, layer), _ln(x1, y0, x1, y1, layer), _ln(x1, y1, x0, y1, layer),
            _ln(x0, y1, x0, y0, layer)]


def test_furniture_and_door_leaf_on_opening_layers():
    # 5 x 4 m room; a 0.9 m door in the bottom wall is closed by its frame line (A-DOOR); the open door leaf
    # touches its swing arc; a 2 x 1.6 m bed outline sits on A-FURN.
    walls = [_ln(0, 0, 2000, 0, "W"), _ln(2900, 0, 5000, 0, "W"), _ln(5000, 0, 5000, 4000, "W"),
             _ln(5000, 4000, 0, 4000, "W"), _ln(0, 4000, 0, 0, "W")]
    door = [_ln(2000, 0, 2900, 0, "A-DOOR"),                               # frame / threshold
            _ln(2000, 0, 2000, 900, "A-DOOR"),                             # open leaf
            _ln(2000, 900, 2636, 636, "A-DOOR", arc=True), _ln(2636, 636, 2900, 0, "A-DOOR", arc=True)]
    bed = _box(500, 2000, 2500, 3600, "A-FURN")
    rooms, info = detect_rooms(walls + door + bed, ["W"], 0.001, max_gap_m=0.0, side_gap_m=0.0,
                               opening_layers=["A-DOOR", "A-FURN"])
    assert len(rooms) == 1
    assert rooms[0].area_m2 == pytest.approx(20.0, abs=0.01)       # no hole for the bed, leaf did not split it
    assert info["detail"] == 1                                      # the bed face itself is not a room
