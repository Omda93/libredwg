"""QS CORE v9.0 run safety + speed helpers next to the main program: qs_runsafe (memory-aware scheduling,
results cache) and qs_xlsx_fast (Data Extraction rows written without openpyxl).  No AutoCAD, no Tk."""
from __future__ import annotations

import math
import os
import sys
import time

import pytest

CORE = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
if CORE not in sys.path:
    sys.path.insert(0, CORE)

import qs_runsafe as RS  # noqa: E402
import qs_xlsx_fast as XF  # noqa: E402

GB = 1024 ** 3


def test_gate_keeps_running_drawings_inside_the_budget():
    g = RS.MemoryGate(budget=4 * GB, workers=8)
    assert g.can_start(3 * GB)
    g.start("a", 3 * GB)
    assert not g.can_start(2 * GB)                 # 3 + 2 > 4
    assert g.can_start(GB)                         # a small one still fits
    g.start("b", GB)
    assert not g.can_start(1)
    g.finish("a")
    assert g.can_start(2 * GB)


def test_gate_always_lets_one_drawing_run_and_respects_workers():
    g = RS.MemoryGate(budget=GB, workers=2)
    assert g.can_start(10 * GB)                    # too big for the budget - it still runs, alone
    g.start("huge", 10 * GB)
    assert not g.can_start(1)
    g = RS.MemoryGate(budget=None, workers=2)      # RAM unknown: only the worker count limits
    g.start("a", 0)
    g.start("b", 0)
    assert not g.can_start(0)


def test_estimate_uses_the_converted_dxf_when_there_is_one(tmp_path):
    dwg = tmp_path / "a.dwg"
    dwg.write_bytes(b"x" * 1000)
    dxf = tmp_path / "a.dxf"
    dxf.write_bytes(b"x" * 7000)
    assert RS.estimate_need(str(dwg)) == RS.BASE_NEED + RS.DXF_FACTOR * 1000 * RS.DWG_TO_DXF
    assert RS.estimate_need(str(dwg), str(dxf)) == RS.BASE_NEED + RS.DXF_FACTOR * 7000
    assert RS.estimate_need(str(tmp_path / "missing.dxf")) == RS.BASE_NEED


def test_largest_first():
    assert RS.plan_order([0, 1, 2], {0: 5, 1: 50, 2: 20}) == [1, 2, 0]


def test_settings_key_ignores_set_order_and_sees_changes():
    a = RS.settings_key({"types": {"LINE", "ARC", "HATCH"}, "tol_mm": 1.0}, ("9.0",))
    b = RS.settings_key({"tol_mm": 1.0, "types": {"HATCH", "LINE", "ARC"}}, ("9.0",))
    assert a == b
    assert a != RS.settings_key({"types": {"LINE"}, "tol_mm": 1.0}, ("9.0",))
    assert a != RS.settings_key({"types": {"LINE", "ARC", "HATCH"}, "tol_mm": 1.0}, ("9.1",))


def test_result_cache_round_trip_and_invalidation(tmp_path):
    dwg = tmp_path / "plan.dxf"
    dwg.write_text("v1")
    c = RS.ResultCache(str(tmp_path / "cache"))
    info, recs = {"status": "OK", "area": 12.5}, [("(root)", "plan.dxf", 1.0), ("(root)", "plan.dxf", 2.0)]
    assert c.get(str(dwg), "k1") is None
    assert c.put(str(dwg), "k1", info, recs)
    assert c.get(str(dwg), "k1") == (info, recs)
    assert c.get(str(dwg), "k2") is None           # other settings
    time.sleep(0.01)
    dwg.write_text("v2 - edited")                  # drawing changed -> measured again
    os.utime(dwg, (time.time() + 5, time.time() + 5))
    assert c.get(str(dwg), "k1") is None


def test_result_cache_is_trimmed(tmp_path):
    c = RS.ResultCache(str(tmp_path / "cache"), max_bytes=1)
    for k in range(3):
        p = tmp_path / ("d%d.dxf" % k)
        p.write_text("x")
        c.put(str(p), "k", {"status": "OK"}, [tuple(range(50))])
    left = [f for f in os.listdir(tmp_path / "cache") if f.endswith(".qsr")]
    assert len(left) <= 1


def test_oom_message_says_what_to_do():
    m = RS.oom_message(3 * GB, 2 * GB)
    assert "Out of memory" in m and "3.0 GB" in m and "2.0 GB" in m


# ----------------------------------------------------------------------------- qs_xlsx_fast
ROWS = [
    ["(root)", "a.dxf", 1.5, 2, None, "Yes", "  lead", "A&B <c>", True],
    ["(root)", "a.dxf", float("nan"), -3, "Varies", "No", "tab\tin", "bell\x07gone", False],
    ["(root)", "b.dxf", 1e-9, 123456789012, 0.25, "", "Ünïcødé م", "trail ", None],
]
FMTS = [None, None, "#,##0.00", "0", "#,##0.000", None, None, None, None]


def _write(path, fast):
    from openpyxl import Workbook
    from openpyxl.cell import WriteOnlyCell
    from openpyxl.styles import Font
    from openpyxl.worksheet.table import Table, TableColumn, TableStyleInfo

    wb = Workbook(write_only=True)
    ws = wb.create_sheet("Data Extraction")
    ws.freeze_panes = "C2"
    hdr = ["H%d" % j for j in range(len(FMTS))]
    head = []
    for h in hdr:
        c = WriteOnlyCell(ws, value=h)
        c.font = Font(bold=True)
        head.append(c)
    ws.append(head)

    def cell(v, f):
        if f and isinstance(v, (int, float)) and not isinstance(v, bool):
            c = WriteOnlyCell(ws, value=v)
            c.number_format = f
            return c
        return XF._ILLEGAL.sub("", v) if isinstance(v, str) else v
    sids = []
    for f in FMTS:
        if f:
            c = WriteOnlyCell(ws, value=0)
            c.number_format = f
            sids.append(c.style_id)
        else:
            sids.append(None)
    if not fast:
        for r in ROWS:
            ws.append([cell(v, f) for v, f in zip(r, FMTS)])
    tb = Table(displayName="tblDE", ref="A1:I%d" % (len(ROWS) + 1))
    tb.tableStyleInfo = TableStyleInfo(name="TableStyleMedium2", showRowStripes=True)
    tb.tableColumns = [TableColumn(id=i + 1, name=h) for i, h in enumerate(hdr)]
    ws.add_table(tb)
    wb.create_sheet("After")                       # another sheet behind it stays untouched
    wb.save(path)
    if fast:
        XF.fill_rows(path, "Data Extraction", 1, iter(ROWS), sids, len(FMTS), len(ROWS))


@pytest.mark.filterwarnings("ignore:In write-only mode:UserWarning")   # openpyxl always says it (V6 filters it)
def test_fast_rows_equal_openpyxl_rows(tmp_path):
    from openpyxl import load_workbook
    a, b = str(tmp_path / "slow.xlsx"), str(tmp_path / "fast.xlsx")
    _write(a, False)
    _write(b, True)
    wa, wb = load_workbook(a)["Data Extraction"], load_workbook(b)["Data Extraction"]
    assert wa.max_row == wb.max_row == len(ROWS) + 1
    for ra, rb in zip(wa.iter_rows(), wb.iter_rows()):
        for ca, cb in zip(ra, rb):
            va, vb = ca.value, cb.value
            if isinstance(va, float) and math.isnan(va):
                va = None
            if va == "":
                va = None
            assert va == vb, (ca.coordinate, va, vb)
            if vb is not None:
                assert ca.number_format == cb.number_format, ca.coordinate
    assert wb.freeze_panes == "C2"
    assert [t.ref for t in wb.tables.values()] == ["A1:I4"]
    assert load_workbook(b).sheetnames == ["Data Extraction", "After"]


def test_fast_rows_refuse_a_sheet_with_rows_below_the_header(tmp_path):
    from openpyxl import Workbook
    p = str(tmp_path / "x.xlsx")
    wb = Workbook(write_only=True)
    ws = wb.create_sheet("S")
    ws.append(["h"])
    ws.append(["already a row"])
    wb.save(p)
    before = open(p, "rb").read()
    with pytest.raises(ValueError):
        XF.fill_rows(p, "S", 1, iter([["x"]]), [None], 1, 1)
    assert open(p, "rb").read() == before          # untouched -> write_workbook falls back to openpyxl
    assert not os.path.exists(p + ".tmp")


def test_col_letters():
    assert [XF.col_letter(n) for n in (1, 26, 27, 52, 703)] == ["A", "Z", "AA", "AZ", "AAA"]
